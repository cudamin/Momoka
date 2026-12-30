using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Momoka.Configuration;
using Momoka.Diagnostics;
using Momoka.Infrastructure;
using Momoka.Mpv;

namespace Momoka.Playback;

/// <summary>
/// The in-process player: loads <c>libmpv-2.dll</c> and renders per the settings' pipeline — the
/// integrated composition output onto the shell's SpriteVisual, or mpv's own top-level window for the
/// 独立播放 pipeline. It is self-contained: the dll is loaded from an explicit absolute path, and
/// libmpv is <c>config=no</c> by default, so no mpv.conf, input.conf or script from any mpv
/// installation is automatically read. Standalone can explicitly load a custom mpv.conf.
/// Ordinary defaults come from the settings page by way of
/// <see cref="PlaybackRequest.PlayerOptions"/>.
/// <para>
/// <see cref="PlaybackSettings"/> rides along next to <c>MpvSettings</c> for the one thing that is a
/// setting but not an mpv option: the four arrow keys' 跨度, which reach mpv as runtime
/// <c>keybind</c> commands rather than as launch options (2026-09-20, see <see cref="MpvSeekKeys"/>).
/// </para>
/// </summary>
public sealed class LibMpvBackend(
    MpvSettings settings,
    PlaybackSettings playback,
    Func<IVideoSurface?> surfaceProvider,
    Func<bool>? autoFullscreen = null) : IPlaybackBackend
{
    private const string Category = "mpv";
    private const string LibraryName = "libmpv-2.dll";

    public string DisplayName => "内置 libmpv";

    public string? Validate() =>
        ResolveLibMpv() is null
            ? $"找不到 {LibraryName}。已查找：{string.Join("、", Probes())}。把它放回程序目录即可。"
            : null;

    /// <summary>
    /// Where the dll may live, in order: the program folder, then next to the configured mpv.exe. The
    /// client ships its own copy, so the first probe is the one that answers on every normal install;
    /// the second only matters to someone who deleted it and has an mpv of their own.
    /// <para>
    /// There used to be a 设置 field ahead of both — 「libmpv-2.dll、附加参数貌似没什么用，删除」. Since the
    /// bundled copy always won the probe order anyway, the only thing the field could actually do was
    /// point at a *different* libmpv ABI, which breaks playback rather than fixing it.
    /// </para>
    /// </summary>
    private IEnumerable<string> Probes() => Probes(settings);

    private static IEnumerable<string> Probes(MpvSettings settings)
    {
        yield return Path.Combine(AppContext.BaseDirectory, LibraryName);

        if (Path.GetDirectoryName(settings.ExecutablePath) is { Length: > 0 } mpvFolder)
            yield return Path.Combine(mpvFolder, LibraryName);
    }

    private string? ResolveLibMpv() => Locate(settings);

    /// <summary>
    /// The same search, for a caller that has settings but no backend — <see cref="AudioDeviceCatalogue"/>,
    /// which opens a throwaway context of its own to enumerate audio devices. Named and shared rather than
    /// written out again there: two answers to 「where is libmpv」 is one too many.
    /// </summary>
    public static string? Locate(MpvSettings settings) => Probes(settings).FirstOrDefault(File.Exists);

    public async Task<IPlaybackHandle> StartAsync(PlaybackRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        IntPtr context = IntPtr.Zero;
        MpvCustomConfig? customConfig = null;
        IDisposable? svpLease = null;
        PlaybackHttpTransport? httpTransport = null;
        try
        {
            httpTransport = PlaybackHttpTransport.Create(request);
            var nativeRequest = httpTransport?.Prepare(request) ?? request;
            var dllPath = ResolveLibMpv() ?? throw new InvalidOperationException(Validate() ?? $"找不到 {LibraryName}");
            if (!request.AudioOnly && MpvCustomConfig.Resolve(settings) is { } customPath) customConfig = MpvCustomConfig.Prepare(customPath);

            // The dll is bound by absolute path rather than by name: a path from the settings is
            // otherwise validated here and then ignored by the loader, which only searches its
            // own directories. Those directories still matter for libmpv's one dependency that is not
            // part of Windows — vulkan-1.dll, a static import, so libmpv does not load at all without
            // it — which an ordinary build now puts beside the exe from assets/mpv-runtime.
            var dllFolder = Path.GetDirectoryName(dllPath) ?? "";
            LibMpvNative.UseLibrary(dllPath);
            LibMpvNative.EnsureDependencyDirectories(dllFolder, AppContext.BaseDirectory);
            if (!request.AudioOnly && request.SvpEnabled)
            {
                if (customConfig is not null) throw new InvalidOperationException("SVP 接入不能与自定义 mpv.conf 同时启用");
                svpLease = MpvSvpRuntime.Prepare(request.SvpVapourSynthPath);
            }

            context = LibMpvNative.mpv_create();
            if (context == IntPtr.Zero) throw new InvalidOperationException("mpv_create 返回了空句柄");

            // 独占模式才装配视频窗的 Lua UI（uosc 嵌入版）：mpv 在这一档自建顶层窗口，屏幕控件
            // 只能画在它自己的 OSD 层里。集成模式的画面合成进 XAML 树，控件是 shell 的事，一概不装。
            // 装箱缺失降级为「没有屏幕控件的独占播放」，只记日志不拦起播。
            var uiOptions = !request.AudioOnly && settings.Pipeline == VideoPipelineKind.Standalone
                ? MpvUi.Bootstrap(AppContext.BaseDirectory)
                : null;
            if (!request.AudioOnly && uiOptions is null && settings.Pipeline == VideoPipelineKind.Standalone)
                Log.Warn(Category, $"独占模式未找到 Lua UI 装箱（{MpvUi.ScriptRelativePath}），本次播放没有屏幕控件");

            // 弹幕脚本与 uosc 一样走启动选项，而不是 initialize 之后的 load-script：load-script 是异步的，
            // 脚本可能晚于 loadfile 才开始跑，从而错过 start-file/file-loaded 的宿主握手（弹幕图层一直等不到
            // 文件序号）。scripts 在 mpv_initialize 之前生效，脚本在文件打开前就把事件观察架好。
            var scripts = LaunchScripts(AppContext.BaseDirectory, uiOptions);

            // 独占模式那四颗方向键的步长（2026-09-20）。集成模式的键盘归 shell 的快捷键表、mpv 的输入层
            // 整个是关的（input-default-bindings=no），所以那一档不碰 mpv 的绑定表；独占模式正好反过来 ——
            // 视频窗里的键由 mpv 自己那张内建表处理，而内建值是 ↑↓ = ±60 秒，得从这里改写。为什么走
            // keybind、为什么秒数不写进装箱文件，都在 MpvSeekKeys 的类注释里。
            var seekKeys = !request.AudioOnly && settings.Pipeline == VideoPipelineKind.Standalone
                ? MpvSeekKeys.Bindings(playback)
                : null;

            // 独占模式还要多两颗统计键（i 一次性 / I 常驻）。与方向键同一个理由：视频窗里的键由 mpv 的输入层
            // 处理，得自己绑；集成模式的键归 shell 的快捷键表，那两颗不在这里发（见 MpvStats 的类注释）。
            // 它们不随设置变，所以不进换片快路的签名 —— 那一节只装「改了设置就该换一层」的东西。
            var statsKeys = !request.AudioOnly && settings.Pipeline == VideoPipelineKind.Standalone ? MpvStats.Keys() : null;

            // 呼出 uosc 右键菜单的两颗键（MBTN_RIGHT / MENU）。gate 在 uiOptions —— uosc 没装载时
            // `script-binding uosc/menu` 这条绑定压根不存在，绑了也只是白发一条被拒的命令。config=no 之下
            // input.conf 不读、uosc 又默认不绑键，所以这两颗必须自己补，理由见 MpvUi.MenuKeys。
            var menuKeys = uiOptions is not null ? MpvUi.MenuKeys() : null;

            // uosc 请求、统计显示状态与弹幕图层回执都经 ClientMessage。
            PruneEvents(context, keepClientMessage: !request.AudioOnly && (uiOptions is not null
                || MpvStats.Exists(AppContext.BaseDirectory) || MpvDanmaku.Exists(AppContext.BaseDirectory)));

            var (signatureUi, launchUi) = LaunchUiOptions(nativeRequest, uiOptions, scripts);
            var surface = ApplyOptions(context, nativeRequest, launchUi, customConfig);
            if (!request.AudioOnly && request.SvpEnabled)
            {
                var ipcError = LibMpvNative.mpv_set_option_string(context, "input-ipc-server", MpvSvp.PipePath);
                if (ipcError < 0) throw new InvalidOperationException("内置播放器拒绝了 SVP 接入通道，未启动播放");
            }

            var error = LibMpvNative.mpv_initialize(context);
            if (error < 0) throw new InvalidOperationException($"mpv 初始化失败：{Describe(error)}");
            if (!request.AudioOnly && request.SvpEnabled)
                // Continue on the caller's UI context: handle.Start attaches the WinUI surface.
                await MpvSvpRuntime.VerifyPipeAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            // 四条 keybind 得等 mpv 起来之后再发：它们不是启动选项（没有 initialize 之前的写法），而是输入层
            // 的运行期命令，落在比内建高一级的优先级上，所以内建那四条不再执行。失败只记日志 —— 退化成 mpv
            // 自己的 ±60 / ±5 秒，片子照放。
            if (seekKeys is not null)
                foreach (var (seekKey, seekCommand) in seekKeys)
                    Run(context, "keybind", seekKey, seekCommand);

            if (statsKeys is not null)
                foreach (var (statsKey, statsCommand) in statsKeys)
                    Run(context, "keybind", statsKey, statsCommand);

            if (menuKeys is not null)
                foreach (var (menuKey, menuCommand) in menuKeys)
                    Run(context, "keybind", menuKey, menuCommand);

            // 播放统计脚本：两条管线都在这里装。为什么是运行期的 load-script 而不是那条 scripts 选项
            // （独占模式的 uosc 走的正是它），为什么文件名必须是 stats.lua —— 见 MpvStats 的类注释。
            // 缺席与失败都只记日志：统计是读数，不是播放的一部分。
            if (!request.AudioOnly && MpvStats.Exists(AppContext.BaseDirectory))
            {
                if (!Run(context, "load-script", MpvStats.ScriptPath(AppContext.BaseDirectory)))
                    Log.Warn(Category, $"统计脚本装载失败（{MpvStats.ScriptRelativePath}），本次播放没有统计面板");
            }
            else if (!request.AudioOnly)
            {
                Log.Warn(Category, $"统计脚本装箱缺失（{MpvStats.ScriptRelativePath}），本次播放没有统计面板");
            }

            if (!request.AudioOnly && customConfig is null && MpvAnalysis.Exists(AppContext.BaseDirectory)
                && !Run(context, "load-script", MpvAnalysis.ScriptPath(AppContext.BaseDirectory)))
                Log.Warn(Category, "播放分析脚本装载失败，本次播放没有黑边/静音检测");

            LibMpvNative.mpv_request_log_messages(context, "warn");

            // 弹幕脚本不再在这里 load-script：它已经并入 ApplyOptions 的 scripts 启动选项（见 LaunchScripts），
            // 在 mpv_initialize 之前生效，且与 uosc 同一条装载路径。

            // Lua UI 只装一次，装的是 MpvUi.Build 交给 mpv 的 `scripts` 选项 —— 上面那一串选项在
            // mpv_initialize 之前就生效，脚本在 loadfile 之前已经把属性观察架好，文件一开控件就有
            // 数据。这里**不再**另发一条 load-script：那样的装载路径会把脚本命名成 main（按文件名），
            // 于是同一份 uosc 装两次（日志里两条「视频窗 Lua UI 已就绪」即此），而 main 那份的绑定
            // 名字是 main/…、控制条上的 script-binding uosc/… 调不到它，白跑一套渲染与观察、还把
            // 每条宿主消息的回声翻一倍。2026-09-19 撤。

            // 换片快路的签名：管线、管线必需项、Lua UI 项（含启动脚本清单），加上这一票选项表的基线部分
            // （去掉末尾的着色器链 —— 链是运行期能改的，换片时重写，不该把快路挡在门外）。判断在
            // Mpv.InlineSwitch：逐项相等才允许同一个实例换片，因为 mpv 的启动选项在 initialize 之后改不动。
            // 下一次的签名按当时的设置现算（管线换了就自然对不上）；独立管线的选项表不含画布尺寸，
            // 所以这里不传 size —— 集成管线本来就不走这条快路（surface 非空）。
            // 启动脚本（uosc 目录 + 弹幕脚本）也是 initialize 前装好的，原样进入签名：换了装箱或脚本路径，
            // 旧实例接不了，必须重开。同一进程里这条清单是常量，不影响现有换片兼容性。
            cancellationToken.ThrowIfCancellationRequested();
            var signature = request.AudioOnly ? null
                : Signature(settings, playback, request, signatureUi) with { UsesCustomConfig = customConfig is not null };
            var handle = new LibMpvHandle(context, surface, signature,
                request.AudioOnly ? null : next => Signature(settings, playback, next, signatureUi))
            { AudioOnly = request.AudioOnly, CustomConfig = customConfig, SvpLease = svpLease, HttpTransport = httpTransport };
            httpTransport = null;
            customConfig = null;
            svpLease = null;
            context = IntPtr.Zero;
            try { handle.Start(nativeRequest, cancellationToken); }
            catch
            {
                await handle.DisposeAsync().ConfigureAwait(false);
                throw;
            }
            Log.Info(Category, uiOptions is null
                ? $"内置播放器已就绪（{dllPath}）"
                : $"内置播放器已就绪，视频窗 Lua UI 已装载（{dllPath}）");
            return handle;
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            throw new InvalidOperationException($"{LibraryName} 无法加载（{error.Message}）——它必须是 64 位、与你 mpv 同期的构建");
        }
        finally
        {
            httpTransport?.Cancel();
            try
            {
                if (context != IntPtr.Zero) LibMpvNative.mpv_terminate_destroy(context);
            }
            finally
            {
                try { customConfig?.Dispose(); }
                finally { svpLease?.Dispose(); }
            }
            if (httpTransport is not null) await httpTransport.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Applies the request followed by the pipeline's non-overridable rendering contract.
    /// Integrated output serves the shell's composition surface; standalone output owns a
    /// native D3D11 window, with exclusive fullscreen requested when that window goes fullscreen.
    /// A window by itself is not evidence of exclusive presentation. The selected surface (or
    /// null) stays with this session even if settings change during playback.
    /// </summary>
    private IVideoSurface? ApplyOptions(IntPtr context, PlaybackRequest request,
        IEnumerable<KeyValuePair<string, string>> launchUi, MpvCustomConfig? custom)
    {
        // Snapshot once: settings may change while a session starts. Standalone must never
        // call the provider, not even to discover that the shell has no usable surface.
        var pipeline = settings.Pipeline;
        var surface = SelectSurface(pipeline, surfaceProvider, request.AudioOnly);

        // 先写普通设置，再读用户文件，最后收口窗口、认证和播放控制。不能在读完后重放普通设置。
        var contract = request.AudioOnly ? LibMpvPipelinePolicy.BuildAudioOnly(request.PlayerOptions)
            : LibMpvPipelinePolicy.Build(pipeline, request.PlayerOptions, surface?.Size ?? default, surface?.DisplayRefreshHz ?? 0);
        foreach (var option in contract.Where(option => !option.Required || custom is not null && option.Name == "gpu-api"))
            Set(context, option.Name, option.Value);
        if (custom is not null)
        {
            var loaded = LibMpvNative.mpv_load_config_file(context, custom.FilePath);
            if (loaded < 0) throw new InvalidOperationException($"自定义 mpv.conf 读取失败：{Describe(loaded)}");
            // initialize 前不能读属性。保留配置里的 API/context，不用不可读的值重写它；
            // D3D11 的 window/no 契约仍写入，Vulkan/OpenGL 不使用这两项。
            contract = [.. LibMpvPipelinePolicy.Build(pipeline, [])
                .Where(option => option.Name is not ("gpu-api" or "gpu-context"))];
            Log.Info(Category, $"已读取自定义 mpv.conf：{custom.SourcePath}");
        }

        Set(context, "config", "no");
        Set(context, "load-scripts", "no");
        Set(context, "log-file", "");
        Set(context, "input-ipc-server", "");
        // The upstream leg uses .NET's proxy/certificate policy. Never proxy a local capability URL.
        if (LibMpvNative.mpv_set_option_string(context, "http-proxy", "") < 0)
            throw new InvalidOperationException("内置播放器未能关闭本地转发地址的代理，已停止启动");
        Set(context, "save-watch-history", "no");

        // youtube-dl 钩子整个停掉。这里的媒体 URL 只有两种形状——Emby 的直连流和本机文件——ytdl 对
        // 它们没有任何用处，只有代价：每次起播先让 [generic] 提取器去抓一遍网页（两秒的延迟），而且
        // 那一趟不带 --http-header-fields（mpv 不把客户端的请求头传给 ytdl），服务器吃一个 401，
        // 「播放失败」的提示就被这条假错误顶掉——2026-09-16 用户报的 401 就是它：真死因是服务器上
        // 文件没了（404），提示却是 ytdl 的 Unauthorized。关掉之后，失败信息回到 mpv 自己那条诚实的。
        Set(context, "ytdl", "no");

        // Input ownership and force-window are part of the final pipeline contract below:
        // uosc handles shortcuts in the focused native window. The integrated window handles its own input.
        // mpv 的 osc 在独占模式由装箱的 uosc 嵌入版顶替（见 MpvUi.Bootstrap 的选项），此处不设 ——
        // Lua UI 不在场（集成模式/装箱缺失）时 libmpv 的 osc 本来就默认关闭。

        // Playback ending must not take the player down with it: the client decides when the
        // context goes away, which is what lets it report a final position and, one day, load
        // the next episode into the same window.
        Set(context, "idle", "yes");
        Set(context, "keep-open", "no");

        // hr-seek and the rest of the client's floor come in through PlayerOptions
        // (see MpvBaseline), which is shared with the external mpv.exe backend.

        // No panscan here, and that is a floor rather than a verdict. Filling the window by cropping the
        // picture is the wrong default: a mismatch between the window and the file costs the sides of the
        // frame, and edge-anchored subtitles go with them. The shell locks the window to the video's own
        // aspect instead (WM_SIZING), so dragging one edge moves the other and there is normally nothing
        // left over to letterbox or crop. The exception a viewer may want is 设置 → 视频输出 →
        // 宽于 16:9 的片源默认裁切填充 (VideoSettings.FillWideSources), which comes in through PlayerOptions
        // below and only fires on a source that really is letterboxed.

        // Belt and braces: libmpv already defaults to config=no, which blocks watch_later files along
        // with mpv.conf, so there is nothing here for mpv to resume from. The client owning the start
        // position is meant to be the rule, though, not a side effect of somebody else's default.
        Set(context, "resume-playback", "no");
        Set(context, "save-position-on-quit", "no");

        Set(context, "start", FormatSeconds(request.StartSeconds));
        if (request.StartPaused) Set(context, "pause", "yes");

        foreach (var (name, value) in MpvTrackOptions.ForFile(request, resetMissing: false))
            Set(context, name, value);

        // 外挂字幕整表写进 sub-files，不能用 sub-files-append —— 与紧接着的 http-header-fields 同一个坑：
        // mpv_set_option_string 不认命令行才有的 -append 后缀（对随包 libmpv 实测返回 option not found，属性接口
        // sub-files-append 也是 property not found）。此处从前误写成 sub-files-append，内置管线下外挂字幕一条都
        // 没进过 mpv（字幕按钮里空空如也）；外部 mpv.exe 后端走 IPC 的 options/sub-files 数组，不受这个坑影响。
        // 分隔与转义交给 MpvListValue.JoinFiles：sub-files 是 file-list（分号分隔），与 glsl-shaders 同类，不是
        // http-header-fields 那种逗号列表 —— 对随包 libmpv 实测确认（逗号不切分、分号才切成多条）。
        if (request.ExternalSubtitles.Count > 0)
            Set(context, "sub-files", MpvListValue.JoinFiles(request.ExternalSubtitles.Select(uri => uri.AbsoluteUri)));

        // FFmpeg and curl forward custom global headers into redirects and nested resources.
        // Credentials stay in the managed transport; clearing must succeed even after custom config.
        if (LibMpvNative.mpv_set_option_string(context, "http-header-fields", "") < 0)
            throw new InvalidOperationException("内置播放器未能清除全局 HTTP 请求头，已停止启动");

        if (!string.IsNullOrWhiteSpace(request.Title)) Set(context, "force-media-title", request.Title);

        foreach (var (name, value) in launchUi)
            Set(context, name, value);

        // 独占模式那扇 mpv 窗口的窗口策略（窗口形状跟画面、出生尺寸下限、拖窗吸附、按上次保存的那一档
        // 置顶）—— 参考项目 mpv.conf 那一组里的三条，加 2026-11-20 的播放页置顶偏好，理由与出处见
        // StandaloneWindowPolicy。与上面那串同在管线契约之前，且都不是必需项。
        foreach (var option in request.AudioOnly ? [] : StandaloneWindowPolicy.Options(pipeline, playback.PinWindowTopmost))
            Set(context, option.Key, option.Value);

        // 「开始播放后自动全屏」在独占模式的落地：起播即全屏，不先冒一个小窗再跳
        // （mpv 自建窗口没有宿主动画可借，直接以全屏出生就是最接近集成模式的形态）。
        // 边框永远去掉——标题与窗口按钮归 uosc 顶栏，这一位不跟随设置。
        //
        // 2026-09-20：这一句的合取式归一到 WindowForms.WantsAutoFullscreen —— 四个调用点（这里、
        // 播放页进场换手、播放页开播应答、独占模式开播应答）从此共用一个答主。这里传「窗口化」＝
        // 「还没全屏」，那是事实：起播前 mpv 窗口还没出生、fullscreen 属性也还没读；而 fullscreen=yes
        // 是幂等的，最坏情况只是多发一条命令。
        if (!request.AudioOnly && pipeline == VideoPipelineKind.Standalone)
            Set(context, "fullscreen", (request.Fullscreen ?? autoFullscreen?.Invoke() ?? false) ? "yes" : "no");

        // Ordinary options keep their order; pipeline-critical options are filtered and pinned
        // AFTER them, so even the default gpu-api=vulkan cannot replace D3D11. Required failures
        // abort before initialize/loadfile instead of falling back to a different presentation path.
        foreach (var option in contract.Where(option => option.Required))
        {
            var error = LibMpvNative.mpv_set_option_string(context, option.Name, option.Value);
            option.EnsureAccepted(error);
            if (error < 0) Log.Warn(Category, $"设置 mpv 选项 {option.Name} 失败：{Describe(error)}");
        }

        var pinnedApi = "";
        foreach (var option in contract)
        {
            if (option.Name == "gpu-api") pinnedApi = option.Value;
        }

        Log.Info(Category, request.AudioOnly ? "音乐播放：仅音频输出，无视频窗口" : surface is null
            ? $"独立播放：mpv 原生 window（无边框窗口化全屏，切换顺滑），图形接口 "
                + $"{(custom is not null ? "跟随自定义 mpv.conf" : pinnedApi.Length > 0 ? pinnedApi : "自动挑选（Windows 上是 Direct3D 11）")}；客户端不介入几何"
            : "集成播放：D3D11 composition，独占全屏关闭，画面由宿主合成");
        return surface;
    }

    // 换片签名只含固定的 UI 和合并后的启动脚本。为当前文件临时关闭字幕的选项只用于起播。
    internal static (IReadOnlyList<KeyValuePair<string, string>> Signature, IEnumerable<KeyValuePair<string, string>> Launch)
        LaunchUiOptions(PlaybackRequest request, IReadOnlyList<KeyValuePair<string, string>>? uiOptions,
            IReadOnlyList<KeyValuePair<string, string>> scripts)
    {
        // scripts 是替换语义，只写 LaunchScripts 合并过的 uosc 和弹幕脚本。
        KeyValuePair<string, string>[] signature = [.. (uiOptions ?? []).Where(option => option.Key != "scripts"), .. scripts];
        return (signature, MpvTrackOptions.ProtectExternalSelection(request, signature));
    }

    /// <summary>
    /// 启动脚本清单：独占模式的 uosc 目录与弹幕脚本合成<b>一条</b> <c>scripts</c>。
    /// <para>
    /// 弹幕脚本必须与 uosc 一样在 <c>mpv_initialize</c> 之前生效。运行期的 <c>load-script</c> 是异步的，
    /// 脚本可能晚于 <c>loadfile</c> 才开始执行，错过 <c>start-file</c>/<c>file-loaded</c>，宿主永远等不到
    /// 文件序号握手。随包 libmpv 实测：<c>scripts</c> 的 file-list 用分号分隔（<see cref="MpvListValue.JoinFiles"/>），
    /// 逗号不会切分。
    /// </para>
    /// <para>internal static：没有 mpv 也能钉住合并结果；签名与装配共用这一份答案。</para>
    /// </summary>
    internal static IReadOnlyList<KeyValuePair<string, string>> LaunchScripts(
        string baseDirectory, IReadOnlyList<KeyValuePair<string, string>>? uiOptions)
    {
        var scripts = new List<string>(2);
        foreach (var (key, value) in uiOptions ?? [])
        {
            if (key == "scripts" && value.Length > 0) scripts.Add(value);
        }
        if (MpvDanmaku.Exists(baseDirectory)) scripts.Add(MpvDanmaku.ScriptPath(baseDirectory));
        return scripts.Count == 0 ? [] : [new("scripts", MpvListValue.JoinFiles(scripts))];
    }

    internal static IVideoSurface? SelectSurface(VideoPipelineKind pipeline, Func<IVideoSurface?> provider, bool audioOnly = false) =>
        !audioOnly && LibMpvPipelinePolicy.RequiresSurface(pipeline)
            ? provider() ?? throw new InvalidOperationException("播放面板尚未就绪")
            : null;

    private static string FormatSeconds(double value) =>
        Math.Max(0, value).ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>
    /// Only initialization invariants enter the signature; film-specific values are reset on swap.
    /// 独占管线的 gpu-api/gpu-context 从票里的选项来（设置页「图形接口」），所以这里把整份 PlayerOptions
    /// 交给契约去推 —— 改了图形接口设置，签名就变，换片走重启而不是沿用旧 API（gpu-api 在 initialize
    /// 之后改不动）。
    /// </summary>
    internal static PlaybackLaunchSignature Signature(MpvSettings settings, PlaybackSettings playback,
        PlaybackRequest request, IReadOnlyList<KeyValuePair<string, string>> uiOptions) => new(
            settings.Pipeline,
            [.. LibMpvPipelinePolicy.Build(settings.Pipeline, request.PlayerOptions).Where(option => option.Required)
                .Select(option => new KeyValuePair<string, string>(option.Name, option.Value))],
            [.. uiOptions],
            settings.Pipeline == VideoPipelineKind.Standalone ? [.. MpvSeekKeys.Bindings(playback)] : [],
            Baseline(request.PlayerOptions, request.ShaderOptionCount))
        {
            Backend = settings.Backend,
            UsesCustomConfig = MpvCustomConfig.IsAvailable(settings) && settings.CustomConfigEnabled,
            UsesSvp = request.SvpEnabled || MpvSvp.IsEnabled(settings)
        };

    internal static IReadOnlyList<int> UnusedEvents { get; } =
    [
        LibMpvNative.EventGetPropertyReply,
        LibMpvNative.EventSetPropertyReply,
        LibMpvNative.EventCommandReply,
        LibMpvNative.EventVideoReconfig,
        LibMpvNative.EventAudioReconfig,
        LibMpvNative.EventSeek,
        LibMpvNative.EventHook
    ];

    private static void PruneEvents(IntPtr context, bool keepClientMessage)
    {
        foreach (var eventId in UnusedEvents)
        {
            var error = LibMpvNative.mpv_request_event(context, eventId, 0);
            if (error < 0) Log.Debug(Category, $"停订 mpv 事件 {eventId} 未被接受：{Describe(error)}");
        }

        if (!keepClientMessage)
        {
            var error = LibMpvNative.mpv_request_event(context, LibMpvNative.EventClientMessage, 0);
            if (error < 0) Log.Debug(Category, $"停订 mpv 事件 {LibMpvNative.EventClientMessage} 未被接受：{Describe(error)}");
        }
    }

    /// <summary>
    /// 票里那份选项表去掉末尾那条着色器链、再摘掉 <see cref="InlineSwitch.PerFilmNames"/> 上的名字之后的
    /// 启动基线。链有多少项是票自己带着的（<see cref="PlaybackRequest.ShaderOptionCount"/>），所以这里
    /// 不用去猜是哪一档；逐片属性按名字判断，与顺序和条数无关。
    /// <para>
    /// 摘掉的那一批由 <see cref="InlineSwitch.FilmScoped"/> 在 <c>loadfile</c> 之前按新票重写（新票没说到的
    /// 拨回 mpv 出厂值），所以它们的差异不该逼着换窗口：同一部片的 4K HDR 与 1080p SDR 两个版本、同一部剧
    /// 里位深/帧率/画幅不同的一集，都只剩这一批在变。真写不进去时 <c>Swap</c> 会拒绝复用、退回关窗重开，
    /// 快路并没有把「这个实例接不了」变成错误播放。
    /// </para>
    /// <para>
    /// 截图模板曾经是这条基线里唯一的逐片选项（模板里带着影片标题，逐集不同），2026-10-11 起模板是常量、
    /// 片名由 mpv 在截图时自己展开（<see cref="Mpv.MpvBaseline.ScreenshotTemplate"/>），于是它回到基线。
    /// </para>
    /// internal static：换片快路的签名只认基线这一节，测试看得见。
    /// </summary>
    internal static IReadOnlyList<KeyValuePair<string, string>> Baseline(
        IReadOnlyList<KeyValuePair<string, string>> options,
        int chainOptions)
    {
        var keep = Math.Max(0, options.Count - Math.Max(0, chainOptions));
        return [.. options.Take(keep).Where(option => !InlineSwitch.IsFilmScoped(option.Key))];
    }

    /// <summary>Option errors are logged, not fatal — a bad shader path must not stop the film.</summary>
    private static void Set(IntPtr context, string name, string? value)
    {
        if (value is null) return;
        var error = LibMpvNative.mpv_set_option_string(context, name, value);
        if (error < 0) Log.Warn(Category, $"设置 mpv 选项 {name} 失败：{Describe(error)}");
    }

    /// <summary>
    /// One runtime command on a bare context — i.e. before a <see cref="LibMpvHandle"/> exists. The four
    /// <c>keybind</c> calls that give the arrow keys their steps (2026-09-20) are the only caller so far.
    /// <para>
    /// Same marshalling as <see cref="LibMpvHandle.Command"/> — UTF-8, null-terminated — and the same
    /// promise about failure: logged, never fatal. A key that will not bind leaves mpv's own built-in
    /// step in place, which is a worse number, not a broken film.
    /// </para>
    /// </summary>
    internal static bool Run(IntPtr context, params string[] arguments)
    {
        var array = new IntPtr[arguments.Length + 1];
        var allocations = new List<IntPtr>(arguments.Length);

        try
        {
            for (var index = 0; index < arguments.Length; index++)
            {
                var pointer = Marshal.StringToCoTaskMemUTF8(arguments[index]);
                allocations.Add(pointer);
                array[index] = pointer;
            }

            array[^1] = IntPtr.Zero;
            var error = LibMpvNative.mpv_command(context, array);
            if (error < 0) Log.Warn(Category, $"mpv 命令 {arguments[0]} 失败：{Describe(error)}");
            return error >= 0;
        }
        finally
        {
            foreach (var pointer in allocations) Marshal.FreeCoTaskMem(pointer);
        }
    }

    internal static string Describe(int error)
    {
        var ptr = LibMpvNative.mpv_error_string(error);
        return ptr == IntPtr.Zero ? $"错误 {error}" : Marshal.PtrToStringUTF8(ptr) ?? $"错误 {error}";
    }
}

/// <summary>
/// One in-process playback: an event thread draining mpv's queue, which is also the only thread
/// that reads state out of it.
/// <para>
/// Nothing here polls. Every value the player chrome draws arrives as a property-change event and
/// is folded into a <see cref="PlayerStatus"/>, so the seek bar moves with the video rather than
/// with a timer, and the client asks mpv for nothing it has already been told.
/// </para>
/// <para>
/// The panel is served the same way: the <c>display-swapchain</c> property is observed without a
/// format, so a new swapchain announces itself on this thread, and the panel's geometry changes
/// arrive as an event of their own. Both converge on <see cref="RefreshComposition"/>. The surface
/// is an integrated-pipeline member only: 独立播放 has no panel to serve — mpv draws into its own
/// top-level window — so it arrives here with a null surface and none of this machinery arms.
/// </para>
/// <para>
/// 换片快路（<see cref="SwapToAsync"/>，2026-09-19）：独占模式的选集与连播在本实例上换源，
/// 不关窗口、不重装 Lua UI。签名的比对与要写哪些属性都在 <see cref="Mpv.InlineSwitch"/> 里。
/// </para>
/// </summary>
internal sealed class LibMpvHandle(
    IntPtr context,
    IVideoSurface? surface,
    PlaybackLaunchSignature? signature,
    Func<PlaybackRequest, PlaybackLaunchSignature>? signatureFor) : IPlaybackHandle, IPlayerControl, IPlayerHostMessages, IPlayerWindowPin, IFileScopedPlayerControl, IShaderBatchPlayerControl
{
    internal bool AudioOnly { get; init; }
    internal MpvCustomConfig? CustomConfig { get; init; }
    public bool UsesCustomConfig => signature?.UsesCustomConfig == true;
    public IReadOnlyDictionary<string, string>? ShaderRestoreOptions { get; private set; }
    internal IDisposable? SvpLease { get; init; }
    internal PlaybackHttpTransport? HttpTransport { get; set; }
    private Task _retiredHttpTransports = Task.CompletedTask;
    private const string Category = "mpv";
    private const int ClientMessageMaxArgs = 32;

    // Observed properties are identified by reply id rather than by name: the event carries the
    // id back, so dispatching costs an integer switch instead of marshalling a string out of
    // native memory dozens of times a second.
    private const ulong ObserveTimePos = 1;
    private const ulong ObserveDuration = 2;
    private const ulong ObservePause = 3;
    private const ulong ObserveVolume = 4;
    private const ulong ObserveMute = 5;
    private const ulong ObserveSpeed = 6;
    private const ulong ObserveCacheTime = 7;
    private const ulong ObservePausedForCache = 8;
    private const ulong ObserveTrackList = 9;

    /// <summary>
    /// <c>display-swapchain</c>, observed without a format: 「tell me it changed, not what to」.
    /// The value is an mpv-owned pointer with no text form, so the event thread reads it typed and
    /// hands it straight to the panel — the same shape as the track list above it.
    /// </summary>
    private const ulong ObserveSwapchain = 10;

    /// <summary>
    /// <c>vo-configured</c>，只在独占模式订阅：出生时 <c>force-window=no</c>（不冒黑框），
    /// 这一位翻真＝窗口带着画面立起来了，此刻把 force-window 改回 yes，窗口从此跨 EOF 与跨换片都活着。
    /// </summary>
    private const ulong ObserveVoConfigured = 11;
    private const ulong ObserveCacheState = 12;
    private const ulong ObserveCacheMode = 13;
    private const ulong ObserveNetwork = 14;
    private const ulong ObserveChapters = 15;
    private const ulong ObserveLoopA = 16;
    private const ulong ObserveLoopB = 17;

    /// <summary>
    /// <c>ontop</c>，只在独占模式订阅：那扇窗口的置顶归 mpv 自己（uosc 顶栏那颗图钉、T 键的
    /// <c>cycle ontop</c>、窗口自己的变化），宿主听见它才能把用户拨的那一档写回设置 —— 下次播放
    /// 由 <see cref="StandaloneWindowPolicy"/> 带着窗口出生。集成模式没有这扇窗，订阅它没有意义。
    /// </summary>
    private const ulong ObserveTopMost = 18;
    private const ulong ObserveCacheSpeed = 19;

    /// <summary>
    /// 这一跑的收场信号。换片快路会把它换成新的一只（见 <see cref="SwapToAsync"/>）：旧的被
    /// <see cref="HandOver"/> 解开，新的等下一集结束 —— 监视读的始终是「当前这一跑」的那只。
    /// </summary>
    private TaskCompletionSource<PlaybackExit> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Serialises control/property calls and composition handoff against destruction. The event
    /// reader is joined separately before destruction; queued callers then see the destroyed
    /// flag and walk away instead of touching freed memory.
    /// <para>
    /// <b>Nothing on the UI thread may wait inside it.</b> A native call holds it while mpv is busy, and
    /// mpv is busy for the whole of a shader compile on a GPU that cannot keep up (2026-10-27: 23.7 s for
    /// the first frame). Every call that reaches the context is issued from the thread pool —
    /// <see cref="ReadAsync{T}"/>, <see cref="CommandAsync(IReadOnlyList{string}, CancellationToken)"/>,
    /// <see cref="SetPropertyAsync"/>, capture, stop and dispose — and the questions that answer from this
    /// class's own fields (<see cref="CanSwapTo"/>, <see cref="HandOver"/>,
    /// <see cref="TryRetainAfterEndOfFile"/>) stay outside the gate entirely.
    /// </para></summary>
    private readonly LibMpvLifetimeGate _apiGate = new();

    private Thread? _eventThread;
    private readonly TaskCompletionSource _eventLoopFinished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long _lastPositionMs = -1;
    private volatile bool _stopRequested;
    private volatile bool _leaveLoop;
    // File transitions and stop admission share only state changes, never a native call or wait.
    private readonly Lock _fileTransitionGate = new();

    /// <summary>换片交接（见 <see cref="HandOver"/>）—— 收尾据此不拆实例。</summary>
    private volatile bool _handedOver;
    private PlaybackEndReason? _finishedReason;
    private readonly TaskCompletionSource _contextClosed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task ContinuationClosed => _contextClosed.Task;
    public bool ContinuationCanceled => _contextClosed.Task.IsCompleted;

    /// <summary>刚发过一条 <c>loadfile</c> 换片：事件线程在 file-loaded 那一拍清掉上一集的读数。</summary>
    private volatile bool _swapping;
    private readonly EachFrameScreenshot _eachFrameScreenshot = new();

    /// <summary>独占模式的窗口已经立起来了（`vo-configured`），`force-window` 已改回 yes —— 只做一次。</summary>
    private volatile bool _windowHeld;

    /// <summary>
    /// 「跟着一集走」那批属性的出厂值（<c>option-info/&lt;名字&gt;/default-value</c>），起播时读一次。
    /// 换片时哪个名字不在新票的选项表里就按它拨回去 —— 见 <see cref="Mpv.InlineSwitch.FilmScoped"/>。
    /// </summary>
    private IReadOnlyDictionary<string, string> _filmDefaults = new Dictionary<string, string>(StringComparer.Ordinal);


    /// <summary>Only ever touched by the event thread, then published through <see cref="Status"/>.</summary>
    private PlayerStatus _status = new();

    /// <summary>
    /// The <c>StatusChanged</c> gate, kept out of <see cref="_status"/> on purpose: <see cref="_status"/>
    /// is the freshest value for a direct <see cref="Status"/> read, while the coalescer measures the
    /// threshold against the last snapshot it actually let through. Sharing one field advanced the
    /// comparison baseline on every sub-threshold tick, so the position never accumulated the 0.25s the
    /// gate wants and the 集成模式 seek bar never moved — see <see cref="StatusCoalescer"/>.
    /// </summary>
    private readonly StatusCoalescer _coalescer = new();

    public bool HasControlChannel => true;

    public bool? PictureInHostWindow => AudioOnly ? null : surface is not null;

    public bool IsPaused => _status.Paused;

    public PlayerStatus Status => _status;

    public event Action<bool>? PauseChanged;

    public event Action<PlayerStatus>? StatusChanged;

    public event Action<IReadOnlyList<MpvTrack>>? TracksChanged;

    /// <summary>视频窗 Lua UI 发来的 <c>momoka-*</c> 消息；只在事件线程上发，订阅方负责调度。</summary>
    public event Action<string, string>? HostMessageReceived;

    /// <summary>
    /// 独占窗口的置顶变了（uosc 那颗图钉、T 键的 <c>cycle ontop</c>、窗口自己的变化都算）；只在事件
    /// 线程上发，订阅方负责调度。第一次观察回执也会来一条 —— 那是出生时按设置写下去的那一档，宿主
    /// 拿到的值与它刚存的相同，记账那边同值不落盘，所以不必特判。
    /// </summary>
    public event Action<bool>? TopMostChanged;

    /// <summary>
    /// uosc 的握手是否已到（<c>momoka-ready</c>）。脚本先于宿主订阅启动，这一位把迟到错过的
    /// 握手留成可读的状态，而不是让「没收到」永远无法与「没订阅」区分。
    /// </summary>
    public bool VideoWindowUiReady { get; private set; }

    /// <summary>Starts the event thread, subscribes to the state the chrome needs, then loads the file.</summary>
    internal void Start(PlaybackRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // 换片要用的「出厂值」在这一拍读：事件线程还没起来，没有任何并发，而且此刻还没有任何一集
        // 改过这些属性（见 InlineSwitch.FilmScoped 的说明）。
        if (!AudioOnly)
        {
            _filmDefaults = ReadFilmDefaults();
            CaptureShaderRestoreOptions();
        }

        Observe(ObserveTimePos, "time-pos", LibMpvNative.FormatDouble);
        Observe(ObserveDuration, "duration", LibMpvNative.FormatDouble);
        Observe(ObservePause, "pause", LibMpvNative.FormatFlag);
        Observe(ObserveVolume, "volume", LibMpvNative.FormatDouble);
        Observe(ObserveMute, "mute", LibMpvNative.FormatFlag);
        Observe(ObserveSpeed, "speed", LibMpvNative.FormatDouble);
        Observe(ObserveCacheTime, "demuxer-cache-time", LibMpvNative.FormatDouble);
        Observe(ObservePausedForCache, "paused-for-cache", LibMpvNative.FormatFlag);
        Observe(ObserveCacheState, "demuxer-cache-state", LibMpvNative.FormatNone);
        // mpv afd386480: DOCS/man/input.rst cache-speed; player/command.c mp_property_cache_speed.
        // This int64 observation preserves an idle zero, unlike raw-input-rate's optional map field.
        Observe(ObserveCacheSpeed, "cache-speed", LibMpvNative.FormatInt64);
        Observe(ObserveCacheMode, "cache", LibMpvNative.FormatNone);
        Observe(ObserveNetwork, "demuxer-via-network", LibMpvNative.FormatFlag);
        Observe(ObserveChapters, "chapter-list", LibMpvNative.FormatNone);
        Observe(ObserveLoopA, "ab-loop-a", LibMpvNative.FormatNone);
        Observe(ObserveLoopB, "ab-loop-b", LibMpvNative.FormatNone);

        // Notification only: the list itself is read on the event thread, where the node tree can
        // be walked and freed in one place.
        Observe(ObserveTrackList, "track-list", LibMpvNative.FormatNone);

        // Same shape: the change arrives here, the pointer is read where it arrives. 集成管线专属：
        // 独立播放根本没有 surface（mpv 画在自己的顶层窗口里），这里什么都不订阅，也没有几何要喂。
        if (surface is not null)
        {
            Observe(ObserveSwapchain, "display-swapchain", LibMpvNative.FormatNone);

            surface.GeometryChanged += OnGeometryChanged;
            surface.SetFrameCapture(CaptureFrameAsync);

            // First pass before the file loads: force-window=immediate may already have produced
            // a swapchain, and attaching it now is what keeps the panel black rather than
            // transparent while the stream opens.
            _ = Task.Run(RefreshComposition);
        }
        else if (!AudioOnly)
        {
            // 独占模式：出生时 force-window=no，窗口要等画面，所以「按住窗口」得等 vo-configured
            // 翻真（见 OnPropertyChange）。集成模式不需要——它的 force-window 一直是 immediate。
            Observe(ObserveVoConfigured, "vo-configured", LibMpvNative.FormatFlag);

            // 同一扇窗的置顶：出生值由 StandaloneWindowPolicy 按上次保存的那一档写下去，之后谁改了都从
            // 这里出来（见 ObserveTopMost）。
            Observe(ObserveTopMost, "ontop", LibMpvNative.FormatFlag);
        }

        cancellationToken.ThrowIfCancellationRequested();
        _eventThread = new Thread(EventLoop) { IsBackground = true, Name = "libmpv-events" };
        _eventThread.Start();

        cancellationToken.ThrowIfCancellationRequested();
        if (!Command("loadfile", MpvMediaResource.Build(request), "replace"))
            throw new InvalidOperationException("内置播放器未接受媒体加载命令");
        cancellationToken.ThrowIfCancellationRequested();
        Log.Info(Category, "内置播放器已发送媒体加载请求");
    }

    // ---- taking the next file in the same window ---------------------------------
    //
    // 独占模式的选集与连播走的这条（2026-09-19 用户令「换集不要每次都关窗重开」）。判断在
    // Mpv.InlineSwitch 里（纯函数），这里只管执行：先把手头这一跑叫醒（HandOver），再在这一拍把
    // 下一票的运行期部分写下去、发一条 loadfile。窗口、全屏状态、整套 uosc 都不动。

    /// <summary>快路只对独占模式的内置会话开放：集成管线的画面挂在宿主合成树上，换源要动的几何不止一份。</summary>
    private bool Swapable => !AudioOnly && surface is null && signature is not null && signatureFor is not null;

    public bool WasHandedOver => _handedOver;

    // These three answer from this class's own fields and never call into mpv, so they stay outside the
    // API gate: inside it they would queue behind a native call that is waiting on the renderer, and the
    // question 「may the next file reuse this window」 would then hang the caller for as long as the GPU
    // takes (2026-10-27). Nothing here can touch freed memory — the only shared state is a flag.
    public bool CanSwapTo(PlaybackRequest request) =>
        !request.AudioOnly && Swapable && _status.Loaded && !_swapping && !_contextClosed.Task.IsCompleted
        && InlineSwitch.CanTakeOver(_stopRequested, _handedOver, _exit.Task.IsCompleted, _apiGate.IsDestroyed)
        && InlineSwitch.SameSignature(signature!, signatureFor!(request));

    public void HandOver()
    {
        lock (_fileTransitionGate)
        {
            if (_stopRequested || _exit.Task.IsCompleted) return;
            _handedOver = true;
            _apiGate.NextGeneration();
            if (_exit.TrySetResult(new PlaybackExit(PlaybackEndReason.Stopped, LastPosition, 0, null)))
                _finishedReason = PlaybackEndReason.Stopped;
        }
    }

    public bool TryRetainAfterEndOfFile()
    {
        lock (_fileTransitionGate)
        {
            if (!Swapable || signature!.UsesCustomConfig || !_status.Loaded || _swapping || _stopRequested || _apiGate.IsDestroyed
                || _contextClosed.Task.IsCompleted || _finishedReason != PlaybackEndReason.EndOfFile || !_exit.Task.IsCompleted) return false;
            if (_handedOver) return true;
            _handedOver = true;
            _apiGate.NextGeneration();
            return true;
        }
    }

    /// <summary>
    /// 独占模式的同窗换片。<b>这一笔留在调用线程上，是上面那条规则唯一的例外。</b>
    /// <para>
    /// 它只在独占管线里可达 —— 集成管线的画面挂在宿主合成树上，<see cref="Swapable"/> 为假 —— 而且它是
    /// 「换一集」的一次性动作，不是每秒都跑的轮询。更要紧的是时序：<see cref="HandOver"/> 会当场解开
    /// <see cref="_exit"/>，收尾那一头可能已经排上了；这一笔必须紧跟着同步发出去，改成线程池排队就会
    /// 给「退出已经宣布、换片还没发」留出一段窗口。R-051 钉着它同步完成，不是顺手写的。
    /// </para>
    /// </summary>
    public Task<bool> SwapToAsync(PlaybackRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Guard(() => Swap(request, cancellationToken)));
    }

    private bool Swap(PlaybackRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (request.AudioOnly || !Swapable || _contextClosed.Task.IsCompleted || !InlineSwitch.SameSignature(signature!, signatureFor!(request))
            || !InlineSwitch.CanTakeOver(_stopRequested, _handedOver, _exit.Task.IsCompleted, _apiGate.IsDestroyed)) return false;

        // Analysis restores temporary settings in its unload hook. Recreate while it owns a task,
        // rather than allowing that hook to restore old speed/crop values over a successor ticket.
        if (MpvAnalysis.IsTrue(ReadText("user-data/momoka-analysis-active"))) return false;
        IReadOnlyList<KeyValuePair<string, string>> filmOptions;
        try { filmOptions = InlineSwitch.FilmScoped(_filmDefaults, request, ReadText("profile-list")); }
        catch (Exception error)
        {
            Log.Warn(Category, "换片无法恢复画质预设，改为重新启动播放器", error);
            return false;
        }

        // Screenshot repetition is process-scoped in mpv, so stop it before handing this context to another file.
        if (!_eachFrameScreenshot.Stop(arguments => LibMpvBackend.Run(context, arguments))) return false;
        var nextTransport = PlaybackHttpTransport.Create(request);
        PlaybackRequest nativeRequest;
        try { nativeRequest = nextTransport?.Prepare(request) ?? request; }
        catch
        {
            RetireTransport(nextTransport);
            throw;
        }
        if (!TryCommitSwap())
        {
            RetireTransport(nextTransport);
            return false;
        }
        try
        {
            // Revoke the old Lua restore before establishing the successor's full
            // per-film options, including an explicit same-value video-sync choice.
            if (!BlockDanmakuCadence()) { RetireTransport(nextTransport); return false; }
            foreach (var (name, value) in filmOptions)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!Write(name, value)) { RetireTransport(nextTransport); return false; }
            }
            foreach (var (name, value) in InlineSwitch.PerFile(nativeRequest))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!Write(name, value)) { RetireTransport(nextTransport); return false; }
            }
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch
        {
            RetireTransport(nextTransport);
            throw;
        }
        var previousTransport = HttpTransport;
        HttpTransport = nextTransport;
        _swapping = true;
        _exit = new TaskCompletionSource<PlaybackExit>(TaskCreationOptions.RunContinuationsAsynchronously);
        _finishedReason = null;
        _handedOver = false;
        Interlocked.Exchange(ref _lastPositionMs, -1);
        if (!Command("loadfile", MpvMediaResource.Build(nativeRequest), "replace"))
        {
            RetireTransport(previousTransport);
            _swapping = false;
            _exit.TrySetResult(new PlaybackExit(PlaybackEndReason.Error, null, -1, "换片加载命令未被接受"));
            return false;
        }
        // The service can read Status immediately after Swap returns, before mpv dispatches StartFile.
        _status = _status with
        {
            Position = -1,
            Duration = 0,
            CacheEnd = 0,
            Loaded = false,
            PictureStarted = false,
            Buffering = false,
            Cache = TimelineCache.Empty,
            NetworkSource = false,
            NetworkBytesPerSecond = null,
            Chapters = null,
            LoopA = null,
            LoopB = null
        };
        RetireTransport(previousTransport);
        Log.Info(Category, $"独占换片：不关窗口，同一个 mpv 换源 —— {request.Title}");
        return true;
    }

    private bool TryCommitSwap()
    {
        lock (_fileTransitionGate)
        {
            if (_stopRequested || _contextClosed.Task.IsCompleted) return false;
            _apiGate.NextGeneration();
            return true;
        }
    }

    private void RetireTransport(PlaybackHttpTransport? transport)
    {
        if (transport is null) return;
        transport.Cancel();
        _retiredHttpTransports = Task.WhenAll(_retiredHttpTransports, transport.DisposeAsync().AsTask());
    }

    /// <summary>
    /// 问 mpv 要这批「跟着一集走」的属性的出厂默认值（<c>option-info/&lt;名字&gt;/default-value</c>）。
    /// 起播时读一次，在事件线程起来之前 —— 那一拍没有任何并发。
    /// </summary>
    private IReadOnlyDictionary<string, string> ReadFilmDefaults()
    {
        var defaults = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var name in InlineSwitch.PerFilmNames)
        {
            if (ReadText($"option-info/{name}/default-value") is { Length: > 0 } value) defaults[name] = value;
        }

        return defaults;
    }

    internal void CaptureShaderRestoreOptions()
    {
        if (UsesCustomConfig)
        {
            var restore = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (name, _) in ShaderGroupCatalog.NeutralOptions)
            {
                if (name == "glsl-shaders") continue;
                if (ReadText(name) is { } value) restore[name] = value;
            }
            ShaderRestoreOptions = restore;
        }
    }

    /// <summary>一条属性的文本值（同步，走 API 闸门）；读不到就是 null。</summary>
    private string? ReadText(string name) => Guard(() => ReadNativeText(name));

    /// <summary>A rejected reset, especially authentication, must not be followed by loading another file.</summary>
    private bool Write(string name, string value) => Guard(() =>
    {
        var error = LibMpvNative.mpv_set_property_string(context, name, value);
        if (error < 0) Log.Warn(Category, $"写 mpv 属性 {name} 失败：{LibMpvBackend.Describe(error)}");
        return error >= 0;
    });

    private void Observe(ulong id, string name, int format)
    {
        var error = LibMpvNative.mpv_observe_property(context, id, name, format);
        if (error < 0) Log.Warn(Category, $"订阅 mpv 属性 {name} 失败：{LibMpvBackend.Describe(error)}");
    }

    // ---- event loop -------------------------------------------------------------

    /// <summary>
    /// The one thread allowed to read from the context. It keeps running past the end of the file
    /// so mpv's log tail and its shutdown still arrive; the loop is left when mpv says it is going
    /// away or when disposal asks for it, and only then may the context be destroyed.
    /// </summary>
    private void EventLoop()
    {
        try
        {
            while (!_leaveLoop)
            {
                var pointer = LibMpvNative.mpv_wait_event(context, 1.0);
                if (pointer == IntPtr.Zero) continue;

                var mpvEvent = Marshal.PtrToStructure<LibMpvNative.MpvEvent>(pointer);
                try
                {
                    if (Guard(() => ProcessEvent(mpvEvent))) return;
                }
                catch (Exception error)
                {
                    Log.Warn(Category, "处理内置播放器事件失败", error);
                }
            }
        }
        finally
        {
            // Completion does not destroy on the reader's stack. A timed-out disposal resumes its
            // one asynchronous reclaimer, which joins this thread before touching the context.
            _eventLoopFinished.TrySetResult();
        }
    }

    private bool ProcessEvent(LibMpvNative.MpvEvent mpvEvent)
    {
        if (_swapping && mpvEvent.EventId is LibMpvNative.EventPropertyChange or LibMpvNative.EventFileLoaded
            or LibMpvNative.EventPlaybackRestart or LibMpvNative.EventClientMessage) return false;
        switch (mpvEvent.EventId)
        {
            case LibMpvNative.EventShutdown:
                _contextClosed.TrySetResult();
                Log.Info(Category, "内置播放器已关闭");
                Finish(_stopRequested ? PlaybackEndReason.Stopped : PlaybackEndReason.UserQuit, 0);
                return true;

            case LibMpvNative.EventEndFile:
                if (!StopRepeatingScreenshotAtFileBoundary()) break;
                var end = Marshal.PtrToStructure<LibMpvNative.MpvEventEndFile>(mpvEvent.Data);
                Log.Debug(Category, $"内置播放器报告文件结束：reason={end.Reason} error={end.Error}");

                // 换源那一下，mpv 会替**被换掉的那个文件**报一条 end-file，然后才 start-file（实测
                // 2026-09-19：两次换源两条 end-file）。照单全收的话新一集的监视会当场以为播完了，
                // 界面立刻退回浏览页 —— 所以从发出 loadfile 到新文件 start-file 之间，这条不算数。
                if (_swapping)
                {
                    Log.Debug(Category, "（这条属于被换掉的那个文件，不计入本次播放）");
                    break;
                }

                // MPV_END_FILE_REASON_REDIRECT 是播放列表展开：mpv 会继续播放其内容，不是真正 EOF。
                // 保留当前完成源、位置和合成输出，等后续实际文件结束或 shutdown；不改变加载/跟随策略。
                if (end.Reason == LibMpvNative.EndFileRedirect)
                {
                    Publish(_status with { NetworkSource = false, NetworkBytesPerSecond = null });
                    break;
                }

                Finish(Classify(end.Reason), end.Error);
                break;

            case LibMpvNative.EventStartFile:
                if (!StopRepeatingScreenshotAtFileBoundary()) break;
                Publish(_status with { NetworkSource = false, NetworkBytesPerSecond = null });
                // Swap 已清空上一集的读数。到新文件开始后，才接受它自己的属性事件。
                if (_swapping)
                {
                    _swapping = false;
                    Log.Info(Category, "独占换片：同一个视频窗已换上新片源（窗口与 Lua UI 都没动）");
                }
                break;

            case LibMpvNative.EventFileLoaded:
                // 只有声音的文件（没有视频轨）永远不会让 vo 立起来，force-window=no 之下就一个窗口都
                // 没有 —— 那种片子还是得给扇窗，不然连 uosc 的控件都无处可画。视频文件走 vo-configured
                // 那条路（见 OnPropertyChange），这里是给「没有画面可等」的情形兜底。
                if (!AudioOnly && surface is null && !_windowHeld && (ReadText("vid") is null or "no"))
                {
                    _windowHeld = true;
                    Write("force-window", "yes");
                    Log.Debug(Category, "这一版没有视频轨，独占窗口提前立起（force-window=yes）");
                }

                // A network -> network switch can keep the observed flag equal, so mpv need not
                // send another property-change after StartFile cleared the previous file's identity.
                var networkSource = !_stopRequested && !_finishedReason.HasValue
                    && LibMpvNative.mpv_get_property_flag(context, "demuxer-via-network", LibMpvNative.FormatFlag, out var network) >= 0
                    && network != 0;
                Publish(_status with { Loaded = true, NetworkSource = networkSource, Chapters = AudioOnly ? [] : ReadChapterList() ?? [] });
                PublishTracks();
                break;

            case LibMpvNative.EventPlaybackRestart:
                // 首帧已经交给视频输出 —— 加载遮罩（背景图）唯一的揭开判据，见 PictureReveal。
                // mpv 在每次 seek 落定时也会补一条（那一拍画面确实已经回来了，说「播放重新开始」
                // 并不假），而这一位一旦为真就该保持为真：遮罩只在起播那一段等着它。
                Log.Debug(Category, "mpv 报告播放真的开始了（首帧已交给视频输出）");
                Publish(_status with { PictureStarted = true });
                break;

            case LibMpvNative.EventPropertyChange:
                OnPropertyChange(mpvEvent);
                break;

            case LibMpvNative.EventClientMessage:
                OnClientMessage(mpvEvent.Data);
                break;

            case LibMpvNative.EventQueueOverflow:
                // mpv drops events when the client falls too far behind and says so with this
                // one. Observers re-notify on their next change, but a stall otherwise leaves
                // no trace — without it a dropped file-loaded would read as mpv going quiet
                // for no reason.
                Log.Warn(Category, "mpv 事件队列溢出，溢出期间的通知已丢失");
                break;

            case LibMpvNative.EventLogMessage:
                RememberLog(mpvEvent.Data);
                break;
        }
        return false;
    }

    private PlaybackEndReason Classify(int endFileReason) => endFileReason switch
    {
        LibMpvNative.EndFileEof => PlaybackEndReason.EndOfFile,
        LibMpvNative.EndFileError => PlaybackEndReason.Error,
        _ => _stopRequested ? PlaybackEndReason.Stopped : PlaybackEndReason.UserQuit
    };

    private void OnPropertyChange(LibMpvNative.MpvEvent mpvEvent)
    {
        if (mpvEvent.ReplyUserData == ObserveTrackList)
        {
            PublishTracks();
            return;
        }

        // Both unformatted observers land here with no data attached — the value is read where
        // the notification is handled, which for the swapchain is a typed property read below.
        if (mpvEvent.ReplyUserData == ObserveSwapchain)
        {
            RefreshComposition();
            return;
        }

        // 独占模式：窗口带着画面立起来了 —— 出生时是 force-window=no（不冒黑框），这一刻改回 yes，
        // 窗口此后跨 EOF、跨换片都活着（运行期可改，2026-09-19 实测：改这一下窗口不闪，且换源与播完
        // 之后窗口都还在）。只做一次；文件换掉时 vo-configured 可能再翻一遍，不必重复写。
        if (!AudioOnly && mpvEvent.ReplyUserData == ObserveVoConfigured)
        {
            var configured = Marshal.PtrToStructure<LibMpvNative.MpvEventProperty>(mpvEvent.Data);
            if (configured.Data != IntPtr.Zero && ReadFlag(configured) && !_windowHeld)
            {
                _windowHeld = true;
                Write("force-window", "yes");
                Log.Debug(Category, "独占窗口已立起：force-window 改回 yes（播完与换片都不再收窗）");
            }

            return;
        }

        // 独占窗口的置顶不参与 PlayerStatus：它不是画面状态，屏上那颗图钉归 uosc 自己画。这里只把用户
        // 改的那一档送出去记账（宿主写回设置），然后就走 —— 别让一次置顶翻转顺手 Publish 一份没有变化
        // 的状态。属性不可用时没有数据可读，静默跳过。
        if (mpvEvent.ReplyUserData == ObserveTopMost)
        {
            var pinned = Marshal.PtrToStructure<LibMpvNative.MpvEventProperty>(mpvEvent.Data);
            if (pinned.Data != IntPtr.Zero) TopMostChanged?.Invoke(ReadFlag(pinned));
            return;
        }

        switch (mpvEvent.ReplyUserData)
        {
            case ObserveCacheSpeed:
                var rateProperty = Marshal.PtrToStructure<LibMpvNative.MpvEventProperty>(mpvEvent.Data);
                // Unavailable is a fresh observation too: retaining the previous film's rate is misleading.
                double? rate = rateProperty.Data != IntPtr.Zero && rateProperty.Format == LibMpvNative.FormatInt64
                    && Marshal.ReadInt64(rateProperty.Data) is >= 0 and var bytesPerSecond ? bytesPerSecond : null;
                Publish(_status with { NetworkBytesPerSecond = _stopRequested || _finishedReason.HasValue ? null : rate });
                return;
            case ObserveCacheState:
                Publish(_status with { Cache = ReadTimelineCache() });
                return;
            case ObserveCacheMode:
                Publish(_status with { CacheMode = ReadText("cache") ?? "auto" });
                return;
            case ObserveChapters:
                if (_status.Loaded) Publish(_status with { Chapters = ReadChapterList() ?? [] });
                return;
            case ObserveLoopA:
                Publish(_status with { LoopA = ReadLoopPoint("ab-loop-a") });
                return;
            case ObserveLoopB:
                Publish(_status with { LoopB = ReadLoopPoint("ab-loop-b") });
                return;
        }

        var property = Marshal.PtrToStructure<LibMpvNative.MpvEventProperty>(mpvEvent.Data);

        // A property that has become unavailable arrives with no data — time-pos does this the
        // moment the file ends. The last known value is kept: it is the position the server has
        // to be told about, and zeroing it would report the film as unwatched.
        if (property.Data == IntPtr.Zero) return;

        var previous = _status;
        var status = previous;
        switch (mpvEvent.ReplyUserData)
        {
            case ObserveTimePos:
                var position = ReadDouble(property);
                Remember(position);
                status = status with { Position = Math.Max(0, position) };
                break;
            case ObserveDuration:
                status = status with { Duration = Math.Max(0, ReadDouble(property)) };
                break;
            case ObservePause:
                status = status with { Paused = ReadFlag(property) };
                break;
            case ObserveVolume:
                // Queued event data can predate command readback. Read under the shared API gate.
                if (LibMpvNative.mpv_get_property_double(context, "volume", LibMpvNative.FormatDouble, out var volume) < 0
                    || !double.IsFinite(volume)) return;
                status = status with { Volume = volume, VolumeKnown = true, VolumeSample = System.Diagnostics.Stopwatch.GetTimestamp() };
                break;
            case ObserveMute:
                status = status with { Muted = ReadFlag(property) };
                break;
            case ObserveSpeed:
                status = status with { Speed = ReadDouble(property) };
                break;
            case ObserveCacheTime:
                status = status with { CacheEnd = Math.Max(0, ReadDouble(property)) };
                break;
            case ObservePausedForCache:
                status = status with { Buffering = ReadFlag(property) };
                break;
            case ObserveNetwork:
                status = status with { NetworkSource = !_stopRequested && !_finishedReason.HasValue && ReadFlag(property) };
                break;
            default:
                return;
        }

        Publish(status);

        // After the snapshot, so a handler that asks for Status sees the pause it was told about.
        if (status.Paused != previous.Paused) PauseChanged?.Invoke(status.Paused);
    }

    private double? ReadLoopPoint(string name) =>
        LibMpvNative.mpv_get_property_double(context, name, LibMpvNative.FormatDouble, out var value) >= 0
            && double.IsFinite(value) && value >= 0 ? value : null;

    private TimelineCache ReadTimelineCache() => LibMpvNodes.Read(context, "demuxer-cache-state", root =>
    {
        var map = LibMpvNodes.Map(root);
        var ranges = new List<TimelineRange>();
        if (map.TryGetValue("seekable-ranges", out var list))
        {
            foreach (var item in LibMpvNodes.Children(list).Take(4096))
            {
                var range = LibMpvNodes.Map(item);
                var start = LibMpvNodes.Double(range, "start") ?? 0;
                var end = LibMpvNodes.Double(range, "end") ?? double.PositiveInfinity;
                if (double.IsFinite(start) && !double.IsNaN(end) && end > start) ranges.Add(new(start, end));
            }
        }
        return new TimelineCache(ranges.ToArray(), LibMpvNodes.Flag(map, "bof-cached"),
            LibMpvNodes.Flag(map, "eof-cached"), LibMpvNodes.Flag(map, "eof"), LibMpvNodes.Double(map, "cache-duration"));
    }, TimelineCache.Empty);

    private static double ReadDouble(LibMpvNative.MpvEventProperty property) =>
        property.Format == LibMpvNative.FormatDouble ? Marshal.PtrToStructure<double>(property.Data) : 0;

    private static bool ReadFlag(LibMpvNative.MpvEventProperty property) =>
        property.Format == LibMpvNative.FormatFlag && Marshal.ReadInt32(property.Data) != 0;

    /// <summary>
    /// Lua 脚本的一条 <c>script-message</c>。参数指针在下一次 <c>mpv_wait_event</c> 前失效，
    /// 所以先把全部字符串复制成托管值，再谈解析与分发；解析按 <see cref="VideoWindowContract"/>
    /// 收窄 —— 不是宿主的消息在这里就丢掉，不上传不打扰。
    /// </summary>
    private void OnClientMessage(IntPtr data)
    {
        var message = Marshal.PtrToStructure<LibMpvNative.MpvEventClientMessage>(data);
        if (message.Count is < 1 or > ClientMessageMaxArgs) return;

        var arguments = new List<string>(message.Count);
        for (var index = 0; index < message.Count; index++)
        {
            var pointer = Marshal.ReadIntPtr(message.Args, index * Marshal.SizeOf<IntPtr>());
            if (pointer == IntPtr.Zero) return;
            arguments.Add(Marshal.PtrToStringUTF8(pointer) ?? "");
        }

        if (VideoWindowContract.Parse(arguments) is not { } parsed) return;

        if (parsed.Key == VideoWindowContract.Ready) VideoWindowUiReady = true;

        if (parsed.Key == VideoWindowContract.Ready)
            Log.Info(Category, $"视频窗 Lua UI 已就绪（uosc {parsed.Value}）");
        else
            Log.Debug(Category, $"视频窗消息：{parsed.Key} {parsed.Value}");

        HostMessageReceived?.Invoke(parsed.Key, parsed.Value);
    }

    /// <summary>
    /// Publishes a snapshot, but only when it differs in something the chrome draws. mpv notifies
    /// time-pos observers on every frame; forwarding all of them would marshal sixty UI updates a
    /// second to redraw the same pixels.
    /// <para>
    /// <see cref="_status"/> is set unconditionally so a direct <see cref="Status"/> read always sees the
    /// freshest value; the <see cref="StatusCoalescer"/> owns the threshold and measures it against the
    /// last snapshot it let through, not against this one. Those two must stay apart — measuring the gate
    /// against the always-fresh value let the position creep forever without ever tripping it, which is
    /// what stopped the 集成模式 seek bar from moving between coarse events.
    /// </para>
    /// </summary>
    private void Publish(PlayerStatus status)
    {
        _status = status;
        if (_coalescer.ShouldPublish(status)) StatusChanged?.Invoke(status);
    }

    private void PublishTracks()
    {
        if (TracksChanged is null) return;

        var tracks = ReadTrackList();
        if (tracks is { Count: > 0 }) TracksChanged.Invoke(tracks);
    }

    // ---- composition output -----------------------------------------------------

    /// <summary>
    /// One geometry pass: size, then swapchain. Composition only — the 独立播放 pipeline never gets
    /// here, because nothing subscribes to it. Runs on the event thread (a property change said the
    /// swapchain moved) or on a worker (the panel said its geometry moved); the worker path goes
    /// through the API gate like every other call from outside this thread.
    /// <para>
    /// mpv reads its output size from <c>d3d11-composition-size</c> — there is no window for it
    /// to measure — and the panel learns which swapchain to composite from
    /// <c>display-swapchain</c>. A pass with nothing new to say costs two native calls, which is
    /// not worth bookkeeping to avoid: mpv-winui answers its own geometry changes the same way.
    /// </para>
    /// </summary>
    private void RefreshComposition()
    {
        if (surface is null) return;

        _apiGate.Run(() =>
        {
            var (width, height) = surface.Size;
            if (width > 0 && height > 0)
            {
                LibMpvNative.mpv_set_property_string(
                    context, "d3d11-composition-size", $"{width}x{height}");
            }

            var error = LibMpvNative.mpv_get_property_int64(
                context, "display-swapchain", LibMpvNative.FormatInt64, out var chain);

            // Zero on any refusal — vo not up yet, playback torn down — and the panel reads that
            // as "composite nothing", which is the honest answer in both cases.
            surface.AttachSwapChain(error >= 0 && chain != 0 ? new IntPtr(chain) : IntPtr.Zero);
            return true;
        }, composition: true);
    }

    private Task<VideoFrame?> CaptureFrameAsync(bool includeOverlays) => Task.Run(() =>
        _apiGate.Run(() => LibMpvFrame.Capture(context, includeOverlays), composition: true));

    private void StopComposition() => _apiGate.StopComposition(() =>
    {
        if (surface is null) return;
        surface.SetFrameCapture(null);
        surface.GeometryChanged -= OnGeometryChanged;
        surface.AttachSwapChain(IntPtr.Zero);
    });

    private int _compositionRefreshPending;
    private int _compositionRefreshRunning;

    private void OnGeometryChanged()
    {
        Interlocked.Exchange(ref _compositionRefreshPending, 1);
        StartCompositionRefresh();
    }

    private void StartCompositionRefresh()
    {
        if (Interlocked.CompareExchange(ref _compositionRefreshRunning, 1, 0) != 0) return;
        _ = Task.Run(() =>
        {
            try
            {
                while (Interlocked.Exchange(ref _compositionRefreshPending, 0) != 0)
                    RefreshComposition();
            }
            catch (Exception error)
            {
                Log.Warn(Category, "更新视频输出尺寸失败", error);
            }
            finally
            {
                Interlocked.Exchange(ref _compositionRefreshRunning, 0);
                // 请求可能落在最后一次读 pending 与放开 running 之间，不能漏掉最终尺寸。
                if (Volatile.Read(ref _compositionRefreshPending) != 0) StartCompositionRefresh();
            }
        });
    }

    private static void RememberLog(IntPtr data)
    {
        // Native diagnostics can echo authenticated URLs and headers; retain severity, never raw payload.
        var message = Marshal.PtrToStructure<LibMpvNative.MpvEventLogMessage>(data);
        if (message.LogLevel <= 30) Log.Debug(Category, $"mpv 报告诊断（级别 {message.LogLevel}，原文未保留）");
    }

    // ---- position --------------------------------------------------------------

    /// <summary>
    /// The observed position, with no call into mpv: the event thread has already been told, and
    /// asking again would only add a chance of reading a different moment than the one on screen.
    /// </summary>
    public Task<double?> GetPositionAsync(CancellationToken cancellationToken) =>
        Task.FromResult(LastPosition);

    private void Remember(double seconds) =>
        Interlocked.Exchange(ref _lastPositionMs, (long)Math.Max(0, seconds * 1000));

    private double? LastPosition =>
        Interlocked.Read(ref _lastPositionMs) is var milliseconds && milliseconds < 0 ? null : milliseconds / 1000d;

    // ---- runtime control --------------------------------------------------------

    /// <summary>
    /// mpv accepts every value this client ever sets (volume, aid, sid, glsl-shaders…) in its
    /// string form, so one string call covers them all. Off the caller's thread: a volume drag
    /// would otherwise put a native call under mpv's core lock on the UI thread, once per mouse
    /// move. Silently does nothing once destroyed — the playback ended and there is no one to tell.
    /// </summary>
    public Task SetPropertyAsync(string name, object? value, CancellationToken cancellationToken)
    {
        if (value is null) return Task.CompletedTask;
        cancellationToken.ThrowIfCancellationRequested();

        var text = ToMpvString(value);
        var generation = _apiGate.Generation;
        // Speed is an absolute, high-frequency UI value. Other properties and relative commands
        // keep their existing execution contract; do not fold track/option transactions together.
        if (name == "speed") return QueueSpeedWriteAsync(generation, text, cancellationToken);
        return Task.Run(() => _apiGate.RunFor(generation, () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_handedOver || _stopRequested) return false;
            if (name == "video-sync") return ChangeVideoSync(() =>
            {
                var timingError = LibMpvNative.mpv_set_property_string(context, name, text);
                if (timingError < 0) Log.Warn(Category, $"设置 mpv 属性 {name} 失败：{LibMpvBackend.Describe(timingError)}");
                return timingError >= 0;
            });
            var error = LibMpvNative.mpv_set_property_string(context, name, text);
            if (error < 0) Log.Warn(Category, $"设置 mpv 属性 {name} 失败：{LibMpvBackend.Describe(error)}");
            return true;
        }), CancellationToken.None);
    }

    private readonly object _speedWriteGate = new();
    private (long Generation, string Text, CancellationToken Token)? _pendingSpeedWrite;
    private TaskCompletionSource? _speedWriteCompletion;

    /// <summary>
    /// One worker and one replaceable pending value, even while mpv holds its native gate for seconds.
    /// A burst shares its completion; cancellation only cancels that caller's wait and, if still the
    /// latest value, skips its write. Superseded absolute values are deliberately not replayed.
    /// </summary>
    private Task QueueSpeedWriteAsync(long generation, string text, CancellationToken cancellationToken)
    {
        lock (_speedWriteGate)
        {
            if (generation != _apiGate.Generation || _apiGate.IsDestroyed || _contextClosed.Task.IsCompleted
                || _handedOver || _stopRequested) return Task.CompletedTask;
            _pendingSpeedWrite = (generation, text, cancellationToken);
            if (_speedWriteCompletion is null)
            {
                _speedWriteCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _ = Task.Run(DrainSpeedWrites);
            }
            return cancellationToken.CanBeCanceled
                ? _speedWriteCompletion.Task.WaitAsync(cancellationToken) : _speedWriteCompletion.Task;
        }
    }

    private void DrainSpeedWrites()
    {
        TaskCompletionSource completion;
        Exception? failure = null;
        try
        {
            while (true)
            {
                // Read the latest value AFTER acquiring the native gate: taking it before the wait
                // would unnecessarily replay the first drag position when that gate finally opens.
                Guard(() =>
                {
                    (long Generation, string Text, CancellationToken Token)? pending;
                    lock (_speedWriteGate)
                    {
                        pending = _pendingSpeedWrite;
                        _pendingSpeedWrite = null;
                    }
                    if (pending is not { } write || write.Token.IsCancellationRequested
                        || write.Generation != _apiGate.Generation || _contextClosed.Task.IsCompleted
                        || _handedOver || _stopRequested) return false;
                    var error = LibMpvNative.mpv_set_property_string(context, "speed", write.Text);
                    if (error < 0) Log.Warn(Category, $"设置 mpv 属性 speed 失败：{LibMpvBackend.Describe(error)}");
                    return true;
                });
                lock (_speedWriteGate)
                {
                    if (_pendingSpeedWrite is not null && !_apiGate.IsDestroyed && !_contextClosed.Task.IsCompleted)
                        continue;
                    _pendingSpeedWrite = null;
                    completion = _speedWriteCompletion!;
                    _speedWriteCompletion = null;
                    break;
                }
            }
        }
        catch (Exception error)
        {
            failure = error;
            lock (_speedWriteGate)
            {
                _pendingSpeedWrite = null;
                completion = _speedWriteCompletion!;
                _speedWriteCompletion = null;
            }
        }
        if (failure is null) completion.TrySetResult();
        else completion.TrySetException(failure);
    }

    public long FileGeneration => _apiGate.Generation;

    public bool SupportsShaderBatch => signature?.Pipeline == VideoPipelineKind.Integrated;

    /// <summary>
    /// mpv 270367e8af coalesces UPDATE_VIDEO when applying config-file options, whereas individual
    /// set commands synchronously notify the renderer. Avoid rendering the old chain repeatedly with
    /// intermediate prerequisites. Its config parser can return success after partial application,
    /// so verify every effective option under the same native gate before reporting success.
    /// </summary>
    public Task<bool> ApplyShaderOptionsForFileAsync(long expectedFileGeneration,
        IReadOnlyList<KeyValuePair<string, string>> options, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!SupportsShaderBatch) return Task.FromResult(false);
        // Snapshot before queueing: caller-owned collections cannot change the config or readback target.
        var target = options.ToArray();
        var configuration = ShaderSwitch.Configuration(target);
        return Task.Run(() => _apiGate.RunFor(expectedFileGeneration, () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_handedOver || _stopRequested) return false;
            var path = Path.Combine(Path.GetTempPath(), $"momoka-shader-{Guid.NewGuid():N}.conf");
            try
            {
                using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    file.Write(Encoding.UTF8.GetBytes(configuration));
                // Hold a read-only lease while mpv opens and parses the completed file.
                using var readLease = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                var applied = LibMpvNative.mpv_load_config_file(context, path) >= 0;
                foreach (var (name, value) in target)
                {
                    string? actual;
                    if (name == "glsl-shaders")
                    {
                        var paths = LibMpvNodes.Read<IReadOnlyList<string>?>(context, name, LibMpvNodes.Strings, null);
                        actual = paths is null ? null : MpvListValue.JoinFiles(paths);
                    }
                    else actual = ReadNativeText(name);
                    applied &= string.Equals(value, actual, StringComparison.Ordinal);
                }
                return applied;
            }
            finally
            {
                try { File.Delete(path); }
                catch (IOException error) { Log.Warn(Category, "清理临时着色器配置失败", error); }
                catch (UnauthorizedAccessException error) { Log.Warn(Category, "清理临时着色器配置失败", error); }
            }
        }), CancellationToken.None);
    }

    public Task<bool> CommandForFileAsync(long expectedFileGeneration, IReadOnlyList<string> arguments,
        CancellationToken cancellationToken) => CommandAsync(expectedFileGeneration, arguments, cancellationToken);

    public Task<bool> CommandAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken) =>
        CommandAsync(null, arguments, cancellationToken);

    private Task<bool> CommandAsync(long? expectedFileGeneration, IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
    {
        if (arguments.Count == 0) return Task.FromResult(true);
        cancellationToken.ThrowIfCancellationRequested();

        var copy = arguments.ToArray();
        // A transaction supplies its captured file generation; never rebind it to a successor.
        var generation = expectedFileGeneration ?? _apiGate.Generation;
        return Task.Run(() => _apiGate.RunFor(generation, () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return !_handedOver && !_stopRequested && Command(HttpTransport?.MapCommand(copy) ?? copy);
        }), CancellationToken.None);
    }

    public Task<IReadOnlyList<MpvTrack>> GetTracksAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return TracksAsync();

        async Task<IReadOnlyList<MpvTrack>> TracksAsync() =>
            await ReadAsync(ReadTrackList).ConfigureAwait(false) ?? [];
    }

    /// <summary>
    /// mpv's own chapter marks in one node read — the same shape <see cref="ReadTrackList"/> takes.
    /// The count probe stays the caller's readiness gate; this is the call that replaces walking
    /// the list two questions per chapter.
    /// </summary>
    public Task<IReadOnlyList<SkipChapter>> GetChaptersAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ChaptersAsync();

        async Task<IReadOnlyList<SkipChapter>> ChaptersAsync() =>
            await ReadAsync(ReadChapterList).ConfigureAwait(false) ?? [];
    }

    private IReadOnlyList<SkipChapter>? ReadChapterList() =>
        LibMpvNodes.Read<IReadOnlyList<SkipChapter>?>(context, "chapter-list", root =>
        {
            var chapters = new List<SkipChapter>();

            foreach (var item in LibMpvNodes.Children(root))
            {
                var map = LibMpvNodes.Map(item);

                // A chapter without a time cannot be placed anywhere and is skipped whole; the
                // title is optional, and most chapters of a typical file have none.
                if (LibMpvNodes.Double(map, "time") is not { } start) continue;
                chapters.Add(new SkipChapter(start, LibMpvNodes.String(map, "title")));
            }

            return chapters;
        }, null);

    public Task<double?> GetNumberAsync(string name, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ReadAsync<double?>(() =>
        {
            var success = LibMpvNative.mpv_get_property_double(context, name, LibMpvNative.FormatDouble, out var number) >= 0;
            if (success && name == "volume") Interlocked.Exchange(ref _volumeReadSample, System.Diagnostics.Stopwatch.GetTimestamp());
            return success ? number : null;
        });
    }
    private long _volumeReadSample;
    public long VolumeReadSample => Interlocked.Read(ref _volumeReadSample);

    public Task<bool?> HasOptionAsync(string name, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ReadAsync<bool?>(() =>
        {
            var buffer = Marshal.AllocHGlobal(Marshal.SizeOf<LibMpvNative.MpvNode>());
            try
            {
                Marshal.StructureToPtr(new LibMpvNative.MpvNode(), buffer, false);
                var result = LibMpvNative.mpv_get_property(context, $"option-info/{name}", LibMpvNative.FormatNode, buffer);
                return result >= 0 ? true : result == -8 ? false : null;
            }
            finally
            {
                LibMpvNative.mpv_free_node_contents(buffer);
                Marshal.FreeHGlobal(buffer);
            }
        });
    }

    public Task<string?> GetTextAsync(string name, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ReadAsync(() => ReadNativeText(name));
    }

    private string? ReadNativeText(string name)
    {
        // mpv hands back a copy it allocated, so marshal and free it before dropping the native gate.
        var pointer = LibMpvNative.mpv_get_property_string(context, name);
        if (pointer == IntPtr.Zero) return null;

        try { return Marshal.PtrToStringUTF8(pointer); }
        finally { LibMpvNative.mpv_free(pointer); }
    }

    public Task<IReadOnlyList<string>?> GetStringListAsync(string name, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ReadAsync(() => LibMpvNodes.Read<IReadOnlyList<string>?>(context, name, LibMpvNodes.Strings, null));
    }

    private static string ToMpvString(object value) => value switch
    {
        bool flag => flag ? "yes" : "no",
        double number => number.ToString("0.###", CultureInfo.InvariantCulture),
        int number => number.ToString(CultureInfo.InvariantCulture),
        long number => number.ToString(CultureInfo.InvariantCulture),
        _ => value.ToString() ?? ""
    };

    /// <summary>
    /// Runs one native read <b>off the caller's thread</b>, under the API gate and the file generation it
    /// was asked for.
    /// <para>
    /// <b>Why this exists.</b> Every call into libmpv waits for mpv's core thread, and that thread is
    /// blocked for as long as the video output takes to reconfigure. On a GPU that cannot keep up with the
    /// chain, the first frame of a film is exactly that reconfig: 2026-10-27's log shows 23.7 s between
    /// 「遮罩收起」 and 「遮罩揭开」 with ArtCNN at 2560×1440 on the integrated D3D11 pipeline — and the
    /// same 23.4 s gap in the page's 10 Hz heartbeat, because the aspect poll's
    /// <c>video-params/w</c> read ran on the UI thread and waited for the renderer. Reads are therefore
    /// queued like writes: the answer can be late, the caller never blocks on the picture.
    /// </para>
    /// <para>
    /// The generation is captured here, on the calling thread, for the same reason
    /// <see cref="CommandAsync(IReadOnlyList{string}, CancellationToken)"/> captures it: a read that has
    /// not started yet must not answer about the file that replaced it, so it returns the default instead.
    /// </para>
    /// </summary>
    private Task<T?> ReadAsync<T>(Func<T> work)
    {
        var generation = _apiGate.Generation;
        return Task.Run(() => _apiGate.RunFor(generation, work), CancellationToken.None);
    }

    /// <summary>
    /// Runs one native call under the API gate. Returns the default value when the handle is
    /// already destroyed, so callers never touch a freed mpv context.
    /// <para>
    /// <b>Only for calls that reach the context.</b> Anything that answers from this class's own fields
    /// stays outside the gate — see <see cref="LibMpvLifetimeGate"/> — because the gate can be held for as
    /// long as the renderer takes.
    /// </para>
    /// </summary>
    private T? Guard<T>(Func<T> work) => _apiGate.Run(work);

    private IReadOnlyList<MpvTrack>? ReadTrackList() =>
        LibMpvNodes.Read<IReadOnlyList<MpvTrack>?>(context, "track-list", root =>
        {
            var tracks = new List<MpvTrack>();

            foreach (var item in LibMpvNodes.Children(root))
            {
                var map = LibMpvNodes.Map(item);
                var type = LibMpvNodes.String(map, "type");
                if (type is not ("audio" or "sub" or "video")) continue;

                var id = LibMpvNodes.Int(map, "id");
                if (id is null) continue;

                tracks.Add(new MpvTrack(
                    id.Value,
                    type,
                    LibMpvNodes.String(map, "lang"),
                    LibMpvNodes.String(map, "title"),
                    LibMpvNodes.Flag(map, "default"),
                    LibMpvNodes.Flag(map, "selected"))
                {
                    // All optional: a demuxer that cannot answer simply leaves the key out, and the
                    // picker then shows one fewer thing about the track rather than nothing at all.
                    Codec = LibMpvNodes.String(map, "codec"),
                    MainSelection = LibMpvNodes.Int(map, "main-selection"),
                    FfmpegIndex = LibMpvNodes.Int(map, "ff-index"),
                    ExternalFilename = HttpTransport?.Original(LibMpvNodes.String(map, "external-filename"))
                        ?? LibMpvNodes.String(map, "external-filename"),
                    Channels = LibMpvNodes.String(map, "demux-channels"),
                    ChannelCount = LibMpvNodes.Int(map, "demux-channel-count") ?? 0,
                    SampleRate = LibMpvNodes.Int(map, "demux-samplerate") ?? 0,
                    BitRate = LibMpvNodes.Int(map, "demux-bitrate") ?? 0,
                    Forced = LibMpvNodes.Flag(map, "forced"),
                    External = LibMpvNodes.Flag(map, "external"),
                    Image = LibMpvNodes.Flag(map, "image"),
                    HearingImpaired = LibMpvNodes.Flag(map, "hearing-impaired")
                });
            }

            return tracks;
        }, []);

    // ---- exit -------------------------------------------------------------------

    private void Finish(PlaybackEndReason reason, int error)
    {
        Publish(_status with { NetworkSource = false, NetworkBytesPerSecond = null });
        StopComposition();
        var message = reason == PlaybackEndReason.Error ? DescribeFailure(error) : null;
        if (_exit.TrySetResult(new PlaybackExit(reason, LastPosition, error, message))) _finishedReason = reason;
    }

    private static string DescribeFailure(int error) => $"内置播放器未能播放该文件（错误 {error}）";

    public async Task<PlaybackExit> WaitForExitAsync(CancellationToken cancellationToken) =>
        await _exit.Task.WaitAsync(cancellationToken).ConfigureAwait(false);

    private readonly object _shutdownGate = new();
    private Task? _stopTask;
    private Task? _stopWork;
    private Task? _disposeTask;
    private Task? _disposeWork;
    private Task? _lateDestroyTask;
    private static readonly TimeSpan ShutdownWait = TimeSpan.FromSeconds(3);

    /// <summary>Diagnostic evidence for completion of the one native-resource release owner, including a late worker join.</summary>
    internal Task NativeShutdownCompletion => _disposeWork ?? Task.CompletedTask;

    public Task StopAsync() => StopAsync(null);

    public Task StopForFileAsync(long expectedFileGeneration) => StopAsync(expectedFileGeneration);

    private Task StopAsync(long? expectedFileGeneration)
    {
        lock (_shutdownGate)
        {
            lock (_fileTransitionGate)
            {
                if (expectedFileGeneration is { } expected && expected != _apiGate.Generation) return Task.CompletedTask;
                _stopRequested = true;
            }
            return _stopTask ??= WaitForShutdownAsync(_stopWork = StopCoreAsync(), "停播");
        }
    }

    private async Task StopCoreAsync()
    {
        _contextClosed.TrySetResult();
        HttpTransport?.Cancel();
        await Task.Run(() =>
        {
            StopComposition();
            Guard(() => Command("quit"));
        }).ConfigureAwait(false);
        if (!await ExitWithinAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false))
            Guard(() => { Finish(PlaybackEndReason.Stopped, 0); return true; });
    }

    public Task ShowMessageAsync(string text) =>
        CommandAsync(["show-text", text], CancellationToken.None);

    /// <summary>
    /// Tears the player down in the only order libmpv allows: ask it to quit, let the event
    /// thread leave the loop, and destroy the context once nothing is inside it any more. The
    /// old code destroyed while that thread was blocked in <c>mpv_wait_event</c> on the same
    /// context, which is a use-after-free the process only sometimes survived.
    /// </summary>
    public ValueTask DisposeAsync()
    {
        lock (_shutdownGate)
        {
            if (_disposeTask is null)
            {
                // Admission closes before any native gate wait, so a wedged renderer cannot retain
                // new writes/reuse. The background owner still waits for every live native user.
                _contextClosed.TrySetResult();
                lock (_fileTransitionGate) _stopRequested = true;
                _leaveLoop = true;
                HttpTransport?.Cancel();
                _disposeWork = Task.Run(DisposeAllAsync);
                _disposeTask = WaitForShutdownAsync(_disposeWork, "释放");
            }
            return new ValueTask(_disposeTask);
        }
    }

    private async Task WaitForShutdownAsync(Task work, string phase)
    {
        try { await work.WaitAsync(ShutdownWait).ConfigureAwait(false); }
        catch (TimeoutException)
        {
            // This bound includes native gate/quit/destroy, not merely the reader Join. Never call
            // Finish here: it takes the same native gate and would defeat the public wait limit.
            if (_stopRequested && _exit.TrySetResult(new PlaybackExit(PlaybackEndReason.Stopped, LastPosition, 0, null)))
                _finishedReason = PlaybackEndReason.Stopped;
            Log.Warn(Category, $"内置播放器{phase}未及时完成；唯一后台收尾者继续等待，原生资源未提前释放");
            _ = ObserveShutdownAsync(work, phase);
        }
    }

    private static async Task ObserveShutdownAsync(Task work, string phase)
    {
        try { await work.ConfigureAwait(false); }
        catch (Exception error) { Log.Warn(Category, $"内置播放器迟到{phase}失败", error); }
    }

    private async Task DisposeAllAsync()
    {
        DisposeCore();
        if (HttpTransport is { } transport) await transport.DisposeAsync().ConfigureAwait(false);
        await _retiredHttpTransports.ConfigureAwait(false);
        if (_lateDestroyTask is { } late) await late.ConfigureAwait(false);
    }

    private void DisposeCore()
    {
        _contextClosed.TrySetResult();
        StopComposition();
        Guard(() =>
        {
            if (!_exit.Task.IsCompleted || _handedOver) Command("quit");
            return true;
        });
        _leaveLoop = true;
        JoinWorker(TimeSpan.FromSeconds(3));
        // A live native reader must never have its context freed underneath it. Keep exactly one
        // asynchronous owner after the bounded join; a recovered reader must not leak until exit.
        if (_eventThread is { IsAlive: true } worker) _lateDestroyTask = DestroyAfterWorkerAsync(worker);
        else Destroy();
    }

    private async Task DestroyAfterWorkerAsync(Thread worker)
    {
        await _eventLoopFinished.Task.ConfigureAwait(false);
        // The signal is in the loop's finally, a moment before the managed thread actually returns.
        // This join is only reached after that signal and runs off the UI thread, not a polling worker.
        worker.Join();
        try { Destroy(); }
        catch (Exception error) { Log.Warn(Category, "迟到回收内置播放器资源失败", error); }
    }

    /// <summary>mpv_terminate_destroy is only safe to call once, after the event thread exits.</summary>
    private void Destroy() => _apiGate.Destroy(() =>
    {
        try { LibMpvNative.mpv_terminate_destroy(context); }
        finally
        {
            try { CustomConfig?.Dispose(); }
            finally { SvpLease?.Dispose(); }
        }
    });

    private void JoinWorker(TimeSpan timeout)
    {
        if (_eventThread is not { IsAlive: true }) return;
        if (_eventThread.Join(timeout)) return;

        // A permanently wedged native reader still must not hang shutdown. If it recovers, the
        // asynchronous reclaimer joins it and releases native/config/SVP ownership exactly once.
        Log.Warn(Category, "内置播放器事件线程未及时退出；线程恢复后自动回收资源，未恢复时由进程退出兜底");
    }

    private async Task<bool> ExitWithinAsync(TimeSpan timeout)
    {
        try
        {
            await _exit.Task.WaitAsync(timeout).ConfigureAwait(false);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    /// <summary>
    /// Sends a command as a null-terminated UTF-8 argument list. The marshalling itself lives in
    /// <see cref="LibMpvBackend.Run"/> — the same call the arrow keys' <c>keybind</c> goes through before
    /// this handle exists.
    /// </summary>
    private bool StopRepeatingScreenshotAtFileBoundary()
    {
        if (_eachFrameScreenshot.Stop(arguments => LibMpvBackend.Run(context, arguments))) return true;
        // Continuing would allow a process-scoped screenshot loop to write the successor file.
        _stopRequested = true;
        _contextClosed.TrySetResult();
        Log.Warn(Category, "逐帧截图无法停止，退出当前播放器实例以保护下一文件");
        LibMpvBackend.Run(context, "quit");
        return false;
    }

    private bool Command(params string[] arguments)
    {
        // The ownership transaction shares this native/file gate, including same-value
        // writes that do not produce an mpv property-change notification.
        if (arguments.Length >= 2 && arguments[1] == "video-sync"
            && arguments[0] is "set" or "cycle" or "cycle-values" or "add" or "multiply")
            return ChangeVideoSync(() => _eachFrameScreenshot.Execute(arguments, command => LibMpvBackend.Run(context, command)));
        // 返回值交出去，不只是写进日志：调用方要拿它决定「按了截图之后到底要不要说已保存」。
        if (arguments.Length >= 3 && arguments[0] == "script-message-to" && arguments[1] == MpvAnalysis.ScriptName)
        {
            var generation = ReadNativeText("user-data/momoka-analysis-generation");
            if (generation is null) return false;
            return LibMpvBackend.Run(context, [.. arguments, generation]);
        }
        return _eachFrameScreenshot.Execute(arguments, command => LibMpvBackend.Run(context, command));
    }

    private bool BlockDanmakuCadence()
    {
        return SetDanmakuCadenceFlag(MpvDanmaku.CadenceBlockedProperty, true);
    }

    private bool ChangeVideoSync(Func<bool> change)
    {
        var previouslyBlocked = MpvAnalysis.IsTrue(ReadNativeText(MpvDanmaku.CadenceBlockedProperty));
        // Lua retains its restore owner while pending, even if clear or a property
        // notification is dispatched between these synchronous native calls.
        if (!SetDanmakuCadenceFlag(MpvDanmaku.CadencePendingProperty, true)) return false;
        var succeeded = false;
        try
        {
            if (!BlockDanmakuCadence()) return false;
            succeeded = change();
            return succeeded;
        }
        finally
        {
            // Only return the marker we borrowed; never write an old video-sync value
            // over a later choice. The file/native gate excludes another host writer.
            if (!succeeded) SetDanmakuCadenceFlag(MpvDanmaku.CadenceBlockedProperty, previouslyBlocked);
            SetDanmakuCadenceFlag(MpvDanmaku.CadencePendingProperty, false);
        }
    }

    private bool SetDanmakuCadenceFlag(string name, bool value)
    {
        var error = LibMpvNative.mpv_set_property_string(context, name, value ? "yes" : "no");
        if (error >= 0) return true;
        Log.Warn(Category, $"接管 mpv 视频同步失败：{LibMpvBackend.Describe(error)}");
        return false;
    }
}

/// <summary>
/// Synchronous lifetime boundary shared by native calls, composition handoff and teardown.
/// No disposable semaphore: queued workers may arrive after teardown and must safely do nothing.
/// Kept separate from native calls so these ordering rules can be tested without loading mpv.
/// <para>
/// <b>The lock means 「inside mpv」, so only code that touches the context may take it.</b> A native call
/// holds it for as long as mpv takes to answer, and mpv answers slowly exactly when the machine is busy —
/// the first frame of a shader chain on a GPU that cannot keep up is one reconfig of tens of seconds
/// (2026-10-27: 23.7 s, 2560×1440, ArtCNN on D3D11). Anything that only reads this class's own flags
/// must therefore <b>not</b> queue behind it: <see cref="Generation"/>, <see cref="IsDestroyed"/> and
/// <see cref="NextGeneration"/> are lock-free on purpose, which is what keeps a stuck renderer from
/// turning a switch-episode or a 「can I reuse this handle」 question into a frozen window.
/// </para>
/// </summary>
internal sealed class LibMpvLifetimeGate
{
    private readonly Lock _sync = new();
    private bool _compositionStopped;
    private bool _destroyed;
    private long _generation;

    /// <summary>Lock-free on purpose — see the class remarks. Written under the lock, read anywhere.</summary>
    internal long Generation => Volatile.Read(ref _generation);

    internal void NextGeneration() => Interlocked.Increment(ref _generation);

    internal T? RunFor<T>(long generation, Func<T> work)
    {
        lock (_sync) return _destroyed || generation != _generation ? default : work();
    }

    /// <summary>实例是否已销毁 —— 换片快路的入口据此拒绝一个已经不存在的上下文。锁外读，见类注释。</summary>
    internal bool IsDestroyed => Volatile.Read(ref _destroyed);

    internal T? Run<T>(Func<T> work, bool composition = false)
    {
        lock (_sync)
        {
            return _destroyed || (composition && _compositionStopped) ? default : work();
        }
    }

    internal void StopComposition(Action detach)
    {
        lock (_sync)
        {
            if (_compositionStopped || _destroyed) return;
            _compositionStopped = true;
            detach();
        }
    }

    internal void Destroy(Action destroy)
    {
        lock (_sync)
        {
            if (_destroyed) return;
            _destroyed = true;
            _compositionStopped = true;
            destroy();
        }
    }
}
