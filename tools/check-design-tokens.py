"""匿名设计资源三轮对照。用法见 --help，仅依赖 Windows GDI+ 和 Python 标准库。"""
import argparse
from contextlib import contextmanager
import ctypes as c
import json
import math
from pathlib import Path
from statistics import median
import sys


WIDTHS = {"below": 719, "at": 720, "above": 721, "back": 719, "wide": 1960}
ROWS = {f"{page}-{step}" for page in ("home", "shelf", "library", "search") for step in WIDTHS}
CARDS = {"pending", "arrived", "rebound", "light", "dark"}
KEYS = ROWS | CARDS | {"loading", "detail", "preview", "picker", "seasons"}
STAGES = ("base", "variant", "restored")


def require(valid, message):
    if not valid:
        raise ValueError(message)


@contextmanager
def read_png(path, client):
    """从实屏 PNG 解码局部采样点，不依赖运行探针时的内存缓冲区。"""
    with path.open("rb") as stream:
        require(stream.read(8) == b"\x89PNG\r\n\x1a\n", "不是 PNG")
    lib = c.WinDLL("gdiplus.dll", winmode=0x800)
    token, bitmap = c.c_size_t(), c.c_void_p()
    # GdiplusStartupInput 由版本、空回调和两个关闭选项构成，按指针宽度对齐。
    options = (c.c_size_t * 4)(1, 0, 0, 0)
    require(lib.GdiplusStartup(c.byref(token), options, None) == 0, "GDI+ 未就绪")
    try:
        require(lib.GdipCreateBitmapFromFile(str(path), c.byref(bitmap)) == 0, "PNG 无法解码")
        width, height = c.c_uint(), c.c_uint()
        require(lib.GdipGetImageWidth(bitmap, c.byref(width)) == 0
                and lib.GdipGetImageHeight(bitmap, c.byref(height)) == 0
                and client == [width.value, height.value], "PNG 与客户区像素尺寸不同")

        def rgb(x, y):
            color = c.c_uint()
            require(0 <= x < width.value and 0 <= y < height.value
                    and lib.GdipBitmapGetPixel(bitmap, x, y, c.byref(color)) == 0, "实屏取样越界")
            return color.value >> 16 & 255, color.value >> 8 & 255, color.value & 255

        yield rgb
    finally:
        if bitmap.value:
            lib.GdipDisposeImage(bitmap)
        lib.GdiplusShutdown(token)


def contrast(first, second):
    return max(abs(a - b) for a, b in zip(first, second))


def local_color(samples):
    return tuple(map(median, zip(*samples)))


def screen_edge(rgb, rect, scale, target):
    """对多条横线独立找第一个连续异色区，避开圆角、字幕和图片到达时的少量噪声。"""
    _, y, _, h = (round(value * scale) for value in rect)
    lines = []
    for position in (.18, .25, .31, .38, .62, .68, .75, .82):
        row = round(y + h * position)
        # 逐列找局部突变，远端底色与当前列的累计色差可能只是渐变。单个亮点不算边沿。
        start = round(14 * scale) - 3
        pixels = [rgb(x, row) for x in range(start, round((target + 18) * scale))]
        for i in range(3, len(pixels) - 2):
            if contrast(pixels[i], pixels[i - 1]) < 10:
                continue
            outside = local_color(pixels[i - 3:i])
            if all(contrast(color, outside) >= 10 for color in pixels[i:i + 3]):
                lines.append(start + i)
                break
    require(len(lines) >= 5, "边沿没有足够可辨认的图像行")
    edge = median(lines)
    require(sum(abs(x - edge) <= 1 for x in lines) >= 5, "边沿位置在各行间不稳定")
    return edge


def matches_marker(pixel, dx):
    red, green, blue = pixel
    return (red - max(green, blue) if dx == 1 else green - max(red, blue)) >= 120


def corner_background(rgb, x, y, dx, scale):
    """仅用边沿以外的像素估计本行底色。叉号笔画和孤点不能主导底色或渐变方向。"""
    stride = max(1, round(scale))
    samples = [rgb(x - k * stride * dx, y) for k in range(1, 10)]
    slopes = []
    for channel in zip(*samples):
        steps = [a - b for a, b in zip(channel, channel[1:])]
        step = median(steps)
        # 同一色阶差至少重复六次才外推，避免放大抖动。九点中的一个异常值最多污染两个差分。
        slopes.append(step / stride if steps.count(step) >= 6 else 0)
    center = local_color(samples)
    return lambda i: tuple(c + slope * (5 * stride + i) for c, slope in zip(center, slopes))


def corner_pixels(rgb, rect, scale, marked):
    """实图记录左红右绿的色带，深色占位和对照控件记录与外部背景可区分的像素。"""
    x, y, w, h = rect
    # Popup 允许半 DIP 位置，取边沿最近的物理像素，恰在半像素处向右下取整。
    left, top, right, bottom = (math.floor(value * scale + .5) for value in (x, y, x + w, y + h))
    side = round(16 * scale)
    require(right - left >= side * 2 and bottom - top >= side * 2, "图片没有足够可测面积")
    counts = []
    for x0, y0, dx, dy in ((left, top, 1, 1), (right - 1, top, -1, 1),
                           (right - 1, bottom - 1, -1, -1), (left, bottom - 1, 1, -1)):
        count = 0
        contrasts = []
        # 从每行的图片内侧向外走，遇到底色即止，避免把窄窗右上角的关闭叉号算进轮播图。
        for j in range(side):
            row = y0 + j * dy
            background = corner_background(rgb, x0, row, dx, scale)
            if marked:
                require(not matches_marker(background(0), dx), "外部背景和图片色带无法区分")
            for i in reversed(range(side)):
                pixel = rgb(x0 + i * dx, row)
                outside = background(i)
                if i == side - 1:
                    contrasts.append(contrast(pixel, outside))
                visible = matches_marker(pixel, dx) if marked else contrast(pixel, outside) >= 10
                if not visible:
                    break
                count += 1
        require(median(contrasts) > 10, "图片内侧与背景色差不足，边角不可辨")
        counts.append(count)
    return counts


def near(actual, expected, tolerance=0.05):
    return type(actual) in (float, int) and abs(actual - expected) <= tolerance


def vector(values, expected, tolerance=0.05):
    return isinstance(values, list) and len(values) == len(expected) and all(
        near(actual, target, tolerance) for actual, target in zip(values, expected))


def measured_corners(value):
    return isinstance(value, list) and len(value) == 4 and all(
        type(x) in (int, float) and 0 <= x < math.inf for x in value)


def input_errors(frames, transitions):
    """沿真实采集顺序验证断点往返、到图、重绑和主题切换，不能只核对键集合。"""
    errors = []
    for page in ("home", "shelf", "library", "search"):
        if [key for key in frames if key.startswith(page + "-")] != [f"{page}-{step}" for step in WIDTHS]:
            errors.append(f"{page} 断点采样顺序错误")
    pictures = ["loading", "pending", "arrived", "preview", "rebound", "light", "dark", "detail"]
    if [key for key in frames if key in pictures] != pictures:
        errors.append("海报加载、预览、重绑或明暗往返顺序错误")
    expected = [key for key in frames if key.startswith(("home-", "search-"))]
    if (not isinstance(transitions, list) or any(not isinstance(event, dict) for event in transitions)
            or [event.get("key") for event in transitions] != expected):
        return errors + ["指针焦点切换记录缺失、重复、多余或顺序错误"]
    events = {event["key"]: event for event in transitions}
    # 本轮核对截图期间的稳定性。三轮相同场景的输入条件另在 compare 中交叉核对。
    for key, frame in frames.items():
        before = frame.get("before")
        if (not isinstance(before, dict) or not {"focused", "name", "state"} <= before.keys()
                or type(before.get("foreground")) is not bool or type(before.get("pointerInside")) is not bool
                or before != frame.get("after")
                or before["foreground"] is not frame["after"]["foreground"]
                or before["pointerInside"] is not frame["after"]["pointerInside"]):
            errors.append(f"{key} 截图前后焦点、前台或指针状态缺失或变化")
            continue
        if before["foreground"] is not True:
            errors.append(f"{key} 截图未持有主窗前台")
        if key in events:
            event = events[key]
            if not all(isinstance(state, dict) and state.get("foreground") is True
                       and state.get("pointerInside") is before["pointerInside"]
                       for state in (event.get("before"), event.get("after"))):
                errors.append(f"{key} 聚焦期间前台或指针状态缺失或变化")
            target = ("Grid", "Root") if key.startswith("home-") else ("TextBox", "TextBox")
            if event.get("accepted") is not True or not all(
                    isinstance(state, dict) and (state.get("focused"), state.get("name")) == target
                    and state.get("state") == "Pointer" for state in (event.get("after"), before)):
                errors.append(f"{key} 未稳定取得目标控件的指针焦点")
    return errors


def read_run(folder):
    receipt = json.loads((folder / "design-tokens.json").read_text(encoding="utf-8-sig"))
    require(receipt["stage"] == "complete", f"采集未完成，最后阶段 {receipt['stage']}")
    frames = {row["key"]: row for row in receipt["frames"]}
    require(len(frames) == len(receipt["frames"]), "存在重复采样")
    require(set(frames) == KEYS, f"缺少或多余采样 {sorted(KEYS ^ set(frames))}")
    require(isinstance(receipt["id"], str) and len(receipt["id"]) == 32, "缺少独立运行标识")
    errors = input_errors(frames, receipt.get("transitions"))
    if receipt.get("resizeAttempts") != []:
        errors.append("移窗重试记录缺失或发生重试")
    if "lostForegroundAt" not in receipt or receipt["lostForegroundAt"] is not None:
        errors.append("前台观察记录缺失或曾失去前台")
    return receipt["id"], receipt["work"], frames, errors


def compare(kind, folders):
    runs = [read_run(folder) for folder in folders]
    require(len({run[0] for run in runs}) == 3, "不能重复使用同一轮证据")
    require(all(run[1] == runs[0][1] for run in runs), "主屏工作区不一致")
    # 旧回执缺少输入记录时仍输出实屏测量，便于定位白框干扰或窗口回退。
    errors = [f"{stage} {error}" for stage, run in zip(STAGES, runs) for error in run[3]]
    readings = {}
    for key in sorted(KEYS):
        entries = readings[key] = []
        for index, (folder, (_, _, frames, _)) in enumerate(zip(folders, runs)):
            row = frames[key]
            found = row["data"]
            scale = row["scale"]
            inset = 43 if index == 1 and kind == "inset" else 35
            radius = 13 if index == 1 and kind == "poster" else 9
            sample = {"stage": STAGES[index], "screen": row["screen"], "scale": scale}
            entries.append(sample)

            def check(valid, message):
                if not valid:
                    errors.append(f"{key}/{STAGES[index]} {message}")

            def check_radius(name, value):
                check(vector(found[name], [value] * 4), f"{name} 实测 {found[name]}，四角应均为 {value} DIP")

            check(row["primary"] is True and row["screen"] is True, "缺少主屏实拍")
            check(row.get("before") == runs[0][2][key].get("before"), "三轮同一场景的焦点、前台或指针位置不一致")
            check(row["client"] == runs[0][2][key]["client"] and scale == runs[0][2][key]["scale"]
                  and scale == frames["home-at"]["scale"] and 0.5 <= scale <= 5, "客户区或缩放不一致")
            check(near(row["page"][2], row["width"], 1) or key == "seasons", "页面未铺满客户区")
            check(near(row["width"] * scale, row["client"][0], 0.5), "窗口 DIP 与物理像素不匹配")
            check(row["theme"] == ("Light" if key == "light" else "Dark"), "明暗主题未切到目标")
            if key in CARDS:
                check(found["id"] == ("tokens-poster" if key in {"pending", "arrived"} else "tokens-rebound"), "容器条目不符")
                check(found["pending"] is (key == "pending") and found["image"] is (key != "pending"), "到图状态不符")
                check_radius("library", radius)
                check(vector(found["clip"], [radius] * 2), f"合成裁切半径应为 {radius} DIP")
                check(vector(found["clipSize"], found["content"][2:]), "合成裁切未覆盖实际图层")
            if key in CARDS | {"loading", "detail", "preview"}:
                check_radius("frame", radius)
                sample["posterDip"] = found["frame"]
                if key != "loading":
                    check_radius("surface", radius)
                if key != "preview":
                    shimmer = found["shimmer"]
                    check(vector(shimmer["radius"], [radius] * 4), "占位层半径未跟随")
                    check(shimmer["active"] is (key in {"loading", "pending"}), "占位层启停错误")
                    check(shimmer["drawing"] is (shimmer["clip"] is not None), "扫光图层与裁切状态不符")
                    if shimmer["drawing"]:
                        check(shimmer["active"] and vector(shimmer["clip"], [radius] * 8), "扫光裁切错误或到图后仍在绘制")
                    sample["shimmerDrawing"] = shimmer["drawing"]
            if key == "detail":
                check_radius("shade", radius)
                check(found["image"] is True, "详情未到图")
            if key == "preview":
                check_radius("card", 16)
                check_radius("details", 16)
                check(vector(found["clip"], [16] * 8), "预览外卡的合成裁切未保持 16 DIP")
            if key in {"picker", "seasons"}:
                sample["textButtonDip"] = found["button"]
                if key == "picker":
                    check_radius("selection", 8)
                    check_radius("season", radius)
                    sample["seasonDip"] = found["season"]
                    sample["smallImageDip"] = found["image"]
            if key in ROWS:
                page, step = key.split("-")
                check(row["client"][0] == round(WIDTHS[step] * scale), "窗口未到达目标断点")
                target = 25 if step in {"below", "back"} else inset
                if page == "search":
                    target = 32
                    check_radius("search", 10)
                    check_radius("text", 10)
                    check(found["count"] > 0, "搜索结果为空")
                    names = ("header", "margin", "results")
                elif page == "library":
                    names = ("header", "margin", "wall")
                    check(found["alpha"] is False and near(found["scrollRight"], 0, 1), "库页滚动视口脱离右沿或出现字母条")
                else:
                    if step == "wide":
                        target = 50  # 独立基准客户区 1960 DIP，内容封顶 1860 DIP。
                    names = ("shelf",) if page == "shelf" else ("banner", "shelf", "zone", "overlay")
                    if page == "home":
                        check_radius("card", 16)
                sample.update(targetDip=target, actualDip={name: found[name] for name in names})
                for name in names:
                    check(vector(found[name], [target] * 2, 1), f"{name} 实测 {found[name]}，应为 {target} DIP")
            if row["screen"] is not True:
                continue
            name = f"design-tokens-{key}-screen.png"
            check(row["file"] == name, "截图文件名不符")
            try:
                with read_png(folder / name, row["client"]) as rgb:
                    if key in ROWS:
                        box = found["hero" if page == "home" else "art"]
                        edge = screen_edge(rgb, box, scale, target)
                        sample["imageLeftPx"] = edge
                        check(near(edge, target * scale, 1.5), "实屏左沿与独立预期不符")
                        check(near(edge, box[0] * scale, 2.5 * scale), "实屏图片与实际控件位置不符")
                        # 右侧仅量确有图片延伸到边界的位置。末行不满或格宽取整造成的空隙不是页边距。
                        if page == "home" or page in {"shelf", "library"} and step in {"at", "above"}:
                            def mirrored(x, y):
                                return rgb(row["client"][0] - 1 - x, y)

                            right = screen_edge(mirrored, box, scale, target)
                            sample["imageRightPx"] = right
                            check(near(right, target * scale, 1.5), "实屏右沿与独立预期不符")
                    if key in CARDS | {"loading", "detail", "preview"}:
                        marker = key not in {"loading", "pending"}
                        surface = found.get("content", found["art"])
                        sample["cornerPx"] = corner_pixels(rgb, surface, scale, marker)
                        sample["radiusDip"] = radius
                    elif key.startswith(("home-", "search-")):
                        home = key.startswith("home-")
                        sample["cornerPx"] = corner_pixels(rgb, found["hero" if home else "box"], scale, False)
                        sample["radiusDip"] = 16 if home else 10
                    if "cornerPx" in sample:
                        ideal = round(16 * scale) ** 2 - (1 - math.pi / 4) * (sample["radiusDip"] * scale) ** 2
                        check(all(near(value, ideal, 9 * scale) for value in sample["cornerPx"]),
                              f"实屏角像素 {sample['cornerPx']} 偏离理论面积 {ideal:.1f} px²")
            except (OSError, ValueError) as exc:
                errors.append(f"{key}/{STAGES[index]} {exc}")

        data = [run[2][key]["data"] for run in runs]
        scale = entries[0]["scale"]
        if key in ROWS:
            target = (entries[1]["targetDip"] - entries[0]["targetDip"]) * scale
            for field, side in (("imageLeftPx", "左"), ("imageRightPx", "右")):
                if all(field in entry for entry in entries):
                    edges = [entry[field] for entry in entries]
                    if not near(edges[1] - edges[0], target, 2) or not near(edges[2], edges[0], 1):
                        errors.append(f"{key} 实屏{side}沿 {edges} px，预期变化 {target} px 并复原")
        if key.startswith("search-"):
            for name in ("box", "text", "art"):
                if any(not vector(sample[name], data[0][name], 1) for sample in data[1:]):
                    errors.append(f"{key} 搜索 {name} 误联动")
        if key in {"picker", "seasons", "detail"}:
            for name in (("button", "image") if key == "picker" else ("button",)):
                # 缩略图和普通按钮使用系统圆角。允许系统值不同，但三轮都必须实测四角。
                values = [sample[name] for sample in data]
                if not all(measured_corners(value) for value in values):
                    errors.append(f"{key} {name} 缺少有效的四角测量值")
                elif any(value != values[0] for value in values[1:]):
                    errors.append(f"{key} {name} 误联动 {values}")
                elif name == "button" and key in {"picker", "seasons"} and not vector(values[0], [9] * 4):
                    errors.append(f"{key} 剧集组文字按钮四角应均为 9 DIP")
        if all("cornerPx" in entry for entry in entries):
            before, change, restored = [entry["cornerPx"] for entry in entries]
            jitter = 5 if key in {"loading", "pending"} else 3
            if max(abs(a - b) for a, b in zip(before, restored)) > jitter * scale ** 2:
                errors.append(f"{key} 实屏边角没有恢复")
            for i, (a, b) in enumerate(zip(before, change)):
                # 半径从 9 到 13 时每角理论少 (13²-9²)×(1-π/4) ≈ 19 平方 DIP。
                delta = (a - b) / scale ** 2
                passed = 8 <= delta <= 32 if kind == "poster" and key not in ROWS else abs(delta) <= jitter
                if not passed:
                    errors.append(f"{key} 第 {i + 1} 角可见面积减少 {delta:.2f} 平方 DIP，不符合 {kind} 预期")
    return dict(kind=kind, passed=not errors, errors=errors, runs=[run[0] for run in runs], readings=readings)


def main():
    parser = argparse.ArgumentParser(description="交叉核验匿名实屏、实际属性和设计参数的独立预期")
    parser.add_argument("kind", choices=("inset", "poster"))
    for name in STAGES:
        parser.add_argument(name, type=Path, help="包含 design-tokens.json 与实拍 PNG 的日志目录")
    args = parser.parse_args()
    try:
        result = compare(args.kind, [getattr(args, name) for name in STAGES])
    except (OSError, ValueError, KeyError, TypeError, IndexError) as exc:
        result = dict(kind=args.kind, passed=False, errors=[str(exc)])
    print(json.dumps(result, indent=2, ensure_ascii=False, allow_nan=False))
    return 0 if result["passed"] else 1


if __name__ == "__main__":
    sys.exit(main())
