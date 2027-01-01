using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.Views;

internal static partial class ItemCommands
{
    private static void AddQueueRows(List<MenuFlyoutItemBase> rows, IShellActions shell, CardItem card,
        Func<bool>? canContinue)
    {
        // 「下一项播放 / 追加到队尾」两行已并进 Core 的 Emby 播放组（ItemMenu.Emby.cs，走 Allows/Supports），
        // 这里只留 Momoka 自有的「本次播放队列」恢复子菜单，挂在菜单末尾。
        var queue = new List<MenuFlyoutItemBase>();
        if (shell.HasPendingVideoQueue)
        {
            var pending = new MenuFlyoutSubItem { Style = (Style)Application.Current.Resources["EgPanelSubMenuItemStyle"], Text = "本次播放队列", Icon = new FontIcon { Glyph = "\uE142" } };
            AutomationProperties.SetAutomationId(pending, "SessionVideoQueue");
            if (shell.CanResumeVideoQueue)
                pending.Items.Add(QueueEntry("继续本次队列", "ResumeVideoQueue", "\uE768", () =>
                {
                    if (shell.CanResumeVideoQueue) _ = shell.ResumeVideoQueueAsync();
                }));
            pending.Items.Add(QueueEntry("清空待播项", "ClearVideoQueue", "\uE711", shell.ClearVideoQueue));
            queue.Add(pending);
        }
        if (queue.Count == 0) return;
        if (rows.Count > 0) rows.Add(new MenuFlyoutSeparator());
        rows.AddRange(queue);

        MenuFlyoutItem QueueEntry(string text, string id, string glyph, Action run)
        {
            var entry = new MenuFlyoutItem { Style = (Style)Application.Current.Resources["EgPanelMenuItemStyle"], Text = text, Icon = new FontIcon { Glyph = glyph } };
            AutomationProperties.SetAutomationId(entry, id);
            entry.Click += (_, _) => { if (canContinue?.Invoke() != false) run(); };
            return entry;
        }
    }
}
