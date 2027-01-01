using Momoka.Emby;
using Momoka.Shell.Views;
using Momoka.Theming;
using Momoka.Shell.Presentation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private static List<MediaStream> StoreDetailStreams(string chinese, string japanese) =>
    [
        new() { Index = 0, Type = "Video", Codec = "h264", Width = 1920, Height = 1080 },
        new() { Index = 1, Type = "Audio", DisplayTitle = chinese, IsDefault = true },
        new() { Index = 2, Type = "Audio", DisplayTitle = japanese },
        new() { Index = 3, Type = "Subtitle", DisplayTitle = "简体中文", IsDefault = true },
        new() { Index = 4, Type = "Subtitle", DisplayTitle = "English" }
    ];

    private static List<MediaSource> StoreDetailSources(List<MediaStream> streams) =>
    [
        new() { Id = "source-a", Name = "离线版本 · 1080p", Container = "mkv", MediaStreams = streams },
        new()
        {
            Id = "source-b", Name = "离线版本 · 720p", Container = "mkv",
            MediaStreams = [new() { Index = 0, Type = "Video", Codec = "h264", Width = 1280, Height = 720 }]
        }
    ];

    private async Task DetailMicaAsync()
    {
        using var fixture = await CreateFixture().SelectDefaultAsync();
        var restoreTheme = ThemeHost.Capture();
        var picture = await FixtureImageAsync(400, 600);
        var backdrop = await FixtureImageAsync(1600, 900);
        var items = new[] { Series(), Season("a"), Episode("a"), new EmbyItem { Id = "mica-movie", Type = EmbyItemType.Movie } };
        // 商店模式的三颗文件选择框要有真内容可量：两条媒体源、两条音轨和两条字幕，四种条目都带同一份。
        var streams = StoreDetailStreams("国语 · AAC 2.0", "日语 · AAC 2.0");
        foreach (var item in items)
        {
            item.Name = "云母详情 · " + item.Type;
            item.Overview = "核对简洁详情页的系统云母、信息卡、主题切换与导航恢复。";
            item.ImageTags["Primary"] = "fixture";
            item.BackdropImageTags.Add("fixture");
            item.ImageTags["Art"] = "fixture";
            item.MediaSources = StoreDetailSources(streams);
        }
        fixture.Transport.Reply = DetailReplies(items, DetailImages(picture, backdrop));
        ShellPrefs.ApplyAppearance(fixture.Settings.Ui);
        var shell = new ShellPage();
        shell.Attach(fixture.Services);
        Field(shell, "_window", _window);
        _root.Children.Add(shell);
        var reads = new List<string>();
        try
        {
            if (_window!.IsMaximized) _window.ToggleMaximize();
            await (Task)Call(shell, "EnterShellAsync")!;
            await UntilAsync(() => shell.ActiveContentReady);
            // 商店模式默认带侧栏；这一项量的是详情页自身的材质与响应式布局，先把侧栏收起，让页宽等于请求的
            // 客户区宽。侧栏宽度与详情表面无关，收起来不改变本节要验的窗口画布、内容层和商店背景。
            HideProbeSidebar(shell);
            foreach (var item in items)
            {
                shell.OpenDetail(DetailRequest.For(fixture.Services, item));
                var page = (DetailPage)Get<Frame>(shell, "ContentFrame").Content;
                // Fixture DI uses a rejecting action sink; connect the real shell only for its title paint.
                Field(page, "_actions", shell);
                page.SettleShowcase();
                await UntilAsync(() => page.IsReady);
                // 数据完成可能早于真实 Loaded；必须等页面接上外观观察，不能把构造期按钮刷当最终状态。
                await UntilAsync(() => Get<bool>(page, "_appearanceObserved"));
                await UntilAsync(() => page.ViewModel.HeroImage is not null);
                if (item.Type != EmbyItemType.Season)
                    await UntilAsync(() => page.ViewModel.CornerImage is not null);
                foreach (var width in item.Type == EmbyItemType.Episode ? new[] { 1200, 760, 360 } : new[] { 1200, 760 })
                {
                    HideProbeSidebar(shell);
                    reads.Add($"{item.Type}/{width} 前：content={Get<Grid>(shell, "ContentHost").Margin} "
                        + $"sidebar={Get<Grid>(shell, "SidebarHost").Visibility} mode={Get<bool>(shell, "_sidebarMode")} "
                        + $"shell={shell.ActualWidth:0.#} page={page.ActualWidth:0.#}");
                    await ResizeResponsiveAsync(page, width, 900);
                    if (width == 360)
                    {
                        // 极窄档用正式抽屉的收起态。强关侧栏模式会把人像还原成长账号名，挤进导航区。
                        Field(shell, "_sidebarMode", true);
                        Get<NavigationView>(shell, "Sidebar").IsPaneOpen = false;
                        Call(shell, "SyncSidebar");
                        await LayoutAsync(shell);
                        var titleActions = Get<StackPanel>(shell, "TitleActions");
                        var account = Get<Button>(shell, "AccountButton");
                        Require(Math.Abs(page.ActualWidth - width) < 1 && account.ActualWidth > 0
                            && Left(titleActions, shell) + titleActions.ActualWidth <= Left(account, shell),
                            "窄窗详情的抽屉挤压页面或导航按钮与账号重叠");
                    }
                    // 带高要等 StoreDetailsRoom 这一拍量完、绑到 HeroHeight 上再量：ResizeResponsiveAsync 只等
                    // 页宽到位，差这一拍时头部还停在上一档的高度上，看起来就像「头部裁切文件信息」。
                    await LayoutAsync(page);
                    RequireStoreComponents(page, shell);
                    Require(page.ViewModel.StillImage is not null && page.ViewModel.StillVisibility == Visibility.Visible
                        && Get<Border>(page, "PosterStill").ActualWidth > 0, "商店窄窗没有保留实际封面图");
                    // 简洁模式的按钮与闭合选择框吃那支固定面色（2026-11-11 用户令）：先核四态画笔，
                    // 再把按钮材质那几项改到另一个极端，证明它一个字节都不读。
                    // 商店模式四颗操作键常驻片名下方；三颗图标与闭合选择框共用固定面色和小圆角，
                    // 主播放键走主题色面，其余仍使用固定面色的操作分开核对。
                    var play = Get<Button>(page, "ColumnPlayButton");
                    var fixedActions = new[] { "ColumnSourcePicker", "ColumnAudioPicker", "ColumnSubtitlePicker",
                        "SourcePicker", "AudioPicker", "SubtitlePicker" }
                        .Select(name => Get<EgPicker>(page, name)).ToArray();
                    if (width == 1200)
                    {
                        Require(ReferenceEquals(play.Parent, Get<Grid>(page, "StorePlaySlot"))
                            && (page.ViewModel.PlayTarget is null || PanelVisible(play)),
                            "商店主播放键没有随目标出现");
                        Require(page.ViewModel.ColumnPickersVisibility != Visibility.Visible || fixedActions.Any(PanelVisible),
                            "商店文件选项没有实际可见的选择框");
                        RequireFixedSurface(fixedActions);
                        RequireAccentSurface([play]);
                        RequireStoreCoverActionAppearance(page);
                        var saved = (fixture.Settings.Ui.UseAcrylicControls, fixture.Settings.Ui.ControlTintOpacity,
                            fixture.Settings.Ui.ControlTintLuminosityOpacity, fixture.Settings.Ui.ControlBackgroundOpacity,
                            fixture.Settings.Ui.ControlBackgroundColor);
                        try
                        {
                            fixture.Settings.Ui.UseAcrylicControls = false;
                            fixture.Settings.Ui.ControlBackgroundOpacity = 100;
                            fixture.Settings.Ui.ControlTintOpacity = 90;
                            fixture.Settings.Ui.ControlTintLuminosityOpacity = 5;
                            fixture.Settings.Ui.ControlBackgroundColor = "#FF00FF";
                            ShellPrefs.ApplyAppearance(fixture.Settings.Ui);
                            HideProbeSidebar(shell);
                            await LayoutAsync(page);
                            RequireFixedSurface(fixedActions);
                            RequireAccentSurface([play]);
                            RequireStoreCoverActionAppearance(page);
                        }
                        finally
                        {
                            (fixture.Settings.Ui.UseAcrylicControls, fixture.Settings.Ui.ControlTintOpacity,
                                fixture.Settings.Ui.ControlTintLuminosityOpacity, fixture.Settings.Ui.ControlBackgroundOpacity,
                                fixture.Settings.Ui.ControlBackgroundColor) = saved;
                            ShellPrefs.ApplyAppearance(fixture.Settings.Ui);
                            HideProbeSidebar(shell);
                            await LayoutAsync(page);
                        }
                    }
                    foreach (var theme in UiThemes.All)
                    {
                        ThemeHost.Apply(theme, transparencyEnabled: true);
                        await LayoutAsync(shell);
                        // 顶部与页面共用窗口基底；内容卡只叠系统层色，不能回到局部 Mica 或不透明卡底。
                        var host = Get<Grid>(shell, "ContentHost");
                        RequireSharedDetailContentLayer(page);
                        Require(ThemeHost.TransparencyEnabled && host.Background is SolidColorBrush { Color.A: 0x99 }, "外壳画布不是那层 60% 的窗口色");
                        Require(Get<Border>(page, "BodyPaper").Background is SolidColorBrush { Color.A: 0 }, "正文实色挡住了窗口画布");
                        RequireDetailBackdropFade(page);
                        Require(Get<StackPanel>(page, "HeroTail").Background is null, "简洁详情仍有黑色尾部");
                        RequireStoreBackdrop(page);
                        Require(shell.TrailBase is null && shell.TitleStripNow == TitleStrip.PagePainted, "面包屑实色挡住了窗口画布");
                        var title = page.WashRead(shell.TitleStripNow, shell.TrailBase);
                        Require(title.Ok && !page.WashRead(TitleStrip.OnScrim, null).Ok
                            && !page.WashRead(TitleStrip.PagePainted, new SolidColorBrush(Microsoft.UI.Colors.Black)).Ok,
                            $"标题栏检查没有区分错误字色或底色，{title.Detail}");
                        var fill = page.HeroFill();
                        Require(fill.Ok, fill.Detail);
                        Require(Get<Border>(page, "PlainHeroSurface").Opacity == 0
                            && Get<Border>(page, "HeroScrim").Opacity == 0, "旧顶部渐变挡住了窗口画布");
                        var paper = (SolidColorBrush)Get<Border>(page, "BodyPaper").Background;
                        var original = paper.Color;
                        try
                        {
                            paper.Color = Microsoft.UI.Colors.Black;
                            var rejected = false;
                            try { Require(paper.Color.A == 0, "正文实色挡住了窗口画布"); }
                            catch (InvalidOperationException) { rejected = true; }
                            Require(rejected, "画布检查没有拒绝旧实色正文");
                        }
                        finally { paper.Color = original; }
                        var top = Get<Grid>(page, "HeroBand");
                        var savedBackground = top.Background;
                        try
                        {
                            top.Background = new SolidColorBrush(Microsoft.UI.Colors.Black);
                            var rejected = false;
                            try { RequireSharedDetailContentLayer(page); }
                            catch (InvalidOperationException) { rejected = true; }
                            Require(rejected, "内容卡检查没有拒绝旧不透明背景");
                        }
                        finally { top.Background = savedBackground; }
                        reads.Add($"{item.Type}/{width}/{theme.Id}: canvas + {(page.ViewModel.HeroCardShown ? "content layer" : "—")}, "
                            + $"body=transparent");
                        await SaveProbeScreenAsync($"detail-mica-{item.Type}-{width}-{theme.Id}-screen.png");
                    }
                }
                // 2026-12-21 沉浸模式退役：不再切到其它显示模式，直接复核商店内容层、顶部背景与滚动跟随。
                HideProbeSidebar(shell);
                await LayoutAsync(page);
                RequireSharedDetailContentLayer(page);
                RequireStoreBackdrop(page);
                var scroll = Get<ScrollView>(page, "Body");
                var scrollStart = storeTop(page);
                await ScrollProbeAsync(scroll, Math.Min(160, scroll.ScrollableHeight));
                await LayoutAsync(page);
                Require(Math.Abs(storeTop(page) - scrollStart + scroll.VerticalOffset) < 2,
                    "商店背景未随页面滚动上移");
                await ScrollProbeAsync(scroll, 0);
                var heroImage = page.ViewModel.HeroImage;
                var store = Get<Grid>(page, "StoreBackdrop");
                try
                {
                    page.ViewModel.HeroImage = null;
                    await LayoutAsync(page);
                    Require(store.Visibility == Visibility.Collapsed, "商店背景缺图后未收起");
                    Require(Get<Grid>(page, "StoreAmbient").Visibility == Visibility.Collapsed, "商店环境底缺图后未收起");
                    Require(!Get<StoreBackdropFade>(page, "_storeBackdropFade").IsActive,
                        "商店背景缺图后未释放组合资源");
                }
                finally { page.ViewModel.HeroImage = heroImage; }
                await LayoutAsync(page);
                RequireStoreBackdrop(page);
                try
                {
                    store.Visibility = Visibility.Collapsed;
                    Require(!page.HeroFill().Ok, "自检没有拒绝错藏的剧照");
                    var rejected = false;
                    try { RequireStoreBackdrop(page); }
                    catch (InvalidOperationException) { rejected = true; }
                    Require(rejected, "商店背景检查没有拒绝错误的隐藏状态");
                }
                finally { store.Visibility = Visibility.Visible; }
                page.Release();
                Require(!DetailHasLocalBackdrop(page), "离页后仍有局部系统材质");
            }
        }
        finally
        {
            RemoveProbeShell(shell);
            ShellPrefs.ApplyAppearance(fixture.Settings.Ui);
            restoreTheme();
            File.WriteAllLines(Path.Combine(_options.Paths.LogDirectory, "detail-mica.txt"), reads);
        }

        static double storeTop(DetailPage page) => Get<Grid>(page, "StoreBackdrop").TransformToVisual(page).TransformPoint(default).Y;
    }

    /// <summary>商店模式的侧栏会占掉客户区宽度；本项只量详情页，先隐藏侧栏再按页宽缩放窗口。</summary>
    private static void HideProbeSidebar(ShellPage shell)
    {
        Field(shell, "_sidebarMode", false);
        Call(shell, "SyncSidebar");
    }

    private static void RequireStoreComponents(DetailPage page, ShellPage shell)
    {
        var details = Get<StackPanel>(page, "StoreHeroDetails");
        var actions = Get<StackPanel>(page, "ColumnActions");
        var options = Get<StackPanel>(page, "FileOptions");
        var overview = Get<StackPanel>(page, "OverviewPanel");
        Require(ReferenceEquals(overview.Parent, details), "商店剧情没有在封面下方的详情块里");
        Require(ReferenceEquals(actions.Parent, details) && ReferenceEquals(options.Parent, details),
            "商店文件信息或操作没有在封面下方的详情块里");
        Require(details.Children.IndexOf(overview) < details.Children.IndexOf(options)
            && details.Children.IndexOf(options) < details.Children.IndexOf(actions),
            "商店详情块的顺序不是剧情、文件信息、操作");
        double Top(FrameworkElement element) => element.TransformToVisual(page).TransformPoint(default).Y;
        double Bottom(FrameworkElement element) => element.TransformToVisual(page)
            .TransformBounds(new(0, 0, element.ActualWidth, element.ActualHeight)).Bottom;
        var cover = Get<Border>(page, "PosterStill");
        if (overview.Visibility == Visibility.Visible && options.Visibility == Visibility.Visible)
            Require(Top(options) >= Bottom(overview) - 1, "商店文件信息没有排在简介之后");
        if (options.Visibility == Visibility.Visible && cover.Visibility == Visibility.Visible)
            Require(Top(options) >= Bottom(cover) - 1, "商店文件信息没有排在封面之后");
        if (actions.Visibility == Visibility.Visible && options.Visibility == Visibility.Visible)
            Require(Top(actions) >= Bottom(options) - 1, "商店操作没有排在文件信息之后");
        if (overview.Visibility == Visibility.Visible && cover.Visibility == Visibility.Visible)
            Require(Top(overview) >= Bottom(cover) + 14, "商店剧情没有排在封面下方");
        var band = Get<Grid>(page, "HeroBand");
        // 紧凑版式的集页把文件选项交给尾部那一份（ColumnPickers 收起、源多于一个时视频行也收起），
        // 这一格收着时量不到位置，不拿它去判头部裁切。
        if (options.Visibility == Visibility.Visible)
            Require(Top(band) + band.ActualHeight >= Bottom(options) - 1, "商店头部裁切文件信息");
        if (overview.Visibility == Visibility.Visible)
            Require(Top(overview) >= Top(band) - 1 && Bottom(overview) <= Top(band) + band.ActualHeight + 1,
                "商店头部裁切简介");
        // 2026-11-19 起操作排上不再单独有预告片那颗键（并进「更多」菜单），商店模式仍不给入口：
        // 判据就是菜单行读的同一个 TrailerButtonVisibility，它收起时那一行也不摆。
        Require(page.ViewModel.TrailerButtonVisibility == Visibility.Collapsed, "商店仍显示预告片入口");
        Require(Get<Grid>(shell, "TrailBar").Visibility == Visibility.Collapsed, "商店仍显示媒体路径栏");
    }

    private static void RequireSharedDetailContentLayer(DetailPage page)
    {
        Require(!DetailHasLocalBackdrop(page), "详情页又创建了局部系统材质");
        foreach (var name in new[] { "HeroBand", "HeroLayout", "HeroContent", "BodyRegion" })
            Require(Get<Grid>(page, name).Background is null or SolidColorBrush { Color.A: 0 },
                name + " 仍用不透明背景遮挡商店版式");
        Require(page.FindName("HeroCardTop") is null && page.FindName("HeroCardBottom") is null
            && page.FindName("CardTailGap") is null, "旧分段卡片或板底仍在可视树中");
    }

    private static void RequireStoreArtBinding(DetailPage page)
    {
        var view = page.ViewModel;
        var art = Get<Border>(page, "StoreArt");
        Require(page.FindName("CornerArt") is null && art.Visibility == view.StoreCornerArtVisibility
            && !art.IsHitTestVisible && art.Background is ImageBrush { Stretch: Stretch.Uniform } image
            && ReferenceEquals(image.ImageSource, view.CornerImage), "商店艺术图的图源、显隐或命中设置错误");
        Require(Math.Abs(art.Width - view.StoreArtWidth) < 0.01 && Math.Abs(art.Height - view.StoreArtHeight) < 0.01
            && Same(art.Margin, view.StoreArtMargin), "商店艺术图未跟随封面或窗口留白");
    }

    private static void RequireStoreBackdrop(DetailPage page)
    {
        var view = page.ViewModel;
        var store = Get<Grid>(page, "StoreBackdrop");
        Require(view.StoreMode && view.HeroImage is not null && store.Visibility == Visibility.Visible,
            "商店模式有图时没有显示顶部背景");
        Require(Math.Abs(store.ActualHeight - view.StoreBackdropHeight) < 1
            && Math.Abs(store.ActualWidth - view.StoreBackdropWidth) < 1 && !store.IsHitTestVisible,
            "商店背景高度越界或遮挡输入");
        Require((Get<Grid>(page, "StoreBackdropAcrylic").Visibility == Visibility.Visible) == (view.PageWidth < DetailHero.StoreWideFloor),
            "商店亚克力未随窄窗显示");
        RequireStoreArtBinding(page);
        Require(Get<Border>(page, "StoreArt").Visibility == Visibility.Collapsed, "剧照与艺术图同时显示");
        Require(Get<StoreBackdropFade>(page, "_storeBackdropFade").IsActive,
            "商店背景没有启用透明渐隐");
        Require(Get<Border>(page, "StoreBackdropMask").Background is ImageBrush { ImageSource: Microsoft.UI.Xaml.Media.Imaging.WriteableBitmap },
            "商店背景没有双轴透明遮罩");
        // 2026-11-14 用户令「渐变参考图二改」：染色不再压在剧照上，剧照在一块主题色环境底上渐隐。
        var ambient = Get<Grid>(page, "StoreAmbient");
        Require(ambient.Visibility == store.Visibility
            && Math.Abs(ambient.ActualHeight - view.StoreAmbientHeight) < 1,
            "商店环境底没有跟随背景的高度与显隐");
        Require(Get<Border>(page, "StoreBackdropSides").Background is ImageBrush { ImageSource: Microsoft.UI.Xaml.Media.Imaging.WriteableBitmap },
            "商店环境底没有按剧照生成柔和多色渐变");
        Require(Get<Border>(page, "StoreAmbientMask").Background is ImageBrush { ImageSource: Microsoft.UI.Xaml.Media.Imaging.WriteableBitmap },
            "商店环境底没有双轴透明遮罩");
        Require(Get<StoreBackdropFade>(page, "_storeAmbientFade").IsActive,
            "商店环境底没有启用透明渐隐");
    }

    private static bool DetailHasLocalBackdrop(DependencyObject node)
    {
        if (node is SystemBackdropElement) return true;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(node); index++)
            if (DetailHasLocalBackdrop(VisualTreeHelper.GetChild(node, index))) return true;
        return false;
    }
}
