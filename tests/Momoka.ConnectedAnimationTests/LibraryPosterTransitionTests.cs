using System.Numerics;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media.Animation;
using Momoka.Shell.Views;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class LibraryPosterTransitionTests
{
    internal static void Register()
    {
        foreach (var duration in new[] { 240, 380 })
            Test($"媒体库前进配置保留平台当前 {duration}ms 时长与四轨曲线", () =>
            {
                var service = ConnectedAnimationService.GetForCurrentView();
                var originalDuration = service.DefaultDuration;
                try
                {
                    service.DefaultDuration = TimeSpan.FromMilliseconds(duration);
                    var owner = new Page();
                    var animation = new ConnectedAnimation();
                    LibraryPosterTransition.ConfigureForward(animation, owner);
                    Assert.True(animation.Configuration is BasicConnectedAnimationConfiguration);
                    Assert.True(ReferenceEquals(owner, ElementCompositionPreview.LastOwner));
                    Assert.Equal(4, animation.Components.Count);
                    var motion = animation.Components[ConnectedAnimationComponent.OffsetX];
                    foreach (var component in Enum.GetValues<ConnectedAnimationComponent>())
                        Assert.True(ReferenceEquals(motion, animation.Components[component]));
                    Assert.Equal(service.DefaultDuration, motion.Duration);
                    Assert.Equal(2, motion.KeyFrames.Count);
                    Assert.Equal(0f, motion.KeyFrames[0].Progress);
                    Assert.Equal("StartingValue", motion.KeyFrames[0].Expression);
                    Assert.True(motion.KeyFrames[0].Easing is null);
                    Assert.Equal(1f, motion.KeyFrames[1].Progress);
                    Assert.Equal("FinalValue", motion.KeyFrames[1].Expression);
                    Assert.Equal(new Vector2(.20f, .60f), motion.KeyFrames[1].Easing!.ControlPoint1);
                    Assert.Equal(new Vector2(.28f, 1), motion.KeyFrames[1].Easing!.ControlPoint2);
                    Assert.Equal(0, animation.StartCalls);
                    Assert.Equal(0, animation.CancelCalls);
                }
                finally { service.DefaultDuration = originalDuration; }
            });
    }
}
