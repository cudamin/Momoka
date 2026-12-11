using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task PerformanceSidebarLibraryNavigationAsync()
    {
        using var fixture = CreateFixture();
        await fixture.SelectAsync();
        fixture.Session.TakeRestoredViews();
        var firstLibrary = new EmbyItem
        {
            Id = "sidebar-library-a",
            Name = "匿名媒体库甲",
            Type = EmbyItemType.CollectionFolder,
            CollectionType = "movies"
        };
        var secondLibrary = new EmbyItem
        {
            Id = "sidebar-library-b",
            Name = "匿名媒体库乙",
            Type = EmbyItemType.CollectionFolder,
            CollectionType = "movies"
        };
        var libraries = new[] { firstLibrary, secondLibrary };
        fixture.Settings.Ui.EnableImmersive = false;
        fixture.Settings.Ui.AnimationsEnabled = true;
        fixture.Settings.Ui.HomeRows = HomeLayout.Save(HomeLayout.Plan(null, libraries));
        foreach (var row in fixture.Settings.Ui.HomeRows) row.Visible = row.Key == HomeLayout.Libraries;

        var firstRead = Pending<CancellationToken>();
        var releaseFirst = Pending<bool>();
        var firstReply = Pending<bool>();
        var secondFilm = new EmbyItem { Id = "sidebar-film-b", Name = "乙库电影", Type = EmbyItemType.Movie };
        fixture.Transport.Reply = async (request, token) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/Views", StringComparison.Ordinal))
                return Json(new ItemsResult { Items = [.. libraries], TotalRecordCount = libraries.Length });
            if (!path.EndsWith("/Items", StringComparison.Ordinal)) return FakeTransport.Standard(request);
            var parentId = Query(request, "ParentId");
            if (parentId == firstLibrary.Id)
            {
                firstRead.TrySetResult(token);
                // 模拟服务端已经在处理请求，客户端取消后仍能收到迟到的旧响应。
                await releaseFirst.Task.ConfigureAwait(false);
                firstReply.TrySetResult(true);
                var firstFilm = new EmbyItem { Id = "sidebar-film-a", Name = "甲库电影", Type = EmbyItemType.Movie };
                return Json(new ItemsResult { Items = [firstFilm], TotalRecordCount = 1 });
            }
            return parentId == secondLibrary.Id
                ? Json(new ItemsResult { Items = [secondFilm], TotalRecordCount = 1 })
                : FakeTransport.Standard(request);
        };

        var preference = HomeMotion.PreferenceEnabled;
        var shell = new ShellPage();
        shell.Attach(fixture.Services);
        _root.Children.Add(shell);
        var sink = new BrowseTimingSink();
        string? firstRun = null;
        string? secondRun = null;
        var animationsEnabled = false;
        var motionAtFirstSelectionReturn = false;
        var firstCanceled = false;
        var completed = false;
        try
        {
            HomeMotion.ApplyPreference(true);
            animationsEnabled = HomeMotion.AnimationsEnabled;
            ResizeProbeClient(1280, 800);
            await LayoutAsync(shell);
            await (Task)Call(shell, "EnterShellAsync")!;
            await UntilAsync(() => shell.ActiveContentReady && shell.LibraryViews.Count == libraries.Length);
            await LayoutAsync(shell);
            Require(!firstRead.Task.IsCompleted, "打开侧栏前已发出甲库列表请求，无法观察点击后的加载");

            var sidebar = Get<NavigationView>(shell, "Sidebar");
            NavigationViewItem FindLibrary(EmbyItem library)
            {
                var tag = HomeLayout.LibraryKey(shell.LibraryViews.Single(view => view.Id == library.Id));
                return sidebar.MenuItems.OfType<NavigationViewItem>().Single(item => Equals(item.Tag, tag));
            }

            var firstItem = FindLibrary(firstLibrary);
            var secondItem = FindLibrary(secondLibrary);
            NavigationTiming.Start(new NavigationTimingRecorder(sink));
            firstRun = SelectLibrary(firstItem);
            motionAtFirstSelectionReturn = sink.Has(firstRun, "browse-motion-start");
            var firstToken = await firstRead.Task.WaitAsync(TimeSpan.FromSeconds(3));
            await UntilAsync(() => sink.Has(firstRun, "browse-first-frame"));
            AssertStages(firstRun);
            Require(!animationsEnabled || motionAtFirstSelectionReturn, "侧栏选择返回时页面动画尚未启动");
            Require(shell.Pages.Content is LibraryPage firstPage && firstPage.HeadingText == firstLibrary.Name
                && !firstPage.IsReady && !firstReply.Task.IsCompleted
                && ReferenceEquals(sidebar.SelectedItem, firstItem), "甲库响应挂起时侧栏没有切到正确的库页");

            secondRun = SelectLibrary(secondItem);
            firstCanceled = firstToken.IsCancellationRequested;
            Require(firstCanceled, "切换到乙库没有取消甲库列表请求");
            await UntilAsync(() => shell.Pages.Content is LibraryPage page && page.IsReady);
            AssertStages(secondRun);

            releaseFirst.TrySetResult(true);
            await firstReply.Task.WaitAsync(TimeSpan.FromSeconds(3));
            await LayoutAsync(shell);
            var secondPage = (LibraryPage)shell.Pages.Content;
            var secondTitle = Get<TextBlock>(secondPage, "LibraryTitle");
            Require(ReferenceEquals(sidebar.SelectedItem, secondItem) && Equals(shell.CurrentTag, secondItem.Tag)
                && secondTitle.Text == secondLibrary.Name && secondTitle.Visibility == Visibility.Visible && secondTitle.ActualHeight > 0
                && secondPage.ViewModel.Cards.Select(card => card.Item.Id).SequenceEqual([secondFilm.Id]),
                "甲库的迟到响应覆盖了乙库标题、选中项或列表");
            Require(fixture.Actions.Plays == 0 && fixture.Transport.Requests.All(value => value.StartsWith("GET ", StringComparison.Ordinal)),
                "侧栏切库探针发生播放或服务写入");
            completed = true;

            string SelectLibrary(NavigationViewItem item)
            {
                var before = sink.Snapshot().Count(IsSidebarClick);
                // 基线没有侧栏专用 click 标记时，仍可从同一控件入口读取旧导航时序。
                var baselineRun = NavigationTiming.Click("probe-sidebar-library")!;
                SelectSidebarItem(item);
                var clicks = sink.Snapshot().Where(IsSidebarClick).ToArray();
                var run = clicks.Length > before ? clicks[^1].RunId : baselineRun.RunId;
                Require(clicks.Length <= before + 1, "侧栏一次选择启动了多次切库");
                return run;
            }

            void AssertStages(string run)
            {
                var entries = sink.Snapshot().Where(entry => entry.RunId == run).ToArray();
                var stages = entries.Select(entry => entry.Stage).ToArray();
                var first = Array.IndexOf(stages, "browse-first-frame");
                var reload = Array.IndexOf(stages, "reload-start");
                Require(first >= 0 && first < reload, "库页首帧之前已开始加载列表：" + string.Join(',', stages));
                var motion = Array.IndexOf(stages, "browse-motion-start");
                var attach = Array.IndexOf(stages, "attach-begin");
                Require(animationsEnabled ? motion >= 0 && motion < attach : motion < 0,
                    "侧栏切库动画与页面初始化的顺序错误：" + string.Join(',', stages));
                Require(entries.Any(IsSidebarClick), "侧栏切库阶段没有使用实际点击的计时记录");
            }
        }
        finally
        {
            try
            {
                await WritePerformanceEvidenceAsync("sidebar-library-navigation.json", new
                {
                    completed,
                    animationsEnabled,
                    motionAtFirstSelectionReturn,
                    firstRun,
                    secondRun,
                    firstCanceled,
                    firstResponseReturned = firstReply.Task.IsCompleted,
                    events = sink.Snapshot()
                });
            }
            finally
            {
                Call(shell, "StopMoviePilotMonitoring");
                Call(shell, "ReleaseContent");
                shell.SignInRoot.Detach();
                _root.Children.Remove(shell);
                releaseFirst.TrySetResult(true);
                NavigationTiming.Stop();
                HomeMotion.ApplyPreference(preference);
            }
        }

        static bool IsSidebarClick(NavigationTimingEvent entry) => entry.Scenario == "sidebar-library" && entry.Stage == "click";
    }
}
