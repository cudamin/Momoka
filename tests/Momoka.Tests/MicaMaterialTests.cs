using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>
/// 主窗口材质（2026-11-12 用户令「改为Mica」）的源码契约：窗口画布是压在 Mica 上的一层半透明窗口色，
/// 全树只在 <c>ShellPage.ContentHost</c> 画一次；各页面的根背景必须留空，否则同一浓度叠两道，Mica 就白开了。
/// <para>
/// 屏上的观感由实屏截图核对，这一组只钉住「哪一层在哪儿画、画多浓、换主题之后还记不记得这个浓度」——
/// 三件都是编译器看不见、跑起来也不报错的事。
/// </para>
/// </summary>
internal static class MicaMaterialTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    public static void Register()
    {
        Test("详情自定义材料探针：商店卡面单一来源、系统回退与错误背景恢复", () =>
        {
            var probe = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "ShellNavigationProbe.DetailCustomization.cs"));
            Assert.Contains("var store = Get<Border>(page, \"StoreCardMaterialSource\").Background;", probe);
            Assert.Contains("ReferenceEquals(panel.Background, store)", probe);
            Assert.Contains("var original = info.Background;", probe);
            Assert.Contains("finally { info.Background = original; }", probe);
            Assert.Contains("RequireDetailPanelMaterials(page, stage + \"错误背景反例\")", probe);
            Assert.Contains("RequireDetailPanelMaterials(page, stage + \"反例恢复\")", probe);
            // 2026-12-21 沉浸模式退役：私有面板/信息卡两支画刷与 Showcase 分流判据一并移除。
            Assert.DoesNotContain("_panelFill", probe);
            Assert.DoesNotContain("_infoCardFill", probe);
            Assert.DoesNotContain("ViewModel.Showcase", probe);
            Assert.False(probe.Contains("Require(panel.Background is AcrylicBrush", StringComparison.Ordinal));
            Assert.False(probe.Contains("((AcrylicBrush)originalMaterial)", StringComparison.Ordinal));
        });
        Test("卡片主题角色：别名与运行涂色登记一致，媒体副行保留压图层级", () =>
        {
            var host = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Theme", "ThemeHost.cs"));
            var palette = Palette();
            foreach (var dictionary in new[] { "Dark", "Light" })
            {
                var entries = Dictionaries(palette)[dictionary];
                foreach (var key in new[] { "EgCardCaptionForegroundBrush", "EgCardCaptionSecondaryBrush" })
                {
                    Assert.Equal("EgTextBrush", Entry(entries, key).Attribute("ResourceKey")?.Value);
                    Assert.Contains("(\"" + key + "\", theme => theme.Colors.Text)", host);
                }
                Assert.Equal("EgOnScrimBrush", Entry(entries, "EgMediaCaptionForegroundBrush").Attribute("ResourceKey")?.Value);
                Assert.Equal("EgOnScrimDimBrush", Entry(entries, "EgMediaCaptionSecondaryBrush").Attribute("ResourceKey")?.Value);
            }
            Assert.Contains("(\"EgMediaCaptionForegroundBrush\", _ => White)", host);
            Assert.Contains("(\"EgMediaCaptionSecondaryBrush\", _ => ThemeColor.Rgb(0xC9, 0xD0, 0xD9))", host);
            var contrast = Dictionaries(palette)["HighContrast"];
            foreach (var key in new[] { "EgCardCaptionForegroundBrush", "EgCardCaptionSecondaryBrush", "EgMediaCaptionForegroundBrush", "EgMediaCaptionSecondaryBrush" })
                Assert.Equal("{ThemeResource SystemColorWindowTextColor}", Entry(contrast, key).Attribute("Color")?.Value);
        });

        Test("窗口画布：Mica 上那一层是半透明窗口色，弹窗表面仍不透明", () =>
        {
            var palette = Palette();
            foreach (var key in new[] { "Dark", "Light" })
            {
                var dictionary = Dictionaries(palette)[key];
                var canvas = Entry(dictionary, "EgCanvasBrush");
                var window = Entry(dictionary, "EgWindowColor");
                var color = canvas.Attribute("Color")?.Value ?? string.Empty;

                Assert.Equal(0x99, Alpha(color), $"{key}：EgCanvasBrush 的浓度变了（{color}）");
                Assert.Equal(LastSix(window.Value), LastSix(color),
                    $"{key}：画布不是窗口色，壁纸透上来会带一层别的色相");

                // 先核对资源指向，再查实际颜色。首帧和 ThemeHost 重绘都要求浮层完全不透明。
                Assert.Equal("{StaticResource EgWindowColor}", Entry(dictionary, "LayerFillColorDefaultBrush").Attribute("Color")?.Value);
                Assert.Equal(0xFF, Alpha(window.Value),
                    $"{key}：浮层表面被做成了半透明，弹窗会跟着变成玻璃");
            }

            var host = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Theme", "ThemeHost.cs"));
            Assert.Contains("(\"LayerFillColorDefaultBrush\", theme => theme.Colors.Window)", host);
            var contrast = Dictionaries(palette)["HighContrast"];
            Assert.NotNull(Entry(contrast, "EgCanvasBrush"), "高对比度字典里没有画布角色，会一直停在别的字典的字面值上");
        });

        Test("窗口画布：外壳与登录页各画一次，页面根背景都是透明的", () =>
        {
            var shell = XDocument.Load(Path.Combine(Root(), "src", "Momoka.Shell", "Views", "ShellPage.xaml"));
            Assert.Equal("{ThemeResource EgCanvasBrush}", Named(shell, "ContentHost").Attribute("Background")?.Value,
                "外壳那块画布不是 EgCanvasBrush");
            // 2026-11-12 晚用户令「侧边栏和标题栏采用云母 Alt」时这里清成了 Transparent；2026-11-14 用户
            // 指出「侧边栏与内容区之间对比度不够高」并要求侧栏加深一层面色，于是栏这一列改铺 EgSidebarBrush
            // （85% 窗口色，比内容画布更实一档，Mica Alt 仍透 15%）。透明度与配对见下面那条检查。
            Assert.Equal("{ThemeResource EgSidebarBrush}", Named(shell, "SidebarHost").Attribute("Background")?.Value,
                "侧边栏那层底不是 EgSidebarBrush");
            // 画布必须让开标题栏那一整条：它原本靠内边距让位，而内边距只推孩子、画布仍铺满整条 —— 那一档
            // 标题栏永远是画布色，TitleBarBackground 那层与栏同色的底就露不出来。2026-11-12 晚改成外边距，
            // 2026-11-13 标题栏 40→48。
            Assert.Equal("0,48,0,0", Named(shell, "ContentHost").Attribute("Margin")?.Value,
                "画布又盖住了标题栏那一层底色");

            // 页面自己再画一层，屏上就是两道 60% 叠成 84% —— 顶上一条比正文暗两档。
            var offenders = new List<string>();
            foreach (var file in Directory.EnumerateFiles(Path.Combine(Root(), "src", "Momoka.Shell", "Views"), "*.xaml"))
            {
                var root = XDocument.Load(file).Root!;
                if (root.Name.LocalName != "Page") continue;

                var background = root.Attribute("Background")?.Value;
                if (background is null || background == "Transparent") continue;

                offenders.Add($"{Path.GetFileName(file)}={background}");
            }

            Assert.True(offenders.Count == 0, $"这些页面的根背景又铺了一层：{string.Join("、", offenders)}");

            // 登录页挂在 <see cref="Grid"/> 上，不在 Page 那一条里。它露面时外壳把 ContentHost 整块收起，整窗就没有
            // 画布了，所以由它自己在光幕和表单下面铺同一支（2026-12-01：不铺时说明文字直接压在壁纸染过的 Mica 上，
            // 浅色只有 4.05:1）。根本身仍透明，整页只这一层，Mica 照样透上来四成。
            var signIn = XDocument.Load(Path.Combine(Root(), "src", "Momoka.Shell", "Views", "SignInPage.xaml"));
            var signInRoot = Named(signIn, "SignInRoot");
            Assert.Equal("Transparent", signInRoot.Attribute("Background")?.Value, "登录页根上又铺了一层底");
            var views = Path.Combine(Root(), "src", "Momoka.Shell", "Views");
            var startup = XDocument.Load(Path.Combine(views, "StartupIconView.xaml"));
            foreach (var page in new[] { signIn, startup })
            {
                var backdrop = page.Descendants().Single(element => element.Name.LocalName == "WelcomeBackdrop");
                Assert.True(backdrop.Parent!.Elements().First() == backdrop, "光幕应在表单或图标下面");
                Assert.Equal("Transparent", backdrop.Parent.Attribute("Background")?.Value);
                Assert.False(page.Descendants().Attributes().Any(a => a.Value.Contains("EgCanvasBrush", StringComparison.Ordinal)),
                    "共享背景之外又铺了一层画布");
            }
            Assert.True(Named(signIn, "WelcomeBackground").ElementsAfterSelf().Contains(Named(signIn, "SignInLayout")));
            var welcome = XDocument.Load(Path.Combine(views, "WelcomeBackdrop.xaml"));
            var signInCanvas = Named(welcome, "SignInCanvas");
            Assert.Equal("{ThemeResource EgCanvasBrush}", signInCanvas.Attribute("Background")?.Value, "登录页的底不是窗口画布");
            Assert.True(signInCanvas.ElementsAfterSelf().Contains(Named(welcome, "WelcomeArt")), "画布必须画在光幕下面");
            Assert.Equal("False", signInCanvas.Attribute("IsHitTestVisible")?.Value, "登录页的画布会接走点击");
            Assert.Equal(1, welcome.Descendants().Count(element => element.Attributes()
                    .Any(attribute => attribute.Value.Contains("EgCanvasBrush", StringComparison.Ordinal))),
                "登录页里铺了不止一层画布");
        });

        Test("窗口画布：岛底材是 Mica Alt，「在前台」由宿主窗口说了算", () =>
        {
            // 2026-11-12 改判据：原来钉的是 HostWindow 里那句 `new MicaBackdrop { Kind = MicaKind.Base }`。
            // 实屏逐像素量出那句话是错的 —— 框架的 MicaBackdrop 拿默认配置，而默认配置的 IsInputActive
            // 跟 XamlRoot 走，岛是子窗口、拿不到激活，于是云母按「不在前台」渲染成实心 #202020，壁纸一点
            // 没采（同一台机器上设置窗口的云母是带蓝的 45,57,70）。现在改由 IslandMicaBackdrop 自己钉这一项。
            // 档位（2026-11-12 晚起是 Alt，用户令「侧边栏和标题栏采用云母 Alt」）与「不许回到框架默认配置」
            // 两件事仍要守着，所以判据搬在新文件上。
            var host = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Windowing", "HostWindow.cs"));
            var hostBackdrop = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Windowing", "HostWindow.Backdrop.cs"));
            Assert.Contains("_backdrop ??= new IslandMicaBackdrop();", hostBackdrop, "主窗口没有挂自己那份云母");
            Assert.DoesNotContain("new MicaBackdrop", host, "又回到框架默认配置了：岛上的云母会渲染成实心灰");

            // 「在前台」这条线要接上：断了云母就退回实心，而屏上不报错，只有像素量得出来。
            Assert.Contains("FocusChanged += OnBackdropFocusChanged;", host, "宿主窗口的激活没有转给云母");
            Assert.Contains("_backdrop?.SetInputActive(active)", hostBackdrop, "激活转给了别的东西");
            Assert.Contains("_backdrop?.ApplyTheme()", host, "换主题时没有重钉云母的深浅");

            var backdrop = File.ReadAllText(
                Path.Combine(Root(), "src", "Momoka.Shell", "Windowing", "IslandMicaBackdrop.cs"));
            Assert.Contains("controller = new MicaController();", backdrop);
            Assert.Contains("controller.Kind = MicaKind.BaseAlt;", backdrop,
                "窗口底材不是 Mica Alt 了：侧边栏与标题栏露出来的就是另一种材质");
            Assert.Contains("configuration.IsInputActive = _inputActive;", backdrop,
                "又把「在前台」交回框架默认值了，岛上报的永远是假");
            Assert.Contains("OnDefaultSystemBackdropConfigurationChanged", backdrop,
                "框架重算配置之后没人钉回来，IsInputActive 会被写回假");
            Assert.Contains("MicaController.IsSupported()", backdrop, "没问本机支不支持就挂控制器");
        });

        Test("窗口画布：换主题时重画这一层仍带着浓度", () =>
        {
            var palette = Palette();
            var dark = Dictionaries(palette)["Dark"];
            var source = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Theme", "ThemeHost.cs"));

            // 首帧的字面值和换主题时算出来的数必须是同一个 —— 两处漂开，切一次主题 Mica 就没了。
            Assert.Equal(Alpha(Entry(dark, "EgCanvasBrush").Attribute("Color")?.Value ?? string.Empty), Constant(source, "CanvasAlpha"));
            Assert.Equal(Alpha(Entry(dark, "LayerFillColorAltBrush").Attribute("Color")?.Value ?? string.Empty), Constant(source, "SidebarLayerAlpha"));

            Assert.Contains("(\"EgCanvasBrush\", theme => theme.Colors.Window.WithAlpha(CanvasAlpha))", source,
                "ThemeHost 没有把画布按窗口角色加重画");
        });

        Test("侧栏面色：比内容画布更实一档的面色，换主题仍带同一个浓度", () =>
        {
            // 2026-11-14 用户令「侧边栏与内容区之间对比度不够高」→「侧栏加深一层面色」：栏这一列铺一层
            // 85% 的面色，内容区是 60% 的窗口色 —— 两者底色不同、浓度也不同，栏右沿因此分得开。
            var palette = Palette();
            var dark = Dictionaries(palette)["Dark"];
            var light = Dictionaries(palette)["Light"];
            foreach (var (name, dictionary) in new[] { ("Dark", dark), ("Light", light) })
            {
                var sidebar = Entry(dictionary, "EgSidebarBrush");
                var surface = Entry(dictionary, "EgSurfaceColor");
                var color = sidebar.Attribute("Color")?.Value ?? string.Empty;

                Assert.Equal(0xD9, Alpha(color), $"{name}：EgSidebarBrush 的浓度变了（{color}）");
                Assert.Equal(LastSix(surface.Value), LastSix(color), $"{name}：侧栏底面不是主题的面色");
                Assert.True(Alpha(color) > 0x80 && Alpha(color) < 0xFF,
                    $"{name}：侧栏底面不是半透明的一层面色（{color}）");
            }

            Assert.NotNull(Entry(Dictionaries(palette)["HighContrast"], "EgSidebarBrush"),
                "高对比度字典里没有侧栏面色");

            var source = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Theme", "ThemeHost.cs"));
            Assert.Equal(Alpha(Entry(dark, "EgSidebarBrush").Attribute("Color")?.Value ?? string.Empty),
                Constant(source, "SidebarSurfaceAlpha"), "首帧字面值与 ThemeHost 的浓度漂开了");
            Assert.Contains("(\"EgSidebarBrush\", theme => theme.Colors.Surface.WithAlpha(SidebarSurfaceAlpha))", source,
                "ThemeHost 没有把侧栏面色按主题面色重画");
        });

        Test("设置页材质：整窗一块 Mica ＋ 一层画布，标题栏与分类栏都不另铺底", () =>
        {
            var window = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Views", "SettingsWindow.cs"));

            // 窗口级那一层：普通窗口用 Base，和主窗口同一个档位。
            Assert.Contains("new MicaBackdrop { Kind = MicaKind.Base }", window, "设置窗口没有挂 Mica（Base）");
            // 设置窗口正常态不再叠加共享画布；回退路必须落回不透明，否则没材质时整窗是透明的。
            Assert.Contains("private const byte CanvasAlpha = 0x00", window, "设置窗口正常态仍叠加了共享画布");
            Assert.Contains("_canvas.Color = SelectCanvasColor(systemAppearance, WindowColor(theme), _mica)", window,
                "换主题时画布没有按系统状态重新算");
            Assert.Contains("created.InvalidateSystemAppearance();", window,
                "材质赋值后仍绕过外观缓存失效，失败重画后相同系统状态无法恢复");
            Assert.DoesNotContain("TryGetValue(\"EgWindowBrush\"", window,
                "又回去按资源键取窗口色了：EgWindowBrush 在 ThemeDictionaries 里，代码查找取不到");

            // 整窗只有一块底（2026-11-12 用户令「不是，你为什么一定要给标题和侧边栏加卡片」）：标题栏与
            // 三颗按钮的四种底色全透明，底下就是根 Grid 那支画布，窗口从上沿到下沿不断开。
            Assert.Contains("titleBar.BackgroundColor = Colors.Transparent", window, "标题栏又铺了自己的一块底");
            Assert.Contains("titleBar.ButtonInactiveBackgroundColor = Colors.Transparent", window,
                "失焦时按钮底下会露出第二块默认底");
            Assert.DoesNotContain("SystemBackdropElement", window, "设置窗口里又挂了局部材质");

            // 页面里不许再出现分类栏那块自己的底：那是第二块「卡片」，窗口就分成两截了。
            var page = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Views", "SettingsPage.xaml"));
            Assert.DoesNotContain("SystemBackdropElement", page, "设置页里又挂了局部材质");
            Assert.DoesNotContain("SettingsNavigationLayer", page, "分类栏又铺了一块自己的底");
        });

        Test("网页控制台底材：在屏时整窗实色，离开与收窗都恢复云母", () =>
        {
            // 2026-12-03 用户令「网页控制台页面关闭云母效果」：网页那一半是整块网页画布，底材再透出壁纸色
            // 就与左栏分成两截。挂起只改这一页的档位，不动「透明效果」这个偏好。
            var window = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Views", "SettingsWindow.cs"));
            Assert.Contains("_micaSuspended || !_micaSupported || !ThemeHost.TransparencyEnabled", window,
                "网页控制台在屏上时仍会挂 Mica");
            Assert.Contains("private bool _micaSuspended;", window);
            Assert.Contains("private void SetMicaSuspended(bool suspended)", window);
            Assert.Contains("page.ImmersiveHostChanged = SetMicaSuspended;", window, "设置窗口没有接住这一页的底材要求");
            Assert.Contains("SetMicaSuspended(page.CurrentPage is DashboardPage);", window,
                "从主窗口直接打开控制台时没有补报，第一趟会带着 Mica 露面");
            // 挂起只走底材，不改偏好：设置文档里那一格是用户的，不是这一页的。
            Assert.DoesNotContain("_micaSuspended = ThemeHost", window);

            var page = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Views", "SettingsPage.xaml.cs"));
            Assert.Contains("internal Action<bool>? ImmersiveHostChanged { get; set; }", page);
            Assert.Contains("ImmersiveHostChanged?.Invoke(page == typeof(DashboardPage));", page,
                "换了托管页却没有报给窗口：别的分类会跟着一起变成实色");
            Assert.Contains("ImmersiveHostChanged?.Invoke(false);", page,
                "回到卡片分类或收起窗口时没有恢复云母");
        });

        Test("商店模式底材：详情页与订阅详情页不再挂页面级材质", () =>
        {
            // 2026-11-12 用户令「把媒体详情页的商店模式也改成跟主页一样的」：这两页的底从此就是外壳那块画布
            // （Mica Base ＋ 60% 窗口色，只在 ShellPage.ContentHost 画一次）。从前它们各自铺一块 Mica Alt 把
            // 画布盖掉，同一格设置在主页与详情页是两种底 —— 屏上不报错，只有截图与探针读得出来。
            foreach (var (file, label, appearance) in new[]
            {
                ("DetailPage.xaml", "媒体详情页", "DetailPage.Surfaces.cs"),
                ("MoviePilotSubscriptionPage.xaml", "MP 订阅详情页", "MoviePilotSubscriptionPage.Appearance.cs"),
            })
            {
                var document = XDocument.Load(Path.Combine(Root(), "src", "Momoka.Shell", "Views", file));
                // Page.Content 那一层就是页面底；卡面自己的 SystemBackdropElement 在更深的子树里，不算。
                var surface = document.Root!.Elements().FirstOrDefault(element => element.Name.LocalName == "Grid")
                    ?? throw new InvalidOperationException($"{label} 的根不是 Grid");
                var backdrop = surface.Elements().FirstOrDefault(element => element.Name.LocalName == "SystemBackdropElement");
                Assert.True(backdrop is null,
                    $"{label} 又给页面挂了局部材质：{backdrop?.Attribute(Xaml + "Name")?.Value}");

                var source = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Views", appearance));
                Assert.DoesNotContain("DetailMica.Apply(PlainBackdrop", source, $"{label} 的简洁档又去挂页面级材质了");
            }
        });

        Test("网页控制台画布：设置窗口摘掉云母后不再透底", () =>
        {
            // 2026-12-03 用户两次指出「颜色怎么还是不一样」：设置窗口为网页控制台摘掉 Mica 之后，底材只剩
            // 一层实色，而这一页仍按「Mica 可用」把网页画布设成 transparent —— 透出来的不是窗口色，是
            // WinUI 给 WebView2 垫的中性灰（#202020），卡片再叠 5% 白就成了 #2B2B2B，右半边与左栏分成两截。
            // 屏上不报错，只有取色才看得见。这一条钉住：画布永远实色窗口色，网页底色也钉成窗口色。
            var page = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Views", "DashboardPage.xaml.cs"));
            Assert.Contains("TransparentCanvas: false", page, "网页控制台不该再要透明画布");
            Assert.DoesNotContain("TransparentCanvas: true", page);
            Assert.DoesNotContain("Colors.Transparent", page, "网页底色不能留成透明，那会露出控件默认底");
            Assert.Contains("Web.DefaultBackgroundColor = ThemeHost.ToColor(colors.Window)", page);
            Assert.Contains("Web.DefaultBackgroundColor = canvas", page);
            Assert.Contains("if (_immersive) WebFrame.Background = new SolidColorBrush(canvas)", page);
        });

        Test("商店详情内容卡：共享窗口底材，内容层色与高对比度使用系统角色", () =>
        {
            var page = XDocument.Load(Path.Combine(Root(), "src", "Momoka.Shell", "Views", "DetailPage.xaml"));
            Assert.False(page.Descendants().Any(element => element.Name.LocalName == "SystemBackdropElement"),
                "顶部内容卡又创建了独立系统材质，没有共享窗口基底");
            Assert.Equal("{ThemeResource EgCardFillBrush}", Named(page, "StoreCardMaterialSource").Attribute("Background")?.Value);
            foreach (var name in new[] { "HeroCardTop", "HeroCardBottom", "CardTailGap", "HeroContentLayerSource", "MicaLayerSource" })
                Assert.False(page.Descendants().Any(item => item.Attributes().Any(attr => attr.Name.LocalName == "Name" && attr.Value == name)), name);
            foreach (var name in new[] { "HeroBand", "HeroLayout", "HeroContent", "BodyRegion" })
                Assert.Null(Named(page, name).Attribute("Background"));
            foreach (var name in new[] { "HeroBand", "HeroLayout" })
                Assert.Equal("{x:Bind ViewModel.HeroHeight, Mode=OneWay}", Named(page, name).Attribute("Height")?.Value);
            var plain = Named(page, "PlainHeroSurface");
            Assert.Equal("0", plain.Attribute("Opacity")?.Value);
            Assert.Equal("{x:Bind ViewModel.ScrimVisibility, Mode=OneWay}", plain.Attribute("Visibility")?.Value);
            Assert.Equal("190", plain.Elements().Single().Attribute("Height")?.Value);
            Assert.Equal("Transparent", plain.Elements().Single().Attribute("Background")?.Value);

            var dictionaries = Dictionaries(Palette());
            foreach (var key in new[] { "Dark", "Light" })
            {
                var brush = Entry(dictionaries[key], "EgDetailContentLayerBrush");
                Assert.Equal("SolidColorBrush", brush.Name.LocalName);
                Assert.Equal("{ThemeResource LayerFillColorDefault}", brush.Attribute("Color")?.Value,
                    "内容卡必须使用系统内容层角色，而非命令层或项目亚克力卡面");
            }
            Assert.Equal("{ThemeResource SystemColorWindowColor}",
                Entry(dictionaries["HighContrast"], "EgDetailContentLayerBrush").Attribute("Color")?.Value,
                "高对比度不能使用系统层色的占位 Color，必须使用系统窗口色");
        });

        Test("媒体详情：保留徽标、艺术图和底部横幅的直角", () =>
        {
            var page = XDocument.Load(Path.Combine(Root(), "src", "Momoka.Shell", "Views", "DetailPage.xaml"));
            var storeArt = Named(page, "StoreArt");
            var presentation = storeArt.Name.Namespace;
            Assert.Equal("{StaticResource EgBleedCornerRadius}", storeArt.Attribute("CornerRadius")?.Value);
            Assert.Equal("{x:Bind ViewModel.CornerImage, Mode=OneWay}",
                storeArt.Descendants(presentation + "ImageBrush").Single().Attribute("ImageSource")?.Value);

            Assert.Equal("Uniform", storeArt.Descendants(presentation + "ImageBrush").Single().Attribute("Stretch")?.Value);
            Assert.Equal("False", storeArt.Attribute("IsHitTestVisible")?.Value);
            Assert.Equal("{x:Bind ViewModel.StoreCornerArtVisibility, Mode=OneWay}", storeArt.Attribute("Visibility")?.Value);
            foreach (var name in new[] { "TitlePlate", "FooterBanner" })
            {
                var image = Named(page, name);
                Assert.Equal(presentation + "Image", image.Name);
                Assert.True(image.Attribute("Clip") is null && image.Element(presentation + "Image.Clip") is null,
                    $"{name} 应保留原图形状");
            }
        });

        // 2026-12-01 登录页改为沉浸光幕：光是压在 Mica 画布上的一层装饰，屏上的观感由 signin 探针截图核对，
        // 这里钉住编译器看不见的几件事 —— 它不挡点击、不进读屏树、高对比度下让开、颜色只由代码按主题上墨。
        Test("登录页光幕：不挡输入不进读屏树，高对比度归零，颜色只由代码按主题上墨", () =>
        {
            var path = Path.Combine(Root(), "src", "Momoka.Shell", "Views", "WelcomeBackdrop.xaml");
            var code = File.ReadAllText(path + ".cs");
            AssertSignInGlow(XDocument.Load(path), code);

            var lit = XDocument.Load(path);
            lit.Descendants().Single(element => element.Name.LocalName == "Double"
                    && element.Parent?.Attribute(Xaml + "Key")?.Value == "HighContrast"
                    && element.Attribute(Xaml + "Key")?.Value == "SignInGlowOpacity")
                .Value = "1";
            Assert.Throws<AssertionException>(() => AssertSignInGlow(lit, code));

            var painted = XDocument.Load(path);
            painted.Descendants().First(element => element.Name.LocalName == "GradientStop")
                .SetAttributeValue("Color", "{ThemeResource EgAccentColor}");
            Assert.Throws<AssertionException>(() => AssertSignInGlow(painted, code));

            Assert.Throws<AssertionException>(() => AssertSignInGlow(XDocument.Load(path),
                code.Replace("ThemeHost.Changed += OnThemeChanged;", string.Empty, StringComparison.Ordinal)));

            // 原地改停点颜色编得过、画刷属性也全对，屏上却一直是第一次上墨的那套颜色（探针实屏取样抓到的那一回）。
            Assert.Throws<AssertionException>(() => AssertSignInGlow(XDocument.Load(path), code.Replace(
                "brush.GradientStops[index] = new GradientStop { Offset = brush.GradientStops[index].Offset, Color = color };",
                "brush.GradientStops[index].Color = color;", StringComparison.Ordinal)));
        });
    }

    private static void AssertSignInGlow(XDocument page, string code)
    {
        var art = Named(page, "WelcomeArt");
        Assert.Equal("False", art.Attribute("IsHitTestVisible")?.Value, "光幕会挡住表单的点击");
        Assert.Equal("Raw", art.Attribute("AutomationProperties.AccessibilityView")?.Value, "光幕进了读屏树");
        Assert.Equal("{ThemeResource SignInGlowOpacity}", art.Attribute("Opacity")?.Value, "光幕浓度没有接本页主题字典");
        Assert.Equal("False", page.Root!.Attribute("IsHitTestVisible")?.Value, "共享背景会接走点击");
        Assert.Equal("Raw", page.Root.Attribute("AutomationProperties.AccessibilityView")?.Value, "共享背景进入读屏树");

        var opacity = page.Descendants()
            .Where(element => element.Name.LocalName == "Double" && element.Attribute(Xaml + "Key")?.Value == "SignInGlowOpacity")
            .ToDictionary(element => element.Parent!.Attribute(Xaml + "Key")!.Value, element => element.Value);
        Assert.Equal(3, opacity.Count, "三本主题字典都要写明光幕浓度");
        Assert.Equal("1", opacity["Dark"]);
        Assert.Equal("1", opacity["Light"]);
        Assert.Equal("0", opacity["HighContrast"], "高对比度下仍叠着装饰光");

        var stops = art.Descendants().Where(element => element.Name.LocalName == "GradientStop").ToList();
        Assert.True(stops.Count > 0 && stops.All(stop => stop.Attribute("Color")?.Value == "Transparent"),
            "光幕停点在 XAML 里写了颜色：五套深色色板共用一本 Dark 字典，换色板时它不会跟着换");
        Assert.Contains("ThemeHost.Changed += OnThemeChanged;", code, "换主题时光幕不会重画");
        Assert.Contains("ThemeHost.Changed -= OnThemeChanged;", code, "离树后仍挂在静态事件上");
        Assert.Contains("ThemeHost.ToColor(theme.Colors.Accent)", code, "光幕没有取当前主题的强调色");
        // 实测（WinUI 源码未核）：原地改停点 Color 屏上不重画，上墨必须换掉停点。
        Assert.Contains("brush.GradientStops[index] = new GradientStop", code, "光幕上墨没有换掉停点，换主题后屏上不会重画");
        Assert.DoesNotContain(".Color = color;", code, "光幕上墨原地改了停点颜色，换主题后屏上不会重画");
    }

    private static XDocument Palette() =>
        XDocument.Load(Path.Combine(Root(), "src", "Momoka.Shell", "Theme", "Palette.xaml"));

    private static Dictionary<string, XElement> Dictionaries(XDocument palette) =>
        palette.Descendants()
            .Where(element => element.Name.LocalName == "ResourceDictionary" && element.Attribute(Xaml + "Key") is not null)
            .ToDictionary(element => element.Attribute(Xaml + "Key")!.Value, element => element);

    private static XElement Entry(XElement dictionary, string key) =>
        dictionary.Elements().SingleOrDefault(element => element.Attribute(Xaml + "Key")?.Value == key)
        ?? throw new InvalidOperationException($"{dictionary.Attribute(Xaml + "Key")?.Value} 里没有 {key}");

    private static XElement Named(XDocument document, string name) =>
        document.Descendants().Single(element => element.Attribute(Xaml + "Name")?.Value == name);

    private static string LastSix(string? color) =>
        color is { Length: 9 } ? color[3..] : throw new InvalidOperationException($"颜色不是 #AARRGGBB：{color}");

    private static int Alpha(string color) =>
        color is { Length: 9 } && int.TryParse(color.AsSpan(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var alpha)
            ? alpha
            : throw new InvalidOperationException($"颜色不是 #AARRGGBB：{color}");

    private static int Constant(string source, string name)
    {
        var match = Regex.Match(source, $@"const\s+byte\s+{name}\s*=\s*0x([0-9A-Fa-f]{{2}})", RegexOptions.CultureInvariant);
        if (!match.Success) throw new InvalidOperationException($"找不到 {name} 的声明");
        return int.Parse(match.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
    }

    private static string Root()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) return directory.FullName;
        throw new InvalidOperationException("本树源码缺失");
    }
}
