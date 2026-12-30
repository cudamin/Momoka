namespace Momoka.Playback;

/// <summary>浏览快捷键一次按下到松开的状态；不依赖窗口、焦点或系统键盘 API。</summary>
public sealed class BrowseShortcutSession
{
    private sealed record Pending(int Key, bool Extended, KeyStroke Stroke, string Action, object? Context);
    private Pending? _pending;

    public KeyStroke? PendingStroke => _pending?.Stroke;

    public void Cancel() => _pending = null;

    public string? Press(int key, bool extended, KeyStroke stroke, string? action, bool repeated,
        bool canHandle, object? context, out bool handled)
    {
        handled = false;
        if (!canHandle)
        {
            Cancel();
            return null;
        }
        if (_pending is { } pending && pending.Key == key && pending.Extended == extended && repeated) return null;
        Cancel();
        if (action is null) return null;
        if (stroke.Key is "Control" or "LeftControl" or "RightControl" or "Menu" or "LeftMenu" or "RightMenu"
            or "ShiftKey" or "LeftShift" or "RightShift")
        {
            _pending = new Pending(key, extended, stroke, action, context);
            return null;
        }
        handled = true;
        return repeated ? null : action;
    }

    public string? Release(int key, bool extended, bool canHandle, object? context, Func<KeyStroke, string?> lookup)
    {
        if (_pending is not { } pending || pending.Key != key || pending.Extended != extended) return null;
        Cancel();
        return canHandle && ReferenceEquals(pending.Context, context) && lookup(pending.Stroke) == pending.Action
            ? pending.Action : null;
    }
}
