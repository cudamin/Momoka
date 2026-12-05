using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Playback;
using Momoka.Shell.Interop;
using Momoka.Shell.Platform;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Windows.Foundation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    /// <summary>真实音量按钮接收原生滚轮，播放及 HTTP 只到匿名受控系统边界。</summary>
    private async Task MusicVolumeAsync()
    {
        using var fixture = CreateFixture();
        await fixture.SelectAsync();
        fixture.Settings.Playback.ReportProgressToServer = false;
        fixture.Settings.Audio.Volume = 50;
        var track = fixture.Session.Capture().Bind(new EmbyItem
        {
            Id = "volume-song",
            Name = "离线音量手势",
            Type = EmbyItemType.Audio,
            RunTimeTicks = TimeSpan.FromMinutes(2).Ticks,
            MediaSources = [new MediaSource
            {
                Id = "volume-source", Container = "flac", SupportsDirectPlay = true,
                RunTimeTicks = TimeSpan.FromMinutes(2).Ticks,
                MediaStreams = [new MediaStream { Type = "Audio", Index = 0, Codec = "flac", IsDefault = true }]
            }]
        });
        fixture.Transport.Reply = (request, _) =>
        {
            Require(request.Method == HttpMethod.Get, "音量手势探针拒绝服务端写入");
            return Task.FromResult(request.RequestUri!.AbsolutePath.EndsWith("/Items/volume-song", StringComparison.Ordinal)
                ? Json(track) : new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
        };
        var backend = new MusicVolumeBackend();
        var playback = new PlaybackService(fixture.Session, fixture.Settings,
            () => throw new InvalidOperationException("音量探针禁止创建视频或原生播放后端"),
            new PlaybackPlanner(fixture.Settings, new ShaderGroupResolver(fixture.Settings.Shaders)),
            audioBackendFactory: () => backend);
        using var vm = new MusicPlaybackViewModel(playback, fixture.Session, fixture.Images,
            new UiDispatcher(DispatcherQueue.GetForCurrentThread()), fixture.SettingsService);
        var bar = new MusicPlayerBar { VerticalAlignment = VerticalAlignment.Bottom };
        bar.Attach(vm);
        var button = Get<Button>(bar, "VolumeButton");
        var slider = Get<Slider>(bar, "VolumeSlider");
        var clicks = 0;
        var wheelEvents = 0;
        var pointerEntered = false;
        var trace = new List<object>();
        button.Click += (_, _) => clicks++;
        button.PointerEntered += (_, _) => pointerEntered = true;
        PointerEventHandler observed = (_, _) => wheelEvents++;
        button.AddHandler(UIElement.PointerWheelChangedEvent, observed, true);
        _root.Children.Add(bar);
        var restorePointer = Native.GetCursorPos(out var originalPointer);
        var playing = vm.PlayAsync(track);
        TaskCompletionSource? pendingInput = null;
        try
        {
            await UntilAsync(() => backend.Handle is not null && playback.IsAudioOnly);
            var handle = backend.Handle!;
            await handle.Listening.Task.WaitAsync(TimeSpan.FromSeconds(5));
            handle.PublishVolume(50);
            await UntilAsync(() => !vm.Preparing && vm.Volume == 50);
            ResizeProbeClient(1000, 720);
            await LayoutAsync(bar);
            _window!.Activate();
            var title = Get<Button>(bar, "TitleButton");
            var titlePoint = title.TransformToVisual(_root).TransformPoint(new Point(title.ActualWidth / 2, title.ActualHeight / 2));
            var titleOrigin = new NativePoint();
            Require(Native.ClientToScreen(_window.Handle, ref titleOrigin), "音量探针无法定位页面焦点入口");
            var titleTarget = new NativePoint
            {
                X = titleOrigin.X + (int)Math.Round(titlePoint.X * _root.XamlRoot.RasterizationScale),
                Y = titleOrigin.Y + (int)Math.Round(titlePoint.Y * _root.XamlRoot.RasterizationScale)
            };
            var titleWindow = Native.WindowFromPoint(titleTarget);
            Native.GetWindowThreadProcessId(titleWindow, out var titleProcess);
            Require(titleProcess == (uint)Environment.ProcessId
                && Native.GetAncestor(titleWindow, Native.GaRoot) == _window.Handle, "页面焦点入口被其他窗口遮挡");
            Require(Native.MovePointerTo(titleTarget.X, titleTarget.Y), "页面焦点指针未送达");
            await Task.Delay(160);
            Require(Native.WindowFromPoint(titleTarget) == titleWindow && MusicVolumeInput.Click(), "页面焦点点击未送达");
            await UntilAsync(() => Native.GetForegroundWindow() == _window.Handle, 240);
            Require(title.Focus(FocusState.Keyboard), "音量探针未建立正常页面焦点");
            await UntilAsync(() => ReferenceEquals(FocusManager.GetFocusedElement(_root.XamlRoot), title));
            RequireIslandMatchesClient();
            var point = button.TransformToVisual(_root).TransformPoint(new Point(button.ActualWidth / 2, button.ActualHeight / 2));
            var hits = VisualTreeHelper.FindElementsInHostCoordinates(point, _root).ToArray();
            Require(hits.Contains(button), "音量按钮中心未命中真实按钮");
            var origin = new NativePoint();
            Require(Native.ClientToScreen(_window.Handle, ref origin), "音量按钮无法读取客户区原点");
            var scale = _root.XamlRoot.RasterizationScale;
            var target = new NativePoint
            {
                X = origin.X + (int)Math.Round(point.X * scale),
                Y = origin.Y + (int)Math.Round(point.Y * scale)
            };
            Guard();
            Require(Native.MovePointerTo(target.X - 60, target.Y), "音量探针指针移开失败");
            await Task.Delay(160);
            Require(Native.MovePointerTo(target.X, target.Y), "音量按钮指针移动未送达");
            await UntilAsync(() => Native.GetCursorPos(out var actual) && Math.Abs(actual.X - target.X) <= 1 && Math.Abs(actual.Y - target.Y) <= 1);
            Guard();
            Require(Native.NudgeCursorState(), "音量按钮悬停输入未送达");
            await WritePerformanceEvidenceAsync("music-volume-wheel-target.json", new
            {
                point.X,
                point.Y,
                targetX = target.X,
                targetY = target.Y,
                scale,
                button.ActualWidth,
                button.ActualHeight,
                pointerEntered,
                hits = hits.OfType<FrameworkElement>().Select(element => element.GetType().Name + ":" + element.Name).ToArray(),
                focus = (FocusManager.GetFocusedElement(_root.XamlRoot) as FrameworkElement)?.Name
            });
            await UntilAsync(() => pointerEntered);
            Require(!button.Flyout.IsOpen && clicks == 0, "音量按钮尚未滚动就打开了浮层");

            await RollAsync(120, 52, "未点击直接上滚");
            await RollAsync(-120, 50, "未点击直接下滚");
            await RollAsync(60, 51, "高精度半格滚轮");
            await RollAsync(-60, 50, "半格反向恢复");

            // 首条确认挂起时再连续滚动，三次原始输入须全部进入内核相对相加。
            var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            pendingInput = pending;
            handle.Pending = pending;
            var before = handle.VolumeCommandCount;
            await SendWheelAsync(120);
            await UntilAsync(() => handle.VolumeCommandCount == before + 1);
            await SendWheelAsync(120);
            await SendWheelAsync(120);
            pending.TrySetResult();
            await UntilAsync(() => handle.VolumeCommandCount == before + 3 && vm.Volume == 56 && slider.Value == 56
                && fixture.Settings.Audio.Volume == 56);
            CheckLevel(56, "连续三次滚轮累计");

            before = handle.VolumeCommandCount;
            await SendWheelAsync(120, horizontal: true);
            Require(handle.VolumeCommandCount == before && vm.Volume == 56, "横向滚轮改变了音量");
            trace.Add(new { step = "忽略横向滚轮", volume = vm.Volume });

            handle.PublishVolume(AudioSettings.MaxVolume - 1);
            await UntilAsync(() => vm.Volume == AudioSettings.MaxVolume - 1);
            await RollAsync(120, AudioSettings.MaxVolume, "夹取音量上界");
            await RollAsync(120, AudioSettings.MaxVolume, "上界继续滚动");
            handle.PublishVolume(1);
            await UntilAsync(() => vm.Volume == 1);
            await RollAsync(-120, 0, "夹取音量下界");
            await RollAsync(-120, 0, "下界继续滚动");

            handle.AcceptVolume = false;
            await RollAsync(120, 0, "后端拒绝时保留确认音量");
            handle.AcceptVolume = true;
            await RollAsync(120, 2, "后端恢复后继续调节");
            Require(clicks == 0 && !button.Flyout.IsOpen, "滚轮手势触发了点击或打开了音量浮层");
            Require(await fixture.SettingsService.FlushAsync(), "音量滚轮确认值未保存");
            await SaveProbeScreenAsync("music-volume-wheel-screen.png");

            // 原生按钮的既有 Invoke/点击路径仍然打开滑杆。
            ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();
            await UntilAsync(() => button.Flyout.IsOpen);
            Require(slider.Value == 2 && clicks == 1, "原有音量点击入口或同步后的滑杆读数失效");
            button.Flyout.Hide();
            await UntilAsync(() => !button.Flyout.IsOpen);
            await WritePerformanceEvidenceAsync("music-volume-wheel.json", new
            {
                input = "native SendInput wheel over real VolumeButton",
                wheelEvents,
                beforeClick = true,
                trace,
                commands = handle.Commands.ToArray(),
                actualVolume = handle.Status.Volume,
                shownVolume = vm.Volume,
                savedVolume = fixture.Settings.Audio.Volume,
                realNetwork = false,
                nativePlayback = false
            });

            async Task RollAsync(int delta, double expected, string step)
            {
                var commandCount = handle.VolumeCommandCount;
                await SendWheelAsync(delta);
                await UntilAsync(() => handle.VolumeCommandCount == commandCount + 1
                    && vm.Volume == expected && slider.Value == expected && fixture.Settings.Audio.Volume == expected);
                CheckLevel(expected, step);
            }
            void CheckLevel(double expected, string step)
            {
                Require(handle.Status.Volume == expected && fixture.Settings.Audio.Volume == expected,
                    step + "的后端、显示与保存值不一致");
                Require(!button.Flyout.IsOpen && clicks == 0, step + "意外打开音量浮层");
                trace.Add(new { step, volume = vm.Volume, slider = slider.Value, saved = fixture.Settings.Audio.Volume });
            }
            async Task SendWheelAsync(int delta, bool horizontal = false)
            {
                Guard();
                Require(Native.GetCursorPos(out var actual) && Math.Abs(actual.X - target.X) <= 1 && Math.Abs(actual.Y - target.Y) <= 1,
                    "音量滚轮指针已离开目标，停止输入");
                var previous = wheelEvents;
                Require(MusicVolumeInput.Wheel(delta, horizontal), "音量滚轮输入未送达");
                await UntilAsync(() => wheelEvents > previous);
                Guard();
            }
            void Guard()
            {
                var under = Native.WindowFromPoint(target);
                Native.GetWindowThreadProcessId(under, out var processId);
                Require(Native.GetForegroundWindow() == _window.Handle && Native.GetAncestor(under, Native.GaRoot) == _window.Handle
                    && processId == (uint)Environment.ProcessId, "音量滚轮目标不是本次前台探针，停止输入");
            }
        }
        finally
        {
            pendingInput?.TrySetResult();
            button.Flyout.Hide();
            button.RemoveHandler(UIElement.PointerWheelChangedEvent, observed);
            await vm.StopAsync();
            await playing.WaitAsync(TimeSpan.FromSeconds(5));
            await playback.ShutdownAsync();
            _root.Children.Remove(bar);
            if (restorePointer) Native.SetCursorPos(originalPointer.X, originalPointer.Y);
        }
    }

    private sealed class MusicVolumeBackend : IPlaybackBackend
    {
        public MusicVolumeHandle? Handle { get; private set; }
        public string DisplayName => "匿名音乐音量后端";
        public string? Validate() => null;
        public Task<IPlaybackHandle> StartAsync(PlaybackRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Require(request.AudioOnly && request.MediaUrl.Host == "a.invalid", "音量探针拒绝真实媒体或视频请求");
            Handle = new MusicVolumeHandle();
            return Task.FromResult<IPlaybackHandle>(Handle);
        }
    }

    private sealed class MusicVolumeHandle : IPlaybackHandle, IPlayerControl
    {
        private readonly TaskCompletionSource<PlaybackExit> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _volumeCommandCount;
        public TaskCompletionSource Listening { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource? Pending { get; set; }
        public bool AcceptVolume { get; set; } = true;
        public ConcurrentQueue<string[]> Commands { get; } = new();
        public int VolumeCommandCount => Volatile.Read(ref _volumeCommandCount);
        public bool HasControlChannel => true;
        public bool IsPaused => false;
        public PlayerStatus Status { get; private set; } = new() { Loaded = true, Duration = 120, VolumeKnown = true, Volume = 50 };
        public event Action<bool>? PauseChanged { add { } remove { } }
        public event Action<PlayerStatus>? StatusChanged;
        public event Action<IReadOnlyList<MpvTrack>>? TracksChanged { add { } remove { } }
        public void PublishVolume(double value)
        {
            Status = Status with { Volume = value, VolumeKnown = true };
            StatusChanged?.Invoke(Status);
        }
        public Task<PlaybackExit> WaitForExitAsync(CancellationToken cancellationToken)
        {
            Listening.TrySetResult();
            return _exit.Task.WaitAsync(cancellationToken);
        }
        public Task StopAsync()
        {
            _exit.TrySetResult(new PlaybackExit(PlaybackEndReason.Stopped, 0, 0, null));
            return Task.CompletedTask;
        }
        public async Task<bool> CommandAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Commands.Enqueue(arguments.ToArray());
            if (arguments is not ["add" or "set", "volume", var text]) return false;
            Interlocked.Increment(ref _volumeCommandCount);
            var pending = Pending;
            if (pending is not null)
            {
                Pending = null;
                await pending.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            if (!AcceptVolume) return false;
            var value = double.Parse(text, CultureInfo.InvariantCulture);
            PublishVolume(Math.Clamp(arguments[0] == "add" ? Status.Volume + value : value, 0, AudioSettings.MaxVolume));
            return true;
        }
        public Task<double?> GetPositionAsync(CancellationToken cancellationToken) => Task.FromResult<double?>(0);
        public Task ShowMessageAsync(string text) => Task.CompletedTask;
        public Task SetPropertyAsync(string name, object? value, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<IReadOnlyList<MpvTrack>> GetTracksAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<MpvTrack>>([]);
        public Task<double?> GetNumberAsync(string name, CancellationToken cancellationToken) => Task.FromResult<double?>(name == "volume" ? Status.Volume : null);
        public Task<string?> GetTextAsync(string name, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static partial class MusicVolumeInput
    {
        public static bool Click()
        {
            var down = new Input { Mouse = new MouseInput { Flags = 0x0002 } };
            var up = new Input { Mouse = new MouseInput { Flags = 0x0004 } };
            return SendInput(2, [down, up], Marshal.SizeOf<Input>()) == 2;
        }
        public static bool Wheel(int delta, bool horizontal)
        {
            var input = new Input
            {
                Type = 0,
                Mouse = new MouseInput
                {
                    Dx = 0,
                    Dy = 0,
                    Data = unchecked((uint)delta),
                    Flags = horizontal ? 0x1000u : 0x0800u,
                    Time = 0,
                    ExtraInfo = IntPtr.Zero
                }
            };
            return SendInput(1, [input], Marshal.SizeOf<Input>()) == 1;
        }
        [LibraryImport("user32.dll", SetLastError = true)]
        private static partial uint SendInput(uint count, [In] Input[] inputs, int size);
        [StructLayout(LayoutKind.Sequential)]
        private struct MouseInput
        {
            public int Dx;
            public int Dy;
            public uint Data;
            public uint Flags;
            public uint Time;
            public IntPtr ExtraInfo;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct Input
        {
            public uint Type;
            public MouseInput Mouse;
        }
    }
}
