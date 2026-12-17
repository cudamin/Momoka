namespace Momoka.Shell.Views;

/// <summary>
/// 盯住卡片所在的那几条滚动：悬停预览据此在内容一动时收起，常驻的悬停守卫也据此取消静止计时；
/// 卡片在横向货架里、货架又在页面的纵向滚动里，两条都要盯。媒体卡与订阅卡共用。
/// </summary>
internal sealed class PreviewScrollWatch(FrameworkElement anchor, Action scrolled)
{
    private readonly List<ScrollViewer> _viewers = [];

    internal void Watch()
    {
        if (_viewers.Count > 0) return;
        for (var parent = VisualTreeHelper.GetParent(anchor); parent is not null; parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is not ScrollViewer viewer) continue;
            viewer.ViewChanged += OnScrolled;
            _viewers.Add(viewer);
        }
    }

    internal void Stop()
    {
        foreach (var viewer in _viewers) viewer.ViewChanged -= OnScrolled;
        _viewers.Clear();
    }

    private void OnScrolled(object? sender, ScrollViewerViewChangedEventArgs e) => scrolled();
}
