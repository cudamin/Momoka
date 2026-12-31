using System.Net;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Momoka.Theming;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    /// <summary>
    /// 2026-12-24 飞牛媒体库顶部控件重构的正式离线验收：工具栏全子页居中、排序字段/方向拆分为
    /// 两个可聚焦按钮、排序与布局浮层共用原生外观、筛选面板宽屏限宽居中/空行折叠/清除按需显示，
    /// 以及窄窗和浅色主题的实屏截图证据。
    /// </summary>
    private async Task FnNasToolbarAsync()
    {
        using var fixture = CreateFixture();
        var poster = await FixtureImageAsync(400, 600);
        var cards = Enumerable.Range(1, 8).Select(index => new JsonObject
        {
            ["guid"] = $"fn-toolbar-{index:00}",
            ["type"] = "Movie",
            ["title"] = $"工具栏影片 {index:00}",
            ["poster"] = $"/toolbar/{index}.jpg",
            ["vote_average"] = 7.5,
            ["update_time"] = 1766400000 - index * 3600
        }).ToArray();

        fixture.Transport.Reply = (request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (FnNasIdentityReply(path, "离线飞牛") is { } identity) return Task.FromResult(identity);
            if (path.EndsWith("/api/v1/mediadb/list", StringComparison.Ordinal))
                return Task.FromResult(FnNasEnvelope(new[]
                {
                    new { guid = "fn-toolbar", name = "飞牛电影", category = "Movie", poster_type = 0 }
                }));
            if (path.EndsWith("/api/v1/mediadb/sum", StringComparison.Ordinal))
                return Task.FromResult(FnNasEnvelope(new { fn_toolbar = 8 }));
            if (path.EndsWith("/api/v1/play/list", StringComparison.Ordinal))
                return Task.FromResult(FnNasEnvelope(new { total = 0, list = Array.Empty<object>() }));
            if (path.EndsWith("/api/v1/item/list", StringComparison.Ordinal))
                return Task.FromResult(FnNasEnvelope(new { total = cards.Length, list = cards }));
            if (path.EndsWith("/api/v1/tag/list", StringComparison.Ordinal))
                return Task.FromResult(FnNasEnvelope(new
                {
                    genres = new[] { 1 },
                    resolutions = new[] { "4k", "1080p" },
                    color_range = new[] { "SDR", "HDR10" },
                    audio_type = new[] { "Stereo", "Dolby Atmos" },
                    locate = new[] { "US", "CN" },
                    decades = new[] { "2020s", "2010s" },
                    recognition_status = Array.Empty<string>()
                }));
            if (path.EndsWith("/api/v1/tag/genres", StringComparison.Ordinal))
                return Task.FromResult(FnNasEnvelope(new[] { new { id = 1, value = "动作" } }));
            if (path.EndsWith("/api/v1/tag/iso3166", StringComparison.Ordinal))
                return Task.FromResult(FnNasEnvelope(new[]
                {
                    new { key = "US", value = "美国" },
                    new { key = "CN", value = "中国大陆" }
                }));
            if (path.Contains("/api/v1/sys/img/", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(poster) });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        };

        await fixture.SelectAsync(host: "fn.invalid", kind: MediaServerKind.FnNas);
        var frame = AddProbeFrame();
        var restoreTheme = ThemeHost.Capture();
        try
        {
            ResizeProbeClient(1280, 900);
            var page = NavigateLibrary(frame, fixture.LibraryRoot("飞牛电影", "fn-toolbar", "movies"));
            ThemeHost.Register(page);
            // 固定用产品默认深色主题起跑，避免受宿主系统强调色影响，保证与原型和浅色阶段可逐像素对照。
            ThemeHost.Apply(new UiSettings
            {
                Theme = UiThemes.DefaultId,
                AppearanceMode = UiThemes.ModeDark,
                TransparencyEffects = true
            });
            await UntilAsync(() => page.ViewModel.Cards.Count == 8 && !page.ViewModel.Busy);
            await LayoutAsync(page);

            // 1. 收起态：工具栏居中、三件顺序、拆分排序的方向键可独立点击和聚焦。
            RequireFnNasToolbarCentered(page, "1280 收起态");
            var visible = Get<WrapRow>(page, "Toolbar").Children
                .Where(child => child is FrameworkElement element && element.Visibility == Visibility.Visible).ToArray();
            Require(visible.Length == 3
                && ReferenceEquals(visible[0], Get<Button>(page, "FilterButton"))
                && ReferenceEquals(visible[1], Get<Grid>(page, "SortSurface"))
                && ReferenceEquals(visible[2], Get<Button>(page, "FnNasLayoutButton")),
                "飞牛工具栏可见项应依次为筛选、拆分排序（SortSurface）、布局");
            Require(Get<Button>(page, "SortButton").Visibility == Visibility.Visible
                && Get<Button>(page, "FnNasSortDirectionButton").Visibility == Visibility.Visible,
                "拆分排序的字段键和方向键都应可见");
            Require(Get<FontIcon>(page, "SortChevron").Visibility == Visibility.Visible
                && Get<FontIcon>(page, "SortArrow").Visibility == Visibility.Collapsed,
                "飞牛排序主键应只显示字段名与下拉箭头，方向 glyph 移到独立方向键");
            Require(Get<FontIcon>(page, "FnNasSortDirectionIcon").Glyph == page.ViewModel.SortGlyph,
                "独立方向键 glyph 与 ViewModel 排序方向不一致");

            var direction = Get<Button>(page, "FnNasSortDirectionButton");
            Require(direction.Focus(FocusState.Keyboard)
                && ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), direction),
                "飞牛排序方向键不能通过键盘聚焦");
            var before = page.ViewModel.SortDescending;
            InvokeButton(direction);
            await UntilAsync(() => page.ViewModel.SortDescending != before && !page.ViewModel.Busy);
            Require(Get<FontIcon>(page, "FnNasSortDirectionIcon").Glyph == page.ViewModel.SortGlyph,
                "点击方向键后 glyph 没有同步翻转");
            InvokeButton(direction);
            await UntilAsync(() => page.ViewModel.SortDescending == before && !page.ViewModel.Busy);
            await LayoutAsync(page);
            ResetFocus(page);
            await SaveProbeScreenAsync("fnnas-toolbar-closed-1280-dark-screen.png");

            // 2. 排序浮层：四项字段顺序 + 统一原生浮层外观。
            var sort = Get<Button>(page, "SortButton");
            await CheckSortChevronAsync(sort, Get<FontIcon>(page, "SortChevron"));
            InvokeButton(sort);
            await UntilAsync(() => OpenMenuPopups().Length > 0);
            await Task.Delay(100);
            await LayoutAsync(page);
            var sortList = Get<ListView>(page, "SortList");
            Require(string.Join(',', sortList.Items.Cast<SortEntry>().Select(entry => entry.Label))
                == "添加日期,发行日期,标题,评分",
                "飞牛排序菜单顺序应为添加日期、发行日期、标题、评分");
            RequireMenuChrome("排序浮层");
            await RequireChevronAsync(sort, true);
            await SaveProbeScreenAsync("fnnas-toolbar-sort-menu-1280-dark-screen.png", OpenMenuPopups());
            Get<Button>(page, "SortButton").Flyout?.Hide();
            await UntilAsync(() => OpenMenuPopups().Length == 0);
            await LayoutAsync(page);

            // 3. 布局浮层：电影库竖幅/横幅两项，勾选态与统一样式；切换后选中态跟随。
            page.ShowFnNasLayoutMenu();
            await UntilAsync(() => OpenMenuPopups().Length > 0);
            await Task.Delay(100);
            await LayoutAsync(page);
            var layoutList = Get<ListView>(page, "FnNasLayoutList");
            Require(string.Join(',', layoutList.Items.Cast<LayoutEntry>().Select(entry => entry.Label))
                == "竖幅海报,横幅海报",
                "电影库布局菜单只应提供竖幅海报、横幅海报");
            Require(layoutList.Items.Cast<LayoutEntry>().Count(entry => entry.IsChecked) == 1
                && layoutList.Items.Cast<LayoutEntry>().Single(entry => entry.IsChecked).View == page.ViewModel.View,
                "布局菜单应恰好勾选当前布局");
            RequireMenuChrome("布局浮层");
            await RequireChevronAsync(Get<Button>(page, "FnNasLayoutButton"), true);
            await SaveProbeScreenAsync("fnnas-toolbar-layout-menu-1280-dark-screen.png", OpenMenuPopups());
            page.HideFnNasLayoutMenu();
            await UntilAsync(() => OpenMenuPopups().Length == 0);
            await LayoutAsync(page);

            page.ViewModel.ChooseFnNasView(LibraryView.Thumb);
            await UntilAsync(() => page.ViewModel.View == LibraryView.Thumb && !page.ViewModel.Busy);
            await LayoutAsync(page);
            page.ShowFnNasLayoutMenu();
            await UntilAsync(() => OpenMenuPopups().Length > 0);
            await LayoutAsync(page);
            var switched = Get<ListView>(page, "FnNasLayoutList").Items.Cast<LayoutEntry>().Single(entry => entry.IsChecked);
            Require(switched.View == LibraryView.Thumb, "切换为横幅海报后布局菜单勾选没有跟随");
            page.HideFnNasLayoutMenu();
            await UntilAsync(() => OpenMenuPopups().Length == 0);
            page.ViewModel.ChooseFnNasView(LibraryView.Poster);
            await UntilAsync(() => page.ViewModel.View == LibraryView.Poster && !page.ViewModel.Busy);
            await LayoutAsync(page);

            // 4. 筛选面板：宽屏 1040 居中、空行折叠、选中柔光态、清除键按需出现。
            InvokeButton(Get<Button>(page, "FilterButton"));
            await UntilAsync(() => page.ViewModel.FnNasFilterOpen && !page.ViewModel.FnNasFilterLoading
                && page.ViewModel.FnNasFilterRows.Count == 9);
            await LayoutAsync(page);
            await Task.Delay(100);
            await LayoutAsync(page);
            RequireFnNasToolbarCentered(page, "1280 筛选展开态");
            await RequireChevronAsync(Get<Button>(page, "FilterButton"), true);
            var panel = Get<Border>(page, "FnNasFilterPanel");
            var panelBox = panel.TransformToVisual(page).TransformBounds(new(0, 0, panel.ActualWidth, panel.ActualHeight));
            Require(Math.Abs(panelBox.Width - 1040) <= 1,
                $"1280 宽窗筛选面板应限宽 1040，实际 {panelBox.Width:0.#}");
            Require(Math.Abs(panelBox.Left + panelBox.Width / 2 - page.ActualWidth / 2) <= 2,
                $"宽屏筛选面板偏离页面中线 {panelBox.Left + panelBox.Width / 2 - page.ActualWidth / 2:0.#} 像素");
            var clear = Get<HyperlinkButton>(page, "FnNasFilterClear");
            Require(clear.Visibility == Visibility.Collapsed, "未选中条件时「清除筛选」不应显示");
            // 选中态来自合入的 Theme/OptionSelection.xaml（与模态筛选面板是同一份），按主题分别解析。
            var themes = panel.Resources.MergedDictionaries.Single(dictionary => dictionary.ThemeDictionaries.Count > 0).ThemeDictionaries;
            Require(themes.Keys.Contains("Dark") && themes.Keys.Contains("Light") && themes.Keys.Contains("HighContrast"),
                "飞牛筛选面板必须合入带 Dark/Light/HighContrast 三套主题字典的选中态字典");
            var contrast = themes["HighContrast"] as ResourceDictionary;
            Require(contrast is not null
                && contrast["ToggleButtonBackgroundChecked"] is SolidColorBrush highlight && highlight.Color.A > 0
                && contrast["ToggleButtonForegroundChecked"] is SolidColorBrush highlightText
                && !ReferenceEquals(highlight, highlightText),
                "高对比度选中态应显式回退到系统 Highlight/HighlightText 实色画刷");

            var rows = Get<ItemsControl>(page, "FnNasFilterRowsList");
            var statusRow = Descendants(rows).OfType<Grid>().FirstOrDefault(grid =>
                grid.ColumnDefinitions.Count == 2
                && Descendants(grid).OfType<TextBlock>().Any(text => text.Text == "匹配状态"));
            Require(statusRow is not null && statusRow.Visibility == Visibility.Collapsed,
                "没有可选项的「匹配状态」行应折叠隐藏");
            var statusModel = page.ViewModel.FnNasFilterRows.Single(row => row.Key == "recognition_status");
            Require(!statusModel.HasChoices && statusModel.RowVisibility == Visibility.Collapsed,
                "空筛选项行模型应标记为折叠");

            // 清除条件时列表会重建。每次都按当前可交互的控件取 UIA 模式，避免沿用已卸载的实例。
            async Task<ToggleButton> ResolutionAsync(bool selected)
            {
                ToggleButton? choice = null;
                await UntilAsync(() =>
                {
                    choice = FnNasChoiceToggle(rows, "分辨率", "1080P");
                    return !page.ViewModel.Busy && choice is { IsLoaded: true, IsEnabled: true }
                        && PanelVisible(choice) && choice.IsChecked == selected;
                });
                return choice!;
            }

            static void ToggleResolution(ToggleButton choice)
            {
                var provider = FrameworkElementAutomationPeer.CreatePeerForElement(choice)?.GetPattern(PatternInterface.Toggle)
                    as IToggleProvider ?? throw new InvalidOperationException("飞牛分辨率筛选项缺少 UIA 切换操作");
                provider.Toggle();
            }

            var resolution = await ResolutionAsync(false);
            Require(resolution.BorderThickness == new Thickness(1),
                "飞牛筛选项应保留 1px 边线，选中柔光底需要清晰边界");
            Require(resolution.UseSystemFocusVisuals && resolution.Focus(FocusState.Keyboard)
                && ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), resolution),
                "飞牛筛选项应可用键盘聚焦并显示系统焦点框");
            ToggleResolution(await ResolutionAsync(false));
            await UntilAsync(() => page.ViewModel.FilterCount == 1 && !page.ViewModel.Busy);
            await LayoutAsync(page);
            RequireSoftChoice(await ResolutionAsync(true), "深色");
            Require(clear.Visibility == Visibility.Visible, "存在选中条件时「清除筛选」应显示");
            ResetFocus(page);
            await LayoutAsync(page);
            await SaveProbeScreenAsync("fnnas-toolbar-filter-1280-dark-screen.png");

            InvokeHyperlink(clear);
            await UntilAsync(() => page.ViewModel.FilterCount == 0 && !page.ViewModel.Busy);
            await LayoutAsync(page);
            Require(clear.Visibility == Visibility.Collapsed && (await ResolutionAsync(false)).IsChecked == false,
                "清除筛选后应恢复「全部」并收起清除键");

            // 5. 窄窗：工具栏继续居中，筛选面板回落为可用宽度，不溢出。
            ToggleResolution(await ResolutionAsync(false));
            await UntilAsync(() => page.ViewModel.FilterCount == 1 && !page.ViewModel.Busy);
            await LayoutAtClientSizeAsync(page, 760, 900);
            await LayoutAsync(page);
            RequireFnNasToolbarCentered(page, "760 窄窗筛选展开态");
            var header = Get<Grid>(page, "HeaderLayout");
            var narrowPanel = panel.TransformToVisual(page).TransformBounds(new(0, 0, panel.ActualWidth, panel.ActualHeight));
            Require(Math.Abs(narrowPanel.Width - Math.Min(1040, header.ActualWidth)) <= 1,
                $"760 窄窗筛选面板应回落为可用宽度 {header.ActualWidth:0.#}，实际 {narrowPanel.Width:0.#}");
            Require(narrowPanel.Left >= -1 && narrowPanel.Right <= page.ActualWidth + 1,
                "760 窄窗筛选面板溢出页面");
            await SaveProbeScreenAsync("fnnas-toolbar-filter-760-dark-screen.png");

            // 6. 浅色主题：同一套柔光选中态在浅色面板上仍可分辨。
            await LayoutAtClientSizeAsync(page, 1280, 900);
            ThemeHost.Apply(new UiSettings
            {
                Theme = UiThemes.DefaultId,
                AppearanceMode = UiThemes.ModeLight,
                TransparencyEffects = true
            });
            await Task.Delay(160);
            await LayoutAsync(page);
            RequireFnNasToolbarCentered(page, "1280 浅色筛选展开态");
            var lightPanel = panel.TransformToVisual(page).TransformBounds(new(0, 0, panel.ActualWidth, panel.ActualHeight));
            Require(Math.Abs(lightPanel.Width - 1040) <= 1
                && Math.Abs(lightPanel.Left + lightPanel.Width / 2 - page.ActualWidth / 2) <= 2,
                "浅色主题宽屏筛选面板应保持 1040 居中");
            RequireSoftChoice(await ResolutionAsync(true), "浅色");
            await SaveProbeScreenAsync("fnnas-toolbar-filter-1280-light-screen.png");
        }
        finally
        {
            restoreTheme();
            ClearAndRemoveProbeFrame(frame, frame.Content as IShellContent);
        }
    }

    private static void ResetFocus(LibraryPage page) =>
        Get<Button>(page, "FilterButton").Focus(FocusState.Programmatic);

    private static void RequireFnNasToolbarCentered(LibraryPage page, string stage)
    {
        var toolbar = Get<Grid>(page, "ToolbarSurface");
        Require(toolbar.HorizontalAlignment == HorizontalAlignment.Center, $"{stage}：飞牛工具栏未设为居中");
        var box = toolbar.TransformToVisual(page).TransformBounds(new(0, 0, toolbar.ActualWidth, toolbar.ActualHeight));
        Require(Math.Abs(box.Left + box.Width / 2 - page.ActualWidth / 2) <= 2,
            $"{stage}：工具栏偏离页面中线 {box.Left + box.Width / 2 - page.ActualWidth / 2:0.#} 像素");
        Require(box.Height is > 0 and <= 40, $"{stage}：工具栏高度异常或意外折行 {box.Height:0.#}");
    }

    /// <summary>五个工具栏菜单浮层共用的一套外壳（EgMenuFlyoutPresenterStyle / EgMenuRowStyle）：实心原生浮层、6 内边距、280 封顶、36 高 10 内边距 8 圆角的行并带系统焦点框。</summary>
    private void RequireMenuChrome(string label)
    {
        var popups = OpenMenuPopups();
        Require(popups.Length > 0, $"{label}没有打开");
        var roots = popups.Select(popup => popup.Child as DependencyObject)
            .Where(child => child is not null).Cast<DependencyObject>().ToArray();
        var all = roots.Concat(roots.SelectMany(root => Descendants(root))).ToArray();
        var presenter = all.OfType<FlyoutPresenter>().FirstOrDefault();
        Require(presenter is not null, $"{label}缺少原生 FlyoutPresenter");
        Require(presenter!.Padding == new Thickness(6) && Math.Abs(presenter.MaxWidth - 280) <= 0.1,
            $"{label}未复用统一内边距/最大宽度：padding={presenter.Padding}, max={presenter.MaxWidth:0.#}");
        var list = all.OfType<ListView>().FirstOrDefault(view => view.Items.Count > 0);
        Require(list is not null, $"{label}缺少菜单列表");
        var container = list!.ContainerFromIndex(0) as ListViewItem;
        Require(container is not null && Math.Abs(container.MinHeight - 36) <= 0.1
            && Math.Abs(container.Padding.Left - 10) <= 0.1
            && container.UseSystemFocusVisuals
            && container.CornerRadius == (CornerRadius)Application.Current.Resources["EgSmallSurfaceCornerRadius"],
            $"{label}菜单行未统一高度/内边距/圆角/焦点框");
    }

    /// <summary>筛选项（飞牛行内选项、Jellyfin 胶囊）的选中态：柔光底 + 强调描边 + 强调字（Theme/OptionSelection.xaml 的 ToggleButton 键）。</summary>
    private static void RequireSoftChoice(ToggleButton choice, string stage)
    {
        Require(choice.IsChecked == true, $"{stage}：筛选项没有进入选中态");
        RequirePanelChoice(choice, PanelThemeTag);
    }

    private static ToggleButton? FnNasChoiceToggle(ItemsControl rows, string rowLabel, string choiceLabel)
    {
        var row = Descendants(rows).OfType<Grid>().FirstOrDefault(grid => grid.ColumnDefinitions.Count == 2
            && Descendants(grid).OfType<TextBlock>().Any(text => text.Text == rowLabel));
        return row is null ? null : Descendants(row).OfType<ToggleButton>().SingleOrDefault(toggle => Equals(toggle.Content, choiceLabel));
    }

    private static void InvokeButton(Button button)
    {
        var peer = new ButtonAutomationPeer(button);
        ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
    }

    private static void InvokeHyperlink(HyperlinkButton button)
    {
        var peer = new HyperlinkButtonAutomationPeer(button);
        ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
    }
}
