"""Offline checks for the approved homepage snapshot."""
from hashlib import sha256
from pathlib import Path
import unittest


ROOT = Path(__file__).resolve().parents[1]


class BannerTests(unittest.TestCase):
    def check_header(self, text):
        header, separator, rest = text.partition('[English](README_EN.md)')
        self.assertIn('<img src="assets/readme/banner.jpg" alt="Momoka · Windows 媒体客户端" width="100%">', header)
        self.assertNotIn('# Momoka', header)
        self.assertIn('一站式连接 **Emby · Jellyfin · 飞牛影视**。', header)
        self.assertTrue(separator)
        for token in (
            'https://github.com/cudamin/Momoka/releases',
            'https://github.com/cudamin/Momoka/discussions',
            'https://img.shields.io/github/stars/cudamin/Momoka',
            'https://img.shields.io/github/v/release/cudamin/Momoka',
            'assets/readme/library.gif',
            '## 界面预览',
            '## 为什么选择 Momoka',
            '可选接入 **MP**',
            '对接 MP 搜索资源、管理订阅、确认下载与查看整理任务/历史',
            '[MP](https://github.com/jxxghp/MoviePilot)',
            '## 核心能力一览',
            '## 下载与运行',
            'winget install 9NQJL7K0H8X0',
            '## 开发与验证',
        ):
            self.assertIn(token, rest)
        self.assertLess(rest.index('## 界面预览'), rest.index('## 为什么选择 Momoka'))

    def check_english_readme(self, text):
        header, separator, rest = text.partition('[简体中文](README.md)')
        self.assertIn('<img src="assets/readme/banner.jpg" alt="Momoka · Native Windows Media Client" width="100%">', header)
        self.assertNotIn('# Momoka', header)
        for word in ('Emby', 'Jellyfin', 'fnOS Media', 'MoviePilot'):
            self.assertIn(word, header)
        self.assertTrue(separator)
        for token in (
            'https://github.com/cudamin/Momoka/releases',
            'https://github.com/cudamin/Momoka/discussions',
            'https://img.shields.io/github/stars/cudamin/Momoka',
            'https://img.shields.io/github/v/release/cudamin/Momoka',
            'assets/readme/library.gif',
            '## Screenshots',
            '## Why Momoka',
            '## Features',
            'winget install 9NQJL7K0H8X0',
            '## Development and verification',
        ):
            self.assertIn(token, rest)
        self.assertLess(rest.index('## Screenshots'), rest.index('## Why Momoka'))

    def test_header_and_links(self):
        text = (ROOT / 'README.md').read_text(encoding='utf-8')
        self.check_header(text)
        for word in (
            'banner.jpg',
            'README_EN.md',
            'cudamin/Momoka/releases',
            'cudamin/Momoka/discussions',
            'img.shields.io/github/stars/cudamin/Momoka',
            '## 核心能力一览',
            '一站式连接',
            '对接 MP',
            '可选接入 **MP**',
            'jxxghp/MoviePilot',
        ):
            with self.assertRaises(AssertionError):
                self.check_header(text.replace(word, 'missing'))

    def test_english_readme_parity(self):
        text = (ROOT / 'README_EN.md').read_text(encoding='utf-8')
        self.check_english_readme(text)
        for word in (
            'banner.jpg',
            'README.md',
            'cudamin/Momoka/discussions',
            'img.shields.io/github/stars/cudamin/Momoka',
            '## Features',
        ):
            with self.assertRaises(AssertionError):
                self.check_english_readme(text.replace(word, 'missing'))

    def test_approved_banner(self):
        data = (ROOT / 'assets/readme/banner.jpg').read_bytes()
        expected = '63425bea79c2134f7b4c0191d4a0c8827cd566ab30b50158df277e8579d3fb91'
        self.assertEqual(sha256(data).hexdigest(), expected)
        self.assertNotEqual(sha256(data[:-1]).hexdigest(), expected)

    def test_local_progress(self):
        archive = ROOT / 'docs/archive/progress/PROGRESS-2026-12.md'
        _, heading, rest = archive.read_text(encoding='utf-8').partition('\n## 2026-12-15 GitHub 主页横幅（已合并）\n')
        self.assertTrue(heading)
        text = rest.partition('\n## ')[0]
        for word in ('52847cc', 'codex/momoka-readme-banner', '本地主树现合入分支末次提交'):
            self.assertIn(word, text)


if __name__ == '__main__':
    unittest.main()
