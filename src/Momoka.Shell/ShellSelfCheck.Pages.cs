using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Mpv;
using Momoka.Playback;
using Momoka.Services;
using Momoka.Shell.Platform;
using Momoka.Shell.Views;

namespace Momoka.Shell;

/// <summary>
/// 一页一关，前半：容器（依赖注入那一箱）、媒体库、登录、详情页、媒体信息、季。判的是 <c>.Reads</c> 那一段
/// 记下来的读数，所以这里一行都不去碰活着的树。
/// <para>
/// 拆成几个文件的缘由见主文件 <see cref="ShellSelfCheck"/> 的类注释。
/// </para>
/// </summary>
internal static partial class ShellSelfCheck
{
    /// <summary>
    /// The container, and the one thing about it that a passing startup does not already prove.
    /// <para>
    /// That every registration resolves is checked at build time by
    /// <see cref="ServiceProviderOptions.ValidateOnBuild"/> — so the app reaching this point already says
    /// so for anything with an injected constructor. What it does not cover is the factory lambdas: a
    /// <c>provider =&gt; new X(...)</c> is opaque to validation and only runs when something asks for an
    /// <c>X</c>, so a mistake inside one waits for the first page that needs it. Asking for all of them
    /// here moves that to startup.
    /// </para>
    /// <para>
    /// The second half is the part worth having. Every service is registered as a singleton because the
    /// settings object is edited in place by the settings page and the session holds the token — two
    /// instances of either means an edit on one page invisible to the next, or a sign-in the rest of the
    /// app never sees. Resolving twice and comparing by reference is what proves that.
    /// </para>
    /// <para>
    /// And then one reading no amount of resolving can give: whether <see cref="IUiDispatcher"/> points at
    /// the thread that draws. A dispatcher over the wrong queue resolves, is a singleton, and marshals
    /// everything into a void.
    /// </para>
    /// </summary>
    private static void ReportContainer(
        IServiceProvider services,
        StringBuilder report,
        Action<string, bool, string> check)
    {
        // Every registration, named so a failure says which one. Resolved through the same
        // GetRequiredService the app uses, so this exercises the factory lambdas rather than inspecting
        // the descriptors.
        var registrations = new (string Name, Func<object> Resolve)[]
        {
            ("AppPaths", () => services.GetRequiredService<AppPaths>()),
            ("ISecretProtector", () => services.GetRequiredService<ISecretProtector>()),
            ("SettingsStore", () => services.GetRequiredService<SettingsStore>()),
            ("AppSettings", () => services.GetRequiredService<AppSettings>()),
            ("CredentialVault", () => services.GetRequiredService<CredentialVault>()),
            ("DeviceIdentity", () => services.GetRequiredService<DeviceIdentity>()),
            ("EmbySession", () => services.GetRequiredService<EmbySession>()),
            ("EmbyImageStore", () => services.GetRequiredService<EmbyImageStore>()),
            ("ShaderGroupResolver", () => services.GetRequiredService<ShaderGroupResolver>()),
            ("PlaybackPlanner", () => services.GetRequiredService<PlaybackPlanner>()),
            ("ShaderStaging", () => services.GetRequiredService<ShaderStaging>()),
            ("PlaybackBackendFactory", () => services.GetRequiredService<PlaybackBackendFactory>()),
            ("PlaybackService", () => services.GetRequiredService<PlaybackService>()),
            ("ISettingsService", () => services.GetRequiredService<ISettingsService>()),
            ("IServerCapabilities", () => services.GetRequiredService<IServerCapabilities>()),
            ("IUiDispatcher", () => services.GetRequiredService<IUiDispatcher>()),
            ("IClipboard", () => services.GetRequiredService<IClipboard>()),
            ("ISystemLauncher", () => services.GetRequiredService<ISystemLauncher>())
        };

        var unresolved = new List<string>();
        var duplicated = new List<string>();

        foreach (var (name, resolve) in registrations)
        {
            try
            {
                var first = resolve();
                // A singleton hands back the same object every time; anything else here would mean two
                // settings objects, or two sessions with two tokens.
                if (!ReferenceEquals(first, resolve())) duplicated.Add(name);
            }
            catch (Exception error)
            {
                unresolved.Add($"{name}（{error.GetType().Name}）");
            }
        }

        check("服务容器", unresolved.Count == 0 && duplicated.Count == 0,
            unresolved.Count > 0 ? $"解析失败：{string.Join("、", unresolved)}"
                : duplicated.Count > 0 ? $"不是单例：{string.Join("、", duplicated)}"
                : $"{registrations.Length} 项注册全部解析，且都是单例");

        // The one cross-registration fact left worth stating now that the pages resolve their own services:
        // the settings service reads the container's settings object rather than a second copy of the file.
        // A SettingsService that called Load() for itself would compile, pass every check above, and quietly
        // hand the settings page a document nothing else in the app was looking at.
        var settings = services.GetRequiredService<ISettingsService>();
        var sameSettings = ReferenceEquals(settings.Settings, services.GetRequiredService<AppSettings>());

        check("设置服务与容器同源", sameSettings,
            sameSettings ? "ISettingsService.Settings 就是容器里的那一个 AppSettings" : "设置服务持有的文档与容器里的不同");

        // Resolving the dispatcher proves it exists; this proves it points at the right thread, which is the
        // one thing about it that can be wrong without anything throwing. The check runs from the self-check
        // timer's tick, so it is on the UI thread — which means Run has to execute inline here. If it queues
        // instead, the container captured some other thread's queue, and every log append and every mpv
        // status update would be marshalled somewhere nothing is drawing. Post is asked the opposite
        // question: the diagnostics page needs it to hop even when it is already on the UI thread, so an
        // implementation that quietly ran inline would put a row into a bound collection mid-layout.
        var dispatcher = services.GetRequiredService<IUiDispatcher>();

        var ranInline = false;
        dispatcher.Run(() => ranInline = true);

        var postedInline = false;
        var accepted = dispatcher.Post(() => postedInline = true);

        check("界面线程调度器", ranInline && accepted && !postedInline,
            $"Run 在界面线程上{(ranInline ? "直接执行" : "改为排队，说明拿到的不是界面线程")}；"
                + $"Post {(accepted ? "已受理" : "被拒绝")}，{(postedInline ? "但立即执行了" : "并留到下一轮")}");

        // Informational: the two readings the pages get from a service rather than from a handle on
        // everything, which is what the container was for.
        var version = services.GetRequiredService<IServerCapabilities>().ServerVersion;
        report.AppendLine($"[信息] 服务读数 — 库页每次取 {LibraryBrowse.ChunkSize} 条（内部块），服务器版本 {version?.ToString() ?? "未知"}");

        // 着色器档位表点名的文件，在**发布出去的这个目录里**真的有没有。The unit test compares the table with
        // assets/shaders in the repository, which is a different question: the copy step, the csproj glob and
        // the publish layout all sit between the two. A file that is named and missing is mpv logging a load
        // failure per frame while the picture merely 「looks a bit off」 — nothing else in the four gates sees it.
        var missing = ShaderGroupCatalog.MissingShaderFiles();
        var chains = ShaderGroupCatalog.For(services.GetRequiredService<AppSettings>().Shaders.Gpu);

        check("着色器档位的文件都在", missing.Count == 0,
            missing.Count > 0
                ? $"缺 {missing.Count} 个：{string.Join("、", missing.Take(5).Select(Path.GetFileName))}"
                : $"{ShaderGroupCatalog.ShaderFiles.Count} 个文件全在，{chains.Count} 个档位可选，"
                    + $"目录 {ShaderGroupCatalog.ShaderRoot}");

        // 三条互斥、色度重建、hdeband 与内置 deband、每个着色器的运行前置条件、链照 mpv 的执行次序写 —— 单测里
        // 已经钉过一遍，这一关是拿**发布出去这份构建**再问一次：档位表是编译进去的静态数据，可它依赖的着色器文件
        // 和这台机器的设置不是。
        var broken = ShaderChainRules.ProblemsInTable();
        check("着色器档位每一格都合规", broken.Count == 0,
            broken.Count > 0
                ? $"{broken.Count} 处不合规：{string.Join("；", broken.Take(3))}"
                : $"{ShaderGroupCatalog.All.Count} 格全过：放大器/后置锐化/降噪各不超过一个，每格都有色度重建，"
                    + "运行前置条件都落在了选项里，链的次序和 mpv 的执行次序一致");

        // 任务书 5.6：vo / gpu-api / hwdec 归进同一套档位。只报不判 —— 那三项是用户自己设的，替他改成「能跑」
        // 就是从另一头「界面在骗人」。默认那一套（独占管线 + gpu-next + vulkan + auto-safe）在这里应当一句话
        // 都没有。拿这一列里带 compute pass 的那条链去问：ArtCNN 在 D3D11 上比 Vulkan 慢五倍（2026-09-04
        // 实测 8.7 对 45 fps），而那条链是不是在这台机器上跑得动，恰恰要连着图形接口一起看才有答案。
        // 问法与 PlaybackPlanner 同源：内置集成管线的 vo/gpu-api 归管线契约，独占管线的图形接口归设置页。
        var appSettings = services.GetRequiredService<AppSettings>();
        var video = appSettings.Video;
        var builtIn = appSettings.Mpv.Backend == MpvBackendKind.BuiltInLibMpv;
        var integrated = builtIn && appSettings.Mpv.Pipeline == VideoPipelineKind.Integrated;
        var renderer = builtIn ? LibMpvPipelinePolicy.ForcedRenderer : video.Renderer;
        var gpuApi = integrated ? LibMpvPipelinePolicy.ForcedApi : video.GpuApi;
        var conditions = MpvRenderCheck.Problems(
            renderer,
            gpuApi,
            video.HardwareDecoding,
            chains.FirstOrDefault(chain => chain.Shaders.Any(shader => shader.ComputePasses > 0)),
            pipelineOwned: integrated);

        report.AppendLine($"[信息] 着色器的运行条件 — 管线={(integrated ? "集成" : builtIn ? "独占" : "外部 mpv")}、"
            + $"vo={renderer}、gpu-api={(string.IsNullOrWhiteSpace(gpuApi) ? "（未设置，自动）" : gpuApi)}、"
            + $"hwdec={(string.IsNullOrWhiteSpace(video.HardwareDecoding) ? "（未设置）" : video.HardwareDecoding)}："
            + (conditions.Count == 0 ? "没有需要提醒的" : string.Join("；", conditions)));

        // 截图的落点。判的是容器里那个 PlaybackPlanner 拿到的目录和同一条裁决规则（AppPaths.ResolveScreenshotDirectory
        // 过设置里的「截图保存目录」，空着落回装机落点）算出来的一致 —— 忘了在 ShellServices 里传兜底目录，
        // 编译过、播放正常、屏上一点异样都没有，只是截出来的图落到 exe 旁边，而这正是「截图」这个功能从前
        // 完全不做的那个理由。目录本身也要在：启动时会按同一份裁决建它，它还不在就是那一路断了，或者盘
        // 真的不在了 —— 两种都值得报红。
        var paths = services.GetRequiredService<AppPaths>();
        var wanted = AppPaths.ResolveScreenshotDirectory(
            services.GetRequiredService<AppSettings>().Mpv.ScreenshotDirectory,
            paths.ScreenshotDirectory)!;
        var screenshots = services.GetRequiredService<PlaybackPlanner>().ScreenshotDirectory;
        var exists = Directory.Exists(wanted);

        check("截图有落点", string.Equals(screenshots, wanted, StringComparison.OrdinalIgnoreCase) && exists,
            $"计划器拿到的是「{screenshots ?? "（没传）"}」，应当是「{wanted}」；目录{(exists ? "在" : "不在")}");
    }

    /// <summary>
    /// The library page the check walked into: the grid, requirement 4's sort menu and requirement 5's
    /// filter panel, both built by the page's own code rather than by a copy of it here. Read from the
    /// snapshot <see cref="ReadLibrary"/> took, because the walk has since moved on.
    /// </summary>
    private static void ReportLibrary(StringBuilder report, Action<string, bool, string> check)
    {
        if (_library is not { } library)
        {
            report.AppendLine("[信息] 媒体库页面 — 未打开（服务器没有报告媒体库）");
            return;
        }

        check("媒体库页面", library.Ready, $"「{library.Heading}」{library.Cards} 张卡片");
        report.AppendLine($"[信息] 列表类型 — {library.Preset ?? "未定（混合内容）"}");

        // The active server has its own sort catalogue (Jellyfin's name order is SortName,ProductionYear),
        // so the label the page itself put on the button is what says the key was recognised — looking it up
        // in Emby's catalogue alone reported every Jellyfin library as an unknown value.
        check("当前排序", !string.IsNullOrWhiteSpace(library.SortLabel),
            $"{(string.IsNullOrWhiteSpace(library.SortLabel) ? "目录里没有的值" : library.SortLabel)}"
                + $"（{library.SortKey}）{(library.Descending ? "降序" : "升序")}");

        // Ten is the floor for any real preset; the point is that the menu built and was filtered, not
        // that it came out a particular length.
        check("排序菜单", library.SortLabels.Count >= 10,
            $"{library.SortLabels.Count} 个键：{string.Join('、', library.SortLabels)}");

        // 需求 5. Built through the page's own handler, so this also proves the flyout's content parses:
        // a missing resource key in it would throw there rather than the first time a user clicks 筛选.
        // The panel's blocks are drawn by a DataTemplateSelector now, and a selector that returns no
        // template is legal and silent — so it is also asked whether every block has a shape, which a
        // count of the labels behind them cannot tell.
        check("筛选面板", library.FilterLabels.Count >= 8 && library.FilterTemplates,
            $"{library.FilterLabels.Count} 项{(library.FilterTemplates ? "" : "（有分组取不到模板，面板会是空的）")}"
                + $"：{string.Join('、', library.FilterLabels)}");

        report.AppendLine($"[信息] 当前筛选 — {library.Filters}");

        // 卡片宽度这一条从前钉的是「设置 → 海报宽度 到得了这一页」：cell、card 和解码宽从前是标记里的三个
        // 字面量，那一根滑杆动得了别的页、动不了这一页。那一行设置 2026-09-05 删掉了，宽度回到
        // <c>CardSize.PosterWidth</c>，这一条改钉「默认宽到得了这一页」—— 卡宽照旧从页面读，单元宽照旧从活的
        // 版面上读，绑定没喊出声就读到 NaN，而不是这里替它算出来的数。
        //
        // 卡宽按窗口宽度计算；图像大小是目标值，允许略小于目标以免窄窗少排一列后封面骤大。
        // 仍检查正的有限整 DIP 卡宽，以及 海报 里正好等于实际格宽、实际格高大于卡宽，防止绑定失效与额外空隙。
        //
        // The cell is only asked to equal the card in 海报: the other two shapes have cells of their own,
        // and those are the next check's business.
        check("海报尺寸", SelfCheckLayoutRules.LibraryPosterSize(
                library.View, library.CardWidth, library.CellWidth, library.CellHeight),
            $"卡片 {library.CardWidth}（默认目标宽 {CardSize.PosterWidth}），"
                + $"网格单元 {library.CellWidth:0}×{library.CellHeight:0}（视图「{library.View}」）");

        // WalkViews covers Emby's seven shapes — 海报、缩略图、列表、横幅图、光盘封面、徽标、表格 — in
        // LibraryDisplayCatalog.EmbyViews order; Jellyfin's two card layouts belong to its own library
        // probe. Validate each of the seven readings, its measured grid/text dimensions and the restored
        // selection; retain the check name.
        var walk = library.Views;
        check("媒体库七种视图的布局", SelfCheckLayoutRules.LibraryViews(walk, library.ViewRestored, library.GridTextHeight),
            string.Join('；', walk.Select(one => one.Layout == "StackLayout"
                    ? $"{one.Label} {one.Layout}（整行占页宽，不吃格宽）"
                    : $"{one.Label} {one.Layout} 格 {one.Cell:0}×{one.Row:0}"))
                + $"；走完{(library.ViewRestored ? "回到" : "没回到")}「{library.View}」");

        // 格子在指针底下不铺灰底。这一套里「指针在这张卡上」是卡片外面那圈胶片格整圈变强调色说的，格子再自己
        // 铺一层圆角灰影就是两句话说同一件事 —— 而且那层灰影是圆角的，压在方框四角的外面，一面墙扫过去跟着
        // 指针走的是一块灰影而不是那张卡。覆盖写在本页资源里的两个键上（见 LibraryPage.xaml 顶上那段），而
        // 那两个键是模板从自己里头往外查的：查不到就还是灰底，截图看不出来，闸门也全绿。所以这一条量的是真
        // 格子在三个状态下各画什么。
        var halo = library.Halo;

        check("卡片格子不铺灰底", halo.Found && Blank(halo.Over) && Blank(halo.Pressed),
            $"静止 {halo.Still}、指针 {halo.Over}、按下 {halo.Pressed}");

        static bool Blank(string paint) => paint == "不画" || paint.StartsWith("#00", StringComparison.Ordinal);

        // Emby Theater's own library toolbar: a view shape and, on a name-ordered grid with rows to
        // spare, the letter jump bar. The bar's rule is the view model's (名称升序且总数 > 30)；what is
        // checked here is that the rule and the visibility the page actually drew agree, which is the
        // half a markup binding could get wrong on its own.
        //
        // 2026-12-10 用户令「这个侧边筛选栏不要压在封面上，给它留空位」：栏照网页端浮在右缘、滚动条留在
        // 最右边，网格在右边多让出栏那一条（见 LibraryPage.ApplyAlphaResize）。所以这里同时量活的坐标 ——
        // 最靠右那张封面要停在栏的左沿之前。只比可见性证明不了这件事：栏照样能显示，而网格仍旧铺到它
        // 底下。栏没显示（或窗口太矮、栏自己整条收着）时这一半不适用。
        //
        // 同日先令「把两边的空隙弄成一样的」，随即改令「太宽了，改回去」；2026-12-24 用户令「选择栏两边太宽了，
        // 特别是右边宽过头了，改成两边空位对齐」：两侧同为 10 DIP，网格取整尾差再由栏杆平移平分，所以这里
        // 同时核「没压到封面」与「左右两条空档相等（量坐标的取整余量 ≤ 1 DIP）」，实际读数照样打进报告。
        // The page's rule is the server's total (> 30), not the 30-card block it has loaded so far.
        var alphaWanted = library.NameSort && !library.Descending && library.Total > 30;
        var clearance = library.AlphaClearance;
        var laneOk = !clearance.Applicable
            || (clearance.Clearance >= -0.5 && Math.Abs(clearance.LeftGap - clearance.RightGap) <= 1);
        var laneText = clearance.Applicable
            ? $"栏两侧空档 {clearance.LeftGap:0.#} / {clearance.RightGap:0.#}（{library.AlphaLanding}）"
            : "栏没画出来，横向余量不适用";
        check("媒体库视图与字母条", library.AlphaShown == alphaWanted && laneOk,
            $"视图「{library.View}」、字母条{(library.AlphaShown ? "显示" : "收起")}"
                + $"（名称序 已加载 {library.Cards} 张、总数 {library.Total} → 应{(alphaWanted ? "显示" : "收起")}）；{laneText}");

        // 需求 4, informational and the reason this line exists: 徽标/横幅图/艺术图 are drawn by this build
        // now, and nothing but a count off the real catalogue says whether they will ever be seen. Counted
        // over everything this page has loaded, not the handful the viewport realised. A 横幅图 column of 0
        // across a whole library is what would say a 横幅 view is not worth building.
        report.AppendLine($"[信息] 媒体库图片存量 — {library.Artwork}");
    }

    /// <summary>
    /// The sign-in card, read whichever face is in front. <c>Prepare</c> runs on every launch — the shell
    /// attaches the card before it knows whether the saved token still works — so what it filled in from
    /// settings and the vault is here to read even on a machine that signed straight in and never showed
    /// the card at all.
    /// </summary>
    private static void ReportSignIn(StringBuilder report, Action<string, bool, string> check, ShellPage shell)
    {
        var card = shell.SignInRoot;
        var model = card.ViewModel;

        // The card's own lists are bound; this one is not, and cannot be. Nothing else would notice a
        // flyout that stayed empty because the collection it is rebuilt from stopped being watched.
        check("登录卡片已填写", card.SavedMenuCount == model.SavedServers.Count,
            $"已保存 {model.SavedServers.Count} 台服务器（菜单 {card.SavedMenuCount} 项）、"
                + $"地址{(model.Address.Length > 0 ? "已填" : "为空")}、"
                + $"用户{(model.Username.Length > 0 ? $"「{model.Username}」" : "为空")}、"
                + $"记住密码={model.Remember}");

        report.AppendLine($"[信息] 登录卡片 — 当前 {model.Step}（忙={model.Busy}），"
            + (shell.SignInVisible ? "在前台" : "已让位给页面"));
    }

    /// <summary>
    /// 需求 6: the detail page the walk drilled into off the library's first row, read from the snapshot
    /// <see cref="ReadDetail"/> took.
    /// <para>
    /// This is the deepest page the walk reaches and the one with the most to get wrong. Everything on it
    /// is worked out from one item the page fetched itself — a series has to turn into its seasons, then
    /// one season's episodes, then the episode to play next — and four pickers, two card rows and one
    /// expander all hang off the result. None of that had ever been looked at outside a build.
    /// </para>
    /// <para>
    /// It opens with where the click went, because everything after it is worthless if a user cannot get
    /// here by clicking. That check is the one that was missing while a series opened as a grid of season
    /// folders: see <see cref="OpenFirstDetail"/>.
    /// </para>
    /// </summary>
    private static void ReportDetail(StringBuilder report, Action<string, bool, string> check)
    {
        if (_click is { } click)
            check("媒体库卡片点开", click.Landed == nameof(DetailPage),
                $"点「{click.Item}」→ {click.Landed ?? "没有页面"}"
                    + (click.Landed == nameof(DetailPage) ? "" : "（应当是详情页面，不是另一个网格）"));

        if (_detail is not { } detail)
        {
            report.AppendLine(_click is null
                ? "[信息] 详情页面 — 未打开（媒体库里没有可下钻的条目）"
                : "[信息] 详情页面 — 未打开（点开的卡片没有走到详情页面）");
            return;
        }

        check("详情页面", detail.Ready && detail.Title.Length > 0,
            $"「{detail.Title}」{detail.Type}，简介 {detail.Overview} 字");

        // The one thing on this page that no amount of looking at it would show. See ReadDetail.
        check("详情选择器", detail.Chosen,
            $"季 {detail.Seasons}、源 {detail.Sources}、音频 {detail.Audio}、字幕 {detail.Subtitles} 行 → {detail.Picked}");

        // Consistency rather than 「there is something to play」: a season with no episodes in it is the
        // server's business, and a page that says 播放 with nothing to play is ours. Both halves are the
        // page's own rules — no target means every picker was emptied, and a target means one file and its
        // tracks (自动 is always in that list, and 字幕 also carries 不使用字幕).
        var coherent = detail.Target is null
            ? detail.Sources == 0 && detail.Audio == 0 && detail.Subtitles == 0
            : detail.Play.Length > 0
                && detail.Sources >= 1
                && detail.Audio >= 1
                && detail.Subtitles >= 2;

        check("详情播放目标", coherent,
            detail.Target is null
                ? $"无可播放目标（{detail.Type}），四个选择器都是空的"
                : $"「{detail.Target}」（{EmbyItemType.ToChinese(detail.TargetType)}）·「{detail.Play}」");

        // 媒体信息 describes a file, so it is filled on the page of a file and empty everywhere else —
        // except 剧页, which since 2026-11-02 carries a table describing the episode 播放 resolved to
        // (and since 2026-11-03 the earliest-aired unwatched episode across the whole show). The panel's
        // visibility is nothing but 「are there rows」, so this one claim covers both halves.
        var filePage = EmbyItemType.IsPlayable(detail.Type) || detail.Type == EmbyItemType.Series;

        check("详情媒体信息", filePage ? detail.Info > 0 : detail.Info == 0,
            filePage
                ? $"{detail.Type} 页，{detail.Info} 行"
                : $"{detail.Type} 页，没有这一块（{detail.Info} 行）");

        // Bound and realised for both, and 「realised」 is why the stage takes two ticks: see ScrollDetail.
        // A row the item genuinely has nothing for is not counted against the page. 单集 is a list on a 季 page
        // and a strip everywhere else, 演职人员 always a strip, so 「已渲染」 means whichever shape ran — and
        // for either only what the viewport covers is ever built, so any non-zero count is the claim.
        var drawnEpisodes = detail.DrawnRows + detail.DrawnCards;
        var rows = 0;
        var drawn = 0;
        if (detail.Episodes > 0) { rows++; if (drawnEpisodes > 0) drawn++; }
        if (detail.Cast > 0) { rows++; if (detail.DrawnCast > 0) drawn++; }

        check("详情单集与演职人员", drawn == rows,
            $"单集 {detail.Episodes} 行（已渲染 {drawnEpisodes}）、"
                + $"演职人员 {detail.Cast} 张（已渲染 {detail.DrawnCast}）");

        // 「只有季页的集使用竖置列表，另外两个页面使用横向翻页」. 电影/剧/季/集 share one DetailPage, so the
        // shape is not a statement in markup — it is derived from this page's own type (ItemDetail.EpisodesAsList),
        // and this is where that derivation is checked against what really drew. The wrong shape is not an
        // empty page, it is a full one of the other kind, so the assertion is that the shape not wanted drew
        // nothing at all; whether the wanted one drew is 详情单集与演职人员's question, just above.
        var wantsList = ItemDetail.EpisodesAsList(detail.Type);
        check("详情单集形状", wantsList ? detail.DrawnCards == 0 : detail.DrawnRows == 0,
            $"{detail.Type} 页要{(wantsList ? "竖置列表" : "横向翻页带")}，"
                + $"实渲染 {detail.DrawnRows} 行 / {detail.DrawnCards} 张卡");

        // The same claim on the page of a file, which is the other half of what was reported — and a claim
        // only that page can make: everything above was snapshotted on the show's page, before the walk
        // clicked into an episode. A 电影 page has no 单集 at all, so a model with no rows is reported rather
        // than failed. When the model does have rows, drawing none is a real failure — it is exactly the
        // async-visibility regression this page used to hide as 「没有单集可数」.
        if (_fileEpisodesDrawn is { Models: > 0 } file)
        {
            var fileList = ItemDetail.EpisodesAsList(file.Type);
            check("详情单集形状（文件页）",
                file.Rows + file.Cards > 0 && (fileList ? file.Cards == 0 : file.Rows == 0),
                $"{file.Type} 页要{(fileList ? "竖置列表" : "横向翻页带")}，"
                    + $"模型 {file.Models} 集、实渲染 {file.Rows} 行 / {file.Cards} 张卡");

            check("集页首屏（文件页）", file.Type != EmbyItemType.Episode || file.ScreenOk,
                file.Type == EmbyItemType.Episode ? file.Screen : $"{file.Type} 页没有集页首屏，不适用");
        }
        else if (_fileEpisodesDrawn is { } empty)
        {
            // No episodes to draw on this page: there is no shape to judge, so say so instead of red.
            check("详情单集形状（文件页）", true, $"{empty.Type} 页模型没有同季单集，不适用");
            check("集页首屏（文件页）", true, $"{empty.Type} 页没有集页首屏，不适用");
        }
        else
        {
            report.AppendLine("[信息] 详情单集形状（文件页）— 这次没走到文件页");
        }

        // 从播放回来那一趟 —— 「点击开始播放后点击左上方的返回，集列表会跑到下方去」。走的是真的那三步（外壳收起、
        // 照当前页面刷新一遍数据、外壳回来），一个字节都不放，见 ShellSelfCheck.ReturnFromPlayer。两条都判：那一带集
        // 还在规矩说的那一层上、这一趟回来没有把页面自己滚下去。
        if (_fileReturn is { } back)
        {
            // The reported defect is the episode band moving on an episode page; a movie page has no band
            // to move, so the return trip is judged only for what a movie page can show.
            check("播放回来那一页", back.Type == EmbyItemType.Movie || back.Ok,
                back.Type == EmbyItemType.Movie ? $"{back.Type} 页没有集带，不适用；{back.Detail}" : back.Detail);
        }
        else report.AppendLine("[信息] 播放回来那一页 — 这次没走到文件页");

        // Informational: what the server actually had to say about this item. 年份区间 and 制作方 are
        // Fields-gated (see EmbyFields.Detail), so an empty middle segment here is the first place a
        // dropped field name would show — but a library whose metadata is thin is not a defect.
        report.AppendLine($"[信息] 详情元数据 — 「{detail.Facts}」");

        // 需求 4，一路改到「统一改为在剧名上方显示徽标」：这一条要的是两句话 —— 片名那一行永远在（没有名字的
        // 头图和「图没到」在截图里长得一模一样）、徽标落在片名的正上方（左沿还得跟它对齐），而且不许顶出带子、
        // 压到海报。右上角那张艺术图 2026-09-12 整个退场（「去掉剧页面、电影页面右上角的艺术图」），这一条跟着
        // 少一句。服务器给不出徽标的条目占大多数，那一次那一格空着成立。几何在 DetailPage.PlateShape 里读，
        // 「该有哪一张」是 ItemArtwork.Plate 给的答案。
        var artwork = detail.Artwork;

        check("详情徽标与艺术图", artwork.Text && artwork.Plate.Placed,
            $"片名{(artwork.Text ? "在" : "没画")}；{Say("徽标", artwork.Plate)}");

        // 「海报下方会被裁切，要能看到完整的海报」：那一格原来写死 210×300（0.7:1）、图按 UniformToFill 铺满它，
        // 而服务器上的海报是 2:3，于是上下各裁掉七八像素 —— 海报底下那一条往往正是片名和演员表。现在那一格按
        // 图自己的形状收窄（DetailHero.StillBox），这一条读的就是「这一格和这张图同形、而且拉伸方式没有再改回会
        // 裁的那一种」。几何在 DetailPage.StillShape 里读。
        check("详情海报不裁切", detail.StillShapeOk, $"{detail.Type} 页，{detail.StillShape}");

        // 单元 5：头图上那三行字真解析到的字体和字号，见 DetailPage.HeroType。和 轮播版式 成对 —— 全屏最大的
        // 两块字各在一份标记里，样式漏一个 Setter 就是「更大的正文字」，屏上看得见、截图里看不出。
        check("头图版式", detail.HeroTypeOk, detail.HeroType);

        // 「让背景图填满页面，别只显示一个框」：背景那一层通到工作区的两条边、铺到窗口的上下沿；头上那一格按
        // 内容分两档（DetailHero），不再跟着视口走 —— 跟着视口走的那一版在大窗口上留出一屏没有字的画面，就是
        // 「图一页面怎么改的一大片空白」。截图里一眼的事，读数里一句也看不出来。几何在 DetailPage.HeroFill 里读。
        //
        // 后半句是「固定在背景中，而不是往下翻页就消失了，而且要跟主页一样，占满标题栏」：那一层不在滚动区里，
        // 它按窗口坐标报自己的上下沿，上沿贴 0（顶到窗口顶边，也就是压在标题栏和面包屑那行的底下）、下沿到窗口
        // 底边。这一条白拿的 —— 走到这里之前 ScrollDetail 已经把页面拖到了最底，所以「滚到底了它还在原处」就是
        // 那个 0 本身；量到的不是 0，那就是它跟着滚走了。
        check("头图铺满", detail.HeroFillOk, detail.HeroFill);

        // 「滑到下面不用显示背景了，五颜六色的太丑了」：背景那一层是固定的、铺满整窗的（上一条读的就是这件事），
        // 所以往下滚看不见它全靠正文那张纸遮。这一条读纸的四条边：左右到页面的两沿、下沿到窗口的下沿、底色不透光。
        // 最容易漏的是底下那条 —— 纸只有内容那么高，一部没有单集、相似又寥寥的电影填不满一屏，缺的那一段就漏出
        // 图来，所以纸有个跟着视口走的下限（DetailViewModel.BodyMinHeight）。上一版正文是几块浮在图上的玻璃，
        // 四周故意留 28 的缝，这一条在那一版上三条都不过。几何在 DetailPage.BodySeal 里读，同样是滚到底之后读的。
        check("正文盖住背景", detail.BodySealOk, detail.BodySeal);

        // 「媒体源／音频／字幕」那三个下拉有没有被窗口右沿切掉。它们的宽度按各自最长那条轨道名撑，所以「一行装
        // 得下」跟这台服务器上的轨道叫什么名字、跟窗口有多宽都有关 —— 原来那个横排 StackPanel 装不下的时候既不
        // 换行也不收窄，只把最右边那个切在窗口边上，而这台机器的副屏是竖屏、浏览区锁了 16:9，窗口就只有一千零
        // 几十像素宽，屏上真的缺了一块。现在里面那一层是 WrapRow，装不下换行；这一条读换完之后没人出界，读数里
        // 那句「摆成几行」就是「这一次窄没窄」的证据。几何在 DetailPage.PickerFit 里读。
        //
        // 这一份是这一页（剧集那一层）的读数。剧页现在也摆这一行了（用户 09-02：「给剧页面加上音频字幕等等的
        // 选择项」）—— 它说的是播放键指着的那一集，所以这一条在剧页上钉的是「有落点才画、而且没人被右沿切掉」。
        // 文件页那一份读数在下面「文件页文件选项」那一条上，见 _filePickers。
        check("文件选项没出界", detail.PickerFitOk, detail.PickerFit);

        // 同一行上第二件要钉住的事：这三颗下拉的浮层开在同一棵树里没有。浮层开在自己那个窗口里时，调色板给它的
        // 那支应用内亚克力采不到底下这一页，退回 FallbackColor —— 屏上是一块实心色（用户 2026-09-27：「把音频和
        // 字幕的选择栏改成亚克力背景」，那之前两轮调浓淡都没用，因为根子不在浓淡）。这一条读 DPI/浓淡之外的
        // 那一半：属性在不在。照片那半边在 work/ 里那次截图里，见 PROGRESS。几何在 DetailPage.PickerGlass 里读。
        check("详情页下拉浮层在树内", detail.PickerGlassOk, detail.PickerGlass);

        // 页尾那张横幅 —— 「在电影页面 剧页面 集页面的底部添加横幅」。判的是落点和两个「该空」（季页不摆、名牌
        // 已经用了这张横幅的条目不摆）：同一张图在一页上出现两次，屏上单看每一处都挺好，只有一起看才看出重了。
        // 几何在 DetailPage.FooterRead 里读，也是滚到底之后读的 —— 那张图就在最底下。
        check("页尾横幅", detail.FooterOk, detail.Footer);

        // 「往下拉之后标题颜色要渐变，变的和下方背景一样」：剧照和它顶上那层罩子钉在窗口上，而带子底下那道渐深的
        // 罩子跟着内容滚，于是滚到一半时视口上沿那一行就是一道横线 —— 线上面只有剧照，线下面多了那么浓的罩子，
        // 就是「一往下拉颜色就不一样了」。修法是把那一行的浓度洗到标题栏那一条上去（DetailPage.PaintWash，浓度
        // 见 DetailHero.TopWash），洗的颜色取正文那张纸自己的，所以拉到底整条就是纸的颜色。
        //
        // 这一条读三样：那一条盖住了标题栏让出来的那一格，画刷上每个停点的颜色和浓度都对得上算出来的那一份，以及
        // 屏上那道罩子的停点和 Core 那张表是同一组数。截图上这三样都只差一两级灰，而缝正是从那一两级里长出来的。
        check("标题条洗到正文色", detail.WashOk, detail.Wash);

        // Informational: both come off the network, and a server that has no backdrop for this item is a
        // working server. The page's own rule is that the element is hidden unless the bitmap arrived,
        // which is what makes 「没有」 safe rather than a black rectangle.
        report.AppendLine($"[信息] 详情图片 — 头图{(detail.Hero ? "已解码" : "没有")}，剧照{(detail.Still ? "已解码" : "没有")}"
            + $"；{artwork.Hero}");

        // 需求 4, informational: the five artworks this one item has on the server. 头图、片名头上那一枚和右上角
        // 那一张能画出来的东西都是这一行的子集，所以上面那两句「没画」得对着这一行读 —— 「这一条服务器上没有徽标」
        // 和「徽标没画出来」在屏上长得一模一样，而只有后一种是这份代码的错。
        report.AppendLine($"[信息] 详情图片种类 — {artwork.Kinds}");

        // 需求 4, informational and the half of it code alone could not settle: on the page of an episode the
        // 徽标 is the show's, sent under a different item's id, and whether this server fills that pair at all
        // is a question only its own answer settles. 「剧集的徽标」 here is that answer.
        report.AppendLine(_fileArtwork is { } shown
            ? $"[信息] 文件页徽标与艺术图 — {shown.Type} 页，{Say("徽标", shown.Artwork.Plate)}"
                + $"；这一条有 {shown.Artwork.Kinds}"
            : "[信息] 文件页徽标与艺术图 — 这次没走到文件页");

        // 「集页面要用这个剧的背景图或缩略图」：单集自己那张图是海报，而单集的海报就是从视频里截的一帧 —— 铺到整页
        // 那么大，头上那张图就跟「更多单集」里它自己那张卡片是同一张。剧集那一层的背景图（发不发只有真账号答得出，
        // 上一行读数里的 剧集背景图／剧集缩略图 就是那个答案）本来就是画给「铺在背后」用的，所以集页和季页先要它。
        //
        // 判据在 ItemArtwork.Hero 那一串的头一个上，而不是在解出来的位图上：解不出来是网络的事，取谁的图是规则的事。
        // 服务器一张剧集宽幅图都没发的那一次这句话空着成立 —— 那时候退回这一集自己的画面才是对的。
        if (_fileArtwork is { } band)
            check("文件页头图取谁的图", band.Artwork.HeroOk,
                $"{band.Type} 页，{band.Artwork.Hero}；{(_fileHero ? "已解码" : "还没解出来")}");
        else report.AppendLine("[信息] 文件页头图 — 这次没走到文件页");

        // 同一条规矩在文件页上的那一半。这一页值得单独钉一遍，因为四种页面里它的带子最矮（高按里面那一叠字键实测
        // 给，见 DetailHero.EpisodeHeight），而徽标的高上限是写死的 —— 「顶出了带子」真有机会发生的就是这一页。
        if (_fileArtwork is { } fileMark)
            check("文件页徽标与艺术图落点",
                fileMark.Artwork.Text && fileMark.Artwork.Plate.Placed,
                $"{fileMark.Type} 页，{Say("徽标", fileMark.Artwork.Plate)}");

        // 上面那一条的正主：只有文件页上「媒体源」才有得挑，所以只有这一页会把三个下拉一齐摆出来，也只有这一页
        // 会在窄窗口下真的排不下。读的那一拍是 ShowInfo —— 页面往下滚去看媒体信息表格之前的最后一拍，那之后这
        // 一行就出了视口、量出来的是滚过之后的坐标。读数里「摆成 2 行」就是换行真的接住了；换回横排会直接红。
        if (_filePickers is { } picks)
            check("文件页文件选项", picks.Ok, $"{picks.Type} 页，{picks.Detail}");
        else report.AppendLine("[信息] 文件页文件选项 — 这次没走到文件页");

        // 「点击剧名之后应该进[入]剧页面而不是季页面」：集页上那行大字写的是剧名，落点就得是那部剧。落成季的那一版
        // 屏上一模一样，截图也看不出来 —— 分别只在悬停提示那一句和按下去开的那一页里。
        if (_fileTitleLink is { } titleLink)
            check("集页剧名落点", titleLink.Ok, titleLink.Detail);
        else report.AppendLine("[信息] 集页剧名落点 — 这次没走到文件页");

        // 那一行类型点不点得动。搭空了屏上就是一行看着一模一样的字，点下去什么都不发生 —— 别的读数一个都不响。
        if (_detailGenres is { } genres) check("详情类型可点", genres.Ok, genres.Detail);

        // 「服务端给什么评分就用什么」（2026-10-16 起，设置里那一档「评分来源」已删）。判的是本应用自己的规矩
        // （规矩说该画什么、屏上就得画什么；服务器没给分就整块收起来）；服务器那一头给了什么字段只报不判 —— 有没有
        // 影评指数是那台机器上装了哪些插件的事，而那一句正是这一关最值得读的：从此每次自检都自己答一遍。
        if (_detailScore is { } score) check("详情评分来源", score.Ok, score.Detail);
        else report.AppendLine("[信息] 详情类型可点 — 这次没走到详情页");

        // 「点封面进详情页要空等一趟服务器往返」：第一屏是拿点进来那张卡片画的，而完整条目回来之后那四张图不许被
        // 重取一遍。两件屏上都看不见 —— 截图只能拍到已经载完的那一页，而白重取一遍是一百毫秒的闪。
        if (_detailPreview is { } preview) check("详情页先用卡片画一屏", preview.Ok, preview.Detail);
        else report.AppendLine("[信息] 详情页先用卡片画一屏 — 这次没走到详情页");
    }

    /// <summary>
    /// 媒体信息 on the page of a file, one page further in than the rest of <see cref="ReportDetail"/>.
    /// <para>
    /// The one thing on that page no build ever exercises: the table is an <c>ItemsRepeater</c> with a
    /// three-column row template, below the fold, on a page the walk only reaches by clicking an episode
    /// card. A wrong resource key in that template throws when a row is realised and not before, and a
    /// dropped <c>x:Bind</c> draws an empty column that a row count would call a success.
    /// </para>
    /// </summary>
    private static void ReportInfo(StringBuilder report, Action<string, bool, string> check)
    {
        if (_info is not { } info)
        {
            report.AppendLine("[信息] 媒体信息表格 — 未读到（走查没有走到某个文件自己的页面）");
            return;
        }

        // 两件事只有在彼此都在时才有意义：视图模型建出来的每一行都真的画了，而且第一行画出了它的标签
        // ——「文 件：」是整张表对齐的那一列，没画出来的行和画空的行在计数上一模一样。这张表 2026-10-31
        // 起不再折叠，所以没有「展开没有」这一项可读。
        check("媒体信息表格",
            info.Rows > 0 && info.Drawn == info.Rows && info.First.Contains('：'),
            $"{info.Type}「{info.Title}」{info.Rows} 行（已渲染 {info.Drawn}），首行「{info.First}」");

        // Informational: which rows this file's own metadata filled. A server that sends no HDR fields for
        // an SDR file is a working server, and the row is simply not there.
        report.AppendLine($"[信息] 媒体信息行 — {info.Labels}");

        // 表下面那一行（2026-10-31：卡片标题改「其他信息」，媒体信息在下划一条线，再放类型/工作室/
        // 数据库链接/上次播放）。模型里每段带地址的值都得在屏上有一段 Hyperlink —— 这一行也是代码搭的，
        // 搭空了屏上只是一行看着正常的字。服务器什么也没给时那一行本该整行收起。
        check("其他信息",
            info.OtherFacts == 0
                ? !info.OtherDrawn
                : info.OtherDrawn && info.OtherLinks == info.OtherWantedLinks && info.OtherText.Contains('：'),
            info.OtherFacts == 0
                ? $"这一页没有其他信息（那一行{(info.OtherDrawn ? "没收起" : "收着")}）"
                : $"{info.OtherFacts} 组、可点 {info.OtherLinks}／{info.OtherWantedLinks}：「{info.OtherText}」");
    }

    /// <summary>
    /// 跨季下一集 and 详情页季切换, from the probe run just before this report. Both halves report rather than
    /// fail when this server has nothing to ask them with: see <see cref="ProbeSeasonsAsync"/>.
    /// </summary>
    private static void ReportSeasons(StringBuilder report, Action<string, bool, string> check)
    {
        if (_seasons is not { } seasons)
        {
            report.AppendLine("[信息] 跨季相邻单集 — 探针未运行");
            return;
        }

        if (seasons.Skipped is { } reason)
        {
            report.AppendLine($"[信息] 跨季相邻单集 — 跳过（{reason}）");
            return;
        }

        check("跨季相邻单集", seasons.CrossOk, seasons.Cross);

        if (seasons.PickerOk is { } ok) check("详情页季切换", ok, seasons.Picker);
        else report.AppendLine($"[信息] 详情页季切换 — 跳过（{seasons.Picker}）");
    }
}
