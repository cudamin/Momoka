using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Momoka.MoviePilot;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    /// <summary>同一匿名设置、固定客户区和逐帧往返输入，测真实 ScrollViewer 的帧节奏与 UI 线程成本。</summary>
    private async Task PerformanceSettingsScrollAsync()
    {
        using var fixture = CreateFixture();
        using var moviePilot = new MoviePilotClient(new RejectNetwork());
        var paths = CreateProbePaths("settings-scroll-performance");
        using var preference = UsePerformanceMotion(fixture.Settings.Ui);
        var motionPolicy = ReadPerformanceMotion(fixture.Settings.Ui);
        var page = CreateMotionSettingsPage(fixture, moviePilot, paths);
        using (MountProbePage(page, restoreWindow: true))
        {
            BeginSettingsFixtureVisit(page);
            await LayoutAtClientSizeAsync(page, 1100, 760);
            await page.ViewModel.ReloadAsync();
            await LayoutSettingsAsync(page, "视频输出");
            var scroll = Get<ScrollViewer>(page, "SettingsScroll");
            await UntilAsync(() => scroll.ScrollableHeight > 400);
            await Task.Delay(1200);
            var configuration = JsonSerializer.Serialize(fixture.Settings);
            var configurationSha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(configuration)));
            var samples = new List<object>();
            var windows = new List<object>();
            var p95Readings = new List<double>();
            using var process = Process.GetCurrentProcess();
            using var uiThread = process.Threads.Cast<ProcessThread>()
                .Single(thread => thread.Id == Interop.Native.GetCurrentThreadId());

            for (var repeat = 1; repeat <= 3; repeat++)
            {
                scroll.ChangeView(0, 0, null, disableAnimation: true);
                await UntilAsync(() => scroll.VerticalOffset < 0.5);
                await Task.Delay(200);
                var intervals = new List<double>(245);
                var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var clock = Stopwatch.StartNew();
                var allocationStart = GC.GetAllocatedBytesForCurrentThread();
                var cpuStart = uiThread.TotalProcessorTime;
                var last = 0L;
                var startQpc = 0L;
                var step = 0;
                var direction = 1;
                var target = 0d;
                var maximumOffset = 0d;
                var previousOffset = 0d;
                var actualDirection = 0;
                var reversals = 0;
                var travel = Math.Min(900, scroll.ScrollableHeight);

                void OnRendering(object? sender, object args)
                {
                    if (finished.Task.IsCompleted) return;
                    var now = Stopwatch.GetTimestamp();
                    if (last != 0) intervals.Add(Stopwatch.GetElapsedTime(last, now).TotalMilliseconds);
                    if (intervals.Count == 5) startQpc = now;
                    last = now;
                    var offset = scroll.VerticalOffset;
                    maximumOffset = Math.Max(maximumOffset, offset);
                    var delta = offset - previousOffset;
                    if (Math.Abs(delta) > 0.5)
                    {
                        var observedDirection = Math.Sign(delta);
                        if (actualDirection != 0 && actualDirection != observedDirection) reversals++;
                        actualDirection = observedDirection;
                    }
                    previousOffset = offset;
                    if (target >= travel) direction = -1;
                    else if (target <= 0 && direction < 0) direction = 1;
                    target = Math.Clamp(target + direction * 18, 0, travel);
                    scroll.ChangeView(0, target, null, disableAnimation: true);
                    if (++step >= 246) finished.TrySetResult();
                }

                CompositionTarget.Rendering += OnRendering;
                try { await finished.Task.WaitAsync(TimeSpan.FromSeconds(30)); }
                finally { CompositionTarget.Rendering -= OnRendering; }
                var uiAllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocationStart;
                var uiCpuMs = (uiThread.TotalProcessorTime - cpuStart).TotalMilliseconds;
                var measured = intervals.Skip(5).Order().ToArray();
                var p95 = measured[(int)Math.Floor((measured.Length - 1) * 0.95)];
                p95Readings.Add(p95);
                Require(motionPolicy.Equals(ReadPerformanceMotion(fixture.Settings.Ui)), "设置滚动期间动效设置发生改变");
                windows.Add(new { name = $"settings-scroll-{repeat}", startQpc, endQpc = last });
                samples.Add(new
                {
                    repeat,
                    frames = measured.Length,
                    durationMs = clock.Elapsed.TotalMilliseconds,
                    frameP50Ms = measured[(measured.Length - 1) / 2],
                    frameP95Ms = p95,
                    frameMaxMs = measured[^1],
                    framesOver33Ms = measured.Count(value => value > 33.4),
                    framesOver100Ms = measured.Count(value => value > 100),
                    uiCpuMs,
                    uiAllocatedBytes,
                    maximumOffset,
                    reversals,
                    intervalsMs = measured
                });
                Require(maximumOffset > 200 && reversals > 0, "设置滚动测量没有实际往返，输入前提不成立");
            }

            scroll.ChangeView(0, Math.Min(450, scroll.ScrollableHeight), null, disableAnimation: true);
            await Task.Delay(200);
            await SaveProbeScreenAsync("performance-settings-scroll-middle-screen.png");
            scroll.ChangeView(0, 0, null, disableAnimation: true);
            await UntilAsync(() => scroll.VerticalOffset < 0.5);
            await SaveProbeScreenAsync("performance-settings-scroll-top-screen.png");
            await WritePerformanceEvidenceAsync("performance-settings-scroll.json", new
            {
                motionImplementation = PerformanceMotionImplementation,
                motionPolicy,
                processId = Environment.ProcessId,
                frequency = Stopwatch.Frequency,
                refreshHz = _window!.RefreshHz(),
                windows,
                category = page.SelectedCategory,
                configurationSha256,
                theme = _options.Theme ?? "midnight",
                clientWidthDip = 1100,
                clientHeightDip = 760,
                page.ActualWidth,
                page.ActualHeight,
                rasterizationScale = page.XamlRoot.RasterizationScale,
                scrollableHeight = scroll.ScrollableHeight,
                animationsEnabled = HomeMotion.AnimationsEnabled,
                visibleSections = page.ViewModel.Sections.Count(section => section.IsVisible),
                visibleRows = page.ViewModel.Sections.Where(section => section.IsVisible).Sum(section => section.Rows.Count),
                input = "ScrollViewer.ChangeView: 18 DIP per rendering frame; triangular 0..min(900,ScrollableHeight); animation disabled",
                warmupFrames = 5,
                repeats = 3,
                uiThreadId = uiThread.Id,
                allocationScope = "managed allocations on UI thread, includes measurement overhead",
                cpuScope = "OS UI-thread user+kernel processor time",
                realUserSettings = false,
                realNetwork = false,
                playback = false,
                samples
            });
            Require(fixture.Actions.Plays == 0, "设置滚动测量发生起播");
            Require(p95Readings.All(value => value < 40),
                "设置滚动帧间隔 p95 超过 40ms：" + string.Join(", ", p95Readings.Select(value => value.ToString("0.0"))));
        }
    }
}
