using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Configuration;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.MoviePilot;
using Momoka.Mpv;
using Momoka.Playback;
using Momoka.Services;
using Momoka.Shell.Localization;
using Momoka.Shell.Media;
using Momoka.Shell.Security;
using Momoka.Theming;
using Momoka.Updates;

namespace Momoka.Shell.ViewModels;

/// <summary>One card on the settings page: a heading, a sentence about it, and the rows under it.</summary>
public sealed partial class SettingSection : ObservableObject
{
    internal SettingSection(string category, string title, string description, IReadOnlyList<SettingRow> rows)
    {
        Category = category;
        Title = title;
        Description = description;
        Rows = new ObservableCollection<SettingRow>(rows);
        Rows.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(Count));
            OnPropertyChanged(nameof(DisplayCount));
            OnPropertyChanged(nameof(SectionVisibility));
            UpdateFirstRow();
        };
        UpdateFirstRow();
    }

    /// <summary>
    /// 每张卡的第一行不画顶上那条分隔线（见 <see cref="SettingRow.DividerThickness"/>）。行表原地增删之后
    /// 首行会换人，所以每次变动都重排一遍 —— 一张卡最多几十行，重排一遍比记住「谁曾经是第一行」便宜得多，
    /// 也不会出现两行都当自己不是首行、或者一行都不画线的空档。
    /// </summary>
    private void UpdateFirstRow()
    {
        for (var index = 0; index < Rows.Count; index++) Rows[index].IsFirstRow = index == 0;
    }

    /// <summary>
    /// The entry in the left-hand list that shows this card. Kept separate from <see cref="Title"/> because
    /// several cards can share one category — 「画质与着色器」 under 「视频输出」 — and matching
    /// the two by substring, as this page used to, makes every future heading a trap.
    /// </summary>
    public string Category { get; }

    public string Title { get; private set; }

    // 保留飞牛「外观」与通用「界面」的分类别名，首组用内容标题。
    public string DisplayTitle => UiText.Translate(Category == "界面" && Title is "界面" or "外观" ? "颜色与显示" : Title);

    // 搜索结果只有恢复入口时，不再给它挂上「退出、跳过」标题。
    [ObservableProperty]
    public partial Visibility HeadingVisibility { get; set; } = Visibility.Visible;

    /// <summary>
    /// 同一张卡挂两个左栏入口时改抬头：飞牛的「外观」就是「界面」卡，选中哪一项，卡上就写哪一项，
    /// 否则左栏说「外观」、右边却写「界面」。别的卡不动。
    /// </summary>
    internal void Retitle(string title)
    {
        if (string.Equals(Title, title, StringComparison.Ordinal)) return;
        Title = title;
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(DisplayTitle));
    }

    public string Description { get; }

    public string DisplayDescription
    {
        get
        {
            // This is an app-owned fixed prefix, not a general rule for arbitrary text.
            const string NextPlaybackPrefix = "自动保存，下次播放生效。";
            if (!Description.StartsWith(NextPlaybackPrefix, StringComparison.Ordinal)) return UiText.Translate(Description);
            var note = Description[NextPlaybackPrefix.Length..].TrimStart();
            return UiText.Translate(NextPlaybackPrefix) + (note.Length == 0 ? "" : " " + UiText.Translate(note));
        }
    }

    public Visibility DescriptionVisibility =>
        string.IsNullOrWhiteSpace(Description) ? Visibility.Collapsed : Visibility.Visible;

    public ObservableCollection<SettingRow> Rows { get; }

    /// <summary>
    /// 从属行原地增删，保留仍在场的控件和输入焦点；不整卡替换，WinUI 才能给增删与补位做过渡。
    /// 类型变化（如可编辑选择变只读文字）必须替换；标签相同但类型不同不复用旧模板。
    /// 同一张卡里期望行的「标签＋类型」必须唯一 —— 复用就按这两样找，重复会让两条期望行拿到同一个实例。
    /// 隐藏行的值仍在设置里，恢复时新行从该值读取；这里不写盘。
    /// </summary>
    internal void UpdateRows(IReadOnlyList<SettingRow> desired)
    {
        var rows = desired.Select(row =>
        {
            var existing = Rows.FirstOrDefault(current => current.Label == row.Label && current.GetType() == row.GetType());
            if (existing is null) return row;
            existing.Restate(row.Note);
            switch (existing, row)
            {
                case (SettingChoiceRow current, SettingChoiceRow updated):
                    current.ReseedSelection(updated.Selected?.Label);
                    break;
                case (SettingToggleRow current, SettingToggleRow updated):
                    current.Reseed(updated.IsOn);
                    break;
                case (SettingFactRow current, SettingFactRow updated):
                    current.Value = updated.Value;
                    break;
                case (SettingSliderRow current, SettingSliderRow updated):
                    current.Reseed(updated.Value);
                    break;
                case (SettingShortcutRow current, SettingShortcutRow updated):
                    current.ComboText = updated.ComboText;
                    break;
            }
            return existing;
        }).ToArray();
        for (var index = Rows.Count - 1; index >= 0; index--)
            if (!rows.Contains(Rows[index])) Rows.RemoveAt(index);
        for (var index = 0; index < rows.Length; index++)
        {
            var current = Rows.IndexOf(rows[index]);
            if (current < 0) Rows.Insert(index, rows[index]);
            else if (current != index) Rows.Move(current, index);
        }
    }

    /// <summary>
    /// 卡片牌子右端那个读数：这张卡管着几件事。
    /// <para>
    /// 数的是设置的件数，不是树上的容器数（那是 <see cref="SettingsViewModel.Containers"/> 的活）—— 一组
    /// 开关是好几件事，而包着它们的那一行本身不是一件；颜色模式的三块预览算一项。
    /// </para>
    /// </summary>
    public string Count => $"{Rows.Sum(row => row is SettingToggleGroupRow group ? group.Toggles.Count : 1)} 项";

    public string DisplayCount => Rows.Sum(row => row is SettingToggleGroupRow group ? group.Toggles.Count : 1)
        + " " + UiText.Translate("项");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SectionVisibility))]
    public partial bool IsVisible { get; set; }

    /// <summary>
    /// Every card is built and kept; picking a category only changes which one is shown. The page has no
    /// server data in it, so building all of them costs nothing measurable, and a card that stays alive
    /// keeps any half-typed text across a trip through the category list.
    /// <para>
    /// 一行都不剩的卡整张收起（2026-10-27，弹幕拆成三张之后）：分类选中不等于这张卡有话说 —— 服务关着时
    /// 「显示与外观」「类型与屏蔽」两卡的行会全部收走，留着就是屏上两张只有标题的空卡。
    /// </para>
    /// </summary>
    public Visibility SectionVisibility =>
        IsVisible && Rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
}

/// <summary>
/// The settings page, as data. Builds the cards and their rows out of <see cref="AppSettings"/> and
/// the mpv option catalogues, and saves the settings document on every edit.
/// <para>
/// There is no 「loading」 flag here. Each row reads its starting value in its own constructor and only
/// writes from that point on, so nothing has to suppress writes while the page is being built — which is
/// what the page-wide flag was for, and it had to be held during any programmatic refresh, suppressing
/// genuine edits along with the spurious ones.
/// </para>
/// </summary>
public sealed partial class SettingsViewModel : PageViewModel
{
    private static readonly (string Label, MpvBackendKind Value)[] Backends =
    [
        ("内置播放器（libmpv）", MpvBackendKind.BuiltInLibMpv),
        ("外部 mpv.exe（独立窗口）", MpvBackendKind.ExternalMpv)
    ];

    private static readonly (string Label, VideoPipelineKind Value)[] Pipelines =
    [
        ("集成模式（在主窗口播放）", VideoPipelineKind.Integrated),
        ("独占模式（单独的视频窗口）", VideoPipelineKind.Standalone)
    ];

    private static readonly (string Label, SkipSectionMode Value)[] SkipModes =
    [
        ("询问（显示跳过按钮）", SkipSectionMode.Ask),
        ("自动跳过", SkipSectionMode.Auto),
        ("关闭", SkipSectionMode.Off)
    ];

    // 媒体源排序（「在设置中新增自定义选项，媒体源排序 默认/新入库在前」，2026-09-24）。两档照他点的名。
    private static readonly (string Label, Emby.MediaSourceOrder Value)[] MediaSourceOrders =
    [
        ("默认", Emby.MediaSourceOrder.Default),
        ("新入库在前", Emby.MediaSourceOrder.NewestFirst)
    ];

    private static readonly (string Label, SubtitleMode Value)[] SubtitleModes =
    [
        ("总是显示匹配字幕", SubtitleMode.Always),
        ("只显示强制字幕", SubtitleMode.ForcedOnly),
        ("音轨为外语时显示", SubtitleMode.ForeignAudioOnly),
        ("从不显示", SubtitleMode.Off)
    ];

    // 封面文字对齐（设置 → 界面，2026-11-28 用户令「在设置中新增居中还是向左对齐的选项」）。装机默认向左对齐，
    // 居中保留成可选项。
    private static readonly (string Label, string Value)[] CardCaptionAlignments =
    [
        ("居中", CardCaption.Center),
        ("向左对齐", CardCaption.Left)
    ];

    private ISettingsService? _settings;
    private ISecretProtector _secretProtector = DpapiSecretProtector.Instance;
    private ShaderStaging? _shaders;
    private FontLibrary? _fonts;
    private AppPaths? _paths;
    private Platform.ISystemLauncher? _launcher;
    private Platform.IStartupRegistration? _startup;
    private string? _startupReloadReadFailure;
    private IServerCapabilities? _capabilities;
    private readonly LoadGeneration _administrationLoads = new();
    private bool _active;
    private readonly Dictionary<string, (EmbySessionScope Scope, long Revision, IReadOnlyList<ServerSettingsPluginPage> Pages)> _administrationPages = new(StringComparer.Ordinal);
    private bool _disposed;
    private MoviePilotService? _moviePilot;
    private MoviePilotCredentials? _moviePilotCredentials;
    private SettingMoviePilotRow? _moviePilotRow;
    private SettingSection? _aniBtDownloadCard;
    private SettingChoiceRow? _aniBtDownloaderRow;
    private SettingTextRow? _aniBtPathRow;
    private SettingFactRow? _aniBtDownloadFact;
    private CancellationTokenSource? _aniBtDownloadLoad;
    private string _aniBtDownloadRowsStamp = "";
    private string _aniBtDownloadLoadedStamp = "";
    private string _aniBtDownloadFailedStamp = "";
    private string _aniBtDownloadLoadingStamp = "";
    private UpdateClient? _updates;
    private SettingFontRow? _subtitleFont;
    private AudioDeviceCatalogue? _audioDevices;
    private SettingChoiceRow? _audioDevice;
    private SettingSubtitlePreviewRow? _subtitlePreview;
    private Func<Task>? _pushSubtitleStyle;

    /// <summary>「关于」卡上图片缓存两行的数据来源；没有接上（测试路径）时那两行只是不更新。</summary>
    private EmbyImageStore? _images;

    /// <summary>「关于」卡上那行图片缓存读数，握着一清空之后当场改它（同 <see cref="_updateRow"/> 的理由）。</summary>
    private SettingFactRow? _imageCache;

    /// <summary>「把 截图保存目录 推给正在播的那部」，见 <see cref="Attach"/> 的 <c>pushScreenshotDirectory</c>。</summary>
    private Func<string, Task>? _pushScreenshotDirectory;

    /// <summary>「把 截图格式与画质 推给正在播的那部」，见 <see cref="Attach"/> 的 <c>pushScreenshotOptions</c>。</summary>
    private Func<Task>? _pushScreenshotOptions;

    /// <summary>
    /// 「关于」卡上那行「截图目录」，握着好让「播放行为」卡上的目录一改它就当场跟上（同 <see cref="HomeRows"/>
    /// 那样握着一行的理由）。只在 <see cref="AboutCard"/> 建出来时有值；没有「关于」卡（测试路径）就是 null，
    /// 改目录那一头 null 检查过。
    /// </summary>
    private SettingFactRow? _screenshotFact;

    /// <summary>
    /// 「关于」卡上那行「检查新版本」，握着好在按下去之后当场改它那一行读数（同 <see cref="_screenshotFact"/>
    /// 握着一行的理由）。只在 <see cref="AboutCard"/> 建出来时有值；没有「关于」卡（测试路径）就是 null，
    /// 手动检查那一头 null 检查过。
    /// </summary>
    private SettingFactRow? _updateRow;

    private CancellationTokenSource? _updateCheck;
    internal event Action<AppRelease?>? UpdateChanged;

    /// <summary>
    /// 当前账号可见的服务端管理页名单：Emby 是「通知」加上三段服务器目录（控制台、通用、用户……
    /// 以及服务器插件页），Jellyfin 是五段服务器目录（控制台、常规、用户、媒体库、插件页……），
    /// 飞牛影视是「影视服务器」组的四个原生页。Plex 没有。
    /// <para>
    /// 2026-10-19 用户令：「把这些分区和功能移左边设置栏里……删除网页控制台分区」。Emby／Jellyfin 的
    /// 「网页控制台」从此都不再单列，服务器目录的第一项「控制台」就是同一页。
    /// </para>
    /// </summary>
    public IReadOnlyList<string> ServerAdministrationCategories => _serverAdministrationCategories;

    private IReadOnlyList<string> _serverAdministrationCategories = [];
    private IReadOnlyList<ServerSettingsMenuGroup> _serverGroups = [];
    private IReadOnlyList<ServerSettingsMenuEntry> _serverEntries = [];
    private IReadOnlyDictionary<string, string> _serverRoutes = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// 清空/重排平铺名单时保住选中项。它有自己的一小段防抖：<see cref="SelectedCategory"/> 是键，
    /// <see cref="SelectedEntry"/> 是左栏与紧凑下拉共用的那一项。
    /// </summary>
    private bool _syncingSelection;

    /// <summary>分区标题偶尔被键盘或自动化选中时，选择退回这里——上一次真正打开的页面。</summary>
    private SettingsCategoryEntry? _lastSelectableEntry;

    /// <summary>飞牛影视「帐号」组的两个内嵌页；「外观」映射到现有「界面」卡，不另造一页。</summary>
    private static readonly string[] FnNasAccountHostedCategories = [FnNasPasswordCategory, FnNasPreferencesCategory];
    private static readonly string[] FnNasAccountCategories = [FnNasPasswordCategory, FnNasPreferencesCategory, FnNasAppearanceCategory];
    private IReadOnlyList<string> _fnNasAccountHosted = [];
    private bool _showsFnNasAccount;

    /// <summary>
    /// 管理组是否显示。初始表用于离线布局；接入能力服务后，在请求前同步真实身份与产品。
    /// Jellyfin 只在确认管理员时显示，Emby 保留未知权限时的既有回退行为。
    /// </summary>
    private bool _showsServerAdministration = true;
    private MediaServerKind _administrationKind;

    /// <summary>
    /// 左栏那一列的分组，见 <see cref="CategoryGroups"/>。
    /// </summary>
    private IReadOnlyList<SettingsCategoryGroup> _categoryGroups = [];

    /// <summary>
    /// 建左栏初表：只有 Momoka 自己的一组。服务器目录要等 <see cref="RefreshServerAdministrationAsync"/>
    /// 按真实产品与账号权限填进来 —— 初表不该先猜一个 Emby，再从屏上换成 Jellyfin。
    /// </summary>
    public SettingsViewModel()
    {
        InitializeSettingsSearch();
        _categoryGroups = BuildCategoryGroups(serverAdministration: false, MediaServerKind.Emby, fnNasAccount: false);

        Categories.Clear();
        foreach (var entry in _categoryGroups.SelectMany(group => group.Entries))
            Categories.Add(entry);
        SelectedEntry = Categories.FirstOrDefault();
    }

    /// <summary>
    /// The capabilities this page needs, and nothing else: the settings document with its write-back, the
    /// shader catalogue the 着色器 card offers, the machine's fonts for the 字幕 card's picker, — for the
    /// 关于 card — where this app keeps its files and how to show a folder, and what the signed-in account is
    /// allowed to administer. Named rather than handed the whole composition root — a page that edits settings
    /// has no business being able to reach the session or the player.
    /// </summary>
    /// <param name="capabilities">
    /// 当前账号是不是服务器管理员 —— 左栏「通知」「网页控制台」（以及飞牛影视那一组）的显隐由它决定，见
    /// <see cref="RefreshServerAdministrationAsync"/>。收窄过的能力而不是会话本身：这一页要知道的只有
    /// 「这个账号能不能管服务器」这一位，上面那句「够不着会话」照旧成立。
    /// </param>
    /// <param name="pushSubtitleStyle">
    /// 「把 字幕外观 推给正在播的那部片子」, handed over as one method rather than as the player it belongs to —
    /// which is how this page gains that one ability without gaining 播放 / 停止 / 跳转 along with it, and how
    /// the sentence above stays true. <see cref="PlaybackService.ApplySubtitleStyleAsync"/> is what arrives
    /// here; it does nothing when nothing is playing, so this page never has to ask.
    /// </param>
    /// <param name="pushScreenshotDirectory">
    /// 「把 截图保存目录 推给正在播的那部片子」, same seam as <paramref name="pushSubtitleStyle"/> one slot up:
    /// <see cref="PlaybackService.ApplyScreenshotDirectoryAsync"/> arrives, nothing else of the player does,
    /// and nothing is playing means nothing happens.
    /// </param>
    /// <param name="pushScreenshotOptions">
    /// 「把 截图格式与画质 推给正在播的那部片子」, the same seam one more time:
    /// <see cref="PlaybackService.ApplyScreenshotOptionsAsync"/> arrives — it reads the settings itself, so
    /// the rows only have to say 「推一遍」. Nothing playing means nothing happens.
    /// </param>
    /// <param name="startup">
    /// 开机自启那一格：它读写的不是设置文件而是机器上的启动项（HKCU 的 Run），所以这一页要的是「这台机器上这一
    /// 条此刻在不在、拨一下改得动吗」，见 <see cref="StartupRow"/>。打包安装（MSIX）之后它答
    /// <see cref="Platform.IStartupRegistration.Available"/> 为假，那一行整个不显示。
    /// </param>
    /// <param name="updates">
    /// 「关于」卡上那颗手动「检查新版本」用的：去项目的发布页问一句有没有比这一版新的。交出去的是一个客户端而不是
    /// 一个方法，因为这一页要的正是「查一次」这一件事的全部结果（有没有新版、新版是哪一版、它的页面在哪），
    /// 而打开那个页面仍走这一页本来就有的 <see cref="Platform.ISystemLauncher"/>。
    /// </param>
    internal void Attach(
        ISettingsService settings,
        ShaderStaging shaders,
        FontLibrary fonts,
        AppPaths paths,
        Platform.ISystemLauncher launcher,
        Platform.IStartupRegistration startup,
        AudioDeviceCatalogue audioDevices,
        Func<Task> pushSubtitleStyle,
        Func<string, Task> pushScreenshotDirectory,
        Func<Task> pushScreenshotOptions,
        MoviePilotService moviePilot,
        MoviePilotCredentials moviePilotCredentials,
        UpdateClient updates,
        IServerCapabilities capabilities,
        EmbyImageStore? images = null,
        SubtitleTranslationCredentials? translationCredentials = null,
        ISecretProtector? protector = null)
    {
        if (_disposed) return;
        Activate();
        if (!ReferenceEquals(_capabilities, capabilities)) _administrationPages.Clear();
        _settings = settings;
        _secretProtector = protector ?? DpapiSecretProtector.Instance;
        _shaders = shaders;
        _fonts = fonts;
        _paths = paths;
        _launcher = launcher;
        _startup = startup;
        _capabilities = capabilities;
        _audioDevices = audioDevices;
        _pushSubtitleStyle = pushSubtitleStyle;
        _pushScreenshotDirectory = pushScreenshotDirectory;
        _pushScreenshotOptions = pushScreenshotOptions;
        _moviePilot = moviePilot;
        _moviePilotCredentials = moviePilotCredentials;
        _updates = updates;
        _images = images;
        _translationCredentials = translationCredentials;
    }

    /// <summary>自检读的：管理员才看得见的那几个入口这会儿是收着的吗（非管理员账号下是）。</summary>
    internal bool ServerAdministrationHidden => !_showsServerAdministration;

    /// <summary>探针读的：飞牛「帐号」组这会儿在不在。</summary>
    internal bool FnNasAccountShown => _showsFnNasAccount;

    /// <summary>
    /// 按当前账号的管理员身份与产品决定服务端设置入口在不在，并在它们该收起时把落点收回第一张卡。
    /// <para>
    /// <summary>把一份建好的卡按次序加进 Sections。拆成多张的分类各有一个 XxxSections()，不在这里逐张写。</summary>
    private void AddCards(IReadOnlyList<SettingSection> sections)
    {
        foreach (var section in sections) Sections.Add(section);
    }

    /// <summary>
    /// Re-enumerates the 音频输出设备 row on a cached page's re-entry. The page is deliberately cached
    /// (half-typed text survives navigation), so ReloadAsync does not run again. The device list is a reading,
    /// not a preference; shared settings may also change dependent rows' applicability while the page is away.
    /// Only those dependent rows and changed controlling values update, preserving unrelated in-progress edits.
    /// </summary>
    internal Task RefreshAudioDevicesAsync()
    {
        // 缓存重入只原位增删适用性变化的从属行，不整页 Reload，也不改半输入与保存状态。
        RefreshSettingsApplicability();
        return FillAudioDevicesAsync();
    }

    /// <summary>
    /// Hands the 音频输出设备 row the machine's real devices once they have been enumerated. Same shape and same
    /// reason as <see cref="FillFontsAsync"/>: the list comes out of a throwaway libmpv context, which is tens
    /// of milliseconds of native work, and the page is worth more than that one row being complete on the first
    /// frame. Until it lands the row holds 「跟随系统默认设备」 plus whatever the settings file names.
    /// </summary>
    private async Task FillAudioDevicesAsync()
    {
        if (_audioDevices is null || _audioDevice is null) return;

        var row = _audioDevice;
        var devices = await _audioDevices.LoadAsync().ConfigureAwait(true);
        if (!ReferenceEquals(row, _audioDevice)) return;

        var audio = Settings.Audio;
        var (choices, selected) = DeviceChoices(audio, devices);
        row.Fill(choices, selected);
    }

    /// <summary>
    /// The 音频输出设备 drop-down: 「跟随系统默认设备」 first, then whatever mpv found. Passing an empty list is
    /// the normal first-frame state and the permanent state on a machine where libmpv could not enumerate —
    /// the row is still usable, it just offers the default and whatever the settings file names.
    /// <para>
    /// mpv's own <c>auto</c> entry never reaches here: <see cref="AudioDeviceCatalogue.Selectable"/> drops it,
    /// in Core, where a unit test can hold it down. Leaving it in put the same behaviour on the list twice —
    /// 「跟随系统默认设备」 and, right underneath, mpv's English 「Autoselect device」. Two rows for one answer is
    /// bad enough; picking the second one also stored <c>auto</c> instead of the empty string, so the row
    /// afterwards read 「Autoselect device」 to somebody who believed he had chosen the system default.
    /// </para>
    /// </summary>
    private (List<SettingChoice> Choices, SettingChoice? Selected) DeviceChoices(
        AudioSettings audio,
        IReadOnlyList<AudioDevice> devices)
    {
        (string Label, string Value)[] options =
        [
            ("跟随系统默认设备", ""),
            .. devices.Select(device => (Label: device.Label, Value: device.Name))
        ];

        return Options(
            options,
            () => audio.Device,
            value => audio.Device = value,
            StringComparer.OrdinalIgnoreCase,
            stored => UiText.Format("{0}（已保存，本次内置设备名单中未找到）", stored));
    }

    /// <summary>
    /// Hands the font picker the machine's families once they have been read. Awaited by nobody — the page
    /// is shown before this returns — so the row filling itself is the only visible effect.
    /// </summary>
    private async Task FillFontsAsync()
    {
        if (_fonts is null || (_subtitleFont is null && _danmakuFont is null && _appearance is null))
        {
            // Nothing to wait for: without a library the row keeps the one family the settings file names.
            FontsReady = true;
            return;
        }

        var catalogue = await _fonts.LoadAsync().ConfigureAwait(true);

        // The row may have been rebuilt while the scan ran — a second visit to the page does that — so the
        // current one is asked for rather than the one captured above.
        _subtitleFont?.Fill(catalogue);
        _danmakuFont?.Fill(catalogue);
        _appearance?.FillFonts(catalogue);
        FontsReady = true;
    }

    /// <summary>
    /// 「恢复默认」「恢复配置」都要弹一次确认框，而 <c>ContentDialog</c> 同时只许一个 —— 这一挡挡掉对话框还没
    /// 合上时的第二次点击。备份不弹框（它不动任何东西），不占这一挡。
    /// </summary>
    private bool _restoring;

    /// <summary>存文件框：取消返回 null，打开失败由备份命令处理。见 <see cref="Views.SettingsFile"/>。</summary>
    internal delegate Task<string?> SaveFileRequest(string suggestedName);

    /// <summary>开文件框：回来的是用户挑的那个文件的路径（取消或弹不出来是 null）。见 <see cref="Views.SettingsFile"/>。</summary>
    internal delegate Task<string?> OpenFileRequest();

    private SaveFileRequest? _saveFile;
    private OpenFileRequest? _openFile;

    /// <summary>
    /// 页面把两个文件框交进来（备份要存、恢复配置要开），和基类的 <c>UseConfirm</c> 交确认框是同一手：文件框
    /// 要页面的 <see cref="Microsoft.UI.Xaml.XamlRoot"/> 才拿得到窗口句柄，摆得出它的只有页面。
    /// </summary>
    internal void UseFilePickers(SaveFileRequest save, OpenFileRequest open)
    {
        _saveFile = save;
        _openFile = open;
    }

    /// <summary>
    /// 自检用：备份 / 恢复配置那两颗按钮的文件框接上了没有 —— 没接上点下去弹不出框，什么都不会发生，屏上一个
    /// 字都不说（同基类的 <c>CanConfirm</c> 盯确认框那根线）。
    /// </summary>
    internal bool CanPickFiles => _saveFile is not null && _openFile is not null;

    private void ShowCategory(string category)
    {
        var sectionCategory = SectionForCategory(category);
        if (sectionCategory != MoviePilotCategory) _moviePilotRow?.ClearOneTimeCode();
        foreach (var section in Sections)
        {
            section.IsVisible = string.Equals(section.Category, sectionCategory, StringComparison.Ordinal);
            if (section.Category == "界面" && section.Title is "界面" or FnNasAppearanceCategory)
                section.Retitle(string.Equals(category, FnNasAppearanceCategory, StringComparison.Ordinal) ? FnNasAppearanceCategory : "界面");
        }

        // 主页那张版面表只在它显示着的时候重填。收着的时候 ListView 不重排，重填进来的那几排只建得出容器、
        // 套不上模板 —— 用户回到这一页看到的是几个空盒子（见 RefreshHomeRows）。
        if (string.Equals(sectionCategory, FirstCardCategory, StringComparison.Ordinal)) RefreshHomeRows();
    }

    private AppSettings Settings => _settings!.Settings;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UnsavedVisibility), nameof(RetrySaveVisibility))]
    [NotifyCanExecuteChangedFor(nameof(RetrySaveCommand))]
    public partial bool HasUnsavedChanges { get; set; }

    public Visibility UnsavedVisibility => Show(HasUnsavedChanges);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UnsavedMessage), nameof(RetrySaveVisibility))]
    [NotifyCanExecuteChangedFor(nameof(RetrySaveCommand))]
    private partial SettingsSavePause SavePause { get; set; }

    internal static string? SavePauseMessage(SettingsSavePause reason) => reason switch
    {
        SettingsSavePause.LegacyProtection => UiText.Translate("无法加密旧版账号凭据，已保留原设置，本次暂停保存。请检查 Windows 用户环境后重启 Momoka。"),
        SettingsSavePause.OriginalUnavailable => UiText.Translate("无法读取或保留原设置，本次暂停保存。请检查文件占用和权限后重启 Momoka。"),
        _ => null
    };

    public string UnsavedMessage => SavePauseMessage(SavePause)
        ?? UiText.Translate("修改仍在本次运行中生效，但关闭程序后可能丢失。请检查磁盘空间和目录权限后重试。");
    private bool CanRetrySave => HasUnsavedChanges && SavePause == SettingsSavePause.None;
    public Visibility RetrySaveVisibility => Show(CanRetrySave);

    /// <summary>
    /// 缓存页重入时只对齐共享服务的保存结果；别的页面也可能保存成功或失败。
    /// 不重建卡片、不写盘，保留半输入、分类与集合实例；属性通知同时更新提示和重试命令。
    /// </summary>
    internal void SyncSaveState()
    {
        if (_settings is not { } settings) return;
        SavePause = settings.SavePause;
        HasUnsavedChanges = settings.HasUnsavedChanges;
    }

    private void Save()
    {
        if (_settings is null) return;
        _settings.TrySave();
        SyncSaveState();
    }

    private void SaveDeferred()
    {
        if (_settings is null) return;
        _settings.SaveDeferred();
        SyncSaveState();
    }

    /// <summary>设置窗口 X/隐藏和页面释放都排空；共享服务不因页取消而丢掉最后值。</summary>
    internal async Task FlushSettingsAsync()
    {
        if (_settings is not { } settings) return;
        var saved = await settings.FlushAsync().ConfigureAwait(true);
        if (_disposed || !_active || !ReferenceEquals(_settings, settings)) return;
        SyncSaveState();
        if (!saved && CanRetrySave)
            Notify(null, UiText.Translate("设置保存失败，修改仍在本次运行中生效；请重试保存。"), InfoBarSeverity.Error);
    }

    [RelayCommand(CanExecute = nameof(CanRetrySave))]
    private void RetrySave()
    {
        SyncSaveState();
        if (!CanRetrySave || _settings is null) return;
        Save();
        if (!HasUnsavedChanges) Notify(null, UiText.Translate("设置已保存。"), InfoBarSeverity.Success);
    }

    /// <summary>
    /// 自检：把这一行拨动一格，看图片仓库的预算跟不跟得上，再拨回去。
    /// <para>
    /// **只拨一格（±1 MB）**，不是拨到上限。两个理由：拨到上限对「上限本来就是上限」的人是一次空操作
    /// （<c>SettingNumberRow.Value</c> 是 <c>[ObservableProperty]</c>，相等就直接返回，<c>after</c> 一次都不跑），
    /// 这一关于是变成一句永远为真的空话；而万一还原那一步没走到，留在设置文件里的差别只有 1 MB，不是「上限没了」。
    /// </para>
    /// </summary>
    internal (bool Ok, string Detail)? MeasureImageBudget(Emby.EmbyImageStore images)
    {
        if (ImageBudget is not { } row) return null;

        var before = Settings.Ui.ImageCacheMegabytes;
        var probe = before < Emby.ImageCachePolicy.MaxMegabytes ? before + 1 : before - 1;

        var agreedBefore = images.MaxBytes == Emby.ImageCachePolicy.BudgetBytes(before);

        row.Value = probe;
        var moved = Settings.Ui.ImageCacheMegabytes == probe;
        var followed = images.MaxBytes == Emby.ImageCachePolicy.BudgetBytes(probe);

        row.Value = before;
        var restored = Settings.Ui.ImageCacheMegabytes == before
            && images.MaxBytes == Emby.ImageCachePolicy.BudgetBytes(before);

        return (agreedBefore && moved && followed && restored,
            $"设置里 {before} MB、仓库 {images.MaxBytes / 1024 / 1024} MB（一致={agreedBefore}）"
            + $"；拨到 {probe} MB → 设置{(moved ? "跟上" : "没跟上")}、仓库{(followed ? "跟上" : "没跟上")}"
            + $"；拨回 {before} MB → {(restored ? "两头都还原了" : "没还原")}"
            + $"；范围 {Emby.ImageCachePolicy.MinMegabytes}–{Emby.ImageCachePolicy.MaxMegabytes}");
    }

    /// <summary>
    /// 自检：排序表与存档中当前可用的版面对账。当前来源的缓存库名应保留，其它来源不应进入可选项；
    /// 隐藏记录仍留在完整存档，所以不能再拿全局行数当作屏上行数。
    /// </summary>
    internal (bool Ok, string Detail)? MeasureHomeRows()
    {
        if (HomeRows is not { } row) return null;

        var saved = CurrentHomeRows();
        var keys = row.Rows.Select(choice => choice.Key).ToList();
        var ok = keys.Count == saved.Count
            && saved.Select(entry => entry.Key).SequenceEqual(keys, StringComparer.Ordinal);

        return (ok, $"表里 {keys.Count} 排、当前可用 {saved.Count} 排"
            + $"：{(keys.Count == 0 ? "无" : string.Join('、', row.Rows.Select(choice =>
                $"{choice.Caption}{(choice.Visible ? "✓" : "✗")}")))}");
    }

    internal void RefreshControlColumnWidth()
    {
        foreach (var section in Sections)
            foreach (var row in section.Rows)
                row.RefreshControlColumnWidth();
    }

    /// <summary>
    /// 关于分类里的「启动」卡（用户令 2026-11-16：「设置中的开机自启移动到关于中」）。
    /// 这一行写的不是设置文件，而是机器上的启动项；打包安装（MSIX）办不到这一条，整张卡随那一行一起收起。
    /// </summary>
    private IReadOnlyList<SettingSection> StartupSections()
    {
        var rows = new List<SettingRow>();
        if (_startup is { Available: true }) rows.Add(StartupRow());
        return
        [
            new SettingSection("关于", "启动",
                "登录 Windows 之后要不要自动打开 Momoka。这一项改的是机器上的启动项，不进设置文件。", rows)
        ];
    }

    /// <summary>
    /// 恢复默认 / 恢复配置 改完设置文档之后的善后（落盘那一步在各自调用方，因为两条各 Save 一次）。三件一件都
    /// 不能少，而少了哪一件屏上都只是「设置了但没用」：主题当场重刷（不然颜色要等下次启动才变），
    /// <see cref="ShellPrefs"/> 喊一声（侧边栏、图片缓存上限、主页版面改完当场生效的唯一一根线 —— 设置页开在
    /// 另一个窗口，手上没有主窗口的 HWND、也没有主页那一页），整页重建（每一行只在造出来时读一次设置、此后
    /// 只写，见类注释，不重建的话文件已经变了、屏上六十行还是旧的）。重建走 <see cref="ReloadAsync"/> 本身，
    /// 字体名单按进程缓存；音频设备每次重建重新枚举，旧名单不能当成设备仍在线的依据。
    /// </summary>
    private async Task ReapplyAndReloadAsync(string notice)
    {
        var ui = Settings.Ui;
        ThemeHost.Apply(ui);
        // 侧边栏「媒体库 + 订阅」那一段的次序也来自这份设置：导入或恢复默认之后要让外壳重排一次。
        ShellPrefs.ApplySidebar(ui);
        ShellPrefs.Apply(ui);
        // 恢复默认／恢复配置后的「Emby 实时库通知」也要当场生效（默认关闭）；只重挂实时通道。
        ShellPrefs.ApplyEmbyRealtime(ui);
        ShellPrefs.ApplyTrailers(Settings.Trailer);
        ShellPrefs.ApplyShortcuts();
        ShellPrefs.ApplyDanmaku();
        ShellPrefs.ApplySubtitleTranslation();
        // 独占模式那个开关同样住在视频窗脚本里：恢复默认／恢复配置把这一格盖回去之后也要推一次。
        ShellPrefs.ApplyActivationClick();
        ShellPrefs.ApplyPlayerDisplay();

        // 建行同步完成，后续 Task 只等字体/设备：在 await 前保留本次启动初读错误，不能借另一轮的读数。
        var reload = ReloadAsync();
        var startupReadFailure = _startupReloadReadFailure;
        await reload.ConfigureAwait(true);
        await ReapplyPlaybackPreferencesAsync(notice, startupReadFailure).ConfigureAwait(true);
    }

    /// <summary>恢复/导入共有的播放设置收尾；与窗口重建分开，使用同一批已恢复的内存设置。</summary>
    private async Task ReapplyPlaybackPreferencesAsync(string notice, string? startupReadFailure = null)
    {
        var subtitlesApplied = await PushSubtitleStyleAsync().ConfigureAwait(true);
        var screenshotsApplied = await PushScreenshotOptionsAsync().ConfigureAwait(true);
        AnnounceScreenshotDirectory();
        if (!subtitlesApplied || !screenshotsApplied) return;

        if (startupReadFailure is not null)
        {
            Notify(UiText.Translate("读取开机自启状态失败"), startupReadFailure, InfoBarSeverity.Error);
            return;
        }

        Notify(null, SavePauseMessage(SavePause) ?? UiText.Translate(HasUnsavedChanges ? "偏好已在本次运行应用，但尚未保存；请重试保存。" : notice),
            HasUnsavedChanges ? InfoBarSeverity.Warning : InfoBarSeverity.Success);
    }

}
