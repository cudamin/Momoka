"""Check the executable claims in agent-facing documentation.

Run: py tools/check-agent-docs.py --root .
Test: py tools/check-agent-docs.py --self-test
This only reads files. It never builds, launches the application, publishes, or changes a branch.

Agent-facing text earns its place when a wrong edit breaks a check. This tool covers the
claims that can be decided from the working tree: repository paths mentioned in inline code
or used as the command in a PowerShell block, every docs/*.md being reachable from the
document map, every rule file being routed from CLAUDE.md, every skill declaring its
name and description, every skill main file indexing each of its reference documents, every
feature README indexing its feature pages, and the frontend XAML inventory matching the
actual Views/*.xaml set.
Product decisions, visual judgements and "why" explanations cannot be checked here and stay
as text.
"""
from __future__ import annotations

import argparse
import re
import tempfile
from pathlib import Path

POLICY = "CLAUDE.md"
AGENTS = "AGENTS.md"
OVERVIEW = "docs/架构总览.md"
FRONTEND = "docs/前端一致性.md"
RULE_DIR = "docs/rules"
SKILL_DIR = ".claude/skills"
SCOPE = (
    AGENTS,
    POLICY,
    "CONTRIBUTING.md",
    ".github/PULL_REQUEST_TEMPLATE.md",
    OVERVIEW,
    "docs/源码结构.md",
    "docs/开发与验证.md",
    "docs/前端一致性.md",
)
REPO_PREFIXES = ("src/", "tests/", "tools/", "assets/", "docs/", ".claude/")
COMMAND_SUFFIXES = (".ps1", ".cmd", ".py", ".dll", ".json", ".sln", ".csproj")
BUILD_OUTPUT = ("/bin/", "/obj/")
# 本仓库只有 src/Momoka.* 两个工程；其他 src/ 开头的代码是外部项目源码引用。
EXTERNAL_SRC_PREFIX = "src/Momoka."
# 这些路径按设计可以不存在：运行时目录、其他仓库的测试文件。
ALLOWED_MISSING = {
    "docs/archive": "自检归档目录，运行后才生成",
    "docs/shots": "截图输出目录，被 Git 忽略，按需生成",
    "tests/danmaku-credential.test.mjs": "弹幕 Worker 仓库的测试文件，本仓库不保存",
}
INLINE = re.compile(r"`([^`\n]+)`")
LINK = re.compile(r"!?\[[^\]]*\]\(([^)#]+\.md)(?:#[^)]*)?\)")
HEADING = re.compile(r"^#{1,6}\s")
FENCE = re.compile(r"^ {0,3}(`{3,}|~{3,})(.*)$")
# \w 覆盖中文等 Unicode 字母，让 docs/源码结构.md 这类内联路径也参与存在性校验；
# 仍排除空白、通配符、锚点和命令参数，避免把命令示例当成单一路径。
CLEAN = re.compile(r"^[\w./\-]+$")
GROUP = re.compile(r"--group\s+((?:[A-Za-z_][A-Za-z0-9_.]*\s*)+)")


def agent_docs(root: Path) -> list[Path]:
    files = [root / name for name in SCOPE]
    files += sorted((root / RULE_DIR).glob("*.md"))
    files += sorted((root / SKILL_DIR).rglob("*.md"))
    return [path for path in files if path.is_file()]


def resolve(root: Path, doc: Path, value: str) -> bool:
    value = value.rstrip("/")
    candidates = (root / value, doc.parent / value)
    return any(candidate.exists() for candidate in candidates)


def repo_paths(doc: Path, text: str) -> list[tuple[int, str]]:
    values: list[tuple[int, str]] = []
    for number, line in enumerate(text.splitlines(), 1):
        for raw in INLINE.findall(line):
            value = raw.strip().strip('"').rstrip("。，；：、")
            if not value.startswith(REPO_PREFIXES):
                continue
            if not CLEAN.match(value) or value.endswith("-"):
                continue
            if "/bin/" in value or "/obj/" in value:
                continue
            if value.startswith("src/") and not value.startswith(EXTERNAL_SRC_PREFIX):
                continue
            values.append((number, value))
    return values


def command_paths(text: str) -> list[tuple[int, str]]:
    values: list[tuple[int, str]] = []
    fence = ""
    powershell = False
    for number, line in enumerate(text.splitlines(), 1):
        match = FENCE.match(line)
        if match:
            if fence:
                fence = ""
            else:
                fence = match.group(1)
                powershell = match.group(2).strip().split(maxsplit=1)[0].lower() in ("powershell", "pwsh") if match.group(2).strip() else False
            continue
        if not fence or not powershell:
            continue
        stripped = line.strip()
        if not stripped or stripped.startswith("#"):
            continue
        for raw in stripped.split():
            token = raw.strip("&\"'|;()").rstrip(",，。")
            if token.startswith("./"):
                token = token[2:]
            if not token.startswith(REPO_PREFIXES):
                continue
            if not token.endswith(COMMAND_SUFFIXES) or "/bin/" in token or "/obj/" in token:
                continue
            values.append((number, token))
    return values


def check_paths(root: Path, docs: list[Path]) -> tuple[list[str], int]:
    failures: list[str] = []
    count = 0
    for doc in docs:
        text = doc.read_text(encoding="utf-8-sig")
        for number, value in repo_paths(doc, text) + command_paths(text):
            count += 1
            if resolve(root, doc, value) or value.rstrip("/") in ALLOWED_MISSING:
                continue
            relative = doc.relative_to(root).as_posix()
            failures.append(f"{relative}:{number}: 路径不存在：{value}")
    return failures, count


def check_document_map(root: Path) -> tuple[list[str], int]:
    overview = root / OVERVIEW
    if not overview.is_file():
        return [f"{OVERVIEW}: 缺少文档总入口"], 0
    in_map = False
    linked: set[str] = set()
    for line in overview.read_text(encoding="utf-8-sig").splitlines():
        if line.startswith("## "):
            in_map = line.startswith("## 14.")
        if in_map:
            for target in LINK.findall(line):
                linked.add((root / "docs" / target).resolve().as_posix())
    docs = sorted((root / "docs").glob("*.md"))
    failures = [
        f"{OVERVIEW}: 文档地图未登记 docs/{doc.name}"
        for doc in docs
        if doc.name != Path(OVERVIEW).name and doc.resolve().as_posix() not in linked
    ]
    return failures, len(docs)


def check_rule_index(root: Path) -> tuple[list[str], int]:
    policy = root / POLICY
    if not policy.is_file():
        return [f"{POLICY}: 缺少项目规则指引"], 0
    text = policy.read_text(encoding="utf-8-sig")
    rules = sorted((root / RULE_DIR).glob("*.md"))
    failures = [
        f"{POLICY}: 未路由 {RULE_DIR}/{rule.name}"
        for rule in rules
        if f"{RULE_DIR}/{rule.name}" not in text
    ]
    return failures, len(rules)


def check_groups(root: Path) -> tuple[list[str], int]:
    program = root / "tests" / "Momoka.Tests" / "Program.cs"
    if not program.is_file():
        return [], 0
    registered = set(re.findall(r"nameof\((\w+)\)", program.read_text(encoding="utf-8-sig")))
    failures: list[str] = []
    count = 0
    for doc in agent_docs(root):
        for number, line in enumerate(doc.read_text(encoding="utf-8-sig").splitlines(), 1):
            # 只取 --group 后连续的组名，行内其余说明文字不当作组名。
            for match in GROUP.finditer(line):
                for name in match.group(1).split():
                    count += 1
                    if name not in registered:
                        relative = doc.relative_to(root).as_posix()
                        failures.append(f"{relative}:{number}: 未登记的测试组：{name}")
    return failures, count


def check_skills(root: Path) -> tuple[list[str], int]:
    failures: list[str] = []
    skills = sorted((root / SKILL_DIR).glob("*/SKILL.md"))
    for skill in skills:
        lines = skill.read_text(encoding="utf-8-sig").splitlines()
        relative = skill.relative_to(root).as_posix()
        if not lines or lines[0].strip() != "---":
            failures.append(f"{relative}: 缺少 YAML frontmatter")
            continue
        header = "\n".join(lines[1:]).split("\n---", 1)[0]
        name = re.search(r"^name:\s*[\"']?([^\"'\n]+)", header, re.MULTILINE)
        description = re.search(r"^description:\s*\S", header, re.MULTILINE)
        if not name:
            failures.append(f"{relative}: frontmatter 缺少 name")
        elif name.group(1).strip() != skill.parent.name:
            failures.append(f"{relative}: name={name.group(1).strip()} 与目录名不一致")
        if not description:
            failures.append(f"{relative}: frontmatter 缺少 description")
    return failures, len(skills)


def reference_links(text: str) -> set[str]:
    targets = set()
    fence = ""
    for line in text.splitlines():
        match = FENCE.match(line)
        if fence:
            if match and match[1].startswith(fence) and not match[2].strip():
                fence = ""
            continue
        if match:
            fence = match[1]
            continue
        for link in LINK.finditer(INLINE.sub("", line)):
            if not link[0].startswith("!"):
                targets.add(link[1].removeprefix("./"))
    return targets


def check_reference_indexes(root: Path) -> tuple[list[str], int]:
    """Every reference document must be linked from its skill's main file.

    The main file is the on-demand index: a reference that nothing in it points to
    costs a file without being discoverable, and a deleted index line silently
    strands the reference.
    """
    failures: list[str] = []
    count = 0
    for skill in sorted((root / SKILL_DIR).glob("*/SKILL.md")):
        references = skill.parent / "references"
        if not references.is_dir():
            continue
        targets = reference_links(skill.read_text(encoding="utf-8-sig"))
        relative_skill = skill.relative_to(root).as_posix()
        for reference in sorted(references.rglob("*.md")):
            if not reference.is_file():
                continue
            count += 1
            relative = reference.relative_to(skill.parent).as_posix()
            if relative not in targets:
                failures.append(f"{relative_skill}: 主文件未索引 {relative}")
    return failures, count


def check_frontend_xaml_inventory(root: Path) -> tuple[list[str], int]:
    """Keep the visible XAML inventory equal to the current Views/*.xaml set.

    The inventory is useful as a review map, but its old hand-written totals drifted as
    views were retired or split. Compare names instead of repeating a count in prose.
    """
    document = root / FRONTEND
    views = root / "src" / "Momoka.Shell" / "Views"
    if not document.is_file() or not views.is_dir():
        return [], 0

    text = document.read_text(encoding="utf-8-sig")
    heading = "### 9.1 XAML 清单"
    start = text.find(heading)
    if start < 0:
        return [f"{FRONTEND}: 缺少 9.1 XAML 清单"], 0
    end = text.find("### 9.2", start + len(heading))
    if end < 0:
        return [f"{FRONTEND}: 9.1 清单缺少 9.2 结束标记"], 0

    table_lines = [
        line for line in text[start:end].splitlines()
        if line.startswith("|") and not line.startswith("| ---")
    ]
    documented = [value for line in table_lines for value in INLINE.findall(line)]
    actual = sorted(path.stem for path in views.glob("*.xaml"))
    failures: list[str] = []

    duplicates = sorted({name for name in documented if documented.count(name) > 1})
    for name in duplicates:
        failures.append(f"{FRONTEND}: XAML 清单重复登记：{name}")

    documented_set = set(documented)
    actual_set = set(actual)
    for name in sorted(actual_set - documented_set):
        failures.append(f"{FRONTEND}: XAML 清单漏登记：{name}.xaml")
    for name in sorted(documented_set - actual_set):
        failures.append(f"{FRONTEND}: XAML 清单登记不存在：{name}.xaml")
    return failures, len(actual)


def check_feature_indexes(root: Path) -> tuple[list[str], int]:
    """Require every skill feature page to be reachable from its feature README."""
    failures: list[str] = []
    count = 0
    for readme in sorted((root / SKILL_DIR).glob("*/features/README.md")):
        features = readme.parent
        targets = reference_links(readme.read_text(encoding="utf-8-sig"))
        relative_readme = readme.relative_to(root).as_posix()
        for feature in sorted(features.glob("*.md")):
            if feature.name == "README.md":
                continue
            count += 1
            if feature.name not in targets:
                failures.append(f"{relative_readme}: 功能地图未索引 {feature.name}")
    return failures, count


def run(root: Path) -> int:
    docs = agent_docs(root)
    failures: list[str] = []
    messages: list[str] = []
    for name, check in (
        ("路径", lambda: check_paths(root, docs)),
        ("文档地图", lambda: check_document_map(root)),
        ("规则索引", lambda: check_rule_index(root)),
        ("测试组名", lambda: check_groups(root)),
        ("技能元数据", lambda: check_skills(root)),
        ("技能参考索引", lambda: check_reference_indexes(root)),
        ("技能功能索引", lambda: check_feature_indexes(root)),
        ("前端 XAML 清单", lambda: check_frontend_xaml_inventory(root)),
    ):
        problems, total = check()
        failures += problems
        messages.append(f"{name} {total}")
    for failure in failures:
        print(failure)
    print(f"Agent 文档可执行声明：{len(docs)} 个文件；{'；'.join(messages)}；{len(failures)} 个问题。")
    return 1 if failures else 0


def self_test() -> int:
    with tempfile.TemporaryDirectory() as directory:
        root = Path(directory)
        (root / "docs" / "rules").mkdir(parents=True)
        (root / "src" / "Momoka.Core").mkdir(parents=True)
        (root / "src" / "Momoka.Core" / "Real.cs").write_text("", encoding="utf-8")
        (root / "tools").mkdir()
        (root / "tools" / "real.ps1").write_text("", encoding="utf-8")
        (root / "tests" / "Momoka.Tests").mkdir(parents=True)
        (root / "tests" / "Momoka.Tests" / "Program.cs").write_text(
            "(nameof(One), One.Register),\n", encoding="utf-8"
        )
        (root / "docs" / "a.md").write_text("# A\n", encoding="utf-8")
        (root / "docs" / "b.md").write_text("# B\n", encoding="utf-8")
        (root / "docs" / "rules" / "rule.md").write_text("# Rule\n", encoding="utf-8")
        (root / "CLAUDE.md").write_text("[rule](docs/rules/rule.md)\n", encoding="utf-8")
        (root / "AGENTS.md").write_text("[policy](CLAUDE.md)\n", encoding="utf-8")
        (root / "docs" / "源码结构.md").write_text("# 结构\n", encoding="utf-8")
        (root / "docs" / "开发与验证.md").write_text("# 开发\n", encoding="utf-8")
        (root / "docs" / "前端一致性.md").write_text("# 前端\n", encoding="utf-8")
        (root / "CONTRIBUTING.md").write_text("# 贡献\n", encoding="utf-8")
        (root / ".github" / "PULL_REQUEST_TEMPLATE.md").parent.mkdir(parents=True)
        (root / ".github" / "PULL_REQUEST_TEMPLATE.md").write_text("# PR\n", encoding="utf-8")
        skill = root / ".claude" / "skills" / "one"
        skill.mkdir(parents=True)
        (skill / "references").mkdir()
        (skill / "references" / "detail.md").write_text("# Detail\n", encoding="utf-8")
        (skill / "SKILL.md").write_text(
            '---\nname: "one"\ndescription: "d"\n---\n\n[detail](references/detail.md#detail)\n',
            encoding="utf-8",
        )
        overview = root / "docs" / "架构总览.md"
        overview.write_text(
            "# 总览\n\n## 14. 文档地图\n\n"
            "[a](a.md)\n[b](b.md)\n[r](rules/rule.md)\n"
            "[结构](源码结构.md)\n[开发](开发与验证.md)\n[前端](前端一致性.md)\n"
            "`docs/架构总览.md`\n`--group One`\n",
            encoding="utf-8",
        )
        clean = run(root)
        if clean != 0:
            print("自测失败：干净夹具应通过")
            return 1

        views = root / "src" / "Momoka.Shell" / "Views"
        views.mkdir(parents=True)
        (views / "AlphaBar.xaml").write_text("<Grid />\n", encoding="utf-8")
        frontend = root / "docs" / "前端一致性.md"
        frontend.write_text(
            "### 9.1 XAML 清单\n\n| 家族 | 全部 XAML 名称 |\n| --- | --- |\n"
            "| 样例 | `AlphaBar` |\n\n### 9.2 没有独立 XAML 的可见表面\n",
            encoding="utf-8",
        )
        inventory_failures, inventory_total = check_frontend_xaml_inventory(root)
        if inventory_failures or inventory_total != 1:
            print("自测失败：实际 XAML 与清单相等时不应报错")
            return 1
        frontend.write_text(
            "### 9.1 XAML 清单\n\n| 家族 | 全部 XAML 名称 |\n| --- | --- |\n"
            "| 样例 | `AlphaBar`、`AlphaBar`、`MissingView` |\n\n### 9.2 没有独立 XAML 的可见表面\n",
            encoding="utf-8",
        )
        inventory_failures, _ = check_frontend_xaml_inventory(root)
        if not any("重复登记" in failure for failure in inventory_failures) \
                or not any("不存在" in failure for failure in inventory_failures):
            print("自测失败：XAML 清单重复和失效项未被发现")
            return 1
        (views / "Extra.xaml").write_text("<Grid />\n", encoding="utf-8")
        frontend.write_text(
            "### 9.1 XAML 清单\n\n| 家族 | 全部 XAML 名称 |\n| --- | --- |\n"
            "| 样例 | `AlphaBar` |\n\n### 9.2 没有独立 XAML 的可见表面\n",
            encoding="utf-8",
        )
        inventory_failures, _ = check_frontend_xaml_inventory(root)
        if not any("漏登记" in failure and "Extra.xaml" in failure for failure in inventory_failures):
            print("自测失败：实际 XAML 漏登记未被发现")
            return 1

        features = skill / "features"
        features.mkdir()
        (features / "detail.md").write_text("# Detail\n", encoding="utf-8")
        (features / "README.md").write_text("[详情](detail.md)\n", encoding="utf-8")
        feature_failures, feature_total = check_feature_indexes(root)
        if feature_failures or feature_total != 1:
            print("自测失败：功能地图完整时不应报错")
            return 1
        (features / "README.md").write_text("# 功能地图\n", encoding="utf-8")
        feature_failures, _ = check_feature_indexes(root)
        if not any("detail.md" in failure for failure in feature_failures):
            print("自测失败：功能地图漏索引未被发现")
            return 1

        overview.write_text(
            "# 总览\n\n`src/Momoka.Core/Real.cs`\n`src/Momoka.Core/Missing.cs`\n"
            "`tools/real.ps1`\n`tools/missing.ps1`\n"
            "`src/components/external.js`\n`docs/shots/`\n"
            "`tests/danmaku-credential.test.mjs`\n`docs/不存在的文档.md`\n"
            "`--group Missing`\n`--group One 覆盖结构检查`\n\n"
            "```powershell\npowershell -File tools/real.ps1\npowershell -File tools/missing.ps1\n```\n\n"
            "## 14. 文档地图\n\n[a](a.md)\n",
            encoding="utf-8",
        )
        failures, _ = check_paths(root, [overview])
        expected = ("Missing.cs", "tools/missing.ps1", "docs/不存在的文档.md")
        if not all(any(fragment in failure for failure in failures) for fragment in expected):
            print("自测失败：断路径（含中文路径）未被发现")
            return 1
        if any("external.js" in failure or "shots" in failure or "danmaku" in failure for failure in failures):
            print("自测失败：外部或运行时路径被误报")
            return 1

        pull_request = root / ".github" / "PULL_REQUEST_TEMPLATE.md"
        pull_request.write_text("# PR\n`tools/missing-pr-check.ps1`\n", encoding="utf-8")
        pr_failures, _ = check_paths(root, [pull_request])
        if not any("tools/missing-pr-check.ps1" in failure for failure in pr_failures):
            print("自测失败：PR 模板中的仓库路径未被检查")
            return 1

        map_failures, _ = check_document_map(root)
        if not any("docs/b.md" in failure for failure in map_failures):
            print("自测失败：文档地图漏登记未被发现")
            return 1

        (root / "docs" / "rules" / "hidden.md").write_text("# Hidden\n", encoding="utf-8")
        rule_failures, _ = check_rule_index(root)
        if not any("hidden.md" in failure for failure in rule_failures):
            print("自测失败：规则未路由未被发现")
            return 1

        group_failures, _ = check_groups(root)
        if not any("Missing" in failure for failure in group_failures):
            print("自测失败：未登记的测试组未被发现")
            return 1
        if any("覆盖结构检查" in failure for failure in group_failures):
            print("自测失败：--group 后面的说明文字被误判为组名")
            return 1

        (skill / "SKILL.md").write_text("# no frontmatter\n", encoding="utf-8")
        skill_failures, _ = check_skills(root)
        if not any("frontmatter" in failure for failure in skill_failures):
            print("自测失败：技能缺少元数据未被发现")
            return 1

        (skill / "SKILL.md").write_text(
            '---\nname: "one"\ndescription: "d"\n---\n', encoding="utf-8"
        )
        index_failures, indexed = check_reference_indexes(root)
        if indexed != 1 or not any("references/detail.md" in failure for failure in index_failures):
            print("自测失败：主文件漏索引参考文档未被发现")
            return 1
        link = "[detail](references/detail.md)"
        for example in (f"`{link}`", f"```md\n{link}\n```", f"~~~\n{link}\n~~~",
                        f"````md\n```\n{link}\n````", f"~~~\n    ~~~\n{link}\n~~~",
                        "[other](references/detail.md.bak)", f"!{link}"):
            (skill / "SKILL.md").write_text(example, encoding="utf-8")
            if not check_reference_indexes(root)[0]:
                print(f"自测失败：示例被误认成索引 {example!r}")
                return 1
        (skill / "SKILL.md").write_text(
            '---\nname: "one"\ndescription: "d"\n---\n\n```md\n~~~\n````\n[detail](./references/detail.md#detail)\n',
            encoding="utf-8",
        )
        index_failures, _ = check_reference_indexes(root)
        if index_failures:
            print("自测失败：主文件已索引参考文档仍被误报")
            return 1
    print("Agent 文档检查自测通过：PR 模板断路径、文档断路径、地图漏项、规则漏路由、测试组名、技能元数据缺失、参考文档漏索引、功能地图漏索引和前端 XAML 清单重复/漏项/失效都会失败。")
    return 0


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--root", default=str(Path(__file__).resolve().parent.parent))
    parser.add_argument("--self-test", action="store_true")
    arguments = parser.parse_args()
    if arguments.self_test:
        return self_test()
    return run(Path(arguments.root).resolve())


if __name__ == "__main__":
    raise SystemExit(main())
