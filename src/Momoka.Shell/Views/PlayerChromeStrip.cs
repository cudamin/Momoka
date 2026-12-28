using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace Momoka.Shell.Views;

/// <summary>播放浮层淡出时只延后折叠。透明度仍由原有 XAML ScalarTransition 独占。</summary>
internal sealed class PlayerChromeStrip
{
    private readonly FrameworkElement _host;
    private readonly Control _fallback;
    private readonly Control[] _stops;
    private readonly bool[] _tabs;
    private readonly TimeProvider? _clock;
    private ViewDebounce? _exit;
    private bool? _active;

    internal PlayerChromeStrip(FrameworkElement host, Control fallback, Control[] stops, TimeProvider? clock = null)
    {
        _host = host;
        _fallback = fallback;
        _stops = stops;
        _tabs = new bool[stops.Length];
        _clock = clock;
        host.GettingFocus += (_, args) => { if (_active == false) args.TryCancel(); };
        host.Unloaded += (_, _) => { if (!host.IsLoaded && _exit is not null) Finish(); };
    }

    internal void Present(bool shown, int exitMilliseconds)
    {
        if (shown)
        {
            Cancel();
            if (_host.Visibility != Visibility.Visible) _host.Visibility = Visibility.Visible;
            AllowInput(true);
            return;
        }

        var delay = _active == true && _host.Visibility == Visibility.Visible;
        AllowInput(false);
        if (_active != false) return; // 归还焦点时可能已经同步唤出下一轮。
        if (exitMilliseconds <= 0 || !_host.IsLoaded || _host.XamlRoot is null)
        {
            Finish();
            return;
        }
        if (_exit is not null) return;
        if (!delay)
        {
            Finish();
            return;
        }
        var exit = _exit = new ViewDebounce(_host.DispatcherQueue, TimeSpan.FromMilliseconds(exitMilliseconds), Finish, _clock);
        try { exit.Restart(); }
        catch (Exception) when (ReferenceEquals(exit, _exit))
        {
            // 窗口已无法安排延时收尾，当场折叠，不能让透明层一直留在树中。
            Finish();
        }
    }

    internal void AllowInput(bool active)
    {
        if (_active == active) return;
        var restore = _active == false;
        _active = active;
        _host.IsHitTestVisible = active;
        for (var i = 0; i < _stops.Length; i++)
        {
            if (active)
            {
                if (restore) _stops[i].IsTabStop = _tabs[i];
            }
            else
            {
                _tabs[i] = _stops[i].IsTabStop;
                _stops[i].IsTabStop = false;
            }
        }
        if (!active && _host.XamlRoot is { } root && FocusManager.GetFocusedElement(root) is DependencyObject focused)
        {
            for (DependencyObject? item = focused; item is not null; item = VisualTreeHelper.GetParent(item))
            {
                if (!ReferenceEquals(item, _host)) continue;
                _fallback.Focus(FocusState.Programmatic);
                break;
            }
        }
    }

    internal void Finish()
    {
        Cancel();
        if (_active == false && _host.Visibility != Visibility.Collapsed) _host.Visibility = Visibility.Collapsed;
    }

    private void Cancel()
    {
        var exit = _exit;
        _exit = null;
        exit?.Stop();
    }
}
