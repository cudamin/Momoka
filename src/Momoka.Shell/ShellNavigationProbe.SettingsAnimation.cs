using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Momoka.Configuration;
using Momoka.Infrastructure;
using Momoka.MoviePilot;
using Momoka.Shell.Localization;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Windows.Graphics.Imaging;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private sealed record AnimationControls(SettingSection Section, ItemsControl Rows, ComboBox Combo, ComboBox Alignment);

    private async Task SettingsAnimationMatrixAsync()
    {
        var language = UiText.Language;
        var original = HomeMotion.PreferenceLevel;
        var originalGpu = HomeMotion.GpuPreferenceEnabled;
        var originalHardware = HomeMotion.HardwareAccelerationRequested;
        try
        {
            if (Environment.GetEnvironmentVariable("MOMOKA_PROBE_REOPEN") is { Length: > 0 } prior)
            {
                await ReopenAnimationSettingsAsync(prior);
                return;
            }
            UiLanguage.Initialize(UiLanguages.Chinese);
            using var fixture = CreateFixture();
            using var moviePilot = new MoviePilotClient(new RejectNetwork());
            var page = await LoadProbeSettingsAsync(fixture, moviePilot, CreateProbePaths("animation-matrix"));
            SettingsRowsMotion[] motions;
            using (MountProbePage(page, restoreWindow: true))
            {
                BeginSettingsFixtureVisit(page);
                await LayoutAtClientSizeAsync(page, 1100, 760);
                await RunAnimationMatrixAsync(page, fixture);
                await VerifyAnimationSelectionLifetimeAsync(page, fixture);
                await InterruptAnimationPreferencesAsync(page, fixture);
                motions = [.. Get<Dictionary<ItemsControl, SettingsRowsMotion>>(page, "_rowMotions").Values];
                Require(motions.Length > 0 && WatchCount(page) == 1 && motions.All(m => WatchCount(m) == 1),
                    "重复进入后动效回调未接线或重复接线");
            }
            await UntilAsync(() => !page.IsLoaded && WatchCount(page) == 0 && motions.All(m => WatchCount(m) == 0));
            await WritePerformanceEvidenceAsync("motion-preferences-lifetime.json", new
            {
                processId = Environment.ProcessId,
                observedRows = motions.Length,
                remaining = WatchCount(page) + motions.Sum(WatchCount)
            });
            await SettingsOpeningAsync(inspect: false, motionOnly: true);
        }
        finally
        {
            UiLanguage.Initialize(language);
            HomeMotion.ApplyPreference(original, originalGpu, originalHardware);
        }
    }

    private static int WatchCount(object target)
    {
        var field = typeof(HomeMotion).GetField("LevelChanged", BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("找不到动效档位通知入口");
        return ((Delegate?)field.GetValue(null))?.GetInvocationList().Count(item => ReferenceEquals(item.Target, target)) ?? 0;
    }

    // 旧兼容值仅在匿名夹具中预置，新偏好必须由真实控件切换。
    private static void SeedAnimationCompatibility(Fixture fixture, bool gpu)
    {
        var ui = fixture.Settings.Ui;
        ui.GpuAnimationsEnabled = gpu;
        Require(fixture.SettingsService.TrySave(), "无法保存匿名旧偏好");
        ShellPrefs.ApplyMotion(ui);
        Require(!fixture.SettingsService.HasUnsavedChanges && HomeMotion.GpuPreferenceEnabled == gpu,
            "匿名兼容字段预置失败");
    }

    private async Task RunAnimationMatrixAsync(SettingsPage page, Fixture fixture)
    {
        var output = new List<object>();
        SettingsBackdropFrame? backdrop = null;
        var snapshots = new List<AnimationSnapshot>();
        var paths = fixture.Services.GetRequiredService<AppPaths>();
        var ui = fixture.Settings.Ui;
        var shellChanges = 0;
        var preferenceChanges = 0;
        var stage = "装机";
        ShellPrefs.ApplyMotion(ui);
        ShellPrefs.Changed += ShellChanged;
        HomeMotion.PreferenceChanged += PreferenceChanged;
        try
        {
            await LayoutSettingsAsync(page, "界面");
            var initial = await ShowAnimationControlsAsync(page);
            Require(ui.AnimationLevel == UiAnimationLevel.Full && !ui.GpuAnimationsEnabled
                && initial.Combo.SelectedItem is SettingChoice { Label: "完整" } && !HasLegacyGpuEntry(initial),
                "匿名新安装的动画档位或控件不符");
            Require(AccelerationControl(initial) is { IsOn: false } && !ui.UiAnimationHardwareAcceleration
                && !HomeMotion.HardwareAccelerationRequested, "新开关必须默认关闭");
            foreach (var acceleration in new[] { true, false })
                foreach (var gpu in new[] { true, false })
                {
                    stage = "匿名旧存档预置";
                    var count = preferenceChanges;
                    SeedAnimationCompatibility(fixture, gpu);
                    Require(preferenceChanges == count + 1, "兼容字段通知次数异常");
                    stage = "独立加速开关";
                    var current = await ShowAnimationControlsAsync(page);
                    var toggle = AccelerationControl(current) ?? throw new InvalidOperationException("加速开关未实现");
                    Require(toggle.IsOn == ui.UiAnimationHardwareAcceleration && toggle.Focus(FocusState.Keyboard),
                        "修改兼容值时加速偏好改变或失焦");
                    if (toggle.IsOn != acceleration)
                        ((IToggleProvider)new ToggleSwitchAutomationPeer(toggle).GetPattern(PatternInterface.Toggle)).Toggle();
                    var disk = new SettingsStore(paths, PassthroughSecretProtector.Instance).LoadStrict().Ui;
                    Require(toggle.IsOn == acceleration && ui.UiAnimationHardwareAcceleration == acceleration
                        && HomeMotion.HardwareAccelerationRequested == acceleration
                        && disk.UiAnimationHardwareAcceleration == acceleration && disk.GpuAnimationsEnabled == gpu && ui.GpuAnimationsEnabled == gpu
                        && preferenceChanges == count + 1 && shellChanges == 0 && !fixture.SettingsService.HasUnsavedChanges,
                        "加速开关写盘、独立通知或兼容值异常");
                    await ChangeAsync(UiAnimationLevel.Reduced, gpu, acceleration);
                    await ChangeAsync(UiAnimationLevel.Off, gpu, acceleration);
                    await ReenterAsync(gpu);
                    await ChangeAsync(UiAnimationLevel.Full, gpu, acceleration);
                }
            Require(snapshots.Count == 12 && snapshots.Select(s => s.Ui).Distinct().Count() == 12
                && preferenceChanges == 16 && shellChanges == 0 && fixture.Actions.Plays == 0, "动画组合缺失或触发了全局刷新、播放");
            var run = new DirectoryInfo(_options.Paths.Root).Name;
            await WritePerformanceEvidenceAsync(RestartFile, new AnimationRestart(RestartMarker, RestartBuild, run,
                Environment.ProcessId, [.. snapshots]));
            stage = "完成";
        }
        finally
        {
            ShellPrefs.Changed -= ShellChanged;
            HomeMotion.PreferenceChanged -= PreferenceChanged;
            await WritePerformanceEvidenceAsync("motion-preferences.json", new
            {
                processId = Environment.ProcessId,
                stage,
                shellChanges,
                preferenceChanges,
                gpuSource = "anonymous-fixture",
                levelSource = "UIA.SelectionItem",
                systemAnimations = HomeMotion.SystemAnimationsEnabled,
                playback = fixture.Actions.Plays != 0,
                output
            });
        }

        void ShellChanged(UiSettings _) => shellChanges++;
        void PreferenceChanged() => preferenceChanges++;

        async Task ReenterAsync(bool gpu)
        {
            stage = "关闭后重进";
            await LayoutSettingsAsync(page, "播放行为");
            await LayoutSettingsAsync(page, "界面");
            var restored = await ShowAnimationControlsAsync(page);
            await VerifyAnimationControlsAsync(page, restored, UiAnimationLevel.Off, gpu);
            Require(Get<List<FrameworkElement>>(page, "_enteringSections").Count == 0, "关闭动画后重进仍启动分组入场");
        }

        async Task ChangeAsync(UiAnimationLevel level, bool gpu, bool acceleration)
        {
            stage = $"{level}-gpu{(gpu ? 1 : 0)}-hardware{(acceleration ? 1 : 0)}";
            var controls = await ShowAnimationControlsAsync(page);
            var changes = preferenceChanges;
            Require(ui.AnimationLevel != level && ui.GpuAnimationsEnabled == gpu, "只允许操作档位下拉");
            await SelectAnimationLevelAsync(controls.Combo, level);
            // 在任何等待布局和重进前先核对生效状态，避免重建卡片掩盖通知遗漏。
            Require(ui.AnimationLevel == level && ui.GpuAnimationsEnabled == gpu && !fixture.SettingsService.HasUnsavedChanges,
                stage + " 没有同步到偏好或存档");
            var effective = HomeMotion.SystemAnimationsEnabled ? level : UiAnimationLevel.Off;
            Require(HomeMotion.PreferenceLevel == level && HomeMotion.GpuPreferenceEnabled == gpu
                && HomeMotion.EffectiveLevel == effective && HomeMotion.AnimationsEnabled == (effective != UiAnimationLevel.Off),
                stage + " 没有立即生效或忽略 Windows 系统偏好");
            Require(shellChanges == 0 && preferenceChanges - changes == 1,
                $"{stage} 通知错误：全局 {shellChanges}、动效 {preferenceChanges - changes}");
            var persisted = new SettingsStore(paths, PassthroughSecretProtector.Instance).LoadStrict().Ui;
            Require(persisted.AnimationLevel == level && persisted.GpuAnimationsEnabled == gpu
                && persisted.UiAnimationHardwareAcceleration == acceleration
                && HomeMotion.HardwareAccelerationRequested == acceleration, stage + " 写盘后严格读回不一致");
            await LayoutSettingsAsync(page);
            var current = ReadAnimationControls(page);
            Require(ReferenceEquals(controls.Combo, current.Combo) && ReferenceEquals(controls.Section, current.Section),
                stage + " 改动动画使上级下拉框或卡片重建");
            await VerifyAnimationControlsAsync(page, current, level, gpu);
            var file = $"motion-preferences-{stage}-screen.png";
            output.Add(new
            {
                stage,
                level = level.ToString(),
                gpu,
                effective = effective.ToString(),
                systemAllowed = HomeMotion.SystemAnimationsEnabled,
                preferenceChanges,
                shellChanges,
                gpuVisible = AccelerationControl(current) is not null,
                accelerationRequested = HomeMotion.HardwareAccelerationRequested,
                alignmentY = current.Alignment.TransformToVisual(current.Rows).TransformPoint(default).Y,
                rowsHeight = current.Rows.ActualHeight,
                file
            });
            backdrop = await CaptureAnimationRowsAsync(page, current, file, backdrop);
            using var stored = JsonDocument.Parse(await File.ReadAllTextAsync(paths.SettingsFile));
            var values = stored.RootElement.GetProperty("Ui");
            var snapshotValues = new AnimationValues((UiAnimationLevel)values.GetProperty(nameof(UiSettings.AnimationLevel)).GetInt32(),
                values.GetProperty(nameof(UiSettings.GpuAnimationsEnabled)).GetBoolean(), values.GetProperty(nameof(UiSettings.AnimationsEnabled)).GetBoolean(),
                values.TryGetProperty(nameof(UiSettings.UiAnimationHardwareAcceleration), out var hardware) && hardware.GetBoolean());
            Require(snapshotValues == new AnimationValues(level, gpu, level != UiAnimationLevel.Off, acceleration), "存档新旧动画字段不一致");
            snapshots.Add(new(stored.RootElement.GetProperty("SchemaVersion").GetInt32(), snapshotValues));
        }
    }

    // 在计时和中断场景之外令下拉跨一次完整回收，验证只要目标仍有效就能选择。
    private async Task VerifyAnimationSelectionLifetimeAsync(SettingsPage page, Fixture fixture)
    {
        var controls = await ShowAnimationControlsAsync(page);
        var combo = controls.Combo;
        var settings = fixture.Settings.Ui;
        var service = fixture.SettingsService;
        var paths = fixture.Services.GetRequiredService<AppPaths>();
        var gpu = settings.GpuAnimationsEnabled;
        var original = combo.SelectedItem;
        var saves = 0;
        var changes = 0;
        var shellChanges = 0;
        void Saved(object? sender, EventArgs args) => saves++;
        void Changed() => changes++;
        void Applied(UiSettings _) => shellChanges++;
        var main = Stamp(paths.SettingsFile);
        var backup = Stamp(paths.SettingsBackupFile);
        service.SaveStateChanged += Saved;
        HomeMotion.PreferenceChanged += Changed;
        ShellPrefs.Changed += Applied;
        try
        {
            var dismissed = false;
            try
            {
                await SelectAnimationLevelAsync(combo, UiAnimationLevel.Off, async () =>
                {
                    var dropdown = (IExpandCollapseProvider)new ComboBoxAutomationPeer(combo).GetPattern(PatternInterface.ExpandCollapse);
                    dropdown.Collapse();
                    await UntilAsync(() => !combo.IsDropDownOpen);
                });
            }
            catch (OperationCanceledException) when (!combo.IsDropDownOpen)
            {
                dismissed = true;
            }
            Require(dismissed, "下拉关闭后仍尝试选择");
            CheckUnchanged();
            var cancelled = new { saves, changes, shellChanges, main, backup };

            // 验收条件本身出错时也须原样上抛，不能借关闭下拉吞掉错误或写入档位。
            var failure = new InvalidOperationException("匿名输入校验失败");
            var propagated = false;
            try
            {
                await SelectAnimationLevelAsync(combo, UiAnimationLevel.Off, checkAtInput: () => throw failure);
            }
            catch (InvalidOperationException error) when (ReferenceEquals(error, failure))
            {
                propagated = true;
            }
            Require(propagated && !combo.IsDropDownOpen, "输入错误未传出或下拉仍展开");
            CheckUnchanged();
            var rejected = new { saves, changes, shellChanges, main = Stamp(paths.SettingsFile), backup = Stamp(paths.SettingsBackupFile) };

            var before = GC.CollectionCount(2);
            await SelectAnimationLevelAsync(combo, UiAnimationLevel.Reduced, () => Task.Run(() =>
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }));
            var after = GC.CollectionCount(2);
            Require(after > before && combo.SelectedItem is SettingChoice { Label: "精简" }
                && settings.AnimationLevel == UiAnimationLevel.Reduced && !service.HasUnsavedChanges
                && saves == 1 && changes == 1 && shellChanges == 0, "回收后没有选中精简档或写盘失败");
            await SelectAnimationLevelAsync(combo, UiAnimationLevel.Full);
            await LayoutSettingsAsync(page);
            Require(settings.AnimationLevel == UiAnimationLevel.Full && settings.GpuAnimationsEnabled == gpu
                && !service.HasUnsavedChanges && saves == 2 && changes == 2 && shellChanges == 0, "回收后没能切回完整档");
            await WritePerformanceEvidenceAsync("motion-preferences-selection.json", new
            {
                dismissed,
                cancelled,
                propagated,
                rejected,
                before,
                after,
                gpu,
                saves,
                changes,
                shellChanges
            });
        }
        finally
        {
            service.SaveStateChanged -= Saved;
            HomeMotion.PreferenceChanged -= Changed;
            ShellPrefs.Changed -= Applied;
        }

        void CheckUnchanged() => Require(ReferenceEquals(combo.SelectedItem, original) && settings.AnimationLevel == UiAnimationLevel.Full
            && settings.GpuAnimationsEnabled == gpu && !service.HasUnsavedChanges && saves == 0 && changes == 0 && shellChanges == 0
            && main == Stamp(paths.SettingsFile) && backup == Stamp(paths.SettingsBackupFile), "拒绝的选择改变了设置、文件或通知");

        static string Stamp(string path) => $"{File.GetLastWriteTimeUtc(path).Ticks}-{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)))}";
    }

    // 从同一设置页用「右上角显示」恢复「详情页自动播放」这一行，得到可中断的真实淡入。
    // 两次选择都经当前下拉的无障碍入口，不调用底层动画或写行集合。
    private static async Task<(ItemsControl Rows, SettingsRowsMotion Motion, long Start)> StartDependentRowAsync(SettingsPage page)
    {
        var section = page.ViewModel.Sections.Single(card => card.Category == "界面" && card.Title == "预告片");
        var rows = Descendants(page).OfType<ItemsControl>().Single(item => ReferenceEquals(item.ItemsSource, section.Rows));
        await WaitForSettingsRowsLoadedAsync(page, rows);
        var motion = page.ConditionalMotionFor(rows) ?? throw new InvalidOperationException("预告片卡缺少从属行动画");
        var corner = SettingsControl<ComboBox>(page, "右上角显示");
        corner.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = .72 });
        await LayoutAsync(page);
        Require(corner.SelectedItem is SettingChoice { Label: "背景图/预告" }, "匿名详情页外观初值异常");
        await ChooseAnimationProbeItemAsync(corner, "艺术图");
        await LayoutSettingsAsync(page);
        Require(!section.Rows.Any(row => row.Label == "详情页自动播放"), "详情页从属行未收起");
        var start = Stopwatch.GetTimestamp();
        await ChooseAnimationProbeItemAsync(corner, "背景图/预告");
        Require(section.Rows.Count(row => row.Label == "详情页自动播放") == 1, "详情页从属行未恢复");
        return (rows, motion, start);
    }

    private async Task InterruptAnimationPreferencesAsync(SettingsPage page, Fixture fixture)
    {
        const UiAnimationLevel full = UiAnimationLevel.Full, reduced = UiAnimationLevel.Reduced, off = UiAnimationLevel.Off;
        var system = HomeMotion.SystemAnimationsEnabled;
        var paths = fixture.Services.GetRequiredService<AppPaths>();
        var ui = fixture.Settings.Ui;
        var changes = 0;
        var shellChanges = 0;
        var steps = new List<object>();
        var stage = system ? "开始" : "Windows 已关闭动画，无中间帧可验";
        HomeMotion.PreferenceChanged += Changed;
        ShellPrefs.Changed += ShellChanged;
        try
        {
            if (!system) return;
            foreach (var gpu in new[] { true, false })
            {
                SeedAnimationCompatibility(fixture, gpu);
                await InterruptAsync(full, gpu, reduced);
                await InterruptAsync(reduced, gpu, off);
                await SelectAnimationLevelAsync((await ShowAnimationControlsAsync(page)).Combo, full);
                await LayoutSettingsAsync(page);
                await InterruptAsync(full, gpu, off);
                await SelectAnimationLevelAsync((await ShowAnimationControlsAsync(page)).Combo, reduced);
                await LayoutSettingsAsync(page);
                await InterruptAsync(reduced, gpu, full);
            }
            Require(changes == 14 && shellChanges == 0 && fixture.Actions.Plays == 0, "中途换档遗漏通知或触发了全局刷新、播放");
            stage = "完成";
        }
        finally
        {
            HomeMotion.PreferenceChanged -= Changed;
            ShellPrefs.Changed -= ShellChanged;
            await WritePerformanceEvidenceAsync("motion-preferences-interrupt.json", new
            {
                stage,
                system,
                changes,
                shellChanges,
                frequency = Stopwatch.Frequency,
                gpuSource = "anonymous-fixture",
                levelSource = "UIA.SelectionItem",
                dependentRow = "详情页自动播放",
                steps
            });
        }

        void Changed() => changes++;
        void ShellChanged(UiSettings _) => shellChanges++;

        async Task InterruptAsync(UiAnimationLevel from, bool gpu, UiAnimationLevel to)
        {
            stage = $"{from} → {to}，兼容字段 {gpu}";
            var before = await ShowAnimationControlsAsync(page);
            var count = changes;
            Require(ui.AnimationLevel == from && ui.GpuAnimationsEnabled == gpu && !HasLegacyGpuEntry(before), stage + " 起始档位不符");
            var (rows, motion, start) = await StartDependentRowAsync(page);
            var surface = (Border)VisualTreeHelper.GetParent(rows);
            Storyboard? observedBoard = null;
            long observedAt = 0, input = 0;
            double observedMs = 0;
            await SelectAnimationLevelAsync(before.Combo, to, InFlightAsync, CheckAtInput);
            var stopped = Stopwatch.GetTimestamp();
            var settled = SettingsRowsProbeExecution.Read(motion);
            var end = settled.LastEndedAt;
            if (to == off) Require(HomeMotion.EffectiveLevel == off && !HomeMotion.AnimationsEnabled,
                stage + " 关闭后仍允许动画");
            Require(!motion.IsAnimating && surface.Clip is null && double.IsNaN(surface.Height)
                && Get<SettingsRowsFades>(motion, "_fades").Count == 0 && input >= start && end >= input && end <= stopped,
                stage + " 未清理原动画与裁切");
            Require(changes == count + 1 && ui.AnimationLevel == to && ui.GpuAnimationsEnabled == gpu
                && HomeMotion.PreferenceLevel == to && HomeMotion.GpuPreferenceEnabled == gpu && !fixture.SettingsService.HasUnsavedChanges,
                stage + " 偏好未即时同步");
            // 原动画最迟 160 ms 完成。越过其截止时间再读一次，防止迟到回调夺回状态或焦点。
            await LayoutSettingsAsync(page);
            await Task.Delay(TimeSpan.FromMilliseconds(180));
            await WaitForDiagnosticsFrameAsync();
            var checkedAt = Stopwatch.GetTimestamp();
            var current = ReadAnimationControls(page);
            var saved = new SettingsStore(paths, PassthroughSecretProtector.Instance).LoadStrict().Ui;
            Require(Stopwatch.GetElapsedTime(stopped, checkedAt).TotalMilliseconds >= 160
                && SettingsRowsProbeExecution.Read(motion) == settled && !motion.IsAnimating && changes == count + 1
                && ReferenceEquals(before.Combo, current.Combo) && ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), current.Combo)
                && saved.AnimationLevel == to && saved.GpuAnimationsEnabled == gpu, stage + " 迟到回调、焦点或读盘状态异常");
            await VerifyAnimationControlsAsync(page, current, to, gpu);
            steps.Add(new { stage, stopped, end, checkedAt, settled, saved = saved.AnimationLevel.ToString(), gpu = saved.GpuAnimationsEnabled });
            if (to == off)
            {
                var (_, disabled, began) = await StartDependentRowAsync(page);
                await LayoutSettingsAsync(page);
                var receipt = SettingsRowsProbeExecution.Read(disabled);
                Require(!disabled.IsAnimating && receipt.Validate(began, Stopwatch.GetTimestamp(), 1, true, false, false) is null,
                    stage + " 关闭后的新行仍有动画或旧回执");
                steps.Add(new { stage, staticRow = receipt });
            }

            async Task InFlightAsync()
            {
                while (motion.IsAnimating && Stopwatch.GetElapsedTime(start).TotalSeconds < 3)
                {
                    if (Get<Storyboard?>(motion, "_board") is { } board && board.GetCurrentTime().TotalMilliseconds is >= 28 and var current)
                    {
                        observedBoard = board;
                        observedAt = Stopwatch.GetTimestamp();
                        observedMs = current;
                        return;
                    }
                    await Task.Delay(4);
                }
                throw new InvalidOperationException(stage + " 选择到达前行动画未起播或已结束");
            }

            void CheckAtInput()
            {
                var board = Get<Storyboard?>(motion, "_board");
                Require(motion.IsAnimating && board is not null && ReferenceEquals(board, observedBoard),
                    stage + " 动画在选择到达前已被替换或结束");
                var receipt = SettingsRowsProbeExecution.Read(motion);
                var elapsed = board!.GetCurrentTime().TotalMilliseconds;
                input = Stopwatch.GetTimestamp();
                steps.Add(new { stage, start, observedAt, observedMs, input, elapsed, receipt });
                Require(receipt.IsFadingIn(start, input, from == reduced, observedMs, elapsed),
                    stage + " 未捕获新行的实际淡入中间帧");
            }
        }
    }

    private async Task ReopenAnimationSettingsAsync(string prior)
    {
        var source = ReadAnimationRestart(_options.Paths.Root, prior);
        UiLanguage.Initialize(UiLanguages.English);
        var output = new List<object>();
        SettingsBackdropFrame? backdrop = null;
        try
        {
            foreach (var snapshot in source.States)
            {
                var expected = snapshot.Ui;
                using var fixture = CreateFixture();
                using var moviePilot = new MoviePilotClient(new RejectNetwork());
                var paths = fixture.Services.GetRequiredService<AppPaths>();
                // 只将已校验的整数、枚举和三个布尔值重新序列化到新夹具，普通启动读取走正式 SettingsStore。
                await File.WriteAllTextAsync(paths.SettingsFile, JsonSerializer.Serialize(snapshot));
                var store = new SettingsStore(paths, PassthroughSecretProtector.Instance);
                var ui = store.Load().Ui;
                Require(ui.AnimationLevel == expected.AnimationLevel && ui.GpuAnimationsEnabled == expected.GpuAnimationsEnabled
                    && ui.UiAnimationHardwareAcceleration == expected.UiAnimationHardwareAcceleration,
                    "新进程普通读取没有恢复动画偏好");
                fixture.Settings.Ui = ui;
                ShellPrefs.ApplyMotion(ui);
                var page = await LoadProbeSettingsAsync(fixture, moviePilot, paths);
                using var mount = MountProbePage(page);
                BeginSettingsFixtureVisit(page);
                await LayoutAtClientSizeAsync(page, 760, 760);
                await LayoutSettingsAsync(page, "界面");
                var current = await ShowAnimationControlsAsync(page);
                await VerifyAnimationControlsAsync(page, current, expected.AnimationLevel, expected.GpuAnimationsEnabled);
                var frame = $"motion-preferences-reopen-{ui.AnimationLevel}-gpu{(ui.GpuAnimationsEnabled ? 1 : 0)}-hardware{(ui.UiAnimationHardwareAcceleration ? 1 : 0)}-screen.png";
                backdrop = await CaptureAnimationRowsAsync(page, current, frame, backdrop);
                Require(fixture.Actions.Plays == 0 && !fixture.SettingsService.HasUnsavedChanges, "重启触发播放或改写偏好未保存");
                var category = Get<ComboBox>(page, "CompactCategoryNavigation").Header?.ToString();
                output.Add(new
                {
                    expected,
                    selected = ((SettingChoice)current.Combo.SelectedItem).DisplayLabel,
                    frame,
                    category,
                    gpuSource = "anonymous-snapshot",
                    gpuVisible = AccelerationControl(current) is not null,
                    accelerationRequested = HomeMotion.HardwareAccelerationRequested,
                    levelName = new ComboBoxAutomationPeer(current.Combo).GetName()
                });
                Require(category == "Settings category", "重启后的原生设置分类没有使用英文资源");
            }
        }
        finally
        {
            ResizeInspect(1420, 980);
            await WritePerformanceEvidenceAsync("motion-preferences-reopen.json", new
            {
                processId = Environment.ProcessId,
                previousProcessId = source.ProcessId,
                prior,
                language = UiText.Language,
                output
            });
        }
    }

    private async Task<SettingsBackdropFrame> CaptureAnimationRowsAsync(SettingsPage page, AnimationControls controls,
        string file, SettingsBackdropFrame? reference)
    {
        var window = _window!;
        var topMost = window.TopMost;
        try
        {
            Require(!DualScreenProbe.IsSecondary, "设置偏好实屏对照只支持主屏");
            window.TopMost = true;
            // 置顶不保证 Windows 批准激活。保持每一组的前后台、云母连接状态和实屏颜色一致，
            // 无需注入输入。实际像素仍经全窗和采样区两次归属检查，PNG 仍走正式截图守卫。
            if (reference is not { Foreground: false } && !Foreground()) window.Activate();
            var log = Path.Combine(_options.Paths.LogDirectory, "motion-preferences-backdrop.txt");
            var start = Stopwatch.GetTimestamp();
            var samples = new SettingsBackdropStability(reference);
            var strip = new MotionCaptureRegion(new(0, 0, SettingsBackdropSample.Left + SettingsBackdropSample.Width - 1,
                SettingsBackdropSample.Top + SettingsBackdropSample.Height - 1), 0);
            do
            {
                await Task.Delay(100);
                var foreground = Foreground();
                var frame = CompositionPlaybackProbe.CaptureMotionFrame(window.Handle, Stopwatch.GetTimestamp(), strip).Pixels;
                var sample = frame.Stable && foreground == Foreground()
                    ? new SettingsBackdropFrame(SettingsBackdropSample.Read(frame.Bytes, frame.Width, frame.Height),
                        foreground, window.BackdropState) : (SettingsBackdropFrame?)null;
                samples.Observe(sample);
                if (samples.Ready && (reference is not null || Stopwatch.GetElapsedTime(start).TotalSeconds >= 1.5)) break;
            }
            while (Stopwatch.GetElapsedTime(start).TotalSeconds < 4);
            File.AppendAllText(log, $"{file} samples={samples.Total} invalid={samples.Invalid} stable={samples.Stable} "
                + $"foreground={Foreground()} state={window.BackdropState} expected={reference} last={samples.Last}" + Environment.NewLine);
            if (!samples.Ready || samples.Last is not { } settled)
                throw new InvalidOperationException($"{file} 取证条件不一致，稳定帧 {samples.Stable}/{samples.Total}，"
                    + $"无效帧 {samples.Invalid}，前台 {Foreground()}，期望 {reference}，实际 {samples.Last}");
            await CaptureSettingsRecoveryRowsAsync(page, controls.Section,
                controls.Section.Rows.Take(2).ToArray(), file);
            using var stream = File.OpenRead(Path.Combine(_options.Paths.LogDirectory, file)).AsRandomAccessStream();
            var decoder = await BitmapDecoder.CreateAsync(BitmapDecoder.PngDecoderId, stream);
            var pixels = (await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore,
                new BitmapTransform(), ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage)).DetachPixelData();
            var actual = new SettingsBackdropFrame(SettingsBackdropSample.Read(pixels, (int)decoder.PixelWidth,
                (int)decoder.PixelHeight), Foreground(), window.BackdropState);
            File.AppendAllText(log, $"{file} png={actual}" + Environment.NewLine);
            Require(actual.Matches(settled) && (reference is null || actual.Matches(reference.Value)),
                $"{file} 取证前后底材改变，不能用于同档兼容输入对照");
            return reference ?? actual;
        }
        finally { window.TopMost = topMost; }

        bool Foreground() => Interop.Native.GetForegroundWindow() == window.Handle;
    }

    private static AnimationControls ReadAnimationControls(SettingsPage page)
    {
        var section = page.ViewModel.Sections.Single(card => card.Category == "界面" && card.Title == "界面偏好");
        var rows = Descendants(page).OfType<ItemsControl>().Single(item => ReferenceEquals(item.ItemsSource, section.Rows));
        var english = UiText.Language == UiLanguages.English;
        var combo = SettingsControl<ComboBox>(rows, english ? "UI animations" : "UI 动画");
        var alignment = SettingsControl<ComboBox>(rows, english ? "Cover caption alignment" : "封面文字对齐");
        return new(section, rows, combo, alignment);
    }

    private static bool HasLegacyGpuEntry(AnimationControls controls) =>
        controls.Section.Rows.Any(row => row.Label == "GPU 动画加速")
        || Descendants(controls.Rows).OfType<ToggleSwitch>().Any(toggle =>
            AutomationProperties.GetName(toggle) is "GPU 动画加速" or "GPU acceleration for animations");

    private static ToggleSwitch? AccelerationControl(AnimationControls controls) =>
        Descendants(controls.Rows).OfType<ToggleSwitch>().SingleOrDefault(toggle => toggle.IsLoaded
            && AutomationProperties.GetName(toggle) is "UI 动画 GPU 硬件加速" or "GPU hardware acceleration for UI animations");

    private static async Task<AnimationControls> ShowAnimationControlsAsync(SettingsPage page)
    {
        var controls = ReadAnimationControls(page);
        await WaitForSettingsRowsLoadedAsync(page, controls.Rows);
        controls.Combo.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = .25 });
        await LayoutAsync(page);
        Require(controls.Combo.IsLoaded && controls.Combo.XamlRoot == page.XamlRoot && controls.Combo.ActualHeight > 0
            && controls.Combo.Focus(FocusState.Keyboard), "动画档位无法聚焦或已卸载");
        return controls;
    }

    private static Task SelectAnimationLevelAsync(ComboBox combo, UiAnimationLevel level, Func<Task>? beforeSelect = null,
        Action? checkAtInput = null) =>
        ChooseAnimationProbeItemAsync(combo, level switch
        {
            UiAnimationLevel.Off => "关闭",
            UiAnimationLevel.Reduced => "精简",
            UiAnimationLevel.Full => "完整",
            _ => throw new ArgumentOutOfRangeException(nameof(level))
        }, beforeSelect, checkAtInput);

    private static async Task ChooseAnimationProbeItemAsync(ComboBox combo, string label, Func<Task>? beforeSelect = null,
        Action? checkAtInput = null)
    {
        var root = combo.XamlRoot;
        var owner = new ComboBoxAutomationPeer(combo);
        var dropdown = owner.GetPattern(PatternInterface.ExpandCollapse) as IExpandCollapseProvider
            ?? throw new InvalidOperationException("设置下拉没有可展开的无障碍入口");
        var chosen = combo.Items.OfType<SettingChoice>().Single(choice => choice.Label == label);
        Require(combo.Focus(FocusState.Keyboard), label + " 所在下拉无法接收键盘焦点");
        dropdown.Expand();
        try
        {
            await UntilAsync(() => combo.IsDropDownOpen && combo.ContainerFromItem(chosen) is ComboBoxItem { IsLoaded: true, ActualHeight: > 0 });
            var target = (ComboBoxItem)combo.ContainerFromItem(chosen);
            var peer = new ComboBoxItemDataAutomationPeer(chosen, owner);
            var selection = peer.GetPattern(PatternInterface.SelectionItem) as ISelectionItemProvider
                ?? throw new InvalidOperationException(label + " 没有可选择项");
            if (beforeSelect is not null) await beforeSelect();
            if (!combo.IsDropDownOpen) throw new OperationCanceledException(label + " 所在下拉已关闭");
            Require(root is not null && combo.XamlRoot == root && combo.IsLoaded && combo.IsEnabled
                && target.XamlRoot == root && target.IsLoaded && target.IsEnabled && target.ActualHeight > 0
                && ReferenceEquals(combo.ContainerFromItem(chosen), target) && ReferenceEquals(combo.ItemFromContainer(target), chosen)
                && ReferenceEquals(peer.Item, chosen) && ReferenceEquals(peer.ItemsControlAutomationPeer?.Owner, combo),
                label + " 所在下拉、选项容器或自动化对象已失效");
            checkAtInput?.Invoke();
            selection.Select();
            await UntilAsync(() => ReferenceEquals(combo.SelectedItem, chosen));
        }
        finally
        {
            // 数据项只弱引用父自动化对象。跨帧等待后仍须用同一父对象完成这一次选择。
            GC.KeepAlive(owner);
            if (combo.IsDropDownOpen) dropdown.Collapse();
        }
    }

    private static async Task VerifyAnimationControlsAsync(SettingsPage page, AnimationControls controls,
        UiAnimationLevel level, bool gpu)
    {
        AssertSettingsSettled(page);
        var (section, rows, combo, alignment) = controls;
        var english = UiText.Language == UiLanguages.English;
        string[] labels = english ? ["Off", "Reduced", "Full"] : ["关闭", "精简", "完整"];
        var levelNote = english ? "Reduced keeps transitions short. Full also animates related elements together. Windows animation settings always apply."
            : "精简保留短暂过渡，完整增加联动。始终遵循 Windows 动画设置。";
        var texts = Descendants(rows).OfType<TextBlock>().Where(text => text.IsLoaded && text.ActualHeight > 0
            && text.Visibility == Visibility.Visible).Select(text => text.Text).ToArray();
        var comboPeer = new ComboBoxAutomationPeer(combo);
        Require(comboPeer.GetName() == (english ? "UI animations" : "UI 动画") && comboPeer.GetHelpText() == levelNote
            && texts.Contains(levelNote) && combo.Items.OfType<SettingChoice>().Select(choice => choice.DisplayLabel).SequenceEqual(labels)
            && combo.SelectedItem is SettingChoice current && current.DisplayLabel == labels[(int)level],
            "动画下拉的标签、说明、顺序或选中项与实际档位不符");
        Require(!HasLegacyGpuEntry(controls) && HomeMotion.GpuPreferenceEnabled == gpu, "出现闲置的动画选项或旧偏好改变");
        var acceleration = AccelerationControl(controls);
        Require((acceleration is not null) == (level == UiAnimationLevel.Full), "完整档的加速开关显隐不符");
        if (acceleration is not null)
        {
            var peer = new ToggleSwitchAutomationPeer(acceleration);
            var help = english ? "Use the GPU for supported animated posters. Falls back automatically and does not affect video playback."
                : "让 GPU 处理支持的动态海报。不支持时自动使用常规方式，不影响视频播放。";
            Require(peer.GetName() == (english ? "GPU hardware acceleration for UI animations" : "UI 动画 GPU 硬件加速")
                && peer.GetHelpText() == help && texts.Contains(help) && acceleration.IsOn == HomeMotion.HardwareAccelerationRequested,
                "硬件加速开关的无障碍名称、说明或状态不符");
        }
        string[] order = acceleration is null ? ["UI 动画", "封面文字对齐"] : ["UI 动画", "UI 动画 GPU 硬件加速", "封面文字对齐"];
        Require(section.Rows.Take(order.Length).Select(row => row.Label).SequenceEqual(order), "偏好行未按相邻顺序排列");
        var containers = section.Rows.Take(order.Length).Select(row => (FrameworkElement)rows.ContainerFromItem(row)).ToArray();
        foreach (var (first, second) in containers.Zip(containers.Skip(1)))
        {
            var gap = second.TransformToVisual(first).TransformPoint(default).Y - first.ActualHeight;
            Require(Math.Abs(gap) <= 1 && first.ActualHeight > 0 && second.ActualHeight > 0,
                $"偏好行有空洞或重叠，间隔 {gap} DIP");
        }
        Control[] stops = acceleration is null ? [combo, alignment] : [combo, acceleration, alignment];
        // WinUI 桌面端仅从当前 XamlRoot 的公开根元素支持 Next / Previous，页面本身只是子树。
        var navigation = new FindNextElementOptions { SearchRoot = page.XamlRoot.Content };
        Require(combo.Focus(FocusState.Keyboard) && ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), combo),
            "动画档位不能作为键盘起点");
        foreach (var direction in new[] { FocusNavigationDirection.Next, FocusNavigationDirection.Previous })
        {
            var path = direction == FocusNavigationDirection.Next ? stops : stops.Reverse();
            foreach (var target in path.Skip(1))
            {
                var moved = FocusManager.TryMoveFocus(direction, navigation);
                await WaitForDiagnosticsFrameAsync();
                var focused = FocusManager.GetFocusedElement(page.XamlRoot) as FrameworkElement;
                Require(moved && ReferenceEquals(focused, target),
                    $"{direction} 预期 {AutomationProperties.GetName(target)}，实际 {(focused is null ? "无焦点" : AutomationProperties.GetName(focused))}");
            }
        }
    }
}
