using Momoka.Infrastructure;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>
/// 命令行上那几个开关怎么读. 整套验证工具都吊在这三个函数上 —— 截图、自检、逐页拍照、换主题拍一张，每一条
/// 命令都先经过它们。读错一个字，看到的就是「开关没生效」，而那时人多半会去改被验的那一头。
/// <para>
/// 偏偏最容易读错的几种写法在屏上一次也碰不到：值没给而下一个词是另一个开关、等号后面空着、斜杠起头的老写法。
/// </para>
/// </summary>
internal static class StartupArgsTests
{
    public static void Register()
    {
        Test("章节预览指针只接收独立匿名主屏，拒绝混选、编号屏和播放", () =>
        {
            string[] args = ["--probe-shell", "--probe-section", "chapter-pointer,CHAPTER-POINTER", "--screen=-2"];
            StartupArgs.ValidateShellProbe(args);
            var selected = StartupArgs.ShellProbeSectionFilter(args)!;
            Assert.True(selected.SetEquals(["chapter-pointer"]));
            Assert.True(ShellProbeSections.AllowsPointer(selected));
            Assert.Equal(1, ShellProbeSections.All.Count(item => item == "chapter-pointer"));
            Assert.Equal("chapter-pointer", ShellProbeSections.CaseSection(selected, "chapter-pointer", requiresPointer: true));
            Assert.Throws<ArgumentException>(() => StartupArgs.ValidateShellProbe([.. args, "--play"]));
            Assert.Throws<ArgumentException>(() => StartupArgs.ValidateShellProbe(args[..^1]));
            Assert.Throws<ArgumentException>(() => StartupArgs.ValidateShellProbe([.. args[..^1], "--screen=1"]));
            foreach (var other in new[] { "playback", "micro-motion", "library", "wall-pointer" })
            {
                string[] mixed = ["--probe-shell", "--probe-section", "CHAPTER-POINTER," + other, "--screen=-2"];
                Assert.Throws<ArgumentException>(() => StartupArgs.ValidateShellProbe(mixed));
                Assert.Throws<ArgumentException>(() => StartupArgs.ShellProbeSectionFilter(mixed));
                Assert.False(ShellProbeSections.AllowsPointer(new HashSet<string> { "chapter-pointer", other }));
            }
            Assert.False(ShellProbeSections.AllowsPointer(new HashSet<string> { "playback" }));
            Assert.False(ShellProbeSections.AllowsPointer(new HashSet<string> { "micro-motion" }));
        });
        Test("快捷键探针保留独立归属并允许安全初始聚焦，拒绝真实播放与章节指针混选", () =>
        {
            string[] args = ["--probe-shell", "--probe-section", "SHORTCUTS,shortcuts", "--screen=-2"];
            StartupArgs.ValidateShellProbe(args);
            var selected = StartupArgs.ShellProbeSectionFilter(args)!;
            Assert.True(selected.SetEquals([ShellProbeSections.Shortcuts]));
            Assert.True(ShellProbeSections.AllowsPointer(selected));
            Assert.Equal(1, ShellProbeSections.All.Count(section => section == ShellProbeSections.Shortcuts));
            Assert.Equal(ShellProbeSections.Shortcuts, ShellProbeSections.CaseSection(selected, ShellProbeSections.Shortcuts, requiresPointer: true));
            Assert.Throws<ArgumentException>(() => StartupArgs.ValidateShellProbe([.. args, "--play"]));
            foreach (var other in new[] { ShellProbeSections.Settings, ShellProbeSections.Playback })
                Assert.False(ShellProbeSections.AllowsPointer(new HashSet<string> { other }));
            string[] mixed = ["--probe-shell", "--probe-section", "chapter-pointer,shortcuts", "--screen=-2"];
            Assert.Throws<ArgumentException>(() => StartupArgs.ValidateShellProbe(mixed));
            Assert.Throws<ArgumentException>(() => StartupArgs.ShellProbeSectionFilter(mixed));
            Assert.False(ShellProbeSections.AllowsPointer(new HashSet<string> { ShellProbeSections.ChapterPointer, ShellProbeSections.Shortcuts }));
        });
        foreach (var name in new[] { "poster-press", "sidebar-pointer", "wall-pointer" })
            Test($"{name} 只在主屏单项与媒体库全流程接收指针，不混入无输入分区", () =>
            {
                string[] args = ["--probe-shell", "--probe-section", name.ToUpperInvariant() + "," + name, "--screen=-2"];
                StartupArgs.ValidateShellProbe(args);
                var selected = StartupArgs.ShellProbeSectionFilter(args)!;
                Assert.True(selected.SetEquals([name]));
                Assert.Equal(1, ShellProbeSections.All.Count(section => section == name));
                foreach (var other in new[] { "poster-press", "sidebar-pointer", "wall-pointer" }.Where(x => x != name))
                    Assert.False(selected.Contains(ShellProbeSections.CaseSection(selected, other, requiresPointer: true)!));
                Assert.True(ShellProbeSections.AllowsPointer(selected));
                Assert.Equal(name, ShellProbeSections.CaseSection(selected, name, requiresPointer: true));
                Assert.Equal("library", ShellProbeSections.CaseSection(null, name, requiresPointer: true));
                foreach (var scope in new[] { "library", "library," + name, "library-controls", "preview-layout" })
                {
                    var set = StartupArgs.ShellProbeSectionFilter(["--probe-shell", "--probe-section", scope])!;
                    Assert.Equal("library", ShellProbeSections.CaseSection(set, name, requiresPointer: true));
                    Assert.Equal(set.Contains("library"), ShellProbeSections.AllowsPointer(set));
                }
                Assert.Throws<ArgumentException>(() => StartupArgs.ValidateShellProbe([.. args, "--play"]));
            });
        Test("界面复验：专用主屏分区可独立点名，不带真实指针且禁止混入起播", () =>
        {
            foreach (var name in new[] { "performance-rows", "motion-rows", "performance-volume", "motion-volume", "performance-posters", "motion-posters", "motion-preferences", "library-return", "filter-return", "preview-layout", "design-tokens", "more-forms", "selection-surfaces", "selection-hosts" })
            {
                string[] args = ["--probe-shell", "--probe-section", name + "," + name.ToUpperInvariant(), "--screen=-2"];
                StartupArgs.ValidateShellProbe(args);
                var selected = StartupArgs.ShellProbeSectionFilter(args)!;
                Assert.True(selected.SetEquals([name]));
                Assert.Equal(1, ShellProbeSections.All.Count(section => section == name));
                Assert.False(ShellProbeSections.AllowsPointer(selected));
                Assert.Throws<ArgumentException>(() => StartupArgs.ValidateShellProbe([.. args, "--play"]));
                Assert.Throws<ArgumentException>(() => StartupArgs.ShellProbeSectionFilter(["--probe-shell", "--probe-section", name + "-invalid"]));
            }
        });
        Test("性能旅程：独立显式选择、分区去重、拒绝播放与非法区域，运行说明和回执一致", () =>
        {
            string[] args = ["--probe-shell", "--probe-section", "performance-journey,PERFORMANCE-JOURNEY", "--screen=-2"];
            StartupArgs.ValidateShellProbe(args);
            var selected = StartupArgs.ShellProbeSectionFilter(args)!;
            Assert.True(selected.SetEquals([ShellProbeSections.Journey]));
            Assert.False(ShellProbeSections.AllowsPointer(selected));
            Assert.Equal(1, ShellProbeSections.All.Count(section => section == ShellProbeSections.Journey));
            Assert.Throws<ArgumentException>(() => StartupArgs.ValidateShellProbe([.. args, "--play"]));
            Assert.Throws<ArgumentException>(() => StartupArgs.ShellProbeSectionFilter(
                ["--probe-shell", "--probe-section", "performance-journey,invalid"]));
            var root = AppContext.BaseDirectory;
            while (!File.Exists(Path.Combine(root, "Momoka.sln")))
                root = Directory.GetParent(root)?.FullName ?? throw new InvalidOperationException("找不到当前树");
            var guide = File.ReadAllText(Path.Combine(root, "docs/开发与验证.md"));
            Assert.Contains("-Section performance-journey -Strict -CopyScreenshots", guide);
            Assert.Contains("performance-journey.json", guide);
            Assert.Contains("MOMOKA_JOURNEY_SCREENS=1", guide);
            Assert.Contains("MOMOKA_STARTUP_FRAMES=1", guide);
            Assert.Contains("tools/prove.ps1 -Scenario home -Exe $probeExe", guide);
            foreach (var field in new[] { "ageAtStartMs", "launchFirst", "launchFull", "start-returned", "uiJitMs", "uiMethods", "onlineSources", "directorySources" })
                Assert.Contains(field, guide);
            var observer = File.ReadAllText(Path.Combine(root, "src/Momoka.Shell/ShellNavigationProbe.HomeStartup.cs"));
            Assert.Contains("PerformanceProbeRules.SourceCounts", observer);
            Assert.DoesNotContain(".ServerName", observer);
            Assert.DoesNotContain(".UserName", observer);
            Assert.Contains("process.StartTime.ToUniversalTime()", observer);
            Assert.Contains("CompositionTarget.Rendered -= Rendered", observer);
            Assert.Contains("shell.Unloaded -= Unloaded", observer);
            Assert.DoesNotContain(".Item.Id", observer);
            Assert.DoesNotContain(".Title", observer);
            Assert.DoesNotContain("RequestPoster", observer);
        });
        Test("定长滚动和离树回收：显式分区、拒绝起播、可分别运行且有独立回执", () =>
        {
            var root = AppContext.BaseDirectory;
            while (!File.Exists(Path.Combine(root, "Momoka.sln")))
                root = Directory.GetParent(root)?.FullName ?? throw new InvalidOperationException("找不到当前树");
            var guide = File.ReadAllText(Path.Combine(root, "docs/开发与验证.md"));
            foreach (var section in new[] { ShellProbeSections.Scroll, ShellProbeSections.Lifetime })
            {
                string[] args = ["--probe-shell", "--probe-section", section, "--screen=-2"];
                StartupArgs.ValidateShellProbe(args);
                Assert.True(StartupArgs.ShellProbeSectionFilter(args)!.SetEquals([section]));
                Assert.False(ShellProbeSections.AllowsPointer(StartupArgs.ShellProbeSectionFilter(args)));
                Assert.Throws<ArgumentException>(() => StartupArgs.ValidateShellProbe([.. args, "--play"]));
                Assert.Contains("-Section " + section + " -Strict", guide);
            }
            Assert.Contains("performance-lifetime.json", guide);
            Assert.Contains("attachedAfterEviction", guide);
            Assert.Contains("焦点交接前后", guide);
            Assert.Contains("performance-detail-scroll.json", guide);
        });
        Test("设置滚动探针：独立分区、大小写去重与匿名播放互斥", () =>
        {
            string[] args = ["--probe-shell", "--probe-section", "settings-scroll,SETTINGS-SCROLL", "--screen=-2"];
            StartupArgs.ValidateShellProbe(args);
            var selected = StartupArgs.ShellProbeSectionFilter(args)!;
            Assert.True(selected.SetEquals([ShellProbeSections.SettingsScroll]));
            Assert.Equal(1, ShellProbeSections.All.Count(section => section == ShellProbeSections.SettingsScroll));
            Assert.False(ShellProbeSections.AllowsPointer(selected));
            Assert.False(selected.Contains(ShellProbeSections.Settings));
            Assert.False(selected.Contains(ShellProbeSections.Performance));
            Assert.Throws<ArgumentException>(() => StartupArgs.ValidateShellProbe([.. args, "--play"]));
            Assert.Throws<ArgumentException>(() => StartupArgs.ShellProbeSectionFilter(
                ["--probe-shell", "--probe-section", "settings-scroll,invalid"]));
            var root = AppContext.BaseDirectory;
            while (!File.Exists(Path.Combine(root, "Momoka.sln")))
                root = Directory.GetParent(root)?.FullName ?? throw new InvalidOperationException("找不到当前树");
            var runner = File.ReadAllText(Path.Combine(root, "src/Momoka.Shell/ShellNavigationProbe.cs"));
            Assert.Contains("PerformanceSettingsScrollAsync, 120, section: ShellProbeSections.SettingsScroll", runner);
            var gate = File.ReadAllText(Path.Combine(root, "tools/probe-gate.ps1"));
            Assert.Contains("'settings-scroll'", gate);
            var guide = File.ReadAllText(Path.Combine(root, "docs/开发与验证.md"));
            Assert.Contains("-Section settings-scroll -Strict -CopyScreenshots", guide);
            Assert.Contains("performance-settings-scroll.json", guide);
        });
        Test("海报与飞牛窄分区：单独运行真实控件，父子同选复用原入口，拒绝播放和未知值", () =>
        {
            var root = AppContext.BaseDirectory;
            while (!File.Exists(Path.Combine(root, "Momoka.sln")))
                root = Directory.GetParent(root)?.FullName ?? throw new InvalidOperationException("找不到当前树");
            var runner = File.ReadAllText(Path.Combine(root, "src/Momoka.Shell/ShellNavigationProbe.cs"));
            var poster = File.ReadAllText(Path.Combine(root, "src/Momoka.Shell/ShellNavigationProbe.PosterMoviePilot.cs"));
            var gate = File.ReadAllText(Path.Combine(root, "tools/probe-gate.ps1"));
            var guide = File.ReadAllText(Path.Combine(root, "docs/开发与验证.md"));
            foreach (var (name, child, parent) in new[] { ("poster-contrast", "PosterContrast", "MoviePilotClientFeatures"),
                ("fnnas-episode-tabs", "FnNasEpisodeTabs", "Metadata") })
            {
                string[] args = ["--probe-shell", "--probe-section", name + "," + name.ToUpperInvariant(), "--screen=-2"];
                StartupArgs.ValidateShellProbe(args);
                var selected = StartupArgs.ShellProbeSectionFilter(args)!;
                Assert.True(selected.SetEquals([name]));
                Assert.False(ShellProbeSections.AllowsPointer(selected));
                Assert.Equal(1, ShellProbeSections.All.Count(item => item == name));
                Assert.Throws<ArgumentException>(() => StartupArgs.ValidateShellProbe([.. args, "--play"]));
                Assert.Throws<ArgumentException>(() => StartupArgs.ShellProbeSectionFilter(["--probe-shell", "--probe-section", name + ",invalid"]));
                Assert.Contains($"selected.Contains(ShellProbeSections.{child}) && !selected.Contains(ShellProbeSections.{parent})", runner);
                Assert.Contains($"'{name}'", gate);
                Assert.Contains($"-Section {name} -Strict -CopyScreenshots", guide);
            }
            foreach (var part in new[] { "PosterContrastSearchAsync", "PosterContrastCardsAsync", "FnNasEpisodeTabsAsync" }) Assert.Contains(part, runner);
            foreach (var check in new[] { "CheckPosterScrimsAsync(tag, fixture)", "CheckMediaBadgesAsync(tag)" })
                Assert.Equal(2, poster.Split(check).Length - 1);
            Assert.Contains("await CheckEpisodeTabsAsync(tag)", poster);
            Assert.Contains("await CheckEpisodeTabsAsync(tag)", File.ReadAllText(Path.Combine(root, "src/Momoka.Shell/ShellNavigationProbe.PosterDialogs.cs")));
        });
        Test("统一页签探针：复用各库、日历和弹幕控件，拒绝真实播放和错误分区", () =>
        {
            string[] args = ["--probe-shell", "--probe-section", "PAGE-TABS,page-tabs", "--screen=-2"];
            StartupArgs.ValidateShellProbe(args);
            var selected = StartupArgs.ShellProbeSectionFilter(args)!;
            Assert.True(selected.SetEquals([ShellProbeSections.PageTabs]));
            Assert.False(ShellProbeSections.AllowsPointer(selected));
            Assert.Throws<ArgumentException>(() => StartupArgs.ValidateShellProbe([.. args, "--play"]));
            Assert.Throws<ArgumentException>(() => StartupArgs.ShellProbeSectionFilter(["--probe-shell", "--probe-section", "page-tabs,unknown"]));
            var root = AppContext.BaseDirectory;
            while (!File.Exists(Path.Combine(root, "Momoka.sln")))
                root = Directory.GetParent(root)?.FullName ?? throw new InvalidOperationException("找不到当前树");
            var runner = File.ReadAllText(Path.Combine(root, "src/Momoka.Shell/ShellNavigationProbe.cs"));
            foreach (var section in new[] { "Library", "Search", "Calendar", "MoviePilot", "AniBt", "FnNasMenu", "Playback" })
                Assert.Contains("TabSection(ShellProbeSections." + section + ")", runner);
            Assert.Contains("MusicLibraryOrderAsync, 60, TabSection(section)", File.ReadAllText(Path.Combine(root, "src/Momoka.Shell/ShellNavigationProbe.Music.cs")));
            Assert.Contains("-Section page-tabs -Strict -CopyScreenshots", File.ReadAllText(Path.Combine(root, "docs/开发与验证.md")));
        });
        Test("定向控件探针：复用原分区，保留系统输入用例归属与完整分区行为", () =>
        {
            foreach (var (parent, controls) in new[] { (ShellProbeSections.Library, "library-controls"),
                (ShellProbeSections.Music, "music-controls"), (ShellProbeSections.DetailCards, "detail-layout") })
            {
                string[] args = ["--probe-shell", "--probe-section", controls, "--screen=-2"];
                StartupArgs.ValidateShellProbe(args);
                var selected = StartupArgs.ShellProbeSectionFilter(args)!;
                Assert.True(selected.SetEquals([controls]));
                Assert.False(ShellProbeSections.AllowsPointer(selected));
                Assert.Equal(controls, ShellProbeSections.CaseSection(selected, parent, requiresPointer: false));
                Assert.Equal(parent, ShellProbeSections.CaseSection(selected, parent, requiresPointer: true));
                Assert.Equal(parent, ShellProbeSections.CaseSection(null, parent, requiresPointer: false));
                Assert.Equal(null, ShellProbeSections.CaseSection(selected, null, requiresPointer: false));
                var both = new HashSet<string> { parent, controls };
                Assert.True(ShellProbeSections.AllowsPointer(both));
                Assert.Equal(parent, ShellProbeSections.CaseSection(both, parent, requiresPointer: false));
                Assert.Throws<ArgumentException>(() => StartupArgs.ValidateShellProbe([.. args, "--play"]));
            }
            Assert.False(ShellProbeSections.AllowsPointer(new HashSet<string> { "library-paging", "music-layout", "shell", "playback" }));
            Assert.True(ShellProbeSections.AllowsPointer(null));
            Assert.True(ShellProbeSections.AllowsPointer(new HashSet<string> { "detail-cards" }));
        });
        Test("副屏人物布局与搜索状态可单选、合选，原分区和全量保留所有用例", () =>
        {
            string[] args = ["--probe-shell", "--probe-section", "PERSON-LAYOUT,search-state,person-layout", "--screen=-2"];
            StartupArgs.ValidateShellProbe(args);
            var combined = StartupArgs.ShellProbeSectionFilter(args)!;
            Assert.True(combined.SetEquals(["person-layout", "search-state"]));
            Assert.False(ShellProbeSections.AllowsPointer(combined));
            Assert.Throws<ArgumentException>(() => StartupArgs.ValidateShellProbe([.. args, "--play"]));
            Assert.Throws<ArgumentException>(() => StartupArgs.ValidateShellProbe(
                ["--probe-shell", "--probe-section", "search-state,search-preview"]));
            var full = StartupArgs.ShellProbeSectionFilter(["--probe-shell"]);
            Assert.True(full is null);
            foreach (var (parent, subset) in new[] { (ShellProbeSections.Person, ShellProbeSections.PersonLayout),
                (ShellProbeSections.Search, ShellProbeSections.SearchState) })
            {
                var single = StartupArgs.ShellProbeSectionFilter(["--probe-shell", "--probe-section", subset])!;
                var original = StartupArgs.ShellProbeSectionFilter(["--probe-shell", "--probe-section", parent])!;
                var both = StartupArgs.ShellProbeSectionFilter(["--probe-shell", "--probe-section", $"{parent},{subset}"])!;
                Assert.Equal(parent, ShellProbeSections.CaseSection(full, subset, false));
                Assert.Equal(parent, ShellProbeSections.CaseSection(original, subset, false));
                Assert.Equal(subset, ShellProbeSections.CaseSection(single, subset, false));
                Assert.Equal(subset, ShellProbeSections.CaseSection(combined, subset, false));
                Assert.Equal(subset, ShellProbeSections.CaseSection(both, subset, false));
                Assert.Equal(parent, ShellProbeSections.CaseSection(combined, parent, false));
                Assert.Equal(parent, ShellProbeSections.CaseSection(combined, subset, true));
            }
        });
        Test("副屏子分区仅标记人物布局和六项搜索状态，不重复注册原用例", () =>
        {
            var root = AppContext.BaseDirectory;
            while (!File.Exists(Path.Combine(root, "Momoka.sln")))
                root = Directory.GetParent(root)?.FullName ?? throw new InvalidOperationException("找不到当前树");
            var runner = File.ReadAllLines(Path.Combine(root, "src/Momoka.Shell/ShellNavigationProbe.cs"));
            CheckCases(nameof(ShellProbeSections.PersonLayout), "PersonPageAsync");
            CheckCases(nameof(ShellProbeSections.SearchState), "ResumeQueryAsync", "PagingFailureAsync", "PagingCancelAsync",
                "QueryFailureAsync", "SearchStateAsync", "JumpCancelAsync");

            void CheckCases(string section, params string[] methods)
            {
                var marker = $"section: ShellProbeSections.{section}";
                Assert.Equal(methods.Length, runner.Count(line => line.Contains(marker, StringComparison.Ordinal)));
                foreach (var method in methods)
                    Assert.Contains(marker, runner.Single(line => line.Contains($", {method},", StringComparison.Ordinal)));
            }
        });
        Test("媒体库分页探针：定向运行与完整媒体库可区分，拒绝混入真实播放", () =>
        {
            string[] args = ["--probe-shell", "--probe-section", "LIBRARY-PAGING", "--screen=-2"];
            StartupArgs.ValidateShellProbe(args);
            Assert.True(StartupArgs.ShellProbeSectionFilter(args)!.SetEquals([ShellProbeSections.LibraryPaging]));
            Assert.Throws<ArgumentException>(() => StartupArgs.ValidateShellProbe([.. args, "--play"]));
            Assert.Throws<ArgumentException>(() => StartupArgs.ValidateShellProbe([.. args, "--probe-section", "library"]));
        });
        Test("MoviePilot 资源探针：独立分区保留匿名运行与播放互斥", () =>
        {
            Assert.True(ShellProbeSections.All.Contains(ShellProbeSections.MoviePilotResources));
            Assert.True(StartupArgs.ShellProbeSectionFilter(["--probe-shell", "--probe-section", "moviepilot-resources"])!
                .SetEquals([ShellProbeSections.MoviePilotResources]));
            StartupArgs.ValidateShellProbe(["--probe-shell", "--probe-section", "moviepilot-resources", "--screen=-2"]);
            Assert.Throws<ArgumentException>(() => StartupArgs.ValidateShellProbe(
                ["--probe-shell", "--probe-section", "moviepilot-resources", "--play"]));
        });
        Test("MoviePilot 详情删除回首页探针：独立匿名分区保留分区与互斥约束", () =>
        {
            const string section = ShellProbeSections.MoviePilotDetailDelete;
            Assert.True(ShellProbeSections.All.Contains(section));
            var args = new[] { "--probe-shell", "--probe-section", section, "--screen=-2" };
            StartupArgs.ValidateShellProbe(args);
            var selected = StartupArgs.ShellProbeSectionFilter(args)!;
            Assert.True(selected.SetEquals([section]));
            Assert.False(ShellProbeSections.AllowsPointer(selected));
            Assert.Equal(section, ShellProbeSections.CaseSection(selected, section, false));
            Assert.Throws<ArgumentException>(() => StartupArgs.ValidateShellProbe([.. args, "--play"]));
        });
        Test("MoviePilot 热门筛选可独立验证，父分区仍包含这项检查", () =>
        {
            const string popular = ShellProbeSections.MoviePilotPopular;
            const string parent = ShellProbeSections.MoviePilot;
            string[] args = ["--probe-shell", "--probe-section", "moviepilot-popular"];
            StartupArgs.ValidateShellProbe(args);
            var selected = StartupArgs.ShellProbeSectionFilter(args)!;
            Assert.True(selected.SetEquals([popular]));
            Assert.False(ShellProbeSections.AllowsPointer(selected));
            Assert.Equal(popular, ShellProbeSections.CaseSection(selected, popular, false));
            Assert.Equal(parent, ShellProbeSections.CaseSection(selected, parent, false));
            Assert.Equal(parent, ShellProbeSections.CaseSection(new HashSet<string> { parent }, popular, false));
            Assert.Throws<ArgumentException>(() => StartupArgs.ValidateShellProbe([.. args, "--play"]));
        });
        Test("MoviePilot 订阅详情探针：隔离页面布局与菜单回归", () =>
        {
            var args = new[] { "--probe-shell", "--probe-section", "moviepilot-subscription-detail", "--screen=-2" };
            StartupArgs.ValidateShellProbe(args);
            Assert.True(ShellProbeSections.IsKnown("MOVIEPILOT-SUBSCRIPTION-DETAIL"));
            Assert.True(ShellProbeSections.All.Contains(ShellProbeSections.MoviePilotSubscriptionDetail));
            var selected = StartupArgs.ShellProbeSectionFilter(args)!;
            const string detail = ShellProbeSections.MoviePilotSubscriptionDetail;
            const string parent = ShellProbeSections.MoviePilot;
            Assert.True(selected.SetEquals([detail]));
            Assert.False(ShellProbeSections.AllowsPointer(selected));
            Assert.Equal(detail, ShellProbeSections.CaseSection(selected, detail, false));
            Assert.Equal(parent, ShellProbeSections.CaseSection(selected, parent, false));
            Assert.Equal(parent, ShellProbeSections.CaseSection(new HashSet<string> { parent }, detail, false));
            Assert.Equal(detail, ShellProbeSections.CaseSection(new HashSet<string> { parent, detail }, detail, false));
            Assert.Equal(detail, ShellProbeSections.CaseSection(null, detail, false));
            Assert.Throws<ArgumentException>(() => StartupArgs.ValidateShellProbe([.. args, "--play"]));
        });
        Test("独占播放探针：两个本地素材单独解析并拒绝正常启动混用", () =>
        {
            Assert.True(StartupArgs.RequestsStandalonePlaybackProbe(["/PROBE-STANDALONE-PLAYBACK=standalone-red.mp4"]));
            var parsed = StartupArgs.ValidateStandalonePlaybackProbe([
                "--probe-standalone-playback", "standalone-red.mp4",
                "--probe-standalone-playback-next=standalone-cyan.mp4"
            ]);
            Assert.Equal("standalone-red.mp4", parsed.FirstFile);
            Assert.Equal("standalone-cyan.mp4", parsed.SecondFile);
            Assert.Throws<ArgumentException>(() => StartupArgs.ValidateStandalonePlaybackProbe([
                "--probe-standalone-playback=standalone-red.mp4",
                "--probe-standalone-playback-next=standalone-cyan.mp4", "--play"
            ]));
            Assert.Throws<ArgumentException>(() => StartupArgs.ValidateStandalonePlaybackProbe([
                "--probe-standalone-playback=standalone-red.mp4"
            ]));
        });
        Test("微动效分区单独运行，和导航动效组合不启用系统指针或真实播放", () =>
        {
            string[] args = ["--probe-shell", "--probe-section", "MICRO-MOTION", "--screen=-2"];
            StartupArgs.ValidateShellProbe(args);
            var selected = StartupArgs.ShellProbeSectionFilter(args)!;
            Assert.True(selected.SetEquals([ShellProbeSections.MicroMotion]));
            Assert.False(ShellProbeSections.AllowsPointer(selected));
            Assert.True(StartupArgs.ShellProbeSectionFilter(["--probe-shell", "--probe-section=motion,micro-motion"])!
                .SetEquals([ShellProbeSections.Motion, ShellProbeSections.MicroMotion]));
            Assert.Throws<ArgumentException>(() => StartupArgs.ValidateShellProbe([.. args, "--play"]));
            Assert.Throws<ArgumentException>(() => StartupArgs.ValidateShellProbe([.. args, "--self-check"]));
        });
        Test("动效探针：分区归一、隐私开关与真实播放组合拒绝", () =>
        {
            Assert.True(ShellProbeSections.All.Contains(ShellProbeSections.Motion));
            Assert.True(StartupArgs.ShellProbeSectionFilter(["--probe-shell", "--probe-section", "MOTION,motion"])!
                .SetEquals([ShellProbeSections.Motion]));
            StartupArgs.ValidateShellProbe(["--probe-shell", "--probe-section", "motion", "--screen", "1"]);
            foreach (var flag in new[] { "--play", "--self-check", "--navigation-timing", "--self-check-data" })
                Assert.Throws<ArgumentException>(() => StartupArgs.ValidateShellProbe(["--probe-shell", "--probe-section", "motion", flag]));
            Assert.Throws<ArgumentException>(() => StartupArgs.ValidateShellProbe(["--probe-shell", "inspect", "--probe-section", "motion"]));
            Assert.Throws<ArgumentException>(() => StartupArgs.ShellProbeSectionFilter(["--probe-shell", "--probe-section", "motion,unknown"]));
        });
        Test("Shell 探针屏幕：主屏负值只认等号形式，0 和 -1 必须拒绝", () =>
        {
            StartupArgs.ValidateShellProbe(["--probe-shell", "--probe-section", "anibt", "--screen=-2"]);
            StartupArgs.ValidateShellProbe(["--probe-shell", "--probe-section", "anibt", "--screen", "1"]);
            Assert.Throws<ArgumentException>(() => StartupArgs.ValidateShellProbe(
                ["--probe-shell", "--probe-section", "anibt", "--screen=-1"]));
            Assert.Throws<ArgumentException>(() => StartupArgs.ValidateShellProbe(
                ["--probe-shell", "--probe-section", "anibt", "--screen=0"]));
            Assert.Throws<ArgumentException>(() => StartupArgs.ValidateShellProbe(
                ["--probe-shell", "--probe-section", "anibt", "--screen", "-2"]));
        });
        Test("飞牛字幕探针：独立分区与错误组合隔离", () =>
        {
            var selected = StartupArgs.ShellProbeSectionFilter(["--probe-shell", "--probe-section", "FNNAS-SUBTITLES,fnnas-subtitles"]);
            Assert.True(selected is { Count: 1 } && selected.Contains(ShellProbeSections.FnNasSubtitles));
            StartupArgs.ValidateShellProbe(["--probe-shell", "--probe-section", "fnnas-subtitles", "--screen", "1"]);
            Assert.Throws<ArgumentException>(() => StartupArgs.ValidateShellProbe(
                ["--probe-shell", "--probe-section", "fnnas-subtitles", "--play"]));
            Assert.Throws<ArgumentException>(() => StartupArgs.ValidateShellProbe(
                ["--probe-shell", "inspect", "--probe-section", "fnnas-subtitles"]));
        });
        Test("音乐界面探针：独立分区拒绝真实播放组合", () =>
        {
            Assert.True(StartupArgs.ShellProbeSectionFilter(["--probe-shell", "--probe-section", "MUSIC"])!.SetEquals(["music"]));
            Assert.Throws<ArgumentException>(() => StartupArgs.ValidateShellProbe(["--probe-shell", "--probe-section", "music", "--play"]));
        });
        Test("日历界面探针：匿名分区进入全量目录并拒绝与播放混用", () =>
        {
            Assert.True(ShellProbeSections.All.Contains(ShellProbeSections.Calendar));
            Assert.True(StartupArgs.ShellProbeSectionFilter(["--probe-shell", "--probe-section", "calendar,CALENDAR"])!
                .SetEquals([ShellProbeSections.Calendar]));
            StartupArgs.ValidateShellProbe(["--probe-shell", "--probe-section", "calendar", "--screen", "1"]);
            Assert.Throws<ArgumentException>(() => StartupArgs.ValidateShellProbe(
                ["--probe-shell", "--probe-section", "calendar", "--play"]));
            Assert.Throws<ArgumentException>(() => StartupArgs.ValidateShellProbe(
                ["--probe-shell", "inspect", "--probe-section", "calendar"]));
        });
        Test("Jellyfin最新货架：独立匿名区域拒绝播放和手动检查混用", () =>
        {
            Assert.True(StartupArgs.ShellProbeSectionFilter(["--probe-shell", "--probe-section", "JELLYFIN-LATEST"])!
                .SetEquals(["jellyfin-latest"]));
            StartupArgs.ValidateShellProbe(["--probe-shell", "--probe-section", "jellyfin-latest", "--screen", "1"]);
            Assert.Throws<ArgumentException>(() => StartupArgs.ValidateShellProbe(
                ["--probe-shell", "--probe-section", "jellyfin-latest", "--play"]));
            Assert.Throws<ArgumentException>(() => StartupArgs.ValidateShellProbe(
                ["--probe-shell", "inspect", "--probe-section", "jellyfin-latest"]));
        });
        Test("Plex 状态探针：独立分区只选自身，错误组合不进入正常客户端", () =>
        {
            var selected = StartupArgs.ShellProbeSectionFilter(["--probe-shell", "--probe-section", "PLEX-STATE,plex-state"]);
            Assert.True(selected is { Count: 1 } && selected.Contains("plex-state"));
            StartupArgs.ValidateShellProbe(["--probe-shell", "--probe-section", "plex-state", "--screen", "1"]);
            Assert.Throws<ArgumentException>(() => StartupArgs.ValidateShellProbe(
                ["--probe-shell", "--probe-section", "plex-state", "--play"]));
            Assert.Throws<ArgumentException>(() => StartupArgs.ValidateShellProbe(
                ["--probe-shell", "inspect", "--probe-section", "plex-state"]));
            Assert.Throws<ArgumentException>(() => StartupArgs.ValidateShellProbe(
                ["--probe-shell", "--probe-section", "plex-state,unknown"]));
        });
        Test("搜索手动试用：只能显式单独进入，不加入自动全量或混合检查", () =>
        {
            Assert.True(ShellProbeSections.IsKnown("SEARCH-PREVIEW"));
            Assert.False(ShellProbeSections.All.Contains(ShellProbeSections.SearchPreview));
            Assert.True(StartupArgs.ShellProbeSectionFilter(["--probe-shell", "--probe-section", "search-preview"])!
                .SetEquals([ShellProbeSections.SearchPreview]));
            StartupArgs.ValidateShellProbe(["--probe-shell", "--probe-section", "search-preview"]);
            Assert.Throws<ArgumentException>(() => StartupArgs.ValidateShellProbe(
                ["--probe-shell", "--probe-section", "search-preview,search"]));
            Assert.Throws<ArgumentException>(() => StartupArgs.ValidateShellProbe(
                ["--probe-shell", "--probe-section", "search-preview", "--play"]));
            Assert.Throws<ArgumentException>(() => StartupArgs.ValidateShellProbe(
                ["--probe-shell", "inspect", "--probe-section", "search-preview"]));
        });
        Test("SVP 离线探针分区：正确解析和重复归一，非法分区仍拒绝", () =>
        {
            Assert.True(ShellProbeSections.IsKnown("SVP"));
            Assert.True(ShellProbeSections.IsKnown("metadata"));
            Assert.True(StartupArgs.ShellProbeSectionFilter(["--probe-shell", "--probe-section", "metadata"])!.SetEquals([ShellProbeSections.Metadata]));
            var sections = StartupArgs.ShellProbeSectionFilter(["--probe-shell", "--probe-section", "svp,SVP,settings"]);
            Assert.True(sections is { Count: 2 } && sections.Contains("svp") && sections.Contains("settings"));
            Assert.Throws<ArgumentException>(() => StartupArgs.ShellProbeSectionFilter(["--probe-shell", "--probe-section", "svp,unknown-section"]));
        });
        Test("性能离线探针分区：大小写/去重与非法入口仍严格拒绝", () =>
        {
            Assert.True(ShellProbeSections.IsKnown("PERFORMANCE"));
            Assert.True(ShellProbeSections.All.Contains(ShellProbeSections.Performance));
            Assert.True(StartupArgs.ShellProbeSectionFilter(["--probe-shell", "--probe-section", "performance,PERFORMANCE"])!.SetEquals([ShellProbeSections.Performance]));
            Assert.Throws<ArgumentException>(() => StartupArgs.ShellProbeSectionFilter(["--probe-shell", "--probe-section", "performance,invalid"]));
            Assert.Throws<ArgumentException>(() => StartupArgs.ValidateShellProbe(["--probe-shell", "inspect", "--probe-section", "performance"]));
            Assert.Throws<ArgumentException>(() => StartupArgs.ValidateShellProbe(["--probe-shell", "--probe-section", "performance", "--play"]));
        });
        Test("字幕离线探针：独立入口与非法组合不落入正常启动", () =>
        {
            foreach (var args in new[]
            {
                new[] { "--probe-subtitles" },
                new[] { "--probe-subtitles", "inspect", "--screen", "2" },
                new[] { "/probe-subtitles=inspect", "--theme=midnight" }
            })
            {
                Assert.True(StartupArgs.RequestsSubtitleProbe(args));
                StartupArgs.ValidateSubtitleProbe(args);
            }
            foreach (var args in new[]
            {
                new[] { "--probe-subtitles=" },
                new[] { "--probe-subtitles", "--play" },
                new[] { "--probe-subtitles", "--self-check" },
                new[] { "--probe-subtitles", "--show-settings" },
                new[] { "--probe-subtitles", "--screen", "0" },
                new[] { "--probe-subtitles", "--theme" },
                new[] { "--probe-subtitles", "--probe-subtitles" }
            })
            {
                Assert.True(StartupArgs.RequestsSubtitleProbe(args));
                Assert.Throws<ArgumentException>(() => StartupArgs.ValidateSubtitleProbe(args));
            }
        });

        Test("导航阶段计时：独立开关按普通开关读取", () =>
        {
            Assert.True(StartupArgs.Has(["--navigation-timing"], "--navigation-timing"));
            Assert.True(StartupArgs.Has(["/Navigation-Timing"], "--navigation-timing"));
            Assert.False(StartupArgs.Has(["--navigation"], "--navigation-timing"));
        });

        Test("命令行：开关在不在，横线斜杠大小写都不算数", () =>
        {
            string[] args = ["--self-check", "-dump-ui", "/Screen", "2"];

            Assert.True(StartupArgs.Has(args, "--self-check"));
            Assert.True(StartupArgs.Has(args, "--dump-ui"), "一根横线也认");
            Assert.True(StartupArgs.Has(args, "--screen"), "斜杠起头是 Windows 上的老写法");
            Assert.True(StartupArgs.Has(args, "--SELF-CHECK"), "大小写不算数");
            Assert.False(StartupArgs.Has(args, "--play"), "没写就是没写");
            Assert.False(StartupArgs.Has([], "--play"), "一个参数都没有");

            // 认的是整个词，不是前缀 —— 否则 --show-detail 会把 --show-detail-strip 也当成自己。
            Assert.False(StartupArgs.Has(["--show-detail-strip"], "--show-detail"), "前缀不算");
            Assert.False(StartupArgs.Has(["--show"], "--show-detail"), "少一半也不算");
        });

        Test("命令行：带值的两种写法都认", () =>
        {
            Assert.Equal("misty", StartupArgs.Text(["--theme", "misty"], "--theme"), "空格分开");
            Assert.Equal("misty", StartupArgs.Text(["--theme=misty"], "--theme"), "等号连着");
            Assert.Equal("Misty", StartupArgs.Text(["/Theme=Misty"], "--theme"), "开关名不分大小写，值原样交出");
            Assert.Equal(2, StartupArgs.Number(["--screen", "2"], "--screen"));
            Assert.Equal(2, StartupArgs.Number(["--screen=2"], "--screen"));

            // 值里带等号的照原样交出去（第一个等号才是分隔符）：主题 id 里没有，但换个开关就可能有。
            Assert.Equal("a=b", StartupArgs.Text(["--theme=a=b"], "--theme"));
        });

        Test("命令行：值没给不许把下一个开关吃掉", () =>
        {
            // `--theme --dump-ui` 该读成「主题开关没给值」，而不是一套叫 --dump-ui 的主题 —— 后者会让 --dump-ui
            // 静悄悄失效，而报告里一句话都不会响。
            Assert.Null(StartupArgs.Text(["--theme", "--dump-ui"], "--theme"));
            Assert.Null(StartupArgs.Text(["--theme", "/dump-ui"], "--theme"), "斜杠起头的也是开关");
            Assert.True(StartupArgs.Has(["--theme", "--dump-ui"], "--dump-ui"), "而它自己照旧算写了");

            Assert.Null(StartupArgs.Text(["--theme"], "--theme"), "开关在最后一个，后面什么都没有");
            Assert.Null(StartupArgs.Text(["--theme="], "--theme"), "等号后面空着");
            Assert.Null(StartupArgs.Text([], "--theme"), "一个参数都没有");
            Assert.Null(StartupArgs.Text(["--dump-ui"], "--theme"), "开关没出现");
        });

        Test("命令行：不是个数就当没给", () =>
        {
            // 「不是个数」和「没给」在这里合成一件事：两种情形要的都是「照默认来」—— 自检默认主屏，别的时候
            // 交给系统。把认不出的值悄悄当成第 1 块屏才是坏的：序号是枚举顺序，不等于主屏。
            Assert.Null(StartupArgs.Number(["--screen", "left"], "--screen"));
            Assert.Null(StartupArgs.Number(["--screen="], "--screen"));
            Assert.Null(StartupArgs.Number(["--screen", "--dump-ui"], "--screen"));
            Assert.Null(StartupArgs.Number([], "--screen"));

            // 负数和 0 是读得出来的：0 就是 ScreenPlacement.WhereverWindows，「系统爱摆哪摆哪」，
            // −1 是「别在主屏」，−2 是「就主屏」（负数只能写成等号形式，空格形式会被当成另一个开关）。
            Assert.Equal(0, StartupArgs.Number(["--screen", "0"], "--screen"));
            Assert.Equal(ScreenPlacement.NotThePrimary, StartupArgs.Number(["--screen=-1"], "--screen"));
            Assert.Equal(ScreenPlacement.Primary, StartupArgs.Number(["--screen=-2"], "--screen"));
            Assert.Null(StartupArgs.Number(["--screen", "-2"], "--screen"), "空格形式读成「没给」，不静默换屏");
        });

        Test("命令行：同一个开关写两遍，第一遍算", () =>
        {
            // 脚本拼命令行时容易叠出两个（tools\shot.ps1 的 -ExeArgs 后面再补一个），这时候取哪个都算合理，
            // 但必须定死一个，否则同一条命令在两台机器上拍出不同的图。
            Assert.Equal("midnight", StartupArgs.Text(["--theme", "midnight", "--theme", "misty"], "--theme"));
            Assert.Equal(1, StartupArgs.Number(["--screen=1", "--screen=2"], "--screen"));
        });
    }
}
