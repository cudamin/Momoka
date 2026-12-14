using Momoka.Emby;
using Momoka.Infrastructure;

namespace Momoka.FnMusic;

/// <summary>The independently deployed /music application, including reverse-proxy mounts.</summary>
public static class FnMusicEndpoint
{
    private static readonly ServerEndpoint Endpoint = new("飞牛音乐", "请填写飞牛音乐服务器地址",
        parsed => ServerEndpoint.Mount(parsed, "music"));

    public static Uri Normalize(string input) => Endpoint.Normalize(input);

    public static bool TryNormalize(string input, out Uri address, out string error) =>
        Endpoint.TryNormalize(input, out address, out error);

    public static Uri Api(Uri mount, string path, params (string Key, string? Value)[] query)
    {
        EmbyHttpRedirect.Validate(mount);
        if (path.StartsWith('/') || path.Contains('\\') || path.Contains('?') || path.Contains('#')
            || Uri.TryCreate(path, UriKind.Absolute, out _) || path.Split('/').Any(part => part is "." or ".."))
            throw new ArgumentException("飞牛音乐接口路径无效", nameof(path));
        return EmbyUrl.Combine(new Uri(mount, "api/v1/"), path, query);
    }
}
