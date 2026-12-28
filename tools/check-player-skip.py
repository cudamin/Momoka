"""离线核对 playback 白底入场及独占红青片实屏。参数指向各自原始日志目录。"""
import argparse
from collections import Counter
import hashlib
import importlib.util
import json
import math
from pathlib import Path
import re
import struct


SPEC = importlib.util.spec_from_file_location("check_design_tokens", Path(__file__).with_name("check-design-tokens.py"))
png = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(png)
require = png.require
PHASES = ("000", "054", "115", "continued", "settled")
SCENES = ("none", "short", "long")


def screens(directory, prefix, keys, result):
    size, files = None, {}
    result["sha256"] = hashes = {}
    for key in keys:
        path = directory / f"{prefix}-{key}-screen.png"
        with path.open("rb") as stream:
            header = stream.read(24)
        require(len(header) == 24 and header[:8] == b"\x89PNG\r\n\x1a\n" and header[12:16] == b"IHDR", f"{key} PNG 无效")
        current = list(struct.unpack(">II", header[16:24]))
        require(all(120 <= v <= 8192 for v in current) and (not size or current == size), f"{key} 客户区尺寸异常")
        files[key], size = path, current
        hashes[key] = hashlib.sha256(path.read_bytes()).hexdigest()
    require(len(set(hashes.values())) == len(keys), "不同场景重复使用同一张 PNG")
    result["client"] = size
    return size, files


def bounds(points):
    xs, ys = zip(*points)
    return min(xs), min(ys), max(xs) + 1, max(ys) + 1


def pixels(rgb, box):
    l, t, r, b = box
    return {(x, y): rgb(x, y) for y in range(t, b) for x in range(l, r)}


def luminance(rgb):
    def channel(v):
        value = v / 255
        return value / 12.92 if value <= .04045 else ((value + .055) / 1.055) ** 2.4
    return sum(k * channel(v) for k, v in zip((.2126, .7152, .0722), rgb))


def white(directory, result, errors):
    raw = (directory / "player-skip-white.jsonl").read_text(encoding="utf-8-sig")
    rows = [json.loads(line) for line in raw.splitlines()]
    require([row["phase"] for row in rows] == list(PHASES), "白底入场、接续或重新入场记录缺失")
    layout = (directory / "player-skip-layout.txt").read_text(encoding="utf-8-sig")
    require("白底入场、同轮片头换片尾、下一轮收起和重新入场通过" in layout, "缺少真实控件取消复验回执")
    size, paths = screens(directory, "player-skip-white", ("empty", *PHASES), result)
    frame = rows[0]
    scale = frame["scale"]
    require(.75 <= scale <= 5 and all(abs(frame[k] * scale - n) <= 2 for k, n in zip(("width", "height"), size)),
            "白底记录与实屏尺寸不符")
    left, top, right, bottom = frame["box"]
    require(abs(frame["width"] - right - 20) <= 1 and abs(bottom - top - 40) <= 1 and 100 <= right - left <= 122,
            "白底窗口按钮尺寸或右边距不符")
    l, t, r, b = (round(v * scale) for v in frame["box"])
    sample = l - 4, t - 4, r + 4, b + 4
    with png.read_png(paths["empty"], size) as rgb:
        base = pixels(rgb, sample)
    require(sum(min(c) >= 235 for c in base.values()) >= .98 * len(base), "负对照不是明亮白底")
    result["frames"] = frames = {}
    ink = {}
    for row in rows:
        phase = row["phase"]
        require(all(row[k] == frame[k] for k in ("scale", "width", "height", "box")) and row["commands"] == 0
                and row["caption"] == ("跳过片尾" if phase == "continued" else "跳过片头"), f"{phase} 命中框、命令或文案异常")
        with png.read_png(paths[phase], size) as rgb:
            shown = pixels(rgb, sample)
        area = [p for p in shown if png.contrast(shown[p], base[p]) > 55]
        if not area or max(abs(a - e) for a, e in zip(bounds(area), (l, t, r, b))) > 1:
            errors.append(f"{phase} 实屏按钮未对齐报告的命中框")
            continue
        pad = round(4 * scale)
        body = {p: c for p, c in shown.items() if l + pad <= p[0] < r - pad and t + pad <= p[1] < b - pad}
        face, count = Counter(body.values()).most_common(1)[0]
        require(count > len(body) * .45, f"{phase} 无法定位按钮底色")
        data = frames[phase] = {"face": face, "bounds": bounds(area)}
        # 只取内侧亮字，分开图标与标题。多处实心笔画必须达到门槛，排除边线、亮点及抗锯齿边缘。
        split = l + round((33 + row["offset"]) * scale)
        ink[phase] = set()
        for part, minimum, threshold in (("icon", 3, 3), ("title", 8, 4.5)):
            points = {p: c for p, c in body.items() if (p[0] < split) == (part == "icon") and min(c) > max(face) + 45}
            needed = max(2, round(minimum * scale ** 2))
            if len(points) < needed:
                errors.append(f"{phase} 缺少 {part} 可见笔画")
                continue
            if part == "title":
                ink[phase] = set(points)
            fg = sorted(points.values(), key=luminance, reverse=True)[needed - 1]
            ratio = (luminance(fg) + .05) / (luminance(face) + .05)
            data[part] = {"ink": len(points), "bounds": bounds(points), "color": fg, "contrast": round(ratio, 3)}
            if ratio < threshold:
                errors.append(f"{phase} {part} 对比度 {ratio:.3f} < {threshold}")
    a, b1, c, continued, final = rows
    for key in ("opacity", "offset"):
        require(all(math.isfinite(row[key]) for row in rows) and a[key] < b1[key] < c[key] < final[key]
                and abs(continued[key] - c[key]) <= .001, f"白底 {key} 未连续入场或同轮接续")
    require(.65 <= a["opacity"] and abs(a["offset"] + 6) <= .01 and final["opacity"] == 1 and final["offset"] == 0,
            "白底入场起点或终点错误")
    if all(ink.get(name) for name in PHASES):
        x0, x1, x2, xc, xe = [bounds(ink[name])[0] for name in PHASES]
        if not (x0 < x1 < x2 and abs(x2 - xc) <= 1 and abs(xe - x0 - 6 * scale) <= 2):
            errors.append("实屏图文未在固定边框内移动或接续")
        if len(ink["115"] ^ ink["continued"]) < 8 * scale ** 2:
            errors.append("片尾标题与片头相同")


def standalone_log(text, size):
    require("失败：" not in text and text.count("独占本地探针 PID=") == 1, "独占探针失败或混入其他轮次")
    steps = ["standalone-red.mp4、standalone-cyan.mp4", "通过：正式 libmpv 接受原生 loadfile replace 换片",
             "通过：同窗换片保留原播放器窗口", "通过：青色样片原本无章", "通过：独占预览 none 内部指针",
             "通过：已发出本地章节更新", "通过：已撤回独占跳过片头提示", "通过：已撤回独占跳过片尾提示",
             "通过：独占预览 short 内部指针", "通过：已发出匿名长章节更新", "通过：独占预览 long 内部指针",
             "通过：窗口关闭后后台原生资源回收任务也已完成", "重启原生窗口识别：", "重启和再起播均通过", "收尾：所有本轮播放器窗口已消失"]
    at = 0
    for step in steps:
        at = text.find(step, at)
        require(at >= 0, f"独占探针缺少 {step}")
        at += len(step)
    points = re.findall(r"独占预览 (\w+) 内部指针已在时间轴 (\d+),(\d+)，播放仍暂停", text)
    require(tuple(p[0] for p in points) == SCENES and len({p[1:] for p in points}) == 1, "三场指针坐标不一致")
    _, x, y = points[0]
    scale = round((size[0] - int(x)) / 58 * 8) / 8
    require(.75 <= scale <= 5 and abs(size[1] - int(y) - 15 * scale) <= 1, "指针与窗口比例不符")
    return scale


def bands(delta, s):
    # 无章节只多一行时刻，章节出现时还应多出独立的标题底板。排除时间轴及零星标记。
    rows = Counter(y for x, y in delta)
    groups = []
    for y in sorted(rows):
        if rows[y] < 7 * s:
            continue
        if not groups or groups[-1][-1] + 1 < y:
            groups.append([])
        groups[-1].append(y)
    return [bounds([(x, y) for x, y in delta if group[0] <= y <= group[-1]])
            for group in groups if len(group) >= 8 * s]


def preview(reference, current, button, s, scene, errors):
    l, t, r, b = button
    changed = {p for p in current if png.contrast(current[p], reference[p]) >= 22}
    covered = sum(l + 2 <= x < r - 2 and t + 2 <= y < b - 2 for x, y in changed)
    if covered > 0:
        errors.append(f"{scene} 按钮内部有 {covered} 个像素改变")
    boxes = bands(changed, s)
    result = {"regions": boxes, "covered": covered, "gap": [], "ink": []}
    if len(boxes) != (1 if scene == "none" else 2):
        errors.append(f"{scene} 未检测到完整独立的时刻或章节")
        return result
    for i, (x, y, right, bottom) in enumerate(boxes):
        gap = max(l - right, x - r, t - bottom, y - b)
        result["gap"].append(gap)
        if gap < round(8 * s) - 1:
            errors.append(f"{scene} 时刻或章节到按钮的实屏间隔仅 {gap}px")
        ink = sum(x <= u < right and y <= v < bottom and min(current[u, v]) >= 175 for u, v in changed)
        result["ink"].append(ink)
        is_time = i == len(boxes) - 1
        width = (right - x) / s
        low, high, count = (22, 145, 12) if is_time else (9, 70, 5) if scene == "short" else (115, 1000, 60)
        if not low <= width <= high or ink < count * s ** 2:
            errors.append(f"{scene} {'时刻' if is_time else '章名'} 宽度或笔画不符")
    return result


def standalone(directory, result, errors):
    keys = ("opening", "ending", "cleared", *("preview-" + s for s in SCENES))
    size, paths = screens(directory, "standalone-skip", keys, result)
    log = (directory / "standalone-playback-probe.txt").read_text(encoding="utf-8-sig")
    s = result["scale"] = standalone_log(log, size)
    w, h = size
    area = 0, max(h - round(220 * s), 0), w, h - round(34 * s)
    require(0 < area[3] - area[1] and w * (area[3] - area[1]) <= 3_000_000, "独占采样区域尺寸异常")

    def capture(key, rect):
        with png.read_png(paths[key], size) as rgb:
            red, green, blue = rgb(w // 2, h // 2)
            require(red < 105 and green > 145 and blue > 145, f"{key} 不是切换后的青色样片")
            return pixels(rgb, rect)

    ref = capture("ending", area)
    corner = max(0, w - round(230 * s)), area[1], w, h - round(48 * s)
    empty = capture("cleared", corner)
    opening = capture("opening", corner)
    for key, shot in (("ending", ref), ("opening", opening)):
        delta = {p for p in empty if png.contrast(empty[p], shot[p]) >= 35}
        require(delta, f"{key} 未找到独占按钮")
        l, t, r, b = box = bounds(delta)
        ink = {p for p in delta if l + 3 <= p[0] < r - 3 and t + 3 <= p[1] < b - 3 and min(shot[p]) >= 175}
        result[key] = {"box": box, "ink": len(ink)}
        if len(ink) < 24 * s ** 2 or abs((w - r) / s - 20) > 2 or abs((b - t) / s - 40) > 3 or not 85 <= (r - l) / s <= 175:
            errors.append(f"{key} 独占按钮位置、尺寸或可见字形异常")
    button = result["ending"]["box"]
    if button != result["opening"]["box"] or sum(png.contrast(opening[p], ref[p]) > 30 for p in opening) < 8 * s ** 2:
        errors.append("片头片尾按钮跳位或未换字")
    for scene in SCENES:
        result[scene] = preview(ref, capture("preview-" + scene, area), button, s, scene, errors)


def main(args=None):
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument("--white", type=Path)
    mode.add_argument("--standalone", type=Path)
    options = parser.parse_args(args)
    report = {"errors": []}
    try:
        check = white if options.white else standalone
        check(options.white or options.standalone, report, report["errors"])
        code = int(bool(report["errors"]))
    except (OSError, ValueError, IndexError, TypeError, KeyError, OverflowError) as error:
        report["errors"].append(str(error))
        code = 2
    report["status"] = ("pass", "fail", "invalid")[code]
    print(json.dumps(report, ensure_ascii=False, indent=2))
    return code


if __name__ == "__main__":
    raise SystemExit(main())
