using Momoka.Configuration;
using Momoka.Diagnostics;
using Momoka.Emby;

namespace Momoka.Danmaku;

public sealed partial class DanmakuSession
{
    public void ChangePreferences(Action<DanmakuSettings> change)
    {
        if (!Available) return;
        change(_settings.Danmaku);
        _settings.Danmaku.Normalize();
        _host.BroadcastPreferences();
    }

    /// <summary>设置变更入口：连接或来源模式变化时差量重载，仅样式变化时防抖重推且不重拉远端评论。</summary>
    public void OnSettingsChanged()
    {
        if (_disposed || _lifetime.IsCancellationRequested) return;
        var autoMatchEnabled = _settings.Danmaku.AutoMatch && !_autoMatch;
        _autoMatch = _settings.Danmaku.AutoMatch;
        var connection = ConnectionFingerprint();
        if (!string.Equals(connection, _connection, StringComparison.Ordinal))
        {
            ReloadForConnectionChange(connection);
        }
        else
        {
            RefreshHeat();
            Raise(nameof(Available));
            Raise(nameof(Shown));
            Raise(nameof(HeatVisible));
            Raise(nameof(SendSupported));
            RefreshInput();
            if (Available)
            {
                if (autoMatchEnabled && _nowPlaying is { } item && !_fetched && _comments.Count == 0)
                    SettingsTask = AutoMatchAsync(item);
                else if (_fetched) _ = ScheduleStylePushAsync();
            }
        }
        _ = PushVisibilityAsync();
        ShowFailureNotice();
        RefreshNativePanel();
    }

    private void ReloadForConnectionChange(string connection)
    {
        var previousMode = _sourceMode;
        var mode = _settings.Danmaku.Source;
        var expanded = (DanmakuSourceRules.IncludesDandanPlay(mode) && !DanmakuSourceRules.IncludesDandanPlay(previousMode))
            || (DanmakuSourceRules.IncludesDanmuApi(mode) && !DanmakuSourceRules.IncludesDanmuApi(previousMode));
        _sourceMode = mode;
        _connection = connection;
        _connectionVersion++;
        Raise(nameof(ConnectionVersion));
        var customConnection = CustomConnectionFingerprint();
        var chosenDandan = _dandanEpisode;
        // danmu_api 地址或令牌变了，旧选集不再对应同一个库，不能当有效旧选择沿用。
        var chosenCustom = string.Equals(customConnection, _customConnection, StringComparison.Ordinal) ? _customEpisode : null;
        var retainedEmptySource = previousMode != mode && mode == DanmakuSourceMode.DanmuApi
            && chosenCustom is not null && _customCount == 0;
        _customConnection = customConnection;
        CancelRequests();
        _comments = [];
        _dandanEpisode = null;
        _customEpisode = null;
        _fetched = false;
        _dandanCount = 0;
        _customCount = 0;
        _label = "";
        _warning = "";
        ClearCandidates();
        _sourceSummary = DanmakuSourceRules.ModeLabel(mode);
        RefreshHeat();
        SetStatus(DefaultStatus);
        ResetInput(preserveDraft: true);
        _transfer++;
        _ = ClearLayerAsync();
        Log.Info("danmaku", $"弹幕连接变更：来源={_sourceSummary}，关联弹幕={_settings.Danmaku.WithRelated}，"
            + $"danmu_api={(string.IsNullOrWhiteSpace(_settings.Danmaku.DanmuApiBaseUrl) ? "未配置" : "已配置")}，"
            + $"旧令牌={(_settings.Danmaku.HasLegacyDanmuApiToken() ? "待清除" : "无")}");
        RaiseSnapshotState();
        if (!Available || _nowPlaying is not { } current) return;
        _ = PingAsync();
        var selections = new List<DanmakuSelection>(2);
        if (chosenDandan is not null && DanmakuSourceRules.Includes(mode, DanmakuSource.DandanPlay))
            selections.Add(new DanmakuSelection(DanmakuSource.DandanPlay, chosenDandan));
        if (chosenCustom is not null && DanmakuSourceRules.Includes(mode, DanmakuSource.DanmuApi))
            selections.Add(new DanmakuSelection(DanmakuSource.DanmuApi, chosenCustom));
        if (selections.Count > 0)
        {
            if ((expanded || retainedEmptySource) && _settings.Danmaku.AutoMatch && DanmakuMatchRules.CanAutoMatch(current))
                _ = AutoMatchAsync(current, selections);
            else _ = LoadSourcesAsync(selections);
        }
        else if (_settings.Danmaku.AutoMatch)
        {
            _ = AutoMatchAsync(current);
        }
    }

    private async Task ScheduleStylePushAsync()
    {
        _stylePush?.Cancel();
        _stylePush?.Dispose();
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _stylePush = cancellation;
        var token = cancellation.Token;
        var snapshot = _host.Playback;
        try
        {
            await StylePushDelay(token).ConfigureAwait(true);
            if (_host.IsCurrentPlayback(snapshot) && Available) await PushAsync().ConfigureAwait(true);
        }
        catch (OperationCanceledException) { }
    }

}
