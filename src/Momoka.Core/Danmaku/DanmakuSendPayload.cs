namespace Momoka.Danmaku;

/// <summary>原生输入栏发来的弹幕发送信封：携带请求归属与正文，正文合法性由会话与客户端复核。</summary>
public sealed record DanmakuSendRequest(string Context, string RequestId, string Text);

public static class DanmakuSendPayload
{
    public static DanmakuSendRequest? Parse(string payload)
    {
        var input = ParseEnvelope(payload);
        return input is { Text.Length: > 0 and <= DandanPlayClient.MaximumCommentLength }
            && !input.Text.Any(char.IsControl) ? input : null;
    }

    /// <summary>只核请求归属，非法正文也能带回失败回执以解除独占输入的 pending。</summary>
    public static DanmakuSendRequest? ParseEnvelope(string payload)
    {
        if (payload.Length > 2048) return null;
        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            string? Read(string key) => root.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            var context = Read("context");
            var request = Read("requestId");
            var text = Read("text");
            if (context is not { Length: 32 } || !context.All(char.IsAsciiHexDigit)
                || request is not { Length: > 0 and <= 80 } || request.Any(char.IsControl)) return null;
            return new(context, request, text ?? "");
        }
        catch (JsonException) { return null; }
    }
}
