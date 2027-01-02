using System.Reflection;
using Microsoft.UI.Xaml.Media.Imaging;
using Momoka.Emby;
using Momoka.Shell.Media;
using static Momoka.Tests.Program;

namespace Momoka.Tests;

internal static class DetailHeroCacheTests
{
    internal static void Register()
    {
        Test("实际WinRT：零模糊不复制整图，两种非零滤镜仍隔离原图，BMP交接逐像素相符", async () =>
        {
            using var ui = new TestUiContext();
            BitmapImage.ExpectedThread = ui.ThreadId;
            BitmapImage.Source = null;
            await ui.Run(async () =>
            {
                const int width = 127, height = 73;
                var bytes = new byte[width * height * 4];
                new Random(62205).NextBytes(bytes);
                for (int i = 3; i < bytes.Length; i += 4) bytes[i] = 255;
                var original = bytes.ToArray();
                var source = new HeroPictureLoader.HeroPixels(bytes, width, height);
                foreach (var (radius, gaussian) in new[] { (0, false), (0, true), (6, false), (12, true) })
                {
                    var expected = original.ToArray();
                    if (gaussian) GaussianBackdrop.Apply(expected, width, height, radius);
                    else BackdropBlur.BoxBlur(expected, width, height, radius);
                    using var timing = new BrowseTimingCapture();
                    var picture = await HeroPictureLoader.RenderAsync(source, radius, default, Momoka.Diagnostics.NavigationTiming.Capture(), gaussian);
                    Assert.Equal(width, picture!.DecodePixelWidth);
                    Assert.Equal(DecodePixelType.Physical, picture.DecodePixelType);
                    timing.RequireSpan("hero-copy", radius == 0 ? 0 : bytes.Length);
                    timing.RequireSpan("hero-blur", radius);
                    timing.RequireSpan("hero-xaml", width * height);
                    Assert.True(bytes.AsSpan().SequenceEqual(original));
                    var captured = await HeroPictureLoader.DecodePixelsAsync(picture.Bytes, width, default, timing: null);
                    Assert.Equal((width, height), (captured!.Width, captured.Height));
                    Assert.True(expected.AsSpan().SequenceEqual(captured.Pixels));
                }
            });
        });
        Test("实际WinRT：原图交接保留坏尺寸检查，预取消和交接中途取消均不返回位图", async () =>
        {
            using var ui = new TestUiContext();
            BitmapImage.ExpectedThread = ui.ThreadId;
            using var cancellation = new CancellationTokenSource();
            await ui.Run(async () =>
            {
                var source = new HeroPictureLoader.HeroPixels(new byte[64], 4, 4);
                var bad = source with { Width = 5 };
                Assert.True(await Failure(HeroPictureLoader.RenderAsync(bad, 0, default)) is ArgumentException);
                await Cancelled(HeroPictureLoader.RenderAsync(source, 0, new CancellationToken(true)));
                BitmapImage.Source = _ => { cancellation.Cancel(); return Task.CompletedTask; };
                try { await Cancelled(HeroPictureLoader.RenderAsync(source, 0, cancellation.Token)); }
                finally { BitmapImage.Source = null; }
                Assert.NotNull(await HeroPictureLoader.RenderAsync(source, 0, default));
            });
        });
        Test("实际WinRT：轮播与详情缩放像素一致，仅整宽扩边，仅详情记录头图阶段", async () =>
        {
            using var timing = new BrowseTimingCapture();
            var png = ImageData.Png(160, 80);
            var hero = await HeroPictureLoader.DecodePixelsAsync(png, 80, default);
            var store = await BannerPictureLoader.DecodePixelsAsync(png, 80, false, default);
            var wide = await BannerPictureLoader.DecodePixelsAsync(png, 80, true, default);
            Assert.Equal((80, 40), (hero!.Width, hero.Height));
            Assert.Equal((80, 40), (store!.Width, store.Height));
            Assert.True(store.Pixels.SequenceEqual(hero.Pixels));
            var expected = CarouselBackdrop.ExtendLeft(hero.Pixels, 80, 40);
            Assert.Equal((92, 40), (wide!.Width, wide.Height));
            Assert.True(wide.Pixels.SequenceEqual(expected.Pixels));
            timing.RequireSpan("hero-stream", png.Length);
            timing.RequireSpan("hero-decode", 80 * 40);
            timing.RequireSpan("hero-pixels", 80 * 40 * 4);
        });
        Test("实际WinRT：轮播两版式的成品逐像素保留原图或局部扩边，取消不交接", async () =>
        {
            using var ui = new TestUiContext();
            BitmapImage.ExpectedThread = ui.ThreadId;
            BitmapImage.Source = null;
            await ui.Run(async () =>
            {
                var png = ImageData.Png(160, 80);
                foreach (var extend in new[] { false, true })
                {
                    var decoded = await BannerPictureLoader.DecodePixelsAsync(png, 80, extend, default);
                    var expected = decoded!.Pixels.ToArray();
                    await Cancelled(BannerPictureLoader.RenderAsync(decoded, new CancellationToken(true)));
                    var picture = await BannerPictureLoader.RenderAsync(decoded, default);
                    Assert.Equal(extend ? 92 : 80, picture!.DecodePixelWidth);
                    var roundTrip = await HeroPictureLoader.DecodePixelsAsync(picture.Bytes, 100, default, timing: null);
                    Assert.Equal((decoded.Width, decoded.Height), (roundTrip!.Width, roundTrip.Height));
                    Assert.True(expected.SequenceEqual(roundTrip.Pixels));
                    Assert.True(expected.SequenceEqual(decoded.Pixels));
                }
            });
        });
        Test("实际WinRT：轮播不放大小图，空图退空，非空取消和坏图不吞错", async () =>
        {
            var png = ImageData.Png(32, 16);
            var original = await BannerPictureLoader.DecodePixelsAsync(png, 80, false, default);
            Assert.Equal((32, 16), (original!.Width, original.Height));
            var cancelled = new CancellationToken(true);
            foreach (var extend in new[] { false, true })
            {
                Assert.Null(await BannerPictureLoader.DecodePixelsAsync([], 80, extend, cancelled));
                await Cancelled(BannerPictureLoader.DecodePixelsAsync(png, 80, extend, cancelled));
                var error = await Failure(BannerPictureLoader.DecodePixelsAsync([1, 2], 80, extend, default));
                Assert.True(error is not null and not OperationCanceledException);
            }
        });
        Test("详情背景缓存：相同半径的盒式与真高斯隔离且清除旧票双模式均拒绝", async () =>
        {
            await using var fixture = new StoreFixture();
            using var cache = new DetailHeroCache(fixture.Session);
            BitmapImage.ExpectedThread = Environment.CurrentManagedThreadId;
            var pixels = new HeroPictureLoader.HeroPixels(new byte[64], 4, 4);
            var ticket = cache.Begin(fixture.Scope, new ArtworkRef("a", "Backdrop", "tag"), 1280);
            cache.RememberPixels(ticket, pixels);
            cache.RememberPicture(ticket, pixels, 12, new BitmapImage());
            Assert.True(cache.TryGetPicture(ticket, pixels, 12, out _));
            Assert.False(cache.TryGetPicture(ticket, pixels, 12, out _, gaussian: true));
            cache.RememberPicture(ticket, pixels, 12, new BitmapImage(), gaussian: true);
            Assert.True(cache.TryGetPicture(ticket, pixels, 12, out _, gaussian: true));
            Assert.False(cache.TryGetPicture(ticket, pixels, 12, out _));
            cache.RememberPicture(ticket, pixels, 12, new BitmapImage(), gaussian: true);
            Assert.True(cache.TryGetPicture(ticket, pixels, 12, out _, gaussian: true));
            Assert.False(cache.TryGetPicture(ticket, pixels, 12, out _, gaussian: false));
            Assert.False(cache.TryGetPicture(ticket, pixels, 16, out _, gaussian: true));
            Assert.Equal(128L, cache.Bytes);
            cache.Clear();
            cache.RememberPicture(ticket, pixels, 12, new BitmapImage(), gaussian: true);
            cache.RememberPicture(ticket, pixels, 12, new BitmapImage());
            Assert.False(cache.TryGetPicture(ticket, pixels, 12, out _, gaussian: true));
            Assert.False(cache.TryGetPicture(ticket, pixels, 12, out _));
            Assert.Equal(0L, cache.Bytes);
        });
        Test("详情背景缓存：清除发生在失败候选后，整条旧候选链不能借新代次回填", async () =>
        {
            await using var fixture = new StoreFixture();
            using var cache = new DetailHeroCache(fixture.Session);
            var operation = cache.Generation;
            cache.Begin(fixture.Scope, new ArtworkRef("a", "Backdrop", "tag"), 1280, operation);
            cache.Clear();
            var fallback = cache.Begin(fixture.Scope, new ArtworkRef("a", "Thumb", "tag"), 1280, operation);
            cache.RememberPixels(fallback, new HeroPictureLoader.HeroPixels(new byte[64], 4, 4));
            Assert.Equal(0L, cache.Bytes);
        });
        Test("详情背景缓存：清除后读旧票不干扰新票，旧标签和在途结果无法复活", async () =>
        {
            await using var fixture = new StoreFixture();
            using var cache = new DetailHeroCache(fixture.Session);
            BitmapImage.ExpectedThread = Environment.CurrentManagedThreadId;
            var pixels = new HeroPictureLoader.HeroPixels(new byte[64], 4, 4);
            var old = cache.Begin(fixture.Scope, new ArtworkRef("a", "Backdrop", "old"), 1280);
            var fresh = cache.Begin(fixture.Scope, new ArtworkRef("a", "Backdrop", "new"), 1280);
            cache.RememberPixels(fresh, pixels);
            cache.RememberPicture(old, pixels, 0, new BitmapImage());
            Assert.Equal(64L, cache.Bytes);
            Assert.False(cache.TryGetPixels(old, out _));
            Assert.True(cache.TryGetPixels(fresh, out _));
        });
        Test("详情背景缓存：不同登录owner隔离，同owner新scope与令牌轮换可复用", async () =>
        {
            await using var fixture = new StoreFixture();
            using var cache = new DetailHeroCache(fixture.Session);
            var pixels = new HeroPictureLoader.HeroPixels(new byte[64], 4, 4);
            var first = cache.Begin(fixture.Scope, new ArtworkRef("a", "Backdrop", "tag"), 1280);
            cache.RememberPixels(first, pixels);
            var same = new EmbySessionScope(fixture.Session, fixture.Scope.IdentityState);
            Assert.True(cache.TryGetPixels(cache.Begin(same, new ArtworkRef("a", "Backdrop", "tag"), 1280), out _));
            var connection = fixture.Scope.Connection with { AccessToken = "rotated-placeholder" };
            var http = (EmbyHttp)typeof(EmbySession).GetField("_http", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(fixture.Session)!;
            fixture.Scope.IdentityState.Client = new EmbyClient(http, connection);
            Assert.True(cache.TryGetPixels(cache.Begin(new EmbySessionScope(fixture.Session, fixture.Scope.IdentityState),
                new ArtworkRef("a", "Backdrop", "tag"), 1280), out _));
            var identity = new EmbySessionScope.Identity(new EmbyClient(http, connection),
                fixture.Scope.IdentityState.Server, fixture.Scope.IdentityState.Account);
            var replacement = new EmbySessionScope(fixture.Session, identity);
            var sources = (Dictionary<string, EmbySessionScope>)typeof(EmbySession).GetField("_sources", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(fixture.Session)!;
            sources[replacement.Key] = replacement;
            fixture.Scope.IdentityState.Lifetime.Cancel();
            typeof(EmbySession).GetMethod("NotifySourcesChanged", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(fixture.Session, null);
            Assert.Equal(0L, cache.Bytes);
            Assert.False(cache.TryGetPixels(cache.Begin(replacement, new ArtworkRef("a", "Backdrop", "tag"), 1280), out _));
            identity.Lifetime.Cancel();
        });
        Test("详情背景缓存：精确图身份和半径复用，原像素与位图共用字节预算", async () =>
        {
            await using var fixture = new StoreFixture();
            using var cache = new DetailHeroCache(fixture.Session, 128);
            BitmapImage.ExpectedThread = Environment.CurrentManagedThreadId;
            var pixels = new HeroPictureLoader.HeroPixels(new byte[64], 4, 4);
            var picture = new BitmapImage();
            var request = cache.Begin(fixture.Scope, new ArtworkRef("a", "Backdrop", "tag"), 1280);
            Assert.False(cache.TryGetPixels(request, out _));
            cache.RememberPixels(request, pixels);
            cache.RememberPicture(request, pixels, 0, picture);
            Assert.Equal(128L, cache.Bytes);
            Assert.True(cache.TryGetPixels(request, out var kept) && ReferenceEquals(pixels, kept));
            Assert.True(cache.TryGetPicture(request, pixels, 0, out var keptPicture) && ReferenceEquals(picture, keptPicture));
            Assert.False(cache.TryGetPicture(request, pixels, 6, out _));
            Assert.False(cache.TryGetPixels(cache.Begin(fixture.Scope, new ArtworkRef("a", "Backdrop", "tag"), 640), out _));
            Assert.False(cache.TryGetPixels(cache.Begin(fixture.Scope, new ArtworkRef("b", "Backdrop", "tag"), 1280), out _));
            Assert.False(cache.TryGetPixels(cache.Begin(fixture.Scope, new ArtworkRef("a", "Primary", "tag"), 1280), out _));
        });
        Test("详情背景缓存：换标签立即丢旧图，容量淘汰含图像和原料，超限不留", async () =>
        {
            await using var fixture = new StoreFixture();
            using var cache = new DetailHeroCache(fixture.Session, 128);
            BitmapImage.ExpectedThread = Environment.CurrentManagedThreadId;
            var pixels = new HeroPictureLoader.HeroPixels(new byte[64], 4, 4);
            var old = cache.Begin(fixture.Scope, new ArtworkRef("a", "Backdrop", "old"), 1280);
            cache.RememberPixels(old, pixels);
            cache.RememberPicture(old, pixels, 0, new BitmapImage());
            var changed = cache.Begin(fixture.Scope, new ArtworkRef("a", "Backdrop", "new"), 1280);
            Assert.Equal(0L, cache.Bytes);
            Assert.False(cache.TryGetPixels(changed, out _));
            cache.RememberPixels(changed, pixels);
            cache.RememberPicture(changed, pixels, 0, new BitmapImage());
            var second = cache.Begin(fixture.Scope, new ArtworkRef("b", "Backdrop", "tag"), 1280);
            cache.RememberPixels(second, pixels);
            cache.RememberPicture(second, pixels, 6, new BitmapImage());
            Assert.Equal(128L, cache.Bytes);
            Assert.False(cache.TryGetPixels(changed, out _));
            cache.RememberPixels(second, new HeroPictureLoader.HeroPixels(new byte[256], 8, 8));
            Assert.Equal(0L, cache.Bytes);
        });
        Test("详情背景缓存：清除贯穿原料和后续重糊，旧票永不重新填充", async () =>
        {
            await using var fixture = new StoreFixture();
            using var cache = new DetailHeroCache(fixture.Session);
            BitmapImage.ExpectedThread = Environment.CurrentManagedThreadId;
            var pixels = new HeroPictureLoader.HeroPixels(new byte[64], 4, 4);
            var old = cache.Begin(fixture.Scope, new ArtworkRef("a", "Backdrop", "tag"), 1280);
            cache.RememberPixels(old, pixels);
            cache.Clear();
            cache.RememberPicture(old, pixels, 6, new BitmapImage());
            cache.RememberPixels(old, pixels);
            Assert.Equal(0L, cache.Bytes);
            var fresh = cache.Begin(fixture.Scope, new ArtworkRef("a", "Backdrop", "tag"), 1280);
            cache.RememberPixels(fresh, pixels);
            Assert.Equal(64L, cache.Bytes);
            Assert.False(cache.TryGetPixels(old, out _));
        });
        Test("详情背景缓存：来源退出后台剔除，旧scope不能命中或填回，Dispose退订", async () =>
        {
            await using var fixture = new StoreFixture();
            var subscribers = typeof(EmbySession).GetField("SourcesChanged", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var before = ((Delegate?)subscribers.GetValue(fixture.Session))?.GetInvocationList().Length ?? 0;
            var cache = new DetailHeroCache(fixture.Session);
            var pixels = new HeroPictureLoader.HeroPixels(new byte[64], 4, 4);
            var request = cache.Begin(fixture.Scope, new ArtworkRef("a", "Backdrop", "tag"), 1280);
            cache.RememberPixels(request, pixels);
            fixture.Scope.IdentityState.Lifetime.Cancel();
            await Task.Run(() => typeof(EmbySession).GetMethod("NotifySourcesChanged", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(fixture.Session, null));
            Assert.Equal(0L, cache.Bytes);
            Assert.False(cache.TryGetPixels(request, out _));
            cache.RememberPixels(request, pixels);
            Assert.Equal(0L, cache.Bytes);
            cache.Dispose();
            Assert.Equal(before, ((Delegate?)subscribers.GetValue(fixture.Session))?.GetInvocationList().Length ?? 0);
        });
    }
}
