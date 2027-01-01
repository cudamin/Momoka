using System.Xml.Linq;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>
/// 主页版式的源码契约（2026-12-02 按用户要求去掉轮播外侧光晕）：轮播是一块四边留白的圆角大图，货架牌子底下
/// 不再画那条通栏线。
/// <para>
/// 这几件都是「改回旧样子也不报错」的事 —— 边距少写一格、牌子上的 ShowRule 掉了、间距又回 12，屏上只是
/// 「和昨天不太一样」。真正的观感仍由实屏截图核对，这一组只钉住那几个数。
/// </para>
/// </summary>
internal static class HomeChromeTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    public static void Register()
    {
        Test("主页轮播：播放使用媒体操作圆角，保留强调样式和点击入口", () =>
        {
            var root = Path.Combine(Root(), "src", "Momoka.Shell");
            var banner = XDocument.Load(Path.Combine(root, "Views", "HomeBanner.xaml"));
            var button = Named(banner, "PlayButton");
            Assert.Equal("{StaticResource EgBannerPlayStyle}", button.Attribute("Style")?.Value);
            Assert.Equal("OnPlayClicked", button.Attribute("Click")?.Value);
            var style = banner.Descendants().Single(element => element.Attribute(Xaml + "Key")?.Value == "EgBannerPlayStyle");
            Assert.Equal("{StaticResource AccentButtonStyle}", style.Attribute("BasedOn")?.Value);
            Assert.Equal("{StaticResource EgMediaActionCornerRadius}", style.Elements()
                .Single(setter => setter.Attribute("Property")?.Value == "CornerRadius").Attribute("Value")?.Value);
        });

        Test("主页轮播：固定商店圆角留白，外侧没有光晕", () =>
        {
            var page = HomePage();
            var zone = Named(page, "BannerZone");
            Assert.Equal("35,20,35,0", zone.Attribute("Margin")?.Value,
                "商店轮播应从左右各 35、上方 20 的初始留白开始布局");

            // 圆角剪裁层只负责裁孩子，不再铺底：2026-11-13 用户令「删除轮播图外面那一圈卡片」。
            var card = Named(page, "BannerCard");
            Assert.Equal("Border", card.Name.LocalName);
            Assert.Equal("{StaticResource EgCardCornerRadius}", card.Attribute("CornerRadius")?.Value);
            Assert.Equal("Transparent", card.Attribute("Background")?.Value,
                "轮播又铺了一层卡片底");
            Assert.True(card.Descendants().Any(element => element.Name.LocalName == "HomeBanner"),
                "轮播带子没有落在圆角剪裁层里，圆角裁不到它");

            // 2026-12-02 用户令移除外侧光晕，替代原来的光晕显示与取色契约。
            Assert.False(page.Descendants().Any(element =>
                    element.Attribute(Xaml + "Name")?.Value is "BannerGlow" or "BannerGlowBrush"),
                "轮播外侧又出现了光晕层");
            Assert.False(page.Descendants().Any(element => element.Name.LocalName == "RadialGradientBrush"),
                "轮播外侧又出现了径向光晕");
            var source = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Views", "HomePage.Carousel.cs"));
            Assert.DoesNotContain("PaintBannerGlow", source);
            var bannerSource = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Views", "HomeBanner.xaml.cs"));
            Assert.DoesNotContain("AmbientChanged", bannerSource);

            // 2026-12-21 沉浸模式退役：通栏轮播分支（171a1e6 恢复的紧贴标题栏与标题浅墨）一并移除，
            // 主页轮播固定走商店圆角留白与主题墨色。
            Assert.DoesNotContain("BannerImmersive", source);
            Assert.DoesNotContain("RefreshHomeHeader", source);
            Assert.DoesNotContain("-ChromeHeight", source);
            Assert.DoesNotContain("TitleStrip.OnScrim", source);
            Assert.Contains("TitleStrip.Plain", source);
            var pageSource = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Views", "HomePage.xaml.cs"));
            Assert.Contains("ShellPrefs.AppearanceChanged += OnAppearanceChanged", pageSource);
            Assert.Contains("ShellPrefs.AppearanceChanged -= OnAppearanceChanged", pageSource);
        });

        Test("主页货架牌子：不画标题底下那条通栏线，标题到卡片收到 8", () =>
        {
            var page = HomePage();
            var head = page.Descendants().Single(element => element.Name.LocalName == "ShelfHead");
            Assert.Equal("False", head.Attribute("ShowRule")?.Value,
                "主页货架又画了标题底下那条线");

            var stack = head.Parent!;
            Assert.Equal("StackPanel", stack.Name.LocalName);
            Assert.Equal("{StaticResource EgSpaceS}", stack.Attribute("Spacing")?.Value,
                "标题到卡片的间距不是 EgSpaceS(8)");

            // 详情页与设置页用的是同一块牌子，那条线在那边照留 —— 所以它必须是属性而不是删掉。
            var shelfHead = File.ReadAllText(Path.Combine(Root(),
                "src", "Momoka.Shell", "Views", "ShelfHead.xaml.cs"));
            Assert.Contains("ShowRuleProperty", shelfHead, "ShelfHead 没有 ShowRule 属性");
            Assert.Contains("new PropertyMetadata(true, OnShowRuleChanged)", shelfHead,
                "ShowRule 的默认值不是 true：详情页与设置页会跟着丢线");
        });

        Test("主页拖动封面翻页：开关接到每一排（含订阅两排）并当场生效", () =>
        {
            var page = HomePage();
            var shelf = page.Descendants().Single(element => element.Name.LocalName == "ShelfStrip");
            Assert.Equal("{x:Bind DragPaging, Mode=OneWay}", shelf.Attribute("DragPaging")?.Value,
                "主页普通货架没有把拖拽翻页开关交给 ShelfStrip");

            var subscriptions = XDocument.Load(Path.Combine(Root(),
                "src", "Momoka.Shell", "Views", "MoviePilotSubscriptionsView.xaml"));
            var row = page.Descendants().Single(element => element.Name.LocalName == "MoviePilotSubscriptionsView");
            Assert.Equal("{x:Bind}", row.Attribute("Row")?.Value);
            var strip = subscriptions.Descendants().Single(element => element.Name.LocalName == "ShelfStrip");
            Assert.Equal("{x:Bind Row.DragPaging, Mode=OneWay}", strip.Attribute("DragPaging")?.Value,
                "订阅两排没有跟随主页的拖拽翻页开关");
            Assert.Equal("{x:Bind Row.Cards, Mode=OneWay}", strip.Attribute("ItemsSource")?.Value);
            Assert.Equal("{x:Bind Row.Title, Mode=OneWay}", subscriptions.Descendants()
                .Single(element => element.Name.LocalName == "ShelfHead").Attribute("Title")?.Value);
            Assert.False(subscriptions.Descendants().Any(element => element.Name.LocalName == "Button"),
                "主页订阅排不应提供独立刷新按钮");

            var model = File.ReadAllText(Path.Combine(Root(),
                "src", "Momoka.Shell", "ViewModels", "HomeViewModel.cs"));
            Assert.Contains("DragPaging = _settings?.Settings.Ui.HomeDragPaging == true", model,
                "新造的货架没有按设置取拖拽翻页");
            Assert.Contains("internal void ApplyDragPaging(UiSettings ui)", model,
                "设置拨动后没有现成的排可改");

            var pageSource = File.ReadAllText(Path.Combine(Root(),
                "src", "Momoka.Shell", "Views", "HomePage.xaml.cs"));
            Assert.Contains("ShellPrefs.HomeDragPagingChanged += OnHomeDragPagingChanged;", pageSource);
            Assert.Contains("ShellPrefs.HomeDragPagingChanged -= OnHomeDragPagingChanged;", pageSource);
            Assert.Contains("ViewModel.ApplyDragPaging(ui);", pageSource);
            Assert.Contains("Subscriptions.ApplyDragPaging(ui.HomeDragPaging);", pageSource);

            var settings = TestHarness.ViewModelSource(Root(), "SettingsViewModel.cs");
            Assert.Contains("Toggle(\"拖动封面翻页\"", settings, "设置里没有这一项开关");
            Assert.Contains("ui.HomeDragPaging = value;", settings);
            Assert.Contains("ShellPrefs.ApplyHomeDragPaging(ui);", settings,
                "拖拽翻页开关搭了整页重载那条线");
        });
    }

    private static XDocument HomePage() =>
        XDocument.Load(Path.Combine(Root(), "src", "Momoka.Shell", "Views", "HomePage.xaml"));

    private static XElement Named(XDocument document, string name) =>
        document.Descendants().Single(element => element.Attribute(Xaml + "Name")?.Value == name);

    private static string Root()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) return directory.FullName;
        throw new InvalidOperationException("本树源码缺失");
    }
}
