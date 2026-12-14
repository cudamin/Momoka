using System.Net;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Momoka.Emby;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    /// <summary>
    /// 用真实搜索按钮和重试按钮走到匿名 HTTP。PageArrived 在页面自己的处理器之后观察生产动画，
    /// 避免把“截图时动画已经结束”误判为没有进场。
    /// </summary>
    private async Task SearchMotionAsync()
    {
        using var fixture = CreateFixture();
        var server = new SearchMotionServer(await FixtureImageAsync(320, 480));
        fixture.Transport.Reply = server.ReplyAsync;
        await fixture.SelectAsync("search-motion.invalid", kind: MediaServerKind.Emby);
        fixture.Settings.AggregateMode = false;

        var frame = new Frame();
        _root.Children.Add(frame);
        var previousPreference = HomeMotion.PreferenceEnabled;
        HomeMotion.ApplyPreference(true);
        try
        {
            ResizeProbeClient(1100, 760);
            Require(frame.Navigate(typeof(LibraryPage), LibraryRequest.Search(fixture.Services)), "搜索动效页导航失败");
            var page = (LibraryPage)frame.Content;
            await UntilAsync(() => page.IsReady && !page.ViewModel.Busy);
            await LayoutAsync(page);

            var input = Get<AutoSuggestBox>(page, "SearchInput");
            var query = Descendants(input).OfType<Button>().Single(button => button.Name == "QueryButton");
            var results = Get<ScrollViewer>(page, "SearchGroupsScroll");
            var empty = Get<FrameworkElement>(page, "LibraryEmptyPanel");
            var notice = Get<InfoBar>(page, "LibraryNoticeBar");
            var retry = Get<Button>(page, "LibraryRetryButton");
            var animated = HomeMotion.AnimationsEnabled;
            var arrivals = new List<bool>();
            void Submit(string text)
            {
                input.Text = text;
                Invoke(query);
            }
            static void Invoke(Button button) => ((IInvokeProvider)new ButtonAutomationPeer(button)
                .GetPattern(PatternInterface.Invoke)).Invoke();
            static bool Settled(FrameworkElement element) => element.Opacity == 1
                && (element.RenderTransform as TranslateTransform)?.Y is null or 0;
            async Task CaptureAsync(string name, FrameworkElement surface)
            {
                await LayoutAsync(page);
                await UntilAsync(() => surface.ActualHeight > 0 && Settled(surface) && HomeMotion.CurrentBoard(surface) is null
                    && VisibilityReveal.CurrentBoard(surface) is null);
                await SaveRenderAsync(page, $"search-motion-{name}.png");
            }
            void OnRowsArrived()
            {
                arrivals.Add(HomeMotion.CurrentBoard(results) is not null);
            }
            page.ViewModel.PageArrived += OnRowsArrived;
            try
            {
                Require(HomeMotion.CurrentBoard(results) is null && server.Searches.Count == 0,
                    "最近搜索初次上树不应发送查询或触发分组入场");
                Submit("快速");
                await UntilAsync(() => arrivals.Count == 1 && !page.ViewModel.Busy);
                Require(arrivals[0] == animated && results.Visibility == Visibility.Visible
                    && page.ViewModel.SearchGroups.Count > 0 && page.ViewModel.Cards.Count == 1,
                    "首批分组结果或动效开关不符");
                Submit("无结果");
                await UntilAsync(() => arrivals.Count == 2 && empty.Visibility == Visibility.Visible && !page.ViewModel.Busy);
                Require(HomeMotion.CurrentBoard(results) is null && Settled(results), "快速反向未立即复位旧结果区");
                Require(page.ViewModel.Cards.Count == 0 && !notice.IsOpen && !arrivals.Last(),
                    "快速改搜后空态保留了旧卡片、错误提示或结果入场");

                Submit("星海");
                await UntilAsync(() => arrivals.Count == 3);
                Require(arrivals[2] == animated && page.ViewModel.SearchGroups.Count > 0
                    && page.ViewModel.Cards.Count == LibraryBrowse.ChunkSize,
                    "分页搜索首批结果未呈现或没有按开关执行一次入场");
                if (animated) await SampleLibraryMotionAsync("搜索结果", results, () => ((TranslateTransform)results.RenderTransform).Y);
                await LayoutAsync(page);
                Require(results.ScrollableHeight > 0, "分页夹具未产生可滚动结果");
                results.ChangeView(null, results.ScrollableHeight, null, disableAnimation: true);
                await UntilAsync(() => server.SecondPageEntered.Task.IsCompleted);
                await UntilAsync(() => HomeMotion.CurrentBoard(results) is null && Settled(results));
                server.SecondPageRelease.TrySetResult();
                await UntilAsync(() => page.ViewModel.Cards.Count == LibraryBrowse.ChunkSize + 1 && arrivals.Count == 4
                    && !page.ViewModel.Busy);
                Require(!arrivals[3] && Settled(results), "滚动追加重播了整区入场");
                await CaptureAsync("results", results);

                Submit("清空");
                await UntilAsync(() => empty.Visibility == Visibility.Visible && !page.ViewModel.Busy);
                Require(page.ViewModel.Cards.Count == 0 && !notice.IsOpen && !arrivals.Last(),
                    "空态保留了旧卡片、错误提示或分组入场");
                if (animated) await SampleLibraryMotionAsync("搜索空态", empty, () => empty.Opacity);
                await CaptureAsync("empty", empty);

                Submit("云间");
                await UntilAsync(() => notice.IsOpen && retry.Visibility == Visibility.Visible && !page.ViewModel.Busy);
                Require(notice.Visibility == Visibility.Visible && empty.Visibility == Visibility.Collapsed && retry.IsEnabled,
                    "搜索失败没有显示可重试的错误提示");
                if (animated) await SampleLibraryMotionAsync("搜索错误", notice, () => notice.Opacity);
                await CaptureAsync("error", notice);
                server.FailRead = false;
                Invoke(retry);
                await UntilAsync(() => !notice.IsOpen && !page.ViewModel.Busy && page.ViewModel.Cards.Count == 1);
                Require(arrivals.Last() == animated && page.ViewModel.Cards[0].Item.Name == "云间 1"
                    && empty.Visibility == Visibility.Collapsed && results.Visibility == Visibility.Visible,
                    "重试后没有收起错误并呈现当前结果");
                await CaptureAsync("recovered", results);

                var previous = arrivals.Count;
                Submit("云间");
                await UntilAsync(() => arrivals.Count > previous && !page.ViewModel.Busy);
                Require(!arrivals.Last() && Settled(results), "相同关键词和分类重复提交重播了结果入场");

                HomeMotion.ApplyPreference(false);
                Submit("静态");
                await UntilAsync(() => page.ViewModel.Cards.FirstOrDefault()?.Item.Name == "静态 1" && !page.ViewModel.Busy);
                Require(!arrivals.Last() && Settled(results), "关闭动效后结果未直接落定");
                Require(server.Searches.SequenceEqual(new[] { "快速", "无结果", "星海", "星海", "清空", "云间", "云间", "云间", "静态" }),
                    "匿名搜索请求次数或顺序不符合预期：" + string.Join(",", server.Searches));
                Require(fixture.Actions.Plays == 0 && server.Writes == 0, "搜索动效探针产生了播放或写请求");
                await File.WriteAllTextAsync(Path.Combine(_options.Paths.LogDirectory, "search-motion.txt"),
                    $"动画开关={animated}，首批、快速清空、新词、追加、空态、重试、重复、关闭后到达时动效={string.Join(",", arrivals)}；零媒体写入和播放。\n");
            }
            finally
            {
                page.ViewModel.PageArrived -= OnRowsArrived;
            }
        }
        finally
        {
            (frame.Content as IShellContent)?.Release();
            _root.Children.Remove(frame);
            HomeMotion.ApplyPreference(previousPreference);
            ResizeProbeClient(1420, 980);
        }
    }

    private sealed class SearchMotionServer(byte[] poster)
    {
        internal List<string> Searches { get; } = [];
        internal int Writes { get; private set; }
        internal bool FailRead { get; set; } = true;

        internal async Task<HttpResponseMessage> ReplyAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (request.Method != HttpMethod.Get)
            {
                Writes++;
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
            }

            var path = request.RequestUri!.AbsolutePath;
            if (path.Contains("/Images/", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(poster) };
            if (path.EndsWith("/System/Info/Public", StringComparison.Ordinal))
                return Json(new { ProductName = "Emby", ServerName = "匿名搜索动效", Version = "4.10.1.0" });
            if (path.EndsWith("/Users/Me", StringComparison.Ordinal) || path.EndsWith("/Users/user", StringComparison.Ordinal))
                return Json(new { Id = "user", Name = "user", Policy = new { IsAdministrator = false } });
            if (path.EndsWith("/Items", StringComparison.Ordinal) && Query(request, "SearchTerm") is { } term)
            {
                Searches.Add(term);
                if (term == "云间" && FailRead) return new HttpResponseMessage(HttpStatusCode.BadRequest);
                var start = int.Parse(Query(request, "StartIndex") ?? "0", System.Globalization.CultureInfo.InvariantCulture);
                if (term == "星海" && start > 0)
                {
                    SecondPageEntered.TrySetResult();
                    await SecondPageRelease.Task.WaitAsync(token);
                }
                var total = term switch { "清空" or "无结果" => 0, "星海" => LibraryBrowse.ChunkSize + 1, _ => 1 };
                var items = Enumerable.Range(1, total).Skip(start).Take(LibraryBrowse.ChunkSize).Select(index => new EmbyItem
                {
                    Id = $"search-motion-{index}",
                    Name = $"{term} {index}",
                    Type = EmbyItemType.Movie,
                    ImageTags = new() { ["Primary"] = "poster" }
                }).ToArray();
                return Json(new { Items = items, TotalRecordCount = total });
            }
            return FakeTransport.Standard(request);
        }

        internal TaskCompletionSource SecondPageEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource SecondPageRelease { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
