using System.Collections;
using System.Net;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json;
using Momoka.Configuration;
using Momoka.MoviePilot;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>Exercises the compiled production history view model through its internal lifecycle entry points.</summary>
internal static class MoviePilotSubscriptionHistoryViewTests
{
    private const string MoviePath = "subscribe/history/%E7%94%B5%E5%BD%B1";
    private const string SeriesPath = "subscribe/history/%E7%94%B5%E8%A7%86%E5%89%A7";
    private const string Login = "{\"access_token\":\"anonymous-history-token\",\"token_type\":\"bearer\",\"user_name\":\"fixture\",\"super_user\":true}";

    internal static int Run(string shellAssemblyPath, string sourceRoot)
    {
        var shell = LoadShell(shellAssemblyPath, sourceRoot);
        MoviePilotSubscriptionLogsViewTests.Register(shell.Assembly);

        Test("MoviePilot 订阅历史视图：查看活动把历史归档记录交给 history=true 活动弹窗", () =>
        {
            var source = File.ReadAllText(Path.Combine(sourceRoot, "src", "Momoka.Shell", "Views", "MoviePilotSubscriptionHistoryView.xaml.cs"));
            var start = source.IndexOf("activity.Click +=", StringComparison.Ordinal);
            var end = source.IndexOf("delete.Click +=", start, StringComparison.Ordinal);
            Assert.True(start >= 0 && end > start, "历史页必须保留活动按钮与删除按钮的独立接线");
            var handler = source[start..end];
            Assert.Contains("MoviePilotSubscriptionActions.ActivityAsync(this, item, service", handler);
            Assert.Contains("() => ViewModel.Owns(item)", handler);
            Assert.Contains("history: true", handler);
            Assert.Contains("SetAutomationId(activity, $\"SubscriptionHistoryActivity_{item.Id}\")", source);
            Assert.Contains("SetAutomationId(delete, $\"SubscriptionHistoryDelete_{item.Id}\")", source);
        });

        Test("MoviePilot 历史：续页失败把错误说明与续读键带回视口并还焦", () =>
        {
            var views = Path.Combine(sourceRoot, "src", "Momoka.Shell", "Views");
            var xaml = File.ReadAllText(Path.Combine(views, "MoviePilotSubscriptionHistoryView.xaml"));
            var rows = xaml.IndexOf("x:Name=\"Rows\"", StringComparison.Ordinal);
            var notice = xaml.IndexOf("x:Name=\"Notice\"", StringComparison.Ordinal);
            var more = xaml.IndexOf("x:Name=\"More\"", StringComparison.Ordinal);
            Assert.True(rows > 0 && notice > rows && more > notice, "续页失败说明应紧挨在记录与续读键之间");
            var code = File.ReadAllText(Path.Combine(views, "MoviePilotSubscriptionHistoryView.xaml.cs"));
            Assert.Contains("_morePending = true;", code);
            Assert.Contains("ViewModel.NoticeOpen && More.Visibility == Visibility.Visible", code);
            Assert.Contains("RevealFooter(focusMore: true)", code);
            Assert.Contains("More.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = 1 })", code);
            Assert.Contains("if (focusMore) More.Focus(FocusState.Keyboard);", code);
        });

        Test("MoviePilot 历史：英文季号、原始片名与取消删除", () =>
        {
            const string first = SeriesPath + "?page=1&count=30";
            const string name = "播放 {0}\n搜索\n星河";
            using var transport = BaseTransport().Answer(first, JsonSerializer.Serialize(new[]
            {
                new { id = 777, name, type = "电视剧", year = 2026, season = 0, media_source = "themoviedb", media_id = "42" }
            })).Header(first, "X-Total-Count", "1");
            using var service = Service(transport);
            EnsureConnected(service);
            var vm = shell.CreateViewModel();
            var language = shell.Assembly.GetType("Momoka.Shell.Localization.UiText", true)!.GetProperty("Language")!;
            var previous = language.GetValue(null);
            try
            {
                language.SetValue(null, UiLanguages.English);
                var prompt = "";
                shell.Attach(vm, service, "电视剧", canChooseType: false, (_, message, _) =>
                {
                    prompt = message;
                    return Task.FromResult(false);
                });
                shell.InvokeTask(vm, "ActivateAsync").GetAwaiter().GetResult();
                var item = shell.Items(vm).Single();
                Assert.False(((Task<bool>)shell.Invoke(vm, "DeleteAsync", item)).GetAwaiter().GetResult());
                Assert.Equal("1 history record", shell.Get<string>(vm, "CountText"));
                Assert.Equal($"Delete the completed/archived history for “{name} (2026) · Season 0”? This will not cancel the current subscription.", prompt);
                Assert.Equal(0, transport.Count("subscribe/history/777"));
                Assert.Equal(name, shell.Items(vm).Single().Media.Title);
                Assert.Equal("电视剧", shell.Get<string>(vm, "MediaType"));
                var views = Path.Combine(sourceRoot, "src", "Momoka.Shell", "Views");
                var history = File.ReadAllText(Path.Combine(views, "MoviePilotSubscriptionHistoryView.xaml.cs"));
                Assert.Contains("Text = MoviePilotSubscriptionText.Title(item)", history);
                Assert.Contains("Text = MoviePilotSubscriptionText.Metadata(item)", history);
                Assert.DoesNotContain("UiText.Translate(message)", history);
                Assert.Contains("Text = MoviePilotSubscriptionText.Title(subscription)", File.ReadAllText(Path.Combine(views, "MoviePilotSubscriptionEditor.xaml.cs")));
            }
            finally { language.SetValue(null, previous); shell.Detach(vm); }
        });

        Test("MoviePilot 历史：总数区分单复数，缺失响应头时保留失败与重试", () =>
        {
            const string first = MoviePath + "?page=1&count=30";
            var language = shell.Assembly.GetType("Momoka.Shell.Localization.UiText", true)!.GetProperty("Language")!;
            var previous = language.GetValue(null);
            try
            {
                foreach (var (count, total, chinese, english) in new[]
                {
                    (0, true, "共 0 条历史", "0 history records"), (0, false, "", ""),
                    (1, true, "共 1 条历史", "1 history record"), (1, false, "", ""),
                    (2, true, "共 2 条历史", "2 history records"), (2, false, "", "")
                })
                {
                    using var transport = BaseTransport().Answer(first, Page(count, 100, "电影"));
                    if (total) transport.Header(first, "X-Total-Count", count.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    using var service = Service(transport);
                    EnsureConnected(service);
                    var vm = shell.CreateViewModel();
                    try
                    {
                        shell.Attach(vm, service, "电影", canChooseType: false, (_, _, _) => Task.FromResult(false));
                        shell.InvokeTask(vm, "ActivateAsync").GetAwaiter().GetResult();
                        Assert.Equal(total ? count : 0, shell.Items(vm).Count);
                        Assert.Equal(!total, shell.Get<bool>(vm, "NoticeOpen"));
                        Assert.Equal(!total, shell.Get<bool>(vm, "CanRetry"));
                        language.SetValue(null, UiLanguages.English);
                        Assert.Equal(english, shell.Get<string>(vm, "CountText"));
                        language.SetValue(null, UiLanguages.Chinese);
                        Assert.Equal(chinese, shell.Get<string>(vm, "CountText"));
                    }
                    finally { shell.Detach(vm); }
                }
            }
            finally { language.SetValue(null, previous); }
        });

        Test("MoviePilot 订阅历史 VM：仅首屏读取失败可重试，成功空态收起重试", () =>
        {
            const string first = MoviePath + "?page=1&count=30";
            using var transport = BaseTransport().Answer(first, HttpStatusCode.BadRequest, "{}");
            using var service = Service(transport);
            EnsureConnected(service);
            var vm = shell.CreateViewModel();
            try
            {
                shell.Attach(vm, service, "电影", canChooseType: false, (_, _, _) => Task.FromResult(false));
                Assert.False(shell.Get<bool>(vm, "CanRetry"));
                shell.InvokeTask(vm, "ActivateAsync").GetAwaiter().GetResult();
                Assert.True(shell.Get<bool>(vm, "CanRetry"), "首次读取失败时未开放重试");
                Assert.False(shell.Get<bool>(vm, "Empty"));
                transport.Answer(first, "[]").Header(first, "X-Total-Count", "0");
                shell.InvokeTask(vm, "ReloadAsync").GetAwaiter().GetResult();
                Assert.Equal(2, transport.Count(first));
                Assert.True(shell.Get<bool>(vm, "Empty"), "重试成功后未显示空态");
                Assert.False(shell.Get<bool>(vm, "CanRetry"));
            }
            finally { shell.Detach(vm); }
        });

        Test("MoviePilot 订阅历史 VM：电影分页去重、电视剧切换与重新读取", () =>
        {
            Assert.Equal("电影", shell.MediaTypeAt(0));
            Assert.Equal("电视剧", shell.MediaTypeAt(1));
            Assert.Equal("", shell.MediaTypeAt(-1));
            using var transport = BaseTransport()
                .Answer(MoviePath + "?page=1&count=30", Page(30, 100, "电影"))
                .Answer(MoviePath + "?page=2&count=30", Page(1, 130, "电影"))
                .Answer(SeriesPath + "?page=1&count=30", Page(1, 500, "电视剧"))
                .Header(MoviePath + "?page=1&count=30", "X-Total-Count", "31")
                .Header(MoviePath + "?page=2&count=30", "X-Total-Count", "31")
                .Header(SeriesPath + "?page=1&count=30", "X-Total-Count", "1");
            using var service = Service(transport); EnsureConnected(service);
            var vm = shell.CreateViewModel();
            try
            {
                shell.Attach(vm, service, "电影", canChooseType: true, (_, _, _) => Task.FromResult(false));
                shell.InvokeTask(vm, "ActivateAsync").GetAwaiter().GetResult();
                Assert.Equal(30, shell.Items(vm).Count);
                Assert.True(shell.Get<bool>(vm, "HasMore"));
                shell.InvokeTask(vm, "LoadMoreAsync").GetAwaiter().GetResult();
                Assert.Equal(31, shell.Items(vm).Count);
                Assert.Equal(1, transport.Count(MoviePath + "?page=1&count=30"));
                Assert.Equal(1, transport.Count(MoviePath + "?page=2&count=30"));
                Assert.Equal("2", Query(transport.SentTo(MoviePath).Last().Url)["page"]);

                shell.InvokeTask(vm, "SetMediaTypeAsync", "电视剧").GetAwaiter().GetResult();
                Assert.Equal("电视剧", shell.Get<string>(vm, "MediaType"));
                Assert.Equal(1, shell.Items(vm).Count);
                Assert.Equal(500, shell.Items(vm).Single().Id);

                shell.InvokeTask(vm, "ReloadAsync").GetAwaiter().GetResult();
                Assert.Equal(2, transport.Count(SeriesPath + "?page=1&count=30"));
                Assert.Equal("1", Query(transport.SentTo(SeriesPath).Last().Url)["page"]);
            }
            finally { shell.Detach(vm); }
        });

        Test("MoviePilot 订阅历史 VM：删除后补页失败保留首页，可续读去重且不重发删除", () =>
        {
            const string first = MoviePath + "?page=1&count=30";
            const string second = MoviePath + "?page=2&count=30";
            const string remove = "subscribe/history/100";
            using var transport = BaseTransport()
                .Answer(first, Page(30, 100, "电影"))
                .Answer(second, Page(2, 130, "电影"))
                .Header(first, "X-Total-Count", "32")
                .Header(second, "X-Total-Count", "32")
                .Answer(remove, "{\"success\":true,\"data\":{\"status\":\"deleted\"}}");
            transport.When(remove, RefreshAfterRemoval);
            using var service = Service(transport);
            EnsureConnected(service);
            var vm = shell.CreateViewModel();
            try
            {
                shell.Attach(vm, service, "电影", canChooseType: true, (_, _, _) => Task.FromResult(true));
                shell.InvokeTask(vm, "ActivateAsync").GetAwaiter().GetResult();
                shell.InvokeTask(vm, "LoadMoreAsync").GetAwaiter().GetResult();
                Assert.Equal(32, shell.Items(vm).Count);
                Assert.True(((Task<bool>)shell.Invoke(vm, "DeleteAsync", shell.Items(vm).First())).GetAwaiter().GetResult());
                Assert.True(shell.Get<bool>(vm, "NoticeOpen"));
                Assert.False(shell.Get<bool>(vm, "Busy"));
                Assert.False(shell.Get<bool>(vm, "CanRetry"), "第二页失败应保留加载更多，避免重读第一页");
                Assert.True(shell.Get<bool>(vm, "HasMore"));
                Assert.True(shell.Items(vm).Select(item => item.Id).SequenceEqual(Enumerable.Range(101, 30)));
                transport.Answer(second, Page(2, 130, "电影"));
                shell.InvokeTask(vm, "LoadMoreAsync").GetAwaiter().GetResult();
                Assert.False(shell.Get<bool>(vm, "NoticeOpen"));
                Assert.False(shell.Get<bool>(vm, "HasMore"));
                Assert.True(shell.Items(vm).Select(item => item.Id).SequenceEqual(Enumerable.Range(101, 31)));
                Assert.Equal("1,2,1,2,2", string.Join(',', transport.SentTo(MoviePath).Select(read => Query(read.Url)["page"])));
                Assert.Equal("DELETE", transport.Only(remove).Method);
            }
            finally { shell.Detach(vm); }

            void RefreshAfterRemoval() => transport.Answer(first, Page(30, 101, "电影")).Answer(second, "{}")
                .Header(first, "X-Total-Count", "31").Header(second, "X-Total-Count", "31");
        });

        Test("MoviePilot 订阅历史 VM：离开页面取消请求，连接身份变化清空旧卡片", () =>
        {
            using var transport = new BlockingHistoryTransport(MoviePath);
            var settings = Settings();
            using var service = new MoviePilotService(new MoviePilotClient(transport),
                new MoviePilotCredentials(PassthroughSecretProtector.Instance), settings);
            EnsureConnected(service);
            var vm = shell.CreateViewModel();
            try
            {
                shell.Attach(vm, service, "电影", canChooseType: false, (_, _, _) => Task.FromResult(false));
                var loading = shell.InvokeTask(vm, "ActivateAsync");
                transport.HistoryRequestEntered.Task.GetAwaiter().GetResult();
                shell.Invoke(vm, "Deactivate");
                loading.GetAwaiter().GetResult();
                Assert.False(shell.Get<bool>(vm, "Busy"));
                Assert.Equal(0, shell.Items(vm).Count);

                transport.ReleaseHistory();
                shell.InvokeTask(vm, "ActivateAsync").GetAwaiter().GetResult();
                Assert.Equal(1, shell.Items(vm).Count);
                settings.MoviePilot.Username = "another-anonymous-user";
                Assert.Equal(0, shell.Items(vm).Count);
                Assert.True(shell.Get<bool>(vm, "NoticeOpen"));
                Assert.Contains("连接已改变，请重新连接后再打开订阅库", shell.Get<string>(vm, "Notice"));
                Assert.False(shell.Get<bool>(vm, "CanRetry"));
            }
            finally { shell.Detach(vm); transport.ReleaseHistory(); }
        });

        Test("MoviePilot 订阅历史 VM：拒绝确认不删除，连接取消期间确认返回也不发删除", () =>
        {
            using var transport = HistoryWithSingleItem();
            using var service = Service(transport); EnsureConnected(service);
            var vm = shell.CreateViewModel();
            try
            {
                shell.Attach(vm, service, "电影", canChooseType: true, (_, _, _) => Task.FromResult(false));
                shell.InvokeTask(vm, "ActivateAsync").GetAwaiter().GetResult();
                var item = shell.Items(vm).Single();
                var deleted = (Task<bool>)shell.Invoke(vm, "DeleteAsync", item);
                Assert.False(deleted.GetAwaiter().GetResult());
                Assert.Equal(0, transport.Count("subscribe/history/777"));

                var confirmEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                shell.Detach(vm);
                shell.Attach(vm, service, "电影", canChooseType: true, (_, _, _) =>
                {
                    confirmEntered.TrySetResult();
                    return answer.Task;
                });
                shell.InvokeTask(vm, "ActivateAsync").GetAwaiter().GetResult();
                item = shell.Items(vm).Single();
                deleted = (Task<bool>)shell.Invoke(vm, "DeleteAsync", item);
                confirmEntered.Task.GetAwaiter().GetResult();
                shell.Invoke(vm, "Detach");
                answer.TrySetResult(true);
                Assert.False(deleted.GetAwaiter().GetResult());
                Assert.Equal(0, transport.Count("subscribe/history/777"));
            }
            finally { shell.Detach(vm); }
        });

        Test("MoviePilot 订阅历史 VM：确认删除后刷新当前页，未知回执保留记录", () =>
        {
            using (var transport = HistoryWithSingleItem())
            using (var service = Service(transport))
            {
                EnsureConnected(service);
                var vm = shell.CreateViewModel();
                try
                {
                    shell.Attach(vm, service, "电影", canChooseType: true, (_, _, _) => Task.FromResult(true));
                    shell.InvokeTask(vm, "ActivateAsync").GetAwaiter().GetResult();
                    transport.When("subscribe/history/777", () =>
                        transport.Answer(MoviePath + "?page=1&count=30", "{\"success\":true,\"data\":[]}"));
                    Assert.True(((Task<bool>)shell.Invoke(vm, "DeleteAsync", shell.Items(vm).Single())).GetAwaiter().GetResult());
                    Assert.Equal("DELETE", transport.Only("subscribe/history/777").Method);
                    var historyPages = transport.SentTo(MoviePath).Select(read => Query(read.Url)["page"]).ToArray();
                    Assert.Equal("1,1", string.Join(',', historyPages));
                    Assert.Equal(0, shell.Items(vm).Count);
                }
                finally { shell.Detach(vm); }
            }

            using (var transport = BaseTransport()
                .Answer(MoviePath + "?page=1&count=30", Page(30, 100, "电影"))
                .Answer(MoviePath + "?page=2&count=30", Page(1, 130, "电影"))
                .Answer("subscribe/history/130", "{\"success\":true,\"data\":{\"status\":\"deleted\"}}")
                .Header(MoviePath + "?page=1&count=30", "X-Total-Count", "31")
                .Header(MoviePath + "?page=2&count=30", "X-Total-Count", "31"))
            using (var service = Service(transport))
            {
                EnsureConnected(service);
                var vm = shell.CreateViewModel();
                try
                {
                    shell.Attach(vm, service, "电影", canChooseType: true, (_, _, _) => Task.FromResult(true));
                    shell.InvokeTask(vm, "ActivateAsync").GetAwaiter().GetResult();
                    shell.InvokeTask(vm, "LoadMoreAsync").GetAwaiter().GetResult();
                    transport.When("subscribe/history/130", () =>
                    {
                        transport.Answer(MoviePath + "?page=1&count=30", Page(30, 100, "电影"));
                        transport.Answer(MoviePath + "?page=2&count=30", "[]");
                        transport.Header(MoviePath + "?page=2&count=30", "X-Total-Count", "30");
                    });
                    Assert.True(((Task<bool>)shell.Invoke(vm, "DeleteAsync", shell.Items(vm).Last())).GetAwaiter().GetResult(), "删除第二页末项应成功");
                    var pages = transport.SentTo(MoviePath).Select(read => Query(read.Url)["page"]).ToArray();
                    Assert.Equal("1,2,1,2", string.Join(',', pages));
                    Assert.Equal(30, shell.Items(vm).Count);
                }
                finally { shell.Detach(vm); }
            }

            using (var transport = HistoryWithSingleItem(deleteReply: "{\"success\":true,\"data\":{\"status\":\"unknown\"}}"))
            using (var service = Service(transport))
            {
                EnsureConnected(service);
                var vm = shell.CreateViewModel();
                try
                {
                    shell.Attach(vm, service, "电影", canChooseType: true, (_, _, _) => Task.FromResult(true));
                    shell.InvokeTask(vm, "ActivateAsync").GetAwaiter().GetResult();
                    Assert.False(((Task<bool>)shell.Invoke(vm, "DeleteAsync", shell.Items(vm).Single())).GetAwaiter().GetResult());
                    Assert.Equal(1, shell.Items(vm).Count);
                    Assert.True(shell.Get<bool>(vm, "NoticeOpen"), "未确认删除回执时应显示提示");
                    Assert.False(shell.Get<bool>(vm, "CanRetry"), "删除失败不应出现首屏重试");
                    Assert.Equal(1, transport.Count("subscribe/history/777"));
                }
                finally { shell.Detach(vm); }
            }
        });

        return TestHarness.Run();
    }

    private static StubTransport BaseTransport() => new StubTransport()
        .Answer("login/access-token", Login)
        .Answer("subscribe/", "{\"success\":true,\"data\":[]}");

    private static StubTransport HistoryWithSingleItem(string deleteReply = "{\"success\":true,\"data\":{\"status\":\"deleted\"}}") =>
        BaseTransport()
            .Answer(MoviePath + "?page=1&count=30", Page(1, 777, "电影"))
            .Answer("subscribe/history/777", deleteReply)
            .Header(MoviePath + "?page=1&count=30", "X-Total-Count", "1");

    private static MoviePilotService Service(StubTransport transport) => new(new MoviePilotClient(transport),
        new MoviePilotCredentials(PassthroughSecretProtector.Instance), Settings());

    private static AppSettings Settings()
    {
        var settings = new AppSettings();
        settings.MoviePilot.Enabled = true;
        settings.MoviePilot.Url = "https://fixture.invalid:3001";
        settings.MoviePilot.Username = "fixture";
        new MoviePilotCredentials(PassthroughSecretProtector.Instance).SetPassword(settings.MoviePilot, "fixture-password");
        return settings;
    }

    private static void EnsureConnected(MoviePilotService service) =>
        service.SubscriptionsAsync(CancellationToken.None).GetAwaiter().GetResult();

    private static string Page(int count, int firstId, string type) => JsonSerializer.Serialize(Enumerable.Range(0, count)
        .Select(index => new { id = firstId + index, name = "匿名历史 " + (firstId + index), type, media_source = "themoviedb", media_id = "42", season = type == "电视剧" ? 1 : (int?)null }));

    private static Dictionary<string, string> Query(string url) => new Uri(url).Query.TrimStart('?')
        .Split('&', StringSplitOptions.RemoveEmptyEntries).Select(part => part.Split('=', 2))
        .ToDictionary(part => part[0], part => Uri.UnescapeDataString(part[1]), StringComparer.Ordinal);

    private sealed class ShellAccess
    {
        private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        private readonly Type _viewModel;

        internal Assembly Assembly { get; }
        internal ShellAccess(Assembly assembly)
        {
            Assembly = assembly;
            _viewModel = assembly.GetType("Momoka.Shell.ViewModels.MoviePilotSubscriptionHistoryViewModel", true)!;
        }
        internal object CreateViewModel() => Activator.CreateInstance(_viewModel)!;
        internal string MediaTypeAt(int index)
        {
            var view = _viewModel.Assembly.GetType("Momoka.Shell.Views.MoviePilotSubscriptionHistoryView", true)!;
            return (string)view.GetMethod("MediaTypeAt", Members)!.Invoke(null, [index])!;
        }
        internal object Invoke(object target, string name, params object?[] args)
        {
            var method = target.GetType().GetMethod(name, Members) ?? throw new AssertionException($"缺少历史 VM 入口 {name}");
            try { return method.Invoke(target, args)!; }
            catch (TargetInvocationException error) when (error.InnerException is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerException).Throw();
                throw;
            }
        }
        internal Task InvokeTask(object target, string name, params object?[] args) => (Task)Invoke(target, name, args);
        internal void Attach(object vm, MoviePilotService service, string type, bool canChooseType, Func<string, string, string, Task<bool>> confirm) =>
            Invoke(vm, "Attach", service, type, canChooseType, confirm);
        internal void Detach(object vm) => Invoke(vm, "Detach");
        internal T Get<T>(object target, string name) => (T)target.GetType().GetProperty(name, Members)!.GetValue(target)!;
        internal List<MoviePilotSubscription> Items(object vm) => ((IEnumerable)Get<object>(vm, "Items")).Cast<MoviePilotSubscription>().ToList();
    }

    private static ShellAccess LoadShell(string shellAssemblyPath, string sourceRoot)
    {
        var root = Path.GetFullPath(sourceRoot);
        var path = Path.GetFullPath(shellAssemblyPath);
        var releaseRoot = Path.Combine(root, "src", "Momoka.Shell", "bin", "x64", "Release") + Path.DirectorySeparatorChar;
        if (!File.Exists(Path.Combine(root, "Momoka.sln")) || !File.Exists(path)
            || !path.StartsWith(releaseRoot, StringComparison.OrdinalIgnoreCase) || Path.GetFileName(path) != "Momoka.dll")
            throw new InvalidOperationException("必须提供指定工作树当前 x64 Release Shell DLL");
        var directory = Path.GetDirectoryName(path)!;
        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            var candidate = Path.Combine(directory, name.Name + ".dll");
            return File.Exists(candidate) ? context.LoadFromAssemblyPath(candidate) : null;
        };
        return new ShellAccess(AssemblyLoadContext.Default.LoadFromAssemblyPath(path));
    }

    private sealed class BlockingHistoryTransport(string historyFragment) : HttpMessageHandler
    {
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource HistoryRequestEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal void ReleaseHistory() => _release.TrySetResult();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath.Contains("login/access-token", StringComparison.Ordinal)) return JsonResponse(Login);
            if (uri.AbsolutePath.EndsWith("/subscribe/", StringComparison.Ordinal)) return JsonResponse("{\"success\":true,\"data\":[]}");
            if (uri.AbsoluteUri.Contains(historyFragment, StringComparison.Ordinal))
            {
                HistoryRequestEntered.TrySetResult();
                await _release.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
                var response = JsonResponse(Page(1, 777, "电影"));
                response.Headers.TryAddWithoutValidation("X-Total-Count", "1");
                return response;
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
        }

        private static HttpResponseMessage JsonResponse(string body) => new(HttpStatusCode.OK)
        { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }
}
