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

    def test_baseline_distinguishes_control_from_physical_display_evidence(self):
        baseline = self.text.split("### 可复现的基线\n")[1].split("\n## ")[0]
        self.assertIn("HDR 输出（按显示器能力映射） | Gamma 2.2 / BT.709", baseline)
        self.assertIn("仅实验对照 | PQ / BT.2020", baseline)
        self.assertIn("实屏输出、Windows HDR 开启时的表现、独占管线和外部 mpv 均未验证", baseline)

    def test_system_switch_has_no_write_and_restoration_cases(self):
        matrix = self.text.split("### 验收矩阵\n")[1].split("\n### ")[0]
        self.assertRegex(matrix, r"未授权写入 [|].*系统写入 0 次")
        self.assertRegex(matrix, r"连播两集 HDR.*开启 1 次、恢复 1 次.*原本已开时写入 0 次")
        self.assertRegex(matrix, r"手动关闭系统 HDR.*用户手动选择保留")


if __name__ == "__main__":
    unittest.main()
