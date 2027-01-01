"""核对主屏 performance-journey 归档，按独立进程、访问次数和操作给出耗时与占用。"""
import argparse
import hashlib
import json
import math
import os
from pathlib import Path
import re
from statistics import median
import sys


SECTION = "performance-journey"
CASE = "性能：匿名主页、双库、详情和搜索可交互实帧"
STEPS = ("small", "small-detail", "small-return", "large", "large-detail", "large-return",
         "search-open", "search-type", "search-submit", "home-return")
ORDER = [(0, "home-start")] + [(visit, name) for visit in (1, 2) for name in STEPS]
COUNTS = ("allocated", "uiAllocated", "uiMethods", "gen0", "gen2", "workingSet", "privateBytes", "managed", "reads", "images")
COUNTERS = ("cpuMs", "uiMs", "uiJitMs", "checksMs", "pauseMs") + COUNTS
FIRST_IMAGES = {"home-start": 10, "small": 12, "large": 21, "small-detail": 2, "large-detail": 2,
                "search-type": 8, "search-submit": 8}
SIGNALS = ("rendered", "next-rendering")


class InvalidReceipt(ValueError):
    """仅允许显式的错误描述出现在命令输出中。"""


def require(condition, reason):
    if not condition:
        raise InvalidReceipt(reason)


def valid_number(x):
    return valid_count(x) or type(x) is float and math.isfinite(x) and x >= 0


def valid_count(x):
    return type(x) is int and 0 <= x <= 2**63 - 1


def percentile95(values):
    return sorted(values)[math.ceil(len(values) * .95) - 1]


def digest(data):
    return hashlib.sha256(data).hexdigest().upper()


def read_archive(folder):
    require(not any((root / marker).exists() for root in (folder, folder.parent)
                    for marker in ("diagnostic-only", "xaml.etl", "xaml-trace.json", "gpu-trace.json", "gpu-counters.json")),
            "ETW 或 GPU 诊断轮不能混入性能计时")
    meta = json.loads((folder / "summary.json").read_bytes())
    run = meta["originalRun"]
    require(meta["schemaVersion"] == 2 and meta["kind"] == "probe-gate" and meta["sections"] == [SECTION]
            and meta["strict"] is True and meta["total"] == meta["passed"] == 1 and meta["failed"] == 0
            and not meta["knownRed"] and not meta["newRed"] and meta["hostFailure"] is False
            and meta["screenFailure"] is False and run["verdict"] == meta["verdict"] == "pass"
            and run["exitCode"] == meta["hostExitCode"] == 0, "分区、退出码或门禁不符")
    screen = (folder / "screen.txt").read_text(encoding="utf-8-sig").splitlines()
    require(run["screen"] == meta["screen"] and "--screen=-2" in run["screen"]
            and run["screenActual"] == meta["screenActual"] and re.fullmatch(
                r"主窗口开在第 [1-9]\d* 块屏幕（共 [1-9]\d* 块，主屏）(?:，.*)?", run["screenActual"])
            and screen == ["请求：" + run["screen"], "实际：" + run["screenActual"]], "缺少一致的主屏证据")
    source = Path(run["directory"])
    pid = run["processId"]
    require(type(pid) is int and pid > 0 and re.fullmatch(r"shell-probe-\d{8}-\d{9}-" + str(pid), source.name)
            and run["directory"] == meta["sourceDirectory"] and Path(run["executable"]).name == "Momoka.exe"
            and all(re.fullmatch("[0-9A-F]{64}", run[k]) for k in ("executableSha256", "assemblySha256")),
            "原始进程或程序集身份缺失")
    build = (run["executableSha256"], run["assemblySha256"])
    # 新门禁还标识同目录的 Core 等程序集。旧回执没有排队字段，不能与新回执混成同一组。
    if run.keys() & {"sharedCount", "buildSha256", "queueWaitMs", "executionMs", "busyRetries", "firstBusyPid"}:
        require(valid_count(run.get("sharedCount")) and run["sharedCount"] == 1
                and re.fullmatch("[0-9A-F]{64}", run.get("buildSha256", "")), "缺少完整构建标识或计时进程被共享")
        build += (run["buildSha256"],)
    raw = folder / "raw"
    if not raw.is_dir():
        # 旧门禁仅归档两份回执。只从当前用户本机的同一轮匿名目录读，绝不按外部清单中的任意地址打开文件。
        root = Path(os.environ["LOCALAPPDATA"]) / "Momoka" / "logs"
        require(source.parent == root and (root / source.name / "logs").resolve().parent.parent == root.resolve(),
                "原始目录不属于当前用户的匿名探针")
        raw = root / source.name / "logs"
    for name, key in (("shell-probe.json", "reportSha256"), ("shell-probe-scope.txt", "scopeSha256")):
        data = (folder / name).read_bytes()
        require(digest(data) == meta[key] and data == (raw / name).read_bytes(), "原始和归档用例或分区不一致")
    checks = json.loads((folder / "shell-probe.json").read_bytes())
    scope = (folder / "shell-probe-scope.txt").read_text(encoding="utf-8-sig").splitlines()
    require(scope[0] == "执行区域：" + SECTION and len(checks) == 1 and checks[0]["Name"] == CASE
            and checks[0]["Passed"] is True, "缺少指定旅程的成功回执")
    payload = (raw / "performance-journey.json").read_bytes()
    data = json.loads(payload)
    require(valid_count(data["processId"]) and data["processId"] == pid, "计时文件与进程不符")
    return dict(id=source.name, sha=digest(payload), build=build,
                screen=run["screenActual"], data=data)


def content(name):
    if name.startswith("home-"):
        return "HomePage", None, None, ["small", "large"] + [f"slide-{i}" for i in range(5)]
    if name.endswith("-detail"):
        return "DetailPage", None, None, []
    cards, count, prefix, visible = {
        "small": (12, 12, "small", 10), "large": (30, 10000, "large", 10),
        "search-open": (0, 0, "", 0), "search-type": (8, 8, "query", 8), "search-submit": (8, 8, "coast", 8)
    }[name.removesuffix("-return")]
    return "LibraryPage", cards, count, [f"{prefix}-{i}" for i in range(visible)]


def motion_policy(data):
    if "motionPolicy" not in data:
        require("motionImplementation" not in data and not any("actualConnectedPath" in step for step in data["steps"]),
                "缺少动效设置")
        return None
    policy = data["motionPolicy"]
    require(isinstance(policy, dict) and set(policy) == {"levelSource", "gpuSource", "animationLevel", "gpuPreference",
            "systemAnimationsEnabled", "effectiveLevel", "expectedConnectedPath"}
            and all(policy[k] in ("fixture", "probe") for k in ("levelSource", "gpuSource"))
            and policy["animationLevel"] in ("Off", "Reduced", "Full")
            and all(type(policy[k]) is bool for k in ("gpuPreference", "systemAnimationsEnabled"))
            and policy["effectiveLevel"] == (policy["animationLevel"] if policy["systemAnimationsEnabled"] else "Off")
            and policy["expectedConnectedPath"] == ("ConnectedAnimation" if policy["effectiveLevel"] == "Full" else "None"),
            "动效来源、档位、GPU 偏好或系统许可不符")
    implementation = data.get("motionImplementation")
    require(implementation in ("three-level", "legacy-boolean") and valid_number(data.get("refreshHz"))
            and data["refreshHz"] > 1
            and (implementation != "legacy-boolean" or policy["animationLevel"] != "Reduced" and not policy["gpuPreference"]),
            "缺少动效实现或刷新率，或旧版指定了不支持的动效路径")
    return policy


def check_step(step, empty_cache, policy=None):
    name = step["name"]
    page, cards, count, posters = content(name)
    require((step["page"], step["cards"], step["count"]) == (page, cards, count)
            and all(step[k] is None or valid_count(step[k]) for k in ("cards", "count"))
            and all(step[k] is True for k in ("ready", "interactive", "painted")) and step["released"] is False
            and step["busy"] is (False if page == "LibraryPage" else None), "页面或内容状态不完整")
    require(sorted(p["id"] for p in step["posters"]) == sorted(posters)
            and all(p["painted"] is True for p in step["posters"]), "海报未绘制、重复或身份不符")
    frames = step["frames"]
    require(step["FirstSignal"] in SIGNALS and step["FullSignal"] in SIGNALS
            and valid_count(step["commits"]) and step["commits"] > 0 and frames and all(map(valid_number, frames))
            and all(valid_number(step[k]) for k in ("first", "full", "elapsed", "candidate"))
            and 0 < step["first"] <= step["full"] <= step["elapsed"] and math.isfinite(step["elapsed"])
            and 0 < step["candidate"] <= step["full"] and step["candidate"] in frames
            and 0 < frames[0] <= step["first"] and frames[-1] <= step["elapsed"]
            and (step["FirstSignal"] != "next-rendering" or step["first"] in frames[1:])
            and (step["FullSignal"] != "next-rendering" or step["full"] in frames and step["candidate"] < step["full"])
            and all(a < b for a, b in zip(frames, frames[1:])), "帧次序或完成信号不符")
    require(all(valid_number(step[k]) for k in COUNTERS) and all(valid_count(step[k]) for k in COUNTS)
            and step["workingSet"] > 0 and step["privateBytes"] > 0
            and step["reads"] >= step["images"] and step["gen0"] >= step["gen2"], "无效资源计数")
    images = FIRST_IMAGES.get(name, 0) if empty_cache and step["visit"] < 2 else 0
    metadata = 8 if page == "HomePage" else 2 if page == "DetailPage" else int(name != "search-open")
    require(step["images"] == images and step["reads"] == metadata + images, "请求在步骤间转移或图片工作量不符")
    result = {k: step[k] for k in COUNTERS + ("first", "full", "elapsed")}
    result["afterFirst"] = step["full"] - step["first"]
    result["firstRendered"] = int(step["FirstSignal"] == "rendered")
    result["fullRendered"] = int(step["FullSignal"] == "rendered")
    if name == "home-start":
        age = step["ageAtStartMs"]
        require(valid_number(age) and age > 0 and valid_number(step["launchFirst"]) and valid_number(step["launchFull"])
                and abs(age + step["first"] - step["launchFirst"]) < .001
                and abs(age + step["full"] - step["launchFull"]) < .001, "进程准备时间缺失或重复计算")
        result.update(prepare=age, launchFirst=step["launchFirst"], launchFull=step["launchFull"])
    else:
        require(all(step[k] is None for k in ("ageAtStartMs", "launchFirst", "launchFull")), "进程准备时间重复出现")
    if name == "search-open":
        result["focused"] = int(step["focused"] is True and valid_number(step["focusMs"])
                                and 0 < step["focusMs"] <= step["full"])
        if "searchFixed" in step:
            require(policy and step["searchFixed"] is True and step["actualConnectedPath"] is None
                    and step["motion"] == [] and "searchMotion" not in step and "searchCompleted" not in step,
                    "标题搜索框未保持原位或混入关联动画回执")
        else:
            # 旧归档仍按当时的移动动画验收，不能和固定标题栏的结果比较耗时。
            result["animated"] = int(step["searchMotion"] == "started" and step["searchCompleted"] is True)
            absent = step["searchMotion"] == "idle" and step["searchCompleted"] is False
    if page == "DetailPage" or name in ("small-return", "large-return"):
        direction = "forward" if page == "DetailPage" else "return"
        terminal = [m for m in step["motion"] if m["Terminal"] is True]
        result["animated"] = int(len(terminal) == 1 and terminal[0] is step["motion"][-1]
                                 and terminal[0]["Completed"] is True and terminal[0]["Started"] is True
                                 and len(step["motion"]) <= 2
                                 and all(m["Started"] is True and m["Completed"] is False and m["Terminal"] is False
                                         for m in step["motion"][:-1])
                                 and all(m["TimedOut"] is False and m["Direction"] == direction for m in step["motion"]))
        absent = step["motion"] == []
    if policy and "animated" in result:
        actual = "ConnectedAnimation" if result["animated"] else "None" if absent else "Incomplete"
        require(step.get("actualConnectedPath") == actual, "关联路径与原生回执不符")
        result["pathMatched"] = int(actual == policy["expectedConnectedPath"])
    return result


def measure(data):
    require(data["complete"] is True and data["capture"] is False and data["phase"] == "home-return"
            and all(valid_count(data[k]) for k in ("processId", "reads", "images", "searches", "writes", "plays",
                                                    "peakWorkingSet", "width", "height"))
            and data["processId"] > 0 and re.fullmatch(r"[0-9]+[.][0-9]+[.][0-9]+", data["runtime"])
            and data.get("profile", "normal") in ("normal", "record")
            and data["totals"] == {"small": 12, "large": 10000} and all(map(valid_count, data["totals"].values()))
            and data["searches"] == 4
            and data["plays"] == data["writes"] == 0 and (data["width"], data["height"]) == (1280, 800)
            and valid_number(data["dpi"]) and data["dpi"] > 0, "工作量、尺寸、截图或只读条件不符")
    steps = data["steps"]
    require(all(valid_count(s["visit"]) for s in steps) and [(s["visit"], s["name"]) for s in steps] == ORDER,
            "缺少步骤或访问顺序不符")
    start = data["startup"]
    require([r["stage"] for r in start] == ["begin", "icon", "shell", "attach", "mount", "start-returned"]
            and all(valid_number(r[k]) for r in start for k in ("ms", "uiJitMs", "uiMethods", "uiBytes"))
            and all(a[k] <= b[k] for a, b in zip(start, start[1:]) for k in ("ms", "uiJitMs", "uiMethods", "uiBytes"))
            and all(valid_count(r[k]) for k in ("uiMethods", "uiBytes") for r in start)
            and valid_number(data["iconMs"]) and start[-1]["ms"] <= steps[0]["elapsed"]
            and 0 < data["iconMs"] <= data["elapsedMs"] and 0 < start[1]["ms"] <= steps[0]["first"], "启动阶段缺失或倒序")
    require(data["reads"] == sum(s["reads"] for s in steps) + 2 and data["images"] == sum(s["images"] for s in steps)
            and data["reads"] - data["images"] == 46, "请求数与步骤不符")
    seed = data.get("seed", "none")
    require(seed in ("none", "restore") and data["images"] == (0 if seed == "restore" else 63), "缓存状态或图片数不符")
    require(("initialUsage" in data) == ("finalUsage" in data) == ("seed" in data)
            and ("seed" in data or data.get("profile", "normal") == "normal"), "缺少缓存或训练条件")
    if "seed" in data:
        before, after = data["initialUsage"], data["finalUsage"]
        require(all(valid_count(usage[k]) for usage in (before, after) for k in ("Files", "Bytes"))
                and after["Files"] == 63 and after["Bytes"] > 0 and before == (
            after if seed == "restore" else {"Files": 0, "Bytes": 0}), "缓存文件或字节数不符")
    policy = motion_policy(data)
    require(len({"searchFixed" in step for step in steps if step["name"] == "search-open"}) == 1,
            "两次打开搜索使用了不同的输入框布局")
    rows = {f"{visit}/{name}": check_step(step, seed == "none", policy) for (visit, name), step in zip(ORDER, steps)}
    elapsed = data["elapsedMs"]
    require(valid_number(elapsed) and elapsed >= sum(r["elapsed"] for r in rows.values())
            and data["peakWorkingSet"] >= max(r["workingSet"] for r in rows.values()), "旅程耗时或峰值不符")
    total = {k: sum(r[k] for r in rows.values()) for k in COUNTERS if k not in ("managed", "privateBytes", "workingSet")}
    total.update(full=elapsed, sumFull=sum(r["full"] for r in rows.values()), peakWorkingSet=data["peakWorkingSet"],
                 launchElapsed=elapsed + steps[0]["ageAtStartMs"], iconMs=data["iconMs"], reads=data["reads"])
    # 旧回执的整段时钟比首步计时先启动。新回执在同一终点直接读取进程年龄，不能再相加。
    require(("ageTotal" in data) == ("entire" in data), "进程终点与资源记录不全")
    if "ageTotal" in data:
        age, process = data["ageTotal"], data["entire"]
        require(valid_number(age) and age >= steps[0]["ageAtStartMs"] + sum(r["elapsed"] for r in rows.values())
                and age <= total["launchElapsed"] + 1, "进程终点不在旅程计时范围内")
        require(all(valid_number(process[k]) for k in ("cpu", "pause", "jit", "uiJit"))
                and all(valid_count(process[k]) for k in ("allocated", "gen0", "gen2", "ws", "priv", "peak"))
                and process["peak"] == data["peakWorkingSet"] >= process["ws"] > 0 and process["priv"] > 0
                and process["gen0"] >= process["gen2"] >= total["gen2"] and process["gen0"] >= total["gen0"]
                and process["allocated"] >= total["allocated"] and process["cpu"] + .001 >= total["cpuMs"]
                and process["pause"] + .001 >= total["pauseMs"] and process["jit"] >= process["uiJit"], "进程资源计数不符")
        total.update(launchElapsed=age, processCpuMs=process["cpu"], processAllocated=process["allocated"],
                     processPauseMs=process["pause"], processJitMs=process["jit"], processUiJitMs=process["uiJit"],
                     processGen0=process["gen0"], processGen2=process["gen2"], processWorkingSet=process["ws"],
                     processPrivateBytes=process["priv"])
    # 每步起点相对同一台单调钟。包含步骤之间的停顿，单列末帧后到拆除页面的工作。
    if any(k in data for k in ("origin", "frequency")) or any("offsetMs" in s for s in steps):
        require("ageTotal" in data and valid_count(data.get("origin"))
                and valid_count(data.get("frequency")) and data["frequency"] > 0
                and all(valid_number(s.get("offsetMs")) for s in steps)
                and all(a["offsetMs"] + a["elapsed"] <= b["offsetMs"] + .001 for a, b in zip(steps, steps[1:]))
                and steps[-1]["offsetMs"] + steps[-1]["elapsed"] <= elapsed + .001
                and abs(steps[0]["ageAtStartMs"] + elapsed - steps[0]["offsetMs"] - data["ageTotal"]) <= 1,
                "步骤计时重叠、缺失或进程时钟不符")
        last = steps[-1]["offsetMs"] + steps[-1]["full"]
        span = last - steps[0]["offsetMs"]
        total.update(full=span, launchFull=steps[0]["ageAtStartMs"] + span, afterLastFrame=elapsed - last,
                     elapsed=elapsed)
    rows["journey"] = total
    return rows


def summarize(runs):
    def group_key(run):
        data = run["data"]
        return (run["screen"], data["runtime"], data["dpi"], data.get("seed", "none"), data.get("finalUsage", {}).get("Bytes"),
                "measured" if "ageTotal" in data else "estimated",
                "lastFrame" if "offsetMs" in data["steps"][0] else "cleanup", data.get("refreshHz"),
                tuple(sorted(data.get("motionPolicy", {}).items())),
                any("searchFixed" in step for step in data["steps"] if step["name"] == "search-open"))
    samples = [measure(run["data"]) for run in runs]
    conditions = {group_key(r) for r in runs}
    builds = {r["build"] for r in runs}
    modes = {r["data"].get("profile", "normal") for r in runs}
    implementations = {r["data"].get("motionImplementation") for r in runs}
    require(len(conditions) == len(builds) == len(modes) == len(implementations) == 1,
            "组内混入不同程序、环境、动效设置、缓存或训练模式")
    rows = {}
    for name in samples[0]:
        results = [sample[name] for sample in samples]
        row = {}
        for key in results[0]:
            values = [r[key] for r in results]
            if key in ("animated", "pathMatched", "focused", "firstRendered", "fullRendered"):
                row[key] = sum(values)
            else:
                row[key] = {"p50": median(values), "p95": percentile95(values)}
        rows[name] = row
    condition = conditions.pop()
    _, runtime, dpi, cache, cache_bytes, timing, endpoint, refresh_hz, policy, fixed_search = condition
    return dict(n=len(runs), executable=runs[0]["build"][0], assembly=runs[0]["build"][1],
                runtime=runtime, dpi=dpi, cache=cache, cacheBytes=cache_bytes, profile=modes.pop(),
                refreshHz=refresh_hz, motionPolicy=dict(policy) or None, motionImplementation=implementations.pop(),
                searchFixed=fixed_search,
                timingSha256=[r["sha"] for r in runs], processTiming=timing, endpoint=endpoint, rows=rows), condition


def compare(before, after):
    runs = before + after
    require(len({r["id"] for r in runs}) == len({r["sha"] for r in runs}) == len(runs), "重复归档或同一次运行")
    left, conditions = summarize(before)
    right, other = summarize(after)
    require(conditions == other, "两组屏幕、刷新率、运行时、动效设置、搜索布局、缩放、图片缓存或计时口径不一致")
    speed = {}
    for name, a in left["rows"].items():
        b = right["rows"][name]
        path = "pathMatched" if left["motionPolicy"] else "animated"
        same = all(row.get(k, side["n"]) == side["n"] for side, row in ((left, a), (right, b)) for k in (path, "focused"))
        if name == "journey":
            same = all(x is not None for x in speed.values())
        speed[name] = a["full"]["p50"] / b["full"]["p50"] if same else None
    def ratio(row, metric):
        return left["rows"][row][metric]["p50"] / right["rows"][row][metric]["p50"]

    valid = speed["journey"] is not None
    return dict(before=left, after=right, fullSpeedup=speed, launchFullSpeedup=ratio("0/home-start", "launchFull"),
                launchToLastFrameSpeedup=ratio("journey", "launchFull") if valid and left["endpoint"] == "lastFrame" else None,
                processJourneySpeedup=ratio("journey", "launchElapsed") if valid else None)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for option in ("--before", "--after"):
        parser.add_argument(option, nargs="+", type=Path, required=True, metavar="ARCHIVE")
    args = parser.parse_args()
    try:
        result = compare(*[[read_archive(folder) for folder in group] for group in (args.before, args.after)])
        print(json.dumps(result, allow_nan=False, indent=2))
    except (OSError, KeyError, IndexError, TypeError, ValueError, ArithmeticError, AttributeError) as error:
        # 不回显路径、片名、外部数据或未知字段。
        reason = str(error) if isinstance(error, InvalidReceipt) else type(error).__name__
        print("拒绝比较。" + reason, file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
