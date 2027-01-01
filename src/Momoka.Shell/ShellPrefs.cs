using Momoka.Configuration;
using Momoka.Infrastructure;
using Momoka.Theming;

namespace Momoka.Shell;

/// <summary>
/// 界面那一组设置改完当场生效的那一根线：图片缓存上限、主页版面（次序和勾选）、主页轮播开关。
/// <para>
/// 侧边栏单独通知外壳，避免一次纯布局切换让主页重建货架、重新查询。导入和恢复默认仍通知所有订阅方。
/// </para>
/// 存在的理由是设置页在它自己那个窗口里（<c>SettingsWindow</c>）。它手上有设置文档，可是没有主窗口的 HWND，
/// 也没有外壳那一页 —— 而这些开关要动的正是那两样。<see cref="ThemeHost.Changed"/> 早就是这个形状了：
/// 一个静态事件，改设置的那一头喊一声，屏幕上那几头各自跟上。这里照抄，不新发明。
/// </para>
/// <para>
/// 事件带的是整份 <see cref="UiSettings"/> 而不是「哪个开关变了」：订阅方各读自己关心的那一条，于是加第四个
/// 开关不用改这个文件，也不用改别的订阅方。设置文档本来就是各处共用的那一份对象，传它不多一次拷贝。
/// </para>
/// <para>
/// 静态事件就要退订，订阅方各自负责：主页在 <c>Unloaded</c> 里退（每次导航都是新实例），外壳那一页和
/// <c>App</c> 不退，因为它们活得和进程一样久。
/// </para>
/// </summary>
public static class ShellPrefs
{
    /// <summary>界面那一组设置改了。参数是改完之后的那一份。</summary>
    public static event Action<UiSettings>? Changed;

    // 调整磁盘预算和轮换时间都不改变主页的查询条件。
    public static event Action<UiSettings>? ImageBudgetChanged;
    public static event Action<UiSettings>? CarouselDwellChanged;

    public static void ApplyImageBudget(UiSettings ui) => ImageBudgetChanged?.Invoke(ui);
    public static void ApplyCarouselDwell(UiSettings ui) => CarouselDwellChanged?.Invoke(ui);

    /// <summary>主页只重排已读到的媒体库入口，保留轮播和其它货架。</summary>
    public static event Action<UiSettings>? HomeLibraryEntriesChanged;

    /// <summary>只更新主页媒体库入口的封面显示，切换预设不重新查询媒体数据。</summary>
    public static event Action<UiSettings>? HomeLibraryCoverChanged;

    public static void NotifyHomeLibraryCover(UiSettings ui) => HomeLibraryCoverChanged?.Invoke(ui);

    /// <summary>
    /// 主页封面能不能用鼠标拖动翻页（2026-11-23）。只换交互开关，不重读数据、不重排货架 ——
    /// 接着 <see cref="Changed"/> 走会让一次纯交互切换触发整页重载。
    /// </summary>
    public static event Action<UiSettings>? HomeDragPagingChanged;

    public static void ApplyHomeDragPaging(UiSettings ui) => HomeDragPagingChanged?.Invoke(ui);

    /// <summary>
    /// 设置 → 通知 →「Emby 实时库通知」改了（默认关闭，用户令 2026-12-22）。只重挂主页实时通道：
    /// 关闭时断开 Emby，开启时按 E-001 的握手例外重连；不重读货架，也不影响 Jellyfin/Plex 连接。
    /// </summary>
    public static event Action<UiSettings>? EmbyRealtimeChanged;

    public static void ApplyEmbyRealtime(UiSettings ui) => EmbyRealtimeChanged?.Invoke(ui);

    public static void ApplyHomeLibraryEntries(UiSettings ui)
    {
        ApplySidebar(ui);
        HomeLibraryEntriesChanged?.Invoke(ui);
    }

    public static event Action<UiSettings>? SidebarChanged;

    public static void ApplySidebar(UiSettings ui) => SidebarChanged?.Invoke(ui);

    /// <summary>启动、切换档位或 GPU 及恢复偏好共用。单独切换时不重查主页或重排详情。</summary>
    public static void ApplyMotion(UiSettings ui) =>
        Views.HomeMotion.ApplyPreference(ui.AnimationLevel, ui.GpuAnimationsEnabled, ui.UiAnimationHardwareAcceleration);

    /// <summary>按钮底色、背景图和沉浸模式只更新画面，不触发主页重新查询。</summary>
    public static event Action<UiSettings>? AppearanceChanged;

    public static void ApplyAppearance(UiSettings ui)
    {
        // 显示模式也决定外壳导航；先落定侧栏与标题栏，再让当前详情重排，不通知主页重新查询。
        ApplySidebar(ui);
        AppearanceChanged?.Invoke(ui);
    }

    public static ThemeColor AppearanceColor(bool backdrop, UiSettings ui)
    {
        // 拾色器预览随沉浸模式的按钮底色、背景色调两行一起退役（2026-12-21），这里直接读保存的值。
        var value = backdrop ? ui.BackdropColor : ui.ControlBackgroundColor;
        return ThemeColor.Parse(HtmlColor.TryParse(value, out var rgb) ? HtmlColor.Format(rgb)
            : backdrop ? UiSettings.DefaultBackdropColor : UiSettings.DefaultControlBackgroundColor);
    }


    public static event Action<UiSettings>? DetailLayoutChanged;

    public static void ApplyDetailLayout(UiSettings ui) => DetailLayoutChanged?.Invoke(ui);

    /// <summary>
    /// 「隐藏没有封面的演职人员」改了：详情页那一排要按新值重排，不重建整页、也不重新读条目。
    /// <para>
    /// 单独一根线而不是搭 <see cref="DetailLayoutChanged"/> 的车：那一根说的是「哪几块卡片、什么次序」，
    /// 订阅方收到就去重排版面；这一根只换演职人员那一排里的人。搭车也错不了（重排里带一句值没变就退出的
    /// 守卫），可下一处照着搭车的地方就分不清哪根线是干什么的了。
    /// </para>
    /// </summary>
    public static event Action<UiSettings>? DetailCastChanged;

    public static void ApplyDetailCast(UiSettings ui) => DetailCastChanged?.Invoke(ui);

    public static event Action? ShortcutsChanged;

    public static void ApplyShortcuts() => ShortcutsChanged?.Invoke();

    /// <summary>
    /// 「非前台窗口无法点击画面播放/暂停」改了（播放页右键菜单「导航」组；2026-11-20 新增，2026-12-11 改名并
    /// 反向、默认打开）。集成模式读的是同一个设置单例，下一次按下就认，不需要通知；独占模式按这条设置开关的地方
    /// 住在 mpv 的 uosc 脚本里（那里读不到设置文件），只能由这一根线把新值推给正在播的视频窗。菜单里拨动的那
    /// 一下由 <c>PlayerViewModel</c> 直接推；这一根线管的是恢复默认／恢复配置把 Playback 整组抄回去之后那一拍。
    /// </summary>
    public static event Action? ActivationClickChanged;

    public static void ApplyActivationClick() => ActivationClickChanged?.Invoke();

    /// <summary>播放页文件信息、实时网速的显示偏好恢复后立即更新两条播放管线。</summary>
    public static event Action? PlayerDisplayChanged;

    public static void ApplyPlayerDisplay() => PlayerDisplayChanged?.Invoke();

    public static event Action? DanmakuChanged;

    public static void ApplyDanmaku() => DanmakuChanged?.Invoke();

    public static event Action? SubtitleTranslationChanged;

    public static void ApplySubtitleTranslation() => SubtitleTranslationChanged?.Invoke();

    /// <summary>
    /// 预告片那一组设置改完当场生效的那一根线。封面悬停面板与详情页没有设置服务，读的是这里保存的当前
    /// 那一份；启动、设置页改值、恢复默认和恢复配置三处都喊 <see cref="ApplyTrailers"/>。
    /// </summary>
    public static event Action<TrailerSettings>? TrailerChanged;

    public static TrailerSettings Trailers { get; private set; } = new();

    public static void ApplyTrailers(TrailerSettings trailer)
    {
        Trailers = trailer ?? new TrailerSettings();
        TrailerChanged?.Invoke(Trailers);
    }

    /// <summary>由设置页那一头喊：这一份刚改过，请各位跟上。</summary>
    public static void Apply(UiSettings ui)
    {
        // 「封面文字对齐」先落地：它只改卡片的排法，改完屏上那些卡片各自重画，不重建货架、不重读条目。
        CardCaption.Apply(ui.CardCaptionAlignment);
        ApplyMotion(ui);
        ApplyAppearance(ui);
        ApplyDetailLayout(ui);
        ApplyDetailCast(ui);
        NotifyHomeLibraryCover(ui);
        ApplyHomeDragPaging(ui);
        ApplyImageBudget(ui);
        ApplyCarouselDwell(ui);
        Changed?.Invoke(ui);
    }
}
