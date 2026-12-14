using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Animation;

namespace Momoka.Shell.Views;

/// <summary>只添加有明确起点和终点的数值动画。启动、中断与完成后的复位由持有故事板的控件负责。</summary>
internal static class StoryboardTracks
{
    internal static void AddDouble(this Storyboard board, DependencyObject target, string property,
        double from, double to, int milliseconds, EasingFunctionBase? easing = null, bool dependent = false) =>
        board.AddDouble(target, property, from, to, TimeSpan.FromMilliseconds(milliseconds), easing, dependent: dependent);

    internal static void AddDouble(this Storyboard board, DependencyObject target, string property,
        double from, double to, TimeSpan duration, EasingFunctionBase? easing = null, TimeSpan? delay = null, bool dependent = false)
    {
        var animation = new DoubleAnimation
        {
            From = from,
            To = to,
            Duration = new Duration(duration),
            EasingFunction = easing ?? new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        if (delay is { } begin) animation.BeginTime = begin;
        if (dependent) animation.EnableDependentAnimation = true;
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, property);
        board.Children.Add(animation);
    }
}
