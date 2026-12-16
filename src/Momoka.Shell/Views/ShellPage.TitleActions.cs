namespace Momoka.Shell.Views;

public sealed partial class ShellPage
{
    /// <summary>
    /// 标题栏左上那一排的显隐（2026-11-11 用户令「左上角统一留主页、收藏（没有收藏时隐藏该按钮）、设置、
    /// 搜索、返回」）：主页与返回每一页都在，设置与搜索只在没有侧边栏的档里在这一排 —— 侧边栏模式里设置
    /// 让给栏的页脚，搜索 2026-11-13 起从栏里删除、只剩标题栏正中那颗框；收藏也让给栏里的「收藏」项，
    /// 同一页不出两个同样的入口。
    /// <para>
    /// 登录卡是唯一例外（2026-12-11 用户令）：卡在屏上时整排浏览入口收起，已登录的「添加账号／切换账号」
    /// 只留一颗大号返回，未登录时连它也不在。判据与显示同步，因此登录、取消添加和重新进入浏览时都不会
    /// 留下半截排面。
    /// </para>
    /// <para>
    /// 收藏的判据是**内容**而不是能力：有收藏才露面。纯 Plex 这类没有收藏能力的来源永远查不到收藏，因此
    /// 自然收起；退出登录时收藏模型会归零（<c>FavoritesViewModel.Clear</c>），也不会留下半截状态。收放之外
    /// 返回与前进在沉浸浏览态保留，走不动时禁用；启停归 <see cref="ApplyChrome"/>。
    /// </para>
    /// </summary>
    private void SyncTitleActions()
    {
        // 登录卡在屏上时左上角没有浏览入口（2026-12-11 用户令「登录页面左上角不要显示设置按钮和搜索按钮还有
        // 主页按钮」）：主页、收藏、设置、搜索一起收起 —— 卡还没登录时它们后面都没有可去的地方。已登录时
        // 这张卡是从账号菜单的「添加账号…」或切换离线账号进来的，左上角换成一颗大号返回，按一下把原来的
        // 浏览界面换回来；未登录时连返回也不留。
        var signIn = SignInVisible;
        var signedIn = _session?.IsSignedIn == true;
        var returnVisibility = signIn && signedIn ? Visibility.Visible : Visibility.Collapsed;
        if (SignInReturnButton.Visibility != returnVisibility) SignInReturnButton.Visibility = returnVisibility;

        var favorites = !signIn && signedIn && Favorites.HasItems && !SidebarShown;
        var visibility = favorites ? Visibility.Visible : Visibility.Collapsed;
        if (FavoritesButton.Visibility != visibility) FavoritesButton.Visibility = visibility;

        // 前进仅在沉浸浏览态出现，主页也保留：从媒体库退回主页之后仍能补回刚才那一步。
        // 商店登录/播放时 SidebarShown 也可能为 false，不能用它代替显示模式。
        // 音乐播放详情页上隐藏返回与前进，左上角改为展示主页按钮（见 SyncSidebar）。
        var forward = !_sidebarMode && !_sidebarPlaying && !_musicPageOpen && ContentHost.Visibility == Visibility.Visible;
        ForwardButton.Visibility = forward ? Visibility.Visible : Visibility.Collapsed;
        ForwardButton.Margin = new Thickness(0);
        BackButton.Visibility = !_musicPageOpen && ContentHost.Visibility == Visibility.Visible
            ? _sidebarMode ? BackVisibilityFor(_current) : Visibility.Visible
            : Visibility.Collapsed;

        // 用户指定还原v0.2.5（2ff1224）：沉浸主页/收藏/设置/搜索/返回/前进，42×32托盘、26路径。
        // 移动同一个原生控件，保持事件、自动化身份和默认Tab次序；商店保留返回/折叠布局。
        MoveTitleAction(SignInReturnButton, 0);
        if (_sidebarMode)
        {
            MoveTitleAction(BackButton, 0);
            MoveTitleAction(ForwardButton, 1);
        }
        else
        {
            MoveTitleAction(ForwardButton, TitleActions.Children.Count - 1);
            MoveTitleAction(BackButton, TitleActions.Children.Count - 2);
        }
        foreach (var button in new[] { HomeButton, FavoritesButton, SettingsButton, SearchButton, BackButton, ForwardButton })
        {
            button.Width = _sidebarMode ? 40 : 42;
            button.Height = _sidebarMode ? 40 : 32;
            if (button.Content is not Viewbox box) continue;
            var size = !_sidebarMode ? 26
                : button == BackButton || button == ForwardButton || (_musicPageOpen && button == HomeButton) ? 20 : 28;
            box.Width = size;
            box.Height = size;
        }

        // 大号返回不跟旁边那一排换档：56×40 的托盘、32 的字形，两种模式都是这一档，
        // 也是登录卡上唯一的一颗（2026-12-11）。
        SignInReturnButton.Width = 56;
        SignInReturnButton.Height = 40;
        if (SignInReturnButton.Content is Viewbox signInGlyph)
        {
            signInGlyph.Width = 32;
            signInGlyph.Height = 32;
        }

        void MoveTitleAction(Button button, int target)
        {
            var index = TitleActions.Children.IndexOf(button);
            if (index != target) TitleActions.Children.Move((uint)index, (uint)target);
        }
    }
}
