"""Check the motion task plan and its acceptance coverage, without running WinUI."""
from pathlib import Path
import re
import unittest


DOCS = Path(__file__).resolve().parents[1] / "docs"
SPEC = DOCS / "界面微动效任务书.md"


class UiMotionSpecTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.text = SPEC.read_text(encoding="utf-8")
        stories = cls.text.split("## 用户故事\n")[1].split("\n## ")[0]
        cls.stories = [line for line in stories.splitlines() if line.strip()]
        cls.tasks = re.findall(r"^- \[[ xX]\] \*\*(M\d+) (调整|复核|候选) · (.+?)。\*\*", cls.text, re.M)
        cls.cases = {}
        for line in cls.text.splitlines():
            if line.startswith("| A"):
                case, task, action, result, refs = (cell.strip() for cell in line.split("|")[1:-1])
                if case in cls.cases:
                    raise ValueError(f"重复的验收用例 {case}")
                cls.cases[case] = (task, action, result, refs)

    def test_document_map_links_to_task(self):
        index = (DOCS / "架构总览.md").read_text(encoding="utf-8")
        self.assertEqual(re.findall(r"\[界面微动效任务书\]\(([^)]+)\)", index), [SPEC.name])

    def test_four_batches_match_the_checklist_in_order(self):
        batches = re.findall(r"^\| ([一二三四]) · [^|]+\| ([^|]+)\|", self.text, re.M)
        self.assertEqual([name for name, _ in batches], list("一二三四"))
        for name, plan in batches:
            section = self.text.split(f"### 第{name}批 · ")[1].split("\n### ")[0]
            self.assertEqual(re.findall(r"M\d+", plan), re.findall(r"\*\*(M\d+) ", section))
        self.assertEqual([task for task, _, _ in self.tasks], [f"M{i:02}" for i in range(1, 11)])
        self.assertIn(("M08", "候选", "返回顶部"), self.tasks)

    def test_matrix_covers_every_story_and_task(self):
        for number, story in enumerate(self.stories, 1):
            self.assertRegex(story, rf"^{number}\. 作为.+，我希望.+，以(?:便|免).+。$")
        covered_stories = set()
        covered_tasks = set()
        for case, (task, action, result, refs) in self.cases.items():
            self.assertRegex(case, r"^A\d{2}$")
            self.assertTrue(action and result, case)
            self.assertRegex(refs, r"^\d+(, \d+)*$", case)
            covered_tasks.add(task)
            covered_stories.update(refs.split(", "))
        self.assertEqual(covered_tasks, {task for task, _, _ in self.tasks})
        self.assertEqual(covered_stories, {str(i) for i in range(1, len(self.stories) + 1)})

    def test_success_feedback_requires_confirmation(self):
        self.assertIn("回执前确认 0 次", self.cases["A01"][2])
        self.assertIn("无自动重发", self.cases["A02"][2])
        self.assertIn("待核对", self.cases["A04"][2])
        self.assertIn("已提交", self.cases["A05"][1])
        self.assertIn("完成动画 0 次", self.cases["A05"][2])

    def test_continue_watching_respects_source_and_cancellation(self):
        self.assertIn("Emby", self.cases["A06"][1])
        self.assertIn("原进度保留", self.cases["A06"][2])
        self.assertIn("媒体删除请求 0 次", self.cases["A06"][2])
        self.assertIn("飞牛影视", self.cases["A07"][1])
        self.assertIn("取消写入 0 次", self.cases["A07"][2])

    def test_reduced_motion_and_performance_have_observable_checks(self):
        self.assertRegex(self.cases["A15"][1], r"关闭 Momoka「界面动画」.*关闭 Windows「动画效果」.*中途关闭")
        self.assertIn("零帧", self.cases["A15"][2])
        self.assertIn("第一批改动前", self.text.split("## 用户故事")[0])
        self.assertIn("基线预算", self.cases["A16"][2])
        self.assertIn("帧间隔 P95（毫秒）", self.text)

    def test_each_case_has_a_record_with_status_and_evidence(self):
        self.assertIn("## 分支验收记录\n", self.text)
        report = self.text.split("## 分支验收记录\n", 1)[1]
        records = re.findall(r"^\| (M\d{2}) \| (A\d{2}) \| (通过|部分通过|未验证|失败|不适用) \| ([^|]+) \|$", report, re.M)
        self.assertEqual([case for _, case, _, _ in records], list(self.cases))
        for task, case, status, evidence in records:
            self.assertEqual(self.cases[case][0], task)
            self.assertGreater(len(evidence.strip()), 15, case)
            if status == "不适用":
                self.assertEqual(case, "A13")
                self.assertIn("回顶", evidence)
        for metric in ("首帧", "P95", "容器", "MiB", "1060×820", "170 Hz", "motion-browse.json"):
            self.assertIn(metric, report)

    def test_measured_budget_and_reproduction_inputs_are_preserved(self):
        report = self.text.split("## 分支验收记录\n", 1)[1]
        rows = [line.split("|")[1:-1] for line in report.splitlines() if "| ≤" in line]
        self.assertEqual([cells[1].strip() for cells in rows], ["≤60 ms", "≤40 ms", "≤55", "≤515 MiB"])
        for row in rows:
            self.assertEqual(len(row), 5)
            self.assertEqual(len(row[2].split("、")), 3)
            self.assertEqual(len(row[4].split("、")), 3)
            self.assertIn("取 ", row[4])
        for item in ("1,000 条", "180 项", "36 DIP", "240 个帧间隔", "实机", "系统开关",
                     "-Section library-paging", "--group", "moviepilot-media-management-fixture",
                     "run-regressions.ps1", "resume-aggregate", "fnnas-continue", "performance-deep-return"):
            self.assertIn(item, report)

    def test_budget_summary_uses_medians_for_times_and_peaks_for_counts(self):
        report = self.text.split("## 分支验收记录\n", 1)[1]
        rows = [line.split("|")[1:-1] for line in report.splitlines() if "| ≤" in line]
        for row, metric in zip(rows, ("首帧", "帧间隔", "容器", "工作集"), strict=True):
            self.assertIn(metric, row[0])
            for column in (2, 4):
                samples = re.findall(r"\d+(?:\.\d+)?", row[column].split("，取 ")[0])
                self.assertEqual(len(samples), 3)
                ordered = sorted(map(float, samples))
                expected = ordered[1] if metric in ("首帧", "帧间隔") else ordered[2]
                summary = row[3] if column == 2 else row[4].split("，取 ")[1]
                self.assertEqual(float(summary.strip().split()[0]), expected, metric)

    def test_records_distinguish_system_simulation_and_partial_probe_failures(self):
        report = self.text.split("## 分支验收记录\n", 1)[1]
        self.assertRegex(report, r"M10 \| A15 \| 部分通过 \| .*边界模拟.*实机.*读屏")
        self.assertIn("未运行朗读器", report)
        self.assertRegex(report, r"moviepilot` 36/40。媒体管理.*均通过.*长标题")
        self.assertIn("未更新探针基线", report)

    def test_browse_budget_and_detail_scroll_have_separate_evidence(self):
        report = self.text.split("## 分支验收记录\n", 1)[1]
        case = next(line for line in report.splitlines() if line.startswith("| M10 | A16 |"))
        self.assertRegex(case, r"library-paging` 7/7.*千片库四项.*760 DIP.*motion` 6/6.*详情竖滚")
        self.assertRegex(case, r"033021-performance` 14/14.*34.86 ms.*3818.37 ms.*长停顿")
        self.assertRegex(report, r"014437-performance` 12/14.*关联回执超时.*73.30 ms")
        self.assertRegex(report, r"023616-performance` 12/14.*51 帧.*60 帧.*45 秒.*12 次返回.*仍判超时")
        for fragment in ("performance-detail-scroll.json", "1240×800 DIP", "18 DIP", "P95 低于 40 ms",
                         "regressions/motion-16/summary.json", "82、509、10 项",
                         "regressions/motion-18/summary.json", "84 和 10 项",
                         "regressions/motion-19/summary.json", "86 项和架构 10 项", "3964.43 ms",
                         "读取筛选目录失败提示", "perf-load19.txt"):
            self.assertIn(fragment, report)

    def test_implementation_map_identifies_owners_and_durations(self):
        guide = (DOCS / "前端一致性.md").read_text(encoding="utf-8")
        for fragment in ("DetailViewModel.StateConfirmed", "PosterCard.EpisodeStatus", "ResumeRemoval",
                         "MoviePilotMediaManagementDialog", "旧图淡出 500ms", "CardArtwork.SuppressArrival",
                         "同词同分类刷新", "相邻行", "LibraryPage.RecentSearch", "CardItem.SwitchLibraryShape"):
            self.assertIn(fragment, guide)
        source = (DOCS / "源码结构.md").read_text(encoding="utf-8")
        for filename in ("HomeViewModel.Resume.cs", "ResumeRemoval.cs", "LibraryPage.Display.cs", "LibraryPage.RecentSearch.cs"):
            self.assertIn(filename, source)

    def test_motion_merge_keeps_a_unique_batch_and_its_own_evidence(self):
        ledger = (DOCS / "待交付批次.md").read_text(encoding="utf-8")
        progress = (DOCS.parent / "PROGRESS.md").read_text(encoding="utf-8")
        self.assertEqual(len(re.findall(r"^### 279\. ", ledger, re.M)), 1)
        self.assertEqual(re.findall(r"^### (\d+)\. 界面微动效（", ledger, re.M), ["279"])
        for entry in ("273. 重复实现精简", "276. 主页媒体库新增胶片流影和极光山海",
                      "277. 订阅与媒体详情剧情随背景图下沿放宽", "278. MoviePilot 订阅详情评分卡和右上角菜单"):
            self.assertEqual(ledger.count(f"### {entry}"), 1)
        batch = ledger.split("### 279. 界面微动效", 1)[1].split("\n### ", 1)[0]
        self.assertIn("本条仍开放", batch)
        log = progress.split("## 2026-12-15 界面微动效（批次 279", 1)[1].split("\n## ", 1)[0]
        for section in (batch, log):
            self.assertIn("本地整合，待统一验收", section.splitlines()[0])
            self.assertIn("`578298d`", section)
            self.assertIn("artifacts/motion-merge-20261215/", section)
            self.assertIn("20261215-171451-micro-motion` 12/12", section)
            self.assertIn("20261215-170336-library-paging` 7/7", section)
            self.assertRegex(section, r"033021-performance` 14/14.*34.86 ms.*3818.37 ms.*3964.43 ms")

    def test_motion_integration_reports_the_delivered_subset(self):
        ledger = (DOCS / "待交付批次.md").read_text(encoding="utf-8")
        title = "浏览、封面和控件动效阶段整合"
        entries = re.findall(rf"^### (\d+)\. {title}（", ledger, re.M)
        self.assertEqual(len(entries), 1)
        number = entries[0]
        self.assertEqual(len(re.findall(rf"^### {number}\. ", ledger, re.M)), 1)
        batch = ledger.split(f"### {number}. {title}（", 1)[1].split("\n### ", 1)[0]
        archive = DOCS / "archive/progress/PROGRESS-2026-12.md"
        source = archive if archive.is_file() else DOCS.parent / "PROGRESS.md"
        log = source.read_text(encoding="utf-8")
        marker = f"{title}（第 {number} 批）"
        self.assertEqual(log.count(marker), 1)
        note = log.split(marker, 1)[1].split("\n# ", 1)[0]
        for text in (batch, note):
            for expected in ("codex/momoka-motion-polish", "16cdc9d5", "a600b1cf", "封面悬停不放大",
                             "焦点", "拖窗", "主屏", "artifacts/motion/int25a/", "未合入"):
                self.assertIn(expected, text)
        self.assertIn("[进展记录](../PROGRESS.md)", batch)
        self.assertRegex(note, r"\[待交付批次\]\((?:docs/|\.\./\.\./)待交付批次\.md\)")
        for section in ("motion", "micro-motion", "shell", "library", "performance"):
            self.assertIn(f"`{section}`", batch)
        self.assertRegex(note, r"主线 `[0-9a-f]{8,12}`，合并 `[0-9a-f]{8,12}`")
        self.assertIn("review26b/index.html", note)
        self.assertIn("verification/motion/evidence26b/index.html", note)


if __name__ == "__main__":
    unittest.main()
