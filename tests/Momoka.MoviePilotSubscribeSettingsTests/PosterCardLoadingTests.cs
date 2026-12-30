using System.Reflection;
using Microsoft.UI.Xaml.Media.Imaging;
using Momoka.MoviePilot;
using Momoka.Shell.ViewModels;

namespace Momoka.Tests;

internal static class PosterCardLoadingTests
{
    internal static void Register(List<(string Name, Func<Task> Run)> cases)
    {
        void Test(string name, Action run) => cases.Add((name, () => { run(); return Task.CompletedTask; }));
        foreach (var popular in new[] { true, false })
        {
            var label = popular ? "热门订阅" : "共享搜索";
            Test(label + "封面：有效地址等待解码，成功后通知流光停止", () =>
            {
                var (card, release) = Create(popular, "https://poster.invalid/anonymous.png");
                try
                {
                    Check.True(Pending(card));
                    var poster = card.Poster!;
                    Check.Equal(popular ? 200 : 240, poster.DecodePixelWidth);
                    Check.Equal("https://poster.invalid/anonymous.png", poster.UriSource!.AbsoluteUri);
                    var changes = Observe(card);
                    poster.Complete();
                    Check.False(Pending(card));
                    Check.True(changes.Contains("ImagePending"), "解码完成须通知流光绑定");
                    Check.Equal(Visibility.Visible, card.PosterVisibility);
                    Check.Equal(Visibility.Collapsed, card.GlyphVisibility);
                }
                finally { release(); }
            });
            Test(label + "封面：失败后停流光并显示缺图字形", () =>
            {
                var (card, release) = Create(popular, "http://poster.invalid/anonymous.png");
                try
                {
                    Check.True(Pending(card));
                    var changes = Observe(card);
                    card.Poster!.Fail();
                    Check.False(Pending(card));
                    Check.True(changes.Contains("ImagePending"), "失败须通知流光绑定");
                    Check.Equal(Visibility.Collapsed, card.PosterVisibility);
                    Check.Equal(Visibility.Visible, card.GlyphVisibility);
                }
                finally { release(); }
            });
            Test(label + "封面：无图、相对或非法地址不进入等待", () =>
            {
                foreach (var url in new string?[] { null, "", "/anonymous.png", "not a url", "file:///C:/anonymous.png", "ftp://poster.invalid/anonymous.png" })
                {
                    var (card, release) = Create(popular, url);
                    try
                    {
                        Check.False(Pending(card), "不可请求的图片不能一直闪");
                        Check.True(card.Poster is null);
                        Check.Equal(Visibility.Visible, card.GlyphVisibility);
                    }
                    finally { release(); }
                }
            });
            Test(label + "封面：释放立即停流光，排队的旧图片事件不回填", () =>
            {
                var (card, release) = Create(popular, "https://poster.invalid/old.png");
                try
                {
                    var poster = card.Poster!;
                    Check.True(Pending(card));
                    var opened = poster.CaptureOpened();
                    var failed = poster.CaptureFailed();
                    var changes = Observe(card);
                    release();
                    Check.False(Pending(card));
                    Check.True(card.Poster is null);
                    Check.True(changes.Contains("ImagePending"), "离页须通知流光停止");
                    Check.Equal(0, poster.OpenedListeners);
                    Check.Equal(0, poster.FailedListeners);
                    var settled = changes.Count;
                    opened();
                    failed();
                    Check.False(Pending(card));
                    Check.True(card.Poster is null);
                    Check.Equal(settled, changes.Count);
                    Check.Equal(Visibility.Visible, card.GlyphVisibility);
                }
                finally { release(); }
            });
            foreach (var succeeds in new[] { true, false })
                Test(label + "封面：缓存同步" + (succeeds ? "解码成功" : "失败") + "不会漏掉完成事件", () =>
                {
                    var previous = BitmapImage.SourceAssigned;
                    try
                    {
                        BitmapImage.SourceAssigned = poster => { if (succeeds) poster.Complete(); else poster.Fail(); };
                        var (card, release) = Create(popular, "https://poster.invalid/cached.png");
                        try
                        {
                            Check.False(Pending(card));
                            Check.Equal(succeeds ? Visibility.Visible : Visibility.Collapsed, card.PosterVisibility);
                            Check.Equal(succeeds ? Visibility.Collapsed : Visibility.Visible, card.GlyphVisibility);
                        }
                        finally { release(); }
                    }
                    finally { BitmapImage.SourceAssigned = previous; }
                });
        }
    }

    // Reflection keeps the regression executable against the old source so a missing loading
    // contract produces a failing assertion instead of preventing the baseline from compiling.
    private static bool Pending(MoviePilotPosterCard card)
    {
        var property = typeof(MoviePilotPosterCard).GetProperty("ImagePending", BindingFlags.Instance | BindingFlags.Public);
        Check.True(property?.PropertyType == typeof(bool), "封面必须公开通知绑定所需的 ImagePending 状态");
        return (bool)property!.GetValue(card)!;
    }

    private static List<string?> Observe(MoviePilotPosterCard card)
    {
        var changes = new List<string?>();
        card.PropertyChanged += (_, args) => changes.Add(args.PropertyName);
        return changes;
    }

    private static (MoviePilotPosterCard Card, Action Release) Create(bool popular, string? url)
    {
        var media = new MoviePilotMedia { Title = "匿名封面", PosterUrl = url };
        if (popular)
        {
            var card = new MoviePilotPopularCard(media);
            return (card, card.Release);
        }
        var result = new MoviePilotResult(media, _ => Task.CompletedTask, _ => Task.CompletedTask);
        return (result, result.Release);
    }
}
