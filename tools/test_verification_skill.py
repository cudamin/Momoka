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

    def test_motion_history_links_reproductions_to_a_unique_batch(self) -> None:
        branch = "codex/ui-motion-9e7f"
        archive = ROOT / "docs/archive/progress"
        notes = (section for path in (ROOT / "PROGRESS.md", *archive.glob("PROGRESS-*.md"))
                 for section in re.split(r"(?m)^# ", read(path)))
        note = next((item for item in notes if branch in item and "resume0631-red/weak" in item), "")
        self.assertRegex(note, r"旧值.*匿名夹具预置.*负对照.*全局恢复前六份匿名快照")
        self.assertRegex(note, r"play-35\.json.*play-55\.json.*Palette\.xbf.*高对比度资源模拟")
        self.assertRegex(note, r"resume0631-player/before/raw.*匿名控制句柄.*改动前")
        self.assertRegex(note, r"resume0631-reset/selected.*runtime0718-a1-scenes/selected.*14/24.*24/24.*12/12")
        self.assertRegex(note, r"library-route\.json.*索引 79.*五列变三列.*键盘焦点一致.*filter-return\.txt.*10 项")
        self.assertRegex(note, r"comparison\.json.*复原的文件摘要.*超时.*不能据文件一致判定实屏通过")
        self.assertRegex(note, r"runtime0718-b0-scenes/playback.*14/15.*超时.*32 次.*test-uosc\.log.*4 项失败")
        self.assertRegex(note, r"runtime0718-b1-scenes/playback.*精简档取消失败.*runtime0718-d0-scenes/playback.*108 × 40 DIP.*15/16.*14 处.*104/104.*104/108")
        self.assertRegex(note, r"runtime0718-b1-scenes/metadata.*14/14.*直接创建.*more-forms-r2.*三次.*超时.*无主屏图.*键鼠取消另验")
        self.assertRegex(note, r"search-pair-1100\.txt.*search-pair-760\.txt.*32 DIP.*36 DIP.*1/3.*mp-history-paging\.txt.*零写入.*31 条.*30 条.*41/42")
        self.assertRegex(note, r"search-contrast-light-Normal-screen\.png.*改前.*S01E20.*1040、600、360 DIP.*83 × 36 DIP.*移位数.*0")
        self.assertRegex(note, r"runtime0718-d0r6-scenes/selection-surfaces.*首帧前.*selection-hosts.*more-forms.*均无可用截图.*1/3")
        self.assertRegex(note, r"runtime0718-d0r4-scenes/more-forms.*空引用.*13/14.*0 DIP.*158 DIP.*命中仍通过")
        self.assertRegex(note, r"runtime0718-ds1r5-scenes/playback.*15/17.*360 DIP.*player-version-menu\.json.*player-skip-layout\.txt.*51 个位置.*1 DIP.*自然帧率")
        batch = re.search(r"待交付批次第 (\d+) 条", note)
        self.assertIsNotNone(batch)
        entries = re.split(r"(?m)^### ", read(ROOT / "docs/待交付批次.md"))
        matches = [item for item in entries if item.startswith(batch[1] + ". ")]
        self.assertEqual(len(matches), 1)
        for term in (branch, "library-return", "filter-return", "motion-preferences",
                     "design-tokens", "poster-contrast", "playback", "test-uosc.py", "more-forms",
                     "metadata", "shortcuts", "InspectMoreFormsReference", "InspectMoreFormsInput",
                     "selection-surfaces", "selection-hosts", "InspectSelectionSurfaces", "InspectSelectionHosts", "moviepilot-resources"):
            self.assertIn(term, matches[0])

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
        self.assertRegex(drive, r"搜索资源.*主操作.*文件统计.*展开.*筛选")
        self.assertRegex(drive, r"拖动.*窗口.*中间帧.*detail-drag")
        self.assertRegex(limits, r"`moviepilot-subscription-detail`.*封面在左.*右侧徽标.*顶边.*首个可播.*电影.*刷新")
        self.assertIn("统计失败", limits)
        self.assertIn("同一行", limits)
        self.assertRegex(limits, r"`moviepilot`.*零入库.*字幕")
        self.assertRegex(limits, r"(?:不|禁止|勿).*探针.*人工输入.*真实播放")

    def test_subscription_guidance_distinguishes_files_account_and_playback(self) -> None:
        detail = read(ROOT / "docs/MoviePilot订阅.md")
        self.assertRegex(detail, r"分集剧照最大为 144×81 DIP.*订阅季.*不足 320 DIP.*图下")
        self.assertRegex(detail, r"普通媒体详情单集入口不追加关键词.*自动筛集")
        self.assertRegex(detail, r"订阅季中已播出的集.*搜索资源.*剧名 S0x E0x")
        self.assertRegex(detail, r"订阅进度.*total_episode.*lack_episode.*入库")
        self.assertRegex(detail, r"未入库.*待入库.*缺集.*未播出")
        self.assertRegex(detail, r"统计无效.*电影.*零号.*不推断.*有效.*episodes.*订阅范围.*缺集")
        self.assertRegex(detail, r"零入库.*搜索资源.*电影.*继续播放")
        self.assertRegex(detail, r"统计失败.*重试.*写入")
        self.assertRegex(detail, r"取消订阅.*最后一次.*入库.*更新时间")
        for source in ("MediaDetailView.vue", "SubscribeFilesDialog.vue", "useMediaSubscribe.ts", "query.py"):
            self.assertRegex(detail, rf"github\.com/jxxghp/MoviePilot(?:-Frontend)?/blob/[0-9a-f]{{40}}/[^ )]+/{re.escape(source)}#L\d+")
        self.assertIn("moviepilot-subscription-detail", detail)
        for path in ("架构总览", "前端一致性"):
            text = read(ROOT / "docs" / f"{path}.md")
            self.assertRegex(text, r"订阅详情.*搜索资源.*高对比度")
        self.assertRegex(read(ROOT / "docs/后端能力矩阵.md"), r"订阅详情.*Emby.*Jellyfin.*当前账号.*可播放")

    def test_subscription_action_labels_and_movie_changes(self) -> None:
        detail = read(ROOT / "docs/MoviePilot订阅.md").split("## 订阅与详情", 1)[1].split("\n## ", 1)[0]
        for pattern in (
            r"首个可播集.*播放第 N 集.*继续第 N 集",
            r"六个操作.*集号.*E1.*图标.*电影.*集号.*悬停.*读屏",
            r"搜索资源.*预告片.*更多.*菜单.*次操作.*高亮",
            r"电影.*取消订阅.*心形.*文字.*同色",
            r"编辑器.*取消.*成功.*订阅按钮.*标记",
            r"电影.*点击.*已完成.*只刷新.*相反操作",
            r"正片.*父级.*队列.*原账号.*读取前.*用户状态.*权限版本.*切换账号.*重新匹配",
        ):
            with self.subTest(pattern=pattern):
                self.assertTrue(re.search(pattern, detail), f"订阅详情缺少操作说明 {pattern}")

    def test_movie_review_preserves_the_original_intent_and_account(self) -> None:
        detail = read(ROOT / "docs/MoviePilot订阅.md").split("## 订阅与详情", 1)[1].split("\n## ", 1)[0]
        for pattern in (
            r"点击.*订阅编号.*洗版模式.*只刷新.*相反操作",
            r"电影.*回执不明.*没有订阅编号.*核对后继续.*下载任务.*已核对，允许继续.*不重发",
            r"重读.*解除.*电影.*当前订阅编号.*限制",
            r"确认时没有编号.*新出现的编号.*单独核对",
            r"取消确认.*离页.*切回原账号.*保留.*限制",
            r"核对.*编号.*模式.*新记录.*取消已生效.*旧编号",
        ):
            with self.subTest(pattern=pattern):
                self.assertTrue(re.search(pattern, detail), f"电影核对说明缺少 {pattern}")

    def test_subscription_playback_permissions_and_season_scope(self) -> None:
        guide = read(ROOT / "docs/MoviePilot订阅.md")
        self.assertRegex(guide, r"电影.*缺少零号记录.*入库状态未知.*搜索资源")
        detail = guide.split("## 订阅与详情", 1)[1].split("\n## ", 1)[0]
        self.assertRegex(detail, r"播放权限.*离线.*虚拟.*入库.*可播.*连播队列")
        self.assertRegex(detail, r"切换账号.*同一账号.*重新匹配")
        files = guide.split("## 入库与缺集", 1)[1].split("\n## ", 1)[0]
        self.assertRegex(files, r"剧集组.*季号.*同时匹配.*文件统计.*同号季")
        self.assertRegex(files, r"start_episode.*total_episode.*季标题.*未入库.*待入库.*缺集")
        self.assertRegex(files, r"电影.*零号.*待入库.*缺集.*筛选")
        self.assertRegex(files, r"筛选.*不影响.*首个可播集")

    def test_subscription_statistics_distinguish_empty_filter_from_missing_range(self) -> None:
        files = read(ROOT / "docs/MoviePilot订阅.md").split("## 入库与缺集", 1)[1].split("\n## ", 1)[0]
        self.assertRegex(files, r"本季订阅.*目标.*已入库.*当前账号可播")
        self.assertRegex(files, r"筛选结果为空.*切回.*全部")
        self.assertRegex(files, r"集数范围.*统计失败.*收起筛选.*连接有效.*刷新文件统计")

    def test_subscription_file_sources_and_playback_fallback(self) -> None:
        detail = read(ROOT / "docs/MoviePilot订阅.md")
        files = detail.split("## 入库与缺集", 1)[1].split("\n## ", 1)[0]
        upstream = ("https://github.com/jxxghp/MoviePilot/blob/"
                    "e17fbc14a0406ae5c0848a1f644bd232ba4f56b2/app/chain/subscribe/query.py")
        for symbol, lines in (("_append_subscribe_library_files", "L516-L541"),
                              ("_append_subscribe_media_servers", "L615-L669")):
            with self.subTest(source=symbol):
                self.assertIn(f"[{symbol}]({upstream}#{lines})", files)
        self.assertRegex(files, r"单集编号.*整部剧.*路径.*分属两条记录")
        for document in ("MoviePilot订阅", "后端能力矩阵"):
            with self.subTest(document=document):
                evidence = next((line for line in read(ROOT / f"docs/{document}.md").splitlines()
                                 if "itemid" in line and "默认组" in line), "")
                self.assertRegex(evidence, r"电影.*默认组.*服务器类型.*当前连接一致.*当前账号.*itemid.*重新查询")
                self.assertRegex(evidence, r"路径.*吻合.*季号.*集号")
                self.assertRegex(evidence, r"非默认组.*唯一路径.*不.*itemid")

    def test_subscription_facts_order_and_reading_surface(self) -> None:
        for document in ("MoviePilot订阅", "前端一致性"):
            with self.subTest(document=document):
                facts = next((line for line in read(ROOT / f"docs/{document}.md").splitlines()
                              if "960 DIP" in line and "资料卡" in line), "")
                self.assertRegex(facts, r"正文可用宽度.*960 DIP.*右侧栏.*窄窗.*季与剧集.*资料卡.*演员阵容.*推荐.*电影.*正文开头")
        surfaces = read(ROOT / "docs/前端一致性.md")
        reading = next((line for line in surfaces.splitlines() if "订阅详情" in line and "EgWindowBrush" in line), "")
        self.assertRegex(reading, r"窄窗.*EgWindowBrush.*亮部.*760 DIP.*921\.6 DIP.*剧照.*预告.*淡入")

    def test_subscription_redesign_record_maps_evidence_to_rechecks(self) -> None:
        branch = "codex/mp-subscription-design-27fe"
        archive = ROOT / "docs/archive/progress"
        notes = [section for path in (ROOT / "PROGRESS.md", *archive.glob("PROGRESS-*.md"))
                 for section in re.split(r"(?m)^# ", read(path)) if branch in section]
        note = next((item for item in notes if "scene-dark-1240-screen.png" in item), "")
        self.assertTrue(note, "订阅详情的同素材对照和实际操作记录缺失")
        for evidence in ("before/film", "review/options.png", "detail-drag.txt", "选季", "搜索字幕", "文件统计",
                         "7429eec7", "jellyfin-fallback", "alignment-green", "menu-red", "editor-sync",
                         "owner-test", "filters-b-SubscriptionIdentityTests.log", "349124dc", "fcb71e31",
                         "header-moviepilot-", "forbidden-run.log", "queue-b-related", "验收报告.md"):
            self.assertIn(evidence, note)
        number = re.search(r"待交付批次第 (\d+) 条", note)
        self.assertIsNotNone(number)
        self.assertNotIn(number[1], ("304", "314"), "Plex 媒体库目录和浏览性能的批次号不能复用")
        merge = next((item for item in notes if "mp-related4/summary.json" in item), "")
        self.assertIn(f"待交付批次第 {number[1]} 条", merge)
        for evidence in ("ca03b277", "40/43", "38/40", "6043/6059", "detail-drag.txt", "english-supplement-02.log"):
            self.assertIn(evidence, merge)
        entries = re.split(r"(?m)^### ", read(ROOT / "docs/待交付批次.md"))
        matches = [item for item in entries if item.startswith(number[1] + ". ")]
        self.assertEqual(1, len(matches), "进展引用的批次必须唯一")
        entry = matches[0]
        self.assertIn(branch, entry)
        for change in ("7429eec7", "86df5aa6", "fcb71e31", "349124dc", "ca03b277"):
            self.assertIn(change, entry)
        self.assertIn("已合入本地 master", entry)
        self.assertRegex(entry, r"mp-related4.*新增.*首页 MP 订阅库入口.*760 DIP.*截断.*保留原基线")
        self.assertRegex(entry, r"真实拖窗.*中间帧.*英文整页.*宽窄双场景")
        self.assertRegex(entry, r"-All -IncludeExternal.*自检隔离.*系统通知.*闸门 3")
        suites = read(ROOT / "tools/regression-suites.json")
        for suite in ("Momoka.SubscriptionIdentityTests", "Momoka.SubscriptionEditorTests", "Momoka.SearchLifetimeTests"):
            self.assertIn(suite, entry)
            self.assertIn(f'"{suite}"', suites)
        commands = read(ROOT / "tests/Momoka.Tests/TestFixtureCommands.cs")
        for command in ("moviepilot-subscription-page-state-fixture", "moviepilot-episode-group-playback-fixture",
                        "moviepilot-subscription-fixture"):
            self.assertIn(command, entry)
            self.assertIn(f'"{command}"', commands)
        sections = read(ROOT / "src/Momoka.Core/Infrastructure/ShellProbeSections.cs")
        for section in ("moviepilot-subscription-detail", "detail-cards", "moviepilot-detail-delete"):
            self.assertIn(section, entry)
            self.assertIn(f'"{section}"', sections)
        self.assertRegex(entry, r"零入库.*搜索资源.*电影.*继续播放")
        self.assertRegex(entry, r"轮播.*TMDB.*超时")
        self.assertRegex(entry, r"Jellyfin.*itemid.*路径.*非默认组")
        self.assertRegex(entry, r"编辑器.*取消.*只刷新.*回执不明.*不重发")
        self.assertRegex(entry, r"筛选结果为空.*全部.*统计失败.*刷新文件统计")
        self.assertRegex(entry, r"中英文.*菜单.*高亮")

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

    def test_appearance_recipe_covers_focus_color_drafts_and_profile_restoration(self) -> None:
        settings = read(FEATURES / "settings-search.md")
        self.assertLessEqual({"界面基础字号", "HtmlColorHexBox"}, set(HANDLE.findall(settings)))
        drive, limits = settings.split("## Driving it with Computer Use", 1)[1].split("## Gotchas", 1)
        self.assertNotIn("AppearanceAdvanced", settings)
        self.assertIn("常驻高级分组的搜索定位", read(ROOT / "docs/开发与验证.md"))
        self.assertRegex(drive, r"常驻.*主页.*界面基础字号.*回车.*界面.*滚动.*焦点")
        self.assertRegex(drive, r"跟随系统.*浅色.*深色.*#12.*错误.*对比度调整后.*取消.*默认.*完成")
        self.assertRegex(drive, r"字号.*20.*12.*恢复字号.*14.*关闭分开.*共用.*再开启.*恢复当前外观.*透明效果")
        self.assertIn("匿名窗口", limits)
        self.assertIn("实际按键映射", limits)

    def test_appearance_docs_separate_legacy_palettes_from_current_modes(self) -> None:
        shell = SKILL.parent.parent / "momoka-winui-shell"
        for path in (shell / "SKILL.md", shell / "references/materials.md", SKILL.parent / "references/winui-validation.md"):
            with self.subTest(path=path):
                guide = read(path).lower()
                self.assertNotIn("five fixed dark palettes", guide)
                self.assertIn("legacy palette", guide)
        surfaces = read(ROOT / "docs/前端一致性.md")
        self.assertRegex(surfaces, r"InterfaceTypography.*基础字号 ÷ 14.*Windows 文字缩放.*DPI.*图标、字幕和弹幕")
        self.assertRegex(surfaces, r"颜色与显示.*高级.*界面偏好.*常驻.*EgSettingRowStyle.*默认不.*分隔线.*隐藏功能下方说明")
        self.assertRegex(surfaces, r"HtmlColorPicker.*对比度调整后.*完成.*轻关闭.*旧详情背景和按钮颜色")
        self.assertRegex(surfaces, r"首次开启.*共用值.*关闭后.*再开启.*恢复当前外观.*保留颜色模式")
        self.assertRegex(surfaces, r"界面偏好.*UI 动画.*遵循 Windows 动画设置")
        self.assertRegex(read(ROOT / "docs/架构总览.md"), r"缺少 `Appearance`.*才迁移.*深色偏好.*系统浅色配色")
        self.assertIn("UiThemes.All", read(ROOT / "docs/rules/验证与交付.md"))
        self.assertIn("features/settings-search.md", read(SKILL.parent.parent / "momoka-runtime-proof/features/settings.md"))
        for file in ("AppearanceSettings.cs", "SettingsViewModel.Shortcuts.cs", "ShortcutFilterOption.cs"):
            self.assertIn(file, read(ROOT / "docs/源码结构.md"))

    def test_skip_button_stays_clear_of_volume_in_short_windows(self) -> None:
        guide = read(ROOT / "docs/开发与验证.md")
        roles = read(ROOT / "docs/前端一致性.md")
        self.assertRegex(roles, r"集成播放页的跳过片头和片尾.*14.*间隔 8 DIP.*14 DIP.*8 DIP.*最小高度 40 DIP"
                                r".*EgPlayerControlCornerRadius.*1\.3 倍.*12 DIP.*20 DIP.*RailPlacement"
                                r".*上移.*缩短滑杆.*逐步左移.*不移动音量热区")
        recipe = next((s for s in guide.splitlines() if s.startswith("- **集成跳过按钮用例**")), "")
        self.assertNotIn("21／27.3", recipe)
        self.assertRegex(recipe, r"playback.*1100×680.*760×500.*UIA.*40 DIP.*20 DIP.*12 DIP.*1\.3 倍"
                                 r".*560×360.*320×300.*临界值.*英文标题字号加倍.*不压音量条.*重合")
        self.assertRegex(recipe, r"命中区固定.*精简档只淡入.*关闭档.*UIA Invoke.*按键处理器.*回车.*Delete.*Esc.*暂停.*十五秒"
                                 r".*-screen\.png.*主屏截图.*-render\.png.*渲染图.*只检查姿态"
                                 r".*player-skip-layout\.txt.*独占 uosc 与真实媒体播放另验")

    def test_shortcut_recipe_distinguishes_text_filter_and_binding_reset(self) -> None:
        settings = read(FEATURES / "settings-search.md")
        self.assertLessEqual({"快捷键分类", "搜索快捷键", "ClearShortcutSearchButton"}, set(HANDLE.findall(settings)))
        self.assertRegex(settings, r"搜索框.*Tab.*已选分类.*按键框.*Shift\+Tab.*清空筛选")
        self.assertRegex(settings, r"方向键.*Home.*End.*回车.*空格")
        self.assertRegex(settings, r"Alt \+ \[.*字幕缩小.*播放与进度.*0 项.*长按快进倍速.*1 项.*清空筛选.*焦点")
        self.assertRegex(settings, r"按键框.*回车.*Ctrl\+F9.*冲突.*取消.*替换.*静音.*清除快捷键.*恢复默认快捷键")
        self.assertRegex(settings, r"截图.*全局搜索框.*长按快进倍速.*提交.*局部筛选.*焦点")
        self.assertRegex(settings, r"启用弹幕.*改绑.*关闭.*隐藏.*全部.*重新开启.*绑定.*恢复")
        guide = read(ROOT / "docs/弹幕与快捷键.md")
        self.assertRegex(guide, r"加号.*方向箭头.*当前绑定.*默认 →")
        self.assertRegex(guide, r"× 只清空文字.*清空筛选.*全部.*焦点回到搜索框")
        self.assertRegex(guide, r"取交集.*只统计可改绑动作.*跨度和倍速.*1 项")
        self.assertRegex(guide, r"Tab.*已选分类.*方向键.*Home.*End.*清空筛选.*Shift\+Tab")
        self.assertRegex(guide, r"弹幕.*隐藏.*保留绑定.*全部.*恢复可用")
        self.assertRegex(guide, r"快捷键页.*即时筛选.*旧行.*淡出副本.*其他设置")
        self.assertRegex(guide, r"改绑或清除.*录制框.*清除按钮.*焦点.*搜索框.*不抢")
        self.assertIn("settings-appearance-evidence.txt", read(ROOT / "docs/开发与验证.md"))
        self.assertIn("-Section settings,shortcuts -Strict -CopyScreenshots", read(ROOT / "docs/开发与验证.md"))
        self.assertIn("快捷键分类随可用动作更新", read(ROOT / "docs/后端能力矩阵.md"))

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
