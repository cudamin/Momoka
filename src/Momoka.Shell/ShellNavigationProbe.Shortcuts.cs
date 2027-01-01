using System.Globalization;
using Momoka.Configuration;
using Momoka.Danmaku;
using Momoka.Infrastructure;
using Momoka.MoviePilot;
using Momoka.Mpv;
using Momoka.Playback;
using Momoka.Shell.Interop;
using Momoka.Shell.Localization;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Momoka.Translation;
using VirtualKey = Windows.System.VirtualKey;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private readonly List<Window> _shortcutProbeWindows = [];

    // 只在真实按键旅程开始前借用既有文字聚焦行程。后续失焦由按键入口拒绝，不再抢回前台。
    private async Task FocusShortcutWindowAsync()
    {
        var window = _window!;
        var before = Native.GetForegroundWindow();
        Native.GetWindowThreadProcessId(before, out var beforeProcess);
        var label = new TextBlock
        {
            Name = "ShortcutFocusTarget",
            Text = "快捷键输入检查",
            IsTextSelectionEnabled = false,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(24, 64, 0, 0)
        };
        var pointer = new ShellProbePointer(window.Handle);
        var stage = "host";
        try
        {
            Require(IsBrowsePointerHost(), "快捷键真实输入需要主屏可见的匿名探针窗口");
            _root.Children.Add(label);
            await LayoutAsync(label);
            stage = "focus";
            await FocusPointerWindowAsync(pointer, label);
            stage = "confirm";
            Require(pointer.PinAfterFocus() && pointer.CheckPosition()
                && Native.GetForegroundWindow() == window.Handle, "快捷键初始前台或指针起点不稳定");
            stage = "ready";
        }
        finally
        {
            try { pointer.Dispose(); }
            finally
            {
                _root.Children.Remove(label);
                var after = Native.GetForegroundWindow();
                Native.GetWindowThreadProcessId(after, out var afterProcess);
                File.AppendAllText(Path.Combine(_options.Paths.LogDirectory, "shortcut-focus.txt"),
                    $"stage={stage} target={window.Handle:X} before={before:X} beforePid={beforeProcess} " +
                    $"after={after:X} afterPid={afterProcess} probePid={Environment.ProcessId} " +
                    $"restored={pointer.Restored} interruption={pointer.Interruption ?? "none"}\n");
            }
        }
    }

    private async Task SettingsShortcutSearchAsync(int width)
    {
        using var fixture = CreateFixture();
        fixture.Settings.Shortcuts.Bindings["toggle-pause"] = "Ctrl+F9";
        fixture.Settings.Shortcuts.Bindings["video-pan-left"] = "";
        fixture.Settings.Shortcuts.Bindings["toggle-danmaku"] = "NumPadAdd";
        fixture.Settings.Danmaku.Enabled = true;
        using var moviePilot = new MoviePilotClient(new RejectNetwork());
        var paths = new AppPaths(Path.Combine(_options.Paths.Root, $"shortcut-search-{width}"));
        paths.EnsureCreated();
        var page = CreateMotionSettingsPage(fixture, moviePilot, paths);
        await page.ViewModel.ReloadAsync();
        page.SelectedCategory = "快捷键";
        // 正式设置住在框架 Window，而不是主播放器的 XAML 岛；验证同一种窗口的呈现生命周期。
        var content = new Grid();
        content.Children.Add(page);
        ThemeHost.Register(content);
        var settingsWindow = SettingsWindow.CreateCaptionedWindow(content);
        var windowRoot = (Grid)settingsWindow.Content;
        _shortcutProbeWindows.Add(settingsWindow); // 最后一个框架窗口关闭会终止应用，整轮结束后统一关闭。
        var handle = Microsoft.UI.Win32Interop.GetWindowFromWindowId(settingsWindow.AppWindow.Id);
        var ownerWindow = Microsoft.UI.Windowing.AppWindow.GetFromWindowId(Microsoft.UI.Win32Interop.GetWindowIdFromWindow(_window!.Handle));
        var workArea = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(ownerWindow.Id,
            Microsoft.UI.Windowing.DisplayAreaFallback.Nearest).WorkArea;
        // 检查窗摆在所选屏幕左上工作区，不沿用主窗居中偏移；窄窗才不会跨进用户的置顶聊天窗口。
        settingsWindow.AppWindow.Move(new Windows.Graphics.PointInt32(workArea.X + 24, workArea.Y + 24));
        settingsWindow.Activate();
        settingsWindow.AppWindow.ResizeClient(new Windows.Graphics.SizeInt32(width, 900));
        var presenter = settingsWindow.AppWindow.Presenter as Microsoft.UI.Windowing.OverlappedPresenter
            ?? throw new InvalidOperationException("设置探针窗口不是可核对置顶状态的普通窗口");
        var wasTopMost = presenter.IsAlwaysOnTop;
        presenter.IsAlwaysOnTop = true;
        try
        {
            BeginSettingsFixtureVisit(page);
            await LayoutAsync(page);
            // WinUI 的第二扇 Window 初始化会先送一次紧凑内容尺寸；等首帧后提交目标客户区，
            // 不能把仅有导航行的临时 154px 画面当作 900px 窄窗截图。
            await WaitForDiagnosticsFrameAsync();
            await ResizeSettingsProbeWindowAsync(settingsWindow, width, 900);
            await LayoutSettingsAsync(page);
            var globalSearch = Get<AutoSuggestBox>(page, "SettingsSearchBox");
            var searchBounds = globalSearch.TransformToVisual(windowRoot).TransformBounds(
                new Windows.Foundation.Rect(0, 0, globalSearch.ActualWidth, globalSearch.ActualHeight));
            var clientOrigin = new NativePoint();
            Require(Native.ClientToScreen(handle, ref clientOrigin), "无法读取设置窗口客户区起点");
            Require(Native.GetVisibleFrame(handle, out var windowBounds), "无法读取设置窗口边框");
            var caption = windowRoot.Children.OfType<Border>().Single(child => child.Name == "SettingsWindowTitleBar");
            var captionBounds = caption.TransformToVisual(windowRoot).TransformBounds(
                new Windows.Foundation.Rect(0, 0, caption.ActualWidth, caption.ActualHeight));
            Require(caption.ActualHeight > 0 && searchBounds.Top >= captionBounds.Bottom,
                "搜索框与独立标题栏重叠");
            var scale = content.XamlRoot.RasterizationScale;
            var captionMiddle = clientOrigin.Y + (int)Math.Round((captionBounds.Top + captionBounds.Height / 2) * scale);
            Require(Hit(windowBounds.Left + windowBounds.Width / 2, captionMiddle) == Native.HitCaption,
                "设置窗口顶部未保留可拖动标题栏");
            Require(Hit(windowBounds.Right - (int)Math.Round(20 * scale), captionMiddle) == Native.HitClose,
                "设置窗口关闭按钮被正文覆盖");
            foreach (var x in new[] { searchBounds.Left + 4, searchBounds.Right - 4 })
            {
                var px = clientOrigin.X + (int)Math.Round(x * scale);
                var py = clientOrigin.Y + (int)Math.Round((searchBounds.Top + 4) * scale);
                var hit = Hit(px, py);
                Require(hit == Native.HitClient, $"搜索框被窗口标题栏截获：宽{width}，命中{hit}");
            }
            File.WriteAllText(Path.Combine(_options.Paths.LogDirectory, $"settings-caption-{width}-evidence.txt"),
                $"标题栏高度={settingsWindow.AppWindow.TitleBar.Height}；客户区顶端={clientOrigin.Y}；窗口顶端={windowBounds.Top}；"
                + $"搜索框={searchBounds}；缩放={scale}；搜索框左右上缘均命中客户区。\n");
            int Hit(int x, int y) => (int)(long)Native.SendMessage(handle, Native.WmNcHitTest, IntPtr.Zero,
                new IntPtr(((y & 0xFFFF) << 16) | (x & 0xFFFF)));
            // 2026-11-24 用户令「给设置中的快捷键页面分区」：这一页不再是一张卡，按动作归组排成十四张；下列检查
            // 一律按「所有分区的行」合计来数，免得把分区变化当成丢行。
            var shortcutCards = page.ViewModel.Sections.Where(section => section.Category == "快捷键").ToList();
            var allRows = shortcutCards.SelectMany(section => section.Rows).ToList();
            var originalRows = allRows.OfType<SettingShortcutRow>().ToDictionary(row => row.Id);
            var sources = shortcutCards.Select(section => (Section: section, Rows: section.Rows)).ToList();
            var search = Get<AutoSuggestBox>(page, "ShortcutSearchBox");
            var clear = Get<Button>(page, "ClearShortcutSearchButton");
            Require(originalRows.Count == ShortcutCatalog.Actions.Count, "初始快捷键目录不完整");
            Require(allRows.Count == originalRows.Count + 7, "可改动作之外应只有六行附注和恢复入口");
            Require(shortcutCards.Count == 14, $"快捷键页应当分十四张卡，实际 {shortcutCards.Count} 张");
            Require(originalRows[ShortcutCatalog.ExitPlayback].ComboText == "Esc", "退出全屏／退出播放的可改行缺失或默认键不对");
            var notice = originalRows[ShortcutCatalog.DismissNotice];
            Require(notice.ComboText == "Esc" && notice.Label == "关闭提示", "关闭提示的可改行缺失或默认键不对");
            Require(originalRows[ShortcutCatalog.DismissSkip].ComboText == "Del", "关闭跳过提示的可改行缺失或默认键不对");
            Require(originalRows[ShortcutCatalog.TakeSkip].ComboText == "回车", "确认跳过的可改行缺失或默认键不对");
            // 四颗方向键的步长紧跟各自的快捷键行，且缩进一档（从属行）；数值仍是 PlaybackSettings 的那四个。
            foreach (var (actionId, label, seconds) in new[]
            {
                ("seek-backward", "快退跨度（秒）", fixture.Settings.Playback.SeekBackwardSeconds),
                ("seek-forward", "快进跨度（秒）", fixture.Settings.Playback.SeekForwardSeconds),
                ("seek-backward-long", "大步快退跨度（秒）", fixture.Settings.Playback.SeekBackwardLongSeconds),
                ("seek-forward-long", "大步快进跨度（秒）", fixture.Settings.Playback.SeekForwardLongSeconds)
            })
            {
                var index = allRows.FindIndex(row => row is SettingShortcutRow shortcut && shortcut.Id == actionId);
                Require(index >= 0, $"{label} 上面那颗快捷键行缺失");
                Require(index + 1 < allRows.Count && allRows[index + 1] is SettingNumberRow span
                    && span.Label == label && span.IsSubordinate && span.Value == seconds,
                    $"{label} 没有紧跟在 {actionId} 下面，或不是从属行");
            }
            Require(search.ActualWidth > 200 && clear.Visibility == Visibility.Collapsed, "搜索框过窄或空查询仍显示清空按钮");
            // 2026-11-24 用户令「在快退和快进下方新增，快进跨度（倍），长按箭头以这个倍速播放」、随后「快退也要」：
            // 快退与快进各挂一行倍率，紧跟各自的「跨度（秒）」，仍是从属行，范围 2～10，值来自 PlaybackSettings。
            foreach (var (actionId, label, note, value) in new[]
            {
                ("seek-backward", "长按快退倍率", "按住「快退」快捷键时，以该倍速倒放；内核不支持倒放时改为连续快退", fixture.Settings.Playback.SeekBackwardHoldMultiplier),
                ("seek-forward", "长按快进倍速", "按住「快进」快捷键时，以该倍速连续快进", fixture.Settings.Playback.SeekForwardHoldMultiplier)
            })
            {
                var multiplier = allRows.FindIndex(row => row is SettingNumberRow number && number.Label == label);
                var action = allRows.FindIndex(row => row is SettingShortcutRow shortcut && shortcut.Id == actionId);
                Require(multiplier > 0 && action >= 0 && multiplier == action + 2
                    && allRows[multiplier] is SettingNumberRow { IsSubordinate: true } number
                    && number.Minimum == PlaybackSettings.MinimumSeekHoldMultiplier
                    && number.Maximum == PlaybackSettings.MaximumSeekHoldMultiplier
                    && number.Value == value
                    && number.Note == note,
                    $"{label} 没有挂在 {actionId} 的步长下面，或范围、初值、说明不对");
                Require(allRows[multiplier - 1] is SettingNumberRow { Label: "快进跨度（秒）" }
                    || allRows[multiplier - 1] is SettingNumberRow { Label: "快退跨度（秒）" },
                    $"{label} 没有紧跟在同向的「跨度（秒）」下面");
            }
            await SaveShortcutScreenAsync($"settings-shortcut-search-all-{width}-screen.png");
            await CheckSettingsSearchPairAsync(page, windowRoot, width, SaveShortcutScreenAsync);

            var filters = Get<ItemsControl>(page, "ShortcutFilters");
            var editor = Descendants(search).OfType<TextBox>().Single();
            RadioButton[] Chips() => Descendants(filters).OfType<RadioButton>().ToArray();
            async Task CheckTabOrderAsync(ShortcutCaptureBox first, bool filtered)
            {
                var selected = Chips().Single(option => option.IsChecked == true);
                Control[] stops = filtered ? [editor, selected, clear, first] : [editor, selected, first];
                var navigation = new FindNextElementOptions { SearchRoot = windowRoot };
                var started = Environment.TickCount64;
                var trace = new List<object>();
                var step = 0;
                var deactivated = false;
                var presses = 0;
                bool Front() => Native.GetForegroundWindow() == handle;
                void Record(string kind, object data) => trace.Add(new { step, kind, ms = Environment.TickCount64 - started, foreground = Front(), data });
                object Location(object? value)
                {
                    var trail = new List<string>();
                    for (var node = value as FrameworkElement; node is not null && trail.Count < 8;
                        node = VisualTreeHelper.GetParent(node) as FrameworkElement)
                    {
                        trail.Add(node.GetType().Name + (node.Name.Length == 0 ? "" : "#" + node.Name));
                        if (node.Name.Length != 0) break;
                    }
                    return new
                    {
                        trail,
                        sameRoot = value is FrameworkElement element && element.XamlRoot == page.XamlRoot,
                        state = (value as Control)?.FocusState.ToString(),
                        tabStop = (value as Control)?.IsTabStop
                    };
                }
                void Activated(object sender, WindowActivatedEventArgs args)
                {
                    deactivated |= args.WindowActivationState == WindowActivationState.Deactivated;
                    Record("activation", args.WindowActivationState.ToString());
                }
                void Getting(object sender, GettingFocusEventArgs args) => Record("getting", new
                {
                    device = args.InputDevice.ToString(),
                    direction = args.Direction.ToString(),
                    state = args.FocusState.ToString(),
                    from = Location(args.OldFocusedElement),
                    proposed = Location(args.NewFocusedElement)
                });
                PointerEventHandler pressed = (_, args) => { presses++; Record("press", Location(args.OriginalSource)); };
                settingsWindow.Activated += Activated;
                windowRoot.GettingFocus += Getting;
                windowRoot.AddHandler(UIElement.PointerPressedEvent, pressed, true);
                try
                {
                    Require(first.Focus(FocusState.Keyboard), "首个快捷键按键框无法接收焦点");
                    Control origin = first;
                    foreach (var direction in new[] { FocusNavigationDirection.Previous, FocusNavigationDirection.Next })
                    {
                        var path = direction == FocusNavigationDirection.Previous ? stops.Reverse() : stops;
                        foreach (var expected in path.Skip(1))
                        {
                            step++;
                            var before = FocusManager.GetFocusedElement(page.XamlRoot);
                            Record("before", new { direction = direction.ToString(), focus = Location(before), expected = Location(expected) });
                            var moved = FocusManager.TryMoveFocus(direction, navigation);
                            var immediate = FocusManager.GetFocusedElement(page.XamlRoot);
                            Record("immediate", Location(immediate));
                            await LayoutAsync(page);
                            var actual = FocusManager.GetFocusedElement(page.XamlRoot) as FrameworkElement;
                            var result = ShortcutTabObservation.Observe(origin, expected, before, moved, immediate, actual);
                            Record("settled", new { focus = Location(actual), result, deactivated, presses });
                            static string Describe(FrameworkElement? control) => control is null ? "无焦点"
                                : $"{control.GetType().Name}({control.Name}, {AutomationProperties.GetName(control)})";
                            var reading = $"筛选={filtered} {direction} 移动={moved} 期望={Describe(expected)} 实际={Describe(actual)}";
                            File.AppendAllText(Path.Combine(_options.Paths.LogDirectory, $"settings-shortcut-tab-{width}-evidence.txt"), reading + "\n");
                            Require(moved && ReferenceEquals(actual, expected), reading + $"，轨迹={result.Outcome} 失活={deactivated} 按下={presses}");
                            origin = expected;
                        }
                    }
                }
                finally
                {
                    settingsWindow.Activated -= Activated;
                    windowRoot.GettingFocus -= Getting;
                    windowRoot.RemoveHandler(UIElement.PointerPressedEvent, pressed);
                    await WritePerformanceEvidenceAsync($"settings-shortcut-tab-{width}-{(filtered ? "filtered" : "all")}.json",
                        new { process = Environment.ProcessId, width, filtered, deactivated, presses, trace });
                }
            }
            async Task FilterAsync(string title)
            {
                var chip = Chips().Single(option => AutomationProperties.GetName(option) == title);
                Require(chip.Focus(FocusState.Keyboard), $"不能聚焦快捷键分区 {title}");
                var peer = FrameworkElementAutomationPeer.CreatePeerForElement(chip);
                var item = peer?.GetPattern(PatternInterface.SelectionItem) as ISelectionItemProvider
                    ?? throw new InvalidOperationException($"快捷键分区 {title} 没有单选语义");
                item.Select();
                await UntilAsync(() => item.IsSelected && page.ViewModel.ShortcutFilters.Single(x => x.IsSelected).Label == title);
                await LayoutAsync(page);
                Require(Chips().Count(x => x.IsChecked == true) == 1 && ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), chip),
                    $"切换 {title} 未保持焦点或单选状态");
            }
            Require(Chips().Length == shortcutCards.Count + 1 && Chips().First().IsChecked == true, "分区或默认选择缺失");
            foreach (var chip in Chips())
            {
                var at = chip.TransformToVisual(filters).TransformPoint(new());
                Require(at.X >= -1 && at.X + chip.ActualWidth <= filters.ActualWidth + 1 && chip.ActualHeight >= 32,
                    $"标签被裁切 {chip.Content}，尺寸 {chip.ActualWidth}×{chip.ActualHeight}");
            }
            // 浏览导航接在原有动作分组之后；从当前第一行进入，核对筛选栏到播放动作的真实边界。
            var firstShortcut = Shown().First();
            Require(firstShortcut.Id == "toggle-pause", "完整快捷键列表没有保留播放动作首项");
            await CheckTabOrderAsync(Descendants(page).OfType<ShortcutCaptureBox>()
                .Single(box => ReferenceEquals(box.DataContext, firstShortcut)), filtered: false);
            await FilterAsync("字幕");
            Require(Shown().Count() == 18 && Shown().All(x => shortcutCards.Single(c => c.Title == "字幕").Rows.Contains(x)), "分区未缩小范围");
            await QueryAsync("Alt + [");
            Require(Shown().Single().Id == "subtitle-scale-down", "分类和按键没有取交集");
            var subtitleRows = Descendants(page).OfType<ItemsControl>().Single(control => control.Name == "SettingsRowsList"
                && control.Tag is SettingSection { Category: "快捷键", Title: "字幕" });
            var result = Descendants(subtitleRows).OfType<ShortcutCaptureBox>().Single();
            Require(!page.HasConditionalTransitions(subtitleRows) && !page.HasConditionalMotion(subtitleRows)
                && ReferenceEquals(result.DataContext, Shown().Single()) && result.Combo == "Alt + [",
                "快捷键计数更新后旧行仍在淡出或按键框不是唯一匹配项");
            await SaveShortcutScreenAsync($"settings-shortcut-filter-{width}-screen.png");
            await CheckTabOrderAsync(result, filtered: true);
            await FilterAsync("播放与进度");
            Require(!Shown().Any() && !AllRows().Contains(originalRows["seek-forward"])
                && page.ViewModel.ShortcutSearchSummary.StartsWith("找到 0 项", StringComparison.Ordinal), "空交集仍保留动作");
            // 切换分区后模板可能重建。只申请一次焦点，等实际编辑框和清空按钮都就绪。
            editor = Descendants(search).OfType<TextBox>().Single();
            var clearText = Descendants(editor).OfType<Button>().Single(b => b.Name == "DeleteButton");
            bool ClearTextReady() => Native.GetForegroundWindow() == handle
                && ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), editor)
                && editor.Text == "Alt + [" && search.Text == editor.Text && page.ViewModel.ShortcutSearchQuery == editor.Text
                && clearText.IsLoaded && clearText.IsEnabled && clearText.Visibility == Visibility.Visible
                && clearText.ActualWidth > 0 && clearText.ActualHeight > 0;
            Require(!ClearTextReady(), "分类持有焦点时误判为可清空文字");
            Require(editor.Focus(FocusState.Keyboard), "快捷键搜索框无法获取键盘焦点");
            try { await UntilAsync(ClearTextReady); }
            catch (TimeoutException error)
            {
                var state = $"清空文本按钮未就绪：宽{width}，前台={Native.GetForegroundWindow() == handle}，焦点={editor.FocusState}，"
                    + $"输入长度={editor.Text.Length}/{search.Text.Length}/{page.ViewModel.ShortcutSearchQuery.Length}，"
                    + $"按钮={clearText.Visibility}/{clearText.IsEnabled}，尺寸={clearText.ActualWidth}×{clearText.ActualHeight}";
                await SaveReturnFrameAsync(page, $"settings-shortcut-clear-timeout-{width}-render.png");
                throw new TimeoutException(state, error);
            }
            ((IInvokeProvider)new ButtonAutomationPeer(clearText).GetPattern(PatternInterface.Invoke)).Invoke();
            await UntilAsync(() => search.Text.Length == 0 && page.ViewModel.ShortcutSearchQuery.Length == 0);
            Require(Shown().Count() == 12 && AllRows().Count == 19, "清空文字应保留分类及全部从属参数");
            await QueryAsync("长按快进倍速");
            Require(Shown().Count() == 1 && page.ViewModel.ShortcutSearchSummary.StartsWith("找到 1 项", StringComparison.Ordinal),
                $"附属设置不应计入可改动作数，实测 {page.ViewModel.ShortcutSearchSummary}");
            Require(AllRows() is [SettingShortcutRow { Id: "seek-forward" }, SettingNumberRow, SettingNumberRow, SettingFactRow],
                "按附属参数查找没有一起显示动作、跨度和倍率");
            ((IInvokeProvider)new ButtonAutomationPeer(clear).GetPattern(PatternInterface.Invoke)).Invoke();
            await UntilAsync(() => Shown().Count() == originalRows.Count && search.Text.Length == 0);
            Require(Chips().First().IsChecked == true && Descendants(search).Any(x => ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), x)),
                "清空筛选没有恢复全部或焦点未回到输入框");
            await QueryAsync("字幕");
            Require(Shown().Any() && Shown().All(row => row.Label.Contains("字幕", StringComparison.Ordinal)), "操作名过滤不准确");
            Require(sources.All(source => ReferenceEquals(source.Rows, source.Section.Rows))
                && Shown().All(row => ReferenceEquals(row, originalRows[row.Id])), "搜索重建了行或 ItemsSource");
            Require(clear.Visibility == Visibility.Visible && page.ViewModel.ShortcutSearchSummary.StartsWith("找到 ", StringComparison.Ordinal), "查询回执或清空入口缺失");
            await SaveShortcutScreenAsync($"settings-shortcut-search-subtitle-{width}-screen.png");

            var summary = Get<TextBlock>(page, "ShortcutSearchSummary");
            var withPlus = allRows.OfType<SettingShortcutRow>().Where(row => row.ComboText.Contains('+')).ToArray();
            Require(withPlus.Length < originalRows.Count && withPlus.Contains(originalRows["toggle-danmaku"]),
                "加号对照组缺少无加号的按键或小键盘加号");
            foreach (var plus in new[] { "+", "＋" })
            {
                await QueryAsync(plus);
                Require(Shown().SequenceEqual(withPlus) && summary.Text == $"找到 {withPlus.Length} 项 · 共 {originalRows.Count} 个可改快捷键",
                    $"单独搜索 {plus} 应只显示当前组合键和小键盘加号，实测 {summary.Text}");
            }
            await SaveShortcutScreenAsync($"settings-shortcut-search-plus-{width}-screen.png");

            await QueryAsync("ctrl + f9");
            Require(Shown().Select(row => row.Id).SequenceEqual(new[] { "toggle-pause" }), "没有按当前自定义组合键过滤");
            var capture = Descendants(page).OfType<ShortcutCaptureBox>().Single(box => AutomationProperties.GetName(box) == "播放 / 暂停");
            // 点方框要由它自己接焦点：设置页的空白处处理器若把它当成空白，会立刻夺走焦点并退出抓键态。
            var captureLabel = Get<TextBlock>(capture, "ComboLabel");
            Require(SettingsPage.HandlesPointerFocus(captureLabel), "点快捷键抓键框仍会被设置页抢走焦点");
            Require(capture.Focus(FocusState.Programmatic), "快捷键抓键框不能取得焦点");
            page.OnSettingsPointerPressed(captureLabel);
            await LayoutAsync(page);
            Require(ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), capture),
                "点快捷键抓键框时设置页把焦点交给了卡片滚动区");
            // 退出编辑（点空白处）应当落在滚动区本身：ScrollViewer 默认 IsTabStop=false，直接 Focus 会把焦点
            // 转给第一个子控件 —— 在快捷键卡上正好是搜索框，用户看到的就是「搜索框被自动触发」。
            var cards = Get<StackPanel>(page, "SettingsCardsContent");
            var scroll = Get<ScrollViewer>(page, "SettingsScroll");
            Require(!SettingsPage.HandlesPointerFocus(cards), "点空白处仍应交给卡片滚动区");
            Require(capture.Focus(FocusState.Programmatic), "快捷键抓键框不能取得焦点");
            page.OnSettingsPointerPressed(cards);
            await LayoutAsync(page);
            Require(ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), scroll),
                "点空白处把焦点交给了快捷键搜索框");
            Require(capture.Focus(FocusState.Keyboard), "改绑前无法用键盘聚焦按键框");
            var notifications = 0;
            void Bound() => notifications++;
            ShellPrefs.ShortcutsChanged += Bound;
            try { originalRows["toggle-pause"].OnCommitted(capture, "Ctrl+F8"); }
            finally { ShellPrefs.ShortcutsChanged -= Bound; }
            Require(notifications == 1 && ShortcutCatalog.TryParse("Ctrl+F8", out var next)
                && ShortcutCatalog.Lookup(fixture.Settings.Shortcuts.Bindings, next) == "toggle-pause"
                && ShortcutCatalog.TryParse("Ctrl+F9", out var old)
                && ShortcutCatalog.Lookup(fixture.Settings.Shortcuts.Bindings, old) != "toggle-pause",
                "改绑后没有更新播放器映射或通知");
            await LayoutAsync(page);
            Require(!Shown().Any(), "改绑后旧键仍留在搜索结果");
            Require(ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), editor),
                $"改绑移除当前结果后未回到快捷键搜索框，焦点在 {FocusManager.GetFocusedElement(page.XamlRoot)}");
            Require(shortcutCards.Last().HeadingVisibility == Visibility.Collapsed, "仅剩重置按钮时仍有退出标题");
            await QueryAsync("ctrl+f8");
            Require(Shown().Single().ComboText == "Ctrl + F8", "改绑后新键没有立即可搜索");
            await QueryAsync("空格");
            Require(!Shown().Any(), "已改绑的动作仍能按原默认键找到");

            await QueryAsync("Alt + [");
            Require(Shown().Single().Id == "subtitle-scale-down", "方括号组合键搜索失败");
            await QueryAsync("Del");
            Require(shortcutCards.Last().HeadingVisibility == Visibility.Visible, "退出和跳过动作出现后未恢复标题");
            Require(Shown().Single().Id == ShortcutCatalog.DismissSkip && AllRows().Count == 2,
                "Del 搜索应命中关闭跳过提示的可改行与恢复入口");
            await QueryAsync("回车");
            Require(Shown().Select(row => row.Id).SequenceEqual(["browse-play", ShortcutCatalog.TakeSkip]) && AllRows().Count == 3,
                "回车搜索应同时命中详情播放、确认跳过与恢复入口");
            await QueryAsync("未设置");
            Require(Shown().Single().Id == "video-pan-left", "未设置搜索未显示解绑动作");
            await QueryAsync("Esc");
            Require(Shown().Select(row => row.Id).SequenceEqual(new[] { ShortcutCatalog.ExitPlayback, ShortcutCatalog.DismissNotice })
                && AllRows().Count == 3, "Esc 搜索应命中退出、关闭提示与恢复入口");
            await SaveShortcutScreenAsync($"settings-shortcut-search-esc-{width}-screen.png");
            originalRows[ShortcutCatalog.ExitPlayback].OnCommitted(capture, "Ctrl+F10");
            await LayoutAsync(page);
            Require(Shown().Single() == notice, "改绑退出动作应保留关闭提示的 Esc");
            await QueryAsync("关闭提示");
            var noticeCapture = Descendants(page).OfType<ShortcutCaptureBox>().Single(box => AutomationProperties.GetName(box) == "关闭提示");
            Require(noticeCapture.Combo == "Esc" && AutomationProperties.GetHelpText(noticeCapture) == "此键仅在集成播放器生效。",
                "关闭提示未显示默认键或集成播放器说明");
            var clearNotice = Get<Button>(noticeCapture, "ClearButton");
            var clearNoticePeer = new ButtonAutomationPeer(clearNotice);
            Require(clearNoticePeer.GetName() == $"清除快捷键 · {notice.DisplayLabel}", "关闭提示的清除按钮缺少具体动作名");
            ((IInvokeProvider)clearNoticePeer.GetPattern(PatternInterface.Invoke)).Invoke();
            await UntilAsync(() => noticeCapture.Combo == "未设置");
            Require(clearNoticePeer.GetName() == $"清除快捷键 · {notice.DisplayLabel}", "清除后按钮的动作名改变或重复");
            Require(fixture.Settings.Shortcuts.Bindings[notice.Id] == "" && originalRows[ShortcutCatalog.ExitPlayback].ComboText == "Ctrl + F10",
                "清除关闭提示失败或影响了退出动作");
            notice.OnCommitted(noticeCapture, "Ctrl+F8");
            await LayoutAsync(page);
            Require(noticeCapture.Combo == "Ctrl + F8", "关闭提示未能与播放／暂停共用按键");
            await QueryAsync("Ctrl+F10");
            Require(Shown().Single().Id == ShortcutCatalog.ExitPlayback, "退出动作没有按新键参与搜索");

            // 提示键与普通动作重叠时不弹替换框，也不交换普通动作的键；两条提示动作各自保持可达。
            originalRows[ShortcutCatalog.DismissSkip].OnCommitted(capture, "Ctrl+F8");
            originalRows[ShortcutCatalog.TakeSkip].OnCommitted(capture, "F");
            await LayoutAsync(page);
            Require(originalRows[ShortcutCatalog.DismissSkip].ComboText == "Ctrl + F8"
                && originalRows["toggle-pause"].ComboText == "Ctrl + F8"
                && originalRows[ShortcutCatalog.TakeSkip].ComboText == "F"
                && originalRows["toggle-fullscreen"].ComboText == "F",
                "跳过提示键与普通键重叠后没有即时刷新，或改变了普通动作");
            await QueryAsync("Ctrl+F8");
            Require(Shown().Select(row => row.Id).ToHashSet(StringComparer.Ordinal)
                .SetEquals(new[] { "toggle-pause", ShortcutCatalog.DismissNotice, ShortcutCatalog.DismissSkip }),
                "共用按键搜索没有同时显示关闭提示、关闭跳过提示和普通动作");
            await QueryAsync("Del");
            Require(!Shown().Any(), "提示动作改绑后仍能用旧 Del 找到");
            await QueryAsync("回车");
            Require(Shown().Single().Id == "browse-play", "改绑确认跳过后，回车应只命中详情播放");

            await QueryAsync("→");
            var forward = originalRows["seek-forward"];
            var right = new KeyStroke("Right", false, false, false);
            var rebound = new KeyStroke("F24", true, false, false);
            ShortcutCaptureBox ForwardBox() => Descendants(page).OfType<ShortcutCaptureBox>()
                .Single(box => AutomationProperties.GetName(box) == forward.DisplayLabel);
            void CheckMapping(string? rightAction, string? reboundAction)
            {
                var bindings = fixture.Settings.Shortcuts.Bindings;
                var video = VideoWindowShortcuts.Bindings(bindings);
                Require(ShortcutCatalog.Lookup(bindings, right) == rightAction && ShortcutCatalog.Lookup(bindings, rebound) == reboundAction
                    && video["RIGHT"] == (rightAction ?? "") && video.GetValueOrDefault("Ctrl+F24") == reboundAction,
                    "集成与独立播放器的快进按键映射没有同步更新");
            }
            CheckMapping(forward.Id, null);
            Require(Shown().Contains(forward) && ForwardBox().Combo == "→", "未找到默认右方向键和对应按键框");
            // 这里从录制完成事件的接收端提交组合键，清除走控件。物理按键录制由外部键盘流程单独验证。
            forward.OnCommitted(ForwardBox(), "Ctrl+F24");
            await LayoutAsync(page);
            CheckMapping(null, forward.Id);
            Require(!Shown().Contains(forward) && Shown().Any(row => row.Id == "seek-forward-fine"),
                "改绑后旧箭头仍命中快进说明，或误删了仍绑定 Shift + → 的精细快进");
            await QueryAsync("Ctrl + F24");
            Require(AllRows() is [SettingShortcutRow { Id: "seek-forward" }, SettingNumberRow, SettingNumberRow, SettingFactRow]
                && ForwardBox().Combo == "Ctrl + F24" && summary.Text == $"找到 1 项 · 共 {originalRows.Count} 个可改快捷键",
                "快进改绑后新键未立即显示，或从属参数被漏掉、重复计数");
            await SaveShortcutScreenAsync($"settings-shortcut-search-rebound-{width}-screen.png");
            var clearForward = Get<Button>(ForwardBox(), "ClearButton");
            var clearForwardPeer = new ButtonAutomationPeer(clearForward);
            Require(clearForwardPeer.GetName() == $"清除快捷键 · {forward.DisplayLabel}", "反复筛选后快进清除按钮没有准确的动作名");
            Require(clearForward.Focus(FocusState.Keyboard), "无法用键盘聚焦清除按钮");
            ((IInvokeProvider)clearForwardPeer.GetPattern(PatternInterface.Invoke)).Invoke();
            await UntilAsync(() => forward.ComboText == "未设置" && !Shown().Any());
            await LayoutAsync(page);
            Require(ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), editor), "清除按键移除当前结果后未回到快捷键搜索框");
            CheckMapping(null, null);
            await QueryAsync("→");
            Require(!Shown().Contains(forward), "清除快进后仍按默认方向键命中");
            await QueryAsync("默认 →");
            Require(Shown().SequenceEqual([forward]) && ForwardBox().Combo == "未设置" && AllRows().OfType<SettingNumberRow>().Count() == 2,
                "明确查询默认按键说明时，未一起显示未绑定的快进及两个从属参数");

            await QueryAsync("zzzz-not-a-shortcut");
            Require(!Shown().Any() && AllRows().Any(row => row.Label == "没有找到匹配的快捷键"), "空结果提示缺失");
            Require(AllRows().Any(row => row.Label == "恢复默认快捷键"), "搜索结果为空时丢了恢复默认入口");
            await SaveShortcutScreenAsync($"settings-shortcut-search-empty-{width}-screen.png");
            var emptyText = Descendants(page).OfType<TextBlock>().Single(text => text.Text == "没有找到匹配的快捷键");
            var shownEmptyPixels = EmptyPixels();
            var rejectedInvalidWindow = false;
            try { CompositionPlaybackProbe.BrightPixels(IntPtr.Zero, new Windows.Foundation.Rect(0, 0, 1, 1)); }
            catch (InvalidOperationException) { rejectedInvalidWindow = true; }
            Require(rejectedInvalidWindow, "屏幕采样没有拒绝无效窗口句柄");
            var hiddenEmptyPixels = -1;
            emptyText.Opacity = 0;
            try
            {
                await SaveReturnFrameAsync(page, $"settings-shortcut-search-empty-hidden-{width}-render.png");
                await SettleShortcutPictureAsync();
                await CompositionPlaybackProbe.SaveScreenAsync(handle, Path.Combine(_options.Paths.LogDirectory,
                    $"settings-shortcut-search-empty-hidden-{width}-screen.png"));
                hiddenEmptyPixels = EmptyPixels();
            }
            finally { emptyText.Opacity = 1; }

            await FilterAsync("弹幕");
            await QueryAsync("弹幕");
            Require(Shown().Count() == 5 && Shown().Any(row => row.Id == "open-danmaku-menu"), "弹幕设置入口缺失");
            async Task ToggleDanmakuAsync(bool expected)
            {
                await LayoutSettingsAsync(page, "弹幕");
                var toggle = Descendants(page).OfType<ToggleSwitch>().Single(control => AutomationProperties.GetName(control) == "启用弹幕");
                Require(toggle.IsOn != expected && toggle.Focus(FocusState.Keyboard), "弹幕开关初值错误或无法取得键盘焦点");
                ((IToggleProvider)new ToggleSwitchAutomationPeer(toggle).GetPattern(PatternInterface.Toggle)).Toggle();
                await UntilAsync(() => fixture.Settings.Danmaku.Enabled == expected && page.ViewModel.DanmakuReady == expected);
                await LayoutSettingsAsync(page, "快捷键");
                Require(fixture.Settings.Shortcuts.Bindings["toggle-danmaku"] == "NumPadAdd", "切换弹幕可用性丢失了弹幕自定义按键");
            }
            await ToggleDanmakuAsync(false);
            Require(Chips().All(x => !Equals(x.Content, "弹幕")) && Chips().First().IsChecked == true, "失效分类未收起");
            Require(!Shown().Any() && search.Text == "弹幕" && summary.Text == $"找到 0 项 · 共 {originalRows.Count - 5} 个可改快捷键",
                "隐藏弹幕动作时搜索词或可改动作总数错误");
            await SaveShortcutScreenAsync($"settings-shortcut-search-unavailable-{width}-screen.png");
            await ToggleDanmakuAsync(true);
            Require(Chips().Single(x => x.IsChecked == true).Content as string == "弹幕", "恢复能力后未回到选中的分区");
            Require(Shown().Count() == 5 && fixture.Settings.Shortcuts.Bindings["toggle-pause"] == "Ctrl+F8"
                && Shown().Single(row => row.Id == "toggle-danmaku").ComboText == "小键盘 +"
                && summary.Text == $"找到 5 项 · 共 {originalRows.Count} 个可改快捷键", "恢复可用性丢了动作或改绑偏好");
            await SaveShortcutScreenAsync($"settings-shortcut-search-available-{width}-screen.png");
            page.SelectedCategory = "播放行为";
            await LayoutAsync(page);
            Require(page.ViewModel.ShortcutSearchVisibility == Visibility.Collapsed, "快捷键搜索漏到其他分类");
            page.SelectedCategory = "快捷键";
            await LayoutAsync(page);
            Require(search.Text == "弹幕" && Shown().Count() == 5, "切换分类后搜索状态没有保留");

            // 前一段故意验证「弹幕」分区跨页保留。换到音量和窗口动作前，用真实按钮同时清空分区和文字。
            ((IInvokeProvider)new ButtonAutomationPeer(clear).GetPattern(PatternInterface.Invoke)).Invoke();
            await UntilAsync(() => search.Text.Length == 0 && Chips().First().IsChecked == true
                && Shown().Count() == originalRows.Count && clear.Visibility == Visibility.Collapsed);
            Require(Shown().Any(row => row.Id == "toggle-mute") && Shown().Any(row => row.Id == "toggle-pin"),
                "清空弹幕分区后音量或窗口动作没有恢复");

            // 重新进入仍保留弹幕分区。先验证交集，再从真实分区按钮回到全部动作。
            await FilterAsync("弹幕");
            await QueryAsync("弹幕");
            Require(Shown().Count() == 5, "清除后未能重新进入弹幕分区");
            await QueryAsync("静音");
            Require(!Shown().Any(), "弹幕分区不应命中静音");
            await FilterAsync("全部");
            Require(Shown().Contains(originalRows["toggle-mute"]) && search.Text == "静音", "切到全部后没有恢复静音搜索结果");

            var pause = originalRows["toggle-pause"];
            var mute = originalRows["toggle-mute"];
            var pan = originalRows["video-pan-left"];
            await QueryAsync("播放 / 暂停");
            var before = fixture.Settings.Shortcuts.Bindings;
            await ConflictAsync(pause, "静音", "将改用「Ctrl + F8」。", accept: false);
            Require(ReferenceEquals(before, fixture.Settings.Shortcuts.Bindings) && pause.ComboText == "Ctrl + F8" && mute.ComboText == "M",
                "取消替换后快捷键被改写");
            await ConflictAsync(pause, "静音", "将改用「Ctrl + F8」。", accept: true);
            await UntilAsync(() => pause.ComboText == "M" && mute.ComboText == "Ctrl + F8");
            await QueryAsync("Ctrl+F8");
            Require(Shown().Contains(mute) && !Shown().Contains(pause) && VideoWindowShortcuts.Bindings(fixture.Settings.Shortcuts.Bindings)["Ctrl+F8"] == mute.Id,
                "交换后搜索结果或独占播放器仍将原键分配给暂停");
            await SaveShortcutScreenAsync($"settings-shortcut-swapped-{width}-screen.png");
            await QueryAsync("画面左移");
            await ConflictAsync(pan, "播放 / 暂停", "将解绑。", accept: true);
            await UntilAsync(() => pause.ComboText == "未设置" && pan.ComboText == "M");
            var exchanged = fixture.Settings.Shortcuts.Bindings;
            var m = new KeyStroke("M", false, false, false);
            Require(ShortcutCatalog.Lookup(exchanged, m) == pan.Id && VideoWindowShortcuts.Bindings(exchanged)[VideoWindowShortcuts.Key(m)!] == pan.Id
                && exchanged[pause.Id] == "" && exchanged[mute.Id] == "Ctrl+F8", "原键为空时未解绑占用者或影响了无关绑定");
            await QueryAsync("未设置");
            Require(Shown().Contains(pause) && !Shown().Contains(pan), "解绑后未设置搜索结果与实际按键不一致");

            async Task ConflictAsync(SettingShortcutRow row, string occupant, string effect, bool accept)
            {
                var box = Descendants(page).OfType<ShortcutCaptureBox>().Single(b => ReferenceEquals(b.DataContext, row));
                Require(box.Focus(FocusState.Keyboard), "冲突验证无法聚焦 " + row.Id);
                Call(box, "StartCapture", FocusState.Keyboard);
                Require(box.IsCapturing, "冲突验证未进入抓键状态");
                Call(box, "FinishCapture", "M", true);
                ContentDialog? PendingDialog() => VisualTreeHelper.GetOpenPopupsForXamlRoot(page.XamlRoot)
                    .SelectMany(popup => Descendants(popup.Child)).OfType<ContentDialog>()
                    .SingleOrDefault(dialog => Equals(dialog.Title, "替换快捷键"));
                await UntilAsync(() => PendingDialog() is not null);
                var dialog = PendingDialog()!;
                await LayoutAsync(dialog);
                Require(dialog.DefaultButton == ContentDialogButton.Close && dialog.PrimaryButtonText == "替换" && dialog.CloseButtonText == "取消"
                    && Equals(dialog.Content, $"「M」已绑定到「{occupant}」。确认后，新动作会使用这个键；「{occupant}」{effect}"),
                    $"快捷键冲突确认与当前绑定不符：{dialog.Content}");
                if (accept) await SaveShortcutScreenAsync($"settings-shortcut-conflict-{row.Id}-{width}-screen.png");
                if (accept) ClickDialogPrimary(dialog);
                else ((IInvokeProvider)new ButtonAutomationPeer((Button)DialogDismiss.TemplatePart(dialog, "CloseButton")!).GetPattern(PatternInterface.Invoke)).Invoke();
                await UntilAsync(() => PendingDialog() is null);
                await LayoutAsync(page);
            }

            // 名称搜索使解绑后的行留在原位。走模板内真实的清除按钮，确认提示不改变焦点和命中。
            using var preference = new ProbeMotionScope();
            try
            {
                foreach (var (id, enabled) in new[] { ("toggle-mute", true), ("toggle-pin", false) })
                {
                    HomeMotion.ApplyPreference(enabled);
                    var row = originalRows[id];
                    await QueryAsync(row.Label);
                    Require(Shown().Any(candidate => candidate.Id == id), $"清除按键前搜索结果不含 {id}");
                    var box = Descendants(page).OfType<ShortcutCaptureBox>().Single(b => AutomationProperties.GetName(b) == row.Label);
                    var label = Get<TextBlock>(box, "ComboLabel");
                    var erase = Get<Button>(box, "ClearButton");
                    Require(HomeMotion.CurrentBoard(label) is null && label.Text == row.ComboText && erase.Focus(FocusState.Keyboard),
                        id + " 初始回填误播，或不能聚焦清除按钮");
                    await LayoutAsync(page);
                    var original = erase.TransformToVisual(page).TransformPoint(new(0, 0));
                    var action = (IInvokeProvider)new ButtonAutomationPeer(erase).GetPattern(PatternInterface.Invoke);
                    action.Invoke();
                    await UntilAsync(() => label.Text == "未设置" && row.ComboText == label.Text);
                    Require(ShortcutCatalog.Resolve(fixture.Settings.Shortcuts.Bindings)[id].IsEmpty && !box.IsCapturing,
                        id + " 清除后显示与存下的绑定不符");
                    if (HomeMotion.AnimationsEnabled)
                    {
                        await SampleLibraryMotionAsync("清空快捷键 " + width, label, () => label.Opacity);
                        await UntilAsync(() => HomeMotion.CurrentBoard(label) is null);
                    }
                    else Require(HomeMotion.CurrentBoard(label) is null, "关闭动画后仍在播放快捷键反馈");
                    var final = erase.TransformToVisual(page).TransformPoint(new(0, 0));
                    Require(Math.Abs(original.X - final.X) < 1 && Math.Abs(original.Y - final.Y) < 1
                        && ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), erase) && label.Opacity == 1
                        && label.RenderTransform is not TranslateTransform { Y: not 0 }, id + " 清除键移动、失焦或文字没有归位");
                    action.Invoke();
                    await WaitForDiagnosticsFrameAsync();
                    Require(HomeMotion.CurrentBoard(label) is null && label.Text == "未设置", id + " 空白键再次清除误播");
                    await SaveShortcutScreenAsync($"settings-shortcut-cleared-{id}-{width}-screen.png");
                }
            }
            finally { preference.Restore(); }
            await QueryAsync("弹幕");

            var reset = AllRows().OfType<SettingFactRow>().Single(row => row.Label == "恢复默认快捷键");
            var resetButton = Descendants(page).OfType<Button>().Single(b => ReferenceEquals(b.Command, reset.RunCommand));
            ((IInvokeProvider)new ButtonAutomationPeer(resetButton).GetPattern(PatternInterface.Invoke)).Invoke();
            await UntilAsync(() => fixture.Settings.Shortcuts.Bindings.Count == 0);
            await LayoutAsync(page);
            Require(fixture.Settings.Shortcuts.Bindings.Count == 0, "搜索中恢复默认只清了可见动作");
            CheckMapping(forward.Id, null);
            ((IInvokeProvider)new ButtonAutomationPeer(clear).GetPattern(PatternInterface.Invoke)).Invoke();
            await LayoutAsync(page);
            Require(search.Text.Length == 0 && Shown().Count() == ShortcutCatalog.Actions.Count, "清空搜索没有恢复完整列表");
            Require(AllRows().Count == ShortcutCatalog.Actions.Count + 7
                && originalRows[ShortcutCatalog.ExitPlayback].ComboText == "Esc"
                && notice.ComboText == "Esc"
                && originalRows[ShortcutCatalog.DismissSkip].ComboText == "Del"
                && originalRows[ShortcutCatalog.TakeSkip].ComboText == "回车",
                "搜索中恢复默认后退出、关闭提示和确认跳过没有恢复默认键，或行数不正确");
            Require(sources.All(source => ReferenceEquals(source.Rows, source.Section.Rows)), "恢复默认替换了稳定集合");
            // 退出与提示动作在列表末尾，滚到底才看得到它们的实际换行与裁切；清空搜索后的
            // 新行表要等一拍布局，否则 ScrollableHeight 还是上一段短结果的高度。
            await LayoutAsync(page);
            await Task.Delay(200);
            scroll.UpdateLayout();
            scroll.ChangeView(null, scroll.ScrollableHeight, null, true);
            await Task.Delay(250);
            await SaveShortcutScreenAsync($"settings-shortcut-search-restored-{width}-screen.png");
            File.WriteAllText(Path.Combine(_options.Paths.LogDirectory, $"settings-shortcut-search-{width}-evidence.txt"),
                $"逻辑：可见分类／交集／焦点／动作计数／名称／当前键／改绑／解绑／空态／退出与提示键自定义／提示键重叠／能力隐藏恢复／分类保留／全部恢复／清空均通过。\n"
                + $"半角与全角加号均命中 {withPlus.Length}/{originalRows.Count} 项，含小键盘加号。弹幕开关关闭、再开启后保留筛选分区与自定义按键。\n"
                + "快进从录制完成事件接收端提交 Ctrl+F24，经按钮解绑再全部恢复。旧箭头、新组合键、两个从属参数及两种播放器的映射表均已核对，未启动播放。\n"
                + $"实屏空结果文字：显示 {shownEmptyPixels} 亮像素，隐藏 {hiddenEmptyPixels} 亮像素。\n");
            Require(shownEmptyPixels > 20, "空结果文字没有实际画到屏幕，不能把旧卡片截图当成快捷键页；控件逻辑已全部检查，视觉闸门仍未通过");
            Require(hiddenEmptyPixels == 0, "屏幕检查无法识别故意隐藏的空结果文字");

            int EmptyPixels()
            {
                var bounds = emptyText.TransformToVisual(windowRoot).TransformBounds(new Windows.Foundation.Rect(0, 0, emptyText.ActualWidth, emptyText.ActualHeight));
                var scale = content.XamlRoot.RasterizationScale;
                return CompositionPlaybackProbe.BrightPixels(handle, new Windows.Foundation.Rect(bounds.X * scale, bounds.Y * scale,
                    bounds.Width * scale, bounds.Height * scale));
            }
            async Task SettleShortcutPictureAsync()
            {
                content.UpdateLayout();
                await WaitForSettingsSettledAsync(page);
                var rendered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var frames = 0;
                void OnRendering(object? sender, object args)
                {
                    if (++frames >= 2) rendered.TrySetResult();
                }
                Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += OnRendering;
                try { await rendered.Task.WaitAsync(TimeSpan.FromSeconds(2)); }
                finally { Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= OnRendering; }
            }
            async Task SaveShortcutScreenAsync(string name)
            {
                // 先完成当前树的合成渲染，再采实屏；倒过来会拍到上一轮树的缓存帧。
                // 渲染图与实屏分开保存，实际文字显示／隐藏仍由屏幕像素闸门核对。
                await SaveReturnFrameAsync(page, name.Replace("-screen.png", "-render.png", StringComparison.Ordinal));
                await SettleShortcutPictureAsync();
                settingsWindow.Activate();
                Native.ShowWindow(handle, Native.SwShow);
                Native.SetForegroundWindow(handle);
                // 激活后再次提升本轮自己的窗口：系统可能让刚激活的非置顶主窗挡住新建的紧凑窗口。
                if (!Momoka.Shell.Interop.Native.SetWindowPos(handle, Momoka.Shell.Interop.Native.HwndTopMost,
                    0, 0, 0, 0, Momoka.Shell.Interop.Native.SwpNoMove | Momoka.Shell.Interop.Native.SwpNoSize | Momoka.Shell.Interop.Native.SwpNoActivate))
                    throw new System.ComponentModel.Win32Exception();
                await Task.Delay(80);
                // 设置窗确实在四周绘制窗口色。与 SettingsSearch 同样核对框架窗口、岛尺寸、实屏中央内容和遮挡。
                Require(Native.GetWindowThreadProcessId(handle, out var capturePid) != 0 && capturePid == Environment.ProcessId
                    && Native.IsWindowVisible(handle) && ReferenceEquals(settingsWindow.Content, windowRoot), "快捷键截图窗口已改变");
                Require(Native.GetClientRect(handle, out var client), "快捷键截图无法读取客户区");
                var captureScale = windowRoot.XamlRoot.RasterizationScale;
                var islandWidth = (int)Math.Round(windowRoot.ActualWidth * captureScale);
                var islandHeight = (int)Math.Round(windowRoot.ActualHeight * captureScale);
                Require(SettingsWindowIslandMatches(client.Width, client.Height, islandWidth, islandHeight),
                    $"快捷键窗口岛尺寸偏差过大：客户区={client.Width}x{client.Height}，岛={islandWidth}x{islandHeight}");
                var origin = new Momoka.Shell.Interop.NativePoint();
                Require(Native.ClientToScreen(handle, ref origin), "快捷键截图无法定位客户区");
                var readings = new List<string>();
                foreach (var (x, y) in new[] { (0.05, 0.2), (0.95, 0.2), (0.05, 0.8), (0.95, 0.8) })
                {
                    var at = new Momoka.Shell.Interop.NativePoint { X = origin.X + (int)(client.Width * x), Y = origin.Y + (int)(client.Height * y) };
                    var actual = Momoka.Shell.Interop.Native.GetAncestor(Momoka.Shell.Interop.Native.WindowFromPoint(at), Momoka.Shell.Interop.Native.GaRoot);
                    Momoka.Shell.Interop.Native.GetWindowThreadProcessId(actual, out var owner);
                    var classBuffer = new char[256];
                    var classLength = Momoka.Shell.Interop.Native.GetClassName(actual, classBuffer, classBuffer.Length);
                    readings.Add($"{at.X},{at.Y}=0x{actual:X} pid={owner} class={new string(classBuffer, 0, Math.Max(0, classLength))}");
                }
                File.WriteAllText(Path.Combine(_options.Paths.LogDirectory, name.Replace(".png", "-window.txt", StringComparison.Ordinal)),
                    $"HWND=0x{handle:X}; client={client.Width}x{client.Height}; root={content.ActualWidth}x{content.ActualHeight}; page={page.ActualWidth}x{page.ActualHeight}; island={islandWidth}x{islandHeight}; " + string.Join("; ", readings));
                await CompositionPlaybackProbe.SaveSettingsScreenAsync(handle, windowRoot, Path.Combine(_options.Paths.LogDirectory, name),
                    allowOwnedPopups: name == $"search-pair-{width}-settings-typed-screen.png" && globalSearch.IsSuggestionListOpen);
            }
            IEnumerable<SettingShortcutRow> Shown() => AllRows().OfType<SettingShortcutRow>();
            List<SettingRow> AllRows() => shortcutCards.SelectMany(section => section.Rows).ToList();
            async Task QueryAsync(string text)
            {
                // Activation or a template refresh can replace the AutoSuggestBox editor between screenshots.
                var input = Descendants(search).OfType<TextBox>().Single();
                input.Text = text;
                await UntilAsync(() => search.Text == text && page.ViewModel.ShortcutSearchQuery == text);
                await LayoutSettingsAsync(page);
            }
        }
        finally
        {
            page.Release();
            // 保留框架 Window 以免最后一扇窗关闭退出应用，但不保留旧 XamlRoot 的弹层/焦点。
            if (content.XamlRoot is { } root)
                foreach (var popup in Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(root)) popup.IsOpen = false;
            presenter.IsAlwaysOnTop = wasTopMost;
            settingsWindow.AppWindow.Hide();
            settingsWindow.Content = null;
        }
    }

    // 在真实独立设置窗中核对两条搜索栏。直接走编辑器、原生清除和键盘焦点，不改快捷键。
    // 只有悬停比较使用模板状态。此分区不申请系统鼠标，实屏文件名显式标记 template。
    private async Task CheckSettingsSearchPairAsync(SettingsPage page, Grid windowRoot, int width, Func<string, Task> capture)
    {
        var left = Get<AutoSuggestBox>(page, "SettingsSearchBox");
        var right = Get<AutoSuggestBox>(page, "ShortcutSearchBox");
        var submit = Get<Button>(page, "SettingsSearchButton");
        var filters = Get<ItemsControl>(page, "ShortcutFilters");
        var issues = new List<string>();
        var log = Path.Combine(_options.Paths.LogDirectory, $"search-pair-{width}.txt");
        var restore = ThemeHost.Capture();
        // CreateCaptionedWindow 只提供不透明的初始底。正式设置窗另有重绘订阅，探针须与 SettingsSearch 一样同步自己的画布。
        var canvas = windowRoot.Background as SolidColorBrush ?? throw new InvalidOperationException("设置探针缺少窗口画布");
        var originalColor = canvas.Color;
        void ApplyTheme(UiSettings settings)
        {
            ThemeHost.Apply(settings);
            canvas.Color = ThemeHost.ToColor(ThemeHost.Current.Colors.Window);
        }
        var contrast = new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;
        var scale = new Windows.UI.ViewManagement.UISettings().TextScaleFactor;
        File.WriteAllText(log, $"dpi={page.XamlRoot.RasterizationScale * 96:0.##} textScale={scale} highContrast={contrast}\n");
        static TextBox Editor(AutoSuggestBox box) => Descendants(box).OfType<TextBox>().Single();
        static Border Frame(AutoSuggestBox box) => Descendants(Editor(box)).OfType<Border>().Single(b => b.Name == "BorderElement");
        static string Color(Brush? brush) => brush is SolidColorBrush solid ? solid.Color.ToString() : brush?.GetType().Name ?? "none";
        static bool Same(double a, double b) => Math.Abs(a - b) < 1;
        static bool Focused(TextBox box) => ReferenceEquals(FocusManager.GetFocusedElement(box.XamlRoot), box);
        void Check(bool ok, string reason)
        {
            if (ok) return;
            issues.Add(reason);
            File.AppendAllText(log, "FAIL " + reason + "\n");
        }
        var leftEvents = 0;
        var rightEvents = 0;
        Microsoft.UI.Xaml.Input.PointerEventHandler leftPointer = (_, _) => leftEvents++;
        Microsoft.UI.Xaml.Input.PointerEventHandler rightPointer = (_, _) => rightEvents++;
        static void Observe(AutoSuggestBox box, Microsoft.UI.Xaml.Input.PointerEventHandler handler, bool enabled)
        {
            foreach (var routed in new[] { UIElement.PointerEnteredEvent, UIElement.PointerMovedEvent, UIElement.PointerExitedEvent })
            {
                if (enabled) box.AddHandler(routed, handler, true);
                else box.RemoveHandler(routed, handler);
            }
        }
        static string InputState(TextBox control) => Descendants(control).OfType<FrameworkElement>()
            .SelectMany(VisualStateManager.GetVisualStateGroups)
            .FirstOrDefault(group => group.Name == "CommonStates" && group.States.Any(item => item.Name == "Focused"))
            ?.CurrentState?.Name ?? "missing";
        void Trace(string state, AutoSuggestBox box)
        {
            var input = Editor(box);
            var frame = Frame(box);
            static string States(Control control) => VisualTreeHelper.GetChildrenCount(control) > 0
                && VisualTreeHelper.GetChild(control, 0) is FrameworkElement root
                ? string.Join(",", VisualStateManager.GetVisualStateGroups(root).Select(group => $"{group.Name}={group.CurrentState?.Name}"))
                : "missing";
            File.AppendAllText(log, $"surface {state} {box.Name} outer={Color(box.Background)}/{Color(box.BorderBrush)} "
                + $"editor={Color(input.Background)}/{Color(input.BorderBrush)} frame={Color(frame.Background)}/{Color(frame.BorderBrush)} "
                + $"focus={input.FocusState} common={InputState(input)} outerStates=[{States(box)}] editorStates=[{States(input)}] "
                + $"pointerEvents={leftEvents}/{rightEvents}\n");
        }
        void Measure(string state, AutoSuggestBox box, FontIcon icon)
        {
            var frame = Frame(box);
            var input = Editor(box);
            Trace(state, box);
            var glyph = Bounds(icon, box);
            var x = glyph.X + glyph.Width / 2;
            var y = glyph.Y + glyph.Height / 2;
            File.AppendAllText(log, $"{state} {box.Name} outer={Bounds(box, page)} frame={Bounds(frame, box)} "
                + $"fill={Color(frame.Background)} stroke={Color(frame.BorderBrush)} thickness={frame.BorderThickness} "
                + $"padding={input.Padding} align={box.VerticalContentAlignment} radius={frame.CornerRadius} glyphCenter={x:0.##},{y:0.##} font={input.FontSize} "
                + $"focus={input.FocusState} length={input.Text.Length} suggestions={box.IsSuggestionListOpen}\n");
            Check(box.MinHeight == 36 && box.MinWidth == 0 && box.ActualHeight >= 35.5 && frame.ActualHeight > 0
                && box.VerticalContentAlignment == VerticalAlignment.Center && input.Padding == new Thickness(32, 0, 8, 0)
                && frame.CornerRadius == new CornerRadius(10),
                state + box.Name + " 没有采用快捷键搜索的尺寸、居中、文字留白和圆角");
            Check(icon.Glyph == "\uE721" && PanelVisible(icon) && Same(x, 16) && Same(y, box.ActualHeight / 2),
                state + box.Name + " 放大镜没有对齐左侧 32 DIP 图标槽");
        }
        async Task RestAsync()
        {
            var selected = Descendants(filters).OfType<RadioButton>().Single(chip => chip.IsChecked == true);
            Require(selected.Focus(FocusState.Keyboard), "不能将焦点从搜索框交还快捷键分区");
            await LayoutAsync(page);
            Require(!Focused(Editor(left)) && !Focused(Editor(right)), "退焦时搜索框仍持有焦点");
        }
        async Task CompareAsync(string state, bool hover)
        {
            // 主题切换或退焦的早期画刷可能仍属上一状态。留早期读数，待同一轮渲染和实屏取样后重取最终模板。
            Trace("before-" + state, left);
            Trace("before-" + state, right);
            await capture($"search-pair-{width}-{state}-screen.png");
            var editLeft = Editor(left);
            var editRight = Editor(right);
            var expected = hover ? "PointerOver" : "Normal";
            Check(!Focused(editLeft) && !Focused(editRight) && InputState(editLeft) == expected && InputState(editRight) == expected,
                state + " 实屏取样后两个编辑器没有保持目标模板状态");
            var iconLeft = Descendants(submit).OfType<FontIcon>().Single(icon => icon.Glyph == "\uE721");
            var iconRight = ((Grid)VisualTreeHelper.GetParent(right)).Children.OfType<FontIcon>().Single();
            var a = Frame(left);
            var b = Frame(right);
            File.AppendAllText(log, $"{state} canvas={canvas.Color} expected={ThemeHost.ToColor(ThemeHost.Current.Colors.Window)}\n");
            Require(windowRoot.Background is SolidColorBrush backing && backing.Color == ThemeHost.ToColor(ThemeHost.Current.Colors.Window),
                state + " 探针窗口底色未随主题同步");
            Measure(state, left, iconLeft);
            Measure(state, right, iconRight);
            Check(submit.IsEnabled && submit.IsHitTestVisible && !submit.IsTabStop && !iconRight.IsHitTestVisible
                && AutomationProperties.GetAccessibilityView(iconRight) == AccessibilityView.Raw
                && Same(iconLeft.FontSize, iconRight.FontSize) && Color(iconLeft.Foreground) == Color(iconRight.Foreground),
                state + " 两个图标样式或命中职责改变");
            Check(Same(left.ActualHeight, right.ActualHeight) && Same(a.ActualHeight, b.ActualHeight)
                && Same(editLeft.FontSize, editRight.FontSize) && editLeft.FontFamily.Source == editRight.FontFamily.Source
                && a.BorderThickness == b.BorderThickness && Color(a.Background) == Color(b.Background)
                && Color(a.BorderBrush) == Color(b.BorderBrush), state + " 搜索框高度、字体、底色或描边分叉");
            if (!contrast)
            {
                var fill = ThemeHost.ColorOf("Dark", hover ? "EgControlFillSecondaryBrush" : "EgControlFillBrush");
                var line = ThemeHost.ColorOf("Dark", hover ? "EgControlStrokeSecondaryBrush" : "EgControlStrokeBrush");
                Check(b.Background is SolidColorBrush bg && bg.Color == fill && b.BorderBrush is SolidColorBrush edge
                    && edge.Color == line, state + " 快捷键框偏离原控件面和描边");
            }
        }
        async Task EditAsync(AutoSuggestBox box, string name, string text)
        {
            var input = Editor(box);
            Require(input.Focus(FocusState.Keyboard), name + " 编辑器不能键盘聚焦");
            await LayoutAsync(page);
            Require(Focused(input), name + " 编辑器焦点被截走");
            Trace("before-" + name + "-focus", box);
            await capture($"search-pair-{width}-{name}-focus-screen.png");
            input = Editor(box);
            var frame = Frame(box);
            Trace(name + "-focus", box);
            Require(Focused(input) && InputState(input) == "Focused", name + " 实屏取样后编辑器未保留键盘焦点");
            if (!contrast)
                Check(frame.Background is SolidColorBrush fill && fill.Color == ThemeHost.ToColor(ThemeHost.Current.Colors.Window)
                    && frame.BorderBrush is SolidColorBrush edge && edge.Color == ThemeHost.ToColor(ThemeHost.Current.Colors.BorderStrong)
                    && frame.BorderThickness == new Thickness(1), name + " 聚焦没有使用四边 1 DIP 中性描边");
            input.Text = text;
            await UntilAsync(() => box.Text == text && (ReferenceEquals(box, left)
                ? page.ViewModel.SettingsSearchQuery == text && page.ViewModel.SettingsSearchResults.Any(result => result.Label == text)
                : page.ViewModel.ShortcutSearchQuery == text && page.ViewModel.Sections.Where(group => group.Category == "快捷键")
                    .SelectMany(group => group.Rows).OfType<SettingShortcutRow>().Any(row => row.Id == "toggle-pause")));
            await LayoutAsync(page);
            Require(Focused(input) && page.SelectedCategory == "快捷键" && (ReferenceEquals(box, left)
                ? right.Text.Length == 0 : left.Text.Length == 0 && !right.IsSuggestionListOpen), name + " 输入影响了另一搜索栏或分类");
            var clear = Descendants(input).OfType<Button>().Single(b => b.Name == "DeleteButton");
            var bounds = Bounds(clear, input);
            Require(PanelVisible(clear) && clear.IsEnabled && bounds.Width > 0 && bounds.Left >= 32
                && bounds.Right <= input.ActualWidth + 1, name + " 原生清除按钮被裁切或挡住放大镜");
            File.AppendAllText(log, $"{name} typed={text} matches={page.ViewModel.SettingsSearchResults.Count} "
                + $"suggestions={box.IsSuggestionListOpen} clear={bounds} focus={input.FocusState}\n");
            if (ReferenceEquals(box, left))
            {
                Require(box.ItemsSource is IEnumerable<SettingsSearchResult> results && results.First().Label == text,
                    "设置搜索未把匹配分类排在建议首位");
                // 程序化填词在不同 WinUI 版本不会总是拉起建议。分别记录自然开闭和显式查看结果，核实实际弹层中的文字。
                if (!box.IsSuggestionListOpen) box.IsSuggestionListOpen = true;
                await UntilAsync(() => box.IsSuggestionListOpen && VisualTreeHelper.GetOpenPopupsForXamlRoot(page.XamlRoot)
                    .Any(popup => popup.Child is { } root && Descendants(root).OfType<TextBlock>()
                        .Any(label => label.Text == text && PanelVisible(label))));
            }
            await capture($"search-pair-{width}-{name}-typed-screen.png");
            ((IInvokeProvider)new ButtonAutomationPeer(clear).GetPattern(PatternInterface.Invoke)).Invoke();
            await UntilAsync(() => box.Text.Length == 0 && !box.IsSuggestionListOpen
                && page.ViewModel.SettingsSearchResults.Count == 0 && page.ViewModel.ShortcutSearchQuery.Length == 0);
            await LayoutAsync(page);
            Require(Focused(Editor(box)) && !PanelVisible(clear), name + " 清空后没有保留编辑焦点或清除键未收起");
            await capture($"search-pair-{width}-{name}-cleared-screen.png");
        }
        try
        {
            Observe(left, leftPointer, true);
            Observe(right, rightPointer, true);
            foreach (var mode in new[] { Momoka.Theming.UiThemes.ModeDark, Momoka.Theming.UiThemes.ModeLight })
            {
                ApplyTheme(new UiSettings { AppearanceMode = mode, TransparencyEffects = ThemeHost.TransparencyEnabled });
                await RestAsync();
                var tone = ThemeHost.Current.IsDark ? "dark" : "light";
                Require(ThemeHost.Current.IsDark == (mode == Momoka.Theming.UiThemes.ModeDark), "搜索框主题没有切换");
                await CompareAsync(tone + "-rest", false);
                try
                {
                    foreach (var box in new[] { left, right })
                    {
                        var field = ReferenceEquals(box, left) ? "settings" : "shortcuts";
                        // 单边模板实验同时指定两框起点，保留此前状态和局部指针事件计数。采样期间不再改写任一状态。
                        var peer = ReferenceEquals(box, left) ? right : left;
                        var state = tone + "-" + field + "-hover-template";
                        Trace("entry-" + state, box);
                        Trace("entry-" + state, peer);
                        Require(VisualStateManager.GoToState(Editor(peer), "Normal", false), "对侧搜索框无法回到静止状态");
                        Require(VisualStateManager.GoToState(Editor(box), "PointerOver", false), "搜索框缺少悬停状态");
                        await LayoutAsync(page);
                        Trace("before-" + state, box);
                        Trace("before-" + state, peer);
                        await capture($"search-pair-{width}-{state}-screen.png");
                        Trace(state, box);
                        Trace(state, peer);
                        Check(InputState(Editor(box)) == "PointerOver" && InputState(Editor(peer)) == "Normal",
                            tone + field + " 单框悬停没有与另一个框的静止状态隔离");
                        if (!contrast)
                            Check(Frame(box).Background is SolidColorBrush bg && bg.Color == ThemeHost.ColorOf("Dark", "EgControlFillSecondaryBrush")
                                && Frame(box).BorderBrush is SolidColorBrush edge && edge.Color == ThemeHost.ColorOf("Dark", "EgControlStrokeSecondaryBrush"),
                                tone + field + " 单框悬停没有使用快捷键框次级填充、描边");
                        Require(VisualStateManager.GoToState(Editor(box), "Normal", false), "搜索框悬停不能恢复");
                    }
                    foreach (var box in new[] { left, right })
                        Require(VisualStateManager.GoToState(Editor(box), "PointerOver", false), "搜索框缺少并排悬停状态");
                    await LayoutAsync(page);
                    await CompareAsync(tone + "-hover-template", true);
                }
                finally
                {
                    foreach (var box in new[] { left, right }) VisualStateManager.GoToState(Editor(box), "Normal", false);
                }
                if (mode == Momoka.Theming.UiThemes.ModeDark)
                {
                    await EditAsync(left, "settings", "播放行为");
                    await EditAsync(right, "shortcuts", "Ctrl+F9");
                    await RestAsync();
                    await CompareAsync(tone + "-blur", false);
                }
            }
            var beforeSize = Editor(left).FontSize;
            ApplyTheme(new UiSettings
            {
                AppearanceMode = Momoka.Theming.UiThemes.ModeLight,
                Appearance = new UiAppearance { Shared = new UiAppearanceProfile { FontSize = UiAppearanceProfile.MaximumSize } },
                TransparencyEffects = ThemeHost.TransparencyEnabled
            });
            await RestAsync();
            await CompareAsync("light-large", false);
            File.AppendAllText(log, $"appFontSize={ThemeHost.CurrentProfile.FontSize} before={beforeSize} after={Editor(left).FontSize}\n");
            Require(ThemeHost.CurrentProfile.FontSize == UiAppearanceProfile.MaximumSize, "没有实际切换到大字号档");
        }
        finally
        {
            Observe(left, leftPointer, false);
            Observe(right, rightPointer, false);
            restore();
            canvas.Color = originalColor;
        }
        await LayoutAsync(page);
        Require(issues.Count == 0, string.Join("，", issues));
    }

    private async Task ResizeSettingsProbeWindowAsync(Window window, int width, int height)
    {
        var handle = Microsoft.UI.Win32Interop.GetWindowFromWindowId(window.AppWindow.Id);
        window.AppWindow.ResizeClient(new Windows.Graphics.SizeInt32(width, height));
        await WaitForDiagnosticsFrameAsync();
        Require(Native.GetClientRect(handle, out var client), "无法读取设置窗口客户区");
        File.AppendAllText(Path.Combine(_options.Paths.LogDirectory, "settings-window-resize.txt"),
            $"ResizeClient目标={width}x{height}；实际={client.Width}x{client.Height}；外框={window.AppWindow.Size}\n");
        if (client.Width != width || client.Height != height)
        {
            var outer = window.AppWindow.Size;
            window.AppWindow.Resize(new Windows.Graphics.SizeInt32(
                outer.Width + width - client.Width, outer.Height + height - client.Height));
        }
        await UntilAsync(() => Native.GetClientRect(handle, out var actual)
            && Math.Abs(actual.Width - width) < 2 && Math.Abs(actual.Height - height) < 2);
    }

    private static ShortcutProbeHandle AttachControlHandle(Fixture fixture, PlaybackService playback)
    {
        var handle = new ShortcutProbeHandle();
        // 模拟完整在播身份，让 SetProperty 的生命周期守卫也参与测试；构造不会启动后端或上报。
        var request = new PlaybackRequest { MediaUrl = new Uri("file:///C:/offline/not-played.mp4"), Title = "离线播放控件夹具" };
        var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var tracksType = typeof(PlaybackService).Assembly.GetType("Momoka.Playback.PlaybackTrackState")!;
        var tracks = Activator.CreateInstance(tracksType, flags, null, [new Momoka.Emby.MediaSource(), request], null)!;
        var attemptType = typeof(PlaybackService).GetNestedType("PlayingAttempt", System.Reflection.BindingFlags.NonPublic)!;
        var attempt = Activator.CreateInstance(attemptType, flags, null, [handle, request, playback.Generation, tracks, fixture.Session.Capture()], null)!;
        Field(playback, "_current", handle);
        Field(playback, "_active", attempt);
        return handle;
    }

    private async Task PlayerAdditionalShortcutsAsync()
    {
        using var fixture = await CreateFixture().SelectDefaultAsync();
        fixture.Settings.Mpv.Pipeline = VideoPipelineKind.Integrated;
        fixture.Settings.Mpv.Backend = MpvBackendKind.BuiltInLibMpv;
        fixture.Settings.Danmaku.Enabled = true;
        fixture.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
        var paths = new AppPaths(Path.Combine(_options.Paths.Root, "player-shortcuts"));
        paths.EnsureCreated();
        using var client = new DandanPlayClient(fixture.Settings, Path.Combine(paths.Root, "cache"), new RejectNetwork());
        var shaders = new ShaderGroupResolver(fixture.Settings.Shaders);
        var playback = new PlaybackService(fixture.Session, fixture.Settings, () => throw new InvalidOperationException("快捷键探针禁止创建真实后端"),
            new PlaybackPlanner(fixture.Settings, shaders, paths.ShaderCacheDirectory, paths.ScreenshotDirectory), allowPlayback: false);
        var vm = new PlayerViewModel(playback, fixture.SettingsService, fixture.Session, fixture.Images, shaders, fixture.Dispatcher, client);
        var handle = AttachControlHandle(fixture, playback);
        var page = new PlayerPage();
        page.Attach(vm, new ShellPage(), _window!);
        _root.Children.Add(page);
        var video = new MpvTrack(1, "video", null, "离线视频", true, true) { Codec = "h264", FfmpegIndex = 0 };
        var audio = new MpvTrack(2, "audio", "jpn", "离线音轨", true, true) { Codec = "aac", FfmpegIndex = 1 };
        var ass = new MpvTrack(3, "sub", "chi", "ASS 测试字幕", false, true) { Codec = "ass", MainSelection = 0, FfmpegIndex = 2 };
        var pgs = new MpvTrack(4, "sub", "chi", "PGS 测试字幕", false, true) { Codec = "hdmv_pgs_subtitle", Image = true, MainSelection = 0, FfmpegIndex = 3 };
        var second = new MpvTrack(5, "sub", "eng", "次字幕测试", false, true) { Codec = "subrip", MainSelection = 1, FfmpegIndex = 4 };
        var originalGeneration = Get<int>(vm, "_generation");
        try
        {
            SetTracks([video, audio, ass, pgs with { Selected = false }, second]);
            foreach (var property in PlayerMenuCatalog.Commands.SelectMany(node => node.RequireProperties)
                .Concat(PlayerMenuCatalog.CheckProperties).Distinct(StringComparer.Ordinal)) handle.Text[property] = "0";
            handle.Text["gpu-api"] = "d3d11";
            handle.Text["current-gpu-context"] = "d3d11";
            handle.Text["video-params/gamma"] = "pq";
            handle.Text["audio-device-list"] = "[{\"name\":\"auto\",\"description\":\"默认设备\"},{\"name\":\"wasapi/offline\",\"description\":\"离线耳机\"}]";
            handle.Text["audio-device"] = "auto";
            vm.BuildCurrentMenu(handle.Text);
            var mapping = page.ProbeShortcuts();
            Require(mapping.Ok, mapping.Detail);
            CheckPlaybackShortcutHints(page, fixture.Settings);
            var quiet = page.ProbeQuietKeys();
            Require(quiet.Ok, quiet.Detail);
            Require(vm.RunAdditionalShortcut("seek-forward-fine"), "精细跳转没有处理器");
            await Get<Task>(vm, "_pictureCommandTask");
            Require(handle.Commands.Contains("seek|1|relative+exact"), "精细跳转没有发送实际命令");
            Require(vm.RunAdditionalShortcut("video-pan-reset"), "画面归零没有处理器");
            await Get<Task>(vm, "_pictureCommandTask");
            Require(handle.Commands.Contains("set|video-pan-x|0") && handle.Commands.Contains("set|video-pan-y|0"), "画面归零没有发送两轴命令");

            SetTracks([video, audio, ass with { Selected = false }, pgs, second]);
            vm.BuildCurrentMenu(handle.Text);
            // 字幕 → 兼容性那组快捷键（2026-11-02）：位图字幕的两条走内核的 stretch-image-subs-to-screen / sub-gray，
            // 重载是纯命令；这里对假后端核对实际发出的命令，不加载字幕也不播放。
            Require(vm.RunAdditionalShortcut("subtitle-pgs-margins"), "PGS 黑边没有处理器");
            await Get<Task>(vm, "_pictureCommandTask");
            Require(handle.Commands.Contains("cycle|stretch-image-subs-to-screen"), "PGS 黑边没有发送实际命令");
            Require(vm.RunAdditionalShortcut("subtitle-pgs-gray"), "PGS 灰度没有处理器");
            await Get<Task>(vm, "_pictureCommandTask");
            Require(handle.Commands.Contains("cycle|sub-gray"), "PGS 灰度没有发送实际命令");
            SetTracks([video, audio, ass, pgs with { Selected = false }, second]);
            vm.BuildCurrentMenu(handle.Text);
            Require(vm.RunAdditionalShortcut("subtitle-render-style"), "渲染样式没有处理器");
            await Get<Task>(vm, "_pictureCommandTask");
            Require(handle.Commands.Contains("cycle|sub-ass-override"), "渲染样式没有发送实际命令");
            Require(vm.RunAdditionalShortcut("subtitle-reload"), "重载字幕没有处理器");
            await Get<Task>(vm, "_pictureCommandTask");
            Require(handle.Commands.Contains("sub-reload"), "重载字幕没有发送实际命令");
            Require(vm.RunAdditionalShortcut("speed-double") && vm.SpeedValue == 2, "倍速快捷键没有同步 UI 状态");
            vm.SetDelay(subtitle: true, 1.2);
            Require(vm.RunAdditionalShortcut("subtitle-delay-reset") && vm.SubtitleDelay == 0 && handle.Numbers["sub-delay"] == 0, "字幕归零未同步状态和命令");
            Require(vm.RunAdditionalShortcut("audio-delay-reset"), "音频归零没有处理器");
            await UntilAsync(() => handle.Commands.Contains("set|audio-delay|0"));

            // 先走普通播放画面的实键路径，避免右键多级菜单收起时异步恢复焦点。
            await CheckSelectionMenuShortcutsAsync();
            SetTracks([video, audio, ass, pgs with { Selected = false }, second]);
            // 展开菜单取证需要临时置顶，不能影响随后复用主窗口的播放用例。
            var wasTopMost = _window!.TopMost;
            try { await CheckDynamicMenusAsync(); }
            finally { _window.TopMost = wasTopMost; }
            Require(_window.TopMost == wasTopMost, "快捷键菜单取证后没有恢复原窗口置顶状态");
            await CheckNativeSeekInputAsync();
            await CheckNativeShortcutQueueAsync();

            // 拒绝第一轴后继续复位第二轴，最后不能显示成功通知。
            handle.Accept = arguments => !(arguments.Count > 1 && arguments[1] == "video-pan-x");
            handle.Commands.Clear();
            vm.RunAdditionalShortcut("video-pan-reset");
            await Get<Task>(vm, "_pictureCommandTask");
            Require(handle.Commands.Contains("set|video-pan-y|0") && handle.Commands.Last().Contains("没全部成功", StringComparison.Ordinal), "部分失败被误报为成功");
            handle.Accept = _ => true;

            var pending = Pending<bool>();
            handle.Pending = pending;
            handle.Commands.Clear();
            vm.RunAdditionalShortcut("video-zoom-in");
            vm.RunAdditionalShortcut("clear-ab-loop");
            Field(vm, "_generation", 99);
            pending.SetResult(true);
            await Get<Task>(vm, "_pictureCommandTask");
            Require(!handle.Commands.Any(command => command.Contains("ab-loop", StringComparison.Ordinal)), "队列中的旧快捷键影响了下一场播放");
            Field(playback, "_current", null);
            Require(!vm.RunAdditionalShortcut("toggle-loop"), "没有控制通道仍宣称执行成功");
        }
        finally
        {
            var menu = Get<MenuFlyout>(page, "PictureMenu");
            menu.Hide();
            _root.Children.Remove(page);
            page.Detach();
            page.Shutdown();
            Field(playback, "_current", null);
            Field(playback, "_active", null);
            await vm.ShutdownAsync();
        }

        void SetTracks(IReadOnlyList<MpvTrack> value)
        {
            Field(vm, "<Tracks>k__BackingField", value);
            handle.Tracks = value;
        }

        async Task CheckSelectionMenuShortcutsAsync()
        {
            var subtitleMenu = Get<MenuFlyout>(page, "SubtitleMenu");
            var episodeMenu = Get<MenuFlyout>(page, "EpisodeMenu");
            var bindings = fixture.Settings.Shortcuts.Bindings;
            var originalBindings = new Dictionary<string, string>(bindings, StringComparer.Ordinal);
            var originalEpisodes = vm.Episodes;
            var originalEpisodeControls = vm.EpisodeControlsVisible;
            var originalTopmost = _window!.TopMost;
            var originalPicture = handle.PictureInHostWindow;
            var evidence = new List<string>();
            // IsOpen 可早于 Closed 变为 false，等播放器重新接收按键后再开始下一步。
            var acceptsKeys = typeof(PlayerPage).GetProperty("CanHandlePlaybackShortcuts",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            bool PlayerAcceptsKeys() => acceptsKeys.GetValue(page) is true;
            var received = new List<string>();
            Microsoft.UI.Xaml.Input.KeyEventHandler observer = ObserveKey;
            void ObserveKey(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs args)
            {
                if (args.Key is Windows.System.VirtualKey.J or Windows.System.VirtualKey.P or Windows.System.VirtualKey.F22 or Windows.System.VirtualKey.F23)
                    received.Add($"{args.Key}/ctrl={Native.CtrlHeld}/handled={args.Handled}");
            }

            async Task FocusPlayerAsync()
            {
                // 首次点按聚焦时，岛可能晚一拍才把焦点还给滚动容器。先等这一帧，再聚焦本窗播放页。
                await WaitForDiagnosticsFrameAsync();
                Require(Native.GetForegroundWindow() == _window.Handle && page.Focus(FocusState.Keyboard), "播放画面无法取得前台键盘焦点");
                await LayoutAsync(page);
                if (received.Count == 0 && Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(page.XamlRoot) is ScrollViewer)
                {
                    Require(Native.GetForegroundWindow() == _window.Handle && page.Focus(FocusState.Keyboard), "初次聚焦后播放页失去焦点");
                    await LayoutAsync(page);
                }
                await WaitForSelectionAsync(() => ReferenceEquals(Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(page.XamlRoot), page)
                    && PlayerAcceptsKeys());
            }

            async Task WaitForSelectionAsync(Func<bool> ready,
                [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(ready))] string? expected = null)
            {
                try { await UntilAsync(ready); }
                catch (TimeoutException error)
                {
                    var focus = Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(page.XamlRoot)?.GetType().Name;
                    throw new TimeoutException($"播放菜单未达到 {expected}，焦点={focus}，字幕={subtitleMenu.IsOpen}，选集={episodeMenu.IsOpen}，" +
                        $"可接收按键={PlayerAcceptsKeys()}，前台={Native.GetForegroundWindow() == _window.Handle}，命令数={handle.Commands.Count}，" +
                        $"内嵌={vm.PictureInHostWindow}，按键={string.Join(',', received)}，字幕行数={subtitleMenu.Items.Count}，选集行数={episodeMenu.Items.Count}", error);
                }
            }

            try
            {
                page.Visibility = Visibility.Visible;
                vm.EpisodeControlsVisible = true;
                Field(vm, "<Episodes>k__BackingField", new Momoka.Emby.EmbyItem[]
                {
                    new() { Id = "offline-episode-one", Name = "离线第 1 集", Type = Momoka.Emby.EmbyItemType.Episode, ParentIndexNumber = 1, IndexNumber = 1 },
                    new() { Id = "offline-episode-two", Name = "离线第 2 集", Type = Momoka.Emby.EmbyItemType.Episode, ParentIndexNumber = 1, IndexNumber = 2 }
                });
                await LayoutAtClientSizeAsync(page, 1280, 820);
                Native.ShowWindow(_window.Handle, Native.SwShow);
                _window.TopMost = true;
                await WaitForSelectionAsync(PlayerAcceptsKeys);
                await FocusShortcutWindowAsync();
                page.AddHandler(UIElement.PreviewKeyDownEvent, observer, true);
                await FocusPlayerAsync();
                await PressShortcutAsync(_window.Handle, Windows.System.VirtualKey.Control, Windows.System.VirtualKey.J);
                await WaitForSelectionAsync(() => subtitleMenu.IsOpen);
                Require(subtitleMenu.Items.OfType<RadioMenuFlyoutItem>().Count() == 4, "默认字幕快捷键未打开当前字幕选择器");
                var before = handle.Commands.Count;
                await PressShortcutAsync(_window.Handle, Windows.System.VirtualKey.Control, Windows.System.VirtualKey.P);
                Require(subtitleMenu.IsOpen && !episodeMenu.IsOpen && handle.Commands.Count == before,
                    "字幕选择菜单打开时选集快捷键穿透到播放器");
                // 真实菜单行的 UIA Invoke 沿生产 SelectTrackAsync 写到匿名后端，不创建媒体或访问服务器。
                var chosen = subtitleMenu.Items.OfType<RadioMenuFlyoutItem>().Single(row => Equals(row.Tag, pgs.Id));
                ((IInvokeProvider)new MenuFlyoutItemAutomationPeer(chosen).GetPattern(PatternInterface.Invoke)).Invoke();
                await WaitForSelectionAsync(() => handle.Commands.Skip(before).Contains("set|sid|4"));
                subtitleMenu.Hide();
                await WaitForSelectionAsync(() => !subtitleMenu.IsOpen && PlayerAcceptsKeys());
                evidence.Add("Ctrl+J -> current subtitle picker -> real UIA row -> set sid=4; menu owns playback keys");

                await FocusPlayerAsync();
                await PressShortcutAsync(_window.Handle, Windows.System.VirtualKey.Control, Windows.System.VirtualKey.P);
                await WaitForSelectionAsync(() => episodeMenu.IsOpen);
                Require(episodeMenu.Items.OfType<RadioMenuFlyoutItem>().Select(row => row.Text)
                    .SequenceEqual(vm.Episodes.Select(episode => $"{episode.EpisodeCode}  {episode.Name}")),
                    "默认选集快捷键没有显示当前完整集列表");
                await CompositionPlaybackProbe.SaveScreenAsync(_window,
                    Path.Combine(_options.Paths.LogDirectory, "player-shortcut-episode-picker-screen.png"),
                    validateEdges: false, allowOwnedPopups: true);
                episodeMenu.Hide();
                await WaitForSelectionAsync(() => !episodeMenu.IsOpen && PlayerAcceptsKeys());
                await FocusPlayerAsync();
                CheckKeypadGuide(vm, bindings);
                await CheckShortcutGuideAsync(page);
                await WaitForSelectionAsync(PlayerAcceptsKeys);
                evidence.Add("F1 -> playback shortcut guide -> search and Ctrl+A -> F1 closes");
                evidence.Add("Ctrl+P -> current episode picker; cancel keeps the current playback");
                var textInput = new TextBox { Text = "离线输入", Width = 240, VerticalAlignment = VerticalAlignment.Top };
                _root.Children.Add(textInput);
                try
                {
                    await LayoutAsync(textInput);
                    Require(textInput.Focus(FocusState.Keyboard), "文本输入无法取得焦点");
                    await PressShortcutAsync(_window.Handle, Windows.System.VirtualKey.Control, Windows.System.VirtualKey.J);
                    Require(!subtitleMenu.IsOpen && !episodeMenu.IsOpen && textInput.Text == "离线输入",
                        "文本输入期间播放菜单快捷键抢走焦点");
                    await PressShortcutAsync(_window.Handle, VirtualKey.Control, VirtualKey.A);
                    Require(textInput.SelectedText == textInput.Text && !Get<MenuFlyout>(page, "AudioMenu").IsOpen,
                        "Ctrl+A 没有留给文本框全选");
                }
                finally { _root.Children.Remove(textInput); }

                vm.EpisodeControlsVisible = false;
                await FocusPlayerAsync();
                await PressShortcutAsync(_window.Handle, Windows.System.VirtualKey.Control, Windows.System.VirtualKey.P);
                Require(!episodeMenu.IsOpen, "电影没有选集入口时快捷键仍打开集列表");
                vm.EpisodeControlsVisible = true;
                bindings["open-subtitle-menu"] = "F22";
                bindings["open-episode-menu"] = "F23";
                ShellPrefs.ApplyShortcuts();
                await FocusPlayerAsync();
                await PressShortcutAsync(_window.Handle, Windows.System.VirtualKey.Control, Windows.System.VirtualKey.J);
                Require(!subtitleMenu.IsOpen, "改绑后旧字幕默认键仍然打开选择器");
                await PressShortcutAsync(_window.Handle, Windows.System.VirtualKey.F22);
                await WaitForSelectionAsync(() => subtitleMenu.IsOpen);
                await CompositionPlaybackProbe.SaveScreenAsync(_window,
                    Path.Combine(_options.Paths.LogDirectory, "player-shortcut-subtitle-picker-screen.png"),
                    validateEdges: false, allowOwnedPopups: true);
                subtitleMenu.Hide();
                await WaitForSelectionAsync(() => !subtitleMenu.IsOpen && PlayerAcceptsKeys());
                await FocusPlayerAsync();
                var root = Get<Grid>(page, "Root");
                var originalWidth = root.Width;
                try
                {
                    root.Width = 480;
                    await LayoutAsync(page);
                    Require(Get<Button>(page, "EpisodeButton").Visibility == Visibility.Collapsed, "窄窗选集按钮应已收起");
                    await PressShortcutAsync(_window.Handle, Windows.System.VirtualKey.F23);
                    await WaitForSelectionAsync(() => episodeMenu.IsOpen);
                    Require(episodeMenu.Items.OfType<RadioMenuFlyoutItem>().Count() == 2, "窄窗选集菜单未显示当前剧集");
                }
                finally { root.Width = originalWidth; }
                episodeMenu.Hide();
                await WaitForSelectionAsync(() => !episodeMenu.IsOpen && PlayerAcceptsKeys());
                bindings["open-subtitle-menu"] = "";
                ShellPrefs.ApplyShortcuts();
                await FocusPlayerAsync();
                await PressShortcutAsync(_window.Handle, Windows.System.VirtualKey.F22);
                Require(!subtitleMenu.IsOpen, "字幕快捷键解绑后仍然有效");
                evidence.Add("Rebind F22/F23 -> existing pickers; old default and cleared key inactive; movie episode picker inactive");

                await CheckMorePickersAsync();

                handle.PictureInHostWindow = false;
                vm.EpisodeControlsVisible = true;
                foreach (var (action, binding) in new[]
                {
                    ("open-subtitle-menu", "uosc/subtitles"),
                    ("open-episode-menu", "uosc/momoka-ui-episodes")
                })
                {
                    before = handle.Commands.Count;
                    Call(vm, "OnVideoWindowMessage", new PlaybackUpdate<(string, string)>(playback.Generation,
                        (VideoWindowContract.Shortcut, action)));
                    await WaitForSelectionAsync(() => handle.Commands.Skip(before).Contains("script-binding|" + binding));
                }
                vm.EpisodeControlsVisible = false;
                before = handle.Commands.Count;
                Call(vm, "OnVideoWindowMessage", new PlaybackUpdate<(string, string)>(playback.Generation,
                    (VideoWindowContract.Shortcut, "open-episode-menu")));
                await LayoutAsync(page);
                Require(!handle.Commands.Skip(before).Contains("script-binding|uosc/momoka-ui-episodes"),
                    "独占电影没有选集入口时仍向 uosc 打开集列表");
                const string guidePrefix = "script-message|momoka-shortcut-guide|";
                before = handle.Commands.Count;
                Call(vm, "OnVideoWindowMessage", new PlaybackUpdate<(string, string)>(playback.Generation,
                    (VideoWindowContract.Shortcut, "open-shortcuts")));
                await WaitForSelectionAsync(() => handle.Commands.Skip(before).Any(line => line.StartsWith(guidePrefix, StringComparison.Ordinal)));
                CheckNativeGuideRows(handle.Commands.Skip(before).First(line => line.StartsWith(guidePrefix, StringComparison.Ordinal))[guidePrefix.Length..]);
                evidence.Add("Native F1 -> active keys, unbound subtitle and unavailable episodes filtered");
                evidence.Add("Native host shortcut contract -> existing uosc/subtitles and uosc/momoka-ui-episodes; movie guard preserved");
                File.WriteAllLines(Path.Combine(_options.Paths.LogDirectory, "player-selection-menu-shortcuts-evidence.txt"), evidence);
            }
            finally
            {
                page.RemoveHandler(UIElement.PreviewKeyDownEvent, observer);
                subtitleMenu.Hide();
                episodeMenu.Hide();
                handle.PictureInHostWindow = originalPicture;
                vm.EpisodeControlsVisible = originalEpisodeControls;
                Field(vm, "<Episodes>k__BackingField", originalEpisodes);
                bindings.Clear();
                foreach (var pair in originalBindings) bindings[pair.Key] = pair.Value;
                ShellPrefs.ApplyShortcuts();
                _window.TopMost = originalTopmost;
            }

            async Task CheckMorePickersAsync()
            {
                var scope = fixture.Session.Capture();
                var film = scope.Bind(new Momoka.Emby.EmbyItem
                {
                    Id = "offline-film",
                    Name = "离线电影",
                    Type = Momoka.Emby.EmbyItemType.Movie,
                    MediaSources = [new() { Id = "standard", Name = "标准版" }, new() { Id = "extended", Name = "加长版" }]
                });
                var audioMenu = Get<MenuFlyout>(page, "AudioMenu");
                var chapterMenu = Get<MenuFlyout>(page, "ChapterMenu");
                var versionMenu = Get<MenuFlyout>(page, "VersionMenu");
                var speedMenu = Get<MenuFlyout>(page, "_speedMenu");
                var originalSpeed = vm.SpeedValue;
                var originalStatus = vm.Status;
                var originalTracks = vm.Tracks;
                var queue = Get<SessionPlaybackQueue>(vm, "_sessionQueue");
                var queueRequests = 0;
                Task? managing = null;
                void ShowQueue()
                {
                    queueRequests++;
                    if (vm.PictureInHostWindow) managing = page.ShowQueueManagementAsync(_root.XamlRoot);
                }
                vm.QueueManagementRequested += ShowQueue;
                try
                {
                    Field(vm, "_activeIntent", Get<StartIntent>(vm, "_startIntent").Begin());
                    Field(vm, "_nowPlaying", film);
                    Field(vm, "_playbackScope", scope);
                    queue.Begin();
                    await PressAsync(VirtualKey.Q);
                    await PressAsync(VirtualKey.B);
                    await PressAsync(VirtualKey.C, ctrl: false);
                    Require(queueRequests == 0 && !versionMenu.IsOpen && !chapterMenu.IsOpen,
                        "没有可用版本、章节或待播项时打开了菜单");
                    vm.CurrentItem = film;
                    Call(vm, "ApplyStatus", handle.Status with { Chapters = [new(0, "起点"), new(350, "第二章")] });
                    var dubbed = new MpvTrack(6, "audio", "chi", "中文配音", false, false) { Codec = "ac3", FfmpegIndex = 5 };
                    SetTracks([.. originalTracks, dubbed]);
                    await PressAsync(VirtualKey.A);
                    await WaitForSelectionAsync(() => audioMenu.IsOpen && audioMenu.Items.Count == 2);
                    await CaptureAsync("audio");
                    var track = audioMenu.Items.OfType<RadioMenuFlyoutItem>().Single(row => Equals(row.Tag, dubbed.Id));
                    new MenuFlyoutItemAutomationPeer(track).Invoke();
                    await WaitForSelectionAsync(() => handle.Commands.Contains("set|aid|6"));
                    await CloseAsync(audioMenu);
                    await PressAsync(VirtualKey.C, ctrl: false);
                    await WaitForSelectionAsync(() => chapterMenu.IsOpen && chapterMenu.Items.Count == 2);
                    Require(chapterMenu.Items.OfType<RadioMenuFlyoutItem>().Last().Text.Contains("第二章", StringComparison.Ordinal),
                        "章节选择器未显示当前章名");
                    await CaptureAsync("chapter");
                    await CloseAsync(chapterMenu);
                    await PressAsync(VirtualKey.B);
                    await WaitForSelectionAsync(() => versionMenu.IsOpen && versionMenu.Items.Count == 2);
                    Require(versionMenu.Items.OfType<RadioMenuFlyoutItem>().Select(row => row.Tag).SequenceEqual(vm.Versions),
                        "版本选择器未使用当前媒体源");
                    await CaptureAsync("version");
                    await CloseAsync(versionMenu);
                    await PressAsync(VirtualKey.M);
                    await WaitForSelectionAsync(() => Get<Flyout?>(page, "_danmakuFlyout") is
                    { IsOpen: true, Content: DanmakuPanel { IsLoaded: true } });
                    await CaptureAsync("danmaku");
                    await CloseAsync(Get<Flyout>(page, "_danmakuFlyout"));

                    vm.SetSpeed(1.25, notice: false);
                    await PressAsync(VirtualKey.E);
                    await WaitForSelectionAsync(() => speedMenu.IsOpen && speedMenu.Items.OfType<RadioMenuFlyoutItem>()
                        .Any(row => row.IsChecked && Equals(row.Tag, 1.25)));
                    await CaptureAsync("speed");
                    var faster = speedMenu.Items.OfType<RadioMenuFlyoutItem>().Single(row => Equals(row.Tag, 1.5));
                    Require(faster.Focus(FocusState.Keyboard) && vm.SpeedValue == 1.25, "仅移动焦点就改动了速度");
                    await PressShortcutAsync(_window.Handle, VirtualKey.Enter);
                    await WaitForSelectionAsync(() => vm.SpeedValue == 1.5 && handle.Numbers.GetValueOrDefault("speed") == 1.5);
                    await CloseAsync(speedMenu);

                    Require(vm.Queue(scope.Bind(new Momoka.Emby.EmbyItem { Id = "pending", Name = "下一部", Type = Momoka.Emby.EmbyItemType.Movie }),
                        next: false), "匿名待播项未能入队");
                    await PressAsync(VirtualKey.Q);
                    await WaitForSelectionAsync(() => DialogsFor(_root.XamlRoot).Length == 1);
                    var dialog = DialogsFor(_root.XamlRoot).Single();
                    await WaitForSelectionAsync(() => Descendants(dialog).OfType<ListView>()
                        .Any(list => list.Name == "VideoQueuePendingItems" && list.Items.Count == 1));
                    await CaptureAsync("queue");
                    dialog.Hide();
                    await managing!;
                    Require(queueRequests == 1 && vm.PendingQueue.Count == 1, "关闭待播管理器改变了队列");
                    evidence.Add("Ctrl+A -> aid=6; C / Ctrl+B / Ctrl+M -> current chapters, versions and danmaku; Ctrl+E -> 1.5x; Ctrl+Q -> pending queue preserved");

                    handle.PictureInHostWindow = false;
                    foreach (var (action, binding) in new[]
                    {
                        ("open-audio-menu", "uosc/audio"), ("open-chapter-menu", "uosc/chapters"),
                        ("open-version-menu", "uosc/momoka-ui-versions"), ("open-danmaku-menu", "uosc/momoka-ui-danmaku")
                    })
                    {
                        var start = handle.Commands.Count;
                        NativeMessage(VideoWindowContract.Shortcut, action);
                        await WaitForSelectionAsync(() => handle.Commands.Skip(start).Contains("script-binding|" + binding));
                    }
                    NativeMessage(VideoWindowContract.Shortcut, "open-queue-menu");
                    await WaitForSelectionAsync(() => queueRequests == 2);
                    var staleSpeed = await NativeSpeedRowAsync();
                    var speed = await NativeSpeedRowAsync();
                    NativeMessage(VideoWindowContract.MenuIndex, staleSpeed);
                    await LayoutAsync(page);
                    Require(vm.SpeedValue == 1.5, "独占播放器采用了上一次菜单的选择");
                    NativeMessage(VideoWindowContract.MenuIndex, speed);
                    await WaitForSelectionAsync(() => vm.SpeedValue == 1.75 && handle.Numbers.GetValueOrDefault("speed") == 1.75);
                    vm.SetSpeed(1.5, notice: false);
                    NativeMessage(VideoWindowContract.MenuIndex, speed);
                    await LayoutAsync(page);
                    Require(vm.SpeedValue == 1.5, "独占倍速选择被重复执行");
                    evidence.Add("Native speed response consumed only once");
                    evidence.Add("Native host resolves audio, chapter, version and danmaku bindings; pending queue request; stale speed rejected, fresh speed applied");
                }
                finally
                {
                    handle.PictureInHostWindow = originalPicture;
                    vm.QueueManagementRequested -= ShowQueue;
                    foreach (var dialog in DialogsFor(_root.XamlRoot)) dialog.Hide();
                    foreach (var popup in new[] { audioMenu, chapterMenu, versionMenu, speedMenu }) popup.Hide();
                    Get<Flyout?>(page, "_danmakuFlyout")?.Hide();
                    queue.Clear();
                    Field(vm, "_nowPlaying", null);
                    Field(vm, "_playbackScope", null);
                    vm.CurrentItem = null;
                    Call(vm, "ApplyStatus", originalStatus with { Chapters = [] });
                    vm.SetSpeed(originalSpeed, notice: false);
                    SetTracks(originalTracks);
                }

                async Task PressAsync(VirtualKey key, bool ctrl = true)
                {
                    await FocusPlayerAsync();
                    if (ctrl) await PressShortcutAsync(_window.Handle, VirtualKey.Control, key);
                    else await PressShortcutAsync(_window.Handle, key);
                }

                Task CaptureAsync(string name) => CompositionPlaybackProbe.SaveScreenAsync(_window,
                    Path.Combine(_options.Paths.LogDirectory, $"player-shortcut-{name}-picker-screen.png"),
                    validateEdges: false, allowOwnedPopups: true);

                async Task CloseAsync(FlyoutBase popup)
                {
                    popup.Hide();
                    await WaitForSelectionAsync(() => !popup.IsOpen && PlayerAcceptsKeys());
                }

                void NativeMessage(string key, string value) => Call(vm, "OnVideoWindowMessage",
                    new PlaybackUpdate<(string, string)>(playback.Generation, (key, value)));

                async Task<string> NativeSpeedRowAsync()
                {
                    const string prefix = "script-message|open-menu|";
                    var start = handle.Commands.Count;
                    NativeMessage(VideoWindowContract.Shortcut, "open-speed-menu");
                    await WaitForSelectionAsync(() => handle.Commands.Skip(start).Any(line => line.StartsWith(prefix, StringComparison.Ordinal)));
                    var json = handle.Commands.Skip(start).First(line => line.StartsWith(prefix, StringComparison.Ordinal))[prefix.Length..];
                    using var document = System.Text.Json.JsonDocument.Parse(json);
                    var items = document.RootElement.GetProperty("items").EnumerateArray();
                    var row = items.Single(item => item.GetProperty("title").GetString() == "1.75×");
                    return row.GetProperty("value").GetString()!.Split(' ')[^1];
                }
            }
        }

        async Task CheckNativeSeekInputAsync()
        {
            var previousPictureInHostWindow = handle.PictureInHostWindow;
            var previousSpeed = vm.SpeedValue;
            var previousHardware = handle.Text.GetValueOrDefault("hwdec");
            var previousAccept = handle.Accept;
            try
            {
                handle.PictureInHostWindow = false;
                Require(vm.HeadlessPlayback && playback.IsPlaying, "未进入离线独占播放状态");
                var before = handle.Commands.Count;
                Notify(VideoWindowContract.SeekKeyDown, SeekHold.Forward);
                Notify(VideoWindowContract.SeekKeyUp, SeekHold.Forward);
                Notify(VideoWindowContract.SeekKeyDown, SeekHold.Forward);
                Notify(VideoWindowContract.SeekKeyUp, SeekHold.Forward);
                var seek = $"seek|{fixture.Settings.Playback.SeekForwardSeconds.ToString(CultureInfo.InvariantCulture)}|relative+exact";
                Require(handle.Commands.Skip(before).Count(command => command == seek) == 2,
                    "连续两次独立快进没有分别跳转");
                Require(Get<string?>(vm, "_seekHoldPending") is null, "松开后仍在等待长按");

                vm.SetSpeed(1, notice: false);
                Notify(VideoWindowContract.SeekKeyDown, SeekHold.Forward);
                _ = Call(vm, "BeginSeekHold", SeekHold.Forward);
                Require(vm.SpeedValue == fixture.Settings.Playback.SeekForwardHoldMultiplier, "长按未进入临时倍速");
                Notify(VideoWindowContract.Shortcut, "speed-one-and-half");
                Notify(VideoWindowContract.SeekKeyUp, SeekHold.Forward);
                Require(vm.SpeedValue == 1.5 && Get<string?>(vm, "_seekHoldActive") is null,
                    "松开快进键覆盖了新选中的倍速");

                // 2026-12-11 用户令「长按快退用不了，应该是倍速倒放才对」：方向切 backward，倒放前让出硬解，
                // 松手回到正放与原速度。这里用假后端核对实际发出的 set 命令，不加载真实媒体。
                vm.SetSpeed(1, notice: false);
                handle.Text["hwdec"] = "auto-copy-safe";
                handle.Commands.Clear();
                Notify(VideoWindowContract.SeekKeyDown, SeekHold.Backward);
                _ = Call(vm, "BeginSeekHold", SeekHold.Backward);
                await UntilAsync(() => handle.Commands.Contains("set|play-direction|backward"));
                Require(handle.Commands.Contains("set|hwdec|no"), "倒放前没有让出硬解");
                Require(Get<bool>(vm, "_seekHoldReversing"), "长按快退没有进入倒放");
                Require(vm.SpeedValue == fixture.Settings.Playback.SeekBackwardHoldMultiplier,
                    "倒放没有按快退倍率设置播放速度");
                Require(Get<long>(vm, "_seekHoldNextRewind") == long.MaxValue, "倒放期间仍在按连续快退往回跳");
                Notify(VideoWindowContract.SeekKeyUp, SeekHold.Backward);
                await UntilAsync(() => handle.Commands.Contains("set|play-direction|forward")
                    && handle.Commands.Contains("set|hwdec|auto-copy-safe"));
                Require(vm.SpeedValue == 1 && !Get<bool>(vm, "_seekHoldReversing"),
                    "松开快退键没有回到正放和原速度");

                // 内核不认方向选项（旧外部 mpv 或精简构建）时退回连续快退，且不能把硬解留在 no。
                handle.Accept = arguments => !(arguments.Count > 1 && arguments[0] == "set"
                    && (arguments[1] == "play-direction" || arguments[1] == "play-dir"));
                handle.Commands.Clear();
                Notify(VideoWindowContract.SeekKeyDown, SeekHold.Backward);
                _ = Call(vm, "BeginSeekHold", SeekHold.Backward);
                await UntilAsync(() => handle.Commands.Contains("set|play-dir|backward")
                    && handle.Commands.Contains("set|hwdec|auto-copy-safe"));
                Require(!Get<bool>(vm, "_seekHoldReversing"), "不支持的倒放仍然停在倒放状态");
                var nextRewind = Get<long>(vm, "_seekHoldNextRewind");
                Require(nextRewind > 0 && nextRewind != long.MaxValue, "倒放失败后没有退回连续快退");
                Require(vm.SpeedValue == 1, "倒放失败后仍改了播放速度");
                vm.CancelSeekHold();

                // 同一场播放里再按一次：已经确认不支持，就不再让硬解白切一回。
                handle.Commands.Clear();
                Notify(VideoWindowContract.SeekKeyDown, SeekHold.Backward);
                _ = Call(vm, "BeginSeekHold", SeekHold.Backward);
                Require(!handle.Commands.Contains("set|hwdec|no"), "已确认不支持倒放后仍在反复切换硬解");
                Require(!Get<bool>(vm, "_seekHoldReversing") && Get<long>(vm, "_seekHoldNextRewind") > 0,
                    "已确认不支持倒放后没有直接退回连续快退");
                vm.CancelSeekHold();

                // 硬解让不出来时也不进入倒放：mpv 手册说硬解和倒放同用可能耗尽显存。
                handle.Accept = arguments => !(arguments.Count > 2 && arguments[0] == "set"
                    && arguments[1] == "hwdec" && arguments[2] == "no");
                handle.Commands.Clear();
                Field(vm, "_seekHoldReverseUnsupported", false);
                Notify(VideoWindowContract.SeekKeyDown, SeekHold.Backward);
                _ = Call(vm, "BeginSeekHold", SeekHold.Backward);
                await UntilAsync(() => handle.Commands.Contains("set|hwdec|no"));
                Require(!Get<bool>(vm, "_seekHoldReversing"), "硬解让不出来时仍进入了倒放");
                Require(!handle.Commands.Contains("set|play-direction|backward")
                    && !handle.Commands.Contains("set|play-dir|backward"), "硬解让不出来时仍切了播放方向");
                Require(vm.SpeedValue == 1, "硬解让不出来时仍改了播放速度");
                Require(Get<long>(vm, "_seekHoldNextRewind") > 0, "硬解让不出来后没有退回连续快退");
                vm.CancelSeekHold();

                void Notify(string key, string action) =>
                    _ = Call(vm, "OnVideoWindowMessage", new PlaybackUpdate<(string, string)>(playback.Generation, (key, action)));
            }
            finally
            {
                handle.Accept = previousAccept;
                if (previousHardware is null) handle.Text.Remove("hwdec");
                else handle.Text["hwdec"] = previousHardware;
                vm.CancelSeekHold();
                vm.SetSpeed(previousSpeed, notice: false);
                Field(vm, "_seekHoldReverseUnsupported", false);
                handle.PictureInHostWindow = previousPictureInHostWindow;
            }
        }

        async Task CheckNativeShortcutQueueAsync()
        {
            var bindings = fixture.Settings.Shortcuts.Bindings;
            var savedBindings = bindings.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
            var savedPictureInHostWindow = handle.PictureInHostWindow;
            var savedInteractionVersion = Get<int>(vm, "_interactionVersion");
            var savedCache = Get<string?>(vm, "_nativeShortcutsSent");
            var savedWindow = Get<IntPtr>(vm, "_nativeShortcutWindow");
            var savedLayout = Get<IntPtr>(vm, "_nativeShortcutLayout");
            var savedWindowGeneration = Get<long>(vm, "_nativeShortcutWindowGeneration");
            var savedWindowId = handle.Text.GetValueOrDefault("window-id");
            var savedAccept = handle.Accept;
            TaskCompletionSource<bool>? gate = null;
            var evidence = new List<string>();
            try
            {
                handle.PictureInHostWindow = false;
                Require(vm.HeadlessPlayback && playback.IsPlaying, "原生快捷键队列没有进入假独占在播环境");
                bindings.Clear();
                Field(vm, "_nativeShortcutsSent", null);
                await PushAsync();
                var jsonA = handle.NativeShortcutPayloads.Last();
                Require(handle.NativeShortcutsApplied == jsonA && Get<string?>(vm, "_nativeShortcutsSent") == jsonA,
                    "原生快捷键初始映射没有实际送达并缓存");

                // A 已缓存时让 B 卡在真实 VM -> PlaybackService -> 假后端链上，再请求 A。
                // 在途刷新菜单不应使同一场播放的映射失效，也不能因旧缓存 A 而漏发最后的 A。
                var before = handle.NativeShortcutPayloads.Count;
                bindings["toggle-pause"] = "Ctrl+F9";
                gate = Pending<bool>();
                handle.NativeShortcutPending = gate;
                var blockedB = PushAsync();
                await UntilAsync(() => handle.NativeShortcutPayloads.Count == before + 1);
                var jsonB = handle.NativeShortcutPayloads.Last();
                Require(jsonA != jsonB && !blockedB.IsCompleted, "原生快捷键 B 映射没有被假后端阻塞");
                Field(vm, "_interactionVersion", savedInteractionVersion + 1);
                bindings.Clear();
                var restoreA = PushAsync();
                Require(handle.NativeShortcutPayloads.Count == before + 1 && !restoreA.IsCompleted,
                    "原生快捷键 A 越过了在途 B，或没有等待发送队列");
                gate.SetResult(true);
                await Task.WhenAll(blockedB, restoreA);
                gate = null;
                Require(handle.NativeShortcutPayloads.Skip(before).SequenceEqual([jsonB, jsonA])
                    && handle.NativeShortcutsApplied == jsonA && Get<string?>(vm, "_nativeShortcutsSent") == jsonA
                    && handle.NativeShortcutMaxConcurrent == 1, "原生快捷键 A-B-A 没有串行恢复到最后请求，或菜单刷新误伤同场播放");
                evidence.Add("cached A -> blocked B -> requested A: applied A; max concurrent sends=1; menu refresh preserved playback identity");

                // 同映射的 force 请求有独立责任，后续普通重复请求不能把排队中的 force 合并掉。
                before = handle.NativeShortcutPayloads.Count;
                gate = Pending<bool>();
                handle.NativeShortcutPending = gate;
                var blockedForce = PushAsync(force: true);
                await UntilAsync(() => handle.NativeShortcutPayloads.Count == before + 1);
                var queuedForce = PushAsync(force: true);
                var ordinaryDuplicate = PushAsync();
                Require(!blockedForce.IsCompleted && !queuedForce.IsCompleted && !ordinaryDuplicate.IsCompleted
                    && handle.NativeShortcutPayloads.Count == before + 1, "同映射 force 请求没有留在串行队列");
                gate.SetResult(true);
                await Task.WhenAll(blockedForce, queuedForce, ordinaryDuplicate);
                gate = null;
                Require(handle.NativeShortcutPayloads.Skip(before).SequenceEqual([jsonA, jsonA])
                    && handle.NativeShortcutsApplied == jsonA && handle.NativeShortcutMaxConcurrent == 1,
                    "排队中的 force 原生快捷键推送被普通重复请求吞掉，或重复请求未去重");
                evidence.Add("same JSON: blocked force + queued force + ordinary duplicate produced exactly two serial sends");

                // 先直接核对生产 PlaybackService 将后端异常转换为 false，再核对 VM 队列自身可重试。
                handle.NativeShortcutThrowNext = true;
                Require(!await playback.CommandAsync("script-message", VideoWindowContract.Shortcuts, jsonB),
                    "原生快捷键后端异常没有被 PlaybackService 转换为失败回执");
                Require(handle.NativeShortcutsApplied == jsonA, "失败的原生快捷键推送仍覆盖了已应用映射");
                bindings["toggle-pause"] = "Ctrl+F9";
                handle.NativeShortcutThrowNext = true;
                before = handle.NativeShortcutPayloads.Count;
                await PushAsync();
                Require(handle.NativeShortcutPayloads.Count == before + 1 && handle.NativeShortcutsApplied == jsonA
                    && Get<string?>(vm, "_nativeShortcutsSent") == jsonA, "失败的 VM 推送错误地更新了原生快捷键缓存");
                await PushAsync();
                Require(handle.NativeShortcutPayloads.Skip(before).SequenceEqual([jsonB, jsonB])
                    && handle.NativeShortcutsApplied == jsonB && Get<string?>(vm, "_nativeShortcutsSent") == jsonB
                    && handle.NativeShortcutMaxConcurrent == 1, "原生快捷键推送失败后没有以同一映射成功恢复");
                evidence.Add("backend throw: PlaybackService returned false; failed VM send retained A; next same-B request succeeded and cached B");
                handle.Text["window-id"] = _window!.Handle.ToInt64().ToString(CultureInfo.InvariantCulture);
                Field(vm, "_nativeShortcutLayout", IntPtr.Zero);
                bindings["toggle-pause"] = "F9";
                handle.NativeShortcutThrowNext = true;
                before = handle.NativeShortcutPayloads.Count;
                await (Task)Call(vm, "RefreshNativeShortcutLayoutAsync")!;
                var layoutSends = handle.NativeShortcutPayloads.Skip(before).ToArray();
                Require(layoutSends.Length == 2 && layoutSends[0] == layoutSends[1]
                    && handle.NativeShortcutsApplied == layoutSends[1] && Get<string?>(vm, "_nativeShortcutsSent") == layoutSends[1],
                    "布局变化后的快捷键映射临时发送失败时没有补发");

                Field(vm, "_nativeShortcutLayout", IntPtr.Zero);
                bindings["toggle-pause"] = "F10";
                handle.Accept = _ => false;
                before = handle.NativeShortcutPayloads.Count;
                await (Task)Call(vm, "RefreshNativeShortcutLayoutAsync")!;
                await (Task)Call(vm, "RefreshNativeShortcutLayoutAsync")!;
                var rejectedSends = handle.NativeShortcutPayloads.Skip(before).ToArray();
                Require(rejectedSends.Length == 2 && rejectedSends[0] == rejectedSends[1]
                    && handle.NativeShortcutsApplied == layoutSends[1] && handle.NativeShortcutMaxConcurrent == 1,
                    "布局映射连续失败时应只补发一次，并保留上次送达的映射");
                evidence.Add("layout refresh: retried one transient failure and bounded repeated failures to two serial sends");
                File.WriteAllLines(Path.Combine(_options.Paths.LogDirectory, "native-shortcut-queue-evidence.txt"), evidence);
            }
            finally
            {
                gate?.TrySetResult(true);
                handle.NativeShortcutPending?.TrySetResult(true);
                handle.NativeShortcutPending = null;
                await Get<Task>(vm, "_nativeShortcutTail");
                bindings.Clear();
                foreach (var pair in savedBindings) bindings[pair.Key] = pair.Value;
                handle.PictureInHostWindow = savedPictureInHostWindow;
                Field(vm, "_interactionVersion", savedInteractionVersion);
                Field(vm, "_nativeShortcutsSent", savedCache);
                Field(vm, "_nativeShortcutWindow", savedWindow);
                Field(vm, "_nativeShortcutLayout", savedLayout);
                Field(vm, "_nativeShortcutWindowGeneration", savedWindowGeneration);
                handle.Text["window-id"] = savedWindowId;
                handle.Accept = savedAccept;
            }

            Task PushAsync(bool force = false) => (Task)Call(vm, "PushNativeShortcutsAsync", force)!;
        }

        async Task CheckDynamicMenusAsync()
        {
            var readings = new List<string>();
            var menu = Get<MenuFlyout>(page, "PictureMenu");
            Require(Rows().Any(row => row.Commands.Any(command => command.Count > 2 && command[1] == "audio-device")), "音频设备列表缺失");
            foreach (var property in new[] { "vid", "aid", "sid", "secondary-sid" })
                Require(Rows().Any(row => row.Commands.Any(command => command.Count > 2 && command[1] == property)), "动态轨道缺失:" + property);
            var assMenu = Rebuild();
            Require(assMenu.Any(row => row.Shortcut == "subtitle-border-scale") && !assMenu.Any(row => row.Shortcut == "subtitle-pgs-gray"), "ASS/PGS操作显隐错误");
            var firstCrop = MenuRows(menu.Items).Single(row => row.Tag is PlayerMenuNode { Shortcut: "video-crop" });
            fixture.Settings.Shortcuts.Bindings["video-crop"] = "Ctrl+F10";
            Rebuild();
            var secondCrop = MenuRows(menu.Items).Single(row => row.Tag is PlayerMenuNode { Shortcut: "video-crop" });
            Require(!ReferenceEquals(firstCrop, secondCrop) && secondCrop.KeyboardAcceleratorTextOverride == "Ctrl + F10", "菜单未重建或快捷键提示未更新");
            fixture.Settings.Shortcuts.Bindings.Remove("video-crop");
            SetTracks([video, audio, ass with { Selected = false }, pgs with { Selected = false }, second]);
            var off = Rebuild();
            Require(off.Any(row => row.Shortcut == "subtitle-reset") && off.Any(row => row.Shortcut == "subtitle-next"), "关闭字幕丢失恢复入口");
            Require(!off.Any(row => row.Shortcut is "subtitle-border-scale" or "subtitle-pgs-gray"), "关闭主字幕仍显示格式操作");
            SetTracks([video, audio, ass with { Selected = false }, pgs, second with { Selected = false }]);
            var image = Rebuild();
            Require(image.Any(row => row.Shortcut == "subtitle-pgs-gray") && !image.Any(row => row.Shortcut == "subtitle-border-scale"), "PGS操作未恢复");
            Require(image.Any(row => row.Shortcut == "secondary-subtitle-next") && !image.Any(row => row.Shortcut == "secondary-subtitle-position-up"), "次字幕关闭仍显示位移操作或丢失选择入口");
            SetTracks([video, audio, ass, pgs with { Selected = false }, second]);
            Require(Rebuild().Any(row => row.Shortcut == "secondary-subtitle-position-up"), "次字幕恢复未恢复位移操作");
            var old = handle.Commands.Count;
            handle.Text["sigmoid-upscaling"] = null;
            Require(!Rebuild().Any(row => row.Shortcut == "video-nonlinear"), "内核属性未知仍显示无效操作");
            vm.RunAdditionalShortcut("video-nonlinear");
            await Get<Task>(vm, "_pictureCommandTask");
            Require(handle.Commands.Skip(old).All(command => !command.Contains("sigmoid-upscaling", StringComparison.Ordinal)), "隐藏动作仍向内核发送无效属性");
            handle.Text["sigmoid-upscaling"] = "yes";
            SetTracks([video, audio, ass, pgs with { Selected = false }, second]);
            page.Visibility = Visibility.Visible;
            Rebuild();
            foreach (var width in new[] { 1280, 760 })
            {
                await LayoutAtClientSizeAsync(page, width, 820);
                Native.ShowWindow(_window!.Handle, Native.SwShow);
                Native.SetForegroundWindow(_window.Handle);
                _window.TopMost = true;
                menu.ShowAt(page, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions
                { Position = new Windows.Foundation.Point(80, 80) });
                await LayoutAsync(page);
                Require(menu.IsOpen, "播放右键菜单未打开");
                Require(CompactRows(menu.Items),
                    "右键菜单或子菜单没有使用紧凑字号");
                var navigation = menu.Items.OfType<MenuFlyoutSubItem>().Single(group => group.Text == UiText.Translate("导航"));
                var navigationPeer = FrameworkElementAutomationPeer.CreatePeerForElement(navigation)?.GetPattern(PatternInterface.ExpandCollapse) as IExpandCollapseProvider
                    ?? throw new InvalidOperationException("导航子菜单没有可展开入口");
                navigation.Focus(FocusState.Programmatic);
                navigationPeer.Expand();
                var backgroundClick = navigation.Items.OfType<ToggleMenuFlyoutItem>().Single(row =>
                    row.Tag is PlayerMenuNode { Shortcut: PlayerMenuCatalog.BackgroundClickShortcut });
                await UntilAsync(() => backgroundClick.IsLoaded);
                var hint = Descendants(backgroundClick).OfType<TextBlock>()
                    .SingleOrDefault(part => part.Name == "KeyboardAcceleratorTextBlock");
                Require(hint is { Text: "B", TextAlignment: TextAlignment.Right, Visibility: Visibility.Visible },
                    "导航里的后台单击开关没有在右侧显示 B");
                navigationPeer.Collapse();
                var subtitleGroup = menu.Items.OfType<MenuFlyoutSubItem>().Single(group => group.Text == "字幕");
                var expansion = FrameworkElementAutomationPeer.CreatePeerForElement(subtitleGroup)?.GetPattern(PatternInterface.ExpandCollapse) as IExpandCollapseProvider
                    ?? throw new InvalidOperationException("字幕子菜单没有可展开入口");
                subtitleGroup.Focus(FocusState.Programmatic);
                expansion.Expand();
                await UntilAsync(() => expansion.ExpandCollapseState == ExpandCollapseState.Expanded);
                page.UpdateLayout();
                await WaitForDiagnosticsFrameAsync();
                await Task.Delay(250);
                Require(expansion.ExpandCollapseState == ExpandCollapseState.Expanded, "字幕子菜单没有实际展开");
                var childRow = subtitleGroup.Items.OfType<MenuFlyoutItem>().First();
                var bounds = FrameworkElementAutomationPeer.CreatePeerForElement(childRow)!.GetBoundingRectangle();
                Require(bounds.Width > 0 && bounds.Height > 0, "字幕子菜单没有真实屏幕坐标");
                // The island's in-process peer reports root-relative logical coordinates.
                var origin = new Momoka.Shell.Interop.NativePoint();
                Require(Native.ClientToScreen(_window.Handle, ref origin), "菜单宿主屏幕原点不可用");
                var scale = page.XamlRoot.RasterizationScale;
                var point = new Momoka.Shell.Interop.NativePoint
                { X = origin.X + (int)((bounds.X + bounds.Width / 2) * scale), Y = origin.Y + (int)((bounds.Y + bounds.Height / 2) * scale) };
                var popupHandle = Native.GetAncestor(Native.WindowFromPoint(point), Native.GaRoot);
                Native.GetWindowThreadProcessId(popupHandle, out var owner);
                File.AppendAllText(Path.Combine(_options.Paths.LogDirectory, "player-menu-pixels.txt"),
                    $"width={width}; bounds={bounds}; point={point.X},{point.Y}; hwnd={popupHandle:X}; owner={owner}\n");
                Require(owner == (uint)Environment.ProcessId, "菜单像素不属于本次探针");
                await CompositionPlaybackProbe.SaveWindowScreenAsync(popupHandle,
                    Path.Combine(_options.Paths.LogDirectory, $"player-menu-expanded-{width}-screen.png"));
                readings.Add($"width={width}; rows={Rows().Count}; uiRows={MenuRows(menu.Items).Count()}; hints=current; ASS/PGS/secondary/tool restoration verified");
                menu.Hide();
            }
            // Retain a real row after rebuilding, then invalidate the original playback identity before Invoke.
            var stale = MenuRows(menu.Items).Single(row => row.Tag is PlayerMenuNode { Shortcut: "video-crop" });
            var peer = new MenuFlyoutItemAutomationPeer(stale);
            var invoke = peer.GetPattern(PatternInterface.Invoke) as IInvokeProvider
                ?? throw new InvalidOperationException("菜单操作没有自动化Invoke入口");
            var before = handle.Commands.Count;
            Field(vm, "_generation", originalGeneration + 1);
            invoke.Invoke();
            await LayoutAsync(page);
            await Get<Task>(vm, "_pictureCommandTask");
            Require(handle.Commands.Count == before, "旧菜单行仍执行到了替换播放");
            Field(vm, "_generation", originalGeneration);
            File.WriteAllLines(Path.Combine(_options.Paths.LogDirectory, "player-menu-expanded-evidence.txt"), readings);

            List<PlayerMenuNode> Rows() => PlayerMenuCatalog.Flatten(vm.BuildCurrentMenu(handle.Text))
                .Where(node => node.Kind == PlayerMenuKind.Command).ToList();
            List<PlayerMenuNode> Rebuild()
            {
                vm.BuildCurrentMenu(handle.Text);
                Call(page, "OnPictureMenuOpening", page, new object());
                return Rows();
            }
            static bool CompactRows(IEnumerable<MenuFlyoutItemBase> items) => items.All(item =>
                Math.Abs(item.FontSize - 12.75) < 0.01 && (item is not MenuFlyoutSubItem group || CompactRows(group.Items)));

            static IEnumerable<MenuFlyoutItem> MenuRows(IEnumerable<MenuFlyoutItemBase> items)
            {
                foreach (var item in items)
                {
                    if (item is MenuFlyoutItem row) yield return row;
                    if (item is MenuFlyoutSubItem group)
                        foreach (var child in MenuRows(group.Items)) yield return child;
                }
            }
        }
    }

    private static void CheckPlaybackShortcutHints(PlayerPage page, AppSettings settings)
    {
        var bindings = settings.Shortcuts.Bindings;
        var original = new Dictionary<string, string>(bindings, StringComparer.Ordinal);
        var controls = new[]
        {
            ("BackButton", ShortcutCatalog.ExitPlayback, "Esc", "Ctrl+F6", "Ctrl + F6"),
            ("PinButton", "toggle-pin", "T", "Ctrl+F7", "Ctrl + F7"),
            ("MuteButton", "toggle-mute", "M", "Ctrl+F8", "Ctrl + F8"),
            ("PlayButton", "toggle-pause", UiText.Translate("空格"), "Ctrl+F9", "Ctrl + F9"),
            ("FullscreenButton", "toggle-fullscreen", "F", "Ctrl+F10", "Ctrl + F10"),
            ("SubtitleButton", "open-subtitle-menu", "Ctrl + J", "Ctrl+F11", "Ctrl + F11"),
            ("EpisodeButton", "open-episode-menu", "Ctrl + P", "Ctrl+F12", "Ctrl + F12"),
            ("AudioButton", "open-audio-menu", "Ctrl + A", "Ctrl+F13", "Ctrl + F13"),
            ("ChapterButton", "open-chapter-menu", "C", "Ctrl+F14", "Ctrl + F14"),
            ("VersionButton", "open-version-menu", "Ctrl + B", "Ctrl+F15", "Ctrl + F15"),
            ("DanmakuButton", "open-danmaku-menu", "Ctrl + M", "Ctrl+F16", "Ctrl + F16"),
            ("SpeedButton", "open-speed-menu", "Ctrl + E", "Ctrl+F17", "Ctrl + F17")
        };

        try
        {
            foreach (var (id, _, defaultKey, _, _) in controls) Check(id, defaultKey);
            foreach (var (_, action, _, token, _) in controls) bindings[action] = token;
            ShellPrefs.ApplyShortcuts();
            foreach (var (id, _, _, _, expected) in controls) Check(id, expected);
            foreach (var (_, action, _, _, _) in controls) bindings[action] = "";
            ShellPrefs.ApplyShortcuts();
            foreach (var (id, _, _, _, _) in controls) Check(id, "");
            bindings.Clear();
            ShellPrefs.ApplyShortcuts();
            foreach (var (id, _, defaultKey, _, _) in controls) Check(id, defaultKey);
        }
        finally
        {
            bindings.Clear();
            foreach (var (action, token) in original) bindings[action] = token;
            ShellPrefs.ApplyShortcuts();
        }

        void Check(string id, string expected)
        {
            var button = Get<Button>(page, id);
            var peer = new ButtonAutomationPeer(button);
            var key = peer.GetAcceleratorKey();
            var tip = ToolTipService.GetToolTip(button) as string;
            Require(key == expected, $"{id} 读屏快捷键为「{key}」，应为「{expected}」");
            Require(!string.IsNullOrWhiteSpace(peer.GetName()), $"{id} 丢失了读屏名称");
            Require(!string.IsNullOrWhiteSpace(tip) && (expected.Length == 0
                ? !tip.EndsWith('）') && !tip.EndsWith(')')
                : tip.Contains(expected, StringComparison.Ordinal)), $"{id} 的悬停说明与当前绑定不符：「{tip}」");
        }
    }

    private sealed class ShortcutProbeHandle : IPlaybackHandle, IPlayerControl, IPlayerHostMessages
    {
        public event Action<string, string>? HostMessageReceived;
        public void Receive(params string[] arguments)
        {
            if (VideoWindowContract.Parse(arguments) is { } message)
                HostMessageReceived?.Invoke(message.Key, message.Value);
        }

        public List<string> Commands { get; } = [];
        public Dictionary<string, double> Numbers { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, string?> Text { get; } = new(StringComparer.Ordinal);
        public IReadOnlyList<MpvTrack> Tracks { get; set; } = [];
        public Func<IReadOnlyList<string>, bool> Accept { get; set; } = _ => true;
        public TaskCompletionSource<bool>? Pending { get; set; }
        public TaskCompletionSource<bool>? NativeShortcutPending { get; set; }
        public bool NativeShortcutThrowNext { get; set; }
        public List<string> NativeShortcutPayloads { get; } = [];
        public string? NativeShortcutsApplied { get; private set; }
        public int NativeShortcutMaxConcurrent { get; private set; }
        private int _nativeShortcutInFlight;
        public bool HasControlChannel => true;
        public bool? PictureInHostWindow { get; set; } = true;
        public bool IsPaused => false;
        public PlayerStatus Status { get; } = new() { Loaded = true, Duration = 1000, Position = 100 };
        public event Action<bool>? PauseChanged { add { } remove { } }
        public event Action<PlayerStatus>? StatusChanged { add { } remove { } }
        public event Action<IReadOnlyList<MpvTrack>>? TracksChanged { add { } remove { } }
        public Task<double?> GetPositionAsync(CancellationToken cancellationToken) => Task.FromResult<double?>(100);
        public Task<PlaybackExit> WaitForExitAsync(CancellationToken cancellationToken) => throw new InvalidOperationException("禁止真实播放");
        public Task StopAsync() => Task.CompletedTask;
        public Task ShowMessageAsync(string text) => Task.CompletedTask;
        public Task SetPropertyAsync(string name, object? value, CancellationToken cancellationToken)
        {
            if (double.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), CultureInfo.InvariantCulture, out var number)) Numbers[name] = number;
            return Task.CompletedTask;
        }
        public Task<IReadOnlyList<MpvTrack>> GetTracksAsync(CancellationToken cancellationToken) => Task.FromResult(Tracks);
        public Task<double?> GetNumberAsync(string name, CancellationToken cancellationToken) => Task.FromResult<double?>(Numbers.GetValueOrDefault(name));
        public Task<string?> GetTextAsync(string name, CancellationToken cancellationToken) => Task.FromResult(Text.GetValueOrDefault(name));
        public Task<bool> CommandAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
        {
            Commands.Add(string.Join('|', arguments));
            if (arguments.Count > 2 && arguments[0] == "script-message" && arguments[1] == VideoWindowContract.Shortcuts)
                return SendNativeShortcutsAsync(arguments);
            if (arguments.Count > 2 && arguments[0] == "set" && double.TryParse(arguments[2], CultureInfo.InvariantCulture, out var number)) Numbers[arguments[1]] = number;
            if (Pending is not { } pending) return Task.FromResult(Accept(arguments));
            Pending = null;
            return pending.Task;
        }
        private async Task<bool> SendNativeShortcutsAsync(IReadOnlyList<string> arguments)
        {
            var json = arguments[2];
            NativeShortcutPayloads.Add(json);
            var concurrent = Interlocked.Increment(ref _nativeShortcutInFlight);
            NativeShortcutMaxConcurrent = Math.Max(NativeShortcutMaxConcurrent, concurrent);
            var pending = NativeShortcutPending;
            NativeShortcutPending = null;
            try
            {
                if (NativeShortcutThrowNext)
                {
                    NativeShortcutThrowNext = false;
                    throw new InvalidOperationException("离线原生快捷键队列预期失败");
                }
                var accepted = pending is null ? Accept(arguments) : await pending.Task.ConfigureAwait(false);
                if (accepted) NativeShortcutsApplied = json;
                return accepted;
            }
            finally { Interlocked.Decrement(ref _nativeShortcutInFlight); }
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
