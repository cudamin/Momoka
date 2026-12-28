using Momoka.Emby;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Momoka.Theming;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task FilterValuesAsync()
    {
        var restoreTheme = ThemeHost.Capture();
        var savedTransparency = ThemeHost.TransparencyEnabled;
        var panel = new FilterPanel();
        ThemeHost.Register(panel);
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
            var focus = FocusManager.GetFocusedElement(_root.XamlRoot) as FrameworkElement;
            layoutReads.Add($"{requestedSize}/{stage}: theme={ThemeHost.Current.Id}/{panel.ActualTheme}, focus={focus?.GetType().Name}/{focus?.Name}, "
                + $"element={Geometry(element)}, root={Geometry(_root)}, "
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
                try
                {
                    var surface = (Grid)flyout.Content;
                    activeSurface = surface;
                    async Task<(Popup, ScrollViewer, HyperlinkButton, CheckBox[])> OpenValuesAsync()
                    {
                        // 旧 Popup 已退出才重开。UIA Invoke 不负责转移焦点，先让当前入口真正接手。
                        await UntilAsync(() => !surface.IsLoaded && !flyout.IsOpen && !row.IsOpen && button.IsLoaded
                            && button.ActualTheme == (ThemeHost.Current.IsDark ? ElementTheme.Dark : ElementTheme.Light));
                        Require(button.Focus(FocusState.Programmatic), "年份入口未能接收焦点");
                        await WaitForDiagnosticsFrameAsync();
                        Require(ReferenceEquals(FocusManager.GetFocusedElement(_root.XamlRoot), button), "打开年份列表前焦点已离开入口");
                        Invoke(button);
                        await UntilAsync(() => flyout.IsOpen && row.IsOpen && surface.IsLoaded);
                        await LayoutFilterAsync("展开表面", surface);
                        Require(flyout.IsOpen && row.IsOpen && surface.IsLoaded && surface.ActualHeight > 0,
                            $"{size.Width}/{ThemeHost.Current.Id} 年份列表在展开布局期间关闭，见 filter-values-layout-observations.txt");
                        var popup = PopupContaining(surface).Single();
                        var presenter = Descendants(popup.Child).OfType<FlyoutPresenter>().Single();
                        Require(Math.Abs(presenter.ActualWidth - button.ActualWidth) <= 2,
                            $"{size.Width}：下拉宽 {presenter.ActualWidth}，入口宽 {button.ActualWidth}，读取={reads}，Open={row.IsOpen}，样式setter={flyout.FlyoutPresenterStyle?.Setters.Count}");
                        var list = Descendants(surface).OfType<ScrollViewer>().Single(value => value.Name == "FilterValuesScroll");
                        RequireBodyLane(list);
                        var all = Descendants(surface).OfType<HyperlinkButton>().Single();
                        // 多选值浮层与同一面板里 ComboBox 的展开面是同一支底；「全选」上方一根发丝线把它和值列表分开；
                        // 入口键的圆角与 ComboBox 同档。
                        Require(BrushColor(presenter.Background) == BrushColor((Brush)Application.Current.Resources["ComboBoxDropDownBackground"]),
                            "多选值浮层没有接 ComboBox 的展开面底（ComboBoxDropDownBackground）");
                        var allRule = VisualTreeHelper.GetParent(all) as Border;
                        Require(allRule is not null && allRule.BorderThickness == new Thickness(0, 1, 0, 0)
                            && BrushColor(allRule.BorderBrush) == BrushColor((Brush)Application.Current.Resources["EgBorderBrush"]),
                            "「全选」上方没有发丝分隔线");
                        Require(button.CornerRadius == (CornerRadius)Application.Current.Resources["EgSearchCornerRadius"],
                            "可勾选下拉的圆角没有和 ComboBox 同档");
                        Require(Math.Abs(button.ActualHeight - row.ControlHeight) <= 0.1,
                            $"可勾选下拉的高度 {button.ActualHeight} 不是这一行统一的 {row.ControlHeight}");
                        var boxes = Descendants(surface).OfType<CheckBox>().ToArray();
                        Require(boxes.Length == 30 && boxes.All(value => value.ActualWidth > surface.ActualWidth - 24),
                            $"复选行没有填满弹层：数量{boxes.Length}，VM={row.Values.Count}，行宽{string.Join(',', boxes.Take(3).Select(value => value.ActualWidth))}，表面{surface.ActualWidth}");
                        Require(list.ScrollableHeight > 0 && all.ActualHeight >= 32, "滚动区域或全选入口不可达");
                        return (popup, list, all, boxes);
                    }
                    var (popup, scroll, footer, options) = await OpenValuesAsync();
                    async Task CaptureValuesAsync(string name)
                    {
                        void CheckOpen(string stage)
                        {
                            RecordFilterLayout(name + stage, surface);
                            Require(flyout.IsOpen && row.IsOpen && surface.IsLoaded && surface.ActualHeight > 0
                                && ReferenceEquals(popup, PopupContaining(surface).Single()), name + stage + "年份列表已关闭或换层");
                        }
                        CheckOpen("截图前");
                        await SaveProbeScreenAsync(name, popup);
                        CheckOpen("截图后");
                    }
                    await CaptureValuesAsync($"filter-values-{size.Width}-opened-screen.png");
                    var toggle = FrameworkElementAutomationPeer.CreatePeerForElement(options[0])?.GetPattern(PatternInterface.Toggle) as IToggleProvider;
                    Require(toggle is not null, "复选行没有 UIA Toggle 入口");
                    var before = changes;
                    toggle!.Toggle();
                    await LayoutFilterAsync("勾选后", surface);
                    Require(selection.Years.SequenceEqual(new[] { "2026" }) && changes == before + 1, "勾选没有单次写入当前年份");
                    await CaptureValuesAsync($"filter-values-{size.Width}-screen.png");
                    await ScrollProbeAsync(scroll, scroll.ScrollableHeight);
                    await LayoutFilterAsync("滚到底后", surface);
                    Require(scroll.VerticalOffset > 0 && footer.ActualHeight >= 32, "滚到底后全选消失");
                    if (size.Width == 1100)
                        foreach (var theme in UiThemes.All)
                        {
                            // 换肤可能会重建原生弹层，逐次由年份按钮重开并取当次的模板和选项。
                            flyout.Hide();
                            await UntilAsync(() => !flyout.IsOpen && !row.IsOpen && !popup.IsOpen);
                            ThemeHost.Apply(theme.Id);
                            await LayoutFilterAsync("主题切换后", panel);
                            (popup, scroll, footer, options) = await OpenValuesAsync();
                            scroll.ChangeView(null, 0, null, disableAnimation: true);
                            await LayoutFilterAsync("年份回顶后", surface);
                            Require(scroll.VerticalOffset < 1 && options[0].IsChecked == true
                                && reads == 1 && changes == before + 1, "换肤重开丢失勾选、重复刷新或未回到顶部：" + theme.Id);
                            var label = Descendants(options[0]).OfType<TextBlock>().Single(value => value.Text == "2026");
                            Require(label.VerticalAlignment == VerticalAlignment.Center && options[0].VerticalContentAlignment == VerticalAlignment.Center,
                                "年份文字和复选框没有垂直居中");
                            await LayoutFilterAsync("主题切换后", surface);
                            Require(options[0].IsChecked == true, "切换主题后选中年份丢失");
                            RequirePanelCheck(options[0], NativePanelContrast);
                            Require(BrushColor(label.Foreground) == BrushColor(PanelToken<Brush>("EgTextBrush")), "年份文字没有保持正文颜色");
                            await CaptureValuesAsync($"filter-values-{theme.Id}-screen.png");
                        }
                    if (size.Width == 1100)
                    {
                        // 关闭透明效果：浮层接的是应用那支亚克力（ComboBoxDropDownBackground），ThemeHost 关透明时
                        // 就地把它切到回退实色；浮层必须跟着回退，不能停在半透明上。
                        var opaqueTheme = ThemeHost.Current;
                        var restoreTransparency = ThemeHost.TransparencyEnabled;
                        flyout.Hide();
                        await UntilAsync(() => !flyout.IsOpen && !row.IsOpen && !popup.IsOpen);
                        ThemeHost.Apply(opaqueTheme, transparencyEnabled: false);
                        await LayoutFilterAsync("关闭透明效果后面板就绪", panel);
                        (popup, scroll, footer, options) = await OpenValuesAsync();
                        var presenter = Descendants(popup.Child).OfType<FlyoutPresenter>().Single();
                        await LayoutFilterAsync("关闭透明效果后", surface);
                        Require(!ThemeHost.TransparencyEnabled && options[0].IsChecked == true
                            && presenter.Background is AcrylicBrush { AlwaysUseFallback: true } or SolidColorBrush,
                            "关闭透明效果后多选值浮层没有回退到实色");
                        await CaptureValuesAsync($"filter-values-{size.Width}-opaque-screen.png");
                        flyout.Hide();
                        await UntilAsync(() => !flyout.IsOpen && !row.IsOpen && !popup.IsOpen);
                        ThemeHost.Apply(opaqueTheme, restoreTransparency);
                        await LayoutFilterAsync("恢复透明效果后面板就绪", panel);
                        (popup, scroll, footer, options) = await OpenValuesAsync();
                        await LayoutFilterAsync("恢复透明效果后", surface);
                        Require(ThemeHost.TransparencyEnabled == restoreTransparency
                            && options[0].IsChecked == true && reads == 1 && changes == before + 1,
                            "切换透明效果丢失勾选或重复刷新");
                    }
                    var invoke = FrameworkElementAutomationPeer.CreatePeerForElement(footer)?.GetPattern(PatternInterface.Invoke) as IInvokeProvider;
                    Require(invoke is not null, "全选没有 UIA Invoke 入口");
                    invoke!.Invoke();
                    await LayoutFilterAsync("全选后", panel);
                    Require(selection.Years.Count == 0 && selection.Genres.SequenceEqual(new[] { "动画" }) && changes == before + 2,
                        "全选清掉其它字段或重复刷新");
                    Require(!row.IsOpen, "全选后列表没有关闭");
                    await UntilAsync(() => !flyout.IsOpen && !popup.IsOpen);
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
            try
            {
                panel.Dismiss();
                _root.Children.Remove(holder);
            }
            finally { restoreTheme(); }
            await File.WriteAllLinesAsync(Path.Combine(_options.Paths.LogDirectory,
                "filter-values-layout-observations.txt"), layoutReads);
            Require(ThemeHost.TransparencyEnabled == savedTransparency, "筛选面板退出后未恢复透明效果");
        }
    }
}
