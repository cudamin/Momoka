using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Configuration;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Services;
using Momoka.Shell.Localization;
using Momoka.Shell.Views;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.ViewModels;

/// <summary>
/// The servers page: saved servers and their accounts, the aggregate-mode switch, and a scan of the local
/// network.
/// <para>
/// Every button on the page is a command here. That is the part worth having — the page used to carry
/// nine <c>Click</c> handlers, three of which began with <c>if (_busy) return;</c>, so pressing 「测试」
/// while a scan was running looked exactly like pressing a button that did not work. A command that
/// cannot run says so by being greyed out, and the guard and the greying are the same line of code.
/// </para>
/// </summary>
public sealed partial class ServersViewModel : PageViewModel
{
    private const string Category = "服务器";

    private ISettingsService? _settings;
    private EmbySession? _session;
    private IShellActions? _actions;

    /// <summary>True while <see cref="Refresh"/> seeds the switch, so filling it does not read as a user flip.</summary>
    private bool _seedingAggregate;

    private ServerSortMode _sortMode = ServerSortMode.Manual;
    private bool _sortDescending;
    private List<ServerRow>? _serverDragOrder;

    /// <summary>The saved servers, rebuilt whenever any of them changes. See <see cref="ServerRow"/>.</summary>
    public ObservableCollection<ServerRow> Servers { get; } = [];

    /// <summary>What the last network scan answered. Cleared at the start of the next one.</summary>
    public ObservableCollection<EmbyDiscoveredServer> Discovered { get; } = [];

    [ObservableProperty]
    public partial string? Subheading { get; set; }

    /// <summary>
    /// 聚合模式：开着时多台服务器、多个账号同时在线；关着时只保留一个在线来源。拨一下立刻写进设置并收口，
    /// 不要求重启。
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AggregateNote), nameof(NoteVisibility))]
    public partial bool AggregateMode { get; set; }

    /// <summary>当前这一档对用户意味着什么；开关旁边那一行小字。</summary>
    public string AggregateNote => AggregateMode
        ? UiText.Translate("多台服务器、多个账号可以同时在线；主页、搜索、收藏与版本选择覆盖全部在线账号。")
        : UiText.Translate("同一时间只保留一台服务器、一个账号在线；登录另一台或另一个账号时替换当前来源，保存的凭据不删除。");

    /// <summary>
    /// 说明只在关着的时候占地方：开着的那一档本身就是结论，再摆一句解释只是把一行工具栏撑成两行
    /// （用户 2026-10-25：「开启…时候下方的说明要隐藏」）。
    /// </summary>
    public Visibility AggregateOptionsVisibility => Show(Attached && Settings.Servers.Count > 1);

    public Visibility NoteVisibility => Show(Attached && Settings.Servers.Count > 1 && !AggregateMode);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyVisibility))]
    public partial bool ShowEmpty { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DiscoveredVisibility))]
    public partial bool ShowDiscovered { get; set; }

    public Visibility EmptyVisibility => Show(ShowEmpty);

    public Visibility DiscoveredVisibility => Show(ShowDiscovered);

    /// <summary>排序按钮上的那块字；手动排序是拖拽出来的保存顺序。</summary>
    public string SortButtonLabel => UiText.Format("排序：{0}", SortLabel);

    private string SortLabel => _sortMode switch
    {
        ServerSortMode.Name => UiText.Translate("名称"),
        ServerSortMode.Status => UiText.Translate("在线状态"),
        _ => UiText.Translate("手动")
    };

    /// <summary>按钮右端的方向提示；手动排序显示排序字形（它没有方向）。</summary>
    public string SortGlyph => _sortMode == ServerSortMode.Manual
        ? "\uE8CB"
        : _sortDescending ? "\uE70D" : "\uE70E";

    public string SortTooltip => _sortMode == ServerSortMode.Manual
        ? UiText.Translate("手动排序：按住卡片拖动可调整顺序")
        : _sortDescending ? UiText.Translate("降序，点击改为升序") : UiText.Translate("升序，点击改为降序");

    /// <summary>排序菜单的条目；方向箭头只挂在当前选中的那一行，点字换字段、点箭头翻方向。</summary>
    internal IReadOnlyList<ServerSortEntry> SortEntries()
    {
        var glyph = _sortDescending ? "\uE70D" : "\uE70E";
        return
        [
            new(ServerSortMode.Manual, UiText.Translate("手动排序（拖拽调整）"), _sortMode == ServerSortMode.Manual,
                CanFlip: false, Glyph: "", ArrowName: ""),
            new(ServerSortMode.Name, UiText.Translate("服务器与账号名称"), _sortMode == ServerSortMode.Name,
                CanFlip: true, Glyph: glyph, ArrowName: SortArrowName),
            new(ServerSortMode.Status, UiText.Translate("在线状态"), _sortMode == ServerSortMode.Status,
                CanFlip: true, Glyph: glyph, ArrowName: SortArrowName)
        ];
    }

    private string SortArrowName => _sortDescending ? UiText.Translate("降序，点击改为升序") : UiText.Translate("升序，点击改为降序");

    /// <summary>换一种排序方式。方向回到该字段的默认值（名称升序、在线在前），已选中的再点不翻方向。</summary>
    internal void ChooseSort(ServerSortMode mode)
    {
        if (!Attached) return;

        var descending = mode == _sortMode && mode != ServerSortMode.Manual ? _sortDescending : false;
        ApplySort(mode, descending, refresh: true);
    }

    /// <summary>方向箭头：同一字段翻方向，菜单留在原地。</summary>
    internal void FlipSort(ServerSortMode mode)
    {
        if (!Attached || mode == ServerSortMode.Manual || mode != _sortMode) return;
        ApplySort(mode, !_sortDescending, refresh: true);
    }

    private void ApplySort(ServerSortMode mode, bool descending, bool refresh)
    {
        _sortMode = mode;
        _sortDescending = descending;
        PersistSort();
        NotifySortChanged();
        if (refresh) Refresh();
    }

    private void PersistSort()
    {
        if (!Attached) return;
        Settings.Ui.ServerSortBy = ServerListOrder.Serialize(_sortMode);
        Settings.Ui.ServerSortDescending = _sortDescending;
        _settings!.Save();
    }

    private void NotifySortChanged()
    {
        OnPropertyChanged(nameof(SortButtonLabel));
        OnPropertyChanged(nameof(SortGlyph));
        OnPropertyChanged(nameof(SortTooltip));
    }

    /// <summary>拖拽开始：先记屏上顺序，完成时拿它判断有没有真的换位。</summary>
    internal void BeginServerReorder() => _serverDragOrder ??= [.. Servers];

    internal void EndServerReorder()
    {
        var before = _serverDragOrder;
        _serverDragOrder = null;
        UpdateReorderStates();
        if (before is not null && !before.SequenceEqual(Servers)) CommitManualOrder();
    }

    [RelayCommand]
    private void MoveServerUp(ServerRow? row) => MoveServer(row, -1);

    [RelayCommand]
    private void MoveServerDown(ServerRow? row) => MoveServer(row, 1);

    [RelayCommand]
    private void MoveAccountUp(AccountRow? row) => MoveAccount(row, -1);

    [RelayCommand]
    private void MoveAccountDown(AccountRow? row) => MoveAccount(row, 1);

    internal bool MoveServer(ServerRow? row, int offset)
    {
        if (!Attached || row is null || _serverDragOrder is not null) return false;

        var from = Servers.IndexOf(row);
        var to = from + offset;
        if (from < 0 || to < 0 || to >= Servers.Count) return false;

        Servers.Move(from, to);
        CommitManualOrder();
        return true;
    }

    internal bool MoveAccount(AccountRow? row, int offset)
    {
        var group = row?.ServerGroup;
        if (!Attached || row is null || group is null || group.IsReorderingAccounts) return false;

        var from = group.Accounts.IndexOf(row);
        var to = from + offset;
        if (from < 0 || to < 0 || to >= group.Accounts.Count) return false;

        group.Accounts.Move(from, to);
        CommitManualOrder();
        return true;
    }

    /// <summary>
    /// 拖拽或键盘调整完成后把屏上顺序写成保存顺序：服务器组、每组账号各写一次，同时切回手动排序 ——
    /// 用户亲手挪过之后，下一次 Refresh 必须停在刚摆好的这个次序上，而不是按旧的排序模式再排一遍。
    /// </summary>
    internal void CommitManualOrder()
    {
        if (!Attached) return;

        var displayed = Servers.Select(row => row.Profile).ToList();
        if (!Settings.Servers.SequenceEqual(displayed))
        {
            Settings.Servers.Clear();
            Settings.Servers.AddRange(displayed);
        }

        foreach (var row in Servers) row.CommitAccountOrder();
        UpdateReorderStates();

        _sortMode = ServerSortMode.Manual;
        _sortDescending = false;
        PersistSort();
        NotifySortChanged();
    }

    private void UpdateReorderStates()
    {
        for (var index = 0; index < Servers.Count; index++)
            Servers[index].UpdateReorderStates(index, Servers.Count);
    }

    /// <summary>
    /// Whether the page is free to start something. One flag for the network scan and the connection test
    /// together: they both write the same notice bar and the same progress bar, so two at once would have
    /// the second one's result overwrite the first one's.
    /// </summary>
    public bool CanRun => !Busy;

    private bool CanTest(ServerRow? row) => CanRun && row is not null;

    /// <summary>
    /// Whether <see cref="Attach"/> has run. All three collaborators arrive in that one call as
    /// non-nullable parameters, so this single question answers for every one of them — including for the
    /// network scan, which happens to touch none of them and must still do nothing on a page nobody
    /// attached. Past this gate the fields are dereferenced with <c>!</c>.
    /// </summary>
    private bool Attached => _settings is not null;

    /// <summary>
    /// The live settings object, read through the service rather than copied: it is one instance for the
    /// process and the settings page edits it in place.
    /// </summary>
    private AppSettings Settings => _settings!.Settings;

    /// <inheritdoc />
    protected override void BusyChanged()
    {
        OnPropertyChanged(nameof(CanRun));
        DiscoverCommand.NotifyCanExecuteChanged();
        TestCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// Handed the shell and the three capabilities this page works through, once per navigation to it.
    /// <para>
    /// All three are kept rather than read once: this page is the only one that writes servers and accounts
    /// back, and every button on it is a fresh read of the same three.
    /// </para>
    /// </summary>
    internal void Attach(IShellActions actions, ISettingsService settings, EmbySession session)
    {
        _actions = actions;
        _settings = settings;
        _session = session;
    }

    /// <inheritdoc />
    public override Task ReloadAsync()
    {
        SeedSort();
        Refresh();
        return Task.CompletedTask;
    }

    /// <summary>进入页面时读回排序偏好；认不出的值落到手动排序，不因为手改设置文件而报错。</summary>
    private void SeedSort()
    {
        if (!Attached) return;
        _sortMode = ServerListOrder.Parse(Settings.Ui.ServerSortBy);
        _sortDescending = Settings.Ui.ServerSortDescending;
        NotifySortChanged();
    }

    /// <summary>
    /// Rebuilds the rows from the settings file. Synchronous on purpose: this is a read of an object
    /// graph already in memory, and a progress bar for it would flash rather than inform.
    /// </summary>
    [RelayCommand]
    internal void Refresh()
    {
        if (!Attached) return;

        var current = _session!.Server;
        var account = _session.Account;
        var sources = _session.Sources;

        if (Busy && AggregateMode != Settings.AggregateMode) Cancel();
        _seedingAggregate = true;
        try { AggregateMode = Settings.AggregateMode; }
        finally { _seedingAggregate = false; }

        var rows = Settings.Servers
            .Select(server => new ServerRow(this, server, ReferenceEquals(server, current), account, sources, AggregateMode))
            .ToList();
        foreach (var row in rows) row.SortAccounts(_sortMode, _sortDescending);

        var ordered = ServerListOrder.Apply(rows, _sortMode, _sortDescending,
            row => row.Name, row => row.StatusRank);
        Servers.Clear();
        foreach (var row in ordered) Servers.Add(row);
        UpdateReorderStates();
        OnPropertyChanged(nameof(AggregateOptionsVisibility));
        OnPropertyChanged(nameof(NoteVisibility));

        ShowEmpty = Servers.Count == 0;
        Subheading = Servers.Count == 0
            ? UiText.Translate("管理服务器与登录用户")
            : sources.Count == 0
                ? UiText.Format("已保存 {0} 台服务器", Servers.Count)
                : UiText.Format("已保存 {0} 台服务器 · {1} 个账号在线", Servers.Count, sources.Count);
        IsReady = true;
    }

    /// <summary>
    /// 拨了聚合模式。关掉：先写设置，再让会话按新档位收口，最后重读一遍行上的在线状态；如果收掉了别的
    /// 在线来源，说一句它们只是下线、保存的账号和密码都还在，免得看起来像被删了。
    /// <para>
    /// 打开：把已保存的账号都接回来。这一条以前是空的 —— 开关拨过去以后什么也不发生，用户还得回这一页
    /// 一台台点「登录账号」，于是「打开聚合模式」看着像没生效（2026-10-25 判为缺陷）。恢复要发网络请求，
    /// 所以是异步的，进度条就挂在页面顶上。
    /// </para>
    /// </summary>
    partial void OnAggregateModeChanged(bool value)
    {
        if (_seedingAggregate || !Attached) return;
        _ = SetAggregateModeAsync(value);
    }

    /// <summary>服务器页与顶部账号菜单共用同一切换流程；新操作取消上一轮自动恢复。</summary>
    internal async Task SetAggregateModeAsync(bool value)
    {
        if (!Attached) return;
        Cancel();
        ClearNotice();
        _seedingAggregate = true;
        try { AggregateMode = value; }
        finally { _seedingAggregate = false; }

        Settings.AggregateMode = value;
        _settings!.Save();

        if (!value)
        {
            var removed = _session!.ApplyAggregateMode();
            Refresh();

            if (removed > 0)
                Notify(UiText.Translate("已关闭聚合模式"), $"其余 {removed} 个在线账号已下线；服务器、账号和保存的凭据都还在。",
                    InfoBarSeverity.Informational);
            else
                Notify(UiText.Translate("已关闭聚合模式"), UiText.Translate("只保留当前账号在线。"), InfoBarSeverity.Informational);
            return;
        }

        await RestoreSavedAccountsAsync().ConfigureAwait(true);
    }

    /// <summary>
    /// 打开聚合模式之后把能自动登录的账号全接回来。一个都接不上也算成功 —— 这一页本来就可以什么都没有，
    /// 提示说清楚「之后登录的账号会并存」就够了。
    /// </summary>
    private async Task RestoreSavedAccountsAsync()
    {
        if (_session is null) return;

        var token = BeginLoad();
        try
        {
            var online = await _session.RestoreAllAsync(token, includeOffline: true).ConfigureAwait(true);
            if (!IsCurrent(token)) return;

            Refresh();
            if (!IsCurrent(token)) return;
            var restorable = _session.RestorableAccounts;
            if (restorable > online)
                Notify(UiText.Translate("已开启聚合模式"),
                    $"{online} 个账号在线；{restorable - online} 个没能自动登录，可以在列表里手动登录。",
                    InfoBarSeverity.Warning);
            else if (online > 1)
                Notify(UiText.Translate("已开启聚合模式"), UiText.Format("{0} 个账号同时在线。", online), InfoBarSeverity.Success);
            else
                Notify(UiText.Translate("已开启聚合模式"), UiText.Translate("之后登录的其他账号会与当前账号同时在线，不会再替换掉它。"),
                    InfoBarSeverity.Informational);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error)
        {
            Log.Warn(Category, "打开聚合模式后自动登录账号失败", error);
            if (IsCurrent(token)) Report(UiText.Translate("自动登录账号失败"), error);
        }
        finally
        {
            EndLoad(token);
        }
    }

    /// <summary>
    /// 工具栏那颗「新增账号」：有服务器就加到当前这一台上，一台都没有才退回填地址那一步 —— 那一步里也有
    /// 「已保存的服务器」菜单，所以两台服务器之间换着加账号不用先回列表。
    /// </summary>
    [RelayCommand]
    private void NewAccount()
    {
        if (!Attached) return;

        var server = _session?.Server ?? Settings.Servers.FirstOrDefault();
        if (server is null) _actions?.OpenSignIn();
        else _actions?.OpenSignIn(server, newAccount: true);
    }

    [RelayCommand]
    private void AddAccount(ServerRow? row)
    {
        if (row is not null) _actions?.OpenSignIn(row.Profile, newAccount: true);
    }

    /// <summary>
    /// 聚合模式下的「下线」：把这个账号从在线来源里摘掉，账号本身、保存的令牌和密码都留着，点「登录」就回来。
    /// 下线状态写进设置，重启后仍保持下线，直到这个账号再次登录。
    /// 和「退出登录」不是一回事 —— 后者会清掉令牌并关掉自动连接。
    /// </summary>
    [RelayCommand]
    private void TakeOffline(AccountRow? row)
    {
        if (!Attached || row is null) return;
        if (!_session!.TakeOffline(row.Server, row.Account)) return;

        Refresh();
        Notify(UiText.Translate("已下线"), $"{row.Username} 已下线，重启后仍保持下线；账号和保存的凭据都还在，点「登录」就能回来。",
            InfoBarSeverity.Informational);
    }

    /// <summary>需求 1：find servers on this network without anyone typing an address.</summary>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task DiscoverAsync()
    {
        if (!Attached) return;

        var token = BeginLoad();
        Discovered.Clear();
        ShowDiscovered = false;

        try
        {
            var found = await new EmbyServerDiscovery()
                .DiscoverAsync(cancellationToken: token)
                .ConfigureAwait(true);

            if (!IsCurrent(token)) return;

            foreach (var server in found) Discovered.Add(server);
            ShowDiscovered = Discovered.Count > 0;

            Notify(
                Discovered.Count > 0 ? UiText.Translate("发现局域网服务器") : UiText.Translate("未发现服务器"),
                Discovered.Count > 0
                    ? UiText.Format("找到 {0} 台 Emby 服务器，请选择要添加的服务器。", Discovered.Count)
                    : UiText.Translate("当前网络没有响应 Emby 发现请求。"),
                Discovered.Count > 0 ? InfoBarSeverity.Informational : InfoBarSeverity.Warning);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error)
        {
            Log.Warn(Category, "搜索局域网服务器失败", error);
            if (IsCurrent(token)) Report(UiText.Translate("搜索局域网服务器失败"), error);
        }
        finally
        {
            EndLoad(token);
        }
    }

    /// <summary>
    /// Saves a discovered server and goes to sign in. Called from the page rather than bound as a
    /// command: the item in that list is a Core record with no way back to this view model, and a
    /// <c>ListView</c> whose rows are pickable is the right control for choosing one of several.
    /// </summary>
    internal void OpenDiscovered(EmbyDiscoveredServer discovered)
    {
        if (!Attached) return;

        try
        {
            var profile = _settings!.ResolveServer(discovered.Url);
            if (profile.HasPlaceholderName && !string.IsNullOrWhiteSpace(discovered.Name))
                profile.Name = discovered.Name;

            _settings.Save();
            ShowDiscovered = false;
            _actions!.OpenSignIn(profile);
        }
        catch (Exception error)
        {
            Log.Warn(Category, "保存发现的服务器失败", error);
            Report(UiText.Translate("保存发现的服务器失败"), error);
        }
    }

    /// <summary>
    /// Asks the server who it is, without signing in. Doubles as the way a placeholder name gets
    /// replaced with the real one, which is the only reason a successful test rebuilds the rows.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanTest))]
    private async Task TestAsync(ServerRow? row)
    {
        if (!Attached || row is null) return;

        if (!EmbyServerAddress.TryNormalize(row.Profile.Url, out var apiBase, out var complaint))
        {
            Notify(UiText.Translate("连接失败"), complaint, InfoBarSeverity.Error);
            return;
        }

        var token = BeginLoad();

        try
        {
            var info = await _session!.Gateway
                .DetectAsync(row.Profile.Url, token)
                .ConfigureAwait(true);

            if (!IsCurrent(token)) return;

            // A read-only connection test must never rebind saved credentials to a replacement server.
            // Missing identity is not confirmation either: keep the known binding for the restore guard.
            if (row.Profile.Accounts.Count > 0 && !string.IsNullOrWhiteSpace(row.Profile.ServerId)
                && (!string.Equals(row.Profile.ServerId, info.Id, StringComparison.Ordinal)
                    || row.Profile.ServerKind != info.ServerKind))
                throw new EmbyApiException("服务器身份与已保存账号不一致，请重新添加服务器并确认登录；原账号绑定已保留");

            row.Profile.ServerKind = info.ServerKind;
            row.Profile.ServerVersion = info.Version;
            if (!string.IsNullOrWhiteSpace(info.Id)) row.Profile.ServerId = info.Id;
            row.Profile.Url = EmbyServerAddress.ToDisplayString(info.ApiBase!, info.ServerKind);
            _settings!.Save();

            if (info.ServerName is { Length: > 0 } name && row.Profile.HasPlaceholderName)
            {
                row.Profile.Name = name;
                _settings!.Save();
                Refresh();
            }

            var version = string.IsNullOrWhiteSpace(info.Version) ? "" : $" · 版本 {info.Version}";
            Notify(UiText.Translate("连接成功"), $"{info.ServerName ?? apiBase.Host}{version}", InfoBarSeverity.Success);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error)
        {
            Log.Warn(Category, $"测试服务器连接失败：{EmbyServerAddress.ToDisplayString(apiBase)}", error);
            if (IsCurrent(token)) Report(UiText.Translate("连接失败"), error);
        }
        finally
        {
            EndLoad(token);
        }
    }

    /// <summary>没有保存账号的服务器仍可直接打开登录页。</summary>
    [RelayCommand]
    private void LoginServer(ServerRow? row)
    {
        if (!Attached || row is null) return;
        _actions?.OpenSignIn(row.Profile, newAccount: true);
    }

    [RelayCommand]
    private void LoginAccount(AccountRow? row)
    {
        if (_actions is null || row is null) return;
        var source = _session?.Sources.FirstOrDefault(source => source.ServerProfileId == row.Server.Id
            && source.AccountProfileId == row.Account.Id);
        if (source is not null)
        {
            _session!.SelectSource(source);
            Refresh();
            return;
        }
        _ = _actions.SwitchProfileAsync(row.Server, row.Account);
    }

    [RelayCommand]
    private void SignOutAccount(AccountRow? row)
    {
        if (!Attached || row is null) return;
        _session!.SignOut(row.Server, row.Account);
        Refresh();
    }

    [RelayCommand]
    private async Task DeleteServerAsync(ServerRow? row)
    {
        if (!Attached || row is null) return;

        var confirmed = await ConfirmAsync(
            UiText.Translate("删除服务器"),
            UiText.Format("确定删除“{0}”及其保存的 {1} 个账号吗？", row.Name, row.Accounts.Count),
            UiText.Translate("删除")).ConfigureAwait(true);
        if (!confirmed || !Attached) return;

        _session!.SignOutServer(row.Profile);

        Settings.Servers.Remove(row.Profile);
        if (Settings.LastServerId == row.Profile.Id)
        {
            Settings.LastServerId = null;
            Settings.LastAccountId = null;
        }

        _settings!.Save();
        Refresh();
    }

    [RelayCommand]
    private async Task DeleteAccountAsync(AccountRow? row)
    {
        if (!Attached || row is null) return;

        var confirmed = await ConfirmAsync(UiText.Translate("删除账号"), UiText.Format("确定删除账号“{0}”吗？", row.Username), UiText.Translate("删除"))
            .ConfigureAwait(true);
        if (!confirmed || !Attached) return;

        _session!.SignOut(row.Server, row.Account);

        row.Server.Accounts.Remove(row.Account);
        if (Settings.LastAccountId == row.Account.Id) Settings.LastAccountId = null;

        _settings!.Save();
        Refresh();
    }
}

/// <summary>服务器页排序菜单的一行。<see cref="ArrowVisibility"/> 只在当前选中的字段上出现。</summary>
public sealed record ServerSortEntry(
    ServerSortMode Mode,
    string Label,
    bool IsChecked,
    bool CanFlip,
    string Glyph,
    string ArrowName)
{
    public Visibility CheckVisibility => IsChecked ? Visibility.Visible : Visibility.Collapsed;

    public Visibility ArrowVisibility => IsChecked && CanFlip ? Visibility.Visible : Visibility.Collapsed;
}
