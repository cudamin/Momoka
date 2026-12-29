namespace Momoka.Music;

/// <summary>
/// 音乐播放页左栏从封面排到操作键，右栏为歌词。窄窗或短窗收起歌词。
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

    /// <summary>
    /// 窗口里这一段还剩多少高：整窗播放页没有浏览标题栏，页顶与页底各留 20，页头 64、页脚 56
    /// 之外的部分（合计 160）。
    /// </summary>
    public static double StageHeight(double windowHeight) => Math.Max(0, windowHeight - 160);

    public static bool ShowsLyrics(double width, double height) =>
        width >= LyricsWideFloor && height >= LyricsHeightFloor;

    /// <summary>
    /// 沿用双栏 30%、单栏 42% 的宽度与 52% 的高度。曲名、进度和时间按实际高度避让，
    /// 另留两段 22 的间距和 56 的控制排。首次测量前按原来的 210 预留。
    /// </summary>
    public static double CoverSize(double width, double height, double creditsHeight)
    {
        var lyrics = ShowsLyrics(width, height);
        var room = height - Math.Max(210, creditsHeight + 100);
        var available = Math.Min(MaxStageWidth, width - 56) - (lyrics ? Gap(width) + LyricsWidth(width) : 0);
        var wanted = Math.Min(width * (lyrics ? 0.30 : 0.42), height * 0.52);
        return Math.Max(0, Math.Min(Math.Min(available, room), Math.Clamp(wanted, MinCover, MaxCover)));
    }

    public static double LyricsWidth(double width) =>
        Math.Clamp(width * 0.40625, LyricsMinWidth, LyricsMaxWidth);

    public static double Gap(double width) => Math.Clamp(width * 0.05, GapMin, GapMax);
}
