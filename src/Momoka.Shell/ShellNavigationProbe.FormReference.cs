using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.MoviePilot;
using Momoka.Shell.Interop;
using Momoka.Shell.Views;
using Windows.Foundation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    // 同一匿名主屏、同一主题下，先经过正式设置行及其 NumberBox 内层控件，再由更多菜单打开表单。
    // 不记录文本、文件路径、剪贴板或自动化名称。禁用样本只临时关闭夹具控件，和实际操作分列。
    private async Task<object> CaptureSettingsFormReferenceAsync(string prefix)
    {
        using var fixture = CreateFixture();
        using var moviePilot = new MoviePilotClient(new RejectNetwork());
        var ui = fixture.Settings.Ui;
        ui.ShowHomeBanner = true;
        ui.CarouselLayout = CarouselLayout.Store;
        ui.CarouselMedia = CarouselMediaType.All;
        ui.CarouselSource = CarouselSource.Random;
        ui.CarouselCount = 9;
        var page = CreateMotionSettingsPage(fixture, moviePilot, CreateProbePaths(prefix));
        using var pageLease = MountProbePage(page, restoreWindow: true);
        BeginSettingsFixtureVisit(page);
        await LayoutAtClientSizeAsync(page, 1100, 760);
        await page.ViewModel.ReloadAsync();
        await LayoutSettingsAsync(page, "主页");
        var section = page.ViewModel.Sections.Single(item => item.Category == "主页" && item.Title == "轮播图");
        var rows = Descendants(page).OfType<ItemsControl>().Single(c => ReferenceEquals(c.ItemsSource, section.Rows));
        await WaitForSettingsRowsLoadedAsync(page, rows);
        var number = SettingsControl<NumberBox>(rows, "轮播图张数");
        var input = Descendants(number).OfType<TextBox>().Single(t => t.Name == "InputBox");
        var banner = SettingsControl<ToggleSwitch>(rows, "显示主页轮播大图");
        var theme = ThemeHost.Current.IsDark ? "dark" : "light";
        Require(prefix == "settings-" + theme && number.IsEnabled && number.Value == 9 && input.Text.Length > 0,
            "实际设置主题或轮播图张数夹具错误");
        var host = _window!;
        await UntilAsync(() => Native.GetForegroundWindow() == host.Handle);
        var samples = new List<object>();
        var original = input.Text;
        Require(banner.Focus(FocusState.Keyboard), "设置轮播开关未获焦点");
        input.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
        await TakeAsync("normal", false);
        Require(input.Focus(FocusState.Keyboard), "轮播数字框未获焦点");
        await TakeAsync("focused", true);
        var clear = Descendants(input).OfType<Button>().Single(button => button.Name == "DeleteButton");
        Require(clear.IsEnabled && clear.Visibility == Visibility.Visible && clear.ActualWidth > 0,
            "数字框非空聚焦时未出现清除键");
        var invoke = new ButtonAutomationPeer(clear).GetPattern(PatternInterface.Invoke) as IInvokeProvider
            ?? throw new InvalidOperationException("轮播数字框清除按钮缺少 UIA Invoke");
        invoke.Invoke();
        await UntilAsync(() => input.Text.Length == 0 && clear.Visibility == Visibility.Collapsed);
        var placeholder = Descendants(input).OfType<TextBlock>().Single(element => element.Name == "PlaceholderTextContentPresenter");
        await UntilAsync(ClearVisible);
        var before = ClearState();
        await TakeAsync("cleared", true);
        var after = ClearState();
        await WritePerformanceEvidenceAsync(prefix + "-clear-state.json", new { before, after });
        Require(ClearVisible() && ReferenceEquals(FocusManager.GetFocusedElement(input.XamlRoot), input),
            "清除后未保持空输入、原值占位、隐藏清除键或输入焦点");
        // 空文本失焦时 NumberBox 才提交 NaN。设置行必须保留原配置，灰字来自占位，不能把它算成输入值。
        page.OnSettingsPointerPressed(Get<ScrollViewer>(page, "SettingsScroll"));
        await UntilAsync(() => !ReferenceEquals(FocusManager.GetFocusedElement(input.XamlRoot), input)
            && double.IsNaN(number.Value) && ClearVisible());
        var blurred = await CaptureFormFieldAsync(prefix + "-empty-blurred", input, page);
        await WritePerformanceEvidenceAsync(prefix + "-empty-blurred.json", new { state = ClearState(), field = blurred });
        Require(ClearVisible() && double.IsNaN(number.Value) && number.Text.Length == 0, "失焦后空数字框或保留值错误");
        var range = FrameworkElementAutomationPeer.CreatePeerForElement(number)?.GetPattern(PatternInterface.RangeValue)
            as IRangeValueProvider ?? throw new InvalidOperationException("轮播数字框缺少 UIA RangeValue");
        range.SetValue(9);
        await UntilAsync(() => input.Text == original && number.Value == 9 && ui.CarouselCount == 9);
        await TakeAsync("restored", false);
        await CaptureReferenceVariantsAsync(prefix, input, page);
        try
        {
            number.IsEnabled = false;
            await UntilAsync(() => !input.IsEnabled);
            await TakeAsync("disabled", false);
        }
        finally { number.IsEnabled = true; }
        await UntilAsync(() => input.IsEnabled && number.Value == 9 && input.Text == original);
        return new { prefix, theme, samples, restored = true, disabledInjected = true };

        bool ClearVisible() => input.Text.Length == 0 && clear.Visibility == Visibility.Collapsed && ui.CarouselCount == 9
            && placeholder.IsLoaded && placeholder.Visibility == Visibility.Visible && placeholder.Opacity > 0
            && placeholder.ActualWidth > 0 && placeholder.ActualHeight > 0 && placeholder.Text == original;

        object ClearState() => new
        {
            empty = input.Text.Length == 0,
            outerEmpty = number.Text.Length == 0,
            valueEmpty = double.IsNaN(number.Value),
            storedUnchanged = ui.CarouselCount == 9,
            placeholderMatches = placeholder.Text == original,
            placeholderVisible = ClearVisible(),
            focused = ReferenceEquals(FocusManager.GetFocusedElement(input.XamlRoot), input),
            clearCollapsed = clear.Visibility == Visibility.Collapsed
        };

        async Task TakeAsync(string stage, bool focus)
        {
            await UntilAsync(() => ReferenceEquals(FocusManager.GetFocusedElement(input.XamlRoot), input) == focus
                && input.IsLoaded && input.ActualWidth > 0 && input.ActualHeight > 0);
            samples.Add(await CaptureFormFieldAsync(prefix + "-" + stage, input, page));
        }
    }

    // 固定同一个输入实例及邻近焦点，换主题和恢复都不允许以重建表单或清空草稿代替刷新。
    private async Task CaptureReferenceVariantsAsync(string prefix, TextBox field, FrameworkElement surface)
    {
        var restore = ThemeHost.Capture();
        var requested = _root.RequestedTheme;
        var theme = ThemeHost.Current.IsDark ? "dark" : "light";
        var other = theme == "dark" ? "light" : "dark";
        var original = field.Text;
        var originalRoot = field.XamlRoot;
        var focus = FocusManager.GetFocusedElement(originalRoot);
        var samples = new List<object>();
        var disabledInjected = surface is ContentDialog;
        Require(field.IsEnabled && original.Length > 0 && focus is not null && !ReferenceEquals(focus, field),
            prefix + " 换主题前没有稳定的非空失焦字段");
        if (disabledInjected)
        {
            var enabled = field.ReadLocalValue(Control.IsEnabledProperty);
            try
            {
                field.IsEnabled = false;
                await CaptureAsync("disabled", false);
            }
            finally
            {
                if (enabled == DependencyProperty.UnsetValue) field.ClearValue(Control.IsEnabledProperty);
                else field.SetValue(Control.IsEnabledProperty, enabled);
            }
            await UntilAsync(() => field.IsEnabled);
        }
        try
        {
            ThemeHost.Apply(new UiSettings
            {
                AppearanceMode = other,
                Appearance = new() { Shared = new UiAppearanceProfile { FontSize = 14 } }
            });
            _root.RequestedTheme = other == "dark" ? ElementTheme.Dark : ElementTheme.Light;
            await CaptureAsync("switched", true);
        }
        finally
        {
            restore();
            _root.RequestedTheme = requested;
        }
        await CaptureAsync("returned", true);
        await WritePerformanceEvidenceAsync(prefix + "-variants.json", new
        {
            prefix,
            theme,
            other,
            disabledInjected,
            samples,
            originalControl = true,
            restored = true
        });

        async Task CaptureAsync(string state, bool expectedEnabled)
        {
            await UntilAsync(() => field.IsEnabled == expectedEnabled && field.IsLoaded && field.XamlRoot == originalRoot);
            samples.Add(await CaptureFormFieldAsync(prefix + "-" + state, field, surface));
            Require(field.Text == original && field.XamlRoot == originalRoot && field.IsEnabled == expectedEnabled
                && ReferenceEquals(FocusManager.GetFocusedElement(originalRoot), focus),
                prefix + " 换主题或模拟禁用期间字段内容、所属窗口或焦点变化");
        }
    }

    private async Task<object> CaptureFormFieldAsync(string key, TextBox field, FrameworkElement surface)
    {
        var window = _window ?? throw new InvalidOperationException("表单实屏窗口不存在");
        Require(_options.ProbeShell && _options.AnonymousProbe && (!_options.InspectShell || _inspectMoreFormsReference)
            && _options.Screen == ScreenPlacement.Primary && !DualScreenProbe.IsSecondary && !DualScreenProbe.IsPaired && key.Length > 0
            && key.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '-'), "表单截图仅接受匿名、独立主屏及固定文件名");
        await LayoutAsync(surface);
        await WaitForDiagnosticsFrameAsync();
        var expected = ThemeHost.Current.IsDark ? ElementTheme.Dark : ElementTheme.Light;
        await UntilAsync(() => field.IsLoaded && field.XamlRoot == _root.XamlRoot && field.ActualTheme == expected
            && field.ActualWidth > 0 && field.ActualHeight > 0 && field.Visibility == Visibility.Visible);
        var frame = Descendants(field).OfType<Border>().Single(child => child.Name == "BorderElement");
        var clear = Descendants(field).OfType<Button>().SingleOrDefault(child => child.Name == "DeleteButton");
        var content = Descendants(field).OfType<FrameworkElement>().FirstOrDefault(child => child.Name == "ContentElement");
        var state = Descendants(field).OfType<FrameworkElement>().SelectMany(VisualStateManager.GetVisualStateGroups)
            .Single(group => group.Name == "CommonStates" && group.States.Any(s => s.Name == "Focused"));
        var before = Bounds(frame, _root);
        var beforeFocus = FocusManager.GetFocusedElement(field.XamlRoot);
        var foregroundBefore = Native.GetForegroundWindow() == window.Handle;
        Require(foregroundBefore && before.Width > 0 && before.Height > 0 && before.Left >= -1 && before.Top >= -1
            && before.Right <= _root.ActualWidth + 1 && before.Bottom <= _root.ActualHeight + 1,
            key + " 截图前窗口失焦或字段越界");
        var file = key + "-screen.png";
        Popup[] allowed = surface is SettingsPage ? [] : PopupContaining(surface);
        await SaveProbeScreenAsync(file, allowed);
        var foregroundAfter = Native.GetForegroundWindow() == window.Handle;
        var focus = FocusManager.GetFocusedElement(field.XamlRoot);
        Require(foregroundAfter && field.IsLoaded && field.XamlRoot == _root.XamlRoot && before.Equals(Bounds(frame, _root))
            && field.ActualTheme == expected && ReferenceEquals(beforeFocus, focus) && allowed.All(popup => popup.IsOpen),
            key + " 截图期间窗口、控件、焦点或弹层变化");
        var scale = _root.XamlRoot.RasterizationScale;
        var visible = clear is { IsLoaded: true, Visibility: Visibility.Visible, ActualWidth: > 0, ActualHeight: > 0 };
        var button = visible ? Bounds(clear!, _root) : default;
        var hit = visible && VisualTreeHelper.FindElementsInHostCoordinates(
            new Point(button.Left + button.Width / 2, button.Top + button.Height / 2), surface).Contains(clear!);
        var colors = expected.ToString();
        var palette = ThemeHost.Current.Colors;
        return new
        {
            key,
            file,
            theme = ThemeHost.Current.IsDark ? "dark" : "light",
            themeId = ThemeHost.Current.Id,
            client = Box(new Rect(0, 0, _root.ActualWidth, _root.ActualHeight)),
            scale,
            foregroundBefore,
            foregroundAfter,
            state = state.CurrentState?.Name,
            focused = ReferenceEquals(focus, field),
            focusState = field.FocusState.ToString(),
            enabled = field.IsEnabled,
            readOnly = field.IsReadOnly,
            empty = field.Text.Length == 0,
            multiline = field.AcceptsReturn,
            rect = Box(Bounds(field, _root)),
            frame = new
            {
                rect = Box(before),
                background = Paint(frame.Background),
                border = Paint(frame.BorderBrush),
                thickness = Sides(frame.BorderThickness),
                radius = Corners(frame.CornerRadius),
                opacity = frame.Opacity
            },
            text = new
            {
                padding = Sides(field.Padding),
                font = field.FontFamily.Source,
                size = field.FontSize,
                weight = field.FontWeight.Weight,
                foreground = Paint(field.Foreground),
                content = content is null ? null : Box(Bounds(content, _root))
            },
            clear = new { present = clear is not null, visible, enabled = clear?.IsEnabled, hit, rect = Box(button) },
            resources = new
            {
                fill = ThemeHost.ColorOf(colors, "EgControlFillBrush")?.ToString(),
                stroke = ThemeHost.ColorOf(colors, "EgControlStrokeBrush")?.ToString(),
                window = ThemeHost.ToColor(palette.Window).ToString(),
                strong = ThemeHost.ToColor(palette.BorderStrong).ToString()
            }
        };

        static object Box(Rect rect) => new { x = rect.X, y = rect.Y, width = rect.Width, height = rect.Height };
        static double[] Sides(Thickness value) => [value.Left, value.Top, value.Right, value.Bottom];
        static double[] Corners(CornerRadius value) => [value.TopLeft, value.TopRight, value.BottomRight, value.BottomLeft];
        static object? Paint(Brush? brush) => brush is null ? null : new
        {
            kind = brush.GetType().Name,
            argb = (brush as SolidColorBrush)?.Color.ToString(),
            opacity = brush.Opacity
        };
    }
}
