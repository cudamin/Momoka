using Momoka.Emby;
using Momoka.Shell.Views;
using Momoka.Shell.Presentation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    /// <summary>真实外壳商店详情的封面左、上间距及正文对齐；仅使用匿名夹具。</summary>
    private async Task DetailCoverGapAsync()
    {
        using var fixture = await CreateFixture().SelectDefaultAsync();
        if (_window!.IsMaximized) _window.ToggleMaximize();
        await SettleAsync();
        var poster = await FixtureImageAsync(400, 600);
        var backdrop = await FixtureImageAsync(1600, 900);
        var logo = await FixtureImageAsync(800, 200);
        var series = Series();
        series.Name = "离线等距测试剧集";
        series.Overview = ResponsiveOverview;
        series.Genres = ["动画", "喜剧"];
        series.ProductionYear = 2014;
        series.CommunityRating = 7.2f;
        series.OfficialRating = "TV-14";
        series.People = [new() { Id = "person", Name = "离线演员", Type = "Actor", PrimaryImageTag = "fixture" }];
        series.BackdropImageTags.Add("fixture");
        series.ImageTags["Primary"] = "fixture";
        series.ImageTags["Logo"] = "fixture";
        var episode = Episode("a");
        episode.RunTimeTicks = TimeSpan.FromMinutes(24).Ticks;
        episode.UserData = new() { PlaybackPositionTicks = TimeSpan.FromMinutes(3).Ticks };
        episode.MediaSources =
        [
            new()
            {
                Id = "offline", Size = 461L * 1024 * 1024, Container = "mkv",
                MediaStreams =
                [
                    new() { Index = 0, Type = "Video", Codec = "av1", Width = 1920, Height = 1080 },
                    new() { Index = 1, Type = "Audio", DisplayTitle = "OPUS stereo", IsDefault = true },
                    new() { Index = 2, Type = "Subtitle", DisplayTitle = "自动（由 mpv 决定）", IsDefault = true }
                ]
            }
        ];
        fixture.Transport.Reply = DetailReplies([series], path =>
            path.Contains("/Primary", StringComparison.Ordinal) ? poster
            : path.Contains("/Logo", StringComparison.Ordinal) ? logo : backdrop, episode, (2, "similar"));
        var shell = new ShellPage();
        shell.Attach(fixture.Services);
        Field(shell, "_window", _window);
        _root.Children.Add(shell);
        var readings = new List<string>();
        try
        {
            await (Task)Call(shell, "EnterShellAsync")!;
            await UntilAsync(() => shell.ActiveContentReady);
            shell.OpenDetail(DetailRequest.For(fixture.Services, series));
            var page = (DetailPage)Get<Frame>(shell, "ContentFrame").Content;
            page.AttachWindow(_window);
            await UntilAsync(() => page.IsReady && page.ViewModel.StillImage is not null && page.ViewModel.PlateImage is not null
                && page.ViewModel.CastVisibility == Visibility.Visible && page.ViewModel.SimilarVisibility == Visibility.Visible);
            shell.SetTitleStrip(TitleStrip.OnScrim);
            var visit = 0;
            foreach (var width in new[] { 1280, 1100, 1024, 1280 })
            {
                await LayoutAtClientSizeAsync(shell, width, 900);
                await LayoutAsync(shell);
                Call(_window, "MoveToScreen", _options.Screen);
                await LayoutAsync(shell);
                Require(page.ViewModel.StoreMode && Get<Grid>(shell, "TrailBar").Visibility == Visibility.Collapsed,
                    "商店详情不应留出面包屑行");
                var cover = Get<Border>(page, "PosterStill");
                var box = Bounds(cover, shell);
                var origin = Bounds(Get<Grid>(page, "StoreScrollContent"), shell);
                var prose = Bounds(Get<TextBlock>(page, "Overview"), shell);
                var hero = Bounds(Get<Grid>(page, "HeroContent"), shell);
                var canvas = Bounds(page, shell);
                var inset = DetailHero.StorePageInset(page.ViewModel.PageWidth) + page.ViewModel.ContentGutterWidth;
                bool CoverAligned(Windows.Foundation.Rect rect) => Math.Abs(rect.Left - canvas.Left - inset) < 1
                    && Math.Abs(rect.Top - hero.Top) < 1 && rect.Top > origin.Top
                    && Math.Abs(rect.Top - origin.Top - DetailHero.StoreHeroInsetTop(page.ViewModel.PageWidth)) < 1;
                Require(CoverAligned(box), $"{width} 封面、头部和标题行留白错误：封面 {box}，页面 {canvas}，头部 {hero}，正文 {origin}，左距 {inset}");
                Require(Math.Abs(prose.Left - box.Left) < 1, $"{width} 剧情未与封面左沿对齐");
                var sheet = Get<StackPanel>(page, "BodySheet");
                var sheetRight = Bounds(sheet, shell).Right;
                // 商店正文的标题、货架和表格在卡片描边内再让 24 DIP。
                bool Aligned(StackPanel panel, FrameworkElement child)
                {
                    var border = panel.BorderThickness;
                    var content = Bounds(child, shell);
                    return Math.Abs(sheet.Padding.Left - sheet.Padding.Right) < 1
                        && Math.Abs(content.Left - border.Left - box.Left - 24) < 1
                        && Math.Abs(sheetRight - content.Right - border.Right - sheet.Padding.Right - 24) < 1;
                }
                var episodePanel = Get<StackPanel>(page, "EpisodePanel");
                var head = Get<ShelfHead>(page, "EpisodeHead");
                var strip = Get<ShelfStrip>(page, "EpisodeStrip");
                Require(Aligned(episodePanel, head) && Aligned(episodePanel, strip),
                    $"{width} 集列表未和封面对齐：封面 {box.Left}，标题 {Bounds(head, shell)}，货架 {Bounds(strip, shell)}，描边 {episodePanel.BorderThickness}");
                var panels = sheet.Children.OfType<StackPanel>().Where(panel => panel.Visibility == Visibility.Visible).ToArray();
                Require(panels.Length == 5, $"下方五个组件未全部装载：{panels.Length}");
                foreach (var bodyPanel in panels)
                {
                    var bodyHead = Descendants(bodyPanel).OfType<ShelfHead>().First();
                    Require(Aligned(bodyPanel, bodyHead), $"{width} {bodyPanel.Name} 标题未对齐封面");
                    Require(Math.Abs(sheetRight - Bounds(bodyPanel, shell).Right - sheet.Padding.Right) < 1
                        && Math.Abs(Bounds(bodyPanel, shell).Left - Bounds(sheet, shell).Left - sheet.Padding.Left) < 1,
                        $"{width} {bodyPanel.Name} 右侧留白未与左侧一致");
                    // 侧栏占据独立的窗口宽度，量详情页自身的左右留白。
                    var shellWidth = page.ActualWidth;
                    Require(Math.Abs(Bounds(bodyHead, page).Left - (shellWidth - Bounds(bodyHead, page).Right)) < 1,
                        $"{width} {bodyPanel.Name} 页面左右空位不等：左 {Bounds(bodyHead, page).Left:0.##}，"
                            + $"右 {shellWidth - Bounds(bodyHead, page).Right:0.##}");
                    foreach (var row in Descendants(bodyPanel).OfType<ShelfStrip>())
                    {
                        Require(Aligned(bodyPanel, row)
                            && Math.Abs(Get<ScrollView>(row, "Scroller").ViewportWidth - row.ActualWidth) < 1,
                            $"{width} {bodyPanel.Name} 卡片左右沿或滚动视口未展开");
                    }
                    readings.Add($"{width} {bodyPanel.Name}: 页面左距={Bounds(bodyHead, page).Left:0.##}，右距={shellWidth - Bounds(bodyHead, page).Right:0.##}，描边={bodyPanel.BorderThickness.Left}/{bodyPanel.BorderThickness.Right}");
                }
                var infoPanel = Get<StackPanel>(page, "InfoPanel");
                var infoTable = Get<ItemsRepeater>(page, "InfoTable");
                Require(Aligned(infoPanel, infoTable), $"{width} 信息表左右留白未对齐");
                readings.Add($"{width}: 左距={box.Left - canvas.Left:0.##}，上距={box.Top - origin.Top:0.##}，封面顶={box.Top:0.##}，正文顶={origin.Top:0.##}，头部顶={hero.Top:0.##}，剧情左={prose.Left:0.##}");
                if (visit++ == 0)
                {
                    var finalPadding = sheet.Padding;
                    var finalHead = Bounds(head, shell);
                    try
                    {
                        sheet.Padding = new Thickness(finalPadding.Left, finalPadding.Top, finalPadding.Right + 40, finalPadding.Bottom);
                        await LayoutAsync(shell);
                        var oldHead = Bounds(head, shell);
                        Require(!Aligned(episodePanel, head) && Math.Abs(oldHead.Left - finalHead.Left) < 1
                            && Math.Abs(finalHead.Right - oldHead.Right - 40) < 1,
                            "旧正文右侧空位没有被对称留白检查拒绝");
                        readings.Add($"旧正文: 左距={oldHead.Left:0.##}，右距={sheetRight - oldHead.Right:0.##}；右侧扩展={finalHead.Right - oldHead.Right:0.##}");
                        await SaveProbeScreenAsync("detail-body-alignment-before.png");
                    }
                    finally { sheet.Padding = finalPadding; }
                    await LayoutAsync(shell);
                    Require(Aligned(episodePanel, head) && Math.Abs(Bounds(head, shell).Left - finalHead.Left) < 1
                        && Math.Abs(Bounds(head, shell).Right - finalHead.Right) < 1,
                        "正文反例后左右沿没有恢复");
                    await SaveProbeScreenAsync("detail-body-alignment-after.png");
                    var bodyScroll = Get<ScrollView>(page, "Body");
                    foreach (var bodyPanel in panels)
                    {
                        await ScrollProbeAsync(bodyScroll, Bounds(bodyPanel, (UIElement)bodyScroll.Content).Top);
                        await LayoutAsync(shell);
                        await SaveProbeScreenAsync($"detail-body-alignment-{bodyPanel.Name}.png");
                    }
                    await ScrollProbeAsync(bodyScroll, 0);
                    await LayoutAsync(shell);
                    var heroContent = Get<Grid>(page, "HeroContent");
                    var finalInset = heroContent.Margin;
                    try
                    {
                        heroContent.Margin = new Thickness(finalInset.Left, finalInset.Top + 16, finalInset.Right, finalInset.Bottom);
                        await LayoutAsync(shell);
                        Require(!CoverAligned(Bounds(cover, shell)), "封面上移/下移反例未被拒绝");
                        await SaveProbeScreenAsync("detail-cover-gap-before.png");
                    }
                    finally { heroContent.Margin = finalInset; }
                    await LayoutAsync(shell);
                    Require(CoverAligned(Bounds(cover, shell)), "反例后封面顶未恢复");
                }
                await SaveProbeScreenAsync($"detail-cover-gap-{width}.png");
            }
            Require(fixture.Actions.Plays == 0, "封面等距检查意外请求播放");
        }
        finally
        {
            try { File.WriteAllLines(Path.Combine(_options.Paths.LogDirectory, "detail-cover-gap.txt"), readings); }
            finally
            {
                RemoveProbeShell(shell);
            }
        }
    }
}
