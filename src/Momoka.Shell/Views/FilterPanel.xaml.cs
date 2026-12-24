using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Momoka.Emby;
using Momoka.Shell.ViewModels;
using Windows.System;

namespace Momoka.Shell.Views;

/// <summary>
/// 筛选面板：网页端 <c>modules/filtermenu</c> 那一块。All of it is <see cref="FilterPanelViewModel"/>;
/// what is left here is the contract the library page holds it by.
/// <para>
/// Nothing in this file draws anything. The rows are built by the view model and drawn by the templates
/// in the markup, which is what the 332 lines this replaced were doing by hand — every <c>CheckBox</c>,
/// <c>Grid</c> and <c>Expander</c> constructed in code, pushed into a named <c>StackPanel</c>, and its
/// handlers attached and detached around every programmatic change.
/// </para>
/// </summary>
public sealed partial class FilterPanel : UserControl
{
    /// <summary>Jellyfin 值浮层的卡宽上限（原型 D2：420 宽、双列、8 列距）。</summary>
    internal const double CompactFlyoutWidth = 420;

    public FilterPanel()
    {
        // Constructed with the panel rather than handed over afterwards, so x:Bind never has a null root;
        // the same reason SignInPage gives.
        ViewModel = new FilterPanelViewModel();
        InitializeComponent();

        // Forwarded rather than re-exposed, so the page keeps subscribing to the panel it can see in its
        // own markup and gets the panel as the sender.
        ViewModel.Changed += (_, e) => Changed?.Invoke(this, e);
    }

    /// <summary>
    /// Something was ticked. The page reloads its grid and writes the selection down.
    /// </summary>
    public event EventHandler? Changed;

    /// <summary>The ✕ was pressed: the page takes the panel off the page.</summary>
    public event EventHandler? CloseRequested;

    internal FilterPanelViewModel ViewModel { get; }

    /// <inheritdoc cref="FilterPanelViewModel.Labels"/>
    internal IReadOnlyList<string> Labels => ViewModel.Labels;

    /// <inheritdoc cref="FilterPanelViewModel.RowLabels"/>
    internal IReadOnlyList<string> RowLabels => ViewModel.RowLabels;

    /// <summary>
    /// Whether every shape the view model built has a template to be drawn in, for the self-check. This is
    /// the one thing about this panel that no amount of correct view-model state would reveal: a
    /// <see cref="DataTemplateSelector"/> that returns null is legal and silent — see
    /// <see cref="FilterSectionTemplates"/>, which is a selector this codebase has already been caught by
    /// once — so the panel would come up empty with nothing anywhere saying why.
    /// </summary>
    internal bool EveryTemplateResolves =>
        Resources["EgFilterRows"] is FilterSectionTemplates templates
        && ViewModel.Rows.Count > 0
        && ViewModel.Rows.All(row => templates.SelectTemplate(row, this) is not null);

    /// <inheritdoc cref="FilterPanelViewModel.Open"/>
    internal void Open(
        ItemFilters selection,
        string? preset,
        Version? serverVersion,
        Func<string, CancellationToken, Task<IReadOnlyList<FilterValueOption>>> lookup,
        MediaServerKind serverKind = MediaServerKind.Emby,
        IReadOnlyList<EmbyFilterField>? fields = null)
    {
        FilterScroll.ChangeView(null, 0, null, disableAnimation: true);
        ViewModel.Open(selection, preset, serverVersion, lookup, serverKind, fields);
        ApplyLayout();
    }

    /// <summary>把紧凑版式写到页面级属性上；Emby 保持原 Padding、原清除链接与 30 高关闭钮。</summary>
    private void ApplyLayout()
    {
        var compact = ViewModel.Compact;
        FilterFooter.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        FilterClearButton.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        FilterScroll.Padding = compact ? new Thickness(24, 20, 24, 20) : new Thickness(32, 20, 32, 24);
        // 关闭钮在紧凑版式纳入键盘顺序并放大到 36×36 热区；Emby 保持原样。
        FilterCloseButton.IsTabStop = compact;
        if (compact)
        {
            FilterCloseButton.Width = 36;
            FilterCloseButton.Height = 36;
            FilterCloseButton.Padding = new Thickness(0);
        }
    }

    /// <summary>打开后把键盘焦点交给面板内第一颗控件；由 LibraryPage 在浮层可见后调用。</summary>
    internal void FocusInitial()
    {
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (Visibility == Visibility.Visible && IsLoaded) FilterCloseButton.Focus(FocusState.Programmatic);
        });
    }

    /// <inheritdoc cref="FilterPanelViewModel.Dismiss"/>
    internal void Dismiss() => ViewModel.Dismiss();

    private void OnCloseClicked(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);

    private void OnPanelKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Escape || e.Handled) return;
        e.Handled = HandleEscape();
    }

    /// <summary>Esc 的一手逻辑：焦点在下拉/浮层里时先让浮层自己收；否则请求页面关闭。真实 KeyDown 与探针共用。</summary>
    internal bool HandleEscape()
    {
        if (!IsLoaded || Visibility != Visibility.Visible || HasChildPopup()) return false;
        CloseRequested?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private bool HasChildPopup() => XamlRoot is { } root
        && VisualTreeHelper.GetOpenPopupsForXamlRoot(root).Any(popup => popup.IsOpen);

    /// <summary>
    /// The checkbox list under a 类型/家长评分/工作室/年份 row was opened. The row asks the server the first
    /// time this happens rather than when the panel opens: five lists nobody looked at is five requests
    /// nobody needed.
    /// </summary>
    private void OnValuesOpening(object sender, object e)
    {
        if (sender is not Flyout flyout) return;
        // Target is not populated yet on the first Opening; locate the trigger in this panel.
        var target = flyout.Target ?? FindValuesButton(this, flyout);
        if (target?.XamlRoot is null) return;
        var row = FindValuesRow(target);
        // The default presenter has its own maximum width and padding. Size the entire surface, not
        // an inner StackPanel, so its edges follow the field even after opening in a narrower window.
        var available = Math.Max(0, target.XamlRoot.Size.Width - 16);
        var width = row?.UsesGrid == true
            ? Math.Min(CompactFlyoutWidth, available)
            : Math.Min(target.ActualWidth, available);
        var style = new Style(typeof(FlyoutPresenter)) { BasedOn = (Style)Resources["EgFilterFlyoutStyle"] };
        style.Setters.Add(new Setter(WidthProperty, width));
        style.Setters.Add(new Setter(MaxWidthProperty, width));
        flyout.FlyoutPresenterStyle = style;
        if (flyout.Content is FrameworkElement content)
        {
            // Opening is too late to replace the first presenter's Style. Size the measured content
            // as well; the declarative presenter below removes the platform's 456-DIP maximum.
            content.Width = Math.Max(0, width - 10);
            content.MaxHeight = Math.Max(80, Math.Min(368, target.XamlRoot.Size.Height - 80));
            content.Tag = flyout;
        }
        if (row is not null) row.IsOpen = true;
    }

    private FilterValuesRow? FindValuesRow(FrameworkElement? target) =>
        target?.DataContext as FilterValuesRow
        ?? ViewModel.Rows.OfType<FilterValuesRow>().FirstOrDefault(row =>
            string.Equals(AutomationProperties.GetName(target), row.Label, StringComparison.Ordinal));

    private static Button? FindValuesButton(DependencyObject parent, Flyout flyout)
    {
        if (parent is Button button && ReferenceEquals(button.Flyout, flyout)) return button;
        for (var index = 0; index < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(parent); index++)
            if (FindValuesButton(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(parent, index), flyout) is { } found)
                return found;
        return null;
    }

    private void OnValuesSelectAll(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement element) return;
        // The footer belongs to the current popup; never find a row by index after panel rebuilding.
        for (DependencyObject? parent = element; parent is not null; parent = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(parent))
            if (parent is FrameworkElement { Tag: Flyout flyout })
            {
                var row = FindValuesRow(element) ?? FindValuesRow(flyout.Target as FrameworkElement);
                row?.SelectAll();
                flyout.Hide();
                if (row is not null) row.IsOpen = false;
                break;
            }
    }

    private void OnValuesClosed(object? sender, object e)
    {
        if (sender is Flyout flyout
            && FindValuesRow((flyout.Target ?? FindValuesButton(this, flyout)) as FrameworkElement) is { } row)
            row.IsOpen = false;
    }
}
