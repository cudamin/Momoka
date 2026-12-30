using Microsoft.UI.Input;
using Windows.Foundation;

namespace Windows.Foundation
{
    public readonly record struct Point(double X, double Y);
}

namespace Microsoft.UI.Input
{
    public enum PointerDeviceType { Mouse }
    public enum PointerUpdateKind { LeftButtonPressed }
    public sealed class Pointer
    {
        public PointerDeviceType PointerDeviceType => PointerDeviceType.Mouse;
    }
    public sealed class PointerProperties
    {
        public bool IsLeftButtonPressed => true;
        public PointerUpdateKind PointerUpdateKind => PointerUpdateKind.LeftButtonPressed;
    }
    public sealed class PointerPoint(Point point)
    {
        public Point Position => point;
        public PointerProperties Properties { get; } = new();
        public ulong Timestamp => 10_000_000;
    }
}

namespace Microsoft.UI.Xaml.Input
{
    public sealed class PointerRoutedEventArgs(Point point)
    {
        public PointerPoint GetCurrentPoint(object root) => new(point);
        public Pointer Pointer { get; } = new();
        public object? OriginalSource => null;
        public bool Handled { get; set; }
    }
}
