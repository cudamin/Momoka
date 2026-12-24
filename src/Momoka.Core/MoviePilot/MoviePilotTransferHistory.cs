namespace Momoka.MoviePilot;

public sealed record MoviePilotTransferHistory
{
    public long Id { get; init; }
    internal string ConnectionStamp { get; init; } = "";
    internal JsonElement Snapshot { get; init; }
    public string Title { get; init; } = "";
    public string Type { get; init; } = "";
    public string MediaSource { get; init; } = "";
    public string MediaId { get; init; } = "";
    public string TmdbId { get; init; } = "";
    public string Image { get; init; } = "";
    public string Year { get; init; } = "";
    public long? Size { get; init; }
    public string SourceStorage { get; init; } = "";
    public string TargetStorage { get; init; } = "";
    public string Seasons { get; init; } = "";
    public string Episodes { get; init; } = "";
    public string Mode { get; init; } = "";
    public bool Success { get; init; }
    public string Date { get; init; } = "";
    public string SourcePath { get; init; } = "";
    public string TargetPath { get; init; } = "";
    public JsonElement SourceFile { get; init; }
    public JsonElement TargetFile { get; init; }

    public JsonElement TransferFile => Success && Mode.Contains("move", StringComparison.OrdinalIgnoreCase) ? TargetFile : SourceFile;
    public string TransferPath => MoviePilotTransfer.Text(TransferFile, "path");
    public string Display => $"#{Id} · {MoviePilotDisplayText.Label(Title)} · {MoviePilotDisplayText.Label(Seasons + Episodes)} · {(Success ? "成功" : "失败")} · {MoviePilotDisplayText.Label(Date)}";
    public bool Matches(string path) => MoviePilotTransfer.SamePath(TargetPath, path) || MoviePilotTransfer.SamePath(SourcePath, path);

    public static MoviePilotTransferHistory? Parse(JsonElement item)
    {
        if (!long.TryParse(Scalar(item, "id"), NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0) return null;
        var sourceFile = Member(item, "src_fileitem");
        var targetFile = Member(item, "dest_fileitem");
        return new MoviePilotTransferHistory
        {
            Id = id,
            Snapshot = item.Clone(),
            Title = Scalar(item, "title"),
            Type = Scalar(item, "type"),
            MediaSource = Scalar(item, "media_source"),
            MediaId = Scalar(item, "media_id"),
            TmdbId = Scalar(item, "tmdbid"),
            Image = Scalar(item, "image"),
            Year = Scalar(item, "year"),
            Size = FileSize(sourceFile) ?? FileSize(targetFile) ?? ScalarSize(item, "filesize"),
            SourceStorage = Scalar(item, "src_storage") is { Length: > 0 } sourceStorage
                ? sourceStorage : MoviePilotTransfer.Text(sourceFile, "storage"),
            TargetStorage = Scalar(item, "dest_storage") is { Length: > 0 } targetStorage
                ? targetStorage : MoviePilotTransfer.Text(targetFile, "storage"),
            Seasons = Scalar(item, "seasons"),
            Episodes = Scalar(item, "episodes"),
            Mode = Scalar(item, "mode"),
            Success = MoviePilotTransfer.Bool(item, "status"),
            Date = Scalar(item, "date"),
            SourcePath = MoviePilotTransfer.Text(sourceFile, "path") is { Length: > 0 } src ? src : Scalar(item, "src"),
            TargetPath = MoviePilotTransfer.Text(targetFile, "path") is { Length: > 0 } dest ? dest : Scalar(item, "dest"),
            SourceFile = sourceFile,
            TargetFile = targetFile
        };
    }

    private static long? FileSize(JsonElement file) => ScalarSize(file, "size");

    private static long? ScalarSize(JsonElement item, string name) =>
        long.TryParse(Scalar(item, name), NumberStyles.None, CultureInfo.InvariantCulture, out var size) && size >= 0 ? size : null;

    internal static string Scalar(JsonElement item, string name) => MoviePilotJson.Scalar(MoviePilotJson.Member(item, name));

    internal static JsonElement Member(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var member) ? member.Clone() : default;
}

public sealed record MoviePilotTransferHistoryPage(IReadOnlyList<MoviePilotTransferHistory> Items, int Total);

public static class MoviePilotTransferHistoryMatch
{
    private enum HistoryCheck { ManualTransfer, AniBtBatch, MediaManagement }

    internal static async Task RecheckTransferAsync(IReadOnlyList<MoviePilotTransferHistory> selected,
        Func<string, Task<IReadOnlyList<MoviePilotTransferHistory>>> readHistories,
        Func<Task<MoviePilotTransferOptions>> readOptions)
    {
        await RecheckAsync(selected, HistoryCheck.ManualTransfer, readHistories).ConfigureAwait(false);
        var links = await FindTargetLinksAsync(selected, readHistories, readOptions).ConfigureAwait(false);
        if (links.Count > 0)
            throw new MoviePilotTransferBlockedException("旧目标还被软链接记录引用（" +
                string.Join("、", links.Select(history => $"#{history.Id}")) +
                "）。重新整理可能让它们失效，请先在 MoviePilot 处理引用关系；本次没有提交。");
    }

    /// <summary>整批写入前复核原记录与旧目标引用；存储选项按需读取，避免后项存储别名引用被漏检。</summary>
    internal static async Task RecheckAniBtBatchAsync(IReadOnlyList<MoviePilotTransferHistory> selected,
        Func<string, Task<IReadOnlyList<MoviePilotTransferHistory>>> readHistories,
        Func<Task<MoviePilotTransferOptions>> readOptions)
    {
        await RecheckAsync(selected, HistoryCheck.AniBtBatch, readHistories).ConfigureAwait(false);
        var links = await FindTargetLinksAsync(selected, readHistories, readOptions).ConfigureAwait(false);
        if (links.Count > 0)
            throw new MoviePilotTransferBlockedException("旧目标还被软链接记录引用，请先在 MoviePilot 处理；本批次没有提交");
    }

    internal static async Task RecheckPlanAsync(MoviePilotHistoryPlan plan, bool submitting,
        Func<string, Task<IReadOnlyList<MoviePilotTransferHistory>>> readHistories)
    {
        await RecheckAsync(plan.Histories, HistoryCheck.MediaManagement, readHistories).ConfigureAwait(false);
        // 删除要等用户选定记录，智能整理在准备和提交时都查两端。仅删除记录不涉及文件。
        if (plan.Action == MoviePilotHistoryAction.DeleteRecord || !submitting && !plan.Smart) return;
        foreach (var group in PlanFiles(plan).GroupBy(file => file.Path, StringComparer.Ordinal))
        {
            var related = await readHistories(group.Key).ConfigureAwait(false);
            if (References(group, related, options: null, deleting: !plan.Smart).Any())
                throw new MoviePilotOperationBlockedException("要处理的文件仍被其他软链接整理记录引用（包括本批次内引用），请先在 MoviePilot 处理引用关系；本次没有提交");
        }
    }

    /// <summary>
    /// 按标题各读一轮完整历史，只核对已选编号的原始快照。读取方负责连接和取消检查。
    /// 重新整理还要核对实际用作源的文件。媒体管理按操作范围自行核对文件。
    /// </summary>
    private static async Task RecheckAsync(IReadOnlyList<MoviePilotTransferHistory> selected, HistoryCheck check,
        Func<string, Task<IReadOnlyList<MoviePilotTransferHistory>>> readHistories)
    {
        foreach (var group in selected.GroupBy(history => history.Title, StringComparer.Ordinal))
        {
            var current = await readHistories(group.Key).ConfigureAwait(false);
            // FindTransferHistoriesAsync 已拒绝单页和跨页重复编号。返回顺序不影响用户确认的范围。
            var byId = current.ToDictionary(history => history.Id);
            foreach (var original in group)
            {
                if (!byId.TryGetValue(original.Id, out var fresh) || original.Snapshot.ValueKind != JsonValueKind.Object ||
                    !JsonElement.DeepEquals(fresh.Snapshot, original.Snapshot))
                    throw check switch
                    {
                        HistoryCheck.ManualTransfer => new MoviePilotTransferBlockedException("原整理记录已经改变，请重新查找记录和预览"),
                        HistoryCheck.AniBtBatch => new MoviePilotTransferBlockedException("原整理记录已经改变，请重新查找记录和预览；本批次没有提交"),
                        HistoryCheck.MediaManagement => new MoviePilotOperationBlockedException("原整理记录已经改变，请重新查询并确认；本次没有提交"),
                        _ => new ArgumentOutOfRangeException(nameof(check))
                    };
                if (check != HistoryCheck.MediaManagement)
                    MoviePilotTransfer.RequireFile(fresh.TransferFile, original.TransferPath);
            }
        }
    }

    /// <summary>Storage belongs to file identity; contradictory snapshots cannot authorize file operations.</summary>
    internal static string Storage(MoviePilotTransferHistory history, bool source, MoviePilotTransferOptions? options = null)
    {
        var file = source ? history.SourceFile : history.TargetFile;
        var declared = source ? history.SourceStorage : history.TargetStorage;
        var embedded = MoviePilotTransfer.Text(file, "storage");
        if (options is not null)
        {
            declared = options.StorageReference(declared);
            embedded = options.StorageReference(embedded);
        }
        if (declared.Length > 0 && embedded.Length > 0 && declared != embedded)
            throw new MoviePilotException("整理记录的文件存储身份互相矛盾，请先在 MoviePilot 核对");
        return declared.Length > 0 ? declared : embedded.Length > 0 ? embedded
            : file.ValueKind == JsonValueKind.Object ? "local" : "";
    }

    private static bool IsSoftLink(MoviePilotTransferHistory history) => history.Success && history.Mode == "softlink";

    private readonly record struct HistoryFile(MoviePilotTransferHistory History, bool IsSource)
    {
        public string Path => IsSource ? History.SourcePath : History.TargetPath;

        public bool MatchesSource(MoviePilotTransferHistory link) =>
            History.Id != link.Id && MoviePilotTransfer.SamePath(link.SourcePath, Path);

        public bool IsReferencedBy(MoviePilotTransferHistory link, MoviePilotTransferOptions? options)
        {
            if (!MatchesSource(link)) return false;
            var source = Storage(link, source: true, options);
            var file = Storage(History, IsSource, options);
            // 只有明确属于不同存储才能排除引用。
            return source.Length == 0 || file.Length == 0 || source == file;
        }

        // 仅在删除源文件时，同一本地目标的重复历史才描述同一份链接。
        public bool IsDuplicateLink(MoviePilotTransferHistory link) => IsSource &&
            link.TargetStorage is "" or "local" && History.TargetStorage is "" or "local" &&
            MoviePilotTransfer.SamePath(link.TargetPath, History.TargetPath);
    }

    private static IEnumerable<HistoryFile> PlanFiles(MoviePilotHistoryPlan plan)
    {
        foreach (var history in plan.Histories)
        {
            if ((plan.DeleteSource || plan.Smart) && history.SourcePath.Length > 0) yield return new(history, true);
            if ((plan.DeleteDestination || plan.Smart) && history.TargetPath.Length > 0) yield return new(history, false);
        }
    }

    private static HistoryFile[] Targets(IEnumerable<MoviePilotTransferHistory> selected) =>
        selected.Where(history => history.TargetPath.Length > 0).Select(history => new HistoryFile(history, false)).ToArray();

    private static async Task<IReadOnlyList<MoviePilotTransferHistory>> FindTargetLinksAsync(
        IReadOnlyList<MoviePilotTransferHistory> selected,
        Func<string, Task<IReadOnlyList<MoviePilotTransferHistory>>> readHistories,
        Func<Task<MoviePilotTransferOptions>>? readOptions)
    {
        var targets = Targets(selected);
        foreach (var path in targets.Select(file => file.Path).Distinct(StringComparer.Ordinal))
        {
            // 按路径搜索可能带回其他文件的记录。任一回包都要核对整批旧目标。
            var current = await readHistories(path).ConfigureAwait(false);
            MoviePilotTransferOptions? options = null;
            if (readOptions is not null && targets.Any(file => file.History.TargetStorage is not ("" or "local") &&
                current.Any(link => IsSoftLink(link) && file.MatchesSource(link))))
                options = await readOptions().ConfigureAwait(false);
            var links = References(targets, current, options).ToList();
            if (links.Count > 0) return links;
        }
        return [];
    }

    public static IReadOnlyList<MoviePilotTransferHistory> Dependents(
        IEnumerable<MoviePilotTransferHistory> selected, IEnumerable<MoviePilotTransferHistory> all,
        MoviePilotTransferOptions? options = null) => References(Targets(selected), all, options).ToList();

    // 媒体管理命中一项即停。整理和对话框需按响应顺序列出全部引用编号。
    private static IEnumerable<MoviePilotTransferHistory> References(IEnumerable<HistoryFile> files,
        IEnumerable<MoviePilotTransferHistory> histories, MoviePilotTransferOptions? options, bool deleting = false) =>
        histories.Where(link => IsSoftLink(link) && files.Any(file => file.IsReferencedBy(link, options) &&
            (!deleting || !file.IsDuplicateLink(link))));

    /// <summary>Emby 指向整理后的文件；目标路径匹配优先，不能误选把软链接再次当源的后续记录。</summary>
    public static IReadOnlyList<MoviePilotTransferHistory> Candidates(IEnumerable<MoviePilotTransferHistory> histories, string path)
    {
        var records = histories.Where(history => history.Matches(path)).DistinctBy(history => history.Id).ToList();
        var targets = records.Where(history => MoviePilotTransfer.SamePath(history.TargetPath, path)).ToList();
        return (targets.Count > 0 ? targets : records).OrderByDescending(history => history.Id).ToList();
    }

    public static IReadOnlyList<MoviePilotTransferHistory> RequireMatches(
        MoviePilotTransferContext context, IEnumerable<MoviePilotTransferHistory> histories)
    {
        var records = histories.ToList();
        var matched = new List<MoviePilotTransferHistory>();
        foreach (var file in context.Files)
        {
            var candidates = Candidates(records, file.Path);
            if (candidates.Count != 1)
                throw new MoviePilotException(candidates.Count == 0
                    ? $"没有找到此文件的原整理记录：{MoviePilotDisplayText.Path(file.Path)}。请先在 MoviePilot 核对整理历史及路径映射；不会改为整理父目录。"
                    : $"此文件有 {candidates.Count} 条原整理记录，请先选择要重新整理的那一条：{MoviePilotDisplayText.Path(file.Path)}");
            matched.Add(candidates[0]);
        }
        if (matched.DistinctBy(history => history.Id).Count() != matched.Count)
            throw new MoviePilotException("多个文件对应同一条整理记录，已停止，避免重复提交");
        return matched;
    }

    /// <summary>删除按明确文件收集全部原记录供选择；同一目标的多条历史不等于多个文件版本。</summary>
    public static IReadOnlyList<MoviePilotTransferHistory> RequireDeletionMatches(
        MoviePilotTransferContext context, IEnumerable<MoviePilotTransferHistory> histories, bool requireDestination = false)
    {
        var records = histories.ToList();
        var matched = new List<MoviePilotTransferHistory>();
        foreach (var file in context.Files)
        {
            var candidates = DeletionCandidates(records, file.Path, requireDestination);
            if (candidates.Count == 0)
                throw new MoviePilotException($"没有找到此文件的原整理记录：{MoviePilotDisplayText.Path(file.Path)}。请先在 MoviePilot 核对整理历史及路径映射；不会改为删除父目录。");
            matched.AddRange(candidates);
        }
        return matched.DistinctBy(history => history.Id).ToList();
    }

    internal static IReadOnlyList<MoviePilotTransferHistory> DeletionCandidates(
        IEnumerable<MoviePilotTransferHistory> histories, string path, bool requireDestination = false)
    {
        var records = histories.DistinctBy(history => history.Id).ToArray();
        var targets = records.Where(history => MatchesLocalFile(history, source: false, path)).ToArray();
        return (targets.Length > 0 || requireDestination ? targets
            : records.Where(history => MatchesLocalFile(history, source: true, path)))
            .OrderByDescending(history => history.Id).ToArray();
    }

    private static bool MatchesLocalFile(MoviePilotTransferHistory history, bool source, string path)
    {
        var file = source ? history.SourceFile : history.TargetFile;
        var rawPath = MoviePilotTransferHistory.Scalar(history.Snapshot, source ? "src" : "dest");
        if (rawPath.Length > 0 && !MoviePilotTransfer.SamePath(rawPath, MoviePilotTransfer.Text(file, "path")))
            throw new MoviePilotException("整理记录的文件路径身份互相矛盾，请先在 MoviePilot 核对");
        return file.ValueKind == JsonValueKind.Object && MoviePilotTransfer.Text(file, "type") == "file" &&
            Storage(history, source) == "local" && MoviePilotTransfer.IsAbsolutePath(path) &&
            MoviePilotTransfer.SamePath(MoviePilotTransfer.Text(file, "path"), path);
    }
}
