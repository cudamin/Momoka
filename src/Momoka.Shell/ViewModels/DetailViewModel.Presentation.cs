using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Momoka.Emby;
using Momoka.Playback;
using Momoka.Services;
using Momoka.Shell.Localization;
using Momoka.Shell.Media;
using Momoka.Shell.Services;
using Momoka.Shell.Views;

namespace Momoka.Shell.ViewModels;

// 呈现绑定：播放进度、评分、播放键与各卡片区的可见性。

public sealed partial class DetailViewModel : PageViewModel
{
    /// <summary>紧凑版式进度条的位置 —— 断点占全片的比例乘满量，没有断点就是 0（那一行整个不画）。</summary>
    public double ProgressValue => (PlayTarget?.ProgressFraction ?? 0) * 100;

    /// <summary>进度条旁边「剩余 x 分钟」那一行 —— <see cref="ItemDetail.Remaining"/>，null 就不画。</summary>
    public string? ResumeRemain => ItemDetail.Remaining(PlayTarget);

    /// <summary>断点进度那一行画不画：有断点才有进度可言。</summary>
    public Visibility ResumeVisibility => Show(PlayTarget?.HasResumePosition == true);

    /// <summary>
    /// 宽版式的断点进度（截图里的「剩余 5 分钟」）画不画 —— 就一份，站在片名那一栏的叠里那排键的底下
    /// （<c>DetailPage</c> 标记里的 <c>WideProgress</c>）。其余三页 2026-09-12 起也有它（「宽窗口缺少播放
    /// 进度条」），2026-09-13 那排键搬进这一叠之后屏上只剩这一份。
    /// <para>
    /// 带高那头不再单独留房：这一行在那一叠里，<see cref="StackRoom"/> 量得到，带高跟着实测走
    /// （见 <see cref="HeroLayoutHeight"/>）—— 没有断点这一行收着，带高一个像素不动。紧凑版式里这一对
    /// （条＋剩余时间）在画面底下那一块里，绑的是不带版式判据的 <see cref="ResumeVisibility"/>。
    /// </para>
    /// </summary>
    public Visibility WideProgressVisibility => Show(WideProgressShown);

    /// <summary><see cref="WideProgressVisibility"/> 的 bool 面 —— 带高那头也读它，版面不吃 Visibility。</summary>
    private bool WideProgressShown => !StoreMode && !IsCompact && PlayTarget?.HasResumePosition == true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WatchedVisibility))]
    [NotifyPropertyChangedFor(nameof(NotWatchedVisibility))]
    public partial bool Watched { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FavoriteVisibility))]
    [NotifyPropertyChangedFor(nameof(NotFavoriteVisibility))]
    public partial bool Favorite { get; set; }

    /// <summary>
    /// 连播 —— 「集页面加一个连播按钮」（2026-09-12）。开的是设置里那一档「自动播放下一集」
    /// （<see cref="PlaybackSettings.AutoPlayNextEpisode"/>：一集放完自动接下一集，本季放完退出播放），
    /// 不是这一页自己的状态 —— 播放器 ⚙ 菜单和设置页读写的都是同一份，谁改了屏上到处都认；写回即存，
    /// 和播放器里那一颗的规矩一致（见 <c>PlayerViewModel.AutoPlayNextEpisode</c>）。
    /// <para>
    /// 没拿到设置（<see cref="Attached"/> 之前）读 false、写不进：页面还没接上服务，那一拍屏上那颗开关
    /// 是个占位。
    /// </para>
    /// </summary>
    public bool ContinuePlay
    {
        get => Attached && Settings.Playback.AutoPlayNextEpisode;
        set
        {
            if (!Attached || Settings.Playback.AutoPlayNextEpisode == value) return;

            Settings.Playback.AutoPlayNextEpisode = value;
            _settings!.Save();
            OnPropertyChanged(nameof(ContinuePlay));
        }
    }

    /// <summary>
    /// 连播那颗显不显 —— 电影页面上不画（2026-09-13「去掉电影页面的轮播按钮」；他嘴里的「轮播」就是
    /// 屏上这颗写着「连播」的开关）：一部电影没有「下一集」，自动接续对它没有意义。剧、季、单集三页照旧。
    /// 三颗同款（宽版式带子里那份、集页片名那一栏那份、紧凑版式那份）绑的是同一个判据。
    /// <para>
    /// 条目没到手（<see cref="_detail"/> 还是 null）按「不是电影」答显 —— 和播放键那一拍的占位一个道理，
    /// 屏上先有键、数据到了再各就各位。
    /// </para>
    /// </summary>
    public Visibility ContinueVisibility => Show(_detail?.Type != EmbyItemType.Movie);

    /// <summary>
    /// 商店档那颗连播开关（开关样，2026-11-16 用户参考图「把商店页面的连播开关改为这种」）显不显：
    /// 和药丸那颗同一个判据（电影不画），另加「商店模式」—— 沉浸档仍用药丸按钮。
    /// </summary>
    public Visibility StoreContinueVisibility => Show(StoreMode && _detail?.Type != EmbyItemType.Movie);

    /// <summary>宽版式那颗药丸连播：商店档让位给开关，只在沉浸档出现（见 <see cref="StoreContinueVisibility"/>）。</summary>
    public Visibility ColumnContinueVisibility => Show(!StoreMode && _detail?.Type != EmbyItemType.Movie);

    /// <summary>
    /// 副标题那一行画的是一行字还是一排点得动的类型：有类型就是后者（见 <see cref="SublineGenres"/>），
    /// 单集页和只剩剧名的季页还是前者。
    /// </summary>
    public Visibility SublineVisibility => Show(!string.IsNullOrWhiteSpace(Subline)
        && (SublineGenres.Count == 0 || IsSeasonPage));

    /// <inheritdoc cref="SublineVisibility"/>
    public Visibility GenreVisibility => Show(SublineGenres.Count > 0);

    /// <summary>
    /// 那一行里点得动的几个类型。空的时候那一行照旧是一行字 —— 规则在
    /// <see cref="ItemDetail.SublineGenres"/>，这里只是把它端上屏。
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SublineVisibility))]
    [NotifyPropertyChangedFor(nameof(GenreVisibility))]
    public partial IReadOnlyList<string> SublineGenres { get; set; } = [];

    /// <summary>
    /// Emby/Jellyfin 使用跨库题材页；Plex 使用该详情所属库的原生标签，缺身份时保持文字。
    /// 来源及条目都须属于当前详情，旧事件不能借重新附加的账号执行。
    /// </summary>
    internal bool CanOpenGenre => SublineGenres.Any(CanOpenGenreValue);

    internal bool CanOpenGenreValue(string genre) => Attached && _detail is { } item
        && item.Id == _seed?.Id && item.Source?.Key == _scope!.Key
        && (_scope.Connection.IsPlex ? item.PlexGenres.TryGetValue(genre, out var relation) && relation.IsValid
            : _scope.Connection.SupportsGenreBrowse);

    /// <summary>
    /// 点了一个类型：交给外壳开一格「这个类型下的全部影片和剧集」（<see cref="IShellActions.OpenGenre"/>）。
    /// 视图那边把这一行的每一个类型接到这儿来，同卡片上的点击接到 <see cref="OpenCard"/>。
    /// </summary>
    internal void OpenGenre(string genre)
    {
        CaptureGenreNavigation(genre)?.Invoke();
    }

    /// <summary>Every rendered link owns its visit, subject, source and native tag value.</summary>
    internal Action? CaptureGenreNavigation(string genre)
    {
        if (!CanOpenGenreValue(genre)) return null;
        var visit = _browseVisit;
        var subject = _seed!;
        var source = _scope!;
        var actions = _actions;
        var relation = source.Connection.IsPlex ? _detail!.PlexGenres[genre] : null;
        return () =>
        {
            if (!Attached || !ReferenceEquals(visit, _browseVisit) || !ReferenceEquals(subject, _seed)
                || !ReferenceEquals(source, _scope) || !ReferenceEquals(actions, _actions)
                || _detail?.Id != subject.Id || _detail.Source?.Key != source.Key) return;
            if (relation is not null)
            {
                if (!_detail.PlexGenres.TryGetValue(genre, out var current) || current != relation) return;
                actions?.OpenItem(new EmbyItem
                {
                    Name = genre,
                    Type = EmbyItemType.Genre,
                    Source = source,
                    PlexRelation = relation
                });
            }
            else if (CanOpenGenreValue(genre)) actions?.OpenGenre(genre, source);
        };
    }

    /// <summary>
    /// 副标题的字号. On an episode page this line is 「S02E07 - 集名」, which is the one thing the reader
    /// came for — the headline above it only says which show — so it is set at 标题号 there. On a film or
    /// a show the same line is a genre list, background information, and stays at 正文号. Both numbers
    /// are read out of the theme rather than written here so the page keeps a single type scale.
    /// </summary>
    public double SublineFontSize => FontSize(IsEpisodePage ? "EgTitleFontSize" : "EgBodyFontSize");

    /// <summary>The weight that goes with <see cref="SublineFontSize"/>: emphasised on an episode page.</summary>
    public Windows.UI.Text.FontWeight SublineFontWeight =>
        IsEpisodePage ? FontWeights.SemiBold : FontWeights.Normal;

    /// <summary>
    /// 头图副标题与视频、音频共用白色文字。遮罩与高斯模式统一，不改变主题色链接和图标。
    /// </summary>
    public Brush SublineBrush => Painted("EgOnScrimBrush");

    /// <summary>
    /// 标题按钮的提示：这一行点得动时给「转到剧集：…」，点不动时给片名本身。
    /// <para>
    /// 2026-12-07 用户令「鼠标移到媒体详情页片名上时要支持查看片名全文」：片名一行到底、放不下就用省略号
    /// 收尾（<c>TitleText</c> 的 <c>MaxLines=1</c>），而这一行是屏上唯一能读到名字的地方 —— 电影、剧、季三页
    /// 从前交 null（提示框整个不弹），鼠标停在半截片名上什么也看不到。现在那三页交片名本身；集页那一行是
    /// 剧名、点下去进剧页面，提示保留「转到剧集：…」—— 那句话里也带着完整的剧名。
    /// </para>
    /// <para>
    /// Null rather than empty on purpose: <c>ToolTipService</c> shows nothing for a null, while an empty
    /// string pops an empty box over a headline that has not loaded yet.
    /// </para>
    /// </summary>
    public string? TitleTip =>
        TitleLink is { } link ? $"转到{EmbyItemType.ToChinese(link.Type)}：{link.Name}"
        : Title is { Length: > 0 } title ? title : null;

    /// <summary>Whether the page is about one episode — the case that moves the emphasis to the subline.</summary>
    private bool IsEpisodePage => _detail?.Type == EmbyItemType.Episode;

    /// <summary>
    /// 这一页是不是一季。季页的头行自 2026-11-02 起写剧名、第二行写季名（用户令「把季页面的剧名和季度的
    /// 字体大小还有位置互换」），而类型那一行仍在（图三那一条），所以副标题和类型行要同时画出来。
    /// </summary>
    private bool IsSeasonPage => _detail?.Type == EmbyItemType.Season;

    /// <summary>
    /// 这一页要不要按「背后铺着一张图」那一档布（<see cref="HeroArt"/> 的判据）—— 两句话：服务器上有没有那张
    /// 图（<see cref="ItemArtwork.Hero"/> 问标签表的结果），以及集页那一页这次走哪套版式。
    /// <para>
    /// 集页的宽版式不铺背景图（2026-09-12「去掉集页面的背景图」）：那一页整段合成在一块板上，铺一张图反而把
    /// 板糊掉；紧凑版式照铺 —— 「再给集页面的窄窗口加背景图」（2026-10-13），单列版式本来就没有那块板，而
    /// 参考图上的窄版式头图上正是一张画面。季页和电影、剧两页一直是照 <see cref="ItemArtwork.Hero"/> 问的。
    /// </para>
    /// <para>
    /// 因此这一句读 <see cref="PageWidth"/>（经 <see cref="IsCompact"/>），跨过紧凑断点那一下必须重问一遍 ——
    /// 那是 <see cref="OnPageWidthChanged"/> 里的 <see cref="SyncBackdrop"/>。四处赋值（<see cref="Attach"/>、
    /// <see cref="Preview"/>、<see cref="Apply"/> 和这一处）共用这一句，答案分叉的后果是同一页里带高按两档
    /// 各算各的。
    /// </para>
    /// </summary>
    private bool SpreadsBackdrop(EmbyItem item) =>
        (ImmersiveEnabled || item.Type is not (EmbyItemType.Movie or EmbyItemType.Series or EmbyItemType.Season or EmbyItemType.Episode))
        && ItemArtwork.Hero(item).Count > 0;

    /// <summary>
    /// Whether 单集 belongs down the page as rows rather than across it as cards. The rule itself is
    /// <see cref="ItemDetail.EpisodesAsList"/>; what is here is only 「asked of this page's own item」.
    /// </summary>
    private bool EpisodesAsList => ItemDetail.EpisodesAsList(_detail?.Type);

    private static double FontSize(string key) => (double)Application.Current.Resources[key];

    private static Brush Painted(string key) => (Brush)Application.Current.Resources[key];

    /// <summary>自检用：一个可空的评分字段读出来怎么写。缺失和 0 要分得清 —— 两者屏上都是「没有分」。</summary>
    private static string Describe(float? value) =>
        value is { } number ? number.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) : "没给";

    public Visibility ScoreVisibility =>
        Show(!string.IsNullOrWhiteSpace(CommunityScore) || !string.IsNullOrWhiteSpace(CriticScore) || BangumiRatingText is not null);

    public Visibility CommunityVisibility => Show(!string.IsNullOrWhiteSpace(CommunityScore));

    public Visibility CriticVisibility => Show(!string.IsNullOrWhiteSpace(CriticScore));

    /// <summary>
    /// 「视频：417.7 MB · 1080p · H264 · AAC · 制作组」这一行该不该有。两处用它：集页的宽版式里它是一枚 chips
    /// （和音频、字幕那几格一起换行，「按键布局参考上方截图」），其余版式里它是片名那一栏的独立一行
    /// （<see cref="VideoLineVisibility"/>）。内容是 <see cref="ItemDetail.VideoLine"/> 那条共用读数
    /// （文件大小 · 分辨率 · 视频编码 · 音频格式 · 组名，与播放页第二行同源，用户令 2026-10-09）。
    /// <para>
    /// 有话说是第一句，第二句是**底下那个媒体源下拉没在屏上**。一个文件的条目上没有下拉，这一行是那份读数
    /// 唯一的出处，收掉它就等于把分辨率和大小从页面上抹了。
    /// </para>
    /// <para>
    /// 下拉只在有两个以上媒体源时才出现（<see cref="SourceVisibility"/>）。它的行文曾经以同一份读数结尾
    /// （<see cref="ItemDetail.SourceLabel"/> 问的也是 <c>ToQualityLabel()</c>），两样同屏就是同一句话说两遍
    /// （2026-09-05 界面复查）；2026-09-13 起下拉不再拖画质，2026-10-26 起在文件名前补体积，互斥保下来是因为多源
    /// 条目上画质那些事实媒体信息表说得比这一行全 —— 挑中的是哪个文件，表就描述哪个文件。
    /// </para>
    /// </summary>
    private bool VideoShown => !string.IsNullOrWhiteSpace(VideoLine) && Sources.Count <= 1;

    public Visibility VideoVisibility => Show(VideoShown);

    /// <summary>
    /// 片名那一栏里那行「视频：…」显不显 —— 集页的宽版式不画（那一页它下到文件选项那排 chips 里了，见
    /// <see cref="VideoVisibility"/>），其余版式照旧。
    /// </summary>
    public Visibility ColumnVideoVisibility => Show(VideoShown && HeroCard);

    public Visibility VideoLineVisibility => Show(VideoShown && !HeroCard);

    /// <summary>
    /// Whether there is a picture yet, rather than a flag set beside the assignment. The two used to be
    /// a <c>_hasHeroImage</c> and an <c>Image.Source</c> that a later edit could put out of step; here
    /// there is one value and the question is asked of it.
    /// </summary>
    public Visibility HeroVisibility => Show(HeroImage is not null);

    /// <summary>
    /// 固定在背景里那一层画不画 —— 「当前任务的背景要用亚克力遮罩，固定在背景中……占满标题栏」里那一层
    /// （<c>DetailPage.xaml</c> 的 <c>Backdrop</c>）。
    /// <para>
    /// 判据是 <see cref="BackdropShown"/>（服务器上有这张图），不是 <see cref="HeroVisibility"/>「位图解出来
    /// 了没有」：层先站好，压住标题栏那行字的罩子就先在了，图到了只是这一层里多一张画面。反过来就是「点击
    /// 主页封面后窗口会闪一下」—— 先按没有图布一遍、图到了再布第二遍。
    /// </para>
    /// </summary>
    public Visibility HeroArtVisibility => Show(BackdropShown);

    /// <summary>
    /// 上面那一层的反面：背景不画的时候（这一条目没有图，或者集页正走宽版式），头图那一格自己当底的那一层
    /// （一层底色加顶上一道罩子）。有图的时候这两样都在那张固定的图上，这一层就得让开，否则一块不透明的底色
    /// 会把图盖掉。
    /// <para>
    /// 2026-09-12 起集页的宽版式不在这一档里：那一页那一段合成了一块面板（见 <see cref="HeroCard"/>），底色、
    /// 圆角和外圈由面板自己画。两层都画的话面板的圆角先被糊掉，左右那两条 28 的留白也会被填成底色。集页的
    /// 紧凑版式仍然在（没有板，也没有图的那一档就是它自己当底）。
    /// </para>
    /// </summary>
    public Visibility HeroPlainVisibility => Show(!BackdropShown && !HeroCard);

    /// <summary>
    /// 集页整段上方那一块面板显不显 —— 「把集页面上方框的组件框起来」（2026-09-12）。
    /// <para>
    /// 板是一整块、分两截画（见 <c>DetailPage.xaml</c> 的 <c>HeroCardTop</c> 和 <c>HeroCardBottom</c>）：上截贴在
    /// 头图那一格里（海报、片名、六颗键、右上角那张艺术图都站在这块板上），下截是尾部那一格（音轨字幕和剧情
    /// 说明）。两截的左右留白和下沿完全对上，四个角只有外侧那两个圆 —— 屏上是一条通栏的板。
    /// </para>
    /// <para>
    /// 只有宽版式有它：紧凑版式是单列，整页就没有「上方那一段」可框，而那一档每一块本来就自带面板 —— 多套
    /// 一层只是又一条边框。<see cref="HeroInset"/> 和 <see cref="TailInset"/> 都跟着它走（板边上要留出 20），
    /// 所以这三个属性是一组：宽窄一变、页面种类一变，三个一起重算。
    /// </para>
    /// <para>
    /// 判据不是「有没有剧照」：有剧照的那几页整段压在照片上，一块不透明的板会把照片盖掉；集页的宽版式是唯一
    /// 「没有剧照、又整段挤在第一屏里」的那一档。（集页的紧凑版式 2026-10-13 起铺背景图，也不在这一档里 ——
    /// 单列版式本来就没有「上方那一段」可框。）
    /// </para>
    /// <para>
    /// 同日他还要去掉过一次（「去掉集页面最上面的框」），去完又要回来（「框加回去」）—— 同一个下午来回两趟，
    /// 落地的是有板的这一版。要撤的话，去的不是这一句，是 <c>DetailPage.xaml</c> 里那两块 Border、这两句
    /// 显隐和 <c>DetailPage.PaintScrim</c> 的分档，四样一起。
    /// </para>
    /// </summary>
    public Visibility HeroCardVisibility => Show(HeroCard && !StoreMode);

    /// <summary>
    /// <see cref="HeroCardVisibility"/> 的布尔那一份 —— 视图在代码里要问它两句：尾部那一块的底色（有板时透明、
    /// 由板自己画，没板时接住头图末色），以及那四块内层小面板各自的框。判据只写在这儿一处。
    /// </summary>
    public bool HeroCardShown => HeroCard;

    /// <summary>
    /// 无背景图时保留带子下沿的渐深罩子；有图时整块头部改由同一支半透明黑色画刷承接标题栏与尾部。
    /// <para>
    /// 集页那块板上不画（<see cref="HeroCard"/>，只可能是宽版式）：那一页的宽版式不铺背景图，没有照片可压；
    /// 留着它只会把板的下半截压暗，板底和自己那几块小面板的底边对不上。板上的底由板自己给。集页的紧凑版式
    /// 铺图，走的是有图那一档（<c>DetailPage.PaintScrim</c> 把带子的底接成尾部那一支）。
    /// </para>
    /// </summary>
    public Visibility ScrimVisibility => Show(!HeroCard && !BackdropShown);

    /// <summary>非商店紧凑版式的动作块；商店窄窗仍使用片名下方同一批操作，避免重复四颗键。</summary>
    public Visibility CompactVisibility => Show(IsCompact && !StoreMode);

    /// <summary>
    /// 片名那一叠里那排键（<c>DetailPage</c> 标记里的 <c>ColumnActions</c>）显不显 —— 宽版式上它是唯一
    /// 的一份：2026-09-12 集页先把键搬进这一叠（独立一行要等封面行结束，文字和按键之间空出海报高出来的
    /// 那一截），2026-09-13 电影、剧、季也搬了进来（「排列在封面右边」），带子底下那一行退役。紧凑版式里
    /// 它收着，活交给画面底下那一块（<see cref="CompactVisibility"/>）。
    /// </summary>
    public Visibility ColumnActionsVisibility => Show(StoreMode || !IsCompact);

    /// <summary>
    /// 剧名上方那一枚徽标画不画 —— 只问一句：图解出来了没有。
    /// <para>
    /// 从前这里还有第二句「这一页是不是集页」：那一版里名牌在集页上摆右上角、别的页面上是左上角那个位置的第二档。
    /// 「统一改为在剧名上方显示徽标」把那个分岔去掉了 —— 四种页面同一个位置，也就没有「哪一页摆哪个角」可问。
    /// </para>
    /// <para>
    /// 算出来的而不是谁解完图顺手把元素显出来：这样「那一枚在不在」是页面上一个可读的值，自检能从树上读到它，
    /// 而不是去猜一张图有没有到。
    /// </para>
    /// </summary>
    public Visibility PlateVisibility => Show(PlateImage is not null);

    /// <summary>
    /// 右上角那张艺术图画不画 —— 电影、剧、集三页仅在沉浸模式画（2026-11-08「沉浸模式下在右上角显示艺术图」，
    /// 从前沉浸档整页站在背景图上，这一角跟着收掉）；没有图、紧凑版式或题栏空间不足时收起。
    /// </summary>
    public Visibility CornerVisibility => Show(CornerShown);

    /// <summary>同一句话的第二半：带高（<see cref="HeroContent"/>）读的是这个布尔值，不是 <c>Visibility</c>。</summary>
    private bool CornerShown =>
        !StoreMode && DetailHero.ShowsCorner(CornerImage is not null, IsCompact, CornerMaxWidth, ItemType);

    /// <summary>
    /// 页面最底下那张横幅画不画。两句话：图解出来了没有，以及这一页是不是那三种页面之一 —— 用户点的名是「电影
    /// 页面 剧页面 集页面」，季页不在里头。
    /// <para>
    /// 季页为什么不在：那一页整个是「这一季有哪些集」的一张清单，横幅上写的是剧名，摆在清单末尾说的是上一层的
    /// 事。这是用户给的范围，不是算出来的 —— 所以判据就照着他点的那三种写。
    /// </para>
    /// </summary>
    public Visibility FooterVisibility => Show(FooterImage is not null && FooterPage);

    /// <summary>
    /// 这一页在不在「页尾摆横幅」那三种里（电影、剧、集）。跟着页面的种类走，所以要在
    /// <see cref="AnnounceShape"/> 里喊一声。
    /// </summary>
    private bool FooterPage => ItemType is EmbyItemType.Movie or EmbyItemType.Series or EmbyItemType.Episode;


    /// <summary>「播放」, 「播放 S01E02」 or 「继续播放 20:34」 — the resume clock is on the button itself.</summary>
    public string PlayText => ItemDetail.PlayText(PlayTarget);

    /// <summary>
    /// 播放键上的回转图标亮不亮 —— 有断点就亮。和 <see cref="RestartVisibility"/> 同一个判据（<see
    /// cref="ItemDetail.PlayText"/> 里那条 <c>HasResumePosition</c> 分支），所以图标、字、更多菜单里的
    /// 「从头开始」三样说的是同一件事：断点（2026-11-14 起那颗键不再单独上屏，折进「更多」）。
    /// <para>
    /// 亮的是那一颗图标自己 —— 有断点时它取 accent（<c>EgAccentBrush</c>），没有断点时和字一样是压在图上
    /// 那支浅墨。按键的底是半透明的药丸（<c>EgPlayButtonStyle</c>，和连播同一块底，2026-10-11），强调色
    /// 于是只能落在图标上：从前那颗键是整块实心 accent、字是深墨，一颗图标反而不显眼。这一下和连播
    /// 那颗「激活只换图标」是同一个手法，只是这颗常态就有一颗图标，亮的就是它。
    /// </para>
    /// <para>
    /// 这里不问「点了会不会真的从断点接上」（那是 <see cref="PlaybackSettings.ResumeFromSavedPosition"/>，
    /// 关掉后 从头开始 也是片头）—— 亮的是「这颗条目有断点」，和 <see cref="PlayText"/> 的
    /// 「继续播放 20:34」、更多菜单里那一行 从头开始 同进同退。承接位置归播放器那一头算。
    /// </para>
    /// </summary>
    public Visibility ResumePlay => Show(PlayTarget?.HasResumePosition == true);

    /// <summary>没有断点时那一支图标 —— 两颗 FontIcon 一个占位、一个让位，同「未看／已看」那一对的写法。</summary>
    public Visibility NotResumePlay => Show(PlayTarget?.HasResumePosition != true);

    public Visibility PlayVisibility => Show(PlayTarget is not null);

    /// <summary>
    /// 左上角那张封面上的播放键画不画 —— 2026-11-08 用户令「给剧页面和电影页面左上角的封面加上播放按钮」。
    /// <para>
    /// 只有电影和剧这两页有它：季页的封面说的是这一季、集页那张是可点进剧页的剧封面，两处都不该多出一颗
    /// 「放什么」说不清的键。紧凑版式没有封面（<see cref="StillVisibility"/> 已经含这一条），图没到的时候
    /// 也不画 —— 一颗浮在空格子上的播放键没有意义。
    /// </para>
    /// <para>
    /// 播放目标直接复用 <see cref="PlayTarget"/>：它已经回答了「点下去放哪一集」—— 电影是自己，剧是下一个
    /// 没看的集；剧还没拿到集时它是 null，这颗键和主播放键一起收起。
    /// </para>
    /// </summary>
    public Visibility CoverPlayVisibility => Show(CoverPlayShown);

    private bool CoverPlayShown => StillImage is not null && StillVisibility == Visibility.Visible
        && PlayTarget is not null && ItemType is EmbyItemType.Movie or EmbyItemType.Series;

    /// <summary>
    /// 左上角封面上的悬停遮罩画不画 —— 2026-11-08 用户令「集页面鼠标移到左上角的封面的时候要显示遮罩」。
    /// <para>
    /// 只有集页有它：那一页的封面点得动（进这部剧的页面），可那颗按钮自己的指针态画在图<em>底下</em>
    /// （<c>Button.Background</c> 垫在内容后面），屏上一点反应都没有。电影、剧两页的封面另有播放键浮出来
    /// （<see cref="CoverPlayVisibility"/>），季页那张既点不动也没有键 —— 都不需要这一层。
    /// </para>
    /// <para>
    /// 图没到、或者紧凑版式没有封面时一起收起：<see cref="StillVisibility"/> 已经含这两条。
    /// </para>
    /// </summary>
    public Visibility CoverShadeVisibility => Show(CoverShadeShown);

    private bool CoverShadeShown => IsEpisodePage && StillImage is not null
        && StillVisibility == Visibility.Visible;

    public Visibility RestartVisibility => Show(PlayTarget?.HasResumePosition == true);

    public Visibility WatchedVisibility => Show(Watched);

    public Visibility NotWatchedVisibility => Show(!Watched);

    public Visibility FavoriteVisibility => Show(Favorite);

    public Visibility NotFavoriteVisibility => Show(!Favorite);

    private bool FavoritesApplicable => Attached && _scope!.Connection.SupportsFavorites
        && (_seed ?? _detail)?.TracksUserState == true;

    public Visibility FavoriteActionVisibility => Show(FavoritesApplicable);

    // ---------------------------------------------------------------- 下拉

    public ObservableCollection<EmbyItem> Seasons { get; } = [];

    public ObservableCollection<SourceRow> Sources { get; } = [];

    public ObservableCollection<TrackRow> AudioTracks { get; } = [];

    public ObservableCollection<TrackRow> SubtitleTracks { get; } = [];

    [ObservableProperty]
    public partial EmbyItem? SelectedSeason { get; set; }

    [ObservableProperty]
    public partial SourceRow? SelectedSource { get; set; }

    [ObservableProperty]
    public partial TrackRow? SelectedAudio { get; set; }

    [ObservableProperty]
    public partial TrackRow? SelectedSubtitle { get; set; }

    partial void OnSelectedAudioChanged(TrackRow? value)
    {
        if (!Attached || SelectedSource?.Source is not { } source || SubtitleTracks.Count == 0) return;
        var wasAutomatic = ReferenceEquals(SelectedSubtitle, SubtitleTracks[0]);
        var automatic = ItemDetail.SubtitleRows(Settings.Playback, source, value?.Stream)[0];
        SubtitleTracks[0] = automatic;
        if (wasAutomatic) SelectedSubtitle = automatic;
    }

    /// <summary>
    /// Only a show with more than one season gets a picker. No conjunct on the item's type, unlike the
    /// page this replaces: <see cref="LoadSeriesAsync"/> and the episode page's season list fill
    /// <see cref="Seasons"/>, so a non-empty list already says so.
    /// <para>
    /// 屏上那颗季选择栏 2026-11-02 按用户令删掉；2026-11-03 集列表改为全季一条之后，季列表改由牌子本身
    /// 点开（<see cref="CanPickEpisodeSeason"/>），这一版又在 2026-11-08 按用户令把那份季菜单一并退役 ——
    /// 屏上再没有按季挑选的入口。<see cref="Seasons"/>／<see cref="SelectedSeason"/> 仍是那一页的季锚点：
    /// 集带翻过季界会换它（<see cref="FollowEpisode"/>），只换标题与集带起点，不再按季重读。
    /// </para>
    /// </summary>
    public Visibility SeasonVisibility => Show(Seasons.Count > 1);

    public Visibility SourceVisibility => Show(Sources.Count > 1);

    /// <summary>音频栏固定显示；唯一音轨收成一行文字（见 <see cref="AudioPickerVisibility"/>），整组仍跟播放目标开合。</summary>
    public Visibility AudioVisibility => Visibility.Visible;

    /// <summary>
    /// 音频选择框：只有一条音轨（自动那一行之外没有可选的）时不摆选择框，只把那条轨道当文字显示
    /// （2026-11-16 用户令「只有一个能选你弄什么选择栏，直接显示就好」）；沉浸和商店同一套。
    /// </summary>
    public Visibility AudioPickerVisibility =>
        AudioTracks.Count <= AutoRows + 1 ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>跟 <see cref="AudioPickerVisibility"/> 同一句判据的另一半：单音轨时那一行文字露头。</summary>
    public Visibility AudioTextVisibility =>
        AudioTracks.Count <= AutoRows + 1 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>单音轨时那一行文字：自动那一条指向的完整轨道名（不带「自动 · 」前缀）。</summary>
    public string AudioText =>
        AudioTracks.Count is > 0 and <= AutoRows + 1 ? AudioTracks[0].ShortText : "";

    /// <summary>Two rows are 自动 and 不使用字幕, which is not a choice either.</summary>
    public Visibility SubtitleVisibility => Show(SubtitleTracks.Count > AutoRows + 1);

    /// <summary>紧凑版式的文件选项，位于尾部播放操作之前。</summary>
    public Visibility PickersVisibility => Show(IsCompact && Pickable);

    /// <summary>宽版式四种详情页共用片名栏内的选择框，紧邻播放操作上方。</summary>
    public Visibility ColumnPickersVisibility => Show(!IsCompact && Pickable);

    /// <summary>有播放目标就显示文件栏，音轨数量不能把固定的音频栏一起收起。</summary>
    private bool Pickable => PlayTarget is not null;

    /// <summary>The 自动 row every track picker carries whether the file has tracks or not.</summary>
    private const int AutoRows = 1;

    // ---------------------------------------------------------------- 正文

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OverviewVisibility))]
    [NotifyPropertyChangedFor(nameof(TailMargin))]
    [NotifyPropertyChangedFor(nameof(ReadMoreVisibility))]
    public partial string? Overview { get; set; }

    /// <summary>
    /// Whether 简介 is showing in full. Drives four bound properties instead of the four assignments
    /// <c>LayoutPage()</c> made, which is the same arithmetic with the ordering problem removed.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OverviewMaxLines))]
    [NotifyPropertyChangedFor(nameof(OverviewTrimming))]
    [NotifyPropertyChangedFor(nameof(ReadMoreText))]
    [NotifyPropertyChangedFor(nameof(ReadMoreVisibility))]
    public partial bool Expanded { get; set; }

    /// <summary>
    /// Set by the page from <c>TextBlock.IsTextTrimmed</c>, which only the laid-out element knows. The
    /// one fact on this view model that has to come back from the view: whether four lines were enough
    /// depends on the width the text was given, and nothing here knows that.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReadMoreVisibility))]
    public partial bool OverviewTrimmed { get; set; }

    /// <summary>
    /// 简洁模式固定两行并通过原生提示阅读全文；其余版式四行或展开后的不限行数。
    /// </summary>
    public int OverviewMaxLines => StoreMode ? 2 : Expanded ? 0 : CollapsedLines;

    public TextTrimming OverviewTrimming => !StoreMode && Expanded ? TextTrimming.None : TextTrimming.CharacterEllipsis;

    public string ReadMoreText => Expanded ? UiText.Translate("收起") : UiText.Translate("阅读更多");

    public Visibility ReadMoreVisibility => Show(!StoreMode && !string.IsNullOrWhiteSpace(Overview) && (OverviewTrimmed || Expanded));

    /// <summary>
    /// 简介那一块整块的显隐 —— 简介和导演两行都空的时候收起来。
    /// <para>
    /// 这一条是「正文那几块坐上亚克力」带出来的：这一块以前是版面里一段没有底的文字，简介为空就是零高，
    /// 屏上看不出来；现在它自己是一块玻璃板，空的一块玻璃是一条 37 高的空板，得自己收起来。判据里带上
    /// 导演那一行，因为它也长在这一块里 —— 有导演没简介的条目照样得有块板；商店模式不摆导演行，
    /// 只按简介判。
    /// </para>
    /// </summary>
    public Visibility OverviewVisibility => Show(
        !string.IsNullOrWhiteSpace(Overview)
        || !StoreMode && !string.IsNullOrWhiteSpace(Directors));

    // ---------------------------------------------------------------- 单集列表、三条卡片带与媒体信息

    /// <summary>
    /// 单集, drawn either as a vertical list of rows or as a horizontal paging strip of cards — one shelf
    /// for both, filled through <see cref="CardShelf.FillDeferred"/> without creating offscreen cards. Which
    /// of the two is <see cref="ItemDetail.EpisodesAsList"/>, asked of this page's own item. Nullable
    /// because the shelf cannot exist before <see cref="Attach"/> — it needs the image store and the card
    /// width from 设置 — and the page binds to it from the moment it is constructed.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EpisodeVisibility))]
    [NotifyPropertyChangedFor(nameof(EpisodeListVisibility))]
    [NotifyPropertyChangedFor(nameof(EpisodeStripVisibility))]
    public partial CardShelf? EpisodeShelf { get; set; }

    /// <summary>
    /// Which card the strip opens on, bound to <c>ShelfStrip.FocusIndex</c>; 0 means 「leave it at the
    /// start」. Only ever non-zero on an episode's own page, where the strip lists that episode's siblings
    /// and the episode itself is somewhere in the middle of the season. See
    /// <see cref="ItemDetail.EpisodeFocus"/>.
    /// </summary>
    [ObservableProperty]
    public partial int EpisodeFocus { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CastVisibility))]
    public partial CardShelf? CastShelf { get; set; }

    /// <summary>
    /// 全部剧季, the horizontal strip of season cards a series page carries — Emby's own arrangement,
    /// where a series is browsed season by season and each card opens that season's page.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SeasonShelfVisibility))]
    [NotifyPropertyChangedFor(nameof(CanPickEpisodeSeason))]
    public partial CardShelf? SeasonShelf { get; set; }

    /// <summary>更多类似, the recommendations row Emby's own detail page carries under the cast.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SimilarVisibility))]
    public partial CardShelf? SimilarShelf { get; set; }

    /// <summary>
    /// The 媒体信息 table, one <see cref="InfoRow"/> per line. A collection rather than the one long
    /// string this used to be so the page can right-align the labels into a column: a single
    /// <c>TextBlock</c> cannot align anything, and a table is what the reader is scanning.
    /// </summary>
    public ObservableCollection<InfoRow> InfoRows { get; } = [];

    /// <summary>
    /// 其他信息那一行：类型、工作室、数据库链接，集页再加一条上次播放日期（判据在
    /// <see cref="ItemDetail.OtherInfo"/>）。空表示这一页没有这一段 —— 季页，或者服务器这些项一条也没给。
    /// 剧页自 2026-11-02 起也有这一段（说的就是这部剧自己），所以它不再是「只有文件页才有」的那一行。
    /// 它不是集合而是整份换掉：这一行要么重排，要么空着，没有「逐项增删」这回事。
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OtherInfoVisibility))]
    [NotifyPropertyChangedFor(nameof(OtherInfoRuleVisibility))]
    [NotifyPropertyChangedFor(nameof(InfoVisibility))]
    public partial IReadOnlyList<OtherFact> OtherFacts { get; set; } = [];

    public Visibility OtherInfoVisibility => Show(OtherFacts.Count > 0);

    /// <summary>
    /// 媒体信息表与下面那一行之间的分割线。两样都在才画：剧页的集还没回来或那一集没有媒体源时只剩一行字，
    /// 那时候还画一条线就是牌子下面凭空一道横杠。电影、剧、集三页数据齐时和从前一样；季页没有这一段。
    /// </summary>
    public Visibility OtherInfoRuleVisibility => Show(InfoRows.Count > 0 && OtherFacts.Count > 0);

    public Visibility EpisodeVisibility => Show(CardVisible("episodes") && (EpisodeShelf is { Cards.Count: > 0 } || Seasons.Count > 1));

    /// <summary>
    /// Which of the two shapes 单集 takes on this page. Both are inside the block
    /// <see cref="EpisodeVisibility"/> governs — they share its heading — so each one
    /// only has to answer 「is this page's shape mine」 on top of 「is there anything to draw」.
    /// <para>
    /// A pair of computed visibilities rather than one flag the markup inverts: a page that hid neither, or
    /// hid both, would be a page with the episodes drawn twice or not at all, and a <c>Visibility</c> the
    /// view model states outright is the thing the self-check can read back off the tree.
    /// </para>
    /// </summary>
    public Visibility EpisodeListVisibility => Show(EpisodeShelf is { Cards.Count: > 0 } && EpisodesAsList);

    public Visibility EpisodeStripVisibility => Show(EpisodeShelf is { Cards.Count: > 0 } && !EpisodesAsList);

    public Visibility CastVisibility => Show(CardVisible("cast") && CastShelf is { Cards.Count: > 0 });

    /// <summary>
    /// 全部剧季那一格画不画。两张卡以上才画：只有一季时那一格是一张通往本页已经在列的那一季的卡，摆在那里只是
    /// 让人多点一次（用户令 2026-11-02「当剧集只有一季时，在剧页面不显示『全部剧集』卡片」）。季下拉框原来在同一个
    /// 条件上收起（<see cref="SeasonVisibility"/>），那颗 2026-11-02 已删；判据仍然只写这一份。
    /// <para>
    /// 仅剧页显示全部剧季；集页于 2026-11-08 按用户指定移除，同日集列表牌子上的季菜单也一并退役 ——
    /// 集页上已没有任何换季入口。
    /// </para>
    /// <para>
    /// 卡带里从 2026-11-03 晚起也列第 0 季（用户令要 S00 的封面），所以「一季正片 + 特别篇」的剧页、集页
    /// 会在剧页画出这一块，两个入口分别指向正片季和特别篇季。
    /// </para>
    /// </summary>
    public Visibility SeasonShelfVisibility => Show(_detail?.Type == EmbyItemType.Series
        && CardVisible("seasons") && SeasonShelf is { Cards.Count: > 1 });

    /// <summary>
    /// 这一页的季锚点换得动吗：剧页、集页，且服务器给了不止一季。
    /// </summary>
    /// <remarks>
    /// 名字里那个 Pick 指的是「按季挑选」，而那块牌子上的季菜单 2026-11-08 已按用户令退役 —— 屏上现在没有
    /// 入口，这一条仍是 <see cref="SelectEpisodeSeason"/> 的前置判据，并由自检与探针驱动。名字保留，是因为
    /// 它同时被绑过牌子的 <c>Offer</c>，改了名那些读数与断言也得跟着改，换不来更清楚的意思。
    /// </remarks>
    public bool CanPickEpisodeSeason =>
        _detail?.Type is EmbyItemType.Series or EmbyItemType.Episode
        && _episodes.Count > 0
        && Seasons.Count > 1;

    public Visibility SimilarVisibility => Show(CardVisible("similar") && SimilarShelf is { Cards.Count: > 0 });

    /// <summary>
    /// 导演说明行只属于沉浸模式（2026-11-17 用户令「去掉商店模式导演哪一行」）；商店模式里导演
    /// 只在演职人员那一排出面，且排第一。
    /// </summary>
    public Visibility DirectorsVisibility => Show(!StoreMode && !string.IsNullOrWhiteSpace(Directors));

    /// <summary>
    /// 其他信息那一块板画不画。表和那一行只要有一样有内容就画：电影、剧、集三页都是表加那一行（剧页的表
    /// 自 2026-11-02 起也有，描述有续播的最近一集或当季第一集）。季页两样都没有（同日用户令「季页面不要
    /// 媒体信息」），整块收起。集还没回来、那一集没有媒体源、又没有其他信息时也收起。
    /// </summary>
    public Visibility InfoVisibility => Show(CardVisible("info") && (InfoRows.Count > 0 || OtherFacts.Count > 0));

    public Visibility MediaInfoVisibility => Show(InfoRows.Count > 0);

    /// <summary>The episodes on screen, for the player's 下一集 and for the context menu's 本季 commands.</summary>
    internal IReadOnlyList<EmbyItem> Episodes => _episodes;
    internal IReadOnlyList<EmbyItem> ShownEpisodes => _shownEpisodes;

    /// <summary>
    /// The fully loaded item behind this page. The page reads it when it needs to build a view-only
    /// context menu; exposing the domain item keeps that menu's anchor and flyout construction out of
    /// the view model without duplicating the server-loaded state in the page.
    /// </summary>
    internal EmbyItem? CurrentItem => _detail;

    /// <summary>
    /// What kind of thing this page is showing, for the self-check's report. The item the page fetched
    /// rather than the one it was handed, since those two disagree in exactly the case worth reading about:
    /// a series whose play target is one of its episodes.
    /// </summary>
    internal string ItemType => _detail?.Type ?? _seed?.Type ?? "未定";
}
