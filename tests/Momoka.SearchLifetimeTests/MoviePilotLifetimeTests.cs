using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media.Imaging;
using Momoka.Diagnostics;
using Momoka.MoviePilot;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;

namespace Momoka.Tests;

internal static class MoviePilotLifetimeTests
{
    internal static void Register(List<(string Name, Func<Task> Run)> cases)
    {
        void Test(string name, Func<Task> run) => cases.Add(("PERF-01 " + name, run));
        Test("热门和搜索海报保留各自的解码尺寸、失败占位和离页通知顺序", () =>
        {
            var media = new MoviePilotMedia
            {
                Title = "匿名",
                Year = 2026,
                Rating = 8.4,
                PosterUrl = "https://poster.invalid/card.jpg",
                MediaSource = "themoviedb",
                MediaId = "42"
            };
            var popular = new MoviePilotPopularCard(media);
            var result = new MoviePilotResult(media, _ => Task.CompletedTask, _ => Task.CompletedTask);
            Check.Equal("匿名 (2026)", popular.Title);
            Check.Equal(popular.Title, result.Title);
            Check.Equal("匿名", result.PosterTitle);
            Check.Equal(result.PosterTitle, popular.PosterTitle);
            Check.Equal("8.4", result.RatingText);
            Check.Equal(result.RatingText, popular.RatingText);
            var first = popular.Poster!;
            var second = result.Poster!;
            Check.Equal(200, first.DecodePixelWidth);
            Check.Equal(240, second.DecodePixelWidth);
            Check.Equal(1, first.Subscribers);
            Check.Equal(1, second.Subscribers);
            Check.Equal(1, first.OpenedSubscribers);
            Check.Equal(1, second.OpenedSubscribers);
            Check.True(popular.ImagePending);
            Check.True(result.ImagePending);
            var wall = new List<string?>();
            var search = new List<string?>();
            popular.PropertyChanged += (_, e) => wall.Add(e.PropertyName);
            result.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(result.CanSubscribe)) Check.Null(result.Poster);
                search.Add(e.PropertyName);
            };
            first.Fail();
            Check.Equal(Visibility.Visible, popular.GlyphVisibility);
            Check.Equal(Visibility.Visible, result.PosterVisibility);
            Check.Equal(0, search.Count);
            second.Fail();
            Check.False(popular.ImagePending);
            Check.False(result.ImagePending);
            Check.Equal(Visibility.Collapsed, result.PosterVisibility);
            Check.Equal(Visibility.Visible, result.GlyphVisibility);
            Check.Equal("ImagePending,PosterVisibility,GlyphVisibility", string.Join(',', wall));
            Check.True(search.SequenceEqual(wall));
            wall.Clear();
            search.Clear();
            popular.Release();
            result.Release();
            Check.Null(popular.Poster);
            Check.Null(result.Poster);
            Check.Equal(0, first.Subscribers);
            Check.Equal(0, second.Subscribers);
            Check.Equal(0, first.OpenedSubscribers);
            Check.Equal(0, second.OpenedSubscribers);
            Check.False(result.SubscribeCommand.CanExecute(null));
            first.Fail();
            second.Fail();
            Check.Equal("Poster,PosterVisibility,GlyphVisibility", string.Join(',', wall));
            Check.Equal("CanSubscribe,CanSearchResources,CanReview,Poster,PosterVisibility,GlyphVisibility", string.Join(',', search));
            return Task.CompletedTask;
        });
        Test("热门和搜索卡拒绝相对路径和非网络地址，评分只在有效范围显示", () =>
        {
            foreach (var url in new[] { null, "poster.jpg", "file:///poster.jpg" })
            {
                var media = new MoviePilotMedia { Title = "匿名", PosterUrl = url, Rating = 11 };
                var popular = new MoviePilotPopularCard(media);
                var result = new MoviePilotResult(media, _ => Task.CompletedTask, _ => Task.CompletedTask);
                Check.Null(popular.Poster);
                Check.Null(result.Poster);
                Check.False(popular.ImagePending);
                Check.False(result.ImagePending);
                Check.Equal(Visibility.Visible, popular.GlyphVisibility);
                Check.Equal(Visibility.Visible, result.GlyphVisibility);
                Check.Equal(Visibility.Collapsed, popular.RatingVisibility);
                Check.Equal(Visibility.Collapsed, result.RatingVisibility);
            }
            return Task.CompletedTask;
        });
        Test("分季搜索只打开对应季订阅，特别篇独立，整剧保留汇总，刷新不重搜", async () =>
        {
            using var f = new MoviePilotFixture();
            await f.ConnectAsync();
            f.Http.SearchJson = """
                [{"title":"示例","type":"电视剧","media_source":"themoviedb","media_id":"42","season":1},
                 {"title":"示例","type":"电视剧","media_source":"themoviedb","media_id":"42","season":2},
                 {"title":"示例","type":"电视剧","media_source":"themoviedb","media_id":"42","season":0},
                 {"title":"示例","type":"电视剧","media_source":"themoviedb","media_id":"42"}]
                """;
            const string first = """{"id":11,"type":"电视剧","media_source":"themoviedb","media_id":"42","season":1}""";
            const string special = """{"id":12,"type":"电视剧","media_source":"themoviedb","media_id":"42","season":0}""";
            const string other = """{"id":13,"type":"电视剧","media_source":"douban","media_id":"42","season":2}""";
            var subscriptions = $"[{first},{other}]";
            f.Http.Before = (request, _) => Task.FromResult(request.Path == "subscribe/" ? MoviePilotTransport.Reply(subscriptions) : null);
            var panel = new MoviePilotSearchPanel();
            panel.Attach(f.Service, new Launcher());
            var vm = panel.ViewModel;
            var opened = new List<int?>();
            vm.UseMediaOpener((_, subscription) => opened.Add(subscription?.Id));
            await panel.SearchAsync("示例");
            void Verify(int? season, MoviePilotSubscribeState state, int? target)
            {
                var row = vm.Results.Single(item => item.Media.Season == season);
                Check.Equal(state, row.State);
                var count = opened.Count;
                vm.Open(row);
                Check.Equal(count + 1, opened.Count);
                Check.Equal(target, opened[^1]);
            }
            Verify(1, MoviePilotSubscribeState.Done, 11);
            Verify(2, MoviePilotSubscribeState.Idle, null);
            Verify(0, MoviePilotSubscribeState.Idle, null);
            Verify(null, MoviePilotSubscribeState.Done, 11);
            subscriptions = $"[{special},{first},{other}]";
            await vm.RefreshSubscriptionStatesAsync();
            Verify(0, MoviePilotSubscribeState.Done, 12);
            Verify(1, MoviePilotSubscribeState.Done, 11);
            Verify(2, MoviePilotSubscribeState.Idle, null);
            Verify(null, MoviePilotSubscribeState.Done, null);
            const string group = """{"id":14,"type":"电视剧","media_source":"themoviedb","media_id":"42","season":1,"episode_group":"alt"}""";
            subscriptions = $"[{first},{group}]";
            await vm.RefreshSubscriptionStatesAsync();
            Verify(1, MoviePilotSubscribeState.Done, null);
            Verify(0, MoviePilotSubscribeState.Idle, null);
            Check.Equal(1, f.Http.Searches);
            Check.Equal(0, f.Http.Writes);
            panel.Release();
        });
        Test("重新建立订阅搜索面板，恢复上次关键词和媒体，仍核对订阅状态", async () =>
        {
            using var f = new MoviePilotFixture(); await f.ConnectAsync();
            var old = new MoviePilotSearchPanel();
            old.Attach(f.Service, new Launcher());
            await old.SearchAsync("  会话内的词  ");
            var oldResult = old.ViewModel.Results.Single();
            old.Release();

            var fresh = new MoviePilotSearchPanel();
            fresh.Attach(f.Service, new Launcher());
            Check.Null(fresh.ViewModel.RestoreCached("其他词"));
            Check.Equal("会话内的词", fresh.ViewModel.RestoreCached(""));
            Check.Equal(1, f.Http.Searches);
            var row = fresh.ViewModel.Results.Single();
            Check.False(ReferenceEquals(oldResult, row));
            Check.Equal(oldResult.Media, row.Media);
            Check.Equal(MoviePilotSubscribeState.Unknown, row.State);
            var before = f.Http.Requests.Count(request => request.Path == "subscribe/");
            await fresh.ViewModel.RefreshSubscriptionStatesAsync();
            Check.Equal(before + 1, f.Http.Requests.Count(request => request.Path == "subscribe/"));
            Check.Equal(MoviePilotSubscribeState.Idle, row.State);
            Check.Equal(1, f.Http.Searches);
            fresh.Release();
        });
        Test("订阅搜索最新空结果取代旧结果，失败和其他入口搜索不覆盖缓存", async () =>
        {
            using var f = new MoviePilotFixture(); await f.ConnectAsync();
            using var vm = new MoviePilotSearchViewModel(); vm.Attach(f.Service);
            await vm.SearchAsync("有结果");
            f.Http.Before = (request, _) => Task.FromResult<System.Net.Http.HttpResponseMessage?>(
                request.Path == "media/search"
                    ? MoviePilotTransport.Reply("{}", System.Net.HttpStatusCode.BadRequest) : null);
            await vm.SearchAsync("失败");
            Check.Equal("有结果", f.Service.FindSubscriptionMediaSearch("")?.Term);
            f.Http.Before = null;
            await f.Service.SearchAsync("其他入口", default);
            Check.Equal("有结果", f.Service.FindSubscriptionMediaSearch("")?.Term);

            f.Http.SearchJson = "[]";
            await vm.SearchAsync("无结果");
            Check.Null(f.Service.FindSubscriptionMediaSearch("有结果"));
            vm.Release(); vm.Attach(f.Service);
            Check.Equal("无结果", vm.RestoreCached("无结果"));
            Check.Equal(0, vm.Results.Count);
            Check.True(vm.ShowEmptyNotice);
            Check.Contains("无结果", vm.EmptyNotice);
            Check.Equal(4, f.Http.Searches);
        });
        Test("MoviePilot 搜索异常：服务端敏感 message 不进入提示或日志", async () =>
        {
            const string marker = "api_token=fixture-q006-private";
            var sink = new RingBufferLogSink();
            Log.UseSink(sink);
            try
            {
                using var f = new MoviePilotFixture(); await f.ConnectAsync();
                using var vm = new MoviePilotSearchViewModel(); vm.Attach(f.Service);
                f.Http.Before = (request, _) => Task.FromResult<System.Net.Http.HttpResponseMessage?>(
                    request.Path == "media/search"
                        ? MoviePilotTransport.Reply("{\"message\":\"" + marker + "\"}", System.Net.HttpStatusCode.Forbidden)
                        : null);

                await vm.SearchAsync("匿名错误");

                Check.True(vm.NoticeOpen);
                Check.Contains("权限", vm.NoticeMessage ?? "");
                Check.False(vm.NoticeMessage!.Contains(marker, StringComparison.Ordinal));
                var entries = sink.Snapshot();
                Check.True(entries.Any(entry => entry.Level == LogLevel.Warn && entry.Detail?.Contains("权限", StringComparison.Ordinal) == true));
                Check.True(entries.All(entry => !entry.ToString().Contains(marker, StringComparison.Ordinal)));
            }
            finally { Log.UseSink(NullLogSink.Instance); }
        });
        Test("更换 MoviePilot 账号和新应用服务都清空订阅搜索缓存", async () =>
        {
            using var f = new MoviePilotFixture(); await f.ConnectAsync();
            await f.Service.SearchSubscriptionMediaAsync("先前账号", default);
            using var restarted = new MoviePilotFixture(); await restarted.ConnectAsync();
            Check.Null(restarted.Service.FindSubscriptionMediaSearch(""));

            f.Settings.MoviePilot.Username = "another-anonymous-user";
            await f.ConnectAsync();
            Check.Null(f.Service.FindSubscriptionMediaSearch(""));
            await f.Service.SearchSubscriptionMediaAsync("当前账号", default);
            f.Service.Dispose();
            Check.Null(f.Service.FindSubscriptionMediaSearch(""));
        });
        Test("迟到的订阅查询不能覆盖随后完成的查询", async () =>
        {
            using var f = new MoviePilotFixture(); await f.ConnectAsync();
            var hold = new TaskCompletionSource<System.Net.Http.HttpResponseMessage?>();
            f.Http.Before = (request, _) => request.Path == "media/search" && request.Query.Contains("old", StringComparison.Ordinal)
                ? hold.Task : Task.FromResult<System.Net.Http.HttpResponseMessage?>(null);
            var old = f.Service.SearchSubscriptionMediaAsync("old", default);
            await Check.Until(() => f.Http.Searches == 1);
            await f.Service.SearchSubscriptionMediaAsync("new", default);
            hold.SetResult(MoviePilotTransport.Reply("[]")); await old;
            Check.Equal("new", f.Service.FindSubscriptionMediaSearch("")?.Term);
            Check.Equal(1, f.Service.FindSubscriptionMediaSearch("")?.Results.Count);
        });
        Test("恢复通知重入新搜索，旧快照不覆盖新空态与通知", async () =>
        {
            using var f = new MoviePilotFixture(); await f.ConnectAsync();
            using var vm = new MoviePilotSearchViewModel(); vm.Attach(f.Service); await vm.SearchAsync("旧词");
            var saved = vm.Capture()! with { EmptyNotice = "旧空态", ShowEmptyNotice = true, NoticeTitle = "旧通知", NoticeOpen = true };
            vm.Release(); vm.Attach(f.Service);
            Task? fresh = null; var reentered = false;
            vm.PropertyChanged += (_, args) =>
            {
                if (!reentered && args.PropertyName == nameof(vm.EmptyNotice) && vm.EmptyNotice == "旧空态")
                { reentered = true; fresh = vm.SearchAsync("新词"); }
            };
            Check.False(vm.Restore(saved)); await fresh!;
            Check.Contains("新词", vm.Heading); Check.False(vm.ShowEmptyNotice); Check.False(vm.NoticeOpen);
            Check.Equal(1, vm.Results.Count);
        });
        Test("搜索返回快照保留词与结果，释放图片和旧行后重接动作且不重搜", async () =>
        {
            using var f = new MoviePilotFixture(); await f.ConnectAsync();
            var panel = new MoviePilotSearchPanel(); var opened = 0;
            panel.Attach(f.Service, new Launcher(), (_, _) => opened++);
            await panel.SearchAsync("保留这个词"); var old = panel.ViewModel.Results.Single(); var poster = old.Poster!;
            panel.Results.ScrollView!.VerticalOffset = 183;
            var offset = panel.ScrollOffset;
            var snapshot = panel.ViewModel.Capture();
            var searches = f.Http.Searches;
            panel.Release();
            Check.Equal(0, f.Subscribers); Check.Equal(0, panel.ViewModel.Results.Count); Check.Null(old.Poster);
            Check.Equal(0, poster.Subscribers);
            panel.Attach(f.Service, new Launcher(), (_, _) => opened++);
            Check.True(panel.ViewModel.Restore(snapshot)); panel.RestoreScroll(offset);
            Check.Contains("保留这个词", panel.ViewModel.Heading); Check.Equal(183d, panel.ScrollOffset);
            Check.Equal(searches, f.Http.Searches); Check.Equal(1, f.Subscribers);
            var fresh = panel.ViewModel.Results.Single(); Check.False(ReferenceEquals(old, fresh));
            panel.OpenResult(old); Check.Equal(0, opened);
            panel.OpenResult(fresh); Check.Equal(1, opened);
            await fresh.SearchResourcesCommand.ExecuteAsync(null); Check.Equal(1, panel.ResourceOverlay.Opens);
            await panel.ViewModel.RefreshSubscriptionStatesAsync();
            Check.Same(fresh, panel.ViewModel.Results.Single()); Check.Equal(searches, f.Http.Searches);
            panel.Release();
        });
        Test("返回快照拒绝旧连接，旧状态刷新不能覆盖新搜索", async () =>
        {
            using var f = new MoviePilotFixture(); await f.ConnectAsync();
            using var vm = new MoviePilotSearchViewModel(); vm.Attach(f.Service); await vm.SearchAsync("保存");
            var snapshot = vm.Capture();
            vm.Release(); f.Settings.MoviePilot.Username = "new-anonymous-fixture"; await f.ConnectAsync(); vm.Attach(f.Service);
            Check.False(vm.Restore(snapshot)); Check.Equal(0, vm.Results.Count);
            await vm.SearchAsync("新的");
            var hold = new TaskCompletionSource<System.Net.Http.HttpResponseMessage?>();
            f.Http.Before = (request, _) => request.Path == "subscribe/" ? hold.Task : Task.FromResult<System.Net.Http.HttpResponseMessage?>(null);
            var refresh = vm.RefreshSubscriptionStatesAsync();
            f.Http.Before = null; await vm.SearchAsync("更新的"); var fresh = vm.Results.Single();
            hold.SetResult(MoviePilotTransport.Reply("[]")); await refresh;
            Check.Same(fresh, vm.Results.Single()); Check.Contains("更新的", vm.Heading);
        });
        Test("同页来源来回切换保留完成结果的详情与资源动作", async () =>
        {
            using var f = new MoviePilotFixture(); await f.ConnectAsync();
            var panel = new MoviePilotSearchPanel(); var opened = 0;
            panel.Attach(f.Service, new Launcher(), (_, _) => opened++); await panel.SearchAsync("切换");
            var row = panel.ViewModel.Results.Single(); var before = f.Http.Searches;
            panel.CancelSearch(); panel.CancelSearch();
            panel.OpenResult(row); await row.SearchResourcesCommand.ExecuteAsync(null);
            Check.Equal(1, opened); Check.Equal(1, panel.ResourceOverlay.Opens); Check.Equal(before, f.Http.Searches);
            panel.Release();
        });
        Test("精确搜索同名的外部按钮不成为返回目标，退场后复用也不接管焦点", async () =>
        {
            using var f = new MoviePilotFixture(); await f.ConnectAsync();
            var panel = new MoviePilotSearchPanel(); panel.Attach(f.Service, new Launcher());
            try
            {
                await panel.SearchAsync("焦点检查");
                var row = panel.ViewModel.Results.Single();
                var unrelated = new Microsoft.UI.Xaml.Controls.Button { Name = "SearchResources", XamlRoot = panel.XamlRoot };
                Check.True(unrelated.Focus(FocusState.Keyboard));
                await row.SearchResourcesCommand.ExecuteAsync(null);
                Check.Same(panel.ResourceOverlay.Back, panel.XamlRoot!.Focused);
                Check.Equal(FocusState.Programmatic, panel.ResourceOverlay.Back.FocusState);
                unrelated.Tag = row;
                panel.PressBack();
                DispatcherQueue.Drain();
                Check.False(ReferenceEquals(unrelated, panel.XamlRoot.Focused));
                Check.Equal(0, f.Http.Writes);
            }
            finally { panel.Release(); }
        });
        Test("资源面板按返回立即恢复原列表，反向重开后保留焦点与读数且不重播列表", async () =>
        {
            using var f = new MoviePilotFixture(); await f.ConnectAsync();
            var panel = new MoviePilotSearchPanel(); panel.Attach(f.Service, new Launcher());
            try
            {
                await panel.SearchAsync("匿名节目");
                var row = panel.ViewModel.Results.Single();
                var opener = new Microsoft.UI.Xaml.Controls.Button { Name = "SearchResources", Tag = row, XamlRoot = panel.XamlRoot };
                var overlay = panel.ResourceOverlay;
                panel.Results.ScrollView!.VerticalOffset = 96;
                var motions = panel.Results.MotionRequests;
                var before = f.Http.Searches;
                Check.True(opener.Focus(FocusState.Keyboard));
                await row.SearchResourcesCommand.ExecuteAsync(null);
                var opens = overlay.Opens;
                await row.SearchResourcesCommand.ExecuteAsync(null);
                Check.Equal(opens, overlay.Opens);
                panel.PressBack();
                Check.Same(opener, panel.XamlRoot!.Focused);
                Check.True(panel.SearchContent.IsHitTestVisible && panel.SearchContent.Visibility == Visibility.Visible);
                Check.True(!overlay.IsEnabled && overlay.Visibility == Visibility.Collapsed);
                Check.Equal(96d, panel.ScrollOffset);
                await row.SearchResourcesCommand.ExecuteAsync(null);
                DispatcherQueue.Drain();
                Check.Equal(opens + 1, overlay.Opens);
                Check.Same(overlay.Back, panel.XamlRoot.Focused);
                Check.True(overlay.IsEnabled && overlay.Visibility == Visibility.Visible);
                Check.Equal(Visibility.Collapsed, panel.SearchContent.Visibility);
                panel.CancelSearch();
                DispatcherQueue.Drain();
                Check.True(!overlay.IsEnabled && overlay.Visibility == Visibility.Collapsed);
                Check.True(panel.SearchContent.IsHitTestVisible && panel.SearchContent.Visibility == Visibility.Visible);
                Check.Same(row, panel.ViewModel.Results.Single());
                Check.Equal(96d, panel.ScrollOffset);
                Check.Equal(motions, panel.Results.MotionRequests);
                Check.Equal(before, f.Http.Searches);
                Check.Equal(0, f.Http.Writes);
            }
            finally { panel.Release(); }
        });
        Test("精确搜索进入时聚焦返回，关闭时还给原按钮，复用后的按钮不能抢焦点", async () =>
        {
            using var f = new MoviePilotFixture(); await f.ConnectAsync();
            var panel = new MoviePilotSearchPanel();
            panel.Attach(f.Service, new Launcher()); await panel.SearchAsync("原片名");
            var row = panel.ViewModel.Results.Single();
            var opener = new Microsoft.UI.Xaml.Controls.Button { Name = "SearchResources", Tag = row, XamlRoot = panel.XamlRoot };
            var changes = new List<bool>();
            panel.ResourceVisibilityChanged += changes.Add;
            var before = f.Http.Searches;
            foreach (var state in new[] { FocusState.Keyboard, FocusState.Pointer })
            {
                Check.True(opener.Focus(state));
                await row.SearchResourcesCommand.ExecuteAsync(null);
                Check.Same(panel.ResourceOverlay.Back, panel.XamlRoot!.Focused);
                Check.Equal(FocusState.Unfocused, opener.FocusState);
                Check.Equal(state == FocusState.Keyboard ? state : FocusState.Programmatic, panel.ResourceOverlay.Back.FocusState);
                Check.Equal(Visibility.Collapsed, panel.SearchContent.Visibility);
                Check.Equal(Visibility.Visible, panel.ResourceOverlay.Visibility);
                panel.PressBack();
                Check.Same(opener, panel.XamlRoot.Focused);
                Check.Equal(state == FocusState.Keyboard ? state : FocusState.Programmatic, opener.FocusState);
                Check.Equal(Visibility.Visible, panel.SearchContent.Visibility);
                Check.Equal(Visibility.Collapsed, panel.ResourceOverlay.Visibility);
            }
            await row.SearchResourcesCommand.ExecuteAsync(null);
            opener.Tag = null;
            panel.PressBack();
            Check.False(ReferenceEquals(opener, panel.XamlRoot!.Focused));
            Check.True(changes.SequenceEqual([true, false, true, false, true, false]));
            Check.Equal(before, f.Http.Searches);
            panel.Release();
        });
        Test("精确搜索打开就收起底页，快速返回或切换来源不会留下遮挡和迟到的移焦", async () =>
        {
            using var f = new MoviePilotFixture(); await f.ConnectAsync();
            var page = new LibraryPage(); page.AttachFixture(f.Service); page.SwitchFixture(1);
            var panel = page.MoviePilotPanel;
            await panel.SearchAsync("原片名");
            var row = panel.ViewModel.Results.Single();
            var opener = new Microsoft.UI.Xaml.Controls.Button { Name = "SearchResources", Tag = row, XamlRoot = panel.XamlRoot };
            var next = new Microsoft.UI.Xaml.Controls.Button { XamlRoot = panel.XamlRoot };
            var overlay = panel.ResourceOverlay;
            var changes = new List<bool>();
            panel.ResourceVisibilityChanged += changes.Add;
            var before = f.Http.Searches;
            foreach (var action in new[] { "快退", "直接切走", "返回后切走" })
            {
                changes.Clear();
                Check.True(opener.Focus(FocusState.Keyboard));
                await row.SearchResourcesCommand.ExecuteAsync(null);
                Check.Same(overlay.Back, panel.XamlRoot!.Focused);
                Check.Equal(FocusState.Keyboard, overlay.Back.FocusState);
                Check.Equal(Visibility.Collapsed, panel.SearchContent.Visibility);
                Check.True(changes.SequenceEqual([true]));
                if (action != "直接切走") panel.PressBack();
                if (action != "快退")
                {
                    page.SwitchFixture(0);
                    Check.True(next.Focus(FocusState.Keyboard));
                }
                DispatcherQueue.Drain();
                Check.Same(action == "快退" ? opener : next, panel.XamlRoot.Focused);
                Check.Equal(Visibility.Collapsed, overlay.Visibility);
                Check.False(overlay.IsEnabled);
                Check.Equal(Visibility.Visible, panel.SearchContent.Visibility);
                Check.True(panel.SearchContent.IsHitTestVisible);
                Check.True(changes.SequenceEqual([true, false]));
                if (action != "快退") page.SwitchFixture(1);
                Check.Same(row, panel.ViewModel.Results.Single());
            }
            Check.Equal(3, overlay.Opens);
            Check.Equal(before, f.Http.Searches);
            Check.Equal(0, f.Http.Writes);
            page.Release();
        });
        Test("精确搜索重复打开和返回只执行一次，重搜和离页后旧命令失效", async () =>
        {
            using var f = new MoviePilotFixture(); await f.ConnectAsync();
            var panel = new MoviePilotSearchPanel();
            panel.Attach(f.Service, new Launcher()); await panel.SearchAsync("原片名");
            var overlay = panel.ResourceOverlay;
            var changes = new List<bool>();
            panel.ResourceVisibilityChanged += changes.Add;
            foreach (var action in new[] { "返回", "重搜", "离页" })
            {
                var row = panel.ViewModel.Results.Single();
                var opens = overlay.Opens;
                var releases = overlay.Releases;
                await row.SearchResourcesCommand.ExecuteAsync(null);
                await row.SearchResourcesCommand.ExecuteAsync(null);
                Check.True(overlay.IsEnabled);
                Check.Equal(opens + 1, overlay.Opens);
                if (action == "返回") panel.PressBack();
                if (action == "重搜") await panel.SearchAsync("新片名");
                if (action == "离页") panel.Release();
                panel.PressBack();
                if (action != "返回") await row.SearchResourcesCommand.ExecuteAsync(null);
                DispatcherQueue.Drain();
                Check.Equal(opens + 1, overlay.Opens);
                Check.Equal(releases + 1, overlay.Releases);
                Check.Equal(Visibility.Collapsed, overlay.Visibility);
                Check.False(overlay.IsEnabled);
                Check.Equal(Visibility.Visible, panel.SearchContent.Visibility);
                Check.True(panel.SearchContent.IsHitTestVisible);
            }
            Check.True(changes.SequenceEqual([true, false, true, false, true, false]));
            Check.Equal(0, f.Http.Writes);
        });
        Test("精确搜索返回前后主动移焦都不抢回，关闭时系统自动移焦仍回原卡", async () =>
        {
            using var f = new MoviePilotFixture(); await f.ConnectAsync();
            var panel = new MoviePilotSearchPanel();
            panel.Attach(f.Service, new Launcher()); await panel.SearchAsync("原片名");
            var row = panel.ViewModel.Results.Single();
            var opener = new Microsoft.UI.Xaml.Controls.Button { Name = "SearchResources", Tag = row, XamlRoot = panel.XamlRoot };
            var fallback = new Microsoft.UI.Xaml.Controls.Button { XamlRoot = panel.XamlRoot };
            var next = new Microsoft.UI.Xaml.Controls.Button { XamlRoot = panel.XamlRoot };
            // 只有在焦点仍属于资源层时，禁用它才会触发平台的自动移焦。
            panel.ResourceVisibilityChanged += open =>
            {
                if (!open && ReferenceEquals(panel.XamlRoot!.Focused, panel.ResourceOverlay.Back))
                    Check.True(fallback.Focus(FocusState.Programmatic));
            };
            foreach (var state in new[] { FocusState.Unfocused, FocusState.Keyboard, FocusState.Pointer })
            {
                Check.True(opener.Focus(FocusState.Keyboard));
                await row.SearchResourcesCommand.ExecuteAsync(null);
                if (state != FocusState.Unfocused) Check.True(next.Focus(state));
                panel.PressBack();
                Check.Same(state == FocusState.Unfocused ? opener : next, panel.XamlRoot!.Focused);
                Check.True(next.Focus(FocusState.Keyboard));
                panel.PressBack();
                DispatcherQueue.Drain();
                Check.Same(next, panel.XamlRoot.Focused);
                Check.Equal(Visibility.Collapsed, panel.ResourceOverlay.Visibility);
            }
            panel.Release();
        });
        Test("切走订阅来源后迟到的资源命令不能覆盖当前页，切回仍可从原卡进入", async () =>
        {
            using var f = new MoviePilotFixture(); await f.ConnectAsync();
            var page = new LibraryPage(); page.AttachFixture(f.Service);
            page.SwitchFixture(1);
            var panel = page.MoviePilotPanel;
            await panel.SearchAsync("原片名");
            var row = panel.ViewModel.Results.Single();
            var before = f.Http.Searches;
            var active = new Microsoft.UI.Xaml.Controls.Button { XamlRoot = panel.XamlRoot };
            page.SwitchFixture(0);
            Check.True(active.Focus(FocusState.Keyboard));
            await row.SearchResourcesCommand.ExecuteAsync(null);
            Check.Equal(0, panel.ResourceOverlay.Opens);
            Check.Equal(Visibility.Collapsed, panel.ResourceOverlay.Visibility);
            Check.Same(active, panel.XamlRoot!.Focused);
            page.SwitchFixture(1);
            Check.Same(row, panel.ViewModel.Results.Single());
            await row.SearchResourcesCommand.ExecuteAsync(null);
            Check.Equal(1, panel.ResourceOverlay.Opens);
            Check.Same(panel.ResourceOverlay.Back, panel.XamlRoot.Focused);
            Check.Equal(before, f.Http.Searches);
            page.Release();
        });
        Test("精确搜索切换来源、重搜和离页只复位一次，断线后旧行不能再打开", async () =>
        {
            using var f = new MoviePilotFixture(); await f.ConnectAsync();
            var panel = new MoviePilotSearchPanel();
            panel.Attach(f.Service, new Launcher()); await panel.SearchAsync("原片名");
            var changes = new List<bool>();
            panel.ResourceVisibilityChanged += changes.Add;
            var row = panel.ViewModel.Results.Single();
            await row.SearchResourcesCommand.ExecuteAsync(null);
            panel.CancelSearch(); panel.CancelSearch();
            Check.Same(row, panel.ViewModel.Results.Single());
            await row.SearchResourcesCommand.ExecuteAsync(null);
            await panel.SearchAsync("新片名");
            var fresh = panel.ViewModel.Results.Single();
            await row.SearchResourcesCommand.ExecuteAsync(null);
            Check.Equal(Visibility.Collapsed, panel.ResourceOverlay.Visibility);
            await fresh.SearchResourcesCommand.ExecuteAsync(null);
            f.Settings.MoviePilot.Enabled = false;
            panel.CancelSearch(); DispatcherQueue.Drain();
            await fresh.SearchResourcesCommand.ExecuteAsync(null);
            Check.Equal(3, panel.ResourceOverlay.Opens);
            Check.Equal(Visibility.Visible, panel.SearchContent.Visibility);
            Check.Equal(Visibility.Collapsed, panel.ResourceOverlay.Visibility);
            f.Settings.MoviePilot.Enabled = true; await f.ConnectAsync();
            await panel.SearchAsync("恢复");
            await panel.ViewModel.Results.Single().SearchResourcesCommand.ExecuteAsync(null);
            panel.Release(); panel.Release();
            Check.Equal(Visibility.Collapsed, panel.ResourceOverlay.Visibility);
            Check.True(changes.SequenceEqual([true, false, true, false, true, false, true, false]));
            Check.Equal(0, f.Http.Writes);
        });
        Test("未 Attach/Release 后不读、不打开，连续 Attach 只有一份订阅", async () =>
        {
            using var f = new MoviePilotFixture();
            var panel = new MoviePilotSearchPanel();
            await panel.SearchAsync("未接入");
            await panel.PrepareSearchAsync();
            Check.Equal(0, f.Http.Requests.Count);
            var stable = panel.ViewModel.Results;
            for (var i = 0; i < 25; i++)
            {
                panel.Attach(f.Service, new Launcher());
                Check.Equal(1, f.Subscribers);
                panel.Attach(f.Service, new Launcher());
                Check.Equal(1, f.Subscribers);
                panel.Release(); panel.Release();
                Check.Equal(0, f.Subscribers);
            }
            await panel.ViewModel.ReloadAsync();
            Check.Equal(0, f.Http.Requests.Count);
            Check.Same(stable, panel.ViewModel.Results);
        });
        Test("离页清结果/图片事件/动作；旧行也不能借重开的媒体入口", async () =>
        {
            using var f = new MoviePilotFixture(); await f.ConnectAsync();
            var panel = new MoviePilotSearchPanel(); var oldOpened = 0; var freshOpened = 0;
            panel.Attach(f.Service, new Launcher(), (_, _) => oldOpened++);
            await panel.SearchAsync("旧结果");
            var old = panel.ViewModel.Results.Single(); var image = old.Poster!;
            Check.Equal(1, image.Subscribers);
            panel.OpenResult(old); Check.Equal(1, oldOpened);
            panel.Release();
            Check.Equal(0, f.Subscribers); Check.Equal(0, panel.ViewModel.Results.Count);
            Check.Null(old.Poster); Check.Equal(0, image.Subscribers);
            Check.False(old.CanSubscribe); Check.False(old.CanSearchResources);
            image.Fail(); Check.False(old.CanSubscribe);
            await old.SubscribeCommand.ExecuteAsync(null); await old.SearchResourcesCommand.ExecuteAsync(null);
            panel.OpenResult(old); Check.Equal(1, oldOpened); Check.Equal(0, f.Http.Writes);
            var before = f.Http.Searches;
            panel.Attach(f.Service, new Launcher(), (_, _) => freshOpened++);
            Check.Equal(before, f.Http.Searches); Check.Equal(0, panel.ViewModel.Results.Count);
            await panel.SearchAsync("新结果"); var fresh = panel.ViewModel.Results.Single();
            panel.OpenResult(old); Check.Equal(0, freshOpened);
            panel.OpenResult(fresh); Check.Equal(1, freshOpened);
            await fresh.SearchResourcesCommand.ExecuteAsync(null); Check.Equal(1, panel.ResourceOverlay.Opens);
            panel.Release();
        });
        Test("已捕获旧订阅及断线队列不能清新访问，恢复不自动搜索", async () =>
        {
            using var f = new MoviePilotFixture(); await f.ConnectAsync();
            var panel = new MoviePilotSearchPanel(); panel.Attach(f.Service, new Launcher());
            await panel.SearchAsync("旧词"); DispatcherQueue.Drain();
            var oldHandler = f.Handlers.Single();
            f.Settings.MoviePilot.Enabled = false;
            Check.True(DispatcherQueue.Pending.Count > 0);
            panel.Release();
            f.Settings.MoviePilot.Enabled = true; await f.ConnectAsync();
            var before = f.Http.Searches;
            panel.Attach(f.Service, new Launcher());
            oldHandler(f.Service, EventArgs.Empty);
            Check.Equal(before, f.Http.Searches);
            await panel.SearchAsync("新词"); var fresh = panel.ViewModel.Results.Single();
            DispatcherQueue.Drain();
            Check.Same(fresh, panel.ViewModel.Results.Single());
            Check.False(panel.ViewModel.Busy); Check.Equal(1, f.Subscribers);
            panel.Release();
        });
        Test("同页 CancelSearch 不 Dispose、不重复订阅，重新明确搜索仍可用", async () =>
        {
            using var f = new MoviePilotFixture(); await f.ConnectAsync();
            var panel = new MoviePilotSearchPanel(); panel.Attach(f.Service, new Launcher());
            await panel.SearchAsync("首词"); var before = f.Http.Searches;
            panel.CancelSearch(); panel.CancelSearch();
            Check.Equal(1, f.Subscribers); Check.Equal(before, f.Http.Searches);
            await panel.PrepareSearchAsync(); Check.Equal(before, f.Http.Searches);
            await panel.SearchAsync("二词"); Check.Equal(before + 1, f.Http.Searches);
            Check.Equal(1, panel.ViewModel.Results.Count); panel.Release();
            using var stream = typeof(MoviePilotLifetimeTests).Assembly.GetManifestResourceStream("Production.LibraryPage.xaml.cs")!;
            using var reader = new StreamReader(stream); var source = await reader.ReadToEndAsync();
            var release = Between(source, "    public void Release()", "    protected override void OnNavigatedFrom(");
            var switchSource = Between(source, "    private void ApplySource()", "\n    }\n");
            Check.Contains("_moviePilotPanel?.Release();", release);
            Check.Contains("_moviePilotPanel?.CancelSearch();", switchSource);
            Check.False(switchSource.Contains("_moviePilotPanel?.Release();", StringComparison.Ordinal));
        });
        Test("实际搜索来源：标题栏接手输入时页内下拉显隐不影响导航，恢复不自动搜索", async () =>
        {
            using var f = new MoviePilotFixture(); await f.ConnectAsync();
            var page = new LibraryPage(); page.AttachFixture(f.Service);
            var before = f.Http.Searches;
            page.SourceTabs.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            page.SwitchFixture(4);
            Check.Equal(Microsoft.UI.Xaml.Visibility.Visible, page.AniBtPanel.Visibility);
            Check.Equal(Microsoft.UI.Xaml.Visibility.Collapsed, page.EmbyContent.Visibility);
            page.SourceTabs.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
            page.SwitchFixture(4);
            Check.Equal(Microsoft.UI.Xaml.Visibility.Visible, page.AniBtPanel.Visibility);
            Check.Equal(Microsoft.UI.Xaml.Visibility.Collapsed, page.EmbyContent.Visibility);
            Check.Equal(before, f.Http.Searches);
            page.Release();
        });
        Test("实际搜索来源：MoviePilot 掉线保留选择与恢复说明，不改成媒体库", async () =>
        {
            using var f = new MoviePilotFixture(); await f.ConnectAsync();
            var page = new LibraryPage(); page.AttachFixture(f.Service);
            page.SwitchFixture(2);
            var before = f.Http.Searches;
            var address = f.Settings.MoviePilot.Url;
            f.Settings.MoviePilot.Url = "";
            Check.True(f.Service.Enabled);
            Check.False(f.Service.Available);
            page.SwitchFixture(2);
            Check.Equal(2, page.SourceTabs.SelectedIndex);
            Check.Equal(Microsoft.UI.Xaml.Visibility.Collapsed, page.MoviePilotResources.Visibility);
            Check.Equal(Microsoft.UI.Xaml.Visibility.Collapsed, page.EmbyContent.Visibility);
            Check.Equal(Microsoft.UI.Xaml.Visibility.Visible, page.SearchUnavailableSurface.Visibility);
            Check.Equal("MoviePilot 尚未连接", page.SearchUnavailableTitle.Text);
            Check.Contains("设置 → MoviePilot", page.SearchUnavailableMessage.Text ?? "");
            f.Settings.MoviePilot.Url = address; await f.ConnectAsync();
            page.SwitchFixture(2);
            Check.Equal(2, page.SourceTabs.SelectedIndex);
            Check.Equal(Microsoft.UI.Xaml.Visibility.Visible, page.MoviePilotResources.Visibility);
            Check.Equal(Microsoft.UI.Xaml.Visibility.Collapsed, page.SearchUnavailableSurface.Visibility);
            Check.Equal(before, f.Http.Searches);
            page.Release();
        });
        Test("换来源淡入：用户换来源时新露面的那一格淡入，导航、加载补发与 ApplySource 本身不播", async () =>
        {
            using var f = new MoviePilotFixture(); await f.ConnectAsync();
            var page = new LibraryPage(); page.AttachFixture(f.Service);
            HomeMotion.Reveals.Clear();
            page.NavigateSourceFixture(1);
            page.SettleSourceFixture();
            page.SwitchFixture(2);
            Check.True(HomeMotion.Reveals.Count == 0, "导航、加载补发或 ApplySource 也播了换来源淡入");

            page.ChooseSourceFixture(0);
            Check.True(HomeMotion.Reveals.LastOrDefault() == (page.EmbyContent, 0, 150, 6d), "换回媒体库没有淡入结果区");
            page.ChooseSourceFixture(3);
            Check.True(HomeMotion.Reveals.LastOrDefault() == (page.SearchSourceHost, 0, 150, 6d), "换到 MoviePilot 字幕没有淡入面板那一格");
            f.Settings.MoviePilot.Enabled = false;
            page.ChooseSourceFixture(4);
            Check.True(HomeMotion.Reveals.LastOrDefault() == (page.SearchUnavailableSurface, 0, 150, 6d), "换到不可用的来源没有淡入恢复说明");
            Check.Equal(3, HomeMotion.Reveals.Count);
            page.Release();
        });
        Test("搜索框新词离页拒绝旧词MP快照，同词仍保留", async () =>
        {
            foreach (var draft in new[] { "新词", "旧词" })
            {
                using var f = new MoviePilotFixture(); await f.ConnectAsync();
                var page = new LibraryPage(); page.AttachFixture(f.Service);
                await page.MoviePilotPanel.SearchAsync("旧词");
                page.ViewModel.SearchText = draft;
                page.Release();
                Check.Equal(draft, page.SavedSearchTerm);
                if (draft == "新词") Check.Null(page.SavedMoviePilotSearch);
                else Check.Equal("旧词", page.SavedMoviePilotSearch?.Term);
            }
        });
        foreach (var closing in new[] { false, true })
        {
            Test($"缓存根库在筛选{(closing ? "退场中" : "展开时")}离页，遮罩同步消失且旧回调不影响重开", () =>
            {
                var page = new LibraryPage();
                page.OpenRootFilterFixture(closing);
                Check.Equal(Visibility.Visible, page.FilterOverlay.Visibility);
                page.NavigateFromFixture();
                Check.Equal(Microsoft.UI.Xaml.Navigation.NavigationCacheMode.Enabled, page.NavigationCacheMode);
                Check.Equal(1, page.FilterPane.Closes);
                Check.Equal(Visibility.Collapsed, page.FilterOverlay.Visibility);
                Check.False(page.FilterPane.Content.HoldClock, "离页后筛选面板内层动画未停止");
                Check.False(page.FilterOverlay.CanFocusFixture(), "筛选释放后仍允许聚焦");
                page.Release();
                Check.Equal(1, page.FilterPane.Closes);
                page.FilterOverlay.Visibility = Visibility.Visible;
                page.FilterPane.Finish?.Invoke();
                Check.Equal(Visibility.Visible, page.FilterOverlay.Visibility);
                return Task.CompletedTask;
            });
        }
        Test("浮层焦点只在本次打开时接收，反向复用键盘入口，用户自行移焦优先", () =>
        {
            var root = new XamlRoot();
            var overlay = new FrameworkElement { XamlRoot = root, Visibility = Visibility.Collapsed };
            var entry = new Microsoft.UI.Xaml.Controls.Button { XamlRoot = root };
            var next = new Microsoft.UI.Xaml.Controls.Button { XamlRoot = root };
            var close = new Microsoft.UI.Xaml.Controls.Button { XamlRoot = root, IsLoaded = false, Parent = overlay };
            var input = new LibraryPanelInput(overlay, entry, close);
            entry.Focus(FocusState.Keyboard);
            input.Open();
            Check.Equal(1, close.LoadedObservers);
            Check.True(input.Close(restore: true));
            Check.Equal(0, close.LoadedObservers);
            Check.False(overlay.CanFocusFixture());
            next.Focus(FocusState.Keyboard);
            close.LoadFixture();
            Check.Same(next, root.Focused);
            foreach (var state in new[] { FocusState.Keyboard, FocusState.Pointer })
            {
                entry.Focus(state);
                input.Open();
                Check.True(overlay.IsHitTestVisible && overlay.CanFocusFixture());
                Check.Same(close, root.Focused);
                var expected = state == FocusState.Keyboard ? state : FocusState.Programmatic;
                Check.Equal(expected, close.FocusState);
                Check.True(input.Close(restore: true));
                Check.Same(entry, root.Focused);
                Check.Equal(expected, entry.FocusState);
                Check.False(overlay.IsHitTestVisible);
                input.Open();
                Check.Same(close, root.Focused);
                next.Focus(FocusState.Keyboard);
                input.Open();
                Check.Same(next, root.Focused);
                Check.True(input.Close(restore: true));
                Check.Same(next, root.Focused);
            }
            return Task.CompletedTask;
        });
        Test("设置退场开始就释放输入，重复关闭共用退场，离页撤销旧回调", () =>
        {
            var page = new LibraryPage();
            var pane = page.OpenRootSettingsFixture();
            Check.True(page.SettingsOverlay.IsHitTestVisible);
            Check.Same(page.SettingsClose, page.SettingsOverlay.XamlRoot!.Focused);
            page.CloseSettings();
            Check.False(page.SettingsOverlay.IsHitTestVisible, "设置退场仍拦住入口");
            Check.False(page.SettingsOverlay.CanFocusFixture());
            Check.Same(page.SettingsButton, page.SettingsOverlay.XamlRoot.Focused);
            Check.Equal(Visibility.Visible, page.SettingsOverlay.Visibility);
            var requests = pane.MotionRequests;
            page.CloseSettings();
            Check.Equal(requests, pane.MotionRequests);
            page.NavigateFromFixture();
            Check.Equal(Visibility.Collapsed, page.SettingsOverlay.Visibility);
            Check.False(page.SettingsOverlay.IsHitTestVisible);
            Check.False(pane.Content.HoldClock);
            page.SettingsOverlay.Visibility = Visibility.Visible;
            pane.Finish?.Invoke();
            Check.Equal(Visibility.Visible, page.SettingsOverlay.Visibility);
            return Task.CompletedTask;
        });
        Test("实际 LibraryPage 离页/来源切换原样方法：单例退订、取消、重入与滚动快照", async () =>
        {
            using var f = new MoviePilotFixture(); await f.ConnectAsync();
            var page = new LibraryPage(); page.AttachFixture(f.Service); Check.Equal(2, f.Subscribers);
            await page.MoviePilotPanel.SearchAsync("页内词"); var before = f.Http.Searches;
            page.SwitchFixture(0); Check.Equal(2, f.Subscribers); Check.Equal(before, f.Http.Searches);
            Check.Equal(1, page.ViewModel.Resumes); Check.Equal(Microsoft.UI.Xaml.Visibility.Collapsed, page.MoviePilotPanel.Visibility);
            page.SwitchFixture(1); Check.Equal(before, f.Http.Searches); Check.Equal(Microsoft.UI.Xaml.Visibility.Visible, page.MoviePilotPanel.Visibility);
            await page.MoviePilotPanel.SearchAsync("再次显式提交"); Check.Equal(before + 1, f.Http.Searches);
            page.SettingsOverlay.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
            page.NavigateFromFixture(); Check.Equal(0, f.Subscribers); Check.Equal(0, page.MoviePilotPanel.ViewModel.Results.Count);
            Check.Equal(Microsoft.UI.Xaml.Navigation.NavigationCacheMode.Disabled, page.NavigationCacheMode);
            Check.Equal(Microsoft.UI.Xaml.Visibility.Collapsed, page.SettingsOverlay.Visibility);
            Check.Equal(1, page.Navigation); Check.Equal(1, page.Departures); Check.Equal(1, page.ViewModel.PosterReleases);
            Check.Equal(73d, page.SavedOffset); Check.Equal(3, page.SavedCount);
            page.Release(); Check.Equal(1, page.Navigation);
            Check.Equal(1, page._gridResize.Stops);
            Check.Equal(Microsoft.UI.Xaml.Visibility.Collapsed, page.SettingsOverlay.Visibility);
            before = f.Http.Searches; page.AttachFixture(f.Service); Check.Equal(2, f.Subscribers); Check.Equal(before, f.Http.Searches);
            await page.MoviePilotPanel.SearchAsync("返回后显式提交"); Check.Equal(before + 1, f.Http.Searches);
            page.NavigateFromFixture(); Check.Equal(0, f.Subscribers);
            Check.Equal(2, page._gridResize.Stops);
        });
        Test("实际 LibraryPage 离页：等导航首帧时保留已保存滚动，清等待后刷新占位并退订外观", () =>
        {
            var page = new LibraryPage();
            page.SavedSearch.ScrollOffset = 31;
            page.SavedSearch.LoadedCount = 17;
            page.AwaitNavigationFrameFixture();
            page.ObserveAppearanceFixture();
            try
            {
                Momoka.Shell.ShellPrefs.RaiseAppearanceChanged();
                Check.Equal(1, page.AppearanceChanges);
                page.NavigateFromFixture();
                Check.Equal(31d, page.SavedOffset);
                Check.Equal(17, page.SavedCount);
                Check.Equal(1, page.LoadingPosterUpdates.Count);
                Check.Equal((true, false), page.LoadingPosterUpdates[0]);
                Check.Equal(1, page.ViewModel.Cancels);
                Check.Equal(1, page.ViewSwitchStops);
                Momoka.Shell.ShellPrefs.RaiseAppearanceChanged();
                Check.Equal(1, page.AppearanceChanges);
                page.Release();
                Check.Equal(1, page.ViewSwitchStops);
                Check.Equal(1, page.LoadingPosterUpdates.Count);
            }
            finally { page.StopObservingAppearanceFixture(); }
            return Task.CompletedTask;
        });
        Test("Release 的 Busy 同步通知重接新访问，旧尾部不清新结果/请求", async () =>
        {
            using var f = new MoviePilotFixture(); await f.ConnectAsync();
            var panel = new MoviePilotSearchPanel(); panel.Attach(f.Service, new Launcher());
            var hold = new TaskCompletionSource<System.Net.Http.HttpResponseMessage?>();
            f.Http.Before = (request, _) => request.Path == "media/search" && request.Query.Contains("old", StringComparison.Ordinal)
                ? hold.Task : Task.FromResult<System.Net.Http.HttpResponseMessage?>(null);
            var old = panel.SearchAsync("old"); await Check.Until(() => panel.ViewModel.Busy);
            Task? fresh = null; var reentered = false;
            panel.ViewModel.PropertyChanged += (_, args) =>
            {
                if (!reentered && args.PropertyName == nameof(panel.ViewModel.Busy) && !panel.ViewModel.Busy)
                {
                    reentered = true; panel.Attach(f.Service, new Launcher()); fresh = panel.SearchAsync("new");
                }
            };
            panel.Release(); Check.True(reentered); await fresh!;
            var current = panel.ViewModel.Results.Single(); Check.Contains("new", panel.ViewModel.Heading); Check.Equal(1, f.Subscribers);
            hold.SetResult(MoviePilotTransport.Reply("[]")); await old;
            Check.Same(current, panel.ViewModel.Results.Single()); Check.False(panel.ViewModel.Busy);
            panel.Release();
        });
        Test("清空词同步 Ready 通知重入新查询，旧空态不清结果与新标题", async () =>
        {
            using var f = new MoviePilotFixture(); await f.ConnectAsync();
            using var vm = new MoviePilotSearchViewModel(); vm.Attach(f.Service);
            var hold = new TaskCompletionSource<System.Net.Http.HttpResponseMessage?>();
            f.Http.Before = (request, _) => request.Path == "media/search" && request.Query.Contains("old", StringComparison.Ordinal)
                ? hold.Task : Task.FromResult<System.Net.Http.HttpResponseMessage?>(null);
            var old = vm.SearchAsync("old"); await Check.Until(() => vm.Busy);
            Task? fresh = null; var reentered = false;
            vm.PropertyChanged += (_, args) =>
            {
                if (!reentered && args.PropertyName == nameof(vm.IsReady) && vm.IsReady)
                { reentered = true; fresh = vm.SearchAsync("new"); }
            };
            await vm.SearchAsync(""); await fresh!; Check.Contains("new", vm.Heading);
            Check.Equal(1, vm.Results.Count); Check.False(vm.ShowEmptyNotice); Check.False(vm.Busy);
            hold.SetResult(MoviePilotTransport.Reply("[]")); await old; Check.Equal(1, vm.Results.Count);
        });
        Test("Heading 同步通知重入新查询，旧入口不得再发自己的请求", async () =>
        {
            using var f = new MoviePilotFixture(); await f.ConnectAsync();
            using var vm = new MoviePilotSearchViewModel(); vm.Attach(f.Service);
            var reentered = false; Task? fresh = null;
            vm.PropertyChanged += (_, args) =>
            {
                if (!reentered && args.PropertyName == nameof(vm.Heading))
                { reentered = true; fresh = vm.SearchAsync("new"); }
            };
            await vm.SearchAsync("old"); await fresh!; Check.Equal(1, f.Http.Searches);
            Check.Contains("new", vm.Heading); Check.Equal(1, vm.Results.Count);
        });
        Test("50次离页的面板/VM/行/图片/回调均弱引用回收，旧队列保留也不保留页面", async () =>
        {
            using var f = new MoviePilotFixture(); await f.ConnectAsync();
            var references = new List<WeakReference>();
            for (var i = 0; i < 50; i++) references.AddRange(await CreateReleasedAsync(f));
            Check.Equal(0, f.Subscribers);
            Check.True(DispatcherQueue.Pending.Count >= 50, "故意保留旧队列以证明它不成为根");
            Collect();
            Check.Equal(0, references.Count(reference => reference.IsAlive));
            DispatcherQueue.Drain();
        });
        Test("VM保留也必须解除页面确认/资源/季/媒体闭包与结果图片", async () =>
        {
            using var f = new MoviePilotFixture(); await f.ConnectAsync();
            using var vm = new MoviePilotSearchViewModel(); vm.Attach(f.Service);
            var owner = InstallClosures(vm);
            await vm.SearchAsync("匿名"); var image = CapturePoster(vm);
            vm.Release(); Collect();
            Check.False(owner.IsAlive, "释放后仍保留页面闭包"); Check.False(image.IsAlive, "释放后仍保留旧图片"); Check.Equal(0, f.Subscribers);
        });
        Test("迟到 success 被离页取消，新查询仍拥有结果/忙态", async () =>
        {
            using var f = new MoviePilotFixture(); await f.ConnectAsync();
            var panel = new MoviePilotSearchPanel(); panel.Attach(f.Service, new Launcher());
            var hold = new TaskCompletionSource<System.Net.Http.HttpResponseMessage?>();
            CancellationToken oldToken = default;
            f.Http.Before = (request, token) =>
            {
                if (request.Path != "media/search" || !request.Query.Contains("old", StringComparison.Ordinal))
                    return Task.FromResult<System.Net.Http.HttpResponseMessage?>(null);
                oldToken = token; return hold.Task;
            };
            var old = panel.SearchAsync("old"); await Check.Until(() => oldToken.CanBeCanceled);
            panel.Release(); Check.True(oldToken.IsCancellationRequested);
            panel.Attach(f.Service, new Launcher()); await panel.SearchAsync("new");
            var fresh = panel.ViewModel.Results.Single();
            hold.SetResult(MoviePilotTransport.Reply("""[{"title":"迟到旧结果","type":"电影","media_source":"themoviedb","media_id":"old"}]"""));
            await old; DispatcherQueue.Drain();
            Check.Same(fresh, panel.ViewModel.Results.Single()); Check.False(panel.ViewModel.Busy);
            Check.False(panel.ViewModel.NoticeOpen); panel.Release();
        });
        Test("迟到 error 不报新访问错误，换服务时旧发送者也无权更新", async () =>
        {
            using var oldService = new MoviePilotFixture(); using var freshService = new MoviePilotFixture();
            await oldService.ConnectAsync(); await freshService.ConnectAsync();
            using var vm = new MoviePilotSearchViewModel(); vm.Attach(oldService.Service);
            var hold = new TaskCompletionSource<System.Net.Http.HttpResponseMessage?>();
            oldService.Http.Before = (request, _) => request.Path == "media/search" ? hold.Task : Task.FromResult<System.Net.Http.HttpResponseMessage?>(null);
            var handler = oldService.Handlers.Single(); var old = vm.SearchAsync("旧词");
            vm.Release(); vm.Attach(freshService.Service); await vm.SearchAsync("新词");
            var row = vm.Results.Single(); handler(oldService.Service, EventArgs.Empty);
            hold.SetException(new HttpRequestException("匿名迟到失败")); await old;
            Check.Same(row, vm.Results.Single()); Check.False(vm.NoticeOpen); Check.False(vm.Busy);
            Check.Equal(0, oldService.Subscribers); Check.Equal(1, freshService.Subscribers);
        });
        Test("新查询/空词都释放上批图片，订阅季旧finally不移除重开访问的操作锁", async () =>
        {
            using var f = new MoviePilotFixture(); await f.ConnectAsync();
            f.Http.SearchJson = """[{"title":"匿名剧","type":"电视剧","media_source":"themoviedb","media_id":"42","poster_path":"https://poster.invalid/fixture.jpg"}]""";
            using var vm = new MoviePilotSearchViewModel(); vm.Attach(f.Service);
            var first = new TaskCompletionSource<MoviePilotSubscribeReport>(); var second = new TaskCompletionSource<MoviePilotSubscribeReport>(); var picks = 0;
            vm.UseSeasonPicker((_, _) => { picks++; return first.Task; });
            await vm.SearchAsync("一词"); var row = vm.Results.Single(); var oldImage = row.Poster!;
            var oldAction = row.SubscribeCommand.ExecuteAsync(null); Check.Equal(1, picks);
            vm.Release(); Check.Null(row.Poster); Check.Equal(0, oldImage.Subscribers);
            vm.Attach(f.Service); vm.UseSeasonPicker((_, _) => { picks++; return second.Task; });
            await vm.SearchAsync("二词"); var fresh = vm.Results.Single();
            var newAction = fresh.SubscribeCommand.ExecuteAsync(null); Check.Equal(2, picks);
            first.SetResult(MoviePilotSubscribeReport.Cancelled); await oldAction;
            Check.Equal(MoviePilotSubscribeState.Working, fresh.State);
            var alias = new MoviePilotResult(fresh.Media, _ => Task.CompletedTask, _ => Task.CompletedTask);
            // Actual callback plus a same-identity extra current row tests the VM's per-visit lock.
            var method = typeof(MoviePilotSearchViewModel).GetMethod("SubscribeAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
            vm.Results.Add(alias); await (Task)method.Invoke(vm, [alias])!;
            Check.Equal(2, picks);
            second.SetResult(MoviePilotSubscribeReport.Cancelled); await newAction;
            var freshImage = fresh.Poster!;
            await vm.SearchAsync(""); Check.Equal(0, vm.Results.Count); Check.Null(fresh.Poster); Check.Equal(0, freshImage.Subscribers);
            Check.Equal(0, f.Http.Writes);
        });
        Test("同步 Busy 通知重入新查询，只新查询发读取；永久 Dispose 不可重新 Attach", async () =>
        {
            using var f = new MoviePilotFixture(); await f.ConnectAsync();
            using var vm = new MoviePilotSearchViewModel(); vm.Attach(f.Service);
            Task? replacement = null; var once = false;
            vm.PropertyChanged += (_, args) =>
            {
                if (!once && args.PropertyName == nameof(vm.Busy) && vm.Busy)
                { once = true; replacement = vm.SearchAsync("new"); }
            };
            await vm.SearchAsync("old"); await replacement!;
            Check.Equal(1, f.Http.Searches); Check.Contains("new", vm.Heading);
            vm.Dispose(); vm.Attach(f.Service); await vm.SearchAsync("不得重开");
            Check.Equal(0, f.Subscribers); Check.Equal(1, f.Http.Searches);
        });
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference[]> CreateReleasedAsync(MoviePilotFixture f)
    {
        var panel = new MoviePilotSearchPanel(); var callbackOwner = new CallbackOwner();
        panel.Attach(f.Service, new Launcher(), callbackOwner.Open);
        await panel.SearchAsync("匿名");
        var row = panel.ViewModel.Results.Single(); var poster = row.Poster!;
        var refs = new[] { new WeakReference(panel), new WeakReference(panel.ViewModel), new WeakReference(row),
            new WeakReference(poster), new WeakReference(poster.Payload), new WeakReference(callbackOwner) };
        f.Handlers.Single()(f.Service, EventArgs.Empty);
        panel.Release(); return refs;
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CapturePoster(MoviePilotSearchViewModel vm) => new(vm.Results.Single().Poster!);
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference InstallClosures(MoviePilotSearchViewModel vm)
    {
        var owner = new CallbackOwner();
        vm.UseConfirm(owner.Confirm); vm.UseResourceOpener(owner.Resources);
        vm.UseSeasonPicker(owner.Picker); vm.UseMediaOpener(owner.Open);
        return new(owner);
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void Collect() { for (var i = 0; i < 3; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); } }
    private sealed class CallbackOwner
    {
        internal void Open(MoviePilotMedia media, MoviePilotSubscription? subscription) { }
        internal Task<bool> Confirm(string title, string message, string primary) => Task.FromResult(false);
        internal Task Resources(MoviePilotMedia media) => Task.CompletedTask;
        internal Task<MoviePilotSubscribeReport> Picker(MoviePilotMedia media, CancellationToken token) => Task.FromResult(MoviePilotSubscribeReport.Cancelled);
    }
    private static string Between(string source, string start, string end)
    {
        var begin = source.IndexOf(start, StringComparison.Ordinal); Check.True(begin >= 0);
        var finish = source.IndexOf(end, begin + start.Length, StringComparison.Ordinal); Check.True(finish > begin);
        return source[begin..finish];
    }
}
