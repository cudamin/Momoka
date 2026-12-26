using Momoka.Emby;

namespace Momoka.MoviePilot;

public sealed record MoviePilotStorage(string Name, string Type, string Id = "")
{
    public string Reference => Id.Length > 0 ? Id : Type;

    internal static MoviePilotStorage? Find(IEnumerable<MoviePilotStorage> storages, string reference) =>
        storages.FirstOrDefault(storage => storage.Id.Length > 0 && storage.Id == reference)
        ?? storages.FirstOrDefault(storage => storage.Type == reference);
}

public sealed record MoviePilotMediaSource(string Name, string Id, IReadOnlyList<string> Types)
{
    /// <summary>只提供明确声明电影或电视剧能力的来源，不把显式空列表当作影视支持。</summary>
    public bool IsVideo => Types.Any(type => VideoTypeNames.Contains(type.Trim()));

    private static readonly HashSet<string> VideoTypeNames = new(StringComparer.OrdinalIgnoreCase)
    { "电影", "电视剧", "movie", "tv" };
}

public sealed record MoviePilotDirectory(string Storage, string Path, string? TransferType, string? OverwriteMode,
    bool Scrape = false, bool TypeFolder = false, bool CategoryFolder = false);

public sealed record MoviePilotTransferOptions(
    IReadOnlyList<MoviePilotStorage> Storages,
    IReadOnlyList<MoviePilotDirectory> Directories,
    IReadOnlyList<MoviePilotMediaSource> MediaSources, string DefaultMediaSource = "themoviedb")
{
    public MoviePilotStorage? FindStorage(string reference) => MoviePilotStorage.Find(Storages, reference);

    public string StorageReference(string reference) => FindStorage(reference)?.Reference ?? reference;
}

/// <summary>要整理的一个文件：Emby 侧的名字加完整路径，路径必须是 MoviePilot 看得见的那一份。</summary>
public sealed record MoviePilotTransferFile(string Name, string Path)
{
    public int? Season { get; init; }
    public int? Episode { get; init; }
    public int? EpisodeEnd { get; init; }
}

/// <summary>
/// 一次手动整理要带走的全部身份：文件（可一批 —— 季/整部剧是多个单集）、按什么类型整理、对上哪部片、
/// 季号集号。电影用自己的 TMDB 号，剧/季/单集都用所属剧集的 TMDB 号 —— MoviePilot 认的是剧，集号另算。
/// </summary>
public sealed record MoviePilotTransferContext(
    string Title,
    string Type,
    string MediaId,
    int? Season,
    string Episode,
    IReadOnlyList<MoviePilotTransferFile> Files)
{
    /// <summary>整部剧先按剧的 TMDB 编号浏览 MoviePilot 历史，再由用户勾选具体资源。</summary>
    public bool BrowseSeriesHistory { get; init; }

    public static bool Supports(EmbyItem item) =>
        item.Type is EmbyItemType.Movie or EmbyItemType.Series or EmbyItemType.Season or EmbyItemType.Episode;
}

/// <summary>
/// 表单里长成什么样的整理请求。<see cref="Problem"/> 把每一处不能成立的话说成人话 —— 校验放 Core，弹窗和
/// 测试问的是同一份。
/// </summary>
public sealed record MoviePilotTransferRequest
{
    public const string TypeMovie = "电影";
    public const string TypeSeries = "电视剧";

    public IReadOnlyList<MoviePilotTransferFile> Files { get; init; } = [];
    public IReadOnlyList<MoviePilotTransferHistory> Histories { get; init; } = [];
    public string TargetStorage { get; init; } = "";
    public string TargetPath { get; init; } = "";
    /// <summary>空 = 不指定，按目的目录配置来。</summary>
    public string TransferType { get; init; } = "";
    public string Type { get; init; } = TypeMovie;
    public string MediaSource { get; init; } = "themoviedb";
    public string MediaId { get; init; } = "";
    public string Season { get; init; } = "";
    public string Episode { get; init; } = "";
    public string EpisodeFormat { get; init; } = "";
    public string EpisodeOffset { get; init; } = "";
    public string EpisodeGroup { get; init; } = "";
    public string Part { get; init; } = "";
    public string MinimumSize { get; init; } = "0";
    public bool? TypeFolder { get; init; } = false;
    public bool? CategoryFolder { get; init; } = false;
    public bool? Scrape { get; init; } = false;
    public bool FromHistory { get; init; }
    public bool Reorganize { get; init; }

    /// <summary>一批里第一个文件的路径，或「N 个文件」—— 显示和日志用，不参与协议。</summary>
    public string SourceDisplay => (Histories.Count > 0
        ? Histories.Select(history => history.TransferPath).ToList()
        : Files.Select(file => file.Path).ToList()) switch
    {
        [] => "",
        [var path] => MoviePilotDisplayText.Path(path),
        var paths => $"{MoviePilotDisplayText.Path(paths[0])} 等 {paths.Count} 个文件"
    };

    public string? Problem
    {
        get
        {
            if (Files.Count == 0) return "没有可整理的文件";
            if (TargetPath.Length > 0 && TargetStorage.Length == 0)
                return "指定目标路径时，请同时选择目标存储";
            if (TargetStorage == "local" && TargetPath.Length > 0 && !IsAbsolutePath(TargetPath))
                return "目标路径须为 MoviePilot 上的本地绝对路径，不能是网址或磁盘根目录";
            if (TransferType is not ("" or "copy" or "move" or "link" or "softlink"))
                return "请选择有效的整理方式";
            if (Type is not ("" or TypeMovie or TypeSeries)) return "请选择自动、电影或电视剧";
            if (Type.Length == 0 && MediaId.Length > 0) return "指定媒体编号时，请先选择电影或电视剧";
            if (EpisodeGroup.Length > 0 && (Type != TypeSeries || MediaSource != "themoviedb" || MediaId.Length == 0))
                return "剧集组只适用于已指定 TMDB 编号的电视剧";
            if (MediaId.Length > 0 && MediaSource.Length == 0) return "指定媒体编号时，请选择数据源";
            if (MediaId.Length > 0 && MediaSource == "themoviedb" &&
                (!long.TryParse(MediaId, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0))
                return "TheMovieDb 编号须为正整数；按片名查找请用编号框上的查找";
            if (!int.TryParse(MinimumSize, NumberStyles.None, CultureInfo.InvariantCulture, out var minimum) || minimum < 0)
                return "最小文件大小须为非负整数，单位 MB";
            if (Type == TypeSeries && Season.Length > 0 &&
                (!int.TryParse(Season, NumberStyles.None, CultureInfo.InvariantCulture, out var season) || season < 0))
                return "季号须为非负整数（特别篇为 0）";
            if (Histories.Count > 0 && (Histories.Count != Files.Count ||
                Histories.Select(history => history.Id).Distinct().Count() != Histories.Count))
                return "原整理记录和文件清单对不上，请重新查找记录";
            if (FromHistory && Histories.Count == 0) return "请先找到原整理记录，再复用历史识别信息";
            if (FromHistory && (MediaId.Length > 0 || Season.Length > 0 || Episode.Length > 0 ||
                EpisodeFormat.Length > 0 || EpisodeOffset.Length > 0 || EpisodeGroup.Length > 0 || Part.Length > 0))
                return "复用历史识别时不能手填媒体编号、季集或分段，请先关闭复用历史识别";
            return null;
        }
    }

    /// <summary>
    /// 拼请求正文。文件走 <see cref="MoviePilotTransfer.RequireFile"/> 一一核对 —— 服务器认的和表单里的
    /// 对不上就抛，不会「顺手」整理别的路径。
    /// </summary>
    public Dictionary<string, object?> Body(IReadOnlyList<JsonElement> files, bool preview)
    {
        if (Problem is { } problem) throw new MoviePilotException(problem);
        if (files.Count != Files.Count) throw new MoviePilotException("文件清单和表单对不上，已停止");

        for (var index = 0; index < files.Count; index++)
        {
            if (Histories.Count > 0)
            {
                var history = Histories[index];
                if (!history.Matches(Files[index].Path) || history.Id <= 0)
                    throw new MoviePilotException("原整理记录与 Emby 文件不匹配，已停止");
                MoviePilotTransfer.RequireFile(files[index], history.TransferPath);
            }
            else MoviePilotTransfer.RequireFile(files[index], Files[index].Path);
        }

        var body = new Dictionary<string, object?>
        {
            [Histories.Count > 0 ? Histories.Count == 1 ? "logid" : "logids" : Files.Count == 1 ? "fileitem" : "fileitems"] =
                Histories.Count > 0 ? Histories.Count == 1 ? Histories[0].Id : Histories.Select(history => history.Id).ToArray()
                    : files.Count == 1 ? files[0] : files,
            ["type_name"] = Type,
            ["min_filesize"] = int.Parse(MinimumSize, CultureInfo.InvariantCulture),
            ["scrape"] = Scrape,
            ["library_type_folder"] = TypeFolder,
            ["library_category_folder"] = CategoryFolder,
            ["from_history"] = FromHistory,
            ["reorganize"] = Reorganize,
            ["skip_success"] = !Reorganize,
            ["preview"] = preview
        };

        if (TargetStorage.Length > 0) body["target_storage"] = TargetStorage;
        if (TargetPath.Length > 0) body["target_path"] = TargetPath;
        if (TransferType.Length > 0) body["transfer_type"] = TransferType;
        if (MediaId.Length > 0)
        {
            body["media_source"] = MediaSource;
            body["media_id"] = MediaId;
        }
        if (Part.Length > 0) body["episode_part"] = Part;
        if (Type == TypeSeries)
        {
            if (Season.Length > 0) body["season"] = int.Parse(Season, CultureInfo.InvariantCulture);
            if (Episode.Length > 0) body["episode_detail"] = Episode;
            if (EpisodeFormat.Length > 0) body["episode_format"] = EpisodeFormat;
            if (EpisodeOffset.Length > 0) body["episode_offset"] = EpisodeOffset;
            if (EpisodeGroup.Length > 0) body["episode_group"] = EpisodeGroup;
        }

        return body;
    }

    private static bool IsAbsolutePath(string value) => MoviePilotTransfer.IsAbsolutePath(value);
}

/// <summary>
/// 预览／提交回执里的一行。是个普通类而不是 record：XAML 的 DataTemplate 会为 x:DataType 生成激活代码，
/// init-only 属性在那里赋不了值（CS8852，编译过不去）；这一行的字段本来就一次填好不再变。
/// </summary>
public sealed class MoviePilotTransferLine
{
    public string Source { get; set; } = "";
    public string SourceStorage { get; set; } = "";
    internal bool SourceStorageConflict { get; set; }
    public string Target { get; set; } = "";
    public string Title { get; set; } = "";
    public string State { get; set; } = "";
    public bool Success { get; set; }
    public string Message { get; set; } = "";
    internal bool PathsVisible => MoviePilotDisplayText.CanDisplay(Source) && MoviePilotDisplayText.CanDisplay(Target);
    public string DisplaySource => MoviePilotDisplayText.Path(Source);
    public string DisplayTarget => MoviePilotDisplayText.Path(Target);

    // 上游允许 skipped 与 success:false 同时出现，retry_wait 也不代表已完成。
    internal string ReceiptState => !Success && State is ("completed" or "accepted") ? "" : State;

    public string Status => ReceiptState switch
    {
        "preview" => Success ? "可整理" : "无法整理",
        "accepted" => "已接收，等待整理",
        "completed" => "已完成",
        "failed" => "失败",
        "retry_wait" => "等待重试",
        "skipped" => "已跳过",
        "manual_review" => "需要人工复核",
        _ => "状态未确认"
    };

    /// <summary>预览清单里一行的大字：会搬到哪儿（或源是什么）。</summary>
    public string Headline => Target.Length > 0 ? DisplayTarget : Source.Length > 0 ? DisplaySource
        : Title.Length > 0 ? MoviePilotDisplayText.Label(Title) : "（没有路径）";

    /// <summary>同一行的小字：状态加失败的那句话。</summary>
    public string StatusLine => Message.Length == 0 ? Status : $"{Status} — {Message}";
}

public sealed record MoviePilotTransferResult(
    bool Success, string Message, IReadOnlyList<MoviePilotTransferLine> Items, bool IsPreview)
{
    /// <summary>预览可整理才放行提交 —— 没看过预览就按整理，等于蒙着眼搬文件。</summary>
    public bool CanSubmit => IsPreview && Success && Items.Count > 0 &&
        Items.All(item => item.Success && !string.IsNullOrWhiteSpace(item.Target) && item.PathsVisible);

    public string Summary => IsPreview
        ? $"预览 {Items.Count} 项：可整理 {Items.Count(item => item.Success)}，失败 {Items.Count(item => !item.Success)}"
        : $"已完成 {Items.Count(item => item.ReceiptState == "completed")}，已接收 {Items.Count(item => item.ReceiptState == "accepted")}，" +
          $"已跳过 {Items.Count(item => item.ReceiptState == "skipped")}，失败或待处理 {Items.Count(item => item.ReceiptState is not ("completed" or "accepted" or "skipped"))}";
}

public sealed class MoviePilotTransferPreview
{
    private JsonElement _requestSnapshot;
    private JsonElement _resultSnapshot;
    private int _submissionStarted;

    public MoviePilotTransferPreview(MoviePilotTransferRequest request, IReadOnlyList<JsonElement> files,
        MoviePilotTransferResult result)
    {
        Request = request with
        {
            Files = System.Array.AsReadOnly(request.Files.ToArray()),
            Histories = System.Array.AsReadOnly(request.Histories.ToArray())
        };
        Files = System.Array.AsReadOnly(files.Select(file => file.Clone()).ToArray());
        Result = result;
    }

    public MoviePilotTransferRequest Request { get; }
    public IReadOnlyList<JsonElement> Files { get; }
    public MoviePilotTransferResult Result { get; }
    internal string ConnectionStamp { get; private set; } = "";

    public bool HasHiddenPaths => Result.Items.Any(item => !item.PathsVisible) ||
        Request.Histories.Any(history => !MoviePilotDisplayText.CanDisplay(history.TargetPath));
    public bool CanSubmit => Volatile.Read(ref _submissionStarted) == 0 && Result.CanSubmit && !HasHiddenPaths &&
        Result.Items.Count == Files.Count &&
        Files.All(file => Result.Items.Count(item => MoviePilotTransfer.SameFile(item, file)) == 1);

    internal void Seal(string connectionStamp)
    {
        ConnectionStamp = connectionStamp;
        _requestSnapshot = JsonSerializer.SerializeToElement(Request.Body(Files, preview: false));
        _resultSnapshot = JsonSerializer.SerializeToElement(Result);
    }

    public bool Matches(MoviePilotTransferRequest request) => request with { Files = Request.Files, Histories = Request.Histories } == Request &&
        request.Files.SequenceEqual(Request.Files) && request.Histories.SequenceEqual(Request.Histories);

    internal void ClaimSubmission(string connectionStamp)
    {
        if (ConnectionStamp.Length == 0 || ConnectionStamp != connectionStamp)
            throw new MoviePilotTransferBlockedException("MoviePilot 连接配置已改变，请重新查找记录和预览");
        if (!CanSubmit || !JsonElement.DeepEquals(_requestSnapshot,
                JsonSerializer.SerializeToElement(Request.Body(Files, preview: false))) ||
            !JsonElement.DeepEquals(_resultSnapshot, JsonSerializer.SerializeToElement(Result)))
            throw new MoviePilotTransferBlockedException("整理预览已失效或已提交，请先核对服务端记录");
        if (Interlocked.CompareExchange(ref _submissionStarted, 1, 0) != 0)
            throw new MoviePilotTransferBlockedException("此预览已经提交，不能重复发送");
    }
}

public static class MoviePilotTransfer
{
    private const string ReviewReceipt = "整理结果未完全确认，请到 MoviePilot 核对整理历史；不要整批重试。";

    public static string PathName(string path) => path.Replace('\\', '/').TrimEnd('/').Split('/')[^1];

    /// <summary>
    /// 只认本地绝对路径（含 UNC）。MoviePilot 在另一台机器上，Emby 报来的相对路径或网址对它没有意义；
    /// 磁盘根目录（<c>/</c>、<c>D:\</c>）也挡下 —— 整理根目录等于把整个盘搬走。
    /// </summary>
    public static bool IsAbsolutePath(string value)
    {
        var path = value.Trim();
        if (path.Length == 0 || path.Contains("://", StringComparison.Ordinal) || path.Any(char.IsControl)) return false;

        var normal = path.Replace('\\', '/');
        if (normal.Split('/').Any(part => part is "." or "..")) return false;

        if (normal.StartsWith("//", StringComparison.Ordinal))
            return normal.Split('/', StringSplitOptions.RemoveEmptyEntries).Length >= 3;

        if (normal.StartsWith('/')) return normal.Trim('/').Length > 0;

        return normal.Length > 3 && char.IsAsciiLetter(normal[0]) && normal[1] == ':' && normal[2] == '/' &&
            normal[3..].Trim('/').Length > 0;
    }

    /// <summary>Windows 路径不区分大小写；同一台机器上的判断才这样，远端路径按原样比。</summary>
    public static bool SamePath(string left, string right) =>
        string.Equals(
            left.Replace('\\', '/').TrimEnd('/'),
            right.Replace('\\', '/').TrimEnd('/'),
            left.Length > 1 && left[1] == ':' || left.StartsWith("\\\\", StringComparison.Ordinal)
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal);

    /// <summary>
    /// 「storage/list 回来的这份文件就是表单里那一个」—— 存储类型、文件身份、路径三者都对上才放行。
    /// 路径对不上时宁可整个停掉：改成整理父目录的「兜底」会把没点名的文件一起搬走。
    /// </summary>
    public static void RequireFile(JsonElement file, string path)
    {
        if (!IsAbsolutePath(path) || file.ValueKind != JsonValueKind.Object ||
            Text(file, "storage") is not ("" or "local") ||
            Text(file, "type") != "file" ||
            !SamePath(Text(file, "path"), path))
            throw new MoviePilotException(
                $"MoviePilot 返回的文件和要整理的路径对不上（{MoviePilotDisplayText.Path(path)}），已停止；不会改为整理别的目录");
    }

    internal static bool SameFile(MoviePilotTransferLine line, JsonElement file)
    {
        // Older versions omit source_storage. All sources currently accepted by RequireFile are local.
        var storage = Text(file, "storage");
        return !line.SourceStorageConflict && (line.SourceStorage.Length == 0 || line.SourceStorage == storage ||
                line.SourceStorage == "local" && storage.Length == 0) &&
            SamePath(line.Source, Text(file, "path"));
    }

    public static string ParentPath(string path)
    {
        var normal = path.Replace('\\', '/').TrimEnd('/');
        var last = normal.LastIndexOf('/');
        if (last < 0) return "/";
        if (last <= 2 && normal[1] == ':') return normal[..(last + 1)];
        return last == 0 ? "/" : normal[..last];
    }

    public static MoviePilotTransferResult ParseResult(JsonElement data, bool success, bool preview)
    {
        var lines = new List<MoviePilotTransferLine>();
        if (data.ValueKind == JsonValueKind.Object &&
            data.TryGetProperty("items", out var items) &&
            items.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in items.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    success = false;
                    continue;
                }
                var itemSuccess = Bool(item, "success");
                var sourceStorage = Text(item, "source_storage");
                var embeddedStorage = item.TryGetProperty("source_item", out var file) ? Text(file, "storage") : "";
                lines.Add(new MoviePilotTransferLine
                {
                    Source = Text(item, "source"),
                    SourceStorage = sourceStorage.Length > 0 ? sourceStorage : embeddedStorage,
                    SourceStorageConflict = sourceStorage.Length > 0 && embeddedStorage.Length > 0 && sourceStorage != embeddedStorage,
                    Target = Text(item, "target"),
                    Title = Text(item, "title"),
                    State = preview ? "preview" : Text(item, "state"),
                    Success = itemSuccess,
                    Message = itemSuccess ? "" : preview ? "请核对文件和整理选项后重新预览。" : "请在 MoviePilot 核对整理历史，勿重复提交。"
                });
            }
        }

        var detail = success && lines.All(line => line.Success) ? ""
            : preview ? "预览未完成，请核对文件和整理选项后重新预览。"
            : ReviewReceipt;
        return new MoviePilotTransferResult(success, detail, lines, preview);
    }

    internal static MoviePilotTransferResult CompleteReceipt(MoviePilotTransferResult result, MoviePilotTransferPreview preview)
    {
        var lines = result.Items.ToList();
        var legacyAccepted = result.Success && lines.Count == 0;
        var planned = preview.Result.Items;
        foreach (var expected in planned)
        {
            // 只匹配原始回执，补出的待复核行不能再用来认领另一集。旧版可只返回目标文件。
            var matches = result.Items.Where(line => SamePath(line.Source, expected.Source) ||
                line.Source.Length == 0 && line.Target.Length > 0 && SamePath(line.Target, expected.Target)).Take(2).ToArray();
            if (matches is [var match] && !match.SourceStorageConflict && match.SourceStorage is "" or "local" &&
                (match.Target.Length == 0 || SamePath(match.Target, expected.Target)) &&
                (match.Source.Length > 0 || planned.Count(item => SamePath(item.Target, match.Target)) == 1)) continue;
            lines.Add(new MoviePilotTransferLine
            {
                Source = expected.Source,
                Target = expected.Target,
                State = legacyAccepted ? "accepted" : "manual_review",
                Success = legacyAccepted,
                Message = legacyAccepted ? "服务器已接收，完成状态待确认" : "此文件没有唯一的明确回执，请在 MoviePilot 核对，勿重复提交"
            });
        }
        var confirmed = result.Success && lines.Count == planned.Count &&
            lines.All(line => line.Success && line.State is "completed" or "accepted" or "skipped");
        return result with
        {
            Success = confirmed,
            Message = confirmed ? "" : ReviewReceipt,
            Items = lines
        };
    }

    /// <summary>按下去之前给用户看的那段话：会动哪些文件、怎么动、覆盖和清历史的后果。</summary>
    public static string Confirmation(MoviePilotTransferRequest request, MoviePilotTransferResult preview, bool background,
        string targetStorageCaption = "", MoviePilotTransferOptions? options = null)
    {
        var mode = request.TransferType switch
        {
            "copy" => "复制",
            "move" => "移动（源文件会被移走）",
            "link" => "硬链接",
            "softlink" => "软链接",
            _ => "按目的目录的配置（可能是移动）"
        };

        var paths = string.Join("\n", preview.Items.Select(item =>
            $"源：{item.DisplaySource}\n目标：{item.DisplayTarget}"));
        var oldTargets = request.Histories.Where(history => history.TargetPath.Length > 0)
            .Select(history => (history.TargetPath, Storage: options?.StorageReference(history.TargetStorage) ?? history.TargetStorage))
            .Distinct().ToList();
        var targetStorage = targetStorageCaption.Length > 0 ? targetStorageCaption + "\n" : "";
        return $"{(background ? "把整理加入 MoviePilot 队列" : "现在整理")}，预览共 {preview.Items.Count} 项。\n" +
            $"整理方式：{mode}\n{targetStorage}{paths}\n" +
            "目标同名文件按 MoviePilot 的覆盖规则处理，同名字幕、音轨可能一起整理；Emby 里记录的原路径可能失效。" +
            (request.Reorganize ? "\n重新整理会清理命中的成功历史和旧目标文件，这一步无法在本客户端撤销。" : "") +
            (oldTargets.Count > 0 ? "\n按原记录整理仍可能清理以下旧目标（关闭重新整理也不代表保留）：\n" +
                string.Join("\n", oldTargets.Select(target => target.Storage is "" or "local"
                    ? MoviePilotDisplayText.Path(target.TargetPath)
                    : $"{MoviePilotDisplayText.Label(options?.FindStorage(target.Storage)?.Name ?? target.Storage)} · {MoviePilotDisplayText.Path(target.TargetPath)}")) : "") +
            (request.FromHistory ? "\n已开启复用历史识别，旧历史里的媒体信息优先于本次填写的编号。" : "");
    }

    public static IEnumerable<JsonElement> Array(JsonElement data) =>
        data.ValueKind == JsonValueKind.Array ? data.EnumerateArray() : [];

    public static string Text(JsonElement item, string key) => MoviePilotJson.String(item, key) ?? "";

    public static bool Bool(JsonElement item, string key) =>
        MoviePilotJson.Member(item, key).ValueKind == JsonValueKind.True;
}
