using System.Text;
using Microsoft.UI.Xaml.Controls;
using Momoka.Configuration;
using Momoka.Diagnostics;
using Momoka.Playback;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Momoka.Shell.Windowing;
using Momoka.Updates;

namespace Momoka.Shell;

/// <summary>
/// 一页一关，后半：服务器、诊断、设置那几张卡、嵌进设置里的 Emby 控制台、播放器。
/// <para>
/// 拆成几个文件的缘由见主文件 <see cref="ShellSelfCheck"/> 的类注释。
/// </para>
/// </summary>
internal static partial class ShellSelfCheck
{
    /// <summary>
    /// 需求 3: the servers page, read from the snapshot <see cref="ReadServers"/> took, because the walk
    /// has since moved on to the diagnostics page.
    /// <para>
    /// Both counts are here for a reason. The bound one says the view model built its rows; the realised
    /// one says XAML managed to draw them, and only the second would have caught the 「当前」 badge that
    /// was an <c>InfoBadge</c> given a word where it wanted a number. A card template is markup no build
    /// ever runs.
    /// </para>
    /// </summary>
    private static void ReportServers(ShellPage shell, StringBuilder report, Action<string, bool, string> check)
    {
        if (_servers is not { } servers)
        {
            report.AppendLine($"[信息] 服务器页面 — 未打开（当前 {shell.CurrentTag ?? "无"}）");
            return;
        }

        // At least one server: the account this session signed in with came from the settings file, so a
        // signed-in shell that shows none of them has lost the rows somewhere between the two.
        check("服务器页面", servers.Ready && servers.Bound > 0 && servers.Drawn == servers.Bound,
            $"{servers.Bound} 台服务器（已渲染 {servers.Drawn}）、{servers.BoundAccounts} 个账号（已渲染 {servers.DrawnAccounts}）");
    }

    /// <summary>
    /// The diagnostics page, read from the snapshot <see cref="ReadDiagnostics"/> took, because the walk has
    /// since moved on to the settings page.
    /// <para>
    /// Bound and realised again, and for the harder case: the log list virtualises, so the two are not
    /// meant to match — what the realised count proves is that the row template ran at all. It is the only
    /// check here that could have caught a bad brush key or a mistyped literal inside that template, which
    /// is the failure this whole walk exists to find.
    /// </para>
    /// </summary>
    private static void ReportDiagnostics(ShellPage shell, StringBuilder report, Action<string, bool, string> check)
    {
        if (_diagnostics is not { } diagnostics)
        {
            report.AppendLine($"[信息] 诊断页面 — 未打开（当前 {shell.CurrentTag ?? "无"}）");
            return;
        }

        // Rows at all: this shell has been logging since Program started, so an empty log view means the
        // ring buffer never reached the page. 「全部」 plus one per category, hence at least two.
        check("诊断页面", diagnostics.Ready && diagnostics.Rows > 0 && diagnostics.Categories > 1,
            $"{diagnostics.Rows} 行日志（已渲染 {diagnostics.Drawn}）、{diagnostics.Categories} 个类别（含「全部」）");

        check("日志行模板", diagnostics.Drawn > 0,
            diagnostics.Drawn > 0 ? $"已实现 {diagnostics.Drawn} 行" : "一行都没画出来");

        // Informational: 实时跟随 defaults on, and nothing in the walk turns it off.
        report.AppendLine($"[信息] 日志实时跟随 — {(diagnostics.Following ? "开" : "关")}");

        // Informational either way: a self-check run has played nothing, so 「尚未播放」 is the expected
        // answer. It is here so that a --play run's report says what mpv was actually handed.
        report.AppendLine($"[信息] 播放参数 — {diagnostics.Launch}");
    }

    /// <summary>
    /// 「通知」那一页，读走查里 <see cref="VisitNotifications"/> 落下的快照 —— 之后那几拍已经走到控制台和卡片，
    /// 页面不再是它。2026-09-25 通知从卡片改成内嵌页时加的。
    /// <para>
    /// 条目数不设下限（一台一条通知都没配过的服务器上空页就是对的答案），但「建了行」和「画出行」必须相等 ——
    /// 那是模板出事时唯一会响的铃，跟服务器页两个数一个道理。CanConfirm 单独一档：这页的删除靠确认框，
    /// 绳子忘了接就是按钮按下去没声没息。
    /// </para>
    /// </summary>
    private static void ReportNotifications(StringBuilder report, Action<string, bool, string> check)
    {
        if (_notifications is not { } notifications)
        {
            // 通知只有 Emby 有；Jellyfin 与飞牛／Plex 没有这一页。把同样四个检查名写成跳过，
            // 基线据此同时容纳两家的报告，而不是把「没有这一页」说成通过，也不是让自检永远等它。
            report.AppendLine("[跳过] 通知页面 — 当前服务器没有通知管理页");
            report.AppendLine("[跳过] 通知确认框 — 当前服务器没有通知管理页");
            report.AppendLine("[跳过] 通知接管那一格 — 当前服务器没有通知管理页");
            report.AppendLine("[跳过] 通知接管的说明跟着那一开关走 — 当前服务器没有通知管理页");
            report.AppendLine("[跳过] Emby 实时库通知那一格 — 当前服务器没有通知管理页");
            report.AppendLine("[跳过] Emby 实时库通知的说明跟着那一开关走 — 当前服务器没有通知管理页");
            return;
        }

        var (ready, bound, drawn, canConfirm, stopReport, noteHidden, noteFollows,
            embyRealtime, embyRealtimeVisible, embyRealtimeNoteFollows) = notifications;
        check("通知页面", ready && drawn == bound,
            ready ? $"{bound} 条通知（已渲染 {drawn}）" : "页面没装载完（服务器读取没回来）");
        check("通知确认框", canConfirm, canConfirm ? "删除前问得出话" : "确认框没接上 —— 删除会一声不吭");
        // 2026-09-29 那一格（界面名「通知接管」，2026-09-30 用户令改名）：进度够到标记已看阈值就补报一趟播放停止。
        // 它是这一页唯一的本地设置，绳子断了屏上照样画得出来 —— 拨一下、开关跟着动、重启回到旧值，没有报错也没有
        // 信号，所以量的是「屏上显示的就是设置文档里存着的」。
        check("通知接管那一格", stopReport,
            stopReport
                ? "屏上那个开关就是设置文档里的值"
                : "屏上的值与设置文档对不上 —— 这一格存不下去，或者压根没接上");
        // 2026-09-30 用户报「我不是开启了 隐藏功能下方说明 为什么下面的说明不隐藏？」：那张卡片是手写的，
        // 不经过设置行的模板，那条开关得自己接一次 —— 当时没接，拨了没反应、没有报错也没有信号。判据落在
        // 「屏上那行说明真的收起来了」上。
        check("通知接管的说明跟着那一开关走", noteFollows,
            noteFollows
                ? (noteHidden ? "「隐藏功能下方说明」开着，卡片上那行说明收起来了" : "那一开关关着，说明照常在")
                : (noteHidden
                    ? "「隐藏功能下方说明」开着，说明还挂在卡片上 —— 这张手写卡片没接那条开关"
                    : "那一开关关着，说明却不在"));
        check("Emby 实时库通知那一格", embyRealtime && embyRealtimeVisible,
            embyRealtime && embyRealtimeVisible
                ? "已连接 Emby 服务器，卡片显示且屏上开关就是设置文档里的值"
                : $"Emby 实时库通知卡片与设置不一致或未在 Emby 下显示（绑定={embyRealtime}，可见={embyRealtimeVisible}）");
        check("Emby 实时库通知的说明跟着那一开关走", embyRealtimeNoteFollows,
            embyRealtimeNoteFollows
                ? (noteHidden ? "「隐藏功能下方说明」开着，卡片上那行说明收起来了" : "那一开关关着，说明照常在")
                : "Emby 实时库通知的说明没有跟着「隐藏功能下方说明」走");
    }

    /// <summary>
    /// The settings page, which is where the walk now ends, so the page itself is read live and only the
    /// per-card counts come from the walk.
    /// <para>
    /// Bound and realised for the third time, and for the case that needed it most. This page is around sixty
    /// rows of a handful of shapes picked at runtime by a <c>DataTemplateSelector</c>, and nothing about that is
    /// checked by a build: a row shape the selector has no case for, a resource key one of the templates asks
    /// for that does not resolve, or a literal of the wrong type in one of them all come out as a row that is
    /// simply not on screen. Counting containers off the tree is what turns any of those into a failure.
    /// </para>
    /// <para>
    /// Unlike the log list nothing here virtualises, so the counts are expected to match exactly — but only
    /// against the cards the walk opened, since a collapsed card never builds its rows. Hence the walk, and
    /// hence the running total: by the last card every row on the page should be on the tree.
    /// </para>
    /// </summary>
    private static void ReportSettings(
        ShellPage shell,
        Momoka.Emby.EmbyImageStore images,
        Momoka.Playback.AudioDeviceCatalogue audioDevices,
        Momoka.Shell.Platform.IStartupRegistration startup,
        StringBuilder report,
        Action<string, bool, string> check)
    {
        if (shell.SettingsRoot is not { } page)
        {
            report.AppendLine($"[信息] 设置页面 — 未打开（当前 {shell.CurrentTag ?? "无"}）");
            return;
        }

        // 「新增可在设置中调整图片缓存大小的功能」. Asserted here rather than beside the servers page's own cache
        // line, because what can go wrong is the rope between the two windows: the settings page writes the
        // number into the document and shouts (ShellPrefs), and App hands it to the store. Break that and every
        // reading stays green — the box shows the new number, the file holds it, and the cache goes on trimming
        // to the old one. Nothing on screen says which budget is in force.
        if (page.ViewModel.MeasureImageBudget(images) is { } budget)
            check("图片缓存上限改完当场生效", budget.Ok, budget.Detail);

        // 图片缓存 2026-10-20 搬进「关于」：读数真的数过、不是还停在「正在统计…」。
        var cache = page.ViewModel.ImageCacheSummary;
        check("图片缓存读数（关于）", !cache.Contains("正在", StringComparison.Ordinal), cache);

        var (sections, rows, category, _) = page.Summary;

        // The left-hand list and the cards, against each other. Both are written out by hand and in different
        // places, so a category with no card is an entry that shows an empty pane and a card with no category
        // is a card no one can reach. 服务器, 诊断, 通知 and the server management pages are deliberately not
        // cards — they are pages hosted in the same column (需求 2) — so they join the cards on that side.
        // （飞牛影视那四张内嵌页 2026-10-16 退役、2026-10-19 接回；现在连帐号两页一起在内嵌名单里。）
        // （「恢复默认」曾是名单末尾的第四项，2026-09-24 搬进了「关于」卡，不再在这份名单里，见下方那一关。）
        var expected = page.Cards
            .Select(card => card.Category)
            // 飞牛「外观」是「界面」卡的第二个入口，不新增卡片，所以分组表里比卡片多这一项。
            .Concat(page.ViewModel.CardAliases)
            .Concat(page.ViewModel.AvailableHostedCategories)
            .ToList();

        // 各产品管理页不同，且只对确认有权限的身份开放；不能拿所有产品的页面并集当当前导航。
        var hidden = page.ViewModel.ServerAdministrationHidden;

        var unreachable = expected
            .Except(page.Categories, StringComparer.Ordinal)
            .Concat(page.Categories.Except(expected, StringComparer.Ordinal))
            .ToList();

        check("设置页面", page.IsReady && rows > 0 && unreachable.Count == 0,
            unreachable.Count > 0
                ? $"分类与卡片对不上：{string.Join('、', unreachable)}"
                : $"{sections} 张卡片 + {page.ViewModel.AvailableHostedCategories.Count} 个内嵌页面、{rows} 行设置，当前「{category}」"
                    + (hidden ? "；服务器管理入口已隐藏" : ""));

        // Every category, not just the last: a card that drew nothing would otherwise be hidden by the ones
        // that drew before it, since the count is of the whole tree.
        var missing = _settings.Where(stop => stop.Drawn < stop.Expected).ToList();
        var walked = _settings.Count;

        var detail = walked != sections
            ? $"只走到 {walked} / {sections} 张卡片"
            : missing.Count > 0
                ? "少画了：" + string.Join('、', missing.Select(stop => $"{stop.Category} {stop.Drawn}/{stop.Expected}"))
                : $"{walked} 张卡片逐个打开，行容器累计 {_settings[^1].Drawn} 个";

        check("设置分类走查", walked == sections && missing.Count == 0, detail);

        // The end state of the walk, which is every card having been opened once: nothing virtualises here
        // and a collapsed card keeps what it built, so the tree should hold the page's every row.
        //
        // 2026-11-30：走查之后行数还会变一次。「MoviePilot」卡里「AniBT 下载」那一格（2026-11-29 加）的行
        // 照 MoviePilot 连上没有决定 —— 连上就有下载器与目录那几行，连不上整格收掉 —— 而那个答案要等网络
        // 回执，常常落在走查之后；收起来的卡不建行，树里自然对不上新总数（首次出现是「已渲染 296 / 299」）。
        // 所以：行数与走查时一致（常情）仍按严格相等查，模板少画一行照旧红；走查后又变过的，只要求
        // 「树里的容器不比走查证过的那份少」—— 少了才是真丢容器。
        var drawn = page.Realised;
        var rowsNow = page.Summary.Rows;
        var walkedRows = _settings.Count == 0 ? 0 : _settings[^1].Expected;
        var stable = rowsNow == walkedRows;
        check("设置行模板", stable ? drawn == rowsNow : drawn >= Math.Min(rowsNow, walkedRows),
            stable
                ? $"已渲染 {drawn} / {rowsNow} 个行容器"
                : $"已渲染 {drawn} 个行容器；走查时 {walkedRows} 行、此刻 {rowsNow} 行"
                    + "（MoviePilot 的「AniBT 下载」格按连接结果增减，不比走查证过的少即可）");

        foreach (var stop in _settings)
            report.AppendLine($"[信息] 设置卡片 — 「{stop.Category}」本卡 {stop.Rows} 行，累计已渲染 {stop.Drawn} / {stop.Expected}");

        // The 字幕 card's font picker: whether the machine's families really got into it, whether the search
        // box filters, and whether a search can lose the current value. The last one is the one worth a
        // check — the row's list is also where it shows what the setting is, so a filter that may hide the
        // selected family can leave the row looking unset, and the way out of that would be to pick another
        // font. Nothing here writes: this row only commits when a family is picked, and the probe picks none.
        var picker = page.MeasureFontPicker();
        check("字幕字体列表", picker is { Ok: true },
            picker is null ? "没有建出字体行" : picker.Detail);

        // 「点击选择字幕后要把下方的列表收起来」（2026-09-06）。收和展都是那行的两个状态翻来翻去，哪一边
        // 卡住了屏上都只是那一列名单的形状不对，别的读数一个都不会动 —— 所以这一关就地拨一遍（见
        // SettingFontRow.CollapseProbe），不点屏上那一行。
        var collapse = SettingFontRow.CollapseProbe();
        check("字体列表选完收得起", collapse.Ok, collapse.Detail);

        // 三行字幕颜色（文字/描边/底板）现在装的是任意 HTML 颜色代码。这一关问三件事：三行都在、每一行
        // 存的都是 #RRGGBB 或者「不设置」的空串、以及那一行选个颜色真的写一次盘（SettingColorRow.Probe
        // 在假行上拨）。写盘那根线断了的样子是：拾色器里色块跟着变、设置文件停在旧值上，屏上什么都说。
        // 2026-10-27 起字幕分类拆成三张卡（字幕 / 字幕外观 / 编码与画面，实时字幕翻译另有三张），
        // 这里要的是整个分类的行，不能再只拿第一张。
        var subtitleRows = page.ViewModel.Sections
            .Where(section => section.Category == "字幕")
            .SelectMany(section => section.Rows)
            .ToArray();
        var colorRows = subtitleRows.OfType<SettingColorRow>().ToList();
        var colorsValid = colorRows.Count == 3
            && colorRows.All(row => row.Color.Length == 0
                || Momoka.Infrastructure.HtmlColor.TryParse(row.Color, out _));
        var colorProbe = SettingColorRow.Probe();

        check("字幕颜色行装的是 HTML 颜色代码", colorsValid && colorProbe.Ok,
            $"{colorRows.Count} 行颜色（应当 3 行），存值 "
                + string.Join("、", colorRows.Select(row => $"<{row.Label}>={(row.Color.Length == 0 ? "不设置" : row.Color)}"))
                + $"；{colorProbe.Detail}");

        // 「参考图2新增字幕外观功能」（2026-09-06）：字幕卡顶上那条「字幕示例」。问两件事：屏上这一行
        // 真在画（行在、模型读得出示例文字和层数），以及「改设置 → 重画」这根线通不通 —— 在假行上拨一遍
        // （见 SettingSubtitlePreviewRow.Probe），因为这台机器注不进鼠标，而预览不跟着改的坏法恰恰是
        // 什么读数都不动的：外观怎么调，那条示例永远一个样子。
        var previewRow = subtitleRows.OfType<SettingSubtitlePreviewRow>().FirstOrDefault();
        var previewProbe = SettingSubtitlePreviewRow.Probe();
        var previewAlive = previewRow is not null
            && previewRow.Model.Text == SettingSubtitlePreviewRow.Sample
            && previewRow.Model.FontFamily.Length > 0;

        check("字幕示例预览跟着外观走", previewAlive && previewProbe.Ok,
            previewRow is null
                ? "字幕卡上没有预览那一行"
                : $"屏上那条画的是「{previewRow.Model.Text}」（{previewRow.Model.FontFamily}）；{previewProbe.Detail}");

        // 快捷键那几张卡（「参考上图在设置中新增快捷键功能」，2026-09-08）：问三件事 —— 分区卡真按十三个分区排出来、
        // 卡上真有那些可重绑的行（一条不多一条不少）、四行步长紧跟在各自的快捷键行下面；以及行本身那根「抓到键 →
        // 交回 VM」的线通不通（假行拨两下，SettingShortcutRow.Probe）。
        // 真正的判断（键归谁、冲不冲突）在 Core 的 ShortcutCatalog、单测钉着；派发那一头（每个动作都有处理器、默认键
        // 都拼得回来）由播放页的 ProbeShortcuts 另外一关盯。
        //
        // **该有几行是跟着设置走的**：弹幕那四条只在弹幕能画出来时才排出来（ShortcutCatalog.Available）。原先这里拿
        // 整张表 Actions 去比，2026-10-27 本机把弹幕关掉之后当场红成「59 行（应当 63 行）」—— 卡片是对的，判据错了。
        // 现在按同一份 Core 判据取期望值，并逐条核 Id：少一条别的、混进一条弹幕的都还是红。
        var shortcutSections = page.ViewModel.Sections.Where(section => section.Category == "快捷键").ToList();
        var shortcutRows = shortcutSections.SelectMany(section => section.Rows).ToList();
        var danmakuReady = page.ViewModel.DanmakuReady;
        var expectedShortcuts = ShortcutCatalog.Available(danmakuReady);
        var shortcutIds = shortcutRows.OfType<SettingShortcutRow>().Select(row => row.Id).ToHashSet(StringComparer.Ordinal);
        var expectedIds = expectedShortcuts.Select(action => action.Id).ToHashSet(StringComparer.Ordinal);
        var shortcutProbe = SettingShortcutRow.Probe();
        var seekSpans = new[] { ("seek-backward", "快退跨度（秒）"), ("seek-forward", "快进跨度（秒）"),
            ("seek-backward-long", "大步快退跨度（秒）"), ("seek-forward-long", "大步快进跨度（秒）") };
        var seekSpansOk = seekSpans.All(pair =>
        {
            var index = shortcutRows.FindIndex(row => row is SettingShortcutRow shortcut && shortcut.Id == pair.Item1);
            return index >= 0 && index + 1 < shortcutRows.Count
                && shortcutRows[index + 1] is SettingNumberRow span && span.Label == pair.Item2 && span.IsSubordinate;
        });
        // 2026-11-24 用户令：快退、快进各挂一行长按倍率——单击跳秒、按住半秒后按这个倍率走。
        var seekHoldRowsOk = new[] { ("seek-backward", "长按快退倍率"), ("seek-forward", "长按快进倍速") }
            .All(pair =>
            {
                var row = shortcutRows.FindIndex(row => row is SettingNumberRow number && number.Label == pair.Item2);
                var action = shortcutRows.FindIndex(row => row is SettingShortcutRow shortcut && shortcut.Id == pair.Item1);
                return row > 0 && row == action + 2
                    && shortcutRows[row] is SettingNumberRow { IsSubordinate: true } hold
                    && hold.Minimum == PlaybackSettings.MinimumSeekHoldMultiplier
                    && hold.Maximum == PlaybackSettings.MaximumSeekHoldMultiplier;
            });
        var sectionTitles = shortcutSections.Select(section => section.Title).ToArray();

        check("快捷键行", shortcutIds.SetEquals(expectedIds) && shortcutProbe.Ok,
            $"{shortcutIds.Count} 行可重绑（应当 {expectedIds.Count} 行，弹幕可用={danmakuReady}）；"
            + (shortcutIds.SetEquals(expectedIds) ? "" : $"差集：{string.Join('、', expectedIds.Except(shortcutIds))}；"
                + $"多的：{string.Join('、', shortcutIds.Except(expectedIds))}；")
            + shortcutProbe.Detail);

        check("快捷键分区与步长", sectionTitles.SequenceEqual(new[]
            {
                "播放与进度", "播放控制", "集数与章节", "速度与循环", "字幕", "次字幕与兼容性", "音轨与音频",
                "画面与缩放", "画质与色彩", "视频与滤镜", "截图", "弹幕", "退出、跳过与恢复默认"
            }) && seekSpansOk && seekHoldRowsOk
                && shortcutSections.Last().Rows.OfType<SettingShortcutRow>().Select(row => row.Id)
                    .SequenceEqual(new[] { ShortcutCatalog.ExitPlayback, ShortcutCatalog.DismissNotice, ShortcutCatalog.DismissSkip, ShortcutCatalog.TakeSkip }),
            $"{shortcutSections.Count} 张分区卡：{string.Join('／', sectionTitles)}；"
            + $"四行步长{(seekSpansOk ? "都紧跟在各自的快捷键行下面" : "没有跟在各自的快捷键行下面")}；"
            + $"长按倍率{(seekHoldRowsOk ? "快退、快进各紧跟步长、范围 2–10" : "位置或范围不对")}；"
            + $"可改动作 {shortcutRows.Count(row => row is SettingShortcutRow)} 行，最后一卡包含退出、关闭提示与两条跳过提示动作");

        // 主题那一行的色板。什么都不点：这一行只在点中一块时写盘，而量它不需要真换一次主题 —— 角标落在存着
        // 的那一套上、几块颜色互不相同、屏上块数对得上，坏法就都在这三句里了（见 MeasureThemeSwatches）。
        var swatches = page.MeasureThemeSwatches();
        check("主题色板", swatches is { Ok: true },
            swatches is { } read ? read.Detail : "没有建出主题行");

        // 主页那张卡片里那张换得了次序的表：存着的每一排在表里都在，屏上也都画出来了、也都装得下（见
        // MeasureHomeRows）。什么都不拖也不点 —— 这一行只在换过次序或者点过勾之后写盘。
        var homeRows = page.MeasureHomeRows();
        check("主页版面设置表", homeRows is { Ok: true },
            homeRows is { } layout ? layout.Detail : "没有建出主页版面行");

        // 那张表换得了次序没有 —— 「设置里新增拖拽排序」。两条路一起问：拖那条路按官方配方接齐了没有，以及那两颗
        // 箭头在一张假表上真按得动次序（见 MeasureHomeDrag）。这台机器上注不进鼠标事件，拖的那一下没法自动做一遍，
        // 所以箭头那条路是这件事唯一验得到的形式；一张换不了次序的表在屏上和换得了的一模一样，上面那一行读数也一个
        // 字不差。
        var homeDrag = page.MeasureHomeDrag();
        check("主页版面表换得了次序", homeDrag is { Ok: true },
            homeDrag is { } drag ? drag.Detail : "没有建出主页版面表");

        // 字幕语言优先级那张下拉里的表：勾一下真进列表、上下箭头真换得动次序、下拉上那句话真跟着变（见
        // SettingLanguagesRow.Probe）。和主页那张表一个道理 —— 这台机器上注不进鼠标事件，勾和拖没法自动做
        // 一遍，就地造一张假表拨一遍是这件事唯一验得到的形式；表在浮层里，屏上那颗下拉按钮点不开（点不了真
        // 下拉：注不进鼠标事件），所以这一条走的是假表那条路，不碰屏上这一页。
        var subtitleLanguages = SettingLanguagesRow.Probe();
        check("字幕语言优先级换得了次序", subtitleLanguages.Ok, subtitleLanguages.Detail);

        // 字幕标题筛选那张表：加一条真进表、换态度（优先/默认/排除）真写盘、按「×」真删掉、重复词不重复加（见
        // SettingTitleRulesRow.Probe）。同上，这台机器上注不进鼠标事件，点下拉、按按钮没法自动做一遍，假表是唯一验
        // 得到的形式。
        var subtitleTitleRules = SettingTitleRulesRow.Probe();
        check("字幕标题筛选加删改都写对", subtitleTitleRules.Ok, subtitleTitleRules.Detail);

        // 视频同步那一行的说明写的是「此刻真正生效的值」，而改得动它的有四处：它自己、启用插值、高帧率回退，
        // 和音频同步回退阈值（那一句例外里带着它填的那个数）。
        // 少接一处，屏上一点区别都看不出来 —— 说明还在，只是说的是上一次的事，也就是这一行本来要治的那个
        // 「界面在骗人」。所以这里问两件：那根线本身通不通（假下拉行按一下，SettingChoiceRow.Probe），以及屏上
        // 这一行真的是「此刻生效」那种说明、而不是一句静态介绍。点不了真下拉：这台机器上注不进鼠标事件。
        var restate = SettingChoiceRow.Probe();
        var liveNote = page.ViewModel.Sections
            .FirstOrDefault(section => section.Category == "视频输出")?.Rows
            .FirstOrDefault(row => row.Label == "视频同步")?.Note ?? "";

        check("视频同步那一行说的是下次播放的值", restate.Ok && liveNote.Contains("下次播放"),
            $"{restate.Detail}；屏上那一行写着「{liveNote}」");

        // 视频输出五张分区卡：基础输出、补帧、HDR 与杜比视界、画质与着色器，外加 2026-11-17 从基础输出里
        // 拆出来的「缓冲」（用户令「缓冲设置单独一个卡片，放补帧上面」）。数卡数是为了让「某张卡被顺手
        // 挪进/挪出这个分类」留下读数；补帧卡 2026-10-26 并入，插在基础输出之后。
        //
        // 缓冲卡那四行的说明各写一句「当前：…（默认 …）」—— 从前那一行写的是「0 使用默认值」，屏上读不出
        // 此刻缓冲多少、也读不出默认是多少。用户令「默认值是多少要写清楚不要写0」，这句判据钉住它：四行都在、
        // 每行都带当前值与默认值。改坏的样子是说明退回一句静态介绍，别的读数一个都不动。
        var videoSections = page.ViewModel.Sections.Where(section => section.Category == "视频输出").ToList();
        var optionalNumbers = videoSections.SelectMany(section => section.Rows).OfType<SettingOptionalNumberRow>().ToList();
        var optionalProbe = SettingOptionalNumberRow.Probe();
        var hdrMode = videoSections.SelectMany(section => section.Rows).OfType<SettingChoiceRow>()
            .SingleOrDefault(row => row.Label == "HDR 处理");
        var tonemap = hdrMode?.Selected?.Label == Momoka.Mpv.MpvOutputOptions.Describe(Momoka.Mpv.MpvOutputOptions.HdrModes, "tonemap");
        var bufferCard = videoSections.FirstOrDefault(section => section.Title == "缓冲");
        var bufferNotes = bufferCard?.Rows.Select(row => row.Note).ToArray() ?? [];
        var bufferOk = bufferCard is not null && bufferCard.Rows.Count == 4
            && bufferNotes.All(note => note.Contains("当前：", StringComparison.Ordinal)
                && note.Contains("默认", StringComparison.Ordinal));
        check("视频输出包含 HDR 与着色器", videoSections.Count == 5 && !page.Categories.Contains("着色器")
            && hdrMode?.Selected is not null && SelfCheckLayoutRules.HdrNumbers(optionalNumbers.Select(row => row.Label).ToArray(), tonemap)
            && optionalProbe.Ok && bufferOk,
            $"视频输出 {videoSections.Count} 个分区、{optionalNumbers.Count} 个自动/手动数值、"
                + $"缓冲卡 {(bufferOk ? "四行都写明当前值与默认值" : "缺行或说明没写当前值/默认值")}；{optionalProbe.Detail}");

        // 「动态范围压缩」下发的是 ad-lavc-ac3drc，那是 AC-3 解码器的选项 —— DTS / TrueHD / AAC / FLAC 轨一律
        // 没有反应。而那一行读起来像是通用的「让对白清楚一点」，所以说明里必须写着适用范围，否则它就是在骗人。
        // 单测进不到外壳这个程序集，而这句话最可能的坏法是哪天被人「整理」掉，所以由自检钉着。同一关顺带确认
        // 「音量均衡」那一行真的在这张卡上 —— 它是那句话里指向的去处，指了个不存在的地方比不指更糟。
        // 音频输出 2026-10-27 拆成三张卡（输出设备 / 响度 / 直通），这两行都在「响度」那一张里。
        var audioRows = page.ViewModel.Sections
            .Where(section => section.Category == "音频输出")
            .SelectMany(section => section.Rows)
            .ToArray();
        var drcNote = audioRows.FirstOrDefault(row => row.Label == "动态范围压缩")?.Note ?? "";
        var hasNormalize = audioRows.Any(row => row.Label == "音量均衡");

        check("动态范围压缩那一行写明只对 AC-3 有效", drcNote.Contains("AC-3") && hasNormalize,
            $"说明里{(drcNote.Contains("AC-3") ? "有" : "没有")}「AC-3」字样、"
                + $"{(hasNormalize ? "并且" : "但是没有")}「音量均衡」那一行；这个分类 {audioRows.Length} 行");

        // 精简模式（「在设置中新增一个精简模式，开启后隐藏各项功能下方的说明」，2026-09-25）：假行拨一遍
        // （SettingRow.Probe），不碰屏上这一页 —— 这台机器注不进鼠标事件，拨不了真的开关；而收/放任何一档
        // 卡住，屏上的样子都是「拨了没反应」，别的读数一个都不动。
        // 屏上的名字 2026-09-26 改成「隐藏功能下方说明」（「把极简模式改名为隐藏功能下方说明」，用户的
        // 话），读数跟着换名；探针与判定不动。
        var compact = SettingRow.ProbeCompactMode();
        check("隐藏功能下方说明收放", compact.Ok, compact.Detail);

        // 「在设置中新增开机自启的功能」（2026-10-13）。2026-11-16 按用户令从「界面」搬进关于分类的「启动」卡。
        // 这一行写的不是设置文件，而是机器上的启动项，所以它坏掉的样子几乎全在屏外：整行没建出来（办得到的时候
        // 本该在）、说明没写明这一项不进设置文件（用户会以为它跟着备份和「恢复默认」走）、以及初值不是问机器
        // 而是写死一个「关」（机器上开着、屏上却是关的，用户以为没开）。
        // <b>这里只读不写</b>：自检不能真去改用户机器上的启动项。拨开关那两条路（写下去、写不成时拨回去）由离线
        // 探针用假实现驱动，见「关于启动卡上的开机自启开关」那条用例。
        var aboutCategoryRows = page.ViewModel.Sections
            .Where(section => section.Category == "关于")
            .SelectMany(section => section.Rows);
        var startupRow = aboutCategoryRows.OfType<SettingToggleRow>().FirstOrDefault(row => row.Label == "开机自启");
        var startupApplicable = startup.Available;
        var startupNoteOk = startupRow is not null
            && startupRow.Note.Contains("启动项", StringComparison.Ordinal)
            && startupRow.Note.Contains("设置文件", StringComparison.Ordinal);
        bool? startupEnabled = null;
        string? startupReadFailure = null;
        if (startupApplicable)
        {
            try
            {
                startupEnabled = startup.IsEnabled;
            }
            catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            {
                startupReadFailure = Failure.Describe(error);
            }
        }

        check("开机自启那一行",
            (startupRow is not null) == startupApplicable
                && (startupRow is null || (startupEnabled is { } actual && startupRow.IsOn == actual && startupNoteOk)),
            startupReadFailure is not null
                ? $"读取开机自启状态失败：{startupReadFailure}；无法确认当前状态"
                : startupRow is null
                    ? (startupApplicable
                        ? "关于分类里没有这一行 —— 办得到的时候它本该在"
                        : "这一档下按设计整个不显示（打包安装，启动项归包管理）")
                    : $"这一行在，读到{(startupRow.IsOn ? "开" : "关")}、机器上是{(startupEnabled == true ? "开" : "关")}；"
                        + $"说明{(startupNoteOk ? "写明" : "没写明")}这一项改的是机器上的启动项、不进设置文件");

        // 安全起播已经替换旧命令行传头：保留可见提示检查，但不能继续要求屏上承诺泄露令牌。
        // 这里只验证说明与播放器、播放行为两个分类的各行；管道身份和起播顺序由 Core 的离线子进程夹具验证。
        // 2026-10-11 起播放器分类一或两张分区卡（播放器 ＋ 自定义 mpv.conf；外置两行同日并回播放器卡、仅外部后端
        // 在场），同日用户令「截图分区移到播放行为里」：那一类三张分区卡（播放行为／资源筛选／截图），媒体源排序与
        // 视频文件名筛选凑成「资源筛选」—— 各自搬回了或落错卡都要当场报红。内置后端时外置两行必须整个缺席，说明
        // 留着的空行也算红。2026-10-16 用户令「内置播放器时自定义 mpv.conf 不自动隐藏，集成模式下这一项固定为关」：
        // 那张卡改随内置后端在场，集成模式下开关换成值为「关」的只读文字。2026-10-27 用户令「播放行为也拆成多张
        // 卡」（`725447a`）：这一类从三张变五张 —— 播放行为／跳转与步长／音轨／资源筛选／截图，截图卡仍是这一类的
        // 末张。拆卡没同步这条判据，于是它拿三张去比五张报红；这里按拆完的张数改，覆盖仍是同一件事：分区数、分区
        // 次序、资源筛选那两行、截图那三行在不在。落错卡或谁被搬走了照样当场红。2026-11-24 用户令把四颗方向键的
        // 步长搬到快捷键页、排在各自的快捷键行下面：这一类回到四张 —— 播放行为／音轨／资源筛选／截图。
        var playerSections = page.ViewModel.Sections
            .Where(section => section.Category == "播放器").ToList();
        var playerRows = playerSections.SelectMany(section => section.Rows).ToList();
        var playbackSections = page.ViewModel.Sections
            .Where(section => section.Category == "播放行为").ToList();
        var playbackRows = playbackSections.SelectMany(section => section.Rows).ToList();
        var backendRow = playerRows.OfType<SettingChoiceRow>().SingleOrDefault(row => row.Label == "播放后端");
        var builtIn = backendRow is not null && ReferenceEquals(backendRow.Selected, backendRow.Choices[0]);
        var pathNote = playerRows.FirstOrDefault(row => row.Label == "mpv.exe 路径")?.Note ?? "";
        var saysSecureStartup = pathNote.Contains("核验进程身份", StringComparison.Ordinal)
            && pathNote.Contains("不放进命令行或临时文件", StringComparison.Ordinal)
            && pathNote.Contains("停止起播", StringComparison.Ordinal);
        var ipcNote = playerRows.FirstOrDefault(row => row.Label == "启用 IPC 进度通道")?.Note ?? "";
        // 视频输出的第一个分区就是「基础输出」卡，渲染管线行应当带着图形接口联动住在它最上面。
        var videoBasicsRows = page.ViewModel.Sections
            .FirstOrDefault(section => section.Category == "视频输出")?.Rows ?? [];
        var hasPipeline = videoBasicsRows.Any(row => row.Label == "渲染管线");
        var hasRenderer = videoBasicsRows.Any(row => row.Label == "视频渲染");
        var pipelineRow = videoBasicsRows.OfType<SettingChoiceRow>().SingleOrDefault(row => row.Label == "渲染管线");
        var customAvailable = builtIn;
        var standalone = pipelineRow is not null && ReferenceEquals(pipelineRow.Selected, pipelineRow.Choices[1]);
        var customRows = playerSections.FirstOrDefault(section => section.Title == "自定义 mpv.conf")?.Rows ?? [];
        var customShapeOk = !builtIn
            || (standalone
                ? customRows.OfType<SettingToggleRow>().Any(row => row.Label == "启用自定义 mpv.conf")
                : customRows.OfType<SettingFactRow>().Any(row => row.Label == "启用自定义 mpv.conf" && row.Value == "关"));
        var fixedPlaybackRows = new[] { "截图保存目录", "截图格式", "色彩空间标记" };
        var screenshotNote = playbackRows.FirstOrDefault(row => row.Label == "截图保存目录")?.Note ?? "";
        var resourceRows = playbackSections.FirstOrDefault(section => section.Title == "资源筛选")?.Rows ?? [];

        check("mpv.exe 路径那一行写明安全通道要求",
            saysSecureStartup == !builtIn && ipcNote.Contains("起播和退出仍需管道", StringComparison.Ordinal) == !builtIn
                && backendRow is not null && hasPipeline == builtIn && hasRenderer == !builtIn
                && playerRows.Any(row => row.Label == "播放后端") && playerSections.Count == (customAvailable ? 2 : 1)
                && playerSections.Any(section => section.Title == "自定义 mpv.conf") == customAvailable
                && customShapeOk
                && playbackSections.Select(section => section.Title)
                    .SequenceEqual(new[] { "播放行为", "音轨", "资源筛选", "截图" })
                && resourceRows.Select(row => row.Label).SequenceEqual(new[] { "媒体源排序", "视频文件名筛选" })
                && fixedPlaybackRows.All(label => playbackRows.Any(row => row.Label == label))
                && screenshotNote.Contains("留空用装机落点", StringComparison.Ordinal),
            $"安全起播说明{(saysSecureStartup ? "完整" : "缺席")}、外置两行{(builtIn ? "已随内置后端收起" : "在外部后端下在场")}、"
                + $"渲染管线行{(hasPipeline ? "已在" : "不在")}视频输出「基础输出」卡、"
                + $"截图那行{(screenshotNote.Contains("留空用装机落点") ? "写明" : "没写明")}留空时的落点；"
                + $"播放器分类 {playerSections.Count} 个分区共 {playerRows.Count} 行、"
                + $"播放行为分类 {playbackSections.Count} 个分区共 {playbackRows.Count} 行"
                + "（播放行为／音轨／资源筛选／截图四张分区；四颗方向键的步长 2026-11-24 已搬到快捷键页；"
                + "外置两行仅外部后端在场，"
                + "自定义 mpv.conf 随内置后端在场、集成模式下那一项固定为关，WebP 的无损、质量和压缩行随当前设置变化）");

        // 音频输出设备那一行必须始终可用。设备列表要从 mpv 读（临时开一个 libmpv 句柄只为枚举），而那一趟可能
        // 答不上来 —— 找不到 libmpv、没装 WASAPI 输出、机器上没有声卡。那时候这一行必须还剩「跟随系统默认设备」
        // 并且真的选中了一项：一个没选中的 ComboBox 会吃掉下一次点击，而存着的值一个字都不会写回去。
        // 「拔掉的耳机」走的是同一条路 —— Options() 那个「设置文件中的值」单独成项的分支。
        var deviceRow = audioRows.FirstOrDefault(row => row.Label == "音频输出设备") as SettingChoiceRow;
        var devices = audioDevices.Known;

        check("音频输出设备那一行始终选中一项",
            deviceRow is { Choices.Count: > 0, Selected: not null },
            deviceRow is null
                ? "音频输出那张卡上没有这一行"
                : $"下拉 {deviceRow.Choices.Count} 项、选中「{deviceRow.Selected?.Label ?? "（没选中）"}」；"
                    + $"这台机器上可选 {devices.Count} 个设备"
                    + (devices.Count > 0 ? $"，第一个是「{devices[0].Label}」" : "（还没读到或者读不到）"));

        // 配置的备份、恢复和恢复默认，都在「关于」卡最底下那三颗动作按钮上（用户令 2026-09-24：「把恢复默认设置
        // 移动到关于中，在关于中新增配置文件备份和恢复配置」）。恢复默认从前是左边名单末尾的一项，这一关也跟着从
        // 「名单末尾是不是它」改成了「关于卡上这三颗在不在、线接没接上」。什么都不真按，问四件事：三颗按钮都在、
        // 恢复默认那次确认框仍把「服务器和账号不动」讲清楚、确认框接上了页面（CanConfirm）、备份/恢复的文件框也
        // 接上了（CanPickFiles）。
        //
        // 那句「不会退出登录」是这一关一直盯的东西（从前它在按钮的 ToolTip 里，后来搬进确认对话框，见
        // SettingsViewModel.ResetDialogMessage）。两根线断掉都是屏上看不出来的：确认框那根断了，点「恢复默认/恢复」
        // 什么都不发生、行数模板渲染读数一个不差；文件框那根断了，点「备份/恢复」弹不出框。单测进不到外壳、这台
        // 机器也注不进鼠标事件，所以这是那几件事唯一验得到的形式。「哪些回默认、哪些被覆盖、哪些不动」在 Core
        // （SettingsReset.Restore / SettingsPreferences.Apply，单测钉着）。
        // 关于 2026-10-27 拆成四张卡，三颗动作按钮都在最后一张「备份与恢复」里；这里按整个分类读。
        var aboutActions = (page.ViewModel.Sections
                .Where(section => section.Category == "关于")
                .SelectMany(section => section.Rows))
            .OfType<SettingFactRow>()
            .Where(row => row.ActionLabel.Length > 0)
            .Select(row => row.Label)
            .ToList();
        var hasReset = aboutActions.Contains(SettingsViewModel.ResetDialogTitle);
        var hasBackup = aboutActions.Contains("备份配置文件");
        var hasRestore = aboutActions.Contains("恢复配置");
        var saysAccountsStay = SettingsViewModel.ResetDialogMessage.Contains("不会退出登录", StringComparison.Ordinal);
        var canAsk = page.ViewModel.CanConfirm;
        var canPick = page.ViewModel.CanPickFiles;

        check("关于卡备份恢复与恢复默认",
            hasReset && hasBackup && hasRestore && saysAccountsStay && canAsk && canPick,
            $"关于卡动作按钮：{(aboutActions.Count == 0 ? "无" : string.Join('、', aboutActions))}；"
                + $"恢复默认{(hasReset ? "在" : "缺")}、备份{(hasBackup ? "在" : "缺")}、恢复配置{(hasRestore ? "在" : "缺")}；"
                + $"确认框{(saysAccountsStay ? "写明了服务器和账号不动" : "没写")}、{(canAsk ? "已接上页面" : "没接上")}；"
                + $"文件框{(canPick ? "已接上" : "没接上，点下去弹不出框")}");

        // 「在设置中新增开启应用后自动检查有没有新版本的功能」：关于卡上那一格开关和那颗手动检查的按钮都在。
        // 和上面那一关同一个理由 —— 开关没建出来、或者按钮那一头没接上，屏上只是一行不在，而单测进不到外壳。
        // 这里**不真按**：按下去是一次真实网络请求，而自检在隔离目录里跑、也不该替用户去发布页问一句。
        var aboutRows = page.ViewModel.Sections
            .Where(section => section.Category == "关于")
            .SelectMany(section => section.Rows)
            .ToArray();
        var autoCheck = aboutRows.OfType<SettingToggleRow>()
            .FirstOrDefault(row => row.Label == UpdateNotice.ToggleLabel);
        var manualCheck = aboutActions.Contains(UpdateNotice.RowLabel);

        check("关于卡检查新版本那一格与那颗按钮",
            autoCheck is not null && manualCheck,
            $"启动时自动检查开关{(autoCheck is null ? "不在" : "在")}"
                + $"（当前{(autoCheck?.IsOn == true ? "开着" : "关着")}）；"
                + $"手动「{UpdateNotice.RowLabel}」按钮{(manualCheck ? "在" : "缺")}");

        // The one path this page's cache guard exists for. Pressing 设置 again re-navigates the settings
        // window's frame to this same page type, and a page that rebuilt itself on the way in would throw
        // away which card was open and whatever is half-typed in a box. Checked by object identity and not by
        // counts: a rebuilt page reports exactly the same numbers, so 「these are still the same objects」 is
        // the only question that can tell the two apart.
        var viewModel = page.ViewModel;
        var firstCard = page.ViewModel.Sections.FirstOrDefault();

        shell.ShowSettings();

        var kept = shell.SettingsRoot is { } revisited
            && ReferenceEquals(revisited, page)
            && ReferenceEquals(revisited.ViewModel, viewModel)
            && ReferenceEquals(revisited.ViewModel.Sections.FirstOrDefault(), firstCard);

        check("设置页重进不重建", kept,
            kept ? "再按一次设置，页面和卡片还是原来那些" : "再按一次设置把页面重建了，没提交的输入会丢");
    }

    /// <summary>
    /// 需求 8：the Emby web console embedded in the settings page, read from the snapshot
    /// <see cref="VisitDashboard"/> took — the walk has since gone back to a card, which is what lets go of
    /// the browser.
    /// <para>
    /// Only the two things this app is responsible for can fail here: the control coming up on its own profile,
    /// and the sign-in seed being registered before the navigation that needs it. Whether that navigation then
    /// reached the server, and what the web client made of the seeded session, are 信息 lines — an Emby that is
    /// off or unreachable is not this build being broken, and failing the run over it would make every check in
    /// this report hostage to someone else's server.
    /// </para>
    /// <para>
    /// Nothing here can carry a credential. The URL is the console's own address, the seed lives only inside
    /// the injected script, and the sample reads a route, a title and whether the server id got filled in.
    /// </para>
    /// </summary>
    private static void ReportDashboard(StringBuilder report, Action<string, bool, string> check)
    {
        if (_dashboard is not { } console)
        {
            report.AppendLine("[信息] 服务器控制台 — 走查没走到（设置分类没走完）");
            return;
        }

        // No account, so nothing to embed and nothing to seed: the page says as much in place of the console,
        // which is what it is meant to do rather than something to fail over.
        if (console.Url.Length == 0 && console.Ready)
        {
            report.AppendLine("[信息] 服务器控制台 — 尚未登录，页面按设计显示提示语");
            return;
        }

        check("服务器控制台",
            console is { Ready: true, Core: true, Seeded: true } && console.Url.Length > 0,
            $"{(console.Core ? "内嵌浏览器已就绪" : "内嵌浏览器没起来")}、"
            + $"{(console.Seeded ? "已注入免登录" : "没注入免登录")}，"
            + (console.Url.Length > 0 ? console.Url : "没有地址")
            + (console.Error.Length > 0 ? $"（{console.Error}）" : ""));

        report.AppendLine("[信息] 控制台页面载入 — " + (console.Navigated switch
        {
            true => "成功",
            false => $"失败（{console.Error}）",
            _ => console.Error.Length > 0 ? $"没能开始（{console.Error}）" : "还没有结果"
        }));

        report.AppendLine($"[信息] 控制台网页状态 — {console.Client}");
    }


    /// <summary>
    /// The player, which no screenshot of a browsing shell can say anything about. Whether it is in the
    /// tree at all, whether it is out of the way while nothing is playing, whether the reveal rule's
    /// states really reach the three pieces of chrome — and then every surface that builds itself only
    /// when opened: the 统计 panel, the right-click 画面菜单, the five control-bar pickers, the 跳过 offer
    /// and the seek bar's chapter ticks. None of those exists until something asks for it, so without
    /// these probes the first thing to run them would be a user in the middle of a film.
    /// </summary>
    private static void ReportPlayer(
        HostWindow window,
        ShellPage shell,
        StringBuilder report,
        Action<string, bool, string> check)
    {
        var player = shell.PlayerRoot;

        check("播放层", player is not null, player is null ? "不在树里" : "PlayerPage 已就位");
        if (player is null) return;

        check("播放层已接线", player.Attached, player.Attached ? "已拿到播放服务、外壳与窗口" : "Attach 未执行");

        // Both must be down while browsing: the video surface only appears where the XAML above it is
        // transparent, so a player left visible would punch a hole in the library grid. Measured on the
        // tree rather than on the rule: the rule's own fields start out hidden and only move when a pointer
        // is reported, so a page that drew the chrome anyway would read as 「up」 to nothing but the tree —
        // 而 2026-10-10 起「刚开播先让你看见有控件」也撤了（<see cref="ChromeReveal.Reset"/> 不给宽限），
        // 所以两边都不该有任何「一进来就是显示」的余地。
        check("播放层已让位", !player.PlayerVisible && !player.ChromeShown,
            $"可见={player.PlayerVisible}，控件在屏={player.ChromeShown}");

        // Requirement 3 in HostWindow's remarks: client-area Mica and a child HWND cannot both have the
        // pixels, so the backdrop is on while browsing and off during video.
        check("底材归属", window.UseBackdrop && !window.VideoVisible,
            $"UseBackdrop={window.UseBackdrop}，VideoVisible={window.VideoVisible}");

        // Before anything reads a colour off this page: every brush in it is declared empty in the markup
        // and painted from PlayerPalette in the constructor, so one the painter missed resolves fine and
        // draws nothing at all. Transparent OSD text over a film is not something a build or a unit test
        // can see — and the test project cannot reference this assembly to begin with.
        var palette = player.ProbePalette();
        check("播放层配色", palette.Ok, palette.Detail);

        // The same kind of fact, one layer over: a name is markup too, and a button whose whole content is a
        // glyph from the icon font's private-use area is announced as 「按钮」 and nothing else. Nine of the
        // transport's twelve were exactly that. Asked of the automation peer, which is what a screen reader
        // asks — the attached property alone would not tell the two kinds of button apart. The handover
        // ring rides along because it fails the same invisible way: it used to spin behind a collapsed grid
        // from launch until exit.
        var narration = player.ProbeNarration();
        check("读屏与焦点", narration.Ok, narration.Detail);

        // Requirements 9/10/11, driven through the page's own Render: each step now says what it expects,
        // so a bar that stopped hiding is a failed check rather than a line someone has to read.
        var reveal = player.ProbeReveal();
        check("显隐规则", reveal.Ok, reveal.Detail);

        // 「加大音量条的尺寸，显示方式改为淡入淡出，鼠标指针越接近右边的中心显示越明显」: the rail's own three
        // claims, which the reveal probe above cannot make — it reads 「up or not」, and the whole of this
        // requirement is the degrees in between.
        var railFade = player.ProbeRailFade();
        check("音量条淡入淡出", railFade.Ok, railFade.Detail);

        // The probe drove the rule; it must have put it back, or the bar it revealed is now over the grid.
        // The cursor goes in the same gate: a probe that hid it and forgot to give it back leaves the whole
        // application without a pointer, and that one is not something a user can work around.
        check("显隐规则已复位",
            !player.ChromeShown && player.CursorRestored,
            $"控件在屏={player.ChromeShown}，指针形状={(player.CursorRestored ? "已交还框架" : "还压着透明光标")}");

        // 「去掉鼠标移到进度条上时进度条出现的白色填充物」. Three layers are stacked along the seek bar and the
        // top one is the framework's slider template: in PointerOver and Pressed it paints its track rectangle
        // 54% white, exactly the buffered bar's own rectangle, so the unplayed half turned white under the
        // pointer. The override lives in SeekSlider's own resources, and the template looks those keys up by
        // walking outward from itself — a lookup that fails leaves the white in place. Which nothing else can
        // see: the seek bar is only on screen mid-film, this machine cannot inject a mouse event, and playing
        // something on the real library while verifying is not allowed. So the states are pushed by hand.
        //
        // Registered after the reveal group rather than before it, with the other probes that raise the chrome
        // and put it back: the rule compares timestamps and only ever moves forward, and a probe that reset it
        // before 显隐规则 asked its first question would be answering about a past it had already left.
        var seek = player.ProbeSeekTrack();
        check("进度条指针下不铺白", seek.Ok, seek.Detail);

        // 光标隐藏那三关（藏鼠标真的到了系统 / 鼠标真等两秒就藏 / 藏匿期净位移不醒）不再登记进自检。
        // 它们要求真鼠标全程静止且输入桌面在我们手上，而用户就在这台机器上用同一只鼠标 —— 一动，这三关
        // 就翻红，报的是环境噪声不是回归（长期抽风记录见 PROGRESS.md，用户 2026-09-22 拍板停跑）。三个探针
        // （ProbeCursor / ProbeCursorAlive / ProbeCursorWarp，PlayerPage.SelfCheck.Cursor.cs）保留：里面成篇的
        // 注释解释的是生产光标代码「为什么这么写」，且隔离探针 --probe-cursor 仍在用其中的 ProbeCursorModifierPreservation。

        // 全屏时最下方会有进度条: the thin bottom line is the one piece of chrome the reveal rule cannot state
        // on its own, because its rule is the inverse — up when the bar is down — and because half of it is
        // the window's shape rather than the pointer's position. Driven through the real window, in and out
        // of full screen, since that is the half a rule in Core has no way to be asked about.
        var thinLine = player.ProbeThinLine();
        check("底边细线只在窗口化", thinLine.Ok, thinLine.Detail);

        // Everything below here is chrome that only builds itself when something asks it to, which means
        // none of it is touched by a build and all of it first runs in front of a user, mid-film. Each
        // probe drives the page's own code and puts it back; what they are proving is the wiring between
        // a button and the thing it opens, plus that every resource key those builders ask for resolves.
        var stats = player.ProbeStats();
        check("播放统计面板", stats.Ok, stats.Detail);

        // 「在原按钮的基础上加阴影就可以」（2026-11-03）：影子是画在合成树上的一层，构建看不见、截图拍不出
        // 那一圈暗是不是跟着字形；少挂一颗的样子也没有人会报。名单由 ProbeGlyphInk 现算。
        var ink = player.ProbeGlyphInk();
        check("图标影子", ink.Ok, ink.Detail);

        var picture = player.ProbePictureMenu();
        check("右键画面菜单", picture.Ok, picture.Detail);

        var menus = player.ProbeControlMenus();
        check("控制栏菜单", menus.Ok, menus.Detail);

        // 倍速不再是菜单（2026-09-25 用户令）：按钮开的是竖置轮盘，刻度带在构造时就摆好了 —— 根数、
        // 文案、当前值居中与「快在上」的方向都从这里看。
        var speedWheel = player.ProbeSpeedWheel();
        check("倍速轮盘", speedWheel.Ok, speedWheel.Detail);

        var skips = player.ProbeSkipAndChapters();
        check("跳过片头与章节刻度", skips.Ok, skips.Detail);

        // The two overlays that have to clear another overlay, put up together — which no state of the reveal
        // rule produces on its own. Both insets used to be written down; the panel's restated the strip's own
        // height in a second file, and the button's was a guess at a height nothing declares at all, so one
        // larger font in the transport row would have drawn the 跳过 offer across the seek slider. Asserted as
        // distances, with the numbers printed rather than expected.
        var clearance = player.ProbeClearance();
        check("浮层让开控制条", clearance.Ok, clearance.Detail);

        var peek = player.ProbePeek();
        check("章节预览定位", peek.Ok, peek.Detail);

        var commands = player.ProbeWindowCommands();
        check("窗口命令按钮", commands.Ok, commands.Detail);

        // 「置顶开启后不要改变按键颜色，绘制一个置顶开启图标来替换」. With the accent block gone the icon is the
        // only thing on screen that says which way the switch is thrown, and three ways of getting that wrong
        // are all invisible: a style that stopped applying puts the block back, a copy-paste can leave both
        // states drawing the same pin, and 置顶 itself now lives on the window where nothing on screen reads it
        // back. None of it can be caught by compiling, by a unit test (the test project reaches Core only) or
        // by a screenshot, which shows one state at a time.
        var pin = player.ProbePin();
        check("置顶开关", pin.Ok, pin.Detail);

        var tap = player.ProbeTap();
        check("点击画面暂停", tap.Ok, tap.Detail);

        // The acknowledgement that click leaves behind. Its own probe because it is the one storyboard in
        // the app, and a storyboard's target names are resolved when it is begun — so the first thing to
        // find out that the badge no longer resolves would otherwise be the pause it was meant to confirm.
        var pulse = player.ProbePulse();
        check("暂停播放角标", pulse.Ok, pulse.Detail);

        // 「双击画面全屏的时候会触发暂停和开始」. The net playback state was already right — the double tap put
        // pause back where it found it — so what was wrong was the badge flashing twice and mpv really stopping
        // and starting. Holding the tap back instead moves the risk: 「a single click no longer pauses」 now
        // rests on one timer being hooked up, and 「the badge stays quiet afterwards」 on one guard. Registered
        // after 暂停播放角标 on purpose — this probe leaves a silence behind, and that probe asks the badge to
        // speak.
        var taps = player.ProbeTapGesture();
        check("双击不触发暂停", taps.Ok, taps.Detail);

        // 快捷键派发（「参考上图在设置中新增快捷键功能」，2026-09-08）：每个可重绑动作在页面那张 动作→处理器 表里
        // 都有一条（少一条 = 那颗键按下去没反应），每个默认键都拼得回来（KeyStrokeInterop 认得出，方括号那两颗尤其），
        // 默认键之间不撞。三样都是编译看不见、截图看不见、也没法在这台机器上用真键盘自动按一遍的，只有这一关盯着。
        var transport = player.ProbeTransportLayout();
        check("播放控制条统一布局与手势", transport.Ok, transport.Detail);

        var shortcuts = player.ProbeShortcuts();
        check("快捷键派发", shortcuts.Ok, shortcuts.Detail);

        // 同一张表的另一半（用户令 2026-10-07「暂停时不要自动显示播放控件」，2026-10-10「集成模式下快进或者
        // 快退的时候不要自动显示播放控件 / 开始播放暂停播放的时候也不要 / 退出全屏的时候也不要」，问实了进全屏
        // 同样不给）：这几样按下去不该把一屏控件按出来。表（WakesChrome）与接线（真按 ←→↓↑ 与空格读回来的
        // wake）各问一遍 —— 表对了而调用点又硬写一个 true，只有真按那一半拦得住。这一关不按 F 与 Esc（会真
        // 切窗口／真停播），它们的取舍与上面几颗同一句判据，由表那一半钉住。
        var quietKeys = player.ProbeQuietKeys();
        check("快进暂停全屏不唤出控件", quietKeys.Ok, quietKeys.Detail);

        var toast = shell.ToastState;
        check("提示通道", toast.Exists, toast.Exists ? $"InfoBar，当前{(toast.Open ? "已显示" : "未显示")}" : "缺失");

        ReportPictureAspect(window, player, check);
    }
}
