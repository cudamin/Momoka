using Momoka.Configuration;
using Momoka.Diagnostics;

namespace Momoka.Emby;

/// <summary>所有在线服务器账号及默认管理身份；每个来源独立恢复、撤销与持有凭据。</summary>
public sealed class EmbySession : IDisposable
{
    private const string Category = "session";
    private readonly EmbyHttp _http;
    private readonly AppSettings _settings;
    private readonly SettingsStore _store;
    private readonly CredentialVault _vault;
    private readonly object _lifecycleGate = new();
    private readonly Dictionary<string, EmbySessionScope> _sources = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _attempts = new(StringComparer.Ordinal);
    private EmbySessionScope? _current;
    private long _selection;
    private bool _disposed;
    private int _pendingConnections;
    private string? _pendingSignedOut;

    public EmbySession(AppSettings settings, SettingsStore store, CredentialVault vault, DeviceIdentity device)
        : this(settings, store, vault, device, null) { }

    internal EmbySession(AppSettings settings, SettingsStore store, CredentialVault vault, DeviceIdentity device,
        HttpMessageHandler? handler)
    {
        _settings = settings;
        _store = store;
        _vault = vault;
        _http = new EmbyHttp(handler);
        Gateway = new EmbyServerGateway(_http, device);
        Device = device;
    }

    /// <summary>仅在最后一个在线来源退出时通知原单会话外壳。</summary>
    public event EventHandler<string>? SignedOut;
    public event EventHandler? SourcesChanged;

    /// <summary>同一在线身份确认了新客户端/权限快照；不代表来源增删，不触发全外壳重载。</summary>
    public event EventHandler<EmbySessionScope>? PermissionsChanged;
    public EmbyServerGateway Gateway { get; }
    public DeviceIdentity Device { get; }
    public ServerProfile? Server { get { lock (_lifecycleGate) return _current?.IdentityState.Server; } }
    public AccountProfile? Account { get { lock (_lifecycleGate) return _current?.IdentityState.Account; } }
    public bool IsSignedIn { get { lock (_lifecycleGate) return _sources.Count > 0; } }
    public EmbyConnection? Connection { get { lock (_lifecycleGate) return _current?.Client.Connection; } }
    public EmbyClient Client => Capture().Client;
    public string ServerDisplayName => Connection?.ServerName is { Length: > 0 } name ? name : Server?.Name ?? "";
    public IReadOnlyList<EmbySessionScope> Sources
    {
        get { lock (_lifecycleGate) return _sources.Values.Select(source => new EmbySessionScope(this, source.IdentityState)).ToArray(); }
    }

    public EmbySessionScope Capture()
    {
        lock (_lifecycleGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _current is { } current ? new EmbySessionScope(this, current.IdentityState)
                : throw new InvalidOperationException("尚未登录媒体服务器");
        }
    }

    /// <summary>条目已带来源时必须使用该来源，失效后绝不回退到另一个账号。</summary>
    public EmbySessionScope Capture(EmbyItem? item)
    {
        if (item?.Source is not { } source) return Capture();
        lock (_lifecycleGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!IsAvailable(source)) throw new OperationCanceledException("此媒体所属的服务器账号已退出登录");
            return source;
        }
    }

    /// <summary>服务器级入口优先选择已在线账号；当前、记住的在线账号优先，离线时才回退保存的账号。</summary>
    public AccountProfile? PreferredAccount(ServerProfile server)
    {
        lock (_lifecycleGate)
        {
            if (_current is { } current && current.ServerProfileId == server.Id && IsAvailable(current))
                return current.IdentityState.Account;
            var remembered = server.FindAccount(_settings.LastAccountId);
            var online = _sources.Values.Where(source => source.ServerProfileId == server.Id && IsAvailable(source)).ToArray();
            return online.FirstOrDefault(source => source.AccountProfileId == remembered?.Id)?.IdentityState.Account
                ?? online.OrderByDescending(source => source.IdentityState.Account.LastSignedIn).FirstOrDefault()?.IdentityState.Account
                ?? remembered
                ?? server.Accounts.OrderByDescending(account => account.LastSignedIn).FirstOrDefault();
        }
    }

    public bool SelectSource(EmbySessionScope source)
    {
        lock (_lifecycleGate)
        {
            if (!IsAvailable(source)) return false;
            ++_selection;
            SetCurrent(source);
            Persist();
        }
        PruneOthers();
        NotifySourcesChanged();
        return true;
    }

    /// <summary>
    /// 聚合模式关掉之后立刻收口：留下当前（没有当前就留第一个）在线来源，其余退出但保留已保存的令牌、
    /// 密码与自动连接。返回这次退出了几个来源。
    /// <para>
    /// 打开聚合模式不走这里 —— 那一头要的是「把已保存的账号都接回来」，是 <see cref="RestoreAllAsync"/>，
    /// 因为它要发网络请求、要能报出谁没连上，不是一次同步收口。
    /// </para>
    /// </summary>
    public int ApplyAggregateMode()
    {
        var removed = PruneOthers();
        // 来源数没变（例如只有一个在线账号）时，登录卡的动作语义仍然变了。
        NotifySourcesChanged();
        return removed;
    }

    /// <summary>
    /// 能自动登录的账号数：与打开聚合模式后的 <see cref="RestoreAllAsync"/> 用的是同一套筛选，用来告诉用户
    /// 「本该有几个上线」。有保存的令牌，或者明确允许自动连接且存了密码 —— 关掉自动连接的账号不算；
    /// 主动下线的账号算在内，因为那一档会把它们接回来。
    /// </summary>
    public int RestorableAccounts => _settings.Servers.Sum(server => server.Accounts.Count(CanAutoConnect));

    private static bool CanAutoConnect(AccountProfile account) =>
        account.AutoConnect != false && (account.HasSavedToken || account.AutoConnect == true && account.HasSavedPassword);

    /// <summary>
    /// 聚合模式下把一台服务器上的某个账号临时下线。只撤掉这次会话，令牌、密码与自动连接都留着 ——
    /// 和「退出登录」不是一回事：退出是用户说别再自动进来了，下线只是这一会儿不想让它占着一个在线来源。
    /// 下线状态写进账号（<see cref="AccountProfile.KeptOffline"/>），启动恢复跳过它，重启后仍保持下线；
    /// 再次登录成功后清除。
    /// 返回是否真的下线了一个在线来源。
    /// </summary>
    public bool TakeOffline(ServerProfile server, AccountProfile account)
    {
        var key = EmbySessionScope.CreateKey(server.Id, account.Id);
        lock (_lifecycleGate)
        {
            if (_disposed || !_sources.ContainsKey(key)) return false;
            account.KeptOffline = true;
        }
        EndSource(key, "已下线", explicitSignOut: false, keepCredentials: true);
        return true;
    }

    internal bool Aggregate => _settings.AggregateMode;

    /// <summary>
    /// 非聚合模式只留一个在线来源。挪走的是其它来源而不是当前这一条；令牌与密码留着 —— 用户只是切走了，
    /// 保存的账号还在列表里，下一次点它照常可以恢复。通知由调用方统一发一次，避免一次登录触发两轮外壳重载。
    /// </summary>
    private int PruneOthers()
    {
        if (Aggregate) return 0;
        string[] keys;
        lock (_lifecycleGate)
        {
            if (_sources.Count <= 1) return 0;
            var keep = _current?.Key ?? _sources.Keys.First();
            if (_current is null && _sources.TryGetValue(keep, out var kept)) SetCurrent(kept);
            keys = _sources.Keys.Where(key => !string.Equals(key, keep, StringComparison.Ordinal)).ToArray();
        }

        foreach (var key in keys)
            EndSource(key, "非聚合模式只保留一个在线来源", explicitSignOut: false, keepCredentials: true, notify: false);
        return keys.Length;
    }

    private (string Key, long Generation, long Selection) BeginIdentityChange(ServerProfile server, AccountProfile account, bool select)
    {
        lock (_lifecycleGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var key = EmbySessionScope.CreateKey(server.Id, account.Id);
            var generation = _attempts.GetValueOrDefault(key) + 1;
            _attempts[key] = generation;
            _pendingConnections++;
            return (key, generation, select ? ++_selection : 0);
        }
    }

    private bool CanCommit(string key, long generation) => !_disposed && _attempts.GetValueOrDefault(key) == generation;
    private static bool HasAddress(ServerProfile server, Uri apiBase) =>
        EmbyServerAddress.TryNormalize(server.Url, out var current, out _, server.ServerKind) && current == apiBase;

    public async Task SignInAsync(ServerProfile server, AccountProfile account, string password, string username,
        bool rememberPassword, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var attempt = BeginIdentityChange(server, account, true);
        try
        {
            await SignInAttemptAsync(server, account, password, username, rememberPassword, attempt, cancellationToken).ConfigureAwait(false);
        }
        finally { FinishIdentityChange(); }
    }

    private async Task SignInAttemptAsync(ServerProfile server, AccountProfile account, string password, string username,
        bool rememberPassword, (string Key, long Generation, long Selection) attempt, CancellationToken cancellationToken)
    {
        var apiBase = EmbyServerAddress.Normalize(server.Url, server.ServerKind);
        var savedKind = server.ServerKind;
        var savedId = server.ServerId;
        var connection = await Gateway.AuthenticateAsync(apiBase, username, password, cancellationToken,
            server.ServerKind, server.ServerVersion, server.ServerId).ConfigureAwait(false);
        lock (_lifecycleGate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!CanCommit(attempt.Key, attempt.Generation) || !HasAddress(server, apiBase))
                throw new OperationCanceledException("该账号的登录操作已被替代", cancellationToken);
            if (!EmbySignInIdentity.CanRetainServerBinding(savedKind, savedId, connection.ServerKind, connection.ServerId)
                || !EmbySignInIdentity.CanRetainServerBinding(server.ServerKind, server.ServerId,
                    connection.ServerKind, connection.ServerId))
                throw new EmbyApiException("服务器身份与已保存账号不一致，原账号绑定已保留，请重新添加服务器");
            // A same-product response without ID must not erase an ID another account confirmed
            // while this request was awaiting authentication. Adopt writes the shared profile.
            if (string.IsNullOrWhiteSpace(connection.ServerId) && !string.IsNullOrWhiteSpace(server.ServerId))
                connection = connection with { ServerId = server.ServerId };
            SaveCredentials(account, connection, password, rememberPassword);
            Adopt(server, account, connection, attempt.Selection);
            Persist();
        }
        PruneOthers();
        NotifySourcesChanged();
    }

    /// <summary>
    /// 当前账号在服务器上改了密码之后，把已保存的密码与新令牌一起换掉 —— 不换的话下一次自动重登还用旧密码，
    /// 结果是用户在客户端改了密码、客户端随后自己把账号退出。
    /// <para>
    /// 只动这一条来源的客户端令牌，不动管理默认；令牌为空（少数版本只回成功不回新令牌）时保留旧令牌。
    /// 未选择记住密码的账号不会被悄悄改成记住。
    /// </para>
    /// </summary>
    public void ApplyPasswordChange(EmbySessionScope scope, string newPassword, string? newAccessToken)
    {
        lock (_lifecycleGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!IsAvailable(scope)) throw new OperationCanceledException("任务所属的服务器账号已退出登录");
            var state = scope.IdentityState;
            _vault.SetPassword(state.Account, newPassword, state.Account.RememberPassword);
            if (!string.IsNullOrEmpty(newAccessToken))
            {
                _vault.SetAccessToken(state.Account, newAccessToken);
                state.Client = new EmbyClient(_http, state.Client.Connection with { AccessToken = newAccessToken });
                state.AuthenticationRevision++;
            }
            Persist();
        }
    }

    /// <summary>
    /// 飞牛改密一旦发出就按来源寿命等待确认并保存凭据，不让页面离开丢弃已提交的结果。
    /// 等待提交前仍接受页面取消；退出／删除账号或更新登录代次后不再落盘，也不复活来源。
    /// </summary>
    public async Task ChangeFnNasPasswordAsync(EmbySessionScope scope, string newPassword, CancellationToken cancellationToken)
    {
        var state = scope.IdentityState;
        using var queued = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, scope.Lifetime);
        await state.PasswordChanges.WaitAsync(queued.Token).ConfigureAwait(false);
        try
        {
            long generation;
            string savedPassword;
            lock (_lifecycleGate)
            {
                queued.Token.ThrowIfCancellationRequested();
                if (!IsAvailable(scope)) throw new OperationCanceledException("任务所属的服务器账号已退出登录");
                if (!scope.Client.Connection.IsFnNas) throw new NotSupportedException("该账号不是飞牛影视账号");
                generation = _attempts.GetValueOrDefault(scope.Key);
                savedPassword = _vault.GetPassword(state.Account);
            }

            // 页面 token 只负责「是否开始提交」。发出之后必须拿到成功确认并先保存，再决定页面要不要显示。
            await scope.ExecuteAsync(async (client, token) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var freshToken = await (client.BackendSession?.Management
                    ?? throw new NotSupportedException("该账号不是飞牛影视账号"))
                    .ChangePasswordAsync(newPassword, token).ConfigureAwait(false);
                lock (_lifecycleGate)
                {
                    if (!CanCommit(scope.Key, generation) || !IsAvailable(scope)
                        || _vault.GetPassword(state.Account) != savedPassword || !HasAddress(state.Server, client.Connection.ApiBase))
                        throw new OperationCanceledException("密码提交所属的登录身份已改变");
                    ApplyPasswordChange(scope, newPassword, freshToken);
                }
            }, scope.Lifetime).ConfigureAwait(false);
        }
        finally { state.PasswordChanges.Release(); }
    }

    public Task<bool> TryRestoreAsync(ServerProfile server, AccountProfile account, CancellationToken cancellationToken) =>
        TryRestoreAsync(server, account, true, cancellationToken);

    /// <summary>
    /// 恢复允许自动连接的账号。聚合模式恢复所有来源；非聚合模式只恢复一个（上次那一个优先）。
    /// <para>
    /// <paramref name="includeOffline"/> 默认 false：启动恢复跳过用户主动「下线」的账号，让下线状态跨重启保留；
    /// 用户重新打开聚合模式时传 true，把保存的账号（包括之前下线的）都接回来 —— 那是一次明确的「全部连上」。
    /// </para>
    /// </summary>
    public async Task<int> RestoreAllAsync(CancellationToken cancellationToken, bool includeOffline = false)
    {
        var lastServer = _settings.LastServerId;
        var lastAccount = _settings.LastAccountId;
        var accounts = _settings.Servers.SelectMany(server => server.Accounts
            .Where(account => CanAutoConnect(account) && (includeOffline || !account.KeptOffline))
            .Select(account => (Server: server, Account: account))).ToArray();

        if (!Aggregate)
        {
            // 上次用的那一个先试；它连不上就按最近登录次序再试下一个，直到有一个上线。
            var order = accounts
                .OrderByDescending(entry => entry.Server.Id == lastServer)
                .ThenByDescending(entry => entry.Account.Id == lastAccount)
                .ThenByDescending(entry => entry.Account.LastSignedIn)
                .ToArray();
            foreach (var target in order)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    if (await TryRestoreAsync(target.Server, target.Account, true, cancellationToken).ConfigureAwait(false)) break;
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
                catch (EmbyApiException error) { Log.Warn(Category, "恢复账号失败，尝试下一个", error); }
            }
            PruneOthers();
            NotifySourcesChanged();
            return Sources.Count;
        }

        long selection;
        lock (_lifecycleGate) selection = _selection;
        await Task.WhenAll(accounts.Select(async entry =>
        {
            try { await TryRestoreAsync(entry.Server, entry.Account, false, cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
            catch (EmbyApiException error) { Log.Warn(Category, "恢复一个来源失败，继续连接其他来源", error); }
        })).ConfigureAwait(false);
        lock (_lifecycleGate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_selection == selection && lastServer is not null && lastAccount is not null
                && _sources.TryGetValue(EmbySessionScope.CreateKey(lastServer, lastAccount), out var preferred))
                SetCurrent(preferred);
            Persist();
        }
        NotifySourcesChanged();
        return Sources.Count;
    }

    private async Task<bool> TryRestoreAsync(ServerProfile server, AccountProfile account, bool select, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EmbySessionScope? online;
        lock (_lifecycleGate)
        {
            _sources.TryGetValue(EmbySessionScope.CreateKey(server.Id, account.Id), out online);
            if (online is not null && !HasAddress(server, online.Connection.ApiBase)) online = null;
        }
        if (online is not null) return !select || SelectSource(online);
        var attempt = BeginIdentityChange(server, account, select);
        try { return await RestoreAttemptAsync(server, account, attempt, cancellationToken).ConfigureAwait(false); }
        finally { FinishIdentityChange(); }
    }

    private async Task<bool> RestoreAttemptAsync(ServerProfile server, AccountProfile account,
        (string Key, long Generation, long Selection) attempt, CancellationToken cancellationToken)
    {
        string savedAddress;
        string? savedToken;
        string token;
        string userId;
        string username;
        EmbyConnection originalConnection;
        lock (_lifecycleGate)
        {
            savedToken = account.ProtectedAccessToken;
            token = _vault.GetAccessToken(account);
            userId = account.UserId;
            username = account.Username;
            if (userId.Length == 0 || (!account.HasSavedPassword && token.Length == 0)) return false;
            savedAddress = server.Url;
            if (!EmbyServerAddress.TryNormalize(savedAddress, out var apiBase, out _, server.ServerKind)) return false;
            originalConnection = new EmbyConnection(apiBase, token, userId, username, server.Name, Device)
            {
                ServerKind = server.ServerKind,
                ServerVersion = server.ServerVersion,
                ServerId = server.ServerId
            };
        }
        var connection = originalConnection;
        // 在发送令牌前纠正旧配置认错的产品；成功探测的原始入口才决定反代路径。
        try { connection = await ResolveRestoreConnectionAsync(savedAddress, connection, cancellationToken).ConfigureAwait(false); }
        catch (EmbyApiException error)
        {
            Log.Warn(Category, "无法确认保存的媒体服务器身份", error);
            return false;
        }
        var expectedConnection = connection;
        // 同服另一账号可先写回已经确认的产品与入口；用户改成第三种绑定仍拒绝迟到结果。
        bool HasRestoreBinding() => Matches(originalConnection) || Matches(expectedConnection);
        bool Matches(EmbyConnection expected) => server.ServerKind == expected.ServerKind
            && string.Equals(server.ServerId, expected.ServerId, StringComparison.Ordinal)
            && HasAddress(server, expected.ApiBase);
        if (token.Length > 0)
        {
            try
            {
                var candidate = new EmbyClient(_http, connection);
                if (connection.IsProbedProduct)
                {
                    var current = await InvokeAsync(candidate, static (client, ct) => client.GetCurrentUserAsync(ct), cancellationToken).ConfigureAwait(false);
                    if (!string.Equals(current.Id, userId, StringComparison.Ordinal)) return false;
                    connection = connection with
                    {
                        IsAdministrator = current.Policy?.IsAdministrator,
                        CanTranscodeVideo = current.Policy?.EnableVideoPlaybackTranscoding,
                        CanManageSubtitles = current.Policy?.ToPermissions(connection.ServerKind).CanManageSubtitles,
                        CanManageCollections = current.Policy?.ToPermissions(connection.ServerKind).CanManageCollections,
                        CanConvertMedia = current.Policy?.ToPermissions(connection.ServerKind).CanConvertMedia,
                        CanUploadSubtitles = current.Policy?.ToPermissions(connection.ServerKind).CanUploadSubtitles
                    };
                    candidate = new EmbyClient(_http, connection);
                }
                var views = await InvokeAsync(candidate, static (client, ct) => client.GetViewsAsync(ct), cancellationToken).ConfigureAwait(false);
                lock (_lifecycleGate)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!CanCommit(attempt.Key, attempt.Generation) || !HasRestoreBinding()) return false;
                    var source = Adopt(server, account, connection, attempt.Selection);
                    source.IdentityState.RestoredViews = source.Bind(views);
                    Persist();
                }
                PruneOthers();
                NotifySourcesChanged();
                return true;
            }
            catch (EmbyTokenExpiredException)
            {
                lock (_lifecycleGate)
                {
                    if (!CanCommit(attempt.Key, attempt.Generation) || !HasRestoreBinding()) return false;
                    if (account.ProtectedAccessToken == savedToken) _vault.ClearAccessToken(account);
                    Persist();
                }
            }
            catch (EmbyApiException error)
            {
                Log.Warn(Category, "无法使用保存的令牌恢复登录", error);
                return false;
            }
        }
        string password;
        bool remember;
        lock (_lifecycleGate)
        {
            if (!CanCommit(attempt.Key, attempt.Generation) || !HasRestoreBinding() || !account.HasSavedPassword) return false;
            password = _vault.GetPassword(account);
            remember = account.RememberPassword;
        }
        // 预期身份来自原入口的匿名确认，已经包含合法的旧 Emby → Jellyfin 产品/路径纠正。
        // 密码登录返回的新连接只能更换凭据，不能把恢复变成另一台服务器或另一账号的登录。
        try
        {
            connection = await Gateway.AuthenticateAsync(connection.ApiBase, username, password, cancellationToken,
                connection.ServerKind, connection.ServerVersion, connection.ServerId).ConfigureAwait(false);
            lock (_lifecycleGate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!CanCommit(attempt.Key, attempt.Generation) || !HasRestoreBinding()
                    || !connection.IsSameIdentityAs(expectedConnection)
                    // 通用同身份规则兼容旧配置缺 ID；自动恢复不能丢掉这次已经确认的服务器 ID。
                    || expectedConnection.ServerId is { Length: > 0 } expectedId
                        && !string.Equals(connection.ServerId, expectedId, StringComparison.Ordinal)) return false;
                SaveCredentials(account, connection, password, remember);
                Adopt(server, account, connection, attempt.Selection);
                Persist();
            }
            PruneOthers();
            NotifySourcesChanged();
            return true;
        }
        catch (EmbyApiException error)
        {
            Log.Warn(Category, "使用保存的密码自动登录失败", error);
            return false;
        }
    }

    public List<EmbyItem>? TakeRestoredViews(EmbySessionScope? source = null)
    {
        lock (_lifecycleGate)
        {
            source ??= _current;
            if (source is null || !IsAvailable(source)) return null;
            var views = source.IdentityState.RestoredViews;
            source.IdentityState.RestoredViews = null;
            return views;
        }
    }

    public Task<T> ExecuteAsync<T>(Func<EmbyClient, CancellationToken, Task<T>> operation, CancellationToken cancellationToken) =>
        ExecuteWithSourceAsync(Capture(), operation, cancellationToken);

    public Task ExecuteAsync(Func<EmbyClient, CancellationToken, Task> operation, CancellationToken cancellationToken) =>
        ExecuteAsync(async (client, token) => { await operation(client, token).ConfigureAwait(false); return true; }, cancellationToken);

    internal EmbyConnection CurrentConnection(EmbySessionScope scope)
    {
        lock (_lifecycleGate)
        {
            if (!IsAvailable(scope)) throw new OperationCanceledException("实时通道所属来源已退出");
            return scope.Client.Connection;
        }
    }

    internal (bool? IsAdministrator, long Revision) CurrentPermissions(EmbySessionScope scope)
    {
        lock (_lifecycleGate)
            return IsAvailable(scope) ? (scope.Client.Connection.IsAdministrator, scope.IdentityState.PermissionRevision) : (null, -1);
    }

    /// <summary>只确认同代次的库管理权限；调用方发布缓存后在锁外通知，不改变令牌或播放连接。</summary>
    /// <param name="administrator">非空且 <paramref name="confirmAdministrator"/> 为真时一并确认账号管理员位（飞牛 is_admin）。</param>
    internal long ConfirmCollectionPermission(EmbySessionScope source, bool? allowed, long revision,
        bool? uploadSubtitles = null, bool confirmUpload = false, bool? administrator = null, bool confirmAdministrator = false,
        bool? transcodeVideo = null, bool? conversion = null, bool confirmConversion = false)
    {
        lock (_lifecycleGate)
        {
            if (!IsAvailable(source) || source.IdentityState.PermissionRevision != revision) return -1;
            var connection = source.Client.Connection;
            var upload = confirmUpload ? uploadSubtitles : connection.CanUploadSubtitles;
            var convert = confirmConversion ? conversion : connection.CanConvertMedia;
            var admin = confirmAdministrator ? administrator : connection.IsAdministrator;
            var transcode = transcodeVideo ?? connection.CanTranscodeVideo;
            if (connection.CanManageCollections == allowed && connection.CanUploadSubtitles == upload
                && connection.IsAdministrator == admin && connection.CanTranscodeVideo == transcode
                && connection.CanConvertMedia == convert) return revision;
            source.IdentityState.Client = new EmbyClient(_http, connection with
            {
                CanManageCollections = allowed,
                CanTranscodeVideo = transcode,
                CanUploadSubtitles = upload,
                CanConvertMedia = convert,
                IsAdministrator = admin
            });
            source.IdentityState.PermissionRevision++;
            return source.IdentityState.PermissionRevision;
        }
    }

    /// <summary>
    /// 替换同一在线身份的确认快照。
    /// 捕获 Scope 的 Connection 与 Lifetime 不变，执行请求仍按原身份取得最新客户端。
    /// </summary>
    internal EmbyClient ReplaceClient(EmbySessionScope scope, EmbyConnection connection) =>
        ReplaceConfirmedClient(scope, connection, authenticated: false);

    private EmbyClient ReplaceConfirmedClient(EmbySessionScope scope, EmbyConnection connection, bool authenticated)
    {
        lock (_lifecycleGate)
        {
            if (!IsAvailable(scope)) throw new OperationCanceledException("权限快照所属来源已退出");
            var previous = scope.Client.Connection;
            if (!previous.IsSameIdentityAs(connection))
                throw new InvalidOperationException("权限更新不能替换服务器账号身份");
            var state = scope.IdentityState;
            state.Client = new EmbyClient(_http, connection);
            // A successful login may return the same token.
            if (authenticated || !string.Equals(previous.AccessToken, connection.AccessToken, StringComparison.Ordinal))
                state.AuthenticationRevision++;
            state.PermissionRevision++;
            return state.Client;
        }
    }

    internal bool IsCurrent(EmbySessionScope scope) { lock (_lifecycleGate) return IsAvailable(scope) && ReferenceEquals(_current?.IdentityState, scope.IdentityState); }
    internal bool IsAvailable(EmbySessionScope scope)
    {
        lock (_lifecycleGate)
            return !_disposed && _sources.TryGetValue(scope.Key, out var source)
                && ReferenceEquals(source.IdentityState, scope.IdentityState) && !scope.Lifetime.IsCancellationRequested;
    }

    internal async Task<T> ExecuteAsync<T>(EmbySessionScope scope, Func<EmbyClient, CancellationToken, Task<T>> operation, CancellationToken cancellationToken)
    {
        lock (_lifecycleGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!IsAvailable(scope)) throw new OperationCanceledException("已退出捕获的登录会话");
        }
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, scope.Lifetime);
        var result = await ExecuteWithSourceAsync(scope, operation, lifetime.Token).ConfigureAwait(false);
        lifetime.Token.ThrowIfCancellationRequested();
        return result;
    }

    private async Task<T> ExecuteWithSourceAsync<T>(EmbySessionScope scope, Func<EmbyClient, CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken)
    {
        var readRevision = scope.UserStateRevision;
        long permissionRevision;
        long authenticationRevision;
        EmbyClient client;
        lock (_lifecycleGate)
        {
            permissionRevision = scope.PermissionRevision;
            authenticationRevision = scope.IdentityState.AuthenticationRevision;
            client = scope.Client;
        }
        T result;
        try { result = await InvokeAsync(client, operation, cancellationToken).ConfigureAwait(false); }
        catch (EmbyTokenExpiredException)
        {
            var fresh = await TryReauthenticateAsync(scope, client, authenticationRevision, cancellationToken).ConfigureAwait(false);
            if (fresh is null) throw;
            cancellationToken.ThrowIfCancellationRequested();
            lock (_lifecycleGate)
            {
                if (!_sources.TryGetValue(scope.Key, out var current) || !IsAvailable(current)
                    || !current.Client.Connection.IsSameIdentityAs(client.Connection))
                    throw new OperationCanceledException("重新登录所属的服务器账号已改变");
                // Session-level requests may follow a manual login of the same account. The scoped
                // overload still owns the old lifetime, and its operation guards retain old ownership.
                // Bind the retry to the identity that sends it, never to the exited source or a later login.
                if (!ReferenceEquals(current.IdentityState, scope.IdentityState)) readRevision = current.UserStateRevision;
                scope = new EmbySessionScope(this, current.IdentityState);
                fresh = current.Client;
                permissionRevision = scope.PermissionRevision;
            }
            result = await InvokeAsync(fresh, operation, cancellationToken).ConfigureAwait(false);
        }
        scope.ThrowIfUnavailable();
        return scope.Bind(result, readRevision, permissionRevision);
    }

    private static async Task<T> InvokeAsync<T>(EmbyClient client, Func<EmbyClient, CancellationToken, Task<T>> operation, CancellationToken cancellationToken)
    {
        try { return await operation(client, cancellationToken).ConfigureAwait(false); }
        catch (MediaBackendException error) { throw error.Translate(); }
    }

    // Called under the lifecycle lock. Permission probes can replace Client while retaining authentication.
    private bool HasAuthentication(EmbySessionScope scope, long revision) =>
        IsAvailable(scope) && scope.IdentityState.AuthenticationRevision == revision;

    private EmbyClient? ReplacementClient(EmbySessionScope scope, EmbyClient stale, long authenticationRevision) =>
        _sources.TryGetValue(scope.Key, out var current) && IsAvailable(current)
            && !HasAuthentication(scope, authenticationRevision)
            && current.Client.Connection.IsSameIdentityAs(stale.Connection) ? current.Client : null;

    private async Task<EmbyClient?> TryReauthenticateAsync(EmbySessionScope scope, EmbyClient stale, long authenticationRevision,
        CancellationToken cancellationToken)
    {
        var state = scope.IdentityState;
        await state.Reauthentication.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string password;
            string savedPassword;
            long generation;
            lock (_lifecycleGate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!HasAuthentication(scope, authenticationRevision)) return ReplacementClient(scope, stale, authenticationRevision);
                generation = _attempts.GetValueOrDefault(scope.Key);
                savedPassword = state.Account.ProtectedPassword;
                password = _vault.GetPassword(state.Account);
            }
            if (savedPassword.Length == 0)
            {
                EndSource(scope.Key, "登录状态已过期，请重新登录", (scope, authenticationRevision, generation), explicitSignOut: false);
                return null;
            }
            EmbyConnection connection;
            try
            {
                connection = await Gateway.AuthenticateAsync(stale.Connection.ApiBase, stale.Connection.UserName, password, cancellationToken,
                    stale.Connection.ServerKind, stale.Connection.ServerVersion, stale.Connection.ServerId).ConfigureAwait(false);
            }
            catch (Exception error)
            {
                lock (_lifecycleGate)
                {
                    if (!CanCommit(scope.Key, generation) || !HasAuthentication(scope, authenticationRevision))
                        return ReplacementClient(scope, stale, authenticationRevision);
                }
                if (error is not EmbyApiException) throw;
                Log.Warn(Category, "一个来源自动重新登录失败", error);
                // 明确拒绝凭据才撤销来源。网络、超时、403 或服务故障并不能证明密码无效，保留以便重试。
                if (error is not EmbyAuthenticationException and not EmbyTokenExpiredException) throw;
                EndSource(scope.Key, "登录状态已过期，请重新登录", (scope, authenticationRevision, generation), explicitSignOut: false);
                return null;
            }
            EmbyClient? replacement = null;
            lock (_lifecycleGate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!CanCommit(scope.Key, generation) || !HasAuthentication(scope, authenticationRevision))
                    return ReplacementClient(scope, stale, authenticationRevision);
                if (!HasAddress(state.Server, stale.Connection.ApiBase) || state.Account.ProtectedPassword != savedPassword) return null;
                if (connection.IsSameIdentityAs(stale.Connection))
                {
                    SaveCredentials(state.Account, connection, password, state.Account.RememberPassword);
                    replacement = ReplaceConfirmedClient(scope, connection, authenticated: true);
                    Persist();
                }
            }
            if (replacement is not null)
            {
                NotifyPermissionsChanged(scope);
                return replacement;
            }
            EndSource(scope.Key, "登录状态已过期，请重新登录", (scope, authenticationRevision, generation), explicitSignOut: false);
            return null;
        }
        finally { state.Reauthentication.Release(); }
    }

    private async Task<EmbyConnection> ResolveRestoreConnectionAsync(string address, EmbyConnection connection,
        CancellationToken cancellationToken)
    {
        PublicSystemInfo info;
        try
        {
            // A saved FnMusic profile may still contain the NAS gateway root. Probe its normalized
            // music mount directly so an independently installed video application cannot replace it.
            info = connection.IsFnMusic
                ? await (MediaBackends.Provider.Authentication(MediaServerKind.FnMusic, _http, connection.Device)
                    ?? throw new NotSupportedException("当前服务器不支持飞牛音乐"))
                    .DetectAsync(connection.ApiBase.AbsoluteUri, cancellationToken).ConfigureAwait(false)
                : connection.IsProbedProduct
                ? await Gateway.DetectAsync(address, cancellationToken).ConfigureAwait(false)
                : await Gateway.DetectEmbyFamilyAsync(address, cancellationToken).ConfigureAwait(false);
        }
        catch (EmbyApiException error) when (!connection.IsProbedProduct)
        {
            // 正确的 Emby 仍允许公开信息暂不可用；其他产品恢复令牌必须确认服务器身份。
            Log.Warn(Category, "无法读取 Emby 公开信息，先用本地记住的连接", error);
            return connection;
        }

        var changedProduct = info.ServerKind != connection.ServerKind;
        if (info.ApiBase is null || !EmbyHttpRedirect.SameOrigin(connection.ApiBase, info.ApiBase)
            || connection.IsProbedProduct && (changedProduct || info.ApiBase != connection.ApiBase)
            || !connection.IsProbedProduct && info.ServerKind is not (MediaServerKind.Emby or MediaServerKind.Jellyfin)
            || connection.ServerId is { Length: > 0 } knownId
                && (info.Id is { Length: > 0 } id ? knownId != id : changedProduct))
            throw new EmbyApiException("保存的媒体服务器身份已改变，请重新确认连接地址");
        if (changedProduct)
            Log.Info(Category, $"保存的服务器类型是 {connection.ServerKind}，服务器实为 {info.ServerKind}，按确认入口纠正");
        return connection with
        {
            ApiBase = EmbyServerAddress.Rebase(connection.ApiBase, connection.ServerKind, info.ServerKind, info.ApiBase),
            ServerKind = info.ServerKind,
            ServerName = info.ServerName is { Length: > 0 } name ? name : connection.ServerName,
            ServerVersion = info.Version ?? connection.ServerVersion,
            // 同产品的公开信息可以不带 ID，但不能用空串擦掉已保存的已知身份。
            ServerId = info.Id is { Length: > 0 } confirmedId ? confirmedId : connection.ServerId
        };
    }

    private void SaveCredentials(AccountProfile account, EmbyConnection connection, string password, bool remember)
    {
        account.Username = connection.UserName;
        account.UserId = connection.UserId;
        account.LastSignedIn = DateTimeOffset.Now;
        account.AutoConnect = true;
        _vault.SetAccessToken(account, connection.AccessToken);
        _vault.SetPassword(account, password, remember);
    }

    // 所有调用方都持有生命周期锁。一个账号的新令牌共享给已捕获的来源，不改变管理默认。
    private EmbySessionScope Adopt(ServerProfile server, AccountProfile account, EmbyConnection connection, long selection)
    {
        if (connection.ServerName.Length > 0 && server.HasPlaceholderName) server.Name = connection.ServerName;
        if (server.ServerKind != connection.ServerKind)
            server.Url = EmbyServerAddress.ToDisplayString(connection.ApiBase, connection.ServerKind);
        server.ServerKind = connection.ServerKind;
        server.ServerVersion = connection.ServerVersion;
        server.ServerId = connection.ServerId;
        account.AutoConnect = true;
        // 连上了就是「不再保持下线」：显式登录或用户重新打开聚合模式后接回，都会走到这里。
        account.KeptOffline = false;
        var key = EmbySessionScope.CreateKey(server.Id, account.Id);
        if (_sources.TryGetValue(key, out var existing) && existing.Client.Connection.IsSameIdentityAs(connection))
        {
            ReplaceConfirmedClient(existing, connection, authenticated: true);
            existing.IdentityState.RestoredViews = null;
        }
        else
        {
            if (existing is not null) CancelLifetime(existing.IdentityState.Lifetime);
            existing = new EmbySessionScope(this, new EmbySessionScope.Identity(new EmbyClient(_http, connection), server, account));
            _sources[key] = existing;
        }
        if (_current is null || selection != 0 && selection == _selection) SetCurrent(existing);
        return existing;
    }

    private void SetCurrent(EmbySessionScope source)
    {
        _current = _sources[source.Key];
        _settings.Remember(source.IdentityState.Server, source.IdentityState.Account);
    }

    public void SignOut()
    {
        string? key;
        lock (_lifecycleGate)
        {
            key = _current?.Key;
            if (key is null)
            {
                foreach (var pending in _attempts.Keys.ToArray()) _attempts[pending]++;
                _selection++;
                return;
            }
        }
        EndSource(key, "已退出登录");
    }

    public void SignOut(ServerProfile server, AccountProfile account) =>
        EndSource(EmbySessionScope.CreateKey(server.Id, account.Id), "已退出登录", account: account);

    public void SignOutServer(ServerProfile server)
    {
        foreach (var account in server.Accounts.ToArray()) SignOut(server, account);
    }

    private void EndSource(string key, string reason, (EmbySessionScope Source, long Revision, long Generation)? expected = null,
        bool explicitSignOut = true, AccountProfile? account = null, bool keepCredentials = false, bool notify = true)
    {
        EmbySessionScope? removed;
        bool last;
        lock (_lifecycleGate)
        {
            if (_disposed) return;
            _sources.TryGetValue(key, out removed);
            if (expected is { } authentication
                && (!CanCommit(key, authentication.Generation) || !HasAuthentication(authentication.Source, authentication.Revision))) return;
            _attempts[key] = _attempts.GetValueOrDefault(key) + 1;
            account ??= removed?.IdentityState.Account;
            if (account is not null && !keepCredentials)
            {
                _vault.ClearAccessToken(account);
                if (explicitSignOut)
                {
                    account.AutoConnect = false;
                    // 退出登录比「下线」更强，留着旧标记只会让菜单把已注销账号写成「下线」。
                    account.KeptOffline = false;
                }
            }
            _sources.Remove(key);
            if (ReferenceEquals(_current, removed) && removed is not null)
            {
                _current = _sources.Values.FirstOrDefault();
                if (_current is not null) SetCurrent(_current);
            }
            last = removed is not null && _sources.Count == 0;
            if (last && _pendingConnections > 0)
            {
                _pendingSignedOut = reason;
                last = false;
            }
            Persist();
        }
        if (removed is not null) CancelLifetime(removed.IdentityState.Lifetime);
        if (notify) NotifySourcesChanged();
        if (last) NotifySignedOut(reason);
    }

    private void FinishIdentityChange()
    {
        string? reason;
        lock (_lifecycleGate)
        {
            _pendingConnections--;
            reason = _pendingConnections == 0 && _sources.Count == 0 ? _pendingSignedOut : null;
            if (_pendingConnections == 0) _pendingSignedOut = null;
        }
        if (reason is not null) NotifySignedOut(reason);
    }

    internal void NotifyPermissionsChanged(EmbySessionScope source)
    {
        if (PermissionsChanged is not { } changed) return;
        foreach (EventHandler<EmbySessionScope> subscriber in changed.GetInvocationList())
        {
            try { subscriber(this, source); }
            catch (Exception error) { Log.Warn(Category, "权限变更通知失败", error); }
        }
    }

    private void NotifySourcesChanged()
    {
        if (SourcesChanged is not { } changed) return;
        foreach (EventHandler subscriber in changed.GetInvocationList())
        {
            try { subscriber(this, EventArgs.Empty); }
            catch (Exception error) { Log.Warn(Category, "来源变更通知失败", error); }
        }
    }

    private void NotifySignedOut(string reason)
    {
        if (SignedOut is not { } signedOut) return;
        foreach (EventHandler<string> subscriber in signedOut.GetInvocationList())
        {
            try { subscriber(this, reason); }
            catch (Exception error) { Log.Warn(Category, "退出登录通知失败", error); }
        }
    }

    private static void CancelLifetime(CancellationTokenSource lifetime)
    {
        try { lifetime.Cancel(); }
        catch (AggregateException error) { Log.Warn(Category, "撤销来源时回调失败", error); }
        finally { lifetime.Dispose(); }
    }

    private void Persist()
    {
        try { _store.Save(_settings); }
        catch (Exception error) { Log.Warn(Category, "保存登录设置失败", error); }
    }

    public void Dispose()
    {
        EmbySessionScope[] sources;
        lock (_lifecycleGate)
        {
            if (_disposed) return;
            _disposed = true;
            sources = _sources.Values.ToArray();
            _sources.Clear();
            _current = null;
        }
        try { foreach (var source in sources) CancelLifetime(source.IdentityState.Lifetime); }
        finally { _http.Dispose(); }
    }
}
