"""Windows 实录回归。运行 py tools/test_record_window.py，样片保留在 artifacts/verification。"""

import ctypes
import hashlib
import io
import json
import os
import subprocess
import sys
import time
import tkinter as tk
import unittest
from contextlib import contextmanager, redirect_stderr, redirect_stdout
from pathlib import Path
from tempfile import TemporaryDirectory
from unittest.mock import patch
from uuid import uuid4

import record_window as recorder

ROOT = Path(__file__).resolve().parents[1]


@contextmanager
def desktop_lock():
    # 与 SelfCheckRun.MutexName 共用桌面，等待期间可以 Ctrl+C 中断。
    identity = os.environ["USERDOMAIN"] + "\\" + os.environ["USERNAME"]
    name = r"Local\Momoka.SelfCheck.v1." + hashlib.sha256(identity.encode()).hexdigest()[:24].upper()
    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel.CreateMutexW.restype = ctypes.c_void_p
    mutex = ctypes.c_void_p(kernel.CreateMutexW(None, False, name))
    if not mutex:
        raise ctypes.WinError(ctypes.get_last_error())
    try:
        for _ in range(120):
            result = kernel.WaitForSingleObject(mutex, 250)
            if result in (0, 0x80):  # 正常取得或前一个持有者已退出
                try:
                    yield
                finally:
                    kernel.ReleaseMutex(mutex)
                return
            if result != 0x102:  # WAIT_TIMEOUT
                raise ctypes.WinError(ctypes.get_last_error())
        raise TimeoutError("Momoka 桌面锁占用超过 30 秒")
    finally:
        kernel.CloseHandle(mutex)


class Options(unittest.TestCase):
    def test_documented_entry_and_options(self):
        guide = (ROOT / "docs/开发与验证.md").read_text(encoding="utf-8")
        verification = (ROOT / "docs/guides/verification/README.md").read_text(encoding="utf-8")
        self.assertIn("../../开发与验证.md#单窗口录屏", verification)
        section = guide.split("### 单窗口录屏\n", 1)[1].split("\n##", 1)[0]
        for marker in ("-Action Record -Run", recorder.BUILD + ".7z", "artifacts/verification/",
                       "py tools/test_record_window.py", "-WindowHandle", "-Seconds", "-Fps"):
            self.assertIn(marker, section)
        self.assertIn("-Action Record -Run", verification)
        self.assertNotIn("双击", section)

    def test_invalid_capture_limits(self):
        for flag, value in [("--seconds", 0), ("--seconds", 10**15), ("--fps", 0), ("--fps", 121)]:
            argv = ["record_window.py", "--pid", "7", "--hwnd", "10", "--out", "test.mp4", flag, str(value)]
            with self.subTest(flag=flag, value=value), patch("sys.argv", argv), \
                    redirect_stderr(io.StringIO()), self.assertRaises(SystemExit) as outcome:
                recorder.main()
            self.assertEqual(outcome.exception.code, 2)

    def test_no_implicit_target_or_output(self):
        for flags in ([], ["--pid", "7"], ["--pid", "7", "--out", "test.mp4"],
                      ["--pid", "7", "--hwnd", "10"], ["--pid", "7", "--hwnd", "0", "--out", "test.mp4"]):
            with self.subTest(flags=flags), patch("sys.argv", ["record_window.py", *flags]), \
                    redirect_stderr(io.StringIO()), self.assertRaises(SystemExit) as outcome:
                recorder.main()
            self.assertEqual(outcome.exception.code, 2)

    def test_list_does_not_require_an_encoder_or_record(self):
        windows = [recorder.Window(7, 10, "MomokaHost", False), recorder.Window(7, 11, "WinUI", True)]
        with (
            patch("sys.argv", ["record_window.py", "--list", "--pid", "7"]),
            patch.object(recorder, "windows", return_value=windows) as enumerate_windows,
            patch.object(recorder, "find_ffmpeg") as lookup,
            patch.object(recorder, "record") as capture,
            redirect_stdout(io.StringIO()) as output,
        ):
            recorder.main()
        enumerate_windows.assert_called_once_with(7)
        self.assertEqual(output.getvalue().splitlines(), [
            "PID 7  HWND 10  MomokaHost", "PID 7  HWND 11  WinUI（已最小化）",
        ])
        lookup.assert_not_called()
        capture.assert_not_called()

    def test_failed_encoder_cleans_only_its_own_partial_file(self):
        window = recorder.Window(7, 10, "MomokaHost", False)
        for failure in (subprocess.CalledProcessError(1, "ffmpeg"), subprocess.TimeoutExpired("ffmpeg", 30)):
            def fail_after_writing(command, **kwargs):
                Path(command[-1]).write_bytes(b"incomplete")
                raise failure

            with self.subTest(failure=type(failure).__name__), TemporaryDirectory() as folder:
                neighbor = Path(folder) / ".other.mp4"
                neighbor.write_bytes(b"existing")
                output = Path(folder) / "recording.mp4"
                with (
                    patch("sys.argv", ["record_window.py", "--pid", "7", "--hwnd", "10", "--out", str(output), "--evidence"]),
                    patch.object(recorder, "windows", return_value=[window]),
                    patch.object(recorder, "find_ffmpeg", return_value=Path("ffmpeg.exe")),
                    patch.object(subprocess, "run", side_effect=fail_after_writing),
                    redirect_stdout(io.StringIO()), self.assertRaises(type(failure)),
                ):
                    recorder.main()
                self.assertEqual(list(Path(folder).iterdir()), [neighbor])
                self.assertEqual(neighbor.read_bytes(), b"existing")

    def test_main_secondary_and_ambiguous(self):
        main = recorder.Window(1, 10, "MomokaHost", False)
        secondary = recorder.Window(1, 11, "WinUI", False)
        other = recorder.Window(2, 12, "MomokaHost", False)
        minimized = recorder.Window(3, 13, "MomokaHost", True)
        self.assertEqual(recorder.select_window([secondary, main], 10), main)
        self.assertEqual(recorder.select_window([secondary, main], 11), secondary)
        for choices, hwnd in [([], None), ([main], None), ([main, other], None), ([main], 0), ([minimized], 13)]:
            with self.subTest(hwnd=hwnd), self.assertRaises(ValueError):
                recorder.select_window(choices, hwnd)

    def test_backend_selection(self):
        candidates = [Path(name) for name in ("old.exe", "no-dup.exe", "no-x264.exe", "ok.exe")]
        options = b"hwnd dup_frames"
        replies = [b"Unknown filter", b"hwnd", options, b"libx264rgb", options, b"libx264"]
        with patch.object(recorder, "ffmpeg_paths", return_value=candidates), \
                patch.object(Path, "is_file", return_value=True), \
                patch.object(subprocess, "check_output", side_effect=replies):
            self.assertEqual(recorder.find_ffmpeg(None), candidates[-1])
        with self.assertRaises(ValueError):
            recorder.find_ffmpeg(ROOT / "no-such-ffmpeg.exe")
        with patch.object(subprocess, "check_output") as probe, self.assertRaises(ValueError):
            recorder.find_ffmpeg(ROOT / "tools/record_window.py")
        probe.assert_not_called()

    def test_short_clip_is_not_verified(self):
        with TemporaryDirectory() as folder:
            output = Path(folder) / "test.mp4"
            window = recorder.Window(7, 10, "MomokaHost", False)
            args = ["record_window.py", "--pid", "7", "--hwnd", "10", "--out", str(output), "--evidence"]
            short = dict(codec_name="h264", r_frame_rate="30/1", nb_read_frames="1")
            with (
                patch("sys.argv", args), patch.object(recorder, "windows", return_value=[window]),
                patch.object(recorder, "find_ffmpeg", return_value=Path("ffmpeg.exe")),
                patch.object(subprocess, "run", side_effect=lambda cmd, **kw: Path(cmd[-1]).write_bytes(b"short")),
                patch.object(subprocess, "check_output", return_value=json.dumps(dict(streams=[short]))),
                redirect_stdout(io.StringIO()), self.assertRaisesRegex(ValueError, "录制不完整"),
            ):
                recorder.main()
            self.assertEqual(list(Path(folder).iterdir()), [])


class WindowRecording(unittest.TestCase):
    def test_record_covered_window(self):
        folder = ROOT / "artifacts/verification" / uuid4().hex
        folder.mkdir(parents=True)
        ffmpeg = recorder.find_ffmpeg(None, evidence=True)
        ffprobe = ffmpeg.with_name("ffprobe.exe")
        with desktop_lock():
            window = tk.Tk()
            try:
                self.record(window, folder)
            finally:
                window.destroy()

        for name in ("窗口 sample.mp4", "static.mp4", "early.mp4"):
            output = folder / name
            data = subprocess.check_output([
                ffprobe, "-v", "error", "-show_entries", "stream=codec_name,duration,width,height",
                "-of", "json", output,
            ], timeout=10)
            stream, = json.loads(data)["streams"]
            self.assertEqual(stream["codec_name"], "h264")
            if name == "early.mp4":
                self.assertTrue(0 < float(stream["duration"]) < 10)
            else:
                self.assertAlmostEqual(float(stream["duration"]), 2, delta=0.1)
            # 每帧取正中央。可见目标中的青色和运动时的橙色，不能混入上层蓝窗。
            pixels = subprocess.check_output([
                ffmpeg, "-v", "error", "-xerror", "-i", output, "-vf",
                "crop=8:8,scale=1:1,format=rgb24", "-fps_mode", "passthrough", "-f", "rawvideo", "-",
            ], timeout=10)
            colors = list(zip(pixels[::3], pixels[1::3], pixels[2::3]))
            if name != "early.mp4":
                self.assertEqual(len(colors), 2 * 30, name)
                report = json.loads(output.with_suffix(".json").read_text(encoding="utf-8"))
                self.assertEqual(report["pid"], os.getpid())
                self.assertEqual(report["video"], name)
                self.assertEqual(int(report["stream"]["nb_read_frames"]), len(colors))
                self.assertFalse(output.with_suffix(".progress").exists())
                jpeg = output.with_suffix(".jpg")
                subprocess.run([ffmpeg, "-v", "error", "-xerror", "-i", jpeg, "-f", "null", "-"], check=True, timeout=10)
            self.assertTrue(any(g > r + 60 for r, g, b in colors), colors)
            self.assertEqual(any(r > g + 60 for r, g, b in colors), name == "窗口 sample.mp4")
            self.assertFalse(any(b > max(r, g) + 60 for r, g, b in colors), colors)
            print(f"实录通过 {stream}，解码 {len(colors)} 帧，样片 {output}")

    def record(self, window, folder):
        window.title("Momoka recording test")
        window.geometry("420x220+60+60")
        canvas = tk.Canvas(window, bg="#20B79B", highlightthickness=0)
        canvas.pack(fill="both", expand=True)
        bar = canvas.create_rectangle(0, 0, 1, 220, fill="#EF8C42", outline="")
        canvas.create_text(20, 25, anchor="w", text="MOMOKA   /   WINDOW TEST", fill="white")
        window.update()
        get_ancestor = ctypes.windll.user32.GetAncestor
        get_ancestor.restype = ctypes.c_void_p
        hwnd = get_ancestor(ctypes.c_void_p(window.winfo_id()), 2)  # GA_ROOT
        self.assertGreater(hwnd, 0)
        cover = tk.Toplevel(window, bg="#2041DD")
        cover.title(window.title())
        cover.geometry("200x140+170+100")
        cover.lift()
        window.update()

        def run(pid, output, moving=False, early=False):
            command = [sys.executable, ROOT / "tools/record_window.py", "--pid", str(pid), "--hwnd", str(hwnd),
                       "--seconds", "12" if early else "2", "--fps", "30", "--no-cursor", "--out", output]
            if not early:
                command.append("--evidence")
            with subprocess.Popen(command, cwd=folder, stdin=subprocess.PIPE) as child:
                started = time.monotonic()
                while child.poll() is None:
                    elapsed = time.monotonic() - started
                    if moving:
                        canvas.coords(bar, 0, 0, 420 * (elapsed % 1), 220)
                    if early and elapsed > 2.5:
                        child.stdin.write(b"q")
                        child.stdin.flush()
                        early = False
                    window.update()
                    time.sleep(0.016)
                return child.returncode

        output = folder / "窗口 sample.mp4"
        self.assertNotEqual(run(2147483647, output), 0, "拒绝与目标窗口不匹配的 PID")
        self.assertFalse(output.exists())
        self.assertEqual(run(os.getpid(), output, moving=True), 0)
        original = output.read_bytes()
        self.assertNotEqual(run(os.getpid(), output), 0, "拒绝覆盖已有录像")
        self.assertEqual(output.read_bytes(), original)
        canvas.delete(bar)
        window.update()
        self.assertEqual(run(os.getpid(), folder / "static.mp4"), 0)
        self.assertEqual(run(os.getpid(), folder / "early.mp4", early=True), 0)


if __name__ == "__main__":
    unittest.main()
