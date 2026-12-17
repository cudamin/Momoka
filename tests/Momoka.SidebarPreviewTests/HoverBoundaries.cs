namespace Microsoft.UI.Xaml.Controls
{
    public sealed class ScrollViewerViewChangedEventArgs : EventArgs;

    /// <summary>生产 PreviewScrollWatch 只订阅 ViewChanged；由夹具主动触发滚动事件。</summary>
    public class ScrollViewer : FrameworkElement
    {
        public event Action<object?, ScrollViewerViewChangedEventArgs>? ViewChanged;
        internal void RaiseViewChanged() => ViewChanged?.Invoke(this, new());
    }
}

namespace Microsoft.UI.Xaml.Media
{
    public static class VisualTreeHelper
    {
        public static DependencyObject? GetParent(DependencyObject node) => node.TreeParent;
    }
}
