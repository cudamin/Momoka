using System.Text.Json.Nodes;

namespace Momoka.FnNas;

/// <summary>
/// 官方 <c>fileViewAdmin/list</c> 的一行。恢复目录只用到 <see cref="Guid"/>/<see cref="Path"/>/<see cref="IsRemoved"/>；
/// 库文件视图还要读行上的类型、文件名、刮削标识与季集号（官方 <c>Pq/Fq</c> 的菜单判据）。
/// </summary>
public sealed record FnNasRemovedFile(string Guid, string MediaGuid, string Name, string Path, bool IsFolder, bool IsRemoved)
{
    public string TrimId { get; init; } = "";
    public string FileName { get; init; } = "";
    public string FilePath { get; init; } = "";
    public string NativeType { get; init; } = "";
    public string Poster { get; init; } = "";
    public int? SeasonNumber { get; init; }
    public int? EpisodeNumber { get; init; }

    public bool CanBrowse => IsFolder && !IsRemoved && !string.IsNullOrWhiteSpace(Guid);
    public bool CanRestore => IsRemoved && !string.IsNullOrWhiteSpace(Path);
    public bool Blacked => IsRemoved;
    public bool IsScraped => NativeType is "Movie" or "TV" or "Season" or "Episode";
    public bool IsVideo => NativeType == "Video";
    public string Status => IsRemoved ? IsFolder ? "已移除文件夹" : "已移除文件" : IsFolder ? "打开文件夹" : "文件";

    internal static FnNasRemovedFile From(JsonObject value)
    {
        var path = Text(value, "path");
        var filePath = Text(value, "file_path") is { Length: > 0 } legacyPath ? legacyPath : path;
        var fileName = Text(value, "filename") is { Length: > 0 } name ? name
            : Text(value, "file_name") is { Length: > 0 } legacyName ? legacyName : System.IO.Path.GetFileName(filePath);
        var type = Text(value, "type");
        return new(
            Text(value, "guid"), Text(value, "media_guid"),
            Text(value, "file_name") is { Length: > 0 } legacy ? legacy : fileName,
            path.Length > 0 ? path : filePath,
            type == "Directory",
            value["blacked"] is JsonValue scalar && scalar.TryGetValue<int>(out var number) && number == 1)
        {
            TrimId = Text(value, "trim_id"),
            FileName = fileName,
            FilePath = filePath,
            NativeType = type,
            Poster = Text(value, "poster"),
            SeasonNumber = Integer(value, "season_number"),
            EpisodeNumber = Integer(value, "episode_number")
        };
    }

    internal static string Text(JsonObject value, string key) => value[key] is JsonValue scalar
        && scalar.TryGetValue<string>(out var text) ? text : "";

    private static int? Integer(JsonObject value, string key) => value[key] switch
    {
        JsonValue scalar when scalar.TryGetValue<int>(out var number) => number,
        JsonValue scalar when scalar.TryGetValue<string>(out var text)
            && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => parsed,
        _ => null
    };
}

public sealed record FnNasRemovedFileDirectory(string LibraryName, string Path, IReadOnlyList<FnNasRemovedFile> Entries)
{
    /// <summary>完整原始行只用于已确认恢复的正常态核对，界面仍使用精简Entries。</summary>
    public IReadOnlyList<FnNasRemovedFile> AllEntries { get; init; } = [];
    internal static FnNasRemovedFileDirectory From(JsonObject value)
    {
        if (value["list"] is not JsonArray list || list.Any(entry => entry is not JsonObject))
            throw new FnNasApiException("飞牛影视恢复目录的列表格式不正确");
        var entries = list.Cast<JsonObject>().Select(FnNasRemovedFile.From).ToArray();
        return new(FnNasRemovedFile.Text(value, "mdb_name"), FnNasRemovedFile.Text(value, "dir"),
            entries.Where(entry => entry.CanBrowse || entry.IsRemoved).ToArray())
        { AllEntries = entries };
    }
}
