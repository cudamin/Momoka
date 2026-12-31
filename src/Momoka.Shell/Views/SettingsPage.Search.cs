using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Momoka.Diagnostics;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

public sealed partial class SettingsPage
{
    private int _searchNavigationGeneration;
    private SettingsSearchResult? _pendingSearchNavigation;
    private string? _submittedSearchText;
    private bool? _searchFocusScrolling;
    internal SettingsSearchMarker SearchMarker { get; } = new();
    internal string SearchNavigationReading { get; private set; } = "尚未搜索";

    // 分类入场不能抢走搜索的目标位置；两个滚动请求只允许搜索这一份负责。
    private bool HasPendingSearchNavigation => _pendingSearchNavigation?.CategoryKey == ViewModel.SelectedCategory;

    // Gallery MainWindow.xaml.cs, CtrlF_Invoked, v2.9.3 / 14a4a1a2b8ddc527dc4a7d5f7e743d7c2bc97db7.
    // Cached settings windows also need activity ownership; returning to search cancels an older row-focus request.
    private void CtrlF_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (!_activity.IsCurrent(_activityToken) || !SettingsSearchBox.IsLoaded
            || SettingsSearchBox.Visibility != Visibility.Visible || !SettingsSearchBox.IsEnabled) return;
        if (SettingsSearchBox.XamlRoot is not { } root) return;
        for (var node = FocusManager.GetFocusedElement(root) as DependencyObject;
             node is not null; node = VisualTreeHelper.GetParent(node))
            if (node is ShortcutCaptureBox { IsCapturing: true }) return;
        if (!SettingsSearchBox.Focus(FocusState.Programmatic)) return;
        CancelSearchNavigation();
        args.Handled = true;
    }

    private void OnSettingsSearchFocus(object sender, RoutedEventArgs args) => CancelSearchNavigation();

    private void OnSettingsSearchChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        // 同一输入的延迟通知不撤销刚提交的建议。
        if (_submittedSearchText is not null && sender.Text != _submittedSearchText) CancelSearchNavigation();
    }

    private void CancelSearchNavigation()
    {
        ++_searchNavigationGeneration;
        _pendingSearchNavigation = null;
        _submittedSearchText = null;
        SearchMarker.Stop();
        RestoreSearchFocusScrolling();
    }

    private void OnShortcutSearchLoaded(object sender, RoutedEventArgs args)
    {
        ViewModel.EditedShortcutLeaving -= OnEditedShortcutLeaving;
        ViewModel.EditedShortcutLeaving += OnEditedShortcutLeaving;
    }

    private void OnShortcutSearchUnloaded(object sender, RoutedEventArgs args) =>
        ViewModel.EditedShortcutLeaving -= OnEditedShortcutLeaving;

    private void OnEditedShortcutLeaving(SettingRow row)
    {
        if (!_activity.IsCurrent(_activityToken) || ViewModel.SelectedCategory != "快捷键"
            || ShortcutSearchBox is not { IsLoaded: true, IsEnabled: true, Visibility: Visibility.Visible, XamlRoot: { } root }) return;
        // 录制框或其清除按钮才需交回焦点。冲突确认期间用户可能已经离开原行。
        for (var node = FocusManager.GetFocusedElement(root) as DependencyObject;
             node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is not ShortcutCaptureBox capture) continue;
            if (ReferenceEquals(capture.DataContext, row)) ShortcutSearchBox.Focus(FocusState.Keyboard);
            return;
        }
    }

    private void OnClearShortcutFilters(object sender, RoutedEventArgs args)
    {
        // 按钮清空后会折叠，先把键盘焦点还给输入框，避免跳回侧栏。
        ShortcutSearchBox.Focus(FocusState.Programmatic);
        ViewModel.ClearShortcutSearchCommand.Execute(null);
    }

    private void OnSettingsSearchSubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
        => SubmitSettingsSearch(sender, args.ChosenSuggestion as SettingsSearchResult);

    private void SubmitSettingsSearch(AutoSuggestBox sender, SettingsSearchResult? suggestion)
    {
        var result = suggestion ?? ViewModel.SettingsSearchResults.FirstOrDefault();
        if (result is not null) NavigateSettingsSearchResult(result);
        sender.IsSuggestionListOpen = false;
    }

    internal bool NavigateSettingsSearchResult(SettingsSearchResult result)
    {
        if (!_activity.IsCurrent(_activityToken) || !ViewModel.SelectSettingsSearchResult(result)) return false;
        CancelSearchNavigation();
        var generation = _searchNavigationGeneration;
        var activity = _activityToken;
        _pendingSearchNavigation = result.Section is not null && result.Row is not null ? result : null;
        SearchNavigationReading = $"代次{generation} 排队";
        if (_pendingSearchNavigation is null) return true;
        _submittedSearchText = SettingsSearchBox.Text;
        if (!DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => _ = PositionSearchResultAsync(result, generation, activity)))
            CancelSearchNavigation();
        return true;
    }

    private async Task PositionSearchResultAsync(SettingsSearchResult result, int generation, CancellationToken activity)
    {
        // 输入框可能比双向绑定先一步改变。旧定位不能在用户继续键入时把焦点送到设置行。
        bool IsCurrent() => generation == _searchNavigationGeneration && _activity.IsCurrent(activity)
            && SettingsSearchBox.Text == _submittedSearchText && ViewModel.SelectedCategory == result.CategoryKey
            && result.Section is { } section && result.Row is { } row && section.Rows.Contains(row);
        try
        {
            FrameworkElement? target = null;
            for (var attempt = 0; attempt < 120 && IsCurrent(); attempt++)
            {
                SettingsContent.UpdateLayout();
                var list = RowLists(SettingsSections).FirstOrDefault(list => ReferenceEquals(list.ItemsSource, result.Section!.Rows));
                if (list?.ContainerFromItem(result.Row) is FrameworkElement container)
                {
                    target = VisualTreeHelper.GetChildrenCount(container) > 0
                        ? VisualTreeHelper.GetChild(container, 0) as FrameworkElement ?? container : container;
                    if (target.ActualHeight > 0 && SettingsScroll.ActualHeight > 0
                        && SettingsScroll.ExtentHeight + 1 >= SettingsCardsContent.ActualHeight) break;
                    target = null;
                }
                await Task.Delay(16, activity);
            }
            if (!IsCurrent() || target is null) return;
            var top = target.TransformToVisual(SettingsCardsContent).TransformPoint(new Windows.Foundation.Point()).Y;
            var desired = Math.Clamp(top - SettingsScroll.ActualHeight * 0.2, 0, SettingsScroll.ScrollableHeight);
            SearchNavigationReading = $"代次{generation} top={top:0.0} 目标={desired:0.0} 范围={SettingsScroll.ExtentHeight:0.0}";
            var complete = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnChanged(object? sender, ScrollViewerViewChangedEventArgs args)
            {
                if (!args.IsIntermediate && Math.Abs(SettingsScroll.VerticalOffset - desired) < 1) complete.TrySetResult();
            }
            SettingsScroll.ViewChanged += OnChanged;
            try
            {
                var accepted = SettingsScroll.ChangeView(0, desired, null, disableAnimation: true);
                if (Math.Abs(SettingsScroll.VerticalOffset - desired) >= 1)
                {
                    if (!accepted) throw new InvalidOperationException("设置搜索滚动请求未受理");
                    await complete.Task.WaitAsync(TimeSpan.FromSeconds(2), activity);
                }
            }
            finally { SettingsScroll.ViewChanged -= OnChanged; }
            if (!IsCurrent()) return;
            SearchNavigationReading += $" 完成={SettingsScroll.VerticalOffset:0.0}";
            // 搜索已明确决定位置，聚焦只负责键盘可达，不让它再发第二份自动滚动。
            _searchFocusScrolling ??= SettingsScroll.BringIntoViewOnFocusChange;
            SettingsScroll.BringIntoViewOnFocusChange = false;
            FirstFocusable(target)?.Focus(FocusState.Programmatic);
            // 聚焦回调可能已触发另一次导航。只读设置也应能看到搜索落点。
            if (IsCurrent() && target.Visibility == Visibility.Visible) SearchMarker.Show(target);
            await Task.Delay(16, activity);
        }
        catch (OperationCanceledException) when (activity.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (IsCurrent()) Log.Warn(Category, "定位设置搜索结果失败", error);
        }
        finally
        {
            if (generation == _searchNavigationGeneration)
            {
                RestoreSearchFocusScrolling();
                _pendingSearchNavigation = null;
            }
        }
    }

    private void RestoreSearchFocusScrolling()
    {
        if (_searchFocusScrolling is not { } original) return;
        _searchFocusScrolling = null;
        SettingsScroll.BringIntoViewOnFocusChange = original;
    }

    private static Control? FirstFocusable(DependencyObject root)
    {
        if (root is FrameworkElement { Visibility: Visibility.Collapsed } or Control { IsEnabled: false }) return null;
        if (root is Control { IsTabStop: true } control) return control;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
            if (FirstFocusable(VisualTreeHelper.GetChild(root, index)) is { } child) return child;
        return null;
    }

    private static IEnumerable<ItemsControl> RowLists(DependencyObject root)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is ItemsControl { Name: "SettingsRowsList" } list) yield return list;
            else
                foreach (var descendant in RowLists(child)) yield return descendant;
        }
    }
}
