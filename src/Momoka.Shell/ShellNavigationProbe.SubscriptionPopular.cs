using System.Runtime.InteropServices.WindowsRuntime;
using Momoka.Emby;
using Momoka.MoviePilot;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task MoviePilotPopularPosterAsync()
    {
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
