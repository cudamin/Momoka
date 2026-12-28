using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Shell.Interop;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Windows.System;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private bool _inspectSelectionInput;

    private async Task InspectSelectionInputAsync(bool keyboardOnly = false)
    {
        var window = _window!;
        Require(_options.ProbeShell && _options.AnonymousProbe && _options.InspectShell && !_inspectSelectionInput
            && _options.Screen == ScreenPlacement.Primary && !DualScreenProbe.IsPaired && !DualScreenProbe.IsSecondary
            && Native.GetForegroundWindow() == window.Handle, "设置下拉键鼠只在独立匿名主屏检查台观察");
        Require(Native.GetWindowRect(window.Handle, out var original), "设置下拉键鼠无法读取原窗口");
        using var motion = new ProbeMotionScope();
        var restore = ThemeHost.Capture();
        var requested = _root.RequestedTheme;
        var lost = false;
        void Changed(bool active) { if (!active) lost = true; }
        void Check(string stage) => Require(!lost && Native.GetForegroundWindow() == window.Handle,
            "设置下拉键鼠失去前台，当前步骤 " + stage);
        window.FocusChanged += Changed;
        _inspectSelectionInput = true;
        try
        {
            await SelectionPageAsync("dark", Check, manual: true, keyboardOnly: keyboardOnly);
            Check("complete");
        }
        finally
        {
            _inspectSelectionInput = false;
            window.FocusChanged -= Changed;
            restore();
            _root.RequestedTheme = requested;
            Require(Native.SetWindowPos(window.Handle, IntPtr.Zero, original.Left, original.Top, original.Width, original.Height,
                Native.SwpNoZOrder | Native.SwpNoActivate), "设置下拉键鼠无法恢复原窗口");
        }
    }

    // 页面挂载后只监听事件。每步等到实际结果，再拍稳定帧并二次读回。
    private async Task ObserveSelectionInputAsync(SettingsPage page, ComboBox layout, ComboBox media, UiSettings ui,
        Func<bool> saved, Action<string> check, bool keyboardOnly)
    {
        var window = _window!;
        var display = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(window.Handle);
        var root = page.XamlRoot;
        var witness = new SelectionInputWitness(keyboardOnly);
        var prefix = keyboardOnly ? "selection-keyboard" : "selection-input";
        var prompt = new KeyboardManualPrompt(_ => witness.Reject());
        prompt.Surface.VerticalAlignment = VerticalAlignment.Bottom;
        var samples = new List<object>();
        var started = Environment.TickCount64;
        long Elapsed() => Environment.TickCount64 - started;
        var registered = new List<ComboBoxItem>();
        var passed = false;
        var stage = "ready";
        bool Ready() => Native.GetForegroundWindow() == window.Handle && root is { IsHostVisible: true }
            && ReferenceEquals(root, _root.XamlRoot) && Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(display,
                Microsoft.UI.Windowing.DisplayAreaFallback.Nearest).IsPrimary && page.IsLoaded && media.IsLoaded && layout.IsLoaded
            && media.IsEnabled && layout.IsEnabled && !layout.IsDropDownOpen && ui.CarouselLayout == CarouselLayout.Store
            && layout.SelectedIndex == 1 && media.Items.Count == 3;
        bool On(Control control) => ReferenceEquals(FocusManager.GetFocusedElement(root), control)
            && control.FocusState != FocusState.Unfocused;
        ComboBoxItem? Row(int index) => media.IsDropDownOpen ? media.ContainerFromIndex(index) as ComboBoxItem : null;
        bool InPicker(Control target) => ReferenceEquals(target, media) || target is ComboBoxItem item
            && media.IsDropDownOpen && item.IsLoaded && media.IndexFromContainer(item) >= 0;
        string Focused() => FocusManager.GetFocusedElement(root) switch
        {
            ComboBoxItem item when InPicker(item) => "row-" + media.IndexFromContainer(item),
            _ when On(media) => "media",
            _ when On(layout) => "layout",
            _ => "other"
        };
        static bool From(object source, DependencyObject target) => source is DependencyObject node && Inside(node, target);
        bool Hovered() => Row(1) is { IsLoaded: true, IsSelected: false } item
            && Descendants(item).OfType<Grid>().Where(grid => grid.Name == "LayoutRoot")
                .SelectMany(VisualStateManager.GetVisualStateGroups).Any(group => group.CurrentState?.Name == "PointerOver");
        bool Result(string action)
        {
            if (!Ready()) return false;
            if (action == "enter") return !media.IsDropDownOpen && On(media) && media.SelectedIndex == 1 && saved()
                && media.SelectedItem is SettingChoice { Label: "只看电影" } && ui.CarouselMedia == CarouselMediaType.Movies;
            if (action == "down") return Row(1) is { IsLoaded: true } movie && On(movie) && movie.FocusState == FocusState.Keyboard;
            if (media.SelectedIndex != 0 || media.SelectedItem is not SettingChoice { Label: "全部媒体" }
                || ui.CarouselMedia != CarouselMediaType.All) return false;
            return action switch
            {
                "click" or "space" or "entry-space" => Row(0) is { IsLoaded: true } && Row(1) is { IsLoaded: true },
                "hover" => Hovered(),
                "escape" => !media.IsDropDownOpen && On(media),
                "reverse" => !media.IsDropDownOpen && On(layout) && layout.FocusState == FocusState.Keyboard,
                "tab" or "entry-tab" => !media.IsDropDownOpen && On(media) && media.FocusState == FocusState.Keyboard,
                _ => false
            };
        }
        PointerEventHandler press = (_, args) =>
        {
            var mouse = args.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse;
            var left = args.GetCurrentPoint(media).Properties.IsLeftButtonPressed;
            var target = From(args.OriginalSource, media);
            witness.Press(args.Pointer.PointerId, mouse && left && target && Ready());
            samples.Add(new { ms = Elapsed(), action = "press", mouse, left, target, witness.Invalid });
        };
        PointerEventHandler release = (_, args) =>
        {
            var mouse = args.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse;
            var left = args.GetCurrentPoint(media).Properties.IsLeftButtonPressed;
            var target = From(args.OriginalSource, media);
            witness.Release(args.Pointer.PointerId, mouse && !left && target && Ready());
            samples.Add(new { ms = Elapsed(), action = "release", mouse, left, target, witness.Invalid });
        };
        PointerEventHandler move = (sender, args) =>
        {
            if (witness.Expected != "hover" || witness.Seen || sender is not ComboBoxItem item || !ReferenceEquals(item, Row(1))) return;
            var mouse = args.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse;
            var point = args.GetCurrentPoint(item);
            var target = From(args.OriginalSource, item) && point.Position.X >= 0 && point.Position.X < item.ActualWidth
                && point.Position.Y >= 0 && point.Position.Y < item.ActualHeight;
            witness.Hover(mouse && !point.Properties.IsLeftButtonPressed && target && Ready());
            samples.Add(new { ms = Elapsed(), action = "hover", mouse, target, witness.Invalid });
        };
        KeyRoutedEventArgs? prior = null;
        KeyEventHandler keys = (_, args) =>
        {
            if (args.Key is VirtualKey.Shift or VirtualKey.LeftShift or VirtualKey.RightShift
                or VirtualKey.Control or VirtualKey.LeftControl or VirtualKey.RightControl || ReferenceEquals(prior, args)) return;
            prior = args;
            var key = args.Key switch
            {
                VirtualKey.Tab => "tab",
                VirtualKey.Escape => "escape",
                VirtualKey.Space => "space",
                VirtualKey.Down => "down",
                VirtualKey.Enter => "enter",
                _ => "other"
            };
            var shift = Native.ShiftHeld;
            var modifier = Native.CtrlHeld || Native.AltHeld;
            var repeated = args.KeyStatus.WasKeyDown;
            var target = FocusManager.GetFocusedElement(root) is Control current && From(args.OriginalSource, current)
                && (witness.Expected is "tab" or "entry-tab" ? ReferenceEquals(current, layout) : InPicker(current));
            witness.Key(key, shift, modifier, repeated, target && Ready());
            samples.Add(new { ms = Elapsed(), action = "key", key, shift, modifier, repeated, target, focus = Focused(), witness.Invalid });
        };
        void ObserveRows()
        {
            for (var index = 0; index < media.Items.Count; index++)
            {
                if (Row(index) is not { IsLoaded: true } item || registered.Contains(item)) continue;
                registered.Add(item);
                item.AddHandler(UIElement.PreviewKeyDownEvent, keys, true);
                item.AddHandler(UIElement.PointerMovedEvent, move, true);
            }
        }
        try
        {
            check(stage);
            Require(Ready() && !media.IsDropDownOpen && ui.CarouselMedia == CarouselMediaType.All, "下拉手动检查前件不完整");
            Require(!keyboardOnly || On(layout) && layout.FocusState == FocusState.Keyboard, "纯键盘入口初始焦点未保持");
            _root.Children.Add(prompt.Surface);
            page.AddHandler(UIElement.PointerPressedEvent, press, true);
            page.AddHandler(UIElement.PointerReleasedEvent, release, true);
            page.AddHandler(UIElement.PreviewKeyDownEvent, keys, true);
            while (!witness.Complete)
            {
                stage = witness.Expected;
                var instruction = stage switch
                {
                    "entry-tab" => "Tab 从版式框进入媒体框",
                    "entry-space" => "空格展开媒体框",
                    "click" => "左键单击轮播图用什么媒体的“全部媒体”框",
                    "hover" => "移动鼠标至“只看电影”上并停留，不点击",
                    "escape" => "Esc 取消",
                    "reverse" => "Shift+Tab 返回“轮播图版式”",
                    "tab" => "Tab 回到媒体框",
                    "space" => "空格重新展开",
                    "down" => "按一次向下键，移到“只看电影”",
                    "enter" => "Enter 确认",
                    _ => ""
                };
                check(stage);
                prompt.ShowInstruction($"设置下拉 {witness.Steps + 1}/{witness.Total} · {instruction}");
                await UntilAsync(() => witness.Seen || witness.Invalid || !Ready(), attempts: 2600);
                Require(witness.Seen && !witness.Invalid, "下拉手动检查未收到指定操作 " + stage);
                prompt.ShowInstruction("请保持指针和按键静止，正在核对当前画面");
                await UntilAsync(() => witness.Invalid || Result(stage), attempts: 160);
                Require(!witness.Invalid && Result(stage), "下拉手动检查未观察到预期结果 " + stage);
                if (media.IsDropDownOpen) ObserveRows();
                var key = prefix + "-" + stage;
                var surface = await CapturePickerSurfaceAsync(key, media, page, layout);
                check(stage);
                var valid = Result(stage);
                witness.Confirm(valid);
                samples.Add(new
                {
                    ms = Elapsed(),
                    action = "settled",
                    stage,
                    valid,
                    focus = Focused(),
                    index = media.SelectedIndex,
                    open = media.IsDropDownOpen,
                    saved = saved(),
                    value = ui.CarouselMedia.ToString(),
                    witness.Invalid
                });
                await WritePerformanceEvidenceAsync(key + ".json", surface);
                Require(!witness.Invalid, "下拉取证期间结果变化或收到重复操作 " + stage);
            }
            passed = witness.Complete && Result("enter");
            Require(passed, "下拉键鼠选择未持久提交或焦点离开媒体框");
        }
        finally
        {
            foreach (var item in registered)
            {
                item.RemoveHandler(UIElement.PointerMovedEvent, move);
                item.RemoveHandler(UIElement.PreviewKeyDownEvent, keys);
            }
            page.RemoveHandler(UIElement.PreviewKeyDownEvent, keys);
            page.RemoveHandler(UIElement.PointerReleasedEvent, release);
            page.RemoveHandler(UIElement.PointerPressedEvent, press);
            _root.Children.Remove(prompt.Surface);
            await WritePerformanceEvidenceAsync(keyboardOnly ? "selection-keyboard.json" : "selection-input.json", new
            {
                process = Environment.ProcessId,
                keyboardOnly,
                start = keyboardOnly ? "layout-fixture" : "mouse",
                witness.Steps,
                witness.Total,
                witness.Expected,
                witness.Invalid,
                stage,
                passed,
                focus = Focused(),
                index = media.SelectedIndex,
                saved = saved(),
                samples
            });
        }
    }
}
