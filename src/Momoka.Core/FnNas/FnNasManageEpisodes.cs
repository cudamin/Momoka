using System.Text.Json.Nodes;

namespace Momoka.FnNas;

/// <summary>批量改季/集号时的一条 <c>scrap/rescrap/batch</c> 项。</summary>
public sealed record FnNasEpisodeChange(string MediaGuid, int SeasonNumber, int EpisodeNumber);

/// <summary>
/// 飞牛「管理剧集」弹窗的纯逻辑（官方 0.9.8 <c>QG/MG/AG/jG/YG/PG</c>）。
/// <para>
/// 弹窗本身只是这些规则的一层壳：季/集号钳制（季 0–999999、集 1–999999，越界钳到边界并强制重刮）、
/// 草稿与原值字符串比较、待删集合、四个标签页的可见性、多版本分组与每 30 集一组的滚动分段。
/// 写进 Core 是为了让每条规则都能被离线测试钉住 —— 这些规则错一格，屏上看起来都只是「点了没反应」。
/// </para>
/// </summary>
public sealed class FnNasManageEpisodes
{
    public const int SeasonMin = 0;
    public const int SeasonMax = 999999;
    public const int EpisodeMin = 1;
    public const int EpisodeMax = 999999;
    public const int GroupSize = 30;

    /// <summary>一集文件在弹窗里的状态。草稿是用户输入框里的字符串，空/空白表示回到默认值。</summary>
    public sealed class Row
    {
        internal Row(string mediaGuid, string fileName, string filePath, int? originalSeason, int? originalEpisode,
            int season, int episode, bool requiresRescrap, string? defaultSeasonText, string? defaultEpisodeText)
        {
            MediaGuid = mediaGuid;
            FileName = fileName;
            FilePath = filePath;
            OriginalSeason = originalSeason;
            OriginalEpisode = originalEpisode;
            Season = season;
            Episode = episode;
            RequiresRescrap = requiresRescrap;
            DefaultSeasonText = defaultSeasonText;
            DefaultEpisodeText = defaultEpisodeText;
        }

        public string MediaGuid { get; }
        public string FileName { get; }
        public string FilePath { get; }
        public int? OriginalSeason { get; }
        public int? OriginalEpisode { get; }

        /// <summary>钳制后的季/集号（官方 <c>hG</c> 写回的 <c>season_number</c>/<c>episode_number</c>）。</summary>
        public int Season { get; }
        public int Episode { get; }
        public bool RequiresRescrap { get; }
        public string? DefaultSeasonText { get; }
        public string? DefaultEpisodeText { get; }
        public bool MarkedForDeletion { get; internal set; }
        public string? DraftSeason { get; internal set; }
        public string? DraftEpisode { get; internal set; }

        /// <summary>输入框里当前的值；没有草稿时就是官方给的默认文本（未知/空为 null）。</summary>
        public string? SeasonText => DraftSeason ?? DefaultSeasonText;
        public string? EpisodeText => DraftEpisode ?? DefaultEpisodeText;

        public bool UnknownEpisode => OriginalEpisode == -1;
        public bool HasOriginalSeason => OriginalSeason is not null;
        public bool HasOriginalEpisode => OriginalEpisode is not null;

        /// <summary>只有已刮削（<c>trim_id</c> 非空）且未标删的行才能改季/集号（官方 <c>BG</c>）。</summary>
        public bool Editable(bool hasTrimId) => hasTrimId && !MarkedForDeletion;

        public string SeasonLabel => OriginalSeason is null ? ""
            : Season == -1 ? "未知季"
            : Season == 0 ? "特别篇"
            : $"第 {Season} 季";

        public string EpisodeLabel => OriginalEpisode is null ? ""
            : Episode == -1 ? "未知集"
            : $"第 {Episode} 集";

        /// <summary>只读行显示：季与集用「 · 」连接，空的那一项略去（官方 <c>de([season, episode])</c>）。</summary>
        public string SeasonEpisodeText => string.Join(" · ",
            new[] { SeasonLabel, EpisodeLabel }.Where(text => text.Length > 0));

        /// <summary>文件名优先 <c>filename</c>/<c>file_name</c>，再退路径末段；空时给文件路径。</summary>
        public string DisplayName => FileName.Length > 0 ? FileName : FilePath;

        /// <summary>待改号时提交的集号（官方 <c>OG</c>：空串 → -1）。</summary>
        public int PendingEpisodeNumber => ParseNumber(EpisodeText) ?? -1;

        /// <summary>待改号时提交的季号（官方 <c>DG</c>：未知/空季在集号已知时归 1）。</summary>
        public int PendingSeasonNumber
        {
            get
            {
                var episode = PendingEpisodeNumber;
                var text = SeasonText?.Trim() ?? "";
                if (text == "-1") text = "";
                if (episode != -1 && text.Length == 0) return 1;
                return ParseNumber(text) ?? -1;
            }
        }

        /// <summary>这一行是否进入 <c>scrap/rescrap/batch</c>（官方 <c>AG</c> 的过滤条件）。</summary>
        public bool NeedsRescrap
        {
            get
            {
                if (MarkedForDeletion) return false;
                if (RequiresRescrap) return true;
                var originalSeason = OriginalSeason is { } season && season != -1 ? season.ToString(CultureInfo.InvariantCulture) : null;
                var originalEpisode = OriginalEpisode is { } episode && episode != -1 ? episode.ToString(CultureInfo.InvariantCulture) : null;
                return originalSeason != SeasonText || originalEpisode != EpisodeText;
            }
        }

        private static int? ParseNumber(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            return int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;
        }
    }

    public sealed record Tabs(
        IReadOnlyList<Row> AllFiles,
        IReadOnlyList<Row> UnknownEpisodeFiles,
        IReadOnlyList<Row> MultipleVersionsFiles,
        IReadOnlyList<Row> MarkedForDeletionFiles,
        bool HasUnknownEpisode,
        bool HasMultipleVersions)
    {
        public bool ShowUnknownTab => UnknownEpisodeFiles.Count > 0 || HasUnknownEpisode;
        public bool ShowMultipleVersionsTab => MultipleVersionsFiles.Count > 0 || HasMultipleVersions;
        public int MarkedCount => MarkedForDeletionFiles.Count;
    }

    public sealed record Group(int Index, int StartEpisode, int EndEpisode, IReadOnlyList<Row> Files)
    {
        public string Label => StartEpisode == EndEpisode
            ? StartEpisode.ToString(CultureInfo.InvariantCulture)
            : $"{StartEpisode.ToString(CultureInfo.InvariantCulture)} - {EndEpisode.ToString(CultureInfo.InvariantCulture)}";
    }

    public sealed record Grouping(
        IReadOnlyList<Row> SortedFiles,
        IReadOnlyList<Group> Groups,
        IReadOnlyList<int> HiddenGroupIndices,
        bool GroupsVisible);

    public sealed record VersionGroup(int EpisodeNumber, IReadOnlyList<Row> Files);

    private readonly List<Row> _rows;
    private readonly Dictionary<string, Row> _byGuid;

    private FnNasManageEpisodes(string seasonName, string trimId, List<Row> rows)
    {
        SeasonName = seasonName;
        TrimId = trimId;
        _rows = rows;
        _byGuid = rows.GroupBy(row => row.MediaGuid, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
    }

    public string SeasonName { get; }
    public string TrimId { get; }
    public bool HasTrimId => TrimId.Length > 0;
    public IReadOnlyList<Row> Rows => _rows;

    public static FnNasManageEpisodes Create(string seasonName, string trimId, IEnumerable<JsonObject> files)
    {
        var rows = new List<Row>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var value in files)
        {
            var row = ReadRow(value);
            if (row is null || !seen.Add(row.MediaGuid)) continue;
            rows.Add(row);
        }
        return new(seasonName, trimId ?? "", rows);
    }

    internal static Row? ReadRow(JsonObject value)
    {
        var guid = Text(value, "media_guid");
        if (guid.Length == 0) return null;
        var filePath = Text(value, "file_path") is { Length: > 0 } path ? path : Text(value, "path");
        var fileName = Text(value, "filename") is { Length: > 0 } name ? name
            : Text(value, "file_name") is { Length: > 0 } legacy ? legacy
            : Path.GetFileName(filePath);

        var (originalSeason, seasonMalformed) = ReadNumber(value, "season_number");
        var (originalEpisode, episodeMalformed) = ReadNumber(value, "episode_number");
        var (season, seasonClamped) = Clamp(originalSeason, seasonMalformed, isSeason: true);
        var (episode, episodeClamped) = Clamp(originalEpisode, episodeMalformed, isSeason: false);

        // 官方 hG：__newSeasonNumber / __newEpisodeNumber 只在原值存在且不是 -1 时给出（取钳制后的值）。
        var defaultSeason = originalSeason is not null && originalSeason != -1
            ? season.ToString(CultureInfo.InvariantCulture) : null;
        var defaultEpisode = originalEpisode is not null && originalEpisode != -1
            ? episode.ToString(CultureInfo.InvariantCulture) : null;

        return new Row(guid, fileName, filePath, originalSeason, originalEpisode, season, episode,
            seasonClamped || episodeClamped, defaultSeason, defaultEpisode);
    }

    /// <summary>读原始数字：缺失/空 → null；非数字 → null 且 malformed=true（官方 NaN 钳到上界）。</summary>
    private static (int? Value, bool Malformed) ReadNumber(JsonObject value, string key)
    {
        if (!value.TryGetPropertyValue(key, out var node) || node is null) return (null, false);
        if (node is not JsonValue scalar) return (null, true);
        if (scalar.TryGetValue<int>(out var number)) return (number, false);
        if (scalar.TryGetValue<long>(out var wide))
            return wide is < int.MinValue or > int.MaxValue ? (null, true) : ((int)wide, false);
        if (scalar.TryGetValue<double>(out var real))
            return double.IsFinite(real) ? ((int)Math.Clamp(real, int.MinValue, int.MaxValue), false) : (null, true);
        var text = scalar.ToString().Trim();
        if (text.Length == 0) return (null, false);
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? (parsed, false) : (null, true);
    }

    private static (int Value, bool Clamped) Clamp(int? raw, bool malformed, bool isSeason)
    {
        var min = isSeason ? SeasonMin : EpisodeMin;
        var max = isSeason ? SeasonMax : EpisodeMax;
        if (malformed) return (max, true);
        if (raw is null) return (isSeason ? SeasonMin : EpisodeMin, false);
        var number = raw.Value;
        if (number == -1) return (-1, false);
        if (number < min) return (min, true);
        if (number > max) return (max, true);
        return (number, false);
    }

    public Row? Find(string mediaGuid) => _byGuid.GetValueOrDefault(mediaGuid);

    /// <summary>更新季号草稿；空/空白等于清掉草稿，回到官方默认值（<c>RG</c> 的 <c>?? default</c>）。</summary>
    public bool SetSeasonDraft(string mediaGuid, string? text)
    {
        if (!_byGuid.TryGetValue(mediaGuid, out var row)) return false;
        var value = string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        if (row.DraftSeason == value) return false;
        row.DraftSeason = value;
        return true;
    }

    public bool SetEpisodeDraft(string mediaGuid, string? text)
    {
        if (!_byGuid.TryGetValue(mediaGuid, out var row)) return false;
        var value = string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        if (row.DraftEpisode == value) return false;
        row.DraftEpisode = value;
        return true;
    }

    public bool ToggleMarkedForDeletion(string mediaGuid)
    {
        if (!_byGuid.TryGetValue(mediaGuid, out var row)) return false;
        row.MarkedForDeletion = !row.MarkedForDeletion;
        return true;
    }

    /// <summary>仅在移出成功后应用当次确认的文件。后续改号即使失败，重试也只能操作剩余行。</summary>
    public void ApplyRemoval(IEnumerable<string> mediaGuids)
    {
        var removed = mediaGuids.ToHashSet(StringComparer.Ordinal);
        _rows.RemoveAll(row => removed.Contains(row.MediaGuid));
        foreach (var guid in removed) _byGuid.Remove(guid);
    }

    public void ClearDrafts()
    {
        foreach (var row in _rows)
        {
            row.DraftSeason = null;
            row.DraftEpisode = null;
        }
    }

    public IReadOnlyList<Row> PendingRescrap() => _rows.Where(row => row.NeedsRescrap).ToArray();

    public IReadOnlyList<Row> PendingDeletion() => _rows.Where(row => row.MarkedForDeletion).ToArray();

    public IReadOnlyList<FnNasEpisodeChange> RescrapChanges() => PendingRescrap()
        .Select(row => new FnNasEpisodeChange(row.MediaGuid, row.PendingSeasonNumber, row.PendingEpisodeNumber))
        .ToArray();

    /// <summary><c>scrap/rescrap/batch</c> 的正文；没有要改号的行时返回 null（官方不发空请求）。</summary>
    public JsonObject? RescrapBody()
    {
        var changes = RescrapChanges();
        return changes.Count == 0 || TrimId.Length == 0 ? null : FnNasItemActions.BatchRescrap(TrimId, changes);
    }

    public Tabs ReadTabs()
    {
        var all = new List<Row>();
        var unknown = new List<Row>();
        var marked = new List<Row>();
        var unmarked = new List<Row>();
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var hasUnknown = false;
        foreach (var row in _rows)
        {
            var isUnknown = row.UnknownEpisode;
            if (isUnknown) hasUnknown = true;
            if (row.MarkedForDeletion)
            {
                marked.Add(row);
            }
            else
            {
                all.Add(row);
                unmarked.Add(row);
                if (isUnknown) unknown.Add(row);
            }
            if (isUnknown || row.OriginalSeason is null || row.OriginalEpisode is null) continue;
            var key = $"{row.OriginalSeason.Value.ToString(CultureInfo.InvariantCulture)}_{row.OriginalEpisode.Value.ToString(CultureInfo.InvariantCulture)}";
            counts[key] = counts.GetValueOrDefault(key) + 1;
        }
        var multipleKeys = counts.Where(pair => pair.Value > 1).Select(pair => pair.Key).ToHashSet(StringComparer.Ordinal);
        var multiple = new List<Row>();
        foreach (var row in _rows)
        {
            if (row.MarkedForDeletion || row.UnknownEpisode || row.OriginalSeason is null || row.OriginalEpisode is null) continue;
            var key = $"{row.OriginalSeason.Value.ToString(CultureInfo.InvariantCulture)}_{row.OriginalEpisode.Value.ToString(CultureInfo.InvariantCulture)}";
            if (multipleKeys.Contains(key)) multiple.Add(row);
        }
        return new Tabs(all, unknown, multiple, marked, hasUnknown, multipleKeys.Count > 0);
    }

    /// <summary>多版本标签页：按集号分组，组内保持文件原序，组间按集号升序（官方 <c>KG</c>）。</summary>
    public IReadOnlyList<VersionGroup> ReadVersionGroups(IReadOnlyList<Row> files)
    {
        var order = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var row in files)
        {
            if (!order.ContainsKey(row.MediaGuid) && row.OriginalEpisode is not null)
                order[row.MediaGuid] = row.OriginalEpisode.Value;
        }
        var groups = new Dictionary<int, List<Row>>();
        foreach (var row in files)
        {
            var episode = order.GetValueOrDefault(row.MediaGuid, row.OriginalEpisode ?? 0);
            if (!groups.TryGetValue(episode, out var list)) groups[episode] = list = [];
            list.Add(row);
        }
        return groups.OrderBy(pair => pair.Key).Select(pair => new VersionGroup(pair.Key, pair.Value)).ToArray();
    }

    /// <summary>「全部」标签页的分组与排序（官方 <c>PG/FG</c>）。</summary>
    public Grouping ReadGrouping()
    {
        var validKnown = new List<Row>();
        var unknownUnmarked = new List<Row>();
        var allGroupFileCount = new Dictionary<int, int>();
        var allGroupMarkedCount = new Dictionary<int, int>();
        var allGroupMaxEpisode = new Dictionary<int, int>();
        var rangeMin = int.MaxValue;
        var rangeMax = 0;

        foreach (var row in _rows)
        {
            if (row.UnknownEpisode)
            {
                if (!row.MarkedForDeletion) unknownUnmarked.Add(row);
                continue;
            }
            var episode = row.OriginalEpisode is > 0 ? row.OriginalEpisode.Value : 0;
            if (episode <= 0) continue;
            rangeMin = Math.Min(rangeMin, episode);
            rangeMax = Math.Max(rangeMax, episode);
            var index = (episode - 1) / GroupSize;
            allGroupFileCount[index] = allGroupFileCount.GetValueOrDefault(index) + 1;
            if (row.MarkedForDeletion) allGroupMarkedCount[index] = allGroupMarkedCount.GetValueOrDefault(index) + 1;
            else validKnown.Add(row);
            if (episode > allGroupMaxEpisode.GetValueOrDefault(index)) allGroupMaxEpisode[index] = episode;
        }

        var sortedKnown = validKnown
            .OrderBy(row => row.OriginalEpisode ?? 0)
            .ThenBy(row => row.FileName, StringComparer.Ordinal)
            .ToList();

        var validGroupFiles = new Dictionary<int, List<Row>>();
        var validGroupMax = new Dictionary<int, int>();
        foreach (var row in sortedKnown)
        {
            var episode = row.OriginalEpisode is > 0 ? row.OriginalEpisode.Value : 0;
            if (episode <= 0) continue;
            var index = (episode - 1) / GroupSize;
            if (!validGroupFiles.TryGetValue(index, out var list)) validGroupFiles[index] = list = [];
            list.Add(row);
            if (episode > validGroupMax.GetValueOrDefault(index)) validGroupMax[index] = episode;
        }

        var groups = new List<Group>();
        if (rangeMin != int.MaxValue && rangeMax > 0)
        {
            var firstGroup = (rangeMin - 1) / GroupSize;
            var lastGroup = (rangeMax - 1) / GroupSize;
            for (var index = firstGroup; index <= lastGroup; index++)
            {
                var count = allGroupFileCount.GetValueOrDefault(index);
                if (count <= 0) continue;
                var start = index * GroupSize + 1;
                var end = (index + 1) * GroupSize;
                if (index == lastGroup && count < GroupSize)
                {
                    var maxValid = validGroupMax.GetValueOrDefault(index);
                    var maxAll = allGroupMaxEpisode.GetValueOrDefault(index);
                    var boundary = maxValid > 0 ? maxValid : maxAll;
                    if (boundary > 0) end = boundary;
                }
                groups.Add(new Group(index, start, end, validGroupFiles.GetValueOrDefault(index) ?? []));
            }
        }

        var positions = new Dictionary<int, int>();
        for (var position = 0; position < groups.Count; position++) positions[groups[position].Index] = position;
        var hidden = new List<int>();
        foreach (var (index, count) in allGroupFileCount)
        {
            if (count <= 0 || allGroupMarkedCount.GetValueOrDefault(index) != count) continue;
            if (positions.TryGetValue(index, out var position)) hidden.Add(position);
        }
        hidden.Sort();

        var sortedFiles = new List<Row>(sortedKnown.Count + unknownUnmarked.Count);
        sortedFiles.AddRange(sortedKnown);
        sortedFiles.AddRange(unknownUnmarked);

        var groupsVisible = sortedFiles.Count >= 30 && groups.Count >= 2
            && groups.Where((_, position) => !hidden.Contains(position)).Any(group => group.Files.Count > 0);

        return new Grouping(sortedFiles, groups, hidden, groupsVisible);
    }

    /// <summary>从集号定位所在分组的按钮位置；没有匹配时回到第一组（官方 <c>findGroupIndexByEpisode</c>）。</summary>
    public int GroupIndexForEpisode(IReadOnlyList<Group> groups, int episode)
    {
        if (episode <= 0) return 0;
        var index = (episode - 1) / GroupSize;
        for (var position = 0; position < groups.Count; position++)
            if (groups[position].Index == index) return position;
        return 0;
    }

    private static string Text(JsonObject value, string key) => value[key] is JsonValue scalar
        && scalar.TryGetValue<string>(out var text) ? text : "";
}
