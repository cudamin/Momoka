using Momoka.Emby;

namespace Momoka.Playback;

/// <summary>
/// 播放页左上角第二行那句文件信息 —— 「文件大小 · 分辨率 · 视频编码 · 音频格式 · 组名」。按
/// <see cref="MediaSource.ToFileInfoLabel"/> 生成与详情页相同的字段。播放页的体积数值与单位连写。
/// <para>
/// 留这一层是为了给「播放页第二行」一个说得出口的名字：集成模式喂给 <c>PlayerViewModel.Subtitle</c>，
/// 独占模式经 <c>momoka-subline</c> 消息推给 uosc 顶栏的副标题（alt title），两处都走这里，改动一处即可
/// 同时改两条管线。空串＝集成模式副标题框收起（见 <c>SubtitleVisibility</c>）。
/// </para>
/// </summary>
public static class PlaybackTitles
{
    /// <summary>播放页左上角第二行的文件信息，与详情页那行同源（<see cref="MediaSource.ToFileInfoLabel"/>）。</summary>
    public static string Subline(MediaSource? source) => source?.ToFileInfoLabel(compactSize: true) ?? "";
}
