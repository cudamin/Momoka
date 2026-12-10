using Momoka.Emby;
using Momoka.Theming;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>
/// 服务器控制台左栏那张目录：三个分区（Emby Server／设备／高级）、固定条目次序、服务器插件页插在哪一段，
/// 以及地址从网页端路由换成内嵌地址再换回来。全部离线，假传输层只回一条配置页列表。
/// </summary>
internal static class ServerSettingsTests
{
    private static readonly Uri ApiBase = new("http://192.0.2.10:8896/emby/");

    private static EmbyClient Client(StubTransport stub, MediaServerKind kind = MediaServerKind.Emby) =>
        new(new EmbyHttp(stub),
            new EmbyConnection(ApiBase, "token-1", "u1", "docuser", "果服",
                DeviceIdentity.Create("device-1", "3.0.0"))
            {
                ServerKind = kind
            });

    private static EmbyConnection JellyfinConnection => new(new Uri("https://fixture.invalid/emby/"),
        "fixture-token", "fixture-user", "测试用户", "测试 Jellyfin",
        DeviceIdentity.Create("device-1", "1.0.0"))
    {
        ServerKind = MediaServerKind.Jellyfin,
        ServerVersion = "12.2.0",
        ServerId = "fixture-server"
    };

    public static void Register()
    {
        RegisterFixedMenu();
        RegisterPluginPlacement();
        RegisterHiddenPlugins();
        RegisterPluginRoutes();
        RegisterBadPluginPages();
        RegisterAddresses();
        RegisterMatch();
        RegisterRequest();
        RegisterHideDrawerScript();
        RegisterConsoleSurfaces();
    }

    private static string Labels(IEnumerable<ServerSettingsMenuEntry> entries) =>
        string.Join(",", entries.Select(entry => entry.Label));

    /// <summary>从皮肤脚本里切出一条规则的正文；皮肤 CSS 已经 JSON 转义，按规则头到第一个右括号取。</summary>
    private static string Rule(string script, string header)
    {
        var start = script.IndexOf(header, StringComparison.Ordinal);
        Assert.True(start >= 0, "找不到规则：" + header);
        var end = script.IndexOf('}', start);
        Assert.True(end > start, "规则没有收尾：" + header);
        return script[start..end];
    }

    /// <summary>
    /// 同 <see cref="Rule"/>，但取最后一次出现的那条：同一组选择器可能先作为上一条规则的中段被复述
    /// （例如几何那条把 <c>:focus-visible</c> 的选择器也列了一遍），从头找会落到上一条里。
    /// </summary>
    private static string RuleLast(string script, string header)
    {
        var start = script.LastIndexOf(header, StringComparison.Ordinal);
        Assert.True(start >= 0, "找不到规则：" + header);
        var end = script.IndexOf('}', start);
        Assert.True(end > start, "规则没有收尾：" + header);
        return script[start..end];
    }

    /// <summary>变量表里的数字写法，与 <c>SkinVariables</c> 一致。</summary>
    private static string Num(double value) =>
        Math.Round(value, 3).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>不透明色的 CSS 写法，与皮肤变量表一致。</summary>
    private static string Hex(ThemeColor color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    private static ServerSettingsPluginPage Plugin(
        string name, string? displayName = null, string? href = null, string? section = null,
        string? icon = null, bool enabled = true) => new()
        {
            Name = name,
            DisplayName = displayName,
            Href = href,
            MenuSection = section,
            MenuIcon = icon,
            EnableInMainMenu = enabled
        };

    private static void RegisterFixedMenu()
    {
        Test("服务器控制台菜单：三个分区与固定条目照网页端", () =>
        {
            var groups = ServerSettingsMenu.Build();

            Assert.Equal(3, groups.Count);
            Assert.Equal("Emby Server,设备,高级", string.Join(",", groups.Select(group => group.Label)));
            Assert.Equal(
                "控制台,通用,用户,Emby Premiere,媒体库,电视直播,网络,转码,数据库,转换,计划任务,日志",
                Labels(groups[0].Entries),
                "「Emby Server」这一段就是截图里的十二项");
            Assert.Equal("设备,下载,相机上传", Labels(groups[1].Entries));
            Assert.Equal("插件,API 密钥,元数据管理器", Labels(groups[2].Entries));
            Assert.Equal("dashboard", groups[0].Entries[0].Route);
            Assert.Equal("dashboard/settings", groups[0].Entries[1].Route);
            Assert.Equal("conversions?mode=convert", groups[0].Entries[9].Route);
            Assert.False(groups.SelectMany(group => group.Entries).Any(entry => entry.FromPlugin));
        });
    }

    private static void RegisterPluginPlacement()
    {
        Test("服务器控制台菜单：插件页按网页端的三个位置插入", () =>
        {
            var groups = ServerSettingsMenu.Build(
            [
                Plugin("cinemaintros", "Cinema Intros", "configurationpage?name=cinemaintros", "server", "movie"),
                Plugin("customcss", "CustomCssJS Provider", "/configurationpage?name=customcss", "server", "code"),
                Plugin("dlna", "DLNA", "/configurationpage?name=dlna", "devices", "devices"),
                Plugin("advanced", "Advanced Thing", "configurationpage?name=advanced", "advanced"),
                Plugin("backup", "Backup & Restore", "configurationpage?name=backup"),
                Plugin("opensubs", "Open Subtitles", "configurationpage?name=opensubs", null)
            ]);

            Assert.Equal(
                "控制台,通用,用户,Emby Premiere,媒体库,电视直播,网络,转码,数据库,转换,计划任务,日志,Cinema Intros",
                Labels(groups[0].Entries),
                "服务器插件页接在日志后面；CustomCssJS 不进来");
            Assert.Equal("设备,下载,相机上传,DLNA", Labels(groups[1].Entries), "DLNA 在设备组末尾");
            Assert.Equal(
                "Advanced Thing,插件,API 密钥,元数据管理器,Backup & Restore,Open Subtitles",
                Labels(groups[2].Entries),
                "标了 advanced 的在前；没标分区的两条接在元数据管理器后面");
            Assert.Equal("movie", groups[0].Entries[^1].Icon);
            Assert.False(groups.SelectMany(group => group.Entries)
                    .Any(entry => entry.Label.Contains("CustomCssJS", StringComparison.OrdinalIgnoreCase)),
                "CustomCssJS 插件页不该进左栏");
            Assert.True(groups[0].Entries[^1].FromPlugin && groups[2].Entries[^1].FromPlugin, "插件页要能认出来");
        });
    }

    private static void RegisterHiddenPlugins()
    {
        Test("服务器控制台菜单：CustomCssJS 插件页无论名字怎么写都不进左栏", () =>
        {
            var groups = ServerSettingsMenu.Build(
            [
                Plugin("customcssjs", "CustomCssJS Provider", "configurationpage?name=customcssjs", "server"),
                Plugin("custom-css-js", null, "configurationpage?name=custom-css-js", "advanced"),
                Plugin("CustomCssJs", "自定义样式", null, "server"),
                Plugin("cinemaintros", "Cinema Intros", "configurationpage?name=cinemamode", "server")
            ]);

            Assert.False(groups.SelectMany(group => group.Entries)
                    .Any(entry => entry.Label.Contains("CustomCssJS", StringComparison.OrdinalIgnoreCase)
                        || entry.Route.Contains("customcss", StringComparison.OrdinalIgnoreCase)),
                "CustomCssJS 插件页无论名字怎么写都不该进左栏");
            Assert.True(groups[0].Entries.Any(entry => entry.Label == "Cinema Intros"),
                "别的插件页应保留");
        });
    }

    private static void RegisterPluginRoutes()
    {
        Test("服务器控制台菜单：插件页缺 href 时回落到 configuration page 地址", () =>
        {
            var groups = ServerSettingsMenu.Build(
            [
                Plugin("Nfo Metadata", "NFO 元数据", null, "advanced"),
                Plugin("Trim", "Trim", "/configurationpage?name=trim", "advanced")
            ]);

            var entries = groups[2].Entries;
            var fallback = entries.Single(entry => entry.Label == "NFO 元数据");
            Assert.Equal("configurationpage?name=Nfo%20Metadata", fallback.Route, "名字要转义成地址");
            Assert.Equal("configurationpage?name=trim", entries.Single(entry => entry.Label == "Trim").Route,
                "服务器给的相对地址去掉开头的斜杠");
        });
    }

    private static void RegisterBadPluginPages()
    {
        Test("服务器控制台菜单：不安全地址、未知分区与重复项都不进左栏", () =>
        {
            var groups = ServerSettingsMenu.Build(
            [
                Plugin("absolute", "Absolute", "https://evil.invalid/page"),
                Plugin("protocol", "Protocol Relative", "//evil.invalid/page"),
                Plugin("slash", "Backslash", "configurationpage?name=a\\b"),
                Plugin("script", "Script", "javascript:alert(1)"),
                Plugin("other", "Other Section", "configurationpage?name=other", "other"),
                Plugin("disabled", "Disabled", "configurationpage?name=disabled", "server", enabled: false),
                Plugin("twice", "First", "configurationpage?name=twice", "server"),
                Plugin("twice-again", "Second", "configurationpage?name=twice", "server")
            ]);

            Assert.Equal(
                "控制台,通用,用户,Emby Premiere,媒体库,电视直播,网络,转码,数据库,转换,计划任务,日志,First",
                Labels(groups[0].Entries),
                "不安全的地址和被关掉的条目都不出现，同一地址只留第一条");
            Assert.Equal("设备,下载,相机上传", Labels(groups[1].Entries));
            Assert.Equal("插件,API 密钥,元数据管理器", Labels(groups[2].Entries));
        });
    }

    private static void RegisterAddresses()
    {
        Test("服务器控制台地址：Emby 用 #!，Jellyfin 用 #/，非法路由拒绝", () =>
        {
            Assert.Equal("http://192.0.2.10:8896/web/index.html#!/dashboard",
                EmbyWebConsole.RouteUrl(ApiBase, "dashboard"));
            Assert.Equal("http://192.0.2.10:8896/web/index.html#!/dashboard/settings",
                EmbyWebConsole.RouteUrl(ApiBase, "/dashboard/settings"));
            Assert.Equal("http://192.0.2.10:8896/web/index.html#!/configurationpage?name=A%20B",
                EmbyWebConsole.RouteUrl(ApiBase, "configurationpage?name=A%20B"));
            Assert.Equal("https://fixture.invalid/emby/web/index.html#/dashboard/settings",
                EmbyWebConsole.RouteUrl(JellyfinConnection, "dashboard/settings"));
            Assert.DoesNotContain("fixture-token", EmbyWebConsole.RouteUrl(JellyfinConnection, "dashboard/settings"),
                "凭据不进地址");

            foreach (var route in new[] { "https://evil.invalid/x", "//evil.invalid/x", "a\\b", "javascript:alert(1)", "" })
                Assert.Throws<ArgumentException>(() => EmbyWebConsole.RouteUrl(ApiBase, route), $"“{route}”不该能拼成控制台地址");
        });

        Test("服务器控制台地址：从网页地址认回井号后面那段路由", () =>
        {
            Assert.Equal("devices/device.html?id=1",
                ServerSettingsMenu.RouteOf("http://host/web/index.html#!/devices/device.html?id=1"));
            Assert.Equal("users", ServerSettingsMenu.RouteOf("http://host/web/index.html#/users"));
            Assert.Equal("dashboard", ServerSettingsMenu.RouteOf("http://host/web/index.html#!/dashboard"));
            Assert.Null(ServerSettingsMenu.RouteOf("http://host/web/index.html"));
            Assert.Null(ServerSettingsMenu.RouteOf("http://host/web/index.html#"));
            Assert.Null(ServerSettingsMenu.RouteOf(null));
        });
    }

    private static void RegisterMatch()
    {
        Test("服务器控制台菜单：网页内部跳转仍亮着对应的左栏项", () =>
        {
            var groups = ServerSettingsMenu.Build(
            [
                Plugin("cinemaintros", "Cinema Intros", "configurationpage?name=cinemaintros", "server")
            ]);

            Assert.Equal("控制台", ServerSettingsMenu.Match(groups, "dashboard")?.Label);
            Assert.Equal("通用", ServerSettingsMenu.Match(groups, "#!/dashboard/settings")?.Label);
            Assert.Equal("通用", ServerSettingsMenu.Match(groups, "dashboard/settings/extra")?.Label,
                "更长的地址优先，别落到「控制台」上");
            Assert.Equal("设备", ServerSettingsMenu.Match(groups, "devices/device.html?id=1")?.Label);
            Assert.Equal("设备", ServerSettingsMenu.Match(groups, "devices?x=1")?.Label);
            Assert.Equal("Cinema Intros",
                ServerSettingsMenu.Match(groups, "configurationpage?name=cinemaintros")?.Label);
            Assert.Null(ServerSettingsMenu.Match(groups, "unknown"));
            Assert.Null(ServerSettingsMenu.Match(groups, ""));
        });
    }

    private static void RegisterRequest()
    {
        Test("服务器控制台插件页：请求形状与解析照网页端", () =>
        {
            const string sample = """
                [
                  {
                    "Name": "cinemaintros", "DisplayName": "Cinema Intros",
                    "Href": "configurationpage?name=cinemaintros", "MenuSection": "server",
                    "MenuIcon": "movie", "PluginId": "p1", "EnableInMainMenu": true
                  },
                  {
                    "Name": "customcss", "DisplayName": "CustomCssJS Provider",
                    "MenuSection": "server", "PluginId": "p2", "EnableInMainMenu": true
                  },
                  {
                    "Name": "dlna", "DisplayName": "DLNA",
                    "Href": "/configurationpage?name=dlna", "MenuSection": "devices",
                    "PluginId": "p3", "EnableInMainMenu": true
                  }
                ]
                """;

            var stub = new StubTransport().Answer("web/ConfigurationPages", sample);
            var pages = Client(stub).GetServerSettingsPagesAsync(CancellationToken.None).GetAwaiter().GetResult();

            var sent = stub.Only("web/ConfigurationPages");
            Assert.Equal("GET", sent.Method);
            Assert.Contains("web/ConfigurationPages?PageType=PluginConfiguration&UserId=u1&EnableInMainMenu=true",
                sent.Url, "参数就是官方网页端 getConfigurationPages 那一组");
            Assert.Equal(3, pages.Count);
            Assert.Equal("Cinema Intros", pages[0].DisplayName);
            Assert.Equal("server", pages[0].MenuSection);
            Assert.Null(pages[1].Href);
            Assert.True(pages[2].EnableInMainMenu, "布尔字段要真的读进来");
        });

        Test("服务器控制台插件页：Jellyfin 走它自己的参数形状", () =>
        {
            var stub = new StubTransport().Answer("web/ConfigurationPages", "[]");
            var client = Client(stub, MediaServerKind.Jellyfin);
            var pages = client.GetServerSettingsPagesAsync(CancellationToken.None).GetAwaiter().GetResult();
            var sent = stub.Only("web/ConfigurationPages");
            Assert.Equal("GET", sent.Method);
            Assert.Contains("web/ConfigurationPages?enableInMainMenu=true", sent.Url);
            Assert.DoesNotContain("PageType", sent.Url);
            Assert.DoesNotContain("UserId", sent.Url);
            Assert.Equal(0, pages.Count);
        });
    }

    private static void RegisterHideDrawerScript()
    {
        Test("服务器控制台：收起网页端自己的抽屉，不碰别的东西", () =>
        {
            var script = EmbyWebConsole.HideDrawerScript();
            Assert.Contains(".mainDrawer", script);
            Assert.Contains(".drawer-backdrop", script);
            Assert.Contains(".skinHeader", script);
            Assert.Contains(".appfooter", script);
            Assert.Contains("btnOpenNavDrawer", script);
            Assert.Contains("NavDrawer", script);
            Assert.Contains(".padded-top-page", script);
            Assert.DoesNotContain("token", script, "脚本里不该有凭据");
            Assert.DoesNotContain("http", script, "脚本只认网页端自己的类名，不需要服务器地址");
        });

        Test("服务器控制台：页签宿主判断共用且不以路由/页名打补丁", () =>
        {
            var emby = EmbyWebConsole.HideDrawerScript();
            var jellyfin = EmbyWebConsole.HideJellyfinDrawerScript();
            var sharedEnd = emby.IndexOf("\n(function () {", StringComparison.Ordinal);
            Assert.True(sharedEnd > 0, "共用页签策略必须在抽屉脚本之前安装");
            Assert.Equal(emby[..sharedEnd], jellyfin[..sharedEnd], "两种服务器使用同一条父容器判定");
            foreach (var script in new[] { emby, jellyfin })
            {
                Assert.Contains(".tabs-viewmenubar", script);
                Assert.Contains(".MuiTabs-root", script);
                Assert.Contains("[role='tablist']", script);
                Assert.Contains("data-momoka-tabs-branch", script, "只保留通向原页签的父级分支");
                Assert.Contains("MutationObserver", script, "SPA 动态插入/撤销不能只依靠启动定时器");
                Assert.Contains("ResizeObserver", script, "窄窗和页签高度变化后重测内容偏移");
                Assert.Contains("getComputedStyle", script, "保留服务器的真实 CSS/父容器显隐");
                Assert.Contains("--momoka-page-tabs-height", script);
                Assert.DoesNotContain("conversions", script);
                Assert.DoesNotContain("tonemapping", script);
                Assert.DoesNotContain("downloadsettings", script);
                Assert.DoesNotContain("innerHTML", script, "不能重建/复制页签与其事件");
                Assert.DoesNotContain("cloneNode", script);
                Assert.DoesNotContain("removeChild", script);
                // Headroom's scrolling classes are presentation, not permission. DOM regressions
                // exercise upstream class/inline/ancestor hiding and restoration with real scripts.
                Assert.DoesNotContain("classList.remove(\"hide\"", script, "不能解除 upstream 的 hide/权限类");
                Assert.DoesNotContain("display: block", script, "不能强制显示服务器自己隐藏的页签父级");
                Assert.DoesNotContain("display: flex", script);
                Assert.DoesNotContain("api_key", script);
                Assert.DoesNotContain("localStorage", script, "页签修复不进入凭据链");
            }
        });

        Test("服务器控制台：皮肤不重复整段隐藏页签的顶栏或所有 MUI 弹层", () =>
        {
            var emby = EmbyWebConsole.NativeSkinScript(UiThemes.Default.Colors);
            var jellyfin = EmbyWebConsole.JellyfinNativeSkinScript(UiThemes.Default.Colors);
            Assert.DoesNotContain(".skinHeader, .skinHeader-withBackground", emby);
            Assert.DoesNotContain(".skinHeader, .appfooter", jellyfin);
            Assert.DoesNotContain("header.MuiAppBar-root", jellyfin, "全局 AppBar 按内容判定，不整段隐藏");
            Assert.DoesNotContain(".MuiPaper-root.MuiAppBar-root", jellyfin, "页面自己的 AppBar 必须保留");
            Assert.DoesNotContain("body.dashboardDocument .MuiBackdrop-root", jellyfin, "对话框遮罩不是重复抽屉");
            Assert.Contains(".MuiDrawer-root .MuiBackdrop-root", jellyfin);
            Assert.Contains("body.dashboardDocument .mainAnimatedPage", jellyfin, "绝对定位的旧路由视图也须避开页签");
            foreach (var script in new[] { emby, jellyfin })
            {
                Assert.Contains(".appfooter", script);
                Assert.Contains(".dashboardFooter", script);
                Assert.Contains("--momoka-page-tabs-height", script, "内容需要预留可见页签的实际高度");
            }
        });

        Test("服务器控制台：Momoka 主题换算成网页的颜色变量", () =>
        {
            var mint = ThemeColor.Parse("#6EE7C5");
            var hsl = mint.ToHsl();
            Assert.True(hsl.Hue is > 160 and < 175, $"薄荷绿的色相不对：{hsl.Hue:0.##}");
            Assert.True(hsl.Saturation is > 65 and < 75, $"薄荷绿的饱和度不对：{hsl.Saturation:0.##}");
            Assert.True(hsl.Lightness is > 62 and < 72, $"薄荷绿的亮度不对：{hsl.Lightness:0.##}");
            Assert.Equal((0.0, 100.0, 50.0), ThemeColor.Parse("#FF0000").ToHsl());
            Assert.Equal((0.0, 0.0, 100.0), ThemeColor.Parse("#FFFFFF").ToHsl());

            var script = EmbyWebConsole.ThemeVariablesScript(
                ThemeColor.Parse("#141B22"), ThemeColor.Parse("#F2F6FA"), mint, ThemeColor.Parse("#0C1116"));
            Assert.Contains("--background-hue", script);
            Assert.Contains("--theme-text-color-hue", script);
            Assert.Contains("--theme-primary-color-hue", script);
            Assert.Contains("#6EE7C5", script, "强调色要真的进样式");
            Assert.Contains(".button-submit", script, "强调色按钮的文字要跟着主题的 on-accent");
            Assert.Contains("#0C1116", script);
            Assert.Contains("!important", script);
            // 文档开始脚本跑在 <html> 建出来之前；第一次 apply 必须能空转，否则后面的重试全被异常吃掉。
            Assert.Contains("if (!root) return", script);
            Assert.Contains("DOMContentLoaded", script);
            Assert.Contains("window.addEventListener(\"load\"", script);
            Assert.DoesNotContain("token", script, "脚本里不该有凭据");

            var skin = EmbyWebConsole.NativeSkinScript(UiThemes.Default.Colors);
            Assert.Contains("Microsoft YaHei UI", skin, "网页要换成 WinUI 的字体");
            Assert.Contains("--momoka-accent", skin);
            Assert.Contains("#6EE7C5", skin, "皮肤要带当前主题的强调色");
            Assert.Contains("fieldset", skin, "设置页的分组要变成卡片");
            Assert.Contains(".emby-input", skin);
            Assert.Contains(".toggleSwitch", skin);
            Assert.Contains(".button-submit", skin);
            Assert.Contains("gap: 16px", skin, "卡片之间要紧凑");
            Assert.Contains("border: 1px solid var(--momoka-card-border)", skin, "卡片用主题描边，高对比时才显出线");
            Assert.Contains("border-radius: 16px", skin, "卡片圆角对齐 EgCardCornerRadius");
            Assert.Contains("::-webkit-scrollbar", skin);
            // 网页端给 :root 写了 scrollbar-color，Chromium 会因此整段忽略 ::-webkit-scrollbar，
            // 滚动条退回 15px 经典样式（带上下箭头）。必须把标准属性复位，胶囊才生效。
            Assert.Contains("scrollbar-color: auto !important", skin, "要复位网页的滚动条标准属性");
            // 设置页的整页容器不是卡片，只有 .fieldsets 里那一项才是；否则真卡片底下会再垫一张大卡。
            Assert.Contains(".readOnlyContent.fieldsets-item", skin);
            Assert.DoesNotContain(".paperList, .readOnlyContent,", skin, "整页容器不该铺卡片层");
            // 容器上的局部 --background-* 会盖过 :root 的继承值，必须用通配规则压过去。
            Assert.Contains("--background-hue: var(--momoka-canvas-hue) !important", skin);
            // 顶栏 fixed：铺窗口色才不会让滚动内容从标题上穿过去。
            Assert.Contains(".skinHeader-withBackground {", skin);
            Assert.Contains("if (!root) return", skin);
            Assert.Contains("DOMContentLoaded", skin);
            Assert.DoesNotContain("token", skin, "脚本里不该有凭据");

            var route = EmbyWebConsole.RouteScript(
                "configurationpage?name=cinemamode",
                "http://server/web/index.html#!/configurationpage?name=cinemamode");
            Assert.Contains("Emby.Page.show", route, "切页要走网页自己的路由，而不是整页重载");
            Assert.Contains("configurationpage?name=cinemamode", route);
            Assert.Contains("location.href", route, "路由失败要能落回整页地址");
            Assert.Contains("return false", route);
            Assert.DoesNotContain("token", route, "脚本里不该有凭据");

            var jellyfin = EmbyWebConsole.JellyfinNativeSkinScript(UiThemes.Default.Colors);
            Assert.Contains("Microsoft YaHei UI", jellyfin);
            Assert.Contains("--momoka-window", jellyfin);
            Assert.Contains("#6EE7C5", jellyfin, "皮肤要带当前主题的强调色");
            Assert.Contains("MuiDrawer-root", jellyfin, "网页自己的抽屉要收起");
            Assert.Contains("MuiAppBar-root", EmbyWebConsole.HideJellyfinDrawerScript(), "React 顶栏按共用页签策略判定，不由皮肤整段隐藏");
            Assert.Contains("fieldset", jellyfin, "旧版设置分组要变成卡片");
            Assert.Contains(".emby-input", jellyfin);
            Assert.Contains("MuiButton-containedPrimary", jellyfin);
            Assert.Contains("border: 1px solid var(--momoka-card-border)", jellyfin, "卡片用主题描边，高对比时才显出线");
            Assert.Contains("gap: 16px", jellyfin);
            Assert.Contains("::-webkit-scrollbar", jellyfin);
            Assert.Contains("if (!root) return", jellyfin);
            Assert.Contains("DOMContentLoaded", jellyfin);
            Assert.DoesNotContain("token", jellyfin, "脚本里不该有凭据");
        });

        Test("服务器控制台：MUI 输入框只留一层边框，开关做成 40×20 胶囊", () =>
        {
            var jellyfin = EmbyWebConsole.JellyfinNativeSkinScript(UiThemes.Default.Colors);
            // 外层 .MuiOutlinedInput-root 画那一圈圆角边框，里面 Material 的缺口线必须让开，否则是双层框。
            Assert.Contains(".MuiOutlinedInput-notchedOutline { border: 0 !important; }", jellyfin);
            Assert.Contains("border: 1px solid var(--momoka-control-stroke)", jellyfin);
            Assert.Contains(".MuiInputLabel-outlined", jellyfin, "浮动 label 改成外置静态标签");
            Assert.Contains("width: 40px !important", jellyfin, "开关轨道对齐 WinUI 的 40×20");
            Assert.Contains("height: 20px !important", jellyfin);
            Assert.Contains("translateX(20px)", jellyfin, "开启态圆点走到轨道另一头");
            Assert.Contains(".MuiTouchRipple-root { display: none !important; }", jellyfin, "去掉网页水波纹");
        });

        Test("服务器控制台：皮肤变量跟着主题、透明效果与画布走", () =>
        {
            var theme = UiThemes.Default;
            var opaque = EmbyWebConsole.NativeSkinScript(
                new WebConsoleSkinOptions(theme, TransparencyEnabled: true, TransparentCanvas: false));
            Assert.Contains("\"--momoka-canvas\":\"" + Hex(theme.Colors.Window) + "\"", opaque, "实色画布取窗口色");

            var glass = EmbyWebConsole.NativeSkinScript(
                new WebConsoleSkinOptions(theme, TransparencyEnabled: true, TransparentCanvas: true));
            Assert.Contains("\"--momoka-canvas\":\"transparent\"", glass, "透明画布透出窗口底材");

            var solid = EmbyWebConsole.NativeSkinScript(
                new WebConsoleSkinOptions(theme, TransparencyEnabled: false, TransparentCanvas: false));
            Assert.Contains(Hex(theme.Colors.SurfaceAlt), solid, "关掉透明效果时卡片落回实心面色");

            // 半透明卡片层与原生 EgSettingsCardBrush 同一档：深色 5% 白。
            Assert.Contains("rgba(255, 255, 255, 0.051)", opaque);

            Assert.Equal("momoka:content-ready", EmbyWebConsole.ContentReadyMessage);
            Assert.Contains(EmbyWebConsole.ContentReadyMessage, opaque, "网页要能把「可以显形了」报回来");
            Assert.Contains("postMessage", opaque);

            var update = EmbyWebConsole.UpdateSkinVariablesScript(new WebConsoleSkinOptions(theme));
            Assert.Contains("--momoka-card-bg", update);
            Assert.Contains("__momokaSkinVarsLocked", update, "换主题的写入要压过第一次写入");
            Assert.DoesNotContain("token", update);
        });

        Test("服务器控制台：五套深色、跟随系统深浅与透明开关都进变量表", () =>
        {
            // 目录里是五套固定深色 + 跟随系统（深色预览）；浅色那档单独取一次系统浅色。
            var themes = UiThemes.All.Append(UiThemes.System(dark: false)).ToArray();
            Assert.True(themes.Count(theme => theme.IsDark) >= 6, "五套固定深色加跟随系统的深色档");
            Assert.True(themes.Any(theme => !theme.IsDark), "系统浅色也要覆盖");
            foreach (var theme in themes)
            {
                foreach (var transparency in new[] { true, false })
                {
                    var script = EmbyWebConsole.NativeSkinScript(
                        new WebConsoleSkinOptions(theme, transparency, TransparentCanvas: false));
                    var label = $"{theme.Name}（透明效果 {transparency}）";
                    Assert.Contains("\"--momoka-window\":\"" + Hex(theme.Colors.Window) + "\"", script, label + " 的窗口色");
                    Assert.Contains("\"--momoka-accent\":\"" + Hex(theme.Colors.Accent) + "\"", script, label + " 的强调色");
                    Assert.Contains("\"--momoka-text\":\"" + Hex(theme.Colors.Text) + "\"", script, label + " 的正文色");
                    // 换主题只换变量，Emby 自己那套 HSL 底色也必须在这张表里，否则热更新后仍是旧色相。
                    Assert.Contains("\"--background-hue\":", script, label + " 缺 HSL 底色变量");
                    Assert.Contains("\"--momoka-canvas-hue\":", script, label + " 缺画布 HSL 别名");
                    Assert.Contains("\"--theme-primary-color-hue\":", script, label + " 缺 HSL 强调色变量");
                }
            }
        });
    }

    /// <summary>
    /// 2026-12-10 的两组用户令：控制台里那两块蓝底信息条先不染蓝、后干脆不套卡片（内容照留）；列表行在
    /// 悬停／聚焦时不再叠出白色卡片，卡片范围又要和网页端对齐（左右各外扩 .6em、上下贴着行）。两条都落在
    /// 共用基座里，Emby 与 Jellyfin 共用同一份。
    /// </summary>
    private static void RegisterConsoleSurfaces()
    {
        Test("服务器控制台：信息条不套卡片，内容、图标与警告档都留着", () =>
        {
            var emby = EmbyWebConsole.NativeSkinScript(UiThemes.Default.Colors);
            var banner = Rule(emby, ".infoBanner, .betaInfoBanner {");
            Assert.Contains("background-color: transparent !important;", banner, "信息条不再自带卡片底");
            Assert.Contains("border: 0 !important;", banner, "也不留那道描边");
            Assert.DoesNotContain("--momoka-info-soft", banner, "信息条不染蓝");
            Assert.DoesNotContain("--momoka-card-bg", banner, "卡片层也不再铺，否则是卡里嵌卡");
            Assert.DoesNotContain("display: none", banner, "只去卡片，不隐藏内容");
            // 警告条继续走警告色：它是「有事要处理」，不是信息。
            var warning = Rule(emby, ".warningBanner {");
            Assert.Contains("background-color: var(--momoka-warning-soft) !important;", warning);
            Assert.Contains(".infoBannerIcon", emby, "信息图标保留，语义留在图标上");
            Assert.Contains(".serverUpToDateCheckIcon", emby, "「已是最新版本」那颗勾也留着");
        });

        Test("服务器控制台：列表行悬停/焦点照网页铺在 ::before 上，左右各外扩 .6em", () =>
        {
            foreach (var (script, label) in new[]
            {
                (EmbyWebConsole.NativeSkinScript(UiThemes.Default.Colors), "Emby"),
                (EmbyWebConsole.JellyfinNativeSkinScript(UiThemes.Default.Colors), "Jellyfin")
            })
            {
                // 网页给 .listItem-content::before 的几何是 top:0／bottom:0 加 left/right:-.6em：
                // 只在行内左右外扩，上下贴着行。行内盒子自己着色的话卡片左右各少 .6em，左边比网页窄一截。
                var hover = Rule(script, ".listItem-hoverable:hover .listItem-content::before,");
                Assert.Contains("top: 0 !important;", hover, label + " 悬停层上下贴着行");
                Assert.Contains("bottom: 0 !important;", hover, label + " 悬停层不越过行界");
                Assert.Contains("left: -.6em !important;", hover, label + " 左边跟网页一样外扩 .6em");
                Assert.Contains("right: -.6em !important;", hover, label + " 右边同样外扩");
                Assert.Contains("border-radius: .6em !important;", hover, label + " 圆角取同一档");
                Assert.Contains("background-color: var(--momoka-overlay-hover) !important;", hover, label + " 悬停走 Momoka 自己那档");
                var focus = RuleLast(script, ".listItem:focus-visible .listItem-content::before,");
                Assert.Contains("background-color: var(--momoka-overlay-pressed) !important;", focus, label + " 焦点改用中性按下档");
                // 行内盒子必须保持透明，否则网页那条 !important 的焦点底色会把白板铺回来。
                var body = Rule(script, ".listItem-hoverable:hover .listItem-content,");
                Assert.Contains("background-color: transparent !important;", body, label + " 行内盒子不再自己着色");
                Assert.DoesNotContain("--momoka-overlay", body, label + " 底色只落在 ::before 上");
            }
        });

        Test("服务器控制台：网页的纯白焦点底色换成画布色", () =>
        {
            foreach (var theme in UiThemes.All.Append(UiThemes.System(dark: false)))
            {
                var script = EmbyWebConsole.NativeSkinScript(new WebConsoleSkinOptions(theme));
                var label = theme.Name;
                var canvas = theme.Colors.Window.ToHsl();
                Assert.Contains("\"--focus-background-hue\":\"" + Num(canvas.Hue) + "\"", script, label + " 焦点底色跟画布色相");
                Assert.Contains("\"--focus-background-lightness\":\"" + Num(canvas.Lightness) + "%\"", script, label + " 焦点底色跟画布亮度");
                Assert.Contains("\"--focus-text-color-lightness\":\""
                    + Num(theme.Colors.Text.ToHsl().Lightness) + "%\"", script, label + " 焦点字色跟正文");
                // Emby 原值就是纯白，留着的话深色卡片上仍是一块白板。
                Assert.DoesNotContain("\"--focus-background-lightness\":\"100%\"", script, label + " 焦点底色仍是纯白");
            }
        });
    }
}
