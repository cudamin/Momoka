namespace Momoka.Shell.Views;

/// <summary>保留左侧动作图标，用设置页同款白色 MP 标志标记订阅菜单项的右侧服务归属；文本仍是可访问的真实菜单 Text。</summary>
internal static class MoviePilotMenuBrand
{
    /// <summary>订阅列表与订阅详情的菜单统一沿用详情「更多」菜单的轻透系统亚克力、圆角与白边。</summary>
    internal static MenuFlyout CreateDetailMenu() => new()
    {
        MenuFlyoutPresenterStyle = (Style)Application.Current.Resources["EgDetailMenuPresenterStyle"],
    };

    internal static void Apply(MenuFlyoutItem item) =>
        item.Style = (Style)Application.Current.Resources["EgMoviePilotMenuItemStyle"];
}
