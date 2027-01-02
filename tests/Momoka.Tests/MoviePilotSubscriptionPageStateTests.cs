using System.Collections;
using System.Net;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Momoka.Configuration;
using Momoka.MoviePilot;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>Actual current Shell subscription VM and episode rows, without network, windows or native image decoding.</summary>
internal static class MoviePilotSubscriptionPageStateTests
{
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    internal static int Run(string shellPath, string sourceRoot)
    {
        Console.OutputEncoding = Encoding.UTF8;
        try
        {
            var root = Path.GetFullPath(sourceRoot);
            var shell = Path.GetFullPath(shellPath);
            if (!File.Exists(Path.Combine(root, "Momoka.sln")) || !File.Exists(shell)
                || !shell.StartsWith(Path.Combine(root, "src", "Momoka.Shell", "bin", "x64", "Release") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || Path.GetFileName(shell) != "Momoka.dll") throw new AssertionException("必须提供当前本树 x64 Release Shell DLL");
            var directory = Path.GetDirectoryName(shell)!;
            AssemblyLoadContext.Default.Resolving += Resolve;
            try
            {
                var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(shell);
                var type = assembly.GetType("Momoka.Shell.ViewModels.MoviePilotSubscriptionsViewModel", true)!;
                RegisterHeadings(assembly);
                RegisterImageLifetime(assembly);
                RegisterOverviewState(assembly);

                Console.WriteLine("订阅分类与分集状态：真实Shell VM，禁止配置／凭据／网络／写入／窗口");
                Console.WriteLine("Shell=" + shell);
                foreach (var address in new[] { "", "http://[invalid" })
                    Test("MP 图片捕获：实际详情和订阅 Attach 无效配置仍可隐藏 " + address, () =>
                    {
                        using var transport = new SubscriptionTransport();
                        using var client = new MoviePilotClient(transport);
                        var settings = new AppSettings();
                        settings.MoviePilot.Url = address;
                        using var service = new MoviePilotService(client, new MoviePilotCredentials(new RejectAttachSecrets()), settings);
                        var subscriptions = Activator.CreateInstance(type)!;
                        type.GetMethod("Attach", Members)!.Invoke(subscriptions, [service, null]);
                        Assert.Equal("Collapsed", type.GetProperty("Visible", Members)!.GetValue(subscriptions)!.ToString());
                        type.GetMethod("Cancel", Members)!.Invoke(subscriptions, null);
                        var mediaType = assembly.GetType("Momoka.Shell.ViewModels.MoviePilotMediaViewModel", true)!;
                        var media = Activator.CreateInstance(mediaType)!;
                        mediaType.GetMethod("Attach", Members)!.Invoke(media,
                            [service, new MoviePilotMedia { Title = "Fixture" }, "", false, null, null, null, CancellationToken.None]);
                        mediaType.GetMethod("Cancel", Members)!.Invoke(media, null);
                        Assert.Equal(0, transport.Writes);
                    });
                Test("主页订阅只为可见内容与最终读取结果更新入口，失败关闭后保持旧图来源", () =>
                {
                    using var fixture = new Fixture(type, null, "both");
                    var ownerType = assembly.GetType("Momoka.Shell.Presentation.MoviePilotHomeSubscriptions", true)!;
                    var owner = Activator.CreateInstance(ownerType, nonPublic: true)!;
                    var model = ownerType.GetProperty("ViewModel", Members)!.GetValue(owner)!;
                    var changes = new List<(int Movies, int Series, bool Notice, bool Ready)>();
                    object Value(string name) => type.GetProperty(name, Members)!.GetValue(model)!;
                    void Observe() => changes.Add((((IList)Value("Movies")).Count, ((IList)Value("Series")).Count,
                        (bool)Value("NoticeOpen"), (bool)Value("IsReady")));
                    void Read()
                    {
                        changes.Clear();
                        ((Task)type.GetMethod("ReloadAsync", Members)!.Invoke(model, null)!).GetAwaiter().GetResult();
                    }
                    ownerType.GetEvent("Changed", Members)!.GetAddMethod(nonPublic: true)!.Invoke(owner, [(Action)Observe]);
                    try
                    {
                        ownerType.GetMethod("Attach", Members)!.Invoke(owner, [fixture.Service, null]);
                        Assert.Equal((1, 1, false, true), changes.Last());
                        Read();
                        Assert.True(changes.Count <= 2, $"列表不变仍同步首页 {changes.Count} 次");
                        Assert.Equal((1, 1, false, true), changes.Last());
                        fixture.Transport.Fail = true;
                        Read();
                        Assert.Equal((1, 1, true, true), changes.Last());
                        Assert.True((bool)Value("WallListFailed"));
                        type.GetProperty("NoticeOpen", Members)!.SetValue(model, false);
                        Assert.Equal((1, 1, false, true), changes.Last());
                        Assert.True((bool)Value("WallListFailed"));
                        fixture.Transport.Fail = false;
                        fixture.Transport.Kind = "empty";
                        Read();
                        Assert.Equal((0, 0, false, true), changes.Last());
                        Assert.False((bool)Value("WallListFailed"));
                        fixture.Transport.Kind = "series";
                        Read();
                        Assert.Equal((0, 1, false, true), changes.Last());
                        Assert.Equal(5, fixture.Transport.ListReads);
                        Assert.Equal(0, fixture.Transport.Writes);
                    }
                    finally { ownerType.GetMethod("Release", Members)!.Invoke(owner, null); }
                });
                foreach (var kind in new[] { "both", "movie", "series", "empty" })
                    Test("MP 订阅库汇总空态与集合恢复 " + kind, () =>
                    {
                        using var f = new Fixture(type, "mp-subscriptions", kind);
                        var movies = f.Get("Movies");
                        var series = f.Get("Series");
                        f.Read();
                        Assert.Equal(kind == "empty" ? "Visible" : "Collapsed", f.Get("EmptyStateVisibility").ToString());
                        Assert.Equal("Collapsed", f.Get("LoadingVisibility").ToString());
                        f.Transport.Kind = "both";
                        f.Read();
                        Assert.Equal("Collapsed", f.Get("EmptyStateVisibility").ToString());
                        Assert.True(ReferenceEquals(movies, f.Get("Movies")));
                        Assert.True(ReferenceEquals(series, f.Get("Series")));
                        Assert.Equal(0, f.Transport.Writes);
                    });
                foreach (var series in new[] { false, true })
                {
                    var key = series ? Momoka.Emby.HomeLayout.MoviePilotSeries : Momoka.Emby.HomeLayout.MoviePilotMovies;
                    Test("R-036 当前分类空而另一分类有数据 " + key, () =>
                    {
                        using var f = new Fixture(type, key, series ? "movie" : "series");
                        f.Read();
                        Assert.Equal("Visible", f.Get("Visible").ToString(), "共享主页Visible仍是任一分类有数据");
                        Assert.Equal("Visible", f.Get("EmptyStateVisibility").ToString());
                        Assert.Equal("Collapsed", f.Get("LoadingVisibility").ToString());
                        Assert.False((bool)f.Get("Loading"));
                        Assert.Equal(0, f.Transport.Writes);
                    });
                    Test("R-036 本类空且另一类旧数据，实际刷新挂起显示读取中 " + key, () =>
                    {
                        using var f = new Fixture(type, key, series ? "movie" : "series");
                        f.Read();
                        f.Transport.Hold = true;
                        var read = f.StartRead();
                        Assert.False(read.IsCompleted);
                        Assert.True((bool)f.Get("Busy"));
                        Assert.True((bool)f.Get("Loading"));
                        Assert.Equal("Visible", f.Get("LoadingVisibility").ToString());
                        Assert.Equal("Collapsed", f.Get("EmptyStateVisibility").ToString());
                        f.Transport.Release();
                        read.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
                        Assert.Equal("Visible", f.Get("EmptyStateVisibility").ToString());
                        Assert.Equal("Collapsed", f.Get("LoadingVisibility").ToString());
                    });
                    Test("R-036 本类最后条目读取后移除会更新空态通知 " + key, () =>
                    {
                        using var f = new Fixture(type, key, "both");
                        f.Read();
                        Assert.Equal("Collapsed", f.Get("EmptyStateVisibility").ToString());
                        var notifications = new List<string>();
                        ((System.ComponentModel.INotifyPropertyChanged)f.Vm).PropertyChanged += (_, e) => notifications.Add(e.PropertyName ?? "");
                        f.Transport.Kind = series ? "movie" : "series";
                        f.Read();
                        Assert.Equal("Visible", f.Get("EmptyStateVisibility").ToString());
                        Assert.True(notifications.Contains("EmptyStateVisibility"));
                        Assert.True(notifications.Contains("Loading"));
                        Assert.Equal(0, f.Transport.Writes, "仅模拟确认写后服务器读取列表，不执行真实删除");
                    });
                    Test("R-036 本类读取错误保留重试，恢复后只显示空态 " + key, () =>
                    {
                        using var f = new Fixture(type, key, series ? "movie" : "series");
                        f.Read();
                        f.Transport.Fail = true;
                        f.Read();
                        Assert.True((bool)f.Get("NoticeOpen"));
                        Assert.Equal("Collapsed", f.Get("EmptyStateVisibility").ToString());
                        Assert.Equal("Visible", f.Get("WallListErrorVisibility").ToString());
                        Assert.Equal("Visible", f.Get("Visible").ToString());
                        var notifications = new List<string>();
                        ((System.ComponentModel.INotifyPropertyChanged)f.Vm).PropertyChanged += (_, e) => notifications.Add(e.PropertyName ?? "");
                        f.Transport.Fail = false;
                        f.Read();
                        Assert.False((bool)f.Get("NoticeOpen"));
                        Assert.True(notifications.Contains("WallListErrorVisibility"));
                        Assert.Equal("Collapsed", f.Get("WallListErrorVisibility").ToString());
                        Assert.Equal("Visible", f.Get("EmptyStateVisibility").ToString());
                        Assert.Equal("Visible", f.Get("WallEmptyVisibility").ToString());
                    });
                }
                Test("R-036 同VM分类切换仅改页面投影且立即通知", () =>
                {
                    using var f = new Fixture(type, Momoka.Emby.HomeLayout.MoviePilotMovies, "series");
                    f.Read();
                    var movies = f.Get("Movies");
                    var seriesRows = f.Get("Series");
                    var changes = new List<string>();
                    ((System.ComponentModel.INotifyPropertyChanged)f.Vm).PropertyChanged += (_, e) => changes.Add(e.PropertyName ?? "");
                    f.SetCategory(Momoka.Emby.HomeLayout.MoviePilotSeries);
                    Assert.Equal("Collapsed", f.Get("EmptyStateVisibility").ToString());
                    Assert.True(changes.Contains("EmptyStateVisibility"));
                    Assert.True(ReferenceEquals(movies, f.Get("Movies")));
                    Assert.True(ReferenceEquals(seriesRows, f.Get("Series")));
                    f.SetCategory(Momoka.Emby.HomeLayout.MoviePilotMovies);
                    Assert.Equal("Visible", f.Get("EmptyStateVisibility").ToString());
                    f.SetCategory("unknown-page");
                    Assert.Equal("Collapsed", f.Get("EmptyStateVisibility").ToString(), "未知分类退回主页语义，不误删数据");
                    Assert.Equal(0, f.Transport.Writes);
                });
                Test("R-036 主页共享VM保留任一分类语义", () =>
                {
                    using var f = new Fixture(type, null, "series");
                    f.Read();
                    Assert.Equal("Visible", f.Get("Visible").ToString());
                    Assert.Equal("Collapsed", f.Get("EmptyStateVisibility").ToString());
                    f.Transport.Hold = true;
                    var read = f.StartRead();
                    Assert.False((bool)f.Get("Loading"), "共享主页有任一内容时由行顶部细进度显示刷新");
                    f.Transport.Release();
                    read.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
                });
                Test("R-036 订阅库先选分类再读取，详情标签仅在读取失败时可重试", () =>
                {
                    var page = File.ReadAllText(Path.Combine(root, "src", "Momoka.Shell", "Views", "MoviePilotSubscriptionsPage.xaml.cs"));
                    var owner = page.IndexOf("_owner = new MoviePilotHomeSubscriptions()", StringComparison.Ordinal);
                    var scope = page.IndexOf("_owner.ViewModel.UsePageCategory(request.Key)", StringComparison.Ordinal);
                    var attach = page.IndexOf("_owner.Attach(request.Service, request.Open)", StringComparison.Ordinal);
                    Assert.True(owner >= 0 && owner < scope && scope < attach, "建立属主后须先设置分类再开始读取");
                    Assert.Contains("_tab == SubscriptionLibraryTab.Detail ? ViewModel.EmptyStateVisibility : Visibility.Collapsed", page);
                    Assert.Contains("_observed.PropertyChanged += OnViewModelChanged;", page);
                    var changeHandler = page[page.IndexOf("private void OnViewModelChanged(", StringComparison.Ordinal)..];
                    Assert.Contains("nameof(MoviePilotSubscriptionsViewModel.EmptyStateVisibility)", changeHandler);
                    Assert.Contains("Bindings.Update();", changeHandler);
                    var xaml = XDocument.Load(Path.Combine(root, "src", "Momoka.Shell", "Views", "MoviePilotSubscriptionsPage.xaml"));
                    XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
                    var empty = xaml.Descendants().Single(element => (string?)element.Attribute(x + "Name") == "EmptyState");
                    Assert.Equal("{x:Bind TabEmptyVisibility(), Mode=OneTime}", (string?)empty.Attribute("Visibility"));
                    Assert.Equal("EmptyText", (string?)empty.Elements().Single().Attribute(x + "Name"));
                    var retry = xaml.Descendants().Single(element => (string?)element.Attribute("Command") == "{x:Bind ViewModel.RefreshCommand}");
                    Assert.Equal("重试", (string?)retry.Attribute("Content"));
                    Assert.Equal("{x:Bind ViewModel.WallListErrorVisibility, Mode=OneWay}", (string?)retry.Parent!.Attribute("Visibility"));
                });
                RegisterEpisodeRows(assembly, root);
                RegisterDetailLayout(root);
                RegisterRelatedLoading(assembly, root);
                return TestHarness.Run();
            }
            finally { AssemblyLoadContext.Default.Resolving -= Resolve; }
            Assembly? Resolve(AssemblyLoadContext context, AssemblyName name)
            {
                var candidate = Path.Combine(directory, name.Name + ".dll");
                return File.Exists(candidate) ? context.LoadFromAssemblyPath(candidate) : null;
            }
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }

    private static void RegisterDetailLayout(string root)
    {
        Test("MP 详情布局：片名与整季统计、独立播放、管理操作、剧情和资料分组", () =>
        {
            var document = XDocument.Load(Path.Combine(root, "src", "Momoka.Shell", "Views", "MoviePilotSubscriptionPage.xaml"));
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            XElement Named(string name) => document.Descendants().Single(element => (string?)element.Attribute(x + "Name") == name);
            var primary = Named("BodyPrimary");
            var body = Named("BodyRow");
            Assert.True(ReferenceEquals(primary.Parent, Named("HeroRow")));
            // 2026-11-14 用户令「去掉订阅详情页的卡片」：头部不再有 HeroSurface / HeroMica 那层卡面。
            Assert.True(ReferenceEquals(Named("HeroGrid").Parent, primary));
            Assert.False(document.Descendants().Any(element => (string?)element.Attribute(x + "Name") is "HeroSurface" or "HeroMica" or "HeroFactColumn"));
            // 操作与剧情共用海报左边线，完整剧情仍由原控件展示。
            Assert.False(document.Descendants().Any(element => element.Name.LocalName == "TextBlock"
                && (string?)element.Attribute("Text") == "简介"), "「简介」两个字还在页面上");
            var overviewPanel = Named("HeroOverview");
            var actions = Named("DetailActions");
            Assert.True(ReferenceEquals(overviewPanel.Parent, primary));
            var commands = Named("HeroCommands");
            Assert.True(ReferenceEquals(commands.ElementsBeforeSelf().Last(), Named("HeroGrid")));
            Assert.True(ReferenceEquals(commands.ElementsAfterSelf().First(), Named("PlaybackHint")));
            Assert.True(ReferenceEquals(overviewPanel.ElementsBeforeSelf().Last(), Named("PlaybackHint")));
            Assert.True(ReferenceEquals(actions.Parent, commands) && ReferenceEquals(Named("ManagementBar").Parent, commands));
            Assert.Contains("TextVisibility(MediaViewModel.Overview)", (string?)overviewPanel.Attribute("Visibility") ?? "");
            Assert.Null(overviewPanel.Attribute("Margin"));
            var overview = Named("HeroOverviewText");
            var readMore = Named("HeroOverviewReadMore");
            Assert.True(ReferenceEquals(overview.Parent, overviewPanel) && ReferenceEquals(readMore.Parent, overviewPanel));
            Assert.Equal("{x:Bind MediaViewModel.ToggleOverviewCommand}", (string?)readMore.Attribute("Command"));
            var tip = overview.Descendants().Single(element => element.Name.LocalName == "ToolTip");
            var fullText = tip.Descendants().Single(element => element.Name.LocalName == "TextBlock");
            Assert.Equal("{x:Bind MediaViewModel.Overview, Mode=OneWay}", (string?)fullText.Attribute("Text"));
            var search = Named("SearchSubscription");
            var subtitles = Named("SearchMediaSubtitles");
            Assert.True(subtitles.Ancestors().Contains(search));
            Assert.Equal("MenuFlyoutItem", subtitles.Name.LocalName);
            Assert.Equal("OnSearchSubtitles", (string?)subtitles.Attribute("Click"));
            Assert.Equal("按标题搜索|按 IMDb 搜索|搜索字幕", string.Join("|", search.Descendants()
                .Where(node => node.Name.LocalName == "MenuFlyoutItem").Select(node => (string?)node.Attribute("Text"))));
            var subscribe = Named("ChooseSubscribeSeasons");
            Assert.True(ReferenceEquals(subscribe.Parent, actions));
            Assert.Equal("{StaticResource EgActionButtonStyle}", (string?)subscribe.Attribute("Style"));
            Assert.Equal("{x:Bind MediaViewModel.SubscribeLabel, Mode=OneWay}", (string?)subscribe.Attribute("AutomationProperties.Name"));
            Assert.Equal("{x:Bind MediaViewModel.SubscribeGlyph, Mode=OneWay}", (string?)Named("SubscribeHeart").Attribute("Glyph"));
            Assert.Contains("IsFullySubscribed", (string?)Named("SubscribeHeart").Attribute("Foreground") ?? "");
            Assert.Contains("SeasonsVisibility", (string?)Named("SubscribeHeart").Attribute("Foreground") ?? "");
            var play = Named("PlayMediaLibraryItem");
            Assert.True(ReferenceEquals(play.Parent, commands) && ReferenceEquals(commands.Elements().First(e => e.Name.LocalName == "Button"), play));
            Assert.Equal("{StaticResource EgPlayActionButtonStyle}", (string?)play.Attribute("Style"));
            Assert.Equal("{x:Bind ViewModel.PlayFirstCommand}", (string?)play.Attribute("Command"));
            Assert.Equal("{x:Bind ViewModel.PlayFirstName, Mode=OneWay}", (string?)play.Attribute("AutomationProperties.Name"));
            Assert.Equal("{x:Bind ViewModel.PlayFirstName, Mode=OneWay}", (string?)play.Attribute("ToolTipService.ToolTip"));
            Assert.Equal("{x:Bind ViewModel.PlayFirstLabel, Mode=OneWay}", (string?)Named("PlayLabel").Attribute("Text"));
            Assert.Equal("{x:Bind ViewModel.PlayFirstCompactLabel, Mode=OneWay}", (string?)Named("CompactPlayLabel").Attribute("Text"));
            Assert.Equal("Path", Named("PlayGlyph").Name.LocalName);
            Assert.Equal("{Binding Foreground, ElementName=PlayMediaLibraryItem}", (string?)Named("PlayGlyph").Attribute("Fill"));
            Assert.Equal("14", (string?)Named("PlayGlyph").Attribute("Width"));
            Assert.Equal("16", (string?)Named("PlayGlyph").Attribute("Height"));
            Assert.True(ReferenceEquals(Named("PlayGlyph").Parent, Named("PlayLabel").Parent));
            Assert.False(play.Descendants().Any(child => child.Name.LocalName == "Border"));
            var templates = new Dictionary<string, string>
            {
                ["SearchSubscription"] = "EgSearchActionContent",
                ["SearchAniBt"] = "EgSiteSearchActionContent",
                ["PlaySubscriptionTrailer"] = "EgTrailerActionContent"
            };
            var more = Named("MoreActions");
            Assert.True(ReferenceEquals(more, actions.Elements().Last()), "更多应位于操作排末尾");
            Assert.Equal("\uE712", (string?)more.Elements().Single().Attribute("Glyph"));
            Assert.Equal("OnMoreActions", (string?)more.Attribute("Click"));
            Assert.Equal("{StaticResource EgActionHeight}", (string?)more.Attribute("Width"));
            Assert.Equal("更多", (string?)more.Attribute("AutomationProperties.Name"));
            foreach (var name in templates.Keys)
            {
                var button = Named(name);
                Assert.True(ReferenceEquals(button.Parent, name == "SearchSubscription" ? commands : actions));
                Assert.Equal("{StaticResource EgActionButtonStyle}", (string?)button.Attribute("Style"));
                Assert.Null(button.Attribute("CornerRadius"));
                Assert.Equal("{StaticResource EgSmallSurfaceCornerRadius}", (string?)document.Descendants()
                    .Single(element => (string?)element.Attribute(x + "Key") == "EgActionButtonStyle").Elements()
                    .Single(setter => (string?)setter.Attribute("Property") == "CornerRadius").Attribute("Value"));
                Assert.Equal($"{{StaticResource {templates[name]}}}", (string?)button.Attribute("ContentTemplate"));
                var content = document.Descendants().Single(element =>
                    (string?)element.Attribute(x + "Key") == templates[name]);
                Assert.True(content.Descendants().Any(element => element.Name.LocalName == "FontIcon"),
                    name + " 的前置图标没了");
            }
            Assert.False(actions.Elements().Any(element => (string?)element.Attribute(x + "Name") == "EditSubscription"),
                "编辑订阅仍占用操作排");
            // 同日用户令「TMDB IMDb 移到 一场生日，两个世界。 下面」。
            Assert.True(ReferenceEquals(Named("MediaSourceLinks").Parent, Named("HeroContent")));
            Assert.True(ReferenceEquals(Named("MediaSourceLinks").ElementsBeforeSelf().Last(), Named("MediaTagline")));
            // 2026-11-14 用户令「评分卡片放到参考图片 发现更多 的那个位置」：资料卡与左列同住正文两列网格。
            Assert.True(ReferenceEquals(Named("HeroFacts").Parent, body));
            Assert.True(ReferenceEquals(Named("BodyFlow").Parent, body));
            Assert.True(ReferenceEquals(Named("SeasonPanel").Parent, Named("BodyFlow")));
            Assert.True(ReferenceEquals(Named("PeoplePanel").Parent, Named("BodyFlow")));
            // 2026-11-17「给订阅详情页的卡片添加更多信息」（63c400c）在资料卡里加回了活的
            // SubscriptionFacts 摘要列表，这里只再管当年那层被撤掉的正文卡 BodyLayout。
            Assert.False(document.Descendants().Any(element => (string?)element.Attribute(x + "Name") is "BodyLayout"));
            foreach (var name in new[] { "PeoplePanel", "RecommendationsPanel", "SimilarPanel" })
                Assert.False(Named(name).Attributes().Any(attribute => attribute.Name.LocalName == "Width"));
            Assert.False(Named("HeroFacts").Attributes().Any(attribute => attribute.Name.LocalName == "Height"));
            Assert.False(Named("HeroFacts").Descendants().Any(element => element.Name.LocalName == "ScrollViewer"));
            Assert.Equal("128", (string?)Named("OpenRelatedMedia").Attribute("Width"));
            Assert.Equal("Transparent", (string?)Named("OpenRelatedMedia").Attribute("Background"));
            Assert.Equal("0", (string?)Named("OpenRelatedMedia").Attribute("BorderThickness"));
            foreach (var key in new[] { "ButtonBackgroundPointerOver", "ButtonBackgroundPressed", "ButtonBackgroundDisabled" })
                Assert.True(Named("OpenRelatedMedia").Descendants().Any(element => (string?)element.Attribute(x + "Key") == key
                    && (string?)element.Attribute("Color") == "Transparent"));
            Assert.Equal("184", (string?)Named("RelatedArtwork").Attribute("Height"));
            Assert.Equal("Wrap", (string?)Named("RelatedTitle").Attribute("TextWrapping"));
            Assert.False(Named("RelatedTitle").Attributes().Any(attribute => attribute.Name.LocalName is "TextTrimming" or "MaxLines"));
            Assert.False(Named("HeroSection").Attributes().Any(attribute => attribute.Name.LocalName == "MinHeight"));
            Assert.Equal("Top", (string?)Named("HeroOverview").Attribute("VerticalAlignment"));
            Assert.Equal("OnDetailViewChanged", (string?)Named("DetailScroll").Attribute("ViewChanged"));
            // 2026-11-14 用户令「去掉顶部的主页 › 片名」：这一页也交回面包屑那一行，正文顶到标题栏下沿。
            var shell = File.ReadAllText(Path.Combine(root, "src", "Momoka.Shell", "Views", "ShellPage.xaml.cs"));
            var chromeStart = shell.IndexOf("private void ApplyChrome", StringComparison.Ordinal);
            var chromeEnd = shell.IndexOf("internal static Visibility BackVisibilityFor", StringComparison.Ordinal);
            Assert.True(chromeStart >= 0 && chromeEnd > chromeStart, "找不到 ApplyChrome 或它的结束位置");
            var chrome = shell[chromeStart..chromeEnd];
            Assert.True(chrome.Contains("ContentFrame.Content is MoviePilotSubscriptionPage", StringComparison.Ordinal)
                && chrome.Contains("!subscriptionDetail", StringComparison.Ordinal),
                "订阅详情页仍占着顶部面包屑那一行");
            var seasons = XDocument.Load(Path.Combine(root, "src", "Momoka.Shell", "Views", "MoviePilotMediaSeasonsView.xaml"));
            var groupHeading = seasons.Descendants().Single(element => (string?)element.Attribute(x + "Name") == "EpisodeGroupsHeading");
            Assert.False(seasons.Descendants().Any(element => (string?)element.Attribute(x + "Name") == "SeasonsHeading"));
            Assert.Equal("季与剧集", (string?)Named("SeasonHead").Attribute("Title"));
            Assert.Equal("选择剧集组", (string?)groupHeading.Attribute("Text"));
            var groupList = seasons.Descendants().Single(element => (string?)element.Attribute(x + "Name") == "EpisodeGroups");
            Assert.True(ReferenceEquals(groupHeading.ElementsAfterSelf().First(), groupList.Parent));
            Assert.Equal("{x:Bind ViewModel.GroupsVisibility, Mode=OneWay}", (string?)groupList.Parent!.Attribute("Visibility"));
            Assert.Equal("{x:Bind ViewModel.GroupsVisibility, Mode=OneWay}", (string?)groupHeading.Attribute("Visibility"));
            var group = seasons.Descendants().Single(element => (string?)element.Attribute(x + "Name") == "SwitchEpisodeGroup");
            Assert.Equal("Transparent", (string?)group.Attribute("Background"));
            Assert.Equal("{x:Bind SwitchCommand}", (string?)group.Attribute("Command"));
            Assert.True(group.Descendants().Any(element => (string?)element.Attribute("Visibility") == "{x:Bind CurrentVisibility}"));
            foreach (var key in new[] { "ButtonBackgroundPointerOver", "ButtonBackgroundPressed", "ButtonBackgroundDisabled" })
                Assert.True(group.Descendants().Any(element => (string?)element.Attribute(x + "Key") == key
                    && (string?)element.Attribute("ResourceKey") == (key == "ButtonBackgroundDisabled" ? "EgAccentSoftBrush" : "CardBackgroundFillColorSecondaryBrush")));
            const string headerKey = "ExpanderHeaderBackground";
            Assert.True(seasons.Descendants().Any(element => (string?)element.Attribute("Source") == "ms-appx:///Theme/DialogControls.xaml"));
            Assert.False(seasons.Descendants().Any(element => (string?)element.Attribute(x + "Key") == headerKey));
            var panelStyles = XDocument.Load(Path.Combine(root, "src", "Momoka.Shell", "Theme", "DialogControls.xaml"));
            var dictionaries = panelStyles.Descendants().Single(element => element.Name.LocalName == "ResourceDictionary.ThemeDictionaries");
            foreach (var mode in new[] { "Dark", "Light", "HighContrast" })
            {
                var dictionary = dictionaries.Elements().Single(element => (string?)element.Attribute(x + "Key") == mode);
                var headerFill = dictionary.Elements().SingleOrDefault(element => (string?)element.Attribute(x + "Key") == headerKey);
                if (mode == "HighContrast") Assert.Null(headerFill);
                else Assert.Equal("CardBackgroundFillColorDefaultBrush", (string?)headerFill?.Attribute("ResourceKey"), mode);
            }
            var status = seasons.Descendants().Single(element => (string?)element.Attribute(x + "Name") == "SeasonHeaderStatus");
            var heart = seasons.Descendants().Single(element => (string?)element.Attribute(x + "Name") == "SubscribeMediaSeason");
            var remainder = seasons.Descendants().Single(element => (string?)element.Attribute(x + "Name") == "SeasonHeaderRemainder");
            var header = status.Ancestors().Single(element => element.Name.LocalName == "Expander.Header");
            Assert.True(heart.Ancestors().Contains(header) && ReferenceEquals(heart.Parent, header.Elements().Single()),
                "入库摘要与订阅按钮应同属一个季标题");
            Assert.True(ReferenceEquals(status.Parent, remainder.Parent) && status.Parent!.Name.LocalName == "WrapRow",
                "已入库和未入库摘要应在同一行按宽度换行");
            Assert.Equal("{x:Bind HeaderRemainder, Mode=OneWay}", (string?)remainder.Attribute("Text"));
            Assert.Equal("1", (string?)heart.Attribute("Grid.Column"));
            var filter = seasons.Descendants().Single(element => (string?)element.Attribute(x + "Name") == "EpisodeFilter");
            Assert.Equal("全部|已入库|未入库（含待入库）|待入库|缺集", string.Join("|", filter.Elements().Select(row => row.Attribute("Content")?.Value)));
            Assert.Equal("OnFilesFilterChanged", (string?)filter.Attribute("SelectionChanged"));
            Assert.Equal("{x:Bind HeaderStatus, Mode=OneWay}", (string?)status.Attribute("Text"));
            Assert.False(seasons.Descendants().Attributes("Text").Any(attribute => attribute.Value == "{x:Bind SeasonMeta}"));
            var grid = Named("HeroGrid");
            var columns = grid.Elements().Single(element => element.Name.LocalName == "Grid.ColumnDefinitions");
            Assert.True(columns.Elements().Select(column => (string?)column.Attribute("Width")).SequenceEqual(new[] { "Auto", "*" }),
                "海报旁的片名和状态应使用剩余宽度");
            var poster = Named("DetailPoster");
            Assert.True(ReferenceEquals(poster.Parent, grid));
            Assert.Equal("0", (string?)poster.Attribute("Grid.Column") ?? "0");
            Assert.Null(poster.Attribute("Grid.RowSpan"));
            var info = Named("HeroInfo");
            Assert.Equal("1", (string?)info.Attribute("Grid.Column"));
            Assert.True(ReferenceEquals(info.Parent, poster.Parent));
            Assert.True(ReferenceEquals(Named("HeroContent").Parent, info));
            Assert.Equal("{x:Bind MediaViewModel.Heading, Mode=OneWay}", (string?)Named("MediaTitle").Attribute("Text"));
            Assert.True(ReferenceEquals(Named("SubscriptionState"), Named("HeroContent").Elements().First()));
            foreach (var badge in new[] { Named("LibraryBadge"), Named("EmptyLibraryBadge") })
                Assert.True(ReferenceEquals(badge.Parent, Named("SubscriptionState")));
            Assert.True(ReferenceEquals(Named("SummaryMetrics").Parent, info));
            Assert.Equal("{x:Bind ViewModel.DetailMetrics, Mode=OneWay}", (string?)Named("SummaryMetrics").Attribute("ItemsSource"));
            Assert.Equal("{x:Bind MediaViewModel.SourceIdentity, Mode=OneWay}", (string?)Named("MediaIdentity").Attribute("Text"));
        });
    }

    private static void RegisterHeadings(Assembly shell)
    {
        foreach (var series in new[] { true, false })
            Test($"MP 详情：片名、年份、来源编号分层，选季和确认标题保留年份 {series}", () =>
            {
                using var fixture = new MediaFixture(shell, series);
                var type = series ? "电视剧" : "电影";
                fixture.Transport.Answer("media/42", JsonSerializer.Serialize(new
                {
                    title = "原片名",
                    year = "2026",
                    type,
                    media_source = "themoviedb",
                    media_id = "42",
                    tmdb_id = 42,
                    genres = new[] { new { name = "剧情" } },
                    original_title = "Original"
                }));
                fixture.UseFetch((_, _) => Task.FromResult(Array.Empty<byte>()));
                fixture.Reload();
                Assert.Equal("原片名", fixture.Get("Heading"));
                Assert.Equal("原片名 (2026)", fixture.Get("Title"));
                Assert.Equal($"2026  ·  {type}  ·  剧情", fixture.Get("HeadingMeta"));
                Assert.Equal($"{type} · 剧情 · TMDB 42", fixture.Get("Meta"));
                Assert.Equal("TMDB 42", fixture.Get("SourceIdentity"));
                var facts = (IEnumerable<MoviePilotMediaFact>)fixture.Get("Facts");
                Assert.True(facts.Any(fact => fact.Value == "Original") && !facts.Any(fact => fact.Label == "ID"));
                fixture.Cancel();
                Assert.True(new[] { "Heading", "HeadingMeta", "SourceIdentity" }.All(key => (string)fixture.Get(key) == ""));
            });
        Test("MP 详情：辅助 TMDB 编号与豆瓣主编号相同也不能误删", () =>
        {
            using var fixture = new MediaFixture(shell, false);
            var media = new MoviePilotMedia
            {
                Title = "原片名",
                Type = "电影",
                MediaSource = "douban",
                MediaId = "42",
                ConnectionStamp = fixture.Service.ConnectionStamp
            };
            fixture.Type.GetMethod("Attach", Members)!.Invoke(fixture.Vm,
                [fixture.Service, media, "", false, null, null, null, CancellationToken.None]);
            fixture.Transport.Answer("media/42", JsonSerializer.Serialize(new
            { title = "原片名", type = "电影", media_source = "douban", media_id = "42", douban_id = "42", tmdb_id = 42 }));
            fixture.UseFetch((_, _) => Task.FromResult(Array.Empty<byte>()));
            fixture.Reload();
            Assert.Equal("豆瓣 42", fixture.Get("SourceIdentity"));
            Assert.True(((IEnumerable<MoviePilotMediaFact>)fixture.Get("Facts")).Any(fact => fact.Value == "42"));
        });
    }

    private static void RegisterImageLifetime(Assembly shell)
    {
        foreach (var series in new[] { false, true })
            Test("MP 详情：数据读取完成后离页仍取消头图、季图、演职员和推荐图片 " + series, () =>
            {
                using var fixture = new MediaFixture(shell, series);
                // 2026-11-29 把演职员与推荐提到详情之后立刻并行：这些图与季图的到达次序不再固定，
                // 断言按 URL 认每一趟，不再按调用序号认。
                var seen = new List<(string Url, CancellationToken Token)>();
                fixture.UseFetch(async (url, token) =>
                {
                    lock (seen) seen.Add((url, token));
                    await Task.Delay(Timeout.Infinite, token);
                    throw new AssertionException("不解码或生成图片");
                });
                fixture.Reload();
                var expected = series ? 5 : 4;
                Assert.True(SpinWait.SpinUntil(() => { lock (seen) return seen.Count >= expected; }, TimeSpan.FromSeconds(5)),
                    "真实 Reload 应发起两张头图、季图、演职员和推荐图片，实际 " + seen.Count);
                Assert.Equal(expected, seen.Count, "真实 Reload 已发起两张头图、季图、演职员和推荐图片");
                Assert.True(seen.All(item => !item.Token.IsCancellationRequested));
                if (series)
                {
                    var previousSeason = TokenOf("/season.jpg");
                    var lifetime = (CancellationTokenSource)fixture.Type.GetField("_lifetime", Members)!.GetValue(fixture.Vm)!;
                    ((Task)fixture.Type.GetMethod("LoadSeasonsAsync", Members)!.Invoke(fixture.Vm, [lifetime.Token])!).GetAwaiter().GetResult();
                    Assert.True(previousSeason.IsCancellationRequested, "切组重读取消已结束季读取的后台季图");
                    Assert.False(TokenOf("/poster.jpg").IsCancellationRequested, "切组仍保留当前媒体头图");
                    Assert.False(TokenOf("/actor.jpg").IsCancellationRequested);
                }
                var previousImages = seen.Select(item => item.Token).ToArray();
                fixture.Reload();
                Assert.True(previousImages.All(token => token.IsCancellationRequested), "刷新取消上一轮后台图片");
                Assert.True(seen.Skip(previousImages.Length).All(item => !item.Token.IsCancellationRequested));
                fixture.Cancel();
                Assert.True(seen.All(item => item.Token.IsCancellationRequested), "Reload 结束后不能切断后台图片与页面的取消链");
                CancellationToken TokenOf(string suffix) => seen.First(item => item.Url.EndsWith(suffix, StringComparison.Ordinal)).Token;
            });
    }

    private static void RegisterRelatedLoading(Assembly shell, string root)
    {
        var probeReady = shell.GetType("Momoka.Shell.ShellNavigationProbe", true)!.GetMethod("PortraitProbeReady",
            BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new AssertionException("缺少实际头像流光探针就绪判据");
        bool Ready(int count, bool allPending, int requests, int gated) =>
            (bool)probeReady.Invoke(null, [count, allPending, requests, gated])!;
        Test("MP 头像流光探针：排队卡片与在飞请求均等待，拒绝空请求和漏扣请求", () =>
        {
            Assert.False(Ready(12, true, 0, 0));
            Assert.True(Ready(12, true, 1, 1));
            Assert.True(Ready(12, true, 4, 4));
            Assert.True(Ready(12, true, 12, 12));
            Assert.False(Ready(11, true, 4, 4));
            Assert.False(Ready(12, false, 4, 4));
            Assert.False(Ready(12, true, 4, 3));
            Assert.False(Ready(12, true, 4, 5));
            Assert.False(Ready(12, true, 13, 13));
        });
        Test("MP 头像流光探针：真实四并发服务的十二张图能到达就绪并在放闸后全部结束", () =>
        {
            using var transport = new StubTransport();
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var fourRequests = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var requests = 0;
            var gated = 0;
            transport.AnswerBytes("system/cache/image", [1, 2, 3]).WhenAsync("system/cache/image", token =>
            {
                Interlocked.Increment(ref requests);
                if (Interlocked.Increment(ref gated) == 4) fourRequests.TrySetResult();
                return release.Task.WaitAsync(token);
            });
            using var client = new MoviePilotClient(transport);
            var settings = new AppSettings();
            settings.MoviePilot.Enabled = true;
            settings.MoviePilot.Url = "https://moviepilot.invalid:3001/";
            settings.MoviePilot.Username = "anonymous";
            settings.MoviePilot.ProtectedPassword = "fixture-password";
            using var service = new MoviePilotService(client, new MoviePilotCredentials(PassthroughSecretProtector.Instance), settings);
            var fetch = service.CaptureImageFetcher();
            var pending = new bool[12];
            var images = Enumerable.Range(0, 12).Select(ReadAsync).ToArray();
            try
            {
                fourRequests.Task.WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
                Assert.Equal(4, Volatile.Read(ref requests), "持闸时其余八张保留在生产队列");
                Assert.True(Ready(pending.Length, pending.All(value => value), Volatile.Read(ref requests), Volatile.Read(ref gated)),
                    "十二张都在等待时，四张在飞与八张排队即可检查可见封面的流光");
                Assert.True(images.All(image => !image.IsCompleted));
            }
            finally
            {
                release.TrySetResult();
                Task.WhenAll(images).WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
            }
            Assert.Equal(12, Volatile.Read(ref requests));
            Assert.True(pending.All(value => !value), "放闸后全部图像等待必须结束");

            async Task ReadAsync(int index)
            {
                pending[index] = true;
                try { await fetch($"https://image.invalid/person-{index}.png", default); }
                finally { pending[index] = false; }
            }
        });
        Test("MP 详情：演职员、相关推荐、相似作品与剧集组在订阅列表读完前并行发出", () =>
        {
            using var fixture = new MediaFixture(shell, series: true);
            fixture.UseFetch((_, _) => Task.FromException<byte[]>(new IOException("anonymous fixture")));
            using var parked = new CountdownEvent(4);
            var parallel = false;
            fixture.Transport.When("subscribe/", () => parallel = parked.Wait(TimeSpan.FromSeconds(2)));
            foreach (var fragment in new[] { "tmdb/credits/", "tmdb/recommend/", "tmdb/similar/", "media/groups/" })
                fixture.Transport.When(fragment, () => parked.Signal());
            fixture.Reload();
            Assert.True(parallel, "订阅列表读完时，演职员、推荐、相似与剧集组四路请求应已在路上");
            Assert.Equal(1, fixture.Transport.Count("tmdb/credits/"), "演职员只读一趟");
        });

        Test("MP 详情：演员与推荐卡片只在图片请求在路上时亮流光", () =>
        {
            using var fixture = new MediaFixture(shell, series: false);
            var gate = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            fixture.UseFetch((_, _) => gate.Task);
            fixture.Reload();
            var people = Cards("People");
            var recommendations = Cards("Recommendations");
            Assert.Equal(2, people.Count);
            Assert.Equal(1, recommendations.Count);
            Assert.True(SpinWait.SpinUntil(() => Pending(people[0]) && Pending(recommendations[0]), TimeSpan.FromSeconds(5)),
                "图片请求在路上时演员与推荐卡片应亮流光");
            Assert.False(Pending(people[1]), "来源没给图的卡片不该一直闪");
            gate.SetException(new IOException("anonymous fixture"));
            Assert.True(SpinWait.SpinUntil(() => !Pending(people[0]) && !Pending(recommendations[0]), TimeSpan.FromSeconds(5)),
                "成功、失败、取消三条收尾都要停掉流光");

            List<object> Cards(string name) =>
                ((IEnumerable)fixture.Type.GetProperty(name, Members)!.GetValue(fixture.Vm)!).Cast<object>().ToList();
            static bool Pending(object card) => (bool)card.GetType().GetProperty("ImagePending", Members)!.GetValue(card)!;
        });

        Test("MP 订阅详情：演员与推荐卡片封面插了流光且绑在 ImagePending 上", () =>
        {
            var document = XDocument.Load(Path.Combine(root, "src", "Momoka.Shell", "Views", "MoviePilotSubscriptionPage.xaml"));
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            XElement Named(string name) => document.Descendants().Single(element => (string?)element.Attribute(x + "Name") == name);
            var artwork = Named("RelatedArtwork");
            var shimmer = Named("RelatedArtworkShimmer");
            Assert.Equal("Shimmer", shimmer.Name.LocalName);
            Assert.True(shimmer.Ancestors().Contains(artwork), "流光是封面那一层的一部分");
            Assert.Equal("{x:Bind ImagePending, Mode=OneWay}", (string?)shimmer.Attribute("IsActive"));
            Assert.Equal("{StaticResource EgCornerBadgeCornerRadius}", (string?)shimmer.Attribute("CornerRadius"));
        });
    }

    private static void RegisterOverviewState(Assembly shell)
    {
        Test("MP 订阅详情仅改变可见高度或资料卡列数时，顶部剧照尺寸、留白和请求次数不变", () =>
        {
            using var fixture = new MediaFixture(shell, series: true);
            var requests = fixture.Transport.Total;
            fixture.Set("HeroBandHeight", 350d);
            foreach (var width in new[] { 600d, 921d, 921.6d, 1360d, 1920d, 600d })
            {
                fixture.Set("PageWidth", width);
                double[] Read() => [ (double)fixture.Get("StoreBackdropHeight"), (double)fixture.Get("StoreBackdropWidth"),
                    (double)fixture.Get("StoreAmbientHeight"), (double)fixture.Get("StoreTailHeight"),
                    (double)fixture.Get("ContentGutterWidth") ];
                var initial = Read();
                Assert.True(initial[0] > 0 && initial[1] > 0 && initial[0] == initial[2]);
                foreach (var height in new[] { 900d, 360d, 1200d, 900d })
                {
                    fixture.Set("Viewport", height);
                    fixture.Set("WideLayout", height > 600);
                    Assert.True(Read().SequenceEqual(initial), $"{width}×{height} 的顶部尺寸受无关的视口高度或资料卡布局影响");
                }
            }
            Assert.Equal(requests, fixture.Transport.Total, "调整尺寸不能触发网络操作");
        });
        Test("MP 剧照到达前宽窗为画面留位，窄窗、图片失败和离页不留空白", () =>
        {
            using var fixture = new MediaFixture(shell, series: false);
            var gate = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            fixture.UseFetch((_, _) => gate.Task);
            fixture.Set("PageWidth", 1440d);
            fixture.Set("HeroBandHeight", 320d);
            fixture.Reload();
            Assert.True((double)fixture.Get("StoreTailHeight") > 0, "宽窗剧照到达前没有预留画面高度");
            fixture.Set("PageWidth", 760d);
            Assert.Equal(0d, (double)fixture.Get("StoreTailHeight"));
            fixture.Set("PageWidth", 1440d);
            gate.SetException(new IOException("anonymous fixture"));
            Assert.True(SpinWait.SpinUntil(() => (double)fixture.Get("StoreTailHeight") == 0, TimeSpan.FromSeconds(5)),
                "取图失败仍在为不存在的剧照留白");
            // 让旧取图请求在新详情加载中同步返回，旧失败不能收走新图的留位。
            var previous = new TaskCompletionSource<byte[]>();
            fixture.UseFetch((_, _) => previous.Task);
            fixture.Reload();
            var next = new TaskCompletionSource<byte[]>();
            fixture.UseFetch((_, _) => next.Task);
            fixture.Reload();
            previous.SetException(new IOException("previous reply"));
            Assert.True((double)fixture.Get("StoreTailHeight") > 0);
            fixture.Cancel();
            next.SetException(new IOException("late reply"));
            Assert.Equal(0d, (double)fixture.Get("StoreTailHeight"));
        });
        Test("MP 订阅详情资料卡换列只通知列数，视口增高只通知高度，商店剧照仍由页宽和标题区决定", () =>
        {
            using var fixture = new MediaFixture(shell, series: false);
            var changes = new List<string>();
            ((System.ComponentModel.INotifyPropertyChanged)fixture.Vm).PropertyChanged += (_, e) => changes.Add(e.PropertyName ?? "");
            var initial = (bool)fixture.Get("WideLayout");
            foreach (var next in new[] { !initial, initial })
            {
                changes.Clear();
                fixture.Set("WideLayout", next);
                fixture.Set("WideLayout", next);
                Assert.True(changes.SequenceEqual(["WideLayout"]), string.Join(", ", changes));
                changes.Clear();
                var height = next ? 720d : 960d;
                fixture.Set("Viewport", height);
                fixture.Set("Viewport", height);
                Assert.True(changes.SequenceEqual(["Viewport"]), string.Join(", ", changes));
                changes.Clear();
                fixture.Set("HeroBandHeight", height / 2);
                Assert.True(changes.SequenceEqual(["HeroBandHeight", "StoreBackdropHeight", "StoreAmbientHeight", "StoreTailHeight"]),
                    string.Join(", ", changes));
                Assert.Equal("Collapsed", fixture.Get("TrailerButtonVisibility").ToString());
            }
        });
        Test("MP 订阅详情页宽跨过断点时按序刷新剧照与预告，整窗宽度只更新留白", () =>
        {
            using var fixture = new MediaFixture(shell, series: false);
            var changes = new List<string>();
            ((System.ComponentModel.INotifyPropertyChanged)fixture.Vm).PropertyChanged += (_, e) => changes.Add(e.PropertyName ?? "");
            foreach (var width in new[] { 921d, 921.6d, 1024d, 1920d, 709d })
            {
                changes.Clear();
                fixture.Set("PageWidth", width);
                fixture.Set("PageWidth", width);
                Assert.True(changes.SequenceEqual(new[]
                {
                    "PageWidth", "BodySheetPadding", "HeaderPadding", "ContentGutterWidth",
                    "StorePageWidth", "StoreBackdropWidth", "StoreBackdropHeight", "StoreAmbientHeight", "StorePreviewMargin",
                    "StoreWide", "StoreTailHeight"
                }), string.Join(", ", changes));
                Assert.Equal(width >= 921.6, (bool)fixture.Get("StoreWide"));
                Assert.Equal(Math.Min(width, 1860), (double)fixture.Get("StorePageWidth"));
                changes.Clear();
                fixture.Set("FullWindowWidth", width + 240);
                Assert.True(changes.SequenceEqual(new[] { "FullWindowWidth", "BodySheetPadding", "HeaderPadding", "ContentGutterWidth" }));
            }
        });
        Test("MP 订阅详情剧情：两行截断才给全文提示，宽窄切换后随控件读数更新", () =>
        {
            using var fixture = new MediaFixture(shell, series: false);
            fixture.Set("Overview", "长剧情");
            AssertPresentation(2, "CharacterEllipsis", "Collapsed", "Collapsed");
            fixture.Set("OverviewTrimmed", true);
            AssertPresentation(2, "CharacterEllipsis", "Collapsed", "Visible");

            fixture.Set("WideLayout", true);
            fixture.Set("OverviewTrimmed", false);
            AssertPresentation(2, "CharacterEllipsis", "Collapsed", "Collapsed");
            fixture.Set("WideLayout", false);
            fixture.Set("OverviewTrimmed", true);
            AssertPresentation(2, "CharacterEllipsis", "Collapsed", "Visible");

            fixture.Set("Overview", "短剧情");
            fixture.Set("OverviewTrimmed", false);
            AssertPresentation(2, "CharacterEllipsis", "Collapsed", "Collapsed");

            fixture.Set("OverviewTrimmed", true);
            fixture.Set("Overview", "  "); // 内容已清空，上一轮排版的裁切读数仍可能为 true。
            AssertPresentation(2, "CharacterEllipsis", "Collapsed", "Collapsed");

            foreach (var wide in new[] { false, true, false })
            {
                fixture.Set("WideLayout", wide);
                fixture.Set("Overview", "长剧情");
                fixture.Set("OverviewTrimmed", false);
                AssertPresentation(2, "CharacterEllipsis", "Collapsed", "Collapsed");
                fixture.Set("OverviewTrimmed", true);
                AssertPresentation(2, "CharacterEllipsis", "Collapsed", "Visible");
                fixture.Set("Overview", "  "); // 内容已清空，上一轮排版的裁切读数仍可能为 true。
                AssertPresentation(2, "CharacterEllipsis", "Collapsed", "Collapsed");
            }

            void AssertPresentation(int lines, string trimming, string linkVisibility, string tipVisibility)
            {
                Assert.Equal(lines, (int)fixture.Get("OverviewMaxLines"));
                Assert.Equal(trimming, fixture.Get("OverviewTrimming").ToString());
                Assert.Equal(linkVisibility, fixture.Get("ReadMoreVisibility").ToString());
                Assert.Equal(tipVisibility, fixture.Get("OverviewTipVisibility").ToString());
            }
        });

        Test("MP 订阅详情剧情：另一个条目即使剧情相同也要收起，裁切继续跟随控件", () =>
        {
            using var fixture = new MediaFixture(shell, series: true);
            const string overview = "两部作品共用的长剧情。";
            fixture.Set("Overview", overview);
            fixture.Set("OverviewTrimmed", true);
            ((System.Windows.Input.ICommand)fixture.Get("ToggleOverviewCommand")).Execute(null);

            var next = new MoviePilotMedia
            {
                Title = "Another series",
                Type = "电视剧",
                MediaSource = "themoviedb",
                MediaId = "43",
                ConnectionStamp = fixture.Service.ConnectionStamp,
                Overview = overview
            };
            fixture.Type.GetMethod("Attach", Members)!.Invoke(fixture.Vm,
                [fixture.Service, next, "", false, null, null, null, CancellationToken.None]);

            Assert.Equal("Visible", fixture.Get("OverviewTipVisibility").ToString());
            Assert.Equal(2, (int)fixture.Get("OverviewMaxLines"));
            Assert.False((bool)fixture.Get("OverviewExpanded"));
            Assert.Equal("Collapsed", fixture.Get("ReadMoreVisibility").ToString());
            fixture.Set("OverviewTrimmed", false);
            Assert.Equal("Collapsed", fixture.Get("OverviewTipVisibility").ToString());
        });
    }

    private sealed class MediaFixture : IDisposable
    {
        private readonly MoviePilotClient _client;
        public StubTransport Transport { get; }
        public MoviePilotService Service { get; }
        public object Vm { get; }
        public MediaFixture(Assembly shell, bool series)
        {
            Transport = new StubTransport()
                .Answer("login/access-token", "{\"access_token\":\"fixture-token\"}")
                .Answer("dashboard/system", "{}")
                .Answer("media/42", JsonSerializer.Serialize(new { title = "Fixture", type = series ? "电视剧" : "电影", media_source = "themoviedb", media_id = "42", poster_path = "/poster.jpg", backdrop_path = "/backdrop.jpg", season_info = series ? new[] { new { season_number = 1, name = "Season 1", episode_count = 1, poster_path = "/season.jpg" } } : [] }))
                .Answer("subscribe/", "[]")
                .Answer("media/groups/", "[]")
                .Answer("mediaserver/exists_remote", "{}")
                .Answer("tmdb/credits/", "[{\"id\":1,\"name\":\"Actor\",\"profile_path\":\"/actor.jpg\"},{\"id\":2,\"name\":\"Extra\"}]")
                .Answer("tmdb/recommend/", "[{\"title\":\"Related\",\"type\":\"电影\",\"media_source\":\"themoviedb\",\"media_id\":\"43\",\"poster_path\":\"/related.jpg\"}]")
                .Answer("tmdb/similar/", "[]");
            var settings = new AppSettings();
            settings.MoviePilot.Enabled = true;
            settings.MoviePilot.Url = "http://192.0.2.10:3001";
            settings.MoviePilot.Username = "anonymous";
            settings.MoviePilot.ProtectedPassword = "fixture-password";
            _client = new MoviePilotClient(Transport);
            Service = new MoviePilotService(_client, new MoviePilotCredentials(PassthroughSecretProtector.Instance), settings);
            Assert.True(Service.RefreshAvailabilityAsync().GetAwaiter().GetResult());
            Vm = Activator.CreateInstance(shell.GetType("Momoka.Shell.ViewModels.MoviePilotMediaViewModel", true)!)!;
            var media = new MoviePilotMedia { Title = "Fixture", Type = series ? "电视剧" : "电影", MediaSource = "themoviedb", MediaId = "42", ConnectionStamp = Service.ConnectionStamp };
            Type.GetMethod("Attach", Members)!.Invoke(Vm, [Service, media, "", false, null, null, null, CancellationToken.None]);
        }
        public Type Type => Vm.GetType();
        public object Get(string property) => Type.GetProperty(property, Members)!.GetValue(Vm)!;
        public void Set(string property, object value) => Type.GetProperty(property, Members)!.SetValue(Vm, value);
        public void UseFetch(Func<string, CancellationToken, Task<byte[]>> fetch) => Type.GetField("_fetchImage", Members)!.SetValue(Vm, fetch);
        public void Reload() => ((Task)Type.GetMethod("ReloadAsync", Members)!.Invoke(Vm, null)!).GetAwaiter().GetResult();
        public void Cancel() => Type.GetMethod("Cancel", Members)!.Invoke(Vm, null);
        public void Dispose()
        {
            Cancel();
            ((IDisposable)Vm).Dispose();
            Service.Dispose(); _client.Dispose(); Transport.Dispose();
        }
    }

    private static void RegisterEpisodeRows(Assembly shell, string root)
    {
        var subscriptionType = shell.GetType("Momoka.Shell.ViewModels.MoviePilotSubscriptionEpisodeRow", true)!;
        var mediaType = shell.GetType("Momoka.Shell.ViewModels.MoviePilotMediaEpisodeRow", true)!;
        foreach (var (name, number, title, expected) in new[]
        {
            ("有标题保留集号并裁掉两端空白", 1, "  重逢  ", "第 1 集 · 重逢"),
            ("空标题只显示集号", 1, "", "第 1 集"),
            ("空白标题只显示集号", 1, " \t\r\n　", "第 1 集"),
            ("默认标题不重复", 1, "第 1 集", "第 1 集"),
            ("无空格默认标题不重复", 1, "第1集", "第 1 集"),
            ("全角及换行空白默认标题不重复", 1, " \t第　1集\r\n", "第 1 集"),
            ("相似标题不误当默认标题", 1, "第 1 集后记", "第 1 集 · 第 1 集后记"),
            ("电影标题仍显示电影身份", 0, " 心愿 ", "电影 · 心愿"),
            ("电影默认标题不重复", 0, " 电　影\t", "电影")
        })
        {
            Test("订阅分集标题：" + name, () =>
            {
                var row = SubscriptionRow(subscriptionType, new(number, title, "", [], []));
                Assert.Equal(expected, RowProperty(row, "RowTitle"));
                Assert.Equal("搜索资源 · " + expected, RowProperty(row, "SearchName"), "可访问名称与显示标题一致");
                Assert.Equal("播放 · " + expected, RowProperty(row, "PlayName"));
            });
        }
        foreach (var (name, description, visibility) in new[]
        {
            ("空简介", "", "Collapsed"),
            ("空白简介", " \t\r\n　", "Collapsed"),
            ("有简介", "一段关于重逢的故事。", "Visible")
        })
        {
            Test("订阅分集简介：" + name, () =>
            {
                var row = SubscriptionRow(subscriptionType, new(1, "重逢", description, [], []));
                Assert.Equal(visibility, RowProperty(row, "DescriptionVisibility")?.ToString());
                Assert.Equal(description, RowProperty(row, "Description"), "显隐不清空元数据");
            });
            Test("普通分集简介：" + name, () =>
            {
                var row = MediaRow(mediaType, new(1, "重逢", description, "", "", null));
                Assert.Equal(visibility, RowProperty(row, "OverviewVisibility")?.ToString());
                Assert.Equal(description, RowProperty(row, "Overview"));
            });
        }
        foreach (var (name, url) in new[] { ("未提供图片", ""), ("仅有URL未取得图片", "https://art.invalid/episode.jpg") })
        {
            Test("订阅分集无图：" + name, () =>
            {
                var row = SubscriptionRow(subscriptionType, new(1, "重逢", "", [], []) { ArtworkUrl = url });
                Assert.Null(RowProperty(row, "Artwork"));
                Assert.Equal("Collapsed", RowProperty(row, "ArtworkVisibility")?.ToString(), "未取得图片不保留空图片区域");
            });
            Test("普通分集无图：" + name, () =>
            {
                var row = MediaRow(mediaType, new(1, "重逢", "", "", url, null));
                Assert.Null(RowProperty(row, "Artwork"));
                Assert.Equal("Collapsed", RowProperty(row, "ArtworkVisibility")?.ToString());
            });
        }
        Test("季订阅状态动态绑定：心形、提示及名称随原行更新", () =>
        {
            var xaml = File.ReadAllText(Path.Combine(root, "src", "Momoka.Shell", "Views", "MoviePilotMediaSeasonsView.xaml"));
            Assert.Contains("Glyph=\"{x:Bind HeartGlyph, Mode=OneWay}\"", xaml);
            Assert.Contains("ToolTipService.ToolTip=\"{x:Bind SubscribeLabel, Mode=OneWay}\"", xaml);
            Assert.Contains("AutomationProperties.Name=\"{x:Bind SubscribeLabel, Mode=OneWay}\"", xaml);
        });
    }

    private static object SubscriptionRow(Type type, MoviePilotSubscriptionEpisode episode)
    {
        // Only the actual row's constructor/properties run. The generic delegate types belong to
        // the loaded Shell; invoking an action would fail before any playback or search work.
        var play = typeof(MoviePilotSubscriptionPageStateTests).GetMethod(nameof(RejectPlay), BindingFlags.Static | BindingFlags.NonPublic)!
            .MakeGenericMethod(type).CreateDelegate(typeof(Func<,>).MakeGenericType(type, typeof(Task)));
        var search = typeof(MoviePilotSubscriptionPageStateTests).GetMethod(nameof(RejectSearch), BindingFlags.Static | BindingFlags.NonPublic)!
            .MakeGenericMethod(type).CreateDelegate(typeof(Action<>).MakeGenericType(type));
        Func<bool> unavailable = () => false;
        return Activator.CreateInstance(type, [episode, unavailable, unavailable, play, unavailable, search])!;
    }

    private static object MediaRow(Type type, MoviePilotMediaEpisode episode) =>
        Activator.CreateInstance(type, [episode, null, (Action)(() => throw new AssertionException("分集状态夹具不得搜索"))])!;

    private static object? RowProperty(object row, string property) =>
        (row.GetType().GetProperty(property, Members) ?? throw new AssertionException("当前Shell分集行缺少属性：" + property)).GetValue(row);

    private static Task RejectPlay<TRow>(TRow row) => throw new AssertionException("分集状态夹具不得播放");
    private static void RejectSearch<TRow>(TRow row) => throw new AssertionException("分集状态夹具不得搜索");

    private sealed class Fixture : IDisposable
    {
        private readonly Type _type;
        private readonly MoviePilotClient _client;
        private readonly MoviePilotService _service;
        public SubscriptionTransport Transport { get; } = new();
        public MoviePilotService Service => _service;
        public object Vm { get; }
        public Fixture(Type type, string? key, string kind)
        {
            _type = type;
            Transport.Kind = kind;
            var settings = new AppSettings();
            settings.MoviePilot.Enabled = true;
            settings.MoviePilot.Url = "http://192.0.2.10:3001";
            settings.MoviePilot.Username = "anonymous-fixture";
            settings.MoviePilot.ProtectedPassword = "not-a-secret-fixture";
            _client = new MoviePilotClient(Transport);
            _service = new MoviePilotService(_client, new MoviePilotCredentials(new NoSecrets()), settings);
            var identity = typeof(MoviePilotService).GetMethod("CaptureIdentity", Members)!.Invoke(_service, null)!;
            var cache = typeof(MoviePilotService).GetNestedType("CachedSession", BindingFlags.NonPublic)!;
            var session = Activator.CreateInstance(cache, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null,
                [identity, new MoviePilotSession(new Uri("http://192.0.2.10:3001/"), "anonymous-token", "anonymous-fixture", true)], null);
            typeof(MoviePilotService).GetField("_session", Members)!.SetValue(_service, session);
            typeof(MoviePilotService).GetField("_availableIdentity", Members)!.SetValue(_service, identity);
            Vm = Activator.CreateInstance(type)!;
            if (key is not null) _type.GetMethod("UsePageCategory", Members)?.Invoke(Vm, [key]); // Old code lacks the page-only rule.
            _type.GetMethod("Attach", Members)!.Invoke(Vm, [_service, null]);
        }
        public void SetCategory(string key) => _type.GetMethod("UsePageCategory", Members)!.Invoke(Vm, [key]);
        public object Get(string property) => _type.GetProperty(property, Members)!.GetValue(Vm)!;
        public Task StartRead() => (Task)_type.GetMethod("ReloadAsync", Members)!.Invoke(Vm, null)!;
        public void Read() => StartRead().WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
        public void Dispose()
        {
            _type.GetMethod("Cancel", Members)!.Invoke(Vm, null);
            ((IDisposable)Vm).Dispose();
            _service.Dispose(); _client.Dispose(); Transport.Dispose();
        }
        private sealed class NoSecrets : ISecretProtector
        {
            public string Protect(string text) => throw new AssertionException("夹具不得保护凭据");
            public string Unprotect(string text) => throw new AssertionException("夹具不得解开凭据或登录");
        }
    }

    private sealed class RejectAttachSecrets : ISecretProtector
    {
        public string Protect(string text) => throw new AssertionException("无效配置 Attach 不得保护凭据");
        public string Unprotect(string text) => throw new AssertionException("无效配置 Attach 不得解开凭据");
    }

    private sealed class SubscriptionTransport : HttpMessageHandler
    {
        public string Kind { get; set; } = "series";
        public bool Fail { get; set; }
        public bool Hold { get; set; }
        public int ListReads { get; private set; }
        public int Writes { get; private set; }
        private readonly TaskCompletionSource _pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            // 分类墙新增的排序和批次均为匿名只读；不能把 GET 误计成写入，也不放开未知请求。
            var path = request.RequestUri?.AbsolutePath;
            if (request.Method == HttpMethod.Get && path is "/api/v1/user/config/SubscribeMovieOrder"
                or "/api/v1/user/config/SubscribeTvOrder" or "/api/v1/subscribe/execution/batches")
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(path.Contains("/user/config/", StringComparison.Ordinal)
                    ? "{\"value\":null}" : "[]", Encoding.UTF8, "application/json")
                };
            if (request.Method != HttpMethod.Get || request.RequestUri?.AbsolutePath != "/api/v1/subscribe/")
            {
                Writes++;
                throw new AssertionException("订阅夹具仅允许匿名列表读取，不登录／写入／取图");
            }
            ListReads++;
            if (Hold) await _pending.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            var body = Fail ? "{\"success\":false,\"message\":\"anonymous fixture error\"}" : JsonSerializer.Serialize(
                (Kind == "empty" ? [] : Kind == "both" ? new[] { "movie", "series" } : new[] { Kind }).Select((kind, index) => new
                { id = index + 1, name = "Fixture", type = kind == "series" ? "电视剧" : "电影", media_source = "themoviedb", media_id = "42", state = "N" }));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
        public void Release() => _pending.TrySetResult();
    }
}
