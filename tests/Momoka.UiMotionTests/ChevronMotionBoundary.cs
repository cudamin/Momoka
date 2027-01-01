namespace Microsoft.UI.Xaml.Controls.Primitives;

/// <summary>只模拟原生菜单的开合事件。IsOpen 可读且不主动发属性通知。</summary>
public sealed class FlyoutBase
{
    public bool IsOpen { get; private set; }
    public event EventHandler<object>? Opening;
    public event EventHandler<object>? Closed;
    public int Listeners => (Opening?.GetInvocationList().Length ?? 0) + (Closed?.GetInvocationList().Length ?? 0);

    public void Open()
    {
        Opening?.Invoke(this, new());
        IsOpen = true;
    }

    public Action BeginClose()
    {
        IsOpen = false;
        var closed = Closed;
        return () => closed?.Invoke(this, new());
    }
}
