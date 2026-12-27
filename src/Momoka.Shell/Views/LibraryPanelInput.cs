using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace Momoka.Shell.Views;

/// <summary>筛选和视图设置的命中、焦点跟随开关意图，退场中的可见画面不再接收输入。</summary>
internal sealed class LibraryPanelInput
{
    private readonly FrameworkElement _overlay;
    private readonly Button _entry;
    private readonly Button _close;
    private bool _open;
    private DependencyObject? _previous;
    private FocusState _focus;

    internal LibraryPanelInput(FrameworkElement overlay, Button entry, Button close)
    {
        _overlay = overlay;
        _entry = entry;
        _close = close;
        _overlay.GettingFocus += OnGettingFocus;
    }

    internal void Open()
    {
        if (_open) return;
        _open = true;
        _previous = Focused();
        _focus = _previous is Control { FocusState: FocusState.Keyboard } ? FocusState.Keyboard : FocusState.Programmatic;
        _overlay.IsHitTestVisible = true;
        _overlay.Visibility = Visibility.Visible;
        // 首次创建时关闭钮尚未入树。只等待本次加载，关闭和离页都要撤销这次聚焦。
        if (_close.IsLoaded) FocusClose();
        else _close.Loaded += OnLoaded;
    }

    internal bool Close(bool restore)
    {
        if (!_open) return false;
        _open = false;
        _previous = null;
        _close.Loaded -= OnLoaded;
        _overlay.IsHitTestVisible = false;
        if (restore && _entry.IsLoaded && _entry.IsEnabled && _entry.Visibility == Visibility.Visible
            && (Focused() is not { } current || Inside(current))) _entry.Focus(_focus);
        return true;
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        _close.Loaded -= OnLoaded;
        FocusClose();
    }

    private void FocusClose()
    {
        var previous = _previous;
        _previous = null;
        if (_open && _overlay.Visibility == Visibility.Visible
            && (Focused() is not { } current || ReferenceEquals(current, previous))) _close.Focus(_focus);
    }

    private DependencyObject? Focused() => _entry.XamlRoot is { } root
        ? FocusManager.GetFocusedElement(root) as DependencyObject : null;

    private bool Inside(DependencyObject node)
    {
        for (DependencyObject? current = node; current is not null; current = VisualTreeHelper.GetParent(current))
            if (ReferenceEquals(current, _overlay)) return true;
        return false;
    }

    private void OnGettingFocus(object sender, GettingFocusEventArgs args)
    {
        if (!_open) args.TryCancel();
    }
}
