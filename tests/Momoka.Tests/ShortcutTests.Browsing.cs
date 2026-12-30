using Momoka.Mpv;
using Momoka.Playback;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static partial class ShortcutTests
{
    private static void RegisterBrowsing()
    {
        RegisterBrowseSession();
        Test("浏览快捷键：默认搜索与设置独立派发，播放键不穿入浏览", () =>
        {
            Assert.Equal(ShortcutCatalog.BrowseSearch, ShortcutCatalog.LookupBrowsing(Empty(), Key("K", ctrl: true)));
            Assert.Equal(ShortcutCatalog.BrowseSettings, ShortcutCatalog.LookupBrowsing(Empty(), Key("Comma", ctrl: true)));
            Assert.Null(ShortcutCatalog.Lookup(Empty(), Key("K", ctrl: true)));
            Assert.Null(ShortcutCatalog.Lookup(Empty(), Key("Comma", ctrl: true)));
            Assert.Null(ShortcutCatalog.LookupBrowsing(Empty(), Key("Space")));
            Assert.Null(ShortcutCatalog.LookupBrowsing(Empty(), KeyStroke.None));
            Assert.False(ShortcutCatalog.IsPrompt(ShortcutCatalog.BrowseSearch));
            Assert.False(ShortcutCatalog.IsPrompt(ShortcutCatalog.BrowseSettings));
        });

        Test("浏览快捷键：与播放共键时两侧只执行自身动作，独占映射不包含浏览", () =>
        {
            var bindings = ShortcutCatalog.Rebind(Empty(), ShortcutCatalog.BrowseSearch, Key("Space"));
            Assert.Null(bindings.Conflict);
            Assert.Equal(ShortcutCatalog.BrowseSearch, ShortcutCatalog.LookupBrowsing(bindings.Bindings, Key("Space")));
            Assert.Equal("toggle-pause", ShortcutCatalog.Lookup(bindings.Bindings, Key("Space")));
            Assert.Equal("toggle-pause", VideoWindowShortcuts.Bindings(bindings.Bindings)["SPACE"]);
            Assert.False(VideoWindowShortcuts.Bindings(bindings.Bindings).Values.Any(ShortcutCatalog.IsBrowsing));
            Assert.False(VideoWindowShortcuts.Bindings(Empty()).ContainsKey("Ctrl+k"));
        });

        Test("浏览快捷键：冲突确认交换两项，解绑与保存重读只保留当前有效键", () =>
        {
            var requested = Key("Comma", ctrl: true);
            var pending = ShortcutCatalog.Rebind(Empty(), ShortcutCatalog.BrowseSearch, requested);
            Assert.NotNull(pending.Conflict);
            Assert.Equal(ShortcutCatalog.BrowseSettings, pending.Conflict!.Occupant.Id);
            var confirmed = Confirm(pending);
            var stored = ShortcutCatalog.Clean(confirmed);
            Assert.Equal(ShortcutCatalog.BrowseSearch, ShortcutCatalog.LookupBrowsing(stored, requested));
            Assert.Equal(ShortcutCatalog.BrowseSettings, ShortcutCatalog.LookupBrowsing(stored, Key("K", ctrl: true)));
            var cleared = ShortcutCatalog.Clean(ShortcutCatalog.Clear(stored, ShortcutCatalog.BrowseSearch));
            Assert.Null(ShortcutCatalog.LookupBrowsing(cleared, requested));
            Assert.True(ShortcutCatalog.Resolve(cleared)[ShortcutCatalog.BrowseSearch].IsEmpty);
            Assert.Equal(ShortcutCatalog.BrowseSearch, ShortcutCatalog.LookupBrowsing(Empty(), Key("K", ctrl: true)));
        });

        Test("浏览快捷键：旧播放自定义键保持，浏览默认不会抢走已有播放按键", () =>
        {
            var old = new Dictionary<string, string> { ["toggle-pause"] = "Ctrl+K", ["toggle-mute"] = "Ctrl+Comma" };
            var stored = ShortcutCatalog.Clean(old);
            Assert.Equal("toggle-pause", ShortcutCatalog.Lookup(stored, Key("K", ctrl: true)));
            Assert.Equal("toggle-mute", ShortcutCatalog.Lookup(stored, Key("Comma", ctrl: true)));
            Assert.Equal(ShortcutCatalog.BrowseSearch, ShortcutCatalog.LookupBrowsing(stored, Key("K", ctrl: true)));
            Assert.Equal(ShortcutCatalog.BrowseSettings, ShortcutCatalog.LookupBrowsing(stored, Key("Comma", ctrl: true)));
        });
    }
}
