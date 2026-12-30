using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Composition;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.MoviePilot;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Momoka.Theming;
using Windows.Graphics.Imaging;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task MoviePilotPopularPosterAsync()
    {
        await CheckPopularLoadingAsync();
        await CheckPopularNavigationAsync();
        await CheckSubscriptionPosterConnectedAsync();
        using var posters = new SearchPosterServer(await LibraryCoverFixtureAsync(1));
        using var server = new SubscriptionProbeServer { PopularPosterUrl = posters.Url };
        using var service = SubscriptionService(server).Service;
        Require(await service.RefreshAvailabilityAsync(), "热门订阅匿名连接失败");

        MoviePilotMedia? opened = null;
        var page = new MoviePilotSubscriptionsPage();
        using (MountProbePage(page))
        {
            page.Attach(new MoviePilotSubscriptionsRequest(service, HomeLayout.MoviePilotMovies, _ => { }, media => opened = media));
            await LayoutAsync(page);
            void SelectTab(string name) => ((IToggleProvider)new ToggleButtonAutomationPeer(Get<ToggleButton>(page, name))
                .GetPattern(PatternInterface.Toggle)).Toggle();
            SelectTab("PopularTabButton");
            var popular = Get<MoviePilotSubscriptionPopularView>(page, "Popular");
            await UntilAsync(() => popular.ViewModel.Items is [{ Poster.PixelWidth: > 0 }]);
            await LayoutAsync(popular);

            var slider = Get<Slider>(popular, "RatingSlider");
            var range = (IRangeValueProvider)new SliderAutomationPeer(slider).GetPattern(PatternInterface.RangeValue);
            var reads = server.PopularReads;
            foreach (var rating in new[] { 1, 4, 6, 5 }) range.SetValue(rating);
            Require(slider.Value == 5 && popular.ViewModel.MinRating == 0 && server.PopularReads == reads,
                "连续拖动评分滑块没有立即更新，或途中发送了查询");
            await UntilAsync(() => popular.ViewModel.MinRating == 5 && server.PopularReads > reads
                && popular.ViewModel.Items is [{ Poster.PixelWidth: > 0 }]);
            Require(server.PopularReads == reads + 1, "连续拖动触发多次查询");
            range.SetValue(7);
            SelectTab("HistoryTabButton");
            var history = Get<MoviePilotSubscriptionHistoryView>(page, "History");
            await UntilAsync(() => history.Visibility == Visibility.Visible);
            Require(popular.ViewModel.MinRating == 7 && popular.Visibility == Visibility.Collapsed,
                "立即切到历史后评分滑块丢失最后一次输入");
            if (HomeMotion.AnimationsEnabled)
                Require(HomeMotion.CurrentBoard(history) is not null, "历史页没有接到标签切换动画");
            await LayoutAsync(history);
            await UntilAsync(() => history.ViewModel.IsReady && !history.ViewModel.Busy);
            Require(!history.ViewModel.NoticeOpen && history.ViewModel.Items is [{ Id: 42 }]
                && Descendants(history).OfType<TextBlock>().Any(text => text.Text.Contains("星际远航", StringComparison.Ordinal)),
                "历史页没有显示对应的匿名记录：" + history.ViewModel.Notice);
            await Task.Delay(400);
            Require(history.Opacity == 1 && server.PopularReads == reads + 1, "历史没有落定或隐藏后发出评分查询");
            await SaveProbeScreenAsync("mp-history-after-rating-screen.png");
            SelectTab("PopularTabButton");
            await UntilAsync(() => popular.ViewModel.Items is [{ Poster.PixelWidth: > 0 }]);
            await LayoutAsync(popular);
            Require(range.Value == 7 && popular.ViewModel.MinRating == 7 && server.PopularReads == reads + 2,
                "热门返回后滑块、查询次数与最终筛选不一致");
            await UntilAsync(() => HomeMotion.CurrentBoard(popular) is null);

            var card = popular.ViewModel.Items.Single();
            var cover = Descendants(popular).OfType<Button>()
                .Single(button => button.Name == "OpenCard" && ReferenceEquals(button.Tag, card));
            Require(AutomationProperties.GetName(cover) == card.Title, "热门订阅封面缺少作品名");

            // 取整块视图的像素，覆盖海报上方的按钮模板；仅测图片是否解码会漏掉遮挡。
            Require(VisualStateManager.GoToState(cover, "Normal", false), "封面按钮缺少常态模板");
            var frame = new RenderTargetBitmap();
            await frame.RenderAsync(popular);
            var pixels = (await frame.GetPixelsAsync()).ToArray();
            var box = Bounds(cover, popular);
            var x = (int)((box.X + box.Width / 2) * frame.PixelWidth / popular.ActualWidth);
            var y = (int)((box.Y + box.Height / 2) * frame.PixelHeight / popular.ActualHeight);
            Require(x >= 0 && x < frame.PixelWidth && y >= 0 && y < frame.PixelHeight, "封面采样点超出热门订阅视图");
            var at = (y * frame.PixelWidth + x) * 4;
            Require(pixels[at + 2] - pixels[at + 1] > 75 && pixels[at + 2] - pixels[at] > 90,
                $"热门订阅封面常态被遮住，中心像素 BGRA 为 {pixels[at]}/{pixels[at + 1]}/{pixels[at + 2]}/{pixels[at + 3]}");
            await SaveProbeScreenAsync("mp-popular-poster-normal-screen.png");

            InvokeSubscriptionButton(cover);
            await UntilAsync(() => ReferenceEquals(opened, card.Media));
            range.SetValue(9);
            page.Release();
            await Task.Delay(400);
            Require(popular.ViewModel.MinRating == 7 && server.PopularReads == reads + 2, "离页后仍在应用上次评分");
            Require(server.Writes.Count == 0, "热门订阅封面打开详情产生了写入");
        }
        await CheckHistoryPagingAsync();
    }

    private async Task MoviePilotPopularFiltersAsync()
    {
        using var posters = new SearchPosterServer(await LibraryCoverFixtureAsync(1));
        using var server = new SubscriptionProbeServer { PopularPosterUrl = posters.Url };
        using var service = SubscriptionService(server).Service;
        Require(await service.RefreshAvailabilityAsync(), "热门筛选匿名连接失败");
        var page = new MoviePilotSubscriptionsPage();
        using var mounted = MountProbePage(page, restoreWindow: true, afterRemove: ThemeHost.Capture());
        ThemeHost.Register(page);
        ThemeHost.Apply(new UiSettings { Theme = UiThemes.DefaultId, AppearanceMode = UiThemes.ModeDark });
        page.Attach(new MoviePilotSubscriptionsRequest(service, HomeLayout.MoviePilotMovies, _ => { }));
        await LayoutAsync(page);
        SelectTab("PopularTabButton");
        var popular = Get<MoviePilotSubscriptionPopularView>(page, "Popular");
        await CheckQueryAsync(1, "电影", "count");
        RequirePopularToolbar(popular);
        await SaveProbeScreenAsync("mp-popular-toolbar-screen.png");

        await UsePopularMenuAsync(popular, "Sort", "PopularSortCount", "PopularSortTime", "mp-popular-sort-screen.png");
        await CheckQueryAsync(2, "电影", "time");
        await UsePopularMenuAsync(popular, "Genre", "PopularGenreAll", "PopularGenre28");
        await CheckQueryAsync(3, "电影", "time", "28");
        var slider = Get<Slider>(popular, "RatingSlider");
        var range = (IRangeValueProvider)new SliderAutomationPeer(slider).GetPattern(PatternInterface.RangeValue);
        var readout = Get<TextBlock>(popular, "RatingReadout");
        Require(range.Value == 0 && readout.Text == "全部", "默认评分未显示全部");
        foreach (var rating in new[] { 2, 6, 10, 7 })
        {
            range.SetValue(rating);
            Require(readout.Text == $"≥ {rating}" && server.PopularReads == 3, "拖动途中读数滞后或触发了额外查询");
        }
        await UntilAsync(() => popular.ViewModel.MinRating == 7);
        await CheckQueryAsync(4, "电影", "time", "28", "7");
        var card = popular.ViewModel.Items.Single();
        await UsePopularMenuAsync(popular, "Genre", "PopularGenre28", null, "mp-popular-genre-screen.png");
        await UsePopularMenuAsync(popular, "Sort", "PopularSortTime", "PopularSortTime");
        Require(server.PopularReads == 4 && ReferenceEquals(card, popular.ViewModel.Items.Single()), "取消菜单或重选当前项触发了查询");
        await SaveProbeScreenAsync("mp-popular-selected-screen.png");
        range.SetValue(8);
        SelectTab("HistoryTabButton");
        await UntilAsync(() => popular.Visibility == Visibility.Collapsed);
        SelectTab("PopularTabButton");
        await CheckQueryAsync(5, "电影", "time", "28", "8");
        Require(range.Value == 8 && readout.Text == "≥ 8", "切到历史再返回丢失了最后的评分");
        await LayoutAtClientSizeAsync(page, 420, 640);
        RequirePopularToolbar(popular);
        await SaveProbeScreenAsync("mp-popular-narrow-screen.png");
        ThemeHost.Apply(new UiSettings { Theme = UiThemes.DefaultId, AppearanceMode = UiThemes.ModeLight });
        page.Attach(new MoviePilotSubscriptionsRequest(service, HomeLayout.MoviePilotSeries, _ => { })
        { Tab = SubscriptionLibraryTab.Popular });
        await CheckQueryAsync(6, "电视剧", "count");
        Require(range.Value == 0 && readout.Text == "全部", "切换剧集后评分没有重置为全部");
        await UsePopularMenuAsync(popular, "Genre", "PopularGenreAll", "PopularGenre10759", "mp-popular-series-light-screen.png");
        await CheckQueryAsync(7, "电视剧", "count", "10759");
        await UsePopularMenuAsync(popular, "Genre", "PopularGenre10759", "PopularGenre10768");
        await CheckQueryAsync(8, "电视剧", "count", "10768");
        await UsePopularMenuAsync(popular, "Genre", "PopularGenre10768", null, "mp-popular-series-reopened-screen.png", browseToTop: true);
        await UsePopularMenuAsync(popular, "Genre", "PopularGenre10768", null, "mp-popular-series-selected-screen.png");
        Require(server.PopularReads == 8, "重新查看末尾风格触发了额外查询");
        RequirePopularToolbar(popular);
        await SaveProbeScreenAsync("mp-popular-light-screen.png");
        range.SetValue(9);
        page.Release();
        await Task.Delay(400);
        Require(popular.ViewModel.MinRating == 0 && server.PopularReads == 8, "页面释放后仍应用了未提交的评分");
        Require(server.Writes.Count == 0, "筛选产生了服务器写入");

        void SelectTab(string name) => ((IToggleProvider)new ToggleButtonAutomationPeer(Get<ToggleButton>(page, name))
            .GetPattern(PatternInterface.Toggle)).Toggle();

        async Task CheckQueryAsync(int reads, string type, string sort, string? genre = null, string? rating = null)
        {
            await UntilAsync(() => popular.ViewModel.Items is [{ Poster.PixelWidth: > 0 }] && !popular.ViewModel.Loading
                && HomeMotion.CurrentBoard(popular) is null);
            await LayoutAsync(popular);
            Require(server.PopularReads == reads && server.PopularQuery == (type, sort, genre, rating),
                $"第 {reads} 次热门查询不符：实际 {server.PopularReads} 次，{server.PopularQuery}");
        }
    }

    private static void RequirePopularToolbar(MoviePilotSubscriptionPopularView popular)
    {
        var row = Get<WrapRow>(popular, "PopularFilters");
        var buttons = row.Children.OfType<Button>().ToArray();
        var rating = Get<Grid>(popular, "RatingFilter");
        var pill = Get<Border>(popular, "RatingPill");
        var slider = Get<Slider>(popular, "RatingSlider");
        Require(buttons.Select(button => button.Name).SequenceEqual(new[] { "SortButton", "GenreButton" })
            && buttons.All(button => button.IsLoaded && button.Flyout is Flyout { IsOpen: false }
                && button.ActualHeight == 32 && AutomationProperties.GetItemStatus(button).Length > 0), "热门筛选按钮、当前值或收起状态不符");
        Require(row.Children.Count == 3 && pill.ActualHeight == 32 && pill.ActualWidth <= 304 && slider.ActualWidth >= 120
            && AutomationProperties.GetItemStatus(slider) == Get<TextBlock>(popular, "RatingReadout").Text,
            $"评分胶囊尺寸或当前值不符：{pill.ActualWidth}×{pill.ActualHeight}，滑块宽 {slider.ActualWidth}");
        foreach (var line in buttons.Cast<FrameworkElement>().Append(rating).Select(element => Bounds(element, row)).GroupBy(rect => rect.Top))
            Require(line.First().Left >= 0 && line.Last().Right <= row.ActualWidth + 1
                && Math.Abs(line.First().Left + line.Last().Right - row.ActualWidth) <= 3, "热门筛选菜单未居中或越界");
    }

    private async Task UsePopularMenuAsync(MoviePilotSubscriptionPopularView popular, string field, string current,
        string? next, string? screenshot = null, bool browseToTop = false)
    {
        var button = Get<Button>(popular, field + "Button");
        var menu = Get<Flyout>(popular, field + "Menu");
        var list = Get<ListView>(popular, field + "List");
        var chevron = Get<FontIcon>(popular, field + "Chevron");
        InvokeSubscriptionButton(button);
        await UntilAsync(() => menu.IsOpen && list.IsLoaded && list.Items.Count > 0);
        await LayoutAsync(list);
        RequireMenuChrome(field);
        var entries = list.Items.Cast<PopularFilterChoice>().ToArray();
        var selected = entries.Single(entry => entry.IsChecked);
        Require(selected.AutomationId == current && selected.Label == AutomationProperties.GetItemStatus(button)
            && chevron.Glyph == "\uE70E", field + " 菜单勾选和按钮不一致");
        // 弹层完成布局后，列表可能仍在为本次打开的勾选行生成容器并滚动。
        bool CurrentChoiceVisible() => menu.IsOpen && list.ContainerFromItem(selected) is ListViewItem { IsLoaded: true } row
            && row.ActualHeight > 0 && Bounds(row, list).Top >= -1
            && Bounds(row, list).Bottom <= list.ActualHeight + 1
            && (field != "Genre" || row.FocusState != FocusState.Unfocused)
            && Descendants(row).OfType<FontIcon>().Any(icon => icon.Visibility == Visibility.Visible);
        try { await UntilAsync(CurrentChoiceVisible); }
        catch (TimeoutException error)
        {
            if (menu.IsOpen && screenshot is not null) await SaveProbeScreenAsync(screenshot, OpenMenuPopup());
            var position = list.ContainerFromItem(selected) is ListViewItem { IsLoaded: true } row
                ? $"行={Bounds(row, list)}，焦点={row.FocusState}，可见勾={Descendants(row).OfType<FontIcon>().Any(icon => icon.Visibility == Visibility.Visible)}"
                : "行未加载";
            var scroll = Descendants(list).OfType<ScrollViewer>().FirstOrDefault();
            throw new TimeoutException($"{field} 菜单当前行不符：{selected.Label}，{position}，视口={list.ActualHeight}，"
                + $"偏移={scroll?.VerticalOffset}/{scroll?.ScrollableHeight}", error);
        }
        if (screenshot is not null) await SaveProbeScreenAsync(screenshot, OpenMenuPopup());
        Require(CurrentChoiceVisible(), $"{field} 菜单勾选行离开了视口：{selected.Label}");
        if (browseToTop)
        {
            // 模拟查看列表开头后取消。下次打开时只能由产品把当前项带回视口。
            var first = list.ContainerFromItem(entries[0]) as ListViewItem
                ?? throw new InvalidOperationException("查看首行时缺少菜单容器");
            Require(first.Focus(FocusState.Keyboard), "查看首行时未能移动键盘焦点");
            list.ScrollIntoView(entries[0], ScrollIntoViewAlignment.Leading);
            await UntilAsync(() => first.IsLoaded && first.FocusState != FocusState.Unfocused
                && Bounds(first, list).Top >= -1 && Bounds(first, list).Bottom <= list.ActualHeight + 1
                && (list.ContainerFromItem(selected) is not ListViewItem last || Bounds(last, list).Top >= list.ActualHeight));
            Require(!CurrentChoiceVisible(), "浏览首行后仍将视口外的勾选项判为可见");
        }
        if (next is null) menu.Hide();
        else
        {
            var item = entries.Single(entry => entry.AutomationId == next);
            list.ScrollIntoView(item);
            await UntilAsync(() => list.ContainerFromItem(item) is ListViewItem { IsLoaded: true });
            var peer = new ListViewItemDataAutomationPeer(item, new ListViewAutomationPeer(list));
            ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
        }
        await UntilAsync(() => !menu.IsOpen && chevron.Glyph == "\uE70D" && OpenMenuPopups().Length == 0);
        var expected = entries.Single(entry => entry.AutomationId == (next ?? current)).Label;
        Require(Get<TextBlock>(popular, field + "ButtonText").Text == expected, field + " 收起后未显示对应的值");
    }

    private async Task CheckPopularLoadingAsync()
    {
        var png = await LibraryCoverFixtureAsync(1);
        using var posters = new SearchPosterServer(png, hold: true);
        using var failed = new SearchPosterServer(png, fail: true);
        using var late = new SearchPosterServer(png, hold: true);
        using var server = new SubscriptionProbeServer { PopularPosterUrl = posters.Url };
        using var service = SubscriptionService(server).Service;
        Require(await service.RefreshAvailabilityAsync(), "热门流光匿名连接失败");
        using var motion = new ProbeMotionScope();
        var samples = new List<object>();
        var page = new MoviePilotSubscriptionsPage();
        using var mounted = MountProbePage(page);
        try
        {
            HomeMotion.ApplyPreference(UiAnimationLevel.Full, HomeMotion.GpuPreferenceEnabled);
            page.Attach(new MoviePilotSubscriptionsRequest(service, HomeLayout.MoviePilotMovies, _ => { }));
            await LayoutAsync(page);
            SelectTab("PopularTabButton");
            var popular = Get<MoviePilotSubscriptionPopularView>(page, "Popular");
            await posters.Requested.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await UntilAsync(() => popular.ViewModel.Items is [{ ImagePending: true }]);
            await LayoutAsync(popular);
            await UntilAsync(() => HomeMotion.CurrentBoard(popular) is null);
            var card = popular.ViewModel.Items.Single();
            var shimmer = LoadingShimmer(card);
            var foundation = (Grid)VisualTreeHelper.GetParent(shimmer);
            Require(shimmer.IsActive && card.Poster is { PixelWidth: 0 } && foundation.Background is not null
                && VisibleArea(shimmer, popular) > 0, "热门封面等待中没有保留可见占位与流光绑定");
            await WaitForDiagnosticsFrameAsync();
            Require(HasExpectedVisual(shimmer), "热门封面等待中没有遵循系统动效许可创建流光");
            await CaptureSweepAsync("full", HomeMotion.DecorativeAnimationsEnabled);
            foreach (var level in new[] { UiAnimationLevel.Reduced, UiAnimationLevel.Off })
            {
                HomeMotion.ApplyPreference(level, HomeMotion.GpuPreferenceEnabled);
                await WaitForDiagnosticsFrameAsync();
                Require(shimmer.IsActive && card.ImagePending && foundation.Background is not null
                    && VisibleArea(shimmer, popular) > 0 && ElementCompositionPreview.GetElementChildVisual(shimmer) is null,
                    $"热门封面 {level} 档丢失静态占位或仍在流光");
            }
            await CaptureSweepAsync("off", false);
            HomeMotion.ApplyPreference(UiAnimationLevel.Full, HomeMotion.GpuPreferenceEnabled);
            await WaitForDiagnosticsFrameAsync();
            Require(HasExpectedVisual(shimmer), "重新启用完整动画后热门流光没有恢复");
            posters.Release.TrySetResult(true);
            await UntilAsync(() => card is { ImagePending: false, Poster.PixelWidth: > 0 } && !shimmer.IsActive
                && ElementCompositionPreview.GetElementChildVisual(shimmer) is null);
            samples.Add(new { phase = "opened", card.ImagePending, shimmer.IsActive, card.Poster!.PixelWidth });

            SelectTab("HistoryTabButton");
            server.PopularPosterUrl = failed.Url;
            SelectTab("PopularTabButton");
            await failed.Requested.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await UntilAsync(() => popular.ViewModel.Items is [{ ImagePending: false, GlyphVisibility: Visibility.Visible }]);
            await LayoutAsync(popular);
            var broken = popular.ViewModel.Items.Single();
            var brokenShimmer = LoadingShimmer(broken);
            Require(!brokenShimmer.IsActive && ElementCompositionPreview.GetElementChildVisual(brokenShimmer) is null
                && broken.PosterVisibility == Visibility.Collapsed, "热门图片失败后仍流光或没有缺图回退");
            samples.Add(new { phase = "failed", broken.ImagePending, brokenShimmer.IsActive, glyph = broken.GlyphVisibility.ToString() });

            SelectTab("HistoryTabButton");
            server.PopularPosterUrl = "relative-poster.png";
            SelectTab("PopularTabButton");
            await UntilAsync(() => popular.ViewModel.Items is [{ Poster: null }]);
            await LayoutAsync(popular);
            var missing = popular.ViewModel.Items.Single();
            var missingShimmer = LoadingShimmer(missing);
            Require(!missing.ImagePending && !missingShimmer.IsActive && missing.GlyphVisibility == Visibility.Visible
                && ElementCompositionPreview.GetElementChildVisual(missingShimmer) is null, "无有效海报地址仍显示无限流光");
            samples.Add(new { phase = "missing", missing.ImagePending, missingShimmer.IsActive });

            SelectTab("HistoryTabButton");
            server.PopularPosterUrl = late.Url;
            SelectTab("PopularTabButton");
            await late.Requested.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await UntilAsync(() => popular.ViewModel.Items is [{ ImagePending: true }]);
            await LayoutAsync(popular);
            var released = popular.ViewModel.Items.Single();
            var releasedShimmer = LoadingShimmer(released);
            Require(releasedShimmer.IsActive, "离页前挂起的热门封面没有等待状态");
            SelectTab("HistoryTabButton");
            await UntilAsync(() => !released.ImagePending && !releasedShimmer.IsActive
                && ElementCompositionPreview.GetElementChildVisual(releasedShimmer) is null);
            late.Release.TrySetResult(true);
            await Task.Delay(150);
            Require(released.Poster is null && !released.ImagePending && popular.ViewModel.Items.Count == 0
                && !releasedShimmer.IsActive && ElementCompositionPreview.GetElementChildVisual(releasedShimmer) is null,
                "切标签释放后的迟到图片复活了热门封面或流光");
            Require(server.Writes.Count == 0, "热门加载态检查产生了写入");
            samples.Add(new { phase = "released", released.ImagePending, releasedShimmer.IsActive, writes = server.Writes.Count });

            Shimmer LoadingShimmer(MoviePilotPopularCard item)
            {
                var cover = Descendants(popular).OfType<Button>().Single(button => button.Name == "OpenCard" && ReferenceEquals(button.Tag, item));
                return Descendants(VisualTreeHelper.GetParent(cover)).OfType<Shimmer>().Single();
            }

            async Task CaptureSweepAsync(string phase, bool moving)
            {
                var root = _root.XamlRoot;
                var scale = root.RasterizationScale;
                var box = Bounds(shimmer, _root);
                ProbeCaptureGuard.ShimmerRegion[] regions = [new(box.Left, box.Top, box.Width, box.Height)];
                Require(Interop.Native.GetClientRect(_window!.Handle, out var client), "无法读取热门流光客户区");
                async Task<ProbeCaptureGuard.ShimmerLine> ScanAsync(string suffix)
                {
                    Require(card.ImagePending && shimmer.IsActive && ReferenceEquals(shimmer.XamlRoot, root)
                        && root.RasterizationScale == scale && Bounds(shimmer, _root) == box, "热门流光采样时卡片、位置或缩放变化");
                    var name = $"mp-popular-loading-{phase}-{suffix}-screen.png";
                    await SaveProbeScreenAsync(name);
                    using var stream = File.OpenRead(Path.Combine(_options.Paths.LogDirectory, name)).AsRandomAccessStream();
                    var decoder = await BitmapDecoder.CreateAsync(BitmapDecoder.PngDecoderId, stream);
                    Require(decoder.PixelWidth == client.Width && decoder.PixelHeight == client.Height, "热门流光实屏尺寸变化");
                    var pixels = (await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore,
                        new BitmapTransform(), ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage)).DetachPixelData();
                    return ProbeCaptureGuard.ReadShimmerLines(pixels, client.Width, client.Height, scale, 0, 0, regions).Single();
                }
                var first = await ScanAsync("first");
                var second = await ScanAsync("second");
                if (moving) await Task.Delay(470);
                var third = moving ? await ScanAsync("third") : second;
                var changed = first.Sums.Zip(second.Sums, third.Sums).Count(value =>
                    Math.Abs(value.First - value.Second) >= 9 || Math.Abs(value.First - value.Third) >= 9);
                samples.Add(new { phase, moving, changed, region = regions[0], scale, first = first.Sums, second = second.Sums, third = third.Sums });
                Require(moving ? changed >= 3 : changed == 0, $"热门封面 {phase} 实屏变化 {changed}/9，预期扫动={moving}");
            }
        }
        finally
        {
            posters.Release.TrySetResult(true);
            late.Release.TrySetResult(true);
            await WritePerformanceEvidenceAsync("mp-popular-loading-shimmer.json", samples);
        }

        void SelectTab(string name) => ((IToggleProvider)new ToggleButtonAutomationPeer(Get<ToggleButton>(page, name))
            .GetPattern(PatternInterface.Toggle)).Toggle();
        static bool HasExpectedVisual(Shimmer shimmer) => HomeMotion.DecorativeAnimationsEnabled
            ? ElementCompositionPreview.GetElementChildVisual(shimmer) is SpriteVisual { Size.X: > 0, Size.Y: > 0 }
            : ElementCompositionPreview.GetElementChildVisual(shimmer) is null;
    }

    private Task CheckPopularNavigationAsync() => CheckMoviePilotPosterNavigationAsync(subscription: false);

    private Task CheckSubscriptionPosterConnectedAsync() => CheckMoviePilotPosterNavigationAsync(subscription: true);

    private async Task CheckMoviePilotPosterNavigationAsync(bool subscription)
    {
        using var motion = new ProbeMotionScope();
        var observations = new List<object>();
        var png = await LibraryCoverFixtureAsync(1);
        var evidence = subscription ? "mp-subscription-connected" : "mp-popular-navigation";
        var entry = subscription ? "订阅详情分区" : "热门订阅";
        try
        {
            await CheckAsync(UiAnimationLevel.Full, hasPoster: true);
            await CheckAsync(UiAnimationLevel.Off, hasPoster: true);
            await CheckAsync(UiAnimationLevel.Full, hasPoster: false);
        }
        finally { await WritePerformanceEvidenceAsync(subscription ? "mp-subscription-connected.json" : "mp-popular-navigation.json", observations); }

        async Task CheckAsync(UiAnimationLevel level, bool hasPoster)
        {
            using var posters = new SearchPosterServer(png);
            var mediaId = subscription ? "1" : "42";
            var posterUrl = hasPoster ? (subscription ? "https://poster.invalid/1.png" : posters.Url) : "";
            var imageGate = Pending<bool>();
            using var server = new SubscriptionProbeServer
            {
                PopularPosterUrl = posterUrl,
                Poster = png
            };
            if (subscription)
            {
                foreach (var id in server.Items.Keys.Where(id => id != 1).ToArray()) server.Items.Remove(id);
                server.Items[1]["poster"] = posterUrl;
            }
            using var transport = new PosterNavigationDetailServer(server, mediaId, posterUrl);
            using var fixture = await CreateFixture(transport).SelectDefaultAsync();
            var service = await ConnectMoviePilotAsync(fixture);
            var frame = AddProbeFrame();
            var receipts = new List<CardDetailTransitionReceipt>();
            Action? detach = null;
            BitmapImage? sourceImage = null;
            FrameworkElement? sourceSurface = null;
            bool? sourceSettledAtNavigation = null;
            bool? prepared = null;
            bool? reusedImmediately = null;
            var opened = 0;
            var phase = hasPoster ? level.ToString().ToLowerInvariant() : "missing";
            var connected = false;
            var recorded = false;
            try
            {
                HomeMotion.ApplyPreference(level, HomeMotion.GpuPreferenceEnabled);
                connected = subscription && hasPoster && HomeMotion.ConnectedAnimationsEnabled;
                void Open(MoviePilotSubscriptionRequest target)
                {
                    opened++;
                    prepared = MoviePilotPosterTransition.IsPrepared(frame, target);
                    if (connected)
                    {
                        sourceSettledAtNavigation = sourceSurface is { Opacity: 1 }
                            && ArtworkArrival.CurrentBoard(sourceSurface) is null;
                        Require(sourceSettledAtNavigation == true, "订阅封面准备关联快照时没有结束到图淡入");
                    }
                    detach = MoviePilotPosterTransition.Observe(frame, receipts.Add);
                    Require(frame.Navigate(typeof(MoviePilotSubscriptionPage), target, new SuppressNavigationTransitionInfo()),
                        $"{entry}封面按钮没有正式进入详情");
                    reusedImmediately = frame.Content is MoviePilotSubscriptionPage arrived
                        && sourceImage is not null && ReferenceEquals(arrived.MediaViewModel.Poster, sourceImage);
                }
                var request = new MoviePilotSubscriptionsRequest(service, HomeLayout.MoviePilotMovies,
                    item => Open(new(service, item)), media => Open(new(service, null, Media: media)))
                { Tab = SubscriptionLibraryTab.Subscriptions };
                Require(frame.Navigate(typeof(MoviePilotSubscriptionsPage), request, new SuppressNavigationTransitionInfo()),
                    $"{entry}源页不能正式导航");
                var page = (MoviePilotSubscriptionsPage)frame.Content;
                await LayoutAsync(page);
                ((IToggleProvider)new ToggleButtonAutomationPeer(Get<ToggleButton>(page, subscription ? "DetailTabButton" : "PopularTabButton"))
                    .GetPattern(PatternInterface.Toggle)).Toggle();
                Button button;
                FrameworkElement source;
                ImageBrush? sourceBrush;
                if (subscription)
                {
                    var wall = Get<MoviePilotSubscriptionPosterWallView>(page, "PosterWall");
                    await UntilAsync(() => wall.ViewModel.Movies.Count == 1 && (hasPoster
                        ? wall.ViewModel.Movies[0].Poster is { PixelWidth: > 0 } : wall.ViewModel.Movies[0].Poster is null));
                    await LayoutAsync(wall);
                    var poster = Descendants(wall).OfType<MoviePilotSubscriptionPoster>()
                        .Single(value => value.Card?.Subscription.Id == 1);
                    sourceImage = poster.Card!.Poster;
                    source = poster.ConnectedPosterSurface;
                    sourceBrush = poster.ConnectedPosterBrush;
                    button = Get<Button>(poster, "SubscriptionCover");
                    await UntilAsync(() => HomeMotion.CurrentBoard(Get<StackPanel>(page, "DetailPanel")) is null);
                }
                else
                {
                    var popular = Get<MoviePilotSubscriptionPopularView>(page, "Popular");
                    await UntilAsync(() => popular.ViewModel.Items.Count == 1 && (hasPoster
                        ? popular.ViewModel.Items[0].Poster is { PixelWidth: > 0 }
                        : popular.ViewModel.Items[0] is { Poster: null, ImagePending: false }));
                    await LayoutAsync(popular);
                    await UntilAsync(() => HomeMotion.CurrentBoard(popular) is null);
                    var card = popular.ViewModel.Items.Single();
                    sourceImage = card.Poster;
                    button = Descendants(popular).OfType<Button>()
                        .Single(value => value.Name == "OpenCard" && ReferenceEquals(value.Tag, card));
                    var picture = Descendants(VisualTreeHelper.GetParent(button)).OfType<Grid>()
                        .Single(value => value.Background is ImageBrush);
                    source = picture;
                    sourceBrush = (ImageBrush)picture.Background;
                }
                Require(!hasPoster || sourceImage is { PixelWidth: > 0 }
                    && ReferenceEquals(sourceBrush?.ImageSource, sourceImage)
                    && CardDetailTransition.ArrangedSurface(source), $"{entry}没有可见的真实来源海报");
                sourceSurface = source;
                var sourceBounds = Bounds(source, _root);
                if (connected) await SaveProbeScreenAsync("mp-subscription-connected-source-screen.png");
                // 来源解码后才扣住详情图；正常导航重新取图，关联导航持续保留同地址的源位图。
                if (hasPoster)
                {
                    server.ImageGate = imageGate;
                    server.ImageGateUrl = posterUrl;
                }
                InvokeSubscriptionButton(button);
                await UntilAsync(() => frame.Content is MoviePilotSubscriptionPage && opened == 1);
                var detail = (MoviePilotSubscriptionPage)frame.Content;
                await UntilAsync(() => detail.MediaViewModel.Detail?.Media.MediaId == mediaId && !detail.MediaViewModel.Busy);
                await LayoutAsync(detail);
                var targetSurface = Get<Border>(detail, "DetailPosterSurface");
                var targetBrush = Get<ImageBrush>(detail, "DetailPosterBrush");
                Require(prepared == connected && frame.CanGoBack && transport.DetailReads == 1,
                    $"{entry} {phase} 导航准备、返回栈或详情读取次数错误");
                if (hasPoster && !connected)
                    await UntilAsync(() => Volatile.Read(ref server.GatedPortraitRequestCount) >= 1);
                if (connected)
                {
                    Require(reusedImmediately == true && ReferenceEquals(detail.MediaViewModel.Poster, sourceImage)
                        && ReferenceEquals(targetBrush.ImageSource, sourceImage) && !detail.MediaViewModel.PosterPending,
                        "订阅详情分区进入详情时没有立即接住同一张已解码海报");
                    await UntilAsync(() => receipts.Any(receipt => receipt.Terminal));
                    Require(receipts.Any(receipt => receipt is { Direction: "forward", Started: true, Terminal: false })
                        && receipts.Count(receipt => receipt.Terminal) == 1
                        && receipts.Single(receipt => receipt.Terminal) is
                        { Direction: "forward", Started: true, Completed: true, TimedOut: false, Reason: ConnectedMotionReason.None, PrepareToStartMs: >= 0 }
                        && receipts.All(receipt => receipt.ElapsedMs >= 0), "订阅详情分区封面原生关联动画未启动、未完成或重复结算");
                    Require(ReferenceEquals(detail.MediaViewModel.Poster, sourceImage)
                        && ReferenceEquals(targetBrush.ImageSource, sourceImage) && !imageGate.Task.IsCompleted,
                        "订阅详情分区封面飞行结束后、详情图到达前丢失了接力海报");
                    await SaveProbeScreenAsync("mp-subscription-connected-handoff-screen.png");
                }
                else
                {
                    Require(receipts.All(receipt => !receipt.Started), $"{entry} {phase} 普通导航仍启动了关联动画");
                    Require(reusedImmediately == false, $"{entry} {phase} 普通导航仍用了关联动画的海报接力");
                    if (hasPoster)
                        Require(detail.MediaViewModel.Poster is null && detail.MediaViewModel.PosterPending,
                            $"{entry}普通导航没有沿正常详情取图流程等待");
                    if (!hasPoster)
                        Require(detail.MediaViewModel.Poster is null && !detail.MediaViewModel.PosterPending
                            && detail.MediaViewModel.PosterEmptyVisibility == Visibility.Visible, $"{entry}缺图进入详情后没有正常缺图回退");
                }
                imageGate.TrySetResult(true);
                if (connected)
                {
                    await WaitForDiagnosticsFrameAsync();
                    Require(ReferenceEquals(detail.MediaViewModel.Poster, sourceImage)
                        && ReferenceEquals(targetBrush.ImageSource, sourceImage) && !detail.MediaViewModel.PosterPending,
                        "订阅详情分区封面落定后没有持续保留同地址的源位图");
                }
                else if (hasPoster)
                    await UntilAsync(() => detail.MediaViewModel.Poster is { PixelWidth: > 0 } replacement
                        && !ReferenceEquals(replacement, sourceImage) && ReferenceEquals(targetBrush.ImageSource, replacement)
                        && !detail.MediaViewModel.PosterPending);
                Require(opened == 1 && server.Writes.Count == 0, $"{entry}重复打开详情或产生了写入");
                Require(!connected || receipts.Count(receipt => receipt.Terminal) == 1, "订阅详情分区关联动画落定后又产生了终态回执");
                await SaveProbeScreenAsync($"{evidence}-{phase}-final-screen.png");
                observations.Add(new
                {
                    phase,
                    connected,
                    prepared,
                    reusedImmediately,
                    sourceSettledAtNavigation,
                    sourceBounds,
                    targetBounds = Bounds(targetSurface, _root),
                    opened,
                    transport.DetailReads,
                    server.GatedPortraitRequestCount,
                    writes = server.Writes.Count,
                    receipts
                });
                recorded = true;
            }
            finally
            {
                imageGate.TrySetResult(true);
                if (!recorded)
                    observations.Add(new { phase, connected, prepared, reusedImmediately, sourceSettledAtNavigation, opened, transport.DetailReads, receipts });
                detach?.Invoke();
                ClearAndRemoveProbeFrame(frame, frame.Content as IShellContent, clearBackStack: true);
            }
        }
    }

    // 仅补当前封面那部电影的匿名详情；列表、登录、订阅与图片仍走既有生产边界夹具。
    private sealed class PosterNavigationDetailServer(SubscriptionProbeServer server, string mediaId, string posterUrl) : DelegatingHandler(server)
    {
        internal int DetailReads { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Require(request.RequestUri!.Host == "moviepilot.invalid", "封面导航探针拒绝真实网络");
            if (request.Method == HttpMethod.Get && request.RequestUri.AbsolutePath == "/api/v1/media/" + mediaId)
            {
                DetailReads++;
                return Task.FromResult(Json(new
                {
                    title = mediaId == "1" ? "星际远航" : "热门电影夹具",
                    type = "电影",
                    year = "2026",
                    media_source = "themoviedb",
                    media_id = mediaId,
                    tmdb_id = int.Parse(mediaId, System.Globalization.CultureInfo.InvariantCulture),
                    poster_path = posterUrl,
                    overview = "匿名封面导航。"
                }));
            }
            return base.SendAsync(request, token);
        }
    }

    // 30 条恰好是一页。只给本例的内存服务加分页，不改首败重试空态和中英单行夹具。
    private async Task CheckHistoryPagingAsync()
    {
        var reads = new List<string>();
        var failures = new List<string>();
        HttpResponseMessage ReadHistory(HttpRequestMessage request)
        {
            var number = Query(request, "page");
            Require(number is "1" or "2" && Query(request, "count") == "30"
                && request.RequestUri!.AbsolutePath == "/api/v1/subscribe/history/" + Uri.EscapeDataString("电影"),
                "历史请求的分类、页码或条数错误");
            reads.Add(number!);
            if (number == "2" && reads.Count == 2) return new(System.Net.HttpStatusCode.BadRequest);
            var reply = Json(Enumerable.Range(number == "1" ? 1 : 31, number == "1" ? 30 : 1)
                .Select(id => new { id, name = $"匿名归档 {id:D2}", type = "电影", media_source = "themoviedb", media_id = $"{id}" }).ToArray());
            reply.Headers.Add("X-Total-Count", "31");
            return reply;
        }

        using var server = new SubscriptionProbeServer { HistoryRead = ReadHistory };
        using var service = SubscriptionService(server).Service;
        Require(await service.RefreshAvailabilityAsync(), "归档历史匿名连接失败");
        var page = new MoviePilotSubscriptionsPage();
        using var mounted = MountProbePage(page, restoreWindow: true);
        page.Attach(new MoviePilotSubscriptionsRequest(service, HomeLayout.MoviePilotMovies, _ => { }));
        await LayoutAtClientSizeAsync(page, 820, 680);
        var history = Get<MoviePilotSubscriptionHistoryView>(page, "History");
        var model = history.ViewModel;
        var rows = Get<StackPanel>(history, "Rows");
        var scroller = Get<ScrollViewer>(page, "Scroller");
        var notice = Get<InfoBar>(history, "Notice");
        var more = Get<Button>(history, "More");
        var tab = Get<ToggleButton>(page, "HistoryTabButton");
        var report = Path.Combine(_options.Paths.LogDirectory, "mp-history-paging.txt");
        var tabClicks = 0;
        async Task SelectAsync(ToggleButton button)
        {
            Require(button.IsEnabled && button.Focus(FocusState.Keyboard), "订阅分区页签不能聚焦");
            var previous = tabClicks;
            void Clicked(object sender, RoutedEventArgs _) { if (ReferenceEquals(sender, button)) tabClicks++; }
            button.Click += Clicked;
            try
            {
                ((IToggleProvider)new ToggleButtonAutomationPeer(button).GetPattern(PatternInterface.Toggle)).Toggle();
                await UntilAsync(() => tabClicks > previous);
                Require(tabClicks == previous + 1, "单次切换多次触发了页签操作");
            }
            finally { button.Click -= Clicked; }
        }
        bool InViewport(Windows.Foundation.Rect box) => box.Width > 0 && box.Height > 0
            && box.Left >= -1 && box.Right <= scroller.ViewportWidth + 1
            && box.Top >= -1 && box.Bottom <= scroller.ViewportHeight + 1;
        void Record(string phase, string detail)
        {
            var focus = FocusManager.GetFocusedElement(page.XamlRoot) as FrameworkElement;
            var focused = focus is null ? "none" : AutomationProperties.GetAutomationId(focus);
            File.AppendAllText(report, $"{phase} reads={string.Join(',', reads)} rows={rows.Children.Count} writes={server.Writes.Count} "
                + $"offset={scroller.VerticalOffset:F2} viewport={scroller.ViewportHeight:F2} focus={focused} tabClicks={tabClicks} {detail}{Environment.NewLine}");
        }
        void Expect(bool success, string failure)
        {
            if (!success) failures.Add(failure);
        }

        await SelectAsync(tab);
        await UntilAsync(() => tab.IsChecked == true && !model.Busy && rows.Children.Count == 30);
        await LayoutAsync(page);
        var original = rows.Children.ToArray();
        await ScrollProbeAsync(scroller, scroller.ScrollableHeight);
        Require(more.Visibility == Visibility.Visible && more.IsEnabled && more.Focus(FocusState.Keyboard), "首屏没有可操作的续读键");
        await LayoutAsync(page);
        Require(InViewport(Bounds(more, scroller)) && ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), more),
            "续读键未在视口内取得焦点");
        Record("before-more", $"retry={Bounds(more, scroller)}");
        InvokeSubscriptionButton(more);
        await UntilAsync(() => model.NoticeOpen && !model.Busy && more.IsEnabled);
        await LayoutAsync(page);
        Require(!model.CanRetry && rows.Children.Count == 30 && more.Visibility == Visibility.Visible && notice.IsOpen
            && !string.IsNullOrWhiteSpace(notice.Message), "续页失败没有保留原记录与继续操作");
        var error = Bounds(notice, scroller);
        var retry = Bounds(more, scroller);
        var visible = InViewport(error);
        var retryVisible = InViewport(retry);
        var retryFocused = ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), more);
        Record("failed", $"notice={error} retry={retry} visible={visible} retryVisible={retryVisible} "
            + $"retryFocused={retryFocused} retained={rows.Children.SequenceEqual(original)}");
        await SaveProbeScreenAsync("mp-history-paging-error-screen.png");
        Expect(visible && retryVisible, "续页失败后，错误说明或续读键不在屏内");
        Expect(rows.Children.SequenceEqual(original), "续页失败重建了已读记录");
        await ScrollProbeAsync(scroller, scroller.ScrollableHeight);
        InvokeSubscriptionButton(more);
        await UntilAsync(() => !model.Busy && !model.NoticeOpen && rows.Children.Count == 31);
        await LayoutAsync(page);
        Require(reads.SequenceEqual(new[] { "1", "2", "2" }) && more.Visibility == Visibility.Collapsed
            && !notice.IsOpen && model.Items.Select(item => item.Id).SequenceEqual(Enumerable.Range(1, 31)),
            "加载更多没有只重试失败页，或记录重复、提示未消失");
        Expect(rows.Children.Take(30).SequenceEqual(original), "续页成功重建了已读记录");
        var delete = Descendants(rows).OfType<Button>().Single(button => AutomationProperties.GetAutomationId(button) == "SubscriptionHistoryDelete_31");
        await ScrollProbeAsync(scroller, scroller.ScrollableHeight);
        Require(delete.Focus(FocusState.Keyboard), "末条归档无法键盘聚焦删除");
        await LayoutAsync(page);
        Require(InViewport(Bounds(delete, scroller)) && ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), delete),
            "取消测试之前末条删除按钮未在视口内取得焦点");
        var beforeCancel = scroller.VerticalOffset;
        Record("before-cancel", $"last={Bounds(delete, scroller)}");
        await SaveProbeScreenAsync("mp-history-paging-before-cancel-screen.png");
        InvokeSubscriptionButton(delete);
        await UntilAsync(() => DialogsFor(_root.XamlRoot).Length == 1);
        var confirm = DialogsFor(_root.XamlRoot).Single();
        try
        {
            await LayoutAsync(confirm);
            Require(confirm.DefaultButton == ContentDialogButton.Close && confirm.Content is string question
                && question.Contains("匿名归档 31", StringComparison.Ordinal), "历史删除没有核对目标或默认不是取消");
            await SaveProbeScreenAsync("mp-history-paging-confirm-screen.png", PopupContaining(confirm));
            var close = Descendants(confirm).OfType<Button>().Single(button => button.Name == "CloseButton");
            Require(close.Focus(FocusState.Keyboard), "历史确认层取消键不能聚焦");
            InvokeSubscriptionButton(close);
            await UntilAsync(() => !model.Busy && DialogsFor(_root.XamlRoot).Length == 0);
        }
        finally { if (confirm.IsLoaded) confirm.Hide(); }
        await LayoutAsync(page);
        Require(server.Writes.Count == 0 && rows.Children.Count == 31 && model.Items.Last().Id == 31, "取消删除产生写入或丢失末条历史");
        var retained = delete.IsLoaded && Descendants(rows).Contains(delete);
        var restored = ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), delete);
        Record("cancelled", $"retained={retained} restored={restored} expectedOffset={beforeCancel:F2}");
        await SaveProbeScreenAsync("mp-history-paging-cancelled-screen.png");
        Expect(retained && restored && Math.Abs(scroller.VerticalOffset - beforeCancel) < 2, "取消历史删除后原按钮、焦点或滚动位置丢失");

        var beforeRepeat = scroller.VerticalOffset;
        var last = rows.Children.Last();
        await SelectAsync(tab);
        await LayoutAsync(page);
        await UntilAsync(() => !model.Busy);
        Record("repeat", $"selected={tab.IsChecked} expectedOffset={beforeRepeat:F2}");
        await SaveProbeScreenAsync("mp-history-paging-repeat-screen.png");
        Expect(tab.IsChecked == true && rows.Children.Count == 31 && ReferenceEquals(last, rows.Children.Last())
            && reads.Count == 3 && Math.Abs(scroller.VerticalOffset - beforeRepeat) < 2, "重按历史页签又读了第一页或丢失阅读位置");
        var count = reads.Count;
        await SelectAsync(Get<ToggleButton>(page, "DetailTabButton"));
        await UntilAsync(() => history.Visibility == Visibility.Collapsed);
        await SelectAsync(tab);
        await UntilAsync(() => rows.Children.Count == 30 && !model.Busy && history.Visibility == Visibility.Visible);
        await LayoutAsync(page);
        Record("reenter", $"selected={tab.IsChecked}");
        Require(reads.Count == count + 1 && reads.Last() == "1" && server.Writes.Count == 0 && scroller.VerticalOffset < 2,
            "切走再进未重新读取首屏，或产生写入");
        Require(tabClicks == 4 && !ReferenceEquals(original[0], rows.Children[0]) && !delete.IsLoaded,
            "页签操作次数有误，或重新进入后仍保留之前的历史按钮");
        Require(failures.Count == 0, string.Join("，", failures));
    }
}
