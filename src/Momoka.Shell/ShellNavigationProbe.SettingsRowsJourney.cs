using System.Diagnostics;
using Microsoft.UI.Windowing;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.MoviePilot;
using Momoka.Services;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Windows.Graphics.Imaging;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    // 实屏诊断会采图、改标题前景色；性能轮不做这些事。两轮共用同一匿名输入和真实开关。
    private Task PerformanceSettingsRowsAsync() => SettingsRowsJourneyAsync(capture: false);
    private Task SettingsRowsFramesAsync() => SettingsRowsJourneyAsync(capture: true);

    private sealed record CarouselJourney(SettingsPage Page, ItemsControl Rows, Border Card, ToggleSwitch Switch,
        TextBlock NextTitle)
    {
        internal SettingsRowsMotion Motion => Page.ConditionalMotionFor(Rows)
            ?? throw new InvalidOperationException("轮播设置缺少从属行动画控制器");

        internal void Verify(SettingsRowsProbeExecution execution, string name, long startQpc, long endQpc,
            List<string> errors, bool interrupted = false)
        {
            if (execution.Validate(startQpc, endQpc, 5, Switch.IsOn, HomeMotion.AnimationsEnabled,
                HomeMotion.IsReduced, interrupted: interrupted) is { } error)
                errors.Add($"{name}：{error}");
        }

        // WinUI 可在失焦、绘制或真实 UIA 客户端查询后作废旧 Peer。每次从仍在场的控件取当前入口。
        internal void Toggle() => ((IToggleProvider)new ToggleSwitchAutomationPeer(Switch)
            .GetPattern(PatternInterface.Toggle)).Toggle();
    }

    private async Task SettingsRowsJourneyAsync(bool capture)
    {
        using var fixture = CreateFixture();
        using var moviePilot = new MoviePilotClient(new RejectNetwork());
        var ui = fixture.Settings.Ui;
        ui.ShowHomeBanner = true;
        ui.CarouselLayout = CarouselLayout.Store;
        ui.CarouselMedia = CarouselMediaType.Series;
        ui.CarouselSource = CarouselSource.Random;
        ui.CarouselCount = 9;
        ui.CarouselSeconds = 11;
        var name = capture ? "motion-rows" : "performance-rows";
        using var preference = UsePerformanceMotion(ui);
        var counter = capture ? new RowSaveCounter(fixture.SettingsService) : null;
        var page = CreateMotionSettingsPage(fixture, moviePilot, CreateProbePaths(name), counter);
        using var mount = MountProbePage(page, restoreWindow: true);
        BeginSettingsFixtureVisit(page);
        await LayoutAtClientSizeAsync(page, 1100, 760);
        await page.ViewModel.ReloadAsync();
        await LayoutSettingsAsync(page, "主页");
        var section = page.ViewModel.Sections.Single(item => item.Category == "主页" && item.Title == "轮播图");
        var rows = Descendants(page).OfType<ItemsControl>().Single(c => ReferenceEquals(c.ItemsSource, section.Rows));
        await WaitForSettingsRowsLoadedAsync(page, rows);
        var card = (Border)VisualTreeHelper.GetParent(rows);
        var nextTitle = Descendants(page).OfType<TextBlock>().Single(t => t.Name == "SettingsSectionTitle" && t.Text == "主页版面");
        var banner = SettingsControl<ToggleSwitch>(rows, "显示主页轮播大图");
        _window!.Activate();
        var peer = new ToggleSwitchAutomationPeer(banner);
        Require(peer.GetName() == "显示主页轮播大图" && banner.Focus(FocusState.Keyboard), "轮播开关缺少名称或无法聚焦");
        var journey = new CarouselJourney(page, rows, card, banner, nextTitle);
        var originalRows = section.Rows.Select(item => item.Label).ToArray();
        Require(originalRows.SequenceEqual(["显示主页轮播大图", "轮播图版式", "轮播图用什么媒体", "轮播图条目来源", "轮播图张数", "封面轮换秒数"]),
            "商店版式轮播的五个从属行与基准不一致");
        var checkpoints = new List<SettingsRowsCheckpoint>();
        ReadState("before-initial-wait");
        await Task.Delay(600);
        var scale = page.XamlRoot.RasterizationScale;
        var refreshHz = _window!.RefreshHz();
        var windows = new List<object>();
        var samples = new List<object>();
        var errors = new List<string>();
        var uiThreadId = Interop.Native.GetCurrentThreadId();
        var initialGap = Gap();
        var initialHeight = card.ActualHeight;
        var initialTitleY = nextTitle.TransformToVisual(_root).TransformPoint(default).Y;
        var animated = HomeMotion.AnimationsEnabled;
        try
        {
            Require(initialTitleY > 0 && initialTitleY + nextTitle.ActualHeight <= _root.ActualHeight,
                $"下方卡片标题超出客户区，无法观测补位：{initialTitleY} + {nextTitle.ActualHeight} / {_root.ActualHeight}");
            AssertState("after-initial-wait", true);
            if (capture)
            {
                await SaveProbeScreenAsync("motion-rows-initial-screen.png");
                var actions = new List<string> { "collapse", "expand", "reverse" };
                if (animated && HomeMotion.IsReduced) actions.Add("reverse-midpoint");
                actions.Add("reopen");
                int? collapsedTop = null;
                foreach (var action in actions)
                {
                    if (action == "reopen")
                    {
                        journey.Toggle();
                        await UntilAsync(() => page.IsContentMotionSettled);
                        await WaitForDiagnosticsFrameAsync();
                        AssertState("before-reopen", false);
                    }
                    var top = await CaptureCarouselRowsAsync(journey, action, windows, samples, errors, collapsedTop);
                    if (action == "collapse") collapsedTop = top;
                    await SaveProbeScreenAsync($"motion-rows-{action}-screen.png");
                    AssertState(action, action != "collapse");
                }
                try
                {
                    await CheckCarouselEarlyInputAsync(journey);
                    AssertState("early-input", true);
                }
                catch (InvalidOperationException error) { errors.Add("首帧撤回：" + error.Message); }
                try { await CheckCarouselOrderFocusAsync(journey); }
                catch (InvalidOperationException error) { errors.Add("排序表焦点：" + error.Message); }
                try { await CheckCarouselChildFocusAsync(journey, errors); }
                catch (InvalidOperationException error) { errors.Add("从属行焦点：" + error.Message); }
                // 所有采屏和焦点检查结束后再切分类，离场副本检查不进入性能轮。
                try { await CheckRowCopiesAsync(journey, section, fixture, counter!); }
                catch (InvalidOperationException) { errors.Add("设置行副本隔离未通过，见 settings-row-copies.json"); }
            }
            else
            {
                using var process = Process.GetCurrentProcess();
                using var thread = process.Threads.Cast<ProcessThread>().Single(t => t.Id == uiThreadId);
                for (var index = 0; index <= 24; index++)
                {
                    var phase = index == 0 ? "cold" : index <= 4 ? $"warmup-{index:00}" : $"measured-{index - 4:00}";
                    var expand = !banner.IsOn;
                    var action = phase + (expand ? "-expand" : "-collapse");
                    await MeasureCarouselRowsAsync(journey, action, process, thread, windows, samples, errors);
                    AssertState(action, expand);
                    // 让原生开关余下的过渡在下一次输入前结束。间隔不计入 QPC 窗口。
                    await Task.Delay(250);
                }
            }
            Require(errors.Count == 0, string.Join("；", errors));
        }
        catch (InvalidOperationException error)
        {
            if (errors.Count == 0) errors.Add(error.Message);
            throw;
        }
        finally
        {
            await WritePerformanceEvidenceAsync(name + ".json", new
            {
                processId = Environment.ProcessId,
                frequency = Stopwatch.Frequency,
                uiThreadId,
                windows,
                theme = _options.Theme ?? "midnight",
                clientWidthDip = 1100,
                clientHeightDip = 760,
                page.ActualWidth,
                page.ActualHeight,
                rasterizationScale = scale,
                refreshHz,
                budgetMs = refreshHz > 0 ? 1000 / refreshHz : (double?)null,
                animated,
                motionPolicy = ReadPerformanceMotion(ui),
                motionImplementation = PerformanceMotionImplementation,
                input = "ToggleSwitchAutomationPeer.Toggle / 主页 / 轮播图 / 商店版式 / 5 行",
                originalRows,
                checkpoints,
                initialHeight,
                initialTitleY,
                initialGap,
                capture,
                scope = capture ? "实际客户区裁切，主页版面标题标绿，QPC 记采集起点"
                    : "冷=首次开关，预热4次，计时20次。Rendering 是 UI 回调，不等于呈现。LayoutUpdated 是通知，不等于测量次数。CPU 与分配含观测开销。",
                realUserSettings = false,
                realNetwork = false,
                playback = fixture.Actions.Plays != 0,
                samples,
                errors
            });
        }

        double Gap() => nextTitle.TransformToVisual(card).TransformPoint(default).Y - card.ActualHeight;

        SettingsRowsCheckpoint ReadState(string step)
        {
            var matches = Descendants(rows).OfType<ToggleSwitch>()
                .Where(control => AutomationProperties.GetName(control) == originalRows[0]).ToArray();
            var root = page.XamlRoot;
            var focus = root is null ? null : FocusManager.GetFocusedElement(root);
            var state = new SettingsRowsCheckpoint(step, Stopwatch.GetTimestamp(), section.Rows.Select(item => item.Label).ToArray(),
                matches.Length, matches.Length == 1 && ReferenceEquals(matches[0], banner), banner.IsLoaded,
                root is not null && banner.XamlRoot == root, focus?.GetType().Name, ReferenceEquals(focus, banner),
                banner.FocusState.ToString(), Interop.Native.GetForegroundWindow() == _window!.Handle);
            checkpoints.Add(state);
            return state;
        }

        void AssertState(string step, bool expanded)
        {
            var state = ReadState(step);
            if (state.Validate(originalRows, expanded) is { } error)
                throw new InvalidOperationException($"{step}：{error}，焦点 {state.FocusType ?? "无"} / {state.FocusState}");
            AssertSettingsSettled(page);
            Require(ui.ShowHomeBanner == expanded && banner.IsOn == expanded
                && ui.CarouselLayout == CarouselLayout.Store && ui.CarouselMedia == CarouselMediaType.Series
                && ui.CarouselSource == CarouselSource.Random && ui.CarouselCount == 9 && ui.CarouselSeconds == 11,
                "开关结果错误或隐藏导致偏好丢失");
            var controls = Descendants(rows).OfType<Control>().Select(AutomationProperties.GetName).ToArray();
            Require(originalRows.Skip(1).All(label => controls.Contains(label) == expanded), "从属控件未完成收起或展开");
            Require(double.IsNaN(card.Height) && card.Clip is null && Math.Abs(Gap() - initialGap) <= 1
                && (expanded ? Math.Abs(card.ActualHeight - initialHeight) <= 1 : card.ActualHeight < initialHeight - 1),
                "卡片没有恢复自适应高度、裁剪或相邻间距");
            Require(HomeMotion.AnimationsEnabled == animated && fixture.Actions.Plays == 0, "开关改变了动效偏好或发生起播");
        }
    }

    // 翻译凭据只用于建出真实模板，任何读写请求都会阻断本组取证。
    private sealed class RejectRowSecrets : ISecretProtector
    {
        public string Protect(string plainText) => throw new InvalidOperationException("设置行检查禁止保存密钥");
        public string Unprotect(string cipherText) => throw new InvalidOperationException("设置行检查禁止读取密钥");
    }

    // 仅装在匿名实屏夹具的服务边界。同步写、延迟写分别计数，实际保存仍由原服务执行。
    private sealed class RowSaveCounter(ISettingsService inner) : ISettingsService
    {
        internal int TrySaveCalls { get; private set; }
        internal int OtherSaves { get; private set; }
        public bool TrySave() { TrySaveCalls++; return inner.TrySave(); }
        public void Save() { OtherSaves++; inner.Save(); }
        public void SaveDeferred() { OtherSaves++; inner.SaveDeferred(); }
        public Task<bool> FlushAsync() => inner.FlushAsync();
        public bool HasUnsavedChanges => inner.HasUnsavedChanges;
        public event EventHandler? SaveStateChanged
        {
            add => inner.SaveStateChanged += value;
            remove => inner.SaveStateChanged -= value;
        }
        public AppSettings Settings => inner.Settings;
        public ServerProfile ResolveServer(string url) => inner.ResolveServer(url);
        public AccountProfile ResolveAccount(ServerProfile server, string username) => inner.ResolveAccount(server, username);
        public void ExportPreferences(string path) => inner.ExportPreferences(path);
        public AppSettings ReadBackup(string path) => inner.ReadBackup(path);
    }

    private async Task CheckRowCopiesAsync(CarouselJourney journey, SettingSection section, Fixture fixture, RowSaveCounter saves)
    {
        var page = journey.Page;
        var ui = fixture.Settings.Ui;
        var motion = journey.Motion;
        var full = HomeMotion.DecorativeAnimationsEnabled;
        var stage = "collapse";
        var writes = new List<object>();
        var challenge = new RowCopyChallenge();
        var changedOriginal = false;
        var observedFrames = 0;
        var unsafeCopy = false;
        var carouselCopies = 0;
        var sharedRows = 0;
        var translationCopies = 0;
        var preparedTranslation = false;
        var templates = new List<object>();
        var failures = new List<object>();
        var carouselPassed = false;
        var translationPassed = false;
        var before = 0;
        var other = saves.OtherSaves;
        var writesAtToggle = 0;
        try
        {
            // 旧版可能在第一组即复用真实行。两组各自留证，任一组未完成都必须报错。
            carouselPassed = await InspectAsync(CheckCarouselAsync);
            translationPassed = await InspectAsync(CheckTranslationAsync);
        }
        finally
        {
            await WritePerformanceEvidenceAsync("settings-row-copies.json", new
            {
                processId = Environment.ProcessId,
                stage,
                full,
                writesAtToggle,
                challenged = challenge.Completed,
                challenge,
                changedOriginal,
                writes,
                observedFrames,
                unsafeCopy,
                carouselCopies,
                sharedRows,
                translationCopies,
                preparedTranslation,
                templates,
                carouselPassed,
                translationPassed,
                failures
            });
        }
        Require(carouselPassed && translationPassed, "设置行副本隔离未通过，见 settings-row-copies.json");

        async Task<bool> InspectAsync(Func<Task> check)
        {
            try { await check(); return true; }
            catch (OperationCanceledException canceled)
            {
                throw new OperationCanceledException("设置行副本检查已取消", canceled.CancellationToken);
            }
            catch (Exception error)
            {
                // 控件异常信息可能含有绑定值，只记受阻的步骤与异常类别。
                failures.Add(new { stage, challenge.Step, timeout = error is TimeoutException, error.HResult });
                return false;
            }
        }

        async Task CheckCarouselAsync()
        {
            journey.Switch.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
            await LayoutSettingsAsync(page);
            Require(journey.Switch.IsOn && journey.Switch.Focus(FocusState.Keyboard), "轮播开关未就绪");
            var original = section.Rows.Skip(1).ToArray();
            Require(original.OfType<SettingChoiceRow>().Count() == 3 && original.OfType<SettingNumberRow>().Count() == 2,
                "轮播从属行未齐备");
            before = saves.TrySaveCalls;
            journey.Toggle();
            writesAtToggle = saves.TrySaveCalls - before;
            Require(writesAtToggle == 1 && saves.OtherSaves == other, "轮播收起时发生额外保存");
            Require(!journey.Switch.IsOn && !ui.ShowHomeBanner && section.Rows.Count == 1, "轮播从属行未收起");
            if (full)
            {
                challenge.Step = "begin";
                await UntilAsync(() => motion.LastBeganAt != 0 || !motion.IsAnimating);
                carouselCopies = motion.LastGhostCount;
                var canvas = Get<Canvas?>(motion, "_ghostRows");
                sharedRows = canvas?.Children.OfType<ContentPresenter>().Count(copy => original.Any(row => ReferenceEquals(copy.Content, row))) ?? 0;
                challenge.Step = "prepare";
                Require(sharedRows == 0 && motion.IsAnimating && carouselCopies == 5
                    && motion.LastCopyPreparation.Within(motion.LastLayoutAt, motion.LastBeganAt), "未捕获轮播行淡出副本");
                foreach (var row in original) row.PropertyChanged += Changed;
                try
                {
                    ExerciseRowCopies(motion, original, challenge);
                    challenge.Step = "settle";
                    await SettleAsync();
                }
                finally { foreach (var row in original) row.PropertyChanged -= Changed; }
            }
            else await SettleAsync();
            challenge.Step = "saved";
            CheckWrite();
            challenge.Step = "released";
            Require(!changedOriginal && (full ? challenge.Choices == 3 && challenge.Numbers == 2 : challenge.Completed == 0)
                && Unchanged() && motion.LastGhostCount == challenge.Completed && CopiesGone(motion), "副本编辑改变了原行或轮播偏好，或副本未释放");

            stage = "expand";
            challenge.Step = "restore";
            before = saves.TrySaveCalls;
            journey.Toggle();
            await SettleAsync();
            CheckWrite();
            Require(journey.Switch.IsOn && ui.ShowHomeBanner && section.Rows.Count == 6 && Unchanged()
                && CopiesGone(motion), "轮播展开后偏好或副本状态异常");
        }

        async Task CheckTranslationAsync()
        {
            stage = "enable";
            challenge.Step = "translation";
            await LayoutSettingsAsync(page, "字幕");
            var enable = SettingsControl<ToggleSwitch>(page, "启用实时字幕翻译");
            enable.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = .2 });
            await LayoutSettingsAsync(page);
            Require(!enable.IsOn && enable.Focus(FocusState.Keyboard), "匿名翻译开关未就绪");
            before = saves.TrySaveCalls;
            ((IToggleProvider)new ToggleSwitchAutomationPeer(enable).GetPattern(PatternInterface.Toggle)).Toggle();
            await SettleAsync();
            CheckWrite();
            var service = page.ViewModel.Sections.Single(card => card.Category == "字幕" && card.Title == "服务与密钥");
            var rows = Descendants(page).OfType<ItemsControl>().Single(item => ReferenceEquals(item.ItemsSource, service.Rows));
            await WaitForSettingsRowsLoadedAsync(page, rows);
            var provider = SettingsControl<ComboBox>(rows, "翻译服务");
            provider.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = .1 });
            await LayoutSettingsAsync(page);
            var providerMotion = page.ConditionalMotionFor(rows) ?? throw new InvalidOperationException("服务卡缺少行动画");
            var removed = SensitiveRows(1);
            Require(fixture.Settings.SubtitleTranslation.Provider == SubtitleTranslationProvider.Google, "匿名服务初始选择不符");

            stage = "switch";
            before = saves.TrySaveCalls;
            var start = Stopwatch.GetTimestamp();
            CompositionTarget.Rendering += Observe;
            try
            {
                await ChooseAnimationProbeItemAsync(provider, "微软 · Microsoft Translator");
                await SettleAsync();
            }
            finally
            {
                CompositionTarget.Rendering -= Observe;
                translationCopies = providerMotion.LastGhostCount;
                preparedTranslation = providerMotion.LastCopyPreparation != default;
            }
            CheckWrite();
            var added = SensitiveRows(2);
            Require(fixture.Settings.SubtitleTranslation.Provider == SubtitleTranslationProvider.Microsoft
                && removed.All(row => !service.Rows.Contains(row)) && ReferenceEquals(provider, SettingsControl<ComboBox>(rows, "翻译服务")),
                "翻译服务切换没有替换预期行");
            Require(!unsafeCopy && CopiesGone(providerMotion) && providerMotion.LastGhostCount == 0
                && providerMotion.LastCopyPreparation == default && providerMotion.LastFallbackReason is null
                && (!HomeMotion.AnimationsEnabled || (observedFrames > 0 && providerMotion.LastQueuedAt >= start
                    && providerMotion.LastBeganAt >= providerMotion.LastQueuedAt && providerMotion.LastEndedAt >= providerMotion.LastBeganAt
                    && providerMotion.LastOpacityCount == added.Length)), "翻译服务离场行产生副本或未观测到替换动画");
            Require(fixture.Actions.Plays == 0, "匿名设置触发播放");

            void Observe(object? sender, object args)
            {
                if (providerMotion.LastQueuedAt < start) return;
                if (providerMotion.IsAnimating) observedFrames++;
                unsafeCopy |= !CopiesGone(providerMotion) || providerMotion.LastGhostCount != 0;
            }

            // 只确认模板类型、命令是否绑定。不读取文本和密码，不执行按钮命令，不截图。
            SettingRow[] SensitiveRows(int expectedText)
            {
                var targets = service.Rows.Where(row => row is SettingSecretRow or SettingTextRow).ToArray();
                var controls = Descendants(rows).OfType<Control>().Where(control => control.IsLoaded).ToArray();
                var inputs = controls.OfType<TextBox>().Count(control => control.Name == "SettingTextInput");
                var secrets = controls.OfType<PasswordBox>().Count(control => control.Name == "SecretInput");
                var saveCommands = controls.OfType<Button>().Count(button => button.Name == "SaveSecret" && button.Command is not null);
                var clearCommands = controls.OfType<Button>().Count(button => button.Name == "ClearSecret" && button.Command is not null);
                templates.Add(new { stage, inputs, secrets, saveCommands, clearCommands });
                Require(targets.OfType<SettingSecretRow>().Count() == 1 && targets.OfType<SettingTextRow>().Count() == expectedText
                    && inputs == expectedText && secrets == 1 && saveCommands == 1 && clearCommands == 1,
                    "翻译服务的编辑模板或命令未实装");
                return targets;
            }
        }

        void CheckWrite()
        {
            var attempts = saves.TrySaveCalls - before;
            var extras = saves.OtherSaves - other;
            writes.Add(new { stage, attempts, extras });
            Require(attempts == 1 && extras == 0 && !saves.HasUnsavedChanges, "一次操作没有恰好保存一次");
        }

        async Task SettleAsync()
        {
            await LayoutSettingsAsync(page);
            await WaitForDiagnosticsFrameAsync();
            AssertSettingsSettled(page);
        }
        void Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (args.PropertyName is nameof(SettingChoiceRow.Selected) or nameof(SettingNumberRow.Value)) changedOriginal = true;
        }
        bool Unchanged() => ui.CarouselLayout == CarouselLayout.Store && ui.CarouselMedia == CarouselMediaType.Series
            && ui.CarouselSource == CarouselSource.Random && ui.CarouselCount == 9 && ui.CarouselSeconds == 11;
        static bool CopiesGone(SettingsRowsMotion owner) => Get<Canvas?>(owner, "_ghostRows") is null && Get<Popup?>(owner, "_ghost") is null;
    }

    private sealed class RowCopyChallenge
    {
        public string Step { get; set; } = "toggle";
        public int Choices { get; set; }
        public int Numbers { get; set; }
        public int Notifications { get; set; }
        public int Completed => Choices + Numbers;
    }

    // 仅向已确认脱离原对象的不可交互模板注入迟到的控件通知。任何一路都会走真实双向绑定。
    private static void ExerciseRowCopies(SettingsRowsMotion motion, SettingRow[] original, RowCopyChallenge challenge)
    {
        challenge.Step = "canvas";
        var canvas = Get<Canvas?>(motion, "_ghostRows") ?? throw new InvalidOperationException("没有捕获到离场模板");
        Require(Get<Popup?>(motion, "_ghost") is { IsOpen: true } popup && ReferenceEquals(popup.Child, canvas)
            && !canvas.IsHitTestVisible && !canvas.IsTabStop && canvas.Children.Count == original.Length, "离场模板仍能接收交互");
        foreach (var row in original)
        {
            challenge.Step = "presenter";
            var presenter = canvas.Children.OfType<ContentPresenter>().Single(item => item.Content is SettingRow candidate && candidate.Label == row.Label);
            Require(!ReferenceEquals(presenter.Content, row), "离场模板仍绑定原行");
            if (row is SettingChoiceRow choice && presenter.Content is SettingChoiceRow snapshot)
            {
                challenge.Step = "choice-template";
                var combo = Descendants(presenter).OfType<ComboBox>().Single();
                Require(combo.IsLoaded, "离场下拉未加载");
                challenge.Step = "choice-passive";
                Require(!combo.IsHitTestVisible && !combo.IsTabStop, "离场下拉仍可交互");
                challenge.Step = "choice-items";
                Require(combo.Items.Count == 1, "离场下拉未只保留当前项");
                challenge.Step = "choice-snapshot";
                Require(snapshot.Selected is { } selected && selected.Label == choice.Selected?.Label
                    && !choice.Choices.Contains(selected), "离场下拉仍引用原选项或值不符");
                challenge.Step = "choice-binding";
                Require(ReferenceEquals(combo.SelectedItem, snapshot.Selected), "离场下拉未选中副本");
                challenge.Step = "choice-clear";
                Mutate(combo, Selector.SelectedIndexProperty, () => combo.SelectedIndex = -1);
                challenge.Step = "choice-empty";
                Require(combo.SelectedIndex == -1 && combo.SelectedItem is null && combo.Items.Count == 1, "离场下拉没有清空选择");
                challenge.Step = "choice-reselect";
                Mutate(combo, Selector.SelectedIndexProperty, () => combo.SelectedIndex = 0);
                challenge.Step = "choice-restored";
                Require(combo.SelectedIndex == 0 && ReferenceEquals(combo.SelectedItem, snapshot.Selected), "离场下拉重选后显示值不符");
                challenge.Choices++;
            }
            else if (row is SettingNumberRow number && presenter.Content is SettingNumberRow copy)
            {
                challenge.Step = "number-template";
                var box = Descendants(presenter).OfType<NumberBox>().Single();
                Require(box.IsLoaded, "离场数字框未加载");
                challenge.Step = "number-passive";
                Require(!box.IsHitTestVisible && !box.IsTabStop && copy.ResetSize is null, "离场数字框仍可交互");
                challenge.Step = "number-binding";
                Require(box.Value == number.Value && box.Minimum < box.Maximum, "离场数字框未绑定副本");
                challenge.Step = "number-notify";
                Mutate(box, NumberBox.ValueProperty, () => box.Value = box.Value == box.Minimum ? box.Maximum : box.Minimum);
                challenge.Numbers++;
            }
            else throw new InvalidOperationException("出现未授权的轮播副本类型");
        }

        void Mutate(Control control, DependencyProperty property, Action change)
        {
            var before = challenge.Notifications;
            var token = control.RegisterPropertyChangedCallback(property, (_, _) => challenge.Notifications++);
            try { change(); }
            finally { control.UnregisterPropertyChangedCallback(property, token); }
            challenge.Step = "notification";
            Require(challenge.Notifications > before, "未触发离场子控件的属性通知");
        }
    }

    // 采屏与性能轮之外，直接在同一调用栈、首个 Rendering 回调各撤回一次。
    // 两次都重新走原开关。首个可操作回调不等于合成器已呈现，也不能用作性能结论。
    private async Task CheckCarouselEarlyInputAsync(CarouselJourney journey)
    {
        var banner = journey.Switch;
        var motion = journey.Motion;
        var track = PanelPart<Microsoft.UI.Xaml.Shapes.Rectangle>(banner, "OuterBorder");
        var point = track.TransformToVisual(null).TransformPoint(new(track.ActualWidth / 2, track.ActualHeight / 2));
        var attempts = new List<object>();
        var animated = HomeMotion.AnimationsEnabled;
        var full = animated && !HomeMotion.IsReduced;
        var passed = true;
        foreach (var firstRendering in new[] { false, true })
        {
            Require(banner.IsOn && Focused() && Hit(), "提前撤回前开关未就绪");
            var ready = Pending<bool>();
            var start = Stopwatch.GetTimestamp();
            journey.Toggle();
            var returned = Stopwatch.GetTimestamp();
            var removed = !banner.IsOn && journey.Rows.Items.Count == 1;
            SettingsRowsProbeExecution? before = null;
            long callback = 0, reverse = 0, restored = 0;
            bool hit = false, focused = false, applied = false, running = false;
            var watching = firstRendering;
            if (firstRendering)
            {
                CompositionTarget.Rendering += OnFrame;
                try { await ready.Task.WaitAsync(TimeSpan.FromSeconds(2)); }
                catch (TimeoutException error) { throw new InvalidOperationException("没有收到首帧回调", error); }
                finally { watching = false; CompositionTarget.Rendering -= OnFrame; }
            }
            else Reverse();
            await LayoutSettingsAsync(journey.Page);
            var settled = SettingsRowsProbeExecution.Read(motion);
            await Task.Delay(SettingsRowsMotion.DurationMs);
            await WaitForDiagnosticsFrameAsync();
            var checkedAt = Stopwatch.GetTimestamp();
            var final = SettingsRowsProbeExecution.Read(motion);
            var stable = banner.IsOn && Focused() && Hit() && journey.Rows.Items.Count == 6
                && journey.Page.IsContentMotionSettled && double.IsNaN(journey.Card.Height) && journey.Card.Clip is null
                && final == settled && final.LastFallbackReason is null;
            var prepared = firstRendering && full;
            var early = before is not null && running == animated && (animated, firstRendering, full) switch
            {
                (false, _, _) => before.Validate(start, reverse, 5, false, false, false) is null,
                (true, true, false) => start <= before.LastQueuedAt && before.LastQueuedAt <= reverse && before.LastFallbackReason is null,
                _ => before.IsWaitingForStart(start, reverse, prepared ? 5 : 0) && final.LastBeganAt == 0
            };
            var valid = removed && hit && focused && applied && stable && early;
            passed &= valid;
            attempts.Add(new
            {
                firstRendering,
                start,
                returned,
                callback,
                reverse,
                restored,
                checkedAt,
                removed,
                hit,
                focused,
                running,
                applied,
                prepared,
                early,
                stable,
                before,
                settled,
                final,
                valid
            });

            void OnFrame(object? sender, object args)
            {
                if (!watching || callback != 0) return;
                try { Reverse(); ready.TrySetResult(true); }
                catch (Exception error) { ready.TrySetException(error); }
            }
            void Reverse()
            {
                callback = Stopwatch.GetTimestamp();
                hit = Hit();
                focused = Focused();
                running = motion.IsAnimating;
                before = SettingsRowsProbeExecution.Read(motion);
                reverse = Stopwatch.GetTimestamp();
                journey.Toggle();
                restored = Stopwatch.GetTimestamp();
                applied = banner.IsOn && journey.Rows.Items.Count == 6;
            }
        }
        await WritePerformanceEvidenceAsync("settings-early-input.json", new
        {
            processId = Environment.ProcessId,
            frequency = Stopwatch.Frequency,
            animated,
            full,
            attempts
        });
        Require(passed, "开关没有在同轮输入或首个绘制回调响应撤回，或迟到回调覆盖了结果");

        bool Focused() => ReferenceEquals(FocusManager.GetFocusedElement(journey.Page.XamlRoot), banner);
        bool Hit() => HitsCarouselSwitch(banner, point);
    }

    private bool HitsCarouselSwitch(ToggleSwitch banner, Windows.Foundation.Point point)
    {
        for (DependencyObject? node = VisualTreeHelper.FindElementsInHostCoordinates(point, _root).FirstOrDefault();
             node is not null; node = VisualTreeHelper.GetParent(node))
            if (ReferenceEquals(node, banner)) return banner.IsEnabled;
        return false;
    }

    // 独立于补位采屏。让焦点真正进入即将隐藏的下拉框，再从上级的无障碍入口收起。
    private async Task CheckCarouselChildFocusAsync(CarouselJourney journey, List<string> errors)
    {
        var page = journey.Page;
        var banner = journey.Switch;
        var child = SettingsControl<ComboBox>(journey.Rows, "轮播图版式");
        child.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = .35, AnimationDesired = false });
        await LayoutSettingsAsync(page);
        Require(banner.IsOn && child.IsLoaded && child.Focus(FocusState.Keyboard), "无法把键盘焦点移入轮播图版式");
        await WaitForDiagnosticsFrameAsync();
        Require(ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), child), "收起前焦点不在下拉框");
        var beforeShot = await CaptureCarouselFocusAsync(journey, child, "before");
        var frames = new List<object>();
        var retained = true;
        CompositionTarget.Rendering += Observe;
        try
        {
            journey.Toggle();
            await LayoutSettingsAsync(page);
            await WaitForDiagnosticsFrameAsync();
        }
        finally { CompositionTarget.Rendering -= Observe; }
        var hidden = !banner.IsOn && !child.IsLoaded && !Descendants(journey.Rows).OfType<ComboBox>().Any();
        var parent = ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), banner);
        var hiddenShot = await CaptureCarouselFocusAsync(journey, banner, "hidden");
        journey.Toggle();
        await LayoutSettingsAsync(page);
        var current = SettingsControl<ComboBox>(journey.Rows, "轮播图版式");
        var restored = banner.IsOn && ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), banner)
            && FocusManager.TryMoveFocus(FocusNavigationDirection.Next, new FindNextElementOptions { SearchRoot = page.XamlRoot.Content });
        await WaitForDiagnosticsFrameAsync();
        var next = ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), current);
        var restoredShot = await CaptureCarouselFocusAsync(journey, current, "restored");
        await WritePerformanceEvidenceAsync("settings-child-focus.json", new
        {
            processId = Environment.ProcessId,
            hidden,
            parent,
            restored,
            next,
            retained,
            frames,
            beforeShot,
            hiddenShot,
            restoredShot
        });
        Require(hidden && parent && retained && frames.Count > 0, "收起时焦点没有回到上级，或仍有隐藏控件");
        Require(restored && next, "恢复后上级没有保留焦点，或 Next 未进入新下拉框");
        if (!beforeShot.Before.Matches(beforeShot.After, "host", "target")
            || !hiddenShot.Before.Matches(hiddenShot.After, "host", "target"))
            errors.Add("焦点框：收起前或收起后拍屏时失去主屏前台或目标焦点");
        try { await CheckCarouselFocusRingAsync(journey, current, restoredShot); }
        catch (InvalidOperationException error) { errors.Add("焦点框：" + error.Message); }

        void Observe(object? sender, object args)
        {
            if (banner.IsOn) return;
            var focus = FocusManager.GetFocusedElement(page.XamlRoot);
            var onParent = ReferenceEquals(focus, banner);
            retained &= onParent;
            frames.Add(new
            {
                qpc = Stopwatch.GetTimestamp(),
                onParent,
                onChild = ReferenceEquals(focus, child),
                childLoaded = child.IsLoaded,
                type = focus?.GetType().Name
            });
        }
    }

    private SettingsFocusInput ReadCarouselInput(Control target, nint witness = 0)
    {
        var window = _window!;
        var source = Get<Microsoft.UI.Xaml.Hosting.DesktopWindowXamlSource>(window, "_source");
        var info = new Interop.GuiThreadInfo { Size = System.Runtime.InteropServices.Marshal.SizeOf<Interop.GuiThreadInfo>() };
        var ok = Interop.Native.GetGUIThreadInfo(Interop.Native.GetCurrentThreadId(), ref info);
        return new(Role(info.ActiveWindow), Role(info.FocusWindow), source.HasFocus, target.UseSystemFocusVisuals);

        string Role(nint hwnd) => ok
            ? SettingsFocusInput.Role(hwnd, window.Handle, window.IslandHandle, witness, Interop.Native.IsChild) : "unavailable";
    }

    private sealed record CarouselFocusShot(string File, long Start, long End, SettingsFocusReading Before, SettingsFocusReading After);

    // 正式采屏会置顶并等待 300 ms。前后都读 HWND 与控件，中间切出又切回也不能算稳定。
    private async Task<CarouselFocusShot> CaptureCarouselFocusAsync(CarouselJourney journey, Control target, string stage,
        nint witness = 0)
    {
        var window = _window!;
        var file = $"settings-child-focus-{stage}-screen.png";
        var activations = 0;
        window.FocusChanged += Changed;
        try
        {
            var start = Stopwatch.GetTimestamp();
            var before = ReadCarouselFocus(journey, target, witness, activations);
            await SaveProbeScreenAsync(file);
            var after = ReadCarouselFocus(journey, target, witness, activations);
            return new(file, start, Stopwatch.GetTimestamp(), before, after);
        }
        finally { window.FocusChanged -= Changed; }

        void Changed(bool active) => activations++;
    }

    private SettingsFocusReading ReadCarouselFocus(CarouselJourney journey, Control target, nint witness, int activations)
    {
        var window = _window!;
        var root = journey.Page.XamlRoot;
        var focus = FocusManager.GetFocusedElement(root);
        var owner = ReferenceEquals(focus, target) ? "target" : ReferenceEquals(focus, journey.Switch) ? "banner" : "other";
        var front = Interop.Native.GetForegroundWindow();
        var foreground = front == window.Handle ? "host" : witness != 0 && front == witness ? "witness" : "other";
        var display = DisplayArea.GetFromWindowId(Microsoft.UI.Win32Interop.GetWindowIdFromWindow(window.Handle),
            DisplayAreaFallback.Nearest);
        var scale = root.RasterizationScale;
        var loaded = target.IsLoaded && target.XamlRoot == root && target.IsEnabled && target.Visibility == Visibility.Visible;
        var rect = loaded ? Bounds(target, _root) : default;
        var bounds = new SettingsFocusBounds(Pixel(rect.Left), Pixel(rect.Top), Pixel(rect.Right), Pixel(rect.Bottom), scale);
        return new(bounds, foreground, window.BackdropState, display.IsPrimary, loaded, owner, target.FocusState.ToString(), activations)
        {
            Input = ReadCarouselInput(target, witness)
        };

        int Pixel(double value) => (int)Math.Round(value * scale);
    }

    // 原始 Next 图先封存，再在同一控件上取失焦、显式键盘、切出和切回对照。
    // 切回不调用 Focus；WinUI 是否保留活动窗口的焦点提示必须由屏幕验证。
    private async Task CheckCarouselFocusRingAsync(CarouselJourney journey, ComboBox current, CarouselFocusShot restored)
    {
        var window = _window!;
        var inactiveSettling = new List<object>();
        var shots = new List<CarouselFocusShot> { restored };
        var transitions = new List<bool>();
        var results = new List<object>();
        var focusEvents = new List<object>();
        var activationSamples = new List<object>();
        var settling = new List<object>();
        var witnessHidden = false;
        var mouseActivation = false;
        var topMost = window.TopMost;
        try
        {
            Require(!DualScreenProbe.IsPaired && restored.Before.Primary, "焦点框对照须独占主屏");
            window.TopMost = true;
            if (Interop.Native.GetForegroundWindow() != window.Handle) window.Activate();
            await WaitForDiagnosticsFrameAsync();
            Require(journey.Switch.Focus(FocusState.Keyboard), "无法让下拉框失焦");
            var idle = await ShotAsync("unfocused");
            var baseline = await ReadAsync(idle);
            var baselineValid = idle.Before.Matches(idle.After, "host", "banner") && idle.Before.FocusState == "Unfocused";
            var reference = new SettingsBackdropFrame(SettingsBackdropSample.Read(baseline.Pixels, baseline.Width, baseline.Height),
                true, idle.Before.Backdrop);
            // 在任何显式再聚焦之前独立记录 Next 原图。即使后面的窗口切换失败也保留此结论。
            var valid = await CompareAsync(restored, navigation: true);
            Require(current.Focus(FocusState.Keyboard), "下拉框不能接收显式键盘焦点");
            var keyboard = await ShotAsync("keyboard");
            valid &= await CompareAsync(keyboard, navigation: false);
            var stand = new Window { Content = new Grid(), Title = "Momoka 焦点切换对照" };
            _shortcutProbeWindows.Add(stand);
            var handle = Microsoft.UI.Win32Interop.GetWindowFromWindowId(stand.AppWindow.Id);
            void OnActivation(bool active)
            {
                transitions.Add(active);
                RecordActivation(active ? "activating" : "deactivating");
            }
            void RecordActivation(string stage)
            {
                var qpc = Stopwatch.GetTimestamp();
                try
                {
                    var info = new Interop.GuiThreadInfo { Size = System.Runtime.InteropServices.Marshal.SizeOf<Interop.GuiThreadInfo>() };
                    var available = Interop.Native.GetGUIThreadInfo(Interop.Native.GetCurrentThreadId(), ref info);
                    activationSamples.Add(new
                    {
                        qpc,
                        stage,
                        window.IslandFocusDecision,
                        window.IslandNativeFocusDecision,
                        input = ReadCarouselInput(current, handle),
                        available,
                        info.Flags,
                        captured = info.CaptureWindow != 0,
                        caret = info.CaretWindow != 0,
                        menu = info.MenuOwnerWindow != 0,
                        moving = info.MoveSizeWindow != 0,
                        directIsland = info.FocusWindow == window.IslandHandle,
                        insideIsland = Interop.Native.IsChild(window.IslandHandle, info.FocusWindow),
                        islandInHost = Interop.Native.IsChild(window.Handle, window.IslandHandle),
                        hostVisible = Interop.Native.IsWindowVisible(window.Handle),
                        hostEnabled = Interop.Native.IsWindowEnabled(window.Handle),
                        islandVisible = Interop.Native.IsWindowVisible(window.IslandHandle),
                        islandEnabled = Interop.Native.IsWindowEnabled(window.IslandHandle),
                        inputVisible = info.FocusWindow != 0 && Interop.Native.IsWindowVisible(info.FocusWindow),
                        inputEnabled = info.FocusWindow != 0 && Interop.Native.IsWindowEnabled(info.FocusWindow),
                        site = ProbeHostState(current),
                        islandFocused = Microsoft.UI.Input.InputFocusController.GetForIsland(current.XamlRoot.ContentIsland)?.HasFocus,
                        foreground = Interop.Native.GetForegroundWindow() == window.Handle,
                        state = current.FocusState.ToString(),
                        focused = ReferenceEquals(FocusManager.GetFocusedElement(journey.Page.XamlRoot), current),
                        current.IsLoaded,
                        current.IsEnabled,
                        current.IsEditable,
                        blockingPopup = VisualTreeHelper.GetOpenPopupsForXamlRoot(journey.Page.XamlRoot)
                            .Any(p => p.IsOpen && p.IsHitTestVisible && p.Child is not ToolTip)
                    });
                }
                catch (Exception error) { activationSamples.Add(new { qpc, stage, code = error.HResult }); }
            }
            window.FocusChanged += OnActivation;
            current.GettingFocus += OnGettingFocus;
            try
            {
                Require(handle != 0 && handle != window.Handle, "找不到焦点对照窗口");
                Require(Interop.Native.GetWindowRect(window.Handle, out var rect), "量不到焦点宿主窗口");
                stand.AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(rect.Left, rect.Top, 240, 120));
                stand.Activate();
                await UntilAsync(() => Interop.Native.IsWindowVisible(handle) && Interop.Native.GetForegroundWindow() == handle);
                // 失活通知先于云母落定。对照窗已经接键，且真实底材稳定后才取图。
                var inactiveReference = await WaitForInactiveBackdropAsync(handle, keyboard.Before.Bounds);
                var inactive = await ShotAsync("inactive", handle);
                window.Activate();
                RecordActivation("returned");
                await UntilAsync(() => Interop.Native.GetForegroundWindow() == window.Handle);
                // 激活通知可能先于云母绘制。只观察真实屏幕和当前焦点，禁止在切回后再次调用 Focus。
                await WaitForBackdropAsync(reference);
                var returned = await ShotAsync("reactivated");
                var screen = await ReadAsync(inactive);
                var background = new SettingsBackdropFrame(SettingsBackdropSample.Read(screen.Pixels, screen.Width, screen.Height),
                    inactive.Before.Foreground == "host", inactive.Before.Backdrop);
                valid &= inactive.Before.Inactive(inactive.After, keyboard.Before.Bounds) && background.Matches(inactiveReference)
                    && screen.Width == baseline.Width && screen.Height == baseline.Height;
                valid &= await CompareAsync(returned, navigation: false, activation: true);
                Require(valid, "下拉框焦点对照缺少稳定前台、键盘输入归岛、真实切出切回或四边提示，见 settings-child-ring.json");
            }
            finally
            {
                current.GettingFocus -= OnGettingFocus;
                window.FocusChanged -= OnActivation;
                // 宿主是 XAML 岛。最后一扇框架窗口须由整轮终结器关闭，避免中断回执落盘。
                stand.AppWindow.Hide();
                stand.Content = null;
                witnessHidden = handle != 0 && !Interop.Native.IsWindowVisible(handle);
            }
            Require(SettingsFocusReading.CompletedSwitch(transitions, witnessHidden), "焦点切换次序错误或对照窗未收起");

            async Task<bool> CompareAsync(CarouselFocusShot shot, bool navigation, bool activation = false)
            {
                var frame = await ReadAsync(shot);
                var backdrop = new SettingsBackdropFrame(SettingsBackdropSample.Read(frame.Pixels, frame.Width, frame.Height),
                    shot.Before.Foreground == "host", shot.Before.Backdrop);
                var comparable = baselineValid && shot.Before.Matches(shot.After, "host", "target")
                    && shot.Before.Comparable(idle.Before) && backdrop.Matches(reference)
                    && frame.Width == baseline.Width && frame.Height == baseline.Height;
                var edges = comparable ? shot.Before.Bounds.Measure(baseline.Pixels, frame.Pixels, frame.Width, frame.Height)
                    : default;
                var keyboardEvidence = !navigation && shot.Before.KeyboardEvidence(comparable, edges);
                var delivered = shot.Before.Input.DeliveredToIsland && shot.After.Input.DeliveredToIsland;
                var activationEvidence = activation && delivered && shot.Before.ActivationEvidence(mouseActivation, comparable, edges);
                results.Add(new { shot.File, navigation, activation, mouseActivation, shot.Before.FocusState, comparable, edges, keyboardEvidence, activationEvidence, delivered, reference, backdrop });
                return activation ? activationEvidence : navigation ? shot.Before.AcceptsFocus(true, comparable, edges) : keyboardEvidence;
            }
        }
        catch (TimeoutException error) { throw new InvalidOperationException("焦点切换或绘制超时", error); }
        catch (ArgumentException error) { throw new InvalidOperationException("焦点框实屏对照无效", error); }
        finally
        {
            window.TopMost = topMost;
            await WritePerformanceEvidenceAsync("settings-child-ring.json", new
            {
                inactiveSettling,
                processId = Environment.ProcessId,
                frequency = Stopwatch.Frequency,
                shots,
                transitions,
                witnessHidden,
                results,
                navigation = "FocusManager.TryMoveFocus(Next)",
                keyboard = "Focus(Keyboard)",
                tabInjected = false,
                focusEvents,
                activationSamples,
                settling
            });
        }

        void OnGettingFocus(object sender, GettingFocusEventArgs args)
        {
            var target = ReferenceEquals(args.NewFocusedElement, current);
            mouseActivation = target && args.InputDevice == FocusInputDeviceKind.Mouse;
            focusEvents.Add(new
            {
                qpc = Stopwatch.GetTimestamp(),
                state = args.FocusState.ToString(),
                device = args.InputDevice.ToString(),
                direction = args.Direction.ToString(),
                target
            });
        }

        async Task<SettingsBackdropFrame> WaitForInactiveBackdropAsync(nint witness, SettingsFocusBounds expected)
        {
            var samples = new SettingsBackdropStability(null);
            var initial = transitions.Count;
            var region = new MotionCaptureRegion(new(0, 0, SettingsBackdropSample.Left + SettingsBackdropSample.Width - 1,
                SettingsBackdropSample.Top + SettingsBackdropSample.Height - 1), 0);
            var start = Stopwatch.GetTimestamp();
            do
            {
                await Task.Delay(100);
                var qpc = Stopwatch.GetTimestamp();
                var before = ReadCarouselFocus(journey, current, witness, transitions.Count - initial);
                var pixels = CompositionPlaybackProbe.CaptureMotionFrame(window.Handle, qpc, region).Pixels;
                var after = ReadCarouselFocus(journey, current, witness, transitions.Count - initial);
                var sample = pixels.Stable
                    ? new SettingsBackdropFrame(SettingsBackdropSample.Read(pixels.Bytes, pixels.Width, pixels.Height),
                        after.Foreground == "host", after.Backdrop) : (SettingsBackdropFrame?)null;
                var accepted = sample.HasValue && before.Inactive(after, expected);
                samples.Observe(accepted ? sample : null);
                inactiveSettling.Add(new { qpc, before, after, sample, accepted, samples.Stable });
                Require(before is { Owner: "target", FocusState: "Keyboard" } && after is { Owner: "target", FocusState: "Keyboard" },
                    "切出后焦点或键盘模式丢失");
                if (samples.Ready && sample is { } ready) return ready;
            }
            while (Stopwatch.GetElapsedTime(start).TotalSeconds < 4);
            throw new InvalidOperationException("切出宿主后对照窗接键或失活底材未连续稳定四次，见 settings-child-ring.json");
        }

        async Task WaitForBackdropAsync(SettingsBackdropFrame reference)
        {
            var samples = new SettingsBackdropStability(reference);
            var region = new MotionCaptureRegion(new(0, 0, SettingsBackdropSample.Left + SettingsBackdropSample.Width - 1,
                SettingsBackdropSample.Top + SettingsBackdropSample.Height - 1), 0);
            var start = Stopwatch.GetTimestamp();
            do
            {
                await Task.Delay(100);
                var qpc = Stopwatch.GetTimestamp();
                var foreground = Interop.Native.GetForegroundWindow() == window.Handle;
                var pixels = CompositionPlaybackProbe.CaptureMotionFrame(window.Handle, qpc, region).Pixels;
                var focused = ReferenceEquals(FocusManager.GetFocusedElement(journey.Page.XamlRoot), current);
                var sample = pixels.Stable && foreground && Interop.Native.GetForegroundWindow() == window.Handle
                    ? new SettingsBackdropFrame(SettingsBackdropSample.Read(pixels.Bytes, pixels.Width, pixels.Height),
                        foreground, window.BackdropState) : (SettingsBackdropFrame?)null;
                samples.Observe(sample);
                settling.Add(new
                {
                    qpc,
                    focused,
                    state = current.FocusState.ToString(),
                    sample,
                    samples.Stable,
                    input = ReadCarouselInput(current)
                });
                Require(focused && (current.FocusState == FocusState.Keyboard || mouseActivation && current.FocusState == FocusState.Pointer),
                    "切回后焦点丢失或焦点模式与输入设备不符");
                if (samples.Ready) return;
            }
            while (Stopwatch.GetElapsedTime(start).TotalSeconds < 4);
            throw new InvalidOperationException("切回宿主后未连续四次恢复原始前台底材，见 settings-child-ring.json");
        }

        async Task<CarouselFocusShot> ShotAsync(string stage, nint witness = 0)
        {
            await WaitForDiagnosticsFrameAsync();
            var shot = await CaptureCarouselFocusAsync(journey, current, stage, witness);
            shots.Add(shot);
            return shot;
        }

        async Task<(byte[] Pixels, int Width, int Height)> ReadAsync(CarouselFocusShot shot)
        {
            using var stream = File.OpenRead(Path.Combine(_options.Paths.LogDirectory, shot.File)).AsRandomAccessStream();
            var decoder = await BitmapDecoder.CreateAsync(BitmapDecoder.PngDecoderId, stream);
            var pixels = (await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore,
                new BitmapTransform(), ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage)).DetachPixelData();
            return (pixels, (int)decoder.PixelWidth, (int)decoder.PixelHeight);
        }
    }

    // 独立于采屏计时，先把键盘焦点留在邻卡中，随后用上方开关的自动化入口切换。
    private async Task CheckCarouselOrderFocusAsync(CarouselJourney journey)
    {
        var page = journey.Page;
        var table = page.ViewModel.HomeRows ?? throw new InvalidOperationException("主页缺少排序表");
        var list = Descendants(page).OfType<ListView>().Single(view => ReferenceEquals(view.ItemsSource, table.Rows));
        Require(list.ItemContainerTransitions is { Count: 0 }, "主页栏目顺序仍有默认列表过渡");
        var original = table.Rows.ToArray();
        var resume = original.Single(row => row.Key == HomeLayout.Resume);
        var media = original.Single(row => row.Key == HomeLayout.Libraries);
        Require(list.IsLoaded && list.CanDragItems && list.CanReorderItems && list.AllowDrop && ReferenceEquals(list.Tag, table),
            "主页栏目顺序没有接入原生重排");
        list.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.5, AnimationDesired = false });
        await LayoutSettingsAsync(page);
        var check = ResumeCheck();
        Require(check.Focus(FocusState.Keyboard), "继续观看勾选框无法获得键盘焦点");
        await WaitForDiagnosticsFrameAsync();
        Require(ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), check), "切换轮播前勾选框已失焦");
        foreach (var pinned in new[] { false, true })
        {
            journey.Toggle();
            await LayoutSettingsAsync(page);
            await WaitForDiagnosticsFrameAsync();
            Require(ReferenceEquals(table, page.ViewModel.HomeRows) && ReferenceEquals(list.ItemsSource, table.Rows)
                && original.Length == table.Rows.Count && original.All(table.Rows.Contains), "切换轮播重建了排序行");
            Require(ReferenceEquals(check, ResumeCheck()) && ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), check)
                && check.IsChecked == resume.Visible, "切换轮播丢失继续观看的勾选框或焦点");
            var mediaRoot = Root(media);
            var handle = mediaRoot.Children.OfType<FontIcon>().Single(icon => Grid.GetColumn(icon) == 4);
            var arrows = mediaRoot.Children.OfType<Button>().OrderBy(Grid.GetColumn).ToArray();
            Require(journey.Switch.IsOn == pinned && media.Pinned == pinned && ReferenceEquals(table.Rows[0], pinned ? media : resume)
                && handle.Glyph == media.HandleGlyph && arrows.Length == 2 && arrows[0].IsEnabled == media.CanUp
                && arrows[1].IsEnabled == media.CanDown, "媒体库固定状态、顺序、锁或箭头未同步");
            list.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.5, AnimationDesired = false });
            await LayoutSettingsAsync(page);
            await SaveProbeScreenAsync($"settings-order-focus-{(pinned ? "locked" : "free")}-screen.png");
        }

        Grid Root(HomeRowChoice row)
        {
            var container = list.ContainerFromItem(row) as ListViewItem;
            Require(container is { IsLoaded: true } && ReferenceEquals(container.Content, row), "排序项容器未实装：" + row.Caption);
            return Descendants(container!).OfType<Grid>().Single(grid => grid.Name == "CardOrderRoot");
        }

        CheckBox ResumeCheck() => Root(resume).Children.OfType<CheckBox>()
            .Single(box => box.IsLoaded && AutomationProperties.GetName(box) == resume.Caption);
    }

    private static async Task MeasureCarouselRowsAsync(CarouselJourney journey, string name, Process process,
        ProcessThread thread, List<object> windows, List<object> samples, List<string> errors)
    {
        var (page, rows, card, _, _) = journey;
        var timestamps = new List<long>(64);
        var settled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var layoutNotifications = 0;
        var cardSizeChanges = 0;
        var firstLayoutQpc = 0L;
        var firstSizeQpc = 0L;
        var settledQpc = 0L;
        var initialHeight = card.ActualHeight;
        void OnLayout(object? sender, object args)
        {
            if (++layoutNotifications == 1) firstLayoutQpc = Stopwatch.GetTimestamp();
        }
        void OnSize(object sender, SizeChangedEventArgs args)
        {
            if (++cardSizeChanges == 1) firstSizeQpc = Stopwatch.GetTimestamp();
        }
        void OnRendering(object? sender, object args)
        {
            if (settled.Task.IsCompleted) return;
            var qpc = Stopwatch.GetTimestamp();
            timestamps.Add(qpc);
            if (cardSizeChanges == 0 || page.HasConditionalMotion(rows)) return;
            if (settledQpc == 0) settledQpc = qpc;
            else settled.TrySetResult();
        }
        process.Refresh();
        var workingSet = process.WorkingSet64;
        var cpu = process.TotalProcessorTime;
        var uiCpu = thread.TotalProcessorTime;
        var allocation = GC.GetAllocatedBytesForCurrentThread();
        var returnedQpc = 0L;
        rows.LayoutUpdated += OnLayout;
        card.SizeChanged += OnSize;
        CompositionTarget.Rendering += OnRendering;
        var startQpc = Stopwatch.GetTimestamp();
        try
        {
            journey.Toggle();
            returnedQpc = Stopwatch.GetTimestamp();
            await settled.Task.WaitAsync(TimeSpan.FromSeconds(3));
        }
        finally
        {
            var endQpc = Stopwatch.GetTimestamp();
            CompositionTarget.Rendering -= OnRendering;
            card.SizeChanged -= OnSize;
            rows.LayoutUpdated -= OnLayout;
            var uiAllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocation;
            var uiCpuMs = (thread.TotalProcessorTime - uiCpu).TotalMilliseconds;
            process.Refresh();
            var processCpuMs = (process.TotalProcessorTime - cpu).TotalMilliseconds;
            var execution = SettingsRowsProbeExecution.Read(journey.Motion);
            var copyPreparation = journey.Motion.LastCopyPreparation;
            journey.Verify(execution, name, startQpc, endQpc, errors);
            if (execution.LastGhostCount > 0 ? !copyPreparation.Within(execution.LastLayoutAt, execution.LastBeganAt)
                : copyPreparation != default)
                errors.Add($"{name}：副本准备的时间或节点数不属于这一趟");
            windows.Add(new { name, startQpc, endQpc });
            samples.Add(new
            {
                name,
                startQpc,
                returnedQpc,
                firstLayoutQpc,
                firstSizeQpc,
                settledQpc,
                endQpc,
                execution,
                copyPreparation,
                initialHeight,
                finalHeight = card.ActualHeight,
                layoutNotifications,
                cardSizeChanges,
                uiAllocatedBytes,
                uiCpuMs,
                processCpuMs,
                workingSetBeforeBytes = workingSet,
                workingSetAfterBytes = process.WorkingSet64,
                toggleMs = Elapsed(returnedQpc),
                firstRenderingMs = Elapsed(timestamps.FirstOrDefault()),
                firstLayoutMs = Elapsed(firstLayoutQpc),
                firstResizeMs = Elapsed(firstSizeQpc),
                settledRenderingMs = Elapsed(settledQpc),
                durationMs = Elapsed(endQpc),
                renderingQpc = timestamps,
                intervalsMs = timestamps.Zip(timestamps.Skip(1), (a, b) => Stopwatch.GetElapsedTime(a, b).TotalMilliseconds).ToArray()
            });
        }

        double? Elapsed(long at) => at == 0 ? null : Stopwatch.GetElapsedTime(startQpc, at).TotalMilliseconds;
    }

    private async Task<int> CaptureCarouselRowsAsync(CarouselJourney journey, string name, List<object> windows,
        List<object> samples, List<string> errors, int? collapsedTop)
    {
        var (page, rows, card, banner, title) = journey;
        var window = _window!;
        var hwnd = window.Handle;
        var priorTopMost = window.TopMost;
        var foreground = title.ReadLocalValue(TextBlock.ForegroundProperty);
        var animated = HomeMotion.AnimationsEnabled;
        var midpoint = name == "reverse-midpoint";
        var reopen = name == "reopen";
        var reverse = name == "reverse" || midpoint || reopen;
        long closeQpc = 0, closeTurnQpc = 0;
        double? openingMs = null;
        SettingsRowsProbeExecution? opening = null;
        var closeOpacity = 1d;
        var firstTick = midpoint ? Pending<(Storyboard Board, long At, double Ms)>() : null;
        long firstTickQpc = 0, reverseReturnedQpc = 0;
        double? firstTickMs = null;
        var screen = new List<(CompositionPlaybackProbe.MotionScreenFrame Frame, MotionCaptureTiming Timing, MotionMarkerFrame Marker)>();
        var uiFrames = new List<object>();
        var ready = Pending<bool>();
        var lostFocus = false;
        var missedSwitch = false;
        var startQpc = 0L;
        var reverseQpc = 0L;
        var endQpc = 0L;
        double? removed = null, added = null, reverseBoardMs = null, expectedOpacityByClock = null;
        SettingsRowsProbeExecution? interrupted = null;
        var finishedAtMs = -1L;
        var clock = new Stopwatch();
        try
        {
            window.TopMost = true;
            title.Foreground = new SolidColorBrush(Microsoft.UI.Colors.Lime);
            await WaitForDiagnosticsFrameAsync();
            await SettleUnexpectedPopupsAsync([]);
            RequireIslandMatchesClient();
            var scale = _root.XamlRoot.RasterizationScale;
            var start = card.TransformToVisual(_root).TransformPoint(default);
            // ToggleSwitch 的几何中心可能落在轨道与标签之间。先证实稳定帧能命中轨道，再沿同一宿主坐标观察。
            var track = PanelPart<Microsoft.UI.Xaml.Shapes.Rectangle>(banner, "OuterBorder");
            var point = track.TransformToVisual(null).TransformPoint(new(track.ActualWidth / 2, track.ActualHeight / 2));
            var initialHit = HitsBanner();
            var hitPoint = new { point.X, point.Y, track.ActualWidth, track.ActualHeight, initialHit };
            var titleStart = title.TransformToVisual(_root).TransformPoint(default);
            var area = new MotionMarkerRegion((int)(start.X * scale), (int)(start.Y * scale),
                (int)((start.X + Math.Min(card.ActualWidth, 144)) * scale) - 1, (int)(_root.ActualHeight * scale) - 2);
            var region = new MotionCaptureRegion(area, 0);
            // Rendering 不保证文字已到屏幕。输入前先确认标记连续可见，保留准备阶段所有读数。
            var preparation = Stopwatch.StartNew();
            var markers = new List<MotionMarkerFrame>();
            do
            {
                var readAt = preparation.Elapsed.TotalMilliseconds;
                var frame = await Task.Run(() => CompositionPlaybackProbe.CaptureMotionFrame(hwnd, Stopwatch.GetTimestamp(), region));
                var pixels = frame.Pixels;
                Require(pixels.Stable, "标记准备时客户区位置改变");
                markers.Add(MotionProbeEvidence.ReadCrop(pixels.Bytes, pixels.Width, pixels.Height, pixels.Stable,
                    readAt, false, frame.Bounds));
                if (MotionProbeEvidence.HasMarkerPair(markers)) break;
                await Task.Delay(8);
            } while (preparation.Elapsed.TotalSeconds < 2);
            await WritePerformanceEvidenceAsync($"motion-rows-marker-{name}.json", new { processId = Environment.ProcessId, markers });
            Require(MotionProbeEvidence.HasMarkerPair(markers), "下方卡片实屏标记未就绪");
            var motion = journey.Motion;
            clock.Start();
            var sampler = MotionScreenSampler.RunAsync(
                () => CompositionPlaybackProbe.CaptureMotionFrame(hwnd, Stopwatch.GetTimestamp(), region),
                (frame, timing) =>
                {
                    var p = frame.Pixels;
                    if (!p.Stable) throw new InvalidOperationException("连续采屏中客户区位置改变");
                    var marker = MotionProbeEvidence.ReadCrop(p.Bytes, p.Width, p.Height, p.Stable, timing.StartMs, false, frame.Bounds);
                    screen.Add((frame, timing, marker));
                    if (screen.Count >= 2 && MotionProbeEvidence.SamePresentation(screen[^2].Marker, marker))
                        ready.TrySetResult(true);
                }, () => clock.Elapsed.TotalMilliseconds, 250, reopen ? 1 : 8, CancellationToken.None,
                () => Volatile.Read(ref finishedAtMs) >= 0 ? Volatile.Read(ref finishedAtMs) : null);
            try
            {
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(2));
                CompositionTarget.Rendering += Observe;
                startQpc = Stopwatch.GetTimestamp();
                journey.Toggle();
                if (reopen)
                {
                    while (animated && page.HasConditionalMotion(rows) && Stopwatch.GetElapsedTime(startQpc).TotalSeconds < 3)
                    {
                        if (Get<Storyboard?>(motion, "_board") is { } openingBoard && openingBoard.GetCurrentTime().TotalMilliseconds >= 28)
                        {
                            openingMs = openingBoard.GetCurrentTime().TotalMilliseconds;
                            break;
                        }
                        await Task.Delay(4);
                    }
                    opening = SettingsRowsProbeExecution.Read(motion);
                    closeQpc = Stopwatch.GetTimestamp();
                    journey.Verify(opening, name, startQpc, closeQpc, errors, interrupted: true);
                    if (animated && (openingMs is not > 0 || openingMs >= .8 * opening.LastDurationMs))
                        errors.Add($"展开时未在前 80% 收起，实际 {openingMs} ms");
                    journey.Toggle();
                }
                if (reverse)
                {
                    if (firstTick is not null)
                    {
                        // 原反向场景保留 28 ms 门槛。精简档另从首次非零时钟发起，异步续体在同一 UI 线程重读。
                        try
                        {
                            var tick = await firstTick.Task.WaitAsync(TimeSpan.FromSeconds(3));
                            firstTickQpc = tick.At;
                            firstTickMs = tick.Ms;
                            if (ReferenceEquals(Get<Storyboard?>(motion, "_board"), tick.Board))
                            {
                                reverseBoardMs = tick.Board.GetCurrentTime().TotalMilliseconds;
                                expectedOpacityByClock = 0; // 精简收起没有离场副本。
                            }
                            else errors.Add("精简中点反向前原时钟已结束或被替换");
                        }
                        catch (TimeoutException) { errors.Add("精简中点反向未等到实际播放的时钟"); }
                    }
                    else if (animated)
                    {
                        // 模板初建和排队不算动画时长。只根据实际开始的时钟反向，区分 DP 读数和曲线推算值。
                        while (page.HasConditionalMotion(rows) && Stopwatch.GetElapsedTime(startQpc).TotalSeconds < 3)
                        {
                            if (Get<Storyboard?>(motion, "_board") is { } board && board.GetCurrentTime().TotalMilliseconds >= 28)
                            {
                                var copy = Get<Canvas?>(motion, "_ghostRows")?.Children.OfType<ContentPresenter>()
                                    .FirstOrDefault(c => c.Content is SettingRow { Label: "轮播图版式" });
                                removed = copy?.Opacity;
                                if (opening is not null && openingMs is { } firstMs)
                                {
                                    closeTurnQpc = motion.LastTurnAt;
                                    var elapsed = Math.Max(firstMs, Stopwatch.GetElapsedTime(opening.LastBeganAt, closeTurnQpc).TotalMilliseconds);
                                    closeOpacity = 1 - Math.Pow(1 - Math.Clamp(elapsed / opening.LastDurationMs, 0, 1), 3);
                                    if (!HomeMotion.IsReduced && (copy is null || Math.Abs((double)copy.GetAnimationBaseValue(UIElement.OpacityProperty) - closeOpacity) > .04))
                                        errors.Add("展开中收起时退出副本未接续原行透明度");
                                }
                                reverseBoardMs = board.GetCurrentTime().TotalMilliseconds;
                                expectedOpacityByClock = HomeMotion.IsReduced ? 0
                                    : closeOpacity * Math.Pow(1 - Math.Clamp(reverseBoardMs.Value / SettingsRowsMotion.DurationMs, 0, 1), 3);
                                break;
                            }
                            await Task.Delay(4);
                        }
                    }
                    interrupted = SettingsRowsProbeExecution.Read(motion);
                    reverseQpc = Stopwatch.GetTimestamp();
                    journey.Verify(interrupted, name, reopen ? closeQpc : startQpc, reverseQpc, errors, interrupted: true);
                    journey.Toggle();
                    reverseReturnedQpc = Stopwatch.GetTimestamp();
                    if (animated)
                    {
                        while (page.HasConditionalMotion(rows) && Stopwatch.GetElapsedTime(reverseQpc).TotalSeconds < 3)
                        {
                            if (Get<Storyboard?>(motion, "_board") is not null && rows.ContainerFromIndex(1) is FrameworkElement owner
                                && VisualTreeHelper.GetChildrenCount(owner) > 0 && VisualTreeHelper.GetChild(owner, 0) is FrameworkElement target)
                            {
                                added = (double)target.GetAnimationBaseValue(UIElement.OpacityProperty);
                                break;
                            }
                            await Task.Delay(8);
                        }
                    }
                }
                await UntilAsync(() => page.IsContentMotionSettled);
                await WaitForDiagnosticsFrameAsync();
                endQpc = Stopwatch.GetTimestamp();
            }
            finally
            {
                Volatile.Write(ref finishedAtMs, clock.ElapsedMilliseconds);
                CompositionTarget.Rendering -= Observe;
                if (startQpc != 0) windows.Add(new { name, startQpc, endQpc = endQpc != 0 ? endQpc : Stopwatch.GetTimestamp() });
                await sampler;
            }

            var execution = SettingsRowsProbeExecution.Read(motion);
            journey.Verify(execution, name, reverse ? reverseQpc : startQpc, endQpc, errors);
            var turnQpc = motion.LastTurnAt;
            var effectiveTurnMs = reverseBoardMs;
            if (turnQpc != 0)
            {
                if (interrupted is null || turnQpc < execution.LastQueuedAt || turnQpc > execution.LastLayoutAt)
                    errors.Add($"{name}：交接帧不在本轮反向排队期间");
                else if (reverseBoardMs is { } inputMs)
                    effectiveTurnMs = Math.Max(inputMs, Stopwatch.GetElapsedTime(interrupted.LastBeganAt, turnQpc).TotalMilliseconds);
            }
            // 保存输入时读数和交接时刻两个独立值。实际屏幕转折另按连续 PNG 与每次采集区间核验。
            double? expectedOpacityAtTurn = effectiveTurnMs is { } turnMs && interrupted is { LastDurationMs: > 0 }
                ? HomeMotion.IsReduced ? 0 : closeOpacity * Math.Pow(1 - Math.Clamp(turnMs / interrupted.LastDurationMs, 0, 1), 3)
                : null;
            var titleEnd = title.TransformToVisual(_root).TransformPoint(default);
            var expectedTravel = (titleEnd.Y - titleStart.Y) * scale;
            var before = screen.Last(x => x.Frame.Pixels.At <= startQpc && x.Marker.Visible).Marker;
            var after = screen[^1].Marker;
            var minY = Math.Min(before.Top, after.Top);
            var maxY = Math.Max(before.Top, after.Top);
            var tail = screen.Where(x => x.Frame.Pixels.At >= endQpc).TakeLast(3).ToArray();
            var changed = screen.Where(x => x.Frame.Pixels.At >= startQpc && x.Marker.Visible
                && Math.Abs(x.Marker.Top - before.Top) > 2).ToList();
            var middle = changed.Where(x => reverse && !reopen ? x.Marker.Top < before.Top - 2
                : x.Marker.Top > minY + 2 && x.Marker.Top < maxY - 2).ToList();
            var frames = new List<object>();
            foreach (var (frame, timing, marker) in screen)
            {
                var file = $"motion-rows-{name}-{timing.Index:000}-screen.png";
                await frame.SaveAsync(Path.Combine(_options.Paths.LogDirectory, file));
                frames.Add(new { file, captureQpc = frame.Pixels.At, timing, marker });
            }
            samples.Add(new
            {
                name,
                startQpc,
                opening,
                openingMs,
                closeQpc,
                closeTurnQpc,
                closeOpacity,
                reverseQpc,
                reverseReturnedQpc,
                firstTickQpc,
                firstTickMs,
                endQpc,
                removed,
                added,
                reverseBoardMs,
                expectedOpacityByClock,
                turnQpc,
                effectiveTurnMs,
                expectedOpacityAtTurn,
                execution,
                interrupted,
                lostFocus,
                missedSwitch,
                hitPoint,
                area,
                settledCaptures = tail.Length,
                expectedTravel,
                observedTravel = after.Top - before.Top,
                intermediateFrames = middle.Count,
                firstChangedCaptureMs = changed.Count == 0 ? (double?)null : Stopwatch.GetElapsedTime(startQpc, changed[0].Frame.Pixels.At).TotalMilliseconds,
                uiFrames,
                frames
            });
            if (screen.Any(frame => !frame.Marker.Visible)) errors.Add(name + "：连续采屏中有帧缺少下方卡片标记");
            if (!initialHit) errors.Add(name + "：输入前轨道中心未命中开关，动态命中无法判定");
            else if (missedSwitch) errors.Add(name + "：运动中上级开关丢失命中");
            if (lostFocus) errors.Add(name + "：运动中上级开关丢失焦点");
            if (tail.Length != 3 || !after.Visible || !tail.All(x => MotionProbeEvidence.SamePresentation(x.Marker, after))
                || Math.Abs(after.Top - before.Top - expectedTravel) > 2)
                errors.Add(name + "：下方卡片实屏终值或末三帧不稳定");
            if (!reverse && (middle.Count > 0) != animated) errors.Add(name + "：实屏没有捕获与动画偏好一致的补位中帧");
            if (reverse && animated)
            {
                if (reverseBoardMs is not > 0 || interrupted is null || reverseBoardMs >= .8 * interrupted.LastDurationMs)
                    errors.Add($"未在收起动画前 80% 触发反向，实际 {reverseBoardMs} ms，接续未验证");
                else if (expectedOpacityAtTurn is not { } expected || added is null || Math.Abs(added.Value - expected) > .04
                    || execution.AddedFromOpacity is not { } origin || Math.Abs(added.Value - origin) > .001
                    || (HomeMotion.IsReduced ? execution.RemovedAtReverseOpacity is not null
                        : execution.RemovedAtReverseOpacity is not { } old || Math.Abs(old - origin) > .001))
                    errors.Add($"反向没有从删除副本当前进度接续，删除 DP={removed}，输入预期={expectedOpacityByClock}，交接预期={expectedOpacityAtTurn}，恢复={added}");
            }

            if (reopen && animated && !SettingsRowsProbeExecution.HasTwoTurns(startQpc, closeQpc, reverseQpc,
                screen.Select(x => (x.Frame.Pixels.At, x.Marker.Top)).ToArray()))
                errors.Add("展开、收起、再展开未在实屏上形成连续的两次折返");
            if (midpoint && (interrupted is not { LastDurationMs: 100 } || firstTickQpc < interrupted.LastBeganAt
                || firstTickQpc > reverseQpc || turnQpc <= reverseQpc
                || !SettingsRowsProbeExecution.IsReducedMidpoint(firstTickMs, reverseBoardMs, effectiveTurnMs,
                    collapsedTop, before.Top, reverseQpc, screen.Select(x => (x.Frame.Pixels.At, x.Marker.Top)).ToArray())))
                errors.Add($"精简反向未证实中段交接，首个时钟 {firstTickMs}，输入 {reverseBoardMs}，交接 {effectiveTurnMs} ms，标题最小 Y {screen.Min(x => x.Marker.Top)}");
            return after.Top;

            bool HitsBanner() => HitsCarouselSwitch(banner, point);

            void Observe(object? sender, object args)
            {
                var qpc = Stopwatch.GetTimestamp();
                var focused = ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), banner);
                var hit = HitsBanner();
                lostFocus |= !focused;
                missedSwitch |= !hit;
                uiFrames.Add(new
                {
                    qpc,
                    focused,
                    hit,
                    running = page.HasConditionalMotion(rows),
                    height = card.ActualHeight,
                    titleY = title.TransformToVisual(_root).TransformPoint(default).Y,
                    visibleHeight = motion.VisibleHeight,
                    gapDip = title.TransformToVisual(card).TransformPoint(default).Y - motion.VisibleHeight,
                    clipHeight = (card.Clip as RectangleGeometry)?.Rect.Height,
                    clipOffsetY = ((card.Clip as RectangleGeometry)?.Transform as TranslateTransform)?.Y,
                    ghostCount = Get<Canvas?>(motion, "_ghostRows")?.Children.Count ?? 0
                });
                if (firstTick is not null && !firstTick.Task.IsCompleted && Get<Storyboard?>(motion, "_board") is { } board
                    && board.GetCurrentTime().TotalMilliseconds is > 0 and var elapsed)
                    firstTick.TrySetResult((board, Stopwatch.GetTimestamp(), elapsed));
            }
        }
        finally
        {
            if (foreground == DependencyProperty.UnsetValue) title.ClearValue(TextBlock.ForegroundProperty);
            else title.SetValue(TextBlock.ForegroundProperty, foreground);
            window.TopMost = priorTopMost;
        }
    }
}
