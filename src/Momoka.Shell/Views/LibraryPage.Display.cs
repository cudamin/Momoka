using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Momoka.Emby;

namespace Momoka.Shell.Views;

public sealed partial class LibraryPage
{
    private (CardItem Card, CancellationToken Query)? _settingsFocus;
    private bool _restoreSettingsFocus;
    private EventHandler<object>? _switchRendering;
    private int _switchVersion;
    internal bool SwitchingView => _switchRendering is not null;

    private void ChangeView(LibraryView next, Action apply)
    {
        if (next == ViewModel.View)
        {
            apply();
            return;
        }

        var query = ViewModel.QueryToken;
        var anchor = _pendingAnchor ?? ReadScrollAnchor(forViewSwitch: true);
        StopViewSwitch();
        _revealViewSwitch = true;
        try { apply(); }
        finally { _revealViewSwitch = false; }
        if (_released || ViewModel.View != next || !ViewModel.QueryCurrent(query)) return;

        if (SettingsOverlay.Visibility == Visibility.Visible) _restoreSettingsFocus = true;
        if (anchor is null) return;
        // 换模板时，回收池里还可能留有同一条目的旧容器。只按新布局中的索引定位，
        // 不用旧容器的 TransformToVisual 修正偏移。反向切换沿用尚未落定的目标。
        _pendingAnchor = anchor;
        _restoringAnchor = false;
        var version = _switchVersion = ++_anchorVersion;
        var navigation = _navigation;
        var frame = 0;
        var requested = -1;
        _switchRendering = (_, _) =>
        {
            if (_switchRendering is null || _switchVersion != version) return;
            if (!AnchorContinuationCurrent(version, navigation, query) || _scroll is not { } scroll
                || scroll.State == ScrollingInteractionState.Interaction || ++frame > 16)
            {
                StopViewSwitch();
                return;
            }
            var index = ResolveAnchorIndex(anchor);
            if (index < 0)
            {
                StopViewSwitch();
                return;
            }
            if (index != requested || frame == 8)
            {
                requested = index;
                BringItemIntoView(index);
                return;
            }
            if (scroll.State != ScrollingInteractionState.Idle || Find<ItemsRepeater>(CardWall) is not { } repeater
                || repeater.TryGetElement(index) is not ItemContainer { IsLoaded: true, ActualHeight: > 0 } item) return;
            var y = item.TransformToVisual(scroll).TransformPoint(new()).Y;
            if (y < -1 || y >= scroll.ViewportHeight || y > 1 && scroll.VerticalOffset < scroll.ScrollableHeight - 1) return;
            StopViewSwitch();
            if (SettingsOverlay.Visibility == Visibility.Collapsed && ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot), LibrarySettingsButton))
                RestoreSettingsFocus();
        };
        CompositionTarget.Rendering += _switchRendering;
    }

    private void StopViewSwitch()
    {
        if (_switchRendering is null) return;
        CompositionTarget.Rendering -= _switchRendering;
        _switchRendering = null;
        if (_switchVersion == _anchorVersion) _pendingAnchor = null;
    }

    private void RememberSettingsFocus()
    {
        _settingsFocus = null;
        _restoreSettingsFocus = false;
        if (XamlRoot is null || FocusManager.GetFocusedElement(XamlRoot) is not Control { FocusState: FocusState.Keyboard } focused) return;
        var index = focused == LibrarySettingsButton ? CardWall.CurrentItemIndex : -1;
        if (Find<ItemsRepeater>(CardWall) is { } repeater)
            for (DependencyObject? node = focused; node is not null && node != CardWall; node = VisualTreeHelper.GetParent(node))
                if (node is ItemContainer container) { index = repeater.GetElementIndex(container); break; }
        if (index >= 0 && index < ViewModel.Cards.Count) _settingsFocus = (ViewModel.Cards[index], ViewModel.QueryToken);
    }

    private void FinishSettingsClose()
    {
        SettingsOverlay.Visibility = Visibility.Collapsed;
        // 关闭动画时，面板收起可能早于新行创建。暂回打开面板的按钮，用户已移焦则不再打断。
        if (!_released && SwitchingView && _restoreSettingsFocus && _settingsFocus is not null)
        {
            LibrarySettingsButton.Focus(FocusState.Keyboard);
            return;
        }
        RestoreSettingsFocus();
    }

    private void RestoreSettingsFocus()
    {
        var focus = _settingsFocus;
        _settingsFocus = null;
        if (!_restoreSettingsFocus || focus is not { } target || _released || !ViewModel.QueryCurrent(target.Query)) return;
        var index = ViewModel.Cards.IndexOf(target.Card);
        if (index >= 0 && Find<ItemsRepeater>(CardWall)?.TryGetElement(index) is ItemContainer { IsLoaded: true } container)
            container.Focus(FocusState.Keyboard);
    }
}
