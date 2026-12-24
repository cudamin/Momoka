namespace Momoka.Emby;

/// <summary>
/// Which filters are on. The panel edits one of these, <see cref="ItemQuery"/> sends it, and
/// <c>UiSettings.Filters</c> stores one per library.
/// <para>
/// A plain mutable object with <see cref="List{T}"/> properties rather than sets or an immutable record,
/// because this is also the shape written to settings.json: a list round-trips through
/// <c>System.Text.Json</c> with no converter and reads back in the file as the user's own order, and a
/// selection of this size never needs a hash lookup.
/// </para>
/// </summary>
public sealed class ItemFilters
{
    /// <summary>
    /// <see cref="EmbyFilterOption.Id"/> values that are on. Ids rather than query values, so a stored
    /// selection survives a relabelling and 高清/标清 stay distinguishable — they share a key.
    /// </summary>
    public List<string> Toggles { get; set; } = [];

    public List<string> Genres { get; set; } = [];

    /// <summary>
    /// Jellyfin list 页筛选用的类型 GUID（<c>GenreIds</c>，逗号分隔）。与 Emby 4.10 的
    /// <see cref="GenreIds"/>（与 <see cref="Genres"/> 逐项对齐）分开存，因为库根/详情页发的仍是名称列表，
    /// 两种参数不能混在一起；显示名留在 <see cref="ListGenreNames"/>。
    /// </summary>
    public List<string> ListGenreIds { get; set; } = [];

    /// <summary><see cref="ListGenreIds"/> 的显示名（GUID → 名称），让工具栏提示和已选值不显示裸 GUID。</summary>
    public Dictionary<string, string> ListGenreNames { get; set; } = new(StringComparer.Ordinal);

    /// <summary>
    /// 家长评分 — <c>OfficialRatings</c>, pipe-delimited. A list rather than a single value because the
    /// web client's select is a multi-select and the server takes several ratings at once.
    /// </summary>
    public List<string> OfficialRatings { get; set; } = [];

    public List<string> Studios { get; set; } = [];

    public List<string> Tags { get; set; } = [];

    /// <summary>
    /// 与 <see cref="Genres"/> 逐项对齐的服务器 id（<c>GenreIds=id,id</c>，4.10.3.0 网页端
    /// filtermenu 的选值就带 id）。旧存档只有 <see cref="Genres"/> 名称、没有这份 id 表，或者长度
    /// 对不上时，<see cref="Contributions"/> 退回名称键（<c>Genres=名称|名称</c>）—— 两条线缆形态
    /// 都能被服务器接受，但分隔符与键不可混用。
    /// </summary>
    public List<string> GenreIds { get; set; } = [];

    /// <summary>与 <see cref="Studios"/> 对齐的 id（<c>StudioIds=id,id</c>）；空或失配时退回名称。</summary>
    public List<string> StudioIds { get; set; } = [];

    /// <summary>与 <see cref="Tags"/> 对齐的 id（<c>TagIds=id,id</c>）；空或失配时退回名称。</summary>
    public List<string> TagIds { get; set; } = [];

    /// <summary>
    /// Years as strings. They go into the query as text either way, and a settings file holding
    /// <c>["2019"]</c> is no harder to read than <c>[2019]</c> — while a list of strings means
    /// <see cref="Values"/> can hand every dynamic section the same type.
    /// </summary>
    public List<string> Years { get; set; } = [];

    public Dictionary<string, List<string>> MediaValues { get; set; } = new(StringComparer.Ordinal);

    /// <summary>
    /// How many individual choices are on; what the button's badge shows.
    /// <para>
    /// Unknown ids are not counted, for the same reason <see cref="Contributions"/> does not send them:
    /// a badge saying one filter is on, with nothing filtered and nothing to untick, is worse than a
    /// selection written by a later build quietly not applying.
    /// </para>
    /// </summary>
    public int Count =>
        Toggles.Count(id => EmbyFilterBy.Find(id) is not null)
        + Genres.Count + OfficialRatings.Count + Studios.Count + Tags.Count + Years.Count + ListGenreIds.Count
        + MediaValues.Where(pair => EmbyFilterBy.Lists.Any(list => list.Key == pair.Key)).Sum(pair => pair.Value.Count);

    public bool IsEmpty => Count == 0;

    /// <summary>
    /// True when nothing at all is stored, ids this build does not recognise included. The difference
    /// from <see cref="IsEmpty"/> only shows up against a selection written by a later build: that one
    /// filters nothing and shows nothing, so it is empty, but it is not blank and must not be discarded
    /// the first time an older build touches the panel.
    /// </summary>
    public bool IsBlank => Toggles.Count == 0 && Genres.Count == 0 && GenreIds.Count == 0
        && ListGenreIds.Count == 0 && ListGenreNames.Count == 0
        && OfficialRatings.Count == 0 && Studios.Count == 0 && StudioIds.Count == 0
        && Tags.Count == 0 && TagIds.Count == 0 && Years.Count == 0
        && MediaValues.Values.All(values => values.Count == 0);

    public bool Has(string id) => Toggles.Contains(id);

    /// <summary>
    /// The list behind one of <see cref="EmbyFilterBy.Lists"/>, so the panel can build all three
    /// sections in a loop instead of naming each one.
    /// </summary>
    public List<string> Values(string key) => key switch
    {
        EmbyFilterBy.Keys.Genres => Genres,
        EmbyFilterBy.Keys.GenreIds => ListGenreIds,
        EmbyFilterBy.Keys.OfficialRatings => OfficialRatings,
        EmbyFilterBy.Keys.Studios => Studios,
        EmbyFilterBy.Keys.Tags => Tags,
        EmbyFilterBy.Keys.Years => Years,
        _ when EmbyFilterBy.MediaListKeys.Contains(key) => MediaList(key),
        _ => throw new ArgumentOutOfRangeException(nameof(key), key, "没有这个筛选分组")
    };

    private List<string> MediaList(string key)
    {
        if (!MediaValues.TryGetValue(key, out var values)) MediaValues[key] = values = [];
        return values;
    }

    /// <summary>
    /// Turns one option on or off, taking its <see cref="EmbyFilterOption.Excludes"/> with it. Returns
    /// whether anything changed, so the caller can skip a reload it does not need.
    /// </summary>
    public bool Set(EmbyFilterOption option, bool on)
    {
        var changed = false;

        if (on)
        {
            foreach (var excluded in option.Excludes)
                changed |= Toggles.Remove(excluded);

            if (!Toggles.Contains(option.Id))
            {
                Toggles.Add(option.Id);
                changed = true;
            }
        }
        else
        {
            changed = Toggles.Remove(option.Id);
        }

        return changed;
    }

    /// <summary>
    /// Picks one choice out of a select field — 播放状态, 预告片, 已锁定 — and clears every other choice of
    /// that same field first. Returns whether anything changed.
    /// <para>
    /// The clearing is per field and not per pair of options: 可继续播放 does not contradict 已播放 the way
    /// 已播放 contradicts 未播放, but the web client's select holds exactly one of the three, and a
    /// selection holding two of them is a state the panel could never draw.
    /// </para>
    /// </summary>
    public bool Select(EmbyFilterField field, FilterChoice choice)
    {
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(choice);

        var changed = false;

        foreach (var other in field.Choices)
        {
            if (other.OptionId is not { } id || id == choice.OptionId) continue;
            changed |= Toggles.Remove(id);
        }

        if (choice.OptionId is not { } pick) return changed;
        if (Toggles.Contains(pick)) return changed;

        Toggles.Add(pick);
        return true;
    }

    /// <summary>
    /// Which choice of a select field is on, for the panel to seed its dropdown with; the 全部 choice
    /// when none is.
    /// </summary>
    public FilterChoice Choice(EmbyFilterField field)
    {
        ArgumentNullException.ThrowIfNull(field);

        return field.Choices.FirstOrDefault(choice => choice.OptionId is { } id && Toggles.Contains(id))
            ?? field.Choices.First(choice => choice.OptionId is null);
    }

    /// <summary>Whether the one option a switch field carries is on.</summary>
    public bool IsOn(EmbyFilterField field)
    {
        ArgumentNullException.ThrowIfNull(field);

        return field.Choices.Any(choice => choice.OptionId is { } id && Toggles.Contains(id));
    }

    /// <summary>
    /// 某个值列表对应的 id 表（仅类型 / 工作室 / 标签有 id 形态），没有则 null。两份列表按同一
    /// 下标对齐；长度不等或某一项 id 等于名称（旧存档 / 无 id 的值）时视为未解析，发名称键。
    /// </summary>
    private List<string>? IdList(string key) => key switch
    {
        EmbyFilterBy.Keys.Genres => GenreIds,
        EmbyFilterBy.Keys.Studios => StudioIds,
        EmbyFilterBy.Keys.Tags => TagIds,
        _ => null
    };

    private static string? IdKeyOf(string key) => key switch
    {
        EmbyFilterBy.Keys.Genres => EmbyFilterBy.Keys.GenreIds,
        EmbyFilterBy.Keys.Studios => EmbyFilterBy.Keys.StudioIds,
        EmbyFilterBy.Keys.Tags => EmbyFilterBy.Keys.TagIds,
        _ => null
    };

    /// <summary>这一组值是否有可用的 id 形态（逐项对齐且不是名称占位）。</summary>
    public bool HasIds(string key)
    {
        var names = Values(key);
        if (names.Count == 0 || IdList(key) is not { } ids || ids.Count != names.Count) return false;
        for (var i = 0; i < names.Count; i++)
            if (string.IsNullOrWhiteSpace(ids[i]) || string.Equals(ids[i], names[i], StringComparison.Ordinal))
                return false;
        return true;
    }

    /// <summary>
    /// 面板里勾选 / 取消一个带 id 的列表值：<see cref="Values(string)"/> 存显示名，id 表同下标存 id。
    /// 旧存档只有名称时，先把已有名称复制成 id 占位再追加（那一整组继续走名称键，直到
    /// <see cref="Reconcile"/> 用服务器清单把 id 补齐）。返回是否有变化。
    /// </summary>
    public bool SetOption(string key, string id, string name, bool on)
    {
        if (key == EmbyFilterBy.Keys.GenreIds) return SetValue(key, id, on, name);
        if (IdList(key) is not { } ids) return SetValue(key, name, on);

        var names = Values(key);
        if (!on) return RemoveValue(key, name);
        if (names.Contains(name)) return false;

        if (ids.Count != names.Count)
        {
            ids.Clear();
            ids.AddRange(names);
        }
        names.Add(name);
        ids.Add(string.IsNullOrWhiteSpace(id) ? name : id);
        return true;
    }

    /// <summary>从一个值列表里去掉一项（连同对齐的 id / 显示名）。筛选条上的 ✕ 走这里。</summary>
    public bool RemoveValue(string key, string value)
    {
        var names = Values(key);
        var index = names.IndexOf(value);
        if (index < 0) return false;

        if (IdList(key) is { } ids && ids.Count == names.Count) ids.RemoveAt(index);
        names.RemoveAt(index);
        if (key == EmbyFilterBy.Keys.GenreIds) ListGenreNames.Remove(value);
        return true;
    }

    /// <summary>
    /// 用服务器刚返回的 (id, 名称) 清单，把已选但还没有 id 的旧条目换成真正的 id。
    /// 面板每次渲染列表时调用；服务端没再提供的名称保留为占位（继续按名称发送）。
    /// </summary>
    public void Reconcile(string key, IReadOnlyList<FilterValue> options)
    {
        if (IdList(key) is not { } ids) return;

        var names = Values(key);
        if (names.Count == 0)
        {
            ids.Clear();
            return;
        }
        if (HasIds(key)) return;

        var resolved = new List<string>(names.Count);
        foreach (var name in names)
        {
            var option = options.FirstOrDefault(value => string.Equals(value.Name, name, StringComparison.Ordinal));
            resolved.Add(option is null ? name : option.Id);
        }
        ids.Clear();
        ids.AddRange(resolved);
    }

    /// <summary>Turns one value of a dynamic section on or off. Returns whether anything changed.</summary>
    public bool SetValue(string key, string value, bool on, string? label = null)
    {
        var values = Values(key);

        if (!on)
        {
            var removed = values.Remove(value);
            if (key == EmbyFilterBy.Keys.GenreIds) removed |= ListGenreNames.Remove(value);
            return removed;
        }

        var renamed = false;
        if (key == EmbyFilterBy.Keys.GenreIds && !string.IsNullOrWhiteSpace(label)
            && (!ListGenreNames.TryGetValue(value, out var previous) || previous != label))
        {
            ListGenreNames[value] = label!;
            renamed = true;
        }

        if (values.Contains(value)) return renamed;
        values.Add(value);
        return true;
    }

    /// <summary>Empties one dynamic list, including aligned ids / display names kept beside it.</summary>
    public bool ClearValues(string key)
    {
        var values = Values(key);
        var hasIds = IdList(key) is { } ids && ids.Count > 0;
        var hadNames = key == EmbyFilterBy.Keys.GenreIds && ListGenreNames.Count > 0;
        if (values.Count == 0 && !hasIds && !hadNames) return false;
        values.Clear();
        if (IdList(key) is { } pairedIds) pairedIds.Clear();
        if (key == EmbyFilterBy.Keys.GenreIds) ListGenreNames.Clear();
        return true;
    }

    /// <summary>What a stored dynamic value should read as — names for list-page genre GUIDs, else itself.</summary>
    public string DisplayValue(string key, string value) =>
        key == EmbyFilterBy.Keys.GenreIds && ListGenreNames.TryGetValue(value, out var name) && !string.IsNullOrWhiteSpace(name)
            ? name : value;

    public bool Clear()
    {
        // IsBlank rather than IsEmpty, so an id this build does not recognise is also cleared. Otherwise
        // it would be unreachable: not counted, not shown, never removed.
        if (IsBlank) return false;

        Toggles.Clear();
        Genres.Clear();
        GenreIds.Clear();
        ListGenreIds.Clear();
        ListGenreNames.Clear();
        OfficialRatings.Clear();
        Studios.Clear();
        StudioIds.Clear();
        Tags.Clear();
        TagIds.Clear();
        Years.Clear();
        MediaValues.Clear();
        return true;
    }

    /// <summary>A detached copy, so the page can hold one and settings.json another.</summary>
    public ItemFilters Clone() => new()
    {
        Toggles = [.. Toggles],
        Genres = [.. Genres],
        GenreIds = [.. GenreIds],
        ListGenreIds = [.. ListGenreIds],
        ListGenreNames = new(ListGenreNames, StringComparer.Ordinal),
        OfficialRatings = [.. OfficialRatings],
        Studios = [.. Studios],
        StudioIds = [.. StudioIds],
        Tags = [.. Tags],
        TagIds = [.. TagIds],
        Years = [.. Years],
        MediaValues = MediaValues.ToDictionary(pair => pair.Key, pair => new List<string>(pair.Value), StringComparer.Ordinal)
    };

    /// <summary>
    /// Every (key, value) pair this selection contributes, unjoined —
    /// <see cref="ItemQuery.ToParameters"/> groups them by key and joins each with that key's own
    /// delimiter, because several options share a key and one of those keys wants a pipe.
    /// <para>
    /// Toggles come out in catalogue order rather than the order they were ticked, so the same selection
    /// always produces the same query string. An id the catalogue no longer knows is skipped: settings
    /// written by a later build must not become a filter nobody can see or clear.
    /// </para>
    /// </summary>
    public IEnumerable<(string Key, string Value)> Contributions()
    {
        foreach (var option in EmbyFilterBy.All)
            if (Toggles.Contains(option.Id))
                yield return (option.Key, option.Value);

        if (Has("resolution1080")) yield return ("MaxWidth", "2200");
        if (Has("resolution720")) yield return ("MaxWidth", "1799");

        foreach (var list in EmbyFilterBy.Lists)
        {
            var names = Values(list.Key);
            if (names.Count == 0) continue;
            if (IdKeyOf(list.Key) is { } idKey && HasIds(list.Key))
            {
                foreach (var id in IdList(list.Key)!)
                    if (!string.IsNullOrWhiteSpace(id)) yield return (idKey, id);
                continue;
            }
            foreach (var value in names)
                if (!string.IsNullOrWhiteSpace(value))
                    yield return (list.Key, value);
        }
    }

    /// <summary>
    /// What is on, in words: 「未播放、收藏 · 类型：动画、科幻」. For the filter button's tooltip, where the
    /// badge only has room for a number. The optional <paramref name="fields"/> lets Jellyfin describe the
    /// selection with its own panel rather than Emby's.
    /// </summary>
    public string Describe(IReadOnlyList<EmbyFilterField>? fields = null)
    {
        var sections = new List<string>(4);
        var panel = fields ?? EmbyFilterBy.Fields;

        var labels = panel
            .SelectMany(field => field.Choices)
            .Where(choice => choice.OptionId is { } id && Toggles.Contains(id))
            .Select(choice => choice.ChipLabel ?? choice.Label)
            .ToList();

        if (labels.Count > 0) sections.Add(string.Join('、', labels));

        foreach (var field in panel.Where(field => field.Kind == FilterKind.Values && field.ListKey is not null))
        {
            var listKey = field.ListKey!;
            var values = Values(listKey);
            if (values.Count == 0) continue;
            var shown = listKey == EmbyFilterBy.Keys.GenreIds
                ? values.Select(value => DisplayValue(listKey, value))
                : values;
            sections.Add($"{field.Label}：{string.Join('、', shown)}");
        }

        return string.Join("  ·  ", sections);
    }
}
