using System.Text;
using CommunityToolkit.WinUI.Controls;
using Momoka.Configuration;
using Momoka.Shell.Presentation;
using Momoka.Shell.Views;
using Momoka.Theming;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task ResourceFilterContrastAsync()
    {
        using var fixture = await CreateFixture(FilterServer()).SelectDefaultAsync();
        fixture.Settings.MoviePilot.DirectSearchWithDefaultSites = true;
        await ConnectMoviePilotAsync(fixture);
        var restoreTheme = ThemeHost.Capture();
        var topMost = _window!.TopMost;
        var report = new StringBuilder();
        var failures = new List<string>();
        var geometry = new List<string>();
        var accessibility = new Windows.UI.ViewManagement.AccessibilitySettings();
        string[] states = ["PointerOver", "Pressed", "Normal"];
        string[] controls = ["flyout", "flyout-checked", "quick", "advanced", "choice", "checked", "all", "clear", "reset"];
        var samples = controls.SelectMany(control => states.Select(state => control + "-" + state)).Append("active");
        var pending = UiThemes.All.Select(theme => theme.Id).Append("light")
            .SelectMany(id => samples.Select(name => (id, name))).ToHashSet();
        await WithProbeFrameAsync(async frame =>
        {
            ThemeHost.Register(frame);
            var page = NavigateLibrary(frame, LibraryRequest.Search(fixture.Services));
            await LayoutAtClientSizeAsync(page, 1040, 880);
            Get<SearchSourceTabs>(page, "SourceTabs").SelectedIndex = 2;
            await LayoutAsync(page);
            await page.SubmitSearchAsync("筛选配色");
            var browser = Get<MoviePilotResourceBrowser>(page.MoviePilotResources!, "Browser");
            await UntilAsync(() => browser.ViewModel.Rows.Count == 20);
            try
            {
                _window.TopMost = true;
                foreach (var theme in UiThemes.All)
                {
                    ThemeHost.Apply(theme);
                    await CheckThemeAsync(theme.Id);
                }
                ThemeHost.Apply(new UiSettings { AppearanceMode = UiThemes.ModeLight, TransparencyEffects = ThemeHost.TransparencyEnabled });
                await CheckThemeAsync("light");
            }
            finally
            {
                browser.ClosePopups();
                _window.TopMost = topMost;
                restoreTheme();
                frame.Background = new SolidColorBrush(ThemeHost.ToColor(ThemeHost.Current.Colors.Window));
                await File.WriteAllTextAsync(Path.Combine(_options.Paths.LogDirectory, "search-contrast.txt"), report.ToString());
            }
            Require(pending.Count == 0, $"筛选配色缺测 {pending.Count} 项：" + string.Join("，", pending.Take(6)));
            Require(failures.Count == 0, $"筛选文字对比度不足 {failures.Count} 项：" + string.Join("，", failures.Take(6)));

            Require(geometry.Count == 0, $"筛选选项布局异常 {geometry.Count} 项：" + string.Join("，", geometry.Take(6)));

            async Task CheckThemeAsync(string id)
            {
                var theme = ThemeHost.Current;
                var colors = theme.Colors;
                frame.Background = new SolidColorBrush(ThemeHost.ToColor(colors.Window));
                await LayoutAsync(page);
                var picker = Get<MoviePilotResourceFacetPicker>(browser, "SeasonFilter");
                var drop = Get<DropDownButton>(picker, "OpenFacet");
                var expander = Get<Button>(browser, "FilterExpander");
                var flyout = Get<Flyout>(picker, "ChoicesFlyout");
                var options = (FrameworkElement)flyout.Content;
                var prefix = "search-contrast-" + id;
                report.AppendLine($"theme={id} dark={theme.IsDark} raster={page.XamlRoot.RasterizationScale} highContrast={accessibility.HighContrast} transparency={ThemeHost.TransparencyEnabled}");
                ((IExpandCollapseProvider)FrameworkElementAutomationPeer.CreatePeerForElement(drop).GetPattern(PatternInterface.ExpandCollapse)).Expand();
                await UntilAsync(() => flyout.IsOpen && options.IsLoaded && Choices(options).Length == 20);
                var choices = Choices(options);
                await LayoutAsync(options);
                // 下拉允许纵向滚动，测量全部选项应以滚动内容的边界为准。
                var content = Descendants(options).OfType<ItemsControl>().Single(item => item.Name == "FacetChoices");
                var initial = choices.Select(item => (Bounds(item, content), Bounds(ChoiceLabel(item), content))).ToArray();
                Toggle(choices[0]);
                await UntilAsync(() => choices[0].IsChecked == true && browser.ViewModel.ActiveChoices.Count == 1);
                await LayoutAsync(options);
                foreach (var state in states)
                {
                    SetStates(state, choices);
                    await LayoutAsync(options);
                    Measure("flyout", state, choices[1], colors.Surface);
                    Measure("flyout-checked", state, choices[0], colors.Surface);
                    await SaveProbeScreenAsync(Screen("flyout", state), OpenMenuPopup());
                }
                InspectChoices("flyout", content);
                var moved = choices.Where((item, i) => !initial[i].Equals((Bounds(item, content), Bounds(ChoiceLabel(item), content)))).Count();
                report.AppendLine($"{id} flyout moved={moved}");
                if (moved != 0) geometry.Add($"{id}/flyout 移位 {moved}");
                flyout.Hide();
                await UntilAsync(() => !flyout.IsOpen);
                await LayoutAsync(browser);
                var tag = Descendants(Get<ItemsControl>(browser, "ActiveFilters")).OfType<Border>().Single(b => b.Name == "ActiveFilterTag");
                MeasureColor("active", ((Panel)tag.Child).Children.OfType<TextBlock>().Single().Foreground, tag.Background, colors.Window);
                foreach (var state in states)
                {
                    SetState(drop, state);
                    SetState(expander, state);
                    await LayoutAsync(browser);
                    Measure("quick", state, drop, colors.Surface);
                    Measure("advanced", state, expander, colors.Surface);
                    await SaveProbeScreenAsync(Screen("toolbar", state));
                }
                Press(expander);
                await UntilAsync(() => browser.AdvancedFilterDialog is { IsLoaded: true });
                var dialog = browser.AdvancedFilterDialog!;
                await LayoutAsync(dialog);
                var groups = Get<ItemsRepeater>(dialog, "DialogFacetGroups");
                var season = (FrameworkElement)groups.TryGetElement(browser.ViewModel.DialogFacets.IndexOf(browser.ViewModel.SeasonFacet))!;
                var reset = Get<Button>(dialog, "ResetAdvancedFilters");
                var all = Descendants(season).OfType<Button>().Single(b => b.Name == "SelectAllGroup");
                var clear = Descendants(season).OfType<Button>().Single(b => b.Name == "ClearGroup");
                choices = Choices(season);
                Require(choices[0].IsChecked == true && choices[1].IsChecked == false && clear.ActualWidth > 0, "下拉的选择未同步到弹窗");
                foreach (var state in states)
                {
                    SetStates(state, choices);
                    SetState(all, state);
                    SetState(clear, state);
                    SetState(reset, state);
                    await LayoutAsync(dialog);
                    Measure("choice", state, choices[1], colors.SurfaceAlt);
                    Measure("checked", state, choices[0], colors.SurfaceAlt);
                    Measure("all", state, all, colors.SurfaceAlt);
                    Measure("clear", state, clear, colors.SurfaceAlt);
                    Measure("reset", state, reset, colors.Surface);
                    await SaveProbeScreenAsync($"{prefix}-{state}-screen.png", PopupContaining(dialog));
                }
                InspectChoices("dialog", season);
                Press(clear);
                await UntilAsync(() => browser.ViewModel.ActiveChoices.Count == 0 && clear.Visibility == Visibility.Collapsed);
                Press(Descendants(dialog).OfType<Button>().Single(b => b.Name == "CloseButton"));
                await UntilAsync(() => browser.AdvancedFilterDialog is null);

                string Screen(string view, string state) => state == "Normal"
                    ? $"{prefix}-{view}-screen.png" : $"{prefix}-{view}-{state}-screen.png";

                static TextBlock ChoiceLabel(ToggleButton button) => ((Panel)button.Content).Children.OfType<TextBlock>().Single();

                void InspectChoices(string host, FrameworkElement root)
                {
                    var first = Bounds(choices[0], root);
                    var columns = choices.Count(item => Math.Abs(Bounds(item, root).Top - first.Top) < 1);
                    report.AppendLine($"{id} {host} count={choices.Length} columns={columns} root={root.ActualWidth}x{root.ActualHeight}");
                    if (choices.Length != 20 || (id == "light" && host == "dialog" && columns != 3))
                        geometry.Add($"{id}/{host} 数量或列数异常");
                    for (var i = 0; i < choices.Length; i++)
                    {
                        var button = choices[i];
                        var label = ChoiceLabel(button);
                        var mark = Descendants(button).OfType<FontIcon>().Single(icon => icon.Glyph == "\uE73E");
                        var rect = Bounds(button, root);
                        var text = Bounds(label, button);
                        var left = text.Left;
                        var right = button.ActualWidth - text.Right;
                        var radius = button.CornerRadius.TopLeft;
                        var selected = i == 0;
                        var tick = selected ? Bounds(mark, button) : default;
                        report.AppendLine($"{id} {host} {label.Text} box={rect} label={text} left={left:0.0} right={right:0.0} radius={radius:0.0} checked={button.IsChecked} mark={tick} gap={(selected ? left - tick.Right : 0):0.0}");
                        if (label.Text != $"S01E{20 - i:00}" || button.IsChecked != selected || (mark.Visibility == Visibility.Visible) != selected
                            || radius >= button.ActualHeight / 2 || left < 0 || right < 0 || Math.Abs(left - right) > 1
                            || text.Width <= 0 || text.Height <= 0 || text.Top < -1 || text.Bottom > button.ActualHeight + 1 || label.IsTextTrimmed
                            || rect.Left < -1 || rect.Right > root.ActualWidth + 1 || rect.Bottom > root.ActualHeight + 1
                            || (selected && (tick.Width <= 0 || tick.Left < 4 || left - tick.Right < 3)))
                            geometry.Add($"{id}/{host}/{label.Text}");
                    }
                }

                void Measure(string name, string state, ContentControl button, ThemeColor surface)
                {
                    var presenter = Descendants(button).OfType<ContentPresenter>().Single(p => p.Name == "ContentPresenter");
                    FrameworkElement root = button is DropDownButton
                        ? Descendants(button).OfType<Grid>().Single(g => g.Name == "RootGrid") : presenter;
                    var expected = name is "checked" or "flyout-checked" ? CheckedState(state) : state;
                    var actual = VisualStateManager.GetVisualStateGroups(root)
                        .SingleOrDefault(group => group.Name == "CommonStates")?.CurrentState?.Name;
                    Require(actual == expected, $"{id}/{name} 期望 {expected}，实际 {actual ?? "未找到 CommonStates"}");
                    // FontIcon 的模板内也有文字。只读内容面板的直接标签，纯文本按钮读呈现器。
                    var foreground = button.Content is Panel panel
                        ? panel.Children.OfType<TextBlock>().Single().Foreground : presenter.Foreground;
                    var background = root is Grid grid ? grid.Background : presenter.Background;
                    MeasureColor(name + "-" + state, foreground, background, surface);
                }

                void MeasureColor(string name, Brush foreground, Brush background, ThemeColor surface)
                {
                    Require(!accessibility.HighContrast, "高对比度使用系统底色，不能按普通色板合成筛选文字对比度");
                    Require(pending.Remove((id, name)), $"筛选取色重复或名称不符：{id}/{name}");
                    if (background is AcrylicBrush glass)
                    {
                        Require(name == "quick-Normal" && glass.FallbackColor == ThemeHost.ToColor(InputControlTheme.Glass(theme))
                            && glass.TintColor == glass.FallbackColor, $"{name} 筛选输入玻璃与主题回退色不符");
                        report.AppendLine($"{id} {name} background=acrylic-fallback");
                    }
                    var bg = Composite(background, surface);
                    var fg = Composite(foreground, bg);
                    var ratio = ThemeColor.Contrast(fg, bg);
                    report.AppendLine($"{id} {name} fg={fg} bg={bg} contrast={ratio:0.00}");
                    if (ratio < 4.5) failures.Add($"{id}/{name}={ratio:0.00}");
                }
            }
        }, restoreWindow: true);

        static ThemeColor Composite(Brush brush, ThemeColor surface)
        {
            var c = brush switch
            {
                SolidColorBrush solid => solid.Color,
                AcrylicBrush acrylic => acrylic.FallbackColor,
                _ => throw new InvalidOperationException($"筛选对比度未识别的画刷 {brush.GetType().Name}")
            };
            return surface.Mix(ThemeColor.Rgb(c.R, c.G, c.B), c.A / 255d * brush.Opacity);
        }

        static void SetStates(string state, ToggleButton[] choices)
        {
            SetState(choices[1], state);
            SetState(choices[0], CheckedState(state));
        }

        static string CheckedState(string state) => state == "Normal" ? "Checked" : "Checked" + state;

        static void SetState(Control control, string state) =>
            Require(VisualStateManager.GoToState(control, state, false), $"{control.Name} 缺少 {state} 状态");
    }
}
