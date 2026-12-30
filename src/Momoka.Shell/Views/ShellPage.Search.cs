using Microsoft.UI.Xaml;

namespace Momoka.Shell.Views;

public sealed partial class ShellPage
{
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
        OpenSearch();
    }
}
