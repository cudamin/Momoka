using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Momoka.Emby;
using Momoka.Shell.Presentation;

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
        // 更换模板会同步回收旧行。键盘仍在墙内时，先移到不参与回收的按钮，
        // 避免 ItemsView 在每一行回收时把焦点传给下一行。
        if (_settingsFocus is not null && SettingsOverlay.Visibility == Visibility.Visible
            && XamlRoot is { } root && FocusManager.GetFocusedElement(root) is DependencyObject current
            && Within(current, CardWall))
            LibrarySettingsButton.Focus(FocusState.Keyboard);
        // 即使焦点在面板内，ItemsView 也会在切模板时把焦点逐行传给即将回收的容器。
        // 只在同步换模板期间拦住这次移交。面板关闭、用户主动移焦和稍后的锚点恢复均不受影响。
        var guardFocus = SettingsOverlay.Visibility == Visibility.Visible;
        if (guardFocus) CardWall.GettingFocus += PreventRecycledFocus;
        _revealViewSwitch = true;
        try { apply(); }
        finally
        {
            _revealViewSwitch = false;
            if (guardFocus) CardWall.GettingFocus -= PreventRecycledFocus;
        }
        if (_released || ViewModel.View != next || !ViewModel.QueryCurrent(query)) return;

        if (SettingsOverlay.Visibility == Visibility.Visible) _restoreSettingsFocus = true;
        if (anchor is null) return;
        // 换模板时，回收池里还可能留有同一条目的旧容器。只按新布局中的索引定位，
        // 不用旧容器的 TransformToVisual 修正偏移。反向切换沿用尚未落定的目标。
        _pendingAnchor = anchor;
        _restoringAnchor = false;
        var version = _switchVersion = ++_anchorVersion;
        var navigation = _navigation;
        var position = new ViewSwitchAnchor();
        ItemContainer? restored = null;
        _switchRendering = (_, _) =>
        {
            if (_switchRendering is null || _switchVersion != version) return;
            if (!AnchorContinuationCurrent(version, navigation, query) || _scroll is not { } scroll
                || scroll.State == ScrollingInteractionState.Interaction || !position.NextFrame()
                || restored is not null && !ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot), restored))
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
            if (position.ShouldBringIntoView(index))
            {
                BringItemIntoView(index);
                return;
            }
            if (scroll.State != ScrollingInteractionState.Idle || Find<ItemsRepeater>(CardWall) is not { } repeater
                || repeater.TryGetElement(index) is not ItemContainer { IsLoaded: true, ActualHeight: > 0 } item
                || repeater.GetElementIndex(item) != index)
            {
                position.Invalidate();
                return;
            }
            var y = item.TransformToVisual(scroll).TransformPoint(new()).Y;
            if (y < -1 || y >= scroll.ViewportHeight || !CardWall.TryGetItemIndex(0, 0, out var first))
            {
                position.Invalidate();
                return;
            }
            if (!position.Settled(first, y, scroll.VerticalOffset, scroll.ScrollableHeight)) return;
            if (SettingsOverlay.Visibility == Visibility.Collapsed && _settingsFocus is not null
                && ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot), LibrarySettingsButton))
            {
                restored = RestoreSettingsFocus();
                if (restored is not null)
                {
                    position.Invalidate();
                    return;
                }
            }
            StopViewSwitch();
        };
        CompositionTarget.Rendering += _switchRendering;
    }

    private static void PreventRecycledFocus(UIElement sender, GettingFocusEventArgs args)
    {
        if (args.NewFocusedElement is ItemContainer) args.TryCancel();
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
        // 先从即将收起的面板移走焦点，避免 WinUI 自动选择换模板时临时实现的行并请求滚动。
        // 用户已移焦到其他控件时不再打断。
        if (!_released && _restoreSettingsFocus && _settingsFocus is not null && XamlRoot is { } root)
        {
            var current = FocusManager.GetFocusedElement(root) as DependencyObject;
            // 模板切换时框架也可能把焦点暂时还给已回收的旧容器，此时它已不在视觉树中。
            if (current is FrameworkElement { IsLoaded: true } element && !ReferenceEquals(element, LibrarySettingsButton)
                && !Within(element, SettingsOverlay) && !(element is ItemContainer row
                    && Find<ItemsRepeater>(CardWall)?.GetElementIndex(row) == -1))
                _settingsFocus = null;
            else
                LibrarySettingsButton.Focus(FocusState.Keyboard);
        }
        SettingsOverlay.Visibility = Visibility.Collapsed;
        if (!SwitchingView) RestoreSettingsFocus();
    }

    private static bool Within(DependencyObject node, DependencyObject ancestor)
    {
        for (DependencyObject? current = node; current is not null; current = VisualTreeHelper.GetParent(current))
            if (ReferenceEquals(current, ancestor)) return true;
        return false;
    }

    private ItemContainer? RestoreSettingsFocus()
    {
        var focus = _settingsFocus;
        _settingsFocus = null;
        if (!_restoreSettingsFocus || focus is not { } target || _released || !ViewModel.QueryCurrent(target.Query)) return null;
        var index = ViewModel.Cards.IndexOf(target.Card);
        return index >= 0 && Find<ItemsRepeater>(CardWall) is { } repeater
            && repeater.TryGetElement(index) is ItemContainer { IsLoaded: true } container && repeater.GetElementIndex(container) == index
            && container.Focus(FocusState.Keyboard) ? container : null;
    }
}
