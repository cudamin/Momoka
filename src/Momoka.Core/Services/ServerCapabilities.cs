using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Media;
using Momoka.Plex;

namespace Momoka.Services;

/// <summary>
/// What the server can do, asked once and remembered. Today that is its version, which the sort menu
/// needs because one key exists from 4.7.3 onwards, and whether the signed-in account may administer it;
/// anything else the client has to ask permission for belongs here too rather than in a page.
/// </summary>
public interface IServerCapabilities
{
    MediaServerKind ServerKind => MediaServerKind.Emby;
    bool IsConnected => true;

    /// <summary>
    /// 主界面现在是哪一套服务端界面。只有一台服务器在线时按那台的产品定，没有或两台以上是通用界面
    /// （同一台服务器的多个账号仍算一台）。设置页据此决定服务端管理入口在不在，外壳据此告诉用户当前界面。
    /// </summary>
    ServerInterfaceFlavor InterfaceFlavor => ServerAccess.InterfaceFor(ServerKind);
    /// <summary>
    /// The server's version, once <see cref="ProbeAsync"/> has answered, and null until then.
    /// </summary>
    Version? ServerVersion { get; }

    /// <summary>
    /// Whether the signed-in account may administer this server. Null means unknown. Jellyfin
    /// administration requires a confirmed true value; unknown permission must not expose its controls.
    /// </summary>
    bool? IsAdministrator { get; }

    /// <summary>
    /// 某个在线来源当前确认的「更多」菜单权限。未知时返回全 null（入口照旧显示，由服务器最终拒绝）。
    /// 默认实现给假实现和旧测试留一条未知路；真实服务在 <see cref="ServerCapabilities"/>。
    /// </summary>
    ItemMenuPermissions PermissionsFor(string sourceKey) => default;

    /// <summary>
    /// 某个在线 Plex 来源已确认的「更多」菜单能力快照；未知、探测失败或非 Plex 返回 null，
    /// 菜单保持旧基线，不凭空放开新入口。默认实现给假实现和旧测试留一条空路。
    /// </summary>
    PlexMenuCapabilities? PlexMenuFor(string sourceKey) => null;

    /// <summary>
    /// 服务器插件贡献的管理页（Emby 主菜单里的 Cinema Intros、DLNA，Jellyfin 的插件配置页）。产品或连接
    /// 模式不适用的时候给空表；失败也静默，设置左栏保留固定条目。默认实现给假实现和旧测试留一条空路。
    /// </summary>
    Task<IReadOnlyList<ServerSettingsPluginPage>> GetAdminMenuPagesAsync(CancellationToken token = default) =>
        Task.FromResult<IReadOnlyList<ServerSettingsPluginPage>>([]);

    /// <summary>
    /// 当前同时在线的每一条服务器身份。设置左栏在多服务器时按服务器分组，正是从这里取组分母；
    /// 每条都带着自己的捕获作用域，所以入口可以绑定到那一台服务器，而不是「当前来源」。
    /// 默认给假实现和旧测试一条空路。
    /// </summary>
    IReadOnlyList<ServerSettingsSource> Sources => [];

    /// <summary>某一台服务器贡献的插件页。默认空表；只有 Emby／Jellyfin 会答出内容。</summary>
    Task<IReadOnlyList<ServerSettingsPluginPage>> GetAdminMenuPagesAsync(string sourceKey, CancellationToken token = default) =>
        Task.FromResult<IReadOnlyList<ServerSettingsPluginPage>>([]);

    Task ProbeAsync(CancellationToken token = default);

    /// <summary>
    /// 指定来源的能力视图；不传时按当前会话来源。默认实现从连接产品推导，旧测试替身无需改动。
    /// </summary>
    ServerCapabilitiesProfile ProfileFor(Momoka.Emby.EmbySessionScope? scope = null) =>
        scope?.Connection is { } connection ? ServerCapabilitiesProfile.For(connection) : ServerCapabilitiesProfile.For(ServerKind);
}

/// <summary>
/// 设置左栏分组用的一条在线服务器身份。作用域由会话捕获，页面可以用它向指定服务器发请求，
/// 不必先把「当前来源」切过去。
/// </summary>
public sealed record ServerSettingsSource(EmbySessionScope Scope, MediaServerKind Kind, bool IsAdministrator)
{
    public string Key => Scope.Key;
    public string ServerProfileId => Scope.ServerProfileId;
    public string AccountProfileId => Scope.AccountProfileId;
    public string ServerName => Scope.Connection.ServerName is { Length: > 0 } name ? name : Scope.ServerName;
    public string AccountName => Scope.Connection.UserName;
    public bool IsCurrent => Scope.IsCurrent;
    public bool IsAvailable => Scope.IsAvailable;

    /// <summary>左栏组名：产品名在前，同名服务器（比如两台都叫「果服」）因此还分得开。</summary>
    public string Label => ServerAccess.KindName(Kind) + " · " + ServerName;
}

/// <inheritdoc cref="IServerCapabilities"/>
public sealed class ServerCapabilities(EmbySession session) : IServerCapabilities
{
    public MediaServerKind ServerKind => session.Connection?.ServerKind ?? MediaServerKind.Emby;
    public bool IsConnected => session.IsSignedIn;

    public ServerInterfaceFlavor InterfaceFlavor
    {
        get
        {
            var sources = session.Sources;
            return ServerAccess.InterfaceFor(
                sources.Select(source => source.ServerProfileId).Distinct(StringComparer.Ordinal).Count(),
                sources.Select(source => source.Connection.ServerKind));
        }
    }

    private const string Category = "app";

    private readonly object _gate = new();
    private EmbySessionScope? _scope;
    private Version? _serverVersion;
    private bool? _administrator;
    private long _permissionRevision = -1;
    private long _generation;
    private readonly Dictionary<string, (ItemMenuPermissions Permissions, object Owner, long Revision)> _sourcePermissions =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, (PlexMenuCapabilities Menu, object Owner, long Revision)> _plexMenus =
        new(StringComparer.Ordinal);

    /// <inheritdoc />
    public Version? ServerVersion
    {
        get
        {
            EmbySessionScope? scope;
            Version? version;
            lock (_gate)
            {
                scope = _scope;
                version = _serverVersion;
            }
            return scope?.IsCurrent == true ? version
                : Version.TryParse(session.Connection?.ServerVersion, out var saved) ? saved : null;
        }
    }

    /// <inheritdoc />
    public bool? IsAdministrator
    {
        get
        {
            EmbySessionScope? scope;
            bool? administrator;
            long revision;
            lock (_gate)
            {
                scope = _scope;
                administrator = _administrator;
                revision = _permissionRevision;
            }
            return scope?.IsCurrent == true && scope.PermissionRevision == revision
                ? administrator : session.Connection?.IsAdministrator;
        }
    }

    /// <inheritdoc />
    public ItemMenuPermissions PermissionsFor(string sourceKey)
    {
        var source = session.Sources.FirstOrDefault(value => value.Key == sourceKey);
        if (source is not { IsAvailable: true }) return default;
        if (source.Connection.IsFnMusic) return new(false, false, false, false, false);

        lock (_gate) return EffectivePermissions(source, source.PermissionRevision);
    }

    /// <inheritdoc />
    public PlexMenuCapabilities? PlexMenuFor(string sourceKey)
    {
        var source = session.Sources.FirstOrDefault(value => value.Key == sourceKey);
        if (source is not { IsAvailable: true } || !source.Connection.IsPlex) return null;
        lock (_gate)
        {
            return _plexMenus.TryGetValue(source.Key, out var cached)
                && ReferenceEquals(cached.Owner, source.UserStateOwner)
                && cached.Revision == source.PermissionRevision
                ? cached.Menu : null;
        }
    }

    // Both menu reads and publication compare the same source and permission revision.
    private ItemMenuPermissions EffectivePermissions(EmbySessionScope source, long revision)
    {
        if (_sourcePermissions.TryGetValue(source.Key, out var cached)
            && ReferenceEquals(cached.Owner, source.UserStateOwner) && cached.Revision == revision) return cached.Permissions;
        // Probe hasn't answered yet (or the identity was replaced): use whatever the confirmed connection
        // already carries. A restored Emby connection has no policy snapshot, so this is usually 「unknown」
        // and the menu keeps its entries until the probe below fills them in.
        try
        {
            var connection = source.CurrentConnection;
            return new ItemMenuPermissions(connection.IsAdministrator, connection.CanDownload,
                connection.CanDeleteContent, connection.CanManageSubtitles, connection.CanManageCollections,
                connection.CanUploadSubtitles, connection.CanConvertMedia);
        }
        catch (OperationCanceledException) { return default; }
    }

    /// <inheritdoc />
    public IReadOnlyList<ServerSettingsSource> Sources => session.Sources
        .Select(scope => new ServerSettingsSource(scope, scope.Connection.ServerKind,
            ServerAccess.CanAdminister(scope.Connection.ServerKind, PermissionsFor(scope.Key).IsAdministrator)))
        .ToArray();

    /// <inheritdoc />
    public async Task<IReadOnlyList<ServerSettingsPluginPage>> GetAdminMenuPagesAsync(CancellationToken token = default)
    {
        if (ServerKind is not (MediaServerKind.Emby or MediaServerKind.Jellyfin)
            || InterfaceFlavor == ServerInterfaceFlavor.Generic
            || !ServerAccess.CanAdminister(ServerKind, IsAdministrator)) return [];

        try
        {
            var scope = session.Capture();
            var revision = scope.PermissionRevision;
            var pages = await scope.ExecuteAsync(
                (client, ct) => client.GetServerSettingsPagesAsync(ct), token).ConfigureAwait(false);
            return scope.IsCurrent && scope.PermissionRevision == revision
                && ServerAccess.CanAdminister(scope.Connection.ServerKind, IsAdministrator) ? pages : [];
        }
        catch (Exception error)
        {
            Log.Debug(Category, $"读取服务器插件页失败：{error.Message}");
            return [];
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ServerSettingsPluginPage>> GetAdminMenuPagesAsync(string sourceKey, CancellationToken token = default)
    {
        var source = Sources.FirstOrDefault(value => value.Key == sourceKey);
        if (source is null || source.Kind is not (MediaServerKind.Emby or MediaServerKind.Jellyfin) || !source.IsAdministrator)
            return [];

        try
        {
            var revision = source.Scope.PermissionRevision;
            var pages = await source.Scope.ExecuteAsync(
                (client, ct) => client.GetServerSettingsPagesAsync(ct), token).ConfigureAwait(false);
            return source.IsAvailable && source.Scope.PermissionRevision == revision
                && ServerAccess.CanAdminister(source.Kind, PermissionsFor(sourceKey).IsAdministrator) ? pages : [];
        }
        catch (Exception error)
        {
            Log.Debug(Category, $"读取服务器插件页失败：{error.Message}");
            return [];
        }
    }

    private async Task ProbePlexMenuAsync(EmbySessionScope source, long generation, CancellationToken token)
    {
        lock (_gate) { if (generation != _generation) return; }
        var revision = source.PermissionRevision;
        try
        {
            var menu = await source.ExecuteAsync((client, ct) => client.GetPlexMenuCapabilitiesAsync(ct), token)
                .ConfigureAwait(false);
            var notify = false;
            lock (_gate)
            {
                if (generation != _generation || token.IsCancellationRequested) return;
                if (!source.IsAvailable || source.PermissionRevision != revision) return;
                var known = _plexMenus.TryGetValue(source.Key, out var previous)
                    && ReferenceEquals(previous.Owner, source.UserStateOwner) && previous.Revision == revision;
                _plexMenus[source.Key] = (menu, source.UserStateOwner, revision);
                notify = !known || previous.Menu != menu;
            }
            if (notify) session.NotifyPermissionsChanged(source);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error)
        {
            Log.Debug(Category, $"读取 {source.DisplayName} 的 Plex 菜单能力失败：{error.Message}");
        }
    }

    /// <summary>
    /// Asks the server what version it is and whether this account may administer it, and remembers both
    /// answers for the rest of the session.
    /// <para>
    /// Silent on failure. Product-specific callers decide which controls an unknown capability permits.
    /// </para>
    /// <para>
    /// Emby infers permission from the privileged system endpoint and its public fallback.
    /// Jellyfin reads the current user's Policy first: its system information response alone does not
    /// establish administrator permission.
    /// Plex has neither: it has no administrator-only server-information endpoint this client may read,
    /// so it is always reported as the restricted subset and never claims administrator. That is honest
    /// rather than limiting — Plex offers no native administration here at all (see
    /// <c>SettingsViewModel.AdministrationCategories</c>).
    /// </para>
    /// </summary>
    public async Task ProbeAsync(CancellationToken token = default)
    {
        long generation;
        lock (_gate)
        {
            generation = ++_generation;
            _scope = null;
            _serverVersion = null;
            _administrator = null;
        }

        try
        {
            var scope = session.Capture();
            var revision = scope.PermissionRevision;
            var info = await scope.ExecuteAsync((client, ct) => client.GetSystemInfoAsync(ct), token)
                .ConfigureAwait(false);

            if (scope.IsCurrent && scope.PermissionRevision == revision && !token.IsCancellationRequested)
            {
                var version = Version.TryParse(info.Version, out var parsed) ? parsed : null;
                var administrator = !info.IsRestricted;

                lock (_gate)
                {
                    if (generation != _generation) return;
                    _scope = scope;
                    _serverVersion = version;
                    _administrator = administrator;
                    _permissionRevision = revision;
                }

                Log.Debug(Category, $"服务器版本 {version?.ToString() ?? "未知"}，"
                    + (administrator ? "管理员账号" : "非管理员账号"));
            }
        }
        catch (Exception error)
        {
            Log.Debug(Category, $"读取服务器信息失败：{error.Message}");
        }

        // 「更多」菜单上那些要看权限的入口（下载、删除、字幕、管理员）靠这一趟拿到账号策略。放在能力探测里
        // 而不是登录/恢复链：恢复那一趟是受保护的令牌探针，不能为菜单再发一个请求；这里读不到就保持未知，
        // 入口照旧显示，真没权限由服务器拒绝。
        try
        {
            await ProbeSourcePermissionsAsync(generation, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            Log.Debug(Category, $"读取账号权限失败：{error.Message}");
        }
    }

    private async Task ProbeSourcePermissionsAsync(long generation, CancellationToken token)
    {
        foreach (var source in session.Sources)
        {
            // 飞牛也走同一条账号权限探测：user/info 的 is_admin 是官方菜单唯一的权限输入，
            // 确认后写回来源快照并推进 PermissionRevision，已打开的飞牛管理页随通知降权收起。
            if (!source.IsAvailable) continue;
            if (source.Connection.IsPlex)
            {
                await ProbePlexMenuAsync(source, generation, token).ConfigureAwait(false);
                continue;
            }
            if (source.Connection.ServerKind is not (MediaServerKind.Emby or MediaServerKind.Jellyfin or MediaServerKind.FnNas)) continue;
            lock (_gate) { if (generation != _generation) return; }

            var revision = source.PermissionRevision;
            try
            {
                var user = await source.ExecuteAsync((client, ct) => client.GetCurrentUserAsync(ct), token)
                    .ConfigureAwait(false);
                var kind = source.Connection.ServerKind;
                var permissions = user.Policy?.ToPermissions(kind) ?? default;
                var notify = false;
                lock (_gate)
                {
                    if (generation != _generation || token.IsCancellationRequested) return;
                    var previous = EffectivePermissions(source, revision);
                    var confirmed = session.ConfirmCollectionPermission(source, permissions.CanManageCollections, revision,
                        permissions.CanUploadSubtitles, confirmUpload: source.Connection.IsJellyfin,
                        administrator: permissions.IsAdministrator, confirmAdministrator: kind == MediaServerKind.FnNas,
                        transcodeVideo: user.Policy?.EnableVideoPlaybackTranscoding,
                        conversion: permissions.CanConvertMedia, confirmConversion: kind == MediaServerKind.Emby);
                    if (confirmed >= 0 && source.PermissionRevision == confirmed)
                    {
                        _sourcePermissions[source.Key] = (permissions, source.UserStateOwner, confirmed);
                        notify = confirmed != revision || previous != permissions;
                        // This same probe changed only library permissions. Keep its already-confirmed
                        // system result valid for the migrated revision; external replacements still expire it.
                        if (_scope is { } scope && ReferenceEquals(scope.UserStateOwner, source.UserStateOwner)
                            && _permissionRevision == revision) _permissionRevision = confirmed;
                    }
                }
                // Observers may reenter capabilities or replace a client. Both caches must be published,
                // and neither the capability nor session lock may be held while calling them.
                if (notify) session.NotifyPermissionsChanged(source);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception error)
            {
                Log.Debug(Category, $"读取 {source.DisplayName} 的账号权限失败：{error.Message}");
            }
        }
    }
}
