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
    private readonly List<ScrollViewer> _viewers = [];
    private readonly List<ScrollView> _views = [];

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
                    viewer.ViewChanged += OnViewerScrolled;
                    _viewers.Add(viewer);
                    break;
                case ScrollView view:
                    view.ViewChanged += OnViewScrolled;
                    _views.Add(view);
                    break;
            }
            if (ReferenceEquals(parent, root)) break;
        }
    }

    internal void Stop()
    {
        foreach (var viewer in _viewers) viewer.ViewChanged -= OnViewerScrolled;
        _viewers.Clear();
        foreach (var view in _views) view.ViewChanged -= OnViewScrolled;
        _views.Clear();
    }

    private void OnViewerScrolled(object? sender, ScrollViewerViewChangedEventArgs e) => scrolled();

    private void OnViewScrolled(ScrollView sender, object args) => scrolled();
}
