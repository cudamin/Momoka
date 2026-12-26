namespace Microsoft.UI.Xaml.Controls
{
    public sealed class ScrollViewerViewChangedEventArgs : EventArgs;

    /// <summary>生产 PreviewScrollWatch 订阅两种滚动面的 ViewChanged；由夹具主动触发滚动事件。</summary>
    public class ScrollViewer : FrameworkElement
    {
        public event Action<object?, ScrollViewerViewChangedEventArgs>? ViewChanged;
        internal int Listeners => ViewChanged?.GetInvocationList().Length ?? 0;
        internal void RaiseViewChanged() => ViewChanged?.Invoke(this, new());
    }

    /// <summary>主页、详情页和货架实际使用的 ScrollView；生产代码按 TypedEventHandler&lt;ScrollView, object&gt; 处理。</summary>
    public class ScrollView : FrameworkElement
    {
        public event Action<ScrollView, object>? ViewChanged;
        internal int Listeners => ViewChanged?.GetInvocationList().Length ?? 0;
        internal void RaiseViewChanged() => ViewChanged?.Invoke(this, new object());
    }
}

namespace Microsoft.UI.Xaml.Media
{
    public static class VisualTreeHelper
    {
        public static IEnumerable<Popup> GetOpenPopupsForXamlRoot(XamlRoot root) => [];
        public sealed class Popup { public object? Child { get; init; } }
        public static DependencyObject? GetParent(DependencyObject node) => node.TreeParent;
    }
}

namespace Momoka.Shell.Views
{
    internal sealed class CardPreview;
}
