using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task CheckSubscriptionWallMenuAnchorAsync(MoviePilotSubscriptionWallView wall, string kind)
    {
        var card = Descendants(wall).OfType<MoviePilotSubscriptionWallCard>().First();
        var button = Get<Button>(card, "CardMore");
        Require(ReferenceEquals(card.MenuAnchor, button), "订阅墙菜单没有使用更多按钮作锚点");
        Require(button.Visibility == Visibility.Visible && button.ActualWidth > 0 && button.ActualHeight > 0,
            "订阅墙更多按钮没有实际可见尺寸");
        await CheckSubscriptionMenuAnchorAsync(button, $"mp-wall-menu-{kind}-screen.png");
    }

    // 从订阅墙和详情页的真实按钮触发 Click，核对平台菜单的落点和点外关闭能力。
    private async Task CheckSubscriptionMenuAnchorAsync(Button button, string screenshot)
    {
        var existingPopups = VisualTreeHelper.GetOpenPopupsForXamlRoot(button.XamlRoot).ToArray();
        var window = _window ?? throw new InvalidOperationException("探针窗口尚未创建");
        var topMost = window.TopMost;
        MenuFlyoutPresenter? presenter = null;
        try
        {
            // 在开菜单前置顶；开完才改变原生层级会盖住 Popup 或触发平台收起，不能把那张图当作菜单证据。
            window.TopMost = true;
            await LayoutAsync(button);
            InvokeSubscriptionButton(button);
            await UntilAsync(() =>
            {
                presenter = VisualTreeHelper.GetOpenPopupsForXamlRoot(button.XamlRoot)
                    .Where(popup => !existingPopups.Contains(popup))
                    .SelectMany(popup => Descendants(popup.Child)).OfType<MenuFlyoutPresenter>().SingleOrDefault();
                return presenter is { ActualWidth: > 0, ActualHeight: > 0 };
            });
            Require(presenter is not null, "更多菜单没有打开");
            await LayoutAsync(presenter!);
            RequirePosterMenu(NativePanelContrast, inFrame: true, expectDetail: true);
            var anchor = Bounds(button, _root);
            var menu = Bounds(presenter!, _root);
            if (button.Name == "MoreActions")
                Require((menu.Top >= anchor.Bottom - 1 || menu.Bottom <= anchor.Top + 1)
                    && menu.Top >= -1 && menu.Left >= -1 && menu.Right <= _root.ActualWidth + 1
                    && menu.Bottom <= _root.ActualHeight + 1, $"详情菜单未在按钮上方或下方完整显示：{anchor} → {menu}");
            var horizontalGap = Math.Max(0, Math.Max(anchor.Left - menu.Right, menu.Left - anchor.Right));
            var verticalGap = Math.Max(0, Math.Max(anchor.Top - menu.Bottom, menu.Top - anchor.Bottom));
            // 允许平台翻到按钮上/下/左/右；一轴必须相邻，另一轴必须重叠，整卡定位的远偏不能通过。
            Require(horizontalGap <= 12 && verticalGap <= 12 && (horizontalGap == 0 || verticalGap == 0),
                $"菜单远离更多按钮：{screenshot}，button={anchor}，menu={menu}，gap={horizontalGap:0.#}/{verticalGap:0.#}");
            var menuPopup = VisualTreeHelper.GetOpenPopupsForXamlRoot(button.XamlRoot)
                .Single(popup => Descendants(popup.Child).Contains(presenter!));
            Require(menuPopup.IsLightDismissEnabled,
                "更多菜单失去了原生点外关闭");
            await Task.Delay(300);
            Require(menuPopup.IsOpen, "取屏前更多菜单已收起");
            await SaveProbeScreenAsync(screenshot, menuPopup);
            Require(menuPopup.IsOpen, "取屏期间订阅菜单已收起");
            RequirePosterMenu(NativePanelContrast, inFrame: true, expectDetail: true);
        }
        finally
        {
            // 仅收本次更多菜单；不关闭检查台或页面上无关的 Popup。
            try
            {
                foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(button.XamlRoot).ToArray())
                    if (!existingPopups.Contains(popup) && Descendants(popup.Child).OfType<MenuFlyoutPresenter>().Any())
                        popup.IsOpen = false;
            }
            finally { window.TopMost = topMost; }
        }
    }
}
