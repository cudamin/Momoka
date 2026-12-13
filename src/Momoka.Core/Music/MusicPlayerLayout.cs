namespace Momoka.Music;

/// <summary>
/// 音乐播放页使用扣除上下控制区后实测的舞台高度。短窗只缩封面，保留歌名和播放键的空间。
/// </summary>
public static class MusicPlayerLayout
{
    public const double MaxStageWidth = 1120;
    public const double MinCover = 320;
    public const double MaxCover = 480;
    public const double LyricsWideFloor = 860;
    public const double LyricsHeightFloor = 320;
    public const double LyricsMinWidth = 420;
    public const double LyricsMaxWidth = 520;
    public const double GapMin = 48;
    public const double GapMax = 64;

    public static bool ShowsLyrics(double width, double height) =>
        width >= LyricsWideFloor && height >= LyricsHeightFloor;

    public static double CoverSize(double width, double height, double creditsHeight)
    {
        var available = Math.Min(MaxStageWidth, width - 48);
        if (ShowsLyrics(width, height)) available -= Gap(width) + LyricsWidth(width);
        // 16 为封面与曲名间距，另给上下各留 12。
        return Math.Max(0, Math.Min(MaxCover, Math.Min(available, height - creditsHeight - 40)));
    }

    public static double LyricsWidth(double width) =>
        Math.Clamp(width * 0.40625, LyricsMinWidth, LyricsMaxWidth);

    public static double Gap(double width) => Math.Clamp(width * 0.05, GapMin, GapMax);
}
