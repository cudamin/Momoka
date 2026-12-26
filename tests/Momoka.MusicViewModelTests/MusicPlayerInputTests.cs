using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Momoka.Music;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Windows.System;

namespace Momoka.MusicViewModelTests
{
    internal static class MusicPlayerInputTests
    {
        internal static Task ExitAsync() => WithPageAsync(async (page, handle, _) =>
        {
            page.MoreButton.Flyout.IsOpen = page.QueueButton.Flyout.IsOpen = true;
            page.VolumeButton.Flyout.IsOpen = page.VolumeToolTip.IsOpen = true;
            page.BeginExit();
            Require(page.Visibility == Visibility.Visible && !page.IsHitTestVisible && !page.IsTabStop,
                "淡出仍显示时播放页仍可被指针或键盘选中");
            Require(!page.MoreButton.Flyout.IsOpen && !page.QueueButton.Flyout.IsOpen
                && !page.VolumeButton.Flyout.IsOpen && !page.VolumeToolTip.IsOpen, "整页退出后仍保留可交互弹层");
            page.PressPlay();
            page.SeekSlider.Press();
            page.SeekSlider.Release();
            page.SeekSlider.Key();
            Require(handle.Commands.IsEmpty, "迟到的播放或进度输入提交了命令");
            page.Show();
            Require(page.IsHitTestVisible && page.IsTabStop, "退场中断未立即恢复命中");
            page.PressPlay();
            await WaitAsync(() => handle.Commands.Count == 1);
            Require(handle.Commands.Single() is ["cycle", "pause"], "重开后播放按钮未恢复");
        });

        internal static Task ScrubAsync() => WithPageAsync(async (page, handle, fixture) =>
        {
            page.SeekSlider.Press();
            page.SeekSlider.Value = 76;
            handle.Publish(18);
            fixture.Ui.Drain();
            Require(fixture.Music.Position == 10, "拖动时被后端进度覆盖");
            page.BeginExit();
            Require(page.CaptureReleases == 1 && page.SeekSlider.Value == 10, "收起没有释放拖动或还原已确认进度");
            handle.Publish(19);
            fixture.Ui.Drain();
            Require(fixture.Music.Position == 19, "收起后进度仍在等待指针抬起");
            page.Show();
            page.SeekSlider.Release();
            Require(handle.Commands.IsEmpty, "重开后上一轮拖动的抬起发出了跳播");
            page.SeekSlider.Press();
            page.SeekSlider.Value = 42;
            page.SeekSlider.Release();
            await WaitAsync(() => handle.Commands.Count == 1);
            Require(handle.Commands.Single() is ["seek", "42", "absolute"], "新拖动未正常生效");
        });

        internal static Task OtherOwnerAsync() => WithPageAsync((page, handle, fixture) =>
        {
            page.BeginExit();
            var other = fixture.Music.BeginScrub();
            page.BeginExit();
            page.SeekSlider.Cancel();
            handle.Publish(25);
            fixture.Ui.Drain();
            Require(fixture.Music.Position == 10 && page.CaptureReleases == 0, "重复关闭或迟到取消打断了底栏拖动");
            fixture.Music.CancelScrub(other);
            return Task.CompletedTask;
        });

        internal static Task LateBarAsync(bool cancel) => WithPageAsync(async (page, handle, fixture) =>
        {
            page.BeginExit();
            var bar = new MusicPlayerBar(fixture.Music);
            bar.SeekSlider.Press();
            bar.SeekSlider.Value = 76;
            bar.Collapse();
            page.Show();
            page.SeekSlider.Press();
            page.SeekSlider.Value = 42;
            if (cancel) bar.SeekSlider.Cancel();
            else bar.SeekSlider.Release();
            handle.Publish(23);
            fixture.Ui.Drain();
            Require(handle.Commands.IsEmpty, "底栏收起后的旧抬起提交了跳播");
            Require(fixture.Music.Position == 10, "底栏收起后的迟到输入打断整页拖动");
            page.SeekSlider.Release();
            await WaitAsync(() => handle.Commands.Count == 1);
            Require(handle.Commands.Single() is ["seek", "42", "absolute"], "整页接手后没有且仅有一次有效跳播");
        });

        internal static Task HiddenBarAsync() => WithPageAsync(async (page, handle, fixture) =>
        {
            page.BeginExit();
            var bar = new MusicPlayerBar(fixture.Music);
            bar.SeekSlider.Press();
            bar.SeekSlider.Value = 76;
            bar.BeginExit();
            bar.SeekSlider.Key();
            bar.SeekSlider.Press();
            bar.SeekSlider.Release();
            Require(handle.Commands.IsEmpty, "淡出中的底栏仍把输入提交给播放内核");
            Require(bar.SeekSlider.Value == 10 && bar.CaptureReleases == 1, "底栏淡出未立即结束本轮捕获并回填进度");
            handle.Publish(19);
            fixture.Ui.Drain();
            Require(fixture.Music.Position == 19, "底栏淡出后仍阻断后端进度");
            bar.Show();
            bar.SeekSlider.Release();
            Require(handle.Commands.IsEmpty, "淡出被打断后旧抬起仍提交跳播");
            bar.SeekSlider.Down(VirtualKey.Right, 42);
            bar.SeekSlider.Key(VirtualKey.Right);
            await WaitAsync(() => handle.Commands.Count == 1);
            Require(handle.Commands.Single() is ["seek", "42", "absolute"], "底栏重开后键盘控制未恢复");
        });

        internal static Task BarUnloadAsync() => WithPageAsync((page, handle, fixture) =>
        {
            page.BeginExit();
            var bar = new MusicPlayerBar(fixture.Music);
            bar.SeekSlider.Press();
            bar.SeekSlider.Value = 76;
            bar.Unload();
            bar.SeekSlider.Release();
            bar.SeekSlider.Key();
            handle.Publish(20);
            fixture.Ui.Drain();
            Require(handle.Commands.IsEmpty && fixture.Music.Position == 20 && bar.CaptureReleases == 1,
                "底栏卸载后未清理拖动，或仍响应旧输入");
            return Task.CompletedTask;
        });

        internal static Task MixedPointersAsync(bool useBar) => WithPageAsync(async (page, handle, fixture) =>
        {
            if (useBar) page.BeginExit();
            var slider = useBar ? new MusicPlayerBar(fixture.Music).SeekSlider : page.SeekSlider;
            slider.Press(11);
            slider.Value = 76;
            slider.Press(12);
            slider.Release(12);
            slider.Cancel(12);
            handle.Publish(18);
            fixture.Ui.Drain();
            Require(handle.Commands.IsEmpty && fixture.Music.Position == 10, "另一根手指结束了首个指针的拖动");
            slider.Cancel(11);
            slider.Release(11);
            Require(handle.Commands.IsEmpty && slider.Value == 10, "取消后仍提交跳播或未还原进度");
            handle.Publish(19);
            fixture.Ui.Drain();
            Require(fixture.Music.Position == 19, "取消后后端进度仍被冻结");
            slider.Press(11);
            slider.Value = 42;
            slider.Release(11);
            slider.Release(11);
            await WaitAsync(() => handle.Commands.Count == 1);
            Require(handle.Commands.Single() is ["seek", "42", "absolute"], "指针编号复用后新拖动未正常提交");
        });

        internal static Task ReopenAsync(bool useBar) => WithPageAsync(async (page, handle, fixture) =>
        {
            if (useBar) page.BeginExit();
            var bar = useBar ? new MusicPlayerBar(fixture.Music) : null;
            var slider = bar?.SeekSlider ?? page.SeekSlider;
            slider.Press(11);
            slider.Value = 76;
            if (bar is not null) { bar.Collapse(); bar.Show(); }
            else { page.BeginExit(); page.Show(); }
            slider.Press(12);
            slider.Value = 42;
            slider.Cancel(11);
            slider.Release(11);
            handle.Publish(23);
            fixture.Ui.Drain();
            Require(handle.Commands.IsEmpty && fixture.Music.Position == 10 && slider.Value == 42,
                "重开后另一指针迟到的取消或抬起影响了新拖动");
            slider.Release(12);
            await WaitAsync(() => handle.Commands.Count == 1);
            Require(handle.Commands.Single() is ["seek", "42", "absolute"], "重开后的新拖动没有准确跳播");
        });

        internal static Task StrayKeysAsync() => WithPageAsync((page, handle, _) =>
        {
            var slider = page.SeekSlider;
            slider.Value = 10;
            foreach (var key in new[] { VirtualKey.Tab, VirtualKey.Control, VirtualKey.Enter, VirtualKey.Space, VirtualKey.Escape })
            {
                Require(!slider.Down(key), "普通键被播放进度拦截");
                slider.Key(key);
            }
            slider.Key(VirtualKey.Right);
            slider.Down(VirtualKey.Left, 10);
            slider.Key(VirtualKey.Left);
            Require(handle.Commands.IsEmpty, "未调整进度、没有按下或已到边界的按键也触发了跳播");
            return Task.CompletedTask;
        });

        internal static Task RepeatKeyAsync() => WithPageAsync(async (page, handle, fixture) =>
        {
            page.BeginExit();
            var slider = new MusicPlayerBar(fixture.Music).SeekSlider;
            slider.Value = 10;
            slider.Down(VirtualKey.Right, 11);
            slider.Down(VirtualKey.Right, 12);
            slider.Down(VirtualKey.Right, 12);
            handle.Publish(21);
            fixture.Ui.Drain();
            Require(fixture.Music.Position == 10, "长按进度键时后端回填覆盖了键盘调整");
            slider.Key(VirtualKey.Control);
            Require(handle.Commands.IsEmpty, "长按期间松开修饰键触发了跳播");
            slider.Key(VirtualKey.Right);
            slider.Key(VirtualKey.Right);
            await WaitAsync(() => !handle.Commands.IsEmpty);
            Require(handle.Commands.Single() is ["seek", "12", "absolute"], "长按未按最后位置且仅跳播一次");
            handle.Publish(22);
            fixture.Ui.Drain();
            Require(fixture.Music.Position == 22, "键盘调整结束后未恢复进度回填");
        });

        internal static Task DragKeyAsync() => WithPageAsync(async (page, handle, _) =>
        {
            var slider = page.SeekSlider;
            slider.Press();
            slider.Value = 42;
            slider.Down(VirtualKey.Right, 43);
            slider.Key(VirtualKey.Right);
            Require(!slider.Down(VirtualKey.Tab), "拖动期间拦截了 Tab 导航");
            slider.Key(VirtualKey.Tab);
            Require(slider.Value == 42 && handle.Commands.IsEmpty, "拖动中按键修改了指针目标或提前跳播");
            slider.Release();
            await WaitAsync(() => !handle.Commands.IsEmpty);
            Require(handle.Commands.Single() is ["seek", "42", "absolute"], "拖动结束后未按指针位置跳播");
        });

        internal static Task CancelKeyAsync(bool exit) => WithPageAsync(async (page, handle, fixture) =>
        {
            var slider = page.SeekSlider;
            slider.Value = 10;
            slider.Down(VirtualKey.End, 90);
            if (exit) { page.BeginExit(); page.Show(); }
            else slider.Blur();
            slider.Key(VirtualKey.End);
            Require(handle.Commands.IsEmpty && slider.Value == 10, "失焦或退场后旧按键仍跳播或进度未回填");
            handle.Publish(22);
            fixture.Ui.Drain();
            Require(fixture.Music.Position == 22, "取消键盘调整后仍阻断进度回填");
            slider.Down(VirtualKey.Home, 0);
            slider.Key(VirtualKey.Home);
            await WaitAsync(() => !handle.Commands.IsEmpty);
            Require(handle.Commands.Single() is ["seek", "0", "absolute"], "取消后新的键盘调整无法提交");
        });

        internal static Task KeyToDragAsync() => WithPageAsync(async (page, handle, _) =>
        {
            var slider = page.SeekSlider;
            slider.Down(VirtualKey.PageDown, 5);
            slider.Value = 42;
            slider.Press();
            slider.Key(VirtualKey.PageDown);
            Require(slider.Value == 42 && handle.Commands.IsEmpty, "指针接手后旧按键改写了进度或提交命令");
            slider.Release();
            await WaitAsync(() => !handle.Commands.IsEmpty);
            Require(handle.Commands.Single() is ["seek", "42", "absolute"], "指针接手后提交的目标不正确");
        });

        internal static Task LostCaptureAsync(bool queueAccepts) => WithPageAsync((page, handle, fixture) =>
        {
            var slider = page.SeekSlider;
            slider.DispatcherQueue.Accept = queueAccepts;
            slider.Press();
            slider.Value = 75;
            slider.LoseCapture();
            slider.DispatcherQueue.Drain();
            handle.Publish(20);
            fixture.Ui.Drain();
            slider.Release();
            Require(fixture.Music.Position == 20 && slider.Value == 10 && handle.Commands.IsEmpty,
                "捕获丢失且没有正常抬起时进度未恢复，或旧抬起仍跳播");
            return Task.CompletedTask;
        });

        internal static Task CaptureOrderAsync(bool lostFirst) => WithPageAsync(async (page, handle, fixture) =>
        {
            var slider = page.SeekSlider;
            slider.Press();
            slider.Value = 42;
            if (lostFirst) slider.LoseCapture();
            slider.Release();
            if (!lostFirst) slider.LoseCapture();
            await WaitAsync(() => !handle.Commands.IsEmpty);
            Require(handle.Commands.Single() is ["seek", "42", "absolute"], "正常释放与捕获丢失交错时未正确跳播");
            slider.Press();
            slider.Value = 62;
            slider.LoseCapture(2);
            slider.DispatcherQueue.Drain();
            handle.Publish(20);
            fixture.Ui.Drain();
            Require(fixture.Music.Position == 10 && slider.Value == 62, "旧捕获回调干扰了同编号的新拖动");
            slider.Cancel();
            handle.Publish(21);
            fixture.Ui.Drain();
            Require(handle.Commands.Count == 1 && fixture.Music.Position == 21, "取消新拖动后未恢复进度");
        });

        internal static Task RecaptureAsync() => WithPageAsync(async (page, handle, fixture) =>
        {
            var slider = page.SeekSlider;
            slider.Press();
            slider.Value = 75;
            slider.LoseCapture();
            // 队列尚未执行，已收到鼠标下一次明确的按下。原生滑杆已将目标移到点击处。
            slider.Value = 42;
            slider.Press();
            slider.DispatcherQueue.Drain();
            handle.Publish(20);
            fixture.Ui.Drain();
            Require(fixture.Music.Position == 10 && slider.Value == 42, "上一轮捕获丢失撤销了鼠标新按下");
            slider.Release();
            await WaitAsync(() => !handle.Commands.IsEmpty);
            Require(handle.Commands.Single() is ["seek", "42", "absolute"], "重新捕获后未提交新目标");
        });

        internal static Task TrackKeyAsync() => WithPageAsync(async (page, _, fixture) =>
        {
            page.SeekSlider.Down(VirtualKey.PageUp, 75);
            var second = fixture.Music.PlayAsync(fixture.Track("next"));
            await WaitAsync(() => fixture.Backend.Handles.Length == 2);
            var next = fixture.Backend.Handles[1];
            await next.Listening.Task;
            next.Publish(11);
            fixture.Ui.Drain();
            Require(fixture.Music.Position == 11, "旧键仍按着时新曲进度被冻结");
            page.SeekSlider.Key(VirtualKey.PageUp);
            Require(next.Commands.IsEmpty, "上一首的键盘抬起给新歌发出了跳播");
            next.Publish(22);
            fixture.Ui.Drain();
            Require(fixture.Music.Position == 22, "旧按键结束后新歌进度仍被冻结");
            await fixture.Music.StopAsync();
            await second;
        });

        internal static Task TrackPointerAsync(bool repeat) => WithPageAsync(async (page, handle, fixture) =>
        {
            var slider = page.SeekSlider;
            slider.Press(7);
            slider.Value = 78;
            if (repeat) fixture.Music.SetRepeat(MusicRepeat.One);
            handle.End();
            await WaitAsync(() => fixture.Backend.Handles.Length == 2);
            var next = fixture.Backend.Handles[1];
            await next.Listening.Task;
            next.Publish(11);
            fixture.Ui.Drain();
            Require(fixture.Music.Title == (repeat ? "closing" : "automatic") && fixture.Music.Position == 11,
                "自然换曲后的进度仍在等待旧指针松开");
            slider.Release(7);
            Require(next.Commands.IsEmpty, "自然换曲后提交了上一轮的跳播");
            slider.Press(8);
            slider.Value = 33;
            slider.Release(8);
            await WaitAsync(() => !next.Commands.IsEmpty);
            Require(next.Commands.Single() is ["seek", "33", "absolute"], "自然换曲后新拖动没有生效");
        }, queue: true);

        internal static Task OverlapAsync(bool cancel) => WithPageAsync(async (page, handle, fixture) =>
        {
            var bar = new MusicPlayerBar(fixture.Music);
            bar.SeekSlider.Press(1);
            bar.SeekSlider.Value = 78;
            page.SeekSlider.Press(2);
            page.SeekSlider.Value = 43;
            if (cancel) bar.SeekSlider.Cancel(1);
            else bar.SeekSlider.Release(1);
            handle.Publish(18);
            fixture.Ui.Drain();
            Require(handle.Commands.IsEmpty && fixture.Music.Position == 10,
                "底栏旧拖动结束时撤销了整页接手的拖动或提交了旧值");
            page.SeekSlider.Release(2);
            await WaitAsync(() => !handle.Commands.IsEmpty);
            Require(handle.Commands.Single() is ["seek", "43", "absolute"], "交接后未按整页目标唯一跳播");
        });

        internal static Task TrackRepeatKeyAsync() => WithPageAsync(async (page, _, fixture) =>
        {
            var slider = page.SeekSlider;
            slider.Down(VirtualKey.Right, 71);
            var second = fixture.Music.PlayAsync(fixture.Track("next"));
            await WaitAsync(() => fixture.Backend.Handles.Length == 2);
            var next = fixture.Backend.Handles[1];
            await next.Listening.Task;
            next.Publish(11);
            fixture.Ui.Drain();
            // 单向绑定更新后，只有新的原生步进能够重新接手。
            slider.Value = 11;
            slider.Down(VirtualKey.Right, 12);
            next.Publish(15);
            fixture.Ui.Drain();
            slider.Key(VirtualKey.Right);
            Require(fixture.Music.Position == 11 && next.Commands.SingleOrDefault() is ["seek", "12", "absolute"],
                "换曲后仍沿用旧按键的播放代次，或提交了上一首的目标");
            await fixture.Music.StopAsync();
            await second;
        });

        private static async Task WithPageAsync(Func<MusicPlayerPage, Handle, Fixture, Task> run, bool queue = false)
        {
            await using var fixture = new Fixture();
            var first = fixture.Track("closing");
            var playing = fixture.Music.PlayAsync(first, queue ? [first, fixture.Track("automatic")] : null);
            await WaitAsync(() => fixture.Backend.Handles.Length == 1);
            var handle = fixture.Backend.Handles.Single();
            await handle.Listening.Task;
            handle.Publish(10);
            fixture.Ui.Drain();
            Require(fixture.Music.Position == 10, "初始进度未装入");
            var page = new MusicPlayerPage(fixture.Music);
            page.Show();
            await run(page, handle, fixture);
            await fixture.Music.StopAsync();
            await playing;
        }

        private static async Task WaitAsync(Func<bool> ready)
        {
            for (var i = 0; i < 500 && !ready(); i++) await Task.Delay(5);
            Require(ready(), "未收到匿名播放后端的响应");
        }

        private static void Require(bool value, string message)
        {
            if (!value) throw new InvalidOperationException(message);
        }
    }
}

namespace Microsoft.UI.Xaml.Input
{
    public sealed class PointerRoutedEventArgs(uint id)
    {
        public Pointer Pointer { get; } = new(id);
    }
    public sealed record Pointer(uint PointerId);
    public delegate void KeyEventHandler(object sender, KeyRoutedEventArgs args);
    public delegate void PointerEventHandler(object sender, PointerRoutedEventArgs args);
}

namespace Microsoft.UI.Xaml
{
    public class DependencyObject
    {
        internal List<DependencyObject> Children { get; } = [];
    }

    public class UIElement : DependencyObject
    {
        internal const int PointerPressedEvent = 1, PointerReleasedEvent = 2, PointerCanceledEvent = 3;
        internal const int VisibilityProperty = 4, IsHitTestVisibleProperty = 5;
        internal const int PointerCaptureLostEvent = 6, KeyDownEvent = 7, KeyUpEvent = 8;
        private readonly Dictionary<int, Action<object, int>> _callbacks = [];
        internal List<uint> PointerCaptures { get; } = [];
        internal int Releases { get; private set; }
        internal void ReleasePointerCaptures() { PointerCaptures.Clear(); Releases++; }
        internal void RegisterPropertyChangedCallback(int id, Action<object, int> callback) => _callbacks.Add(id, callback);
        internal Visibility Visibility
        {
            get;
            set { field = value; _callbacks.GetValueOrDefault(VisibilityProperty)?.Invoke(this, VisibilityProperty); }
        } = Visibility.Visible;
        internal bool IsHitTestVisible
        {
            get;
            set { field = value; _callbacks.GetValueOrDefault(IsHitTestVisibleProperty)?.Invoke(this, IsHitTestVisibleProperty); }
        } = true;
    }

    public class FrameworkElement : UIElement
    {
        internal event Action<object, RoutedEventArgs>? Unloaded;
        internal bool IsLoaded { get; private set; } = true;
        internal void Unload() { IsLoaded = false; Unloaded?.Invoke(this, new()); }
    }
}

namespace Microsoft.UI.Xaml.Media
{
    internal static partial class VisualTreeHelper
    {
        internal static int GetChildrenCount(DependencyObject owner) => owner.Children.Count;
        internal static DependencyObject GetChild(DependencyObject owner, int index) => owner.Children[index];
    }
}

namespace Microsoft.UI.Xaml.Controls
{
    internal sealed class Slider : FrameworkElement
    {
        private readonly Dictionary<int, PointerEventHandler> _handlers = [];
        internal UIElement Thumb { get; } = new();
        internal Slider() => Children.Add(Thumb);
        private readonly Dictionary<int, KeyEventHandler> _keys = [];
        internal event Action<object, KeyRoutedEventArgs>? KeyUp;
        internal event Action<object, KeyRoutedEventArgs>? PreviewKeyDown;
        internal event Action<object, RoutedEventArgs>? LostFocus;
        internal InputQueue DispatcherQueue { get; } = new();
        internal void AddHandler(int id, KeyEventHandler handler, bool handledToo)
        {
            if (handledToo) _keys.Add(id, handler);
        }
        internal double Value { get; set; }
        internal void AddHandler(int id, PointerEventHandler handler, bool handledToo) => _handlers.Add(id, handler);
        internal void Press(uint id = 1)
        {
            if (Thumb.PointerCaptures.Count == 0) Thumb.PointerCaptures.Add(id);
            _handlers[PointerPressedEvent](this, new(id));
        }
        internal void Release(uint id = 1)
        {
            Thumb.PointerCaptures.Remove(id);
            _handlers[PointerReleasedEvent](this, new(id));
        }
        internal void Cancel(uint id = 1) => _handlers[PointerCanceledEvent](this, new(id));
        internal void LoseCapture(uint id = 1)
        {
            Thumb.PointerCaptures.Remove(id);
            _handlers.GetValueOrDefault(PointerCaptureLostEvent)?.Invoke(this, new(id));
        }
        internal bool Down(VirtualKey key, double? nativeValue = null)
        {
            var args = new KeyRoutedEventArgs { Key = key };
            PreviewKeyDown?.Invoke(this, args);
            var blocked = args.Handled;
            // 原生 Slider 在实例 KeyDown 前调整 Value，并将按键标为已处理。
            if (!blocked && nativeValue is { } value) { Value = value; args.Handled = true; }
            _keys.GetValueOrDefault(KeyDownEvent)?.Invoke(this, args);
            return blocked;
        }
        internal void Key(VirtualKey key = VirtualKey.Right)
        {
            var args = new KeyRoutedEventArgs { Key = key };
            KeyUp?.Invoke(this, args);
            _keys.GetValueOrDefault(KeyUpEvent)?.Invoke(this, args);
        }
        internal void Blur() => LostFocus?.Invoke(this, new());
    }

    internal sealed class InputQueue
    {
        private readonly Queue<Action> _pending = [];
        internal bool Accept { get; set; } = true;
        internal bool TryEnqueue(Action work)
        {
            if (!Accept) return false;
            _pending.Enqueue(work);
            return true;
        }
        internal void Drain() { while (_pending.TryDequeue(out var work)) work(); }
    }
}

namespace Momoka.Shell.Views
{
    // 两个控件共享生产滑杆处理和播放 VM，WinUI 边界模拟底栏淡出、收起、卸载和模板捕获。
    internal sealed class MusicPlayerBar : FrameworkElement
    {
        internal Slider SeekSlider { get; } = new();
        internal int CaptureReleases => SeekSlider.Thumb.Releases;
        internal MusicPlayerBar(MusicPlaybackViewModel model) => _ = new MusicSeekInput(this, SeekSlider, () => model);
        internal void BeginExit() => IsHitTestVisible = false;
        internal void Collapse() { Visibility = Visibility.Collapsed; BeginExit(); }
        internal void Show() { Visibility = Visibility.Visible; IsHitTestVisible = true; }
    }

    public sealed partial class MusicPlayerPage : FrameworkElement
    {
        private readonly bool _attached = true;
        private MusicPlaybackViewModel ViewModel { get; }
        internal MusicPlayerPage(MusicPlaybackViewModel model)
        {
            ViewModel = model;
            Visibility = Visibility.Collapsed;
            AttachSeekInput();
        }
        internal bool IsTabStop { get; private set; } = true;
        internal int CaptureReleases => SeekSlider.Thumb.Releases;
        internal Slider SeekSlider { get; } = new();
        internal InputButton VolumeButton { get; } = new();
        internal InputButton MoreButton { get; } = new();
        internal InputButton QueueButton { get; } = new();
        internal InputFlyout VolumeToolTip { get; } = new();
        internal void Show() => BeginInput();
        internal void BeginExit() => EndInput();
        internal void PressPlay() => OnPlay(this, new());

        internal sealed class InputButton { internal InputFlyout Flyout { get; } = new(); }
        internal sealed class InputFlyout
        {
            internal bool IsOpen { get; set; }
            internal void Hide() => IsOpen = false;
        }
    }
}
