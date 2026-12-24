namespace Momoka.Emby;

/// <summary>
/// 「识别」那一套：把一个条目对到刮削源的某一条记录上。
/// <para>
/// 摆在 Core 的理由和 <see cref="ItemMenu"/> 一样 —— 这里是「哪几种条目能识别」「表单上的字怎么写」
/// 「什么时候压根不该问服务器」这三件事的<b>唯一</b>说法，而它们错起来屏上都看着正常：给一季摆一条「识别」
/// （服务器的 <c>Items/RemoteSearch</c> 不认 <c>Season</c>，点下去只有 404）、或者一个条件都没填就发一趟
/// 空查询（刮削源回一屏不相干的东西，而用户以为自己填过）。
/// </para>
/// <para>
/// 和网页端同一套协议（Emby 网页端的 <c>components/itemidentifier</c>）：取标识符字段是
/// <c>GET /Items/{Id}/ExternalIdInfos</c>，搜索是 <c>POST /Items/RemoteSearch/{Type}</c>，落地是
/// <c>POST /Items/RemoteSearch/Apply/{Id}</c>，移除识别是 <c>POST /Items/Metadata/Reset</c>。
/// </para>
/// </summary>
public static class ItemIdentify
{
    /// <summary>输入框标签的后缀：「IMDb 标识符」。和网页端 <c>LabelDynamicExternalId</c> 同一句。</summary>
    public const string LabelSuffix = "标识符";

    /// <summary>
    /// 服务器的 <c>Items/RemoteSearch/{Type}</c> 认哪几种。**季和单集不在里头** —— 它们跟着所属的剧一起
    /// 识别，服务器没有「这一集单独对哪一部片子」这回事（官方网页端那三点的菜单里，剧集那一页也没有「识别」）。
    /// 文件夹、播放列表、媒体库同样没有可对上的片子。
    /// <para>
    /// 人物在里头：Emby 的 SDK 有 <c>Items/RemoteSearch/Person</c>，Jellyfin 网页端的人物菜单也把它列进
    /// <c>canIdentify</c>。人物页的「识别」因此和电影、剧走同一条路，不同的只有 Type 那一段是 <c>Person</c>。
    /// </para>
    /// </summary>
    private static readonly HashSet<string> Identifiable = new(StringComparer.OrdinalIgnoreCase)
    {
        EmbyItemType.Movie,
        EmbyItemType.Series,
        EmbyItemType.BoxSet,
        EmbyItemType.Trailer,
        EmbyItemType.MusicVideo,
        EmbyItemType.MusicAlbum,
        EmbyItemType.MusicArtist,
        EmbyItemType.Person
    };

    /// <summary>这个条目能不能识别 —— 「更多」菜单上那条「识别」看不看得到，全看这一位。</summary>
    public static bool Supports(EmbyItem item) => Identifiable.Contains(item.Type);

    /// <summary>
    /// Jellyfin 的 <c>canIdentify</c> 类型表比 Emby 多一个 <c>Book</c>（jellyfin-web v12.4）；别的没有差别。
    /// 列表 DTO 的 <c>Type</c> 为空串等未知值仍按不支持处理。
    /// </summary>
    public static bool Supports(EmbyItem item, bool jellyfin) =>
        Supports(item) || jellyfin && item.Type == EmbyItemType.Book;

    /// <summary>
    /// 能不能移除识别（把服务器上这个条目的元数据整个重置掉）。和 <see cref="Supports"/> 不是同一位：
    /// 重置那条接口（<c>POST /Items/Metadata/Reset</c>）只有 Emby 有，人物也不在其中 —— 批量那一层
    /// （<see cref="ItemBatch.Allowed"/>）一直这么排，单条的「更多」菜单照同一个口径。
    /// <para>
    /// 2026-11-28 用户令：把「移除识别」从那张表里提到「更多」菜单上，范围照网页端 <c>canIdentify</c>
    /// 那一份继续（电影、剧、合集、预告片、音乐、人物），**集和季没有**。
    /// </para>
    /// </summary>
    public static bool SupportsRemoval(EmbyItem item, bool jellyfin) =>
        !jellyfin && item.Type != EmbyItemType.Person && Supports(item);

    /// <summary>
    /// 移除识别之前那一句问话。「更多」菜单上那一条用它（2026-12-05 起识别那张表里不再有这一段）：
    /// 重置会把服务器上这个条目的元数据整个换掉，手改过的片名、简介和分级一起没掉 —— 这件事只有这一处说法，
    /// 换个入口各写一句，迟早一处说轻了。
    /// </summary>
    public static string RemovePrompt(string name) =>
        $"将重置服务器上「{name}」的元数据，之后它不再对上任何一部片子。"
        + "手改过的片名、简介和分级会一起没掉，此操作无法撤销。";


    /// <summary>一家刮削源的标识符输入框该写什么字。</summary>
    public static string FieldLabel(string providerName) => $"{providerName} {LabelSuffix}";

    /// <summary>
    /// 表单上固定摆出的那三家（网页端那张表对影视条目就是这三家，2026-12-05 用户令「补全缺少的输入框」）：
    /// 键、显示名、官网。服务器的 <c>Items/{Id}/ExternalIdInfos</c> 有时答空（插件没装、旧版本，或那一趟按
    /// <c>IsSupportedAsIdentifier</c> 过滤掉全部），那时表单上就只剩标题和年份两格，和网页端对不上。
    /// </summary>
    public static readonly ExternalIdInfo[] StandardProviders =
    [
        new() { Key = "Imdb", Name = "IMDb", Website = "https://www.imdb.com" },
        new() { Key = "Tmdb", Name = "TheMovieDb", Website = "https://www.themoviedb.org" },
        new() { Key = "Tvdb", Name = "TheTVDB", Website = "https://www.thetvdb.com" }
    ];

    /// <summary>
    /// 表单上该摆哪几家：先按网页端的次序摆那三家；服务器答了同一家就用它的名字和官网（它没给官网就还用
    /// 我们的）；服务器多答的那几家（豆瓣之类）按它自己的次序接在后面。服务器答空也照样有三格。
    /// </summary>
    public static List<ExternalIdInfo> Fields(IEnumerable<ExternalIdInfo>? fromServer)
    {
        var server = fromServer?.Where(info => info.Key.Length > 0).ToList() ?? [];
        var fields = new List<ExternalIdInfo>();
        foreach (var standard in StandardProviders)
        {
            var known = server.FirstOrDefault(info => Same(info.Key, standard.Key));
            fields.Add(known is null ? standard : new ExternalIdInfo
            {
                Key = standard.Key,
                Name = known.Name.Length > 0 ? known.Name : standard.Name,
                Website = known.Website is { Length: > 0 } ? known.Website : standard.Website
            });
        }
        foreach (var info in server)
            if (!fields.Any(field => Same(field.Key, info.Key))) fields.Add(info);
        return fields;

        static bool Same(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 表单上一个条件都没填就别问。网页端在这里只提示一句、不发请求，这里照办：空查询打过去，刮削源答的是
    /// 「随便什么」，而那不是用户要找的东西 —— 一趟请求换一屏噪声。
    /// </summary>
    public static bool HasCriteria(string? name, IEnumerable<string?> ids) =>
        !string.IsNullOrWhiteSpace(name) || ids.Any(id => !string.IsNullOrWhiteSpace(id));

    /// <summary>
    /// 年份那一格：只认得出整数的才算填了。用户在年份里写「2026年」时当作没填 —— 这一位是交给刮削源做筛选的
    /// 数字，递一句它解析不了的话过去，换来的是一趟没有结果的请求。
    /// </summary>
    public static int? Year(string? text) =>
        int.TryParse(text?.Trim(), out var year) && year > 0 ? year : null;

    /// <summary>
    /// 按表单拼出搜索体。名字和年份留空就不发那一位（服务器自己区分「没填」和「填了空字符串」），
    /// 标识符留空的那几家同样不发。
    /// </summary>
    public static RemoteSearchQuery SearchQuery(
        EmbyItem item,
        string? name,
        string? year,
        IReadOnlyList<(string Key, string Value)> ids)
    {
        var info = new RemoteSearchInfo
        {
            Name = string.IsNullOrWhiteSpace(name) ? null : name.Trim(),
            Year = Year(year)
        };

        foreach (var (key, value) in ids)
        {
            if (key.Length == 0 || string.IsNullOrWhiteSpace(value)) continue;
            info.ProviderIds[key] = value.Trim();
        }

        return new RemoteSearchQuery { ItemId = item.Id, SearchInfo = info };
    }
}

/// <summary>
/// 搜索体（<c>POST /Items/RemoteSearch/{Type}</c>）。形状照服务器的 <c>*InfoRemoteSearchQuery</c>：
/// 一条 <c>SearchInfo</c>，加要在哪个条目上找。
/// </summary>
public sealed class RemoteSearchQuery
{
    public RemoteSearchInfo SearchInfo { get; set; } = new();

    /// <summary>要在哪个条目上找。带上它，服务器会优先用这个条目所属媒体库的刮削源设置。</summary>
    public string? ItemId { get; set; }
}

/// <summary>搜索条件：标题、年份、各家刮削源的标识符。</summary>
public sealed class RemoteSearchInfo
{
    public string? Name { get; set; }

    public int? Year { get; set; }

    /// <summary>键是 <see cref="ExternalIdInfo.Key"/>（<c>Imdb</c> / <c>Tmdb</c> / <c>Tvdb</c>…）。</summary>
    public Dictionary<string, string> ProviderIds { get; set; } = [];
}
