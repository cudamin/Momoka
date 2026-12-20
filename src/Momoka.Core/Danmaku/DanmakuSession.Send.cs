using Momoka.Configuration;

namespace Momoka.Danmaku;

public sealed partial class DanmakuSession
{
    private readonly SemaphoreSlim _inputGate = new(1, 1);
    private readonly HashSet<string> _nativeRequests = [];
    private readonly Lock _inputContextGate = new();
    private string _inputContext = Guid.NewGuid().ToString("N");
    private CancellationTokenSource? _send;
    private bool _preserveDraft;
    private string _draft = "";
    private string _sendStatus = "";
    private bool _sending;

    public string Draft
    {
        get => _draft;
        set
        {
            value ??= "";
            if (string.Equals(_draft, value, StringComparison.Ordinal)) return;
            _draft = value;
            Raise(nameof(Draft));
        }
    }

    public string SendStatus => _sendStatus;
    public bool Sending => _sending;
    public string InputContext => _inputContext;
    public bool InputVisible => Available && SendSupported && _settings.Danmaku.Show && _settings.Danmaku.ShowInput;
    public bool CanSend => InputVisible && _fetched && _dandanEpisode is not null && _host.Playback.IsPlaying;
    public bool SendEnabled => CanSend && !Sending;
    public string InputPlaceholder => !SendSupported
        ? ""
        : CanSend
            ? _settings.Danmaku.Source == DanmakuSourceMode.Both
                ? "发到弹弹play（最多100字）"
                : "发条弹幕（最多100字）"
            : "请先选择并加载弹弹play弹幕库";
    public string SendButtonText => Sending ? "发送中" : "发送";

    /// <summary>切换或重置输入上下文；换库/换连接按需保留草稿，换片清空。</summary>
    public void ResetInput(bool preserveDraft = false)
    {
        lock (_inputContextGate)
        {
            _inputContext = Guid.NewGuid().ToString("N");
            _nativeRequests.Clear();
        }
        _send?.Cancel();
        _send?.Dispose();
        _send = null;
        SetSending(false);
        _preserveDraft = preserveDraft;
        if (!preserveDraft) Draft = "";
        SetSendStatus("");
        Raise(nameof(InputContext));
        RefreshInput();
    }

    private void RefreshInput()
    {
        Raise(nameof(InputVisible));
        Raise(nameof(CanSend));
        Raise(nameof(SendEnabled));
        Raise(nameof(InputPlaceholder));
        // 隐藏只是外观偏好；已经主动提交的请求继续等确认，避免隐藏一瞬丢掉成功回执。
        _ = PushInputStateAsync();
    }

    internal async Task<bool> PushInputStateAsync()
    {
        if (_disposed || !_host.Playback.HeadlessPlayback) return false;
        var snapshot = _host.Playback;
        var context = _inputContext;
        try
        {
            await _inputGate.WaitAsync(_lifetime.Token).ConfigureAwait(true);
            try
            {
                if (_disposed || !_host.Playback.HeadlessPlayback
                    || !string.Equals(context, _inputContext, StringComparison.Ordinal)
                    || !_host.IsCurrentPlayback(snapshot)) return false;
                return await _host.DispatchAsync(new DanmakuCommand.InputState(
                    InputVisible, CanSend, _sending, context, _preserveDraft)).ConfigureAwait(true);
            }
            finally { _inputGate.Release(); }
        }
        catch (OperationCanceledException) { return false; }
        catch (ObjectDisposedException) { return false; }
    }

    /// <summary>发送当前草稿；集成播放页输入框入口使用。</summary>
    public Task SendAsync()
    {
        string context;
        lock (_inputContextGate) context = _inputContext;
        return SendTextAsync(_draft, context, null);
    }

    /// <summary>处理独占原生输入栏发来的发送请求，含非法正文的失败回执与请求 ID 去重。</summary>
    public async Task SendNativeAsync(string payload)
    {
        var input = DanmakuSendPayload.Parse(payload);
        if (input is null)
        {
            var envelope = DanmakuSendPayload.ParseEnvelope(payload);
            if (envelope is null || !AcceptNative(envelope.Context, envelope.RequestId)) return;
            await SendNativeResultAsync(false, "弹幕内容无效，请修改后重试。", envelope.Context, envelope.RequestId)
                .ConfigureAwait(true);
            return;
        }
        if (!AcceptNative(input.Context, input.RequestId)) return;
        await SendTextAsync(input.Text, input.Context, input.RequestId).ConfigureAwait(true);
    }

    private bool AcceptNative(string inputContext, string? requestId)
    {
        lock (_inputContextGate)
        {
            if (!string.Equals(inputContext, _inputContext, StringComparison.Ordinal)) return false;
            return requestId is null || _nativeRequests.Add(requestId);
        }
    }

    private async Task SendTextAsync(string draft, string inputContext, string? nativeRequest)
    {
        if (!AcceptNative(inputContext, null)) return;
        if (!SendEnabled || _dandanEpisode is not { } episode)
        {
            await SendNativeResultAsync(false, "请先选择并加载弹幕库，或等待当前发送结束。", inputContext, nativeRequest)
                .ConfigureAwait(true);
            return;
        }
        var snapshot = _host.Playback;
        var time = DandanPlayClient.CommentTime(snapshot.Position, _delay);
        var success = false;
        var message = "";
        _send?.Dispose();
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _send = cancellation;
        SetSending(true);
        SetSendStatus("正在发送…");
        await PushInputStateAsync().ConfigureAwait(true);
        bool Current() => string.Equals(inputContext, _inputContext, StringComparison.Ordinal)
            && _host.IsCurrentPlayback(snapshot);
        try
        {
            var text = DandanPlayClient.ValidateComment(draft, time);
            if (!Current() || !InputVisible) return;
            await _client.SendCommentAsync(episode.EpisodeId, time, text, cancellation.Token).ConfigureAwait(true);
            if (!Current()) return;
            success = true;
            message = "已发送";
            if (nativeRequest is null && string.Equals(Draft, draft, StringComparison.Ordinal)) Draft = "";
            // 只把服务确认的评论加入当前库；不为刷新本人的一条弹幕再消耗获取额度。
            _comments = _comments.Take(DanmakuComments.MaximumCount - 1)
                .Append(new DanmakuComment(time, 1, 0xFFFFFF, text)).OrderBy(comment => comment.Time).ToArray();
            RefreshHeat();
            Raise(nameof(Comments));
            await PushAsync().ConfigureAwait(true);
        }
        catch (OperationCanceledException) { message = "发送已中断，结果未确认；请勿立即重复发送。"; }
        catch (DandanPlayException error) { message = error.Message; }
        finally
        {
            if (string.Equals(inputContext, _inputContext, StringComparison.Ordinal))
            {
                SetSending(false);
                SetSendStatus(message);
                await PushInputStateAsync().ConfigureAwait(true);
                await SendNativeResultAsync(success, message, inputContext, nativeRequest).ConfigureAwait(true);
            }
            if (ReferenceEquals(_send, cancellation))
            {
                _send = null;
                cancellation.Dispose();
            }
        }
    }

    private Task<bool> SendNativeResultAsync(bool success, string message, string context, string? requestId) =>
        _disposed || requestId is null || !_host.Playback.HeadlessPlayback
            ? Task.FromResult(false)
            : _host.DispatchAsync(new DanmakuCommand.InputResult(context, requestId, success, message));

    private void SetSending(bool value)
    {
        if (_sending == value) return;
        _sending = value;
        Raise(nameof(Sending));
        Raise(nameof(SendEnabled));
        Raise(nameof(SendButtonText));
    }

    private void SetSendStatus(string value)
    {
        if (string.Equals(_sendStatus, value, StringComparison.Ordinal)) return;
        _sendStatus = value;
        Raise(nameof(SendStatus));
    }
}
