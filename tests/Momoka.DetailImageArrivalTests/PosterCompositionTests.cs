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
        RegisterSixFrameComposition();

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
            fixture.Ui.Until(() => fixture.Animation.CompositionFrames >= 4 && CurrentFrame(fixture) == 0, "合成未回到首帧");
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

        Test("合成开关热切交还循环后的首帧，重新启用保留位图与首帧身份", () =>
        {
            using var fixture = Composing();
            var bitmap = fixture.Surface();
            fixture.Ui.Until(() => fixture.Animation.CompositionFrames >= 4 && CurrentFrame(fixture) == 0, "合成没有回到首帧");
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

    private static void RegisterSixFrameComposition()
    {
        const int width = 160, height = 240, count = 6;
        const long bitmapBytes = 4L * width * height * (count + 1);
        const long layerBytes = 4L * (54 + 4 * width * (height + 2) * count);

        Test("六帧海报换到折叠祖先，重挂通知到达前也不能再提交位移", () =>
        {
            ResetComposition();
            using var fixture = new Fixture(withArrival: false);
            var container = new Microsoft.UI.Xaml.FrameworkElement { Parent = new Microsoft.UI.Xaml.FrameworkElement() };
            fixture.Image.Parent = container;
            _ = Start(fixture);
            fixture.Ui.Until(() => fixture.Animation.CompositionFrames >= 4, "合成没有到达第三帧");
            var count = fixture.Animation.CompositionFrames;
            var original = fixture.Animation.OriginalSource;
            // 父链已换，旧 Loaded、Unloaded 和视口通知尚未送达。旧订阅仍指向可见祖先。
            container.Parent = new Microsoft.UI.Xaml.FrameworkElement { Visibility = Microsoft.UI.Xaml.Visibility.Collapsed };
            fixture.Ui.Until(() => fixture.Animation.ReservedBytes == 0 || fixture.Animation.CompositionFrames != count,
                "换父层后没有处理到期的帧");
            Assert.Equal(count, fixture.Animation.CompositionFrames);
            Assert.Equal(0L, fixture.Animation.ReservedBytes);
            Assert.True(ReferenceEquals(original, fixture.Image.Source));
            Assert.Null(ElementCompositionPreview.GetElementChildVisual(fixture.Image));
            Assert.Equal(0, Microsoft.UI.Xaml.Media.CompositionTarget.Subscriptions);
            CompositionReleased();
        });

        foreach (var action in new[] { "Preference", "Navigation", "Rejected" })
            Test($"六帧海报缩放后从第三帧交接，逐像素核对原帧和后续帧，{action}", () =>
            {
                ResetComposition();
                using var fixture = new Fixture(withArrival: false);
                var frames = Start(fixture);
                var bitmap = fixture.Surface();
                var animation = fixture.Animation;
                var first = animation.FirstPaintedAt;
                // 首轮末帧建层，此后依次提交第 1、2、3 帧。底图仍是第 6 帧，误用它也要报错。
                fixture.Ui.Until(() => animation.CompositionFrames >= 4, "没有提交第三帧");
                Assert.True(bitmap.PixelBuffer.Bytes.SequenceEqual(frames[5].Pixels));
                var host = CheckStrip(2);
                var clip = (InsetClip)host.Clip!;
                fixture.Image.Resize(160, 120);
                Assert.Equal((0f, 0f, 60f, 60f), (clip.LeftInset, clip.RightInset, clip.TopInset, clip.BottomInset));
                fixture.Image.Resize(80, 240);
                Assert.Equal((40f, 40f, 0f, 0f), (clip.LeftInset, clip.RightInset, clip.TopInset, clip.BottomInset));
                Assert.True(ReferenceEquals(host, CheckStrip(2)));
                var paints = bitmap.PaintedPixels.Count;
                Action? release = null;
                if (action == "Rejected")
                {
                    Visual.RejectOffset = true;
                    try { fixture.Ui.Until(() => animation.CompositionFallback is not null, "位移失败未回退"); }
                    finally { Visual.RejectOffset = false; }
                }
                else
                {
                    if (action == "Navigation") release = animation.RetainFrame();
                    else HomeMotion.SetAcceleration(false);
                    Assert.Equal(paints + 1, bitmap.PaintedPixels.Count);
                    Assert.True(bitmap.PixelBuffer.Bytes.SequenceEqual(frames[2].Pixels));
                    fixture.Ui.Until(() => bitmap.PaintedPixels.Count >= paints + 2, "交接后位图未更新");
                }
                Assert.Equal(action, animation.CompositionEnd);
                Assert.Equal("WriteableBitmap", animation.ActualPath);
                Assert.Null(animation.FallbackReason);
                Assert.Null(ElementCompositionPreview.GetElementChildVisual(fixture.Image));
                Assert.Equal(bitmapBytes, animation.ReservedBytes);
                Assert.True(bitmap.PixelBuffer.Bytes.SequenceEqual(frames[3].Pixels));
                Assert.Equal(paints + (action == "Rejected" ? 1 : 2), bitmap.PaintedPixels.Count);
                if (action == "Preference") HomeMotion.SetAcceleration(true);
                release?.Invoke();
                fixture.Ui.Until(() => bitmap.PaintedPixels.Count >= paints + (action == "Rejected" ? 2 : 3), "第五帧未显示");
                Assert.True(bitmap.PixelBuffer.Bytes.SequenceEqual(frames[4].Pixels));
                if (action == "Rejected") Assert.Equal("WriteableBitmap", animation.ActualPath);
                else CheckStrip(4);
                Assert.True(ReferenceEquals(bitmap, fixture.Image.Source));
                Assert.Equal(first, animation.FirstPaintedAt);
                Assert.Equal(count, animation.DecodedFrames);
                fixture.OutOfView();
                Released(fixture);
                CompositionReleased();

                ContainerVisual CheckStrip(int index)
                {
                    var visual = (ContainerVisual)ElementCompositionPreview.GetElementChildVisual(fixture.Image)!;
                    var offset = 1 + index * (height + 2);
                    Assert.Equal(-(float)offset, visual.Children.Values.Single().Offset.Y);
                    var bytes = LoadedImageSurface.Created.Last().Bytes;
                    Assert.True(bytes.AsSpan(54 + offset * width * 4, width * height * 4).SequenceEqual(frames[index].Pixels));
                    Assert.Equal(bitmapBytes + layerBytes, animation.ReservedBytes);
                    return visual;
                }
            });

        foreach (var shortage in new[] { 0, 1 })
            Test($"六帧独立缓存已满一轮，合成预算差 {shortage} 字节时不抢占位图或排队", () =>
            {
                ResetComposition();
                using var fixture = new Fixture(withArrival: false);
                var budget = (AnimationSurfaceBudget)typeof(AnimatedPoster).GetField("CardSurfaces",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
                using var fill = budget.TryReserve(192L * 1024 * 1024 - bitmapBytes - layerBytes + shortage);
                Assert.NotNull(fill);
                var frames = Start(fixture);
                var bitmap = fixture.Surface();
                var animation = fixture.Animation;
                fixture.Ui.Until(() => animation.CompositionStarts > 0 || animation.CompositionFallback is not null, "预算判断无结果");
                Assert.Equal(shortage == 0 ? "Composition" : "WriteableBitmap", animation.ActualPath);
                Assert.Equal(shortage == 0 ? null : "Budget", animation.CompositionFallback);
                Assert.Null(animation.FallbackReason);
                Assert.Equal(bitmapBytes + (shortage == 0 ? layerBytes : 0), animation.ReservedBytes);
                fill!.Dispose();
                if (shortage != 0)
                {
                    fixture.Ui.Until(() => bitmap.PaintedPixels.Count >= count + 2, "预算不足后未继续循环");
                    Assert.True(bitmap.PixelBuffer.Bytes.SequenceEqual(frames[1].Pixels));
                    Assert.Equal(0, LoadedImageSurface.Created.Count);
                    Assert.Equal(count, animation.DecodedFrames);
                    fixture.OutOfView();
                    Released(fixture);
                    fixture.InView();
                    fixture.Ui.Until(() => animation.CompositionStarts == 1, "重新入屏后未恢复合成");
                    Assert.Null(animation.CompositionFallback);
                }
                fixture.OutOfView();
                Released(fixture);
                CompositionReleased();
            });

        foreach (var material in new[] { "末像素半透明", "末帧时长不同" })
            Test($"六帧合成检查整轮素材，{material}时逐帧位图继续复用", () =>
            {
                ResetComposition();
                using var fixture = new Fixture(withArrival: false);
                var frames = Start(fixture, material);
                var bitmap = fixture.Surface();
                fixture.Ui.Until(() => bitmap.PaintedPixels.Count >= count + 1, "回退后未循环");
                Assert.Equal("TimingOrAlpha", fixture.Animation.CompositionFallback);
                Assert.Equal("WriteableBitmap", fixture.Animation.ActualPath);
                Assert.Null(fixture.Animation.FallbackReason);
                Assert.Equal(0, LoadedImageSurface.Created.Count);
                Assert.Equal(count, fixture.Animation.DecodedFrames);
                Assert.True(bitmap.PaintedPixels.Take(count + 1).SequenceEqual(frames.Select(frame => frame.Pixels[0]).Append(frames[0].Pixels[0])));
                fixture.OutOfView();
                Released(fixture);
            });

        static AnimatedPngFrame[] Start(Fixture fixture, string? material = null)
        {
            var frames = Enumerable.Range(1, count).Select(index =>
            {
                var pixels = new byte[width * height * 4];
                for (var i = 0; i < pixels.Length; i += 4)
                {
                    pixels[i] = (byte)index;
                    pixels[i + 1] = (byte)(i / 4 % width);
                    pixels[i + 2] = (byte)(i / 4 / width);
                    pixels[i + 3] = 255;
                }
                return new AnimatedPngFrame(pixels, TimeSpan.FromMilliseconds(50));
            }).ToArray();
            if (material == "末像素半透明") frames[^1].Pixels[^1] = 254;
            if (material == "末帧时长不同") frames[^1] = frames[^1] with { Delay = TimeSpan.FromMilliseconds(51) };
            AnimatedPngFrames.Decode = (_, _) => Task.FromResult<AnimatedPngFrames?>(new(width, height, 0, frames) { IndependentFrames = true });
            HomeMotion.SetAcceleration(true);
            fixture.Image.Source = fixture.Original();
            fixture.InView();
            return frames;
        }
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
