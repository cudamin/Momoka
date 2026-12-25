using Microsoft.UI.Xaml.Controls;
using Momoka.Shell.Presentation;
using Windows.Foundation;

namespace Momoka.Shell.Views;

/// <summary>
/// 主页同排卡片等宽。纵向滚动只改变整排的位置，不应让横向布局反复拆建同一屏卡片。
/// 每条带独享一个布局，未到过时只量首卡，横翻时左右各多留一张。
/// </summary>
internal sealed partial class HomeShelfLayout : VirtualizingLayout
{
    internal double Spacing { get; init; }
    private int _first;
    private int _last;
    private int _anchor;
    private double _width;

    protected override Size MeasureOverride(VirtualizingLayoutContext context, Size availableSize)
    {
        var count = context.ItemCount;
        if (count == 0)
        {
            _first = _last = 0;
            return default;
        }

        _width = ((CardItem)context.GetItemAt(0)).CardWidth;
        var pitch = _width + Spacing;
        var viewport = context.VisibleRect;
        if (viewport.Width > 0 && double.IsFinite(viewport.Width) && viewport.Height > 0
            && viewport.Y < availableSize.Height && viewport.Y + viewport.Height > 0)
        {
            _first = Math.Max(0, (int)Math.Floor(viewport.X / pitch) - 1);
            _last = (int)Math.Ceiling((viewport.X + viewport.Width) / pitch);
        }
        _first = Math.Min(_first, count - 1);
        _last = Math.Clamp(_last, _first, count - 1);
        _anchor = context.RecommendedAnchorIndex;
        var constraint = new Size(_width, availableSize.Height);
        var height = 0d;
        for (var index = _first; index <= _last; index++) Measure(index);
        if (ExtraAnchor(count)) Measure(_anchor);
        return new Size(count * pitch - Spacing, height);

        void Measure(int index)
        {
            var card = context.GetOrCreateElementAt(index);
            card.Measure(constraint);
            height = Math.Max(height, card.DesiredSize.Height);
        }
    }

    protected override Size ArrangeOverride(VirtualizingLayoutContext context, Size finalSize)
    {
        var count = context.ItemCount;
        for (var index = _first; index <= _last && index < count; index++) Arrange(index);
        if (ExtraAnchor(count)) Arrange(_anchor);
        return finalSize;

        void Arrange(int index) => context.GetOrCreateElementAt(index).Arrange(
            new Rect(index * (_width + Spacing), 0, _width, finalSize.Height));
    }

    // 键盘定位可能点名一个远处的锚点，只为它追加一个卡位。
    private bool ExtraAnchor(int count) => _anchor >= 0 && _anchor < count && (_anchor < _first || _anchor > _last);
}
