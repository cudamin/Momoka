using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.MoviePilot;
using Momoka.Mpv;
using Momoka.Playback;
using Momoka.Services;
using Momoka.Shell.Platform;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Momoka.Theming;
using Momoka.Shell.Presentation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task SettingsDirectoryRecoveryAsync()
    {
        // 在真正的 UI 线程构建组合根。目录被同名普通文件占用时，设置和图片服务仍应可用。
        var blocked = new AppPaths(Path.Combine(_options.Paths.Root, "settings-optional-directories"));
        Directory.CreateDirectory(Path.Combine(blocked.Root, "cache"));
        var occupied = new[] { blocked.LogDirectory, blocked.ShaderCacheDirectory, blocked.ImageCacheDirectory, blocked.ScreenshotDirectory };
        foreach (var path in occupied) File.WriteAllText(path, "occupied");
        using (var services = Composition.ShellServices.Build(blocked))
        {
            _ = services.GetRequiredService<EmbyImageStore>();
            Require(services.GetRequiredService<ISettingsService>().TrySave() && File.Exists(blocked.SettingsFile)
                && occupied.All(path => File.ReadAllText(path) == "occupied"), "可选目录故障导致设置保存失败或原件被覆盖");
        }

        var store = new SettingsStore(blocked, PassthroughSecretProtector.Instance);
        AppSettings fallback;
        var original = File.ReadAllBytes(blocked.SettingsFile);
        using (File.Open(blocked.SettingsFile, FileMode.Open, FileAccess.Read, FileShare.None)) fallback = store.Load();
        var shell = new ShellPage();
        _root.Children.Add(shell);
        try
        {
            await LayoutAsync(shell);
            App.NotifySettingsRecovery(shell, store);
            var toast = Get<InfoBar>(shell, "Toast");
            await UntilAsync(() => shell.NoticeShown && toast.ActualHeight > 0);
            Require(toast.Severity == InfoBarSeverity.Warning && toast.Message.Contains("本次暂停保存", StringComparison.Ordinal),
                "读取受阻没有提示暂停保存");
            await Task.Delay(300);
            await SaveProbeScreenAsync("settings-read-blocked-screen.png");
        }
        finally
        {
            shell.DismissNotice();
            _root.Children.Remove(shell);
        }

        using var fixture = CreateFixture();
        using var moviePilot = new MoviePilotClient(new RejectNetwork());
        using var service = new SettingsService(store, fallback);
        var page = new SettingsPage();
        AttachObservedSettings(page.ViewModel, fixture, moviePilot, blocked, service, null);
        using (MountProbePage(page, restoreWindow: true))
        {
            BeginSettingsFixtureVisit(page);
            await page.ViewModel.ReloadAsync();
            page.SelectedCategory = "字幕";
            await LayoutAtClientSizeAsync(page, 1100, 800);
            await WaitForSettingsSettledAsync(page);
            var slider = Descendants(page).OfType<Slider>().Single(item => AutomationProperties.GetName(item) == "字幕字号");
            slider.Value = slider.Value == slider.Minimum ? slider.Maximum : slider.Minimum;
            var notice = Get<InfoBar>(page, "UnsavedSettingsNotice");
            var retry = Get<Button>(page, "RetrySaveSettingsButton");
            await UntilAsync(() => notice.IsOpen && notice.ActualHeight > 0 && retry.Visibility == Visibility.Collapsed);
            Require(notice.Message.Contains("重启", StringComparison.Ordinal) && !page.ViewModel.RetrySaveCommand.CanExecute(null)
                && fallback.Playback.SubtitleFontSize == (int)slider.Value && original.SequenceEqual(File.ReadAllBytes(blocked.SettingsFile)),
                "启动回退后编辑没有保持原件、提示重启并撤下重试");
            await SaveProbeScreenAsync("settings-save-paused-screen.png");
        }
    }

    /// <summary>
    /// 这些夹具直接挂 SettingsPage，并刻意不走会解析播放服务、监听真实导航属主的 OnNavigatedTo。
    /// Attach/Reload 只准备 VM，不会开启页面活动期；这里补齐真实导航的活动期与动效偏好接线。
    /// 隐藏后仍 Loaded 的缓存页重入也走同一入口，不能靠再次 Loaded 或整页 Reload 恢复通知。
    /// </summary>
    private static void BeginSettingsFixtureVisit(SettingsPage page)
    {
        Field(page, "_activityToken", Get<LoadGeneration>(page, "_activity").Begin());
        page.ViewModel.Activate();
        var applyPreference = typeof(SettingsPage)
            .GetMethod("ApplySettingsMotionPreference", BindingFlags.Instance | BindingFlags.NonPublic)!
            .CreateDelegate<Action>(page);
        HomeMotion.LevelChanged -= applyPreference;
        HomeMotion.LevelChanged += applyPreference;
        applyPreference();
    }

    private async Task SettingsEntranceAsync()
    {
        using var fixture = CreateFixture();
        using var moviePilot = new MoviePilotClient(new RejectNetwork());
        var paths = CreateProbePaths("settings-motion");
        var evidence = new List<string> { $"系统动画：{HomeMotion.AnimationsEnabled}" };
        var page = await LoadProbeSettingsAsync(fixture, moviePilot, paths);
        var sections = page.ViewModel.Sections.ToArray();
        _root.Children.Add(page);
        try
        {
            BeginSettingsFixtureVisit(page);
            await LayoutAsync(page);
            await UntilAsync(() => page.IsLoaded); // 有布局尺寸不等于 Loaded/页面事件接线已经完成。
            await SettingsAnimationToggleAsync(page, fixture);
            foreach (var width in new[] { 1100, 760 })
            {
                BeginSettingsFixtureVisit(page);
                await LayoutAtWindowSizeAsync(page, width, 900);
                var content = Get<Grid>(page, "SettingsContent");
                var began = false;
                var startReading = "未观察到动画开始";
                // 布局可能占满 UI 线程直到动画结束。紧盯父层亮度恢复的那一刻，
                // 不把定时器恢复得晚误判成没有动画；原来的淡入、位移断言保持不变。
                var watch = content.RegisterPropertyChangedCallback(UIElement.OpacityProperty, (_, _) =>
                {
                    if (content.Opacity != 1) return;
                    var starting = Get<List<FrameworkElement>>(page, "_enteringSections");
                    if (starting.Count == 0) return;
                    began |= starting.Any(section => section.Opacity < 1 && section.RenderTransform is TranslateTransform { Y: > 0 });
                    startReading = $"开始时分组 {starting.Count}，透明度 "
                        + string.Join(", ", starting.Select(section => section.Opacity.ToString("0.000")));
                });
                try
                {
                    page.SelectedCategory = "关于";
                    page.SelectedCategory = "字幕";
                    page.SelectedCategory = "视频输出";
                    await UntilAsync(() => content.Opacity == 1);
                }
                finally { content.UnregisterPropertyChangedCallback(UIElement.OpacityProperty, watch); }
                var entering = Get<List<FrameworkElement>>(page, "_enteringSections").ToArray();
                evidence.Add($"宽度 {width}：{startReading}；采样时分组 {entering.Length}");
                if (HomeMotion.AnimationsEnabled)
                {
                    Require(entering.Length > 0 && began, "设置分组没有实际淡入和上浮：" + startReading);
                    Require(entering.All(section => section.RenderTransform is TranslateTransform), "入场没有使用模板根位移");
                    Require(SettingsPage.PageTransitionDurationMs <= 200 && SettingsPage.PageTransitionDistance <= 12,
                        "分类切换动画不是短促、短距离的页面刷新");
                    Require(Get<Grid>(page, "SettingsLayout").Opacity == 1
                        && Get<Grid>(page, "SettingsContent").RenderTransform is not TranslateTransform,
                        "父层仍有叠加动画");
                }
                evidence.Add($"宽度 {width}：入场分组 {entering.Length}，透明度 "
                    + string.Join(", ", entering.Select(section => section.Opacity.ToString("0.000"))));
                await WaitForSettingsSettledAsync(page);
                AssertSettingsSettled(page);
                Require(page.SelectedCategory == "视频输出" && page.ViewModel.Sections.SequenceEqual(sections),
                    "快速切换回到了旧分类或重建了设置行");
                await SaveReturnFrameAsync(page, $"settings-motion-{width}.png");

                // 长页滚到底后切短页，不能留下空内容；只检查视口真正画到的分组。
                var scroll = Descendants(page).OfType<ScrollViewer>().Single(view => view.Name == "SettingsScroll");
                scroll.ChangeView(0, scroll.ScrollableHeight, null, disableAnimation: true);
                await Task.Delay(100);
                page.SelectedCategory = "关于";
                await WaitForSettingsSettledAsync(page);
                AssertSettingsSettled(page);
                // ScrollView 在合成提交后才按新 extent 钳制偏移；分组动画结束不代表滚动操作已结束。
                await UntilAsync(() => scroll.VerticalOffset < 1);
                var visible = Descendants(page).OfType<FrameworkElement>()
                    .Where(element => element.Name == "SettingsSection" && element.Visibility == Visibility.Visible).ToArray();
                // 关于 2026-10-27 拆成四张卡、2026-11-16 再加「启动」一张：这一页该把当前可见的卡都画出来，不能只认一张。
                var aboutCards = page.ViewModel.Sections.Count(section => section.IsVisible);
                Require(visible.Length == aboutCards && visible.All(element => element.ActualHeight > 0),
                    $"长页切短页没有实现目标分组：可见 {visible.Length} / 应有 {aboutCards}");
                Require(scroll.VerticalOffset < 1, "切换分类没有回到页面顶部");

                // 「设置 → 关于」新增的两行（「启动时自动检查新版本」那一格与那颗手动「检查新版本」按钮，
                // 2026-10-14）拍下来：这一页是另一扇窗口，而设置窗口的原生 Title 是空的，tools/shot.ps1 够不着它
                // （见 docs/开发与验证.md），所以宽窄两张只能由探针自己拍。摆在切到「关于」之后、回「播放器」之前。
                scroll.ChangeView(0, 0, null, disableAnimation: true);
                await LayoutAsync(page);
                await SaveProbeScreenAsync($"settings-about-{width}-screen.png");

                // 图片缓存 2026-10-20 从「界面」卡与服务器页搬进关于：上限行在这里，读数不在「界面」，而且已经数完。
                var aboutRows = page.ViewModel.Sections.Where(section => section.Category == "关于")
                    .SelectMany(section => section.Rows).ToArray();
                var interfaceRows = page.ViewModel.Sections.Where(section => section.Category == "界面")
                    .SelectMany(section => section.Rows).ToArray();
                Require(aboutRows.Any(row => row.Label == "图片缓存上限（MB）") && aboutRows.Any(row => row.Label == "图片缓存"),
                    "关于卡没有图片缓存的上限与读数行");
                Require(interfaceRows.All(row => row.Label != "图片缓存上限（MB）"),
                    "界面卡仍然留着图片缓存上限行");
                Require(!page.ViewModel.ImageCacheSummary.Contains("正在", StringComparison.Ordinal),
                    $"图片缓存读数没有数完：{page.ViewModel.ImageCacheSummary}");
                scroll.ChangeView(0, scroll.ScrollableHeight, null, disableAnimation: true);
                await LayoutAsync(page);
                await Task.Delay(100);
                await SaveProbeScreenAsync($"settings-about-cache-{width}-screen.png");
                if (width == 1100)
                {
                    Button ActionButton(string label)
                    {
                        var row = aboutRows.OfType<SettingFactRow>().Single(item => item.Label == label);
                        return Descendants(page).OfType<Button>().Single(item => item.Command == row.RunCommand);
                    }
                    var file = Path.Combine(paths.Root, "restore.json");
                    page.ViewModel.UseFilePickers(_ => Task.FromException<string?>(new IOException("picker-fixture")),
                        () => Task.FromResult<string?>(file));
                    Invoke(ActionButton("备份配置文件"));
                    await UntilAsync(() => page.ViewModel.NoticeOpen && page.ViewModel.NoticeTitle == "备份配置文件失败");
                    Require(page.ViewModel.NoticeSeverity == InfoBarSeverity.Error
                        && page.ViewModel.NoticeMessage == "无法写入所选文件，请检查目标位置后重试。", "备份失败提示不正确");
                    await LayoutAsync(page);
                    await Task.Delay(250);
                    await SaveProbeScreenAsync("settings-backup-error-screen.png");
                    page.ViewModel.DismissNotice();

                    File.WriteAllText(file, """{"SchemaVersion":28,"Other":true}""");
                    Invoke(ActionButton("恢复配置"));
                    await UntilAsync(() => page.ViewModel.NoticeOpen && page.ViewModel.NoticeTitle == "这个文件不是有效的配置备份");
                    await Task.Delay(300);
                    await SaveProbeScreenAsync("settings-restore-invalid-screen.png");
                    page.ViewModel.DismissNotice();

                    File.WriteAllText(file, """{"SchemaVersion":28,"Playback":{"SeekForwardSeconds":43}}""");
                    ContentDialog? Open() => VisualTreeHelper.GetOpenPopupsForXamlRoot(page.XamlRoot)
                        .SelectMany(popup => Descendants(popup.Child)).OfType<ContentDialog>()
                        .SingleOrDefault(dialog => dialog.Title is "恢复配置");
                    Invoke(ActionButton("恢复配置"));
                    await UntilAsync(() => Open() is { IsLoaded: true });
                    var dialog = Open()!;
                    try
                    {
                        Require(dialog.Content is string message && message.Contains("缺少的偏好将使用默认值", StringComparison.Ordinal)
                            && dialog.DefaultButton == ContentDialogButton.Close, "恢复确认未说明缺项处理或默认按钮不安全");
                        await Task.Delay(350);
                        await SaveProbeScreenAsync("settings-restore-confirm-screen.png", PopupContaining(dialog));
                        Invoke((Button)DialogDismiss.TemplatePart(dialog, "CloseButton")!);
                        await UntilAsync(() => Open() is null && !Get<bool>(page.ViewModel, "_restoring"));
                    }
                    finally { if (ReferenceEquals(dialog, Open())) dialog.Hide(); }
                }
                scroll.ChangeView(0, 0, null, disableAnimation: true);
                await LayoutAsync(page);

                // 窗口隐藏调用的释放入口，在排队或播放中都必须作废回调；之后仍能重新入场。
                page.SelectedCategory = "播放器";
                page.ReleaseHosted();
                await Task.Delay(80);
                AssertSettingsSettled(page);
                Require(Get<List<FrameworkElement>>(page, "_enteringSections").Count == 0, "隐藏后迟到回调重新播放动画");
                BeginSettingsFixtureVisit(page); // 真实 Hide 已结束活动期；重开先恢复接线，不手动复活旧访问。
                Call(page, "QueueSettingsEntrance");
                await UntilAsync(() => Get<Grid>(page, "SettingsContent").Opacity == 1);
                page.ReleaseHosted();
                AssertSettingsSettled(page);
            }

            // 真实托管 Frame 的父层不参与动画；无需构造播放服务或访问真实服务器。
            BeginSettingsFixtureVisit(page);
            Field(page, "_request", new SettingsRequest(fixture.Services));
            page.SelectedCategory = "服务器";
            await LayoutAsync(page);
            Require(page.CurrentPage is ServersPage && Get<Grid>(page, "SettingsContent").Opacity == 1
                && Get<List<FrameworkElement>>(page, "_enteringSections").Count == 0, "托管页叠加了父层动画");
            page.ReleaseHosted();
            if (page.CurrentPage is Page { Content: FrameworkElement hosted })
                Require(hosted.Opacity == 1, "隐藏后托管页仍半透明");

            BeginSettingsFixtureVisit(page);
            Field(page, "_request", null); // 后续只走本机设置卡，别把临时托管请求留到别的分类。

            // 渲染管线行住进基础输出卡之后，切管线重建的就是这一行自己住的卡 —— 祖先容器压在
            // SelectionChanged 的传播路上被换掉，从前没有这条路径（此前的重建都发生在别的卡上）。
            foreach (var width in new[] { 1100, 760 })
            {
                ResizeInspect(width, 900);
                await SettingsPipelineRowAsync(page, fixture, width);
            }

            // 播放器分类 2026-10-11 起一或两张分区卡（播放器 ＋ 随独占模式进出的自定义 mpv.conf；外置两行
            // 同日并回播放器卡、仅外部后端在场）；同日用户令把截图分区挪进播放行为，那一类三张分区卡
            // （播放行为／资源筛选／截图）。宽窄两档各留同屏帧：顶帧在第一张卡，另两张把对应分区滚进视口。
            foreach (var width in new[] { 1100, 760 })
            {
                ResizeInspect(width, 900);
                await CheckSettingsLayoutAsync(page, "播放器");
                await SaveReturnFrameAsync(page, $"settings-player-sections-{width}.png");
                await CheckSettingsLayoutAsync(page, "播放行为");
                await SaveReturnFrameAsync(page, $"settings-playback-sections-{width}.png");
                foreach (var (title, file) in new[] { ("资源筛选", $"settings-playback-resource-{width}.png"), ("截图", $"settings-playback-screenshot-{width}.png") })
                {
                    // 滚动条不在行数据里，把目标分区整个带进视口再拍。VerticalAlignmentRatio=0 让分区顶边
                    // 对到视口顶 —— 默认的最小滚动只把标题滚到视口底缘，拍到的还是上一张卡的尾巴。
                    var section = Descendants(page).OfType<FrameworkElement>()
                        .Where(element => element.Name == "SettingsSection" && element.Visibility == Visibility.Visible)
                        .First(element => Descendants(element).OfType<TextBlock>().Any(text => text.Text == title));
                    section.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0 });
                    await LayoutAsync(page);
                    AssertSettingsSettled(page);
                    await SaveReturnFrameAsync(page, file);
                }
            }
        }
        finally
        {
            RemoveProbePage(page, restoreWindow: true);
            File.WriteAllLines(Path.Combine(_options.Paths.LogDirectory, "settings-motion.txt"), evidence);
        }
    }

    /// <summary>
    /// 设置 → 主页 → 「主页媒体库位置」（用户 2026-10-12 令、2026-10-16 改名并挪进主页卡）：三档下拉，装机默认是
    /// 「随窗口高度变换」。
    /// <para>
    /// 值得一条探针，因为这一行坏掉的样子在屏上都很安静：下拉里少一项读起来像「这功能就这样」；控件没有落在
    /// 存档里那一档上（<see cref="SettingChoiceRow"/> 的候选表认不出存档里的值时会给一个「设置文件中的值」的
    /// 兜底项），用户下次打开设置看到的就不是自己选的那一档；而选一下没有写回设置，主页那一头读到的还是旧值 ——
    /// 三样都得读存档和真实控件才认得出。主页卡另留宽窄两帧截图。
    /// </para>
    /// </summary>
    private async Task SettingsHomeLibraryPlacementAsync()
    {
        const string label = "主页媒体库位置";
        using var fixture = CreateFixture();
        // 通用夹具关闭了轮播。全宽轮播才有位置选择，商店版式固定在下方。
        fixture.Settings.Ui.CarouselLayout = CarouselLayout.Full;
        using var moviePilot = new MoviePilotClient(new RejectNetwork());
        var page = await LoadProbeSettingsAsync(fixture, moviePilot, CreateProbePaths("settings-library-placement"));
        using (MountProbePage(page, restoreWindow: true))
        {
            BeginSettingsFixtureVisit(page);
            await CheckSettingsLayoutAsync(page, "主页");
            var banner = SettingsControl<ToggleSwitch>(page, "显示主页轮播大图");
            Require(!banner.IsOn && !Descendants(page).OfType<ComboBox>().Any(control => AutomationProperties.GetName(control) == label),
                "轮播关闭时仍显示位置选择");
            banner.IsOn = true;
            await CheckSettingsLayoutAsync(page);

            var row = page.ViewModel.Sections.Where(section => section.Category == "主页")
                .SelectMany(section => section.Rows)
                .OfType<SettingChoiceRow>().Single(candidate => candidate.Label == label);
            var combo = SettingsControl<ComboBox>(page, label);

            Require(row.Choices.Count == 3 && combo.Items.Count == 3,
                $"「{label}」不是三档：数据行 {row.Choices.Count} 项、控件 {combo.Items.Count} 项");
            Require(row.Choices.Select(choice => choice.Label)
                    .SequenceEqual(["随窗口高度变换", "固定在轮播图中", "固定在轮播图下方"]),
                "「主页媒体库位置」三档的名字或次序变了：" + string.Join("、", row.Choices.Select(choice => choice.Label)));

            // 装机默认那一档：存档里是 Auto，控件显示的也是它（不是那个「设置文件中的值」的兜底项）。
            Require(fixture.Settings.Ui.HomeLibraryPlacement == HomeLibraryPlacement.Auto, "主页卡的默认档不是「随窗口高度变换」");
            Require(ReferenceEquals(combo.SelectedItem, row.Selected), "控件没有落在存档里那一档上");

            // 逐档拨过去，存档跟着走 —— 主页那一头读的就是这一个字段（ShellPrefs 那一趟不在本例里验，
            // 它由主页用例真拨一次设置来覆盖）。
            foreach (var (text, value) in new[]
            {
                ("固定在轮播图中", HomeLibraryPlacement.OnCarousel),
                ("固定在轮播图下方", HomeLibraryPlacement.BelowCarousel),
                ("随窗口高度变换", HomeLibraryPlacement.Auto)
            })
            {
                combo.SelectedItem = row.Choices.Single(choice => choice.Label == text);
                await Task.Delay(80);
                Require(fixture.Settings.Ui.HomeLibraryPlacement == value, $"选「{text}」没有写回设置");
            }

            foreach (var width in new[] { 1100, 760 })
            {
                await LayoutAtWindowSizeAsync(page, width, 900);
                await WaitForSettingsSettledAsync(page);
                AssertSettingsSettled(page);
                combo.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0 });
                await LayoutAsync(page);
                await SaveProbeScreenAsync($"settings-home-placement-{width}-screen.png");
            }
        }
    }

    private async Task SettingsHomeLibraryCoverAsync()
    {
        using var fixture = CreateFixture();
        using var moviePilot = new MoviePilotClient(new RejectNetwork());
        var paths = new AppPaths(Path.Combine(_options.Paths.Root, "settings-library-cover"));
        paths.EnsureCreated();
        await fixture.SelectAsync("dynamic-cover.invalid");
        var libraries = new[] { "电影", "电视剧", "纪录片", "动画", "音乐现场" }.Select((title, index) => new EmbyItem
        {
            Id = "cinema-" + index,
            Name = title,
            Type = EmbyItemType.CollectionFolder,
            CollectionType = "movies",
            ImageTags = new() { ["Primary"] = "original" }
        }).ToArray();
        foreach (var library in libraries) fixture.Session.Capture().Bind(library);
        var ui = fixture.Settings.Ui;
        ui.ShowHomeBanner = false;
        ui.HomeLibraryPlacement = HomeLibraryPlacement.BelowCarousel;
        ui.HomeRows = HomeLayout.Save(HomeLayout.Plan(null, libraries));
        foreach (var row in ui.HomeRows)
            row.Visible = row.Key == HomeLayout.Libraries || libraries.Any(library => row.Key == HomeLayout.LibraryKey(library));
        var films = Enumerable.Range(0, 9).Select(index => new EmbyItem
        {
            Id = "reel-" + index,
            Name = "影片 " + (index + 1),
            Type = EmbyItemType.Movie,
            ImageTags = new() { ["Primary"] = "art" }
        }).ToArray();
        var artwork = new List<byte[]>();
        for (var index = 0; index < films.Length; index++) artwork.Add(await CoverPosterAsync(index));
        fixture.Transport.Reply = (request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.Contains("/Images/", StringComparison.Ordinal))
            {
                var index = Array.FindIndex(films, film => path.Contains("/" + film.Id + "/", StringComparison.Ordinal));
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                { Content = new ByteArrayContent(artwork[Math.Max(0, index)]) });
            }
            return Task.FromResult(path.EndsWith("/Items/Latest", StringComparison.Ordinal) ? Json(films) : FakeTransport.Standard(request));
        };
        var page = CreateMotionSettingsPage(fixture, moviePilot, paths);
        page.Background = (Brush)Application.Current.Resources["EgWindowBrush"];
        await page.ViewModel.ReloadAsync();
        var preference = HomeMotion.PreferenceLevel;
        var gpu = HomeMotion.GpuPreferenceEnabled;
        var frame = new Frame { IsHitTestVisible = false };
        _root.Children.Add(frame);
        _root.Children.Add(page);
        try
        {
            ResizeProbeClient(1280, 800);
            HomeMotion.ApplyPreference(true);
            Require(frame.Navigate(typeof(HomePage), new HomeRequest(fixture.Services, libraries, null)), "未能进入主页");
            var home = (HomePage)frame.Content;
            home.Background = page.Background;
            await UntilAsync(() => home.IsReady && home.ViewModel.LibraryShelf?.Cards.Count == libraries.Length);
            var card = home.ViewModel.LibraryShelf!.Cards.First();
            await UntilAsync(() => Descendants(home).OfType<PosterCard>().Any(poster => ReferenceEquals(poster.Card, card)));
            var poster = Descendants(home).OfType<PosterCard>().First(candidate => ReferenceEquals(candidate.Card, card));
            var host = Get<ContentPresenter>(poster, "LibraryCoverHost");
            BeginSettingsFixtureVisit(page);
            page.SelectedCategory = "主页";
            await LayoutAsync(page);
            await WaitForSettingsSettledAsync(page);

            var toggle = Descendants(page).OfType<ToggleSwitch>()
                .Single(control => AutomationProperties.GetName(control) == "覆盖媒体库封面");
            Require(!fixture.Settings.Ui.HomeLibraryCoverOverride && !toggle.IsOn,
                "动态预设检查开始时覆盖开关不是默认关闭");
            ((IToggleProvider)new ToggleSwitchAutomationPeer(toggle).GetPattern(PatternInterface.Toggle)).Toggle();
            await UntilAsync(() => Descendants(page).OfType<ComboBox>().Any(control => AutomationProperties.GetName(control) == "封面预设"));
            await WaitForSettingsSettledAsync(page);
            Require(fixture.Settings.Ui.HomeLibraryCoverOverride && toggle.IsOn,
                "真实设置开关没有开启主页封面覆盖");

            var choice = page.ViewModel.Sections.SelectMany(section => section.Rows)
                .OfType<SettingChoiceRow>().Single(row => row.Label == "封面预设");
            var combo = Descendants(page).OfType<ComboBox>()
                .Single(control => AutomationProperties.GetName(control) == "封面预设");
            Require(choice.Choices.Select(option => option.Label).SequenceEqual(
                    ["叠卡", "九宫格海报墙", "纯文字渐变", "动态 · 胶片流影", "动态 · 极光山海"])
                && combo.Items.Count == 5 && ReferenceEquals(combo.SelectedItem, choice.Selected),
                "设置下拉没有显示五款封面或初始选中项不一致");

            foreach (var (label, preset) in new[]
            {
                ("动态 · 胶片流影", HomeLibraryCoverPresets.FilmDrift),
                ("动态 · 极光山海", HomeLibraryCoverPresets.Aurora)
            })
            {
                combo.SelectedItem = choice.Choices.Single(option => option.Label == label);
                await WaitForSettingsSettledAsync(page);
                Require(fixture.Settings.Ui.HomeLibraryCoverPreset == preset
                    && ReferenceEquals(combo.SelectedItem, choice.Selected),
                    label + "：设置控件、ViewModel 与存档值没有同步");
                await UntilAsync(() => card.HomeLibraryCoverPreset == preset && host.Content is Viewbox
                    && (preset == HomeLibraryCoverPresets.Aurora || card.HomeLibraryCoverImages.Count == 9));
                combo.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0 });
                await LayoutAsync(page);
                await SaveReturnFrameAsync(page, "settings-home-library-cover-" + preset + ".png");
                page.Visibility = Visibility.Collapsed;
                await LayoutAsync(home);
                var cover = (Viewbox)host.Content;
                Require(Descendants(cover).OfType<TextBlock>().Any(text => text.Text == card.Title), "预设丢失库名");
                var highContrast = new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;
                var shifts = Descendants(cover).OfType<FrameworkElement>().Select(element => element.RenderTransform)
                    .OfType<TranslateTransform>().ToArray();
                var images = Descendants(cover).OfType<Image>().Select(image => image.Source).Distinct().Count();
                Require(images == (!highContrast && preset == HomeLibraryCoverPresets.FilmDrift ? 9 : 0), label + " 的海报来源数量异常");
                if (!highContrast && preset == HomeLibraryCoverPresets.FilmDrift)
                    Require(Descendants(cover).OfType<Image>().All(image =>
                        image.Source is Microsoft.UI.Xaml.Media.Imaging.BitmapImage bitmap
                        && bitmap.DecodePixelType == Microsoft.UI.Xaml.Media.Imaging.DecodePixelType.Logical
                        && Math.Abs(bitmap.DecodePixelWidth - image.ActualWidth) < 1), "胶片没有按海报显示宽度预缩小");
                Require(shifts.Length == (highContrast ? 0 : 2), label + " 的图层数量异常");
                var initial = shifts.Select(shift => shift.X).ToArray();
                await SaveReturnFrameAsync(home, "home-" + preset + "-start.png");
                if (!highContrast && HomeMotion.AnimationsEnabled)
                {
                    await UntilAsync(() => Math.Abs(shifts[0].X - initial[0]) > 2 && Math.Abs(shifts[1].X - initial[1]) > 2, attempts: 160);
                    Require((shifts[0].X - initial[0]) * (shifts[1].X - initial[1]) < 0, "两层没有反向移动");
                    await SaveReturnFrameAsync(home, "home-" + preset + "-moving.png");
                    if (Environment.GetEnvironmentVariable("MOMOKA_PROBE_COVER_FRAMES") == "1")
                    {
                        var art = Get<Grid>(poster, "ArtContent");
                        var clock = System.Diagnostics.Stopwatch.StartNew();
                        for (var i = 0; i < 72; i++)
                        {
                            await SaveReturnFrameAsync(art, $"frame-{preset}-{clock.ElapsedMilliseconds:D5}.png");
                            var delay = (i + 1) * 80 - (int)clock.ElapsedMilliseconds;
                            if (delay > 0) await Task.Delay(delay);
                        }
                    }
                }
                HomeMotion.ApplyPreference(false);
                await UntilAsync(() => shifts.All(shift => shift.X == (double)shift.GetAnimationBaseValue(TranslateTransform.XProperty)));
                await SaveReturnFrameAsync(home, "home-" + preset + "-off.png");
                HomeMotion.ApplyPreference(true);
                if (!highContrast && HomeMotion.AnimationsEnabled)
                    await UntilAsync(() => shifts.All(shift => shift.X != (double)shift.GetAnimationBaseValue(TranslateTransform.XProperty)));
                page.Visibility = Visibility.Visible;
                await LayoutAsync(page);
            }
            ((IToggleProvider)new ToggleSwitchAutomationPeer(toggle).GetPattern(PatternInterface.Toggle)).Toggle();
            await UntilAsync(() => !ui.HomeLibraryCoverOverride && host.Content is null && card.Poster is not null);
            Require(ui.HomeLibraryCoverPreset == HomeLibraryCoverPresets.Aurora && fixture.Actions.Plays == 0
                && fixture.Transport.Requests.All(request => request.StartsWith("GET ", StringComparison.Ordinal)), "关闭覆盖后偏好丢失或发生写入");
        }
        finally
        {
            (frame.Content as IShellContent)?.Release();
            _root.Children.Remove(frame);
            page.Release();
            _root.Children.Remove(page);
            HomeMotion.ApplyPreference(preference, gpu);
            ResizeInspect(1420, 980);
        }
    }

    // 每张匿名海报用不同的天空、太阳和山形，便于从连续帧核实胶片方向与排列。
    private static Task<byte[]> CoverPosterAsync(int index)
    {
        const int width = 128, height = 192;
        string[] colors = ["#EF685A", "#3B9DAB", "#E5A34D", "#7F73BE", "#3D69B8", "#CE567C", "#298F84", "#BF7247", "#4369A0"];
        var sky = ThemeColor.Parse(colors[index]);
        var light = ThemeColor.Rgb(255, 234, 182);
        var shade = ThemeColor.Rgb(13, 18, 41);
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            var dusk = sky.Mix(light, y / 160d);
            for (var x = 0; x < width; x++)
            {
                var dx = x - (38 + index * 37 % 56);
                var dy = y - (52 + index * 13 % 36);
                var color = dx * dx + dy * dy < 26 * 26 ? light : dusk;
                if (y > 105 + 19 * Math.Sin(x / 24d + index)) color = sky.Mix(shade, .34);
                if (y > 128 + 21 * Math.Cos(x / 33d + index)) color = sky.Mix(shade, .65);
                if (y > 158 + 15 * Math.Sin(x / 31d - index)) color = shade;
                var offset = (y * width + x) * 4;
                pixels[offset] = color.B;
                pixels[offset + 1] = color.G;
                pixels[offset + 2] = color.R;
                pixels[offset + 3] = 255;
            }
        }
        return EncodeFixturePngAsync(pixels, width, height);
    }

    /// <summary>
    /// 设置 → 通知 →「Emby 实时库通知」（2026-12-22 用户令：「把开关改到通知里只在链接emby服务器的时候显示」）：
    /// 驱动真实控件与真实双向绑定，核对默认关闭、只在已连接 Emby 时显示、拨动写入设置文档并通过 ShellPrefs
    /// 即时通知主页，以及非 Emby 来源时卡片整个收起。假服务器只回空通知列表，不发真实请求。
    /// </summary>
    private async Task SettingsNotificationsEmbyRealtimeAsync()
    {
        using var fixture = await CreateFixture().SelectDefaultAsync();
        fixture.Transport.Reply = (request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            var result = path.EndsWith("/Notifications/Types", StringComparison.Ordinal)
                ? Json(new[]
                {
                    new NotificationCategoryInfo { Id = "playback", Name = "播放", Events = [
                        new NotificationTypeInfo { Id = "playback.stop", Name = "播放停止" }] }
                })
                : path.EndsWith("/Notifications/Services/Configured", StringComparison.Ordinal)
                    ? Json(Array.Empty<UserNotificationInfo>())
                    : FakeTransport.Standard(request);
            return Task.FromResult(result);
        };

        var frame = new Frame();
        _root.Children.Add(frame);
        try
        {
            Require(frame.Navigate(typeof(NotificationsPage), new NotificationsRequest(fixture.Services)), "通知页导航失败");
            var page = (NotificationsPage?)frame.Content ?? throw new InvalidOperationException("通知页没有加载");
            await UntilAsync(() => page.IsReady);
            await LayoutAsync(page);

            var toggle = Get<ToggleSwitch>(page, "EmbyRealtimeToggle");
            var card = Get<Border>(page, "EmbyRealtimeCard");
            Require(page.EmbyRealtime.Visible && card.Visibility == Visibility.Visible,
                "已连接 Emby 服务器时 Emby 实时库通知卡片没有显示");
            Require(!toggle.IsOn && !page.ViewModel.EmbyRealtimeNotifications
                && !fixture.Settings.Ui.EmbyRealtimeNotifications,
                "Emby 实时库通知开关初值不是默认关闭");
            Require(page.EmbyRealtime.Bound && page.EmbyRealtimeNoteFollows,
                "Emby 实时库通知的控件绑定或说明显隐没有接上");
            var note = Get<TextBlock>(page, "EmbyRealtimeNote");
            foreach (var fragment in new[] { "api_key", "反向代理", "访问日志", "默认关闭", "立即生效", "Jellyfin", "Plex", "REST" })
                Require((note.Text ?? "").Contains(fragment, StringComparison.Ordinal),
                    $"Emby 实时库通知说明缺少风险边界「{fragment}」：{note.Text}");

            var changes = new List<bool>();
            Action<UiSettings> handler = ui => changes.Add(ui.EmbyRealtimeNotifications);
            ShellPrefs.EmbyRealtimeChanged += handler;
            try
            {
                toggle.IsOn = true;
                await LayoutAsync(page);
                Require(fixture.Settings.Ui.EmbyRealtimeNotifications && page.ViewModel.EmbyRealtimeNotifications,
                    "拨开 Emby 实时库通知没有写入设置文档");
                Require(changes.SequenceEqual([true]), $"拨开没有即时通知主页：{string.Join(',', changes)}");
                Require(page.EmbyRealtime.Bound, "拨开后屏上开关与视图模型对不上");

                toggle.IsOn = false;
                await LayoutAsync(page);
                Require(!fixture.Settings.Ui.EmbyRealtimeNotifications && !page.ViewModel.EmbyRealtimeNotifications,
                    "拨关 Emby 实时库通知没有写入设置文档");
                Require(changes.SequenceEqual([true, false]), $"拨关没有即时通知主页：{string.Join(',', changes)}");
            }
            finally { ShellPrefs.EmbyRealtimeChanged -= handler; }
        }
        finally
        {
            frame.Content = null;
            _root.Children.Remove(frame);
        }

        // 非 Emby 来源（即便直接打开通知页）卡片整个收起，也不写偏好。Plex 的假身份恢复在现有夹具里可用；
        // Jellyfin/飞牛下卡片同样收起由 Momoka.ServerSettingsReviewTests 的全产品循环覆盖。
        using var plex = CreateFixture();
        plex.Transport.Reply = new PlexStateProbeServer(false).ReplyAsync;
        await plex.SelectAsync("plex.invalid", "user", MediaServerKind.Plex);
        _root.Children.Add(frame);
        try
        {
            Require(frame.Navigate(typeof(NotificationsPage), new NotificationsRequest(plex.Services)), "Plex 通知页导航失败");
            var page = (NotificationsPage?)frame.Content ?? throw new InvalidOperationException("通知页没有加载");
            await LayoutAsync(page);
            var card = Get<Border>(page, "EmbyRealtimeCard");
            Require(card.Visibility == Visibility.Collapsed && !page.EmbyRealtime.Visible,
                "连接 Plex 时 Emby 实时库通知卡片仍然显示");
            page.ViewModel.EmbyRealtimeNotifications = true;
            Require(!plex.Settings.Ui.EmbyRealtimeNotifications && !page.ViewModel.EmbyRealtimeNotifications,
                "连接 Plex 时隐藏开关仍改写了 Emby 实时库通知偏好");
        }
        finally
        {
            frame.Content = null;
            _root.Children.Remove(frame);
        }
    }

    /// <summary>
    /// 设置 → 关于 → 「启动」→「开机自启」（2026-11-16 从界面卡搬来）：这一行和这一页别的行都不一样 ——
    /// 它写进去的不是设置文件，而是机器上的启动项（HKCU 的 Run），所以它坏掉的样子几乎全在屏外：开关拨了没
    /// 写下去（屏上照样亮着、机器上什么都没变）、写不下去时开关不肯拨回去（用户以为改成了）、初值不是问机器
    /// 而是写死一个「关」（机器上开着，屏上却是关的），以及打包安装那一档下这一行本该整个不显示却还在。
    /// <para>
    /// 驱动的是真控件、真那一行，接的却是假实现：探针绝不能真写 HKCU 里那条启动项 —— 那会在跑探针这台机器上
    /// 留下一条真的开机自启，而那是用户机器上的登记，不是探针该动的东西。
    /// </para>
    /// </summary>
    private async Task SettingsStartupRegistrationAsync()
    {
        const string label = "开机自启";
        using var fixture = CreateFixture();
        using var moviePilot = new MoviePilotClient(new RejectNetwork());
        var paths = CreateProbePaths("settings-startup");

        // 先把它摆成「机器上开着」：这一行的初值只能来自那台机器的事实，写死一个「关」在这一步就露馅。
        Require(fixture.Startup.Apply(true) && fixture.Startup.IsEnabled, "假启动项没有摆成开着");

        var page = await LoadProbeSettingsAsync(fixture, moviePilot, paths);
        using (MountProbePage(page, restoreWindow: true))
        {
            BeginSettingsFixtureVisit(page);
            await CheckSettingsLayoutAsync(page, "关于");

            ToggleSwitch Control() => SettingsControl<ToggleSwitch>(page, label);

            IEnumerable<SettingRow> Rows() => page.ViewModel.Sections.Where(section => section.Category == "关于")
                .SelectMany(section => section.Rows);
            SettingToggleRow Row() => Rows().OfType<SettingToggleRow>().Single(candidate => candidate.Label == label);

            Require(Row().IsOn && Control().IsOn, "机器上开着，这一行却没有读成开");
            Require(Row().Note.Contains("启动项", StringComparison.Ordinal)
                && Row().Note.Contains("设置文件", StringComparison.Ordinal),
                "这一行的说明没写明它改的是机器上的启动项、不进设置文件：" + Row().Note);

            // 关掉：机器上那一条要真被撤掉，屏上两处跟着走。
            fixture.Startup.Requests.Clear();
            Control().IsOn = false;
            await CheckSettingsLayoutAsync(page);
            Require(fixture.Startup.Requests.SequenceEqual([false]) && !fixture.Startup.IsEnabled,
                $"拨到关没有写下去（收到 {string.Join('、', fixture.Startup.Requests)}）");
            Require(!Row().IsOn && !Control().IsOn, "拨到关之后屏上没有跟着走");

            // 再打开。
            fixture.Startup.Requests.Clear();
            Control().IsOn = true;
            await CheckSettingsLayoutAsync(page);
            Require(fixture.Startup.Requests.SequenceEqual([true]) && fixture.Startup.IsEnabled, "拨到开没有写下去");
            Require(Row().IsOn && Control().IsOn, "拨到开之后屏上没有跟着走");

            // 写不下去（组策略挡住、注册表只读、安全软件拦下）：开关必须拨回去并说一句，
            // 而不是停在用户拨的那一档 —— 那正是这一页最怕的「界面在骗人」。
            fixture.Startup.Refuse = true;
            Control().IsOn = false;
            await CheckSettingsLayoutAsync(page);
            Require(fixture.Startup.IsEnabled, "假启动项在被拒绝时仍改了状态（这一条用例本身就假了）");
            Require(Row().IsOn && Control().IsOn, "写不下去时开关没有拨回真正生效的那一档");
            Require(page.ViewModel.NoticeOpen && page.ViewModel.NoticeSeverity == InfoBarSeverity.Error
                && (page.ViewModel.NoticeMessage ?? "").Contains("没能关掉", StringComparison.Ordinal),
                $"写不下去时没有说一句：开={page.ViewModel.NoticeOpen}、话=「{page.ViewModel.NoticeMessage}」");
            fixture.Startup.Refuse = false;

            // 打包安装那一档：这一条办不到，整行不显示（按项目规则整个收起，不是置灰）。
            fixture.Startup.Available = false;
            await page.ViewModel.ReloadAsync();
            await CheckSettingsLayoutAsync(page, "关于");
            Require(!Rows().Any(row => row.Label == label), "打包安装那一档下这一行的数据行还在");
            Require(!Descendants(page).OfType<Control>().Any(control => AutomationProperties.GetName(control) == label)
                && !Descendants(page).OfType<TextBlock>().Any(text => text.Text == label),
                "打包安装那一档下这一行的控件或标签还在屏上");

            // 装回来，并留一张宽窄两档的实屏。
            fixture.Startup.Available = true;
            await page.ViewModel.ReloadAsync();
            await CheckSettingsLayoutAsync(page, "关于");
            Require(Rows().Any(row => row.Label == label), "办得到的时候这一行没有装回来");

            foreach (var width in new[] { 1100, 760 })
            {
                ResizeInspect(width, 900);
                await CheckSettingsLayoutAsync(page);
                Control().StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.5 });
                await LayoutAsync(page);
                await SaveProbeScreenAsync($"settings-about-startup-{width}-screen.png");
            }
        }
    }

    private static async Task RefreshSettingsDirectoryAsync(SettingsPage page)
    {
        await (Task)Call(page, "RefreshServerAdministrationAsync")!;
        await LayoutAsync(page);
    }

    /// <summary>
    /// 管理员入口与服务端目录：Emby 管理员左栏是「Momoka」「Emby Server」「设备」「高级」，目录里有
    /// 固定条目与服务器插件页，且不再单列「网页控制台」；非管理员整份收起；Jellyfin 是五段目录；飞牛影视独占时是
    /// 「帐号」「影视服务器」两组，服务器组只给管理员。切产品或退出连接时落点收回第一张卡。分组与平铺两份名单必须同步。
    /// </summary>
    private async Task SettingsAdministrationGateAsync()
    {
        using var fixture = await CreateFixture().SelectDefaultAsync();
        fixture.Capabilities.AdminPages =
        [
            new() { Name = "cinemaintros", DisplayName = "Cinema Intros", Href = "configurationpage?name=cinemamode", MenuSection = "server", MenuIcon = "movie", EnableInMainMenu = true },
            new() { Name = "customcssjs", DisplayName = "CustomCssJS Provider", Href = "configurationpage?name=customcssjs", MenuSection = "server", MenuIcon = "code", EnableInMainMenu = true },
            new() { Name = "dlna", DisplayName = "DLNA", Href = "configurationpage?name=dlna", MenuSection = "devices", MenuIcon = "devices", EnableInMainMenu = true },
            new() { Name = "backup", DisplayName = "Backup & Restore", Href = "configurationpage?name=backup", MenuSection = null, EnableInMainMenu = true }
        ];
        using var moviePilot = new MoviePilotClient(new RejectNetwork());
        var page = await LoadProbeSettingsAsync(fixture, moviePilot, CreateProbePaths("settings-gate"));
        using (MountProbePage(page))
        {
            BeginSettingsFixtureVisit(page);
            // 直接挂页面也必须开启页面活动期；页面刷新还会重指 CollectionViewSource 的分组源。
            await RefreshSettingsDirectoryAsync(page);
            var rail = Get<ListView>(page, "CategoryNavigation");
            var picker = Get<ComboBox>(page, "CompactCategoryNavigation");
            var embyGroups = new[] { "Momoka", "Emby Server", "设备", "高级" };
            bool RailMatchesCategories() => rail.Items.OfType<SettingsCategoryEntry>().Select(entry => entry.Key).SequenceEqual(page.Categories);
            bool PickerMatchesCategories() => picker.ItemsSource is IEnumerable<SettingsCategoryEntry> entries
                && entries.Select(entry => entry.Key).SequenceEqual(page.Categories);

            // Emby 管理员：Momoka 自己的设置在最上面，服务器三段目录接在下面，「网页控制台」不再单列。
            Require(page.ViewModel.CategoryGroups.Select(group => group.Name).SequenceEqual(embyGroups),
                "Emby 管理员左栏不是 Momoka 在前、三段服务器目录在后");
            Require(!page.Categories.Contains(SettingsViewModel.DashboardCategory),
                "Emby 仍单列「网页控制台」");
            Require(page.Categories.Contains("控制台") && page.Categories.Contains("通用")
                && page.Categories.Contains("Cinema Intros") && page.Categories.Contains("DLNA")
                && page.Categories.Contains("Backup & Restore"),
                "服务器目录或插件页没有进左栏");
            Require(!page.Categories.Any(category => category.Contains("CustomCssJS", StringComparison.OrdinalIgnoreCase)),
                "CustomCssJS 插件页仍在左栏");
            Require(SitsBeforeDiagnostics(
                    page.ViewModel.CategoryGroups.Single(group => group.Name == "Momoka"),
                    new[] { SettingsViewModel.NotificationsCategory }),
                "「通知」没有排在诊断正上方");
            Require(RailMatchesCategories(), "左栏分组与平铺名单对不上");
            Require(page.ViewModel.ConsoleCategory == "控制台"
                && page.ViewModel.ServerRoute("控制台") == "dashboard"
                && page.ViewModel.ServerRoute("通用") == "dashboard/settings",
                "服务器页没有映射到网页路由");

            // 选中一个服务器页，权限收走后必须退回第一张卡。
            page.SelectedCategory = "控制台";
            await LayoutAsync(page);

            fixture.Capabilities.IsAdministrator = false;
            await RefreshSettingsDirectoryAsync(page);
            Require(page.ViewModel.ServerAdministrationHidden
                && page.ViewModel.CategoryGroups.Select(group => group.Name).SequenceEqual(new[] { "Momoka" }),
                "普通账号下左栏仍留着服务器目录");
            Require(!page.Categories.Any(category => category == SettingsViewModel.NotificationsCategory
                    || category == "控制台" || category == "Cinema Intros" || category == SettingsViewModel.DashboardCategory),
                "普通账号下平铺名单仍列着管理页");
            Require(RailMatchesCategories(), "左栏分组与平铺名单对不上");
            Require(PickerMatchesCategories(), "紧凑窗口的下拉没有跟着同一份名单走");
            Require(page.SelectedCategory == SettingsViewModel.FirstCardCategory,
                "收走管理页之后右半边还停在被收走的页上");
            await SaveReturnFrameAsync(page, "settings-server-admin-hidden.png");

            fixture.Capabilities.IsAdministrator = true;
            await RefreshSettingsDirectoryAsync(page);
            Require(!page.ViewModel.ServerAdministrationHidden
                && page.ViewModel.CategoryGroups.Select(group => group.Name).SequenceEqual(embyGroups)
                && page.Categories.Contains("控制台"),
                "管理员身份回来之后三段目录没有按原次序装回去");
            Require(RailMatchesCategories(), "左栏分组与平铺名单对不上");
            await SaveReturnFrameAsync(page, "settings-server-admin-shown.png");

            // Jellyfin：换成它自己的五段目录，服务器页与 Emby 的分区、标签、插件页不混用。
            page.SelectedCategory = "控制台";
            fixture.Capabilities.ServerKind = MediaServerKind.Jellyfin;
            fixture.Capabilities.InterfaceFlavor = ServerInterfaceFlavor.Jellyfin;
            fixture.Capabilities.AdminPages =
            [
                new() { Name = "customcssjs", DisplayName = "CustomCssJS Provider", Href = "configurationpage?name=customcssjs", EnableInMainMenu = true },
                new() { Name = "jellyfinplugin", DisplayName = "Jellyfin 插件页", Href = "configurationpage?name=jellyfinplugin", EnableInMainMenu = true }
            ];
            await RefreshSettingsDirectoryAsync(page);
            var jellyfinGroups = new[] { "Momoka", "Jellyfin", "设备", "电视直播", "插件", "高级" };
            Require(page.ViewModel.CategoryGroups.Select(group => group.Name).SequenceEqual(jellyfinGroups),
                "连接 Jellyfin 后左栏不是五段 Jellyfin 目录");
            Require(!page.Categories.Contains(SettingsViewModel.DashboardCategory)
                && !page.Categories.Contains(SettingsViewModel.NotificationsCategory),
                "Jellyfin 仍列着 Emby 或旧版「网页控制台」入口");
            Require(page.Categories.Contains("控制台") && page.Categories.Contains("常规")
                && page.Categories.Contains("用户") && page.Categories.Contains("媒体库")
                && page.Categories.Contains("转码") && page.Categories.Contains("数字录像机")
                && page.Categories.Contains("我的插件") && page.Categories.Contains("目录")
                && page.Categories.Contains("计划任务") && page.Categories.Contains("媒体资料管理器")
                && page.Categories.Contains("Jellyfin 插件页"),
                "Jellyfin 固定条目、插件页或媒体资料管理器没有进左栏");
            Require(!page.Categories.Any(category => category.Contains("CustomCssJS", StringComparison.OrdinalIgnoreCase)),
                "Jellyfin 仍列出 CustomCssJS 插件页");
            Require(page.ViewModel.ConsoleCategory == "控制台"
                && page.ViewModel.ServerRoute("控制台") == "dashboard"
                && page.ViewModel.ServerRoute("常规") == "dashboard/settings"
                && page.ViewModel.ServerRoute("媒体资料管理器") == "metadata"
                && page.ViewModel.ServerRoute("数字录像机") == "dashboard/recordings",
                "Jellyfin 服务器页没有映射到它自己的网页路由");
            Require(page.SelectedCategory == "控制台"
                && page.ViewModel.ServerRoute("控制台") == "dashboard",
                "换成 Jellyfin 后「控制台」没有留在原位并指向 Jellyfin 路由");
            Require(RailMatchesCategories(), "Jellyfin 左栏分组与平铺名单对不上");
            foreach (var width in new[] { 1100, 760 })
            {
                await LayoutAtWindowSizeAsync(page, width, 900);
                Require(RailMatchesCategories() && PickerMatchesCategories(), "Jellyfin 宽窄导航分类不一致");
                await SaveProbeScreenAsync($"settings-jellyfin-admin-{width}-screen.png");
            }

            foreach (bool? administrator in new bool?[] { false, null })
            {
                fixture.Capabilities.IsAdministrator = administrator;
                await RefreshSettingsDirectoryAsync(page);
                Require(page.ViewModel.ServerAdministrationHidden
                    && !page.Categories.Any(category => category == SettingsViewModel.DashboardCategory
                        || category == SettingsViewModel.NotificationsCategory
                        || category == "控制台")
                    && page.ViewModel.ConsoleCategory is null,
                    "Jellyfin 非管理员或权限未知时仍暴露管理入口");
            }
            await SaveProbeScreenAsync("settings-jellyfin-user-screen.png");

            // 飞牛影视独占：左栏照它的设置抽屉分成「帐号」与「影视服务器」两组；四张服务器页是 Momoka 原生页。
            fixture.Capabilities.ServerKind = MediaServerKind.FnNas;
            fixture.Capabilities.InterfaceFlavor = ServerInterfaceFlavor.FnNas;
            fixture.Capabilities.IsAdministrator = true;
            await (Task)Call(page, "RefreshServerAdministrationAsync")!;
            await LayoutAsync(page);
            var fnNasAdminGroups = new[] { "Momoka", "帐号", "影视服务器" };
            Require(page.ViewModel.CategoryGroups.Select(group => group.Name).SequenceEqual(fnNasAdminGroups),
                "飞牛管理员左栏不是 Momoka、帐号、影视服务器三组");
            Require(page.Categories.Contains(SettingsViewModel.FnNasPasswordCategory)
                && page.Categories.Contains(SettingsViewModel.FnNasPreferencesCategory)
                && page.Categories.Contains(SettingsViewModel.FnNasAppearanceCategory)
                && page.Categories.Contains(SettingsViewModel.FnNasLibrariesCategory)
                && page.Categories.Contains(SettingsViewModel.FnNasUsersCategory)
                && page.Categories.Contains(SettingsViewModel.FnNasSettingsCategory)
                && page.Categories.Contains(SettingsViewModel.FnNasTasksCategory),
                "飞牛七项没有全部进左栏");
            Require(!page.Categories.Any(category => category is "控制台" or "计划任务" or "媒体资料管理器")
                && !page.Categories.Contains(SettingsViewModel.DashboardCategory)
                && !page.Categories.Contains(SettingsViewModel.NotificationsCategory),
                "飞牛左栏混进了 Emby／Jellyfin 的入口");
            Require(page.ViewModel.ConsoleCategory is null,
                "飞牛仍把控制台当作网页控制台");
            Require(rail.Items.OfType<SettingsCategoryEntry>().Select(entry => entry.Key).SequenceEqual(page.Categories), "飞牛左栏分组与平铺名单对不上");

            // 帐号两页与四张服务器页都住进内嵌框；外观复用「界面」卡，不另造页面。
            // 这一条探针不启动 WebView2，所以只在这几页需要内嵌框时临时交出请求；查完就收回，
            // 后面回 Emby 时不会顺手把网页控制台建起来。
            Field(page, "_request", new SettingsRequest(fixture.Services));
            try
            {
                var fnNasPages = new (string Category, Type Page)[]
                {
                    (SettingsViewModel.FnNasPasswordCategory, typeof(FnNasPasswordPage)),
                    (SettingsViewModel.FnNasPreferencesCategory, typeof(FnNasPreferencesPage)),
                    (SettingsViewModel.FnNasLibrariesCategory, typeof(FnNasLibrariesPage)),
                    (SettingsViewModel.FnNasUsersCategory, typeof(FnNasUsersPage)),
                    (SettingsViewModel.FnNasSettingsCategory, typeof(FnNasSettingsPage)),
                    (SettingsViewModel.FnNasTasksCategory, typeof(FnNasTasksPage))
                };
                foreach (var (category, expectedPage) in fnNasPages)
                {
                    page.SelectedCategory = category;
                    await UntilAsync(() => page.CurrentPage.GetType() == expectedPage);
                    await LayoutAsync(page);
                    Require(page.CurrentPage.GetType() == expectedPage,
                        $"飞牛「{category}」没有打开原生页，实际是 {page.CurrentPage.GetType().Name}");
                }
                page.SelectedCategory = SettingsViewModel.FnNasAppearanceCategory;
                await LayoutAsync(page);
                Require(page.CurrentPage is SettingsPage
                    && page.ViewModel.Sections.Where(section => section.IsVisible).All(section => section.Category == "界面")
                    && page.ViewModel.Sections.Count(section => section.IsVisible && section.Title == "外观") == 1
                    && page.ViewModel.Sections.Where(section => section.IsVisible).Select(section => section.Title)
                        .Contains("剧页面卡片"),
                    "飞牛「外观」没有落到 Momoka 的「界面」卡，或卡抬头没有跟着写「外观」");
                page.SelectedCategory = "界面";
                await LayoutAsync(page);
                Require(page.ViewModel.Sections.Count(section => section.IsVisible && section.Title == "界面") == 1
                    && !page.ViewModel.Sections.Any(section => section.IsVisible && section.Title == "外观"),
                    "回到「界面」后卡抬头仍写着「外观」");
            }
            finally { Field(page, "_request", null); }

            foreach (var width in new[] { 1100, 760 })
            {
                await LayoutAtWindowSizeAsync(page, width, 900);
                Require(rail.Items.OfType<SettingsCategoryEntry>().Select(entry => entry.Key).SequenceEqual(page.Categories)
                    && picker.ItemsSource is IEnumerable<SettingsCategoryEntry> fnNasEntries && fnNasEntries.Select(entry => entry.Key).SequenceEqual(page.Categories),
                    "飞牛影视宽窄导航分类不一致");
                await SaveProbeScreenAsync($"settings-fnnas-{width}-screen.png");
            }

            // 非管理员：影视服务器组收起，帐号组仍可用；被收走的页退回第一张卡。
            page.SelectedCategory = SettingsViewModel.FnNasLibrariesCategory;
            await LayoutAsync(page);
            foreach (bool? administrator in new bool?[] { false, null })
            {
                fixture.Capabilities.IsAdministrator = administrator;
                await (Task)Call(page, "RefreshServerAdministrationAsync")!;
                await LayoutAsync(page);
                Require(page.ViewModel.ServerAdministrationHidden && page.ViewModel.FnNasAccountShown
                    && page.ViewModel.CategoryGroups.Select(group => group.Name).SequenceEqual(new[] { "Momoka", "帐号" })
                    && page.Categories.Contains(SettingsViewModel.FnNasPasswordCategory)
                    && page.Categories.Contains(SettingsViewModel.FnNasPreferencesCategory)
                    && page.Categories.Contains(SettingsViewModel.FnNasAppearanceCategory)
                    && !page.Categories.Any(category => category is SettingsViewModel.FnNasLibrariesCategory
                        or SettingsViewModel.FnNasUsersCategory or SettingsViewModel.FnNasSettingsCategory
                        or SettingsViewModel.FnNasTasksCategory),
                    "飞牛非管理员或权限未知时仍暴露影视服务器组");
                Require(page.SelectedCategory == SettingsViewModel.FirstCardCategory,
                    "收走影视服务器组之后右半边还停在被收走的页上");
            }
            await SaveProbeScreenAsync("settings-fnnas-user-screen.png");

            // 聚合界面：帐号组也收起，左栏只剩 Momoka。
            fixture.Capabilities.InterfaceFlavor = ServerInterfaceFlavor.Generic;
            fixture.Capabilities.IsAdministrator = true;
            await RefreshSettingsDirectoryAsync(page);
            Require(!page.ViewModel.FnNasAccountShown
                && page.ViewModel.CategoryGroups.Select(group => group.Name).SequenceEqual(new[] { "Momoka" })
                && !page.Categories.Contains(SettingsViewModel.FnNasPasswordCategory)
                && !page.Categories.Contains(SettingsViewModel.FnNasLibrariesCategory),
                "通用界面下仍留着飞牛的帐号或服务器目录");

            // 回 Emby：三段目录与「控制台」回来。
            fixture.Capabilities.ServerKind = MediaServerKind.Emby;
            fixture.Capabilities.InterfaceFlavor = ServerInterfaceFlavor.Emby;
            fixture.Capabilities.AdminPages =
            [
                new() { Name = "cinemaintros", DisplayName = "Cinema Intros", Href = "configurationpage?name=cinemamode", MenuSection = "server", MenuIcon = "movie", EnableInMainMenu = true }
            ];
            fixture.Capabilities.IsAdministrator = true;
            await RefreshSettingsDirectoryAsync(page);
            Require(page.ViewModel.CategoryGroups.Select(group => group.Name).SequenceEqual(embyGroups)
                && page.Categories.Contains("控制台")
                && SitsBeforeDiagnostics(
                    page.ViewModel.CategoryGroups.Single(group => group.Name == "Momoka"),
                    new[] { SettingsViewModel.NotificationsCategory }),
                "返回 Emby 后三段目录没有按原次序恢复");

            fixture.Capabilities.IsConnected = false;
            await (Task)Call(page, "RefreshServerAdministrationAsync")!;
            Require(page.ViewModel.ServerAdministrationHidden, "退出连接后仍暴露管理入口");
        }
    }

    /// <summary>
    /// 多服务器：Momoka 组之后每台在线服务器一组，组里是那台服务器自己的设置目录。多服务器时全部
    /// 默认收起，展开一组才露出条目；没有管理员权限的那台不列库管理设置。三个产品各用自己已完成的
    /// 目录条目，不重做页面。
    /// </summary>
    private async Task MultiServerSettingsGroupsAsync()
    {
        using var fixture = CreateFixture();
        await fixture.SelectAsync("a.invalid", "a");
        await fixture.SelectAsync("b.invalid", "b");
        await fixture.SelectAsync("c.invalid", "c");
        var scopes = fixture.Session.Sources;
        Require(scopes.Count == 3, $"三台假服务器没有同时在线：{scopes.Count}");

        var scopeA = scopes.Single(scope => scope.ServerName == "a.invalid");
        var scopeB = scopes.Single(scope => scope.ServerName == "b.invalid");
        var scopeC = scopes.Single(scope => scope.ServerName == "c.invalid");
        var sourceA = new ServerSettingsSource(scopeA, MediaServerKind.Emby, true);
        var sourceB = new ServerSettingsSource(scopeB, MediaServerKind.Jellyfin, true);
        var sourceC = new ServerSettingsSource(scopeC, MediaServerKind.FnNas, true);
        fixture.Capabilities.ServerKind = MediaServerKind.Emby;
        fixture.Capabilities.InterfaceFlavor = ServerInterfaceFlavor.Generic;
        fixture.Capabilities.Sources = [sourceA, sourceB, sourceC];

        using var moviePilot = new MoviePilotClient(new RejectNetwork());
        var page = await LoadProbeSettingsAsync(fixture, moviePilot, CreateProbePaths("settings-multi"));
        using (MountProbePage(page, restoreWindow: true))
        {
            BeginSettingsFixtureVisit(page);
            await (Task)Call(page, "RefreshServerAdministrationAsync")!;
            await LayoutAtWindowSizeAsync(page, 1100, 900);

            var groups = page.ViewModel.CategoryGroups;
            Require(groups.Select(group => group.Name).SequenceEqual(new[] { "Momoka", sourceA.Label, sourceB.Label, sourceC.Label }),
                "多服务器左栏不是 Momoka 后面按服务器各一组：" + string.Join("、", groups.Select(group => group.Name)));
            Require(groups.Skip(1).All(group => group.Collapsible && !group.IsExpanded
                    && group.Entries.Count > 0
                    && group.Rows.All(row => row.Visibility == Visibility.Collapsed)),
                "多服务器分组没有默认收起，或收起时条目仍露着");

            // 折叠只能收走服务器组自己的容器：Momoka 组的行还得是默认 ListViewItem 的行高与内边距，
            // 不能为了折叠把每一行压成无内边距的窄条（2026-10-19 用户当场指出）。
            var rail = Get<ListView>(page, "CategoryNavigation");
            var momokaItem = rail.ContainerFromItem(groups[0].Entries[0]) as ListViewItem;
            Require(momokaItem is { MinHeight: > 0 } && momokaItem.Padding.Left > 0,
                "Momoka 组的行失去了默认行高或内边距");
            var collapsedItem = rail.ContainerFromItem(groups[1].Entries[0]) as ListViewItem;
            Require(collapsedItem is null || (collapsedItem.MinHeight == 0 && collapsedItem.ActualHeight == 0),
                $"收起的服务器组仍占着行高（MinHeight={collapsedItem?.MinHeight}，ActualHeight={collapsedItem?.ActualHeight}）");
            await SaveRenderAsync(page, "settings-multi-server-collapsed-render.png");

            var emby = groups.Single(group => group.SourceKey == sourceA.Key);
            var jellyfin = groups.Single(group => group.SourceKey == sourceB.Key);
            var fnNas = groups.Single(group => group.SourceKey == sourceC.Key);
            Require(emby.Entries.Any(entry => entry.Label == "控制台")
                && emby.Entries.Any(entry => entry.Label == "媒体库")
                && jellyfin.Entries.Any(entry => entry.Label == "媒体资料管理器")
                && jellyfin.Entries.Any(entry => entry.Label == "媒体库")
                && fnNas.Entries.Select(entry => entry.Label).SequenceEqual(
                    new[] { "修改密码", "播放偏好", "外观", "媒体库", "用户", "设置", "任务计划" }),
                "多服务器分组没有列出各产品自己的设置目录");

            // 各产品的原生分区标题也要按原次序分回来，不能把所有入口摊成一整条。
            Require(Sections(emby).SequenceEqual(new[] { "Emby Server", "设备", "高级" })
                && Sections(jellyfin).SequenceEqual(new[] { "Jellyfin", "设备", "电视直播", "插件", "高级" })
                && Sections(fnNas).SequenceEqual(new[] { "帐号", "影视服务器" }),
                "多服务器分组丢了各产品的原生分区：" +
                $"{string.Join("/", Sections(emby))}；{string.Join("/", Sections(jellyfin))}；{string.Join("/", Sections(fnNas))}");
            var notification = groups[0].Entries.Single(entry => entry.Label == SettingsViewModel.NotificationsCategory);
            Require(notification.SourceKey == sourceA.Key
                && SitsBeforeDiagnostics(groups[0], new[] { SettingsViewModel.NotificationsCategory })
                && !emby.Entries.Any(entry => entry.Label == SettingsViewModel.NotificationsCategory)
                && emby.Rows[0].IsSection && emby.Rows[0].Label == "Emby Server",
                "通知没有移到 Momoka 组诊断上方，或丢失了 Emby 来源绑定");

            // 分区标题只分段，不当页面：即使被键盘/自动化选中，也必须退回上一次真正打开的入口。
            var selectionBeforeSection = page.ViewModel.SelectedEntry;
            var section = jellyfin.Rows.First(row => row.IsSection);
            rail.SelectedItem = section;
            await LayoutAsync(page);
            Require(ReferenceEquals(page.ViewModel.SelectedEntry, selectionBeforeSection)
                && ReferenceEquals(rail.SelectedItem, selectionBeforeSection)
                && page.ViewModel.SelectedCategory == selectionBeforeSection?.Key,
                "分区标题被当成了可打开的分类");

            // 组标题真在屏上，点一下的那颗按钮接线也在；展开后条目才露出来。
            var toggles = Descendants(page).OfType<Button>()
                .Where(button => AutomationProperties.GetName(button) == jellyfin.Name)
                .ToArray();
            Require(toggles.Length == 1, "服务器组标题没有可点的折叠按钮");
            ((IInvokeProvider)new ButtonAutomationPeer(toggles[0]).GetPattern(PatternInterface.Invoke)).Invoke();
            await LayoutAsync(page);
            Require(jellyfin.IsExpanded && jellyfin.Rows.All(row => row.Visibility == Visibility.Visible),
                "展开服务器组后条目或分区标题仍收着");
            await RequireChevronAsync(toggles[0], true);
            var expandedItem = rail.ContainerFromItem(jellyfin.Entries[0]) as ListViewItem;
            Require(expandedItem is null || expandedItem.MinHeight == 40,
                "展开的服务器组没有回到默认行高");
            await SaveRenderAsync(page, "settings-multi-server-expanded-render.png");

            // 选中一组里的「媒体库」：来源键、路由与内嵌页判定都要指向这一台，而不是当前来源。
            var library = jellyfin.Entries.Single(entry => entry.Label == "媒体库");
            page.SelectedCategory = library.Key;
            await LayoutAsync(page);
            Require(page.ViewModel.SelectedEntry == library
                && page.ViewModel.SelectedSourceKey == sourceB.Key
                && page.ViewModel.ShowsHosted
                && page.ViewModel.ServerRoute(library.Key) == "dashboard/libraries",
                "服务器组里的入口没有绑定到那一台服务器的路由与来源");
            Require(page.ViewModel.Categories.Contains(library), "平铺名单没有跟着分组换");

            // 同名项按服务器产品分派：Emby／Jellyfin 的「媒体库」有网页路由，必须留在网页控制台；
            // 只有飞牛那一组的「媒体库」才该打开原生页（2026-10-19 用户在 Emby 组里点开飞牛管理页的回归）。
            Require(page.ViewModel.SelectedServerKind == MediaServerKind.Jellyfin
                && page.NativeSettingsPage(library.Label) is null,
                "Jellyfin 组里的「媒体库」被当成飞牛的原生页");
            var embyLibrary = emby.Entries.Single(entry => entry.Label == "媒体库");
            page.SelectedCategory = embyLibrary.Key;
            await LayoutAsync(page);
            Require(page.ViewModel.SelectedServerKind == MediaServerKind.Emby
                && page.NativeSettingsPage(embyLibrary.Label) is null
                && page.ViewModel.ServerRoute(embyLibrary.Key) == "librarysetup",
                "Emby 组里的「媒体库」没有留在网页控制台");
            var fnNasLibrary = fnNas.Entries.Single(entry => entry.Label == "媒体库");
            page.SelectedCategory = fnNasLibrary.Key;
            await LayoutAsync(page);
            Require(page.ViewModel.SelectedServerKind == MediaServerKind.FnNas
                && page.NativeSettingsPage(fnNasLibrary.Label) == typeof(FnNasLibrariesPage)
                && page.ViewModel.SelectedSourceKey == sourceC.Key,
                "飞牛组里的「媒体库」没有按飞牛的原生页分派");
            page.SelectedCategory = library.Key;
            await LayoutAsync(page);

            // 内嵌网页控制台真的拿到那一台的来源键与地址，不是「当前来源」的地址。这里不启动 WebView2，
            // 只让页面走完管理员检查与地址拼装（DashboardRequest.LoadContent=false 的既有路径）。
            fixture.Transport.Reply = (request, _) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                return Task.FromResult(path.EndsWith("/System/Info", StringComparison.Ordinal)
                    ? Json(new { ServerName = "离线服务器", Version = "4.10.1.0" })
                    : FakeTransport.Standard(request));
            };
            var dashboard = new DashboardPage();
            _root.Children.Add(dashboard);
            try
            {
                dashboard.Attach(new DashboardRequest(fixture.Services, "dashboard/libraries",
                    LoadContent: false, Immersive: true, SourceKey: sourceB.Key));
                await UntilAsync(() => dashboard.IsReady);
                Require(dashboard.SourceKey == sourceB.Key
                    && dashboard.CurrentRoute == "dashboard/libraries"
                    && dashboard.CurrentNavigationAddress.Contains("b.invalid", StringComparison.OrdinalIgnoreCase),
                    $"内嵌控制台没有绑到分组那一台：{dashboard.SourceKey} / {dashboard.CurrentNavigationAddress}");
            }
            finally
            {
                dashboard.Release();
                _root.Children.Remove(dashboard);
                fixture.Transport.Reply = null;
            }

            // Jellyfin 没有管理员权限：那一组整组隐藏；飞牛非管理员只留帐号三项，媒体库入口不列。
            fixture.Capabilities.Sources =
            [
                sourceA,
                new ServerSettingsSource(scopeB, MediaServerKind.Jellyfin, false),
                new ServerSettingsSource(scopeC, MediaServerKind.FnNas, true)
            ];
            await RefreshSettingsDirectoryAsync(page);
            Require(page.ViewModel.CategoryGroups.Select(group => group.Name).SequenceEqual(new[] { "Momoka", sourceA.Label, sourceC.Label }),
                "无管理员权限的 Jellyfin 仍占着一组");
            Require(page.ViewModel.SelectedCategory == SettingsViewModel.FirstCardCategory,
                "被隐藏的服务器页没有把落点收回第一张卡");

            fixture.Capabilities.Sources =
            [
                sourceA,
                new ServerSettingsSource(scopeB, MediaServerKind.Jellyfin, false),
                new ServerSettingsSource(scopeC, MediaServerKind.FnNas, false)
            ];
            await RefreshSettingsDirectoryAsync(page);
            var fnNasUser = page.ViewModel.CategoryGroups.Single(group => group.SourceKey == sourceC.Key);
            Require(fnNasUser.Entries.Select(entry => entry.Label).SequenceEqual(new[] { "修改密码", "播放偏好", "外观" }),
                "飞牛非管理员组没有只保留帐号设置");
            Require(fnNasUser.Entries.All(entry => entry.Label != "媒体库"),
                "飞牛非管理员仍列出媒体库管理入口");
        }
    }

    /// <summary>
    /// 服务器页：聚合模式开关拨一下就当场收口，账号表把在线状态如实画出来；页面不再解释「当前界面」，
    /// 也不再有独占／聚合模式单选。图片缓存已经从这一页搬去「关于」。
    /// </summary>
    private async Task ServersPageSummaryAsync()
    {
        using var fixture = await CreateFixture().SelectDefaultAsync();
        await fixture.SelectAsync("b.invalid", "b");

        // 探针窗口里页面入场动画不跑完时，实屏截图会拍到上一页的残影；与服务器控制台那条一样关掉动画再等落定。
        var originalAnimations = HomeMotion.PreferenceLevel;
        var originalGpu = HomeMotion.GpuPreferenceEnabled;
        HomeMotion.ApplyPreference(false);
        var page = new ServersPage();
        using (MountProbePage(page, restoreWindow: true, afterRemove: () => HomeMotion.ApplyPreference(originalAnimations, originalGpu)))
        {
            ResizeInspect(1100, 900);
            page.ViewModel.Attach(fixture.Actions, fixture.SettingsService, fixture.Session);
            await page.ViewModel.ReloadAsync();
            await LayoutAsync(page);
            await UntilAsync(() => page.Opacity == 1 && Get<Grid>(page, "PageLayout").Opacity == 1);
            var expected = page.Summary;
            var realised = page.Realised;
            Require(realised.Servers == expected.Servers && realised.Accounts == expected.Accounts,
                $"服务器模板实绘计数不匹配：{realised.Servers}/{expected.Servers} 台，{realised.Accounts}/{expected.Accounts} 个账号");
            var serverRoot = Descendants(page).OfType<FrameworkElement>().First(element => element.Tag is ServerRow);
            var serverTag = serverRoot.Tag;
            serverRoot.Tag = null;
            try { Require(page.Realised.Servers == expected.Servers - 1, "缺失模板标记时仍报告绑定数量，渲染检查没有独立证据"); }
            finally { serverRoot.Tag = serverTag; }
            await Task.Delay(160);
            Require(_root.Children.Count == 1 && ReferenceEquals(_root.Children[0], page),
                $"服务器页探针的根里还留着别的页（{_root.Children.Count} 个直接孩子）");

            Require(fixture.Session.Sources.Count == 2, "两台服务器没有同时上线，服务器页探针起点不对");
            Require(page.ViewModel.AggregateMode && fixture.Settings.AggregateMode,
                "服务器页没有按设置画出聚合模式开关");
            Require(page.ViewModel.AggregateNote.Contains("同时在线", StringComparison.Ordinal),
                $"聚合模式开着的说明不对：{page.ViewModel.AggregateNote}");
            Require(page.ViewModel.NoteVisibility == Visibility.Collapsed,
                "聚合模式开着的时候，开关下面那行说明还占着地方");
            Require(page.ViewModel.Subheading?.Contains("2 个账号在线", StringComparison.Ordinal) == true,
                $"页头没有写清两个账号同时在线：{page.ViewModel.Subheading}");
            Require(page.ViewModel.Servers.SelectMany(server => server.Accounts).All(account => account.IsConnected),
                "服务器页把已在线账号误报成未连接");
            Require(page.FindName("AggregateToggle") is not null,
                "服务器页没有画聚合模式开关");
            Require(page.FindName("ExclusiveModeRadio") is null && page.FindName("AggregateModeRadio") is null,
                "服务器页仍然画着独占／聚合模式单选");
            Require(page.ServerReorderSpringWired, "服务器组列表没有挂上拖拽弹簧");
            Require(page.AccountReorderSpringWired(page.ViewModel.Servers.First()),
                "账号列表没有挂上拖拽弹簧");
            Require(page.FindName("ServersClearCacheButton") is null,
                "服务器页仍然画着图片缓存卡片");
            // 假身份页面里实屏截图会拍到上一张控制台页的残影（2026-10-19 多次复现，已记在 PROGRESS），
            // 服务器页的证据用页面渲染图；它是渲染结果，不冒充实屏。
            await SaveRenderAsync(page, "servers-summary-render.png");

            await LayoutAtWindowSizeAsync(page, 760, 900);
            await LayoutAsync(page);
            await SaveRenderAsync(page, "servers-summary-760-render.png");
            await LayoutAtWindowSizeAsync(page, 1100, 900);

            // 排序菜单与两层拖拽：这里不注入鼠标，直接走与拖拽事件相同的 VM 入口，验证顺序写回设置。
            Require(page.BuildServerSortMenu().SequenceEqual(["手动排序（拖拽调整）", "服务器与账号名称", "在线状态"]),
                $"服务器页排序菜单不对：{string.Join('、', page.BuildServerSortMenu())}");
            var manualOrder = fixture.Settings.Servers.Select(server => server.Id).ToList();
            page.ViewModel.ChooseSort(ServerSortMode.Name);
            await LayoutAsync(page);
            var sortedNames = page.ViewModel.Servers.Select(server => server.Name).ToList();
            Require(sortedNames.SequenceEqual(sortedNames.OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase)),
                $"按名称排序没有生效：{string.Join('、', sortedNames)}");
            Require(fixture.Settings.Ui.ServerSortBy == ServerListOrder.NameValue && !fixture.Settings.Ui.ServerSortDescending,
                "按名称排序没有写进设置");
            page.ViewModel.FlipSort(ServerSortMode.Name);
            await LayoutAsync(page);
            Require(fixture.Settings.Ui.ServerSortDescending, "排序方向箭头没有写进设置");
            page.ViewModel.ChooseSort(ServerSortMode.Manual);
            await LayoutAsync(page);
            Require(fixture.Settings.Servers.Select(server => server.Id).SequenceEqual(manualOrder),
                "切回手动排序后保存顺序被排序动作改掉了");

            page.ViewModel.BeginServerReorder();
            page.ViewModel.Servers.Move(0, 1);
            page.ViewModel.EndServerReorder();
            Require(fixture.Settings.Servers.Select(server => server.Id)
                    .SequenceEqual([manualOrder[1], manualOrder[0]]),
                "服务器组拖拽没有把屏上顺序写回设置");
            Require(fixture.Settings.Ui.ServerSortBy == ServerListOrder.ManualValue,
                "拖拽换位之后没有切回手动排序");
            page.ViewModel.BeginServerReorder();
            page.ViewModel.Servers.Move(1, 0);
            page.ViewModel.EndServerReorder();
            Require(fixture.Settings.Servers.Select(server => server.Id).SequenceEqual(manualOrder),
                "拖回原来的服务器顺序没有写回设置");
            await LayoutAsync(page);

            // 同一服务器的两个账号必须各自有卡片和动作，离线账号不能借用在线账号的状态。
            var b = fixture.Settings.Servers[1];
            var bOnline = b.Accounts.Single();
            b.Accounts.Insert(0, new AccountProfile { Username = "离线的首账号", UserId = "offline-b" });
            fixture.Session.SelectSource(fixture.Session.Sources.Single(source => source.ServerProfileId == fixture.Settings.Servers[0].Id));
            await page.ViewModel.ReloadAsync();
            await LayoutAsync(page);
            var row = page.ViewModel.Servers.Single(server => server.Profile.Id == b.Id);
            var onlineRow = row.Accounts.Single(account => ReferenceEquals(account.Account, bOnline));
            var offlineRow = row.Accounts.Single(account => !account.IsConnected);
            Require(row.Accounts.Count == 2, "同一服务器的两个账号没有各自建立展示行");
            var accountCards = Descendants(page).OfType<Border>().Where(border => border.Tag is AccountRow).ToList();
            Require(accountCards.Count == 3 && page.Realised.Accounts == 3,
                $"一个账号一张卡没有实现出来（{accountCards.Count} 张卡，{page.Realised.Accounts} 个账号）");
            var onlineCard = accountCards.Single(card => ReferenceEquals(card.Tag, onlineRow));
            var offlineCard = accountCards.Single(card => ReferenceEquals(card.Tag, offlineRow));
            Require(Bounds(onlineCard, page).Top >= Bounds(offlineCard, page).Bottom + 8,
                "同服两个账号仍然共用一张卡片，或卡片之间没有独立间隔");
            Require(offlineRow.OnlineVisibility == Visibility.Collapsed && onlineRow.OnlineVisibility == Visibility.Visible,
                "离线账号借用了同服在线账号的标记");

            var accountOrder = b.Accounts.Select(account => account.Id).ToList();
            row.BeginAccountReorder();
            row.Accounts.Move(0, 1);
            row.EndAccountReorder();
            Require(b.Accounts.Select(account => account.Id).SequenceEqual([accountOrder[1], accountOrder[0]]),
                "组内账号拖拽没有把屏上顺序写回设置");
            row.BeginAccountReorder();
            row.Accounts.Move(1, 0);
            row.EndAccountReorder();
            Require(b.Accounts.Select(account => account.Id).SequenceEqual(accountOrder),
                "拖回原来的账号顺序没有写回设置");

            await LayoutAsync(page);
            await SaveRenderAsync(page, "servers-summary-multi-account-render.png");
            await LayoutAtWindowSizeAsync(page, 760, 900);
            await SaveRenderAsync(page, "servers-summary-multi-account-760-render.png");
            await LayoutAtWindowSizeAsync(page, 1100, 900);

            var login = Descendants(onlineCard).OfType<Button>().Single(button =>
                ReferenceEquals(button.Command, page.ViewModel.LoginAccountCommand) && ReferenceEquals(button.CommandParameter, onlineRow));
            ((IInvokeProvider)new ButtonAutomationPeer(login).GetPattern(PatternInterface.Invoke)).Invoke();
            Require(ReferenceEquals(fixture.Session.Account, bOnline),
                "账号卡片的登录按钮没有切换到卡片写明的账号");
            var offlineLogin = Descendants(offlineCard).OfType<Button>().Single(button =>
                ReferenceEquals(button.Command, page.ViewModel.LoginAccountCommand) && ReferenceEquals(button.CommandParameter, offlineRow));
            ((IInvokeProvider)new ButtonAutomationPeer(offlineLogin).GetPattern(PatternInterface.Invoke)).Invoke();
            Require(ReferenceEquals(fixture.Actions.SwitchedProfile?.Account, offlineRow.Account),
                "离线账号卡片登录没有传入它自己的账号");

            // Delete the offline card through its real command. The server and its other online account survive.
            page.ViewModel.UseConfirm((_, _, _) => Task.FromResult(true));
            var delete = Descendants(offlineCard).OfType<Button>().Single(button =>
                ReferenceEquals(button.Command, page.ViewModel.DeleteAccountCommand) && ReferenceEquals(button.CommandParameter, offlineRow));
            ((IInvokeProvider)new ButtonAutomationPeer(delete).GetPattern(PatternInterface.Invoke)).Invoke();
            await UntilAsync(() => b.Accounts.Count == 1);
            Require(fixture.Settings.Servers.Contains(b) && ReferenceEquals(b.Accounts[0], bOnline),
                "删除一张账号卡片把服务器或其他账号一起删掉了");
            Require(fixture.Session.Sources.Any(source => source.AccountProfileId == bOnline.Id),
                "删除离线账号把同服在线账号下线了");

            // 关掉聚合模式：只留当前来源，另一个账号下线但保存的令牌与密码都还在。
            var first = fixture.Settings.Servers[0].Accounts[0];
            var second = fixture.Settings.Servers[1].Accounts[0];
            page.ViewModel.AggregateMode = false;
            await LayoutAsync(page);
            Require(!fixture.Settings.AggregateMode, "关掉聚合模式没有写进设置");
            Require(fixture.Session.Sources.Count == 1, $"关掉聚合模式后仍有 {fixture.Session.Sources.Count} 个来源在线");
            Require(ReferenceEquals(fixture.Session.Account, second), "关掉聚合模式留下的不是当前账号");
            Require(first.HasSavedToken,
                "关掉聚合模式把下线账号保存的凭据删掉了");
            Require(first.AutoConnect != false, "关掉聚合模式把下线账号的自动连接关掉了");
            Require(page.ViewModel.Subheading?.Contains("1 个账号在线", StringComparison.Ordinal) == true,
                $"关掉聚合模式后页头没有改成一个账号：{page.ViewModel.Subheading}");
            Require(page.ViewModel.NoteVisibility == Visibility.Visible,
                "聚合模式关着的时候，开关下面那行说明不见了");
            Require(page.ViewModel.Servers.SelectMany(server => server.Accounts).All(account => account.OfflineVisibility == Visibility.Collapsed),
                "独占模式下还画着下线按钮 —— 那一档里下线就是退出登录，是另一件事");
            await LayoutAsync(page);
            await SaveRenderAsync(page, "servers-summary-exclusive-render.png");

            // 再打开：把已保存的账号都接回来。以前这里什么也不做，用户还得回列表一台台点「登录账号」，
            // 开关看着像没生效（2026-10-25 判为缺陷）。
            page.ViewModel.AggregateMode = true;
            Require(fixture.Settings.AggregateMode, "重新打开聚合模式没有写进设置");
            await UntilAsync(() => !page.ViewModel.Busy && fixture.Session.Sources.Count == 2);
            Require(fixture.Session.Sources.Count == 2,
                $"打开聚合模式没有把已保存的账号接回来（{fixture.Session.Sources.Count} 个在线）");
            Require(fixture.Session.Sources.Any(source => source.AccountProfileId == first.Id),
                "接回来的不是那台离线服务器上的账号");
            await LayoutAsync(page);
            Require(page.ViewModel.Servers.SelectMany(server => server.Accounts).All(account => account.IsConnected),
                "打开聚合模式之后卡片上还写着有账号没连上");
            Require(page.ViewModel.NoteVisibility == Visibility.Collapsed,
                "打开聚合模式之后那行说明没有收起来");

            var emptyServer = new ServerProfile { Name = "暂无账号的服务器", Url = "https://empty.invalid" };
            fixture.Settings.Servers.Add(emptyServer);
            await page.ViewModel.ReloadAsync();
            await LayoutAsync(page);
            var empty = page.ViewModel.Servers.Single(server => ReferenceEquals(server.Profile, emptyServer));
            Require(empty.EmptyVisibility == Visibility.Visible && empty.Accounts.Count == 0,
                "无账号的服务器没有保留登录入口");
            Require(page.Realised.Servers == 3 && page.Realised.Accounts == 2,
                "无账号服务器被误算为账号卡片");
            var emptyRoot = Descendants(page).OfType<Grid>().Single(grid => ReferenceEquals(grid.Tag, empty));
            var emptyLogin = Descendants(emptyRoot).OfType<Button>().Single(button =>
                ReferenceEquals(button.Command, page.ViewModel.LoginServerCommand));
            ((IInvokeProvider)new ButtonAutomationPeer(emptyLogin).GetPattern(PatternInterface.Invoke)).Invoke();
            Require(ReferenceEquals(fixture.Actions.SignInServer, emptyServer) && fixture.Actions.SignInNewAccount,
                "空服务器登录入口没有打开该服务器的新账号登录页");
            await SaveRenderAsync(page, "servers-summary-empty-server-render.png");
        }
    }

    /// <summary>
    /// Jellyfin 控制台不再画第二条左栏：设置页外层给出路由，这一页直接落到 Jellyfin Web 的
    /// <c>#/dashboard/…</c> 地址。不启动 WebView2，只看落点和网页地址。
    /// </summary>
    private async Task JellyfinConsoleNavigationAsync()
    {
        using var fixture = CreateFixture();
        fixture.Transport.Reply = (request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/System/Info/Public", StringComparison.Ordinal))
                return Task.FromResult(Json(new
                {
                    Id = "jf-server",
                    ServerName = "离线 Jellyfin",
                    ProductName = "Jellyfin",
                    Version = "12.2.0"
                }));
            if (path.EndsWith("/Users/Me", StringComparison.Ordinal))
                return Task.FromResult(Json(new
                {
                    Id = "jf",
                    Name = "jf",
                    Policy = new { IsAdministrator = true }
                }));
            if (path.EndsWith("/System/Info", StringComparison.Ordinal))
                return Task.FromResult(Json(new { ServerName = "离线 Jellyfin", Version = "12.2.0" }));
            // Jellyfin 12 的媒体库列表走顶层 UserViews，不是 Emby 的 Users/{id}/Views。
            if (path.EndsWith("/UserViews", StringComparison.Ordinal))
                return Task.FromResult(Json(new { Items = Array.Empty<object>() }));
            return Task.FromResult(FakeTransport.Standard(request));
        };
        await fixture.SelectAsync("jellyfin.invalid", "jf", MediaServerKind.Jellyfin);

        var paths = CreateProbePaths("jf-console-nav-" + Guid.NewGuid().ToString("N"));
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection()
            .AddSingleton(fixture.Session)
            .AddSingleton(fixture.Launcher)
            .AddSingleton(paths)
            .BuildServiceProvider();

        var page = new DashboardPage();
        using (MountProbePage(page, restoreWindow: true))
        {
            page.Attach(new DashboardRequest(services, "dashboard/libraries", LoadContent: false));
            await UntilAsync(() => page.IsReady);
            Require(page.CurrentRoute == "dashboard/libraries",
                $"Jellyfin 落点不是外层给的路由：{page.CurrentRoute}");
            Require(page.CurrentNavigationAddress.Contains("/web/index.html#/dashboard/libraries", StringComparison.Ordinal),
                $"Jellyfin 路由没有拼成 Jellyfin Web 地址（{page.CurrentNavigationAddress}）");
            Require(page.FindName("ServerSettingsNavList") is null
                && page.FindName("CompactNavPicker") is null,
                "Jellyfin 控制台仍画着自己那条内层左栏");
            await SaveRenderAsync(page, "settings-console-jellyfin-route-render.png");
        }
    }

    /// <summary>
    /// 把这一页（不是整个窗口）渲染成 PNG。控制台页的探针不启动 WebView2，屏幕截图在这种假窗口里
    /// 会拍到前一张设置页的残影（2026-10-19 实测）；这条渲染图只作左栏布局的辅助证据，不冒充实屏。
    /// </summary>
    private async Task SaveRenderAsync(FrameworkElement element, string name)
    {
        var bitmap = new Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap();
        await bitmap.RenderAsync(element);
        var buffer = await bitmap.GetPixelsAsync();
        var pixels = new byte[buffer.Length];
        using (var reader = Windows.Storage.Streams.DataReader.FromBuffer(buffer)) reader.ReadBytes(pixels);

        using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(
            Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8,
            Windows.Graphics.Imaging.BitmapAlphaMode.Ignore,
            (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, pixels);
        await encoder.FlushAsync();
        stream.Seek(0);
        using var output = File.Create(Path.Combine(_options.Paths.LogDirectory, name));
        await stream.AsStreamForRead().CopyToAsync(output);
    }

    /// <summary>
    /// 通知入口是不是正好落在诊断前面、且次序与 <paramref name="expected"/> 一致。
    /// </summary>
    private static bool SitsBeforeDiagnostics(IEnumerable<SettingsCategoryEntry> categories, IReadOnlyList<string> expected)
    {
        var labels = categories.Select(entry => entry.Label).ToArray();
        var index = Array.IndexOf(labels, "诊断");
        return index >= expected.Count
            && labels.Skip(index - expected.Count).Take(expected.Count).SequenceEqual(expected);
    }

    private static IEnumerable<string> Sections(SettingsCategoryGroup group) =>
        group.Rows.Where(row => row.IsSection).Select(row => row.Label);

    private async Task SettingsAnimationToggleAsync(SettingsPage page, Fixture fixture)
    {
        var original = HomeMotion.PreferenceLevel;
        var originalGpu = HomeMotion.GpuPreferenceEnabled;
        var systemAnimations = new Windows.UI.ViewManagement.UISettings().AnimationsEnabled;
        var player = new PlayerPage { IsHitTestVisible = false };
        try
        {
            await LayoutSettingsAsync(page, "界面");
            var controls = await ShowAnimationControlsAsync(page);
            Require(controls.Combo.SelectedItem is SettingChoice { Label: "完整" }, "新配置没有延续完整档");
            await SelectAnimationLevelAsync(controls.Combo, UiAnimationLevel.Off);
            Require(fixture.Settings.Ui.AnimationLevel == UiAnimationLevel.Off && !HomeMotion.AnimationsEnabled
                && !fixture.SettingsService.HasUnsavedChanges, "关闭动画没有同步到偏好、生效入口或存档");

            foreach (var width in new[] { 1100, 760 })
            {
                ResizeInspect(width, 900);
                page.SelectedCategory = "视频输出";
                page.SelectedCategory = "界面";
                await LayoutAsync(page);
                AssertSettingsSettled(page);
                Require(Get<List<FrameworkElement>>(page, "_enteringSections").Count == 0,
                    "关闭动画后仍启动设置分组入场");
                await VerifyAnimationControlsAsync(page, await ShowAnimationControlsAsync(page),
                    UiAnimationLevel.Off, fixture.Settings.Ui.GpuAnimationsEnabled);
                await SaveReturnFrameAsync(page, $"settings-animation-off-{width}.png");
            }

            // 假宿主不附加播放服务，只验证 UI；不加载媒体，也不下发播放或倍速命令。
            player.Visibility = Visibility.Visible;
            _root.Children.Add(player);
            await LayoutAsync(player);
            Call(player, "Pulse", true);
            Require(Get<Border>(player, "PulseBadge").Opacity == 1
                && Get<ScaleTransform>(player, "PulseScale").ScaleX == 1,
                "关闭动画后暂停提示没有静态显示");
            await UntilAsync(() => Get<Border>(player, "PulseBadge").Visibility == Visibility.Collapsed);
            Call(player, "AnimateWheelTo", 3);
            Require(Get<double>(player, "_wheelPosition") == 3 && !Get<bool>(player, "_wheelAnimating"),
                "关闭动画后倍速刻度没有立即落定");
            Call(player, "Render");
            Require(Get<Grid>(player, "TitleStrip").OpacityTransition.Duration == TimeSpan.Zero
                && Get<Grid>(player, "TransportRow").OpacityTransition.Duration == TimeSpan.Zero
                && Get<Border>(player, "Rail").OpacityTransition.Duration == TimeSpan.Zero,
                "关闭动画后播放器仍有隐式淡入");

            // 重新定位在场的下拉控件。播放器留在视觉树上，以便同时验证它即时恢复过渡。
            controls = await ShowAnimationControlsAsync(page);
            await SelectAnimationLevelAsync(controls.Combo, UiAnimationLevel.Full);
            Require(fixture.Settings.Ui.AnimationLevel == UiAnimationLevel.Full
                && HomeMotion.AnimationsEnabled == systemAnimations, "重新开启没有遵循系统动画设置");
            Call(player, "Render");
            Require(Get<Grid>(player, "TitleStrip").OpacityTransition.Duration ==
                (systemAnimations ? TimeSpan.FromMilliseconds(220) : TimeSpan.Zero), "重新开启没有恢复过渡时长");
            _root.Children.Remove(player);
            await LayoutSettingsAsync(page);
            await VerifyAnimationControlsAsync(page, ReadAnimationControls(page),
                UiAnimationLevel.Full, fixture.Settings.Ui.GpuAnimationsEnabled);
            await SaveReturnFrameAsync(page, "settings-animation-on-760.png");
        }
        finally
        {
            Call(player, "HidePulse");
            _root.Children.Remove(player);
            player.ReleaseVideoSurface();
            HomeMotion.ApplyPreference(original, originalGpu);
        }
    }

    // 分类切换会重建模板，每次从当前控件树查找，缺失或重复都应失败。
    private static T SettingsControl<T>(DependencyObject root, string label) where T : Control =>
        Descendants(root).OfType<T>().Single(control => AutomationProperties.GetName(control) == label);

    private static async Task CheckSettingsLayoutAsync(SettingsPage page, string? category = null)
    {
        await LayoutSettingsAsync(page, category);
        AssertSettingsSettled(page);
    }

    private static Task WaitForSettingsRowsLoadedAsync(SettingsPage page, ItemsControl rows) => UntilAsync(() =>
        rows.IsLoaded && Get<Dictionary<ItemsControl, SettingsRowsMotion>>(page, "_rowMotions").ContainsKey(rows));

    internal static async Task LayoutSettingsAsync(SettingsPage page, string? category = null)
    {
        if (category is not null) page.SelectedCategory = category;
        await LayoutAsync(page);
        await WaitForSettingsSettledAsync(page);
    }

    private static Task WaitForSettingsSettledAsync(SettingsPage page) => UntilAsync(() =>
        page.IsLoaded
        && Get<Grid>(page, "SettingsContent").Opacity == 1
        && page.IsContentMotionSettled
        && Descendants(page).OfType<FrameworkElement>().Where(element => element.Name == "SettingsSection")
            .All(section => section.Opacity == 1 && (section.RenderTransform is not TranslateTransform drift || drift.Y == 0)));

    private static void AssertSettingsSettled(SettingsPage page)
    {
        Require(Get<Grid>(page, "SettingsContent").Opacity == 1, "设置内容停留在透明状态");
        Require(page.IsContentMotionSettled, "设置行的动画未清理");
        foreach (var section in Descendants(page).OfType<FrameworkElement>().Where(element => element.Name == "SettingsSection"))
            Require(section.Opacity == 1 && (section.RenderTransform is not TranslateTransform drift || drift.Y == 0),
                "设置分组未归位");
    }

    // 切管线必须当场重排基础输出卡（集成锁定 D3D11，独占恢复接口选择），而重建的恰好是渲染管线
    // 那一行自己住的卡。这条探针在真实控件上走一遍事件链：对着真下拉写入另一档 SelectedItem，触发与用户
    // 点选同一条 SelectionChanged → 双向绑定 → after 重建（这次重建发生在祖先容器上）的路，断在半路当场报红。
    // 边界照实说：机器注不进鼠标事件，弹层开不了，「从弹层里点条目」那一段没有覆盖；其余各步与用户路径
    // 共用同一根线（同上头 UI 动画开关那条的道理）。管线存值落在探针自己的隔离目录，不碰真实设置。
    private async Task SettingsPipelineRowAsync(SettingsPage page, Fixture fixture, int width)
    {
        var original = fixture.Settings.Mpv.Pipeline;
        var originalApi = fixture.Settings.Video.GpuApi;
        try
        {
            Require(fixture.Settings.Mpv.Backend == MpvBackendKind.BuiltInLibMpv, "管线探针假定内置后端");
            page.SelectedCategory = "视频输出";
            await LayoutAsync(page);

            // 出发前的两态要与存值对得上，否则探针照到的是别的坏处。
            var integrated = fixture.Settings.Mpv.Pipeline == VideoPipelineKind.Integrated;
            AssertGraphicsApi(page, fixture);

            // 档位次序是 Pipelines 表的次序（集成在前、独占在后），按下标挑另一档。
            var (row, combo) = PipelineRow(page);
            combo.SelectedItem = row.Choices[integrated ? 1 : 0];
            // 上级选择器保持原对象；只替换从属图形接口行，避免选择时焦点丢失和整卡闪动。
            await UntilAsync(() => fixture.Settings.Mpv.Pipeline != original);
            await LayoutSettingsAsync(page); // 重建可能带分组入场动画，与别处一样等它落定再读。
            Require(fixture.Settings.Mpv.Pipeline == (integrated ? VideoPipelineKind.Standalone : VideoPipelineKind.Integrated),
                "切管线没有保存新选择");
            AssertGraphicsApi(page, fixture);
            Require(fixture.Settings.Video.GpuApi == originalApi, "集成接口覆盖了独占接口偏好");
            AssertSettingsSettled(page);
            await SaveReturnFrameAsync(page, $"settings-pipeline-switched-{width}.png");
            await SaveProbeScreenAsync($"settings-pipeline-switched-{width}-screen.png");

            // 改为原地更新后，上级选择器应保持；接口只读／可编辑的模板仍须按条件替换。
            var (restoredRow, restoredCombo) = PipelineRow(page);
            Require(ReferenceEquals(restoredCombo, combo) && ReferenceEquals(restoredRow, row), "切管线替换了上级选择器");
            restoredCombo.SelectedItem = restoredRow.Choices[integrated ? 0 : 1];
            await UntilAsync(() => fixture.Settings.Mpv.Pipeline == original);
            await LayoutSettingsAsync(page);
            Require(fixture.Settings.Mpv.Pipeline == original, "切回原管线没有保存选择");
            AssertGraphicsApi(page, fixture);
            Require(fixture.Settings.Video.GpuApi == originalApi, "切回后丢失了原先的图形接口");
            AssertSettingsSettled(page);
            await SaveReturnFrameAsync(page, $"settings-pipeline-restored-{width}.png");
            await SaveProbeScreenAsync($"settings-pipeline-restored-{width}-screen.png");
        }
        finally
        {
            // 探针中断时的保险：存值归位，别把半截状态留给同目录后面的探针步骤。
            fixture.Settings.Mpv.Pipeline = original;
        }
    }

    private async Task SettingsVideoAvailabilityAsync(int width, bool customConfigOnly = false, bool anime4KOnly = false,
        bool svpOnly = false, bool hdrOnly = false)
    {
        using var fixture = CreateFixture();
        using var moviePilot = new MoviePilotClient(new RejectNetwork());
        var paths = CreateProbePaths($"video-settings-{width}");
        var page = CreateProbeSettingsPage(fixture, moviePilot, paths);
        using (MountProbePage(page, restoreWindow: true))
        {
            BeginSettingsFixtureVisit(page);
            ResizeInspect(width, 900);
            if (hdrOnly) await SettingsWindowsHdrAsync(page, fixture, width);
            else if (svpOnly) await SettingsSvpAsync(page, fixture, width);
            else if (anime4KOnly) await SettingsAnime4KAsync(page, fixture, width);
            else if (customConfigOnly) await SettingsCustomConfigAsync(page, fixture, width);
            else await SettingsVideoDependenciesAsync(page, fixture, width);
        }
    }

    private async Task SettingsAnime4KAsync(SettingsPage page, Fixture fixture, int width)
    {
        var shaders = fixture.Settings.Shaders;
        var original = (shaders.Enabled, shaders.ManualGroup, shaders.Gpu, shaders.AutoAnimeProfile,
            shaders.RestoreVintageSources, shaders.AutoAnime4K);
        try
        {
            shaders.Enabled = true;
            shaders.ManualGroup = "";
            shaders.Gpu = GpuTier.Low;
            shaders.AutoAnimeProfile = false;
            shaders.RestoreVintageSources = false;
            await page.ViewModel.ReloadAsync();
            // Reload replaces the row models; the matching DataTemplate is materialized on the next layout.
            // A settled transition alone does not mean that the new ComboBox exists yet.
            await LayoutSettingsAsync(page, "视频输出");
            var scroll = Descendants(page).OfType<ScrollViewer>().Single(view => view.Name == "SettingsScroll");
            await ScrollProbeAsync(scroll, scroll.ScrollableHeight);
            await LayoutAsync(page);
            var choice = page.ViewModel.Sections.Single(section => section.Title == "画质与着色器")
                .Rows.OfType<SettingChoiceRow>().Single(row => row.Label == "手动指定档位");
            await UntilAsync(() => Descendants(page).OfType<ComboBox>()
                .Any(control => AutomationProperties.GetName(control) == choice.Label));
            var combo = SettingsControl<ComboBox>(page, choice.Label);
            Require(choice.Choices.Count == 10 && combo.Items.Count == 10,
                "手动目录应为自动入口、八个原有档位和 Anime4K");
            var anime = choice.Choices.Single(item => item.Label == "Anime4K · 柔化修复");
            combo.SelectedItem = anime;
            await LayoutSettingsAsync(page);
            Require(shaders.ManualGroup == "anime4k" && ReferenceEquals(combo.SelectedItem, choice.Selected),
                "真实 ComboBox 选择 Anime4K 没有落到保存偏好");
            AssertAxes(false);
            Require(shaders.Gpu == GpuTier.Low && !shaders.AutoAnimeProfile && !shaders.RestoreVintageSources,
                "隐藏无效设置时不许改写原偏好");
            combo.SelectedItem = choice.Choices[0];
            await LayoutSettingsAsync(page);
            AssertAxes(true);
            Require(shaders.ManualGroup == "" && shaders.Gpu == GpuTier.Low
                && !shaders.AutoAnimeProfile && !shaders.RestoreVintageSources, "恢复自动后原值丢失");
            combo.SelectedItem = anime;
            await LayoutSettingsAsync(page);
            AssertAxes(false);
            shaders.Gpu = GpuTier.High;
            await page.ViewModel.ReloadAsync();
            await LayoutSettingsAsync(page, "视频输出");
            await ScrollProbeAsync(scroll, scroll.ScrollableHeight);
            await LayoutAsync(page);
            choice = page.ViewModel.Sections.Single(section => section.Title == "画质与着色器")
                .Rows.OfType<SettingChoiceRow>().Single(row => row.Label == "手动指定档位");
            Require(choice.Selected?.Label == anime.Label && shaders.ManualGroup == "anime4k",
                "换显卡档或重新加载后丢失 Anime4K 偏好");
            var row = Descendants(page).OfType<FrameworkElement>().First(element =>
                ReferenceEquals(element.DataContext, choice) && element.ActualHeight > 0);
            var position = row.TransformToVisual(scroll).TransformPoint(new Windows.Foundation.Point());
            await ScrollProbeAsync(scroll, Math.Max(0, scroll.VerticalOffset + position.Y - 240));
            await SettleAsync();
            await SaveReturnFrameAsync(page, $"settings-anime4k-{width}.png");
            await SaveProbeScreenAsync($"settings-anime4k-{width}-screen.png");

            // 「动画自动使用 Anime4K」（2026-10-27）：只在自动识别动画打开时出现，打开后显示已保存的值。
            // 固定链的手动选择把这一行藏起来，所以先把手动档位退回自动。
            shaders.ManualGroup = "";
            shaders.AutoAnimeProfile = true;
            shaders.AutoAnime4K = true;
            await page.ViewModel.ReloadAsync();
            await LayoutSettingsAsync(page, "视频输出");
            await ScrollProbeAsync(scroll, scroll.ScrollableHeight);
            await LayoutAsync(page);
            var autoRow = page.ViewModel.Sections.Single(section => section.Title == "画质与着色器")
                .Rows.OfType<SettingToggleRow>().SingleOrDefault(row => row.Label == "动画自动使用 Anime4K");
            Require(autoRow is not null && autoRow.IsOn, "自动识别动画打开后应出现 Anime4K 自动行并显示已保存的值");
            var autoSwitch = Descendants(page).OfType<ToggleSwitch>()
                .SingleOrDefault(control => AutomationProperties.GetName(control) == "动画自动使用 Anime4K");
            Require(autoSwitch is not null && autoSwitch.IsOn, "真实开关未按预期出现或状态不对");
            await SaveReturnFrameAsync(page, $"settings-anime4k-auto-{width}.png");
            await SaveProbeScreenAsync($"settings-anime4k-auto-{width}-screen.png");
        }
        finally
        {
            (shaders.Enabled, shaders.ManualGroup, shaders.Gpu, shaders.AutoAnimeProfile,
                shaders.RestoreVintageSources, shaders.AutoAnime4K) = original;
            await page.ViewModel.ReloadAsync();
            await WaitForSettingsSettledAsync(page);
        }

        void AssertAxes(bool present)
        {
            var rows = page.ViewModel.Sections.Single(section => section.Title == "画质与着色器").Rows;
            Require(rows.Count == (present ? 7 : 4), "固定链只保留画质预设、总开关、恢复入口和 8K 保护");
            foreach (var label in new[] { "显卡档位", "自动识别动画", "老片源修复" })
            {
                Require(rows.Any(row => row.Label == label) == present, label + " 数据显隐错误");
                Require(Descendants(page).OfType<Control>().Any(control => AutomationProperties.GetName(control) == label) == present,
                    label + " 真实控件显隐错误");
            }
        }
    }

    private async Task SettingsVideoDependenciesAsync(SettingsPage page, Fixture fixture, int width)
    {
        var video = fixture.Settings.Video;
        var mpv = fixture.Settings.Mpv;
        var original = (video.VideoSync, video.Interpolation, video.Tscale, video.HighFrameRateAudioSync,
            video.HighRefreshRateLimitHz, video.Dither, video.DitherDepth, video.Deband, video.DebandStrength,
            video.QualityPreset, video.GpuApi, video.Renderer, mpv.Backend, mpv.Pipeline,
            mpv.ExecutablePath, mpv.EnableIpc);
        const string fallback = "高帧率或高刷新率时使用音频同步";
        const string threshold = "音频同步回退阈值（Hz）";
        try
        {
            video.VideoSync = "display-resample";
            video.Interpolation = true;
            video.Tscale = "bicubic";
            video.HighFrameRateAudioSync = true;
            video.HighRefreshRateLimitHz = 144;
            video.Dither = "fruit";
            video.DitherDepth = "10";
            video.Deband = "yes";
            video.DebandStrength = "high";
            video.QualityPreset = "default";
            video.GpuApi = "opengl";
            await page.ViewModel.ReloadAsync();
            await CheckSettingsLayoutAsync(page, "视频输出");
            AssertGraphicsApi(page, fixture);
            AssertInterpolation("bicubic");
            AssertRow(threshold, true);
            AssertRow("抖动目标位深", true);
            AssertRow("去色带强度", true);

            foreach (var kernel in new[] { "oversample", "mitchell", "bicubic" })
            {
                await PickAsync("插值", MpvOutputOptions.InterpolationKernels, kernel);
                AssertInterpolation(kernel);
                Require(video.Interpolation && video.Tscale == kernel, "插值算法选择没有保存");
            }
            // 选择后重建基础卡，截图和断言必须重新取得当前控件。
            var interpolationCombo = SettingsControl<ComboBox>(page, "插值");
            var topMost = _window!.TopMost;
            try
            {
                // Raise the host before opening the popup; raising it afterwards can cover the dropdown.
                _window.TopMost = true;
                interpolationCombo.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.5 });
                await CheckSettingsLayoutAsync(page);
                interpolationCombo.IsDropDownOpen = true;
                await CheckSettingsLayoutAsync(page);
                Require(interpolationCombo.IsDropDownOpen, "插值下拉没有展开");
                await CompositionPlaybackProbe.SaveScreenAsync(_window,
                    Path.Combine(_options.Paths.LogDirectory, $"settings-video-interpolation-{width}-screen.png"));
            }
            finally
            {
                interpolationCombo.IsDropDownOpen = false;
                _window.TopMost = topMost;
            }

            await PickAsync("视频同步", MpvOutputOptions.VideoSync, "audio");
            AssertInterpolation("no", readOnly: true);
            AssertRow(fallback, false);
            AssertRow(threshold, false);
            Require(video.Interpolation && video.Tscale == "bicubic" && video.HighRefreshRateLimitHz == 144,
                "音频同步清空了插值或回退偏好");
            await CaptureAsync("audio");

            await PickAsync("视频同步", MpvOutputOptions.VideoSync, "display-resample");
            AssertInterpolation("bicubic");
            AssertRow(threshold, true);
            await PickLabelAsync("插值", "关闭");
            AssertInterpolation("no");
            Require(!video.Interpolation && video.Tscale == "bicubic", "关闭插值没有停用开关或清空了算法偏好");
            Require(Rows().Single(row => row.Label == "视频同步").Note.Contains("插值关闭"), "关闭插值后同步说明没有更新");
            AssertRow(fallback, true); // 显示同步本身也需要回退开关。
            await ToggleAsync(fallback);
            AssertRow(threshold, false);
            await ToggleAsync(fallback);
            AssertRow(threshold, true);
            await PickAsync("视频同步", MpvOutputOptions.VideoSync, "");
            AssertInterpolation("no");
            AssertRow(fallback, false); // 自动 + 无插值实际使用音频同步。
            await CaptureAsync("interpolation-off");
            await PickAsync("视频同步", MpvOutputOptions.VideoSync, "audio");
            AssertInterpolation("no", readOnly: true);
            await PickAsync("视频同步", MpvOutputOptions.VideoSync, "");
            AssertInterpolation("no");
            Require(!video.Interpolation && video.Tscale == "bicubic", "切换同步模式意外开启插值或清空算法偏好");
            await PickAsync("插值", MpvOutputOptions.InterpolationKernels, "bicubic");
            AssertInterpolation("bicubic");
            AssertRow(fallback, true);
            AssertRow(threshold, true);
            Require(video.Tscale == "bicubic" && video.HighRefreshRateLimitHz == 144, "恢复后插值参数丢失");

            var number = SettingsControl<NumberBox>(page, threshold);
            number.Value = 165;
            Require(video.HighRefreshRateLimitHz == 165 && Rows().Single(row => row.Label == "视频同步").Note.Contains("165 Hz"),
                "回退阈值没有保存或同步说明没有更新");

            await PickAsync("抖动", MpvOutputOptions.Dithers, "no");
            await PickAsync("去色带", MpvOutputOptions.DebandModes, "no");
            AssertRow("抖动目标位深", false);
            AssertRow("去色带强度", false);
            await CaptureAsync("effects-hidden");
            await PickAsync("去色带", MpvOutputOptions.DebandModes, "");
            AssertRow("去色带强度", false);
            await PickAsync("抖动", MpvOutputOptions.Dithers, "fruit");
            await PickAsync("去色带", MpvOutputOptions.DebandModes, "auto");
            AssertRow("抖动目标位深", true);
            AssertRow("去色带强度", true);
            Require(video.DitherDepth == "10" && video.DebandStrength == "high", "恢复后抖动或去色带偏好丢失");
            await CaptureAsync("restored");

            await PickAsync("抖动", MpvOutputOptions.Dithers, "");
            await PickAsync("画质预设", MpvOutputOptions.QualityPresets, "fast");
            AssertRow("抖动目标位深", false);
            await PickAsync("画质预设", MpvOutputOptions.QualityPresets, "default");
            AssertRow("抖动目标位深", true);

            await CheckSettingsLayoutAsync(page, "播放器");
            await PickLabelAsync("播放后端", "外部 mpv.exe（独立窗口）");
            // 外置两行并回播放器卡后随值进出：外部后端当场在场，路径与 IPC 偏好不因重建而动。
            AssertExternalRows(true);
            await SaveReturnFrameAsync(page, $"settings-player-external-{width}.png");
            await CheckSettingsLayoutAsync(page, "视频输出");
            AssertRow("渲染管线", false);
            AssertRow("视频渲染", true);
            AssertGraphicsApi(page, fixture);
            await PickAsync("视频渲染", MpvOutputOptions.Renderers, "gpu");
            foreach (var label in new[] { "视频同步", "硬件解码", "反交错", "色彩范围", "插值", "抖动", "去色带" })
                AssertRow(label, true);
            await CaptureAsync("external");
            await CheckSettingsLayoutAsync(page, "播放器");
            await PickLabelAsync("播放后端", "内置播放器（libmpv）");
            AssertExternalRows(false);
            await CheckSettingsLayoutAsync(page, "视频输出");
            AssertRow("渲染管线", true);
            AssertRow("视频渲染", false);
            Require(video.GpuApi == "opengl" && mpv.Pipeline == original.Pipeline, "切后端丢失了接口或管线偏好");
            AssertGraphicsApi(page, fixture);

            // 导入/恢复默认共用 ReloadAsync；重新装载后仍按保存的条件构造行。
            await PickAsync("视频同步", MpvOutputOptions.VideoSync, "audio");
            await page.ViewModel.ReloadAsync();
            await CheckSettingsLayoutAsync(page);
            AssertInterpolation("no", readOnly: true);
            AssertRow(fallback, false);
            await PickAsync("视频同步", MpvOutputOptions.VideoSync, "display-vdrop");
            AssertInterpolation("bicubic");
            Require(video.Interpolation && video.Tscale == "bicubic", "重新加载后插值偏好丢失");
        }
        finally
        {
            (video.VideoSync, video.Interpolation, video.Tscale, video.HighFrameRateAudioSync,
                video.HighRefreshRateLimitHz, video.Dither, video.DitherDepth, video.Deband, video.DebandStrength,
                video.QualityPreset, video.GpuApi, video.Renderer, mpv.Backend, mpv.Pipeline,
                mpv.ExecutablePath, mpv.EnableIpc) = original;
            await page.ViewModel.ReloadAsync();
            await CheckSettingsLayoutAsync(page);
        }

        IEnumerable<SettingRow> Rows() => page.ViewModel.Sections.Where(section => section.Category == "视频输出")
            .SelectMany(section => section.Rows);
        void AssertInterpolation(string value, bool readOnly = false)
        {
            AssertRow("插值", true);
            AssertRow("启用插值", false);
            AssertRow("插值算法", false);
            var row = Rows().Single(candidate => candidate.Label == "插值");
            var combo = Descendants(page).OfType<ComboBox>()
                .SingleOrDefault(control => AutomationProperties.GetName(control) == "插值");
            if (readOnly)
            {
                Require(combo is null && row is SettingFactRow { Value: "关闭", ActionVisibility: Visibility.Collapsed }
                    && Descendants(page).OfType<FrameworkElement>().Any(element => ReferenceEquals(element.DataContext, row)
                        && Descendants(element).OfType<TextBlock>().Any(text => text.Text == "关闭")),
                    "音频同步下必须保留插值只读关闭文字，不能保留下拉框");
            }
            else
            {
                var expected = new[] { "关闭" }.Concat(MpvOutputOptions.InterpolationKernels.Select(kernel => kernel.Label));
                Require(row is SettingChoiceRow choice && choice.Choices.Select(item => item.Label).SequenceEqual(expected)
                    && combo is { IsEnabled: true } && combo.Items.Count == 4
                    && ReferenceEquals(combo.SelectedItem, choice.Selected)
                    && choice.Selected?.Label == (value == "no" ? "关闭" : MpvOutputOptions.Describe(MpvOutputOptions.InterpolationKernels, value)),
                    "插值必须显示关闭及三种算法，并选中当前值");
            }
        }
        // 外置两行（mpv.exe 路径 / 启用 IPC 进度通道）并回播放器卡、随播放后端进出：数据行、真实行和
        // 可聚焦控件三头都要对上；收起时不得动路径与 IPC 偏好（隐藏不清空偏好）。
        void AssertExternalRows(bool present)
        {
            var rows = page.ViewModel.Sections.Where(section => section.Category == "播放器")
                .SelectMany(section => section.Rows).ToList();
            Require(page.ViewModel.Sections.Count(section => section.Title == "播放器") == 1
                && page.ViewModel.Sections.All(section => section.Title != "外置播放器"),
                "外置播放器分区没有并回唯一的播放器卡");
            Require(rows.Any(row => row.Label == "mpv.exe 路径") == present
                && rows.Any(row => row.Label == "启用 IPC 进度通道") == present,
                "外置两行的数据行显隐错误");
            Require(Descendants(page).OfType<TextBlock>().Any(text => text.Text == "mpv.exe 路径") == present
                && Descendants(page).OfType<TextBlock>().Any(text => text.Text == "启用 IPC 进度通道") == present,
                "外置两行的真实行显隐错误");
            if (!present)
            {
                Require(!Descendants(page).OfType<Control>().Any(control =>
                    AutomationProperties.GetName(control) is "mpv.exe 路径" or "启用 IPC 进度通道"),
                    "外置两行隐藏后仍留有可聚焦控件");
                Require(mpv.ExecutablePath == original.ExecutablePath && mpv.EnableIpc == original.EnableIpc,
                    "隐藏外置两行动了路径或 IPC 偏好");
            }
        }
        void AssertRow(string label, bool present)
        {
            Require(Rows().Any(row => row.Label == label) == present, $"{label} 的数据行显隐错误");
            Require(Descendants(page).OfType<TextBlock>().Any(text => text.Text == label) == present,
                $"{label} 的真实行显隐错误");
            if (!present)
                Require(!Descendants(page).OfType<Control>().Any(control => AutomationProperties.GetName(control) == label),
                    $"{label} 隐藏后仍留有可聚焦控件");
        }
        async Task PickLabelAsync(string label, string choice)
        {
            await PickSettingAsync(page, label, choice);
            AssertSettingsSettled(page);
        }
        Task PickAsync(string label, IReadOnlyList<MpvChoice> choices, string value) =>
            PickLabelAsync(label, MpvOutputOptions.Describe(choices, value));
        async Task ToggleAsync(string label)
        {
            var toggle = SettingsControl<ToggleSwitch>(page, label);
            var peer = new ToggleSwitchAutomationPeer(toggle);
            ((IToggleProvider)peer.GetPattern(PatternInterface.Toggle)).Toggle();
            await CheckSettingsLayoutAsync(page);
        }
        async Task CaptureAsync(string state)
        {
            var scroll = Descendants(page).OfType<ScrollViewer>().Single(view => view.Name == "SettingsScroll");
            foreach (var offset in new[] { 0d, 650d })
            {
                scroll.ChangeView(0, offset, null, disableAnimation: true);
                await LayoutAsync(page);
                await SaveProbeScreenAsync($"settings-video-{state}-{width}-{offset:0}-screen.png");
            }
            scroll.ChangeView(0, 0, null, disableAnimation: true);
        }
    }

    private static (SettingChoiceRow Row, ComboBox Combo) PipelineRow(SettingsPage page)
    {
        var row = page.ViewModel.Sections.First(section => section.Title == "基础输出").Rows
            .OfType<SettingChoiceRow>().Single(candidate => candidate.Label == "渲染管线");
        var combo = SettingsControl<ComboBox>(page, "渲染管线");
        return (row, combo);
    }

    private async Task SettingsMoviePilotAniBtAsync()
    {
        using var fixture = CreateFixture();
        using var moviePilot = new MoviePilotClient(new RejectNetwork());
        var paths = CreateProbePaths("settings-mp-anibt");
        fixture.Settings.MoviePilot.Enabled = true;
        fixture.Settings.MoviePilot.AniBtEnabled = true;
        var page = await LoadProbeSettingsAsync(fixture, moviePilot, paths);
        _root.Children.Add(page);
        try
        {
            BeginSettingsFixtureVisit(page);
            page.SelectedCategory = "MoviePilot";
            await LayoutAsync(page);
            await UntilAsync(() => page.IsLoaded);
            var enabled = SettingsControl<ToggleSwitch>(page, "MoviePilot 连接");
            var aniBt = SettingsControl<ToggleSwitch>(page, "显示 AniBT 入口");
            Require(AutomationProperties.GetAutomationId(aniBt) == "MoviePilotAniBtToggle",
                "AniBT 设置开关没有稳定的自动化定位句柄");
            var aniBtSection = (StackPanel)VisualTreeHelper.GetParent(aniBt);
            Require(enabled.IsOn && aniBtSection.Visibility == Visibility.Visible, "MoviePilot 启用时 AniBT 开关没有显示");
            await LayoutAsync(page);
            await SaveSettledFrameAsync(page, "settings-mp-anibt-on-render.png");
            var peer = new ToggleSwitchAutomationPeer(enabled);
            ((IToggleProvider)peer.GetPattern(PatternInterface.Toggle)).Toggle();
            await UntilAsync(() => !enabled.IsOn);
            Require(!fixture.Settings.MoviePilot.Enabled, "关闭 MoviePilot 没有写入设置");
            Require(aniBtSection.Visibility == Visibility.Visible, "关闭 MoviePilot 后仍需能控制 AniBT 番剧日历");
            await LayoutAsync(page);
            await SaveSettledFrameAsync(page, "settings-mp-anibt-off-render.png");
            ((IToggleProvider)new ToggleSwitchAutomationPeer(aniBt).GetPattern(PatternInterface.Toggle)).Toggle();
            await UntilAsync(() => !aniBt.IsOn && !fixture.Settings.MoviePilot.AniBtEnabled);
            Require(aniBt.IsOn == false && !fixture.Settings.MoviePilot.AniBtEnabled, "关闭 AniBT 没有写入设置");
        }
        finally { _root.Children.Remove(page); }
    }

    private static void AssertGraphicsApi(SettingsPage page, Fixture fixture)
    {
        var integrated = fixture.Settings.Mpv.Backend == MpvBackendKind.BuiltInLibMpv
            && fixture.Settings.Mpv.Pipeline == VideoPipelineKind.Integrated;
        var row = page.ViewModel.Sections.First(section => section.Title == "基础输出").Rows
            .Single(candidate => candidate.Label == "图形接口");
        var combo = Descendants(page).OfType<ComboBox>()
            .SingleOrDefault(control => AutomationProperties.GetName(control) == "图形接口");
        if (integrated)
            Require(combo is null && row is SettingFactRow { Value: "Direct3D 11（D3D11）", ActionVisibility: Visibility.Collapsed }
                && Descendants(page).OfType<TextBlock>().Any(text => text.Text == "Direct3D 11（D3D11）"),
                "集成模式必须显示 D3D11 只读文字，不能保留下拉框");
        else
            Require(row is SettingChoiceRow choice && combo is { IsEnabled: true }
                && ReferenceEquals(combo.SelectedItem, choice.Selected)
                && choice.Selected?.Label == MpvOutputOptions.Describe(MpvOutputOptions.GpuApis, fixture.Settings.Video.GpuApi),
                "独占模式没有恢复保存的图形接口");
    }
}
