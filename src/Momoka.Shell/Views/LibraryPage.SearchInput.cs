using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Animation;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

public sealed partial class LibraryPage
{
    private SearchInputGuard? _searchInputGuard;
    private bool _searchResultRevealPending;
    private MotionPreferenceWatch? _recentSearchMotion;

    private void OnRecentSearchLoaded(object sender, RoutedEventArgs args)
    {
        if (_request?.IsSearch != true) return;
        _recentSearchMotion ??= new MotionPreferenceWatch(RecentSearchList, ApplyRecentSearchMotion);
        _recentSearchMotion.Start();
        ApplyRecentSearchMotion();
    }

    private void OnRecentSearchUnloaded(object sender, RoutedEventArgs args) => _recentSearchMotion?.Stop();

    private void ApplyRecentSearchMotion()
    {
        // 禁用时只覆盖本列表。重新开启后交还 ListView 原生样式，不改动共享的转场集合。
        if (_recentSearchMotion?.AnimationsEnabled == true)
            RecentSearchList.ClearValue(ItemsControl.ItemContainerTransitionsProperty);
        else
            RecentSearchList.ItemContainerTransitions = new TransitionCollection();
    }

    private void OnRemovingRecentSearch(object sender, RoutedEventArgs args)
    {
        // 没有转场时，WinUI 会在同步摘掉焦点行时将焦点退回搜索框。在按钮执行原命令前先交给邻行。
        if (_released || XamlRoot is null || RecentSearchList.ItemContainerTransitions.Count != 0
            || sender is not Button { Tag: RecentSearchRow row } || row.Card.Scope?.IsAvailable != true
            || RecentSearchList.ContainerFromItem(row) is not ListViewItem item
            || FocusManager.GetFocusedElement(XamlRoot) is not Control focused
            || !DescendantsOf(item).Contains(focused)) return;

        var index = RecentSearchList.IndexFromContainer(item);
        if (index < 0 || RecentSearchList.Items.Count < 2) return;
        var neighbor = index + 1 < RecentSearchList.Items.Count ? index + 1 : index - 1;
        if (RecentSearchList.ContainerFromIndex(neighbor) is ListViewItem target)
            target.Focus(focused.FocusState == FocusState.Keyboard ? FocusState.Keyboard : FocusState.Programmatic);
    }

    private void OnSearchInputGotFocus(object sender, RoutedEventArgs args)
    {
        if (_released) return;
        // 事件接到实际编辑框。模板重建后，下一次获得焦点会换到新的编辑框。
        // 退格与回车的输入法补偿和音乐库页共用 SearchInputGuard；这一页另接组字防抖与查询提交。
        (_searchInputGuard ??= new SearchInputGuard(CancelTyping, ApplySearchEdit,
            text => _ = SubmitSearchAsync(text))).Watch(args.OriginalSource);
    }

    private void DetachSearchTextBox()
    {
        _searchInputGuard?.Release();
        _searchInputGuard = null;
    }

    private void OnSearchSubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        // 原生查询与抬起补搜共用一次回车；这里返回 false 表示已经由另一边处理或仍在组字。
        if (_searchInputGuard?.TakeQuerySubmitted() == false) return;
        _ = SubmitSearchAsync(args.QueryText ?? sender.Text ?? string.Empty);
    }

    private void OnSearchTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput && args.CheckCurrent()
            && _searchInputGuard?.IsComposing != true) ApplySearchEdit(sender.Text);
    }

    private void ApplySearchEdit(string? text)
    {
        if (!string.Equals(text, ViewModel.SearchText, StringComparison.Ordinal))
            _ = SearchTypingAsync(text ?? string.Empty);
    }

    /// <summary>
    /// 用户提交关键词、切换分类或重试时才准备一次淡入。首次导航、后台刷新和分页都不主动入场。
    /// </summary>
    private void ArmSearchResultReveal(string text, bool changedCategoryOrRetry = false)
    {
        _searchResultRevealPending = _request is { IsSearch: true } request && SearchSource == 0
            && !string.IsNullOrWhiteSpace(text) && (changedCategoryOrRetry || ViewModel.SearchGroups.Count == 0
                || !string.Equals(request.SearchTerm, text.Trim(), StringComparison.Ordinal));
        HomeMotion.Stop(SearchGroupsScroll);
    }

    /// <summary>首批响应消费标记。空结果交给空态，错误交给提示条，都不在空白的分组区再播一次。</summary>
    private void RevealSearchResultsIfPending()
    {
        if (!_searchResultRevealPending) return;
        _searchResultRevealPending = false;
        if (_released || _request?.IsSearch != true || SearchSource != 0
            || SearchGroupsScroll.Visibility != Visibility.Visible
            || ViewModel.SearchGroups.Count == 0 && ViewModel.MatchingSubscriptions.Count == 0)
        {
            HomeMotion.Stop(SearchGroupsScroll);
            return;
        }

        HomeMotion.Reveal(SearchGroupsScroll, 0, 150, 6);
    }

    private void ResetSearchResultReveal()
    {
        _searchResultRevealPending = false;
        HomeMotion.Stop(SearchGroupsScroll);
    }
}
