using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls.Primitives;
using Momoka.Playback;
using Momoka.Shell.Views;
using Windows.System;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class MenuInputTests
{
    internal static void Register()
    {
        foreach (var change in new[] { "换片", "重新挂接", "原生文件先切换" })
            Test($"底栏章节：{change}后旧行不能跳转，新行只发送一次 seek", () =>
            {
                var page = new PlayerPage();
                var old = page.OpenChapter();
                if (change == "换片") page.ViewModel.Swap();
                else if (change == "重新挂接") page.Reenter();
                else page.ViewModel.NativeSwapGap();
                old.Invoke();
                Assert.Equal(0, page.ViewModel.Playback.Commands.Count);
                Assert.Equal(0d, page.ViewModel.SeekValue);
                page.ChapterMenu.Hide();

                var fresh = page.OpenChapter();
                fresh.Invoke();
                fresh.Invoke();
                page.ChapterMenu.Hide();
                Assert.True(page.ViewModel.Playback.Commands.Single().SequenceEqual(["seek", "25", "absolute-percent+exact"]));
            });

        Test("底栏章节：取消后送达的点击不能改变播放位置", () =>
        {
            var page = new PlayerPage();
            var old = page.OpenChapter();
            page.ChapterMenu.Hide();
            old.Invoke();
            Assert.Equal(0, page.ViewModel.Playback.Commands.Count);
            Assert.Equal(0d, page.ViewModel.SeekValue);
        });

        Test("底栏章节：同片重开后旧行作废，新行可以跳转", () =>
        {
            var page = new PlayerPage();
            var old = page.OpenChapter();
            page.ChapterMenu.Hide();
            var fresh = page.OpenChapter();
            old.Invoke();
            Assert.Equal(0, page.ViewModel.Playback.Commands.Count);
            fresh.Invoke();
            page.ChapterMenu.Items[0].Invoke();
            Assert.Equal(1, page.ViewModel.Playback.Commands.Count);
            Assert.Equal(250d, page.ViewModel.SeekValue);
        });

        Test("底栏章节：按钮折叠后改以底栏定位，按钮恢复后重新使用按钮", () =>
        {
            var page = new PlayerPage();
            page.ChapterButton.Visibility = Visibility.Collapsed;
            page.OpenChapter();
            Assert.True(ReferenceEquals(page.Bar, page.ChapterAnchor));
            page.ChapterMenu.Hide();
            page.ChapterButton.Visibility = Visibility.Visible;
            page.OpenChapter();
            Assert.True(ReferenceEquals(page.ChapterButton, page.ChapterAnchor));
            page.ChapterMenu.Hide();
            Assert.Equal(0, page.ViewModel.Playback.Commands.Count);
        });

        Test("底栏菜单：所有固定入口共用显隐和按键归属，手势保持独立", () =>
        {
            var page = new PlayerPage();
            page.HoldTimeline(true);
            foreach (var menu in new FlyoutBase[] { page.ChapterMenu, page.EpisodeMenu, page.VersionMenu,
                page.BitrateMenu, page.AudioMenu, page.SubtitleMenu, page.SpeedWheelFlyout, page.KeyboardSpeedMenu })
            {
                var before = page.RenderCount;
                menu.Show();
                Assert.True(page.RenderCount > before);
                Assert.Equal(new ChromeState(true, false, false), page.Presented);
                Assert.False(page.FallbackKey(VirtualKey.Space));
                menu.Hide();
                Assert.Equal(new ChromeState(true, true, true), page.Presented);
            }
            page.HoldTimeline(false);
            Assert.True(page.FallbackKey(VirtualKey.Space));
        });

        Test("底栏菜单：键盘倍速接替轮盘，章节接手后旧倍速行失效，关闭才归还 F1", () =>
        {
            var page = new PlayerPage();
            var selections = 0;
            page.SpeedWheelFlyout.Show();
            var speed = page.OpenSpeedRow(() => selections++);
            page.SpeedWheelFlyout.Hide();
            page.TickPastGrace();
            Assert.Equal(new ChromeState(true, false, false), page.Presented);
            page.PreviewKey(VirtualKey.F1);
            Assert.Equal(1, page.FocusedDefaults);
            Assert.Equal(0, page.ViewModel.AdditionalActions.Count);

            var chapter = page.OpenChapter();
            speed.Invoke();
            Assert.Equal(0, selections);
            page.KeyboardSpeedMenu.Hide();
            Assert.False(page.FallbackKey(VirtualKey.F1));
            chapter.Invoke();
            Assert.True(page.ViewModel.Playback.Commands.Single().SequenceEqual(["seek", "25", "absolute-percent+exact"]));
            page.ChapterMenu.Hide();
            Assert.True(page.FallbackKey(VirtualKey.F1));
            Assert.True(page.ViewModel.AdditionalActions.SequenceEqual(["open-shortcuts"]));
        });

        Test("底栏菜单：键盘倍速重开、换片与重入使旧选择失效，新选择只提交一次", () =>
        {
            var page = new PlayerPage();
            var selections = 0;
            var old = page.OpenSpeedRow(() => selections++);
            page.KeyboardSpeedMenu.Hide();
            var current = page.OpenSpeedRow(() => selections++);
            page.KeyboardSpeedMenu.NotifyClosed();
            Assert.False(page.FallbackKey(VirtualKey.Space));
            old.Invoke();
            Assert.Equal(0, selections);
            page.ViewModel.NativeSwapGap();
            current.Invoke();
            Assert.Equal(0, selections);
            page.Reenter();
            Assert.False(page.KeyboardSpeedMenu.IsOpen);
            var fresh = page.OpenSpeedRow(() => selections++);
            fresh.Invoke();
            fresh.Invoke();
            Assert.Equal(1, selections);
            page.KeyboardSpeedMenu.Hide();
        });

        Test("底栏菜单：重复收起只关闭一次键盘倍速，重新打开后可以再次关闭", () =>
        {
            var page = new PlayerPage();
            var closed = 0;
            page.KeyboardSpeedMenu.Closed += (_, _) => closed++;
            page.KeyboardSpeedMenu.Show();
            page.Reenter();
            page.Reenter();
            Assert.Equal(1, closed);
            Assert.False(page.KeyboardSpeedMenu.IsOpen);
            page.KeyboardSpeedMenu.Show();
            page.Reenter();
            Assert.Equal(2, closed);
            Assert.False(page.KeyboardSpeedMenu.IsOpen);
        });

        Test("底栏菜单：码率接替版本菜单，重入后迟到的码率关闭不影响新弹幕面板", () =>
        {
            var page = new PlayerPage();
            page.VersionMenu.Show();
            page.BitrateMenu.Show();
            page.VersionMenu.Hide();
            page.TickPastGrace();
            Assert.Equal(new ChromeState(true, false, false), page.Presented);
            page.PreviewKey(VirtualKey.Space);
            Assert.Equal(1, page.FocusedDefaults);
            Assert.False(page.FallbackKey(VirtualKey.Space));
            Assert.Equal(0, page.Actions.Count);

            page.Reenter();
            Assert.False(page.BitrateMenu.IsOpen);
            var panel = new DanmakuPanel();
            var menu = page.OpenDanmaku(panel);
            page.BitrateMenu.NotifyClosed();
            Assert.Equal(0, panel.CloseCount);
            Assert.False(page.FallbackKey(VirtualKey.Space));
            menu.Hide();
            Assert.Equal(1, panel.CloseCount);
            Assert.True(page.FallbackKey(VirtualKey.Space));
            Assert.True(page.Actions.SequenceEqual(["toggle-pause"]));
        });

        Test("底栏菜单：弹幕与常驻菜单交接，迟到关闭不会释放新面板", () =>
        {
            var page = new PlayerPage();
            var first = new DanmakuPanel();
            var old = page.OpenDanmaku(first);
            page.SubtitleMenu.Show();
            old.Hide();
            Assert.Equal(1, first.CloseCount);
            Assert.False(page.FallbackKey(VirtualKey.Space));
            var second = new DanmakuPanel();
            page.OpenDanmaku(second);
            page.SubtitleMenu.Hide();
            old.NotifyClosed();
            Assert.False(page.FallbackKey(VirtualKey.Space));
            Assert.Equal(0, second.CloseCount);
            page.Reenter();
            Assert.Equal(1, second.CloseCount);
            Assert.True(page.FallbackKey(VirtualKey.Space));
        });

        Test("底栏菜单：重入释放旧菜单，迟到关闭不影响右键菜单", () =>
        {
            var page = new PlayerPage();
            page.EpisodeMenu.Show();
            page.Reenter();
            Assert.False(page.EpisodeMenu.IsOpen);
            page.PictureMenuOpen = true;
            page.EpisodeMenu.NotifyClosed();
            Assert.False(page.Presented.Any);
            Assert.False(page.FallbackKey(VirtualKey.Space));
            page.PictureMenuOpen = false;
            Assert.True(page.FallbackKey(VirtualKey.Space));
        });

        Test("底栏菜单：旧版本菜单迟关，章节菜单仍保留底栏并接收按键", () =>
        {
            var page = new PlayerPage();
            page.VersionMenu.Show();
            page.OpenChapter();
            page.VersionMenu.Hide();
            page.TickPastGrace();
            Assert.True(page.State.Bar);
            Assert.False(page.FallbackKey(VirtualKey.Space));
            page.PreviewKey(VirtualKey.Space);
            Assert.Equal(0, page.Actions.Count);
            page.ChapterMenu.Hide();
            Assert.True(page.FallbackKey(VirtualKey.Space));
            Assert.True(page.Actions.SequenceEqual(["toggle-pause"]));
        });

        Test("底栏菜单：同一个弹层重开后，上一轮关闭通知不能归还快捷键", () =>
        {
            var page = new PlayerPage();
            page.AudioMenu.Show();
            page.AudioMenu.Hide();
            page.AudioMenu.Show();
            page.AudioMenu.NotifyClosed();
            Assert.False(page.FallbackKey(VirtualKey.Space));
            page.AudioMenu.Hide();
            Assert.True(page.FallbackKey(VirtualKey.Space));
        });
    }
}
