using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.MoviePilot;
using Momoka.Shell.Interop;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Windows.Foundation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private bool _inspectSelectionSurfaces;

    private async Task InspectSelectionSurfacesAsync()
    {
        Require(_options.InspectShell && !_inspectSelectionSurfaces, "下拉选择实屏仅限独立检查台");
        _inspectSelectionSurfaces = true;
        try { await SelectionSurfacesAsync(); }
        finally { _inspectSelectionSurfaces = false; }
    }

    // 改前与改后使用同一分区。这里只保证取到目标控件，选中记号、底色和层次由实屏另判。
    private async Task SelectionSurfacesAsync()
    {
        Require(_options.ProbeShell && _options.AnonymousProbe && _options.InspectShell == _inspectSelectionSurfaces
            && _options.Screen == ScreenPlacement.Primary && !DualScreenProbe.IsPaired && !DualScreenProbe.IsSecondary,
            "下拉选择需要独立匿名主屏");
        var restore = ThemeHost.Capture();
        var requested = _root.RequestedTheme;
        var window = _window!;
        var topMost = window.TopMost;
        Require(Native.GetWindowRect(window.Handle, out var original), "下拉选择无法读取原窗口");
        var stage = "foreground";
        var confirmed = false;
        string? lost = null;
        bool Front() => window.Handle != IntPtr.Zero && Native.GetForegroundWindow() == window.Handle;
        var started = Environment.TickCount64;
        var trace = new List<object>();
        var display = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(window.Handle);
        bool Primary() => Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(display,
            Microsoft.UI.Windowing.DisplayAreaFallback.Nearest).IsPrimary;
        void Record(string reason)
        {
            if (trace.Count >= 192) return;
            var foreground = Native.GetForegroundWindow();
            var kind = foreground == 0 ? "none" : foreground == window.Handle ? "main"
                : Native.GetWindowThreadProcessId(foreground, out var owner) == 0 ? "unknown"
                : owner == Environment.ProcessId ? "same-process" : "other-process";
            if (Native.GetForegroundWindow() != foreground) kind = "changed";
            trace.Add(new { stage, reason, ms = Environment.TickCount64 - started, kind });
        }
        void Changed(bool active)
        {
            if (confirmed && !active) lost ??= stage;
            Record(active ? "activate" : "deactivate");
        }
        void Check(string next)
        {
            stage = next;
            Record("check");
            Require(lost is null && Front() && Primary() && _root.XamlRoot is { IsHostVisible: true },
                $"下拉选择在 {lost ?? stage} 失去前台或可见宿主，整轮无效");
        }
        window.FocusChanged += Changed;
        try
        {
            // 只在首次取景前等自然前台，保留独立检查台入口；已开始后失焦永久判为失败。
            Record("waiting");
            var polls = 0;
            try
            {
                await UntilAsync(() =>
                {
                    if (++polls % 120 == 0) Record("pending");
                    return Front();
                }, attempts: 1200);
            }
            catch (TimeoutException error)
            {
                Record("timeout");
                throw new TimeoutException("设置下拉未自然取得前台，见 selection-foreground.json；可单独点击 InspectSelectionSurfaces", error);
            }
            confirmed = true;
            await WaitForDiagnosticsFrameAsync();
            Check("ready");
            window.TopMost = true;
            foreach (var variant in new[] { "dark", "light", "blue", "separate", "large" })
            {
                Check(variant);
                await SelectionPageAsync(variant, Check);
            }
            await SelectionPageAsync("dark", Check, extras: true);
            Check("complete");
        }
        finally
        {
            window.FocusChanged -= Changed;
            try
            {
                restore();
                _root.RequestedTheme = requested;
                window.TopMost = topMost;
                Require(Native.SetWindowPos(window.Handle, IntPtr.Zero, original.Left, original.Top, original.Width, original.Height,
                    Native.SwpNoZOrder | Native.SwpNoActivate), "下拉选择无法恢复探针窗口");
            }
            finally
            {
                await WritePerformanceEvidenceAsync("selection-foreground.json", new
                {
                    process = Environment.ProcessId,
                    inspect = _inspectSelectionSurfaces,
                    stage,
                    confirmed,
                    lost,
                    trace
                });
            }
        }
    }

    // 裸岛、页内和设置窗共享同一份匿名配色及基础字号，保留各宿主自己的画布。
    private void ApplySelectionAppearance(UiSettings ui, string variant)
    {
        ui.AppearanceMode = variant is "light" or "separate" ? "light" : "dark";
        ui.Appearance = new UiAppearance
        {
            Shared = new UiAppearanceProfile { FontSize = variant == "large" ? 20 : 14, Background = variant == "blue" ? "#252B3D" : "" },
            SeparateModes = variant == "separate",
            Dark = new UiAppearanceProfile { Background = "#252B3D" },
            Light = new UiAppearanceProfile { Background = "#E4EDF8" }
        };
        ThemeHost.Apply(ui);
        _root.RequestedTheme = ui.AppearanceMode == "light" ? ElementTheme.Light : ElementTheme.Dark;
    }

    private async Task SelectionPageAsync(string variant, Action<string> check, bool extras = false, bool manual = false,
        bool keyboardOnly = false)
    {
        var prefix = "selection-" + variant;
        using var fixture = CreateFixture();
        using var moviePilot = new MoviePilotClient(new RejectNetwork());
        var ui = fixture.Settings.Ui;
        ui.ShowHomeBanner = true;
        ui.CarouselLayout = CarouselLayout.Store;
        ui.CarouselMedia = CarouselMediaType.All;
        ui.CarouselSource = CarouselSource.Random;
        ui.CarouselCount = 9;
        ApplySelectionAppearance(ui, variant);
        var paths = CreateProbePaths(keyboardOnly ? "selection-keyboard" : manual ? "selection-input" : extras ? prefix + "-states" : prefix);
        var page = CreateMotionSettingsPage(fixture, moviePilot, paths);
        using var lease = MountProbePage(page, restoreWindow: true);
        BeginSettingsFixtureVisit(page);
        await LayoutAtClientSizeAsync(page, 1100, 760);
        await page.ViewModel.ReloadAsync();
        await LayoutSettingsAsync(page, "主页");
        var section = page.ViewModel.Sections.Single(item => item.Category == "主页" && item.Title == "轮播图");
        var rows = Descendants(page).OfType<ItemsControl>().Single(c => ReferenceEquals(c.ItemsSource, section.Rows));
        await WaitForSettingsRowsLoadedAsync(page, rows);
        var layout = SettingsControl<ComboBox>(rows, "轮播图版式");
        var media = SettingsControl<ComboBox>(rows, "轮播图用什么媒体");
        var banner = SettingsControl<ToggleSwitch>(rows, "显示主页轮播大图");
        Require(layout.SelectedItem is SettingChoice { Label: "商店版式" } && media.SelectedItem is SettingChoice { Label: "全部媒体" }
            && (manual || banner.Focus(FocusState.Keyboard)), "下拉初始版式、媒体或焦点错误");
        if (manual)
        {
            // 纯键盘场景仅在观察开始前定位版式框。此后的 Tab 进入媒体框必须靠真实按键完成。
            if (keyboardOnly) Require(layout.Focus(FocusState.Keyboard), "设置下拉纯键盘起点未聚焦版式框");
            await ObserveSelectionInputAsync(page, layout, media, ui, () => !fixture.SettingsService.HasUnsavedChanges, check, keyboardOnly);
            return;
        }
        if (!extras)
        {
            await TakeAsync("closed", media, layout);
            await OpenAsync("open", media, layout);
            Require(media.SelectedIndex == 0 && ui.CarouselMedia == CarouselMediaType.All && banner.Focus(FocusState.Keyboard),
                "取消展开改变了选择或无法移走焦点");
            await TakeAsync("reclosed", media, layout);
            await OpenAsync("layout-open", layout, media);
            await ChooseAnimationProbeItemAsync(media, "只看电影");
            await UntilAsync(() => !media.IsDropDownOpen && media.SelectedIndex == 1 && ui.CarouselMedia == CarouselMediaType.Movies);
            await OpenAsync("movies", media, layout);
            await ChooseAnimationProbeItemAsync(media, "全部媒体");
            await UntilAsync(() => !media.IsDropDownOpen && media.SelectedIndex == 0 && ui.CarouselMedia == CarouselMediaType.All);
            Require(ui.CarouselLayout == CarouselLayout.Store && banner.Focus(FocusState.Keyboard), "切换媒体改变版式或无法返回开关");
            await TakeAsync("returned", media, layout);
        }
        else
        {
            var enabled = media.ReadLocalValue(Control.IsEnabledProperty);
            try
            {
                media.IsEnabled = false;
                await UntilAsync(() => !media.IsEnabled);
                await TakeAsync("disabled", media, layout);
                Require(!media.IsDropDownOpen && !ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), media),
                    "禁用下拉仍然展开或持有焦点");
            }
            finally
            {
                if (enabled == DependencyProperty.UnsetValue) media.ClearValue(Control.IsEnabledProperty);
                else media.SetValue(Control.IsEnabledProperty, enabled);
            }
            await UntilAsync(() => media.IsEnabled);
            await OpenAsync("before-skin", media, layout, SwitchSkinAsync);
            var prior = HomeMotion.PreferenceLevel;
            var priorGpu = HomeMotion.GpuPreferenceEnabled;
            try
            {
                await LayoutSettingsAsync(page, "界面");
                var controls = await ShowAnimationControlsAsync(page);
                var gpu = ui.GpuAnimationsEnabled;
                foreach (var next in new[] { UiAnimationLevel.Reduced, UiAnimationLevel.Off, UiAnimationLevel.Full })
                {
                    await SelectAnimationLevelAsync(controls.Combo, next);
                    await WaitForSettingsSettledAsync(page);
                    Require(ui.AnimationLevel == next && HomeMotion.PreferenceLevel == next && ui.GpuAnimationsEnabled == gpu
                        && HomeMotion.EffectiveLevel == (HomeMotion.SystemAnimationsEnabled ? next : UiAnimationLevel.Off)
                        && !fixture.SettingsService.HasUnsavedChanges && ReferenceEquals(controls.Combo, ReadAnimationControls(page).Combo),
                        "实际动画下拉未提交、未即时生效、改变旧值或重建了控件");
                    var tag = "motion-" + next.ToString().ToLowerInvariant();
                    await TakeAsync(tag + "-closed", controls.Combo, controls.Alignment);
                    await OpenAsync(tag + "-open", controls.Combo, controls.Alignment);
                }
            }
            finally { HomeMotion.ApplyPreference(prior, priorGpu); }
        }

        async Task SwitchSkinAsync()
        {
            var selected = media.SelectedItem;
            var active = media.ContainerFromIndex(0);
            var restore = ThemeHost.Capture();
            var requested = _root.RequestedTheme;
            try
            {
                ThemeHost.Apply(new UiSettings
                {
                    AppearanceMode = "light",
                    Appearance = new() { Shared = new UiAppearanceProfile { Background = "#E4EDF8" } }
                });
                _root.RequestedTheme = ElementTheme.Light;
                await UntilAsync(() => media.ActualTheme == ElementTheme.Light);
                await TakeAsync("during-skin", media, layout);
                Require(SameOpenItem(), "换肤时下拉关闭或选择、容器身份改变");
            }
            finally
            {
                restore();
                _root.RequestedTheme = requested;
            }
            await UntilAsync(() => media.ActualTheme == ElementTheme.Dark);
            await TakeAsync("returned-skin", media, layout);
            Require(SameOpenItem(), "恢复换肤时下拉关闭或选择、容器身份改变");

            bool SameOpenItem() => media.IsDropDownOpen && ui.CarouselMedia == CarouselMediaType.All
                && ReferenceEquals(selected, media.SelectedItem) && ReferenceEquals(active, media.ContainerFromIndex(0));
        }

        async Task OpenAsync(string label, ComboBox combo, ComboBox neighbor, Func<Task>? whileOpen = null)
        {
            var owner = new ComboBoxAutomationPeer(combo);
            var dropdown = owner.GetPattern(PatternInterface.ExpandCollapse) as IExpandCollapseProvider
                ?? throw new InvalidOperationException("下拉选择缺少 UIA ExpandCollapse");
            Require(combo.Focus(FocusState.Keyboard), "下拉选择未取得键盘焦点");
            dropdown.Expand();
            try
            {
                await UntilAsync(() => combo.IsDropDownOpen && combo.ContainerFromIndex(combo.SelectedIndex)
                    is ComboBoxItem { IsLoaded: true, ActualHeight: > 0 });
                await TakeAsync(label, combo, neighbor);
                if (whileOpen is not null) await whileOpen();
            }
            finally
            {
                if (combo.IsDropDownOpen) dropdown.Collapse();
                GC.KeepAlive(owner);
            }
            await UntilAsync(() => !combo.IsDropDownOpen);
        }

        async Task TakeAsync(string label, ComboBox combo, ComboBox neighbor)
        {
            var key = prefix + "-" + label;
            check(key);
            await WritePerformanceEvidenceAsync(key + ".json", await CapturePickerSurfaceAsync(key, combo, page, neighbor));
            check(key);
        }
    }

    // 弹层可属于单独 HWND。保留模板坐标与 UIA 行坐标，不泄漏条目或自动化名称。
    private async Task<object> CapturePickerSurfaceAsync(string key, ComboBox combo, FrameworkElement host, ComboBox? neighbor = null,
        SettingsWindow? settingsWindow = null)
    {
        var window = _window ?? throw new InvalidOperationException("下拉取证窗口不存在");
        Require(_options.ProbeShell && _options.AnonymousProbe && (!_options.InspectShell || _inspectSelectionSurfaces || _inspectMoreFormsReference
                || _inspectSelectionHosts || _inspectSelectionInput)
            && _options.Screen == ScreenPlacement.Primary && !DualScreenProbe.IsSecondary && !DualScreenProbe.IsPaired && key.Length > 0
            && key.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '-'), "下拉取证仅接受匿名独立主屏和固定文件名");
        var handle = settingsWindow?.Handle ?? window.Handle;
        var surfaceRoot = settingsWindow is null ? _root : (FrameworkElement)Get<Window>(settingsWindow, "_window").Content;
        var display = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(handle);
        bool Front() => Native.GetForegroundWindow() == handle && Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(display,
            Microsoft.UI.Windowing.DisplayAreaFallback.Nearest).IsPrimary && surfaceRoot.XamlRoot is { IsHostVisible: true };
        var open = combo.IsDropDownOpen;
        var index = combo.SelectedIndex;
        var selected = combo.SelectedItem;
        var popup = typeof(Control).GetMethod("GetTemplateChild", BindingFlags.Instance | BindingFlags.NonPublic)?.Invoke(combo, ["Popup"]) as Popup
            ?? throw new InvalidOperationException("原生下拉缺少 Popup");
        await UntilAsync(() => popup.IsOpen == open && (!open || popup.Child is not null && Descendants(popup.Child)
            .OfType<ComboBoxItem>().Any(i => i.IsLoaded && i.ActualHeight > 0)));
        await WaitForDiagnosticsFrameAsync();
        var foregroundBefore = Front();
        var beforeFocus = FocusManager.GetFocusedElement(surfaceRoot.XamlRoot);
        var before = Bounds(combo, surfaceRoot);
        var child = popup.Child;
        Require(foregroundBefore && host.IsLoaded && combo.IsLoaded && combo.XamlRoot == surfaceRoot.XamlRoot && combo.IsDropDownOpen == open
            && before.Width > 0 && before.Height > 0 && before.Left >= -1 && before.Top >= -1 && before.Right <= surfaceRoot.ActualWidth + 1
            && before.Bottom <= surfaceRoot.ActualHeight + 1, key + " 取证前窗口、宿主、展开状态或边界错误");
        Popup[] allowed = host is SettingsPage ? [] : PopupContaining(host);
        if (open) allowed = [.. allowed, popup];
        var file = key + "-screen.png";
        if (settingsWindow is null) await SaveProbeScreenAsync(file, allowed);
        else
        {
            await Task.Delay(300);
            Require(ReferenceEquals(settingsWindow.Page, host) && Front() && popup.IsOpen == open
                && (!open || popup.XamlRoot == surfaceRoot.XamlRoot) && !VisualTreeHelper.GetOpenPopupsForXamlRoot(surfaceRoot.XamlRoot)
                    .Any(element => !IsFocusVisualPopup(element) && !allowed.Contains(element)), key + " 正式设置窗出现其他浮层或失焦");
            await CompositionPlaybackProbe.SaveSettingsScreenAsync(handle, surfaceRoot, Path.Combine(_options.Paths.LogDirectory, file),
                allowOwnedPopups: open);
        }
        var foregroundAfter = Front();
        var focus = FocusManager.GetFocusedElement(surfaceRoot.XamlRoot);
        Require(foregroundAfter && host.IsLoaded && combo.IsLoaded && combo.XamlRoot == surfaceRoot.XamlRoot && combo.IsDropDownOpen == open
            && combo.SelectedIndex == index && ReferenceEquals(selected, combo.SelectedItem) && ReferenceEquals(beforeFocus, focus)
            && popup.IsOpen == open && (!open || ReferenceEquals(child, popup.Child)) && before.Equals(Bounds(combo, surfaceRoot)),
            key + " 取证期间窗口、选择、焦点、位置或弹层变化");
        Border? card = null;
        for (DependencyObject? node = combo; node is not null; node = VisualTreeHelper.GetParent(node))
            if (node is Border { Name: "SettingsSectionCard" } found) { card = found; break; }
        // 基础字号只缩放主动接入排版的文字角色。原生选框与弹层条目另读，不能拿它们推断设置行字号。
        var rowLabel = host is SettingsPage && card is not null
            ? Descendants(card).OfType<TextBlock>().FirstOrDefault(text => text.IsLoaded && text.ActualWidth > 0
                && text.ActualHeight > 0 && text.Text == "轮播图用什么媒体") : null;
        if (host is SettingsPage && !key.Contains("-motion-", StringComparison.Ordinal))
        {
            var large = key.Contains("-large-", StringComparison.Ordinal);
            Require(ThemeHost.CurrentProfile.FontSize == (large ? 20 : 14) && rowLabel is not null
                && Math.Abs(rowLabel.FontSize - (large ? 15d * 20 / 14 : 15d)) < 0.1, key + " 轮播设置行字号未生效");
        }
        var surface = !open ? null : child is Border { Name: "PopupBorder" } border ? border : Descendants(child!).OfType<Border>()
            .First(element => element.Name == "PopupBorder");
        var items = surface is null ? Array.Empty<object>() : Descendants(surface).OfType<ComboBoxItem>()
            .Where(item => item.IsLoaded && item.ActualWidth > 0 && item.ActualHeight > 0).Select(Row).ToArray();
        Require(!open || items.Length > 0, key + " 展开后没有实际可见行");
        var backdropElement = surface is null ? null : Descendants(surface).OfType<SystemBackdropElement>().SingleOrDefault();
        var material = backdropElement?.SystemBackdrop ?? popup.SystemBackdrop;
        var veil = (backdropElement?.Parent as Grid)?.Children.OfType<Border>().SingleOrDefault();
        return new
        {
            key,
            file,
            open,
            index,
            count = combo.Items.Count,
            foregroundBefore,
            foregroundAfter,
            profileSize = ThemeHost.CurrentProfile.FontSize,
            rowLabelSize = rowLabel?.FontSize,
            rowLabelRect = rowLabel is null ? null : Box(Bounds(rowLabel, surfaceRoot)),
            theme = ThemeHost.Current.IsDark ? "dark" : "light",
            themeId = ThemeHost.Current.Id,
            scale = surfaceRoot.XamlRoot.RasterizationScale,
            client = Box(new Rect(0, 0, surfaceRoot.ActualWidth, surfaceRoot.ActualHeight)),
            combo = Closed(combo),
            neighbor = neighbor is null ? null : Closed(neighbor),
            card = card is null ? null : Frame(card),
            popup = surface is null ? null : Frame(surface),
            backdropTarget = backdropElement?.GetType().Name,
            backdrop = material?.GetType().Name,
            micaKind = (material as MicaBackdrop)?.Kind.ToString(),
            veil = Paint(veil?.Background),
            backdropRect = backdropElement is null ? null : Box(Bounds(backdropElement, surfaceRoot)),
            constrainToRoot = popup.ShouldConstrainToRootBounds,
            items
        };

        object Closed(ComboBox control)
        {
            var frame = Descendants(control).OfType<Border>().Single(element => element.Name == "Background");
            return new
            {
                rect = Box(Bounds(control, surfaceRoot)),
                frame = Frame(frame),
                index = control.SelectedIndex,
                open = control.IsDropDownOpen,
                enabled = control.IsEnabled,
                focused = ReferenceEquals(focus, control),
                focusState = control.FocusState.ToString(),
                fontSize = control.FontSize,
                foreground = Paint(control.Foreground),
                theme = control.ActualTheme.ToString()
            };
        }

        object Row(ComboBoxItem item)
        {
            var root = Descendants(item).OfType<Grid>().First(element => element.Name == "LayoutRoot");
            var states = VisualStateManager.GetVisualStateGroups(root).Select(group => group.CurrentState?.Name).ToArray();
            var label = Descendants(root).OfType<TextBlock>().FirstOrDefault(block => block.Name != "CheckGlyph" && block.Text.Length > 0);
            var markers = Descendants(root).OfType<FrameworkElement>().Where(element => element.Name is "CheckGlyph" or "Pill")
                .Select(element => new
                {
                    name = element.Name,
                    rect = Box(Bounds(element, surfaceRoot)),
                    opacity = element.Opacity,
                    visible = element.Visibility == Visibility.Visible,
                    paint = Paint(element switch
                    {
                        TextBlock text => text.Foreground,
                        Microsoft.UI.Xaml.Shapes.Shape shape => shape.Fill,
                        Border mark => mark.Background,
                        _ => null
                    })
                }).ToArray();
            var peer = FrameworkElementAutomationPeer.CreatePeerForElement(item);
            return new
            {
                index = combo.IndexFromContainer(item),
                selected = item.IsSelected,
                enabled = item.IsEnabled,
                focused = ReferenceEquals(focus, item),
                focusState = item.FocusState.ToString(),
                states,
                rect = Box(Bounds(item, surfaceRoot)),
                uia = peer is null ? null : Box(peer.GetBoundingRectangle()),
                layout = Box(Bounds(root, surfaceRoot)),
                background = Paint(root.Background),
                foreground = Paint(item.Foreground),
                markers,
                text = label is null ? null : new { rect = Box(Bounds(label, surfaceRoot)), size = label.FontSize, color = Paint(label.Foreground) }
            };
        }

        object Frame(Border frame) => new
        {
            rect = Box(Bounds(frame, surfaceRoot)),
            opacity = frame.Opacity,
            background = Paint(frame.Background),
            border = Paint(frame.BorderBrush),
            radius = new[] { frame.CornerRadius.TopLeft, frame.CornerRadius.TopRight, frame.CornerRadius.BottomRight, frame.CornerRadius.BottomLeft },
            shadow = frame.Shadow?.GetType().Name,
            translation = Translation(frame)
        };
        // 官方 ComboBox 在打开时对 Popup 子元素 ApplyElevationEffect：挂 ThemeShadow 并给 Z 轴抬升。
        // 这里读元素实际值；没有则记录 null，不在探针里补造。
        static object Translation(UIElement element)
        {
            try
            {
                Vector3 value = element.Translation;
                return new { x = value.X, y = value.Y, z = value.Z };
            }
            catch (Exception error) when (error is COMException or InvalidCastException or NotSupportedException)
            {
                return new { error = error.GetType().Name, message = error.Message };
            }
        }
        static object Box(Rect rect) => new { x = rect.X, y = rect.Y, width = rect.Width, height = rect.Height };
        static object? Paint(Brush? brush) => brush is null ? null : new
        {
            kind = brush.GetType().Name,
            opacity = brush.Opacity,
            argb = brush is SolidColorBrush { Color: var c } ? $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}" : null
        };
    }
}
