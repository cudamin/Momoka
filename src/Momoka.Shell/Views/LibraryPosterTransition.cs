using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.Views;

/// <summary>媒体库封面前进沿用原生快照与时长，四个分量共用平滑起步的曲线。</summary>
internal static class LibraryPosterTransition
{
    internal static PosterCard? ReturningPoster(ItemsRepeater? repeater, IReadOnlyList<CardItem> cards, string identity)
    {
        if (repeater is null) return null;
        for (var index = 0; index < cards.Count; index++)
        {
            if (cards[index].Item.IdentityKey != identity) continue;
            return repeater.TryGetElement(index) is ItemContainer row && repeater.GetElementIndex(row) == index
                && FindPoster(row) is { } poster && ReferenceEquals(poster.Card, cards[index]) ? poster : null;
        }
        return null;
    }

    private static PosterCard? FindPoster(DependencyObject node)
    {
        if (node is PosterCard poster) return poster;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(node); index++)
            if (FindPoster(VisualTreeHelper.GetChild(node, index)) is { } found) return found;
        return null;
    }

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
