using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Momoka.Diagnostics;
using Momoka.Shell;
using Momoka.Shell.Views;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static partial class Program
{
    private static void RegisterExecutionTests()
    {
        Test("反向副本准备期间旧独立时钟继续前进，所有轨道从准备结束时的同一画面接续", () => With(fixture =>
        {
            fixture.RemoveDependencies();
            fixture.Finish();
            fixture.RestoreDependencies();
            fixture.Start();
            var start = fixture.Motion.LastBeganAt;
            long At(int milliseconds) => start + System.Diagnostics.Stopwatch.Frequency * milliseconds / 1000;
            Storyboard.Advance(40);
            fixture.RemoveDependencies();
            Canvas.AfterTemplateLayout = () => Momoka.Shell.Views.Stopwatch.RenderingAt = At(150);
            Momoka.Shell.Views.Stopwatch.RenderingAt = At(70);
            try
            {
                fixture.List.DispatcherQueue.Drain();
                var remaining = Math.Pow(1 - 150d / 160, 3);
                var height = 215 - 102 * remaining;
                Assert.Equal(At(150), fixture.Motion.LastTurnAt);
                Assert.Equal(height, fixture.Motion.VisibleHeight);
                var copies = (Canvas)Popup.Created.Last().Child!;
                Assert.True(copies.Children.All(copy => Math.Abs(copy.Opacity - (1 - remaining)) < .000001));
                var next = (TranslateTransform)((TransformGroup)fixture.Following.RenderTransform!).Children.Last();
                Assert.Equal(height - 113, next.Y);
                CompositionTarget.RenderAt(start, 155);
                Momoka.Shell.Views.Stopwatch.RenderingAt = At(156);
                fixture.List.DispatcherQueue.Drain();
                var board = Storyboard.Active.Single();
                var fades = board.Children.Where(track => track.Property == "Opacity").ToArray();
                Assert.True(fades.All(track => track.From is { } from && Math.Abs(from - (1 - remaining)) < .000001));
                Assert.True(board.Children.All(track => track.Duration.TimeSpan.TotalMilliseconds == 160
                    && track.EasingFunction is CubicEase { EasingMode: EasingMode.EaseOut }));
            }
            finally
            {
                Canvas.AfterTemplateLayout = null;
                Momoka.Shell.Views.Stopwatch.RenderingAt = null;
            }
            fixture.Finish();
            fixture.AssertClean();
        }));

        Test("折返副本模板布局延迟须计入交接，准备结束和首个 Rendering 分别记录", () => With(fixture =>
        {
            fixture.RemoveDependencies();
            fixture.Finish();
            fixture.RestoreDependencies();
            fixture.Start();
            var start = fixture.Motion.LastBeganAt;
            long At(int milliseconds) => start + System.Diagnostics.Stopwatch.Frequency * milliseconds / 1000;
            Storyboard.Advance(40);
            fixture.RemoveDependencies();
            Canvas.AfterTemplateLayout = () => Momoka.Shell.Views.Stopwatch.RenderingAt = At(150);
            Momoka.Shell.Views.Stopwatch.RenderingAt = At(70);
            try
            {
                fixture.List.DispatcherQueue.Drain();
                var prepared = SettingsRowsProbeExecution.Read(fixture.Motion);
                Assert.Equal(At(150), prepared.LastTurnAt);
                Assert.Equal(At(150), prepared.LastPreparedAt);
                Assert.Equal(At(150), prepared.CopyPreparation.ReadyAt);
                Assert.Equal(0L, prepared.LastReadyFrameAt);
                Assert.Equal(0L, prepared.LastBeganAt);
                CompositionTarget.RenderAt(start, 155);
                Momoka.Shell.Views.Stopwatch.RenderingAt = At(156);
                fixture.List.DispatcherQueue.Drain();
                var running = SettingsRowsProbeExecution.Read(fixture.Motion);
                Assert.Equal(At(155), running.LastReadyFrameAt);
                Assert.Equal(At(156), running.LastBeganAt);
                using var json = JsonDocument.Parse(JsonSerializer.Serialize(running));
                Assert.Equal(At(150), json.RootElement.GetProperty("lastTurnAt").GetInt64());
                Assert.Equal(At(150), json.RootElement.GetProperty("lastPreparedAt").GetInt64());
                Assert.Equal(At(155), json.RootElement.GetProperty("lastReadyFrameAt").GetInt64());
                Assert.Equal(At(150), json.RootElement.GetProperty("copyPreparation").GetProperty("ReadyAt").GetInt64());
            }
            finally
            {
                Canvas.AfterTemplateLayout = null;
                Momoka.Shell.Views.Stopwatch.RenderingAt = null;
            }
            fixture.Finish();
            fixture.RestoreDependencies();
            var queued = SettingsRowsProbeExecution.Read(fixture.Motion);
            Assert.Equal(0L, queued.LastPreparedAt);
            Assert.Equal(0L, queued.LastReadyFrameAt);
            Assert.Equal(default(SettingsRowsMotion.CopyPreparation), queued.CopyPreparation);
            fixture.Finish();
            fixture.AssertClean();
        }));

        Test("完整档在展开中收起，下一批常规布局之前须保住当前透明度的退出副本", () => With(fixture =>
        {
            fixture.RemoveDependencies();
            fixture.Finish();
            fixture.RestoreDependencies();
            fixture.Start();
            Storyboard.Advance(40);
            var height = fixture.Motion.VisibleHeight;
            fixture.RemoveDependencies();
            var queue = fixture.List.DispatcherQueue;
            queue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
            {
                Assert.Equal(2, fixture.Motion.LastGhostCount, "反向首批布局丢了退出副本");
                var copies = (Microsoft.UI.Xaml.Controls.Canvas)Popup.Created.Last().Child!;
                Assert.True(copies.Children.All(copy => copy.Opacity == 1 - .421875 && !copy.IsHitTestVisible));
                Assert.Equal(height, fixture.Motion.VisibleHeight);
            });
            queue.Drain();
            fixture.Finish();
            fixture.AssertClean();
        }));

        Test("反向布局抢在 Rendering 前运行时，不能丢掉旧时钟继续走过的距离和透明度", () => With(fixture =>
        {
            fixture.RemoveDependencies();
            fixture.Finish();
            fixture.RestoreDependencies();
            fixture.Start();
            var start = fixture.Motion.LastBeganAt;
            Storyboard.Advance(40);
            fixture.RemoveDependencies();
            var stale = CompositionTarget.CapturePending();
            Momoka.Shell.Views.Stopwatch.RenderingAt = start + System.Diagnostics.Stopwatch.Frequency * 80 / 1000;
            try { fixture.List.DispatcherQueue.Drain(); }
            finally { Momoka.Shell.Views.Stopwatch.RenderingAt = null; }
            stale();
            Assert.Equal(202.25, fixture.Motion.VisibleHeight);
            var copies = (Microsoft.UI.Xaml.Controls.Canvas)Popup.Created.Last().Child!;
            Assert.True(copies.Children.All(copy => Math.Abs(copy.Opacity - .875) < .001));
            fixture.Finish();
            fixture.AssertClean();
        }));
        Test("连续折返的实屏须依次离开收起端、退回再展开，拒绝触底或中途跳到终点", () =>
        {
            bool Turns(params (long At, int Top)[] frames) => SettingsRowsProbeExecution.HasTwoTurns(10, 20, 30, frames);
            Assert.True(Turns((5, 40), (15, 120), (22, 140), (31, 80), (40, 230), (50, 300)));
            Assert.False(Turns((5, 40), (15, 120), (22, 140), (31, 140), (40, 230), (50, 300)));
            Assert.False(Turns((5, 40), (15, 120), (22, 300), (31, 140), (40, 230), (50, 300)));
            Assert.False(Turns((5, 40), (15, 120), (22, 140), (31, 40), (40, 230), (50, 300)));
            Assert.False(Turns((5, 40), (9, 120), (10, 140), (19, 80), (40, 230), (50, 300)));
            Assert.False(Turns((5, 40), (15, 120), (22, 140), (31, 80), (32, 300)));
        });
        foreach (var reduced in new[] { false, true })
            foreach (var gpu in new[] { false, true })
                Test($"展开中收起再展开，两次交接高度连续，旧完成不能覆盖新状态，精简 {reduced} GPU {gpu}", () => With(fixture =>
                {
                    HomeMotion.SetExecution(reduced, gpu);
                    Storyboard.IndependentValuesRemainLocal = true;
                    fixture.RemoveDependencies();
                    fixture.Finish();
                    fixture.RestoreDependencies();
                    var open = fixture.Start().CapturePostedCompletion();
                    Storyboard.Advance(reduced ? 25 : 40);
                    var high = fixture.Motion.VisibleHeight;
                    fixture.RemoveDependencies();
                    var close = fixture.Start().CapturePostedCompletion();
                    Assert.Equal(high, fixture.Motion.VisibleHeight);
                    Assert.Equal(reduced ? 0 : 2, fixture.Motion.LastGhostCount);
                    Storyboard.Advance(reduced ? 25 : 40);
                    var low = fixture.Motion.VisibleHeight;
                    Assert.True(low < high);
                    fixture.RestoreDependencies();
                    var last = fixture.Start();
                    open();
                    close();
                    Assert.True(fixture.Motion.IsAnimating);
                    Assert.Equal(low, fixture.Motion.VisibleHeight);
                    var fades = last.Children.Where(t => t.Property == "Opacity").ToArray();
                    Assert.Equal(2, fades.Length);
                    Assert.True(fades.All(t => t.From == (reduced ? 0 : (1 - .421875) * .421875) && t.To == 1));
                    fixture.Finish();
                    Assert.Equal(4, fixture.Section.Rows.Count);
                    fixture.AssertClean();
                }));
        Test("轮播取证分辨顺序、错开关、离树、跨根、焦点和前台，未恢复的不能计入样本", () =>
        {
            string[] initial = ["开关", "版式", "张数"];
            var ok = new SettingsRowsCheckpoint("warmup-03-expand", 123, initial, 1, true, true, true,
                "ToggleSwitch", true, "Keyboard", true);
            Assert.True(ok.Validate(initial, true) is null);
            Assert.True((ok with { Labels = ["开关"] }).Validate(initial, false) is null);
            Assert.Equal("从属行顺序不符", (ok with { Labels = ["开关", "张数", "版式"] }).Validate(initial, true));
            Assert.Equal("从属行顺序不符", ok.Validate(initial, false));
            Assert.Equal("上级开关数量不符", (ok with { Matches = 0 }).Validate(initial, true));
            Assert.Equal("上级开关数量不符", (ok with { Matches = 2 }).Validate(initial, true));
            Assert.Equal("上级开关被替换", (ok with { SameSwitch = false }).Validate(initial, true));
            Assert.Equal("上级开关已卸载", (ok with { Loaded = false }).Validate(initial, true));
            Assert.Equal("上级开关不在当前窗口", (ok with { SameRoot = false }).Validate(initial, true));
            Assert.Equal("窗口失去前台", (ok with { Foreground = false, Focused = false }).Validate(initial, true));
            Assert.Equal("焦点离开上级开关", (ok with { Focused = false }).Validate(initial, true));
            Assert.Equal("开关状态为未聚焦", (ok with { FocusState = "Unfocused" }).Validate(initial, true));
        });
        foreach (var gpu in new[] { false, true })
            Test($"提前撤回按本次排队和副本布局分别验收，不能把已起播或陈旧回执算作准备中，GPU {gpu}", () => With(fixture =>
            {
                HomeMotion.SetExecution(false, gpu);
                var start = System.Diagnostics.Stopwatch.GetTimestamp();
                fixture.RemoveDependencies();
                var queued = SettingsRowsProbeExecution.Read(fixture.Motion);
                var now = System.Diagnostics.Stopwatch.GetTimestamp();
                Assert.True(queued.IsWaitingForStart(start, now, 0));
                Assert.False(queued.IsWaitingForStart(start, now, 2));
                fixture.List.DispatcherQueue.Drain();
                var prepared = SettingsRowsProbeExecution.Read(fixture.Motion);
                var input = System.Diagnostics.Stopwatch.GetTimestamp();
                Assert.True(prepared.IsWaitingForStart(start, input, 2));
                Assert.False(prepared.IsWaitingForStart(start, input, 0));
                Assert.False(prepared.IsWaitingForStart(start, input, 1));
                Assert.False(prepared.IsWaitingForStart(prepared.LastQueuedAt + 1, input, 2));
                Assert.False(prepared.IsWaitingForStart(start, prepared.LastLayoutAt - 1, 2));
                Assert.False((prepared with { LastBeganAt = input }).IsWaitingForStart(start, input, 2));
                Assert.False((prepared with { LastEndedAt = input }).IsWaitingForStart(start, input, 2));
                Assert.False((prepared with { LastLayoutAt = 0 }).IsWaitingForStart(start, input, 2));
                Assert.False((prepared with { LastFallbackReason = "LayoutFailed" }).IsWaitingForStart(start, input, 2));
                Assert.False((prepared with { LastOpacityCount = 2 }).IsWaitingForStart(start, input, 2));
                Assert.False((prepared with { LastCompositionCount = 2 }).IsWaitingForStart(start, input, 2));
                fixture.Start();
                var running = SettingsRowsProbeExecution.Read(fixture.Motion);
                Assert.False(running.IsWaitingForStart(start, System.Diagnostics.Stopwatch.GetTimestamp(), 2));
                fixture.Finish();
                fixture.AssertClean();
            }));
        Test("焦点读数区分宿主、XAML 岛、对照窗及无焦点，不能把活动窗口当成键盘接收者", () =>
        {
            static string Role(int hwnd, int island = 20, int witness = 30) =>
                SettingsFocusInput.Role(hwnd, 10, island, witness,
                    (parent, child) => parent == 10 && (child == 20 || child == 21 || child == 40)
                        || parent == 20 && child == 21 || parent == 30 && child == 31);
            Assert.Equal("none", Role(0, 0, 0));
            Assert.Equal("host", Role(10));
            Assert.Equal("island", Role(20));
            Assert.Equal("island", Role(21));
            Assert.Equal("host-child", Role(21, 0));
            Assert.Equal("host-child", Role(40));
            Assert.Equal("witness", Role(30));
            Assert.Equal("witness", Role(31));
            Assert.Equal("other", Role(50));
            var delivered = new SettingsFocusInput("host", "island", true, true);
            Assert.True(delivered.DeliveredToIsland);
            Assert.False((delivered with { IslandHasFocus = false }).DeliveredToIsland);
            Assert.False((delivered with { Active = "witness" }).DeliveredToIsland);
            foreach (var role in new[] { "none", "host", "host-child", "witness", "other", "unavailable" })
                Assert.False((delivered with { Keyboard = role }).DeliveredToIsland);
            var shot = new SettingsFocusReading(new(32, 32, 352, 64, 1), "host", "active", true, true, "target", "Keyboard", 0)
                { Input = delivered };
            var host = shot with { Input = delivered with { Keyboard = "host" } };
            var complete = new SettingsFocusEdges(100, 100, 100, 100);
            Assert.False(shot.Matches(host, "host", "target"));
            Assert.True(shot.KeyboardEvidence(true, complete));
            Assert.False(shot.KeyboardEvidence(true, default));
            Assert.False(shot.KeyboardEvidence(false, complete));
            Assert.False(host.KeyboardEvidence(true, complete));
        });
        Test("Next 到达 Pointer 不计作键盘焦点，显式键盘与切回都必须有可比的四边", () =>
        {
            var next = new SettingsFocusReading(new(733, 187, 1053, 219, 1), "host", "active", true, true, "target", "Pointer", 0);
            var keyboard = next with { FocusState = "Keyboard" };
            var complete = new SettingsFocusEdges(100, 100, 100, 100);
            var clipped = complete with { Right = 64 };
            Assert.True(next.AcceptsFocus(true, true, default));
            Assert.False(next.AcceptsFocus(true, false, default));
            Assert.False(next.AcceptsFocus(false, true, default));
            Assert.False(next.AcceptsFocus(false, true, complete));
            Assert.False((next with { FocusState = "Unfocused" }).AcceptsFocus(true, true, complete));
            foreach (var navigation in new[] { false, true })
            {
                Assert.True(keyboard.AcceptsFocus(navigation, true, complete));
                Assert.False(keyboard.AcceptsFocus(navigation, true, default));
                Assert.False(keyboard.AcceptsFocus(navigation, true, clipped));
                Assert.False(keyboard.AcceptsFocus(navigation, false, complete));
            }
        });
        Test("程序激活按真实设备核对焦点，鼠标模式不计入键盘四边证据", () =>
        {
            var reading = new SettingsFocusReading(new(32, 32, 352, 64, 1), "host", "active", true, true, "target", "Pointer", 0)
                { Input = new("host", "island", true, false) };
            var complete = new SettingsFocusEdges(100, 100, 100, 100);
            Assert.True(reading.ActivationEvidence(true, true, default));
            Assert.False(reading.KeyboardEvidence(true, complete));
            Assert.False(reading.ActivationEvidence(false, true, complete));
            Assert.False(reading.ActivationEvidence(true, false, complete));
            Assert.False((reading with { Input = reading.Input with { IslandHasFocus = false } }).ActivationEvidence(true, true, complete));
            Assert.False((reading with { FocusState = "Unfocused" }).ActivationEvidence(true, true, complete));
            var keyboard = reading with { FocusState = "Keyboard" };
            foreach (var mouse in new[] { false, true })
            {
                Assert.True(keyboard.ActivationEvidence(mouse, true, complete));
                Assert.False(keyboard.ActivationEvidence(mouse, true, complete with { Right = 64 }));
                Assert.False(keyboard.ActivationEvidence(mouse, true, default));
            }
        });
        Test("切出后即使逻辑焦点没丢，也要等对照窗接键且材料结束过渡再累计四帧", () =>
        {
            const string pending = "requested=True/connected=True/Active/BaseAlt/active=False/contrast=False/theme=Dark";
            const string ready = "requested=True/connected=True/Fallback/BaseAlt/active=False/contrast=False/theme=Dark";
            var start = new SettingsFocusReading(new(733, 187, 1053, 219, 1), "witness", pending,
                true, true, "target", "Keyboard", 0) { Input = new("witness", "witness", false, false) };
            var end = start with { Backdrop = ready };
            Assert.False(start.Inactive(end, end.Bounds));
            Assert.False(start.Inactive(start, end.Bounds));
            Assert.True(end.Inactive(end, end.Bounds));
            var frames = new SettingsBackdropStability(null);
            var frame = new SettingsBackdropFrame(new(32, 32, 32), false, ready);
            foreach (var bad in new[]
            {
                start, end with { Foreground = "other" }, end with { Owner = "banner" }, end with { Activations = 1 },
                end with { FocusState = "Pointer" }, end with { Primary = false }, end with { Loaded = false },
                end with { Bounds = end.Bounds with { Top = 188 } }, end with { Input = end.Input with { IslandHasFocus = true } },
                end with { Input = end.Input with { Active = "host" } }, end with { Input = end.Input with { Keyboard = "other" } },
                end with { Backdrop = ready.Replace("active=False", "active=True") }, end with { Backdrop = "" },
                end with { Backdrop = ready + ",Active/BaseAlt/active=False/contrast=False/theme=Dark" }
            })
            {
                for (var i = 0; i < 3; i++) frames.Observe(frame);
                Assert.False(bad.Inactive(end, end.Bounds));
                Assert.False(bad.Inactive(bad, end.Bounds));
                frames.Observe(bad.Inactive(bad, end.Bounds) ? frame : null);
                Assert.Equal(0, frames.Stable);
            }
            for (var i = 0; i < 3; i++) frames.Observe(frame);
            frames.Observe(frame with { Color = new(32, 34, 32) });
            Assert.Equal(1, frames.Stable);
            for (var i = 0; i < 3; i++) frames.Observe(frame);
            Assert.False(frames.Ready);
            frames.Observe(frame);
            Assert.True(frames.Ready);
        });
        Test("未挂云母、实色与高对比回退也能建立失活对照", () =>
        {
            foreach (var state in new[]
            {
                "requested=False/connected=False/no-controller", "requested=True/connected=False/no-controller",
                "requested=True/connected=False/", "requested=False/connected=False/",
                "requested=True/connected=True/Fallback/BaseAlt/active=False/contrast=True/theme=Light"
            })
            {
                var point = new SettingsFocusReading(new(32, 32, 352, 64, 1), "witness", state,
                    true, true, "target", "Keyboard", 0) { Input = new("witness", "witness", false, true) };
                Assert.True(point.Inactive(point, point.Bounds));
            }
        });
        Test("切回宿主后云母仍在回退时不能拍摄，颜色或前台漂移仍须重新累计四帧", () =>
        {
            var expected = new SettingsBackdropFrame(new(19, 22, 27), true, "Active/BaseAlt/active=True");
            var stability = new SettingsBackdropStability(expected);
            foreach (var wrong in new[]
            {
                expected with { State = "Fallback/BaseAlt/active=True" }, expected with { Foreground = false },
                expected with { Color = new(19, 22, 29) }
            })
            {
                for (var index = 0; index < 3; index++) stability.Observe(expected);
                stability.Observe(wrong);
                Assert.False(stability.Ready);
                Assert.Equal(0, stability.Stable);
            }
            for (var index = 0; index < 4; index++) stability.Observe(expected);
            Assert.True(stability.Ready);
        });
        Test("焦点对照必须切出再切回且对照窗已隐藏，拒绝残窗、漏报、乱序和多次切换", () =>
        {
            Assert.True(SettingsFocusReading.CompletedSwitch([false, true], true));
            Assert.False(SettingsFocusReading.CompletedSwitch([false, true], false));
            Assert.False(SettingsFocusReading.CompletedSwitch([], true));
            Assert.False(SettingsFocusReading.CompletedSwitch([false], true));
            Assert.False(SettingsFocusReading.CompletedSwitch([true, false], true));
            Assert.False(SettingsFocusReading.CompletedSwitch([false, true, false, true], true));
        });
        Test("只有同一位置、同一前台且拍摄期间没有切出的焦点对照可采信", () =>
        {
            var reading = new SettingsFocusReading(new(32, 32, 352, 64, 1), "host", "active", true, true, "target", "Keyboard", 0);
            Assert.True(reading.Matches(reading, "host", "target"));
            var idle = reading with { FocusState = "Unfocused", Owner = "banner" };
            Assert.True(idle.Matches(idle, "host", "banner"));
            Assert.True(reading.Comparable(idle));
            var inactive = reading with { Foreground = "witness", Activations = 1 };
            Assert.True(inactive.Matches(inactive, "witness", "target"));
            Assert.False(inactive.Matches(inactive, "host", "target"));
            Assert.False(reading.Matches(reading with { Activations = 2 }, "host", "target"));
            Assert.False(reading.Matches(idle, "host", "target"));
            foreach (var bad in new[]
            {
                inactive, reading with { Primary = false }, reading with { Loaded = false },
                reading with { Backdrop = "inactive" }, reading with { Foreground = "other" },
                reading with { Bounds = reading.Bounds with { Left = 34 } },
                reading with { Bounds = reading.Bounds with { Scale = 1.5 } }
            })
            {
                Assert.False(reading.Comparable(bad));
                Assert.False(reading.Matches(bad, "host", "target"));
            }
        });
        foreach (var scale in new[] { 1d, 1.25, 1.5, 2 })
            Test($"焦点框只认四条实屏边，拒绝无变化、三边、整面、单条线和越界，缩放 {scale}", () =>
            {
                var bounds = new SettingsFocusBounds(36, 32, 196, 96, scale);
                const int width = 240, height = 144;
                var idle = new byte[width * height * 4];
                var active = new byte[idle.Length];
                SettingsFocusEdges Measure() => bounds.Measure(idle, active, width, height);
                void Line(int x, int y, int dx, int dy, int count, byte value = 255)
                {
                    for (var index = 0; index < count; index++)
                        active[((y + index * dy) * width + x + index * dx) * 4 + 2] = value;
                }
                var offset = (int)Math.Round(3 * scale);
                Assert.False(Measure().Visible);
                Line(36, 32 - offset, 1, 0, 160);
                Assert.False(Measure().Visible);
                Line(36, 96 + offset, 1, 0, 160);
                Line(36 - offset, 32, 0, 1, 64);
                Assert.False(Measure().Visible);
                Line(196 + offset, 32, 0, 1, 64, 47);
                Assert.False(Measure().Visible);
                Line(196 + offset, 32, 0, 1, 64, 48);
                Assert.Equal(new SettingsFocusEdges(100, 100, 100, 100), Measure());
                Assert.True(Measure().Visible);
                Assert.True(bounds.Measure(active, idle, width, height).Visible);
                for (var y = 32; y < 96; y++) Line(36, y, 1, 0, 160);
                Assert.False(Measure().Visible);
                Array.Fill(active, (byte)255);
                Assert.False(Measure().Visible);
                Assert.Throws<ArgumentException>(() => bounds.Measure(idle, [], width, height));
                Assert.Throws<ArgumentException>(() => bounds.Measure(idle, active, width, height - 1));
                Assert.Throws<ArgumentException>(() => (bounds with { Top = 0 }).Measure(idle, active, width, height));
                Assert.Throws<ArgumentException>(() => (bounds with { Scale = double.NaN }).Measure(idle, active, width, height));
            });
        Test("精简反向按实际交接时钟和实屏两端验中段，拒绝触底、迟到、错向和缺帧", () =>
        {
            static bool Check(double? first = 5, double? input = 7, double? turn = 50, int? collapsed = 181,
                int minimum = 225, (long At, int Top)[]? frames = null) =>
                SettingsRowsProbeExecution.IsReducedMidpoint(first, input, turn, collapsed, 536, 30,
                    frames ?? [(10, 536), (20, 476), (40, 278), (50, minimum), (60, 301), (70, 536)]);
            Assert.True(Check());
            Assert.True(Check(turn: 35, minimum: 278));
            Assert.True(Check(turn: 65, minimum: 196));
            Assert.False(Check(first: 0));
            Assert.False(Check(first: null));
            Assert.False(Check(input: 4));
            Assert.False(Check(input: 28));
            Assert.False(Check(input: double.NaN));
            Assert.False(Check(turn: null));
            Assert.False(Check(turn: double.NaN));
            Assert.False(Check(turn: 34.999));
            Assert.False(Check(turn: 65.001, minimum: 196));
            Assert.False(Check(turn: 98.0521, minimum: 181));
            Assert.False(Check(turn: 88.0068, minimum: 182));
            Assert.False(Check(minimum: 181));
            Assert.False(Check(minimum: 228));
            Assert.False(Check(collapsed: null));
            Assert.False(Check(collapsed: 536));
            Assert.False(Check(frames: []));
            Assert.False(Check(frames: [(10, 536), (20, 225), (40, 536)]));
            Assert.False(Check(frames: [(10, 536), (40, 225), (40, 536)]));
            Assert.False(Check(frames: [(10, 536), (40, 225), (50, 280), (60, 240), (70, 536)]));
            Assert.False(Check(frames: [(10, 536), (40, 225), (50, 420)]));
        });
        Test("从属行中途切换须重读实际时钟，拒绝旧合成、回退及错报的淡变轨道", () =>
        {
            var reduced = new SettingsRowsProbeExecution("Storyboard", null, 8, 0, 1, 100, 0, 2, 0, null, 2, 3, 4, 0);
            Assert.True(reduced.IsFadingIn(1, 5, true, 28, 79.9999));
            Assert.False(reduced.IsFadingIn(1, 5, true, 28, 80));
            Assert.False(reduced.IsFadingIn(1, 5, true, 62.409, 90.3254));
            Assert.False(reduced.IsFadingIn(1, 5, true, 27.9999, 32));
            Assert.False(reduced.IsFadingIn(1, 5, true, 40, 30));
            Assert.False(reduced.IsFadingIn(1, 5, true, 28, double.NaN));
            Assert.False(reduced.IsFadingIn(1, 5, false, 28, 32));
            Assert.False(reduced.IsFadingIn(5, 6, true, 28, 32));
            Assert.False(reduced.IsFadingIn(1, 3, true, 28, 32));
            foreach (var invalid in new[]
            {
                reduced with { AddedFromOpacity = .5 }, reduced with { LastEndedAt = 5 },
                reduced with { LastPath = "Composition", LastCompositionCount = 1 },
                reduced with { LastCompositionCount = 1 }, reduced with { LastPath = "Static" },
                reduced with { LastOpacityCount = 0 }, reduced with { LastOpacityCount = 2 },
                reduced with { LastTrackCount = 0 }, reduced with { LastGhostCount = 1 },
                reduced with { LastFallbackReason = "DeviceLost" }
            }) Assert.False(invalid.IsFadingIn(1, 5, true, 28, 32));
            var full = reduced with { LastDurationMs = 160 };
            Assert.True(full.IsFadingIn(1, 5, false, 28, 127.9999));
            Assert.False(full.IsFadingIn(1, 5, false, 28, 128));
        });
        Test("窗口置顶但系统未激活时仍读取真实颜色，只接收同状态连续四帧", () =>
        {
            var first = new SettingsBackdropFrame(new(0, 11, 31), false, "active=False");
            var sample = new SettingsBackdropStability(null);
            for (var i = 0; i < 4; i++) sample.Observe(first);
            Assert.True(sample.Ready);
            var next = new SettingsBackdropStability(first);
            foreach (var wrong in new SettingsBackdropFrame?[]
            {
                null, first with { Foreground = true }, first with { State = "active=True" }, first with { Color = new(32, 32, 32) }
            })
            {
                for (var i = 0; i < 3; i++) next.Observe(first);
                next.Observe(wrong);
                Assert.Equal(0, next.Stable);
                Assert.False(next.Ready);
            }
            Assert.Equal(1, next.Invalid);
            for (var i = 0; i < 4; i++) next.Observe(first with { Color = new(1, 10, 31) });
            Assert.True(next.Ready);
            var drift = new SettingsBackdropStability(null);
            for (var i = 0; i < 12; i++) drift.Observe(first with { Color = new(i, 11, 31) });
            Assert.False(drift.Ready);
        });
        Test("设置开关对照允许轻微抖动，但拒绝前后台底材切换、错误通道与截图越界", () =>
        {
            var pixels = new byte[760 * 760 * 4];
            for (var y = 135; y <= 143; y++)
            for (var x = 4; x <= 8; x++)
            {
                var index = (y * 760 + x) * 4;
                pixels[index] = 31;
                pixels[index + 1] = 11;
                pixels[index + 3] = 255;
            }
            var baseline = SettingsBackdropSample.Read(pixels, 760, 760);
            Assert.Equal(new SettingsBackdropSample(0, 11, 31), baseline);
            Assert.True(baseline.Matches(new(1, 10, 32)));
            Assert.False(baseline.Matches(new(32, 32, 32)));
            Assert.False(baseline.Matches(new(0, 13, 31)));
            Assert.Throws<ArgumentException>(() => SettingsBackdropSample.Read([0, 1, 2, 3], 1, 1));
            Assert.Throws<ArgumentException>(() => SettingsBackdropSample.Read(pixels, 1100, 760));
        });
        foreach (var system in new[] { false, true })
            foreach (var gpu in new[] { false, true })
                Test($"关闭期间已收起，再开立即插回同一行也须淡入，系统 {system} GPU {gpu}", () => With(fixture =>
                {
                    HomeMotion.SetExecution(reduced: false, gpu);
                    void Enabled(bool value)
                    {
                        if (system) Windows.UI.ViewManagement.UISettings.SetAnimationsEnabled(value);
                        else HomeMotion.ApplyPreference(value);
                    }
                    Enabled(false);
                    fixture.Section.Rows.Remove(fixture.Quality);
                    fixture.Layout();
                    fixture.AssertClean();
                    var layouts = fixture.LayoutReads;
                    Enabled(true);
                    fixture.Section.Rows.Insert(1, fixture.Quality);
                    Assert.Equal(layouts, fixture.LayoutReads, "恢复时不能强制额外的布局遍历");
                    var board = fixture.Start();
                    Storyboard.Advance(36);
                    Assert.Equal((double?)0, fixture.Motion.AddedFromOpacity, "静态期间移除过的行不应从旧缓存恢复");
                    Assert.Equal(1, fixture.Motion.LastOpacityCount);
                    Assert.Equal(1, board.Children.Count(track => track.Property == "Opacity"));
                    Assert.Equal(layouts + 1, fixture.LayoutReads);
                    fixture.Finish();
                    fixture.AssertClean();
                }));
        foreach (var gpu in new[] { false, true })
            foreach (var reduced in new[] { false, true })
                Test($"探针回执只记录实际执行，收展各自有序且可序列化，精简 {reduced} GPU {gpu}", () => With(fixture =>
                {
                    HomeMotion.SetExecution(reduced, gpu);
                    var start = System.Diagnostics.Stopwatch.GetTimestamp();
                    fixture.RemoveDependencies();
                    fixture.Start();
                    var running = SettingsRowsProbeExecution.Read(fixture.Motion);
                    var now = System.Diagnostics.Stopwatch.GetTimestamp();
                    Assert.Null(running.Validate(start, now, 2, false, true, reduced, interrupted: true));
                    Assert.NotNull(running.Validate(start, now, 2, false, true, reduced));
                    fixture.Finish();
                    var closing = SettingsRowsProbeExecution.Read(fixture.Motion);
                    var next = System.Diagnostics.Stopwatch.GetTimestamp();
                    Assert.Null(closing.Validate(start, next, 2, false, true, reduced));
                    fixture.RestoreDependencies();
                    fixture.Finish();
                    var opening = SettingsRowsProbeExecution.Read(fixture.Motion);
                    var end = System.Diagnostics.Stopwatch.GetTimestamp();
                    Assert.Null(opening.Validate(next, end, 2, true, true, reduced));
                    foreach (var invalid in new[]
                    {
                        opening with { LastPath = "Composition", LastCompositionCount = 2 },
                        opening with { LastPath = "Composition" }, opening with { LastCompositionCount = 1 },
                        opening with { LastOpacityCount = 1 }, opening with { LastOpacityCount = 3 }
                    }) Assert.NotNull(invalid.Validate(next, end, 2, true, true, reduced));
                    Assert.NotNull(opening.Validate(next, end, 2, true, true, !reduced));
                    Assert.NotNull(closing.Validate(next, end, 2, false, true, reduced));
                    Assert.NotNull((opening with { LastMovedSections = 0 }).Validate(next, end, 2, true, true, reduced));
                    Assert.NotNull((opening with { LastTrackCount = 1 }).Validate(next, end, 2, true, true, reduced));
                    Assert.NotNull((opening with { LastFallbackReason = "DeviceLost" }).Validate(next, end, 2, true, true, reduced));
                    using var evidence = JsonDocument.Parse(JsonSerializer.Serialize(opening));
                    var receipt = evidence.RootElement;
                    Assert.Equal(18, receipt.EnumerateObject().Count());
                    Assert.Equal(opening.LastPath, receipt.GetProperty("lastPath").GetString());
                    Assert.Equal(opening.LastTrackCount, receipt.GetProperty("lastTrackCount").GetInt32());
                    Assert.Equal(0, receipt.GetProperty("lastCompositionCount").GetInt32());
                    Assert.Equal(2, receipt.GetProperty("lastOpacityCount").GetInt32());
                    Assert.Equal(JsonValueKind.Null, receipt.GetProperty("lastFallbackReason").ValueKind);
                    Assert.Equal(opening.LastQueuedAt, receipt.GetProperty("lastQueuedAt").GetInt64());
                    Assert.Equal(opening.LastEndedAt, receipt.GetProperty("lastEndedAt").GetInt64());
                    fixture.AssertClean();
                }));
        foreach (var gpu in new[] { false, true })
        {
            Test($"关闭档不排队、不建副本、不启动合成，开启动画后保留 GPU 偏好 {gpu}", () => With(fixture =>
            {
                HomeMotion.SetExecution(reduced: false, gpu);
                HomeMotion.ApplyPreference(false);
                fixture.RemoveDependencies();
                fixture.Layout();
                Assert.Equal("Static", fixture.Motion.LastPath);
                Assert.Equal(0, fixture.Motion.LastTrackCount);
                Assert.Equal(0L, fixture.Motion.LastQueuedAt);
                Assert.Equal(0, fixture.List.DispatcherQueue.PendingCount);
                Assert.Equal(0, Storyboard.Begun.Count);
                Assert.Equal(0, fixture.Motion.LastOpacityCount);
                Assert.Equal(0, Popup.Created.Count);
                var disabled = SettingsRowsProbeExecution.Read(fixture.Motion);
                Assert.Null(disabled.Validate(1, 2, 2, false, false, false));
                Assert.NotNull((disabled with { LastQueuedAt = 1 }).Validate(1, 2, 2, false, false, false));
                Assert.NotNull((disabled with { LastOpacityCount = 1 }).Validate(1, 2, 2, false, false, false));
                Assert.NotNull((disabled with { LastCompositionCount = 1 }).Validate(1, 2, 2, false, false, false));
                fixture.AssertClean();
                HomeMotion.ApplyPreference(true);
                Assert.Equal(gpu, HomeMotion.GpuPreferenceEnabled);
            }));
            foreach (var reduced in new[] { false, true })
                Test($"同档几何和淡变轨道完整，精简 {reduced} GPU {gpu}", () => With(fixture =>
                {
                    HomeMotion.SetExecution(reduced, gpu);
                    var ms = reduced ? 100 : 160;
                    fixture.RemoveDependencies();
                    var closing = fixture.Start();
                    CheckRun(fixture, closing, ms, reduced ? 0 : 2);
                    Assert.Equal(reduced ? 0 : 2, fixture.Motion.LastGhostCount);
                    Assert.Equal(reduced ? 0 : 1, Popup.Created.Count);
                    Assert.Equal(reduced ? 3 : 6, fixture.Motion.LastTrackCount);
                    Storyboard.Advance(ms - 1);
                    Assert.True(fixture.Motion.IsAnimating);
                    Storyboard.Advance(1);
                    fixture.AssertClean();
                    Assert.True(fixture.Motion.LastEndedAt >= fixture.Motion.LastBeganAt);
                    fixture.RestoreDependencies();
                    var opening = fixture.Start();
                    CheckRun(fixture, opening, ms, 2);
                    Assert.Equal(5, fixture.Motion.LastTrackCount);
                    Assert.Equal(0d, fixture.Motion.AddedFromOpacity!.Value);
                    Storyboard.Advance(ms / 2);
                    Assert.Equal(202.25, fixture.Motion.VisibleHeight);
                    Storyboard.Advance(ms / 2);
                    fixture.AssertClean();
                }));
        }
        foreach (var gpu in new[] { false, true })
            Test($"收起、反向展开再收起，所有透明度轨道接续同一时钟，GPU {gpu}", () => With(fixture =>
            {
                HomeMotion.SetExecution(false, gpu);
                Storyboard.IndependentValuesRemainLocal = true;
                fixture.RemoveDependencies();
                fixture.Start();
                Storyboard.Advance(40);
                fixture.RestoreDependencies();
                var opening = fixture.Start();
                Assert.Equal(0.421875, fixture.Motion.RemovedAtReverseOpacity!.Value);
                Assert.Equal(0.421875, fixture.Motion.AddedFromOpacity!.Value);
                var fades = opening.Children.Where(t => t.Property == "Opacity").ToArray();
                Assert.Equal(2, fades.Length);
                Assert.True(fades.All(t => t.From == 0.421875 && t.To == 1));
                Assert.True(fades.Any(t => ReferenceEquals(t.Target, fixture.Visual(fixture.Quality).Target)));
                Storyboard.Advance(80);
                fixture.RemoveDependencies();
                var closing = fixture.Start();
                var copies = closing.Children.Where(t => t.Property == "Opacity").ToArray();
                Assert.Equal(2, copies.Length);
                Assert.True(copies.All(t => t.From == 0.927734375 && t.To == 0));
                fixture.Finish();
                fixture.AssertClean();
            }));
        foreach (var (stage, warnings, code) in new[]
        {
            ("Success", 0, 0),
            ("LayoutFailed", 1, unchecked((int)0x80004005)),
            ("StoryboardFailed", 1, new InvalidOperationException().HResult)
        })
            Test($"设置行 {stage} 只记录固定阶段和错误码，不泄露原始异常", () => With(fixture =>
            {
                HomeMotion.SetExecution(false, true);
                Storyboard.ThrowOnBegin = stage == "StoryboardFailed";
                if (stage == "LayoutFailed")
                    fixture.List.OnUpdateLayout = () => throw new COMException(CompositionTarget.DiagnosticMarker, code);
                var sink = new RingBufferLogSink();
                Log.UseSink(sink);
                try
                {
                    fixture.RemoveDependencies();
                    fixture.Finish();
                    fixture.AssertClean();
                }
                finally { Log.UseSink(NullLogSink.Instance); }
                var entries = sink.Snapshot();
                Assert.Equal(warnings, entries.Count);
                foreach (var entry in entries)
                {
                    Assert.False(entry.ToString().Contains(CompositionTarget.DiagnosticMarker, StringComparison.Ordinal), "日志含异常标记");
                    Assert.Null(entry.Detail);
                    Assert.Equal(LogLevel.Warn, entry.Level);
                    Assert.Equal("设置", entry.Category);
                    Assert.Contains(stage, entry.Message);
                    Assert.Contains($"0x{code:X8}", entry.Message);
                }
            }));
        foreach (var gpu in new[] { false, true })
        foreach (var complete in new[] { false, true })
        foreach (var disposed in new[] { false, true })
            Test($"设置行宿主断开仍清走副本、裁切和位移，GPU {gpu} 自然结束 {complete} 已释放 {disposed}", () => With(fixture =>
            {
                HomeMotion.SetExecution(false, gpu);
                fixture.RemoveDependencies();
                var board = fixture.Start();
                var posted = board.CapturePostedCompletion();
                Storyboard.Advance(40);
                board.StopFailure = disposed ? new ObjectDisposedException("anonymous") : new COMException("disconnected");
                if (complete) Storyboard.Advance(120);
                else HomeMotion.SetExecution(true, gpu);
                Assert.Equal(0, board.CompletionSubscriptionCount);
                Assert.True(fixture.Motion.LastEndedAt >= fixture.Motion.LastBeganAt);
                fixture.AssertClean();
                fixture.Layout();
                fixture.RestoreDependencies();
                fixture.Start();
                posted();
                Assert.True(fixture.Motion.IsAnimating);
                Assert.Equal("Storyboard", fixture.Motion.LastPath);
                fixture.Finish();
                fixture.AssertClean();
            }));
        foreach (var gpu in new[] { false, true })
        foreach (var reduced in new[] { false, true })
        foreach (var expand in new[] { false, true })
        foreach (var layout in new[] { false, true })
            Test($"设置行异常立即落定且下轮可重试，布局失败 {layout} 展开 {expand} 精简 {reduced} GPU {gpu}", () => With(fixture =>
            {
                HomeMotion.SetExecution(reduced, gpu);
                if (expand)
                {
                    fixture.RemoveDependencies();
                    fixture.Finish();
                }
                if (layout) fixture.List.OnUpdateLayout = () => throw new COMException(CompositionTarget.DiagnosticMarker);
                else Storyboard.ThrowOnBegin = true;
                if (expand) fixture.RestoreDependencies();
                else fixture.RemoveDependencies();
                fixture.Present();
                var failed = SettingsRowsProbeExecution.Read(fixture.Motion);
                Assert.Equal("Static", failed.LastPath);
                Assert.Equal(layout ? "LayoutFailed" : "StoryboardFailed", failed.LastFallbackReason);
                Assert.Equal(0, failed.LastTrackCount);
                Assert.Equal(0, failed.LastOpacityCount);
                Assert.Equal(0L, failed.LastBeganAt);
                Assert.True(failed.LastEndedAt >= failed.LastQueuedAt && failed.LastQueuedAt > 0);
                Assert.NotNull(failed.Validate(failed.LastQueuedAt, failed.LastEndedAt, 2, expand, true, reduced));
                Assert.Equal(gpu, HomeMotion.GpuPreferenceEnabled);
                Assert.Equal(reduced, HomeMotion.IsReduced);
                Assert.Equal(expand ? 4 : 2, fixture.Section.Rows.Count);
                fixture.AssertClean();
                Storyboard.ThrowOnBegin = false;
                fixture.List.OnUpdateLayout = fixture.Layout;
                fixture.Layout();
                if (expand) fixture.RemoveDependencies();
                else fixture.RestoreDependencies();
                var recovered = fixture.Start();
                CheckRun(fixture, recovered, reduced ? 100 : 160, expand && reduced ? 0 : 2);
                fixture.Finish();
                fixture.AssertClean();
            }));
    }

    private static void CheckRun(MotionFixture fixture, Storyboard board, int ms, int fades)
    {
        var motion = fixture.Motion;
        Assert.Equal("Storyboard", motion.LastPath);
        Assert.Null(motion.LastFallbackReason);
        Assert.Equal(ms, motion.LastDurationMs);
        Assert.Equal(fades, motion.LastOpacityCount);
        Assert.Equal(fades, board.Children.Count(track => track.Property == "Opacity"));
        Assert.Equal(board.Children.Count, motion.LastTrackCount);
        Assert.Equal(board.Children.Count, board.Children.Select(t => (t.Target, t.Property)).Distinct().Count());
        Assert.True(board.Children.All(track => track.Duration.TimeSpan.TotalMilliseconds == ms && !track.EnableDependentAnimation
            && track.EasingFunction is CubicEase { EasingMode: EasingMode.EaseOut }));
        Assert.True(motion.LastQueuedAt > 0 && motion.LastLayoutAt >= motion.LastQueuedAt && motion.LastBeganAt >= motion.LastLayoutAt);
        Assert.Equal(0L, motion.LastEndedAt);
    }
}
