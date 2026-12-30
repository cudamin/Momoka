using System.Diagnostics;
using System.Runtime.InteropServices;
using Momoka.Configuration;
using Momoka.Diagnostics;
using Momoka.Mpv;
using Momoka.Playback;
using Momoka.Shell.Interop;
using Momoka.Shell.ViewModels;
using static Momoka.Infrastructure.StartupArgs;

namespace Momoka.Shell;

/// <summary>Tests the real standalone native window/uosc lifecycle using only local media fixtures.</summary>
internal static class StandalonePlaybackProbe
{
    internal static int ExitCode { get; private set; } = 1;
    private const int WmClose = 0x0010;
    private const uint SmtoAbortIfHung = 0x0002;
    private const string RedFixtureHash = "BFF2E52BB5A21C3C055B234C8EC2BFC0883C40F12F4C36EAEC8F115295078B94";
    private const string CyanFixtureHash = "14E64ADB6F501BEA147B0C50099851495793E44D2675CDD25FBA194A8313AA49";

    internal static bool IsRequested(string[] args) => args.Any(argument =>
        argument.TrimStart('-', '/').Split('=', 2)[0]
            .Equals("probe-standalone-playback", StringComparison.OrdinalIgnoreCase));

    internal static (string FirstFile, string SecondFile) ValidateFixtures(string[] args)
    {
        var files = ValidateStandalonePlaybackProbe(args);
        var first = ValidateFixture(files.FirstFile, "standalone-red.mp4", RedFixtureHash);
        var second = ValidateFixture(files.SecondFile, "standalone-cyan.mp4", CyanFixtureHash);
        return (first, second);
    }

    private static string ValidateFixture(string candidate, string expectedName, string expectedHash)
    {
        var path = CompositionPlaybackProbe.LocalFile(candidate).LocalPath;
        if (!string.Equals(Path.GetFileName(path), expectedName, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"探针只接受随项目提供的 {expectedName} 测试素材");
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));
        if (!hash.Equals(expectedHash, StringComparison.Ordinal))
            throw new InvalidDataException($"{expectedName} 素材校验失败");
        return path;
    }

    internal static async Task RunAsync(StartupOptions options)
    {
        ExitCode = 1;
        var passed = false;
        StreamWriter? report = null;
        var previewFailures = new List<string>();
        LibMpvHandle? handle = null;
        var ownedWindows = new HashSet<IntPtr>();
        var tag = "Momoka-Standalone-" + Guid.NewGuid().ToString("N");
        try
        {
            var first = ValidateFixture(options.ProbeStandaloneFile!, "standalone-red.mp4", RedFixtureHash);
            var second = ValidateFixture(options.ProbeStandaloneNextFile!, "standalone-cyan.mp4", CyanFixtureHash);
            Directory.CreateDirectory(options.Paths.LogDirectory);
            report = new StreamWriter(Path.Combine(options.Paths.LogDirectory, "standalone-playback-probe.txt")) { AutoFlush = true };
            Write($"独占本地探针 PID={Environment.ProcessId}；素材：{Path.GetFileName(first)}、{Path.GetFileName(second)}。");
            Write("无 ShellServices、EmbySession、设置读取或服务器上报；窗口只按本轮唯一标题和当前 PID 识别。");

            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(75));
            var token = deadline.Token;
            var settings = new AppSettings();
            settings.Mpv.Backend = MpvBackendKind.BuiltInLibMpv;
            settings.Mpv.Pipeline = VideoPipelineKind.Standalone;
            settings.Mpv.SvpEnabled = false;
            settings.Mpv.CustomConfigEnabled = false;
            settings.Video.GpuApi = "d3d11";
            settings.Playback.ReportProgressToServer = false;
            settings.Playback.ResumeFromSavedPosition = false;
            // 独占实屏采样持续数秒。只置顶本轮匿名视频窗，仍逐点检查遮挡，不改用户设置。
            settings.Playback.PinWindowTopmost = true;
            var playerOptions = MpvBaseline.Build(
                    MpvBaseline.ScreenshotOptions.From(settings.Mpv),
                    screenshotDirectory: options.Paths.ScreenshotDirectory)
                .Concat(MpvOutputOptions.Build(settings.Video, settings.Audio, settings.Playback, gpuNext: true))
                .Append(new KeyValuePair<string, string>("mute", "yes"))
                .Append(new KeyValuePair<string, string>("loop-file", "inf"))
                .Append(new KeyValuePair<string, string>("access-references", "no"))
                .Append(new KeyValuePair<string, string>("load-unsafe-playlists", "no"))
                .Append(new KeyValuePair<string, string>("ao", "null"))
                .Append(new KeyValuePair<string, string>("title", tag))
                .Append(new KeyValuePair<string, string>("demuxer-lavf-o", "protocol_whitelist=file"))
                .ToArray();
            var backend = new LibMpvBackend(settings.Mpv, settings.Playback, () => null);
            var firstRequest = Request(first, tag, playerOptions);
            var nextRequest = Request(second, tag, playerOptions);

            var existing = VisibleOwnedWindows();
            handle = await backend.StartAsync(firstRequest, token) as LibMpvHandle
                ?? throw new InvalidOperationException("未建立正式内置 libmpv 会话");
            Require(handle.PictureInHostWindow == false, "画面没有进入 WinUI 宿主窗");
            await UntilAsync(() => handle.VideoWindowUiReady, token, "uosc 已发送真实就绪握手");
            await UntilAsync(() => handle.Status.Loaded, token, "首个文件进入 loaded");
            var window = await FindWindowAsync(existing, tag, token);
            ownedWindows.Add(window);
            Write($"原生窗口识别：{DescribeWindow(window)}");
            await RequirePlaybackAdvanceAsync(handle, token);
            await HdrPlaybackProbe.CheckAsync(handle, window, integrated: false, token, Write);
            RequireSampleWindow(window);
            await RequireRenderedColorAsync(window, "首次起播", red: true, token);
            if (!Native.GetClientRect(window, out var motionClient))
                throw new InvalidOperationException("独占弹幕运动探针无法读取视频客户区");
            await DanmakuMotionProbe.RunAsync(handle, window,
                new DanmakuMotionProbe.Rectangle(0, 0, motionClient.Width, motionClient.Height),
                options.Paths.LogDirectory, "standalone",
                area => CompositionPlaybackProbe.BrightPixels(window,
                    new Windows.Foundation.Rect(area.X, area.Y, area.Width, area.Height)), Write, token);

            var generation = handle.FileGeneration;
            Require(handle.CanSwapTo(nextRequest), "正式 libmpv 接受第二份配置相同的换片请求");
            var firstExit = handle.WaitForExitAsync(CancellationToken.None);
            // 使用控制条的正式绑定。换片后只等脚本自行清屏，不发送关闭统计的命令。
            var stats = new System.Collections.Concurrent.ConcurrentQueue<string>();
            void StatsChanged(string key, string value)
            {
                if (key == MpvStats.Visible) stats.Enqueue(value);
            }
            handle.HostMessageReceived += StatsChanged;
            try
            {
                Require(await handle.CommandAsync(["script-message-to", "uosc", "set-min-visibility", "1", "timeline,controls,speed"], token),
                    "统计检查已展开独占控制条");
                Require(await handle.CommandAsync(["script-binding", MpvStats.CycleBinding], token), "已请求打开播放统计");
                await UntilAsync(() => !stats.IsEmpty, token, "收到统计显示回执");
                await Task.Delay(400, token);
                RequireSampleWindow(window);
                await CompositionPlaybackProbe.SaveScreenAsync(window, Path.Combine(options.Paths.LogDirectory, "standalone-stats-open-screen.png"));
                Require(stats.SequenceEqual(["yes"]), "换源前统计保持开启");
                handle.HandOver();
                Require(await handle.SwapToAsync(nextRequest, token), "正式 libmpv 接受原生 loadfile replace 换片");
                await UntilFilenameAsync(handle, Path.GetFileName(second), generation, token);
                await UntilAsync(() => stats.Count >= 2, token, "收到换源后的统计回执");
            }
            finally { handle.HostMessageReceived -= StatsChanged; }
            Require(stats.SequenceEqual(["yes", "no"]), "同窗换源自动关闭统计");
            Require((await firstExit.WaitAsync(token)).Reason == PlaybackEndReason.Stopped,
                "原文件生命周期在交接时结束");
            Require(handle.VideoWindowUiReady, "同窗换片后 uosc 仍就绪");
            Require(IsVisibleOwnedWindow(window), "同窗换片保留原播放器窗口");
            await RequirePlaybackAdvanceAsync(handle, token);
            RequireSampleWindow(window);
            await RequireRenderedColorAsync(window, "同窗换片", red: false, token);
            await CompositionPlaybackProbe.SaveScreenAsync(window, Path.Combine(options.Paths.LogDirectory, "standalone-stats-swapped-screen.png"));
            // 样片只有四秒，暂停后在当前播放会话临时写入章节，不改动固定哈希素材。
            await handle.SetPropertyAsync("pause", true, token);
            await handle.SetPropertyAsync("speed", 1.5, token);
            Require(await handle.CommandAsync(["script-message-to", "uosc", "set-min-visibility", "1", "timeline,controls,speed"], token),
                "已请求展开独占控制条");
            await UntilAsync(() => handle.Status.Paused && Math.Abs(handle.Status.Speed - 1.5) < 0.001, token, "青色样片已暂停");
            Require((handle.Status.Chapters?.Count ?? 0) == 0, "青色样片原本无章");
            // 与更新章节后一样等临时倍速提示淡出。初次跳亮可能来自 OSD，不能拿它当稳定的按钮帧。
            var displayWatch = Stopwatch.StartNew();
            await CheckPlayerDisplayAsync(handle, window, token);
            var displayRemainder = TimeSpan.FromMilliseconds(2600) - displayWatch.Elapsed;
            if (displayRemainder > TimeSpan.Zero) await Task.Delay(displayRemainder, token);
            await CheckSkipPreviewAsync(handle, window, "none", token);
            const string chapters = """[{"time":0,"title":"A"},{"time":1.5,"title":"B"},{"time":3,"title":"C"}]""";
            Require(await handle.CommandAsync(["script-message-to", MpvAnalysis.ScriptName, "chapters", chapters], token),
                "已发出本地章节更新");
            await UntilAsync(() => handle.Status.Chapters?.Count == 3 && Math.Abs(handle.Status.Speed - 1.5) < 0.001,
                token, "独占窗口已载入三章，倍速为 1.5×");
            await Task.Delay(2600, token); // 等待「章节已更新」的临时提示淡出。
            RequireSampleWindow(window);
            await CompositionPlaybackProbe.SaveScreenAsync(window, Path.Combine(options.Paths.LogDirectory, "standalone-speed-screen.png"));
            await CheckSkipAsync(handle, window, token);
            await CheckSkipPreviewAsync(handle, window, "short", token);
            const string longChapter = """[{"time":0,"title":"第三章 微风吹过的地方 一起去散步 好邻居们遇见了山林的守望者"}]""";
            Require(await handle.CommandAsync(["script-message-to", MpvAnalysis.ScriptName, "chapters", longChapter], token),
                "已发出匿名长章节更新");
            await UntilAsync(() => handle.Status.Chapters is { Count: 1 } current && current[0].Title?.StartsWith("第三章", StringComparison.Ordinal) == true,
                token, "独占播放器已载入匿名长章");
            await Task.Delay(2600, token); // 和短章同样等临时消息消退，不把它计作预览。
            await CheckSkipPreviewAsync(handle, window, "long", token);
            await CheckBitrateAsync(handle, window, token);
            await CloseWindowAsync(handle, window, token);
            await handle.DisposeAsync();
            await handle.NativeShutdownCompletion.WaitAsync(TimeSpan.FromSeconds(8), token);
            await UntilAsync(() => !IsVisibleOwnedWindow(window), token,
                "原生销毁完成后窗口句柄消失");
            handle = null;
            ownedWindows.Remove(window);
            Write("通过：窗口关闭后后台原生资源回收任务也已完成。");

            existing = VisibleOwnedWindows();
            var restartTag = tag + "-restart";
            var restartOptions = playerOptions.Select(option => option.Key == "title"
                ? new KeyValuePair<string, string>(option.Key, restartTag) : option)
                .Append(new KeyValuePair<string, string>("gpu-api", "vulkan")).ToArray();
            handle = await backend.StartAsync(Request(first, restartTag, restartOptions), token) as LibMpvHandle
                ?? throw new InvalidOperationException("原生实例销毁后未能重新创建播放器");
            Require(handle.PictureInHostWindow == false, "重启后仍使用独占管线");
            await UntilAsync(() => handle.VideoWindowUiReady, token, "重启后 uosc 再次握手");
            await UntilAsync(() => handle.Status.Loaded, token, "重启后本地文件重新进入 loaded");
            var restartedWindow = await FindWindowAsync(existing, restartTag, token);
            ownedWindows.Add(restartedWindow);
            Write($"重启原生窗口识别：{DescribeWindow(restartedWindow)}");
            await RequirePlaybackAdvanceAsync(handle, token);
            await HdrPlaybackProbe.CheckAsync(handle, restartedWindow, integrated: false, token, Write, "winvk");
            RequireSampleWindow(restartedWindow);
            await RequireRenderedColorAsync(restartedWindow, "销毁后再次起播", red: true, token);
            await CloseWindowAsync(handle, restartedWindow, token);
            await handle.DisposeAsync();
            await handle.NativeShutdownCompletion.WaitAsync(TimeSpan.FromSeconds(8), token);
            await UntilAsync(() => !IsVisibleOwnedWindow(restartedWindow), token,
                "重启实例销毁完成后窗口句柄消失");
            handle = null;
            ownedWindows.Remove(restartedWindow);
            Write("结果：关闭窗口、原生销毁任务完成、重启和再起播均通过；真实屏幕色彩有变化。");
            Require(previewFailures.Count == 0, previewFailures.Count == 0
                ? "独占三场预览的亮字增量、移出和撤回均通过"
                : $"独占预览共 {previewFailures.Count} 处异常：{string.Join("；", previewFailures)}");
            passed = true;
            Write("范围不包括真实鼠标菜单操作、播放页集成、外置 mpv 或 Emby 上报。");
        }
        catch (Exception error)
        {
            passed = false;
            Write($"失败：{error.GetType().Name}：{error.Message}");
            Log.Error("独占播放本地探针", "验证失败", error);
        }
        finally
        {
            try
            {
                if (handle is not null)
                {
                    try
                    {
                        var window = FindOwnedWindowByProcessTag();
                        if (window != IntPtr.Zero) SendClose(window);
                    }
                    catch (Exception error)
                    {
                        passed = false;
                        Log.Error("独占播放本地探针", "未能安全关闭播放器窗口", error);
                    }
                    try { await handle.StopAsync().WaitAsync(TimeSpan.FromSeconds(4)); }
                    catch (Exception error)
                    {
                        passed = false;
                        Log.Error("独占播放本地探针", "播放器停止请求失败", error);
                    }
                    try { await handle.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)); }
                    catch (Exception error)
                    {
                        passed = false;
                        Log.Error("独占播放本地探针", "播放器释放请求失败", error);
                    }
                    try { await handle.NativeShutdownCompletion.WaitAsync(TimeSpan.FromSeconds(8)); }
                    catch (Exception error)
                    {
                        passed = false;
                        Log.Error("独占播放本地探针", "原生资源回收任务未能完成", error);
                    }
                }
                var watch = Stopwatch.StartNew();
                while (ownedWindows.Any(IsVisibleOwnedWindow) && watch.Elapsed < TimeSpan.FromSeconds(4))
                    await Task.Delay(100);
                if (ownedWindows.Any(IsVisibleOwnedWindow)) passed = false;
                Write(passed ? "收尾：所有本轮播放器窗口已消失。" : "收尾：探针失败或有窗口未退出。");
            }
            catch (Exception error)
            {
                passed = false;
                Log.Error("独占播放本地探针", "播放器收尾失败", error);
            }
            finally
            {
                try { report?.Dispose(); }
                catch (Exception error)
                {
                    passed = false;
                    Log.Error("独占播放本地探针", "验证报告写入失败", error);
                }
                ExitCode = passed ? 0 : 1;
                try { Application.Current.Exit(); }
                catch (Exception error) { Log.Error("独占播放本地探针", "应用退出请求失败", error); }
            }
        }

        void Write(string message)
        {
            try { report?.WriteLine($"{DateTimeOffset.Now:O} {message}"); }
            catch (Exception error)
            {
                passed = false;
                Log.Error("独占播放本地探针", "验证报告写入失败", error);
            }
            Log.Info("独占播放本地探针", message);
        }
        async Task CheckBitrateAsync(LibMpvHandle player, IntPtr window, CancellationToken token)
        {
            var messages = new System.Collections.Concurrent.ConcurrentQueue<(string Key, string Value)>();
            void Capture(string key, string value)
            {
                if (key is VideoWindowContract.Bitrates or VideoWindowContract.BitrateIndex) messages.Enqueue((key, value));
            }
            BitrateRow[] rows = [new(Localization.UiText.Translate("原画直放"), true, null),
                .. Momoka.Media.VideoQuality.ForSource(1080, 1920, 8_000_000).Select(q => new BitrateRow(q.Label, false, q))];
            var snapshot = new VideoMenuSnapshot<BitrateRow>(rows);
            player.HostMessageReceived += Capture;
            try
            {
                await SendAsync("script-message-to", "uosc", "set-min-visibility", "1", "timeline,controls,speed");
                await SendAsync("script-binding", "uosc/momoka-ui-bitrates");
                await SaveAsync("hidden");
                Require(messages.IsEmpty, "独占本地播放没有码率入口请求");
                await SendAsync("script-message", VideoWindowContract.BitrateAvailable, "yes");
                await SaveAsync("visible");
                await SendAsync("script-binding", "uosc/momoka-ui-bitrates");
                await UntilAsync(() => !messages.IsEmpty, token, "独占码率按钮绑定发出打开请求");
                Require(messages.TryDequeue(out var open) && open == (VideoWindowContract.Bitrates, "open"), "独占码率请求格式正确");
                await SendAsync("script-message", "open-menu", PlayerViewModel.BitrateMenuJson(rows, snapshot));
                await SaveAsync("menu");
                await SendAsync("script-binding", "uosc/menu-end");
                await SendAsync("script-binding", "uosc/menu-activate");
                await UntilAsync(() => !messages.IsEmpty, token, "独占码率菜单返回选中项");
                Require(messages.TryDequeue(out var result) && result.Key == VideoWindowContract.BitrateIndex
                    && snapshot.TryResolve(result.Value, out var selected) && selected == rows[^1], "独占码率菜单末档选择匹配原快照");
                await SendAsync("script-message", VideoWindowContract.BitrateAvailable, "no");
                await SendAsync("script-binding", "uosc/momoka-ui-bitrates");
                await SaveAsync("revoked");
                Require(messages.IsEmpty, "独占撤权后隐藏且不再打开码率菜单");
            }
            finally { player.HostMessageReceived -= Capture; }

            async Task SendAsync(params string[] args)
            {
                if (!await player.CommandAsync(args, token)) throw new InvalidOperationException("独占码率探针命令被拒绝");
            }

            async Task SaveAsync(string state)
            {
                await Task.Delay(420, token);
                RequireSampleWindow(window);
                await CompositionPlaybackProbe.SaveScreenAsync(window,
                    Path.Combine(options.Paths.LogDirectory, $"standalone-bitrate-{state}-screen.png"));
            }
        }

        async Task CheckPlayerDisplayAsync(LibMpvHandle player, IntPtr window, CancellationToken token)
        {
            using var trace = new StreamWriter(Path.Combine(options.Paths.LogDirectory, "standalone-player-display.txt")) { AutoFlush = true };
            var watch = Stopwatch.StartNew();
            const string subline = "3.2 GB · 1920×1080 · H.264 · AAC";
            const string fileGroup = "Anonymous";
            var previousTitle = await player.GetTextAsync("title", token)
                ?? throw new InvalidOperationException("独占文件信息探针无法保存原窗口标题");
            RequireSampleWindow(window);
            if (!Native.GetClientRect(window, out var client))
                throw new InvalidOperationException("独占文件信息探针无法读取客户区");
            var scaleText = await player.GetTextAsync("display-hidpi-scale", token);
            if (!double.TryParse(scaleText, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var scale)
                || !double.IsFinite(scale) || scale <= 0)
                throw new InvalidOperationException("独占文件信息探针无法核实 uosc DPI 比例");
            if (await player.GetTextAsync("fullscreen", token) == "yes"
                || await player.GetTextAsync("window-maximized", token) == "yes") scale *= 1.3;
            var row = (int)Math.Round(40 * scale);
            var topHeight = (int)Math.Floor(34 * scale);
            var lowerHeight = (int)Math.Ceiling(32 * scale);
            if (row <= 0 || client.Width <= 0 || row + lowerHeight > client.Height)
                throw new InvalidOperationException("独占文件信息探针的采样区超出客户区");
            // 上行仅采标题字面，避开始于约36 DIP的副行；短片名保证组名出现不会裁掉标题亮字。
            var top = new Windows.Foundation.Rect(0, 0, client.Width, topHeight);
            var lower = new Windows.Foundation.Rect(0, row, client.Width, lowerHeight);
            Trace($"窗口 {DescribeWindow(window)}；客户区={client.Width}×{client.Height} scale={scale:0.###} top=0..{topHeight} lower={row}..{row + lowerHeight}");
            Trace("正式脚本消息与实际屏幕采样；本地素材没有网络速率，不覆盖真实菜单、鼠标、网速读数或网速开关可见差异。");
            try
            {
                await player.SetPropertyAsync("title", "Momoka-Standalone-Display", token);
                await SendAsync("script-message-to", "uosc", "set-min-visibility", "1", "top_bar");
                await SendAsync("script-message", VideoWindowContract.Subline, subline, fileGroup);
                await SendAsync("script-message", VideoWindowContract.PlayerDisplay, "no", "yes", "yes");
                var baseline = await FrameAsync("hidden-baseline", null);
                await SendAsync("script-message", VideoWindowContract.PlayerDisplay, "yes", "yes", "yes");
                var movie = await FrameAsync("movie", "standalone-player-display-movie-screen.png");
                await SendAsync("script-message", VideoWindowContract.PlayerDisplay, "yes", "yes", "no");
                await SendAsync("script-message", VideoWindowContract.Subline, subline + " · " + fileGroup);
                var episode = await FrameAsync("episode", "standalone-player-display-episode-screen.png");
                await SendAsync("script-message", VideoWindowContract.PlayerDisplay, "no", "yes", "no");
                var hidden = await FrameAsync("file-hidden", "standalone-player-display-file-hidden-screen.png");
                Check(movie.Lower >= Math.Max(baseline.Lower, hidden.Lower) + 24, "电影文件信息副行比隐藏状态至少增加24个亮像素");
                Check(episode.Lower >= Math.Max(baseline.Lower, hidden.Lower) + 24, "剧集文件信息副行比隐藏状态至少增加24个亮像素");
                Check(Math.Abs(hidden.Lower - baseline.Lower) <= 6, "关闭文件信息后副行恢复隐藏基准（误差至多6个亮像素）");
                Check(movie.Top >= Math.Max(baseline.Top, Math.Max(episode.Top, hidden.Top)) + 24, "电影独立组名块比隐藏及剧集状态至少增加24个亮像素");
                Check(Math.Abs(episode.Top - baseline.Top) <= 6 && Math.Abs(hidden.Top - baseline.Top) <= 6, "剧集和关闭文件信息时上行没有残留组名（误差至多6个亮像素）");
                Check(baseline.Top > 0 && movie.Top > 0 && episode.Top > 0 && hidden.Top > 0, "三种状态与负对照均保留标题栏亮字");
                Trace("电影独立组名块与下方文件信息的可读性、裁切与按钮避让由本轮实屏审阅；亮像素断言不代替文字语义或精确几何验收。");
            }
            catch (Exception error)
            {
                Trace($"失败：{error.GetType().Name}：{error.Message}");
                throw;
            }
            finally
            {
                await player.SetPropertyAsync("title", previousTitle, token);
                await SendAsync("script-message", VideoWindowContract.Subline, "");
                await SendAsync("script-message", VideoWindowContract.PlayerDisplay, "yes", "yes", "no");
                await SendAsync("script-message-to", "uosc", "set-min-visibility", "0", "top_bar");
                await Task.Delay(220, token);
                Trace($"恢复：清空匿名文件信息，恢复默认显示偏好与标题栏显隐；耗时={watch.ElapsedMilliseconds}ms，复用原2600ms倍速提示等待预算。");
            }

            async Task SendAsync(params string[] args)
            {
                var accepted = await player.CommandAsync(args, token);
                Trace($"command accepted={accepted} {string.Join(" | ", args)}");
                if (!accepted) throw new InvalidOperationException("独占文件信息探针命令被拒绝");
            }
            async Task<(int Top, int Lower)> FrameAsync(string phase, string? screenshot)
            {
                await Task.Delay(220, token);
                RequireSampleWindow(window);
                var ink = (Top: CompositionPlaybackProbe.BrightPixels(window, top), Lower: CompositionPlaybackProbe.BrightPixels(window, lower));
                if (screenshot is not null)
                    await CompositionPlaybackProbe.SaveScreenAsync(window, Path.Combine(options.Paths.LogDirectory, screenshot));
                Trace($"frame={phase} topBright={ink.Top} lowerBright={ink.Lower} screenshot={screenshot ?? "none"} elapsed={watch.ElapsedMilliseconds}ms");
                return ink;
            }
            void Check(bool matched, string reason)
            {
                Trace($"{(matched ? "通过" : "失败")}：{reason}");
                Require(matched, reason);
            }
            void Trace(string message) => trace.WriteLine($"{DateTimeOffset.Now:O} {message}");
        }
        async Task CheckSkipAsync(LibMpvHandle player, IntPtr window, CancellationToken token)
        {
            // 青色样片固定暂停，控制条保持展开。走生产脚本消息，用同一窗口撤回后的画面做负对照。
            // 两段固定样片都没有音轨，音量区的逐像素缩放和点击另由 uosc 交互测试覆盖。
            RequireSampleWindow(window);
            if (!Native.GetClientRect(window, out var client) || client.Width <= 0 || client.Height <= 0)
                throw new InvalidOperationException("无法取得独占跳过提示的客户区");
            var left = client.Width / 3;
            var top = client.Height / 4;
            var sample = new Windows.Foundation.Rect(left, top, client.Width - left, client.Height - top);
            int Ink() => CompositionPlaybackProbe.BrightPixels(window, sample);
            var before = Ink();
            foreach (var (caption, key) in new[] { ("跳过片头", "opening"), ("跳过片尾", "ending") })
            {
                Require(await player.CommandAsync(["script-message", VideoWindowContract.SkipOffer, caption], token),
                    $"已发送独占{caption}提示");
                await UntilAsync(() => Ink() >= before + 24, token, $"独占{caption}在固定画面增加可见亮字");
                RequireSampleWindow(window);
                var shown = Ink();
                await CompositionPlaybackProbe.SaveScreenAsync(window,
                    Path.Combine(options.Paths.LogDirectory, $"standalone-skip-{key}-screen.png"));
                Require(await player.CommandAsync(["script-message", VideoWindowContract.SkipOffer, ""], token),
                    $"已撤回独占{caption}提示");
                await UntilAsync(() => Math.Abs(Ink() - before) <= 6, token, $"独占{caption}撤回后亮像素回到初始范围");
                var restored = Ink();
                Require(shown >= before + 24 && Math.Abs(restored - before) <= 6,
                    $"独占{caption} {client.Width}×{client.Height} 亮像素 {before} → {shown} → {restored}");
            }
            RequireSampleWindow(window);
            await CompositionPlaybackProbe.SaveScreenAsync(window,
                Path.Combine(options.Paths.LogDirectory, "standalone-skip-cleared-screen.png"));
        }

        async Task CheckSkipPreviewAsync(LibMpvHandle player, IntPtr window, string scene, CancellationToken token)
        {
            // 只移动本次 libmpv 会话中的虚拟指针，不向操作系统发送输入。正式包未启用 thumbfast。
            RequireSampleWindow(window);
            if (!Native.GetClientRect(window, out var client) || client.Width <= 0 || client.Height <= 0)
                throw new InvalidOperationException("无法取得独占预览的客户区");
            var scale = Native.GetDpiForWindow(window) / 96d;
            var x = (client.Width - (int)Math.Round(58 * scale)).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var y = (client.Height - (int)Math.Round(15 * scale)).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var top = Math.Max(0, client.Height - (int)Math.Round(165 * scale));
            var bottom = client.Height - (int)Math.Round(34 * scale);
            var area = new Windows.Foundation.Rect(0, top, client.Width, bottom - top);
            int Ink() => CompositionPlaybackProbe.BrightPixels(window, area);
            async Task SendAsync(params string[] args)
            {
                if (!await player.CommandAsync(args, token))
                    throw new InvalidOperationException($"独占预览 {scene} 拒绝 {args[0]}");
            }

            await SendAsync("keypress", "MOUSE_LEAVE");
            await Task.Delay(400, token);
            var empty = await FrameAsync("empty");
            await SendAsync("script-message", VideoWindowContract.SkipOffer, "跳过片尾");
            await WaitForInkAsync(value => value >= empty + 24, "片尾按钮可见");
            var buttonOnly = await FrameAsync("button");
            CheckInk(buttonOnly >= empty + 24, $"片尾按钮稳定帧 {empty} → {buttonOnly}");
            await SendAsync("keypress", "MOUSE_ENTER");
            await SendAsync("mouse", x, y);
            await Task.Delay(350, token);
            Require(await player.GetTextAsync("mouse-pos/hover", token) == "yes"
                && await player.GetTextAsync("mouse-pos/x", token) == x && await player.GetTextAsync("mouse-pos/y", token) == y
                && player.Status.Paused, $"独占预览 {scene} 内部指针已在时间轴 {x},{y}，播放仍暂停");
            var both = await FrameAsync("preview");
            // 悬停时间轴时 uosc 会收起底排按钮与倍速尺；扣除片尾按钮净增量后再核对预览亮字。
            CheckInk(ProbeCaptureGuard.PreviewInkVisible(empty, buttonOnly, both),
                $"时间轴上方亮像素 {empty} → {buttonOnly} → {both}（片尾按钮 {buttonOnly - empty}）");
            await SendAsync("keypress", "MOUSE_LEAVE");
            await WaitForInkAsync(value => Math.Abs(value - buttonOnly) <= 6, "移出后恢复片尾按钮");
            var left = await FrameAsync("left");
            CheckInk(Math.Abs(left - buttonOnly) <= 6, $"移出后稳定帧 {buttonOnly} → {left}");
            await SendAsync("script-message", VideoWindowContract.SkipOffer, "");
            await WaitForInkAsync(value => Math.Abs(value - empty) <= 6, "撤回后无残影");
            var cleared = await FrameAsync("cleared");
            CheckInk(Math.Abs(cleared - empty) <= 6, $"撤回后稳定帧 {empty} → {cleared}");

            // 先留实屏再判定。仅把像素断言合并到重启后报告，窗口、指针、命令和取消仍立即阻断。
            async Task<int> FrameAsync(string phase)
            {
                RequireSampleWindow(window);
                var first = Ink();
                await Task.Delay(100, token);
                var second = Ink();
                await Task.Delay(100, token);
                var last = Ink();
                RequireSampleWindow(window);
                await CompositionPlaybackProbe.SaveScreenAsync(window,
                    Path.Combine(options.Paths.LogDirectory, $"standalone-skip-{phase}-{scene}-screen.png"));
                Write($"独占预览 {scene} {phase} 亮像素 {first} → {second} → {last}");
                CheckInk(Math.Abs(last - second) <= 6, $"{phase} 连续两帧不稳定 {second} → {last}");
                return last;
            }

            async Task WaitForInkAsync(Func<int, bool> matches, string reason)
            {
                var timer = Stopwatch.StartNew();
                while (!matches(Ink()))
                {
                    token.ThrowIfCancellationRequested();
                    if (timer.Elapsed > TimeSpan.FromSeconds(12))
                    {
                        CheckInk(false, reason);
                        return;
                    }
                    await Task.Delay(80, token);
                }
                CheckInk(true, reason);
            }

            void CheckInk(bool matched, string reason)
            {
                var detail = $"独占预览 {scene} {reason}";
                Write($"{(matched ? "通过" : "失败")}：{detail}");
                if (!matched) previewFailures.Add(detail);
            }
        }

        void RequireSampleWindow(IntPtr window)
        {
            const uint monitorInfoPrimary = 1;
            var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
            var monitor = Native.MonitorFromWindow(window, Native.MonitorDefaultToNearest);
            Require(Native.GetMonitorInfo(monitor, ref info) && (info.Flags & monitorInfoPrimary) != 0,
                "独占采样窗口位于主屏（IsPrimary）");
            Require((Native.GetWindowLongPtr(window, Native.GwlExStyle).ToInt64() & Native.WsExTopMost) != 0,
                "独占采样窗口已置顶");
        }

        void Require(bool value, string description)
        {
            Write($"{(value ? "通过" : "失败")}：{description}");
            if (!value) throw new InvalidOperationException(description);
        }
    }

    private static PlaybackRequest Request(string path, string title, IReadOnlyList<KeyValuePair<string, string>> options) => new()
    {
        MediaUrl = new Uri(path, UriKind.Absolute),
        Title = title,
        SubtitlesDisabled = true,
        PlayerOptions = options
    };

    private static async Task CloseWindowAsync(LibMpvHandle handle, IntPtr window, CancellationToken token)
    {
        if (!IsVisibleOwnedWindow(window)) throw new InvalidOperationException("目标播放器窗失效或不属于本进程");
        SendClose(window);
        var exit = await handle.WaitForExitAsync(token);
        if (exit.Reason != PlaybackEndReason.UserQuit)
            throw new InvalidOperationException($"WM_CLOSE 应产生 UserQuit，实际为 {exit.Reason}");
    }

    private static void SendClose(IntPtr window)
    {
        if (!IsVisibleOwnedWindow(window)) return;
        var sent = Native.SendMessageTimeout(window, WmClose, IntPtr.Zero, IntPtr.Zero, SmtoAbortIfHung, 1000, out var result);
        if (sent == IntPtr.Zero)
            throw new TimeoutException("原生播放器未在一秒内接受 WM_CLOSE");
        WriteEvidence($"WM_CLOSE 已分发，目标窗口返回值=0x{result:X}");
    }

    private static async Task RequireRenderedColorAsync(IntPtr window, string stage, bool red, CancellationToken token)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(7))
        {
            await Task.Delay(120, token);
            var current = ReadCenterColor(window);
            var redChannel = current & 0xFF;
            var greenChannel = (current >> 8) & 0xFF;
            var blueChannel = (current >> 16) & 0xFF;
            var matches = red
                ? redChannel > 175 && greenChannel < 105 && blueChannel < 105
                : redChannel < 105 && greenChannel > 145 && blueChannel > 145;
            if (matches)
            {
                WriteEvidence($"通过：{stage}实际屏幕中央 RGB #{current:X6}；色块与素材预期一致。");
                return;
            }
        }
        throw new TimeoutException($"{stage}的实际屏幕中央色块未匹配素材内容");
    }

    private static async Task RequirePlaybackAdvanceAsync(LibMpvHandle handle, CancellationToken token)
    {
        var watch = Stopwatch.StartNew();
        double start = double.NaN;
        while (watch.Elapsed < TimeSpan.FromSeconds(8))
        {
            token.ThrowIfCancellationRequested();
            var ready = await handle.GetPositionAsync(token);
            if (ready is { } position && double.IsFinite(position) && position >= 0)
            {
                start = position;
                break;
            }
            await Task.Delay(80, token);
        }
        if (!double.IsFinite(start) || start < 0) throw new TimeoutException("本地文件没有产生首个有效播放位置");
        watch.Restart();
        while (watch.Elapsed < TimeSpan.FromSeconds(8))
        {
            var current = await handle.GetPositionAsync(token);
            if (current is { } position && double.IsFinite(position) && position >= start + 0.35)
            {
                WriteEvidence("通过：本地文件播放位置持续推进");
                return;
            }
            await Task.Delay(100, token);
        }
        throw new TimeoutException("本地文件播放位置没有持续推进");
    }

    private static uint ReadCenterColor(IntPtr window)
    {
        if (!IsVisibleOwnedWindow(window) || !Native.GetClientRect(window, out var client)
            || client.Width < 32 || client.Height < 32)
            throw new InvalidOperationException("目标原生播放器窗口已隐藏或尺寸无效");
        var point = new NativePoint { X = client.Width / 2, Y = client.Height / 2 };
        if (!Native.ClientToScreen(window, ref point)) throw new InvalidOperationException("无法定位原生视频画面");
        var hit = Native.WindowFromPoint(point);
        var hitRoot = Native.GetAncestor(hit, Native.GaRoot);
        if (hitRoot != window)
        {
            Native.GetWindowThreadProcessId(hit, out var hitPid);
            var hitClassBuffer = new char[128];
            var hitClassLength = hit == IntPtr.Zero ? 0 : Native.GetClassName(hit, hitClassBuffer, hitClassBuffer.Length);
            Native.GetWindowThreadProcessId(window, out var targetPid);
            var targetClassBuffer = new char[128];
            var targetClassLength = Native.GetClassName(window, targetClassBuffer, targetClassBuffer.Length);
            throw new InvalidOperationException($"原生播放器窗口被遮挡；target=0x{window:X}/pid={targetPid}/class={new string(targetClassBuffer, 0, Math.Max(0, targetClassLength))}; hit=0x{hit:X}/root=0x{hitRoot:X}/pid={hitPid}/class={new string(hitClassBuffer, 0, Math.Max(0, hitClassLength))}");
        }
        var screen = Native.GetDC(IntPtr.Zero);
        if (screen == IntPtr.Zero) throw new InvalidOperationException("无法读取屏幕像素");
        try
        {
            var color = unchecked((uint)Native.GetPixel(screen, point.X, point.Y));
            if (color == uint.MaxValue) throw new InvalidOperationException("GetPixel 未返回真实画面颜色");
            return color & 0xFFFFFF;
        }
        finally { Native.ReleaseDC(IntPtr.Zero, screen); }
    }

    private static IReadOnlySet<IntPtr> VisibleOwnedWindows()
    {
        var result = new HashSet<IntPtr>();
        var window = IntPtr.Zero;
        for (var count = 0; count < 512; count++)
        {
            window = Native.NextWindow(IntPtr.Zero, window, null, null);
            if (window == IntPtr.Zero) break;
            if (IsVisibleOwnedWindow(window)) result.Add(window);
        }
        return result;
    }

    private static async Task<IntPtr> FindWindowAsync(IReadOnlySet<IntPtr> before, string title, CancellationToken token)
    {
        IntPtr found = IntPtr.Zero;
        await UntilAsync(() =>
        {
            var candidates = VisibleOwnedWindows().Where(window => !before.Contains(window)
                && ReadTitle(window).Contains(title, StringComparison.Ordinal)).ToArray();
            if (candidates.Length > 1) throw new InvalidOperationException("本轮媒体标题匹配到多扇玩家窗口");
            if (candidates.Length == 1) found = candidates[0];
            return found != IntPtr.Zero;
        }, token, $"创建当前唯一标题的可见原生窗口：{title}");
        return found;
    }

    private static IntPtr FindOwnedWindowByProcessTag() =>
        VisibleOwnedWindows().FirstOrDefault(window => ReadTitle(window).Contains("Momoka-Standalone-", StringComparison.Ordinal));

    private static string DescribeWindow(IntPtr window)
    {
        var name = new char[128];
        var length = Native.GetClassName(window, name, name.Length);
        Native.GetWindowThreadProcessId(window, out var process);
        return $"HWND=0x{window:X},PID={process},class={new string(name, 0, Math.Max(0, length))},title={ReadTitle(window)}";
    }

    private static async Task UntilFilenameAsync(LibMpvHandle handle, string expected, long previousGeneration,
        CancellationToken token)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(12))
        {
            token.ThrowIfCancellationRequested();
            var current = await handle.GetTextAsync("filename", token);
            if (handle.FileGeneration > previousGeneration
                && string.Equals(current, expected, StringComparison.OrdinalIgnoreCase))
            {
                WriteEvidence("通过：第二个素材在同一原生实例加载，文件代际增加");
                return;
            }
            await Task.Delay(80, token);
        }
        throw new TimeoutException("第二个素材没有在同窗切换后加载");
    }

    private static string ReadTitle(IntPtr window)
    {
        var text = new char[256];
        var length = Native.GetWindowText(window, text, text.Length);
        return length > 0 ? new string(text, 0, length) : "";
    }

    private static bool IsVisibleOwnedWindow(IntPtr window)
    {
        if (window == IntPtr.Zero || !Native.IsWindowVisible(window)) return false;
        Native.GetWindowThreadProcessId(window, out var process);
        return process == (uint)Environment.ProcessId;
    }

    private static async Task UntilAsync(Func<bool> condition, CancellationToken token, string description)
    {
        var timer = Stopwatch.StartNew();
        while (!condition())
        {
            token.ThrowIfCancellationRequested();
            if (timer.Elapsed > TimeSpan.FromSeconds(12)) throw new TimeoutException(description);
            await Task.Delay(80, token);
        }
        token.ThrowIfCancellationRequested();
        WriteEvidence("通过：" + description);
    }

    private static void WriteEvidence(string line) => Log.Info("独占播放本地探针", line);
}
