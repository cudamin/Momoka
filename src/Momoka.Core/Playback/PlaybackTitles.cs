using Momoka.Emby;

namespace Momoka.Playback;

/// <summary>
/// 播放页的文件信息 —— 「文件大小 · 分辨率 · 视频编码 · 音频格式 · 组名」。按
/// <see cref="MediaSource.ToFileInfoLabel"/> 生成与详情页相同的字段。播放页的体积数值与单位连写。
/// <para>
/// <see cref="Subline"/> 保留完整信息；播放显示使用 <see cref="DisplaySubline"/> 与 <see cref="Group"/>，
/// 电影组名独立放在片名后，其余信息放副行。集成模式绑定属性，独占模式经 <c>momoka-subline</c>
/// 两参数消息推给 uosc，两条管线同源。空串收起对应信息块。
/// </para>
/// </summary>
public static class PlaybackTitles
{
    /// <summary>播放页左上角第二行的文件信息，与详情页那行同源（<see cref="MediaSource.ToFileInfoLabel"/>）。</summary>
    public static string Subline(MediaSource? source) => source?.ToFileInfoLabel(compactSize: true) ?? "";

    /// <summary>电影组名另放片名后方；其余条目维持完整文件信息行。</summary>
    public static string DisplaySubline(MediaSource? source, bool movie) =>
        source?.ToFileInfoLabel(compactSize: true, includeGroup: !movie) ?? "";

    /// <summary>电影片名后方独立显示的组名；非电影及缺失组名均返回空串。</summary>
    public static string Group(MediaSource? source, bool movie) => movie ? ReleaseGroup.FromFileName(source?.Path) : "";
}
