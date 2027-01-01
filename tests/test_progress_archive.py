"""布局测试：根 PROGRESS.md 只留当月与归档索引，历史月份按卷存放在 docs/archive/progress/。"""
from hashlib import sha256
from pathlib import Path
import re
import sys
import unittest

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "tools"))
from doc_links import LINK

PROGRESS = ROOT / "PROGRESS.md"
ARCHIVE = ROOT / "docs" / "archive" / "progress"
VOLUME = re.compile(r"^PROGRESS-(\d{4}-\d{2})\.md$")
INDEX_LINK = re.compile(r"\]\(docs/archive/progress/(PROGRESS-\d{4}-\d{2}\.md)\)")
DATE = re.compile(r"\d{4}-\d{2}")


def sections(path: Path) -> list[str]:
    blocks = re.split(r"(?m)^(?=## )", path.read_text(encoding="utf-8"))
    return [block for block in blocks if block.startswith("## ")]


def heading_month(block: str) -> str | None:
    match = DATE.search(block.splitlines()[0])
    return match.group(0) if match else None


class ProgressArchiveTests(unittest.TestCase):
    def test_december_preserves_both_levels_of_dated_entries(self):
        text = self.volumes()["2026-12"].read_text(encoding="utf-8")
        headings = re.findall(r"^#{1,2} \d{4}-\d{2}-\d{2}.*", text, re.M)
        self.assertEqual(110, sum(line.startswith("# 2026-12-") for line in headings))
        self.assertEqual(215, sum(line.startswith("## 2026-12-") for line in headings))
        self.assertEqual(325, len(headings))
        self.assertIn("电影推荐与 Jellyfin 预告片修复合并、归档及清理", headings[0])

    def volumes(self) -> dict[str, Path]:
        return {VOLUME.match(path.name).group(1): path for path in sorted(ARCHIVE.glob("PROGRESS-*.md"))}

    def test_archive_volumes_are_named_by_month_and_keep_their_month(self):
        volumes = self.volumes()
        self.assertTrue(volumes, "docs/archive/progress 下没有按月归档卷")
        for month, path in volumes.items():
            with self.subTest(volume=path.name):
                blocks = sections(path)
                self.assertGreater(len(blocks), 0)
                for block in blocks:
                    # 标题不带日期的续节沿用上一节的月份，因此只核对能读出日期的标题。
                    value = heading_month(block)
                    if value:
                        self.assertEqual(month, value, block.splitlines()[0])

    def test_root_keeps_one_current_month_and_indexes_every_volume(self):
        root_text = PROGRESS.read_text(encoding="utf-8")
        volumes = self.volumes()
        indexed = set(INDEX_LINK.findall(root_text))
        self.assertEqual({path.name for path in volumes.values()}, indexed)
        root_sections = sections(PROGRESS)
        self.assertGreater(len(root_sections), 0)
        root_months = {heading_month(block) for block in root_sections}
        self.assertEqual(1, len(root_months), root_months)
        current = next(iter(root_months))
        self.assertIn(f"当月（{current}）", root_text)
        self.assertGreater(current, max(volumes), "根文件应记录所有归档之后的新月份")
        self.assertNotIn(current, volumes, "当月记录不应同时留在归档卷中")
        self.assertTrue(root_text.startswith("# 进展记录\n"), "根 PROGRESS.md 应以归档说明开头")

    def test_archive_volumes_point_back_to_current_progress(self):
        for month, path in self.volumes().items():
            with self.subTest(volume=path.name):
                text = path.read_text(encoding="utf-8")
                self.assertTrue(text.startswith(f"# PROGRESS 归档（{month}）\n"))
                self.assertIn("](../../../PROGRESS.md)", text)
                self.assertTrue(text.endswith("\n"), f"{path.name} 应以单个换行结尾")
                self.assertFalse(text.endswith("\n\n"), f"{path.name} 末尾不应留多余空行")

    def test_december_history_survives_year_rollover(self):
        text = (ARCHIVE / "PROGRESS-2026-12.md").read_text(encoding="utf-8")
        # 十二月混用一级和二级标题；只允许链接随卷迁移，保留每节正文与顺序。
        headings = list(re.finditer(r"(?m)^#{1,2} 2026-12-\d{2}\b", text))
        self.assertEqual(325, len(headings))
        history = text[headings[0].start():]
        normalized = LINK.sub(lambda match: f"{match[1]}[{match[2]}](LINK)", history).rstrip() + "\n"
        self.assertEqual(
            "fa6f0946614705413639d0fd92f1a1de9d54ec27f6886a73e79f6e4eb20a70dd",
            sha256(normalized.encode("utf-8")).hexdigest(),
        )
        self.assertNotRegex(PROGRESS.read_text(encoding="utf-8"), r"(?m)^#{1,2} 2026-12-")


if __name__ == "__main__":
    unittest.main(verbosity=2)
