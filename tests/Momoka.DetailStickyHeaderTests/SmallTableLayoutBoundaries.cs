using Microsoft.UI.Xaml;
using Windows.Foundation;

namespace Microsoft.UI.Xaml.Controls;

public sealed class VirtualizingLayoutContext(IReadOnlyList<UIElement> children)
{
    public Rect VisibleRect { get; set; }
    public int RecommendedAnchorIndex { get; set; } = -1;
    public int ItemCount => children.Count;
    public object GetItemAt(int index) => new Momoka.Shell.Presentation.CardItem(children[index].DesiredSize.Width);
    public HashSet<int> Realized { get; } = [];
    public UIElement GetOrCreateElementAt(int index)
    {
        Realized.Add(index);
        return children[index];
    }
}

public abstract class VirtualizingLayout
{
    protected abstract Size MeasureOverride(VirtualizingLayoutContext context, Size availableSize);
    protected abstract Size ArrangeOverride(VirtualizingLayoutContext context, Size finalSize);
    internal Size Layout(VirtualizingLayoutContext context)
    {
        context.Realized.Clear();
        var measured = MeasureOverride(context, new(double.PositiveInfinity, 300));
        return ArrangeOverride(context, measured);
    }
}

public sealed class NonVirtualizingLayoutContext(IReadOnlyList<UIElement> children)
{
    public IReadOnlyList<UIElement> Children { get; } = children;
}

public abstract class NonVirtualizingLayout
{
    protected abstract Size MeasureOverride(NonVirtualizingLayoutContext context, Size availableSize);
    protected abstract Size ArrangeOverride(NonVirtualizingLayoutContext context, Size finalSize);
    internal Size MeasureForFixture(NonVirtualizingLayoutContext context, Size size) => MeasureOverride(context, size);
    internal Size ArrangeForFixture(NonVirtualizingLayoutContext context, Size size) => ArrangeOverride(context, size);
}
