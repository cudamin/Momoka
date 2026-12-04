using System.Text.Json;
using Momoka.Configuration;
using Momoka.LocalMedia;
using Momoka.Shell.Platform;
using Momoka.Shell.Services;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using System.Xml.Linq;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class Program
{
    public static int Main()
    {
        BrowseTests.Register();
        FocusTests.Register();
        ArtworkLifecycleTests.Register();
        LocalLibraryHomeTests.Register();
        LocalLibraryArtworkTests.Register();
        Test("本地库工具栏：居中换行，移除刷新和源目录，按需重试", () =>
        {
            var xml = XDocument.Load(Path.Combine(FindRoot(), "src", "Momoka.Shell", "Views", "LocalLibraryPage.xaml"));
            XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
            XElement Named(string name) => xml.Descendants().Single(element => (string?)element.Attribute(xaml + "Name") == name);
            var toolbar = Named("LocalLibraryToolbar");
            Assert.Equal("WrapRow", toolbar.Name.LocalName);
            Assert.Equal("True", (string?)toolbar.Attribute("CenterRows"));
            Assert.True(ReferenceEquals(Named("LocalLibraryCount").Parent, toolbar));
            Assert.False(toolbar.Descendants().Any(element => (string?)element.Attribute(xaml + "Name")
                is "LocalLibraryRefresh" or "LocalLibraryOpenSource"));
            var retry = Named("LocalLibraryRetry");
            Assert.Equal("Button", retry.Name.LocalName);
            Assert.Equal("OnRetryIncomplete", (string?)retry.Attribute("Click"));
            Assert.True(ReferenceEquals(retry.Parent, toolbar));
            Assert.Equal("重试未完成项", (string?)retry.Attribute("AutomationProperties.Name"));
            Assert.Equal("{x:Bind ViewModel.RetryVisibility, Mode=OneWay}", (string?)retry.Attribute("Visibility"));
        });
        Test("本地库刷新：守卫重复提交、离页与移除", () =>
        {
            using var context = new CommandContext();
            var service = Service();
            var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = 0;
            service.Refresh = id => { Assert.Equal("one", id); calls++; return pending.Task; };
            var page = new LocalLibraryPage();
            page.Attach(new(service, "one", new Launcher()));
            var groups = page.ViewModel.Groups;
            var group = groups.Single();
            _ = page.ViewModel.ReloadAsync();
            _ = page.ViewModel.ReloadAsync();
            Assert.Equal(1, calls);
            Assert.True(page.ViewModel.Busy);
            pending.SetResult();
            context.RunNext();
            Assert.False(page.ViewModel.Busy);
            Assert.True(ReferenceEquals(groups, page.ViewModel.Groups) && ReferenceEquals(group, groups.Single()));
            _ = page.ViewModel.ReloadAsync();
            Assert.Equal(2, calls);
            page.Release();
            _ = page.ViewModel.ReloadAsync();
            Assert.Equal(2, calls);
            page.Attach(new(service, "one", new Launcher()));
            service.Configurations.Clear();
            service.RaiseChanged();
            Assert.False(page.ViewModel.Available);
            Assert.Equal(Microsoft.UI.Xaml.Visibility.Collapsed, LocalLibraryPage.Show(page.ViewModel.Available));
            _ = page.ViewModel.ReloadAsync();
            Assert.Equal(2, calls);
            page.Release();
        });
        Test("本地库作品操作：打开所在目录仅给当前有效目录，离页不启动", () =>
        {
            var directory = Path.Combine(FindRoot(), "artifacts", "local-library-command-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var service = Service();
            service.Configurations[0].SourceDirectory = directory;
            service.Entries[0] = Entry("one", "one-entry", true, directory);
            var launcher = new Launcher();
            var page = new LocalLibraryPage();
            page.Attach(new(service, "one", launcher));
            var group = page.ViewModel.Groups.Single();
            page.ViewModel.OpenLocation(group);
            Assert.Equal(1, launcher.Opens);
            Directory.Delete(directory);
            page.ViewModel.OpenLocation(group);
            Assert.Equal(1, launcher.Opens);
            Assert.True(page.ViewModel.NoticeOpen);
            page.Release();
            page.ViewModel.OpenLocation(group);
            Assert.Equal(1, launcher.Opens);
        });
        Test("本地库命令栏：旧刷新失败不能覆盖重新附加的另一库", () =>
        {
            using var context = new CommandContext();
            var service = Service();
            var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            service.Refresh = _ => pending.Task;
            var page = new LocalLibraryPage();
            page.Attach(new(service, "one", new Launcher()));
            _ = page.ViewModel.ReloadAsync();
            pending.SetException(new IOException("anonymous refresh failure"));
            context.WaitForNext();
            page.Attach(new(service, "two", new Launcher()));
            context.RunNext();
            Assert.Equal("剧集库", page.ViewModel.Title);
            Assert.Equal("two-entry", page.ViewModel.Groups.Single().Id);
            Assert.False(page.ViewModel.Busy || page.ViewModel.NoticeOpen);
            page.Release();
        });
        Test("本地库命令栏：重试未完成项接线守卫重复提交与离页", () =>
        {
            using var context = new CommandContext();
            var service = Service();
            var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = 0;
            service.RetryIncomplete = id => { Assert.Equal("one", id); calls++; return pending.Task; };
            var page = new LocalLibraryPage();
            page.Attach(new(service, "one", new Launcher()));
            page.InvokeRetry();
            page.InvokeRetry();
            Assert.Equal(1, calls);
            Assert.True(page.ViewModel.Busy);
            pending.SetResult();
            context.RunNext();
            Assert.False(page.ViewModel.Busy);
            page.Release();
            page.InvokeRetry();
            Assert.Equal(1, calls);
        });
        Test("本地库VM：仅显示当前库已入库文件，重复通知保留行集合", () =>
        {
            var service = Service();
            using var vm = new LocalLibraryViewModel();
            var actions = new Queue<Action>();
            vm.Attach(service, "one", new Launcher(), action => { actions.Enqueue(action); return true; });
            var groups = vm.Groups;
            var group = groups.Single();
            Assert.Equal("电影库", vm.Title);
            Assert.Equal("1 部作品 · 1 个文件", vm.CountText);
            Assert.False(vm.CanPlay);
            service.RaiseChanged();
            actions.Dequeue()();
            Assert.True(ReferenceEquals(groups, vm.Groups));
            Assert.True(ReferenceEquals(group, vm.Groups.Single()));
        });
        Test("本地库VM：换库后旧队列通知无效，离页退订", () =>
        {
            var service = Service();
            using var vm = new LocalLibraryViewModel();
            var actions = new Queue<Action>();
            bool Dispatch(Action action) { actions.Enqueue(action); return true; }
            vm.Attach(service, "one", new Launcher(), Dispatch);
            service.RaiseChanged();
            vm.Attach(service, "two", new Launcher(), Dispatch);
            Assert.Equal(1, service.Subscribers);
            service.Configurations.Single(config => config.Id == "two").Name = "迟到通知不应改标题";
            actions.Dequeue()();
            Assert.Equal("剧集库", vm.Title);
            vm.Cancel();
            Assert.Equal(0, service.Subscribers);
        });
        Test("本地库VM：属性通知中重入另一库，旧同步不继续覆盖", () =>
        {
            var service = Service();
            using var vm = new LocalLibraryViewModel();
            var reentered = false;
            vm.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName != nameof(vm.Title) || reentered) return;
                reentered = true;
                vm.Attach(service, "two", new Launcher(), action => { action(); return true; });
            };
            vm.Attach(service, "one", new Launcher(), action => { action(); return true; });
            Assert.Equal("剧集库", vm.Title);
            Assert.Equal("two-entry", vm.Groups.Single().Id);
            Assert.Equal(service.Configurations[1].SourceDirectory, vm.SourceDirectory);
            Assert.Equal(1, service.Subscribers);
        });
        Test("本地库VM：不存在的目录不给会创建目录的launcher", () =>
        {
            var service = Service();
            using var vm = new LocalLibraryViewModel();
            var launcher = new Launcher();
            vm.Attach(service, "one", launcher, action => { action(); return true; });
            vm.OpenLocation(vm.Groups.Single());
            Assert.Equal(0, launcher.Opens);
            Assert.True(vm.NoticeOpen);
        });
        Test("本地库VM：加载状态通知中取消，不启动旧刷新", () =>
        {
            var service = Service();
            var refreshes = 0;
            service.Refresh = _ => { refreshes++; return Task.CompletedTask; };
            using var vm = new LocalLibraryViewModel();
            vm.Attach(service, "one", new Launcher(), action => { action(); return true; });
            vm.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(vm.Busy) && vm.Busy) vm.Cancel(); };
            var task = vm.ReloadAsync();
            Assert.True(task.IsCompletedSuccessfully);
            Assert.Equal(0, refreshes);
            Assert.False(vm.Busy);
        });
        Test("本地库作品卡：封面已看与收藏按作品写入索引，失败不改卡片", () =>
        {
            var service = Service();
            using var vm = new LocalLibraryViewModel();
            vm.Attach(service, "one", new Launcher(), action => { action(); return true; });
            var group = vm.Groups.Single();
            var calls = new List<(string Library, string GroupKey, bool? Watched, bool? Favorite)>();
            service.SetUserState = (library, key, watched, favorite, episodeEntryId) =>
            {
                calls.Add((library, key, watched, favorite));
                return true;
            };
            Assert.False(group.Watched || group.Favorite);

            vm.ToggleWatchedAsync(group);
            Assert.True(group.Watched);
            vm.ToggleFavoriteAsync(group);
            Assert.True(group.Favorite);
            Assert.Equal(2, calls.Count);
            Assert.Equal("one", calls[0].Library);
            Assert.Equal(LocalMediaEntryArtwork.GroupKey(group.Entries[0]), calls[0].GroupKey);
            Assert.True(calls[0].Watched == true && calls[0].Favorite is null, "已看只写已看");
            Assert.True(calls[1].Favorite == true && calls[1].Watched is null, "收藏只写收藏");

            service.SetUserState = (_, _, _, _, _) => false;
            vm.ToggleWatchedAsync(group);
            Assert.True(group.Watched, "索引没有接受时卡片不能自己翻状态");
        });
        Test("本地库作品卡：索引里的已看收藏刷新后同一张卡跟着变", () =>
        {
            var service = Service();
            using var vm = new LocalLibraryViewModel();
            vm.Attach(service, "one", new Launcher(), action => { action(); return true; });
            var group = vm.Groups.Single();
            Assert.False(group.Watched || group.Favorite);

            service.Entries[0] = service.Entries[0] with { Watched = true, Favorite = true };
            service.RaiseChanged();

            Assert.True(ReferenceEquals(group, vm.Groups.Single()), "状态变化不应重建作品卡");
            Assert.True(group.Watched && group.Favorite);
            Assert.Equal(Microsoft.UI.Xaml.Visibility.Visible, group.WatchedVisibility);
            Assert.Equal(Microsoft.UI.Xaml.Visibility.Visible, group.FavoriteVisibility);
        });
        Test("本地库作品卡：封面三颗操作与更多菜单接线", () =>
        {
            var xml = XDocument.Load(Path.Combine(FindRoot(), "src", "Momoka.Shell", "Views", "LocalLibraryPage.xaml"));
            XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            var buttons = xml.Descendants(xaml + "Button")
                .Where(button => (string?)button.Attribute("Click") is "OnGroupWatched" or "OnGroupFavorite" or "OnGroupMore")
                .ToArray();
            Assert.Equal(3, buttons.Length, "封面应有已看、收藏、更多三颗");
            foreach (var button in buttons)
            {
                Assert.Equal("{x:Bind}", (string?)button.Attribute("Tag"));
                Assert.Equal("{StaticResource LocalCardActionStyle}", (string?)button.Attribute("Style"));
            }
            var surface = xml.Descendants(xaml + "ItemContainer")
                .Single(grid => (string?)grid.Attribute("PointerEntered") == "OnGroupPointerEntered");
            Assert.Equal("OnGroupPointerExited", (string?)surface.Attribute("PointerExited"));
            Assert.Equal("OnGroupGotFocus", (string?)surface.Attribute("GotFocus"));
            Assert.Equal("OnGroupLostFocus", (string?)surface.Attribute("LostFocus"));
            Assert.Equal("OnGroupContextRequested", (string?)surface.Attribute("ContextRequested"));
            Assert.Equal("{x:Bind}", (string?)surface.Attribute("Tag"));
            Assert.NotNull(surface.Descendants(xaml + "Border")
                .SingleOrDefault(border => (string?)border.Attribute(x + "Name") == "GroupHoverShade"), "缺少悬停遮罩");
            Assert.NotNull(surface.Descendants(xaml + "StackPanel")
                .SingleOrDefault(panel => (string?)panel.Attribute(x + "Name") == "GroupActions"), "缺少封面操作组");
            var page = File.ReadAllText(Path.Combine(FindRoot(), "src", "Momoka.Shell", "Views", "LocalLibraryPage.xaml.cs"));
            Assert.True(page.Contains("new MenuFlyout()", StringComparison.Ordinal) && page.Contains("menu.ShowAt(anchor)", StringComparison.Ordinal),
                "更多必须开出菜单");
            Assert.True(page.Contains("remove.Click += OnGroupRemove", StringComparison.Ordinal));
            Assert.True(page.Contains("delete.Click += OnGroupDelete", StringComparison.Ordinal));
            Assert.True(page.Contains("ViewModel.UseConfirm(ConfirmDialog.ForLibrary(this))", StringComparison.Ordinal));
        });
        Test("本地库键盘：焦点进入显示操作，移至后代或移开鼠标仍保留，焦点离卡后收起", () =>
        {
            var page = new LocalLibraryPage();
            var root = new Microsoft.UI.Xaml.XamlRoot();
            var surface = new Microsoft.UI.Xaml.FrameworkElement { XamlRoot = root };
            var actions = new Microsoft.UI.Xaml.FrameworkElement { Parent = surface };
            var button = new Microsoft.UI.Xaml.FrameworkElement { Parent = actions };
            var shade = new Microsoft.UI.Xaml.UIElement();
            surface.Names["GroupActions"] = actions;
            surface.Names["GroupHoverShade"] = shade;
            Microsoft.UI.Xaml.Input.FocusManager.Focused[root] = surface;
            try
            {
                page.InvokeGroupFocus(surface);
                Assert.Equal(Microsoft.UI.Xaml.Visibility.Visible, actions.Visibility);
                Assert.Equal(1d, actions.Opacity);
                Assert.True(shade.Opacity > 0);
                Microsoft.UI.Xaml.Input.FocusManager.Focused[root] = button;
                page.InvokeGroupLostFocus(surface);
                page.InvokeGroupPointerExited(surface);
                Assert.Equal(Microsoft.UI.Xaml.Visibility.Visible, actions.Visibility, "焦点在后代按钮时不能收起操作");
                Microsoft.UI.Xaml.Input.FocusManager.Focused[root] = new Microsoft.UI.Xaml.FrameworkElement();
                page.InvokeGroupPointerEntered(surface);
                page.InvokeGroupLostFocus(surface);
                Assert.Equal(Microsoft.UI.Xaml.Visibility.Visible, actions.Visibility, "仍悬停的卡片保留按钮");
                page.InvokeGroupPointerExited(surface);
                Assert.Equal(Microsoft.UI.Xaml.Visibility.Collapsed, actions.Visibility);
                Assert.Equal(0d, actions.Opacity);
                Assert.Equal(0d, shade.Opacity);
            }
            finally { Microsoft.UI.Xaml.Input.FocusManager.Focused.Remove(root); page.Release(); }
        });
        Test("本地库键盘菜单：上下文请求打开同一套删除菜单并进入确认", () =>
        {
            var service = Service();
            var page = new LocalLibraryPage();
            page.Attach(new(service, "one", new Launcher()));
            var group = page.ViewModel.Groups.Single();
            var confirmations = 0;
            var deletions = 0;
            service.PrepareRemovalHandler = (id, entries, deleteSourceFiles, scope) =>
            {
                Assert.True(deleteSourceFiles);
                return RemovalRequest(id, entries, deleteSourceFiles, scope);
            };
            service.DeleteHandler = (_, _) => { deletions++; return Task.FromResult(new LocalMediaFileDeletionResult([])); };
            ConfirmDialog.Handler = (title, _, primary) =>
            {
                Assert.Equal("删除本地文件", title);
                Assert.Equal("永久删除", primary);
                confirmations++;
                return Task.FromResult(false);
            };
            try
            {
                page.InvokeMore(group);
                var moreTexts = Microsoft.UI.Xaml.Controls.MenuFlyout.LastShown!.Items
                    .OfType<Microsoft.UI.Xaml.Controls.MenuFlyoutItem>().Select(item => item.Text).ToArray();
                Assert.True(page.InvokeGroupContext(group));
                var context = Microsoft.UI.Xaml.Controls.MenuFlyout.LastShown!;
                Assert.True(moreTexts.SequenceEqual(context.Items.OfType<Microsoft.UI.Xaml.Controls.MenuFlyoutItem>().Select(item => item.Text)));
                context.Items.OfType<Microsoft.UI.Xaml.Controls.MenuFlyoutItem>().Single(item => item.Text == "删除本地文件").RaiseClick();
                Assert.Equal(1, confirmations);
                Assert.Equal(0, deletions);
            }
            finally { ConfirmDialog.Handler = null; page.Release(); }
        });
        Test("本地库更多菜单：真实菜单删除项进入确认，取消时不发起文件删除", async () =>
        {
            var service = Service();
            var directory = service.Configurations.Single(item => item.Id == "one").SourceDirectory;
            service.Entries[0] = AtPath(Entry("one", "one-entry", true, directory, "Action"),
                Path.Combine(directory, "Action.2026.mkv"));
            var page = new LocalLibraryPage();
            page.Attach(new(service, "one", new Launcher()));
            var group = page.ViewModel.Groups.Single(item => item.Title == "Action");
            var preparedForDelete = false;
            var deleteCalls = 0;
            var confirmations = 0;
            service.PrepareRemovalHandler = (id, entries, deleteSourceFiles, scope) =>
            {
                preparedForDelete = deleteSourceFiles;
                return RemovalRequest(id, entries, deleteSourceFiles);
            };
            service.DeleteHandler = (_, _) =>
            {
                deleteCalls++;
                return Task.FromResult(new LocalMediaFileDeletionResult([]));
            };
            ConfirmDialog.Handler = (title, _, primary) =>
            {
                Assert.Equal("删除本地文件", title);
                Assert.Equal("永久删除", primary);
                confirmations++;
                return Task.FromResult(false);
            };
            try
            {
                page.InvokeMore(group);
                var menu = Microsoft.UI.Xaml.Controls.MenuFlyout.LastShown;
                Assert.NotNull(menu);
                var delete = menu!.Items.OfType<Microsoft.UI.Xaml.Controls.MenuFlyoutItem>()
                    .Single(item => item.Text == "删除本地文件");
                delete.RaiseClick();
                Assert.True(preparedForDelete, "菜单项应进入文件删除路径");
                Assert.Equal(1, confirmations);
                Assert.Equal(0, deleteCalls, "取消确认不得调用删除执行层");
                Assert.True(page.ViewModel.Groups.Any(item => item.Title == "Action"));
            }
            finally
            {
                ConfirmDialog.Handler = null;
                page.Release();
            }
        });
        Test("本地库单集菜单：补全仅处理选中单集并随状态隐藏", () =>
        {
            var service = Service();
            var config = service.Configurations[0];
            config.ContentType = LocalMediaLibraryType.Series;
            var first = Entry("one", "episode-1", true, config.SourceDirectory, "Series", (int)LocalMediaType.Episode) with { Complete = false };
            var second = first with { Id = "episode-2" };
            service.Entries.Clear();
            service.Entries.AddRange([first, second]);
            var page = new LocalLibraryPage();
            page.Attach(new(service, "one", new Launcher()));
            page.ViewModel.SelectBrowseTab("episodes");
            var calls = 0;
            service.RetryEntryMetadata = (id, key, entry, token) =>
            {
                Assert.Equal("one", id);
                Assert.Equal(LocalMediaEntryArtwork.GroupKey(first), key);
                Assert.Equal(first.Id, entry);
                Assert.False(token.IsCancellationRequested);
                calls++;
                service.Entries[0] = first with { Complete = true };
                return Task.FromResult(1);
            };
            try
            {
                page.InvokeMore(page.ViewModel.Groups.Single(group => group.Id == first.Id));
                Microsoft.UI.Xaml.Controls.MenuFlyout.LastShown!.Items.OfType<Microsoft.UI.Xaml.Controls.MenuFlyoutItem>()
                    .Single(item => item.Text == "补全缺失元数据").RaiseClick();
                Assert.Equal(1, calls);
                Assert.True(page.ViewModel.NoticeOpen);
                Assert.Equal(Microsoft.UI.Xaml.Controls.InfoBarSeverity.Success, page.ViewModel.NoticeSeverity);
                Assert.True(page.ViewModel.Groups.Single(group => group.Id == second.Id).Incomplete);

                page.InvokeMore(page.ViewModel.Groups.Single(group => group.Id == first.Id));
                Assert.False(Microsoft.UI.Xaml.Controls.MenuFlyout.LastShown!.Items.OfType<Microsoft.UI.Xaml.Controls.MenuFlyoutItem>()
                    .Any(item => item.Text == "补全缺失元数据"));
            }
            finally { page.Release(); }
        });
        Test("本地库作品移出：确认前列出整部剧集并保留文件", async () =>
        {
            var service = Service();
            var directory = service.Configurations.Single(item => item.Id == "one").SourceDirectory;
            service.Entries.Clear();
            service.Entries.Add(Entry("one", "episode-1", true, directory, "Series", (int)LocalMediaType.Episode, "100"));
            service.Entries.Add(Entry("one", "episode-2", true, directory, "Series", (int)LocalMediaType.Episode, "100"));
            var series = new LocalLibraryPage();
            series.Attach(new(service, "one", new Launcher()));
            var group = series.ViewModel.Groups.Single(item => item.Title == "Series");
            var prepared = false;
            var executed = false;
            string? title = null;
            string? message = null;
            string? primary = null;
            service.PrepareRemovalHandler = (id, entries, deleteSourceFiles, scope) =>
            {
                Assert.Equal("one", id);
                Assert.False(deleteSourceFiles);
                Assert.Equal(2, entries.Count);
                prepared = true;
                return RemovalRequest(id, entries);
            };
            service.RemoveHandler = (request, _) =>
            {
                executed = true;
                service.Entries.RemoveAll(entry => request.Entries.Any(item => item.Id == entry.Id));
                service.RaiseChanged();
                return Task.FromResult(new LocalMediaRemovalResult(request.Entries.Select(entry =>
                    new LocalMediaRemovalItemResult(entry.Id, entry.Source.Path, true, "视频和元数据保留")).ToArray()));
            };
            ConfirmDialog.Handler = (dialogTitle, dialogMessage, dialogPrimary) =>
            {
                title = dialogTitle;
                message = dialogMessage;
                primary = dialogPrimary;
                return Task.FromResult(true);
            };
            try
            {
                await series.ViewModel.RemoveGroupAsync(group);
                Assert.True(prepared && executed);
                Assert.Equal("移出媒体库", title);
                Assert.Contains("Series", message);
                Assert.Contains("之后刷新也不会自动重新加入", message);
                Assert.Equal("移出", primary);
                Assert.False(series.ViewModel.Groups.Any(item => item.Title == "Series"));
                Assert.False(series.ViewModel.NoticeOpen);
            }
            finally
            {
                ConfirmDialog.Handler = null;
                series.Release();
            }
        });
        Test("本地库单集菜单：移出与永久删除只确认和提交选中第二集", async () =>
        {
            foreach (var delete in new[] { false, true })
            {
                var service = Service();
                var configuration = service.Configurations.Single(item => item.Id == "one");
                configuration.ContentType = LocalMediaLibraryType.Series;
                var directory = configuration.SourceDirectory;
                service.Entries.Clear();
                for (var episode = 1; episode <= 2; episode++)
                {
                    var entry = AtPath(Entry("one", "episode-" + episode, true, directory, "Series", (int)LocalMediaType.Episode, "100"),
                        Path.Combine(directory, $"Series.S01E{episode:00}.mkv"));
                    service.Entries.Add(entry with
                    {
                        Metadata = entry.Metadata with
                        { Season = 1, Episode = episode, EpisodeTitle = "Episode " + episode }
                    });
                }
                var page = new LocalLibraryPage();
                page.Attach(new(service, "one", new Launcher()));
                page.ViewModel.SelectBrowseTab("episodes");
                var second = page.ViewModel.Groups.Single(group => group.Entries.Single().Id == "episode-2");
                var confirmations = 0;
                var executions = 0;
                service.PrepareRemovalHandler = (id, entries, deleteSourceFiles, scope) =>
                {
                    Assert.Equal(delete, deleteSourceFiles);
                    Assert.Equal(LocalMediaRemovalScope.Episode, scope);
                    Assert.Equal("episode-2", entries.Single().Id);
                    return RemovalRequest(id, entries, deleteSourceFiles, scope);
                };
                void Remove(LocalMediaRemovalRequest request)
                {
                    Assert.Equal(LocalMediaRemovalScope.Episode, request.Scope);
                    Assert.Equal("episode-2", request.Entries.Single().Id);
                    executions++;
                    service.Entries.RemoveAll(entry => request.Entries.Any(item => item.Id == entry.Id));
                }
                service.RemoveHandler = (request, _) =>
                {
                    Remove(request);
                    return Task.FromResult(new LocalMediaRemovalResult([new("episode-2", second.Entries[0].Source.Path, true, "")]));
                };
                service.DeleteHandler = (request, _) =>
                {
                    Remove(request);
                    return Task.FromResult(new LocalMediaFileDeletionResult([new("episode-2", second.Entries[0].Source.Path, true, true, "")]));
                };
                ConfirmDialog.Handler = (_, message, _) =>
                {
                    confirmations++;
                    Assert.Contains("Episode 2", message);
                    Assert.False(message.Contains("Episode 1", StringComparison.Ordinal));
                    return Task.FromResult(true);
                };
                try
                {
                    if (delete) await page.ViewModel.DeleteGroupFilesAsync(second);
                    else await page.ViewModel.RemoveGroupAsync(second);
                    Assert.Equal(1, confirmations);
                    Assert.Equal(1, executions);
                    Assert.Equal("episode-1", service.Entries.Single().Id);
                    Assert.Equal("episode-1", page.ViewModel.Groups.Single().Entries.Single().Id);
                }
                finally { ConfirmDialog.Handler = null; page.Release(); }
            }
        });
        Test("本地库作品移出：取消确认时不执行且保留条目", async () =>
        {
            var service = Service();
            var directory = service.Configurations.Single(item => item.Id == "one").SourceDirectory;
            service.Entries[0] = Entry("one", "one-entry", true, directory, "Action");
            var page = new LocalLibraryPage();
            page.Attach(new(service, "one", new Launcher()));
            var group = page.ViewModel.Groups.Single(item => item.Title == "Action");
            var executed = false;
            service.PrepareRemovalHandler = (id, entries, deleteSourceFiles, scope) =>
            {
                Assert.Equal("one", id);
                Assert.False(deleteSourceFiles);
                return RemovalRequest(id, entries);
            };
            service.RemoveHandler = (_, _) => { executed = true; return Task.FromResult(new LocalMediaRemovalResult([])); };
            ConfirmDialog.Handler = (_, _, _) => Task.FromResult(false);
            try
            {
                await page.ViewModel.RemoveGroupAsync(group);
                Assert.False(executed);
                Assert.True(page.ViewModel.Groups.Any(item => item.Title == "Action"));
                Assert.False(page.ViewModel.NoticeOpen);
            }
            finally
            {
                ConfirmDialog.Handler = null;
                page.Release();
            }
        });
        Test("本地库作品移出：执行失败仍显示原条目", async () =>
        {
            var service = Service();
            var directory = service.Configurations.Single(item => item.Id == "one").SourceDirectory;
            service.Entries[0] = Entry("one", "one-entry", true, directory, "Action");
            var page = new LocalLibraryPage();
            page.Attach(new(service, "one", new Launcher()));
            var group = page.ViewModel.Groups.Single(item => item.Title == "Action");
            service.PrepareRemovalHandler = (id, entries, deleteSourceFiles, scope) =>
            {
                Assert.False(deleteSourceFiles);
                return RemovalRequest(id, entries);
            };
            service.RemoveHandler = (_, _) => Task.FromException<LocalMediaRemovalResult>(new IOException("索引未保存，作品仍留在媒体库中。"));
            ConfirmDialog.Handler = (_, _, _) => Task.FromResult(true);
            try
            {
                await page.ViewModel.RemoveGroupAsync(group);
                Assert.True(page.ViewModel.Groups.Any(item => item.Title == "Action"));
                Assert.True(page.ViewModel.NoticeOpen);
                Assert.Contains("索引未保存", page.ViewModel.NoticeMessage);
            }
            finally
            {
                ConfirmDialog.Handler = null;
                page.Release();
            }
        });
        Test("本地库删除：确认列出整剧视频并逐集提交，成功后刷新并提示", async () =>
        {
            var service = Service();
            var directory = service.Configurations.Single(item => item.Id == "one").SourceDirectory;
            var first = AtPath(Entry("one", "episode-1", true, directory, "Series", (int)LocalMediaType.Episode, "100"),
                Path.Combine(directory, "Series.S01E01.mkv"));
            var second = AtPath(Entry("one", "episode-2", true, directory, "Series", (int)LocalMediaType.Episode, "100"),
                Path.Combine(directory, "Series.S01E02.mkv"));
            service.Entries.Clear();
            service.Entries.Add(first);
            service.Entries.Add(second);
            var page = new LocalLibraryPage();
            page.Attach(new(service, "one", new Launcher()));
            var group = page.ViewModel.Groups.Single(item => item.Title == "Series");
            string? title = null;
            string? message = null;
            string? primary = null;
            var prepared = false;
            var deleted = false;
            service.PrepareRemovalHandler = (id, entries, deleteSourceFiles, scope) =>
            {
                Assert.Equal("one", id);
                Assert.True(deleteSourceFiles);
                Assert.Equal(2, entries.Count);
                Assert.True(entries.Select(entry => entry.Id).ToHashSet().SetEquals([first.Id, second.Id]));
                prepared = true;
                return RemovalRequest(id, entries, deleteSourceFiles: true);
            };
            service.DeleteHandler = (request, _) =>
            {
                Assert.True(request.DeleteSourceFiles);
                Assert.Equal(2, request.Entries.Count);
                Assert.True(request.Entries.Select(entry => entry.Id).ToHashSet().SetEquals([first.Id, second.Id]));
                deleted = true;
                service.Entries.RemoveAll(entry => request.Entries.Any(item => item.Id == entry.Id));
                service.RaiseChanged();
                return Task.FromResult(new LocalMediaFileDeletionResult(request.Entries.Select(entry =>
                    new LocalMediaFileDeletionItemResult(entry.Id, entry.Source.Path, true, true, "视频已删除，元数据保留")).ToArray()));
            };
            ConfirmDialog.Handler = (dialogTitle, dialogMessage, dialogPrimary) =>
            {
                title = dialogTitle;
                message = dialogMessage;
                primary = dialogPrimary;
                return Task.FromResult(true);
            };
            try
            {
                await page.ViewModel.DeleteGroupFilesAsync(group);
                Assert.True(prepared && deleted);
                Assert.Equal("删除本地文件", title);
                Assert.Equal("永久删除", primary);
                Assert.Contains("Series", message);
                Assert.Contains("Series.S01E01.mkv", message);
                Assert.Contains("Series.S01E02.mkv", message);
                Assert.Contains("此操作无法撤销", message);
                Assert.Contains("NFO、海报和其他元数据会保留", message);
                Assert.False(page.ViewModel.Groups.Any(item => item.Title == "Series"), "成功后应按服务通知刷新掉整部剧");
                Assert.True(page.ViewModel.NoticeOpen);
                Assert.Equal(Microsoft.UI.Xaml.Controls.InfoBarSeverity.Success, page.ViewModel.NoticeSeverity);
                Assert.Contains("已永久删除 2 个视频文件", page.ViewModel.NoticeMessage);
            }
            finally
            {
                ConfirmDialog.Handler = null;
                page.Release();
            }
        });
        Test("本地库删除：取消确认不调用删除服务且保留作品卡", async () =>
        {
            var service = Service();
            var directory = service.Configurations.Single(item => item.Id == "one").SourceDirectory;
            service.Entries[0] = AtPath(Entry("one", "one-entry", true, directory, "Action"),
                Path.Combine(directory, "Action.2026.mkv"));
            var page = new LocalLibraryPage();
            page.Attach(new(service, "one", new Launcher()));
            var group = page.ViewModel.Groups.Single(item => item.Title == "Action");
            var deleteCalls = 0;
            service.PrepareRemovalHandler = (id, entries, deleteSourceFiles, scope) =>
            {
                Assert.True(deleteSourceFiles);
                return RemovalRequest(id, entries, deleteSourceFiles: true);
            };
            service.DeleteHandler = (_, _) =>
            {
                deleteCalls++;
                return Task.FromResult(new LocalMediaFileDeletionResult([]));
            };
            ConfirmDialog.Handler = (_, _, _) => Task.FromResult(false);
            try
            {
                await page.ViewModel.DeleteGroupFilesAsync(group);
                Assert.Equal(0, deleteCalls);
                Assert.True(page.ViewModel.Groups.Any(item => item.Title == "Action"));
                Assert.False(page.ViewModel.NoticeOpen);
            }
            finally
            {
                ConfirmDialog.Handler = null;
                page.Release();
            }
        });
        Test("本地库删除：部分失败显示逐文件错误并保留待核对作品卡", async () =>
        {
            var service = Service();
            var directory = service.Configurations.Single(item => item.Id == "one").SourceDirectory;
            service.Entries[0] = AtPath(Entry("one", "one-entry", true, directory, "Action"),
                Path.Combine(directory, "Action.2026.mkv"));
            var page = new LocalLibraryPage();
            page.Attach(new(service, "one", new Launcher()));
            var group = page.ViewModel.Groups.Single(item => item.Title == "Action");
            service.PrepareRemovalHandler = (id, entries, deleteSourceFiles, scope) =>
            {
                Assert.True(deleteSourceFiles);
                return RemovalRequest(id, entries, deleteSourceFiles: true);
            };
            service.DeleteHandler = (request, _) => Task.FromResult(new LocalMediaFileDeletionResult([
                new(request.Entries.Single().Id, request.Entries.Single().Source.Path, false, true, "访问被拒绝，文件仍保留。")
            ]));
            ConfirmDialog.Handler = (_, _, _) => Task.FromResult(true);
            try
            {
                await page.ViewModel.DeleteGroupFilesAsync(group);
                Assert.True(page.ViewModel.Groups.Any(item => item.Title == "Action"), "未确认删除完成的作品卡必须保留");
                Assert.True(page.ViewModel.NoticeOpen);
                Assert.Equal(Microsoft.UI.Xaml.Controls.InfoBarSeverity.Error, page.ViewModel.NoticeSeverity);
                Assert.Contains("Action.2026.mkv", page.ViewModel.NoticeMessage);
                Assert.Contains("访问被拒绝，文件仍保留。", page.ViewModel.NoticeMessage);
            }
            finally
            {
                ConfirmDialog.Handler = null;
                page.Release();
            }
        });
        return Run();
    }

    private static LocalLibraryCoordinator Service()
    {
        var service = new LocalLibraryCoordinator();
        var missing = Path.Combine(Path.GetTempPath(), "momoka-missing-local-library-" + Guid.NewGuid().ToString("N"));
        service.Configurations.Add(new LocalMediaLibrarySettings { Id = "one", Name = "电影库", SourceDirectory = missing });
        service.Configurations.Add(new LocalMediaLibrarySettings { Id = "two", Name = "剧集库", SourceDirectory = missing + "-two" });
        service.Entries.Add(Entry("one", "one-entry", true, missing));
        service.Entries.Add(Entry("one", "failed", false, missing));
        service.Entries.Add(Entry("two", "two-entry", true, missing));
        return service;
    }

    private static LocalMediaRemovalRequest RemovalRequest(string libraryId, IReadOnlyList<LocalMediaLibraryEntry> entries,
        bool deleteSourceFiles = false, LocalMediaRemovalScope scope = LocalMediaRemovalScope.Work)
    {
        var snapshotType = typeof(LocalMediaRemovalRequest).Assembly.GetType("Momoka.LocalMedia.LocalMediaRemovalSnapshot", throwOnError: true)!;
        var constructorFlags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
        var snapshots = Array.CreateInstance(snapshotType, entries.Count);
        for (var index = 0; index < entries.Count; index++)
            snapshots.SetValue(Activator.CreateInstance(snapshotType, constructorFlags, null,
                [entries[index].Id, entries[index].Source.Path, entries[index].Source.RootPath], null), index);
        return (LocalMediaRemovalRequest)Activator.CreateInstance(typeof(LocalMediaRemovalRequest), constructorFlags, null,
            [libraryId, entries, snapshots, deleteSourceFiles, scope], null)!;
    }

    private static LocalMediaLibraryEntry AtPath(LocalMediaLibraryEntry entry, string path) => entry with
    {
        Source = new LocalMediaSource(path, entry.Source.Length, entry.Source.LastWriteTimeUtc),
        TargetPath = path
    };

    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) return directory.FullName;
        throw new InvalidOperationException("当前测试不在Momoka工作树内");
    }

    // 使用Core正式JSON模型，避免fixture猜它是record构造器还是可变对象。
    private static LocalMediaLibraryEntry Entry(string library, string id, bool inLibrary, string directory,
        string title = "Movie", int mediaType = 0, string mediaId = "1")
        => JsonSerializer.Deserialize<LocalMediaLibraryEntry>(JsonSerializer.Serialize(new
        {
            Id = id,
            LibraryId = library,
            TargetPath = Path.Combine(directory, "Movie.mkv"),
            Source = new { RootPath = directory, Path = Path.Combine(directory, "Movie.mkv") },
            Metadata = new { Title = title, Year = 2026, MediaType = mediaType, MediaSource = "tmdb", MediaId = mediaId },
            Mode = 0,
            Outputs = inLibrary ? new[] { new { Path = Path.Combine(directory, "Movie.mkv"), Kind = 0, Success = true, Message = "" } } : [],
            AddedAt = DateTimeOffset.UtcNow,
            IsInLibrary = inLibrary,
            Complete = true
        }))!;

    private sealed class Launcher : ISystemLauncher
    {
        internal int Opens { get; private set; }
        public void OpenFolder(string path) => Opens++;
        public void OpenUrl(string url) => throw new InvalidOperationException("本地库不应打开URL");
    }

    // Keep the production async handler's continuation on the test's owner thread, as on WinUI's dispatcher.
    private sealed class CommandContext : SynchronizationContext, IDisposable
    {
        private readonly SynchronizationContext? _previous = Current;
        private readonly System.Collections.Concurrent.ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _queue = new();
        public CommandContext() => SetSynchronizationContext(this);
        public override void Post(SendOrPostCallback callback, object? state) => _queue.Enqueue((callback, state));
        public void WaitForNext() => Assert.True(SpinWait.SpinUntil(() => !_queue.IsEmpty, TimeSpan.FromSeconds(3)),
            "真实刷新续体没有到达受控UI调度边界");
        public void RunNext()
        {
            WaitForNext();
            Assert.True(_queue.TryDequeue(out var work));
            work.Callback(work.State);
        }
        public void Dispose() => SetSynchronizationContext(_previous);
    }
}
