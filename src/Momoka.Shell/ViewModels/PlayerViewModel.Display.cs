using CommunityToolkit.Mvvm.ComponentModel;
using Momoka.Diagnostics;
using Momoka.Mpv;
using Momoka.Playback;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.ViewModels;

// 播放辅助信息的偏好、读数与独占窗口同步。
public sealed partial class PlayerViewModel
{
    internal bool ShowFileInfo => Settings.Playback.ShowFileInfo;
    internal bool ShowNetworkSpeed => Settings.Playback.ShowNetworkSpeed;
    public bool IsMovieFileInfo => PlayerFileInfoLayout.HasInlineGroup(CurrentItem);
    public string FileInfoPrefix => "└ ";
    public string? FileGroup => PlaybackTitles.Group(PlayingSourceOrFirst(CurrentItem), IsMovieFileInfo);
    public Visibility FileGroupVisibility => Show(ShowFileInfo && FileGroup is { Length: > 0 });

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NetworkSpeedVisibility))]
    public partial string? NetworkSpeedText { get; set; }

    public Visibility NetworkSpeedVisibility => Show(NetworkSpeedText is not null);

    private void UpdateNetworkSpeed() => NetworkSpeedText =
        NetworkSpeedDisplay.Readout(ShowNetworkSpeed, Status.NetworkSource, Status.NetworkBytesPerSecond);

    private void NotePlayerDisplay()
    {
        OnPropertyChanged(nameof(ShowFileInfo));
        OnPropertyChanged(nameof(ShowNetworkSpeed));
        OnPropertyChanged(nameof(SubtitleVisibility));
        OnPropertyChanged(nameof(FileGroupVisibility));
        UpdateNetworkSpeed();
        _ = PushPlayerDisplayAsync();
    }

    private Task PushPlayerDisplayAsync()
    {
        if (!HeadlessPlayback) return Task.CompletedTask;
        var generation = _playback.Generation;
        var file = _playback.ActiveFileGeneration;
        return QueuePictureCommand(async () =>
        {
            try
            {
                if (!HeadlessPlayback || generation != _playback.Generation || file != _playback.ActiveFileGeneration) return;
                // 与画面命令共用实例队列；轮到执行时读取最新偏好，旧快照不能反向覆盖新值。
                if (!await _playback.CommandForActiveFileAsync(generation, file,
                    "script-message", VideoWindowContract.PlayerDisplay, ShowFileInfo ? "yes" : "no",
                    ShowNetworkSpeed ? "yes" : "no", IsMovieFileInfo ? "yes" : "no").ConfigureAwait(true))
                    Log.Debug(Category, "播放辅助信息显示偏好未能送到视频窗");
            }
            catch (Exception error) { Log.Warn(Category, "播放辅助信息显示偏好同步失败", error); }
        });
    }
}
