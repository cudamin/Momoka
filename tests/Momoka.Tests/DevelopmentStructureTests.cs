using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

// 结构守卫：大文件拆分后的行数预算，以及源码地图里的路径必须真实存在。
internal static class DevelopmentStructureTests
{
    private const int MaxViewModelLines = 2000;
    private const int MaxMainViewModelLines = 1200;

    // 180 天热点矩阵的 Top 8 类型族：按类型总行数冻结，不能靠继续拆 partial 绕开单文件预算。
    // 预算只在测试中维护；新增复杂功能须抽成持有独立状态的无 UI 协作者，而不是加到这些类型上。
    private static readonly (string Name, string Folder, int Lines)[] FamilyBudgets =
    [
        ("DetailPage", "Views", 5240),
        ("ShellPage", "Views", 6513),
        ("SettingsViewModel", "ViewModels", 6003),
        ("PlayerViewModel", "ViewModels", 6202),
        ("PlayerPage", "Views", 14599),
        ("DetailViewModel", "ViewModels", 5207),
        ("LibraryPage", "Views", 3882),
        ("LibraryViewModel", "ViewModels", 5268)
    ];

    // 这三族已明确停止新增 partial 文件；行总数与文件数一起冻结。
    private static readonly (string Name, string Folder, int Files)[] PartialFileCaps =
    [
        ("DetailPage", "Views", 16),
        ("ShellPage", "Views", 20),
        ("SettingsViewModel", "ViewModels", 19)
    ];

    internal static void Register()
    {
        Test("开发结构：核心库只集中区域、文本和 JSON 框架引用，独立编译源码保留自身导入", () =>
        {
            var core = Path.Combine(Root(), "src", "Momoka.Core");
            var imports = File.ReadLines(Path.Combine(core, "GlobalUsings.cs"))
                .Where(line => line.StartsWith("global using ", StringComparison.Ordinal));
            Assert.True(imports.SequenceEqual(new[]
            {
                "global using System.Globalization;", "global using System.Text;", "global using System.Text.Json;"
            }));
            Assert.True(File.ReadLines(Path.Combine(core, "Emby", "EmbyResponses.cs")).Contains("using System.Text.Json;"));
        });
        Test("开发结构：WinUI 公共导入只在桌面工程生效，独立测试宿主不依赖 WinUI", () =>
        {
            var imports = File.ReadAllLines(Path.Combine(Root(), "src", "Momoka.Shell", "GlobalUsings.cs"))
                .Where(line => line.StartsWith("global using ", StringComparison.Ordinal)).ToArray();
            Assert.True(imports.Contains("global using Microsoft.UI.Xaml;"));
            Assert.True(imports.Contains("global using Microsoft.UI.Xaml.Controls;"));
            foreach (var (area, linkedFile) in new[]
            {
                ("Hosting", "Views/DetailPage.StickyHeader.cs"),
                ("Input", "ShellNavigationProbe.AniBt.cs"),
                ("Media.Animation", "Presentation/BrowsePresentation.cs"),
                ("Media.Imaging", "Media/BannerBackdropCache.cs"),
                ("Navigation", "Views/DashboardPage.xaml.cs")
            })
            {
                var directive = $"using Microsoft.UI.Xaml.{area};";
                Assert.True(imports.Contains("global " + directive));
                Assert.True(File.ReadLines(Path.Combine(Root(), "src", "Momoka.Shell", linkedFile)).Contains(directive), linkedFile);
            }
            Assert.True(imports.All(line => line.StartsWith("global using Microsoft.UI.Xaml.", StringComparison.Ordinal)
                || line == "global using Microsoft.UI.Xaml;"), "业务依赖应在调用处显式导入");
            Assert.False(typeof(DevelopmentStructureTests).Assembly.GetReferencedAssemblies()
                .Any(reference => reference.Name is "Microsoft.WinUI" or "Microsoft.WindowsAppRuntime"));
        });
        Test("开发结构：只在 Shell 整体编译的入口和页面直接使用现有 WinUI 公共导入", () =>
        {
            var root = Path.Combine(Root(), "src", "Momoka.Shell");
            var imports = File.ReadLines(Path.Combine(root, "GlobalUsings.cs"))
                .Where(line => line.StartsWith("global using ", StringComparison.Ordinal))
                .Select(line => line["global ".Length..]).ToHashSet(StringComparer.Ordinal);
            foreach (var path in new[]
            {
                "App.xaml.cs", "Program.cs", "Views/HomePage.xaml.cs", "Views/DetailPage.xaml.cs",
                "Views/FilterPanel.xaml.cs", "Views/SettingsPage.xaml.cs", "Views/PosterCard.xaml.cs",
                "Views/HomeBanner.xaml.cs", "Views/ShelfStrip.xaml.cs", "Windowing/HostWindow.cs"
            })
                Assert.False(File.ReadLines(Path.Combine(root, path)).Any(imports.Contains), path);
        });
        Test("开发结构：Shell 只保留实际消费的 CommunityToolkit 包", () =>
        {
            var project = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Momoka.Shell.csproj"));
            Assert.DoesNotContain("CommunityToolkit.WinUI.Controls.Primitives", project);
            Assert.DoesNotContain("CommunityToolkit.WinUI.Controls.SettingsControls", project);
            var toolkit = System.Xml.Linq.XDocument.Parse(project).Descendants("PackageReference")
                .Where(package => ((string?)package.Attribute("Include"))?.StartsWith("CommunityToolkit.WinUI.", StringComparison.OrdinalIgnoreCase) == true)
                .Select(package => (Name: (string?)package.Attribute("Include"), Version: (string?)package.Attribute("Version")))
                .ToArray();
            Assert.Equal(2, toolkit.Length);
            Assert.True(toolkit.Contains(("CommunityToolkit.WinUI.Animations", "8.3.261208")), "Animations 必须使用同批指定版本");
            Assert.True(toolkit.Contains(("CommunityToolkit.WinUI.Controls.Segmented", "8.3.261208")), "Segmented 必须使用同批指定版本");
            Assert.Contains("<PackageReference Include=\"Microsoft.WindowsAppSDK\" Version=\"1.6.250108002\" ExcludeAssets=\"all\" PrivateAssets=\"all\" />", project);
            Assert.False(project.Contains("上面三个 Toolkit 包", StringComparison.Ordinal), "依赖注释不能残留已卸载的三个 Toolkit 包说法");
        });
        Test("开发结构：更新横幅说明包含下载目标、两处实屏和验证入口", () =>
        {
            var docs = Path.Combine(Root(), "docs");
            var overview = File.ReadAllText(Path.Combine(docs, "架构总览.md"));
            Assert.Contains("release.PageUrl", overview);
            Assert.Contains(Momoka.Updates.UpdateNotice.OpenLabel, overview);
            var design = File.ReadAllText(Path.Combine(docs, "前端一致性.md"));
            Assert.Contains("EgToastBarStyle", design);
            Assert.Contains("UpdateToast", design);
            var guide = File.ReadAllText(Path.Combine(docs, "开发与验证.md"));
            Assert.Contains("UpdateNotice.BannerFormatOf", guide);
            Assert.DoesNotContain("UpdateNotice.PromptFormat", guide);
            Assert.Contains("update-startup-screen.png", guide);
            Assert.Contains("update-settings-screen.png", guide);
        });
        Test("开发结构：容器单例释放归属写入架构总览与 Shell 架构参考", () =>
        {
            var overview = File.ReadAllText(Path.Combine(Root(), "docs", "架构总览.md"));
            Assert.Contains("App.OnWindowClosed", overview);
            Assert.Contains("_container.Dispose()", overview);
            Assert.Contains("IAsyncDisposable", overview);
            var reference = File.ReadAllText(Path.Combine(Root(), ".claude", "skills", "momoka-winui-shell", "references", "architecture.md"));
            Assert.Contains("container owns singleton disposal", reference);
            Assert.Contains("DandanPlayClient", reference);
        });
        Test("开发结构：多后端端口边界与命名空间环基线写入架构文档与守卫说明", () =>
        {
            var rules = File.ReadAllText(Path.Combine(Root(), "docs", "rules", "架构与代码规范.md"));
            Assert.Contains("基线 13", rules);
            Assert.Contains("MediaBackendPorts.cs", rules);
            Assert.Contains("Momoka.Media", rules);
            var map = File.ReadAllText(Path.Combine(Root(), "docs", "源码结构.md"));
            Assert.Contains("MediaBackendPorts.cs", map);
            Assert.Contains("MediaBackendProvider.cs", map);
            Assert.Contains("Momoka.Media", map);
            var overview = File.ReadAllText(Path.Combine(Root(), "docs", "架构总览.md"));
            Assert.Contains("MediaBackendPorts.cs", overview);
            Assert.Contains("基线为 13", overview);
            var reference = File.ReadAllText(Path.Combine(Root(), ".claude", "skills", "momoka-winui-shell", "references", "architecture.md"));
            Assert.Contains("baseline of 13", reference);
            Assert.Contains("MediaBackendPorts.cs", reference);
            var cases = File.ReadAllText(Path.Combine(Root(), "tests", "Momoka.ArchitectureTests", "ArchitectureCases.cs"));
            Assert.Contains("双向环计数不超过基线（13）", cases);
            Assert.Contains("ResideInNamespaceMatching(\"^Momoka\\\\.Emby$\")", cases);
            var readme = File.ReadAllText(Path.Combine(Root(), "tests", "Momoka.ArchitectureTests", "README.md"));
            Assert.Contains("基线（13）", readme);
        });
        Test("开发结构：播放辅助信息职责写入源码地图", () =>
        {
            var map = File.ReadAllText(Path.Combine(Root(), "docs", "源码结构.md"));
            foreach (var file in new[] { "PlayerViewModel.Display.cs", "PlayerPage.Display.cs", "PlayerFileInfoLayout.cs", "PlayerPage.Danmaku.cs" })
                Assert.Contains(file, map);
            Assert.Contains("独占显示契约", map);
            Assert.Contains("独立浮层、缓冲显隐与两档尺寸", map);
            Assert.Contains("依据实际文字宽度分配电影同排标题和独立组名", map);
        });
        Test("开发结构：ViewModel 单文件不超过行数预算", () =>
        {
            var files = Directory.GetFiles(Path.Combine(Root(), "src", "Momoka.Shell", "ViewModels"), "*.cs");
            Assert.True(files.Length > 0, "ViewModels 目录为空");
            foreach (var file in files)
            {
                var lines = File.ReadAllLines(file).Length;
                Assert.True(lines <= MaxViewModelLines,
                    $"{Path.GetFileName(file)} 有 {lines} 行，超过 ViewModel 预算 {MaxViewModelLines}；请按责任拆 partial");
            }
        });
        Test("开发结构：Top 8 类型族总行数不超过冻结基线", () =>
        {
            foreach (var (name, folder, budget) in FamilyBudgets)
            {
                var files = FamilyFiles(name, folder);
                Assert.True(files.Length > 0, $"{name} 类型族没有源文件");
                var lines = files.Sum(file => File.ReadAllLines(file).Length);
                Assert.True(lines <= budget,
                    $"{name} 类型族共 {lines} 行（{files.Length} 个文件），超过冻结基线 {budget}；"
                    + "新增复杂功能必须抽成无 UI 协作者，不能继续往这个类型族堆 partial");
            }
        });
        Test("开发结构：DetailPage/ShellPage/SettingsViewModel 不再新增 partial 文件", () =>
        {
            foreach (var (name, folder, cap) in PartialFileCaps)
            {
                var files = FamilyFiles(name, folder);
                Assert.True(files.Length <= cap,
                    $"{name} 类型族现有 {files.Length} 个文件，超过上限 {cap}；禁止继续给这个类型堆 partial");
            }
        });
        Test("开发结构：链接弹窗契约的测试工程同时编译本地化源码", () =>
        {
            var tests = Path.Combine(Root(), "tests");
            var linked = Directory.GetFiles(tests, "*.csproj", SearchOption.AllDirectories)
                .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                    && !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                .Where(path => File.ReadAllText(path).Contains("DialogChromeTests.cs", StringComparison.Ordinal))
                .ToArray();
            Assert.True(linked.Length >= 1, "应有测试工程编译 DialogChromeTests.cs");
            foreach (var path in linked)
            {
                var xml = System.Xml.Linq.XDocument.Load(path);
                var compile = xml.Descendants("Compile")
                    .Select(node => ((string?)node.Attribute("Include"))?.Replace('\\', '/'))
                    .ToArray();
                var resources = xml.Descendants("EmbeddedResource").Select(node => (string?)node.Attribute("Include")).ToArray();
                Assert.True(compile.Any(item => item != null && item.EndsWith("Localization/UiText.cs", StringComparison.Ordinal)),
                    $"{Path.GetFileName(path)} 链接了 DialogChromeTests.cs，须同时编译 Localization/UiText.cs");
                Assert.True(resources.Any(item => item != null && item.Contains("English.json", StringComparison.Ordinal)),
                    $"{Path.GetFileName(path)} 链接了 DialogChromeTests.cs，须同时嵌入英文语言资源");
            }
        });
        Test("开发结构：使用编译期源码切片的测试工程不超过 20 个", () =>
        {
            var projects = Directory.GetFiles(Path.Combine(Root(), "tests"), "*.csproj", SearchOption.AllDirectories)
                .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                    && !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                .Where(path => File.ReadAllText(path).Contains("RoslynCodeTaskFactory", StringComparison.Ordinal))
                .ToArray();
            // ProbeFinalizationTests 只切探针源码；其余才是拖慢重构的生产文件切片工程。
            var productionSlices = projects
                .Where(path => !path.EndsWith("Momoka.ProbeFinalizationTests.csproj", StringComparison.Ordinal))
                .ToArray();
            Assert.True(productionSlices.Length < 20,
                $"生产源码切片测试工程有 {productionSlices.Length} 个，超过目标上限 19；"
                + "被切片的逻辑应提炼为可直引分部或独立无 UI 协作者，转为常规编译引用测试");
        });
        Test("开发结构：封面悬停直接编译共享会话，不再提取两张卡的事件处理器", () =>
        {
            var folder = Path.Combine(Root(), "tests", "Momoka.SidebarPreviewTests");
            var project = System.Xml.Linq.XDocument.Load(Path.Combine(folder, "Momoka.SidebarPreviewTests.csproj"));
            var map = File.ReadAllText(Path.Combine(Root(), "docs", "源码结构.md"));
            var linked = project.Descendants("Compile").Select(node => (string?)node.Attribute("Include")).ToArray();
            foreach (var file in new[] { "CoverHoverSession.cs", "ICoverHoverHost.cs", "WinUiCoverHoverHost.cs", "PhysicalCursorHit.cs" })
            {
                Assert.True(linked.Contains($"../../src/Momoka.Shell/Views/{file}"), $"悬停测试须直接编译 {file}");
                Assert.Contains(file, map);
            }
            var xml = project.ToString();
            foreach (var source in new[] { "PosterCard.xaml.cs", "MoviePilotSubscriptionPoster.xaml.cs", "ExtractHoverCardSource", "ExtractSubscriptionHoverSource" })
                Assert.DoesNotContain(source, xml);
            foreach (var file in new[] { "HoverCardFixture.cs", "SubscriptionHoverFixture.cs" })
                Assert.False(File.Exists(Path.Combine(folder, file)), $"不应恢复手抄夹具 {file}");
        });
        Test("开发结构：Shell 页面层的后端产品判断收口到能力视图（不超过 50 行）", () =>
        {
            var shell = Path.Combine(Root(), "src", "Momoka.Shell");
            var kindPattern = new System.Text.RegularExpressions.Regex(@"\b(ServerKind|IsFnNas|IsJellyfin|IsPlex|IsFnMusic)\b");
            var hits = new List<string>();
            foreach (var folder in new[] { "ViewModels", "Views" })
                foreach (var file in Directory.GetFiles(Path.Combine(shell, folder), "*.cs"))
                    foreach (var (number, code) in CodeLines(file))
                        if (kindPattern.IsMatch(code)) hits.Add($"{folder}/{Path.GetFileName(file)}:{number}: {code.Trim()}");
            Assert.True(hits.Count <= 50,
                $"Shell ViewModels/Views 仍有 {hits.Count} 行后端产品判断，超过上限 50；页面逻辑应读取能力位而不是比较产品：\n"
                + string.Join("\n", hits));
        });
        Test("开发结构：LibraryViewModel 不再直接判断后端产品名", () =>
        {
            var directory = Path.Combine(Root(), "src", "Momoka.Shell", "ViewModels");
            var kindPattern = new System.Text.RegularExpressions.Regex(@"\bIs(FnNas|Plex|Jellyfin|FnMusic)\b");
            var hits = new List<string>();
            foreach (var file in Directory.GetFiles(directory, "LibraryViewModel*.cs"))
                foreach (var (number, code) in CodeLines(file))
                    if (kindPattern.IsMatch(code)) hits.Add($"{Path.GetFileName(file)}:{number}: {code.Trim()}");
            Assert.True(hits.Count == 0,
                "LibraryViewModel 仍直接判断后端产品名，应改为读取能力视图：\n" + string.Join("\n", hits));
        });
        Test("开发结构：三个大页面主文件保持在 1200 行以内", () =>
        {
            foreach (var name in new[]
            {
                "DetailViewModel.cs", "LibraryViewModel.cs", "SettingsViewModel.cs"
            })
            {
                var lines = File.ReadAllLines(Path.Combine(Root(), "src", "Momoka.Shell", "ViewModels", name)).Length;
                Assert.True(lines <= MaxMainViewModelLines,
                    $"{name} 有 {lines} 行，超过主文件预算 {MaxMainViewModelLines}；新逻辑放对应 partial");
            }
        });
        Test("开发结构：源码拼接先主文件后 partial", () =>
        {
            var directory = Path.Combine(Root(), "src", "Momoka.Shell", "ViewModels");
            var main = File.ReadAllText(Path.Combine(directory, "DetailViewModel.cs")).Replace("\r\n", "\n");
            var source = ViewModelSource(Root(), "DetailViewModel.cs");
            Assert.True(source.StartsWith(main + "\n", StringComparison.Ordinal), "主文件内容必须位于拼接结果最前");
            var position = main.Length;
            foreach (var partial in Directory.GetFiles(directory, "DetailViewModel.*.cs")
                         .OrderBy(path => path, StringComparer.Ordinal))
            {
                var text = File.ReadAllText(partial).Replace("\r\n", "\n");
                var index = source.IndexOf(text, position, StringComparison.Ordinal);
                Assert.True(index >= 0, $"{Path.GetFileName(partial)} 未按序出现在拼接结果中");
                position = index + text.Length;
            }
        });
        Test("开发结构：源码地图列出的路径都存在且覆盖三个大页面的 partial", () =>
        {
            var map = Path.Combine(Root(), "docs", "源码结构.md");
            Assert.True(File.Exists(map), "缺少 docs/源码结构.md");
            var text = File.ReadAllText(map);
            foreach (var path in BacktickedPaths(text))
            {
                var full = Path.Combine(Root(), path.Replace('/', Path.DirectorySeparatorChar));
                Assert.True(File.Exists(full) || Directory.Exists(full), $"源码地图列出的路径不存在：{path}");
            }
            foreach (var name in new[]
            {
                "DetailViewModel.Layout.cs", "DetailViewModel.Presentation.cs", "DetailViewModel.Loading.cs",
                "DetailViewModel.Artwork.cs", "DetailViewModel.Commands.cs",
                "LibraryViewModel.Grid.cs", "LibraryViewModel.Loading.cs", "LibraryViewModel.Paging.cs",
                "LibraryViewModel.Sort.cs", "LibraryViewModel.Commands.cs",
                "SettingsViewModel.Categories.cs", "SettingsViewModel.Cards.cs", "SettingsViewModel.Cards.About.cs",
                "SettingsViewModel.Tools.cs", "SettingsViewModel.Rows.cs"
            })
            {
                Assert.True(text.Contains(name, StringComparison.Ordinal), $"源码地图未登记 {name}");
                Assert.True(File.Exists(Path.Combine(Root(), "src", "Momoka.Shell", "ViewModels", name)), $"缺少 {name}");
            }
        });
        Test("开发结构：媒体库字母栏标明四端分工、计数入口与可复跑的失败恢复检查", () =>
        {
            var docs = Path.Combine(Root(), "docs");
            var matrix = File.ReadLines(Path.Combine(docs, "后端能力矩阵.md"))
                .Single(line => line.StartsWith("| 媒体库字母栏 |", StringComparison.Ordinal)).Split('|');
            Assert.Contains("跳转", matrix[2]);
            Assert.Contains("精准筛选", matrix[3]);
            Assert.Contains("隐藏", matrix[4]);
            Assert.Contains("firstCharacter", matrix[5]);
            var overview = File.ReadAllText(Path.Combine(docs, "架构总览.md"));
            Assert.Contains("GetAlphaCountAsync", overview);
            Assert.Contains("../GLOSSARY.md#媒体库字母跳转", overview);
            Assert.Contains("../src/Momoka.Shell/ViewModels/LibraryViewModel.Sort.cs", overview);
            Assert.Contains("../src/Momoka.Shell/ViewModels/LibraryViewModel.Plex.cs", overview);
            Assert.Contains("## 媒体库字母跳转", File.ReadAllText(Path.Combine(Root(), "GLOSSARY.md")));
            var guide = File.ReadAllText(Path.Combine(docs, "开发与验证.md"));
            Assert.Contains("library-deep-return-fixture $shell $tree", guide);
            Assert.Contains("library-alpha-failure-760-screen.png", guide);
            Assert.Contains("library-alpha-retry-760-screen.png", guide);
        });
        Test("开发结构：播放底栏菜单的归属处理器与源码入口一致", () =>
        {
            var root = Root();
            var overview = File.ReadAllText(Path.Combine(root, "docs", "架构总览.md"));
            Assert.Contains("../GLOSSARY.md#播放底栏菜单", overview);
            Assert.Contains("PlayerPage.MenuInput.cs", File.ReadAllText(Path.Combine(root, "docs", "源码结构.md")));
        });

        Test("开发结构：设置暂停保存的入口说明区分重启与重试", () =>
        {
            var root = Root();
            var overview = File.ReadAllText(Path.Combine(root, "docs", "架构总览.md"));
            Assert.Contains("../GLOSSARY.md#设置暂停保存", overview);
            Assert.Contains("SettingsStore.SavePause", overview);
            Assert.Contains("## 设置暂停保存", File.ReadAllText(Path.Combine(root, "GLOSSARY.md")));
            Assert.Contains("收起重试按钮", File.ReadAllText(Path.Combine(root, "docs", "前端一致性.md")));
        });

        Test("开发结构：Plex 媒体库目录能从架构总览追到术语、会话和刷新规则", () =>
        {
            var root = Root();
            var overview = File.ReadAllText(Path.Combine(root, "docs", "架构总览.md"));
            Assert.Contains("../GLOSSARY.md#plex-媒体库目录", overview);
            Assert.Contains("../src/Momoka.Core/Emby/BrowseSnapshotStore.cs", overview);
            Assert.Contains("../src/Momoka.Shell/ViewModels/BrowseSnapshotKeys.cs", overview);
            Assert.Contains("按账号、登录代次和权限版本逐来源核对", overview);
            Assert.Contains("../src/Momoka.Core/Plex/PlexBackendPort.cs", overview);
            Assert.Contains(nameof(Momoka.Emby.IMediaBackendAdapter), overview);
            Assert.Contains(nameof(Momoka.Plex.PlexMediaAdapter), overview);
            Assert.Contains("../src/Momoka.Core/Plex/PlexMediaAdapter.Library.cs", overview);
            var glossary = File.ReadAllText(Path.Combine(root, "GLOSSARY.md"));
            Assert.Contains("## Plex 媒体库目录", glossary);
            Assert.Contains("媒体类型、筛选字段和排序方式", glossary);
        });
        Test("开发结构：MoviePilot 作品订阅能从架构总览追到匹配实现、术语和回读规则", () =>
        {
            var root = Root();
            var overview = File.ReadAllText(Path.Combine(root, "docs", "架构总览.md"));
            Assert.Contains("../GLOSSARY.md#moviepilot-作品订阅", overview);
            Assert.Contains("../src/Momoka.Core/MoviePilot/MoviePilotMediaSubscriptions.cs", overview);
            var glossary = File.ReadAllText(Path.Combine(root, "GLOSSARY.md"));
            Assert.Contains("## MoviePilot 作品订阅", glossary);
            Assert.Contains("docs/MoviePilot订阅.md#订阅与详情", glossary);
            var guide = File.ReadAllText(Path.Combine(root, "docs", "MoviePilot订阅.md"));
            Assert.Contains("按当前剧集组去重计季", guide);
            Assert.Contains("原编号消失后只接受唯一替代", guide);
        });
        Test("开发结构：MoviePilot 订阅文件统计能追到入库口径与详情筛选行为", () =>
        {
            var root = Root();
            var overview = File.ReadAllText(Path.Combine(root, "docs", "架构总览.md"));
            Assert.Contains("../GLOSSARY.md#moviepilot-订阅文件统计", overview);
            Assert.Contains("../GLOSSARY.md#moviepilot-订阅详情头图", overview);
            Assert.Contains("../src/Momoka.Core/MoviePilot/MoviePilotSubscription.cs", overview);
            Assert.Contains("../src/Momoka.Shell/ViewModels/MoviePilotSubscriptionsViewModel.cs", overview);
            Assert.Contains("保留整季统计和原有的可播目标", overview);
            var glossary = File.ReadAllText(Path.Combine(root, "GLOSSARY.md"));
            Assert.Contains("## MoviePilot 订阅文件统计", glossary);
            Assert.Contains("待入库与缺集合计为未入库", glossary);
            Assert.Contains("docs/MoviePilot订阅.md#入库与缺集", glossary);
        });
        Test("开发结构：原整理记录复核能从架构总览追到实现、术语和分批提交说明", () =>
        {
            var root = Root();
            var overview = File.ReadAllText(Path.Combine(root, "docs", "架构总览.md"));
            Assert.Contains("../GLOSSARY.md#原整理记录复核", overview);
            Assert.Contains("../GLOSSARY.md#moviepilot-软链接引用", overview);
            Assert.Contains("../src/Momoka.Core/MoviePilot/MoviePilotTransferHistory.cs", overview);
            var glossary = File.ReadAllText(Path.Combine(root, "GLOSSARY.md"));
            Assert.Contains("docs/MoviePilot订阅.md#剧资源重新整理", glossary);
            Assert.Contains("## MoviePilot 软链接引用", glossary);
            Assert.Contains("同时核对存储和路径", glossary);
            Assert.Contains("存储按 MoviePilot 存储列表解析到具体实例", glossary);
            Assert.Contains("不加载完整表单选项", overview);
            var guide = File.ReadAllText(Path.Combine(root, "docs", "MoviePilot订阅.md"));
            Assert.Contains("原整理记录复核", guide);
            Assert.Contains("第一项的回执会保留", guide);
            Assert.Contains("仅删除记录时不查文件引用", guide);
            Assert.Contains("同一本地目标的重复记录", guide);
            Assert.Contains("实例编号精确匹配优先", guide);
            Assert.Contains("不为此请求媒体库目录、媒体来源或全局设置", guide);
            var receiptGuide = File.ReadAllText(Path.Combine(root, "tests", "Momoka.Tests", "README.md"));
            Assert.Contains("../../GLOSSARY.md#moviepilot-软链接引用", receiptGuide);
            Assert.Contains("写入和重扫次数都为零", receiptGuide);
            Assert.Contains("读取存储选项失败、期间取消或连接改变均整批零写入", receiptGuide);
            var confirmation = File.ReadAllText(Path.Combine(root, "tests", "Momoka.AniBtConfirmationTests", "README.md"));
            Assert.Contains("../Momoka.Tests/README.md#anibt-整理回执专项r-038", confirmation);
        });
        Test("开发结构：架构、前端和动效文档入口与当前实现一致", () =>
        {
            var docs = Path.Combine(Root(), "docs");
            var overview = File.ReadAllText(Path.Combine(docs, "架构总览.md"));
            Assert.Contains("SettingsViewModel.Categories.cs", overview);
            Assert.Contains("[SettingsMigration.FromStrictJson](../src/Momoka.Core/Configuration/SettingsMigration.cs)", overview);
            Assert.Contains("至少一项可恢复偏好", overview);
            Assert.Contains("本机主文件、常规备份和旧版恢复副本", overview);
            Assert.Contains("ShellPrefs.CarouselDwellChanged", overview);
            var settingsGuide = File.ReadAllText(Path.Combine(Root(), ".claude", "skills", "momoka-verification", "features", "settings-search.md"));
            var probe = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "ShellNavigationProbe.Settings.cs"));
            foreach (var scenario in new[] { "read-blocked", "backup-error", "restore-invalid", "restore-confirm" })
            {
                var capture = $"settings-{scenario}-screen.png";
                Assert.Contains(capture, settingsGuide);
                Assert.Contains(capture, probe);
            }
            Assert.Contains("await SaveProbeScreenAsync(\"settings-restore-confirm-screen.png\", PopupContaining(dialog));", probe);
            Assert.Contains("[媒体卡菜单](../src/Momoka.Core/Emby/ItemMenu.cs)", overview);
            Assert.Contains("[MoviePilotService.SearchRequest](../src/Momoka.Core/MoviePilot/MoviePilotService.cs)", overview);
            Assert.Contains("[字幕搜索](../src/Momoka.Core/MoviePilot/MoviePilotSubtitle.cs)", overview);
            Assert.Contains("IsCurrentSession", overview);
            Assert.Contains("EgStoreControlBrush", overview);
            Assert.False(overview.Contains("SettingsViewModel.CardCategories](../src/Momoka.Shell/ViewModels/SettingsViewModel.cs",
                StringComparison.Ordinal), "设置分类不能继续链接拆分前的主文件");
            Assert.False(overview.Contains("固定薄白面", StringComparison.Ordinal), "商店模式不能写成固定白面");

            var frontend = File.ReadAllText(Path.Combine(docs, "前端一致性.md"));
            Assert.Contains("首行中线进入背景图底部 10% 边缘渐变带", frontend);
            Assert.Contains("921.6 DIP（1024 的 90%）", frontend);
            Assert.Contains("-Section detail-layout", File.ReadAllText(Path.Combine(docs, "开发与验证.md")));
            Assert.Contains("飞牛隐藏", frontend);
            Assert.Contains("本机整理.md", frontend);
            Assert.False(frontend.Contains("| 本地媒体与本地库 |", StringComparison.Ordinal),
                "已退役的本机整理不能继续作为现行页面家族");

            var motion = File.ReadAllText(Path.Combine(docs, "WinUI动效施工文档.md"));
            Assert.Contains("ShellPage.SidebarMotion.cs", motion);
            Assert.False(motion.Contains("约 1541", StringComparison.Ordinal), "动效入口不能依赖漂移的行号");
        });
        Test("开发结构：文档总入口为架构总览，常驻入口都指向它", () =>
        {
            var overview = Path.Combine(Root(), "docs", "架构总览.md");
            Assert.True(File.Exists(overview), "缺少 docs/架构总览.md");
            Assert.Equal("# Momoka 架构总览", File.ReadLines(overview).FirstOrDefault() ?? "");
            Assert.False(File.Exists(Path.Combine(Root(), "docs", "技术文档.md")), "旧入口 docs/技术文档.md 仍存在");
            foreach (var entry in new[]
            {
                "README.md", "README_EN.md", "CONTRIBUTING.md",
                Path.Combine("docs", "开发与验证.md"), Path.Combine("docs", "前端一致性.md"),
                Path.Combine("docs", "rules", "协作与文档.md")
            })
            {
                var text = File.ReadAllText(Path.Combine(Root(), entry));
                Assert.True(text.Contains("架构总览.md", StringComparison.Ordinal), $"{entry} 未链接架构总览");
                Assert.False(text.Contains("技术文档.md", StringComparison.Ordinal), $"{entry} 仍在引用旧路径 技术文档.md");
            }
        });
        static string ProofSkill() => File.ReadAllText(Path.Combine(Root(), ".claude", "skills", "momoka-runtime-proof", "SKILL.md"));
        Test("开发结构：实跑取证区分测试、展示、输入和性能对照", () =>
        {
            var skill = ProofSkill();
            Assert.Contains("测试报告只证明", skill);
            Assert.Contains("只证明所见内容", skill);
            Assert.Contains("独立预期", skill);
            Assert.Contains("目标窗口收到输入", skill);
            Assert.Contains("重复测量", skill);
            Assert.Contains("单次差值", skill);
            Assert.DoesNotContain("这台机器注不进鼠标事件", skill);
            Assert.DoesNotContain("数据对、排版对", skill);
            Assert.DoesNotContain("同一场景连跑两次的差值就是噪声下限", skill);
        });
        Test("开发结构：实跑取证保留预检和功能地图入口，提醒核对证据文件", () =>
        {
            var skill = ProofSkill();
            Assert.DoesNotContain("少一个就算这条取证失败", skill);
            Assert.Contains("逐项核对", skill);
            foreach (var entry in new[] { "-Doctor", "-Plan", "-Compare", "-KeepOpen", "screen.png", "manifest.json" })
                Assert.Contains(entry, skill);
            foreach (var link in new[] { "](features/README.md)", "](../../../docs/开发与验证.md#实跑取证截图与启动数字)" })
                Assert.Equal(1, skill.Split(link, StringSplitOptions.None).Length - 1, link);
        });
    }

    // 跳过整行与块注释，并去掉行尾注释；用于统计源码里真正参与判断的后端产品标识。
    private static IEnumerable<(int Number, string Code)> CodeLines(string file)
    {
        var inBlock = false;
        var lines = File.ReadAllLines(file);
        for (var index = 0; index < lines.Length; index++)
        {
            var trimmed = lines[index].Trim();
            if (inBlock)
            {
                if (trimmed.Contains("*/", StringComparison.Ordinal)) inBlock = false;
                continue;
            }
            if (trimmed.StartsWith("/*", StringComparison.Ordinal))
            {
                if (!trimmed.Contains("*/", StringComparison.Ordinal)) inBlock = true;
                continue;
            }
            if (trimmed.StartsWith("//", StringComparison.Ordinal) || trimmed.StartsWith("*", StringComparison.Ordinal)) continue;
            var comment = trimmed.IndexOf("//", StringComparison.Ordinal);
            yield return (index + 1, comment >= 0 ? trimmed[..comment] : trimmed);
        }
    }

    private static string[] FamilyFiles(string name, string folder) =>
        Directory.GetFiles(Path.Combine(Root(), "src", "Momoka.Shell", folder), "*.cs")
            .Where(path =>
            {
                var stem = Path.GetFileNameWithoutExtension(path);
                return stem == name || stem.StartsWith(name + ".", StringComparison.Ordinal);
            })
            .ToArray();

    private static IEnumerable<string> BacktickedPaths(string text)
    {
        foreach (var line in text.Split('\n'))
        {
            var index = 0;
            while ((index = line.IndexOf('`', index)) >= 0)
            {
                var end = line.IndexOf('`', index + 1);
                if (end < 0) break;
                var value = line[(index + 1)..end];
                index = end + 1;
                if (value.StartsWith("src/", StringComparison.Ordinal)
                    || value.StartsWith("tests/", StringComparison.Ordinal)
                    || value.StartsWith("tools/", StringComparison.Ordinal)
                    || value.StartsWith("assets/", StringComparison.Ordinal)
                    || value.StartsWith("docs/", StringComparison.Ordinal))
                    yield return value;
            }
        }
    }

    private static string Root()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) return directory.FullName;
        throw new DirectoryNotFoundException("未找到当前 Momoka 工作树");
    }
}
