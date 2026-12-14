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


if __name__ == "__main__":
    unittest.main()
