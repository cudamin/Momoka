using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Mpv;
using Momoka.Playback;
using Momoka.Shell.Localization;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

/// <summary>
/// Player flyouts including 选集, 版本, 码率, 音轨, 字幕, 倍速 and 画面.
/// <para>
/// All of them are built as they open rather than declared in XAML, because every row of every one of them
/// shows a current value — which episode is playing, which version of the file is on screen, which track mpv
/// picked, the delay the keys left, the shader group in force. A menu declared once would be a menu that went
/// stale on the first change.
/// </para>
/// <para>
/// Each row's click does exactly one thing: call the view model. Which episode comes next, what a track
/// choice means to mpv, whether 跳过 asks or acts — none of that is decided here. 画面 is one step
/// further removed: its rows come from <see cref="PlayerMenuCatalog"/>, a table in Core, so the whole
/// menu is a fold over data.
/// </para>
/// </summary>
public sealed partial class PlayerPage
{
    /// <summary>
    /// The 画面菜单 rows that can show a tick, paired with their catalogue node, collected as the menu is built
    /// once. <see cref="RefreshPictureChecksAsync"/> walks this on every open to set each tick from mpv.
    /// </summary>
    private readonly List<(MenuFlyoutItem Item, PlayerMenuNode Node)> _pictureChecks = [];

    /// <summary>
    /// The catalogue rows that show a shortcut in their right-hand column, collected as the menu is built once.
    /// The text is refreshed on every open rather than written at build time, because 设置 can rebind a key
    /// while the film keeps playing — a hint frozen at build time would keep naming the old key.
    /// </summary>
    private readonly List<(MenuFlyoutItem Item, PlayerMenuNode Node)> _pictureShortcuts = [];

    private void OpenSelectionMenu(string action)
    {
        if (!CanHandlePlaybackShortcuts || !ViewModel.PictureInHostWindow
            || !ViewModel.SelectionMenus.CanOpen(action)) return;
        // 控制条淡出后会折叠并拒绝焦点。先恢复布局，窄窗仍收起按钮时用底栏定位。
        if (_chrome.WakeFully(Now)) Render();
        UpdateLayout();
        if (action == "open-danmaku-menu")
        {
            DanmakuButton.Focus(FocusState.Keyboard);
            OpenDanmakuPanel();
            return;
        }
        Control speedControl = SpeedStrip.Visibility == Visibility.Visible ? InlineSpeedSlider : SpeedButton;
        (Control Button, MenuFlyout Menu) picker = action switch
        {
            "open-subtitle-menu" => (SubtitleButton, SubtitleMenu),
            "open-episode-menu" => (EpisodeButton, EpisodeMenu),
            "open-audio-menu" => (AudioButton, AudioMenu),
            "open-chapter-menu" => (ChapterButton, ChapterMenu),
            "open-version-menu" => (VersionButton, VersionMenu),
            "open-speed-menu" => (speedControl, BuildSpeedMenu()),
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };
        var (button, menu) = picker;
        FrameworkElement anchor = button.Visibility == Visibility.Visible && button.Focus(FocusState.Keyboard) ? button : Bar;
        if (menu == _speedMenu) FitMenuToWindow(menu, anchor);
        menu.ShowAt(anchor, new FlyoutShowOptions { ShowMode = FlyoutShowMode.Standard });
    }

    // ---- 选集 --------------------------------------------------------------------

    /// <summary>
    /// 把这个菜单的高度收到「锚点上方那点余地」之内（2026-11-03 用户令「集列表菜单不要跑到窗口外面，要始终
    /// 保持在窗口内」）。
    /// <para>
    /// 为什么不换一种弹层：这一版框架（WinUI 2.3.9）的 <c>MenuFlyout</c> 是**窗口化弹层** —— 亚克力要一个
    /// 自己的 HWND 去采桌面，代价是它不受 <c>XamlRoot</c> 边界约束，而 <c>MenuFlyoutPresenter</c> 默认不限高。
    /// 二十几集的列表在 720 高的窗口里必然从顶边顶出去；换成非窗口化弹层是能夹住，但那样第 3 条要的亚克力
    /// 就没了。给它一条 <c>MaxHeight</c> 是两边都要得成的做法：presenter 模板里本来就有
    /// <c>ScrollViewer</c>，超出的行改成滚动，菜单位置仍是「贴着按钮往上开」。
    /// </para>
    /// <para>
    /// 样式必须在 <c>Opening</c> 里换：presenter 是这之后才按 <c>MenuFlyoutPresenterStyle</c> 建的，而且要先
    /// 量出锚点位置才算得出上限。每次打开重建一支（<c>BasedOn</c> 页面里那支亚克力样式）而不是改同一支 ——
    /// 已经用过的 <c>Style</c> 是封的。量不出来（自检直接在收起状态下调 <c>Opening</c>、窗口还没有尺寸）时
    /// 一件事都不做，退回框架默认的不限高。
    /// </para>
    /// </summary>
    private void FitMenuToWindow(MenuFlyout menu, FrameworkElement anchor)
    {
        if (XamlRoot is null || Root.ActualHeight <= 0) return;

        var origin = anchor.TransformToVisual(Root).TransformPoint(new Windows.Foundation.Point(0, 0));
        var max = PlayerMenuFit.MaxHeight(origin.Y, Root.ActualHeight);
        if (!double.IsFinite(max) || max <= 0) return;

        if (Resources["PlayerMenuPresenterStyle"] is not Style based) return;

        var style = new Style(typeof(MenuFlyoutPresenter)) { BasedOn = based };
        style.Setters.Add(new Setter(FrameworkElement.MaxHeightProperty, max));
        menu.MenuFlyoutPresenterStyle = style;
    }

    private void OnEpisodeMenuOpening(object sender, object e)
    {
        if (!Attached) return;

        FitMenuToWindow(EpisodeMenu, EpisodeButton.Visibility == Visibility.Visible ? EpisodeButton : Bar);
        EpisodeMenu.Items.Clear();

        if (ViewModel.Episodes.Count == 0)
        {
            EpisodeMenu.Items.Add(new MenuFlyoutItem { Text = UiText.Translate("没有可选的单集"), IsEnabled = false });
            return;
        }

        var context = ViewModel.CaptureInteraction();
        foreach (var episode in ViewModel.Episodes)
        {
            // No GroupName, deliberately: the menu is rebuilt on every open, so a group would accumulate
            // the items of every previous build and only the newest set would be radio-exclusive.
            var row = new RadioMenuFlyoutItem
            {
                Text = EpisodeNavigation.HasMultipleSources(ViewModel.Episodes)
                    ? ViewModel.EpisodeMenuLabel(episode) : EpisodeLabel(episode),
                IsChecked = string.Equals(episode.IdentityKey, ViewModel.PlayingItemKey, StringComparison.Ordinal),
                Tag = episode
            };

            if (episode.UserData?.Played == true) row.KeyboardAcceleratorTextOverride = UiText.Translate("已看");

            row.Click += (source, args) =>
            {
                if (Attached && ViewModel.IsCurrentInteraction(context)
                    && source is MenuFlyoutItem { Tag: EmbyItem picked }) ViewModel.SwitchEpisode(picked);
            };

            EpisodeMenu.Items.Add(row);
        }
    }

    private static string EpisodeLabel(EmbyItem episode)
    {
        var code = episode.EpisodeCode;
        return code.Length > 0 ? $"{code}  {episode.Name}" : episode.Name;
    }

    // ---- 版本 --------------------------------------------------------------------

    /// <summary>
    /// 版本: 这个条目的其他文件 —— 4K HDR、1080p、导演剪辑版 —— 正在放的那一版打着勾。
    /// <para>
    /// 每次打开都重建，理由和其他几个菜单一样：哪一行该打勾，换过版就变了。
    /// </para>
    /// <para>
    /// 只在条目的媒体源多于一条时这个按钮才在屏上（<see cref="PlayerViewModel.VersionControlsVisibility"/>），
    /// 所以「一行版本都没有」这一支只在自检里走到（没在播，也就没有条目）—— 它照样得建出一行来，
    /// 否则自检报告里那个菜单会是空的，而空菜单和坏菜单在报告里长得一样。
    /// </para>
    /// </summary>
    private void OnVersionMenuOpening(object sender, object e)
    {
        if (!Attached) return;

        VersionMenu.Items.Clear();

        var versions = ViewModel.Versions;
        if (versions.Count == 0)
        {
            VersionMenu.Items.Add(new MenuFlyoutItem { Text = UiText.Translate("没有可切换的版本"), IsEnabled = false });
            return;
        }

        var context = ViewModel.CaptureInteraction();
        foreach (var source in versions)
        {
            var row = new RadioMenuFlyoutItem
            {
                Text = ViewModel.VersionLabel(source),
                IsChecked = ViewModel.IsPlayingVersion(source),
                Tag = source
            };

            // 右边那列暗字是这份文件到底是什么。详情页那个媒体源下拉只报名字（「媒体源的选项太长了」），
            // 因为名字旁边那张媒体信息表已经把画质写全了；播放页没有那张表，而两个版本可以重名，
            // 所以画质在这里必须跟着——用的是两个轨道菜单同一列。
            if (source.ToQualityLabel() is { Length: > 0 } quality) row.KeyboardAcceleratorTextOverride = quality;

            row.Click += (clicked, _) =>
            {
                if (Attached && ViewModel.IsCurrentInteraction(context)
                    && clicked is MenuFlyoutItem { Tag: MediaSource picked }) ViewModel.SwitchVersion(picked);
            };

            VersionMenu.Items.Add(row);
        }
    }

    private void OnBitrateMenuOpening(object sender, object e)
    {
        BitrateMenu.Items.Clear();
        if (!Attached || !ViewModel.Bitrates.Visible) return;
        FitMenuToWindow(BitrateMenu, BitrateButton);
        var context = ViewModel.CaptureInteraction();
        var group = "bitrate-" + Guid.NewGuid().ToString("N");
        foreach (var choice in ViewModel.Bitrates.Rows)
        {
            var row = new RadioMenuFlyoutItem
            {
                Text = choice.Label,
                GroupName = group,
                IsChecked = choice.Selected,
                Name = choice.Quality is { } quality ? $"Bitrate_{quality.Height}_{quality.Bitrate}" : "BitrateOriginal"
            };
            row.Click += (_, _) =>
            {
                if (Attached && ViewModel.IsCurrentInteraction(context)) ViewModel.Bitrates.Select(choice);
            };
            BitrateMenu.Items.Add(row);
        }
    }

    // ---- 音轨 / 字幕 --------------------------------------------------------------

    private void OnAudioMenuOpening(object sender, object e)
    {
        if (!Attached) return;

        AudioMenu.Items.Clear();
        FillTrackMenu(AudioMenu, track => track.IsAudio, audio: true, offRow: null);
    }

    private void OnSubtitleMenuOpening(object sender, object e)
    {
        if (!Attached) return;

        SubtitleMenu.Items.Clear();
        FillTrackMenu(SubtitleMenu, track => track.IsSubtitle, audio: false, offRow: UiText.Translate("关闭字幕"));
    }

    /// <summary>
    /// Fills one track picker. The technical half of a row — codec, channels, bitrate — goes in
    /// <c>KeyboardAcceleratorTextOverride</c>, which the framework draws right-aligned and dimmed: it is
    /// the only two-column menu row WinUI offers, and it is what tells three Chinese audio tracks apart.
    /// </summary>
    private void FillTrackMenu(MenuFlyout menu, Func<MpvTrack, bool> match, bool audio, string? offRow)
    {
        var tracks = ViewModel.Tracks.Where(match).ToList();
        var context = ViewModel.CaptureInteraction();

        if (offRow is not null)
        {
            var off = new RadioMenuFlyoutItem
            {
                Text = offRow,
                IsChecked = tracks.All(track => !track.Selected || track.MainSelection == 1)
            };
            off.Click += (_, _) =>
            {
                if (Attached && ViewModel.IsCurrentInteraction(context)) ViewModel.SelectTrack(audio, null);
            };
            menu.Items.Add(off);

            if (tracks.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
        }

        if (tracks.Count == 0)
        {
            menu.Items.Add(new MenuFlyoutItem { Text = UiText.Translate("正在读取轨道…"), IsEnabled = false });
            return;
        }

        foreach (var track in tracks)
        {
            var row = new RadioMenuFlyoutItem
            {
                Text = track.DisplayName.Length > 0 ? track.DisplayName : UiText.Format("轨道 {0}", track.Id),
                IsChecked = track.Selected && (audio || track.MainSelection != 1),
                Tag = track.Id
            };

            if (track.DisplayDetail.Length > 0) row.KeyboardAcceleratorTextOverride = track.DisplayDetail;

            row.Click += (source, _) =>
            {
                if (Attached && ViewModel.IsCurrentInteraction(context)
                    && source is MenuFlyoutItem { Tag: int id }) ViewModel.SelectTrack(audio, id);
            };

            menu.Items.Add(row);
        }
    }

    // 鼠标继续操作倍速尺和窄窗轮盘。键盘入口用原生单选菜单，方向键只移动焦点，确认时才改速。
    private readonly MenuFlyout _speedMenu = new() { Placement = FlyoutPlacementMode.Top };

    private MenuFlyout BuildSpeedMenu()
    {
        _speedMenu.Items.Clear();
        _speedMenu.MenuFlyoutPresenterStyle = (Style)Resources["PlayerMenuPresenterStyle"];
        var context = ViewModel.CaptureInteraction();
        foreach (var speed in ViewModel.SelectionMenus.SpeedChoices())
        {
            var row = new RadioMenuFlyoutItem { Text = WheelTickText(speed), Tag = speed, IsChecked = speed == ViewModel.SpeedValue };
            row.Click += (_, _) =>
            {
                if (Attached && ViewModel.IsCurrentInteraction(context)) ViewModel.SetSpeed(speed);
            };
            _speedMenu.Items.Add(row);
        }
        return _speedMenu;
    }

    // ---- ⚙更多 -------------------------------------------------------------------
    //
    // 2026-09-27 晚用户令「移除集成模式右下角的更多按钮」：右下那颗按钮（`MoreButton`）与控制条上它挂的
    // 那个 `MoreMenu` 一起摘掉了。**菜单本体没有跟着删** —— 着色器三档、跳过片头/片尾、自动连播、
    // 播放信息这几行只有这一处入口，删按钮不等于删功能。整棵拼装仍是「每次打开现算」（每行都显当前值）。
    // 2026-11-20 用户令「移到导航里」后，非前台窗口的画面单击开关从这一棵挪进了 Core 目录的
    // 「导航」组，跟着目录一起建、一起打勾、一起显示快捷键。
    //
    // ⚠️ 这一棵挂在右键画面菜单上（见 `OnPictureMenuOpening`）：2026-09-27 晚右下角那颗「更多」按钮撤掉时，
    // 它是整页唯一的入口，于是整棵并进右键菜单 —— 着色器三档、跳过片头/片尾、自动连播、
    // 播放信息落在画面目录之后，由一条分隔线隔开。`ProbePictureMenu` 按目录算期望行数，那一条的计数已同步
    // 把这一棵数进去（见该处的注释）。
    //
    // 2026-09-29 用户令「删掉右键菜单里的这些」（截图从「片段循环」下面那条线拍到「选集…」）：跟控制条
    // 和键盘重复的那一整块摘掉了 —— 播放/暂停、统计、上一章节、下一章节、章节、音轨…、字幕…、播放速度…、
    // 上一集、下一集、选集…。这些都另有入口（空格、统计钮、PageUp/PageDown、章节钮、音轨/字幕/倍速/选集
    // 钮、P/N），摘掉不等于删功能。当时版本… 不在截图里，照旧留下；2026-12-11 用户令「去掉播放页面右键
    // 菜单中的 版本 按钮」后它也摘掉了 —— 控制条上那颗版本按钮仍是入口，摘掉不等于删功能。画面目录里的
    // 片段循环是它在集成模式里唯一的入口，也不动。
    //
    // 2026-12-12 用户令「删除右键菜单中的字幕栏」，当天看过独占模式那份完整字幕菜单之后改口：「搜索与下载
    // 字幕不删除，技能模式（集成模式）参考独占模式补全功能」，随后点名要把「偶发功能显示不全」修掉。
    // 于是整组「字幕」留在目录里，两行宿主动作（查看当前字幕内容、搜索与下载字幕）也照旧挂在它尾部
    // （见 PlayerViewModel.BuildCurrentMenu）；两条管线读同一棵树，独占侧不需要另改。
    // 真正要修的是**偶发缺行**：菜单 Opening 里等不了读数，第一次右键建出来的是「一条读数都没有」的那一版
    // —— 每个带 ${property} 的行都被筛掉，字幕栏只剩两行宿主入口；而原判据「子菜单展开就不重建」会让这一版
    // 一直挂到菜单关掉。判据搬到 Core 的 PlayerMenuRefresh（冷建的那一版即使子菜单展开也重建），开播/换片
    // 时还会先预热一次读数（见 WarmPictureReadingsAsync）。

    /// <summary>
    /// 更多: the rows that have no other entrance. Built on every open rather than kept in XAML, because
    /// every row of it shows a current value — the shader group in force, the setting that decides what
    /// 跳过 does.
    /// <para>
    /// 2026-09-27 晚独立的那颗按钮撤下之后，这一棵拼进的是右键画面菜单（<paramref name="menu"/>），
    /// 不再是控制条右下角那颗 `MoreButton` 挂的浮层。2026-09-29 起它不再带跟控制条重复的那一排
    /// （播放/暂停到选集…，见上）；2026-12-11 起版本… 也不再拼进来（用户令「去掉播放页面右键菜单中的
    /// 版本 按钮」，控制条那颗版本按钮仍是入口），于是这一棵里没有还需要锚点的子浮层，参数只剩菜单本身。
    /// </para>
    /// <para>
    /// 2026-09-29 用户令「统一独占模式和集成模式的右键菜单选项」：这一棵在独占模式有了同款 ——
    /// <c>PlayerViewModel.PushPictureMenuAsync</c> 把同一批行（着色器、跳过片头片尾、自动播放
    /// 下一集、播放信息…）按同一次序拼进推给 uosc 的菜单。两处各是各的
    /// UI 栈（这边 XAML 行，那边 uosc 菜单行），但行集、次序与文案必须一致 —— 改这边任何一行，那边要跟上，
    /// 反过来也一样。「导航」组的行不在这棵里，它由 Core 目录统一拼给两条管线。
    /// </para>
    /// </summary>
    private void OnMoreMenuOpening(MenuFlyout menu)
    {
        if (!Attached) return;

        menu.Items.Clear();
        menu.Items.Add(BuildShaderMenu());
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(BuildSkipMenu());
        menu.Items.Add(BuildAutoPlayRow());
        menu.Items.Add(new MenuFlyoutSeparator());

        // 这一行也有一份快捷键（Ctrl+I），与目录行同一条取法 —— 重绑后右列跟着走。
        var info = new MenuFlyoutItem
        {
            Text = UiText.Translate("播放信息…"),
            KeyboardAcceleratorTextOverride = PlayerMenuCatalog
                .ShortcutTexts(ViewModel.ShortcutBindings)
                .GetValueOrDefault(PlayerMenuCatalog.PlaybackInfoShortcut)
        };
        info.Click += (_, _) => _ = ShowMediaInfoAsync();
        menu.Items.Add(info);

        // 两条管线都将设置入口收进「播放设置」，名称与次序共用 Core 那张表。
        // 子项仍走 ViewModel.RequestSettings，由外壳打开对应设置卡。
        menu.Items.Add(new MenuFlyoutSeparator());
        var settings = new MenuFlyoutSubItem { Text = UiText.Translate(PlayerSettingsLinks.MenuLabel), Name = "PlaybackSettingsMenu" };
        foreach (var link in PlayerSettingsLinks.Available(ViewModel.DanmakuSettingsAvailable))
        {
            var row = new MenuFlyoutItem { Text = UiText.Translate(link.Label), Tag = link, Name = $"PlaybackSettings_{link.Token}" };
            row.Click += OnPictureSettingsRow;
            settings.Items.Add(row);
        }
        menu.Items.Add(settings);
    }

    /// <summary>
    /// 点了「播放设置」中的设置入口：把这一行交给 view model，由外壳开设置窗口。
    /// <para>
    /// 命名方法而不是就地写一个 lambda，是为了自检能点到同一下（<c>ClickPictureSettingsRow</c>）——
    /// 那一条读数要的是「按真菜单行的真处理器会发生什么」，不是自检另起一句等价的话。
    /// </para>
    /// </summary>
    private void OnPictureSettingsRow(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem { Tag: PlayerSettingsLink picked }) return;
        if (picked.Token == "danmaku" && !ViewModel.DanmakuSettingsAvailable) return;
        ViewModel.RequestSettings(picked);
    }

    private MenuFlyoutSubItem BuildShaderMenu()
    {
        var active = ViewModel.ActiveShader;
        var pinned = ViewModel.ShaderChoicePinned;
        var known = ViewModel.ShaderStateKnown;
        var groupName = "shader-" + Guid.NewGuid().ToString("N");
        var menu = new MenuFlyoutSubItem
        {
            Text = UiText.Format("着色器：{0}", ViewModel.ActiveShaderLabel)
        };

        // 恢复设置的方案（2026-09-29 统一右键菜单时从独占模式的推送收编过来，两边的行集从此一致）：
        // 没钉档时它亮着 —— 起播算出的那档在生效；钉过档之后点它是唯一回自动方案的路（两条管线同一句执行）。
        var restore = new RadioMenuFlyoutItem { Text = UiText.Translate("恢复设置的方案"), GroupName = groupName, IsChecked = known && !pinned };
        restore.Click += (_, _) => ViewModel.RestoreShaderPlan();
        menu.Items.Add(restore);

        var off = new RadioMenuFlyoutItem { Text = UiText.Translate("关闭着色器"), GroupName = groupName, IsChecked = known && pinned && active is null };
        off.Click += (_, _) => ViewModel.ApplyShaderGroup(null);
        menu.Items.Add(off);
        menu.Items.Add(new MenuFlyoutSeparator());

        // The eight cells this machine's 显卡档 offers, each row naming its own chain in the dim right-hand
        // column — that column is the whole point of the menu, because comparing two chains on one paused
        // frame is the only way anyone can tell them apart. 打勾判据与「恢复设置的方案」那行是一体的：
        // 只有钉档（用户亲手点过）才轮得到某一档亮，方案在生效时亮的是上面那行 —— 与独占模式同一套。
        foreach (var group in ViewModel.ShaderCatalog)
        {
            var row = new RadioMenuFlyoutItem
            {
                Text = group.DisplayName,
                GroupName = groupName,
                IsChecked = known && pinned && active is not null && string.Equals(active.Id, group.Id, StringComparison.Ordinal),
                KeyboardAcceleratorTextOverride = group.Description,
                Tag = group
            };

            row.Click += (source, _) =>
            {
                if (source is MenuFlyoutItem { Tag: ShaderGroup picked }) ViewModel.ApplyShaderGroup(picked);
            };

            menu.Items.Add(row);
        }

        return menu;
    }

    private MenuFlyoutSubItem BuildSkipMenu()
    {
        var mode = ViewModel.SkipMode;
        var menu = new MenuFlyoutSubItem { Text = UiText.Format("跳过片头片尾：{0}", UiText.Translate(PlayerViewModel.SkipModeLabel(mode))) };

        foreach (var choice in new[] { SkipSectionMode.Ask, SkipSectionMode.Auto, SkipSectionMode.Off })
        {
            var row = new RadioMenuFlyoutItem
            {
                Text = UiText.Translate(PlayerViewModel.SkipModeLabel(choice)),
                IsChecked = mode == choice,
                Tag = choice
            };

            row.Click += (source, _) =>
            {
                if (source is MenuFlyoutItem { Tag: SkipSectionMode picked }) ViewModel.SkipMode = picked;
            };

            menu.Items.Add(row);
        }

        return menu;
    }

    private ToggleMenuFlyoutItem BuildAutoPlayRow()
    {
        var row = new ToggleMenuFlyoutItem
        {
            Text = UiText.Translate("自动播放下一集"),
            IsChecked = ViewModel.AutoPlayNextEpisode
        };

        row.Click += (source, _) =>
        {
            if (source is ToggleMenuFlyoutItem toggle) ViewModel.AutoPlayNextEpisode = toggle.IsChecked;
        };

        return row;
    }

    // ---- 画面 --------------------------------------------------------------------

    /// <summary>
    /// 画面: mpv's own video controls — 缩放、旋转、去色带、锐化、重置 — as a menu. Its structure（labels and
    /// commands）are shared with the native window. Rebuild on open so tracks and available tools stay current —
    /// 解码方式, 声道布局, 抖动补偿… — and that is refreshed on every open by reading those properties from mpv
    /// (see <see cref="RefreshPictureChecksAsync"/>). The rows are <see cref="PlayerMenuCatalog"/>'s, in Core: a
    /// table of labels, mpv commands and — for the checkable ones — the property that ticks them, which is why
    /// adding one is a line of data rather than a handler.
    /// </summary>
    private int _pictureOpenRequest;
    private IReadOnlyList<PlayerMenuNode> _pictureNodes = [];

    /// <summary>
    /// 屏上这一版菜单是不是在「一条读数都没有」的状态下建的。冷建的那一版里，每个带 <c>${property}</c>
    /// 的行都被筛掉了（字幕栏只剩两行宿主入口），读数回来时必须给它一次重建的机会 —— 哪怕用户已经钻进
    /// 子菜单（<see cref="PlayerMenuRefresh.ShouldRebuild"/>）。每次 <see cref="RebuildPictureMenu"/> 现算。
    /// </summary>
    private bool _pictureBuiltCold;

    private void OnPictureMenuOpening(object sender, object e)
    {
        RebuildPictureMenu();
        _ = RefreshPictureChecksAsync();
    }

    /// <summary>
    /// 开播、换片之后先把菜单读数读一遍存进缓存。
    /// <para>
    /// <see cref="PlayerViewModel"/> 每换一场演出都会把读数清空，而菜单 <c>Opening</c> 里等不了 IPC 那一趟
    /// 往返 —— 不预热的话，这一场第一次右键建出来的就是「一条读数都没有」的那一版（每个带
    /// <c>${property}</c> 的行都被筛掉），也就是 2026-12-12 用户报的「字幕栏偶发功能显示不全」
    /// （见 <see cref="PlayerMenuRefresh"/>）。读不到就算了：菜单退化成「能建多少建多少」，下一次打开再读。
    /// </para>
    /// </summary>
    private async Task WarmPictureReadingsAsync()
    {
        if (!Attached) return;
        try { await ViewModel.ReadMenuChecksAsync().ConfigureAwait(true); }
        catch (Exception error) { Log.Warn(Category, "菜单读数预热失败，这一场第一次右键可能缺行：" + error.Message); }
    }

    private void RebuildPictureMenu()
    {
        PictureMenu.Items.Clear();
        _pictureChecks.Clear();
        _pictureShortcuts.Clear();
        _pictureNodes = ViewModel.BuildCurrentMenu();
        _pictureBuiltCold = ViewModel.MenuReadingsEmpty;
        foreach (var item in BuildMenuItems(_pictureNodes)) PictureMenu.Items.Add(item);
        if (PictureMenu.Items.Count > 0) PictureMenu.Items.Add(new MenuFlyoutSeparator());
        var more = new MenuFlyout { Placement = FlyoutPlacementMode.Top };
        OnMoreMenuOpening(more);
        while (more.Items.Count > 0)
        {
            var row = more.Items[0];
            more.Items.RemoveAt(0);
            PictureMenu.Items.Add(row);
        }

        // 快捷键右列每开一次重读一次绑定：设置页可以边放边重绑，构建时写死的文字会一直报旧键。
        var shortcutTexts = PlayerMenuCatalog.ShortcutTexts(ViewModel.ShortcutBindings);
        foreach (var (item, node) in _pictureShortcuts)
            item.KeyboardAcceleratorTextOverride = node.Shortcut is { } action
                ? shortcutTexts.GetValueOrDefault(action)
                : null;

        ApplyCompactPictureMenu(PictureMenu.Items);
    }

    private void ApplyCompactPictureMenu(IEnumerable<MenuFlyoutItemBase> items)
    {
        var fontSize = (double)Application.Current.Resources["EgSublineFontSize"];
        foreach (var item in items)
        {
            item.FontSize = fontSize;
            if (item is MenuFlyoutSubItem group) ApplyCompactPictureMenu(group.Items);
        }
    }

    /// <summary>
    /// Re-reads the mpv properties the checkable rows tick from and sets each row's tick. Fired on every open
    /// (the flyout is already on screen; on the in-process backend the reads finish before it is seen). No
    /// film / no control channel → the reads come back null and every row goes unticked, which is the honest
    /// answer — same as <see cref="ProbePictureMenu"/>'s synthetic state.
    /// </summary>
    private async Task RefreshPictureChecksAsync()
    {
        if (!Attached) return;
        var viewModel = ViewModel;
        var context = viewModel.CaptureInteraction();
        var request = ++_pictureOpenRequest;

        var values = await ViewModel.ReadMenuChecksAsync().ConfigureAwait(true);
        if (!Attached || request != _pictureOpenRequest || !ReferenceEquals(viewModel, ViewModel) || !ViewModel.IsCurrentInteraction(context)) return;
        var desired = ViewModel.BuildCurrentMenu(values);
        var same = PlayerMenuCatalog.Flatten(_pictureNodes).Select(MenuIdentity)
            .SequenceEqual(PlayerMenuCatalog.Flatten(desired).Select(MenuIdentity));
        // A slow IPC read must not tear down the submenu a person has already opened.
        var expanded = XamlRoot is not null && Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(XamlRoot)
            .Count(popup => popup.Child is MenuFlyoutPresenter) > 1;
        // 冷建的那一版必须重建：一条读数都没有时，每个带 ${property} 的行都被筛掉了，字幕栏只剩两行宿主
        // 入口 —— 2026-12-12 用户报「字幕栏偶发功能显示不全」「刚才还没有这些选项的，现有了」。判据在
        // Core（PlayerMenuRefresh），这里只交事实：行集变了没有、子菜单开着没有、这一版是不是冷建的。
        if (PlayerMenuRefresh.ShouldRebuild(same, expanded, _pictureBuiltCold))
        {
            // 冷建那一版重建时留一行日志：用户复现「偶发缺行」时，这一行能证明补丁真的接上了（行数从少变多）。
            if (_pictureBuiltCold)
                Log.Info(Category, $"右键菜单按读数重建（冷建 {_pictureNodes.Count} 行 → {desired.Count} 行）");
            RebuildPictureMenu();
        }

        foreach (var (item, node) in _pictureChecks)
            SetChecked(item, node.IsCheckedBy(values));
    }

    private static string MenuIdentity(PlayerMenuNode node) =>
        $"{node.Kind}|{node.Label}|{node.HostAction}|{node.Shortcut}|" + string.Join(';', node.Commands.Select(command => string.Join('\t', command)));

    private static void SetChecked(MenuFlyoutItem item, bool value)
    {
        switch (item)
        {
            case RadioMenuFlyoutItem radio: radio.IsChecked = value; break;
            case ToggleMenuFlyoutItem toggle: toggle.IsChecked = value; break;
        }
    }

    /// <summary>
    /// One level of the catalogue as WinUI menu rows. Recurses for submenus. A row that can show its current
    /// state（<see cref="PlayerMenuNode.State"/>）becomes a <see cref="RadioMenuFlyoutItem"/>（radio choices —
    /// 解码方式, 声道布局, 宽高比）or a <see cref="ToggleMenuFlyoutItem"/>（on/off — 抖动补偿, 裁切填充…）; the
    /// tick itself is set later by <see cref="RefreshPictureChecksAsync"/>. Every kind still runs through the
    /// one <see cref="PlayerViewModel.RunMenuNodeAsync"/> click, so nothing about execution changes.
    /// </summary>
    private IEnumerable<MenuFlyoutItemBase> BuildMenuItems(IReadOnlyList<PlayerMenuNode> nodes)
    {
        var context = ViewModel.CaptureInteraction();
        foreach (var node in nodes)
        {
            switch (node.Kind)
            {
                case PlayerMenuKind.Separator:
                    yield return new MenuFlyoutSeparator();
                    break;

                case PlayerMenuKind.Group:
                    var group = new MenuFlyoutSubItem { Text = UiText.Translate(node.Label) };
                    if (node.AutomationId is { } groupId) group.Name = groupId;
                    foreach (var child in BuildMenuItems(node.Children)) group.Items.Add(child);
                    yield return group;
                    break;

                default:
                    // Radio for a mutually-exclusive choice, toggle for an on/off row, plain for a pure action.
                    // GroupName keys the radio set to its property so a click reads as clean single-selection;
                    // the menu is built once, so no group accumulates across opens（选集 菜单那条陷阱不在这里）.
                    MenuFlyoutItem row =
                        node.State is null ? new MenuFlyoutItem { Text = UiText.Translate(node.Label), Tag = node }
                        : node.State.Radio
                            ? new RadioMenuFlyoutItem { Text = UiText.Translate(node.Label), Tag = node, GroupName = "pic-" + node.State.Property }
                            : new ToggleMenuFlyoutItem { Text = UiText.Translate(node.Label), Tag = node };
                    if (node.AutomationId is { } rowId) row.Name = rowId;

                    row.Click += (source, args) =>
                    {
                        if (Attached && ViewModel.IsCurrentInteraction(context) && source is MenuFlyoutItem { Tag: PlayerMenuNode picked })
                        {
                            _ = ViewModel.RunMenuNodeAsync(picked);
                            // 「导航」里的后台单击开关是设置行，不是 mpv 属性行：宿主同步翻完值，这里当场把勾
                            // 拨到新档，不等下一次开菜单（填值的那次读数发生在打开时）。
                            if (source is ToggleMenuFlyoutItem toggle)
                                toggle.IsChecked = picked.HostAction switch
                                {
                                    PlayerMenuCatalog.ActivationClickAction => ViewModel.BlockInactiveClickPlayback,
                                    PlayerMenuCatalog.NetworkSpeedAction => ViewModel.ShowNetworkSpeed,
                                    PlayerMenuCatalog.FileInfoAction => ViewModel.ShowFileInfo,
                                    _ => toggle.IsChecked
                                };
                        }
                    };

                    if (node.State is not null) _pictureChecks.Add((row, node));
                    if (node.Shortcut is not null)
                    {
                        _pictureShortcuts.Add((row, node));
                        if (row is ToggleMenuFlyoutItem) row.Loaded += AlignToggleShortcut;
                    }

                    yield return row;
                    break;
            }
        }
    }

    private static void AlignToggleShortcut(object sender, RoutedEventArgs args)
    {
        // WinUI 2.3.9 right-aligns the toggle's shortcut box but leaves its text left-aligned
        // inside the space reserved for the longest shortcut in the submenu.
        if (sender is ToggleMenuFlyoutItem row
            && PartNamed(row, "KeyboardAcceleratorTextBlock") is TextBlock hint)
            hint.TextAlignment = TextAlignment.Right;
    }
}
