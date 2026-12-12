using System.Security.Cryptography;
using Microsoft.UI.Xaml.Controls;
using Momoka.Configuration;
using Momoka.Scrobbling;
using Momoka.Shell.Localization;

namespace Momoka.Shell.ViewModels;

public sealed partial class SettingsViewModel
{
    private ScrobblingService? _scrobbling;
    private Func<Task>? _verifyScrobbling;
    private Action? _showScrobblingRecords;
    private bool _manualScrobblingCheck;
    private SettingSecretRow? _bangumiSecret;

    internal void UseScrobbling(ScrobblingService service, Func<Task>? verify = null)
    {
        _scrobbling = service;
        _verifyScrobbling = verify;
        if (IsReady) RefreshScrobblingRows();
    }

    internal void UseScrobblingRecords(Action showRecords) => _showScrobblingRecords = showRecords;

    internal void ReportScrobblingRecordsOpenFailed() =>
        Notify(null, UiText.Translate("无法打开同步记录，请稍后重试。"), InfoBarSeverity.Error);

    private IReadOnlyList<SettingSection> ScrobblingSections()
    {
        var settings = Settings.Scrobbling;
        var bangumi = settings.Bangumi;
        var bangumiRows = new List<SettingRow>
        {
            Toggle("启用 Bangumi 打格子", "看完一集后，自动匹配 Bangumi 条目并把对应集标记为看过。",
                () => bangumi.Enabled, value => bangumi.Enabled = value, after: ScrobblingConfigurationChanged)
        };
        if (bangumi.Enabled)
        {
            _bangumiSecret ??= new SettingSecretRow("Bangumi Access Token", value => TrySaveBangumiToken(bangumi, value),
                () => bangumi.ProtectedAccessToken.Length > 0,
                () => ScrobblingActive && ReferenceEquals(bangumi, Settings.Scrobbling.Bangumi) && bangumi.Enabled);
            bangumiRows.Add(_bangumiSecret);
            bangumiRows.Add(ScrobblingConnectionRow("Bangumi 连接状态",
                "自动验证已保存的密钥；所有媒体服务器账号的播放都参与同步。", ConnectionStatus()));
            bangumiRows.Add(Fact("获取 Bangumi Access Token", "在 Bangumi 官方页面创建具有收藏写入权限的个人令牌。",
                "", "打开令牌页面", OpenBangumiTokenPage));
        }
        AddScrobblingRecords(bangumiRows, bangumi.Enabled);

        IReadOnlyList<SettingRow> notificationRows = bangumi.Enabled
            ? [new SettingToggleRow("打格子失败或跳过时发送系统通知", "自动同步失败或跳过时通过 Windows 通知提醒，可到同步记录查看原因。",
                settings.NotifyOnFailure, value => settings.NotifyOnFailure = value, Save, after: null,
                canWrite: () => ScrobblingActive && ReferenceEquals(settings, Settings.Scrobbling)
                    && settings.Bangumi.Enabled)]
            : [];
        return
        [
            new(MoviePilotCategory, "Bangumi 打格子", "完成判断沿用播放行为中的标记已看进度；国漫使用国漫进度。", bangumiRows),
            new(MoviePilotCategory, "同步通知", "", notificationRows)
        ];
    }

    private string ConnectionStatus()
    {
        var state = _scrobbling?.BangumiConnection ?? ScrobblingConnectionState.Unchecked;
        var message = state switch
        {
            ScrobblingConnectionState.Checking => "正在验证…",
            ScrobblingConnectionState.Connected => "密钥有效",
            ScrobblingConnectionState.MissingCredential => "未配置密钥",
            ScrobblingConnectionState.SignedOut => "密钥无效或已过期，请重新填写",
            ScrobblingConnectionState.Failed => "验证失败，请检查网络后重试",
            _ => "尚未验证"
        };
        return UiText.Translate(message);
    }

    private SettingFactRow ScrobblingConnectionRow(string label, string note, string status)
    {
        if (ScrobblingCheckBusy) note += "\n当前操作完成后可重新验证。";
        return Fact(label, note, status, "重新验证", () => _ = CheckScrobblingConnectionsAsync(manual: true));
    }

    private bool ScrobblingCheckBusy => _manualScrobblingCheck
        || _scrobbling?.BangumiConnection == ScrobblingConnectionState.Checking;

    private void AddScrobblingRecords(List<SettingRow> rows, bool enabled)
    {
        var latest = _scrobbling?.GetLatestRecord();
        if (!enabled && latest is null) return;
        var summary = latest is null ? UiText.Translate("尚未同步观看记录") : UiText.Translate(latest.Detail);
        rows.Add(Fact("Bangumi 同步记录", "查看自动匹配和标记的历史记录。", summary, "查看记录", ShowScrobblingRecords));
    }

    private bool ScrobblingActive => !_disposed && _active && _settings is not null;

    private bool ScrobblingEnabled => Settings.Scrobbling.Bangumi.Enabled;

    private void ShowScrobblingRecords()
    {
        if (!ScrobblingActive || !ScrobblingEnabled && _scrobbling?.GetLatestRecord() is null) return;
        _showScrobblingRecords?.Invoke();
    }

    private async Task CheckScrobblingConnectionsAsync(bool manual = false)
    {
        if (!ScrobblingActive || _verifyScrobbling is not { } verify) return;
        if (manual)
        {
            if (!ScrobblingEnabled || ScrobblingCheckBusy) return;
            _manualScrobblingCheck = true;
            RefreshScrobblingRows();
        }
        var service = _scrobbling;
        var token = BeginBackgroundLoad();
        try
        {
            await verify().ConfigureAwait(true);
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            if (ScrobblingActive && IsCurrent(token) && ReferenceEquals(service, _scrobbling))
                Notify(null, UiText.Translate("验证失败，请检查网络后重试"), InfoBarSeverity.Error);
        }
        finally
        {
            if (manual)
            {
                _manualScrobblingCheck = false;
                if (ScrobblingActive && ReferenceEquals(service, _scrobbling)) RefreshScrobblingRows();
            }
        }
    }

    private bool TrySaveBangumiToken(BangumiScrobblingSettings connection, string value)
    {
        if (_settings is null) return false;
        var previous = connection.ProtectedAccessToken;
        try
        {
            var cipher = value.Length == 0 ? "" : _secretProtector.Protect(value.Trim());
            if (value.Length > 0 && string.IsNullOrWhiteSpace(cipher)) throw new CryptographicException();
            connection.ProtectedAccessToken = cipher;
        }
        catch (Exception) { throw new CryptographicException("无法加密 Bangumi 令牌"); }

        var saved = false;
        try { saved = _settings.TrySave(); }
        finally { if (!saved) connection.ProtectedAccessToken = previous; }
        SyncSaveState();
        if (saved) ScrobblingConfigurationChanged();
        return saved;
    }

    private void OpenBangumiTokenPage()
    {
        if (_disposed || !_active || _settings is null || !Settings.Scrobbling.Bangumi.Enabled) return;
        try { _launcher?.OpenUrl("https://next.bgm.tv/demo/access-token"); }
        catch (Exception) { Notify(null, UiText.Translate("无法打开 Bangumi 令牌页面，请稍后重试。"), InfoBarSeverity.Warning); }
    }

    private void ScrobblingConfigurationChanged()
    {
        _scrobbling?.ConfigurationChanged();
        RefreshScrobblingRows();
        _ = CheckScrobblingConnectionsAsync();
    }

    internal void RefreshScrobblingRows()
    {
        if (!ScrobblingActive) return;
        var current = Sections.Where(section => section.Category == MoviePilotCategory).ToArray();
        foreach (var desired in ScrobblingSections()) current.FirstOrDefault(section => section.Title == desired.Title)?.UpdateRows(desired.Rows);
    }
}
