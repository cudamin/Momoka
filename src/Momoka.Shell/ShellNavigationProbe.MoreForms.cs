using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Services;
using Momoka.Shell.Interop;
using Momoka.Shell.Views;
using Windows.Foundation;
using Windows.System;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private bool _inspectMoreFormsReference;

    private async Task InspectMoreFormsReferenceAsync()
    {
        Require(_options.InspectShell && !_inspectMoreFormsReference, "更多表单手动入口仅限独立检查台");
        _inspectMoreFormsReference = true;
        try { await MoreFormsAsync(); }
        finally { _inspectMoreFormsReference = false; }
    }

    // 同一入口拍改前和改后。颜色差值另从两轮实屏比较，不让旧模板预先挡住基准取证。
    private async Task MoreFormsAsync()
    {
        Require(_options.ProbeShell && _options.AnonymousProbe && _options.InspectShell == _inspectMoreFormsReference
            && _options.Screen == ScreenPlacement.Primary && !DualScreenProbe.IsPaired && !DualScreenProbe.IsSecondary,
            "更多表单需要独立匿名主屏");
        var restore = ThemeHost.Capture();
        var requested = _root.RequestedTheme;
        var window = _window!;
        var topMost = window.TopMost;
        Require(Native.GetWindowRect(window.Handle, out var original), "更多表单无法读取原窗口");
        var started = Environment.TickCount64;
        var stage = "foreground";
        var trace = new List<object>();
        var confirmed = false;
        string? lost = null;
        var displayId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(window.Handle);
        bool Front() => window.Handle != IntPtr.Zero && Native.GetForegroundWindow() == window.Handle;
        bool Primary() => Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(displayId,
            Microsoft.UI.Windowing.DisplayAreaFallback.Nearest).IsPrimary;
        void Record(string reason)
        {
            if (trace.Count < 128) trace.Add(new { stage, reason, ms = Environment.TickCount64 - started, foreground = Front() });
        }
        void Changed(bool active)
        {
            if (confirmed && !active) lost ??= stage;
            Record(active ? "activate" : "deactivate");
        }
        void Check(string step)
        {
            stage = step;
            Record("check");
            Require(lost is null && Primary() && Front() && _root.XamlRoot is { IsHostVisible: true },
                $"更多表单在 {lost ?? stage} 失去主屏、前台或可见宿主，整轮无效");
        }
        window.FocusChanged += Changed;
        try
        {
            Record("waiting");
            try { await UntilAsync(Front, attempts: 120); }
            catch (TimeoutException error)
            {
                Record("timeout");
                throw new TimeoutException("更多表单未自然取得前台，详见 more-forms-foreground.json，另可独立运行 InspectMoreFormsReference", error);
            }
            confirmed = true;
            await WaitForDiagnosticsFrameAsync();
            Check("ready");
            window.TopMost = true;
            foreach (var theme in new[] { "dark", "light" })
            {
                SetTheme(theme, 14);
                await LayoutAtClientSizeAsync(_root, 1100, 760);
                var reference = "settings-" + theme;
                Check(reference);
                await WritePerformanceEvidenceAsync(reference + ".json", await CaptureSettingsFormReferenceAsync(reference));
                Check(theme + "-wide");
                await MoreFormRouteAsync(theme, 1100, 14);
                Check(theme + "-narrow");
                await MoreFormRouteAsync(theme, 540, 14);
                Check(theme + "-large");
                SetTheme(theme, 20);
                await MoreFormRouteAsync(theme, 540, 20);
            }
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
                    Native.SwpNoZOrder | Native.SwpNoActivate), "更多表单无法恢复探针窗口");
            }
            finally
            {
                await WritePerformanceEvidenceAsync("more-forms-foreground.json", new
                {
                    process = Environment.ProcessId,
                    inspect = _inspectMoreFormsReference,
                    stage,
                    confirmed,
                    lost,
                    trace
                });
            }
        }

        void SetTheme(string theme, int size)
        {
            ThemeHost.Apply(new UiSettings
            {
                AppearanceMode = theme,
                Appearance = new() { Shared = new UiAppearanceProfile { FontSize = size } }
            });
            _root.RequestedTheme = theme == "dark" ? ElementTheme.Dark : ElementTheme.Light;
        }
    }

    private async Task InspectMoreFormsInputAsync()
    {
        var window = _window!;
        Require(_options.ProbeShell && _options.AnonymousProbe && _options.InspectShell && !_inspectMoreFormsReference
            && _options.Screen == ScreenPlacement.Primary && !DualScreenProbe.IsPaired && !DualScreenProbe.IsSecondary
            && Native.GetForegroundWindow() == window.Handle, "更多表单键鼠只在独立匿名主屏检查台观察");
        Require(Native.GetWindowRect(window.Handle, out var original), "更多表单键鼠无法读取原窗口");
        var restore = ThemeHost.Capture();
        var requested = _root.RequestedTheme;
        try
        {
            ThemeHost.Apply(new UiSettings
            {
                AppearanceMode = "dark",
                Appearance = new() { Shared = new UiAppearanceProfile { FontSize = 14 } }
            });
            _root.RequestedTheme = ElementTheme.Dark;
            await MoreFormRouteAsync("dark", 1100, 14, manual: true);
        }
        finally
        {
            restore();
            _root.RequestedTheme = requested;
            Require(Native.SetWindowPos(window.Handle, IntPtr.Zero, original.Left, original.Top, original.Width, original.Height,
                Native.SwpNoZOrder | Native.SwpNoActivate), "更多表单键鼠无法恢复原窗口");
        }
    }

    // 菜单和条目由匿名 UIA 路线打开。此后只观察，不设置焦点、不模拟按键、不代为关闭。
    private async Task ObserveMoreFormsInputAsync(string run, LibraryPage page, EmbyMetadataDialog dialog,
        TextBox title, ToggleButton fieldLock, Button primary, InfoBar problem, Task<ContentDialogResult> closed, Func<bool> unchanged)
    {
        var original = title.Text;
        var originalTitle = dialog.Title;
        var overlay = DialogDismiss.Overlay(dialog) ?? throw new InvalidOperationException("未找到独立遮罩");
        var layout = DialogDismiss.TemplatePart(dialog, "LayoutRoot") ?? throw new InvalidOperationException("未找到弹窗根");
        var root = dialog.XamlRoot;
        var window = _window!;
        var id = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(window.Handle);
        var witness = new MoreFormsInputWitness();
        var samples = new List<object>();
        var prompt = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        AutomationProperties.SetAutomationId(prompt, "MoreFormsInputInstruction");
        AutomationProperties.SetLiveSetting(prompt, AutomationLiveSetting.Polite);
        var passed = false;
        var underlying = 0;
        var start = Environment.TickCount64;
        long Elapsed() => Environment.TickCount64 - start;
        bool Front() => Native.GetForegroundWindow() == window.Handle && ReferenceEquals(root, _root.XamlRoot)
            && root.IsHostVisible && Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(id,
                Microsoft.UI.Windowing.DisplayAreaFallback.Nearest).IsPrimary;
        bool Current() => Front() && unchanged() && underlying == 0;
        bool Ready() => Current() && !closed.IsCompleted && ReferenceEquals(dialog.XamlRoot, root)
            && ReferenceEquals(DialogDismiss.Overlay(dialog), overlay) && overlay.IsHitTestVisible
            && DialogDismiss.GetClosesOnOutsideClick(dialog) && title.IsLoaded && title.IsEnabled && !title.IsReadOnly;
        bool On(Control control) => ReferenceEquals(FocusManager.GetFocusedElement(root), control)
            && control.IsLoaded && control.IsEnabled && control.FocusState != FocusState.Unfocused;
        string Focus() => On(title) ? "NameBox" : On(fieldLock) ? "NameLock" : "other";
        static bool From(object source, DependencyObject control) => source is DependencyObject node && Inside(node, control);
        void Activated(bool active) { if (!active) witness.Reject(); }
        PointerEventHandler behind = (_, _) => { underlying++; witness.Reject(); };
        PointerEventHandler press = (sender, args) =>
        {
            var mask = ReferenceEquals(sender, overlay);
            var mouse = args.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse;
            var left = args.GetCurrentPoint((UIElement)sender).Properties.IsLeftButtonPressed;
            var outside = mask || DialogDismiss.ShouldDismissAt(dialog, args.GetCurrentPoint(dialog).Position);
            var fromTitle = !mask && From(args.OriginalSource, title);
            if (outside) witness.Backdrop(mouse && left, outside, args.Handled, Current());
            else witness.TitlePress(args.Pointer.PointerId, mouse && left && fromTitle && Ready());
            samples.Add(new
            {
                ms = Elapsed(),
                action = "press",
                mask,
                outside,
                mouse,
                left,
                fromTitle,
                args.Handled,
                foreground = Front(),
                source = args.OriginalSource?.GetType().Name,
                witness.Invalid
            });
        };
        PointerEventHandler release = (_, args) =>
        {
            if (witness.Expected == "outside") return;
            var mouse = args.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse;
            var left = args.GetCurrentPoint(title).Properties.IsLeftButtonPressed;
            var fromTitle = From(args.OriginalSource, title);
            witness.TitleRelease(args.Pointer.PointerId, mouse && !left && fromTitle && Ready());
            samples.Add(new { ms = Elapsed(), action = "release", mouse, left, fromTitle, foreground = Front(), witness.Invalid });
        };
        KeyEventHandler keys = (_, args) =>
        {
            if (args.Key is VirtualKey.Shift or VirtualKey.LeftShift or VirtualKey.RightShift
                or VirtualKey.Control or VirtualKey.LeftControl or VirtualKey.RightControl) return;
            var key = args.Key switch
            {
                VirtualKey.Tab => "tab",
                VirtualKey.A => "a",
                VirtualKey.Back => "back",
                VirtualKey.Z => "z",
                _ => "other"
            };
            var shift = Native.ShiftHeld;
            var control = Native.CtrlHeld;
            var alt = Native.AltHeld;
            var repeated = args.KeyStatus.WasKeyDown;
            Control origin = witness.Expected == "reverse" ? fieldLock : title;
            var target = On(origin) && From(args.OriginalSource, origin);
            witness.Key(key, shift, control, alt, repeated, target && Ready());
            samples.Add(new
            {
                ms = Elapsed(),
                action = "key",
                key,
                shift,
                control,
                alt,
                repeated,
                target,
                focus = Focus(),
                foreground = Front(),
                source = args.OriginalSource?.GetType().Name,
                witness.Invalid
            });
        };
        bool Result(string action)
        {
            if (!Current()) return false;
            if (action == "outside") return closed.IsCompletedSuccessfully && closed.Result == ContentDialogResult.None;
            if (!Ready() || fieldLock.IsChecked != false) return false;
            if (action == "erase") return On(title) && title.Text.Length == 0 && problem.IsOpen && !primary.IsEnabled;
            if (title.Text != original || dialog.Edit.Basic.Name != original || problem.IsOpen || !primary.IsEnabled) return false;
            return action switch
            {
                "tab" => On(fieldLock) && fieldLock.FocusState == FocusState.Keyboard,
                "reverse" => On(title) && title.FocusState == FocusState.Keyboard,
                "select" => On(title) && title.SelectionStart == 0 && title.SelectionLength == original.Length,
                _ => On(title)
            };
        }
        try
        {
            Require(Ready() && original.Length > 0 && primary.IsEnabled && !problem.IsOpen, "更多表单手动检查前件不完整");
            dialog.Title = prompt;
            window.FocusChanged += Activated;
            page.AddHandler(UIElement.PointerPressedEvent, behind, true);
            layout.AddHandler(UIElement.PreviewKeyDownEvent, keys, true);
            layout.AddHandler(UIElement.PointerPressedEvent, press, true);
            layout.AddHandler(UIElement.PointerReleasedEvent, release, true);
            overlay.AddHandler(UIElement.PointerPressedEvent, press, true);
            while (!witness.Complete)
            {
                var step = witness.Steps + 1;
                var action = witness.Expected;
                var instruction = action switch
                {
                    "title" => "左键单击标题文字区",
                    "tab" => "Tab",
                    "reverse" => "Shift+Tab",
                    "select" => "Ctrl+A",
                    "erase" => "Backspace",
                    "undo" => "Ctrl+Z",
                    "outside" => "左键单击右侧空白遮罩",
                    _ => ""
                };
                prompt.Text = $"{originalTitle} · {step}/9  {instruction}";
                await UntilAsync(() => witness.Seen || witness.Invalid || !Ready(), attempts: 3200);
                Require(!witness.Invalid && witness.Seen, $"第 {step} 步未观察到目标事件");
                await UntilAsync(() => witness.Invalid || Result(action), attempts: 160);
                await WaitForDiagnosticsFrameAsync();
                var valid = Result(action);
                witness.Confirm(valid);
                samples.Add(new
                {
                    ms = Elapsed(),
                    action = "settled",
                    step,
                    expected = action,
                    valid,
                    focus = Focus(),
                    foreground = Front(),
                    empty = title.Text.Length == 0,
                    restored = title.Text == original,
                    problem.IsOpen,
                    saveEnabled = primary.IsEnabled,
                    title.SelectionLength,
                    witness.Invalid
                });
                Require(!witness.Invalid, $"第 {step} 步真实操作结果未保持");
            }
            await WaitForDiagnosticsFrameAsync();
            passed = witness.Complete && Result("outside") && !dialog.Changed;
            Require(passed, "点外关闭后发生穿透、保存或失焦");
        }
        finally
        {
            window.FocusChanged -= Activated;
            overlay.RemoveHandler(UIElement.PointerPressedEvent, press);
            layout.RemoveHandler(UIElement.PointerReleasedEvent, release);
            layout.RemoveHandler(UIElement.PointerPressedEvent, press);
            layout.RemoveHandler(UIElement.PreviewKeyDownEvent, keys);
            page.RemoveHandler(UIElement.PointerPressedEvent, behind);
            dialog.Title = originalTitle;
            await WritePerformanceEvidenceAsync("more-forms-input.json", new
            {
                run,
                process = Environment.ProcessId,
                entry = "UIA",
                witness.Steps,
                witness.Expected,
                witness.Invalid,
                passed,
                underlying,
                result = closed.IsCompletedSuccessfully ? closed.Result.ToString() : "pending",
                samples
            });
        }
    }

    private async Task MoreFormRouteAsync(string theme, int width, int size, bool manual = false)
    {
        const string id = "forms-episode";
        const string title = "湖畔来信 · 风停之后";
        const string summary = "这一集从一封迟到的信开始。\nA quiet walk beside the lake before the first snow.";
        const string draft = "新标题 · 只保留在当前草稿";
        var large = size == 20;
        var prefix = manual ? "more-forms-input-" : $"more-forms-{theme}-{width}-";
        var observed = false;
        var run = Guid.NewGuid().ToString("N");
        var host = _window!;
        var server = new EmbyCardMenuProbeServer(await FixtureImageAsync(300, 450));
        var reads = 0;
        var choices = 0;
        var writes = 0;
        using var fixture = CreateFixture();
        fixture.Transport.Reply = (request, token) =>
        {
            token.ThrowIfCancellationRequested();
            if (request.Method != HttpMethod.Get)
            {
                Interlocked.Increment(ref writes);
                throw new InvalidOperationException("更多表单取消流程禁止写入");
            }
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/Items", StringComparison.Ordinal))
                return Task.FromResult(Json(new
                {
                    Items = new[] { new { Id = id, Name = title, Type = "Episode", MediaType = "Video", CanEditItems = true,
                        ParentIndexNumber = 2, IndexNumber = 6, SeriesId = "forms-series", SeriesName = "湖畔来信",
                        ImageTags = new Dictionary<string, string> { ["Primary"] = "fixture" } } },
                    TotalRecordCount = 1
                }));
            if (path.EndsWith("/Users/user/Items/" + id, StringComparison.Ordinal))
            {
                Interlocked.Increment(ref reads);
                return Task.FromResult(Json(new
                {
                    Id = id,
                    Type = "Episode",
                    Name = title,
                    ForcedSortName = "湖畔来信 第六集",
                    Overview = summary,
                    Path = "/offline/匿名剧集/湖畔来信/Season 02/The letter beside the lake after the winter storm/S02E06.mkv",
                    DateCreated = "2026-10-22T08:15:27Z",
                    PremiereDate = "2026-06-03T00:00:00Z",
                    ProductionYear = 2026,
                    ParentIndexNumber = 2,
                    IndexNumber = 6,
                    CommunityRating = 8.3,
                    ProviderIds = new { Imdb = "offline-id" }
                }));
            }
            if (path.EndsWith("/Items/" + id + "/MetadataEditor", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref choices);
                return Task.FromResult(Json(MetadataChoices()));
            }
            return server.ReplyAsync(request, token);
        };
        await fixture.SelectAsync("more-forms.invalid");
        var capabilities = new ServerCapabilities(fixture.Session);
        await capabilities.ProbeAsync();
        fixture.Actions.MenuPermissions = scope => capabilities.PermissionsFor(scope.Key);
        var frame = AddProbeFrame();
        LibraryPage? page = null;
        var reports = new List<object>();
        try
        {
            await LayoutAtClientSizeAsync(_root, width, width == 1100 ? 760 : 680);
            Require(Math.Abs(_root.ActualWidth - width) < 2 && Native.GetForegroundWindow() == host.Handle, "更多表单宽度或前台不符");
            page = NavigateLibrary(frame, fixture.LibraryRoot("离线剧集", "forms-lib", "movies", fixture.Session.Capture()));
            await UntilAsync(() => page.ViewModel.IsReady && !page.ViewModel.Busy && page.ViewModel.Cards.Count == 1);
            await LayoutAsync(page);
            await ShowEditorAsync(1);
            if (!manual && width == 1100) await ShowEditorAsync(2);
        }
        finally
        {
            foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot)
                .Where(popup => Descendants(popup.Child).OfType<MenuFlyoutPresenter>().Any()).ToArray()) popup.IsOpen = false;
            if (page is null) _root.Children.Remove(frame);
            else ClearAndRemoveProbeFrame(frame, page);
            await WritePerformanceEvidenceAsync(prefix + (large ? "large-route" : "route") + ".json", new
            {
                run,
                theme,
                width,
                size,
                reads,
                choices,
                writes,
                fixture.Actions.Plays,
                reports,
                textEdit = reports.Count == 0 ? "unconfirmed" : manual ? "physical" : width == 1100 || large ? "SelectAll+SelectedText" : "none",
                input = manual ? "UIA-entry" : "UIA",
                physicalKeys = observed,
                physicalPointer = observed
            });
        }

        async Task ShowEditorAsync(int opening)
        {
            await UntilAsync(() => Posters().Length == 1);
            var poster = Posters().Single();
            var card = poster.Card!;
            poster.EnsureActionLayer();
            var more = Get<Button>(poster, "MoreButton");
            Require(more.IsEnabled && reads == opening - 1 && choices == opening - 1, "更多菜单入口或请求次数异常");
            new ButtonAutomationPeer(more).Invoke();
            await UntilAsync(() => Options().Length > 0);
            var option = Options().Single(row => row.Tag is ItemCommand.EditMetadata);
            Require(option.IsEnabled && AutomationProperties.GetAutomationId(option) == "ItemEditMetadata", "菜单没有可编辑的条目");
            new MenuFlyoutItemAutomationPeer(option).Invoke();
            await UntilAsync(() => Editors().Length == 1);
            var dialog = Editors().Single();
            var closed = Pending<ContentDialogResult>();
            void Closed(ContentDialog sender, ContentDialogClosedEventArgs args) => closed.TrySetResult(args.Result);
            dialog.Closed += Closed;
            try
            {
                await LayoutAsync(dialog);
                await UntilAsync(() => Options().Length == 0);
                var titleBox = Get<TextBox>(dialog, "NameBox");
                var sort = Get<TextBox>(dialog, "SortNameBox");
                var date = Get<TextBox>(dialog, "DateCreatedBox");
                var lockButton = Get<ToggleButton>(dialog, "NameLock");
                var overview = Get<TextBox>(dialog, "OverviewBox");
                var scroll = Get<ScrollViewer>(dialog, "EditorScroll");
                var primary = MetadataButton(dialog, "PrimaryButton");
                var cancel = MetadataButton(dialog, "CloseButton");
                var problem = Get<InfoBar>(dialog, "Problem");
                Require(reads == opening && choices == opening && titleBox.Text == title && sort.Text == "湖畔来信 第六集"
                    && overview.Text.ReplaceLineEndings() == summary.ReplaceLineEndings() && overview.AcceptsReturn
                    && Get<TextBox>(dialog, "ParentIndexBox").Text == "2" && Get<TextBox>(dialog, "IndexBox").Text == "6"
                    && !dialog.Changed && lockButton.IsChecked == false && primary.IsEnabled && cancel.IsEnabled,
                    "更多表单未从原单集读回完整记录或上轮草稿穿透");
                if (manual)
                {
                    await ObserveMoreFormsInputAsync(run, page!, dialog, titleBox, lockButton, primary, problem, closed.Task,
                        () => writes == 0 && fixture.Actions.Plays == 0 && ReferenceEquals(page, frame.Content)
                            && ReferenceEquals(poster.Card, card) && card.Item.Name == title);
                    observed = true;
                }
                else if (opening == 2)
                {
                    await FocusFieldAsync(titleBox);
                    await EditAsync(titleBox, draft);
                    await UntilAsync(() => dialog.Edit.Basic.Name == draft && primary.IsEnabled);
                    var surface = SurfaceBounds(dialog);
                    Require(DialogDismiss.Overlay(dialog) is { IsHitTestVisible: true }
                        && DialogDismiss.ShouldDismissAt(dialog, OutsidePoint(surface))
                        && DialogDismiss.TryDismissFromBackdrop(dialog), "遮罩关闭入口未接受取消");
                }
                else
                {
                    await FocusFieldAsync(cancel);
                    if (large)
                    {
                        await FocusFieldAsync(titleBox);
                        await EditAsync(titleBox, string.Concat(Enumerable.Repeat("山间车站的最后一班列车 · The last train home · ", 6)));
                        await UntilAsync(() => titleBox.Text.Length > 100);
                        await CaptureAsync("large", titleBox, titleBox);
                    }
                    else
                    {
                        await CaptureAsync("normal", titleBox, cancel);
                        await FocusFieldAsync(titleBox);
                        await CaptureAsync("focused", titleBox, titleBox);
                        if (width == 1100) await EditFieldsAsync();
                        await MetadataBringAsync(dialog, overview);
                        await FocusFieldAsync(overview);
                        await CaptureAsync("multiline", overview, overview);
                        await MoreRatingPickerAsync(dialog, prefix + "picker-", () => !closed.Task.IsCompleted
                            && Native.GetForegroundWindow() == host.Handle && ReferenceEquals(poster.Card, card)
                            && writes == 0 && fixture.Actions.Plays == 0 && primary.IsEnabled && !problem.IsOpen);
                        if (width == 1100)
                        {
                            var rows = Get<StackPanel>(dialog, "ExternalIdRows");
                            var external = Descendants(rows).OfType<TextBox>().Single(box => AutomationProperties.GetAutomationId(box) == "ProviderId_Imdb");
                            await MetadataBringAsync(dialog, external);
                            await FocusFieldAsync(external);
                            Require(external.Text == "offline-id", "动态外部标识符没有使用原记录");
                            await CaptureAsync("external", external, external);
                        }
                    }
                    MetadataInvoke(cancel);
                }
                Require(await closed.Task.WaitAsync(TimeSpan.FromSeconds(5)) == ContentDialogResult.None, "更多表单取消结果异常");
                await UntilAsync(() => Editors().Length == 0);
                await WaitForDiagnosticsFrameAsync();
                Require(writes == 0 && fixture.Actions.Plays == 0 && !dialog.Changed && ReferenceEquals(page, frame.Content)
                    && ReferenceEquals(card, poster.Card) && card.Item.Name == title, "取消修改了原页面、记录或触发写入和播放");
                var action = manual ? "backdrop-press" : opening == 1 ? "cancel" : "backdrop-handler";
                reports.Add(new { opening, action, result = "None", reads, choices, writes, fixture.Actions.Plays });

                async Task EditFieldsAsync()
                {
                    var clear = Descendants(titleBox).OfType<Button>().Single(button => button.Name == "DeleteButton");
                    await UntilAsync(() => clear.IsEnabled && PanelVisible(clear));
                    MetadataInvoke(clear);
                    await UntilAsync(() => titleBox.Text.Length == 0 && problem.IsOpen && !primary.IsEnabled);
                    await CaptureAsync("cleared", titleBox, titleBox);
                    // 通过真实文本框的选区替换录入草稿。真实 Ctrl+Z 在独立检查台另验。
                    await EditAsync(titleBox, draft);
                    await UntilAsync(() => dialog.Edit.Basic.Name == draft && !problem.IsOpen && primary.IsEnabled);
                    await FocusFieldAsync(sort);
                    await CaptureAsync("restored", titleBox, sort);
                    await CaptureReferenceVariantsAsync(prefix.TrimEnd('-'), titleBox, dialog);
                    await FocusFieldAsync(lockButton);
                    Toggle(lockButton);
                    await UntilAsync(() => lockButton.IsChecked == true && dialog.Edit.LockedFields.Contains("Name"));
                    Require(titleBox.IsEnabled && !titleBox.IsReadOnly && titleBox.Text == draft, "锁定自动刷新错误地禁用输入或改写草稿");
                    await CaptureAsync("locked", titleBox, lockButton);
                    var flyout = Get<Flyout>(dialog, "CreatedDateFlyout");
                    var originalDate = date.Text;
                    MetadataInvoke(Get<Button>(dialog, "PickCreatedDateButton"));
                    await UntilAsync(() => flyout.IsOpen && Get<CalendarDatePicker>(dialog, "AddedDatePicker").Date is not null);
                    var apply = Get<Button>(dialog, "ApplyCreatedDateButton");
                    await LayoutAsync(apply);
                    await SaveProbeScreenAsync(prefix + "calendar-screen.png", [.. PopupContaining(dialog), .. PopupContaining(apply)]);
                    MetadataInvoke(apply);
                    await UntilAsync(() => !flyout.IsOpen && date.Text == originalDate);
                    await FocusFieldAsync(date);
                    await CaptureAsync("date", date, date);
                }

                async Task CaptureAsync(string phase, TextBox field, Control focus)
                {
                    var key = prefix + phase;
                    var root = dialog.XamlRoot;
                    bool Current() => !closed.Task.IsCompleted && Native.GetForegroundWindow() == host.Handle
                        && ReferenceEquals(FocusManager.GetFocusedElement(root), focus) && focus.FocusState == FocusState.Keyboard
                        && ReferenceEquals(poster.Card, card) && fixture.Actions.Plays == 0 && writes == 0;
                    Require(Current(), key + " 拍摄前目标或焦点变化");
                    var sample = await CaptureFormFieldAsync(key, field, dialog);
                    Require(Current(), key + " 拍摄期间目标或焦点变化");
                    var surface = DialogDismiss.Surface(dialog) ?? throw new InvalidOperationException("编辑器模板没有表面");
                    var footer = Descendants(dialog).OfType<Grid>().Single(grid => grid.Name == "CommandSpace");
                    var controls = new FrameworkElement[]
                    {
                        surface, Get<Grid>(dialog, "DialogBody"), scroll, Get<TextBlock>(dialog, "ItemPathText"),
                        titleBox, lockButton, sort, date, Get<Button>(dialog, "PickCreatedDateButton"),
                        Get<TextBox>(dialog, "ParentIndexBox"), Get<TextBox>(dialog, "IndexBox"),
                        Get<TextBox>(dialog, "CommunityRatingBox"), overview, footer, primary, cancel
                    };
                    var bounds = controls.ToDictionary(control => control.Name, control =>
                    {
                        var box = control.TransformToVisual(_root).TransformBounds(new Rect(0, 0, control.ActualWidth, control.ActualHeight));
                        return new { x = box.X, y = box.Y, width = box.Width, height = box.Height };
                    });
                    var primaryBox = bounds[primary.Name];
                    var cancelBox = bounds[cancel.Name];
                    Require(primaryBox.width > 0 && primaryBox.height > 0 && primaryBox.x >= -1 && primaryBox.y >= -1
                        && primaryBox.x + primaryBox.width <= cancelBox.x + 1 && cancelBox.x + cancelBox.width <= _root.ActualWidth + 1
                        && cancelBox.y + cancelBox.height <= _root.ActualHeight + 1 && Math.Abs(primaryBox.y - cancelBox.y) < 1,
                        key + " 底部操作重叠或越界");
                    await WritePerformanceEvidenceAsync(key + ".json", new
                    {
                        run,
                        theme,
                        width,
                        size,
                        phase,
                        field = sample,
                        bounds,
                        focus = focus.Name,
                        scroll.VerticalOffset,
                        locked = lockButton.IsChecked,
                        invalid = problem.IsOpen,
                        saveEnabled = primary.IsEnabled,
                        reads,
                        choices,
                        writes,
                        fixture.Actions.Plays,
                        physicalKeys = false,
                        physicalPointer = false
                    });
                }
            }
            finally
            {
                dialog.Closed -= Closed;
                if (!closed.Task.IsCompleted) dialog.Hide();
            }
        }

        PosterCard[] Posters() => Descendants(page!).OfType<PosterCard>()
            .Where(value => value.IsLoaded && PanelVisible(value) && value.Card?.Item.Id == id).ToArray();
        MenuFlyoutItem[] Options() => VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot)
            .SelectMany(popup => Descendants(popup.Child)).OfType<MenuFlyoutItem>().ToArray();
        EmbyMetadataDialog[] Editors() => DialogsFor(_root.XamlRoot).OfType<EmbyMetadataDialog>().ToArray();
        static async Task EditAsync(TextBox box, string value)
        {
            Require(box.IsLoaded && box.IsEnabled && !box.IsReadOnly && ReferenceEquals(FocusManager.GetFocusedElement(box.XamlRoot), box),
                "编辑前文本框不可用或已失焦");
            var changed = false;
            void Changed(object sender, TextChangedEventArgs args) => changed = true;
            box.TextChanged += Changed;
            try
            {
                box.SelectAll();
                box.SelectedText = value;
                await UntilAsync(() => changed && box.Text == value);
            }
            finally { box.TextChanged -= Changed; }
            Require(ReferenceEquals(FocusManager.GetFocusedElement(box.XamlRoot), box), "选区替换后文本框失焦");
        }
        static async Task FocusFieldAsync(Control control)
        {
            Require(control.Focus(FocusState.Keyboard), "更多表单控件未接受键盘焦点");
            await LayoutAsync(control);
            Require(ReferenceEquals(FocusManager.GetFocusedElement(control.XamlRoot), control)
                && control.FocusState == FocusState.Keyboard, control.Name + " 未保持键盘焦点");
        }
    }

    // 这里是原生 ComboBoxItem，不走设置页的数据对象。弹层开合、选中、回读和恢复都使用同一个真实编辑器。
    private async Task MoreRatingPickerAsync(EmbyMetadataDialog dialog, string prefix, Func<bool> current)
    {
        var rating = Get<ComboBox>(dialog, "OfficialRatingBox");
        var neighbor = Get<ComboBox>(dialog, "CustomRatingBox");
        var anchor = Get<ToggleButton>(dialog, "OfficialRatingLock");
        var scroll = Get<ScrollViewer>(dialog, "EditorScroll");
        await MetadataBringAsync(dialog, rating);
        var options = rating.Items.OfType<ComboBoxItem>().ToArray();
        Require(options.Length == 3 && options[0].Tag is "" && options[1].Tag is "TV-14" && options[2].Tag is "PG-13"
            && neighbor.SelectedIndex == 0 && neighbor.SelectedItem is ComboBoxItem { Tag: "" }, "家长评分或相邻评分初值与匿名记录不符");
        var adjacent = neighbor.SelectedItem;
        var original = dialog.Edit;
        await UnfocusAsync();
        var before = Bounds(rating, _root);
        var next = Bounds(neighbor, _root);
        var viewport = Bounds(scroll, _root);
        Require(before.Top >= viewport.Top - 1 && before.Bottom <= next.Top + 1 && next.Bottom <= viewport.Bottom + 1
            && next.Left >= viewport.Left - 1 && next.Right <= viewport.Right + 1, "评分或邻行不在可见正文内");
        await TakeAsync("closed", 0, false);
        await OpenAsync("open", 0, null);
        await UnfocusAsync();
        await TakeAsync("reclosed", 0, false);
        await OpenAsync(null, 0, 1);
        await OpenAsync("selected", 1, 0);
        await UnfocusAsync();
        await TakeAsync("returned", 0, false);

        bool Stable(int index) => current() && !dialog.Changed && rating.IsLoaded && rating.IsEnabled
            && rating.SelectedIndex == index && ReferenceEquals(rating.SelectedItem, options[index])
            && dialog.Edit.Basic.OfficialRating == (index == 0 ? "" : "TV-14") && dialog.Edit.Basic.Name == original.Basic.Name
            && ReferenceEquals(neighbor.SelectedItem, adjacent) && !neighbor.IsDropDownOpen && dialog.Edit.CustomRating == ""
            && before.Equals(Bounds(rating, _root)) && next.Equals(Bounds(neighbor, _root));

        async Task UnfocusAsync()
        {
            Require(anchor.Focus(FocusState.Keyboard), "家长评分旁锁定按钮未接收焦点");
            await LayoutAsync(anchor);
            Require(ReferenceEquals(FocusManager.GetFocusedElement(dialog.XamlRoot), anchor), "评分移焦后目标改变");
        }

        async Task TakeAsync(string phase, int index, bool open)
        {
            var key = prefix + phase;
            Require(Stable(index) && rating.IsDropDownOpen == open, key + " 拍摄前评分、草稿或邻行已变化");
            var reading = await CapturePickerSurfaceAsync(key, rating, dialog, neighbor);
            await WritePerformanceEvidenceAsync(key + ".json", reading);
            Require(Stable(index) && rating.IsDropDownOpen == open, key + " 拍摄后评分、草稿或邻行已变化");
        }

        async Task OpenAsync(string? phase, int index, int? change)
        {
            var owner = new ComboBoxAutomationPeer(rating);
            var dropdown = owner.GetPattern(PatternInterface.ExpandCollapse) as IExpandCollapseProvider
                ?? throw new InvalidOperationException("家长评分缺少下拉入口");
            Require(Stable(index) && rating.Focus(FocusState.Keyboard), "家长评分下拉未保持当前值或不可聚焦");
            dropdown.Expand();
            try
            {
                await UntilAsync(() => rating.IsDropDownOpen && options.All(item => item.IsLoaded && item.IsEnabled && item.ActualHeight > 0));
                Require(options.Count(item => item.IsSelected) == 1 && options[index].IsSelected, "家长评分下拉未唯一标出当前位置");
                if (phase is not null) await TakeAsync(phase, index, true);
                if (change is int to)
                {
                    var item = options[to];
                    Require(Stable(index) && rating.IsDropDownOpen && item.IsLoaded && item.IsEnabled
                        && item.XamlRoot == rating.XamlRoot && ReferenceEquals(rating.ContainerFromIndex(to), item),
                        "评分选项在提交前失效");
                    var peer = new ComboBoxItemDataAutomationPeer(item, owner);
                    var selection = peer.GetPattern(PatternInterface.SelectionItem) as ISelectionItemProvider
                        ?? throw new InvalidOperationException("评分项缺少可选择入口");
                    selection.Select();
                    await UntilAsync(() => ReferenceEquals(rating.SelectedItem, item));
                }
            }
            finally
            {
                if (rating.IsDropDownOpen) dropdown.Collapse();
                GC.KeepAlive(owner);
            }
            await UntilAsync(() => !rating.IsDropDownOpen);
            await LayoutAsync(rating);
            Require(Stable(change ?? index) && ReferenceEquals(FocusManager.GetFocusedElement(dialog.XamlRoot), rating),
                "下拉收起后评分、邻行、草稿或焦点未保持");
        }
    }
}
