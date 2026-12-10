namespace Momoka.Emby;

public sealed partial class EmbyClient
{
    /// <summary>
    /// 网页端右缘那一列的首字：Emby 的 <c>/Items/Prefixes</c>，只回「首字」不回条目。
    /// <para>
    /// 2026-12-10 在本机 4.10.1.0 上实测：电影库（<c>ParentId=6</c>、<c>Recursive=true</c>、
    /// <c>IncludeItemTypes=Movie</c>）回 <c>阿、奥、八、痴、非…F、V</c>，与网页端 alphaPicker 的
    /// 那一列逐字一致，顺序就是这一页的排序顺序。不带 <c>IncludeItemTypes</c> 问会答出另一批
    /// 首字（少了「痴」多了「精」），所以作用域必须照抄这一页的查询，不能只带 <c>ParentId</c>。
    /// </para>
    /// <para>
    /// 前缀列表要的是整库，所以 <c>StartIndex</c>／<c>Limit</c> 这两个「哪一页」的参数不作数：
    /// 拿这一页的窗口去问只会得到半列。字段同理 —— 这一趟只要名字。
    /// </para>
    /// </summary>
    public async Task<List<string>> GetAlphaPrefixesAsync(ItemQuery scope, CancellationToken cancellationToken)
    {
        // 飞牛、Plex、音乐库各有自己的查询语言；Jellyfin 没有这个端点（10.10 的 Items 只有 Filters），
        // 它们都退回字母条的默认 A–Z。
        if (Connection.IsJellyfin || Connection.IsPlex || Connection.IsFnNas || Connection.IsFnMusic) return [];

        var parameters = new List<(string Key, string? Value)>
        {
            ("UserId", Connection.UserId),
            ("EnableImages", "false"),
            ("EnableUserData", "false")
        };
        // 网页端 modules/tabbedview/listcontroller.js 的 getPrefixes 就是这么做的：把这一页查询里
        // 与「哪一页、排哪边、要哪些字段、筛了哪个字」有关的参数全部抹掉（SortBy、StartIndex、Limit、
        // Fields、NameStartsWithOrGreater、NameStartsWith、NameLessThan 都在内），只留作用域与筛选。
        // 分组顺序由服务器自己给。点 阿 之后仍要看到整列首字，靠的就是这里不把它发出去。
        parameters.AddRange(scope.ToParameters().Where(pair => pair.Key
            is not ("SortBy" or "SortOrder" or "StartIndex" or "Limit" or "Fields"
                or "NameStartsWithOrGreater" or "NameStartsWith" or "NameLessThan")));

        var prefixes = await http
            .GetJsonAsync<List<EmbyPrefix>>(Url("Items/Prefixes", [.. parameters]), Context, cancellationToken)
            .ConfigureAwait(false);

        return [.. prefixes
            .Select(prefix => prefix.Name?.Trim() ?? "")
            .Where(name => name.Length > 0)
            .Distinct(StringComparer.Ordinal)];
    }
}

/// <summary>一条前缀：<c>{ "Name": "阿" }</c>。服务器还带一个 Id，这一列用不上。</summary>
internal sealed class EmbyPrefix
{
    public string? Name { get; set; }
}
