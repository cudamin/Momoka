"""Validate the maintained Momoka verification recipe, not product runtime behavior.

Run: py tools/test_verification_skill.py
Checks the real skill/map and mutation counterexamples without launching the application.
"""
from __future__ import annotations

import re
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
SKILL = ROOT / ".claude/skills/momoka-verification/SKILL.md"
FEATURES = SKILL.parent / "features"
HEADINGS = [
    "Sub-features",
    "How to get to it (user POV)",
    "Driving it with Computer Use",
    "Gotchas",
]
LINK = re.compile(r"!?\[[^\]]*\]\(([^)#]+)(?:#[^)]*)?\)")
HANDLE = re.compile(r"(?:AutomationId|AccessibleName):\s*`([^`]+)`")


def read(path: Path) -> str:
    return path.read_text(encoding="utf-8-sig")


def validate_feature(path: Path, content: str) -> list[str]:
    """Reject an unusable recipe and resolve its documented controls against its sources."""
    issues = []
    if re.findall(r"^## (.+)$", content, re.MULTILINE) != HEADINGS:
        issues.append("four ordered feature sections are required")
    if not re.search(r"^## Driving it with Computer Use\s+Preconditions:", content, re.MULTILINE):
        issues.append("drive preconditions are required")
    if len(re.findall(r"^- `[^`]+`", content, re.MULTILINE)) < 3:
        issues.append("feature cases need stable IDs")
    if re.search(r"element_index\s*:\s*\d+", content):
        issues.append("UI indexes must come from the current observation")

    sources = []
    for link in LINK.findall(content):
        if "://" in link or link.startswith("mailto:"):
            continue
        target = (path.parent / link).resolve()
        if not target.is_file():
            issues.append(f"missing link: {link}")
        elif target.suffix in (".cs", ".xaml"):
            sources.append(read(target))
    if not sources:
        issues.append("the recipe must link its control source")
    source = "\n".join(sources)
    handles = HANDLE.findall(content)
    if not handles:
        issues.append("the recipe needs at least one stable control handle")
    for handle in handles:
        # These recipes document literal ID/name values. Resolving the string in the linked
        # current source detects renamed or invented handles without asserting UI availability.
        if f'"{handle}"' not in source:
            issues.append(f"unknown control handle: {handle}")
    return issues


class VerificationSkillTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls) -> None:
        cls.skill = read(SKILL)
        cls.index = read(FEATURES / "README.md")
        cls.recipes = sorted(path for path in FEATURES.glob("*.md") if path.name != "README.md")
        cls.example = FEATURES / "dialogs.md"
        cls.example_text = read(cls.example)

    def test_skill_registers_and_routes_to_map(self) -> None:
        self.assertRegex(self.skill, r'\A---\s+name:\s*["\']?momoka-verification["\']?\s+description:\s*[^\n]+\n---')
        self.assertIn("features/README.md", self.skill)
        for section in ("Launch", "Doctor", "Drive", "Evidence", "Cleanup", "Helpers"):
            with self.subTest(section=section):
                self.assertRegex(self.skill, rf"(?m)^## {section}\s*$")

    def test_documented_lifecycle_commands_have_the_shipped_entry(self) -> None:
        helper = SKILL.parent / "scripts/control.ps1"
        self.assertTrue(helper.is_file(), "the command helper must be shipped")
        self.assertIn("scripts/control.ps1", self.skill)
        for action in ("Start", "Doctor", "Cleanup"):
            with self.subTest(action=action):
                self.assertRegex(self.skill, rf"-Action\s+{action}\b")
        self.assertIn("--probe-shell inspect --screen=-2", self.skill)
        self.assertIn("artifacts/verification", self.skill)

    def test_development_guide_routes_to_the_maintained_recipe(self) -> None:
        guide = read(ROOT / "docs/开发与验证.md")
        for target in ("../.claude/skills/momoka-verification/SKILL.md#launch",
                       "../.claude/skills/momoka-verification/features/README.md"):
            with self.subTest(target=target):
                self.assertIn(target.split("#", 1)[0], LINK.findall(guide))
        self.assertIn("tools/test-verification-control.ps1", guide)
        self.assertIn("py tools/test_verification_skill.py", guide)

    def test_index_covers_every_seed_recipe(self) -> None:
        self.assertGreaterEqual(len(self.recipes), 3)
        self.assertLessEqual(len(self.recipes), 5)
        indexed = {link for link in LINK.findall(self.index) if link.endswith(".md") and "/" not in link}
        self.assertEqual(indexed, {path.name for path in self.recipes})
        self.assertIn("待验", self.index)
        self.assertIn("未覆盖", self.index)

    def test_all_real_recipes_have_current_controls_and_complete_structure(self) -> None:
        for path in self.recipes:
            with self.subTest(recipe=path.name):
                self.assertEqual(validate_feature(path, read(path)), [])

    def test_moviepilot_detail_recipe_covers_cancel_search_and_evidence_limits(self) -> None:
        detail = read(FEATURES / "detail-view.md")
        self.assertRegex(self.index, r"\(detail-view\.md\).*`InspectMoviePilotDetail`")
        self.assertIn("`mp-subscription-detail`", detail)
        entry = next((line for line in detail.splitlines() if "InspectMoviePilotDetail" in line), "")
        self.assertLessEqual({"InspectMoviePilotDetail", "搜索资源", "更多"}, set(HANDLE.findall(entry)))
        self.assertIn("MoviePilotSubscriptionPage.xaml", entry)

        drive, limits = detail.split("## Driving it with Computer Use", 1)[1].split("## Gotchas", 1)
        self.assertRegex(drive, r"MoviePilot.*选季.*关闭.*重开.*取消.*可用")
        self.assertRegex(drive, r"搜索资源.*搜索字幕.*取消.*选站.*菜单")
        self.assertRegex(limits, r"MP 订阅操作.*搜索页.*MP 订阅详情.*结束检查.*没有可播放")
        self.assertRegex(drive, r"封面右侧的入库徽标")
        self.assertRegex(limits, r"`moviepilot-subscription-detail`.*封面在左.*右侧徽标.*顶边.*播放键.*底边.*刷新")
        self.assertRegex(limits, r"`moviepilot`.*零入库.*字幕")
        self.assertRegex(limits, r"(?:不|禁止|勿).*探针.*人工输入.*真实播放")

    def test_integrated_notice_recipes_distinguish_shortcut_and_material_scope(self) -> None:
        settings = read(FEATURES / "settings-search.md")
        playback = read(ROOT / ".claude/skills/momoka-runtime-proof/features/playback.md")
        guide = read(ROOT / "docs/弹幕与快捷键.md")
        surfaces = read(ROOT / "docs/前端一致性.md")
        self.assertIn("settings-shortcut-dismiss-notice", settings)
        self.assertIn("搜索快捷键", HANDLE.findall(settings))
        self.assertIn("退出全屏 / 退出播放」与「关闭提示", settings)
        self.assertIn("按一次 Esc 只关闭顶部提示", playback)
        self.assertIn("「关闭提示」默认用 Esc，仅在集成播放器显示顶部提示时生效", guide)
        self.assertIn("按住不放不会退出全屏或停止播放", guide)
        self.assertIn("顶部提示 → 跳过提示 → 普通动作", guide)
        self.assertIn("-Section shortcuts -CopyScreenshots", guide)
        self.assertIn("-Section settings,playback -CopyScreenshots", guide)
        self.assertRegex(surfaces, r"仅弹幕匹配失败提示使用 `EgFrostBrush` 应用内亚克力.*普通警告沿用系统警告底色.*实色回退")

    def test_missing_section_is_rejected(self) -> None:
        broken = self.example_text.replace("## Gotchas", "### Gotchas")
        self.assertIn("four ordered feature sections are required", validate_feature(self.example, broken))

    def test_missing_preconditions_are_rejected(self) -> None:
        broken = self.example_text.replace("Preconditions:", "Preparation:")
        self.assertIn("drive preconditions are required", validate_feature(self.example, broken))

    def test_invented_control_is_rejected(self) -> None:
        broken = self.example_text.replace("AutomationId: `InspectOutsideDismiss`", "AutomationId: `UnknownVerificationButton`")
        self.assertIn("unknown control handle: UnknownVerificationButton", validate_feature(self.example, broken))

    def test_broken_source_link_is_rejected(self) -> None:
        broken = self.example_text.replace("ShellNavigationProbe.Inspect.cs", "NoVerificationSource.cs")
        issues = validate_feature(self.example, broken)
        self.assertTrue(any(issue.startswith("missing link:") for issue in issues))
        self.assertIn("the recipe must link its control source", issues)

    def test_cached_ui_index_is_rejected(self) -> None:
        broken = self.example_text + "\n`sky.click({element_index: 12})`\n"
        self.assertIn("UI indexes must come from the current observation", validate_feature(self.example, broken))

    def test_case_without_stable_control_is_rejected(self) -> None:
        broken = HANDLE.sub("control named by position", self.example_text)
        self.assertIn("the recipe needs at least one stable control handle", validate_feature(self.example, broken))


if __name__ == "__main__":
    unittest.main(verbosity=2)
