using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Momoka.Configuration;
using Momoka.Infrastructure;
using Momoka.MoviePilot;
using Momoka.Shell.Interop;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Momoka.Theming;
using Windows.Foundation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    /// <summary>实际控件的搜索、导航、标题移除、无分隔线、滚动条避让；全程隔离假服务和偏好。</summary>
    private Task SettingsSearchLayoutAsync() => SettingsSearchWindowAsync(otherThemes: false);

    // 三档宽度和其余配色各自计时，避免整套模板截图占满搜索与定位的检查时间。
    private Task SettingsSearchThemesAsync() => SettingsSearchWindowAsync(otherThemes: true);

    private async Task SettingsSearchWindowAsync(bool otherThemes)
    {
        using var fixture = CreateFixture();
        PrepareSettingsInputFixture(fixture.Settings.Ui);
        fixture.Settings.Mpv.ScreenshotFormat = "webp";
        fixture.Settings.Mpv.ScreenshotWebpLossless = false;
        using var moviePilot = new MoviePilotClient(new RejectNetwork());
        var paths = CreateProbePaths(otherThemes ? "settings-search-themes" : "settings-search-layout");
        var page = CreateMotionSettingsPage(fixture, moviePilot, paths);
        var restoreTheme = ThemeHost.Capture();
        using var preference = new ProbeMotionScope();
        HomeMotion.ApplyPreference(false);
        var settingsWindow = SettingsWindow.CreateCaptionedWindow(page);
        _shortcutProbeWindows.Add(settingsWindow);
        var windowRoot = (Grid)settingsWindow.Content;
        var handle = Microsoft.UI.Win32Interop.GetWindowFromWindowId(settingsWindow.AppWindow.Id);
        var ownerWindow = Microsoft.UI.Windowing.AppWindow.GetFromWindowId(Microsoft.UI.Win32Interop.GetWindowIdFromWindow(_window!.Handle));
        var workArea = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(ownerWindow.Id,
            Microsoft.UI.Windowing.DisplayAreaFallback.Nearest).WorkArea;
        settingsWindow.AppWindow.Move(new Windows.Graphics.PointInt32(workArea.X + 24, workArea.Y + 24));
        settingsWindow.Activate();
        var presenter = settingsWindow.AppWindow.Presenter as Microsoft.UI.Windowing.OverlappedPresenter
            ?? throw new InvalidOperationException("设置探针窗口不是普通窗口");
        var wasTopMost = presenter.IsAlwaysOnTop;
        presenter.IsAlwaysOnTop = true;
        ThemeHost.Register(page);
        try
        {
            BeginSettingsFixtureVisit(page);
            await page.ViewModel.ReloadAsync();
            var categories = page.ViewModel.Categories.ToArray();
            var search = Get<AutoSuggestBox>(page, "SettingsSearchBox");
            var scroll = Get<ScrollViewer>(page, "SettingsScroll");
            if (otherThemes)
            {
                await ResizeSettingsProbeWindowAsync(settingsWindow, 1100, 900);
                await LayoutSettingsAsync(page, "字幕");
                scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Visible;
                await CheckInputsAsync(1100, UiThemes.All.Where(item => item.Id != UiThemes.DefaultId));
                return;
            }
            foreach (var width in new[] { 1100, 1440, 760 })
            {
                // 用两档默认配色检查定位标记。后面的输入框轮巡仍覆盖原有目录和系统配色。
                var light = width == 760;
                ThemeHost.Apply(new UiSettings { AppearanceMode = light ? UiThemes.ModeLight : UiThemes.ModeDark });
                windowRoot.Background = new SolidColorBrush(ThemeHost.ToColor(ThemeHost.Current.Colors.Window));
                await ResizeSettingsProbeWindowAsync(settingsWindow, width, 900);
                await LayoutSettingsAsync(page, "主页");
                Require(ThemeHost.Current.IsDark == !light && page.ActualTheme == (light ? ElementTheme.Light : ElementTheme.Dark),
                    $"设置搜索主题未落地，宽{width}，实际{page.ActualTheme}");
                var navigation = Get<ListView>(page, "CategoryNavigation");
                var caption = windowRoot.Children.OfType<Border>().Single(child => child.Name == "SettingsWindowTitleBar");
                Require(caption.ActualHeight >= 32 && Box(windowRoot, search).Top >= Box(windowRoot, caption).Bottom,
                    "搜索框没有排在独立标题栏下方");
                Require(!presenter.IsMinimizable && !presenter.IsMaximizable, "设置窗口仍有最小化或最大化按钮");
                if (width >= 1100) Require(Math.Abs(search.ActualWidth - 200) < 1, "放大窗口后侧栏搜索宽度发生变化");
                Require(navigation.CornerRadius == new CornerRadius(0), "分类列表仍有卡片圆角");
                Require(navigation.Background is SolidColorBrush { Color.A: 0 }, "分类列表仍有卡片底色");
                var searchInput = Descendants(search).OfType<TextBox>().Single(input => input.Name == "TextBox");
                Require(searchInput.Focus(FocusState.Programmatic), "搜索框无法取得焦点");
                await LayoutAsync(page);
                var searchBorder = Descendants(searchInput).OfType<Border>().Single(border => border.Name == "BorderElement");
                Require(searchBorder.BorderThickness == new Thickness(1), "搜索框聚焦边框四边不等粗");
                var content = Get<Grid>(page, "SettingsContent");
                Require(!content.Children.OfType<TextBlock>().Any(title => title.Text == "设置"), "正文顶部仍有设置标题");
                Require(Math.Abs(Box(content, scroll).Top) < 1 && Math.Abs(scroll.ActualHeight - content.ActualHeight) < 1,
                    "标题移除后正文仍留有空白带");
                Require(Descendants(page).OfType<ShelfHead>().Count() == 0, "设置正文仍有重复分类与数量徽标");
                // 主页当前三张卡（轮播图 / 主页版面 / 媒体库封面）都应显示自己的标题。
                // 按 DataContext 认「这张卡此刻是可见的那一组」—— 没选中的卡也建着，标题的 Visibility 仍是 Visible。
                var cardTitles = Descendants(page).OfType<TextBlock>()
                    .Where(title => title.Name == "SettingsSectionTitle" && title.DataContext is SettingSection { IsVisible: true })
                    .Select(title => title.Text).ToArray();
                Require(SettingsHomeCardsMatch(cardTitles),
                    "主页分类的卡片标题不对：" + string.Join('、', cardTitles));
                var covers = Descendants(page).OfType<ItemsControl>().Single(list => list.Name == "SettingsRowsList"
                    && list.Tag is SettingSection { IsVisible: true, Title: "媒体库封面" });
                Require(Descendants(covers).OfType<ToggleSwitch>().Any(control =>
                    AutomationProperties.GetName(control) == "覆盖媒体库封面" && control.IsOn == fixture.Settings.Ui.HomeLibraryCoverOverride),
                    "媒体库封面卡缺少实际总开关或状态没有绑定");
                Require(Descendants(covers).OfType<ComboBox>().Any(control => AutomationProperties.GetName(control) == "封面预设")
                    == fixture.Settings.Ui.HomeLibraryCoverOverride, "媒体库封面预设没有跟随总开关显隐");
                var contrast = new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;
                foreach (var list in Descendants(page).OfType<ItemsControl>().Where(list => list.Name == "SettingsRowsList"
                    && list.Tag is SettingSection { IsVisible: true }))
                {
                    Require(VisualTreeHelper.GetParent(list) is Border { BorderThickness: var thickness, BorderBrush: SolidColorBrush stroke }
                        && thickness == (Thickness)Application.Current.Resources["EgCardBorderThickness"]
                        && SettingsCardStrokeMatches(thickness, stroke.Color.A, contrast),
                        "设置卡片应保留统一描边宽度，仅在高对比度下显示外框");
                    var panel = list.ItemsPanelRoot as StackPanel;
                    Require(panel is not null && panel.Spacing == 0,
                        $"可见设置行仍用间隙画分隔线：{(list.Tag as SettingSection)?.Title}，面板={list.ItemsPanelRoot?.GetType().Name ?? "未实现"}");
                }
                await QueryAsync("WebP 质量");
                Require(page.ViewModel.SettingsSearchResults.Any(result => result.Label == "WebP 质量"), "未搜索到具体设置行");
                var submit = Get<Button>(page, "SettingsSearchButton");
                Require(Box(search, submit).Left >= 0 && Box(search, submit).Right < search.ActualWidth / 2,
                    "搜索图标没有位于输入框左侧");
                HomeMotion.ApplyPreference(width != 1440);
                var expectMark = HomeMotion.DecorativeAnimationsEnabled && !contrast;
                ((IInvokeProvider)new ButtonAutomationPeer(submit).GetPattern(PatternInterface.Invoke)).Invoke();
                if (expectMark)
                {
                    try { await UntilAsync(() => page.SearchMarker.Current is not null); }
                    catch (TimeoutException)
                    {
                        throw new InvalidOperationException($"搜索定位提示未出现：宽{width}，{page.SearchNavigationReading}");
                    }
                    page.SearchMarker.Current!.Pause();
                }
                await LayoutSettingsAsync(page);
                Require(page.SelectedCategory == "播放行为", "提交搜索没有导航到目标分类");
                var result = page.ViewModel.SettingsSearchResults.First(result => result.Label == "WebP 质量");
                var rows = Descendants(page).OfType<ItemsControl>().Single(list => ReferenceEquals(list.ItemsSource, result.Section!.Rows));
                Require(rows.ContainerFromItem(result.Row) is FrameworkElement, "搜索目标行没有实际实现");
                var target = (FrameworkElement)rows.ContainerFromItem(result.Row);
                // 进入视口后，搜索导航还要把焦点交给目标行。再开始下一次输入，以免两个焦点请求交叠。
                try
                {
                    await UntilAsync(() => Box(scroll, target).Bottom > 0 && Box(scroll, target).Top < scroll.ActualHeight
                        && Descendants(target).Any(node => ReferenceEquals(node, FocusManager.GetFocusedElement(page.XamlRoot))));
                }
                catch (TimeoutException)
                {
                    var missed = Box(scroll, target);
                    throw new InvalidOperationException($"搜索定位未完成：宽{width}，分类{page.SelectedCategory}，目标{missed.Top:0.0}..{missed.Bottom:0.0}，视口{scroll.ActualHeight:0.0}，offset{scroll.VerticalOffset:0.0}，extent{scroll.ExtentHeight:0.0}；{page.SearchNavigationReading}");
                }
                var rowBox = Box(scroll, target);
                Require(rowBox.Bottom > 0 && rowBox.Top < scroll.ActualHeight, "搜索后目标仍在可视区外");
                await UntilAsync(() => Descendants(target).OfType<Control>().Any(control => control.FocusState != FocusState.Unfocused));
                Require(page.ViewModel.Categories.SequenceEqual(categories), "搜索过滤或重建了侧栏分区");
                if (expectMark)
                {
                    var mark = page.SearchMarker.Mark ?? throw new InvalidOperationException("搜索定位提示过早收起");
                    var clock = page.SearchMarker.Current!;
                    clock.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(140));
                    await WaitForDiagnosticsFrameAsync();
                    var startOpacity = mark.Opacity;
                    var stripe = Box(scroll, mark);
                    var label = Descendants(target).OfType<TextBlock>().First(text => text.Text == result.Row!.DisplayLabel);
                    Require(!mark.IsHitTestVisible && !mark.IsTabStop && stripe.Right < Box(scroll, label).Left
                        && stripe.Top >= rowBox.Top - 1 && stripe.Bottom <= rowBox.Bottom + 1 && startOpacity > 0.9,
                        $"设置搜索标记超出目标行，宽{width}，位置{stripe}，目标{rowBox}，透明度{mark.Opacity}");
                    Require(BrushColor(mark.Background) == ThemeHost.ToColor(ThemeHost.Current.Colors.Accent), "设置搜索标记未采用当前强调色");
                    var location = Box(windowRoot, mark);
                    var scale = windowRoot.XamlRoot.RasterizationScale;
                    var x = (int)Math.Floor((location.Left + location.Width / 2) * scale);
                    var y = (int)Math.Floor((location.Top + location.Height / 2) * scale);
                    await CaptureSettingsAsync($"settings-search-target-{width}", page);
                    clock.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(610));
                    await WaitForDiagnosticsFrameAsync();
                    var endOpacity = mark.Opacity;
                    Require(endOpacity is > 0 and < 0.8, "设置搜索标记没有随时间淡出");
                    if (width == 1100)
                    {
                        clock.Resume();
                        await UntilAsync(() => page.SearchMarker.Current is null);
                        Require(mark.Opacity == 0 && page.SearchMarker.Mark is null, "搜索定位提示结束后没有复位");
                    }
                    else
                    {
                        Require(searchInput.Focus(FocusState.Keyboard), "无法从定位中的设置行回到输入框");
                        await UntilAsync(() => page.SearchMarker.Current is null);
                        Require(mark.Opacity == 0 && page.SearchMarker.Mark is null, "回到搜索框未撤销定位提示");
                    }
                    File.AppendAllText(Path.Combine(_options.Paths.LogDirectory, "library-motion.txt"),
                        $"设置搜索 {width} {page.ActualTheme} ({x},{y})：140ms={startOpacity:F4}，610ms={endOpacity:F4}，{(width == 1100 ? "自然结束" : "输入接管")}={mark.Opacity:F4}\n");
                }
                else Require(page.SearchMarker.Current is null && page.SearchMarker.Mark is null, "停用动画时仍有搜索定位提示");
                var empty = Get<TextBlock>(page, "SettingsSearchEmpty");
                HomeMotion.ApplyPreference(width == 1100);
                // 第二次提交沿用同一行，此时目标已可见，输入必须能立即接管尚在排队的定位。
                InvokeButton(submit);
                Require(searchInput.Focus(FocusState.Keyboard), "设置无结果检查不能聚焦搜索框");
                search.Text = "不存在的设置项9df7";
                await UntilAsync(() => empty.Visibility == Visibility.Visible && page.ViewModel.SettingsSearchQuery == search.Text);
                if (HomeMotion.AnimationsEnabled)
                    await SampleLibraryMotionAsync("设置无结果", empty, () => empty.Opacity);
                else Require(VisibilityReveal.CurrentBoard(empty) is null, "关闭动画仍播放设置空态");
                await UntilAsync(() => VisibilityReveal.CurrentBoard(empty) is null && empty.ActualHeight > 0);
                await LayoutAsync(page);
                Require(empty.Opacity == 1 && searchInput.FocusState != FocusState.Unfocused && page.SearchMarker.Current is null,
                    $"设置空态未落定或抢走输入焦点，透明度={empty.Opacity}，焦点={(FocusManager.GetFocusedElement(page.XamlRoot) as FrameworkElement)?.Name}，{page.SearchNavigationReading}");
                await CaptureSettingsAsync($"settings-search-empty-{width}", page);
                HomeMotion.ApplyPreference(false);
                await QueryAsync("");
                Require(empty.Visibility == Visibility.Collapsed && VisibilityReveal.CurrentBoard(empty) is null, "清空后仍残留搜索空态");
                page.SelectedCategory = "字幕";
                scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Visible;
                await LayoutAsync(page);
                try { await UntilAsync(() => scroll.VerticalOffset < 1); }
                catch (TimeoutException) { throw new InvalidOperationException($"分类复位未完成：宽{width}，offset{scroll.VerticalOffset:0.0}，extent{scroll.ExtentHeight:0.0}"); }
                await WaitForSettingsSettledAsync(page);
                await WaitForDiagnosticsFrameAsync();
                var bar = Descendants(scroll).OfType<ScrollBar>().Single(bar => bar.Name == "VerticalScrollBar" && IsOwnScrollBar(scroll, bar));
                var barBox = Box(scroll, bar);
                var viewportGap = windowRoot.ActualWidth - Box(windowRoot, scroll).Right;
                var barInset = scroll.ActualWidth - barBox.Right;
                Require(VisualTreeHelper.GetParent(bar) is Grid lane && SettingsScrollEdgeMatches(viewportGap, barInset, lane.Padding.Right),
                    $"设置滚动条未贴窗口右侧：宽{width}，视口留白{viewportGap:0.00}，滚动条内缩{barInset:0.00}");
                var cards = Descendants(page).OfType<FrameworkElement>().Where(element => element.Name == "SettingsSection" && element.Visibility == Visibility.Visible);
                Require(Descendants(page).OfType<TextBlock>().Any(title => title.Name == "SettingsSectionTitle"
                    && title.Visibility == Visibility.Visible && title.Text == "实时字幕翻译"), "字幕翻译分组标题被错误删除");
                Require(cards.Any() && barBox.Width > 0 && cards.All(card => Box(scroll, card).Right <= barBox.X - 3),
                    $"滚动条覆盖设置卡片：指示器 x={barBox.X:0.0} 宽={barBox.Width:0.0}，卡片右边="
                    + string.Join(",", cards.Select(card => Box(scroll, card).Right.ToString("0.0"))));
                var cardsContent = Get<StackPanel>(page, "SettingsCardsContent");
                Require(cards.All(card => Math.Abs(card.ActualWidth - cardsContent.ActualWidth) < 1),
                    "设置卡片没有随可用正文宽度展开");
                await CheckInputsAsync(width, [UiThemes.Default]);
                scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            }

            async Task CheckInputsAsync(int width, IEnumerable<UiTheme> themes)
            {
                foreach (var current in themes)
                {
                    ThemeHost.Apply(current.Id);
                    // 「跟随系统」在目录里只是深色预览；Apply 已按本机实际深浅解析成 Current。
                    // 后续控件和窗口背景必须使用同一份已解析色板，否则浅色 Windows 会拿深色预览作预期。
                    var applied = ThemeHost.Current;
                    windowRoot.Background = new SolidColorBrush(ThemeHost.ToColor(applied.Colors.Window));
                    await LayoutAsync(page);
                    await CaptureSettingsAsync($"settings-clean-{current.Id}-{width}", page);
                    await InputThemeControlsAsync(page, applied, width, CaptureSettingsAsync);
                }
            }
        }
        finally
        {
            page.Release();
            if (page.XamlRoot is { } root)
                foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(root)) popup.IsOpen = false;
            presenter.IsAlwaysOnTop = wasTopMost;
            settingsWindow.AppWindow.Hide();
            settingsWindow.Content = null;
            restoreTheme();
            preference.Restore();
            ResizeInspect(1420, 980);
        }

        async Task CaptureSettingsAsync(string name, FrameworkElement element)
        {
            await SaveReturnFrameAsync(element, $"{name}-render.png");
            await WaitForDiagnosticsFrameAsync();
            // 独立 WinUI 窗口的右侧与底部有意留出窗口色。核实根布局、客户区和窗口归属后拍整窗。
            Require(Native.GetWindowThreadProcessId(handle, out var pid) != 0 && pid == Environment.ProcessId
                && Native.IsWindowVisible(handle) && ReferenceEquals(settingsWindow.Content, windowRoot), "设置截图窗口已改变");
            Require(Native.GetClientRect(handle, out var client), "设置截图无法读取客户区");
            var scale = windowRoot.XamlRoot.RasterizationScale;
            var islandWidth = (int)Math.Round(windowRoot.ActualWidth * scale);
            var islandHeight = (int)Math.Round(windowRoot.ActualHeight * scale);
            Require(SettingsWindowIslandMatches(client.Width, client.Height, islandWidth, islandHeight),
                $"设置窗口岛尺寸偏差过大：客户区={client.Width}x{client.Height}，岛={islandWidth}x{islandHeight}");
            await CompositionPlaybackProbe.SaveSettingsScreenAsync(handle, windowRoot, Path.Combine(_options.Paths.LogDirectory, $"{name}-screen.png"));
        }

        async Task QueryAsync(string text)
        {
            // 真实 AutoSuggestBox 的程序化填词事件，与键入共用正式 handler；不直接改 VM 冒充输入。
            var input = Get<AutoSuggestBox>(page, "SettingsSearchBox");
            input.Text = text;
            await LayoutAsync(page);
            Require(page.ViewModel.SettingsSearchQuery == text,
                $"设置搜索事件未接通：输入框={input.Text}，搜索状态={page.ViewModel.SettingsSearchQuery}");
        }
        static bool IsOwnScrollBar(ScrollViewer owner, DependencyObject bar)
        {
            for (var parent = VisualTreeHelper.GetParent(bar); parent is not null; parent = VisualTreeHelper.GetParent(parent))
                if (parent is ScrollViewer viewer) return ReferenceEquals(viewer, owner);
            return false;
        }
        static Rect Box(UIElement anchor, FrameworkElement element) => element.TransformToVisual(anchor)
            .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
    }

    internal static bool SettingsHomeCardsMatch(IEnumerable<string> titles) =>
        titles.SequenceEqual(["轮播图", "主页版面", "媒体库封面"]);

    internal static bool SettingsCardStrokeMatches(Thickness thickness, byte alpha, bool highContrast) =>
        thickness == new Thickness(1) && alpha == (highContrast ? 255 : 0);

    // 视口本身贴右，WinUI 的 ScrollViewerScrollBarMargin 给滚动条两侧各留 1 DIP。
    internal static bool SettingsScrollEdgeMatches(double viewportGap, double barInset, double padding) =>
        Math.Abs(viewportGap) < 1 && padding == 1 && Math.Abs(barInset - padding) < 1
        && Math.Abs(viewportGap) + Math.Abs(barInset - padding) < 1;

    // 独立设置窗的客户区与 XAML 岛在非整数 DPI 下允许一个物理像素舍入差，不能放宽主窗口的严格守卫。
    internal static bool SettingsWindowIslandMatches(int clientWidth, int clientHeight, int islandWidth, int islandHeight) =>
        clientWidth > 0 && clientHeight > 0 && islandWidth > 0 && islandHeight > 0
        && Math.Abs(clientWidth - islandWidth) <= 1 && Math.Abs(clientHeight - islandHeight) <= 1;
}
