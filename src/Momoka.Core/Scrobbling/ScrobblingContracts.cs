using Momoka.MoviePilot;

namespace Momoka.Scrobbling;

public enum ScrobblingConnectionState { Unchecked, Checking, Connected, MissingCredential, SignedOut, Failed }

/// <summary>Bangumi 结果。数值沿用旧记录文件（Watched=1 起），旧版豆瓣记录的「在看」是 0，读入时按站点丢弃。</summary>
public enum ScrobblingRecordOutcome { Watched = 1, Skipped = 2, Failed = 3 }

public sealed record ScrobblingSubject(long Id, string Title, int? EpisodeCount)
{
    public int? Year { get; init; }
}
public sealed record ScrobblingCandidate(long Id, string Title, int? Year, int? EpisodeCount, string? Detail = null);
public sealed record BangumiEpisode(long Id, int Number);
public sealed record ScrobblingRecord(DateTimeOffset At, string Title, int? EpisodeNumber,
    ScrobblingRecordOutcome Outcome, string Detail);

internal interface IScrobblingIdentityLookup
{
    string ScrobblingConnectionStamp { get; }
    bool IsCurrentScrobblingConnection(string stamp);
    Task<MoviePilotScrobblingMatch?> ResolveScrobblingEpisodeAsync(string title, string? originalTitle,
        int? year, IReadOnlyDictionary<string, string>? providerIds, int season, int episode,
        CancellationToken cancellationToken, string expectedConnectionStamp);
}
