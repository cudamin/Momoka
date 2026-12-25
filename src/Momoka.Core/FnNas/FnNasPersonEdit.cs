using System.Text.Json.Nodes;

namespace Momoka.FnNas;

/// <summary>
/// 飞牛人物「编辑元数据」表单（官方 0.9.8 <c>ZW/QW/rG/yW</c>）。
/// <para>
/// 官方 <c>person/getEditDetail</c> 交回的是带锁位的整份对象（<c>guid/is_official/name/name_locked/
/// biography/biography_locked/profile_path/profile_path_locked</c>），保存时 <c>person/saveEditDetail</c>
/// 要的也是整份。这里只改名称、简介、是否官方三格；锁位与头像路径原样带回，锁住的格子也照样保留服务端值。
/// </para>
/// </summary>
public sealed record FnNasPersonEdit(
    string Name,
    string Biography,
    bool IsOfficial,
    bool NameLocked,
    bool BiographyLocked,
    bool ProfilePathLocked)
{
    public const int NameMaxLength = 2000;
    public const int BiographyMaxLength = 5000;

    public static FnNasPersonEdit Read(JsonObject detail) => new(
        Text(detail, "name"),
        Text(detail, "biography"),
        Flag(detail, "is_official"),
        Flag(detail, "name_locked"),
        Flag(detail, "biography_locked"),
        Flag(detail, "profile_path_locked"));

    public string? Problem
    {
        get
        {
            var name = Name.Trim();
            if (name.Length == 0) return "名称不能为空";
            if (name.Length > NameMaxLength) return $"名称不能超过 {NameMaxLength} 个字符";
            if (Biography.Trim().Length > BiographyMaxLength) return $"简介不能超过 {BiographyMaxLength} 个字符";
            return null;
        }
    }

    /// <summary>把改动写回服务器交来的整份对象；一个键都没动时返回 false。</summary>
    public bool ApplyTo(JsonObject detail)
    {
        if (Problem is not null) throw new InvalidOperationException($"表单还有问题：{Problem}");

        var changed = false;
        if (!NameLocked) changed |= Set(detail, "name", JsonValue.Create(Name.Trim()));
        if (!BiographyLocked)
        {
            var biography = Biography.Trim();
            changed |= Set(detail, "biography", JsonValue.Create(biography));
        }
        changed |= Set(detail, "is_official", JsonValue.Create(IsOfficial));
        return changed;
    }

    private static bool Set(JsonObject detail, string key, JsonNode? value)
    {
        var before = detail[key];
        if (before is null && value is null) return false;
        if (before is not null && value is not null && before.ToJsonString() == value.ToJsonString()) return false;
        detail[key] = value;
        return true;
    }

    private static string Text(JsonObject detail, string key) => detail[key] is JsonValue value
        && value.TryGetValue<string>(out var text) ? text : "";

    private static bool Flag(JsonObject detail, string key) => detail[key] switch
    {
        JsonValue value when value.TryGetValue<bool>(out var flag) => flag,
        JsonValue value when value.TryGetValue<int>(out var number) => number != 0,
        _ => false
    };
}
