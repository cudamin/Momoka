using System.Text.Json;
using Momoka.Configuration;
using Momoka.Infrastructure;
using Momoka.Mpv;
using Momoka.Playback;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static partial class ShortcutTests
{
    private static void RegisterNativeMenu()
    {
        RegisterSelectionMenus();
        Test("播放辅助信息快捷键：两项默认独立，不占用原有播放信息和统计键", () =>
        {
            var bindings = Empty();
            foreach (var (action, key, label) in new[]
            {
                (PlayerMenuCatalog.NetworkSpeedAction, "N", "实时网速显示开关"),
                (PlayerMenuCatalog.FileInfoAction, "F", "文件信息显示开关")
            })
            {
                var stroke = Key(key, ctrl: true);
                Assert.Equal(stroke, ShortcutCatalog.Resolve(bindings)[action]);
                Assert.Equal(action, ShortcutCatalog.Lookup(bindings, stroke));
                Assert.Equal(label, ShortcutCatalog.Label(action));
                Assert.Equal(action, VideoWindowShortcuts.Bindings(bindings)["Ctrl+" + key.ToLowerInvariant()]);
                Assert.Null(AdditionalShortcuts.Command(action));
            }
            Assert.True(ShortcutCatalog.DefaultsAreUnique());
            Assert.Equal("show-playback-info", ShortcutCatalog.Lookup(bindings, Key("I", ctrl: true)));
            Assert.Equal("show-stats", ShortcutCatalog.Lookup(bindings, Key("I")));
            Assert.Equal("toggle-stats", ShortcutCatalog.Lookup(bindings, Key("I", shift: true)));
            Assert.Equal("next-episode", ShortcutCatalog.Lookup(bindings, Key("N")));
            Assert.Equal("toggle-fullscreen", ShortcutCatalog.Lookup(bindings, Key("F")));
        });
        Test("播放辅助信息快捷键：逐项改绑、解绑和恢复默认同时更新两种播放器映射", () =>
        {
            foreach (var (action, key, other) in new[]
            {
                (PlayerMenuCatalog.NetworkSpeedAction, "N", PlayerMenuCatalog.FileInfoAction),
                (PlayerMenuCatalog.FileInfoAction, "F", PlayerMenuCatalog.NetworkSpeedAction)
            })
            {
                var original = Key(key, ctrl: true);
                var next = Key("F23", ctrl: true);
                var pending = ShortcutCatalog.Rebind(Empty(), action, next);
                Assert.Null(pending.Conflict);
                var saved = ShortcutCatalog.Clean(pending.Bindings);
                Assert.Equal(action, ShortcutCatalog.Lookup(saved, next));
                Assert.Null(ShortcutCatalog.Lookup(saved, original));
                Assert.Equal(action, VideoWindowShortcuts.Bindings(saved)["Ctrl+F23"]);
                Assert.Equal("", VideoWindowShortcuts.Bindings(saved)["Ctrl+" + key.ToLowerInvariant()]);
                Assert.Equal(ShortcutCatalog.Resolve(Empty())[other], ShortcutCatalog.Resolve(saved)[other]);
                var cleared = ShortcutCatalog.Clean(ShortcutCatalog.Clear(saved, action));
                Assert.Equal("", cleared[action]);
                Assert.Null(ShortcutCatalog.Lookup(cleared, next));
                Assert.True(ShortcutCatalog.Resolve(cleared)[action].IsEmpty);
                Assert.False(VideoWindowShortcuts.Bindings(cleared).Values.Contains(action));
                var restored = ShortcutCatalog.Rebind(cleared, action, original);
                Assert.Null(restored.Conflict);
                Assert.False(restored.Bindings.ContainsKey(action));
                Assert.Equal(action, ShortcutCatalog.Lookup(restored.Bindings, original));
            }
        });
        Test("播放辅助信息快捷键：旧配置中的用户绑定优先，保存重读不抢新默认键", () =>
        {
            var settings = SettingsMigration.FromJson(
                """{"SchemaVersion":30,"Shortcuts":{"Bindings":{"toggle-pause":"Ctrl+N","toggle-mute":"Ctrl+F"}}}""",
                PassthroughSecretProtector.Instance);
            var restarted = SettingsMigration.FromJson(JsonSerializer.Serialize(settings), PassthroughSecretProtector.Instance);
            var bindings = restarted.Shortcuts.Bindings;
            Assert.Equal("toggle-pause", ShortcutCatalog.Lookup(bindings, Key("N", ctrl: true)));
            Assert.Equal("toggle-mute", ShortcutCatalog.Lookup(bindings, Key("F", ctrl: true)));
            var resolved = ShortcutCatalog.Resolve(bindings);
            Assert.True(resolved[PlayerMenuCatalog.NetworkSpeedAction].IsEmpty);
            Assert.True(resolved[PlayerMenuCatalog.FileInfoAction].IsEmpty);
            var native = VideoWindowShortcuts.Bindings(bindings);
            Assert.Equal("toggle-pause", native["Ctrl+n"]);
            Assert.Equal("toggle-mute", native["Ctrl+f"]);
            var hints = PlayerMenuCatalog.ShortcutTexts(bindings);
            Assert.False(hints.ContainsKey(PlayerMenuCatalog.NetworkSpeedAction));
            Assert.False(hints.ContainsKey(PlayerMenuCatalog.FileInfoAction));
        });
        Test("播放辅助信息菜单：当前快捷键提示跟随改绑和解绑，宿主动作保持一致", () =>
        {
            foreach (var (action, key) in new[]
            {
                (PlayerMenuCatalog.NetworkSpeedAction, "N"),
                (PlayerMenuCatalog.FileInfoAction, "F")
            })
            {
                var row = PlayerMenuCatalog.Commands.Single(node => node.HostAction == action);
                Assert.Equal(action, row.Shortcut);
                Assert.Equal(0, row.Commands.Count);
                Assert.Equal("Ctrl + " + key, PlayerMenuCatalog.ShortcutTexts(Empty())[row.Shortcut!]);
                var rebound = ShortcutCatalog.Rebind(Empty(), action, Key("F23", ctrl: true));
                Assert.Equal("Ctrl + F23", PlayerMenuCatalog.ShortcutTexts(rebound.Bindings)[row.Shortcut!]);
                var cleared = ShortcutCatalog.Clear(rebound.Bindings, action);
                Assert.False(PlayerMenuCatalog.ShortcutTexts(cleared).ContainsKey(row.Shortcut!));
            }
        });
        Test("独占窗口将 Shift 加数字和标点作为单独的字符绑定", () =>
        {
            var bindings = VideoWindowShortcuts.Bindings(new Dictionary<string, string>
            {
                ["toggle-pause"] = "1",
                ["toggle-pin"] = "Shift+1",
                ["toggle-fullscreen"] = "Ctrl+Shift+3",
                ["toggle-mute"] = "Shift+Equal"
            });
            Assert.Equal("toggle-pause", bindings["1"]);
            Assert.Equal("toggle-pin", bindings["!"]);
            Assert.Equal("toggle-fullscreen", bindings["Ctrl+SHARP"]);
            Assert.Equal("toggle-mute", bindings["+"]);
        });
        Test("扩展播放菜单：调色、滤镜与主次字幕都有可执行快捷键", () =>
        {
            foreach (var id in new[] { "video-aspect-cycle", "video-rotate-left", "video-rotate-right",
                "video-crop", "video-reset", "video-icc", "video-nonlinear", "contrast-decrease",
                "hue-increase", "color-reset", "deband-toggle", "hdr-visualize", "video-next",
                "secondary-subtitle-next", "secondary-subtitle-toggle", "secondary-subtitle-delay-decrease",
                "subtitle-blend", "subtitle-color-compat", "subtitle-border-scale", "screenshot-subtitles",
                "screenshot-each-frame-video", "osd-timeline", "vf-flip-horizontal" })
            {
                Assert.True(ShortcutCatalog.Actions.Any(action => action.Id == id), id);
                var plan = AdditionalShortcuts.Plan(id);
                Assert.NotNull(plan, id);
                Assert.True(plan!.Commands.Count > 0, id);
                Assert.True(plan.Notice.Length > 0, id);
            }
        });
        Test("扩展播放菜单：左右旋转不抢走已有字幕跳句快捷键", () =>
        {
            var resolved = ShortcutCatalog.Resolve(Empty());
            Assert.Equal("subtitle-seek-previous", ShortcutCatalog.Lookup(Empty(), Key("Left", ctrl: true)));
            Assert.Equal("subtitle-seek-next", ShortcutCatalog.Lookup(Empty(), Key("Right", ctrl: true)));
            Assert.True(resolved.ContainsKey("video-rotate-left"));
            Assert.True(ShortcutCatalog.DefaultsAreUnique());
        });
        Test("扩展播放菜单：菜单与快捷键共用完整命令和通知", () =>
        {
            foreach (var node in PlayerMenuCatalog.Commands.Where(node => node.Shortcut is not null))
            {
                if (AdditionalShortcuts.Plan(node.Shortcut!) is not { } plan) continue;
                Assert.Equal(string.Join(';', node.Commands.Select(command => string.Join('|', command))),
                    string.Join(';', plan.Commands.Select(command => string.Join('|', command))), node.Shortcut!);
                Assert.Equal(node.Notice, plan.Notice, node.Shortcut!);
            }
        });
        Test("单命令快捷键：逐项核对原参数，复合动作和菜单专有动作不拆成第一步", () =>
        {
            var expected = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["screenshot"] = "screenshot|scaled+subtitles",
                ["screenshot-original"] = "screenshot|video",
                ["toggle-subtitle"] = "cycle|sub-visibility",
                ["subtitle-next"] = "cycle|sid",
                ["subtitle-previous"] = "cycle|sid|down",
                ["audio-next"] = "cycle|aid",
                ["audio-previous"] = "cycle|aid|down",
                ["frame-forward"] = "frame-step",
                ["frame-backward"] = "frame-back-step",
                ["seek-start"] = "seek|0|absolute+exact",
                ["revert-seek"] = "revert-seek",
                ["show-stats"] = "script-binding|stats/display-stats",
                ["toggle-stats"] = "script-binding|stats/cycle-stats",
                ["seek-backward-fine"] = "seek|-1|relative+exact",
                ["seek-forward-fine"] = "seek|1|relative+exact",
                ["subtitle-seek-previous"] = "sub-seek|-1",
                ["subtitle-seek-next"] = "sub-seek|1",
                ["video-zoom-out"] = "add|video-zoom|-0.1",
                ["video-zoom-in"] = "add|video-zoom|0.1",
                ["video-zoom-reset"] = "set|video-zoom|0",
                ["video-pan-left"] = "add|video-pan-x|-0.1",
                ["video-pan-right"] = "add|video-pan-x|0.1",
                ["video-pan-up"] = "add|video-pan-y|-0.1",
                ["video-pan-down"] = "add|video-pan-y|0.1",
                ["subtitle-scale-down"] = "add|sub-scale|-0.1",
                ["subtitle-scale-up"] = "add|sub-scale|0.1",
                ["subtitle-position-up"] = "add|sub-pos|-1",
                ["subtitle-position-down"] = "add|sub-pos|1",
                ["subtitle-render-style"] = "cycle|sub-ass-override",
                ["subtitle-timing-fix"] = "cycle|sub-fix-timing",
                ["subtitle-ass-margins"] = "cycle|sub-ass-force-margins",
                ["subtitle-srt-margins"] = "cycle|sub-use-margins",
                ["subtitle-pgs-margins"] = "cycle|stretch-image-subs-to-screen",
                ["subtitle-pgs-gray"] = "cycle|sub-gray",
                ["subtitle-reload"] = "sub-reload",
                ["toggle-ab-loop"] = "ab-loop",
                ["toggle-loop"] = "cycle-values|loop-file|inf|no"
            };
            foreach (var action in ShortcutCatalog.Actions)
            {
                var command = AdditionalShortcuts.Command(action.Id);
                if (!expected.Remove(action.Id, out var text)) Assert.Null(command, action.Id);
                else Assert.Equal(text, string.Join('|', command!), action.Id);
            }
            Assert.Equal(0, expected.Count);
            Assert.Null(AdditionalShortcuts.Command("Screenshot"));
            Assert.Equal("画面缩放：${video-zoom}", AdditionalShortcuts.Plan("video-zoom-reset")!.Notice);
            Assert.Equal("画面位置：${video-pan-x} / ${video-pan-y}", AdditionalShortcuts.Plan("video-pan-reset")!.Notice);
            Assert.Equal("片段循环：${ab-loop-a} - ${ab-loop-b}", AdditionalShortcuts.Plan("clear-ab-loop")!.Notice);
        });
        Test("播放菜单的快捷键区分方向、输出模式和滤镜，单选项只写自己的勾选值", () =>
        {
            var bound = PlayerMenuCatalog.Commands.Where(node => node.Shortcut != null)
                .ToDictionary(node => node.Shortcut!, StringComparer.Ordinal);
            Assert.Equal(118, bound.Count);
            foreach (var row in PlayerMenuCatalog.Commands.Where(node => node.Shortcut == null && node.HostAction is null))
            {
                Assert.True(row.State is { Radio: true }, row.Label);
                Assert.Equal($"set|{row.State!.Property}|{row.State.Value}", string.Join('|', row.Commands.Single()), row.Label);
            }
            foreach (var property in new[] { "contrast", "brightness", "gamma", "saturation", "hue" })
            {
                Assert.Equal($"add|{property}|-1", Command(property + "-decrease"));
                Assert.Equal($"add|{property}|1", Command(property + "-increase"));
            }
            Assert.Equal("cycle-values|video-rotate|0|270|180|90", Command("video-rotate-left"));
            Assert.Equal("cycle-values|video-rotate|0|90|180|270", Command("video-rotate-right"));
            Assert.Equal("vf|toggle|vflip", Command("vf-flip-vertical"));
            Assert.Equal("vf|toggle|hflip", Command("vf-flip-horizontal"));
            Assert.Equal("set|interpolation|no", Command("video-interpolation-off"));
            Assert.Equal("auto", bound["hdr-output"].Commands.Single(command => command[1] == "target-trc")[2]);
            Assert.Equal("bt.1886", bound["hdr-sdr"].Commands.Single(command => command[1] == "target-trc")[2]);

            string Command(string id) => string.Join('|', bound[id].Commands.Single());
        });
        Test("扩展播放菜单：新增属性跟随换片复位而轨道选择不混入默认属性", () =>
        {
            foreach (var name in new[] { "sigmoid-upscaling", "d3d11-flip",
                "tone-mapping-visualize", "blend-subtitles", "sub-vsfilter-bidi-compat", "sub-ass-style-overrides",
                "sub-ass-vsfilter-color-compat", "sub-ass-use-video-data", "hr-seek-framedrop" })
                Assert.True(InlineSwitch.PerFilmNames.Contains(name), name);
            foreach (var name in new[] { "chapter", "vid", "sid", "aid" })
                Assert.False(InlineSwitch.PerFilmNames.Contains(name), name);
        });
        Test("扩展播放菜单：每个新增动作都执行真实目录，要求属性完整且恢复入口可达", () =>
        {
            // 按原生菜单目录选动作，不让核心快捷键增减改变这项覆盖的边界。
            foreach (var action in NativeMenuShortcuts.Actions)
            {
                var node = AdditionalShortcuts.Plan(action.Id);
                Assert.NotNull(node, action.Id);
                Assert.True(node!.Commands.Count > 0, action.Id);
                foreach (var command in node.Commands.Where(command => command.Count > 1
                    && command[0] is "set" or "cycle" or "cycle-values" or "add"))
                    if (command[1] != "chapter") Assert.True(node.RequireProperties.Contains(command[1]), action.Id);
            }
            var reset = AdditionalShortcuts.Plan("subtitle-reset")!;
            Assert.Equal(PlayerMenuRequirement.Subtitle, reset.Requirement);
            Assert.True(reset.Commands.Any(command => command[1] == "secondary-sub-delay"));
            Assert.True(AdditionalShortcuts.Plan("screenshot-each-frame-video")!.Requirement.HasFlag(PlayerMenuRequirement.ManagedCapture));
            Assert.False(PlayerMenuCatalog.Commands.Any(node => node.Commands.Any(command => command.Contains("vd-lavc-assume-old-x264"))));
        });
        Test("播放分析：已装箱脚本入口与能力要求共用目录", () =>
        {
            foreach (var id in new[] { "video-detect-crop", "skip-to-silence" })
            {
                var node = AdditionalShortcuts.Plan(id)!;
                Assert.Equal("script-message-to", node.Commands.Single()[0]);
                Assert.Equal(MpvAnalysis.ScriptName, node.Commands.Single()[1]);
                Assert.True(node.RequireProperties.Contains(MpvAnalysis.ReadyProperty));
                Assert.Equal("", node.Notice);
            }
            foreach (var value in new[] { "yes", "true", "1", "\"true\"" }) Assert.True(MpvAnalysis.IsTrue(value));
            Assert.False(MpvAnalysis.IsTrue("false"));
        });
        Test("独占快捷键：Shift 数字和标点转换成 Windows 产生的字符", () =>
        {
            Assert.Equal("!", VideoWindowShortcuts.Key(Key("1", shift: true)));
            Assert.Equal("Ctrl+SHARP", VideoWindowShortcuts.Key(Key("3", ctrl: true, shift: true)));
            Assert.Equal("+", VideoWindowShortcuts.Key(Key("Equal", shift: true)));
            Assert.Equal("Z", VideoWindowShortcuts.Key(Key("Z", shift: true)));
            Assert.Equal("Shift+LEFT", VideoWindowShortcuts.Key(Key("Left", shift: true)));
        });
        Test("独占快捷键：相同设置按窗口布局翻译，切换布局替换原有字符", () =>
        {
            var bindings = new Dictionary<string, string>
            {
                ["toggle-pause"] = "Shift+1",
                ["toggle-fullscreen"] = "Ctrl+BracketLeft",
                ["toggle-pin"] = "Ctrl+Shift+Z",
                ["toggle-mute"] = "Oem8",
                ["take-skip"] = "Shift+1"
            };
            int FirstLayout(KeyStroke stroke) => stroke.Key switch
            {
                "1" when stroke.Shift => '!',
                "BracketLeft" when stroke.Ctrl => '[',
                "Z" when stroke.Ctrl && stroke.Shift => 'Z',
                _ => 0
            };
            int SecondLayout(KeyStroke stroke) => stroke.Key switch
            {
                "1" when stroke.Shift => '1',
                "BracketLeft" when stroke.Ctrl => 'ü',
                // Some layouts return lowercase ASCII despite Shift. mpv still normalizes it.
                "Z" when stroke.Ctrl && stroke.Shift => 'z',
                "Oem8" => 'µ',
                _ => 0
            };
            var first = VideoWindowShortcuts.Bindings(bindings, translate: FirstLayout);
            var second = VideoWindowShortcuts.Bindings(bindings, translate: SecondLayout);
            Assert.Equal("toggle-pause", first["!"]);
            Assert.Equal("toggle-fullscreen", first["Ctrl+["]);
            Assert.Equal("toggle-pin", first["Ctrl+Z"]);
            Assert.False(first.ContainsKey("0xB5"));
            Assert.Equal("toggle-pause", second["1"]);
            Assert.Equal("toggle-fullscreen", second["Ctrl+0xFC"]);
            Assert.Equal("toggle-pin", second["Ctrl+Z"]);
            Assert.Equal("toggle-mute", second["0xB5"]);
            Assert.False(second.ContainsKey("!"));
            Assert.Equal(ShortcutCatalog.TakeSkip, VideoWindowShortcuts.Bindings(bindings, true, SecondLayout)["1"]);
        });
        Test("独占快捷键：字符无效时不注册，物理键变成同一字符时保留显式绑定", () =>
        {
            Assert.True(VideoWindowShortcuts.CanTranslate("Oem8"));
            Assert.False(VideoWindowShortcuts.CanTranslate("Control"));
            Assert.Null(VideoWindowShortcuts.Key(Key("Oem8"), _ => 0));
            Assert.Null(VideoWindowShortcuts.Key(Key("A"), _ => 0xD800));
            Assert.Null(VideoWindowShortcuts.Key(Key("A"), _ => 0x10FFFF));
            Assert.Equal("0x1F37F", VideoWindowShortcuts.Key(Key("A"), _ => 0x1F37F));
            var bindings = new Dictionary<string, string> { ["toggle-pause"] = "Equal" };
            var mapped = VideoWindowShortcuts.Bindings(bindings, translate: stroke => stroke.Key is "Equal" or "F" ? 'f' : 0);
            Assert.Equal("toggle-pause", mapped["f"]);
        });
        Test("扩展播放菜单：标点键可持久化并转换成mpv名称", () =>
        {
            foreach (var pair in new[] { ("Minus", "-"), ("Equal", "="), ("Comma", ","),
                ("Period", "."), ("Backquote", "`") })
            {
                var stroke = Key(pair.Item1, ctrl: true);
                Assert.True(ShortcutCatalog.TryParse(ShortcutCatalog.Serialize(stroke), out var parsed));
                Assert.Equal(stroke, parsed);
                Assert.Equal("Ctrl+" + pair.Item2, VideoWindowShortcuts.Key(stroke));
                Assert.Equal("Ctrl + " + pair.Item2, ShortcutCatalog.Format(stroke));
            }
        });
    }
}
