"""Check relative Markdown links and anchors in the working tree's non-ignored documentation.

Run: py tools/check-docs.py
Test: py tools/check-docs.py --self-test
This only reads files. It never builds, launches the application, publishes, or changes a branch.
Absolute machine paths (drive letters, UNC) are evidence recorded for this PC, not repository
links: they cannot exist on another machine or on CI, so they are skipped like URLs.
"""
from __future__ import annotations

import argparse
import re
import subprocess
import tempfile
from pathlib import Path
from urllib.parse import unquote

LINK = re.compile(r"!?\[([^\]]*)\]\(([^)]+)\)")
INLINE_CODE = re.compile(r"`[^`]*`")
HEADING = re.compile(r"^(#{1,6})\s+(.*)$")
SKILL_LINK = re.compile(r"\]\(\.claude/skills/([^/()]+)/SKILL\.md(?:#[^)]*)?\)")
SCHEMES = ("http://", "https://", "mailto:", "computer:", "file:")
# 本机绝对路径（`C:/...`、`C:\...`、UNC `\\server\share`）只在本机作为证据存在；
# 它们既不是仓库内的相对链接，也不该在 CI 或其他机器上被要求存在。
LOCAL_ABSOLUTE = re.compile(r"^(?:[A-Za-z]:[\\/]|\\\\)")


def slug(text: str) -> str:
    value = text.strip().lower()
    value = re.sub(r"[^\w\u4e00-\u9fff\- ]", "", value)
    return value.replace(" ", "-")


def headings(path: Path) -> set[str]:
    values: set[str] = set()
    in_fence = False
    for line in path.read_bytes().decode("utf-8-sig").splitlines():
        if line.lstrip().startswith(("```", "~~~")):
            in_fence = not in_fence
            continue
        if in_fence:
            continue
        match = HEADING.match(line)
        if match:
            base = slug(match.group(2))
            anchor = base
            suffix = 0
            while anchor in values:
                suffix += 1
                anchor = f"{base}-{suffix}"
            values.add(anchor)
    return values


def tracked_docs(root: Path) -> list[Path]:
    try:
        output = subprocess.check_output(
            ["git", "-C", str(root), "ls-files", "-z", "--cached", "--others", "--exclude-standard", "--", "*.md"],
            stderr=subprocess.DEVNULL,
        )
        paths = {root / name for name in output.decode("utf-8").split("\0") if name}
        return sorted(path for path in paths if path.is_file())
    except (FileNotFoundError, subprocess.CalledProcessError):
        return sorted(path for path in root.rglob("*.md") if ".git" not in path.parts)


def check_skill_index(root: Path) -> list[str]:
    policy = root / "CLAUDE.md"
    if not policy.is_file():
        return []
    indexed = set(SKILL_LINK.findall(INLINE_CODE.sub("", policy.read_text(encoding="utf-8-sig"))))
    directory = root / ".claude" / "skills"
    actual = {
        path.parent.name
        for path in directory.glob("*/SKILL.md")
        if path.is_file()
    } if directory.is_dir() else set()
    return [f"CLAUDE.md: skill index missing {name}" for name in sorted(actual - indexed)] + [
        f"CLAUDE.md: skill index names missing skill {name}" for name in sorted(indexed - actual)
    ]


def check_file(path: Path) -> list[str]:
    failures: list[str] = []
    lines = path.read_bytes().decode("utf-8-sig").splitlines()
    in_fence = False
    for number, line in enumerate(lines, 1):
        if line.lstrip().startswith(("```", "~~~")):
            in_fence = not in_fence
            continue
        if in_fence:
            continue
        for match in LINK.finditer(INLINE_CODE.sub("", line)):
            target = match.group(2).strip()
            if not target:
                continue
            if target.startswith("<") and target.endswith(">"):
                target = target[1:-1]
            elif " " in target:
                target = target.split()[0]
            if target.startswith(SCHEMES) or LOCAL_ABSOLUTE.match(target):
                continue
            relative, _, anchor = target.partition("#")
            resolved = (path.parent / unquote(relative)).resolve() if relative else path
            if not resolved.exists():
                failures.append(f"{path}:{number}: missing {target}")
                continue
            if anchor and resolved.suffix.lower() == ".md":
                if unquote(anchor).lower() not in headings(resolved):
                    failures.append(f"{path}:{number}: missing anchor {target}")
    return failures


def self_test() -> int:
    with tempfile.TemporaryDirectory() as directory:
        root = Path(directory)
        (root / "b.md").write_text("# 目标\n# 目标\n", encoding="utf-8")
        (root / "a.md").write_text(
            "# 自测\n\n"
            "[ok](b.md)\n"
            "[anchor](b.md#目标)\n"
            "[duplicate](b.md#目标-1)\n"
            "[local-heading](#自测)\n"
            "[local-missing](#没有本节)\n"
            "[web](https://example.com)\n"
            "[skip](file:///C:/missing)\n"
            "[local](C:/missing-local-evidence)\n"
            "`[inline](missing-inline.md)`\n"
            "\n"
            "```text\n[fenced](missing-fenced.md)\n```\n"
            "\n"
            "[bad](missing.md)\n"
            "[bad-anchor](b.md#不存在)\n",
            encoding="utf-8",
        )
        skills = root / ".claude" / "skills"
        for name in ("alpha", "orphan"):
            (skills / name).mkdir(parents=True)
            (skills / name / "SKILL.md").write_text("---\nname: fixture\n---\n", encoding="utf-8")
        (root / "CLAUDE.md").write_text(
            "[alpha](.claude/skills/alpha/SKILL.md)\n[gone](.claude/skills/gone/SKILL.md)\n",
            encoding="utf-8",
        )
        index_failures = check_skill_index(root)
        if not any("missing orphan" in failure for failure in index_failures):
            raise AssertionError("self-test did not reject an unindexed skill")
        if not any("names missing skill gone" in failure for failure in index_failures):
            raise AssertionError("self-test did not reject a stale skill index entry")
        failures = [item for path in tracked_docs(root) for item in check_file(path)]
        expected = ("missing.md", "missing anchor b.md#不存在", "missing anchor #没有本节",
                    "missing .claude/skills/gone/SKILL.md")
        for marker in expected:
            if not any(marker in failure for failure in failures):
                raise AssertionError(f"self-test did not reject {marker}")
        if len(failures) != len(expected):
            raise AssertionError(f"self-test found unexpected failures: {failures}")
        subprocess.run(["git", "init", "--quiet", str(root)], check=True)
        (root / ".gitignore").write_text("ignored.md\n", encoding="utf-8")
        (root / "ignored.md").write_text("[ignored](missing.md)\n", encoding="utf-8")
        subprocess.run(["git", "-C", str(root), "add", "--", "b.md"], check=True)
        docs = set(tracked_docs(root))
        if not {root / "a.md", root / "b.md"} <= docs or root / "ignored.md" in docs:
            raise AssertionError("tracked and untracked documents must be checked, ignored files excluded")
    print("Document link self-test passed: tracked and untracked files, local and cross-file anchors, duplicate headings and ignored examples.")
    return 0


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, default=Path(__file__).resolve().parent.parent)
    parser.add_argument("--self-test", action="store_true")
    args = parser.parse_args()
    if args.self_test:
        return self_test()
    root = args.root.resolve()
    docs = tracked_docs(root)
    failures = [item for path in docs for item in check_file(path)]
    failures.extend(check_skill_index(root))
    for failure in failures:
        print(failure)
    print(f"Document link check: {len(docs)} files, {len(failures)} broken links or skill-index gaps.")
    return 1 if failures else 0


if __name__ == "__main__":
    raise SystemExit(main())
