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

from doc_links import headings, links, manual_only, reference_links

SKILL_LINK = re.compile(r"\.claude/skills/([^/()]+)/SKILL\.md")
RULE_SECTION = "按改动内容查阅规则"
SCHEMES = ("http://", "https://", "mailto:", "computer:", "file:")
# 本机绝对路径（`C:/...`、`C:\...`、UNC `\\server\share`）只在本机作为证据存在；
# 它们既不是仓库内的相对链接，也不该在 CI 或其他机器上被要求存在。
LOCAL_ABSOLUTE = re.compile(r"^(?:[A-Za-z]:[\\/]|\\\\)")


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
    directory = root / ".claude" / "skills"
    skills = {p.parent.name: p for p in directory.glob("*/SKILL.md") if p.is_file()}
    manual = {name for name, path in skills.items() if manual_only(path.read_text(encoding="utf-8-sig"))}
    actual = skills.keys() - manual
    if not policy.is_file():
        return [f"CLAUDE.md: restore the {RULE_SECTION} index"] if actual else []
    indexed = {match[1] for path in reference_links(policy, RULE_SECTION)
               if (match := SKILL_LINK.fullmatch(path))}
    return [
        f"CLAUDE.md: skill index missing {name}, add [{name}](.claude/skills/{name}/SKILL.md) under {RULE_SECTION}"
        for name in sorted(actual - indexed)
    ] + [
        f"CLAUDE.md: skill index names missing skill {name}" for name in sorted(indexed - skills.keys())
    ] + [
        f"CLAUDE.md: remove manual-only skill {name} from {RULE_SECTION}" for name in sorted(indexed & manual)
    ]


def check_file(path: Path) -> list[str]:
    failures: list[str] = []
    for number, target in links(path.read_text(encoding="utf-8-sig")):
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
            "`example\n[hidden](missing-inline.md)\n`\n"
            "[bad](missing.md)\n"
            "![bad](missing-icon.png)\n"
            "[bad-anchor](b.md#不存在)\n",
            encoding="utf-8",
        )
        skill = root / ".claude/skills/alpha/SKILL.md"
        skill.parent.mkdir(parents=True)
        skill.write_text("---\nname: alpha\n---\n# 用法\ndisable-model-invocation: true\n", encoding="utf-8")
        if not check_skill_index(root):
            raise AssertionError("skill without CLAUDE.md was accepted")
        policy = root / "CLAUDE.md"
        section = f"## {RULE_SECTION}\n\n"
        link = "[alpha](.claude/skills/alpha/SKILL.md)"
        manual = root / ".claude/skills/momoka-release/SKILL.md"
        manual.parent.mkdir()
        manual.write_text("---\nname: momoka-release\ndisable-model-invocation: true\n---\n", encoding="utf-8")
        policy.write_text(section + link + "\n[发布](.claude/skills/momoka-release/SKILL.md)\n", encoding="utf-8")
        if not any("manual-only skill momoka-release" in error for error in check_skill_index(root)):
            raise AssertionError("a manual-only skill was routed automatically")
        for valid in (link, link.replace("(.", "(./."), link[:-1] + "#用法)", "### 子节\n" + link,
                      "~~~\n```\n~~~~\n" + link, link[:-1] + ' "说明")'):
            policy.write_text(section + valid + "\n", encoding="utf-8")
            if check_skill_index(root):
                raise AssertionError(f"valid skill route rejected: {valid!r}")
        for hidden in ("", "## 其他\n" + link, f"```md\n{link}\n```", f"~~~~\n~~~\n{link}\n~~~~",
                       f"~~~\n```\n{link}\n~~~", f"``{link}``", f"    {link}", f"`示例\n{link}\n`",
                       f"<!--\n{link}\n-->", f"!{link}", f"\\{link}", link.replace("alpha]", "]"),
                       link[:-1] + "#不存在)", link[:-1] + ".bak)", f"> ~~~\n> {link}\n> ~~~"):
            policy.write_text(link + "\n" + section + hidden + "\n", encoding="utf-8")
            if not any("missing alpha" in error for error in check_skill_index(root)):
                raise AssertionError(f"invalid skill route accepted: {hidden!r}")
        policy.write_text("```\n" + section + "```\n" + link + "\n", encoding="utf-8")
        if not check_skill_index(root):
            raise AssertionError("a fenced heading opened the skill index")
        policy.write_text(section + "[gone](.claude/skills/gone/SKILL.md)\n", encoding="utf-8")
        index_failures = check_skill_index(root)
        if len(index_failures) != 2:
            raise AssertionError(f"unexpected skill routes: {index_failures}")
        if not any("missing alpha" in failure for failure in index_failures):
            raise AssertionError("self-test did not reject an unindexed skill")
        if not any("names missing skill gone" in failure for failure in index_failures):
            raise AssertionError("self-test did not reject a stale skill index entry")
        failures = [item for path in tracked_docs(root) for item in check_file(path)]
        expected = ("a.md:20: missing missing.md", "a.md:21: missing missing-icon.png", "missing anchor b.md#不存在", "missing anchor #没有本节",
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
    print("Document link self-test passed: tracked and untracked files, local and cross-file anchors, duplicate headings, visible skill routes and ignored examples.")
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
