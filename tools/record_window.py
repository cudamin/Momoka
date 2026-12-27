"""为验证控制脚本录制指定进程的单个窗口。"""

import argparse
import ctypes
from ctypes import wintypes
from dataclasses import dataclass
import json
import os
from pathlib import Path
import subprocess
import sys
from uuid import uuid4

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
            if owner.value == pid and user.GetClassNameW(hwnd, kind, len(kind)):
                found.append(Window(owner.value, handle, kind.value, bool(user.IsIconic(hwnd))))
        return True

    if not user.EnumWindows(collect, 0):
        raise OSError("无法枚举当前桌面的窗口。")
    return found


def select_window(candidates, hwnd):
    candidates = [w for w in candidates if w.hwnd == hwnd]
    if len(candidates) != 1:
        raise ValueError("目标进程中没有唯一匹配的可见窗口，请重新核对回执。")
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


def find_ffmpeg(explicit, evidence=False):
    candidates = [explicit.absolute()] if explicit else ffmpeg_paths()
    for exe in candidates:
        if exe.suffix.lower() != ".exe" or not exe.is_file():
            continue
        if evidence and not exe.with_name("ffprobe.exe").is_file():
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
                     "请按 docs/开发与验证.md 安装，取证还需要同目录的 ffprobe.exe。")


def write_evidence(args, window, exe, video, output):
    # 即使目标窗口提前关闭，FFmpeg 也可能以成功状态退出。完整解码并核对实际帧数。
    data = subprocess.check_output([
        exe.with_name("ffprobe.exe"), "-v", "error", "-count_frames", "-show_entries",
        "stream=codec_name,width,height,duration,r_frame_rate,nb_read_frames", "-of", "json", video,
    ], timeout=args.seconds + TIMEOUT_MARGIN)
    stream, = json.loads(data)["streams"]
    if (stream.get("codec_name") != "h264" or stream.get("r_frame_rate") != f"{args.fps}/1"
            or stream.get("nb_read_frames") != str(args.seconds * args.fps)):
        raise ValueError("录制不完整或帧率不符，未生成通过回执。")
    # 取 12 个等间隔画面，方便代理先看变化，再按需逐帧定位。
    preview = video.with_suffix(".jpg")
    report = video.with_suffix(".json")
    try:
        subprocess.run([exe, "-v", "error", "-nostdin", "-n", "-xerror", "-i", video, "-vf",
                        f"fps=12/{args.seconds},scale=360:-2,tile=3x4", "-frames:v", "1", "-q:v", "3",
                        "-abort_on", "empty_output", preview], check=True, timeout=args.seconds + TIMEOUT_MARGIN)
        result = dict(pid=window.pid, hwnd=window.hwnd, video=output.name, stream=stream)
        report.write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")
        preview.rename(output.with_suffix(".jpg"))
        report.rename(output.with_suffix(".json"))
    finally:
        preview.unlink(missing_ok=True)
        report.unlink(missing_ok=True)


def record(args, window, exe, output):
    # 只向 FFmpeg 传入已核对的非零句柄。不能回退到屏幕坐标或选取同名窗口。
    graph = (f"gfxcapture=hwnd={window.hwnd}:max_framerate={args.fps}:dup_frames=1:"
             f"capture_cursor={int(not args.no_cursor)}:capture_border=1:display_border=1:"
             "width=-2:height=-2:resize_mode=scale_aspect,hwdownload,format=bgra,format=yuv420p")
    output.parent.mkdir(parents=True, exist_ok=True)
    partial = output.with_name(f".{uuid4().hex}.mp4")
    progress = output.with_suffix(".progress")
    options = ["-nostdin", "-progress", progress] if args.evidence else []
    print(f"录制 {window}，最长 {args.seconds} 秒，目标 {output}", flush=True)
    try:
        subprocess.run([exe, "-hide_banner", "-loglevel", "error", "-n", *options,
                        "-abort_on", "empty_output", "-filter_complex", graph, "-an",
                        "-c:v", "libx264", "-preset", "veryfast", "-crf", "18",
                        "-r", str(args.fps), "-fps_mode", "cfr", "-t", str(args.seconds),
                        "-movflags", "+faststart", partial], check=True, timeout=args.seconds + TIMEOUT_MARGIN)
        if args.evidence:
            write_evidence(args, window, exe, partial, output)
        partial.rename(output)  # Windows 在目标已存在时拒绝重命名，包括录制期间创建的同名文件。
    finally:
        partial.unlink(missing_ok=True)
        if args.evidence:
            progress.unlink(missing_ok=True)
    print(f"已保存 {output}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--pid", type=int, required=True, help="本轮验证进程 ID")
    parser.add_argument("--hwnd", type=lambda s: int(s, 0), help="已核对的窗口句柄")
    parser.add_argument("--list", action="store_true", help="只列出目标进程的窗口")
    parser.add_argument("--seconds", type=int, default=15, help="最长录制秒数，默认 15")
    parser.add_argument("--fps", type=int, default=30, help="每秒帧数，默认 30")
    parser.add_argument("--no-cursor", action="store_true", help="隐藏鼠标指针")
    parser.add_argument("--out", type=Path, help="本轮证据目录中的新 MP4 文件")
    parser.add_argument("--evidence", action="store_true", help="禁用终端输入，核对解码帧数，生成预览和回执")
    parser.add_argument("--ffmpeg", type=Path, help="指定 ffmpeg.exe 路径")
    args = parser.parse_args()
    if sys.platform != "win32":
        parser.error("录屏需要 Windows 桌面。")
    if not 1 <= args.seconds <= MAX_SECONDS or not 1 <= args.fps <= 120:
        parser.error(f"--seconds 范围为 1 到 {MAX_SECONDS}，--fps 范围为 1 到 120。")
    if args.pid <= 0:
        parser.error("--pid 必须是正整数。")
    if args.list:
        candidates = windows(args.pid)
        if not candidates:
            print("未找到可见窗口。")
        for window in candidates:
            print(window)
        return
    if not args.hwnd or args.hwnd < 0 or not args.out:
        parser.error("录制必须提供本次的 --hwnd 与 --out。")
    output = args.out.absolute()
    if output.suffix.lower() != ".mp4" or output.exists():
        raise ValueError("请指定尚不存在的 .mp4 文件，已有录像不会被覆盖。")
    if args.evidence and any(output.with_suffix(s).exists() for s in (".jpg", ".json", ".progress")):
        raise ValueError("录制证据路径已被占用。")
    exe = find_ffmpeg(args.ffmpeg, args.evidence)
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
