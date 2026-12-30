#if ITEM_USER_STATE_ORDER_FIXTURE
using Microsoft.UI.Xaml.Controls;
using Momoka.Shell.Views;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static partial class ItemUserStateOrderTests
{
    private static void RegisterQueueMenu()
    {
        Case("详情连播菜单工厂：初开、队列重排和恢复都重新读取当前偏好，关闭后不再重建", async () =>
        {
            await using var f = new ItemUserStateFixture();
            var available = true;
            var enabled = true;
            var builds = 0;
            MenuFlyoutItem? latest = null;
            MenuFlyoutItemBase? CreateContinue()
            {
                builds++;
                if (!available) return null;
                return latest = new MenuFlyoutItem { Text = enabled ? "连播：开" : "连播：关" };
            }

            var menu = ItemCommands.Show(f.Session, f.Shell, f.Owner, f.Card, position: null,
                continuePlayback: CreateContinue);
            try
            {
                // Opened 还会试排一次 MP 能力，只有命令变化才替换屏上那一行。
                var initial = menu.Items.OfType<MenuFlyoutItem>().Single(row => row.Text == "连播：开");
                var before = builds;
                enabled = false;
                f.Shell.QueueChangedForFixture();
                Assert.Equal(before + 1, builds);
                Assert.True(menu.Items.Contains(latest!));
                Assert.False(menu.Items.Contains(initial!));
                Assert.Equal("连播：关", latest!.Text);

                available = false;
                f.Shell.QueueChangedForFixture();
                Assert.False(menu.Items.Contains(latest!));
                available = true;
                enabled = true;
                f.Shell.QueueChangedForFixture();
                Assert.True(menu.Items.Contains(latest!));
                Assert.Equal("连播：开", latest!.Text);
                Assert.Equal(0, f.Handler.Count, "菜单偏好重建不发送媒体服务器写入");
            }
            finally { menu.Hide(); }
            var closedBuilds = builds;
            f.Shell.QueueChangedForFixture();
            Assert.Equal(closedBuilds, builds, "关闭后的菜单必须释放队列重建订阅");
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
