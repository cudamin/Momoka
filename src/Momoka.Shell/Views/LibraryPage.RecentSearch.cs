using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Animation;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

public sealed partial class LibraryPage
{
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
}
