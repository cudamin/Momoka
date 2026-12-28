using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Shell.Interop;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private bool _inspectSelectionHosts;
    private static readonly string[] SelectionHostVariants = ["dark", "light", "blue", "separate", "large"];

    private async Task InspectSelectionHostsAsync()
    {
        Require(_options.InspectShell && !_inspectSelectionHosts, "设置双宿主仅限独立检查台");
        _inspectSelectionHosts = true;
        try { await SelectionHostsAsync(); }
        finally { _inspectSelectionHosts = false; }
    }

    private async Task SelectionHostsAsync()
    {
        Require(_options.ProbeShell && _options.AnonymousProbe && _options.InspectShell == _inspectSelectionHosts
            && _options.Screen == ScreenPlacement.Primary && !DualScreenProbe.IsPaired && !DualScreenProbe.IsSecondary,
            "设置双宿主需要独立匿名主屏");
        using var motion = new ProbeMotionScope();
        var restore = ThemeHost.Capture();
        var requested = _root.RequestedTheme;
        var stage = "foreground";
        try
        {
            await UntilAsync(() => Native.GetForegroundWindow() == _window!.Handle, attempts: 1200);
            foreach (var theme in SelectionHostVariants)
            {
                stage = "inline-" + theme;
                await InlineSettingsHostAsync(theme);
            }
            foreach (var theme in SelectionHostVariants)
            {
                stage = "window-" + theme;
                await SettingsOpeningAsync(inspect: false, selectionTheme: theme);
            }
            stage = "complete";
        }
        finally
        {
            restore();
            _root.RequestedTheme = requested;
            await WritePerformanceEvidenceAsync("selection-hosts.json", new
            {
                stage,
                process = Environment.ProcessId,
                inspect = _inspectSelectionHosts,
                variants = SelectionHostVariants
            });
        }
    }

    private void PrepareSelectionHost(UiSettings ui, string theme)
    {
        Require(SelectionHostVariants.Contains(theme), "设置双宿主只接受固定主题");
        ui.ShowHomeBanner = true;
        ui.CarouselLayout = CarouselLayout.Store;
        ui.CarouselMedia = CarouselMediaType.All;
        ui.CarouselSource = CarouselSource.Random;
        ui.CarouselCount = 9;
        ApplySelectionAppearance(ui, theme);
    }

    // 正式设置窗、ShellPage 页内回退和裸岛三者的底材不同。这里不手绘任何代替底色。
    private async Task CaptureSelectionHostAsync(SettingsPage page, UiSettings ui, string variant, ShellPage? shell, SettingsWindow? settings)
    {
        var island = _window!;
        var official = settings is null ? null : Get<Window>(settings, "_window");
        var root = official is null ? _root : (FrameworkElement)official.Content;
        var handle = settings?.Handle ?? island.Handle;
        var kind = settings is null ? "inline" : "window";
        var prefix = "selection-" + kind + "-" + variant;
        var theme = variant is "light" or "separate" ? "light" : "dark";
        var lost = false;
        var active = false;
        var stage = "foreground";
        void OnWindow(object sender, WindowActivatedEventArgs args)
        {
            if (active && args.WindowActivationState == WindowActivationState.Deactivated) lost = true;
        }
        void OnIsland(bool focused)
        {
            if (active && !focused) lost = true;
        }
        bool Front() => handle != IntPtr.Zero && Native.GetForegroundWindow() == handle && page.IsLoaded
            && root.XamlRoot is { IsHostVisible: true } && page.XamlRoot == root.XamlRoot && !lost;
        Require(shell is null ? settings is not null && ReferenceEquals(page, settings.Page) : settings is null
            && !shell.SettingsWindowState.Created && ReferenceEquals(page, shell.SettingsRoot), "不是目标正式窗口或页内回退");
        if (official is null) island.FocusChanged += OnIsland;
        else official.Activated += OnWindow;
        try
        {
            await UntilAsync(Front, attempts: 1200);
            active = true;
            await LayoutSettingsAsync(page, "主页");
            var section = page.ViewModel.Sections.Single(item => item.Category == "主页" && item.Title == "轮播图");
            var rows = Descendants(page).OfType<ItemsControl>().Single(c => ReferenceEquals(c.ItemsSource, section.Rows));
            await WaitForSettingsRowsLoadedAsync(page, rows);
            var layout = SettingsControl<ComboBox>(rows, "轮播图版式");
            var media = SettingsControl<ComboBox>(rows, "轮播图用什么媒体");
            var banner = SettingsControl<ToggleSwitch>(rows, "显示主页轮播大图");
            var number = SettingsControl<NumberBox>(rows, "轮播图张数");
            var input = Descendants(number).OfType<TextBox>().Single(t => t.Name == "InputBox");
            var frame = Descendants(input).OfType<Border>().Single(b => b.Name == "BorderElement");
            Require(layout.SelectedItem is SettingChoice { Label: "商店版式" } && media.SelectedItem is SettingChoice { Label: "全部媒体" }
                && number.Value == 9 && input.Text.Length == 1 && banner.Focus(FocusState.Keyboard), "正式设置宿主夹具或焦点不符");
            await TakeAsync("closed");
            var owner = new ComboBoxAutomationPeer(media);
            var dropdown = owner.GetPattern(PatternInterface.ExpandCollapse) as IExpandCollapseProvider
                ?? throw new InvalidOperationException("正式设置宿主的下拉缺少 UIA ExpandCollapse");
            Require(media.Focus(FocusState.Keyboard), "正式设置宿主下拉无法聚焦");
            dropdown.Expand();
            try
            {
                await UntilAsync(() => media.IsDropDownOpen && media.ContainerFromIndex(0) is ComboBoxItem { IsLoaded: true, ActualHeight: > 0 });
                await TakeAsync("open");
                if (variant == "dark") await SwitchThemeAsync();
            }
            finally
            {
                if (media.IsDropDownOpen) dropdown.Collapse();
                GC.KeepAlive(owner);
            }
            await UntilAsync(() => !media.IsDropDownOpen);
            Require(input.Focus(FocusState.Keyboard), "正式设置宿主数字框无法聚焦");
            await TakeAsync("focused");
            Require(banner.Focus(FocusState.Keyboard), "正式设置宿主无法移走数字框焦点");
            await TakeAsync("returned");
            stage = "complete";

            // 从已开的深色框切到浅色再复原，全程核对同一条目、同一宿主和选择。
            async Task SwitchThemeAsync()
            {
                var current = media.SelectedItem;
                var first = media.ContainerFromIndex(0);
                var restore = ThemeHost.Capture();
                var requested = _root.RequestedTheme;
                try
                {
                    stage = "during-skin";
                    ApplySelectionAppearance(new UiSettings(), "separate");
                    await UntilAsync(() => media.ActualTheme == ElementTheme.Light && layout.ActualTheme == ElementTheme.Light);
                    Require(SameSelection(), prefix + " 换肤后下拉关闭、失焦或换项");
                    await TakeAsync("during-skin");
                    Require(SameSelection(), prefix + " 换肤取证后下拉关闭、失焦或换项");
                }
                finally
                {
                    restore();
                    _root.RequestedTheme = requested;
                }
                stage = "returned-skin";
                await UntilAsync(() => media.ActualTheme == ElementTheme.Dark && layout.ActualTheme == ElementTheme.Dark);
                Require(SameSelection(), prefix + " 恢复配色后下拉关闭、失焦或换项");
                await TakeAsync("returned-skin");
                Require(SameSelection(), prefix + " 恢复配色取证后下拉关闭、失焦或换项");

                bool SameSelection() => Front() && media.IsDropDownOpen && media.SelectedIndex == 0
                    && first is ComboBoxItem { IsLoaded: true } && ReferenceEquals(current, media.SelectedItem)
                    && ReferenceEquals(first, media.ContainerFromIndex(0));
            }

            async Task TakeAsync(string label)
            {
                stage = label;
                var key = prefix + "-" + label;
                var focused = label == "focused";
                var frameTheme = label == "during-skin" ? "light" : theme;
                var opened = label is "open" or "during-skin" or "returned-skin";
                await UntilAsync(() => ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), input) == focused);
                Require(Front() && media.IsDropDownOpen == opened, key + " 拍照前宿主或展开状态变化");
                var surface = await CapturePickerSurfaceAsync(key, media, page, layout, settings);
                var rect = Bounds(frame, root);
                Require(Front() && ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), input) == focused
                    && rect.Left >= 0 && rect.Top >= 0 && rect.Right <= root.ActualWidth + 1 && rect.Bottom <= root.ActualHeight + 1
                    && ui.CarouselMedia == CarouselMediaType.All && ui.CarouselLayout == CarouselLayout.Store && number.Value == 9
                    && input.Text.Length == 1 && ThemeHost.Current.IsDark == (frameTheme == "dark"), key + " 宿主、焦点、数字框或设置改变");
                var canvas = shell is null ? Get<SolidColorBrush>(settings!, "_canvas") : Get<Grid>(shell, "ContentHost").Background as SolidColorBrush;
                var state = Descendants(input).OfType<FrameworkElement>().SelectMany(VisualStateManager.GetVisualStateGroups)
                    .Single(group => group.Name == "CommonStates" && group.States.Any(s => s.Name == "Focused"));
                await WritePerformanceEvidenceAsync(key + ".json", new
                {
                    kind,
                    variant,
                    theme = frameTheme,
                    surface,
                    canvas = canvas?.Color.ToString(),
                    canvasAlpha = canvas?.Color.A,
                    micaAssigned = settings?.BackdropState.Mica,
                    islandConnected = shell is null ? (bool?)null : island.BackdropConnected,
                    transparency = ThemeHost.TransparencyEnabled,
                    field = new
                    {
                        focused,
                        state = state.CurrentState?.Name,
                        enabled = input.IsEnabled,
                        rect = new { x = rect.X, y = rect.Y, width = rect.Width, height = rect.Height },
                        fill = (frame.Background as SolidColorBrush)?.Color.ToString(),
                        border = (frame.BorderBrush as SolidColorBrush)?.Color.ToString()
                    }
                });
            }
        }
        finally
        {
            if (official is null) island.FocusChanged -= OnIsland;
            else official.Activated -= OnWindow;
            await WritePerformanceEvidenceAsync(prefix + "-foreground.json", new { kind, variant, theme, stage, active, lost });
        }
    }
}
