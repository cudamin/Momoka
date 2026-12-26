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
        _revealViewSwitch = true;
        try { LibraryViewFocus.Apply(CardWall, SettingsOverlay.Visibility == Visibility.Visible, apply); }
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
        var settled = 0;
        double lastOffset = double.NaN;
        ItemContainer? restored = null;
        _switchRendering = (_, _) =>
        {
            if (_switchRendering is null || _switchVersion != version) return;
            if (!AnchorContinuationCurrent(version, navigation, query) || _scroll is not { } scroll
                || scroll.State == ScrollingInteractionState.Interaction || ++frame > 24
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
            if (index != requested || settled == 0 && frame is 8 or 16)
            {
                requested = index;
                settled = 0;
                BringItemIntoView(index);
                return;
            }
            if (scroll.State != ScrollingInteractionState.Idle || Find<ItemsRepeater>(CardWall) is not { } repeater
                || repeater.TryGetElement(index) is not ItemContainer { IsLoaded: true, ActualHeight: > 0 } item
                || repeater.GetElementIndex(item) != index)
            {
                settled = 0;
                return;
            }
            var y = item.TransformToVisual(scroll).TransformPoint(new()).Y;
            // 键盘焦点框可能在首行上方留出空隙。按实际首项核对，末屏和网格同一行允许就近落定。
            if (y < -1 || y >= scroll.ViewportHeight || !CardWall.TryGetItemIndex(0, 0, out var first)
                || first != index && y > 1 && scroll.VerticalOffset < scroll.ScrollableHeight - 1)
            {
                settled = 0;
                return;
            }
            // 模板刚换完的第一个空闲帧仍可能使用旧的虚拟化范围。交焦也会自动请求滚动，
            // 面板同步收起时尤其容易在下一轮布局把首行带走。
            settled = Math.Abs(lastOffset - scroll.VerticalOffset) < 1 ? settled + 1 : 1;
            lastOffset = scroll.VerticalOffset;
            if (settled < 2) return;
            if (SettingsOverlay.Visibility == Visibility.Collapsed && _settingsFocus is not null
                && ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot), LibrarySettingsButton))
            {
                restored = RestoreSettingsFocus();
                if (restored is not null)
                {
                    settled = 0;
                    return;
                }
            }
            StopViewSwitch();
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
