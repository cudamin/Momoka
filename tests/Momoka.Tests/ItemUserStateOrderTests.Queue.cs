#if ITEM_USER_STATE_ORDER_FIXTURE
using Microsoft.UI.Xaml.Controls;
using Momoka.Shell.Views;
using Momoka.Emby;
using Momoka.Media;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static partial class ItemUserStateOrderTests
{
    private static void RegisterQueueMenu()
    {
        RegisterMenuVisibility();
        Case("详情更多：从头开始与预告片同组，队列重排不引入连播或空组，关闭后不再重建", async () =>
        {
            await using var f = new ItemUserStateFixture();
            var menu = ItemCommands.Show(f.Session, f.Shell, f.Owner, f.Card, position: null,
                self: true, restart: () => { }, trailer: () => { });
            try
            {
                foreach (var pending in new[] { false, true, false })
                {
                    f.Shell.HasPendingVideoQueue = pending;
                    f.Shell.QueueChangedForFixture();
                    Assert.True(menu.Items[0] is MenuFlyoutItem { Text: "从头开始" });
                    Assert.True(menu.Items[1] is MenuFlyoutItem { Text: "预告片" });
                    Assert.True(menu.Items[2] is MenuFlyoutSeparator);
                    Assert.False(menu.Items.OfType<MenuFlyoutItem>().Any(row => row.Text == "连播"));
                    Assert.Equal(pending, menu.Items[^1] is MenuFlyoutSubItem { Text: "本次播放队列" });
                    Assert.False(menu.Items[^1] is MenuFlyoutSeparator);
                    for (var i = 1; i < menu.Items.Count; i++)
                        Assert.False(menu.Items[i - 1] is MenuFlyoutSeparator && menu.Items[i] is MenuFlyoutSeparator);
                }
                Assert.Equal(0, f.Handler.Count);
            }
            finally { menu.Hide(); }
            var first = menu.Items[0];
            f.Shell.QueueChangedForFixture();
            Assert.True(ReferenceEquals(first, menu.Items[0]), "关闭后的菜单必须释放队列重建订阅");
        });
        Case("详情菜单四种重排保留从头开始和预告的按钮身份、图标与关闭保护", async () =>
        {
            await using var f = new ItemUserStateFixture();
            f.Card.Item.Genres.Add("动画");
            var restarts = 0;
            var previews = 0;
            var menu = ItemCommands.Show(f.Session, f.Shell, f.Owner, f.Card, null,
                self: true, restart: () => restarts++, trailer: () => previews++);
            var stale = new List<MenuFlyoutItem>();
            for (var step = 0; step < 4; step++)
            {
                if (step == 1)
                {
                    f.Shell.MoviePilotEnabled = true;
                    f.Shell.MoviePilotChangedForFixture();
                    Assert.True(menu.Items.Any(row => row.Tag is ItemCommand.MoviePilotVersions));
                }
                if (step == 2) Notify(f, "NotifyPermissionsChanged", f.Scope);
                if (step == 3)
                {
                    f.Shell.HasPendingVideoQueue = true;
                    f.Shell.QueueChangedForFixture();
                    Assert.True(menu.Items[^1] is MenuFlyoutSubItem { Text: "本次播放队列" });
                }
                var restart = (MenuFlyoutItem)menu.Items[0];
                var trailer = (MenuFlyoutItem)menu.Items[1];
                Assert.Equal(("从头开始", "DetailRestartMenuItem", "\uE892"), (restart.Text, restart.AutomationId, restart.Icon!.Glyph));
                Assert.Equal(("预告片", "DetailTrailerMenuItem", "\uE786"), (trailer.Text, trailer.AutomationId, trailer.Icon!.Glyph));
                Assert.True(restart.Tag is null && trailer.Tag is null);
                restart.ClickForFixture();
                trailer.ClickForFixture();
                Assert.Equal((step + 1, step + 1), (restarts, previews));
                stale.Add(restart);
                stale.Add(trailer);
            }
            menu.Hide();
            foreach (var row in stale) row.ClickForFixture();
            Assert.Equal((4, 4), (restarts, previews));
            Assert.Equal(0, f.Handler.Count);
        });
        Case("Jellyfin 真实卡片菜单：从这里播放后依次追加、下一项，队列失效后收起", async () =>
        {
            await using var f = new ItemUserStateFixture(kind: MediaServerKind.Jellyfin);
            f.Shell.QueueAvailable = true;
            var menu = ItemCommands.Show(f.Session, f.Shell, f.Owner, f.Card, position: null);
            try
            {
                var rows = menu.Items.OfType<MenuFlyoutItem>().ToList();
                var fromHere = rows.Single(row => row.Tag is ItemCommand.PlayAllFromHere);
                var tail = rows.Single(row => row.Tag is ItemCommand.AppendToQueue);
                var next = rows.Single(row => row.Tag is ItemCommand.PlayNext);
                Assert.Equal(rows.IndexOf(fromHere) + 1, rows.IndexOf(tail));
                Assert.Equal(rows.IndexOf(tail) + 1, rows.IndexOf(next));
                tail.ClickForFixture();
                next.ClickForFixture();
                f.Shell.QueueAvailable = false;
                f.Shell.QueueChangedForFixture();
                await ItemUserStateContext.UntilAsync(() => !menu.Items.OfType<MenuFlyoutItem>()
                    .Any(row => row.Tag is ItemCommand.AppendToQueue or ItemCommand.PlayNext), "队列项未收起");
                next.ClickForFixture();
                Assert.Equal(2, f.Shell.Queued.Count);
                Assert.False(f.Shell.Queued[0].Next);
                Assert.True(f.Shell.Queued[1].Next);
                Assert.Equal(0, f.Handler.Count);
            }
            finally { menu.Hide(); }
        });
        Case("飞牛人物更多：权限撤回后空菜单收起，恢复后重新打开", async () =>
        {
            await using var f = new ItemUserStateFixture(type: EmbyItemType.Person, kind: MediaServerKind.FnNas);
            f.Shell.Permissions = new(IsAdministrator: true);
            var menu = ItemCommands.Show(f.Session, f.Shell, f.Owner, f.Card, position: null, self: true);
            Assert.True(menu.OpenForFixture);
            Assert.True(menu.Items.OfType<MenuFlyoutItem>().Any(row => row.Tag is ItemCommand.EditMetadata));
            f.Shell.Permissions = new(IsAdministrator: false);
            typeof(EmbySession).GetMethod("NotifyPermissionsChanged", System.Reflection.BindingFlags.Instance
                | System.Reflection.BindingFlags.NonPublic)!.Invoke(f.Session, [f.Scope]);
            await ItemUserStateContext.UntilAsync(() => !menu.OpenForFixture, "权限撤回后空菜单没有关闭");
            Assert.Equal(0, menu.Items.Count, "关闭空菜单时必须清除旧管理员行");
            Assert.Equal(Microsoft.UI.Xaml.Visibility.Collapsed, f.Card.MoreVisibility);
            var hidden = ItemCommands.Show(f.Session, f.Shell, f.Owner, f.Card, position: null, self: true);
            Assert.False(hidden.OpenForFixture);
            Assert.Equal(0, hidden.Items.Count);
            f.Shell.Permissions = new(IsAdministrator: true);
            var restored = ItemCommands.Show(f.Session, f.Shell, f.Owner, f.Card, position: null, self: true);
            Assert.True(restored.OpenForFixture);
            Assert.Equal(Microsoft.UI.Xaml.Visibility.Visible, f.Card.MoreVisibility);
            Assert.True(restored.Items.OfType<MenuFlyoutItem>().Any(row => row.Tag is ItemCommand.EditMetadata));
            restored.Hide();
        });
        Case("batch5 actual card menu hides unavailable queue and wires next/tail separately", async () =>
        {
            await using var f = new ItemUserStateFixture();
            var unavailable = ItemCommands.Build(f.Session, f.Shell, f.Owner, f.Card);
            Assert.False(unavailable.Items.OfType<MenuFlyoutItem>().Any(row => row.Text is "下一项播放" or "追加到队尾"));
            f.Shell.QueueAvailable = true;
            var menu = ItemCommands.Build(f.Session, f.Shell, f.Owner, f.Card);
            menu.Items.OfType<MenuFlyoutItem>().Single(row => row.Text == "下一项播放").ClickForFixture();
            menu.Items.OfType<MenuFlyoutItem>().Single(row => row.Text == "追加到队尾").ClickForFixture();
            Assert.Equal(2, f.Shell.Queued.Count);
            Assert.True(f.Shell.Queued[0].Next);
            Assert.False(f.Shell.Queued[1].Next);
            Assert.True(ReferenceEquals(f.Card.Item, f.Shell.Queued[0].Item), "card's bound identity passed unchanged");
            Assert.Equal(0, f.Handler.Count, "current queue does not write a server playlist");
        });
        Case("恢复队列只在末尾出现一组，点击重查可恢复状态，关闭后忽略全部旧操作", async () =>
        {
            await using var f = new ItemUserStateFixture();
            f.Shell.HasPendingVideoQueue = true;
            f.Shell.CanResumeVideoQueue = true;
            var menu = ItemCommands.Show(f.Session, f.Shell, f.Owner, f.Card, null);
            var group = (MenuFlyoutSubItem)menu.Items[^1];
            Assert.Equal(("本次播放队列", "SessionVideoQueue", "\uE142"), (group.Text, group.AutomationId, group.Icon!.Glyph));
            Assert.True(menu.Items[^2] is MenuFlyoutSeparator);
            Assert.Equal(2, group.Items.Count);
            var resume = (MenuFlyoutItem)group.Items[0];
            var clear = (MenuFlyoutItem)group.Items[1];
            Assert.Equal(("继续本次队列", "ResumeVideoQueue", "\uE768"), (resume.Text, resume.AutomationId, resume.Icon!.Glyph));
            Assert.Equal(("清空待播项", "ClearVideoQueue", "\uE711"), (clear.Text, clear.AutomationId, clear.Icon!.Glyph));
            Assert.True(resume.Tag is null && clear.Tag is null);
            Assert.True(ReferenceEquals(resume.Style, Microsoft.UI.Xaml.Application.Current.Resources["EgPanelMenuItemStyle"]));
            Assert.True(ReferenceEquals(resume.Style, clear.Style));
            f.Shell.CanResumeVideoQueue = false;
            resume.ClickForFixture();
            Assert.Equal(0, f.Shell.QueueResumes);
            f.Shell.QueueChangedForFixture();
            var reduced = (MenuFlyoutSubItem)menu.Items[^1];
            Assert.Equal("ClearVideoQueue", reduced.Items.Single().AutomationId);
            menu.Hide();
            f.Shell.CanResumeVideoQueue = true;
            resume.ClickForFixture();
            clear.ClickForFixture();
            Assert.Equal((0, 0, 0), (f.Shell.QueueResumes, f.Shell.QueueClears, f.Handler.Count));
        });
        Case("batch5 actual card menu closes stale action and restores queue recovery", async () =>
        {
            await using var f = new ItemUserStateFixture();
            f.Shell.QueueAvailable = true;
            var current = true;
            var menu = ItemCommands.Build(f.Session, f.Shell, f.Owner, f.Card, canContinue: () => current);
            current = false;
            menu.Items.OfType<MenuFlyoutItem>().Single(row => row.Text == "下一项播放").ClickForFixture();
            Assert.Equal(0, f.Shell.Queued.Count, "closed/invalidated menu cannot queue");
            f.Shell.HasPendingVideoQueue = true;
            f.Shell.CanResumeVideoQueue = true;
            menu = ItemCommands.Build(f.Session, f.Shell, f.Owner, f.Card);
            var recovery = menu.Items.OfType<MenuFlyoutSubItem>().Single(row => row.Text == "本次播放队列");
            recovery.Items.OfType<MenuFlyoutItem>().Single(row => row.Text == "继续本次队列").ClickForFixture();
            recovery.Items.OfType<MenuFlyoutItem>().Single(row => row.Text == "清空待播项").ClickForFixture();
            Assert.Equal(1, f.Shell.QueueResumes);
            Assert.Equal(1, f.Shell.QueueClears);
            Assert.Equal(0, f.Handler.Count);
        });
    }
}
#endif
