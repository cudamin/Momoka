using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls.Primitives;
using Momoka.Playback;
using Momoka.Shell.Interop;
using Momoka.Shell.Views;
using Windows.System;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class Program
{
    private static int Main()
    {
        ServiceBoundaryTests.Register();
        ResizeFreezeTests.Register();
        RegisterNoticeShortcuts();
        PinPointerPressTests.Register();
        MenuInputTests.Register();
        Test("R11-001 首次UI发布后仍归同播放场次，拖边恢复", () =>
        {
            var page = new PlayerPage();
            page.Begin();
            page.ViewModel.FirstPublish();
            Complete(page.Release());
            Assert.True(page.Pauses.SequenceEqual([true, false]));
        });
        foreach (var change in new[] { "swap", "gap", "stop" })
            Test("R11-001 换片与停止拒绝恢复旧暂停 " + change, () =>
            {
                var page = new PlayerPage();
                page.Begin();
                if (change == "swap") page.ViewModel.Swap();
                else if (change == "gap") page.ViewModel.NativeSwapGap();
                else page.ViewModel.Stop();
                Complete(page.Release());
                Assert.True(page.Pauses.SequenceEqual([true]));
            });
        Test("R11-001 原本暂停不发恢复", () =>
        {
            var paused = new PlayerPage(); paused.ViewModel.Paused = true; paused.Begin(); Complete(paused.Release());
            Assert.Equal(0, paused.Pauses.Count);
        });
        Test("R11-001 在飞冻结先确认暂停，再恢复，慢命令不反序", () =>
        {
            var page = new PlayerPage(); var pending = new TaskCompletionSource();
            page.ViewModel.Playback.PendingPause = pending;
            page.Begin();
            var release = page.Release();
            _ = Task.Delay(500).ContinueWith(_ => pending.SetResult(), CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            Complete(release);
            Assert.True(page.Pauses.SequenceEqual([true, false]));
        });
        Test("R11-001 暂停被拒绝不向影片补发恢复", () =>
        {
            var page = new PlayerPage(); page.ViewModel.Playback.RejectPause = true;
            page.Begin(); Complete(page.Release()); Assert.Equal(0, page.Pauses.Count);
        });
        foreach (var key in new[] { VirtualKey.Up, VirtualKey.Down, VirtualKey.PageUp, VirtualKey.PageDown })
            Test("R11-004 统计开启才处理按键，关闭恢复原动作 " + key, () =>
            {
                var page = new PlayerPage(); page.ViewModel.Playback.Scrollable = "true";
                Complete(page.Key(key)); Assert.Equal(0, page.Actions.Count); Assert.Equal(1, page.ViewModel.Playback.Commands.Count);
                page.ViewModel.Playback.Scrollable = "false";
                Complete(page.Key(key)); Assert.Equal(1, page.Actions.Count);
            });
        Test("R11-004 读取在飞时换片不发送旧滚动或兜底动作", () =>
        {
            var page = new PlayerPage(); var pending = new TaskCompletionSource<string?>();
            page.ViewModel.Playback.PendingRead = pending;
            var key = page.Key(VirtualKey.Down);
            page.ViewModel.Swap(); pending.SetResult("true"); Complete(key);
            Assert.Equal(0, page.ViewModel.Playback.Commands.Count); Assert.Equal(0, page.Actions.Count);
        });
        Test("播放暂停每次独立按下执行一次，自动重复不会反复切换", () =>
        {
            var page = new PlayerPage { FocusedElement = new ButtonBase { FocusState = FocusState.Pointer } };
            page.PreviewKey(VirtualKey.Space);
            page.PreviewKey(VirtualKey.Space, repeated: true);
            page.ReleasePreviewKey(VirtualKey.Space);
            page.PreviewKey(VirtualKey.Space);
            Assert.True(page.Actions.SequenceEqual(["toggle-pause", "toggle-pause"]), string.Join(",", page.Actions));
            Assert.Equal(0, page.FocusedDefaults);
            Assert.True(page.ViewModel.Playback.PauseTransitions.SequenceEqual([true, false]),
                "两次按下应在后端分别暂停并恢复，此时 UI 暂停镜像尚未刷新");
        });
        Test("暂停改绑到统计滚动键后，统计可长按滚动，关闭统计时仅首次切换暂停", () =>
        {
            var page = new PlayerPage();
            page.ViewModel.ShortcutBindings["toggle-pause"] = "PageUp";
            page.ViewModel.Playback.Scrollable = "true";
            page.PreviewKey(VirtualKey.PageUp, extended: true);
            page.PreviewKey(VirtualKey.PageUp, repeated: true, extended: true);
            Assert.Equal(2, page.ViewModel.Playback.Commands.Count);
            Assert.Equal(0, page.Actions.Count);

            page.ViewModel.Playback.Scrollable = "false";
            page.PreviewKey(VirtualKey.PageUp, extended: true);
            page.PreviewKey(VirtualKey.PageUp, repeated: true, extended: true);
            Assert.True(page.Actions.SequenceEqual(["toggle-pause"]));
            Assert.True(page.ViewModel.Playback.PauseTransitions.SequenceEqual([true]));
        });
        Test("键盘聚焦按钮时空格保留原生点击，显式改绑可接管", () =>
        {
            var page = new PlayerPage { FocusedElement = new ButtonBase { FocusState = FocusState.Keyboard } };
            page.PreviewKey(VirtualKey.Space);
            Assert.Equal(0, page.Actions.Count);
            Assert.Equal(1, page.FocusedDefaults);
            page.ViewModel.ShortcutBindings["chapter-next"] = "Space";
            page.PreviewKey(VirtualKey.Space);
            Assert.True(page.Actions.SequenceEqual(["chapter-next"]));
            Assert.Equal(1, page.FocusedDefaults);
        });
        Test("焦点从按钮移到进度条后仍逐次快进快退并收到松键", () =>
        {
            var page = new PlayerPage { FocusedElement = new ButtonBase { FocusState = FocusState.Keyboard } };
            page.PreviewKey(VirtualKey.Right, extended: true);
            page.SeekSlider.FocusState = FocusState.Keyboard;
            page.FocusedElement = page.SeekSlider;
            page.PreviewKey(VirtualKey.Right, repeated: true, extended: true);
            page.ReleasePreviewKey(VirtualKey.Right, extended: true);
            page.PreviewKey(VirtualKey.Left, extended: true);
            page.ReleasePreviewKey(VirtualKey.Left, extended: true);
            Assert.True(page.ViewModel.SeekPresses.SequenceEqual([
                ("seek-forward", (int)VirtualKey.Right, false),
                ("seek-forward", (int)VirtualKey.Right, true),
                ("seek-backward", (int)VirtualKey.Left, false)]));
            Assert.True(page.ViewModel.SeekReleases.SequenceEqual([(int)VirtualKey.Right, (int)VirtualKey.Left]));
            Assert.Equal(0, page.FocusedDefaults);
        });
        Test("键盘调音量或倍速时原生方向键优先，显式重绑可接管", () =>
        {
            var page = new PlayerPage();
            foreach (var slider in new[] { page.VolumeSlider, page.SpeedSlider })
            {
                slider.FocusState = FocusState.Keyboard;
                page.FocusedElement = slider;
                page.PreviewKey(VirtualKey.Left, extended: true);
            }
            Assert.Equal(0, page.ViewModel.SeekPresses.Count);
            Assert.Equal(2, page.FocusedDefaults);
            page.ViewModel.ShortcutBindings["chapter-next"] = "Left";
            page.PreviewKey(VirtualKey.Left, extended: true);
            Assert.True(page.Actions.SequenceEqual(["chapter-next"]));
            Assert.Equal(2, page.FocusedDefaults);
        });
        Test("播放菜单快捷键按住仅触发一次，菜单关闭后新按键仍可用", () =>
        {
            foreach (var action in new[] { "open-audio-menu", "open-chapter-menu", "open-version-menu", "open-danmaku-menu",
                "open-speed-menu", "open-queue-menu", "open-shortcuts" })
            {
                var page = new PlayerPage();
                page.ViewModel.ShortcutBindings[action] = "F";
                page.PreviewKey(VirtualKey.F);
                page.PreviewKey(VirtualKey.F, repeated: true);
                page.MenuOpen = true;
                page.PreviewKey(VirtualKey.F);
                page.MenuOpen = false;
                Assert.True(page.ViewModel.AdditionalActions.SequenceEqual([action]), action);
                page.PreviewKey(VirtualKey.F);
                Assert.True(page.ViewModel.AdditionalActions.SequenceEqual([action, action]), action);
                Assert.Equal(1, page.FocusedDefaults);
            }
        });
        Test("播放菜单保留快捷键", () =>
        {
            var page = new PlayerPage { MenuOpen = true };
            page.PreviewKey(VirtualKey.Space);
            page.MenuOpen = false;
            page.PictureMenuOpen = true;
            page.PreviewKey(VirtualKey.Left, extended: true);
            page.PictureMenuOpen = false;
            Assert.Equal(0, page.Actions.Count);
            Assert.Equal(0, page.ViewModel.SeekPresses.Count);
            Assert.Equal(2, page.FocusedDefaults);
            page.PreviewKey(VirtualKey.Space);
            Assert.True(page.Actions.SequenceEqual(["toggle-pause"]));
        });
        foreach (var action in new[] { ShortcutCatalog.TakeSkip, ShortcutCatalog.DismissSkip, ShortcutCatalog.DismissNotice })
            Test("提示自定义键先于焦点按钮处理，按住收起后不触发暂停 " + action, () =>
            {
                var page = new PlayerPage { FocusedElement = new ButtonBase { FocusState = FocusState.Keyboard } };
                page.ViewModel.ShortcutBindings[action] = "Space";
                page.ViewModel.SkipOffered = ShortcutCatalog.IsSkipPrompt(action);
                page.NoticeShown = action == ShortcutCatalog.DismissNotice;
                page.PreviewKey(VirtualKey.Space);
                Assert.True(page.Actions.SequenceEqual([action]));
                Assert.Equal(0, page.FocusedDefaults);
                page.PreviewKey(VirtualKey.Space, repeated: true);
                Assert.True(page.Actions.SequenceEqual([action]));
                Assert.Equal(0, page.FocusedDefaults);
                Assert.True(page.ReleasePreviewKey(VirtualKey.Space));
                page.PreviewKey(VirtualKey.Space);
                Assert.True(page.Actions.SequenceEqual([action]));
                Assert.Equal(1, page.FocusedDefaults);
            });
        Test("提示重叠方向键优先于统计与滑条，松手后恢复大步快退", () =>
        {
            var page = new PlayerPage();
            page.FocusedElement = page.SeekSlider;
            page.ViewModel.ShortcutBindings[Momoka.Playback.ShortcutCatalog.DismissSkip] = "Down";
            page.ViewModel.SkipOffered = true;
            page.ViewModel.Playback.Scrollable = "true";
            page.PreviewKey(VirtualKey.Down, extended: true);
            Assert.True(page.Actions.SequenceEqual([Momoka.Playback.ShortcutCatalog.DismissSkip]));
            Assert.Equal(0, page.ViewModel.Playback.Commands.Count);
            Assert.Equal(0, page.FocusedDefaults);
            page.PreviewKey(VirtualKey.Down, repeated: true, extended: true);
            Assert.Equal(0, page.FocusedDefaults);
            Assert.True(page.ReleasePreviewKey(VirtualKey.Down, extended: true));
            page.ViewModel.Playback.Scrollable = "false";
            Complete(page.Key(VirtualKey.Down));
            Assert.True(page.Actions.SequenceEqual([Momoka.Playback.ShortcutCatalog.DismissSkip, "seek-backward-long"]),
                "松手后应恢复 Down 的默认大步快退，音量减小的默认键是 Ctrl+Down");
        });
        Test("提示不可见不抢普通焦点语义，漏松开后新按下解除占用", () =>
        {
            var page = new PlayerPage();
            page.ViewModel.ShortcutBindings[Momoka.Playback.ShortcutCatalog.TakeSkip] = "Space";
            page.PreviewKey(VirtualKey.Space);
            Assert.True(page.Actions.SequenceEqual(["toggle-pause"]));
            Assert.Equal(0, page.FocusedDefaults);
            page.ViewModel.SkipOffered = true;
            page.PreviewKey(VirtualKey.Space);
            page.PreviewKey(VirtualKey.Space);
            Assert.True(page.Actions.SequenceEqual(["toggle-pause", Momoka.Playback.ShortcutCatalog.TakeSkip, "toggle-pause"]));
        });
        Test("按住 Esc 退出全屏后，必须松开再按才停止播放", () =>
        {
            var page = new PlayerPage { Fullscreen = true };
            page.PreviewKey(VirtualKey.Escape);
            Assert.False(page.Fullscreen);
            Assert.True(page.ViewModel.Playback.IsPlaying);
            page.PreviewKey(VirtualKey.Escape, repeated: true);
            Assert.True(page.ViewModel.Playback.IsPlaying);
            page.ReleasePreviewKey(VirtualKey.Escape);
            page.PreviewKey(VirtualKey.Escape);
            Assert.False(page.ViewModel.Playback.IsPlaying);
        });
        Test("按住 F 只切换一次全屏", () =>
        {
            var page = new PlayerPage();
            page.PreviewKey(VirtualKey.F);
            page.PreviewKey(VirtualKey.F, repeated: true);
            Assert.True(page.Fullscreen);
        });
        Test("普通快进改绑到上键仍走长按，统计开启时可滚动", () =>
        {
            var page = new PlayerPage();
            page.ViewModel.ShortcutBindings["seek-forward"] = "Up";
            page.ViewModel.Playback.Scrollable = "false";
            page.PreviewKey(VirtualKey.Up, extended: true);
            page.PreviewKey(VirtualKey.Up, repeated: true, extended: true);
            Assert.True(page.ViewModel.SeekPresses.SequenceEqual([
                ("seek-forward", (int)VirtualKey.Up, false),
                ("seek-forward", (int)VirtualKey.Up, true)]));
            Assert.Equal(0, page.Actions.Count);
            page.ReleasePreviewKey(VirtualKey.Up, extended: true);

            page.ViewModel.SeekPresses.Clear();
            page.ViewModel.Playback.Scrollable = "true";
            page.PreviewKey(VirtualKey.Up, extended: true);
            page.PreviewKey(VirtualKey.Up, repeated: true, extended: true);
            Assert.Equal(2, page.ViewModel.Playback.Commands.Count);
            Assert.Equal(0, page.ViewModel.SeekPresses.Count);
        });
        Test("单独绑定 Ctrl 后，Ctrl+I 只打开播放信息，单独松开 Ctrl 才暂停", () =>
        {
            var page = new PlayerPage();
            page.ViewModel.ShortcutBindings["toggle-pause"] = "Control";
            try
            {
                Momoka.Shell.Interop.Native.CtrlHeld = true;
                page.PreviewKey(VirtualKey.Control);
                page.PreviewKey(VirtualKey.I);
                page.ReleasePreviewKey(VirtualKey.I);
                Momoka.Shell.Interop.Native.CtrlHeld = false;
                page.ReleasePreviewKey(VirtualKey.Control);
                Assert.Equal(0, page.ViewModel.Playback.PauseTransitions.Count);
                Assert.True(page.ViewModel.AdditionalActions.SequenceEqual(["show-playback-info"]));

                Momoka.Shell.Interop.Native.CtrlHeld = true;
                page.PreviewKey(VirtualKey.Control);
                page.PreviewKey(VirtualKey.Control, repeated: true);
                Assert.Equal(0, page.ViewModel.Playback.PauseTransitions.Count);
                Momoka.Shell.Interop.Native.CtrlHeld = false;
                page.ReleasePreviewKey(VirtualKey.Control);
                Assert.True(page.ViewModel.Playback.PauseTransitions.SequenceEqual([true]));
            }
            finally
            {
                Momoka.Shell.Interop.Native.CtrlHeld = false;
            }
        });
        Test("窗口兜底的未绑定按键也能取消 Ctrl 单键", () =>
        {
            var page = new PlayerPage();
            page.ViewModel.ShortcutBindings["toggle-pause"] = "Control";
            page.ViewModel.ShortcutBindings["show-playback-info"] = "";
            try
            {
                Momoka.Shell.Interop.Native.CtrlHeld = true;
                Assert.True(page.FallbackKey(VirtualKey.Control));
                Assert.False(page.FallbackKey(VirtualKey.I));
                Momoka.Shell.Interop.Native.CtrlHeld = false;
                Assert.False(page.FallbackKey(VirtualKey.Control, released: true));
                Assert.Equal(0, page.ViewModel.Playback.PauseTransitions.Count);

                Momoka.Shell.Interop.Native.CtrlHeld = true;
                Assert.True(page.FallbackKey(VirtualKey.Control));
                Momoka.Shell.Interop.Native.CtrlHeld = false;
                Assert.True(page.FallbackKey(VirtualKey.Control, released: true));
                Assert.True(page.ViewModel.Playback.PauseTransitions.SequenceEqual([true]));
            }
            finally
            {
                Momoka.Shell.Interop.Native.CtrlHeld = false;
            }
        });
        Test("松开旧 Ctrl 时，失焦或切换文件后不触发暂停", () =>
        {
            var page = new PlayerPage();
            page.ViewModel.ShortcutBindings["toggle-pause"] = "Control";
            try
            {
                Momoka.Shell.Interop.Native.CtrlHeld = true;
                page.PreviewKey(VirtualKey.Control);
                page.LoseWindowFocus();
                Momoka.Shell.Interop.Native.CtrlHeld = false;
                page.ReleasePreviewKey(VirtualKey.Control);

                Momoka.Shell.Interop.Native.CtrlHeld = true;
                page.PreviewKey(VirtualKey.Control);
                page.ViewModel.NativeSwapGap();
                Momoka.Shell.Interop.Native.CtrlHeld = false;
                page.ReleasePreviewKey(VirtualKey.Control);
                Assert.Equal(0, page.ViewModel.Playback.PauseTransitions.Count);
            }
            finally
            {
                Momoka.Shell.Interop.Native.CtrlHeld = false;
            }
        });
        return Run();
    }

    private static void RegisterNoticeShortcuts()
    {
        Test("按住空格暂停后出现顶部提示，松开重按才会关闭", () =>
        {
            var page = new PlayerPage();
            page.ViewModel.ShortcutBindings[ShortcutCatalog.DismissNotice] = "Space";
            page.PreviewKey(VirtualKey.Space);
            page.NoticeShown = true;
            page.PreviewKey(VirtualKey.Space, repeated: true);
            Assert.True(page.NoticeShown, "自动重复误关了新提示");
            Assert.True(page.Actions.SequenceEqual(["toggle-pause"]));
            page.ReleasePreviewKey(VirtualKey.Space);
            page.PreviewKey(VirtualKey.Space);
            Assert.False(page.NoticeShown);
            Assert.True(page.Actions.SequenceEqual(["toggle-pause", ShortcutCatalog.DismissNotice]));
        });
        Test("关闭提示时长按 Esc 保留全屏和播放，松开再按退出全屏", () =>
        {
            var page = new PlayerPage { Fullscreen = true, NoticeShown = true };
            page.PreviewKey(VirtualKey.Escape);
            Assert.False(page.NoticeShown);
            Assert.True(page.Fullscreen);
            page.PreviewKey(VirtualKey.Escape, repeated: true);
            Assert.True(page.Fullscreen);
            Assert.True(page.ViewModel.Playback.IsPlaying);
            Assert.Equal(0, page.FocusedDefaults);
            Assert.True(page.ReleasePreviewKey(VirtualKey.Escape));
            page.PreviewKey(VirtualKey.Escape);
            Assert.False(page.Fullscreen);
            Assert.True(page.ViewModel.Playback.IsPlaying);
        });
        Test("窗口兜底 Esc 在窗口模式先关提示，再按才停止播放", () =>
        {
            var page = new PlayerPage { NoticeShown = true };
            Assert.True(page.FallbackKey(VirtualKey.Escape));
            Assert.False(page.NoticeShown);
            Assert.True(page.ViewModel.Playback.IsPlaying);
            Assert.True(page.FallbackKey(VirtualKey.Escape, released: true));
            Assert.True(page.FallbackKey(VirtualKey.Escape));
            Assert.False(page.ViewModel.Playback.IsPlaying);
        });
        Test("焦点在提示上只接管关闭提示键，不触发播放器或跳过动作", () =>
        {
            var page = new PlayerPage { NoticeShown = true };
            page.ViewModel.SkipOffered = true;
            page.PreviewKey(VirtualKey.Space, sender: page.Toast);
            page.PreviewKey(VirtualKey.Enter, sender: page.Toast);
            Assert.True(page.NoticeShown);
            Assert.True(page.ViewModel.SkipOffered);
            Assert.Equal(2, page.FocusedDefaults);
            page.PreviewKey(VirtualKey.Escape, sender: page.Toast);
            Assert.False(page.NoticeShown);
            Assert.True(page.ReleasePreviewKey(VirtualKey.Escape, sender: page.Toast));
            page.PreviewKey(VirtualKey.Escape, sender: page.Toast);
            Assert.Equal(3, page.FocusedDefaults);
            Assert.True(page.ViewModel.Playback.IsPlaying);
            Assert.True(page.Actions.SequenceEqual([ShortcutCatalog.DismissNotice]));
        });
        Test("提示显示时菜单仍能接收 Esc", () =>
        {
            var page = new PlayerPage { NoticeShown = true, MenuOpen = true };
            page.PreviewKey(VirtualKey.Escape);
            page.MenuOpen = false;
            page.PictureMenuOpen = true;
            page.PreviewKey(VirtualKey.Escape);
            page.PictureMenuOpen = false;
            Assert.Equal(2, page.FocusedDefaults);
            Assert.True(page.NoticeShown);
            Assert.True(page.ViewModel.Playback.IsPlaying);
            page.PreviewKey(VirtualKey.Escape);
            Assert.False(page.NoticeShown);
        });
        Test("关闭提示、确认跳过、暂停共用空格，每次独立按下只执行一个动作", () =>
        {
            var page = new PlayerPage { NoticeShown = true };
            page.ViewModel.SkipOffered = true;
            page.ViewModel.ShortcutBindings[ShortcutCatalog.DismissNotice] = "Space";
            page.ViewModel.ShortcutBindings[ShortcutCatalog.TakeSkip] = "Space";
            page.PreviewKey(VirtualKey.Space);
            page.PreviewKey(VirtualKey.Space, repeated: true);
            Assert.False(page.NoticeShown);
            Assert.True(page.ViewModel.SkipOffered);
            Assert.True(page.ReleasePreviewKey(VirtualKey.Space));
            page.PreviewKey(VirtualKey.Space);
            Assert.False(page.ViewModel.SkipOffered);
            Assert.True(page.ReleasePreviewKey(VirtualKey.Space));
            Assert.Equal(0, page.ViewModel.Playback.PauseTransitions.Count);
            page.PreviewKey(VirtualKey.Space);
            Assert.True(page.ViewModel.Playback.PauseTransitions.SequenceEqual([true]));
            Assert.True(page.Actions.SequenceEqual([ShortcutCatalog.DismissNotice, ShortcutCatalog.TakeSkip, "toggle-pause"]));
        });
        Test("单独绑定 Ctrl 时只在松开时关闭当前提示，已经消失也不补发暂停", () =>
        {
            var page = new PlayerPage { NoticeShown = true };
            page.ViewModel.ShortcutBindings[ShortcutCatalog.DismissNotice] = "Control";
            page.ViewModel.ShortcutBindings["toggle-pause"] = "Control";
            try
            {
                Native.CtrlHeld = true;
                page.PreviewKey(VirtualKey.Control);
                Assert.True(page.NoticeShown);
                page.NoticeShown = false;
                Native.CtrlHeld = false;
                page.ReleasePreviewKey(VirtualKey.Control);
                Assert.Equal(0, page.Actions.Count);

                page.NoticeShown = true;
                Native.CtrlHeld = true;
                page.PreviewKey(VirtualKey.Control);
                Assert.True(page.NoticeShown);
                Native.CtrlHeld = false;
                Assert.True(page.ReleasePreviewKey(VirtualKey.Control));
                Assert.False(page.NoticeShown);
                Assert.True(page.Actions.SequenceEqual([ShortcutCatalog.DismissNotice]));
                Assert.Equal(0, page.ViewModel.Playback.PauseTransitions.Count);
            }
            finally { Native.CtrlHeld = false; }
        });
    }

    private static void Complete(Task task)
    {
        using var finished = new ManualResetEventSlim();
        _ = task.ContinueWith(_ => finished.Set(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        Assert.True(finished.Wait(TimeSpan.FromSeconds(5)), "匿名UI按键未结束");
        if (task.Exception is { } error) throw error.InnerException!;
    }
}
