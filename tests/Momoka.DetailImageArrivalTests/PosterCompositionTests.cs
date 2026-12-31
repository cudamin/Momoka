using System.Buffers.Binary;
using System.Diagnostics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Momoka.Shell.Media;
using Momoka.Shell.Views;
using Windows.Storage.Streams;
using Windows.UI.ViewManagement;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static partial class AnimatedPosterTests
{
    private static void RegisterComposition()
    {
        Test("合成条带逐行保留原像素和边缘，裁填与位图相同，按显式当前帧交接", () =>
        {
            ResetComposition();
            using var fixture = new Fixture(withArrival: false);
            fixture.Image.Resize(100, 200);
            var first = Enumerable.Range(1, 16).Select(x => (byte)x).ToArray();
            var second = Enumerable.Range(17, 16).Select(x => (byte)x).ToArray();
            using var layer = new PosterComposition(fixture.Image, 2, 2,
                [new(first, TimeSpan.FromMilliseconds(40)), new(second, TimeSpan.FromMilliseconds(40))]);
            var bytes = LoadedImageSurface.Created.Single().Bytes;
            Assert.Equal(118, bytes.Length);
            Assert.Equal(118, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(2)));
            Assert.Equal(-8, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(22)));
            Assert.True(bytes.AsSpan(54, 32).SequenceEqual(first[..8].Concat(first).Concat(first[8..]).ToArray()));
            Assert.True(bytes.AsSpan(86, 32).SequenceEqual(second[..8].Concat(second).Concat(second[8..]).ToArray()));
            layer.Start(0, Stopwatch.GetTimestamp() + Stopwatch.Frequency);
            var host = (ContainerVisual)ElementCompositionPreview.GetElementChildVisual(fixture.Image)!;
            Assert.Equal(new System.Numerics.Vector3(100, 100, 1), host.Scale);
            Assert.Equal(new System.Numerics.Vector3(-50, 0, 0), host.Offset);
            Assert.Equal(.5f, ((InsetClip)host.Clip!).LeftInset);
            layer.Show(1, Stopwatch.GetTimestamp() + Stopwatch.Frequency);
            Assert.Equal(1, layer.Position().Index);
            Assert.True(layer.Position().Remaining > TimeSpan.Zero);
            Assert.Equal(-5f, host.Children.Values.Single().Offset.Y);
            layer.Dispose();
            Assert.False(layer.Running);
            Assert.Null(ElementCompositionPreview.GetElementChildVisual(fixture.Image));
            CompositionReleased();
        });

        Test("合成只替代像素提交，沿用 UI 帧预约，导航当前帧与取消后帧序连续，释放幂等", () =>
        {
            using var fixture = Composing();
            var bitmap = fixture.Surface();
            var painted = fixture.Animation.PaintedFrames;
            fixture.Ui.Until(() => fixture.Animation.CompositionFrames >= 4 && CurrentFrame(fixture) == 0, "合成未推进到中间帧");
            Assert.Equal(painted, fixture.Animation.PaintedFrames);
            Assert.Equal(2, fixture.Animation.DecodedFrames);
            Assert.Equal(1, Microsoft.UI.Xaml.Media.CompositionTarget.Subscriptions, "仍需原 UI 帧预约，不能宣称已去除");
            var initial = fixture.Animation.FirstPaintedAt;
            var release = fixture.Animation.RetainFrame();
            Assert.Equal((byte)11, bitmap.PaintedPixels[^1]);
            Assert.Equal("WriteableBitmap", fixture.Animation.ActualPath);
            Assert.Equal("Navigation", fixture.Animation.CompositionEnd);
            var count = fixture.Animation.PaintedFrames;
            fixture.Ui.Until(() => fixture.Animation.PaintedFrames > count, "持有期间常规路径没有继续");
            Assert.Equal((byte)22, bitmap.PaintedPixels[^1]);
            Assert.Equal(1, fixture.Animation.CompositionStarts);
            release();
            release();
            fixture.Ui.Until(() => fixture.Animation.CompositionStarts == 2, "重复释放令后续合成永久禁用");
            Assert.Equal(initial, fixture.Animation.FirstPaintedAt);
            HomeMotion.SetAcceleration(false);
            Assert.Equal("WriteableBitmap", fixture.Animation.ActualPath);
            Assert.Equal(0, HomeMotion.AccelerationSubscriptions);
            Assert.Equal(2, fixture.Animation.CompositionStops);
            CompositionReleased();
        });

        Test("合成开关热切交还最后提交的中间帧，重新启用保留位图与首帧身份", () =>
        {
            using var fixture = Composing();
            var bitmap = fixture.Surface();
            fixture.Ui.Until(() => fixture.Animation.CompositionFrames >= 4 && CurrentFrame(fixture) == 0, "合成没有回到首个中间帧");
            var painted = fixture.Animation.PaintedFrames;
            var first = fixture.Animation.FirstPaintedAt;
            HomeMotion.SetAcceleration(false);
            Assert.Equal((byte)11, bitmap.PaintedPixels[^1]);
            Assert.Equal(painted + 1, fixture.Animation.PaintedFrames);
            Assert.Equal("Preference", fixture.Animation.CompositionEnd);
            Assert.Equal(16L, fixture.Animation.ReservedBytes);
            Assert.Equal(1, Microsoft.UI.Xaml.Media.CompositionTarget.Subscriptions);
            HomeMotion.SetAcceleration(true);
            fixture.Ui.Until(() => fixture.Animation.CompositionStarts == 2, "重新启用后没有恢复合成");
            Assert.True(ReferenceEquals(bitmap, fixture.Image.Source));
            Assert.Equal(1, CurrentFrame(fixture));
            Assert.Equal(first, fixture.Animation.FirstPaintedAt);
            Assert.Equal(2, fixture.Animation.DecodedFrames);
            fixture.OutOfView();
            Released(fixture);
            CompositionReleased();
        });

        Test("嵌套持帧分别释放且重复调用幂等，最后持有者归还后才恢复合成", () =>
        {
            using var fixture = Composing();
            var first = fixture.Animation.RetainFrame();
            var second = fixture.Animation.RetainFrame();
            first();
            first();
            var painted = fixture.Animation.PaintedFrames;
            fixture.Ui.Until(() => fixture.Animation.PaintedFrames >= painted + 3, "嵌套持帧时位图没有继续");
            Assert.Equal(1, fixture.Animation.CompositionStarts);
            Assert.Equal(0, HomeMotion.AccelerationSubscriptions);
            second();
            second();
            fixture.Ui.Until(() => fixture.Animation.CompositionStarts == 2, "最后持有者释放后没有恢复");
            fixture.OutOfView();
            Released(fixture);
            CompositionReleased();
        });

        Test("合成准备期间关闭会归还预算，迟到完成不挂回，重新开启能建立新层", () =>
        {
            ResetComposition();
            using var fixture = new Fixture(withArrival: false);
            HomeMotion.SetAcceleration(true);
            LoadedImageSurface.HoldLoading = true;
            AnimatedPngFrames.Decode = (_, _) => Task.FromResult<AnimatedPngFrames?>(Fixture.Frames with { IndependentFrames = true });
            fixture.Image.Source = fixture.Original();
            fixture.InView();
            var bitmap = fixture.Surface();
            fixture.Ui.Until(() => LoadedImageSurface.Created.Count == 1, "没有开始准备合成");
            var pending = LoadedImageSurface.Created.Single();
            HomeMotion.SetAcceleration(false);
            Assert.True(pending.Disposed);
            Assert.Equal(0, pending.Subscriptions);
            Assert.Equal(16L, fixture.Animation.ReservedBytes);
            Assert.Equal(0, fixture.Animation.CompositionStarts);
            Assert.Equal(0, fixture.Animation.CompositionStops);
            pending.Complete();
            fixture.Ui.Pump();
            Assert.Null(ElementCompositionPreview.GetElementChildVisual(fixture.Image));
            LoadedImageSurface.HoldLoading = false;
            HomeMotion.SetAcceleration(true);
            fixture.Ui.Until(() => fixture.Animation.CompositionStarts == 1, "重新启用没有建立新层");
            Assert.Equal(2, LoadedImageSurface.Created.Count);
            Assert.True(ReferenceEquals(bitmap, fixture.Image.Source));
            fixture.OutOfView();
            Released(fixture);
            CompositionReleased();
            ResetComposition(clear: false);
        });

        foreach (var (width, height, supported) in new[] { (4096, 1, true), (4097, 1, false), (1, 2046, true), (1, 2047, false) })
            Test($"合成条带纹理边界保留每帧两行保护像素，{width}×{height}", () =>
            {
                ResetComposition();
                using var fixture = new Fixture(withArrival: false);
                HomeMotion.SetAcceleration(true);
                var pixels = Enumerable.Repeat((byte)255, width * height * 4).ToArray();
                AnimatedPngFrames.Decode = (_, _) => Task.FromResult<AnimatedPngFrames?>(new(width, height, 0,
                    [new(pixels, TimeSpan.FromMilliseconds(40)), new(pixels, TimeSpan.FromMilliseconds(40))])
                { IndependentFrames = true });
                fixture.Image.Source = fixture.Original();
                fixture.InView();
                fixture.Ui.Until(() => supported ? fixture.Animation.CompositionStarts == 1 : fixture.Animation.CompositionFallback is not null, "纹理边界没有给出结果");
                Assert.Equal(supported ? "Composition" : "WriteableBitmap", fixture.Animation.ActualPath);
                Assert.Equal(supported ? null : "Unsupported", fixture.Animation.CompositionFallback);
                Assert.Equal(supported ? 1 : 0, LoadedImageSurface.Created.Count);
                fixture.OutOfView();
                Released(fixture);
                CompositionReleased();
            });

        foreach (var reason in new[] { "viewport", "unload", "parent", "minimize", "reduced", "off", "system", "source", "resize" })
            Test($"合成海报终止并归还图层、预算和订阅，{reason}", () =>
            {
                using var fixture = Composing();
                var original = fixture.Animation.OriginalSource;
                var bitmap = fixture.Surface();
                var stale = Microsoft.UI.Xaml.Media.CompositionTarget.CaptureTick();
                switch (reason)
                {
                    case "viewport": fixture.OutOfView(); break;
                    case "unload": fixture.Image.Unload(); break;
                    case "parent":
                        fixture.Image.Parent = new Microsoft.UI.Xaml.FrameworkElement();
                        fixture.Image.Load();
                        ((Microsoft.UI.Xaml.FrameworkElement)fixture.Image.Parent).Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
                        break;
                    case "minimize": fixture.Image.XamlRoot!.SetHostVisible(false); break;
                    case "reduced": HomeMotion.SetMotion(true, false); break;
                    case "off": HomeMotion.Change(false); break;
                    case "system":
                        foreach (var settings in UISettings.Created.ToArray()) settings.Change(false);
                        break;
                    case "source": fixture.Image.Source = new BitmapImage(); break;
                    case "resize": fixture.Image.Resize(0, 100); break;
                }
                fixture.Ui.Until(() => Microsoft.UI.Xaml.Media.CompositionTarget.Subscriptions == 0, "终止后仍预约帧");
                var paints = bitmap.PaintedPixels.Count;
                stale();
                fixture.Ui.Pump();
                Assert.Equal(paints, bitmap.PaintedPixels.Count);
                Assert.Equal(0, HomeMotion.AccelerationSubscriptions);
                Assert.Equal(0L, fixture.Animation.ReservedBytes);
                Assert.Null(ElementCompositionPreview.GetElementChildVisual(fixture.Image));
                if (reason != "source") Assert.True(ReferenceEquals(original, fixture.Image.Source));
                CompositionReleased();
            });

        foreach (var fault in new[] { "create", "subscribe", "load", "offset", "attach", "resize", "live-offset" })
            Test($"合成 {fault} 失败立即沿用同一位图，预算回收且不重复尝试", () =>
            {
                ResetComposition();
                using var fixture = new Fixture(withArrival: false);
                HomeMotion.SetAcceleration(true);
                AnimatedPngFrames.Decode = (_, _) => Task.FromResult<AnimatedPngFrames?>(Fixture.Frames with { IndependentFrames = true });
                LoadedImageSurface.RejectCreate = fault == "create";
                LoadedImageSurface.RejectSubscription = fault == "subscribe";
                LoadedImageSurface.FailLoading = fault == "load";
                Visual.RejectOffset = fault == "offset";
                ElementCompositionPreview.RejectChild = fault == "attach";
                fixture.Image.Source = fixture.Original();
                fixture.InView();
                var bitmap = fixture.Surface();
                if (fault is "resize" or "live-offset")
                {
                    fixture.Ui.Until(() => fixture.Animation.CompositionStarts > 0, "故障前未实际启动");
                    if (fault == "resize")
                    {
                        fixture.Image.Stretch = Stretch.Uniform;
                        fixture.Image.Resize(120, 100);
                    }
                    else Visual.RejectOffset = true;
                }
                fixture.Ui.Until(() => fixture.Animation.CompositionFallback is not null, "没有记录合成失败");
                Assert.Equal("WriteableBitmap", fixture.Animation.ActualPath);
                Assert.True(ReferenceEquals(bitmap, fixture.Image.Source));
                Assert.Equal(16L, fixture.Animation.ReservedBytes);
                Assert.Null(fixture.Animation.FallbackReason);
                Assert.Equal(0, HomeMotion.AccelerationSubscriptions);
                var attempts = InMemoryRandomAccessStream.Created.Count;
                var count = fixture.Animation.PaintedFrames;
                fixture.Ui.Until(() => fixture.Animation.PaintedFrames >= count + 3, "故障后常规路径未继续");
                Assert.Equal(attempts, InMemoryRandomAccessStream.Created.Count);
                CompositionReleased();
                ResetComposition(clear: false);
            });

        Test("合成准备期间离页会释放未完成表面，旧完成通知不挂回新图", () =>
        {
            ResetComposition();
            using var fixture = new Fixture(withArrival: false);
            HomeMotion.SetAcceleration(true);
            LoadedImageSurface.HoldLoading = true;
            AnimatedPngFrames.Decode = (_, _) => Task.FromResult<AnimatedPngFrames?>(Fixture.Frames with { IndependentFrames = true });
            fixture.Image.Source = fixture.Original();
            fixture.InView();
            fixture.Ui.Until(() => LoadedImageSurface.Created.Count == 1, "未开始准备");
            var pending = LoadedImageSurface.Created.Single();
            fixture.OutOfView();
            Assert.Equal(0, pending.Subscriptions);
            Assert.True(pending.Disposed);
            pending.Complete();
            fixture.Ui.Pump();
            Assert.Equal(0, fixture.Animation.CompositionStarts);
            Assert.Equal(0L, fixture.Animation.ReservedBytes);
            Assert.Equal(0, HomeMotion.AccelerationSubscriptions);
            CompositionReleased();
            ResetComposition(clear: false);
        });

        Test("合成释放某个原生资源失败仍关闭余下资源与加载订阅", () =>
        {
            using var fixture = Composing();
            CompositionObject.RejectDispose = value => value is ContainerVisual;
            LoadedImageSurface.RejectUnsubscription = true;
            fixture.OutOfView();
            Assert.Equal(0, HomeMotion.AccelerationSubscriptions);
            Assert.Equal(0L, fixture.Animation.ReservedBytes);
            CompositionReleased();
            ResetComposition(clear: false);
        });

        Test("其他功能持有的合成子层不能被海报占用或清除", () =>
        {
            ResetComposition();
            using var fixture = new Fixture(withArrival: false);
            var existing = new Visual();
            ElementCompositionPreview.SetElementChildVisual(fixture.Image, existing);
            using var layer = new PosterComposition(fixture.Image, 1, 1, Fixture.Frames.Frames.ToArray());
            try { layer.Start(0, 0); Assert.True(false); }
            catch (InvalidOperationException) { }
            layer.Dispose();
            Assert.True(ReferenceEquals(existing, ElementCompositionPreview.GetElementChildVisual(fixture.Image)));
            Assert.False(existing.Disposed);
            ElementCompositionPreview.SetElementChildVisual(fixture.Image, null);
            CompositionReleased();
        });
    }

    private static Fixture Composing()
    {
        ResetComposition();
        var fixture = new Fixture(withArrival: false);
        HomeMotion.SetAcceleration(true);
        AnimatedPngFrames.Decode = (_, _) => Task.FromResult<AnimatedPngFrames?>(Fixture.Frames with { IndependentFrames = true });
        fixture.Image.Source = fixture.Original();
        fixture.InView();
        fixture.Ui.Until(() => fixture.Animation.CompositionFrames >= 2, "合成未启动");
        return fixture;
    }

    private static int CurrentFrame(Fixture fixture) =>
        (int)(-((ContainerVisual)ElementCompositionPreview.GetElementChildVisual(fixture.Image)!).Children.Values.Single().Offset.Y - 1) / 3;

    private static void CompositionReleased()
    {
        Assert.True(LoadedImageSurface.Created.All(surface => surface.Disposed && surface.Subscriptions == 0));
        Assert.True(InMemoryRandomAccessStream.Created.All(stream => stream.Disposed));
        Assert.True(CompositionObject.Created.Where(value => value.GetType() != typeof(Visual)).All(value => value.Disposed));
    }

    private static void ResetComposition(bool clear = true)
    {
        LoadedImageSurface.RejectCreate = LoadedImageSurface.HoldLoading = LoadedImageSurface.FailLoading = false;
        LoadedImageSurface.RejectSubscription = LoadedImageSurface.RejectUnsubscription = false;
        Visual.RejectOffset = ElementCompositionPreview.RejectChild = false;
        CompositionObject.RejectDispose = null;
        if (!clear) return;
        LoadedImageSurface.Created.Clear();
        InMemoryRandomAccessStream.Created.Clear();
        CompositionObject.Created.Clear();
    }
}
