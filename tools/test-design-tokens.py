"""仅合成离线反例，不能作为 Momoka 实屏验收材料。"""
from contextlib import contextmanager
import importlib.util
import json
from pathlib import Path
import struct
import subprocess
import sys
import tempfile
import unittest
import zlib


CHECKER = Path(__file__).with_name("check-design-tokens.py")
SPEC = importlib.util.spec_from_file_location("check_design_tokens", CHECKER)
checker = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(checker)


def png(width, x, radius, *, right=None, close_glyph=False, focus_ring=False):
    """画一个左红右绿的 100 × 132 矩形，使用像素中心与圆心距离决定角上像素。"""
    def chunk(tag, content):
        return struct.pack(">I", len(content)) + tag + content + struct.pack(">I", zlib.crc32(tag + content))

    blank = bytes(1 + width * 3)
    right = x if right is None else right
    rows = [blank] * 184
    for j in range(132):
        row = bytearray(blank)
        for i in range(100):
            dx = max(radius - min(i + .5, 99.5 - i), 0)
            dy = max(radius - min(j + .5, 131.5 - j), 0)
            if dx * dx + dy * dy <= radius * radius:
                row[1 + (x + i) * 3 + (i >= 50)] = 255
                row[1 + (width - right - i - 1) * 3 + (i < 50)] = 255
        if close_glyph and j < 5:
            # 窗口关闭按钮只压在轮播右上角外侧，标题栏的亮像素和图片之间仍有背景。
            for i in range(5):
                if min(abs(i - j), abs(4 - i - j)) <= 1 and i + j < 8:
                    start = 1 + (x + 99 - i) * 3
                    row[start:start + 3] = bytes([220, 220, 220])
        if focus_ring:
            # 键盘焦点框会盖住轮播图的圆角。外侧分离的关闭图标可以排除，连在图片上的白框必须拒绝。
            start = 1 + x * 3
            count = 100 if j < 2 else 2
            row[start:start + count * 3] = bytes([255]) * (count * 3)
        rows[20 + j] = row
    header = struct.pack(">IIBBBBB", width, 184, 8, 2, 0, 0, 0)
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", header) + chunk(b"IDAT", zlib.compress(b"".join(rows)))
            + chunk(b"IEND", b""))


def make_receipt(folder, index, kind):
    frames = []
    transitions = []
    radius = 13 if kind == "poster" and index == 1 else 9
    images = {}
    steps = ("below", "at", "above", "back", "wide")
    keys = [f"{page}-{step}" for step in steps for page in ("home", "shelf")]
    keys += [f"{page}-{step}" for page in ("library", "search") for step in steps]
    keys += ["loading", "pending", "arrived", "preview", "rebound", "light", "dark", "detail", "picker", "seasons"]
    for key in keys:
        width, x = 1140, 35
        if key in checker.ROWS:
            page, step = key.split("-")
            width = {"below": 719, "at": 720, "above": 721, "back": 719, "wide": 1960}[step]
            if page == "search":
                x = 32
            elif width == 719:
                x = 25
            elif width == 1960 and page != "library":
                x = 50
            elif kind == "inset" and index == 1:
                x = 43
        box = [x, 20, 100, 132]
        active = key in ("loading", "pending")
        data = dict(frame=[radius] * 4, surface=[radius] * 4, shade=[radius] * 4, library=[radius] * 4,
                    button=[4 if key == "detail" else 9] * 4, selection=[8] * 4, season=[radius] * 4,
                    card=[16] * 4, details=[16] * 4,
                    clip=[16] * 8 if key == "preview" else [radius] * 2, clipSize=box[2:],
                    image=[4] * 4 if key == "picker" else not active, pending=active,
                    id="tokens-poster" if key in ("pending", "arrived") else "tokens-rebound",
                    shimmer=dict(active=active, drawing=active, clip=[radius] * 8 if active else None, radius=[radius] * 4),
                    content=box, art=box, hero=box, box=box, alpha=False, scrollRight=0, count=9,
                    text=[10] * 4, search=[10] * 4)
        for name in ("zone", "overlay", "shelf", "banner", "header", "wall", "margin", "results"):
            data[name] = [x, x]
        name = f"design-tokens-{key}-screen.png"
        r = 16 if key.startswith("home-") else 10 if key.startswith("search-") else radius
        if (width, x, r) not in images:
            images[width, x, r] = png(width, x, r)
        (folder / name).write_bytes(images[width, x, r])
        focus = dict(foreground=True, pointerInside=False, focused=None, name=None, state=None)
        if key.startswith(("home-", "search-")):
            target = ("Grid", "Root") if key.startswith("home-") else ("TextBox", "TextBox")
            initial = focus.copy()
            focus.update(focused=target[0], name=target[1], state="Pointer")
            transitions.append(dict(key=key, before=initial, accepted=True, after=focus))
        frames.append(dict(key=key, file=name, data=data, before=focus, after=focus, theme="Light" if key == "light" else "Dark",
                           primary=True, screen=True, scale=1, width=width, client=[width, 184], page=[0, 0, width, 184]))
    return dict(id=f"{index:032x}", stage="complete", work=[0, 0, 2560, 1400],
                lostForegroundAt=None, resizeAttempts=[], transitions=transitions, frames=frames)


class PixelTests(unittest.TestCase):
    def test_edge_follows_local_step_and_rejects_gradient_only(self):
        box = [35, 20, 100, 132]

        def background(x, y):
            return (220, 40, 20) if x == 19 else (10 + 2 * x, 25, 30)

        for actual in (29, 35, 43):
            with self.subTest(actual=actual):
                def rgb(x, y):
                    return background(x, y) if x < actual else (40, 150, 255)

                self.assertEqual(checker.screen_edge(rgb, box, 1, 35), actual)
        with self.assertRaisesRegex(ValueError, "边沿"):
            checker.screen_edge(background, box, 1, 35)

    def test_disagreeing_rows_do_not_make_a_valid_median_edge(self):
        edges = iter((26, 29, 31, 34, 36, 40, 43, 49))
        rows = {round(20 + 132 * p): next(edges) for p in (.18, .25, .31, .38, .62, .68, .75, .82)}
        with self.assertRaisesRegex(ValueError, "边沿"):
            checker.screen_edge(lambda x, y: (255, 0, 0) if x >= rows[y] else (0, 0, 0), [35, 20, 100, 132], 1, 35)

    def test_corner_uses_each_rows_background_and_ignores_one_outlier(self):
        # 方框内每行的实色边沿平移，四角的面积可直接求和，不使用工具里的圆面积公式。
        def rgb(x, y):
            depth = min(y - 20, 151 - y)
            if 35 + max(0, 12 - depth) <= x < 135 - max(0, 12 - depth):
                return (200, 210, 250)
            if x in {33, 136} and depth == 0:
                return (220, 10, 10)
            return (15, 30 + depth * 2, 50)

        self.assertEqual(checker.corner_pixels(rgb, [35, 20, 100, 132], 1, False), [256 - 78] * 4)

    def test_corners_remain_independent_of_horizontal_gradient_and_scale(self):
        for scale in (1, 1.25, 1.5, 2):
            with self.subTest(scale=scale):
                # 四角各留一方形缺口。背景横向每物理像素变一色阶，边沿外侧另有一列噪点。
                side, gap = round(16 * scale), round(8 * scale)

                def rgb(x, y):
                    dx = min(x - round(28 * scale), round(84 * scale) - 1 - x)
                    dy = min(y - round(20 * scale), round(84 * scale) - 1 - y)
                    if dx >= 0 and max(dx, dy) >= gap:
                        return (15, 190, 230)
                    return (225, 20, 20) if dx == -2 else (x + 20, 30, 10)

                self.assertEqual(checker.corner_pixels(rgb, [28, 20, 56, 64], scale, False), [side * side - gap * gap] * 4)

    def test_unidentifiable_marker_and_low_contrast_are_rejected(self):
        def marked(x, y):
            return (240, 25, 25) if x < 85 else (0, 255, 0)

        def dim(x, y):
            return (12, 17, 22) if 35 <= x < 135 else (21, 25, 32)

        for rgb, marker in ((marked, True), (dim, False)):
            with self.subTest(marker=marker), self.assertRaisesRegex(ValueError, "背景"):
                checker.corner_pixels(rgb, [35, 20, 100, 132], 1, marker)


class DesignTokensTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        root = tempfile.TemporaryDirectory()
        cls.addClassCleanup(root.cleanup)
        cls.sets = {}
        for kind in ("inset", "poster"):
            dirs = []
            for i in range(3):
                folder = Path(root.name, kind, str(i))
                folder.mkdir(parents=True)
                receipt = make_receipt(folder, i, kind)
                (folder / "design-tokens.json").write_text(json.dumps(receipt), encoding="utf-8")
                dirs.append(folder)
            cls.sets[kind] = dirs

    def invoke(self, kind):
        result = subprocess.run([sys.executable, "-X", "utf8", str(CHECKER), kind, *self.sets[kind]],
                                capture_output=True, text=True, encoding="utf-8", check=False)
        self.assertEqual(result.stderr, "")
        return result.returncode, json.loads(result.stdout)

    @contextmanager
    def changed(self, kind, change, index=1):
        path = self.sets[kind][index] / "design-tokens.json"
        original = path.read_bytes()
        receipt = json.loads(original)
        change(receipt, {frame["key"]: frame for frame in receipt["frames"]})
        path.write_text(json.dumps(receipt), encoding="utf-8")
        try:
            yield
        finally:
            path.write_bytes(original)

    def test_both_experiments(self):
        for kind in ("inset", "poster"):
            with self.subTest(kind=kind):
                code, report = self.invoke(kind)
                self.assertEqual((code, report["errors"]), (0, []))
                self.assertTrue(report["passed"])
                self.assertEqual(len(report["readings"]), 30)

    def test_close_glyph_outside_home_does_not_inflate_corner(self):
        path = self.sets["inset"][1] / "design-tokens-home-below-screen.png"
        original = path.read_bytes()
        try:
            path.write_bytes(png(719, 25, 16, close_glyph=True))
            code, report = self.invoke("inset")
            self.assertEqual((code, report["errors"]), (0, []))
            before, after, _ = report["readings"]["home-below"]
            self.assertEqual(after["cornerPx"], before["cornerPx"])
        finally:
            path.write_bytes(original)

    def test_connected_focus_ring_and_reverted_client_are_rejected(self):
        def stale(_, rows):
            rows["library-wide"]["client"] = [719, 184]

        with self.changed("poster", stale, index=2):
            path = self.sets["poster"][2] / "design-tokens-home-at-screen.png"
            original = path.read_bytes()
            try:
                path.write_bytes(png(720, 35, 16, focus_ring=True))
                code, report = self.invoke("poster")
                self.assertEqual(code, 1)
                self.assertTrue(any("home-at/restored 实屏角像素" in error for error in report["errors"]))
                self.assertIn("library-wide/restored 窗口未到达目标断点", report["errors"])
            finally:
                path.write_bytes(original)

    def test_missing_or_reused_run(self):
        for change, text in ((lambda r, _: r.update(stage="pending"), "采集未完成"),
                             (lambda r, _: r["frames"].pop(), "缺少或多余采样"),
                             (lambda r, _: r["frames"].append(r["frames"][0]), "重复采样"),
                             (lambda r, _: r.update(id="0" * 32), "同一轮证据")):
            with self.subTest(text=text), self.changed("poster", change):
                code, report = self.invoke("poster")
                self.assertEqual(code, 1)
                self.assertIn(text, report["errors"][0])

    def test_changed_focus_or_missing_pointer_transition_rejects_unchanged_png(self):
        def broken(run, rows):
            events = {e["key"]: e for e in run["transitions"]}
            events["home-at"]["accepted"] = False
            events["home-below"]["after"]["name"] = "Other"
            rows["search-back"]["after"]["state"] = "Keyboard"
            for phase in ("before", "after"):
                rows["search-at"][phase]["focused"] = "Button"
            rows["pending"]["after"]["foreground"] = False
            del rows["detail"]["before"]

        def duplicate(run, _):
            run["transitions"].append(run["transitions"][0])

        def missing(run, _):
            del run["transitions"]

        with self.changed("poster", duplicate, 0), self.changed("poster", broken, 1), self.changed("poster", missing, 2):
            code, report = self.invoke("poster")
            self.assertEqual(code, 1)
            for text in ("base 指针焦点", "restored 指针焦点", "home-at", "home-below", "search-at", "search-back", "pending", "detail"):
                self.assertTrue(any(text in error for error in report["errors"]), report["errors"])
            # 失效的焦点记录不能掩盖同轮的像素诊断。
            self.assertIn("cornerPx", report["readings"]["home-at"][1])

    def test_stable_but_unmatched_inputs_do_not_pass_identical_pixels(self):
        def variant(_, rows):
            for phase in ("before", "after"):
                rows["arrived"][phase]["foreground"] = False
                rows["picker"][phase]["pointerInside"] = True
                rows["library-at"][phase]["focused"] = "Other"
            # True == 1、False == 0。后一个快照也要核对类型。
            rows["detail"]["after"]["foreground"] = 1
            rows["light"]["after"]["pointerInside"] = 0

        def restored(_, rows):
            for phase in ("before", "after"):
                rows["preview"][phase]["state"] = "Keyboard"

        with self.changed("poster", variant), self.changed("poster", restored, 2):
            code, report = self.invoke("poster")
            self.assertEqual(code, 1)
            for key in ("arrived/variant", "picker/variant", "library-at/variant", "preview/restored"):
                self.assertTrue(any(e.startswith(key + " 三轮同一场景") for e in report["errors"]), key)
            for key in ("detail", "light"):
                self.assertTrue(any(e.startswith(f"variant {key} 截图前后") for e in report["errors"]), key)
            self.assertIn("cornerPx", report["readings"]["arrived"][1])

    def test_matching_background_windows_cannot_prove_foreground(self):
        def background(run, rows):
            for phase in ("before", "after"):
                for frame in rows.values():
                    frame[phase]["foreground"] = False
                for event in run["transitions"]:
                    event[phase]["foreground"] = False

        with self.changed("poster", background, 0), self.changed("poster", background), self.changed("poster", background, 2):
            code, report = self.invoke("poster")
            self.assertEqual(code, 1)
            for stage in ("base", "variant", "restored"):
                self.assertIn(f"{stage} arrived 截图未持有主窗前台", report["errors"])
            self.assertIn("cornerPx", report["readings"]["arrived"][1])

    def test_focus_transition_cannot_hide_lost_foreground_or_changed_pointer(self):
        def broken(run, _):
            events = {event["key"]: event for event in run["transitions"]}
            events["home-at"]["before"]["foreground"] = False
            events["home-back"]["after"]["foreground"] = 1
            events["search-wide"]["after"]["pointerInside"] = True
            del events["search-back"]["before"]

        with self.changed("inset", broken):
            code, report = self.invoke("inset")
            self.assertEqual(code, 1)
            for key in ("home-at", "home-back", "search-wide", "search-back"):
                self.assertIn(f"variant {key} 聚焦期间前台或指针状态缺失或变化", report["errors"])

    def test_resize_retries_and_transient_deactivation_are_reported_separately(self):
        def missing(run, _):
            del run["resizeAttempts"], run["lostForegroundAt"]

        def retry(run, _):
            run["resizeAttempts"] = [dict(width=720, height=840, attempt=1, client=[719, 840])]

        def left(run, _):
            run["lostForegroundAt"] = "preview"

        with self.changed("inset", missing, 0), self.changed("inset", retry), self.changed("inset", left, 2):
            code, report = self.invoke("inset")
            self.assertEqual(code, 1)
            self.assertEqual(report["errors"], ["base 移窗重试记录缺失或发生重试", "base 前台观察记录缺失或曾失去前台",
                                                "variant 移窗重试记录缺失或发生重试", "restored 前台观察记录缺失或曾失去前台"])
            self.assertIn("imageLeftPx", report["readings"]["home-at"][1])

    def test_receipt_preserves_breakpoint_and_picture_order(self):
        def swap(run, rows, first, last):
            frames = run["frames"]
            a, b = frames.index(rows[first]), frames.index(rows[last])
            frames[a], frames[b] = frames[b], frames[a]

        def pictures(run, rows):
            swap(run, rows, "pending", "arrived")
            swap(run, rows, "light", "dark")

        def widths(run, rows):
            swap(run, rows, "library-at", "library-back")

        def events(run, _):
            run["transitions"].reverse()

        with self.changed("inset", widths, 0), self.changed("inset", pictures, 1), self.changed("inset", events, 2):
            code, report = self.invoke("inset")
            self.assertEqual(code, 1)
            for text in ("base library", "variant 海报", "restored 指针焦点"):
                self.assertTrue(any(text in error for error in report["errors"]), report["errors"])

    def test_right_edge_must_return_to_base_even_if_each_is_within_one_pixel(self):
        base, _, restored = self.sets["inset"]
        name = "design-tokens-shelf-at-screen.png"
        paths = [base / name, restored / name]
        originals = [path.read_bytes() for path in paths]
        try:
            for path, right in zip(paths, (34, 36)):
                path.write_bytes(png(720, 35, 9, right=right))
            code, report = self.invoke("inset")
            self.assertEqual(code, 1)
            self.assertEqual(len(report["errors"]), 1)
            self.assertIn("shelf-at 实屏右沿", report["errors"][0])
        finally:
            for path, original in zip(paths, originals):
                path.write_bytes(original)

    def test_missing_control_radii_in_every_run_are_not_valid_controls(self):
        def broken(_, rows):
            rows["picker"]["data"]["image"] = None
            rows["detail"]["data"]["button"] = [4, 4]

        with self.changed("poster", broken, 0), self.changed("poster", broken, 1), self.changed("poster", broken, 2):
            code, report = self.invoke("poster")
            self.assertEqual(code, 1)
            for key in ("picker", "detail"):
                self.assertTrue(any(error.startswith(key) for error in report["errors"]), report["errors"])

    def test_system_corner_values_can_vary_by_theme_but_must_be_numbers_in_each_run(self):
        def custom(_, rows):
            rows["picker"]["data"]["image"] = [0] * 4
            rows["detail"]["data"]["button"] = [6] * 4

        def wrong_type(_, rows):
            rows["picker"]["data"]["image"][0] = False  # Python 比较会把 False 当作 0。

        with self.changed("poster", custom, 0), self.changed("poster", custom, 1), self.changed("poster", custom, 2):
            code, report = self.invoke("poster")
            self.assertEqual((code, report["errors"]), (0, []))
            with self.changed("poster", wrong_type):
                code, report = self.invoke("poster")
                self.assertEqual(code, 1)
                self.assertTrue(any("picker image" in error for error in report["errors"]))

    def test_false_link_and_stale_composition(self):
        def broken(_, rows):
            rows["picker"]["data"]["button"] = [13] * 4
            rows["picker"]["data"]["season"] = [9] * 4
            rows["seasons"]["data"]["button"] = [13] * 4
            rows["rebound"]["data"]["clip"] = [9, 9]
            rows["light"]["data"]["clipSize"] = [10, 12]
            rows["dark"]["theme"] = "Light"
            rows["loading"]["data"]["shimmer"]["clip"] = [9] * 8
            rows["pending"]["data"]["surface"][2] = 9
            rows["preview"]["data"]["card"] = [13] * 4
            rows["detail"]["data"]["shade"] = [9] * 4

        with self.changed("poster", broken):
            code, report = self.invoke("poster")
            self.assertEqual(code, 1)
            for key in ("picker", "seasons", "rebound", "light", "dark", "loading", "pending", "preview", "detail"):
                self.assertTrue(any(error.startswith(key) for error in report["errors"]), key)
            self.assertTrue(any("picker/variant season" in error for error in report["errors"]))

    def test_consistently_wrong_text_button_is_not_a_valid_control(self):
        def wrong(_, rows):
            rows["seasons"]["data"]["button"] = [13] * 4

        with self.changed("poster", wrong, 0), self.changed("poster", wrong, 1), self.changed("poster", wrong, 2):
            code, report = self.invoke("poster")
            self.assertEqual(code, 1)
            self.assertTrue(any("seasons" in error and "9 DIP" in error for error in report["errors"]))

    def test_boundaries_and_restoration(self):
        def altered(_, rows):
            rows["home-below"]["data"]["zone"] = [43, 43]
            rows["home-wide"]["data"]["banner"] = [43, 43]
            rows["shelf-at"]["data"]["shelf"][0] = 35
            rows["library-above"]["data"]["scrollRight"] = 43
            rows["search-at"]["data"]["results"] = [43, 43]
            rows["search-below"]["data"]["text"] = [9] * 4
            rows["search-wide"]["screen"] = False

        def not_restored(_, rows):
            rows["library-at"]["data"]["header"] = [43, 43]

        with self.changed("inset", altered), self.changed("inset", not_restored, index=2):
            code, report = self.invoke("inset")
            self.assertEqual(code, 1)
            for key in ("home-below", "home-wide", "shelf-at", "library-above", "search-at", "search-below",
                        "search-wide", "library-at/restored"):
                self.assertTrue(any(error.startswith(key) for error in report["errors"]), key)

    def test_hidden_shimmer_without_clip(self):
        def hidden(_, rows):
            rows["pending"]["data"]["shimmer"].update(drawing=False, clip=None)

        with self.changed("poster", hidden):
            code, report = self.invoke("poster")
            self.assertEqual(code, 0)
            self.assertFalse(report["readings"]["pending"][1]["shimmerDrawing"])

    def test_png_missing_corrupt_wrong_size_or_old_pixels(self):
        for kind, key, raw, expected in (("poster", "loading", None, "loading/variant"),
                                         ("poster", "loading", b"PNG", "不是 PNG"),
                                         ("poster", "loading", png(720, 35, 13), "像素尺寸不同"),
                                         ("poster", "arrived", png(1140, 35, 9), "可见面积减少"),
                                         ("poster", "rebound", png(1140, 35, 0), "偏离理论面积"),
                                         ("inset", "home-below", png(719, 25, 0, close_glyph=True), "偏离理论面积"),
                                         ("inset", "home-at", png(720, 43, 16, right=35), "实屏右沿"),
                                         ("inset", "home-at", png(720, 35, 9), "实屏左沿")):
            path = self.sets[kind][1] / f"design-tokens-{key}-screen.png"
            original = path.read_bytes()
            with self.subTest(key=key, expected=expected):
                try:
                    if raw is None:
                        path.unlink()
                    else:
                        path.write_bytes(raw)
                    code, report = self.invoke(kind)
                    self.assertEqual(code, 1)
                    self.assertTrue(any(expected in error for error in report["errors"]), report["errors"])
                finally:
                    path.write_bytes(original)


if __name__ == "__main__":
    unittest.main()
