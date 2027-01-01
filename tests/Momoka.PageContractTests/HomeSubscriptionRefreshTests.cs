using Microsoft.UI.Xaml;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.MoviePilot;
using Momoka.Shell.Views;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests
{
    internal static class HomeSubscriptionRefreshTests
    {
        internal static void Register()
        {
            Test("主页订阅两排共享一次读取，标题各自导航，拖动翻页同时开关，离页后均失效", () =>
            {
                using var client = new MoviePilotClient();
                using var service = Service(client);
                var owner = new MoviePilotHomeSubscriptions();
                var destinations = new List<string>();
                try
                {
                    owner.Attach(service, null);
                    owner.UseLibrary(destinations.Add);
                    Assert.True(ReferenceEquals(owner.ViewModel.Movies, owner.Movies.Cards));
                    Assert.True(ReferenceEquals(owner.ViewModel.Series, owner.Series.Cards));
                    Assert.Equal(HomeLayout.FixedTitle(HomeLayout.MoviePilotMovies), owner.Movies.Title);
                    Assert.Equal(HomeLayout.FixedTitle(HomeLayout.MoviePilotSeries), owner.Series.Title);
                    foreach (var enabled in new[] { false, true, false })
                    {
                        owner.ApplyDragPaging(enabled);
                        Assert.Equal(enabled, owner.Movies.DragPaging);
                        Assert.Equal(enabled, owner.Series.DragPaging);
                    }
                    owner.Series.OpenLibrary();
                    owner.Movies.OpenLibrary();
                    owner.CancelForNavigation();
                    owner.Movies.OpenLibrary();
                    owner.Series.OpenLibrary();
                    Assert.True(destinations.SequenceEqual(new[] { HomeLayout.MoviePilotSeries, HomeLayout.MoviePilotMovies }));
                    Assert.Equal(1, owner.ViewModel.Reloads);
                }
                finally { owner.Release(); }
            });
            Test("订阅属主首次加载后停留三分钟不再自动读取", () =>
            {
                using var client = new MoviePilotClient();
                using var service = Service(client);
                var owner = new MoviePilotHomeSubscriptions();
                try
                {
                    owner.Attach(service, null);
                    Assert.Equal(1, owner.ViewModel.Reloads);
                    for (var minute = 0; minute < 3; minute++) DispatcherTimer.Advance(TimeSpan.FromMinutes(1));
                    Assert.Equal(1, owner.ViewModel.Reloads, "停留不应触发新的订阅读取");
                }
                finally { owner.Release(); }
            });
            Test("订阅属主重新进入仍加载一次且释放会取消读取", () =>
            {
                using var client = new MoviePilotClient();
                using var service = Service(client);
                var owner = new MoviePilotHomeSubscriptions();
                owner.Attach(service, null);
                owner.Release();
                var cancelled = owner.ViewModel.Cancels;
                owner.Attach(service, null);
                Assert.Equal(2, owner.ViewModel.Reloads);
                Assert.True(owner.ViewModel.Cancels > cancelled);
                owner.Release();
                DispatcherTimer.Advance(TimeSpan.FromMinutes(2));
                Assert.Equal(2, owner.ViewModel.Reloads);
            });
            Test("主页和独立订阅页的两个属主不会相互取消", () =>
            {
                using var client = new MoviePilotClient();
                using var service = Service(client);
                var home = new MoviePilotHomeSubscriptions();
                var page = new MoviePilotHomeSubscriptions();
                try
                {
                    home.Attach(service, null);
                    page.Attach(service, null);
                    var cancelled = page.ViewModel.Cancels;
                    home.Release();
                    Assert.Equal(cancelled, page.ViewModel.Cancels);
                    DispatcherTimer.Advance(TimeSpan.FromMinutes(2));
                    Assert.Equal(1, page.ViewModel.Reloads);
                }
                finally { home.Release(); page.Release(); }
            });
            Test("主页订阅封面离页保留源服务与列表但撤销点击和标题入口", () =>
            {
                using var client = new MoviePilotClient();
                using var service = Service(client);
                var owner = new MoviePilotHomeSubscriptions();
                var opens = 0;
                owner.Attach(service, _ => opens++);
                owner.UseLibrary(_ => opens++);
                var card = new Momoka.Shell.ViewModels.MoviePilotSubscriptionCard(new()
                { Id = 1, Media = new() { Title = "匿名封面" }, Data = default });
                owner.ViewModel.Movies.Add(card);
                owner.Open(card);
                owner.OpenLibrary("moviepilot:movies");
                Assert.Equal(2, opens);
                var cancelled = owner.ViewModel.Cancels;

                owner.CancelForNavigation();

                Assert.True(ReferenceEquals(service, owner.Service));
                Assert.True(ReferenceEquals(card, owner.ViewModel.Movies.Single()));
                Assert.Equal(cancelled, owner.ViewModel.Cancels);
                Assert.Equal(1, owner.ViewModel.NavigationCancels);
                owner.Open(card);
                owner.OpenLibrary("moviepilot:movies");
                Assert.Equal(2, opens, "离页不能继续输入导航");
                owner.Attach(service, _ => opens++);
                Assert.True(owner.ViewModel.Cancels > cancelled);
                owner.Release();
                Assert.Null(owner.Service);
            });
            Test("订阅封面离页与同服务重入后拒绝上次访问的已排队连接通知", () =>
            {
                using var client = new MoviePilotClient();
                using var service = Service(client);
                var owner = new MoviePilotHomeSubscriptions();
                owner.Attach(service, null);
                var changed = typeof(MoviePilotHomeSubscriptions).GetMethod("OnAvailabilityChanged",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
                changed.Invoke(owner, [service, EventArgs.Empty]);
                owner.CancelForNavigation();
                owner.Attach(service, null);
                var notifications = 0;
                owner.Changed += () => notifications++;
                Microsoft.UI.Dispatching.DispatcherQueue.Current.Drain();
                Assert.Equal(0, notifications, "上次访问的通知不能借用同一服务的新访问");
                changed.Invoke(owner, [service, EventArgs.Empty]);
                Microsoft.UI.Dispatching.DispatcherQueue.Current.Drain();
                Assert.Equal(1, notifications, "当前访问的通知仍正常分发");
                owner.Release();
            });
        }

        private static MoviePilotService Service(MoviePilotClient client) => new(client,
            new MoviePilotCredentials(PassthroughSecretProtector.Instance), new AppSettings());
    }
}

namespace Microsoft.UI.Xaml
{
    // Inert scheduling boundary: production owns registration/start/stop, tests advance elapsed time.
    public sealed class DispatcherTimer
    {
        private static readonly List<DispatcherTimer> Active = [];
        public TimeSpan Interval { get; set; }
        public event EventHandler<object>? Tick;
        public void Start() { if (!Active.Contains(this)) Active.Add(this); }
        public void Stop() => Active.Remove(this);
        internal static void Advance(TimeSpan elapsed)
        {
            foreach (var timer in Active.ToArray())
                if (elapsed >= timer.Interval) timer.Tick?.Invoke(timer, new object());
        }
    }
}
