using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace Momoka.Shell.Views;

/// <summary>装饰循环共享的可见区。只在与视口相交时监听窗口和祖先，停用时连滚动通知也撤销。</summary>
internal sealed class MotionViewport
{
    private readonly FrameworkElement _owner;
    private readonly Action _changed;
    private readonly List<(UIElement Element, long Token)> _visibility = [];
    private XamlRoot? _root;
    private Rect _viewport;
    private bool _viewportKnown;
    private bool _active;

    internal MotionViewport(FrameworkElement owner, Action changed)
    {
        _owner = owner;
        _changed = changed;
    }

    internal bool IsVisible { get; private set; }

    internal void SetActive(bool active)
    {
        if (_active == active) return;
        _active = active;
        if (active)
        {
            _owner.Loaded += OnLoaded;
            _owner.Unloaded += OnUnloaded;
            _owner.SizeChanged += OnSizeChanged;
            _owner.EffectiveViewportChanged += OnViewportChanged;
        }
        else
        {
            _owner.Loaded -= OnLoaded;
            _owner.Unloaded -= OnUnloaded;
            _owner.SizeChanged -= OnSizeChanged;
            _owner.EffectiveViewportChanged -= OnViewportChanged;
            _viewport = default;
            _viewportKnown = false;
        }
        Refresh();
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        // 挂载或回收后重挂时旧宿主上的视口位置不可再用；在首个新视口事件到齐前按窗口范围判断。
        _viewportKnown = false;
        Refresh(remounted: true);
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        // 复用池可能先重挂再送达上一代的 Unloaded，此时没有下一次 Loaded 可以补救。
        if (_owner.XamlRoot is null)
        {
            _viewport = default;
            _viewportKnown = false;
        }
        Refresh(remounted: true);
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs args) => Refresh(resized: true);

    private void OnViewportChanged(FrameworkElement sender, EffectiveViewportChangedEventArgs args)
    {
        _viewport = args.EffectiveViewport;
        _viewportKnown = true;
        Refresh();
    }

    private void OnRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => RefreshVisibility();

    private void OnVisibilityChanged(DependencyObject sender, DependencyProperty property) => RefreshVisibility();

    private bool InViewport()
    {
        var viewport = _viewport;
        var width = _owner.ActualWidth;
        var height = _owner.ActualHeight;
        return viewport.Width > 0 && viewport.Height > 0 && width > 0 && height > 0
            && viewport.X < width && viewport.Y < height
            && viewport.X + viewport.Width > 0 && viewport.Y + viewport.Height > 0;
    }

    // 订阅晚于首次布局、或回收后在原处重挂时，EffectiveViewportChanged 未必会再来一次。
    // 视口未知期间用相对窗口的位置兜底：已经在树里且落进窗口的占位立即出光，真正的裁剪以视口事件为准。
    private bool InWindow(XamlRoot root)
    {
        try
        {
            var bounds = _owner.TransformToVisual(null).TransformBounds(new Rect(0, 0, _owner.ActualWidth, _owner.ActualHeight));
            var size = root.Size;
            return bounds.Width > 0 && bounds.Height > 0
                && bounds.X < size.Width && bounds.Y < size.Height
                && bounds.X + bounds.Width > 0 && bounds.Y + bounds.Height > 0;
        }
        catch (Exception error) when (error is COMException or InvalidOperationException or ArgumentException)
        {
            return false;
        }
    }

    private void Refresh(bool resized = false, bool remounted = false)
    {
        var root = _owner.XamlRoot;
        var intersects = _active && root is not null && _owner.ActualWidth > 0 && _owner.ActualHeight > 0
            && (_viewportKnown ? InViewport() : InWindow(root!));
        if (!intersects) root = null;
        // 回收后即便在同一窗口、同一位置也有可能换了父层。仅在挂载或换窗口时重绑，滚动不遍历祖先。
        var rebind = !ReferenceEquals(root, _root) || remounted && root is not null;
        if (!rebind && !resized) return;
        if (rebind)
        {
            if (_root is not null) _root.Changed -= OnRootChanged;
            foreach (var (element, token) in _visibility)
                element.UnregisterPropertyChangedCallback(UIElement.VisibilityProperty, token);
            _visibility.Clear();
            _root = root;
            if (_root is not null)
            {
                _root.Changed += OnRootChanged;
                // 收起祖先或还原窗口都未必带来新的 EffectiveViewportChanged。
                for (DependencyObject? current = _owner; current is not null; current = VisualTreeHelper.GetParent(current))
                    if (current is UIElement element)
                        _visibility.Add((element, element.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, OnVisibilityChanged)));
            }
        }
        RefreshVisibility(resized);
    }

    private void RefreshVisibility(bool resized = false)
    {
        var visible = _root is { IsHostVisible: true }
            && _visibility.TrueForAll(entry => entry.Element.Visibility == Visibility.Visible);
        if (IsVisible == visible && !(resized && visible)) return;
        IsVisible = visible;
        _changed();
    }
}
