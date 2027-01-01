using System.Text;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.MoviePilot;
using Momoka.Shell.Views;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class Program
{
    private static int Main(string[] args)
    {
        if (args is ["subscription-navigation-fixture"])
        {
            HomeSubscriptionRefreshTests.Register();
            SubscriptionWallWiringTests.Register();
            return TestHarness.Run();
        }
        if (args is ["banner-cache-fixture"]) { BannerCacheTests.Register(); return TestHarness.Run(); }
        if (args is ["library-anchor-page-fixture"]) return LibraryAnchorTests.Run();
        if (args is ["sidebar-icons-fixture"])
        {
            Console.OutputEncoding = Encoding.UTF8;
            SidebarIconTests.Register();
            ToolbarIconTests.Register();
            return TestHarness.Run();
        }
        Console.OutputEncoding = Encoding.UTF8;
        Console.WriteLine("页面源码控制流契约（无 WinUI 窗口／布局或真实服务）");
        PageLoadTests.Register();
        foreach (var key in new[] { HomeLayout.MoviePilotMovies, HomeLayout.MoviePilotSeries })
        {
            Test("订阅导航 Tag：Attach " + key, () =>
            {
                var page = new MoviePilotSubscriptionsPage();
                var request = Request(key);
                page.Attach(request);
                Assert.Equal(key, page.Tag as string);
                Assert.Equal(key, page.ContractPageCategory);
                Assert.True(ReferenceEquals(request, page.NavigationRequest));
                Assert.Equal(HomeLayout.FixedTitle(key), page.ContractTitle);
                Assert.Equal(1, page.ContractPosterWallAttaches);
            });
            Test("订阅导航 Tag：真实 OnNavigatedTo " + key, () =>
            {
                var page = new MoviePilotSubscriptionsPage();
                page.ContractNavigateTo(Request(key));
                Assert.Equal(key, page.Tag as string);
                Assert.Equal(key, page.ContractPageCategory);
                Assert.Equal(HomeLayout.FixedTitle(key), page.ContractTitle);
            });
            Test("订阅导航 Tag：离开后历史重入更新当前目的地 " + key, () =>
            {
                var page = new MoviePilotSubscriptionsPage();
                var opposite = key == HomeLayout.MoviePilotMovies ? HomeLayout.MoviePilotSeries : HomeLayout.MoviePilotMovies;
                page.ContractNavigateTo(Request(opposite));
                page.ContractNavigateFrom();
                page.ContractNavigateTo(Request(key));
                Assert.Equal(key, page.Tag as string);
                Assert.Equal(2, page.ContractPosterWallAttaches);
                Assert.Equal(1, page.ContractPosterWallDetaches);
            });
            Test("订阅导航 Tag：Release 保留历史目的地并且重复释放安全 " + key, () =>
            {
                var page = new MoviePilotSubscriptionsPage();
                page.Attach(Request(key));
                page.Release();
                page.Release();
                Assert.Equal(key, page.Tag as string);
                Assert.Equal(1, page.ContractPosterWallDetaches);
            });
        }
        Test("订阅导航 Tag：无合法请求不创建订阅加载属主", () =>
        {
            var page = new MoviePilotSubscriptionsPage();
            page.ContractNavigateTo(null);
            Assert.Null(page.Tag);
            Assert.Equal(0, page.ContractPosterWallAttaches);
        });
        Test("首页 MP 订阅库汇总电影和电视剧并保留返回目的地", () =>
        {
            var page = new MoviePilotSubscriptionsPage();
            var request = Request("mp-subscriptions");
            page.ContractNavigateTo(request);
            Assert.Equal("MP 订阅库", page.ContractTitle);
            Assert.Equal("暂无订阅", page.ContractEmptyText);
            Assert.Equal("mp-subscriptions", page.ContractPosterWallKey);
            Assert.Equal("mp-subscriptions", page.Tag as string);
            page.ContractNavigateFrom();
            page.ContractNavigateTo(request);
            Assert.Equal("mp-subscriptions", page.ContractPosterWallKey);
            Assert.Equal(2, page.ContractPosterWallAttaches);
            page.Release();
            page.Release();
            Assert.Equal(2, page.ContractPosterWallDetaches);
        });
        DiagnosticsTests.Register();
        CardImageResizeTests.Register();
        MoreFormsContractTests.Register();
        SelectionSurfacesContractTests.Register();
        SelectionHostsContractTests.Register();
        BrowseImageGateTests.Register();
        CardPresentationTests.Register();
        PosterCaptionTests.Register();
        NavigationArtworkTests.Register();
        MoviePilotCalendarLayoutTests.Register();
        MoviePilotCalendarViewModelTests.Register();
        MoviePilotCalendarWiringTests.Register();
        BannerCacheTests.Register();
        ImageRecoveryTests.Register();
        CardArtworkRecoveryTests.Register();
        CardArtworkIdentityTests.Register();
        ConnectedProbeSourceTests.Register();
        FocusWatchTests.Register();
        LibraryAnchorTests.RegisterPaging();
        SidebarMotionContractTests.Register();
        SidebarResizeContractTests.Register();
        SidebarIconTests.Register();
        SettingsControlNameTests.Register();
        DanmakuPanelLayoutTests.Register();
        SystemManagedThemeRoleTests.Register();
        DeferredCardsTests.Register();
        FilterValuesTests.Register();
        HomeSubscriptionRefreshTests.Register();
        HomeHeaderScrollTests.Register();
        HomeHeaderChromeProbeTests.Register();
        HomeCarouselLayoutTests.Register();
        SubscriptionWallWiringTests.Register();
        SelectionInputTests.Register();
        HoverMotionTests.Register();
        ShellProbePointerTests.Register();
        PosterHoverDwellTests.Register();
        DetailSectionCardTests.Register();
        PosterCornerContractTests.Register();
        StoreDetailLayoutTests.Register();
        SubscriptionTrailerLayoutTests.Register();
        SubscriptionResourceFlowTests.Register();
        StoreTrailerWebTests.Register();
        JourneyProbeFramesTests.Register();
        StoreDetailProbeEvidenceTests.Register();
        ArtworkAmbientTests.Register();
        DetailTrailerMenuTests.Register();
        DetailMenuTests.Register();
        AlphaLaneLayoutTests.Register();
        MotionWiringTests.Register();
        ProbeAssetResolutionTests.Register();
        ProbeIsolationTests.Register();
        return TestHarness.Run();
    }

    // 未配置的连接：MoviePilotService 只在设置开关打开时才发请求，这些只读页面契约不会碰网络。
    private static readonly MoviePilotClient Client = new();
    private static readonly MoviePilotService Share = new(Client,
        new MoviePilotCredentials(PassthroughSecretProtector.Instance), new AppSettings());

    private static MoviePilotSubscriptionsRequest Request(string key) => new(Share, key,
        _ => throw new AssertionException("只读导航契约不打开订阅或运行网络"));
}
