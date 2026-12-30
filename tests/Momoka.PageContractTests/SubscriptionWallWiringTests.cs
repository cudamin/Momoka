using System.Xml.Linq;
using Microsoft.UI.Xaml;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.MoviePilot;
using Momoka.Shell.Views;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests
{
    /// <summary>
    /// 订阅库标签的接线契约：电影、电视剧和汇总库的新入口默认显示「详情」，订阅墙仍接入数据并轮询；
    /// 「详情」只显示海报墙、「热门订阅」和「历史」只在切过来时激活；离开标签与离开页面都把轮询／请求松开。
    /// 编译链接真实页面 code-behind，三个视图是边界替身（只记录接线与启停信号），
    /// 不证明真实 WinUI 布局、DispatcherTimer 启停或渲染——那些由运行期 UI 探针覆盖。
    /// </summary>
    internal static class SubscriptionWallWiringTests
    {
        internal static void Register()
        {
            Test("页面释放契约：导航立即停工作，保留呈现由下次挂载或最终释放清理", () =>
            {
                var contract = File.ReadAllText(Path.Combine(FindRoot(), "src", "Momoka.Shell", "Views", "IShellContent.cs"));
                Assert.Contains("cancel work and revoke permissions immediately", contract);
                Assert.Contains("lighter navigation path", contract);
                Assert.Contains("retained presentation is cleared by the next", contract);
                Assert.Contains("<c>Attach</c> or final release and unload", contract);
                Assert.DoesNotContain("Every implementation is also what its <c>OnNavigatedFrom</c> runs", contract);
            });
            Test("热门订阅：独立筛选工具栏及空白、错误反馈共用已声明的视图命名空间", () =>
            {
                var page = XDocument.Load(Path.Combine(FindRoot(), "src", "Momoka.Shell", "Views", "MoviePilotSubscriptionPopularView.xaml"));
                XNamespace views = "using:Momoka.Shell.Views";
                XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
                var toolbar = page.Descendants().Single(node => (string?)node.Attribute(x + "Name") == "PopularFilters");
                Assert.Equal(views + "WrapRow", toolbar.Name);
                XNamespace controls = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
                foreach (var name in new[] { "SortButton", "GenreButton" })
                    Assert.Equal(controls + "Button", toolbar.Elements().Single(node => (string?)node.Attribute(x + "Name") == name).Name);
                foreach (var state in new[] { "Empty", "Error" })
                {
                    var panel = page.Descendants().Single(element =>
                        (string?)element.Attribute("Visibility") == "{x:Bind ViewModel." + state + "Visibility, Mode=OneWay}");
                    Assert.Equal("True", (string?)panel.Attribute(views + "VisibilityReveal.IsEnabled"));
                }
            });
            foreach (var key in new[] { HomeLayout.MoviePilotMovies, HomeLayout.MoviePilotSeries, MoviePilotSubscriptionsRequest.LibraryKey })
            {
                Test("订阅库接线：默认显示详情海报墙 " + key, () =>
                {
                    var page = new MoviePilotSubscriptionsPage();
                    page.Attach(Request(key));
                    Assert.Equal(SubscriptionLibraryTab.Detail, page.ContractTab);
                    Assert.Equal(Visibility.Collapsed, page.ContractWallVisibility);
                    Assert.Equal(Visibility.Visible, page.ContractDetailVisibility);
                    Assert.Equal(Visibility.Collapsed, page.ContractPopularVisibility);
                    Assert.Equal(Visibility.Collapsed, page.ContractHistoryVisibility);
                    Assert.Equal(1, page.ContractWallAttaches);
                    Assert.True(page.ContractWallActive, "进入订阅库后墙应处于轮询激活态");
                    Assert.Equal(1, page.ContractPosterWallAttaches);
                    Assert.Equal(Visibility.Visible, page.ContractTabEmptyVisibility);
                });
                Test("订阅库接线：页面导航默认进入详情 " + key, () =>
                {
                    var page = new MoviePilotSubscriptionsPage();
                    page.ContractNavigateTo(Request(key));
                    Assert.Equal(Visibility.Visible, page.ContractDetailVisibility);
                    Assert.Equal(Visibility.Collapsed, page.ContractWallVisibility);
                    Assert.True(page.ContractWallActive);
                });
                Test("订阅库接线：Release 停轮询并松开三块 " + key, () =>
                {
                    var page = new MoviePilotSubscriptionsPage();
                    page.Attach(Request(key));
                    page.Release();
                    Assert.False(page.ContractWallActive, "释放后墙必须停轮询");
                    Assert.True(page.ContractWallDetaches >= 1);
                    Assert.True(page.ContractPosterWallDetaches >= 1);
                    Assert.True(page.ContractPopularReleases >= 1);
                    page.Release();
                    Assert.False(page.ContractWallActive);
                });
                Test("订阅库接线：OnNavigatedFrom 停轮询 " + key, () =>
                {
                    var page = new MoviePilotSubscriptionsPage();
                    page.ContractNavigateTo(Request(key));
                    page.ContractNavigateFrom();
                    Assert.False(page.ContractWallActive);
                });
                Test("订阅封面导航：离页停工作并保留原海报墙到下次挂载 " + key, () =>
                {
                    var page = new MoviePilotSubscriptionsPage();
                    var request = Request(key);
                    page.ContractNavigateTo(request);
                    var source = page.ViewModel;
                    var cancellations = source.Cancels;

                    page.ContractNavigateFrom();

                    Assert.False(page.ContractWallActive);
                    Assert.True(ReferenceEquals(source, page.ViewModel), "源卡片绑定的属主必须留到平台捕获封面");
                    Assert.Equal(0, page.ContractPosterWallDetaches, "导航不能在动画捕获源前拆掉海报墙");
                    Assert.Equal(cancellations, source.Cancels, "离页不能完整清空呈现集合");
                    Assert.Equal(1, source.NavigationCancels, "离页必须立即取消工作");

                    page.ContractNavigateTo(request);
                    Assert.Equal(1, page.ContractPosterWallDetaches, "下次挂载完整释放上一趟呈现");
                    page.Release();
                    Assert.Equal(2, page.ContractPosterWallDetaches);
                });
            }
            Test("订阅库接线：主页标题入口带着自己的媒体类型铺海报墙", () =>
            {
                var movies = new MoviePilotSubscriptionsPage();
                movies.Attach(Request(HomeLayout.MoviePilotMovies));
                Assert.Equal(HomeLayout.MoviePilotMovies, movies.ContractPosterWallKey);
                Assert.False(movies.ContractPosterWallHeads, "分类页与页标题同名，不再铺分区小标题");

                var library = new MoviePilotSubscriptionsPage();
                library.Attach(Request(MoviePilotSubscriptionsRequest.LibraryKey));
                Assert.True(library.ContractPageCategory is null);
                Assert.Equal(1, library.ContractPosterWallAttaches);
                Assert.True(library.ContractPosterWallHeads, "汇总库要铺电影与电视剧两个分区标题");
            });
            Test("订阅库接线：详情工具栏仅在当前分类有数据时显示，汇总库不重复计数", () =>
            {
                var page = new MoviePilotSubscriptionsPage();
                page.Attach(Request(HomeLayout.MoviePilotMovies));
                Assert.Equal("电影计数", page.ContractCategoryNote);
                Assert.Equal(Visibility.Visible, page.ContractDetailToolbar(Visibility.Visible, Visibility.Collapsed));
                Assert.Equal(Visibility.Collapsed, page.ContractDetailToolbar(Visibility.Collapsed, Visibility.Visible));
                page.Attach(Request(HomeLayout.MoviePilotSeries));
                Assert.Equal("电视剧计数", page.ContractCategoryNote);
                Assert.Equal(Visibility.Visible, page.ContractDetailToolbar(Visibility.Collapsed, Visibility.Visible));
                Assert.Equal(Visibility.Collapsed, page.ContractDetailToolbar(Visibility.Visible, Visibility.Collapsed));
                page.Attach(Request(MoviePilotSubscriptionsRequest.LibraryKey));
                Assert.Equal(Visibility.Collapsed, page.ContractDetailToolbar(Visibility.Visible, Visibility.Visible));
            });
            Test("订阅库接线：详情与热门标签互斥，热门只在切过来时激活", () =>
            {
                var page = new MoviePilotSubscriptionsPage();
                page.Attach(Request(HomeLayout.MoviePilotMovies));
                Assert.False(page.ContractPopularActive);

                page.ContractClickTab("detail");
                Assert.Equal(SubscriptionLibraryTab.Detail, page.ContractTab);
                Assert.Equal(Visibility.Visible, page.ContractDetailVisibility);
                Assert.Equal(Visibility.Collapsed, page.ContractWallVisibility);
                Assert.Equal(Visibility.Collapsed, page.ContractPopularVisibility);
                Assert.Equal(Visibility.Visible, page.ContractTabEmptyVisibility);
                Assert.False(page.ContractPopularActive);

                page.ContractClickTab("popular");
                Assert.Equal(SubscriptionLibraryTab.Popular, page.ContractTab);
                Assert.Equal(Visibility.Collapsed, page.ContractDetailVisibility);
                Assert.Equal(Visibility.Visible, page.ContractPopularVisibility);
                Assert.Equal(Visibility.Collapsed, page.ContractTabEmptyVisibility);
                Assert.True(page.ContractPopularActive);
                Assert.Equal(MoviePilotTransferRequest.TypeMovie, page.ContractPopularType);

                page.ContractClickTab("subscriptions");
                Assert.False(page.ContractPopularActive);
                Assert.Equal(Visibility.Visible, page.ContractWallVisibility);
            });
            Test("订阅库刷新快捷键只重读当前标签，加载和离页时不接收", () =>
            {
                var page = new MoviePilotSubscriptionsPage();
                page.Attach(Request(HomeLayout.MoviePilotMovies));
                var reads = page.ViewModel.Reloads;
                page.RefreshShortcut!.Invoke();
                page.ContractClickTab("subscriptions");
                page.RefreshShortcut!.Invoke();
                page.ContractClickTab("popular");
                page.ContractPopular.LoadingMore = true;
                Assert.True(page.RefreshShortcut is null);
                page.ContractPopular.LoadingMore = false;
                page.RefreshShortcut!.Invoke();
                page.ContractClickTab("history");
                page.ContractHistory.Busy = true;
                Assert.True(page.RefreshShortcut is null);
                page.ContractHistory.Busy = false;
                page.RefreshShortcut!.Invoke();
                Assert.Equal(reads + 2, page.ViewModel.Reloads);
                Assert.Equal(1, page.ContractPopular.Retries);
                Assert.Equal(1, page.ContractHistory.Reloads);
                page.Release();
                Assert.True(page.RefreshShortcut is null);
            });
            Test("订阅库换标签：新露面的那一块淡入，进页、返回与点已选中的标签不播", () =>
            {
                HomeMotion.Reveals.Clear();
                var request = Request(HomeLayout.MoviePilotMovies);
                var page = new MoviePilotSubscriptionsPage();
                page.Attach(request);
                Assert.Equal(0, HomeMotion.Reveals.Count, "进页就播了换标签淡入");
                page.ContractClickTab("detail");
                Assert.Equal(0, HomeMotion.Reveals.Count, "点已选中的标签也播了换标签淡入");

                foreach (var tab in new[] { "subscriptions", "popular", "history", "detail" })
                {
                    page.ContractClickTab(tab);
                    Assert.Equal((page.ContractPanel(tab), 0, 150, 6d), HomeMotion.Reveals.LastOrDefault(),
                        "换到 " + tab + " 没有淡入新露面的那一块");
                }
                Assert.Equal(4, HomeMotion.Reveals.Count, "一次换标签只淡入一次");

                page.ContractClickTab("subscriptions");
                var restored = new MoviePilotSubscriptionsPage();
                restored.Attach(request);
                Assert.Equal(SubscriptionLibraryTab.Subscriptions, restored.ContractTab);
                Assert.Equal(5, HomeMotion.Reveals.Count, "返回订阅库恢复标签时又播了换标签淡入");
            });
            Test("订阅库接线：电视剧入口的热门跟着电视剧", () =>
            {
                var page = new MoviePilotSubscriptionsPage();
                page.Attach(Request(HomeLayout.MoviePilotSeries));
                Assert.Equal(MoviePilotTransferRequest.TypeSeries, page.ContractPopularType);
            });
            Test("订阅库接线：完成历史按入口类型读取且切换时启停", () =>
            {
                foreach (var (key, mediaType, canChoose) in new[]
                {
                    (HomeLayout.MoviePilotMovies, "电影", false),
                    (HomeLayout.MoviePilotSeries, "电视剧", false),
                    (MoviePilotSubscriptionsRequest.LibraryKey, "电影", true)
                })
                {
                    var page = new MoviePilotSubscriptionsPage();
                    page.Attach(Request(key));
                    Assert.Equal(mediaType, page.ContractHistoryMediaType);
                    Assert.Equal(canChoose, page.ContractHistoryCanChooseType);
                    page.ContractClickTab("history");
                    Assert.Equal(SubscriptionLibraryTab.History, page.ContractTab);
                    Assert.Equal(Visibility.Visible, page.ContractHistoryVisibility);
                    Assert.Equal(Visibility.Collapsed, page.ContractWallVisibility);
                    Assert.Equal(Visibility.Collapsed, page.ContractDetailVisibility);
                    Assert.Equal(Visibility.Collapsed, page.ContractPopularVisibility);
                    Assert.Equal(1, page.ContractHistoryActivations);
                    var deactivationsBeforeLeavingHistory = page.ContractHistoryDeactivations;
                    page.ContractClickTab("subscriptions");
                    Assert.Equal(deactivationsBeforeLeavingHistory + 1, page.ContractHistoryDeactivations);
                    page.Release();
                    Assert.Equal(1, page.ContractHistoryDetaches);
                }
            });
            Test("订阅历史重按当前标签不回第一页，切走再进与返回仍重新激活", () =>
            {
                foreach (var key in new[] { HomeLayout.MoviePilotMovies, HomeLayout.MoviePilotSeries, MoviePilotSubscriptionsRequest.LibraryKey })
                {
                    var request = Request(key);
                    var page = new MoviePilotSubscriptionsPage();
                    page.ContractNavigateTo(request);
                    page.ContractClickTab("history");
                    var enters = page.ContractHistoryActivations;
                    var leaves = page.ContractHistoryDeactivations;
                    var reveals = HomeMotion.Reveals.Count;
                    page.ContractClickTab("history");
                    page.ContractClickTab("history");
                    Assert.Equal(SubscriptionLibraryTab.History, page.ContractTab);
                    Assert.Equal(Visibility.Visible, page.ContractHistoryVisibility);
                    Assert.Equal(enters, page.ContractHistoryActivations, "重按历史触发了重新读取，已翻到的页将丢失");
                    Assert.Equal(leaves, page.ContractHistoryDeactivations);
                    Assert.Equal(reveals, HomeMotion.Reveals.Count);
                    page.ContractClickTab("detail");
                    page.ContractClickTab("history");
                    Assert.Equal(enters + 1, page.ContractHistoryActivations);
                    page.ContractNavigateFrom();
                    var back = new MoviePilotSubscriptionsPage();
                    back.ContractNavigateTo(request);
                    Assert.Equal(SubscriptionLibraryTab.History, back.ContractTab);
                    Assert.Equal(1, back.ContractHistoryActivations);
                    back.ContractNavigateFrom();
                }
            });
            Test("订阅库接线：返回时回到离开前的标签", () =>
            {
                var request = Request(HomeLayout.MoviePilotMovies);
                var page = new MoviePilotSubscriptionsPage();
                page.ContractNavigateTo(request);
                page.ContractClickTab("subscriptions");
                page.ContractNavigateFrom();

                var restored = new MoviePilotSubscriptionsPage();
                restored.ContractNavigateTo(request);
                Assert.Equal(SubscriptionLibraryTab.Subscriptions, restored.ContractTab);
                Assert.Equal(Visibility.Collapsed, restored.ContractDetailVisibility);
                Assert.Equal(Visibility.Visible, restored.ContractWallVisibility);
            });
            Test("订阅库接线：再次点击详情仍保留详情", () =>
            {
                var page = new MoviePilotSubscriptionsPage();
                page.Attach(Request(HomeLayout.MoviePilotMovies));
                page.ContractClickTab("detail");
                Assert.Equal(SubscriptionLibraryTab.Detail, page.ContractTab);
                Assert.Equal(Visibility.Visible, page.ContractDetailVisibility);
            });
            Test("订阅库接线：滚到底只让热门标签续页", () =>
            {
                var page = new MoviePilotSubscriptionsPage();
                page.Attach(Request(HomeLayout.MoviePilotMovies));
                page.ContractScrollToEnd();
                Assert.Equal(0, page.ContractPopularMoreLoads);
                page.ContractClickTab("popular");
                page.ContractScrollToEnd();
                Assert.Equal(1, page.ContractPopularMoreLoads);
            });
            Test("订阅库接线：切换入口重载数据并重建热门", () =>
            {
                var page = new MoviePilotSubscriptionsPage();
                page.Attach(Request(HomeLayout.MoviePilotMovies));
                Assert.Equal(1, page.ContractPopularPrepares);
                page.ContractClickTab("subscriptions");
                page.Attach(Request(MoviePilotSubscriptionsRequest.LibraryKey));
                Assert.Equal(2, page.ContractPopularPrepares);
                Assert.True(page.ContractWallActive, "汇总库的订阅墙应接入轮询");
                Assert.Equal(Visibility.Visible, page.ContractDetailVisibility);
                Assert.Equal(Visibility.Collapsed, page.ContractWallVisibility);
            });
            // 契约测试用的是边界替身，加载不了真实 XAML：EgSpace* 是 Double 刻度，
            // 接到 Padding / Margin / BorderThickness（都是 Thickness）上会在 InitializeComponent
            // 抛 XamlParseException，订阅页当场打不开。Spacing 那几个是 Double，可以照常引。
            Test("订阅墙 XAML：Thickness 属性不引用 Double 刻度键", () =>
            {
                var root = FindRoot();
                foreach (var file in new[]
                {
                    "MoviePilotSubscriptionsPage.xaml",
                    "MoviePilotSubscriptionWallView.xaml",
                    "MoviePilotSubscriptionWallCard.xaml",
                    "MoviePilotSubscriptionPosterWallView.xaml",
                    "MoviePilotSubscriptionHistoryView.xaml",
                    "MoviePilotSubscriptionPopularView.xaml"
                })
                {
                    var text = File.ReadAllText(Path.Combine(root, "src", "Momoka.Shell", "Views", file));
                    foreach (var property in new[] { "Padding", "Margin", "BorderThickness" })
                        foreach (var key in new[] { "EgSpaceXS", "EgSpaceS", "EgSpaceM", "EgSpaceL", "EgSpaceXL", "EgSpace2XL" })
                            Assert.False(text.Contains(property + "=\"{StaticResource " + key + "}\""),
                                file + " 的 " + property + " 引了 Double 刻度键 " + key + "，运行时会在 InitializeComponent 抛 XamlParseException");
                }
            });
            Test("订阅库版式：共用分区栏在滚动区上方居中，两面海报墙按可用宽度摊格子", () =>
            {
                var root = FindRoot();
                XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
                var page = XDocument.Load(Path.Combine(root, "src", "Momoka.Shell", "Views", "MoviePilotSubscriptionsPage.xaml"));
                var surface = page.Descendants().Single(node => (string?)node.Attribute(x + "Name") == "TabSurface");
                Assert.False(page.Descendants().Any(node => (string?)node.Attribute(x + "Name") == "PageTitle"), "标题栏已有库名");
                Assert.True((string?)surface.Attribute("Grid.Row") is null or "0");
                var styles = XDocument.Load(Path.Combine(root, "src", "Momoka.Shell", "Theme", "Styles.xaml"));
                var track = styles.Root!.Elements().Single(node => (string?)node.Attribute(x + "Key") == "EgPageTabTrackStyle");
                Assert.Equal("Center", (string?)track.Elements().Single(node => (string?)node.Attribute("Property") == "HorizontalAlignment").Attribute("Value"));
                Assert.Null(surface.Attribute("HorizontalAlignment"));
                Assert.Equal("{StaticResource EgLibraryHeaderMargin}", (string?)surface.Attribute("Margin"));
                Assert.Equal("{StaticResource EgPageTabTrackStyle}", (string?)surface.Attribute("Style"));
                var scroller = page.Descendants().Single(node => (string?)node.Attribute(x + "Name") == "Scroller");
                Assert.True(ReferenceEquals(surface.Parent, scroller.Parent), "标签不应随着订阅内容滚走");
                Assert.Equal("1", (string?)scroller.Attribute("Grid.Row"));
                var grid = surface.Elements().Single();
                Assert.Equal("Grid", grid.Name.LocalName);
                var layers = grid.Elements().ToArray();
                Assert.Equal(2, layers.Length);
                Assert.Equal("Canvas", layers[0].Name.LocalName);
                Assert.Equal("False", (string?)layers[0].Attribute("IsHitTestVisible"));
                var row = layers[1];
                Assert.Equal("WrapRow", row.Name.LocalName);
                Assert.Equal("True", (string?)row.Attribute("CenterRows"));
                Assert.Equal(4, row.Elements().Count());
                foreach (var tab in row.Elements())
                {
                    Assert.Equal("{StaticResource EgPageTabStyle}", (string?)tab.Attribute("Style"));
                    Assert.Equal("OnTabClicked", (string?)tab.Attribute("Click"));
                }

                var wall = File.ReadAllText(Path.Combine(root, "src", "Momoka.Shell", "Views", "MoviePilotSubscriptionPosterWallView.xaml"));
                Assert.Contains("Width=\"{x:Bind CardWidth, Mode=OneWay}\"", wall);
                Assert.Contains("Height=\"{x:Bind PosterHeight, Mode=OneWay}\"", wall);
                Assert.Contains("MinColumnSpacing=\"16\"", wall);
                Assert.Contains("MinRowSpacing=\"24\"", wall);
                Assert.False(wall.Contains("MinItemWidth=\"188\""), "海报墙还在按 188 的固定格子铺");
                var wallCode = File.ReadAllText(Path.Combine(root, "src", "Momoka.Shell", "Views", "MoviePilotSubscriptionPosterWallView.xaml.cs"));
                Assert.Contains("LibraryCardMetrics.FitWall(available, CardSize.PosterWidth)", wallCode);
                Assert.Contains("card.CardWidth = width;", wallCode);

                var popular = File.ReadAllText(Path.Combine(root, "src", "Momoka.Shell", "Views", "MoviePilotSubscriptionPopularView.xaml"));
                Assert.Contains("Width=\"{x:Bind CardWidth, Mode=OneWay}\"", popular);
                Assert.Contains("Height=\"{x:Bind CardHeight, Mode=OneWay}\"", popular);
                Assert.False(popular.Contains("MinItemWidth=\"166\""), "热门墙还在按 166 的固定格子铺");
                var popularCode = File.ReadAllText(Path.Combine(root, "src", "Momoka.Shell", "Views", "MoviePilotSubscriptionPopularView.xaml.cs"));
                Assert.Contains("LibraryCardMetrics.FitWall(available, 152)", popularCode);
            });
            Test("订阅库版式：分区下方的计数、筛选和操作居中，窄窗换行", () =>
            {
                var views = Path.Combine(FindRoot(), "src", "Momoka.Shell", "Views");
                XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
                XNamespace local = "using:Momoka.Shell.Views";
                XElement Named(XDocument doc, string name) => doc.Descendants().Single(node => (string?)node.Attribute(x + "Name") == name);
                void CenteredRow(XElement row, params string[] names)
                {
                    Assert.Equal(local + "WrapRow", row.Name);
                    Assert.Equal("True", (string?)row.Attribute("CenterRows"));
                    Assert.True(row.Elements().Select(node => (string?)node.Attribute(x + "Name")).SequenceEqual(names));
                }
                var page = XDocument.Load(Path.Combine(views, "MoviePilotSubscriptionsPage.xaml"));
                var scroller = Named(page, "Scroller");
                Assert.Equal("{StaticResource EgLibraryToolbarGap}", (string?)scroller.Parent!.Attribute("RowSpacing"));
                Assert.Equal("20,0,20,28", (string?)scroller.Elements().Single().Attribute("Padding"));
                var detail = Named(page, "DetailToolbar");
                CenteredRow(detail, "DetailCount");
                Assert.True(ReferenceEquals(Named(page, "DetailPanel"), detail.Parent));
                Assert.False(Named(page, "EmptyState").Descendants().Any(node => node.Name.LocalName == "Button"));
                var wall = XDocument.Load(Path.Combine(views, "MoviePilotSubscriptionWallView.xaml"));
                var tools = Named(wall, "WallFilterButton").Parent!;
                CenteredRow(tools, "WallFilterButton", "WallSortModeButton", "WallBatchButton", "WallMaintenanceButton");
                foreach (var button in tools.Elements())
                {
                    Assert.Equal("{StaticResource EgLibraryPillStyle}", (string?)button.Attribute("Style"));
                    Assert.Equal("32", (string?)button.Attribute("Width"));
                    Assert.Equal("FontIcon", button.Elements().First().Name.LocalName);
                }
                var history = XDocument.Load(Path.Combine(views, "MoviePilotSubscriptionHistoryView.xaml"));
                CenteredRow(Named(history, "TypePicker").Parent!, "TypePicker", "Count");
                foreach (var doc in new[] { page, wall })
                {
                    var retry = doc.Descendants().Single(node => (string?)node.Attribute("Command") == "{x:Bind ViewModel.RefreshCommand}");
                    Assert.Equal("重试", (string?)retry.Attribute("Content"));
                    Assert.True(retry.Ancestors().Any(node => (string?)node.Attribute("Visibility") == "{x:Bind ViewModel.WallListErrorVisibility, Mode=OneWay}"));
                }
                Assert.Equal("Collapsed", (string?)Named(history, "HistoryRetry").Attribute("Visibility"));
                Assert.Equal("OnRetry", (string?)Named(history, "HistoryRetry").Attribute("Click"));
                Assert.Equal("OnRefreshResources", (string?)Named(wall, "WallRefreshResources").Attribute("Click"));
                Assert.Equal("OnRefreshMetadata", (string?)Named(wall, "WallRefreshMetadata").Attribute("Click"));
                var popular = XDocument.Load(Path.Combine(views, "MoviePilotSubscriptionPopularView.xaml"));
                var filters = Named(popular, "PopularFilters");
                CenteredRow(filters, "SortButton", "GenreButton", "RatingFilter");
                foreach (var button in filters.Elements().Where(element => element.Name.LocalName == "Button"))
                {
                    var menu = button.Descendants().Single(element => element.Name.LocalName == "Flyout");
                    Assert.Equal("OnMenuOpening", (string?)menu.Attribute("Opening"));
                    Assert.Equal("OnMenuClosed", (string?)menu.Attribute("Closed"));
                    Assert.Equal("OnChoiceClick", (string?)menu.Elements().Single().Attribute("ItemClick"));
                }
                foreach (var state in new[] { "Empty", "Error" })
                {
                    var panel = popular.Descendants().Single(node =>
                        (string?)node.Attribute("Visibility") == $"{{x:Bind ViewModel.{state}Visibility, Mode=OneWay}}");
                    Assert.Equal("True", (string?)panel.Attribute(local + "VisibilityReveal.IsEnabled"));
                }
                Assert.Null(Named(popular, "RatingSlider").Attribute("Width"));
                Assert.False(Named(popular, "RatingFilter").Descendants().Any(node => node.Name.LocalName is "Button" or "ComboBox" or "Flyout"),
                    "评分常驻工具条，不能被折叠到菜单里");
            });
            // 网页端订阅页的三个主要图标和本地维护入口并排，不显示文字按钮。
            // 网页端 subscribe.vue 的 appendButtons 就是筛选／拖拽排序／批量三颗；排序项并进筛选面板。
            Test("订阅墙工具栏：网页端三个图标键，不再有药丸", () =>
            {
                var text = File.ReadAllText(Path.Combine(FindRoot(), "src", "Momoka.Shell", "Views", "MoviePilotSubscriptionWallView.xaml"));
                foreach (var name in new[] { "WallFilterButton", "WallSortModeButton", "WallBatchButton" })
                    Assert.True(text.Contains("x:Name=\"" + name + "\""), "工具栏缺少 " + name);
                foreach (var pill in new[] { "Content=\"拖拽排序\"", "Content=\"批量操作\"", "Content=\"维护\"", "Content=\"刷新订阅\"" })
                    Assert.False(text.Contains(pill), "工具栏还留着药丸键 " + pill);
                // 筛选面板照网页端那颗键的 VMenu：名称搜索 + 状态列表 + 排序列表。
                Assert.True(text.Contains("PlaceholderText=\"名称\""), "筛选面板缺少名称搜索");
                Assert.True(text.Contains("Text=\"状态\"") && text.Contains("Text=\"排序\""), "筛选面板缺少状态／排序两个小标题");
                Assert.True(text.Contains("x:Name=\"WallFilterOptions\"") && text.Contains("x:Name=\"WallSortOptions\""),
                    "筛选面板缺少状态／排序两个列表");
                Assert.False(text.Contains("WallSortFlyout"), "排序浮层应当并进筛选面板，不再单独一颗键");
            });
            // 2026-11-12 用户令：日期该到片名上方，不要和更多按钮一行（网页端 SubscribeCard 桌面档的 year 行）。
            Test("订阅墙卡片：年份一行排在片名上方", () =>
            {
                var text = File.ReadAllText(Path.Combine(FindRoot(), "src", "Momoka.Shell", "Views", "MoviePilotSubscriptionWallCard.xaml"));
                var year = text.IndexOf("x:Name=\"CardYear\"", StringComparison.Ordinal);
                var title = text.IndexOf("x:Name=\"CardTitle\"", StringComparison.Ordinal);
                Assert.True(year > 0, "卡片缺少年份那一行");
                Assert.True(title > year, "年份那一行必须排在片名之前");
                Assert.True(text.Contains("Card.WallYear") && text.Contains("Card.WallTitle"), "年份／片名要读墙上的那一对读数");
            });
            // 2026-11-16 用户令「订阅媒体库怎么不会跟媒体库一样自动调整封面大小」：卡片的宽度从前是写死的
            // 340（格子 352），窗口拖宽只多出空档、拖窄把卡片裁掉一截。现在格子宽度按这一页的可用宽度摊
            // （MoviePilotWallMetrics，与媒体库同一条算术），卡片横向撑满格子，高度仍是网页端那张卡的 150。
            Test("订阅墙卡片：宽度跟着格子走，不再钉死 340", () =>
            {
                var root = Path.Combine(FindRoot(), "src", "Momoka.Shell", "Views");
                var card = File.ReadAllText(Path.Combine(root, "MoviePilotSubscriptionWallCard.xaml"));
                // 只认 Root 那一个开始标签里的属性：注释里留着旧数字当来由，不能拿整份文件找字符串。
                var start = card.IndexOf("<Grid x:Name=\"Root\"", StringComparison.Ordinal);
                Assert.True(start > 0, "找不到卡片根格");
                var tag = card.Substring(start, card.IndexOf('>', start) - start + 1);
                Assert.False(tag.Contains("Width=\""), "卡片根格又写死了宽度，窗口变化它不会跟着变：" + tag);
                Assert.True(tag.Contains("HorizontalAlignment=\"Stretch\""), "卡片要横向撑满自己的格子：" + tag);
                Assert.True(tag.Contains("Height=\"150\""), "卡片高度仍是网页端 SubscribeCard 的 150：" + tag);
                var wall = File.ReadAllText(Path.Combine(root, "MoviePilotSubscriptionWallView.xaml"));
                Assert.True(wall.Contains("SizeChanged=\"OnWallGridSizeChanged\"")
                    && wall.Contains("ContainerContentChanging=\"OnWallContainerChanging\""),
                    "网格没有接上「量到可用宽度就重算格宽」的入口");
                var code = File.ReadAllText(Path.Combine(root, "MoviePilotSubscriptionWallView.xaml.cs"));
                Assert.Contains("MoviePilotWallMetrics.Fit(available)", code);
                Assert.Contains("panel.ItemWidth = itemWidth;", code);
            });
            Test("订阅搜索的提交勾号跟随执行结果，保留文字与点按目标", () =>
            {
                var root = FindRoot();
                var card = XDocument.Load(Path.Combine(root, "src", "Momoka.Shell", "Views", "MoviePilotSubscriptionWallCard.xaml"));
                XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
                var mark = card.Descendants().Single(node => (string?)node.Attribute(x + "Name") == "SubmittedMark");
                Assert.Equal("False", (string?)mark.Attribute("IsHitTestVisible"));
                Assert.Equal("Raw", (string?)mark.Attribute("AutomationProperties.AccessibilityView"));
                Assert.Equal("{x:Bind SubmittedVisible(Card.ExecutionTone), Mode=OneWay}", (string?)mark.Attribute("Visibility"));
                Assert.True(mark.Parent!.Elements().Any(node => (string?)node.Attribute("Text") == "{x:Bind Card.WallStateText, Mode=OneWay}"));
                Assert.Contains("订阅墙搜索提交", File.ReadAllText(Path.Combine(root, "docs", "前端一致性.md")));
                Assert.Contains("播放控件微动效", File.ReadAllText(Path.Combine(root, "docs", "后端能力矩阵.md")));
                Assert.Contains("-Section micro-motion -Strict -CopyScreenshots", File.ReadAllText(Path.Combine(root, "docs", "开发与验证.md")));
            });
            // 墙控件在本专项里是边界替身；这里守真实源码接线，实际弹出几何由下方原生探针量。
            Test("订阅墙菜单：目标是更多按钮，弹窗业务属主仍是页面", () =>
            {
                var root = Path.Combine(FindRoot(), "src", "Momoka.Shell", "Views");
                var card = File.ReadAllText(Path.Combine(root, "MoviePilotSubscriptionWallCard.xaml.cs"));
                var wall = File.ReadAllText(Path.Combine(root, "MoviePilotSubscriptionWallView.xaml.cs"));
                Assert.Contains("internal FrameworkElement MenuAnchor => CardMore;", card);
                Assert.Contains("MoviePilotSubscriptionMenu.Create(this, ViewModel, card, () => Open(card), _service).ShowAtMenuAnchor(control.MenuAnchor);", wall);
                Assert.False(wall.Contains(".ShowAtMenuAnchor(control);"), "不能退回整张宽卡定位");
                Assert.False(wall.Contains(".ShowAt(control);"), "不能退回整张宽卡定位");
                Assert.Contains("MenuRequested?.Invoke(this, EventArgs.Empty)", card);
            });
            Test("媒体库搜索：订阅海报的更多按钮接到同一套管理菜单", () =>
            {
                var root = Path.Combine(FindRoot(), "src", "Momoka.Shell", "Views");
                XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
                var page = XDocument.Load(Path.Combine(root, "LibraryPage.xaml"));
                var template = page.Descendants().Single(node => (string?)node.Attribute(x + "Key") == "SubscriptionMatchTemplate");
                var poster = template.Descendants().Single(node => node.Name.LocalName == "MoviePilotSubscriptionPoster");
                Assert.Equal("OnSubscriptionMatchOpen", (string?)poster.Attribute("OpenRequested"));
                Assert.Equal("OnSubscriptionMatchMenu", (string?)poster.Attribute("MenuRequested"));

                var code = File.ReadAllText(Path.Combine(root, "LibraryPage.xaml.cs"));
                Assert.Contains("GetMatchingSubscriptionManager(card,", code);
                Assert.Contains("ConfirmDialog.ForLibrary(this, dialog => MoviePilotDialog.ShowAsync(dialog, service))", code);
                Assert.Contains("MoviePilotSubscriptionMenu.Create(this, manager, card, () => ViewModel.OpenMatchingSubscription(card), service)", code);
                Assert.Contains(".ShowAtMenuAnchor(poster.MenuAnchor);", code);
            });
            Test("订阅墙菜单：电影和电视剧都运行真实点击及几何探针", () =>
            {
                var root = Path.Combine(FindRoot(), "src", "Momoka.Shell");
                var sidebar = File.ReadAllText(Path.Combine(root, "ShellNavigationProbe.Sidebar.cs"));
                var probe = File.ReadAllText(Path.Combine(root, "ShellNavigationProbe.SubscriptionMenu.cs"));
                Assert.Contains("await CheckSubscriptionWallMenuAnchorAsync(wall, \"movie\");", sidebar);
                Assert.Contains("await CheckSubscriptionWallMenuAnchorAsync(seriesWall, \"series\");", sidebar);
                Assert.Contains("InvokeSubscriptionButton(button);", probe);
                Assert.Contains("Bounds(button, _root)", probe);
                Assert.Contains("Bounds(presenter!, _root)", probe);
                Assert.Contains("horizontalGap <= 12 && verticalGap <= 12 && (horizontalGap == 0 || verticalGap == 0)", probe);
                Assert.Contains("mp-wall-menu-{kind}-screen.png", probe);
                Assert.Contains("popup.IsOpen = false", probe);
            });
            // 展开统计行在极窄窗使用两行；通用列表仍按三分之一行宽计算。实际尺寸另由身份测试和实窗断言。
            Test("订阅季集封面：极窄文件行让出操作列，下一拍按实际宽度重测", () =>
            {
                var root = Path.Combine(FindRoot(), "src", "Momoka.Shell");
                var view = File.ReadAllText(Path.Combine(root, "Views", "MoviePilotMediaSeasonsView.xaml.cs"));
                Assert.Contains("ResizeEpisodeArtwork(grid, picture, args.NewSize.Width, fileRow: true)", view);
                Assert.Contains("Math.Clamp(fileRow && room < 320 ? room - 56 : room / 3, 0, 144)", view);
                Assert.Contains("var height = width * 9 / 16;", view);
                Assert.Contains("var actual = Fit(grid.ActualWidth);", view);
                var detail = File.ReadAllText(Path.Combine(root, "ShellNavigationProbe.Subscriptions.cs"));
                Assert.Contains("repeater.Name == \"EpisodeStatistics\"", detail);
                Assert.Contains("Math.Min(144, pictureRow.ActualWidth / 3)", detail);
                var recovery = File.ReadAllText(Path.Combine(root, "ShellNavigationProbe.SubscriptionRecovery.cs"));
                Assert.Contains("Math.Min(144, row.ActualWidth / 3)", recovery);
            });
        }

        private static string FindRoot()
        {
            for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
                if (File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) return directory.FullName;
            throw new AssertionException("找不到本次编译所属的工作树");
        }

        private static readonly MoviePilotClient Client = new();
        private static readonly MoviePilotService Share = new(Client,
            new MoviePilotCredentials(PassthroughSecretProtector.Instance), new AppSettings());

        private static MoviePilotSubscriptionsRequest Request(string key) => new(Share, key,
            _ => throw new AssertionException("只读接线契约不打开订阅或运行网络"));
    }
}
