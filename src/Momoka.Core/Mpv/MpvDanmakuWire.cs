using Momoka.Danmaku;

namespace Momoka.Mpv;

/// <summary>核心 mpv 侧的命令接收边界；桌面壳把当前播放句柄包成它即可，不涉及任何 UI 类型。</summary>
public interface IMpvDanmakuCommandReceiver
{
    Task<bool> CommandAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken = default);

    Task<bool> CommandForActiveFileAsync(long playbackGeneration, long? fileGeneration,
        IReadOnlyList<string> arguments, CancellationToken cancellationToken = default);
}

/// <summary>
/// 无 UI 的 mpv 线协议适配器：把 <see cref="DanmakuCommand"/> 的强类型渲染选项、分片弹幕、窗口形态、
/// 可见性/显示状态、清理/探活与面板/输入指令翻译成既有 mpv 脚本消息和命令参数。
/// </summary>
public sealed class MpvDanmakuWire(IMpvDanmakuCommandReceiver receiver)
{
    public Task<bool> DispatchAsync(DanmakuCommand command, CancellationToken cancellationToken = default) => command switch
    {
        DanmakuCommand.PanelState panel => receiver.CommandForActiveFileAsync(panel.Generation, panel.FileGeneration,
            Translate(panel), cancellationToken),
        DanmakuCommand.ShowText { Target: { } target } text => receiver.CommandForActiveFileAsync(target.Generation,
            target.FileGeneration, Translate(text), cancellationToken),
        _ => receiver.CommandAsync(Translate(command), cancellationToken)
    };

    /// <summary>原生面板状态的线协议白名单序列化。</summary>
    public static string SerializePanelState(DanmakuPanelState state) => MpvDanmaku.SerializePanelState(state);

    /// <summary>原生面板动作的线协议输入校验与解析。</summary>
    public static DanmakuPanelRequest? ParsePanelRequest(string payload) => MpvDanmaku.ParsePanelRequest(payload);

    public static IReadOnlyList<string> Translate(DanmakuCommand command) => command switch
    {
        DanmakuCommand.Ping => ["script-message-to", MpvDanmaku.ScriptName, MpvDanmaku.Ping],
        DanmakuCommand.Clear clear => Script(clear.Serial, clear.Transfer, MpvDanmaku.Clear),
        DanmakuCommand.Begin begin => Script(begin.Serial, begin.Transfer, MpvDanmaku.Begin,
            MpvDanmaku.RenderOptions(begin.Options)),
        DanmakuCommand.Chunk chunk => Script(chunk.Serial, chunk.Transfer, MpvDanmaku.Chunk,
            MpvDanmaku.CommentChunk(chunk.Comments)),
        DanmakuCommand.Commit commit => Script(commit.Serial, commit.Transfer, MpvDanmaku.Commit),
        DanmakuCommand.WindowForm window => ["script-message-to", MpvDanmaku.ScriptName, MpvDanmaku.WindowForm,
            window.Big ? "yes" : "no", window.MonitorHeight.ToString(CultureInfo.InvariantCulture),
            window.Revision.ToString(CultureInfo.InvariantCulture)],
        DanmakuCommand.Visibility visibility => ["script-message", MpvDanmaku.Visibility,
            visibility.Available ? "yes" : "no"],
        DanmakuCommand.Shown shown => ["script-message", MpvDanmaku.Shown, shown.Visible ? "yes" : "no"],
        DanmakuCommand.PanelState panel => ["script-message", MpvDanmaku.PanelState,
            MpvDanmaku.SerializePanelState(panel.State)],
        DanmakuCommand.InputState input => ["script-message", MpvDanmaku.InputState,
            MpvDanmaku.SerializeInputState(input.Visible, input.CanSend, input.Busy, input.Context, input.PreserveDraft)],
        DanmakuCommand.InputResult result => ["script-message", MpvDanmaku.InputResult,
            MpvDanmaku.SerializeInputResult(result.Context, result.RequestId, result.Success, result.Message)],
        DanmakuCommand.ShowText text => ["show-text", text.Message,
            text.DurationMilliseconds.ToString(CultureInfo.InvariantCulture)],
        _ => throw new ArgumentOutOfRangeException(nameof(command), command, null)
    };

    private static string[] Script(long serial, long transfer, string message, string? data = null)
    {
        var arguments = new List<string>(6)
        {
            "script-message-to", MpvDanmaku.ScriptName, message,
            serial.ToString(CultureInfo.InvariantCulture), transfer.ToString(CultureInfo.InvariantCulture)
        };
        if (data is not null) arguments.Add(data);
        return [.. arguments];
    }
}
