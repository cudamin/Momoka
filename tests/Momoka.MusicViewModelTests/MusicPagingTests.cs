using System.Collections.Specialized;
using System.Globalization;
using System.Net;
using System.Xml.Linq;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Momoka.Emby;
using Momoka.Music;
using Momoka.Shell.Views;
using Windows.System;

namespace Momoka.MusicViewModelTests;

internal static class MusicPagingTests
{
    internal static IEnumerable<(string Name, Func<Task> Run)> Cases()
    {
        yield return ("墙分页原生入口独立于曲目 Footer，绑定通知不冻结", WallEntryAsync);
        yield return ("曲目 Footer 分页入口保留并具备自动化名称", TrackEntryAsync);
        yield return ("墙分页按钮随悬浮播放栏避让并能恢复", ClearanceAsync);
        yield return ("音乐长标题在剩余宽度裁切，读数与刷新独立保留", HeaderAsync);
        yield return ("Ctrl+F聚焦已附加且可用的音乐搜索，离页和隐藏时放行", FindAsync);
        yield return ("音乐搜索框复用共用输入补偿，漏送退格按下删除单字或选区", MusicSearchBackspaceAsync);
        yield return ("音乐搜索框原生退格、组字和修饰键不重复补删，离页解除", MusicSearchBackspaceGuardsAsync);
        foreach (var section in new[] { MusicSection.Albums, MusicSection.Artists, MusicSection.Playlists })
            foreach (var total in new[] { 81, 100, 160 })
                yield return ($"{section} {total} 项能经正式页面入口取得第 81 项与末页", () => WallPagesAsync(section, total));
        yield return ("曲目与收藏经原入口取得第二页，集合原地追加", TrackPagesAsync);
        yield return ("空库、单曲与两首歌曲的重复进入", SmallLibrariesAsync);
        yield return ("歌曲乱序仅限整库，刷新、返回歌曲和清空搜索恢复本次顺序", TrackOrderScopeAsync);
        yield return ("自动乱序关闭后立即恢复原序，记住选择且不影响点歌时的队列", ShufflePreferenceAsync);
        yield return ("关闭自动乱序取消未完成的预读，迟到结果不会覆盖原序", CancelShuffleAsync);
        yield return ("服务端单次最多返回 50 首时仍收齐乱序列表", ShortTracksAsync);
        yield return ("乱序歌曲加载失败重试时不跳页，队列不受影响", ShuffleRetryAsync);
        yield return ("预读时曲库发生变化，刷新后可正常打开", ChangedLibraryAsync);
        foreach (var total in new[] { 81, 100, 160, 161, 1_000, 10_000 })
            yield return ($"{total} 首歌曲跨页乱序不重不漏，播放队列与列表一致", () => ShuffledPagesAsync(total));
        yield return ("读取第二页时重复点击不会并发或取消当前页", DuplicateMoreAsync);
        yield return ("第二页失败保留列表与分页入口，重试复用当前偏移", RetryMoreAsync);
        yield return ("墙模式切换拒绝前一分区迟到第二页", SectionSwitchAsync);
        yield return ("快速切回专辑，过期的首轮请求不能重播入场或重置滚动位置", SectionEntranceAsync);
        yield return ("分区首次失败清除旧计数，不滚动不入场，刷新后恢复内容", SectionRetryAsync);
        yield return ("空分区只展示空态，不给空墙或空曲目表额外入场", EmptySectionAsync);
        yield return ("刷新失败时停掉当前入场，重试成功不重播", SectionRefreshAsync);
        yield return ("原生回车只中断分区入场一次，组字确认不打断", () => SectionSearchAsync(native: true));
        yield return ("补送回车搜索也中断分区入场", () => SectionSearchAsync(native: false));
        yield return ("搜索抢先完成后旧分区响应不覆盖内容或滚位", () => SectionCancelledAsync(leave: false));
        yield return ("离页取消分区请求，迟到响应不再入场", () => SectionCancelledAsync(leave: true));
        yield return ("音乐离页后的迟到查询和刷新不会打断已释放内容", SectionReleasedInputAsync);
        yield return ("页面释放与重新附加身份拒绝旧第二页", IdentitySwitchAsync);
        yield return ("服务器空第二页结束分页且不清空已有列表", EmptyMoreAsync);
        foreach (var test in MusicPagingProbeTests.Cases()) yield return test;
    }

    private static Task HeaderAsync()
    {
        var title = Named(ReadPage(), "MusicTitle");
        var grid = title.Parent!;
        Require(grid.Name.LocalName == "Grid" && Definitions(grid, "Column") == "Auto,*,Auto"
            && (string?)title.Attribute("Grid.Column") == "1",
            "长标题必须按剩余列宽测量，计数按内容宽度保留");
        Require((string?)title.Attribute("TextTrimming") == "CharacterEllipsis"
            && (string?)title.Attribute("ToolTipService.ToolTip") == "{x:Bind ViewModel.Title, Mode=OneWay}"
            && (string?)title.Attribute("AutomationProperties.HeadingLevel") == "Level1", "标题丢失裁切、全文或一级标题语义");
        Require((string?)Named(new XDocument(new XElement(grid)), "MusicCount").Attribute("Grid.Column") == "2", "计数没有自己的列");
        Require(grid.Parent!.Name.LocalName == "Grid" && (string?)title.Attribute("Style") == "{StaticResource EgPageTitleStyle}"
            && !ReadPage().Descendants().Any(element => (string?)element.Attribute("Text") == "音乐库"), "音乐标题没有统一为其他媒体库的单行库名");
        var search = Named(ReadPage(), "MusicSearch");
        var accelerator = search.Descendants(Presentation + "KeyboardAccelerator").Single();
        Require((string?)accelerator.Attribute("Key") == "F" && (string?)accelerator.Attribute("Modifiers") == "Control"
            && (string?)accelerator.Attribute("Invoked") == "CtrlF_Invoked", "音乐搜索未接原生Ctrl+F");
        return Task.CompletedTask;
    }

    private static async Task FindAsync()
    {
        await using var fixture = new Fixture();
        var page = new MusicLibraryPage(fixture.Library());
        Require(!page.InvokeFind() && page.MusicSearch.FocusCalls == 0, "未附加页面消费快捷键");
        page.AttachSearch(new LibraryRequest { Services = new EmptySearchServices(), Title = "音乐" });
        Require(page.InvokeFind(), "有效搜索没有获得焦点");
        page.MusicSearch.Visibility = Visibility.Collapsed;
        Require(!page.InvokeFind(), "隐藏搜索消费快捷键");
        page.MusicSearch.Visibility = Visibility.Visible;
        page.MusicSearch.IsLoaded = false;
        Require(!page.InvokeFind(), "未加载搜索消费快捷键");
        page.MusicSearch.IsLoaded = true;
        page.MusicSearch.IsEnabled = false;
        Require(!page.InvokeFind(), "禁用搜索消费快捷键");
        page.MusicSearch.IsEnabled = true;
        page.MusicSearch.AcceptFocus = false;
        Require(!page.InvokeFind(), "聚焦失败消费快捷键");
        page.MusicSearch.AcceptFocus = true;
        page.ReleaseSearch();
        Require(!page.InvokeFind() && page.MusicSearch.FocusCalls == 2, "离页仍尝试聚焦");
    }

    private static Task MusicSearchBackspaceAsync()
    {
        var page = new MusicLibraryPage(new Momoka.Shell.ViewModels.MusicLibraryViewModel());
        var field = new TextBox { Text = "甲👨‍👩‍👧乙" };
        page.FocusSearch(field);
        field.Select(field.Text.Length - 1, 0);
        Require(field.Release(VirtualKey.Back), "漏送退格的抬起没有补删或标记处理");
        Require(field.Text == "甲乙" && field.SelectionStart == 1, "补删没有按可见字符删除光标左边一字");
        field.Select(0, 0);
        Require(!field.Release(VirtualKey.Back) && field.Text == "甲乙", "开头退格越界删除或错误标记");
        field.Select(0, field.Text.Length);
        Require(field.Release(VirtualKey.Back) && field.Text.Length == 0, "选区没有被退格清空");
        return Task.CompletedTask;
    }

    private static Task MusicSearchBackspaceGuardsAsync()
    {
        var page = new MusicLibraryPage(new Momoka.Shell.ViewModels.MusicLibraryViewModel());
        var field = new TextBox { Text = "甲乙" };
        page.FocusSearch(field);
        field.Select(field.Text.Length, 0);
        field.Press(VirtualKey.Back);
        Require(!field.Release(VirtualKey.Back) && field.Text == "甲乙", "原生退格被重复补删");

        field.BeginComposition();
        Require(!field.Release(VirtualKey.Back) && field.Text == "甲乙", "组字期间退格被页面抢删");
        InputKeyboardSource.KeysDown.Add(VirtualKey.Back);
        try { field.EndComposition(); }
        finally { InputKeyboardSource.KeysDown.Remove(VirtualKey.Back); }
        Require(!field.Release(VirtualKey.Back) && field.Text == "甲乙", "组字末尾的退格被重复补删");

        InputKeyboardSource.KeysDown.Add(VirtualKey.Control);
        try { Require(!field.Release(VirtualKey.Back), "Ctrl+退格被页面抢处理"); }
        finally { InputKeyboardSource.KeysDown.Remove(VirtualKey.Control); }
        Require(field.Release(VirtualKey.Back) && field.Text == "甲", "后续普通退格不能恢复补删");

        page.ReleaseSearchInput();
        Require(!field.Release(VirtualKey.Back) && field.Text == "甲", "离页后仍补删");
        return Task.CompletedTask;
    }

    private sealed class EmptySearchServices : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }

    private static Task WallEntryAsync()
    {
        var page = ReadPage();
        var wall = Named(page, "WallMoreButton");
        Require(wall.Name.LocalName == "Button" && (string?)wall.Attribute("Click") == "OnMore", "墙没有调用正式 OnMore 的原生 Button");
        Require((string?)wall.Attribute("AutomationProperties.AutomationId") == "MusicWallLoadMore"
            && !string.IsNullOrWhiteSpace((string?)wall.Attribute("AutomationProperties.Name")), "墙分页按钮缺少自动化定位或名称");
        Require((string?)wall.Attribute(Xaml + "Uid") == "MusicLibraryPage_LoadMore", "墙分页按钮没有接入现有 resw 本地化路径");
        var resources = XDocument.Load(Path.Combine(FindRoot(), "src", "Momoka.Shell", "Strings", "zh-Hans", "Resources.resw"));
        foreach (var key in new[] { "MusicLibraryPage_LoadMore.Content", "MusicLibraryPage_LoadMore.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name" })
            Require(!string.IsNullOrWhiteSpace(resources.Descendants("data").Single(data => (string?)data.Attribute("name") == key).Element("value")?.Value),
                "分页本地化文案缺失：" + key);
        Require((string?)wall.Attribute("Visibility") == "{x:Bind local:MusicLibraryPage.Show(ViewModel.MoreAvailable), Mode=OneWay}",
            "墙分页显隐未跟随 MoreAvailable 的实时绑定");
        var host = Named(page, "WallHost");
        Require(ReferenceEquals(wall.Parent, host) && (string?)wall.Attribute("Grid.Row") == "1", "墙分页入口没有自己的独立行");
        Require((string?)host.Attribute("Visibility") == "{x:Bind ViewModel.WallVisibility, Mode=OneWay}", "曲目模式可能残留墙分页按钮");
        Require(Definitions(host, "Row") == "*,Auto", "墙与分页入口未分别分配剩余高度和自身高度");
        Require(Definitions(Named(page, "TrackView"), "Row") == "Auto,*", "曲目表头应固定在可滚动的曲目列表上方");
        Require(ReferenceEquals(Named(page, "WallScroll").Parent, host), "墙滚动区没有被有限高度行承载");
        Require(Named(page, "WallScroll").Name.LocalName == "Grid"
            && Named(page, "MusicWall").Name.LocalName == "ItemsView"
            && !Named(page, "MusicWall").Ancestors().Any(element => element.Name.LocalName == "ScrollViewer"),
            "音乐墙仍由外层竖滚宿主无界量测");
        Require(!wall.Ancestors().Any(element => element.Name.LocalName is "ListView" or "ListView.Footer" or "ScrollViewer"),
            "墙分页按钮仍依赖曲目表或滚动页尾");
        Require(MusicLibraryPage.Show(true) == Visibility.Visible && MusicLibraryPage.Show(false) == Visibility.Collapsed,
            "正式页面显隐函数结果不正确");
        return Task.CompletedTask;
    }

    private static Task TrackEntryAsync()
    {
        var page = ReadPage();
        var button = Named(page, "MoreButton");
        Require(button.Name.LocalName == "Button" && (string?)button.Attribute("Click") == "OnMore", "曲目分页入口不再调用原处理器");
        Require((string?)button.Attribute("AutomationProperties.AutomationId") == "MusicTrackLoadMore"
            && !string.IsNullOrWhiteSpace((string?)button.Attribute("AutomationProperties.Name")), "曲目分页入口缺少定位或名称");
        Require(button.Parent?.Name.LocalName == "ListView.Footer"
            && ReferenceEquals(button.Parent.Parent, Named(page, "MusicRows")), "曲目分页入口移出了现有 Footer");
        Require((string?)button.Attribute("Visibility") == "{x:Bind local:MusicLibraryPage.Show(ViewModel.MoreAvailable), Mode=OneWay}",
            "曲目分页显隐绑定不正确");
        return Task.CompletedTask;
    }

    private static async Task ClearanceAsync()
    {
        await using var fixture = new Fixture();
        using var library = fixture.Library();
        var page = new MusicLibraryPage(library);
        page.SetPlayerClearance(88);
        Require(page.WallMoreButton.Margin.Bottom == 88 && page.MusicWall.Padding.Bottom == 120
            && page.MusicRows.Padding.Bottom == 88, "分页入口或原有滚动区未让开悬浮播放栏");
        page.SetPlayerClearance(0);
        Require(page.WallMoreButton.Margin.Bottom == 0 && page.WallMoreButton.Margin.Top == 16
            && page.MusicWall.Padding.Bottom == 32 && page.MusicRows.Padding.Bottom == 0,
            "播放栏退出后没有恢复原有页尾空隙");
    }

    private static async Task WallPagesAsync(MusicSection section, int total)
    {
        await using var fixture = new Fixture();
        fixture.Transport.Reply = (request, _) => Task.FromResult(Paged(fixture.Transport, request, total));
        using var library = fixture.Library();
        var rows = library.Rows;
        await library.SelectAsync(section);
        Require(rows.Count == 80 && library.MoreAvailable && library.WallVisibility == Visibility.Visible
            && library.TrackViewVisibility == Visibility.Collapsed, "墙首屏未保留正确分区和第二页入口");
        var original = rows[0];
        var notifications = new List<NotifyCollectionChangedAction>();
        rows.CollectionChanged += (_, args) => notifications.Add(args.Action);
        var availabilityChanges = new List<string?>();
        library.PropertyChanged += (_, args) => availabilityChanges.Add(args.PropertyName);
        var page = new MusicLibraryPage(library);
        page.InvokeMore();
        await UntilAsync(() => !library.Busy);
        Require(ReferenceEquals(rows, library.Rows) && ReferenceEquals(original, rows[0]), "分页重建了集合或首项");
        Require(rows.Count == total && rows[80].Item.Id == "t80" && rows[^1].Item.Id == "t" + (total - 1), "第 81 项或末项不可达/顺序错误");
        Require(notifications.Count == total - 80 && notifications.All(action => action == NotifyCollectionChangedAction.Add),
            "分页不是追加，选择和滚动锚点会失去稳定对象");
        Require(!library.MoreAvailable && availabilityChanges.Contains(nameof(library.MoreAvailable)), "末页没有实时收起分页入口");
        Require(library.CountLabel == MusicCatalog.CountLabel(section, total), "分页改变了总数或量词");
        Require(fixture.Transport.Requests.Count(request => request.Query.Contains("StartIndex=80", StringComparison.Ordinal)) == 1,
            "实际入口没有且仅有一条第二页请求");
        var before = fixture.Transport.Requests.Count;
        page.InvokeMore();
        Require(fixture.Transport.Requests.Count == before, "末页以后仍发请求");
    }

    private static async Task TrackPagesAsync()
    {
        await using var fixture = new Fixture();
        fixture.Transport.Reply = (request, _) => Task.FromResult(Paged(fixture.Transport, request, 100));
        using var library = fixture.Library();
        var page = new MusicLibraryPage(library);
        foreach (var section in new[] { MusicSection.Tracks, MusicSection.Favorites })
        {
            await library.SelectAsync(section);
            var first = library.Rows[0];
            Require(library.TrackViewVisibility == Visibility.Visible && library.WallVisibility == Visibility.Collapsed, "曲目/收藏不再走表格");
            page.InvokeMore();
            await UntilAsync(() => !library.Busy);
            Require(library.Rows.Count == 100 && ReferenceEquals(first, library.Rows[0]) && !library.MoreAvailable, "曲目第二页退化");
        }
    }

    private static async Task SmallLibrariesAsync()
    {
        await using var fixture = new Fixture();
        string? previous = null;
        foreach (var total in new[] { 0, 1, 2, 2, 2 })
        {
            fixture.Transport.Reply = (request, _) => Task.FromResult(Paged(fixture.Transport, request, total));
            using var library = fixture.Library();
            await library.ReloadAsync();
            Require(!library.MoreAvailable && !library.NoticeOpen && library.Rows.Count == total
                && library.Tracks.Select(item => item.Id).Order().SequenceEqual(TrackIds(total)), "小曲库数据错误");
            if (total == 2)
            {
                Require(library.Rows[0].Item.Id != previous, "重新进入两首歌的音乐库仍以同一首开头");
                previous = library.Rows[0].Item.Id;
            }
            library.Release();
        }
    }

    private static async Task TrackOrderScopeAsync()
    {
        await using var fixture = new Fixture();
        fixture.Transport.Reply = (request, _) => Task.FromResult(Paged(fixture.Transport, request, 160));
        using var library = fixture.Library();
        await library.ReloadAsync();
        var first = library.Tracks.Select(item => item.Id).ToArray();
        var original = TrackIds(MusicCatalog.PageSize);
        await library.ReloadAsync();
        Require(library.Tracks.Select(item => item.Id).SequenceEqual(first), "刷新重新打乱了本次列表");
        await library.SelectAsync(MusicSection.Favorites);
        await library.SetAutoShuffleAsync(false);
        Require(library.AutoShuffleVisibility == Visibility.Collapsed && library.AutoShuffle, "收藏页响应了隐藏的开关");
        Require(library.Tracks.Select(item => item.Id).SequenceEqual(original), "收藏顺序改变");
        await library.SelectAsync(MusicSection.Tracks);
        Require(library.Tracks.Select(item => item.Id).SequenceEqual(first), "切回歌曲后顺序改变");
        library.Search = "曲目";
        await library.ReloadAsync();
        await library.SetAutoShuffleAsync(false);
        Require(library.AutoShuffleVisibility == Visibility.Collapsed && library.AutoShuffle, "搜索结果响应了隐藏的开关");
        Require(library.Tracks.Select(item => item.Id).SequenceEqual(original), "搜索结果被打乱");
        library.Search = "";
        await library.ReloadAsync();
        Require(library.Tracks.Select(item => item.Id).SequenceEqual(first), "清空搜索后顺序改变");
        foreach (var type in new[] { EmbyItemType.MusicAlbum, EmbyItemType.MusicArtist, EmbyItemType.Playlist })
        {
            using var container = fixture.Library(type, "container");
            await container.ReloadAsync();
            Require(container.AutoShuffleVisibility == Visibility.Collapsed && !container.AutoShuffle, "容器里显示了乱序开关");
            await container.LoadMoreAsync();
            Require(container.Tracks.Select(item => item.Id).SequenceEqual(TrackIds(160)), $"{type} 的曲目顺序改变");
        }
    }

    private static async Task ShufflePreferenceAsync()
    {
        await using var fixture = new Fixture();
        fixture.Transport.Reply = (request, _) => Task.FromResult(Paged(fixture.Transport, request, 160));
        using var library = fixture.Library();
        await library.ReloadAsync();
        var visible = library.Tracks.Select(item => item.Id).ToArray();
        var queue = library.CaptureQueueLoader();
        Require(library.AutoShuffle && library.AutoShuffleVisibility == Visibility.Visible && fixture.Settings.Saves == 0,
            "默认开关未启用或进库时多余保存");
        library.Search = "草稿";
        await library.SetAutoShuffleAsync(false);
        Require(!library.AutoShuffle && !fixture.Settings.Settings.Ui.MusicLibraryAutoShuffle && fixture.Settings.Saves == 1
            && library.Search == "草稿" && !fixture.Transport.Requests.Last().Query.Contains("SearchTerm", StringComparison.Ordinal),
            "关闭乱序没有保存或提交了未完成的搜索");
        Require(library.Tracks.Select(item => item.Id).SequenceEqual(TrackIds(80)), "关闭后没有恢复原序");
        Require((await queue(default)).Take(80).Select(item => item.Id).SequenceEqual(visible), "关闭开关改写了已选队列");
        library.Release();
        await library.SetAutoShuffleAsync(true);
        var reads = fixture.Transport.Requests.Count;
        using var next = fixture.Library();
        await next.ReloadAsync();
        Require(!next.AutoShuffle && fixture.Transport.Requests.Count == reads + 1, "关闭后再进库未记住选择或仍预读");
        await next.LoadMoreAsync();
        Require(next.Tracks.Select(item => item.Id).SequenceEqual(TrackIds(160)), "关闭后分页顺序不对");
        var original = next.CaptureQueueLoader();
        await next.SetAutoShuffleAsync(true);
        Require(next.AutoShuffle && fixture.Settings.Settings.Ui.MusicLibraryAutoShuffle && fixture.Settings.Saves == 2
            && next.Tracks.Select(item => item.Id).Except(TrackIds(80)).Any(), "重新开启未立即跨页乱序或没有保存");
        Require((await original(default)).Select(item => item.Id).SequenceEqual(TrackIds(160)), "开启后原序队列改变");
    }

    private static async Task CancelShuffleAsync()
    {
        await using var fixture = new Fixture();
        var entered = Signal();
        var release = Signal();
        CancellationToken pending = default;
        fixture.Transport.Reply = async (request, token) =>
        {
            if (Offset(request.Query) == 80) { pending = token; entered.TrySetResult(); await release.Task; }
            return Paged(fixture.Transport, request, 160);
        };
        using var library = fixture.Library();
        var first = library.ReloadAsync();
        await entered.Task;
        await library.SetAutoShuffleAsync(false);
        release.TrySetResult();
        await first;
        Require(pending.IsCancellationRequested && library.IsReady && !library.NoticeOpen
            && library.Tracks.Select(item => item.Id).SequenceEqual(TrackIds(80)), "迟到预读覆盖了关闭后的歌曲");
    }

    private static async Task ShuffledPagesAsync(int total)
    {
        await using var fixture = new Fixture();
        fixture.Transport.Reply = (request, _) => Task.FromResult(Paged(fixture.Transport, request, total));
        using var library = fixture.Library();
        await library.ReloadAsync();
        var firstRequests = fixture.Transport.Requests.Count;
        var first = library.Rows.ToArray();
        var loadQueue = library.CaptureQueueLoader();
        var page = new MusicLibraryPage(library);
        var pages = (total + MusicCatalog.PageSize - 1) / MusicCatalog.PageSize;
        for (var i = 1; i < pages && library.MoreAvailable; i++)
        {
            page.InvokeMore();
            await UntilAsync(() => !library.Busy);
        }
        var requests = fixture.Transport.Requests.Count;
        Console.WriteLine($"歌曲 {total} 首，首屏请求 {firstRequests} 次，完整列表请求 {requests} 次");
        Require(firstRequests <= 2 && requests == pages, "首屏预读过多或未按原始页数取完曲库");
        Require(first.Length == MusicCatalog.PageSize && library.Rows.Take(first.Length).SequenceEqual(first), "分页改变了首屏行");
        if (total is 160 or 10_000)
            Require(first.Select(row => row.Item.Id).Except(TrackIds(MusicCatalog.PageSize)).Any(), "首屏没有混入后页歌曲");
        if (total == 10_000)
            Require(first.Select(row => row.Item.Id).Intersect(TrackIds(MusicCatalog.PageSize)).Count() <= 1, "大库首屏偏向原始第一页");
        var ids = library.Tracks.Select(item => item.Id).ToArray();
        Require(!library.MoreAvailable && ids.Length == total && TrackIds(total).ToHashSet().SetEquals(ids), "全部加载后重复或遗漏歌曲");
        library.Release();
        var queue = await loadQueue(default);
        Require(queue.Select(item => item.Id).SequenceEqual(ids), "首屏点歌后收齐的队列顺序与完整列表不一致");
        Require(fixture.Transport.Requests.Count == requests + pages - firstRequests, "队列重复请求了已读取的歌曲");
    }

    private static IEnumerable<string> TrackIds(int total) => Enumerable.Range(0, total).Select(index => "t" + index);

    private static async Task ChangedLibraryAsync()
    {
        await using var fixture = new Fixture();
        fixture.Transport.Reply = (request, _) => Task.FromResult(Paged(fixture.Transport, request, Offset(request.Query) == 0 ? 100 : 99));
        using var library = fixture.Library();
        await library.ReloadAsync();
        Require(library.NoticeOpen && library.NoticeMessage?.Contains("刷新音乐库", StringComparison.Ordinal) == true
            && library.Rows.Count == 0, "混用了变化前后的歌曲");
        fixture.Transport.Reply = (request, _) => Task.FromResult(Paged(fixture.Transport, request, 99));
        await library.ReloadAsync();
        await library.LoadMoreAsync();
        Require(!library.NoticeOpen && library.Rows.Count == 99 && !library.MoreAvailable, "刷新未能恢复");
    }

    private static async Task ShortTracksAsync()
    {
        await using var fixture = new Fixture();
        fixture.Transport.Reply = (request, _) => Task.FromResult(Paged(fixture.Transport, request, 215, 50));
        using var library = fixture.Library();
        await library.ReloadAsync();
        var queue = await library.CaptureQueueLoader()(default);
        await library.LoadMoreAsync();
        await library.LoadMoreAsync();
        Require(!library.MoreAvailable && library.Rows.Count == 215 && TrackIds(215).ToHashSet().SetEquals(library.Tracks.Select(item => item.Id))
            && queue.Select(item => item.Id).SequenceEqual(library.Tracks.Select(item => item.Id)), "服务端短页导致歌曲被跳过或重复");
    }

    private static async Task ShuffleRetryAsync()
    {
        await using var fixture = new Fixture();
        var fail = false;
        fixture.Transport.Reply = (request, _) => Task.FromResult(fail
            ? new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("anonymous page failure") }
            : Paged(fixture.Transport, request, 240));
        using var library = fixture.Library();
        await library.ReloadAsync();
        var first = library.Rows[0];
        var queue = await library.CaptureQueueLoader()(default);
        fail = true;
        await library.LoadMoreAsync();
        Require(library.NoticeOpen && library.MoreAvailable && library.Rows.Count == 80, "加载失败丢失首屏或重试入口");
        fail = false;
        await library.LoadMoreAsync();
        await library.LoadMoreAsync();
        Require(!library.NoticeOpen && !library.MoreAvailable && ReferenceEquals(first, library.Rows[0])
            && queue.Select(item => item.Id).SequenceEqual(library.Tracks.Select(item => item.Id)), "重试后列表与原队列不符");
    }

    private static async Task DuplicateMoreAsync()
    {
        await using var fixture = new Fixture();
        var entered = Signal();
        var release = Signal();
        fixture.Transport.Reply = async (request, _) =>
        {
            if (Offset(request.Query) == 80) { entered.TrySetResult(); await release.Task; }
            return Paged(fixture.Transport, request, 160);
        };
        using var library = fixture.Library();
        await library.SelectAsync(MusicSection.Albums);
        var page = new MusicLibraryPage(library);
        page.InvokeMore();
        await entered.Task;
        Require(library.Busy && library.MoreAvailable && library.Rows.Count == 80, "读取期间清空了旧列表或分页入口");
        page.InvokeMore();
        Require(fixture.Transport.Requests.Count(request => Offset(request.Query) == 80) == 1, "重复点击发出了并发余页请求");
        release.TrySetResult();
        await UntilAsync(() => !library.Busy);
        Require(library.Rows.Count == 160 && !library.MoreAvailable, "重复点击取消了当前页或重复追加");
    }

    private static async Task RetryMoreAsync()
    {
        await using var fixture = new Fixture();
        var attempts = 0;
        fixture.Transport.Reply = (request, _) => Task.FromResult(Offset(request.Query) == 80 && ++attempts == 1
            ? new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("anonymous page failure") }
            : Paged(fixture.Transport, request, 100));
        using var library = fixture.Library();
        await library.SelectAsync(MusicSection.Playlists);
        var original = library.Rows[0];
        var page = new MusicLibraryPage(library);
        page.InvokeMore();
        await UntilAsync(() => !library.Busy);
        Require(library.Rows.Count == 80 && ReferenceEquals(original, library.Rows[0]) && library.MoreAvailable
            && library.NoticeOpen && library.NoticeTitle == "读取音乐失败", "失败没有保留旧数据、错误原因和恢复入口");
        page.InvokeMore();
        await UntilAsync(() => !library.Busy);
        Require(library.Rows.Count == 100 && !library.MoreAvailable && !library.NoticeOpen && attempts == 2,
            "失败重试没有复用偏移或没有恢复");
    }

    private static async Task SectionEntranceAsync()
    {
        await using var fixture = new Fixture();
        var entered = Signal();
        var release = Signal();
        fixture.Transport.Reply = async (request, _) =>
        {
            if (entered.TrySetResult())
            {
                await release.Task;
            }
            return Paged(fixture.Transport, request, 100);
        };
        using var library = fixture.Library();
        var page = new MusicLibraryPage(library);
        var first = page.ClickSectionAsync(MusicSection.Albums);
        await entered.Task;
        await page.ClickSectionAsync(MusicSection.Artists);
        await page.ClickSectionAsync(MusicSection.Albums);
        page.MusicWall.ScrollView.Offset = 420;
        release.TrySetResult();
        await first;
        Require(library.Section == MusicSection.Albums && page.WallHost.Entrances == 2
            && page.MusicWall.ScrollView.Offset == 420, "第一个专辑回包又播入场，或重置了当前滚位");
        var requests = fixture.Transport.Requests.Count;
        await page.ClickSectionAsync(MusicSection.Albums);
        Require(fixture.Transport.Requests.Count == requests && page.WallHost.Entrances == 2 && page.WallHost.Running
            && page.MusicWall.ScrollView.Offset == 420
            && page.SectionTabs.Children.OfType<ToggleButton>().Single(tab => tab.IsChecked == true).Tag is "1",
            "重复点击当前分区重载、重播、取消选中或重置了滚位");
        await page.ClickSectionAsync(MusicSection.Tracks);
        Require(!page.WallHost.Running && page.TrackView.Entrances == 1, "分区隐藏后仍在播放入场");
        Require(page.WallHost.SectionMotion is ( > 0 and <= 150, >= 0 and <= 6)
            && page.TrackView.SectionMotion == page.WallHost.SectionMotion, "曲目和封面墙应使用相同的短入场，首帧保留内容");
    }

    private static async Task SectionRetryAsync()
    {
        await using var fixture = new Fixture();
        var attempts = 0;
        fixture.Transport.Reply = (request, _) => Task.FromResult(++attempts == 2
            ? new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("anonymous failure") }
            : Paged(fixture.Transport, request, 8));
        using var library = fixture.Library();
        var page = new MusicLibraryPage(library);
        await page.ClickSectionAsync(MusicSection.Albums);
        page.MusicWall.ScrollView.Offset = 71;
        await page.ClickSectionAsync(MusicSection.Artists);
        Require(library.NoticeOpen && library.Rows.Count == 0 && !library.MoreAvailable && library.CountLabel.Length == 0
            && page.WallHost.Entrances == 1 && !page.WallHost.Running && page.MusicWall.ScrollView.Offset == 71,
            "失败后残留上个分区的计数、入场或错误滚动");
        page.InvokeRefresh();
        await UntilAsync(() => !library.Busy);
        Require(library.Rows.Count == 8 && !library.NoticeOpen && library.CountLabel == "8 位"
            && page.WallHost.Entrances == 1 && !page.WallHost.Running, "重试没有恢复列表，或重播了分区入场");
    }

    private static async Task EmptySectionAsync()
    {
        await using var fixture = new Fixture();
        fixture.Transport.Reply = (request, _) => Task.FromResult(Paged(fixture.Transport, request, 0));
        using var library = fixture.Library();
        var page = new MusicLibraryPage(library);
        page.MusicWall.ScrollView.Offset = 103;
        foreach (var section in new[] { MusicSection.Playlists, MusicSection.Favorites })
        {
            await page.ClickSectionAsync(section);
            Require(library.EmptyVisibility == Visibility.Visible && library.CountLabel == MusicCatalog.CountLabel(section, 0)
                && page.WallHost.Entrances == 0 && page.TrackView.Entrances == 0 && page.MusicWall.ScrollView.Offset == 103,
                "空分区还在给没有条目的列表入场或滚动");
        }
    }

    private static async Task SectionRefreshAsync()
    {
        await using var fixture = new Fixture();
        var attempts = 0;
        fixture.Transport.Reply = (request, _) => Task.FromResult(++attempts == 2
            ? new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("anonymous failure") }
            : Paged(fixture.Transport, request, 4));
        using var library = fixture.Library();
        var page = new MusicLibraryPage(library);
        await page.ClickSectionAsync(MusicSection.Favorites);
        Require(page.TrackView.Running, "收藏没有入场");
        page.InvokeRefresh();
        await UntilAsync(() => !library.Busy);
        Require(library.NoticeOpen && !page.TrackView.Running, "刷新失败后曲目表仍在入场");
        page.InvokeRefresh();
        await UntilAsync(() => !library.Busy);
        Require(!library.NoticeOpen && library.Rows.Count == 4 && page.TrackView.Entrances == 1,
            "刷新重试没有恢复曲目表，或又播了一次入场");
    }

    private static async Task SectionSearchAsync(bool native)
    {
        await using var fixture = new Fixture();
        fixture.Transport.Reply = (request, _) => Task.FromResult(Paged(fixture.Transport, request, 4));
        using var library = fixture.Library();
        var page = new MusicLibraryPage(library);
        await page.ClickSectionAsync(MusicSection.Artists);
        var field = new TextBox { Text = "test" };
        library.Search = field.Text;
        page.FocusSearch(field);
        field.BeginComposition();
        page.SubmitSearch();
        field.EndComposition();
        Require(page.WallHost.Running && fixture.Transport.Requests.Count == 1, "组字确认打断入场或重新请求");
        if (native)
        {
            InputKeyboardSource.KeysDown.Add(VirtualKey.Enter);
            try { field.Press(VirtualKey.Enter); page.SubmitSearch(); }
            finally { InputKeyboardSource.KeysDown.Remove(VirtualKey.Enter); }
        }
        Require(field.Release(VirtualKey.Enter) == !native, "回车被重复消费或没有补送");
        await UntilAsync(() => !library.Busy);
        Require(!page.WallHost.Running && page.WallHost.Entrances == 1 && fixture.Transport.Requests.Count == 2
            && fixture.Transport.Requests.Last().Query.Contains("SearchTerm=test", StringComparison.Ordinal),
            "搜索未停止墙入场、重复请求或丢失关键词");
    }

    private static async Task SectionReleasedInputAsync()
    {
        await using var fixture = new Fixture();
        fixture.Transport.Reply = (request, _) => Task.FromResult(Paged(fixture.Transport, request, 4));
        using var library = fixture.Library();
        var page = new MusicLibraryPage(library);
        await page.ClickSectionAsync(MusicSection.Albums);
        var field = new TextBox { Text = "test" };
        page.FocusSearch(field);
        page.ReleaseSearch();
        page.ReleaseSearchInput();
        page.SubmitSearch();
        page.InvokeRefresh();
        await page.ClickSectionAsync(MusicSection.Playlists);
        Require(!field.Release(VirtualKey.Enter) && fixture.Transport.Requests.Count == 1
            && library.Section == MusicSection.Albums, "已离页的控件仍拦截回车、刷新或切换分区");
    }

    private static async Task SectionCancelledAsync(bool leave)
    {
        await using var fixture = new Fixture();
        var entered = Signal();
        var release = Signal();
        CancellationToken old = default;
        fixture.Transport.Reply = async (request, token) =>
        {
            if (!request.Query.Contains("SearchTerm=test", StringComparison.Ordinal))
            {
                old = token;
                entered.TrySetResult();
                await release.Task;
                return Paged(fixture.Transport, request, 10);
            }
            return Paged(fixture.Transport, request, 3);
        };
        using var library = fixture.Library();
        var page = new MusicLibraryPage(library);
        var first = page.ClickSectionAsync(MusicSection.Albums);
        await entered.Task;
        if (leave)
        {
            page.ReleaseSearch();
            library.Release();
        }
        else
        {
            library.Search = "test";
            page.SubmitSearch();
            await UntilAsync(() => !library.Busy);
        }
        page.MusicWall.ScrollView.Offset = 157;
        release.TrySetResult();
        await first;
        Require(old.IsCancellationRequested && page.WallHost.Entrances == 0 && page.MusicWall.ScrollView.Offset == 157
            && library.Rows.Count == (leave ? 0 : 3), "旧回包覆盖新列表，或在离开后重播和滚动");
    }

    private static async Task SectionSwitchAsync()
    {
        await using var fixture = new Fixture();
        var entered = Signal();
        var release = Signal();
        CancellationToken received = default;
        fixture.Transport.Reply = async (request, token) =>
        {
            if (request.Query.Contains("IncludeItemTypes=MusicAlbum", StringComparison.Ordinal) && Offset(request.Query) == 80)
            { received = token; entered.TrySetResult(); await release.Task; }
            return Paged(fixture.Transport, request, 100);
        };
        using var library = fixture.Library();
        await library.SelectAsync(MusicSection.Albums);
        var oldMore = library.LoadMoreAsync();
        await entered.Task;
        await library.SelectAsync(MusicSection.Artists);
        Require(received.IsCancellationRequested && library.Rows.Count == 80 && library.Section == MusicSection.Artists, "分区切换没有取消旧余页");
        release.TrySetResult();
        await oldMore;
        Require(library.Rows.Count == 80 && library.Rows.All(row => row.Item.Type == EmbyItemType.MusicArtist)
            && library.CountLabel == "100 位" && library.MoreAvailable, "专辑迟到响应污染艺术家分区");
        var page = new MusicLibraryPage(library);
        page.InvokeMore();
        await UntilAsync(() => !library.Busy);
        Require(library.Rows.Count == 100 && library.Rows.All(row => row.Item.Type == EmbyItemType.MusicArtist), "切换后新余页不能正常读取");
    }

    private static async Task IdentitySwitchAsync()
    {
        await using var oldFixture = new Fixture();
        await using var nextFixture = new Fixture();
        var entered = Signal();
        var release = Signal();
        CancellationToken received = default;
        oldFixture.Transport.Reply = async (request, token) =>
        {
            if (Offset(request.Query) == 80) { received = token; entered.TrySetResult(); await release.Task; }
            return Paged(oldFixture.Transport, request, 160);
        };
        nextFixture.Transport.Reply = (request, _) => Task.FromResult(Paged(nextFixture.Transport, request, 81));
        using var library = oldFixture.Library();
        await library.SelectAsync(MusicSection.Albums);
        var oldMore = library.LoadMoreAsync();
        await entered.Task;
        library.Release();
        Require(received.IsCancellationRequested, "页面释放没有取消实际第二页 HTTP");
        library.Attach(new LibraryRequest
        { Services = NullServices.Instance, Title = "new identity", Source = nextFixture.Scope, ParentId = "music", MusicRootId = "music" },
            nextFixture.Session, nextFixture.Images, nextFixture.Settings);
        await library.SelectAsync(MusicSection.Playlists);
        release.TrySetResult();
        await oldMore;
        Require(library.Rows.Count == 80 && library.Rows.All(row => ReferenceEquals(row.Item.Source, nextFixture.Scope))
            && library.Title == "new identity" && library.Section == MusicSection.Playlists,
            "释放/换身份后旧第二页写回新列表");
        new MusicLibraryPage(library).InvokeMore();
        await UntilAsync(() => !library.Busy);
        Require(library.Rows.Count == 81 && !library.MoreAvailable && library.Rows.All(row => ReferenceEquals(row.Item.Source, nextFixture.Scope)),
            "新身份第81项不能正常读回");
    }

    private static async Task EmptyMoreAsync()
    {
        await using var fixture = new Fixture();
        fixture.Transport.Reply = (request, _) => Task.FromResult(Offset(request.Query) == 80
            ? Transport.Json(new ItemsResult { Items = [], TotalRecordCount = 160 })
            : Paged(fixture.Transport, request, 160));
        using var library = fixture.Library();
        await library.SelectAsync(MusicSection.Artists);
        var first = library.Rows[0];
        new MusicLibraryPage(library).InvokeMore();
        await UntilAsync(() => !library.Busy);
        Require(library.Rows.Count == 80 && ReferenceEquals(first, library.Rows[0]) && !library.MoreAvailable
            && library.EmptyVisibility == Visibility.Collapsed, "空余页清掉已有数据或保留无限分页入口");
    }

    internal static HttpResponseMessage Paged(Transport transport, Sent request, int total, int limit = MusicCatalog.PageSize)
    {
        var query = request.Query;
        var offset = Offset(query);
        var type = query.Contains("IncludeItemTypes=MusicAlbum", StringComparison.Ordinal) ? EmbyItemType.MusicAlbum
            : request.Path.EndsWith("/Artists", StringComparison.Ordinal) ? EmbyItemType.MusicArtist
            : query.Contains("IncludeItemTypes=Playlist", StringComparison.Ordinal) ? EmbyItemType.Playlist : EmbyItemType.Audio;
        var items = Enumerable.Range(offset, Math.Clamp(total - offset, 0, limit)).Select(index =>
        {
            var item = transport.Track("t" + index);
            item.Type = type;
            return item;
        }).ToList();
        return Transport.Json(new ItemsResult { Items = items, TotalRecordCount = total });
    }

    private static int Offset(string query)
    {
        var value = query.TrimStart('?').Split('&').FirstOrDefault(part => part.StartsWith("StartIndex=", StringComparison.Ordinal));
        return value is null ? 0 : int.Parse(value["StartIndex=".Length..], CultureInfo.InvariantCulture);
    }

    private static string Definitions(XElement grid, string axis) => grid.Attribute(axis + "Definitions")?.Value
        ?? string.Join(",", grid.Element(Presentation + $"Grid.{axis}Definitions")!.Elements()
            .Select(element => element.Attribute(axis == "Row" ? "Height" : "Width")!.Value));

    private static XDocument ReadPage() => XDocument.Load(Path.Combine(FindRoot(), "src", "Momoka.Shell", "Views", "MusicLibraryPage.xaml"));
    private static XElement Named(XDocument page, string name) => page.Descendants().Single(element => (string?)element.Attribute(Xaml + "Name") == name);
    private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) return directory.FullName;
        throw new InvalidOperationException("当前测试不在 Momoka 工作树内");
    }
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static async Task UntilAsync(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 500; attempt++)
        { if (condition()) return; await Task.Delay(5); }
        throw new TimeoutException("未收到预期的实际分页事件");
    }
    private sealed class NullServices : IServiceProvider
    {
        internal static NullServices Instance { get; } = new();
        public object? GetService(Type serviceType) => throw new InvalidOperationException("分页夹具不允许解析外部服务");
    }
}
