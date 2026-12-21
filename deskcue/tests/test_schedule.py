"""Scheduled delivery must never treat a previous conflict as a release."""
from pathlib import Path
import socket
import tempfile
import unittest
from unittest.mock import MagicMock, Mock, patch
from urllib.error import HTTPError, URLError

from test_delivery import RepositoryCase, delivery


class ScheduledConflictTests(unittest.TestCase):
    def setUp(self):
        self.env = {"GITHUB_EVENT_NAME": "schedule", "GITHUB_REF": "refs/heads/main",
                    "GITHUB_REPOSITORY": delivery.OWN_REPOSITORY, "GITHUB_SHA": "a" * 40,
                    "GITHUB_RUN_ATTEMPT": "1", "GITHUB_RUN_ID": "99"}
        self.plan = {"schemaVersion": 1, "build": True, "rebuild": True, "mode": "upstream",
                     "reason": "new-stable-upstream", "baseCommit": "a" * 40,
                     "upstreamCommit": "b" * 40, "upstreamRef": "v1.6.4", "version": "1.6.4.7"}
        self.api = Mock()

    def marker(self):
        repo = {"full_name": delivery.OWN_REPOSITORY}
        self.run = {"id": 21, "head_sha": self.plan["baseCommit"], "event": "schedule",
                    "head_branch": "main", "path": ".github/workflows/deskcue-upstream.yml",
                    "status": "completed", "conclusion": "failure", "repository": repo, "head_repository": repo}
        key = delivery.scheduled_key(self.plan, self.env)
        self.artifact = {"name": "deskcue-conflict-" + key, "expired": False, "size_in_bytes": 430,
                         "workflow_run": {"id": 21, "head_branch": "main", "head_sha": self.plan["baseCommit"],
                                          "repository_id": 11, "head_repository_id": 11}}
        self.api.request.side_effect = [{"artifacts": [self.artifact]}, self.run]
        return key

    def test_only_identical_scheduled_conflict_blocks_build_and_keeps_original_run_visible(self):
        key = self.marker()
        plan = delivery.check_schedule(self.plan, self.api, self.env)
        self.assertEqual((plan["reason"], plan["build"], plan["rebuild"], plan["conflictRun"]),
                         ("awaiting-fork-review", False, False, 21))
        self.assertIn("?name=deskcue-conflict-" + key, self.api.request.call_args_list[0].args[0])
        self.assertTrue(self.api.request.call_args_list[1].args[0].endswith("/actions/runs/21"))
        self.assertTrue(self.plan["build"])

    def test_first_failure_writes_only_a_verified_marker(self):
        self.api.request.return_value = {"artifacts": []}
        plan = delivery.check_schedule(self.plan, self.api, self.env)
        self.assertTrue(plan["build"])
        root = Path(__file__).resolve().parents[2] / ".artifacts"
        root.mkdir(exist_ok=True)
        with tempfile.TemporaryDirectory(dir=root) as directory:
            record = Path(directory) / "marker.json"
            delivery.record_conflict(plan, record, self.env)
            marker = delivery.read_json(record)
            self.assertEqual(marker["key"], delivery.scheduled_key(self.plan, self.env))
            self.assertEqual(set(marker), {"key", "upstreamCommit", "baseCommit", "version"})
            record.unlink()
            for other in ({**plan, "conflictKey": "0" * 64}, {**plan, "mode": "resume"}):
                delivery.record_conflict(other, record, self.env)
                self.assertFalse(record.exists())

    def test_source_or_management_change_reopens_the_gate(self):
        original = self.marker()
        for plan, env in (({**self.plan, "upstreamCommit": "d" * 40}, self.env),
                          ({**self.plan, "version": "1.6.4.8"}, self.env),
                          ({**self.plan, "baseCommit": "c" * 40}, {**self.env, "GITHUB_SHA": "c" * 40})):
            with self.subTest(plan=plan):
                self.api.request.side_effect = [{"artifacts": [self.artifact]}]
                candidate = delivery.check_schedule(plan, self.api, env)
                self.assertTrue(candidate["build"])
                self.assertNotEqual(original, candidate["conflictKey"])

    def test_manual_retry_published_and_pending_delivery_never_consult_markers(self):
        for field, value in (("GITHUB_EVENT_NAME", "workflow_dispatch"), ("GITHUB_RUN_ATTEMPT", "2"),
                             ("GITHUB_REF", "refs/heads/codex/test"), ("GITHUB_REPOSITORY", "Elsewhere/Fork"),
                             ("GITHUB_SHA", "c" * 40)):
            with self.subTest(field=field):
                result = delivery.check_schedule(self.plan, self.api, {**self.env, field: value})
                self.assertEqual(result, self.plan)
        for delta in ({"mode": "resume"}, {"mode": "head"}, {"build": False}, {"rebuild": False}):
            plan = {**self.plan, **delta}
            self.assertEqual(delivery.check_schedule(plan, self.api, self.env), plan)
        self.api.request.assert_not_called()

    def test_expired_forked_or_unrelated_markers_are_never_trusted(self):
        for delta in ({"expired": True}, {"size_in_bytes": 0}, {"workflow_run": None},
                      {"name": "deskcue-conflict-fake"}, {"workflow_run": {"id": 21}}):
            with self.subTest(delta=delta):
                self.marker()
                self.artifact.update(delta)
                self.assertTrue(delivery.check_schedule(self.plan, self.api, self.env)["build"])
        for field, value in (("event", "pull_request"), ("conclusion", "success"), ("conclusion", "cancelled"),
                             ("status", "queued"), ("path", ".github/workflows/ci.yml"),
                             ("head_sha", "c" * 40), ("head_branch", "feature"), ("id", 77),
                             ("repository", {"full_name": "other/fork"}), ("head_repository", None)):
            with self.subTest(field=field):
                self.marker()
                self.run[field] = value
                self.assertTrue(delivery.check_schedule(self.plan, self.api, self.env)["build"])

    def test_marker_read_outage_does_not_hide_pending_source(self):
        self.api.request.side_effect = delivery.DeliveryError("read failed")
        with patch.object(delivery.sys, "stderr"):
            self.assertTrue(delivery.check_schedule(self.plan, self.api, self.env)["build"])

    def test_only_verified_conflicts_can_write_markers(self):
        scratch = Path(__file__).resolve().parents[2] / ".artifacts"
        scratch.mkdir(exist_ok=True)
        with tempfile.TemporaryDirectory(dir=scratch) as directory:
            home = Path(directory)
            record = home / "block.json"
            path = home / "plan.json"
            plan = {**self.plan, "conflictKey": delivery.scheduled_key(self.plan, self.env)}
            path.write_bytes(delivery.json_bytes(plan))
            args = ["prepare", "--plan", str(path), "--destination", str(home / "dst"),
                    "--output-dir", str(home / "out"), "--conflict-record", str(record)]
            # Rebuilding os.environ on Windows loses inherited empty values
            # such as GIT_CONFIG_VALUE_0. Scope the fake to the CLI module.
            with patch.object(delivery, "os", wraps=delivery.os, environ=self.env), \
                    patch.object(delivery.sys, "stderr"):
                for problem in (delivery.DeliveryError("hash mismatch"), OSError("network"),
                                delivery.ReplayConflict("review required")):
                    with patch.object(delivery, "prepare", side_effect=problem):
                        self.assertNotEqual(delivery.main(args), 0)
                    self.assertEqual(record.exists(), isinstance(problem, delivery.ReplayConflict))
            root = Path(__file__).resolve().parents[2]
            self.assertEqual(Path(delivery.git_text(root, "rev-parse", "--show-toplevel")).resolve(), root)

    def test_workflow_upload_is_failure_only_and_read_only(self):
        workflow = (Path(__file__).resolve().parents[2] / ".github/workflows/deskcue-upstream.yml").read_text()
        candidate = workflow.split("\n  build:\n", 1)[0]
        self.assertIn("actions: read", candidate)
        self.assertNotIn("contents: write", candidate)
        self.assertIn("failure() && steps.prepare.outputs.conflict == 'true'", candidate)
        self.assertIn("deskcue-conflict-${{ steps.detect.outputs.conflict_key }}", candidate)
        self.assertIn("GITHUB_STEP_SUMMARY", candidate)
        self.assertNotIn("continue-on-error", candidate)


class QueuedScheduleTests(RepositoryCase):
    """Simulate an older cron checkout starting just after the preceding release."""

    def setUp(self):
        super().setUp()
        self.env = {"GITHUB_EVENT_NAME": "schedule", "GITHUB_REF": "refs/heads/main",
                    "GITHUB_REPOSITORY": delivery.OWN_REPOSITORY, "GITHUB_SHA": self.head,
                    "GITHUB_RUN_ATTEMPT": "1"}
        self.source, self.upstream = "c" * 40, "b" * 40
        metadata = {**self.config, "version": "1.6.0.1", "sourceCommit": self.source,
                    "upstreamRef": "v1.6.0", "upstreamCommit": self.upstream, "upstreamVersion": "1.6.0"}
        self.own = self.release("1.6.0.1", body=delivery.release_body(metadata))
        self.stable = self.release("1.6.0")
        self.refs = {(delivery.OWN_REPOSITORY, "v1.6.0.1"): self.source,
                     (delivery.UPSTREAM_REPOSITORY, "v1.6.0"): self.upstream}
        self.main = {"ref": "refs/heads/main", "object": {"type": "commit", "sha": self.source}}
        self.commit = {"sha": self.source, "parents": [{"sha": self.head}, {"sha": self.upstream}]}
        prefix = "repos/" + delivery.OWN_REPOSITORY + "/git/"
        self.api = Mock(spec=delivery.GitHubApi)
        self.api.releases.side_effect = {delivery.OWN_REPOSITORY: [self.own],
                                        delivery.UPSTREAM_REPOSITORY: [self.stable]}.__getitem__
        self.api.resolve_tag.side_effect = lambda repo, tag: self.refs[repo, tag]
        self.api.request.side_effect = {prefix + "ref/heads/main": self.main,
                                        prefix + "commits/" + self.source: self.commit}.__getitem__

    def test_cli_skips_exact_successor_without_build_or_publication(self):
        out = self.home / "decision.json"
        with patch.object(delivery, "os", wraps=delivery.os, environ=self.env), \
                patch.object(delivery, "GitHubApi", return_value=self.api), \
                patch.object(delivery.sys, "stdout"):
            self.assertEqual(delivery.main(["detect", "--root", str(self.root), "--output", str(out)]), 0)
        plan = delivery.read_json(out)
        self.assertEqual((plan["reason"], plan["build"], plan["rebuild"], plan["sourceCommit"], plan["version"]),
                         ("published-while-queued", False, False, self.source, "1.6.0.1"))
        self.assertNotIn("conflictKey", plan)
        self.assertEqual((self.api.resolve_tag.call_count, self.api.request.call_count), (2, 2))

    def test_older_sources_still_fail_outside_the_first_matching_schedule(self):
        for override in ({"GITHUB_EVENT_NAME": "workflow_dispatch"}, {"GITHUB_RUN_ATTEMPT": "2"},
                         {"GITHUB_REPOSITORY": "Elsewhere/Fork"}, {"GITHUB_SHA": self.source},
                         {"GITHUB_REF": "refs/heads/codex/trial"}):
            with self.subTest(override=override), self.assertRaisesRegex(delivery.DeliveryError, "newer"):
                delivery.detect(self.root, self.api, env={**self.env, **override})
        with self.assertRaisesRegex(delivery.DeliveryError, "newer"):
            delivery.detect(self.root, self.api)
        self.api.request.assert_not_called()
        self.api.resolve_tag.assert_not_called()

    def test_changed_tag_branch_or_parents_cannot_explain_an_older_checkout(self):
        for target, key in ((self.main["object"], "sha"), (self.commit, "sha"),
                            (self.commit["parents"][0], "sha"), (self.commit["parents"][1], "sha"),
                            *((self.refs, tag) for tag in self.refs)):
            with self.subTest(key=key), patch.dict(target, {key: "d" * 40}), \
                    self.assertRaisesRegex(delivery.DeliveryError, "newer"):
                delivery.detect(self.root, self.api, env=self.env)
        with patch.dict(self.stable, self.release("1.6.1")), self.assertRaisesRegex(delivery.DeliveryError, "newer"):
            delivery.detect(self.root, self.api, env=self.env)

    def test_no_bypass_if_readback_fails(self):
        self.api.request.side_effect = delivery.DeliveryError("read failed")
        with self.assertRaisesRegex(delivery.DeliveryError, "read failed"):
            delivery.detect(self.root, self.api, env=self.env)


class TransientReadTests(unittest.TestCase):
    def setUp(self):
        self.api = delivery.GitHubApi(token="fixture")

    @staticmethod
    def http(status):
        return HTTPError("https://api.github.com/test", status, "error", {}, None)

    def test_retry_only_transient_read_failures_with_a_bound(self):
        for error in (self.http(502), self.http(429), URLError(socket.gaierror()), TimeoutError()):
            with self.subTest(error=error), patch.object(delivery, "build_opener") as opener, \
                    patch.object(delivery.time, "sleep") as pause:
                call = opener.return_value.open
                good = MagicMock()
                good.__enter__.return_value.read.return_value = b'{"verified":true}'
                call.side_effect = [error, error, good]
                self.assertTrue(self.api.request("test")["verified"])
                self.assertEqual((call.call_count, pause.call_count), (3, 2))

    def test_no_retry_for_writes_auth_redirects_or_missing_resources(self):
        for method, code in (("POST", 502), ("PATCH", 502), ("DELETE", 500), ("GET", 403),
                             ("GET", 401), ("GET", 404), ("GET", 302)):
            with self.subTest(method=method, code=code), patch.object(delivery, "build_opener") as opener:
                opener.return_value.open.side_effect = self.http(code)
                with self.assertRaises(delivery.DeliveryError):
                    self.api.request("test", method)
                self.assertEqual(opener.return_value.open.call_count, 1)
