using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml.Controls;
using Momoka.Diagnostics;
using Momoka.Infrastructure;
using Momoka.MoviePilot;

namespace Momoka.Shell.ViewModels;

/// <summary>Single-subscription raw log access bound to the connection generation that opened the dialog.</summary>
public sealed partial class MoviePilotSubscriptionLogsViewModel : PageViewModel
{
    private const int LogTextLimit = 2 * 1024 * 1024;
    private MoviePilotService? _service;
    private MoviePilotSubscription? _subscription;
    private Func<bool>? _owns;
    private CancellationTokenSource? _lifetime;
    private CancellationTokenSource? _streamCancellation;
    private Task? _streamTask;

    [ObservableProperty] public partial string LogText { get; set; } = "";

    private bool Live => _lifetime is { IsCancellationRequested: false }
        && _service is { Available: true } && _subscription is { } subscription
        && _service.IsCurrentSubscription(subscription) && _owns?.Invoke() == true;

    internal void Attach(MoviePilotService service, MoviePilotSubscription subscription, Func<bool> owns)
    {
        Cancel();
        _service = service;
        _subscription = subscription;
        _owns = owns;
        _lifetime = new();
        IsReady = false;
    }

    internal async Task LoadAsync()
    {
        if (!Live || Busy) return;
        CancelStream();
        var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime!.Token);
        _streamCancellation = request;
        var token = request.Token;
        Busy = true;
        ClearNotice();
        LogText = "";
        IsReady = false;
        var connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        IProgress<bool> connectedProgress = new Progress<bool>(_ =>
        {
            if (!ReferenceEquals(_streamCancellation, request) || token.IsCancellationRequested || !Live) return;
            Busy = false;
            IsReady = true;
            connected.TrySetResult();
        });
        var progress = new Progress<string>(chunk =>
        {
            if (ReferenceEquals(_streamCancellation, request) && !token.IsCancellationRequested && Live)
                AppendLog(chunk);
        });
        _streamTask = RunStreamAsync(request, connected, () => connectedProgress.Report(true), progress);
        try
        {
            var first = await Task.WhenAny(connected.Task, _streamTask);
            if (ReferenceEquals(first, _streamTask) && !connected.Task.IsCompleted) await _streamTask;
            else await connected.Task;
        }
        catch (OperationCanceledException) { }
        catch (Exception) { /* RunStreamAsync already reports the classified, user-safe failure. */ }
    }

    private async Task RunStreamAsync(CancellationTokenSource request, TaskCompletionSource connected,
        Action connectedCallback, IProgress<string> progress)
    {
        var token = request.Token;
        try
        {
            await _service!.StreamSubscriptionLogAsync(_subscription!, connectedCallback,
                progress.Report, token);
            if (!token.IsCancellationRequested && Live)
                Notify(null, "MoviePilot 订阅日志实时连接已结束，请刷新后重新连接。", InfoBarSeverity.Warning);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { connected.TrySetCanceled(token); }
        catch (Exception error)
        {
            if (!connected.Task.IsCompleted) connected.TrySetException(error);
            if (Live && !token.IsCancellationRequested)
                Notify("读取日志失败", Failure.Describe(error), InfoBarSeverity.Warning);
        }
        finally
        {
            if (ReferenceEquals(_streamCancellation, request))
            {
                Busy = false;
                IsReady = true;
            }
            request.Dispose();
        }
    }

    private void AppendLog(string chunk)
    {
        if (chunk.Length == 0) return;
        var combined = LogText + chunk + (chunk.EndsWith('\n') ? "" : "\n");
        if (combined.Length > LogTextLimit)
        {
            var start = combined.Length - LogTextLimit;
            var lineBreak = combined.IndexOf('\n', start);
            if (lineBreak >= 0 && lineBreak + 1 < combined.Length) start = lineBreak + 1;
            combined = combined[start..];
        }
        LogText = combined;
    }

    private void CancelStream()
    {
        var stream = _streamCancellation;
        _streamCancellation = null;
        _streamTask = null;
        try { stream?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    public override Task ReloadAsync() => RefreshAsync();

    internal async Task RefreshAsync()
    {
        if (!Live) return;
        var previous = _streamTask;
        if (previous is not null)
        {
            CancelStream();
            Busy = false;
            try { await previous; }
            catch (OperationCanceledException) { }
        }
        await LoadAsync();
    }

    internal async Task<byte[]?> LoadArchiveAsync()
    {
        if (!Live || Busy) return null;
        var token = _lifetime!.Token;
        Busy = true;
        ClearNotice();
        try
        {
            var bytes = await _service!.SubscriptionLogArchiveAsync(_subscription!, token);
            return Live && !token.IsCancellationRequested ? bytes : null;
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception)
        {
            if (Live && !token.IsCancellationRequested)
                Notify("下载日志失败", "MoviePilot 暂时无法提供这条订阅的日志压缩包，请重试。", InfoBarSeverity.Warning);
            return null;
        }
        finally
        {
            if (!token.IsCancellationRequested) Busy = false;
        }
    }

    internal bool OwnsCurrentConnection => Live;

    internal void NotifyArchiveSaved() =>
        Notify("日志已保存", "订阅执行日志 ZIP 已保存到所选位置。", InfoBarSeverity.Success);

    internal void NotifyArchiveSaveFailed() =>
        Notify("保存日志失败", "无法写入所选文件，请检查目标位置后重试。", InfoBarSeverity.Warning);

    public override void Cancel()
    {
        CancelStream();
        _lifetime?.Cancel();
        _lifetime?.Dispose();
        _lifetime = null;
        _owns = null;
        LogText = "";
        Busy = false;
        base.Cancel();
    }

    public override void Dispose()
    {
        Cancel();
        base.Dispose();
    }
}
