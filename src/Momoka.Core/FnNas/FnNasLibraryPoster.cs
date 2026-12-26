using System.Text.Json.Nodes;

namespace Momoka.FnNas;

/// <summary>
/// 飞牛「编辑库封面」的数据与校验（官方 0.9.8 的 Xhe/Jhe/Yhe/Ghe 弹窗）：<c>mdb/getPoster</c> 返回
/// <c>{poster, posters, poster_type}</c>；<c>poster_type</c> 0＝多张封面墙（posters 去重拼图）、1＝单张封面；
/// 上传图片走 <c>image/temp/upload</c>（<c>image_type=poster</c>）得到 <c>hash_path</c>，再交给 <c>mdb/setPoster</c>。
/// </summary>
public sealed record FnNasLibraryPoster(int PosterType, string Poster, IReadOnlyList<string> Posters)
{
    public const int Multiple = FnNasItemActions.PosterMultiple;
    public const int Single = FnNasItemActions.PosterSingle;

    public static FnNasLibraryPoster Read(JsonObject value) => new(
        Integer(value, "poster_type") == Single ? Single : Multiple,
        Text(value, "poster"),
        Strings(value["posters"]).Distinct(StringComparer.Ordinal).ToList());

    public bool IsSingle => PosterType == Single;

    public string ModeLabel => IsSingle ? "单张封面" : "多张封面墙";

    /// <summary>表上那一行读数：当前模式与现有封面（多张拼图时说明有几张候选）。</summary>
    public string Summary
    {
        get
        {
            if (IsSingle) return Poster.Length > 0 ? $"当前：单张封面 · {Poster}" : "当前：单张封面（还没有上传图片）";
            return Posters.Count > 0
                ? $"当前：多张封面墙 · 库里 {Posters.Count} 张海报候选"
                : "当前：多张封面墙 · 库里没有可拼的海报";
        }
    }

    /// <summary>官方：单张封面模式且没有现成或新上传的图时不能保存（确认键禁用）。</summary>
    public static string? Problem(int posterType, string? poster) =>
        posterType == Single && string.IsNullOrWhiteSpace(poster) ? "单张封面需要先选择一张图片" : null;

    /// <summary>setPoster 的业务错误码：-6 对应官方 NotFoundError（媒体库已被删）；-5/-16 是权限。</summary>
    public static string SaveFailure(int? code, string detail) => code switch
    {
        -6 => "找不到这个媒体库，可能已被删除，请刷新媒体库列表",
        -5 or -16 => "当前飞牛影视账户没有执行此操作的权限",
        _ => detail
    };

    private static string Text(JsonObject value, string key) => value[key] switch
    {
        JsonValue scalar => scalar.ToString(),
        _ => ""
    };

    private static int? Integer(JsonObject value, string key) =>
        value[key] is JsonValue scalar && int.TryParse(scalar.ToString(), out var number) ? number : null;

    private static IEnumerable<string> Strings(JsonNode? node) =>
        node is JsonArray array ? array.Select(item => item?.ToString() ?? "").Where(text => text.Length > 0) : [];
}

/// <summary>库封面上传的本地校验：与官方上传框一致，只收图片且不超过 10 MB。</summary>
public static class FnNasPosterUpload
{
    public const int MaxBytes = 10 * 1024 * 1024;
    public static readonly string[] Extensions = [".jpg", ".jpeg", ".png", ".webp"];

    public static void Validate(byte[] bytes, string filename)
    {
        if (bytes.Length is 0 or > MaxBytes) throw new ArgumentException("请选择 10 MB 以内的图片");
        var extension = Path.GetExtension(filename).ToLowerInvariant();
        if (!Extensions.Contains(extension) || filename.IndexOfAny(['/', '\\']) >= 0 || filename.Any(char.IsControl))
            throw new ArgumentException("只支持 JPG、PNG 或 WebP 图片");
    }
}
