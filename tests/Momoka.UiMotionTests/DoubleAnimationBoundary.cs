namespace Microsoft.UI.Xaml
{
    public readonly record struct Duration(TimeSpan TimeSpan)
    {
        public static implicit operator Duration(TimeSpan duration) => new(duration);
    }
}

namespace Microsoft.UI.Xaml.Media.Animation
{
    public enum EasingMode { EaseIn, EaseOut, EaseInOut }

    public abstract class EasingFunctionBase
    {
        public EasingMode EasingMode { get; set; }
    }

    public sealed class CubicEase : EasingFunctionBase;

    public sealed partial class DoubleAnimation
    {
        public double? From { get; set; }
        public double? To { get; set; }
        public Duration Duration { get; set; }
        public TimeSpan? BeginTime { get; set; } = TimeSpan.Zero;
        public EasingFunctionBase? EasingFunction { get; set; }
        public bool EnableDependentAnimation { get; set; }
        public bool AutoReverse { get; set; }
        public DependencyObject? Target { get; internal set; }
        public string Property { get; internal set; } = "";
    }

    // 各夹具保留自己的时钟、完成事件和故障注入，只共用轨道及其绑定。
    public sealed partial class Storyboard
    {
        public List<DoubleAnimation> Children { get; } = [];
        public static void SetTarget(DoubleAnimation animation, DependencyObject target) => animation.Target = target;
        public static void SetTargetProperty(DoubleAnimation animation, string property) => animation.Property = property;
    }
}
