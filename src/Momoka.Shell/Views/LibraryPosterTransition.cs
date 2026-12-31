using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media.Animation;

namespace Momoka.Shell.Views;

/// <summary>媒体库封面前进沿用原生快照与时长，四个分量共用平滑起步的曲线。</summary>
internal static class LibraryPosterTransition
{
    internal static void ConfigureForward(ConnectedAnimation animation, UIElement owner)
    {
        // 图库向上飞入时取消 Gravity 的反向下探和起步停顿，保留原生两端快照与圆角。
        animation.Configuration = new BasicConnectedAnimationConfiguration();
        var compositor = ElementCompositionPreview.GetElementVisual(owner).Compositor;
        var ease = compositor.CreateCubicBezierEasingFunction(new(.20f, .60f), new(.28f, 1));
        var motion = compositor.CreateScalarKeyFrameAnimation();
        motion.Duration = ConnectedAnimationService.GetForCurrentView().DefaultDuration;
        motion.InsertExpressionKeyFrame(0, "StartingValue");
        motion.InsertExpressionKeyFrame(1, "FinalValue", ease);
        animation.SetAnimationComponent(ConnectedAnimationComponent.OffsetX, motion);
        animation.SetAnimationComponent(ConnectedAnimationComponent.OffsetY, motion);
        animation.SetAnimationComponent(ConnectedAnimationComponent.Scale, motion);
        animation.SetAnimationComponent(ConnectedAnimationComponent.CrossFade, motion);
    }
}
