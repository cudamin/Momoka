#if EMBY_CARD_MENU_FIXTURE
using System.Net;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Momoka.Emby;
using Momoka.Playback;
using Momoka.Shell.Views;
using static Momoka.Tests.EmbyCardMenuFixture;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>
/// Emby 封面菜单专项：当前入口从 PosterCard / EpisodeRow 的右键、悬停更多与键盘菜单键驱动真实菜单。
/// 从这里播放与所属季直接点击菜单行；隐藏的媒体信息走生产 Run 保留协议、来源与迟到响应回归。
/// 只替代框架值、点击事件与无关对话框；网络全在内存 handler 里。
/// </summary>
internal static class EmbyCardMenuTests
{
    private const string FullMovieJson = """
        {"Id":"movie-1","Name":"离线电影","Type":"Movie","MediaType":"Video","Path":"/media/movies/offline.mkv","Tags":["科幻","测试"],
         "MediaSources":[{"Id":"src-1","Name":"1080p","Path":"/media/movies/offline.mkv","Container":"mkv","Size":123456789,
           "RunTimeTicks":72000000000,"Bitrate":8000000,
           "MediaStreams":[
             {"Type":"Video","Codec":"h264","Width":1920,"Height":1080,"BitRate":7500000,"AverageFrameRate":23.976,"BitDepth":8,"Index":0},
             {"Type":"Audio","Codec":"aac","Language":"chi","Channels":2,"Index":1}]}]}
        """;

    public static int Main()
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        Console.WriteLine("Emby 封面更多菜单：真实 ItemCommands/Emby/MediaInfo + Core；内存 HTTP，无登录/配置/原生播放。");
        Register();
        return TestHarness.Run();
    }

    private sealed class ObservedCards(CardItem[] rows, Action observeTail) : IReadOnlyList<CardItem>
    {
        public int Count => rows.Length;
        public CardItem this[int index]
        {
            get
            {
                if (index > 0) observeTail();
                return rows[index];
            }
        }
        public void Swap() => (rows[1], rows[2]) = (rows[2], rows[1]);
        public IEnumerator<CardItem> GetEnumerator()
        {
            for (var i = 0; i < Count; i++) yield return this[i];
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static void Case(string name, Action run) =>
        Test(name, () => EmbyCardMenuContext.Run(() => { run(); return Task.CompletedTask; }));

    private static void Case(string name, Func<Task> run) => Test(name, () => EmbyCardMenuContext.Run(run));

    private static List<string> Labels(MenuFlyout menu) =>
        menu.Items.Select(row => row switch
        {
            MenuFlyoutSeparator => "──",
            MenuFlyoutItem entry => entry.Text,
            MenuFlyoutSubItem submenu => submenu.Text,
            _ => "？"
        }).ToList();

    private static string Signature(MenuFlyout menu) => string.Join("|", Labels(menu));

    private static EmbyCardMenuContext Context => (EmbyCardMenuContext)SynchronizationContext.Current!;

    public static void Register()
    {
        Case("Emby 封面：右键电影卡片弹出精简菜单，行与显示计划逐行一致", () =>
        {
            using var scope = new EmbyCardMenuFixture();
            var item = scope.Item("movie-1", configure: i => i.UserData = new EmbyUserData { PlaybackPositionTicks = 40_000, PlayedPercentage = 40 });
            var card = scope.Card(item);
            var poster = scope.Poster(card);
            var menu = scope.RightClick(poster);

            Assert.True(menu.OpenForFixture, "右键之后菜单真的弹出");
            Assert.True(ReferenceEquals(menu.ShownOwner, poster), "右键菜单挂在卡片上");
            var labels = Labels(menu);
            Assert.False(labels.Contains("继续播放"), "有续播位也仅显示从头开始");
            Assert.False(labels.Contains("详细信息"));
            Assert.True(labels.Contains("从头开始"));
            Assert.False(labels.Contains("媒体信息"));
            Assert.Equal("刷新元数据", labels.Last());
            Assert.False(labels.Contains("从这里播放"), "没有列表上下文时不摆从这里播放");
            Assert.DoesNotContain("重新扫描媒体库", string.Join("|", labels), "Emby 菜单不再出现整机扫描");

            var expected = ItemMenu.For(item, scope.Scope.Connection.Capabilities,
                moviePilotEnabled: false, aniBtScrapeAvailable: true, permissions: scope.Shell.Permissions,
                allowResumeRemoval: card.AllowResumeRemoval, collectionMembership: card.CollectionMembership,
                self: false, listContext: false, canQueue: card.IsCurrent && scope.Shell.CanQueueVideo(item),
                serverVersion: scope.Scope.Connection.ServerVersion);
            Assert.Equal(string.Join("|", ItemMenu.ForDisplay(expected, item).Select(row => row.IsRule ? "──" : row.Label)), Signature(menu));
            Assert.Contains("从头开始|──|添加到合集…|加入播放列表…|添加到收藏|标记为已观看|──|下载到设备|──|", Signature(menu));
            Assert.Contains("搜索字幕…|删除|识别", Signature(menu));
            Assert.DoesNotContain("标记为未观看", Signature(menu));
            Assert.DoesNotContain("从继续观看移除", Signature(menu));
            menu.Hide();
            var resume = scope.Poster(scope.Card(item, resume: true));
            var fromButton = scope.HoverMore(resume);
            var expectedResume = Signature(fromButton);
            Assert.Contains("刷新元数据|──|从继续观看移除", expectedResume);
            fromButton.Hide();
            var context = scope.RightClick(resume);
            Assert.Equal(expectedResume, Signature(context));
            context.Hide();
            item.UserData!.Played = true;
            var watched = scope.HoverMore(resume);
            Assert.Contains("标记为未观看", Signature(watched));
            Assert.DoesNotContain("标记为已观看", Signature(watched));
        });

        Case("更多菜单：单集和影视库初开、权限更新及重开都没有连播或多余分隔线", () =>
        {
            using var scope = new EmbyCardMenuFixture();
            var item = scope.Item("episode", EmbyItemType.Episode, configure: i => i.SeasonId = "season");
            var episode = scope.Poster(scope.Card(item));
            var menu = scope.RightClick(episode, playFromHere: _ => [item]);
            Check(menu);
            Assert.Contains("从头开始|从这里播放|──|", Signature(menu));
            Assert.Contains("|──|打开所属季|下载到设备|──|", Signature(menu));
            scope.Shell.Permissions = new(IsAdministrator: false, CanConvertMedia: true);
            scope.NotifyPermissionsChanged(scope.Scope);
            Check(menu);
            Assert.Contains("|──|打开所属季|下载到设备|转换…", Signature(menu));
            menu.Hide();
            Check(scope.RightClick(episode));
            foreach (var kind in new[] { "movies", "tvshows", "mixed", "homevideos" })
            {
                var library = scope.Item(kind, EmbyItemType.CollectionFolder, configure: i => i.CollectionType = kind);
                var current = scope.RightClick(scope.Poster(scope.Card(library)));
                Check(current);
                current.Hide();
            }

            static void Check(MenuFlyout flyout)
            {
                Assert.False(Labels(flyout).Contains("连播"));
                Assert.False(flyout.Items[0] is MenuFlyoutSeparator || flyout.Items[^1] is MenuFlyoutSeparator);
                Assert.DoesNotContain("──|──", Signature(flyout));
            }
        });

        Case("网页菜单：播放列表成员保留详情，详情自身不重复跳转或从这里播放", () =>
        {
            using var scope = new EmbyCardMenuFixture();
            var item = scope.Item("member", configure: i => i.PlaylistItemId = "entry");
            var card = scope.Card(item);
            var menu = scope.RightClick(scope.Poster(card), playFromHere: _ => [item]);
            Assert.True(menu.Items.Any(row => row.Tag is ItemCommand.Details));
            Assert.True(menu.Items.Any(row => row.Tag is ItemCommand.PlayAllFromHere));
            var detail = ItemMenu.ForDisplay(ItemMenu.For(item, listContext: true), item, detail: true);
            Assert.False(detail.Any(row => row.Command is ItemCommand.Details or ItemCommand.PlayAllFromHere));
        });

        Case("Emby 封面：多选排在收藏和观看标记之后、下载与元数据之前，自成一段", () =>
        {
            using var scope = new EmbyCardMenuFixture();
            var item = scope.Item("movie-select", configure: i => i.UserData = new EmbyUserData { PlaybackPositionTicks = 40_000, PlayedPercentage = 40 });
            var card = scope.Card(item);
            var poster = scope.Poster(card);
            var picked = 0;
            var menu = scope.RightClick(poster, select: _ => () => picked++);
            var labels = Labels(menu);
            var select = labels.IndexOf("多选");

            Assert.True(select > 0, "多选不再插在菜单最顶：" + string.Join("|", labels));
            Assert.Equal("──", labels[select - 1], "多选前有分隔线");
            Assert.Equal("标记为已观看", labels[select - 2], "多选紧跟在观看标记之后");
            Assert.Equal("──", labels[select + 1], "多选后有分隔线，自成一段");
            Assert.Equal("下载到设备", labels[select + 2], "多选排在下载段之前");
            Assert.True(labels.IndexOf("下载到设备") > select && labels.IndexOf("编辑元数据…") > select && labels.IndexOf("删除") > select,
                "多选排在下载、编辑与删除之前");

            var row = menu.Items.OfType<MenuFlyoutItem>().Single(entry => entry.Text == "多选");
            Assert.Equal("LibrarySelectItem", AutomationProperties.GetAutomationId(row));
            Assert.Equal("\uE762", row.Icon!.Glyph);
            Assert.Null(row.Tag);
            Assert.True(ReferenceEquals(row.Style, Application.Current.Resources["EgPanelMenuItemStyle"]));
            row.ClickForFixture();
            Assert.Equal(1, picked);
        });

        Case("Emby 封面：多选在末段，重排与点击都复核当前卡片能否入选", () =>
        {
            using var scope = new EmbyCardMenuFixture();
            scope.Shell.Permissions = new(IsAdministrator: false);
            var card = scope.Card(scope.Item("live", EmbyItemType.CollectionFolder, configure: i => i.CollectionType = "livetv"));
            var available = true;
            var picked = new List<CardItem>();
            var menu = scope.RightClick(scope.Poster(card), select: current => available ? () => picked.Add(current) : null);
            Assert.Equal("打开|──|多选", Signature(menu));
            var initial = (MenuFlyoutItem)menu.Items[^1];
            Assert.True(initial.Tag is null);

            available = false;
            initial.ClickForFixture();
            Assert.Equal(0, picked.Count, "点击时不能沿用打开菜单时的回调");
            scope.NotifyPermissionsChanged(scope.Scope);
            Assert.Equal("打开", Signature(menu));

            available = true;
            scope.NotifyPermissionsChanged(scope.Scope);
            Assert.Equal("打开|──|多选", Signature(menu));
            var restored = (MenuFlyoutItem)menu.Items[^1];
            restored.ClickForFixture();
            menu.Hide();
            restored.ClickForFixture();
            Assert.True(ReferenceEquals(card, picked.Single()), "仅在菜单打开时选中原卡片一次");
            Assert.Equal(0, scope.Handler.Count);
        });

        Case("Emby 封面：键盘菜单键与悬停更多打开同一张菜单，悬停锚在按钮上", () =>
        {
            using var scope = new EmbyCardMenuFixture();
            var item = scope.Item("movie-2");
            var card = scope.Card(item);
            var poster = scope.Poster(card);
            var right = scope.RightClick(poster);
            var expected = Signature(right);
            Assert.True(!right.UsedMenuAnchor && right.ShownPosition is { X: 12, Y: 18 }, "右键保留实际指针坐标");
            right.Hide();

            var keyboard = scope.KeyboardMenu(poster);
            Assert.Equal(expected, Signature(keyboard), "键盘菜单键与右键同一份行");
            Assert.True(ReferenceEquals(keyboard.ShownOwner, poster));
            Assert.True(!keyboard.UsedMenuAnchor && keyboard.ShownPosition is null, "整卡菜单键不冒充按钮或指针");
            keyboard.Hide();

            var anchor = new Button();
            var hover = scope.HoverMore(poster, anchor: anchor);
            Assert.True(hover.UsedMenuAnchor && hover.ShownPosition is null, "更多按钮应按可用空间展开");
            Assert.Equal(expected, Signature(hover), "悬停更多与右键同一份行");
            Assert.True(ReferenceEquals(hover.ShownOwner, anchor), "悬停更多锚在按钮而不是卡片上");
        });

        Case("详情更多：无坐标时由按钮定位，显式指针坐标优先", () =>
        {
            using var scope = new EmbyCardMenuFixture();
            var card = scope.Card(scope.Item("details"));
            var calls = 0;
            void ShowAtAnchor(MenuFlyout menu, FrameworkElement anchor)
            {
                calls++;
                menu.ShowAt(anchor);
            }

            var button = ItemCommands.Show(scope.Session, scope.Shell, scope.Owner, card, position: null, showAtAnchor: ShowAtAnchor);
            Assert.Equal(1, calls);
            Assert.True(ReferenceEquals(button.ShownOwner, scope.Owner));
            Assert.Null(button.ShownPosition);
            button.Hide();

            var point = new Windows.Foundation.Point(12, 18);
            var pointer = ItemCommands.Show(scope.Session, scope.Shell, scope.Owner, card, point, showAtAnchor: ShowAtAnchor);
            Assert.Equal(1, calls, "指定坐标时不应再用按钮定位");
            Assert.True(ReferenceEquals(pointer.ShownOwner, scope.Owner));
            Assert.True(pointer.ShownPosition == point, "应保留指针位置");
            pointer.Hide();
        });

        Case("Emby 封面：非文件夹卡片在真实列表中才显示从这里播放", () =>
        {
            using var scope = new EmbyCardMenuFixture();
            var items = new[] { scope.Item("m1"), scope.Item("m2") };
            var cards = items.Select(scope.Card).ToList();
            var posters = cards.Select(card => scope.Poster(card)).ToList();

            var withList = scope.RightClick(posters[0], playFromHere: c => ItemCommands.PlayFromHere(cards, c));
            Assert.Equal("从这里播放", RowFor(withList, ItemCommand.PlayAllFromHere).Text);
            withList.Hide();

            var withoutList = scope.RightClick(posters[0]);
            Assert.False(withoutList.Items.OfType<MenuFlyoutItem>().Any(row => row.Tag is ItemCommand.PlayAllFromHere),
                "没有列表上下文时不显示从这里播放");
            withoutList.Hide();

            var outside = scope.RightClick(scope.Poster(scope.Card(scope.Item("m-outside"))),
                playFromHere: c => ItemCommands.PlayFromHere(cards, c));
            Assert.False(outside.Items.OfType<MenuFlyoutItem>().Any(row => row.Tag is ItemCommand.PlayAllFromHere),
                "不在列表里的卡片没有从这里播放");
            outside.Hide();

            var series = scope.Card(scope.Item("series-folder", EmbyItemType.Series, configure: i => i.IsFolder = true));
            var folderMenu = scope.RightClick(scope.Poster(series),
                playFromHere: c => ItemCommands.PlayFromHere(new[] { series }, c));
            Assert.False(folderMenu.Items.OfType<MenuFlyoutItem>().Any(row => row.Tag is ItemCommand.PlayAllFromHere),
                "文件夹即使位于列表也不显示从这里播放");
        });

        Case("Emby 列表上下文：PlayFromHere 按引用或身份定位，不在列表返回 null", () =>
        {
            using var scope = new EmbyCardMenuFixture();
            var items = new[] { scope.Item("m1"), scope.Item("m2"), scope.Item("m3") };
            var cards = items.Select(scope.Card).ToList();
            var tail = ItemCommands.PlayFromHere(cards, cards[1]);
            Assert.NotNull(tail);
            Assert.Equal("m2,m3", string.Join(",", tail!.Select(item => item.Id)));
            Assert.Null(ItemCommands.PlayFromHere(cards, scope.Card(scope.Item("m-outside"))));
            Assert.Null(ItemCommands.PlayFromHere(Array.Empty<CardItem>(), cards[0]));
        });

        Case("Emby 列表上下文：重复身份优先点击的卡片，旧卡回退首个同身份并按账号过滤", () =>
        {
            using var f = new EmbyCardMenuFixture();
            var first = f.Card(f.Item("same"));
            var clicked = f.Card(f.Item("same"));
            var between = f.Card(f.Item("between"));
            var end = f.Card(f.Session.Capture().Bind(new EmbyItem { Id = "end", Type = EmbyItemType.Movie }));
            Assert.False(ReferenceEquals(clicked.Scope, end.Scope));
            Assert.Equal(clicked.Scope!.Key, end.Scope!.Key);
            f.SwitchDefault();
            var other = f.Card(f.Session.Capture().Bind(new EmbyItem { Id = "other", Type = EmbyItemType.Movie }));
            Assert.False(other.Scope?.Key == clicked.Scope?.Key);
            CardItem[] cards = [first, between, clicked, other, end];
            Assert.True(ItemCommands.PlayFromHere(cards, clicked)!.SequenceEqual([clicked.Item, end.Item]));
            Assert.True(ItemCommands.PlayFromHere(cards, f.Card(f.Item("same")))!
                .SequenceEqual([first.Item, between.Item, clicked.Item, end.Item]));
            Assert.True(ItemCommands.PlayFromHere(cards, other)!.SequenceEqual([other.Item]));
            Assert.Equal(0, f.Handler.Count);
        });

        Case("Emby 列表上下文：打开菜单不读点击卡之后的条目，点击才读取当前顺序", () =>
        {
            using var f = new EmbyCardMenuFixture();
            var first = f.Card(f.Item("first"));
            var second = f.Card(f.Item("second"));
            var third = f.Card(f.Item("third"));
            var reads = 0;
            var cards = new ObservedCards([first, second, third], () => reads++);
            var menu = f.RightClick(f.Poster(first), playFromHere: c => ItemCommands.PlayFromHere(cards, c));
            Assert.Equal(0, reads);
            cards.Swap();
            Click(menu, ItemCommand.PlayAllFromHere);
            Assert.Equal("first,third,second", string.Join(",", f.Shell.Played.Single().Episodes!.Select(item => item.Id)));
            Assert.True(reads > 0);
            Assert.Equal(0, f.Handler.Count);
        });

        Case("Emby 列表上下文：等候剧集时换序仍交接点击时的清单", async () =>
        {
            await using var f = new EmbyCardMenuFixture();
            var first = f.Card(f.Item("first"));
            var series = f.Card(f.Item("series", EmbyItemType.Series, configure: item => item.IsFolder = true));
            var last = f.Card(f.Item("last"));
            var cards = new List<CardItem> { first, series, last };
            var menu = f.RightClick(f.Poster(first), playFromHere: c => ItemCommands.PlayFromHere(cards, c));
            Click(menu, ItemCommand.PlayAllFromHere);
            Assert.Equal(1, f.Handler.Count);
            cards.Clear();
            f.Handler.At(0).Json("""{"Items":[{"Id":"ep","Type":"Episode","MediaType":"Video"}],"TotalRecordCount":1}""");
            await EmbyCardMenuContext.UntilAsync(() => f.Shell.Played.Count == 1, "展开后未交接点击时的队列");
            Assert.Equal("first,ep,last", string.Join(",", f.Shell.Played.Single().Episodes!.Select(item => item.Id)));
            Assert.Equal(1, f.Handler.Count);
        });

        Case("Emby 封面：菜单关闭后旧行点击不再执行", () =>
        {
            using var scope = new EmbyCardMenuFixture();
            var card = scope.Card(scope.Item("movie-closed"));
            var menu = scope.RightClick(scope.Poster(card));
            var play = RowFor(menu, ItemCommand.PlayFromBeginning);
            menu.Hide();
            play.ClickForFixture();
            Assert.Equal(0, scope.Shell.Played.Count, "关掉的菜单不能起播");
            Assert.Equal(0, scope.Shell.Notices.Count);
        });

        Case("Emby 封面：菜单打开后权限快照收紧，旧行点击被拒绝且菜单重排", () =>
        {
            using var scope = new EmbyCardMenuFixture();
            var card = scope.Card(scope.Item("movie-perm"));
            scope.Shell.Permissions = new ItemMenuPermissions(IsAdministrator: true, CanDeleteContent: true, CanDownload: true,
                CanManageSubtitles: true, CanManageCollections: true);
            var menu = scope.RightClick(scope.Poster(card));
            var delete = RowFor(menu, ItemCommand.Delete);
            Assert.NotNull(delete);

            scope.Shell.Permissions = new ItemMenuPermissions(IsAdministrator: false, CanDeleteContent: false, CanDownload: false,
                CanManageSubtitles: false, CanManageCollections: false);
            scope.NotifyPermissionsChanged(scope.Scope);

            Assert.False(menu.Items.OfType<MenuFlyoutItem>().Any(row => row.Tag is ItemCommand.Delete), "重排后的菜单不再有删除");
            Assert.False(menu.Items.OfType<MenuFlyoutItem>().Any(row => row.Tag is ItemCommand.Download), "不可下载时下载行收起");
            Assert.False(menu.Items.OfType<MenuFlyoutItem>().Any(row => row.Tag is ItemCommand.MediaInfo), "Emby 隐藏媒体信息入口");

            delete.ClickForFixture();
            Assert.Equal(0, scope.Handler.Count, "旧删除行点下去被 Allows 拦下");
            Assert.Equal(0, scope.Shell.Notices.Count);
        });

        Case("Emby 封面：从头播放用零起点选择起播，剧集带集列表", () =>
        {
            using var scope = new EmbyCardMenuFixture();
            var episode = scope.Item("ep-1", EmbyItemType.Episode, configure: i =>
            {
                i.SeriesId = "series-1";
                i.SeasonId = "season-1";
                i.UserData = new EmbyUserData { PlaybackPositionTicks = 40_000, PlayedPercentage = 40 };
            });
            var sibling = scope.Item("ep-2", EmbyItemType.Episode, configure: i => i.SeriesId = "series-1");
            var siblings = new List<EmbyItem> { episode, sibling };
            var menu = scope.HoverMore(scope.Poster(scope.Card(episode)), siblings: siblings);
            Click(menu, ItemCommand.PlayFromBeginning);

            var played = scope.Shell.Played.Single();
            Assert.True(ReferenceEquals(played.Item, episode));
            Assert.NotNull(played.Choice);
            Assert.Equal(0L, played.Choice!.StartTicks);
            Assert.False(played.Choice.SubtitlesDisabled);
            Assert.Null(played.Choice.Source);
            Assert.True(ReferenceEquals(siblings, played.Episodes), "剧集把屏上集列表一起带上");

            // 剧保留从头开始与随机播放，移除「打开」入口；起播不带集列表。
            var series = scope.Item("series-1", EmbyItemType.Series, configure: i => i.IsFolder = true);
            var seriesMenu = scope.RightClick(scope.Poster(scope.Card(series)));
            Assert.False(seriesMenu.Items.OfType<MenuFlyoutItem>().Any(entry => entry.Tag is ItemCommand.Open));
            Assert.NotNull(RowFor(seriesMenu, ItemCommand.Shuffle));
            Click(seriesMenu, ItemCommand.PlayFromBeginning);
            Assert.Equal(2, scope.Shell.Played.Count);
            Assert.True(ReferenceEquals(scope.Shell.Played[1].Item, series));
            Assert.Equal(0L, scope.Shell.Played[1].Choice!.StartTicks);
            Assert.Null(scope.Shell.Played[1].Episodes);
        });

        Case("Emby 封面：从头播放遇起播失败给出错误提示", () =>
        {
            using var scope = new EmbyCardMenuFixture();
            var episode = scope.Item("ep-fail", EmbyItemType.Episode, configure: i =>
            {
                i.SeriesId = "series-1";
                i.UserData = new EmbyUserData { PlaybackPositionTicks = 40_000, PlayedPercentage = 40 };
            });
            scope.Shell.PlayFailure = new InvalidOperationException("播放器未就绪");
            var menu = scope.RightClick(scope.Poster(scope.Card(episode)));
            Click(menu, ItemCommand.PlayFromBeginning);

            Assert.Equal(0, scope.Shell.Played.Count);
            var notice = scope.Shell.Notices.Single();
            Assert.Equal(InfoBarSeverity.Error, notice.Severity);
            Assert.Contains("从头播放失败", notice.Message);
        });

        Case("Emby 封面：来源退出后从头播放不执行", () =>
        {
            using var scope = new EmbyCardMenuFixture();
            var episode = scope.Item("ep-revoked", EmbyItemType.Episode, configure: i =>
            {
                i.SeriesId = "series-1";
                i.UserData = new EmbyUserData { PlaybackPositionTicks = 40_000, PlayedPercentage = 40 };
            });
            var menu = scope.RightClick(scope.Poster(scope.Card(episode)));
            var row = RowFor(menu, ItemCommand.PlayFromBeginning);
            scope.RevokeSource();
            row.ClickForFixture();
            Assert.Equal(0, scope.Shell.Played.Count);
            Assert.Equal(0, scope.Shell.Notices.Count);
        });

        Case("Emby 封面：从这里播放按列表顺序从点击卡起收成队列", () =>
        {
            using var scope = new EmbyCardMenuFixture();
            var items = new[] { scope.Item("m1"), scope.Item("m2"), scope.Item("m3") };
            var cards = items.Select(scope.Card).ToList();
            var posters = cards.Select(card => scope.Poster(card)).ToList();
            var menu = scope.RightClick(posters[1], playFromHere: c => ItemCommands.PlayFromHere(cards, c));
            Click(menu, ItemCommand.PlayAllFromHere);

            var played = scope.Shell.Played.Single();
            Assert.True(ReferenceEquals(played.Item, items[1]), "从点击的那一张开始");
            Assert.Equal(0L, played.Choice!.StartTicks);
            var queue = played.Episodes as UserPlaybackQueue;
            Assert.NotNull(queue);
            Assert.Equal("m2,m3", string.Join(",", queue!.Select(item => item.Id)));
            Assert.Equal(0, scope.Handler.Count, "纯电影列表零网络");
        });

        Case("Emby 封面：列表在菜单打开后变化，从这里播放提示无法播放", () =>
        {
            using var scope = new EmbyCardMenuFixture();
            var item = scope.Item("m-race");
            var card = scope.Card(item);
            var current = new List<EmbyItem> { item };
            var menu = scope.RightClick(scope.Poster(card), playFromHere: _ => current.ToArray());
            current.Clear();
            Click(menu, ItemCommand.PlayAllFromHere);

            Assert.Equal(0, scope.Shell.Played.Count);
            var notice = scope.Shell.Notices.Single();
            Assert.Equal(InfoBarSeverity.Warning, notice.Severity);
            Assert.Equal("这张卡片不在当前列表里，无法从这里播放", notice.Message);
        });

        Case("Emby 封面：从这里播放收集容器子项失败提示错误", async () =>
        {
            await using var scope = new EmbyCardMenuFixture();
            var series = scope.Item("series-collect", EmbyItemType.Series, configure: i => i.IsFolder = true);
            var card = scope.Card(scope.Item("movie-before-empty-series"));
            var menu = scope.RightClick(scope.Poster(card), playFromHere: _ => new[] { card.Item, series });
            Click(menu, ItemCommand.PlayAllFromHere);

            Assert.Equal(1, scope.Handler.Count);
            var request = scope.Handler.At(0);
            Assert.Equal("children", request.Kind);
            Assert.Equal("series-collect", request.Query["ParentId"]);
            request.Json("{\"Items\":[],\"TotalRecordCount\":0}");
            await EmbyCardMenuContext.UntilAsync(() => scope.Shell.Notices.Count == 1, "从这里播放失败未提示");

            Assert.Equal(0, scope.Shell.Played.Count);
            Assert.Equal(InfoBarSeverity.Error, scope.Shell.Notices[0].Severity);
            Assert.Contains("从这里播放失败", scope.Shell.Notices[0].Message);
        });

        Case("Emby 封面：从这里播放收集期间卡片改绑，迟到子项不播", async () =>
        {
            await using var scope = new EmbyCardMenuFixture();
            var series = scope.Item("series-rebound", EmbyItemType.Series, configure: i => i.IsFolder = true);
            var card = scope.Card(scope.Item("movie-before-rebound-series"));
            var menu = scope.RightClick(scope.Poster(card), playFromHere: _ => new[] { card.Item, series });
            Click(menu, ItemCommand.PlayAllFromHere);

            var request = scope.Handler.At(0);
            card.Item.Id = "movie-other";
            var mark = Context.Invoked;
            request.Json("{\"Items\":[{\"Id\":\"ep-1\",\"Name\":\"第一集\",\"Type\":\"Episode\",\"MediaType\":\"Video\"}],\"TotalRecordCount\":1}");
            await EmbyCardMenuContext.SettleAsync(mark, "迟到子项未处理");

            Assert.Equal(0, scope.Shell.Played.Count);
            Assert.Equal(0, scope.Shell.Notices.Count);
        });

        Case("Emby 封面：从这里播放收集期间来源退出，迟到子项不播", async () =>
        {
            await using var scope = new EmbyCardMenuFixture();
            var series = scope.Item("series-revoked", EmbyItemType.Series, configure: i => i.IsFolder = true);
            var card = scope.Card(scope.Item("movie-before-revoked-series"));
            var menu = scope.RightClick(scope.Poster(card), playFromHere: _ => new[] { card.Item, series });
            Click(menu, ItemCommand.PlayAllFromHere);

            var request = scope.Handler.At(0);
            scope.RevokeSource();
            var mark = Context.Invoked;
            request.Json("{\"Items\":[{\"Id\":\"ep-1\",\"Name\":\"第一集\",\"Type\":\"Episode\",\"MediaType\":\"Video\"}],\"TotalRecordCount\":1}");
            await EmbyCardMenuContext.SettleAsync(mark, "迟到子项未处理");

            Assert.Equal(0, scope.Shell.Played.Count);
            Assert.Equal(0, scope.Shell.Notices.Count);
        });

        Case("Emby 封面：从这里播放起播失败提示错误", () =>
        {
            using var scope = new EmbyCardMenuFixture();
            var item = scope.Item("m-playfail");
            var card = scope.Card(item);
            scope.Shell.PlayFailure = new InvalidOperationException("播放器未就绪");
            var menu = scope.RightClick(scope.Poster(card), playFromHere: c => ItemCommands.PlayFromHere(new[] { card }, c));
            Click(menu, ItemCommand.PlayAllFromHere);

            Assert.Equal(0, scope.Shell.Played.Count);
            var notice = scope.Shell.Notices.Single();
            Assert.Equal(InfoBarSeverity.Error, notice.Severity);
            Assert.Contains("从这里播放失败", notice.Message);
        });

        Case("Emby 封面：有播放器时下一项播放与追加到队尾分别入队", () =>
        {
            using var scope = new EmbyCardMenuFixture();
            var item = scope.Item("m-queue");
            var card = scope.Card(item);
            var poster = scope.Poster(card);

            var hidden = scope.HoverMore(poster);
            Assert.False(hidden.Items.OfType<MenuFlyoutItem>().Any(row => row.Tag is ItemCommand.PlayNext or ItemCommand.AppendToQueue),
                "没有播放器时不摆队列两行");
            hidden.Hide();

            scope.Shell.QueueAvailable = true;
            var menu = scope.HoverMore(poster);
            Click(menu, ItemCommand.PlayNext);
            Click(menu, ItemCommand.AppendToQueue);
            Assert.Equal(2, scope.Shell.Queued.Count);
            Assert.True(scope.Shell.Queued[0].Next, "下一项播放插到下一项");
            Assert.False(scope.Shell.Queued[1].Next, "追加到队尾排在末尾");
            Assert.True(ReferenceEquals(scope.Shell.Queued[0].Item, item));
            Assert.True(ReferenceEquals(scope.Shell.Queued[1].Item, item));
            Assert.Equal(0, scope.Handler.Count, "队列操作不写服务器播放列表");
        });

        Case("Emby 封面：单集打开所属季读取季条目并跳转", () => OpenSeasonAsync(detail: false));
        Case("Emby 详情：有季标识的单集保留打开所属季并跳转", () => OpenSeasonAsync(detail: true));

        static async Task OpenSeasonAsync(bool detail)
        {
            await using var scope = new EmbyCardMenuFixture();
            var episode = scope.Item("ep-open-season", EmbyItemType.Episode, configure: i =>
            {
                i.SeriesId = "series-1";
                i.SeasonId = "season-1";
            });
            var card = scope.Card(episode);
            var menu = detail
                ? ItemCommands.Show(scope.Session, scope.Shell, scope.Owner, card, position: null, self: true)
                : scope.RightClick(scope.Poster(card));
            Assert.Equal("打开所属季", RowFor(menu, ItemCommand.OpenSeason).Text);
            Assert.False(menu.Items.OfType<MenuFlyoutItem>().Any(row => row.Tag is ItemCommand.OpenSeries or ItemCommand.Details));
            Click(menu, ItemCommand.OpenSeason);

            Assert.Equal(1, scope.Handler.Count);
            var request = scope.Handler.At(0);
            Assert.Equal("item", request.Kind);
            Assert.Equal("/emby/Users/original-user/Items/season-1", request.Path);
            Assert.Equal(EmbyFields.Detail, request.Query["Fields"]);
            request.Json("{\"Id\":\"season-1\",\"Name\":\"第一季\",\"Type\":\"Season\",\"SeriesId\":\"series-1\",\"IndexNumber\":1}");
            await EmbyCardMenuContext.UntilAsync(() => scope.Shell.Opened.Count == 1, "打开所属季未跳转");

            Assert.Equal("season-1", scope.Shell.Opened[0].Id);
            Assert.Equal(EmbyItemType.Season, scope.Shell.Opened[0].Type);
            Assert.Equal(0, scope.Shell.Notices.Count);
        }

        Case("Emby 封面：单集缺少季标识时隐藏所属季与所属剧集", () =>
        {
            using var scope = new EmbyCardMenuFixture();
            var episode = scope.Item("episode-without-season", EmbyItemType.Episode, configure: i => i.SeriesId = "series");
            var menu = scope.RightClick(scope.Poster(scope.Card(episode)));
            Assert.False(menu.Items.OfType<MenuFlyoutItem>().Any(row => row.Tag is ItemCommand.OpenSeason
                or ItemCommand.OpenSeries or ItemCommand.MediaInfo or ItemCommand.Details));
            Assert.Equal(0, scope.Handler.Count);
        });

        Case("Emby 封面：打开所属季失败提示错误", async () =>
        {
            await using var scope = new EmbyCardMenuFixture();
            var episode = scope.Item("ep-season-fail", EmbyItemType.Episode, configure: i => i.SeasonId = "season-fail");
            var menu = scope.RightClick(scope.Poster(scope.Card(episode)));
            Click(menu, ItemCommand.OpenSeason);

            var mark = Context.Invoked;
            scope.Handler.At(0).Fail();
            await EmbyCardMenuContext.SettleAsync(mark, "打开所属季失败未提示");

            Assert.Equal(0, scope.Shell.Opened.Count);
            var notice = scope.Shell.Notices.Single();
            Assert.Equal(InfoBarSeverity.Error, notice.Severity);
            Assert.Contains("打开所属季失败", notice.Message);
        });

        Case("Emby 封面：打开所属季响应前来源退出，迟到季条目不跳转", async () =>
        {
            await using var scope = new EmbyCardMenuFixture();
            var episode = scope.Item("ep-season-revoked", EmbyItemType.Episode, configure: i => i.SeasonId = "season-revoked");
            var menu = scope.RightClick(scope.Poster(scope.Card(episode)));
            Click(menu, ItemCommand.OpenSeason);

            var request = scope.Handler.At(0);
            scope.RevokeSource();
            var mark = Context.Invoked;
            request.Json("{\"Id\":\"season-revoked\",\"Name\":\"第一季\",\"Type\":\"Season\"}");
            await EmbyCardMenuContext.SettleAsync(mark, "迟到季条目未处理");

            Assert.Equal(0, scope.Shell.Opened.Count);
            Assert.Equal(0, scope.Shell.Notices.Count, "来源退出的取消不出声");
        });

        Case("Emby 合集封面：查看遗漏项请求 Collections/{id}/Missing 并把清单交给外壳", async () =>
        {
            await using var scope = new EmbyCardMenuFixture();
            var boxSet = scope.Item("box-1", EmbyItemType.BoxSet, name: "离线合集", configure: i => i.IsFolder = true);
            var menu = scope.RightClick(scope.Poster(scope.Card(boxSet)));
            Click(menu, ItemCommand.ViewMissingItems);

            Assert.Equal(1, scope.Handler.Count);
            var request = scope.Handler.At(0);
            Assert.Equal("missing", request.Kind);
            Assert.Equal("/emby/Collections/box-1/Missing", request.Path);
            Assert.Equal("original-user", request.Query["UserId"]);
            Assert.Equal("box-1", request.Query["ParentId"]);
            Assert.Equal("1", request.Query["ImageTypeLimit"]);
            Assert.Equal("Primary,Backdrop,Thumb", request.Query["EnableImageTypes"]);
            Assert.Equal("Overview", request.Query["Fields"]);
            Assert.Equal("500", request.Query["Limit"]);

            request.Json("{\"Items\":[{\"Id\":\"miss-1\",\"Name\":\"遗漏一\",\"Type\":\"Movie\"},{\"Id\":\"miss-2\",\"Name\":\"遗漏二\",\"Type\":\"Movie\"}],\"TotalRecordCount\":2}");
            await EmbyCardMenuContext.UntilAsync(() => scope.Shell.MissingShows.Count == 1, "遗漏项清单未交给外壳");

            var shown = scope.Shell.MissingShows[0];
            Assert.True(ReferenceEquals(shown.Item, boxSet));
            Assert.Equal("miss-1,miss-2", string.Join(",", shown.Missing.Select(item => item.Id)));
            Assert.Equal(0, scope.Shell.Notices.Count);
        });

        Case("Emby 合集封面：查看遗漏项响应前卡片改绑，迟到清单丢弃", async () =>
        {
            await using var scope = new EmbyCardMenuFixture();
            var boxSet = scope.Item("box-rebound", EmbyItemType.BoxSet, configure: i => i.IsFolder = true);
            var card = scope.Card(boxSet);
            var menu = scope.RightClick(scope.Poster(card));
            Click(menu, ItemCommand.ViewMissingItems);

            var request = scope.Handler.At(0);
            card.Item.Id = "box-other";
            var mark = Context.Invoked;
            request.Json("{\"Items\":[{\"Id\":\"miss-1\",\"Name\":\"遗漏一\",\"Type\":\"Movie\"}],\"TotalRecordCount\":1}");
            await EmbyCardMenuContext.SettleAsync(mark, "迟到清单未处理");

            Assert.Equal(0, scope.Shell.MissingShows.Count);
            Assert.Equal(0, scope.Shell.Notices.Count);
        });

        Case("Emby 合集封面：查看遗漏项响应前来源退出，迟到清单丢弃", async () =>
        {
            await using var scope = new EmbyCardMenuFixture();
            var boxSet = scope.Item("box-revoked", EmbyItemType.BoxSet, configure: i => i.IsFolder = true);
            var menu = scope.RightClick(scope.Poster(scope.Card(boxSet)));
            Click(menu, ItemCommand.ViewMissingItems);

            var request = scope.Handler.At(0);
            scope.RevokeSource();
            var mark = Context.Invoked;
            request.Json("{\"Items\":[{\"Id\":\"miss-1\",\"Name\":\"遗漏一\",\"Type\":\"Movie\"}],\"TotalRecordCount\":1}");
            await EmbyCardMenuContext.SettleAsync(mark, "迟到清单未处理");

            Assert.Equal(0, scope.Shell.MissingShows.Count);
            Assert.Equal(0, scope.Shell.Notices.Count);
        });

        Case("Emby 合集封面：查看遗漏项失败提示错误", async () =>
        {
            await using var scope = new EmbyCardMenuFixture();
            var boxSet = scope.Item("box-fail", EmbyItemType.BoxSet, configure: i => i.IsFolder = true);
            var menu = scope.RightClick(scope.Poster(scope.Card(boxSet)));
            Click(menu, ItemCommand.ViewMissingItems);

            var mark = Context.Invoked;
            scope.Handler.At(0).Fail();
            await EmbyCardMenuContext.SettleAsync(mark, "查看遗漏项失败未提示");

            Assert.Equal(0, scope.Shell.MissingShows.Count);
            var notice = scope.Shell.Notices.Single();
            Assert.Equal(InfoBarSeverity.Error, notice.Severity);
            Assert.Contains("查看遗漏项失败", notice.Message);
        });

        Case("Emby 合集封面：旧服务器（4.10.3.0 之前）不摆查看遗漏项", () =>
        {
            using var scope = new EmbyCardMenuFixture(serverVersion: "4.10.0.23");
            var boxSet = scope.Item("box-old", EmbyItemType.BoxSet, configure: i => i.IsFolder = true);
            var menu = scope.RightClick(scope.Poster(scope.Card(boxSet)));
            Assert.False(menu.Items.OfType<MenuFlyoutItem>().Any(row => row.Tag is ItemCommand.ViewMissingItems),
                "4.10.0.24 之前没有 Collections/{id}/Missing");
        });

        Case("Emby 封面：媒体信息按需读 MediaSources,Path,Tags 并弹出信息表", async () =>
        {
            await using var scope = new EmbyCardMenuFixture();
            var movie = scope.Item("movie-1", name: "离线电影");
            var card = scope.Card(movie);
            var poster = scope.Poster(card);
            var menu = scope.RightClick(poster);
            scope.RunRetired(menu, ItemCommand.MediaInfo);

            Assert.Equal(1, scope.Handler.Count);
            var request = scope.Handler.At(0);
            Assert.Equal("item", request.Kind);
            Assert.Equal("/emby/Users/original-user/Items/movie-1", request.Path);
            Assert.Equal(EmbyFields.MediaInfo, request.Query["Fields"]);
            Assert.Equal("MediaSources,Path,Tags", request.Query["Fields"]);

            var mark = Context.Invoked;
            request.Json(FullMovieJson);
            await EmbyCardMenuContext.UntilAsync(() => EmbyCardMenuProbe.Presented.Count == 1, "媒体信息弹窗未交给外壳");

            var shown = EmbyCardMenuProbe.Presented.Single();
            Assert.True(ReferenceEquals(shown.Owner, poster), "弹窗挂在提出它的那张卡上");
            Assert.Equal("movie-1", shown.Full.Id);
            var labels = shown.Rows.Select(row => row.Label).ToList();
            Assert.True(labels.Contains("文 件："), "信息表带文件名行");
            Assert.True(labels.Contains("分辨率："), "信息表带分辨率行");
            Assert.True(labels.Contains("音 频："), "信息表带音轨行");
            Assert.True(shown.Rows.Any(row => row.Label == "文 件：" && row.Value == "offline"), "文件名行写发布名");
            Assert.True(shown.Rows.Any(row => row.Label == "路 径：" && row.Value.Contains("movies", StringComparison.Ordinal)), "路径行写所在目录");
            Assert.True(shown.Rows.Any(row => row.Value.Contains("1920 x 1080", StringComparison.Ordinal)), "分辨率行写画面尺寸");
            Assert.True(shown.Rows.Any(row => row.Value.Contains("科幻", StringComparison.Ordinal)), "Tags 字段进标签行");
            Assert.Equal(0, scope.Shell.Notices.Count);
        });

        Case("Emby 封面：媒体信息响应前卡片改绑，迟到响应不弹窗", async () =>
        {
            await using var scope = new EmbyCardMenuFixture();
            var card = scope.Card(scope.Item("movie-1"));
            var menu = scope.RightClick(scope.Poster(card));
            scope.RunRetired(menu, ItemCommand.MediaInfo);

            var request = scope.Handler.At(0);
            card.Item.Id = "movie-other";
            var mark = Context.Invoked;
            request.Json(FullMovieJson);
            await EmbyCardMenuContext.SettleAsync(mark, "迟到媒体信息未处理");

            Assert.Equal(0, EmbyCardMenuProbe.Presented.Count);
            Assert.Equal(0, scope.Shell.Notices.Count);
        });

        Case("Emby 封面：媒体信息响应前来源退出，迟到响应不弹窗", async () =>
        {
            await using var scope = new EmbyCardMenuFixture();
            var card = scope.Card(scope.Item("movie-1"));
            var menu = scope.RightClick(scope.Poster(card));
            scope.RunRetired(menu, ItemCommand.MediaInfo);

            var request = scope.Handler.At(0);
            scope.RevokeSource();
            var mark = Context.Invoked;
            request.Json(FullMovieJson);
            await EmbyCardMenuContext.SettleAsync(mark, "迟到媒体信息未处理");

            Assert.Equal(0, EmbyCardMenuProbe.Presented.Count);
            Assert.Equal(0, scope.Shell.Notices.Count);
        });

        Case("Emby 封面：媒体信息失败提示错误，取不到 XamlRoot 不发请求", async () =>
        {
            await using var scope = new EmbyCardMenuFixture();
            var card = scope.Card(scope.Item("movie-1"));
            var menu = scope.RightClick(scope.Poster(card));
            scope.RunRetired(menu, ItemCommand.MediaInfo);

            var mark = Context.Invoked;
            scope.Handler.At(0).Fail();
            await EmbyCardMenuContext.SettleAsync(mark, "读取媒体信息失败未提示");
            Assert.Equal(0, EmbyCardMenuProbe.Presented.Count);
            var notice = scope.Shell.Notices.Single();
            Assert.Equal(InfoBarSeverity.Error, notice.Severity);
            Assert.Contains("读取媒体信息失败", notice.Message);

            // 没有 XamlRoot 的宿主（窗口已关）：点下去连请求都不发。
            var rootless = scope.Poster(card, new FrameworkElement { XamlRoot = null });
            scope.Shell.Notices.Clear();
            var second = scope.RightClick(rootless);
            var before = scope.Handler.Count;
            scope.RunRetired(second, ItemCommand.MediaInfo);
            Assert.Equal(before, scope.Handler.Count, "没有 XamlRoot 不发媒体信息请求");
            Assert.Equal(0, EmbyCardMenuProbe.Presented.Count);
            Assert.Equal(0, scope.Shell.Notices.Count);
        });

        Case("Emby 封面：正常换默认不撤销原卡来源，媒体信息仍读原账号", async () =>
        {
            await using var scope = new EmbyCardMenuFixture();
            var card = scope.Card(scope.Item("movie-1"));
            var menu = scope.RightClick(scope.Poster(card));
            scope.RunRetired(menu, ItemCommand.MediaInfo);
            scope.SwitchDefault();
            var request = scope.Handler.At(0);
            Assert.Equal("/emby/Users/original-user/Items/movie-1", request.Path);
            var mark = Context.Invoked;
            request.Json(FullMovieJson);
            await EmbyCardMenuContext.UntilAsync(() => EmbyCardMenuProbe.Presented.Count == 1, "原账号媒体信息应仍可弹");
            Assert.Equal(0, scope.Shell.Notices.Count);
        });

        Case("Emby 单集行：悬停更多与右键同样驱动菜单动作", async () =>
        {
            await using var scope = new EmbyCardMenuFixture();
            var episode = scope.Item("ep-row", EmbyItemType.Episode, configure: i =>
            {
                i.SeriesId = "series-1";
                i.SeasonId = "season-1";
                i.UserData = new EmbyUserData { PlaybackPositionTicks = 40_000, PlayedPercentage = 40 };
            });
            var row = scope.Row(scope.Card(episode));
            var menu = scope.HoverMore(row);
            Assert.NotNull(RowFor(menu, ItemCommand.OpenSeason));
            Assert.False(menu.Items.OfType<MenuFlyoutItem>().Any(entry => entry.Tag is ItemCommand.OpenSeries or ItemCommand.MediaInfo or ItemCommand.Details));
            Click(menu, ItemCommand.PlayFromBeginning);
            Assert.Equal(1, scope.Shell.Played.Count);
            Assert.Equal(0L, scope.Shell.Played[0].Choice!.StartTicks);

            menu.Hide();
            var contextMenu = scope.RightClick(scope.Poster(scope.Card(episode)));
            Click(contextMenu, ItemCommand.OpenSeason);
            Assert.Equal(1, scope.Handler.Count);
            var request = scope.Handler.At(0);
            Assert.Equal("/emby/Users/original-user/Items/season-1", request.Path);
            var mark = Context.Invoked;
            request.Json("{\"Id\":\"season-1\",\"Name\":\"第一季\",\"Type\":\"Season\"}");
            await EmbyCardMenuContext.UntilAsync(() => scope.Shell.Opened.Count == 1, "单集行打开所属季未跳转");
        });
    }
}
#endif
