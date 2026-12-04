using System.Net;

namespace Momoka.MoviePilot;

public sealed partial class MoviePilotService
{
    private readonly SemaphoreSlim _connectionCheck = new(1, 1);
    private SessionIdentity? _availableIdentity;
    private long _connectionGeneration;
    private long _availabilityRevision;
    private SessionIdentity? _twoFactorIdentity;
    private (bool Enabled, string Address, string Username, string ProtectedPassword) _configuration;

    private (bool, string, string, string) ReadConfiguration()
    {
        var current = _settings.MoviePilot;
        var address = MoviePilotAddress.TryNormalize(current.Url, out var normalized, out _)
            ? normalized?.AbsoluteUri ?? "" : current.Url;
        return (current.Enabled, address, current.Username?.Trim() ?? "", current.ProtectedPassword);
    }

    /// <summary>当前配置已启用，且本进程已成功连接；历史测试时间和缓存令牌都不算连接证据。</summary>
    public bool Available
    {
        get
        {
            lock (_sessionGate)
                return Enabled && _availableIdentity is { } identity && MatchesConfiguration(identity);
        }
    }

    public event EventHandler? AvailabilityChanged;

    public bool RequiresTwoFactor
    {
        get { lock (_sessionGate) return _twoFactorIdentity is { } identity && MatchesConfiguration(identity); }
    }

    /// <summary>
    /// 当前缓存会话是否超级管理员。订阅维护里「刷新订阅资源」「更新订阅元数据」是管理员入口
    /// （网页端 canAdmin），界面据此显隐；未登录、会话失效或配置已变时为 false。真正的权限仍由服务器裁决。
    /// </summary>
    public bool IsSuperUser
    {
        get
        {
            lock (_sessionGate) return Enabled && _availableIdentity is { } identity && _session is { } session
            && session.Identity == identity && MatchesConfiguration(identity) && session.Session.SuperUser;
        }
    }

    private bool MatchesConfiguration(SessionIdentity identity) =>
        identity.Generation == Interlocked.Read(ref _connectionGeneration)
        && MoviePilotAddress.TryNormalize(_settings.MoviePilot.Url, out var address, out _) && address == identity.ApiBase
        && identity.Username == (_settings.MoviePilot.Username?.Trim() ?? "")
        && identity.ProtectedPassword == _settings.MoviePilot.ProtectedPassword;

    private void OnConnectionChanged(object? sender, EventArgs args)
    {
        lock (_sessionGate)
        {
            var configuration = ReadConfiguration();
            if (_configuration == configuration) return;
            _configuration = configuration;
            _connectionGeneration++;
            _availabilityRevision++;
            _availableIdentity = null;
            _historyCapabilities = null;
            _session = null;
            _twoFactorIdentity = null;
            _transportIdentity = null;
            _imageFetcher = null;
            _lastSubscriptionMediaSearch = null;
            _subscriptionMediaSearchRevision++;
        }
        // 配置变化即使发生在未连接状态，也要通知监测方重新检查。
        AvailabilityChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SetAvailable(SessionIdentity identity, long revision, bool available)
    {
        bool changed;
        lock (_sessionGate)
        {
            if (revision != _availabilityRevision || !MatchesConfiguration(identity) || available && _twoFactorIdentity == identity) return;
            changed = (_availableIdentity is not null) != (available && Enabled);
            _availableIdentity = available && Enabled ? identity : null;
            if (!available)
            {
                _availabilityRevision++;
                _historyCapabilities = null;
            }
        }
        if (changed) AvailabilityChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>只读连通性检查；调用方控制重试周期。关闭或配置不全时不发请求。</summary>
    public async Task<bool> RefreshAvailabilityAsync(CancellationToken cancellationToken = default)
    {
        if (!Enabled) return false;
        await _connectionCheck.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!Enabled) return false;
            SessionIdentity identity;
            try { identity = CaptureIdentity(); }
            catch (MoviePilotException) { return false; }
            var revision = Interlocked.Read(ref _availabilityRevision);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            try
            {
                await CallAsync((address, token, client) => client.GetAsync(address, token, "dashboard/system", timeout.Token),
                    timeout.Token, identity).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception error) when (error is MoviePilotException or OperationCanceledException)
            {
                SetAvailable(identity, revision, false);
            }
            return Available;
        }
        finally { _connectionCheck.Release(); }
    }

    /// <summary>设置页显式测试也更新同一个连接状态，但不替用户打开开关。</summary>
    public async Task<MoviePilotStatus> TestConnectionAsync(CancellationToken cancellationToken, string? oneTimeCode = null)
    {
        var identity = CaptureIdentity();
        await _connectionCheck.WaitAsync(cancellationToken).ConfigureAwait(false);
        var revision = Interlocked.Read(ref _availabilityRevision);
        try
        {
            await _signIn.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!MatchesConfiguration(identity)) throw new OperationCanceledException(cancellationToken);
                // The candidate shares the HTTP pool, but its resource cookies belong to it until verification passes.
                var client = _client.CreateConnection(identity.ApiBase);
                var session = await client.SignInAsync(identity.ApiBase, identity.Username,
                    _credentials.GetPassword(identity.ProtectedPassword), cancellationToken, oneTimeCode).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (!MatchesConfiguration(identity)) throw new OperationCanceledException(cancellationToken);
                var status = await new MoviePilotProbe(client).ReadAsync(session, cancellationToken).ConfigureAwait(false);
                bool changed;
                lock (_sessionGate)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (revision != _availabilityRevision || !MatchesConfiguration(identity))
                        throw new OperationCanceledException(cancellationToken);
                    _session = new CachedSession(identity, session) { Client = client };
                    changed = _twoFactorIdentity is not null || (_availableIdentity is not null) != Enabled;
                    _twoFactorIdentity = null;
                    _availableIdentity = Enabled ? identity : null;
                }
                if (changed) AvailabilityChanged?.Invoke(this, EventArgs.Empty);
                return status;
            }
            finally { _signIn.Release(); }
        }
        catch (Exception error) when (error is MoviePilotException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (error is MoviePilotTwoFactorRequiredException) RequireTwoFactor(identity);
            else SetAvailable(identity, revision, false);
            throw;
        }
        finally { _connectionCheck.Release(); }
    }

    private void RequireTwoFactor(SessionIdentity identity)
    {
        lock (_sessionGate)
        {
            if (!MatchesConfiguration(identity) || _twoFactorIdentity == identity) return;
            _twoFactorIdentity = identity;
            _availableIdentity = null;
            _availabilityRevision++;
            _historyCapabilities = null;
            _session = null;
        }
        AvailabilityChanged?.Invoke(this, EventArgs.Empty);
    }

    internal static bool ConnectionFailed(Exception error) => error is MoviePilotUnreachableException
        || error is MoviePilotException { Status: HttpStatusCode.Unauthorized }
        || error is MoviePilotException { Status: >= HttpStatusCode.InternalServerError };
}
