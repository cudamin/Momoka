using Momoka.Diagnostics;
using Momoka.Media;
using Momoka.Mpv;
using Momoka.Playback;
using Momoka.Shell.Localization;

namespace Momoka.Shell.ViewModels;

internal sealed record BitrateRow(string Label, bool Selected, VideoQuality? Quality);

/// <summary>一份按文件和权限代次作废的菜单，两条播放管线共用。</summary>
internal sealed class PlayerBitrateMenu(PlaybackService playback, Action changed, Func<bool> native,
    Func<PlaybackChoice, Task> replace, Action<string> notice, CancellationToken lifetime)
{
    private readonly MenuRequestGate _gate = new();
    private VideoMenuSnapshot<BitrateRow>? _snapshot;
    private VideoQualityMenu? _menu;
    private CancellationTokenSource? _loading;
    private VideoQualityMenu? _switching;
    private long _loadedGeneration = -1;
    private Task _notification = Task.CompletedTask;
    internal IReadOnlyList<BitrateRow> Rows { get; private set; } = [];
    internal bool Visible => _menu is { } menu && playback.IsCurrentMenu(menu) && Rows.Count > 1;

    internal void Refresh(bool playing)
    {
        _loading?.Cancel();
        _loading = null;
        _menu = null;
        _snapshot = null;
        Rows = [];
        changed();
        SyncNative();
        if (!playing || lifetime.IsCancellationRequested) return;
        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        using var load = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        _loading = load;
        try
        {
            var menu = await playback.GetVideoQualityMenuAsync(load.Token).ConfigureAwait(true);
            if (load.IsCancellationRequested || menu is null || !playback.IsCurrentMenu(menu)) return;
            _menu = menu;
            Rows = [new(UiText.Translate("原画直放"), menu.Current is null, null),
                .. menu.Options.Select(q => new BitrateRow(q.Label, q == menu.Current, q))];
            changed();
            SyncNative();
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { Log.Debug("playback", $"未获得可用转码档位（{error.GetType().Name}）"); }
        finally { if (ReferenceEquals(_loading, load)) _loading = null; }
    }

    // uosc 在 start-file 时清空上个文件的状态。同步返回的档位可能更早抵达。
    internal void FileLoaded(long generation)
    {
        if (_loadedGeneration == generation) return;
        _loadedGeneration = generation;
        if (Visible) SyncNative();
    }

    internal void SyncNative()
    {
        if (native() && playback.IsPlaying)
            _notification = NotifyAsync(_notification, playback.Generation, playback.ActiveFileGeneration);
    }

    private async Task NotifyAsync(Task previous, long generation, long? file)
    {
        await previous.ConfigureAwait(true);
        if (generation == playback.Generation && playback.IsPlaying)
            await playback.CommandForActiveFileAsync(generation, file, "script-message",
                VideoWindowContract.BitrateAvailable, Visible ? "yes" : "no").ConfigureAwait(true);
    }

    internal VideoMenuSnapshot<BitrateRow>? OpenNative() =>
        Visible && _gate.TryAccept(DateTime.UtcNow) ? _snapshot = new(Rows) : null;

    internal void SelectNative(string value)
    {
        if (_snapshot is not { } menu || !menu.TryResolve(value, out var row)) return;
        _snapshot = null;
        Select(row);
    }

    internal void Select(BitrateRow row)
    {
        if (row.Selected || !Visible || _menu is not { } menu || ReferenceEquals(_switching, menu)
            || !Rows.Any(candidate => ReferenceEquals(row, candidate))
            || playback.ChooseVideoQuality(menu, row.Quality) is not { } choice) return;
        _switching = menu;
        _ = SwitchAsync(menu, choice);
    }

    private async Task SwitchAsync(VideoQualityMenu menu, PlaybackChoice choice)
    {
        try { await replace(choice).ConfigureAwait(true); }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            Log.Warn("playback", $"切换播放码率失败（{error.GetType().Name}）");
            if (!ReferenceEquals(_menu, menu) || !playback.IsCurrentMenu(menu)) return;
            if (error is Emby.VideoTranscodingUnavailableException or Emby.EmbyApiException { StatusCode: System.Net.HttpStatusCode.Forbidden })
            {
                Refresh(false);
                notice(UiText.Translate(error is Emby.VideoTranscodingUnavailableException
                    ? "当前版本不支持转码，已保留当前播放。" : "服务器拒绝转码，请检查播放权限。"));
            }
            else
                notice(UiText.Translate(error switch
                {
                    TimeoutException or Emby.EmbyUnreachableException => "切换码率超时，请检查网络后重试。",
                    _ => "无法切换码率，已保留当前播放。请重试或选择其他码率。"
                }));
        }
        finally { if (ReferenceEquals(_switching, menu)) _switching = null; }
    }
}
