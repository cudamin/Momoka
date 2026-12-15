"""Check the GitHub cover and its center crop at two card sizes."""
from pathlib import Path
import unittest

from PIL import Image, ImageOps


COVER = Path(__file__).resolve().parents[1] / "assets" / "readme" / "social-preview.jpg"


class SocialPreviewTests(unittest.TestCase):
    def test_upload_image(self):
        with Image.open(COVER) as cover:
            self.assertEqual((cover.format, cover.size, cover.mode), ("JPEG", (1280, 640), "RGB"))
            cover.load()
        self.assertLess(COVER.stat().st_size, 1_000_000)

    def test_card_crop_keeps_both_lines_and_play_symbol(self):
        with Image.open(COVER) as cover:
            for width, height in ((725, 274), (360, 136)):
                with self.subTest(width=width):
                    card = ImageOps.fit(cover, (width, height), Image.Resampling.LANCZOS).convert("L")
                    # Ignore isolated stars and fireflies when detecting rows of lettering.
                    left = card.crop((0, 0, width // 2, height)).point(lambda p: int(p >= 160))
                    rows = left.tobytes()
                    lines = [y / height for y in range(height)
                             if sum(rows[y * left.width:(y + 1) * left.width]) > width * 0.02]
                    self.assertTrue(lines)
                    self.assertGreater(min(lines), 0.15)
                    self.assertLess(max(lines), 0.85)
                    self.assertTrue(any(0.30 < y < 0.48 for y in lines), "Missing title")
                    self.assertTrue(any(0.59 < y < 0.68 for y in lines), "Missing subtitle")

                    mark = card.crop((0.69 * width, 0.13 * height, 0.85 * width, 0.58 * height))
                    self.assertGreater(sum(mark.histogram()[235:]), mark.width * mark.height * 0.5)


if __name__ == "__main__":
    unittest.main()
