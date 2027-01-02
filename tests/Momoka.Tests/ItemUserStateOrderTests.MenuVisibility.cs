#if ITEM_USER_STATE_ORDER_FIXTURE
using Microsoft.UI.Xaml;
using System.Reflection;
using Momoka.Emby;
using Momoka.Shell.Views;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static partial class ItemUserStateOrderTests
{
    private static void RegisterMenuVisibility()
    {
        Case("更多入口：页面订阅随权限、MoviePilot、队列和换卡即时恢复与收起", async () =>
        {
            await using var f = new ItemUserStateFixture(type: EmbyItemType.Series, kind: MediaServerKind.FnNas);
            f.Shell.Permissions = new ItemMenuPermissions(IsAdministrator: false);
            Mount(f);
            ItemMenuAvailability.Attach(f.Owner, f.Session, f.Shell);
            try
            {
                Assert.Equal(Visibility.Collapsed, f.Card.MoreVisibility);
                f.Shell.Permissions = new ItemMenuPermissions(IsAdministrator: true);
                Notify(f, "NotifyPermissionsChanged", f.Scope);
                Assert.Equal(Visibility.Visible, f.Card.MoreVisibility);
                f.Shell.Permissions = new ItemMenuPermissions(IsAdministrator: false);
                Notify(f, "NotifyPermissionsChanged", f.Scope);
                Assert.Equal(Visibility.Collapsed, f.Card.MoreVisibility);
                f.Shell.MoviePilotEnabled = true;
                f.Shell.MoviePilotChangedForFixture();
                Assert.Equal(Visibility.Visible, f.Card.MoreVisibility);
                f.Shell.MoviePilotEnabled = false;
                f.Shell.MoviePilotChangedForFixture();
                Assert.Equal(Visibility.Collapsed, f.Card.MoreVisibility);
                f.Shell.HasPendingVideoQueue = true;
                f.Shell.QueueChangedForFixture();
                Assert.Equal(Visibility.Visible, f.Card.MoreVisibility);
                f.Shell.HasPendingVideoQueue = false;
                f.Shell.QueueChangedForFixture();
                Assert.Equal(Visibility.Collapsed, f.Card.MoreVisibility);
                var movie = f.NewCard(f.Scope.Bind(new EmbyItem { Id = "other", Type = EmbyItemType.Movie }));
                f.Poster.Card = movie;
                ItemMenuAvailability.Refresh(f.Poster);
                Assert.Equal(Visibility.Visible, movie.MoreVisibility);
                f.Poster.Card = f.Card;
                ItemMenuAvailability.Refresh(f.Poster);
                Assert.Equal(Visibility.Collapsed, f.Card.MoreVisibility);
                f.Shell.Permissions = new ItemMenuPermissions(IsAdministrator: true);
                Notify(f, "NotifyPermissionsChanged", f.Scope);
                f.SwitchDefault();
                Notify(f, "NotifySourcesChanged");
                Assert.Equal(Visibility.Visible, f.Card.MoreVisibility, "仍在线的原来源保留入口");
                f.RevokeSource();
                Notify(f, "NotifySourcesChanged");
                Assert.Equal(Visibility.Collapsed, f.Card.MoreVisibility);
                Assert.Equal(0, f.Handler.Count);
            }
            finally { ItemMenuAvailability.Detach(f.Owner); }
        });
        Case("更多入口：详情人物主项随权限和页面独有播放行重算，离页丢弃排队更新", async () =>
        {
            await using var f = new ItemUserStateFixture(type: EmbyItemType.Person, kind: MediaServerKind.FnNas);
            f.Shell.Permissions = new ItemMenuPermissions(IsAdministrator: false);
            var header = false;
            var restart = false;
            var trailer = false;
            var calls = 0;
            void RefreshHeader()
            {
                calls++;
                header = ItemCommands.HasCommands(f.Shell, f.Card, self: true, restart: restart, trailer: trailer);
            }
            ItemMenuAvailability.Attach(f.Owner, f.Session, f.Shell, header: RefreshHeader);
            try
            {
                Assert.False(header);
                f.Shell.Permissions = new ItemMenuPermissions(IsAdministrator: true);
                Notify(f, "NotifyPermissionsChanged", f.Scope);
                Assert.True(header);
                f.Shell.Permissions = new ItemMenuPermissions(IsAdministrator: false);
                Notify(f, "NotifyPermissionsChanged", f.Scope);
                Assert.False(header);
                restart = true;
                ItemMenuAvailability.RefreshHeader(f.Owner);
                Assert.True(header);
                restart = false;
                trailer = true;
                ItemMenuAvailability.RefreshHeader(f.Owner);
                Assert.True(header);
                trailer = false;
                ItemMenuAvailability.RefreshHeader(f.Owner);
                Assert.False(header);
                var pending = new List<Action>();
                f.Owner.DispatcherQueue.EnqueueForFixture = action => { pending.Add(action); return true; };
                f.Shell.Permissions = new ItemMenuPermissions(IsAdministrator: true);
                Notify(f, "NotifyPermissionsChanged", f.Scope);
                ItemMenuAvailability.Detach(f.Owner);
                var before = calls;
                foreach (var action in pending) action();
                f.Shell.QueueChangedForFixture();
                Assert.Equal(before, calls, "释放后不再访问旧页面");
                f.Owner.DispatcherQueue.EnqueueForFixture = null;
                ItemMenuAvailability.Attach(f.Owner, f.Session, f.Shell, header: RefreshHeader);
                Assert.True(header, "重入按当前权限重新显示");
            }
            finally { ItemMenuAvailability.Detach(f.Owner); }
            Assert.Equal(0, f.Handler.Count);
        });
        foreach (var kind in new[] { MediaServerKind.Emby, MediaServerKind.Jellyfin, MediaServerKind.FnNas, MediaServerKind.Plex })
            Case($"更多入口：{kind} 显隐查询与实际菜单在详情、选择和队列组合下相同", async () =>
            {
                await using var f = new ItemUserStateFixture(kind: kind);
                foreach (var type in new[] { EmbyItemType.Movie, EmbyItemType.Series, EmbyItemType.Person })
                    foreach (var self in new[] { false, true })
                        foreach (var enabled in new[] { false, true })
                        {
                            var card = f.NewCard(f.Scope.Bind(new EmbyItem { Id = type, Type = type }));
                            f.Shell.Permissions = new ItemMenuPermissions(IsAdministrator: enabled);
                            f.Shell.HasPendingVideoQueue = enabled;
                            var actual = ItemCommands.Build(f.Session, f.Shell, f.Owner, card, self: self,
                                select: enabled ? _ => () => { } : null, restart: self && enabled ? () => { } : null);
                            Assert.Equal(actual.Items.Count > 0, ItemCommands.HasCommands(f.Shell, card,
                                self: self, canSelect: enabled, restart: self && enabled), $"{type}/{self}/{enabled}");
                        }
                Assert.Equal(0, f.Handler.Count);
            });
        foreach (var kind in new[] { MediaServerKind.Emby, MediaServerKind.Jellyfin, MediaServerKind.FnNas, MediaServerKind.Plex })
            Case($"更多入口：{kind} 菜单非空与否不依赖所在列表，实际命令仍按上下文变化", async () =>
            {
                await using var f = new ItemUserStateFixture(kind: kind);
                f.Shell.PlexCapabilities = Momoka.Media.PlexMenuCapabilities.None;
                var types = typeof(EmbyItemType).GetFields(BindingFlags.Public | BindingFlags.Static)
                    .Where(field => field.IsLiteral && field.FieldType == typeof(string))
                    .Select(field => (string)field.GetRawConstantValue()!).Append("Unknown");
                foreach (var type in types)
                    foreach (var folder in new[] { true, false })
                        foreach (var admin in new bool?[] { true, false, null })
                            foreach (var detail in new[] { false, true })
                            {
                                var card = f.NewCard(f.Scope.Bind(new EmbyItem { Id = type, Type = type, IsFolder = folder }));
                                f.Shell.Permissions = new ItemMenuPermissions(IsAdministrator: admin);
                                var empty = ItemCommands.Build(f.Session, f.Shell, f.Owner, card, self: detail);
                                var listed = ItemCommands.Build(f.Session, f.Shell, f.Owner, card, self: detail,
                                    playFromHere: _ => [card.Item]);
                                var expected = empty.Items.Count > 0;
                                var context = $"{type}/{folder}/{admin}/{detail}";
                                Assert.Equal(expected, listed.Items.Count > 0, context);
                                Assert.Equal(expected, ItemCommands.HasCommands(f.Shell, card, self: detail), context);
                                if (kind == MediaServerKind.Emby && card.Item.IsPlayable && !folder && !detail)
                                {
                                    Assert.True(listed.Items.Any(row => row.Tag is ItemCommand.PlayAllFromHere), context);
                                    Assert.False(empty.Items.Any(row => row.Tag is ItemCommand.PlayAllFromHere), context);
                                }
                            }
                Assert.Equal(0, f.Handler.Count);
            });
        Case("飞牛更多入口：普通剧卡空菜单收起，权限恢复后重开可达", async () =>
        {
            await using var f = new ItemUserStateFixture(type: EmbyItemType.Series, kind: MediaServerKind.FnNas);
            f.Shell.Permissions = new ItemMenuPermissions(IsAdministrator: false);
            var menu = ItemCommands.Build(f.Session, f.Shell, f.Owner, f.Card);
            Assert.Equal(0, menu.Items.Count);
            Assert.Equal(Visibility.Collapsed, f.Card.MoreVisibility);
            f.Shell.Permissions = new ItemMenuPermissions(IsAdministrator: true);
            menu = ItemCommands.Build(f.Session, f.Shell, f.Owner, f.Card);
            Assert.True(menu.Items.Count > 0);
            Assert.Equal(Visibility.Visible, f.Card.MoreVisibility);
            f.Shell.Permissions = new ItemMenuPermissions(IsAdministrator: false);
            menu = ItemCommands.Build(f.Session, f.Shell, f.Owner, f.Card);
            Assert.Equal(0, menu.Items.Count);
            Assert.Equal(Visibility.Collapsed, f.Card.MoreVisibility);
            Assert.Equal(0, f.Handler.Count);
        });
        Case("飞牛更多入口：空菜单保留待播队列恢复入口，清空后重新收起", async () =>
        {
            await using var f = new ItemUserStateFixture(type: EmbyItemType.Series, kind: MediaServerKind.FnNas);
            f.Shell.Permissions = new ItemMenuPermissions(IsAdministrator: false);
            foreach (var pending in new[] { false, true, false })
            {
                f.Shell.HasPendingVideoQueue = pending;
                var menu = ItemCommands.Build(f.Session, f.Shell, f.Owner, f.Card);
                Assert.Equal(pending, menu.Items.Count > 0);
                Assert.Equal(pending ? Visibility.Visible : Visibility.Collapsed, f.Card.MoreVisibility);
            }
            Assert.Equal(0, f.Handler.Count);
        });
        foreach (var initiallyWatched in new[] { false, true })
            Case($"更多入口：Plex 单向观看能力在状态确认后即时{(initiallyWatched ? "恢复" : "收起")}", async () =>
            {
                await using var f = new ItemUserStateFixture(
                    ItemUserStateFixture.State(played: initiallyWatched, position: 0, percentage: initiallyWatched ? 100 : 0,
                        unplayed: initiallyWatched ? 0 : 1),
                    type: EmbyItemType.Series, kind: MediaServerKind.Plex);
                f.Card.Item.ChildCount = 1;
                f.Shell.PlexCapabilities = Momoka.Media.PlexMenuCapabilities.None with
                {
                    LibraryProvider = true,
                    Scrobble = true
                };
                Mount(f);
                ItemMenuAvailability.Attach(f.Owner, f.Session, f.Shell);
                try
                {
                    Assert.Equal(!initiallyWatched, ItemCommands.HasCommands(f.Shell, f.Card));
                    Assert.Equal(initiallyWatched ? Visibility.Collapsed : Visibility.Visible, f.Card.MoreVisibility);
                    // Confirmed state uses the production cross-card publication path. No permission,
                    // source, queue, card-reuse or menu-open event may mask the state notification.
                    f.Card.ApplyUserState(ItemUserStateFixture.State(played: !initiallyWatched, position: 0,
                        percentage: initiallyWatched ? 0 : 100, unplayed: initiallyWatched ? 1 : 0), watched: true);
                    Assert.Equal(initiallyWatched, ItemCommands.HasCommands(f.Shell, f.Card));
                    Assert.Equal(initiallyWatched ? Visibility.Visible : Visibility.Collapsed, f.Card.MoreVisibility);
                    Assert.Equal(0, f.Handler.Count);
                }
                finally { ItemMenuAvailability.Detach(f.Owner); }
            });
        Case("更多入口状态订阅随复用、移除和离页释放，同一卡片不重复订阅", async () =>
        {
            await using var f = new ItemUserStateFixture();
            Mount(f);
            var duplicate = new PosterCard { Card = f.Card, ParentForFixture = f.Owner };
            f.Owner.ChildrenForFixture.Add(duplicate);
            var updates = 0;
            f.Owner.DispatcherQueue.EnqueueForFixture = action => { updates++; action(); return true; };
            ItemMenuAvailability.Attach(f.Owner, f.Session, f.Shell);
            try
            {
                ItemMenuAvailability.Refresh(f.Poster);
                f.Card.RefreshUserData();
                Assert.Equal(1, updates);
                var replacement = f.NewCard(f.Scope.Bind(new EmbyItem { Id = "replacement", Type = EmbyItemType.Movie }));
                f.Poster.Card = replacement;
                ItemMenuAvailability.Refresh(f.Poster);
                f.Card.RefreshUserData();
                Assert.Equal(2, updates, "同卡仍有另一个容器时保留订阅");
                duplicate.Card = null;
                ItemMenuAvailability.Refresh(duplicate);
                f.Card.RefreshUserData();
                Assert.Equal(2, updates, "所有容器换卡后退订旧卡");
                replacement.RefreshUserData();
                Assert.Equal(3, updates);
                f.Owner.ChildrenForFixture.Remove(f.Poster);
                ItemMenuAvailability.RefreshPage(f.Owner);
                replacement.RefreshUserData();
                Assert.Equal(3, updates, "整页刷新剔除已离开视图的容器");
                f.Owner.ChildrenForFixture.Add(f.Poster);
                ItemMenuAvailability.Refresh(f.Poster);
                ItemMenuAvailability.Detach(f.Owner);
                replacement.RefreshUserData();
                Assert.Equal(3, updates, "离页后释放状态订阅");
            }
            finally { ItemMenuAvailability.Detach(f.Owner); }
        });
        Case("更多入口：多选期间权限更新后退出选择重新恢复唯一的多选行", async () =>
        {
            await using var f = new ItemUserStateFixture(type: EmbyItemType.Series, kind: MediaServerKind.Plex);
            f.Shell.Permissions = new ItemMenuPermissions(IsAdministrator: false);
            f.Shell.PlexCapabilities = Momoka.Media.PlexMenuCapabilities.None;
            Mount(f);
            ItemMenuAvailability.Attach(f.Owner, f.Session, f.Shell, canSelect: card => !card.IsSelecting);
            try
            {
                Assert.Equal(Visibility.Visible, f.Card.MoreVisibility);
                f.Card.IsSelecting = true;
                Notify(f, "NotifyPermissionsChanged", f.Scope);
                Assert.Equal(Visibility.Collapsed, f.Card.MoreVisibility);
                f.Card.IsSelecting = false;
                ItemMenuAvailability.RefreshPage(f.Owner);
                Assert.Equal(Visibility.Visible, f.Card.MoreVisibility);
                var menu = ItemCommands.Build(f.Session, f.Shell, f.Owner, f.Card, select: _ => () => { });
                Assert.True(menu.Items.OfType<Microsoft.UI.Xaml.Controls.MenuFlyoutItem>().Any(row => row.Text == "多选"));
            }
            finally { ItemMenuAvailability.Detach(f.Owner); }
            Assert.Equal(0, f.Handler.Count);
        });
    }

    private static void Mount(ItemUserStateFixture f)
    {
        f.Owner.ChildrenForFixture.Add(f.Poster);
        f.Poster.ParentForFixture = f.Owner;
    }

    private static void Notify(ItemUserStateFixture f, string method, params object[] arguments) =>
        typeof(EmbySession).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(f.Session, arguments);
}
#endif
