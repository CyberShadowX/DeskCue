"""Real Git repositories. No old branded blobs, user data or GitHub credentials required."""
import hashlib
import json
from pathlib import Path
import subprocess
import unittest

from test_delivery import SourceCase, delivery, git


def digest(data):
    return hashlib.sha256(data).hexdigest()


def patch_text(before, after, path="source.txt"):
    def oid(data):
        return subprocess.check_output(["git", "hash-object", "--stdin"], input=data.encode()).decode().strip()
    left, right = before.splitlines(), after.splitlines()
    assert len(left) == len(right) == 5
    return (f"diff --git a/{path} b/{path}\nindex {oid(before)}..{oid(after)} 100644\n"
            f"--- a/{path}\n+++ b/{path}\n@@ -1,5 +1,5 @@\n"
            f" {left[0]}\n {left[1]}\n-{left[2]}\n+{right[2]}\n {left[3]}\n {left[4]}\n")


class ReplayTests(SourceCase):
    owned = "src/DeskCue/Owned.cs"
    locale = "src/DeskCue/Strings/en-US.json"
    original = "upstream\ncontext\nold target\nline four\nlast\n"
    reviewed = "DeskCue\ncontext\nfork target\nline four\nlast\n"

    def setUp(self):
        super().setUp()
        git(self.root, "checkout", "--detach", self.upstream_sha)
        self.put("source.txt", self.original)
        self.put(self.locale, '{"title":"Original","other":"unchanged"}\n')
        git(self.root, "add", ".")
        git(self.root, "commit", "-m", "real upstream baseline")
        self.upstream_sha = git(self.root, "rev-parse", "HEAD")
        git(self.root, "branch", "fixture-base", self.upstream_sha)
        git(self.root, "checkout", "main")
        self.put(self.owned, "class Owned {}\n")
        self.put("source.txt", self.reviewed)
        self.put(self.locale, '{"title":"Fork","new":"New","other":"unchanged"}\n')
        self.manifest = {
            "schemaVersion": 1,
            "base": {"upstreamVersion": "1.5.9", "upstreamCommit": self.upstream_sha,
                     "brandingRevision": 1, "previousVersions": []},
            "files": {self.owned: digest(b"class Owned {}\n")},
            "translations": {"en-US": {"title": "Fork", "new": "New"}},
            "insertAfter": {"new": "title"},
        }
        self.patch = patch_text(self.original.replace("upstream", "DeskCue"), self.reviewed)
        self.put("deskcue/patches/001-own.patch", self.patch)
        self.config.update(upstreamCommit=self.upstream_sha, previousVersions=[])
        self.save_manifest()

    def put(self, name, text):
        path = self.root / name
        path.parent.mkdir(exist_ok=True, parents=True)
        path.write_bytes(text.encode())

    def save_manifest(self):
        content = delivery.json_bytes(self.manifest)
        self.put("deskcue/fork.json", content.decode())
        self.config["forkManifestSha256"] = digest(content)
        self.write_config()
        git(self.root, "add", ".")
        tree = git(self.root, "write-tree")
        provenance = delivery.read_json(self.root / "deskcue/provenance.json")
        provenance["replayTreeSha256"] = delivery.replay_fingerprint(self.root, tree)
        self.put("deskcue/provenance.json", delivery.json_bytes(provenance).decode())
        git(self.root, "add", ".")
        git(self.root, "commit", "-m", "reviewed feature modules")
        self.head = git(self.root, "rev-parse", "HEAD")

    def replay(self, **changes):
        incoming = {"source.txt": self.original.replace("last", "upstream edit"),
                    self.locale: '{"other":"changed","title":"Original","added":"Keep"}\n'}
        incoming.update(changes)
        plan = self.next_upstream(incoming)
        return delivery.prepare(self.root, plan, self.destination, self.output, upstream_url=str(self.upstream))

    def assert_blocked(self):
        self.assertFalse(self.destination.exists())
        self.assertFalse((self.output / "candidate.json").exists())
        self.assertFalse((self.output / "candidate.bundle").exists())
        self.assertEqual(git(self.root, "rev-parse", "HEAD"), self.head)
        self.assertEqual(git(self.root, "status", "--porcelain"), "")

    def test_context_drift_replays_from_pinned_branded_source_and_preserves_unrelated_changes(self):
        # "last" is in unified-diff context. A two-way apply fails on this input.
        metadata = self.replay()
        self.assertEqual((self.destination / "source.txt").read_bytes(),
                         self.reviewed.replace("last", "DeskCue edit").encode())
        self.assertEqual((self.destination / self.owned).read_bytes(), b"class Owned {}\n")
        self.assertEqual(json.loads((self.destination / self.locale).read_bytes()),
                         {"other": "changed", "title": "Fork", "new": "New", "added": "Keep"})
        cfg = delivery.read_json(self.destination / "deskcue/config.json")
        self.assertEqual(cfg["previousVersions"], ["1.5.9.1"])
        self.assertEqual(cfg["forkManifestSha256"], self.config["forkManifestSha256"])
        self.assertEqual(git(self.destination, "rev-parse", "HEAD"), metadata["sourceCommit"])
        self.assertEqual(git(self.root, "rev-parse", "HEAD"), self.head)

    def assert_drift_blocked(self, name, content):
        self.put(name, content)
        git(self.root, "add", ".")
        git(self.root, "commit", "-m", "local fix not reflected in fork recipe")
        self.head = git(self.root, "rev-parse", "HEAD")
        with self.assertRaisesRegex(delivery.DeliveryError, "recipe") as problem:
            self.replay()
        self.assertNotIsInstance(problem.exception, delivery.ReplayConflict)
        self.assert_blocked()

    def test_extra_committed_shared_source_fix_cannot_be_silently_lost(self):
        self.assert_drift_blocked("source.txt", self.reviewed + "additional verified fix\n")

    def test_extra_committed_translation_cannot_be_silently_lost(self):
        self.assert_drift_blocked(self.locale, '{"title":"Local","new":"New","other":"unchanged"}\n')

    def test_new_unlisted_feature_cannot_be_silently_lost(self):
        self.assert_drift_blocked("src/DeskCue/Extra.cs", "class Extra {}\n")

    def test_missing_replay_fingerprint_does_not_disable_validation(self):
        self.assert_drift_blocked("deskcue/provenance.json", "{}\n")

    def test_management_only_changes_allow_next_sync_and_refresh_source_fingerprint(self):
        self.put("docs/HANDOFF.md", "Delivery log.\n")
        git(self.root, "add", ".")
        git(self.root, "commit", "-m", "record delivery evidence")
        self.head = git(self.root, "rev-parse", "HEAD")
        metadata = self.replay()
        record = delivery.read_json(self.destination / "deskcue/provenance.json")
        self.assertEqual(record["replayTreeSha256"], delivery.replay_fingerprint(self.root, metadata["sourceCommit"]))
        self.assertNotEqual(record["replayTreeSha256"], delivery.replay_fingerprint(self.root, self.head))

    def test_identical_upstream_fix_is_not_duplicated(self):
        self.replay(**{"source.txt": self.original.replace("old target", "fork target")})
        self.assertEqual((self.destination / "source.txt").read_bytes(), self.reviewed.encode())

    def test_overlapping_source_is_a_deterministic_conflict_without_fallback(self):
        with self.assertRaisesRegex(delivery.ReplayConflict, r"001-own.patch.*source.txt"):
            self.replay(**{"source.txt": self.original.replace("old target", "incompatible")})
        self.assert_blocked()

    def test_owned_file_cannot_hide_new_upstream_feature_even_with_case_drift(self):
        with self.assertRaisesRegex(delivery.ReplayConflict, "Owned.cs"):
            self.replay(**{self.owned.replace("Owned", "owned"): "new upstream behavior\n"})
        self.assert_blocked()

    def test_overlapping_locale_edit_is_a_conflict_not_a_silent_overwrite(self):
        with self.assertRaisesRegex(delivery.ReplayConflict, "en-US.json.*title"):
            self.replay(**{self.locale: '{"title":"Different"}\n'})
        self.assert_blocked()

    def test_duplicate_translation_key_blocks_ambiguous_json(self):
        with self.assertRaises(delivery.DeliveryError) as problem:
            self.replay(**{self.locale: '{"title":"Other","title":"Original"}\n'})
        self.assertNotIsInstance(problem.exception, delivery.ReplayConflict)
        self.assert_blocked()

    def test_pinned_file_integrity_failure_is_never_classified_as_a_merge_conflict(self):
        self.manifest["files"][self.owned] = "0" * 64
        self.save_manifest()
        with self.assertRaisesRegex(delivery.DeliveryError, "owned") as problem:
            self.replay()
        self.assertNotIsInstance(problem.exception, delivery.ReplayConflict)
        self.assert_blocked()

    def test_tampered_preimage_is_not_rescued_by_fuzzy_application(self):
        self.put("deskcue/patches/001-own.patch", self.patch[:self.patch.index("index ") + 6] +
                 "a" * 40 + self.patch[self.patch.index(".."):])
        self.save_manifest()
        with self.assertRaisesRegex(delivery.DeliveryError, "preimage") as problem:
            self.replay()
        self.assertNotIsInstance(problem.exception, delivery.ReplayConflict)
        self.assert_blocked()

    def test_manifest_cannot_claim_an_external_or_management_path(self):
        self.manifest["files"] = {"../outside.cs": digest(b"bad")}
        self.save_manifest()
        with self.assertRaises(delivery.DeliveryError) as problem:
            self.replay()
        self.assertNotIsInstance(problem.exception, delivery.ReplayConflict)
        self.assert_blocked()

    def test_corrupt_patch_is_not_a_deterministic_upstream_conflict(self):
        self.put("deskcue/patches/001-own.patch", "Not a unified diff.\n")
        self.save_manifest()
        with self.assertRaises(delivery.DeliveryError) as problem:
            self.replay()
        self.assertNotIsInstance(problem.exception, delivery.ReplayConflict)
        self.assert_blocked()

    def test_cross_module_overlaps_are_forbidden(self):
        self.put("deskcue/patches/002-second.patch", self.patch)
        self.config["forkPatches"].append("002-second.patch")
        self.save_manifest()
        with self.assertRaisesRegex(delivery.DeliveryError, "overlap"):
            self.replay()
        self.assert_blocked()


class RealInventoryTests(unittest.TestCase):
    def test_real_fork_inventory_is_complete_and_modular(self):
        home = Path(__file__).resolve().parents[1]
        config = delivery.read_json(home / "config.json")
        delivery.check_replay_source(home.parent, "HEAD")
        manifest = home / "fork.json"
        self.assertEqual(config["forkManifestSha256"], digest(manifest.read_bytes()))
        data = delivery.read_json(manifest)
        names = config["forkPatches"]
        self.assertEqual(names, sorted(p.name for p in (home / "patches").glob("*.patch")))
        self.assertGreaterEqual(len(names), 6)
        self.assertEqual(len(data["translations"]), 14)
        for file in ("src/DeskCue/App.Elevation.cs", "src/DeskCue/TrayContextMenuPlacementPolicy.cs",
                     "src/DeskCue/Platform/DeskCueReleaseTrust.cs",
                     "src/DeskCue/Controls/WidgetContents/TodoWidgetContent.Height.cs",
                     "src/DeskCue/Services/Updates/AppUpdateService.Checks.cs",
                     "tests/DeskCue.Tests/DeskCueUpdateCoordinationTests.cs",
                     "tests/DeskCue.Tests/TodoNotesGestureTests.cs"):
            self.assertIn(file, data["files"])
        for name, expected in data["files"].items():
            # Use tracked bytes, irrespective of a Windows user's core.autocrlf.
            actual = subprocess.check_output(["git", "-C", str(home.parent), "show", "HEAD:" + name])
            self.assertEqual(digest(actual), expected, name)
