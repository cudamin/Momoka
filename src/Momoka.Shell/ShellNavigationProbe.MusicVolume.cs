using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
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
    private static Slider MusicSlider(FrameworkElement surface) =>
        Get<Slider>(Get<MusicVolumePanel>(surface, "VolumePanel"), "VolumeSlider");

    /// <summary>真实音量按钮接收原生滚轮，播放及 HTTP 只到匿名受控系统边界。</summary>
    private Task MusicVolumeAsync() => MusicVolumeAsync(fullPage: false);
    private Task MusicPageVolumeAsync() => MusicVolumeAsync(fullPage: true);

    private async Task MusicVolumeAsync(bool fullPage)
    {
        using var fixture = await CreateFixture().SelectDefaultAsync();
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
        var page = new MusicPlayerPage { Visibility = Visibility.Collapsed };
        page.Attach(vm, _window!);
        page.CollapseRequested += () => page.Close();
        FrameworkElement surface = fullPage ? page : bar;
        var button = Get<Button>(surface, "VolumeButton");
        var slider = MusicSlider(surface);
        var panel = Get<MusicVolumePanel>(surface, "VolumePanel");
        var readout = Get<TextBlock>(panel, "VolumeReadout");
        var tooltip = Get<ToolTip>(surface, "VolumeToolTip");
        var prefix = fullPage ? "music-page-volume" : "music-volume-wheel";
        var clicks = 0;
        var expectedClicks = 0;
        var wheelEvents = 0;
        var pointerEntered = false;
        var trace = new List<object>();
        button.Click += (_, _) => clicks++;
        button.PointerEntered += (_, _) => pointerEntered = true;
        PointerEventHandler observed = (_, _) => wheelEvents++;
        button.AddHandler(UIElement.PointerWheelChangedEvent, observed, true);
        _root.Children.Add(bar);
        _root.Children.Add(page);
        var restorePointer = Native.GetCursorPos(out var originalPointer);
        var originalTopMost = _window!.TopMost;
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
            Require(MusicSlider(bar).Maximum == AudioSettings.MusicVolumeMaximum, "音乐底栏音量上限不是100");
            _window.TopMost = true;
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
            if (fullPage)
            {
                bar.ExpandRequested += () => page.Open();
                ((IInvokeProvider)new ButtonAutomationPeer(title).GetPattern(PatternInterface.Invoke)).Invoke();
                await UntilAsync(() => page.Visibility == Visibility.Visible);
                await LayoutAsync(page);
                Require(MusicSlider(page).Maximum == AudioSettings.MusicVolumeMaximum, "音乐播放页音量上限不是100");
            }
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
            await UntilAsync(PointerAtButton);
            Guard();
            if (!pointerEntered) Require(Native.NudgeCursorState(), "音量按钮悬停输入未送达");
            await WritePerformanceEvidenceAsync(prefix + "-target.json", new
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
            await SaveVolumeScreenAsync(prefix + "-percent-screen.png");
            var confirmedContent = tooltip.Content;
            var rejectedMissingPercent = false;
            try
            {
                tooltip.Content = "音量";
                CheckLevel(52, "故意移除百分比反例");
            }
            catch (InvalidOperationException error) when (error.Message.EndsWith("未显示实时百分比", StringComparison.Ordinal))
            {
                rejectedMissingPercent = true;
            }
            finally { tooltip.Content = confirmedContent; }
            Require(rejectedMissingPercent, "百分比断言未拒绝错误标签");
            trace.Add(new { step = "反例：缺失百分比须被拒绝", rejected = rejectedMissingPercent });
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

            handle.PublishVolume(AudioSettings.MusicVolumeMaximum - 1);
            await UntilAsync(() => vm.Volume == AudioSettings.MusicVolumeMaximum - 1);
            await RollAsync(120, AudioSettings.MusicVolumeMaximum, "夹取100音量上界");
            await RollAsync(120, AudioSettings.MusicVolumeMaximum, "100上界继续滚动");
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
            await SaveVolumeScreenAsync(prefix + "-screen.png");

            // 原生按钮的既有 Invoke/点击路径仍然打开滑杆。
            Require(tooltip.IsOpen, "点击前百分比提示未打开，无法验证点击关闭");
            ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();
            await UntilAsync(() => button.Flyout.IsOpen);
            Require(slider.Value == 2 && clicks == 1, "原有音量点击入口或同步后的滑杆读数失效");
            expectedClicks = 1;
            Require(!tooltip.IsOpen, "点击音量按钮后百分比悬停提示未关闭");
            ((IRangeValueProvider)new SliderAutomationPeer(slider).GetPattern(PatternInterface.RangeValue)).SetValue(37);
            await UntilAsync(() => vm.Volume == 37 && handle.Status.Volume == 37 && fixture.Settings.Audio.Volume == 37);
            Require(button.Flyout is Flyout { Content: MusicVolumePanel volumePanel }
                && Get<TextBlock>(volumePanel, "VolumeReadout").Text == "37%",
                "调整滑杆后弹层未更新百分比");
            Require(vm.VolumeLabel.Contains("37%", StringComparison.Ordinal)
                && AutomationProperties.GetName(button) == vm.VolumeLabel, "调整滑杆后按钮名称缺少确认百分比");
            trace.Add(new { step = "实际滑杆控件调到37%", volume = vm.Volume, label = vm.VolumeLabel });
            await SaveProbeScreenAsync(prefix + "-slider-screen.png", OpenMenuPopups());
            // 点击展开音量条后，悬停滑杆、百分比读数或音量按钮都应直接滚轮调节，并保持滑杆与读数同步。
            var sliderPoint = ScreenCenter(slider);
            var readoutPoint = ScreenCenter(readout);
            await MovePointerAsync(sliderPoint, () => PointerAt(slider, sliderPoint), "展开音量条后移到滑杆");
            await RollOpenAsync(sliderPoint, slider, 120, 39, "展开音量条后悬停滑杆上滚");
            await RollOpenAsync(sliderPoint, slider, -120, 37, "展开音量条后悬停滑杆下滚");
            await MovePointerAsync(readoutPoint, () => PointerAt(readout, readoutPoint), "展开音量条后移到百分比读数");
            await RollOpenAsync(readoutPoint, readout, 120, 39, "展开音量条后悬停百分比读数上滚");
            await SaveProbeScreenAsync(prefix + "-panel-wheel-screen.png", OpenMenuPopups());
            Require(PointerAt(readout, readoutPoint), "展开音量条后截图未恢复悬停位置");
            await RollOpenAsync(readoutPoint, readout, -120, 37, "展开音量条后悬停百分比读数下滚");
            await MovePointerAsync(target, PointerAtButton, "展开音量条后移回音量按钮");
            await Task.Delay(700);
            Require(!tooltip.IsOpen && button.Flyout.IsOpen, "展开音量条时悬停音量按钮弹出了重复的百分比提示");
            await RollOpenAsync(target, button, 120, 39, "展开音量条后悬停音量按钮上滚");
            await RollOpenAsync(target, button, -120, 37, "展开音量条后悬停音量按钮下滚");
            await MovePointerAsync(sliderPoint, () => PointerAt(slider, sliderPoint), "横向滚轮前移到滑杆");
            await RollOpenAsync(sliderPoint, slider, 120, 37, "展开音量条后忽略横向滚轮", horizontal: true);
            await MovePointerAsync(target, PointerAtButton, "收起前移回音量按钮");
            GuardAt(target, button);
            Require(MusicVolumeInput.Click(), "展开音量条后点击音量按钮未送达");
            await Task.Delay(350);
            Require(!button.Flyout.IsOpen && vm.Volume == 37, "展开音量条后再次点击音量按钮未收起或改变了音量");
            trace.Add(new { step = "展开音量条后点击按钮收起", flyout = button.Flyout.IsOpen, clicks, volume = vm.Volume });
            expectedClicks = clicks;
            Require(Native.MovePointerTo(target.X - 60, target.Y), "滑杆关闭后移开指针失败");
            await Task.Delay(100);
            Require(Native.MovePointerTo(target.X, target.Y), "滑杆关闭后音量悬停输入未送达");
            await UntilAsync(PointerAtButton);
            await RollAsync(120, 39, "滑杆调整后继续滚轮");
            Guard();
            Require(Native.MovePointerTo(target.X - 60, target.Y), "百分比提示移出目标失败");
            await UntilAsync(() => !tooltip.IsOpen);
            trace.Add(new { step = "指针移出关闭提示", tooltip.IsOpen });
            if (fullPage)
            {
                Require(Native.MovePointerTo(target.X, target.Y), "收起前音量悬停输入未送达");
                await UntilAsync(PointerAtButton);
                await RollAsync(120, 41, "收起前音量提示");
                ((IInvokeProvider)new ButtonAutomationPeer(Get<Button>(page, "CollapseButton")).GetPattern(PatternInterface.Invoke)).Invoke();
                await UntilAsync(() => page.Visibility == Visibility.Collapsed && !tooltip.IsOpen);
                trace.Add(new { step = "正常收起入口关闭提示", tooltip.IsOpen });
            }
            Require(await fixture.SettingsService.FlushAsync(), "滑杆确认音量未保存");
            await WritePerformanceEvidenceAsync(prefix + ".json", new
            {
                input = "native SendInput wheel and UIA Slider RangeValue over production controls",
                surface = fullPage ? "MusicPlayerPage" : "MusicPlayerBar",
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

            Task SaveVolumeScreenAsync(string name) => MusicVolumeCapture.SaveVolumeScreenAsync(
                name,
                () => tooltip,
                () => VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot).Cast<object>(),
                popup => ((Popup)popup).Child,
                (target.X, target.Y),
                Guard,
                (label, popups) => SaveProbeScreenAsync(label, popups.Cast<Popup>().ToArray()),
                Native.MovePointerTo,
                PointerAtButton,
                ready => UntilAsync(ready));

            async Task MovePointerAsync(NativePoint point, Func<bool> at, string step)
            {
                Require(Native.MovePointerTo(point.X, point.Y), step + "指针移动未送达");
                await UntilAsync(at);
                await Task.Delay(60);
            }
            async Task RollOpenAsync(NativePoint point, FrameworkElement element, int delta, double expected, string step, bool horizontal = false)
            {
                GuardAt(point, element);
                var commandCount = handle.VolumeCommandCount;
                Require(MusicVolumeInput.Wheel(delta, horizontal), step + "的滚轮输入未送达");
                if (horizontal)
                {
                    await Task.Delay(180);
                    Require(handle.VolumeCommandCount == commandCount && vm.Volume == expected && slider.Value == expected,
                        step + "改变了音量");
                    CheckOpenLevel(expected, step);
                    return;
                }
                var percent = expected.ToString("0", CultureInfo.CurrentCulture) + "%";
                await UntilAsync(() => handle.VolumeCommandCount == commandCount + 1
                    && vm.Volume == expected && slider.Value == expected && fixture.Settings.Audio.Volume == expected
                    && readout.Text == percent && AutomationProperties.GetName(button) == vm.VolumeLabel);
                CheckOpenLevel(expected, step);
            }
            void CheckOpenLevel(double expected, string step)
            {
                var percent = expected.ToString("0", CultureInfo.CurrentCulture) + "%";
                Require(handle.Status.Volume == expected && fixture.Settings.Audio.Volume == expected, step + "的后端、显示与保存值不一致");
                Require(button.Flyout.IsOpen, step + "关闭了已展开的音量条");
                Require(slider.Value == expected && readout.Text == percent && vm.VolumePercent == percent
                    && vm.VolumeLabel.Contains(percent, StringComparison.Ordinal)
                    && AutomationProperties.GetName(button) == vm.VolumeLabel, step + "的音量条滑杆、百分比或按钮名称未同步");
                Require(MusicSlider(bar).Value == expected && MusicSlider(page).Value == expected, step + "底栏与播放页读数不同步");
                Require(!tooltip.IsOpen, step + "仍显示悬停百分比提示");
                trace.Add(new { step, volume = vm.Volume, slider = slider.Value, readout = readout.Text, saved = fixture.Settings.Audio.Volume, flyout = button.Flyout.IsOpen, tooltip = tooltip.IsOpen });
            }
            NativePoint ScreenCenter(FrameworkElement element)
            {
                Require(element.ActualWidth > 0 && element.ActualHeight > 0, "音量条控件尚未布局，无法定位滚轮目标");
                var local = element.TransformToVisual(_root).TransformPoint(new Point(element.ActualWidth / 2, element.ActualHeight / 2));
                return new NativePoint
                {
                    X = origin.X + (int)Math.Round(local.X * scale),
                    Y = origin.Y + (int)Math.Round(local.Y * scale)
                };
            }
            bool PointerAt(FrameworkElement element, NativePoint point)
            {
                if (!Native.GetCursorPos(out var actual)
                    || Math.Abs(actual.X - point.X) > 4 || Math.Abs(actual.Y - point.Y) > 4
                    || !OwnedByProbe(Native.WindowFromPoint(actual)))
                    return false;
                var bounds = element.TransformToVisual(_root).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
                return bounds.Contains(new Point((actual.X - origin.X) / scale, (actual.Y - origin.Y) / scale));
            }
            bool OwnedByProbe(IntPtr window)
            {
                if (window == IntPtr.Zero) return false;
                Native.GetWindowThreadProcessId(window, out var processId);
                if (processId != (uint)Environment.ProcessId) return false;
                for (var current = window; current != IntPtr.Zero; current = Native.GetWindow(current, 4))
                {
                    if (current == _window.Handle || Native.GetAncestor(current, Native.GaRoot) == _window.Handle) return true;
                }
                return false;
            }
            void GuardAt(NativePoint point, FrameworkElement element)
            {
                var under = Native.WindowFromPoint(point);
                var foreground = Native.GetForegroundWindow();
                Require(OwnedByProbe(under) && (foreground == _window.Handle || OwnedByProbe(foreground)),
                    $"音量滚轮目标不是本次前台探针，停止输入：foreground={foreground}, under={under}, expected={_window.Handle}");
                Require(element.ActualWidth > 0 && element.ActualHeight > 0, "音量滚轮目标尚未布局");
            }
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
                Require(!button.Flyout.IsOpen && clicks == expectedClicks, step + "意外打开音量浮层");
                Require(tooltip.IsOpen && Equals(tooltip.Content, vm.VolumeLabel)
                    && vm.VolumeLabel.Contains(expected.ToString("0", CultureInfo.CurrentCulture) + "%", StringComparison.Ordinal)
                    && AutomationProperties.GetName(button) == vm.VolumeLabel, step + "未显示实时百分比");
                Require(MusicSlider(bar).Value == expected && MusicSlider(page).Value == expected, step + "底栏与播放页读数不同步");
                trace.Add(new { step, volume = vm.Volume, slider = slider.Value, saved = fixture.Settings.Audio.Volume, label = tooltip.Content });
            }
            async Task SendWheelAsync(int delta, bool horizontal = false)
            {
                Guard();
                Require(PointerAtButton(), "音量滚轮指针已离开目标，停止输入");
                var previous = wheelEvents;
                Require(MusicVolumeInput.Wheel(delta, horizontal), "音量滚轮输入未送达");
                await UntilAsync(() => wheelEvents > previous);
                Guard();
            }
            bool PointerAtButton()
            {
                if (!Native.GetCursorPos(out var actual)
                    || Math.Abs(actual.X - target.X) > 4 || Math.Abs(actual.Y - target.Y) > 4
                    || Native.GetAncestor(Native.WindowFromPoint(actual), Native.GaRoot) != _window.Handle)
                    return false;
                var actualPoint = new Point((actual.X - origin.X) / scale, (actual.Y - origin.Y) / scale);
                return VisualTreeHelper.FindElementsInHostCoordinates(actualPoint, _root).Contains(button);
            }
            void Guard()
            {
                var under = Native.WindowFromPoint(target);
                Native.GetWindowThreadProcessId(under, out var processId);
                var foreground = Native.GetForegroundWindow();
                var root = Native.GetAncestor(under, Native.GaRoot);
                Require(foreground == _window.Handle && root == _window.Handle && processId == (uint)Environment.ProcessId,
                    $"音量滚轮目标不是本次前台探针，停止输入：foreground={foreground}, under={under}, root={root}, expected={_window.Handle}, process={processId}");
            }
        }
        catch (Exception error)
        {
            await WritePerformanceEvidenceAsync(prefix + "-failure.json", new { error = error.ToString(), trace, wheelEvents, clicks });
            throw;
        }
        finally
        {
            pendingInput?.TrySetResult();
            button.Flyout.Hide();
            tooltip.IsOpen = false;
            button.RemoveHandler(UIElement.PointerWheelChangedEvent, observed);
            try
            {
                await vm.StopAsync();
                await playing.WaitAsync(TimeSpan.FromSeconds(5));
                await playback.ShutdownAsync();
            }
            finally
            {
                _root.Children.Remove(bar);
                _root.Children.Remove(page);
                _window.TopMost = originalTopMost;
                if (restorePointer) Native.SetCursorPos(originalPointer.X, originalPointer.Y);
            }
        }
    }

    private sealed class MusicVolumeBackend : IPlaybackBackend
    {
        public string? Lyrics { get; init; }
        public MusicVolumeHandle? Handle { get; private set; }
        public string DisplayName => "匿名音乐音量后端";
        public string? Validate() => null;
        public Task<IPlaybackHandle> StartAsync(PlaybackRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Require(request.AudioOnly && request.MediaUrl.Host == "a.invalid", "音量探针拒绝真实媒体或视频请求");
            Require(request.PlayerOptions.SingleOrDefault(option => option.Key == "volume-max").Value == "100",
                "音乐起播参数没有显式限定volume-max=100");
            Handle = new MusicVolumeHandle(AudioSettings.MusicVolumeMaximum) { Lyrics = Lyrics };
            return Task.FromResult<IPlaybackHandle>(Handle);
        }
    }

    private sealed class MusicVolumeHandle : IPlaybackHandle, IPlayerControl
    {
        private readonly double _volumeMaximum;
        private readonly TaskCompletionSource<PlaybackExit> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public MusicVolumeHandle(double volumeMaximum) => _volumeMaximum = volumeMaximum;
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
        public string? Lyrics { get; init; }
        public void PublishPosition(double position)
        {
            Status = Status with { Position = position };
            StatusChanged?.Invoke(Status);
        }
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
        public void End() => _exit.TrySetResult(new PlaybackExit(PlaybackEndReason.EndOfFile, 0, 0, null));
        public async Task<bool> CommandAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Commands.Enqueue(arguments.ToArray());
            if (arguments is ["cycle", "mute" or "pause"])
            {
                Status = arguments[1] == "mute" ? Status with { Muted = !Status.Muted } : Status with { Paused = !Status.Paused };
                StatusChanged?.Invoke(Status);
                return true;
            }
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
            PublishVolume(Math.Clamp(arguments[0] == "add" ? Status.Volume + value : value, 0, _volumeMaximum));
            return true;
        }
        public Task<double?> GetPositionAsync(CancellationToken cancellationToken) => Task.FromResult<double?>(0);
        public Task ShowMessageAsync(string text) => Task.CompletedTask;
        public Task SetPropertyAsync(string name, object? value, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<IReadOnlyList<MpvTrack>> GetTracksAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<MpvTrack>>([]);
        public Task<double?> GetNumberAsync(string name, CancellationToken cancellationToken) => Task.FromResult<double?>(name == "volume" ? Status.Volume : null);
        public Task<string?> GetTextAsync(string name, CancellationToken cancellationToken) =>
            Task.FromResult(name == "metadata/by-key/Lyrics" ? Lyrics : null);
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
