using System.Text.Json;
using Momoka.Configuration;
using Momoka.Danmaku;
using Momoka.Infrastructure;

namespace Momoka.Shell.ViewModels;

// Only service/system boundaries are replaced; the complete production panel bridge is linked by csproj.
public sealed partial class PlayerViewModel : IDisposable
{
    private readonly PlaybackBoundary _playback = new();
    private readonly CancellationTokenSource _lifetime = new();
    private const string Category = "DanmakuPanelFixture";
    private long _danmakuSerial = 1;
    private int _fixturePlayback;
    internal AppSettings Settings { get; } = new()
    {
        Danmaku = new() { Enabled = true, Source = DanmakuSourceMode.Both, DanmuApiBaseUrl = "https://fixture-danmaku.invalid" }
    };
    internal bool HeadlessPlayback { get; set; } = true;
    internal bool DanmakuAvailable { get; set; } = true;
    internal int DanmakuConnectionVersion { get; private set; }
    internal string DanmakuStatus { get; set; } = "匿名弹幕状态";
    internal string DanmakuSearchTitle { get; set; } = "匿名作品";
    internal string DanmakuSearchEpisode { get; set; } = "2";
    internal string DanmakuSearchSeason { get; set; } = "1";
    internal DandanPlayTmdbId? DanmakuSearchTmdb { get; set; } = new(765, false);
    internal Task<string> DanmakuEntryAirDateAsync() => Task.FromResult("2020-01-02");
    internal bool DanmakuSearchIsMovie { get; set; }
    internal IReadOnlyList<DandanPlayEpisode> DanmakuCandidates { get; set; } = [];
    internal int DanmakuCandidatesVersion { get; set; }
    internal DanmakuSource DanmakuCandidatesSource { get; set; }
    internal int Saves { get; private set; }
    internal int Pings { get; private set; }
    internal List<SearchCall> Searches { get; } = [];
    internal List<(DandanPlayEpisode Episode, DanmakuSource Source)> Loads { get; } = [];
    internal IReadOnlyList<DandanPlayEpisode> NextResults { get; set; } = [new(123, "匿名作品", "第 2 集", 99, 1, "2020-01-02")];
    internal Func<SearchCall, CancellationToken, Task<IReadOnlyList<DanmakuSourceSearch>>>? SearchBoundary { get; set; }
    internal Func<DandanPlayEpisode, DanmakuSource, Task>? LoadBoundary { get; set; }
    internal Task OpenForFixtureAsync() => OpenNativeDanmakuPanelAsync();
    internal void SetSerialForFixture(long serial) => _danmakuSerial = serial;
    internal void ReadyForFixture() => NativeDanmakuPanelReady();
    internal Task ActForFixtureAsync(object action) => HandleNativeDanmakuPanelAsync(JsonSerializer.Serialize(action));
    internal void SwitchForFixture() => _fixturePlayback++;
    internal void SwitchFileForFixture() => _playback.ActiveFileGeneration++;
    internal void ChangeConnectionForFixture() => DanmakuConnectionVersion++;
    internal void RefreshForFixture() => RefreshNativeDanmakuPanel();
    internal string LastJson => _playback.Commands.Last(command => command[1] == "momoka-danmaku-panel-state")[2];
    internal JsonElement LastState => JsonSerializer.Deserialize<JsonElement>(LastJson);
    internal string Context => LastState.GetProperty("context").GetString()!;
    internal IReadOnlyList<string[]> Commands => _playback.Commands;

    internal readonly record struct InteractionContext(int Playback, long PlaybackGeneration = 1);
    private InteractionContext CaptureInteraction() => new(_fixturePlayback);
    private bool IsCurrentPlayback(InteractionContext context) => !_lifetime.IsCancellationRequested && context.Playback == _fixturePlayback;
    private Task<FontCatalogue> DanmakuFontsAsync() => Task.FromResult(FontCatalogue.Empty.Including("匿名字体"));
    private Task PingDanmakuAsync() { Pings++; return Task.CompletedTask; }
    partial void OnDanmakuStatusChanged(string value);
    private void ChangeDanmakuPreferences(Action<DanmakuSettings> change)
    {
        var oldSource = Settings.Danmaku.Source;
        change(Settings.Danmaku);
        Settings.Danmaku.Normalize();
        Saves++;
        if (oldSource != Settings.Danmaku.Source)
        {
            DanmakuConnectionVersion++;
            RefreshNativeDanmakuPanel();
        }
    }
    private IReadOnlyList<DanmakuSourceOption> DanmakuSearchSources() => [.. DanmakuSourceRules.AvailableSources(Settings)
        .Select(source => new DanmakuSourceOption(DanmakuSourceRules.SourceName(source), source))];
    private bool DanmakuSourceReady(DanmakuSource source) => DanmakuSourceRules.IsSourceReady(Settings, source);
    internal readonly record struct DanmakuSourceSearch(DanmakuSource Source, DandanPlaySearchResult Result);
    internal sealed record SearchCall(string Title, string? Episode, int? Season, DanmakuAirDate? AirDate, DandanPlayTmdbId? Tmdb, DanmakuSource Source);
    private Task<IReadOnlyList<DanmakuSourceSearch>> SearchDanmakuSourcesAsync(string title, string? episode, int? season,
        DanmakuAirDate? airDate, DandanPlayTmdbId? tmdb, IReadOnlyList<DanmakuSource>? only = null, CancellationToken cancellationToken = default)
    {
        var call = new SearchCall(title, episode, season, airDate, tmdb, only!.Single());
        Searches.Add(call);
        return SearchBoundary?.Invoke(call, cancellationToken)
            ?? Task.FromResult<IReadOnlyList<DanmakuSourceSearch>>([new(call.Source, new(NextResults, false))]);
    }
    private Task LoadDanmakuAsync(DandanPlayEpisode episode, DanmakuSource source)
    {
        Loads.Add((episode, source));
        return LoadBoundary?.Invoke(episode, source) ?? Task.CompletedTask;
    }

    public void Dispose()
    {
        InvalidateNativeDanmakuPanel();
        _lifetime.Cancel();
        _lifetime.Dispose();
    }

    private sealed class PlaybackBoundary
    {
        internal bool IsPlaying { get; set; } = true;
        internal long? ActiveFileGeneration { get; set; } = 1;
        internal List<string[]> Commands { get; } = [];
        internal Task<bool> CommandAsync(params string[] arguments)
        {
            Commands.Add(arguments);
            return Task.FromResult(true);
        }
        internal Task<bool> CommandForActiveFileAsync(long generation, long? file, params string[] arguments) =>
            generation == 1 && file == ActiveFileGeneration ? CommandAsync(arguments) : Task.FromResult(false);
    }
}
