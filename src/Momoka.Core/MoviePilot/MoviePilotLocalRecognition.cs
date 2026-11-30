namespace Momoka.MoviePilot;

/// <summary>本机影视文件的可信作品及单集元数据；文件操作由本机整理器执行。</summary>
public sealed record MoviePilotLocalRecognition
{
    public required MoviePilotMediaDetail Detail { get; init; }
    public int? Season { get; init; }
    public int? Episode { get; init; }
    public string? EpisodeId { get; init; }
    public string? EpisodeTitle { get; init; }
    public string? EpisodeOverview { get; init; }
    public string? EpisodeAirDate { get; init; }
    public string? EpisodeImageUrl { get; init; }
    public IReadOnlyList<MoviePilotPerson> People { get; init; } = [];
}

/// <summary>未匹配到作品时仍可用于人工校正的安全解析字段，不代表可信媒体身份。</summary>
public sealed record MoviePilotLocalParsedMetadata
{
    public string Title { get; init; } = "";
    public string MediaType { get; init; } = "";
    public int? Year { get; init; }
    public int? Season { get; init; }
    public int? Episode { get; init; }
}

/// <summary>文件名已解析，但未取得可核验的作品；保留安全字段供人工校正，不允许据此入库。</summary>
public sealed class MoviePilotLocalUnrecognizedException(MoviePilotLocalParsedMetadata parsedMetadata)
    : MoviePilotException("MoviePilot 未匹配到媒体，请核对解析结果后手动校正。")
{
    public MoviePilotLocalParsedMetadata ParsedMetadata { get; } = parsedMetadata;
}
