using Momoka.Infrastructure;

namespace Momoka.FnNas;

/// <summary>The media application's origin and /v mount, independent of the fnOS system API.</summary>
public static class FnNasEndpoint
{
    private static readonly ServerEndpoint Endpoint = new("飞牛影视", "请填写飞牛影视服务器地址",
        parsed => ServerEndpoint.Mount(parsed, "v"));

    public static Uri Normalize(string input) => Endpoint.Normalize(input);

    public static bool TryNormalize(string input, out Uri address, out string error) =>
        Endpoint.TryNormalize(input, out address, out error);

    public static string ToDisplayString(Uri apiBase) => apiBase.GetLeftPart(UriPartial.Path).TrimEnd('/');

    public static Uri Api(Uri apiBase, string relativePath) => Endpoint.Api(apiBase, relativePath);

    public static string Segment(string value) => Endpoint.Segment(value);

    internal static void Validate(Uri uri) => Endpoint.Validate(uri);

    internal static bool SameOrigin(Uri first, Uri second) => ServerEndpoint.SameOrigin(first, second);
}
