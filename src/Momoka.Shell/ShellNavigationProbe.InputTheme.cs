using System.Reflection;
using System.Text;
using Momoka.Emby;
using Momoka.Shell.Views;
using Momoka.Theming;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    /// <summary>
    /// 复用设置搜索的隔离窗口，验证真实模板的背景和焦点线，并拍元数据表单。
    /// 只聚焦控件，不发送鼠标输入、不点保存、不调用真实服务器。
    /// </summary>
    private async Task InputThemeControlsAsync(SettingsPage page, UiTheme theme, int width,
        Func<string, FrameworkElement, Task> captureAsync)
    {
        var reads = new StringBuilder();
        try
        {
            var background = ThemeHost.ToColor(theme.Colors.Window);
            // 2026-11-28：卡片区的输入框与选择框改吃官方控件面（6% 白 / 浅色 70% 白），不再断言亚克力 tint。
            var controlFill = ThemeHost.ColorOf("Dark", "EgControlFillBrush")
                ?? throw new InvalidOperationException("官方控件面缺色");
            var border = ThemeHost.ToColor(theme.Colors.BorderStrong);
            foreach (var entry in InputControlTheme.Brushes)
                foreach (var dictionary in new[] { "Dark", "Light" })
                    Require(ThemeHost.ColorOf(dictionary, entry.Key) == ThemeHost.ToColor(entry.Pick(theme)),
                        $"{theme.Id}/{dictionary}/{entry.Key} 未由真实 ThemeHost 更新");

            await LayoutSettingsAsync(page, "主页");
            var search = Get<AutoSuggestBox>(page, "SettingsSearchBox");
            var searchInput = Descendants(search).OfType<TextBox>().Single();
            AssertRadius(search, "设置搜索外层");
            AssertRadius(searchInput, "设置搜索内层");
            await FocusAsync(searchInput, "设置搜索");
            await AssertTextBorderAsync(searchInput, "设置搜索");
            await captureAsync($"settings-search-focus-{theme.Id}-{width}", page);

            // 窄窗还存在分类 ComboBox；按业务行名称选同一控件，不能随布局改成验证分类选择器。
            var combo = Descendants(page).OfType<ComboBox>()
                .Single(control => AutomationProperties.GetName(control) == "轮播图用什么媒体");
            AssertControlFill(combo.Background, "闭合下拉框");
            await FocusAsync(combo, "闭合下拉框");
            var comboBorder = Descendants(combo).OfType<Border>().Single(control => control.Name == "Background");
            AssertRadius(combo, "闭合下拉框");
            Require(comboBorder.CornerRadius == new CornerRadius(10), "下拉框真实模板未接收设置圆角");
            AssertControlFill(comboBorder.Background, "聚焦下拉框");
            var comboHighlight = Descendants(combo).OfType<Border>().Single(control => control.Name == "HighlightBackground");
            Require(comboHighlight.BorderBrush is SolidColorBrush focusedCombo && focusedCombo.Color == border,
                $"{theme.Id} 下拉框键盘焦点仍使用主题色");

            Require(!TextFocusSettled(searchInput, TextFrame(searchInput)), "焦点检查没有拒绝已经离焦的搜索框");
            var searchFrame = TextFrame(searchInput);
            // 外层容器不绘制正文。离焦后核对正在显示的模板，保留上方聚焦时的窗口色与中性边线检查。
            await UntilAsync(() => searchFrame.Background is SolidColorBrush fill && fill.Color == controlFill);
            AssertControlFill(searchFrame.Background, "设置搜索退焦内框");
            Require(searchFrame.BorderBrush is SolidColorBrush restLine && restLine.Color == ThemeHost.ColorOf("Dark", "EgControlStrokeBrush"),
                $"{theme.Id}/{width} 设置搜索退焦描边仍与快捷键框不同");
            var number = Descendants(page).OfType<NumberBox>()
                .Single(control => AutomationProperties.GetName(control) == "轮播图张数");
            AssertControlFill(number.Background, "数字框外层");
            var numberInput = Descendants(number).OfType<TextBox>().Single(control => control.Name == "InputBox");
            AssertRadius(number, "数字框外层");
            AssertRadius(numberInput, "数字框内层");
            await FocusAsync(numberInput, "数字框");
            await AssertTextBorderAsync(numberInput, "数字框");
            await captureAsync($"settings-inputs-{theme.Id}-{width}", page);

            // 空白处按下走页面实际的焦点恢复入口，滚动区默认不在 Tab 顺序中。
            var scroll = Get<ScrollViewer>(page, "SettingsScroll");
            page.OnSettingsPointerPressed(scroll);
            try
            {
                await UntilAsync(() => ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), scroll)
                    && TextFrame(numberInput).Background is SolidColorBrush rest
                    && rest.Color == controlFill && !TextFocusSettled(numberInput, TextFrame(numberInput)));
            }
            catch (TimeoutException error)
            {
                throw new InvalidOperationException(
                    $"{theme.Id}/{width}/数字框 失焦后没有回到官方控件面；{Describe(numberInput, TextFrame(numberInput))}", error);
            }
            reads.AppendLine($"数字框失焦恢复：控件面={controlFill}");
            await captureAsync($"settings-inputs-restored-{theme.Id}-{width}", page);

            await LayoutSettingsAsync(page, "播放行为");
            var pathInput = Descendants(page).OfType<TextBox>().Single(control =>
                AutomationProperties.GetName(control) == "截图保存目录");
            AssertRadius(pathInput, "设置文本输入框");
            await FocusAsync(pathInput, "设置文本输入框");
            await AssertTextBorderAsync(pathInput, "设置文本输入框");
            await captureAsync($"settings-text-radius-{theme.Id}-{width}", page);
            await LayoutSettingsAsync(page, "主页");
            searchInput = Descendants(search).OfType<TextBox>().Single();

            var name = "猫与龙";
            var dialog = new MetadataDialog(new EmbyItem { Id = "offline-input-theme", Name = name, Type = EmbyItemType.Movie },
                new ItemMetadataEdit { Name = name })
            { XamlRoot = page.XamlRoot };
            ThemeHost.Register(dialog);
            var showing = dialog.ShowAsync();
            try
            {
                await UntilAsync(() => Get<TextBox>(dialog, "NameBox").ActualWidth > 0);
                var nameBox = Get<TextBox>(dialog, "NameBox");
                await FocusAsync(nameBox, "元数据名称");
                await AssertTextBorderAsync(nameBox, "元数据名称");
                Require(nameBox.Text == name, "聚焦更换主题改变了表单值");
                await captureAsync($"metadata-inputs-{theme.Id}-{width}", dialog);
            }
            finally
            {
                dialog.Hide();
                await showing;
            }

            // 同一正式控件用于快捷键设置；调用实际抓键入口，不发送组合键或持久化任何偏好。
            var capture = new ShortcutCaptureBox();
            var password = new PasswordBox { Header = "密码", Password = "offline-placeholder" };
            var inputs = new StackPanel { Spacing = 12 };
            inputs.Children.Add(password);
            inputs.Children.Add(capture);
            var inputDialog = new ContentDialog
            {
                Title = "离线输入样式",
                Content = inputs,
                CloseButtonText = "关闭",
                XamlRoot = page.XamlRoot
            };
            ThemeHost.Register(inputDialog);
            var inputShowing = inputDialog.ShowAsync();
            try
            {
                await UntilAsync(() => password.ActualWidth > 0);
                await FocusAsync(password, "密码框");
                var passwordBorder = Descendants(password).OfType<Border>().Single(control => control.Name == "BorderElement");
                AssertBackground(passwordBorder.Background, "密码框");
                Require(passwordBorder.BorderBrush is SolidColorBrush passwordFocus && passwordFocus.Color == border,
                    $"{theme.Id} 密码框仍包主题色");
                await FocusAsync(capture, "快捷键抓键框");
                Require(!capture.IsCapturing, "仅聚焦快捷键框就开始抓键");
                Call(capture, "StartCapture", FocusState.Keyboard);
                Call(capture, "StartCapture", FocusState.Keyboard);
                Require(capture.IsCapturing && capture.FocusState == FocusState.Keyboard, "抓键框未进入键盘录制");
                await LayoutAsync(capture);
                Require(capture.IsCapturing && capture.FocusState == FocusState.Keyboard,
                    $"{theme.Id}/{width} 快捷键框没有进入键盘抓键状态");
                var captureBorder = Get<Border>(capture, "ComboBorder");
                AssertBackground(captureBorder.Background, "快捷键抓键框");
                Require(captureBorder.BorderBrush is SolidColorBrush captureFocus && captureFocus.Color == border,
                    $"{theme.Id} 快捷键抓键框仍包主题色");
                await captureAsync($"shortcut-inputs-{theme.Id}-{width}", inputDialog);
            }
            finally
            {
                inputDialog.Hide();
                await inputShowing;
            }
            await FocusAsync(searchInput, "返回设置搜索");
            Require(!capture.IsCapturing, "关闭弹窗后抓键框仍在录制");

            void AssertBackground(Brush brush, string name)
            {
                Require(brush is SolidColorBrush solid && solid.Color == background, $"{theme.Id}/{name} 未使用侧边栏底色");
                reads.AppendLine($"{name}：背景={background}");
            }
            void AssertRadius(Control control, string name)
            {
                Require(control.CornerRadius == new CornerRadius(10), $"{theme.Id}/{width}/{name} 未使用设置页 10 DIP 圆角");
                if (control is TextBox text)
                    Require(TextFrame(text).CornerRadius == new CornerRadius(10), $"{name} 真实模板未接收设置圆角");
                reads.AppendLine($"{name}：圆角={control.CornerRadius}");
            }
            void AssertControlFill(Brush brush, string name)
            {
                Require(brush is SolidColorBrush solid && solid.Color == controlFill, $"{theme.Id}/{name} 未使用官方控件面");
                reads.AppendLine($"{name}：控件面={controlFill}");
            }
            async Task AssertTextBorderAsync(TextBox control, string name)
            {
                var frame = TextFrame(control);
                reads.AppendLine($"{name}：等待前 {Describe(control, frame)}");
                // Focus 成功与布局结束不代表 NumberBox 内部 InputBox 的 Focused storyboard 已经落定。
                // 不调用 GoToState 造状态；只等待实际焦点及原本要求的颜色、厚度同时成立。
                try { await UntilAsync(() => TextFocusSettled(control, frame)); }
                catch (TimeoutException error)
                {
                    throw new InvalidOperationException($"{theme.Id}/{width}/{name} 焦点样式未落定；期望边线={border}、厚度=1；{Describe(control, frame)}", error);
                }
                AssertBackground(frame.Background, name);
                Require(frame.BorderBrush is SolidColorBrush solid && solid.Color == border,
                    $"{theme.Id}/{width}/{name} 焦点线不是中性强边线；{Describe(control, frame)}");
                Require(frame.BorderThickness == new Thickness(1), $"{theme.Id}/{width}/{name} 焦点线四边厚度不是 1 DIP；{Describe(control, frame)}");
                reads.AppendLine($"{name}：{Describe(control, frame)}");
            }
            async Task FocusAsync(Control control, string name)
            {
                Require(control.Visibility == Visibility.Visible && Parents(control).OfType<FrameworkElement>()
                    .All(parent => parent.Visibility == Visibility.Visible), $"{theme.Id}/{width}/{name} 位于隐藏区域");
                if (Parents(control).OfType<ScrollViewer>().FirstOrDefault() is { } scroll)
                {
                    control.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
                    try { await UntilAsync(() => InViewport(control, scroll)); }
                    catch (TimeoutException error)
                    {
                        throw new InvalidOperationException($"{theme.Id}/{width}/{name} 没有完整进入视口；{Describe(control)}；视口={scroll.ActualWidth}×{scroll.ActualHeight}，偏移={scroll.VerticalOffset}", error);
                    }
                }
                Require(control.Focus(FocusState.Keyboard), $"{theme.Id}/{name} 未收到键盘焦点");
                await LayoutAsync(control);
                Require(ReferenceEquals(FocusManager.GetFocusedElement(control.XamlRoot), control),
                    $"{theme.Id}/{width}/{name} 焦点被其他控件截走；{Describe(control)}");
            }
            bool TextFocusSettled(TextBox control, Border frame) =>
                ReferenceEquals(FocusManager.GetFocusedElement(control.XamlRoot), control)
                && control.FocusState != FocusState.Unfocused
                && TextState(control) == "Focused"
                && frame.Background is SolidColorBrush fill && fill.Color == background
                && frame.BorderBrush is SolidColorBrush line && line.Color == border
                && frame.BorderThickness == new Thickness(1);

            static Border TextFrame(TextBox control) => Descendants(control).OfType<Border>()
                .Single(element => element.Name == "BorderElement");

            static string TextState(TextBox control) => Descendants(control).OfType<FrameworkElement>()
                .SelectMany(VisualStateManager.GetVisualStateGroups)
                .FirstOrDefault(group => group.Name == "CommonStates" && group.States.Any(state => state.Name == "Focused"))
                ?.CurrentState?.Name ?? "未找到";

            static bool InViewport(FrameworkElement control, ScrollViewer scroll)
            {
                var bounds = control.TransformToVisual(scroll).TransformBounds(
                    new Windows.Foundation.Rect(0, 0, control.ActualWidth, control.ActualHeight));
                return control.ActualWidth > 0 && control.ActualHeight > 0 && bounds.Left >= -1 && bounds.Top >= -1
                    && bounds.Right <= scroll.ActualWidth + 1 && bounds.Bottom <= scroll.ActualHeight + 1;
            }

            static IEnumerable<DependencyObject> Parents(DependencyObject child)
            {
                for (var parent = VisualTreeHelper.GetParent(child); parent is not null; parent = VisualTreeHelper.GetParent(parent))
                    yield return parent;
            }

            static string Describe(Control control, Border? frame = null) =>
                $"控件={control.GetType().Name}/{control.Name}，名称={AutomationProperties.GetName(control)}，焦点={control.FocusState}，"
                + $"实际焦点={(FocusManager.GetFocusedElement(control.XamlRoot) as FrameworkElement)?.Name ?? "无"}，"
                + $"状态={(control is TextBox text ? TextState(text) : "非文本框")}，尺寸={control.ActualWidth:0.0}×{control.ActualHeight:0.0}，"
                + $"背景={BrushText(frame?.Background)}，边线={BrushText(frame?.BorderBrush)}，厚度={frame?.BorderThickness.ToString() ?? "无"}";

            static string BrushText(Brush? brush) => brush is SolidColorBrush solid ? solid.Color.ToString() : brush?.GetType().Name ?? "无";
        }
        catch (Exception error)
        {
            reads.AppendLine("失败：" + error.Message);
            throw;
        }
        finally
        {
            File.WriteAllText(Path.Combine(_options.Paths.LogDirectory, $"input-theme-{theme.Id}-{width}.txt"), reads.ToString());
        }
    }

    private static async Task RequireSelectionCornersAsync(ComboBox combo, Func<Popup, Border, Task>? inspect = null)
    {
        var label = AutomationProperties.GetName(combo);
        combo.ApplyTemplate();
        var resources = Application.Current.Resources;
        var background = Descendants(combo).OfType<Border>().Single(border => border.Name == "Background");
        Require(combo.CornerRadius == (CornerRadius)resources["EgSearchCornerRadius"] && background.CornerRadius == combo.CornerRadius,
            $"{label} 闭合模板未接入输入框圆角");
        // 原生 ComboBox 的弹层可能有自己的窗口，不能从页面 XamlRoot 枚举。
        var getPart = typeof(Control).GetMethod("GetTemplateChild", BindingFlags.Instance | BindingFlags.NonPublic);
        var popup = getPart?.Invoke(combo, ["Popup"]) as Popup
            ?? throw new InvalidOperationException($"{label} 缺少原生下拉弹层");
        combo.IsDropDownOpen = true;
        try
        {
            await UntilAsync(() => popup.IsOpen && popup.Child is not null);
            var popupRoot = popup.Child;
            var surface = popupRoot is Border { Name: "PopupBorder" } frame ? frame : Descendants(popupRoot).OfType<Border>()
                .First(border => border.Name == "PopupBorder");
            await UntilAsync(() => Descendants(surface).OfType<ComboBoxItem>().Any());
            Require(surface.CornerRadius == background.CornerRadius,
                $"{label} 展开与闭合的圆角不一致：{surface.CornerRadius} / {background.CornerRadius}");
            var row = Descendants(surface).OfType<ComboBoxItem>().First();
            var rowSurface = Descendants(row).OfType<Grid>().First(grid => grid.Name == "LayoutRoot");
            Require(row.CornerRadius == (CornerRadius)resources["ControlCornerRadius"] && rowSurface.CornerRadius == row.CornerRadius,
                $"{label} 下拉选项未接入小控件圆角");
            if (inspect is not null) await inspect(popup, surface);
        }
        finally { combo.IsDropDownOpen = false; }
    }
}
