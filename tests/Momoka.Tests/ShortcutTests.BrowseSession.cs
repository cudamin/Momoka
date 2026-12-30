using Momoka.Playback;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static partial class ShortcutTests
{
    private static void RegisterBrowseSession()
    {
        Test("浏览输入会话：普通动作只执行首按，长按已消费但不重复导航", () =>
        {
            var session = new BrowseShortcutSession();
            var page = new object();
            var stroke = Key("K", ctrl: true);
            Assert.Equal(ShortcutCatalog.BrowseSearch,
                session.Press(75, false, stroke, ShortcutCatalog.BrowseSearch, false, true, page, out var handled));
            Assert.True(handled);
            Assert.Null(session.Press(75, false, stroke, ShortcutCatalog.BrowseSearch, true, true, page, out handled));
            Assert.True(handled);
            Assert.Null(session.PendingStroke);
            Assert.Null(session.Press(76, false, Key("L"), null, false, true, page, out handled));
            Assert.False(handled);
        });

        Test("浏览输入会话：独立修饰键等松开，重复与其他键抬起不提前执行", () =>
        {
            var session = new BrowseShortcutSession();
            var page = new object();
            var control = Key("Control");
            Assert.Null(session.Press(17, false, control, ShortcutCatalog.BrowseSearch, false, true, page, out var handled));
            Assert.False(handled);
            Assert.Equal<KeyStroke?>(control, session.PendingStroke);
            Assert.Null(session.Press(17, false, control, ShortcutCatalog.BrowseSearch, true, true, page, out handled));
            Assert.False(handled);
            Assert.Null(session.Release(17, true, true, page, _ => ShortcutCatalog.BrowseSearch));
            Assert.Equal<KeyStroke?>(control, session.PendingStroke);
            Assert.Equal(ShortcutCatalog.BrowseSearch, session.Release(17, false, true, page, _ => ShortcutCatalog.BrowseSearch));
            Assert.Null(session.Release(17, false, true, page, _ => ShortcutCatalog.BrowseSearch));
        });

        Test("浏览输入会话：组成组合键时撤销独立修饰键候选，只派发组合动作", () =>
        {
            var session = new BrowseShortcutSession();
            var page = new object();
            session.Press(17, false, Key("Control"), ShortcutCatalog.BrowseSettings, false, true, page, out _);
            Assert.Equal(ShortcutCatalog.BrowseSearch,
                session.Press(75, false, Key("K", ctrl: true), ShortcutCatalog.BrowseSearch, false, true, page, out var handled));
            Assert.True(handled);
            Assert.Null(session.Release(17, false, true, page, _ => ShortcutCatalog.BrowseSettings));
        });

        Test("浏览输入会话：失焦、输入归属、换页和改绑使待执行修饰键失效", () =>
        {
            var page = new object();
            foreach (var cancel in new[] { "focus", "owned", "page", "binding", "unbound", "other-key" })
            {
                var session = new BrowseShortcutSession();
                session.Press(17, false, Key("Control"), ShortcutCatalog.BrowseSearch, false, true, page, out _);
                if (cancel == "focus") session.Cancel();
                if (cancel == "owned")
                    session.Press(75, false, Key("K"), ShortcutCatalog.BrowseSearch, false, false, page, out _);
                if (cancel == "other-key") session.Press(76, false, Key("L"), null, false, true, page, out _);
                Assert.Null(session.Release(17, false, cancel != "owned", cancel == "page" ? new object() : page,
                    _ => cancel == "binding" ? ShortcutCatalog.BrowseSettings : cancel == "unbound" ? null : ShortcutCatalog.BrowseSearch));
                Assert.Null(session.PendingStroke);
            }
        });
    }
}
