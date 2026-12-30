using Momoka.Playback;
using Momoka.Shell.Localization;

namespace Momoka.Shell.Views;

public sealed partial class PlayerPage
{
    private void RefreshPlaybackShortcutHints()
    {
        var bindings = ShortcutCatalog.Resolve(ViewModel.ShortcutBindings);
        SetShortcutHint(BackButton, "返回", BackShortcutApplies ? bindings[ShortcutCatalog.ExitPlayback] : KeyStroke.None);
        SetPinShortcutHint(_window?.TopMost == true, bindings["toggle-pin"]);
        SetShortcutHint(MuteButton, "静音", bindings["toggle-mute"]);
        SetShortcutHint(PlayButton, "播放/暂停", bindings["toggle-pause"]);
        SetShortcutHint(FullscreenButton, "全屏", bindings["toggle-fullscreen"]);
        SetShortcutHint(SubtitleButton, "字幕", bindings["open-subtitle-menu"]);
        SetShortcutHint(EpisodeButton, "剧集列表", bindings["open-episode-menu"]);
        PickerHint(AudioButton, "open-audio-menu");
        PickerHint(ChapterButton, "open-chapter-menu");
        PickerHint(VersionButton, "open-version-menu");
        PickerHint(DanmakuButton, "open-danmaku-menu");
        PickerHint(SpeedButton, "open-speed-menu");
        PickerHint(InlineSpeedSlider, "open-speed-menu");

        void PickerHint(Control control, string action) => SetShortcutHint(control, AutomationProperties.GetName(control), bindings[action]);
    }

    // The back button stops playback. The exit action first leaves fullscreen when the video occupies it.
    private bool BackShortcutApplies => _window is { Fullscreen: false } && ViewModel.PictureInHostWindow;

    private void RefreshBackShortcutHint() => SetShortcutHint(BackButton, "返回", BackShortcutApplies
        ? ShortcutCatalog.Resolve(ViewModel.ShortcutBindings)[ShortcutCatalog.ExitPlayback] : KeyStroke.None);

    private void UpdatePinShortcutHint(bool pinned) => SetPinShortcutHint(pinned, Attached
        ? ShortcutCatalog.Resolve(ViewModel.ShortcutBindings)["toggle-pin"] : KeyStroke.None);

    private void SetPinShortcutHint(bool pinned, KeyStroke binding)
    {
        var label = PinIndicator.Name(pinned);
        AutomationProperties.SetName(PinButton, UiText.Translate(label));
        SetShortcutHint(PinButton, label, binding);
    }

    private static void SetShortcutHint(Control button, string label, KeyStroke binding)
    {
        var name = UiText.Translate(label);
        var key = binding.IsEmpty ? "" : ShortcutCatalog.Format(binding, UiText.Translate);
        AutomationProperties.SetAcceleratorKey(button, key);
        ToolTipService.SetToolTip(button, key.Length == 0 ? name : UiText.Format("{0}（{1}）", name, key));
    }
}
