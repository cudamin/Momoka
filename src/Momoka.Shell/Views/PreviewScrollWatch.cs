using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml.Controls;

namespace Momoka.Shell.Views;

/// <summary>
/// 盯住卡片所在的那几条滚动：悬停预览据此在内容一动时收起，常驻的悬停守卫也据此取消静止计时；
/// 卡片在横向货架里、货架又在页面的纵向滚动里，两条都要盯。媒体卡与订阅卡共用。
/// <para>
/// 主页、详情页与货架用的是 WinUI 3 的 <see cref="ScrollView"/>，媒体库的 <c>ItemsView</c>、
/// 列表与设置页用的是 <see cref="ScrollViewer"/>；只盯后者会漏掉主页和详情页的整页滚动，
/// 滚轮停下时封面照样弹出悬停。两种滚动面都要订阅。
/// </para>
/// </summary>
internal sealed class PreviewScrollWatch(FrameworkElement anchor, Action scrolled)
{
    private static readonly ConditionalWeakTable<FrameworkElement, Surface> Surfaces = new();
    private readonly List<FrameworkElement> _sources = [];

    private Action? _notify;
    private int _generation;

    // 预读行仍有完整布局，甚至可能落在固定页头下方。只对命中卡片矩形的点复核各级视口。
    internal bool ContainsPoint(UIElement content, Windows.Foundation.Point point)
    {
        foreach (var source in _sources)
        {
            if (source.ActualWidth <= 0 || source.ActualHeight <= 0
                || !PhysicalCursorHit.TryBounds(source, content, out var viewport) || !viewport.Contains(point))
                return false;
        }
        return true;
    }

    // 回收池偶尔给仍在屏上的模板发 Unloaded，也会让已移走的模板暂时保留 XamlRoot。
    // 只在生命周期交界处核实，不能让旧卡继续收到滚动并启动悬停计时。
    internal static bool IsConnected(FrameworkElement element)
    {
        if (element.XamlRoot is not { } root) return false;
        if (element.IsLoaded) return true;
        var content = root.Content;
        for (DependencyObject? node = element; node is not null; node = VisualTreeHelper.GetParent(node))
            if (ReferenceEquals(node, content)) return true;
        return false;
    }

    internal void Watch()
    {
        // 重用时内层货架可能没换，外层整页却已经换了。仅在挂接时核对，不在滚动回调里爬树。
        if (_sources.Count != 0)
        {
            if (SameSources()) return;
            Stop(); // 旧通知快照也必须失效，即使还有一条共用的滚动面。
        }
        var root = anchor.XamlRoot?.Content;
        if (ReferenceEquals(anchor, root)) return;
        for (var parent = VisualTreeHelper.GetParent(anchor); parent is not null; parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is ScrollViewer or ScrollView)
            {
                var source = (FrameworkElement)parent;
                Subscribe(source);
                _sources.Add(source);
            }
            if (ReferenceEquals(parent, root)) break;
        }
    }

    private bool SameSources()
    {
        var index = 0;
        var root = anchor.XamlRoot?.Content;
        if (ReferenceEquals(anchor, root)) return _sources.Count == 0;
        for (var parent = VisualTreeHelper.GetParent(anchor); parent is not null; parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is ScrollViewer or ScrollView)
            {
                if (index == _sources.Count || !ReferenceEquals(parent, _sources[index++])) return false;
            }
            if (ReferenceEquals(parent, root)) break;
        }
        return index == _sources.Count;
    }

    private void Subscribe(FrameworkElement source)
    {
        if (_notify is null)
        {
            // 其他卡可能在本轮通知中关闭预览、回收或重新挂接。旧委托快照不能碰新内容。
            var generation = _generation;
            _notify = () => { if (_generation == generation) scrolled(); };
        }
        Surfaces.GetValue(source, static element => new Surface(element)).Changed += _notify;
    }

    internal void Stop()
    {
        if (_notify is null) return;
        _generation++;
        foreach (var source in _sources) Unsubscribe(source);
        _sources.Clear();
        _notify = null;
    }

    private void Unsubscribe(FrameworkElement source)
    {
        if (Surfaces.TryGetValue(source, out var surface)) surface.Remove(source, _notify!);
    }

    // 一条滚动面只有一个原生订阅。委托在增删时更新，滚动路径不复制列表。
    private sealed class Surface
    {
        internal event Action? Changed;

        internal Surface(FrameworkElement source)
        {
            switch (source)
            {
                case ScrollViewer viewer: viewer.ViewChanged += OnViewerScrolled; break;
                case ScrollView view: view.ViewChanged += OnViewScrolled; break;
            }
        }

        internal void Remove(FrameworkElement source, Action listener)
        {
            Changed -= listener;
            if (Changed is not null) return;
            if (source is ScrollViewer viewer) viewer.ViewChanged -= OnViewerScrolled;
            else if (source is ScrollView view) view.ViewChanged -= OnViewScrolled;
            Surfaces.Remove(source);
        }

        private void OnViewerScrolled(object? sender, ScrollViewerViewChangedEventArgs e) => PhysicalCursorHit.NotifyScroll(Changed);

        private void OnViewScrolled(ScrollView sender, object args) => PhysicalCursorHit.NotifyScroll(Changed);
    }
}
