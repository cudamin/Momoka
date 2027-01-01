using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace Momoka.Shell.Views;

/// <summary>媒体库布局和封面返回共用的只读视觉树查询，不实现或滚动容器。</summary>
internal static class LibraryVisualTree
{
    internal static IEnumerable<DependencyObject> DescendantsOf(DependencyObject node)
    {
        yield return node;
        var children = VisualTreeHelper.GetChildrenCount(node);
        for (var index = 0; index < children; index++)
            foreach (var child in DescendantsOf(VisualTreeHelper.GetChild(node, index))) yield return child;
    }

    internal static T? Find<T>(DependencyObject node, string? name = null) where T : FrameworkElement
    {
        if (node is T hit && (name is null || hit.Name == name)) return hit;
        var children = VisualTreeHelper.GetChildrenCount(node);
        for (var index = 0; index < children; index++)
            if (Find<T>(VisualTreeHelper.GetChild(node, index), name) is { } found) return found;
        return null;
    }
}
