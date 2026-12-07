using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Dispatching;
using Momoka.Configuration;
using Momoka.Danmaku;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.MoviePilot;
using Momoka.Playback;
using Momoka.Services;
using Momoka.Scrobbling;
using Momoka.Shell.Localization;
using Momoka.Shell.Media;
using Momoka.Shell.Platform;
using Momoka.Shell.Security;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Momoka.Updates;

namespace Momoka.Shell.Composition;

/// <summary>
/// Registers everything the app lives on, once, and hands back the container that owns it.
/// <para>
/// This replaces a composition root that did the same wiring with <c>new</c>. What is gained is not
/// brevity — the registrations below are longer than the constructor was — but two things the hand-written
/// version could not offer. A view model can now declare the one capability it needs, and get that instead
/// of a handle on everything; and <see cref="ServiceProviderOptions.ValidateOnBuild"/> turns a dependency
/// nobody registered into a startup failure that names it, where before it would surface much later as a
/// null reference on whichever page happened to touch it first.
/// </para>
/// <para>
/// The container lives in this project and not in Core, deliberately: Core takes no package references at
/// all, which is what lets the console test runner load it. The services it registers are plain classes
/// there, constructible by hand, so a test can build one without a container and the container is the only
/// thing that needs the package.
/// </para>
/// </summary>
internal static class ShellServices
{
    /// <summary>
    /// Builds the container. Takes the paths <see cref="Program"/> already resolved and migrated, rather
    /// than reaching for <see cref="AppPaths.Default"/> again: the migration from the pre-rename data
    /// directory has to have happened before anything reads settings.json, and only the entry point knows
    /// it did.
    /// </summary>
    internal static ServiceProvider Build(AppPaths paths, bool selfCheck = false)
    {
        paths.EnsureCreated();

        var services = new ServiceCollection();

        // ---- the ground floor: where files live and how secrets are protected -------------------------
        services.AddSingleton(paths);
        // 代理地址每次建 WebView2 环境时从设置里现读：设置页改了代理，下一次打开的预告就用新地址。
        services.AddSingleton(provider => new YouTubeSession(
            Path.Combine(paths.WebViewDirectory, "youtube"),
            () => provider.GetRequiredService<AppSettings>().Network.ProxyServer));
        services.AddSingleton<ISecretProtector>(DpapiSecretProtector.Instance);
        services.AddSingleton<BangumiClient>();
        services.AddSingleton(provider => new DoubanSession(Path.Combine(paths.WebViewDirectory, "douban"), provider.GetRequiredService<IUiDispatcher>()));
        services.AddSingleton<IDoubanScrobblingClient>(provider => provider.GetRequiredService<DoubanSession>());
        services.AddSingleton(provider =>
        {
            var settings = provider.GetRequiredService<AppSettings>();
            var dispatcher = provider.GetRequiredService<IUiDispatcher>();
            return new ScrobblingService(settings, provider.GetRequiredService<ISecretProtector>(),
                provider.GetRequiredService<BangumiClient>(), provider.GetRequiredService<IDoubanScrobblingClient>(),
                (site, outcome, reason) => dispatcher.Post(() =>
                {
                    if (!settings.Scrobbling.NotifyOnFailure) return;
                    var title = (site, outcome) switch
                    {
                        (ScrobblingProvider.Bangumi, ScrobblingRecordOutcome.Skipped) => "Bangumi 打格子已跳过",
                        (ScrobblingProvider.Douban, ScrobblingRecordOutcome.Skipped) => "豆瓣打格子已跳过",
                        (null, ScrobblingRecordOutcome.Skipped) => "Bangumi 和豆瓣打格子已跳过",
                        (ScrobblingProvider.Bangumi, ScrobblingRecordOutcome.Failed) => "Bangumi 打格子失败",
                        (ScrobblingProvider.Douban, ScrobblingRecordOutcome.Failed) => "豆瓣打格子失败",
                        (null, ScrobblingRecordOutcome.Failed) => "Bangumi 和豆瓣打格子失败",
                        _ => null
                    };
                    if (title is not null) SystemNotification.Show(UiText.Translate(title), UiText.Translate(reason));
                }), identityLookup: provider.GetRequiredService<MoviePilotService>(),
                recordsPath: selfCheck ? null : paths.ScrobblingRecordsFile);
        });
        services.AddSingleton<SubtitleTranslationCredentials>();
        services.AddSingleton(_ => new Momoka.Translation.SubtitleTranslationClient());
        services.AddSingleton<Momoka.Shell.Services.SubtitleTranslationController>();
        services.AddSingleton(provider => new DandanPlayBuiltInCredentialSource(
            provider.GetRequiredService<ISecretProtector>(),
            Path.Combine(paths.Root, "cache", "danmaku", "builtin-credential.bin")));
        services.AddSingleton(provider => new DandanPlayClient(
            provider.GetRequiredService<AppSettings>(),
            Path.Combine(paths.Root, "cache", "danmaku"),
            credentials: provider.GetRequiredService<DandanPlayBuiltInCredentialSource>()));
        services.AddSingleton(new DanmakuMatchStore(paths.DanmakuMatchCacheFile));
        services.AddSingleton<SettingsStore>();

        // The settings object is loaded once and then edited in place by the settings page, so it has to
        // be a singleton rather than something re-read per request: two instances would mean an edit on
        // one page invisible to the next. EnsureDeviceId runs here, on the way in, for the same reason it
        // used to run in the composition root — every request the session makes carries the device id.
        services.AddSingleton(provider =>
        {
            var store = provider.GetRequiredService<SettingsStore>();
            var settings = selfCheck ? store.LoadStrict() : store.Load();
            // Reapply the run policy even if the copied settings were edited before this reload.
            // Normal startup keeps the user's custom output directory and window preference.
            if (selfCheck) SelfCheckRun.IsolateSettings(paths, settings);
            return settings.EnsureDeviceId();
        });

        // ---- the server -------------------------------------------------------------------------------
        services.AddSingleton<CredentialVault>();
        services.AddSingleton(provider =>
            DeviceIdentity.Create(provider.GetRequiredService<AppSettings>().DeviceId, AppIdentity.Version));
        services.AddSingleton<EmbySession>();
        services.AddSingleton(provider => new DetailHeroCache(provider.GetRequiredService<EmbySession>()));
        services.AddSingleton<BrowseSnapshotStore>();

        // 本次运行里删掉媒体库文件的条目。服务器元数据要等下一次扫描才消失，这一份让主页在那之前不再展示它们；
        // 它是单例、只有内存，程序关掉就没了（用户令 2026-11-03：隐藏状态不要持久化）。
        services.AddSingleton<RemovedMedia>();
        // 主页「最近添加」上手动标成已看的条目，本次运行里不再出现（2026-11-17 用户令）。同样是单例、只在内存，
        // 但它只挡主页那几排，不参与删除，也不影响媒体库与详情页。
        services.AddSingleton<HiddenWatchedMedia>();
        services.AddSingleton<Momoka.Shell.Services.FnNasLibraryRemovalService>();

        // The disk budget comes from the settings document rather than from a literal here: it is a row on the
        // 界面 card now, and it can change while the app runs — see EmbyImageStore.Retarget and the line in
        // App.OnLaunched that hands a changed one over.
        services.AddSingleton(provider => new EmbyImageStore(
            provider.GetRequiredService<EmbySession>(),
            paths.ImageCacheDirectory,
            ImageCachePolicy.BudgetBytes(provider.GetRequiredService<AppSettings>().Ui.ImageCacheMegabytes)));

        // ---- the player -------------------------------------------------------------------------------
        services.AddSingleton(provider =>
            new ShaderGroupResolver(provider.GetRequiredService<AppSettings>().Shaders));
        services.AddSingleton(provider => new PlaybackPlanner(
            provider.GetRequiredService<AppSettings>(),
            provider.GetRequiredService<ShaderGroupResolver>(),
            paths.ShaderCacheDirectory,
            paths.ScreenshotDirectory,

            // 字幕字体随程序走的那一个目录（assets/fonts，构建和发布都把它拷在 exe 旁边），交给 mpv 的
            // sub-fonts-dir。v19 起不再自带任何字幕字体（默认微软雅黑 UI 半粗是系统字体），这个目录现在是
            // 空的或不存在，mpv 能容忍；留着这条是为了往里丢字体就能被认出来，不必改代码。
            Path.Combine(AppContext.BaseDirectory, "fonts")));
        services.AddSingleton<ShaderStaging>();
        services.AddSingleton<PlaybackBackendFactory>();

        // 音频输出设备. The concrete class rather than an interface, per the rule about not inventing one for a
        // single implementation — it has one public method and that is already the whole surface the settings
        // page should see. It is handed 「where libmpv is」 as a closure so the search stays LibMpvBackend's.
        services.AddSingleton(provider => new AudioDeviceCatalogue(
            () => LibMpvBackend.Locate(provider.GetRequiredService<AppSettings>().Mpv)));

        // The factory is handed over as a method group, which is how PlaybackService gets a new backend per
        // playback without ever naming either of them — switching 播放后端 in the settings takes effect on
        // the very next play.
        services.AddSingleton(provider => new PlaybackService(
            provider.GetRequiredService<EmbySession>(),
            provider.GetRequiredService<AppSettings>(),
            provider.GetRequiredService<PlaybackBackendFactory>().Create,
            provider.GetRequiredService<PlaybackPlanner>(),

            // 设备核对（2026-09-30）：起播前拿设备目录对一遍设置里挑的端点，已不在线就退回系统默认。
            // 目录与播放服务同进程单例 —— 设置页枚举过一次的结果，起播核对直接复用。
            provider.GetRequiredService<AudioDeviceCatalogue>(),
            allowPlayback: !selfCheck,
            audioBackendFactory: provider.GetRequiredService<PlaybackBackendFactory>().CreateAudio,
            scrobbler: selfCheck ? null : provider.GetRequiredService<ScrobblingService>()));

        // ---- the optional second service ---------------------------------------------------------------
        // MoviePilot, when the user has one. Registered unconditionally rather than behind a check on the
        // setting, because the settings card has to be able to reach it in order to turn the setting on in
        // the first place — and because constructing it costs nothing, since the client holds no connection
        // until the first call. Its credentials get their own small helper rather than CredentialVault,
        // which is typed to an Emby AccountProfile that MoviePilot does not have.
        services.AddSingleton<MoviePilotClient>();
        services.AddSingleton<MoviePilotProbe>();
        services.AddSingleton<MoviePilotCredentials>();

        // 搜索页那半功能的连接服务：按需登录、缓存 JWT、令牌过期自重登。单例，好让一次登录的 token 跨多次搜索
        // 复用；它只吃 Core 类型，注册在这儿和 PlaybackService 同理。
        services.AddSingleton(provider => new MoviePilotService(
            provider.GetRequiredService<MoviePilotClient>(),
            provider.GetRequiredService<MoviePilotCredentials>(),
            provider.GetRequiredService<AppSettings>(),
            () => provider.GetRequiredService<SettingsStore>().Save(provider.GetRequiredService<AppSettings>()),
            // 日历的本地缓存：每次成功读取后落盘，打开日历页先摆这一份再刷新（用户令 2026-11-23）。
            new MoviePilotCalendarCache(paths.MoviePilotCalendarCacheFile)));
        services.AddSingleton(provider => new Momoka.AniBt.AniBtClient(
            readProxyServer: () => provider.GetRequiredService<AppSettings>().Network.ProxyServer));
        services.AddSingleton(provider => new Momoka.Bangumi.BangumiClient(
            readProxyServer: () => provider.GetRequiredService<AppSettings>().Network.ProxyServer));
        services.AddSingleton<Momoka.AniBt.AniBtService>();
        // 搜索页「MoviePilot 资源」那一格的上一批结果：本次运行内保留，换页回来还能摆出来（用户令 2026-11-22）。
        services.AddSingleton<Momoka.Shell.ViewModels.MoviePilotResourceSearchCache>();

        // ---- 检查更新 ---------------------------------------------------------------------------------
        // 「开启应用后自动检查有没有新版本」。单例不是为了共享状态（它没有状态），而是因为它自带一个
        // HttpClient：每次检查新建一个会把连接池一起丢掉。它不读设置、不认识用户，手上只有「去发布页问一句」
        // 这一件事 —— 开关和「关掉就不再检查」那一头都在设置页与外壳（见 ShellPage.CheckForUpdatesAsync）。
        services.AddSingleton<UpdateClient>();

        // ---- what the view models depend on ----------------------------------------------------------
        var settingsQueue = DispatcherQueue.GetForCurrentThread()
            ?? throw new InvalidOperationException("设置保存队列必须在界面线程上创建");
        services.AddSingleton<ISettingsService>(provider =>
        {
            var service = new SettingsService(provider.GetRequiredService<SettingsStore>(), provider.GetRequiredService<AppSettings>());
            service.ConfigureDeferredSave(work => settingsQueue.TryEnqueue(() => work()));
            return service;
        });
        services.AddSingleton<IServerCapabilities, ServerCapabilities>();

        // ---- the three platform capabilities a view model would otherwise reach for --------------------
        // An instance built here rather than a factory lambda, and this is the whole reason it is worth
        // saying: the queue belongs to whichever thread asks for it, so a lambda would capture the thread
        // of the first resolve — a background one on the day something resolves this off the UI thread, and
        // then every marshalled log append and every mpv status update would land on the wrong thread with
        // nothing to show for it. Build is called from App.OnLaunched and nowhere else, so capturing now
        // captures the UI thread; the throw turns 「someone added a second call site」 into a named startup
        // failure instead of a silent one, in the spirit of ValidateOnBuild below.
        services.AddSingleton<IUiDispatcher>(new UiDispatcher(
            DispatcherQueue.GetForCurrentThread()
            ?? throw new InvalidOperationException("服务容器必须在界面线程上创建")));

        services.AddSingleton<IClipboard, SystemClipboard>();
        services.AddSingleton<ISystemLauncher, SystemLauncher>();

        // 开机自启那一格：改的是 HKCU 下的启动项，所以也归这一组「平台能力」，离线探针换成假的（真拨一次会在
        // 跑探针那台机器上留下一条真的启动项）。判断在 Core 的 StartupEntry，这里只有注册表那几下。
        services.AddSingleton<IStartupRegistration, StartupRegistration>();

        // Singleton because the scan is per machine and slow enough to be worth doing once: the 字幕 card's
        // font picker asks for the families, and asking again on every visit to the settings page would
        // re-read every file in C:\Windows\Fonts to arrive at the same list.
        services.AddSingleton<FontLibrary>();

        // One visible shell for both the host window and every page action. App resolves ShellPage from
        // this registration instead of constructing a second instance, so IShellActions can never point
        // at a hidden visual tree.
        services.AddSingleton<ShellPage>();
        services.AddSingleton<IShellActions>(provider => provider.GetRequiredService<ShellPage>());

        // The one view model that is registered rather than newed by its page: the player's state has to
        // outlive any single navigation — the film keeps playing while the library is browsed behind it —
        // and it is the only view model with seven dependencies of its own, which is exactly the case
        // ValidateOnBuild is here to catch. The page is built by the shell's XAML and handed this in
        // AttachWindow, which is the one place a container is in scope.
        services.AddSingleton<PlayerViewModel>();
        services.AddSingleton<MusicPlaybackViewModel>();

        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            // The whole reason for the container. Everything above is a singleton with no scope, so
            // ValidateScopes has nothing to catch today and is on so that it does if a scope ever appears.
            ValidateOnBuild = true,
            ValidateScopes = true
        });
    }
}
