using Microsoft.UI.Xaml.Controls;
using Momoka.Shell.Platform;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.Views;

internal static partial class JellyfinMediaInfoDialog
{
    static partial void BindClipboard(IShellActions shell, Button button, ref IClipboard clipboard)
    {
        if (shell is IJellyfinProbeClipboardOwner owner)
            clipboard = owner.MediaInfoClipboard.Bind(button);
    }
}

// 只有匿名夹具持有实例。按钮仍执行正式 Click，调用前可核对该按钮确实已绑定到自己的内存剪贴板。
internal interface IJellyfinProbeClipboardOwner
{
    JellyfinProbeClipboard MediaInfoClipboard { get; }
}

internal sealed class JellyfinProbeClipboard : IClipboard
{
    private readonly HashSet<Button> _buttons = new(ReferenceEqualityComparer.Instance);
    internal int Attempts { get; private set; }
    internal int Writes { get; private set; }
    internal string? Text { get; private set; }
    internal bool RejectNext { get; set; }

    internal IClipboard Bind(Button button)
    {
        _buttons.Add(button);
        return this;
    }

    internal bool Owns(Button button) => _buttons.Contains(button);

    public void SetText(string text)
    {
        Attempts++;
        if (RejectNext)
        {
            RejectNext = false;
            throw new InvalidOperationException("匿名媒体信息探针模拟剪贴板写入被拒绝");
        }
        Text = text;
        Writes++;
    }
}
