using Microsoft.UI.Xaml.Media.Imaging;
using Momoka.MoviePilot;
using Momoka.Shell.ViewModels;

namespace Momoka.Tests;

internal static class PosterLoadingLifetimeTests
{
    internal static void Register(List<(string Name, Func<Task> Run)> cases)
    {
        void Test(string name, Action run) => cases.Add(("PERF-01 " + name, () => { run(); return Task.CompletedTask; }));
        foreach (var popular in new[] { true, false })
        {
            var label = popular ? "热门封面" : "搜索封面";
            Test(label + "加载完成只通知一次停止等待，释放后解除两种图片事件", () =>
            {
                var (card, release) = Create(popular);
                try
                {
                    var poster = card.Poster!;
                    Check.True(card.ImagePending);
                    Check.Equal("https://poster.invalid/lifetime.png", poster.UriSource!.AbsoluteUri);
                    Check.Equal(popular ? 200 : 240, poster.DecodePixelWidth);
                    Check.Equal(1, poster.OpenedSubscribers);
                    Check.Equal(1, poster.Subscribers);
                    var changes = Observe(card);
                    poster.Complete();
                    Check.False(card.ImagePending);
                    Check.Same(poster, card.Poster);
                    Check.Equal(Visibility.Visible, card.PosterVisibility);
                    Check.Equal(Visibility.Collapsed, card.GlyphVisibility);
                    Check.Equal("ImagePending", string.Join(',', changes));
                    poster.Complete();
                    Check.Equal("ImagePending", string.Join(',', changes));
                    changes.Clear();
                    release();
                    Check.Null(card.Poster);
                    Check.False(card.ImagePending);
                    Check.False(changes.Contains(nameof(card.ImagePending)), "已完成图片离页不重复通知等待状态");
                    Check.Equal(0, poster.OpenedSubscribers);
                    Check.Equal(0, poster.Subscribers);
                }
                finally { release(); }
            });
            Test(label + "等待时释放先停流光，排队的成功和失败回调不回填", () =>
            {
                var (card, release) = Create(popular);
                try
                {
                    var poster = card.Poster!;
                    var opened = poster.CaptureOpened();
                    var failed = poster.CaptureFailed();
                    var changes = Observe(card);
                    card.PropertyChanged += (_, args) =>
                    {
                        if (args.PropertyName != nameof(card.ImagePending)) return;
                        Check.Null(card.Poster);
                        Check.False(card.ImagePending);
                        Check.Equal(0, poster.OpenedSubscribers);
                        Check.Equal(0, poster.Subscribers);
                    };
                    Check.True(card.ImagePending);
                    release();
                    Check.False(card.ImagePending);
                    Check.Null(card.Poster);
                    Check.Equal(nameof(card.ImagePending), changes[0]);
                    Check.Equal(1, changes.Count(name => name == nameof(card.ImagePending)));
                    Check.Equal(Visibility.Collapsed, card.PosterVisibility);
                    Check.Equal(Visibility.Visible, card.GlyphVisibility);
                    var settled = changes.Count;
                    // Invoke the captured queue entries after detachment, not just the empty events.
                    opened();
                    failed();
                    poster.Complete();
                    poster.Fail();
                    Check.Equal(settled, changes.Count);
                    Check.Null(card.Poster);
                    Check.False(card.ImagePending);
                    Check.Equal(Visibility.Collapsed, card.PosterVisibility);
                    Check.Equal(Visibility.Visible, card.GlyphVisibility);
                }
                finally { release(); }
            });
            foreach (var succeeds in new[] { true, false })
                Test(label + "赋源时同步" + (succeeds ? "完成" : "失败") + "不会留下等待状态", () =>
                {
                    var previous = BitmapImage.SourceAssigned;
                    var callbacks = 0;
                    try
                    {
                        BitmapImage.SourceAssigned = poster =>
                        {
                            callbacks++;
                            Check.Equal(popular ? 200 : 240, poster.DecodePixelWidth);
                            Check.Equal(1, poster.OpenedSubscribers);
                            Check.Equal(1, poster.Subscribers);
                            if (succeeds) poster.Complete();
                            else poster.Fail();
                        };
                        var (card, release) = Create(popular);
                        try
                        {
                            Check.Equal(1, callbacks);
                            Check.False(card.ImagePending);
                            Check.Equal(succeeds ? Visibility.Visible : Visibility.Collapsed, card.PosterVisibility);
                            Check.Equal(succeeds ? Visibility.Collapsed : Visibility.Visible, card.GlyphVisibility);
                        }
                        finally { release(); }
                    }
                    finally { BitmapImage.SourceAssigned = previous; }
                });
        }
    }

    private static List<string?> Observe(MoviePilotPosterCard card)
    {
        var changes = new List<string?>();
        card.PropertyChanged += (_, args) => changes.Add(args.PropertyName);
        return changes;
    }

    private static (MoviePilotPosterCard Card, Action Release) Create(bool popular)
    {
        var media = new MoviePilotMedia { Title = "匿名封面", PosterUrl = "https://poster.invalid/lifetime.png" };
        if (popular)
        {
            var card = new MoviePilotPopularCard(media);
            return (card, card.Release);
        }
        var result = new MoviePilotResult(media, _ => Task.CompletedTask, _ => Task.CompletedTask);
        return (result, result.Release);
    }
}
