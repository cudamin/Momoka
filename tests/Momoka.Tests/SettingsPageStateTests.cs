using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.RegularExpressions;
using System.Windows.Input;
using Momoka.Configuration;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Mpv;
using Momoka.Services;
using Momoka.Theming;

namespace Momoka.Tests;

/// <summary>
/// 无 WinUI 测试引用的真实 SettingsViewModel 回归入口。显式测试开关提供本树当前 Shell Release 程序集，
/// 只登记本套件，不运行产品入口，不自动加载其他工作树；实际构建新鲜度由标准先编译流程核验。
/// 缓存重入只执行源码中 built 分支列出的 VM 调用，不构造 SettingsPage，不冒称实际 UI 导航。
/// </summary>
internal static class SettingsPageStateTests
{
    private const string SaveStateMethod = "SyncSaveState";
    private const string OpenDirectoryMethod = "OpenDirectoryAsync";
    private static readonly string[] DirectoryLabels = ["设置文件", "日志目录", "缓存目录", "截图目录"];

    internal static int Run(string shellAssemblyPath, string sourceRoot)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        Console.WriteLine("设置页真实 VM／行命令回归（假服务或匿名临时设置、无窗口；不运行产品或访问用户设置）");
        try
        {
            Register(shellAssemblyPath, sourceRoot);
            return TestHarness.Run();
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    public static void Register(string shellAssemblyPath, string sourceRoot)
    {
        var fixture = new ShellFixture(shellAssemblyPath, sourceRoot);
        SettingsNotificationTests.Register(fixture);
        UiLanguageDisplayTests.Register(fixture);
        foreach (var language in new[] { UiLanguages.Chinese, UiLanguages.English })
            TestHarness.Test($"恢复配置 {language}：匿名坏档和路径不外漏，取消和失败不写入且可重开", () =>
                fixture.WithUiLanguage(language, () => RestoreWarnings(fixture, language == UiLanguages.English)));
        TestHarness.Test("主页位置真实 VM：商店和轮播开关只改变有效值，切回立即恢复保存偏好", () =>
        {
            var settings = new FakeSettings();
            var home = fixture.NewHomeViewModel(settings);
            try
            {
                foreach (var preference in Enum.GetValues<HomeLibraryPlacement>())
                {
                    var ui = settings.Settings.Ui;
                    ui.HomeLibraryPlacement = preference;
                    ui.ShowHomeBanner = true;
                    ui.CarouselLayout = CarouselLayout.Full;
                    Assert.Equal(preference, fixture.Get<HomeLibraryPlacement>(home, "LibraryPlacement"));
                    ui.CarouselLayout = CarouselLayout.Store;
                    Assert.Equal(HomeLibraryPlacement.BelowCarousel, fixture.Get<HomeLibraryPlacement>(home, "LibraryPlacement"));
                    ui.CarouselLayout = CarouselLayout.Full;
                    Assert.Equal(preference, fixture.Get<HomeLibraryPlacement>(home, "LibraryPlacement"));
                    ui.ShowHomeBanner = false;
                    Assert.Equal(HomeLibraryPlacement.BelowCarousel, fixture.Get<HomeLibraryPlacement>(home, "LibraryPlacement"));
                    ui.ShowHomeBanner = true;
                    Assert.Equal(preference, fixture.Get<HomeLibraryPlacement>(home, "LibraryPlacement"));
                    Assert.Equal(preference, ui.HomeLibraryPlacement);
                }
                Assert.Equal(0, settings.TrySaveCalls);
            }
            finally { ((IDisposable)home).Dispose(); }
        });
        foreach (var preference in Enum.GetValues<HomeLibraryPlacement>())
            TestHarness.Test($"轮播商店版式：{preference} 位置行随全宽即时显隐且排序行保留", () =>
            {
                var settings = new FakeSettings();
                settings.Settings.Ui.HomeLibraryPlacement = preference;
                var vm = fixture.NewViewModel();
                fixture.Attach(vm, settings, fixture.NewLauncher());
                try
                {
                    // 2026-12-16 用户令：「主页媒体库位置」挪进「轮播图」卡、紧接「轮播图版式」下面，
                    // 并且只在全宽大图时显示；「主页版面」卡只剩「拖动封面翻页」和「主页栏目顺序」两行。
                    var sections = ((IEnumerable)fixture.Invoke(vm, "HomeSections")!).Cast<object>().ToArray();
                    foreach (var section in sections) fixture.List(vm, "Sections").Add(section);
                    var carousel = fixture.List(sections[0], "Rows");
                    var layout = fixture.List(sections[1], "Rows");
                    var homeRows = layout.Cast<object>().Single(row => Label(row) == "主页栏目顺序");
                    var toggle = carousel.Cast<object>().Single(row => Label(row) == "显示主页轮播大图");
                    var style = carousel.Cast<object>().Single(row => Label(row) == "轮播图版式");
                    var choices = fixture.List(style, "Choices").Cast<object>().ToArray();
                    Assert.Equal(7, carousel.Count);
                    Assert.Equal("主页媒体库位置", Label(carousel[2]!));
                    Assert.Equal(2, layout.Count);
                    Assert.True(layout.Cast<object>().Select(Label).SequenceEqual(["拖动封面翻页", "主页栏目顺序"]),
                        "主页版面卡行序变了：" + string.Join("、", layout.Cast<object>().Select(Label)));
                    var position = carousel.Cast<object>().Single(row => Label(row) == "主页媒体库位置");
                    var positionLabel = fixture.Get<string>(fixture.Get<object>(position, "Selected"), "Label");
                    fixture.Set(vm, "SettingsSearchQuery", "主页媒体库位置");
                    var oldSuggestion = fixture.List(vm, "SettingsSearchResults").Cast<object>()
                        .Single(result => fixture.Get<string>(result, "Label") == "主页媒体库位置");
                    fixture.Set(style, "Selected", choices.Single(choice => Label(choice) == "商店版式"));
                    Assert.Equal(CarouselLayout.Store, settings.Settings.Ui.CarouselLayout);
                    Assert.Equal(preference, settings.Settings.Ui.HomeLibraryPlacement);
                    // 商店版式固定下方：位置行即时收起，其余轮播行与主页版面两行原样保留。
                    Assert.Equal(6, carousel.Count);
                    Assert.True(!carousel.Cast<object>().Any(row => Label(row) == "主页媒体库位置"), "商店版式仍显示位置行");
                    Assert.True(ReferenceEquals(toggle, carousel.Cast<object>().Single(row => Label(row) == "显示主页轮播大图")));
                    Assert.True(ReferenceEquals(style, carousel.Cast<object>().Single(row => Label(row) == "轮播图版式")));
                    Assert.Equal(2, layout.Count);
                    Assert.True(ReferenceEquals(homeRows, layout[1]));
                    Assert.True(ReferenceEquals(homeRows, fixture.Get<object>(vm, "HomeRows")));
                    Assert.Equal(0, fixture.List(vm, "SettingsSearchResults").Count);
                    Assert.False((bool)fixture.Invoke(vm, "SelectSettingsSearchResult", oldSuggestion)!);
                    fixture.Set(toggle, "IsOn", false);
                    Assert.Equal(2, layout.Count);
                    fixture.Set(toggle, "IsOn", true);
                    Assert.Equal(6, carousel.Count);
                    // 整个轮播关闭再开启会重新创建其从属行；接下来操作当前行，不使用已离树的旧下拉。
                    style = carousel.Cast<object>().Single(row => Label(row) == "轮播图版式");
                    choices = fixture.List(style, "Choices").Cast<object>().ToArray();
                    fixture.Set(style, "Selected", choices.Single(choice => Label(choice) == "全宽大图"));
                    Assert.Equal(7, carousel.Count);
                    Assert.Equal("主页媒体库位置", Label(carousel[2]!));
                    var restored = carousel.Cast<object>().Single(row => Label(row) == "主页媒体库位置");
                    Assert.Equal(positionLabel, fixture.Get<string>(fixture.Get<object>(restored, "Selected"), "Label"));
                    Assert.Equal(preference, settings.Settings.Ui.HomeLibraryPlacement);
                    Assert.True(ReferenceEquals(style, carousel.Cast<object>().Single(row => Label(row) == "轮播图版式")));
                    Assert.Equal(2, layout.Count);
                    Assert.True(ReferenceEquals(homeRows, layout[1]));
                    Assert.Equal(1, fixture.List(vm, "SettingsSearchResults").Count);
                    fixture.Set(toggle, "IsOn", false);
                    Assert.Equal(2, layout.Count);
                    fixture.Set(toggle, "IsOn", true);
                    Assert.Equal(7, carousel.Count);
                    Assert.Equal(preference, settings.Settings.Ui.HomeLibraryPlacement);
                    settings.Settings.Ui.CarouselLayout = CarouselLayout.Store;
                    Assert.Equal(6, fixture.List(((IEnumerable)fixture.Invoke(vm, "HomeSections")!).Cast<object>().ElementAt(0), "Rows").Count);
                    settings.Settings.Ui.CarouselLayout = CarouselLayout.Full;
                    Assert.Equal(7, fixture.List(((IEnumerable)fixture.Invoke(vm, "HomeSections")!).Cast<object>().ElementAt(0), "Rows").Count);
                }
                finally { ((IDisposable)vm).Dispose(); }

                string Label(object row) => fixture.Get<string>(row, "Label");
            });
        TestHarness.Test("改变图片预算和轮换时间只通知各自的订阅者，完整应用仍通知两者", () =>
        {
            var service = new FakeSettings();
            var ui = service.Settings.Ui;
            ui.ShowHomeBanner = true;
            using var vm = (IDisposable)fixture.NewViewModel();
            fixture.Attach(vm, service, fixture.NewLauncher());
            var reloads = 0;
            using var full = fixture.SubscribeShellPreference("Changed", _ => reloads++);
            object Row(string section, string label) => ((IEnumerable)fixture.Invoke(vm, section)!).Cast<object>()
                .SelectMany(card => fixture.List(card, "Rows").Cast<object>())
                .Single(row => fixture.Get<string>(row, "Label") == label);
            var budget = Row("AboutSections", "图片缓存上限（MB）");
            var seconds = Row("HomeSections", "封面轮换秒数");
            fixture.Set(budget, "Value", 513d);
            fixture.Set(seconds, "Value", 11d);
            Console.WriteLine($"两次设置修改触发主页全量更新通知 {reloads} 次");
            Assert.Equal(0, reloads);
            Assert.Equal(513, ui.ImageCacheMegabytes);
            Assert.Equal(11d, ui.CarouselSeconds);
            var limits = new List<int>();
            var times = new List<double>();
            using var cache = fixture.SubscribeShellPreference("ImageBudgetChanged", changed => limits.Add(changed.ImageCacheMegabytes));
            using var dwell = fixture.SubscribeShellPreference("CarouselDwellChanged", changed => times.Add(changed.CarouselSeconds));
            fixture.Set(budget, "Value", 514d);
            fixture.Set(seconds, "Value", 12d);
            Assert.True(limits.SequenceEqual([514]) && times.SequenceEqual([12d]));
            Assert.Equal(0, reloads);
            Assert.Equal(4, service.TrySaveCalls);
            fixture.ApplyShellPreferences(ui);
            Assert.Equal(1, reloads);
            Assert.True(limits.SequenceEqual([514, 514]) && times.SequenceEqual([12d, 12d]));
        });

        TestHarness.Test("R06-009 轮播关闭收起从属行，开启原位恢复偏好", () =>
        {
            var settings = new FakeSettings();
            settings.Settings.Ui.ShowHomeBanner = false;
            settings.Settings.Ui.CarouselCount = 7;
            settings.Settings.Ui.CarouselSeconds = 11;
            var vm = fixture.NewViewModel();
            fixture.Attach(vm, settings, fixture.NewLauncher());
            var sections = ((IEnumerable)fixture.Invoke(vm, "HomeSections")!).Cast<object>().ToArray();
            foreach (var section in sections) fixture.List(vm, "Sections").Add(section);
            var rows = fixture.List(sections[0], "Rows");
            Assert.Equal(1, rows.Count);
            var toggle = rows[0]!;
            fixture.Set(toggle, "IsOn", true);
            Assert.Equal(7, rows.Count);
            Assert.Equal("主页媒体库位置", fixture.Get<string>(rows[2]!, "Label"));
            Assert.True(ReferenceEquals(toggle, rows[0]));
            var layoutRow = fixture.List(sections[1], "Rows").Cast<object>().Single(row => fixture.Get<string>(row, "Label") == "主页栏目顺序");
            Assert.True(ReferenceEquals(layoutRow, fixture.Get<object>(vm, "HomeRows")), "轮播显隐不能把主页排序行的所有者换掉");
            fixture.Set(toggle, "IsOn", false);
            Assert.Equal(1, rows.Count);
            Assert.Equal(7, settings.Settings.Ui.CarouselCount);
            Assert.Equal(11d, settings.Settings.Ui.CarouselSeconds);
            ((IDisposable)vm).Dispose();
        });
        foreach (var endpoint in new[] { "save", "after" })
            TestHarness.Test($"翻译密钥：{endpoint}普通异常不能被加密错误处理吞掉", () =>
            {
                var row = fixture.NewRow("SettingSecretRow", "测试 API 密钥", (Action<string>)(_ => { }),
                    (Func<bool>)(() => true),
                    (Func<bool>)(() => endpoint == "save" ? throw new InvalidOperationException("save failed") : true),
                    (Action)(() => { if (endpoint == "after") throw new InvalidOperationException("after failed"); }));
                fixture.Set(row, "Draft", "placeholder");
                Assert.Throws<InvalidOperationException>(() => fixture.Command(row, "CommitCommand").Execute(null));
            });
        foreach (var provider in Enum.GetValues<SubtitleTranslationProvider>())
            foreach (var empty in new[] { false, true })
                TestHarness.Test($"翻译密钥：{provider} {(empty ? "空密文" : "保护异常")}保留旧值并可重试", () =>
                {
                    var protector = new RetrySecretProtector { Fail = false };
                    var credentials = new SubtitleTranslationCredentials(protector);
                    var settings = new SubtitleTranslationSettings();
                    credentials.SetApiKey(settings, provider, "old-placeholder");
                    var before = System.Text.Json.JsonSerializer.Serialize(settings);
                    var saves = 0;
                    var applied = 0;
                    var row = fixture.NewRow("SettingSecretRow", "测试 API 密钥",
                        (Action<string>)(value => credentials.SetApiKey(settings, provider, value)),
                        (Func<bool>)(() => true), (Func<bool>)(() => { saves++; return true; }), (Action)(() => applied++));
                    var note = fixture.Get<string>(row, "Note");
                    fixture.Set(row, "Draft", "new-placeholder");
                    protector.Fail = true;
                    protector.Empty = empty;
                    fixture.Command(row, "CommitCommand").Execute(null);
                    Assert.Equal(before, System.Text.Json.JsonSerializer.Serialize(settings));
                    Assert.Equal("new-placeholder", fixture.Get<string>(row, "Draft"));
                    Assert.Contains("重试", fixture.Get<string>(row, "Note"));
                    Assert.DoesNotContain("new-placeholder", fixture.Get<string>(row, "Note"));
                    Assert.Equal(0, saves);
                    Assert.Equal(0, applied);
                    fixture.SetStatic("SettingRow", "NotesHidden", true);
                    try
                    {
                        Assert.Equal("Collapsed", fixture.Get<object>(row, "NoteVisibility").ToString());
                        Assert.Contains("重试", fixture.Get<string>(row, "Status"));
                        Assert.DoesNotContain("new-placeholder", fixture.Get<string>(row, "Status"));
                    }
                    finally { fixture.SetStatic("SettingRow", "NotesHidden", false); }
                    protector.Fail = false;
                    fixture.Command(row, "CommitCommand").Execute(null);
                    Assert.Equal("new-placeholder", credentials.GetApiKey(settings, provider));
                    Assert.Equal("", fixture.Get<string>(row, "Draft"));
                    Assert.Equal(note, fixture.Get<string>(row, "Note"));
                    Assert.DoesNotContain("无法加密", fixture.Get<string>(row, "Status"));
                    Assert.Equal(1, saves);
                    Assert.Equal(1, applied);
                });
        TestHarness.Test("详情显示模式：行已退役，详情页外观卡只剩右上角一行并保留旧偏好", () =>
        {
            var settings = new FakeSettings();
            settings.Settings.Ui.BackdropColor = "#123456";
            settings.Settings.Ui.BackdropTintOpacity = 37;
            settings.Settings.Ui.ControlBackgroundColor = "#654321";
            settings.Settings.Ui.ControlTintOpacity = 45;
            settings.Settings.Ui.UseAcrylicControls = true;
            var vm = fixture.NewViewModel();
            fixture.Attach(vm, settings, fixture.NewLauncher());
            var section = fixture.Invoke(vm, "DetailAppearanceCard")!;
            fixture.List(vm, "Sections").Add(section);
            var rows = fixture.List(section, "Rows");
            // 2026-12-21 沉浸模式退役：详情页固定商店版式，「详情页显示模式」与按钮／背景两组参数行一并没有了界面，
            // 只留「右上角显示」。旧存档值仍原样留在设置里，不因界面退役被清空。
            Assert.True(Labels().SequenceEqual(new[] { "右上角显示" }),
                "详情页外观卡行集合不对：" + string.Join('|', Labels()));
            Assert.DoesNotContain("详情页显示模式", fixture.ViewModelSource);
            Assert.DoesNotContain("Toggle(\"侧边栏模式\"", fixture.ViewModelSource,
                "界面卡还保留独立侧边栏开关；实际行集合由原生侧栏探针核对");
            Assert.Equal("#654321", settings.Settings.Ui.ControlBackgroundColor);
            Assert.Equal("#123456", settings.Settings.Ui.BackdropColor);
            Assert.Equal(37d, settings.Settings.Ui.BackdropTintOpacity);
            Assert.Equal(45d, settings.Settings.Ui.ControlTintOpacity);
            Assert.True(settings.Settings.Ui.UseAcrylicControls);

            List<string> Labels() => rows.Cast<object>().Select(row => fixture.Get<string>(row, "Label")).ToList();
        });
        TestHarness.Test("商店右上角：默认背景图/预告，选艺术图写回设置并当场通知详情", () =>
        {
            // 2026-11-17 用户令「商店模式新增去掉背景图、渐变，右上角改为显示艺术图的功能。做个选择框，
            // 选择背景图/预告 或者 艺术图」。
            var settings = new FakeSettings();
            var vm = fixture.NewViewModel();
            fixture.Attach(vm, settings, fixture.NewLauncher());
            var section = fixture.Invoke(vm, "DetailAppearanceCard")!;
            fixture.List(vm, "Sections").Add(section);
            var rows = fixture.List(section, "Rows");
            var row = rows.Cast<object>().Single(item => fixture.Get<string>(item, "Label") == "右上角显示");
            Assert.Equal("SettingChoiceRow", row.GetType().Name);
            var choices = fixture.List(row, "Choices");
            Assert.True(choices.Cast<object>().Select(choice => fixture.Get<string>(choice, "Label"))
                .SequenceEqual(new[] { "背景图/预告", "艺术图" }));
            Assert.True(ReferenceEquals(choices[0], fixture.Get<object>(row, "Selected")), "默认该是背景图/预告");
            Assert.False(settings.Settings.Ui.StoreCornerArt);

            var appearances = 0;
            using var appearance = fixture.SubscribeShellPreference("AppearanceChanged", _ => appearances++);
            fixture.Set(row, "Selected", choices[1]!);
            Assert.True(settings.Settings.Ui.StoreCornerArt, "选艺术图没有写回设置");
            Assert.Equal(1, appearances);
            // 2026-11-17 用户令「选艺术图的时候自动隐藏相关选项」：预告片卡里「详情页自动播放」整行收起。
            var trailer = fixture.Invoke(vm, "TrailerCard")!;
            Assert.DoesNotContain("详情页自动播放", TrailerLabels());
            Assert.Contains("封面悬停自动播放", TrailerLabels());
            fixture.Set(row, "Selected", choices[0]!);
            Assert.False(settings.Settings.Ui.StoreCornerArt, "切回背景图/预告没有写回设置");
            Assert.Equal(2, appearances);
            Assert.Contains("详情页自动播放", TrailerLabels());

            // 界面组同时构造原生色板。控制台验证两张真实卡的行，并核对正式界面组的挂载次序。
            var registration = Regex.Match(fixture.ViewModelSource,
                @"\(""界面"", static vm =>\s*\{(?<body>[^}]+)\}\)");
            Assert.True(registration.Success, "未找到界面分类的建卡登记");
            var body = registration.Groups["body"].Value;
            var detailIndex = body.IndexOf("Sections.Add(vm.DetailAppearanceCard());", StringComparison.Ordinal);
            var trailerIndex = body.IndexOf("Sections.Add(vm.TrailerCard());", StringComparison.Ordinal);
            Assert.True(detailIndex >= 0 && trailerIndex > detailIndex, "预告片卡片没有排在详情页外观下面");

            string TrailerLabels() => string.Join('|',
                fixture.List(fixture.Invoke(vm, "TrailerCard")!, "Rows").Cast<object>()
                    .Select(item => fixture.Get<string>(item, "Label")));
        });
        TestHarness.Test("界面卡：颜色、透明、高级和原有偏好保留分区，开机自启仍在关于", () =>
        {
            var source = fixture.ViewModelSource;
            var cardStart = source.IndexOf("private SettingSection InterfaceCard()", StringComparison.Ordinal);
            var cardEnd = source.IndexOf("private SettingToggleRow TransparencyRow(", cardStart, StringComparison.Ordinal);
            Assert.True(cardStart >= 0 && cardEnd > cardStart, "找不到界面卡建卡入口");
            var card = source[cardStart..cardEnd];
            Assert.Contains("_appearance.Mode, _appearance.Preset, TransparencyRow(ui), .. _appearance.Colors", card);
            Assert.Contains("vm.Sections.Add(vm._appearance!.Advanced)", source);
            Assert.Contains("vm.Sections.Add(vm.InterfacePreferencesCard())", source);
            Assert.Contains("Choice(\"UI 动画\"", card);
            Assert.DoesNotContain("减少动态效果", card);
            // 2026-11-28 用户令「在设置中新增居中还是向左对齐的选项」：界面卡里这一行只换卡片的排法，
            // 写回设置后当场喊 CardCaption.Apply，不走 ShellPrefs.Apply 那根会让主页重读货架的线。
            Assert.Contains("Choice(\"封面文字对齐\", CardCaptionAlignments,", card);
            Assert.Contains("CardCaption.Apply(value)", card);
            Assert.Contains("(\"居中\", CardCaption.Center)", source);
            Assert.Contains("(\"向左对齐\", CardCaption.Left)", source);
            Assert.True(System.Text.RegularExpressions.Regex.IsMatch(card, @"InterfaceLanguageRow\(ui\)\s*\};"),
                "界面语言必须是界面卡片的最后一行");
            Assert.DoesNotContain("AccentColorRow(ui)", card);
            Assert.DoesNotContain("StartupRow()", card);

            Assert.DoesNotContain("ThemeSwatches(ui)", source);
            Assert.DoesNotContain("UiThemes.All,", source);
            Assert.DoesNotContain("ui.AccentColor", source);
            Assert.Contains("ui.TransparencyEffects = value", source);

            Assert.Contains("new SettingSection(\"关于\", \"启动\"", fixture.AboutSource);
            Assert.Contains("if (_startup is { Available: true }) rows.Add(StartupRow());", fixture.AboutSource);
            Assert.Contains(".. StartupSections()", fixture.ViewModelSource);
        });
        foreach (var initialGpu in new[] { false, true })
            TestHarness.Test($"界面动画真实行：兼容值 {initialGpu}，三档切换、搜索、旧行回写和重入", () =>
            {
                var service = new FakeSettings();
                var ui = service.Settings.Ui;
                ui.GpuAnimationsEnabled = initialGpu;
                var vm = fixture.NewViewModel();
                using var owner = (IDisposable)vm;
                fixture.Attach(vm, service, fixture.NewLauncher());
                var section = fixture.Invoke(vm, "InterfacePreferencesCard")!;
                fixture.List(vm, "Sections").Add(section);
                var rows = fixture.List(section, "Rows");
                var level = rows[0]!;
                var initialAcceleration = rows[1]!;
                var others = rows.Cast<object>().Skip(2).ToArray();
                Assert.Equal("UI 动画", Label(level));
                Assert.Equal("SettingChoiceRow", level.GetType().Name);
                Assert.Equal("UI 动画 GPU 硬件加速", Label(initialAcceleration));
                Assert.False(fixture.Get<bool>(initialAcceleration, "IsOn"));
                Assert.Equal("封面文字对齐", Label(rows[2]!));
                var choices = fixture.List(level, "Choices");
                Assert.True(choices.Cast<object>().Select(Label).SequenceEqual(["关闭", "精简", "完整"]));
                Assert.Equal("完整", Label(fixture.Get<object>(level, "Selected")));
                Assert.Equal(initialGpu, ui.GpuAnimationsEnabled);
                Assert.Equal(0, service.TrySaveCalls);
                var reloads = 0;
                using var full = fixture.SubscribeShellPreference("Changed", _ => reloads++);
                var changes = new List<NotifyCollectionChangedAction>();
                ((INotifyCollectionChanged)rows).CollectionChanged += (_, args) => changes.Add(args.Action);
                var hits = fixture.List(vm, "SettingsSearchResults");
                CheckAccelerationRow(0);
                Select(UiAnimationLevel.Reduced);
                Assert.Equal(UiAnimationLevel.Reduced, ui.AnimationLevel);
                CheckAccelerationRow(1);
                fixture.Set(initialAcceleration, "IsOn", true);
                Assert.False(ui.UiAnimationHardwareAcceleration || fixture.Get<bool>(initialAcceleration, "IsOn"));
                service.NextSaveSucceeds = false;
                Select(UiAnimationLevel.Off);
                Assert.True(fixture.Get<bool>(vm, "HasUnsavedChanges"));
                Assert.Equal(UiAnimationLevel.Off, ui.AnimationLevel);
                CheckAccelerationRow(1);
                Assert.Equal(2, service.TrySaveCalls);
                service.NextSaveSucceeds = true;
                Select(UiAnimationLevel.Full);
                Assert.False(fixture.Get<bool>(vm, "HasUnsavedChanges"));
                Assert.Equal(UiAnimationLevel.Full, ui.AnimationLevel);
                CheckAccelerationRow(2);
                Select(UiAnimationLevel.Reduced);
                Select(UiAnimationLevel.Reduced);
                Assert.Equal(4, service.TrySaveCalls);
                var resyncs = 0;
                ((INotifyPropertyChanged)level).PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == "Selected") resyncs++;
                };
                fixture.Invoke(vm, "Cancel");
                if (initialGpu) fixture.Set(level, "Selected", null!);
                else Select(UiAnimationLevel.Off);
                Assert.Equal(0, resyncs, "迟到选择不可重入控件绑定");
                fixture.Invoke(vm, "Activate");
                ((Task)fixture.Invoke(vm, "RefreshAudioDevicesAsync")!).GetAwaiter().GetResult();
                Assert.Equal(1, resyncs, "原档位未变时，重开仍须纠正下拉框");
                Assert.True(ReferenceEquals(choices[(int)UiAnimationLevel.Reduced], fixture.Get<object>(level, "Selected")));
                ((Task)fixture.Invoke(vm, "RefreshAudioDevicesAsync")!).GetAwaiter().GetResult();
                Assert.Equal(1, resyncs, "相同刷新不能重复通知");
                Assert.Equal(4, service.TrySaveCalls);
                fixture.Invoke(vm, "Cancel");
                Select(UiAnimationLevel.Off);
                Assert.Equal(UiAnimationLevel.Reduced, ui.AnimationLevel);
                Assert.Equal(initialGpu, ui.GpuAnimationsEnabled);
                ui.AnimationLevel = UiAnimationLevel.Off;
                fixture.Invoke(vm, "Activate");
                ((Task)fixture.Invoke(vm, "RefreshAudioDevicesAsync")!).GetAwaiter().GetResult();
                Assert.Equal("关闭", Label(fixture.Get<object>(level, "Selected")));
                Assert.True(others.SequenceEqual(rows.Cast<object>().Skip(1)));
                ui.AnimationLevel = UiAnimationLevel.Reduced;
                ui.GpuAnimationsEnabled = !initialGpu;
                ((Task)fixture.Invoke(vm, "RefreshAudioDevicesAsync")!).GetAwaiter().GetResult();
                Assert.Equal("精简", Label(fixture.Get<object>(level, "Selected")));
                Assert.True(others.SequenceEqual(rows.Cast<object>().Skip(1)));
                Assert.Equal(!initialGpu, ui.GpuAnimationsEnabled);
                fixture.Set(vm, "SettingsSearchQuery", "UI 动画");
                var oldHit = hits.Cast<object>().Single(item => Label(item) == "UI 动画");
                var sections = fixture.List(vm, "Sections");
                var replacement = fixture.Invoke(vm, "InterfacePreferencesCard")!;
                sections[sections.IndexOf(section)] = replacement;
                var newLevel = fixture.List(replacement, "Rows")[0]!;
                Assert.False((bool)fixture.Invoke(vm, "SelectSettingsSearchResult", oldHit)!);
                Assert.True(hits.Cast<object>().Any(item => ReferenceEquals(newLevel, fixture.Get<object>(item, "Row"))));
                var rejected = 0;
                ((INotifyPropertyChanged)newLevel).PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == "Selected") rejected++;
                };
                Select(UiAnimationLevel.Off);
                fixture.Set(newLevel, "Selected", choices[(int)UiAnimationLevel.Full]!);
                Assert.Equal("精简", Label(fixture.Get<object>(newLevel, "Selected")));
                fixture.Set(newLevel, "Selected", null!);
                Assert.Equal(0, rejected, "空选择和外来选择应在触发双向绑定前被拒绝");
                Assert.True(ReferenceEquals(fixture.List(newLevel, "Choices")[(int)UiAnimationLevel.Reduced],
                    fixture.Get<object?>(newLevel, "Selected")), "下拉绑定送回空选择后，当前档位不能消失");
                Assert.Equal(UiAnimationLevel.Reduced, ui.AnimationLevel);
                Assert.Equal(!initialGpu, ui.GpuAnimationsEnabled);
                Assert.Equal(4, service.TrySaveCalls);
                Assert.Equal(0, reloads);

                void CheckAccelerationRow(int expectedChanges)
                {
                    Assert.Equal(initialGpu, ui.GpuAnimationsEnabled);
                    var visible = ui.AnimationLevel == UiAnimationLevel.Full;
                    Assert.True(ReferenceEquals(level, rows[0]) && others.SequenceEqual(rows.Cast<object>().Skip(visible ? 2 : 1)));
                    Assert.Equal(expectedChanges, changes.Count);
                    Assert.False(rows.Cast<object>().Any(row => Label(row) == "GPU 动画加速"));
                    fixture.Set(vm, "SettingsSearchQuery", "GPU 硬件加速");
                    var matches = hits.Cast<object>().Where(item => Label(item) == "UI 动画 GPU 硬件加速").ToArray();
                    Assert.Equal(visible ? 1 : 0, matches.Length);
                    if (visible) Assert.True(ReferenceEquals(rows[1], fixture.Get<object>(matches[0], "Row")));
                    fixture.Set(vm, "SettingsSearchQuery", "");
                }
                string Label(object row) => fixture.Get<string>(row, "Label");
                void Select(UiAnimationLevel target) => fixture.Set(level, "Selected", choices[(int)target]!);
            });
        TestHarness.Test("动画硬件加速真实开关：保留偏好，重开纠正界面，已隐藏或已替换的旧行不能写回", () =>
        {
            var service = new FakeSettings();
            var ui = service.Settings.Ui;
            var vm = fixture.NewViewModel();
            using var owner = (IDisposable)vm;
            fixture.Attach(vm, service, fixture.NewLauncher());
            var section = fixture.Invoke(vm, "InterfacePreferencesCard")!;
            var sections = fixture.List(vm, "Sections");
            sections.Add(section);
            var rows = fixture.List(section, "Rows");
            var level = rows[0]!;
            var choices = fixture.List(level, "Choices");
            var toggle = rows[1]!;
            var reloads = 0;
            using var changed = fixture.SubscribeShellPreference("Changed", _ => reloads++);
            fixture.Set(toggle, "IsOn", true);
            Assert.True(ui.UiAnimationHardwareAcceleration && !ui.GpuAnimationsEnabled);
            fixture.Set(level, "Selected", choices[(int)UiAnimationLevel.Off]!);
            Assert.False(rows.Contains(toggle));
            fixture.Set(toggle, "IsOn", false);
            fixture.Set(level, "Selected", choices[(int)UiAnimationLevel.Full]!);
            var current = rows[1]!;
            Assert.True(ui.UiAnimationHardwareAcceleration && fixture.Get<bool>(current, "IsOn"));
            fixture.Invoke(vm, "Cancel");
            fixture.Set(current, "IsOn", false);
            Assert.True(ui.UiAnimationHardwareAcceleration);
            ui.UiAnimationHardwareAcceleration = false;
            fixture.Invoke(vm, "Activate");
            fixture.Invoke(vm, "RefreshMotionApplicability");
            Assert.False(fixture.Get<bool>(current, "IsOn"));
            sections[sections.IndexOf(section)] = fixture.Invoke(vm, "InterfacePreferencesCard")!;
            fixture.Set(current, "IsOn", true);
            Assert.False(ui.UiAnimationHardwareAcceleration);
            Assert.Equal(3, service.TrySaveCalls);
            Assert.Equal(0, reloads);
        });
        TestHarness.Test("界面动画真实行与匿名设置服务：保存失败后重试，重启、全局重置和导入兼容旧偏好",
            () => MotionPersistence(fixture));
        TestHarness.Test("界面动画真实关于行：取消备份、拒绝损坏配置、取消恢复与重置均保留主备和当前选择",
            () => fixture.WithUiLanguage(UiLanguages.Chinese, () => MotionBackupCommands(fixture)));
        TestHarness.Test("详情页内容：隐藏没有封面的演职人员默认关，拨一下写回设置", () =>
        {
            var settings = new FakeSettings();
            var vm = fixture.NewViewModel();
            fixture.Attach(vm, settings, fixture.NewLauncher());
            var section = fixture.Invoke(vm, "DetailContentCard")!;
            var rows = fixture.List(section, "Rows");
            var row = rows.Cast<object>().Single(item => fixture.Get<string>(item, "Label") == "隐藏没有封面的演职人员");
            Assert.Equal("SettingToggleRow", row.GetType().Name);
            Assert.False(fixture.Get<bool>(row, "IsOn"), "这一项默认该是关的");
            Assert.False(settings.Settings.Ui.HideCastWithoutPortrait);
            fixture.Set(row, "IsOn", true);
            Assert.True(settings.Settings.Ui.HideCastWithoutPortrait, "打开没有写回设置");
            fixture.Set(row, "IsOn", false);
            Assert.False(settings.Settings.Ui.HideCastWithoutPortrait, "关掉没有写回设置");
        });
        TestHarness.Test("外观颜色行：草稿只预览，取消不保存，完成只提交一次", () =>
        {
            var writes = new List<string>();
            var previews = new List<string?>();
            var saves = 0;
            var finished = 0;
            var row = fixture.NewRow("SettingColorRow", "背景遮罩颜色", null, "#808080",
                (Action<string>)(value => writes.Add(value)), (Action)(() => saves++));
            fixture.Invoke(row, "ConfigureConfirmation", "#808080",
                (Action<string?>)(value => previews.Add(value)), (Action)(() => finished++));
            fixture.Invoke(row, "BeginEdit");
            fixture.Set(row, "Color", "#123456");
            Assert.Equal(0, saves);
            Assert.Equal(0, writes.Count);
            Assert.Equal("#123456", previews.Last());
            fixture.Invoke(row, "CancelEdit");
            Assert.Equal("#808080", fixture.Get<string>(row, "Color"));
            Assert.Equal(0, saves);
            Assert.Equal(1, finished);
            fixture.Invoke(row, "BeginEdit");
            fixture.Set(row, "Color", "#A1B2C3");
            Assert.True((bool)fixture.Invoke(row, "CommitEdit")!);
            fixture.Invoke(row, "CancelEdit");
            Assert.Equal(1, saves);
            Assert.Equal("#A1B2C3", writes.Single());
            Assert.Equal(2, finished);
            fixture.Invoke(row, "BeginEdit");
            Assert.True((bool)fixture.Invoke(row, "CommitEdit")!);
            Assert.Equal(1, saves);
        });
        TestHarness.Test("外观颜色行：空或未完成RGB不能确认，取消仍恢复进入值", () =>
        {
            var saves = 0;
            var row = fixture.NewRow("SettingColorRow", "按钮底色", null, "#FFFFFF",
                (Action<string>)(_ => saves++), (Action)(() => saves++));
            fixture.Invoke(row, "ConfigureConfirmation", "#FFFFFF", (Action<string?>)(_ => { }), (Action)(() => { }));
            foreach (var bad in new[] { "", "#12", "#12345678", "无效" })
            {
                fixture.Invoke(row, "BeginEdit");
                fixture.Set(row, "Color", bad);
                Assert.False((bool)fixture.Invoke(row, "CommitEdit")!);
                Assert.True(fixture.Get<bool>(row, "IsEditing"));
                fixture.Invoke(row, "CancelEdit");
                Assert.Equal("#FFFFFF", fixture.Get<string>(row, "Color"));
            }
            Assert.Equal(0, saves);
        });
        TestHarness.Test("外观颜色：实际色预览不写配置，取消、默认和完成互斥，旧详情和字幕字段独立", () =>
        {
            var settings = new AppSettings();
            var ui = settings.Ui;
            var saves = 0;
            var applied = 0;
            var appearance = fixture.NewRow("AppearanceSettings", ui, (Action)(() => saves++),
                (Action<UiSettings>)(_ => applied++), (Func<bool>)(() => true));
            var rows = fixture.List(appearance, "Colors").Cast<object>().ToArray();
            Assert.True(rows.Select(row => fixture.Get<string>(row, "Label")).SequenceEqual(["强调色", "应用背景色", "主要文字颜色"]));
            var original = System.Text.Json.JsonSerializer.Serialize(settings);
            foreach (var row in rows)
            {
                var initial = fixture.Get<string>(row, "Color");
                fixture.Invoke(row, "BeginEdit");
                fixture.Set(row, "Color", "#123456");
                Assert.Equal(original, System.Text.Json.JsonSerializer.Serialize(settings));
                Assert.Equal(0, saves);
                Assert.Equal(0, applied);
                Assert.Equal(7, fixture.Get<string>(row, "EffectiveHex").Length);
                fixture.Invoke(row, "CancelEdit");
                Assert.Equal(initial, fixture.Get<string>(row, "Color"));
            }
            var background = rows[1];
            fixture.Invoke(background, "BeginEdit");
            fixture.Set(background, "Color", "#FfFfff");
            Assert.True(fixture.Get<string>(background, "EffectiveHex") != "#FFFFFF", "深色模式的白底须调整为可读实色");
            Assert.True((bool)fixture.Invoke(background, "CommitEdit")!);
            Assert.Equal("#FFFFFF", ui.Appearance.Shared.Background);
            Assert.Equal(1, saves);
            Assert.Equal(1, applied);
            fixture.Invoke(background, "BeginEdit");
            fixture.Invoke(background, "PreviewDefault");
            fixture.Invoke(background, "CancelEdit");
            Assert.Equal("#FFFFFF", ui.Appearance.Shared.Background);
            Assert.Equal(1, saves);
            fixture.Invoke(background, "BeginEdit");
            fixture.Invoke(background, "PreviewDefault");
            Assert.True((bool)fixture.Invoke(background, "CommitEdit")!);
            Assert.Equal("", ui.Appearance.Shared.Background);
            Assert.Equal(2, applied);
            Assert.Equal(2, saves);
            Assert.Equal(original, System.Text.Json.JsonSerializer.Serialize(settings));
        });
        TestHarness.Test("外观刷新：同档保留拾色草稿，系统换档废弃旧草稿且不能提交到另一档", () =>
        {
            var dark = true;
            var ui = new UiSettings { AppearanceMode = "system", Appearance = new UiAppearance().WithSeparateModes(true) };
            var state = fixture.NewRow("AppearanceSettings", ui, (Action)(() => throw new AssertionException("刷新不能保存")),
                (Action<UiSettings>)(_ => throw new AssertionException("刷新不能应用")), (Func<bool>)(() => dark));
            var row = fixture.List(state, "Colors")[0]!;
            fixture.Invoke(row, "BeginEdit");
            fixture.Set(row, "Color", "#123456");
            var actual = fixture.Get<string>(row, "EffectiveHex");
            fixture.Invoke(state, "Refresh");
            Assert.True(fixture.Get<bool>(row, "IsEditing"));
            Assert.Equal("#123456", fixture.Get<string>(row, "Color"));
            Assert.Equal(actual, fixture.Get<string>(row, "EffectiveHex"));
            dark = false;
            fixture.Invoke(state, "Refresh");
            Assert.False(fixture.Get<bool>(row, "IsEditing"));
            Assert.False((bool)fixture.Invoke(row, "CommitEdit")!);
            Assert.Equal(Momoka.Theming.UiThemes.System(false).Colors.Accent.ToRgbHex(), fixture.Get<string>(row, "Color"));
            Assert.Equal("", ui.Appearance.Light!.Accent);
            Assert.Equal("", ui.Appearance.Dark!.Accent);
        });
        TestHarness.Test("主题预设真实行：二十八套中文名称完整显示，英文界面逐项翻译并按稳定标识选择", () =>
        {
            var expected = new (string Id, string Chinese, string English)[]
            {
                ("", "默认", "Default"), ("terracotta", "赤陶", "Terracotta"), ("ayu", "暖砂", "Warm Sand"),
                ("catppuccin", "奶油猫", "Cream Cat"), ("dracula", "莓果粉", "Berry Pink"), ("everforest", "常绿森林", "Evergreen Forest"),
                ("github", "晴空蓝", "Sky Blue"), ("gruvbox", "复古暖棕", "Retro Brown"), ("indigo", "靛蓝", "Indigo"),
                ("coral", "珊瑚红", "Coral Red"), ("material", "青瓷", "Celadon"), ("matrix", "矩阵", "Matrix"),
                ("monokai", "青柠", "Lime"), ("night-owl", "夜枭", "Night Owl"), ("nord", "北境", "Nordic"),
                ("notion", "暖灰", "Warm Gray"), ("og", "松石绿", "Turquoise"), ("one", "暮蓝", "Twilight Blue"),
                ("oscurange", "暮橙", "Dusk Orange"), ("raycast", "流光", "Radiance"), ("rose-pine", "玫瑰松", "Rose Pine"),
                ("sentry", "紫水晶", "Amethyst"), ("solarized", "日光", "Sunlight"), ("temple", "古寺", "Ancient Temple"),
                ("tokyo-night", "东京之夜", "Tokyo Night"), ("vercel", "极简黑白", "Monochrome"),
                ("vscode-plus", "深海蓝", "Deep Sea Blue"), ("xcode", "雾蓝", "Mist Blue")
            };
            foreach (var language in new[] { UiLanguages.Chinese, UiLanguages.English })
                fixture.WithUiLanguage(language, () =>
                {
                    var ui = new UiSettings();
                    var saves = 0;
                    var state = fixture.NewRow("AppearanceSettings", ui, (Action)(() => saves++),
                        (Action<UiSettings>)(_ => { }), (Func<bool>)(() => true));
                    var row = fixture.Get<object>(state, "Preset");
                    var choices = fixture.List(row, "Choices").Cast<object>().ToArray();
                    Assert.Equal(expected.Length, choices.Length);
                    for (var index = 0; index < expected.Length; index++)
                    {
                        var item = expected[index];
                        var display = language == UiLanguages.English ? item.English : item.Chinese;
                        Assert.Equal(item.Chinese, fixture.Get<string>(choices[index], "Label"));
                        Assert.Equal(display, fixture.Get<string>(choices[index], "DisplayLabel"));
                        AssertChoiceSwatch(fixture, choices[index], AppearancePresets.Resolve(item.Id).For(true).Colors);
                        fixture.Set(row, "Selected", choices[index]);
                        Assert.Equal(item.Id, ui.Appearance.Shared.Preset);
                        Assert.Equal(display, fixture.Get<string>(fixture.Get<object>(row, "Selected"), "DisplayLabel"));
                    }
                    Assert.Equal(expected.Length - 1, saves);
                    var weight = fixture.List(fixture.Get<object>(state, "Advanced"), "Rows")[3]!;
                    foreach (var choice in fixture.List(weight, "Choices").Cast<object>())
                    {
                        Assert.Null(fixture.Get<object?>(choice, "Swatch"));
                        Assert.Equal("Collapsed", fixture.Get<object>(choice, "SwatchVisibility").ToString());
                        Assert.Null(fixture.Get<object?>(choice, "SwatchBackground"));
                        Assert.Null(fixture.Get<object?>(choice, "SwatchForeground"));
                        Assert.Null(fixture.Get<object?>(choice, "SwatchSurface"));
                        Assert.Null(fixture.Get<object?>(choice, "SwatchText"));
                    }
                });
        });
        TestHarness.Test("主题预设四角色色样：深浅换档同步全部预览，返回旧档复用选项，自定义使用实际配色", () =>
        {
            var dark = true;
            var saves = 0;
            var ui = new UiSettings { AppearanceMode = UiThemes.ModeSystem };
            var state = fixture.NewRow("AppearanceSettings", ui, (Action)(() => saves++),
                (Action<UiSettings>)(_ => { }), (Func<bool>)(() => dark));
            var row = fixture.Get<object>(state, "Preset");
            var darkChoices = fixture.List(row, "Choices").Cast<object>().ToArray();
            foreach (var (preset, choice) in AppearancePresets.All.Zip(darkChoices))
                AssertChoiceSwatch(fixture, choice, preset.For(true).Colors);
            ChooseAppearancePreset(fixture, state, "奶油猫");
            dark = false;
            fixture.Invoke(state, "Refresh");
            var lightChoices = fixture.List(row, "Choices").Cast<object>().ToArray();
            foreach (var (preset, choice) in AppearancePresets.All.Zip(lightChoices))
                AssertChoiceSwatch(fixture, choice, preset.For(false).Colors);
            Assert.False(ReferenceEquals(darkChoices[0], lightChoices[0]));
            Assert.Equal("奶油猫", fixture.Get<string>(fixture.Get<object>(row, "Selected"), "Label"));
            fixture.Set(row, "Selected", darkChoices[1]);
            Assert.Equal("catppuccin", ui.Appearance.Shared.Preset);
            Assert.Equal("奶油猫", fixture.Get<string>(fixture.Get<object>(row, "Selected"), "Label"));
            Assert.Equal(1, saves);
            dark = true;
            fixture.Invoke(state, "Refresh");
            Assert.True(darkChoices.Zip(fixture.List(row, "Choices").Cast<object>()).All(pair => ReferenceEquals(pair.First, pair.Second)));
            Assert.Equal(1, saves);
            var accent = fixture.List(state, "Colors")[0]!;
            fixture.Invoke(accent, "BeginEdit");
            fixture.Set(accent, "Color", "#123456");
            Assert.True((bool)fixture.Invoke(accent, "CommitEdit")!);
            var custom = fixture.Get<object>(row, "Selected");
            Assert.Equal("自定义", fixture.Get<string>(custom, "Label"));
            AssertChoiceSwatch(fixture, custom, AppearancePalette.Resolve(ui, true).Colors);
            fixture.Invoke(state, "Refresh");
            Assert.True(ReferenceEquals(custom, fixture.Get<object>(row, "Selected")));
            dark = false;
            fixture.Invoke(state, "Refresh");
            var lightCustom = fixture.Get<object>(row, "Selected");
            AssertChoiceSwatch(fixture, lightCustom, AppearancePalette.Resolve(ui, false).Colors);
            Assert.False(ReferenceEquals(custom, lightCustom));
            Assert.Equal(2, saves);
        });
        foreach (var dark in new[] { false, true })
            TestHarness.Test($"主题预设真实行：{(dark ? "深色" : "浅色")}逐项选择、颜色同步及保存重读，保留字体和透明偏好", () =>
            {
                using var temp = new FixtureDirectory();
                var store = new SettingsStore(new AppPaths(temp.FullName), PassthroughSecretProtector.Instance);
                var settings = store.Load();
                var ui = settings.Ui;
                ui.AppearanceMode = dark ? UiThemes.ModeDark : UiThemes.ModeLight;
                ui.TransparencyEffects = false;
                var original = new UiAppearanceProfile
                {
                    Accent = "#ABCDEF",
                    Background = "#123456",
                    Foreground = "#FEDCBA",
                    FontFamily = "Segoe UI",
                    FontSize = 19,
                    FontWeight = UiAppearanceProfile.Medium
                };
                ui.Appearance = new() { Shared = original };
                var saves = 0;
                var applied = 0;
                var state = fixture.NewRow("AppearanceSettings", ui, (Action)(() => { store.Save(settings); saves++; }),
                    (Action<UiSettings>)(_ => applied++), (Func<bool>)(() => !dark));
                var row = fixture.Get<object>(state, "Preset");
                Assert.Equal("自定义", fixture.Get<string>(fixture.Get<object>(row, "Selected"), "Label"));
                Assert.Equal(AppearancePresets.All.Count + 1, fixture.List(row, "Choices").Count);
                foreach (var preset in AppearancePresets.All)
                {
                    ChooseAppearancePreset(fixture, state, preset.Name);
                    var expected = original with { Preset = preset.Id, Accent = "", Background = "", Foreground = "" };
                    Assert.Equal(expected, ui.Appearance.Shared);
                    Assert.Equal(expected, store.LoadStrict().Ui.Appearance.Shared);
                    Assert.Equal(preset.Name, fixture.Get<string>(fixture.Get<object>(row, "Selected"), "Label"));
                    Assert.Equal(AppearancePresets.All.Count, fixture.List(row, "Choices").Count);
                    AssertAppearanceColors(fixture, state, preset.For(dark).Colors);
                    var before = saves;
                    ChooseAppearancePreset(fixture, state, preset.Name);
                    fixture.Invoke(state, "Refresh");
                    Assert.Equal(before, saves);
                }
                Assert.Equal(AppearancePresets.All.Count, saves);
                Assert.Equal(saves, applied);
                Assert.Equal(dark ? UiThemes.ModeDark : UiThemes.ModeLight, ui.AppearanceMode);
                Assert.False(ui.TransparencyEffects);
            });
        TestHarness.Test("主题预设真实行：共用预设随系统换档，颜色草稿取消不改选择，完成与默认同步自定义项", () =>
        {
            var dark = true;
            var ui = new UiSettings { AppearanceMode = UiThemes.ModeSystem };
            var saves = 0;
            var state = fixture.NewRow("AppearanceSettings", ui, (Action)(() => saves++),
                (Action<UiSettings>)(_ => { }), (Func<bool>)(() => dark));
            var preset = AppearancePresets.All.Single(item => item.Id == "catppuccin");
            ChooseAppearancePreset(fixture, state, preset.Name);
            var profile = ui.Appearance.Shared;
            AssertAppearanceColors(fixture, state, preset.For(true).Colors);
            dark = false;
            fixture.Invoke(state, "Refresh");
            AssertAppearanceColors(fixture, state, preset.For(false).Colors);
            Assert.Equal(profile, ui.Appearance.Shared);
            Assert.Equal(1, saves);
            var choice = fixture.Get<object>(state, "Preset");
            var color = fixture.List(state, "Colors")[0]!;
            fixture.Invoke(color, "BeginEdit");
            fixture.Set(color, "Color", "#123456");
            Assert.Equal(preset.Name, fixture.Get<string>(fixture.Get<object>(choice, "Selected"), "Label"));
            fixture.Invoke(color, "CancelEdit");
            Assert.Equal(profile, ui.Appearance.Shared);
            Assert.Equal(1, saves);
            fixture.Invoke(color, "BeginEdit");
            fixture.Set(color, "Color", "#123456");
            Assert.True((bool)fixture.Invoke(color, "CommitEdit")!);
            Assert.Equal(profile with { Accent = "#123456" }, ui.Appearance.Shared);
            Assert.Equal("自定义", fixture.Get<string>(fixture.Get<object>(choice, "Selected"), "Label"));
            Assert.Equal(AppearancePresets.All.Count + 1, fixture.List(choice, "Choices").Count);
            fixture.Invoke(color, "BeginEdit");
            fixture.Invoke(color, "PreviewDefault");
            fixture.Invoke(color, "CancelEdit");
            Assert.Equal("#123456", ui.Appearance.Shared.Accent);
            Assert.Equal(2, saves);
            fixture.Invoke(color, "BeginEdit");
            fixture.Invoke(color, "PreviewDefault");
            Assert.True((bool)fixture.Invoke(color, "CommitEdit")!);
            Assert.Equal(profile, ui.Appearance.Shared);
            Assert.Equal(preset.Name, fixture.Get<string>(fixture.Get<object>(choice, "Selected"), "Label"));
            Assert.Equal(AppearancePresets.All.Count, fixture.List(choice, "Choices").Count);
            AssertAppearanceColors(fixture, state, preset.For(false).Colors);
            Assert.Equal(3, saves);
            fixture.Invoke(color, "BeginEdit");
            fixture.Set(color, "Color", "#ABCDEF");
            Assert.True((bool)fixture.Invoke(color, "CommitEdit")!);
            ChooseAppearancePreset(fixture, state, preset.Name);
            Assert.Equal(profile, ui.Appearance.Shared);
            Assert.Equal(AppearancePresets.All.Count, fixture.List(choice, "Choices").Count);
            Assert.Equal(5, saves);
            fixture.Invoke(color, "BeginEdit");
            fixture.Set(color, "Color", "#FEDCBA");
            ChooseAppearancePreset(fixture, state, "北境");
            Assert.False(fixture.Get<bool>(color, "IsEditing"));
            Assert.False((bool)fixture.Invoke(color, "CommitEdit")!);
            Assert.Equal("nord", ui.Appearance.Shared.Preset);
            Assert.Equal("", ui.Appearance.Shared.Accent);
            Assert.Equal(6, saves);
            Assert.Equal(UiThemes.ModeSystem, ui.AppearanceMode);
        });
        TestHarness.Test("主题预设真实行：独立档只改当前预设，恢复默认和共用开关保留其他档", () =>
        {
            var dark = true;
            var shared = new UiAppearanceProfile { Preset = "ayu", FontFamily = "Segoe UI", FontSize = 18 };
            var ui = new UiSettings
            {
                AppearanceMode = UiThemes.ModeSystem,
                Appearance = new UiAppearance { Shared = shared }.WithSeparateModes(true)
            };
            var saves = 0;
            var state = fixture.NewRow("AppearanceSettings", ui, (Action)(() => saves++),
                (Action<UiSettings>)(_ => { }), (Func<bool>)(() => dark));
            ChooseAppearancePreset(fixture, state, "莓果粉");
            var savedDark = shared with { Preset = "dracula" };
            Assert.Equal(savedDark, ui.Appearance.Dark);
            Assert.Equal(shared, ui.Appearance.Light);
            Assert.Equal(shared, ui.Appearance.Shared);
            dark = false;
            fixture.Invoke(state, "Refresh");
            Assert.Equal("暖砂", fixture.Get<string>(fixture.Get<object>(fixture.Get<object>(state, "Preset"), "Selected"), "Label"));
            Assert.Equal(1, saves);
            ChooseAppearancePreset(fixture, state, "北境");
            Assert.Equal(shared with { Preset = "nord" }, ui.Appearance.Light);
            Assert.Equal(savedDark, ui.Appearance.Dark);
            var advanced = fixture.List(fixture.Get<object>(state, "Advanced"), "Rows").Cast<object>().ToArray();
            fixture.Command(advanced.Single(row => fixture.Get<string>(row, "Label") == "恢复当前外观"), "RunCommand").Execute(null);
            Assert.Equal(new UiAppearanceProfile(), ui.Appearance.Light);
            Assert.Equal(savedDark, ui.Appearance.Dark);
            Assert.Equal(shared, ui.Appearance.Shared);
            fixture.Set(advanced[0], "IsOn", false);
            Assert.Equal(shared, ui.Appearance.For(false));
            fixture.Set(advanced[0], "IsOn", true);
            Assert.Equal(new UiAppearanceProfile(), ui.Appearance.For(false));
            dark = true;
            fixture.Invoke(state, "Refresh");
            Assert.Equal(savedDark, ui.Appearance.For(true));
            Assert.Equal("莓果粉", fixture.Get<string>(fixture.Get<object>(fixture.Get<object>(state, "Preset"), "Selected"), "Label"));
            Assert.Equal(5, saves);
            Assert.Equal(UiThemes.ModeSystem, ui.AppearanceMode);
        });
        TestHarness.Test("外观模式和高级设置：切换档案、字号复位、字体选择、系统切换和恢复当前档", () =>
        {
            var settings = new AppSettings();
            var ui = settings.Ui;
            ui.AnimationLevel = UiAnimationLevel.Reduced;
            ui.GpuAnimationsEnabled = true;
            var subtitle = settings.Playback.SubtitleFontFamily;
            var danmaku = settings.Danmaku.FontFamily;
            var saves = 0;
            var dark = false;
            var state = fixture.NewRow("AppearanceSettings", ui, (Action)(() => saves++),
                (Action<UiSettings>)(_ => { }), (Func<bool>)(() => dark));
            var options = fixture.List(fixture.Get<object>(state, "Mode"), "Swatches").Cast<object>().ToArray();
            Assert.True(options.Select(option => fixture.Get<string>(option, "Id")).SequenceEqual(["system", "light", "dark"]));
            var section = fixture.Get<object>(state, "Advanced");
            Assert.Equal("高级", fixture.Get<string>(section, "DisplayTitle"));
            Assert.Equal("Visible", fixture.Get<object>(section, "HeadingVisibility").ToString());
            var rows = fixture.List(section, "Rows").Cast<object>().ToArray();
            Assert.True(rows.Select(row => fixture.Get<string>(row, "Label")).SequenceEqual(
                ["分别设置浅色和深色模式", "界面基础字号", "界面字体", "界面字重", "恢复当前外观"]));
            foreach (var row in rows)
                Assert.Equal(0d, fixture.Get<double>(fixture.Get<object>(row, "DividerThickness"), "Top"));
            var size = rows[1];
            var font = rows[2];
            var weight = rows[3];
            fixture.Invoke(state, "FillFonts", FontCatalogue.Empty.Including("Segoe UI").Including(UiAppearanceProfile.DefaultFamily));
            fixture.Set(options[2], "Checked", true);
            fixture.Set(options[0], "Checked", false);
            Assert.Equal(0, saves);
            fixture.Set(size, "Value", 18d);
            fixture.Set(font, "Selected", fixture.Invoke(font, "Resolve", "Segoe UI")!);
            fixture.Set(weight, "Selected", fixture.List(weight, "Choices")[2]!);
            Assert.Equal(new UiAppearanceProfile { FontSize = 18, FontFamily = "Segoe UI", FontWeight = "semibold" }, ui.Appearance.Shared);
            Assert.Equal(3, saves);
            fixture.Set(rows[0], "IsOn", true);
            fixture.Set(options[1], "Checked", true);
            Assert.Equal("light", ui.AppearanceMode);
            Assert.Equal(1, options.Count(option => fixture.Get<bool>(option, "IsCurrent")));
            fixture.Invoke(size, "RestoreSize");
            Assert.Equal(14, ui.Appearance.Light!.FontSize);
            Assert.Equal(18, ui.Appearance.Dark!.FontSize);
            fixture.Set(size, "Value", double.NaN);
            fixture.Invoke(size, "RestoreSize");
            Assert.Equal(14d, fixture.Get<double>(size, "Value"));
            fixture.Set(rows[0], "IsOn", false);
            Assert.Equal(18d, fixture.Get<double>(size, "Value"));
            fixture.Set(rows[0], "IsOn", true);
            Assert.Equal(14d, fixture.Get<double>(size, "Value"));
            fixture.Set(options[0], "Checked", true);
            Assert.Equal("system", ui.AppearanceMode);
            dark = true;
            var beforeRefresh = saves;
            fixture.Invoke(state, "Refresh");
            Assert.Equal(beforeRefresh, saves);
            Assert.Equal(18d, fixture.Get<double>(size, "Value"));
            fixture.Command(rows[4], "RunCommand").Execute(null);
            Assert.Equal(new UiAppearanceProfile(), ui.Appearance.Dark);
            Assert.Equal("Segoe UI", ui.Appearance.Light.FontFamily);
            Assert.Equal("system", ui.AppearanceMode);
            Assert.Equal(subtitle, settings.Playback.SubtitleFontFamily);
            Assert.Equal(danmaku, settings.Danmaku.FontFamily);
            Assert.Equal(UiAnimationLevel.Reduced, ui.AnimationLevel);
            Assert.True(ui.GpuAnimationsEnabled);
            Assert.Equal(18, ui.Appearance.Shared.FontSize);
        });
        foreach (var explicitOff in new[] { false, true })
            TestHarness.Test($"恢复当前外观单独落盘，保留动画缺省状态或隐藏的 GPU 选择，已关闭 {explicitOff}", () =>
            {
                using var temp = new FixtureDirectory();
                var store = new SettingsStore(new AppPaths(temp.FullName), PassthroughSecretProtector.Instance);
                var live = store.Load();
                if (explicitOff)
                {
                    live.Ui.AnimationLevel = UiAnimationLevel.Off;
                    live.Ui.GpuAnimationsEnabled = true;
                }
                live.Ui.Appearance = new() { Shared = new() { FontSize = 19 } };
                var saves = 0;
                var state = fixture.NewRow("AppearanceSettings", live.Ui, (Action)(() => { store.Save(live); saves++; }),
                    (Action<UiSettings>)(_ => { }), (Func<bool>)(() => false));
                var rows = fixture.List(fixture.Get<object>(state, "Advanced"), "Rows");
                var restore = rows.Cast<object>().Single(row => fixture.Get<string>(row, "Label") == "恢复当前外观");
                fixture.Command(restore, "RunCommand").Execute(null);
                Assert.Equal(1, saves);
                var saved = store.LoadStrict().Ui;
                Assert.Equal(UiAppearanceProfile.DefaultSize, saved.Appearance.Shared.FontSize);
                Assert.Equal(explicitOff ? UiAnimationLevel.Off : UiAnimationLevel.Full, saved.AnimationLevel);
                Assert.Equal(explicitOff, saved.GpuAnimationsEnabled);
                using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(store.Paths.SettingsFile));
                var ui = json.RootElement.GetProperty("Ui");
                Assert.Equal(explicitOff, ui.TryGetProperty("AnimationLevel", out _));
                Assert.Equal(explicitOff, ui.TryGetProperty("GpuAnimationsEnabled", out _));
            });
        TestHarness.Test("界面字体：缺失保留名称和回退提示，恢复后重扫不写入，英文显示调色及字体提示", () =>
            fixture.WithUiLanguage(UiLanguages.English, () =>
            {
                var ui = new UiSettings { Appearance = new() { Shared = new() { FontFamily = "Missing UI" } } };
                var state = fixture.NewRow("AppearanceSettings", ui, (Action)(() => throw new AssertionException("重扫不应保存")),
                    (Action<UiSettings>)(_ => { }), (Func<bool>)(() => false));
                var catalogue = FontCatalogue.Empty.Including("Segoe UI");
                fixture.Invoke(state, "FillFonts", catalogue);
                var advanced = fixture.Get<object>(state, "Advanced");
                var rows = fixture.List(advanced, "Rows");
                Assert.Equal("Advanced", fixture.Get<string>(advanced, "DisplayTitle"));
                Assert.Contains("fallback", fixture.Get<string>(rows[2]!, "DisplayNote"));
                Assert.Equal("Missing UI", fixture.Get<string>(rows[2]!, "BoxText"));
                Assert.Equal("Missing UI", ui.Appearance.Shared.FontFamily);
                fixture.Invoke(state, "FillFonts", catalogue.Including("Missing UI"));
                Assert.Contains("Subtitles", fixture.Get<string>(rows[2]!, "DisplayNote"));
                Assert.Equal("Accent color", fixture.Get<string>(fixture.List(state, "Colors")[0]!, "DisplayLabel"));
                Assert.Contains("After contrast adjustment: #", fixture.Get<string>(fixture.List(state, "Colors")[1]!, "EffectiveLabel"));
                Assert.Equal("Base text size", fixture.Get<string>(rows[1]!, "DisplayLabel"));
                Assert.Equal("Semibold", fixture.Get<string>(fixture.List(rows[3]!, "Choices")[2]!, "DisplayLabel"));
            }));
        TestHarness.Test("字幕颜色行：旧路径选色与清空仍各提交一次", () =>
        {
            var writes = new List<string>();
            var saves = 0;
            var row = fixture.NewRow("SettingColorRow", "文字颜色", null, "#FFFFFF",
                (Action<string>)(value => writes.Add(value)), (Action)(() => saves++));
            fixture.Set(row, "Color", "#123456");
            fixture.Set(row, "Color", "");
            Assert.Equal(2, saves);
            Assert.True(writes.SequenceEqual(new[] { "#123456", "" }));
        });
        TestHarness.Test("弹幕屏蔽词：从共享偏好重载真实文本行不再提交或重复保存", () =>
        {
            var commits = 0;
            var saves = 0;
            var row = fixture.NewRow("SettingTextRow", "屏蔽词", null, "多个词", "旧词",
                (Func<string, string>)(value => { commits++; return value; }), (Action)(() => saves++), (Action?)null);
            fixture.Invoke(row, "Reseed", "新词");
            Assert.Equal("新词", fixture.Get<string>(row, "Text"));
            Assert.Equal(0, commits);
            Assert.Equal(0, saves);
            fixture.Set(row, "IsEditing", true);
            fixture.Invoke(row, "Reseed", "外部消息");
            Assert.Equal("新词", fixture.Get<string>(row, "Text"));
            fixture.Set(row, "IsEditing", false);
            fixture.Set(row, "Text", "用户修改");
            Assert.Equal(1, commits);
            Assert.Equal(1, saves);
        });
        TestHarness.Test("R-073 缓存 built 分支接上轻量同步，不重读整页（源码接线）", () =>
        {
            Assert.True(fixture.CachedCalls.Contains(SaveStateMethod, StringComparer.Ordinal), "缓存分支必须同步共享保存状态");
            Assert.True(fixture.CachedCalls.SequenceEqual([SaveStateMethod, "RefreshAudioDevicesAsync", "RefreshWindowsHdrAsync"]),
                "缓存分支只读保存状态、音频设备和 Windows HDR 状态，不允许 Reload 或 Save");
        });
        TestHarness.Test("R-073 外部 TrySave 失败后重入，真实 VM 提示与重试一起开启", () =>
            CachedSaveTransition(fixture, nextSaveSucceeds: false));
        TestHarness.Test("R-073 外部 TrySave 成功后重入，真实 VM 提示与重试一起关闭", () =>
            CachedSaveTransition(fixture, nextSaveSucceeds: true));
        TestHarness.Test("R-073 未 Attach 的真实 VM 同步无副作用", () =>
        {
            var vm = fixture.NewViewModel();
            fixture.Invoke(vm, SaveStateMethod);
            Assert.False(fixture.Get<bool>(vm, "HasUnsavedChanges"));
            Assert.False(fixture.Command(vm, "RetrySaveCommand").CanExecute(null));
            Assert.False(fixture.Get<bool>(vm, "NoticeOpen"));
            Assert.Equal(0, fixture.List(vm, "Sections").Count);
        });

        // 2026-10-27 用户令「开启隐藏下方说明之后用线条分割每个功能」：说明收起时每行顶上画一条细线，
        // 每张卡的第一行不画。这里量的是真实的 SettingRow/SettingSection 接线（首行身份、行表增删后换人），
        // 屏上那条线由 settings 探针和自检的 ProbeCompactMode 另外量。
        TestHarness.Test("设置行：说明收起后行间画线，首行不画且随行表换人", () =>
        {
            static double Top(object thickness) =>
                (double)thickness.GetType().GetProperty("Top")!.GetValue(thickness)!;

            var first = fixture.NewRow("SettingFactRow", "第一行", "说明", "值", null, null);
            var second = fixture.NewRow("SettingFactRow", "第二行", "说明", "值", null, null);
            var section = fixture.NewSection(first, second);
            Assert.Equal(0, Top(fixture.Get<object>(first, "DividerThickness")));
            Assert.Equal(0, Top(fixture.Get<object>(second, "DividerThickness")));

            fixture.SetStatic("SettingRow", "NotesHidden", true);
            try
            {
                Assert.Equal(0, Top(fixture.Get<object>(first, "DividerThickness")));
                Assert.Equal(1, Top(fixture.Get<object>(second, "DividerThickness")));

                var rows = fixture.List(section, "Rows");
                rows.Remove(first);
                Assert.Equal(0, Top(fixture.Get<object>(second, "DividerThickness")));

                var third = fixture.NewRow("SettingFactRow", "第三行", "说明", "值", null, null);
                rows.Add(third);
                Assert.Equal(1, Top(fixture.Get<object>(third, "DividerThickness")));
                Assert.Equal(0, Top(fixture.Get<object>(second, "DividerThickness")));
            }
            finally
            {
                fixture.SetStatic("SettingRow", "NotesHidden", false);
            }

            Assert.Equal(0, Top(fixture.Get<object>(second, "DividerThickness")));
        });

        TestHarness.Test("设置卡片说明：独立于精简模式显隐，空白折叠且英文前缀拆分正确", () =>
        {
            var blank = fixture.NewSection("关于", "空白卡", "   ");
            Assert.Equal("Collapsed", fixture.Get<object>(blank, "DescriptionVisibility").ToString());

            var withPrefix = fixture.NewSection("视频输出", "着色器", "自动保存，下次播放生效。 预设与着色器开关相互独立。");
            var prefixOnly = fixture.NewSection("视频输出", "基础输出", "自动保存，下次播放生效。");
            Assert.Equal("Visible", fixture.Get<object>(withPrefix, "DescriptionVisibility").ToString());

            fixture.SetStatic("SettingRow", "NotesHidden", true);
            try
            {
                Assert.Equal("Visible", fixture.Get<object>(withPrefix, "DescriptionVisibility").ToString(),
                    "隐藏功能下方说明不能把卡片级别的 Description 收起");
            }
            finally { fixture.SetStatic("SettingRow", "NotesHidden", false); }

            fixture.WithUiLanguage(UiLanguages.English, () =>
            {
                Assert.Equal("Saves automatically; applies to the next playback.",
                    fixture.Get<string>(prefixOnly, "DisplayDescription"));
                Assert.Equal("Saves automatically; applies to the next playback. Presets and shader enablement are independent.",
                    fixture.Get<string>(withPrefix, "DisplayDescription"));
            });
        });

        TestHarness.Test("设置行：响应式控件列宽按 580 阈值与 0.01 滞回切换并通知页面所有行", () =>
        {
            static double ColumnWidth(object row)
            {
                var gridLength = row.GetType().GetProperty("ControlColumnWidth")!.GetValue(row)!;
                return (double)gridLength.GetType().GetProperty("Value")!.GetValue(gridLength)!;
            }

            var restore = fixture.GetStatic<double>("SettingRow", "CurrentControlColumnWidth");
            var row = fixture.NewRow("SettingFactRow", "行宽", "说明", "值", null, null);
            var vm = fixture.NewViewModel();
            var mode = fixture.NewRow("SettingThemeRow", new UiSettings(), (Action)(() => { }));
            fixture.List(vm, "Sections").Add(fixture.NewSection(row, mode));
            var modeChanges = new List<string>();
            ((INotifyPropertyChanged)mode).PropertyChanged += (_, args) => modeChanges.Add(args.PropertyName ?? "");
            var changes = new List<string>();
            ((INotifyPropertyChanged)row).PropertyChanged += (_, args) => changes.Add(args.PropertyName ?? "");
            try
            {
                Assert.Equal(180d, (double)fixture.InvokeStatic("SettingRow", "ComputeControlColumnWidth", 400d)!);
                Assert.Equal(180d, (double)fixture.InvokeStatic("SettingRow", "ComputeControlColumnWidth", 579.9d)!);
                foreach (var wide in new[] { 580d, 900d, 0d, -50d, double.NaN })
                    Assert.Equal(320d, (double)fixture.InvokeStatic("SettingRow", "ComputeControlColumnWidth", wide)!);

                Assert.True((bool)fixture.InvokeStatic("SettingRow", "SetControlColumnWidth", 320d)!
                    || Math.Abs(fixture.GetStatic<double>("SettingRow", "CurrentControlColumnWidth") - 320d) < 0.01);
                Assert.False((bool)fixture.InvokeStatic("SettingRow", "SetControlColumnWidth", 320.005d)!);
                Assert.True((bool)fixture.InvokeStatic("SettingRow", "SetControlColumnWidth", 180d)!);
                Assert.Equal(180d, fixture.GetStatic<double>("SettingRow", "CurrentControlColumnWidth"));
                Assert.Equal(180d, ColumnWidth(row));
                Assert.False((bool)fixture.InvokeStatic("SettingRow", "SetControlColumnWidth", 180.005d)!);

                fixture.Invoke(vm, "RefreshControlColumnWidth");
                Assert.Equal(1, changes.Count(name => name == "ControlColumnWidth"));

                Assert.True((bool)fixture.InvokeStatic("SettingRow", "SetControlColumnWidth", 320d)!);
                fixture.Invoke(vm, "RefreshControlColumnWidth");
                Assert.Equal(320d, ColumnWidth(row));
                Assert.Equal(2, changes.Count(name => name == "ControlColumnWidth"));
                Assert.Equal(2, modeChanges.Count(name => name == "PreviewColumn"));
                Assert.False(changes.Contains("PreviewColumn"));
                foreach (var width in new[] { 579d, 580d, 581d })
                {
                    var columnWidth = fixture.InvokeStatic("SettingRow", "ComputeControlColumnWidth", width)!;
                    fixture.InvokeStatic("SettingRow", "SetControlColumnWidth", columnWidth);
                    fixture.Invoke(vm, "RefreshControlColumnWidth");
                    Assert.Equal(width < 580 ? 0 : 1, fixture.Get<int>(mode, "PreviewColumn"));
                    Assert.Equal(width < 580 ? 1 : 0, fixture.Get<int>(mode, "PreviewRow"));
                    Assert.Equal(width < 580 ? 2 : 1, fixture.Get<int>(mode, "PreviewSpan"));
                }
            }
            finally
            {
                fixture.InvokeStatic("SettingRow", "SetControlColumnWidth", restore);
                ((IDisposable)vm).Dispose();
            }
        });

        TestHarness.Test("音频输出：直通卡片拆为五个独立开关并逐项持久化", () =>
        {
            var settings = new FakeSettings();
            var vm = fixture.NewViewModel();
            fixture.Attach(vm, settings, fixture.NewLauncher());
            try
            {
                var passthrough = ((IEnumerable)fixture.Invoke(vm, "AudioSections")!).Cast<object>()
                    .Single(card => fixture.Get<string>(card, "Title") == "直通");
                var rows = fixture.List(passthrough, "Rows").Cast<object>().ToArray();
                Assert.Equal(5, rows.Length);
                Assert.Equal(5, (int)fixture.InvokeStatic("SettingsViewModel", "Containers", passthrough)!);
                Assert.True(rows.All(row => row.GetType().Name == "SettingToggleRow"));
                Assert.True(rows.Select(row => fixture.Get<string>(row, "Label"))
                    .SequenceEqual(new[] { "直通 AC3", "直通 EAC3", "直通 DTS", "直通 DTS-HD", "直通 TrueHD" }));
                foreach (var row in rows)
                    Assert.Contains("mpv：audio-spdif", fixture.Get<string>(row, "Note"));

                var trueHd = rows[4];
                fixture.Set(trueHd, "IsOn", true);
                Assert.True(settings.Settings.Audio.PassthroughCodecs.Contains("truehd", StringComparer.OrdinalIgnoreCase));
                Assert.Equal(1, settings.TrySaveCalls);
                fixture.Set(trueHd, "IsOn", false);
                Assert.False(settings.Settings.Audio.PassthroughCodecs.Contains("truehd", StringComparer.OrdinalIgnoreCase));
                Assert.Equal(2, settings.TrySaveCalls);
            }
            finally { ((IDisposable)vm).Dispose(); }
        });

        TestHarness.Test("设置分类：左栏保持既定次序，建卡按同一目录分组", () =>
        {
            var vm = fixture.NewViewModel();
            using var lifetime = (IDisposable)vm;
            var settings = new FakeSettings();
            settings.Settings.Danmaku.Enabled = true;
            fixture.Attach(vm, settings, fixture.NewLauncher(), new ShaderStaging(settings.Settings));
            var sidebar = fixture.List(vm, "Categories").Cast<object>().Select(entry => fixture.Get<string>(entry, "Label"));
            string[] expectedSidebar =
                ["主页", "界面", "播放器", "播放行为", "视频输出", "音频输出", "字幕", "弹幕", "快捷键", "MoviePilot", "服务器", "诊断", "关于"];
            Assert.Equal(string.Join('、', expectedSidebar), string.Join('、', sidebar));
            Assert.Equal("主页", fixture.Get<string>(vm, "SelectedCategory"));

            // 界面色板构造 WinUI 画刷，由真实设置探针加载。其余卡走首次加载使用的实际构建器。
            ShellFixture.AddRegisteredSections(vm, label => label != "界面");
            Assert.Contains("category.AddSections(this);", fixture.ViewModelSource, "正式 Reload 使用注册表");
            var sections = fixture.List(vm, "Sections").Cast<object>().ToArray();
            var groups = sections.Select(section => fixture.Get<string>(section, "Category")).Distinct();
            Assert.Equal(string.Join('、', expectedSidebar.Where(label => label is not ("界面" or "服务器" or "诊断"))),
                string.Join('、', groups));

            CheckCardOrder("主页", "轮播图", "主页版面", "媒体库封面");
            CheckCardOrder("播放器", "播放器", "自定义 mpv.conf");
            CheckCardOrder("播放行为", "播放行为", "音轨", "资源筛选", "截图");
            CheckCardOrder("视频输出", "基础输出", "画质与着色器", "HDR 与杜比视界", "缓冲", "补帧");
            CheckCardOrder("音频输出", "输出设备", "响度", "直通");
            CheckCardOrder("字幕", "字幕", "字幕外观", "编码与画面", "实时字幕翻译", "服务与密钥", "译文外观");
            CheckCardOrder("弹幕", "弹幕", "来源与聚合", "显示与外观", "类型与屏蔽");
            CheckCardOrder("MoviePilot", "MoviePilot", "AniBT 下载");
            Assert.False(sections.Any(section => fixture.Get<string>(section, "Title").Contains("豆瓣", StringComparison.Ordinal)));
            CheckCardOrder("关于", "关于", "启动", "更新", "网络", "文件与缓存", "备份与恢复");
            var aboutLabels = sections.Where(section => fixture.Get<string>(section, "Category") == "关于")
                .SelectMany(section => fixture.List(section, "Rows").Cast<object>())
                .Select(row => fixture.Get<string>(row, "Label"));
            Assert.False(aboutLabels.Contains("Emby 实时库通知", StringComparer.Ordinal));
            var retired = new[] { "应用凭据", "使用自己的应用凭据", "AppId", "AppSecret", "弹弹play 开发者中心" };
            var danmakuLabels = sections.Where(section => fixture.Get<string>(section, "Category") == "弹幕")
                .SelectMany(section => fixture.List(section, "Rows").Cast<object>())
                .Select(row => fixture.Get<string>(row, "Label"));
            Assert.False(danmakuLabels.Intersect(retired, StringComparer.Ordinal).Any());
            Assert.Equal(0, settings.TrySaveCalls);

            void CheckCardOrder(string category, params string[] expected)
            {
                var titles = sections.Where(section => fixture.Get<string>(section, "Category") == category)
                    .Select(section => fixture.Get<string>(section, "Title"));
                Assert.Equal(string.Join('、', expected), string.Join('、', titles), category);
            }
        });

        TestHarness.Test("设置搜索：打格子退役后旧词不再命中任何设置行", () =>
        {
            var vm = fixture.NewViewModel();
            using var lifetime = (IDisposable)vm;
            var settings = new FakeSettings();
            fixture.Attach(vm, settings, fixture.NewLauncher(), new ShaderStaging(settings.Settings));
            ShellFixture.AddRegisteredSections(vm, label => label != "界面");
            fixture.Set(vm, "SettingsSearchQuery", "打格子");
            Assert.Equal(0, fixture.List(vm, "SettingsSearchResults").Count);
            Assert.Equal(0, fixture.List(vm, "Sections").Cast<object>().Count(section =>
                fixture.Get<string>(section, "Title").Contains("打格子", StringComparison.Ordinal)
                || fixture.Get<string>(section, "Description").Contains("打格子", StringComparison.Ordinal)));
        });

        TestHarness.Test("设置分类：播放后端与 IPC 切换保留各卡位置和已保存偏好", () =>
        {
            var vm = fixture.NewViewModel();
            using var lifetime = (IDisposable)vm;
            var settings = new FakeSettings();
            settings.Settings.Mpv.Backend = MpvBackendKind.ExternalMpv;
            settings.Settings.Mpv.EnableIpc = false;
            settings.Settings.Danmaku.Enabled = true;
            fixture.Attach(vm, settings, fixture.NewLauncher());
            fixture.Set(vm, "SelectedCategory", "播放器");
            ShellFixture.AddRegisteredSections(vm, label => label is "播放器" or "字幕" or "弹幕" or "快捷键");
            fixture.Invoke(vm, "RefreshDanmakuAvailability");
            var sections = fixture.List(vm, "Sections");
            var stableSubtitle = sections.Cast<object>().Single(section => fixture.Get<string>(section, "Title") == "字幕外观");
            AssertSections(builtIn: false, translation: false);

            SelectBackend("内置播放器（libmpv）");
            AssertSections(builtIn: true, translation: true);
            SelectBackend("外部 mpv.exe（独立窗口）");
            AssertSections(builtIn: false, translation: false);
            fixture.Set(PlayerRow("启用 IPC 进度通道"), "IsOn", true);
            AssertSections(builtIn: false, translation: true);
            fixture.Set(PlayerRow("启用 IPC 进度通道"), "IsOn", false);
            AssertSections(builtIn: false, translation: false);
            SelectBackend("内置播放器（libmpv）");
            AssertSections(builtIn: true, translation: true);
            Assert.Equal(5, settings.TrySaveCalls);

            object PlayerRow(string label)
            {
                var player = sections.Cast<object>().Single(section => fixture.Get<string>(section, "Title") == "播放器");
                return fixture.List(player, "Rows").Cast<object>().Single(row => fixture.Get<string>(row, "Label") == label);
            }

            void SelectBackend(string label)
            {
                var row = PlayerRow("播放后端");
                var choice = fixture.Get<IEnumerable>(row, "Choices").Cast<object>().Single(item => fixture.Get<string>(item, "Label") == label);
                fixture.Set(row, "Selected", choice);
            }

            void AssertSections(bool builtIn, bool translation)
            {
                var entries = fixture.List(vm, "Categories").Cast<object>().Select(entry => fixture.Get<string>(entry, "Label"))
                    .Where(label => label is "字幕" or "弹幕" or "快捷键");
                Assert.Equal(builtIn ? "字幕、弹幕、快捷键" : "字幕、快捷键", string.Join('、', entries));
                var categories = sections.Cast<object>().Select(section => fixture.Get<string>(section, "Category")).Distinct();
                Assert.Equal(builtIn ? "播放器、字幕、弹幕、快捷键" : "播放器、字幕、快捷键", string.Join('、', categories));
                var order = sections.Cast<object>().Where(section => fixture.Get<string>(section, "Category") != "快捷键")
                    .Select(section => fixture.Get<string>(section, "Title"));
                var expected = new List<string> { "播放器" };
                if (builtIn) expected.Add("自定义 mpv.conf");
                expected.AddRange(["字幕", "字幕外观", "编码与画面"]);
                if (translation) expected.AddRange(["实时字幕翻译", "服务与密钥", "译文外观"]);
                if (builtIn) expected.AddRange(["弹幕", "来源与聚合", "显示与外观", "类型与屏蔽"]);
                Assert.Equal(string.Join('、', expected), string.Join('、', order));
                Assert.True(ReferenceEquals(stableSubtitle,
                    sections.Cast<object>().Single(section => fixture.Get<string>(section, "Title") == "字幕外观")));
                Assert.True(settings.Settings.Danmaku.Enabled);
            }
        });

        TestHarness.Test("画面菜单的每个设置落点都能选中本机卡片", () =>
        {
            var vm = fixture.NewViewModel();
            using var lifetime = (IDisposable)vm;
            foreach (var link in PlayerSettingsLinks.All)
            {
                var entry = fixture.Invoke(vm, "EntryFor", link.Category);
                Assert.NotNull(entry, link.Category);
                Assert.Equal(link.Category, fixture.Get<string>(entry!, "CardCategory"));
                Assert.Equal(link.Category, fixture.Get<string>(entry!, "Key"));
                fixture.Set(vm, "SelectedCategory", link.Category);
                Assert.True(ReferenceEquals(entry, fixture.Get<object>(vm, "SelectedEntry")), link.Category);
                Assert.False(fixture.Get<bool>(vm, "ShowsHosted"), link.Category);
            }
        });

        // 用户令 2026-11-28「在设置关于中新增一个问题反馈栏」：这一行只把默认浏览器叫到本项目的 Issues 页。
        // 和目录那几颗按钮不同，它走 OpenUrl 而不是 OpenFolder；地址写错或者那头没接上，屏上只是一行点了没反应。
        TestHarness.Test("关于：问题反馈行打开本项目 Issues 页，不写设置（真实行命令）", () =>
        {
            var settings = new FakeSettings();
            var launcher = fixture.NewLauncher();
            var vm = fixture.NewViewModel();
            fixture.Attach(vm, settings, launcher);
            try
            {
                var rows = ((IEnumerable)fixture.Invoke(vm, "AboutSections")!)
                    .Cast<object>()
                    .SelectMany(card => fixture.List(card, "Rows").Cast<object>())
                    .ToArray();
                var feedback = rows.Single(row => fixture.Get<string>(row, "Label") == AboutFacts.FeedbackLabel);
                Assert.Equal("Visible", fixture.Get<object>(feedback, "ActionVisibility").ToString());
                Assert.Equal(0, fixture.Get<string>(feedback, "Value").Length);

                fixture.Command(feedback, "RunCommand").Execute(null);

                Assert.Equal(AboutFacts.IssuesUrl, launcher.OpenedUrls.Single());
                Assert.Equal(0, launcher.Opened.Count);
                Assert.Equal(0, settings.TrySaveCalls);
            }
            finally { ((IDisposable)vm).Dispose(); }
        });

        TestHarness.Test("R-060 关于四目录共用 Task 入口，截图不再自行建目录（源码接线）", () =>
        {
            Assert.Equal(typeof(Task), fixture.Method(OpenDirectoryMethod).ReturnType);
            Assert.Equal(4, Regex.Matches(fixture.AboutSource, @"\bOpenDirectoryAsync\(").Count);
            Assert.False(fixture.AboutSource.Contains("_launcher?.OpenFolder", StringComparison.Ordinal));
            Assert.False(fixture.ViewModelSource.Contains("private void OpenScreenshotDirectory()", StringComparison.Ordinal));
        });
        foreach (var label in DirectoryLabels)
        {
            TestHarness.Test($"R-060 {label}正常打开，真实行命令只调用假 launcher 一次", () =>
                DirectoryCommandAsync(fixture, label, error: null).GetAwaiter().GetResult());
            foreach (var kind in new[] { "权限", "IO", "启动" })
            {
                TestHarness.Test($"R-060 {label}{kind}失败，真实行命令不外溢并通知页面", () =>
                    DirectoryCommandAsync(fixture, label, LauncherError(kind)).GetAwaiter().GetResult());
            }
        }
        TestHarness.Test("R-060 截图点击读取最新配置路径，而非建卡时的旧路径", () =>
            DirectoryCommandAsync(fixture, "截图目录", error: null, changeScreenshot: true).GetAwaiter().GetResult());
        TestHarness.Test("R-060 真实 Task 入口成功可 await，不保存设置", () =>
            DirectoryTaskAsync(fixture, error: null).GetAwaiter().GetResult());
        foreach (var kind in new[] { "权限", "IO", "启动" })
        {
            TestHarness.Test($"R-060 真实 Task 入口承接{kind}异常，任务成功完成且留下错误提示", () =>
                DirectoryTaskAsync(fixture, LauncherError(kind)).GetAwaiter().GetResult());
        }
        TestHarness.Test("R-060 未 Attach、空白目录调用 Task 安全无效", () =>
        {
            var vm = fixture.NewViewModel();
            ((Task)fixture.Invoke(vm, OpenDirectoryMethod, "X:\\假目录|不触盘")!).GetAwaiter().GetResult();
            var settings = new FakeSettings();
            var launcher = fixture.NewLauncher();
            fixture.Attach(vm, settings, launcher);
            foreach (var empty in new[] { "", " ", "\t\r\n" })
                ((Task)fixture.Invoke(vm, OpenDirectoryMethod, empty)!).GetAwaiter().GetResult();
            Assert.Equal(0, launcher.Opened.Count);
            Assert.Equal(0, settings.TrySaveCalls);
            Assert.False(fixture.Get<bool>(vm, "NoticeOpen"));
        });
    }

    private static void ChooseAppearancePreset(ShellFixture fixture, object state, string label)
    {
        var row = fixture.Get<object>(state, "Preset");
        var selected = fixture.List(row, "Choices").Cast<object>().Single(choice => fixture.Get<string>(choice, "Label") == label);
        fixture.Set(row, "Selected", selected);
    }

    private static void AssertChoiceSwatch(ShellFixture fixture, object choice, UiPalette colors)
    {
        var swatch = fixture.Get<object>(choice, "Swatch");
        Assert.Equal("Visible", fixture.Get<object>(choice, "SwatchVisibility").ToString());
        Assert.Equal(colors.Window.ToRgbHex(), fixture.Get<string>(swatch, "BackgroundHex"));
        Assert.Equal(colors.Accent.ToRgbHex(), fixture.Get<string>(swatch, "ForegroundHex"));
        Assert.Equal(colors.Surface.ToRgbHex(), fixture.Get<string>(swatch, "SurfaceHex"));
        Assert.Equal(colors.Text.ToRgbHex(), fixture.Get<string>(swatch, "TextHex"));
    }

    private static void AssertAppearanceColors(ShellFixture fixture, object state, UiPalette colors)
    {
        var rows = fixture.List(state, "Colors");
        var values = new[] { colors.Accent, colors.Window, colors.Text };
        for (var index = 0; index < values.Length; index++)
        {
            Assert.Equal(values[index].ToRgbHex(), fixture.Get<string>(rows[index]!, "Color"));
            Assert.Equal(values[index].ToRgbHex(), fixture.Get<string>(rows[index]!, "EffectiveHex"));
        }
    }

    private static void RestoreWarnings(ShellFixture fixture, bool english)
    {
        var marker = "restore-" + Guid.NewGuid().ToString("N");
        var file = Path.Combine(fixture.Paths.Root, marker + ".json");
        var stage = "";
        var opens = 0;
        var reads = 0;
        var confirms = 0;
        var settings = new FakeSettings
        {
            ReadPreferences = path =>
            {
                reads++;
                return stage switch
                {
                    "missing" => throw new FileNotFoundException(path, path),
                    "denied" => throw new UnauthorizedAccessException(path),
                    "future" => SettingsMigration.FromStrictJson($$"""{"SchemaVersion":{{AppSettings.CurrentSchemaVersion + 1}}}""", marker),
                    "type" => SettingsMigration.FromStrictJson("""{"SchemaVersion":2,"Video":false}""", marker),
                    "decline" or "dialog" => SettingsMigration.FromStrictJson("""{"SchemaVersion":2,"Video":{"NetworkCacheMegabytes":512}}""", marker),
                    _ => SettingsMigration.FromStrictJson("""{"SchemaVersion":2,"Video":""", marker)
                };
            }
        };
        settings.Settings.Buffer.LanMegabytes = 128;
        var vm = fixture.NewViewModel();
        using var lifetime = (IDisposable)vm;
        fixture.Attach(vm, settings, fixture.NewLauncher());
        var row = ((IEnumerable)fixture.Invoke(vm, "AboutSections")!).Cast<object>()
            .SelectMany(card => fixture.List(card, "Rows").Cast<object>())
            .Single(item => fixture.Get<string>(item, "Label") == "恢复配置");
        var command = fixture.Command(row, "RunCommand");
        Delegate Bind(string name, int index, Delegate callback) =>
            callback.Method.CreateDelegate(fixture.Method(name).GetParameters()[index].ParameterType, callback.Target);
        Func<string, Task<string?>> save = _ => throw new AssertionException("恢复配置误入导出");
        Func<Task<string?>> open = () =>
        {
            opens++;
            return stage switch
            {
                "cancel" => Task.FromCanceled<string?>(new CancellationToken(true)),
                "picker" => Task.FromException<string?>(new InvalidOperationException(file)),
                _ => Task.FromResult<string?>(file)
            };
        };
        Func<string, string, string, Task<bool>> confirm = (_, _, _) =>
        {
            confirms++;
            return stage == "dialog" ? Task.FromException<bool>(new InvalidOperationException(file)) : Task.FromResult(false);
        };
        fixture.Invoke(vm, "UseFilePickers", Bind("UseFilePickers", 0, save), Bind("UseFilePickers", 1, open));
        fixture.Invoke(vm, "UseConfirm", Bind("UseConfirm", 0, confirm));
        var log = new RingBufferLogSink();
        Log.UseSink(log);
        try
        {
            // 选择器和确认都只返回已完成的任务。每次都从同一行重开，上一轮的提示不能替下一轮通过。
            foreach (var step in new[] { "broken", "future", "type", "missing", "denied", "cancel", "picker", "dialog", "decline", "retry" })
            {
                stage = step;
                opens = reads = confirms = 0;
                fixture.Invoke(vm, "DismissNotice");
                command.Execute(null);
                Assert.Equal(1, opens, step);
                Assert.Equal(step is "cancel" or "picker" ? 0 : 1, reads, step);
                Assert.Equal(step is "dialog" or "decline" ? 1 : 0, confirms, step);
                Assert.Equal(0, settings.TrySaveCalls, step);
                Assert.Equal(128, settings.Settings.Buffer.LanMegabytes, step);
                Assert.False(log.Snapshot().Any(entry => entry.Detail is not null || entry.ToString().Contains(marker, StringComparison.Ordinal)), step);
                if (step is "cancel" or "decline")
                {
                    Assert.False(fixture.Get<bool>(vm, "NoticeOpen"), step);
                    continue;
                }
                var (severity, title, message) = step switch
                {
                    "missing" or "denied" => ("Warning", english ? "Could not read the preferences backup" : "无法读取配置备份",
                        english ? "Check that the file exists and you can read it, then try again." : "请确认文件存在且有读取权限，然后重试。"),
                    "picker" or "dialog" => ("Error", english ? "Could not restore preferences" : "恢复配置失败",
                        english ? "Check your current preferences before trying again." : "请检查当前设置后再重试。"),
                    _ => ("Warning", english ? "This file is not a valid preferences backup" : "这个文件不是有效的配置备份",
                        english ? "Your preferences are unchanged. Choose a backup supported by this version of Momoka." : "当前设置未更改。请选择此版本的 Momoka 支持的备份文件。")
                };
                Assert.True(fixture.Get<bool>(vm, "NoticeOpen"), step);
                Assert.Equal(severity, fixture.Get<object>(vm, "NoticeSeverity").ToString(), step);
                // 失败报告也不回显异常正文或文件名。
                Assert.True(title == fixture.Get<string>(vm, "NoticeTitle"), step + " 标题");
                Assert.True(message == fixture.Get<string>(vm, "NoticeMessage"), step + " 正文");
            }
        }
        finally { Log.UseSink(NullLogSink.Instance); }
    }

    private static void MotionPersistence(ShellFixture fixture)
    {
        using var temp = new FixtureDirectory();
        var paths = new AppPaths(temp.FullName);
        var store = new SettingsStore(paths, PassthroughSecretProtector.Instance);
        var export = Path.Combine(temp.FullName, "preferences.json");
        using (var service = new SettingsService(store, store.Load()))
        using (var vm = (IDisposable)fixture.NewViewModel())
        {
            Assert.False(File.Exists(paths.SettingsFile));
            // 匿名旧存档带有显式偏好。页面建卡和后续操作都不能替用户改掉这一位。
            service.Settings.Ui.GpuAnimationsEnabled = true;
            Assert.True(service.TrySave());
            var rows = AttachRows(vm, service);
            Assert.Equal("UI 动画 GPU 硬件加速", fixture.Get<string>(rows[1]!, "Label"));
            Assert.False(fixture.Get<bool>(rows[1]!, "IsOn"));
            fixture.Set(rows[1]!, "IsOn", true);
            Assert.True(store.LoadStrict().Ui.UiAnimationHardwareAcceleration);
            Assert.True(store.LoadStrict().Ui.GpuAnimationsEnabled);
            var previous = File.ReadAllBytes(paths.SettingsFile);
            using (var locked = new FileStream(paths.SettingsFile, FileMode.Open, FileAccess.Read, FileShare.Read))
                Select(rows, UiAnimationLevel.Reduced);
            Assert.True(fixture.Get<bool>(vm, "HasUnsavedChanges"));
            Assert.Equal(UiAnimationLevel.Reduced, service.Settings.Ui.AnimationLevel);
            Assert.True(previous.SequenceEqual(File.ReadAllBytes(paths.SettingsFile)));
            var retry = fixture.Command(vm, "RetrySaveCommand");
            Assert.True(retry.CanExecute(null));
            retry.Execute(null);
            Assert.False(fixture.Get<bool>(vm, "HasUnsavedChanges"));
            Assert.Equal(UiAnimationLevel.Reduced, store.LoadStrict().Ui.AnimationLevel);
            Select(rows, UiAnimationLevel.Off);
            service.ExportPreferences(export);
        }
        var restarted = new SettingsStore(paths, PassthroughSecretProtector.Instance);
        using var live = new SettingsService(restarted, restarted.Load());
        using var next = (IDisposable)fixture.NewViewModel();
        var backup = File.ReadAllBytes(paths.SettingsBackupFile);
        var current = AttachRows(next, live);
        Assert.True(backup.SequenceEqual(File.ReadAllBytes(paths.SettingsBackupFile)));
        AssertHidden();
        SettingsReset.Restore(live.Settings);
        fixture.Invoke(next, "RefreshSettingsApplicability");
        Assert.Equal("完整", Selected());
        Assert.False(live.Settings.Ui.GpuAnimationsEnabled);
        Assert.False(live.Settings.Ui.UiAnimationHardwareAcceleration);
        Assert.Equal("UI 动画 GPU 硬件加速", fixture.Get<string>(current[1]!, "Label"));
        Assert.False(fixture.Get<bool>(current[1]!, "IsOn"));
        SettingsPreferences.Apply(live.Settings, live.ReadBackup(export));
        fixture.Invoke(next, "RefreshSettingsApplicability");
        AssertHidden();
        Select(current, UiAnimationLevel.Reduced);
        Assert.Equal("封面文字对齐", fixture.Get<string>(current[1]!, "Label"));
        Assert.True(live.Settings.Ui.GpuAnimationsEnabled);
        var saved = restarted.LoadStrict().Ui;
        Assert.Equal(UiAnimationLevel.Reduced, saved.AnimationLevel);
        Assert.True(saved.GpuAnimationsEnabled);
        Assert.True(saved.UiAnimationHardwareAcceleration);

        IList AttachRows(object vm, ISettingsService settings)
        {
            fixture.Attach(vm, settings, fixture.NewLauncher());
            var section = fixture.Invoke(vm, "InterfacePreferencesCard")!;
            fixture.List(vm, "Sections").Add(section);
            return fixture.List(section, "Rows");
        }
        void Select(IList rows, UiAnimationLevel target) =>
            fixture.Set(rows[0]!, "Selected", fixture.List(rows[0]!, "Choices")[(int)target]!);
        string Selected() => fixture.Get<string>(fixture.Get<object>(current[0]!, "Selected"), "Label");
        void AssertHidden()
        {
            Assert.Equal("关闭", Selected());
            Assert.True(live.Settings.Ui.GpuAnimationsEnabled);
            Assert.True(live.Settings.Ui.UiAnimationHardwareAcceleration);
            Assert.False(current.Cast<object>().Any(row => fixture.Get<string>(row, "Label") is "GPU 动画加速" or "UI 动画 GPU 硬件加速"));
        }
    }

    private static void MotionBackupCommands(ShellFixture fixture)
    {
        using var temp = new FixtureDirectory();
        var paths = new AppPaths(temp.FullName);
        var store = new SettingsStore(paths, PassthroughSecretProtector.Instance);
        using var service = new SettingsService(store, store.Load());
        using var vm = (IDisposable)fixture.NewViewModel();
        fixture.Attach(vm, service, fixture.NewLauncher());
        var ui = service.Settings.Ui;
        ui.AnimationLevel = UiAnimationLevel.Reduced;
        ui.GpuAnimationsEnabled = true;
        Assert.True(service.TrySave());
        var export = Path.Combine(temp.FullName, "preferences.json");
        var invalid = Path.Combine(temp.FullName, "invalid.json");
        var prompts = new List<string>();
        string? selected = null;
        // 文件框和确认框是此处唯一的交互替身。同步返回保证行命令结束时能读到拒绝或取消的最终状态。
        Func<string, Task<string?>> save = _ => selected switch
        {
            "cancel" => Task.FromCanceled<string?>(new CancellationToken(true)),
            "error" => Task.FromException<string?>(new IOException(export)),
            _ => Task.FromResult(selected)
        };
        Func<Task<string?>> open = () => Task.FromResult(selected);
        Func<string, string, string, Task<bool>> cancel = (title, message, _) =>
        {
            if (title == "恢复配置") Assert.Contains("备份中缺少的偏好将使用默认值", message);
            prompts.Add(title);
            return Task.FromResult(false);
        };
        var picker = fixture.Method("UseFilePickers").GetParameters();
        fixture.Invoke(vm, "UseFilePickers", save.Method.CreateDelegate(picker[0].ParameterType, save.Target),
            open.Method.CreateDelegate(picker[1].ParameterType, open.Target));
        var confirm = fixture.Method("UseConfirm").GetParameters()[0].ParameterType;
        fixture.Invoke(vm, "UseConfirm", cancel.Method.CreateDelegate(confirm, cancel.Target));
        var rows = ((IEnumerable)fixture.Invoke(vm, "AboutSections")!).Cast<object>()
            .SelectMany(card => fixture.List(card, "Rows").Cast<object>()).ToArray();
        Run("备份配置文件");
        Run("恢复配置");
        Assert.False(fixture.Get<bool>(vm, "NoticeOpen"));
        Assert.False(File.Exists(export));
        selected = "cancel";
        Run("备份配置文件");
        Assert.False(fixture.Get<bool>(vm, "NoticeOpen"));
        foreach (var failed in new[] { "error", paths.SettingsFile })
        {
            selected = failed;
            fixture.Invoke(vm, "DismissNotice");
            Run("备份配置文件");
            Assert.True(fixture.Get<bool>(vm, "NoticeOpen"), "文件选择和写入失败都应有提示");
            Assert.Equal("备份配置文件失败", fixture.Get<string>(vm, "NoticeTitle"));
            Assert.Equal("Error", fixture.Get<object>(vm, "NoticeSeverity").ToString());
            Assert.DoesNotContain(paths.Root, fixture.Get<string>(vm, "NoticeMessage"));
            Assert.Equal(service.Settings.DeviceId, store.LoadStrict().DeviceId);
        }
        selected = export;
        Run("备份配置文件");
        var exported = service.ReadBackup(export).Ui;
        Assert.Equal(UiAnimationLevel.Reduced, exported.AnimationLevel);
        Assert.True(exported.GpuAnimationsEnabled);
        // 同步保存成功和失败均会通知。先验证观察器确实接到了已知的保存。
        var saveAttempts = 0;
        service.SaveStateChanged += (_, _) => saveAttempts++;
        ui.AnimationLevel = UiAnimationLevel.Off;
        Assert.True(service.TrySave());
        Assert.Equal(1, saveAttempts);
        saveAttempts = 0;
        var main = Snapshot(paths.SettingsFile);
        var recovery = Snapshot(paths.SettingsBackupFile);
        selected = invalid;
        File.WriteAllText(invalid, """{"SchemaVersion":28,"Other":true}""");
        fixture.Invoke(vm, "DismissNotice");
        Run("恢复配置");
        Assert.Equal(0, prompts.Count);
        Assert.Equal("这个文件不是有效的配置备份", fixture.Get<string>(vm, "NoticeTitle"));
        Unchanged("不含偏好");
        foreach (var bom in new[] { false, true })
            foreach (var fields in new[]
            {
            "\"AnimationLevel\":9", "\"GpuAnimationsEnabled\":\"bad\"", "\"AnimationLevel\":",
            "\"AnimationLevel\":1,\"AnimationsEnabled\":null", "\"AnimationLevel\":3,\"animationLevel\":1"
        })
            {
                var scenario = $"BOM={bom}, {fields}";
                var json = "{\"SchemaVersion\":" + AppSettings.CurrentSchemaVersion + ",\"Ui\":{" + fields + "}}";
                File.WriteAllText(invalid, json, new System.Text.UTF8Encoding(bom));
                var original = Snapshot(invalid);
                fixture.Set(vm, "NoticeOpen", false);
                Run("恢复配置");
                Assert.True(fixture.Get<bool>(vm, "NoticeOpen"), scenario);
                Assert.Equal("Warning", fixture.Get<object>(vm, "NoticeSeverity").ToString(), scenario);
                Assert.Equal("这个文件不是有效的配置备份", fixture.Get<string>(vm, "NoticeTitle"), scenario);
                Assert.Equal(0, prompts.Count, scenario);
                AssertFile(invalid, original, scenario);
                Unchanged(scenario);
            }
        selected = export;
        Run("恢复配置");
        Run("恢复默认设置");
        Assert.True(prompts.SequenceEqual(["恢复配置", "恢复默认设置"]));
        Unchanged("取消恢复和重置");

        void Run(string label) => fixture.Command(rows.Single(row => fixture.Get<string>(row, "Label") == label), "RunCommand").Execute(null);
        void Unchanged(string scenario)
        {
            Assert.Equal(0, saveAttempts, scenario);
            Assert.Equal(0L, store.PendingVersion, scenario);
            Assert.True(ReferenceEquals(ui, service.Settings.Ui), scenario);
            Assert.Equal(UiAnimationLevel.Off, ui.AnimationLevel, scenario);
            Assert.True(ui.GpuAnimationsEnabled, scenario);
            Assert.False(service.HasUnsavedChanges, scenario);
            AssertFile(paths.SettingsFile, main, scenario);
            AssertFile(paths.SettingsBackupFile, recovery, scenario);
        }
        static (byte[] Bytes, DateTime Written) Snapshot(string path)
        {
            // 固定到过去，原样写回也能被发现，不依赖文件系统能否区分两次连续写入的时间。
            File.SetLastWriteTimeUtc(path, new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            return (File.ReadAllBytes(path), File.GetLastWriteTimeUtc(path));
        }
        static void AssertFile(string path, (byte[] Bytes, DateTime Written) before, string scenario)
        {
            var message = $"{scenario} {Path.GetFileName(path)}";
            Assert.True(before.Bytes.SequenceEqual(File.ReadAllBytes(path)), message);
            Assert.Equal(before.Written, File.GetLastWriteTimeUtc(path), message);
        }
    }

    private static void CachedSaveTransition(ShellFixture fixture, bool nextSaveSucceeds)
    {
        var settings = new FakeSettings { NextSaveSucceeds = !nextSaveSucceeds };
        settings.TrySave();
        var vm = fixture.NewViewModel();
        fixture.Attach(vm, settings, fixture.NewLauncher());
        // 与原 ReloadAsync 的初次保存 flag 一致；不整页 Reload，避免字体、音频设备和预览触及 native。
        fixture.Set(vm, "HasUnsavedChanges", settings.Unsaved);
        fixture.Set(vm, "IsReady", true);
        fixture.Set(vm, "SelectedCategory", "关于");

        // 真行的构造阶段能持有未提交草稿；真实 TextBox 的半输入/焦点仍需后续 UI 验证。
        var commits = 0;
        var saves = 0;
        const string draft = "  \"C:\\输入还没打完";
        var text = fixture.NewRow("SettingTextRow", "草稿", null, "路径", draft,
            (Func<string, string>)(value => { commits++; return value; }), (Action)(() => saves++), (Action?)null);
        var number = fixture.NewRow("SettingNumberRow", "未完成数字", null, 0d, 100d, 17d,
            (Action<double>)(_ => commits++), (Func<double>)(() => 17d), (Action)(() => saves++), null);
        fixture.Set(number, "Value", double.NaN);
        var section = fixture.NewSection(text, number);
        fixture.List(vm, "Sections").Add(section);
        fixture.Set(section, "IsVisible", true);

        var sections = fixture.List(vm, "Sections");
        var categories = fixture.List(vm, "Categories");
        var groups = fixture.Get<object>(vm, "CategoryGroups");
        var selected = fixture.Get<object>(vm, "SelectedEntry");
        var rows = fixture.List(section, "Rows");
        var categoryItems = categories.Cast<object>().ToArray();
        var notifications = new List<string>();
        var collectionChanges = 0;
        var retryChanges = 0;
        ((INotifyPropertyChanged)vm).PropertyChanged += (_, args) => notifications.Add(args.PropertyName ?? "");
        foreach (var collection in new[] { sections, categories, rows })
            ((INotifyCollectionChanged)collection).CollectionChanged += (_, _) => collectionChanges++;
        var retry = fixture.Command(vm, "RetrySaveCommand");
        retry.CanExecuteChanged += (_, _) => retryChanges++;

        settings.NextSaveSucceeds = nextSaveSucceeds;
        settings.Settings.Mpv.ScreenshotDirectory = "外部更新，不重灌草稿";
        settings.TrySave(); // 共享服务在别的页面保存：这里只是假服务，不读写配置。
        var reads = settings.FlagReads;
        fixture.ReenterCached(vm);

        Assert.Equal(!nextSaveSucceeds, fixture.Get<bool>(vm, "HasUnsavedChanges"));
        Assert.Equal(!nextSaveSucceeds, retry.CanExecute(null));
        Assert.Equal(nextSaveSucceeds ? "Collapsed" : "Visible", fixture.Get<object>(vm, "UnsavedVisibility").ToString());
        Assert.Equal(reads + 1, settings.FlagReads, "重入只读取共享保存 flag 一次");
        Assert.Equal(1, retryChanges, "生成命令通知必须随 flag 翻转");
        Assert.Equal(1, notifications.Count(name => name == "HasUnsavedChanges"));
        Assert.Equal(1, notifications.Count(name => name == "UnsavedVisibility"));
        fixture.Invoke(vm, SaveStateMethod);
        fixture.Invoke(vm, SaveStateMethod);
        Assert.Equal(1, retryChanges, "重复同步不制造伪变更");
        Assert.Equal(2, settings.TrySaveCalls, "初始/外部保存之外，重入不能多 Save");
        Assert.Equal(0, commits);
        Assert.Equal(0, saves);
        Assert.Equal(0, collectionChanges, "轻量同步不清空或重建集合");
        Assert.True(ReferenceEquals(sections, fixture.List(vm, "Sections")));
        Assert.True(ReferenceEquals(categories, fixture.List(vm, "Categories")));
        Assert.True(ReferenceEquals(groups, fixture.Get<object>(vm, "CategoryGroups")));
        Assert.True(ReferenceEquals(selected, fixture.Get<object>(vm, "SelectedEntry")));
        Assert.True(categories.Cast<object>().SequenceEqual(categoryItems, ReferenceEqualityComparer.Instance));
        Assert.True(ReferenceEquals(section, sections[0]));
        Assert.True(ReferenceEquals(rows, fixture.List(section, "Rows")));
        Assert.True(ReferenceEquals(text, rows[0]));
        Assert.True(ReferenceEquals(number, rows[1]));
        Assert.Equal(draft, fixture.Get<string>(text, "Text"));
        Assert.True(double.IsNaN(fixture.Get<double>(number, "Value")), "未完成数字不能被共享设置重灌");
        Assert.Equal("关于", fixture.Get<string>(vm, "SelectedCategory"));
        Assert.True(fixture.Get<bool>(vm, "IsReady"));
        Assert.True(fixture.Get<bool>(section, "IsVisible"));
        Assert.False(fixture.Get<bool>(vm, "NoticeOpen"));
    }

    private static async Task DirectoryCommandAsync(ShellFixture fixture, string label, Exception? error, bool changeScreenshot = false)
    {
        var settings = new FakeSettings();
        var launcher = fixture.NewLauncher(error);
        var vm = fixture.NewViewModel();
        fixture.Attach(vm, settings, launcher);
        // 关于 2026-10-27 拆成四张卡，2026-11-16 新增第五张「启动」；建卡入口返回一份列表，目录行都在
        // 「文件与缓存」那张里。
        var aboutCards = ((IEnumerable)fixture.Invoke(vm, "AboutSections")!).Cast<object>().ToArray();
        var row = aboutCards.SelectMany(card => fixture.List(card, "Rows").Cast<object>())
            .Single(row => fixture.Get<string>(row, "Label") == label);
        var expected = fixture.DirectoryFor(label, settings);
        if (changeScreenshot)
        {
            settings.Settings.Mpv.ScreenshotDirectory = $"  \"{fixture.Paths.Root}\\新截图\"  ";
            expected = fixture.DirectoryFor(label, settings);
            Assert.False(expected == fixture.Get<string>(row, "Value"), "点击前先改共享偏好");
        }
        var reported = ObserveError(fixture, vm);
        Assert.True(fixture.Command(row, "RunCommand").CanExecute(null));
        fixture.Command(row, "RunCommand").Execute(null); // 修前这里同步外溢，修后真实 AboutCard 接线进入 Task。
        await (error is null ? launcher.Called.Task : reported.Task).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(1, launcher.Opened.Count);
        Assert.Equal(expected, launcher.Opened.Single());
        Assert.Equal(0, settings.TrySaveCalls);
        if (error is null) Assert.False(fixture.Get<bool>(vm, "NoticeOpen"));
        else AssertError(fixture, vm, error);
    }

    private static async Task DirectoryTaskAsync(ShellFixture fixture, Exception? error)
    {
        var settings = new FakeSettings();
        var launcher = fixture.NewLauncher(error);
        var vm = fixture.NewViewModel();
        fixture.Attach(vm, settings, launcher);
        var task = (Task)fixture.Invoke(vm, OpenDirectoryMethod, fixture.Paths.LogDirectory)!;
        await task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(task.IsCompletedSuccessfully, "异常由任务入口报告，不转成故障任务或 async void 外溢");
        Assert.Equal(1, launcher.Opened.Count);
        Assert.Equal(fixture.Paths.LogDirectory, launcher.Opened.Single());
        Assert.Equal(0, settings.TrySaveCalls);
        if (error is null) Assert.False(fixture.Get<bool>(vm, "NoticeOpen"));
        else AssertError(fixture, vm, error);
    }

    private static TaskCompletionSource ObserveError(ShellFixture fixture, object vm)
    {
        var reported = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ((INotifyPropertyChanged)vm).PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == "NoticeOpen" && fixture.Get<bool>(vm, "NoticeOpen")) reported.TrySetResult();
        };
        return reported;
    }

    private static void AssertError(ShellFixture fixture, object vm, Exception error)
    {
        Assert.True(fixture.Get<bool>(vm, "NoticeOpen"));
        Assert.Equal("Visible", fixture.Get<object>(vm, "NoticeVisibility").ToString());
        Assert.Equal("Error", fixture.Get<object>(vm, "NoticeSeverity").ToString());
        Assert.Equal("打开目录失败", fixture.Get<string>(vm, "NoticeTitle"));
        Assert.Equal(Failure.Describe(error), fixture.Get<string>(vm, "NoticeMessage"));
    }

    private static Exception LauncherError(string kind) => kind switch
    {
        "权限" => new UnauthorizedAccessException("假目录无权限"),
        "IO" => new IOException("假目录磁盘不可用"),
        _ => new Win32Exception(1155, "假目录启动失败")
    };

    internal sealed class FakeSettings : ISettingsService
    {
        public AppSettings Settings { get; } = new();
        public bool NextSaveSucceeds { get; set; } = true;
        public bool Unsaved { get; private set; }
        public int TrySaveCalls { get; private set; }
        public int FlagReads { get; private set; }
        public event EventHandler? SaveStateChanged { add { } remove { } }
        public bool HasUnsavedChanges { get { FlagReads++; return Unsaved; } }
        public bool TrySave() { TrySaveCalls++; Unsaved = !NextSaveSucceeds; return NextSaveSucceeds; }
        public void Save() => throw new InvalidOperationException("回归仅允许显式假 TrySave");
        public ServerProfile ResolveServer(string url) => throw new InvalidOperationException("禁止真实账号路径");
        public AccountProfile ResolveAccount(ServerProfile server, string username) => throw new InvalidOperationException("禁止真实账号路径");
        public void ExportPreferences(string path) => throw new InvalidOperationException("禁止配置 IO");
        public Func<string, AppSettings> ReadPreferences { get; init; } = _ => throw new InvalidOperationException("禁止配置 IO");
        public AppSettings ReadBackup(string path) => ReadPreferences(path);
    }

    private sealed class RetrySecretProtector : ISecretProtector
    {
        public bool Fail { get; set; }
        public bool Empty { get; set; }
        public string Protect(string plaintext) => Fail
            ? Empty ? "" : throw new InvalidOperationException(plaintext)
            : "protected:" + plaintext;
        public string Unprotect(string protectedText) => protectedText["protected:".Length..];
    }

    internal sealed class ShellFixture
    {
        private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private readonly Assembly _shell;
        private readonly Type _viewModel;
        public string ViewModelSource { get; }
        public string AboutSource { get; }
        public string[] CachedCalls { get; }
        public Infrastructure.AppPaths Paths { get; }
        /// <summary>当前工作树根：源码级接线检查按它找别的分部文件。</summary>
        public string Root { get; }

        public ShellFixture(string shellAssemblyPath, string sourceRoot)
        {
            var root = Path.GetFullPath(sourceRoot);
            Root = root;
            var shellPath = Path.GetFullPath(shellAssemblyPath);
            var releaseRoot = Path.Combine(root, "src", "Momoka.Shell", "bin", "x64", "Release") + Path.DirectorySeparatorChar;
            if (!File.Exists(Path.Combine(root, "Momoka.sln"))
                || !shellPath.StartsWith(releaseRoot, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetFileName(shellPath), "Momoka.dll", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Shell 程序集必须来自指定工作树的当前 x64 Release 输出");
            var directory = Path.GetDirectoryName(shellPath)!;
            AssemblyLoadContext.Default.Resolving += (context, name) =>
            {
                var candidate = Path.Combine(directory, name.Name + ".dll");
                return File.Exists(candidate) ? context.LoadFromAssemblyPath(candidate) : null;
            };
            _shell = AssemblyLoadContext.Default.LoadFromAssemblyPath(shellPath);
            _viewModel = _shell.GetType("Momoka.Shell.ViewModels.SettingsViewModel", throwOnError: true)!;
            ViewModelSource = TestHarness.ViewModelSource(root, "SettingsViewModel.cs");
            // 2026-10-27 起关于卡拆成四张，2026-11-16 又新增「启动」卡（开机自启从界面卡搬来），
            // 2026-11-18 新增「网络」卡（代理服务器）；建卡入口叫 AboutSections()；取的是这一整段。
            var aboutStart = ViewModelSource.IndexOf("private IReadOnlyList<SettingSection> AboutSections()", StringComparison.Ordinal);
            var aboutEnd = ViewModelSource.IndexOf("private async Task MeasureImageCacheAsync()", aboutStart, StringComparison.Ordinal);
            // 拆分后「启动」卡留在主文件，关于卡在 Cards.About partial：两段拼起来仍是原「关于」整段。
            var startupStart = ViewModelSource.IndexOf("private IReadOnlyList<SettingSection> StartupSections()", StringComparison.Ordinal);
            var startupEnd = ViewModelSource.IndexOf("private async Task ReapplyAndReloadAsync(string notice)", startupStart, StringComparison.Ordinal);
            AboutSource = ViewModelSource[aboutStart..aboutEnd] + "\n" + ViewModelSource[startupStart..startupEnd];
            var page = File.ReadAllText(Path.Combine(root, "src", "Momoka.Shell", "Views", "SettingsPage.xaml.cs"));
            var cached = Regex.Match(page, @"if\s*\(built\)\s*(?:\{(?<body>[\s\S]*?)^\s*\}|(?<body>[^\r\n]+))", RegexOptions.Multiline);
            Assert.True(cached.Success, "必须找到真实页面的 cached built 分支");
            var body = Regex.Replace(cached.Groups["body"].Value, @"/\*.*?\*/|//[^\r\n]*", "", RegexOptions.Singleline);
            CachedCalls = Regex.Matches(body, @"ViewModel\.(\w+)\(\)").Select(match => match.Groups[1].Value).ToArray();
            // 故意使用非法目录片段：修前截图入口的遗留 CreateDirectory 也不能在红测时写盘。
            Paths = new Infrastructure.AppPaths(Path.Combine(root, "work", "settings-page-state", "假目录|禁止真实IO"));
        }

        public object NewViewModel() => Activator.CreateInstance(_viewModel)!;
        /// <summary>只注入假设置读取边界，不 Attach、不取媒体库、不建立会话或图片服务。</summary>
        public object NewHomeViewModel(ISettingsService settings)
        {
            var type = _shell.GetType("Momoka.Shell.ViewModels.HomeViewModel", throwOnError: true)!;
            var home = Activator.CreateInstance(type)!;
            type.GetField("_settings", Members)!.SetValue(home, settings);
            return home;
        }
        public void ApplyShellPreferences(UiSettings ui) => _shell.GetType("Momoka.Shell.ShellPrefs", throwOnError: true)!
            .GetMethod("Apply")!.Invoke(null, [ui]);

        public IDisposable SubscribeShellPreference(string name, Action<UiSettings> handler)
        {
            var preference = _shell.GetType("Momoka.Shell.ShellPrefs", throwOnError: true)!.GetEvent(name)!;
            preference.AddEventHandler(null, handler);
            return new PreferenceSubscription(preference, handler);
        }

        private sealed class PreferenceSubscription(EventInfo preference, Action<UiSettings> handler) : IDisposable
        {
            public void Dispose() => preference.RemoveEventHandler(null, handler);
        }
        public MethodInfo Method(string name) => _viewModel.GetMethod(name, Members)
            ?? throw new AssertionException($"真实 SettingsViewModel 缺少入口 {name}");
        public object? Invoke(object target, string name, params object?[] args)
        {
            var method = target.GetType().GetMethod(name, Members)
                ?? throw new AssertionException($"真实 {target.GetType().Name} 缺少入口 {name}");
            return method.Invoke(target, args);
        }
        public T Get<T>(object target, string name) => (T)target.GetType().GetProperty(name, Members)!.GetValue(target)!;
        public void Set(object target, string name, object value) => target.GetType().GetProperty(name, Members)!.SetValue(target, value);
        public IList List(object target, string name) => Get<IList>(target, name);
        public ICommand Command(object target, string name) => Get<ICommand>(target, name);

        public SettingsPageStateLauncherProxy NewLauncher(Exception? error = null)
        {
            var contract = _shell.GetType("Momoka.Shell.Platform.ISystemLauncher", throwOnError: true)!;
            var launcher = (SettingsPageStateLauncherProxy)DispatchProxy.Create(contract, typeof(SettingsPageStateLauncherProxy));
            launcher.Error = error;
            return launcher;
        }

        public void Attach(object vm, ISettingsService settings, object launcher, ShaderStaging? shaders = null,
            MoviePilot.MoviePilotService? moviePilot = null)
        {
            var args = Method("Attach").GetParameters().Select(parameter => parameter.Name switch
            {
                "settings" => (object)settings,
                "paths" => Paths,
                "launcher" => launcher,
                "shaders" => shaders,
                "moviePilot" => moviePilot,
                _ => null
            }).ToArray();
            // 调用真实 Attach；其余依赖留空，测试不调用字体/native/网络/播放或整页 Reload。
            Invoke(vm, "Attach", args);
        }

        internal static void AddRegisteredSections(object vm, Predicate<string> include)
        {
            var field = vm.GetType().GetField("CardCategories", BindingFlags.Static | BindingFlags.NonPublic);
            if (field?.GetValue(null) is not IEnumerable categories)
                throw new AssertionException("真实 SettingsViewModel 缺少分类表");
            foreach (ITuple category in categories)
                if (include((string)category[0]!)) ((Delegate)category[1]!).DynamicInvoke(vm);
        }

        public object NewRow(string type, params object?[] args) =>
            Activator.CreateInstance(_shell.GetType("Momoka.Shell.ViewModels." + type, throwOnError: true)!, Members,
                binder: null, args, culture: null)!;

        /// <summary>页级静态状态（如 <c>SettingRow.NotesHidden</c>）：只在测试里拨，拨完由调用方放回。</summary>
        public void SetStatic(string type, string name, object value) =>
            _shell.GetType("Momoka.Shell.ViewModels." + type, throwOnError: true)!
                .GetProperty(name, Members | BindingFlags.Static)!.SetValue(null, value);

        public T GetStatic<T>(string type, string name) =>
            (T)_shell.GetType("Momoka.Shell.ViewModels." + type, throwOnError: true)!
                .GetProperty(name, Members | BindingFlags.Static)!.GetValue(null)!;

        public object? InvokeStatic(string type, string name, params object?[] args) =>
            _shell.GetType("Momoka.Shell.ViewModels." + type, throwOnError: true)!
                .GetMethod(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!
                .Invoke(null, args);

        public void WithUiLanguage(string language, Action verify)
        {
            var property = _shell.GetType("Momoka.Shell.Localization.UiText", throwOnError: true)!
                .GetProperty("Language", BindingFlags.Static | BindingFlags.Public)!;
            var original = (string)property.GetValue(null)!;
            try
            {
                property.SetValue(null, language);
                verify();
            }
            finally { property.SetValue(null, original); }
        }

        public string TranslateUiText(string source) =>
            (string)_shell.GetType("Momoka.Shell.Localization.UiText", throwOnError: true)!
                .GetMethod("Translate", BindingFlags.Static | BindingFlags.Public)!
                .Invoke(null, [source])!;

        public object NewSection(params object[] rows) => NewSection("关于", "草稿卡", "隔离测试", rows);

        public object NewSection(string category, string title, string description, params object[] rows)
        {
            var rowType = _shell.GetType("Momoka.Shell.ViewModels.SettingRow", throwOnError: true)!;
            var array = Array.CreateInstance(rowType, rows.Length);
            for (var index = 0; index < rows.Length; index++) array.SetValue(rows[index], index);
            return NewRow("SettingSection", category, title, description, array);
        }

        public void ReenterCached(object vm)
        {
            foreach (var name in CachedCalls)
            {
                Assert.True(name is SaveStateMethod or "RefreshAudioDevicesAsync" or "RefreshWindowsHdrAsync", "不执行其他页面操作");
                if (Invoke(vm, name) is Task task) task.GetAwaiter().GetResult();
            }
        }

        public string DirectoryFor(string label, FakeSettings settings) => label switch
        {
            "设置文件" => Paths.Root,
            "日志目录" => Paths.LogDirectory,
            "缓存目录" => Path.GetDirectoryName(Paths.ImageCacheDirectory) ?? Paths.Root,
            _ => Infrastructure.AppPaths.ResolveScreenshotDirectory(settings.Settings.Mpv.ScreenshotDirectory, Paths.ScreenshotDirectory)!
        };
    }
}

/// <summary>只记录或抛出假异常，不打开 Explorer、不打开浏览器、不建目录、不调用真实平台 API。</summary>
public class SettingsPageStateLauncherProxy : DispatchProxy
{
    public Exception? Error { get; set; }
    public ConcurrentQueue<string> Opened { get; } = new();
    public ConcurrentQueue<string> OpenedUrls { get; } = new();
    public TaskCompletionSource Called { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        if (method?.Name == "OpenUrl")
        {
            OpenedUrls.Enqueue((string)args![0]!);
            Called.TrySetResult();
            if (Error is { } urlError) throw urlError;
            return null;
        }
        if (method?.Name != "OpenFolder") throw new InvalidOperationException("仅授权假目录与 URL launcher");
        Opened.Enqueue((string)args![0]!);
        Called.TrySetResult();
        if (Error is { } error) throw error;
        return null;
    }
}
