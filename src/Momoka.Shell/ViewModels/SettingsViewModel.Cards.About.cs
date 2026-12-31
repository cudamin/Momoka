using Momoka.Configuration;
using Momoka.Diagnostics;
using Momoka.Infrastructure;
using Momoka.MoviePilot;
using Momoka.Playback;
using Momoka.Services;
using Momoka.Shell.Localization;
using Momoka.Shell.Security;
using Momoka.Updates;

namespace Momoka.Shell.ViewModels;

// 设置卡片：界面外观、预告片、MoviePilot、AniBT、关于与网络。

public sealed partial class SettingsViewModel : PageViewModel
{
    // Separate from the theme swatches so the shared preference can be tested without creating XAML brushes.
    private SettingChoiceRow InterfaceLanguageRow(UiSettings ui) => Choice("界面语言",
        new[] { ("跟随系统", UiLanguages.System), ("简体中文", UiLanguages.Chinese), ("英语", UiLanguages.English) },
        () => UiLanguages.Normalize(ui.Language), value => ui.Language = value,
        "默认跟随 Windows 显示语言：中文系统使用简体中文，其他语言使用英语。修改后重新启动 Momoka 生效。");

    private SettingSection InterfaceCard()
    {
        var ui = Settings.Ui;
        _appearance = new AppearanceSettings(ui, Save);
        return new SettingSection("界面", "界面", "颜色模式、主题预设、透明效果和应用配色。",
            [_appearance.Mode, _appearance.Preset, TransparencyRow(ui), .. _appearance.Colors]);
    }

    private static readonly (string Label, UiAnimationLevel Value)[] AnimationLevels =
        [("关闭", UiAnimationLevel.Off), ("精简", UiAnimationLevel.Reduced), ("完整", UiAnimationLevel.Full)];

    private SettingSection InterfacePreferencesCard()
    {
        var ui = Settings.Ui;
        var level = Choice("UI 动画", AnimationLevels,
            () => ui.AnimationLevel, value => ui.AnimationLevel = value,
            "精简保留短暂过渡，完整增加联动。始终遵循 Windows 动画设置。",
            after: () =>
            {
                ShellPrefs.ApplyMotion(ui);
                RefreshMotionApplicability();
            });
        level.CanWrite = () => _active && Sections.Any(section => section.Rows.Contains(level));
        var rows = new List<SettingRow>
        {
            level,

            // 「封面文字对齐」（2026-11-28 用户令）：卡片自己订阅这一声，改完当场换排法。不走 ShellPrefs.Apply
            // 那根线 —— 那根会让主页重建货架、重读一轮服务器，而这次只是几行字换边。
            Choice("封面文字对齐", CardCaptionAlignments,
                () => ui.CardCaptionAlignment,
                value =>
                {
                    ui.CardCaptionAlignment = value;
                    CardCaption.Apply(value);
                },
                "封面底下那几行字（标题、副标题、季集与说明）排在哪边。装机默认向左对齐；「居中」是可选项。"
                    + "改完当场生效，不动货架、不重读媒体库"),

            // 「在设置中新增开机自启的功能」原来在这里。2026-11-16 按用户令「设置中的开机自启移动到关于中」
            // 搬进关于分类新开的「启动」卡，见 StartupSections —— 它写的是机器上的启动项，和「关于」那一摊
            // 这台机器的痕迹更近。

            // 「主页媒体库位置」原来在这一段里（2026-10-12 起，叫「首页媒体库位置」），2026-10-16 按用户令改名并挪
            // 进主页卡 —— 它和主页那张版面表（勾哪几排、什么次序）说的是同一件事：主页第一屏长什么样。

            // 「锁定窗口比例大小」原来就在这里，2026-09-05 按用户的话整条删掉了（「删除设置中锁定比例的功能」）
            // —— 浏览时的窗口从此随便拉，放片子时形状照旧跟着画面走。紧跟着那一行是「默认收起侧边栏」，
            // 2026-09-06 跟着侧边栏本身一起删掉了（「删掉侧边栏」）：媒体库后来从主页那一排卡片进，没有栏可收。
            // 那一行原来还负责「改完当场生效」这条线（ShellPrefs），而那条线还在 —— 图片缓存上限和主页版面
            // 照旧走它。

            // 「海报宽度（像素）」原来在这一行下面，2026-09-05 按用户的话整行删掉了（「删掉设置中的海报宽度」）
            // —— 卡片回到 CardSize 固定的默认尺寸，AppSettings.UiSettings 里那句注释记着这件事。

            // 「评分来源」原来在这一行下面，2026-10-16 按用户的话整行删掉了（「删掉评分来源这个设置选项，服务端给
            // 什么评分就用什么」）—— 详情页那个分从此直接画服务器给的那个数（Emby.ItemScore），不再有下拉可选。

            // 「显示观看状态标记」原来在这一行下面，2026-10-16 按用户的话整行删掉了（「删掉这个开关，改为默认
            // 开启」）—— 海报角上的已看、收藏和未看集数从此一直画，`AppSettings.UiSettings` 里那句注释记着这件事。

            // 「在设置中新增一个精简模式，开启后隐藏各项功能下方的说明」（用户的话，2026-09-25）。收放是页级
            // 的事（SettingRow.NotesHidden），所以 after 里先对齐标记、再逐行喊一遍 —— 与 ShowHomeBanner 不同，
            // 这件事不出设置页，不走 ShellPrefs。开关行自己的说明也在「各项功能」之列：开着它，连介绍它自己的
            // 那行小字一起收走 —— 趁它还显示着，把这句话读完再拨。
            // 屏上的名字改成新话：「把极简模式改名为隐藏功能下方说明」（用户的话，2026-09-26）—— 名字
            // 直接说它干什么；键名 CompactMode、自检里的 ProbeCompactMode 不动，改的只是给人看的字。
            Toggle("隐藏功能下方说明", "开启后这一页每一条设置下面的小字说明都收起来，只留标签和控件；想看某条是"
                + "什么意思，把它关掉就放回来",
                () => ui.CompactMode,
                value => ui.CompactMode = value,
                after: () =>
                {
                    SettingRow.NotesHidden = ui.CompactMode;
                    RefreshNoteVisibility();
                }),

            InterfaceLanguageRow(ui)
        };

        if (ui.AnimationLevel == UiAnimationLevel.Full) rows.Insert(1, AnimationAccelerationRow(ui));
        return new SettingSection("界面", "界面偏好", "UI 动画、封面文字对齐、说明与语言。", rows);
    }

    private const string AccelerationLabel = "UI 动画 GPU 硬件加速";

    private SettingToggleRow AnimationAccelerationRow(UiSettings ui)
    {
        SettingToggleRow? row = null;
        row = new(AccelerationLabel, "让 GPU 处理支持的动态海报。不支持时自动使用常规方式，不影响视频播放。",
            ui.UiAnimationHardwareAcceleration, value => ui.UiAnimationHardwareAcceleration = value,
            Save, () => ShellPrefs.ApplyMotion(ui), () => _active && ui.AnimationLevel == UiAnimationLevel.Full
                && row is not null && Sections.Any(section => section.Rows.Contains(row)));
        return row;
    }

    private void RefreshMotionApplicability()
    {
        if (_settings is null) return;
        // 缓存页重入只对齐当前档位，不改写存档里的兼容字段。
        var rows = Sections.FirstOrDefault(card => card.Title == "界面偏好")?.Rows;
        if (rows?.FirstOrDefault(row => row.Label == "UI 动画") is not SettingChoiceRow level) return;
        var ui = Settings.Ui;
        level.ReseedSelection(AnimationLevels.First(item => item.Value == ui.AnimationLevel).Label);
        var toggle = rows.FirstOrDefault(row => row.Label == AccelerationLabel) as SettingToggleRow;
        if (ui.AnimationLevel == UiAnimationLevel.Full)
        {
            if (toggle is null) rows.Insert(rows.IndexOf(level) + 1, AnimationAccelerationRow(ui));
            else toggle.Reseed(ui.UiAnimationHardwareAcceleration);
        }
        else if (toggle is not null) rows.Remove(toggle);
    }

    /// <summary>
    /// 「透明效果」：窗口、卡片和输入框等表面的半透明总开关。关掉时窗口的 Mica 与亚克力表面一起落成实色。
    /// </summary>
    private SettingToggleRow TransparencyRow(UiSettings ui) =>
        Toggle("透明效果",
            "在支持的窗口、卡片和输入框中显示半透明材质。",
            () => ui.TransparencyEffects,
            value => ui.TransparencyEffects = value,
            after: () => ThemeHost.Apply(ui));

    /// <summary>
    /// 「界面 → 预告片」那一张卡（2026-11-16 用户令「在界面中新增预告片卡片」）：封面悬停面板的自动播放、
    /// 静音与循环，以及商店宽版式详情页的自动播放。悬停只认服务器本地预告，远程 YouTube 预告不进悬停面板。
    /// <para>
    /// 悬停总开关关着时，静音与循环两行没有作用，按项目规则一起收起；关掉不清偏好，重新打开仍读原值。
    /// 每一行改完都喊一声 <see cref="ShellPrefs.ApplyTrailers"/>，已经在屏上的悬停面板与详情页当场跟上。
    /// </para>
    /// </summary>
    private SettingSection TrailerCard()
    {
        var trailer = Settings.Trailer;
        var ui = Settings.Ui;
        var rows = new List<SettingRow>
        {
            Toggle("封面悬停自动播放",
                "指针在封面上停稳、面板撑开后，如果服务器里这条条目有本地预告片，就自动播放它；"
                    + "只有远程 YouTube 预告时保持静态宽图。",
                () => trailer.HoverAutoplay,
                value => trailer.HoverAutoplay = value,
                after: () =>
                {
                    ShellPrefs.ApplyTrailers(Settings.Trailer);
                    RefreshTrailerApplicability();
                }),

            Toggle("悬停预告片静音",
                "悬停面板里的预告片默认不出声；关掉后按服务器音轨播放。",
                () => trailer.HoverMuted,
                value => trailer.HoverMuted = value,
                after: () => ShellPrefs.ApplyTrailers(Settings.Trailer)),

            Toggle("悬停预告片循环",
                "播完从头循环，直到指针离开悬停面板。",
                () => trailer.HoverLoop,
                value => trailer.HoverLoop = value,
                after: () => ShellPrefs.ApplyTrailers(Settings.Trailer)),
        };

        if (!trailer.HoverAutoplay)
            rows.RemoveAll(row => row.Label is "悬停预告片静音" or "悬停预告片循环");

        // 2026-11-17 用户令「选艺术图的时候自动隐藏相关选项」：艺术图那一档详情页右上角没有预告视口，
        // 「详情页自动播放」这一行整行收起；悬停那几行管的是封面，照旧显示。切回背景图/预告时回来。
        // 2026-12-21 沉浸模式退役后不再有第二个显示模式。
        if (!ui.StoreCornerArt)
        {
            rows.Add(Toggle("详情页自动播放",
                "商店宽版式的详情页右上角自动播放预告片（本地或远程）；关掉后只显示背景图，"
                    + "预告片按钮仍然可用。",
                () => trailer.DetailAutoplay,
                value => trailer.DetailAutoplay = value,
                after: () => ShellPrefs.ApplyTrailers(Settings.Trailer)));
        }

        // YouTube 预告的登录已经移除：发布方禁止嵌入时登录也放不了，改为详情页提示加载失败，
        // 播放键走 watch 页/系统浏览器。

        return new SettingSection("界面", "预告片",
            "封面悬停与详情页里的预告片播放方式。悬停只播放服务器本地预告片。", rows);
    }

    private void RefreshTrailerApplicability()
    {
        if (_settings is null) return;
        var section = Sections.FirstOrDefault(card => card.Title == "预告片");
        section?.UpdateRows(TrailerCard().Rows);
    }

    /// <summary>
    /// 「在设置中新增开机自启的功能」。这一行和这一页别的行都不一样：它写进去的不是设置文件，而是机器上的启动项
    /// （HKCU 里 <see cref="StartupEntry"/> 说的那两格），所以它没有存档值 —— 读的是注册表当下的事实，拨一下当场
    /// 写下去。
    /// <para>
    /// <b>不另存一份偏好。</b>注册表那两格就是事实，另存一份迟早会和它对不上；而用户去任务管理器「启动」页看时
    /// 看到的是那两格，那时屏上这一行要是还说「开着」，就是这一页最怕的「界面在骗人」。代价写在
    /// <see cref="SettingRow"/> 那一头：这一项不进备份文件，也不跟着「恢复默认」走 —— 那两件事动的都是设置文件里
    /// 的偏好，而这是机器上的登记。
    /// </para>
    /// <para>
    /// 写不成（组策略挡住、注册表只读、安全软件拦下）时把开关拨回去并说一句：不拨回去的话，开关停在用户拨的
    /// 那一档、机器上什么都没变，而这一页没有任何别的读数会响。
    /// </para>
    /// </summary>
    private SettingToggleRow StartupRow()
    {
        SettingToggleRow? row = null;
        bool? confirmed = null;
        var applied = false;
        (string? Title, string Message)? failureNotice = null;

        void Failed(string? title, string message)
        {
            title = title is null ? null : UiText.Translate(title);
            message = UiText.Translate(message);
            failureNotice = (title, message);
            Notify(title, message, InfoBarSeverity.Error);
        }

        void ReadFailed(Exception error) => Failed("读取开机自启状态失败",
            UiText.Format("{0}；无法确认当前状态，请在系统启动项中核对。", UiText.Translate(Failure.Describe(error))));

        bool Read()
        {
            try
            {
                if (_startup is not null) confirmed = _startup.IsEnabled;
            }
            catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            {
                ReadFailed(error);
                _startupReloadReadFailure = NoticeMessage;
            }

            // 没有可信初读时只用原有二态行的默认值，不把它当事实；已有 Error 反馈明确读取失败。
            return confirmed ?? false;
        }

        row = Toggle("开机自启",
            "登录 Windows 之后自动打开 Momoka；关掉就从系统的启动项里撤掉。改完当场生效，不用重启。"
                + "这一项不进设置文件，任务管理器「启动」页上看到的就是它。",
            Read,
            value => applied = _startup?.Apply(value) ?? false,
            after: () =>
            {
                if (row is null || _startup is null) return;

                var wanted = row.IsOn;
                bool actual;
                try
                {
                    actual = _startup.IsEnabled;
                }
                catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException or IOException)
                {
                    // 仅成功读数能更新 confirmed。回读失败时撤掉未确认的用户目标，保留此前读数并报错。
                    row.Reseed(confirmed ?? false);
                    ReadFailed(error);
                    return;
                }

                confirmed = actual;
                if (actual != wanted)
                {
                    row.Reseed(actual);
                    Failed(null, actual
                        ? "没能关掉开机自启：系统拒绝了这次改动，本程序仍会在登录后启动。"
                        : "没能打开开机自启：系统拒绝了这次改动，本程序不会在登录后启动。");
                }
                else if (!applied)
                {
                    // 两格可能只改成一格；即使当前 bool 恰好等于目标，也不能吞掉 Apply 的失败契约。
                    Failed(null, "没能确认开机自启改动已完成，请在系统启动项中核对。");
                }
                else if (failureNotice is { } failure && NoticeTitle == failure.Title
                    && NoticeMessage == failure.Message && NoticeSeverity == InfoBarSeverity.Error)
                {
                    // 本行后续已确认成功才撤自己的旧错误；不清掉其他操作留下的反馈。
                    ClearNotice();
                    failureNotice = null;
                }
            });

        return row;
    }

    /// <summary>
    /// 精简模式拨了一下：整页每一行的说明可见性都变了，逐行把消息喊过去。The page deliberately has no refresh
    /// pass — this is not one: no value is recomputed, each row is only told that a property it already exposes
    /// moved, which is exactly the message the Note setter sends when 视频同步's row restates itself. Rows in
    /// cards that have never been opened have no containers yet, so there is nothing to tell — their bindings
    /// read the flag when they are first built.
    /// </summary>
    private void RefreshNoteVisibility()
    {
        foreach (var section in Sections)
            foreach (var row in section.Rows)
                row.RefreshNoteVisibility();
    }

    /// <summary>
    /// MoviePilot 接入卡（用户的话，2026-09-14：「放设置页」）。一个开关、服务地址、用户名、密码、一颗测试按钮。
    /// <para>
    /// <b>为什么先做这张卡</b>：它是后面所有 MoviePilot 功能的地基，而且它自己是能独立验完的一步 —— 填上地址按下
    /// 测试，通没通当场看得见。缺集提醒、搜索订阅那几件都要先有「这台 MoviePilot 说什么话、连的是哪个 Emby」这些
    /// 事实，而那些事实正是这张卡测出来的。
    /// </para>
    /// <para>
    /// <b>密码为什么存得下来</b>：MoviePilot 的 API_TOKEN 那条路在这台服务器上是断的 —— 认证能过，但每个接口都
    /// 回「SUPERUSER 对应用户不存在、未启用或非超级管理员」（实测 2026-09-14）。账号密码换 JWT 那条路是通的，
    /// 所以这张卡收用户名密码，用 DPAPI 包起来存（<see cref="MoviePilotCredentials"/>），和 Emby 的密码同一套。
    /// 代价是它比一个长期 token 危险一点，这也是为什么它默认关着、密码框永远不回填。
    /// </para>
    /// <para>
    /// 输入框改了就地写盘；已启用时自动重新检查连接，测试按钮也可在关闭时验证配置。
    /// </para>
    /// </summary>
    private SettingSection MoviePilotCard()
    {
        var moviePilot = Settings.MoviePilot;
        SettingSection? card = null;
        SettingToggleRow? calendar = null;
        SettingToggleRow? calendarRefresh = null;

        // 日历入口也供独立 AniBT 使用，保持可达；启动刷新目前只读取 MoviePilot，按其开关显隐。
        // 就地增删保留仍在场的控件与焦点，不整卡替换。
        void SyncCalendarRows()
        {
            if (card is null || calendar is not { } calendarRow || calendarRefresh is not { } refreshRow) return;
            calendarRow.Reseed(moviePilot.CalendarEnabled);
            refreshRow.Reseed(moviePilot.CalendarRefreshOnStartup);
            if (!card.Rows.Contains(calendarRow)) card.Rows.Add(calendarRow);
            if (moviePilot.Enabled && moviePilot.CalendarEnabled)
            {
                if (!card.Rows.Contains(refreshRow)) card.Rows.Add(refreshRow);
            }
            else card.Rows.Remove(refreshRow);
        }

        calendar = new SettingToggleRow("侧边栏显示日历", "启用 AniBT 或连上 MoviePilot 后，在侧边栏显示日历入口。",
            moviePilot.CalendarEnabled, value =>
            {
                moviePilot.CalendarEnabled = value;
                SyncCalendarRows();
            }, Save);

        // 「每次打开 momoka 自动在后台刷新日历，默认关闭」（用户令 2026-11-23）。拨一下只影响下一次启动，
        // 所以没有 after 钩子。
        calendarRefresh = new SettingToggleRow("启动时自动刷新日历",
            "每次打开 Momoka 后在后台刷新本月日历并写入本地缓存；打开日历页时先显示缓存，再读取最新安排。默认关闭，拨一下下一次启动生效。",
            moviePilot.CalendarRefreshOnStartup, value =>
            {
                if (moviePilot.Enabled && moviePilot.CalendarEnabled) moviePilot.CalendarRefreshOnStartup = value;
            }, Save);

        // 行本身只拿读写对，不碰设置对象（同这一页每一条的规矩）。密码那一对是个例外里的例外：写进去的是明文、
        // 存下来的是密文，所以包一层 —— 行永远只见到明文，包和拆都在 MoviePilotCredentials 里。
        _moviePilotRow?.CancelTest();
        _moviePilotRow = new SettingMoviePilotRow(
            "MoviePilot 连接",
            "接上你自己的 MoviePilot，之后就能在库里查缺集、订阅和搜资源。"
                + "协议选 http 或 https，地址填 MoviePilot 的主机，端口填它的 API 端口（默认 3001），"
                + "不是网页界面那个端口。",
            moviePilot.Enabled,
            moviePilot.AniBtEnabled,
            moviePilot.Url,
            moviePilot.Username,
            moviePilot.HasSavedPassword,
            value =>
            {
                moviePilot.Enabled = value;
                SyncCalendarRows();
            },
            value => moviePilot.AniBtEnabled = value,
            value => moviePilot.Url = value,
            value => moviePilot.Username = value,
            value =>
            {
                // 空串＝把已存的清掉，不是「留空不动」—— 「留空则用已保存的那个」承诺在按钮那一边（测试时用
                // 存下来的），而一个用户主动清空的框该真的清掉。
                _moviePilotCredentials?.SetPassword(moviePilot, value);
                _moviePilotRow?.MarkPasswordSaved(moviePilot.HasSavedPassword);
            },
            Save,
            TestMoviePilotAsync);

        var connection = _moviePilotRow;
        card = new SettingSection(MoviePilotCategory, MoviePilotCategory,
            "接上你自己的 MoviePilot 服务来查缺集、订阅和搜资源；AniBT 番剧搜索与日历开关也可在此独立控制。",
            [connection]);
        var directSearch = new SettingToggleRow("直接按默认站点搜索",
            "开启后，搜索资源、字幕或其他版本时跳过选站。电影或电视剧有单独保存的站点时优先使用，否则使用默认搜索站点。",
            moviePilot.DirectSearchWithDefaultSites, value => moviePilot.DirectSearchWithDefaultSites = value, Save,
            after: null, canWrite: () => ReferenceEquals(_moviePilotRow, connection) && connection.SitesAvailable
                && _moviePilot is { Available: true });
        // 和默认站点一起收放。使用独立的设置行，搜索、读屏与焦点跟随当前可用的选项。
        connection.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(SettingMoviePilotRow.AniBtEnabled)) SyncAniBtDownloadCard();
            if (args.PropertyName != nameof(SettingMoviePilotRow.SitesAvailable)) return;
            if (connection.SitesAvailable)
            {
                directSearch.Reseed(moviePilot.DirectSearchWithDefaultSites);
                card.Rows.Insert(1, directSearch);
            }
            else card.Rows.Remove(directSearch);
        };
        SyncMoviePilotSites();
        SyncCalendarRows();
        return card;
    }

    /// <summary>
    /// 「默认搜索站点」那一截跟着连接状态走。刚建好卡时接一次；连接状态在页面上落定（测试成功、断线、
    /// 开关拨动）之后再来一次 —— 只有连接换了代次才重新 Attach，普通刷新只重读选择，不打断正在读的目录。
    /// </summary>
    private void SyncMoviePilotSites()
    {
        if (_moviePilotRow is null || _moviePilot is not { } service) return;
        _moviePilotRow.TwoFactorRequired = service.RequiresTwoFactor;
        if (!_moviePilotRow.TwoFactorRequired) _moviePilotRow.ClearOneTimeCode();
        if (service.Available && !_moviePilotRow.SearchSites.IsCurrentConnection)
            _moviePilotRow.SearchSites.Attach(service);
        _moviePilotRow.RefreshSites(service.Available);
    }

    /// <summary>设置页的活动期里连接状态变了：接入卡的站点行当场收放（见 <see cref="SyncMoviePilotSites"/>）。</summary>
    internal void RefreshMoviePilotSites()
    {
        SyncMoviePilotSites();
        SyncAniBtDownloadCard();
    }

    /// <summary>
    /// 「AniBT 下载」卡：AniBT 资源点下载后，确认框里预先选好的下载器与保存目录（2026-11-29 用户令）。
    /// 单独一张卡，不挤进已经很长的连接卡；连接不可用或 AniBT 关闭时整卡收起，值留在设置里。
    /// </summary>
    private SettingSection AniBtDownloadCard()
    {
        _aniBtDownloaderRow = null;
        _aniBtPathRow = null;
        _aniBtDownloadFact = null;
        _aniBtDownloadRowsStamp = "";
        _aniBtDownloadLoadedStamp = "";
        _aniBtDownloadFailedStamp = "";
        _aniBtDownloadCard = new SettingSection(MoviePilotCategory, "AniBT 下载",
            "AniBT 资源下载确认时预先选好下载器和保存目录；「默认下载器」和留空表示沿用 MoviePilot 的配置。",
            []);
        SyncAniBtDownloadCard();
        return _aniBtDownloadCard;
    }

    private void SyncAniBtDownloadCard()
    {
        var card = _aniBtDownloadCard;
        if (card is null) return;
        if (_moviePilot is not { Available: true } moviePilot || !Settings.MoviePilot.AniBtEnabled)
        {
            CancelAniBtDownloadLoad();
            _aniBtDownloaderRow = null;
            _aniBtPathRow = null;
            _aniBtDownloadFact = null;
            _aniBtDownloadRowsStamp = "";
            _aniBtDownloadLoadedStamp = "";
            _aniBtDownloadFailedStamp = "";
            card.Rows.Clear();
            return;
        }

        var stamp = moviePilot.ConnectionStamp;
        if (_aniBtDownloadRowsStamp != stamp)
        {
            BuildAniBtDownloadRows(moviePilot, stamp);
            _aniBtDownloadLoadedStamp = "";
            _aniBtDownloadFailedStamp = "";
        }

        var wanted = new List<SettingRow>(3);
        if (_aniBtDownloaderRow is { } downloader) wanted.Add(downloader);
        if (_aniBtPathRow is { } path) wanted.Add(path);
        if (_aniBtDownloadFact is { } fact) wanted.Add(fact);
        for (var index = card.Rows.Count - 1; index >= 0; index--)
        {
            if (!wanted.Contains(card.Rows[index])) card.Rows.RemoveAt(index);
        }
        foreach (var row in wanted)
        {
            if (!card.Rows.Contains(row)) card.Rows.Add(row);
        }

        if (_aniBtDownloadLoadedStamp != stamp && _aniBtDownloadFailedStamp != stamp)
            _ = LoadAniBtDownloadOptionsAsync(moviePilot, stamp);
    }
    private void BuildAniBtDownloadRows(MoviePilotService moviePilot, string stamp)
    {
        _aniBtDownloadRowsStamp = stamp;
        var preference = moviePilot.AniBtDownloadPreference();
        var downloaderChoices = AniBtDownloaderChoices(moviePilot, preference.Downloader, null);
        var selected = downloaderChoices.FirstOrDefault(choice => choice.Label == preference.Downloader)
            ?? downloaderChoices[0];
        _aniBtDownloaderRow = new SettingChoiceRow("默认下载器",
            "「默认下载器」表示沿用 MoviePilot 的下载器设置。", downloaderChoices, selected, Save,
            () => _aniBtDownloaderRow?.Restate("「默认下载器」表示沿用 MoviePilot 的下载器设置。"));
        _aniBtPathRow = new SettingTextRow("下载目录", AniBtPathNote(null), "自动", preference.SavePath,
            value =>
            {
                var trimmed = value.Trim();
                moviePilot.SetAniBtDownloadPreference(savePath: trimmed);
                return trimmed;
            }, Save);
    }

    private static List<SettingChoice> AniBtDownloaderChoices(MoviePilotService moviePilot, string saved,
        IReadOnlyList<string>? serverNames)
    {
        var choices = new List<SettingChoice>
        {
            new("默认下载器", () => moviePilot.SetAniBtDownloadPreference(downloader: ""))
        };
        var names = serverNames ?? (saved.Length > 0 ? new[] { saved } : Array.Empty<string>());
        foreach (var name in names)
            choices.Add(new(name, () => moviePilot.SetAniBtDownloadPreference(downloader: name)));
        return choices;
    }

    private static string AniBtPathNote(IReadOnlyList<string>? paths)
    {
        var note = UiText.Translate("留空表示使用 MoviePilot 的下载目录。");
        if (paths is null) return note;
        if (paths.Count == 0)
            return note + " " + UiText.Translate("MoviePilot 还没有配置下载目录，也可以直接填下载器上的绝对路径。");
        var known = string.Join("、", paths.Take(8)) + (paths.Count > 8 ? " 等" : "");
        return note + " " + UiText.Format("MoviePilot 上已有的目录：{0}。", known);
    }

    private async Task LoadAniBtDownloadOptionsAsync(MoviePilotService moviePilot, string stamp)
    {
        if (_aniBtDownloadLoadedStamp == stamp || _aniBtDownloadFailedStamp == stamp) return;
        if (_aniBtDownloadLoadingStamp == stamp) return;
        CancelAniBtDownloadLoad();

        var downloaderRow = _aniBtDownloaderRow;
        var pathRow = _aniBtPathRow;
        if (downloaderRow is null || pathRow is null) return;

        _aniBtDownloadLoad = new CancellationTokenSource();
        var token = _aniBtDownloadLoad.Token;
        _aniBtDownloadLoadingStamp = stamp;
        try
        {
            var choices = await moviePilot.DownloadChoicesAsync(token).ConfigureAwait(true);
            if (token.IsCancellationRequested || !_active || _disposed) return;
            if (!ReferenceEquals(downloaderRow, _aniBtDownloaderRow) || !ReferenceEquals(pathRow, _aniBtPathRow)) return;
            if (_aniBtDownloadRowsStamp != stamp || !ReferenceEquals(moviePilot, _moviePilot)
                || !moviePilot.IsCurrentConnection(stamp)) return;

            var saved = moviePilot.AniBtDownloadPreference().Downloader;
            var downloaderChoices = AniBtDownloaderChoices(moviePilot, saved, choices.Downloaders);
            var selected = downloaderChoices.FirstOrDefault(choice => choice.Label == saved) ?? downloaderChoices[0];
            downloaderRow.Fill(downloaderChoices, selected);
            downloaderRow.Restate(saved.Length > 0 && !choices.Downloaders.Contains(saved, StringComparer.Ordinal)
                ? UiText.Format("上次保存的下载器「{0}」已不在 MoviePilot 的下载器列表中；AniBT 下载会使用默认下载器。", saved)
                : "「默认下载器」表示沿用 MoviePilot 的下载器设置。");
            pathRow.Restate(AniBtPathNote(choices.Paths));

            _aniBtDownloadLoadedStamp = stamp;
            _aniBtDownloadFailedStamp = "";
            _aniBtDownloadFact = null;
            SyncAniBtDownloadCard();
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (token.IsCancellationRequested || !_active || _disposed) return;
            if (!ReferenceEquals(downloaderRow, _aniBtDownloaderRow) || !ReferenceEquals(pathRow, _aniBtPathRow)) return;
            if (!ReferenceEquals(moviePilot, _moviePilot) || !moviePilot.Available) return;
            _aniBtDownloadFailedStamp = stamp;
            _aniBtDownloadFact = new SettingFactRow("AniBT 下载选项",
                "MoviePilot 的下载器或保存目录没读回来；下载仍会使用已保存的默认值。", "", "重试", () =>
                {
                    _aniBtDownloadFailedStamp = "";
                    _aniBtDownloadLoadedStamp = "";
                    SyncAniBtDownloadCard();
                });
            Notify(UiText.Translate("读取 AniBT 下载选项失败"), Failure.Describe(error), InfoBarSeverity.Warning);
            SyncAniBtDownloadCard();
        }
        finally
        {
            if (_aniBtDownloadLoadingStamp == stamp) _aniBtDownloadLoadingStamp = "";
        }
    }

    private void CancelAniBtDownloadLoad()
    {
        _aniBtDownloadLoad?.Cancel();
        _aniBtDownloadLoad = null;
        _aniBtDownloadLoadingStamp = "";
    }

    /// <summary>测试已保存的当前配置，共享连接状态；只记录测试时间，不替用户打开功能开关。</summary>
    private async Task<string> TestMoviePilotAsync(CancellationToken cancellationToken)
    {
        if (_moviePilot is null) throw new InvalidOperationException(UiText.Translate("设置页还没准备好，稍后再试"));

        var moviePilot = Settings.MoviePilot;
        var code = _moviePilotRow is { TwoFactorRequired: true } row ? row.OneTimeCode : null;
        var status = await _moviePilot.TestConnectionAsync(cancellationToken, code).ConfigureAwait(true);
        cancellationToken.ThrowIfCancellationRequested();
        moviePilot.LastUserName = moviePilot.Username.Trim();
        moviePilot.LastConnected = DateTimeOffset.Now;

        Save();

        var servers = status.MediaServers.Count > 0 ? string.Join(", ", status.MediaServers) : UiText.Translate("无");
        var downloaders = status.Downloaders.Count > 0 ? string.Join(", ", status.Downloaders) : UiText.Translate("无");

        return UiText.Format("连接成功：MoviePilot {0}", status.Version)
            + (status.OperatingSystem.Length > 0 ? $"（{status.OperatingSystem}）" : "")
            + "\n" + UiText.Format("已连的媒体服务器：{0}", servers)
            + "\n" + UiText.Format("已连的下载器：{0}", downloaders);
    }

    // ── 截图保存目录 ──────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// 截图往哪儿落 —— <see cref="AppPaths.ResolveScreenshotDirectory"/> 的那一句答案：设置里填了的（清掉
    /// 引号空白、展开成绝对）就是它，空着就是装机落点。没有 <see cref="_paths"/>（测试路径）时兜底也是空，
    /// 调用方各有空串的走法。
    /// </summary>
    private string ScreenshotDirectory() =>
        AppPaths.ResolveScreenshotDirectory(Settings.Mpv.ScreenshotDirectory, _paths?.ScreenshotDirectory) ?? "";

    /// <summary>
    /// 截图保存目录动过了，把两处「印着它」的地方当场带上：关于卡那行读数（不重开设置窗口，屏上说的也得是
    /// 新目录），和正播着的那一部 —— mpv 的 <c>screenshot-directory</c> 属性，下一张截图起就落进新目录，
    /// 画面菜单副标题里展开的也是它。推送没接上（测试路径）就略过；推送本身没有可败之处（<c>PlaybackService</c>
    /// 里裹着 try），同 <see cref="_pushSubtitleStyle"/> 的调法一样不另设防。
    /// </summary>
    private void AnnounceScreenshotDirectory()
    {
        var directory = ScreenshotDirectory();
        if (_screenshotFact is { } fact) fact.Value = directory;
        if (directory.Length > 0) _ = _pushScreenshotDirectory?.Invoke(directory);
    }

    /// <summary>
    /// 关于卡四个目录共用这一条打开入口。建目录也归 launcher，只调用一次；磁盘或启动失败由页面提示。
    /// 放进 Task 承接按钮动作，目录访问不阻塞 UI，失败回来仍在 UI 上更新通知。
    /// </summary>
    private async Task OpenDirectoryAsync(string directory)
    {
        if (_launcher is not { } launcher || string.IsNullOrWhiteSpace(directory)) return;

        try
        {
            await Task.Run(() => launcher.OpenFolder(directory)).ConfigureAwait(true);
        }
        catch (Exception error) { Report(UiText.Translate("打开目录失败"), error); }
    }

    // ── 检查新版本 ────────────────────────────────────────────────────────────────────────────────────

    // 在设置窗口显示结果，手动检查也允许查看预发布和渠道未确认的版本。
    private async Task CheckForUpdatesAsync()
    {
        if (!_active || _disposed || _updates is null || _updateRow is null || _updateCheck is not null) return;

        using var check = _updateCheck = new CancellationTokenSource();
        var row = _updateRow;
        try
        {
            UpdateChanged?.Invoke(null);
            row.Value = UiText.Translate(UpdateNotice.Checking);
            var current = new Version(AppIdentity.Version);
            var release = await _updates.FindNewerAsync(current, check.Token).ConfigureAwait(true);
            if (check.IsCancellationRequested || !ReferenceEquals(row, _updateRow)) return;

            row.Value = release is null ? UiText.Format("已是最新版本（{0}）", current.ToString(3))
                : UiText.Format(UpdateNotice.FoundFormatOf(release), release.VersionText);
            if (release is not null) UpdateChanged?.Invoke(release);
        }
        catch (Exception error)
        {
            if (check.IsCancellationRequested || !ReferenceEquals(row, _updateRow)) return;
            row.Value = UiText.Translate(UpdateNotice.Failed);
            Report(UiText.Translate("检查更新失败"), error);
        }
        finally
        {
            if (_updateCheck == check) _updateCheck = null;
        }
    }

    private void CancelUpdateCheck()
    {
        if (_updateCheck is { } check)
        {
            _updateCheck = null;
            check.Cancel();
            if (_updateRow is not null) _updateRow.Value = "";
        }
        UpdateChanged?.Invoke(null);
    }

    /// <summary>
    /// 关于：这份程序是哪一版、拿哪个内核在放、它的东西放在磁盘上哪儿。
    /// <para>
    /// 在这张卡之前，版本号只写进日志和自检报告 —— 界面上一次都没出现过，所以「你用的是哪一版」这句话答不上来；
    /// 而设置文件和缓存目录也没有一处能一键打开（诊断页那颗按钮只开日志）。三行读数由 Core 那边算
    /// （<see cref="AboutFacts"/>，读不到就明说读不到），四行目录各带一颗按钮。
    /// </para>
    /// <para>
    /// 没有 <see cref="AppPaths"/> 或者打不开资源管理器的时候（测试和自检的那一路）这张卡照旧建出来，只是那四颗
    /// 按钮不画：一张空卡比一张会抛的卡好，而「这一版是哪一版」不该因为拿不到路径就说不出来。
    /// </para>
    /// </summary>
    private IReadOnlyList<SettingSection> AboutSections()
    {
        var home = AppContext.BaseDirectory;

        // 三行读数不带说明行（他 2026-09-14：「不要显示这些字」）。原来那三句 ——「改动记在 PROGRESS.md 里，
        // 版本号不随每次改动走」「这份 exe 落到磁盘上的时间」「这个文件的版本不要换」—— 是写给做这个程序的
        // 人看的：它们讲的是版本号怎么走、构建时间取的是哪个时间、那个 dll 的版本为什么别动，不是读这张卡
        // 的人关心的事。规矩没丢，它们本来就在别处（版本号在 Directory.Build.props 与 PROGRESS.md，
        // 构建时间的取法在 AboutFacts.BuiltAt 的注释里）。
        // 底下四行目录的说明留着：那几句说的是「点开这颗按钮会看到什么」，本来就是给用它的人读的。
        var infoRows = new List<SettingRow>
        {
            Fact("客户端版本", null, AboutFacts.Client),
            Fact("构建时间", null, AboutFacts.BuiltAt(Path.Combine(home, "Momoka.exe"))),
            Fact("播放内核", null, AboutFacts.PlaybackCore(home)),
            Fact(AboutFacts.StarLabel, "你的 Star 是对项目的支持，谢谢！", "", "去 GitHub 点星", () => _launcher?.OpenUrl(AboutFacts.ProjectUrl)),
            // 遇到问题去哪儿说（用户令 2026-11-28「在设置关于中新增一个问题反馈栏」）。和点星那一行同一个形状：
            // 只把默认浏览器叫到本项目的 Issues 页，不带版本号、日志或任何本机信息过去 —— 带什么由用户自己决定。
            Fact(AboutFacts.FeedbackLabel,
                "遇到问题或有功能建议，可以到 GitHub 提交一个 Issue；附上版本号、复现步骤和预期结果，能更快定位", "",
                "去 GitHub 反馈", () => _launcher?.OpenUrl(AboutFacts.IssuesUrl))
        };

        // 「在设置中新增开启应用后自动检查有没有新版本的功能」。开关和下面那颗手动按钮是同一件事的两半：
        // 开关管「以后每次启动留意一下」，手动管「现在就知道结果」。装机默认开（用户令 2026-10-14），
        // 关掉就不再联网检查 —— 这一格是那件事唯一的开关。拨一下下一次启动生效，不在这里顺手查一次。
        var updateRows = new List<SettingRow>
        {
            Toggle(UpdateNotice.ToggleLabel,
                "启动时检查正式版更新，发现新版后在顶部横幅显示下载链接。关闭后启动时不再联网检查。下次启动生效。",
                () => Settings.Ui.AutoCheckUpdates,
                value => Settings.Ui.AutoCheckUpdates = value)
        };

        // 手动那一颗：和开关无关，用户按的，开关关着也照样查。行握着（_updateRow），按完当场改它那一行读数。
        // 单列一句 Add 而不是写进上面的初始化器：那里出现一个赋值，整个大括号会被当成对象初始化器。
        CancelUpdateCheck();
        _updateRow = Fact(UpdateNotice.RowLabel,
            "检查结果显示在这里。发现新版后，可从顶部横幅打开下载页。关闭自动检查后仍可手动检查。",
            "", "检查更新", () => _ = CheckForUpdatesAsync());
        updateRows.Add(_updateRow);

        var fileRows = new List<SettingRow>();
        if (_paths is { } paths)
        {
            fileRows.Add(Fact("设置文件", "所有设置都在这一份 JSON 里，token 是 DPAPI 包过的", paths.SettingsFile,
                "打开所在文件夹", () => _ = OpenDirectoryAsync(paths.Root)));
            fileRows.Add(Fact("日志目录", "自检报告和界面树也在这儿", paths.LogDirectory,
                "打开", () => _ = OpenDirectoryAsync(paths.LogDirectory)));
            fileRows.Add(Fact("缓存目录", "海报和着色器缓存，删掉不会丢设置", Path.GetDirectoryName(paths.ImageCacheDirectory) ?? paths.Root,
                "打开", () => _ = OpenDirectoryAsync(Path.GetDirectoryName(paths.ImageCacheDirectory) ?? paths.Root)));

            // 播放器右键菜单 → 截图 的落点。这一行不是装饰：截图这个功能从前根本没做，理由正是
            // 「--no-config 之下没有 screenshot-directory，文件会落到 exe 旁边而不告诉用户」——
            // 所以「告诉用户落在哪儿」和截图本身是同一件事的两半。2026-09-29 起这个落点跟着设置走
            // （「截图保存目录」那一行，2026-10-11 起住播放行为分类的截图分区卡），这一行握在
            // _screenshotFact 上，那头一改它当场换。
            _screenshotFact = Fact("截图目录", "播放器右键菜单 →「截屏」存到这儿，文件名是片名、播放时间和序号",
                ScreenshotDirectory(), "打开", () => _ = OpenDirectoryAsync(ScreenshotDirectory()));
            fileRows.Add(_screenshotFact);
        }

        // 图片缓存 2026-10-20 从「服务器」页与「界面」卡搬进关于：它是这台机器上的痕迹，不是某台服务器的属性。
        // 读数握在行上，清空之后当场重数；上限行同样握着，自检靠它验证设置文档与图片仓库之间那根绳子。
        _imageCache = Fact("图片缓存",
            "海报和剧照已经下载到本机的部分；清除后下次浏览会重新下载，不影响服务器、账号和任何设置",
            "正在统计…", "清除", () => _ = ClearImageCacheAsync());
        fileRows.Add(_imageCache);

        ImageBudget = Number("图片缓存上限（MB）",
            Emby.ImageCachePolicy.MinMegabytes,
            Emby.ImageCachePolicy.MaxMegabytes,
            () => Settings.Ui.ImageCacheMegabytes,
            value => Settings.Ui.ImageCacheMegabytes = value,
            UiText.Format("海报和剧照在磁盘上最多占多少，装机是 {0} MB。这一行是填进去的，不是用箭头拨的；填小了当场就会把最久没看过的那些删到新上限以下。",
                Emby.ImageCachePolicy.DefaultMegabytes),
            after: () => ShellPrefs.ApplyImageBudget(Settings.Ui));
        fileRows.Add(ImageBudget);

        // 「把恢复默认设置移动到关于中，在关于中新增配置文件备份和恢复配置的功能」（用户令 2026-09-24）。三行都是
        // 动作行：只有标签、说明和一颗按钮，没有值（Value 空 → SettingFactRow.ValueVisibility 收起那一行）。三件事
        // 都只碰「偏好设置」那一摊，判据在 Core 的 SettingsPreferences —— 服务器、账号、登录状态和窗口位置一个字
        // 不动。破坏性的「恢复默认设置」摆在最末，是从上读到下的人最后才遇到的东西（同它从前在左边名单末尾那会儿）。
        // 备份 / 恢复配置要弹文件框，文件框由页面交进来（UseFilePickers）；没有页面（测试路径）时那两颗按下去
        // 什么都不发生，恢复默认仍能走（它只用确认框，不用文件框）。
        var backupRows = new List<SettingRow>
        {
            Fact("备份配置文件",
                "把偏好设置（播放、字幕、画质、音频、快捷键、主题、界面等）导出成一个文件；不含服务器、账号和登录信息，"
                    + "可以带到别的机器或重装之后用来恢复", "",
                "备份到文件…", () => _ = BackupAsync()),
            Fact("恢复配置",
                "从之前备份的文件里读回偏好设置，覆盖当前这些设置。服务器、账号和登录不受影响；这一步不能撤销", "",
                "从文件恢复…", () => _ = RestoreFromFileAsync()),
            Fact("恢复默认设置",
                "把设置页管的每一项改回装机时的样子。服务器、账号、登录状态和窗口位置都不动；这一步不能撤销", "",
                "恢复默认", () => _ = RestoreDefaultsAsync())
        };

        // 2026-10-27 拆卡（用户令「其他页也拆一下」）：关于原来一张卡十六行，版本号、检查更新、磁盘位置、
        // 备份恢复四件事混在一起。现在六张卡（2026-11-16 按「设置中的开机自启移动到关于中」新增「启动」，
        // 2026-11-18 按「在设置关于中新增代理服务器」新增「网络」），破坏性的「恢复默认设置」仍在最后一行的最后。
        // 「启动」紧挨着「更新」：两件都是启动时的行为；「网络」在「更新」后面 —— 两件都是出门的事。
        return
        [
            new SettingSection("关于", "关于",
                "查看客户端版本、构建时间、播放内核、问题反馈入口与项目 GitHub 主页。", infoRows),
            .. StartupSections(),
            new SettingSection("关于", "更新",
                "启动时要不要顺路问一句有没有新版本，以及现在就想知道结果时按这里。", updateRows),
            .. NetworkSections(),
            new SettingSection("关于", "文件与缓存",
                "设置、日志、缓存和截图在这台机器上的位置，以及海报缓存占了多少地方。", fileRows),
            new SettingSection("关于", "备份与恢复",
                "把偏好设置导出带走，或者从备份里读回来；恢复默认只动设置页管的那些项。", backupRows)
        ];
    }

    /// <summary>
    /// 关于分类里的「网络」卡（2026-11-18 用户令「在设置关于中新增代理服务器，用于刮削和播放油管视频」）。
    /// <para>
    /// 详情页的 YouTube 预告、AniBT 和 Bangumi 查询共用这项代理设置。
    /// </para>
    /// <para>
    /// YouTube 下次创建 WebView2 环境时、AniBT 和 Bangumi 下次查询时读取新值。
    /// 归一化在 <see cref="ProxyEndpoint.Normalize"/>，认得出的地址整理成
    /// <c>scheme://host:port</c>，认不出的原样留着但不生效。
    /// </para>
    /// </summary>
    private IReadOnlyList<SettingSection> NetworkSections()
    {
        var network = Settings.Network;
        return
        [
            new SettingSection("关于", "网络",
                "设置 Momoka 连接 YouTube、AniBT 和 Bangumi 时使用的代理。",
                [
                    new SettingTextRow("代理服务器",
                        "用于 YouTube 预告、AniBT 搜索和 Bangumi 评分。支持 HTTP(S)、SOCKS5、SOCKS5H，留空时跟随系统代理。",
                        "http://127.0.0.1:8686",
                        network.ProxyServer,
                        typed =>
                        {
                            var value = ProxyEndpoint.Normalize(typed);
                            network.ProxyServer = value;
                            return value;
                        },
                        Save)
                ])
        ];
    }
}
