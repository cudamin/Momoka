using Momoka.Configuration;
using Momoka.Infrastructure;
using Momoka.Mpv;
using Momoka.Shell.Localization;

namespace Momoka.Shell.ViewModels;

public sealed partial class SettingsViewModel
{
    private const string TemporaryHdrLabel = "播放 HDR 视频时临时开启 Windows HDR";
    private const string TemporaryHdrWarning = "切换会影响这块屏幕上的其他应用，屏幕可能短暂黑屏。关闭此选项可立即撤销授权。";
    private const string RevokeHdrLabel = "临时开启 Windows HDR 的授权";
    private const string DisplayLabel = "当前播放屏幕";
    private const string WindowsHdrLabel = "Windows HDR 开关";
    private const string CalibrationLabel = "Windows HDR 校准";
    private readonly LoadGeneration _hdrReads = new();
    private Func<Task<HdrDisplay>>? _readHdr;
    private Action? _revokeHdr;
    private Func<Task<bool>>? _openHdrSettings;
    private Func<Task<bool>>? _openCalibration;
    private HdrDisplay _display = new();
    private CancellationToken _hdrToken;
    private (MpvBackendKind Backend, VideoPipelineKind Pipeline, bool Custom) _hdrRoute;
    private bool _readingHdr;
    private bool _wasAuthorized;
    private CancellationToken _confirmingHdr;
    internal bool HdrConfirmationPending => _confirmingHdr.CanBeCanceled;
    private string _settingsFailure = "";
    private string _calibrationFailure = "";

    private (MpvBackendKind Backend, VideoPipelineKind Pipeline, bool Custom) HdrRoute =>
        (Settings.Mpv.Backend, Settings.Mpv.Pipeline, MpvCustomConfig.IsAvailable(Settings.Mpv) && Settings.Mpv.CustomConfigEnabled);

    internal void AttachWindowsHdr(Func<Task<HdrDisplay>>? read, Action? revoke,
        Func<Task<bool>>? openSettings, Func<Task<bool>>? openCalibration)
    {
        _hdrReads.Cancel();
        _wasAuthorized = false;
        _readHdr = read;
        _revokeHdr = revoke;
        _openHdrSettings = openSettings;
        _openCalibration = openCalibration;
        _display = new();
    }

    private void ResetWindowsHdrReading()
    {
        _hdrReads.Cancel();
        _display = new();
        _readingHdr = false;
        _settingsFailure = _calibrationFailure = "";
        // A reset/import can withdraw an existing grant without touching the switch.
        if (_wasAuthorized && !Settings.Video.TemporaryWindowsHdr) _revokeHdr?.Invoke();
        _wasAuthorized = Settings.Video.TemporaryWindowsHdr;
    }

    private bool HdrPageActive => _active && !_disposed && _settings is not null && SelectedCategory == VideoCategory;

    private bool CurrentHdrRead(CancellationToken token) => HdrPageActive && _hdrReads.IsCurrent(token) && _hdrRoute == HdrRoute;

    internal async Task RefreshWindowsHdrAsync()
    {
        if (!HdrPageActive || _readHdr is null) return;
        var token = _hdrToken = _hdrReads.Begin();
        _hdrRoute = HdrRoute;
        _display = new();
        _readingHdr = _hdrRoute is { Backend: MpvBackendKind.BuiltInLibMpv, Custom: false };
        RefreshHdrApplicability();
        if (!_readingHdr) return;
        var display = await ReadScreenAsync(token);
        if (!CurrentHdrRead(token)) return;
        _display = display;
        _readingHdr = false;
        RefreshHdrApplicability();
    }

    private async Task<HdrDisplay> ReadScreenAsync(CancellationToken token)
    {
        try
        {
            var screen = await _readHdr!().WaitAsync(TimeSpan.FromSeconds(3), token);
            if (screen.Suspended || screen.Number <= 0 || string.IsNullOrWhiteSpace(screen.Id)) return new();
            if (screen.Enabled == true && (screen.WideColorOnly || screen.Supported == false))
                return new(screen.Id, screen.Number);
            return screen;
        }
        catch (Exception)
        {
            // A timeout or a driver failure leaves the target unknown. Never surface device identifiers.
            return new();
        }
    }

    private bool CanAuthorizeHdr => CurrentHdrRead(_hdrToken) && !_readingHdr && _revokeHdr is not null
        && _hdrRoute is { Backend: MpvBackendKind.BuiltInLibMpv, Custom: false } && Settings.Video.HdrMode == "passthrough"
        && _display is { Supported: true, Enabled: not null, CanSwitch: true, WideColorOnly: false };

    private IEnumerable<SettingRow> WindowsHdrRows()
    {
        if (_readHdr is null) yield break;
        if (HdrRoute is { Backend: MpvBackendKind.BuiltInLibMpv, Custom: false })
        {
            var screen = _hdrRoute == HdrRoute ? _display : new HdrDisplay();
            var unknown = UiText.Translate(_readingHdr ? "正在读取…" : "未知");
            var display = screen.Number > 0 ? UiText.Format("屏幕 {0}", screen.Number) : unknown;
            var support = screen.WideColorOnly ? UiText.Translate("仅支持广色域")
                : screen.Supported is bool capable ? UiText.Translate(capable ? "支持 HDR" : "不支持 HDR") : unknown;
            var enabled = screen.Enabled is bool on ? UiText.Translate(on ? "开启" : "关闭") : unknown;
            yield return Fact(DisplayLabel, "移动播放窗口或更改显示设置后，请刷新。独占模式需要先打开视频窗口。",
                display, "刷新", () => _ = RefreshWindowsHdrAsync());
            yield return Fact("屏幕 HDR 支持情况", null, support);
            yield return Fact(WindowsHdrLabel, "在系统设置中选择播放所在的屏幕。Windows「自动 HDR」主要用于游戏。",
                WithFailure(enabled, _settingsFailure), "打开设置", () => _ = OpenHdrToolAsync(calibration: false));
            if (screen is { Supported: true, WideColorOnly: false })
            {
                var values = UiText.Format("系统报告的峰值 {0} · 参考白 {1}", Nits(screen.PeakNits), Nits(screen.WhiteNits));
                yield return Fact(CalibrationLabel, "自动亮度优先使用有效的系统读数，缺失时由播放器估算。手动值优先。",
                    WithFailure(values, _calibrationFailure), "打开校准工具", () => _ = OpenHdrToolAsync(calibration: true));
            }
        }

        if (CanAuthorizeHdr)
        {
            SettingToggleRow? toggle = null;
            toggle = new(TemporaryHdrLabel, TemporaryHdrWarning, Settings.Video.TemporaryWindowsHdr,
                value => _ = ChangeHdrAuthorizationAsync(toggle!, value), static () => { }, after: null,
                canWrite: () => CanAuthorizeHdr && _confirmingHdr != _hdrToken && IsHdrRow(toggle!));
            yield return toggle;
        }
        else if (Settings.Video.TemporaryWindowsHdr)
        {
            // The grant must remain revocable even after changing backend, mode or screen.
            yield return Fact(RevokeHdrLabel, null, UiText.Translate("已保留授权，当前条件下不会自动开启。"),
                "撤销授权", RevokeHdr);
        }

        static string WithFailure(string value, string failure) => failure.Length == 0 ? value : value + "\n" + failure;
        static string Nits(double? value) => value is >= HdrOptions.MinimumNits and <= HdrOptions.MaximumNits
            ? $"{HdrOptions.ClampNits(value)} nits" : UiText.Translate("未知");
    }

    private bool IsHdrRow(SettingRow row) => Sections.Any(section => section.Rows.Contains(row));

    private async Task ChangeHdrAuthorizationAsync(SettingToggleRow toggle, bool allow)
    {
        if (!allow)
        {
            RevokeHdr();
            return;
        }
        var token = _hdrToken;
        _confirmingHdr = token;
        // A pending dialog or display check is not permission. Show On only after both succeed.
        toggle.Reseed(false);
        try
        {
            if (!await ConfirmAsync(UiText.Translate(TemporaryHdrLabel), UiText.Translate(TemporaryHdrWarning),
                UiText.Translate("允许临时开启")).WaitAsync(token) || !CurrentHdrRead(token) || !CanAuthorizeHdr || !IsHdrRow(toggle)) return;

            // The window may have moved while the confirmation was open. Never transfer a pending answer.
            var latest = await ReadScreenAsync(token);
            if (!CurrentHdrRead(token) || !IsHdrRow(toggle)) return;
            var sameScreen = latest.Id == _display.Id;
            _display = latest;
            if (!sameScreen || !CanAuthorizeHdr) return;
            Settings.Video.TemporaryWindowsHdr = _wasAuthorized = true;
            Save();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // The visit ended or a newer display reading superseded this question.
        }
        finally
        {
            if (_confirmingHdr == token) _confirmingHdr = default;
            if (CurrentHdrRead(token)) RefreshHdrApplicability();
        }
    }

    private void RevokeHdr()
    {
        if (!HdrPageActive || !Settings.Video.TemporaryWindowsHdr) return;
        Settings.Video.TemporaryWindowsHdr = _wasAuthorized = false;
        _revokeHdr?.Invoke();
        Save();
        RefreshHdrApplicability();
    }

    private async Task OpenHdrToolAsync(bool calibration)
    {
        var token = _hdrToken;
        if (!CurrentHdrRead(token) || _hdrRoute is not { Backend: MpvBackendKind.BuiltInLibMpv, Custom: false }
            || calibration && _display is not { Supported: true, WideColorOnly: false }) return;
        var launch = calibration ? _openCalibration : _openHdrSettings;
        if (launch is null) return;
        bool opened;
        try { opened = await launch(); }
        catch (Exception) { opened = false; } // A failed launch has the same manual recovery as an absent tool.
        if (!CurrentHdrRead(token)) return;
        if (calibration)
            _calibrationFailure = opened ? "" : UiText.Translate("无法打开校准工具。请在 Windows 11 的 Microsoft Store 中搜索并安装 Windows HDR Calibration，开启 HDR 后重试。");
        else
            _settingsFailure = opened ? "" : UiText.Translate("无法打开设置。请按 Win + I，选择「系统 → 屏幕 → HDR」。");
        RefreshHdrApplicability();
    }
}
