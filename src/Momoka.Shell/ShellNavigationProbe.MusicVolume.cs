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
        var sliderWheels = 0;
        var panelWheels = 0;
        PointerEventHandler atSlider = (_, _) => sliderWheels++;
        PointerEventHandler atPanel = (_, _) => panelWheels++;
        button.AddHandler(UIElement.PointerWheelChangedEvent, observed, true);
        slider.AddHandler(UIElement.PointerWheelChangedEvent, atSlider, true);
        panel.AddHandler(UIElement.PointerWheelChangedEvent, atPanel, true);
        _root.Children.Add(bar);
        _root.Children.Add(page);
        var pointer = new ShellProbePointer(_window!.Handle);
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
            var titleTarget = ProbeScreenPoint(titlePoint);
            bool HitTitle() => VisualTreeHelper.FindElementsInHostCoordinates(titlePoint, _root).Contains(title);
            Require(HitTitle() && pointer.TryApproachFocus(titleTarget), "页面焦点入口被其他窗口遮挡");
            await UntilAsync(() => pointer.CanFocus(titleTarget), attempts: 20);
            Require(HitTitle() && Native.GetCursorPos(out var titleLanding)
                && VisualTreeHelper.FindElementsInHostCoordinates(BrowsePointerPoint(titleLanding), _root)
                    .OfType<ButtonBase>().FirstOrDefault() == title
                && pointer.CheckFocusPosition(titleTarget, titleLanding) && MusicVolumeInput.Click(), "页面焦点点击未送达");
            await UntilAsync(() => pointer.Holds(titleTarget), 240);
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
            await MoveAwayAsync("音量探针指针移开失败");
            await Task.Delay(160);
            Require(pointer.TryMove(target), "音量按钮指针移动未送达");
            await UntilAsync(PointerAtButton);
            Require(pointer.Pin(target, out _), "音量按钮指针落点不稳定，停止输入");
            Guard();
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

            // 滚轮、展开与收起都走同一鼠标路径。记录展开前的命令数，避免把额外滚轮吞进下一步的基线。
            Require(tooltip.IsOpen, "点击前百分比提示未打开，无法验证点击关闭");
            var beforeOpen = handle.VolumeCommandCount;
            MusicVolumeCapture.ClickVolumeButton(Guard, PointerAtButton, MusicVolumeInput.Click);
            await UntilAsync(() => button.Flyout.IsOpen && slider.IsLoaded && clicks == 1);
            RecordVolume("button-clicked");
            Require(handle.VolumeCommandCount == beforeOpen, "打开音量条时出现额外音量命令");
            Require(slider.Value == 2 && clicks == 1, "原有音量点击入口或同步后的滑杆读数失效");
            expectedClicks = 1;
            Require(!tooltip.IsOpen, "点击音量按钮后百分比悬停提示未关闭");
            ((IRangeValueProvider)new SliderAutomationPeer(slider).GetPattern(PatternInterface.RangeValue)).SetValue(37);
            await UntilAsync(() => vm.Volume == 37 && handle.Status.Volume == 37 && fixture.Settings.Audio.Volume == 37);
            RecordVolume("slider-set");
            CheckSliderSet("实际滑杆控件调到37%");
            await SaveProbeScreenAsync(prefix + "-slider-screen.png", OpenMenuPopups());
            RecordVolume("slider-captured");
            CheckSliderSet("滑杆截图后");
            // 点击展开音量条后，悬停滑杆、百分比读数或音量按钮都应直接滚轮调节，并保持滑杆与读数同步。
            var sliderPoint = ScreenCenter(slider);
            var readoutPoint = ScreenCenter(readout);
            await MovePointerAsync(sliderPoint, () => PointerAt(slider, sliderPoint), "展开音量条后移到滑杆");
            CheckSliderSet("首次向滑杆发送滚轮前");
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
            await MoveAwayAsync("滑杆关闭后移开指针失败");
            await Task.Delay(100);
            Require(pointer.TryMove(target), "滑杆关闭后音量悬停输入未送达");
            await UntilAsync(PointerAtButton);
            await RollAsync(120, 39, "滑杆调整后继续滚轮");
            Guard();
            await MoveAwayAsync("百分比提示移出目标失败");
            await UntilAsync(() => !tooltip.IsOpen);
            trace.Add(new { step = "指针移出关闭提示", tooltip.IsOpen });
            if (fullPage)
            {
                Require(pointer.TryMove(target), "收起前音量悬停输入未送达");
                await UntilAsync(PointerAtButton);
                await RollAsync(120, 41, "收起前音量提示");
                ((IInvokeProvider)new ButtonAutomationPeer(Get<Button>(page, "CollapseButton")).GetPattern(PatternInterface.Invoke)).Invoke();
                await UntilAsync(() => page.Visibility == Visibility.Collapsed && !tooltip.IsOpen);
                trace.Add(new { step = "正常收起入口关闭提示", tooltip.IsOpen });
            }
            Require(await fixture.SettingsService.FlushAsync(), "滑杆确认音量未保存");
            await WritePerformanceEvidenceAsync(prefix + ".json", new
            {
                input = "native SendInput wheel and click, UIA Slider RangeValue over production controls",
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

            async Task SaveVolumeScreenAsync(string name)
            {
                RecordVolume(name + "-before");
                try
                {
                    await MusicVolumeCapture.SaveVolumeScreenAsync(
                        name,
                        () => tooltip.IsOpen ? tooltip : null,
                        () => VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot).Cast<object>(),
                        popup => ((Popup)popup).Child,
                        Guard,
                        (label, popups) => SaveProbeScreenAsync(label, popups.Cast<Popup>().ToArray()),
                        PointerAtButton,
                        ready => UntilAsync(ready));
                }
                finally { RecordVolume(name + "-after"); }
            }

            void CheckSliderSet(string step)
            {
                MusicVolumeCapture.RequireSingleSliderSet(handle.Commands, beforeOpen, 37, step);
                CheckOpenLevel(37, step);
            }

            async Task MoveAwayAsync(string message)
            {
                var away = new NativePoint { X = target.X - 60, Y = target.Y };
                Require(pointer.TryMove(away), message);
                await UntilAsync(() => pointer.Interruption is not null || pointer.Pin(away, out _), attempts: 20);
                Require(pointer.Interruption is null, message);
            }
            async Task MovePointerAsync(NativePoint point, Func<bool> at, string step)
            {
                Require(pointer.TryMove(point, ownedPopup: true), step + "指针移动未送达");
                await UntilAsync(at);
                await Task.Delay(60);
            }
            async Task RollOpenAsync(NativePoint point, FrameworkElement element, int delta, double expected, string step, bool horizontal = false)
            {
                GuardAt(point, element);
                RecordVolume(step + "-before");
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
            void RecordVolume(string phase)
            {
                var found = Native.GetCursorPos(out var position);
                trace.Add(new
                {
                    phase,
                    found,
                    position.X,
                    position.Y,
                    window = Native.WindowFromPoint(position).ToInt64(),
                    foreground = Native.GetForegroundWindow().ToInt64(),
                    wheelEvents,
                    sliderWheels,
                    panelWheels,
                    buttonOwned = pointer.Owns(target),
                    buttonHeld = pointer.Holds(target),
                    tooltip = tooltip.IsOpen,
                    tipPopup = VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot).Any(p => ReferenceEquals(p.Child, tooltip)),
                    commands = handle.VolumeCommandCount,
                    level = handle.Status.Volume,
                    shown = vm.Volume,
                    slider = slider.Value,
                    saved = fixture.Settings.Audio.Volume,
                    readout = readout.Text
                });
            }
            void CheckOpenLevel(double expected, string step)
            {
                var percent = expected.ToString("0", CultureInfo.CurrentCulture) + "%";
                Require(handle.Status.Volume == expected && vm.Volume == expected && fixture.Settings.Audio.Volume == expected,
                    step + "的后端、显示与保存值不一致");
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
                if (!pointer.Holds(point, out var actual, ownedPopup: true)) return false;
                var bounds = element.TransformToVisual(_root).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
                return bounds.Contains(BrowsePointerPoint(actual)) && pointer.CheckPosition(actual);
            }
            void GuardAt(NativePoint point, FrameworkElement element)
            {
                Require(PointerAt(element, point), $"音量弹层未命中 {element.Name} 或指针已被接管，停止输入");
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
                if (!pointer.CheckPosition() || !pointer.Holds(target, out var actual)) return false;
                return VisualTreeHelper.FindElementsInHostCoordinates(BrowsePointerPoint(actual), _root).Contains(button)
                    && pointer.CheckPosition(actual);
            }
            void Guard() => Require(pointer.Owns(target), "音量滚轮目标不是本次前台探针，停止输入");
        }
        catch (Exception error)
        {
            await WritePerformanceEvidenceAsync(prefix + "-failure.json", new
            {
                error = error.ToString(),
                trace,
                wheelEvents,
                sliderWheels,
                panelWheels,
                clicks,
                commands = backend.Handle?.Commands.ToArray(),
                level = backend.Handle?.Status.Volume,
                shown = vm.Volume,
                slider = slider.Value,
                saved = fixture.Settings.Audio.Volume,
                readout = readout.Text,
                foreground = Native.GetForegroundWindow().ToInt64()
            });
            throw;
        }
        finally
        {
            pendingInput?.TrySetResult();
            button.Flyout.Hide();
            tooltip.IsOpen = false;
            button.RemoveHandler(UIElement.PointerWheelChangedEvent, observed);
            slider.RemoveHandler(UIElement.PointerWheelChangedEvent, atSlider);
            panel.RemoveHandler(UIElement.PointerWheelChangedEvent, atPanel);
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
                try { pointer.Dispose(); }
                finally { _window.TopMost = originalTopMost; }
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
            if (arguments is ["seek", var seekText, "absolute"])
            {
                PublishPosition(double.Parse(seekText, CultureInfo.InvariantCulture));
                return true;
            }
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
        public static bool LeftButton(bool down) => SendInput(1,
            [new Input { Mouse = new MouseInput { Flags = down ? 0x0002u : 0x0004u } }], Marshal.SizeOf<Input>()) == 1;

        public static bool RightArrow(bool down) => SendInput(1,
            [new Input { Type = 1, Keyboard = new KeyboardInput
            {
                VirtualKey = (ushort)Windows.System.VirtualKey.Right,
                Flags = down ? 0x0001u : 0x0003u // 扩展方向键，松开时附加 KEYEVENTF_KEYUP。
            } }], Marshal.SizeOf<Input>()) == 1;

        public static bool Click()
        {
            var down = new Input { Mouse = new MouseInput { Flags = 0x0002 } };
            var up = new Input { Mouse = new MouseInput { Flags = 0x0004 } };
            var accepted = SendInput(2, [down, up], Marshal.SizeOf<Input>());
            return ShellProbePointer.CompleteClick(accepted, () => LeftButton(false));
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
        private struct KeyboardInput
        {
            public ushort VirtualKey;
            public ushort ScanCode;
            public uint Flags;
            public uint Time;
            public IntPtr ExtraInfo;
        }
        // Shell 仅支持 x64。INPUT 中的 MOUSEINPUT / KEYBDINPUT 共用同一个 8 字节对齐的联合体。
        [StructLayout(LayoutKind.Explicit)]
        private struct Input
        {
            [FieldOffset(0)] public uint Type;
            [FieldOffset(8)] public MouseInput Mouse;
            [FieldOffset(8)] public KeyboardInput Keyboard;
        }
    }
}
