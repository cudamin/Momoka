#if CARD_IMAGE_RESIZE_FIXTURE
using System.Reflection;
using System.Text;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Shell.Media;
using Momoka.Shell.Views;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>
/// 轮播背景缓存的约定：同一来源、同一张图、同一套处理规则只解码一次；换 tag、清缓存、来源失效都不能
/// 沿用旧画面。这里编译链接真实 <see cref="BannerSlide"/> 与 <see cref="BannerBackdropCache"/>，磁盘缓存
/// 和缓存键走真实 Core；只有 WinUI 解码和位图是边界替身。
/// </summary>
internal static partial class BannerCacheTests
{
    public static void Register()
    {
        RegisterExtensionOwnership();
        Test("轮播夹具：释放后移走本次磁盘缓存目录", () =>
        {
            var fixture = new BannerFixture();
            using (fixture) fixture.Seed("tag", "image");
            Assert.False(Directory.Exists(fixture.Root), fixture.Root);
        });
        Case("R16-002：轮播坏磁盘缓存重取有效图，重入不再请求", async () =>
        {
            var http = new RecoveryHttp();
            using var fixture = new BannerFixture(http);
            fixture.Seed("corrupt-tag", "bad");
            BannerPictureLoader.Reset();
            BannerPictureLoader.DecodeError = value => value == "bad" ? new InvalidDataException("corrupt cache") : null;
            var slide = fixture.Slide("corrupt-tag");
            await slide.EnsureAsync();
            Assert.NotNull(slide.Picture);
            Assert.Equal("recovered", slide.Picture!.FixtureImage);
            Assert.Equal(1, http.Requests);
            slide.Release();
            await slide.EnsureAsync();
            Assert.Equal("recovered", slide.Picture!.FixtureImage);
            Assert.Equal(1, http.Requests);
        });
        Case("轮播缓存：同图同尺寸第二次构造直接命中，不再解码", async () =>
        {
            using var fixture = new BannerFixture();
            fixture.Seed("banner-tag", "same-picture");
            BannerPictureLoader.Reset();

            var first = fixture.Slide("banner-tag");
            await first.EnsureAsync();
            Assert.NotNull(first.Picture);
            Assert.Equal(1, BannerPictureLoader.Decodes);

            var second = fixture.Slide("banner-tag");
            Assert.NotNull(second.Picture, "构造时就应该从缓存装进来，首帧不等解码");
            await second.EnsureAsync();

            Assert.Equal(1, BannerPictureLoader.Decodes, "同一张图第二次不应再解码");
            Assert.True(ReferenceEquals(first.Picture, second.Picture), "两张幻灯片应共用同一张已解码位图");
        });

        Case("轮播缓存：Release 之后回到这一张仍从内存命中", async () =>
        {
            using var fixture = new BannerFixture();
            fixture.Seed("banner-tag", "same-picture");
            BannerPictureLoader.Reset();

            var slide = fixture.Slide("banner-tag");
            await slide.EnsureAsync();
            Assert.Equal(1, BannerPictureLoader.Decodes);

            slide.Release();
            Assert.Null(slide.Picture);

            await slide.EnsureAsync();
            Assert.NotNull(slide.Picture, "释放只放幻灯片自己的引用，缓存还在");
            Assert.Equal(1, BannerPictureLoader.Decodes, "重新上台不应再解码");
        });

        Case("轮播缓存：tag 改变必须重新解码", async () =>
        {
            using var fixture = new BannerFixture();
            fixture.Seed("banner-tag", "old-picture");
            fixture.Seed("new-tag", "new-picture");
            BannerPictureLoader.Reset();

            var old = fixture.Slide("banner-tag");
            await old.EnsureAsync();
            var oldPicture = old.Picture;

            var changed = fixture.Slide("new-tag");
            Assert.Null(changed.Picture, "换了 tag 不能沿用旧画面");
            await changed.EnsureAsync();

            Assert.Equal(2, BannerPictureLoader.Decodes);
            Assert.True(!ReferenceEquals(oldPicture, changed.Picture));
            Assert.Equal("new-picture", changed.Picture!.FixtureImage);
        });

        Case("轮播缓存：清除图片缓存后重新解码", async () =>
        {
            using var fixture = new BannerFixture();
            fixture.Seed("banner-tag", "same-picture");
            BannerPictureLoader.Reset();

            var first = fixture.Slide("banner-tag");
            await first.EnsureAsync();
            Assert.Equal(1, BannerPictureLoader.Decodes);

            BannerBackdropCache.Clear();
            Assert.Equal(0, BannerBackdropCache.Bytes);

            var afterClear = fixture.Slide("banner-tag");
            Assert.Null(afterClear.Picture, "清除之后不应从内存命中");
            await afterClear.EnsureAsync();
            Assert.Equal(2, BannerPictureLoader.Decodes);
        });

        Case("轮播缓存：来源失效后不命中也不继续画旧图", async () =>
        {
            using var fixture = new BannerFixture();
            fixture.Seed("banner-tag", "same-picture");
            BannerPictureLoader.Reset();

            var loaded = fixture.Slide("banner-tag");
            await loaded.EnsureAsync();
            Assert.Equal(1, BannerPictureLoader.Decodes);

            fixture.Revoke();
            await loaded.EnsureAsync();
            Assert.Null(loaded.Picture, "来源失效后屏上不能还留着这一张");

            var afterRevoke = fixture.Slide("banner-tag");
            Assert.Null(afterRevoke.Picture, "失效来源的缓存不能被装进新幻灯片");
            await afterRevoke.EnsureAsync();
            Assert.Null(afterRevoke.Picture);
            Assert.Equal(1, BannerPictureLoader.Decodes, "失效来源不应再发起解码");
        });

        Case("轮播缓存：键区分来源账号、tag 与请求宽度", () =>
        {
            var connection = new EmbyConnection(
                new Uri("http://banner.invalid/emby/"), "token", "user-a", "user-a", "banner", FixtureDevice);
            var otherUser = connection with { UserId = "user-b", UserName = "user-b" };
            var artwork = new ArtworkRef("banner-item", EmbyImageStore.Backdrop, "tag-a");

            var baseline = BannerBackdropCache.Key(connection, artwork, 1280);
            Assert.Equal(baseline, BannerBackdropCache.Key(connection, artwork, 1280), "同样的输入必须得到同一把键");
            Assert.True(baseline != BannerBackdropCache.Key(otherUser, artwork, 1280), "换账号不能串图");
            Assert.True(baseline != BannerBackdropCache.Key(connection, artwork with { Tag = "tag-b" }, 1280), "换 tag 不能串图");
            // 640 逻辑宽和 1280 逻辑宽都会被 RequestWidth 归到 1280 这一档，共用同一份下载是应有行为；
            // 320 才会落到 640 那一档，用来证明宽度确实进了键。
            Assert.True(baseline != BannerBackdropCache.Key(connection, artwork, 320), "换请求宽度不能串图");
            // 2026-11-16：商店版式用原图、整宽版式左侧扩边，两种处理结果不能互相命中。
            Assert.True(baseline != BannerBackdropCache.Key(connection, artwork, 1280, extendLeft: false),
                "扩边模式不能共用缓存键");
            return Task.CompletedTask;
        });

        Case("轮播缓存：商店版式按原图解码，整宽版式仍走左侧扩边", async () =>
        {
            using var fixture = new BannerFixture();
            fixture.Seed("banner-tag", "same-picture");
            BannerPictureLoader.Reset();

            var store = fixture.Slide("banner-tag");
            store.SetLeftExtension(false);
            await store.EnsureAsync();
            Assert.NotNull(store.Picture);
            Assert.True(BannerPictureLoader.Extensions.Count > 0 && !BannerPictureLoader.Extensions[^1],
                "商店版式必须按不扩边解码");

            var wide = fixture.Slide("banner-tag");
            await wide.EnsureAsync();
            Assert.True(BannerPictureLoader.Extensions.Count > 1 && BannerPictureLoader.Extensions[^1],
                "整宽版式仍要左侧采色扩边");
            Assert.False(ReferenceEquals(store.Picture, wide.Picture), "两种扩边模式不能共用同一张成品图");
        });

        Case("轮播缓存：预算按解码像素成本记账", async () =>
        {
            using var fixture = new BannerFixture();
            fixture.Seed("tag-one", "one");
            fixture.Seed("tag-two", "two");
            BannerPictureLoader.Reset();

            await fixture.Slide("tag-one").EnsureAsync();
            await fixture.Slide("tag-two").EnsureAsync();

            const long expected = 1280L * 720 * 4 * 2 + 6; // 两份原料字节也计入预算。
            Assert.Equal(expected, BannerBackdropCache.Bytes);
        });
        Case("轮播高斯：模式切换只重渲染，原像素与两档缓存不发HTTP", async () =>
        {
            using var fixture = new BannerFixture();
            fixture.Seed("banner-tag", "same-picture");
            var slide = fixture.Slide("banner-tag");
            await slide.EnsureAsync();
            var original = slide.Picture;
            slide.SetGaussianBackdrop(true);
            for (var retry = 0; retry < 100 && !slide.GaussianBackdropReady; retry++) await Task.Delay(1);
            Assert.True(slide.GaussianBackdropApplied);
            Assert.Equal("same-picture|gaussian", slide.Picture!.FixtureImage);
            Assert.Equal(1, BannerPictureLoader.Decodes);
            slide.SetGaussianBackdrop(false);
            Assert.True(ReferenceEquals(original, slide.Picture));
            Assert.False(slide.GaussianBackdropApplied);
            Assert.Equal(1, BannerPictureLoader.Decodes);
        });
        Case("轮播高斯：旧模式迟到与Release不回填", async () =>
        {
            using var fixture = new BannerFixture();
            fixture.Seed("banner-tag", "same-picture");
            var slide = fixture.Slide("banner-tag");
            await slide.EnsureAsync();
            var original = slide.Picture;
            var hold = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            BannerPictureLoader.HoldRender = hold;
            slide.SetGaussianBackdrop(true);
            slide.SetGaussianBackdrop(false);
            hold.TrySetResult(true);
            await Task.Delay(20);
            Assert.True(ReferenceEquals(original, slide.Picture));
            Assert.False(slide.GaussianBackdropApplied);
            BannerPictureLoader.HoldRender = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var secondHold = BannerPictureLoader.HoldRender;
            slide.SetGaussianBackdrop(true);
            slide.Release();
            secondHold.TrySetResult(true);
            await Task.Delay(20);
            Assert.Null(slide.Picture);
        });
        Case("轮播高斯：清缓存中的旧渲染不会重新填充缓存", async () =>
        {
            using var fixture = new BannerFixture();
            fixture.Seed("banner-tag", "same-picture");
            var slide = fixture.Slide("banner-tag");
            await slide.EnsureAsync();
            var hold = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            BannerPictureLoader.HoldRender = hold;
            slide.SetGaussianBackdrop(true);
            BannerBackdropCache.Clear();
            hold.TrySetResult(true);
            for (var retry = 0; retry < 100 && !slide.GaussianBackdropReady; retry++) await Task.Delay(1);
            Assert.True(slide.GaussianBackdropApplied);
            Assert.Equal(0L, BannerBackdropCache.Bytes);
        });
        Case("轮播高斯：暖缓存首次打开就遵循高斯偏好，不沿用构造中的原图", async () =>
        {
            using var fixture = new BannerFixture();
            fixture.Seed("banner-tag", "same-picture");
            var first = fixture.Slide("banner-tag");
            await first.EnsureAsync();
            var returned = fixture.Slide("banner-tag");
            Assert.NotNull(returned.Picture);
            returned.SetGaussianBackdrop(true);
            await returned.EnsureAsync();
            Assert.True(returned.GaussianBackdropApplied);
            Assert.Equal("same-picture|gaussian", returned.Picture!.FixtureImage);
            Assert.Equal(1, BannerPictureLoader.Decodes);
        });
        Case("轮播高斯：冷图处理时切模式不把有效后继当缺图删除", async () =>
        {
            using var fixture = new BannerFixture();
            fixture.Seed("banner-tag", "same-picture");
            var slide = fixture.Slide("banner-tag");
            var original = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var gaussian = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            BannerPictureLoader.HoldByMode = enabled => enabled ? gaussian.Task : original.Task;
            var missing = 0;
            slide.PictureUnavailable += (_, _) => { missing++; slide.Release(); };
            var load = slide.EnsureAsync();
            for (var retry = 0; retry < 100 && BannerPictureLoader.Renders == 0; retry++) await Task.Delay(1);
            slide.SetGaussianBackdrop(true);
            original.TrySetResult(true);
            await Task.Delay(20);
            Assert.Equal(0, missing, "原模式取消不代表高斯后继图片缺失");
            gaussian.TrySetResult(true);
            await load;
            for (var retry = 0; retry < 100 && !slide.GaussianBackdropReady; retry++) await Task.Delay(1);
            Assert.True(slide.GaussianBackdropApplied);
            Assert.Equal("same-picture|gaussian", slide.Picture!.FixtureImage);
        });
        Case("轮播高斯：真实图片处理失败仍报告缺图", async () =>
        {
            using var fixture = new BannerFixture();
            fixture.Seed("banner-tag", "same-picture");
            BannerPictureLoader.RenderFails = true;
            var slide = fixture.Slide("banner-tag");
            var missing = 0;
            slide.PictureUnavailable += (_, _) => missing++;
            await slide.EnsureAsync();
            Assert.Equal(1, missing);
            Assert.Null(slide.Picture);
        });
    }

    private static void Case(string name, Func<Task> run) => Test(name, () => CardImageContext.Run(run));

    private static readonly DeviceIdentity FixtureDevice = new("banner-fixture", "banner-fixture", "banner-fixture", "1");

    internal sealed class BannerFixture : IDisposable
    {
        private readonly FixtureDirectory _temp = CardImageContext.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "fixtures", "banner-cache"));
        private readonly EmbySession _session;
        private readonly EmbySessionScope _scope;
        private readonly string _imageDirectory;

        public BannerFixture(HttpMessageHandler? handler = null)
        {
            var settings = new AppSettings();
            _session = new EmbySession(settings, new SettingsStore(new AppPaths(Root), new NoSecrets()),
                new CredentialVault(new NoSecrets()), FixtureDevice, handler ?? new NoHttp());
            var http = (EmbyHttp)typeof(EmbySession)
                .GetField("_http", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(_session)!;
            var connection = new EmbyConnection(new Uri("http://banner.invalid/emby/"), "placeholder-only",
                "banner-user", "banner-user", "banner", FixtureDevice);
            var identity = new EmbySessionScope.Identity(new EmbyClient(http, connection),
                new ServerProfile { Id = "banner-server" }, new AccountProfile { Id = "banner-account" });
            _scope = new EmbySessionScope(_session, identity);
            var sources = (Dictionary<string, EmbySessionScope>)typeof(EmbySession)
                .GetField("_sources", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(_session)!;
            sources.Add(_scope.Key, _scope);

            _imageDirectory = Path.Combine(Root, "images");
            Images = new EmbyImageStore(_session, _imageDirectory);
        }

        public string Root => _temp.FullName;
        public EmbyImageStore Images { get; }

        public void Seed(string tag, string content)
        {
            var key = EmbyImageStore.CacheKey(_scope.Connection, "banner-item", EmbyImageStore.Backdrop, tag,
                EmbyImageStore.RequestWidth(1280));
            File.WriteAllBytes(Path.Combine(_imageDirectory, key), Encoding.UTF8.GetBytes(content));
        }

        public BannerSlide Slide(string tag) => new(_scope.Bind(new EmbyItem
        {
            Id = "banner-item",
            Name = "banner",
            Type = EmbyItemType.Movie,
            BackdropImageTags = [tag]
        }), Images);

        public void Revoke()
        {
            var sources = (Dictionary<string, EmbySessionScope>)typeof(EmbySession)
                .GetField("_sources", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(_session)!;
            sources.Remove(_scope.Key);
            _scope.IdentityState.Lifetime.Cancel();
        }

        public void Dispose()
        {
            using var cleanup = _temp;
            BannerBackdropCache.Clear();
            BannerPictureLoader.Reset();
            _session.Dispose();
        }
    }

    private sealed class NoHttp : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new AssertionException("轮播缓存夹具只读预置磁盘缓存，不应发起 HTTP");
    }

    private sealed class RecoveryHttp : HttpMessageHandler
    {
        public int Requests { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method != HttpMethod.Get || request.RequestUri?.Host != "banner.invalid")
                throw new AssertionException("only anonymous image GETs are allowed");
            Requests++;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            { Content = new ByteArrayContent(Encoding.UTF8.GetBytes("recovered")) });
        }
    }

    private sealed class NoSecrets : ISecretProtector
    {
        public string Protect(string plainText) => throw new AssertionException("禁止凭据 IO");
        public string Unprotect(string cipherText) => throw new AssertionException("禁止凭据 IO");
    }
}
#endif
