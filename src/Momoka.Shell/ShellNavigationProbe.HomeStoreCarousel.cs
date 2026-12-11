using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Momoka.Emby;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    /// <summary>
    /// 商店版式轮播（2026-12-01 用户附微软商店宽、中、窄、最窄四张截图令「重做商店版式轮播图」）。
    /// <para>
    /// 走真实 HomePage：五张各不相同的匿名剧照，按参考图的内容宽量四档（宽窗左主右辅、中档下排左大右二小、
    /// 紧凑档大推荐满行再两小卡、窗口最小宽），每档留常态与悬停两帧实屏截图和一份几何读数，并断言重做后的
    /// 主卡：两颗圆键圆心落在主卡左右沿的中线上、悬停量程盖住伸出卡外的半颗、字块离左沿 36、片名 26、播放键
    /// 36 高、大推荐卡多一行读数、推荐卡与右缘渐变的淡端是同色全透明。宽档另跑一遍自检读数的拒绝路径
    /// （<see cref="HomeBanner.StoreRead"/>、<see cref="HomeBanner.TypeRead"/>、<see cref="HomePage.StoreCornersHold"/>）
    /// 和沉浸通栏那一档（圆键站回卡内）。在 720 DIP 两侧缩放并回缩，量主轮播和货架区实际左右留白。
    /// 离线假传输，不登录真实服务器、不播放、不改真实设置。
    /// </para>
    /// <para>
    /// <paramref name="misplaceArrows"/> 是失败反例：宽档悬停帧前把圆键换回卡内那一支样式（重做前的摆法），
    /// 几何断言必须当场红。
    /// </para>
    /// </summary>
    private async Task HomeStoreCarouselAsync(bool misplaceArrows = false)
    {
        using var fixture = CreateFixture();
        fixture.Settings.Ui.EnableImmersive = false;
        fixture.Settings.Ui.CarouselLayout = CarouselLayout.Store;
        await fixture.SelectAsync();
        var libraries = Enumerable.Range(0, 3).Select(index => new EmbyItem
        {
            Id = "store-carousel-library-" + index,
            Name = "离线媒体库 " + (index + 1),
            Type = EmbyItemType.CollectionFolder,
            ImageTags = new() { ["Primary"] = "poster" }
        }).ToArray();
        foreach (var library in libraries) fixture.Session.Capture().Bind(library);
        fixture.Settings.Ui.ShowHomeBanner = true;
        fixture.Settings.Ui.CarouselCount = StoreCarouselTitles.Length;
        fixture.Settings.Ui.HomeRows = HomeLayout.Save(HomeLayout.Plan(null, libraries));
        foreach (var row in fixture.Settings.Ui.HomeRows) row.Visible = row.Key is HomeLayout.Libraries;

        var items = StoreCarouselTitles.Select((title, index) => new EmbyItem
        {
            Id = "store-carousel-movie-" + index,
            Name = title,
            Overview = "匿名剧情说明：用于核对商店版式主卡与推荐卡的文字层级、行宽和截断，不对应任何真实条目。",
            Type = EmbyItemType.Movie,
            ProductionYear = 2020 + index,
            RunTimeTicks = TimeSpan.FromMinutes(96 + index * 11).Ticks,
            CommunityRating = (float)(7.1 + index * 0.4),
            Genres = ["剧情", index % 2 == 0 ? "科幻" : "悬疑"],
            ImageTags = index == 0
                ? new() { ["Primary"] = "poster", ["Logo"] = "logo" }
                : new() { ["Primary"] = "poster" },
            BackdropImageTags = ["backdrop"]
        }).ToArray();
        var pictures = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        for (var index = 0; index < items.Length; index++)
            pictures[items[index].Id] = await StoreCarouselPictureAsync(index);
        var logo = await StoreCarouselLogoAsync();
        var poster = await FixtureImageAsync(400, 600);
        fixture.Transport.Reply = (request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.Contains("/Images/", StringComparison.Ordinal))
            {
                var id = Regex.Match(path, "/Items/([^/]+)/Images/").Groups[1].Value;
                var bytes = path.Contains("/Images/Logo", StringComparison.OrdinalIgnoreCase) ? logo
                    : path.Contains("/Images/Backdrop", StringComparison.OrdinalIgnoreCase) && pictures.TryGetValue(id, out var picture) ? picture
                    : poster;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
            }
            if (path.EndsWith("/Items/Latest", StringComparison.Ordinal)) return Task.FromResult(Json(items));
            if (path.EndsWith("/Items/Resume", StringComparison.Ordinal))
                return Task.FromResult(Json(new { Items = Array.Empty<EmbyItem>(), TotalRecordCount = 0 }));
            return Task.FromResult(FakeTransport.Standard(request));
        };

        var frame = new Frame();
        var readings = new StringBuilder();
        _root.Children.Add(frame);
        try
        {
            frame.Navigate(typeof(HomePage), new HomeRequest(fixture.Services, libraries, null));
            var home = (HomePage)frame.Content;
            await UntilAsync(() => home.IsReady && home.ViewModel.Slides.Count == items.Length, 200);
            await LayoutAsync(home);
            var banner = Get<HomeBanner>(home, "Banner");
            Require(banner.Layout == CarouselLayout.Store, "夹具没有启用商店版式轮播");
            banner.ApplyDwell(HomeCarousel.MaxDwellSeconds);

            // 前三档取自参考截图的内容宽（约 1504 / 860 / 560 DIP），第四档是窗口允许的最小宽。
            foreach (var (label, client) in new[] { ("wide", 1574), ("medium", 930), ("compact", 610), ("minimum", 600) })
            {
                await ResizeAndVerifyInsetsAsync(label, client);
                await UntilAsync(() => StoreCarouselPainted(banner), 400);
                // 常态帧不带箭头：焦点落在带上或指针停过都会把它们浮出来，这一帧要的是没人碰时的样子。
                Field(banner, "_hover", false);
                Field(banner, "_focusWithin", false);
                Call(banner, "SyncArrows");
                await LayoutAsync(home);
                readings.AppendLine(StoreCarouselReading(label, banner));
                RequireStoreCarousel(label, home, banner);
                await SaveProbeScreenAsync($"home-store-carousel-{label}-screen.png");

                Field(banner, "_hover", true);
                Call(banner, "SyncArrows");
                await LayoutAsync(home);
                if (misplaceArrows && label == "wide")
                {
                    var inside = banner.Resources["EgBannerPageRoundStyle"];
                    Get<Button>(banner, "PrevButton").Style = (Style)inside;
                    Get<Button>(banner, "NextButton").Style = (Style)inside;
                    await LayoutAsync(home);
                }
                readings.AppendLine(StoreCarouselArrows(label, banner));
                RequireStoreCarouselArrows(label, banner);
                await SaveProbeScreenAsync($"home-store-carousel-{label}-hover-screen.png");
                if (label == "wide") readings.AppendLine(await StoreCarouselRejectsAsync(home, banner));
                Field(banner, "_hover", false);
                Call(banner, "SyncArrows");
            }

            await ResizeAndVerifyInsetsAsync("below-breakpoint", 719);
            await ResizeAndVerifyInsetsAsync("at-breakpoint", 720);
            await ResizeAndVerifyInsetsAsync("above-breakpoint", 721);
            await ResizeAndVerifyInsetsAsync("back-below-breakpoint", 719);

            async Task ResizeAndVerifyInsetsAsync(string label, int width)
            {
                var root = home.XamlRoot!;
                var scale = root.RasterizationScale;
                var roundedWidth = Math.Round(width * scale) / scale;
                ResizeProbeClient(width, 1000);
                await UntilAsync(() => Math.Abs(root.Size.Width - roundedWidth) < 0.5 / scale, 200);
                await LayoutAsync(home);

                // 客户区按物理像素取整，断点用 XAML 实际量到的 DIP。
                var windowWidth = root.Size.Width;
                var expected = windowWidth < 720 ? 25d : 35d;
                var carousel = StoreCarouselBounds(home, banner);
                var shelves = StoreCarouselBounds(home, Get<ItemsRepeater>(home, "ShelfRepeater"));
                var carouselRight = home.ActualWidth - carousel.Right;
                var shelvesRight = home.ActualWidth - shelves.Right;
                var detail = $"[{label}] 窗口 {windowWidth:0.######} DIP，轮播左/右 {carousel.Left:0.##}/{carouselRight:0.##}，"
                    + $"货架左/右 {shelves.Left:0.##}/{shelvesRight:0.##}，应为 {expected:0}";
                readings.AppendLine(detail);
                Require(carousel.Width > 0 && shelves.Width > 0
                    && Math.Abs(carousel.Left - expected) < 1 && Math.Abs(carouselRight - expected) < 1
                    && Math.Abs(shelves.Left - expected) < 1 && Math.Abs(shelvesRight - expected) < 1, detail);
            }
        }
        finally
        {
            _root.Children.Remove(frame);
            await File.WriteAllTextAsync(Path.Combine(_options.Paths.LogDirectory, "home-store-carousel-readings.txt"),
                readings.ToString());
        }
    }

    /// <summary>中文、英文、带副标题和一条特别长的片名各占一张，好看出一行、两行和截断。</summary>
    private static readonly string[] StoreCarouselTitles =
    [
        "星港信使", "远山的回声：第二季", "Midnight Harbor", "雾都怪谈", "极光列车与漫长冬夜的旅程（导演剪辑版）"
    ];

    /// <summary>台上那张上了图、字已落定，摆着的推荐卡也都换上了自己的剧照。</summary>
    private static bool StoreCarouselPainted(HomeBanner banner)
    {
        if (banner.Current?.Picture is null || banner.FrontLayer.Opacity < 0.99) return false;
        if (Get<Grid>(banner, "TitleRow").Opacity < 0.99) return false;
        if (Get<Grid>(banner, "Rail").Visibility != Visibility.Visible) return true;
        return new[] { "RailBigSurface", "RailSmallSurfaceA", "RailSmallSurfaceB" }
            .All(name => Get<Border>(banner, name).Background is ImageBrush);
    }

    private static string StoreCarouselReading(string label, HomeBanner banner)
    {
        var text = new StringBuilder($"[{label}] 轮播 {banner.ActualWidth:0}×{banner.ActualHeight:0}");
        foreach (var name in new[] { "HeroClip", "DotsHost", "Rail", "RailBigCard", "RailSmallCardA", "RailSmallCardB",
            "Info", "TitleText", "CaptionText", "SynopsisRow", "LogoRow", "PlayButton", "HeroCountdown", "RailBigTitle",
            "RailBigCaption" })
            text.Append($"；{name} {StoreCarouselRect(banner, Get<FrameworkElement>(banner, name))}");
        var title = Get<TextBlock>(banner, "TitleText");
        text.Append($"；片名 {title.FontSize:0}/{title.FontFamily.Source}/{title.MaxLines} 行");
        text.Append($"；大推荐读数「{Get<TextBlock>(banner, "RailBigCaption").Text}」");
        return text.ToString();
    }

    private static string StoreCarouselArrows(string label, HomeBanner banner) =>
        $"[{label}-hover] PrevButton {StoreCarouselRect(banner, Get<Button>(banner, "PrevButton"))}；"
            + $"NextButton {StoreCarouselRect(banner, Get<Button>(banner, "NextButton"))}；"
            + $"HeroClip {StoreCarouselRect(banner, Get<Border>(banner, "HeroClip"))}；"
            + $"HoverScope {StoreCarouselRect(banner, Get<Border>(banner, "HoverScope"))}";

    private static string StoreCarouselRect(HomeBanner banner, FrameworkElement element)
    {
        if (element.Visibility != Visibility.Visible || element.ActualWidth <= 0) return "隐藏";
        var rect = StoreCarouselBounds(banner, element);
        return $"{rect.X:0},{rect.Y:0} {rect.Width:0}×{rect.Height:0}";
    }

    private static Rect StoreCarouselBounds(FrameworkElement container, FrameworkElement element) =>
        element.TransformToVisual(container).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));

    /// <summary>常态帧：字块、片名、播放键、大推荐读数、渐变淡端、圆角落在哪层，以及两条自检读数本身。</summary>
    private static void RequireStoreCarousel(string label, HomePage home, HomeBanner banner)
    {
        var hero = StoreCarouselBounds(banner, Get<Border>(banner, "HeroClip"));
        var info = StoreCarouselBounds(banner, Get<StackPanel>(banner, "Info"));
        Require(Math.Abs(info.X - hero.X - 36) < 0.5, $"[{label}] 字块离主卡左沿 {info.X - hero.X:0}，应为 36");
        var title = Get<TextBlock>(banner, "TitleText");
        Require(Math.Abs(title.FontSize - 26) < 0.01,
            $"[{label}] 商店主卡片名 {title.FontSize:0}，应走设置子页标题那一档 26");
        var play = Get<Button>(banner, "PlayButton");
        Require(Math.Abs(play.ActualHeight - 36) < 0.5 && Math.Abs(play.CornerRadius.TopLeft - 16) < 0.01,
            $"[{label}] 商店主卡播放键 {play.ActualWidth:0}×{play.ActualHeight:0}、圆角 {play.CornerRadius.TopLeft:0}，应为 36 高、圆角 16");

        var shade = (Windows.UI.Color)banner.Resources["EgBannerShadeClearColor"];
        var ink = (Windows.UI.Color)banner.Resources["EgBannerPageColor"];
        Require(shade.A == 0 && shade.R == ink.R && shade.G == ink.G && shade.B == ink.B,
            $"[{label}] 渐变淡端 {shade} 不是深墨 {ink} 的全透明版");
        var right = ((LinearGradientBrush)Get<Border>(banner, "RightShade").Background).GradientStops;
        Require(right[1].Color == shade && right[2].Color == shade, $"[{label}] 右缘渐变的淡端不是同色全透明");
        if (Get<Grid>(banner, "Rail").Visibility == Visibility.Visible)
        {
            foreach (var name in new[] { "RailBigSurface", "RailSmallSurfaceA", "RailSmallSurfaceB" })
            {
                var scrim = ((Grid)Get<Border>(banner, name).Child).Children.OfType<Border>().Single();
                var stops = ((LinearGradientBrush)scrim.Background).GradientStops;
                Require(stops[0].Color == shade && stops[^1].Color == ink, $"[{label}] {name} 的渐变还从透明白起（会起雾）");
            }

            var big = Get<BannerSlide?[]>(banner, "_railSlides")[0];
            var caption = Get<TextBlock>(banner, "RailBigCaption");
            Require(big is not null && caption.Visibility == Visibility.Visible && caption.Text == big.Caption
                    && caption.Text.Contains(big.Item.ProductionYear?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "?",
                        StringComparison.Ordinal),
                $"[{label}] 大推荐卡没有那一行读数：「{caption.Text}」/「{big?.Caption}」");
            var titleBox = StoreCarouselBounds(banner, Get<TextBlock>(banner, "RailBigTitle"));
            var captionBox = StoreCarouselBounds(banner, caption);
            var card = StoreCarouselBounds(banner, Get<Button>(banner, "RailBigCard"));
            Require(captionBox.Y >= titleBox.Y + titleBox.Height - 0.5 && captionBox.Y + captionBox.Height <= card.Y + card.Height - 13.5,
                $"[{label}] 大推荐卡读数没有排在片名下、卡底留边之上：片名 {titleBox}、读数 {captionBox}、卡 {card}");
        }

        var outer = Get<Border>(home, "BannerCard").CornerRadius;
        Require(HomePage.StoreCornersHold(banner.Layout, outer, banner.CardCornerRadius),
            $"[{label}] 商店版式的圆角没落在主卡上：外圈 {outer.TopLeft:0}、主卡 {banner.CardCornerRadius.TopLeft:0}");
        Require(home.FindName("BannerGlow") is null && home.FindName("BannerGlowBrush") is null,
            $"[{label}] 轮播外侧仍有光晕层");
        var store = banner.StoreRead();
        Require(store.Ok, $"[{label}] 商店接线自检没通过：{store.Detail}");
        var type = banner.TypeRead();
        Require(type.Ok, $"[{label}] 轮播版式自检没通过：{type.Detail}");
    }

    /// <summary>悬停帧：两颗圆键的圆心落在主卡左右沿的中线上，悬停量程盖住伸出卡外的那半颗。</summary>
    private static void RequireStoreCarouselArrows(string label, HomeBanner banner)
    {
        var hero = StoreCarouselBounds(banner, Get<Border>(banner, "HeroClip"));
        var prev = StoreCarouselBounds(banner, Get<Button>(banner, "PrevButton"));
        var next = StoreCarouselBounds(banner, Get<Button>(banner, "NextButton"));
        var scope = StoreCarouselBounds(banner, Get<Border>(banner, "HoverScope"));
        static double Across(Rect rect) => rect.X + rect.Width / 2;
        static double Down(Rect rect) => rect.Y + rect.Height / 2;
        Require(Math.Abs(Across(prev) - hero.X) < 1 && Math.Abs(Across(next) - (hero.X + hero.Width)) < 1
                && Math.Abs(Down(prev) - Down(hero)) < 1 && Math.Abs(Down(next) - Down(hero)) < 1,
            $"[{label}] 翻页圆键没有骑在主卡左右沿的中线上：主卡 {hero}、左键 {prev}、右键 {next}");
        Require(scope.X <= prev.X + 0.5 && scope.X + scope.Width >= next.X + next.Width - 0.5
                && scope.Y <= hero.Y + 0.5 && scope.Y + scope.Height >= hero.Y + hero.Height - 0.5,
            $"[{label}] 悬停量程没有盖住伸出卡外的半颗键：量程 {scope}、左键 {prev}、右键 {next}");
    }

    /// <summary>
    /// 宽档：自检读数各拒绝一次错误状态（播放键换回整宽那支、片名写死 36、外圈又剪圆角），沉浸通栏的圆角 0
    /// 让圆键站回卡内，最后跑一遍自检里那条 <see cref="HomeBanner.Probe"/>。每一步都恢复原状。
    /// </summary>
    private static async Task<string> StoreCarouselRejectsAsync(HomePage home, HomeBanner banner)
    {
        var play = Get<Button>(banner, "PlayButton");
        play.Style = (Style)banner.Resources["EgBannerPlayStyle"];
        var wrongPlay = banner.StoreRead();
        Require(!wrongPlay.Ok, "商店接线自检没有拒绝整宽版式的播放键：" + wrongPlay.Detail);
        banner.Resize(banner.ActualWidth);
        Require(banner.StoreRead().Ok, "重摆之后商店接线没有恢复");

        var title = Get<TextBlock>(banner, "TitleText");
        title.FontSize = 36;
        var wrongType = banner.TypeRead();
        Require(!wrongType.Ok, "轮播版式自检没有拒绝 36 号片名：" + wrongType.Detail);
        title.ClearValue(TextBlock.FontSizeProperty);
        Require(banner.TypeRead().Ok, "清掉本地字号后轮播版式没有恢复");

        Require(!HomePage.StoreCornersHold(CarouselLayout.Store, new CornerRadius(16), banner.CardCornerRadius),
            "圆角自检没有拒绝商店版式外圈再剪一道");

        var cards = (CornerRadius)Application.Current.Resources["EgCardCornerRadius"];
        banner.SetCardCornerRadius(new CornerRadius(0));
        await LayoutAsync(home);
        var hero = StoreCarouselBounds(banner, Get<Border>(banner, "HeroClip"));
        var prev = StoreCarouselBounds(banner, Get<Button>(banner, "PrevButton"));
        var info = StoreCarouselBounds(banner, Get<StackPanel>(banner, "Info"));
        var inside = banner.StoreRead();
        Require(inside.Ok && prev.X >= hero.X + 9.5 && Math.Abs(info.X - hero.X - 60) < 0.5,
            $"沉浸通栏时圆键没有站回卡内、字块没让出窄栏：主卡 {hero}、左键 {prev}、字块 {info}；{inside.Detail}");
        banner.SetCardCornerRadius(cards);
        await LayoutAsync(home);
        var restored = banner.StoreRead();
        Require(restored.Ok, "拨回圆角卡后圆键没有骑回卡沿：" + restored.Detail);

        banner.ApplyLayout(CarouselLayout.Full);
        Require(home.FindName("BannerGlow") is null, "整宽版式出现外侧光晕");
        banner.ApplyLayout(CarouselLayout.Store);
        await LayoutAsync(home);
        await UntilAsync(() => StoreCarouselPainted(banner), 400);
        Require(home.FindName("BannerGlow") is null, "恢复商店版式后出现外侧光晕");

        var probe = HomeBanner.Probe();
        Require(probe.Ok, "自检「主页轮播」没通过：" + probe.Detail);
        return $"[wide-rejects] {wrongPlay.Detail}｜{wrongType.Detail}｜{inside.Detail}｜{restored.Detail}｜"
            + $"{banner.TypeRead().Detail}｜主页轮播：{probe.Detail}";
    }

    /// <summary>
    /// 五张剧照五种色调：左右两端各一种底色、中右一团亮光和右半几道斜纹，截图里分得出哪张在哪一格，
    /// 也看得出主卡和大推荐左侧的文字托底压没压住亮部。
    /// </summary>
    private static async Task<byte[]> StoreCarouselPictureAsync(int index)
    {
        int[][] palette = index switch
        {
            0 => [[8, 40, 48], [20, 92, 104], [96, 224, 206]],
            1 => [[64, 30, 18], [152, 82, 30], [250, 192, 96]],
            2 => [[28, 58, 140], [36, 40, 66], [122, 182, 255]],
            3 => [[178, 22, 60], [244, 238, 244], [232, 64, 142]],
            _ => [[20, 50, 26], [62, 140, 62], [204, 240, 124]]
        };
        const int width = 1280, height = 720;
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var along = x / (double)(width - 1);
                var dx = (x - width * 0.68) / (height * 0.32);
                var dy = (y - height * 0.5) / (height * 0.32);
                var light = Math.Max(0, 1 - Math.Sqrt(dx * dx + dy * dy)) * 0.85;
                var stripe = x > width / 2 && (x + y) / 48 % 2 == 0 ? 20 : 0;
                var at = (y * width + x) * 4;
                for (var channel = 0; channel < 3; channel++)
                {
                    var rgb = 2 - channel;
                    var ground = palette[0][rgb] + (palette[1][rgb] - palette[0][rgb]) * along;
                    pixels[at + channel] = (byte)Math.Clamp(ground + (palette[2][rgb] - ground) * light + stripe, 0, 255);
                }
                pixels[at + 3] = 255;
            }
        }
        return await EncodeStoreCarouselAsync(pixels, width, height);
    }

    /// <summary>一枚透明底的匿名徽标：三道白色横块，只用来看主卡上徽标那一行怎么摆。</summary>
    private static async Task<byte[]> StoreCarouselLogoAsync()
    {
        const int width = 480, height = 140;
        var pixels = new byte[width * height * 4];
        foreach (var (left, top, right, bottom) in new[] { (0, 20, 300, 70), (0, 86, 420, 120), (320, 20, 470, 70) })
        {
            for (var y = top; y < bottom; y++)
            {
                for (var x = left; x < right; x++)
                {
                    var at = (y * width + x) * 4;
                    pixels[at] = pixels[at + 1] = pixels[at + 2] = pixels[at + 3] = 255;
                }
            }
        }
        return await EncodeStoreCarouselAsync(pixels, width, height);
    }

    private static async Task<byte[]> EncodeStoreCarouselAsync(byte[] pixels, int width, int height)
    {
        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, (uint)width, (uint)height, 96, 96, pixels);
        await encoder.FlushAsync();
        stream.Seek(0);
        using var reader = new DataReader(stream);
        await reader.LoadAsync((uint)stream.Size);
        var bytes = new byte[stream.Size];
        reader.ReadBytes(bytes);
        return bytes;
    }
}
