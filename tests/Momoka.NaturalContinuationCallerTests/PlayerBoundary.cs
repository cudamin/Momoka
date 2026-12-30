using Momoka.Configuration;
using Momoka.Emby;
using Momoka.NaturalContinuationCallerTests;
using Momoka.Playback;

namespace Momoka.Shell.ViewModels;

// Only framework/presentation/service endpoints are inert. All Start/Next/NowPlaying/Leave/Stop
// control flow and lifetime fields are the original source nodes emitted by the SDK parser.
public sealed partial class PlayerViewModel
{
    private readonly FakePlayback _playback;
    private readonly MemorySettings _settings;
    private readonly Tape _tape;

    // 2026-11-24 长按快进状态机在页面退出/停止播放时收尾；2026-12-11 长按快退的倒放也要在同窗换片前
    // 还原方向与硬解。本 caller fixture 只跑自然接续控制流，不复制 SeekHold 的计时轮询，保留空收尾
    // 以维持真实 Transport 的调用点。
    internal void CancelSeekHold() { }

    internal Task ResetSeekHoldForPlaybackAsync() => Task.CompletedTask;

    // 自然接续夹具只跑服务器路径，误入本机起播须失败。
    private Task StartLocalPlaybackAsync(EmbyItem item, bool replaceExisting, CancellationToken continuationCancellation) =>
        throw new InvalidOperationException("自然接续夹具禁止本地媒体播放");

    internal PlayerViewModel(FakePlayback playback, MemorySettings settings, EmbySession session, Tape tape)
    {
        _playback = playback;
        _settings = settings;
        _session = session;
        _tape = tape;
        _versionLoad = null;
        playback.NowPlaying = OnNowPlayingChanged;
    }

    internal int Hold => _playerHold;
    internal Task Idle => _playbackIdle?.Task ?? Task.CompletedTask;
    internal CancellationToken Lifetime => _lifetime.Token;
    internal EmbyItem? NowPlaying => _nowPlaying;
    internal EmbyItem? Parent => _parent;
    internal EmbySessionScope? PlayingScope => _playbackScope;
    internal long ActiveIntent => _activeIntent;
    internal int Attempt => _playbackAttempt;
    internal bool HasPreparation => _preparing is not null;
    internal bool CoverVisible => CoverUp;
    internal Func<EmbyItem, Task>? CoverWait { get; set; }
    internal Func<EmbyItem, Task>? BackdropLoad { get; set; }
    internal Func<Task>? PrepareStopAsync { get; set; }

    internal Task StartForFixture(EmbyItem item, EmbyItem? parent, IReadOnlyList<EmbyItem>? episodes,
        bool replaceExisting = false, long? intent = null, CancellationToken cancellation = default,
        PlaybackContinuation? continuation = null, PlaybackChoice? choice = null, EmbySessionScope? identity = null) =>
        StartPlaybackAsync(item, parent, choice, episodes, replaceExisting, identity, intent, cancellation, continuation);

    internal void NotifyForFixture(PlaybackUpdate<EmbyItem?> update) => OnNowPlayingChanged(update);
    internal void CancelPreparationForFixture() => _preparing?.Cancel();
    internal void CancelLifetimeForFixture() => _lifetime.Cancel();
    internal void InvalidateIntentForFixture() => _startIntent.CancelAll();
    internal long NewIntentForFixture() => _startIntent.Begin();
    internal void ChangeEpisodesForFixture(IReadOnlyList<EmbyItem> episodes) => Episodes = episodes;
    internal Task StepForFixture(int offset) => StepEpisodeAsync(offset);
    internal Task VersionForFixture(MediaVersion version)
    {
        _versions = [version];
        return StartVersionAsync(version.Source);
    }
    internal void SetStatusForFixture(PlayerStatus status) => Status = status;
    internal void ShowStatsForFixture() => StatsVisible = true;
    internal bool? PreparingInHost => _preparingPictureInHost;
    internal bool PresentedHeadless => _presentedHeadless == true;
    internal bool HasEpisodeLookup => _episodeLookup is not null;
    internal SkipCoordinator SkipPlanForFixture => _skips;
    internal void SeedSkipForFixture(IReadOnlyList<SkipSection> sections, double duration)
    {
        _embySkipSections = sections;
        Status = new PlayerStatus { Duration = duration };
        _skips.Begin(sections, duration);
    }
    internal bool ConsiderSkipForFixture(IReadOnlyList<SkipChapter> chapters) => ConsiderPlayerSkipSections(chapters);

    // Reading inert presentation fields prevents absent unrelated partials from creating CS0414.
    // None of these values can acquire native resources, persist settings or start service work.
    internal object?[] InertState =>
    [
        _aspect, _shaderContext, _outputWatch, _shaderResolver, _shaderPinned, _coverBackdropItemId,
        _coverBackdropLoad, _coverGeneration, _replacingPlayback, _presentedHeadless, _preparingPictureInHost,
        _seekTouched, _seekSent, _versionSwitchTarget, _volumeReady, _volumeConfirmedSample, _episodeLookup,
        _playerSkipSeeded
    ];

    internal double SubtitleDelay { get; private set; }
    internal double AudioDelay { get; private set; }
    internal bool StatsVisible { get; private set; }
    internal IReadOnlyList<object> Tracks { get; private set; } = [];
    internal IReadOnlyList<SkipChapter> ChapterMarks { get; private set; } = [];
    internal EmbyItem? CurrentItem { get; private set; }
    internal string PlayingItemId { get; private set; } = "";
    private string PlayingItemKey => _nowPlaying?.IdentityKey ?? "";
    private string Title { get; set; } = "";
    private string Subtitle { get; set; } = "";
    private string SourceLabel { get; set; } = "";
    private bool EpisodeControlsVisible { get; set; }
    private object? ActiveShader { get; set; }
    private string CoverMessage { get; set; } = "";
    private bool CoverUp { get; set; }
    internal PlayerStatus LastStatus { get; private set; } = new();

    private Task WaitCoverBackdropAsync(EmbyItem item)
    {
        _tape.Add("cover-wait:" + item.IdentityKey);
        return CoverWait?.Invoke(item) ?? Task.CompletedTask;
    }
    private Task LoadCoverBackdropAsync(EmbyItem item)
    {
        _tape.Add("backdrop:" + item.IdentityKey);
        return BackdropLoad?.Invoke(item) ?? Task.CompletedTask;
    }
    private (int Width, int Height) PrepareShaderPlans(EmbyItem item, MediaSource source, EmbyItem? parent)
    {
        _shaderSettings = new ShaderAutomationSettings();
        return (1920, 1080);
    }
    private void OnUi(Action apply) => apply();
    private void FlushVolume(bool settled) => _tape.Add("flush-volume");
    private void ResetTimelineDrag() => _tape.Add("reset-timeline");
    private void InvalidateMenuInteractions() => _tape.Add("invalidate-menu");
    private void ClearChapterPeek() { }
    private void ApplyStatus(PlayerStatus status) => LastStatus = status;
    private void AdoptShaderLaunch(EmbyItem item) { }
    private void AdoptServerAspect(EmbyItem item) { }
    private void NoteEpisodeCount() { }
    private void NoteSubline() { }
    // 「非前台窗口无法点击画面播放/暂停」的 uosc 通知（2026-11-20，在 OnNowPlayingChanged 里随换集重推），
    // 与自然接续无关；独占视频窗在这套 caller-only 夹具里不存在。
    private void NoteActivationClick() { }
    // 文件信息显示属于展示边界；只记录真实 NowPlaying caller 已提交的上下文，不发送原生命令。
    internal Action? PlayerDisplayNoted { get; set; }
    private void NotePlayerDisplay()
    {
        _tape.Add("player-display");
        PlayerDisplayNoted?.Invoke();
    }
    private void ApplySkipOffer() { }
    private MediaSource? PlayingSourceOrFirst(EmbyItem? item) => item?.MediaSources.FirstOrDefault();
    private static string PlayingSourceLabel(EmbyItem item) => "inert";
    private static Task LoadVersionsAsync(EmbyItem item, int generation, int discovery) => Task.CompletedTask;
    private static Task PushNativeShortcutsAsync(bool force) => Task.CompletedTask;
    private static Task PopulateTracksAsync(int generation) => Task.CompletedTask;
    // These are presentation/network neighbours, not continuation or skip-plan substitutes.
    // The complete current OnNowPlayingChanged still resolves Emby's marker plan in real Core.
    internal Action<EmbyItem?>? DanmakuReset { get; set; }
    private void ResetDanmaku(EmbyItem? item) => DanmakuReset?.Invoke(item);
    private static Task RefineChapterMarksAsync(int generation) => Task.CompletedTask;
    private static Task ApplyAspectAsync(int generation) => Task.CompletedTask;
    private static Task NoteAudioDeviceAsync(int generation) => Task.CompletedTask;
}

internal sealed class MemorySettings
{
    internal AppSettings Settings { get; } = new() { AggregateMode = true };
}
