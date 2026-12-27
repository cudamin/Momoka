using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Momoka.Emby;
using Momoka.Shell.Localization;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

/// <summary>
/// 表格视图的列头。对应 Emby 4.10.3.0 dashboard-ui <c>datagrid.js</c>：有 <c>column.sortBy</c> 的列头是一颗
/// 按钮（<c>title/aria-label = SortByValue(column.name)</c>，当前排序列带方向箭头），点同一列翻转方向，
/// 点别的列切到那一列并按它的默认方向（<c>listcontroller.js</c> 的 <c>setSortValue</c>）。
/// 列宽与行共用 <see cref="LibraryTableColumns.WidthOf"/>；不可排序列（类型/标签/工作室/标语/概要/集号）
/// 仍是纯文字。排序动作走 <see cref="LibraryViewModel.SortEntries"/> / <c>FlipSort</c> / <c>ChooseSort</c>，
/// 与排序菜单是同一条管线（字母筛选清理、记忆、重查都在 VM 里）。
/// </summary>
internal static class LibraryTableHeader
{
    public static void Build(Grid header, LibraryViewModel viewModel, Style textStyle)
    {
        header.ColumnDefinitions.Clear();
        header.Children.Clear();
        header.XYFocusKeyboardNavigation = Microsoft.UI.Xaml.Input.XYFocusKeyboardNavigationMode.Enabled;

        var fields = viewModel.Fields;
        foreach (var field in fields)
        {
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(LibraryTableColumns.WidthOf(field)) });
            var label = UiText.Translate(LibraryDisplayCatalog.LabelOf(field));
            FrameworkElement cell = LibrarySortCatalog.ColumnSortBy(field) is { } sortBy
                ? SortButton(field, label, sortBy, viewModel, textStyle)
                : new TextBlock { Text = label, Style = textStyle, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(cell, header.ColumnDefinitions.Count - 1);
            header.Children.Add(cell);
        }
    }

    private static Button SortButton(LibraryField field, string label, string sortBy, LibraryViewModel viewModel, Style textStyle)
    {
        var active = viewModel.SortKey == sortBy;
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        content.Children.Add(new TextBlock
        {
            Text = label,
            Style = textStyle,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        if (active)
        {
            content.Children.Add(new FontIcon
            {
                Glyph = viewModel.SortDescending ? "\uE70D" : "\uE70E",
                FontSize = 10,
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        var button = new Button
        {
            Content = content,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            MinHeight = 32,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        var tip = UiText.Format("排序方式：{0}", label);
        AutomationProperties.SetName(button, tip);
        ToolTipService.SetToolTip(button, tip);
        button.Click += (_, _) => Sort(field, label, sortBy, viewModel);
        return button;
    }

    private static void Sort(LibraryField field, string label, string sortBy, LibraryViewModel viewModel)
    {
        // 菜单里的那一项优先（标签与默认方向跟菜单一致）；音频编解码器只在列头有排序键，菜单没有，
        // 网页端也是这样（getSortMenuOptions 不收 AudioCodec），给它补一个同值的临时项。
        var option = viewModel.SortEntries().Select(entry => entry.Option)
            .FirstOrDefault(candidate => candidate.Value == sortBy)
            ?? new EmbySortOption { Label = label, Value = LibrarySortCatalog.ColumnSortBy(field) ?? sortBy };
        if (viewModel.SortKey == sortBy) viewModel.FlipSort(option);
        else viewModel.ChooseSort(option);
    }
}
