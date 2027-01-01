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
        Test("媒体库共用视觉树查询保留外到内顺序、同名首项和未实现空结果", () =>
        {
            var root = new Border { Name = "root" };
            var first = new PosterCard { Name = "poster" };
            var nested = new Border();
            var second = new PosterCard { Name = "poster" };
            root.Children.Add(first);
            root.Children.Add(nested);
            nested.Children.Add(second);
            Assert.True(ReferenceEquals(root, LibraryVisualTree.Find<Border>(root)));
            Assert.True(ReferenceEquals(first, LibraryVisualTree.Find<PosterCard>(root, "poster")));
            Assert.Null(LibraryVisualTree.Find<PosterCard>(root, "missing"));
            Assert.True(LibraryVisualTree.DescendantsOf(root).SequenceEqual(new Microsoft.UI.Xaml.DependencyObject[] { root, first, nested, second }));
            nested.Children.Clear();
            Assert.Null(LibraryVisualTree.Find<PosterCard>(nested));
        });

        Test("媒体库返回仅接受已实现的同项容器，拒绝回收索引和旧绑定", () =>
        {
            var first = new CardItem { Item = new() { IdentityKey = "other" } };
            var target = new CardItem { Item = new() { IdentityKey = "target" } };
            CardItem[] cards = [first, target];
            var repeater = new ItemsRepeater { ReportedIndex = 1 };
            Assert.Null(LibraryPosterTransition.ReturningPoster(null, cards, "target"));
            Assert.Null(LibraryPosterTransition.ReturningPoster(repeater, cards, "missing"));
            Assert.Equal(0, repeater.Queries);
            Assert.Null(LibraryPosterTransition.ReturningPoster(repeater, cards, "target"));
            var row = new ItemContainer();
            var nested = new Border();
            var poster = new PosterCard { Card = target };
            row.Children.Add(nested);
            nested.Children.Add(poster);
            repeater.Elements[1] = row;
            Assert.True(ReferenceEquals(poster, LibraryPosterTransition.ReturningPoster(repeater, cards, "target")));
            repeater.ReportedIndex = 0;
            Assert.Null(LibraryPosterTransition.ReturningPoster(repeater, cards, "target"));
            repeater.ReportedIndex = 1;
            poster.Card = first;
            Assert.Null(LibraryPosterTransition.ReturningPoster(repeater, cards, "target"));
            poster.Card = target;
            row.Children.Clear();
            Assert.Null(LibraryPosterTransition.ReturningPoster(repeater, cards, "target"));
            repeater.Elements[1] = poster;
            Assert.Null(LibraryPosterTransition.ReturningPoster(repeater, cards, "target"));
        });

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
