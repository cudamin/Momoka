using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;

namespace Momoka.Shell.Views;

/// <summary>随封面进出视口启停。动画只作用在内部图层，停播时 Storyboard 自动还原静态构图。</summary>
internal sealed class LibraryCoverMotion
{
    private readonly FrameworkElement _owner;
    private readonly Storyboard _storyboard;
    private readonly MotionPreferenceWatch _preferences;
    private XamlRoot? _root;
    private Rect _viewport;
    private bool _running;

    internal LibraryCoverMotion(FrameworkElement owner, Storyboard storyboard)
    {
        _owner = owner;
        _storyboard = storyboard;
        _preferences = new MotionPreferenceWatch(owner, Refresh);
        owner.Loaded += OnLoaded;
        owner.Unloaded += OnUnloaded;
        owner.SizeChanged += OnSizeChanged;
        owner.EffectiveViewportChanged += OnEffectiveViewportChanged;
    }

    private void OnLoaded(object sender, RoutedEventArgs args) => Refresh();

    private void OnSizeChanged(object sender, SizeChangedEventArgs args) => Refresh();

    private void OnEffectiveViewportChanged(FrameworkElement sender, EffectiveViewportChangedEventArgs args)
    {
        _viewport = args.EffectiveViewport;
        Refresh();
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        // 过滤回收池的迟到通知。保留自身的 Loaded，缓存页复用同一个封面时可以重新起动。
        if (_owner.XamlRoot is not null) return;
        _viewport = default;
        Refresh();
    }

    private void OnRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => Refresh();

    private void Refresh()
    {
        var intersects = _viewport.Width > 0 && _viewport.Height > 0
            && _owner.ActualWidth > 0 && _owner.ActualHeight > 0
            && _viewport.X < _owner.ActualWidth && _viewport.Y < _owner.ActualHeight
            && _viewport.Right > 0 && _viewport.Bottom > 0;
        var root = intersects ? _owner.XamlRoot : null;
        if (!ReferenceEquals(root, _root))
        {
            if (_root is not null) _root.Changed -= OnRootChanged;
            _root = root;
            if (_root is not null) _root.Changed += OnRootChanged;
        }

        if (root is not null && IsVisible(root)) _preferences.Start();
        else _preferences.Stop();
        var enabled = _preferences.AnimationsEnabled;
        if (_running == enabled) return;
        try
        {
            if (enabled) _storyboard.Begin();
            else _storyboard.Stop();
            _running = enabled;
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or ObjectDisposedException)
        {
            // 窗口关闭期间合成器可能已经断开，不能留下全局偏好监听。
            _running = false;
            _preferences.Stop();
        }
    }

    private bool IsVisible(XamlRoot root)
    {
        if (!root.IsHostVisible) return false;
        for (DependencyObject? current = _owner; current is not null; current = VisualTreeHelper.GetParent(current))
            if (current is UIElement { Visibility: Visibility.Collapsed }) return false;
        return true;
    }

    internal static void Animate(Storyboard board, DependencyObject target, string property,
        double from, double to, double seconds, bool reverse = true)
    {
        var animation = new DoubleAnimation
        {
            From = from,
            To = to,
            Duration = TimeSpan.FromSeconds(seconds),
            AutoReverse = reverse,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = reverse ? new SineEase { EasingMode = EasingMode.EaseInOut } : null
        };
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, property);
        board.Children.Add(animation);
    }
}
