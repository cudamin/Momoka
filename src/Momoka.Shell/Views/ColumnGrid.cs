using Windows.Foundation;

namespace Momoka.Shell.Views;

/// <summary>
/// 固定列数、等宽列、逐行对齐的网格 —— Jellyfin 类型/标签等值浮层的双列复选框就是它。
/// <para>
/// 不用 WrapRow：那一支按每个孩子自己的宽度从左往右排，复选框宽度随文字长短参差，读起来不是两列；
/// 也不用 ListView 的 ItemsWrapGrid，因为浮层里不需要容器回收/选中态。这里按可用宽度均分两列，
/// 每行按本行最高孩子对齐，子项拉伸填满列宽。
/// </para>
/// </summary>
public sealed class ColumnGrid : Panel
{
    public static readonly DependencyProperty ColumnsProperty = DependencyProperty.Register(
        nameof(Columns), typeof(int), typeof(ColumnGrid), new PropertyMetadata(2, OnLayoutChanged));

    public static readonly DependencyProperty ColumnSpacingProperty = DependencyProperty.Register(
        nameof(ColumnSpacing), typeof(double), typeof(ColumnGrid), new PropertyMetadata(0d, OnLayoutChanged));

    public static readonly DependencyProperty RowSpacingProperty = DependencyProperty.Register(
        nameof(RowSpacing), typeof(double), typeof(ColumnGrid), new PropertyMetadata(0d, OnLayoutChanged));

    public int Columns
    {
        get => (int)GetValue(ColumnsProperty);
        set => SetValue(ColumnsProperty, value);
    }

    public double ColumnSpacing
    {
        get => (double)GetValue(ColumnSpacingProperty);
        set => SetValue(ColumnSpacingProperty, value);
    }

    public double RowSpacing
    {
        get => (double)GetValue(RowSpacingProperty);
        set => SetValue(RowSpacingProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var columns = Math.Max(1, Columns);
        var width = double.IsInfinity(availableSize.Width) ? 0 : Math.Max(0, availableSize.Width);
        var cell = double.IsInfinity(availableSize.Width)
            ? double.PositiveInfinity
            : Math.Max(0, (width - ColumnSpacing * (columns - 1)) / columns);

        double height = 0;
        var rowHeight = 0d;
        var column = 0;
        var rows = 0;
        foreach (var child in Children)
        {
            if (child.Visibility == Visibility.Collapsed) continue;
            child.Measure(new Size(cell, double.PositiveInfinity));
            rowHeight = Math.Max(rowHeight, child.DesiredSize.Height);
            column++;
            if (column == columns)
            {
                if (rows++ > 0) height += RowSpacing;
                height += rowHeight;
                rowHeight = 0;
                column = 0;
            }
        }
        if (column > 0)
        {
            if (rows > 0) height += RowSpacing;
            height += rowHeight;
        }
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var columns = Math.Max(1, Columns);
        var cell = Math.Max(0, (finalSize.Width - ColumnSpacing * (columns - 1)) / columns);
        var visible = Children.Where(child => child.Visibility != Visibility.Collapsed).ToList();

        double y = 0;
        for (var start = 0; start < visible.Count; start += columns)
        {
            var count = Math.Min(columns, visible.Count - start);
            var rowHeight = 0d;
            for (var index = 0; index < count; index++)
                rowHeight = Math.Max(rowHeight, visible[start + index].DesiredSize.Height);

            for (var index = 0; index < count; index++)
            {
                var child = visible[start + index];
                child.Arrange(new Rect(index * (cell + ColumnSpacing), y, cell, rowHeight));
            }

            y += rowHeight + RowSpacing;
        }

        return finalSize;
    }

    private static void OnLayoutChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e) =>
        ((ColumnGrid)sender).InvalidateMeasure();
}
