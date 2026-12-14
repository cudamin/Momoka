using Momoka.Mpv;

namespace Momoka.Playback;

/// <summary>新增快捷键的 mpv 命令与窗口无关，两条内置播放管线共用。弹幕与弹窗由驻留视图模型处理。</summary>
public static class AdditionalShortcuts
{
    public static IReadOnlyList<string>? Command(string action) => action switch
    {
        // 只对原有的单命令动作提供参数。多步复位及其他菜单动作必须走完整 Plan。
        "screenshot" or "screenshot-original" or "toggle-subtitle" or "subtitle-next" or "audio-next"
            or "frame-forward" or "frame-backward" or "seek-start" or "revert-seek"
            or "seek-backward-fine" or "seek-forward-fine" or "subtitle-seek-previous" or "subtitle-seek-next"
            or "video-zoom-out" or "video-zoom-in" or "video-pan-left" or "video-pan-right" or "video-pan-up" or "video-pan-down"
            or "subtitle-scale-down" or "subtitle-scale-up" or "subtitle-position-up" or "subtitle-position-down"
            or "subtitle-render-style" or "subtitle-timing-fix" or "subtitle-ass-margins" or "subtitle-srt-margins"
            or "subtitle-pgs-margins" or "subtitle-pgs-gray" or "subtitle-reload" or "toggle-ab-loop" or "toggle-loop"
            => PlayerMenuCatalog.Commands.Single(node => node.Shortcut == action).Commands.Single().ToArray(),
        "subtitle-previous" => ["cycle", "sid", "down"],
        "audio-previous" => ["cycle", "aid", "down"],
        "video-zoom-reset" => ["set", "video-zoom", "0"],
        "show-stats" => ["script-binding", MpvStats.ShowOnceBinding],
        "toggle-stats" => ["script-binding", MpvStats.CycleBinding],
        _ => null,
    };

    /// <summary>
    /// 复用画面菜单的顺序执行、失败回执与播放身份检查。复位是多条独立命令，不能把 input.conf 的分号串传给 libmpv。
    /// </summary>
    public static PlayerMenuNode? Plan(string action, bool managesHdr = false, bool sdrTrack = false)
    {
        if (managesHdr && (action == "hdr-trc" || action == "video-icc" && !sdrTrack)) return null;
        if (managesHdr && action is "hdr-output" or "hdr-sdr")
        {
            var original = PlayerMenuCatalog.Commands.Single(node => node.Shortcut == action);
            return original with
            {
                HostAction = action == "hdr-output" ? "hdr-passthrough" : "hdr-tonemap",
                Commands = [],
                Notice = ""
            };
        }
        // Menu and keyboard share the exact same command, capability and feedback plan.
        if (PlayerMenuCatalog.Commands.FirstOrDefault(node => node.Shortcut == action) is { } menu) return menu;
        IReadOnlyList<IReadOnlyList<string>>? commands = action switch
        {
            "video-pan-reset" => [["set", "video-pan-x", "0"], ["set", "video-pan-y", "0"]],
            "clear-ab-loop" => [["set", "ab-loop-a", "no"], ["set", "ab-loop-b", "no"]],
            _ => Command(action) is { } command ? [command] : null
        };
        if (commands is null) return null;
        var notice = action switch
        {
            "video-zoom-reset" => "画面缩放：${video-zoom}",
            "video-pan-reset" => "画面位置：${video-pan-x} / ${video-pan-y}",
            "clear-ab-loop" => "片段循环：${ab-loop-a} - ${ab-loop-b}",
            _ => ""
        };
        return new(PlayerMenuKind.Command, ShortcutCatalog.Label(action), commands, notice, []);
    }
}
