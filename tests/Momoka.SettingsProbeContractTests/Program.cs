using System.Collections;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Shell;
using Momoka.Shell.Views;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class Program
{
    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (args is ["core-settings", var tests, var coreRoot]) return RunCoreSettings(tests, coreRoot);
        if (args is not [var shell, var root])
        {
            Console.Error.WriteLine("需要本树当前 Release Shell DLL 与工作树绝对路径；不运行 App 或桌面 UI。");
            return 2;
        }
        VerifyProductionInputs();
        var runtimeShell = ShellFixtureInput(shell, root);
        Console.WriteLine("离线 VM 来源：" + Path.GetFullPath(shell) + "；SHA256=" + HashFile(shell));
        Console.WriteLine("生产源码输入：" + SettingsProbeInputs.SourceRoot);
        foreach (var input in SettingsProbeInputs.Sha256) Console.WriteLine(input.Key + " SHA256=" + input.Value);
        _ = new ShellRuntime(runtimeShell, root);
        Console.WriteLine("Settings 探针活动期／动效契约；实际 VM 和原样页面／行方法，无真实 UI／网络／注册表／播放。");
        Register();
        return TestHarness.Run();
    }

    private static void Register()
    {
        SettingsRestartTests.Register();
        Test("探针嵌套切换、提前恢复和异常退出保留十二组独立动画偏好", () =>
        {
            using var original = new ShellNavigationProbe.ProbeMotionScope();
            foreach (var level in Enum.GetValues<UiAnimationLevel>())
                foreach (var gpu in new[] { false, true })
                    foreach (var hardware in new[] { false, true })
                    {
                        HomeMotion.ApplyPreference(level, gpu, hardware);
                        var changes = 0;
                        var accelerations = 0;
                        HomeMotion.PreferenceChanged += Changed;
                        HomeMotion.AccelerationChanged += AccelerationChanged;
                        try
                        {
                            using (var outer = new ShellNavigationProbe.ProbeMotionScope())
                            {
                                HomeMotion.ApplyPreference(level, gpu, !hardware);
                                Assert.False(outer.IsCurrent);
                                outer.Restore();
                                Assert.True(outer.IsCurrent);
                                Assert.Equal(hardware, HomeMotion.HardwareAccelerationRequested);
                                Assert.Equal(0, changes);
                                HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, !gpu, !hardware);
                                Assert.False(outer.IsCurrent);
                                try
                                {
                                    using var inner = new ShellNavigationProbe.ProbeMotionScope();
                                    HomeMotion.ApplyPreference(false);
                                    HomeMotion.ApplyPreference(UiAnimationLevel.Off, !gpu, hardware);
                                    Assert.False(inner.IsCurrent);
                                    throw new OperationCanceledException();
                                }
                                catch (OperationCanceledException) { }
                                Assert.Equal(UiAnimationLevel.Reduced, HomeMotion.PreferenceLevel);
                                Assert.Equal(!gpu, HomeMotion.GpuPreferenceEnabled);
                                Assert.Equal(!hardware, HomeMotion.HardwareAccelerationRequested);
                                outer.Restore();
                                Assert.True(outer.IsCurrent);
                            }
                            Assert.Equal(level, HomeMotion.PreferenceLevel);
                            Assert.Equal(gpu, HomeMotion.GpuPreferenceEnabled);
                            Assert.Equal(hardware, HomeMotion.HardwareAccelerationRequested);
                            Assert.Equal(4, changes);
                            Assert.Equal(6, accelerations);
                        }
                        finally
                        {
                            HomeMotion.PreferenceChanged -= Changed;
                            HomeMotion.AccelerationChanged -= AccelerationChanged;
                        }
                        void Changed() => changes++;
                        void AccelerationChanged() => accelerations++;
                    }
        });
        ShellProbeServicesTests.Register(System.Runtime.Loader.AssemblyLoadContext.Default.Assemblies.Single(
            assembly => string.Equals(assembly.GetName().Name, "Momoka", StringComparison.Ordinal)),
            SettingsProbeInputs.SourceRoot);
        Test("主页搜索探针只接受当前三卡标题，旧两卡、缺卡、重复和乱序均拒绝", () =>
        {
            Assert.True(ShellNavigationProbe.SettingsHomeCardsMatch(["轮播图", "主页版面", "媒体库封面"]));
            Assert.False(ShellNavigationProbe.SettingsHomeCardsMatch(["轮播图", "主页版面"]));
            Assert.False(ShellNavigationProbe.SettingsHomeCardsMatch(["轮播图", "媒体库封面"]));
            Assert.False(ShellNavigationProbe.SettingsHomeCardsMatch(["轮播图", "主页版面", "主页版面"]));
            Assert.False(ShellNavigationProbe.SettingsHomeCardsMatch(["轮播图", "媒体库封面", "主页版面"]));
        });
        Test("卡片外框保留一格，普通主题透明，高对比度实色，拒绝单边错位和半透明分隔线", () =>
        {
            foreach (var contrast in new[] { false, true })
            {
                var alpha = contrast ? byte.MaxValue : byte.MinValue;
                Assert.True(ShellNavigationProbe.SettingsCardStrokeMatches(new Thickness(1), alpha, contrast));
                Assert.False(ShellNavigationProbe.SettingsCardStrokeMatches(new Thickness(1), alpha, !contrast));
                Assert.False(ShellNavigationProbe.SettingsCardStrokeMatches(new Thickness(1), 127, contrast));
                Assert.False(ShellNavigationProbe.SettingsCardStrokeMatches(new Thickness(1, 1, 1, 0), alpha, contrast));
                Assert.False(ShellNavigationProbe.SettingsCardStrokeMatches(new Thickness(0), alpha, contrast));
            }
        });
        Test("设置视口贴右，滚动条仅留原生模板内边距，拒绝额外缩进、出界和零边距覆盖", () =>
        {
            Assert.True(ShellNavigationProbe.SettingsScrollEdgeMatches(0, 1, 1));
            Assert.True(ShellNavigationProbe.SettingsScrollEdgeMatches(0, 0.8, 1));
            Assert.True(ShellNavigationProbe.SettingsScrollEdgeMatches(0.4, 0.8, 1));
            Assert.False(ShellNavigationProbe.SettingsScrollEdgeMatches(20, 1, 1));
            Assert.False(ShellNavigationProbe.SettingsScrollEdgeMatches(1, 1, 1));
            Assert.False(ShellNavigationProbe.SettingsScrollEdgeMatches(-1, 1, 1));
            Assert.False(ShellNavigationProbe.SettingsScrollEdgeMatches(0.8, 1.6, 1));
            Assert.False(ShellNavigationProbe.SettingsScrollEdgeMatches(0.8, 0.8, 1));
            Assert.False(ShellNavigationProbe.SettingsScrollEdgeMatches(0, 2, 1));
            Assert.False(ShellNavigationProbe.SettingsScrollEdgeMatches(0, 0, 1));
            Assert.False(ShellNavigationProbe.SettingsScrollEdgeMatches(0, 0, 0));
            Assert.False(ShellNavigationProbe.SettingsScrollEdgeMatches(0, 2, 2));
        });
        Test("设置独立窗口允许单像素 DPI 舍入，拒绝空岛和更大错位", () =>
        {
            Assert.True(ShellNavigationProbe.SettingsWindowIslandMatches(1100, 900, 1100, 899));
            Assert.True(ShellNavigationProbe.SettingsWindowIslandMatches(1100, 900, 1099, 900));
            Assert.False(ShellNavigationProbe.SettingsWindowIslandMatches(1100, 900, 1098, 900));
            Assert.False(ShellNavigationProbe.SettingsWindowIslandMatches(1100, 900, 1100, 898));
            Assert.False(ShellNavigationProbe.SettingsWindowIslandMatches(0, 900, 0, 899));
        });
        Test("主页真实媒体库封面卡常驻，总开关原地显隐预设并保留选值", () => WithPage((_, fixture, _) =>
        {
            var runtime = ShellRuntime.Current;
            var ui = fixture.Settings.Settings.Ui;
            ui.HomeLibraryCoverOverride = false;
            ui.HomeLibraryCoverPreset = HomeLibraryCoverPresets.Wall;
            var sections = runtime.List(fixture.Vm, "Sections");
            sections.Clear();
            foreach (var section in (IEnumerable)runtime.Invoke(fixture.Vm, "HomeSections")!) sections.Add(section);
            Assert.True(ShellNavigationProbe.SettingsHomeCardsMatch(sections.Cast<object>()
                .Select(section => runtime.Get<string>(section, "Title"))));
            var covers = sections.Cast<object>().Single(section => runtime.Get<string>(section, "Title") == "媒体库封面");
            var rows = runtime.Get<object>(covers, "Rows");
            SameStrings(["覆盖媒体库封面"], Labels(covers));
            Assert.Throws<InvalidOperationException>(() => Row(fixture.Vm, "封面预设"));
            runtime.Set(Row(fixture.Vm, "覆盖媒体库封面"), "IsOn", true);
            Assert.True(ui.HomeLibraryCoverOverride);
            SameStrings(["覆盖媒体库封面", "封面预设"], Labels(covers));
            Assert.Equal("九宫格海报墙", runtime.Get<string>(runtime.Get<object>(Row(fixture.Vm, "封面预设"), "Selected"), "Label"));
            runtime.Set(Row(fixture.Vm, "覆盖媒体库封面"), "IsOn", false);
            SameStrings(["覆盖媒体库封面"], Labels(covers));
            Assert.Throws<InvalidOperationException>(() => Row(fixture.Vm, "封面预设"));
            Assert.Equal(HomeLibraryCoverPresets.Wall, ui.HomeLibraryCoverPreset);
            runtime.Set(Row(fixture.Vm, "覆盖媒体库封面"), "IsOn", true);
            Assert.Equal("九宫格海报墙", runtime.Get<string>(runtime.Get<object>(Row(fixture.Vm, "封面预设"), "Selected"), "Label"));
            Assert.True(ReferenceEquals(rows, runtime.Get<object>(covers, "Rows")));
            Assert.True(ReferenceEquals(covers, sections.Cast<object>().Single(section => runtime.Get<string>(section, "Title") == "媒体库封面")));
        }));
        Test("主页搜索布局探针保留真实封面总开关与预设显隐检查", () =>
        {
            var source = File.ReadAllText(Path.Combine(SettingsProbeInputs.SourceRoot, "src/Momoka.Shell/ShellNavigationProbe.SettingsSearch.cs"));
            Assert.Contains("Require(SettingsHomeCardsMatch(cardTitles)", source);
            var inspect = File.ReadAllText(Path.Combine(SettingsProbeInputs.SourceRoot, "src/Momoka.Shell/ShellNavigationProbe.Inspect.cs"));
            Assert.Contains("\"InspectSettingsSearchLayout\", \"设置搜索、无标题分隔线与滚动条避让\", SettingsSearchLayoutAsync, ShellProbeSections.Settings, 60", inspect);
            Assert.Contains("Title: \"媒体库封面\"", source);
            Assert.Contains("AutomationProperties.GetName(control) == \"覆盖媒体库封面\"", source);
            Assert.Contains("control.IsOn == fixture.Settings.Ui.HomeLibraryCoverOverride", source);
            Assert.Contains("AutomationProperties.GetName(control) == \"封面预设\"", source);
            Assert.Contains("== fixture.Settings.Ui.HomeLibraryCoverOverride", source);
        });
        Test("设置搜索三档窗口和其余配色单独计时，自动与手动检查入口都保留", () =>
        {
            var root = Path.Combine(SettingsProbeInputs.SourceRoot, "src/Momoka.Shell");
            var cases = File.ReadAllText(Path.Combine(root, "ShellNavigationProbe.cs"));
            var inspect = File.ReadAllText(Path.Combine(root, "ShellNavigationProbe.Inspect.cs"));
            var source = File.ReadAllText(Path.Combine(root, "ShellNavigationProbe.SettingsSearch.cs"));
            foreach (var check in new[] { "SettingsSearchLayoutAsync", "SettingsSearchThemesAsync" })
            {
                Assert.Contains($"{check}, 60, section: ShellProbeSections.Settings)", cases);
                Assert.Contains($"{check}, ShellProbeSections.Settings, 60)", inspect);
            }
            Assert.Contains("foreach (var width in new[] { 1100, 1440, 760 })", source);
            Assert.Contains("await CheckInputsAsync(width, [UiThemes.Default]);", source);
            Assert.Contains("await CheckInputsAsync(1100, UiThemes.All.Where(item => item.Id != UiThemes.DefaultId));", source);
            Assert.Contains("var light = width == 760;", source);
            Assert.Contains("AppearanceMode = light ? UiThemes.ModeLight : UiThemes.ModeDark", source);
            Assert.Contains("page.ActualTheme == (light ? ElementTheme.Light : ElementTheme.Dark)", source);
            Assert.Contains("BrushColor(mark.Background) == ThemeHost.ToColor(ThemeHost.Current.Colors.Accent)", source);
            Assert.Contains("var restoreTheme = ThemeHost.Capture();", source);
            Assert.Contains("restoreTheme();", source);
        });
        Test("输入主题夹具先启用实际轮播从属行，关闭后旧定位拒绝，恢复保留值", () => WithPage((_, fixture, _) =>
        {
            fixture.Settings.Settings.Ui.ShowHomeBanner = false;
            fixture.Settings.Settings.Ui.CarouselLayout = CarouselLayout.Full;
            const string position = "主页媒体库位置";
            var runtime = ShellRuntime.Current;
            var sections = runtime.List(fixture.Vm, "Sections");
            sections.Clear();
            foreach (var section in (IEnumerable)runtime.Invoke(fixture.Vm, "HomeSections")!) sections.Add(section);
            Assert.Throws<InvalidOperationException>(() => Row(fixture.Vm, "轮播图用什么媒体"));
            Assert.Throws<InvalidOperationException>(() => Row(fixture.Vm, "轮播图张数"));
            Assert.Throws<InvalidOperationException>(() => Row(fixture.Vm, position));

            ShellNavigationProbe.PrepareSettingsInputFixture(fixture.Settings.Settings.Ui);
            sections.Clear();
            foreach (var section in (IEnumerable)runtime.Invoke(fixture.Vm, "HomeSections")!) sections.Add(section);
            var choice = runtime.Get<object>(Row(fixture.Vm, "轮播图用什么媒体"), "Selected");
            Assert.Equal("只看剧集", runtime.Get<string>(choice, "Label"));
            Assert.Equal(7d, runtime.Get<double>(Row(fixture.Vm, "轮播图张数"), "Value"));
            var enabling = Row(fixture.Vm, "显示主页轮播大图");
            var oldPosition = Row(fixture.Vm, position);
            runtime.Set(enabling, "IsOn", false);
            Assert.Throws<InvalidOperationException>(() => Row(fixture.Vm, position));
            Assert.Throws<InvalidOperationException>(() => Row(fixture.Vm, "轮播图用什么媒体"));
            Assert.Throws<InvalidOperationException>(() => Row(fixture.Vm, "轮播图张数"));
            runtime.Set(Row(fixture.Vm, "显示主页轮播大图"), "IsOn", true);
            var currentPosition = Row(fixture.Vm, position);
            Assert.False(ReferenceEquals(oldPosition, currentPosition));
            Assert.Equal(3, runtime.List(currentPosition, "Choices").Count);
            Assert.Equal(7d, runtime.Get<double>(Row(fixture.Vm, "轮播图张数"), "Value"));
            Assert.Equal(CarouselMediaType.Series, fixture.Settings.Settings.Ui.CarouselMedia);
            Assert.True(ReferenceEquals(sections, runtime.List(fixture.Vm, "Sections")));
        }));
        Test("输入主题夹具前件在页面构造之前，原控件与焦点断言保持", () =>
        {
            var source = File.ReadAllText(Path.Combine(SettingsProbeInputs.SourceRoot, "src/Momoka.Shell/ShellNavigationProbe.SettingsSearch.cs"));
            var prepared = source.IndexOf("PrepareSettingsInputFixture(fixture.Settings.Ui);", StringComparison.Ordinal);
            var created = source.IndexOf("CreateMotionSettingsPage(fixture, moviePilot, paths)", StringComparison.Ordinal);
            Assert.True(prepared >= 0 && created > prepared);
            var inputs = File.ReadAllText(Path.Combine(SettingsProbeInputs.SourceRoot, "src/Momoka.Shell/ShellNavigationProbe.InputTheme.cs"));
            foreach (var label in new[] { "轮播图用什么媒体", "轮播图张数" })
                Assert.Contains("AutomationProperties.GetName(control) == \"" + label + "\"", inputs);
            Assert.Contains("await FocusAsync(numberInput, \"数字框\");", inputs);
            Assert.Contains("await AssertTextBorderAsync(numberInput, \"数字框\");", inputs);
            Assert.Contains("page.OnSettingsPointerPressed(scroll)", inputs);
            Assert.Contains("ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), scroll)", inputs);
            Assert.Contains("var applied = ThemeHost.Current;", source);
            Assert.Contains("windowRoot.Background = new SolidColorBrush(ThemeHost.ToColor(applied.Colors.Window));", source);
            Assert.Contains("InputThemeControlsAsync(page, applied, width, CaptureSettingsAsync)", source);
            var capture = source.IndexOf("async Task CaptureSettingsAsync(", StringComparison.Ordinal);
            var owner = source.IndexOf("pid == Environment.ProcessId", capture, StringComparison.Ordinal);
            var size = source.IndexOf("SettingsWindowIslandMatches(", capture, StringComparison.Ordinal);
            var screen = source.IndexOf("SaveSettingsScreenAsync(handle, windowRoot,", capture, StringComparison.Ordinal);
            Assert.True(owner > capture && size > owner && screen > size);
        });
        Test("设置截图目标必须真正进入视口，顶端代图和隐藏目标均拒绝", () =>
        {
            Assert.True(ShellNavigationProbe.SettingsRecoveryTargetsVisible(800, 600, [(20, 100, 740, 60, true), (20, 450, 740, 60, true)]));
            foreach (var invalid in new (double X, double Y, double Width, double Height, bool Visible)[]
            {
                (20, 900, 740, 60, true), (20, -70, 740, 60, true), (20, 100, 900, 60, true),
                (20, 100, 0, 60, true), (20, 100, 740, 60, false)
            }) Assert.False(ShellNavigationProbe.SettingsRecoveryTargetsVisible(800, 600, [invalid]));
            Assert.False(ShellNavigationProbe.SettingsRecoveryTargetsVisible(800, 600, []));
            var recovery = File.ReadAllText(Path.Combine(SettingsProbeInputs.SourceRoot, "src/Momoka.Shell/ShellNavigationProbe.SettingsRecovery.cs"));
            Assert.Contains("targets[^1].StartBringIntoView", recovery);
            Assert.Contains("await UntilAsync(() => SettingsRecoveryTargetsVisible", recovery);
            Assert.Contains("settings-recovery-viewport.txt", recovery);
        });
        foreach (var release in new[] { "ReleaseHosted", "Release" })
            Test($"探针设置页{release}取消两卡真实颜色草稿而不保存", () => WithPage((_, fixture, page) =>
            {
                ShellNavigationProbe.BeginVisitForContract(page);
                var colors = new AppearanceColorFixture(fixture.Vm);
                if (release == "ReleaseHosted") page.ReleaseHosted();
                else page.Release();
                colors.AssertCancelled();
                page.ReleaseHosted();
                colors.AssertCancelled();
                Assert.Equal(0, fixture.Settings.Writes);
            }));
        Test("旧 VM-only 夹具没有开启页面活动期，管理刷新确实不执行", () => WithPage((context, fixture, page) =>
        {
            Assert.False(page.Active);
            context.Await(page.RefreshForContract());
            Assert.Equal(0, fixture.Reads.PluginReads);
            SameStrings(["Momoka"], GroupNames(page));
        }));
        Test("旧 VM-only 夹具的分类事件和 Loaded 均不开始入场", () => WithPage((_, _, page) =>
        {
            page.RaiseLoaded();
            page.SelectedCategory = "界面";
            Assert.Equal(0, page.DispatcherQueue.Count);
            Assert.Equal(0, page.HostedReads);
        }));
        foreach (var kind in new[] { MediaServerKind.Emby, MediaServerKind.Jellyfin })
        {
            Test($"补齐活动期后实际 {kind} 管理目录显隐→恢复", () => WithPage((context, fixture, page) =>
            {
                ShellNavigationProbe.BeginVisitForContract(page);
                context.Await(page.RefreshForContract());
                var expected = kind == MediaServerKind.Emby
                    ? new[] { "Momoka", "Emby Server", "设备", "高级" }
                    : new[] { "Momoka", "Jellyfin", "设备", "电视直播", "插件", "高级" };
                SameStrings(expected, GroupNames(page));
                Assert.True(fixture.Reads.PluginReads > 0);
                fixture.Permission(fixture.Source("a"), false);
                context.Await(page.RefreshForContract());
                SameStrings(["Momoka"], GroupNames(page));
                fixture.Permission(fixture.Source("a"), true);
                context.Await(page.RefreshForContract());
                SameStrings(expected, GroupNames(page));
                Assert.True(page.CategorySourceWrites >= 4);
            }, kind));
        }
        Test("两台飞牛的外观按来源定位，与本机界面共用页面标题，离开即隐藏", () => WithPage((context, fixture, page) =>
        {
            var first = fixture.Add("server-b", "b", MediaServerKind.FnNas);
            var second = fixture.Add("server-c", "c", MediaServerKind.FnNas);
            ShellNavigationProbe.BeginVisitForContract(page);
            context.Await(page.RefreshForContract());
            string? Header() => ShellRuntime.Current.Get<object>(fixture.Vm, "AppearanceHeaderVisibility").ToString();
            Assert.Equal("Collapsed", Header());
            foreach (var source in new[] { second, first })
            {
                Assert.True(page.SelectForContract("外观", source.Key));
                Assert.Equal(source.Key, page.ViewModel.SelectedSourceKey);
                Assert.False(page.ViewModel.ShowsHosted);
                Assert.Equal("Visible", Header(), "飞牛外观应显示本机界面标题");
                Assert.False(page.SelectForContract("外观", source.Key));
            }
            Assert.True(page.SelectForContract("界面"));
            Assert.True(page.ViewModel.SelectedSourceKey is null);
            Assert.Equal("Visible", Header());
            Assert.True(page.SelectForContract("快捷键"));
            Assert.Equal("Collapsed", Header());
            Assert.Equal(0, fixture.Settings.Writes);
        }));
        Test("真实多来源目录按服务器排列，默认收起；Jellyfin撤权隐藏、飞牛仍保留帐号", () => WithPage((context, fixture, page) =>
        {
            _ = fixture.Add("server-b", "b", MediaServerKind.Jellyfin);
            _ = fixture.Add("server-c", "c", MediaServerKind.FnNas);
            ShellNavigationProbe.BeginVisitForContract(page);
            context.Await(page.RefreshForContract());
            var sources = fixture.Capabilities.Sources.OrderBy(source => source.ServerProfileId, StringComparer.Ordinal).ToArray();
            SameStrings(new[] { "Momoka" }.Concat(sources.Select(source => source.Label)), GroupNames(page));
            var groups = Groups(page).Skip(1).ToArray();
            Assert.True(groups.All(group => ShellRuntime.Current.Get<bool>(group, "Collapsible")));
            Assert.True(groups.All(group => !ShellRuntime.Current.Get<bool>(group, "IsExpanded")));
            fixture.Permission(fixture.Source("b"), false);
            context.Await(page.RefreshForContract());
            Assert.Equal(3, Groups(page).Length);
            fixture.Permission(fixture.Source("c"), false);
            context.Await(page.RefreshForContract());
            var fnNas = Groups(page).Single(group => ShellRuntime.Current.Get<string?>(group, "SourceKey") == fixture.Source("c").Key);
            var entries = ShellRuntime.Current.Get<IEnumerable>(fnNas, "Entries").Cast<object>();
            SameStrings(["修改密码", "播放偏好", "外观"], entries.Select(entry => ShellRuntime.Current.Get<string>(entry, "Label")));
            fixture.Permission(fixture.Source("b"), true);
            context.Await(page.RefreshForContract());
            Assert.Equal(4, Groups(page).Length);
        }, MediaServerKind.Emby));
        foreach (var kind in new[] { MediaServerKind.Emby, MediaServerKind.Jellyfin, MediaServerKind.FnNas, MediaServerKind.Plex })
        {
            Test($"退役本机整理设置入口：{kind} 不再列出，旧选择回退主页", () => WithPage((context, fixture, page) =>
            {
                var runtime = ShellRuntime.Current;
                fixture.Permission(fixture.Source("a"), false);
                ShellNavigationProbe.BeginVisitForContract(page);
                context.Await(page.RefreshForContract());
                var labels = runtime.List(fixture.Vm, "Categories").Cast<object>()
                    .Select(entry => runtime.Get<string>(entry, "Label")).ToArray();
                Assert.False(labels.Contains("本机整理", StringComparer.Ordinal));
                Assert.True(labels.Contains("服务器", StringComparer.Ordinal));
                Assert.False(runtime.List(fixture.Vm, "AvailableHostedCategories").Cast<string>()
                    .Contains("本机整理", StringComparer.Ordinal));
                Assert.True(runtime.Invoke(fixture.Vm, "EntryFor", "本机整理") is null);
                page.SelectedCategory = "界面";
                Assert.True(page.SelectForContract("本机整理"));
                Assert.Equal("主页", page.SelectedCategory);
                Assert.False(page.ViewModel.ShowsHosted);
                context.Await(page.RefreshForContract());
                Assert.Equal("主页", page.SelectedCategory);
                Assert.False(page.ViewModel.ShowsHosted);
            }, kind));
        }
        Test("设置探针从飞牛切回 Emby 同名媒体库时只切分类，不改变默认账号", () => WithPage((context, fixture, page) =>
        {
            var emby = fixture.Source("a");
            var fnNas = fixture.Add("server-b", "b", MediaServerKind.FnNas);
            ShellNavigationProbe.BeginVisitForContract(page);
            context.Await(page.RefreshForContract());
            foreach (var source in new[] { fnNas, emby, fnNas })
            {
                Assert.True(page.SelectForContract("媒体库", source.Key));
                Assert.Equal(source.Key, page.ViewModel.SelectedSourceKey);
                Assert.Equal(source.Connection.ServerKind, ShellRuntime.Current.Get<MediaServerKind>(fixture.Vm, "SelectedServerKind"));
                var reads = page.HostedReads;
                Assert.False(page.SelectForContract("媒体库", source.Key));
                Assert.Equal(reads, page.HostedReads);
                Assert.True(emby.IsCurrent);
            }
            Assert.Equal(0, fixture.Settings.Writes);
        }, MediaServerKind.Emby));
        Test("同名媒体库按来源选中，重复选择不再导航，来源缺失时沿用按名称匹配", () => WithPage((context, fixture, page) =>
        {
            var second = fixture.Add("server-b", "b", MediaServerKind.FnNas);
            ShellNavigationProbe.BeginVisitForContract(page);
            context.Await(page.RefreshForContract());
            Assert.True(page.SelectForContract("媒体库", second.Key));
            Assert.Equal(second.Key, page.ViewModel.SelectedSourceKey);
            var reads = page.HostedReads;
            Assert.False(page.SelectForContract("媒体库", second.Key));
            Assert.Equal(reads, page.HostedReads);
            Assert.True(page.SelectForContract("媒体库", "missing-source"));
            Assert.Equal(fixture.Source("a").Key, page.ViewModel.SelectedSourceKey);
            Assert.False(page.SelectForContract("媒体库"));
        }, MediaServerKind.FnNas));
        Test("真实默认守卫拒绝旧刷新；Hide后迟到插件不换源，重开可恢复", () => WithPage((context, fixture, page) =>
        {
            ShellNavigationProbe.BeginVisitForContract(page);
            var pending = fixture.Reads.HoldPlugin("a");
            var refresh = page.RefreshForContract();
            context.PumpUntil(() => fixture.Reads.Started(pending));
            page.ReleaseHosted();
            var writes = page.CategorySourceWrites;
            pending.Complete("obsolete-plugin");
            context.Await(refresh);
            Assert.Equal(writes, page.CategorySourceWrites);
            Assert.False(fixture.Labels.Contains("obsolete-plugin"));
            ShellNavigationProbe.BeginVisitForContract(page);
            var renewed = fixture.Reads.HoldPlugin("a");
            var reopened = page.RefreshForContract();
            context.PumpUntil(() => fixture.Reads.Started(renewed));
            renewed.Complete("current-plugin");
            context.Await(reopened);
            Assert.True(page.Active);
            Assert.True(fixture.Labels.Contains("current-plugin"));
            Assert.False(fixture.Labels.Contains("obsolete-plugin"));
            Assert.True(page.CategorySourceWrites > writes);
        }));
        Test("旧 fake 空Sources是合法单服契约，补活动期后Emby三组准确出现", () => WithPage((context, fixture, page) =>
        {
            var capabilities = ShellNavigationProbe.NewFakeCapabilitiesForContract();
            Assert.Equal(0, capabilities.Sources.Count);
            ShellRuntime.Current.Attach(fixture.Vm, fixture.Settings, fixture.Paths, capabilities);
            ShellNavigationProbe.BeginVisitForContract(page);
            context.Await(page.RefreshForContract());
            SameStrings(["Momoka", "Emby Server", "设备", "高级"], GroupNames(page));
        }));
        Test("原多服fake取真实Sources，产品种类由capability指定、在线身份仍受Scope守卫", () => WithPage((context, fixture, page) =>
        {
            // The real Shell probe restored all three via its default Emby SelectAsync, then provided
            // mixed product kinds in FakeCapabilities. Do not silently reinterpret those data inputs.
            var b = fixture.Add("server-b", "b", MediaServerKind.Emby);
            var c = fixture.Add("server-c", "c", MediaServerKind.Emby);
            var capabilities = ShellNavigationProbe.NewFakeCapabilitiesForContract();
            var sources = new[]
            {
                new Momoka.Services.ServerSettingsSource(fixture.Source("a"), MediaServerKind.Emby, true),
                new Momoka.Services.ServerSettingsSource(b, MediaServerKind.Jellyfin, true),
                new Momoka.Services.ServerSettingsSource(c, MediaServerKind.FnNas, true)
            };
            SetCapability(capabilities, "InterfaceFlavor", ServerInterfaceFlavor.Generic);
            SetCapability(capabilities, "Sources", sources);
            ShellRuntime.Current.Attach(fixture.Vm, fixture.Settings, fixture.Paths, capabilities);
            ShellNavigationProbe.BeginVisitForContract(page);
            context.Await(page.RefreshForContract());
            SameStrings(new[] { "Momoka" }.Concat(sources.Select(source => source.Label)), GroupNames(page));
            Assert.True(sources.All(source => source.IsAvailable));
            Assert.Equal(1, sources.Count(source => source.IsCurrent));
            var scoped = Groups(page).Skip(1).Select(group => ShellRuntime.Current.Get<string?>(group, "SourceKey"));
            SameStrings(sources.Select(source => source.Key), scoped.Select(key => key!));
            SetCapability(capabilities, "Sources", new[] { sources[0], sources[1] with { IsAdministrator = false }, sources[2] });
            context.Await(page.RefreshForContract());
            SameStrings(["Momoka", sources[0].Label, sources[2].Label], GroupNames(page));
            SetCapability(capabilities, "Sources", sources);
            context.Await(page.RefreshForContract());
            Assert.Equal(4, Groups(page).Length);
        }, MediaServerKind.Emby));
        Test("开始观察发生在父层恢复一刻，完成后不会把结束态当无动画", () => WithPage((context, _, page) =>
        {
            page.RaiseLoaded();
            var section = page.AddEntranceSection();
            ShellNavigationProbe.BeginVisitForContract(page);
            ShellNavigationProbe.ContractPage = page;
            ShellNavigationProbe.CompleteBeforeWaitReturns = true; // 先送开始回调，时钟完成后才恢复探针 continuation。
            context.Await(ShellNavigationProbe.CheckEntrance(page, 1100));
            Assert.Equal(1d, section.Opacity);
            Assert.True(section.RenderTransform is TranslateTransform { Y: 0 });
        }));
        foreach (var width in new[] { 1100, 760 })
        {
            Test($"原探针淡入和上浮判据实际开始／完成读取（契约宽{width}）", () => WithPage((context, _, page) =>
            {
                page.RaiseLoaded();
                var section = page.AddEntranceSection();
                ShellNavigationProbe.BeginVisitForContract(page);
                ShellNavigationProbe.ContractPage = page;
                context.Await(ShellNavigationProbe.CheckEntrance(page, width));
                Assert.True(section.Opacity is >= 0.6 and < 1, "设置快速切换时分组不该退到全透明");
                Assert.True(section.RenderTransform is TranslateTransform { Y: > 0 });
                Assert.Equal(1d, page.SettingsLayout.Opacity);
                Assert.Null(page.SettingsContent.RenderTransform);
                Storyboard.CompleteAll();
                Assert.Equal(1d, section.Opacity);
                Assert.True(section.RenderTransform is TranslateTransform { Y: 0 });
            }));
            Test($"没有实际可入场分组时原动画判据仍失败（契约宽{width}）", () => WithPage((context, _, page) =>
            {
                page.RaiseLoaded();
                ShellNavigationProbe.BeginVisitForContract(page);
                ShellNavigationProbe.ContractPage = page;
                var error = Assert.Catch<InvalidOperationException>(() => context.Await(ShellNavigationProbe.CheckEntrance(page, width)));
                Assert.Contains("设置分组没有实际淡入和上浮", error.Message);
            }));
            Test($"原快速开关判据：关闭动画当场清理高度／裁剪／队列（契约宽{width}）", () => WithScreenshot((context, fixture, page, section, rows) =>
            {
                ShellNavigationProbe.BeginVisitForContract(page);
                var toggle = new ToggleSwitch { Toggled = () => ToggleLossless(fixture.Vm) };
                var surface = (Border)VisualTreeHelper.GetParent(rows)!;
                surface.Height = 100;
                surface.Clip = new();
                context.Await(ShellNavigationProbe.CheckRapidToggle(page, rows, toggle, fixture.Settings.Settings.Mpv));
                Assert.True(page.IsContentMotionSettled);
                Assert.False(page.HasConditionalTransitions(rows));
                Assert.True(double.IsNaN(surface.Height));
                Assert.Null(surface.Clip);
                Assert.Equal(73, fixture.Settings.Settings.Mpv.ScreenshotWebpQuality);
                page.DrainRows();
                Assert.True(page.IsContentMotionSettled, "禁动画前排队的回调不能重新启动");
            }));
            Test($"旧未接线夹具的原快速开关判据仍失败（契约宽{width}）", () => WithScreenshot((context, fixture, page, _, rows) =>
            {
                // Rows now owns its preference observer. Missing the page visit alone is no
                // longer an unwired driver: omit the actual rows Loaded handler and keep the
                // stale layout readings that the original production Require must still reject.
                Assert.False(page.HasConditionalTransitions(rows));
                var surface = (Border)VisualTreeHelper.GetParent(rows)!;
                surface.Height = 100;
                surface.Clip = new();
                var toggle = new ToggleSwitch { Toggled = () => ToggleLossless(fixture.Vm) };
                var error = Assert.Catch<InvalidOperationException>(() => context.Await(ShellNavigationProbe.CheckRapidToggle(page, rows, toggle, fixture.Settings.Settings.Mpv)));
                Assert.Contains("卡片没有恢复自适应高度或裁剪残留", error.Message);
            }, attachRows: false));
        }
        Test("实际落定等待不会把有尺寸但未Loaded的页算完成", () => WithPage((context, _, page) =>
        {
            Assert.False(page.IsLoaded);
            Assert.True(page.ActualWidth > 0 && page.ActualHeight > 0);
            Assert.Throws<TimeoutException>(() => context.Await(ShellNavigationProbe.WaitForSettingsSettledForContract(page)));
            page.RaiseLoaded();
            context.Await(ShellNavigationProbe.WaitForSettingsSettledForContract(page));
        }));
        Test("设置分类先选中再布局，等待未加载超时后可以原页重试", () => WithPage((context, _, page) =>
        {
            var categories = new List<string>();
            page.OnUpdateLayout = () => categories.Add(page.SelectedCategory);
            Assert.Throws<TimeoutException>(() => context.Await(ShellNavigationProbe.LayoutSettingsAsync(page, "界面")));
            Assert.Equal("界面", categories.Single());
            page.RaiseLoaded();
            categories.Clear();
            context.Await(ShellNavigationProbe.LayoutSettingsAsync(page));
            context.Await(ShellNavigationProbe.LayoutSettingsAsync(page, "字幕"));
            Assert.True(categories.SequenceEqual(["界面", "字幕"]));
            Assert.True(page.IsContentMotionSettled);
            page.OnUpdateLayout = () => page.SelectedCategory = "播放行为";
            context.Await(ShellNavigationProbe.LayoutSettingsAsync(page, "关于"));
            Assert.Equal("播放行为", page.SelectedCategory, "布局中的同步重入不能被外层分类覆盖");
        }));
        Test("行的IsLoaded先到而真实Loaded handler未接线时必须继续等待", () => WithPage((context, fixture, page) =>
        {
            fixture.Settings.Settings.Mpv.ScreenshotFormat = "webp";
            var section = ShellRuntime.Current.Invoke(fixture.Vm, "ScreenshotCard")!;
            ShellRuntime.Current.List(fixture.Vm, "Sections").Add(section);
            page.SelectedCategory = "播放行为";
            var rows = page.AddRows(section, attach: false);
            Assert.True(rows.IsLoaded);
            Assert.Throws<TimeoutException>(() => context.Await(ShellNavigationProbe.WaitForSettingsRowsForContract(page, rows)));
            page.AttachRowsForContract(rows);
            context.Await(ShellNavigationProbe.WaitForSettingsRowsForContract(page, rows));
            Assert.True(page.HasConditionalTransitions(rows));
        }));
        Test("真实截图卡原地更新WebP行，格式与无损恢复原偏好、上级对象保留", () => WithScreenshot((_, fixture, page, section, rows) =>
        {
            ShellNavigationProbe.BeginVisitForContract(page);
            var collection = ShellRuntime.Current.Get<object>(section, "Rows");
            var control = Row(fixture.Vm, "WebP 无损");
            ToggleLossless(fixture.Vm);
            Assert.False(Labels(section).Contains("WebP 质量"));
            Assert.False(Labels(section).Contains("WebP 压缩"));
            Assert.True(page.HasConditionalMotion(rows));
            Assert.True(ReferenceEquals(control, Row(fixture.Vm, "WebP 无损")));
            ToggleLossless(fixture.Vm);
            Assert.True(Labels(section).Contains("WebP 质量"));
            Assert.True(ReferenceEquals(collection, ShellRuntime.Current.Get<object>(section, "Rows")));
            fixture.Settings.Settings.Mpv.ScreenshotFormat = "png";
            ShellRuntime.Current.Invoke(fixture.Vm, "RefreshScreenshotCard");
            Assert.False(Labels(section).Any(label => label.StartsWith("WebP", StringComparison.Ordinal)));
            fixture.Settings.Settings.Mpv.ScreenshotFormat = "webp";
            ShellRuntime.Current.Invoke(fixture.Vm, "RefreshScreenshotCard");
            Assert.True(Labels(section).Contains("WebP 质量"));
            Assert.Equal(73, fixture.Settings.Settings.Mpv.ScreenshotWebpQuality);
            Assert.Equal(2, fixture.Settings.Settings.Mpv.ScreenshotWebpCompression);
        }));
        Test("Hide仍Loaded后重入不替换草稿；重复重入不重复订阅分类或动效", () => WithPage((_, fixture, page) =>
        {
            var sections = ShellRuntime.Current.Get<object>(fixture.Vm, "Sections");
            page.RaiseLoaded();
            ShellNavigationProbe.BeginVisitForContract(page);
            page.SelectedCategory = "界面";
            var count = page.HostedReads;
            page.ReleaseHosted();
            Assert.True(page.IsLoaded);
            page.SelectedCategory = "字幕";
            Assert.Equal(count, page.HostedReads);
            ShellNavigationProbe.BeginVisitForContract(page);
            ShellNavigationProbe.BeginVisitForContract(page);
            var listeners = (Delegate?)typeof(HomeMotion).GetField("LevelChanged", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null);
            Assert.Equal(1, listeners!.GetInvocationList().Count(callback => ReferenceEquals(callback.Target, page)));
            page.SelectedCategory = "视频输出";
            Assert.Equal(count + 1, page.HostedReads);
            Assert.True(ReferenceEquals(sections, ShellRuntime.Current.Get<object>(fixture.Vm, "Sections")));
        }));
        Test("分类切换复位滚动，同页重开保留位置，托管页也使用短促刷新", () => WithPage((_, _, page) =>
        {
            page.RaiseLoaded();
            ShellNavigationProbe.BeginVisitForContract(page);
            page.AddEntranceSection();
            page.SelectedCategory = "界面";
            page.DispatcherQueue.Drain();
            var resets = page.SettingsScroll.ScrollResets;
            Assert.True(resets > 0);
            page.QueueEntranceForContract();
            page.DispatcherQueue.Drain();
            Assert.Equal(resets, page.SettingsScroll.ScrollResets);
            page.SelectedCategory = "字幕";
            page.DispatcherQueue.Drain();
            Assert.Equal(resets + 1, page.SettingsScroll.ScrollResets);
            Assert.True(SettingsPage.PageTransitionDurationMs <= 200);
            var hosted = new FrameworkElement { XamlRoot = new() };
            page.AddVisual(hosted);
            HomeMotion.Reveal(hosted);
            Assert.True(hosted.RenderTransform is TranslateTransform { Y: SettingsPage.PageTransitionDistance });
            var hostedBoard = Storyboard.Active.Single(board => board.Children.Any(animation => ReferenceEquals(animation.Target, hosted)));
            Assert.True(hostedBoard.Children.All(animation => animation.Duration.TimeSpan == TimeSpan.FromMilliseconds(180) && animation.BeginTime == TimeSpan.Zero));
            HomeMotion.Stop(hosted);
            var ordinary = new FrameworkElement { XamlRoot = new() };
            HomeMotion.Reveal(ordinary);
            var ordinaryBoard = Storyboard.Active.Single(board => board.Children.Any(animation => ReferenceEquals(animation.Target, ordinary)));
            Assert.True(ordinaryBoard.Children.All(animation => animation.Duration.TimeSpan == TimeSpan.FromMilliseconds((int)typeof(HomeMotion).GetField("DurationMs", BindingFlags.Static | BindingFlags.NonPublic)!.GetRawConstantValue()!)));
            HomeMotion.Stop(ordinary);
            page.ReleaseHosted();
        }));
        Test("设置分类在调度器繁忙和反复选择时也不会出现整页透明帧", () => WithPage((_, _, page) =>
        {
            page.RaiseLoaded();
            var section = page.AddEntranceSection();
            ShellNavigationProbe.BeginVisitForContract(page);
            foreach (var category in new[] { "关于", "字幕", "界面" })
            {
                page.SelectedCategory = category;
                Assert.True(page.SettingsContent.Opacity >= 0.6);
            }
            page.DispatcherQueue.Drain();
            Assert.Equal(1d, page.SettingsContent.Opacity);
            Assert.True(section.Opacity is >= 0.6 and < 1);
            Storyboard.CompleteAll();
            Assert.Equal(1d, section.Opacity);
            page.ReleaseHosted();
        }));
        Test("隐藏前排队分类动画在Hide后失效；重入新分类正常开始", () => WithPage((_, _, page) =>
        {
            page.RaiseLoaded();
            var section = page.AddEntranceSection();
            ShellNavigationProbe.BeginVisitForContract(page);
            page.SelectedCategory = "界面";
            page.ReleaseHosted();
            page.DispatcherQueue.Drain();
            Assert.Equal(1d, section.Opacity);
            Assert.Equal(0, Storyboard.Count);
            ShellNavigationProbe.BeginVisitForContract(page);
            page.SelectedCategory = "字幕";
            page.DispatcherQueue.Drain();
            Assert.True(section.Opacity is >= 0.6 and < 1, "设置快速切换时分组不该退到全透明");
            Assert.True(section.RenderTransform is TranslateTransform { Y: > 0 });
        }));
        Test("Drain前重复排队和Loaded仍保留唯一分类滚动复位", () => WithPage((_, _, page) =>
        {
            ShellNavigationProbe.BeginVisitForContract(page);
            page.AddEntranceSection();
            page.SelectedCategory = "界面";
            page.RaiseLoaded();
            page.QueueEntranceForContract();
            page.RaiseLoaded();
            Assert.Equal(0, page.SettingsScroll.ScrollResets);
            Assert.True(page.DispatcherQueue.Count >= 3);
            page.DispatcherQueue.Drain();
            Assert.Equal(1, page.SettingsScroll.ScrollResets);
            Assert.True(page.SettingsScroll.LastDisableAnimation);
            page.RaiseLoaded();
            page.QueueEntranceForContract();
            page.DispatcherQueue.Drain();
            Assert.Equal(1, page.SettingsScroll.ScrollResets, "同页Loaded不能再次复位");
            page.SelectedCategory = "字幕";
            page.QueueEntranceForContract();
            page.RaiseLoaded();
            page.DispatcherQueue.Drain();
            Assert.Equal(2, page.SettingsScroll.ScrollResets);
        }));
        Test("切分类后立刻关动画仍回顶一次，排队期间重新开启不补播", () => WithPage((_, _, page) =>
        {
            ShellNavigationProbe.BeginVisitForContract(page);
            page.RaiseLoaded();
            var section = page.AddEntranceSection();
            page.DispatcherQueue.Drain();
            var resets = page.SettingsScroll.ScrollResets;
            page.SelectedCategory = "快捷键";
            HomeMotion.ApplyPreference(false);
            Assert.Equal(1d, page.SettingsContent.Opacity);
            HomeMotion.ApplyPreference(true);
            page.DispatcherQueue.Drain();
            Assert.Equal(resets + 1, page.SettingsScroll.ScrollResets, "禁动画不能取消新分类的滚动复位");
            Assert.Equal(1d, section.Opacity);
            Assert.Equal(0, Storyboard.Count);
            page.SelectedCategory = "字幕";
            page.DispatcherQueue.Drain();
            Assert.True(section.Opacity is >= 0.6 and < 1);
            Assert.Equal(resets + 2, page.SettingsScroll.ScrollResets);
        }));
        Test("关动画时切分类，排队期间重新开启只处理滚动", () => WithPage((_, _, page) =>
        {
            ShellNavigationProbe.BeginVisitForContract(page);
            page.RaiseLoaded();
            page.DispatcherQueue.Drain();
            var section = page.AddEntranceSection();
            var resets = page.SettingsScroll.ScrollResets;
            HomeMotion.ApplyPreference(false);
            page.SelectedCategory = "快捷键";
            HomeMotion.ApplyPreference(true);
            page.DispatcherQueue.Drain();
            Assert.Equal(resets + 1, page.SettingsScroll.ScrollResets);
            Assert.Equal(1d, section.Opacity, "重新开启动画不应补播已切换的分类");
            Assert.Equal(0, Storyboard.Count);
        }));
        Test("切分类布局时隐藏窗口，旧回调不重启分组或记录滚动", () => WithPage((_, _, page) =>
        {
            ShellNavigationProbe.BeginVisitForContract(page);
            page.RaiseLoaded();
            page.DispatcherQueue.Drain();
            var section = page.AddEntranceSection();
            var resets = page.SettingsScroll.ScrollResets;
            page.SettingsContent.OnUpdateLayout = page.ReleaseHosted;
            page.SelectedCategory = "快捷键";
            page.DispatcherQueue.Drain();
            Assert.Equal(1d, section.Opacity, "窗口隐藏后不得恢复分组动画");
            Assert.Equal(0, Storyboard.Count);
            Assert.Equal(resets, page.SettingsScroll.ScrollResets);
            page.SettingsContent.OnUpdateLayout = null;
            ShellNavigationProbe.BeginVisitForContract(page);
            page.QueueEntranceForContract();
            page.DispatcherQueue.Drain();
            Assert.Equal(resets + 1, page.SettingsScroll.ScrollResets);
            Assert.True(section.Opacity is >= 0.6 and < 1);
        }));
        Test("布局时切到另一分类，旧回调不抢首帧和滚动，异常也不取消新队列", () => WithPage((_, _, page) =>
        {
            ShellNavigationProbe.BeginVisitForContract(page);
            page.RaiseLoaded();
            page.DispatcherQueue.Drain();
            var section = page.AddEntranceSection();
            foreach (var fail in new[] { false, true })
            {
                var resets = page.SettingsScroll.ScrollResets;
                page.SettingsContent.OnUpdateLayout = () =>
                {
                    page.SettingsContent.OnUpdateLayout = null;
                    page.SelectedCategory = fail ? "界面" : "字幕";
                    if (fail) throw new InvalidOperationException("旧分类布局已失效");
                };
                page.SelectedCategory = "快捷键";
                page.DispatcherQueue.DrainOne();
                Assert.True(page.SettingsContent.Opacity is >= 0.6 and < 1, "旧回调清掉了新一轮首帧");
                Assert.Equal(resets, page.SettingsScroll.ScrollResets);
                Assert.Equal(0, Storyboard.Count);
                page.DispatcherQueue.Drain();
                Assert.Equal(resets + 1, page.SettingsScroll.ScrollResets);
                Assert.Equal(1d, page.SettingsContent.Opacity);
                Assert.True(section.Opacity is >= 0.6 and < 1);
                Storyboard.CompleteAll();
            }
        }));
        Test("分类首帧排队中仅切 GPU，不取消同档入场或重置滚动两次", () => WithPage((_, _, page) =>
        {
            ShellNavigationProbe.BeginVisitForContract(page);
            page.RaiseLoaded();
            page.DispatcherQueue.Drain();
            var section = page.AddEntranceSection();
            foreach (var level in new[] { UiAnimationLevel.Full, UiAnimationLevel.Reduced })
            {
                HomeMotion.ApplyPreference(level, false);
                var resets = page.SettingsScroll.ScrollResets;
                page.SelectedCategory = level == UiAnimationLevel.Full ? "界面" : "字幕";
                Assert.Equal(0.68, page.SettingsContent.Opacity);
                HomeMotion.ApplyPreference(level, true);
                Assert.Equal(0.68, page.SettingsContent.Opacity, "GPU 偏好不应撤销已经排队的常规分类入场");
                page.DispatcherQueue.Drain();
                Assert.Equal(resets + 1, page.SettingsScroll.ScrollResets);
                var board = HomeMotion.CurrentBoard(section);
                Assert.NotNull(board);
                Storyboard.Advance(36);
                HomeMotion.ApplyPreference(level, false);
                Assert.True(ReferenceEquals(board, HomeMotion.CurrentBoard(section)));
                Storyboard.CompleteAll();
                Assert.Equal(1d, section.Opacity);
            }
        }));
        Test("Windows 后台关动画优先清除排队首帧，保留搜索定位并释放监听", () => WithPage((_, _, page) =>
        {
            page.RaiseLoaded();
            ShellNavigationProbe.BeginVisitForContract(page);
            var section = page.AddEntranceSection();
            var subscriptions = Windows.UI.ViewManagement.UISettings.Subscribers;
            page.SelectedCategory = "快捷键";
            page.PendingSearchForContract = true; // 正式搜索先选分类，随后登记这一行的定位请求。
            page.DispatcherQueue.HasThreadAccess = false;
            Windows.UI.ViewManagement.UISettings.SystemAnimations = false;
            Windows.UI.ViewManagement.UISettings.SystemAnimations = true;
            page.DispatcherQueue.DrainOne();
            Assert.Equal(1d, page.SettingsContent.Opacity);
            Assert.Equal(1d, section.Opacity, "旧队列未因系统关动画失效");
            page.DispatcherQueue.Drain();
            Assert.Equal(0, Storyboard.Count);
            Assert.Equal(0, page.SettingsScroll.ScrollResets);
            Assert.Equal(subscriptions, Windows.UI.ViewManagement.UISettings.Subscribers);
            page.PendingSearchForContract = false;
            page.SelectedCategory = "字幕";
            page.DispatcherQueue.Drain();
            Assert.True(section.Opacity is >= 0.6 and < 1);
            Storyboard.CompleteAll();
            Assert.Equal(subscriptions, Windows.UI.ViewManagement.UISettings.Subscribers);
        }));
        Test("搜索负责滚动时分类入场不再抢零偏移，正常分类仍复位", () => WithPage((_, _, page) =>
        {
            ShellNavigationProbe.BeginVisitForContract(page);
            page.RaiseLoaded();
            page.AddEntranceSection();
            page.SelectedCategory = "界面";
            page.PendingSearchForContract = true;
            page.DispatcherQueue.Drain();
            Assert.Equal(0, page.SettingsScroll.ScrollResets);
            page.SelectedCategory = "字幕";
            Assert.False(page.PendingSearchForContract, "切换分类后仍保留旧搜索定位");
            page.DispatcherQueue.Drain();
            Assert.Equal(1, page.SettingsScroll.ScrollResets);
        }));
        Test("分类队列拒绝或Layout失败不记完成，重试仍复位", () => WithPage((_, _, page) =>
        {
            ShellNavigationProbe.BeginVisitForContract(page);
            page.RaiseLoaded();
            page.DispatcherQueue.Drain();
            var resets = page.SettingsScroll.ScrollResets;
            page.DispatcherQueue.RejectEnqueue = true;
            page.SelectedCategory = "界面";
            Assert.Equal(1d, page.SettingsContent.Opacity);
            page.DispatcherQueue.RejectEnqueue = false;
            page.SettingsContent.OnUpdateLayout = () => throw new InvalidOperationException("离线Layout失败");
            page.QueueEntranceForContract();
            page.DispatcherQueue.Drain();
            Assert.Equal(resets, page.SettingsScroll.ScrollResets);
            Assert.Equal(1d, page.SettingsContent.Opacity);
            page.SettingsContent.OnUpdateLayout = null;
            page.QueueEntranceForContract();
            page.DispatcherQueue.Drain();
            Assert.Equal(resets + 1, page.SettingsScroll.ScrollResets);
        }));
        Test("Rows wrapper稳定枚举真实身份与类型，容器不因显隐重建", () => WithScreenshot((_, fixture, page, section, rows) =>
        {
            var wrapper = (Momoka.Shell.ViewModels.SettingSection)rows.Tag!;
            var actual = ShellRuntime.Current.Get<IList>(section, "Rows");
            var collection = wrapper.Rows;
            Assert.True(ReferenceEquals(actual, collection.Inner));
            Assert.Equal(actual.Count, collection.Count);
            for (var index = 0; index < actual.Count; index++)
            {
                Assert.True(ReferenceEquals(actual[index], collection[index].Inner));
                Assert.True(ReferenceEquals(collection[index], collection.ElementAt(index)));
                Assert.Equal(actual[index]!.GetType(), collection[index].GetType().GenericTypeArguments.Single());
                Assert.Equal(ShellRuntime.Current.Get<string>(actual[index]!, "Label"), collection[index].Label);
                Assert.True(ReferenceEquals(rows.ContainerFromItem(actual[index]!), rows.ContainerFromItem(collection[index])));
            }
            var control = collection.Single(row => row.Label == "WebP 无损");
            var container = rows.ContainerFromItem(control);
            ToggleLossless(fixture.Vm);
            ToggleLossless(fixture.Vm);
            Assert.True(ReferenceEquals(collection, wrapper.Rows));
            Assert.True(ReferenceEquals(control, collection.Single(row => row.Label == "WebP 无损")));
            Assert.True(ReferenceEquals(container, rows.ContainerFromItem(control)));
            Assert.Equal(actual.Count, collection.Count);
        }));
        Test("快捷键检索只显示当前匹配行，连续缩小和放宽查询不创建旧行淡出副本", () => WithPage((_, fixture, page) =>
        {
            var runtime = ShellRuntime.Current;
            var sections = ((IEnumerable<object>)runtime.Invoke(fixture.Vm, "ShortcutSections")!).ToArray();
            foreach (var item in sections) runtime.List(fixture.Vm, "Sections").Add(item);
            page.SelectedCategory = "快捷键";
            var section = sections.Single(item => runtime.Get<string>(item, "Title") == "字幕");
            var rows = page.AddRows(section);
            var original = runtime.List(section, "Rows").Count;
            Assert.True(original > 1);
            var before = Popup.Created.Count;
            foreach (var query in new[] { "Alt + [", "", "Alt + [" })
            {
                runtime.Set(fixture.Vm, "ShortcutSearchQuery", query);
                rows.UpdateLayout();
                var visible = runtime.List(section, "Rows");
                Assert.Equal(query.Length > 0 ? 1 : original, visible.Count);
                if (visible.Count == 1) Assert.Equal("subtitle-scale-down", runtime.Get<string>(visible[0]!, "Id"));
                Assert.True(page.IsContentMotionSettled, "计数已变，旧快捷键行仍在等待淡出");
                rows.DispatcherQueue.Drain();
                Assert.Equal(before, Popup.Created.Count);
                Assert.False(page.HasConditionalTransitions(rows));
                Assert.True(rows.ItemContainerTransitions is { Count: 0 });
            }
        }));
        Test("真实混合设置只绑定独立展示快照，写入副本不触发原设置回调", () => WithPage((_, fixture, page) =>
        {
            var runtime = ShellRuntime.Current;
            var callbacks = 0;
            Action invoked = () => callbacks++;
            Action<double> write = _ => callbacks++;
            Func<double> read = () => { callbacks++; return 4d; };
            object Number(string label, double value) => runtime.New("SettingNumberRow", label, "说明", 0d, 10d, value, write, read, invoked, invoked);
            var number = Number("普通数字", 4d);
            runtime.Set(number, "IsSubordinate", true);
            var reset = Number("可重置数字", 5d);
            runtime.Set(reset, "ResetSize", invoked);
            var slider = runtime.New("SettingSliderRow", "普通滑块", null, 1d, 10d, 2d, 3d, write, invoked, invoked);
            var toggle = runtime.New("SettingToggleRow", "普通开关", "", true, (Action<bool>)(_ => callbacks++), invoked, invoked);
            var secret = runtime.New("SettingSecretRow", "测试草稿", (Func<string, bool>)(_ => { callbacks++; return false; }),
                (Func<bool>)(() => { callbacks++; return false; }), null);
            runtime.Set(secret, "Draft", "匿名输入");
            var command = runtime.New("SettingFactRow", "测试命令", null, "", "执行", invoked);
            var choices = Array.CreateInstance(runtime.Type("SettingChoice"), 1);
            choices.SetValue(runtime.New("SettingChoice", "可选", invoked), 0);
            var choice = runtime.New("SettingChoiceRow", "正常选择", null, choices, choices.GetValue(0), invoked, invoked);
            runtime.Set(choice, "CanWrite", (Func<bool>)(() => { callbacks++; return true; }));
            var empty = runtime.New("SettingChoiceRow", "尚未选择", null, choices, null, invoked, invoked);
            var foreign = runtime.New("SettingChoiceRow", "未知选择", null, choices,
                runtime.New("SettingChoice", "已失效", invoked), invoked, invoked);
            var tail = runtime.New("SettingFactRow", "保留行", null, "", null, null);
            object[] input = [number, reset, slider, toggle, secret, command, Number("空数字", double.NaN), empty, foreign, choice, tail];
            var source = Array.CreateInstance(runtime.Type("SettingRow"), input.Length);
            for (var i = 0; i < input.Length; i++) source.SetValue(input[i], i);
            var section = runtime.New("SettingSection", "播放行为", "匿名混合卡", "", source);
            runtime.List(fixture.Vm, "Sections").Add(section);
            page.SelectedCategory = "播放行为";
            var rows = page.AddRows(section);
            var actual = runtime.List(section, "Rows");
            var before = Popup.Created.Count;
            while (actual.Count > 1) actual.RemoveAt(actual.Count - 2);
            rows.DispatcherQueue.Drain();
            var canvas = (Canvas)Popup.Created.Skip(before).Single().Child!;
            var copies = canvas.Children.OfType<ContentPresenter>().Select(copy => ((Momoka.Shell.ViewModels.SettingRow)copy.Content!).Inner).ToArray();
            Assert.Equal(4, copies.Length);
            // 重新应用相同值时，最终偏好和保存次数可能都不变。直接计数原选项与写入守卫是否被调用。
            var displayChoice = copies.Single(item => item.GetType() == choice.GetType());
            var displayItem = runtime.Get<object>(displayChoice, "Selected");
            var displayOptions = runtime.List(displayChoice, "Choices");
            Assert.Equal(1, displayOptions.Count);
            Assert.True(ReferenceEquals(displayItem, displayOptions[0]));
            Assert.False(ReferenceEquals(displayItem, choices.GetValue(0)));
            runtime.Invoke(displayItem, "Apply");
            var notifications = 0;
            ((System.ComponentModel.INotifyPropertyChanged)displayChoice).PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == "Selected") notifications++;
            };
            runtime.Set(displayChoice, "Selected", null);
            runtime.Set(displayChoice, "Selected", displayItem);
            runtime.Set(displayChoice, "Selected", choices.GetValue(0));
            Assert.Equal(0, notifications, "拒绝离场下拉的空选择和外来选项时，不可重入原绑定");
            Assert.True(ReferenceEquals(displayItem, runtime.Get<object>(displayChoice, "Selected")));
            Assert.Equal(0, callbacks);
            foreach (var original in new[] { number, slider, toggle })
            {
                var snapshot = copies.Single(item => item.GetType() == original.GetType());
                Assert.False(ReferenceEquals(original, snapshot));
                foreach (var property in new[] { "Label", "Note", "IsFirstRow", "IsSubordinate" })
                    Assert.Equal(runtime.Get<object>(original, property), runtime.Get<object>(snapshot, property));
                if (ReferenceEquals(original, toggle))
                {
                    Assert.True(runtime.Get<bool>(snapshot, "IsOn"));
                    runtime.Set(snapshot, "IsOn", false);
                    Assert.True(runtime.Get<bool>(original, "IsOn"));
                }
                else
                {
                    foreach (var property in new[] { "Minimum", "Maximum", "Value", ReferenceEquals(original, slider) ? "Step" : "Placeholder" })
                        Assert.Equal(runtime.Get<object>(original, property), runtime.Get<object>(snapshot, property));
                    var initial = runtime.Get<double>(original, "Value");
                    runtime.Set(snapshot, "Value", 7d);
                    Assert.Equal(initial, runtime.Get<double>(original, "Value"));
                }
            }
            Assert.Equal(0, callbacks);
            Assert.Equal("匿名输入", runtime.Get<string>(secret, "Draft"));
            CompositionTarget.CapturePending()();
            rows.DispatcherQueue.Drain();
            Storyboard.Advance(160);
            Assert.True(page.IsContentMotionSettled);
            Assert.Equal(0, callbacks);
            runtime.Set(number, "Value", 8d);
            Assert.Equal(4, callbacks, "原行仍须写入、保存、读回并联动各一次");
        }));
        Test("真实截图目录编辑行离树时不创建淡出模板，补位仍按时结束", () => WithScreenshot((_, fixture, page, section, rows) =>
        {
            var runtime = ShellRuntime.Current;
            var actual = runtime.List(section, "Rows");
            Assert.Equal(runtime.Type("SettingTextRow"), actual[0]!.GetType());
            var before = Popup.Created.Count;
            var writes = fixture.Settings.Writes;
            actual.RemoveAt(0);
            rows.DispatcherQueue.Drain();
            Assert.Equal(before, Popup.Created.Count);
            Assert.Equal(0, CompositionTarget.Observers);
            Assert.True(Storyboard.Active.Single().Children.Any(track => track.Property == "Y"));
            Storyboard.Advance(160);
            Assert.True(page.IsContentMotionSettled);
            Assert.Equal(writes, fixture.Settings.Writes);
        }));
        Test("实际删除淡出补位与高度请求同为160ms，Completed直接落定", () => WithScreenshot((_, fixture, page, section, rows) =>
        {
            var actual = ShellRuntime.Current.Get<IList>(section, "Rows");
            var removed = actual[1]!;
            var survivor = actual[2]!;
            var container = rows.ContainerFromItem(survivor)!;
            var target = (FrameworkElement)VisualTreeHelper.GetChild(container, 0);
            Assert.True(ReferenceEquals(DependencyProperty.UnsetValue, target.ReadLocalValue(UIElement.RenderTransformProperty)));
            actual.RemoveAt(1);
            Assert.True(page.HasConditionalMotion(rows));
            rows.DispatcherQueue.Drain();
            Assert.True(page.HasConditionalMotion(rows));
            Assert.Equal(0, Storyboard.Count);
            Assert.Equal(1, CompositionTarget.Observers);
            CompositionTarget.CapturePending()();
            Assert.Equal(0, CompositionTarget.Observers);
            Assert.Equal(0, Storyboard.Count);
            rows.DispatcherQueue.Drain();
            Assert.True(ReferenceEquals(container, rows.ContainerFromItem(survivor)));
            Assert.True(rows.ItemContainerTransitions is { Count: 0 });
            Assert.True(page.HasConditionalTransitions(rows), "兼容名字表示可控动画可用，不是系统Transition");
            var board = Storyboard.Active.Single();
            Assert.True(board.Children.Any(animation => animation.Property == "Opacity"));
            Assert.True(board.Children.Any(animation => animation.Property == "Y"));
            var clip = ((Border)VisualTreeHelper.GetParent(rows)!).Clip!;
            Assert.True(clip.Transform is TranslateTransform { Y: 40 });
            Assert.True(board.Children.Any(animation => ReferenceEquals(animation.Target, clip.Transform) && animation.Property == "Y"));
            Assert.True(board.Children.All(animation => animation.Property != "Height" && !animation.EnableDependentAnimation));
            Assert.True(board.Children.All(animation => animation.Duration.TimeSpan == TimeSpan.FromMilliseconds(160) && animation.BeginTime == TimeSpan.Zero));
            var popup = Popup.Created.Last();
            Assert.True(popup.IsOpen);
            var copy = ((Canvas)popup.Child!).Children.OfType<ContentPresenter>().Single();
            var runtime = ShellRuntime.Current;
            var snapshot = ((Momoka.Shell.ViewModels.SettingRow)copy.Content!).Inner;
            Assert.Equal(runtime.Type("SettingChoiceRow"), snapshot.GetType());
            Assert.False(ReferenceEquals(removed, snapshot));
            var selected = runtime.Get<object>(removed, "Selected");
            var displayed = runtime.Get<object>(snapshot, "Selected");
            var choices = runtime.Get<IEnumerable>(snapshot, "Choices").Cast<object>().ToArray();
            Assert.True(ReferenceEquals(choices.Single(), displayed));
            Assert.False(ReferenceEquals(selected, displayed));
            Assert.Equal(runtime.Get<string>(selected, "Label"), runtime.Get<string>(displayed, "Label"));
            var writes = fixture.Settings.Writes;
            runtime.Set(snapshot, "Selected", null);
            runtime.Set(snapshot, "Selected", runtime.Get<IEnumerable>(removed, "Choices").Cast<object>().First(item => !ReferenceEquals(item, selected)));
            runtime.Invoke(displayed, "Apply");
            Assert.True(ReferenceEquals(displayed, runtime.Get<object>(snapshot, "Selected")));
            Assert.True(ReferenceEquals(selected, runtime.Get<object>(removed, "Selected")));
            Assert.Equal("webp", fixture.Settings.Settings.Mpv.ScreenshotFormat);
            Assert.Equal(writes, fixture.Settings.Writes);
            foreach (var element in Elements(popup).OfType<UIElement>())
            {
                Assert.False(element.IsHitTestVisible);
                Assert.False(element.IsTabStop);
                if (!ReferenceEquals(element, popup)) Assert.Equal(AccessibilityView.Raw, AutomationProperties.GetAccessibilityView(element));
            }
            Storyboard.Advance(159);
            Assert.True(page.HasConditionalMotion(rows));
            Storyboard.Advance(1);
            Assert.True(page.IsContentMotionSettled);
            Assert.Equal(0, board.CompletionSubscriptions);
            Assert.False(popup.IsOpen);
            Assert.Null(popup.Child);
            Assert.True(ReferenceEquals(DependencyProperty.UnsetValue, target.ReadLocalValue(UIElement.RenderTransformProperty)));
            var surface = (Border)VisualTreeHelper.GetParent(rows)!;
            Assert.True(double.IsNaN(surface.Height));
            Assert.Null(surface.Clip);
        }));
        Test("替换行动画不受旧Completed清理，Release取消副本和队列", () => WithScreenshot((_, _, page, section, rows) =>
        {
            var actual = ShellRuntime.Current.Get<IList>(section, "Rows");
            var first = actual[1]!;
            actual.RemoveAt(1);
            rows.DispatcherQueue.Drain();
            Assert.True(page.HasConditionalMotion(rows));
            Assert.Equal(0, Storyboard.Count);
            Assert.Equal(1, CompositionTarget.Observers);
            CompositionTarget.CapturePending()();
            Assert.Equal(0, CompositionTarget.Observers);
            Assert.Equal(0, Storyboard.Count);
            rows.DispatcherQueue.Drain();
            var old = Storyboard.Active.Single();
            var posted = old.CapturePostedCompletion();
            Storyboard.Advance(36); // 首帧零时刻反向无需重新播，先让旧副本实际淡出一段。
            actual.Insert(1, first);
            rows.DispatcherQueue.Drain();
            var current = Storyboard.Active.Single();
            Assert.False(ReferenceEquals(old, current));
            posted();
            Assert.True(page.HasConditionalMotion(rows));
            Assert.True(ReferenceEquals(current, Storyboard.Active.Single()));
            page.ReleaseHosted();
            Assert.Equal(0, Storyboard.Count);
            Assert.Equal(0, current.CompletionSubscriptions);
            Assert.True(Popup.Created.All(popup => !popup.IsOpen && popup.Child is null));
            rows.DispatcherQueue.Drain();
            Assert.True(page.IsContentMotionSettled);
        }));
        Test("从属行淡入中途切 GPU 继续原时钟，换档或关闭立即退出且旧回调不改结果", () =>
        {
            const UiAnimationLevel full = UiAnimationLevel.Full, reduced = UiAnimationLevel.Reduced;
            foreach (var (from, gpu, to, target) in new[]
            {
                (full, false, full, true), (full, true, reduced, true), (reduced, true, reduced, false),
                (reduced, false, full, false), (full, false, UiAnimationLevel.Off, false)
            })
            {
                WithScreenshot((_, _, page, section, rows) =>
                {
                    var actual = ShellRuntime.Current.Get<IList>(section, "Rows");
                    var first = actual[0]!;
                    HomeMotion.ApplyPreference(UiAnimationLevel.Off, gpu);
                    actual.RemoveAt(0);
                    rows.UpdateLayout();
                    HomeMotion.ApplyPreference(from, gpu);
                    actual.Insert(0, first);
                    rows.DispatcherQueue.Drain();
                    var board = Storyboard.Active.Single();
                    var posted = board.CapturePostedCompletion();
                    var surface = (Border)VisualTreeHelper.GetParent(rows)!;
                    Storyboard.Advance(36);
                    Assert.True(page.HasConditionalMotion(rows));
                    Assert.True(surface.Clip is not null);
                    Assert.Equal(1, board.Children.Count(item => item.Property == "Opacity"));
                    var motion = page.ConditionalMotionFor(rows)!;
                    Assert.Equal((double?)0, motion.AddedFromOpacity, "关闭时移除过的行被误认成留在原位");
                    var began = motion.LastBeganAt;
                    HomeMotion.ApplyPreference(to, target);
                    if (from == to)
                    {
                        Assert.True(ReferenceEquals(board, Storyboard.Active.Single()));
                        Assert.Equal(1, board.CompletionSubscriptions);
                        Assert.Equal(0L, motion.LastEndedAt);
                        Assert.Equal(began, motion.LastBeganAt);
                        Assert.True(surface.Clip is not null);
                        Storyboard.Advance((from == reduced ? 100 : 160) - 37);
                        Assert.True(ReferenceEquals(board, Storyboard.Active.Single()));
                        Storyboard.Advance(1);
                    }
                    var end = motion.LastEndedAt;
                    Assert.True(end >= motion.LastBeganAt && motion.LastBeganAt > 0);
                    Assert.True(page.IsContentMotionSettled);
                    Assert.Equal(0, board.CompletionSubscriptions);
                    Assert.Equal(0, Storyboard.Count);
                    Assert.Null(surface.Clip);
                    Assert.True(double.IsNaN(surface.Height));
                    posted();
                    Storyboard.Advance(200);
                    Assert.Equal(end, motion.LastEndedAt);
                    Assert.True(page.IsContentMotionSettled);
                    Assert.True(ReferenceEquals(first, actual[0]));
                    Assert.Equal(to, HomeMotion.PreferenceLevel);
                    Assert.Equal(target, HomeMotion.GpuPreferenceEnabled);
                });
            }
        });
        Test("缓存窗口隐藏时释放行监听，重开只恢复一次，切换分类不断开", () => WithScreenshot((_, fixture, page, _, rows) =>
        {
            ShellNavigationProbe.BeginVisitForContract(page);
            for (var round = 0; round < 2; round++)
            {
                Assert.Equal(1, Windows.UI.ViewManagement.UISettings.Subscribers);
                ToggleLossless(fixture.Vm);
                Assert.True(page.HasConditionalMotion(rows));
                page.ReleaseHosted();
                page.ReleaseHosted();
                Assert.True(rows.IsLoaded);
                Assert.Equal(0, Windows.UI.ViewManagement.UISettings.Subscribers);
                Assert.Equal(0, rows.PropertySubscriptions);
                ToggleLossless(fixture.Vm);
                rows.UpdateLayout();
                rows.DispatcherQueue.Drain();
                Assert.True(page.IsContentMotionSettled);
                Assert.Equal(0, Storyboard.Count);
                ShellNavigationProbe.BeginVisitForContract(page);
                ShellNavigationProbe.BeginVisitForContract(page);
                Assert.Equal(1, Windows.UI.ViewManagement.UISettings.Subscribers);
                Assert.Equal(1, rows.PropertySubscriptions);
                Assert.True(page.IsContentMotionSettled);
                page.SelectedCategory = "界面";
                page.SelectedCategory = "播放行为";
                page.DispatcherQueue.Drain();
                page.CompleteRows();
                Assert.True(page.HasConditionalTransitions(rows));
            }
        }));
        Test("祖先隐藏和后台系统减少动画及时取消真实行队列", () => WithScreenshot((_, fixture, page, _, rows) =>
        {
            ToggleLossless(fixture.Vm);
            Assert.True(page.HasConditionalMotion(rows));
            page.SettingsLayout.Visibility = Visibility.Collapsed;
            Assert.False(page.HasConditionalMotion(rows));
            rows.DispatcherQueue.Drain();
            Assert.Equal(0, Storyboard.Count);
            page.SettingsLayout.Visibility = Visibility.Visible;
            ToggleLossless(fixture.Vm);
            rows.DispatcherQueue.HasThreadAccess = false;
            Windows.UI.ViewManagement.UISettings.SystemAnimations = false;
            Assert.True(rows.DispatcherQueue.Count >= 2);
            rows.DispatcherQueue.DrainOne(); // 系统 High 通知必须先于排队的行动画。
            Assert.False(page.HasConditionalMotion(rows));
            Assert.False(page.HasConditionalTransitions(rows));
            rows.DispatcherQueue.Drain();
            Assert.Equal(0, Storyboard.Count);
            page.ReleaseHosted();
            Assert.False(page.HasConditionalMotion(rows));
            Assert.Equal(0, Windows.UI.ViewManagement.UISettings.Subscribers, "缓存窗口尚未卸载，隐藏就应解除系统动效监听");
            Assert.Equal(0, rows.PropertySubscriptions);
            rows.RaiseUnloaded();
            Assert.Equal(0, Windows.UI.ViewManagement.UISettings.Subscribers);
            Assert.Equal(0, rows.PropertySubscriptions);
        }));
        Test("屏外分组不入场；系统关动画仍按原系统偏好不播", () => WithPage((_, _, page) =>
        {
            page.RaiseLoaded();
            var offscreen = page.AddEntranceSection(1200);
            ShellNavigationProbe.BeginVisitForContract(page);
            page.SelectedCategory = "界面";
            page.DispatcherQueue.Drain();
            Assert.Equal(1d, offscreen.Opacity);
            Windows.UI.ViewManagement.UISettings.SystemAnimations = false;
            page.SelectedCategory = "字幕";
            page.DispatcherQueue.Drain();
            Assert.Equal(1d, page.SettingsContent.Opacity);
            Assert.Equal(0, Storyboard.Count);
        }));
    }

    private static string HashFile(string file) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));

    private static void VerifyProductionInputs()
    {
        foreach (var input in SettingsProbeInputs.Sha256)
            Assert.Equal(input.Value, HashFile(Path.Combine(SettingsProbeInputs.SourceRoot, input.Key)), "生产输入已变，必须重新编译：" + input.Key);
    }

    private static string ShellFixtureInput(string supplied, string root)
    {
        var shell = Path.GetFullPath(supplied);
        var local = Path.Combine(Path.GetFullPath(root), "src", "Momoka.Shell", "bin", "x64", "Release", "net10.0-windows10.0.19041.0", "win-x64", "Momoka.dll");
        if (string.Equals(shell, local, StringComparison.OrdinalIgnoreCase)) return shell;
        var expectedSuffix = Path.Combine("src", "Momoka.Shell", "bin", "x64", "Release", "net10.0-windows10.0.19041.0", "win-x64", "Momoka.dll");
        Assert.True(Path.IsPathFullyQualified(supplied) && shell.EndsWith(Path.DirectorySeparatorChar + expectedSuffix, StringComparison.OrdinalIgnoreCase), "外部输入只能是明确主树的标准Release输出");
        Assert.Equal(HashFile(shell), HashFile(local), "本树离线VM副本必须与主树current output字节一致");
        return local; // 保留共享ShellRuntime的本树标准路径验证，不改其控制流。
    }

    private static IEnumerable<DependencyObject> Elements(DependencyObject root)
    {
        yield return root;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
            foreach (var child in Elements(VisualTreeHelper.GetChild(root, index))) yield return child;
    }

    private static void WithPage(Action<FixtureContext, LifetimeFixture, SettingsPage> run, MediaServerKind kind = MediaServerKind.Jellyfin)
    {
        using var context = new FixtureContext();
        using var fixture = new LifetimeFixture(kind);
        var page = fixture.NewCachedPage("主页");
        HomeMotion.ApplyPreference(UiAnimationLevel.Full, false);
        Windows.UI.ViewManagement.UISettings.SystemAnimations = true;
        try { run(context, fixture, page); }
        finally
        {
            page.ReleaseHosted();
            page.DrainRows();
            page.DispatcherQueue.Drain();
            page.CompleteRows();
            page.RaiseUnloaded();
            ShellNavigationProbe.ContractPage = null;
            ShellNavigationProbe.CompleteBeforeWaitReturns = false;
            HomeMotion.ApplyPreference(UiAnimationLevel.Full, false);
            Windows.UI.ViewManagement.UISettings.SystemAnimations = true;
        }
    }

    private static void WithScreenshot(Action<FixtureContext, LifetimeFixture, SettingsPage, object, ItemsControl> run, bool attachRows = true)
    {
        WithPage((context, fixture, page) =>
        {
            var runtime = ShellRuntime.Current;
            fixture.Settings.Settings.Mpv.ScreenshotFormat = "webp";
            fixture.Settings.Settings.Mpv.ScreenshotWebpLossless = false;
            fixture.Settings.Settings.Mpv.ScreenshotWebpQuality = 73;
            fixture.Settings.Settings.Mpv.ScreenshotWebpCompression = 2;
            var section = runtime.Invoke(fixture.Vm, "ScreenshotCard")!;
            runtime.List(fixture.Vm, "Sections").Add(section);
            page.SelectedCategory = "播放行为";
            var rows = page.AddRows(section, attachRows);
            run(context, fixture, page, section, rows);
        });
    }

    private static int RunCoreSettings(string testsPath, string root)
    {
        var expected = Path.Combine(Path.GetFullPath(root), "tests", "Momoka.Tests", "bin", "Release", "net10.0", "Momoka.Tests.dll");
        Assert.Equal(expected, Path.GetFullPath(testsPath), "只执行本树当前 Release Tests DLL");
        Assert.True(File.Exists(testsPath), "必须先成功编译当前 Tests 与 Core");
        var assembly = System.Runtime.Loader.AssemblyLoadContext.Default.LoadFromAssemblyPath(expected);
        Console.WriteLine("本树当前已编译 Core Settings／ServerSettings／StartupEntry 离线相关套件：" + expected);
        foreach (var suite in new[] { "SettingsTests", "ServerSettingsTests", "StartupEntryTests" })
            assembly.GetType("Momoka.Tests." + suite, throwOnError: true)!.GetMethod("Register", BindingFlags.Static | BindingFlags.Public)!.Invoke(null, null);
        return (int)assembly.GetType("Momoka.Tests.TestHarness", throwOnError: true)!.GetMethod("Run", BindingFlags.Static | BindingFlags.Public)!.Invoke(null, null)!;
    }

    private static void SetCapability(Momoka.Services.IServerCapabilities capabilities, string property, object value) =>
        capabilities.GetType().GetProperty(property)!.SetValue(capabilities, value);
    private static void SameStrings(IEnumerable<string> expected, IEnumerable<string> actual) =>
        Assert.Equal(string.Join("|", expected), string.Join("|", actual));
    private static object[] Groups(SettingsPage page) => ((IEnumerable)page.ViewModel.CategoryGroups).Cast<object>().ToArray();
    private static IEnumerable<string> GroupNames(SettingsPage page) => Groups(page).Select(group => ShellRuntime.Current.Get<string>(group, "Name"));
    private static IEnumerable<string> Labels(object section) => ShellRuntime.Current.Get<IEnumerable>(section, "Rows").Cast<object>()
        .Select(row => ShellRuntime.Current.Get<string>(row, "Label"));
    private static object Row(object vm, string label) => ShellRuntime.Current.List(vm, "Sections").Cast<object>()
        .SelectMany(section => ShellRuntime.Current.Get<IEnumerable>(section, "Rows").Cast<object>())
        .Single(row => ShellRuntime.Current.Get<string>(row, "Label") == label);
    private static void ToggleLossless(object vm)
    {
        var row = Row(vm, "WebP 无损");
        ShellRuntime.Current.Set(row, "IsOn", !ShellRuntime.Current.Get<bool>(row, "IsOn"));
    }
}
