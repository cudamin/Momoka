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
    private readonly List<ScrollViewer> _viewers = [];
    private readonly List<ScrollView> _views = [];

    private Action? _notify;
    private int _generation;

    internal void Watch()
    {
        // 还没挂进树时先找不到祖先，留给 Loaded 再试，不能把空订阅当成已接好。
        if (_viewers.Count > 0 || _views.Count > 0) return;
        // Content 上面还有窗口宿主的 ScrollViewer。它不滚动应用内容，却会把离树的卡片一直留在窗口上。
        var root = anchor.XamlRoot?.Content;
        if (ReferenceEquals(anchor, root)) return;
        for (var parent = VisualTreeHelper.GetParent(anchor); parent is not null; parent = VisualTreeHelper.GetParent(parent))
        {
            switch (parent)
            {
                case ScrollViewer viewer:
                    Subscribe(viewer);
                    _viewers.Add(viewer);
                    break;
                case ScrollView view:
                    Subscribe(view);
                    _views.Add(view);
                    break;
            }
            if (ReferenceEquals(parent, root)) break;
        }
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
        foreach (var viewer in _viewers) Unsubscribe(viewer);
        _viewers.Clear();
        foreach (var view in _views) Unsubscribe(view);
        _views.Clear();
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
            if (source is ScrollViewer viewer) viewer.ViewChanged += OnViewerScrolled;
            else if (source is ScrollView view) view.ViewChanged += OnViewScrolled;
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
