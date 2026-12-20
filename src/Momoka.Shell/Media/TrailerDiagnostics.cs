using Momoka.Diagnostics;
using Momoka.Emby;
using Windows.Media.Playback;

namespace Momoka.Shell.Media;

internal static class TrailerDiagnostics
{
    internal const string Category = "预告";

    internal static void Failed(string stage, Exception error, EmbyConnection? connection = null)
    {
        var reason = error switch
        {
            EmbyTokenExpiredException => "媒体库登录已过期（HTTP 401）",
            EmbyApiException { StatusCode: { } status } when (int)status is >= 200 and < 300 =>
                $"媒体库响应无法解析（HTTP {(int)status}）",
            EmbyApiException { StatusCode: { } status } => $"媒体库返回 HTTP {(int)status}",
            EmbyUnreachableException => "无法连接媒体库或读取响应",
            EmbyApiException => "媒体库返回无效响应",
            HttpRequestException { StatusCode: { } status } => $"请求返回 HTTP {(int)status}",
            HttpRequestException request => $"网络请求失败（{request.HttpRequestError}）",
            TimeoutException or OperationCanceledException { InnerException: TimeoutException } => "请求等待超时",
            OperationCanceledException => "请求提前终止",
            UnauthorizedAccessException => "访问被拒绝",
            _ => $"{error.GetType().Name}（0x{error.HResult:X8}）"
        };
        var source = connection is { } server ? $"（{server.Capabilities.ProductName}）" : "";
        Log.Warn(Category, $"{stage}失败{source}：{reason}");
    }

    internal static void PlaybackFailed(string entry, MediaPlayerError error, int? hresult)
    {
        var code = hresult is { } value ? $"（0x{value:X8}）" : "";
        Log.Warn(Category, $"{entry}播放本地预告失败：{error}{code}");
    }
}
