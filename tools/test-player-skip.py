"""合成图单独检查跳过验收工具正反例，不能充当播放实屏。"""
from contextlib import redirect_stdout
import importlib.util
import io
import json
from pathlib import Path
import struct
import tempfile
import unittest
import zlib


SPEC = importlib.util.spec_from_file_location("player_skip", Path(__file__).with_name("check-player-skip.py"))
check = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(check)
WHITE = (255, 255, 255)
CYAN = (0, 240, 240)
DARK = (32, 34, 37)


def picture(path, width, height, background, blocks):
    data = bytearray(bytes(background) * width * height)
    for (l, t, r, b), color in blocks:
        for y in range(t, b):
            start = (y * width + l) * 3
            data[start:start + (r - l) * 3] = bytes(color) * (r - l)

    def chunk(name, body):
        return struct.pack(">I", len(body)) + name + body + struct.pack(">I", zlib.crc32(name + body))

    rows = b"".join(b"\0" + data[i:i + 3 * width] for i in range(0, len(data), 3 * width))
    path.write_bytes(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0))
                     + chunk(b"IDAT", zlib.compress(rows)) + chunk(b"IEND", b""))


def bright(folder, fault=""):
    def shot(phase, blocks):
        picture(folder / f"player-skip-white-{phase}-screen.png", 380, 245, DARK if fault == "dark" else WHITE, blocks)
    shot("empty", [])
    rows = []
    for i, phase in enumerate(check.PHASES):
        offset = (-6, -2, -.2, -.2, 0)[i]
        if fault == "clock" and phase == "continued":
            offset = -6
        continued = phase == "continued"
        box = [252, 135, 360, 175]
        rows.append(dict(phase=phase, offset=offset, opacity=(.7, .83, .97, .97, 1)[i], width=380, height=245,
                         scale=1, box=box, caption="跳过片尾" if continued else "跳过片头", commands=int(fault == "command")))
        x = 268 + (0 if fault == "frozen" else round(offset))
        face = (128,) * 3 if fault == "contrast" and i == 0 else (65 - 4 * i,) * 3
        if continued:
            face = (57,) * 3
        end = 61 if continued and fault != "caption" else 68
        title = [((x + 22, 148, x + end, 161), WHITE)]
        if fault == "speck" and i == 0:
            title = [((x + 22, 148, x + 23, 149), WHITE)]
        shot(phase, [(box, face), ((x, 149, x + 9, 159), WHITE), *title])
    (folder / "player-skip-white.jsonl").write_text("\n".join(map(json.dumps, rows)), encoding="utf-8")
    (folder / "player-skip-layout.txt").write_text("白底入场、同轮片头换片尾、下一轮收起和重新入场通过", encoding="utf-8")


def standalone(folder, fault=""):
    def shot(phase, blocks):
        picture(folder / f"standalone-skip-{phase}-screen.png", 396, 328, CYAN, blocks)
    log = ["独占本地探针 PID=1；素材：standalone-red.mp4、standalone-cyan.mp4。", "通过：正式 libmpv 接受原生 loadfile replace 换片",
           "通过：同窗换片保留原播放器窗口", "通过：青色样片原本无章"]
    key = "通过：独占预览 {} 内部指针已在时间轴 338,313，播放仍暂停"
    log.extend([key.format("none"), "通过：已发出本地章节更新", "通过：已撤回独占跳过片头提示", "通过：已撤回独占跳过片尾提示",
                key.format("short"), "通过：已发出匿名长章节更新", key.format("long"), "通过：窗口关闭后后台原生资源回收任务也已完成",
                "重启原生窗口识别：", "重启和再起播均通过", "收尾：所有本轮播放器窗口已消失"])
    if fault == "log":
        log.pop(8)
    (folder / "standalone-playback-probe.txt").write_text("\n".join(log), encoding="utf-8")
    shot("cleared", [])
    button = [((252, 200, 376, 240), DARK), ((270, 214, 349, 227), WHITE)]
    shot("opening", [*button, ((340, 215, 348, 222), DARK)])
    shot("ending", button)
    time = [((115, 268, 171, 291), DARK), ((125, 274, 161, 284), WHITE)]
    shot("preview-none", [*button, *time])
    short = [((131, 242, 155, 266), DARK), ((137, 248, 149, 260), WHITE)]
    shot("preview-short", [*button, *time, *short])
    chapter = [((40, 226, 244, 266), DARK), ((51, 238, 231, 254), WHITE)]
    if fault == "occlusion":
        chapter.extend([((247, 225, 302, 257), DARK)])
    if fault == "gap":
        chapter.extend([((244, 226, 248, 260), DARK)])
    if fault == "missing":
        chapter = [((0, 212, 1, 213), DARK)]
    if fault == "empty":
        chapter = chapter[:1]
    if fault == "repeat":
        chapter = list(short)
    shot("preview-long", [*button, *time, *chapter])


class SkipChecks(unittest.TestCase):
    def run_case(self, create, fault, status, pattern=""):
        with tempfile.TemporaryDirectory() as directory:
            create(Path(directory), fault)
            out = io.StringIO()
            with redirect_stdout(out):
                code = check.main(["--white" if create == bright else "--standalone", directory])
            data = json.loads(out.getvalue())
            self.assertEqual(code, status, data)
            self.assertIn(pattern, " ".join(data["errors"]))
            return data

    def test_bright(self):
        self.assertEqual(len(self.run_case(bright, "", 0)["frames"]), 5)
        for fault, code, phrase in (("contrast", 1, "对比度"), ("clock", 2, "连续入场"), ("frozen", 1, "实屏图文"),
                                    ("speck", 1, "可见笔画"), ("dark", 2, "负对照"), ("command", 2, "命令"), ("caption", 2, "同一张")):
            with self.subTest(fault=fault):
                self.run_case(bright, fault, code, phrase)

    def test_standalone(self):
        self.assertEqual(self.run_case(standalone, "", 0)["long"]["gap"][0], 8)
        for fault, code, phrase in (("log", 2, "独占探针缺少"), ("occlusion", 1, "按钮内部"), ("gap", 1, "间隔"),
                                    ("missing", 1, "完整独立"), ("empty", 1, "笔画"), ("repeat", 2, "同一张")):
            with self.subTest(fault=fault):
                self.run_case(standalone, fault, code, phrase)


if __name__ == "__main__":
    unittest.main()
