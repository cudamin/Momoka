using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Xml.Linq;
using Momoka.Diagnostics;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Momoka.Configuration;
using Momoka.Shell.Localization;
using Windows.System;

namespace Momoka.Tests;

internal static class Program
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(4);

    private static async Task<int> Main()
    {
        using var source = Assembly.GetExecutingAssembly().GetManifestResourceStream("SettingsPage.Search.cs")!;
        Console.WriteLine($"SettingsPage.Search.cs SHA256: {Convert.ToHexString(SHA256.HashData(source))}");
        (string Name, Func<Task> Run)[] tests =
        [
            ("清空快捷键筛选在按钮折叠前将焦点交回输入框", ClearShortcutFiltersAsync),
            ("改绑或清除使当前行退出搜索才交还键盘焦点，不抢其他行、对话框或已离开页面的焦点", EditedShortcutLeavingAsync),
            ("高级搜索使用普通设置列表定位，跳过隐藏和禁用的控件", AdvancedRowsAsync),
            ("搜索排队后行失效不滚动，滚动期间行移除或隐藏不交接焦点", UnavailableRowsAsync),
            ("同步位置完成并退订，随后才聚焦", SynchronousCompletionAsync),
            ("定位成功才标出普通行与只读行，继续输入、回到搜索或再次导航立即撤销", SearchMarkerAsync),
            ("搜索行获得焦点期间回到输入框，不再显示过期的定位提示", SearchMarkerReentryAsync),
            ("仅最终目标位置完成可聚焦，中途和错误位置均继续等待", CorrelatedCompletionAsync),
            ("旧extent不能提前ChangeView，实际extent到达后定位", DelayedExtentAsync),
            ("小窗口容器迟到及零高度时继续等待", LateContainerAsync),
            ("坏suggestion拒绝且不回退，空提交使用首个结果", SuggestionAsync),
            ("快速二次搜索使旧队列不布局不滚动不聚焦", ReplacedQueueAsync),
            ("提交后继续改词或清空，即使输入通知尚未到达也不让旧搜索定位或抢焦点", ContinueTypingAsync),
            ("回到搜索框或更改查询立即撤销旧定位，同词延迟通知不误取消", ReturnToSearchAsync),
            ("旧滚动完成不清新pending、不抢新焦点", ReplacedScrollAsync),
            ("分类离开使布局等待及完成回调失效", CategoryLeaveAsync),
            ("Release取消布局等待及已排队导航", CancelLayoutAsync),
            ("Release取消完成等待并清理事件，重入只聚焦新任务", CancelScrollAsync),
            ("dispatcher拒绝及仅分类结果不保留pending", DispatcherRefusedAsync),
            ("ChangeView异常仍退订并记录失败、不聚焦", ScrollFailureAsync),
            ("Ctrl+F只聚焦活动搜索，隐藏、未加载、禁用和失败时放行", FindAsync),
            ("设置搜索原生Ctrl+F接线保留查询和建议浏览行为", FindWiringAsync),
            ("Ctrl+F放行快捷键捕获控件及其后代", FindCaptureAsync),
            ("键盘开始录制保留键盘焦点，指针开始仍使用指针焦点，聚焦失败不开始录制", ShortcutFocusAsync),
            ("清除按钮带当前动作名且不重复，按键冒泡不重新录制，清除只提交一次空绑定", ShortcutClearAsync),
            ("快捷键录制保留 Esc、Tab、Ctrl+F 和单独修饰键，失焦取消待定修饰键", ShortcutKeysAsync),
            ("长组合键、录制提示和取消后的按键对辅助技术完整可读", ShortcutStatusAsync),
            ("长按回车或空格只提交一次并退出录键，重新点按才继续录键", ShortcutCaptureRepeatAsync),
            ("英文录键提示和未设置文案随界面语言展示", ShortcutCaptureLanguageAsync),
            ("录键仅在进入和返回时更新文字动效，焦点失败、重复触发、离树及回填不误报", ShortcutMotionAsync),
            ("Ctrl+F撤销旧搜索位置焦点，保留已选分类", FindPendingAsync),
            ("完成超时退订并记录失败、不聚焦", CompletionTimeoutAsync),
            ("焦点自动滚动不能覆盖搜索位置，完成后解除专属守卫", FocusBringIntoViewAsync),
            ("滚动请求拒绝时不聚焦、退订且不保留临时偏好", ClampedOffsetAsync)
        ];
        var failed = 0;
        foreach (var (name, run) in tests)
        {
            Log.Warnings.Clear();
            try { await run().WaitAsync(Deadline); Console.WriteLine($"通过 {name}"); }
            catch (Exception error) { failed++; Console.WriteLine($"失败 {name}: {error}"); }
        }
        Console.WriteLine($"共 {tests.Length} 项，通过 {tests.Length - failed}，失败 {failed}，跳过 0");
        return failed == 0 ? 0 : 1;
    }

    private static Task FindWiringAsync()
    {
        using var source = Assembly.GetExecutingAssembly().GetManifestResourceStream("SettingsPage.xaml")!;
        var document = XDocument.Load(source);
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        XNamespace ui = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var search = document.Descendants().Single(element => (string?)element.Attribute(xaml + "Name") == "SettingsSearchBox");
        var accelerator = search.Descendants(ui + "KeyboardAccelerator").Single();
        Check((string?)accelerator.Attribute("Key") == "F" && (string?)accelerator.Attribute("Modifiers") == "Control"
            && (string?)accelerator.Attribute("Invoked") == "CtrlF_Invoked");
        Check((string?)search.Attribute("KeyboardAcceleratorPlacementMode") == "Hidden"
            && (string?)search.Attribute("GotFocus") == "OnSettingsSearchFocus"
            && (string?)search.Attribute("TextChanged") == "OnSettingsSearchChanged"
            && (string?)search.Attribute("UpdateTextOnSelect") == "False"
            && (string?)search.Attribute("QuerySubmitted") == "OnSettingsSearchSubmitted");
        return Task.CompletedTask;
    }

    private static Task FindAsync()
    {
        using var f = new Fixture();
        Microsoft.UI.Xaml.Input.FocusManager.Current = null;
        Check(f.Page.InvokeFind() && f.Page.SettingsSearchBox.FocusCalls == 1);
        f.Page.Release();
        Check(!f.Page.InvokeFind() && f.Page.SettingsSearchBox.FocusCalls == 1);
        f.Page.Reenter();
        var box = f.Page.SettingsSearchBox;
        box.IsLoaded = false;
        Check(!f.Page.InvokeFind());
        box.IsLoaded = true;
        box.Visibility = Visibility.Collapsed;
        Check(!f.Page.InvokeFind());
        box.Visibility = Visibility.Visible;
        box.IsEnabled = false;
        Check(!f.Page.InvokeFind());
        box.IsEnabled = true;
        box.XamlRoot = null;
        Check(!f.Page.InvokeFind() && box.FocusCalls == 1);
        box.XamlRoot = new();
        box.AcceptFocus = false;
        Check(!f.Page.InvokeFind() && box.FocusCalls == 2);
        box.AcceptFocus = true;
        Check(f.Page.InvokeFind() && box.FocusCalls == 3);
        return Task.CompletedTask;
    }

    private static Task FindCaptureAsync()
    {
        using var f = new Fixture();
        var capture = new ShortcutCaptureBox();
        capture.PressCaptureBox();
        try
        {
            Microsoft.UI.Xaml.Input.FocusManager.Current = capture;
            Check(!f.Page.InvokeFind());
            Microsoft.UI.Xaml.Input.FocusManager.Current = new FrameworkElement { Parent = capture };
            Check(!f.Page.InvokeFind() && f.Page.SettingsSearchBox.FocusCalls == 0);
            capture.RaiseLostFocus();
            Check(f.Page.InvokeFind() && f.Page.SettingsSearchBox.FocusCalls == 1);
            Microsoft.UI.Xaml.Input.FocusManager.Current = capture;
            Check(f.Page.InvokeFind() && f.Page.SettingsSearchBox.FocusCalls == 2);
        }
        finally { Microsoft.UI.Xaml.Input.FocusManager.Current = null; }
        Check(f.Page.InvokeFind());
        return Task.CompletedTask;
    }

    private static Task ShortcutFocusAsync()
    {
        var capture = new ShortcutCaptureBox();
        foreach (var key in new[] { VirtualKey.Enter, VirtualKey.Space })
        {
            Check(capture.Focus(FocusState.Keyboard));
            // 对原本已聚焦的控件再次调用 Focus 可以返回 false，仍须进入录制。
            capture.AcceptFocus = false;
            Check(capture.RaiseKeyDown(key) && capture.IsCapturing && capture.FocusState == FocusState.Keyboard,
                $"{key} 开始录制丢失键盘焦点");
            capture.RaiseLostFocus();
            capture.AcceptFocus = true;
        }
        capture.PressCaptureBox();
        Check(capture.IsCapturing && capture.FocusState == FocusState.Pointer);
        capture.AcceptFocus = false;
        Check(capture.RaiseKeyDown(VirtualKey.J) && !capture.IsCapturing);
        capture.PressCaptureBox();
        Check(capture.IsCapturing && capture.FocusState == FocusState.Pointer);
        capture.RaiseLostFocus();
        capture.PressCaptureBox();
        Check(!capture.IsCapturing, "聚焦失败仍显示录制提示");
        return Task.CompletedTask;
    }

    private static Task ShortcutClearAsync()
    {
        var original = UiText.Language;
        try
        {
            foreach (var (language, clear, action, next) in new[]
            {
                (UiLanguages.Chinese, "清除快捷键", "快进", "静音"),
                (UiLanguages.English, "Clear shortcut", "Seek forward", "Mute")
            })
            {
                UiText.Language = language;
                var capture = new ShortcutCaptureBox();
                Check(AutomationProperties.GetName(capture.ClearSource) == clear);
                foreach (var name in new[] { action, action, next, "" })
                {
                    AutomationProperties.SetName(capture, name);
                    capture.Combo = "Ctrl + J";
                    capture.PressClearButton();
                    Check(AutomationProperties.GetName(capture.ClearSource) == (name.Length == 0 ? clear : $"{clear} · {name}"),
                        $"{language} 的清除按钮名称缺少动作或含有重复、过期的动作名");
                }
            }
        }
        finally { UiText.Language = original; }
        foreach (var key in new[] { VirtualKey.Enter, VirtualKey.Space })
        {
            var capture = new ShortcutCaptureBox { Combo = "Ctrl + J" };
            var submissions = new List<string>();
            capture.Committed += (_, token) => submissions.Add(token);
            Check(!capture.RaiseKeyDown(key, source: capture.ClearSource) && !capture.IsCapturing,
                $"清除按钮的 {key} 被录制框截获");
            Check(!capture.RaiseKeyDown(key, repeat: true, source: capture.ClearSource));
            capture.PressClearButton();
            capture.RaiseKeyUp(key, capture.ClearSource);
            Check(!capture.IsCapturing && submissions.SequenceEqual([""]));
            capture.PressCaptureBox();
            Check(capture.RaiseKeyDown(VirtualKey.Control));
            capture.RaiseKeyUp(VirtualKey.Control, capture.ClearSource);
            Check(capture.IsCapturing && submissions.Count == 1, "清除按钮的抬键事件提交了待定修饰键");
            capture.PressClearButton();
            Check(!capture.IsCapturing && submissions.SequenceEqual(["", ""]));
        }
        return Task.CompletedTask;
    }

    private static Task ShortcutKeysAsync()
    {
        using var f = new Fixture();
        var capture = new ShortcutCaptureBox();
        var submissions = new List<string>();
        capture.Committed += (_, token) => submissions.Add(token);
        foreach (var key in new[] { VirtualKey.Escape, VirtualKey.Tab })
        {
            Check(capture.RaiseKeyDown(VirtualKey.Enter) && capture.RaiseKeyDown(key) && !capture.IsCapturing);
        }
        Check(capture.RaiseKeyDown(VirtualKey.Space) && capture.RaiseKeyDown(VirtualKey.Control));
        try
        {
            Microsoft.UI.Xaml.Input.FocusManager.Current = capture;
            Shell.Interop.Native.CtrlHeld = true;
            Check(!f.Page.InvokeFind() && capture.RaiseKeyDown(VirtualKey.F) && !capture.IsCapturing);
        }
        finally
        {
            Microsoft.UI.Xaml.Input.FocusManager.Current = null;
            Shell.Interop.Native.CtrlHeld = false;
        }
        capture.RaiseKeyUp(VirtualKey.Control);
        capture.PressCaptureBox();
        Check(capture.RaiseKeyDown(VirtualKey.LeftShift));
        capture.RaiseLostFocus();
        capture.RaiseKeyUp(VirtualKey.LeftShift);
        capture.PressCaptureBox();
        Check(capture.RaiseKeyDown(VirtualKey.RightControl));
        capture.RaiseKeyUp(VirtualKey.RightControl);
        Check(!capture.IsCapturing && submissions.SequenceEqual(["Escape", "Tab", "Ctrl+F", "RightControl"]));
        return Task.CompletedTask;
    }

    private static Task ShortcutStatusAsync()
    {
        const string combo = "Ctrl + Alt + Shift + NumPadEnter";
        var capture = new ShortcutCaptureBox { Combo = combo };
        Check(capture.ItemStatus == combo && capture.DisplayedCombo == combo, "辅助技术未取得完整按键");
        capture.PressCaptureBox();
        capture.Combo = "Ctrl + J";
        Check(capture.ItemStatus == capture.DisplayedCombo && capture.ItemStatus != capture.Combo);
        capture.RaiseLostFocus();
        Check(capture.ItemStatus == "Ctrl + J" && capture.DisplayedCombo == capture.ItemStatus);
        return Task.CompletedTask;
    }

    private static Task ShortcutCaptureRepeatAsync()
    {
        foreach (var (key, token) in new[] { (VirtualKey.Enter, "Enter"), (VirtualKey.Space, "Space") })
        {
            var capture = new ShortcutCaptureBox();
            var submissions = new List<string>();
            capture.Committed += (_, text) => submissions.Add(text);
            capture.PressCaptureBox();
            Check(capture.RaiseKeyDown(key) && !capture.IsCapturing);
            Check(capture.RaiseKeyDown(key, repeat: true) && !capture.IsCapturing);
            capture.RaiseKeyUp(key);
            Check(!capture.RaiseKeyDown(VirtualKey.J) && submissions.SequenceEqual([token]));
            Check(capture.RaiseKeyDown(key) && capture.IsCapturing);
            Check(capture.RaiseKeyDown(VirtualKey.J) && !capture.IsCapturing && submissions.SequenceEqual([token, "J"]));
        }
        return Task.CompletedTask;
    }

    private static Task ShortcutMotionAsync()
    {
        var focused = new ShortcutCaptureBox { Combo = "K" };
        Check(focused.Focus(FocusState.Keyboard));
        focused.AcceptFocus = false;
        Check(focused.RaiseKeyDown(VirtualKey.Enter) && focused.IsCapturing && focused.FocusCalls == 1);
        Check(focused.Reveals.Count == 1 && focused.Reveals[0].Text == focused.ItemStatus);
        Check(!focused.RaiseKeyDown(VirtualKey.Space, source: focused.ClearSource));
        focused.Committed += (_, token) => focused.Combo = token;
        focused.PressClearButton();
        Check(!focused.IsCapturing && focused.Reveals.Count == 2 && focused.Combo == "");
        Check(focused.Reveals[^1].Text == focused.ItemStatus && focused.ItemStatus == focused.DisplayedCombo);

        var capture = new ShortcutCaptureBox { Combo = "K", AcceptFocus = false };
        capture.PressCaptureBox();
        Check(!capture.IsCapturing && capture.Reveals.Count == 0);
        capture.AcceptFocus = true;
        Check(capture.RaiseKeyDown(VirtualKey.Enter) && capture.FocusState == FocusState.Keyboard);
        Check(capture.Reveals.Count == 1 && capture.Reveals[0].Text == capture.DisplayedCombo);
        capture.PressCaptureBox();
        Check(capture.RaiseKeyDown(VirtualKey.Enter, repeat: true));
        capture.Combo = "L";
        Check(capture.Reveals.Count == 1 && capture.DisplayedCombo != "L");
        capture.RaiseLostFocus();
        Check(!capture.IsCapturing && capture.DisplayedCombo == "L" && capture.Reveals.Count == 2);
        capture.PressCaptureBox();
        Check(capture.FocusState == FocusState.Pointer);
        Check(capture.RaiseKeyDown(VirtualKey.J)); // 未回填，模拟冲突尚未得到确认。
        Check(capture.Reveals.Count == 4 && capture.Reveals[^1].Text == "L");
        capture.Combo = "J";
        Check(capture.Reveals.Count == 4);
        capture.Committed += (_, token) => capture.Combo = token;
        capture.PressCaptureBox();
        Check(capture.RaiseKeyDown(VirtualKey.Shift));
        capture.RaiseKeyUp(VirtualKey.Shift);
        Check(capture.Reveals.Count == 6 && capture.Reveals[^1].Text == capture.Combo && capture.Combo != "J");
        capture.PressClearButton();
        Check(capture.Combo == "" && capture.Reveals.Count == 7);
        capture.PressClearButton();
        Check(capture.Reveals.Count == 7);
        capture.PressCaptureBox();
        capture.RaiseUnload();
        Check(!capture.IsCapturing && capture.Reveals.Count == 8);
        Check(capture.Reveals.All(entry => entry.Duration is > 0 and <= 160 && Math.Abs(entry.Distance) <= 5));
        return Task.CompletedTask;
    }

    private static Task ShortcutCaptureLanguageAsync()
    {
        var original = UiText.Language;
        try
        {
            UiText.Language = UiLanguages.English;
            var capture = new ShortcutCaptureBox();
            Check(capture.DisplayedCombo == "Not set" && capture.ItemStatus == "Not set");
            capture.PressCaptureBox();
            Check(capture.DisplayedCombo == "Press shortcut…" && capture.ItemStatus == "Press shortcut…");
            capture.RaiseLostFocus();
            Check(capture.DisplayedCombo == "Not set");
        }
        finally { UiText.Language = original; }
        return Task.CompletedTask;
    }

    private static Task ReturnToSearchAsync()
    {
        foreach (var focus in new[] { true, false })
        {
            using var f = new Fixture();
            f.Page.SettingsSearchBox.Text = "WebP";
            Check(f.Page.NavigateSettingsSearchResult(f.Result));
            f.Page.NotifySearchText();
            Check(f.Page.Pending);
            if (focus) f.Page.ReturnToSearch();
            else
            {
                f.Page.SettingsSearchBox.Text = "WebP 质量";
                f.Page.NotifySearchText();
            }
            Check(!f.Page.Pending);
            f.Page.DispatcherQueue.Drain();
            Check(f.Page.SettingsScroll.Requests.Count == 0 && f.Focus.FocusCalls == 0);
        }
        return Task.CompletedTask;
    }

    private static async Task ContinueTypingAsync()
    {
        using var queued = new Fixture();
        queued.Page.SettingsSearchBox.Text = "WebP";
        Check(queued.Page.NavigateSettingsSearchResult(queued.Result));
        queued.Page.SettingsSearchBox.Text = "";
        queued.Page.DispatcherQueue.Drain();
        Check(queued.Page.SettingsScroll.Requests.Count == 0 && !queued.Page.Pending, "清空后仍滚向上次结果");

        using var scrolling = new Fixture();
        scrolling.Page.SettingsSearchBox.Text = "质量";
        scrolling.Start();
        var id = await scrolling.Started.Task;
        scrolling.Page.SettingsSearchBox.Text = "质量2";
        scrolling.Page.SettingsScroll.Complete(id);
        await scrolling.CleanAsync();
        Check(scrolling.Focus.FocusCalls == 0 && scrolling.Page.SettingsScroll.BringIntoViewOnFocusChange,
            "继续输入后旧结果仍接管焦点");
    }

    private static async Task FindPendingAsync()
    {
        using var queued = new Fixture();
        Check(queued.Page.NavigateSettingsSearchResult(queued.Result));
        var category = queued.Page.ViewModel.SelectedCategory;
        Check(queued.Page.InvokeFind() && !queued.Page.HasPendingOwner);
        queued.Page.DispatcherQueue.Drain();
        Check(queued.Focus.FocusCalls == 0 && queued.Page.SettingsScroll.Requests.Count == 0);
        Check(queued.Page.ViewModel.SelectedCategory == category);
        using var scrolling = new Fixture();
        scrolling.Start();
        var id = await scrolling.Started.Task;
        Check(scrolling.Page.InvokeFind());
        scrolling.Page.SettingsScroll.Complete(id);
        await scrolling.CleanAsync();
        Check(scrolling.Focus.FocusCalls == 0 && scrolling.Page.SettingsSearchBox.FocusCalls == 1);
        Check(scrolling.Page.SettingsScroll.Subscribers == 0 && scrolling.Page.SettingsScroll.BringIntoViewOnFocusChange);
    }

    private static Task EditedShortcutLeavingAsync()
    {
        using var f = new Fixture();
        var page = f.Page;
        page.ViewModel.SelectedCategory = "快捷键";
        var box = page.ShortcutSearchBox;
        var capture = new ShortcutCaptureBox { DataContext = f.Row };
        capture.ClearSource.Parent = capture;
        try
        {
            page.LoadShortcutSearch();
            page.LoadShortcutSearch();
            foreach (var target in new DependencyObject[] { capture, capture.ClearSource })
            {
                Microsoft.UI.Xaml.Input.FocusManager.Current = target;
                page.RemovingShortcut(f.Row);
                Check(box.FocusState == FocusState.Keyboard);
                page.RemovingShortcut(new SettingRow());
            }
            Check(box.FocusCalls == 2);
            Microsoft.UI.Xaml.Input.FocusManager.Current = new Control();
            page.RemovingShortcut(f.Row);
            Microsoft.UI.Xaml.Input.FocusManager.Current = capture;
            page.ViewModel.SelectedCategory = "界面";
            page.RemovingShortcut(f.Row);
            page.ViewModel.SelectedCategory = "快捷键";
            box.Visibility = Visibility.Collapsed;
            page.RemovingShortcut(f.Row);
            box.Visibility = Visibility.Visible;
            box.IsEnabled = false;
            page.RemovingShortcut(f.Row);
            box.IsEnabled = true;
            page.UnloadShortcutSearch();
            page.RemovingShortcut(f.Row);
            page.LoadShortcutSearch();
            page.Release();
            page.RemovingShortcut(f.Row);
            Check(box.FocusCalls == 2 && page.SettingsSearchBox.FocusCalls == 0);
        }
        finally { Microsoft.UI.Xaml.Input.FocusManager.Current = null; }
        return Task.CompletedTask;
    }

    private static Task ClearShortcutFiltersAsync()
    {
        using var f = new Fixture();
        var calls = new List<string>();
        f.Page.ShortcutSearchBox.Focused = () => calls.Add("focus");
        f.Page.ViewModel.ClearShortcutSearchCommand.Invoked = () => calls.Add("clear");
        f.Page.ClearShortcutFilters();
        Check(calls.SequenceEqual(["focus", "clear"]) && f.Page.SettingsSearchBox.FocusCalls == 0);
        return Task.CompletedTask;
    }

    private static async Task UnavailableRowsAsync()
    {
        using var queued = new Fixture();
        queued.Page.SettingsScroll.NoOperation = true;
        Check(queued.Page.NavigateSettingsSearchResult(queued.Result));
        queued.Section.Rows.Remove(queued.Row);
        queued.Page.DispatcherQueue.Drain();
        await queued.CleanAsync();
        Check(queued.Page.SettingsScroll.Requests.Count == 0 && queued.Focus.FocusCalls == 0, "已移除的行仍然开始定位");

        foreach (var remove in new[] { true, false })
        {
            using var scrolling = new Fixture();
            scrolling.Start();
            var id = await scrolling.Started.Task;
            if (remove) scrolling.Section.Rows.Remove(scrolling.Row);
            else scrolling.Target.Visibility = Visibility.Collapsed;
            scrolling.Page.SettingsScroll.Complete(id);
            await scrolling.CleanAsync();
            Check(scrolling.Focus.FocusCalls == 0 && scrolling.Page.SettingsScroll.BringIntoViewOnFocusChange
                && scrolling.Page.SearchMarker.Target is null,
                remove ? "行移除后仍然聚焦" : "行隐藏后仍然聚焦");
        }
    }

    private static async Task AdvancedRowsAsync()
    {
        using var f = new Fixture();
        var result = f.Result with { Label = "界面基础字号", Location = "界面 / 高级", CategoryKey = "界面" };
        var disabled = new Control { IsEnabled = false };
        var child = new Control();
        disabled.Children.Add(child);
        f.Target.Children.Insert(0, disabled);
        f.Page.SettingsScroll.NoOperation = true;
        Check(f.Page.NavigateSettingsSearchResult(result) && f.Page.ViewModel.SelectedCategory == "界面");
        f.Page.DispatcherQueue.RunOne();
        await f.CleanAsync();
        Check(f.Page.SettingsScroll.VerticalOffset == 820 && f.Focus.FocusCalls == 1);
        Check(disabled.FocusCalls == 0 && child.FocusCalls == 0 && f.SubscribersAtFocus == 0);
    }

    private static async Task SearchMarkerAsync()
    {
        foreach (var editable in new[] { true, false })
        {
            using var f = new Fixture();
            f.Page.SettingsSearchBox.Text = "质量";
            f.Focus.IsEnabled = editable;
            f.Start();
            var request = await f.Started.Task;
            Check(f.Page.SearchMarker.Target is null);
            f.Page.SettingsScroll.Complete(request);
            await f.CleanAsync();
            Check(ReferenceEquals(f.Target, f.Page.SearchMarker.Target) && f.Focus.FocusCalls == (editable ? 1 : 0));
            if (editable) f.Page.ReturnToSearch();
            else
            {
                f.Page.SettingsSearchBox.Text = "新条件";
                f.Page.NotifySearchText();
            }
            Check(f.Page.SearchMarker.Target is null);
            f.Page.SettingsScroll.NoOperation = true;
            f.Start();
            await f.CleanAsync();
            Check(ReferenceEquals(f.Target, f.Page.SearchMarker.Target));
            Check(f.Page.NavigateSettingsSearchResult(new("分类", "", "hosted")) && f.Page.SearchMarker.Target is null);
        }
    }

    private static async Task SearchMarkerReentryAsync()
    {
        using var f = new Fixture();
        f.Focus.Focused = f.Page.ReturnToSearch;
        f.Page.SettingsScroll.NoOperation = true;
        f.Start();
        await f.CleanAsync();
        Check(f.Focus.FocusCalls == 1 && f.Page.SearchMarker.Target is null && f.Page.SettingsScroll.BringIntoViewOnFocusChange);
    }

    private static async Task SynchronousCompletionAsync()
    {
        using var f = new Fixture();
        f.Page.SettingsScroll.OnScroll = request =>
        {
            Check(f.Page.SettingsScroll.Subscribers == 1 && f.Focus.FocusCalls == 0);
            f.Page.SettingsScroll.Complete(request.CorrelationId);
            Check(f.Focus.FocusCalls == 0, "同步事件发生在ChangeView返回之前，不应提前聚焦");
        };
        f.Start();
        await f.CleanAsync();
        Check(f.Focus.FocusCalls == 1 && f.SubscribersAtFocus == 0);
        var request = f.Page.SettingsScroll.Requests.Single();
        Check(request.X == 0 && request.Y == 820);
        Check(request.DisableAnimation);
        using var noOp = new Fixture();
        noOp.Page.SettingsScroll.NoOperation = true;
        noOp.Start();
        await noOp.CleanAsync();
        Check(noOp.Focus.FocusCalls == 1 && noOp.Page.SettingsScroll.Requests.Count == 1);
    }

    private static async Task CorrelatedCompletionAsync()
    {
        using var f = new Fixture();
        f.Start();
        var id = await f.Started.Task;
        Check(f.Page.Pending && f.Focus.FocusCalls == 0 && f.Page.SettingsScroll.Subscribers == 1);
        f.Page.SettingsScroll.RaiseViewChanged(100, false);
        await Task.Delay(16);
        Check(f.Page.Pending && f.Focus.FocusCalls == 0);
        f.Page.SettingsScroll.RaiseViewChanged(820, true);
        await Task.Delay(16);
        Check(f.Page.Pending && f.Focus.FocusCalls == 0);
        f.Page.SettingsScroll.Complete(id);
        await f.CleanAsync();
        Check(f.Focus.FocusCalls == 1 && f.SubscribersAtFocus == 0);
    }

    private static async Task DelayedExtentAsync()
    {
        using var f = new Fixture();
        var secondLayout = Signal();
        f.Page.SettingsScroll.ExtentHeight = 100;
        f.Page.SettingsContent.Layout = () => { if (f.Page.SettingsContent.LayoutCalls >= 2) secondLayout.TrySetResult(); };
        f.Start();
        await secondLayout.Task.WaitAsync(Deadline);
        Check(f.Page.Pending && f.Page.SettingsScroll.Requests.Count == 0 && f.Focus.FocusCalls == 0);
        f.Page.SettingsScroll.ExtentHeight = f.Page.SettingsCardsContent.ActualHeight;
        f.Page.SettingsScroll.Complete(await f.Started.Task.WaitAsync(Deadline));
        await f.CleanAsync();
        Check(f.Page.SettingsContent.LayoutCalls >= 2 && f.Focus.FocusCalls == 1);
    }

    private static async Task LateContainerAsync()
    {
        using var f = new Fixture();
        var missing = Signal();
        var zeroHeight = Signal();
        f.Page.SettingsScroll.ActualHeight = 120;
        f.List.Containers.Clear();
        f.Target.ActualHeight = 0;
        f.Page.SettingsContent.Layout = () =>
        {
            if (f.List.Containers.Count == 0 && f.Page.SettingsContent.LayoutCalls >= 2) missing.TrySetResult();
            if (f.List.Containers.Count > 0 && f.Target.ActualHeight == 0) zeroHeight.TrySetResult();
        };
        f.Start();
        await missing.Task.WaitAsync(Deadline);
        Check(f.Page.SettingsScroll.Requests.Count == 0);
        f.List.Containers.Add(f.Row, f.Container);
        await zeroHeight.Task.WaitAsync(Deadline);
        Check(f.Page.Pending && f.Page.SettingsScroll.Requests.Count == 0 && f.Focus.FocusCalls == 0);
        f.Target.ActualHeight = 40;
        f.Page.SettingsScroll.Complete(await f.Started.Task.WaitAsync(Deadline));
        await f.CleanAsync();
        Check(f.Focus.FocusCalls == 1 && f.Page.SettingsScroll.Requests.Single().Y == 876);
    }

    private static async Task SuggestionAsync()
    {
        using var f = new Fixture();
        var box = new AutoSuggestBox { IsSuggestionListOpen = true };
        f.Page.ViewModel.SettingsSearchResults.Add(f.Result);
        f.Page.ViewModel.Accept = false;
        f.Page.Submit(box, new SettingsSearchResult("invalid", "", "bad", new(), new()));
        Check(!box.IsSuggestionListOpen && f.Page.ViewModel.SelectionCalls == 1 && f.Page.ViewModel.SelectedCategory == "old");
        Check(f.Page.DispatcherQueue.Count == 0 && !f.Page.HasPendingOwner && f.Page.SettingsScroll.Requests.Count == 0);
        f.Page.ViewModel.Accept = true;
        box.IsSuggestionListOpen = true;
        f.Page.Submit(box, null);
        Check(!box.IsSuggestionListOpen && f.Page.Pending && f.Page.DispatcherQueue.Count == 1);
        f.Page.DispatcherQueue.RunOne();
        f.Page.SettingsScroll.Complete(await f.Started.Task);
        await f.CleanAsync();
        Check(f.Focus.FocusCalls == 1);
    }

    private static async Task ReplacedQueueAsync()
    {
        using var f = new Fixture();
        Check(f.Page.NavigateSettingsSearchResult(f.Result));
        var (next, focus) = f.AddResult(1400);
        Check(f.Page.NavigateSettingsSearchResult(next));
        f.Page.DispatcherQueue.RunOne();
        Check(f.Page.Pending && f.Page.SettingsContent.LayoutCalls == 0 && f.Page.SettingsScroll.Requests.Count == 0);
        f.Page.DispatcherQueue.RunOne();
        f.Page.SettingsScroll.Complete(await f.Started.Task);
        await f.CleanAsync();
        Check(f.Focus.FocusCalls == 0 && focus.FocusCalls == 1 && f.Page.SettingsScroll.Requests.Single().Y == 1320);
    }

    private static async Task ReplacedScrollAsync()
    {
        using var f = new Fixture();
        f.Start();
        var first = await f.Started.Task;
        var (next, focus) = f.AddResult(1400);
        Check(f.Page.NavigateSettingsSearchResult(next));
        f.Page.DispatcherQueue.RunOne();
        await UntilAsync(() => f.Page.SettingsScroll.Requests.Count == 2);
        Check(f.Page.SettingsScroll.Subscribers == 2);
        var second = f.Page.SettingsScroll.Requests.Last().CorrelationId;
        f.Page.SettingsScroll.Complete(first);
        await UntilAsync(() => f.Page.SettingsScroll.Subscribers == 1);
        Check(f.Page.Pending && f.Focus.FocusCalls == 0 && focus.FocusCalls == 0);
        f.Page.SettingsScroll.Complete(second);
        await f.CleanAsync();
        Check(f.Focus.FocusCalls == 0 && focus.FocusCalls == 1);
    }

    private static async Task CategoryLeaveAsync()
    {
        using var layout = new Fixture();
        layout.List.Containers.Clear();
        layout.Start();
        layout.Page.ViewModel.SelectedCategory = "other";
        await layout.CleanAsync();
        Check(layout.Page.SettingsScroll.Requests.Count == 0 && layout.Focus.FocusCalls == 0);
        using var scroll = new Fixture();
        scroll.Start();
        var active = await scroll.Started.Task;
        scroll.Page.ViewModel.SelectedCategory = "other";
        scroll.Page.SettingsScroll.Complete(active);
        await scroll.CleanAsync();
        Check(scroll.Focus.FocusCalls == 0 && Log.Warnings.Count == 0);
    }

    private static async Task CancelLayoutAsync()
    {
        using var layout = new Fixture();
        layout.List.Containers.Clear();
        layout.Start();
        layout.Page.Release();
        await layout.CleanAsync();
        Check(layout.Page.SettingsScroll.Requests.Count == 0 && layout.Focus.FocusCalls == 0);
        using var queued = new Fixture();
        Check(queued.Page.NavigateSettingsSearchResult(queued.Result));
        queued.Page.Release();
        Check(!queued.Page.NavigateSettingsSearchResult(queued.Result) && queued.Page.ViewModel.SelectionCalls == 1);
        queued.Page.DispatcherQueue.Drain();
        await queued.CleanAsync();
        Check(queued.Page.SettingsContent.LayoutCalls == 0 && queued.Page.SettingsScroll.Requests.Count == 0 && Log.Warnings.Count == 0);
    }

    private static async Task CancelScrollAsync()
    {
        using var f = new Fixture();
        f.Start();
        var old = await f.Started.Task;
        f.Page.Release();
        await f.CleanAsync();
        f.Page.SettingsScroll.Complete(old);
        Check(f.Focus.FocusCalls == 0 && Log.Warnings.Count == 0);
        f.Page.Reenter();
        var (newResult, newFocus) = f.AddResult(1400);
        Check(f.Page.NavigateSettingsSearchResult(newResult));
        f.Page.DispatcherQueue.RunOne();
        await UntilAsync(() => f.Page.SettingsScroll.Requests.Count == 2);
        var next = f.Page.SettingsScroll.Requests.Last().CorrelationId;
        // ScrollViewer 没有关联号回执，旧位置若不同于新目标不能完成当前导航。
        f.Page.SettingsScroll.Complete(old);
        Check(f.Focus.FocusCalls == 0 && newFocus.FocusCalls == 0 && f.Page.Pending);
        f.Page.SettingsScroll.Complete(next);
        await f.CleanAsync();
        Check(f.Focus.FocusCalls == 0 && newFocus.FocusCalls == 1);
    }

    private static async Task DispatcherRefusedAsync()
    {
        using var f = new Fixture();
        f.Page.DispatcherQueue.Accept = false;
        Check(f.Page.NavigateSettingsSearchResult(f.Result));
        Check(!f.Page.HasPendingOwner && f.Page.DispatcherQueue.Count == 0 && f.Focus.FocusCalls == 0);
        f.Page.DispatcherQueue.Accept = true;
        Check(f.Page.NavigateSettingsSearchResult(f.Result));
        Check(f.Page.NavigateSettingsSearchResult(new("category", "", "hosted")));
        f.Page.DispatcherQueue.Drain();
        await f.CleanAsync();
        Check(f.Page.ViewModel.SelectedCategory == "hosted" && f.Page.SettingsScroll.Requests.Count == 0);
    }

    private static async Task ScrollFailureAsync()
    {
        using var f = new Fixture();
        f.Page.SettingsScroll.OnScroll = _ => throw new InvalidOperationException("scroll boundary failure");
        f.Start();
        await f.CleanAsync();
        Check(f.Focus.FocusCalls == 0 && Log.Warnings.Single().Message == "scroll boundary failure");
    }

    private static async Task ClampedOffsetAsync()
    {
        using var f = new Fixture();
        f.Page.SettingsScroll.Reject = true;
        f.Start();
        await f.CleanAsync();
        Check(f.Page.SettingsScroll.Requests.Count == 1 && f.Focus.FocusCalls == 0);
        Check(Log.Warnings.Single() is InvalidOperationException);
        Check(f.Page.SettingsScroll.BringIntoViewOnFocusChange);
    }

    private static async Task FocusBringIntoViewAsync()
    {
        using var f = new Fixture();
        var suppressed = false;
        f.Focus.Focused = () => suppressed = !f.Page.SettingsScroll.BringIntoViewOnFocusChange;
        f.Page.SettingsScroll.OnScroll = request => f.Page.SettingsScroll.Complete(request.CorrelationId);
        f.Start();
        await f.CleanAsync();
        Check(suppressed && f.Page.SettingsScroll.BringIntoViewOnFocusChange);
        using var originalOff = new Fixture();
        originalOff.Page.SettingsScroll.BringIntoViewOnFocusChange = false;
        originalOff.Page.SettingsScroll.OnScroll = request => originalOff.Page.SettingsScroll.Complete(request.CorrelationId);
        originalOff.Start();
        await originalOff.CleanAsync();
        Check(!originalOff.Page.SettingsScroll.BringIntoViewOnFocusChange, "不得把原本关闭的自动滚动偏好改为开启");
    }

    private static async Task CompletionTimeoutAsync()
    {
        using var f = new Fixture();
        f.Start();
        await f.CleanAsync();
        Check(f.Focus.FocusCalls == 0 && f.Page.SearchMarker.Target is null && Log.Warnings.Single() is TimeoutException);
    }

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static void Check(bool condition, string message = "搜索导航契约不满足")
    {
        if (!condition) throw new InvalidOperationException(message);
    }
    private static async Task UntilAsync(Func<bool> condition)
    {
        var start = Stopwatch.StartNew();
        while (!condition())
        {
            if (start.Elapsed > Deadline) throw new TimeoutException("等待测试边界状态超时");
            await Task.Delay(1);
        }
    }

    private sealed class Fixture : IDisposable
    {
        public SettingsPage Page { get; } = new();
        public SettingSection Section { get; } = new();
        public SettingRow Row { get; } = new();
        public ItemsControl List { get; } = new() { Name = "SettingsRowsList" };
        public FrameworkElement Container { get; } = new();
        public FrameworkElement Target { get; } = new() { Top = 900 };
        public Control Focus { get; } = new();
        public SettingsSearchResult Result { get; }
        public TaskCompletionSource<int> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int SubscribersAtFocus { get; private set; } = -1;
        public Fixture()
        {
            Result = new("row", "section", "video", Section, Row);
            Section.Rows.Add(Row);
            List.ItemsSource = Section.Rows;
            List.Containers.Add(Row, Container);
            Container.Children.Add(Target);
            Target.Children.Add(new Control { Visibility = Visibility.Collapsed });
            Target.Children.Add(new Control { IsTabStop = false });
            Target.Children.Add(Focus);
            var wrapper = new FrameworkElement();
            wrapper.Children.Add(List);
            Page.SettingsSections.Children.Add(wrapper);
            Page.SettingsScroll.OnScroll = request => Started.TrySetResult(request.CorrelationId);
            Focus.Focused = () => SubscribersAtFocus = Page.SettingsScroll.Subscribers;
        }
        public (SettingsSearchResult Result, Control Focus) AddResult(double top)
        {
            var row = new SettingRow();
            var focus = new Control { Top = top };
            Section.Rows.Add(row);
            List.Containers.Add(row, focus);
            return (new("next", "section", "video", Section, row), focus);
        }
        public void Start()
        {
            Check(Page.NavigateSettingsSearchResult(Result) && Page.Pending);
            Page.DispatcherQueue.RunOne();
        }
        public Task CleanAsync() => UntilAsync(() => !Page.HasPendingOwner && Page.SettingsScroll.Subscribers == 0);
        public void Dispose() => Page.Dispose();
    }
}
