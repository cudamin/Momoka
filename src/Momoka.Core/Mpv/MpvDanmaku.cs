using System.Text.Encodings.Web;
using Momoka.Configuration;
using Momoka.Danmaku;

namespace Momoka.Mpv;

/// <summary>内置播放器两条管线共用的独立 OSD 弹幕层，不替换 uosc／stats，不占用 sid。</summary>
public static class MpvDanmaku
{
    public const string ScriptRelativePath = "mpv-ui/scripts/momoka_danmaku.lua";
    public const string ScriptName = "momoka_danmaku";
    public const string Ready = "momoka-danmaku-ready";
    public const string Loaded = "momoka-danmaku-loaded";
    public const string Ping = "momoka-danmaku-ping";
    public const string WindowForm = "momoka-danmaku-window-form";
    public const string Begin = "momoka-danmaku-begin";
    public const string Chunk = "momoka-danmaku-chunk";
    public const string Commit = "momoka-danmaku-commit";
    public const string Clear = "momoka-danmaku-clear";
    public const string Menu = "momoka-danmaku-menu";
    public const string Panel = "momoka-danmaku-panel";
    public const string PanelState = "momoka-danmaku-panel-state";
    public const string InputState = "momoka-danmaku-input-state";
    public const string InputResult = "momoka-danmaku-input-result";
    public const string Send = "momoka-danmaku-send";
    public const string Visibility = "momoka-danmaku-visibility";
    public const string Shown = "momoka-danmaku-shown";
    public const string CadenceActiveProperty = "user-data/momoka-danmaku-cadence-active";
    public const string CadenceBlockedProperty = "user-data/momoka-danmaku-cadence-blocked";
    public const string CadencePendingProperty = "user-data/momoka-danmaku-cadence-pending";

    private static readonly JsonSerializerOptions WireJson = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static string RenderOptions(
        DanmakuSettings settings,
        double delay,
        bool preserveVideoSync = false,
        bool windowFormBig = false,
        int monitorHeight = 0,
        long windowRevision = 0) => RenderOptions(DanmakuRenderOptions.From(
            settings, delay, preserveVideoSync, windowFormBig, monitorHeight, windowRevision));

    /// <summary>核心弹幕会话的强类型渲染选项 → 既有脚本选项 JSON；字段顺序与旧设置重载一致。</summary>
    public static string RenderOptions(DanmakuRenderOptions options) => JsonSerializer.Serialize(new
    {
        show = options.Show,
        opacity = options.Opacity,
        fontSize = options.FontSize,
        speed = options.Speed,
        area = options.Area,
        density = options.Density,
        delay = options.Delay,
        windowFormBig = options.WindowFormBig,
        monitorHeight = options.MonitorHeight,
        windowRevision = options.WindowRevision,
        scaleWithWindow = options.ScaleWithWindow,
        avoidSubtitles = options.AvoidSubtitles,
        preventOverlap = options.PreventOverlap,
        speedSyncPlayback = options.SpeedSyncPlayback,
        preserveVideoSync = options.PreserveVideoSync,
        fontFamily = options.FontFamily,
        bold = options.Bold,
        borderStyle = options.BorderStyle,
        densityMode = options.DensityMode
    }, WireJson);

    /// <summary>
    /// 一批弹幕的传输 JSON。中文按原字符下发，不转成 \\uXXXX；
    /// 载荷只走本机 mpv 命令，不做 HTML 输出，宽松编码在这里不会改变语义。
    /// </summary>
    public static string CommentChunk(IEnumerable<DanmakuComment> comments) => JsonSerializer.Serialize(
        comments.Select(comment => new { time = comment.Time, mode = comment.Mode, color = comment.Color, text = comment.Text }),
        WireJson);

    public sealed record SendRequest(string Context, string RequestId, string Text);

    public sealed record PanelRequest(string Context, string Action, string Key, JsonElement Value,
        int? Source, string Title, string Episode, string Season, string AirDate, string Tmdb,
        string ResultId, int? Index, string MatchMode);

    /// <summary>独占面板只提交白名单动作和有界输入；来源、播放与结果归属由驻留宿主复查。</summary>
    public static PanelRequest? ParsePanelRequest(string payload)
    {
        if (payload.Length > 16384) return null;
        try
        {
            using var document = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 8 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            string? Text(string key, int maximum) => root.TryGetProperty(key, out var value)
                ? value.ValueKind == JsonValueKind.String && value.GetString() is { } text && text.Length <= maximum ? text : null
                : "";
            int? Number(string key) => root.TryGetProperty(key, out var value)
                && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : null;
            var context = Text("context", 32);
            var action = Text("action", 12);
            var key = Text("key", 40);
            var title = Text("title", 120);
            var episode = Text("episode", 6);
            var season = Text("season", 2);
            var airDate = Text("airDate", 10);
            var tmdb = Text("tmdb", 10);
            var resultId = Text("resultId", 32);
            var matchMode = Text("matchMode", 5);
            if (context is not { Length: 32 } || !context.All(char.IsAsciiHexDigit)
                || action is not ("set" or "search" or "cancelSearch" or "load" or "restore" or "close")
                || key is null || title is null || episode is null || season is null || airDate is null
                || tmdb is null || resultId is null || matchMode is null
                || matchMode is not ("" or "title" or "tmdb")) return null;
            var source = Number("source");
            var index = Number("index");
            var setting = root.TryGetProperty("value", out var value) ? value.Clone() : default;
            if (action == "set" && (key.Length == 0
                || setting.ValueKind is not (JsonValueKind.True or JsonValueKind.False or JsonValueKind.Number or JsonValueKind.String)
                || setting.ValueKind == JsonValueKind.String && setting.GetString()!.Length > 4000)) return null;
            if (action == "search" && source is not (0 or 1)) return null;
            if (action == "load" && (index is null or <= 0 || resultId.Length != 32 || !resultId.All(char.IsAsciiHexDigit))) return null;
            return new(context, action, key, setting, source, title, episode, season, airDate, tmdb, resultId, index, matchMode);
        }
        catch (JsonException) { return null; }
    }

    public static SendRequest? ParseSend(string payload)
    {
        var input = ParseSendEnvelope(payload);
        return input is { Text.Length: > 0 and <= 100 } && !input.Text.Any(char.IsControl) ? input : null;
    }

    /// <summary>只核请求归属，非法正文也能带回失败回执以解除独占输入的 pending。</summary>
    public static SendRequest? ParseSendEnvelope(string payload)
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

    public static string ScriptPath(string baseDirectory) => Path.Combine(baseDirectory, ScriptRelativePath.Replace('/', Path.DirectorySeparatorChar));

    public static bool Exists(string baseDirectory) => File.Exists(ScriptPath(baseDirectory));

    public static bool IsReceipt(string value) => value.Length <= 50 && value.Split(':') is { Length: 3 } parts
        && parts.All(part => long.TryParse(part, out var number) && number >= 0);
}
