"""Replay only reviewed, disjoint DeskCue changes against branded upstream Git trees.

This module never executes scripts from either compared tree. Git's merge-file
uses three explicit byte streams, independent of checkout merge drivers, rerere
or pre-existing loose objects on a particular runner.
"""
from __future__ import annotations

import hashlib
import json
import os
from pathlib import Path, PurePosixPath
import re
import subprocess
import tempfile


class DeliveryError(RuntimeError):
    """A failed delivery gate, including malformed inputs and transient errors."""


class ReplayConflict(DeliveryError):
    """Confirmed upstream overlap. Only this category may be deduplicated."""


MANIFEST = "deskcue/fork.json"
SAFE_PATH = r"[A-Za-z0-9_][A-Za-z0-9._/-]{0,238}"
HEADER = re.compile(
    rf"diff --git a/({SAFE_PATH}) b/\1\n"
    r"index ([0-9a-f]{40})\.\.([0-9a-f]{40}) 100644\n"
    r"--- a/\1\n\+\+\+ b/\1\n@@ "
)


def _sha(data):
    return hashlib.sha256(data).hexdigest()


def _unique(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise DeliveryError("Duplicate key in fork manifest or translation data.")
        result[key] = value
    return result


def _path(value):
    path = PurePosixPath(value)
    if (not re.fullmatch(SAFE_PATH, value) or str(path) != value or
            any(part.startswith(".") or part.endswith(".") for part in path.parts) or
            path.parts[0].lower() in {"deskcue", "tools"}):
        raise DeliveryError("Unsafe fork target path.")
    return value


def manifest_at(git, root, ref, config):
    """Read the pinned manifest and fork-owned modules only from a trusted commit."""
    expected = config.get("forkManifestSha256")
    if expected is None:
        # Older releases and their frozen archives predate the modular recipe.
        if git(root, "ls-tree", ref, "--", MANIFEST):
            raise DeliveryError("Unpinned fork manifest.")
        return None
    raw = git(root, "show", f"{ref}:{MANIFEST}")
    if not isinstance(expected, str) or _sha(raw) != expected:
        raise DeliveryError("Fork manifest hash mismatch.")
    data = json.loads(raw, object_pairs_hook=_unique)
    if (not isinstance(data, dict) or data.get("schemaVersion") != 1 or
            not all(isinstance(data.get(key), dict) and data[key]
                    for key in ("base", "files", "translations", "insertAfter"))):
        raise DeliveryError("Invalid fork manifest.")
    names = set()
    for name, checksum in data["files"].items():
        _path(name)
        if (not name.startswith(("src/DeskCue/", "tests/DeskCue.Tests/")) or
                not name.endswith(".cs") or name.casefold() in names or
                not isinstance(checksum, str) or not re.fullmatch("[0-9a-f]{64}", checksum)):
            raise DeliveryError("Invalid fork-owned file entry.")
        names.add(name.casefold())
    for locale, overrides in data["translations"].items():
        if (not re.fullmatch("[a-z]{2}-[A-Z]{2}", locale) or not isinstance(overrides, dict) or
                not all(re.fullmatch("[A-Za-z0-9_.-]{1,150}", key) and isinstance(value, str)
                        for key, value in overrides.items()) or
                not data["insertAfter"].keys() <= overrides.keys()):
            raise DeliveryError("Invalid fork translation entry.")
    if not all(isinstance(anchor, str) for anchor in data["insertAfter"].values()):
        raise DeliveryError("Invalid translation insertion anchor.")
    return data


def tree_files(git, root, ref):
    entries = {}
    for line in git(root, "ls-tree", "-rz", ref).split(b"\0"):
        if not line:
            continue
        modes, raw = line.split(b"\t", 1)
        name = raw.decode("utf-8")
        mode, kind, oid = modes.decode("ascii").split()
        if name in entries or kind != "blob" or mode not in ("100644", "100755"):
            raise DeliveryError("Replay requires regular Git files.")
        entries[name] = (mode, oid)
    return entries


def _blobs(git, root, ids):
    # Batch reading is significant on Windows (hundreds of paths per release).
    requested = sorted(set(ids))
    if not requested:
        return {}
    raw = git(root, "cat-file", "--batch", data="".join(k + "\n" for k in requested).encode("ascii"))
    result = {}
    pos = 0
    for oid in requested:
        end = raw.index(b"\n", pos)
        header = raw[pos:end].decode("ascii").split()
        if len(header) != 3 or header[:2] != [oid, "blob"]:
            raise DeliveryError("Expected a Git blob for a reviewed source file.")
        pos = end + 1
        end = pos + int(header[2])
        if raw[end:end + 1] != b"\n":
            raise DeliveryError("Incomplete Git blob response.")
        result[oid] = raw[pos:end]
        pos = end + 1
    if pos != len(raw):
        raise DeliveryError("Unexpected data after Git blobs.")
    return result


def owned_files(git, root, ref, manifest):
    tree = tree_files(git, root, ref)
    files = manifest["files"]
    if any(name not in tree or tree[name][0] != "100644" for name in files):
        raise DeliveryError("Missing or invalid fork-owned source file.")
    blobs = _blobs(git, root, [tree[name][1] for name in files])
    content = {name: blobs[tree[name][1]] for name in files}
    if any(_sha(data) != files[name] for name, data in content.items()):
        raise DeliveryError("Fork-owned file hash mismatch.")
    return content


def _patch_set(patches, reserved):
    entries = {}
    seen = {path.casefold() for path in reserved}
    for module, data in patches.items():
        pieces = re.split(r"(?m)(?=^diff --git )", data.decode("utf-8"))
        if len(pieces) < 2 or pieces[0]:
            raise DeliveryError("Expected a full-index text patch: " + module)
        for piece in pieces[1:]:
            match = HEADER.match(piece)
            if not match or "\0" in piece:
                raise DeliveryError("Unsupported file, mode or patch header in " + module)
            path = _path(match[1])
            if path.casefold() in seen:
                raise DeliveryError("Fork modules overlap at " + path)
            seen.add(path.casefold())
            entries[path] = (module, match[2], match[3])
    return entries


def _verify_edits(git, root, baseline, original, patches, entries, temp):
    """Apply to the exact pinned base in a disposable index, never to floating context."""
    for path, (module, before, _) in entries.items():
        if original.get(path) != ("100644", before):
            raise DeliveryError(f"Patch preimage mismatch in {module} at {path}.")
    env = {**os.environ, "GIT_INDEX_FILE": str(temp / "reviewed.index")}
    git(root, "read-tree", baseline, env=env)
    for module, data in patches.items():
        try:
            git(root, "apply", "--cached", "--whitespace=nowarn", "-", data=data, env=env)
        except DeliveryError as exc:
            raise DeliveryError("Reviewed patch does not apply to its pinned base: " + module) from exc
    patched = tree_files(git, root, git(root, "write-tree", env=env).decode().strip())
    expected = dict(original)
    for path, (_, _, after) in entries.items():
        expected[path] = ("100644", after)
    if expected != patched:
        raise DeliveryError("Patch postimage or changed path set differs from the reviewed inventory.")


def _merge(temp, incoming, original, reviewed):
    if incoming == original or incoming == reviewed:
        return reviewed
    if any(b"\0" in data for data in (incoming, original, reviewed)):
        raise DeliveryError("Binary fork changes require explicit review.")
    for name, value in (("incoming", incoming), ("original", original), ("reviewed", reviewed)):
        (temp / name).write_bytes(value)
    result = subprocess.run(["git", "-c", "core.hooksPath=", "merge-file", "--stdout", "--diff3",
                             "incoming", "original", "reviewed"], cwd=temp, capture_output=True)
    if result.returncode == 0:
        return result.stdout
    if 1 <= result.returncode <= 127 and b"<<<<<<< incoming" in result.stdout and b">>>>>>> reviewed" in result.stdout:
        return None
    raise DeliveryError("Git could not perform the three-way text merge.")


def _locale(raw):
    content = json.loads(raw, object_pairs_hook=_unique)
    if not isinstance(content, dict) or not all(isinstance(value, str) for value in content.values()):
        raise DeliveryError("Unexpected translation file structure.")
    return content


def _translate(path, incoming, original, overrides, insert_after, conflicts):
    current, old = _locale(incoming), _locale(original)
    result = {}
    for key, value in overrides.items():
        if key in insert_after:
            if key in old or insert_after[key] not in old:
                raise DeliveryError("Invalid pinned translation insertion.")
            if insert_after[key] not in current or (key in current and current[key] != value):
                conflicts.append(f"{path} ({key})")
        elif key not in old:
            raise DeliveryError("Missing translation key in the pinned baseline.")
        elif current.get(key) not in (old[key], value):
            conflicts.append(f"{path} ({key})")
    for key, value in current.items():
        result[key] = overrides.get(key, value)
        for new, anchor in insert_after.items():
            if anchor == key and new not in current:
                result[new] = overrides[new]
    return (json.dumps(result, ensure_ascii=False, indent=2) + "\n").encode("utf-8")


def combine(git, root, base, baseline, incoming, patches, manifest, overlay, scratch):
    """Compute all edits before writing any product file. Never prefer a side on conflict."""
    original = tree_files(git, root, baseline)
    current = tree_files(git, root, incoming)
    owned = owned_files(git, root, base, manifest)
    locales = {f"src/DeskCue/Strings/{locale}.json": values
               for locale, values in manifest["translations"].items()}
    entries = _patch_set(patches, set(owned) | set(locales) | set(overlay))
    conflicts = []
    occupied = {path.casefold() for path in current}
    for path in owned:
        if path in original:
            raise DeliveryError("Pinned baseline already contains a fork-owned path.")
        if path.casefold() in occupied:
            conflicts.append("owned file " + path)
    paths = set(entries) | set(locales)
    for path in sorted(paths):
        if path not in current or current[path][0] != "100644":
            conflicts.append(f"missing or changed file {path}")
    with tempfile.TemporaryDirectory(prefix="replay-", dir=scratch) as directory:
        temp = Path(directory)
        _verify_edits(git, root, baseline, original, patches, entries, temp)
        if conflicts:
            raise ReplayConflict("Fork path collision: " + ", ".join(conflicts[:32]))
        blobs = _blobs(git, root, [current[path][1] for path in paths] +
                       [original[path][1] for path in paths] + [value[2] for value in entries.values()])
        edits = dict(owned)
        for path, (module, before, after) in entries.items():
            merged = _merge(temp, blobs[current[path][1]], blobs[before], blobs[after])
            if merged is None:
                conflicts.append(f"{module} ({path})")
            else:
                edits[path] = merged
        for path, overrides in locales.items():
            edits[path] = _translate(path, blobs[current[path][1]], blobs[original[path][1]],
                                     overrides, manifest["insertAfter"], conflicts)
    if conflicts:
        raise ReplayConflict("Conflicting DeskCue changes: " + ", ".join(conflicts[:32]))
    return edits


def check_staged(git, root, tree, edits):
    """Do not let ignore rules, filters or line endings drop reviewed content."""
    staged = tree_files(git, root, tree)
    if any(name not in staged or staged[name][0] != "100644" for name in edits):
        raise DeliveryError("Missing replayed path in the staged candidate.")
    blobs = _blobs(git, root, [staged[name][1] for name in edits])
    if any(blobs[staged[name][1]] != data for name, data in edits.items()):
        raise DeliveryError("Replayed bytes changed before candidate commit.")
