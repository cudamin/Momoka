using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Configuration;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.MoviePilot;
using Momoka.Mpv;
using Momoka.Playback;
using Momoka.Services;
using Momoka.Shell.Security;
using Momoka.Theming;
using Momoka.Updates;

namespace Momoka.Shell.ViewModels;

// 左栏分类与服务器目录：分类顺序、条目查找、管理员目录与多服分组。

public sealed partial class SettingsViewModel : PageViewModel
{
    /// <summary>
    /// 照账号权限与产品造左栏分组表：「Momoka」永远在最上面，Emby 管理员接「Emby Server」「设备」「高级」，
    /// Jellyfin 管理员接「服务器」「设备」「电视直播」「插件」「高级」，飞牛影视作为唯一在线服务器时接「帐号」以及管理员才有的
    /// 「影视服务器」。三套目录的条目与次序各自同源、不混用。Plex 或没有连接时只有 Momoka 一组。
    /// </summary>
    private List<SettingsCategoryGroup> BuildCategoryGroups(bool serverAdministration, MediaServerKind kind, bool fnNasAccount)
    {
        var groups = new List<SettingsCategoryGroup>
        {
            MomokaGroup(serverAdministration, kind)
        };

        // 飞牛影视的左栏照它自己的设置抽屉分成「帐号」与「影视服务器」两组。帐号组对已登录的飞牛账号
        // 一律可见；影视服务器组要管理员，和网页端一样。
        if (fnNasAccount && kind == MediaServerKind.FnNas)
        {
            var account = new SettingsCategoryGroup("帐号");
            foreach (var category in FnNasAccountCategories) account.Add(category, cardCategory: SectionForCategory(category));
            groups.Add(account);
        }

        // 用户 2026-10-19：Momoka 自己的设置在设置页最上面，服务器目录接在它下面。
        if (serverAdministration && kind is MediaServerKind.Emby or MediaServerKind.Jellyfin or MediaServerKind.FnNas)
        {
            foreach (var group in _serverGroups)
            {
                var entries = new SettingsCategoryGroup(group.Label);
                foreach (var entry in group.Entries)
                    entries.Add(entry.Label, route: entry.Route, cardCategory: SectionForCategory(entry.Label));
                groups.Add(entries);
            }
        }

        return groups;
    }

    private SettingsCategoryGroup MomokaGroup(bool serverAdministration, MediaServerKind kind,
        IReadOnlyList<ServerSettingsSource>? notificationSources = null)
    {
        var group = new SettingsCategoryGroup("Momoka");
        var sources = notificationSources?.Where(source => source.IsAvailable && source.IsAdministrator
            && source.Kind == MediaServerKind.Emby).ToArray() ?? [];
        foreach (var category in SidebarCategories(serverAdministration, kind))
        {
            // 聚合时只移动入口，不切换默认服务器；每一项继续绑定它自己的 Emby 在线身份。
            if (category == "诊断")
                foreach (var source in sources)
                    group.Add(NotificationsCategory, source.Key,
                        sourceDisplayName: sources.Length > 1 ? source.ServerName : null);
            if (category != "弹幕" || _settings is null || Momoka.Danmaku.DandanPlayMatching.CanRender(Settings.Mpv)) group.Add(category);
        }
        return group;
    }

    /// <summary>
    /// 「Momoka」组里管理员才看得见的那几个入口。Emby 只留「通知」（服务器设置有自己的三段）；
    /// Jellyfin 的管理页全在服务器目录里，没有额外入口；飞牛影视与 Plex 一个都没有。
    /// </summary>
    private static IReadOnlyList<string> MomokaAdministrationCategories(MediaServerKind kind) => kind switch
    {
        MediaServerKind.Emby => [NotificationsCategory],
        _ => []
    };

    /// <summary>Emby、Jellyfin 或飞牛影视服务器目录里的页名；Plex 没有这套目录。</summary>
    private IReadOnlyList<string> ServerDirectoryCategories(MediaServerKind kind) =>
        kind is MediaServerKind.Emby or MediaServerKind.Jellyfin or MediaServerKind.FnNas
            ? [.. _serverEntries.Select(entry => entry.Label)]
            : [];

    /// <summary>当前产品下管理员可见的全部入口（Momoka 组里的 + 服务器目录）。</summary>
    private IReadOnlyList<string> AdministrationCategories(MediaServerKind kind) =>
        [.. MomokaAdministrationCategories(kind), .. ServerDirectoryCategories(kind)];

    /// <summary>
    /// 左栏「Momoka」组的条目，照左栏显示的次序：卡片之外，服务器、诊断内嵌页插在最后一张卡（关于）
    /// 前面；Emby 通知入口插在服务器与诊断之间。Emby 的服务器设置目录不在这里 —— 它自成一档，
    /// 见 <see cref="BuildCategoryGroups"/>。
    /// </summary>
    private static IReadOnlyList<string> SidebarCategories(bool serverAdministration, MediaServerKind kind) =>
        [.. CardCategories.SkipLast(1).Select(category => category.Label), "服务器",
            .. (serverAdministration ? MomokaAdministrationCategories(kind) : []),
            "诊断", LastCardCategory];

    internal const string MoviePilotCategory = "MoviePilot";

    /// <summary>本机设置的分类与建卡入口，左栏和初次建卡共用这个顺序。</summary>
    /// <remarks>2026-10-11 调整分类顺序后，默认先显示主页，其次是界面。服务器和诊断放在关于前面。</remarks>
    private static readonly (string Label, Action<SettingsViewModel> AddSections)[] CardCategories =
    [
        ("主页", static vm => vm.AddCards(vm.HomeSections())),
        ("界面", static vm =>
        {
            vm.Sections.Add(vm.InterfaceCard());
            vm.Sections.Add(vm.DetailAppearanceCard());
            // 2026-11-17 用户令：预告片紧跟详情页外观，说明详情页与封面悬停的播放方式。
            vm.Sections.Add(vm.TrailerCard());
            vm.Sections.Add(vm.DetailContentCard());
            vm.AddCards(vm.DetailLayoutCards());
        }),
        ("播放器", static vm =>
        {
            vm.Sections.Add(vm.PlayerCard());
            if (MpvCustomConfig.IsBuiltInBackend(vm.Settings.Mpv))
                vm.Sections.Add(vm.CustomMpvConfigCard());
        }),
        ("播放行为", static vm =>
        {
            vm.AddCards(vm.PlaybackSections());
            vm.Sections.Add(vm.ResourceFilterCard());
            vm.Sections.Add(vm.ScreenshotCard());
        }),
        (VideoCategory, static vm =>
        {
            vm.Sections.Add(vm.VideoCard());
            vm.Sections.Add(vm.ApplicableShaderCard());
            vm.Sections.Add(vm.ApplicableHdrCard());
            // 2026-11-17 用户令：缓冲单独成卡，排在补帧前面。
            vm.Sections.Add(vm.BufferCard());
            vm.Sections.Add(vm.FrameInterpolationCard());
        }),
        ("音频输出", static vm => vm.AddCards(vm.AudioSections())),
        ("字幕", static vm =>
        {
            vm.AddCards(vm.SubtitleSections());
            if (vm.Settings.Mpv.Backend == MpvBackendKind.BuiltInLibMpv || vm.Settings.Mpv.EnableIpc)
                vm.AddCards(vm.SubtitleTranslationSections());
        }),
        (DanmakuCategory, static vm =>
        {
            if (Momoka.Danmaku.DandanPlayMatching.CanRender(vm.Settings.Mpv))
                vm.AddCards(vm.DanmakuSections());
        }),
        ("快捷键", static vm => vm.AddCards(vm.ShortcutSections())),
        (MoviePilotCategory, static vm =>
        {
            vm.Sections.Add(vm.MoviePilotCard());
            vm.Sections.Add(vm.AniBtDownloadCard());
            vm.AddCards(vm.ScrobblingSections());
        }),
        ("关于", static vm => vm.AddCards(vm.AboutSections()))
    ];

    private static bool IsLaterCardCategory(string category, int index) =>
        Array.FindIndex(CardCategories, card => card.Label == category) > index;

    /// <summary>
    /// 需求 2 的后半句：「诊断和服务器移动到设置里」，加上需求 8 的网页控制台。Entries in the same list
    /// that are not cards but whole pages — a server list that talks to the network, a log view that tails a
    /// file, the embedded browser on the server's own console — hosted in the settings page's own frame rather
    /// than flattened into setting rows they do not fit.
    /// <para>
    /// 「通知」也住这一边（2026-09-25）：它原是一张普通设置卡（客户端直发 webhook 的那套）；改走 Emby 服务器的
    /// 通知系统之后，它要的是「条目列表 + 增删改 + 测试」——和服务器页一样是一整页会说话的东西，塞进行卡片里
    /// 反而两头不是。
    /// </para>
    /// <para>
    /// 2026-10-19 起 Emby 的三段服务器设置也住这一边：它们的页名来自 <see cref="ServerSettingsMenu"/>，
    /// 由 <see cref="ServerAdministrationCategories"/> 带着来去；Jellyfin 的「网页控制台」仍是固定一项。
    /// </para>
    /// </summary>
    private static readonly string[] FixedHostedCategories = ["服务器", "诊断"];

    /// <summary>
    /// 「通知」那一页. Named because the navigation switch and the self-check both have to say it —
    /// same reason as <see cref="DashboardCategory"/>.
    /// </summary>
    public const string NotificationsCategory = "通知";

    /// <summary>
    /// Jellyfin 的网页控制台。Emby 从 2026-10-19 起把同一页放进「Emby Server」目录的第一项「控制台」，
    /// 不再单列这个分类；这里保留它给 Jellyfin，因为 Jellyfin 的网页端没有这套 Emby 管理菜单。
    /// </summary>
    public const string DashboardCategory = "网页控制台";

    /// <summary>飞牛影视左栏：帐号三项，影视服务器四项。名字与官方 0.9.8 设置抽屉一致。</summary>
    public const string FnNasPasswordCategory = "修改密码";
    public const string FnNasPreferencesCategory = "播放偏好";
    public const string FnNasAppearanceCategory = "外观";
    public const string FnNasLibrariesCategory = "媒体库";
    public const string FnNasUsersCategory = "用户";
    public const string FnNasSettingsCategory = "设置";
    public const string FnNasTasksCategory = "任务计划";

    /// <summary>
    /// 「外观」不是另一张卡：它就是 Momoka 自己的「界面」卡。飞牛网页端的外观页管的是网页自己的主题、
    /// 语言与海报角标，搬进 WinUI 后对应的是同一批界面设置，所以左栏保留这一个入口、内容复用。
    /// </summary>
    internal static string SectionForCategory(string category) =>
        string.Equals(category, FnNasAppearanceCategory, StringComparison.Ordinal) ? "界面" : category;

    /// <summary>The left-hand list. Order is the order of the cards, then the hosted pages.</summary>
    /// <remarks>
    /// 「恢复默认」曾是这份名单末尾的一项（2026-09-13～2026-09-24）；2026-09-24 按「把恢复默认设置移动到关于中」
    /// 搬进了「关于」卡，和新增的「备份配置文件」「恢复配置」并作三颗动作按钮 —— 见 <see cref="AboutCard"/>。它不再
    /// 是名单里的一项，所以这里也不再有它。
    /// <para>
    /// 管理员才看得见的那几个入口按身份来去（<see cref="ApplyServerAdministration"/>），而**换的是一份新表，
    /// 不是原地增删**：那个 <c>CollectionViewSource</c> 的分组视图不吃「组从集合里消失」这一套 —— 组底下的条目
    /// 确实会没，组的标题却留在屏上（2026-10-10 截图实量，见探针 settings-server-admin-hidden.png 之前那一版）。
    /// 所以这份表每次重算都是一个新实例，页面把 <c>CategoryGroupsSource.Source</c> 重新指一次。
    /// </para>
    /// </remarks>
    public IReadOnlyList<SettingsCategoryGroup> CategoryGroups => _categoryGroups;

    /// <summary>
    /// The flat list of every entry, in the same order as <see cref="CategoryGroups"/> — what the compact
    /// window's picker shows and what <c>SettingsPage.Select</c> answers 「这一页有这一项吗」 from.
    /// <see cref="ApplyServerAdministration"/> takes the same names out of it as out of the groups.
    /// </summary>
    public ObservableCollection<SettingsCategoryEntry> Categories { get; } = [];

    public ObservableCollection<SettingSection> Sections { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsHosted))]
    [NotifyPropertyChangedFor(nameof(CardsVisibility))]
    [NotifyPropertyChangedFor(nameof(HostedVisibility))]
    [NotifyPropertyChangedFor(nameof(ShortcutSearchVisibility))]
    public partial string SelectedCategory { get; set; } = FirstCardCategory;

    /// <summary>左栏与紧凑下拉共用的那一项；<see cref="SelectedCategory"/> 是它的键。</summary>
    [ObservableProperty]
    public partial SettingsCategoryEntry? SelectedEntry { get; set; }

    internal SettingsCategoryEntry? EntryFor(string value) => FindEntry(value == "打格子" ? MoviePilotCategory : value);

    private SettingsCategoryEntry? FindEntry(string value) =>
        Categories.FirstOrDefault(entry => string.Equals(entry.Key, value, StringComparison.Ordinal))
        ?? Categories.FirstOrDefault(entry => string.Equals(entry.Label, value, StringComparison.Ordinal));

    partial void OnSelectedCategoryChanged(string value)
    {
        if (!_syncingSelection)
        {
            _syncingSelection = true;
            try { SelectedEntry = FindEntry(value); }
            finally { _syncingSelection = false; }
        }
        ShowCategory(SelectedEntry?.Label ?? value);
        if (value == VideoCategory) _ = RefreshWindowsHdrAsync();
        else _hdrReads.Cancel();
    }

    partial void OnSelectedEntryChanged(SettingsCategoryEntry? value)
    {
        if (value is null) return;

        // 分区标题只用来分段。键盘或自动化偶尔把它选进来时，退回上一次真正打开的页面；
        // 右半边不闪、SelectedCategory 也不跟着一个不存在的页名走。
        if (value.IsSection)
        {
            var previous = _lastSelectableEntry ?? Categories.FirstOrDefault();
            if (previous is not null && !ReferenceEquals(previous, value))
            {
                _syncingSelection = true;
                try { SelectedEntry = previous; }
                finally { _syncingSelection = false; }
            }
            return;
        }

        _lastSelectableEntry = value;
        // 在紧凑下拉里选到收起的组时把它展开；重建名单（_syncingSelection）不推翻用户手动收起的状态。
        if (!_syncingSelection && !value.Group.IsExpanded) value.Group.IsExpanded = true;
        if (_syncingSelection)
        {
            ShowCategory(value.Label);
            return;
        }

        if (!string.Equals(SelectedCategory, value.Key, StringComparison.Ordinal))
        {
            _syncingSelection = true;
            try { SelectedCategory = value.Key; }
            finally { _syncingSelection = false; }
        }
        ShowCategory(value.Label);
    }

    /// <summary>选中项属于哪一条在线身份；Momoka 自己的卡片与单服务器产品组是 null。</summary>
    internal string? SelectedSourceKey => SelectedEntry?.SourceKey;

    /// <summary>
    /// 选中项属于哪一种产品：多服务器分组里问那一组自己的来源，单服务器时就是当前产品。
    /// 内嵌页的分派不能只看页名 —— Emby／Jellyfin 的目录里也有「媒体库」「用户」，与飞牛的原生页同名。
    /// </summary>
    internal MediaServerKind SelectedServerKind =>
        SelectedEntry?.SourceKey is { Length: > 0 } key
        && _capabilities?.Sources.FirstOrDefault(source => string.Equals(source.Key, key, StringComparison.Ordinal)) is { } source
            ? source.Kind
            : _administrationKind;

    /// <summary>这一项该不该打开飞牛的原生页；同名项按它所属的产品分辨。</summary>
    internal bool OpensFnNasPage(string label) => SelectedServerKind == MediaServerKind.FnNas
        && label is FnNasPasswordCategory or FnNasPreferencesCategory or FnNasLibrariesCategory
            or FnNasUsersCategory or FnNasSettingsCategory or FnNasTasksCategory;

    /// <summary>
    /// Whether the selected entry is one of the pages rather than one of the cards. The page watches
    /// this to navigate its frame, and the two visibilities below are the same question drawn.
    /// <para>
    /// Emby／Jellyfin 的服务器页、飞牛的帐号两页与服务器四页都在内嵌名单里，所以它们是 hosted；
    /// 非管理员时服务器组那份名单收起，落在旧分类上的选择会被 <see cref="ApplyServerAdministration"/> 收走。
    /// 飞牛的「外观」不是 hosted，它落到「界面」卡。
    /// </para>
    /// <para>
    /// 多服务器分组里每一项都带来源键：除了飞牛的「外观」（它仍是「界面」卡），其余都是内嵌页。
    /// </para>
    /// </summary>
    public bool ShowsHosted
    {
        get
        {
            var entry = SelectedEntry;
            return IsHostedCategory(entry?.Label ?? SelectedCategory, entry?.SourceKey);
        }
    }

    /// <summary>自检用：飞牛「外观」挂在「界面」卡上，分组表比卡片多这一项。</summary>
    internal IReadOnlyList<string> CardAliases =>
        Categories.Any(entry => string.Equals(entry.Label, FnNasAppearanceCategory, StringComparison.Ordinal))
            ? [FnNasAppearanceCategory] : [];

    public Visibility CardsVisibility => Show(!ShowsHosted);

    public Visibility HostedVisibility => Show(ShowsHosted);

    /// <summary>
    /// Where the page goes when it is opened without a category, or with one it does not have. Not a
    /// literal 「主页」 in three places: the first card is what this page has always opened on, and the
    /// day its order changes that should follow.（2026-10-11 用户令「调整左侧选项排序」后，第一张卡从
    /// 播放器换成了主页 —— 没有指名分类的打开就落在主页上。）
    /// </summary>
    internal static string FirstCardCategory => CardCategories[0].Label;

    /// <summary>
    /// 最后一张卡（关于）。管理员才看得见的「通知」「网页控制台」就插在它前面 —— 探针拿它认那两个入口的落点，
    /// 所以不写成字面量。
    /// </summary>
    internal static string LastCardCategory => CardCategories[^1].Label;

    /// <summary>
    /// 这个名字是不是一张设置卡（不是 服务器／诊断／通知／网页控制台 那几页）。给「点进去落在哪张卡」这类
    /// 读数当判据用：播放页右键菜单末尾的设置入口（<see cref="Momoka.Mpv.PlayerSettingsLinks"/>）拿它
    /// 对账，卡片改名而那一张表没跟上时当场报红 —— 找不到名字时 <c>SettingsPage.Select</c> 会安静地退回
    /// 「播放器」，用户点「字幕」却开在别的卡上，那种错靠看是看不出来的。
    /// </summary>
    internal static bool IsCardCategory(string category) =>
        CardCategories.Any(card => string.Equals(card.Label, category, StringComparison.Ordinal))
        || string.Equals(category, FnNasAppearanceCategory, StringComparison.Ordinal);

    /// <summary>主题那一行的色板，同样是为了让自检不必去树上找它。</summary>
    internal SettingThemeRow? Themes { get; private set; }

    /// <summary>
    /// 「选择模式」那一行。点色板时要把模式跟着拨到深色或跟随系统，下拉本身不重建也得当场换到新选项。
    /// </summary>
    private SettingChoiceRow? _appearanceMode;

    /// <summary>
    /// How many row containers the cards would put on the visual tree between them; the self-check
    /// compares this to what really rendered.
    /// </summary>
    internal int RowCount => Sections.Sum(Containers);

    /// <summary>
    /// Each card in the order they appear, and the containers it holds. What the self-check walks: it steps
    /// through the categories and checks the tree against the running total, because a collapsed card never
    /// builds its rows and a single look at this page would leave every card but one untouched.
    /// </summary>
    internal IReadOnlyList<(string Category, int Rows)> Cards =>
        [.. Sections.GroupBy(section => section.Category, StringComparer.Ordinal)
            .Select(group => (group.Key, group.Sum(Containers)))];

    /// <summary>
    /// Row containers one card puts on the tree, which is not the same as its row count: a toggle group is one
    /// row holding an <c>ItemsControl</c>, so it realises a container for itself and another for each switch
    /// under it. Counting rows instead would leave the tree looking five containers too full.
    /// </summary>
    internal static int Containers(SettingSection section) =>
        section.Rows.Sum(row => row is SettingToggleGroupRow group ? 1 + group.Toggles.Count : 1);

    /// 页面每次打开都要走一趟，不能只在建页那一次：设置页是缓存的（半截输入和「刚看的是哪张卡」都要留着），
    /// 换过账号之后页面不重建，不重走就会留着上一个账号的答案。
    /// </para>
    /// <para>
    /// 身份取自 <see cref="IServerCapabilities.IsAdministrator"/>；Jellyfin 读取用户策略，不能从系统信息的
    /// 可读性推断管理员。Emby 管理员随后再读一次服务器插件页，把 Cinema Intros、DLNA 这些条目补进目录；
    /// 读不到就保留固定条目，不拿一条错误挡住整页。
    /// </para>
    /// </summary>
    internal async Task RefreshServerAdministrationAsync()
    {
        if (!_active || _capabilities is not { } capabilities) return;

        var token = _administrationLoads.Begin();
        var sources = capabilities.Sources.ToArray();
        var keys = sources.Select(source => source.Key).Order(StringComparer.Ordinal).ToArray();
        var revisions = sources.ToDictionary(source => source.Key, source => source.Scope.PermissionRevision, StringComparer.Ordinal);
        var identity = sources.FirstOrDefault(source => source.IsCurrent);
        var knownKind = capabilities.ServerKind;

        // 来源键只说明「谁」，捕获作用域还说明「哪一次在线身份」。同键重建、同服换默认账号、
        // 离页或后一次刷新都不能借旧空表提交；Scope 是快照对象，不能拿新旧 Scope 引用比较。
        bool Current() => _active
            && ReferenceEquals(_capabilities, capabilities)
            && _administrationLoads.IsCurrent(token)
            && knownKind == capabilities.ServerKind
            && sources.All(source => source.IsAvailable && source.Scope.PermissionRevision == revisions[source.Key])
            && (identity is null || identity.IsCurrent)
            && keys.SequenceEqual(capabilities.Sources.Select(source => source.Key).Order(StringComparer.Ordinal));

        // 多服务器：Momoka 组之后每台在线服务器一组，默认全部收起。组里的入口绑定那一台自己的
        // 捕获作用域 —— 这正是从前只有独占模式才看得见的那批设置页，现在按服务器各归各的。
        if (sources.Select(source => source.ServerProfileId).Distinct(StringComparer.Ordinal).Count() > 1)
        {
            // 只复用仍在线且权限代次没变的同一身份插件，避免每次开窗先删掉再补回来。
            foreach (var key in _administrationPages.Keys.ToArray())
                if (!sources.Any(source => source.Key == key && source.IsAvailable
                    && _administrationPages[key].Scope.IsAvailable && source.Scope.PermissionRevision == _administrationPages[key].Revision)) _administrationPages.Remove(key);
            ApplyMultiServerGroups(sources, _administrationPages.ToDictionary(pair => pair.Key, pair => pair.Value.Pages, StringComparer.Ordinal));

            var pages = new Dictionary<string, IReadOnlyList<ServerSettingsPluginPage>>(StringComparer.Ordinal);
            await Task.WhenAll(SelectServerSources(sources)
                .Where(source => source.IsAdministrator && source.Kind is MediaServerKind.Emby or MediaServerKind.Jellyfin)
                .Select(async source =>
                {
                    var list = await capabilities.GetAdminMenuPagesAsync(source.Key, token).ConfigureAwait(true);
                    lock (pages) pages[source.Key] = list;
                })).ConfigureAwait(true);

            if (!Current()) return;
            foreach (var pair in pages) _administrationPages[pair.Key] = (sources.Single(source => source.Key == pair.Key).Scope, revisions[pair.Key], pair.Value);
            // 等待后重读每条来源的权限，不让等待前的管理员位重新打开已收起的目录。
            ApplyMultiServerGroups(capabilities.Sources, pages);
            return;
        }

        _administrationPages.Clear();

        // 先同步已知状态，防止权限请求尚在等待时显示上一个账号、上一台服务器或上一个连接模式的管理页。
        // 产品一变立刻换上那一家的固定条目（插件页稍后补）；不能拿上一家的分组顶着新产品的名字。
        // 这一步也是命令行按分类打开的落点依据：OnNavigatedTo 里的 Select 紧接着同步这一段就执行。
        if (knownKind != _administrationKind || _serverEntries.Count == 0)
        {
            SetServerMenu(knownKind switch
            {
                MediaServerKind.Emby => ServerSettingsMenu.Build(),
                MediaServerKind.Jellyfin => JellyfinServerSettingsMenu.Build(),
                MediaServerKind.FnNas => FnNasServerMenu(),
                _ => []
            }, knownKind);
        }
        ApplyServerAdministration(CanShowServerAdministration, knownKind);
        if (capabilities.IsAdministrator is null)
            await capabilities.ProbeAsync(token).ConfigureAwait(true);
        if (!Current()) return;

        var visible = CanShowServerAdministration;
        var kind = capabilities.ServerKind;
        if (visible && kind is MediaServerKind.Emby or MediaServerKind.Jellyfin)
        {
            var pages = await capabilities.GetAdminMenuPagesAsync(token).ConfigureAwait(true);
            if (!Current()) return;

            visible = CanShowServerAdministration;
            SetServerMenu(!visible ? [] : kind == MediaServerKind.Emby
                ? ServerSettingsMenu.Build(pages)
                : JellyfinServerSettingsMenu.Build(pages), kind);
        }
        else
        {
            // 飞牛的四页是本机原生页，没有插件页要补；即使当前不是管理员，目录也先备着，
            // 下次权限恢复时那几项不用再依赖一次网络。
            SetServerMenu(kind == MediaServerKind.FnNas ? FnNasServerMenu() : [], kind);
        }

        ApplyServerAdministration(visible, kind);
    }

    /// <summary>缓存页重开只恢复读取活动期，不 Reload、保存或替换草稿集合。</summary>
    internal void Activate()
    {
        if (_disposed) return;
        _administrationLoads.Cancel();
        _active = true;
    }

    public override void Cancel()
    {
        _active = false;
        _hdrReads.Cancel();
        _moviePilotRow?.CancelTest();
        _administrationLoads.Cancel();
        CancelAniBtDownloadLoad();
        _ = FlushSettingsAsync();
        base.Cancel();
    }

    public override void Dispose()
    {
        _disposed = true;
        _hdrReads.Dispose();
        _moviePilotRow?.CancelTest();
        _active = false;
        _administrationPages.Clear();
        _administrationLoads.Dispose();
        CancelAniBtDownloadLoad();
        _ = FlushSettingsAsync();
        base.Dispose();
    }

    /// <summary>
    /// 多服务器时的左栏：Momoka 组之后，每台在线服务器一组。组默认收起；同一台服务器上有多个账号在线时
    /// 优先用管理员那一个 —— 那一个才看得见库管理入口。没有可管理入口的服务器不占一行。
    /// </summary>
    private void ApplyMultiServerGroups(IReadOnlyList<ServerSettingsSource> sources,
        IReadOnlyDictionary<string, IReadOnlyList<ServerSettingsPluginPage>> pages)
    {
        _showsFnNasAccount = false;
        _fnNasAccountHosted = [];
        _administrationKind = _capabilities?.ServerKind ?? MediaServerKind.Emby;

        var selected = SelectServerSources(sources).OrderBy(ServerOrder).ToArray();
        var groups = new List<SettingsCategoryGroup>
        {
            MomokaGroup(serverAdministration: false, _administrationKind, selected)
        };

        var previous = _categoryGroups
            .Where(group => group.SourceKey is not null)
            .ToDictionary(group => group.SourceKey!, group => group.IsExpanded, StringComparer.Ordinal);

        foreach (var source in selected)
        {
            var rows = SourceRows(source, pages.GetValueOrDefault(source.Key));
            if (rows.Count == 0) continue;

            var group = new SettingsCategoryGroup(source.Label, source.Key, collapsible: true,
                expanded: previous.TryGetValue(source.Key, out var expanded) && expanded);
            foreach (var row in rows)
            {
                if (row.IsSection) group.AddSection(row.Label);
                else group.Add(row.Label, source.Key, row.Route, SectionForCategory(row.Label));
            }
            groups.Add(group);
        }

        _showsServerAdministration = groups.Count > 1;
        ReplaceCategories(groups);
    }

    // 插件请求与目录必须选同一个账号；同服多个管理员不重复读取同一份服务器菜单。
    private static IEnumerable<ServerSettingsSource> SelectServerSources(IReadOnlyList<ServerSettingsSource> sources) =>
        sources.GroupBy(source => source.ServerProfileId, StringComparer.Ordinal)
            .Select(group => group.OrderByDescending(source => source.IsAdministrator)
                .ThenByDescending(source => source.IsCurrent).First());

    private int ServerOrder(ServerSettingsSource source)
    {
        var servers = _settings?.Settings.Servers;
        var index = servers?.FindIndex(server => string.Equals(server.Id, source.ServerProfileId, StringComparison.Ordinal)) ?? -1;
        return index >= 0 ? index : int.MaxValue;
    }

    /// <summary>左栏里的一行：原生目录的分区标题，或者一个能打开的入口。</summary>
    private sealed record ServerSourceRow(string Label, string Route = "", bool IsSection = false);

    /// <summary>
    /// 一条来源在左栏里列出的行。Emby／Jellyfin 保留它们网页控制台的原生分区（Emby 三段、Jellyfin 五段），
    /// 分区标题与入口交错；Emby 的通知独立列在 Momoka 组的诊断上方。飞牛保留「帐号／影视服务器」两段：
    /// 帐号三项所有账号可见，影视服务器四项只在管理员时列出；Plex 没有这套设置。
    /// </summary>
    private static IReadOnlyList<ServerSourceRow> SourceRows(ServerSettingsSource source,
        IReadOnlyList<ServerSettingsPluginPage>? pages)
    {
        if (source.Kind == MediaServerKind.Emby)
        {
            if (!source.IsAdministrator) return [];
            var rows = new List<ServerSourceRow>();
            AddSections(rows, ServerSettingsMenu.Build(pages));
            return rows;
        }

        if (source.Kind == MediaServerKind.Jellyfin)
        {
            if (!source.IsAdministrator) return [];
            var rows = new List<ServerSourceRow>();
            AddSections(rows, JellyfinServerSettingsMenu.Build(pages));
            return rows;
        }

        if (source.Kind == MediaServerKind.FnNas)
        {
            var rows = new List<ServerSourceRow>
            {
                new("帐号", IsSection: true),
                new(FnNasPasswordCategory),
                new(FnNasPreferencesCategory),
                new(FnNasAppearanceCategory)
            };
            if (source.IsAdministrator)
            {
                rows.Add(new("影视服务器", IsSection: true));
                rows.AddRange(FnNasServerMenu()
                    .SelectMany(group => group.Entries)
                    .Select(entry => new ServerSourceRow(entry.Label, entry.Route)));
            }
            return rows;
        }

        return [];
    }

    private static void AddSections(List<ServerSourceRow> rows, IReadOnlyList<ServerSettingsMenuGroup> groups)
    {
        foreach (var group in groups)
        {
            rows.Add(new(group.Label, IsSection: true));
            rows.AddRange(group.Entries.Select(entry => new ServerSourceRow(entry.Label, entry.Route)));
        }
    }

    /// <summary>
    /// 飞牛影视的四个管理页。它们是 Momoka 的原生页而不是网页路由，<c>Route</c> 故意留空；
    /// 点击后的落点由 <c>SettingsPage</c> 按页名分派，但先要问选中项属于哪一种产品 ——
    /// Emby／Jellyfin 的目录里有同名的「媒体库」「用户」，它们的页名不能落进飞牛的原生页。
    /// </summary>
    internal static IReadOnlyList<ServerSettingsMenuGroup> FnNasServerMenu() =>
    [
        new("影视服务器", ServerSettingsSection.Server,
        [
            new(FnNasLibrariesCategory, "", ServerSettingsSection.Server, "library"),
            new(FnNasUsersCategory, "", ServerSettingsSection.Server, "users"),
            new(FnNasSettingsCategory, "", ServerSettingsSection.Server, "settings"),
            new(FnNasTasksCategory, "", ServerSettingsSection.Server, "tasks")
        ])
    ];

    /// <summary>
    /// 服务端管理入口此刻在不在。除了「账号能管这台服务器」，还要界面确实能确定是哪一台：
    /// 同时连着多台服务器时是通用界面，这些入口指向哪台没有答案，整组收起（用户令 2026-10-19）。
    /// </summary>
    private bool CanShowServerAdministration => _capabilities?.IsConnected == true
        && _capabilities.InterfaceFlavor != ServerInterfaceFlavor.Generic
        && ServerAccess.CanAdminister(_capabilities.ServerKind, _capabilities.IsAdministrator);

    internal bool CanOpenServerCategory(string value)
    {
        var entry = FindEntry(value);
        if ((entry?.Label ?? value) == NotificationsCategory)
        {
            if (entry is null) return false;
            if (entry.SourceKey is null)
                return CanShowServerAdministration && _capabilities?.ServerKind == MediaServerKind.Emby;
            if (_capabilities?.Sources.FirstOrDefault(source => source.Key == entry.SourceKey)?.Kind != MediaServerKind.Emby)
                return false;
        }
        if (entry is not null)
        {
            if (entry.SourceKey is { } key)
            {
                var source = _capabilities?.Sources.FirstOrDefault(value => string.Equals(value.Key, key, StringComparison.Ordinal));
                if (source is null || !source.IsAvailable) return false;
                if (source.Kind == MediaServerKind.FnNas
                    && entry.Label is FnNasPasswordCategory or FnNasPreferencesCategory or FnNasAppearanceCategory) return true;
                return source.IsAdministrator && source.Kind is MediaServerKind.Emby or MediaServerKind.Jellyfin or MediaServerKind.FnNas;
            }
            return (!_fnNasAccountHosted.Contains(entry.Label, StringComparer.Ordinal) || _showsFnNasAccount)
                && (!_serverAdministrationCategories.Contains(entry.Label, StringComparer.Ordinal)
                    || (CanShowServerAdministration
                        && AdministrationCategories(_capabilities!.ServerKind).Contains(entry.Label, StringComparer.Ordinal)));
        }

        if (value.Contains('\u001f')) return false; // 已撤销/收起的显式来源键不能走普通本机分类回退。
        return (!_fnNasAccountHosted.Contains(value, StringComparer.Ordinal) || _showsFnNasAccount)
            && (!_serverAdministrationCategories.Contains(value, StringComparer.Ordinal)
                || (CanShowServerAdministration
                    && AdministrationCategories(_capabilities!.ServerKind).Contains(value, StringComparer.Ordinal)));
    }

    private bool IsHostedEntry(SettingsCategoryEntry entry) => IsHostedCategory(entry.Label, entry.SourceKey);

    private bool IsHostedCategory(string label, string? sourceKey) => sourceKey is not null
        ? !string.Equals(label, FnNasAppearanceCategory, StringComparison.Ordinal)
        : FixedHostedCategories.Contains(label, StringComparer.Ordinal)
            || _fnNasAccountHosted.Contains(label, StringComparer.Ordinal)
            || _serverAdministrationCategories.Contains(label, StringComparer.Ordinal);

    internal IReadOnlyList<string> AvailableHostedCategories =>
        [.. Categories.Where(IsHostedEntry).Select(entry => entry.Key)];

    /// <summary>左栏某个服务器页（控制台、通用、插件页……）对应的网页路由；不是服务器页就答 null。</summary>
    internal string? ServerRoute(string value)
    {
        if (FindEntry(value)?.Route is { Length: > 0 } route) return route;
        return _serverRoutes.TryGetValue(value, out route) ? route : null;
    }

    /// <summary>
    /// 自检和控制台走查要落的那一页：两家目录的第一项都是「控制台」。没有管理入口时答 null。
    /// 「网页控制台」这个名字仍认，作为命令行和旧调用的兼容别名，见 <c>SettingsPage.Select</c>。
    /// </summary>
    internal string? ConsoleCategory =>
        Categories.FirstOrDefault(entry => string.Equals(entry.Label, "控制台", StringComparison.Ordinal)
            && string.Equals(entry.Route, ServerSettingsMenu.DefaultRoute, StringComparison.Ordinal))?.Key
        ?? _serverRoutes.FirstOrDefault(pair => pair.Value == ServerSettingsMenu.DefaultRoute).Key
        ?? (Categories.Any(entry => string.Equals(entry.Label, DashboardCategory, StringComparison.Ordinal)) ? DashboardCategory : null);

    /// <summary>
    /// 把当前账号该看得见的那几个入口装上或摘掉。
    /// <para>
    /// 分组那份换的是一个新表（理由见 <see cref="CategoryGroups"/>）；平铺那份按新目录重排，但保留
    /// ComboBox 里正被选中的那一项 —— 把选中项本身摘掉会让控件写回一个 null，落点就丢了。
    /// </para>
    /// </summary>
    private void ApplyServerAdministration(bool visible, MediaServerKind kind)
    {
        _showsServerAdministration = visible;
        _administrationKind = kind;
        // 帐号组只跟「在线唯一来源是飞牛」有关，不看管理员：改自己的密码和播放偏好不需要管理权限。
        _showsFnNasAccount = kind == MediaServerKind.FnNas
            && _capabilities?.IsConnected == true
            && _capabilities.InterfaceFlavor == ServerInterfaceFlavor.FnNas;
        _fnNasAccountHosted = _showsFnNasAccount ? FnNasAccountHostedCategories : [];
        ReplaceCategories(BuildCategoryGroups(visible, kind, _showsFnNasAccount));
    }

    /// <summary>
    /// 重排平铺名单，同时保住当前选中项：先按新键找回同一项，找不回再按旧分类名认一次，
    /// 都不在就落到第一项。左栏与紧凑下拉共用 <see cref="SelectedEntry"/>，所以它也跟着换。
    /// </summary>
    private static bool SameCategoryGroups(IReadOnlyList<SettingsCategoryGroup> current,
        IReadOnlyList<SettingsCategoryGroup> desired) => current.Count == desired.Count
        && current.Zip(desired).All(pair => pair.First.Name == pair.Second.Name
            && pair.First.SourceKey == pair.Second.SourceKey
            && pair.First.Collapsible == pair.Second.Collapsible
            && pair.First.Rows.Select(row => (row.Key, row.Label, row.SourceDisplayName, row.Route, row.CardCategory, row.IsSection))
                .SequenceEqual(pair.Second.Rows.Select(row => (row.Key, row.Label, row.SourceDisplayName, row.Route, row.CardCategory, row.IsSection))));

    private void ReplaceCategories(IReadOnlyList<SettingsCategoryGroup> groups)
    {
        // 固定目录、插件结果和身份都没变时保留分组及其控件，避免首屏/重开重复构建。
        if (SameCategoryGroups(_categoryGroups, groups) && FindEntry(SelectedCategory) is not null) return;

        _categoryGroups = groups;
        var desired = groups.SelectMany(group => group.Entries).ToArray();
        if (desired.Length == 0) return;

        var keep = desired.FirstOrDefault(entry => string.Equals(entry.Key, SelectedCategory, StringComparison.Ordinal))
            ?? (SelectedCategory.Contains('\u001f')
                ? null
                : desired.FirstOrDefault(entry => string.Equals(entry.Label, SelectedCategory, StringComparison.Ordinal)))
            ?? desired[0];

        _syncingSelection = true;
        try
        {
            Categories.Clear();
            foreach (var entry in desired) Categories.Add(entry);
            // 左栏的分组 View 与紧凑下拉必须先指向同一批对象，再推选中项。
            // 否则旧 View 不认新对象，将 TwoWay 选择退回 null，与另一颗选择器来回递归。
            OnPropertyChanged(nameof(CategoryGroups));
            // 权限收走选中管理项时，页面会在 SelectedCategory 通知内同步读取 SelectedEntry 并释放／导航。
            // 先把新落点交给它，不能让「主页」通知仍读到旧管理项而又打开一次已经降权的页面。
            SelectedEntry = keep;
            if (!string.Equals(SelectedCategory, keep.Key, StringComparison.Ordinal)) SelectedCategory = keep.Key;
        }
        finally { _syncingSelection = false; }

        ShowCategory(keep.Label);
    }

    /// <summary>
    /// 换上服务器插件页之后的目录，并把页名到路由的对应表一起更新。页名是左栏的显示字，插件页的显示名
    /// 也就是它的分类键；同名项只留最后一个路由，避免同一行指向两页。
    /// <para>
    /// 管理入口名单只收当前产品真正列出的页：Emby 多一个「通知」，Jellyfin 没有；「网页控制台」从两家
    /// 目录里退役之后不再是管理入口，只保留为命令行的别名。
    /// </para>
    /// </summary>
    private void SetServerMenu(IReadOnlyList<ServerSettingsMenuGroup> groups, MediaServerKind kind)
    {
        _serverGroups = groups;
        _serverEntries = [.. groups.SelectMany(group => group.Entries)];

        var routes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in _serverEntries) routes[entry.Label] = entry.Route;
        _serverRoutes = routes;

        _serverAdministrationCategories =
        [
            .. MomokaAdministrationCategories(kind)
                .Concat(_serverEntries.Select(entry => entry.Label))
                .Distinct(StringComparer.Ordinal)
        ];
    }

    /// <summary>
    /// Whether the font picker holds the machine's fonts rather than just the stored one. Only the
    /// self-check reads it: the scan lands a moment after the page does, and a report written in that
    /// moment would be reporting on a list that had not arrived yet.
    /// </summary>
    internal bool FontsReady { get; private set; }

    /// <summary>
    /// The 字幕 → 字体 picker, put through a search and back. Null when the card has not been built.
    /// </summary>
    internal SettingFontRow.Probe? MeasureFontPicker() => _subtitleFont?.Measure();

    /// <summary>
    /// Builds every card. Nothing here waits on the network — the settings document is already in memory —
    /// so this is synchronous work behind the async signature the base class defines for the pages that do
    /// have something to fetch. The one thing it does not have in hand is the font list, which is handed to
    /// the 字幕 card's picker whenever the scan comes back; the page is usable in the meantime.
    /// </summary>
    public override Task ReloadAsync()
    {
        if (_settings is null) return Task.CompletedTask;
        _startupReloadReadFailure = null;
        SyncSaveState();

        // 精简模式是页级状态（SettingRow.NotesHidden），建卡之前先对齐 —— 行的可见性在容器落到树上那一刻
        // 才求值，这里晚了才是错的。恢复默认那趟重走这里，同一句话把它拨回新文档的样子。
        SettingRow.NotesHidden = Settings.Ui.CompactMode;

        ResetWindowsHdrReading();
        DetailCards.Clear();
        Sections.Clear();
        CancelAniBtDownloadLoad();
        _aniBtDownloadCard = null;
        foreach (var category in CardCategories)
            category.AddSections(this);

        RefreshDanmakuAvailability();
        _ = MeasureImageCacheAsync();

        ShowCategory(SelectedCategory);
        IsReady = true;

        return Task.WhenAll(FillFontsAsync(), FillAudioDevicesAsync(), RefreshWindowsHdrAsync());
    }
}
