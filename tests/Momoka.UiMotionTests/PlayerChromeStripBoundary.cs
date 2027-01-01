namespace Microsoft.UI.Xaml.Input
{
    public sealed class GettingFocusEventArgs
    {
        public bool Cancelled { get; private set; }
        public bool TryCancel() { Cancelled = true; return true; }
    }
}

namespace Microsoft.UI.Xaml
{
    public partial class FrameworkElement
    {
        public event Action<object, Input.GettingFocusEventArgs>? GettingFocus;
        public bool RaiseGettingFocus()
        {
            var args = new Input.GettingFocusEventArgs();
            GettingFocus?.Invoke(this, args);
            return args.Cancelled;
        }
    }
}
