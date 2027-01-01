using Microsoft.Extensions.DependencyInjection;
using Momoka.Configuration;
using Momoka.Infrastructure;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Momoka.Theming;
using Windows.Foundation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    /// <summary>从独立设置窗口操作生产控件。只替换系统字体目录，所有变更保存在本次匿名夹具里。</summary>
    private async Task SettingsAppearanceAsync(SettingsPage page, SettingsWindow window, Fixture fixture)
    {
        var settings = fixture.Settings;
        var ui = settings.Ui;
        var original = (ui.BackdropColor, ui.ControlBackgroundColor, settings.Playback.SubtitleFontFamily, settings.Danmaku.FontFamily);
        var log = Path.Combine(_options.Paths.LogDirectory, "settings-appearance-evidence.txt");
        var scroll = Get<ScrollViewer>(page, "SettingsScroll");
        var search = Get<AutoSuggestBox>(page, "SettingsSearchBox");
        var title = Get<TextBlock>(page, "AppearanceTitle");
        var host = Get<Window>(window, "_window");
        var contrast = new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;
        var scale = new Windows.UI.ViewManagement.UISettings().TextScaleFactor;
        Record($"DPI={page.XamlRoot.RasterizationScale * 96:0.##} 文字缩放={scale} 高对比度={contrast}");
        await LayoutSettingsAsync(page, "界面");
        var advanced = Descendants(page).OfType<ItemsControl>().Single(item => item.Name == "SettingsRowsList"
            && item.Tag is SettingSection { Category: "界面", Title: "高级" });
        Require(advanced.ActualHeight > 0 && page.MeasureThemeSwatches() is { Ok: true }, "高级分组或模式预览未显示");
        var appearanceSections = page.ViewModel.Sections
            .Where(section => section.Category == "界面" && section.DisplayTitle is "颜色与显示" or "高级").ToArray();
        Require(appearanceSections.Length == 2, "界面外观或高级分组缺失");
        var appearanceRows = appearanceSections.SelectMany(section => section.Rows).ToHashSet();
        Require(appearanceRows.Count == 11 && appearanceRows.All(row => row.DividerThickness.Top == 0), "分组缺行或默认出现行间分隔线");
        var transparency = Named<ToggleSwitch>(page, "透明效果");
        var initialTransparency = transparency.IsOn;
        var modes = Descendants(page).OfType<RadioButton>().Where(item => item.GroupName == "AppearanceMode").ToArray();
        Require(modes.Length == 3 && modes.All(button => !string.IsNullOrWhiteSpace(AutomationProperties.GetName(button))), "颜色模式缺项或未命名");
        var titleSize = title.FontSize;
        var label = Descendants(page).OfType<TextBlock>().First(text => text.Text == "颜色模式" && text.ActualHeight > 0);
        var note = Descendants(page).OfType<TextBlock>().First(text => text.Text.StartsWith("跟随系统时，", StringComparison.Ordinal));
        var bodySize = label.FontSize;
        var noteSize = note.FontSize;
        Require(titleSize > bodySize && bodySize > noteSize && label.IsTextScaleFactorEnabled, "标题、正文与辅助文字层级或文字缩放丢失");
        var presets = Named<ComboBox>(page, "主题预设");
        Require(presets.Items.Count == AppearancePresets.All.Count, "主题预设目录缺项");
        foreach (var preset in AppearancePresets.All)
        {
            await TopAsync();
            presets.SelectedItem = presets.Items.OfType<SettingChoice>().Single(choice => choice.Label == preset.Name);
            await UntilAsync(() => ui.Appearance.Shared.Preset == preset.Id);
            foreach (var dark in new[] { true, false })
            {
                await ModeAsync(dark ? "深色" : "浅色", dark ? UiThemes.ModeDark : UiThemes.ModeLight);
                Require(ThemeHost.Current.Colors == preset.For(dark).Colors, $"{preset.Name} 深色={dark} 配色没有应用");
                foreach (var row in appearanceRows.OfType<SettingColorRow>())
                {
                    var colors = preset.For(dark).Colors;
                    var expected = row.Label switch
                    {
                        "强调色" => colors.Accent,
                        "应用背景色" => colors.Window,
                        _ => colors.Text
                    };
                    Require(row.Color == expected.ToRgbHex() && row.EffectiveHex == row.Color, $"{preset.Name} 的{row.Label}与预设颜色不同步");
                }
                Require(presets.SelectedItem is SettingChoice selected && selected.Label == preset.Name, "预设下拉选择丢失");
                CheckPresetSwatch(presets, preset.For(dark).Colors);
                if (preset.Id is "catppuccin" or "everforest" or "github" or "matrix" or "rose-pine" or "tokyo-night")
                    await CaptureAsync($"preset-{preset.Id}-{(dark ? "dark" : "light")}");
            }
            var saved = new SettingsStore(fixture.Services.GetRequiredService<AppPaths>(), PassthroughSecretProtector.Instance).LoadStrict();
            Require(saved.Ui.Appearance.Shared.Preset == preset.Id, $"{preset.Name} 未保存到匿名设置");
            Record($"预设 {preset.Name} 深浅配色、Aa 色样、四段配色条、颜色行和保存重读通过");
        }
        var last = presets.Items.Count - 1;
        foreach (var (index, name, dark) in new[]
        {
            (0, "preset-list-light", false), (0, "preset-list-dark", true),
            (last / 2, "preset-list-middle-dark", true), (last, "preset-list-last-dark", true)
        })
        {
            if (ThemeHost.Current.IsDark != dark) await ModeAsync(dark ? "深色" : "浅色", dark ? UiThemes.ModeDark : UiThemes.ModeLight);
            presets.SelectedItem = presets.Items[index];
            presets.IsDropDownOpen = true;
            await LayoutSettingsAsync(page);
            var popup = VisualTreeHelper.GetOpenPopupsForXamlRoot(page.XamlRoot)
                .SelectMany(item => Descendants(item.Child)).OfType<ScrollViewer>()
                .Single(item => Descendants(item).OfType<ComboBoxItem>().Any(row => row.IsLoaded));
            popup.ChangeView(null, popup.ScrollableHeight * index / last, null, true);
            await LayoutSettingsAsync(page);
            var container = presets.ContainerFromIndex(index) as FrameworkElement
                ?? throw new InvalidOperationException("预设列表未生成目标行");
            container.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = 0.5 });
            await LayoutSettingsAsync(page);
            var bounds = container.TransformToVisual(popup).TransformBounds(new Rect(0, 0, container.ActualWidth, container.ActualHeight));
            Require(bounds.Height > 0 && bounds.Top >= -1 && bounds.Bottom <= popup.ActualHeight + 1, $"目标预设未完整进入列表视口 {bounds}");
            await CaptureAsync(name, popup: true);
            var paletteWidth = CheckPresetSwatch(container, AppearancePresets.All[index].For(dark).Colors);
            Record($"列表 {index + 1}/{presets.Items.Count} {AppearancePresets.All[index].Name} Aa 及配色条宽={paletteWidth:0.##}，滚动={popup.VerticalOffset:0.##}");
            presets.IsDropDownOpen = false;
            await LayoutSettingsAsync(page);
        }
        presets.SelectedItem = presets.Items.OfType<SettingChoice>().Single(choice => choice.Label == AppearancePresets.All[0].Name);
        await UntilAsync(() => ui.Appearance.Shared == new UiAppearanceProfile());
        foreach (var width in new[] { 1100, 760 })
        {
            await ResizeSettingsProbeWindowAsync(host, width, 760);
            await LayoutSettingsAsync(page);
            await TopAsync();
            Require(modes.All(item => Visible(item) && item.ActualWidth >= 89), "预览卡宽度不足或溢出");
            var rows = Descendants(page).OfType<ContentPresenter>().Where(item => item.Content is SettingRow row && appearanceRows.Contains(row)
                && item.ActualHeight > 0 && Visible(item)).ToArray();
            Record($"{width}×760 完整可见设置行={rows.Length} 模式宽度={string.Join(',', modes.Select(item => item.ActualWidth))} "
                + $"标题/正文/说明={titleSize:0.##}/{bodySize:0.##}/{noteSize:0.##}");
            await CaptureAsync($"dark-{width}");
            await ModeAsync("浅色", UiThemes.ModeLight);
            Require(!ThemeHost.Current.IsDark && ThemeHost.Current.Colors.Window == UiThemes.System(false).Colors.Window, "浅色没有使用系统浅色基底");
            await CaptureAsync($"light-{width}");
            await ModeAsync("跟随系统", UiThemes.ModeSystem);
            Record($"跟随系统实际深色={ThemeHost.Current.IsDark}");
            await CaptureAsync($"system-{width}");
            await ModeAsync("深色", UiThemes.ModeDark);
        }

        await ResizeSettingsProbeWindowAsync(host, 520, 760);
        await LayoutSettingsAsync(page);
        await TopAsync();
        Require(modes.All(Visible) && Box(modes[0]).Top > Box(note).Top && modes.All(item => item.ActualWidth >= 89),
            "极窄窗口中颜色模式没有排到说明下方，或预览被裁切");
        Record($"520×760 说明={Box(note)} 预览={Box(modes[0])} 至 {Box(modes[2])}");
        await CaptureAsync("dark-520");
        var narrowWidth = CheckPresetSwatch(presets, ThemeHost.Current.Colors);
        Record($"520×760 选中项配色条宽={narrowWidth:0.##}");
        await ResizeSettingsProbeWindowAsync(host, 760, 760);
        await LayoutSettingsAsync(page);
        Require(CheckPresetSwatch(presets, ThemeHost.Current.Colors) > narrowWidth, "预设配色条没有随窗口宽度调整");
        Record("从主页全局搜索常驻高级分组的界面基础字号");
        await LayoutSettingsAsync(page, "主页");
        Require(search.Focus(FocusState.Keyboard), "设置搜索不能聚焦");
        search.Text = "界面基础字号";
        await UntilAsync(() => page.ViewModel.SettingsSearchResults.FirstOrDefault()?.Label == search.Text);
        Require(page.SelectedCategory == "主页", "仅输入搜索词就切换分类");
        Invoke(Get<Button>(page, "SettingsSearchButton"));
        await UntilAsync(() => page.SelectedCategory == "界面" && advanced.ActualHeight > 0);
        await LayoutSettingsAsync(page);
        var size = Named<NumberBox>(advanced, "界面基础字号");
        try { await UntilAsync(() => Focused(size) && Visible(size)); }
        catch (TimeoutException) { throw new InvalidOperationException($"搜索字号未交接焦点，{page.SearchNavigationReading}，控件={Box(size)}，焦点={FocusManager.GetFocusedElement(page.XamlRoot)}"); }
        Record($"焦点进入字号框，{page.SearchNavigationReading}，视口内={Box(size)}");
        await CaptureAsync("search-size-760");
        search.Text = "";
        var separate = Named<ToggleSwitch>(advanced, "分别设置浅色和深色模式");
        await ToggleAsync(separate);
        Require(ui.Appearance.SeparateModes && ui.Appearance.Dark == ui.Appearance.Light, "首次开启没有复制共用偏好");
        Require(size.Focus(FocusState.Keyboard), "不能聚焦字号框");
        var range = Pattern<IRangeValueProvider>(size, PatternInterface.RangeValue);
        foreach (var value in new[] { 18, 20, 12 })
        {
            range.SetValue(value);
            await UntilAsync(() => ui.Appearance.Dark?.FontSize == value);
            await LayoutSettingsAsync(page);
            Require(Math.Abs(label.FontSize - bodySize * value / 14) < .01 && Math.Abs(note.FontSize - noteSize * value / 14) < .01
                && Math.Abs(title.FontSize - titleSize * value / 14) < .01 && Focused(size), "改字号后层级、缩放或焦点不正确");
            Require(Visible(size), "字号更新后焦点被挤出可视区域");
            Record($"字号={value} 标题/正文/说明={title.FontSize:0.##}/{label.FontSize:0.##}/{note.FontSize:0.##} 焦点保留={Focused(size)}");
            await CaptureAsync($"size-{value}-760");
        }
        var restore = Descendants(advanced).OfType<Button>().Single(item => item.Content is "恢复字号");
        Require(Visible(restore), "字号恢复按钮被裁切");
        Invoke(restore);
        await UntilAsync(() => size.Value == 14 && Math.Abs(label.FontSize - bodySize) < .01);
        var font = Named<TextBox>(advanced, "界面字体");
        var list = Named<ListView>(advanced, "界面字体");
        Require(font.Focus(FocusState.Keyboard), "无法进入字体搜索");
        await UntilAsync(() => Focused(font) && list.Visibility == Visibility.Visible && font.Text.Length == 0);
        font.Text = "Segoe UI";
        await UntilAsync(() => font.Text == "Segoe UI" && list.Items.Count > 1);
        // ListView 本身不是键盘停靠点，只有布局完成后的候选项才能获得键盘焦点。
        await LayoutAsync(list);
        var currentFont = list.Items.OfType<FontOption>().Single(item => item.Name == UiAppearanceProfile.DefaultFamily);
        var currentItem = await FontItemAsync(currentFont);
        Require(currentItem.Focus(FocusState.Keyboard), "当前字体项不能聚焦");
        await LayoutAsync(list);
        Require(Focused(currentItem) && list.Visibility == Visibility.Visible, "移入字体列表时提前收起");
        Require(size.Focus(FocusState.Keyboard), "不能从字体列表移到字号框");
        await UntilAsync(() => list.Visibility == Visibility.Collapsed && font.Text == UiAppearanceProfile.DefaultFamily);
        Require(ui.Appearance.Dark?.FontFamily == "", "放弃搜索时意外提交字体");
        Record("移入字体列表后离开，列表折叠并保留原字体");
        Require(font.Focus(FocusState.Keyboard), "字体搜索无法聚焦");
        await UntilAsync(() => Focused(font) && list.Visibility == Visibility.Visible && font.Text.Length == 0);
        font.Text = "Segoe UI";
        // 搜索时保留已选字体，目标按字体名称查找，不能假设列表只有一项或匹配项排在首位。
        await UntilAsync(() => font.Text == "Segoe UI" && list.Items.OfType<FontOption>().Any(item => item.Name == font.Text));
        var option = list.Items.OfType<FontOption>().Single(item => item.Name == "Segoe UI");
        var choice = await FontItemAsync(option);
        Record($"字体搜索 {font.Text}，可见列表含当前字体共 {list.Items.Count} 项");
        Require(choice.Focus(FocusState.Keyboard) && list.Visibility == Visibility.Visible, "从输入框移入字体列表时名单提前收起");
        await LayoutAsync(list);
        if (list.Items.Count == 2 && list.ContainerFromIndex(0) is ListViewItem first && list.ContainerFromIndex(1) is ListViewItem second)
        {
            var itemsHeight = first.ActualHeight + second.ActualHeight;
            Record($"两项字体候选高 {itemsHeight:0.##}，列表高 {list.ActualHeight:0.##}");
            Require(itemsHeight > 0 && list.ActualHeight <= itemsHeight + 16, "两项字体候选下方仍留有空白");
        }
        await CaptureAsync("font-picker-760");
        // 原生容器的 Peer 不提供 SelectionItem，使用列表的选择入口，依靠生产双向绑定提交。
        Require(Focused(choice) && ReferenceEquals(list.ItemFromContainer(choice), option) && font.Text == "Segoe UI",
            "候选与当前字体搜索词不符或焦点已移走");
        list.SelectedItem = option;
        await UntilAsync(() => ui.Appearance.Dark?.FontFamily == "Segoe UI" && list.Visibility == Visibility.Collapsed
            && font.Text == "Segoe UI" && ReferenceEquals(list.SelectedItem, option));
        Require(label.FontFamily.Source.StartsWith("Segoe UI, Microsoft YaHei UI", StringComparison.Ordinal), "界面字体未应用或缺少中文回退");
        var weight = Named<ComboBox>(advanced, "界面字重");
        weight.SelectedIndex = 2;
        await UntilAsync(() => ui.Appearance.Dark?.FontWeight == UiAppearanceProfile.SemiBold && label.FontWeight.Weight == 600);
        Record($"选中 {font.Text}，中文回退={label.FontFamily.Source}，正文粗细={label.FontWeight.Weight}");
        await ResizeSettingsProbeWindowAsync(host, 1100, 760);
        await BringAsync(weight);
        await CaptureAsync("font-1100");
        await TopAsync();
        await ModeAsync("浅色", UiThemes.ModeLight);
        Require(ui.Appearance.Light == new UiAppearanceProfile() && label.FontFamily.Source == UiAppearanceProfile.DefaultFamily, "浅色误用深色字体");
        await ModeAsync("深色", UiThemes.ModeDark);
        await BringAsync(separate);
        await ToggleAsync(separate);
        Require(!ui.Appearance.SeparateModes && label.FontFamily.Source == UiAppearanceProfile.DefaultFamily, "关闭分档没有恢复共用设置");
        await ToggleAsync(separate);
        Require(ui.Appearance.SeparateModes && font.Text == "Segoe UI", "重新分档未恢复深色字体");
        await TopAsync();
        if (transparency.IsOn) await ToggleAsync(transparency);
        Require(!ThemeHost.TransparencyEnabled, "关闭透明效果未生效");
        foreach (var (name, hex, read) in new (string, string, Func<UiAppearanceProfile, string>)[]
        {
            ("强调色", "#FFB45E", profile => profile.Accent), ("应用背景色", "#23182C", profile => profile.Background),
            ("主要文字颜色", "#FFFFFF", profile => profile.Foreground)
        })
        {
            var button = Named<Button>(page, name);
            var row = (SettingColorRow)button.Tag;
            var flyout = (Flyout)button.Flyout;
            var picker = (HtmlColorPicker)flyout.Content;
            var input = Get<TextBox>(picker, "HexBox");
            var done = Get<Button>(picker, "AppearanceColorComplete");
            var cancel = Get<Button>(picker, "AppearanceColorCancel");
            var reset = Get<Button>(picker, "AppearanceColorDefault");
            var originalColor = row.Color;
            Record($"打开{name}，原值={originalColor}");
            await OpenAsync();
            Require(input.Text == originalColor && input.ActualWidth >= 170, "HEX 原值、前缀或输入宽度不正确");
            foreach (var invalid in new[] { "#12", "##123456", "# 12345", "#1234567" })
            {
                input.Text = invalid;
                await LayoutAsync(picker);
                Require(!done.IsEnabled && Get<TextBlock>(picker, "AppearanceColorError").Text.Length > 0
                    && row.Color == originalColor && read(ui.Appearance.Dark!) == "", $"{name} 接受了无效颜色 {invalid}");
            }
            Record($"{name} 四种无效 HEX 均保留原色，完成按钮不可用");
            input.Text = "#000000";
            await UntilAsync(() => done.IsEnabled && row.Color == "#000000");
            Require(read(ui.Appearance.Dark!) == "" && row.IsEditing, "预览颜色提前写入");
            page.ViewModel.RefreshAppearance();
            Require(row.IsEditing && row.Color == "#000000" && flyout.IsOpen, "同档刷新打断了选色");
            if (name == "强调色")
            {
                Require(row.EffectiveHex != row.Color, "黑底黑色操作没有校正");
                await CaptureAsync("color-contrast-1100", popup: true);
            }
            await CloseAsync(() => Invoke(cancel));
            Require(row.Color == originalColor && read(ui.Appearance.Dark!) == "", "取消颜色后仍残留草稿");
            await OpenAsync();
            Require(input.Text == originalColor && done.IsEnabled, $"取消后重新打开{name}仍显示上次草稿或错误");
            Record($"{name} 取消后重新打开，原色={input.Text}，完成按钮可用");
            input.Text = hex;
            await UntilAsync(() => row.Color == hex && done.IsEnabled);
            await CloseAsync(() => Invoke(done));
            Require(read(ui.Appearance.Dark!) == hex, $"{name} 完成后未写入选定颜色");
            Require(ThemeHost.Current.Colors == AppearancePalette.Resolve(ui, true).Colors, "完成选色后未应用实际配色");
            Record($"{name} 已提交 {hex}，对比度调整后={row.EffectiveHex}");
            if (name != "强调色") continue;
            // 在浮层仍有草稿时更换活动档。用单选自动化接口触发，不靠指针点外自动关闭。
            await OpenAsync();
            input.Text = "#A0CDEF";
            await UntilAsync(() => row.Color == "#A0CDEF" && row.IsEditing);
            var light = modes.Single(item => AutomationProperties.GetName(item) == "浅色");
            await CloseAsync(() => Pattern<ISelectionItemProvider>(light, PatternInterface.SelectionItem).Select());
            Require(ui.AppearanceMode == UiThemes.ModeLight, "切换浅色模式未生效");
            Require(row.Color == UiThemes.System(false).Colors.Accent.ToRgbHex() && read(ui.Appearance.Dark!) == hex
                && read(ui.Appearance.Light!) == "", "切换模式时旧颜色草稿写入了其他档案");
            await ModeAsync("深色", UiThemes.ModeDark);
            Record("颜色草稿随换档丢弃，两档已确认颜色不变");
            await OpenAsync();
            Invoke(reset);
            await UntilAsync(() => row.Color == originalColor);
            await CloseAsync(flyout.Hide);
            Require(row.Color == hex, "离开选色器后默认色草稿未撤销");
            await OpenAsync();
            Invoke(reset);
            await UntilAsync(() => row.Color == originalColor);
            await CloseAsync(() => Invoke(done));
            Require(read(ui.Appearance.Dark!) == "", "确认默认色后仍有自定义颜色");
            await OpenAsync();
            input.Text = hex;
            await UntilAsync(() => row.Color == hex);
            await CloseAsync(() => Invoke(done));
            Require(read(ui.Appearance.Dark!) == hex, "恢复默认后再次选色没有提交");

            async Task CloseAsync(Action request)
            {
                // IsOpen 会在退场动画开始时变为 false。等关闭事件和内容卸载后再重开同一个拾色器。
                var closed = Pending<bool>();
                void OnClosed(object? sender, object args) => closed.TrySetResult(true);
                flyout.Closed += OnClosed;
                try
                {
                    request();
                    await closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    await UntilAsync(() => !flyout.IsOpen && !picker.IsLoaded && !row.IsEditing);
                }
                finally { flyout.Closed -= OnClosed; }
            }

            async Task OpenAsync()
            {
                Require(button.Focus(FocusState.Keyboard), $"无法聚焦{name}");
                Invoke(button);
                await UntilAsync(() => row.IsEditing && picker.IsLoaded && flyout.IsOpen);
                Require(input.Focus(FocusState.Keyboard), "HEX 框不能聚焦");
                await LayoutAsync(picker);
            }
        }
        Require(presets.SelectedItem is SettingChoice { Label: "自定义" }, "更改颜色后未显示自定义");
        CheckPresetSwatch(presets, ThemeHost.Current.Colors);
        await CaptureAsync("custom-1100");
        Require(original == (ui.BackdropColor, ui.ControlBackgroundColor, settings.Playback.SubtitleFontFamily, settings.Danmaku.FontFamily), "影响了详情、字幕或弹幕设置");
        var defaults = Descendants(advanced).OfType<Button>().Single(button => AutomationProperties.GetName(button).StartsWith("恢复当前外观", StringComparison.Ordinal));
        await BringAsync(defaults);
        Invoke(defaults);
        await UntilAsync(() => ui.Appearance.Dark == new UiAppearanceProfile() && ThemeHost.Current.Colors == UiThemes.Default.Colors);
        Require(!ui.TransparencyEffects && ui.AppearanceMode == UiThemes.ModeDark && ui.Appearance.SeparateModes, "重置更改了模式、分档或透明效果");
        if (initialTransparency) await ToggleAsync(transparency);
        await ToggleAsync(separate);
        await BringAsync(size);
        await CaptureAsync("advanced-1100");
        await TopAsync();
        Record("高级使用常驻分组，当前外观、透明效果与共用设置恢复通过");

        static double CheckPresetSwatch(FrameworkElement root, UiPalette colors)
        {
            var circle = Descendants(root).OfType<Border>().Single(item => item.Name == "PresetSwatch"
                && item.Visibility == Visibility.Visible && item.ActualWidth > 0);
            var letters = Descendants(circle).OfType<TextBlock>().Single(item => item.Name == "PresetSwatchText");
            Require(circle.ActualWidth >= 20 && Math.Abs(circle.ActualWidth - circle.ActualHeight) < 0.1
                && circle.CornerRadius.TopLeft >= circle.ActualWidth / 2, "主题配色预览不是可见圆形");
            Require(circle.Background is Microsoft.UI.Xaml.Media.SolidColorBrush background
                && background.Color == ThemeHost.ToColor(colors.Window)
                && letters.Text == "Aa" && letters.Foreground is Microsoft.UI.Xaml.Media.SolidColorBrush foreground
                && foreground.Color == ThemeHost.ToColor(colors.Accent), "Aa 配色预览未使用当前预设的背景与强调色");
            Require(!circle.IsHitTestVisible && AutomationProperties.GetAccessibilityView(circle)
                == Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw, "装饰色样截获输入或重复读屏");
            var palette = Descendants(root).OfType<Grid>().Single(item => item.Name == "PresetPalette" && item.Visibility == Visibility.Visible);
            var segments = palette.Children.OfType<Border>().OrderBy(item => Grid.GetColumn(item)).ToArray();
            var roles = new[] { colors.Window, colors.Surface, colors.Text, colors.Accent };
            Require(segments.Length == roles.Length && !palette.IsHitTestVisible && AutomationProperties.GetAccessibilityView(palette)
                == Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw, "预设配色条缺段或截获了输入");
            var left = palette.TransformToVisual(root).TransformPoint(new Point()).X;
            Require(palette.ActualWidth >= (root.ActualWidth > 250 ? 90 : 20) && left >= root.ActualWidth * .45
                && left + palette.ActualWidth <= root.ActualWidth + 1,
                $"预设配色条未在右侧完整显示，行宽={root.ActualWidth}，左={left}，条宽={palette.ActualWidth}");
            for (var index = 0; index < roles.Length; index++)
                Require(Grid.GetColumn(segments[index]) == index && segments[index].ActualWidth > 0
                    && segments[index].Background is SolidColorBrush brush && brush.Color == ThemeHost.ToColor(roles[index]),
                    $"预设配色条第 {index + 1} 段与实际颜色不符");
            return palette.ActualWidth;
        }

        async Task<ListViewItem> FontItemAsync(FontOption candidate)
        {
            list.ScrollIntoView(candidate);
            await UntilAsync(() => list.ContainerFromItem(candidate) is ListViewItem { ActualHeight: > 0 });
            var container = (ListViewItem)list.ContainerFromItem(candidate);
            await BringAsync(container);
            return container;
        }

        async Task ModeAsync(string name, string mode)
        {
            var button = modes.Single(button => AutomationProperties.GetName(button) == name);
            Require(button.Focus(FocusState.Keyboard), $"无法聚焦{name}");
            var previous = ThemeHost.Current.IsDark;
            Pattern<ISelectionItemProvider>(button, PatternInterface.SelectionItem).Select();
            await UntilAsync(() => button.IsChecked == true && ui.AppearanceMode == mode);
            await LayoutSettingsAsync(page);
            // 系统底材在 XAML 着色后仍会过渡，实屏采集留出深浅切换的合成时间。
            if (previous != ThemeHost.Current.IsDark) await Task.Delay(600);
            Require(Focused(button) && modes.Count(item => item.IsChecked == true) == 1
                && ThemeHost.Current.Colors == AppearancePalette.Resolve(ui, ThemeHost.Current.IsDark).Colors, $"{name} 焦点、单选状态或主题错误");
        }

        async Task ToggleAsync(ToggleSwitch item)
        {
            var old = item.IsOn;
            Pattern<IToggleProvider>(item, PatternInterface.Toggle).Toggle();
            await UntilAsync(() => item.IsOn != old);
            await LayoutAsync(page);
        }

        async Task TopAsync()
        {
            scroll.ChangeView(0, 0, null, disableAnimation: true);
            await UntilAsync(() => scroll.VerticalOffset < 1);
            await LayoutAsync(page);
        }

        async Task BringAsync(FrameworkElement target)
        {
            var position = Math.Clamp(scroll.VerticalOffset + Box(target).Top - scroll.ActualHeight * .45, 0, scroll.ScrollableHeight);
            scroll.ChangeView(0, position, null, disableAnimation: true);
            await UntilAsync(() => Visible(target));
            await LayoutAsync(page);
        }

        static T Pattern<T>(FrameworkElement item, PatternInterface pattern) where T : class =>
            FrameworkElementAutomationPeer.CreatePeerForElement(item)?.GetPattern(pattern) as T
                ?? throw new InvalidOperationException($"{item.GetType().Name} 没有 {pattern} 自动化接口");
        static void Invoke(Button button) => ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();
        static T Named<T>(DependencyObject root, string name) where T : FrameworkElement =>
            Descendants(root).OfType<T>().Single(item => AutomationProperties.GetName(item) == name);
        bool Focused(FrameworkElement target) => Descendants(target).Any(item => ReferenceEquals(item, FocusManager.GetFocusedElement(page.XamlRoot)));
        Rect Box(FrameworkElement item) => item.TransformToVisual(scroll).TransformBounds(new Rect(0, 0, item.ActualWidth, item.ActualHeight));
        bool Visible(FrameworkElement item)
        {
            var box = Box(item);
            return box.Width > 0 && box.Height > 0 && box.Left >= -1 && box.Right <= scroll.ActualWidth + 1
                && box.Top >= -1 && box.Bottom <= scroll.ActualHeight + 1;
        }
        void Record(string message) => File.AppendAllText(log, message + Environment.NewLine);
        async Task CaptureAsync(string stage, bool popup = false)
        {
            await WaitForDiagnosticsFrameAsync();
            // 读设置窗口里两组已加载的卡片，防止切换后字典更新了，控件却仍握着上一档画刷。
            var theme = ThemeHost.Current;
            var expected = contrast ? Windowing.CaptionAppearance.ReadSystem().Background
                : ui.TransparencyEffects ? Windows.UI.Color.FromArgb(theme.IsDark ? (byte)0x0D : (byte)0xB3, 255, 255, 255)
                : ThemeHost.ToColor(theme.Colors.SurfaceAlt);
            var lists = Descendants(page).OfType<ItemsControl>().Where(item => item.Name == "SettingsRowsList").ToArray();
            foreach (var section in appearanceSections)
            {
                var rows = lists.Single(item => ReferenceEquals(item.Tag, section));
                var card = VisualTreeHelper.GetParent(rows) as Border;
                var brush = card?.Background as SolidColorBrush;
                Require(card is { ActualWidth: > 100, ActualHeight: > 0 } && brush?.Color == expected,
                    $"{stage}/{section.DisplayTitle} 卡片底色应为 {expected}，实际 {brush?.Color.ToString() ?? "无实色画刷"}");
            }
            Record($"{stage} 两组卡片底色={expected} 透明效果={ui.TransparencyEffects}");
            await CompositionPlaybackProbe.SaveSettingsScreenAsync(window.Handle, (FrameworkElement)host.Content,
                Path.Combine(_options.Paths.LogDirectory, $"settings-appearance-{stage}-screen.png"), allowOwnedPopups: popup);
        }
    }
}
