"""Count source lines from an immutable Git revision. Run py tools/source_size.py HEAD."""
import argparse
import io
import json
import re
import subprocess
import xml.etree.ElementTree as ET
from collections import Counter
from pathlib import Path, PurePosixPath

ROOT = Path(__file__).resolve().parents[1]
MANIFEST = "src/Momoka.Shell/Probes.Exclude.props"
CODE = {".cs", ".xaml", ".lua", ".glsl", ".hook", ".py", ".js", ".mjs", ".ps1", ".psm1",
        ".cmd", ".iss", ".csproj", ".props", ".targets", ".html", ".yml"}


def exclusions(xml, paths):
    entries = ["src/Momoka.Shell/" + item.attrib["Remove"].replace("\\", "/")
               for item in ET.fromstring(xml).iter("Compile")]
    if not entries or len(entries) != len(set(entries)):
        raise ValueError("Empty or duplicate probe list")
    for path in entries:
        if path not in paths or not path.endswith(".cs") or re.search(r"[*?;]|/\.\./", path):
            raise ValueError(f"Expected a single tracked probe source: {path}")
    return set(entries)


def role(path, probes):
    name = PurePosixPath(path)
    if name.suffix not in CODE:
        return None
    if path in probes:
        return "probe"
    if path.startswith(("src/", "assets/mpv-ui/", "assets/shaders/")) and name.suffix not in (
            ".props", ".targets", ".csproj"):
        return "product"
    if path.startswith("tests/") or name.name.startswith(("test-", "test_")):
        return "test"
    return "tool"


def lines(ext, data):
    # The second count is a transparent line filter, not a language parser.
    physical = len(data.splitlines())
    if ext in (".xaml", ".csproj", ".targets", ".props", ".html"):
        data = re.sub(rb"<!--.*?-->", lambda m: b"\n" * m[0].count(b"\n"), data, flags=re.S)
    prefix = {".py": b"#", ".ps1": b"#", ".psm1": b"#", ".yml": b"#", ".lua": b"--"}.get(ext, b"//")
    rows = (line.strip() for line in data.splitlines())
    active = sum(1 for row in rows if row and (not row.startswith(prefix)
                 or ext in (".glsl", ".hook") and row.startswith(b"//!")))
    return physical, active


def git(*args, data=None):
    return subprocess.check_output(["git", *args], cwd=ROOT, input=data)


def inventory(revision):
    commit = git("rev-parse", "--verify", "--end-of-options", revision + "^{commit}").decode().strip()
    tree = git("ls-tree", "-rz", commit).split(b"\0")
    objects = {}
    for entry in filter(None, tree):
        header, path = entry.split(b"\t", 1)
        name = path.decode()
        if PurePosixPath(name).suffix in CODE:
            objects[name] = header.split()[2]
    # Read blobs in order, without filters, checkout or a process per file.
    stream = io.BytesIO(git("cat-file", "--batch", data=b"".join(oid + b"\n" for oid in objects.values())))
    probes = exclusions(git("show", f"{commit}:{MANIFEST}"), objects)
    totals = {key: Counter() for key in ("product", "test", "probe", "tool")}
    files = {}
    for name, oid in objects.items():
        actual, kind, length = stream.readline().split()
        blob = stream.read(int(length))
        if actual != oid or kind != b"blob" or stream.read(1) != b"\n":
            raise ValueError(f"Git object mismatch: {name}")
        ext = PurePosixPath(name).suffix
        group = role(name, probes)
        physical, active = lines(ext, blob)
        files[name] = dict(role=group, physical=physical, active=active)
        totals[group].update({"files": 1, "physical": physical, "active": active, ext: physical})
    return dict(commit=commit, totals=totals, files=files)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("revision", nargs="?", default="HEAD")
    parser.add_argument("--files", action="store_true", help="include per-file counts")
    args = parser.parse_args()
    report = inventory(args.revision)
    if not args.files:
        del report["files"]
    print(json.dumps(report, indent=2, sort_keys=True))
