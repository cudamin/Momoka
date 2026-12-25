using Momoka.Configuration;
using Momoka.Infrastructure;
using Momoka.Mpv;
using Momoka.Playback;

namespace Momoka.Emby;

/// <summary>One row of an audio or subtitle picker: a track, or one of the two 「没有明确选择」 answers.</summary>
/// <param name="Text">What the row reads. The only thing the picker shows.</param>
/// <param name="Stream">The track to select, or null for 自动 and for 不使用字幕.</param>
/// <param name="Disable">
/// True only for 不使用字幕. Distinguishes it from 自动: both carry no stream, but one means 「let the
/// client's own resolution stand」 and the other means 「pass --sid=no」.
/// </param>
public sealed record TrackRow(string Text, MediaStream? Stream, bool Disable)
{
    public bool IsAvailable { get; init; } = true;

    /// <summary>
    /// 下拉展开后那一行的第二行：轨道自带的标题，如外挂字幕的 <c>chs[Sakurato]</c>。
    /// <para>
    /// 2026-11-19 用户报「音频和字幕，选择栏展开后显示不全，缺少Title」：Emby 给的字幕轨 DisplayTitle
    /// 一律是「Chinese (ASS)」，同一部片子的三条简繁字幕在展开列表里长得一模一样，而分辨它们的那截
    /// <see cref="MediaStream.Title"/> 被 DisplayTitle 挡掉了（<see cref="EmbyItem.ToDisplayLabel"/> 只在
    /// DisplayTitle 为空时才自己拼）。这里把标题单独留给第二行；第一行已经写着它（自己拼的那条轨道名，
    /// 或服务器已把标题写进 DisplayTitle）时留空，不写两遍。
    /// </para>
    /// </summary>
    public string Title { get; init; } = "";

    /// <summary>
    /// 商店模式那一行收起时显示的字（2026-11-16 用户令「该回去原来怎么显示的就怎么显示，去掉前面的自动」）：
    /// 仍是原来的完整轨道名（编码、声道、「默认」都在），只是不带「自动 · 」那截前缀 —— 展开列表照旧带前缀
    /// 说明这一行是自动选择。没有明确轨道时（交给 mpv、不使用字幕）原样用 <see cref="Text"/>。
    /// </summary>
    public string ShortText { get; init; } = Text;
}

/// <summary>
/// One row of the 媒体源 picker: a file, and what the picker calls it.
/// <para>
/// Paired rather than displayed through a converter because the picker's selection has to hand back the
/// <see cref="MediaSource"/> itself — pressing 播放 needs the file, not its label. This lived as a private
/// record inside the detail page, which meant the page could not bind <c>DisplayMemberPath</c> in markup
/// (an inaccessible type has no bindable member) and the rows could not be tested; the picker's index
/// arithmetic in <see cref="ItemDetail.PickSource"/> is exactly the part worth a test.
/// </para>
/// </summary>
public sealed record SourceRow(MediaSource Source, string Text);

/// <summary>One credited person, already shaped into the card a shelf can draw.</summary>
public sealed record CastCredit(EmbyItem Card, string Credit);

/// <summary>
/// One line of the 媒体信息 table: a right-justified label and one or two values.
/// <para>
/// Two values rather than one because a file's subtitle list runs to a dozen entries, and a single
/// column of them pushes everything below it off the screen — the table pairs those across its two
/// value columns, 01/02 on one line and 03/04 on the next. A row that fills only <c>Value</c> spans
/// both columns instead, so a long file name is never squeezed into half the width.
/// </para>
/// <para>
/// <see cref="Span"/> is that rule as a number the markup binds straight to <c>Grid.ColumnSpan</c>.
/// The alternative is a converter in the view, and this way the same arithmetic the tests check is
/// the arithmetic the page lays out with.
/// </para>
/// </summary>
/// <param name="Label">
/// The label, already spaced and terminated — 「文 件：」. Empty on a continuation line, which is how a
/// list of tracks reads as one labelled block rather than as one label per track.
/// </param>
public sealed record InfoRow(string Label, string Value, string Second = "")
{
    /// <summary>How many of the table's two value columns <see cref="Value"/> fills.</summary>
    public int Span => Second.Length == 0 ? 2 : 1;
}

/// <summary>
/// One fact on the 其他信息 line under the 媒体信息 table —— 「类型」「工作室」「数据库链接」 or
/// 「上次播放日期」. Values are a list because 数据库链接 puts several providers on the same line, each one
/// its own link.
/// </summary>
public sealed record OtherFact(string Label, IReadOnlyList<OtherFactValue> Values);

/// <summary>
/// One value on the 其他信息 line. Empty <see cref="Url"/> is plain text; otherwise the page draws it as a
/// link and hands it to the default browser.
/// </summary>
public sealed record OtherFactValue(string Text, string Url = "");

/// <summary>
/// 媒体源（多版本）的排法，设置页「媒体源排序」那颗下拉的两个档（2026-09-24）。详情页的媒体源行、
/// 播放器的版本菜单、默认版本的「同分取第一」和自动换源的候选读的是<b>同一张表</b>，这一个选择四处一起变。
/// </summary>
public enum MediaSourceOrder
{
    /// <summary>服务器给的次序 —— 这项设置出现之前一直的样子。</summary>
    Default = 0,

    /// <summary>最新入库的那一版排最前（「把最新入库的排前面」，2026-09-24）。</summary>
    NewestFirst = 1
}

/// <summary>
/// Every string and list the 详情页 puts on screen, as pure functions of an already-fetched item.
/// <para>
/// Split out of the page rather than left in it for two reasons. The first is that the test project
/// references only this assembly — a facts line built inside a WinForms or WinUI view is a facts line
/// no test can assert, which is exactly how the WinForms version's dozen display helpers ended up
/// with none. The second is the page's own layout rule: visibility is assigned in one place and never
/// read back, so 「this row has nothing to say」 has to be expressible as a value. Every function here
/// returns an empty string or an empty list for that case, and the page hides the row on the emptiness
/// rather than on a flag it has to keep in step.
/// </para>
/// <para>
/// Nothing here touches the network, the clock or the culture of the machine: dates are formatted with
/// <see cref="CultureInfo.InvariantCulture"/> so the same item reads the same on any host.
/// </para>
/// </summary>
public static class ItemDetail
{
    /// <summary>How many portraits the cast shelf will draw before it stops.</summary>
    public const int CastLimit = 40;

    /// <summary>How many cards the 更多类似 row holds. Long enough to fill the strip, short enough for one round trip.</summary>
    public const int SimilarLimit = 12;

    /// <summary>
    /// 导演, the prose line under 简介 — Emby's own detail page lists them there rather than leaving
    /// them buried in the cast shelf. Empty for an item with no director credited, which hides the line
    /// rather than showing 「导演: 」 with nothing after it.
    /// </summary>
    public static string Directors(EmbyItem item)
    {
        var names = item.People
            .Where(person => person.Type == "Director" && person.Name.Length > 0)
            .Select(person => person.Name)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        return names.Count == 0 ? "" : $"导演：{string.Join("、", names)}";
    }

    /// <summary>
    /// The headline. An episode is billed under its show's name, because the show is where the reader
    /// thinks they are; the episode's own name goes on the line below.
    /// </summary>
    public static string Title(EmbyItem item) =>
        item.Type == EmbyItemType.Episode && item.SeriesName is { Length: > 0 } series ? series : item.Name;

    /// <summary>
    /// Where the headline leads, or null when it leads nowhere. An episode is billed under its show's
    /// name (see <see cref="Title"/>), and pressing that name is asking for the thing it names: 剧页面.
    /// 季页的头行自 2026-11-02 起也写剧名（用户令「把季页面的剧名和季度的字体大小还有位置互换」），
    /// 所以季也要能点回剧页面。
    /// <para>
    /// 剧而不是季 —— 「点击剧名之后应该进[入]剧页面而不是季页面，季页面只能通过[剧页面上「全部剧季」那一格]
    /// 进入」。从前这里先挑季（理由是「这一集坐在哪张单子里」更窄），可屏上那行字写的是剧名，按下去落在
    /// 「第 1 季」上就是承诺和兑现不是同一件事；而季页面本来就有它自己的入口，剧页面底下那一格「全部剧季」。
    /// </para>
    /// <para>
    /// A stub item rather than the parent itself — the same shape <see cref="Cast"/> builds. An episode
    /// carries only its parents' ids and names, and the detail page re-fetches whatever it is handed by
    /// id, so id, name and type are the whole of what a navigation needs.
    /// </para>
    /// <para>
    /// 没有剧的 id 就没有链接，而不是退回季：那一行字说的是剧，退回季等于把人送到一个它没说过的地方。
    /// 这时候按钮点不动（<c>DetailViewModel.CanOpenTitle</c>），面包屑仍然是回去的路。
    /// </para>
    /// </summary>
    public static EmbyItem? TitleTarget(EmbyItem item)
    {
        if (item.Type is not (EmbyItemType.Episode or EmbyItemType.Season)) return null;

        if (item.SeriesId is { Length: > 0 } seriesId)
            return new EmbyItem
            {
                Id = seriesId,
                Source = item.Source,
                Name = item.SeriesName ?? item.Name,
                Type = EmbyItemType.Series,
                IsStub = true
            };

        return null;
    }

    /// <summary>
    /// The line under the headline: the episode on an episode page, otherwise the genres.
    /// </summary>
    public static string Subline(EmbyItem item)
    {
        if (item.Type == EmbyItemType.Episode) return EpisodeLabel(item);

        if (item.Genres.Count > 0) return string.Join("  ·  ", SublineGenres(item));

        return item.Type == EmbyItemType.Season && item.SeriesName is { Length: > 0 } series ? series : "";
    }

    /// <summary>
    /// 副标题那一行里点得动的那几个类型 —— 详情页上那一行现在一个类型是一个入口（见
    /// <c>IShellActions.OpenGenre</c>）。
    /// <para>
    /// 空表示这一行不是类型列表：单集页上它是「S02E07 - 集名」，没有类型的季页上是剧名 —— 那两种照旧画一行
    /// 普通的字。<see cref="Subline"/> 拿的是同一份，所以「最多几个」和「哪几个」两处不会分叉。
    /// </para>
    /// </summary>
    public static IReadOnlyList<string> SublineGenres(EmbyItem item) =>
        item.Type == EmbyItemType.Episode ? [] : [.. item.Genres.Take(SublineGenreLimit)];

    /// <summary>
    /// 那一行最多列几个类型。六个是版面给的：再多就要折行，而它上面就是整页最大的那行片名。
    /// </summary>
    private const int SublineGenreLimit = 6;

    /// <summary>
    /// 「S01E02 - 旅途的终点」 — an episode named the way it is read in prose, wherever it is named: under
    /// its own headline, and on the 下一集 line of the show it belongs to.
    /// <para>
    /// The code here is deliberately not <see cref="EmbyItem.EpisodeCode"/>. That one is zero padded
    /// (S01E02) because it is used where it has to sort and line up; this one sits next to the episode's
    /// title, and 「S01E02」 is how the reference writes it.
    /// </para>
    /// </summary>
    public static string EpisodeLabel(EmbyItem item)
    {
        var code = item.ParentIndexNumber is { } season && item.IndexNumber is { } number
            ? $"S{season:00}E{number:00}"
            : "";

        return code.Length > 0 ? $"{code} - {item.Name}" : item.Name;
    }

    /// <summary>
    /// The facts line's first segment: 「2016 – 2018」 for a show, 「2016/4/17」 for everything else.
    /// <para>
    /// A show is dated in years because that is the fact about a show — 「2016/4/17」 is the day one
    /// episode aired, and printing it beside a title that spans three years states something narrower
    /// than the truth. The range closes only when the server sent an <c>EndDate</c> in a later year: a
    /// show still on the air has no second year to print, and one that ran inside a single year would
    /// otherwise read 「2018 – 2018」.
    /// </para>
    /// </summary>
    public static string Years(EmbyItem item)
    {
        if (item.Type == EmbyItemType.Series)
        {
            var start = item.ProductionYear is { } production and > 0
                ? production
                : item.PremiereDate?.ToLocalTime().Year;

            if (start is not { } from) return "";

            return item.EndDate?.ToLocalTime().Year is { } until && until > from
                ? $"{from.ToString(CultureInfo.InvariantCulture)} – {until.ToString(CultureInfo.InvariantCulture)}"
                : from.ToString(CultureInfo.InvariantCulture);
        }

        // The premiere date beats the year because it is the same fact told more precisely; a server
        // that only knows the year still gets a segment rather than a gap.
        if (item.PremiereDate is { } premiere)
            return premiere.ToLocalTime().ToString("yyyy/M/d", CultureInfo.InvariantCulture);

        return item.ProductionYear is { } year and > 0 ? year.ToString(CultureInfo.InvariantCulture) : "";
    }

    /// <summary>
    /// Who made it: 「TBS」. The first credited company only — Emby lists every one of them, and four
    /// studio names in the facts line push the runtime and the rating off the end of it. Left off an
    /// episode, whose studio is its show's and is already stated on the show's own page.
    /// </summary>
    public static string Studio(EmbyItem item)
    {
        if (item.Type == EmbyItemType.Episode) return "";

        return item.Studios.FirstOrDefault(studio => !string.IsNullOrWhiteSpace(studio.Name))?.Name.Trim() ?? "";
    }

    /// <summary>Years, optional studio, runtime, rating and season count; detail headers omit the studio.</summary>
    public static IEnumerable<string> FactParts(EmbyItem item, bool includeStudio = true)
    {
        if (Years(item) is { Length: > 0 } years) yield return years;
        if (includeStudio && Studio(item) is { Length: > 0 } studio) yield return studio;
        if (item.RunTimeTicks is > 0) yield return TimeFormat.Duration(item.RunTimeTicks);
        if (item.OfficialRating is { Length: > 0 } rating) yield return rating;
        if (item.Type == EmbyItemType.Series && item.ChildCount is { } seasons and > 0) yield return $"共 {seasons} 季";
    }

    /// <summary>The same segments as one string; empty when the server knew none of them.</summary>
    public static string Facts(EmbyItem item, bool includeStudio = true) => string.Join("  ·  ", FactParts(item, includeStudio));

    /// <summary>
    /// 详情页顶部悬浮栏副标题那一行（2026-11-16 用户令「给悬浮栏上点东西，评分、类型、播出日期、时长」）。
    /// <para>
    /// 顺序照用户点名的四样：评分、类型、首播日期、时长；单集在最前面再带上「S01E07 - 集名」，季页带季名 ——
    /// 电影和剧的片名已经是大标题，这里不再重复它。每一段都只在服务器给得出来时才写，全空就是空串，
    /// 与这一页其余各行同一条「空串就收起」的规矩。
    /// </para>
    /// <para>
    /// 与 <see cref="Facts"/> 的分工：那一行回答「哪一年、多长、什么分级、几季」（头图下那一行），
    /// 这一行是缩略版，补的是悬浮栏里没有的类型与评分；日期仍走 <see cref="Years"/>（剧写年份区间、
    /// 其余写首播日），时长仍走 <c>TimeFormat.Duration</c>，不另立一套写法。
    /// </para>
    /// </summary>
    public static string HeaderFacts(EmbyItem item, string? lead = null)
    {
        var parts = new List<string>(5);
        var head = lead ?? (item.Type == EmbyItemType.Episode ? EpisodeLabel(item)
            : item.Type == EmbyItemType.Season ? item.Name : "");
        if (!string.IsNullOrWhiteSpace(head)) parts.Add(head);

        if (ItemScore.Community(item) is { Any: true } score) parts.Add($"{score.Text} 分");
        if (item.Genres.Count > 0) parts.Add(string.Join(" / ", item.Genres.Take(3)));
        if (Years(item) is { Length: > 0 } years) parts.Add(years);
        if (TimeFormat.Duration(item.RunTimeTicks) is { Length: > 0 } duration) parts.Add(duration);

        return string.Join("  ·  ", parts);
    }

    /// <summary>
    /// 服务器给的那段简介，收拾成能排的样子：**一行里连着的空白并成一个、每行两头的空白去掉、连着的空行并成
    /// 一个**，而段落之间的换行照原样留着。
    /// <para>
    /// 为什么要这一道：这段字是刮削器从网页上抄来的，里头带着排版用的空白 —— 中文简介爱用两个全角空格当段首
    /// 缩进，而那两个字宽的空当挪到屏上就是「句号后面空出六个字」（「地球之夜」那条正是如此，2026-09-05 在主页
    /// 轮播上拍到），看着像排错了而不像原文。**两个汉字之间的那一个空格连留都不留** —— 中文句子之间本来不空格，
    /// 而缩进那两格的两侧正好都是汉字；西文那一侧照旧留一个空格，不然 <c>word word</c> 会粘成一个词。
    /// </para>
    /// <para>
    /// 段落不并：详情页展开之后那是真的分段，并掉就成了一大团字。要整段压成一行的是轮播那两行
    /// （<see cref="ProseLine"/>）。
    /// </para>
    /// </summary>
    public static string Prose(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";

        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var kept = new List<string>(lines.Length);

        foreach (var line in lines)
        {
            var tidy = Squeeze(line);

            // 连着的空行并成一个，开头的空行一概不要 —— 上一行也是空的就不再添第二行。
            if (tidy.Length == 0 && (kept.Count == 0 || kept[^1].Length == 0)) continue;

            kept.Add(tidy);
        }

        while (kept.Count > 0 && kept[^1].Length == 0) kept.RemoveAt(kept.Count - 1);

        return string.Join('\n', kept);
    }

    /// <summary>
    /// 同一段字压成一行。轮播那块字用它：那条带是「看一眼决定看不看」、只给两行，而一个段落换行在两行的格子里
    /// 就是白占掉一行。
    /// </summary>
    public static string ProseLine(string? text) => Squeeze(Prose(text).Replace('\n', ' '));

    /// <summary>
    /// 一行里的空白收拾干净：连着的并成一个、两头的去掉，而两个宽字之间的那一个直接去掉（见
    /// <see cref="Prose"/> 上那段）。全角空格（U+3000）和不换行空格都算空白 —— <c>char.IsWhiteSpace</c> 认它们。
    /// </summary>
    private static string Squeeze(string line)
    {
        var builder = new StringBuilder(line.Length);
        var gap = false;

        foreach (var ch in line)
        {
            if (char.IsWhiteSpace(ch))
            {
                gap = builder.Length > 0;
                continue;
            }

            if (gap && !(Wide(builder[^1]) && Wide(ch))) builder.Append(' ');

            gap = false;
            builder.Append(ch);
        }

        return builder.ToString();
    }

    /// <summary>
    /// 这个字是不是「宽字」—— 汉字、假名、谚文，加上全角的标点和字母。判据就是一条码位下界（U+2E80，CJK 部首
    /// 补充那一段的起点）：它上面全是要占一个字身的字，而它下面是拉丁字母、数字和半角标点。粗，但这条界线上没有
    /// 会认错的字，而真正要答对的只有一个问题 ——「这个空格两边是不是中文」。
    /// </summary>
    private static bool Wide(char ch) => ch >= '⺀';

    /// <summary>
    /// 「视频：  417.7 MB · 1080p · HEVC · AAC · Studio GreenTea」, or empty when the item carries no media
    /// source — which is every series and season page, since a show is not a file.
    /// <para>
    /// 与播放页左上角第二行同一条字符串（<see cref="MediaSource.ToFileInfoLabel"/>，用户令 2026-10-09
    /// 「这里显示的视频信息改为 文件大小 分辨率 视频编码 音频格式 组名，播放页面标题的也改成一样的」）；
    /// 「视频：」这个行首标签是详情页自己的版式，留在这一侧。
    /// </para>
    /// </summary>
    public static string VideoLine(MediaSource? source)
    {
        if (source is null) return "";
        var info = source.ToFileInfoLabel();
        return info.Length > 0 ? $"视频：  {info}" : "";
    }

    /// <summary>
    /// What the play button reads. The resume position goes on the button itself rather than behind a
    /// switch, which is what makes 从头开始 a plain second button instead of a toggle.
    /// </summary>
    public static string PlayText(EmbyItem? target) => target switch
    {
        null => "播放",
        { HasResumePosition: true } => $"继续播放 {TimeFormat.Clock(target.ResumeTicks)}",
        _ when target.Type == EmbyItemType.Episode && target.EpisodeCode.Length > 0 => $"播放 {target.EpisodeCode}",
        _ => "播放"
    };

    /// <summary>
    /// 紧凑版式里进度条旁边那一行「剩余 x 分钟」 —— 断点离片尾还有多久，取整到分钟、至少 1。没有断点（或片长
    /// 不成话）就是 null，那一行跟着进度条一起不画。宽版式不摆它：断点已经写在播放键上了（见 <see
    /// cref="PlayText"/>），只有单列的紧凑版式才把这条进度单独画出来。
    /// </summary>
    public static string? Remaining(EmbyItem? target)
    {
        if (target is not { HasResumePosition: true } || target.RunTimeTicks is not > 0) return null;

        var minutes = (int)Math.Round((target.RunTimeTicks.Value - target.ResumeTicks) / (double)TimeSpan.TicksPerMinute);
        return $"剩余 {Math.Max(1, minutes)} 分钟";
    }

    /// <summary>
    /// A media source as the picker lists it: file size first, then the name (2026-10-26). The name is what Emby
    /// calls the file, which for a multi-version film is 「4K HDR」 or 「导演剪辑版」 and elsewhere is the
    /// release name the file ships under — the whole reason the picker exists. The filename is the
    /// fallback, because a source with no name is still a distinguishable file.
    /// <para>
    /// The quality tail the label used to carry (<c>「…  ·  1080p · H264 · MKV」</c>) is gone —
    /// 「媒体源的选项太长了」，2026-09-13 — and the 媒体信息 table below already spells those facts out for
    /// whichever source is picked. Only a source the server described by neither name nor path still
    /// falls back to the quality label, so a container-only file reads as something rather than nothing.
    /// </para>
    /// </summary>
    /// <param name="serverName">Only supplied for multiple logged-in servers; follows size and precedes the unchanged filename.</param>
    public static string SourceLabel(MediaSource source, string? serverName = null)
    {
        var name = string.IsNullOrWhiteSpace(source.Name)
            ? System.IO.Path.GetFileName(source.Path ?? "")
            : source.Name!;

        if (string.IsNullOrWhiteSpace(name))
        {
            // The quality fallback must not repeat the size already shown at the front.
            name = source.ToQualityLabel(includeSize: false);
        }

        var size = TimeFormat.FileSize(source.Size);
        if (string.IsNullOrWhiteSpace(name) && size.Length == 0) name = "默认媒体源";
        return string.Join(" · ", new[] { size, serverName, name }
            .Where(value => !string.IsNullOrWhiteSpace(value)));
    }

    /// <summary>
    /// 把条目的版本表排成<b>最新入库在前</b>（2026-09-24 用户令：「同一个资源的不同版本排序，把最新入库的
    /// 排前面」）。<paramref name="added"/> 是版本条目号 → 入库时间，由 <c>EmbyClient</c> 用一条
    /// <c>/Items?Ids=…</c> 批量问回来；表上没有问到时间的那一版排最后，同时间的保持服务器给的相对次序
    /// （LINQ 的排序是稳定排序）。没有问到任何时间、或者只有一版，就是原样 —— 服务器怎么给还怎么给。
    /// <para>
    /// 排的是<b>条目自己的表</b>，所以详情页的媒体源行、播放器的版本菜单、默认版本的「同分取第一」、
    /// 打不开时的自动换源候选，四处读的是同一张表，一次排好处处一致。重排只动次序不动对象：菜单里
    /// 勾着的、票里点着的还是原来那些实例。
    /// </para>
    /// </summary>
    public static void OrderVersionsNewestFirst(EmbyItem item, IReadOnlyDictionary<string, DateTimeOffset> added)
    {
        if (item.MediaSources.Count < 2 || added.Count == 0) return;

        var ordered = item.MediaSources
            .OrderByDescending(source =>
                added.TryGetValue(source.ItemId, out var date) ? date : DateTimeOffset.MinValue)
            .ToList();

        item.MediaSources.Clear();
        item.MediaSources.AddRange(ordered);
    }

    /// <summary>The 媒体源 picker's rows, newest-added version first（<see cref="OrderVersionsNewestFirst"/> 排好的）.</summary>
    public static IReadOnlyList<SourceRow> SourceRows(EmbyItem item) =>
        item.MediaSources.Select(source => new SourceRow(source, SourceLabel(source))).ToList();

    /// <summary>
    /// Which row the picker should start on: the one holding <paramref name="wanted"/>, or none.
    /// <para>
    /// Matched by reference first and by id second, because the two are not the same question. The
    /// item's <c>DefaultMediaSource</c> is normally one of the very objects in this list, and reference
    /// equality settles that without trusting ids at all — Emby returns an empty source id for some
    /// direct-play files, and three empty ids all「match」each other. The id comparison is the fallback
    /// for a source that came from a second fetch of the same item and is therefore a different object.
    /// </para>
    /// </summary>
    /// <returns>The row, or null when there is nothing to select.</returns>
    public static SourceRow? PickSource(IReadOnlyList<SourceRow> rows, MediaSource? wanted)
    {
        if (wanted is null || rows.Count == 0) return null;

        return rows.FirstOrDefault(row => ReferenceEquals(row.Source, wanted))
            ?? (string.IsNullOrEmpty(wanted.Id)
                ? null
                : rows.FirstOrDefault(row => string.Equals(row.Source.Id, wanted.Id, StringComparison.Ordinal)));
    }

    /// <summary>
    /// 这个条目手上的媒体源够不够建音轨、字幕下拉 —— 「有媒体源」与「有轨道表」是两件事。
    /// <para>
    /// Emby 的集列表（<c>/Shows/{id}/Episodes</c>）会连 <c>MediaSources</c> 一起下发，但里面常常没有
    /// <c>MediaStreams</c>：文件名、容器和时长都在，轨道表是空的。拿这一份去建下拉，自动那一行只能说
    /// 目标语言配置（见 <see cref="SubtitleAutoLabel"/>），不知道文件实际有哪些轨、会选中哪一条，而同一集
    /// 按 id 取详情时说的是「自动 · 简体中文」或具体轨道名 —— 剧页、季页说不清轨道，就是 2026-11-02
    /// 用户报的那一条。要建下拉的页面因此得问这一句，缺轨道表就按 id 补取。
    /// </para>
    /// <para>
    /// 按媒体源逐条看而不是只看 <c>MediaSources.Count</c>：多版本里只要有一版带轨道表，这一份就够用了
    /// （换媒体源时轨道跟着那一条走）；全都没有时才算要补取。
    /// </para>
    /// </summary>
    public static bool CarriesTracks(EmbyItem item) =>
        item.MediaSources.Any(source => source.MediaStreams.Count > 0);

    /// <summary>
    /// The audio picker's rows, 自动 first.
    /// <para>
    /// 自动 is named rather than left blank because this client, not mpv, resolves it: the settings
    /// page's 音轨语言 is applied against this very file, so the first row can say which track pressing
    /// 播放 would actually start with instead of shrugging.
    /// </para>
    /// </summary>
    public static IReadOnlyList<TrackRow> AudioRows(PlaybackSettings settings, MediaSource source)
    {
        var auto = TrackSelection.Resolve(settings, source);
        var autoText = AutoLabel(auto.Audio?.ToDisplayLabel());

        var rows = new List<TrackRow>
        {
            new(autoText, null, false) { ShortText = ShortAutoLabel(auto.Audio, autoText) }
        };
        var map = MpvTrackMap.Build(source);
        rows.AddRange(source.AudioStreams.Select(stream => TrackPickerRow(stream, map)));
        return rows;
    }

    /// <summary>
    /// The subtitle picker's rows: 自动, then the explicit 不使用字幕, then the file's own tracks.
    /// <para>
    /// 不使用字幕 exists as its own row because 自动 can legitimately resolve to no subtitles (the
    /// 字幕模式 is Off, or nothing matched), and a user who wants that permanently for this file needs
    /// to be able to say so rather than hope the automatic answer stays put.
    /// </para>
    /// </summary>
    public static IReadOnlyList<TrackRow> SubtitleRows(PlaybackSettings settings, MediaSource source, MediaStream? selectedAudio = null)
    {
        var subtitle = TrackSelection.ChooseSubtitle(settings, source,
            selectedAudio ?? TrackSelection.ChooseAudio(settings, source));

        var automatic = subtitle.Disabled
            ? "自动（不显示字幕）"
            : subtitle.Stream is { } picked
                ? AutoLabel(picked.ToDisplayLabel())
                : SubtitleAutoLabel(settings);

        var rows = new List<TrackRow>
        {
            new(automatic, null, false)
            {
                ShortText = subtitle.Disabled ? automatic : ShortAutoLabel(subtitle.Stream, automatic)
            },
            new("不使用字幕", null, true)
        };

        var map = MpvTrackMap.Build(source);
        rows.AddRange(source.SubtitleStreams.Where(stream => map.CanSelect(stream.Index))
            .Select(stream => TrackPickerRow(stream, map)));
        return rows;
    }

    private static TrackRow TrackPickerRow(MediaStream stream, MpvTrackMap map)
    {
        var available = map.CanSelect(stream.Index);
        var label = stream.ToDisplayLabel();
        return new TrackRow(available ? label : $"{label} · 无法加载此外挂轨道", stream, false)
        {
            IsAvailable = available,
            Title = TrackTitleLine(stream, label)
        };
    }

    /// <summary>
    /// 展开列表的第二行那一截：轨道自带的标题；第一行已经写着它时留空。
    /// <para>
    /// 服务器（Emby／飞牛）的外挂字幕标题是「chs[Sakurato]」这种发布组标记，DisplayTitle 却只写
    /// 「Chinese (ASS)」—— 两条简繁字幕就靠这一截分得开。自己拼的轨道名已经把标题写在第一行里，
    /// 「国语」配上「国语 · AAC 2.0」也是一回事，都让第二行留空而不是写两遍。
    /// </para>
    /// </summary>
    private static string TrackTitleLine(MediaStream stream, string label)
    {
        var title = stream.Title?.Trim();
        if (string.IsNullOrEmpty(title)) return "";

        // 标题认得出时第一行写的是它的中文名（「繁体」而不是「Traditional」），两种写法都要比。
        var described = TrackLanguagePriority.DescribeTitle(title);
        var alreadyShown = label.Contains(title, StringComparison.OrdinalIgnoreCase)
            || (described.Length > 0 && label.Contains(described, StringComparison.OrdinalIgnoreCase));
        return alreadyShown ? "" : title;
    }

    /// <summary>
    /// 自动那一行的收起态：有具体轨道就用它的完整名（去掉「自动 · 」前缀），没有就照旧用自动项文案。
    /// 交给 mpv 时自动项文案本身已经说清目标语言/策略，收起态原样沿用，避免展开与折叠两种说法。
    /// </summary>
    private static string ShortAutoLabel(MediaStream? picked, string text) =>
        picked?.ToDisplayLabel() is { Length: > 0 } label ? label : text;

    /// <summary>
    /// Whether the audio 自动 row says what was picked, or who decides when nothing was.
    /// 字幕那条不再走这里：交给 mpv 时改用 <see cref="SubtitleAutoLabel"/> 说目标语言或回退策略。
    /// </summary>
    public static string AutoLabel(string? picked) =>
        string.IsNullOrWhiteSpace(picked) ? "自动（由 mpv 决定）" : $"自动 · {picked}";

    /// <summary>
    /// The subtitle 自动 row's text when the client hands the choice to mpv: name the target language (first
    /// concrete entry in the priority list), 「自动 · 默认字幕」 for an empty list, or 「自动 · 任意语言」
    /// when 「其他语言」 alone or first makes any remaining track acceptable.
    /// </summary>
    public static string SubtitleAutoLabel(PlaybackSettings settings) =>
        $"自动 · {SubtitleMpvConfig.From(settings).TargetLabel}";

    /// <summary>
    /// 媒体信息 as a label/value table: the file this page would play, spelled out the way MediaInfo
    /// spells it — release name, codec, size, running time, resolution, bit rate, HDR flavour, bit depth,
    /// frame rate, then every audio and subtitle track numbered.
    /// <para>
    /// A table rather than the paragraph of prose this used to be because the numbers are what the reader
    /// came here for: with a label column they are found by scanning down one edge, and 「码 率」 and
    /// 「色 深」 read as answers rather than as a sentence. Empty for nothing worth saying, as everywhere
    /// else in this class.
    /// </para>
    /// <para>
    /// The 着色器 decision used to be the last line and is deliberately gone. Resolving it needs the
    /// genres of the parent show — an episode carries none of its own — and the settings are not in
    /// hand here; naming a group here that playback then did not apply is worse than not naming one.
    /// 播放信息 during playback reports the group that actually ran, with the settings and the parent
    /// both available.
    /// </para>
    /// <para>
    /// 剧页自 2026-11-02 起也摆这张表，描述的是 <see cref="MediaInfoEpisode"/> 挑出来的那一集（有续播的
    /// 最近一集，否则当季第一集），<paramref name="item"/> 就是那一集而不是剧本身。季页不摆（同日用户令
    /// 「季页面不要媒体信息」）。
    /// </para>
    /// </summary>
    /// <param name="source">
    /// The source the table describes — the one the 媒体源 picker is showing, not necessarily the item's
    /// default. A film held twice at two resolutions has two release names and two bit rates, and a table
    /// that always described the first would contradict the picker directly above it.
    /// </param>
    public static IReadOnlyList<InfoRow> MediaInfo(EmbyItem item, MediaSource? source)
    {
        if (source is null) return [new InfoRow("媒体源：", "服务器没有返回可播放的媒体源。")];

        var video = source.PrimaryVideoStream;
        var rows = new List<InfoRow>(14);

        // Labels carry their own spacing and their own colon: 「文 件：」 sits between two-character and
        // three-character labels in the same right-aligned column, and the space is what makes them read
        // as one width. A row with nothing to say is not added at all rather than added empty.
        void Add(string label, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value)) rows.Add(new InfoRow($"{label}：", value!));
        }

        Add("文 件", FileName(source));
        Add("格 式", Segments(Upper(video?.Codec), video?.Profile, Upper(source.Container)));
        Add("大 小", TimeFormat.FileSize(source.Size));
        Add("时 长", TimeFormat.Duration(source.RunTimeTicks));
        Add("分辨率", video is { Width: > 0, Height: > 0 } ? $"{video.Width} x {video.Height}" : null);
        Add("码 率", Bitrate(video?.BitRate ?? source.Bitrate));
        // Profile 5 的片源粗档位只写 DolbyVision，档位号在 ExtendedVideoSubTypeDescription 里（实测
        // "Profile 5.0"）；按用户令接在 DolbyVision 后面，不单占一行。
        Add("HDR", video?.HdrDisplay);
        Add("色 深", video?.BitDepth is > 0 ? $"{video.BitDepth} bits" : null);
        Add("帧 率", video is { FrameRate: > 0 } ? Fps(video.FrameRate) : null);

        // Tracks are numbered from 01, and the number belongs to the value rather than to the label: the
        // reader is matching these against the 音轨 and 字幕 pickers above, which list them in this same
        // order. Audio takes a line each because its labels run long; subtitles pair up across the two
        // value columns, so a file with ten of them costs five lines instead of ten.
        var audio = source.AudioStreams.ToList();
        for (var i = 0; i < audio.Count; i++) rows.Add(new InfoRow(i == 0 ? "音 频：" : "", Track(i, audio[i])));

        var subtitles = source.SubtitleStreams.ToList();
        for (var i = 0; i < subtitles.Count; i += 2)
        {
            var second = i + 1 < subtitles.Count ? Track(i + 1, subtitles[i + 1]) : "";
            rows.Add(new InfoRow(i == 0 ? "字 幕：" : "", Track(i, subtitles[i]), second));
        }

        // Ours, not MediaInfo's: which disk and which library the file came from is the question a user of
        // this app actually asks of a path, and the file name above already answers the other half.
        Add("路 径", Folder(source));
        // 飞牛 stream/list 文件行带来的两个日期（官方详情 fileInfo：createTime 与 fileBirthTime，后者在页上
        // 标成「更新时间」）。其他后端没有这两格，行就不出现 —— 不拿条目的入库时间冒充文件时间。
        Add("创建时间", source.CreatedAt is { } created ? created.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null);
        Add("更新时间", source.UpdatedAt is { } updated ? updated.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null);
        Add("标 签", item.Tags.Count == 0 ? null : string.Join("、", item.Tags.Take(8)));

        return rows;
    }

    /// <summary>
    /// 其他信息 —— 类型, 工作室, 数据库链接 and, on an episode's own page, 上次播放日期.
    /// <para>
    /// 电影、单集和剧集三页都有这一段。集自己身上没有类型、工作室和刮削 id：实测 Emby 4.10.1 给单集的
    /// <c>Genres</c> 与 <c>Studios</c> 都是空数组，<c>ProviderIds</c> 只剩这一集自己的 Tvdb/IMDb。那一页的
    /// 标题是剧名，所以这一行照剧集那一层说（<paramref name="show"/> 就是详情页为取图顺手取回来的那个条目）；
    /// 剧集还没回来时宁可少说几项，也不拿单集自己的 id 拼一个指向剧集页面的错链接。
    /// </para>
    /// <para>
    /// 剧页自 2026-11-02 起也照这套说（用户令「在剧页面的集列表下方复刻一个与集页面『其他信息』卡片一致的
    /// 卡片」）：主语就是这部剧自己，没有上层可借，也不该借。季页不在里头 —— 那一格永远是空的，季说的是
    /// 「第几季」而不是一部作品。
    /// </para>
    /// <para>
    /// 上次播放日期只给集页（用户令 2026-10-31「上次播放日期（集页面特有）」）：它说的是「这一集」而不是
    /// 「这部片子」，而电影页上没有「上次看的是哪一版」这回事，剧页上也没有「上次看的是哪一集」这回事。
    /// </para>
    /// </summary>
    public static IReadOnlyList<OtherFact> OtherInfo(EmbyItem item, EmbyItem? show)
    {
        if (!item.IsPlayable && item.Type != EmbyItemType.Series) return [];

        var owner = item.Type == EmbyItemType.Episode ? show : item;
        var facts = new List<OtherFact>(4);

        if (owner is not null)
        {
            if (owner.Genres.Count > 0) facts.Add(new("类型", [new(string.Join("、", owner.Genres))]));
            if (Studio(owner) is { Length: > 0 } studio) facts.Add(new("工作室", [new(studio)]));
            if (ProviderLinks(owner) is { Count: > 0 } links) facts.Add(new("数据库链接", links));
        }

        if (item.Type == EmbyItemType.Episode && item.UserData?.LastPlayedDate is { } played)
        {
            facts.Add(new("上次播放日期",
                [new(played.ToLocalTime().ToString("yyyy/M/d HH:mm", CultureInfo.InvariantCulture))]));
        }

        return facts;
    }

    /// <summary>
    /// The scraper entries this item is linked to, in a stable order: TMDB, IMDb, TVDB, 豆瓣. A film's TMDB
    /// link goes under <c>/movie/</c>; a show's under <c>/tv/</c>. TVDB only has show pages here — a film's
    /// TVDB id is not a page this client knows how to address.
    /// </summary>
    private static IReadOnlyList<OtherFactValue> ProviderLinks(EmbyItem owner)
    {
        var links = new List<OtherFactValue>(4);
        var movie = owner.Type == EmbyItemType.Movie;

        if (ProviderId(owner, "Tmdb") is { Length: > 0 } tmdb)
        {
            links.Add(new("TMDB",
                "https://www.themoviedb.org/" + (movie ? "movie/" : "tv/") + Uri.EscapeDataString(tmdb)));
        }

        if (ProviderId(owner, "Imdb") is { Length: > 0 } imdb)
            links.Add(new("IMDb", "https://www.imdb.com/title/" + Uri.EscapeDataString(imdb) + "/"));

        if (!movie && ProviderId(owner, "Tvdb") is { Length: > 0 } tvdb)
            links.Add(new("TVDB", "https://www.thetvdb.com/?tab=series&id=" + Uri.EscapeDataString(tvdb)));

        if (ProviderId(owner, "Douban") is { Length: > 0 } douban)
            links.Add(new("豆瓣", "https://movie.douban.com/subject/" + Uri.EscapeDataString(douban) + "/"));

        return links;
    }

    /// <summary>
    /// One provider id, matched without regard to case: Emby sends <c>IMDB</c> on episodes and <c>Imdb</c> on
    /// the series that owns them, and the dictionary is the one the JSON deserializer built.
    /// </summary>
    internal static string ProviderId(EmbyItem item, string name) =>
        item.ProviderIds
            .FirstOrDefault(pair => string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase))
            .Value?.Trim() ?? "";

    /// <summary>
    /// The release name: the file with neither its directory nor its extension, because 路 径 and 格 式
    /// spell out both on their own lines. Falls back to the name the 媒体源 picker shows for a source the
    /// server described without a path.
    /// </summary>
    private static string FileName(MediaSource source) =>
        source.Path is { Length: > 0 } path ? Path.GetFileNameWithoutExtension(path) : source.Name ?? "";

    /// <summary>The directory the file sits in — which share, which library — without repeating the name.</summary>
    private static string Folder(MediaSource source) =>
        source.Path is { Length: > 0 } path ? Path.GetDirectoryName(path) ?? "" : "";

    /// <summary>The parts of a compound value that the server actually sent, joined the way labels are.</summary>
    private static string Segments(params string?[] parts) =>
        string.Join(" · ", parts.Where(part => !string.IsNullOrWhiteSpace(part)));

    private static string? Upper(string? value) => value?.ToUpperInvariant();

    /// <summary>
    /// 「24.2 Mb/s」 for a video stream, 「768 kb/s」 for a track. Decimal, not binary: bit rates are
    /// quoted in powers of ten wherever they are quoted, unlike the file sizes right above them.
    /// </summary>
    private static string Bitrate(int? bits) => bits switch
    {
        null or <= 0 => "",
        < 1_000_000 => $"{(bits.Value / 1000d).ToString("0.#", CultureInfo.InvariantCulture)} kb/s",
        _ => $"{(bits.Value / 1_000_000d).ToString("0.#", CultureInfo.InvariantCulture)} Mb/s"
    };

    /// <summary>
    /// 「23.976 FPS」. Emby forwards only the decimal, so the exact ratio a release carries
    /// (24000/1001) is not ours to print — reconstructing it from 23.976 would be a guess.
    /// </summary>
    private static string Fps(double rate) => $"{rate.ToString("0.###", CultureInfo.InvariantCulture)} FPS";

    /// <summary>
    /// 「01: English DDP 5.1 Atmos @768 kb/s」. Numbered from one and zero-padded so ten of them read down
    /// a straight edge, and the rate appended only when the server sent one for that track.
    /// </summary>
    private static string Track(int index, MediaStream stream)
    {
        var rate = Bitrate(stream.BitRate);
        var number = (index + 1).ToString("00", CultureInfo.InvariantCulture);
        // 飞牛音轨带采样率（官方详情 streamInfo 的 `${sampleRate} Hz`）；其他后端这一格为空，文字照旧。
        var hz = stream.IsAudio && stream.SampleRate is > 0 ? $" · {stream.SampleRate} Hz" : "";
        return $"{number}: {stream.ToDisplayLabel()}" + (rate.Length == 0 ? "" : $" @{rate}") + hz;
    }

    /// <summary>
    /// The credited people, deduplicated and capped, each already wrapped in the item a poster shelf
    /// can draw.
    /// <para>
    /// 导演排在最前（2026-11-17 用户令「把导演添加到演职人员列表里，排第一个」）：这一排回答的是
    /// 「这部片子是谁做的」，导演是第一个该出现的名字。稳定排序，多个导演之间、其余署名之间的先后
    /// 仍是服务器给的那一份。
    /// </para>
    /// <para>
    /// Emby lists someone once per credit, so a director who also wrote the episode arrives twice. The
    /// first credit is the billed one and a second card for the same face is noise, so the first wins
    /// and the duplicate is dropped rather than merged — 「导演、编剧」 under one portrait would be a
    /// third thing to format for a case nobody reads closely.
    /// </para>
    /// <para>
    /// The card is typed <see cref="EmbyItemType.Person"/>, which is not playable, so no shelf grows a
    /// play badge or a 已看 tick on a face. The portrait tag is copied into <c>ImageTags</c> because
    /// that is where the image store looks, so fetching a photo needs no new code path.
    /// </para>
    /// </summary>
    /// <param name="portraitsOnly">
    /// True to leave out everyone the server holds no portrait for — 设置 →「隐藏没有封面的演职人员」
    /// (2026-11-09). The cap applies to the people that survive it, so a list whose first forty names are
    /// half blank still fills the row with forty faces. The test is the tag the server sent, not whether the
    /// image later downloads: a photo that fails to arrive leaves the same empty frame it always did.
    /// </param>
    public static IReadOnlyList<CastCredit> Cast(EmbyItem item, int limit = CastLimit, bool portraitsOnly = false)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var cast = new List<CastCredit>();

        foreach (var person in item.People.OrderByDescending(person => person.Type == "Director"))
        {
            if (person.Name.Length == 0 || person.Id.Length == 0 && !person.DisplayWithoutIdentity) continue;

            // 先按头像筛、再去重：Emby 同一个人的第二条署名带着同一张头像，筛在前面等于「第一条没图」不会
            // 连累后面那条有图的；不筛的时候次序和从前一样，先到的那条署名照样是算数的那条。
            if (portraitsOnly && person.PrimaryImageTag is not { Length: > 0 }) continue;
            if (person.Id.Length > 0 && !seen.Add(person.Id)) continue;

            var card = new EmbyItem
            {
                Id = person.Id,
                Source = item.Source,
                Name = person.Name,
                Type = EmbyItemType.Person,
                IsStub = true,
                FnNasTrimId = person.FnNasTrimId,
                PlexRelation = person.PlexRelation,
                IsDisplayOnly = person.DisplayWithoutIdentity && person.PlexRelation is null
            };
            if (person.PrimaryImageTag is { Length: > 0 } tag) card.ImageTags["Primary"] = tag;

            cast.Add(new CastCredit(card, person.Credit));
            if (cast.Count >= limit) break;
        }

        return cast;
    }

    /// <summary>
    /// Which season a show's page opens on: the one holding the next unwatched episode, so 播放
    /// continues the show rather than restarting it. A fully watched show falls back to its first
    /// season, and a show with no seasons at all answers null instead of throwing.
    /// <para>
    /// 特辑 is skipped while any numbered season exists. The server sorts season 0 to the front, so
    /// taking the first season with something left in it would open a show on its extras whenever those
    /// happen to be unwatched — which for most shows is always. A show whose only rows are specials is
    /// still allowed to open on them, because then there is nothing else to open on.
    /// </para>
    /// </summary>
    public static EmbyItem? PickSeason(IReadOnlyList<EmbyItem> seasons)
    {
        if (seasons.Count == 0) return null;

        // A season with no number at all counts as numbered: 「unnumbered」 is a metadata gap, and the
        // one thing known about it is that the server did not call it season zero.
        var numbered = seasons.Where(season => season.IndexNumber is not 0).ToList();
        var pool = numbered.Count > 0 ? numbered : seasons;

        return pool.FirstOrDefault(season => season.UserData?.UnplayedItemCount > 0) ?? pool[0];
    }

    /// <summary>
    /// Which episode 播放 starts on a show's page: the first unwatched one of the season being shown, else
    /// the first of it. Null for an empty list, which is a show whose season has no episodes on disk yet.
    /// <para>
    /// 「这一季的」不是废话，是 2026-10-15 用户报的那一条：一部有多季、什么都没看过的剧，剧页面的播放键
    /// 写的是 S00E01，而它该写 S01E01。来由在服务器那一头 —— 按季问回来的列表会把「按播出顺序排进这一季」
    /// 的 air-order 特典并进来（《伪恋》第 1 季 23 条，其中 3 条记在 S00），而这些特典排在最前，照单取
    /// 第一条就落在特典上。季本身早就挑对了（<see cref="PickSeason"/> 跳过第 0 季），漏的是列表里这一层。
    /// </para>
    /// <para>
    /// 那一列卡片（书架）不过滤，见 <see cref="SeasonEpisodes"/>。
    /// </para>
    /// </summary>
    /// <param name="season">
    /// 这一页此刻展示的那一季；null（剧上问不出季，或者剧本来就没有季这一层）时整份都算，与从前一样。
    /// </param>
    public static EmbyItem? PickEpisode(IReadOnlyList<EmbyItem> episodes, EmbyItem? season)
    {
        var pool = AirOrder(SeasonEpisodes(episodes, season));
        return pool.FirstOrDefault(episode => episode.UserData?.Played != true) ?? pool.FirstOrDefault();
    }

    /// <summary>
    /// 全剧的集按播出顺序排：网页端把各季连成一条列表时，特典落在它实际播出的位置，而不是因为记在第 0 季就
    /// 永远排在最前。没有首播日期的集排在所有有日期的集后面，彼此按季号、集号 —— 缺一个日期不足以让它顶到
    /// 开头；所有集都没有日期时才整份退回季号、集号，与服务器原来的按季顺序一致。
    /// <para>
    /// 只在剧页、集页的全季列表和「该播哪一集」上用。季页自己仍是服务器按季给的那一份：那一页读的是
    /// 「这一季有哪些集」，连 air-order 特典一起，顺序不该被这里改写。
    /// </para>
    /// </summary>
    public static IReadOnlyList<EmbyItem> AirOrder(IReadOnlyList<EmbyItem> episodes) =>
    [
        .. episodes
            .OrderBy(episode => episode.PremiereDate is null)
            .ThenBy(episode => episode.PremiereDate ?? DateTimeOffset.MaxValue)
            .ThenBy(episode => episode.ParentIndexNumber ?? int.MaxValue)
            .ThenBy(episode => episode.IndexNumber ?? int.MaxValue)
    ];

    /// <summary>
    /// 某一季在集列表里的第一张卡 —— 季列表里点了一季之后，集带要把它对到左边沿。
    /// <paramref name="season"/> 为 null 时答 0（整份列表的开头）；这一季一集都没有时答 -1，调用方保持原位。
    /// </summary>
    public static int FirstEpisodeIndex(IReadOnlyList<EmbyItem> episodes, EmbyItem? season)
    {
        if (season is null) return episodes.Count > 0 ? 0 : -1;

        for (var index = 0; index < episodes.Count; index++)
            if (SameSeasonAs(episodes[index], season)) return index;

        return -1;
    }

    /// <summary>
    /// 一集（或者一个季锚点）属于季清单里的哪一季，找不到就是 null。剧页、集页的季锚点用它把服务器发来的
    /// 季清单与当前这一集对上，好让标题和季列表指着同一条。
    /// <para>
    /// 季锚点本身是 Season 对象时不能走 <see cref="SameSeasonAs"/>：那个判据比的是「这一集与这一季」，
    /// 拿一个季去比时它的季 id／季号字段都是空的，会一路落到「一位都比不出来就当它是」，于是永远返回第一季。
    /// </para>
    /// </summary>
    public static EmbyItem? SeasonOf(IReadOnlyList<EmbyItem> seasons, EmbyItem item)
    {
        if (item.Type == EmbyItemType.Season)
        {
            // 按优先级整份找：季 id 先于季号、季号先于季名。逐季 OR 会让季名先撞上另一季，
            // 而一条清单里同名的季比同 id 的季更可能出现。
            if (item.Id is { Length: > 0 } id
                && seasons.FirstOrDefault(season => season.Id == id) is { } byId)
                return byId;

            if (item.IndexNumber is { } number
                && seasons.FirstOrDefault(season => season.IndexNumber == number) is { } byNumber)
                return byNumber;

            if (item.Name is { Length: > 0 } name)
                return seasons.FirstOrDefault(season => season.Name == name);

            return null;
        }

        return seasons.FirstOrDefault(season => SameSeasonAs(item, season));
    }

    /// <summary>集页展示的单季列表。特别篇按正片季第一集的首播日归季，不修改服务器编号或播放队列。</summary>
    public static IReadOnlyList<EmbyItem> DisplaySeasonEpisodes(
        IReadOnlyList<EmbyItem> episodes, IReadOnlyList<EmbyItem> seasons, EmbyItem season)
    {
        var starts = DisplaySeasonStarts(episodes, seasons);
        return AirOrder(episodes.Where(episode => IsSpecial(episode)
            ? DisplaySpecialSeason(starts, episode) is { } owner
                ? owner.Id.Length > 0 && season.Id.Length > 0
                    ? owner.Id == season.Id : owner.IndexNumber == season.IndexNumber
                : season.IndexNumber == 0
            : SameSeasonAs(episode, season)).ToList());
    }

    /// <summary>打开特别篇时使用它的展示季；没有足够日期边界时仍使用 S00。</summary>
    public static EmbyItem? DisplaySeasonOf(
        IReadOnlyList<EmbyItem> episodes, IReadOnlyList<EmbyItem> seasons, EmbyItem episode) =>
        IsSpecial(episode)
            ? DisplaySpecialSeason(DisplaySeasonStarts(episodes, seasons), episode) ?? SeasonOf(seasons, episode)
            : SeasonOf(seasons, episode);

    private static (EmbyItem Season, DateTimeOffset? Date)[] DisplaySeasonStarts(
        IReadOnlyList<EmbyItem> episodes, IReadOnlyList<EmbyItem> seasons)
    {
        var numbered = seasons.Where(season => season.IndexNumber > 0).OrderBy(season => season.IndexNumber).ToArray();
        // 季清单读取失败时，仍用集列表已经给出的季身份；不拿第二集或季对象日期猜第一集首播日。
        if (numbered.Length == 0)
            numbered = episodes.Where(episode => episode.ParentIndexNumber > 0)
                .GroupBy(episode => episode.ParentIndexNumber)
                .OrderBy(group => group.Key)
                .Select(group => new EmbyItem
                {
                    Id = group.First().SeasonId ?? "",
                    Name = group.First().SeasonName ?? "",
                    Type = EmbyItemType.Season,
                    IndexNumber = group.Key
                }).ToArray();
        return numbered.Select(season => (season,
            episodes.Where(episode => !IsSpecial(episode) && episode.IndexNumber == 1 && SameSeasonAs(episode, season))
                .Select(episode => episode.PremiereDate).OrderBy(date => date is null).ThenBy(date => date).FirstOrDefault()))
            .ToArray();
    }

    private static EmbyItem? DisplaySpecialSeason(
        IReadOnlyList<(EmbyItem Season, DateTimeOffset? Date)> starts, EmbyItem episode)
    {
        if (episode.PremiereDate is not { } date || starts.Count == 0) return null;
        if (starts[0].Date is { } first && date < first) return starts[0].Season;
        for (var index = starts.Count - 1; index >= 0; index--)
        {
            var (season, start) = starts[index];
            if (start is not { } from || date < from) continue;
            if (index == starts.Count - 1 || starts[index + 1].Date is { } until && from < until && date < until)
                return season;
        }
        return null;
    }

    /// <summary>
    /// 剧页「其他信息」卡里的媒体信息该描述哪一集（2026-11-02 用户令「参考集页面的更多信息卡片给剧页面
    /// 的更多信息卡片也加上媒体信息，没有播放记录就用第一集的，有播放记录就用播放记录那一集」）。
    /// <para>
    /// 播放记录指没看完的续播点（<see cref="EmbyItem.HasResumePosition"/>）。有多条时取最近播放的那一集 ——
    /// 一部剧里同时留着几集的续播点是常事（换集、换设备），最近那一集才是读者刚离开的地方。没有续播时取
    /// 这一季的第一集，与「第一集」这个说法一致；并进来的 air-order 特典不算第一集，理由同
    /// <see cref="PickEpisode"/>。
    /// </para>
    /// <para>
    /// 只在这一季的列表里找：剧页一次只加载当前显示的那一季，而用户挑的就是「这一页正在讲的这一季」。
    /// 别的季里的续播点要等切过去之后才会成为这一页的答案。
    /// </para>
    /// </summary>
    /// <param name="episodes">这一页当前加载的那一季的集。</param>
    /// <param name="season">这一页正在显示的那一季；null 时整份都算。</param>
    public static EmbyItem? MediaInfoEpisode(IReadOnlyList<EmbyItem> episodes, EmbyItem? season)
    {
        var pool = AirOrder(SeasonEpisodes(episodes, season));
        if (pool.Count == 0) return null;

        var resumed = pool
            .Where(episode => episode.HasResumePosition)
            .OrderByDescending(episode => episode.UserData?.LastPlayedDate ?? DateTimeOffset.MinValue)
            .FirstOrDefault();

        return resumed ?? pool[0];
    }

    /// <summary>
    /// <paramref name="episodes"/> 里真正属于 <paramref name="season"/> 的那几条：服务器并进来的
    /// air-order 特典记在别的季（第 0 季），在这里被挑出去。
    /// <para>
    /// 只问「该起哪一集」，不问「该列哪几集」—— 季页面上那张清单要的就是服务器按季给的那一份，连特典一起
    /// （跨季相邻单集那条判据靠的正是这份清单与服务端按季返回逐个相同）。
    /// </para>
    /// <para>
    /// 一条都对不上时整份原样交回，不是交空：认不出季的服务器（条目上既没有季 id、也没有季号）不能因此
    /// 变得没法播。宁可选宽，不可让播放键没有落点。
    /// </para>
    /// </summary>
    public static IReadOnlyList<EmbyItem> SeasonEpisodes(IReadOnlyList<EmbyItem> episodes, EmbyItem? season)
    {
        if (season is null) return episodes;

        var pool = episodes.Where(episode => SameSeasonAs(episode, season)).ToList();
        return pool.Count > 0 ? pool : episodes;
    }

    /// <summary>
    /// 这一集是不是这一季的。判据按手上有的那一位往下退：季 id（服务器自己的父子关系）、季号、季名；
    /// 一位都比不出来就当它是。这是 <c>EpisodeNavigation.SameSeason</c> 的姊妹判据 —— 那边比的是两集、
    /// 答不上来时答「不是」（不能凭猜把两条不同季的条目算成一家），这边比的是「一集与一季」、答不上来时
    /// 答「是」（筛不出东西时保持从前的行为，比筛空强）。
    /// </summary>
    private static bool SameSeasonAs(EmbyItem episode, EmbyItem season)
    {
        if (season.Id is { Length: > 0 } seasonId && episode.SeasonId is { Length: > 0 } episodeSeasonId)
            return string.Equals(episodeSeasonId, seasonId, StringComparison.Ordinal);

        if (season.IndexNumber is { } seasonNumber && episode.ParentIndexNumber is { } episodeSeasonNumber)
            return seasonNumber == episodeSeasonNumber;

        if (season.Name is { Length: > 0 } seasonName && episode.SeasonName is { Length: > 0 } episodeSeasonName)
            return string.Equals(episodeSeasonName, seasonName, StringComparison.Ordinal);

        return true;
    }

    /// <summary>
    /// The episode shelf's heading, which names the season the strip is anchored on. 2026-11-03 用户令
    /// 「去掉后面的xx集，已观看到0集」：数量与已看数不再写在标题里，这一行只回答「现在是哪一季」。
    /// </summary>
    public static string EpisodeHeading(string? seasonName) =>
        seasonName is { Length: > 0 } name ? $"更多来自：{name}" : "更多单集";

    /// <summary>
    /// An episode list row's own line: 「1. 集名」. The number goes in front of the name rather than on a
    /// line of its own because the list is read down the left edge, and 「1.」 above 「集名」 doubles the
    /// row height to say one thing.
    /// </summary>
    public static string EpisodeRowTitle(EmbyItem episode) =>
        episode.IndexNumber is { } index ? $"{index}. {episode.Name}" : episode.Name;

    /// <summary>
    /// The dim line under a row's title: 「2016/4/17  ·  46 分钟」. Only the parts the server sent, joined,
    /// so a browse response that carries no premiere date reads 「46 分钟」 rather than 「  ·  46 分钟」.
    /// </summary>
    public static string EpisodeRowInfo(EmbyItem episode)
    {
        var parts = new List<string>(2);

        if (episode.PremiereDate is { } premiere)
            parts.Add(premiere.ToLocalTime().ToString("yyyy/M/d", CultureInfo.InvariantCulture));

        if (TimeFormat.Duration(episode.RunTimeTicks) is { Length: > 0 } duration) parts.Add(duration);

        return string.Join("  ·  ", parts);
    }

    /// <summary>
    /// Whether this episode is the one whose page is open — the 「you are here」 mark on the 单集 list. An
    /// episode page lists its own siblings, so the list contains the page itself, and the mark is what
    /// spares the reader comparing titles with the heading to work out where in the season they are.
    /// <para>
    /// Nothing is marked on a show, season or movie page, and nothing is marked once another season has
    /// been picked from the drop-down: that list does not contain the open episode, and a list with no
    /// 「you are here」 in it is the honest answer rather than a reason to mark the first row.
    /// </para>
    /// </summary>
    public static bool IsCurrentEpisode(EmbyItem episode, EmbyItem? page) =>
        page is { Type: EmbyItemType.Episode } && episode.Id == page.Id;

    /// <summary>
    /// Whether 单集 is drawn down the page as a list of rows rather than across it as a strip of cards —
    /// 「只有季页的集使用竖置列表列表就好，另外两个页面使用竖置翻页」.
    /// <para>
    /// A season page is a season's own contents: it is read top to bottom, one row per episode, with the
    /// date, the length and the first lines of the synopsis — the list *is* the page. On a series page and
    /// on an episode's own page the same episodes are context beside something else (all the seasons, or
    /// the file you opened), and a band one card tall that pages sideways is what belongs there.
    /// </para>
    /// <para>
    /// A function of the type alone, and here rather than in the page, because 电影、剧、季、集 share one
    /// detail page: the shape has to be derivable from the item, or a change meant for one of the four
    /// silently applies to all of them. That is exactly how the list leaked onto the other two pages.
    /// </para>
    /// </summary>
    public static bool EpisodesAsList(string? type) => type == EmbyItemType.Season;

    /// <summary>
    /// 集列表的第二行: 「2025年7月8日  23分钟」 — the web client's premiere-and-length line, shared by
    /// both shapes of the 单集 shelf (the season page's rows and the series/episode pages' strip).
    /// <para>
    /// The episode number is not here. The card's title takes the numbered form <see cref="EpisodeRowTitle"/>
    /// builds (2026-11-28 用户参考网页端集列表), and the row's title already had it, so a second line
    /// saying 「第 1 集」 would repeat what the line above it just said. What the title cannot say is when
    /// it aired and how long it runs.
    /// </para>
    /// <para>
    /// Only the parts the server sent, joined, so an episode with no premiere date reads 「23分钟」 rather
    /// than a leaderless separator. Two spaces between the parts keeps the rhythm of the other joins on
    /// this page without the 「·」 the web client does not draw.
    /// </para>
    /// </summary>
    public static string EpisodeListInfo(EmbyItem episode)
    {
        var parts = new List<string>(2);

        if (episode.PremiereDate is { } premiere)
            parts.Add(premiere.ToLocalTime().ToString("yyyy年M月d日", CultureInfo.InvariantCulture));

        if (TimeFormat.DurationCompact(episode.RunTimeTicks) is { Length: > 0 } duration) parts.Add(duration);

        return string.Join("  ", parts);
    }

    /// <summary>
    /// Which card the strip should open on: the episode whose page this is, or 0 for 「leave it at the
    /// start」. An episode page lists its own siblings, and S02E09 is the ninth card — a strip that opens
    /// at the first one makes the reader page across the season to find where they are.
    /// <para>
    /// The same claim as <see cref="IsCurrentEpisode"/> and written in terms of it, so the row list's
    /// 「you are here」 bar and the strip's landing spot can never disagree. That also settles the case an
    /// index alone cannot express: a series page, a movie page and a season switched in the drop-down have
    /// no 「this one」 at all, and 0 there means 「don't move」 rather than 「the first episode」.
    /// </para>
    /// </summary>
    public static int EpisodeFocus(IReadOnlyList<EmbyItem> episodes, EmbyItem? page)
    {
        for (var index = 0; index < episodes.Count; index++)
            if (IsCurrentEpisode(episodes[index], page)) return index;

        return 0;
    }

    /// <summary>
    /// What a season card says under its name: 「10 集」, or nothing when the server did not count them.
    /// </summary>
    public static string SeasonSubtitle(EmbyItem season) =>
        season.ChildCount is { } episodes and > 0 ? $"{episodes} 集" : "";

    /// <summary>
    /// 这一条遗漏集是不是「特别篇」—— 第 0 季就是 Emby 放特别篇的地方，「特别篇」那颗开关管的就是它。
    /// </summary>
    public static bool MissingIsSpecial(EmbyItem episode) => IsSpecial(episode);

    /// <summary>第 0 季的集就是特别篇 —— 集列表下面那一排和遗漏集那颗开关共用这一条判据。</summary>
    public static bool IsSpecial(EmbyItem episode) => episode.ParentIndexNumber == 0;

    /// <summary>
    /// 这一条遗漏集是不是「还没播出」的那一类（「预告」那颗开关管的就是它）。
    /// <para>
    /// 服务器不给「有没有播出」这个字段（<c>BaseItemDto</c> 上只有 <c>PremiereDate</c>），所以判据是首播日期
    /// 在不在未来。**只到日、不到时刻**：Emby 发的就是一天，所以「今天」算已播出 —— 一部当天开播的剧，早上
    /// 打开时它的第一集不该被藏起来。
    /// </para>
    /// <para>
    /// 没有首播日期的按「已播出」算：证明不了它在未来，而藏起来会让这一集既不在「已播出」里、也不在
    /// 「预告」里 —— 那才是真正找不到的东西。
    /// </para>
    /// </summary>
    public static bool MissingIsUnaired(EmbyItem episode, DateTimeOffset now) =>
        episode.PremiereDate is { } premiere && premiere.ToLocalTime().Date > now.ToLocalTime().Date;

    /// <summary>
    /// 那张表上此刻列哪几条：整份遗漏集按两颗开关筛过之后的样子。
    /// <para>
    /// <b>两颗都关着时特别篇和预告都不列</b> —— 官方网页端那张表打开时就是这个样子（两颗开关都是灰的，表里
    /// 只有正片、只有已经播过的）。开着才是「把这一类也带上」，所以这里判的是「关着就滤掉」。
    /// </para>
    /// <para>
    /// 在本地筛而不是把 <c>IsUnaired</c>／<c>IsSpecialSeason</c> 发给服务器：这两个条件客户端手上都答得出
    /// （季号在条目上、首播日期也在条目上），而本地筛的好处是拨一下开关就出结果 —— 每拨一次都问一趟服务器，
    /// 换来的只是同一份数据。
    /// </para>
    /// </summary>
    public static IReadOnlyList<EmbyItem> MissingShown(
        IReadOnlyList<EmbyItem> missing,
        bool includeSpecials,
        bool includeUnaired,
        DateTimeOffset now) =>
        [.. missing.Where(episode =>
            (includeSpecials || !MissingIsSpecial(episode))
            && (includeUnaired || !MissingIsUnaired(episode, now)))];

    /// <summary>
    /// 遗漏集那一行左边那张剧照取谁的哪一张，一张都借不到就是 null（那一格画占位字形）。
    /// <para>
    /// <b>先问条目自己那一趟上溯。</b>遗漏的单集在库里没有文件，所以自己一张图都没有 —— 实测这台服务器答回来的
    /// 条目 <c>ImageTags</c> 是空的，往下发的只有剧集那一层的缩略图（<c>ParentThumbItemId</c>）。官方网页端那一列
    /// 行的图长得都一样，画的就是这一张。
    /// </para>
    /// <para>
    /// 借不到再退到这一页的条目（剧或者季）自己那张 —— 同一张图，只是从另一个方向拿到。两边都问不到才是空。
    /// </para>
    /// </summary>
    /// <param name="episode">遗漏的那一集。</param>
    /// <param name="owner">这一页是哪一个条目 —— 剧页上是那部剧，季页上是那一季。</param>
    public static ArtworkRef? MissingStill(EmbyItem episode, EmbyItem owner)
    {
        if (FirstStill(episode) is { ItemId.Length: > 0 } inherited) return inherited;
        if (FirstStill(owner) is { ItemId.Length: > 0 } own) return own;
        return null;
    }

    /// <summary>
    /// 遗漏集那一行优先要宽图（背景图或缩略图，走 <see cref="ItemArtwork.Hero"/>），一张都没有时退回条目自己的
    /// 海报 —— 这一格是列表里的小图，不是整页背景，2:3 的海报裁成小方块照样认得出；2026-11-18 头图不再收海报
    /// 之后，这一档兜底仍要留着，否则「只有海报的剧」上那一行会集体退回占位字形。
    /// </summary>
    private static ArtworkRef? FirstStill(EmbyItem item)
    {
        if (ItemArtwork.Hero(item).FirstOrDefault() is { ItemId.Length: > 0 } wide) return wide;

        return item.ImageTags.TryGetValue(EmbyImageStore.Primary, out var poster) && poster is { Length: > 0 }
            ? new ArtworkRef(item.Id, EmbyImageStore.Primary, poster)
            : null;
    }

    /// <summary>
    /// 遗漏集里属于某一季的那几集。季那一档在整部剧的结果上按季号筛 —— <c>/Shows/Missing</c> 只承诺认
    /// <c>ParentId</c>（季 id 当父不一定认），而季号是每一条遗漏集自己带着的一位（<c>ParentIndexNumber</c>），
    /// 稳。
    /// <para>
    /// <paramref name="seasonNumber"/> 为 null（季没编上号）时不过滤，整份原样交回 —— 那不是「这一季空着」，
    /// 而是「筛不了」，把整份藏掉会比多列几集更糟。
    /// </para>
    /// </summary>
    public static IReadOnlyList<EmbyItem> MissingInSeason(IReadOnlyList<EmbyItem> missing, int? seasonNumber) =>
        seasonNumber is { } season
            ? [.. missing.Where(episode => episode.ParentIndexNumber == season)]
            : missing;

    /// <summary>
    /// 遗漏集那张表的抬头：说清这是哪一部剧／哪一季，以及一共缺几集；一集不缺时明说「没有遗漏」。
    /// <para>
    /// 一句给用户看的话，放 Core 而不是留在对话框里：剧和季两种说法各只有一处，而「一集都没缺」和「筛出来
    /// 是空的」在屏上是同一张空表、说的是两件事。
    /// </para>
    /// </summary>
    public static string MissingHeading(EmbyItem item, int count)
    {
        var season = item.Type == EmbyItemType.Season;
        var boxSet = item.Type == EmbyItemType.BoxSet;
        if (count == 0)
            return boxSet ? "这个合集没有遗漏的项目" : season ? "这一季没有遗漏的剧集" : "这部剧没有遗漏的剧集";

        if (boxSet) return $"《{item.Name}》  ·  共 {count} 项遗漏";
        return season ? $"{item.Name}  ·  共 {count} 集遗漏" : $"《{item.Name}》  ·  共 {count} 集遗漏";
    }

    /// <summary>
    /// Which series and season the episode shelf should ask for, given the page's own item. All three
    /// entry points land here: a show uses the season that was picked, a season uses itself, and an
    /// episode uses the season it belongs to — an episode page shows its own siblings, which is what
    /// anyone finishing an episode is looking for.
    /// </summary>
    public static (string SeriesId, string? SeasonId, string? SeasonName) EpisodeScope(EmbyItem item, EmbyItem? season)
    {
        var seriesId = item.Type == EmbyItemType.Series ? item.Id : item.SeriesId ?? item.Id;
        var seasonId = season?.Id ?? (item.Type == EmbyItemType.Season ? item.Id : item.SeasonId);
        var seasonName = season?.Name ?? (item.Type == EmbyItemType.Season ? item.Name : item.SeasonName);

        return (seriesId, seasonId, seasonName);
    }
}
