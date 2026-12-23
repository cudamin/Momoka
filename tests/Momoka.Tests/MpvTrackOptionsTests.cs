using Momoka.Configuration;
using Momoka.Mpv;
using Momoka.Playback;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class MpvTrackOptionsTests
{
    internal static void Register()
    {
        var defaults = new PlaybackRequest { MediaUrl = new("https://media.invalid/test.mkv"), Title = "下一集" };
        var chosen = defaults with { AudioId = 2, SubtitleId = 5, AudioLanguage = "jpn,eng", SubtitleLanguage = "zh-Hans,chi" };
        var external = new Uri("https://media.invalid/a,b.srt");

        Case("未指定时起播省略，换集清除旧值", defaults,
            "", "aid=auto|sid=auto|alang=|slang=");
        Case("仅指定语言时保留顺序", defaults with { SubtitleLanguage = "zh-Hant,jpn" },
            "slang=zh-Hant,jpn", "aid=auto|sid=auto|alang=|slang=zh-Hant,jpn");
        Case("只选音轨，字幕交给播放器", defaults with { AudioId = 3 },
            "aid=3", "aid=3|sid=auto|alang=|slang=");
        Case("指定内封时即使有外挂也按编号选择", chosen with { ExternalSubtitles = [external] },
            "aid=2|sid=5|alang=jpn,eng|slang=zh-Hans,chi", "aid=2|sid=5|alang=jpn,eng|slang=zh-Hans,chi");
        Case("明确关闭优先于编号，保留语言偏好", chosen with { SubtitlesDisabled = true },
            "aid=2|sid=no|alang=jpn,eng|slang=zh-Hans,chi", "aid=2|sid=no|alang=jpn,eng|slang=zh-Hans,chi");
        Case("空白语言起播省略，换片原样传递", defaults with { AudioLanguage = " ", SubtitleLanguage = "" },
            "", "aid=auto|sid=auto|alang= |slang=");
        var selected = chosen with { SubtitleId = null, SelectedExternalSubtitle = external, ExternalSubtitles = [external] };
        Case("选中外挂时忽略预测编号并防止后写选项覆盖", selected with { SubtitleId = 5, PlayerOptions = [new("sid", "2")] },
            "aid=2|sid=no|alang=jpn,eng|slang=zh-Hans,chi|sid=2|sid=no", "aid=2|sid=no|alang=jpn,eng|slang=zh-Hans,chi");

        Test("mpv 选轨：内置起播只在选中外挂时于合并脚本之后再次禁用字幕", () =>
        {
            // 模拟 UI 装配项也指定了 sid。独占窗口只应收到合并后的 scripts。
            KeyValuePair<string, string>[] ui = [new("sid", "2"), new("scripts", "uosc")];
            KeyValuePair<string, string>[] scripts = [new("scripts", "uosc;danmaku.lua")];
            Assert.Equal("sid=2|scripts=uosc;danmaku.lua|sid=no", Options(LibMpvBackend.LaunchUiOptions(selected, ui, scripts).Launch));
            Assert.Equal("sid=2|scripts=uosc;danmaku.lua", Options(LibMpvBackend.LaunchUiOptions(chosen, ui, scripts).Launch));
            Assert.Equal("", Options(LibMpvBackend.LaunchUiOptions(chosen with { SubtitlesDisabled = true }, null, []).Launch));
            Assert.Equal("sid=no", Options(LibMpvBackend.LaunchUiOptions(selected, null, []).Launch), "无 UI 的集成起播");
        });

        Test("mpv 选轨：从外挂切到内封可以复用窗口，脚本变更仍需重开", () =>
        {
            var mpv = new MpvSettings { Pipeline = VideoPipelineKind.Standalone };
            var playback = new PlaybackSettings();
            PlaybackLaunchSignature Signature(PlaybackRequest request, string script)
            {
                var ui = LibMpvBackend.LaunchUiOptions(request, [new("osc", "no")], [new("scripts", script)]);
                return LibMpvBackend.Signature(mpv, playback, request, ui.Signature);
            }

            var running = Signature(selected, "uosc");
            Assert.Equal("osc=no|scripts=uosc", Options(running.UiOptions));
            Assert.True(InlineSwitch.SameSignature(running, Signature(chosen, "uosc")));
            Assert.False(InlineSwitch.SameSignature(running, Signature(chosen, "uosc;danmaku.lua")));
        });
    }

    private static void Case(string name, PlaybackRequest request, string startup, string swap) => Test("mpv 选轨：" + name, () =>
    {
        var arguments = MpvArgumentBuilder.Build(request, "fixture");
        var tracks = arguments.Where(arg => arg.Split('=', 2)[0] is "--aid" or "--sid" or "--alang" or "--slang");
        Assert.Equal(startup, string.Join('|', tracks.Select(arg => arg[2..])), "外部起播");

        var perFile = InlineSwitch.PerFile(request);
        Assert.Equal(swap, Options(perFile.Where(pair => pair.Key is "aid" or "sid" or "alang" or "slang")), "同窗换片");
        Assert.Equal("pause", perFile[^1].Key);
    });

    private static string Options(IEnumerable<KeyValuePair<string, string>> options) =>
        string.Join('|', options.Select(pair => $"{pair.Key}={pair.Value}"));
}
