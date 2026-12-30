using Microsoft.UI.Xaml;

namespace Momoka.Shell.Views;

public sealed partial class ShellPage
{
    private bool CanHandleBrowsingShortcuts => IsEnabled && !_closing && !Starting
        && _services is not null && _settings is not null && _session?.IsSignedIn == true
        && !SignInVisible && !_musicPageOpen && Chrome.Visibility == Visibility.Visible
        && ContentHost.Visibility == Visibility.Visible && Player.Visibility != Visibility.Visible
        && !MoviePilotSearch.IsOpen;

    private LibraryPage? TitleSearchPage => ContentFrame.Content is LibraryPage page
        && page.SearchState.IsSearch ? page : null;

    /// <summary>
    /// 这一下 Tab 是不是正把焦点往标题搜索框里送。焦点落进来之前由
    /// <see cref="OnShellPreviewKeyDown"/> 记下，<see cref="OnTitleSearchGotFocus"/> 只认这一种键盘到访；
    /// 换账号、换媒体库时框架恢复的焦点没有这一步，不算用户激活。
    /// </summary>
    private bool _titleSearchTabPending;

    /// <summary>
    /// 点标题栏那颗搜索框：备好关联动画再进搜索页，框从标题栏移到内容区；搜索页开着时标题框收起
    /// （见 <see cref="SyncTitleSearch"/>），离开那一页再出现（2026-11-14 用户令）。
    /// <para>
    /// 只有用户自己按下指针（<see cref="OnTitleSearchPointerPressed"/>）、或按 Tab 把焦点走进来才算一次激活。
    /// 换账号时内容页和账号菜单会先被拆掉，框架收拢焦点会把这颗框当成下一站；那不是用户的意思，
    /// 不能把人带进搜索页（2026-11-28 用户报「主页标题栏切换媒体库/账号会自动进搜索页」）。
    /// </para>
    /// </summary>
    private void OnTitleSearchGotFocus(object sender, RoutedEventArgs args)
    {
        if (!_titleSearchTabPending) return;
        _titleSearchTabPending = false;
        ActivateTitleSearch();
    }

    private void ActivateTitleSearch()
    {
        if (TitleSearchPage is not null) return;
        TitleSearchTransition.Prepare(ContentFrame, TitleSearchBox);
        OpenSearch();
    }
}
