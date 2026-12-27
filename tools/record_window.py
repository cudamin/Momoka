"""用 FFmpeg 的 Windows Graphics Capture 录制一个已打开的窗口。"""

import argparse
import ctypes
from ctypes import wintypes
from dataclasses import dataclass
from datetime import datetime
import os
from pathlib import Path
import subprocess
import sys
from uuid import uuid4

ROOT = Path(__file__).resolve().parents[1]
BUILD = "ffmpeg-2026-12-24-git-2e805fa820-essentials_build"
TIMEOUT_MARGIN = 15
# Windows 等待子进程时使用 DWORD 毫秒，0xFFFFFFFF 表示无限等待。
MAX_SECONDS = 0xFFFFFFFE // 1000 - TIMEOUT_MARGIN


@dataclass(frozen=True)
class Window:
    pid: int
    hwnd: int
    kind: str
    minimized: bool

    def __str__(self):
        state = "（已最小化）" if self.minimized else ""
        return f"PID {self.pid}  HWND {self.hwnd}  {self.kind}{state}"


def is_momoka(pid):
    kernel = ctypes.windll.kernel32
    kernel.OpenProcess.restype = wintypes.HANDLE
    process = wintypes.HANDLE(kernel.OpenProcess(0x1000, False, pid))  # QUERY_LIMITED_INFORMATION
    if not process:
        return False
    try:
        path = ctypes.create_unicode_buffer(32768)
        size = wintypes.DWORD(len(path))
        return (kernel.QueryFullProcessImageNameW(process, 0, path, ctypes.byref(size))
                and Path(path.value).name.lower() == "momoka.exe")
    finally:
        kernel.CloseHandle(process)


def windows(pid):
    user = ctypes.windll.user32
    found = []

    @ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)
    def collect(handle, _):
        hwnd = wintypes.HWND(handle)
        if user.IsWindowVisible(hwnd):
            owner = wintypes.DWORD()
            user.GetWindowThreadProcessId(hwnd, ctypes.byref(owner))
            kind = ctypes.create_unicode_buffer(256)
            if owner.value and user.GetClassNameW(hwnd, kind, len(kind)):
                found.append(Window(owner.value, handle, kind.value, bool(user.IsIconic(hwnd))))
        return True

    if not user.EnumWindows(collect, 0):
        raise OSError("无法枚举当前桌面的窗口。")
    # 只检查 Momoka 主窗的进程名。设置等副窗可以没有标题，按同一进程列出。
    owners = {pid} if pid is not None else {
        w.pid for w in found if w.kind == "MomokaHost" and is_momoka(w.pid)
    }
    return [w for w in found if w.pid in owners]


def select_window(candidates, hwnd):
    if hwnd is not None:
        candidates = [w for w in candidates if w.hwnd == hwnd]
    else:
        main = [w for w in candidates if w.kind == "MomokaHost"]
        if main:
            candidates = main
    if not candidates:
        raise ValueError("找不到目标窗口。请打开 Momoka，或核对 --pid 和 --hwnd。")
    if len(candidates) != 1:
        raise ValueError("有多个窗口，请用 --list 查看后指定 --hwnd。")
    if candidates[0].minimized:
        raise ValueError("请先还原要录制的窗口。")
    return candidates[0]


def ffmpeg_paths():
    if "LOCALAPPDATA" in os.environ:
        yield Path(os.environ["LOCALAPPDATA"]) / "MomokaTools" / BUILD / "bin/ffmpeg.exe"
    for folder in os.get_exec_path():
        path = Path(folder.strip('"'))
        if path.is_absolute():
            yield path / "ffmpeg.exe"


def find_ffmpeg(explicit):
    candidates = [explicit.absolute()] if explicit else ffmpeg_paths()
    for exe in candidates:
        if exe.suffix.lower() != ".exe" or not exe.is_file():
            continue
        try:
            # 部分旧版在找不到滤镜时也返回 0，必须核对选项。静止窗口需要补帧才能按时结束。
            info = subprocess.check_output([exe, "-hide_banner", "-h", "filter=gfxcapture"],
                                           stderr=subprocess.STDOUT, timeout=5)
            if b"hwnd" not in info or b"dup_frames" not in info:
                continue
            encoders = subprocess.check_output([exe, "-hide_banner", "-encoders"],
                                               stderr=subprocess.STDOUT, timeout=5)
            if b"libx264" in encoders.split():
                return exe
        except (OSError, subprocess.SubprocessError):
            continue
    raise ValueError("缺少支持 libx264 和 gfxcapture 的 hwnd、dup_frames 选项的 FFmpeg。"
                     "请按 docs/开发与验证.md 安装，或用 --ffmpeg 指定新版 ffmpeg.exe。")


def record(args, window, exe, output):
    # 只向 FFmpeg 传入已核对的非零句柄。不能回退到屏幕坐标或选取同名窗口。
    graph = (f"gfxcapture=hwnd={window.hwnd}:max_framerate={args.fps}:dup_frames=1:"
             f"capture_cursor={int(not args.no_cursor)}:capture_border=1:display_border=1:"
             "width=-2:height=-2:resize_mode=scale_aspect,hwdownload,format=bgra,format=yuv420p")
    output.parent.mkdir(parents=True, exist_ok=True)
    partial = output.with_name(f".{uuid4().hex}.mp4")
    print(f"正在录制 {window}，最长 {args.seconds} 秒。回到此终端按小写 q 可提前保存。", flush=True)
    try:
        subprocess.run([exe, "-hide_banner", "-loglevel", "error", "-stats", "-n",
                        "-abort_on", "empty_output", "-filter_complex", graph, "-an",
                        "-c:v", "libx264", "-preset", "veryfast", "-crf", "18",
                        "-r", str(args.fps), "-fps_mode", "cfr", "-t", str(args.seconds),
                        "-movflags", "+faststart", partial], check=True, timeout=args.seconds + TIMEOUT_MARGIN)
        partial.rename(output)  # Windows 在目标已存在时拒绝重命名，包括录制期间创建的同名文件。
    finally:
        partial.unlink(missing_ok=True)
    print(f"已保存 {output}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--pid", type=int, help="目标进程 ID，默认只找 Momoka")
    parser.add_argument("--hwnd", type=lambda s: int(s, 0), help="窗口句柄，默认选 Momoka 主窗口")
    parser.add_argument("--list", action="store_true", help="只列出目标进程的窗口")
    parser.add_argument("--seconds", type=int, default=15, help="最长录制秒数，默认 15")
    parser.add_argument("--fps", type=int, default=30, help="每秒帧数，默认 30")
    parser.add_argument("--no-cursor", action="store_true", help="隐藏鼠标指针")
    parser.add_argument("--out", type=Path, help="新 MP4 文件路径，默认存入 artifacts/recordings")
    parser.add_argument("--ffmpeg", type=Path, help="指定 ffmpeg.exe 路径")
    args = parser.parse_args()
    if sys.platform != "win32":
        parser.error("录屏需要 Windows 桌面。")
    if not 1 <= args.seconds <= MAX_SECONDS or not 1 <= args.fps <= 120:
        parser.error(f"--seconds 范围为 1 到 {MAX_SECONDS}，--fps 范围为 1 到 120。")
    if args.list:
        candidates = windows(args.pid)
        if not candidates:
            print("未找到可见窗口。")
        for window in candidates:
            print(window)
        return
    output = (args.out.absolute() if args.out else ROOT / "artifacts/recordings" /
              datetime.now().strftime("Momoka-%Y%m%d-%H%M%S-%f.mp4"))
    if output.suffix.lower() != ".mp4" or output.exists():
        raise ValueError("请指定尚不存在的 .mp4 文件，已有录像不会被覆盖。")
    exe = find_ffmpeg(args.ffmpeg)
    record(args, select_window(windows(args.pid), args.hwnd), exe, output)


if __name__ == "__main__":
    try:
        main()
    except KeyboardInterrupt:
        sys.exit("已取消录制。")
    except subprocess.TimeoutExpired:
        sys.exit("录制超时。请检查窗口是否仍在显示。")
    except subprocess.CalledProcessError:
        sys.exit("录制失败。请检查窗口捕获权限、FFmpeg 编码器和剩余磁盘空间。")
    except (OSError, ValueError) as error:
        sys.exit(str(error))
