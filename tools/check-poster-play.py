"""检查 poster-contrast 主屏归档中键盘聚焦海报时的中央播放键。hc-resources 仅模拟高对比度资源。"""
import argparse
import hashlib
import importlib.util
import json
import math
from pathlib import Path
import re
from statistics import median


SPEC = importlib.util.spec_from_file_location("check_design_tokens", Path(__file__).with_name("check-design-tokens.py"))
png = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(png)
require, distance = png.require, png.contrast
CASES = {f"{theme}-{width}-{tone}" for theme in ("dark", "light", "hc-resources")
         for width in (700, 1120) for tone in ("white", "black")}
SYSTEM_CASES = {f"hc-system-{width}-{tone}" for width in (700, 1120) for tone in ("white", "black")}
THRESHOLD = 3.0


def luminance(rgb):
    def linear(value):
        value /= 255
        return value / 12.92 if value <= .04045 else ((value + .055) / 1.055) ** 2.4

    return sum(linear(channel) * weight for channel, weight in zip(rgb, (.2126, .7152, .0722)))


def ratio(first, second):
    high, low = sorted((luminance(first), luminance(second)), reverse=True)
    return (high + .05) / (low + .05)


def parse_bounds(text):
    cases = {}
    for line in text.splitlines():
        key, *items = line.split()
        require((key in CASES or key in SYSTEM_CASES) and key not in cases, "未知或重复的海报样本")
        fields = dict(item.split("=", 1) for item in items)
        require(len(fields) == len(items), f"{key} 重复字段")
        missing = {"scale", "viewport", "actions", "play", "glyph", "ink"} - fields.keys()
        require(not missing, f"{key} 缺少探针字段 {', '.join(sorted(missing))}")
        scale = float(fields["scale"])
        require(1 <= scale <= 5, f"{key} DPI 异常")
        width = int(key.split("-")[-2])
        vw, vh = map(float, fields["viewport"].split(","))
        client = [round(width * scale), round(900 * scale)]
        require([round(vw * scale), round(vh * scale)] == client, f"{key} 客户区不符")
        ax, ay, aw, ah = map(float, fields["actions"].split(","))
        x, y, w, h = map(float, fields["play"].split(","))
        gx, gy, gw, gh = map(float, fields["glyph"].split(","))
        cx, cy = x + w / 2, y + h / 2
        require(0 <= ax <= vw - aw and 0 <= ay <= vh - ah and 167 <= aw <= 171 and 252 <= ah <= 256
                and 47 <= w <= 49 and 47 <= h <= 49 and abs(cx - ax - aw / 2) <= 1
                and abs(cy - ay - ah / 2) <= 1, f"{key} 播放键未在操作层中央")
        require(18 <= gw <= 22 and 18 <= gh <= 22 and abs(gx + gw / 2 - cx - 1) <= 1
                and abs(gy + gh / 2 - cy) <= 1, f"{key} 播放字形尺寸或位置不符")
        require(re.fullmatch(r"#FF[0-9A-F]{6}", fields["ink"], re.I), f"{key} 缺少不透明字色")
        cases[key] = dict(scale=scale, client=client, center=(cx * scale, cy * scale), actions=(ax, ay, aw, ah),
                          radius=min(w, h) * scale / 2, glyph=tuple(v * scale for v in (gx, gy, gw, gh)),
                          ink=tuple(bytes.fromhex(fields["ink"][3:])))
    require(cases.keys() in (CASES, SYSTEM_CASES), "缺少主题、宽度、海报明暗样本或混入其他主题")
    return cases


def sample(key, layout, idle, active):
    cx, cy = layout["center"]
    r = layout["radius"]
    gx, gy, gw, gh = layout["glyph"]
    expected = layout["ink"]
    # 在字形和圆边之间采样。取点用物理像素中心，按实际按钮半径确定内外圈。
    ring = [(x, y) for x in range(round(cx - r), round(cx + r)) for y in range(round(cy - r), round(cy + r))
            if (r * 7 / 12) ** 2 <= (x + .5 - cx) ** 2 + (y + .5 - cy) ** 2 <= (r * 5 / 6) ** 2]
    tone = (255,) * 3 if key.endswith("white") else (0,) * 3
    require(all(idle(x, y) == tone for x, y in ring + [(int(cx), int(cy))]), f"{key} 静止海报底色不符")
    surface = [active(x, y) for x, y in ring]
    bg = tuple(map(round, png.local_color(surface)))
    require(all(distance(color, bg) <= 10 for color in surface), f"{key} 播放键底色被遮挡或取样错位")
    hc = key.startswith("hc-")
    if not hc:
        require((luminance(expected) > luminance(bg)) == key.startswith("dark-"), f"{key} 明暗主题不符")
    # 层外四点判别海报底色和操作态，只用作输入校验。高对比度使用系统窗口色的实色底板。
    shade = (tuple(round(.78 * c + .22 * tone[0]) for c in bg) if hc
             else (121, 122, 124) if tone[0] else (6, 7, 9))
    for dx, dy in ((1, 0), (-1, 0), (0, 1), (0, -1)):
        point = int(cx + 1.5 * r * dx), int(cy + 1.5 * r * dy)
        require(idle(*point) == tone and distance(active(*point), shade) <= 6, f"{key} 操作层底色不符")

    # E768 是空心右三角。左竖笔可能全是抗锯齿像素，只用来辨形。两条斜边分别找接近实际字色的笔画。
    stem, strokes = set(), []
    for x in range(round(gx), round(gx + gw)):
        for y in range(round(gy), round(gy + gh)):
            u, v = (x + .5 - gx) / gw, (y + .5 - gy) / gh
            color = active(x, y)
            if .06 < u < .26 and .3 < v < .7 and distance(color, expected) < .7 * distance(bg, expected):
                stem.add(y)
            if .36 < u < .56 and .42 < v < .58:
                require(distance(color, bg) <= 10, f"{key} 播放键中心未留空")
            if .27 < u < .90 and abs(min(v, 1 - v) - .54 * u + .03) <= .09 and distance(color, expected) <= 2:
                strokes.append((x, y, color))
    require(len(stem) >= gh * .2 and distance(bg, expected) > 15, f"{key} 无可辨认的左竖笔")
    pairs = []
    for direction in (-1, 1):
        edge = [(x, y, c) for x, y, c in strokes if (y + .5 - gy - gh / 2) * direction > 0]
        require(len(edge) >= 2 and edge[-1][0] - edge[0][0] >= .18 * gw, f"{key} 播放键斜边实心笔画不足")
        for x, y, color in edge:
            outside_y = y + direction * round(gh * .15)
            adjacent = active(x, outside_y)
            require(distance(adjacent, bg) <= 10, f"{key} 笔画旁底色异常")
            pairs.append((ratio(color, adjacent), x, y, outside_y, color, adjacent))
    ink = tuple(map(round, png.local_color([c for _, _, c in strokes])))
    primary = ratio(ink, bg)
    lowest, x, y, outside_y, color, adjacent = min(pairs)
    return dict(key=key, scale=layout["scale"], centerPx=layout["center"], ink="#" + bytes(ink).hex().upper(),
                ringMedian="#" + bytes(bg).hex().upper(), ringPixels=len(ring), strokes=len(strokes), ratio=primary,
                adjacentMin=lowest, adjacentMedian=median(pair[0] for pair in pairs),
                weakest=dict(x=x, y=y, ink=color, adjacentY=outside_y, adjacent=adjacent),
                passed=min(primary, lowest) >= THRESHOLD)


BUTTONS = {"WatchedButton": "EC61", "FavoriteButton": "EB52"}


def action_records(raw, cases=CASES):
    expected = {f"{key}/{button}" for key in cases for button in BUTTONS}
    states = []
    for file, suffix in (("poster-extremes.txt", "/icon"), ("poster-selected.txt", "")):
        records = {}
        for line in read(raw / file).splitlines():
            name, *items = line.split()
            key = name.removesuffix(suffix)
            if suffix and (name != key + suffix or key not in expected):
                continue
            fields = dict(item.split("=", 1) for item in items)
            require(key in expected and key not in records and len(fields) == len(items), f"{file} 重复或未知样本")
            if not suffix:
                require(fields["glyph"] == BUTTONS[key.split("/")[1]] and fields["writes"] == "2" and fields["plays"] == "0",
                        f"{key} 选中字形、匿名回执或播放数异常")
            require(re.fullmatch(r"#FF[0-9A-F]{6}", fields["ink"], re.I), f"{key} 字色不透明度不符")
            records[key] = tuple(map(float, fields["rect"].split(","))), tuple(bytes.fromhex(fields["ink"][3:]))
            if not suffix and ("surface" in fields or "area" in fields):
                require(fields.get("surface") == ("1" if key.startswith("hc-") else "0") and "area" in fields,
                        f"{key} 选中底色未按主题启用或缺少边界")
                records[key] += (tuple(map(float, fields["area"].split(","))),)
        require(records.keys() == expected, f"{file} 未覆盖全部已看和收藏按钮")
        require(len({len(item) for item in records.values()}) == 1, f"{file} 新旧底色回执混用")
        states.append(records)
    return states


def sample_action(key, button, layout, states, active, selected):
    case = f"{key}/{button}"
    (before, outline), (rect, ink, *area) = (state[case] for state in states)
    ax, ay, aw, ah = layout["actions"]
    left, top, width, height = rect
    require(len(before) == 4 and all(abs(a - b) <= .1 for a, b in zip(before, rect))
            and 19 <= width <= 21 and 19 <= height <= 21 and ax < left < ax + aw - width and ay < top < ay + ah - height,
            f"{case} 选中前后图标位置、尺寸或所属卡片不符")
    scale = layout["scale"]
    x, y, w, h = (v * scale for v in rect)
    # 未选中和普通主题保持原暗罩。新回执另外核实选中底板的实际边界。旧实拍仍按原暗罩复核。
    if area:
        target = (left - 2, top - 2, width + 4, height + 4)
        require(len(area[0]) == 4 and all(abs(a - b) < 1 for a, b in zip(area[0], target)), f"{case} 选中底板尺寸或位置不符")
    local = bool(area) and key.startswith("hc-")
    frame = [(i, j) for i in range(round(x - .2 * w), round(x + 1.2 * w))
             for j in range(round(y - .2 * h), round(y + 1.2 * h))
             if max(abs((i + .5 - x) / w - .5), abs((j + .5 - y) / h - .5)) > .55]
    cx, cy = layout["center"]
    ref = active(int(cx + 1.5 * layout["radius"]), int(cy))
    require(all(distance(active(i, j), ref) <= 3 for i, j in frame), f"{case} 未选中时底板已变")
    expected_bg = ref
    if local:
        # 24 DIP 局部底色只比图标每边宽 2 DIP。对照同帧中央播放键的系统窗口实色，避开 6 DIP 圆角。
        expected_bg = active(int(cx), int(cy))
        inner, outer = [], []
        for i in range(round(x - 5 * scale), round(x + w + 5 * scale)):
            for j in range(round(y - 5 * scale), round(y + h + 5 * scale)):
                near, far = sorted((abs(i + .5 - x - w / 2) / scale, abs(j + .5 - y - h / 2) / scale))
                if near < 4 and 10.25 <= far <= 11.75:
                    inner.append((i, j))
                if 13.25 <= far <= 14.75:
                    outer.append((i, j))
        require(len(inner) >= 24 and len(outer) >= 64 and all(distance(selected(i, j), ref) <= 3 for i, j in outer),
                f"{case} 局部底板超出图标或遮住焦点边缘")
        frame = inner
    surface = [selected(i, j) for i, j in frame]
    require(all(distance(c, expected_bg) <= 3 for c in surface), f"{case} 按钮外沿遮挡或底板未按主题取色")
    bg = tuple(map(round, png.local_color(surface)))
    # 空心勾和心形的细线可能全被抗锯齿混色。它们只作未选中对照，选中实色取自屏幕。
    core, center = [], []
    thin = 0
    for i in range(round(x), round(x + w)):
        for j in range(round(y), round(y + h)):
            color = selected(i, j)
            thin += distance(active(i, j), outline) <= .55 * distance(outline, ref)
            solid = distance(color, ink) <= 2
            if solid:
                core.append(color)
            if .32 < (i + .5 - x) / w < .58 and .42 < (j + .5 - y) / h < .62:
                center.append(solid)
    require(.035 < thin / (w * h) < .35 and .35 < len(core) / (w * h) < .80,
            f"{case} 缺少由线框到实心图标的变化")
    # 已看圆形中有挖空的对勾，收藏心形中间连续填满。不能用另一个键或单个亮点代替。
    fill = sum(center) / len(center)
    require(fill < .75 if button == "WatchedButton" else fill > .85, f"{case} 选中图案不符")
    actual = tuple(map(round, png.local_color(core)))
    contrast = ratio(actual, bg)
    return dict(key=case, scale=scale, rectDip=rect, ink="#" + bytes(actual).hex().upper(),
                surface="#" + bytes(bg).hex().upper(), surfacePixels=len(frame), solidPixels=len(core),
                outlinePixels=thin, ratio=contrast, passed=contrast >= THRESHOLD, localSurface=local)


def sample_focus(layout, rect, host, focused):
    """按钮 32 DIP。逐边检测聚焦前后可辨的连续变化，另验中央选中图案未被盖住。"""
    scale = layout["scale"]
    x, y, w, h = rect
    cx, cy = (x + w / 2) * scale, (y + h / 2) * scale
    r = round(9 * scale)
    center = sum(host(i, j) != focused(i, j) for i in range(round(cx - 11 * scale), round(cx + 11 * scale))
                 for j in range(round(cy - 11 * scale), round(cy + 11 * scale)))
    sides = {}
    for name, dx, dy in (("left", -1, 0), ("right", 1, 0), ("top", 0, -1), ("bottom", 0, 1)):
        visible = 0
        for offset in range(-r, r):
            for depth in range(round(13 * scale), round(20 * scale)):
                i = math.floor(cx + dx * (depth + .5) + abs(dy) * (offset + .5))
                j = math.floor(cy + dy * (depth + .5) + abs(dx) * (offset + .5))
                if ratio(host(i, j), focused(i, j)) >= THRESHOLD:
                    visible += 1
                    break
        sides[name] = visible
    return dict(visiblePerSide=sides, samplesPerSide=2 * r, changedCenter=center,
                passed=not center and min(sides.values()) >= .9 * 2 * r)


def read(path):
    return path.read_text(encoding="utf-8-sig")


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest().upper()


def analyze(archive, raw, selected=False):
    summary = json.loads(read(archive / "summary.json"))
    run = summary["originalRun"]
    require(summary["kind"] == "probe-gate" and summary["sections"] == ["poster-contrast"]
            and summary["strict"] is True and summary["verdict"] == run["verdict"] == "pass"
            and summary["failed"] == summary["hostExitCode"] == run["exitCode"] == 0
            and summary["screenFailure"] is summary["hostFailure"] is False, "原始海报分区未严格通过")
    require(summary["screen"] == run["screen"] and summary["screenActual"] == run["screenActual"]
            and re.fullmatch(r"主窗口开在第 [1-9]\d* 块屏幕（共 [1-9]\d* 块，主屏）(?:，.*)?", run["screenActual"])
            and "IsPrimary" in run["screen"] and run["sharedCount"] == 1
            and read(archive / "screen.txt").splitlines() == ["请求：" + run["screen"], "实际：" + run["screenActual"]],
            "缺少独立主屏回执")
    require(type(run["processId"]) is int and run["processId"] > 0
            and all(re.fullmatch(r"[0-9A-Fa-f]{64}", run[k]) for k in ("assemblySha256", "executableSha256")),
            "原始回执缺少进程或构建标识")
    for name, key in (("shell-probe.json", "reportSha256"), ("shell-probe-scope.txt", "scopeSha256")):
        require(digest(archive / name) == digest(raw / name) == str(summary[key]).upper(), f"{name} 与原始回执不符")
    checks = json.loads(read(raw / "shell-probe.json"))
    require(read(raw / "shell-probe-scope.txt").splitlines()[0] == "执行区域：poster-contrast"
            and summary["total"] == summary["passed"] == len(checks) > 0 and all(row["Passed"] is True for row in checks),
            "分区或通过数不符")
    manifest = read(archive / "screens.txt").splitlines()
    require(manifest[2] == run["directory"] == summary["sourceDirectory"], "原图目录与回执不符")
    bounds = raw / "poster-extremes-bounds.txt"
    # InPosterThemesAsync 在原生高对比度下只生成 hc-system。两条路径都要完整，不接受混合归档。
    layouts = parse_bounds(read(bounds))
    native = layouts.keys() == SYSTEM_CASES
    foreign = ("poster-dark-", "poster-light-", "poster-hc-resources-") if native else ("poster-hc-system-",)
    require(not any(Path(line).name.startswith(foreign) for line in manifest[3:]), "实屏清单混用了两个主题分支")
    states = action_records(raw, layouts) if selected else None
    rows = []
    for key, layout in sorted(layouts.items()):
        idle, active = (raw / f"poster-{key}-{state}.png" for state in ("idle", "active"))
        chosen = raw / f"poster-{key}-selected.png"
        focus = {button: raw / f"poster-{key}-focus-{button}.png" for button in BUTTONS
                 if selected and key.startswith("hc-") and len(states[1][f"{key}/{button}"]) == 3}
        for path in ((idle, active, chosen, *focus.values()) if selected else (idle, active)):
            entry = str(Path(run["directory"]) / "logs" / path.name) + f"  {path.stat().st_size} 字节"
            require(manifest.count(entry) == 1, f"{path.name} 与原图清单不符")
        with png.read_png(idle, layout["client"]) as before, png.read_png(active, layout["client"]) as after:
            row = sample(key, layout, before, after)
            if selected:
                with png.read_png(chosen, layout["client"]) as on:
                    for button in BUTTONS:
                        action = sample_action(key, button, layout, states, after, on)
                        if button in focus:
                            with png.read_png(focus[button], layout["client"]) as frame:
                                target = sample_focus(layout, action["rectDip"], on, frame)
                                sibling = next(name for name in BUTTONS if name != button)
                                other = sample_focus(layout, states[1][f"{key}/{sibling}"][0], on, frame)
                            target["passed"] &= not other["passed"] and not other["changedCenter"]
                            action.update(keyboardFocus=target, focusSha256=digest(focus[button]))
                            action["passed"] &= target["passed"]
                        rows.append(dict(action, activeSha256=digest(active), selectedSha256=digest(chosen)))
            else:
                rows.append(dict(row, idleSha256=digest(idle), activeSha256=digest(active)))
    failed = [row["key"] for row in rows if not row["passed"]]
    scope = "已看和收藏选中图标。hc-resources 仅模拟高对比度资源。" if selected else __doc__
    if native:
        scope = ("已看和收藏选中图标。" if selected else "中央播放键。") + "仅 hc-system 归档，不含深浅主题。"
    return dict(scope=scope, screen=run["screenActual"], processId=run["processId"],
                executableSha256=run["executableSha256"], assemblySha256=run["assemblySha256"],
                buildSha256=run.get("buildSha256"), boundsSha256=digest(bounds), threshold=THRESHOLD, total=len(rows),
                passed=len(rows) - len(failed), failed=failed, rows=rows)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive", type=Path, help="含主屏 summary.json 的单分区严格归档")
    parser.add_argument("--raw", type=Path, help="同次原始日志及 PNG 目录，默认使用归档下的 raw/")
    parser.add_argument("--selected", action="store_true", help="独立核验已看、收藏选中态，默认核验中央播放键")
    args = parser.parse_args()
    try:
        result = analyze(args.archive, args.raw or args.archive / "raw", args.selected)
    except (OSError, KeyError, TypeError, IndexError, ValueError, OverflowError) as error:
        print(json.dumps({"invalid": str(error)}, ensure_ascii=False))
        return 2
    print(json.dumps(result, ensure_ascii=False, indent=2, allow_nan=False))
    return 1 if result["failed"] else 0


if __name__ == "__main__":
    raise SystemExit(main())
