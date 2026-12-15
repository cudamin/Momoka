using Momoka.Emby;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private static HomePage NavigateProbeHome(Frame frame, Fixture fixture, IReadOnlyList<EmbyItem> libraries,
        string? failure = null)
    {
        var navigated = frame.Navigate(typeof(HomePage), new HomeRequest(fixture.Services, libraries, null));
        if (failure is not null) Require(navigated, failure);
        return (HomePage)frame.Content!;
    }

    private static EmbyItem[] HomePosterLibraries(Fixture fixture, string prefix, int count)
    {
        var libraries = Enumerable.Range(0, count).Select(index => new EmbyItem
        {
            Id = prefix + index,
            Name = "离线媒体库 " + (index + 1),
            Type = EmbyItemType.CollectionFolder,
            ImageTags = new() { ["Primary"] = "poster" }
        }).ToArray();
        foreach (var library in libraries) fixture.Session.Capture().Bind(library);
        return libraries;
    }

    private static EmbyItem ProbeMovie(string id, string name, string? poster = null,
        string? backdrop = null, string? overview = null)
    {
        var movie = new EmbyItem { Id = id, Name = name, Type = EmbyItemType.Movie, Overview = overview };
        if (poster is not null) movie.ImageTags[EmbyImageStore.Primary] = poster;
        if (backdrop is not null) movie.BackdropImageTags.Add(backdrop);
        return movie;
    }

    private static EmbyItem ProbeLibrary(string id, string name, string collectionType = "movies", string? poster = null)
    {
        var library = new EmbyItem { Id = id, Name = name, Type = EmbyItemType.CollectionFolder, CollectionType = collectionType };
        if (poster is not null) library.ImageTags[EmbyImageStore.Primary] = poster;
        return library;
    }

    private static EmbyItem[] HomeMovies(string prefix, int count, string title = "匿名影片") =>
        Enumerable.Range(0, count)
            .Select(index => ProbeMovie(prefix + index, title + " " + (index + 1), "poster", "backdrop")).ToArray();

    private static EmbyItem HomeSettingsMovie(string id) => new()
    {
        Id = id,
        Name = "离线影片",
        Type = EmbyItemType.Movie,
        ImageTags = new() { ["Primary"] = "poster" }
    };

    // 排序和来源夹具的继续观看与接下来看都只带 Items。只有来源夹具提供目录及各库总数。
    private static Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> HomeSettingsReplies(
        EmbyItem content, Func<byte[]> poster, EmbyItem[]? libraries = null) => (request, _) =>
    {
        var path = request.RequestUri!.AbsolutePath;
        if (libraries is not null && path.EndsWith("/Views", StringComparison.Ordinal))
            return Task.FromResult(Json(new { Items = libraries, TotalRecordCount = libraries.Length }));
        if (path.Contains("/Images/", StringComparison.Ordinal))
            return Task.FromResult(Picture(poster()));
        if (path.EndsWith("/Items/Latest", StringComparison.Ordinal)) return Task.FromResult(Json(new[] { content }));
        if (libraries is not null && path.EndsWith("/Items", StringComparison.Ordinal))
        {
            // 库排读数必须是服务器总数，不能用货架张数代替。
            var query = request.RequestUri.Query;
            var total = query.Contains("ParentId=movies", StringComparison.Ordinal) ? 43
                : query.Contains("ParentId=series", StringComparison.Ordinal) ? 55 : 0;
            return Task.FromResult(Json(new { Items = Array.Empty<object>(), TotalRecordCount = total }));
        }
        if (path.EndsWith("/Items/Resume", StringComparison.Ordinal) || path.EndsWith("/Shows/NextUp", StringComparison.Ordinal))
            return Task.FromResult(Json(new { Items = new[] { content } }));
        return Task.FromResult(FakeTransport.Standard(request));
    };

    // 未指定的端点走标准应答。空的继续观看仍是带总数的分页，区别于未指定时的裸数组。
    private static Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> HomeReplies(
        Func<string, byte[]> image, EmbyItem[]? latest = null, EmbyItem[]? resume = null, EmbyItem[]? views = null) =>
        WithImages(image, (_, path) =>
        {
            if (views is not null && path.EndsWith("/Views", StringComparison.Ordinal))
                return Json(new { Items = views });
            if (latest is not null && path.EndsWith("/Items/Latest", StringComparison.Ordinal))
                return Json(latest);
            if (resume is not null && path.EndsWith("/Items/Resume", StringComparison.Ordinal))
                return Json(new { Items = resume, TotalRecordCount = resume.Length });
            return null;
        });
}
