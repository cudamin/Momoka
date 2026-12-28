using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Playback;
using Momoka.Shell.Interop;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Windowing;
using Windows.Foundation;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.Views;

/// <summary>
/// The player's View: the visual tree, and every WinUI behaviour that cannot be expressed as a binding.
/// What is playing, and everything decided about it, is <see cref="PlayerViewModel"/>'s — this file's
/// job is the window, the pointer, the keyboard, and the chrome those three reveal.
/// <para>
/// It replaces five WinForms classes that between them ran to some three and a half thousand lines —
/// the transport bar, its flyout, the volume rail, the skip button and the chrome timer — and it is
/// shorter than any two of them, because the parts worth keeping were lifted out first:
/// <see cref="ChromeReveal"/> owns the reveal rule and <see cref="SkipCoordinator"/> owns the 跳过
/// offer, both in Core, both under test, neither knowing a framework exists.
/// </para>
/// <para>
/// The split across the partials is by kind of work rather than by size: <c>Input</c> is the pointer,
/// the gestures, the keys and the window commands; <c>Chrome</c> is the reveal rule's output, the hit
/// tests and the seek bar's ticks and preview; <c>Menus</c> builds the six flyouts, whose rows are made
/// on open because every one of them shows a current value; <c>Panels</c> draws the 统计 grid and the
/// 播放信息 dialog; <c>SelfCheck</c> is the probes. Kept here: the fields those share, the wiring, and
/// the view model's nine 「only the page can do this」 events.
/// </para>
/// <para>
/// Nothing in any of them talks to Emby, to mpv or to the settings file. Where a gesture means a
/// playback command the page calls one method on the view model and stops there; the seven things the
/// view model cannot do for itself — take the window over, put it back, hide a cursor, place a preview
/// box, redraw a tick layout — arrive as the events below.
/// </para>
/// </summary>
public sealed partial class PlayerPage : UserControl
{
    private const string Category = "播放";

    private const int FullscreenEnterCode = 0xE740;
    private const int FullscreenExitCode = 0xE73F;
    private const int MaximizeGlyphCode = 0xE922;
    private const int RestoreGlyphCode = 0xE923;

    /// <summary>How wide one chapter tick is drawn, in pixels. Odd, so it can sit centred on its mark.</summary>

    /// <summary>
    /// The gap an overlay leaves between itself and the one it has to clear: today that is the 跳过 button
    /// and the right-edge volume rail — a short window pushes the button left by the rail's width plus this,
    /// so the two never cover each other. See <see cref="PlaceOverlays"/>.
    /// </summary>
    private const double OverlayGap = 8;

    private readonly ChromeReveal _chrome = new();
    private readonly SeekClockConverter _seekClock;

    /// <summary>
    /// The 暂停/播放 badge's fifth of a second. Held rather than looked up per pulse because it is begun on
    /// every pause and every resume, and a resource lookup on each is a dictionary walk for an object that
    /// cannot change.
    /// </summary>
    private readonly Storyboard _pulse;
    private readonly (DoubleKeyFrame Frame, double AnimatedValue)[] _pulseFrames;

    /// <summary>
    /// The two geometries the badge draws with, pause and play. Read once for the same reason
    /// <see cref="_pulse"/> is: the badge is drawn on every pause and every resume, and a resource lookup on
    /// each is a dictionary walk for an object that cannot change.
    /// <para>
    /// Two rather than four since 2026-09-05, when the grey rim behind the white shape went: two layers of one
    /// shape needed two copies of each geometry, because a WinUI <c>Geometry</c> cannot be attached to two
    /// <c>Path</c> elements at once — handing one object to both threw <c>ArgumentException: Value does not
    /// fall within the expected range</c> on the second assignment, the framework's 「this object already has a
    /// parent」. One path, one copy each.
    /// </para>
    /// </summary>
    private readonly Geometry _pauseArt;

    private readonly Geometry _playArt;

    /// <summary>
    /// 点在画面上那一下的账，and the timer that holds it back. See <see cref="PictureTap"/>: a tap is not
    /// issued the moment it arrives, because the first click of a double click raises one too.
    /// </summary>
    private readonly PictureTap _tap = new();

    private readonly DispatcherTimer _tapHold = new();

    /// <summary>
    /// When a double tap last cancelled or undid a tap, or null. For the fraction of a second after that the
    /// badge says nothing at all — the undo's own status edge is still on its way back from mpv.
    /// </summary>
    private long? _pulseMutedAt;

    /// <summary>
    /// 我们自己冻住播放那两趟的静默锚（2026-09-22 切全屏／最大化那一趟；2026-09-23 起也管着拖边那一趟）：
    /// 前者会临时把 mpv 冻住再抓帧（见 <see cref="FreezeForHandoffAsync"/>），后者从拖动开始冻到收尾
    /// （见 <see cref="BeginResizeFreeze"/>／<see cref="ReleaseResizeFreezeAsync"/>）。两趟里暂停／恢复
    /// 这两个状态边都不是用户按的 —— 屏中间不该冒出用户按过的暂停徽标。与双击那一位同一种账法
    /// （跨度而不是计数：状态边回来的早晚都不确定），只是跨度更长。
    /// </summary>
    private long? _handoffMutedAt;

    /// <summary>
    /// Drives three things that expire rather than happen: the reveal rule's idle window, the 跳过
    /// offer's countdown, and the seek the user is dragging. Ten hertz, and only while the player is on
    /// screen — the WinForms shell ran a 40 ms timer for the whole session because mpv's child window
    /// swallowed the mouse messages it needed.
    /// </summary>
    private readonly DispatcherTimer _ticker = new() { Interval = TimeSpan.FromMilliseconds(100) };

    private ShellPage? _shell;
    private HostWindow? _window;

    /// <summary>
    /// 集成管线的视频 Visual，一页一个；第二播放窗口使用自己的 XAML 合成树。
    /// </summary>
    private readonly CompositionVideoTarget _videoTarget;

    /// <summary>
    /// The video contract the factory reads for this play — always this page's panel target. It is
    /// an <b>集成模式</b> member only (2026-09-16 第二形态): the 独立播放 pipeline is mpv's own
    /// top-level window and asks for no surface at all — the backend branches on the pipeline
    /// setting and never calls the factory's delegate when it is in force. This property keeps its
    /// shape because the factory delegate still needs something to answer, and the answer is the
    /// same regardless of the setting.
    /// </summary>
    internal IVideoSurface? VideoSurface => _videoTarget;

    private bool _cursorHidden;

    /// <summary>
    /// What the OS said its cursor display counter was after the last <c>ShowCursor</c> this page made:
    /// below zero for hidden, back at zero for shown. Held because it is the only evidence that the call
    /// left the process — see <see cref="ProbeCursor"/>.
    /// </summary>
    private int _cursorCount;

    /// <summary>
    /// How many times the hide has restated its policy, over the life of the page. It used to count injected
    /// one-pixel round trips — real input, and therefore bounded to three per hide so it could not become ten a
    /// second. Since 2026-09-14 it counts the restatements that replaced them. See <see cref="Nudge"/>.
    /// </summary>
    private int _cursorNudges;

    /// <summary>
    /// How many restatements have gone out since this hide began. Reported because 「静止期间那一遍一遍的重申
    /// 活着吗」 is a fact only a count can state; unbounded, because three asks are spent inside the first three
    /// hundred milliseconds and a hide lasts minutes.
    /// </summary>
    private int _nudgesThisHide;

    /// <summary>
    /// Why the cursor came back. Printed on the show line, because 「鼠标隐藏了一会又会自动跑出来」 had to be
    /// diagnosed from a log that only said the cursor was back. Every path that shows it is expected to have
    /// written a name here first, and the default string is a bug report in itself: 见到此串即有路漏标.
    /// </summary>
    private string _woke = "未标注的显示路径（见到此串即有路漏标）";

    /// <summary>
    /// Where the pointer was the last time it was taken to have moved, and what was under it there.
    /// <para>
    /// The reveal rule's 「静止」 is a claim about the pointer, so it has to be measured from a real position
    /// rather than from the arrival of an event. This is that position on the XAML side, kept in the same
    /// logical coordinates the pointer events and the hit tests use so that 「did it move」 and 「what is it
    /// over」 stay one question. It does <em>not</em> drive the hide: the idle clock belongs to the rule and is
    /// stamped only by <see cref="ChromeReveal.Moved"/> and by a report the caller calls a movement.
    /// </para>
    /// </summary>
    private Point _pointerAt = new(double.NaN, double.NaN);

    private ChromePart _pointerOn = ChromePart.None;

    /// <summary>
    /// When the pointer last actually moved. The reveal rule keeps its own idle clock; this one exists to
    /// be printed — in the log line the hide writes, and in the probe — because 「how long had it been
    /// still」 is the one number that tells a cursor which should have gone from a clock that was restamped.
    /// </summary>
    private long _pointerMovedAt;

    /// <summary>
    /// Moves that moved something, moves that moved nothing, and ticks. Counters rather than a flag,
    /// because what a probe and a log line both need to say is 「how many」: one stray move is the chrome
    /// collapsing and is harmless, and forty of them in two seconds is a mouse that never holds still.
    /// </summary>
    private int _pointerMoves;

    private int _stillMoves;

    private int _tickCount;

    /// <summary>
    /// The one sensor the hide is driven by: where the OS says the cursor is, in physical screen pixels.
    /// <para>
    /// <b>This is the whole of 「has the mouse moved」.</b> The XAML <c>PointerMoved</c> channel is not asked
    /// any more, and that is the refactor of 2026-09-15: WinUI raises that event for a pointer that never
    /// moved — once per change to the tree under it — and a real film's log caught the consequence (a cursor
    /// hidden for 29.7 seconds woken by an event claiming 「5,0 逻辑像素」 while this reading had not changed by
    /// a pixel). <c>GetCursorPos</c> reports the sensor's true position; it cannot be told a story about a
    /// coordinate base, so an unchanged reading is stillness and a changed one is a hand, and no third sensor
    /// is needed to arbitrate between them. Same shape as HC-Player's <c>RegisterCursorActivity</c> and mpv's
    /// mouse-event counter: one source, one clock, one answer.
    /// </para>
    /// <para>
    /// <see cref="_polledKnown"/> is whether there has been a reading yet since the player came up. The first
    /// one seeds the reference and is not itself a movement — there is nothing to compare it with.
    /// </para>
    /// </summary>
    private NativePoint _polled;

    private bool _polledKnown;

    /// <summary>How many ticks found the cursor somewhere new. Printed on the show line, because it is the
    /// number the whole hide rests on and a hide that stops working shows up here first.
    /// </summary>
    private int _polledMoves;

    /// <summary>
    /// The one cursor position a tick works from, whether the OS gave it up, and whether a tick is currently
    /// in progress and therefore sharing it. See <see cref="CursorScreen"/> for what the sharing is for: four
    /// separate readings inside one tick can disagree with each other, and the tick then acts on two
    /// different pointers.
    /// <para>
    /// <see cref="_cursorShared"/> is what keeps that scope honest. It is set at the top of
    /// <see cref="OnTick"/> and cleared at the bottom, so a pointer event or a probe arriving in between goes
    /// back to asking the OS: a hundred-millisecond-old position is the wrong answer to 「is the pointer on
    /// the track right now」.
    /// </para>
    /// </summary>
    private NativePoint _cursorAt;

    private bool _cursorAtKnown;

    private bool _cursorShared;

    /// <summary>
    /// How many ticks found a real shape back on the queue while the cursor was supposed to be hidden. Reset
    /// at each hide and printed at the show, so an ordinary film says whether anything is fighting us for the
    /// cursor — the one explanation for 「藏了但屏幕上还有箭头」 that no probe can stage.
    /// </summary>
    private int _shapeBack;

    /// <summary>
    /// 上一次「藏匿取样」的时刻（第十四报，2026-09-15）。藏匿期每秒记一条「外面此刻什么样」，
    /// 用来判用户报的那件事实：屏幕二的 AyuGram 收消息时，屏幕一已隐藏的光标为什么冒出来 ——
    /// 而那批唤醒两轮日志里都没有路认领，所以要看的不是我们的计数，是别人那边（指针压着谁的窗、
    /// 队列形状与系统形状差在哪、窗口与虚拟屏矩形被谁搬过）。
    /// </summary>
    private long _hiddenSampleAt;

    // ---- 第二十七报（2026-09-17）的四个数与一个钟 ----
    // 慢性箭头的修复账：每拍问一次 OS「屏上此刻是什么形状」（GetCursorInfo，纯读），凡是「可见、
    // 非零、也不是我们的透明句柄」都记为外来形状。计数随显示行与每秒取样行出日志，下一次再有
    // 「藏了但屏上有箭头」的报告，第一眼就能看到我们是否看见了它、试过哪几层、各试了多少次。

    /// <summary>本段发现外来形状的拍数，累计。</summary>
    private int _foreignShapes;
    private IntPtr _screenCursorShape;
    private bool _screenCursorTransparent;
    private CursorVisibilityEvents? _cursorVisibilityEvents;

    /// <summary>连续发现外来形状的拍数。清零条件只有「某一拍屏上干净了」或藏匿结束。连续满
    /// <see cref="ForeignStreakForPoke"/> 拍升级指针处 1px 往返。</summary>
    private int _foreignStreak;

    /// <summary>本段重发布（<see cref="PictureSurface.RepublishCursor"/>）的次数。</summary>
    private int _republished;

    /// <summary>本段指针处 1px 往返（<c>PlayerPage.PokeForeignCursor</c>）的次数。</summary>
    private int _foreignPokes;

    /// <summary>上次 1px 往返的时刻，限频约每秒一次——这是真实输入，更不该十赫兹地摇。</summary>
    private long _lastPokeAt;

    /// <summary>连续异形几拍后升级 1px 往返。300ms（三拍）是给重发布留的窗口：日志里健康的
    /// 重申一两拍内就能看到形状被换回透明，救不回来说明的正是「重申的通道失灵」。</summary>
    private const int ForeignStreakForPoke = 3;

    /// <summary>1px 往返的最小间隔（毫秒）。失败也照限——失败那一拍多半连着失败，摇十次不如隔一秒摇一次。</summary>
    private const int PokeCooldown = 1000;

    /// <summary>
    /// The duration the ticks were laid out against. The marks arrive before mpv has a duration to place
    /// them on, so the drawing has to be retried once it does — and exactly once, not on every status
    /// update for the rest of the film.
    /// </summary>
    private double _ticksFor;

    /// <summary>
    /// What the last applied status said about <c>pause</c>, or null before the first status of a playback.
    /// The badge is for the moment pause changes, and status arrives about twenty times a second saying the
    /// same thing; null covers the other end — a file opening paused, or opening at all, is not something
    /// the user just did, so it gets no acknowledgement.
    /// </summary>
    private bool? _paused;

    /// <summary>
    /// The pointer captured for a title-bar drag, or null when no drag is running or the capture was
    /// refused. Held only to give it back: the drag's own state is <see cref="HostWindow.Dragging"/>.
    /// </summary>
    private Pointer? _dragPointer;

    /// <summary>
    /// Which of the four reasons are currently keeping the chrome on screen, if any. See <see cref="Hold"/>
    /// for why this is a set rather than the single flag the rule in Core carries.
    /// </summary>
    private ChromeHold _holds;
    private readonly PlayerChromeStrip _titleStripInput;
    private readonly PlayerChromeStrip _barInput;
    private readonly PlayerChromeStrip _rowInput;
    private readonly PlayerChromeStrip _railInput;
    private int _chromeMilliseconds;

    public PlayerPage()
    {
        InitializeComponent();
        _titleStripInput = new PlayerChromeStrip(TitleStrip, this,
            [BackButton, DanmakuInputBox, SendDanmakuButton, PinButton, MinimizeButton, MaximizeButton, CloseButton]);
        _barInput = new PlayerChromeStrip(Bar, this, [SeekSlider]);
        _rowInput = new PlayerChromeStrip(TransportRow, this,
            [PreviousButton, PlayButton, NextButton, TransportStatsButton, DanmakuButton, DanmakuToggleButton,
                ChapterButton, EpisodeButton, VersionButton, PreviousChapterButton, InlineSpeedSlider, SpeedButton,
                NextChapterButton, SubtitleButton, AudioButton, FullscreenButton]);
        _railInput = new PlayerChromeStrip(Rail, this, [VolumeSlider, MuteButton]);
        WireButtonBrushes();

        _videoTarget = new CompositionVideoTarget(VideoHost);

        // Before anything else that draws: the XAML declares the overlay's brushes empty and this fills
        // them from PlayerPalette. Unpainted they are transparent, not missing — see PlayerPage.Palette.cs.
        // 退场底那一支也在这一句里（PaintExit），理由与其余几支相同：它是画上去的，不是求出来的。
        PaintPalette();

        // 图标保留模板前景。包影子只改变视觉树的层次，不单独写入图标颜色。
        WireGlyphInk();
        // 只沿片名与文件信息的笔画投影，保留原有玻璃浓度、字号和命中区域。
        TextInk.Attach(TitleInk, TitleText, blur: 2, opacity: 1);
        TextInk.Attach(SubtitleInk, SubtitleText, blur: 2, opacity: 1);

        // 换主题时那两支画上去的颜色（退场底、以及 Palette 里那些）要跟着翻。本页没有登记进
        // ThemeHost.Register —— RequestedTheme 是写死的 Dark，见标记 —— 所以只能自己听一声。
        WireExitTheme();

        // 标题那一行背后那两块玻璃不再需要代码：它们随用户令 2026-09-27 改成「每颗控件自己一块」之后，就是按内容
        // 自己长的两个 Border（标题一块、剧名一块，见 PlayerPage.xaml 里 TitleBox／SubtitleBox 那段标记），上一版
        // 那段按文字栏高度算的 TitleGlassFit 与它的 TitleInset 一起删掉了 —— 两个数要手动对齐的那种账，能不算就不算。

        // Same reasoning one step further: the pin's two states — whether the glyph is tilted (图钉的姿势),
        // the name a screen reader gets, the tooltip — are written by one method, so the markup carries no
        // second copy of the starting state for them to drift out of step with. The window is not attached
        // yet, which SetPinned allows for.
        SetPinned(false);
        WireTransport();

        _seekClock = (SeekClockConverter)Resources["SeekClockConverter"];
        _seekClock.Scale = PlayerViewModel.SeekScale;

        _playerPreferences = new MotionPreferenceWatch(this, ApplyPlayerMotionPreference);
        _poseDriver = new PlayerPoseDriver(DispatcherQueue, () => Now,
            () => _playerPreferences.AnimationsEnabled && XamlRoot is not null, ApplyPagePose);
        _pulse = (Storyboard)Resources["PulseStoryboard"];
        _pulseFrames = _pulse.Children.OfType<DoubleAnimationUsingKeyFrames>()
            .SelectMany(animation => animation.KeyFrames).Select(frame => (frame, frame.Value)).ToArray();
        _pauseArt = Build(PulseArt.Pause);
        _playArt = Build(PulseArt.Play);

        // handledEventsToo, because the chrome is full of buttons and a pointer over one of them is
        // exactly the case the reveal rule must not miss: a control marks the event handled, and
        // without this the hand aiming at it would read as a pointer that had stopped moving.
        Root.AddHandler(PointerMovedEvent, new PointerEventHandler(OnPointerMoved), handledEventsToo: true);
        Root.AddHandler(PointerExitedEvent, new PointerEventHandler(OnPointerExited), handledEventsToo: true);
        Root.AddHandler(PointerWheelChangedEvent, new PointerEventHandler(OnPointerWheel), handledEventsToo: true);
        Root.AddHandler(PointerPressedEvent, new PointerEventHandler(OnPointerPressed), handledEventsToo: true);

        // The two ends of a title-bar drag. Both are needed and neither is sufficient: a release can land
        // on a control that handles it, and a capture can be taken away without any release at all.
        Root.AddHandler(PointerReleasedEvent, new PointerEventHandler(OnPointerReleased), handledEventsToo: true);
        Root.AddHandler(PointerCaptureLostEvent, new PointerEventHandler(OnPointerCaptureLost), handledEventsToo: true);
        Root.AddHandler(PointerCanceledEvent, new PointerEventHandler(OnPointerCanceled), handledEventsToo: true);

        // Same reason again, one level down: the slider fills the track and handles every move over it,
        // so a preview listening on its own PointerMoved would only ever see the two-pixel margin.
        SeekTrack.AddHandler(PointerMovedEvent, new PointerEventHandler(OnSeekTrackHover), handledEventsToo: true);
        SeekTrack.AddHandler(PointerExitedEvent, new PointerEventHandler(OnSeekTrackLeft), handledEventsToo: true);

        // 点击画面暂停, and a double click still goes fullscreen. WinUI raises Tapped for the first click of
        // a double one and DoubleTapped for the second, so the two gestures overlap by construction. The tap
        // is therefore held back rather than issued — see PictureTap: caught inside the hold, a double click
        // issues no pause at all, which is what 「双击画面全屏的时候会触发暂停和开始」 was about. It used to
        // pause at once and let the double tap put it back, which left the net state correct and the badge
        // flashing twice.
        Tapped += OnTapped;
        DoubleTapped += OnDoubleTapped;
        PreviewKeyDown += OnPreviewShortcut;
        PreviewKeyUp += OnPreviewShortcutKeyUp;
        // Click 的路由事件标识符在这套投影里没暴露（ButtonBase、Button 上都没有），所以这些不带菜单的
        // 按钮一颗颗订阅；带 Flyout 的六颗不订阅 —— 菜单要靠焦点接管上下键（见 OnChromeClick）。
        // 公共输入反馈也用于滑条以外的按钮。
        foreach (var button in new ButtonBase[] { BackButton, PinButton, MuteButton, SkipButton,
                     PreviousButton, PlayButton, NextButton, FullscreenButton,
                     MinimizeButton, MaximizeButton, CloseButton })
        {
            button.Click += OnChromeClick;
        }
        _shortcutWiringArmed = true;

        // One-shot in effect: a DispatcherTimer keeps ticking, and the handler's first line stops it.
        _tapHold.Tick += OnTapHoldElapsed;

        _ticker.Tick += OnTick;

        // 心跳的看门狗（2026-10-22）：心跳停掉时页面自己说不出话，只有另一条线程上的它能留下证据。
        StartWatchdog();

        // A flyout is where the pointer went, so the chrome must not read the stillness as disinterest.
        // 倍速那一颗 2026-09-25 起开的是轮盘（SpeedWheelFlyout），不是 MenuFlyout —— Opened/Closed 是
        // FlyoutBase 上的事件，五颗共用菜单开关事件。2026-09-27 晚右下角那颗「更多」按钮撤下后，它挂的
        // `MoreMenu` 随之不在 XAML 里（那一棵改由右键画面菜单拼装，见 OnMoreMenuOpening 的注释）。
        foreach (var flyout in new FlyoutBase[] { EpisodeMenu, VersionMenu, AudioMenu, SubtitleMenu, SpeedWheelFlyout })
        {
            flyout.Opened += (_, _) => Hold(true, ChromeHold.Menu);
            flyout.Closed += (_, _) => Hold(false, ChromeHold.Menu);
        }

        // 右键画面菜单不在这四颗之列（2026-10-07 用户令「右键点击画面呼出菜单的时候不要自动显示其他控件」）：
        // 它锚在画面上，开着时菜单本身就是全部界面 —— 要的是把三样控件收下去（ChromeReveal.SetPictureMenu），
        // 而不是把它们钉在屏上；挂牌的语义（钉住＝三样全给）对它恰好相反，所以单独一路、单独一句。
        // 关上交回给位置判据：指针在哪儿控件跟着哪儿（规则那一头已把过期的宽限清掉，不会弹回一屏）。
        PictureMenu.Opened += (_, _) => HoldPictureMenu(true);
        PictureMenu.Closed += (_, _) => HoldPictureMenu(false);

        WireSpeedWheel();
        Unloaded += (_, _) =>
        {
            SeekSlider.CancelDrag();
            EndSpeedDrag();
        };
    }

    /// <summary>
    /// The page's state, and the only object here that knows what is playing. Assigned once by
    /// <see cref="Attach"/> — before that every <c>x:Bind</c> path in the XAML is null-rooted, which the
    /// generated code answers by writing nothing at all, so the declared values stand until
    /// <c>Bindings.Update()</c> at the end of that call.
    /// </summary>
    internal PlayerViewModel ViewModel { get; private set; } = null!;

    /// <summary>The tick count every rule here is measured in. One source, so a test can hold it still.</summary>
    private static long Now => Environment.TickCount64;

    /// <summary>For the self-check, which inspects the live tree from outside.</summary>
    internal bool PlayerVisible => Visibility == Visibility.Visible;

    internal bool ChromeUp => _chrome.State.Any;

    /// <summary>
    /// Whether the mouse pointer has been handed back to the framework. For the self-check's reset gate: a probe
    /// that hid the cursor and forgot to give it back leaves the whole application without a pointer, which is
    /// the one failure here a user cannot work around.
    /// </summary>
    internal bool CursorRestored => !_cursorHidden && Root.Cursor is null;

    /// <summary>
    /// Which pieces of chrome are actually on screen, which is not the same question as
    /// <see cref="ChromeUp"/>: the rule starts out saying everything is up, because that is what should
    /// be true the moment a film begins, and nothing has rendered it yet while the player is off screen.
    /// <para>
    /// The rail is read by opacity rather than by visibility because that is how it is now shown at all —
    /// see <see cref="FadeRail"/>. Opacity is the assigned value, not an animation's current frame, so
    /// this stays the same kind of answer the other two give.
    /// </para>
    /// </summary>
    internal bool ChromeShown => Bar.Visibility == Visibility.Visible
        || TitleStrip.Visibility == Visibility.Visible
        || Rail.Opacity > 0;

    /// <summary>
    /// Whether <see cref="Attach"/> has run. Nothing can be played before it has, and no handler here
    /// may touch <see cref="ViewModel"/> until it has: the page is built by the shell's XAML and handed
    /// its state afterwards.
    /// </summary>
    internal bool Attached => _shell is not null && _window is not null;

    /// <summary>
    /// Handed its state, the shell and the window once, before anything is played. The view model comes
    /// from the container at the one place that has one — <see cref="ShellPage.AttachWindow"/> — so
    /// nothing in this file asks a container for anything.
    /// </summary>
    internal void Attach(PlayerViewModel viewModel, ShellPage shell, HostWindow window)
    {
        _presentationGeneration++;
        ViewModel = viewModel;
        _shell = shell;
        _window = window;
        _videoTarget.BindDisplay(window);
        _cursorVisibilityEvents?.Dispose();
        _cursorVisibilityEvents = null;
        if (ViewModel.PictureInHostWindow)
            _cursorVisibilityEvents = new CursorVisibilityEvents(window.Handle, OnSystemCursorChanged);

        ViewModel.PlayerShown += EnterPlayer;
        ViewModel.PlayerHidden += LeavePlayer;
        ViewModel.PrepareStopAsync = ReturnToBrowseBeforeStopAsync;
        ViewModel.PlaybackStarted += OnPlaybackStarted;
        ViewModel.ChaptersChanged += OnChaptersChanged;
        ViewModel.StatusApplied += OnStatusApplied;
        ViewModel.PictureAspectChanged += OnPictureAspectChanged;
        ViewModel.SourceAspectChanged += OnSourceAspectChanged;

        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        RenderDanmakuHeat();
        if (ViewModel.CoverUp) ShowCoverPlate();

        // 着色器档位 needs to know how large the picture is being drawn, which only the window can say. Pulled
        // for the launch decision, pushed afterwards — see OnGeometryChanged.
        ViewModel.MeasureSurface = () => SurfaceFor(window);

        // The launch display belongs to the window, including headless playback after this page detaches.
        ViewModel.MeasureRefreshHz = window.RefreshHz;
        window.GeometryChanged += OnGeometryChanged;

        window.ClientRectTransition += OnClientRectTransition;
        window.ClientSizeChanged += OnClientSizeChanged;
        window.ClientSizeChanging += OnClientSizeChanging;
        window.InteractiveResizeChanged += OnInteractiveResizeChanged;

        // mpv.net 的「未激活不藏」（2026-09-16 照搬）：焦点位喂给规则，藏匿条件里那一问由它回答。
        // 第二十九报（2026-09-17）起这一位不再走 WM_ACTIVATE 事件、改由 OnTick 每拍重问——判据从
        // 「窗口在前台」放宽为「前台，或指针仍停在本线程的窗口上」，失焦后把鼠标移回画面（还没点击
        // 激活）的那几秒也照藏；被动失焦不再掀光标。见 OnTick 与 ChromeReveal.WindowFocused。

        // 焦点落在宿主窗口或 XAML 岛里无人接键时，由宿主转发当前绑定的快捷键。
        window.SetWin32Keys(this);
        window.FocusChanged += OnPlaybackWindowFocusChanged;

        ViewModel.Connect();

        // The x:Bind paths were all null-rooted while ViewModel was, including the OneTime Command=
        // bindings the transport buttons use: without this the buttons would stay dead for the session.
        Bindings.Update();
        RefreshPlaybackShortcutHints();
        ArrangeTransport();
    }

    /// <summary>
    /// On the way out. The ticker and the cursor are this page's to put back; everything in flight is
    /// the view model's, and it is told to drop it.
    /// </summary>
    internal void Shutdown()
    {
        CloseDanmakuPanel();
        _pendingModifierShortcut = null;
        _presentationGeneration++;
        CancelWindowChange();
        _ticker.Stop();
        StopWatchdog();
        EndWindowDrag();
        ResetActivationDoubleClick();
        DropTapHold();

        // 十八报：与 LeavePlayer 同理 —— 藏着的时候关停也是一条显示路径，挂上名再放。
        if (_cursorHidden) _woke = "播放层关停";
        SetCursorHidden(false);
        _cursorVisibilityEvents?.Dispose();
        _cursorVisibilityEvents = null;
        if (_window is not null)
        {
            _window.FocusChanged -= OnPlaybackWindowFocusChanged;
            _window.GeometryChanged -= OnGeometryChanged;
            _window.ClientRectTransition -= OnClientRectTransition;
            _window.ClientSizeChanged -= OnClientSizeChanged;
            _window.ClientSizeChanging -= OnClientSizeChanging;
            _window.InteractiveResizeChanged -= OnInteractiveResizeChanged;
        }
        _onStage = false;
        StopPlayerMotion();
        ViewModel?.Shutdown();
        if (ViewModel is not null)
        {
            ViewModel.MeasureSurface = null;
            ViewModel.MeasureRefreshHz = null;
        }
        ReleaseVideoSurface();
    }

    internal void ReleaseVideoSurface() => _videoTarget.Dispose();

    /// <summary>
    /// Lets go of the view model without shutting it down, and puts this page back the way
    /// <see cref="LeavePlayer"/> leaves it. For the one case where a page must not answer a playing view
    /// model: 独占模式 runs the film with no page of ours at all — picture and uosc controls live in mpv's
    /// own window and the main window stays on whatever page the user is browsing, so this page steps aside
    /// for the whole playback and the shell hangs it back when the film is gone.
    /// <para>
    /// The reason this has to exist at all is that <see cref="Attach"/> subscribes nine events and a set of
    /// pull-delegates to a view model that is a singleton driving one real mpv session. Two pages wired to it
    /// at once both run <see cref="EnterPlayer"/>, both reshape the window they happen to hold, and both answer
    /// the same command — so exactly one of them is attached at any moment, and this is how the shell's own
    /// player steps aside. <see cref="Shutdown"/> is the other end: the process is going away.
    /// </para>
    /// <para>
    /// <see cref="PlayerViewModel.Connect"/>'s own subscriptions (<c>_playback.*</c>) are the view model's and
    /// stay put — they belong to whichever page is attached, and the view model outlives both.
    /// </para>
    /// </summary>
    internal void Detach()
    {
        if (!Attached) return;
        CloseDanmakuPanel();
        _pendingModifierShortcut = null;
        _presentationGeneration++;
        // 长按 → 的临时倍速不跟着页面走：离开播放页时还原（停止播放那条路另有 StopAsync 收）。
        ViewModel.CancelSeekHold();

        LeavePlayer();
        StopPlayerMotion();
        CompletePlayerExit();

        ViewModel.PlayerShown -= EnterPlayer;
        ViewModel.PlayerHidden -= LeavePlayer;
        ViewModel.PrepareStopAsync = null;
        ViewModel.PlaybackStarted -= OnPlaybackStarted;
        ViewModel.ChaptersChanged -= OnChaptersChanged;
        ViewModel.StatusApplied -= OnStatusApplied;
        ViewModel.PictureAspectChanged -= OnPictureAspectChanged;
        ViewModel.SourceAspectChanged -= OnSourceAspectChanged;
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;

        if (_window is not null)
        {
            _window.FocusChanged -= OnPlaybackWindowFocusChanged;
            _window.GeometryChanged -= OnGeometryChanged;
            _window.ClientRectTransition -= OnClientRectTransition;
            _window.ClientSizeChanged -= OnClientSizeChanged;
            _window.ClientSizeChanging -= OnClientSizeChanging;
            _window.InteractiveResizeChanged -= OnInteractiveResizeChanged;
        }

        // 键盘兜底同步摘下：接键人跟着这一次 Attach 走，别让下一任（下一次 Attach 的页）的老号码还留在线上。
        if (_window is not null) _window.SetWin32Keys(null);

        _cursorVisibilityEvents?.Dispose();
        _cursorVisibilityEvents = null;
        _shell = null;
        _videoTarget.BindDisplay(null);
        _window = null;
    }

    // ---- 输出尺寸 -----------------------------------------------------------------

    /// <summary>
    /// How large the picture is being drawn, and how large it would be at full screen.
    /// <para>
    /// 档位固定用全屏那套（他的拍板，2026-09-11）：无论窗口什么形状，量出来的面永远是所在显示器，
    /// Fullscreen 恒真 —— 着色器档位从开播起按显示器定死，进退全屏和拖动不再换链。ArtCNN 这类
    /// 放大器在核显上每个尺寸的冷编译要数秒，随全屏实时换链就是「画面停在旧尺寸贴在左上角」；
    /// 探针读数在 <c>work/embedprobe/</c>。外部 mpv.exe 后端同样按显示器算，无需再走降级链。
    /// </para>
    /// </summary>
    private ShaderSurface MeasureSurface() => SurfaceFor(_window);

    private static ShaderSurface SurfaceFor(HostWindow? window)
    {
        if (window is null) return default;

        var monitor = window.MonitorSize();
        return new ShaderSurface(monitor.Width, monitor.Height, monitor.Width, monitor.Height, true);
    }

    /// <summary>
    /// The window resized, went full screen, or landed on another monitor. Handed straight over: what each
    /// kind of change costs is <see cref="OutputWatch"/>'s to decide, and a resize in progress costs nothing.
    /// The measurement goes over as a callback so it is skipped entirely while nothing is playing — this fires
    /// for every <c>WM_SIZE</c> the shell sees, browsing included.
    /// </summary>
    private void OnGeometryChanged()
    {
        // 两档尺寸的兜底：系统那几条改形态的路（双击标题、Win+↑、拖到顶）只留下 WM_SIZE 这一个痕迹，
        // 而这里正是 WM_SIZE 的接收点。档位没变时它什么也不做（拖动改尺寸每几毫秒就来一次）。
        SyncChromeScale();
        if (Attached) ViewModel.SetDanmakuWindowForm(BigChrome, _window?.MonitorSize().Height ?? 0);
        if (Attached) ViewModel.NoteSurface(MeasureSurface);
    }

    /// <summary>
    /// 播放, from a poster, a row, a context menu or the 选集 picker. Straight through: what playing
    /// means is not a question about the visual tree.
    /// </summary>
    internal Task PlayAsync(
        EmbyItem item,
        EmbyItem? parent = null,
        PlaybackChoice? choice = null,
        IReadOnlyList<EmbyItem>? episodes = null) =>
        Attached ? ViewModel.PlayAsync(item, parent, choice, episodes) : Task.CompletedTask;

    private bool NoticeShown => ViewModel.PictureInHostWindow && _shell?.NoticeShown == true;

    /// <summary>
    /// 独立播放说明牌的唯一写手：画面不在本窗口（独立管线/外部 mpv.exe 后端）时替黑舞台说一句话，
    /// 否则收起。进场（<see cref="EnterPlayer"/>，此时多半还没有会话、按设置推算）与开播
    /// （<see cref="OnPlaybackStarted"/>，会话已就位、按后端表态）各问一次，两处曾各抄一遍同一段
    /// 三元表达式，2026-09-17 收敛到这里。
    /// </summary>
    private void UpdateStandaloneHint()
    {
        StandaloneHint.Visibility = ViewModel.PictureInHostWindow
            ? Visibility.Collapsed
            : Visibility.Visible;
        RefreshPlaybackShortcutHints();
    }

    /// <summary>浏览与播放交叠一小段，窗口接管与自动全屏在同一轮转完成。</summary>
    private void EnterPlayer()
    {
        if (_shell is null || _window is null || _onStage) return;

        _presentationGeneration++;
        _window.CaptureBrowseGeometry();
        _onStage = true;
        _playerPreferences.Start();
        ApplyChromeDuration(_playerPreferences.AnimationsEnabled);
        _inputSuspended = false;
        _videoTarget.RetainLastFrame = true;
        _window.FreeSizing = true;

        // 从这一拍起窗口归播放层用：浏览页在这期间量到的尺寸全是中间态（全屏／播放几何／浏览几何），
        // 按它们重排版面就是用户退出播放时看到的「媒体库上下跑一趟」。收在两条收摊路上，落定后再补判
        // 一次（见 HostWindow.PlayerLayer）。
        _window.SetPlayerLayer(true);
        UpdateStandaloneHint();
        if (ViewModel.PictureInHostWindow)
            _cursorVisibilityEvents ??= new CursorVisibilityEvents(_window.Handle, OnSystemCursorChanged);
        else
        {
            _cursorVisibilityEvents?.Dispose();
            _cursorVisibilityEvents = null;
        }

        Visibility = Visibility.Visible;
        Stage.Visibility = Visibility.Visible;

        // 退场底与压暗旋钮一定收掉：EnterPlayer 的入口闸只挡「已经在台上」，挡不住「上一次退场没走完
        // 就又进了播放」（换片、连播、用户手快）。一个留在屏上的退场底会盖住这一整趟播放。
        EndPlayerExit();
        // 同一个道理，退场淡出那一层也要撤：它按着上一部片子的最后一帧，不进这一页的树就没人替它收。
        CancelExitFade();
        if (_cursorHidden) _woke = "播放页就位";
        _chrome.Reset(Now);
        ResetChromeStrips();
        Render();
        PlaceOverlays();
        // 进场按上次保存的那一档立起窗口置顶（2026-11-20 用户令「持久化保存播放页面右上角的置顶状态，不再
        // 固定设置为置顶」）：没有自动跟随之后，这就是这一场播放从头到尾的那一档，直到用户再拨一次。
        // 独占模式画面不在宿主窗里，主窗口照旧不置顶。
        SetPinned(ViewModel.PictureInHostWindow && ViewModel.SavedPinTopmost);
        _polledKnown = false;

        // 心跳的参照点跟着这一次上台立起来：看门狗从这一刻开始计时，而不是从上一次上台（或者 0）。
        NoteTick();
        _ticker.Start();

        // 起播开了自动全屏时「一上来就整屏」（用户令 2026-09-25）：不在小窗里淡入再跳全屏，直接整屏，
        // 见 EnterFullscreenAtOnce。其余情形照旧在小窗里淡入、落定后走窗口交接（自动全屏关时那一句空转）。
        // 下面那条自动全屏判断之前先按宿主窗**这一刻的形态**摆一次两档尺寸（用户令 2026-09-28 更晚
        // 「跟独占一样，全屏的时候放大，窗口化的时候缩小」）：窗口是最大化进来的时侯，XAML 里那档初值
        // （窗口档）就不是这一档了 —— 大档那条路（EnterFullscreenAtOnce）自己会再摆一次，摆两次无害。
        ApplyChromeScale();
        var fullscreenEntry = ViewModel.PictureInHostWindow && WindowForms.WantsAutoFullscreen(
            ViewModel.AutoFullscreenOnPlayback, ViewModel.PlaybackLifecycleActive, _window.Form);
        if (fullscreenEntry)
        {
            EnterFullscreenAtOnce();
        }
        else
        {
            _startupHandoverPending = true;
            TransitionPage(entering: true, landed: () => _ = CompletePlayerEntranceAsync());
        }
        _window.PlaybackTitleBar = true;
        _videoTarget.SynchronizeGeometry();
        RestoreKeyboardFocus();
    }

    /// <summary>还原浏览几何只有一个落点，旧视频帧留到退场结束再释放。</summary>
    private void LeavePlayer()
    {
        if (_shell is null || _window is null || !_onStage) return;

        _presentationGeneration++;
        CancelWindowChange();
        _onStage = false;
        // 留下实际画出的姿势，撤掉进场时钟。否则迟到的进场完成会取消本次等待浏览页的计时器。
        CancelPageTransition();
        _inputSuspended = true;
        ResetChromeStrips();
        EndSpeedDrag();
        _pendingModifierShortcut = null;
        _ticker.Stop();
        ResetCover();
        EndWindowDrag();
        SetPinned(false);
        if (_cursorHidden) _woke = "播放退出";
        SetCursorHidden(false);
        HidePulse();
        ResetActivationDoubleClick();
        DropTapHold();
        _pulseMutedAt = null;
        _paused = null;
        FinishTimelineGesture();
        HideChapterPeek();
        RenderChapterTicks();
        ArrangeTransport();

        // 退场底先立起来 —— 它是「窗口跳变那几拍」的保险面。这一趟窗口**一个像素都不动**（见下），
        // 所以它铺的就是这一刻的客户区，立起来就是对的尺寸。
        BeginPlayerExit();
        PaintExit();

        // 细线必须在这一拍收掉，而且只能在这一层收。
        //
        // 2026-09-20 用户第四张截图里那条横贯中缝的白线就是它（量出来 3px 高、颜色 (224,228,234)）。
        // `Render()` 里那条判据早就加了 `!_inputSuspended`，可**退场这条路上从来没有人调过 Render()** ——
        // 于是那一句等于没写，细线保持播放时的「浮层收着 → 亮着」一路亮到本页收摊。不去调 Render()：
        // 那会把整排控件的可见性按 `_chrome` 当前状态重算一遍，而退场要的是「什么都不露」。
        ThinLine.Visibility = Visibility.Collapsed;

        // ① 外壳先放回来 —— 浏览页就位。这一页还盖在它上面，此刻看不出来。
        //
        // 2026-09-20 第三张截图（「不要显示这个画面啊，弄个动画过渡」）量出来的形状：上面 68% 是 Mica
        // （#0E1A27，DWM 采的壁纸）、下面 32% 是窗口底色 #16181C、中间一条白细线。根因是
        // `ShowPlayer(false)` 只把 ContentHost 从 Collapsed 放回 Visible，那棵树的第一帧要等下一次
        // Measure/Arrange 才画得上屏 —— 淡出走到后半段露出来的**还不是浏览页，是刚打开、还没画东西的
        // Mica**。所以放回来之后立刻强制一次布局，让浏览页在这一拍就把第一帧排出来。
        _shell.ShowPlayer(false);
        FullscreenGlyph.Glyph = Glyph(FullscreenEnterCode);
        SynchronizePlaybackLayout();

        // ② 这一页在**一个不动的窗口里**淡出：最后一帧由 DrivePlayerExit 逐拍溶解，底下露出来的是
        //    已经排好版的浏览页。
        //
        //    **2026-09-20 晚把「窗口还原」挪到落定之后（用户令「就不能直接切到主页，然后再调整窗口大小吗？」）。**
        //    原来窗口是在淡出**之前**还原的，理由是「那一跳被不透明舞台盖着，看不见」—— 盖得住 XAML，
        //    盖不住**呈现**：`SetWindowPos` 之后合成器会先吐一拍「新窗口尺寸 + 旧内容」，而这一页的内容
        //    （画面是挂在岛里的 SpriteVisual、面是 XAML）全都还按旧尺寸画着。用户第四张截图量到的
        //    形状就是这样：上面 68%（1514×846 ＝ 播放几何）是定在那里的最后一帧、下面 32% 是窗口底色
        //    #16181C、中间一条白细线。窗口迟一拍再动，那一拍就不存在了 —— 而迟的那一拍上屏的是浏览页，
        //    垫底那一条与浏览页同一个量级的深色，再出现也看不出（见 CompletePlayerExit）。
        //
        //    窗口还原本身也不再是这个函数的事：它挪进 CompletePlayerExit，而且只在这条路上才做
        //    （见 _restoreBrowseOnExit —— Detach 那条路也会调 CompletePlayerExit，但那时页面可能根本
        //    没上过台，把窗口掰回上一次记下的浏览几何是无事生非）。
        // ③ **不立刻溶解**（2026-09-20 晚，用户令「退出的时候不第一时间去掉画面，等背景图加载出来之后
        //    再无缝替换」）。上面 ① 的 ShowPlayer(false) 让浏览页就位，但它那张背景图（主页轮播、详情页
        //    背景）要一次网络往返才到；溶解只有 240ms，图没到就溶解完，露出来的正是用户截图里那块发灰的
        //    空页面。改成先按住最后一帧（BeginPlayerExit 已立起铺满与放宽的保险丝），等浏览页报就绪
        //    （ActiveContentReady）再起同一条溶解轨道，中间那块灰就不存在了 —— 全文在 ExitWhenBrowseReady。
        //
        //    **2026-09-25 起，从按返回走的那条路（ReturnToBrowseBeforeStopAsync）不走这一趟了**（用户令
        //    「退出播放窗口化的一瞬间会有视频的残留画面，不能直接切回主页吗」）。那条路把最后一帧交在一块
        //    不随窗口变形的覆盖层上，本页此刻是一块空舞台 —— 再走溶解，屏上只剩一块近黑在慢慢淡。它当拍
        //    收摊，屏上由那块覆盖层接着，撤层时就是主页。其余收摊路（Detach、真收摊）照旧走等就绪与溶解：
        //    它们没有覆盖层，这一趟仍是那几条旧账的解。
        _restoreBrowseOnExit = true;

        var snap = _exitSnap;
        _exitSnap = false;
        if (snap || !_playerPreferences.AnimationsEnabled) CompletePlayerExit();
        else ExitWhenBrowseReady();
    }

    /// <summary>
    /// 退场落定之后才把 Mica 打开。<b>刻意晚于整页淡出</b>（见 `LeavePlayer` 里那段注释）：
    /// 淡出期间开它，漏出来的就是一块壁纸采样面；等到这一页与退场底都收干净、浏览页已经在屏上了再开，
    /// 它只是浏览态该有的那层底，谁也看不见它被打开过。
    /// </summary>
    private void RestoreBrowseBackdrop()
    {
        if (_window is not null) _window.VideoVisible = false;
    }

    /// <summary>
    /// 把整棵树按**当前**客户区强制排一次版。
    /// <para>
    /// 走的是 <c>HostWindow.SynchronizeContentLayout</c>（它量的就是 <c>_content</c> 那棵树，这一页
    /// 在里头），不在这里另写一遍 —— 同一件事只有一个落点是这个程序的规矩。
    /// </para>
    /// <para>
    /// 为什么退场非要在窗口动的前后各来一次：那一刻页面的 <c>Stage</c> 与 <c>ExitBackdrop</c> 铺的
    /// 是「这一刻的客户区」，而窗口马上就要变高。少这一次，中间那几拍里新露出来的那一条既没有舞台
    /// 也没有退场底，Mica（<c>VideoVisible=false</c> 会把它重新打开）与窗口底色 <c>BaseBrush</c>
    /// 就会各露一块 —— 2026-09-20 用户第二张截图里那两截色即此。
    /// </para>
    /// <para>
    /// <b>2026-09-20 晚起，退场那一趟的三次调用换了位置</b>（窗口还原挪到落定之后）：<c>LeavePlayer</c>
    /// 里两次（外壳放回来之后一次、淡出开始之前一次），加上 <c>CompletePlayerExit</c> 里窗口改完尺寸那次。
    /// 现在要护的是两棵树 —— 淡出期间护的是「这一页 + 它底下那棵浏览页」，改尺寸那一次护的是
    /// 「浏览页该排多高」。
    /// </para>
    /// </summary>
    private void SynchronizePlaybackLayout() => _window?.SynchronizeContentLayout();

    /// <summary>A new file is on screen, so the chrome starts its countdown from now.</summary>
    private void OnPlaybackStarted()
    {
        if (!Attached || !_onStage) return;
        EndWindowDrag();
        ResetActivationDoubleClick();
        DropTapHold();
        // Whatever the last file's pause state was, this one has not been paused by anybody yet.
        _paused = null;

        // 读数缓存刚被换片清空：先把右键菜单要的那几条读回来，这一场第一次右键才不是少行的那一版
        // （2026-12-12「字幕栏偶发功能显示不全」，见 PlayerMenuRefresh）。
        _ = WarmPictureReadingsAsync();

        // 初次进场已处理自动全屏；这里仍覆盖换集与后端改变画面归属的情况。
        if (!ViewModel.PictureInHostWindow)
        {
            _window!.Fullscreen = false;
            // 直接改窗口不经过 ApplyFullscreen —— 两档尺寸按宿主窗**这一刻的形态**归位（用户令 2026-09-28
            // 两档尺寸；更晚那条令把大档放宽到「全屏或最大化」）。
            ApplyChromeScale();
            SetPinned(false);
        }
        ViewModel.SetDanmakuWindowForm(BigChrome, _window?.MonitorSize().Height ?? 0);
        UpdateStandaloneHint();
        // 进场轨道还在飞时不在这里跳窗：快启动的片子（本地小文件）这条事件来得比换手早，抢在淡入
        // 呈现之前跳窗就是把「旧尺寸内容钉在放大后的窗口左上角」放出来。交给淡入换手上那条
        // EnterAutoFullscreen；换集时没有进场轨道，照旧当拍落位。
        //
        // 2026-09-20：判断归一到 WindowForms.WantsAutoFullscreen（与进场换手、独占模式那两处同一句）。
        // lifecycleActive 在这里恒为真 —— 能收到开播应答就是在真播放；窗口形态问的是这一刻的真实形态。
        if (!_startupHandoverPending && !_poseDriver.Entering && WindowForms.WantsAutoFullscreen(
            ViewModel.AutoFullscreenOnPlayback, lifecycleActive: true, _window!.Form))
            SetFullscreen(true);

        // 第九报（2026-09-15）：姓名牌。用户报「屏幕一全屏播放时，屏幕二的 AyuGram 收到消息会唤起屏幕一
        // 静止隐藏的鼠标指针」排查期间，日志里成串「未标注的显示路径」三连的另一半元凶：连播换集时上一集
        // 的光标还藏着，这里 Reset+Render 无声把它放回，显示行只打默认串。挂名「新的播放开始了」——
        // 全屏内换集后光标先冒一下再藏，日志从此说得出是这条路，而不是无名路。
        if (_cursorHidden) _woke = "新的播放开始了";

        _chrome.Reset(Now);
        ResetChromeStrips();
        Render();
    }

    /// <summary>The marks were replaced: the ticks are stale and any preview is of the wrong file.</summary>
    private void OnChaptersChanged()
    {
        HideChapterPeek();
        RenderChapterTicks();
        RenderTimelineLayers();
        ArrangeTransport();
        PictureMenu.Items.Clear();
        _pictureChecks.Clear();
    }

    /// <summary>
    /// The four things one status snapshot means to the tree rather than to a binding: the tooltip
    /// converter's run time, the tick layout the duration was missing when the marks arrived, the chrome's
    /// 「stay up while loading」 rule, and the badge that acknowledges a pause or a resume.
    /// </summary>
    private void OnStatusApplied(PlayerStatus status)
    {
        _seekClock.DurationSeconds = status.Duration;
        RenderTimelineLayers();
        UpdateTimelineMaterial();

        // 「这一场播放真的开始了」是**事件**不是状态：它一次性到，而遮罩等的正是它。放在这里转交而不是
        // 每拍去问，是因为它来了之后才有必要唤醒那条等待 —— 之外的时候遮罩的计时器自己在数。
        if (status.PictureStarted) NotePictureStarted();

        // The marks were known before the duration was, and they cannot be placed without it.
        if (Math.Abs(status.Duration - _ticksFor) > 0.001) RenderChapterTicks();

        // Only 「still loading」 pins the chrome now, and even that is belt and braces: the opaque handover
        // cover is over the picture for the whole of it. Pause used to pin it as well, on the reasoning
        // that a frozen frame has nothing to watch — but 「别什么进度条标题音量条都持久显示在画面上」, and a
        // paused frame is usually exactly the thing someone stopped to look at. Pause says so with the
        // badge below instead, and then gets out of the way.
        if (_chrome.SetKeep(!status.Loaded, Now))
        {
            // A loading hold that pulls the cursor back out of a hide says so by name, not by the default.
            if (!status.Loaded && _cursorHidden) _woke = "画面加载中";

            // 第九报（2026-09-15，用户原话「你直接抄这些开源项目吧」这一轮）：加载完成的撤销也要挂名。
            // 15:42:52.924 自检现场：探针藏起光标 1.25 秒后，被探针自己的 Pump 派发的 VM 快照在这里
            // 翻掉 KeepChrome——SetKeep(false) 重盖活跃时钟 → Settle 翻转 → Render → 光标同步路
            // （SetCursorHidden(_chrome.CursorHidden)）把页面领跑的藏匿掀了，显示行打了「未标注的
            // 显示路径」，13 条下游判据连带全红（负计数锁的判据其实全绿）。常态播放里这条路和藏匿
            // 永不同现（加载中 chrome 挂着、光标本就显示），但姓名牌制度的意义正是让「未标注」
            // 可追查——见了就得修，修的第一步是让它自报家门。
            else if (_cursorHidden) _woke = "画面加载完成";

            Render();
        }

        // The badge follows the edge rather than the state: status says the same thing some twenty times a
        // second, and the first edge of a playback is the file opening rather than anyone pressing anything.
        if (!status.Loaded || _paused == status.Paused) return;

        var opening = _paused is null;
        _paused = status.Paused;
        if (!opening && !ViewModel.TimelinePauseFeedbackSuppressed) Pulse(status.Paused);

        // 置顶不跟播放/暂停走（2026-11-20 用户令「持久化保存播放页面右上角的置顶状态，不再固定设置为
        // 置顶」）：2026-09-29～2026-11-20 那条「播放时自动置顶，暂停时自动取消置顶」已撤。置顶只由
        // 用户拨那颗键／T 键（TogglePinByHand）改，进场按上次保存的那一档立起（EnterPlayer），
        // 播放与暂停一个像素都不碰它。
    }

    /// <summary>
    /// Shows the 暂停/播放 badge for its fifth of a second — 「暂停后显示一秒暂停图标就行（开启播放也弄个一秒的
    /// 动画）」, shortened by 「把暂和开始的动画改为 0.2 秒」. The shape is the state that was just entered, not
    /// the transport button's 「what pressing me does」 — which is why the two are the opposite way round from
    /// the action shown on <see cref="PlayButton"/>.
    /// <para>
    /// Silent for a moment after a double tap. That gesture cancels or undoes a pause, and its own status edge
    /// is still on its way back from mpv; the badge saying 「playing」 about an undo nobody asked for is exactly
    /// the flashing 「双击画面全屏的时候会触发暂停和开始」 reported.
    /// </para>
    /// <para>
    /// One white shape and nothing behind it — 「点击画面暂停和开始的图标要纯白色，去掉灰色」. What it cost is
    /// written down at <see cref="PulseArt"/>: over a nearly white frame the badge is not visible.
    /// </para>
    /// </summary>
    private void Pulse(bool paused)
    {
        if (Muted) return;

        PulseShape.Data = paused ? _pauseArt : _playArt;
        PulseBadge.Visibility = Visibility.Visible;

        // Restarted rather than layered: a second toggle inside the first fifth of a second is one new
        // acknowledgement, not two overlapping ones.
        PlayPulse(_onStage ? _playerPreferences.AnimationsEnabled : HomeMotion.AnimationsEnabled);
    }

    private void PlayPulse(bool animate)
    {
        _pulse.Stop();
        // 关闭动效仍保留 200 ms 的静态反馈，透明度与缩放始终为 1。
        if (!animate)
        {
            PulseBadge.Opacity = 1;
            PulseScale.ScaleX = PulseScale.ScaleY = 1;
        }
        foreach (var (frame, value) in _pulseFrames) frame.Value = animate ? value : 1;
        _pulse.Begin();
    }

    private void SettlePulse()
    {
        if (PulseBadge.Visibility != Visibility.Visible || _pulse.GetCurrentState() != ClockState.Active) return;
        var elapsed = _pulse.GetCurrentTime();
        PlayPulse(false);
        _pulse.SeekAlignedToLastTick(elapsed);
    }

    /// <summary>Takes the badge away now, animation and all. Shared by the way out and by the double tap.</summary>
    private void HidePulse()
    {
        _pulse.Stop();
        PulseBadge.Visibility = Visibility.Collapsed;
    }

    /// <summary>
    /// Whether a double tap has just been dealt with, and the badge is therefore saying nothing. Measured as a
    /// span rather than counted as a number of status edges: the undo travels to mpv and back, so it may
    /// arrive early, late, or be coalesced away entirely — and a counter that never came down would eat the
    /// badge for every real pause after it.
    /// </summary>
    private bool Muted =>
        (_pulseMutedAt is { } at && Now - at < PictureTap.PulseMuteMilliseconds)
        || (_handoffMutedAt is { } handoff && Now - handoff < HandoffPulseMuteMilliseconds);

    /// <summary>
    /// 切换窗口那一趟的静默跨度。取一千八百毫秒是照最坏那一趟量的：抓帧上限 750 ＋ 窗口切换几十毫秒
    /// ＋ 等画面就绪上限 750 ＋ mpv 把 pause 状态报回来的那一程。**宁长不短**：短的代价是屏中间闪出一个
    /// 用户没按过的暂停徽标，长的代价只是这一秒八里真按了暂停也不画徽标（播放状态本身仍然是对的）。
    /// </summary>
    private const long HandoffPulseMuteMilliseconds = 1800;

    /// <summary>
    /// The badge's fifth of a second is up. Collapsed rather than merely left at zero opacity: a transparent
    /// element is still measured and arranged on every frame the player draws.
    /// </summary>
    private void OnPulseCompleted(object? sender, object e)
    {
        // 同一故事板已被下一次暂停或恢复重启时，上一轮的完成通知不能收起新图标。
        if (_pulse.GetCurrentState() != ClockState.Active) HidePulse();
    }

    /// <summary>
    /// 工具用（<c>--hide-cursor</c>）：把播放层摆上来、十赫兹那颗计时器照常跑，然后什么都不动 —— 两秒后指针就
    /// 该消失。一个字节的视频都不播。
    /// <para>
    /// 走 <see cref="EnterPlayer"/> 而不是自己拼一遍：那一处已经把「摆上播放层、重置显隐规则、忘掉指针位置、起
    /// 计时器、拿走焦点」一气做完，而这件事要的正是一次完整的进场。空的视频子窗口关掉 —— 没有片子，留着只是一块
    /// 黑。日志那一行印指针此刻归谁，观察脚本读它。
    /// </para>
    /// </summary>
    internal void HoldCursorForDemo()
    {
        if (!Attached) return;

        EnterPlayer();
        _window!.VideoVisible = false;

        Log.Info(Category, $"--hide-cursor：播放层已摆上，指针在窗口里={PointerInside()}，{PointerOwner()}");
    }

    /// <summary>
    /// 缩放窗口时按画面比例联动 / 窗口化时视频有黑边: the shape the window holds its client area in while an
    /// edge is dragged, and a one-off reshape so the first frame of a film is not letterboxed either.
    /// Zero is 「the picture has released the window」 — from then on the window resizes however the pointer
    /// says, and it keeps whatever shape the film left it in（「锁定窗口比例大小」曾经在这一刻把它拽回 16:9，
    /// 那个开关 2026-09-05 删掉了）。
    /// <para>
    /// 非零这一支是画面第一次碰窗口的地方，而写比例那一下本身就是「先把播放前那份几何记下来」的时刻
    /// （<see cref="HostWindow.PictureAspect"/> 的 setter 里做），所以这里只管整形。
    /// </para>
    /// </summary>
    private void OnPictureAspectChanged(double aspect)
    {
        if (_window is null) return;

        // 独立播放：画面在 mpv 自建的顶层窗口里，本窗口的形状跟它没有关系 —— 比例锁与一次性整形
        // 都只在「画面在本窗口」时有意义，否则就是把一块没有画面的窗口掰成片子的宽高比
        // （实机实录 2026-09-17：1515x851 被掰成 1515x629，用户对着黑窗问「这是什么情况」）。
        if (!ViewModel.PictureInHostWindow) return;

        // 画面自己的比例同时交给合成层：退出播放保留的那一帧要按视频的比例摆，而它此时拿不到缓冲
        // （链已交还），又不能让全屏时含黑边的缓冲尺寸顶替。详见 CompositionVideoTarget.PictureAspect。
        _videoTarget.PictureAspect = aspect;
        _window.PictureAspect = aspect;
        if (aspect <= 0) return;

        if (_onStage && ViewModel.AutoFullscreenOnPlayback
            && (_startupHandoverPending || FullscreenWanted == true || ViewModel.CoverUp)) return;

        _window.FitToPicture();
    }

    /// <summary>
    /// 片子码流自己的比例，只交给合成层一件事：退场保留那一帧按它定位。与
    /// <see cref="OnPictureAspectChanged"/> 刻意分开 —— 那个数在窗口里被 letterbox/panscan 之后就是
    /// 窗口比例，拿它摆最后一帧会让画面缩成一条窄带（2026-09-20 用户截图那条「丑」）。
    /// </summary>
    private void OnSourceAspectChanged(double aspect) => _videoTarget.SourceAspect = aspect;

    private static string Glyph(int codepoint) => char.ConvertFromUtf32(codepoint);

    /// <summary>
    /// One of <see cref="PulseArt"/>'s outlines as a <c>PathGeometry</c>: a straight step becomes a
    /// <c>LineSegment</c>, an arc step becomes the clockwise minor <c>ArcSegment</c> the data promises
    /// (see <see cref="PulseStep"/> — clockwise is a contract with the point order, and this place only
    /// translates it faithfully).
    /// <para>
    /// Built here rather than declared in the markup because the numbers are worth a test: each figure carries
    /// its corner polygon, so 「the weight class the badge sits in」 is exactly <see cref="PulseArt.Bounds"/>
    /// (the rounded outline is cut inward from it and never exceeds it), and PlaybackTests pins that box —
    /// centred — against the one the glyph two generations ago was measured into.
    /// </para>
    /// </summary>
    private static Geometry Build(IReadOnlyList<PulseFigure> figures)
    {
        var geometry = new PathGeometry();

        foreach (var figure in figures)
        {
            var path = new PathFigure
            {
                StartPoint = new Point(figure.Start.X, figure.Start.Y),
                IsClosed = true
            };

            foreach (var step in figure.Steps)
            {
                var point = new Point(step.X, step.Y);
                if (step.Arc)
                    // WinUI 的 ArcSegment 只有无参构造，靠属性赋值；也没有 WPF 那个 IsStroked。
                    path.Segments.Add(new ArcSegment
                    {
                        Point = point,
                        Size = new Size(step.Radius, step.Radius),
                        RotationAngle = 0,
                        IsLargeArc = false,
                        SweepDirection = SweepDirection.Clockwise
                    });
                else
                    path.Segments.Add(new LineSegment { Point = point });
            }

            geometry.Figures.Add(path);
        }

        return geometry;
    }
}
