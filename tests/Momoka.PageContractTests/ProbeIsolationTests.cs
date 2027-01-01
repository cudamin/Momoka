using System.Text.RegularExpressions;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>
/// 探针与自检发布隔离的护栏：MomokaProbes 构建开关、显式排除清单与磁盘一致、生产入口只经 ProbeEntry 门面、
/// 精简件失败关闭以及验证脚本的标记断言。源码与工程断言不启动应用，发布流程由 PowerShell 回归覆盖。
/// </summary>
internal static class ProbeIsolationTests
{
    private static readonly string[] ProbeOnlyHelpers =
    [
        "CompositionPositionReadiness.cs",
        "MotionScreenSampler.cs",
        "SettingsBackdropCheck.cs",
        "PlaybackReturnTrace.cs",
    ];

    private static readonly Regex ForbiddenProbeTypes = new(
        @"\b(?:ShellNavigationProbe|ShellSelfCheck|CompositionPlaybackProbe|CursorVisibilityProbe|PlayerMotionProbe|" +
        @"MediaSessionProbe|StandalonePlaybackProbe|SubtitleSettingsProbe|DesktopProbeSession|SelfCheckRun|" +
        @"MotionScreenSampler|CompositionPositionReadiness|SettingsBackdropCheck|PlaybackReturnTrace|" +
        @"PlaybackReturnReading|SubtitleProbeActive|IJellyfinProbeClipboardOwner|JellyfinProbeClipboard)\b",
        RegexOptions.CultureInvariant);

    internal static void Register()
    {
        Momoka.Shell.Views.JellyfinMediaInfoDialog.RegisterClipboardTests();
        Test("Jellyfin 卡片菜单只有匿名夹具绑定复制按钮后才能点击，回执不记录正文", () =>
        {
            var dialog = Read("src/Momoka.Shell/Views/JellyfinMediaInfoDialog.cs");
            Assert.Contains("var clipboard = new SystemClipboard();", dialog);
            var bound = dialog.IndexOf("BindClipboard(shell, copy, ref clipboard);", StringComparison.Ordinal);
            Assert.True(bound >= 0 && bound < dialog.IndexOf("copy.Click +=", StringComparison.Ordinal));
            Assert.Contains("clipboard.SetText(copyText());", dialog);
            var flow = Read("src/Momoka.Shell/ShellNavigationProbe.JellyfinCardMenu.cs");
            Assert.Contains("_options.ProbeShell && _options.AnonymousProbe", flow);
            Assert.DoesNotContain("Directory.Delete(", flow);
            Assert.DoesNotContain("SystemClipboard", flow);
            Assert.DoesNotContain("CopyNotice = \"已复制媒体信息\"", flow);
            Assert.Contains("CopyNotice = copyNotice", flow);
            Assert.Contains("RequireStreamlinedItemMenu(MenuItems(), card.Card!.Item);", flow);
            Assert.Contains("InvokeMenu(ItemCommand.PlayFromBeginning);", flow);
            Assert.Contains("InvokeMenu(ItemCommand.PlayAllFromHere);", flow);
            Assert.Equal(2, flow.Split("InvokeMenu(ItemCommand.MoreMediaInfo);").Length - 1);
            Assert.DoesNotContain("ItemCommands.Run(ItemCommand.MoreMediaInfo", flow);
            var copy = flow.Split("async Task<string> CopyAsync(")[1];
            var guard = copy.IndexOf("Require(clipboard.Owns(button)", StringComparison.Ordinal);
            Assert.True(guard >= 0 && guard < copy.IndexOf("new ButtonAutomationPeer(button).Invoke();", StringComparison.Ordinal));
            Assert.Contains("clipboard.Text == expectedText", copy);
            Assert.Contains("clipboard.Text == before", copy);
            Assert.Contains("clipboard.Attempts == 4 && clipboard.Writes == 3", flow);
            Assert.DoesNotContain("clipboard.Text", flow.Split("receipts.Add(new")[1].Split("finally")[0]);
        });
        Test("探针隔离：MomokaProbes 开关、元数据与输出目录隔离写入 Shell 项目", () =>
        {
            var project = Read("src/Momoka.Shell/Momoka.Shell.csproj");
            Assert.Contains("<MomokaProbes Condition=\"'$(MomokaProbes)' == ''\">true</MomokaProbes>", project);
            Assert.Contains("<BaseOutputPath>bin\\noprobes\\</BaseOutputPath>", project);
            Assert.Contains("<IntermediateOutputPath>obj\\noprobes\\$(Platform)\\$(Configuration)\\</IntermediateOutputPath>", project);
            Assert.DoesNotContain("obj\\noprobes\\$(PlatformName)", project);
            Assert.Contains("<DefaultItemExcludes>$(DefaultItemExcludes);bin\\**;obj\\**</DefaultItemExcludes>", project);
            Assert.Contains("<Compile Remove=\"ProbeEntry.Disabled.cs\" />", project);
            Assert.Contains("<Import Project=\"Probes.Exclude.props\" Condition=\"'$(MomokaProbes)' == 'false'\" />", project);
            Assert.Contains("<_Parameter1>Momoka.Probes</_Parameter1>", project);
            Assert.Contains("<_Parameter2>0</_Parameter2>", project);
            Assert.DoesNotContain("<_Parameter1>Momoka.SelfCheckIsolation</_Parameter1>", project);
            var probePart = Read("src/Momoka.Shell/Program.Probes.cs");
            Assert.Contains("AssemblyMetadata(\"Momoka.Probes\", \"1\")", probePart);
            Assert.Contains("AssemblyMetadata(\"Momoka.SelfCheckIsolation\", \"1\")", probePart);
        });
        Test("探针隔离：显式排除清单与磁盘上的探针/自检源文件集合一致", () =>
        {
            var shell = Path.Combine(RepositoryRoot(), "src", "Momoka.Shell");
            var all = Directory.EnumerateFiles(shell, "*.cs", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(shell, path).Replace('\\', '/'))
                .Where(relative => !relative.StartsWith("bin/", StringComparison.OrdinalIgnoreCase)
                    && !relative.StartsWith("obj/", StringComparison.OrdinalIgnoreCase))
                .ToArray();
            var probePattern = all.Where(relative =>
            {
                var name = Path.GetFileName(relative);
                return name.Contains("Probe", StringComparison.Ordinal) || name.Contains("SelfCheck", StringComparison.Ordinal);
            }).Where(relative => !relative.EndsWith("ProbeEntry.Disabled.cs", StringComparison.Ordinal)).ToList();
            var expected = probePattern.Concat(ProbeOnlyHelpers).OrderBy(value => value, StringComparer.Ordinal).ToArray();
            var props = Read("src/Momoka.Shell/Probes.Exclude.props");
            var listed = Regex.Matches(props, "<Compile Remove=\"([^\"]+)\" />")
                .Select(match => match.Groups[1].Value.Replace('\\', '/'))
                .OrderBy(value => value, StringComparer.Ordinal)
                .ToArray();
            Assert.Equal(listed.Length, listed.Distinct(StringComparer.Ordinal).Count(), "排除清单存在重复项");
            Assert.True(listed.Contains("ShellNavigationProbe.PageTabs.cs", StringComparer.Ordinal), "文字页签实窗探针不得进入精简构建");
            Assert.True(listed.Contains("ShellNavigationProbe.BrowseShortcuts.cs", StringComparer.Ordinal), "浏览快捷键真实输入探针不得进入精简构建");
            var missing = expected.Except(listed, StringComparer.Ordinal).ToArray();
            Assert.True(missing.Length == 0, $"精简构建遗漏了探针排除项：{string.Join("、", missing)}");
            Assert.Equal(string.Join('\n', expected), string.Join('\n', listed));
            foreach (var relative in listed)
                Assert.True(File.Exists(Path.Combine(shell, relative.Replace('/', Path.DirectorySeparatorChar))), $"排除清单列出了不存在的文件：{relative}");
            Assert.DoesNotContain("<Compile Remove=\"ProbeEntry.Disabled.cs\" />", props);
        });
        Test("快捷键真实输入只在初始主屏聚焦无操作文字，失败或结束也先归还指针再移除目标", () =>
        {
            var playback = Read("src/Momoka.Shell/ShellNavigationProbe.Shortcuts.cs");
            var focus = playback.Split("private async Task FocusShortcutWindowAsync()", StringSplitOptions.None)[1]
                .Split("private async Task SettingsShortcutSearchAsync(", StringSplitOptions.None)[0];
            Assert.Contains("Name = \"ShortcutFocusTarget\"", focus);
            Assert.Contains("IsTextSelectionEnabled = false", focus);
            var host = focus.IndexOf("Require(IsBrowsePointerHost()", StringComparison.Ordinal);
            var added = focus.IndexOf("_root.Children.Add(label);", StringComparison.Ordinal);
            var input = focus.IndexOf("await FocusPointerWindowAsync(pointer, label);", StringComparison.Ordinal);
            Assert.True(host >= 0 && added > host && input > added, "聚焦输入前必须先核对主屏宿主，再附加独立的无操作文字");
            Assert.Contains("pointer.PinAfterFocus() && pointer.CheckPosition()", focus);
            Assert.Contains("Native.GetForegroundWindow() == window.Handle", focus);
            var cleanup = focus[focus.IndexOf("finally", StringComparison.Ordinal)..];
            Assert.True(cleanup.IndexOf("pointer.Dispose();", StringComparison.Ordinal)
                < cleanup.IndexOf("_root.Children.Remove(label);", StringComparison.Ordinal), "聚焦目标移除前必须释放并按所有权归还指针");
            Assert.Contains("shortcut-focus.txt", cleanup);
            Assert.Contains("beforePid={beforeProcess}", cleanup);
            Assert.Contains("afterPid={afterProcess}", cleanup);
            foreach (var forbidden in new[] { "MusicVolumeInput.", "Native.SetCursorPos", "Native.MovePointerTo", "SendInput(" })
                Assert.DoesNotContain(forbidden, focus);
            Assert.Contains("await FocusShortcutWindowAsync();", playback);
            var browse = Read("src/Momoka.Shell/ShellNavigationProbe.BrowseShortcuts.cs");
            Assert.Contains("PressShortcutAsync(_window.Handle, VirtualKey.Tab)", browse);
            Assert.Contains("page.SearchState.IsSearch && page.SearchInputFocused && !PanelVisible(title)", browse);
            Assert.Contains("RecentSearch.Read(fixture.Settings.Ui, connection).FirstOrDefault()?.Term == \"1\"", browse);
            Assert.Contains("title-search-tab-submit", browse);
            var hostFlow = Read("src/Momoka.Shell/ShellNavigationProbe.cs");
            var settings = hostFlow.IndexOf("() => SettingsShortcutSearchAsync(1100)", StringComparison.Ordinal);
            foreach (var journey in new[] { "PlayerAdditionalShortcutsAsync,", "BrowseShortcutsAsync," })
            {
                var firstInput = hostFlow.IndexOf(journey, StringComparison.Ordinal);
                Assert.True(firstInput >= 0 && firstInput < settings, "主窗实键应在独立设置实拍前完成");
            }
            Assert.Contains("Get<Window>(settingsWindow, \"_window\").Content", browse);
            var ready = browse.IndexOf("await LayoutSettingsAsync(shell.SettingsRoot!);", StringComparison.Ordinal);
            var rendered = browse.IndexOf("await WaitForDiagnosticsFrameAsync();", ready, StringComparison.Ordinal);
            var capture = browse.IndexOf("SaveSettingsScreenAsync(settingsWindow.Handle, windowRoot,", StringComparison.Ordinal);
            Assert.True(ready >= 0 && rendered > ready && capture > rendered, "正式设置窗须等正文稳定且完成渲染再拍摄完整客户区");
            var press = browse.Split("private static async Task PressShortcutAsync(", StringSplitOptions.None)[1]
                .Split("private static partial class ShortcutInput", StringSplitOptions.None)[0];
            Assert.Contains("foreground == targetWindow", press);
            Assert.Contains("process == Environment.ProcessId", press);
            Assert.Contains("Native.IsWindowEnabled(targetWindow) && Native.IsWindowVisible(targetWindow)", press);
            Assert.Contains("!Native.CtrlHeld && !Native.AltHeld && !Native.ShiftHeld", press);
            Assert.DoesNotContain("FocusShortcutWindowAsync", press);
            Assert.DoesNotContain("Activate()", press);
        });
        Test("播放快捷键实键流程在菜单关闭并归还输入后才进入下一步", () =>
        {
            var flow = Read("src/Momoka.Shell/ShellNavigationProbe.Shortcuts.cs")
                .Split("async Task CheckSelectionMenuShortcutsAsync()", StringSplitOptions.None)[1]
                .Split("async Task CheckNativeSeekInputAsync()", StringSplitOptions.None)[0];
            Assert.Contains("await FocusPlayerAsync();", flow);
            var focus = flow.Split("async Task FocusPlayerAsync()", StringSplitOptions.None)[1]
                .Split("async Task WaitForSelectionAsync(", StringSplitOptions.None)[0];
            var rendered = focus.IndexOf("await WaitForDiagnosticsFrameAsync();", StringComparison.Ordinal);
            Assert.True(rendered >= 0 && focus.IndexOf("Native.GetForegroundWindow() == _window.Handle && page.Focus(",
                StringComparison.Ordinal) > rendered, "播放实键只在呈现后且窗口仍在前台时聚焦");
            Assert.Contains("FocusManager.GetFocusedElement(page.XamlRoot), page)", flow);
            Assert.Contains("CanHandlePlaybackShortcuts", flow);
            Assert.Contains("await WaitForSelectionAsync(PlayerAcceptsKeys);", flow);
            foreach (var menu in new[] { "subtitleMenu", "episodeMenu" })
            {
                var closes = flow.Split($"{menu}.Hide();", StringSplitOptions.None);
                Assert.True(closes.Length >= 4, "默认键、改绑键和清理都要关闭菜单");
                foreach (var next in closes.Skip(1).SkipLast(1))
                    Assert.True(next.TrimStart().StartsWith($"await WaitForSelectionAsync(() => !{menu}.IsOpen && PlayerAcceptsKeys());",
                        StringComparison.Ordinal), "菜单仍持有按键时不能发下一次输入");
            }
        });
        Test("设置动画专项区分匿名兼容输入与真实档位选择，正式窗口中途关闭或隐藏后重入", () =>
        {
            var probe = Read("src/Momoka.Shell/ShellNavigationProbe.SettingsAnimation.cs");
            Assert.Contains("await SettingsOpeningAsync(inspect: false, motionOnly: true);", probe);
            Assert.Contains("SeedAnimationCompatibility(fixture, gpu);", probe);
            Assert.Contains("await SelectAnimationLevelAsync(controls.Combo, level);", probe);
            Assert.Contains("gpuSource = \"anonymous-fixture\"", probe);
            Assert.Contains("gpuSource = \"anonymous-snapshot\"", probe);
            Assert.DoesNotContain("IToggleProvider", probe);
            var window = Read("src/Momoka.Shell/ShellNavigationProbe.SettingsOpening.cs");
            Assert.Contains("await CheckWindowAnimationAsync(page, window, fixture, services);", window);
            var flow = window.Split("private async Task CheckWindowAnimationAsync(", StringSplitOptions.None)[1];
            Assert.Contains("await StartDependentRowAsync(page);", flow);
            Assert.DoesNotContain("IToggleProvider", flow);
            Assert.Contains("Native.SendMessage(window.Handle, Native.WmClose", flow);
            Assert.Contains("else window.Hide();", flow);
            Assert.Contains("WatchCount(page) == 0", flow);
            Assert.Contains("WatchCount(page) == 1", flow);
            Assert.Contains("SettingsRowsProbeExecution.Read(motion) == stopped", flow);
            Assert.Contains("await VerifyAnimationControlsAsync(page, restored, level, gpu);", flow);
            Assert.Contains("SaveSettingsScreenAsync(window.Handle", flow);
            Assert.DoesNotContain("SaveProbeScreenAsync", flow);
        });
        Test("设置行副本只在实屏轮挑战匿名控件，检查保存边界与敏感行，回执不采集输入", () =>
        {
            var probe = Read("src/Momoka.Shell/ShellNavigationProbe.SettingsRowsJourney.cs");
            var settings = Read("src/Momoka.Shell/ShellNavigationProbe.SettingsMotion.cs");
            Assert.Contains("counter, new RejectRowSecrets()", settings);
            Assert.Contains("new SubtitleTranslationCredentials(protector)", settings);
            Assert.Contains("capture ? new RowSaveCounter(fixture.SettingsService) : null", probe);
            Assert.Contains("TrySaveCalls++; return inner.TrySave();", probe);
            var capture = probe.Split("if (capture)", StringSplitOptions.None)[1].Split("using var process =", StringSplitOptions.None)[0];
            Assert.Contains("await CheckRowCopiesAsync(journey, section, fixture, counter!);", capture);
            var isolation = probe.Split("private async Task CheckRowCopiesAsync(", StringSplitOptions.None)[1]
                .Split("private async Task CheckCarouselEarlyInputAsync(", StringSplitOptions.None)[0];
            Assert.Contains("attempts == 1 && extras == 0", isolation);
            Assert.Contains("sharedRows == 0 && motion.IsAnimating && carouselCopies == 5", isolation);
            Assert.Contains("!ReferenceEquals(presenter.Content, row)", isolation);
            Assert.Contains("Mutate(combo, Selector.SelectedIndexProperty", isolation);
            Assert.Contains("Mutate(box, NumberBox.ValueProperty", isolation);
            Assert.Contains("challenge.Choices == 3 && challenge.Numbers == 2", isolation);
            Assert.Contains("challenge.Choices++;", isolation);
            Assert.Contains("challenge.Numbers++;", isolation);
            Assert.Contains("challenge.Notifications > before", isolation);
            Assert.Contains("combo.SelectedIndex == -1 && combo.SelectedItem is null", isolation);
            Assert.Contains("combo.SelectedIndex == 0 && ReferenceEquals(combo.SelectedItem, snapshot.Selected)", isolation);
            Assert.Contains("error.HResult", isolation);
            Assert.Contains("stage, challenge.Step, timeout = error is TimeoutException", isolation);
            Assert.Contains("control.UnregisterPropertyChangedCallback(property, token)", isolation);
            Assert.DoesNotContain("error.ToString", isolation);
            Assert.DoesNotContain("error.StackTrace", isolation);
            Assert.Contains("await ChooseAnimationProbeItemAsync(provider,", isolation);
            Assert.Contains("row is SettingSecretRow or SettingTextRow", isolation);
            Assert.Contains("button.Command is not null", isolation);
            Assert.Contains("providerMotion.LastCopyPreparation == default", isolation);
            Assert.Contains("providerMotion.LastGhostCount == 0", isolation);
            Assert.Contains("carouselPassed && translationPassed", isolation);
            Assert.Contains("settings-row-copies.json", isolation);
            foreach (var forbidden in new[] { ".Password", ".Draft", ".Text", ".Execute(", "error.Message", "SaveProbeScreenAsync", "CaptureAsync(" })
                Assert.DoesNotContain(forbidden, isolation);
        });
        Test("探针隔离：生产入口与生产页面只经 ProbeEntry 门面接触探针", () =>
        {
            var program = Read("src/Momoka.Shell/Program.cs");
            Assert.Contains("ProbeEntry.TryRun(args, paths, out var probeExitCode)", program);
            Assert.Contains("ProbeEntry.Apply(", program);
            Assert.Contains("ProbeEntry.CreateDesktopSession(options)", program);
            Assert.Contains("ProbeEntry.IsToolingRun(options)", program);
            Assert.Contains("ProbeEntry.ExitCode(options)", program);
            Assert.True(program.IndexOf("ProbeEntry.TryRun(", StringComparison.Ordinal)
                < program.IndexOf("PrepareStartupData(", StringComparison.Ordinal), "探针拒绝必须早于数据迁移");
            foreach (var forbidden in new[] { "ShellNavigationProbe", "ShellSelfCheck", "SelfCheckRun", "DesktopProbeSession", "\"--probe-", "\"--show-" })
                Assert.DoesNotContain(forbidden, program);

            var probeEntry = Read("src/Momoka.Shell/ProbeEntry.cs");
            Assert.True(
                Regex.Matches(probeEntry, @"Program\.PruneProbeArtifacts\(").Count == 1
                && probeEntry.Contains("if (tooling) Program.PruneProbeArtifacts(paths.LogDirectory, beforeToolRun: true);"),
                "普通启动的探针产物回收只能在 Program.Main 执行一次；TryRun 只负责带探针请求的同步回收");
            Assert.Equal(1, Regex.Matches(program, @"PruneProbeArtifacts\(paths\.LogDirectory, beforeToolRun: false\)").Count);

            var app = Read("src/Momoka.Shell/App.xaml.cs");
            foreach (var forbidden in new[] { "ShellNavigationProbe", "ShellSelfCheck", "SubtitleProbeActive", "_options.Probe", "_options.SelfCheck", "_options.Show", "_options.Theme", "_options.HideCursor", "_options.PlayFirst" })
                Assert.DoesNotContain(forbidden, app);
            foreach (var required in new[] { "ProbeEntry.TryLaunch(_options)", "ProbeEntry.IsAnonymous(options)", "ProbeEntry.IsSelfCheck(options)", "ProbeEntry.IsSelfCheck(_options)", "ProbeEntry.ApplyThemeOverride", "ProbeEntry.ScheduleSelfCheck", "ProbeEntry.ReportSelfCheckCrash", "ProbeEntry.ApplyToolingAsync" })
                Assert.Contains(required, app);

            var services = Read("src/Momoka.Shell/Composition/ShellServices.cs");
            Assert.Contains("ProbeEntry.IsolateSettingsForSelfCheck(paths, settings)", services);
            Assert.DoesNotContain("SelfCheckRun.IsolateSettings", services);

            var detail = Read("src/Momoka.Shell/Views/DetailPage.xaml.cs");
            Assert.DoesNotContain("PlaybackReturnReading", detail);
            Assert.Contains("PlaybackReturnReading()", Read("src/Momoka.Shell/Views/DetailPage.SelfCheck.cs"));

            var tools = Read("src/Momoka.Shell/ViewModels/SettingsViewModel.Tools.cs");
            Assert.DoesNotContain("SubtitleProbeActive", tools);
            Assert.DoesNotContain("ProbeSubtitle", tools);
            var settingsProbe = Read("src/Momoka.Shell/ViewModels/SettingsViewModel.Probe.cs");
            Assert.Contains("ProbeSubtitleRestoreAsync", settingsProbe);
            Assert.Contains("ProbeSubtitlePushFailureAsync", settingsProbe);
            Assert.Contains("App.Instance?.SubtitleProbeActive", settingsProbe);

            var dialog = Read("src/Momoka.Shell/Views/SubtitleDialog.xaml.cs");
            foreach (var forbidden in new[] { "SubtitleProbeActive", "ShowDeleteConfirmationForProbe", "ProbeDeleteConfirmationAsync" })
                Assert.DoesNotContain(forbidden, dialog);
            var dialogProbe = Read("src/Momoka.Shell/Views/SubtitleDialog.Probe.cs");
            Assert.Contains("ShowDeleteConfirmationForProbe", dialogProbe);
            Assert.Contains("ProbeDeleteConfirmationAsync", dialogProbe);
        });
        Test("探针隔离：精简构建内参与编译的生产源文件不直接引用探针类型", () =>
        {
            var shell = Path.Combine(RepositoryRoot(), "src", "Momoka.Shell");
            var props = Read("src/Momoka.Shell/Probes.Exclude.props");
            var excluded = Regex.Matches(props, "<Compile Remove=\"([^\"]+)\" />")
                .Select(match => match.Groups[1].Value.Replace('\\', '/'))
                .ToHashSet(StringComparer.Ordinal);
            var navigation = Read("src/Momoka.Shell/ShellNavigationProbe.cs");
            foreach (var menu in new[] { "EmbyCardMenu", "FnNasMenu", "JellyfinCardMenu", "PlexMenu" })
            {
                var source = $"ShellNavigationProbe.{menu}.cs";
                Assert.Contains($"{menu}Async,", navigation);
                Assert.Contains($"Task {menu}Async(", Read($"src/Momoka.Shell/{source}"));
                Assert.True(excluded.Contains(source), $"精简构建仍包含已注册的服务菜单探针：{source}");
            }
            var offenders = new List<string>();
            foreach (var path in Directory.EnumerateFiles(shell, "*.cs", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(shell, path).Replace('\\', '/');
                if (relative.StartsWith("bin/", StringComparison.OrdinalIgnoreCase)
                    || relative.StartsWith("obj/", StringComparison.OrdinalIgnoreCase)
                    || excluded.Contains(relative)) continue;
                var code = StripComments(File.ReadAllText(path));
                var match = ForbiddenProbeTypes.Match(code);
                if (match.Success) offenders.Add($"{relative}:{match.Value}");
            }
            Assert.True(offenders.Count == 0, "生产源文件直接引用了探针类型（只允许 ProbeEntry 门面）：" + string.Join("；", offenders));
        });
        Test("探针隔离：精简件失败关闭覆盖全部探针/自检/取证开关并返回非零", () =>
        {
            var disabled = Read("src/Momoka.Shell/ProbeEntry.Disabled.cs");
            foreach (var name in new[]
            {
                "self-check", "self-check-data", "probe-shell", "probe-section", "probe-subtitles",
                "probe-standalone-playback", "probe-standalone-playback-next", "probe-composition",
                "probe-cursor", "probe-player-motion", "probe-resize", "probe-resize-manual", "probe-smtc",
                "dump-ui", "navigation-timing", "show-library", "show-menu", "show-osd", "hide-cursor",
                "show-settings", "show-detail", "show-episode", "show-cover", "show-preview",
                "show-missing", "show-identify", "show-refresh", "show-picker", "scroll-end",
                "scroll-half", "play", "theme",
            })
                Assert.Contains($"\"{name}\"", disabled);
            Assert.Contains("发布精简版", disabled);
            Assert.Contains("Split('=', 2)[0]", disabled);
            Assert.Contains("TrimStart('-', '/')", disabled);
            Assert.Contains("exitCode = 1;", disabled);
            var disabledCode = StripComments(disabled);
            Assert.DoesNotContain("maximized", disabledCode);
            Assert.DoesNotContain("screen", disabledCode);
        });
        Test("探针隔离：发布脚本与验证脚本按标记区分上架件与带探针验证件", () =>
        {
            var publish = Read("tools/publish.ps1");
            Assert.Contains("[switch]$WithProbes", publish);
            Assert.Contains("'-p:MomokaProbes='", publish);
            Assert.Contains("artifacts\\probe-publish", publish);
            Assert.Contains("-WithProbes 只生成带探针验证件", publish);

            var verify = Read("tools/verify-publish.ps1");
            Assert.Contains("[switch]$WithProbes", verify);
            Assert.Contains("Momoka.Probes=0", verify);
            Assert.Contains("Momoka.Probes=1", verify);
            Assert.Contains("Momoka.SelfCheckIsolation=1", verify);
            Assert.True(
                verify.IndexOf("$hasProbeMarker = Test-MomokaMetadata", StringComparison.Ordinal)
                < verify.IndexOf("verify-mpv-payload.ps1') @payloadVerification", StringComparison.Ordinal),
                "探针标记断言必须早于载荷校验：混用上架件与带探针件时应按标记立即拒绝");

            var gate = Read("tools/probe-gate.ps1");
            Assert.Contains("artifacts/probe-publish/win-x64/Momoka.exe", gate);
            Assert.Contains("Assert-ProbeExecutable", gate);
            Assert.Contains("Momoka.Probes", gate);
            Assert.Contains("probe-build-marker-guard", gate);

            var selfcheck = Read("tools/selfcheck-diff.ps1");
            Assert.Contains("artifacts\\probe-publish\\win-x64\\Momoka.exe", selfcheck);
            Assert.Contains("Momoka.Probes=1", selfcheck);
            Assert.Contains("Momoka.SelfCheckIsolation", selfcheck);

            var isolation = Read("tools/test-probe-isolation.ps1");
            Assert.Contains("ReadToEndAsync()", isolation);
            Assert.Contains("StandardErrorEncoding = [Text.Encoding]::GetEncoding(0)", isolation);
            Assert.Contains("Invoke-Rejection 'dual-screen'", isolation);
            Assert.Contains("'Momoka.DualScreen' '1'", isolation);
            Assert.Contains("[Text.Encoding]::GetEncoding(0)", gate);
            Assert.True(
                isolation.IndexOf("ReadToEndAsync()", StringComparison.Ordinal)
                < isolation.IndexOf("WaitForExit(15000)", StringComparison.Ordinal),
                "失败关闭回归必须先异步读流再等退出，避免挂死时同步 ReadToEnd() 永久阻塞");

            var selfcheckRegression = Read("tools/test-selfcheck-diff.ps1");
            Assert.DoesNotContain("[char]23", selfcheckRegression);
            Assert.Contains("$isolationKey = 'Momoka.SelfCheckIsolation'", selfcheckRegression);
            Assert.Contains("[char]$isolationKey.Length", selfcheckRegression);

            var fixtureScan = Read("tools/verify-publish.ps1");
            Assert.Contains("Get-ChildItem -LiteralPath $fixtureDirectory -File -Force -Recurse", fixtureScan);
        });
    }

    private static string StripComments(string source)
    {
        var withoutBlocks = Regex.Replace(source, @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);
        return Regex.Replace(withoutBlocks, @"//[^\r\n]*", string.Empty);
    }

    private static string Read(string relative) => File.ReadAllText(Path.Combine(RepositoryRoot(), relative));

    private static string RepositoryRoot()
    {
        for (var root = new DirectoryInfo(AppContext.BaseDirectory); root is not null; root = root.Parent)
            if (File.Exists(Path.Combine(root.FullName, "Momoka.sln"))) return root.FullName;
        throw new AssertionException("找不到本树测试源");
    }
}
