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
        for word in ('飞牛影视', 'Emby', 'Jellyfin', 'MoviePilot'):
            self.assertIn(word, header)
        self.assertTrue(separator)
        self.assertIn('https://github.com/cudamin/Momoka/releases', rest)
        self.assertIn('assets/readme/library.gif', rest)

    def test_header_and_links(self):
        text = (ROOT / 'README.md').read_text(encoding='utf-8')
        self.check_header(text)
        for word in ('banner.jpg', 'README_EN.md', 'cudamin/Momoka/releases'):
            with self.assertRaises(AssertionError):
                self.check_header(text.replace(word, 'missing'))

    def test_approved_banner(self):
        data = (ROOT / 'assets/readme/banner.jpg').read_bytes()
        expected = '63425bea79c2134f7b4c0191d4a0c8827cd566ab30b50158df277e8579d3fb91'
        self.assertEqual(sha256(data).hexdigest(), expected)
        self.assertNotEqual(sha256(data[:-1]).hexdigest(), expected)

    def test_local_progress(self):
        text = (ROOT / 'PROGRESS.md').read_text(encoding='utf-8')
        for word in ('52847cc', 'codex/momoka-readme-banner', '本地主树现合入分支末次提交'):
            self.assertIn(word, text)


if __name__ == '__main__':
    unittest.main()
