using Microsoft.UI.Xaml.Controls;
using Momoka.Emby;
using Momoka.Shell.Localization;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.Views;

public sealed partial class HomePage
{
    /// <summary>
    /// 自检：「更多」点开的那张菜单真的搭出来了 —— 行数、每行的字、每行带的那条命令，都和 Core 排的那一份
    /// （<see cref="ItemMenu.For"/>）对得上，而且每一行都有图标、按得动。
    /// <para>
    /// 这一条是给「代码搭出来的界面」留的口子：菜单不在 XAML 里，搭空了、少接一行、某一行忘了接命令，屏上都
    /// 只是「菜单短了一条」，没人会去数。这个项目已经这么漏过一次（详情页那一行类型的 <c>Hyperlink</c>）。
    /// </para>
    /// <para>
    /// 只搭不弹（<see cref="ItemCommands.Build"/>）：真弹一张浮层出来会挡住自检接着要走的那几步。
    /// </para>
    /// </summary>
    internal (bool Ok, string Detail)? MenuRead()
    {
        if (_session is null || _actions is null) return null;

        var cards = RealisedCards();
        var card = (cards.FirstOrDefault(poster => poster.Card?.Item.IsPlayable == true) ?? cards.FirstOrDefault())?.Card;
        if (card is null) return null;

        var plan = ItemMenu.For(card.Item, _actions.MoviePilotEnabled,
            jellyfin: card.Scope?.Connection.Capabilities.UsesListLayout == true,
            fnNas: card.Scope?.Connection.Capabilities.UsesNativeLayout == true,
            plex: card.Scope?.Connection.Capabilities.UsesSectionCatalog == true, aniBtScrapeAvailable: card.Scope?.IsCurrent == true,
            moviePilotManagementAvailable: _actions.MoviePilotMediaManagementEnabled,
            moviePilotSmartAvailable: _actions.MoviePilotSmartReorganizeEnabled,
            permissions: card.Scope is { } scope ? _actions.MenuPermissionsFor(scope) : default,
            aniBtEnabled: _actions.AniBtEnabled,
            allowResumeRemoval: card.AllowResumeRemoval, collectionMembership: card.CollectionMembership,
            listContext: false, canQueue: card.IsCurrent && _actions.CanQueueVideo(card.Item),
            serverVersion: card.Scope?.Connection.ServerVersion,
            plexMenu: card.Scope is { } plexScope ? _actions.PlexMenuFor(plexScope) : null);
        plan = ItemMenu.ForDisplay(plan, card.Item);
        var menu = ItemCommands.Build(_session, _actions, this, card);
        var toggles = menu.Items.Where(row => Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(row) == "CardContinueMenuItem").ToArray();
        var expectedToggle = _actions is IContinuePlayback && ItemMenu.CanContinuePlayback(card.Item);
        var commands = menu.Items.Where(row => !toggles.Contains(row)).ToList();
        var labels = new List<string>(menu.Items.Count);
        var ok = commands.Count == plan.Count && toggles.Length == (expectedToggle ? 1 : 0);

        for (var index = 0; index < Math.Min(commands.Count, plan.Count); index++)
        {
            var wanted = plan[index];

            switch (commands[index])
            {
                case MenuFlyoutSeparator:
                    ok &= wanted.IsRule;
                    labels.Add("──");
                    break;

                case MenuFlyoutSubItem submenu:
                    ok &= submenu.Text == wanted.Label && submenu.Tag is ItemCommand parent && parent == wanted.Command
                        && submenu.Icon is FontIcon { Glyph.Length: > 0 } && submenu.IsEnabled
                        && wanted.Children is { } children && submenu.Items.Count == children.Count
                        && submenu.Items.OfType<MenuFlyoutItem>().Select(entry => (entry.Text, entry.Tag))
                            .SequenceEqual(children.Select(child => (UiText.Translate(child.Label), (object)child.Command!.Value)))
                        && submenu.Items.OfType<MenuFlyoutItem>().All(entry => entry.IsEnabled && entry.Icon is FontIcon { Glyph.Length: > 0 });
                    labels.Add(submenu.Text);
                    break;

                case MenuFlyoutItem entry:
                    ok &= !wanted.IsRule
                        && entry.Text == UiText.Translate(wanted.Label)
                        && entry.Tag is ItemCommand command && command == wanted.Command
                        && entry.Icon is FontIcon { Glyph.Length: > 0 }
                        && entry.IsEnabled;
                    labels.Add(entry.Text);
                    break;

                default:
                    ok = false;
                    labels.Add("？");
                    break;
            }
        }

        return (ok, $"「{card.Title}」（{card.Item.DisplayTypeName}）搭了 {menu.Items.Count} 行"
            + $"，规矩说 {plan.Count + (expectedToggle ? 1 : 0)} 行：{string.Join(" ｜ ", labels)}");
    }
}
