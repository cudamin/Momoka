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

    // 只在用户主动到访时展开历史，切换账号后框架恢复焦点不展开。
    private bool _titleSearchTabPending;

    private void OnTitleSearchGotFocus(object sender, RoutedEventArgs args)
    {
        if (!_titleSearchTabPending) return;
        _titleSearchTabPending = false;
        if (args.OriginalSource is Microsoft.UI.Xaml.Controls.TextBox) ActivateTitleSearch();
    }

    private void ActivateTitleSearch()
    {
        if (CanHandleBrowsingShortcuts) _searchHistory?.Show();
    }
}
