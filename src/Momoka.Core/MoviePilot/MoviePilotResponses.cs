using System.Text.Json.Serialization;

namespace Momoka.MoviePilot;

/// <summary>共享响应字段读取。标识允许数字原文，名称只接受字符串，计数只接受非负 JSON 整数。</summary>
internal static class MoviePilotJson
{
    internal static JsonElement Member(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) ? value : default;

    internal static string? String(JsonElement item, string name) =>
        Member(item, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    internal static string Scalar(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString() ?? "",
        JsonValueKind.Number => value.GetRawText(),
        _ => ""
    };

    internal static bool Count(JsonElement item, string name, out int count)
    {
        count = 0;
        return Member(item, name) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt32(out count) && count >= 0;
    }
}

/// <summary>
/// The body <c>POST api/v1/login/access-token</c> answers with. Only the members this app reads are here;
/// MoviePilot also returns an avatar URL, a numeric level and a permissions map, none of which the settings
/// card shows and none of which anything else needs yet.
/// </summary>
public sealed class MoviePilotSignInResult
{
    [JsonPropertyName("access_token")]
    public string? AccessToken { get; set; }

    [JsonPropertyName("token_type")]
    public string? TokenType { get; set; }

    /// <summary>
    /// Whether this account is the super admin. Not cosmetic: most of the API refuses a non-admin account
    /// with 「SUPERUSER 对应用户不存在、未启用或非超级管理员」, so this is the difference between a
    /// working connection and one that authenticates and then fails everything.
    /// </summary>
    [JsonPropertyName("super_user")]
    public bool SuperUser { get; set; }

    [JsonPropertyName("user_name")]
    public string? UserName { get; set; }

    [JsonPropertyName("user_id")]
    public int UserId { get; set; }
}

/// <summary>
/// What the settings card shows after a successful connection test. Assembled by
/// <see cref="MoviePilotProbe"/> out of three separate calls, because no single endpoint reports all of it.
/// </summary>
public sealed record MoviePilotStatus(
    string Version,
    string HostName,
    string OperatingSystem,
    IReadOnlyList<string> MediaServers,
    IReadOnlyList<string> Downloaders);
