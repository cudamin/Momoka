using Microsoft.UI.Xaml.Controls;
using Momoka.Shell.Platform;
using Momoka.Tests;
using static Momoka.Tests.TestHarness;

namespace Momoka.Shell.Views;

// 与正式 Header 使用相同的 partial 签名，链接带探针件的真实绑定实现。整个测试不创建系统剪贴板。
internal static partial class JellyfinMediaInfoDialog
{
    static partial void BindClipboard(IShellActions shell, Button button, ref IClipboard clipboard);

    private class RegularActions : IShellActions
    {
        public void Notify(string message, InfoBarSeverity severity) => throw new AssertionException("绑定时不应通知");
    }

    private sealed class ProbeActions : RegularActions, IJellyfinProbeClipboardOwner
    {
        public JellyfinProbeClipboard MediaInfoClipboard { get; } = new();
    }

    internal static void RegisterClipboardTests()
    {
        Test("Jellyfin 普通外壳保留原剪贴板，匿名外壳按实例和按钮隔离，拒绝一次后可恢复", () =>
        {
            var original = new JellyfinProbeClipboard();
            IClipboard target = original;
            var regular = new Button();
            BindClipboard(new RegularActions(), regular, ref target);
            Assert.True(ReferenceEquals(original, target));
            Assert.False(original.Owns(regular));

            var first = new ProbeActions();
            var second = new ProbeActions();
            var clipboard = first.MediaInfoClipboard;
            var source = new Button();
            var stream = new Button();
            BindClipboard(first, source, ref target);
            Assert.True(ReferenceEquals(clipboard, target));
            Assert.True(clipboard.Owns(source));
            Assert.False(clipboard.Owns(stream));
            Assert.False(clipboard.Owns(regular));
            target.SetText("匿名版本甲");
            target = original;
            BindClipboard(first, stream, ref target);
            Assert.True(clipboard.Owns(stream));
            clipboard.RejectNext = true;
            Assert.Throws<InvalidOperationException>(() => target.SetText("匿名流乙"));
            Assert.False(clipboard.RejectNext);
            Assert.Equal("匿名版本甲", clipboard.Text);
            Assert.Equal(2, clipboard.Attempts);
            Assert.Equal(1, clipboard.Writes);
            target.SetText("匿名流乙");
            Assert.Equal("匿名流乙", clipboard.Text);
            Assert.Equal(3, clipboard.Attempts);
            Assert.Equal(2, clipboard.Writes);

            target = original;
            var other = new Button();
            BindClipboard(second, other, ref target);
            Assert.True(ReferenceEquals(second.MediaInfoClipboard, target));
            Assert.False(second.MediaInfoClipboard.Owns(source));
            Assert.False(clipboard.Owns(other));
            Assert.Null(second.MediaInfoClipboard.Text);
            target.SetText("匿名版本丙");
            Assert.Equal("匿名流乙", clipboard.Text);
            Assert.Equal("匿名版本丙", second.MediaInfoClipboard.Text);
            Assert.Equal(0, original.Attempts);
        });
    }
}
