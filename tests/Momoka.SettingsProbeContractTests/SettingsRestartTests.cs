using System.Runtime.InteropServices;
using System.Text.Json;
using Momoka.Configuration;
using Momoka.Infrastructure;
using static Momoka.Tests.TestHarness;
using static Momoka.Shell.ShellNavigationProbe;

namespace Momoka.Tests;

internal static class SettingsRestartTests
{
    internal static void Register()
    {
        Test("恢复默认搜索失败保留结果、导航和焦点阶段，不把超时当作通过", () =>
        {
            var source = File.ReadAllText(Path.Combine(SettingsProbeInputs.SourceRoot, "src/Momoka.Shell/ShellNavigationProbe.SettingsOpening.cs"));
            var body = source.Split("async Task<T> SearchAsync<T>", StringSplitOptions.None)[1]
                .Split("async Task ConfirmAsync", StringSplitOptions.None)[0];
            foreach (var stage in new[] { "results", "navigation", "focus", "complete" })
                Assert.Contains("\"" + stage + "\"", body);
            Assert.Contains("finally", body);
            // 源码经 dotnet format 自动换行后，按空白归一核对同一调用与字段。
            var compact = string.Join(" ", body.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            Assert.Contains("steps.Add(new { query, waiting,", compact);
            Assert.Contains("page.SearchNavigationReading", body);
            var focus = body.IndexOf("Require(search.Focus(FocusState.Keyboard)", StringComparison.Ordinal);
            var frame = body.IndexOf("await WaitForDiagnosticsFrameAsync();", focus, StringComparison.Ordinal);
            var text = body.IndexOf("search.Text = query;", StringComparison.Ordinal);
            Assert.True(focus >= 0 && frame > focus && text > frame, "搜索提交须等待控件聚焦通知，不能让迟到的 GotFocus 取消新请求");
            Assert.Contains("await UntilAsync(() => Visible(control)", body);
            Assert.False(body.Contains("catch", StringComparison.Ordinal));
        });
        Test("真实设置存档区分仅恢复外观、取消、全局恢复及重复通知", () =>
        {
            using var files = new FixtureDirectory();
            var paths = new AppPaths(files.FullName);
            var store = new SettingsStore(paths, PassthroughSecretProtector.Instance);
            var live = new AppSettings();
            live.Ui.AnimationLevel = UiAnimationLevel.Reduced;
            live.Ui.GpuAnimationsEnabled = true;
            live.Ui.UiAnimationHardwareAcceleration = true;
            store.Save(live);
            var before = File.ReadAllText(paths.SettingsFile);
            CheckAnimationResetArchive(before, false, true, 1, 0, 0);
            CheckAnimationResetArchive(before, false, false, 0, 0, 0);
            Assert.Throws<InvalidDataException>(() => CheckAnimationResetArchive(before, false, true, 0, 0, 0), "外观未保存");
            Assert.Throws<InvalidDataException>(() => CheckAnimationResetArchive(before, false, true, 1, 1, 0), "外观误发动效变化");
            Assert.Throws<InvalidDataException>(() => CheckAnimationResetArchive(before, false, false, 1, 0, 0), "取消仍保存");
            Assert.Throws<InvalidDataException>(() => CheckAnimationResetArchive(before, true, false, 1, 1, 1), "确认未重置");
            SettingsReset.Restore(live);
            store.Save(live);
            var reset = File.ReadAllText(paths.SettingsFile);
            CheckAnimationResetArchive(reset, true, false, 1, 1, 1);
            Assert.Equal(UiAnimationLevel.Full, store.LoadStrict().Ui.AnimationLevel);
            Assert.False(store.LoadStrict().Ui.GpuAnimationsEnabled);
            Assert.False(store.LoadStrict().Ui.UiAnimationHardwareAcceleration);
            Assert.Throws<InvalidDataException>(() => CheckAnimationResetArchive(reset, false, false, 0, 0, 0), "取消却执行了恢复");
            Assert.Throws<InvalidDataException>(() => CheckAnimationResetArchive(reset, true, true, 1, 1, 1), "混淆两种恢复");
            foreach (var count in new[] { 0, 2 })
            {
                Assert.Throws<InvalidDataException>(() => CheckAnimationResetArchive(reset, true, false, count, 1, 1));
                Assert.Throws<InvalidDataException>(() => CheckAnimationResetArchive(reset, true, false, 1, count, 1));
                Assert.Throws<InvalidDataException>(() => CheckAnimationResetArchive(reset, true, false, 1, 1, count));
            }
            foreach (var broken in new object[]
            {
                new { }, new { Ui = new { } }, new { Ui = new { AnimationsEnabled = false } },
                new { Ui = new { AnimationsEnabled = true, AnimationLevel = 2 } },
                new { Ui = new { AnimationsEnabled = true, GpuAnimationsEnabled = false } },
                new { Ui = new { AnimationsEnabled = true, AnimationLevel = (int?)null } },
                new { Ui = new { AnimationsEnabled = true, GpuAnimationsEnabled = (bool?)null } },
                new { Ui = new { AnimationsEnabled = true, AnimationLevel = 1, GpuAnimationsEnabled = false } },
                new { Ui = new { AnimationsEnabled = true, AnimationLevel = 2, GpuAnimationsEnabled = true } }
            })
            {
                var json = JsonSerializer.Serialize(broken);
                Assert.Throws<InvalidDataException>(() => CheckAnimationResetArchive(json, true, false, 1, 1, 1), json);
                Assert.Throws<InvalidDataException>(() => CheckAnimationResetArchive(json, false, false, 0, 0, 0), json);
            }
        });

        Test("动画跨进程快照仅接受同产物匿名目录里的完整十二组独立偏好", () =>
        {
            using var files = new FixtureDirectory();
            var previousId = Environment.ProcessId + 1;
            var prior = $"shell-probe-20261227-012345678-{previousId}";
            var current = Directory.CreateDirectory(Path.Combine(files.FullName, $"shell-probe-20261227-012346678-{Environment.ProcessId}"));
            var logs = Directory.CreateDirectory(Path.Combine(files.FullName, prior, "logs"));
            var path = Path.Combine(logs.FullName, RestartFile);
            var snapshots = (from level in Enum.GetValues<UiAnimationLevel>()
                             from gpu in new[] { false, true }
                             from hardware in new[] { false, true }
                             select new AnimationSnapshot(AppSettings.CurrentSchemaVersion, new(level, gpu, level != UiAnimationLevel.Off, hardware))).ToArray();
            var expected = new AnimationRestart(RestartMarker, RestartBuild, prior, previousId, snapshots);
            void Store(AnimationRestart value) => File.WriteAllText(path, JsonSerializer.Serialize(value));
            AnimationRestart Read() => ReadAnimationRestart(current.FullName, prior);
            Assert.Throws<InvalidDataException>(() => Read(), "缺失文件");
            Store(expected);
            Assert.True(Read().States.SequenceEqual(snapshots));
            foreach (var name in new[] { current.Name, files.FullName, "..", "settings.json", prior + "\\logs", "../" + prior,
                prior + "\n", prior + ":suffix", "shell-probe-20260230-012345678-1" })
                Assert.Throws<InvalidDataException>(() => ReadAnimationRestart(current.FullName, name), name);
            foreach (var broken in new[]
            {
                expected with { Run = current.Name }, expected with { ProcessId = Environment.ProcessId },
                expected with { Marker = "other" }, expected with { Build = Guid.Empty },
                expected with { States = snapshots[..11] }, expected with { States = [.. snapshots[..11], snapshots[0]] },
                expected with { States = [.. snapshots[..11], snapshots[11] with { SchemaVersion = 0 }] },
                expected with { States = [.. snapshots[..11], snapshots[11] with { Ui = new((UiAnimationLevel)9, true, true, true) }] },
                expected with { States = [.. snapshots[..11], snapshots[11] with { Ui = new(UiAnimationLevel.Full, true, false, true) }] }
            })
            {
                Store(broken);
                Assert.Throws<InvalidDataException>(() => Read(), JsonSerializer.Serialize(broken));
            }
            var valid = JsonSerializer.Serialize(expected);
            foreach (var broken in new[] { "{}", "{", valid.Replace("\"GpuAnimationsEnabled\":false,", "", StringComparison.Ordinal),
                valid.Replace(",\"UiAnimationHardwareAcceleration\":false", "", StringComparison.Ordinal),
                valid.Replace("\"States\":", "\"Extra\":false,\"States\":", StringComparison.Ordinal),
                valid.Replace("\"AnimationLevel\":0", "\"AnimationLevel\":1,\"AnimationLevel\":0", StringComparison.Ordinal) })
            {
                File.WriteAllText(path, broken);
                Assert.Throws<JsonException>(() => Read());
            }
            File.WriteAllText(path, new string('x', 4097));
            Assert.Throws<InvalidDataException>(() => Read(), "超长");
            Store(expected);
            Assert.True(Read().States.SequenceEqual(snapshots));
            // 成对链接仅指向这个夹具的匿名数据。目录所有权和最终清理由 FixtureDirectory 管理。
            Assert.True(CreateHardLink(Path.Combine(logs.FullName, "alias.json"), path, 0));
            Assert.Throws<InvalidDataException>(() => Read(), "硬链接");
            Assert.Equal(valid, File.ReadAllText(path));
        });
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string link, string target, nint reserved);
}
