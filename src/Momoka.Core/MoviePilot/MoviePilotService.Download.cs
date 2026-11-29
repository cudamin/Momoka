using System.Text.Json;

namespace Momoka.MoviePilot;

public sealed record MoviePilotDownloadOptions(string? Downloader = null, string? SavePath = null,
    MoviePilotDownloadMedia? Media = null);
public sealed record MoviePilotDownloadChoices(IReadOnlyList<string> Downloaders, IReadOnlyList<string> Paths);

/// <summary>服务核对过的完整媒体身份；只用于核对时的那条资源和连接代次。</summary>
public sealed class MoviePilotDownloadMedia
{
    private readonly MoviePilotResource _resource;

    internal MoviePilotDownloadMedia(MoviePilotResource resource, long connectionGeneration,
        string source, string id, string type, string title, JsonElement mediaInfo)
    {
        _resource = resource;
        ConnectionGeneration = connectionGeneration;
        Source = source;
        Id = id;
        Type = type;
        Title = title;
        MediaInfo = mediaInfo.Clone();
    }

    public string Source { get; }
    public string Id { get; }
    public string Type { get; }
    public string Title { get; }
    internal long ConnectionGeneration { get; }
    internal JsonElement MediaInfo { get; }

    internal void RequireResource(MoviePilotResource resource)
    {
        if (!ReferenceEquals(_resource, resource))
            throw new MoviePilotOperationBlockedException("核对的媒体信息不属于这条资源，请重新确认下载");
    }
}

public sealed partial class MoviePilotService
{
    /// <summary>按明确的来源、编号与类型只读核对；下载时使用完整 media_in，避免后端忽略辅助字段。</summary>
    public async Task<MoviePilotDownloadMedia> ResolveDownloadMediaAsync(MoviePilotResource resource,
        string source, string id, string type, CancellationToken cancellationToken)
    {
        if (resource.DownloadProblem is { } problem) throw new MoviePilotOperationBlockedException(problem);
        CheckAniBtResource(resource);
        var identity = RequireResultConnection(resource.ConnectionStamp);
        if (resource.ConnectionGeneration is { } generation && generation != identity.Generation)
            throw new MoviePilotOperationBlockedException("MoviePilot 配置曾发生变化，请重新搜索资源");
        if (id.Any(char.IsControl))
            throw new MoviePilotException("媒体编号不能包含控制字符或路径分隔符");
        source = source.Trim();
        id = id.Trim();
        type = type.Trim();
        if (source.Length == 0 || id.Length == 0 || type is not ("电影" or "电视剧"))
            throw new MoviePilotException("请选择数据源、电影或电视剧，并填写媒体编号");
        // 编号必须保持为一个路径段；转义不会消除 . / .. 的 URI 归一化语义。
        if (id is "." or ".." || id.IndexOfAny(['/', '\\', '%', '?', '#']) >= 0)
            throw new MoviePilotException("媒体编号不能包含控制字符或路径分隔符");

        var path = $"media/{Uri.EscapeDataString(id)}?media_source={Uri.EscapeDataString(source)}&type_name={Uri.EscapeDataString(type)}";
        var media = await CallAsync((address, token, client) => client.GetAsync(address, token, path, cancellationToken),
            cancellationToken, identity).ConfigureAwait(false);
        CheckIdentity(identity, cancellationToken);
        CheckAniBtResource(resource);
        var title = MoviePilotTransfer.Text(media, "title");
        if (media.ValueKind != JsonValueKind.Object ||
            MoviePilotTransfer.Text(media, "media_source") != source ||
            MoviePilotTransferHistory.Scalar(media, "media_id") != id ||
            MoviePilotTransfer.Text(media, "type") != type || string.IsNullOrWhiteSpace(title))
            throw new MoviePilotException("MoviePilot 返回的媒体身份或类型与所选内容不一致，请重新查找");

        return new(resource, identity.Generation, source, id, type, title, media);
    }

    /// <summary>目录与资源绑定到同一连接，只投影显示需要的名称和下载路径。</summary>
    public async Task<MoviePilotDownloadChoices> DownloadChoicesAsync(MoviePilotResource resource, CancellationToken cancellationToken)
    {
        CheckAniBtResource(resource);
        var identity = RequireResultConnection(resource.ConnectionStamp);
        if (resource.ConnectionGeneration is { } generation && generation != identity.Generation)
            throw new MoviePilotOperationBlockedException("MoviePilot 配置曾发生变化，请重新搜索 AniBT 资源");
        var choices = await ReadDownloadChoicesAsync(identity, cancellationToken).ConfigureAwait(false);
        CheckAniBtResource(resource);
        return choices;
    }

    /// <summary>设置页读取 AniBT 下载默认值用；不绑定某条资源，只核对当前连接的 AniBT 开关与登录身份。</summary>
    public async Task<MoviePilotDownloadChoices> DownloadChoicesAsync(CancellationToken cancellationToken)
    {
        CheckAniBtEnabled();
        var identity = CaptureIdentity();
        if (!Available) throw new MoviePilotOperationBlockedException("MoviePilot 尚未连接，请先在设置中测试连接");
        return await ReadDownloadChoicesAsync(identity, cancellationToken).ConfigureAwait(false);
    }

    private async Task<MoviePilotDownloadChoices> ReadDownloadChoicesAsync(SessionIdentity identity, CancellationToken cancellationToken)
    {
        var clients = CallAsync((address, token, client) => client.GetAsync(address, token, "download/clients", cancellationToken), cancellationToken, identity);
        var paths = CallAsync((address, token, client) => client.GetAsync(address, token, "download/paths", cancellationToken), cancellationToken, identity);
        await Task.WhenAll(clients, paths).ConfigureAwait(false);
        CheckIdentity(identity, cancellationToken);
        return new(Values(await clients.ConfigureAwait(false), "name"), Values(await paths.ConfigureAwait(false), "save_path"));
    }

    private static IReadOnlyList<string> Values(JsonElement data, string key) => data.ValueKind == JsonValueKind.Array
        ? data.EnumerateArray().Select(item => MoviePilotTransfer.Text(item, key))
            .Where(value => !string.IsNullOrWhiteSpace(value)).Distinct(StringComparer.Ordinal).ToArray()
        : throw new MoviePilotException("MoviePilot 返回的下载选项格式不正确");
}
