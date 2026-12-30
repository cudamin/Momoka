using System.Globalization;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Momoka.Theming;
using Windows.Foundation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    /// <summary>
    /// Jellyfin 媒体库筛选面板的实控件流程：在真实公开的 LibraryPage 上打开面板，用 UIA Toggle/Invoke
    /// 驱动胶囊互斥、底栏清除与已选计数、双列类型浮层与全选、焦点移入/关闭还原、Esc 处理，并核对
    /// 10.10 list 页 GenreIds 与剧集网格 IsVirtualUnaired 的真实请求参数；同时保存窄/中/宽×明暗实屏与 UIA 几何指标。
    /// </summary>
    private async Task JellyfinFilterPanelAsync()
    {
        var restoreTheme = ThemeHost.Capture();
        using var fixture = CreateFixture();
        var poster = await FixtureImageAsync();
        fixture.Transport.Reply = (request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/Items/Filters", StringComparison.Ordinal))
                return Task.FromResult(Json(new
                {
                    Genres = new[]
                    {
                        new { Id = "g1", Name = "动画" },
                        new { Id = "g2", Name = "动作" },
                        new { Id = "g3", Name = "科幻" },
                        new { Id = "g4", Name = "纪录片" },
                        new { Id = "g5", Name = "喜剧" }
                    },
                    OfficialRatings = new[] { "PG-13" },
                    Tags = new[] { "科幻" },
                    Years = new[] { "2025", "2024" }
                }));
            return Task.FromResult(JellyfinResponse(request, poster));
        };
        await fixture.SelectAsync(kind: MediaServerKind.Jellyfin);

        var frame = AddProbeFrame();
        LibraryPage? page = null;
        var metrics = new List<object>();
        var stagePath = Path.Combine(_options.Paths.LogDirectory, "jellyfin-filter-stage.txt");
        void Stage(string text) => File.AppendAllText(stagePath, $"{DateTime.Now:HH:mm:ss.fff} {text}\n");
        async Task RequireFocusAsync(Control expected, string label)
        {
            for (var attempt = 0; attempt < 100; attempt++)
            {
                if (ReferenceEquals(FocusManager.GetFocusedElement(_root.XamlRoot), expected)) return;
                await Task.Delay(25);
            }
            var focused = FocusManager.GetFocusedElement(_root.XamlRoot);
            Require(false, $"{label}：焦点没有落到 {expected.Name}，实际 {focused?.GetType().Name ?? "null"}");
        }
        try
        {
            Stage("start");
            ResizeProbeClient(1100, 860);
            page = NavigateLibrary(frame, fixture.LibraryRoot("筛选验收", "jf-filter"));
            ThemeHost.Register(page);
            ThemeHost.Apply(new UiSettings { Theme = UiThemes.DefaultId, AppearanceMode = UiThemes.ModeDark, TransparencyEffects = true });
            await UntilAsync(() => page.ViewModel.IsReady && !page.ViewModel.Busy);
            Require(page.ViewModel.UsesListLayoutPage, "Jellyfin 混合库根没有落在 list 页");
            await LayoutAsync(page);
            Stage("before show filter");
            var filterButton = Get<Button>(page, "FilterButton");
            filterButton.Focus(FocusState.Programmatic);
            page.ShowFilterPanel();
            await SettleAsync();
            await LayoutAsync(page);
            Stage($"after show filter overlay={page.FilterOverlay.Visibility} paneVisible={page.FilterPane.Visibility} loaded={page.FilterPane.IsLoaded} focused={FocusManager.GetFocusedElement(page.XamlRoot)?.GetType().Name}");
            Require(page.FilterOverlay.Visibility == Visibility.Visible, "筛选浮层未显示");
            var panel = page.FilterPane;
            var close = Get<Button>(panel, "FilterCloseButton");
            await RequireFocusAsync(close, "打开筛选面板后");
            Require(panel.ViewModel.Compact, "Jellyfin 筛选面板没有走紧凑版式");
            Require(panel.ActualWidth <= 560.5, $"Jellyfin 筛选面板宽度超 560：{panel.ActualWidth:0.#}");
            Require(Math.Abs(panel.ActualWidth - 560) <= 1, $"1100 窗口下面板应取 560 上限，实际 {panel.ActualWidth:0.#}");
            Require(Get<Border>(panel, "FilterFooter").Visibility == Visibility.Visible
                && Get<HyperlinkButton>(panel, "FilterClearButton").Visibility == Visibility.Collapsed,
                "Jellyfin 固定底栏未启用或仍露出 Emby 清除链接");
            var scroll = Get<ScrollViewer>(panel, "FilterScroll");
            Require(scroll.Padding == new Thickness(24, 20, 24, 20),
                $"Jellyfin 面板内边距不是 24,20,24,20（{scroll.Padding}）");
            Stage("step1 layout checked");
            RequirePanelClose(close);
            Require(string.Join(',', panel.RowLabels) == "播放状态,类型,视频类型,功能",
                $"list 页筛选行不对：{string.Join(',', panel.RowLabels)}");
            Require(panel.ViewModel.SelectedCountText == "已选 0 项"
                && Get<TextBlock>(panel, "FilterFooterCount").Text == "已选 0 项",
                "初始已选计数不对");

            // 2. 胶囊 ToggleButton：WrapRow 间距 + 36 高；UIA Toggle 驱动互斥。
            var pills = Descendants(panel).OfType<ToggleButton>().Where(item => item.Visibility == Visibility.Visible).ToArray();
            Require(pills.Length >= 4 && pills.All(item => item.ActualHeight is >= 35.5 and <= 36.5),
                $"筛选胶囊不是 36 高：{string.Join(',', pills.Select(item => $"{item.Content}:{item.ActualHeight:0.#}"))}");
            for (var parent = VisualTreeHelper.GetParent(pills[0]); parent is not null; parent = VisualTreeHelper.GetParent(parent))
                if (parent is WrapRow row)
                {
                    Require(row.Spacing == 8 && row.RowSpacing == 8, "筛选胶囊折行间距不是 8/8");
                    break;
                }
            var unplayed = pills.Single(item => item.Content?.ToString() == "未播放");
            var played = pills.Single(item => item.Content?.ToString() == "已播放");
            var unplayedPeer = (IToggleProvider)new ToggleButtonAutomationPeer(unplayed).GetPattern(PatternInterface.Toggle);
            var playedPeer = (IToggleProvider)new ToggleButtonAutomationPeer(played).GetPattern(PatternInterface.Toggle);
            Stage("before toggle unplayed");
            var footerCount = Get<TextBlock>(panel, "FilterFooterCount");
            await CheckSelectionCountAsync(footerCount, unplayedPeer.Toggle, true, "jellyfin-filter-count-add-screen.png");
            await UntilAsync(() => !page.ViewModel.Busy && page.ViewModel.FilterCount == 1 && unplayed.IsChecked == true);
            Stage("after toggle unplayed");
            Require(played.IsChecked == false && panel.ViewModel.SelectedCountText == "已选 1 项"
                && Get<TextBlock>(panel, "FilterFooterCount").Text == "已选 1 项",
                $"未播放勾选后计数/互斥不对：{panel.ViewModel.SelectedCountText}，played={played.IsChecked}");
            RequireSoftChoice(unplayed, "Jellyfin 胶囊 深色");
            playedPeer.Toggle();
            Require(LibraryMotion.CurrentBoard(footerCount) is null, "互换播放状态时同一计数又播了一次");
            await UntilAsync(() => !page.ViewModel.Busy && played.IsChecked == true && unplayed.IsChecked == false);
            Require(page.ViewModel.FilterCount == 1 && panel.ViewModel.SelectedCountText == "已选 1 项",
                $"已播放与未播放未保持互斥：count={page.ViewModel.FilterCount}，text={panel.ViewModel.SelectedCountText}");

            // 3. 底栏「清除全部」真实 UIA Invoke。
            var clear = Get<HyperlinkButton>(panel, "FilterFooterClearButton");
            var clearPeer = (IInvokeProvider)FrameworkElementAutomationPeer.CreatePeerForElement(clear).GetPattern(PatternInterface.Invoke);
            Stage("before clear all");
            await CheckSelectionCountAsync(footerCount, clearPeer.Invoke, false, "jellyfin-filter-count-clear-screen.png");
            await UntilAsync(() => !page.ViewModel.Busy && page.ViewModel.FilterCount == 0
                && panel.ViewModel.SelectedCountText == "已选 0 项");
            Stage("after clear all");
            Require(!panel.ViewModel.Rows.OfType<FilterChecksRow>().First().Values.Any(check => check.IsChecked),
                "清除全部后复选胶囊仍保持勾选");
            Require(panel.ViewModel.SelectedCountText == "已选 0 项" && clear.IsEnabled == false,
                $"清除全部后计数/链接状态不对：{panel.ViewModel.SelectedCountText}，enabled={clear.IsEnabled}");
            // Clear() rebuilds the rows collection; let the ItemsControl realize the new template before
            // querying the picker button.
            await SettleAsync();
            await LayoutAsync(page);

            // 4. 类型值浮层：双列网格、420 宽上限、316 滚动预算。
            var genreRow = panel.ViewModel.Rows.OfType<FilterValuesRow>().Single(row => row.Field.ListKey == EmbyFilterBy.Keys.GenreIds);
            Stage($"genre row found, buttons={Descendants(panel).OfType<Button>().Count()}, flyoutButtons={Descendants(panel).OfType<Button>().Count(button => button.Flyout is Flyout)}");
            var picker = Descendants(panel).OfType<Button>().Single(button => button.Flyout is Flyout);
            var flyout = (Flyout)picker.Flyout;
            Stage("before open genre flyout");
            InvokeButton(picker);
            await UntilAsync(() => OpenMenuPopups().Length == 1);
            await RequireChevronAsync(picker, true);
            Stage("genre flyout opened");
            var surface = (Grid)flyout.Content;
            await LayoutAsync(surface);
            FlyoutPresenter? presenter = null;
            for (DependencyObject? parent = surface; parent is not null; parent = VisualTreeHelper.GetParent(parent))
                if (parent is FlyoutPresenter found) { presenter = found; break; }
            Require(presenter is not null, "没有找到类型浮层表面");
            Require(Math.Abs(presenter!.ActualWidth - 420) <= 1.5,
                $"类型浮层宽度不是 420 上限：{presenter.ActualWidth:0.#}（表面 {surface.ActualWidth:0.#}）");
            Require(BrushColor(presenter.Background) == BrushColor((Brush)Application.Current.Resources["ComboBoxDropDownBackground"]),
                "类型浮层没有接 ComboBox 的展开面底（ComboBoxDropDownBackground）");
            Require(picker.CornerRadius == (CornerRadius)Application.Current.Resources["EgSearchCornerRadius"]
                && Math.Abs(picker.ActualHeight - genreRow.ControlHeight) <= 0.1,
                $"可勾选下拉的圆角/高度没有和这一行的 ComboBox 同档（{picker.CornerRadius} / {picker.ActualHeight:0.#}）");
            var valuesScroll = Descendants(surface).OfType<ScrollViewer>().Single(value => value.Name == "FilterValuesScroll");
            RequireBodyLane(valuesScroll);
            Require(valuesScroll.MaxHeight == 316, $"类型浮层滚动预算不是 8 整行 316：{valuesScroll.MaxHeight}");
            var options = Descendants(surface).OfType<CheckBox>().ToArray();
            Require(options.Length == 5, $"类型浮层选项数不对：{options.Length}（VM {genreRow.Values.Count}）");
            Require(options.All(option => option.ActualHeight is >= 35.5 and <= 36.5
                && option.ActualWidth > 150 && option.ActualWidth < 210),
                $"类型浮层未用双列 36 高网格：{string.Join(',', options.Select(option => $"{option.ActualWidth:0.#}x{option.ActualHeight:0.#}"))}");
            var optionBoxes = options.Select(option => ((FrameworkElement)option).TransformToVisual(surface)
                .TransformBounds(new Rect(0, 0, option.ActualWidth, option.ActualHeight))).ToArray();
            Require(optionBoxes.Select(box => Math.Round(box.X)).Distinct().Count() == 2
                && optionBoxes.Select(box => Math.Round(box.Y)).Distinct().Count() >= 3
                && Math.Abs(optionBoxes[0].Width - optionBoxes[1].Width) <= 1,
                $"类型浮层不是等宽双列：{string.Join(';', optionBoxes.Select(box => $"{box.X:0.#},{box.Y:0.#},{box.Width:0.#}"))}");
            Stage("before toggle genre");
            var animeOption = options.Single(option => AutomationProperties.GetName(option) == "动画");
            var firstPeer = (IToggleProvider)new CheckBoxAutomationPeer(animeOption).GetPattern(PatternInterface.Toggle);
            var beforeGenre = fixture.Transport.Requests.Count;
            firstPeer.Toggle();
            await UntilAsync(() => !page.ViewModel.Busy
                && fixture.Transport.Requests.Skip(beforeGenre).Any(request =>
                    request.Contains("ParentId=jf-filter", StringComparison.Ordinal)
                    && request.Contains("GenreIds=g1", StringComparison.Ordinal)));
            var genreRequest = fixture.Transport.Requests.Skip(beforeGenre).Last(request =>
                request.Contains("ParentId=jf-filter", StringComparison.Ordinal)
                && !request.Contains("Items/Filters", StringComparison.Ordinal));
            Require(genreRequest.Contains("GenreIds=g1", StringComparison.Ordinal)
                && !genreRequest.Contains("Genres=", StringComparison.Ordinal),
                $"list 页类型筛选没有写 GenreIds：{Uri.UnescapeDataString(genreRequest)}");
            Require(panel.ViewModel.SelectedCountText == "已选 1 项",
                $"类型勾选后已选计数不对：{panel.ViewModel.SelectedCountText}");
            await SaveProbeScreenAsync("jellyfin-filter-flyout-1100-dark-screen.png", OpenMenuPopups());
            metrics.Add(MeasureUia("panel-1100-dark", panel, InteractiveControls(panel), "compact panel", 8));

            // 双列浮层的 UIA 几何：5 项排成 3 行，前两项一行，间距 8，无重叠。
            var flyoutMetrics = MeasureUia("flyout-1100-dark", surface, options.Cast<FrameworkElement>().ToArray(), "two-column 36-high", 8);
            Require(MeasureOverlaps(options.Cast<FrameworkElement>().ToArray()) == 0, "类型浮层复选项存在几何重叠");
            Require(options.All(option => !string.IsNullOrWhiteSpace(
                FrameworkElementAutomationPeer.CreatePeerForElement(option)?.GetName())), "类型浮层复选项缺少 UIA 名称");

            Stage("before select all");
            var beforeSelectAllClear = fixture.Transport.Requests.Count;
            var selectAll = Descendants(surface).OfType<HyperlinkButton>().Single();
            var selectAllRule = VisualTreeHelper.GetParent(selectAll) as Border;
            Require(selectAllRule is not null && selectAllRule.BorderThickness == new Thickness(0, 1, 0, 0)
                && BrushColor(selectAllRule.BorderBrush) == BrushColor((Brush)Application.Current.Resources["EgBorderBrush"]),
                "「全选」上方没有发丝分隔线");
            var selectAllPeer = (IInvokeProvider)FrameworkElementAutomationPeer.CreatePeerForElement(selectAll).GetPattern(PatternInterface.Invoke);
            selectAllPeer.Invoke();
            await UntilAsync(() => !page.ViewModel.Busy && panel.ViewModel.SelectedCountText == "已选 0 项"
                && !VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot).Any(popup => ReferenceEquals(popup.Child, presenter))
                && fixture.Transport.Requests.Skip(beforeSelectAllClear).Any(request =>
                    request.Contains("ParentId=jf-filter", StringComparison.Ordinal)
                    && !request.Contains("Items/Filters", StringComparison.Ordinal)
                    && !request.Contains("GenreIds=", StringComparison.Ordinal)));
            await RequireChevronAsync(picker, false);
            var clearRequest = fixture.Transport.Requests.Skip(beforeSelectAllClear).Last(request =>
                request.Contains("ParentId=jf-filter", StringComparison.Ordinal)
                && !request.Contains("Items/Filters", StringComparison.Ordinal));
            Require(!clearRequest.Contains("GenreIds=", StringComparison.Ordinal),
                $"类型全选清空后请求仍带 GenreIds：{Uri.UnescapeDataString(clearRequest)}");

            Stage("after select all; before screenshots");

            // 6. 3 尺寸 × 明暗实屏：真实发布态窗口与页面。
            foreach (var (width, height) in new[] { (640, 820), (1100, 860), (1600, 900) })
            {
                await LayoutAtClientSizeAsync(page, width, height);
                await LayoutAsync(page);
                var panelBox = panel.TransformToVisual(page).TransformBounds(new(0, 0, panel.ActualWidth, panel.ActualHeight));
                Require(panelBox.Left >= -1 && panelBox.Right <= page.ActualWidth + 1
                    && panelBox.Top >= -1 && panelBox.Bottom <= page.ActualHeight + 1,
                    $"{width}×{height} 筛选面板溢出页面：{panelBox}");
                Require(panel.ActualWidth <= Math.Min(page.ActualWidth - 24, 560) + 1,
                    $"{width}×{height} 筛选面板宽 {panel.ActualWidth:0.#} 超出可用宽");
                if (width == 640)
                    Require(panel.ActualHeight <= page.ActualHeight - 24 + 1,
                        $"640 窄窗筛选面板高 {panel.ActualHeight:0.#} 超出 roomH {page.ActualHeight - 24:0.#}");
                await SaveProbeScreenAsync($"jellyfin-filter-{width}-dark-screen.png");
                metrics.Add(MeasureUia($"panel-{width}-dark", panel, InteractiveControls(panel), "compact panel", 8));
            }
            // 双列浮层在窄窗和宽窗各拍一张（浮层真实 ShowAt 在页面缩放后重新量）。
            foreach (var (width, height) in new[] { (640, 820), (1600, 900) })
            {
                await LayoutAtClientSizeAsync(page, width, height);
                await LayoutAsync(page);
                flyout.ShowAt(picker);
                await UntilAsync(() => OpenMenuPopups().Length == 1);
                var narrowSurface = (Grid)flyout.Content;
                await LayoutAsync(narrowSurface);
                var narrowOptions = Descendants(narrowSurface).OfType<CheckBox>().ToArray();
                Require(narrowOptions.Length == 5 && narrowOptions.Select(option => Math.Round(
                        ((FrameworkElement)option).TransformToVisual(narrowSurface).TransformBounds(
                            new Rect(0, 0, option.ActualWidth, option.ActualHeight)).X)).Distinct().Count() == 2,
                    $"{width} 宽度下类型浮层没有保持双列");
                await SaveProbeScreenAsync($"jellyfin-filter-flyout-{width}-dark-screen.png", OpenMenuPopups());
                flyout.Hide();
                await UntilAsync(() => !VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot)
                    .Any(popup => ReferenceEquals(popup.Child, presenter)));
                await SettleAsync();
            }
            await LayoutAtClientSizeAsync(page, 1100, 860);
            foreach (var (width, height) in new[] { (640, 820), (1100, 860), (1600, 900) })
            {
                ThemeHost.Apply(new UiSettings { Theme = UiThemes.DefaultId, AppearanceMode = UiThemes.ModeLight, TransparencyEffects = true });
                await LayoutAtClientSizeAsync(page, width, height);
                await Task.Delay(120);
                await LayoutAsync(page);
                await SaveProbeScreenAsync($"jellyfin-filter-{width}-light-screen.png");
                flyout.ShowAt(picker);
                await UntilAsync(() => OpenMenuPopups().Length == 1);
                var lightSurface = (Grid)flyout.Content;
                await LayoutAsync(lightSurface);
                await SaveProbeScreenAsync($"jellyfin-filter-flyout-{width}-light-screen.png", OpenMenuPopups());
                flyout.Hide();
                await UntilAsync(() => !VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot)
                    .Any(popup => ReferenceEquals(popup.Child, presenter)));
                await SettleAsync();
                ThemeHost.Apply(new UiSettings { Theme = UiThemes.DefaultId, AppearanceMode = UiThemes.ModeDark, TransparencyEffects = true });
                await Task.Delay(80);
            }

            // 7. 浮层打开时 Esc 应留给浮层；关闭后 Esc 触发面板关闭并把焦点还原到筛选按钮。
            Stage("before esc test");
            flyout.ShowAt(picker);
            await UntilAsync(() => OpenMenuPopups().Length == 1);
            Require(!panel.HandleEscape(), "浮层打开时 Esc 不应越过浮层关闭面板");
            flyout.Hide();
            await UntilAsync(() => OpenMenuPopups().Length == 0);
            await SettleAsync();
            Stage("before HandleEscape close");
            Require(panel.HandleEscape(), "Esc 未请求关闭筛选面板");
            await UntilAsync(() => page.FilterOverlay.Visibility == Visibility.Collapsed);
            await RequireFocusAsync(filterButton, "Esc 关闭筛选面板后");
            await LayoutAsync(page);
            Stage("after esc close focus restored");

            // 8. 关闭按钮真实 UIA Invoke 重开/关闭，验证焦点还原与面板复用。
            Stage("before reopen via close button");
            page.ShowFilterPanel();
            await SettleAsync();
            await RequireFocusAsync(close, "重开筛选面板后");
            var closePeer = (IInvokeProvider)FrameworkElementAutomationPeer.CreatePeerForElement(close).GetPattern(PatternInterface.Invoke);
            closePeer.Invoke();
            await UntilAsync(() => page.FilterOverlay.Visibility == Visibility.Collapsed);
            await RequireFocusAsync(filterButton, "关闭钮关闭后");
            Stage("after close button focus restored");

            // 9. G2：剧集网格未勾「未播出的剧集」发 IsVirtualUnaired=false，勾上发 IsUnaired=true，取消恢复。
            Stage("before episodes page");
            page.Release();
            page = NavigateLibrary(frame, fixture.LibraryRoot("离线 Jellyfin 剧集", "jf-shows", "tvshows"));
            ThemeHost.Register(page);
            await UntilAsync(() => page.ViewModel.IsReady && !page.ViewModel.Busy);
            await SelectTabAsync(page, LibrarySection.Episodes);
            await UntilAsync(() => page.ViewModel.IsReady && !page.ViewModel.Busy);
            await LayoutAsync(page);
            string EpisodeRequest() => fixture.Transport.Requests.Last(request =>
                request.Contains("ParentId=jf-shows", StringComparison.Ordinal)
                && request.Contains("IncludeItemTypes=Episode", StringComparison.Ordinal)
                && !request.Contains("Items/Filters", StringComparison.Ordinal));
            Require(EpisodeRequest().Contains("IsVirtualUnaired=false", StringComparison.Ordinal)
                && !EpisodeRequest().Contains("IsUnaired=", StringComparison.Ordinal),
                $"Jellyfin 剧集默认请求没有 IsVirtualUnaired=false：{Uri.UnescapeDataString(EpisodeRequest())}");

            page.ShowFilterPanel();
            await SettleAsync();
            await LayoutAsync(page);
            Require(page.FilterPane.ActualWidth <= 560.5, "剧集筛选面板超过 560 上限");
            var future = Descendants(page.FilterPane).OfType<ToggleButton>()
                .Single(item => item.Content?.ToString() == "未播出的剧集");
            var futurePeer = (IToggleProvider)new ToggleButtonAutomationPeer(future).GetPattern(PatternInterface.Toggle);
            Stage("before future toggle on");
            var beforeFuture = fixture.Transport.Requests.Count;
            futurePeer.Toggle();
            await UntilAsync(() => future.IsChecked == true && !page.ViewModel.Busy
                && fixture.Transport.Requests.Skip(beforeFuture).Any(request =>
                    request.Contains("ParentId=jf-shows", StringComparison.Ordinal)
                    && request.Contains("IsUnaired=true", StringComparison.Ordinal)));
            Require(EpisodeRequest().Contains("IsUnaired=true", StringComparison.Ordinal)
                && !EpisodeRequest().Contains("IsVirtualUnaired=", StringComparison.Ordinal),
                $"勾选未播出的剧集后请求不对：{Uri.UnescapeDataString(EpisodeRequest())}");
            Stage("after future toggle on; before off");
            var beforeUncheck = fixture.Transport.Requests.Count;
            futurePeer.Toggle();
            await UntilAsync(() => future.IsChecked == false && !page.ViewModel.Busy
                && fixture.Transport.Requests.Skip(beforeUncheck).Any(request =>
                    request.Contains("ParentId=jf-shows", StringComparison.Ordinal)
                    && request.Contains("IsVirtualUnaired=false", StringComparison.Ordinal)));
            Require(EpisodeRequest().Contains("IsVirtualUnaired=false", StringComparison.Ordinal)
                && !EpisodeRequest().Contains("IsUnaired=", StringComparison.Ordinal),
                $"取消未播出后请求没有恢复 IsVirtualUnaired=false：{Uri.UnescapeDataString(EpisodeRequest())}");
            page.CloseFilterImmediately();
            await SettleAsync();

            Stage("before uia json write");
            var uia = JsonSerializer.Serialize(new { controls = metrics, flyout = flyoutMetrics },
                new JsonSerializerOptions { WriteIndented = true });
            await File.WriteAllTextAsync(Path.Combine(_options.Paths.LogDirectory, "jellyfin-filter-uia.json"), uia);

            // 10. Emby 回归：复用既有的真实控件流程（单列等宽、滚动、全选、五主题与三宽度），
            // 证明本次只在 Jellyfin 紧凑分支上生效。
            // 结束上一个夹具。年份下拉会连续换主题和改窗宽，不能让已跑完的片库留在后面接收焦点。
            ClearAndRemoveProbeFrame(frame, page, clearBackStack: true);
            page = null;
            await UntilAsync(() => !frame.IsLoaded);
            Stage("before emby filter-values regression");
            await FilterValuesAsync();
            Stage("after emby filter-values regression");
        }
        finally
        {
            Stage("finally");
            restoreTheme();
            if (page is not null) page.CloseFilterImmediately();
            if (_root.Children.Contains(frame)) ClearAndRemoveProbeFrame(frame, frame.Content as IShellContent);
            ResizeProbeClient(1420, 980);
        }
    }

    private static FrameworkElement[] InteractiveControls(FrameworkElement root) =>
        Descendants(root).OfType<FrameworkElement>()
            .Where(element => element is Button or ToggleButton or HyperlinkButton
                && element.Visibility == Visibility.Visible
                && element.ActualWidth > 0 && element.ActualHeight > 0)
            .ToArray();

    private object MeasureUia(string stage, FrameworkElement root, FrameworkElement[] targets, string shape, double minGap)
    {
        var rows = new List<object>();
        var controls = new List<(FrameworkElement Element, Rect Box, string Name)>();
        foreach (var element in targets)
        {
            var box = element.TransformToVisual(root).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
            var name = FrameworkElementAutomationPeer.CreatePeerForElement(element)?.GetName() ?? "";
            controls.Add((element, box, name));
            rows.Add(new
            {
                type = element.GetType().Name,
                name,
                x = Math.Round(box.X, 2),
                y = Math.Round(box.Y, 2),
                w = Math.Round(box.Width, 2),
                h = Math.Round(box.Height, 2)
            });
        }
        var minHeight = controls.Count == 0 ? 0 : controls.Min(item => item.Box.Height);
        var minWidth = controls.Count == 0 ? 0 : controls.Min(item => item.Box.Width);
        var unnamed = controls.Count(item => string.IsNullOrWhiteSpace(item.Name));
        var overlaps = MeasureOverlaps(targets);
        Require(unnamed == 0, $"{stage} 有 {unnamed} 个无 UIA 名称的控件");
        Require(overlaps == 0, $"{stage} 有 {overlaps} 对几何重叠控件");
        Require(controls.Count == 0 || minHeight >= 35.5, $"{stage} 存在低于 36 的控件热区：{minHeight:0.#}");
        // 同一行的相邻控件水平间距；胶囊/复选项用。
        var gaps = new List<double>();
        foreach (var group in controls.GroupBy(item => Math.Round(item.Box.Y)))
        {
            var row = group.OrderBy(item => item.Box.X).ToArray();
            for (var index = 1; index < row.Length; index++)
                gaps.Add(Math.Round(row[index].Box.X - row[index - 1].Box.Right, 2));
        }
        return new
        {
            stage,
            shape,
            targetCount = controls.Count,
            minHeight = Math.Round(minHeight, 2),
            minWidth = Math.Round(minWidth, 2),
            unnamed,
            overlaps,
            minGap = gaps.Count == 0 ? (double?)null : gaps.Min(),
            rowGaps = gaps,
            controls = rows
        };
    }

    private static int MeasureOverlaps(FrameworkElement[] targets, FrameworkElement? relativeTo = null)
    {
        var parent = relativeTo ?? VisualTreeHelper.GetParent(targets[0]) as FrameworkElement;
        if (parent is null) return 0;
        var boxes = targets.Select(element => element.TransformToVisual(parent)
            .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight))).ToArray();
        var overlaps = 0;
        for (var first = 0; first < boxes.Length; first++)
            for (var second = first + 1; second < boxes.Length; second++)
            {
                var a = boxes[first];
                var b = boxes[second];
                var width = Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left);
                var height = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top);
                if (width > 0.5 && height > 0.5) overlaps++;
            }
        return overlaps;
    }
}
