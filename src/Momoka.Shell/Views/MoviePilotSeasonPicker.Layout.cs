using CommunityToolkit.WinUI.Controls;
using Momoka.Shell.Presentation;
using Momoka.Shell.ViewModels;
using Windows.System;

namespace Momoka.Shell.Views;

public sealed partial class MoviePilotSeasonPicker
{
    private void OnPickerSizeChanged(object sender, SizeChangedEventArgs args)
    {
        // ContentDialog 表面按内容定宽，正文先给出目标宽度，窄窗自然换行。
        // 2026-11-13 用户令「这个弹窗窗口缩小一点」：正文最多 540（原来 672），弹窗跟着收到 620 以内。
        var width = Math.Min(540, Math.Max(232, args.NewSize.Width - 72));
        PickerBody.Width = width;
        PickerTitleBar.Width = width;
        PickerScroll.MaxHeight = Math.Max(180, (XamlRoot?.Size.Height ?? 900) - 220);
    }

    private void OnPickerClosing(ContentDialog sender, ContentDialogClosingEventArgs args)
    {
        if (ViewModel.Submitting) args.Cancel = true;
    }

    private void OnDismissPicker(object sender, RoutedEventArgs args)
    {
        if (!ViewModel.Submitting) Hide();
    }

    private void OnToggleSeasonCard(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { Tag: MoviePilotMediaSeasonRow { Editable: true } row }) row.Selected = !row.Selected;
    }

    private void OnSeasonModeTapped(object sender, TappedRoutedEventArgs args)
    {
        if (sender is FrameworkElement { Tag: MoviePilotMediaSeasonRow { Editable: true } row }) row.MarkModePicked();
    }

    private void OnSeasonModeKeyDown(object sender, KeyRoutedEventArgs args)
    {
        // 只把用户输入记为显式选择，异步入库状态引起的 SelectedIndex 变化不算。
        if (args.Key is VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down or VirtualKey.Home or VirtualKey.End or VirtualKey.Space or VirtualKey.Enter
            && sender is Segmented { Tag: MoviePilotMediaSeasonRow { Editable: true } row }) row.MarkModePicked();
    }

    private void OnGroupRailChanged(object sender, ScrollViewerViewChangedEventArgs args)
    {
        if (!args.IsIntermediate) RefreshGroupArrows();
    }

    // 首次布局和异步装入剧集组都会改变量程。让 ScrollViewer 先完成这一轮布局。
    private void OnGroupRailSizeChanged(object sender, SizeChangedEventArgs args) =>
        DispatcherQueue.TryEnqueue(RefreshGroupArrows);

    private void RefreshGroupArrows()
    {
        var rail = EpisodeGroupRail;
        if (!rail.IsLoaded) return;
        var previous = PreviousEpisodeGroups;
        var next = NextEpisodeGroups;
        var canGoBack = rail.HorizontalOffset > EpisodeGroupPaging.Tolerance;
        var canGoForward = rail.ScrollableWidth - rail.HorizontalOffset > EpisodeGroupPaging.Tolerance;
        var show = canGoBack || canGoForward;
        // 两键成对占位，翻到首尾不挤动轨道。先转交焦点，再停用刚按过的键，
        // 避免框架自动聚焦列表中的第一张卡，把刚翻到的末组滚回去。
        if (show) previous.Visibility = next.Visibility = Visibility.Visible;
        if (canGoBack) previous.IsEnabled = true;
        if (canGoForward) next.IsEnabled = true;
        if (!canGoBack && previous.FocusState != FocusState.Unfocused)
            (canGoForward ? next : DismissSeasonPicker).Focus(previous.FocusState);
        if (!canGoForward && next.FocusState != FocusState.Unfocused)
            (canGoBack ? previous : DismissSeasonPicker).Focus(next.FocusState);
        if (!canGoBack) previous.IsEnabled = false;
        if (!canGoForward) next.IsEnabled = false;
        if (!show) previous.Visibility = next.Visibility = Visibility.Collapsed;
    }

    private void OnPreviousGroups(object sender, RoutedEventArgs args) => ScrollGroups(forward: false);
    private void OnNextGroups(object sender, RoutedEventArgs args) => ScrollGroups(forward: true);

    private void ScrollGroups(bool forward)
    {
        var rail = EpisodeGroupRail;
        var pitch = (double)Resources["EpisodeGroupCardWidth"] + ((StackLayout)PickerEpisodeGroups.Layout).Spacing;
        var target = EpisodeGroupPaging.Target(rail.HorizontalOffset, rail.ScrollableWidth, pitch, forward);
        rail.ChangeView(target, null, null, disableAnimation: !HomeMotion.AnimationsEnabled);
    }
}
