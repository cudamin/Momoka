// 只替代 XAML、时钟、输入和卡片数据。FocusWatch、两类卡片的离场及补位均编译生产代码。
using Momoka.Shell.Presentation;

namespace Microsoft.UI.Xaml
{
    public partial class FrameworkElement
    {
        public event RoutedEventHandler? GotFocus;
        public event RoutedEventHandler? LostFocus;
        public void RaiseFocus(bool focused) => (focused ? GotFocus : LostFocus)?.Invoke(this, new());
    }
}

namespace Microsoft.UI.Xaml.Controls
{
    public sealed class ItemContainer : Control;
}

namespace Microsoft.UI.Xaml.Controls.Primitives
{
    public class ButtonBase : ContentControl;
}

namespace Microsoft.UI.Xaml.Input
{
    public static class FocusManager
    {
        public static DependencyObject? Focused { get; set; }
        public static DependencyObject? GetFocusedElement(XamlRoot root) => Focused;
    }
}

namespace Microsoft.UI.Xaml.Media.Animation
{
    public readonly record struct KeyTime(TimeSpan TimeSpan)
    {
        public static KeyTime FromTimeSpan(TimeSpan value) => new(value);
    }

    public sealed class KeySpline
    {
        public Windows.Foundation.Point ControlPoint1 { get; set; }
        public Windows.Foundation.Point ControlPoint2 { get; set; }
    }

    public sealed class SplineDoubleKeyFrame
    {
        public KeyTime KeyTime { get; set; }
        public double Value { get; set; }
        public KeySpline? KeySpline { get; set; }
    }

    public sealed partial class DoubleAnimation
    {
        public IReadOnlyList<SplineDoubleKeyFrame> KeyFrames { get; init; } = [];
    }

    public sealed class DoubleAnimationUsingKeyFrames
    {
        public List<SplineDoubleKeyFrame> KeyFrames { get; } = [];
        internal DependencyObject? Target { get; set; }
        internal string Property { get; set; } = "";

        // 只验证生产关键帧、起止值和生命周期。完整档的样条中帧由实窗探针验证。
        public static implicit operator DoubleAnimation(DoubleAnimationUsingKeyFrames source) => new()
        {
            From = source.KeyFrames[0].Value,
            To = source.KeyFrames[^1].Value,
            Duration = source.KeyFrames[^1].KeyTime.TimeSpan,
            Property = source.Property,
            Target = source.Target,
            KeyFrames = source.KeyFrames
        };
    }

    public sealed partial class Storyboard
    {
        public static void SetTarget(DoubleAnimationUsingKeyFrames track, DependencyObject target) => track.Target = target;
        public static void SetTargetProperty(DoubleAnimationUsingKeyFrames track, string name) => track.Property = name;
    }
}

namespace Momoka.Shell.Presentation
{
    internal sealed class CardItem;
}

namespace Momoka.Shell.Views
{
    internal sealed partial class PosterCard
    {
        internal static readonly DependencyProperty CardProperty = new("Card", null);
        internal CardItem? Card { get => IsLoaded ? (CardItem?)GetValue(CardProperty) : null; set => SetValue(CardProperty, value); }
        private readonly FocusWatch _focus;
        private bool IsRemoving => _focus.IsRemoving;
        internal PosterCard()
        {
            Card = new();
            _focus = new(this, _ => { });
        }
        internal FocusWatch RemovalFocus => _focus;
        internal double RemovalOpacity => Root.Opacity;
    }

    internal sealed partial class EpisodeRow : UserControl
    {
        internal static readonly DependencyProperty CardProperty = new("Card", null);
        internal CardItem? Card { get => (CardItem?)GetValue(CardProperty); set => SetValue(CardProperty, value); }
        private readonly Grid Root = new();
        private readonly FocusWatch _focus;
        private void StopPlayMotion() { }
        internal EpisodeRow() => _focus = new(this, _ => { });
        internal FocusWatch RemovalFocus => _focus;
        internal double RemovalOpacity => Root.Opacity;
    }
}
