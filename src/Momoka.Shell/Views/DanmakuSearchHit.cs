using Momoka.Danmaku;

namespace Momoka.Shell.Views;

/// <summary>弹幕搜索列表的一行：候选剧集连同它属于哪个来源；合并模式把两个来源的候选排在一起并标注来源。</summary>
public sealed record DanmakuSearchHit(DandanPlayEpisode Episode, DanmakuSource Source, string SourceLabel)
{
    public string AnimeTitle => Episode.AnimeTitle;
    public string EpisodeTitle => Episode.EpisodeTitle;
    public int? Season => Episode.Season;
    public string AirDate => Episode.AirDate ?? "";
}
