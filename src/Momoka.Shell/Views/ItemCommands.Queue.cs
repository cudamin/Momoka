using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.Views;

internal static partial class ItemCommands
{
    private static void AddQueueRows(List<MenuFlyoutItemBase> rows, IShellActions shell, Func<bool>? canContinue)
    {
        // 「下一项播放 / 追加到队尾」两行已并进 Core 的 Emby 播放组（ItemMenu.Emby.cs，走 Allows/Supports），
        // 这里只留 Momoka 自有的「本次播放队列」恢复子菜单，挂在菜单末尾。
        if (!shell.HasPendingVideoQueue) return;
        var pending = new MenuFlyoutSubItem
        {
            Style = (Style)Application.Current.Resources["EgPanelSubMenuItemStyle"],
            Text = "本次播放队列",
            Icon = new FontIcon { Glyph = "\uE142" }
        };
        AutomationProperties.SetAutomationId(pending, "SessionVideoQueue");
        if (shell.CanResumeVideoQueue)
            pending.Items.Add(Entry("继续本次队列", "ResumeVideoQueue", "\uE768", () =>
            {
                if (shell.CanResumeVideoQueue) _ = shell.ResumeVideoQueueAsync();
            }, canContinue));
        pending.Items.Add(Entry("清空待播项", "ClearVideoQueue", "\uE711", shell.ClearVideoQueue, canContinue));
        if (rows.Count > 0) rows.Add(new MenuFlyoutSeparator());
        rows.Add(pending);
    }
}
