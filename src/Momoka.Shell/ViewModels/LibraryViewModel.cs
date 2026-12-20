using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Momoka.Configuration;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.FnNas;
using Momoka.Infrastructure;
using Momoka.MoviePilot;
using Momoka.Playback;
using Momoka.Services;
using Momoka.Shell.Localization;
using Momoka.Shell.Views;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.ViewModels;

/// <summary>
/// One line of the sort menu: a key to choose, whether it is the one in force, and which way it runs.
/// <para>
/// The menu is a <c>ListView</c> in a flyout rather than a <c>MenuFlyout</c>, because the web client's
/// row is 「勾 + 字段名 + 方向箭头」 and a <c>MenuFlyoutItem</c> can draw a check or an icon but not a
/// second pressable thing at the right edge. Every decision that row needs is made here — which keys this
/// grid may offer, their order, which one is ticked, which arrow it carries — so the page's loop is a
/// translation with no judgement in it and the list can be read without a window on screen.
/// </para>
/// </summary>
/// <param name="Option">The key.</param>
/// <param name="IsChecked">Whether this is the key in force.</param>
/// <param name="Descending">Which way it runs; only drawn on the ticked row.</param>
public sealed record SortEntry(EmbySortOption Option, bool IsChecked, bool Descending, bool CanReverse = true)
{
    /// <summary>What the row says.</summary>
    public string Label => Option.Label;

    /// <summary>The tick, or nothing at all — the empty column is what keeps the labels aligned.</summary>
    public Visibility CheckVisibility => IsChecked ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>The direction arrow, only on the row in force.</summary>
    public Visibility ArrowVisibility => CanReverse ? CheckVisibility : Visibility.Collapsed;

    /// <summary>The arrow itself: the same two glyphs the toolbar's sort button uses.</summary>
    public string Glyph => char.ConvertFromUtf32(Descending ? 0xE70D : 0xE70E);

    /// <summary>What pressing the arrow does, for its accessible name.</summary>
    public string ArrowName => Descending ? UiText.Translate("改为升序") : UiText.Translate("改为降序");
}

/// <summary>
/// 一格筛选条：屏上那句话，加上点掉它这个动作。<see cref="FilterChip"/> 是 Core 那半（这一格是什么、点掉它
/// 要动哪一处），这里加上的只有 <c>x:Bind</c> 要的那个命令。
/// <para>
/// 单独一个类型而不是直接把 <see cref="FilterChip"/> 摆上屏：那一格是 Core 里的一个记录，给它挂一个
/// <c>RelayCommand</c> 就等于把 UI 的东西装进 Core。
/// </para>
/// </summary>
public sealed partial class FilterChipRow
{
    private readonly Action<FilterChip>? _dropChip;
    private readonly Action? _drop;
    private readonly string? _label;

    internal FilterChipRow(FilterChip chip, Action<FilterChip> drop)
    {
        Chip = chip;
        _dropChip = drop;
    }

    /// <summary>飞牛那一套筛选不是 <see cref="FilterChip"/>：它只给一句屏上的字和一个去掉它的动作。</summary>
    internal FilterChipRow(string label, Action drop)
    {
        _label = label;
        _drop = drop;
    }

    internal FilterChip? Chip { get; }

    public string Label => Chip?.Label ?? _label ?? "";

    /// <summary>读屏软件念出来的那一句：光一个片名念不出「点它会怎样」。</summary>
    public string AutomationName => UiText.Format("去掉筛选：{0}", Label);

    [RelayCommand]
    private void Drop()
    {
        if (Chip is { } chip) _dropChip?.Invoke(chip);
        else _drop?.Invoke();
    }
}

/// <summary>收藏页账号筛选浮层的一行；<see cref="Key"/> 为 null 代表全部账号。</summary>
public sealed record FavoriteAccountEntry(string? Key, string Label, bool IsChecked)
{
    public Visibility CheckVisibility => IsChecked ? Visibility.Visible : Visibility.Collapsed;
}

/// <summary>
/// A library, a folder, a season, a person's credits or a set of search results: one grid, whose only
/// difference from the next is the <see cref="LibraryRequest"/> behind it.
/// <para>
/// The paging is hand-written on purpose. <c>ISupportIncrementalLoading</c> is honoured only by the
/// ListViewBase controls; <c>ItemsView</c> and <c>ItemsRepeater</c> ignore it, so the collection would
/// have implemented an interface nothing calls. The page watches its own scroll offset instead and asks
/// here for the next page — which is the one part of this that has to stay in the view, because how far
/// down a list the user is is not something a view model can know.
/// </para>
/// <para>
/// 需求 4 (sort) and 需求 5 (filters) both live here rather than in their controls. Both outlive the
/// flyout they are set from: they go into every query, into the button that shows them, and into
/// settings, so the flyout is the one place that must not own them.
/// </para>
/// </summary>
public sealed partial class LibraryViewModel : PageViewModel
{
    private const string Category = "媒体库";

    /// <summary>Segoe Fluent codepoints; see the note in <see cref="CardItem"/> on why numbers.</summary>
    private const int AscendingIcon = 0xE70E;
    private const int DescendingIcon = 0xE70D;

    /// <summary>
    /// <see cref="_total"/> before the first page comes back, which is what
    /// <see cref="HasMore"/> reads as 「ask and find out」.
    /// </summary>
    private const int NotLoaded = -1;
    private RemovedMedia _removed = new();
    private int _rawReadEnd;

    internal void RememberRemoved(EmbyItem item)
    {
        _rawReadEnd = Math.Max(_rawReadEnd, WindowEnd);
        _removed.Remember(item);
        _queries.Cancel();
        _queryToken = _queries.Begin();
        foreach (var card in Cards.Where(card => _removed.Hides(card.Item)).ToArray())
        {
            card.AbandonPoster();
            Cards.Remove(card);
        }
    }

    /// <summary>An accepted deletion remains true after the initiating page has been released.</summary>
    internal void ConfirmBatchDeletion(EmbyItem item) => _removed.Remember(item);

    /// <summary>
    /// Which grid this is: the navigation payload, and at the same time the witness that
    /// <see cref="Attach"/> has run. The four services below arrive in that same call as non-nullable
    /// parameters, so the one gate every entry point already had covers all five.
    /// </summary>
    private LibraryRequest? _request;
    private IShellActions? _actions;

    private ISettingsService? _settings;
    private EmbyImageStore? _images;
    private IServerCapabilities? _capabilities;

    private Version? SourceServerVersion => _scope?.IsCurrent == true ? _capabilities?.ServerVersion
        : Version.TryParse(_scope?.Connection.ServerVersion, out var version) ? version : null;

    /// <summary>Total the server reported; <see cref="NotLoaded"/> until the first page has come back.</summary>
    private int _total = NotLoaded;

    /// <summary>
    /// 需求 5：what the filter panel is set to. Owned here rather than by the panel, because it outlives
    /// the flyout: it goes into every query, into the badge, and into settings.
    /// </summary>
    private ItemFilters _filters = new();

    /// <summary>
    /// Set while <see cref="SortDescending"/> is being pushed to match a key's default, so its own
    /// change handler does not fire a second reload of the query the key change is already reloading.
    /// </summary>
    private bool _syncingDirection;
    private readonly LoadGeneration _queries = new();
    private readonly LoadGeneration _jumps = new();
    private CancellationToken _queryToken;
    private EmbySessionScope? _scope;
    private EmbySessionScope? _defaultScope;
    private IReadOnlyList<EmbySessionScope> _sources = [];
    private IReadOnlyList<SnapshotSource> _sourceTokens = [];
    private IReadOnlyList<EmbySessionScope> _favoriteAccounts = [];
    private AggregateQueryCursor? _cursor;
    private readonly HashSet<string> _resumeRead = new(StringComparer.Ordinal);
    private BrowseSnapshotStore? _snapshots;
    private string? _snapshotKey;
    private bool _restoredFromCache;
    private string? _retainedNavigationKey;
    private string? _retainedPreferences;
    private long _retainedPermissionRevision;
    private bool Aggregated => _sources.Count > 1;
    // 单来源继续观看同样按服务器消费量计数；补入的下一集只占显示槽，不占 Resume 偏移。
    private bool UsesQueryCursor => Aggregated || IsResumePage || _request?.IsSearch == true;
    private bool SourcesAvailable => _sources.Any(source => source.IsAvailable);
    private bool _active;
    private bool _firstPage;
    private bool _pageFailed;

    public LibraryViewModel()
    {
        Heading = UiText.Translate("媒体库");
        EmptyNotice = UiText.Translate("这里没有内容");
        SearchText = "";
        SortKey = EmbySortBy.Name;
        SortLabel = EmbySortBy.LabelOf(EmbySortBy.Name);
        FilterTooltip = UiText.Translate("筛选");
        CardWidth = Momoka.Infrastructure.CardSize.PosterWidth;
        Cards.CollectionChanged += OnSearchCardsChanged;
        // 每次一页真正到达之后写快照；放在事件里而不是 LoadAsync 里，让「读取」和「记住读到了什么」
        // 各自只有一处，源链接夹具也能继续只提取加载流程。
        PageArrived += CaptureSnapshot;
        UpdateSearchGroupMetrics();
    }

    /// <summary>
    /// Raised after a page of rows has been added. The page answers it by asking for one more if the
    /// window is still not full; see <see cref="LibraryPage"/>.
    /// </summary>
    internal event Action? PageArrived;

    /// <summary>
    /// 筛选、排序或分区切换会把整面墙重查一遍：在旧行被清掉之前发一次，页面据此给第一批结果留一段
    /// 整墙淡入。分页追加不走这里 —— 滚动加载更多只加行，不该整面重播。
    /// </summary>
    internal event Action? ResultsReset;

    public ObservableCollection<CardItem> Cards { get; } = [];

    /// <summary>
    /// 这一页的名字（库名、文件夹名、人名、搜索词）。**页头 2026-09-11 删掉之后它不再上屏** —— 留着是因为
    /// 日志和自检拿它认人（<c>LibraryPage.HeadingText</c>：<c>--show-library</c> 那几行、自检的「媒体库页面
    /// 「电影」N 张卡片」）。要删它得先给这两处另找一个说法。
    /// </summary>
    [ObservableProperty]
    public partial string Heading { get; set; }

    /// <summary>
    /// 这一面网格上每张卡建出来、画出来的宽度，固定是 <see cref="CardSize.PosterWidth"/>（装机那一档 170）。
    /// <para>
    /// The grid used to be the one place the setting did not reach: the markup carried
    /// <c>CardWidth="170" PosterHeight="255" MinItemWidth="170"</c> as literals, so moving 设置 → 海报宽度
    /// resized the home page's rows and left the library — the page the setting is obviously about —
    /// exactly as it was. The view model owned the number from then on; 2026-09-05 the setting itself was
    /// deleted and the number settled back to the one constant every page shares. The property stays
    /// because the pages and the self-check read the width here, and <see cref="RowHeight"/> and
    /// <see cref="CellWidth"/> ride on its announcement.
    /// </para>
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RowHeight), nameof(CellWidth))]
    public partial int CardWidth { get; set; }

    private static string Glyph(int codepoint) => char.ConvertFromUtf32(codepoint);
}
