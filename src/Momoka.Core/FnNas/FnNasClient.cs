using System.Text.Json.Nodes;
using Momoka.Media;

namespace Momoka.FnNas;

public sealed record FnNasConnection(Uri ApiBase, string AccessToken)
{
    /// <summary>Management scopes reject a delayed request after switching accounts or servers.</summary>
    public Func<bool>? IsCurrent { get; init; }
    public void ThrowIfNotCurrent()
    {
        if (IsCurrent?.Invoke() == false) throw new OperationCanceledException("飞牛影视操作所属的身份已改变");
    }
    public override string ToString() => $"飞牛影视连接 {FnNasEndpoint.ToDisplayString(ApiBase)}";
}

/// <summary>
/// Paths and field names verified against the official 0.9.8 frontend / mediasrv 0.8.43.
/// JsonObject preserves version-specific fields; the transport is the sole HTTP boundary.
/// </summary>
public sealed partial class FnNasClient(FnNasHttp http)
{
    public Task<JsonObject> GetVersionAsync(Uri apiBase, CancellationToken ct = default) =>
        ObjectAsync(new(apiBase, ""), HttpMethod.Get, "api/v1/sys/version", null, ct);

    public Task<JsonObject> GetConfigurationAsync(Uri apiBase, CancellationToken ct = default) =>
        ObjectAsync(new(apiBase, ""), HttpMethod.Get, "api/v1/sys/config", null, ct);

    public async Task<string> LoginAsync(Uri apiBase, string username, string password, CancellationToken ct = default)
    {
        var data = await ObjectAsync(new(apiBase, ""), HttpMethod.Post, "api/v2/user/loginByPassword",
            new JsonObject { ["username"] = username.Trim(), ["password"] = FnNasSigner.HashPassword(password), ["app_name"] = "trimemedia-web" }, ct)
            .ConfigureAwait(false);
        var token = data["token"]?.GetValue<string>();
        if (string.IsNullOrEmpty(token) || token.Any(char.IsControl))
            throw new FnNasApiException("飞牛影视登录响应缺少有效凭据");
        return token;
    }

    public Task<JsonObject> GetUserAsync(FnNasConnection c, CancellationToken ct = default) =>
        ObjectAsync(c, HttpMethod.Get, "api/v1/user/info", null, ct);

    /// <summary>
    /// 播放偏好页只改首选字幕语言与首选音频语言；正文就这两格，空串表示「任意语言」。
    /// 官方前端在每次下拉变更后立即提交，这里由页面合并成一次保存。
    /// </summary>
    public Task UpdateUserInfoAsync(FnNasConnection c, JsonObject draft, CancellationToken ct = default) =>
        ActionAsync(c, HttpMethod.Post, "api/v1/user/info", draft.DeepClone(), ct);

    /// <summary>
    /// 修改当前影视账号的密码。官方 0.9.8 的帐号页走 v2 并传 SHA-256；成功时 data 是新令牌，
    /// 帐号页拿它替换内存里的令牌，所以这里把它交回调用者。
    /// </summary>
    public async Task<string?> ChangePasswordAsync(FnNasConnection c, string newPassword, CancellationToken ct = default)
    {
        var data = await SendAsync(c, HttpMethod.Post, "api/v2/user/passwd",
            new JsonObject { ["password"] = FnNasSigner.HashPassword(newPassword) }, ct).ConfigureAwait(false);
        if (data is not JsonValue value || !value.TryGetValue<string>(out var token) || token.Length == 0) return null;
        if (token.Any(char.IsControl)) throw new FnNasApiException("飞牛影视密码修改响应缺少有效凭据");
        return token;
    }

    public Task LogoutAsync(FnNasConnection c, CancellationToken ct = default) =>
        ActionAsync(c, HttpMethod.Post, "api/v1/user/logout", null, ct);

    public Task<IReadOnlyList<JsonObject>> GetLibrariesAsync(FnNasConnection c, CancellationToken ct = default) =>
        ListAsync(c, HttpMethod.Get, "api/v1/mediadb/list", null, ct);

    public Task<JsonObject> GetLibrarySummaryAsync(FnNasConnection c, CancellationToken ct = default) =>
        ObjectAsync(c, HttpMethod.Get, "api/v1/mediadb/sum", null, ct);

    /// <summary>
    /// 筛选面板的可选标签。库根用 <paramref name="ancestorGuid"/>，文件夹下钻用
    /// <paramref name="parentGuid"/>；<paramref name="type"/> 是官方页面对应行的取值
    /// （「其他」库问 <c>Directory,Video</c>，All 与文件夹页省略）。
    /// </summary>
    public Task<JsonObject> GetFilterTagsAsync(FnNasConnection c, string? ancestorGuid, string? parentGuid, string? type,
        bool favorites, CancellationToken ct = default)
    {
        var query = "api/v1/tag/list";
        var parameters = new List<string>();
        if (!string.IsNullOrWhiteSpace(parentGuid))
            parameters.Add("parent_guid=" + Uri.EscapeDataString(parentGuid));
        else if (!string.IsNullOrWhiteSpace(ancestorGuid))
            parameters.Add("ancestor_guid=" + Uri.EscapeDataString(ancestorGuid));
        parameters.Add("is_favorite=" + (favorites ? "1" : "0"));
        if (!string.IsNullOrWhiteSpace(type)) parameters.Add("type=" + Uri.EscapeDataString(type));
        query += "?" + string.Join('&', parameters);
        return ObjectAsync(c, HttpMethod.Get, query, null, ct);
    }

    public Task<IReadOnlyList<JsonObject>> GetGenreTagsAsync(FnNasConnection c, string language, CancellationToken ct = default) =>
        ListAsync(c, HttpMethod.Get, "api/v1/tag/genres?lan=" + Uri.EscapeDataString(language), null, ct);

    public Task<IReadOnlyList<JsonObject>> GetCountryTagsAsync(FnNasConnection c, string language, CancellationToken ct = default) =>
        ListAsync(c, HttpMethod.Get, "api/v1/tag/iso3166?lan=" + Uri.EscapeDataString(language), null, ct);

    public Task<IReadOnlyList<JsonObject>> GetContinueWatchingAsync(FnNasConnection c, CancellationToken ct = default) =>
        ListAsync(c, HttpMethod.Get, "api/v1/play/list", null, ct);

    public Task<JsonObject> GetItemsAsync(FnNasConnection c, JsonObject query, CancellationToken ct = default) =>
        ObjectAsync(c, HttpMethod.Post, "api/v1/item/list", query, ct);

    public Task<JsonObject> GetFavoritesAsync(FnNasConnection c, JsonObject query, CancellationToken ct = default) =>
        ObjectAsync(c, HttpMethod.Post, "api/v1/favorite/list", query, ct);

    public Task<IReadOnlyList<JsonObject>> SearchAsync(FnNasConnection c, string query, CancellationToken ct = default) =>
        ListAsync(c, HttpMethod.Get, "api/v1/search/list?q=" + Uri.EscapeDataString(query), null, ct);

    public Task<JsonObject> GetItemAsync(FnNasConnection c, string guid, CancellationToken ct = default) =>
        ObjectAsync(c, HttpMethod.Get, "api/v1/item/" + FnNasEndpoint.Segment(guid), null, ct);

    public Task<JsonObject> GetPeopleAsync(FnNasConnection c, string guid, int page, CancellationToken ct = default) =>
        ObjectAsync(c, HttpMethod.Post, "api/v1/person/list/" + FnNasEndpoint.Segment(guid),
            new JsonObject { ["page"] = page, ["page_size"] = 200 }, ct);

    public Task<JsonObject> GetPersonItemsAsync(FnNasConnection c, string guid, string job, int page, CancellationToken ct = default) =>
        ObjectAsync(c, HttpMethod.Post, "api/v1/person/item/list", new JsonObject
        {
            ["person_guid"] = guid,
            ["job"] = job,
            ["page"] = page,
            ["page_size"] = 200,
            ["sort_column"] = "update_time",
            ["sort_type"] = "desc"
        }, ct);

    /// <summary>一个条目背后的文件，也就是「管理版本」表上的各行。</summary>
    public Task<IReadOnlyList<JsonObject>> GetItemFilesAsync(FnNasConnection c, string guid, CancellationToken ct = default) =>
        ListAsync(c, HttpMethod.Get, "api/v1/media/itemfile/" + FnNasEndpoint.Segment(guid), null, ct);

    /// <summary>编辑元数据表的当前值，官方前端叫 <c>getEditDetail</c>；保存要整份交回。</summary>
    public Task<JsonObject> GetItemEditDetailAsync(FnNasConnection c, string guid, CancellationToken ct = default) =>
        ObjectAsync(c, HttpMethod.Post, "api/v1/item/getEditDetail",
            new JsonObject { ["item_guid"] = guid }, ct);

    public Task SaveItemEditDetailAsync(FnNasConnection c, JsonObject detail, CancellationToken ct = default) =>
        ActionAsync(c, HttpMethod.Post, "api/v1/item/saveEditDetail", detail, ct);

    public Task RefreshItemAsync(FnNasConnection c, JsonObject body, CancellationToken ct = default) =>
        ActionAsync(c, HttpMethod.Post, "api/v1/item/refresh", body, ct);

    /// <summary>媒体库刷新元数据：官方 mdb/refresh；库卡只带 mdb_guid，弹窗另带 refresh_mode。</summary>
    public Task RefreshLibraryAsync(FnNasConnection c, JsonObject body, CancellationToken ct = default) =>
        ActionAsync(c, HttpMethod.Post, "api/v1/mdb/refresh", body, ct);

    /// <summary>库封面的当前值（POST mdb/getPoster，官方 0.9.8 SDK 端点表）。</summary>
    public Task<JsonObject> GetLibraryPosterAsync(FnNasConnection c, string guid, CancellationToken ct = default) =>
        ObjectAsync(c, HttpMethod.Post, "api/v1/mdb/getPoster", FnNasItemActions.LibraryPoster(guid), ct);

    public Task SetLibraryPosterAsync(FnNasConnection c, JsonObject body, CancellationToken ct = default) =>
        ActionAsync(c, HttpMethod.Post, "api/v1/mdb/setPoster", body, ct);

    /// <summary>
    /// 上传库封面图片（官方 <c>POST image/temp/upload</c>，multipart 字段 <c>file</c> + <c>image_type=poster</c>），
    /// 返回响应里的 <c>hash_path</c>，随后交给 <c>mdb/setPoster</c>。
    /// </summary>
    public async Task<string> UploadLibraryPosterAsync(FnNasConnection c, byte[] bytes, string filename, CancellationToken ct = default)
    {
        FnNasPosterUpload.Validate(bytes, filename);
        c.ThrowIfNotCurrent();
        ct.ThrowIfCancellationRequested();
        var data = await http.UploadAsync(FnNasEndpoint.Api(c.ApiBase, "api/v1/image/temp/upload"), bytes, filename, c.AccessToken, ct,
            new Dictionary<string, string> { ["image_type"] = "poster" }).ConfigureAwait(false);
        if (data?["hash_path"] is not JsonValue hash || !hash.TryGetValue<string>(out var value) || string.IsNullOrWhiteSpace(value))
            throw new FnNasApiException("飞牛影视上传响应缺少图片标识");
        return value;
    }


    public Task<IReadOnlyList<JsonObject>> SearchScrapAsync(FnNasConnection c, JsonObject body, CancellationToken ct = default) =>
        ListAsync(c, HttpMethod.Post, "api/v1/scrap/search", body, ct);

    public Task RescrapAsync(FnNasConnection c, JsonObject body, CancellationToken ct = default) =>
        ActionAsync(c, HttpMethod.Post, "api/v1/scrap/rescrap", body, ct);

    /// <summary>「管理剧集」批量改季/集号（官方 0.9.8 <c>scrap/rescrap/batch</c>）。</summary>
    public Task BatchRescrapAsync(FnNasConnection c, JsonObject body, CancellationToken ct = default) =>
        ActionAsync(c, HttpMethod.Post, "api/v1/scrap/rescrap/batch", body, ct);

    /// <summary>解除匹配：<paramref name="mediaGuids"/> 为空表示整条解除，非空点名文件（文件视图）。</summary>
    public Task UnscrapAsync(FnNasConnection c, string guid, CancellationToken ct = default) =>
        ActionAsync(c, HttpMethod.Delete, "api/v1/scrap/" + FnNasEndpoint.Segment(guid), FnNasItemActions.Unscrap([]), ct);

    public Task UnscrapAsync(FnNasConnection c, string guid, IEnumerable<string> mediaGuids, CancellationToken ct = default) =>
        ActionAsync(c, HttpMethod.Delete, "api/v1/scrap/" + FnNasEndpoint.Segment(guid), FnNasItemActions.Unscrap(mediaGuids), ct);

    /// <summary>删除条目或它的某个版本；<paramref name="body"/> 由 <see cref="FnNasItemActions.Delete"/> 拼。</summary>
    public Task DeleteItemAsync(FnNasConnection c, string guid, JsonObject body, CancellationToken ct = default) =>
        ActionAsync(c, HttpMethod.Delete, "api/v1/item/" + FnNasEndpoint.Segment(guid), body, ct);

    /// <summary>「管理剧集」批量删除（官方 0.9.8 <c>DELETE item/media/batch</c>）。</summary>
    public Task BatchDeleteMediaAsync(FnNasConnection c, JsonObject body, CancellationToken ct = default) =>
        ActionAsync(c, HttpMethod.Delete, "api/v1/item/media/batch", body, ct);

    /// <summary>人物刷新元数据（官方 0.9.8 <c>POST person/refresh</c>）。</summary>
    public Task RefreshPersonAsync(FnNasConnection c, JsonObject body, CancellationToken ct = default) =>
        ActionAsync(c, HttpMethod.Post, "api/v1/person/refresh", body, ct);

    /// <summary>人物编辑元数据表单的当前值（官方 0.9.8 <c>POST person/getEditDetail</c>）。</summary>
    public Task<JsonObject> GetPersonEditDetailAsync(FnNasConnection c, string guid, CancellationToken ct = default) =>
        ObjectAsync(c, HttpMethod.Post, "api/v1/person/getEditDetail", FnNasItemActions.PersonEditDetail(guid), ct);

    /// <summary>保存人物编辑表单：整份交回，未改字段原样带回（官方 <c>POST person/saveEditDetail</c>）。</summary>
    public Task SavePersonEditDetailAsync(FnNasConnection c, JsonObject detail, CancellationToken ct = default) =>
        ActionAsync(c, HttpMethod.Post, "api/v1/person/saveEditDetail", detail, ct);

    public Task<IReadOnlyList<JsonObject>> GetSeasonsAsync(FnNasConnection c, string tvGuid, CancellationToken ct = default) =>
        ListAsync(c, HttpMethod.Get, "api/v1/season/list/" + FnNasEndpoint.Segment(tvGuid), null, ct);

    public Task<IReadOnlyList<JsonObject>> GetEpisodesAsync(FnNasConnection c, string seasonGuid, CancellationToken ct = default) =>
        ListAsync(c, HttpMethod.Get, "api/v1/episode/list/" + FnNasEndpoint.Segment(seasonGuid), null, ct);

    public Task<byte[]> GetImageAsync(FnNasConnection c, string imagePath, int? width = null, CancellationToken ct = default)
    {
        var segments = imagePath.TrimStart('/').Split('/');
        var path = string.Join('/', segments.Select(FnNasEndpoint.Segment));
        var query = width is > 0 ? "?w=" + Math.Clamp(width.Value, 1, 4096) : "";
        return http.GetBytesAsync(FnNasEndpoint.Api(c.ApiBase, "api/v1/sys/img/" + path + query), c.AccessToken, ct);
    }

    public Task<JsonObject> GetPlayInfoAsync(FnNasConnection c, string itemGuid, CancellationToken ct = default) =>
        ObjectAsync(c, HttpMethod.Post, "api/v1/play/info", new JsonObject { ["item_guid"] = itemGuid }, ct);

    /// <summary>The frontend passes the item's GUID, not the selected media file GUID.</summary>
    public Task<JsonObject> GetStreamsAsync(FnNasConnection c, string itemGuid, CancellationToken ct = default) =>
        ObjectAsync(c, HttpMethod.Get, "api/v1/stream/list/" + FnNasEndpoint.Segment(itemGuid), null, ct);

    public Task ReportPlaybackAsync(FnNasConnection c, JsonObject record, CancellationToken ct = default) =>
        ActionAsync(c, HttpMethod.Post, "api/v1/play/record", record, ct);

    public Task RemoveContinueWatchingAsync(FnNasConnection c, string itemGuid, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(itemGuid);
        return ActionAsync(c, HttpMethod.Delete, "api/v1/play/record", new JsonObject { ["item_guid"] = itemGuid }, ct);
    }

    public Task SetFavoriteAsync(FnNasConnection c, string itemGuid, bool favorite, CancellationToken ct = default) =>
        ActionAsync(c, favorite ? HttpMethod.Put : HttpMethod.Delete, "api/v1/item/favorite", new JsonObject { ["item_guid"] = itemGuid }, ct);

    public Task SetWatchedAsync(FnNasConnection c, string itemGuid, bool watched, CancellationToken ct = default) =>
        ActionAsync(c, watched ? HttpMethod.Post : HttpMethod.Delete, "api/v1/item/watched", new JsonObject { ["item_guid"] = itemGuid }, ct);

    public Uri GetMediaUrl(FnNasConnection c, string mediaGuid) =>
        FnNasEndpoint.Api(c.ApiBase, "api/v1/media/range/" + FnNasEndpoint.Segment(mediaGuid));

    public IReadOnlyList<KeyValuePair<string, string>> GetMediaHeaders(FnNasConnection c)
    {
        if (string.IsNullOrEmpty(c.AccessToken) || c.AccessToken.Any(char.IsControl))
            throw new FnNasApiException("飞牛影视登录凭据无效");
        return [new("Authorization", c.AccessToken)];
    }

    private Task<JsonNode?> SendAsync(FnNasConnection c, HttpMethod method, string path, JsonNode? body, CancellationToken ct)
    {
        c.ThrowIfNotCurrent();
        ct.ThrowIfCancellationRequested();
        return http.SendAsync(method, FnNasEndpoint.Api(c.ApiBase, path), body, c.AccessToken, ct);
    }

    private async Task<JsonObject> ObjectAsync(FnNasConnection c, HttpMethod method, string path, JsonNode? body, CancellationToken ct) =>
        await SendAsync(c, method, path, body, ct).ConfigureAwait(false) as JsonObject ??
        throw new FnNasApiException("飞牛影视响应中的数据格式不正确");

    private async Task<IReadOnlyList<JsonObject>> ListAsync(FnNasConnection c, HttpMethod method, string path, JsonNode? body, CancellationToken ct)
    {
        var data = await SendAsync(c, method, path, body, ct).ConfigureAwait(false);
        if (data is null) return [];
        if (data is not JsonArray array || array.Any(item => item is not JsonObject))
            throw new FnNasApiException("飞牛影视响应中的列表格式不正确");
        return array.Cast<JsonObject>().ToArray();
    }

    private async Task ActionAsync(FnNasConnection c, HttpMethod method, string path, JsonNode? body, CancellationToken ct) =>
        _ = await SendAsync(c, method, path, body, ct).ConfigureAwait(false);
}
