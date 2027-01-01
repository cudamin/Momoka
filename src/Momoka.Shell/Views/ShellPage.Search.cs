using Microsoft.UI.Xaml;

namespace Momoka.Shell.Views;

public sealed partial class ShellPage
{
    private bool CanHandleBrowsingShortcuts => IsEnabled && !_closing && !Starting
        && _services is not null && _settings is not null && _session?.IsSignedIn == true
        && !SignInVisible && Player.Visibility != Visibility.Visible && !MoviePilotSearch.IsOpen
        && (_musicPageOpen || Chrome.Visibility == Visibility.Visible && ContentHost.Visibility == Visibility.Visible);

    private LibraryPage? TitleSearchPage => ContentFrame.Content is LibraryPage page
        && page.SearchState.IsSearch ? page : null;

    // 只有指针和 Tab 主动到访才导航。切换账号时框架恢复焦点不能打开搜索页。
    private bool _titleSearchTabPending;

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
