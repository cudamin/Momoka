using System.Runtime.InteropServices;
using System.Text.Json;
using Momoka.Configuration;
using static Momoka.Tests.TestHarness;
using static Momoka.Shell.ShellNavigationProbe;

namespace Momoka.Tests;

internal static class SettingsRestartTests
{
    internal static void Register()
    {
        Test("动画跨进程快照仅接受同产物匿名目录里的完整六组值", () =>
        {
            using var files = new FixtureDirectory();
            var previousId = Environment.ProcessId + 1;
            var prior = $"shell-probe-20261227-012345678-{previousId}";
            var current = Directory.CreateDirectory(Path.Combine(files.FullName, $"shell-probe-20261227-012346678-{Environment.ProcessId}"));
            var logs = Directory.CreateDirectory(Path.Combine(files.FullName, prior, "logs"));
            var path = Path.Combine(logs.FullName, RestartFile);
            var snapshots = (from level in Enum.GetValues<UiAnimationLevel>()
                             from gpu in new[] { false, true }
                             select new AnimationSnapshot(AppSettings.CurrentSchemaVersion, new(level, gpu, level != UiAnimationLevel.Off))).ToArray();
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
                expected with { States = snapshots[..5] }, expected with { States = [.. snapshots[..5], snapshots[0]] },
                expected with { States = [.. snapshots[..5], snapshots[5] with { SchemaVersion = 0 }] },
                expected with { States = [.. snapshots[..5], snapshots[5] with { Ui = new((UiAnimationLevel)9, true, true) }] },
                expected with { States = [.. snapshots[..5], snapshots[5] with { Ui = new(UiAnimationLevel.Full, true, false) }] }
            })
            {
                Store(broken);
                Assert.Throws<InvalidDataException>(() => Read(), JsonSerializer.Serialize(broken));
            }
            var valid = JsonSerializer.Serialize(expected);
            foreach (var broken in new[] { "{}", "{", valid.Replace("\"GpuAnimationsEnabled\":false,", "", StringComparison.Ordinal),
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
