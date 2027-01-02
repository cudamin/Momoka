using System.Reflection;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Momoka.Diagnostics;
using Momoka.Shell.Media;
using Momoka.Shell.Views;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static partial class AnimatedPosterTests
{
    private sealed class BackdropClock : TimeProvider
    {
        internal long Now { get; set; } = 10_000;
        public override long TimestampFrequency => 1_000;
        public override long GetTimestamp() => Now;
    }

    private static void RegisterBitmap()
    {
        foreach (var replace in new[] { false, true })
            Test($"准备导航后首帧才解出，离树释放时恢复原图且尊重外部换图，换图={replace}", () =>
            {
                using var fixture = new Fixture(withArrival: false);
                var source = fixture.Original();
                var card = new PosterCard { Card = new CardItem { Poster = source } };
                var image = card.Poster;
                var gate = new TaskCompletionSource<AnimatedPngFrames?>();
                AnimatedPngFrames.Decode = (_, _) => gate.Task;
                image.Load();
                try
                {
                    image.Source = source;
                    image.SetViewport(new(0, 0, 100, 100));
                    var release = card.RetainConnectedPoster();
                    Assert.True(ReferenceEquals(source, image.Source));
                    gate.SetResult(Fixture.Frames);
                    fixture.Ui.Until(() => image.Source is WriteableBitmap, "准备后未收到首帧");
                    var bitmap = image.Source;
                    image.Unload();
                    Assert.True(ReferenceEquals(bitmap, image.Source));
                    var replacement = new WriteableBitmap(2, 2);
                    if (replace) image.Source = replacement;
                    release();
                    Released(fixture);
                    if (replace)
                    {
                        Assert.True(ReferenceEquals(replacement, image.Source));
                        return;
                    }
                    Assert.True(ReferenceEquals(source, image.Source), "缓存卡片没有恢复原图");
                    image.Load();
                    image.SetViewport(new(0, 0, 100, 100));
                    fixture.Ui.Until(() => card.PosterAnimation.PaintedFrames >= 2, "返回后未恢复播放");
                    Assert.False(ReferenceEquals(bitmap, image.Source));
                }
                finally { image.Unload(); }
                Released(fixture);
            });

        foreach (var (accelerated, detailFirst) in new[] { (false, false), (false, true), (true, false), (true, true) })
            Test($"原卡离树仍有 XamlRoot，不再改写交接帧或占用预算，返回能恢复，加速={accelerated}，详情先到={detailFirst}", () =>
            {
                ResetComposition();
                using var fixture = new Fixture(withArrival: false);
                var source = fixture.Original();
                var card = new PosterCard { Card = new CardItem { Poster = source } };
                var image = card.Poster;
                var motion = card.PosterAnimation;
                var root = new Grid();
                var page = new Grid { Parent = root };
                image.Parent = page;
                image.Load();
                image.XamlRoot!.Content = root;
                HomeMotion.SetAcceleration(accelerated);
                AnimatedPngFrames.Decode = (_, _) => Task.FromResult<AnimatedPngFrames?>(Fixture.Frames with { IndependentFrames = true });
                try
                {
                    image.Source = source;
                    image.SetViewport(new(0, 0, 100, 100));
                    fixture.Ui.Until(() => accelerated ? motion.CompositionFrames >= 3 : motion.PaintedFrames >= 4, "海报未进入循环");
                    var bitmap = (WriteableBitmap)image.Source!;
                    image.Unload(phantom: true);
                    Assert.True(ReferenceEquals(bitmap, image.Source) && motion.ReservedBytes > 0, "仍在原窗口内不应停播");
                    var release = card.RetainConnectedPoster();
                    var pixels = bitmap.PixelBuffer.Bytes.ToArray();
                    var painted = motion.PaintedFrames;
                    var stale = CompositionTarget.CaptureTick();
                    if (detailFirst)
                    {
                        motion.HandOffFrame(bitmap);
                        image.Resize(100, 100);
                        stale();
                        fixture.Ui.Pump();
                        Assert.Equal(0L, motion.ReservedBytes);
                        Assert.True(ReferenceEquals(bitmap, image.Source));
                    }
                    page.Parent = null;
                    image.Unload(phantom: true);
                    if (!detailFirst) motion.HandOffFrame(bitmap);
                    Assert.Equal(0L, motion.ReservedBytes);
                    Assert.True(ReferenceEquals(bitmap, image.Source), "平台截取来源之前不可闪回首图");
                    release();
                    release();
                    stale();
                    Released(fixture);
                    CompositionReleased();
                    Assert.Equal(0, image.XamlRoot.Subscriptions);
                    Assert.Equal(painted, motion.PaintedFrames);
                    Assert.True(ReferenceEquals(source, image.Source));
                    page.Parent = root;
                    image.Load();
                    image.SetViewport(new(0, 0, 100, 100));
                    fixture.Ui.Until(() => image.Source is WriteableBitmap && motion.PaintedFrames >= 2, "返回未恢复");
                    Assert.False(ReferenceEquals(bitmap, image.Source));
                    Assert.True(bitmap.PixelBuffer.Bytes.SequenceEqual(pixels));
                }
                finally { image.Unload(); }
                Released(fixture);
            });

        foreach (var state in new[] { "off", "reduced", "hidden", "solid", "missing", "hidden-button", "high-contrast", "active",
            "offscreen", "unloaded", "minimized", "replaced", "recycled", "resumed", "theme", "started", "new-target", "interrupted",
            "released", "device", "closed", "repaint", "cancel", "new-brush", "transparent", "phantom" })
            Test($"海报归还首图后仅更新可见播放键后方的静止遮罩，换卡换档与离屏撤销，状态 {state}", () =>
            {
                using var fixture = new Fixture(withArrival: false);
                var source = fixture.Original();
                var style = new AcrylicBrush { AlwaysUseFallback = state == "solid" };
                var button = new Button { Background = state == "high-contrast" ? new object() : style };
                if (state == "hidden-button") button.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
                var hover = new Grid { Opacity = state == "transparent" ? 0 : 1 };
                if (state == "hidden") hover.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
                var poster = new PosterCard
                {
                    Card = new CardItem { Poster = source },
                    PlayButton = button,
                    Hover = state == "missing" ? null : hover,
                    Motion = state == "active" ? new(new object()) : null
                };
                var clock = new BackdropClock();
                poster.BackdropClock = clock;
                var trace = new List<(string Step, double Value)>();
                poster.BackdropTrace = (step, value) => trace.Add((step, value));
                var shade = poster.HoverShade;
                shade.Opacity = .78;
                var previous = shade.Opacity;
                var image = poster.Poster;
                image.Load();
                try
                {
                    image.Source = source;
                    image.SetViewport(new(0, 0, 100, 100));
                    fixture.Ui.Until(() => poster.PosterAnimation.PaintedFrames >= 3, "未播放到第三帧");
                    if (state == "off") HomeMotion.Change(false);
                    else HomeMotion.SetMotion(true, false);
                    image.Resize(99, 100);
                    fixture.Ui.Pump();
                    Assert.True(ReferenceEquals(source, image.Source));
                    Assert.Equal(0L, poster.PosterAnimation.ReservedBytes);
                    Assert.Equal("Static", poster.PosterAnimation.ActualPath);
                    Assert.Equal(1, shade.Values.Count);
                    CompositionTarget.Tick();
                    Assert.Equal(1, shade.Values.Count);
                    if (state == "offscreen") image.SetViewport(new(101, 0, 100, 100));
                    if (state == "unloaded") image.Unload();
                    if (state == "minimized") image.XamlRoot!.SetHostVisible(false);
                    if (state == "replaced") image.Source = new BitmapImage();
                    if (state == "recycled") poster.Card = new CardItem { Poster = source };
                    if (state == "resumed") HomeMotion.SetMotion(false, true);
                    if (state == "theme") button.Background = new object();
                    if (state == "new-brush") button.Background = new AcrylicBrush();
                    if (state == "phantom") image.Unload(phantom: true);
                    var stale = CompositionTarget.CaptureTick();
                    if (state == "repaint") poster.RefreshPlayBackdrop();
                    if (state == "cancel") poster.CancelPlayBackdrop();
                    if (state == "started") poster.Motion = new(new object());
                    if (state == "new-target") shade.Opacity = 0;
                    var eligible = state is "off" or "reduced" or "interrupted" or "released" or "closed" or "device" or "phantom" or "repaint";
                    const string canary = "play-background-canary-a42";
                    if (state == "closed") shade.WriteFailure = new ObjectDisposedException(canary);
                    var log = new RingBufferLogSink();
                    Log.UseSink(log);
                    try
                    {
                        if (state is "repaint" or "cancel")
                        {
                            stale();
                            stale();
                            Assert.Equal(1, shade.Values.Count);
                            Assert.Equal(state == "repaint" ? 1 : 0, CompositionTarget.Subscriptions);
                        }
                        if (state == "repaint") CompositionTarget.Tick();
                        clock.Now += 47;
                        CompositionTarget.Tick();
                        Assert.Equal(state == "new-target" ? 2 : 1, shade.Values.Count);
                        Assert.False(trace.Any(t => t.Step == "Applied"));
                        clock.Now++;
                        CompositionTarget.Tick();
                        if (eligible && state != "closed")
                        {
                            Assert.Equal(2, shade.Values.Count);
                            Assert.True(shade.Opacity < previous && previous - shade.Opacity < .001);
                            clock.Now += 17;
                            CompositionTarget.Tick();
                            Assert.Equal(2, shade.Values.Count);
                            Assert.False(trace.Any(t => t.Step == "Restored"));
                            if (state == "device") shade.WriteFailure = new System.Runtime.InteropServices.COMException(canary, unchecked((int)0x887A0005));
                            if (state == "interrupted") shade.Opacity = 0;
                            if (state == "released") image.Unload();
                        }
                        clock.Now++;
                        CompositionTarget.Tick();
                        CompositionTarget.Tick();
                        if (state != "resumed") stale();
                    }
                    finally { Log.UseSink(NullLogSink.Instance); }
                    if (shade.WriteFailure is { } error)
                    {
                        var entry = log.Snapshot().Single();
                        Assert.Null(entry.Detail);
                        Assert.False(entry.Message.Contains(canary, StringComparison.Ordinal));
                        Assert.True(entry.Message.Contains($"0x{error.HResult:X8}", StringComparison.Ordinal));
                    }
                    else
                    {
                        Assert.False(log.Snapshot().Any());
                        Assert.Equal(state is "new-target" or "interrupted" ? 0 : previous, shade.Opacity);
                        Assert.Equal(eligible ? 3 : state == "new-target" ? 2 : 1, shade.Values.Count);
                    }
                    Assert.True(trace.Take(3).Select(t => t.Step).SequenceEqual(new[] { "Preference", "Stop", "SourceReturned" }));
                    Assert.Equal(1d, trace[1].Value);
                    Assert.Equal(eligible && state != "closed" ? 1 : 0, trace.Count(t => t.Step == "Applied"));
                    if (state is "off" or "reduced")
                    {
                        Assert.True(trace.Select(t => t.Step).Where(t => t != "Stop").SequenceEqual(
                            new[] { "Preference", "SourceReturned", "Queued", "First", "Applied", "Restored", "End" }));
                        Assert.Equal(previous, trace.Single(t => t.Step == "Restored").Value);
                    }
                    if (state == "started") Assert.True(trace.Any(t => t.Step == "Rejected.Motion"));
                    if (state == "device") Assert.True(trace.Any(t => t.Step == "RestoreError"));
                    if (state == "closed") Assert.True(trace.Any(t => t.Step == "ApplyError"));
                    if (state == "cancel") Assert.True(trace.Any(t => t.Step == "Cancel.Manual"));
                    if (state == "resumed") Assert.True(trace.Any(t => t.Step == "Cancel.Resume"));
                    if (state == "missing") Assert.Null(poster.Hover);
                    if (state is not ("theme" or "high-contrast" or "new-brush")) Assert.True(ReferenceEquals(button.Background, style));
                    if (state != "resumed") Assert.Equal(0, CompositionTarget.Subscriptions);
                }
                finally { image.Unload(); }
                Released(fixture);
            });

        foreach (var stage in new[] { "add-before", "add-after", "remove-after", "remove-before", "blocked" })
            Test($"海报换档刷新播放键时 {stage} 仍归还遮罩，旧回调无效且下一轮不叠加", () =>
            {
                using var fixture = new Fixture(withArrival: false);
                AnimatedPngFrames.Decode = (_, _) => Task.FromResult<AnimatedPngFrames?>(Fixture.Frames with { Plays = 1 });
                var source = fixture.Original();
                var clock = new BackdropClock();
                var poster = new PosterCard
                {
                    Card = new CardItem { Poster = source },
                    Hover = new Grid(),
                    BackdropClock = clock,
                    PlayButton = new Button { Background = new AcrylicBrush() }
                };
                var shade = poster.HoverShade;
                shade.Opacity = .78;
                var image = poster.Poster;
                image.Load();
                var log = new RingBufferLogSink();
                var adding = stage.StartsWith("add-", StringComparison.Ordinal);
                var remaining = stage == "blocked" ? 2 : 1;
                var attempts = 0;
                var notified = 0;
                void Next() => notified++;
                const string canary = "backdrop-registration-canary";
                Exception error = adding ? new InvalidOperationException(canary)
                    : new System.Runtime.InteropServices.COMException(canary, unchecked((int)0x887A0005));
                try
                {
                    image.Source = source;
                    image.SetViewport(new(0, 0, 100, 100));
                    fixture.Ui.Until(() => poster.PosterAnimation.PaintedFrames == 2, "有限动图未结束");
                    Assert.Equal(0, CompositionTarget.Subscriptions);
                    HomeMotion.LevelChanged += Next;
                    Log.UseSink(log);
                    CompositionTarget.Registration = step =>
                    {
                        if (step == "add-before") attempts++;
                        if (step != (stage == "blocked" ? "remove-before" : stage) || remaining == 0) return;
                        remaining--;
                        throw error;
                    };
                    HomeMotion.Change(false);
                    Assert.Equal(1, notified);
                    Assert.True(ReferenceEquals(source, image.Source));
                    Assert.Equal(0L, poster.PosterAnimation.ReservedBytes);
                    var stale = CompositionTarget.CaptureTick();
                    if (!adding)
                    {
                        CompositionTarget.Tick();
                        clock.Now += 48;
                        CompositionTarget.Tick();
                        Assert.True(shade.Opacity < .78);
                        clock.Now += 18;
                        if (stage == "blocked") poster.CancelPlayBackdrop();
                        else CompositionTarget.Tick();
                    }
                    Assert.Equal(.78, shade.Opacity);
                    if (stage == "blocked")
                    {
                        poster.RefreshPlayBackdrop();
                        Assert.Equal(1, CompositionTarget.Subscriptions);
                    }
                    Assert.Equal(1, attempts);
                    Assert.Equal(0, remaining);
                    Assert.Equal(stage == "blocked" ? 2 : 1, log.Snapshot().Count);
                    foreach (var entry in log.Snapshot())
                    {
                        Assert.Null(entry.Detail);
                        Assert.DoesNotContain(canary, entry.Message);
                        Assert.Contains(adding ? "注册" : "退订", entry.Message);
                        Assert.Contains($"0x{error.HResult:X8}", entry.Message);
                    }
                    poster.RefreshPlayBackdrop();
                    Assert.Equal(2, attempts);
                    Assert.Equal(1, CompositionTarget.Subscriptions);
                    clock.Now += 48;
                    stale();
                    CompositionTarget.Tick();
                    Assert.Equal(.78, shade.Opacity);
                    CompositionTarget.Tick();
                    Assert.True(shade.Opacity < .78);
                    poster.CancelPlayBackdrop();
                    Assert.Equal(.78, shade.Opacity);
                    Assert.Equal(0, CompositionTarget.Subscriptions);
                }
                catch
                {
                    CompositionTarget.ResetAfterFailure();
                    throw;
                }
                finally
                {
                    CompositionTarget.Registration = null;
                    HomeMotion.LevelChanged -= Next;
                    Log.UseSink(NullLogSink.Instance);
                    image.Unload();
                }
                Released(fixture);
            });

        foreach (var gpu in new[] { false, true })
            Test($"APNG 连续播放与取消详情交接保留同一位图、帧序和时钟，GPU={gpu}", () =>
            {
                using var fixture = new Fixture(withArrival: false);
                HomeMotion.SetMotion(false, gpu);
                var source = fixture.Original();
                var poster = new PosterCard { Card = new CardItem { Poster = source } };
                var opens = 0;
                AnimatedPngFrames.Decode = (_, _) => { opens++; return Task.FromResult<AnimatedPngFrames?>(Fixture.Frames); };
                poster.Poster.Load();
                try
                {
                    poster.Poster.Source = source;
                    poster.Poster.SetViewport(new(0, 0, 100, 100));
                    var motion = poster.PosterAnimation;
                    fixture.Ui.Until(() => motion.PaintedFrames >= 6 || motion.ActualPath != "WriteableBitmap", "未连续播放三轮");
                    Assert.Equal("WriteableBitmap", motion.ActualPath);
                    var bitmap = (WriteableBitmap)poster.Poster.Source!;
                    Assert.True(bitmap.PaintedPixels.Take(6).SequenceEqual(new byte[] { 11, 22, 11, 22, 11, 22 }));
                    Assert.Equal(16L, motion.ReservedBytes);
                    var started = motion.FirstPaintedAt;
                    var cancel = poster.RetainConnectedPoster();
                    Assert.Equal(byte.MaxValue, bitmap.PixelBuffer.Bytes[3]);
                    cancel();
                    HomeMotion.SetMotion(false, !gpu);
                    Assert.True(ReferenceEquals(bitmap, poster.Poster.Source));
                    Assert.Equal(started, motion.FirstPaintedAt);
                    Assert.Equal(1, opens);
                    var count = motion.PaintedFrames;
                    fixture.Ui.Until(() => motion.PaintedFrames > count, "热切后停在旧图");
                    var release = poster.RetainConnectedPoster();
                    poster.Card.Poster = null;
                    poster.Poster.Source = null;
                    Assert.True(ReferenceEquals(bitmap, poster.Poster.Source));
                    Assert.Equal(byte.MaxValue, bitmap.PixelBuffer.Bytes[3]);
                    release();
                    Assert.Null(poster.Poster.Source);
                    Assert.Equal(1, opens);
                }
                finally { poster.Poster.Unload(); }
                Released(fixture);
            });

        foreach (var stage in new[] { "open", "read", "exception" })
            Test($"APNG {stage} 失败只退静图一次，换来源或重新开启动画后恢复", () =>
            {
                using var fixture = new Fixture(withArrival: false);
                var opens = 0;
                AnimatedPngFrames.Decode = (_, _) =>
                {
                    opens++;
                    return stage switch
                    {
                        "open" => Task.FromResult<AnimatedPngFrames?>(null),
                        "read" => Task.FromResult<AnimatedPngFrames?>(Fixture.Frames with
                        {
                            Read = (_, _) => Task.FromResult<AnimatedPngFrame?>(null)
                        }),
                        _ => throw new InvalidOperationException("anonymous-decode-failure")
                    };
                };
                var original = fixture.Original();
                fixture.Image.Source = original;
                fixture.InView();
                for (var i = 0; i < 3; i++)
                {
                    fixture.Image.Resize(100 + i, 100);
                    fixture.InView();
                    HomeMotion.SetMotion(false, i % 2 == 0);
                }
                Assert.Equal(1, opens);
                Assert.True(ReferenceEquals(original, fixture.Image.Source));
                Assert.Equal("FrameFailed", fixture.Animation.FallbackReason);
                Assert.Equal("Static", fixture.Animation.ActualPath);
                Assert.Equal(0L, fixture.Animation.ReservedBytes);
                Assert.Equal(0, CompositionTarget.Subscriptions);
                AnimatedPngFrames.Decode = (_, _) => Task.FromResult<AnimatedPngFrames?>(Fixture.Frames);
                if (stage == "open") fixture.Image.Source = fixture.Original(3);
                else
                {
                    HomeMotion.SetMotion(true, true);
                    HomeMotion.SetMotion(false, true);
                }
                _ = fixture.Surface();
                Assert.Null(fixture.Animation.FallbackReason);
                fixture.OutOfView();
                Released(fixture);
            });

        foreach (var closed in new[] { true, false })
            Test($"APNG 恢复原图时{(closed ? "控件失效" : "原生设备失效")}仍通知其他卡片并释放预算，日志无原异常", () =>
            {
                using var fixture = new Fixture(withArrival: false);
                AnimatedPngFrames.Decode = (_, _) => Task.FromResult<AnimatedPngFrames?>(Fixture.Frames with { Plays = 1 });
                fixture.Image.Source = fixture.Original();
                fixture.InView();
                var last = fixture.Surface();
                fixture.Ui.Until(() => last.PaintedPixels.Count == 2, "有限动图未完成");
                HomeMotion.SetMotion(false, true);
                Assert.True(ReferenceEquals(last, fixture.Image.Source));
                Assert.Equal((byte)22, last.PaintedPixels[^1]);
                Assert.Equal(16L, fixture.Animation.ReservedBytes);
                Exception error = closed ? new ObjectDisposedException("poster-canary-3578")
                    : new System.Runtime.InteropServices.COMException("poster-canary-3578", unchecked((int)0x887A0005));
                var token = fixture.Image.RegisterPropertyChangedCallback(Image.SourceProperty, (_, _) => throw error);
                var calls = 0;
                void Next() => calls++;
                HomeMotion.LevelChanged += Next;
                var log = new RingBufferLogSink();
                Log.UseSink(log);
                try { HomeMotion.Change(false); }
                finally
                {
                    Log.UseSink(NullLogSink.Instance);
                    fixture.Image.UnregisterPropertyChangedCallback(Image.SourceProperty, token);
                    HomeMotion.LevelChanged -= Next;
                }
                Assert.Equal(1, calls);
                var entry = log.Snapshot().Single();
                Assert.Null(entry.Detail);
                Assert.False(entry.Message.Contains("poster-canary-3578", StringComparison.Ordinal));
                Assert.True(entry.Message.Contains($"0x{error.HResult:X8}", StringComparison.Ordinal));
                fixture.OutOfView();
                Released(fixture);
                HomeMotion.Change(true);
                fixture.InView();
                Assert.False(ReferenceEquals(last, fixture.Surface()));
            });

    }

    private static void RegisterClockFailures()
    {
        foreach (var stage in new[] { "remove-after", "cancel", "remove-before", "blocked", "add-after", "add-before" })
            Test($"APNG 帧时钟故障 {stage} 不遗留等待、不截断同帧其他卡片、不叠加回调且可恢复", () =>
            {
                using var fixture = new Fixture(withArrival: false);
                AnimatedPngFrames.Decode = (_, _) => Task.FromResult<AnimatedPngFrames?>(Fixture.Frames with { Plays = 1 });
                const string canary = "frame-clock-canary";
                var adding = stage.StartsWith("add-", StringComparison.Ordinal);
                var fault = stage is "cancel" or "blocked" ? "remove-before" : stage;
                var remaining = stage == "blocked" ? 2 : 1;
                var attempts = 0;
                var clock = typeof(AnimatedPoster).GetNestedType("FrameClock", BindingFlags.NonPublic)!;
                var waiting = (System.Collections.ICollection)clock.GetField("Waiting", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
                Exception error = stage == "cancel" ? new ObjectDisposedException(canary)
                    : new System.Runtime.InteropServices.COMException(canary, unchecked((int)0x887A0005));
                var original = fixture.Original();
                var peer = new Image();
                peer.Load();
                var other = new AnimatedPoster(peer);
                var log = new RingBufferLogSink();
                Log.UseSink(log);
                CompositionTarget.Registration = step =>
                {
                    if (step == "add-before") attempts++;
                    if (step != fault || remaining == 0) return;
                    remaining--;
                    throw error;
                };
                try
                {
                    fixture.Image.Source = original;
                    fixture.InView();
                    var stale = CompositionTarget.CaptureTick();
                    if (adding)
                    {
                        Assert.True(ReferenceEquals(original, fixture.Image.Source));
                        Assert.Equal("FrameFailed", fixture.Animation.FallbackReason);
                        Assert.Equal(0L, fixture.Animation.ReservedBytes);
                        Assert.Equal(0, CompositionTarget.Subscriptions);
                        fixture.InView();
                    }
                    else if (stage == "cancel")
                    {
                        fixture.OutOfView();
                        fixture.Ui.Pump();
                        Assert.True(ReferenceEquals(original, fixture.Image.Source));
                        Assert.Null(fixture.Animation.FallbackReason);
                    }
                    else
                    {
                        peer.Source = fixture.Original(3);
                        peer.SetViewport(new(0, 0, 100, 100));
                        Assert.Equal(1, CompositionTarget.Subscriptions);
                        Thread.Sleep(60); // 两张图的 40ms 截止均已过，手动触发同一次回调。
                        CompositionTarget.Tick();
                        fixture.Ui.Pump();
                        Assert.Equal(2, fixture.Animation.PaintedFrames);
                        Assert.Equal(2, other.PaintedFrames);
                    }
                    Assert.Equal(0, waiting.Count);
                    Assert.Equal(1, attempts);
                    if (stage == "blocked")
                    {
                        peer.Source = fixture.Original(4);
                        Assert.Equal("FrameFailed", other.FallbackReason);
                        Assert.Equal(1, attempts);
                        Assert.Equal(1, CompositionTarget.Subscriptions);
                    }
                    Assert.Equal(0, remaining);
                    peer.Source = fixture.Original(5);
                    peer.SetViewport(new(0, 0, 100, 100));
                    Assert.Equal(2, attempts);
                    Assert.Equal(1, CompositionTarget.Subscriptions);
                    Thread.Sleep(60);
                    stale();
                    fixture.Ui.Pump();
                    Assert.Equal(1, other.PaintedFrames);
                    CompositionTarget.Tick();
                    fixture.Ui.Pump();
                    Assert.Equal(2, other.PaintedFrames);
                    Assert.Null(other.FallbackReason);
                    Assert.Equal(0, waiting.Count);
                    Assert.Equal(0, CompositionTarget.Subscriptions);
                    Assert.Equal(stage == "blocked" ? 2 : 1, log.Snapshot().Count);
                    foreach (var entry in log.Snapshot())
                    {
                        Assert.Null(entry.Detail);
                        Assert.DoesNotContain(canary, entry.Message);
                        Assert.Contains(adding ? "注册" : "退订", entry.Message);
                        Assert.Contains($"0x{error.HResult:X8}", entry.Message);
                    }
                }
                finally
                {
                    CompositionTarget.Registration = null;
                    Log.UseSink(NullLogSink.Instance);
                    peer.Unload();
                    fixture.OutOfView();
                }
                Released(fixture);
            });
    }

    private static void Released(Fixture fixture)
    {
        const BindingFlags shared = BindingFlags.NonPublic | BindingFlags.Static;
        static int Slots(string name) => ((SemaphoreSlim)typeof(AnimatedPoster).GetField(name, shared)!.GetValue(null)!).CurrentCount;
        var budget = typeof(AnimatedPoster).GetField("CardSurfaces", shared)!.GetValue(null)!;
        var used = typeof(AnimationSurfaceBudget).GetField("_used", BindingFlags.NonPublic | BindingFlags.Instance)!;
        fixture.Ui.Until(() => Slots("ActiveSlots") == 24 && Slots("DecodeSlots") == 2 && (long)used.GetValue(budget)! == 0
            && CompositionTarget.Subscriptions == 0, "离屏未归还表面、时钟或槽位");
        Assert.Equal(0, HomeMotion.Subscriptions);
    }
}
