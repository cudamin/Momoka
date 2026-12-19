using Momoka.Configuration;
using Momoka.Shell.Localization;

namespace Momoka.Shell.ViewModels;

public sealed partial class SettingsViewModel : PageViewModel
{
    internal async Task<bool> ProbeSubtitleRestoreAsync()
    {
        if (App.Instance?.SubtitleProbeActive != true || _settings is null || _paths is null) return false;
        var push = _pushSubtitleStyle;
        var count = 0;
        _pushSubtitleStyle = async () => { count++; if (push is not null) await push(); };
        UseConfirm((_, _, _) => Task.FromResult(true));
        try
        {
            Settings.Playback.SubtitleFontSize = 72;
            await RestoreDefaultsAsync();
            var reset = count == 1 && Settings.Playback.SubtitleFontSize == new PlaybackSettings().SubtitleFontSize;
            var backup = Path.Combine(_paths.Root, "subtitle-probe-backup.json");
            Settings.Playback.SubtitleFontSize = 64;
            _settings.ExportPreferences(backup);
            Settings.Playback.SubtitleFontSize = 80;
            _openFile = () => Task.FromResult<string?>(backup);
            await RestoreFromFileAsync();
            return reset && count == 2 && Settings.Playback.SubtitleFontSize == 64 && !HasUnsavedChanges;
        }
        finally { _pushSubtitleStyle = push; }
    }

    internal async Task<bool> ProbeSubtitlePushFailureAsync()
    {
        if (App.Instance?.SubtitleProbeActive != true) return false;
        var push = _pushSubtitleStyle;
        _pushSubtitleStyle = () => Task.FromException(new InvalidOperationException("离线模拟：字幕选项读数失败"));
        try
        {
            var applied = await PushSubtitleStyleAsync();
            return !applied && NoticeOpen && NoticeTitle == UiText.Translate("当前播放的字幕外观未完全更新")
                && NoticeMessage?.Contains("字幕选项读数失败", StringComparison.Ordinal) == true;
        }
        finally { _pushSubtitleStyle = push; }
    }
}
