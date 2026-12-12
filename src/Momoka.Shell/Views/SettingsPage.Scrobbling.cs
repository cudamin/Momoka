using Microsoft.Extensions.DependencyInjection;
using Momoka.Scrobbling;

namespace Momoka.Shell.Views;

public sealed partial class SettingsPage
{
    private ScrobblingService? _scrobblingService;
    private Action? _scrobblingChanged;
    private CancellationTokenSource? _scrobblingCheck;
    private Action? _dismissScrobblingRecords;

    private void AttachScrobblingForVisit(ScrobblingService service)
    {
        ViewModel.UseScrobbling(service, VerifyScrobblingAsync);
        ViewModel.UseScrobblingRecords(() => _ = ShowScrobblingRecordsAsync());
        WatchScrobbling();
        _ = VerifyScrobblingAsync();
    }

    private void WatchScrobbling()
    {
        StopScrobblingMonitoring();
        if (_request is not { } request) return;
        var activity = _activityToken;
        var service = request.Services.GetRequiredService<ScrobblingService>();
        _scrobblingService = service;
        _scrobblingChanged = () => DispatcherQueue.TryEnqueue(() =>
        {
            if (_activity.IsCurrent(activity) && ReferenceEquals(_scrobblingService, service)) ViewModel.RefreshScrobblingRows();
        });
        service.Changed += _scrobblingChanged;
    }

    private void StopScrobblingMonitoring()
    {
        _scrobblingCheck?.Cancel();
        _scrobblingCheck?.Dispose();
        _scrobblingCheck = null;
        if (_scrobblingService is { } service && _scrobblingChanged is { } changed) service.Changed -= changed;
        _scrobblingService = null;
        _scrobblingChanged = null;
    }

    private void DismissScrobblingRecords()
    {
        var dismiss = _dismissScrobblingRecords;
        _dismissScrobblingRecords = null;
        dismiss?.Invoke();
    }

    private async Task VerifyScrobblingAsync()
    {
        if (_request is not { } request || !_activity.IsCurrent(_activityToken)) return;
        _scrobblingCheck?.Cancel();
        _scrobblingCheck?.Dispose();
        var check = CancellationTokenSource.CreateLinkedTokenSource(_activityToken);
        _scrobblingCheck = check;
        try { await request.Services.GetRequiredService<ScrobblingService>().CheckConnectionsAsync(check.Token); }
        catch (OperationCanceledException) { }
        finally
        {
            if (ReferenceEquals(_scrobblingCheck, check)) _scrobblingCheck = null;
            check.Dispose();
        }
    }
}
