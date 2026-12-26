using System.Globalization;
using System.Text.Json.Nodes;

namespace Momoka.Plex;

/// <summary>Plex 原生「媒体信息」的只读模型：版本等于 Media，分段挂在版本下，绝不把 Part 当成版本。</summary>
public sealed record PlexMediaInfo(string Id, string Title, IReadOnlyList<PlexMediaVersion> Versions)
{
    public int PartCount => Versions.Sum(version => version.Parts.Count);

    public static PlexMediaInfo Parse(JsonObject root, string expectedId)
    {
        var value = PlexMediaAdapter.Elements(root, "Metadata")
            .FirstOrDefault(item => PlexMediaAdapter.Text(item, "ratingKey") == expectedId)
            ?? throw new InvalidDataException("Plex 媒体信息响应与请求的条目不一致");
        var versions = PlexMediaAdapter.Elements(value, "Media").Select(ParseVersion).ToArray();
        return new(PlexMediaAdapter.Text(value, "ratingKey"), PlexMediaAdapter.Text(value, "title"), versions);
    }

    private static PlexMediaVersion ParseVersion(JsonObject value)
    {
        var parts = PlexMediaAdapter.Elements(value, "Part").Select(ParsePart).ToArray();
        var partSize = parts.Where(part => part.SizeBytes is not null).Sum(part => part.SizeBytes ?? 0);
        var partDuration = parts.Where(part => part.DurationMs is not null).Sum(part => part.DurationMs ?? 0);
        return new PlexMediaVersion(
            Id: PlexMediaAdapter.Text(value, "id"),
            Resolution: Resolution(value, parts),
            Container: PlexMediaAdapter.Text(value, "container"),
            BitrateKbps: Positive(value, "bitrate"),
            SizeBytes: partSize > 0 ? partSize : Positive(value, "size"),
            DurationMs: Positive(value, "duration") ?? (partDuration > 0 ? partDuration : null),
            Parts: parts);
    }

    private static PlexMediaPart ParsePart(JsonObject value)
    {
        var path = PlexMediaAdapter.Text(value, "file");
        if (path.Length == 0) path = PlexMediaAdapter.Text(value, "key");
        return new PlexMediaPart(
            Id: PlexMediaAdapter.Text(value, "id"),
            Path: path,
            FileName: PlexMediaAdapter.Text(value, "fileName") is { Length: > 0 } name ? name : FileName(path),
            SizeBytes: Positive(value, "size"),
            DurationMs: Positive(value, "duration"),
            Streams: PlexMediaAdapter.Elements(value, "Stream")
                .Select(Track)
                .Where(track => track is not null)
                .Cast<PlexMediaTrack>()
                .ToArray());
    }

    private static PlexMediaTrack? Track(JsonObject value)
    {
        var kind = PlexMediaAdapter.Text(value, "streamType") switch
        {
            "1" => "视频",
            "2" => "音频",
            "3" => "字幕",
            _ => null
        };
        if (kind is null) return null;
        var title = PlexMediaAdapter.Text(value, "displayTitle");
        if (title.Length == 0) title = PlexMediaAdapter.Text(value, "extendedDisplayTitle");
        if (title.Length == 0) title = FallbackTitle(value, kind);
        var language = PlexMediaAdapter.Text(value, "language");
        if (language.Length > 0 && !title.Contains(language, StringComparison.OrdinalIgnoreCase))
            title = $"{title} · {language}";
        return new PlexMediaTrack(kind, title);
    }

    private static string FallbackTitle(JsonObject value, string kind)
    {
        var codec = PlexMediaAdapter.Text(value, "codec");
        return kind switch
        {
            "视频" => string.Join(' ', new[]
            {
                PlexMediaAdapter.Text(value, "videoResolution") is { Length: > 0 } resolution
                    ? resolution
                    : Size(value),
                codec
            }.Where(part => part.Length > 0)),
            "音频" => string.Join(' ', new[]
            {
                codec,
                PlexMediaAdapter.Text(value, "channels") is { Length: > 0 } channels ? $"{channels} 声道" : ""
            }.Where(part => part.Length > 0)),
            _ => string.Join(' ', new[]
            {
                codec,
                PlexMediaAdapter.Text(value, "forced") is "1" or "true" ? "强制" : ""
            }.Where(part => part.Length > 0))
        };
    }

    private static string Resolution(JsonObject media, IReadOnlyList<PlexMediaPart> parts)
    {
        var resolution = PlexMediaAdapter.Text(media, "videoResolution");
        if (resolution.Length > 0) return resolution;
        return parts.SelectMany(part => part.Streams)
            .Select(stream => stream.Kind == "视频" ? stream.Title : "")
            .FirstOrDefault(title => title.Length > 0) ?? "";
    }

    private static string Size(JsonObject value)
    {
        var width = PlexMediaAdapter.Text(value, "width");
        var height = PlexMediaAdapter.Text(value, "height");
        return width.Length > 0 && height.Length > 0 ? $"{width}x{height}" : "";
    }

    private static string FileName(string path)
    {
        if (path.Length == 0) return "";
        var slash = path.LastIndexOfAny(['/', '\\']);
        return slash >= 0 && slash + 1 < path.Length ? path[(slash + 1)..] : path;
    }

    private static long? Positive(JsonObject value, string key)
    {
        var raw = PlexMediaAdapter.Text(value, key).Trim();
        if (raw.Length == 0) return null;
        if (long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
            return number > 0 ? number : null;
        if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var floating)
            && double.IsFinite(floating) && floating > 0 && floating < long.MaxValue)
            return (long)Math.Round(floating, MidpointRounding.AwayFromZero);
        return null;
    }
}

public sealed record PlexMediaVersion(
    string Id,
    string Resolution,
    string Container,
    long? BitrateKbps,
    long? SizeBytes,
    long? DurationMs,
    IReadOnlyList<PlexMediaPart> Parts);

public sealed record PlexMediaPart(
    string Id,
    string Path,
    string FileName,
    long? SizeBytes,
    long? DurationMs,
    IReadOnlyList<PlexMediaTrack> Streams);

public sealed record PlexMediaTrack(string Kind, string Title);
