"""Check the executable claims in agent-facing documentation.

Run: py tools/check-agent-docs.py --root .
Test: py tools/check-agent-docs.py --self-test
This only reads files. It never builds, launches the application, publishes, or changes a branch.

Agent-facing text earns its place when a wrong edit breaks a check. This tool covers the
claims that can be decided from the working tree: repository paths mentioned in inline code
or used as the command in a PowerShell block, every docs/*.md being reachable from the
document map, every rule file being routed from CLAUDE.md, every skill declaring its
name and description, each guide and skill indexing its reference documents, every
feature README indexing its feature pages, and the frontend XAML inventory matching the
actual Views/*.xaml set.
Product decisions, visual judgements and "why" explanations cannot be checked here and stay
as text.
"""
from __future__ import annotations

import argparse
import re
import tempfile
from collections.abc import Iterator
from pathlib import Path

from doc_links import FENCE, link_targets, reference_links, visible_lines

POLICY = "CLAUDE.md"
AGENTS = "AGENTS.md"
OVERVIEW = "docs/架构总览.md"
FRONTEND = "docs/前端一致性.md"
RULE_DIR = "docs/rules"
SKILL_DIR = ".claude/skills"
GUIDE_DIR = "docs/guides"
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
# \w 覆盖中文等 Unicode 字母，让 docs/源码结构.md 这类内联路径也参与存在性校验；
# 仍排除空白、通配符、锚点和命令参数，避免把命令示例当成单一路径。
CLEAN = re.compile(r"^[\w./\-]+$")
GROUP = re.compile(r"--group\s+((?:[A-Za-z_][A-Za-z0-9_.]*\s*)+)")


def agent_docs(root: Path) -> list[Path]:
    files = [root / name for name in SCOPE]
    files += sorted((root / RULE_DIR).glob("*.md"))
    for directory in (SKILL_DIR, GUIDE_DIR):
        files += sorted((root / directory).rglob("*.md"))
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
                if match[1].startswith(fence) and not match[2].strip():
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
    linked = reference_links(overview, "14. 文档地图")
    docs = sorted((root / "docs").glob("*.md"))
    failures = [
        f"{OVERVIEW}: 文档地图未登记 docs/{doc.name}"
        for doc in docs
        if doc != overview and doc.name not in linked
    ]
    return failures, len(docs)


def check_rule_index(root: Path) -> tuple[list[str], int]:
    policy = root / POLICY
    if not policy.is_file():
        return [f"{POLICY}: 缺少项目规则指引"], 0
    linked = reference_links(policy, "按改动内容查阅规则")
    rules = sorted((root / RULE_DIR).glob("*.md"))
    failures = [
        f"{POLICY}: 请在「按改动内容查阅规则」添加 [{rule.stem}]({RULE_DIR}/{rule.name})"
        for rule in rules
        if f"{RULE_DIR}/{rule.name}" not in linked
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
        end = next((i for i, line in enumerate(lines[1:], 1) if line.rstrip() == "---"), None)
        if end is None:
            failures.append(f"{relative}: 请以单独一行 --- 结束 YAML frontmatter")
            continue
        header = "\n".join(lines[1:end])
        name = re.search(r"^name:[ \t]*[\"']?([^\"'\n]+)", header, re.MULTILINE)
        description = re.search(r"^description:[ \t]*(.*)$", header, re.MULTILINE)
        if not name:
            failures.append(f"{relative}: frontmatter 缺少 name")
        elif name.group(1).strip() != skill.parent.name:
            failures.append(f"{relative}: name={name.group(1).strip()} 与目录名不一致")
        if not description or not description[1].strip(" \t\"'") or description[1].startswith("#"):
            failures.append(f"{relative}: frontmatter 缺少 description")
    return failures, len(skills)


def check_guide_index(root: Path) -> tuple[list[str], int]:
    directory = root / GUIDE_DIR
    index = directory / "README.md"
    if not index.is_file():
        return [f"{GUIDE_DIR}: 缺少开发专题索引"], 0
    targets = reference_links(index)
    failures = []
    topics = sorted(path for path in directory.iterdir() if path.is_dir())
    for topic in topics:
        entry = topic / "README.md"
        if not entry.is_file() or entry.relative_to(directory).as_posix() not in targets:
            failures.append(f"{GUIDE_DIR}/README.md: 请补齐专题入口 {topic.name}/README.md")
    for path in directory.rglob("SKILL.md"):
        failures.append(f"{path.relative_to(root).as_posix()}: 专题文档使用 README.md")
    return failures, len(topics)


def indexed_folders(root: Path, section: str) -> Iterator[tuple[Path, Path]]:
    for directory, entry in ((SKILL_DIR, "SKILL.md"), (GUIDE_DIR, "README.md")):
        for folder in sorted((root / directory).glob(f"*/{section}")):
            yield folder, folder.parent / entry


def check_reference_indexes(root: Path) -> tuple[list[str], int]:
    """Check reference links from each guide or skill."""
    failures: list[str] = []
    count = 0
    for references, entry in indexed_folders(root, "references"):
        relative_entry = entry.relative_to(root).as_posix()
        if not entry.is_file():
            failures.append(f"{relative_entry}: 缺少参考文档入口")
            continue
        targets = reference_links(entry)
        for reference in sorted(references.rglob("*.md")):
            if not reference.is_file():
                continue
            count += 1
            relative = reference.relative_to(entry.parent).as_posix()
            if relative not in targets:
                failures.append(f"{relative_entry}: 请添加 [{reference.stem}]({relative})")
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
    """Require every feature page to be reachable from its feature README."""
    failures: list[str] = []
    count = 0
    for features, entry in indexed_folders(root, "features"):
        readme = features / "README.md"
        relative_readme = readme.relative_to(root).as_posix()
        if not readme.is_file():
            failures.append(f"{relative_readme}: 缺少功能地图")
            continue
        if not entry.is_file() or "features/README.md" not in reference_links(entry):
            failures.append(f"{entry.relative_to(root).as_posix()}: 请添加 [功能地图](features/README.md)")
        targets = reference_links(readme)
        for feature in sorted(features.rglob("*.md")):
            if feature == readme:
                continue
            count += 1
            relative = feature.relative_to(features).as_posix()
            if relative not in targets:
                failures.append(f"{relative_readme}: 请添加 [{feature.stem}]({relative})")
    return failures, count


def check_progress(root: Path) -> tuple[list[str], int]:
    """Use the log's own dates so a clean checkout stays valid across month boundaries."""
    progress = root / "PROGRESS.md"
    if not progress.is_file():
        return ["请恢复 PROGRESS.md 及其归档索引"], 0
    text = progress.read_text(encoding="utf-8-sig")
    dates = [(number, match[1]) for number, line in visible_lines(text)
             if (match := re.match(r"^#{1,2} (\d{4}-\d{2})-\d{2}\b", line))]
    first_entry = dates[0][0] if dates else len(text.splitlines()) + 1
    index = link_targets("\n".join(text.splitlines()[:first_entry - 1]))
    volumes = sorted((root / "docs/archive/progress").glob("*.md"))
    failures = []
    months = set()
    for path in volumes:
        relative = path.relative_to(root).as_posix()
        match = re.fullmatch(r"PROGRESS-(\d{4}-(?:0[1-9]|1[0-2]))\.md", path.name)
        if not match:
            failures.append(f"{relative}: 进展分卷请使用 PROGRESS-YYYY-MM.md 和有效月份")
            continue
        months.add(match[1])
        if relative not in index:
            failures.append(f"PROGRESS.md: 请在记录前补 [{match[1]}]({relative})")
    current = max((month for _, month in dates), default="")
    for number, month in dates:
        if not 1 <= int(month[-2:]) <= 12:
            failures.append(f"PROGRESS.md:{number}: 请将 {month} 改为有效月份")
        elif month != current or month in months:
            failures.append(f"PROGRESS.md:{number}: 请将 {month} 的记录整卷归入 docs/archive/progress/PROGRESS-{month}.md")
            break
    return failures, len(volumes)


def run(root: Path) -> int:
    docs = agent_docs(root)
    failures: list[str] = []
    messages: list[str] = []
    for name, check in (
        ("路径", lambda: check_paths(root, docs)),
        ("文档地图", lambda: check_document_map(root)),
        ("进展归档", lambda: check_progress(root)),
        ("规则索引", lambda: check_rule_index(root)),
        ("测试组名", lambda: check_groups(root)),
        ("技能元数据", lambda: check_skills(root)),
        ("开发专题", lambda: check_guide_index(root)),
        ("参考索引", lambda: check_reference_indexes(root)),
        ("功能索引", lambda: check_feature_indexes(root)),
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
        policy = root / POLICY
        rule_heading = "## 按改动内容查阅规则\n"
        rule_link = "[rule](./docs/rules/rule.md#rule)"
        policy.write_text(rule_heading + rule_link + "\n", encoding="utf-8")
        (root / "AGENTS.md").write_text("[policy](CLAUDE.md)\n", encoding="utf-8")
        archive = root / "docs/archive/progress"
        archive.mkdir(parents=True)
        volume = archive / "PROGRESS-2026-11.md"
        volume.write_text("# 历史\n", encoding="utf-8")
        index = "[2026-11](docs/archive/progress/PROGRESS-2026-11.md)\n"
        progress = root / "PROGRESS.md"
        progress.write_text(index + "## 2026-12-01 记录\n", encoding="utf-8")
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
        if not check_reference_indexes(root)[0]:
            raise AssertionError("未发现缺失的参考文档入口 SKILL.md")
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
        topic = root / GUIDE_DIR / "sample"
        topic.mkdir(parents=True)
        guide_index = topic.parent / "README.md"
        entry = topic / "README.md"
        guide_index.write_text("# 开发专题\n", encoding="utf-8")
        entry.write_text("# Sample\n", encoding="utf-8")
        if not check_guide_index(root)[0]:
            raise AssertionError("未发现专题漏登记")
        guide_index.write_text("[Sample](sample/README.md)\n", encoding="utf-8")
        if check_guide_index(root) != ([], 1):
            raise AssertionError("专题索引应能找到唯一入口")
        clean = run(root)
        if clean != 0:
            print("自测失败：干净夹具应通过")
            return 1

        for invalid in ("<!-- " + index + " -->", "!" + index, index.replace("2026-11", "2026-10"),
                        index + "# 2026-11-30 旧记录\n## 2026-12-01 新记录\n",
                        index + "# 2026-13-01 月份无效\n", index + "# 2026-11-30 已归档\n"):
            progress.write_text(invalid, encoding="utf-8")
            if not check_progress(root)[0]:
                raise AssertionError(f"进展索引失效或混月未被发现：{invalid!r}")
        progress.write_text(index + "~~~\n## 2026-11-30 示例\n~~~\n# 2026-12-01 记录\n", encoding="utf-8")
        if check_progress(root)[0]:
            raise AssertionError("示例标题不属于进展记录")
        invalid_month = archive / "PROGRESS-2026-13.md"
        volume.rename(invalid_month)
        if not any("有效月份" in error for error in check_progress(root)[0]):
            raise AssertionError("进展归档接受了无效月份")
        invalid_month.rename(volume)

        for example in (rule_link + "\n" + rule_heading, rule_heading + "## 按任务选用技能\n" + rule_link,
                        rule_heading + "docs/rules/rule.md", rule_heading + "[x](docs/rules/rule.md.bak)",
                        rule_heading + "[x](docs/rules/rule.md#missing)", rule_heading + "!" + rule_link,
                        rule_heading + "~~~\n" + rule_link + "\n~~~", rule_heading + "<!--" + rule_link + "-->"):
            policy.write_text(example, encoding="utf-8")
            if not check_rule_index(root)[0]:
                raise AssertionError(f"无效规则入口被当成路由：{example!r}")
        policy.write_text(rule_heading + rule_link + "\n", encoding="utf-8")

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
        if not check_feature_indexes(root)[0]:
            raise AssertionError("未发现缺失的功能地图")
        (features / "README.md").write_text("[详情](./detail.md#detail)\n", encoding="utf-8")
        if not check_feature_indexes(root)[0]:
            raise AssertionError("功能地图在技能主文件中没有入口")
        with (skill / "SKILL.md").open("a", encoding="utf-8") as stream:
            stream.write("[地图](features/README.md)\n")
        feature_failures, feature_total = check_feature_indexes(root)
        if feature_failures or feature_total != 1:
            print("自测失败：功能地图完整时不应报错")
            return 1
        (features / "README.md").write_text("# 功能地图\n<!-- [详情](detail.md) -->\n", encoding="utf-8")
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
            "~~~~powershell\npowershell -File tools/real.ps1\n~~~\npowershell -File tools/missing.ps1\n~~~~\n\n"
            "## 14. 文档地图\n\n[a](a.md)\n![b](b.md)\n<!-- [b](b.md) -->\n",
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

        for bad_header in ("# no frontmatter\n", "---\nname: one\ndescription: d\n",
                           '---\nname: one\ndescription: ""\n---\n', "---\nname: one\ndescription:\nother: d\n---\n"):
            (skill / "SKILL.md").write_text(bad_header, encoding="utf-8")
            if not check_skills(root)[0]:
                raise AssertionError(f"未发现无效的技能元数据 {bad_header!r}")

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
                        "[other](references/detail.md.bak)", "[detail](references/detail.md#gone)",
                        f"<!--\n{link}\n-->", f"    {link}", f"\\{link}", f"!{link}",
                        f"---\nname: one\ndescription: '{link}'\n---", f"> ~~~\n> {link}\n> ~~~",
                        f"正文 `示例\n{link}\n`", f"~~~\n> ~~~\n{link}\n~~~",
                        "[bad](references/detail.md%23detail)", "[](references/detail.md)"):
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
        (topic / "SKILL.md").touch()
        if not check_guide_index(root)[0]:
            raise AssertionError("专题目录不应再注册技能")
        reference = topic / "references" / "details.md"
        reference.parent.mkdir()
        reference.write_text("`tools/lost.py`\n", encoding="utf-8")
        if not any("tools/lost.py" in item for item in check_paths(root, agent_docs(root))[0]):
            raise AssertionError("未检查专题中引用的工具")
        feature_map = topic / "features" / "README.md"
        feature_map.parent.mkdir()
        feature_map.write_text("[用例](case.md)\n", encoding="utf-8")
        (feature_map.parent / "case.md").touch()
        if not any("sample/README.md" in item for item in check_feature_indexes(root)[0]):
            raise AssertionError("未发现专题缺少功能地图入口")
        if not check_reference_indexes(root)[0]:
            raise AssertionError("未发现专题缺少参考链接")
        entry.write_text("[地图](features/README.md)\n[参考](references/details.md)\n", encoding="utf-8")
        if check_reference_indexes(root)[0] or any("sample/" in item for item in check_feature_indexes(root)[0]):
            raise AssertionError("完整的专题链接被误报")
    print("Agent 文档检查自测通过：专题漏项、PR 模板断路径、文档断路径、地图漏项、进展混月与归档漏索引、规则漏路由、测试组名、技能元数据缺失、参考文档漏索引、功能地图漏索引和前端 XAML 清单重复/漏项/失效都会失败。")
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
