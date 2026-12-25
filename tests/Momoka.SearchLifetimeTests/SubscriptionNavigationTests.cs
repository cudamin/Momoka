using Momoka.MoviePilot;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;

namespace Momoka.Tests
{
    internal static class SubscriptionNavigationTests
    {
        /// <summary>弹窗交回来的一份「提交成功」——导航只看这个，不看弹窗自己怎么收场。</summary>
        private static MoviePilotSubscribeReport Submitted() =>
            new(MoviePilotSubscribeReportKind.Succeeded, "已提交订阅", "匿名", Microsoft.UI.Xaml.Controls.InfoBarSeverity.Success);

        internal static void Register(List<(string Name, Func<Task> Run)> cases)
        {
            void Test(string name, Func<Task> run) => cases.Add(("订阅成功导航 " + name, run));
            Test("电影新增后跳转一次，取消订阅只刷新", async () =>
            {
                var page = new MoviePilotSubscriptionPage();
                page.Setup("电影"); await page.Choose();
                Check.Equal(1, page.Service.Applies); Check.Null(page.Service.Original);
                Check.Equal(1, page.Navigations); Check.Equal(0, page.Refreshes);
                page.Setup("电影", existing: true);
                page.Service.Items = [page.Subscription(7)];
                await page.Choose();
                Check.Equal(1, page.Service.Applies); Check.Same(page.MediaViewModel.MovieSubscription, page.Service.Original);
                Check.Equal(0, page.Navigations); Check.Equal(1, page.Refreshes);
            });
            foreach (var replacement in new[] { true, false })
            {
                Test(replacement ? "同片电影已重建，旧取消按钮不能删除新编号" : "同编号电影已更改洗版模式，旧取消按钮只刷新", async () =>
                {
                    var page = new MoviePilotSubscriptionPage();
                    page.Setup("电影", existing: true);
                    page.Service.Items = [replacement ? page.Subscription(9) : page.Subscription(7, bestVersion: true)];
                    await page.Choose();
                    Check.Equal(0, page.Service.Applies); Check.Equal(0, page.Navigations);
                    Check.Equal(1, page.Refreshes); Check.Equal(0, page.Failures);
                });
            }
            foreach (var subscribed in new[] { false, true })
            {
                Test(subscribed ? "电影已被取消，旧取消按钮只刷新" : "电影已在别处订阅，旧订阅按钮只刷新", async () =>
                {
                    var page = new MoviePilotSubscriptionPage();
                    page.Setup("电影", existing: subscribed);
                    page.Service.Items = subscribed ? [] : [page.Subscription(8)];
                    await page.Choose();
                    Check.Equal(0, page.Service.Applies); Check.Equal(0, page.Navigations);
                    Check.Equal(1, page.Refreshes); Check.Equal(0, page.Failures);
                });
            }
            foreach (var change in new[] { "详情重载", "连接替换", "重载后预读失败" })
            {
                Test($"电影订阅预读期间{change}，旧按钮不提交或覆盖新页面", async () =>
                {
                    var page = new MoviePilotSubscriptionPage();
                    page.Setup("电影");
                    var hold = new TaskCompletionSource<IReadOnlyList<MoviePilotSubscription>>();
                    page.Service.PendingRead = hold.Task;
                    var choosing = page.Choose();
                    if (change == "连接替换") page.Service.CurrentConnection = false;
                    else page.MediaViewModel.Detail = new(page.MediaViewModel.Detail!.Media);
                    if (change == "重载后预读失败") hold.SetException(new InvalidOperationException("旧订阅读取失败"));
                    else hold.SetResult([]);
                    await choosing;
                    Check.Equal(0, page.Service.Applies); Check.Equal(0, page.Navigations);
                    Check.Equal(0, page.Refreshes); Check.Equal(0, page.Failures);
                });
            }
            Test("电影回执不明时重复点订阅不重发", async () =>
            {
                var page = new MoviePilotSubscriptionPage();
                page.Setup("电影");
                page.Service.MediaReview = true;
                await page.Choose();
                Check.Equal(0, page.Service.Applies); Check.True(page.Service.MediaReview);
                Check.Equal(1, page.Confirmations); Check.Equal(0, page.Service.Reads);
                Check.Equal(0, page.Refreshes); Check.Equal(0, page.Navigations);
            });
            RegisterMovieReview(cases);
            Test("电视剧关闭选季不刷新详情，已有订阅也能立即重开", async () =>
            {
                foreach (var existing in new[] { false, true })
                {
                    var page = new MoviePilotSubscriptionPage(); page.Setup("电视剧", existing);
                    var opens = 0;
                    page.Service.Pick = _ => { opens++; return Task.FromResult(MoviePilotSubscribeReport.Cancelled); };
                    await page.Choose(); await page.Choose();
                    Check.Equal(2, opens); Check.Equal(0, page.Refreshes); Check.Equal(0, page.Navigations);
                    Check.Equal(0, page.MediaViewModel.Announces);
                }
            });
            Test("电视剧真正新增后跳转，删除季或部分失败仍回读", async () =>
            {
                var page = new MoviePilotSubscriptionPage(); page.Setup("电视剧");
                page.Service.Pick = _ => { page.Service.Items = [page.Subscription(8)]; return Task.FromResult(Submitted()); };
                await page.Choose(); Check.Equal(1, page.Navigations);
                var notices = page.MediaViewModel.Announces;
                page.Setup("电视剧", existing: true);
                page.Service.Pick = _ => Task.FromResult(new MoviePilotSubscribeReport(MoviePilotSubscribeReportKind.Failed,
                    "部分失败", "匿名", Microsoft.UI.Xaml.Controls.InfoBarSeverity.Error));
                await page.Choose(); Check.Equal(0, page.Navigations); Check.Equal(1, page.Refreshes);
                Check.Equal(notices + 1, page.MediaViewModel.Announces);
                page.Setup("电视剧", existing: true);
                page.Service.Pick = _ => { page.Service.Items = []; return Task.FromResult(Submitted()); };
                await page.Choose(); Check.Equal(0, page.Navigations); Check.Equal(1, page.Refreshes);
            });
            Test("写入失败与页面离开不误跳转", async () =>
            {
                var page = new MoviePilotSubscriptionPage(); page.Setup("电影");
                page.Service.Apply = _ => Task.FromException(new InvalidOperationException("匿名拒绝"));
                await page.Choose(); Check.Equal(0, page.Navigations); Check.Equal(1, page.Failures);
                page.Setup("电影"); var hold = new TaskCompletionSource();
                page.Service.Apply = _ => hold.Task;
                var choosing = page.Choose(); page.Leave(); hold.SetResult(); await choosing;
                Check.Equal(0, page.Navigations); Check.Equal(0, page.Refreshes);
            });
            Test("电影写入后重载详情，仍提示回执不明且不重发", async () =>
            {
                var page = new MoviePilotSubscriptionPage();
                page.Setup("电影");
                var hold = new TaskCompletionSource();
                page.Service.Apply = _ => hold.Task;
                var choosing = page.Choose();
                page.MediaViewModel.Detail = new(page.MediaViewModel.Detail!.Media);
                hold.SetException(new MoviePilotOperationUncertainException("匿名写入回执不明"));
                await choosing;
                Check.Equal(1, page.Service.Applies); Check.Equal(0, page.Navigations);
                Check.Equal(1, page.Refreshes); Check.Equal(1, page.Failures);
            });
            Test("连接替换与重复点击不产生错误跳转或第二次提交", async () =>
            {
                var page = new MoviePilotSubscriptionPage(); page.Setup("电影");
                var hold = new TaskCompletionSource(); page.Service.Apply = _ => hold.Task;
                var choosing = page.Choose(); await page.Choose(); Check.Equal(1, page.Service.Applies);
                page.Service.CurrentConnection = false; hold.SetResult(); await choosing;
                Check.Equal(0, page.Navigations);
            });
        }

        private static void RegisterMovieReview(List<(string Name, Func<Task> Run)> cases)
        {
            void Test(string name, Func<Task> run) => cases.Add(("电影订阅核对 " + name, run));
            static MoviePilotSubscriptionPage Create(bool existing = true)
            {
                var page = new MoviePilotSubscriptionPage();
                page.Setup("电影", existing);
                page.Service.MediaReview = true;
                page.ConfirmAnswer = Task.FromResult(true);
                return page;
            }
            static void StillLocked(MoviePilotSubscriptionPage page)
            {
                Check.True(page.Service.MediaReview); Check.Equal(0, page.Service.ReviewedMedia.Count);
                Check.Equal(0, page.Service.ReviewedIds.Count); Check.Equal(0, page.Service.Applies);
                Check.Equal(0, page.Navigations); Check.False(page.Service.Observing);
            }
            foreach (var existing in new[] { false, true })
            {
                Test(existing ? "确认后只解除当前电影及其编号" : "没有订阅编号仍可核对，电影忽略入口季号", async () =>
                {
                    var page = Create(existing);
                    var media = page.MediaViewModel.Detail!.Media;
                    page.MediaViewModel.Detail = new(media with { Season = 3 });
                    var foreign = page.Subscription(10) with { Media = media with { MediaSource = "douban" } };
                    page.Service.Items = [.. page.Service.Items, foreign];
                    Check.True(page.MovieNeedsReview);
                    await page.ReviewMovieAsync();
                    Check.False(page.MovieNeedsReview); Check.Equal(1, page.Confirmations);
                    Check.Contains(media.Title, page.ReviewMessage!); Check.Contains("MoviePilot", page.ReviewMessage!);
                    Check.Equal(media, page.Service.ReviewedMedia.Single());
                    Check.True(page.Service.ReviewedIds.SequenceEqual(existing ? [7] : Array.Empty<int>()));
                    Check.Equal(1, page.Refreshes); Check.Equal(1, page.Service.Reads);
                    Check.Equal(0, page.Service.Applies); Check.Equal(0, page.Navigations);
                    await page.ReviewMovieAsync();
                    Check.Equal(1, page.Confirmations); Check.Equal(1, page.Service.Reads); Check.False(page.Service.Observing);
                });
            }
            Test("取消已生效时不解旧编号，重入不弹第二次确认", async () =>
            {
                var page = Create();
                var read = new TaskCompletionSource<IReadOnlyList<MoviePilotSubscription>>();
                page.Service.PendingRead = read.Task;
                var pending = page.ReviewMovieAsync();
                await page.ReviewMovieAsync(); await page.Choose();
                Check.Equal(1, page.Confirmations); Check.Equal(1, page.Service.Reads);
                Check.True(page.Service.MediaReview); Check.Equal(0, page.Service.ReviewedIds.Count);
                read.SetResult([]); await pending;
                Check.False(page.MovieNeedsReview); Check.Equal(0, page.Service.ReviewedIds.Count);
                Check.Equal(1, page.Refreshes); Check.Equal(0, page.Service.Applies);
            });
            Test("点击后预读期间出现待核对，保留保护并停止提交", async () =>
            {
                var page = new MoviePilotSubscriptionPage(); page.Setup("电影");
                var read = new TaskCompletionSource<IReadOnlyList<MoviePilotSubscription>>();
                page.Service.PendingRead = read.Task;
                var pending = page.Choose();
                page.Service.MediaReview = true;
                read.SetResult([]); await pending;
                Check.Equal(1, page.Service.Reads); Check.Equal(0, page.Refreshes);
                Check.True(page.MovieNeedsReview); StillLocked(page);
            });
            Test("回执不明后用户明确确认，重读发现新编号时只解除电影保护且不再发订阅", async () =>
            {
                var page = new MoviePilotSubscriptionPage(); page.Setup("电影");
                page.Service.Apply = _ =>
                {
                    page.Service.MediaReview = true;
                    page.Service.Items = [page.Subscription(9)];
                    return Task.FromException(new MoviePilotOperationUncertainException("匿名回执不明"));
                };
                await page.Choose();
                Check.True(page.MovieNeedsReview); Check.Equal(1, page.Service.Applies); Check.Equal(1, page.Failures);
                page.ConfirmAnswer = Task.FromResult(true);
                await page.Choose();
                Check.False(page.MovieNeedsReview); Check.Equal(1, page.Confirmations);
                Check.Equal(0, page.Service.ReviewedIds.Count); Check.Equal(1, page.Service.ReviewedMedia.Count);
                Check.Equal(1, page.Service.Applies); Check.Equal(2, page.Refreshes); Check.Equal(0, page.Navigations);
            });
            Test("无编号时确认，预读期间出现的订阅仍需单独核对管理操作", async () =>
            {
                var page = Create(existing: false);
                var read = new TaskCompletionSource<IReadOnlyList<MoviePilotSubscription>>();
                page.Service.PendingRead = read.Task;
                var pending = page.ReviewMovieAsync();
                Check.Equal(1, page.Confirmations); Check.Equal(1, page.Service.Reads);
                Check.Null(page.MediaViewModel.MovieSubscription);
                read.SetResult([page.Subscription(9)]);
                await pending;
                Check.Equal(page.MediaViewModel.Detail!.Media, page.Service.ReviewedMedia.Single());
                Check.False(page.MovieNeedsReview); Check.Equal(0, page.Service.ReviewedIds.Count);
                Check.Equal(1, page.Refreshes); Check.Equal(0, page.Service.Applies);
                Check.Equal(0, page.Navigations); Check.Equal(0, page.Failures); Check.False(page.Service.Observing);
            });
            Test("电视剧或缺媒体编号不出现电影核对入口", async () =>
            {
                foreach (var type in new[] { "电视剧", "电影" })
                {
                    var page = Create();
                    page.MediaViewModel.Detail = new(page.MediaViewModel.Detail!.Media with { Type = type, MediaId = type == "电影" ? "" : "42" });
                    Check.False(page.MovieNeedsReview); await page.ReviewMovieAsync();
                    Check.Equal(0, page.Confirmations); Check.Equal(0, page.Service.Reads); StillLocked(page);
                }
            });
            foreach (var change in new[] { "取消", "离页", "重载", "换连接", "切回原账号" })
            {
                Test($"确认时{change}不预读不解锁", async () =>
                {
                    var page = Create();
                    var answer = new TaskCompletionSource<bool>(); page.ConfirmAnswer = answer.Task;
                    var pending = page.ReviewMovieAsync();
                    Invalidate(page, change);
                    answer.SetResult(change != "取消"); await pending;
                    Check.Equal(1, page.Confirmations); Check.Equal(0, page.Service.Reads);
                    Check.Equal(0, page.Refreshes); Check.Equal(0, page.Failures); StillLocked(page);
                });
            }
            foreach (var change in new[] { "读取失败", "重复身份", "离页", "重载", "换连接", "切回原账号", "旧连接记录", "改编号", "改模式" })
            {
                Test($"预读时{change}保留核对保护", async () =>
                {
                    var page = Create();
                    var read = new TaskCompletionSource<IReadOnlyList<MoviePilotSubscription>>();
                    page.Service.PendingRead = read.Task;
                    var pending = page.ReviewMovieAsync();
                    Invalidate(page, change);
                    if (change == "读取失败") read.SetException(new MoviePilotException("匿名预读失败"));
                    else read.SetResult(change switch
                    {
                        "重复身份" => [page.Subscription(7), page.Subscription(8)],
                        "旧连接记录" => [page.Subscription(7) with { ConnectionStamp = "old" }],
                        "改编号" => [page.Subscription(9)],
                        "改模式" => [page.Subscription(7, bestVersion: true)],
                        _ => page.Service.Items
                    });
                    await pending;
                    Check.Equal(1, page.Service.Reads); Check.Equal(change is "改编号" or "改模式" ? 1 : 0, page.Refreshes);
                    Check.Equal(change is "读取失败" or "重复身份" ? 1 : 0, page.Failures); StillLocked(page);
                });
            }
            static void Invalidate(MoviePilotSubscriptionPage page, string change)
            {
                if (change == "离页") page.Leave();
                if (change == "重载") page.MediaViewModel.Detail = new(page.MediaViewModel.Detail!.Media);
                if (change is "换连接" or "切回原账号") page.Service.ChangeConnection(change == "切回原账号");
            }
        }
    }
}

namespace Momoka.Shell.Views
{
    // 只替换对话框和服务边界，实际页面生命周期代码由项目链接编译。
    public sealed partial class MoviePilotSubscriptionPage : Microsoft.UI.Xaml.Controls.Page
    {
        private SubscriptionPageRequest? _request;
        private CancellationTokenSource? _pageLifetime;
        internal SubscriptionPageFixtureService Service { get; private set; } = new();
        internal SubscriptionMediaBoundary MediaViewModel { get; } = new();
        internal int Navigations { get; private set; }
        internal int Refreshes { get; private set; }
        internal int Failures => MediaViewModel.Failures;
        internal int Confirmations { get; private set; }
        internal Task<bool> ConfirmAnswer { get; set; } = Task.FromResult(false);
        internal string? ReviewMessage { get; private set; }
        private Task<bool> ConfirmMovieReviewAsync(string title, string message, string primary)
        {
            Confirmations++;
            ReviewMessage = $"{title} {message} {primary}";
            return ConfirmAnswer;
        }
        internal void Setup(string type, bool existing = false)
        {
            _pageLifetime?.Dispose(); _pageLifetime = new();
            Service = new(); Navigations = Refreshes = Confirmations = 0; MediaViewModel.Failures = 0;
            ConfirmAnswer = Task.FromResult(false); ReviewMessage = null;
            MediaViewModel.Detail = new(new MoviePilotMedia { Title = "匿名", Type = type, MediaSource = "themoviedb", MediaId = "42", ConnectionStamp = "fixture" });
            Service.Items = existing ? [Subscription(7)] : [];
            MediaViewModel.MovieSubscription = type == "电影" ? Service.Items.SingleOrDefault() : null;
            MediaViewModel.Seasons = Service.Items.Select(item => new SubscriptionSeasonBoundary(item)).ToArray();
            _request = new(Service, _ => Navigations++);
        }
        internal MoviePilotSubscription Subscription(int id, bool bestVersion = false) => new()
        {
            Id = id,
            Media = MediaViewModel.Detail!.Media,
            ConnectionStamp = "fixture",
            Data = System.Text.Json.JsonSerializer.SerializeToElement(new { id, best_version = bestVersion ? 1 : 0 })
        };
        internal Task Choose() => ChooseSeasonsAsync(null);
        internal void Leave() { _request = null; _pageLifetime?.Cancel(); }
        private Task RefreshSubscriptionStateAsync() { Refreshes++; return Task.CompletedTask; }
    }
    internal sealed record SubscriptionPageRequest(SubscriptionPageFixtureService Service, Action<MoviePilotMedia>? Subscribed);
    public sealed class SubscriptionPageFixtureService
    {
        public bool Available { get; set; } = true;
        public bool CurrentConnection { get; set; } = true;
        public event EventHandler? AvailabilityChanged;
        public bool Observing => AvailabilityChanged is not null;
        public void ChangeConnection(bool restore)
        {
            CurrentConnection = false;
            AvailabilityChanged?.Invoke(this, EventArgs.Empty);
            CurrentConnection = restore;
        }
        public IReadOnlyList<MoviePilotSubscription> Items { get; set; } = [];
        public Func<CancellationToken, Task> Apply { get; set; } = _ => Task.CompletedTask;
        internal Func<CancellationToken, Task<MoviePilotSubscribeReport>> Pick { get; set; } = _ => Task.FromResult(MoviePilotSubscribeReport.Cancelled);
        public int Applies { get; private set; }
        public int Reads { get; private set; }
        public bool MediaReview { get; set; }
        public List<int> ReviewedIds { get; } = [];
        public List<MoviePilotMedia> ReviewedMedia { get; } = [];
        public MoviePilotOperationState SeasonSubscribeState(MoviePilotMedia media, string group = "") =>
            MediaReview && media.Season is null && group.Length == 0 ? MoviePilotOperationState.Uncertain : MoviePilotOperationState.Idle;
        public void ConfirmSeasonSubscriptionReviewed(MoviePilotMedia media, string group = "")
        {
            ReviewedMedia.Add(media);
            if (SeasonSubscribeState(media, group) == MoviePilotOperationState.Uncertain) MediaReview = false;
        }
        public void ConfirmSubscriptionReviewed(MoviePilotSubscription subscription) => ReviewedIds.Add(subscription.Id);
        public MoviePilotSubscription? Original { get; private set; }
        public bool IsCurrentConnection(string stamp) => CurrentConnection && stamp == "fixture";
        public Task<IReadOnlyList<MoviePilotSubscription>>? PendingRead { get; set; }
        public Task<IReadOnlyList<MoviePilotSubscription>> SubscriptionsAsync(CancellationToken token)
        { Reads++; return PendingRead ?? Task.FromResult(Items); }
        public Task ApplyMovieSubscriptionAsync(MoviePilotMedia media, MoviePilotSubscription? existing, CancellationToken token)
        { Applies++; Original = existing; return Apply(token); }
    }
    internal sealed record SubscriptionMediaDetailBoundary(MoviePilotMedia Media);
    internal sealed record SubscriptionSeasonBoundary(MoviePilotSubscription? CurrentSubscription);
    internal sealed class SubscriptionMediaBoundary
    {
        public bool CanInteract { get; set; } = true;
        public MoviePilotSubscription? MovieSubscription { get; set; }
        public SubscriptionMediaDetailBoundary? Detail { get; set; }
        public IReadOnlyList<SubscriptionSeasonBoundary> Seasons { get; set; } = [];
        public string GroupId => "";
        public int Failures { get; set; }
        public int Announces { get; private set; }
        public void OperationFailed(Exception error) => Failures++;
        public void Announce(MoviePilotSubscribeReport report) { Announces++; }
    }
}
