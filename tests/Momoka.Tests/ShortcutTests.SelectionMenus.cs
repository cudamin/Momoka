using System.Text.Json;
using Momoka.Configuration;
using Momoka.Infrastructure;
using Momoka.Mpv;
using Momoka.Playback;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static partial class ShortcutTests
{
    private static readonly (string Action, KeyStroke Key, string Label, string? NativeMenu)[] SelectionMenus =
    [
        ("open-subtitle-menu", Key("J", ctrl: true), "打开字幕选择", "uosc/subtitles"),
        ("open-episode-menu", Key("P", ctrl: true), "打开选集列表", "uosc/momoka-ui-episodes"),
        ("open-audio-menu", Key("A", ctrl: true), "打开音轨选择", "uosc/audio"),
        ("open-chapter-menu", Key("C"), "打开章节列表", "uosc/chapters"),
        ("open-version-menu", Key("B", ctrl: true), "打开版本列表", "uosc/momoka-ui-versions"),
        ("open-danmaku-menu", Key("M", ctrl: true), "打开弹幕设置", "uosc/momoka-ui-danmaku"),
        ("open-queue-menu", Key("Q", ctrl: true), "打开待播队列", null),
        ("open-speed-menu", Key("E", ctrl: true), "打开倍速选择", null)
    ];

    private static void RegisterSelectionMenus()
    {
        Test("播放选择菜单快捷键：两种播放器共用默认键和现有选择器，保留单键挑轨与换集", () =>
        {
            foreach (var (action, stroke, label, nativeMenu) in SelectionMenus)
            {
                Assert.Equal(stroke, ShortcutCatalog.Resolve(Empty())[action]);
                Assert.Equal(action, ShortcutCatalog.Lookup(Empty(), stroke));
                Assert.Equal(label, ShortcutCatalog.Label(action));
                Assert.Equal(action, VideoWindowShortcuts.Bindings(Empty())[VideoWindowShortcuts.Key(stroke)!]);
                Assert.Equal(nativeMenu, VideoWindowShortcuts.SelectionMenuBinding(action));
                Assert.Equal(new VideoWindowMessage(VideoWindowContract.Shortcut, action),
                    VideoWindowContract.Parse([VideoWindowContract.Shortcut, action])!.Value);
                Assert.Null(AdditionalShortcuts.Plan(action));
                Assert.False(ShortcutCatalog.IsBrowsing(action));
            }
            Assert.Equal("subtitle-next", ShortcutCatalog.Lookup(Empty(), Key("J")));
            Assert.Equal("subtitle-previous", ShortcutCatalog.Lookup(Empty(), Key("J", shift: true)));
            Assert.Equal("previous-episode", ShortcutCatalog.Lookup(Empty(), Key("P")));
            Assert.Equal("audio-next", ShortcutCatalog.Lookup(Empty(), Key("A")));
            Assert.Equal("audio-previous", ShortcutCatalog.Lookup(Empty(), Key("A", shift: true)));
            Assert.Equal("video-detect-crop", ShortcutCatalog.Lookup(Empty(), Key("C", shift: true)));
            Assert.Equal("chapter-mark", ShortcutCatalog.Lookup(Empty(), Key("C", alt: true)));
            Assert.Null(VideoWindowShortcuts.SelectionMenuBinding("unknown-menu"));
            Assert.True(ShortcutCatalog.DefaultsAreUnique());
        });
        Test("播放选择菜单快捷键：改绑、解绑、保存重读和恢复默认同步两种播放器", () =>
        {
            foreach (var (action, original, _, nativeMenu) in SelectionMenus)
            {
                var custom = Key("F22", ctrl: true);
                var pending = ShortcutCatalog.Rebind(Empty(), action, custom);
                Assert.Null(pending.Conflict);
                var settings = new AppSettings();
                settings.Shortcuts.Bindings = ShortcutCatalog.Clean(pending.Bindings);
                var restarted = SettingsMigration.FromJson(JsonSerializer.Serialize(settings), PassthroughSecretProtector.Instance);
                var saved = restarted.Shortcuts.Bindings;
                Assert.Equal(action, ShortcutCatalog.Lookup(saved, custom));
                Assert.Null(ShortcutCatalog.Lookup(saved, original));
                Assert.Equal(action, VideoWindowShortcuts.Bindings(saved)["Ctrl+F22"]);
                Assert.Equal("", VideoWindowShortcuts.Bindings(saved)[VideoWindowShortcuts.Key(original)!]);
                Assert.Equal(nativeMenu, VideoWindowShortcuts.SelectionMenuBinding(action));
                var cleared = ShortcutCatalog.Clear(saved, action);
                Assert.True(ShortcutCatalog.Resolve(cleared)[action].IsEmpty);
                Assert.Null(ShortcutCatalog.Lookup(cleared, custom));
                Assert.False(VideoWindowShortcuts.Bindings(cleared).Values.Contains(action));
                var restored = ShortcutCatalog.Rebind(cleared, action, original);
                Assert.Null(restored.Conflict);
                Assert.False(restored.Bindings.ContainsKey(action));
                Assert.Equal(action, ShortcutCatalog.Lookup(restored.Bindings, original));
            }
        });
        Test("播放选择菜单快捷键：旧配置自定义绑定优先，新默认键不会覆盖用户选择", () =>
        {
            var settings = SettingsMigration.FromJson(
                """{"SchemaVersion":30,"Shortcuts":{"Bindings":{"toggle-pause":"Ctrl+J","toggle-mute":"Ctrl+P"}}}""",
                PassthroughSecretProtector.Instance);
            var restarted = SettingsMigration.FromJson(JsonSerializer.Serialize(settings), PassthroughSecretProtector.Instance);
            var bindings = restarted.Shortcuts.Bindings;
            Assert.Equal("toggle-pause", ShortcutCatalog.Lookup(bindings, Key("J", ctrl: true)));
            Assert.Equal("toggle-mute", ShortcutCatalog.Lookup(bindings, Key("P", ctrl: true)));
            Assert.True(ShortcutCatalog.Resolve(bindings)["open-subtitle-menu"].IsEmpty);
            Assert.True(ShortcutCatalog.Resolve(bindings)["open-episode-menu"].IsEmpty);
            foreach (var (action, stroke, _, _) in SelectionMenus)
            {
                var previous = new Dictionary<string, string> { ["toggle-pause"] = ShortcutCatalog.Serialize(stroke) };
                Assert.True(ShortcutCatalog.Resolve(previous)[action].IsEmpty);
                Assert.Equal("toggle-pause", ShortcutCatalog.Lookup(previous, stroke));
                Assert.Equal("toggle-pause", VideoWindowShortcuts.Bindings(previous)[VideoWindowShortcuts.Key(stroke)!]);
            }
            var native = VideoWindowShortcuts.Bindings(bindings);
            Assert.Equal("toggle-pause", native["Ctrl+j"]);
            Assert.Equal("toggle-mute", native["Ctrl+p"]);
            var conflict = ShortcutCatalog.Rebind(Empty(), "open-subtitle-menu", Key("P", ctrl: true));
            Assert.Equal("open-episode-menu", conflict.Conflict?.Occupant.Id);
            Assert.Equal("open-episode-menu", ShortcutCatalog.Lookup(conflict.Bindings, Key("P", ctrl: true)));
        });
    }
}
