using System.Net;
using System.Text.Json;
using Momoka.Shell.Media;
using Momoka.Shell.ViewModels;
using static Momoka.Tests.SubscriptionFixture;

namespace Momoka.Tests;

internal static class SubscriptionDetailArtworkTests
{
    internal static void Register(List<(string Name, Func<Task> Run)> cases)
    {
        cases.Add(("订阅详情双路读取，电影同址复用封面", () => OpenAsync(series: false, connected: true, sameUrl: true)));
        cases.Add(("订阅详情双路读取，电影异址复用封面", () => OpenAsync(series: false, connected: true, sameUrl: false)));
        cases.Add(("订阅详情双路读取，普通导航只取详情封面", () => OpenAsync(series: false, connected: false, sameUrl: false)));
        cases.Add(("订阅详情双路读取，电视剧保留季图、分集剧照和连接换代检查", () => OpenAsync(series: true, connected: true, sameUrl: false)));
    }

    private static async Task OpenAsync(bool series, bool connected, bool sameUrl)
    {
        const string poster = "https://images.invalid/list.jpg";
        const string preview = "https://images.invalid/preview.jpg";
        const string backdrop = "https://images.invalid/backdrop.jpg";
        const string seasonPoster = "https://images.invalid/season.jpg";
        const string episodeStill = "https://images.invalid/episode.jpg";
        var detailPoster = sameUrl ? poster : "https://images.invalid/detail.jpg";
        var type = series ? "电视剧" : "电影";
        using var fixture = new SubscriptionFixture();
        await fixture.ConnectAsync();
        var subscription = JsonSerializer.SerializeToElement(new
        {
            id = 7, name = "匿名示例", type, media_source = "themoviedb", media_id = "42",
            season = series ? 1 : (int?)null, poster, backdrop = preview, state = "R"
        });
        fixture.Seed(subscription);
        var episodes = new Dictionary<string, object> { [series ? "1" : "0"] = new { title = "匿名示例", backdrop = episodeStill } };
        fixture.Http.Before = (request, _) => Task.FromResult<HttpResponseMessage?>(request.Path switch
        {
            "subscribe/files/7" => FakeMoviePilot.Reply(new { subscribe = subscription, episodes }),
            "media/42" => FakeMoviePilot.Reply(new
            {
                title = "匿名示例", type, media_source = "themoviedb", media_id = "42",
                poster_path = detailPoster, backdrop_path = backdrop,
                season_info = new[] { new { season_number = 1, episode_count = 1, poster_path = seasonPoster } }
            }),
            "system/cache/image" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) },
            var path when path.StartsWith("tmdb/", StringComparison.Ordinal) => FakeMoviePilot.Reply(Json("[]")),
            _ => null
        });

        using var list = new MoviePilotSubscriptionsViewModel();
        list.Attach(fixture.Service);
        await list.ReloadAsync();
        var source = (series ? list.Series : list.Movies).Single();
        await list.LoadPosterAsync(source);
        await list.LoadPreviewBackdropAsync(source);
        var seed = source.Poster ?? throw new InvalidOperationException("列表没有加载封面");
        seed.PixelWidth = seed.DecodePixelWidth;
        seed.PixelHeight = seed.PixelWidth * 3 / 2;
        Check.True(source.Backdrop is not null);
        Check.Equal(2, fixture.Http.Count("GET", "system/cache/image"));
        list.CancelForNavigation();

        using var files = new MoviePilotSubscriptionsViewModel();
        using var media = new MoviePilotMediaViewModel();
        files.Attach(fixture.Service, source.Subscription);
        media.Attach(fixture.Service, source.Subscription.Media);
        if (connected) Check.True(media.UseConnectedPoster(source.Subscription.Media, seed));
        var start = fixture.Http.Requests.Count;
        var widths = new List<int>();
        var previousDecode = PosterLoader.Decoding;
        var previousPixels = HeroPictureLoader.DecodeEndpoint;
        var backdropLoaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        media.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(media.BackdropPending) && !media.BackdropPending) backdropLoaded.TrySetResult();
        };
        try
        {
            PosterLoader.Decoding = widths.Add;
            HeroPictureLoader.DecodeEndpoint = (_, _, _) => Task.FromResult<HeroPictureLoader.HeroPixels?>(new([1, 2, 3, 4], 1, 1));
            // 页面先启动统计和媒体两路。头图可晚于正文到达，须等加载态结束再统计。
            await Task.WhenAll(files.ReloadAsync(), media.ReloadAsync());
            await backdropLoaded.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Check.True(files.IsReady && !files.NoticeOpen && files.Episodes.Count == 1);
            Check.True(media.Backdrop is not null && media.BackdropPixels is not null && !media.PosterPending);
            Check.Equal(detailPoster, media.Detail?.Media.PosterUrl);
            Check.True(connected ? ReferenceEquals(seed, media.Poster) : media.Poster is { DecodePixelWidth: 240 });
            var requests = fixture.Http.Requests.Skip(start).Where(item => item.Path == "system/cache/image")
                .Select(item => Uri.UnescapeDataString(item.Query["?url=".Length..])).ToArray();
            var expected = new List<string> { backdrop };
            if (!connected) expected.Add(detailPoster);
            if (series) expected.Add(seasonPoster);
            Console.WriteLine($"  {type} 关联={connected} 同址={sameUrl} 详情取图={requests.Length} 次，位图解码={widths.Count} 次，宽度={string.Join(",", widths)}");
            Check.True(requests.Order().SequenceEqual(expected.Order()), "仅按页面可见图层取图");
            Check.Equal(expected.Count, widths.Count);
            if (series)
            {
                Check.True(media.Seasons.Single().Poster is not null);
                var old = files.Selected!;
                var user = fixture.Settings.MoviePilot.Username;
                fixture.Settings.MoviePilot.Username = "another-fixture";
                fixture.Settings.MoviePilot.Username = user;
                await fixture.ConnectAsync();
                await files.RefreshAfterMediaChangesAsync();
                Check.False(files.Owns(old));
                Check.True(files.Selected is { } current && files.Owns(current));
                var episode = files.Episodes.Single();
                await files.LoadEpisodeArtworkAsync(episode);
                Check.True(episode.Artwork is { DecodePixelWidth: 144 });
                Check.Equal(expected.Count + 1, widths.Count);
                Check.Equal(expected.Count + 3, fixture.Http.Count("GET", "system/cache/image"));
            }
            Check.Equal(0, fixture.Http.Writes);
        }
        finally
        {
            media.Cancel();
            files.Cancel();
            PosterLoader.Decoding = previousDecode;
            HeroPictureLoader.DecodeEndpoint = previousPixels;
        }
    }
}
