using Momoka.Emby;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Momoka.Theming;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task FilterValuesAsync()
    {
        var savedTheme = ThemeHost.Current.Id;
        var panel = new FilterPanel();
        var holder = new Border { Child = panel, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var layoutReads = new List<string>();
        var requestedSize = "初始化";
        Flyout? activeFlyout = null;
        Grid? activeSurface = null;
        FilterValuesRow? activeRow = null;
        void RecordFilterLayout(string stage, FrameworkElement element)
        {
            static string Geometry(FrameworkElement? value) => value is null ? "null"
                : $"{value.GetType().Name}/{value.Name}/{value.ActualWidth:0.###}x{value.ActualHeight:0.###}"
                    + $"/requested={value.Width:0.###}x{value.Height:0.###}/loaded={value.IsLoaded}"
                    + $"/visible={value.Visibility}/xamlRoot={value.XamlRoot is not null}";
            var popups = _root.XamlRoot is null ? 0 : VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot).Count;
            layoutReads.Add($"{requestedSize}/{stage}: element={Geometry(element)}, root={Geometry(_root)}, "
                + $"holder={Geometry(holder)}, surface={Geometry(activeSurface)}, "
                + $"flyout={activeFlyout?.IsOpen}, rowOpen={activeRow?.IsOpen}, popups={popups}");
        }
        async Task LayoutFilterAsync(string stage, FrameworkElement element)
        {
            RecordFilterLayout(stage + "开始", element);
            try { await LayoutAsync(element); }
            catch (TimeoutException error)
            {
                RecordFilterLayout(stage + "超时", element);
                throw new TimeoutException($"筛选探针布局阶段 {requestedSize}/{stage} 超时，实际读数见 filter-values-layout-observations.txt", error);
            }
            RecordFilterLayout(stage + "完成", element);
        }
        _root.Children.Add(holder);
        try
        {
            var selection = new ItemFilters();
            selection.Genres.Add("动画");
            var changes = 0;
            panel.Changed += (_, _) => changes++;
            var reads = 0;
            panel.Open(selection, "mixed", new Version(4, 10, 1), (_, _) =>
            {
                reads++;
                return Task.FromResult<IReadOnlyList<FilterValue>>(Enumerable.Range(1997, 30).Reverse().Select(value => FilterValue.Named(value.ToString())).ToArray());
            });
            foreach (var size in new[] { (Width: 1100, Height: 900), (Width: 760, Height: 700), (Width: 360, Height: 500) })
            {
                requestedSize = $"{size.Width}x{size.Height}";
                ResizeProbeClient(size.Width, size.Height);
                await LayoutFilterAsync("调整窗口后", _root);
                holder.Width = _root.ActualWidth - 48;
                holder.Height = _root.ActualHeight - 48;
                await LayoutFilterAsync("面板容器就绪", panel);
                if (size.Width == 1100)
                {
                    // Emby 仍走紧凑分支之外的原版式；Jellyfin 胶囊只能在 compact 行出现。
                    Require(panel.ViewModel.Rows.All(row => !row.Compact), "Emby 筛选面板出现了 Jellyfin 紧凑行");
                    var visiblePills = Descendants(panel).OfType<ToggleButton>()
                        .Count(item => item.Visibility == Visibility.Visible && item.ActualWidth > 0);
                    Require(visiblePills == 0, $"Emby 筛选面板出现了 {visiblePills} 个 Jellyfin 胶囊");
                }
                var row = panel.ViewModel.Rows.OfType<FilterValuesRow>().Single(value => value.Field.ListKey == EmbyFilterBy.Keys.Years);
                activeRow = row;
                var button = Descendants(panel).OfType<Button>().Single(value => ReferenceEquals(value.DataContext, row));
                button.StartBringIntoView();
                await LayoutFilterAsync("年份入口可见", panel);
                var flyout = (Flyout)button.Flyout;
                activeFlyout = flyout;
                flyout.ShowAt(button);
                try
                {
                    var surface = (Grid)flyout.Content;
                    activeSurface = surface;
                    await LayoutFilterAsync("展开表面", surface);
                    FlyoutPresenter? presenter = null;
                    // Content is wrapped by the platform template; locate the actual popup presenter.
                    for (DependencyObject? parent = surface; parent is not null; parent = VisualTreeHelper.GetParent(parent))
                        if (parent is FlyoutPresenter found) { presenter = found; break; }
                    Require(presenter is not null, "没有找到当前下拉表面");
                    Require(Math.Abs(presenter!.ActualWidth - button.ActualWidth) <= 2,
                        $"{size.Width}：下拉宽 {presenter.ActualWidth}，入口宽 {button.ActualWidth}，读取={reads}，Open={row.IsOpen}，样式setter={flyout.FlyoutPresenterStyle?.Setters.Count}");
                    var scroll = Descendants(surface).OfType<ScrollViewer>().Single(value => value.Name == "FilterValuesScroll");
                    var footer = Descendants(surface).OfType<HyperlinkButton>().Single();
                    // 多选值浮层与同一面板里 ComboBox 的展开面是同一支底；「全选」上方一根发丝线把它和值列表分开；
                    // 入口键的圆角与 ComboBox 同档。
                    Require(BrushColor(presenter.Background) == BrushColor((Brush)Application.Current.Resources["ComboBoxDropDownBackground"]),
                        "多选值浮层没有接 ComboBox 的展开面底（ComboBoxDropDownBackground）");
                    var footerRule = VisualTreeHelper.GetParent(footer) as Border;
                    Require(footerRule is not null && footerRule.BorderThickness == new Thickness(0, 1, 0, 0)
                        && BrushColor(footerRule.BorderBrush) == BrushColor((Brush)Application.Current.Resources["EgBorderBrush"]),
                        "「全选」上方没有发丝分隔线");
                    Require(button.CornerRadius == (CornerRadius)Application.Current.Resources["EgSearchCornerRadius"],
                        "可勾选下拉的圆角没有和 ComboBox 同档");
                    Require(Math.Abs(button.ActualHeight - row.ControlHeight) <= 0.1,
                        $"可勾选下拉的高度 {button.ActualHeight} 不是这一行统一的 {row.ControlHeight}");
                    var options = Descendants(surface).OfType<CheckBox>().ToArray();
                    await SaveProbeScreenAsync($"filter-values-{size.Width}-opened-screen.png", OpenMenuPopups());
                    Require(options.Length == 30 && options.All(value => value.ActualWidth > surface.ActualWidth - 24),
                        $"复选行没有填满弹层：数量{options.Length}，VM={row.Values.Count}，行宽{string.Join(',', options.Take(3).Select(value => value.ActualWidth))}，表面{surface.ActualWidth}");
                    Require(scroll.ScrollableHeight > 0 && footer.ActualHeight >= 32, "滚动区域或全选入口不可达");
                    var toggle = FrameworkElementAutomationPeer.CreatePeerForElement(options[0])?.GetPattern(PatternInterface.Toggle) as IToggleProvider;
                    Require(toggle is not null, "复选行没有 UIA Toggle 入口");
                    var before = changes;
                    toggle!.Toggle();
                    await LayoutFilterAsync("勾选后", surface);
                    Require(selection.Years.SequenceEqual(new[] { "2026" }) && changes == before + 1, "勾选没有单次写入当前年份");
                    await SaveProbeScreenAsync($"filter-values-{size.Width}-screen.png", OpenMenuPopups());
                    await ScrollProbeAsync(scroll, scroll.ScrollableHeight);
                    await LayoutFilterAsync("滚到底后", surface);
                    Require(scroll.VerticalOffset > 0 && footer.ActualHeight >= 32, "滚到底后全选消失");
                    if (size.Width == 1100)
                        foreach (var theme in UiThemes.All)
                        {
                            ThemeHost.Apply(theme.Id);
                            scroll.ChangeView(null, 0, null, disableAnimation: true);
                            var label = Descendants(options[0]).OfType<TextBlock>().Single(value => value.Text == "2026");
                            Require(label.VerticalAlignment == VerticalAlignment.Center && options[0].VerticalContentAlignment == VerticalAlignment.Center,
                                "年份文字和复选框没有垂直居中");
                            var rectangle = Descendants(options[0]).OfType<Microsoft.UI.Xaml.Shapes.Rectangle>().Single(value => value.Name == "NormalRectangle");
                            var boxBorder = VisualTreeHelper.GetParent(rectangle) as Border;
                            Require(BrushColor(rectangle.Fill) == ThemeHost.ToColor(theme.Colors.AccentSoft),
                                "勾选框的柔光底没有跟随当前主题：" + theme.Id);
                            Require(BrushColor(rectangle.Stroke) == ThemeHost.ToColor(theme.Colors.AccentMuted)
                                || (boxBorder is not null && BrushColor(boxBorder.BorderBrush) == ThemeHost.ToColor(theme.Colors.AccentMuted)),
                                "勾选框的强调描边没有跟随当前主题：" + theme.Id);
                            var glyph = Descendants(options[0]).OfType<FrameworkElement>().Single(element => element.Name == "CheckGlyph");
                            // 默认模板里的 CheckGlyph 是 AnimatedIcon（IconElement 子类），勾选态前景由视觉状态写入。
                            var glyphBrush = glyph is IconElement icon ? icon.Foreground : null;
                            Require(BrushColor(glyphBrush) == ThemeHost.ToColor(theme.Colors.Accent), "勾选框的勾没有用强调色：" + theme.Id);
                            Require(BrushColor(label.Foreground) == ThemeHost.ToColor(theme.Colors.Text), "年份文字没有保持正文颜色");
                            await LayoutFilterAsync("主题切换后", surface);
                            await SaveProbeScreenAsync($"filter-values-{theme.Id}-screen.png", OpenMenuPopups());
                        }
                    if (size.Width == 1100)
                    {
                        // 关闭透明效果：浮层接的是应用那支亚克力（ComboBoxDropDownBackground），ThemeHost 关透明时
                        // 就地把它切到回退实色；浮层必须跟着回退，不能停在半透明上。
                        var opaqueTheme = ThemeHost.Current;
                        var restoreTransparency = ThemeHost.TransparencyEnabled;
                        ThemeHost.Apply(opaqueTheme, transparencyEnabled: false);
                        await LayoutFilterAsync("关闭透明效果后", surface);
                        Require(presenter.Background is AcrylicBrush { AlwaysUseFallback: true } or SolidColorBrush,
                            "关闭透明效果后多选值浮层没有回退到实色");
                        await SaveProbeScreenAsync($"filter-values-{size.Width}-opaque-screen.png", OpenMenuPopups());
                        ThemeHost.Apply(opaqueTheme, restoreTransparency);
                        await LayoutFilterAsync("恢复透明效果后", surface);
                    }
                    var invoke = FrameworkElementAutomationPeer.CreatePeerForElement(footer)?.GetPattern(PatternInterface.Invoke) as IInvokeProvider;
                    Require(invoke is not null, "全选没有 UIA Invoke 入口");
                    invoke!.Invoke();
                    await LayoutFilterAsync("全选后", panel);
                    Require(selection.Years.Count == 0 && selection.Genres.SequenceEqual(new[] { "动画" }) && changes == before + 2,
                        "全选清掉其它字段或重复刷新");
                    Require(!row.IsOpen, "全选后列表没有关闭");
                    await UntilAsync(() => !VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot)
                        .Any(popup => ReferenceEquals(popup.Child, presenter)));
                }
                finally
                {
                    flyout.Hide();
                    RecordFilterLayout("弹层清理", panel);
                    activeFlyout = null;
                    activeSurface = null;
                    activeRow = null;
                }
            }
            Require(reads == 1, "重开列表重复请求");
        }
        finally
        {
            panel.Dismiss();
            _root.Children.Remove(holder);
            ThemeHost.Apply(savedTheme);
            await File.WriteAllLinesAsync(Path.Combine(_options.Paths.LogDirectory,
                "filter-values-layout-observations.txt"), layoutReads);
        }
    }
}
