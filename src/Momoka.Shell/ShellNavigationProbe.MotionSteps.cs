using System.Diagnostics;
using Momoka.Emby;
using Momoka.Shell.Presentation;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task FormStepMotionAsync()
    {
        using var fixture = CreateFixture();
        var page = new SignInPage();
        page.Attach(fixture.Services);
        using var preference = new ProbeMotionScope();
        HomeMotion.ApplyPreference(true);
        var vm = page.ViewModel;
        _root.Children.Add(page);
        try
        {
            page.Prepare();
            await LayoutAtClientSizeAsync(page, 1000, 850);
            var address = Get<TextBox>(page, "ServerBox");
            var user = Get<TextBox>(page, "UserBox");
            var first = (FrameworkElement)address.Parent;
            var second = (FrameworkElement)user.Parent;
            var connect = Find("SignInConnectButton");
            var back = Find("SignInBackButton");
            fixture.Transport.Reply = (request, _) =>
            {
                Require(request.Method == HttpMethod.Get, "登录步骤仅允许匿名读取");
                return Task.FromResult(request.RequestUri!.AbsolutePath.EndsWith("/Users/Public", StringComparison.Ordinal)
                    ? Json(new[] { new EmbyUser { Id = "theater", Name = "影院用户", HasPassword = true } })
                    : FakeTransport.Standard(request));
            };
            address.Text = "https://cinema.invalid";
            await UntilAsync(() => vm.Address == address.Text && connect.IsEnabled && connect.ActualWidth > 0);
            await UntilAsync(() => HomeMotion.CurrentBoard(Get<FrameworkElement>(page, "SignInLayout")) is null);
            await SaveProbeScreenAsync("motion-address-screen.png");
            var records = new List<object>();
            var enabled = HomeMotion.AnimationsEnabled;
            for (var cycle = 0; cycle < 3; cycle++)
            {
                HomeMotion.ApplyPreference(cycle != 2);
                await StepAsync(connect, user, second, SignInStep.Credential, cycle);
                await StepAsync(back, address, first, SignInStep.Address, cycle);
            }
            Require(fixture.Actions.Plays == 0, "登录步骤意外播放");
            await WritePerformanceEvidenceAsync("motion-signin.json", new { enabled, records });

            Button Find(string id) => Descendants(page).OfType<Button>().Single(button => AutomationProperties.GetAutomationId(button) == id);
            async Task StepAsync(Button button, TextBox focus, FrameworkElement step, SignInStep target, int cycle)
            {
                var id = target == SignInStep.Credential ? "credential" : "return";
                var brand = Get<FrameworkElement>(page, "WelcomePanel");
                var caption = Get<FrameworkElement>(page, "HeadingPanel");
                var titleMotion = Get<FeedbackMotion>(page, "_heading");
                var stamp = Stopwatch.GetTimestamp();
                if (cycle == 0) await SampleStepAsync();
                else
                {
                    Invoke(button);
                    await UntilAsync(Ready);
                }

                bool Ready() => vm.Step == target && !vm.Busy && step.Visibility == Visibility.Visible && focus.ActualWidth > 0;

                async Task SampleStepAsync()
                {
                    // 首次排版可能长于入场。可见性通知与首轮布局都在 UI 线程观察，只暂停生产代码已启动的时钟。
                    var reads = new List<object>();
                    Storyboard? board = null;
                    Storyboard? heading = null;
                    var token = step.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => Capture("visibility"));
                    step.SizeChanged += OnSizeChanged;
                    try
                    {
                        Invoke(button);
                        await UntilAsync(Ready);
                        var wait = Stopwatch.GetElapsedTime(stamp).TotalMilliseconds;
                        Capture("ready");
                        Require((board is not null) == enabled, id + " 登录步骤没有按双开关启动");
                        Require(ReferenceEquals(board, Running()), id + " 登录步骤在采样前意外中断");
                        heading = titleMotion.Current;
                        heading?.Pause();
                        foreach (var ms in new[] { 0, 75, 145 })
                        {
                            board?.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(ms));
                            heading?.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(ms));
                            await Task.Delay(50);
                            var drift = step.RenderTransform as TranslateTransform;
                            if (enabled)
                            {
                                var direction = target == SignInStep.Credential ? 1 : -1;
                                Require(drift is { Y: 0 } && drift.X * direction is > 0 and <= 12
                                    && step.Opacity is >= 0.6 and < 1, $"{id} {ms}ms 输入框方向或亮度不正确");
                                var captionBottom = caption.TransformToVisual(step).TransformPoint(new(0, caption.ActualHeight)).Y;
                                var brandBottom = brand.TransformToVisual(caption).TransformPoint(new(0, brand.ActualHeight)).Y;
                                Require(captionBottom <= 0 && brandBottom <= 0,
                                    $"{id} {ms}ms 标题与输入或品牌重叠 {captionBottom:F1} / {brandBottom:F1}");
                            }
                            records.Add(new
                            {
                                id,
                                ms,
                                wait,
                                step.Opacity,
                                top = brand.TransformToVisual(page).TransformPoint(default).Y,
                                captionY = caption.TransformToVisual(page).TransformPoint(default).Y,
                                titleOpacity = caption.Opacity,
                                heading = heading is not null,
                                x = (step.RenderTransform as TranslateTransform)?.X,
                                y = (step.RenderTransform as TranslateTransform)?.Y,
                                animated = board is not null
                            });
                            await SaveProbeScreenAsync($"motion-{id}-{ms:000}-screen.png");
                        }
                    }
                    finally
                    {
                        step.UnregisterPropertyChangedCallback(UIElement.VisibilityProperty, token);
                        step.SizeChanged -= OnSizeChanged;
                        board?.Resume();
                        heading?.Resume();
                        await WritePerformanceEvidenceAsync($"motion-signin-{id}-start.json", new { enabled, reads });
                    }
                    await UntilAsync(() => step.Opacity == 1 && Running() is null && titleMotion.Current is null);
                    await SaveProbeScreenAsync($"motion-{id}-settled-screen.png");

                    Storyboard? Running() => VisibilityReveal.CurrentBoard(step) ?? HomeMotion.CurrentBoard(step);
                    void OnSizeChanged(object sender, SizeChangedEventArgs args) => Capture("size");
                    void Capture(string phase)
                    {
                        if (step.Visibility != Visibility.Visible) return;
                        var current = Running();
                        if (board is null && current is not null)
                        {
                            board = current;
                            board.Pause();
                        }
                        var ancestors = new List<string>();
                        for (var parent = VisualTreeHelper.GetParent(step); parent is not null; parent = VisualTreeHelper.GetParent(parent))
                            if (parent is FrameworkElement owner && (owner.Visibility == Visibility.Collapsed
                                || VisibilityReveal.CurrentBoard(owner) is not null || HomeMotion.CurrentBoard(owner) is not null))
                                ancestors.Add(owner.GetType().Name + "/" + owner.Name);
                        reads.Add(new
                        {
                            phase,
                            elapsedMs = Stopwatch.GetElapsedTime(stamp).TotalMilliseconds,
                            step.IsLoaded,
                            hasRoot = step.XamlRoot is not null,
                            attached = VisibilityReveal.GetIsEnabled(step),
                            offset = VisibilityReveal.GetStepOffset(step),
                            HomeMotion.AnimationsEnabled,
                            HomeMotion.PreferenceEnabled,
                            vm.Busy,
                            focusWidth = focus.ActualWidth,
                            running = current is not null,
                            heading = titleMotion.Current is not null,
                            ancestors
                        });
                    }
                }
                if (cycle == 1 && target == SignInStep.Address) HomeMotion.ApplyPreference(false);
                if (!HomeMotion.AnimationsEnabled)
                    Require(step.Opacity == 1 && VisibilityReveal.CurrentBoard(step) is null && HomeMotion.CurrentBoard(step) is null
                        && Get<FeedbackMotion>(page, "_heading").Current is null && caption.Opacity == 1
                        && ((brand.RenderTransform as TranslateTransform)?.Y ?? 0) == 0
                        && ((caption.RenderTransform as TranslateTransform)?.Y ?? 0) == 0,
                        id + " 中断后表单未落定");
                Require(ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), focus) && focus.IsEnabled,
                    id + " 连接或返回后未聚焦当前输入框");
            }
        }
        finally
        {
            page.Detach();
            _root.Children.Remove(page);
            vm.Dispose();
            preference.Restore();
        }
    }

    private async Task HistoryButtonsMotionAsync()
    {
        using var fixture = await CreateFixture().SelectDefaultAsync();
        fixture.Session.TakeRestoredViews();
        var library = ProbeLibrary("motion-shelf", "家庭影院");
        fixture.Settings.Ui.HomeRows = HomeLayout.Save(HomeLayout.Plan(null, [library]));
        foreach (var row in fixture.Settings.Ui.HomeRows) row.Visible = row.Key == HomeLayout.Libraries;
        fixture.Transport.Reply = (request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath.EndsWith("/Views", StringComparison.Ordinal)
                ? Json(new ItemsResult { Items = [library], TotalRecordCount = 1 })
                : FakeTransport.Standard(request));
        fixture.Settings.Ui.AnimationsEnabled = true;
        using var preference = new ProbeMotionScope();
        HomeMotion.ApplyPreference(true);
        var shell = AddProbeShell(fixture);
        var readings = new List<object>();
        try
        {
            await LayoutAtClientSizeAsync(shell, 1160, 810);
            await (Task)Call(shell, "EnterShellAsync")!;
            await UntilAsync(() => shell.ActiveContentReady && shell.Pages.Content is HomePage && shell.LibraryViews.Count == 1);
            await LayoutAsync(shell);
            var presenter = Get<BrowsePresentation>(shell, "_browsePresentation");
            var frame = shell.Pages;
            await SaveProbeScreenAsync("motion-history-home-screen.png");
            var key = HomeLayout.LibraryKey(shell.LibraryViews.Single());
            var item = Get<NavigationView>(shell, "Sidebar").MenuItems.OfType<NavigationViewItem>().Single(i => Equals(i.Tag, key));
            Require(item.IsLoaded && item.IsEnabled && item.ActualWidth > 0, "侧栏媒体库入口不可用");
            // 首页入场淡入未收完就切库会被当成中断过渡（更短的淡入且没有历史位移）；先等它落定再量切库。
            await UntilAsync(() => Board() is null && frame.Opacity == 1 && frame.IsHitTestVisible);
            await ChangeAsync("library", () => SelectSidebarItem(item), true);
            await ChangeAsync("back", Back, false);
            await ChangeAsync("forward", Forward, true);
            if (HomeMotion.AnimationsEnabled)
            {
                Back();
                await UntilAsync(() => frame.Content is HomePage { IsLoaded: true } && Board() is not null && frame.CanGoForward);
                var initial = Board()!;
                initial.Pause();
                initial.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(55));
                await Task.Delay(45);
                Require(Drift() < 0 && frame.Opacity is > 0.8 and < 1 && frame.IsHitTestVisible, "返回中途未保持可交互");
                await SaveProbeScreenAsync("motion-quick-back-screen.png");
                Forward();
                await UntilAsync(() => frame.Content is LibraryPage { IsLoaded: true } && Board() is not null);
                var resumed = Board()!;
                resumed.Pause();
                resumed.SeekAlignedToLastTick(TimeSpan.Zero);
                await Task.Delay(45);
                Require(resumed != initial && Drift() == 0 && frame.Opacity is >= 0.91 and < 1 && frame.IsHitTestVisible,
                    $"反向仍沿旧方向移动或重新从暗处出现 {Drift():F1}/{frame.Opacity:F2}");
                await SaveProbeScreenAsync("motion-quick-forward-screen.png");
                resumed.Resume();
                await UntilAsync(() => Board() is null && shell.ActiveContentReady);
            }
            await ChangeAsync("interrupt", Back, false);
            await ChangeAsync("disabled", Forward, true);
            Require(fixture.Actions.Plays == 0, "前进返回意外触发播放");
            await WritePerformanceEvidenceAsync("motion-history.json", readings);

            Storyboard? Board() => Get<Storyboard?>(presenter, "_motion");
            double Drift() => ((TranslateTransform)frame.RenderTransform).X;

            void Back()
            {
                var button = Get<Button>(shell, "BackButton");
                Require(button.Visibility == Visibility.Visible && button.IsEnabled && button.ActualWidth > 0, "返回按钮不可用");
                Invoke(button);
            }

            void Forward()
            {
                // 侧栏模式不显示前进按钮，走 Alt+右键和鼠标侧键使用的同一条历史命令。
                Require(frame.CanGoForward, "无可用的前进历史");
                Call(shell, "GoForward");
            }

            async Task ChangeAsync(string id, Action navigate, bool inLibrary)
            {
                var before = frame.Content;
                navigate();
                await UntilAsync(() => !ReferenceEquals(before, frame.Content) && frame.Content is FrameworkElement { IsLoaded: true });
                Require(inLibrary ? frame.Content is LibraryPage : frame.Content is HomePage, id + " 导航目标错误");
                var board = Board();
                if (id == "interrupt") HomeMotion.ApplyPreference(false);
                if (HomeMotion.AnimationsEnabled)
                {
                    Require(board is not null, id + " 没有开始过渡");
                    board!.Pause();
                    foreach (var ms in new[] { 0, 70, 135 })
                    {
                        board.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(ms));
                        await Task.Delay(55);
                        var expected = id switch { "back" => -1, "forward" => 1, _ => 0 };
                        Require(Math.Sign(Drift()) == expected && Math.Abs(Drift()) <= 9
                            && frame.Opacity is >= 0.79 and < 1 && frame.IsHitTestVisible,
                            $"{id} {ms}ms 位移、亮度或命中异常 {Drift():F2}/{frame.Opacity:F2}");
                        readings.Add(new
                        {
                            id,
                            ms,
                            frame.Opacity,
                            x = (frame.RenderTransform as TranslateTransform)?.X,
                            y = (frame.RenderTransform as TranslateTransform)?.Y
                        });
                        await SaveProbeScreenAsync($"motion-{id}-{ms:000}-screen.png");
                    }
                    board.Resume();
                }
                else Require(Board() is null && frame.Opacity == 1, id + " 关闭后仍有过渡");
                await UntilAsync(() => Board() is null && shell.ActiveContentReady && frame.IsHitTestVisible && frame.Opacity == 1);
                Require(Drift() == 0 && frame.IsHitTestVisible, id + " 导航后仍有横移或未释放命中");
                await SaveProbeScreenAsync($"motion-{id}-settled-screen.png");
            }
        }
        finally
        {
            RemoveProbeShell(shell);
            preference.Restore();
        }
    }
}
