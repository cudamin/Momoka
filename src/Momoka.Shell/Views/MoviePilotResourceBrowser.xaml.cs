using System.ComponentModel;
using System.Globalization;
using Microsoft.UI.Xaml.Data;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

public sealed partial class MoviePilotResourceBrowser : UserControl
{
    private readonly string _sortGroup = Guid.NewGuid().ToString("N");
    private string SortDirectionGroup => $"mp-resource-direction-{_sortGroup}";
    private string SortFieldGroup => $"mp-resource-field-{_sortGroup}";
    public MoviePilotResourceBrowserViewModel ViewModel { get; private set; } = new();
    private readonly List<MoviePilotResourceFacetPicker> _shortcuts = [];
    private readonly List<(double Width, double Height)> _shortcutSizes = [];
    private int _measuredTypography;

    public MoviePilotResourceBrowser()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            ViewModel.PropertyChanged += OnFilterChanged;
            ThemeHost.Changed += OnThemeChanged;
            OnThemeChanged(ThemeHost.Current);
            MeasureShortcuts();
        };
        Unloaded += (_, _) =>
        {
            ThemeHost.Changed -= OnThemeChanged;
            ViewModel.PropertyChanged -= OnFilterChanged;
        };
        // 与媒体库卡片墙一致，换列时用左上角的卡片定位，避免同排末项把视口带走。
        ResourceList.RegisterPropertyChangedCallback(ItemsView.ScrollViewProperty, static (sender, _) =>
        {
            if (((ItemsView)sender).ScrollView is { } scroll) scroll.HorizontalAnchorRatio = 0;
        });
    }

    private void OnBrowserSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (_shortcutSizes.Count == 0) MeasureShortcuts();
        else UpdateShortcuts();
    }

    private void OnShortcutSizeChanged(object sender, SizeChangedEventArgs args) => MeasureShortcuts();

    private void OnFilterChanged(object? sender, PropertyChangedEventArgs args)
    {
        // 九组候选全部同步后再测一次，避免依次移除或插入分组时关闭仍能容纳的下拉。
        if (args.PropertyName == nameof(ViewModel.CountText)) MeasureShortcuts();
    }

    private void MeasureShortcuts()
    {
        _shortcuts.Clear();
        _shortcutSizes.Clear();
        if (!IsLoaded || !ViewModel.HasResults || FilterToolbar.ActualWidth <= 0) return;
        // 为本批可能出现的最长计数和清除键留位。缩放窗口时复用这些尺寸，不在每帧创建文字控件。
        var space = new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity);
        ResetFilters.Measure(space);
        ResultCountBadge.Measure(space);
        var count = new TextBlock { Style = ResultCountLabel.Style, FontWeight = ResultCountLabel.FontWeight, Text = ViewModel.WidestFilteredCountText };
        count.Measure(space);
        var extra = Math.Max(0, count.DesiredSize.Width - ResultCountLabel.DesiredSize.Width);
        _shortcutSizes.Add((ResultCountBadge.DesiredSize.Width + extra, ResultCountBadge.DesiredSize.Height));
        _shortcutSizes.Add((SortOrder.DesiredSize.Width, SortOrder.DesiredSize.Height));
        var caption = new TextBlock { Style = (Style)Application.Current.Resources["EgCaptionStyle"] };
        foreach (var picker in FilterToolbar.Children.OfType<MoviePilotResourceFacetPicker>())
        {
            if (picker.Facet.Visibility != Visibility.Visible) continue;
            _shortcuts.Add(picker);
            _shortcutSizes.Add(picker.MeasureShortcut(space, caption));
        }
        _shortcutSizes.Add((FilterExpander.DesiredSize.Width, FilterExpander.DesiredSize.Height));
        _shortcutSizes.Add((ResetFilters.DesiredSize.Width, ResetFilters.DesiredSize.Height));
        UpdateShortcuts();
    }

    private void UpdateShortcuts()
    {
        var width = FilterToolbar.ActualWidth;
        if (width <= 0 || ActualHeight <= 0 || _shortcuts.Count == 0) return;
        var height = ActualHeight - (FilterHeader.ActualHeight - FilterToolbar.ActualHeight + FilterHeader.Margin.Bottom)
            - (SelectedFilters.MaxHeight + SelectedFilters.Margin.Bottom);
        var cardHeight = ((UniformGridLayout)ResourceList.Layout).MinItemHeight;
        var limit = MoviePilotResourceBrowserViewModel.ShortcutLimit(_shortcutSizes, width, height, FilterToolbar.Spacing, FilterToolbar.RowSpacing, cardHeight);
        for (var i = 0; i < _shortcuts.Count; i++)
            if (_shortcuts[i].SetCompact(i >= limit)) FilterExpander.Focus(FocusState.Keyboard);
    }

    internal void Attach(MoviePilotResourceBrowserViewModel viewModel)
    {
        ViewModel.PropertyChanged -= OnFilterChanged;
        ViewModel = viewModel;
        if (IsLoaded) ViewModel.PropertyChanged += OnFilterChanged;
        Bindings.Update();
        MeasureShortcuts();
    }

    private void OnThemeChanged(Momoka.Theming.UiTheme _)
    {
        // x:Bind 只在换批时重新求值。已加载或重新显示时，补算只改了字体的同一批结果。
        if (_measuredTypography == InterfaceTypography.Revision) return;
        ((UniformGridLayout)ResourceList.Layout).MinItemHeight = MeasureRowHeight(ViewModel.UnfilteredRows);
        UpdateShortcuts();
    }

    private double MeasureRowHeight(IReadOnlyList<MoviePilotResourceRow> rows)
    {
        _measuredTypography = InterfaceTypography.Revision;
        if (rows.Count == 0) return MoviePilotResourceBrowserViewModel.CompactCardHeight;
        // 复用实际主题字体。一次换批只量每种字样一次，避免逐字符猜测中英文宽度。
        var resources = Application.Current.Resources;
        var tag = InterfaceTypography.ForMeasurement((Style)Resources["EgPanelResourceTagTextStyle"]);
        var label = InterfaceTypography.ForMeasurement((Style)resources["EgCaptionStyle"]);
        var title = InterfaceTypography.ForMeasurement((Style)resources["EgSubheadStyle"], (FontFamily)resources["EgUiFontFamily"]);
        var body = InterfaceTypography.ForMeasurement((Style)resources["EgBodyStyle"]);
        var widths = new Dictionary<(string, bool), double>();
        return MoviePilotResourceBrowserViewModel.GridRowHeight(rows, (text, plain) =>
        {
            if (widths.TryGetValue((text, plain), out var width)) return width;
            var block = plain ? label : tag;
            block.Text = text;
            block.Measure(new Windows.Foundation.Size(MoviePilotResourceBrowserViewModel.TagLineWidth, double.PositiveInfinity));
            return widths[(text, plain)] = block.DesiredSize.Width;
        }, LineHeight(title), LineHeight(body), Math.Max(LineHeight(tag), LineHeight(label)));

        static double LineHeight(TextBlock block)
        {
            block.Text = "影Ag";
            block.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            return block.DesiredSize.Height;
        }
    }

    private static Visibility AscendingIconVisibility(bool descending) => descending ? Visibility.Collapsed : Visibility.Visible;
    private static Visibility DescendingIconVisibility(bool descending) => descending ? Visibility.Visible : Visibility.Collapsed;

    // 文字完整时沿用整卡操作提示。被复用的格子可能从一段省略文字直接换到另一段，不能缓存旧原文。
    private void OnCardTextTrimmedChanged(object sender, object args)
    {
        var block = (TextBlock)sender;
        if (!block.IsTextTrimmed) block.ClearValue(ToolTipService.ToolTipProperty);
        else block.SetBinding(ToolTipService.ToolTipProperty, new Binding
        {
            RelativeSource = new RelativeSource { Mode = RelativeSourceMode.Self },
            Path = new PropertyPath(nameof(TextBlock.Text))
        });
    }

    // 只在同一张卡收到「已加入下载」回执时强调一次。首屏回填、换卡、回收均直接呈现绑定的状态。
    private void OnDownloadStatusLoaded(object sender, RoutedEventArgs args)
    {
        var panel = (StackPanel)sender;
        var mark = (FontIcon)panel.Children[0];
        MoviePilotResourceRow? row = null;
        Bind(panel.DataContext as MoviePilotResourceRow);
        panel.DataContextChanged += OnContextChanged;
        panel.Unloaded += OnUnloaded;

        void Bind(MoviePilotResourceRow? next)
        {
            if (ReferenceEquals(next, row)) return;
            if (row is not null) row.PropertyChanged -= OnStateChanged;
            HomeMotion.Stop(mark);
            row = next;
            if (row is not null) row.PropertyChanged += OnStateChanged;
        }

        void OnContextChanged(FrameworkElement element, DataContextChangedEventArgs change) => Bind(change.NewValue as MoviePilotResourceRow);

        void OnStateChanged(object? source, PropertyChangedEventArgs change)
        {
            if (change.PropertyName != nameof(MoviePilotResourceRow.State) || !ReferenceEquals(source, row)) return;
            if (row?.State == MoviePilotDownloadState.Done) HomeMotion.Reveal(mark, 0, 180, 3);
            else HomeMotion.Stop(mark);
        }

        void OnUnloaded(object element, RoutedEventArgs e)
        {
            panel.Unloaded -= OnUnloaded;
            panel.DataContextChanged -= OnContextChanged;
            Bind(null);
        }
    }

    /// <summary>
    /// 点卡片（指针单击或键盘回车）：打开下载选择栏。卡片底栏的站点详情与「更多来源」按下去之后，
    /// <c>ItemContainer</c> 还会紧跟着报一次调用，那一次要丢掉，否则点详情会顺带弹出下载栏。
    /// 身份待核对、已加入下载或结果不明的行按钮不可执行，这一次点按什么也不做 —— 卡片说明里已经写清原因。
    /// </summary>
    private void OnResourceInvoked(ItemsView sender, ItemsViewItemInvokedEventArgs args)
    {
        if (args.InvokedItem is MoviePilotResourceRow row) InvokeRow(row);
    }

    /// <summary>卡片调用这一支；探针绕开真实指针时也走这里。</summary>
    internal bool InvokeRow(MoviePilotResourceRow row)
    {
        if (ConsumeActionInvoke(row)) return false;
        return OpenDownload(row);
    }

    /// <summary>卡片的下载入口；探针绕开真实指针时也走这一支。</summary>
    internal bool OpenDownload(MoviePilotResourceRow row)
    {
        if (!row.DownloadCommand.CanExecute(null)) return false;
        row.DownloadCommand.Execute(null);
        return true;
    }

    /// <summary>
    /// 卡片底栏那颗方钮与「更多来源」按下去之后，<c>ItemContainer</c> 紧跟着报上来的那一次「调用」
    /// 要丢掉。它会和按钮自己的动作同时发生，用户看到的就是「点了站点详情，下载栏自己弹出来」。
    /// 只认同一张卡、离按下的那一下很近；过了这一小段，点卡片还是正常的打开下载设置。
    /// </summary>
    private void OnOpenDetails(object sender, RoutedEventArgs e) => MarkCardAction(sender);

    private void MarkCardAction(object sender)
    {
        if (sender is Button { Tag: MoviePilotResourceRow row }) MarkCardAction(row);
    }

    /// <summary>按钮按下时留下的标记；探针复现同一时刻。</summary>
    internal void MarkCardAction(MoviePilotResourceRow row)
    {
        _lastActionRow = row;
        _lastActionAt = Environment.TickCount64;
    }

    private bool ConsumeActionInvoke(MoviePilotResourceRow row)
    {
        if (!ReferenceEquals(row, _lastActionRow)) return false;
        _lastActionRow = null;
        return Environment.TickCount64 - _lastActionAt < 400;
    }

    private MoviePilotResourceRow? _lastActionRow;
    private long _lastActionAt;

    /// <summary>探针：详情/更多来源按钮之后紧跟的同一张卡调用要被吞掉，之后正常点卡片仍然放行。</summary>
    internal bool ProbeActionInvokeGuard()
    {
        if (ViewModel.Rows.FirstOrDefault() is not { } row) return false;

        MarkCardAction(row);
        var suppressed = ConsumeActionInvoke(row);
        var later = ConsumeActionInvoke(row);
        _lastActionRow = null;
        return suppressed && !later;
    }

    private void OnSortMenuOpening(object sender, object e)
    {
        // 原生单选在模板初始化/组名落地时会重算；每次打开从当前 VM 读回，不与编译绑定抢选中状态。
        SortAscending.IsChecked = !ViewModel.SortDescending;
        SortDescending.IsChecked = ViewModel.SortDescending;
        foreach (var item in SortMenu.Items.OfType<RadioMenuFlyoutItem>().Where(item => item.Tag is string))
            item.IsChecked = item.Tag is string value && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index)
                && index == ViewModel.SortIndex;
    }

    private void OnSortDirectionClick(object sender, RoutedEventArgs e) => ViewModel.SortDescending = ReferenceEquals(sender, SortDescending);

    private void OnSortFieldClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: string value } && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index)
            && index >= 0 && index < MoviePilotResourceBrowserViewModel.SortLabels.Count)
            ViewModel.SortIndex = index;
    }

    internal void ClosePopups()
    {
        foreach (var facet in new[] { SiteFilter, SeasonFilter, WebSourceFilter, SubtitleFilter, PromotionFilter, VideoFilter, EditionFilter, ResolutionFilter, GroupFilter })
            facet.ClosePopup();
        AdvancedFilterDialog?.Hide();
        MoreSourcesDialog?.Hide();
        SortMenu.Hide();
    }

    /// <summary>当前打开的综合筛选弹窗；检查台用它取真实控件，关窗或换页时一并收掉。</summary>
    internal MoviePilotResourceFilterDialog? AdvancedFilterDialog { get; private set; }

    private void OnAdvancedFilters(object sender, RoutedEventArgs e) => OpenAdvancedFilters();

    /// <summary>
    /// 打开综合筛选弹窗（网页端「全部筛选」的对应物）。弹窗与结果共用同一份视图模型，
    /// 勾选即生效；点外面或关闭都只是收起，不改已经选中的条件。
    /// </summary>
    internal MoviePilotResourceFilterDialog OpenAdvancedFilters()
    {
        if (AdvancedFilterDialog is { } opened) return opened;
        var dialog = new MoviePilotResourceFilterDialog(ViewModel)
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme
        };
        AdvancedFilterDialog = dialog;
        dialog.Closed += (_, _) =>
        {
            if (ReferenceEquals(AdvancedFilterDialog, dialog)) AdvancedFilterDialog = null;
        };
        _ = dialog.ShowAsync();
        return dialog;
    }

    /// <summary>当前打开的「其他来源」弹窗；检查台用它取真实控件，关窗或换页时一并收掉。</summary>
    internal MoviePilotMoreSourcesDialog? MoreSourcesDialog { get; private set; }

    private void OnMoreSources(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: MoviePilotResourceRow row })
        {
            MarkCardAction(sender);
            OpenMoreSources(row);
        }
    }

    /// <summary>
    /// 打开卡片底栏的「更多来源」弹窗（网页端 TorrentMoreSourcesDialog 的对应物）。清单是这一组除卡片
    /// 自身之外的站点条目；点其中一行会先收起本层，再由那一行打开下载确认。
    /// </summary>
    internal MoviePilotMoreSourcesDialog? OpenMoreSources(MoviePilotResourceRow row)
    {
        if (row.More.Count == 0 || XamlRoot is null) return null;
        if (MoreSourcesDialog is { } opened) return opened;
        var dialog = new MoviePilotMoreSourcesDialog(row.More)
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme
        };
        MoreSourcesDialog = dialog;
        dialog.Closed += (_, _) =>
        {
            if (ReferenceEquals(MoreSourcesDialog, dialog)) MoreSourcesDialog = null;
        };
        _ = dialog.ShowAsync();
        return dialog;
    }
}
