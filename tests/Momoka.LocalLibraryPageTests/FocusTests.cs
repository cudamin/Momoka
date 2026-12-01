using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Momoka.Configuration;
using Momoka.LocalMedia;
using Momoka.Shell.Platform;
using Momoka.Shell.Services;
using Momoka.Shell.Views;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class FocusTests
{
    internal static void Register()
    {
        Test("本地库菜单焦点：确认未结束时保留操作，取消后恢复更多并允许再次操作", () =>
        {
            using var card = new Card();
            foreach (var command in new[] { "移出媒体库", "删除本地文件" })
            {
                var pending = new TaskCompletionSource<bool>();
                ConfirmDialog.Handler = (_, _, _) => pending.Task;
                var menu = card.Open();
                var before = card.More.FocusCalls;
                var action = menu.Items.OfType<MenuFlyoutItem>().Single(item => item.Text == command);
                FocusManager.Focused[card.Root] = action;
                card.Page.InvokeGroupLostFocus(card.Surface);
                card.Page.InvokeGroupPointerExited(card.Surface);
                Assert.Equal(Visibility.Visible, card.Actions.Visibility, "原生弹层接管焦点后仍须保留操作层");
                action.RaiseClick();
                menu.Hide();
                Assert.Equal(before, card.More.FocusCalls, "确认仍打开时不能抢回焦点");
                Assert.Equal(Visibility.Visible, card.Actions.Visibility);
                pending.SetResult(false);
                Assert.True(ReferenceEquals(card.More, FocusManager.GetFocusedElement(card.Root)), "取消应恢复到更多按钮");
                Assert.Equal(before + 1, card.More.FocusCalls);
                Assert.Equal(0, card.Writes);
            }
            FocusManager.Focused[card.Root] = new FrameworkElement();
            card.Page.InvokeGroupLostFocus(card.Surface);
            Assert.Equal(Visibility.Collapsed, card.Actions.Visibility, "正常离焦后仍应收起");
        });

        Test("本地库菜单焦点：普通关闭恢复，离页重入和失效卡片拒绝迟到恢复", () =>
        {
            using (var card = new Card())
            {
                var menu = card.Open();
                FocusManager.Focused[card.Root] = new FrameworkElement();
                card.Page.InvokeGroupLostFocus(card.Surface);
                menu.Hide();
                Assert.True(ReferenceEquals(card.More, FocusManager.GetFocusedElement(card.Root)));
            }
            foreach (var invalidate in new[] { "release", "attach", "unload", "replace" })
            {
                using var card = new Card();
                var pending = new TaskCompletionSource<bool>();
                ConfirmDialog.Handler = (_, _, _) => pending.Task;
                var menu = card.Open();
                var action = menu.Items.OfType<MenuFlyoutItem>().Single(item => item.Text == "删除本地文件");
                FocusManager.Focused[card.Root] = action;
                action.RaiseClick();
                menu.Hide();
                var before = card.More.FocusCalls;
                switch (invalidate)
                {
                    case "release": card.Page.Release(); break;
                    case "attach": card.Attach(); break;
                    case "unload": card.Surface.RaiseUnloaded(); break;
                    case "replace": card.Page.ViewModel.Groups.Clear(); break;
                }
                var outside = new FrameworkElement();
                FocusManager.Focused[card.Root] = outside;
                pending.SetResult(false);
                Assert.True(ReferenceEquals(outside, FocusManager.GetFocusedElement(card.Root)), invalidate);
                Assert.Equal(before, card.More.FocusCalls, invalidate);
                Assert.Equal(0, card.Writes);
            }
        });

        Test("本地库菜单焦点：确认异常安全提示且释放操作作用域", () =>
        {
            using var card = new Card();
            var pending = new TaskCompletionSource<bool>();
            ConfirmDialog.Handler = (_, _, _) => pending.Task;
            var menu = card.Open();
            var action = menu.Items.OfType<MenuFlyoutItem>().Single(item => item.Text == "移出媒体库");
            FocusManager.Focused[card.Root] = action;
            action.RaiseClick();
            menu.Hide();
            pending.SetException(new InvalidOperationException("private-path-secret"));
            Assert.True(card.Page.ViewModel.NoticeOpen);
            Assert.Equal("操作失败", card.Page.ViewModel.NoticeTitle);
            Assert.Equal("请刷新媒体库后重试。", card.Page.ViewModel.NoticeMessage);
            Assert.True(ReferenceEquals(card.More, FocusManager.GetFocusedElement(card.Root)));
            Assert.Equal(0, card.Writes);
        });
    }

    private sealed class Card : IDisposable
    {
        internal LocalLibraryCoordinator Service { get; } = new();
        internal LocalLibraryPage Page { get; } = new();
        internal XamlRoot Root { get; } = new();
        internal ItemContainer Surface { get; } = new();
        internal FrameworkElement Actions { get; } = new();
        internal Button More { get; } = new();
        internal int Writes { get; private set; }

        internal Card()
        {
            Service.Configurations.Add(new LocalMediaLibrarySettings
            { Id = "focus", Name = "匿名电影库", SourceDirectory = @"C:anonymous-focus-library", ContentType = LocalMediaLibraryType.Movies });
            var path = @"C:anonymous-focus-librarymovie.mkv";
            Service.Entries.Add(new LocalMediaLibraryEntry("movie", "focus", new LocalMediaSource(path, 1, DateTime.UnixEpoch), path,
                new LocalMediaMetadata("Anonymous Movie", 2026, LocalMediaType.Movie, "tmdb", "42"), [], DateTimeOffset.UnixEpoch, true, true));
            Service.PrepareRemovalHandler = RemovalRequest;
            Service.RemoveHandler = (_, _) => { Writes++; return Task.FromResult(new LocalMediaRemovalResult([])); };
            Service.DeleteHandler = (_, _) => { Writes++; return Task.FromResult(new LocalMediaFileDeletionResult([])); };
            Page.XamlRoot = Root;
            Surface.XamlRoot = Root;
            Surface.Parent = Page;
            Surface.Names["GroupActions"] = Actions;
            Surface.Names["GroupHoverShade"] = new FrameworkElement();
            Surface.Names["GroupMore"] = More;
            Actions.Parent = Surface;
            More.Parent = Actions;
            More.XamlRoot = Root;
            Attach();
            Surface.Tag = More.Tag = Page.ViewModel.Groups.Single();
            Page.InvokeGroupFocus(Surface);
            Assert.True(More.Focus(FocusState.Keyboard));
        }

        internal void Attach() => Page.Attach(new(Service, "focus", new Launcher()));
        internal MenuFlyout Open()
        {
            Page.InvokeMore(More);
            return MenuFlyout.LastShown!;
        }
        public void Dispose()
        {
            ConfirmDialog.Handler = null;
            Page.Release();
            FocusManager.Focused.Remove(Root);
        }
    }

    private static LocalMediaRemovalRequest RemovalRequest(string libraryId, IReadOnlyList<LocalMediaLibraryEntry> entries,
        bool deleteSourceFiles, LocalMediaRemovalScope scope)
    {
        var snapshotType = typeof(LocalMediaRemovalRequest).Assembly.GetType("Momoka.LocalMedia.LocalMediaRemovalSnapshot", throwOnError: true)!;
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
        var snapshots = Array.CreateInstance(snapshotType, entries.Count);
        for (var index = 0; index < entries.Count; index++)
            snapshots.SetValue(Activator.CreateInstance(snapshotType, flags, null,
                [entries[index].Id, entries[index].Source.Path, entries[index].Source.RootPath], null), index);
        return (LocalMediaRemovalRequest)Activator.CreateInstance(typeof(LocalMediaRemovalRequest), flags, null,
            [libraryId, entries, snapshots, deleteSourceFiles, scope], null)!;
    }

    private sealed class Launcher : ISystemLauncher
    {
        public void OpenFolder(string path) => throw new InvalidOperationException("焦点测试不打开目录");
        public void OpenUrl(string url) => throw new InvalidOperationException("焦点测试不打开 URL");
    }
}
