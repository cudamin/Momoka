using System.Globalization;
using Momoka.Mpv;

namespace Momoka.Shell.ViewModels;

/// <summary>两种播放窗口和速查共用菜单条件、倍速档位。独占窗口的选择只对最近一次打开的列表有效。</summary>
internal sealed class PlayerSelectionMenus(PlayerViewModel player)
{
    private (VideoMenuSnapshot<double> Menu, PlayerViewModel.InteractionContext Context)? _speedMenu;

    internal bool CanOpen(string action) => action switch
    {
        "open-episode-menu" => player.EpisodeControlsVisible,
        "open-audio-menu" => player.Tracks.Any(track => track.IsAudio),
        "open-chapter-menu" => player.TimelineChapters.Chapters.Count > 0,
        "open-version-menu" => player.VersionControlsVisible && player.Versions.Count > 1,
        "open-danmaku-menu" => player.DanmakuAvailable,
        "open-queue-menu" => player.CanArrangeQueue && player.HasPendingQueue,
        _ => true
    };

    // 轮盘档位之外也列出常用小数倍和当前微调值。打开列表不改播放速度。
    internal double[] SpeedChoices() => [.. PlayerViewModel.SpeedChoices.Append(1.25).Append(1.5).Append(1.75)
        .Append(player.SpeedValue).Distinct().Order()];

    internal PlayerViewModel.UoscMenuItem[] OpenNativeSpeedMenu()
    {
        var choices = SpeedChoices();
        var snapshot = new VideoMenuSnapshot<double>(choices);
        _speedMenu = (snapshot, player.CaptureInteraction());
        return choices.Select((speed, index) => new PlayerViewModel.UoscMenuItem(
            speed.ToString("0.0#", CultureInfo.InvariantCulture) + "×",
            $"script-message {VideoWindowContract.MenuIndex} {snapshot.ValueAt(index)}", true, speed == player.SpeedValue)).ToArray();
    }

    internal void Invalidate() => _speedMenu = null;

    internal bool TrySelectSpeed(string value)
    {
        if (_speedMenu is not { } menu || !menu.Menu.TryResolve(value, out var speed)) return false;
        Invalidate();
        if (player.IsCurrentInteraction(menu.Context)) player.SetSpeed(speed);
        return true;
    }
}
