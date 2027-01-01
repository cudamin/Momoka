using System.Reflection;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Shell.Views;
using Momoka.Theming;

namespace Momoka.Tests;

internal static class SettingsHiddenLifetimeTests
{
    public static void Register()
    {
        foreach (var hide in new[] { "显式Hide", "标题栏X" })
        {
            TestHarness.Test($"R-026 {hide}后同服切B不重建原生偏好页也不GET", () => HiddenSwitch(hide));
            TestHarness.Test($"R-026 {hide}前已排队来源回调在隐藏后拒绝", () => QueuedThenHidden(hide));
            TestHarness.Test($"R-026 {hide}中管理目录await回来不换分组源", () => AwaitThenHidden(hide));
            TestHarness.Test($"R-026 {hide}中真实偏好读取await取消后不读第二接口", () => NativeAwaitThenHidden(hide));
            TestHarness.Test($"R-026 {hide}→重开恢复订阅和B读取并保草稿集合", () => Reopen(hide));
            TestHarness.Test($"R-026 {hide}前旧队列不能穿过重开活动期", () => QueuedThenReopened(hide));
            TestHarness.Test($"界面{hide}取消配色草稿，重开保留高级分组和深浅偏好并跟随系统切换", () => ReopenAppearance(hide));
        }
        TestHarness.Test("R-026 显式内嵌设置页离页后来源通知无GET", ExplicitPageLeave);
        TestHarness.Test("R-026 注销Release结束订阅与在飞回调", SignOutRelease);
        TestHarness.Test("R-026 同服A/B切换在可见期正常重建真实偏好页", VisibleSwitch);
        TestHarness.Test("飞牛媒体库设置按指定服务器直达，切走再返回不重复打开该库", OpenLibraryBySource);
        TestHarness.Test("飞牛原生页拒绝错页参数和失效来源，离页取消后重入不接收旧账号结果", NativeReentry);
        foreach (var kind in new[] { MediaServerKind.FnNas, MediaServerKind.Emby, MediaServerKind.Jellyfin, MediaServerKind.Plex })
            TestHarness.Test($"原生设置路由按来源能力分流，拒绝同名或未知项 {kind}", () => NativeRoutes(kind));
        TestHarness.Test("R-026 隐藏后SelectedCategory通知不启动内嵌页", HiddenSelection);
        TestHarness.Test("R-026 Hide与X重复收起只发送一次Hidden", HideParity);
        TestHarness.Test("R-026 真Close也先释放订阅与目录活动期", RealClose);
        TestHarness.Test("设置窗显现前清理旧关闭悬停而不移动光标", CaptionPointerReset);
        TestHarness.Test("设置窗口每次显现都提到主窗口前面", ShowRaisesAboveMainWindow);
        TestHarness.Test("收起后排队的那一拍不再激活设置窗口", HideCancelsQueuedRaise);
        TestHarness.Test("快捷键切换至界面再重开，保留分类、搜索和快进从属行", ReopenShortcutFilter);
        foreach (var path in new[] { "Hide", "标题栏X", "离页", "Release", "Close" })
            TestHarness.Test($"设置在{path}时取消搜索定位，跨卡取消颜色草稿且不保存", () => CancelAppearance(path));
    }

    private static void NativeRoutes(MediaServerKind kind)
    {
        using var context = new FixtureContext();
        using var fixture = new LifetimeFixture(kind);
        var page = fixture.NewCachedPage("主页");
        context.Await(fixture.Refresh());
        Assert.Equal(kind, page.ViewModel.SelectedServerKind);
        var before = fixture.Reads.TotalReads;
        foreach (var (label, type) in new[]
        {
            ("媒体库", typeof(FnNasLibrariesPage)), ("用户", typeof(FnNasUsersPage)),
            ("设置", typeof(FnNasSettingsPage)), ("任务计划", typeof(FnNasTasksPage)),
            ("播放偏好", typeof(FnNasPreferencesPage)), ("修改密码", typeof(FnNasPasswordPage))
        })
            Assert.Equal(kind == MediaServerKind.FnNas ? type : null, page.NativeSettingsPage(label), label);
        foreach (var name in new[] { "外观", "服务器", "诊断", " 媒体库", "任务计划 ", "未知", "" })
            Assert.Null(page.NativeSettingsPage(name));
        Assert.Equal(before, fixture.Reads.TotalReads);
        Assert.Equal(0, fixture.Settings.Writes);
        page.Release();
    }

    private static void NativeReentry()
    {
        using var context = new FixtureContext();
        using var fixture = new LifetimeFixture(MediaServerKind.FnNas, false);
        var a = fixture.Source("a");
        var b = fixture.Add("server", "b", MediaServerKind.FnNas, false);
        var page = new FnNasPreferencesPage();
        var model = page.ViewModel.Inner;
        bool CanSave() => ShellRuntime.Current.Get<bool>(model, "CanSave");
        page.Enter(new FnNasPageRequest(typeof(FnNasPasswordPage), fixture.Services, a.Key));
        Assert.Null(page.NavigationRequest);
        Assert.Equal(0, fixture.Reads.TotalReads);
        page.Enter(new FnNasPageRequest(typeof(FnNasPreferencesPage), fixture.Services, "retired"));
        context.Await(page.ViewModel.LastRead!);
        Assert.False(page.IsCurrentSession || CanSave());
        Assert.Equal(0, fixture.Reads.TotalReads);
        page.Leave();

        var pending = fixture.Reads.HoldUser("b");
        var first = new FnNasPageRequest(typeof(FnNasPreferencesPage), fixture.Services, b.Key);
        page.Enter(first);
        page.RaiseLoaded();
        context.PumpUntil(() => fixture.Reads.Started(pending));
        var old = page.ViewModel.LastRead!;
        Assert.True(ReferenceEquals(first, page.NavigationRequest));
        Assert.Equal(b.Key, page.SourceKey);
        Assert.True(page.IsCurrentSession && !CanSave());
        page.Enter(new FnNasPageRequest(typeof(FnNasLibrariesPage), fixture.Services, a.Key, "not-for-preferences"));
        Assert.True(ReferenceEquals(first, page.NavigationRequest) && ReferenceEquals(old, page.ViewModel.LastRead));
        Assert.Equal(1, fixture.Reads.PreferenceReads);
        page.Leave();
        page.RaiseUnloaded();
        page.Release();
        Assert.False(CanSave());

        var next = new FnNasPageRequest(typeof(FnNasPreferencesPage), fixture.Services, a.Key);
        page.Enter(next);
        page.RaiseLoaded();
        context.Await(page.ViewModel.LastRead!);
        Assert.True(CanSave() && page.IsCurrentSession);
        Assert.Equal(3, fixture.Reads.PreferenceReads);
        pending.Reply.TrySetResult(FakeReads.Json("""{"code":0,"data":{"lan":"stale","audio_lan":"stale"}}"""));
        context.Await(old);
        Assert.Equal("en", ShellRuntime.Current.Get<string>(model, "SubtitleLanguage"));
        Assert.Equal("zh", ShellRuntime.Current.Get<string>(model, "AudioLanguage"));
        Assert.Equal(a.Key, page.SourceKey);
        Assert.True(ReferenceEquals(next, page.NavigationRequest) && CanSave());
        Assert.Equal(3, fixture.Reads.TotalReads);
        page.RaiseUnloaded();
        Assert.False(CanSave());
        page.Release();
        Assert.Equal(0, fixture.Settings.Writes);
    }

    private static void OpenLibraryBySource()
    {
        using var context = new FixtureContext();
        using var fixture = new LifetimeFixture(MediaServerKind.FnNas);
        var second = fixture.Add("server-b", "b", MediaServerKind.FnNas);
        var page = fixture.NewCachedPage("主页");
        var window = new SettingsWindow(page);
        window.Show(new SettingsRequest(fixture.Services, "媒体库") { SourceKey = second.Key, FnNasLibraryId = "library-b" });
        context.Await(page.RefreshForFixture());
        Assert.Equal(1, page.HostedFrame.Navigations);
        Assert.True(page.HostedFrame.Content is FnNasLibrariesPage { Request: { LibraryId: "library-b" } });
        Assert.Equal(second.Key, ((FnNasLibrariesPage)page.HostedFrame.Content!).Request!.SourceKey);

        var category = page.ViewModel.SelectedCategory;
        page.ViewModel.SelectedCategory = "主页";
        page.ViewModel.SelectedCategory = category;
        Assert.Equal(2, page.HostedFrame.Navigations);
        Assert.True(page.HostedFrame.Content is FnNasLibrariesPage { Request: { LibraryId: null } });
        Assert.Equal(second.Key, ((FnNasLibrariesPage)page.HostedFrame.Content!).Request!.SourceKey);
        page.Release();
    }

    private static void CancelAppearance(string path)
    {
        using var context = new FixtureContext();
        using var fixture = new LifetimeFixture();
        var page = fixture.NewCachedPage("主页");
        var window = new SettingsWindow(page);
        window.Show(new SettingsRequest(fixture.Services, "主页"));
        var draft = ShellRuntime.Current.List(fixture.Vm, "Sections")[0]!;
        var text = ShellRuntime.Current.List(draft, "Rows")[0]!;
        var colors = new AppearanceColorFixture(fixture.Vm);
        page.PendingSearchForContract = true;
        switch (path)
        {
            case "Hide": window.Hide(); break;
            case "标题栏X": Assert.True(window.BoundaryWindow.RaiseClosing().Cancel); break;
            case "离页": page.Leave(); break;
            case "Release": page.Release(); break;
            case "Close": window.Close(); break;
            default: throw new AssertionException("未知释放入口");
        }
        Assert.False(page.PendingSearchForContract, $"{path} 后仍保留上轮搜索定位");
        colors.AssertCancelled();
        page.Release();
        colors.AssertCancelled();
        Assert.Equal("尚未输完", ShellRuntime.Current.Get<string>(text, "Text"), "取消颜色不清除文字草稿");
        Assert.Equal(0, fixture.Settings.Writes);
    }

    private static void ReopenAppearance(string path)
    {
        using var context = new FixtureContext();
        using var fixture = new LifetimeFixture();
        var runtime = ShellRuntime.Current;
        var page = fixture.NewCachedPage("界面");
        var window = new SettingsWindow(page);
        var ui = fixture.Settings.Settings.Ui;
        ui.AppearanceMode = UiThemes.ModeSystem;
        var saved = ui.Appearance = new UiAppearance
        {
            SeparateModes = true,
            Light = new() { Accent = "#124578", FontSize = 13, FontFamily = "Segoe UI" },
            Dark = new() { Accent = "#ABCDEF", FontSize = 18, FontFamily = "Arial" }
        };
        // 不初始化 ThemeHost，只有系统深浅读数和向窗口应用的回调在边界替换。
        var dark = false;
        var appearance = runtime.New("AppearanceSettings", ui, (Action)fixture.Settings.Save,
            (Action<UiSettings>)(_ => throw new AssertionException("重开不应再次应用主题")), (Func<bool>)(() => dark));
        fixture.Vm.GetType().GetField("_appearance", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(fixture.Vm, appearance);
        var colors = runtime.List(appearance, "Colors");
        var accent = colors.Cast<object>().Single(row => runtime.Get<string>(row, "Label") == "强调色");
        var advanced = runtime.Get<object>(appearance, "Advanced");
        var sections = runtime.List(fixture.Vm, "Sections");
        sections.Add(runtime.New("SettingSection", "界面", "界面", "", colors));
        sections.Add(advanced);
        object Row(string name) => runtime.List(advanced, "Rows").Cast<object>().Single(row => runtime.Get<string>(row, "Label") == name);
        var size = Row("界面基础字号");
        var font = Row("界面字体");

        window.Show(new SettingsRequest(fixture.Services, "界面"));
        context.Await(page.RefreshForFixture());
        Assert.Equal("高级", runtime.Get<string>(advanced, "Title"));
        Assert.Equal("Visible", runtime.Get<object>(advanced, "HeadingVisibility").ToString());
        Assert.True(runtime.Get<bool>(advanced, "IsVisible"));
        Assert.Equal(13d, runtime.Get<double>(size, "Value"));
        Assert.Equal("Segoe UI", runtime.Get<string>(font, "BoxText"));
        runtime.Invoke(accent, "BeginEdit");
        runtime.Set(accent, "Color", "#112233");
        Assert.True(runtime.Get<bool>(accent, "IsEditing"));
        var updates = page.MotionUpdates;
        HomeMotion.Raise();
        Assert.Equal(updates + 1, page.MotionUpdates);
        Hide(window, path);
        HomeMotion.Raise();
        Assert.Equal(updates + 1, page.MotionUpdates);
        Assert.False(runtime.Get<bool>(accent, "IsEditing"));
        Assert.Equal(saved.Light!.Accent, runtime.Get<string>(accent, "Color"));

        dark = true;
        window.Show(new SettingsRequest(fixture.Services));
        context.Await(page.RefreshForFixture());
        updates = page.MotionUpdates;
        HomeMotion.Raise();
        Assert.Equal(updates + 1, page.MotionUpdates);
        Assert.Equal("界面", page.ViewModel.SelectedCategory);
        Assert.True(ReferenceEquals(advanced, runtime.List(fixture.Vm, "Sections")[^1]));
        Assert.Equal("Visible", runtime.Get<object>(advanced, "HeadingVisibility").ToString());
        Assert.True(ReferenceEquals(size, Row("界面基础字号")) && ReferenceEquals(font, Row("界面字体")));
        Assert.True(runtime.Get<bool>(advanced, "IsVisible"));
        Assert.Equal(18d, runtime.Get<double>(size, "Value"));
        Assert.Equal("Arial", runtime.Get<string>(font, "BoxText"));
        Assert.Equal(saved.Dark!.Accent, runtime.Get<string>(accent, "Color"));
        Assert.False((bool)runtime.Invoke(accent, "CommitEdit")!, "迟到的完成不能把浅色草稿写入深色");
        window.Close();
        Assert.Equal(UiThemes.ModeSystem, ui.AppearanceMode);
        Assert.Equal(saved, ui.Appearance);
        Assert.Equal(0, fixture.Settings.Writes);
    }

    private static void ReopenShortcutFilter()
    {
        using var context = new FixtureContext();
        using var fixture = new LifetimeFixture();
        var runtime = ShellRuntime.Current;
        var page = fixture.NewCachedPage("快捷键");
        var window = new SettingsWindow(page);
        var sections = (IEnumerable<object>)runtime.Invoke(fixture.Vm, "ShortcutSections")!;
        foreach (var section in sections) runtime.List(fixture.Vm, "Sections").Add(section);
        window.Show(new SettingsRequest(fixture.Services, "快捷键"));
        context.Await(page.RefreshForFixture());
        const string group = "播放与进度";
        const string query = "长按快进倍速";
        object Filter() => runtime.List(fixture.Vm, "ShortcutFilters").Cast<object>().Single(item => runtime.Get<string>(item, "Key") == group);
        runtime.Set(Filter(), "Checked", true);
        runtime.Set(fixture.Vm, "ShortcutSearchQuery", query);
        var progress = sections.Single(section => runtime.Get<string>(section, "Title") == group);
        var results = runtime.List(progress, "Rows");
        Assert.Equal(3, results.Count);
        var action = results[0]!;
        Assert.Equal("seek-forward", runtime.Get<string>(action, "Id"));
        page.ViewModel.SelectedCategory = "界面";
        Assert.False(runtime.Get<bool>(progress, "IsVisible"));
        window.Hide();
        window.Show(new SettingsRequest(fixture.Services, "快捷键"));
        context.Await(page.RefreshForFixture());
        Assert.True(runtime.Get<bool>(progress, "IsVisible"));
        Assert.True(runtime.Get<bool>(Filter(), "IsSelected"));
        Assert.Equal(query, runtime.Get<string>(fixture.Vm, "ShortcutSearchQuery"));
        Assert.True(ReferenceEquals(results, runtime.List(progress, "Rows")));
        Assert.Equal(3, results.Count);
        Assert.True(ReferenceEquals(action, results[0]));
        Assert.Equal("快进跨度（秒）", runtime.Get<string>(results[1]!, "Label"));
        Assert.Equal(query, runtime.Get<string>(results[2]!, "Label"));
        window.Close();
        Assert.Equal(0, fixture.Settings.Writes);
    }

    private static void CaptionPointerReset()
    {
        using var context = new FixtureContext();
        using var fixture = new LifetimeFixture();
        var page = fixture.NewCachedPage("主页");
        var window = new SettingsWindow(page);
        Momoka.Shell.Interop.Native.Events.Clear();
        window.Show(new SettingsRequest(fixture.Services, "主页"));
        Assert.True(Momoka.Shell.Interop.Native.Events.SequenceEqual(
                new[] { "move:160:0:2818035", "activate", "z-top" }),
            "显现前应以HTNOWHERE清旧悬停，随后激活并提到主窗口前面，且保留负数屏幕坐标的低16位");

        // 这一拍之后还有一次同样的「激活 + 提到最前」：Click 返回时主窗口会把前台收回去，见 Show 的注释。
        window.BoundaryDispatcherQueue.Drain();
        Assert.True(Momoka.Shell.Interop.Native.Events.SequenceEqual(
                new[] { "move:160:0:2818035", "activate", "z-top", "activate", "z-top" }),
            "输入处理之后的下一拍没有再次把设置窗口提到主窗口前面");
    }

    /// <summary>
    /// 2026-11-14 用户报「点完设置会自动跑到主窗口后面，再点一次设置也不会跑到前面」。WinUI 3 的
    /// Window.Activate 对已经看得见的窗口只 SetActiveWindow、不改 z 序，所以每次 Show 都要自己把窗口
    /// 提到最前 —— 首开、隐藏后重开、已经开着再点设置，三条路都得走到。2026-11-15 用户再报同一条：
    /// 第一次提上去之后，Click 返回时主窗口又把前台收回去，所以每一趟 Show 都在下一拍再提一次。
    /// </summary>
    private static void ShowRaisesAboveMainWindow()
    {
        using var context = new FixtureContext();
        using var fixture = new LifetimeFixture();
        var page = fixture.NewCachedPage("主页");
        var window = new SettingsWindow(page);

        window.Show(new SettingsRequest(fixture.Services, "主页"));
        Assert.Equal(1, window.BoundaryWindow.MovedToTop, "首开没有把设置窗口提到主窗口前面");
        window.BoundaryDispatcherQueue.Drain();
        Assert.Equal(2, window.BoundaryWindow.MovedToTop, "首开在输入处理之后没有再次提到主窗口前面");

        window.Hide();
        window.Show(new SettingsRequest(fixture.Services, "主页"));
        Assert.Equal(3, window.BoundaryWindow.MovedToTop, "隐藏后重开没有把设置窗口提到主窗口前面");
        window.BoundaryDispatcherQueue.Drain();
        Assert.Equal(4, window.BoundaryWindow.MovedToTop, "隐藏后重开在输入处理之后没有再次提到主窗口前面");

        // 窗口还开着的时候再按一次设置：Activate 对可见窗口不动 z 序，这一路只能靠显式提到最前。
        window.Show(new SettingsRequest(fixture.Services, "主页"));
        Assert.Equal(5, window.BoundaryWindow.MovedToTop, "设置窗已开着时再按设置没有把它提到主窗口前面");
        window.BoundaryDispatcherQueue.Drain();
        Assert.Equal(6, window.BoundaryWindow.MovedToTop, "设置窗已开着时再按设置在输入处理之后没有再次提到最前");

        page.Release();
    }

    /// <summary>
    /// 收起（X / Hide / Close）之后，排队那一拍不能再把窗口激活回来：那会让一个已经离屏的窗口抢前台，
    /// 也会在退出登录的收尾里把焦点从主窗口夺走。
    /// </summary>
    private static void HideCancelsQueuedRaise()
    {
        using var context = new FixtureContext();
        using var fixture = new LifetimeFixture();
        var page = fixture.NewCachedPage("主页");
        var window = new SettingsWindow(page);

        window.Show(new SettingsRequest(fixture.Services, "主页"));
        Momoka.Shell.Interop.Native.Events.Clear();
        window.Hide();
        window.BoundaryDispatcherQueue.Drain();
        Assert.Equal(0, Momoka.Shell.Interop.Native.Events.Count, "收起后排队的那一拍仍然动了窗口");
        Assert.Equal(1, window.BoundaryWindow.MovedToTop, "收起后排队的那一拍仍然把窗口提到最前");

        page.Release();
    }

    private static (LifetimeFixture Fixture, SettingsPage Page, SettingsWindow Window, EmbySessionScope B) OpenFnNas(FixtureContext context)
    {
        var fixture = new LifetimeFixture(MediaServerKind.FnNas, false);
        var b = fixture.Add("server", "b", MediaServerKind.FnNas, false);
        var page = fixture.NewCachedPage("播放偏好");
        var window = new SettingsWindow(page);
        window.Show(new SettingsRequest(fixture.Services, "播放偏好"));
        context.Await(page.RefreshForFixture());
        AwaitNative(context, page);
        Assert.Equal(1, fixture.SourceSubscribers);
        Assert.True(window.IsOpen);
        Assert.Equal(2, fixture.Reads.PreferenceReads, "执行真实偏好VM的user/info和sys/config");
        return (fixture, page, window, b);
    }

    private static void AwaitNative(FixtureContext context, SettingsPage page)
    {
        Assert.True(page.HostedFrame.Content is FnNasPreferencesPage, "真实偏好page必须已导航");
        var read = ((FnNasPreferencesPage)page.HostedFrame.Content!).ViewModel.LastRead;
        Assert.NotNull(read);
        context.Await(read!);
        Assert.True(ShellRuntime.Current.Get<bool>(((FnNasPreferencesPage)page.HostedFrame.Content!).ViewModel.Inner, "Loaded"));
    }

    private static void Hide(SettingsWindow window, string path)
    {
        if (path == "显式Hide") window.Hide();
        else Assert.True(window.BoundaryWindow.RaiseClosing().Cancel, "X只能隐藏不能真关闭");
        Assert.False(window.IsOpen);
    }

    private static void HiddenSwitch(string path)
    {
        using var context = new FixtureContext();
        var opened = OpenFnNas(context);
        using var fixture = opened.Fixture;
        var navigation = opened.Page.HostedFrame.Navigations;
        var reads = fixture.Reads.PreferenceReads;
        Hide(opened.Window, path);
        fixture.Select(opened.B, notify: true);
        opened.Page.DispatcherQueue.Drain();
        context.Drain();
        Assert.Equal(navigation, opened.Page.HostedFrame.Navigations, "隐藏后不能重建B原生页");
        Assert.Equal(reads, fixture.Reads.PreferenceReads, "隐藏后不能GET");
        Assert.Equal(0, fixture.SourceSubscribers);
        Assert.Equal(0, opened.Page.DispatcherQueue.Count);
    }

    private static void QueuedThenHidden(string path)
    {
        using var context = new FixtureContext();
        var opened = OpenFnNas(context);
        using var fixture = opened.Fixture;
        fixture.Select(opened.B, notify: true);
        Assert.Equal(1, opened.Page.DispatcherQueue.Count, "先验证来源回调确实排队");
        var navigation = opened.Page.HostedFrame.Navigations;
        var reads = fixture.Reads.TotalReads;
        Hide(opened.Window, path);
        opened.Page.DispatcherQueue.Drain();
        context.Drain();
        Assert.Equal(navigation, opened.Page.HostedFrame.Navigations);
        Assert.Equal(reads, fixture.Reads.TotalReads, "取消已排队回调不能靠退订替代");
    }

    private static void AwaitThenHidden(string path)
    {
        using var context = new FixtureContext();
        using var fixture = new LifetimeFixture();
        var page = fixture.NewCachedPage("主页");
        var window = new SettingsWindow(page);
        window.Show(new SettingsRequest(fixture.Services, "主页"));
        context.Await(page.RefreshForFixture());
        var pending = fixture.Reads.HoldPlugin("a");
        var old = page.RefreshForFixture();
        context.PumpUntil(() => fixture.Reads.Started(pending));
        var sourceWrites = page.CategoryGroupsSource.Writes;
        var groups = page.CategoryGroupsSource.Source;
        Hide(window, path);
        pending.Complete("隐藏旧插件");
        context.Await(old);
        Assert.Equal(sourceWrites, page.CategoryGroupsSource.Writes, "await后旧页面回调不能写分组源");
        Assert.True(ReferenceEquals(groups, page.CategoryGroupsSource.Source));
        var reads = fixture.Reads.TotalReads;
        context.Await(page.RefreshForFixture());
        Assert.Equal(reads, fixture.Reads.TotalReads, "隐藏中禁止显式刷新请求");
    }

    private static void NativeAwaitThenHidden(string path)
    {
        using var context = new FixtureContext();
        using var fixture = new LifetimeFixture(MediaServerKind.FnNas, false);
        var user = fixture.Reads.HoldUser("a");
        var page = fixture.NewCachedPage("播放偏好");
        var window = new SettingsWindow(page);
        window.Show(new SettingsRequest(fixture.Services, "播放偏好"));
        context.PumpUntil(() => fixture.Reads.Started(user));
        var native = (FnNasPreferencesPage)page.HostedFrame.Content!;
        var reads = fixture.Reads.TotalReads;
        Hide(window, path);
        user.Reply.TrySetResult(FakeReads.Json("{\"code\":0,\"data\":{\"lan\":\"en\"}}"));
        context.Await(native.ViewModel.LastRead!);
        Assert.Equal(reads, fixture.Reads.TotalReads, "真实被释放原生VM在旧GET结束后不继续sys/config");
        Assert.False(ShellRuntime.Current.Get<bool>(native.ViewModel.Inner, "Loaded"));
    }

    private static void Reopen(string path)
    {
        using var context = new FixtureContext();
        var opened = OpenFnNas(context);
        using var fixture = opened.Fixture;
        var categories = ShellRuntime.Current.List(fixture.Vm, "Categories");
        var sections = ShellRuntime.Current.List(fixture.Vm, "Sections");
        var draft = sections[0]!;
        var row = ShellRuntime.Current.List(draft, "Rows")[0]!;
        var reads = fixture.Reads.PreferenceReads;
        Hide(opened.Window, path);
        fixture.Select(opened.B, notify: true);
        opened.Page.DispatcherQueue.Drain();
        context.Drain();
        Assert.Equal(reads, fixture.Reads.PreferenceReads, "重开前没有隐藏读取");
        opened.Window.Show(new SettingsRequest(fixture.Services, "播放偏好"));
        context.Await(opened.Page.RefreshForFixture());
        AwaitNative(context, opened.Page);
        Assert.Equal(reads + 2, fixture.Reads.PreferenceReads);
        Assert.Equal(1, fixture.SourceSubscribers);
        Assert.True(ReferenceEquals(categories, ShellRuntime.Current.List(fixture.Vm, "Categories")));
        Assert.True(ReferenceEquals(sections, ShellRuntime.Current.List(fixture.Vm, "Sections")));
        Assert.True(ReferenceEquals(draft, sections[0]));
        Assert.Equal("尚未输完", ShellRuntime.Current.Get<string>(row, "Text"));
        Assert.Equal(0, fixture.Settings.Writes, "重开不保存/重载草稿");
    }

    private static void QueuedThenReopened(string path)
    {
        using var context = new FixtureContext();
        var opened = OpenFnNas(context);
        using var fixture = opened.Fixture;
        fixture.Select(opened.B, notify: true);
        Assert.Equal(1, opened.Page.DispatcherQueue.Count);
        Hide(opened.Window, path);
        opened.Window.Show(new SettingsRequest(fixture.Services, "播放偏好"));
        context.Await(opened.Page.RefreshForFixture());
        AwaitNative(context, opened.Page);
        var sourceWrites = opened.Page.CategoryGroupsSource.Writes;
        var reads = fixture.Reads.TotalReads;
        var navigation = opened.Page.HostedFrame.Navigations;
        opened.Page.DispatcherQueue.Drain();
        context.Drain();
        Assert.Equal(sourceWrites, opened.Page.CategoryGroupsSource.Writes, "旧队列不能借新活动期复活");
        Assert.Equal(reads, fixture.Reads.TotalReads);
        Assert.Equal(navigation, opened.Page.HostedFrame.Navigations);
    }

    private static void ExplicitPageLeave()
    {
        using var context = new FixtureContext();
        var opened = OpenFnNas(context);
        using var fixture = opened.Fixture;
        opened.Page.Leave();
        var reads = fixture.Reads.TotalReads;
        fixture.Select(opened.B, notify: true);
        opened.Page.DispatcherQueue.Drain();
        context.Drain();
        Assert.Equal(reads, fixture.Reads.TotalReads);
        Assert.Equal(0, fixture.SourceSubscribers);
    }

    private static void SignOutRelease()
    {
        using var context = new FixtureContext();
        var opened = OpenFnNas(context);
        using var fixture = opened.Fixture;
        fixture.Select(opened.B, notify: true);
        opened.Page.Release(); // Real shell sign-out ReleaseContent route; no account/vault operation.
        var reads = fixture.Reads.TotalReads;
        fixture.Remove(fixture.Source("a"));
        fixture.Remove(opened.B, notify: true);
        opened.Page.DispatcherQueue.Drain();
        context.Drain();
        Assert.Equal(reads, fixture.Reads.TotalReads);
        Assert.Equal(0, fixture.SourceSubscribers);
    }

    private static void VisibleSwitch()
    {
        using var context = new FixtureContext();
        var opened = OpenFnNas(context);
        using var fixture = opened.Fixture;
        var old = opened.Page.HostedFrame.Content;
        fixture.Select(opened.B, notify: true);
        opened.Page.DispatcherQueue.Drain();
        context.Await(opened.Page.RefreshForFixture());
        AwaitNative(context, opened.Page);
        Assert.False(ReferenceEquals(old, opened.Page.HostedFrame.Content));
        Assert.Equal(4, fixture.Reads.PreferenceReads);
        Assert.Equal(1, fixture.SourceSubscribers);
    }

    private static void HiddenSelection()
    {
        using var context = new FixtureContext();
        var opened = OpenFnNas(context);
        using var fixture = opened.Fixture;
        opened.Window.Hide();
        var reads = fixture.Reads.TotalReads;
        var navigation = opened.Page.HostedFrame.Navigations;
        opened.Page.ViewModel.SelectedCategory = "主页";
        opened.Page.ViewModel.SelectedCategory = "播放偏好";
        context.Drain();
        Assert.Equal(reads, fixture.Reads.TotalReads);
        Assert.Equal(navigation, opened.Page.HostedFrame.Navigations);
    }

    private static void HideParity()
    {
        using var context = new FixtureContext();
        var opened = OpenFnNas(context);
        using var fixture = opened.Fixture;
        var hidden = 0;
        opened.Window.Hidden += () => hidden++;
        opened.Window.Hide();
        opened.Window.Hide();
        Assert.True(opened.Window.BoundaryWindow.RaiseClosing().Cancel);
        Assert.Equal(1, hidden, "重复X/Hide都走同一幂等收起路径");
        Assert.Equal(1, opened.Window.BoundaryWindow.Hidden);
    }

    private static void RealClose()
    {
        using var context = new FixtureContext();
        var opened = OpenFnNas(context);
        using var fixture = opened.Fixture;
        opened.Window.Close();
        fixture.Select(opened.B, notify: true);
        var reads = fixture.Reads.TotalReads;
        opened.Page.DispatcherQueue.Drain();
        context.Drain();
        Assert.Equal(reads, fixture.Reads.TotalReads);
        Assert.Equal(0, fixture.SourceSubscribers);
    }
}
