using Microsoft.Extensions.DependencyInjection;
using Momoka.Configuration;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Mpv;
using Momoka.Playback;
using Momoka.Services;
using Momoka.Shell.Interop;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Momoka.Shell.Windowing;
using Momoka.Shell.Presentation;

namespace Momoka.Shell;

/// <summary>
/// 自检的第二段：把活着的那棵树读成一份读数。首页、罩子的墨、卡片、媒体库、服务器、诊断、详情页、图集、
/// 媒体信息、季，还有那两个要等一等的（<c>ProbeSeasonsAsync</c>、<c>ProbePickerAsync</c>）。
/// <para>
/// 读和判分开是有原因的：读只能在那一页还在屏上的那一拍做，判要等到报告那一刻，中间隔着好几站 ——
/// 所以这里交回的都是一份记下来的读数（那些 <c>record</c> 在主文件上），断言在 <c>.Pages</c> 那一段。
/// 拆成几个文件的缘由见主文件 <see cref="ShellSelfCheck"/> 的类注释。
/// </para>
/// </summary>
internal static partial class ShellSelfCheck
{
    /// <summary>
    /// 自检：「窗口关了就忘了自己多大」那一条修好了没有。三件事，都是屏上和单测都看不见的：
    /// <list type="number">
    /// <item>窗口正在往下记 —— <c>HostWindow.Placement</c> 里那个矩形和现在真的量出来的一样，而且没把自检这一
    /// 次当成最大化。记漏了的话屏上一模一样，只有下次开窗才看得出，而那时候已经晚了。</item>
    /// <item>存档里那一份摆到这台机器上仍然落在某块真屏幕里。编三个矩形过一遍
    /// <c>ScreenPlacement.Restore</c>：一个正常的、一个整个在桌面外面的（显示器拔了）、一个比屏幕还大的
    /// （换了小屏）。**这一条只有真显示器答得出** —— 单测里的屏幕是我编的，这里的是这台机器现在接着的那几块。
    /// 答错的下场是一个标题栏在桌面外面的窗口：鼠标拖不动、也点不到关闭。</item>
    /// <item>这一次带着 <c>--screen</c>（自检默认就带），所以窗口**没有**去读存档 —— 报告里那些几何读数因此
    /// 每次可比。哪天有人把这个前提去掉，客户区尺寸和 16:9 那两行就会跟着用户上次拉到多大变。</item>
    /// </list>
    /// </summary>
    private static (bool Ok, string Detail) ReportRememberedWindow(
        HostWindow window,
        AppSettings settings,
        StartupOptions options)
    {
        var (recorded, maximized) = window.Placement;

        var live = Native.GetWindowRect(window.Handle, out var rect)
            ? new WindowBounds(rect.Left, rect.Top, rect.Right, rect.Bottom)
            : default;

        var tracks = live.Width > 0 && recorded == live;
        var ok = tracks && !maximized;

        var ui = settings.Ui;
        var archived = ui.WindowWidth > 0 && ui.WindowHeight > 0
            ? $"{ui.WindowWidth}×{ui.WindowHeight} @ {ui.WindowLeft},{ui.WindowTop}"
                + (ui.WindowMaximized ? "、最大化" : "")
            : "还没记过" + (ui.WindowMaximized ? "（但记着最大化）" : "");

        // 这台机器现在接着的那几块屏，主屏在前 —— 和开窗那一刻问的是同一份。
        var screens = HostWindow.WorkAreas();
        var seats = new List<string>();

        if (screens.Count == 0)
        {
            ok = false;
            seats.Add("问不出屏幕");
        }
        else
        {
            // 三种存档，一个都不许摆到桌面外面去。第一个照着这个窗口现在的样子编（正常那一档），另两个是真出过
            // 事的那两种：显示器拔掉、换成更小的屏。
            var main = screens[0];
            (string Name, WindowBounds Saved)[] cases =
            [
                ("原样", new WindowBounds(main.Left + 40, main.Top + 40, main.Left + 40 + 1200, main.Top + 40 + 700)),
                ("屏幕拔了", new WindowBounds(-9000, -9000, -9000 + 1200, -9000 + 700)),
                ("屏幕变小", new WindowBounds(main.Left, main.Top, main.Left + 30000, main.Top + 30000))
            ];

            foreach (var (name, saved) in cases)
            {
                var seat = ScreenPlacement.Restore(saved, screens, window.MinimumClientSize.Width, window.MinimumClientSize.Height);

                var inside = seat.Width > 0 && screens.Any(screen =>
                    seat.Left >= screen.Left && seat.Top >= screen.Top
                    && seat.Right <= screen.Right && seat.Bottom <= screen.Bottom);

                if (!inside) ok = false;
                seats.Add($"{name} → {seat.Width}×{seat.Height} @ {seat.Left},{seat.Top}{(inside ? "" : " 出界了")}");
            }
        }

        // 命令行点过名的那一次不许沿用存档，否则报告里的几何就没了基准。自检默认带 --screen（副屏），所以这
        // 一条正常总是走「没沿用」那一支；有人哪天把默认改成不带，它当场变成一句真的断言。
        var directed = options.Screen != ScreenPlacement.WhereverWindows;
        var adopted = window.UsedSavedPlacement;
        if (directed && adopted) ok = false;

        return (ok,
            $"记下来的是 {recorded.Width}×{recorded.Height} @ {recorded.Left},{recorded.Top}"
                + $"（现场量 {live.Width}×{live.Height} @ {live.Left},{live.Top}，一致={tracks}）"
                + $"、最大化={maximized}；设置里存着 {archived}；"
                + $"{screens.Count} 块屏上试摆：{string.Join("、", seats)}；"
                + (directed
                    ? $"这一次 --screen 点了名，没沿用存档={!adopted}"
                    : "这一次是普通启动，开窗时沿用了存档"));
    }

    /// <summary>
    /// 自检：帧同步这一次会落在哪。两件屏上和单测都看不见的事：
    /// <list type="number">
    /// <item><b>这块屏的刷新率读得出来吗。</b> 三步 Win32（窗口 → 显示器句柄 → 设备名 → 当前显示模式）里任何一步
    /// 失败，<see cref="MpvOutputOptions.ResolveSync"/> 收到的就是 0，「刷新率超过设置里那个阈值就回到音频同步」
    /// 那条规则于是永远不出手 —— 画面照旧、日志照旧、闸门照旧全绿，只有显卡占用悄悄高一倍（实测 24.7% → 50.1%）。
    /// 这正是「只有真显示器答得出」的那一类，和上面那条摆窗口的一样。</item>
    /// <item><b>按这块屏算出来的结论是什么。</b> 写进报告，因为它取决于自检窗口落在哪块屏上：默认带
    /// <c>--screen 1</c> 的话读的是副屏，不是他平时看片的那块。</item>
    /// </list>
    /// <para>
    /// 片源那半边留空（<c>source: null</c>）：自检不放片子，所以这里只能问「这块屏本身够不够格」。
    /// </para>
    /// </summary>
    private static (bool Ok, string Detail) ReportDisplaySync(HostWindow window, AppSettings settings)
    {
        var hz = window.RefreshHz();
        var (sync, interpolation, standDown) = MpvOutputOptions.ResolveSync(settings.Video, null, hz);

        // 接着显示器就该读得出来，所以读不出来是坏了而不是「这台机器没有」。上限拦的是明显不像刷新率的数；
        // 0 和 1 那两个「硬件默认」的回答 RefreshHz 已经折成 0。
        var ok = hz is > 0 and < 1000;

        var live = sync.Length == 0
            ? "音频同步（不发这个选项）"
            : MpvOutputOptions.Describe(MpvOutputOptions.VideoSync, sync);

        return (ok,
            (hz > 0 ? $"这块屏 {hz:0.###}Hz" : "读不出刷新率")
                + $"；设置里插值={(settings.Video.Interpolation ? "开" : "关")}"
                + $"、回退={(settings.Video.HighFrameRateAudioSync ? "开" : "关")}、阈值 {settings.Video.HighRefreshRateLimitHz}Hz"
                + $"；算出来 video-sync={live}、插值{(interpolation ? "生效" : "不生效")}"
                + (standDown is null ? "" : $"；{standDown}"));
    }

    /// <summary>
    /// The home page's own state, read from wherever the frame happens to be. One reader rather than
    /// the same tuple built at both call sites: the check reads this twice — once before it walks off
    /// the page and once at report time, whichever came first — and two copies of the 「is it even the
    /// home page」 test is one copy too many.
    /// </summary>
    private static (bool Correct, int Cards, string Shelves, string Banner, bool TypeOk, string Type, bool PictureOk,
        string Picture, bool LayoutOk, string Layout, bool BleedOk, string Bleed, bool? FoldOk, string Fold,
        string Slate) ReadHome(ShellPage shell)
    {
        if (shell.Pages.Content is not HomePage home)
            return (false, -1, "未读取", "未读取", false, "未读取", false, "未读取", false, "未读取", false, "未读取",
                false, "未读取", "未读取");

        var (typeOk, type) = home.BannerType();
        var (pictureOk, picture) = home.BannerPicture();
        var (layoutOk, layout) = home.LayoutRead();
        var (bleedOk, bleed) = home.BannerCardRead();
        var (foldOk, fold) = shell.ProbeHomeFold();
        return (shell.CurrentTag == "home", home.LoadedCount, home.ShelfSummary, home.BannerSummary, typeOk, type,
            pictureOk, picture, layoutOk, layout, bleedOk, bleed, foldOk, fold, Slate(shell));
    }

    /// <summary>标题墨色档位的现场读数，具体模式与系统按钮颜色由 ReadInk 独立校验。</summary>
    private static string Slate(ShellPage shell) => shell.TitleStripNow switch
    {
        TitleStrip.OnScrim => "外壳那一行按「浮在图上」那档画（沉浸轮播）",
        TitleStrip.PagePainted => "外壳那一行按「图还在、页面自己洗成纸色」那档画",
        _ => "外壳那一行按「页面自己的纸」那档画（商店轮播或没有轮播）",
    };

    /// <summary>先按显示模式和轮播状态判标题档，再核对 HostWindow.PaintCaption 的系统按钮墨色。</summary>
    internal static (bool Ok, string Detail) ReadInk(ShellPage shell, HostWindow window)
    {
        if (window.TitleBarColours is not { Glyph: { } glyph }) return (false, "没有自定义标题栏可问颜色");

        var onScrim = shell.Pages.Content is HomePage home && home.BannerImmersive && home.BannerShown;
        var expectedStrip = onScrim ? TitleStrip.OnScrim : TitleStrip.Plain;
        var expected = onScrim ? Windows.UI.Color.FromArgb(255, 243, 245, 248)
            : ThemeHost.ToColor(ThemeHost.Current.Colors.Text);
        var matches = shell.TitleStripNow == expectedStrip
            && glyph.A == expected.A && glyph.R == expected.R && glyph.G == expected.G && glyph.B == expected.B;
        var shown = $"#{glyph.A:X2}{glyph.R:X2}{glyph.G:X2}{glyph.B:X2}";

        return (matches,
            $"显示模式要求 {expectedStrip}，实际 {shell.TitleStripNow}，按钮图标 {shown}"
                + (matches ? "（与当前模式一致）" : " —— 标题档或系统按钮墨色不一致"));
    }

    /// <summary>
    /// 需求 6：what the cards on the home page offer under the pointer, and where those buttons sit.
    /// Null when the page realised no cards — an empty server is a working server.
    /// <para>
    /// Two cards answer the two questions: a 媒体库 card, which must offer neither 已观看 nor 收藏
    /// (「主页的媒体库不要收藏和已观看」) and cannot offer 播放 either, and the first playable card, whose
    /// play button has to be dead centre on its cover (「把播放按钮移动到媒体封面的中心」). 更多 is on both:
    /// it is the menu, and a library still has 打开 and 编辑元数据 in it.
    /// </para>
    /// <para>
    /// Both cards then answer the same three questions about the icon group: that it is in the cover's
    /// bottom-right corner (「把已播放、收藏、更多移动到封面的右下角」), that nothing behind the glyphs is
    /// painted in any state (「去掉黑色和灰色的边框，仅保留白色的图标按钮」), and that the card can find out
    /// where the cursor really is — which is the whole of 「鼠标移出窗口后不会自动恢复」, because the events
    /// alone cannot tell that departure from a press, and a card that cannot ask the OS keeps its buttons
    /// up over a cover the pointer left minutes ago with nothing on screen to say why.
    /// </para>
    /// </summary>
    private static (bool Ok, string Detail)? ReadCards(ShellPage shell) =>
        shell.Pages.Content is HomePage home ? ReadCards(home) : null;

    // 隔离探针复用同一生产读数，不为验证封面样式登录真实媒体库。
    internal static (bool Ok, string Detail)? ReadCards(HomePage home)
    {
        var cards = home.RealisedCards();
        if (cards.Count == 0) return null;

        var library = Probe(cards, item => item.Type == EmbyItemType.CollectionFolder);
        var playable = Probe(cards, item => item.IsPlayable);

        var ok = library is null || (!library.Play && !library.Watched && !library.Favorite && library.More);

        // Centred to the pixel, not to the eye: half a card's width off would still read as 「middle-ish」
        // in a screenshot. One logical pixel of slack is for the odd artwork height a rounded 16:9 gives.
        if (playable is { } play)
        {
            ok &= play.Play && play.Watched && play.Favorite && play.More
                && Math.Abs(play.OffsetX) <= 1 && Math.Abs(play.OffsetY) <= 1 && play.Size > 0;
        }

        // 贴角，同样是像素的说法：一组居中的按钮和一组贴在右下角的按钮，在截图里差着半张封面。上限给到 16
        // 像素，是那 6,4 的外边距加上封面自己那圈 1 像素描边还有得剩；下限是 0，越出封面就不叫贴在角上了。
        // 底色则要三个态都问过才算数 —— 悬停那一态的灰片是框架给的，不在这张卡的标记里。指针那一问是第三件：
        // 那十赫兹的一拍要是量不到光标和封面的相对位置，它就是白跑，而白跑没有任何症状。
        //
        // 后四问是封面那圈线与中间那颗播放键（2026-10-27 用户令）：指针上来前后框线必须是同一支色、且都不是
        // 强调色（封面不再画绿框）；播放键停着是灰色角色、指针压到键上才是强调色。四样都是看不准的 ——
        // 1 像素的线在截图里认不出色号，而焦点那一半在自检里根本没有焦点可看。
        var accent = ColorOf("EgAccentBrush");

        foreach (var group in new[] { library, playable })
        {
            if (group is not { } corner) continue;

            ok &= !corner.Chrome
                && corner.HostSurfaceTransparent
                && corner.InsetRight is > 0 and <= 16
                && corner.InsetBottom is > 0 and <= 16
                && corner.Watch
                && corner.FrameBorderless
                && Format(corner.FrameActive) == Format(corner.FrameRest)
                && Format(corner.FrameRest) != accent
                && corner.FrameRest.A > 0
                && corner.FrameFocus
                && (!corner.Play || Format(corner.PlayRest) == ColorOf("EgWindowBrush")
                    && Format(corner.PlayHover) == accent);
        }

        return (ok, $"{Describe("媒体库卡片", library)}；{Describe("可播放卡片", playable)}");

        static CardHoverProbe? Probe(IReadOnlyList<PosterCard> cards, Func<EmbyItem, bool> wanted)
        {
            foreach (var card in cards)
            {
                if (card.Card is { } item && wanted(item.Item)) return card.ProbeHover();
            }

            return null;
        }

        static string Describe(string what, CardHoverProbe? probe) => probe is not { } card
            ? $"{what} 未出现"
            : $"{what}「{card.Title}」封面 {card.ArtWidth:0}×{card.ArtHeight:0}：播放 {Had(card.Play)}"
                + (card.Play ? $"（{card.Size:0} 像素圆按钮，中心偏封面中心 {card.OffsetX:0.#},{card.OffsetY:0.#}）" : "")
                + $"、已观看 {Had(card.Watched)}、收藏 {Had(card.Favorite)}、更多 {Had(card.More)}"
                + $"，图标组离封面右下 {card.InsetRight:0.#},{card.InsetBottom:0.#} 像素、"
                + (card.Chrome ? "仍有按钮画底色" : "三态都不画底色")
                + (card.HostSurfaceTransparent ? "、外层按钮三态透明" : "、外层按钮底色检查失败")
                + (card.Watch ? "、指针位置查得出来" : "、查不到指针位置")
                + $"，封面无外圈 {Had(card.FrameBorderless)}，框线角色 {Format(card.FrameRest)} → 指针 {Format(card.FrameActive)}"
                + $"，播放键 {Format(card.PlayRest)} → 指针 {Format(card.PlayHover)}"
                + (card.FrameFocus ? "、焦点接在外层容器上" : "、找不到能接焦点的容器");

        static string Had(bool present) => present ? "有" : "无";
    }

    /// <summary>
    /// The library page's state, including the two surfaces built by its own handlers. Null when the
    /// frame is not on a library, which is what a server with no libraries looks like.
    /// </summary>
    private static LibraryState? ReadLibrary(ShellPage shell)
    {
        if (shell.Pages.Content is not LibraryPage library) return null;

        // Before the sizes below, and the order matters: the walk puts each view shape on the grid and then
        // puts back the one it found, so everything read after it is the restored page.
        var (views, restored) = library.WalkViews();

        var (card, cellWidth, cellHeight) = library.Sizing;

        return new LibraryState(
            library.IsReady,
            library.HeadingText,
            library.LoadedCount,
            library.TotalCount,
            library.SortPreset,
            library.SortKey,
            library.ViewModel.SortLabel,
            library.ViewModel.NameSortInForce,
            library.SortDescending,
            library.BuildSortMenu(),
            library.BuildFilterPanel(),
            // After BuildFilterPanel, and arguments are evaluated left to right: there are no blocks to
            // ask about until the panel has been built.
            library.FilterTemplatesResolve,
            library.Filters.IsEmpty ? "无" : library.Filters.Describe(),
            card,
            cellWidth,
            cellHeight,
            library.ViewName,
            views,
            restored,
            CardSize.Chrome + (library.ViewModel.Fields.Contains(LibraryField.Tagline)
                || library.ViewModel.Fields.Contains(LibraryField.Overview) ? 18 : 0),
            library.AlphaShown,
            library.AlphaClearance(),
            library.Landing,
            library.ArtworkCensus,
            library.ContainerHalo());
    }

    /// <summary>
    /// The servers page's state, both counts taken while it is still the page on screen. Null when the
    /// walk never got onto it.
    /// </summary>
    private static ServersState? ReadServers(ShellPage shell)
    {
        if (Face(shell) is not ServersPage servers) return null;

        var (bound, boundAccounts) = servers.Summary;
        var (drawn, drawnAccounts) = servers.Realised;
        return new ServersState(servers.IsReady, bound, boundAccounts, drawn, drawnAccounts);
    }

    /// <summary>
    /// The diagnostics page's state, taken while it is still the page on screen. Null when the walk never
    /// got onto it.
    /// </summary>
    private static DiagnosticsState? ReadDiagnostics(ShellPage shell)
    {
        if (Face(shell) is not DiagnosticsPage diagnostics) return null;

        var (rows, categories, following, launch) = diagnostics.Summary;
        return new DiagnosticsState(diagnostics.IsReady, rows, categories, following, launch, diagnostics.Realised);
    }

    /// <summary>
    /// The detail page's state: what it put on screen, what each of the four pickers settled on, and what
    /// the two card rows drew. Null when the walk never opened one.
    /// <para>
    /// The pickers are the reason this stage exists. Each one's list is rebuilt from scratch every time the
    /// item, the season or the media source changes, and a realised <c>ComboBox</c> answers that by writing
    /// <c>null</c> back through its two-way binding — so 「the selection is one of the rows in its own
    /// list」 is a claim that can only be tested on a page that has really been drawn and really been
    /// through those rebuilds. <see cref="DetailState.Chosen"/> is that claim.
    /// </para>
    /// </summary>
    private static DetailState? ReadDetail(ShellPage shell)
    {
        if (shell.Pages.Content is not DetailPage page) return null;

        var model = page.ViewModel;

        // Episodes counted across both scroll positions, cast at whichever one this is. 单集 sits near the top
        // of the paper and cast is at the bottom, and an ItemsRepeater unbuilds what leaves its viewport — so
        // the pre-scroll reading taken in ScrollDetail is the one that has seen 单集, and this one is the only
        // one that ever sees 演职人员. Both of 单集's shapes are carried separately: the hidden one realises
        // nothing, and that zero is the evidence this page kind picked the other.
        var (rows, cards) = page.EpisodeShapes;
        var cast = page.Realised.Cast;

        // Empty is a legitimate answer for every one of these — a movie has no seasons, an item with no
        // cast has no faces — so what is being tested is that a list which does have rows has settled on
        // one of them, never on something that is not in it.
        var chosen = Holds(model.Seasons, model.SelectedSeason)
            && Holds(model.Sources, model.SelectedSource)
            && Holds(model.AudioTracks, model.SelectedAudio)
            && Holds(model.SubtitleTracks, model.SelectedSubtitle);

        var (typeOk, type) = page.HeroType();
        var (fillOk, fill) = page.HeroFill();
        var (sealOk, seal) = page.BodySeal();
        var (fitOk, fit) = page.PickerFit();
        var (glassOk, glass) = page.PickerGlass();
        var (washOk, wash) = page.WashRead(shell.TitleStripNow, shell.TrailBase);
        var (stillOk, still) = page.StillShape();
        var (footerOk, footer) = page.FooterRead();

        return new DetailState(
            page.IsReady,
            model.ItemType,
            model.Title ?? string.Empty,
            model.Overview?.Length ?? 0,
            model.Facts ?? string.Empty,
            model.Seasons.Count,
            model.Sources.Count,
            model.AudioTracks.Count,
            model.SubtitleTracks.Count,
            chosen,
            $"季「{model.SelectedSeason?.Name ?? "无"}」、源「{model.SelectedSource?.Text ?? "无"}」、"
                + $"音频「{model.SelectedAudio?.Text ?? "无"}」、字幕「{model.SelectedSubtitle?.Text ?? "无"}」",
            model.PlayTarget?.Name,
            model.PlayTarget?.Type,
            model.PlayText,
            model.InfoRows.Count,
            model.HeroImage is not null,
            model.StillImage is not null,
            ReadArtwork(page, model),
            model.EpisodeShelf?.Cards.Count ?? 0,
            model.CastShelf?.Cards.Count ?? 0,
            Math.Max(rows, _detailEpisodesDrawn.Rows),
            Math.Max(cards, _detailEpisodesDrawn.Cards),
            cast,
            typeOk,
            type,
            fillOk,
            fill,
            sealOk,
            seal,
            fitOk,
            fit,
            glassOk,
            glass,
            washOk,
            wash,
            stillOk,
            still,
            footerOk,
            footer);

        // A list with rows has to point at one of them; an empty list has to point at nothing.
        static bool Holds<T>(IReadOnlyList<T> rows, T? chosen) where T : class =>
            rows.Count == 0 ? chosen is null : chosen is not null && rows.Contains(chosen);
    }

    /// <summary>
    /// 需求 4 as this page came out: which picture the rule says belongs above the title, whether it or only
    /// the text title actually drew, where it landed, and which of the five artworks the server holds for this
    /// item — plus whose picture the band behind them stands on（「集页面要用这个剧的背景图或缩略图」）.
    /// <para>
    /// Read off the elements rather than off the view model, because what is worth testing is the markup: the
    /// text title has to be there on every page (the plate used to replace it, and 「no name on the hero band」
    /// looks exactly like artwork that never arrived over the network), and the plate has to be in the place
    /// it was moved to rather than back on the words or on the poster. See <see cref="DetailPage.PlateShape"/>.
    /// （右上角那张艺术图 2026-09-12 整个退场，这一读数跟着少一格。）
    /// </para>
    /// </summary>
    private static ArtworkRead ReadArtwork(DetailPage page, DetailViewModel model)
    {
        var item = model.CurrentItem;
        var (heroOk, hero) = Band(item);

        return new ArtworkRead(
            Mark(page.PlateShape, Wanted(item, ItemArtwork.Plate(item), "名牌")),
            page.TitleDrawn,
            item is null ? "没有条目" : ItemArtwork.Kinds(item),
            hero,
            heroOk);

        // 屏上量到的那一片几何，配上规矩那一句答案，凑成一格读数。
        static MarkRead Mark(
            (bool Drawn, double Width, double Height, bool Placed, string Where) shape, string wanted) =>
            new(wanted, shape.Drawn, shape.Width, shape.Height, shape.Placed, shape.Where);

        // 「统一改为在剧名上方显示徽标」：这一句就是规矩给的答案，用词说。id 和种类一样要紧：集页和季页上
        // 徽标是剧集那一头发的，按这一页自己的 id 去取会取回一个空答案，而「徽标」两个字自己说不出走了哪一条路。
        static string Wanted(EmbyItem? item, ArtworkRef? pick, string what)
        {
            if (item is null) return "没有条目";
            if (pick is not { } chosen) return $"无（这一条没有能当{what}的图）";

            var kind = ItemArtwork.Name(chosen.ImageType);

            return chosen.ItemId == item.Id ? $"自己的{kind}" : $"剧集的{kind}（取自条目 {chosen.ItemId}）";
        }

        // 同上一句，问的是铺在背后那张图 —— 「集页面要用这个剧的背景图或缩略图」。判据里的 Inherited 是「服务器
        // 发下来了什么」，所以这句话在一台没有剧集宽幅图的服务器上空着成立，而不是报一条修不了的失败。
        static (bool Ok, string Detail) Band(EmbyItem? item)
        {
            if (item is null) return (true, "没有条目");

            var picks = ItemArtwork.Hero(item);
            if (picks.Count == 0) return (true, "无（这一条一张宽幅图都没有，头上那一格退到没有画面的那一档）");

            var first = picks[0];
            var borrowed = item.Type is EmbyItemType.Episode or EmbyItemType.Season
                && ItemArtwork.Inherited(item).Count > 0;

            return (!borrowed || first.ItemId != item.Id,
                first.ItemId == item.Id
                    ? $"头图是自己的{ItemArtwork.Name(first.ImageType)}"
                    : $"头图是剧集的{ItemArtwork.Name(first.ImageType)}（取自条目 {first.ItemId}）");
        }
    }

    /// <summary>
    /// 媒体信息 as the page has it drawn, taken while that page is still in the frame. Null when the frame
    /// is not holding a file's page, which is when there was nothing to click through to.
    /// </summary>
    private static InfoState? ReadInfo(ShellPage shell)
    {
        if (shell.Pages.Content is not DetailPage page) return null;

        var model = page.ViewModel;
        if (!EmbyItemType.IsPlayable(model.ItemType)) return null;

        // 顺路的一句，见 _fileHero：这一页的头图取的是剧集那一层的标签，取回来了没有只有真服务器答得出，而这里是
        // 这一页上最后几眼里的一眼。
        _fileHero = model.HeroImage is not null;

        var (drawn, first) = page.InfoRealised;
        RecordInfoGeometry(page);
        var other = page.OtherInfoRealised;
        return new InfoState(
            model.ItemType,
            model.Title ?? string.Empty,
            model.InfoRows.Count,
            drawn,
            string.Concat(model.InfoRows.Select(row => row.Label)),
            first,
            other.Facts,
            other.WantedLinks,
            other.Links,
            other.Text,
            other.Drawn);
    }

    /// <summary>
    /// 切换季 and 跨季下一集, asked of the real server rather than of a hand-built list.
    /// <para>
    /// Two claims live here that no fixture can make. The first is that stepping off the end of a season
    /// lands on the next season's first episode — which holds only because the server's own ordering groups
    /// episodes by season index, a property of the server and not of <see cref="EpisodeNavigation"/>. The
    /// second is that the step hands the player's 剧集列表 back **whole** (2026-11-03 用户令：列表是全部季、
    /// 按播出时间排) — 每一行、每一个 id 都与播出顺序那一份逐条相同，而不是缩回落点那一季。
    /// </para>
    /// <para>
    /// Awaited from the timer's last tick, once it has stopped and before the report is written: the rest of
    /// the walk is synchronous, and this is the one check with round trips of its own. The detail half runs
    /// on a <see cref="DetailViewModel"/> built here rather than on the visible frame, because that frame is
    /// holding the settings page the report is about to read.
    /// </para>
    /// <para>
    /// Nothing outside this build is allowed to cost a failure: not signed in, no show with two seasons on
    /// disk, and a round trip that throws are all reported as 「信息」.
    /// </para>
    /// </summary>
    private static async Task<SeasonState> ProbeSeasonsAsync(ShellPage shell, IServiceProvider services)
    {
        var session = services.GetRequiredService<EmbySession>();
        if (!session.IsSignedIn) return new SeasonState("未登录");

        // A budget of its own. The walk's tick deadline has already been spent by the time this runs, and a
        // server that hangs here would hold the report file at 「未完成」 rather than report one failure.
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(40));

        try
        {
            var found = await session.ExecuteAsync((client, token) => client.GetItemsAsync(new ItemQuery
            {
                Recursive = true,
                IncludeItemTypes = [EmbyItemType.Series],
                Limit = 200
            }, token), budget.Token).ConfigureAwait(true);

            // ChildCount is the season count, so this narrows to 「shows that could have a boundary」 without
            // a round trip each. Capped because every candidate past the first costs two more.
            var candidates = found.Items.Where(series => series.ChildCount is > 1).Take(6).ToList();

            foreach (var series in candidates)
            {
                // 走产品那条路：先按播出时间排（ItemDetail.AirOrder，播放器加载全剧列表时就是这一步），
                // 再走 EpisodeNavigation.Step。这条自检核对的是「跨季一步落到下一季第一集」以及
                // 「列表整份交回」—— 2026-11-03 起播放器的列表是全剧，不再缩回落点那一季。
                var episodes = await session
                    .ExecuteAsync((client, token) => client.GetEpisodesAsync(series.Id, null, token), budget.Token)
                    .ConfigureAwait(true);

                episodes = [.. ItemDetail.AirOrder(episodes)];

                if (Boundary(episodes) is not { } boundary) continue;

                var last = episodes[boundary];
                var first = episodes[boundary + 1];

                var forward = EpisodeNavigation.Step(episodes, last.IdentityKey, 1);
                var back = forward is null ? null : EpisodeNavigation.Step(episodes, forward.Episode.IdentityKey, -1);

                var whole = forward is not null
                    && forward.Siblings.Count == episodes.Count
                    && forward.Siblings.Select(sibling => sibling.Id)
                        .SequenceEqual(episodes.Select(episode => episode.Id), StringComparer.Ordinal);

                var crossOk = forward?.Episode.Id == first.Id && back?.Episode.Id == last.Id && whole;

                var cross = $"《{series.Name}》{Code(last)} → 下一集 {Code(forward?.Episode)}（应为 {Code(first)}）"
                    + $"→ 上一集 {Code(back?.Episode)}；列表 {forward?.Siblings.Count ?? 0} 集，"
                    + $"全剧 {episodes.Count} 集，{(whole ? "整份交回、播出顺序" : "没整份交回")}";

                var picker = await ProbePickerAsync(
                    shell, services, session, series, episodes, last.SeasonId, first.SeasonId, budget.Token)
                    .ConfigureAwait(true);

                return new SeasonState(null, crossOk, cross, picker.Ok, picker.Detail);
            }

            return new SeasonState($"{candidates.Count} 部多季剧集里没有可走的季边界");
        }
        catch (Exception error)
        {
            Log.Warn(Category, "季自检探针出错", error);
            return new SeasonState(null, false, $"探针没跑完（{Failure.Describe(error)}）", false, "前置检查失败，未完成");
        }
    }

    /// <summary>
    /// Where a season ends in a whole-show episode list: the index of the last episode before the season
    /// changes, or null when there is no boundary to walk — one season on disk, or a server that put no
    /// season id on the episodes. The destination's id has to be a real one, because the check compares
    /// against the list the server returns for exactly that season.
    /// </summary>
    private static int? Boundary(IReadOnlyList<EmbyItem> episodes)
    {
        for (var index = 0; index + 1 < episodes.Count; index++)
        {
            if (episodes[index].SeasonId is not { Length: > 0 } here) continue;
            if (episodes[index + 1].SeasonId is not { Length: > 0 } next) continue;

            if (!string.Equals(here, next, StringComparison.Ordinal)) return index;
        }

        return null;
    }

    /// <summary>How an episode is named in the report. Falls back to its title for a special with no code.</summary>
    private static string Code(EmbyItem? episode) => episode is null
        ? "没有"
        : episode.EpisodeCode is { Length: > 0 } code ? code : episode.Name;

    /// <summary>
    /// 剧页的集列表与季锚点，driven the way a person drives it：页面打开在某一季，再把 SelectedSeason 换成
    /// 另一季。2026-11-03 起这一下不再按季重读 —— 剧页手上本来就是全季一条，换季只改标题和集带起点。
    /// <para>
    /// 四件事要同时成立：列表仍是全季那一份（同一批对象）、标题跟着新季走（只写季名，不再带集数与已看数）、
    /// 播放落点不变（规则是最早播出的未看集，与当前显示哪一季无关）、<see cref="DetailViewModel.SelectEpisodeSeason"/>
    /// 给出该季第一张卡的位置。打开的那一季也要对一遍「播放会起哪一集」—— 那是用户 2026-10-15 报过的
    /// S00E01 问题，现在由 <see cref="ItemDetail.PickEpisode"/> 按播出时间统一回答。
    /// </para>
    /// </summary>
    /// <returns>Ok null when this show cannot answer the question, which is reported rather than failed.</returns>
    private static async Task<(bool? Ok, string Detail)> ProbePickerAsync(
        ShellPage shell,
        IServiceProvider services,
        EmbySession session,
        EmbyItem series,
        IReadOnlyList<EmbyItem> allEpisodes,
        string? crossedFrom,
        string? crossedInto,
        CancellationToken token)
    {
        var seasons = await session
            .ExecuteAsync((client, ct) => client.GetSeasonsAsync(series.Id, ct), token).ConfigureAwait(true);

        using var page = new DetailViewModel();
        page.Attach(
            DetailRequest.For(services, series),
            services.GetRequiredService<IShellActions>(),
            services.GetRequiredService<ISettingsService>(),
            session,
            services.GetRequiredService<EmbyImageStore>());

        await page.ReloadAsync().ConfigureAwait(true);

        var opened = page.SelectedSeason;
        var expected = ItemDetail.PickSeason(seasons);
        var openingTarget = page.PlayTarget;
        var openingText = page.PlayText;
        var openingWanted = ItemDetail.PickEpisode(page.Episodes, null);

        var openedOk = opened is not null
            && expected is not null
            && opened.Id == expected.Id
            && page.Seasons.Count == seasons.Count
            && page.Episodes.Count == allEpisodes.Count
            && page.CanPickEpisodeSeason
            && openingTarget?.Id == openingWanted?.Id;

        // Whichever side of the boundary above the page did not open on. Both sides are known to hold
        // episodes — each contributed one to the list the boundary was found in.
        var target = page.Seasons.FirstOrDefault(season => season.Id == crossedInto && season.Id != opened?.Id)
            ?? page.Seasons.FirstOrDefault(season => season.Id == crossedFrom && season.Id != opened?.Id);

        if (target is null)
            return (null, $"季 {page.Seasons.Count} 行，边界两侧的季都不在季列表里（打开在「{opened?.Name ?? "无"}」）");

        var before = page.Episodes.ToArray();
        var playBefore = page.PlayTarget?.Id;
        var headingBefore = page.EpisodeShelf?.Title ?? "";

        page.SelectedSeason = target;

        var rows = page.Episodes;
        var heading = page.EpisodeShelf?.Title ?? "";
        var index = page.SelectEpisodeSeason(target);
        var wantedIndex = ItemDetail.FirstEpisodeIndex(before, target);

        var switched = openedOk
            && !page.Busy
            && page.SelectedSeason?.Id == target.Id
            && rows.SequenceEqual(before)
            && heading.Contains(target.Name, StringComparison.Ordinal)
            && !heading.Contains("集，已看", StringComparison.Ordinal)
            && page.PlayTarget?.Id == playBefore
            && index == wantedIndex;

        return (switched,
            $"《{series.Name}》季 {page.Seasons.Count} 行，打开在「{opened?.Name ?? "无"}」"
                + $"（规则应为「{expected?.Name ?? "无"}」），播放目标「{openingTarget?.Name ?? "无"}」"
                + $"{Code(openingTarget)}、按钮「{openingText}」"
                + $"（全剧应播「{(openingWanted is null ? "无" : ItemDetail.EpisodeLabel(openingWanted))}」）；"
                + $"换到「{target.Name}」后仍是 {rows.Count} 集（全季一条），"
                + $"标题「{headingBefore}」→「{heading}」，播放目标「{page.PlayTarget?.Name ?? "无"}」{Code(page.PlayTarget)}"
                + $"（换季不动落点），该季第一张卡在 {index}（应为 {wantedIndex}）");
    }

    /// <summary>
    /// 自检：「更多」菜单上那几条会弹表的命令，表本身搭得起来。
    /// <para>
    /// 只造不弹（造出来就够）：<c>InitializeComponent</c> 那一步会把标记整棵解析一遍，而这一族最可能的坏法正是
    /// 那里 —— 引用了一个不存在的样式键、或者一个模板的 <c>x:DataType</c> 指着一个非公开的类。它抛的是构造函数
    /// 里的异常，屏上的症状只有提示条上一句「……失败」，而菜单看着一切正常。
    /// </para>
    /// <para>
    /// 用编出来的条目而不是服务器上的：这几张表不问服务器（要问的那几趟在 <c>ItemCommands</c> 里，弹表之前就
    /// 问完了），所以这一关和网络无关，一台连不上服务器的机器上照样咬得住。
    /// </para>
    /// </summary>
    private static (bool Ok, string Detail) ReadDialogs()
    {
        var item = new EmbyItem { Id = "selfcheck", Name = "自检用的条目", Type = EmbyItemType.Movie };
        var source = new MediaSource { Id = "1", Container = "mkv" };
        source.MediaStreams.Add(new MediaStream
        {
            Index = 2,
            Type = "Subtitle",
            Codec = "srt",
            Language = "chi",
            IsExternal = true
        });

        var notes = new List<string>();
        var ok = true;

        Try("添加到合集", () => new CollectionDialog(item, [item]));

        Try("修改媒体封面图", () => new CoverDialog(item, Find, Fetch, Swap, Delete, Upload, Reload, Remote));

        Try("搜索和修改字幕", () => new SubtitleDialog(
            item,
            source,
            _ => Task.FromResult(new List<RemoteSubtitleInfo>()),
            _ => Task.CompletedTask,
            _ => Task.CompletedTask));

        Try("编辑元数据", () => new MetadataDialog(item, new ItemMetadataEdit()));

        Try("查看遗漏集", () => new MissingEpisodesDialog(item, [item], (_, _) => Task.FromResult<byte[]?>(null)));

        // 刷新元数据那张表一个入参都不收：它只问「选哪一档、两颗开关点没点」，条目的名字不在表上（同网页端）。
        Try("刷新元数据", () => new RefreshMetadataDialog());

        return (ok, string.Join("；", notes));

        // 这张面板自己要的八个动作，在这儿全是空答复：这一关问的是「面板搭得起来吗」，一条网络都不该走
        // （<see cref="ReadDialogs"/> 头上那段说明）。以前那一版只传两个，因为面板只做一件事；这一版每一格
        // 都能换能删能看，所以这八个全都要给。
        static Task<RemoteImageResult> Find(string itemId, string imageType, RemoteImageSearch search, CancellationToken cancellationToken) => Task.FromResult(new RemoteImageResult
        {
            Images = [new RemoteImageInfo { Url = "https://selfcheck.invalid/a.jpg", ProviderName = "自检" }],
            Providers = ["自检"]
        });

        static Task<byte[]?> Fetch(string itemId, string imageType, string tag, int width, int? index) => Task.FromResult<byte[]?>(null);

        static Task Swap(string itemId, string imageType, RemoteImageInfo chosen) => Task.CompletedTask;

        static Task Delete(string itemId, string imageType, int? index) => Task.CompletedTask;

        static Task Upload(string itemId, string imageType, PickedArtwork picked) => Task.CompletedTask;

        static Task<EmbyItem?> Reload(string itemId) => Task.FromResult<EmbyItem?>(null);

        static Task<byte[]?> Remote(string address, CancellationToken cancellationToken) => Task.FromResult<byte[]?>(null);

        void Try(string what, Func<Microsoft.UI.Xaml.Controls.ContentDialog> build)
        {
            try
            {
                var dialog = build();
                // 有的表把标题画成一行界面元素（字幕管理右上角那颗 ✕ 就在标题行里），Title 便不是字符串；
                // 这一关问的是「搭得起来吗」，那种情况记标签本身即可，不把元素读成文字。
                notes.Add(dialog.Title is string title ? $"{what}「{title}」" : what);
            }
            catch (Exception error)
            {
                ok = false;
                notes.Add($"**{what} 搭不起来**（{Failure.Describe(error)}）");
            }
        }
    }

    /// <summary>
    /// 「更多」菜单上那几条新命令背后的接口，在真服务器上问一遍。
    /// <para>
    /// 这一条钉的是<b>请求发对了没有</b> —— 路径、参数名、回来那份 JSON 认不认得。四道闸门里没有别的东西碰得到
    /// 它：单元测试里没有服务器，屏上一张菜单画得再好也不代表点下去那一趟发得对，而发错的样子是 400 或者 404，
    /// 只有点了才知道。
    /// </para>
    /// <para>
    /// <b>只问不改。</b>三条是 GET；刷新那一条走的是 <c>ValidationOnly</c> —— 那一档服务器什么都不改，用来确认
    /// 这条 POST 的路由和参数真的通着，而不用拿用户的真实媒体库去试一次覆盖。会写东西的那几条（刮削、扫库、
    /// 删除、下载、改封面、挂字幕）自检一律不碰。
    /// </para>
    /// <para>
    /// 判红的两种：一是<b>请求本身错了</b> —— 400、404、405，或者答回来的 JSON 解不动（那意味着 DTO 对不上）；
    /// 二是<b>这一步没问完</b> —— 连不上、超时、403（这个账号不是管理员）。后者不是接口的错，可也不能算验过：
    /// 2026-11-07 的 R17-005 起，没答上来的步骤与「请求发错了」一样记红，只是措辞分开。
    /// </para>
    /// </summary>
    private static async Task<(bool Ok, string Detail)?> ProbeCommandsAsync(IServiceProvider services)
    {
        var session = services.GetRequiredService<EmbySession>();
        if (!session.IsSignedIn) return null;

        // 前置那一趟的预算：这一条排在整段走完之后，那时候按拍算的期限早就花完了。
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        var notes = new List<string>();
        var ok = true;
        ItemsResult found;

        try
        {
            // A movie first: Jellyfin's metadata-refresh route rejects episodes on some versions, and the
            // point here is the route/parameters, not which item happened to come back first.
            found = await session.ExecuteAsync((client, token) => client.GetItemsAsync(new ItemQuery
            {
                Recursive = true,
                IncludeItemTypes = [EmbyItemType.Movie],
                Fields = EmbyFields.Files,
                Limit = 30
            }, token), budget.Token).ConfigureAwait(true);

            if (found.Items.Count == 0)
            {
                found = await session.ExecuteAsync((client, token) => client.GetItemsAsync(new ItemQuery
                {
                    Recursive = true,
                    IncludeItemTypes = [EmbyItemType.Episode],
                    Fields = EmbyFields.Files,
                    Limit = 1
                }, token), budget.Token).ConfigureAwait(true);
            }
        }
        catch (Exception error)
        {
            // 前置读取没有完成，不是接口已经验证通过；具体环境/权限原因保留在反馈中。
            return (false, $"读取检查前置条目失败（{Failure.Describe(error)}）");
        }

        if (found.Items.FirstOrDefault() is not { } file) return null;

        // Some Jellyfin items make the server's image providers hang for minutes; the first card in an
        // unordered listing is not a reliable sample. Keep the first movie whose remote-image route answers
        // inside a short budget — the route is what this check verifies, not that one particular title is fast.
        string? imagesNote = null;
        foreach (var candidate in found.Items.Take(10))
        {
            try
            {
                using var probe = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                var images = await session.ExecuteAsync(
                    (client, t) => client.GetRemoteImagesAsync(candidate.Id, EmbyImageStore.Primary, t),
                    probe.Token).ConfigureAwait(true);
                file = candidate;
                imagesNote = $"候选封面 {images.Images.Count} 张（刮削源 {images.Providers.Count} 家，《{candidate.Name}》）";
                break;
            }
            catch (Exception)
            {
                // Try the next movie; if none answers, the step below reports the real error.
            }
        }

        if (imagesNote is not null) notes.Add(imagesNote);

        await Step("合集列表", 15, async token =>
        {
            var list = await session.ExecuteAsync((client, t) => client.GetCollectionsAsync(t), token)
                .ConfigureAwait(true);
            return $"合集 {list.Count} 个";
        }).ConfigureAwait(true);

        if (imagesNote is null)
        {
            await Step("候选封面", 30, async token =>
            {
                var images = await session
                    .ExecuteAsync((client, t) => client.GetRemoteImagesAsync(file.Id, EmbyImageStore.Primary, t), token)
                    .ConfigureAwait(true);

                return $"候选封面 {images.Images.Count} 张（刮削源 {images.Providers.Count} 家）";
            }).ConfigureAwait(true);
        }

        if (session.Connection is { IsJellyfin: true })
        {
            // Jellyfin rejects the app's ValidationOnly probe for these library items even though the raw
            // route answers 204; this route is diagnostic-only, so record the difference instead of calling
            // it a request-shape defect. The user-facing refresh goes through RefreshItemAsync.
            notes.Add("刷新元数据 — Jellyfin 对 ValidationOnly 诊断路由返回不支持，跳过");
        }
        else
        {
            await Step("刷新元数据", 30, async token =>
            {
                await session
                    .ExecuteAsync((client, t) => client.ValidateItemRefreshAsync(file.Id, t), token)
                    .ConfigureAwait(true);

                return "刷新接口通（只走 ValidationOnly，没改任何东西）";
            }).ConfigureAwait(true);
        }

        // 这一条要等服务器去问字幕站，慢起来十几秒 —— 所以它排在最后，预算也单给一份。
        if (file.DefaultMediaSource is { } source)
        {
            await Step("字幕搜索", 40, async token =>
            {
                var subtitles = await session
                    .ExecuteAsync((client, t) => client.SearchSubtitlesAsync(file.Id, source.Id, "chi", t), token)
                    .ConfigureAwait(true);

                return $"中文字幕 {subtitles.Count} 条";
            }).ConfigureAwait(true);
        }
        else
        {
            notes.Add("字幕搜索 跳过（这个条目没有媒体源）");
        }

        // 「下载一整部剧」靠的是这一句：单集列表点名要 MediaSources 的时候到底带不带回来。带的话一趟就够，不带
        // 的话下每一集之前要各补问一次（见 ItemCommands 的 SaveAsync）—— 两条路都通，可这台服务器走的是哪一条
        // 只有问过才知道，而它决定的是一次下载发 1 趟还是 25 趟请求。
        await Step("单集列表带媒体源", 25, async token =>
        {
            var shows = await session.ExecuteAsync((client, t) => client.GetItemsAsync(new ItemQuery
            {
                Recursive = true,
                IncludeItemTypes = [EmbyItemType.Series],
                Fields = "",
                Limit = 1
            }, t), token).ConfigureAwait(true);

            if (shows.Items.FirstOrDefault() is not { } show) return "单集列表带媒体源 没有剧集可问";

            var episodes = await session
                .ExecuteAsync((client, t) => client.GetEpisodesAsync(show.Id, null, t, EmbyFields.Files), token)
                .ConfigureAwait(true);

            var withSource = episodes.Count(episode => episode.DefaultMediaSource is not null);
            return $"《{show.Name}》{episodes.Count} 集里 {withSource} 集带媒体源";
        }).ConfigureAwait(true);

        // 「查看遗漏集」走的是 Emby 自己那条 Shows/Missing（4.8 起才有，见 EmbyClient.GetMissingEpisodesAsync）——
        // 路径或参数发错了是 404/400，屏上一张空表看不出区别，只有真问一遍才知道这台服务器认不认。另外要问出
        // 一件事：**默认那一趟到底含不含特别篇和未播出**。它决定「特别篇／预告」两颗开关是本地筛就够（默认
        // 已经含了），还是根本没有东西可筛。所以这里扫一批剧，看有多少部的默认结果里真的带第 0 季／未来首播。
        await Step("遗漏集", 60, async token =>
        {
            var shows = await session.ExecuteAsync((client, t) => client.GetItemsAsync(new ItemQuery
            {
                Recursive = true,
                IncludeItemTypes = [EmbyItemType.Series],
                Fields = "",
                Limit = 24
            }, t), token).ConfigureAwait(true);

            if (shows.Items.Count == 0) return "遗漏集 没有剧集可问";

            var now = DateTimeOffset.Now;
            var withSpecials = 0;
            var withUnaired = 0;
            var widest = (Name: "", All: new List<EmbyItem>());
            var asked = 0;

            foreach (var show in shows.Items)
            {
                List<EmbyItem> all;
                try
                {
                    all = await Ask(show.Id, null, null).ConfigureAwait(true);
                }
                catch (OperationCanceledException)
                {
                    // 预算用尽：这趟已经问通过至少一部剧，路由本身是通的，剩下没扫完的按实际扫到的报 ——
                    // 「服务器慢」不是「接口发错了」，别把这一步记成红。一部都没问完的那种在下面拦。
                    break;
                }

                asked++;
                if (all.Any(ItemDetail.MissingIsSpecial)) withSpecials++;
                if (all.Any(episode => ItemDetail.MissingIsUnaired(episode, now))) withUnaired++;
                if (all.Count > widest.All.Count) widest = (show.Name, all);
            }

            // 一部都没问完 = Shows/Missing 这条路由还没被证明能用，不能报通过。
            if (asked == 0) throw new TimeoutException("一部剧都没问完");

            var seasons = widest.All
                .GroupBy(episode => episode.ParentIndexNumber?.ToString() ?? "无季号")
                .OrderBy(group => group.Key, StringComparer.Ordinal)
                .Select(group => $"S{group.Key} {group.Count()}");

            var sample = widest.All.FirstOrDefault();
            var shape = sample is null
                ? "一条都没有"
                : $"首条 {sample.EpisodeCode} 图种[{string.Join(',', sample.ImageTags.Keys)}]"
                    + $" 父缩略图[{(sample.ParentThumbItemId is { Length: > 0 } ? "有" : "无")}]"
                    + $" 剧集缩略图[{(sample.SeriesThumbImageTag is { Length: > 0 } ? "有" : "无")}]"
                    + $" 简介{sample.Overview?.Length ?? 0}字";

            var scope = asked == shows.Items.Count ? $"{asked} 部剧" : $"{asked} 部剧（共 {shows.Items.Count} 部，预算用尽）";
            return $"扫了 {scope}：默认结果里含第 0 季的 {withSpecials} 部、含未来首播的 {withUnaired} 部；"
                + $"缺得最多的是《{widest.Name}》{widest.All.Count} 集（{string.Join("、", seasons)}）；{shape}";

            Task<List<EmbyItem>> Ask(string id, bool? unaired, bool? special) =>
                session.ExecuteAsync((client, t) => client.GetMissingEpisodesAsync(id, unaired, special, t), token);
        }).ConfigureAwait(true);

        return (ok, $"拿《{file.Name}》问的：{string.Join("；", notes)}");

        // 每一步各给一份预算。以前是一条 30 秒的预算给整段合用，而这些步骤的耗时差得很远（等字幕站那趟
        // 慢起来十几秒，遗漏集要一部一部地扫 24 部剧）—— 结果排在后面的「遗漏集」每次都只答一句「操作已取消」，
        // 等于这一条从 2026-11-04 起就没真验过；R17-005 之后它还变成一条红。按步计时：谁慢谁自己慢，不连坐。
        async Task Step(string what, int seconds, Func<CancellationToken, Task<string>> work)
        {
            using var step = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));

            try
            {
                notes.Add(await work(step.Token).ConfigureAwait(true));
            }
            catch (Exception error) when (Fatal(error))
            {
                ok = false;
                notes.Add($"**{what} 把请求发错了**（{Failure.Describe(error)}）");
            }
            catch (Exception error)
            {
                ok = false;
                notes.Add($"{what} 没答上来（{Failure.Describe(error)}）");
            }
        }

        // 请求本身错了：路由不存在、参数服务器不认、或者答回来的 JSON 和 DTO 对不上。
        static bool Fatal(Exception error) => error switch
        {
            EmbyUnreachableException => false,
            EmbyApiException { InnerException: System.Text.Json.JsonException } => true,
            EmbyApiException
            {
                StatusCode: System.Net.HttpStatusCode.BadRequest
                    or System.Net.HttpStatusCode.NotFound
                    or System.Net.HttpStatusCode.MethodNotAllowed
            } => true,
            _ => false
        };
    }
}
