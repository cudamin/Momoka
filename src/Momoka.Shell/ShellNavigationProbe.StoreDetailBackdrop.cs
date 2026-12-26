using System.Runtime.InteropServices.WindowsRuntime;
using Momoka.Emby;
using Momoka.Shell.Interop;
using Momoka.Shell.Views;
using Momoka.Theming;
using Windows.Foundation;
using Momoka.Shell.Presentation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    /// <summary>真实详情页、匿名图片与首卡；仅布局预告控件占位，不创建任何播放或网页后端。</summary>
    private async Task StoreDetailBackdropAsync()
    {
        using var fixture = await CreateFixture().SelectDefaultAsync();
        var savedTheme = ThemeHost.Current.Id;
        var motion = HomeMotion.PreferenceEnabled;
        var frame = new Frame();
        var reads = new List<object>();
        try
        {
            HomeMotion.ApplyPreference(false);
            var poster = await FixtureImageAsync(400, 600);
            var backdrop = await StoreBackdropFixtureAsync(ambient: true);
            var series = Series();
            series.Name = "商店详情";
            series.ImageTags["Logo"] = "store-logo";
            series.CommunityRating = 7.7f;
            series.ProductionYear = 2024;
            series.RunTimeTicks = TimeSpan.FromMinutes(23).Ticks;
            series.Overview = "首字完整。" + string.Concat(Enumerable.Repeat(ResponsiveOverview, 8));
            series.People = [new() { Id = "store-director", Name = "离线导演", Type = "Director" }];
            series.ImageTags["Primary"] = "store-poster";
            series.BackdropImageTags = ["store-backdrop"];
            var episode = Episode("a");
            episode.MediaSources =
            [
                new() { Id = "store-source-a", Container = "mkv", MediaStreams =
                    [new() { Index = 0, Type = "Video", Codec = "h264", Width = 1920, Height = 1080 }] },
                new() { Id = "store-source-b", Container = "mkv", MediaStreams =
                    [new() { Index = 0, Type = "Video", Codec = "h264", Width = 1280, Height = 720 }] }
            ];
            series.MediaSources = episode.MediaSources;
            fixture.Transport.Reply = DetailReplies([series, episode], DetailImages(poster, backdrop), episode);
            ShellPrefs.ApplyAppearance(fixture.Settings.Ui);
            _root.Children.Add(frame);
            Require(frame.Navigate(typeof(DetailPage), DetailRequest.For(fixture.Services, series)), "商店顶部检查导航失败");
            var page = (DetailPage)frame.Content;
            page.SetStorePreviewActive(false);
            page.AttachWindow(_window!);
            await UntilAsync(() => page.IsReady && page.IsLoaded && page.ViewModel.HeroImage is not null
                && page.ViewModel.StillImage is not null && Get<bool>(page, "_appearanceObserved"));
            var canvas = Get<Grid>(page, "StoreScrollContent");
            var scroll = Get<ScrollView>(page, "Body");
            var overview = Get<TextBlock>(page, "Overview");
            foreach (var width in new[] { 1240, 1088, 1024, 922, 1500, 760, 360, 1240 })
            {
                await ResizeResponsiveAsync(page, width, 900);
                await ScrollProbeAsync(scroll, 0);
                await LayoutAsync(page);
                Call(page, "LayoutStoreTrailer");
                // 连同隐藏的预告视口量实际边距；只有匿名空容器，绝不启动素材。
                var trailer = Get<Grid>(page, "StoreTrailerHost");
                trailer.Visibility = Visibility.Visible;
                await LayoutAsync(page);
                var picture = Get<Grid>(page, "StoreBackdrop");
                var acrylic = Get<Grid>(page, "StoreBackdropAcrylic");
                var pictureBox = Bounds(picture, canvas);
                var pictureGap = canvas.ActualWidth - pictureBox.Right;
                var trailerGap = canvas.ActualWidth - Bounds(trailer, canvas).Right;
                var acrylicGap = acrylic.Visibility == Visibility.Visible
                    ? canvas.ActualWidth - Bounds(acrylic, canvas).Right : pictureGap;
                StoreDetailProbeEvidence.RequireViewport(page.ActualWidth, page.ViewModel.PageWidth,
                    DetailHero.StoreBackdropWidth(page.ActualWidth), picture.ActualWidth,
                    pictureGap, acrylicGap, trailerGap, DetailHero.StorePreviewEdgeGap(page.ActualWidth));
                Require(Math.Abs(page.ActualWidth - width) < 1.5
                    && Math.Abs(_window!.ClientSize.Width / _root.XamlRoot.RasterizationScale - width) < 1.5,
                    "商店顶部检查没有取得目标实际页宽与客户区宽");
                trailer.Visibility = Visibility.Collapsed;
                var cover = Get<Border>(page, "PosterStill");
                // 2026-11-15 用户令「增加详情页/订阅详情页上方的空位」：封面从内容区上沿往下起排。
                // 2026-11-17 用户令「窄窗口出现亚克力背景时候组件整体向上移一点，左边跟上面的间距要一致」：
                // 宽版式仍是 StoreHeroTop，窄档（亚克力那一档）与左右留白同值。
                var coverTop = Bounds(cover, canvas).Top;
                var coverTopExpect = DetailHero.StoreHeroInsetTop(page.ViewModel.PageWidth);
                Require(Math.Abs(coverTop - coverTopExpect) < 1.5,
                    $"商店详情封面没有按当前档次的上留白起排：{coverTop:0.#} 对 {coverTopExpect:0.#}");
                var details = Get<StackPanel>(page, "StoreHeroDetails");
                var firstCard = Get<StackPanel>(page, "EpisodePanel");
                Require(firstCard.Visibility == Visibility.Visible && firstCard.ActualHeight > 0, "没有可量的正文首卡");
                StoreDetailProbeEvidence.RequireClearance(Bounds(cover, canvas).Bottom, Bounds(details, canvas).Top,
                    Bounds(details, canvas).Bottom, pictureBox.Bottom, 0, Bounds(firstCard, canvas).Top, DetailHero.StorePreviewGap);
                RequireStoreHeroAlignment(page);
                StoreDetailProbeEvidence.RequireOverview(overview.MaxLines, 2, overview.IsTextTrimmed,
                    new[] { "OverviewPanel", "PickerPanel", "CompactBlock" }
                        .All(name => Get<StackPanel>(page, name).CornerRadius == default));
                var more = Get<HyperlinkButton>(page, "DetailReadMoreButton");
                Require(more.Visibility == Visibility.Collapsed, "简洁模式仍有阅读更多按钮");
                var tip = ToolTipService.GetToolTip(overview) as ToolTip;
                Require(tip is { Visibility: Visibility.Visible, Content: TextBlock text }
                    && text.Text == overview.Text && text.TextWrapping == TextWrapping.Wrap,
                    "折叠剧情没有保留原生全文提示");
                Require(overview.Text.StartsWith("首字完整。", StringComparison.Ordinal)
                    && overview.TextTrimming == TextTrimming.CharacterEllipsis, "匿名长简介没有保留首字或省略语义");
                var pictureMask = ReadStoreMask(page, "StoreBackdropMask");
                var ambientMask = ReadStoreMask(page, "StoreAmbientMask");
                StoreDetailProbeEvidence.RequireMask(pictureMask);
                StoreDetailProbeEvidence.RequireAmbientMask(ambientMask);
                var ambientBrush = Get<Border>(page, "StoreBackdropSides").Background as ImageBrush;
                Require(ambientBrush?.ImageSource is WriteableBitmap, "多色环境底未挂到实际页面");
                var ambientBitmap = (WriteableBitmap)ambientBrush!.ImageSource;
                var ambientPixels = ambientBitmap.PixelBuffer.ToArray();
                StoreDetailProbeEvidence.RequireAmbient(ambientPixels, ambientBitmap.PixelWidth, ambientBitmap.PixelHeight);
                var reference = new RenderTargetBitmap();
                await reference.RenderAsync(overview);
                var referencePixels = (await reference.GetPixelsAsync()).ToArray();
                var glyphBox = Bounds(overview, _root);
                var scale = _root.XamlRoot.RasterizationScale;
                var screen = await CaptureStoreDetailFrameAsync(width);
                var glyph = StoreDetailProbeEvidence.ReadGlyph(referencePixels, reference.PixelWidth, reference.PixelHeight,
                    screen.Bytes, screen.Width, screen.Height, (int)Math.Round(glyphBox.Left * scale), (int)Math.Round(glyphBox.Top * scale),
                    Math.Min(reference.PixelWidth, (int)Math.Ceiling(overview.FontSize * scale)),
                    Math.Min(reference.PixelHeight, (int)Math.Ceiling(overview.LineHeight * scale)));
                reads.Add(new
                {
                    width,
                    pageWidth = page.ActualWidth,
                    canvasWidth = canvas.ActualWidth,
                    pictureBox,
                    pictureGap,
                    acrylicGap,
                    trailerGap,
                    firstCard = Bounds(firstCard, canvas),
                    cover = Bounds(cover, canvas),
                    details = Bounds(details, canvas),
                    overview = Bounds(overview, canvas),
                    lines = overview.MaxLines,
                    overview.IsTextTrimmed,
                    pictureMask,
                    ambientMask,
                    glyph,
                    screen.Stable,
                    theme = savedTheme,
                    localPlayback = false
                });
                StoreDetailProbeEvidence.RequireGlyph(glyph);
                // 2026-12-21：触发线收到图高 90% 后，1088/1024/922 的首行中线进入底部 10% 渐隐带，剧情向右延展；
                // 1240 图底 428、触发线 385.2，首行中线 377 仍压在图高约 88% 的清晰画面里，保持 520；
                // 1500 首行仍压在图高约 72% 的清晰画面上保持 520；760/360 窄窗保持原宽。922 同时验证新宽窄断点（921.6）下仍走宽版式。
                RequireOverviewWidth(overview, canvas, pictureBox, width is 1088 or 1024 or 922);
                if (width == 1240) await StoreTrailerClearanceAsync(page, canvas, firstCard, reads);
            }
            // 2026-12-21 沉浸模式退役：商店版式成为唯一档位，不再有退出/回到商店模式的往返。
            RequireStoreHeroAlignment(page);
            Require(Get<Grid>(page, "StoreBackdrop").Visibility == Visibility.Visible
                && Get<StoreBackdropFade>(page, "_storeBackdropFade").IsActive, "商店版式没有显示顶部背景");
            foreach (var light in new[] { true, false })
            {
                // 只注入有效配色，不改Windows应用模式；真实系统通知验证留在系统主题批次。
                typeof(ThemeHost).GetMethod("ApplyResolved", System.Reflection.BindingFlags.NonPublic
                    | System.Reflection.BindingFlags.Static)!.Invoke(null, [UiThemes.System(!light)]);
                await LayoutAsync(page);
                var shade = Get<Border>(page, "StoreShadeAcross").Background;
                Require(IsStoreShade(shade, !light), "深浅切换后没有使用本档的对称遮罩");
                Require(!IsStoreShade(shade, light), "遮罩检查未拒绝另一档");
                await CaptureStoreDetailFrameAsync(light ? 1241 : 1242);
                if (light)
                    Require(overview.Foreground is SolidColorBrush ink && ink.Color == ThemeHost.ToColor(ThemeHost.Current.Colors.Text)
                        && Get<Button>(page, "ColumnMoreButton").Foreground is SolidColorBrush buttonInk
                        && buttonInk.Color == ThemeHost.ToColor(ThemeHost.Current.Colors.Text), "浅色商店正文或按钮仍使用白墨");
            }

            // 缺少背景图和缩略图时，商店宽版详情按艺术图档回退；该回退不写全局选择。
            // 使用全新匿名剧集，明确只给海报和艺术图，避免前一条目的背景标签或缓存进入此场景。
            var fallback = Series();
            fallback.Id = "store-no-backdrop-fallback";
            fallback.Name = "无背景图回退验证";
            fallback.ImageTags["Primary"] = "fallback-poster";
            fallback.ImageTags["Art"] = "fallback-art";
            Require(ItemArtwork.Hero(fallback).Count == 0, "回退夹具意外带有背景图候选");
            fixture.Settings.Ui.StoreCornerArt = false;
            fixture.Transport.Reply = DetailReplies([fallback], DetailImages(poster, backdrop));
            Require(frame.Navigate(typeof(DetailPage), DetailRequest.For(fixture.Services, fallback)),
                "无背景艺术图回退检查导航失败");
            var fallbackPage = (DetailPage)frame.Content;
            fallbackPage.SetStorePreviewActive(false);
            fallbackPage.AttachWindow(_window!);
            await UntilAsync(() => fallbackPage.IsReady && fallbackPage.IsLoaded
                && fallbackPage.ViewModel.StillImage is not null && fallbackPage.ViewModel.CornerImage is not null
                && Get<bool>(fallbackPage, "_appearanceObserved"));
            await ResizeResponsiveAsync(fallbackPage, 1240, 900);
            await LayoutAsync(fallbackPage);
            Require(!fixture.Settings.Ui.StoreCornerArt && fallbackPage.ViewModel.StoreArtSelected,
                "缺背景回退覆盖或写入了用户的艺术图设置");
            Require(fallbackPage.ViewModel.HeroImage is null
                && Get<Grid>(fallbackPage, "StoreBackdrop").Visibility == Visibility.Collapsed,
                "无背景回退仍显示了剧照层");
            Require(Get<Border>(fallbackPage, "StoreArt").Visibility == Visibility.Visible,
                "宽版式无背景媒体没有显示已加载的艺术图");
            Require(Get<Border>(fallbackPage, "StoreArtWash").Visibility == Visibility.Visible,
                "宽版式艺术图回退没有显示顶部取色底");
            Require(Get<Grid>(fallbackPage, "StoreBackdropAcrylic").Visibility == Visibility.Collapsed,
                "无背景艺术图回退留下了背景亚克力层");
            await SaveProbeScreenAsync("store-detail-no-backdrop-artwork-fallback-screen.png");

            Require(fixture.Actions.Plays == 0 && !fixture.Transport.Requests.Any(request => request.Contains("/Playing", StringComparison.Ordinal)),
                "商店顶部布局检查意外播放或上报");
            Require(Get<Windows.Media.Playback.MediaPlayer?>(page.StoreTrailer, "_storeTrailerPlayer") is null
                && Get<StoreYouTubePreview?>(page.StoreTrailer, "_storeYouTube") is null, "布局占位意外创建预告后端");
        }
        finally
        {
            try { await WritePerformanceEvidenceAsync("store-detail-backdrop.json", new { reads, localPlayback = false, realServer = false }); }
            finally
            {
                StoreDetailProbeEvidence.Cleanup(
                    () => (frame.Content as IShellContent)?.Release(),
                    () => _root.Children.Remove(frame),
                    () => ShellPrefs.ApplyAppearance(new()),
                    () => HomeMotion.ApplyPreference(motion),
                    () => ThemeHost.Apply(savedTheme));
            }
        }
    }

    private static void RequireOverviewWidth(TextBlock text, Grid canvas, Rect picture, bool mustExpand)
    {
        var box = Bounds(text, canvas);
        var below = DetailHero.OverviewBelowBackdrop(box.Top, text.LineHeight, picture.Bottom);
        var message = $"{text.Name} 页宽 {canvas.ActualWidth}，图底 {picture.Bottom}，剧情顶 {box.Top}，实际宽 {box.Width}";
        Require(picture.Height > 0 && box.Width > 0 && text.MaxLines == 2 && text.IsTextTrimmed, message);
        Require(!mustExpand || below, "夹具没有覆盖图底渐隐带内布局：" + message);
        Require(below == mustExpand, "剧情宽度与背景图底边位置不符：" + message);
        Require(below ? box.Width > 520 && box.Width <= 760 : box.Width <= 520, message);
        Require(box.Right <= canvas.ActualWidth - box.Left + 1, "剧情超出正文右沿：" + message);
    }

    private async Task SubscriptionOverviewWidthAsync()
    {
        using var server = new SubscriptionProbeServer { Poster = await StoreBackdropFixtureAsync(true), SeriesOverview = ResponsiveOverview };
        var (settings, service) = SubscriptionService(server);
        using var ownedService = service;
        using var preferences = new Momoka.Services.SettingsService(null!, settings);
        var subscription = (await service.SubscriptionsAsync(CancellationToken.None)).First(item => item.IsSeries);
        var page = new MoviePilotSubscriptionPage();
        _root.Children.Add(page);
        try
        {
            page.Attach(new(service, subscription, Settings: preferences));
            var media = page.MediaViewModel;
            await UntilAsync(() => media.IsReady && page.ViewModel.IsReady && media.Backdrop is not null);
            var canvas = Get<Grid>(page, "StoreScrollContent");
            var text = Get<TextBlock>(page, "HeroOverviewText");
            var image = Get<Grid>(page, "StoreBackdrop");
            var tagline = media.Tagline;
            // 无播放范围的提示独占一行。1360 时首行中线在清晰区，标题和标语换行后进入渐隐区。
            foreach (var width in new[] { 1360, 1240, 1024, 760, 921, 922, 1024, 1360 })
            {
                ResizeProbeClient(width, 900);
                await UntilAsync(() => Math.Abs(media.PageWidth - width) < 1);
                await LayoutAsync(page);
                if (width == 1360)
                {
                    RequireOverviewWidth(text, canvas, Bounds(image, canvas), mustExpand: false);
                    await SaveProbeScreenAsync("subscription-overview-beside.png");
                    // 同窗宽改变标题、标语的行数，复核渐隐带和还原，不依赖拖动来刷新。
                    var heading = media.Heading;
                    var title = Get<TextBlock>(page, "MediaTitle");
                    var longTitle = string.Concat(Enumerable.Repeat(heading, 8));
                    server.SeriesTitle = longTitle;
                    await media.ReloadAsync();
                    media.Tagline = tagline + "\n" + tagline;
                    await UntilAsync(() => title.Text == longTitle && media.Backdrop is not null);
                    await LayoutAsync(page);
                    await SaveProbeScreenAsync("subscription-overview-below.png");
                    RequireOverviewWidth(text, canvas, Bounds(image, canvas), mustExpand: true);
                    server.SeriesTitle = heading;
                    await media.ReloadAsync();
                    await UntilAsync(() => title.Text == heading && media.Backdrop is not null);
                    await LayoutAsync(page);
                    RequireOverviewWidth(text, canvas, Bounds(image, canvas), mustExpand: false);
                    continue;
                }
                if (width >= 921) RequireOverviewWidth(text, canvas, Bounds(image, canvas), mustExpand: true);
                else Require(text.MaxWidth == 520 && text.ActualWidth is > 0 and <= 520 && text.IsTextTrimmed,
                    $"{width} 窄窗背景被简介高度反向撑开，或丢失长文折行");
            }
            Require(server.Writes.Count == 0, "缩放订阅详情触发写入");
        }
        finally
        {
            page.Release();
            _root.Children.Remove(page);
        }
    }

    /// <summary>
    /// 检查台手点那一项（2026-11-27 用户令「把详情页背景图左侧改成深色的，浅色主题时候保持浅色」）：同一张
    /// 商店详情在深／浅两档、宽（1240）窄（760）两档各留一张实屏（store-shade-{dark|light}-{宽}-screen.png），
    /// 并核横向画刷跟着主题换：深色剧照两端浓墨渐隐，浅色五档镜像淡墨。另一档必须被拒绝。
    /// </summary>
    private async Task StoreShadeAsync()
    {
        using var fixture = await CreateFixture().SelectDefaultAsync();
        var savedTheme = ThemeHost.Current.Id;
        var motion = HomeMotion.PreferenceEnabled;
        var frame = new Frame();
        try
        {
            HomeMotion.ApplyPreference(false);
            var poster = await FixtureImageAsync(400, 600);
            var backdrop = await StoreBackdropFixtureAsync(ambient: true);
            var series = Series();
            series.Name = "商店淡墨";
            series.Overview = "首字完整。" + ResponsiveOverview;
            series.ImageTags["Primary"] = "store-poster";
            series.BackdropImageTags = ["store-backdrop"];
            fixture.Transport.Reply = DetailReplies([series], DetailImages(poster, backdrop));
            ShellPrefs.ApplyAppearance(fixture.Settings.Ui);
            _root.Children.Add(frame);
            Require(frame.Navigate(typeof(DetailPage), DetailRequest.For(fixture.Services, series)), "商店淡墨检查导航失败");
            var page = (DetailPage)frame.Content;
            page.SetStorePreviewActive(false);
            page.AttachWindow(_window!);
            await UntilAsync(() => page.IsReady && page.IsLoaded && page.ViewModel.HeroImage is not null
                && Get<bool>(page, "_appearanceObserved"));
            foreach (var dark in new[] { true, false })
            {
                // 只注入有效配色，不改 Windows 应用模式（同 StoreDetailBackdropAsync）。
                typeof(ThemeHost).GetMethod("ApplyResolved", System.Reflection.BindingFlags.NonPublic
                    | System.Reflection.BindingFlags.Static)!.Invoke(null, [UiThemes.System(dark)]);
                foreach (var width in new[] { 1240, 760 })
                {
                    await ResizeResponsiveAsync(page, width, 900);
                    await LayoutAsync(page);
                    await LayoutAsync(page);
                    var brush = Get<Border>(page, "StoreShadeAcross").Background;
                    Require(IsStoreShade(brush, dark), dark ? "深色主题横向淡墨没有换成两端浓墨" : "浅色主题横向淡墨没有使用镜像色标");
                    var rejected = false;
                    try { Require(IsStoreShade(brush, !dark), "反例"); }
                    catch (InvalidOperationException) { rejected = true; }
                    Require(rejected, "淡墨画刷检查没有拒绝另一档");
                    // 竖向那道两档同一支、方向仍是上 → 下：横向色标搭成竖向起止点（或反过来）在屏上是另一道渐变。
                    Require(IsStoreShadeDown(Get<Border>(page, "StoreShadeDown").Background), "竖向淡墨不是原来那道（方向或色标变了）");
                    await SaveProbeScreenAsync($"store-shade-{(dark ? "dark" : "light")}-{width}-screen.png");
                }
            }
        }
        finally
        {
            try { (frame.Content as IShellContent)?.Release(); }
            finally
            {
                _root.Children.Remove(frame);
                ShellPrefs.ApplyAppearance(new());
                ThemeHost.Apply(savedTheme);
                HomeMotion.ApplyPreference(motion);
            }
        }
    }

    private static bool IsStoreShade(Brush? brush, bool dark)
    {
        if (brush is not LinearGradientBrush gradient) return false;
        // 方向也对才算：左沿铺到右沿，起止点落在同一条水平线上。
        if (!IsAcross(gradient)) return false;
        var stops = gradient.GradientStops;
        if (!stops.All(stop => stop.Color.R == 0x0C && stop.Color.G == 0x0E && stop.Color.B == 0x11)) return false;
        if (dark)
        {
            if (stops.Count < 8 || stops[0].Color.A < 0xA0 || stops[^1].Color.A < 0xA0) return false;
            var left = stops.Skip(stops[0].Color.A == 0xD9 ? 1 : 0).Take(4).ToArray();
            var right = stops.Reverse().Skip(stops[^1].Color.A == 0xD9 ? 1 : 0).Take(4).ToArray();
            if (left.Length != 4 || right.Length != 4 || left[^1].Color.A != 0) return false;
            for (var index = 0; index < left.Length; index++)
                if (left[index].Color.A != right[index].Color.A
                    || !Near(left[index].Offset - left[0].Offset, right[0].Offset - right[index].Offset)) return false;
            return true;
        }
        var expected = StoreBackdropBlend.ShadeAcross;
        if (stops.Count != expected.Length) return false;
        for (var index = 0; index < expected.Length; index++)
            if (!Near(stops[index].Offset, expected[index].Position)
                || stops[index].Color.A != (byte)Math.Round(255 * expected[index].Alpha)) return false;
        return true;
    }

    /// <summary>竖向那道（两档同一支）：从顶铺到底，0x30 → 0x10（35%）→ 散尽，色仍是 0C0E11。</summary>
    private static bool IsStoreShadeDown(Brush? brush)
    {
        if (brush is not LinearGradientBrush gradient || IsAcross(gradient)
            || !Near(gradient.StartPoint.X, 0.5) || !Near(gradient.StartPoint.Y, 0)
            || !Near(gradient.EndPoint.X, 0.5) || !Near(gradient.EndPoint.Y, 1)) return false;
        var stops = gradient.GradientStops;
        if (stops.Count != 3 || !Near(stops[0].Offset, 0) || stops[0].Color.A != 0x30
            || !Near(stops[1].Offset, 0.35) || stops[1].Color.A != 0x10
            || !Near(stops[2].Offset, 1) || stops[2].Color.A != 0) return false;
        return stops.All(stop => stop.Color.R == 0x0C && stop.Color.G == 0x0E && stop.Color.B == 0x11);
    }

    private static bool IsAcross(LinearGradientBrush gradient) =>
        Near(gradient.StartPoint.X, 0) && Near(gradient.StartPoint.Y, 0.5)
        && Near(gradient.EndPoint.X, 1) && Near(gradient.EndPoint.Y, 0.5);

    private static bool Near(double value, double expected) => Math.Abs(value - expected) < 1e-6;

    private static StoreFadeRead ReadStoreMask(DetailPage page, string name)
    {
        var brush = Get<Border>(page, name).Background as ImageBrush;
        Require(brush?.ImageSource is WriteableBitmap, "商店实际遮罩没有位图");
        var bitmap = (WriteableBitmap)brush!.ImageSource;
        return StoreDetailProbeEvidence.ReadMask(bitmap.PixelBuffer.ToArray(), bitmap.PixelWidth, bitmap.PixelHeight);
    }

    private async Task<CompositionPlaybackProbe.ResizeScreenFrame> CaptureStoreDetailFrameAsync(int width)
    {
        var topMost = _window!.TopMost;
        try
        {
            _window.TopMost = true;
            await Task.Delay(300);
            RequireIslandMatchesClient();
            var handle = _window.Handle;
            var display = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(Microsoft.UI.Win32Interop.GetWindowIdFromWindow(handle),
                Microsoft.UI.Windowing.DisplayAreaFallback.Nearest);
            var origin = new NativePoint();
            Require(Native.ClientToScreen(handle, ref origin) && Native.GetClientRect(handle, out _), "商店取样无法确定客户区");
            var size = _window.ClientSize;
            var area = display.OuterBounds;
            var center = new NativePoint { X = origin.X + size.Width / 2, Y = origin.Y + size.Height / 2 };
            var owner = Native.GetAncestor(Native.WindowFromPoint(center), Native.GaRoot);
            File.AppendAllText(Path.Combine(_options.Paths.LogDirectory, "store-detail-screen.txt"),
                $"{width}: primary={display.IsPrimary}, display={area.X},{area.Y}/{area.Width}x{area.Height}, "
                + $"client={origin.X},{origin.Y}/{size.Width}x{size.Height}, window={handle}, center={owner}, foreground={Native.GetForegroundWindow()}\n");
            Require((_options.Screen != -2 || display.IsPrimary) && owner == handle && origin.X >= area.X && origin.Y >= area.Y
                && origin.X + size.Width <= area.X + area.Width && origin.Y + size.Height <= area.Y + area.Height,
                "商店首字取样区域被遮挡或超出目标屏幕");
            var screen = CompositionPlaybackProbe.CaptureResizeFrame(handle, System.Diagnostics.Stopwatch.GetTimestamp());
            await screen.SaveAsync(Path.Combine(_options.Paths.LogDirectory, $"store-detail-backdrop-{width}-screen.png"));
            Require(screen.Stable, "商店首字取样过程中客户区发生变化");
            return screen;
        }
        finally { _window.TopMost = topMost; }
    }

    private static async Task StoreTrailerClearanceAsync(DetailPage page, Grid canvas, StackPanel firstCard, List<object> reads)
    {
        // 只注入预告存在元数据并走正式布局函数；SetStorePreviewActive(false)始终禁止创建后端。
        var subject = page.ViewModel.CurrentItem!;
        var previous = subject.LocalTrailerCount;
        var controls = Get<CommandBar>(page, "StoreTrailerControls");
        try
        {
            subject.LocalTrailerCount = 1;
            Call(page.ViewModel, "NotifyStoreRoom");
            Call(page, "LayoutStoreTrailer");
            controls.Visibility = Visibility.Visible;
            // 控制排自己的高要露头之后才量得到，量到会自己再摆一次（SizeChanged）；这里等两拍再读。
            await LayoutAsync(page);
            await LayoutAsync(page);
            // 2026-11-18 用户令「放预告片的时候下面会出现大片空位」：那排键在画框里面，尾部不再替它让位，
            // 卡片的位置与这支预告开没开播无关。
            var flatTail = Math.Max(0, Math.Round(page.ViewModel.StoreBackdropHeight
                + DetailHero.StorePreviewGap - page.ViewModel.HeroHeight));
            Require(Math.Abs(page.ViewModel.TailMinHeight - flatTail) < 0.5,
                $"预告控制键上屏后尾部多留了一段：{page.ViewModel.TailMinHeight:0.##} 对 {flatTail:0.##}");
            var cover = Get<Border>(page, "PosterStill");
            var details = Get<StackPanel>(page, "StoreHeroDetails");
            var picture = Get<Grid>(page, "StoreBackdrop");
            var controlsBox = Bounds(controls, canvas);
            var pictureBox = Bounds(picture, canvas);
            // 右下角（2026-11-18 用户令「移到右下」）：右沿与下沿各比画面再进一个内缩，整排都在画框里。
            Require(controlsBox.Right <= pictureBox.Right - DetailHero.StoreTrailerControlsInset + 1
                && controlsBox.Left >= pictureBox.Left
                && controlsBox.Bottom <= pictureBox.Bottom - DetailHero.StoreTrailerControlsInset + 1
                && controlsBox.Top >= pictureBox.Top,
                $"预告控制排没有落在画框右下角：键 {controlsBox}、画面 {pictureBox}");
            StoreDetailProbeEvidence.RequireClearance(Bounds(cover, canvas).Bottom, Bounds(details, canvas).Top,
                Bounds(details, canvas).Bottom, pictureBox.Bottom, controlsBox.Bottom,
                Bounds(firstCard, canvas).Top, DetailHero.StorePreviewGap);
            reads.Add(new { trailerControlsOnly = true, controlsBox, pictureBox, firstCard = Bounds(firstCard, canvas), page.ViewModel.TailMinHeight });
        }
        finally
        {
            subject.LocalTrailerCount = previous;
            controls.Visibility = Visibility.Collapsed;
            Call(page.ViewModel, "NotifyStoreRoom");
            await LayoutAsync(page);
        }
    }
}
