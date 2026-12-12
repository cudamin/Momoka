using System.Net;

namespace Momoka.Scrobbling;

public sealed partial class ScrobblingService
{
    private int _bangumiConnection;
    private long _connectionRevision;
    private readonly object _connectionGate = new();

    public ScrobblingConnectionState BangumiConnection => (ScrobblingConnectionState)Volatile.Read(ref _bangumiConnection);

    private void ResetConnections()
    {
        lock (_connectionGate)
        {
            _connectionRevision++;
            Volatile.Write(ref _bangumiConnection, (int)ScrobblingConnectionState.Unchecked);
        }
    }

    /// <summary>Read-only checks owned by the settings visit and captured configuration. Never changes a collection.</summary>
    public async Task CheckConnectionsAsync(CancellationToken cancellationToken)
    {
        if (_disposed) return;
        var snapshot = Volatile.Read(ref _snapshot);
        long revision;
        lock (_connectionGate) revision = ++_connectionRevision;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, snapshot.Cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(25));
        bool Current() => !_disposed && revision == Volatile.Read(ref _connectionRevision)
            && ReferenceEquals(snapshot, Volatile.Read(ref _snapshot));
        void Publish(ScrobblingConnectionState state)
        {
            lock (_connectionGate)
            {
                if (!Current()) return;
                Volatile.Write(ref _bangumiConnection, (int)state);
            }
            try { Changed?.Invoke(); } catch (Exception) { /* Optional presentation only. */ }
        }
        if (!snapshot.Bangumi) return;
        if (snapshot.Token.Length == 0)
        {
            Publish(ScrobblingConnectionState.MissingCredential);
            return;
        }
        Publish(ScrobblingConnectionState.Checking);
        try
        {
            deadline.Token.ThrowIfCancellationRequested();
            await _bangumi.CheckAccessAsync(_protector.Unprotect(snapshot.Token), deadline.Token).ConfigureAwait(false);
            deadline.Token.ThrowIfCancellationRequested();
            Publish(ScrobblingConnectionState.Connected);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || snapshot.Cancellation.IsCancellationRequested)
        {
            Publish(ScrobblingConnectionState.Unchecked);
        }
        catch (HttpRequestException exception) when (exception.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            Publish(ScrobblingConnectionState.SignedOut);
        }
        catch (Exception) { Publish(ScrobblingConnectionState.Failed); }
    }
}
