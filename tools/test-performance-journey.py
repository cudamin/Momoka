"""离线生成最小匿名回执，覆盖旅程统计成功、失败和不等价对照。"""
from copy import deepcopy
from hashlib import sha256
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

import performance_journey as journey


SCREEN = "主窗口开在第 1 块屏幕（共 2 块，主屏），工作区 2560x1392 @ 0,0"
REQUEST = "主屏（--screen=-2，按 Windows 的 IsPrimary 认）"


def sample(pid):
    startup = [dict(stage=stage, ms=index / 2, uiJitMs=index, uiMethods=2 * index, uiBytes=index * 1000)
               for index, stage in enumerate(("begin", "icon", "shell", "attach", "mount", "start-returned"))]
    steps = []
    for visit, name in journey.ORDER:
        page, cards, count, ids = journey.content(name)
        images = {"home-start": 10, "small": 12, "large": 21, "small-detail": 2, "large-detail": 2,
                  "search-type": 8, "search-submit": 8}.get(name, 0) if visit < 2 else 0
        metadata = 8 if page == "HomePage" else 2 if page == "DetailPage" else int(name != "search-open")
        step = dict.fromkeys(journey.COUNTERS, 1)
        step.update(name=name, visit=visit, page=page, cards=cards, count=count, elapsed=11, first=4, full=10,
                    ageAtStartMs=None, launchFirst=None, launchFull=None, uiMethods=1,
                    FirstSignal="next-rendering", FullSignal="rendered", frames=[1, 4, 8], candidate=8, commits=2,
                    interactive=True, ready=True, painted=True, released=False, busy=False if page == "LibraryPage" else None,
                    posters=[dict(id=key, painted=True) for key in ids], reads=metadata + images, images=images)
        if visit == 0:
            step.update(ageAtStartMs=300, launchFirst=304, launchFull=310)
        if name == "search-open":
            step.update(focused=True, focusMs=6, searchMotion="started", searchCompleted=True)
        if page == "DetailPage" or name in ("small-return", "large-return"):
            step["motion"] = [dict(Direction="forward" if page == "DetailPage" else "return",
                                   Started=True, Terminal=True, Completed=True, TimedOut=False)]
        steps.append(step)
    return dict(complete=True, capture=False, phase="home-return", startup=startup, steps=steps, runtime="10.0.2",
                processId=pid, width=1280, height=800, dpi=1, plays=0, writes=0, reads=109, images=63, searches=4,
                iconMs=3, peakWorkingSet=2, elapsedMs=250, totals=dict(small=12, large=10000))


def archive(root, pid):
    path = root / str(pid)
    raw = path / "raw"
    raw.mkdir(parents=True)
    source = root / "Momoka" / "logs" / f"shell-probe-20261224-213144870-{pid}"
    run = dict(directory=str(source), processId=pid, executable="Momoka.exe", executableSha256="A" * 64,
               assemblySha256="B" * 64, exitCode=0, screen=REQUEST, screenActual=SCREEN, verdict="pass")
    meta = dict(kind="probe-gate", schemaVersion=2, originalRun=run, sections=[journey.SECTION], hostExitCode=0,
                sourceDirectory=str(source), screen=REQUEST, screenActual=SCREEN, verdict="pass", strict=True,
                total=1, passed=1, failed=0, knownRed=[], newRed=[], screenFailure=False, hostFailure=False)
    for name, key, data in (("shell-probe.json", "reportSha256", json.dumps([dict(Name=journey.CASE, Passed=True)])),
                            ("shell-probe-scope.txt", "scopeSha256", "执行区域：performance-journey\n")):
        body = data.encode()
        meta[key] = sha256(body).hexdigest().upper()
        for folder in (path, raw):
            (folder / name).write_bytes(body)
    (raw / "performance-journey.json").write_text(json.dumps(sample(pid)), encoding="utf-8")
    (path / "summary.json").write_text(json.dumps(meta), encoding="utf-8")
    (path / "screen.txt").write_text(f"请求：{REQUEST}\n实际：{SCREEN}\n", encoding="utf-8")
    return path


def with_policy(run, level="Full", gpu=False, allowed=True):
    data = run["data"]
    data.update(motionImplementation="three-level", refreshHz=170)
    effective = level if allowed else "Off"
    path = "ConnectedAnimation" if effective == "Full" else "None"
    data["motionPolicy"] = dict(levelSource="probe", gpuSource="probe", animationLevel=level,
                                gpuPreference=gpu, systemAnimationsEnabled=allowed, effectiveLevel=effective,
                                expectedConnectedPath=path)
    for step in data["steps"]:
        if step["name"] == "search-open" or "motion" in step:
            step["actualConnectedPath"] = path
            if effective != "Full":
                if step["name"] == "search-open":
                    step.update(searchMotion="idle", searchCompleted=False)
                else:
                    step["motion"] = []
    return run


class JourneyTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)
        self.a = archive(self.root, 100)
        self.b = archive(self.root, 200)

    def test_summary(self):
        a, b = map(journey.read_archive, (self.a, self.b))
        b["data"]["elapsedMs"] = 500
        b["data"]["steps"][5].update(FullSignal="next-rendering", frames=[1, 4, 8, 10])
        results = journey.compare([a], [b])
        self.assertEqual(results["fullSpeedup"]["journey"], .5)
        self.assertEqual(results["fullSpeedup"]["2/search-type"], 1)
        self.assertEqual(results["before"]["rows"]["journey"]["sumFull"]["p50"], 210)
        self.assertEqual(results["after"]["rows"]["1/large-detail"]["fullRendered"], 0)
        summary, _ = journey.summarize([a, b])
        self.assertEqual(summary["rows"]["journey"]["full"], {"p50": 375, "p95": 500})
        self.assertEqual(journey.percentile95(range(20, 0, -1)), 19)

    def test_interaction_failures_are_not_speedups(self):
        a, b = map(journey.read_archive, (self.a, self.b))
        for change in (dict(focused=False), dict(focusMs=0), dict(searchCompleted=False), dict(searchMotion="skipped")):
            old = deepcopy(a)
            old["data"]["steps"][7].update(change)
            speed = journey.compare([old], [b])["fullSpeedup"]
            self.assertIsNone(speed["1/search-open"])
            self.assertIsNone(speed["journey"])
            self.assertEqual(speed["2/search-open"], 1)
        b["data"]["steps"][3]["motion"][0]["TimedOut"] = True
        speed = journey.compare([a], [b])["fullSpeedup"]
        self.assertIsNone(speed["1/small-return"])
        self.assertIsNone(speed["journey"])

    def test_invalid_coverage(self):
        for change in (dict(complete=False), dict(phase="search-type"), dict(width=1040), dict(capture=True),
                       dict(searches=5), dict(plays=1), dict(writes=1), dict(images=62), dict(reads=108),
                       dict(elapsedMs=230), dict(peakWorkingSet=0), dict(totals=dict(small=12, large=9999)),
                       dict(seed="save"), dict(startup=[]), dict(steps=[])):
            data = sample(1)
            data.update(change)
            with self.subTest(change=change), self.assertRaises(journey.InvalidReceipt):
                journey.measure(data)

    def test_motion_policy_separates_six_modes_and_legacy_receipts(self):
        a, b = map(journey.read_archive, (self.a, self.b))
        for level in ("Full", "Reduced", "Off"):
            for gpu in (True, False):
                for allowed in (True, False):
                    x, y = [with_policy(deepcopy(run), level, gpu, allowed) for run in (a, b)]
                    result = journey.compare([x], [y])
                    self.assertEqual(result["fullSpeedup"]["journey"], 1)
                    self.assertEqual(result["before"]["motionPolicy"], x["data"]["motionPolicy"])
                    self.assertEqual(result["after"]["rows"]["1/search-open"]["animated"], int(level == "Full" and allowed))
                    self.assertEqual(result["before"]["rows"]["1/large-return"]["pathMatched"], 1)
                    with self.assertRaises(journey.InvalidReceipt):
                        journey.compare([a], [y])
        self.assertIsNone(journey.compare([a], [b])["before"]["motionPolicy"])

    def test_fixed_title_search_requires_geometry_and_focus_without_changing_poster_motion(self):
        a, b = map(journey.read_archive, (self.a, self.b))
        for level in ("Full", "Reduced", "Off"):
            x, y = [with_policy(deepcopy(run), level) for run in (a, b)]
            for run in (x, y):
                for step in run["data"]["steps"]:
                    if step["name"] == "search-open":
                        del step["searchMotion"], step["searchCompleted"]
                        step.update(searchFixed=True, actualConnectedPath=None, motion=[])
            result = journey.compare([x], [y])
            self.assertTrue(result["after"]["searchFixed"])
            self.assertEqual(result["fullSpeedup"]["journey"], 1)
            self.assertNotIn("animated", result["after"]["rows"]["1/search-open"])
            self.assertEqual(result["after"]["rows"]["1/large-detail"]["animated"], int(level == "Full"))
            legacy = with_policy(deepcopy(a), level)
            with self.assertRaises(journey.InvalidReceipt):
                journey.compare([legacy], [y])
            for change in (dict(searchFixed=False), dict(searchFixed=1), dict(searchCompleted=True),
                           dict(motion=[{}]), dict(actualConnectedPath="ConnectedAnimation")):
                bad = deepcopy(x["data"])
                bad["steps"][7].update(change)
                with self.subTest(change=change), self.assertRaises(journey.InvalidReceipt):
                    journey.measure(bad)
            mixed = deepcopy(x["data"])
            mixed["steps"][7] = legacy["data"]["steps"][7]
            with self.assertRaises(journey.InvalidReceipt):
                journey.measure(mixed)
            x["data"]["steps"][7]["focused"] = False
            self.assertIsNone(journey.compare([x], [y])["fullSpeedup"]["journey"])

    def test_motion_comparison_rejects_mixed_sources_and_forced_paths(self):
        a, b = map(journey.read_archive, (self.a, self.b))
        a["data"]["elapsedMs"] = 500
        with_policy(a)
        for change in (dict(level="Reduced"), dict(gpu=True), dict(allowed=False), dict(level="Off")):
            other = with_policy(deepcopy(b), **change)
            with self.subTest(change=change), self.assertRaises(journey.InvalidReceipt):
                journey.compare([a], [other])
            with self.assertRaises(journey.InvalidReceipt):
                journey.summarize([a, other])
        for change in (dict(levelSource="fixture"), dict(gpuSource="fixture"), dict(levelSource="other"),
                       dict(animationLevel="Unknown"), dict(gpuPreference=0), dict(systemAnimationsEnabled=1),
                       dict(effectiveLevel="Off"), dict(expectedConnectedPath="None")):
            other = with_policy(deepcopy(b))
            other["data"]["motionPolicy"].update(change)
            with self.subTest(change=change), self.assertRaises(journey.InvalidReceipt):
                journey.compare([a], [other])
        for key in tuple(a["data"]["motionPolicy"]):
            bad = deepcopy(a)
            del bad["data"]["motionPolicy"][key]
            with self.subTest(key=key), self.assertRaises(journey.InvalidReceipt):
                journey.measure(bad["data"])

    def test_actual_path_uses_native_completion_not_preference(self):
        a, b = map(journey.read_archive, (self.a, self.b))
        for level in ("Full", "Reduced", "Off"):
            x, y = [with_policy(deepcopy(run), level) for run in (a, b)]
            step = y["data"]["steps"][7]
            step["searchMotion"] = "skipped"
            step["searchCompleted"] = False
            with self.assertRaises(journey.InvalidReceipt):
                journey.measure(y["data"])
            step["actualConnectedPath"] = "Incomplete"
            speed = journey.compare([x], [y])["fullSpeedup"]
            self.assertIsNone(speed["journey"])
            self.assertIsNone(speed["1/search-open"])
            self.assertEqual(speed["2/search-open"], 1)
            target = y["data"]["steps"][2]
            target["motion"] = [] if level == "Full" else deepcopy(a["data"]["steps"][2]["motion"])
            with self.assertRaises(journey.InvalidReceipt):
                journey.measure(y["data"])
            target["actualConnectedPath"] = "None" if level == "Full" else "ConnectedAnimation"
            self.assertIsNone(journey.compare([x], [y])["fullSpeedup"]["1/small-detail"])

    def test_motion_policy_documentation(self):
        guide = (Path(__file__).resolve().parents[1] / "docs" / "开发与验证.md").read_text(encoding="utf-8")
        for term in ("MOMOKA_PROBE_MOTION", "MOMOKA_PROBE_GPU", "motionPolicy", "actualConnectedPath",
                     "expectedConnectedPath", "startQpc", "endQpc", "appearanceWatchRestored"):
            self.assertIn(term, guide)

    def test_diagnostic_archive_cannot_enter_timing_comparison(self):
        for directory, marker in ((self.a, "diagnostic-only"), (self.a.parent, "xaml.etl"),
                                  (self.a.parent, "gpu-trace.json")):
            flag = directory / marker
            flag.touch()
            try:
                with self.subTest(marker=marker), self.assertRaises(journey.InvalidReceipt):
                    journey.read_archive(self.a)
            finally:
                flag.unlink()
        self.assertEqual(journey.read_archive(self.a)["data"]["processId"], 100)

    def test_repeated_start_or_nonterminal_success_does_not_count(self):
        run = with_policy(journey.read_archive(self.a))
        data = run["data"]
        motion = data["steps"][2]["motion"]
        started = motion[0] | {"Completed": False, "Terminal": False}
        motion.insert(0, started)
        self.assertEqual(journey.measure(data)["1/small-detail"]["pathMatched"], 1)
        for entries in ([started, started], [started | {"Completed": True}], [started | {"Started": False}]):
            motion[:-1] = entries
            with self.subTest(length=len(entries)), self.assertRaises(journey.InvalidReceipt):
                journey.measure(data)

    def test_same_sampler_legacy_binary_allows_full_and_off_without_opt_in_path(self):
        a, b = map(journey.read_archive, (self.a, self.b))
        for level in ("Full", "Off"):
            x, y = [with_policy(deepcopy(run), level) for run in (a, b)]
            x["data"]["motionImplementation"] = "legacy-boolean"
            result = journey.compare([x], [y])
            self.assertEqual(result["before"]["motionImplementation"], "legacy-boolean")
            self.assertEqual(result["after"]["motionImplementation"], "three-level")
            self.assertEqual(result["fullSpeedup"]["journey"], 1)
            with self.assertRaises(journey.InvalidReceipt):
                journey.summarize([x, y])
        for level, gpu in (("Reduced", False), ("Full", True)):
            x = with_policy(deepcopy(a), level, gpu)
            x["data"]["motionImplementation"] = "legacy-boolean"
            with self.assertRaises(journey.InvalidReceipt):
                journey.measure(x["data"])
        for bad_value in (-1, 0, 1, True, None, "170", float("inf")):
            x = with_policy(deepcopy(a))
            x["data"]["refreshHz"] = bad_value
            with self.assertRaises(journey.InvalidReceipt):
                journey.measure(x["data"])
        with_policy(a)
        with_policy(b)
        b["data"]["refreshHz"] = 144
        with self.assertRaises(journey.InvalidReceipt):
            journey.compare([a], [b])

    def test_invalid_step(self):
        for change in (dict(visit=2), dict(name="large"), dict(first=0), dict(full=3), dict(ready=False),
                       dict(FirstSignal="pending"), dict(FullSignal=None), dict(elapsed=float("nan")), dict(commits=0),
                       dict(painted=False), dict(busy=True), dict(released=True), dict(frames=[8, 5]), dict(candidate=9),
                       dict(cpuMs=-1), dict(privateBytes=0), dict(pauseMs=float("inf")), dict(interactive=False),
                       dict(count=13), dict(cards=3), dict(posters=[dict(id="small-0", painted=True)] * 10)):
            data = sample(1)
            data["steps"][1].update(change)
            with self.subTest(change=change), self.assertRaises(journey.InvalidReceipt):
                journey.measure(data)
        data = sample(1)
        data["steps"][0]["launchFull"] += 300
        with self.assertRaises(journey.InvalidReceipt):
            journey.measure(data)

    def test_work_cannot_move_between_steps(self):
        for key in ("reads", "images"):
            data = sample(1)
            data["steps"][1][key] -= 1
            data["steps"][11][key] += 1
            if key == "images":
                data["steps"][1]["reads"] -= 1
                data["steps"][11]["reads"] += 1
            with self.subTest(key=key), self.assertRaises(journey.InvalidReceipt):
                journey.measure(data)

    def test_counter_types_and_frame_data(self):
        for key, value in (("reads", 13.0), ("allocated", True), ("full", True), ("candidate", True), ("gen0", .2),
                           ("commits", True), ("frames", [True, 4, 8]), ("uiMethods", -1), ("launchFirst", 4),
                           ("cards", 12.0), ("frames", [float("-inf"), 4, 8])):
            data = sample(1)
            data["steps"][1][key] = value
            with self.subTest(key=key), self.assertRaises(journey.InvalidReceipt):
                journey.measure(data)
        for key, value in (("writes", False), ("plays", 0.0), ("processId", True), ("runtime", ""),
                           ("profile", "other"), ("peakWorkingSet", float("inf"))):
            data = sample(1)
            data[key] = value
            with self.subTest(key=key), self.assertRaises(journey.InvalidReceipt):
                journey.measure(data)

    def test_launch_and_journey_boundaries(self):
        a, b = map(journey.read_archive, (self.a, self.b))
        b["data"]["steps"][0].update(ageAtStartMs=600, launchFirst=604, launchFull=610)
        results = journey.compare([a], [b])
        self.assertEqual(results["fullSpeedup"]["0/home-start"], 1)
        self.assertEqual(results["launchFullSpeedup"], 310 / 610)
        self.assertEqual(results["processJourneySpeedup"], 550 / 850)
        b["data"]["steps"][7]["focused"] = False
        self.assertIsNone(journey.compare([a], [b])["processJourneySpeedup"])
        for key in ("uiJitMs", "uiMethods", "uiBytes"):
            data = sample(1)
            data["startup"][2][key] = 0
            with self.subTest(key=key), self.assertRaises(journey.InvalidReceipt):
                journey.measure(data)

    def test_mixed_conditions(self):
        a, b = map(journey.read_archive, (self.a, self.b))
        for change in (dict(runtime="10.0.3"), dict(dpi=1.25)):
            other = deepcopy(b)
            other["data"].update(change)
            with self.assertRaises(journey.InvalidReceipt):
                journey.compare([a], [other])
        with self.assertRaises(journey.InvalidReceipt):
            journey.compare([a], [a])
        with self.assertRaises(journey.InvalidReceipt):
            journey.summarize([a, dict(b, build=("A", "C"))])
        warm = b["data"]
        warm.update(seed="restore", images=0, reads=46, initialUsage=dict(Files=63, Bytes=12), finalUsage=dict(Files=63, Bytes=12))
        for step in warm["steps"]:
            step.update(reads=step["reads"]-step["images"], images=0)
        self.assertEqual(journey.measure(warm)["journey"]["images"], 0)
        with self.assertRaises(journey.InvalidReceipt):
            journey.compare([a], [b])
        warm["initialUsage"]["Bytes"] -= 1
        with self.assertRaises(journey.InvalidReceipt):
            journey.measure(warm)

    def test_process_totals_include_work_between_steps(self):
        a, b = map(journey.read_archive, (self.a, self.b))
        data = a["data"]
        data.update(ageTotal=540, entire=dict(cpu=43, pause=30, gen0=30, gen2=24, allocated=500, jit=43,
                                               uiJit=23, ws=2, priv=3, peak=2))
        total = journey.measure(data)["journey"]
        self.assertEqual(total["launchElapsed"], 540)
        self.assertEqual(total["allocated"], 21)
        self.assertEqual(total["processAllocated"], 500)
        self.assertEqual(total["processPauseMs"], 30)
        self.assertEqual(total["processCpuMs"], 43)
        self.assertEqual(total["processJitMs"], 43)
        self.assertEqual(total["processWorkingSet"], 2)
        self.assertEqual(total["processPrivateBytes"], 3)
        self.assertEqual(journey.summarize([a])[0]["processTiming"], "measured")
        self.assertEqual(journey.summarize([b])[0]["processTiming"], "estimated")
        with self.assertRaises(journey.InvalidReceipt):
            journey.compare([a], [b])
        b["data"].update(ageTotal=535, entire=data["entire"].copy())
        self.assertEqual(journey.compare([a], [b])["processJourneySpeedup"], 540 / 535)
        for key in ("entire", "ageTotal"):
            invalid = dict(data)
            invalid.pop(key)
            with self.assertRaises(journey.InvalidReceipt):
                journey.measure(invalid)
        for value in (True, 400, 3333, float("nan")):
            with self.assertRaises(journey.InvalidReceipt):
                journey.measure(dict(data, ageTotal=value))
        for key, value in (("ws", 0), ("priv", 0), ("priv", 0.5), ("peak", 1), ("peak", 3), ("pause", -1),
                           ("gen0", 22), ("allocated", 5), ("cpu", 1), ("uiJit", 44), ("jit", float("nan"))):
            with self.subTest(key=key), self.assertRaises(journey.InvalidReceipt):
                journey.measure(dict(data, entire={**data["entire"], key: value}))

    def test_unsupported_payload_types(self):
        for change in (dict(width=1280.0), dict(totals=dict(small=12.0, large=10000))):
            with self.subTest(change=change), self.assertRaises(journey.InvalidReceipt):
                journey.measure(dict(sample(1), **change))
        for change in (dict(finalUsage=dict(Bytes=2)), dict(initialUsage=None), dict(profile="record"),
                       dict(seed="none", initialUsage=dict(Files=0, Bytes=False), finalUsage=dict(Files=63, Bytes=1))):
            with self.subTest(change=change), self.assertRaises(journey.InvalidReceipt):
                journey.measure(dict(sample(1), **change))
        for change in (dict(gen0=False), dict(commits=0), dict(frames=[1, 3, 2, 8])):
            data = sample(1)
            data["steps"][0].update(change)
            with self.assertRaises(journey.InvalidReceipt):
                journey.measure(data)

    def test_operation_endpoint_excludes_only_teardown(self):
        a, b = map(journey.read_archive, (self.a, self.b))
        for run, delta in ((a, 0), (b, 25)):
            data = run["data"]
            for index, step in enumerate(data["steps"]):
                step["offsetMs"] = 10 + index * 11 + (3 if index > 4 else 0)
            data.update(elapsedMs=250 + delta, ageTotal=540 + delta, origin=120000, frequency=10000000,
                        entire=dict(cpu=43, pause=30, gen0=30, gen2=24, allocated=500, jit=43,
                                    uiJit=23, ws=2, priv=3, peak=2))
        results = journey.compare([a], [b])
        for key in ("before", "after"):
            side = results[key]
            self.assertEqual(side["endpoint"], "lastFrame")
            self.assertEqual(side["profile"], "normal")
            self.assertEqual(side["cache"], "none")
            self.assertEqual(side["runtime"], "10.0.2")
            self.assertEqual(side["dpi"], 1)
            self.assertEqual(side["executable"], "A" * 64)
            self.assertEqual(side["rows"]["journey"]["full"]["p50"], 233)
            self.assertEqual(side["rows"]["journey"]["launchFull"]["p50"], 533)
            self.assertEqual(side["rows"]["journey"]["afterLastFrame"]["p50"], 7 if key == "before" else 32)
        self.assertEqual(results["fullSpeedup"]["journey"], 1)
        self.assertEqual(results["launchToLastFrameSpeedup"], 1)
        self.assertEqual(results["processJourneySpeedup"], 540 / 565)
        for key, value in (("origin", -1), ("frequency", 0), ("frequency", True)):
            with self.subTest(key=key, value=value), self.assertRaises(journey.InvalidReceipt):
                journey.measure(dict(a["data"], **{key: value}))
        for index, value in ((2, 28), (20, 245), (0, True), (0, 8)):
            invalid = deepcopy(a["data"])
            invalid["steps"][index]["offsetMs"] = value
            with self.subTest(index=index, value=value), self.assertRaises(journey.InvalidReceipt):
                journey.measure(invalid)
        b["data"]["steps"][5].pop("offsetMs")
        with self.assertRaises(journey.InvalidReceipt):
            journey.measure(b["data"])
        for step in b["data"]["steps"]:
            step.pop("offsetMs", None)
        with self.assertRaises(journey.InvalidReceipt):
            journey.measure(b["data"])
        b["data"].pop("origin")
        b["data"].pop("frequency")
        with self.assertRaises(journey.InvalidReceipt):
            journey.compare([a], [b])

    def test_frame_evidence_and_animated_terminal(self):
        for change in (dict(first=3), dict(FullSignal="next-rendering"), dict(first=0.5, FirstSignal="rendered"),
                       dict(full=8, FullSignal="next-rendering")):
            data = sample(1)
            data["steps"][1].update(change)
            with self.subTest(change=change), self.assertRaises(journey.InvalidReceipt):
                journey.measure(data)
        a, b = map(journey.read_archive, (self.a, self.b))
        for change in (dict(Terminal=1), dict(TimedOut=0), dict(Completed=1), dict(Started=1)):
            bad = deepcopy(a)
            bad["data"]["steps"][2]["motion"][0].update(change)
            self.assertIsNone(journey.compare([bad], [b])["fullSpeedup"]["journey"])

    def test_gate_identity(self):
        path = self.a / "summary.json"
        original = json.loads(path.read_bytes())
        for change in (dict(verdict="fail"), dict(sections=["performance"]), dict(strict=False), dict(hostExitCode=1),
                       dict(newRed=["x"]), dict(screenFailure=True), dict(screenActual=SCREEN.replace("主屏", "非主屏")),
                       dict(reportSha256="A" * 64), dict(scopeSha256="C" * 64), dict(sourceDirectory="foreign")):
            path.write_text(json.dumps(dict(original, **change)), encoding="utf-8")
            with self.subTest(change=change), self.assertRaises(journey.InvalidReceipt):
                journey.read_archive(self.a)
        path.write_text(json.dumps(original), encoding="utf-8")
        for file in ("raw/shell-probe.json", "raw/shell-probe-scope.txt", "screen.txt", "raw/performance-journey.json"):
            affected = self.a / file
            body = affected.read_bytes()
            affected.write_bytes(b'{"processId":22}')
            with self.subTest(file=file), self.assertRaises(journey.InvalidReceipt):
                journey.read_archive(self.a)
            affected.write_bytes(body)

    def test_queue_requires_independent_runs_and_same_build_within_a_group(self):
        path = self.a / "summary.json"
        meta = json.loads(path.read_bytes())
        original = meta["originalRun"]
        for change in (dict(queueWaitMs=1), dict(sharedCount=2), dict(buildSha256="B" * 64),
                       dict(sharedCount=True, buildSha256="B" * 64), dict(sharedCount=1, buildSha256="short"),
                       dict(sharedCount=2, buildSha256="B" * 64)):
            path.write_text(json.dumps(dict(meta, originalRun=dict(original, **change))), encoding="utf-8")
            with self.subTest(change=change), self.assertRaises(journey.InvalidReceipt):
                journey.read_archive(self.a)
        builds = []
        for stamp in ("C", "D"):
            original.update(sharedCount=1, buildSha256=stamp * 64)
            path.write_text(json.dumps(meta), encoding="utf-8")
            builds.append(journey.read_archive(self.a))
        with self.assertRaises(journey.InvalidReceipt):
            journey.summarize(builds)

    def test_source_fallback(self):
        source = Path(json.loads((self.a / "summary.json").read_bytes())["sourceDirectory"])
        source.mkdir(parents=True)
        (self.a / "raw").rename(source / "logs")
        with patch.dict(os.environ, LOCALAPPDATA=str(self.root)):
            self.assertEqual(journey.read_archive(self.a)["data"]["processId"], 100)
        with patch.dict(os.environ, LOCALAPPDATA=str(self.b)), self.assertRaises(journey.InvalidReceipt):
            journey.read_archive(self.a)

    def test_cli_no_payload_echo(self):
        command = [sys.executable, "-B", "-X", "utf8", journey.__file__, "--before", self.a, "--after", self.b]
        path = self.b / "raw" / "performance-journey.json"
        data = json.loads(path.read_bytes())
        marker = "anonymous-canary-321098"
        data["steps"][0]["title"] = marker
        path.write_text(json.dumps(data), encoding="utf-8")
        result = subprocess.run(command, capture_output=True, check=True)
        self.assertEqual(json.loads(result.stdout)["after"]["n"], 1)
        self.assertNotIn(marker.encode(), result.stdout + result.stderr)
        path.write_text(marker, encoding="utf-8")
        result = subprocess.run(command, capture_output=True)
        self.assertEqual(result.returncode, 1)
        self.assertNotIn(marker.encode(), result.stdout + result.stderr)


if __name__ == "__main__":
    unittest.main()
