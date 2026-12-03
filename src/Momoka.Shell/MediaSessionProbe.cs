using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Music;
using Momoka.Playback;
using Momoka.Shell.Platform;

namespace Momoka.Shell;

/// <summary>
/// Exercises the real Win32-to-WinRT media card path with an anonymous window and a fake snapshot.
/// It never logs in, starts playback, reads settings or reports progress; the card is cleared before
/// the process exits so a failed run cannot leave a Momoka entry on the user's lock screen.
/// </summary>
internal static class MediaSessionProbe
{
    private const string Category = "系统媒体探针";
    private const string Title = "Momoka-SMTC-Probe";

    internal static int ExitCode { get; private set; } = 1;

    internal static bool IsRequested(string[] args) => args.Any(argument =>
        argument.TrimStart('-', '/').Split('=', 2)[0]
            .Equals("probe-smtc", StringComparison.OrdinalIgnoreCase));

    internal static async Task RunAsync(StartupOptions options)
    {
        ExitCode = 1;
        var passed = false;
        StreamWriter? report = null;
        Window? window = null;
        SystemMediaSession? session = null;
        var tag = Title + "-" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            Directory.CreateDirectory(options.Paths.LogDirectory);
            report = new StreamWriter(Path.Combine(options.Paths.LogDirectory, "smtc-probe.txt"))
            { AutoFlush = true };
            Write($"匿名 SMTC 探针 PID={Environment.ProcessId}，卡片标题={tag}。");
            Write("不建容器、不读设置、不登录、不起播、不上报；窗口与卡片退出前清理。");

            window = new Window { Title = tag, Content = new Grid() };
            window.Activate();
            await Task.Delay(250);
            var handle = Microsoft.UI.Win32Interop.GetWindowFromWindowId(window.AppWindow.Id);
            Require(handle != IntPtr.Zero, "WinUI 窗口取得顶层 HWND");

            var dispatcher = new UiDispatcher(DispatcherQueue.GetForCurrentThread());
            session = new SystemMediaSession(handle, dispatcher);
            Require(session.IsAvailable, "ISystemMediaTransportControlsInterop::GetForWindow 返回控件");

            var song = new EmbyItem
            {
                Id = tag,
                Name = "夜曲",
                Type = EmbyItemType.Audio,
                Artists = ["周杰伦"],
                Album = "十一月的萧邦",
                AlbumArtists = [new EmbyNamedId { Name = "周杰伦" }]
            };
            var status = new PlayerStatus { Position = 12, Duration = 180, Loaded = true };
            session.Apply(MediaSessionSnapshot.Create(song, status, audioOnly: true, isPlaying: true,
                canNext: true, canPrevious: true, shuffle: true, repeat: MusicRepeat.All));
            Require(session.CardEnabled, "卡片已启用");
            Require(session.CardType == Windows.Media.MediaPlaybackType.Music, "卡片类型为音乐");
            Require(session.CardTitle == "夜曲", "标题写入系统卡片");
            Require(session.CardArtist == "周杰伦", "艺术家写入系统卡片");
            Require(session.CardAlbum == "十一月的萧邦", "专辑写入系统卡片");
            Require(session.CardStatus == Windows.Media.MediaPlaybackStatus.Playing, "播放状态为 Playing");
            Require(Math.Abs(session.CardTimelineSeconds - 12) < 0.01, "时间线位置写入系统卡片");

            await session.SetArtworkAsync(OnePixelPng);
            Require(session.CardHasArtwork, "封面写入系统卡片");

            var paused = MediaSessionSnapshot.Create(song, new PlayerStatus
            {
                Position = 12,
                Duration = 180,
                Paused = true,
                Loaded = true
            }, audioOnly: true, isPlaying: true);
            session.Apply(paused);
            Require(session.CardStatus == Windows.Media.MediaPlaybackStatus.Paused, "暂停状态为 Paused");

            var episode = new EmbyItem
            {
                Id = tag + "-video",
                Name = "第一集",
                Type = EmbyItemType.Episode,
                SeriesName = "剧名",
                ParentIndexNumber = 1,
                IndexNumber = 1
            };
            session.Apply(MediaSessionSnapshot.Create(episode, new PlayerStatus
            {
                Position = 10,
                Duration = 1400,
                Loaded = true
            }, audioOnly: false, isPlaying: true, canNext: true));
            Require(session.CardType == Windows.Media.MediaPlaybackType.Video, "卡片类型切到视频");
            Require(session.CardTitle.Contains("剧名", StringComparison.Ordinal), "视频标题写入系统卡片");
            Require(Math.Abs(session.CardTimelineSeconds - 10) < 0.01, "视频时间线写入系统卡片");

            session.Apply(MediaSessionSnapshot.Closed);
            Require(!session.CardEnabled, "关闭后卡片不再启用");
            Require(!session.CardHasArtwork, "关闭后封面已清空");
            passed = true;
            Write("结果：通过；临时卡片已清空，窗口即将关闭。");
        }
        catch (Exception error)
        {
            passed = false;
            Write($"失败：{error.GetType().Name}：{error.Message}");
            Log.Error(Category, "验证失败", error);
        }
        finally
        {
            try
            {
                session?.Apply(MediaSessionSnapshot.Closed);
            }
            catch (Exception error)
            {
                passed = false;
                Log.Error(Category, "清理系统卡片失败", error);
            }

            try { session?.Dispose(); }
            catch (Exception error) { passed = false; Log.Error(Category, "释放系统卡片失败", error); }

            try { window?.Close(); }
            catch (Exception error) { passed = false; Log.Error(Category, "关闭探针窗口失败", error); }

            try { report?.Dispose(); }
            catch (Exception error) { passed = false; Log.Error(Category, "报告写入失败", error); }

            ExitCode = passed ? 0 : 1;
            try { Application.Current.Exit(); }
            catch (Exception error) { Log.Error(Category, "应用退出请求失败", error); }
        }

        void Write(string message)
        {
            try { report?.WriteLine($"{DateTimeOffset.Now:O} {message}"); }
            catch (Exception error) { passed = false; Log.Error(Category, "报告写入失败", error); }
            Log.Info(Category, message);
        }

        void Require(bool value, string description)
        {
            Write($"{(value ? "通过" : "失败")}：{description}");
            if (!value) throw new InvalidOperationException(description);
        }
    }

    private static readonly byte[] OnePixelPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
}
