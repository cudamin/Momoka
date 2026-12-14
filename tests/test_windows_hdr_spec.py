"""Validate the HDR task's coverage and evidence boundaries without a display."""
from pathlib import Path
import re
import unittest


DOCS = Path(__file__).resolve().parents[1] / "docs"
SPEC = DOCS / "Windows-HDR适配任务书.md"


class WindowsHdrSpecTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.text = SPEC.read_text(encoding="utf-8")

    def test_document_map_points_to_task(self):
        index = (DOCS / "架构总览.md").read_text(encoding="utf-8")
        links = re.findall(r"\[Windows HDR 适配任务书\]\(([^)]+)\)", index)
        self.assertEqual(links, [SPEC.name])

    def test_each_story_has_an_observable_acceptance_case(self):
        stories = self.text.split("## 用户故事\n")[1].split("\n## ")[0]
        numbers = [int(n) for n in re.findall(r"^(\d+)\. 作为", stories, re.M)]
        self.assertGreater(len(numbers), 0)
        self.assertEqual(numbers, list(range(1, len(numbers) + 1)))
        matrix = self.text.split("### 验收矩阵\n")[1].split("\n### ")[0]
        ids = set()
        covered = set()
        for line in matrix.splitlines():
            if not line.startswith("| A"):
                continue
            case, action, result, refs = (cell.strip() for cell in line.split("|")[1:-1])
            self.assertRegex(case, r"^A\d+$")
            self.assertNotIn(case, ids)
            ids.add(case)
            self.assertTrue(action and result and refs, case)
            covered.update(int(n) for n in refs.split(","))
        self.assertEqual(covered, set(numbers))

    def test_current_playback_guide_describes_opt_in_and_recovery(self):
        matrix = (DOCS / "后端能力矩阵.md").read_text(encoding="utf-8")
        guide = (DOCS / "播放菜单与工具.md").read_text(encoding="utf-8")
        self.assertIn("播放菜单与工具.md#内置视频的-hdr-输出", matrix)
        section = guide.split("## 内置视频的 HDR 输出\n")[1].split("\n## ")[0]
        for phrase in ("默认关闭", "手动切换优先", "导入偏好不授予", "重新检测 HDR 输出",
                       "已选择开启，当前未生效", "映射到 SDR，不会改动系统开关",
                       "只调整当前影片", "无法核实时显示未知", "不接管系统 HDR"):
            self.assertIn(phrase, section)

    def test_baseline_distinguishes_control_from_physical_display_evidence(self):
        baseline = self.text.split("### 可复现的基线\n")[1].split("\n## ")[0]
        self.assertIn("HDR 输出（按显示器能力映射） | Gamma 2.2 / BT.709", baseline)
        self.assertIn("仅实验对照 | PQ / BT.2020", baseline)
        self.assertIn("实屏输出、Windows HDR 开启时的表现、独占管线和外部 mpv 均未验证", baseline)

    def test_branch_evidence_tracks_the_bounds_of_each_measurement(self):
        progress = (DOCS.parent / "PROGRESS.md").read_text(encoding="utf-8")
        record = progress.split("Windows HDR 适配（批次 ", 1)[1].split("\n## ", 1)[0]
        for evidence in ("red.log", "comparison.json", "模拟显示信息", "写入 0 次", "未验证实机开启 HDR"):
            self.assertIn(evidence, record)
        self.assertRegex(record, r"artifacts/hdr/standalone-\d+\.txt")
        self.assertRegex(record, r"artifacts/hdr/composition-\d+\.txt")
        self.assertIn("已选择开启，当前未生效", record)
        self.assertIn("模拟屏幕", record)
        self.assertRegex(record, r"artifacts/probes/\d{8}-\d{6}-settings-playback/summary\.json")
        ledger = (DOCS / "待交付批次.md").read_text(encoding="utf-8")
        batch = ledger.split(". Windows HDR 适配（", 1)[1].split("\n### ", 1)[0]
        self.assertIn("Windows-HDR适配任务书.md#验收矩阵", batch)
        self.assertIn("已选择开启，当前未生效", batch)
        self.assertIn("已开启 HDR 的实屏信号", batch)
        structure = (DOCS / "源码结构.md").read_text(encoding="utf-8")
        self.assertIn("SettingsViewModel.Hdr.cs", structure)

    def test_hdr_merge_has_a_distinct_batch_and_keeps_the_playback_checks(self):
        ledger = (DOCS / "待交付批次.md").read_text(encoding="utf-8")
        number = re.search(r"^### (\d+)\. Windows HDR 适配（", ledger, re.M).group(1)
        self.assertEqual(len(re.findall(rf"^### {number}\. ", ledger, re.M)), 1)
        progress = (DOCS.parent / "PROGRESS.md").read_text(encoding="utf-8")
        self.assertIn(f"Windows HDR 适配（批次 {number}）", progress)
        probe = (DOCS.parent / "src/Momoka.Shell/ShellNavigationProbe.cs").read_text(encoding="utf-8")
        for action in ("PlayerHdrPlaybackAsync", "PlayerSkipAsync"):
            self.assertEqual(len(re.findall(rf"CaseAsync\([^\n]+, {action}, \d+, section: ShellProbeSections\.Playback\)", probe)), 1)

    def test_window_recheck_separates_real_playback_from_unverified_hdr_signal(self):
        progress = (DOCS.parent / "PROGRESS.md").read_text(encoding="utf-8")
        batch = progress.split("Windows HDR 适配（批次 ", 1)[1].split("\n## ", 1)[0]
        recheck = batch.split("日实窗复测。", 1)[1]
        self.assertRegex(recheck, r"artifacts/hdr/supplement/pq-\d+\.txt")
        for phrase in ("两轮自动断言", "系统写入 0 次", "未测逐帧流畅度", "从主屏移至副屏再返回",
                       "独占自定义配置实播", "外部 mpv 仅验证规划", "未验证已生效的 HDR 信号"):
            self.assertIn(phrase, recheck)
        ledger = (DOCS / "待交付批次.md").read_text(encoding="utf-8")
        entry = ledger.split(". Windows HDR 适配（", 1)[1].split("\n### ", 1)[0]
        self.assertIn("独占跨屏往返和自定义配置实播", entry)
        self.assertIn("两屏实际均为 SDR", entry)

    def test_system_switch_has_no_write_and_restoration_cases(self):
        matrix = self.text.split("### 验收矩阵\n")[1].split("\n### ")[0]
        self.assertRegex(matrix, r"未授权写入 [|].*系统写入 0 次")
        self.assertRegex(matrix, r"连播两集 HDR.*开启 1 次、恢复 1 次.*原本已开时写入 0 次")
        self.assertRegex(matrix, r"手动关闭系统 HDR.*用户手动选择保留")

    def test_runtime_guide_separates_offline_and_display_checks(self):
        guide = (DOCS / "开发与验证.md").read_text(encoding="utf-8")
        section = guide.split("## 视频输出的隔离验证边界\n")[1].split("\n## ")[0]
        for phrase in ("settings,playback", "内存后端", "tools/test-hdr-output.py", "--with-baseline",
                       "--window-fixture", "--probe-composition", "只读检查三档目标", "禁止切换系统 HDR"):
            self.assertIn(phrase, section)


if __name__ == "__main__":
    unittest.main()
