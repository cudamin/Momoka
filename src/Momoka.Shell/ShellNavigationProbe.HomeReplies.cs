using Momoka.Emby;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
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

    private static EmbyItem[] HomeMovies(string prefix, int count, string title = "匿名影片") =>
        Enumerable.Range(0, count).Select(index => new EmbyItem
        {
            Id = prefix + index,
            Name = title + " " + (index + 1),
            Type = EmbyItemType.Movie,
            ImageTags = new() { ["Primary"] = "poster" },
            BackdropImageTags = ["backdrop"]
        }).ToArray();

    // 未指定的端点走标准应答。空的继续观看仍是带总数的分页，区别于未指定时的裸数组。
    private static Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> HomeReplies(
        Func<string, byte[]> image, EmbyItem[]? latest = null, EmbyItem[]? resume = null, EmbyItem[]? views = null) =>
        (request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.Contains("/Images/", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage { Content = new ByteArrayContent(image(path)) });
            if (views is not null && path.EndsWith("/Views", StringComparison.Ordinal))
                return Task.FromResult(Json(new { Items = views }));
            if (latest is not null && path.EndsWith("/Items/Latest", StringComparison.Ordinal))
                return Task.FromResult(Json(latest));
            if (resume is not null && path.EndsWith("/Items/Resume", StringComparison.Ordinal))
                return Task.FromResult(Json(new { Items = resume, TotalRecordCount = resume.Length }));
            return Task.FromResult(FakeTransport.Standard(request));
        };
}
