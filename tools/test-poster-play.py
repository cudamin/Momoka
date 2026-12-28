"""离线合成播放键正反例。生成的图和门禁数据只用于测试检查器，不能作为应用实屏。"""
from contextlib import redirect_stdout
import hashlib
import importlib.util
import io
import json
from pathlib import Path
import struct
import sys
import tempfile
import unittest
from unittest.mock import patch
import zlib


SPEC = importlib.util.spec_from_file_location("check_poster_play", Path(__file__).with_name("check-poster-play.py"))
check = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(check)
KEY = "light-700-black"
DARK = (242, 246, 250)
LIGHT = (21, 24, 29)
BLACK, WHITE = (0,) * 3, (255,) * 3
CASES = [f"{theme}-{width}-{tone}" for theme in ("light", "dark", "hc-resources")
         for width in (700, 1120) for tone in ("black", "white")]


def bounds(scale=1, cases=CASES):
    lines = []
    for key in cases:
        ink = DARK if key.startswith("dark") else LIGHT if key.startswith("light") else BLACK
        lines.append(f"{key} scale={scale} viewport={key.split('-')[-2]},900 actions=235.25,72.75,170,255 "
                     f"play=296.25,176.25,48,48 glyph=311.25,190.25,20,20 ink=#FF{bytes(ink).hex().upper()}")
    return "\n".join(lines)


def pixels(key=KEY, scale=1, *, bg=None, fault=None):
    ink, surface = (DARK, (84, 87, 90)) if key.startswith("dark") else (LIGHT, (162, 164, 166))
    tone = WHITE if key.endswith("white") else BLACK
    shade = (121, 122, 124) if tone == WHITE else (6, 7, 9)
    if key.startswith("hc-"):
        ink, surface = BLACK, WHITE
        shade = WHITE if tone == WHITE else (198, 198, 198)
    surface = bg or surface

    def active(x, y):
        # 独立给定画布顶点 (-6,-8)、(-6,8)、(9,0)，加上亚像素偏移。
        dx = (x + .5) / scale - 320.25
        dy = (y + .5) / scale - 200.25
        if dx * dx + dy * dy >= 24 * 24:
            return shade
        if fault == "occlusion" and dx >= 17:
            return BLACK
        if fault == "blank":
            return surface
        if fault == "dot":
            return ink if (x, y) == (320, 200) else surface
        if fault == "filled" and abs(dx) < 5 and abs(dy) < 4:
            return ink
        if fault != "stem" and abs(dx + 6) < .8 and abs(dy) < 8:
            return ink
        if -6 <= dx <= 9 and abs(abs(dy) - (9 - dx) * 8 / 15) < .65 and (dy > 0 or fault != "slope"):
            return ink
        if fault == "adjacent" and dx * dx + dy * dy < 13 * 13:
            return (96, 96, 96)
        return surface

    return (lambda x, y: tone), active


def actions(key, scale=1, weak=False, local=False):
    idle, active = pixels(key, scale)
    normal = BLACK if key.startswith("hc-") else WHITE
    ink = (46, 125, 50) if weak and key.startswith("light-") else normal
    before, after = [], []
    for button, glyph, x in (("WatchedButton", "EC61", 301.25), ("FavoriteButton", "EB52", 337.25)):
        rect = f"rect={x},297.75,20,20"
        before.append(f"{key}/{button}/icon ink=#FF{bytes(normal).hex()} {rect}")
        after.append(f"{key}/{button} glyph={glyph} ink=#FF{bytes(ink).hex()} {rect} writes=2 plays=0")
        if local:
            after[-1] += f" surface={int(key.startswith('hc-'))} area={x - 2},295.75,24,24"

    def draw(on):
        def color(x, y):
            dx = (x + .5) / scale - 311.25
            dy = (y + .5) / scale - 307.75
            watched = dx < 18
            dx = dx if watched else dx - 36
            radius_sq = dx * dx + dy * dy
            if not on and 7.5 ** 2 < radius_sq < 9 ** 2:
                return normal
            if on and radius_sq < 9 ** 2 and not (watched and abs(dy) <= 2 and abs(dx) < 5):
                return ink
            if local and on and key.startswith("hc-") and max(abs(dx), abs(dy)) < 12:
                return WHITE
            return active(x, y)
        return color

    images = {"idle": idle, "active": draw(False), "selected": draw(True)}
    if local and key.startswith("hc-"):
        def ring(cx):
            def focused(x, y):
                d = max(abs((x + .5) / scale - cx), abs((y + .5) / scale - 307.75))
                return BLACK if 15 <= d < 17 else images["selected"](x, y)
            return focused
        images["focus-WatchedButton"] = ring(311.25)
        images["focus-FavoriteButton"] = ring(347.25)
    return before, after, images


def picture(width, color):
    def chunk(tag, content):
        return struct.pack(">I", len(content)) + tag + content + struct.pack(">I", zlib.crc32(tag + content))

    # 只绘制三颗按钮附近的区域，其余像素保持空白。
    rows = [bytes(width * 3 + 1)] * 900
    for y in (*range(158, 242), *range(290, 326)):
        pixels_rgb = bytes(c for x in range(278, 364) for c in color(x, y))
        rows[y] = bytes(1 + 278 * 3) + pixels_rgb + bytes((width - 364) * 3)
    header = struct.pack(">IIBBBBB", width, 900, 8, 2, 0, 0, 0)
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", header) + chunk(b"IDAT", zlib.compress(b"".join(rows), 1))
            + chunk(b"IEND", b""))


def archive(folder, *, low=False, wrong_size=False, selected=False, weak=False, local=False, cases=CASES):
    raw = folder / "raw"
    raw.mkdir(exist_ok=True)
    screen = "主屏（IsPrimary）"
    actual = "主窗口开在第 1 块屏幕（共 2 块，主屏）"
    run = dict(processId=123, directory="fixture", screen=screen, screenActual=actual, sharedCount=1,
               assemblySha256="A" * 64, executableSha256="B" * 64, exitCode=0, verdict="pass")
    summary = dict(kind="probe-gate", sections=["poster-contrast"], strict=True, verdict="pass", originalRun=run,
                   total=2, passed=2, failed=0, hostExitCode=0, screenFailure=False, hostFailure=False,
                   sourceDirectory="fixture", screen=screen, screenActual=actual)
    for name, field, content in (("shell-probe.json", "reportSha256", json.dumps([{"Passed": True}] * 2)),
                                 ("shell-probe-scope.txt", "scopeSha256", "执行区域：poster-contrast")):
        for parent in (folder, raw):
            (parent / name).write_bytes(content.encode())
        summary[field] = hashlib.sha256(content.encode()).hexdigest()
    (folder / "screen.txt").write_text(f"请求：{screen}\n实际：{actual}\n", encoding="utf-8")
    (folder / "summary.json").write_text(json.dumps(summary), encoding="utf-8")
    (raw / "poster-extremes-bounds.txt").write_text(bounds(cases=cases), encoding="utf-8")
    before, after = [], []
    count = len(cases) * (3 if selected else 2)
    if local and selected:
        count += 2 * sum(key.startswith("hc-") for key in cases)
    manifest = [f"共 {count} 张截图", "原始目录：", "fixture"]
    for key in cases:
        width = 700 if "-700-" in key else 1120
        bg = (89, 91, 93) if low and key.startswith("light") and key.endswith("black") else None
        images = dict(zip(("idle", "active"), pixels(key, bg=bg)))
        if selected:
            unmarked, marked, images = actions(key, weak=weak, local=local)
            before.extend(unmarked)
            after.extend(marked)
        for state, draw in images.items():
            name = f"poster-{key}-{state}.png"
            data = picture(width + int(wrong_size and key == KEY), draw)
            (raw / name).write_bytes(data)
            manifest.append(f"{Path('fixture') / 'logs' / name}  {len(data)} 字节")
    if selected:
        (raw / "poster-extremes.txt").write_text("\n".join(before))
        (raw / "poster-selected.txt").write_text("\n".join(after))
    (folder / "screens.txt").write_text("\n".join(manifest), encoding="utf-8")


def invoke(folder, *options):
    with patch.object(sys, "argv", ["check-poster-play.py", str(folder), *options]), redirect_stdout(io.StringIO()) as output:
        exit_code = check.main()
    return exit_code, json.loads(output.getvalue())


class PosterPlayTests(unittest.TestCase):
    def test_selected_contrast_and_simulated_hc_cli(self):
        with tempfile.TemporaryDirectory() as directory:
            folder = Path(directory)
            archive(folder, selected=True)
            status, result = invoke(folder, "--selected")
            self.assertEqual((status, result.get("passed")), (0, 24), result)
            archive(folder, weak=True, selected=True)
            status, result = invoke(folder, "--selected")
            self.assertEqual((status, result.get("passed")), (1, 20), result)
            self.assertTrue(all(key.startswith("light-") and "-white/" in key for key in result["failed"]))
            self.assertEqual(invoke(folder)[0], 0)

    def test_native_hc_archive_has_its_own_complete_matrix(self):
        native = [f"hc-system-{w}-{tone}" for w in (700, 1120) for tone in ("black", "white")]
        with tempfile.TemporaryDirectory() as directory:
            folder = Path(directory)
            archive(folder, selected=True, local=True, cases=native)
            for args, total in (((), 4), (("--selected",), 8)):
                status, report = invoke(folder, *args)
                self.assertEqual((status, report.get("passed")), (0, total), report)
                self.assertIn("hc-system", report["scope"])
                self.assertTrue(all(row["key"].startswith("hc-system-") for row in report["rows"]))
            with (folder / "screens.txt").open("a", encoding="utf-8") as stream:
                stream.write("\nfixture/logs/poster-dark-700-white-selected.png  123 字节")
            self.assertEqual(invoke(folder)[0], 2)
            for invalid in (native[1:], native + [KEY], native + CASES, [k for k in CASES if k.startswith("hc-")]):
                with self.assertRaises(ValueError):
                    check.parse_bounds(bounds(cases=invalid))

    def test_hc_local_surface_coverage(self):
        with tempfile.TemporaryDirectory() as directory:
            folder = Path(directory)
            archive(folder, selected=True, local=True)
            status, result = invoke(folder, "--selected")
            self.assertEqual((status, result.get("passed")), (0, 24), result)
            marked = [r for r in result["rows"] if r["localSurface"]]
            self.assertEqual(len(marked), 8)
            self.assertTrue(all(r["key"].startswith("hc-") and r["surface"] == "#FFFFFF" for r in marked))
            self.assertTrue(all(r["keyboardFocus"]["passed"] for r in marked))
            image = folder / "raw" / "poster-hc-resources-700-black-focus-WatchedButton.png"
            data = image.read_bytes()
            image.write_bytes(data + b" ")
            self.assertEqual(invoke(folder, "--selected")[0], 2)
            image.write_bytes(data)
            records = folder / "raw" / "poster-selected.txt"
            original = records.read_text()
            for bad in (original.replace("surface=0", "surface=1"), original.replace("area=299", "area=295"),
                        original.replace(" surface=0 area=299.25,295.75,24,24", "", 1), original.replace("area=299", "area=nan")):
                records.write_text(bad)
                self.assertEqual(invoke(folder, "--selected")[0], 2)

    def test_focus_edges_missing_wrong_target_or_obscured_ink(self):
        key = "hc-resources-700-black"
        rect = (301.25, 297.75, 20, 20)
        for scale in (1, 1.25, 1.5, 1.75, 2):
            layout = check.parse_bounds(bounds(scale))[key]
            _, _, frames = actions(key, scale, local=True)
            host, target = frames["selected"], frames["focus-WatchedButton"]
            self.assertTrue(check.sample_focus(layout, rect, host, target)["passed"])
            for bad in (host, frames["focus-FavoriteButton"], lambda x, y: target(x, y) if x > 300 * scale else host(x, y),
                        lambda x, y: WHITE if 304 * scale < x < 318 * scale and 300 * scale < y < 315 * scale else target(x, y)):
                self.assertFalse(check.sample_focus(layout, rect, host, bad)["passed"])

    def test_hc_surface_is_local_and_respects_the_system_pair(self):
        key = "hc-resources-700-white"
        rect = (301.25, 297.75, 20, 20)
        case = key + "/WatchedButton"
        # 自定义窗口文字和底色的原始对比度足够。白图透出后，未做局部保护的选中图标不合格。
        window, ink, diluted = (17,) * 3, (136,) * 3, (69,) * 3
        for scale in (1, 1.25, 1.5, 1.75, 2):
            layout = check.parse_bounds(bounds(scale))[key]
            layout["ink"] = ink
            _, _, images = actions(key, scale)

            def recolor(draw, side=0):
                def color(x, y):
                    if draw(x, y) == BLACK:
                        return ink
                    px, py = (x + .5) / scale, (y + .5) / scale
                    if (px - 320.25) ** 2 + (py - 200.25) ** 2 < 24 ** 2:
                        return window
                    return window if max(abs(px - 311.25), abs(py - 307.75)) < side else diluted
                return color

            states = [{case: (rect, ink)}, {case: (rect, ink, (299.25, 295.75, 24, 24))}]
            active = recolor(images["active"])
            selected = recolor(images["selected"], 12)
            args = (key, "WatchedButton", layout, states)
            result = check.sample_action(*args, active, selected)
            self.assertTrue(result["passed"])
            self.assertAlmostEqual(result["ratio"], 5.3268, places=4)
            original = check.sample_action(*args[:3], [states[0]] * 2, active, recolor(images["selected"]))
            self.assertFalse(original["passed"])
            self.assertAlmostEqual(original["ratio"], 2.7048, places=4)
            for side in (0, 10, 15):
                with self.assertRaises(ValueError):
                    check.sample_action(*args, active, recolor(images["selected"], side))
            with self.assertRaises(ValueError):
                check.sample_action(*args, recolor(images["active"], 12), selected)

    def test_selected_records_reject_wrong_or_missing_evidence(self):
        with tempfile.TemporaryDirectory() as directory:
            raw = Path(directory)
            entries = [actions(key) for key in CASES]
            (raw / "poster-extremes.txt").write_text("\n".join(line for rows, _, _ in entries for line in rows))
            lines = [line for _, rows, _ in entries for line in rows]
            text = "\n".join(lines)
            for bad in ("\n".join(lines[1:]), text + "\n" + lines[0], text.replace("writes=2", "writes=1"),
                        text.replace("plays=0", "plays=1"), text.replace("EC61", "EB52"), text.replace("#FF", "#80")):
                (raw / "poster-selected.txt").write_text(bad)
                with self.assertRaises(ValueError):
                    check.action_records(raw)

    def test_selected_dpi_and_wrong_state_or_position(self):
        case = KEY + "/WatchedButton"
        rect = (301.25, 297.75, 20, 20)
        states = [{case: (rect, WHITE)}] * 2
        for scale in (1, 1.25, 1.5, 1.75, 2):
            layout = check.parse_bounds(bounds(scale))[KEY]
            _, _, images = actions(KEY, scale)
            args = (KEY, "WatchedButton", layout, states, images["active"])
            self.assertTrue(check.sample_action(*args, images["selected"])["passed"])
            for fake in (images["idle"], images["active"], lambda x, y: WHITE,
                         lambda x, y: images["selected"](x + round(36 * scale), y)):
                with self.assertRaises(ValueError):
                    check.sample_action(*args, fake)
            shifted = [states[0], {case: ((302, 297.75, 20, 20), WHITE)}]
            with self.assertRaisesRegex(ValueError, "位置"):
                check.sample_action(KEY, "WatchedButton", layout, shifted, images["active"], images["selected"])

    def test_reference_ratios_and_unrounded_threshold(self):
        self.assertEqual(check.ratio(WHITE, BLACK), 21)
        self.assertAlmostEqual(check.luminance((128,) * 3), .2158605, places=6)
        for bg, expected in (((91, 104, 80), False), ((108, 95, 119), True)):
            row = check.sample(KEY, check.parse_bounds(bounds())[KEY], *pixels(bg=bg))
            self.assertAlmostEqual(row["ratio"], 3, places=4)
            self.assertIs(row["passed"], expected)

    def test_actual_dpi_and_fractional_positions(self):
        for scale in (1, 1.25, 1.5, 1.75, 2):
            layout = check.parse_bounds(bounds(scale))
            for key in CASES:
                with self.subTest(key=key, scale=scale):
                    self.assertTrue(check.sample(key, layout[key], *pixels(key, scale))["passed"])
            bad = check.sample(KEY, layout[KEY], *pixels(scale=scale, bg=(89, 91, 93)))
            self.assertFalse(bad["passed"])
            self.assertAlmostEqual(bad["ratio"], 2.608926, places=6)

    def test_local_failure_with_passing_outer_ring(self):
        result = check.sample(KEY, check.parse_bounds(bounds())[KEY], *pixels(bg=(104,) * 3, fault="adjacent"))
        self.assertGreater(result["ratio"], 3)
        self.assertLess(result["adjacentMin"], 3)
        self.assertFalse(result["passed"])
        pair = result["weakest"]
        self.assertEqual((pair["ink"], pair["adjacent"]), (LIGHT, (96,) * 3))

    def test_bad_shapes_do_not_become_contrast_results(self):
        for fault in ("blank", "dot", "filled", "slope", "stem", "occlusion"):
            with self.subTest(fault=fault), self.assertRaises(ValueError):
                check.sample(KEY, check.parse_bounds(bounds())[KEY], *pixels(fault=fault))

    def test_mismatched_frames(self):
        idle, active = pixels()
        white_idle, white_active = pixels("light-700-white")
        for before, after in ((idle, idle), (active, idle), (white_idle, active), (idle, white_active),
                              (idle, pixels("dark-700-black")[1]), (idle, pixels("hc-resources-700-black")[1])):
            with self.assertRaises(ValueError):
                check.sample(KEY, check.parse_bounds(bounds())[KEY], before, after)

    def test_missing_duplicate_shifted_or_invalid_fields(self):
        text = bounds()
        for bad in (text.split("\n", 1)[1], text + "\n" + text.splitlines()[0], text.replace("ink=#FF", "ink=#77"),
                    text.replace("play=296", "play=298"), text.replace("glyph=311", "glyph=315"),
                    text.replace("scale=1", "scale=nan"), text.replace("scale=1", "scale=1 scale=1"),
                    text.replace("viewport=700", "viewport=701"), text.replace(" glyph=311.25,190.25,20,20", "")):
            with self.assertRaises(ValueError):
                check.parse_bounds(bad)

    def test_full_png_archive_cli_and_low_contrast_exit(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            archive(root)
            status, result = invoke(root)
            self.assertEqual((status, result.get("passed")), (0, 12), result)
            archive(root, low=True)
            status, result = invoke(root)
            self.assertEqual((status, result.get("failed")), (1, ["light-1120-black", KEY]), result)
            archive(root, wrong_size=True)
            status, result = invoke(root)
            self.assertEqual(status, 2)
            self.assertIn("尺寸", result["invalid"])

    def test_receipt_or_picture_mismatch_exits_invalid(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            archive(root)
            summary = root / "summary.json"
            original = summary.read_bytes()
            for key, value in (("sharedCount", 2), ("screenActual", "副屏"), ("verdict", "fail"),
                               ("assemblySha256", ""), ("processId", None)):
                changed = json.loads(original)
                changed["originalRun"][key] = value
                summary.write_text(json.dumps(changed), encoding="utf-8")
                self.assertEqual(invoke(root)[0], 2)
            summary.write_bytes(original)
            for name in ("shell-probe.json", "shell-probe-scope.txt", f"poster-{KEY}-active.png"):
                path = root / "raw" / name
                data = path.read_bytes()
                path.write_bytes(data + b" ")
                self.assertEqual(invoke(root)[0], 2)
                path.write_bytes(data)


if __name__ == "__main__":
    unittest.main(verbosity=2)
