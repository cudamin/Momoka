using System.Diagnostics;
using Momoka.Configuration;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    // 两轮都经过同一实际按钮、命令和匿名回报。计时轮不采屏，不添加逐帧回调。
    private Task VolumeMotionAsync(bool capture) => RunTransportMotionAsync(capture);

    private sealed record VolumeInput(long StartQpc, long CommandQpc, long FeedbackQpc, long AppliedQpc,
        bool CommandMatched, bool FromMuted, double StartProgress, double BeforeFeedback, double AfterFeedback, bool Started,
        string Path, string? FallbackReason);

    private async Task ProbeVolumeButtonAsync(bool capture, Fixture fixture, PlayerPage page, PlayerViewModel vm,
        TransportProbeHandle handle, MorphingStateGlyph glyph)
    {
        var ui = fixture.Settings.Ui;
        var motionPolicy = ReadPerformanceMotion(ui);
        var level = ui.AnimationLevel;
        var gpu = ui.GpuAnimationsEnabled;
        var system = HomeMotion.SystemAnimationsEnabled;
        var effective = system ? level : UiAnimationLevel.Off;
        // 旧保存值只作负对照，两边的预期路径和时长均由有效档位决定。
        var (expectedPath, expectedMs) = effective switch
        {
            UiAnimationLevel.Full => ("Rendering", 150),
            UiAnimationLevel.Reduced => ("Storyboard", 90),
            _ => ("Static", 0)
        };
        var button = Get<Button>(page, "MuteButton");
        var window = _window!;
        var scale = _root.XamlRoot.RasterizationScale;
        var width = _root.ActualWidth;
        var height = _root.ActualHeight;
        var refreshHz = window.RefreshHz();
        var uiThreadId = Interop.Native.GetCurrentThreadId();
        using var process = Process.GetCurrentProcess();
        using var thread = process.Threads.Cast<ProcessThread>().Single(t => t.Id == uiThreadId);
        var windows = new List<object>();
        var samples = new List<object>();
        var errors = new List<string>();
        var topMost = window.TopMost;
        var completed = false;
        var before = Memory();
        try
        {
            if (capture) window.TopMost = true;
            window.Activate();
            Require(button.IsLoaded && button.IsEnabled && button.Focus(FocusState.Keyboard), "静音按钮无法键盘聚焦");
            await Task.Delay(400);
            var point = button.TransformToVisual(null).TransformPoint(new(button.ActualWidth / 2, button.ActualHeight / 2));
            Require(Target(false) && Focused() && Hit(point), "静音按钮初态、焦点或命中错误");
            before = Memory();
            if (capture) await ScreenAsync(point);
            else
            {
                for (var pair = 0; pair <= 12; pair++)
                {
                    foreach (var muted in new[] { true, false })
                    {
                        await MeasureAsync(pair, muted);
                        Require(Focused() && Hit(point), "静音按钮在往返中失去焦点或命中");
                        await Task.Delay(100);
                    }
                }
                Require(handle.Presses == 26 && Target(false), "静音往返次数或最终状态不符");
            }
            Require(fixture.Actions.Plays == 0 && !handle.Status.Paused && HomeMotion.SystemAnimationsEnabled == system
                && HomeMotion.PreferenceLevel == level && HomeMotion.GpuPreferenceEnabled == gpu
                && motionPolicy.Equals(ReadPerformanceMotion(ui))
                && _root.ActualWidth == width && _root.ActualHeight == height && _root.XamlRoot.RasterizationScale == scale,
                "发生起播、误发暂停命令或测量条件变化");
            completed = errors.Count == 0;
        }
        catch (Exception error)
        {
            errors.Add(error.GetType().Name + " " + error.Message);
            throw;
        }
        finally
        {
            var after = Memory();
            if (capture)
            {
                HomeMotion.ApplyPreference(level, gpu);
                window.TopMost = topMost;
            }
            await WritePerformanceEvidenceAsync("motion-volume.json", new
            {
                processId = Environment.ProcessId,
                frequency = Stopwatch.Frequency,
                uiThreadId,
                refreshHz,
                width,
                height,
                rasterizationScale = scale,
                scale,
                theme = _options.Theme ?? "midnight",
                motionPolicy,
                motionImplementation = PerformanceMotionImplementation,
                expectedPath,
                expectedMs,
                preferenceRole = "negative-control",
                before,
                after,
                capture,
                completed,
                input = "MuteButton.Invoke",
                presses = handle.Presses,
                mediaLoaded = false,
                playback = fixture.Actions.Plays != 0,
                realNetwork = false,
                realUserSettings = false,
                scope = capture ? "实际客户区裁切，图形投影与时钟分开。采屏间隔不代表呈现帧间隔。"
                    : "首次往返和十二组暖往返。按控件收尾时刻划窗，CPU 与托管分配截至 UI 观察，含调度和读数开销。",
                windows,
                samples,
                errors
            });
        }
        Require(completed, string.Join("；", errors));

        object Memory()
        {
            process.Refresh();
            return new { privateBytes = process.PrivateMemorySize64, workingSetBytes = process.WorkingSet64 };
        }

        bool Focused() => ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), button);

        bool Hit(Windows.Foundation.Point point)
        {
            DependencyObject? element = VisualTreeHelper.FindElementsInHostCoordinates(point, _root).FirstOrDefault();
            while (element is not null)
            {
                if (ReferenceEquals(element, button)) return true;
                element = VisualTreeHelper.GetParent(element);
            }
            return false;
        }

        bool Target(bool muted) => !glyph.IsAnimating && handle.Status.Muted == muted && vm.Muted == muted
            && glyph.IsAlternate == muted && glyph.Progress == (muted ? 1 : 0)
            && glyph.CurrentGlyph is FontIcon { Opacity: 1 } icon && icon.Glyph == (muted ? "\uE74F" : "\uE767")
            && glyph.Glyphs[muted ? 0 : 1].Opacity == 0 && glyph.MorphPath?.Visibility != Visibility.Visible;

        async Task<VolumeInput> InvokeAsync()
        {
            var peer = FrameworkElementAutomationPeer.CreatePeerForElement(button) ?? new ButtonAutomationPeer(button);
            Require(button.IsEnabled && !string.IsNullOrWhiteSpace(peer.GetName()), "静音按钮不可用或缺少无障碍名称");
            var invoke = (IInvokeProvider)peer.GetPattern(PatternInterface.Invoke);
            var presses = handle.Presses;
            var fromMuted = handle.Status.Muted;
            var startProgress = glyph.Progress;
            var received = Pending<long>();
            handle.MuteReceived = received;
            try
            {
                var startQpc = Stopwatch.GetTimestamp();
                invoke.Invoke();
                var commandQpc = await received.Task.WaitAsync(TimeSpan.FromSeconds(2));
                var commandMatched = handle.Presses == presses + 1 && handle.Status.Muted != fromMuted
                    && vm.Muted == fromMuted && glyph.IsAlternate == fromMuted;
                Require(commandMatched, "命令有误或状态回报前已改变静音图标");
                var beforeFeedback = glyph.Progress;
                var feedbackQpc = Stopwatch.GetTimestamp();
                Call(vm, "ApplyStatus", handle.Status);
                var appliedQpc = Stopwatch.GetTimestamp();
                Require(vm.Muted == !fromMuted && glyph.IsAlternate == !fromMuted, "匿名回报未驱动静音按钮");
                return new(startQpc, commandQpc, feedbackQpc, appliedQpc, commandMatched, fromMuted, startProgress,
                    beforeFeedback, glyph.Progress, glyph.IsAnimating, glyph.LastPath, glyph.LastFallbackReason);
            }
            finally { handle.MuteReceived = null; }
        }

        async Task MeasureAsync(int pair, bool toMuted)
        {
            var phase = pair == 0 ? "cold" : "warm";
            var name = (pair == 0 ? phase : $"warm-{pair:00}") + (toMuted ? "-mute" : "-unmute");
            Require(Target(!toMuted), name + " 输入前未落定");
            var cpu = process.TotalProcessorTime;
            var uiCpu = thread.TotalProcessorTime;
            var allocated = GC.GetTotalAllocatedBytes(true);
            var uiAllocated = GC.GetAllocatedBytesForCurrentThread();
            var input = await InvokeAsync();
            if (input.Started) await Task.Delay(expectedMs);
            await UntilAsync(() => !glyph.IsAnimating);
            var observedQpc = Stopwatch.GetTimestamp();
            var uiAllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - uiAllocated;
            var allocatedBytes = GC.GetTotalAllocatedBytes(true) - allocated;
            var uiCpuMs = (thread.TotalProcessorTime - uiCpu).TotalMilliseconds;
            var processCpuMs = (process.TotalProcessorTime - cpu).TotalMilliseconds;
            var startQpc = input.StartQpc;
            var endQpc = glyph.LastSettledAt;
            var settled = !glyph.IsAnimating && endQpc >= input.FeedbackQpc;
            var targetMatched = Target(toMuted);
            var path = glyph.LastPath;
            var fallbackReason = glyph.LastFallbackReason;
            var renderingCount = glyph.LastRenderingCount;
            var valid = MotionProbeEvidence.VolumeRunMatches(expectedPath, path, fallbackReason, renderingCount,
                input.Started, startQpc, input.CommandQpc, input.FeedbackQpc, input.AppliedQpc, endQpc, observedQpc);
            windows.Add(new { name, startQpc, endQpc });
            samples.Add(new
            {
                name,
                phase,
                input = "MuteButton.Invoke",
                fromMuted = input.FromMuted,
                toMuted,
                startProgress = input.StartProgress,
                endProgress = glyph.Progress,
                expectedMs,
                path,
                fallbackReason,
                renderingCount,
                started = input.Started,
                commandMatched = input.CommandMatched,
                settled,
                targetMatched,
                startQpc,
                commandQpc = input.CommandQpc,
                feedbackQpc = input.FeedbackQpc,
                appliedQpc = input.AppliedQpc,
                endQpc,
                observedQpc,
                elapsedMs = Stopwatch.GetElapsedTime(startQpc, endQpc).TotalMilliseconds,
                uiCpuMs,
                processCpuMs,
                allocatedBytes,
                uiAllocatedBytes
            });
            if (!valid || !targetMatched || input.Path != path || input.FallbackReason is not null
                || uiThreadId != Interop.Native.GetCurrentThreadId()) errors.Add(name + " 命令、执行路径或终态与预期不符");
        }

        async Task ScreenAsync(Windows.Foundation.Point point)
        {
            await SaveProbeScreenAsync("motion-volume-audible-screen.png");
            await SettleUnexpectedPopupsAsync([]);
            RequireIslandMatchesClient();
            var hwnd = window.Handle;
            var center = button.TransformToVisual(_root).TransformPoint(new(button.ActualWidth / 2, button.ActualHeight / 2));
            var region = new MotionCaptureRegion(new((int)Math.Floor((center.X - 15) * scale), (int)Math.Floor((center.Y - 15) * scale),
                (int)Math.Ceiling((center.X + 15) * scale) - 1, (int)Math.Ceiling((center.Y + 15) * scale) - 1), 0);
            byte[]? sound = null, mute = null;
            await CaptureAsync("mute");
            await SaveProbeScreenAsync("motion-volume-muted-screen.png");
            await CaptureAsync("unmute");
            if (expectedMs > 0)
            {
                await CaptureAsync("reverse");
                await CaptureAsync("gpu");
                await CaptureAsync("level");
                await CaptureAsync("disable");
                await CaptureAsync("restore");
            }
            Require(handle.Presses == (expectedMs > 0 ? 8 : 2) && Target(false), "实屏轮命令计数或最终图标错误");
            await SaveProbeScreenAsync("motion-volume-end-screen.png");

            async Task CaptureAsync(string name)
            {
                var screen = new List<(CompositionPlaybackProbe.MotionScreenFrame Frame, MotionCaptureTiming Timing, long End)>();
                var checks = new List<object>();
                var ready = Pending<bool>();
                var presented = Pending<long>();
                var firstFeedback = 0L;
                var triggerQpc = 0L;
                var soundReference = sound;
                var muteReference = mute;
                var clock = Stopwatch.StartNew();
                var finish = -1d;
                var turnQpc = 0L;
                var turnEndQpc = 0L;
                var endQpc = 0L;
                double? turnFrom = null, turnTo = null;
                string? turnPath = null;
                VolumeInput? reverse = null;
                VolumePreferenceControl? legacyControl = null;
                var turning = name is "reverse" or "gpu" or "level" or "disable";
                var target = !handle.Status.Muted;
                using var stop = new CancellationTokenSource();
                var sampler = MotionScreenSampler.RunAsync(
                    () => CompositionPlaybackProbe.CaptureMotionFrame(hwnd, Stopwatch.GetTimestamp(), region),
                    (frame, timing) =>
                    {
                        if (!frame.Pixels.Stable) throw new InvalidOperationException("静音采屏时窗口位置改变");
                        var captured = Stopwatch.GetTimestamp();
                        screen.Add((frame, timing, captured));
                        if (screen.Count == 2) ready.TrySetResult(true);
                        if (!turning || presented.Task.IsCompleted || soundReference is null || muteReference is null) return;
                        var feedback = Volatile.Read(ref firstFeedback);
                        if (feedback > 0 && frame.Pixels.At >= feedback
                            && MotionProbeEvidence.VolumeFrame(soundReference, muteReference, frame.Pixels.Bytes).CanTurn(name == "reverse"))
                            presented.TrySetResult(captured);
                    }, () => clock.Elapsed.TotalMilliseconds, 150, expectedMs > 0 ? 1 : 7, stop.Token,
                    () => Volatile.Read(ref finish) >= 0 ? Volatile.Read(ref finish) : null);
                VolumeInput input;
                try
                {
                    await ready.Task.WaitAsync(TimeSpan.FromSeconds(2));
                    Check();
                    input = await InvokeAsync();
                    Volatile.Write(ref firstFeedback, input.FeedbackQpc);
                    Check();
                    if (input.Started != (expectedMs > 0) || input.Path != expectedPath || input.FallbackReason is not null)
                        errors.Add(name + " 静音未走预定路径");
                    if (turning)
                    {
                        // 反向只有在真实图形已经离开端点后才有意义。超时也保留本次采屏。
                        await Task.WhenAny(presented.Task, Task.Delay(250));
                        if (!presented.Task.IsCompletedSuccessfully) errors.Add(name + " 没有可触发反向或切档的实屏中间帧");
                        else triggerQpc = await presented.Task;
                        turnFrom = glyph.Progress;
                        turnQpc = Stopwatch.GetTimestamp();
                        if (!glyph.IsAnimating || turnFrom is not (> 0 and < 1)) errors.Add(name + " 未在进行中切换");
                        if (name == "reverse")
                        {
                            reverse = await InvokeAsync();
                            turnQpc = reverse.FeedbackQpc;
                            turnFrom = reverse.BeforeFeedback;
                            target = !target;
                        }
                        else if (name == "gpu")
                        {
                            var field = expectedPath == "Rendering" ? "_frames" : "_fade";
                            var driver = Get<object?>(glyph, field);
                            var saved = HomeMotion.GpuPreferenceEnabled;
                            var sameLevel = HomeMotion.PreferenceLevel == level;
                            var count = glyph.LastRenderingCount;
                            var settledAt = glyph.LastSettledAt;
                            turnQpc = Stopwatch.GetTimestamp();
                            HomeMotion.ApplyPreference(level, !gpu);
                            legacyControl = new(saved, HomeMotion.GpuPreferenceEnabled,
                                driver is not null && ReferenceEquals(driver, Get<object?>(glyph, field)),
                                sameLevel && HomeMotion.PreferenceLevel == level, count, glyph.LastRenderingCount,
                                settledAt, glyph.LastSettledAt);
                        }
                        else HomeMotion.ApplyPreference(name == "disable" ? UiAnimationLevel.Off
                            : level == UiAnimationLevel.Full ? UiAnimationLevel.Reduced : UiAnimationLevel.Full, gpu);
                        turnTo = glyph.Progress;
                        turnEndQpc = Stopwatch.GetTimestamp();
                        turnPath = glyph.LastPath;
                        Check();
                        if (name is "gpu" or "reverse")
                        {
                            var deltaMs = Stopwatch.GetElapsedTime(turnQpc, turnEndQpc).TotalMilliseconds;
                            if (!glyph.IsAnimating || turnFrom is not (> 0 and < 1) || turnPath != expectedPath
                                || glyph.LastFallbackReason is not null || Math.Abs(turnFrom.Value - turnTo.Value) > .01 + deltaMs * (expectedMs == 150 ? .01 : .034))
                                errors.Add(name + " 切换没有接续当前图标进度或路径错误");
                        }
                        else if (!Target(target) || turnPath != "Static") errors.Add(name + " 切档后未立即静止");
                    }
                    while (glyph.IsAnimating && clock.Elapsed.TotalSeconds < 3)
                    {
                        await Task.Delay(8);
                        Check();
                    }
                    endQpc = glyph.LastSettledAt;
                    var finalInput = reverse ?? input;
                    if (name is not ("level" or "disable") && !MotionProbeEvidence.VolumeRunMatches(expectedPath, glyph.LastPath,
                        glyph.LastFallbackReason, glyph.LastRenderingCount, finalInput.Started, finalInput.StartQpc, finalInput.CommandQpc,
                        finalInput.FeedbackQpc, finalInput.AppliedQpc, endQpc, Stopwatch.GetTimestamp()))
                        errors.Add(name + " 静音实屏执行路径或时间错误");
                    if (name == "gpu" && (HomeMotion.GpuPreferenceEnabled == gpu || HomeMotion.PreferenceLevel != level
                        || legacyControl?.Continued(gpu, glyph.LastPath, glyph.LastRenderingCount) != true))
                        errors.Add(name + " 旧保存值未切换，或同档切换时动画重启、停顿或提前落定");
                    if (turning) HomeMotion.ApplyPreference(level, gpu);
                    Check();
                    if (!Target(target) || endQpc < Math.Max(input.FeedbackQpc, turnQpc) || endQpc > Stopwatch.GetTimestamp())
                        errors.Add(name + " 图标未落定或时钟不属于本次操作");
                    Volatile.Write(ref finish, clock.Elapsed.TotalMilliseconds);
                }
                finally
                {
                    if (Volatile.Read(ref finish) < 0) stop.Cancel();
                    await sampler;
                }
                Check();
                var last = screen[^1].Frame;
                if (!Target(target) || glyph.LastSettledAt != endQpc) errors.Add(name + " 旧回调覆盖了最后的图标状态");
                if (screen.Any(x => x.Frame.Bounds != last.Bounds)) errors.Add(name + " 两帧之间客户区移动");
                var first = screen.Last(x => x.End <= input.StartQpc).Frame;
                sound ??= first.Pixels.Bytes;
                mute ??= last.Pixels.Bytes;
                var frames = new List<object>();
                var readings = new List<(long At, long End, VolumeScreenReading Shape)>();
                foreach (var (frame, timing, captureEndQpc) in screen)
                {
                    var file = $"motion-volume-{name}-{timing.Index:000}-screen.png";
                    await frame.SaveAsync(Path.Combine(_options.Paths.LogDirectory, file));
                    var shape = MotionProbeEvidence.VolumeFrame(sound, mute, frame.Pixels.Bytes);
                    var captureQpc = frame.Pixels.At;
                    readings.Add((captureQpc, captureEndQpc, shape));
                    frames.Add(new { file, captureQpc, captureEndQpc, timing, shape });
                }
                var startQpc = input.StartQpc;
                var requestQpc = reverse?.StartQpc ?? turnQpc;
                var middle = readings.Where(x => x.At >= input.FeedbackQpc && (requestQpc == 0 || x.End <= requestQpc)
                    && x.Shape.Mixed).ToList();
                if (readings.Any(x => !x.Shape.Intact)) errors.Add(name + " 静音实屏图标丢失或偏离端点图形");
                if (turning && !middle.Any(x => x.End == triggerQpc && x.Shape.CanTurn(name == "reverse")))
                    errors.Add(name + " 触发帧未落在回报与切换请求之间");
                if (name == "reverse" && !MotionProbeEvidence.HasVolumeReturn(readings, requestQpc, turnEndQpc))
                    errors.Add(name + " 反向后未观察到可靠的回程中间图形");
                if (name == "gpu" && !readings.Any(x => x.At >= turnEndQpc && x.Shape.Mixed))
                    errors.Add(name + " 切换后未观察到接续的实屏中间图形");
                var ahead = readings.Where(x => x.End <= startQpc).TakeLast(2).ToList();
                var tail = readings.Where(x => x.At >= endQpc).TakeLast(3).ToList();
                if (ahead.Count != 2 || ahead.Any(x => !x.Shape.Near(input.FromMuted))
                    || tail.Count != 3 || tail.Any(x => !x.Shape.Near(target))) errors.Add(name + " 首尾实屏图标不一致");
                if (expectedMs > 0 ? middle.Count == 0 : readings.Any(x => !x.Shape.Near(false) && !x.Shape.Near(true)))
                    errors.Add(name + " 实屏中间帧与动画档位不符");
                windows.Add(new { name, startQpc, endQpc });
                samples.Add(new
                {
                    name,
                    startQpc,
                    endQpc,
                    input,
                    reverse,
                    expectedMs,
                    triggerQpc,
                    requestQpc,
                    turnQpc,
                    turnEndQpc,
                    turnFrom,
                    turnTo,
                    turnPath,
                    legacyControl,
                    path = glyph.LastPath,
                    fallbackReason = glyph.LastFallbackReason,
                    renderingCount = glyph.LastRenderingCount,
                    target,
                    targetMatched = Target(target),
                    intermediateFrames = middle.Count,
                    region,
                    checks,
                    frames
                });

                void Check()
                {
                    var focused = Focused();
                    var hit = Hit(point);
                    if (!focused || !hit) errors.Add(name + " 静音按钮焦点或命中丢失");
                    checks.Add(new
                    {
                        qpc = Stopwatch.GetTimestamp(),
                        focused,
                        hit,
                        glyph.IsAnimating,
                        glyph.Progress,
                        glyph.IsAlternate,
                        glyph.LastPath,
                        glyph.LastRenderingCount
                    });
                }
            }
        }
    }
}
