using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Momoka.AniBt;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.MoviePilot;
using Momoka.Shell.Views;
using Momoka.Shell.Presentation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task CheckDelayedArtworkAsync(Image image, Action deliver, FrameworkElement dialog, string name,
        Action? verifyHost = null)
    {
        // 未解码时 Image 的内容尺寸可以为零，用户看到的是外层固定大小的占位格。
        var slot = (FrameworkElement)VisualTreeHelper.GetParent(image);
        Require(image.IsLoaded && image.Source is null && slot.ActualWidth > 0 && slot.ActualHeight > 0,
            $"迟到图片夹具没有在屏占位 {name} loaded={image.IsLoaded} empty={image.Source is null} slot={slot.ActualWidth}×{slot.ActualHeight}");
        var popups = dialog is ContentDialog popup ? PopupContaining(popup) : [];
        var enabled = HomeMotion.AnimationsEnabled;
        var bounds = Bounds(slot, dialog);
        async Task SaveArtworkFrameAsync(string phase)
        {
            verifyHost?.Invoke();
            await SaveProbeScreenAsync($"{name}-artwork-{phase}-screen.png", popups);
            verifyHost?.Invoke();
        }
        void HoldFrame(object? sender, object args) => ArtworkArrival.CurrentBoard(image)?.Pause();
        CompositionTarget.Rendering += HoldFrame;
        try
        {
            verifyHost?.Invoke();
            deliver();
            await UntilAsync(() => image.Source is not null);
            verifyHost?.Invoke();
            if (enabled)
            {
                var board = ArtworkArrival.CurrentBoard(image) ?? throw new InvalidOperationException("迟到图片没有淡入");
                var duration = board.Children[0].Duration.TimeSpan.TotalMilliseconds;
                foreach (var (phase, fraction) in new[] { ("start", 0d), ("middle", .30), ("end", 1d) })
                {
                    board.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(duration * fraction));
                    await WaitForDiagnosticsFrameAsync();
                    await WaitForDiagnosticsFrameAsync();
                    verifyHost?.Invoke();
                    var opacity = image.Opacity;
                    File.AppendAllText(Path.Combine(_options.Paths.LogDirectory, "artwork-motion.txt"),
                        $"{name} {phase} {duration * fraction:F1}ms opacity={opacity:F4} bounds={Bounds(slot, dialog)}{Environment.NewLine}");
                    Require(fraction == 0 ? opacity < .01 : fraction == 1 ? opacity > .999 : opacity is > .1 and < .99,
                        $"迟到图片 {phase} 透明度不正确 {opacity:F4}");
                    Require(Bounds(slot, dialog) == bounds, "图片淡入影响了行尺寸或位置");
                    await SaveArtworkFrameAsync(phase);
                }
            }
            else
            {
                Require(ArtworkArrival.CurrentBoard(image) is null && image.Opacity == 1, "关闭动画后迟到图仍有时钟或半透明");
                await SaveArtworkFrameAsync("immediate");
            }
        }
        finally
        {
            CompositionTarget.Rendering -= HoldFrame;
            ArtworkArrival.CurrentBoard(image)?.Resume();
        }
        await UntilAsync(() => ArtworkArrival.CurrentBoard(image) is null);
        verifyHost?.Invoke();
        Require(image.Opacity == 1 && image.Source is not null && image.ActualWidth > 0 && image.ActualHeight > 0
            && Bounds(slot, dialog) == bounds, "到图后图片没有落定或改变了占位");
    }

    // 两个数据局部更新共用实屏取证。只暂停真实控件操作产生的时钟，落定由原时钟自然完成。
    private async Task CheckLocalRevealAsync(string name, FrameworkElement target, FrameworkElement host,
        int milliseconds, double offset, Action invoke, Func<bool> ready, Action check)
    {
        var popups = host is ContentDialog dialog ? PopupContaining(dialog) : [];
        var animate = HomeMotion.AnimationsEnabled && !NativePanelContrast;
        var reduced = HomeMotion.IsReduced;
        var expected = reduced ? 100 : milliseconds;
        var start = reduced ? 0 : offset;
        double Shift() => (target.RenderTransform as TranslateTransform)?.Y ?? 0;
        async Task FrameAsync(string phase)
        {
            check();
            var opacity = target.Opacity;
            var shift = Shift();
            var bounds = Bounds(target, host);
            var tracks = HomeMotion.CurrentBoard(target)?.Children.Count ?? 0;
            var sample = $"{name} {phase} effective={HomeMotion.EffectiveLevel} contrast={NativePanelContrast} tracks={tracks} opacity={opacity:F4} y={shift:F3} bounds={bounds}";
            File.AppendAllText(Path.Combine(_options.Paths.LogDirectory, "local-reveal.txt"), sample + Environment.NewLine);
            await SaveProbeScreenAsync($"{name}-{phase}-screen.png", popups);
            check();
            Require(Math.Abs(opacity - target.Opacity) < .001 && Math.Abs(shift - Shift()) < .01
                && Bounds(target, host) == bounds, "采样时目标移动或画面变更：" + sample);
        }

        Require(HomeMotion.CurrentBoard(target) is null, "操作前已有同一目标的入场：" + name);
        void Pause(object? sender, object args) => HomeMotion.CurrentBoard(target)?.Pause();
        CompositionTarget.Rendering += Pause;
        try
        {
            invoke();
            await UntilAsync(ready);
            HomeMotion.CurrentBoard(target)?.Pause();
            await LayoutAsync(host);
            if (animate)
            {
                var board = HomeMotion.CurrentBoard(target) ?? throw new InvalidOperationException("没有操作反馈：" + name);
                Require(board.Children.Count == (reduced ? 1 : 2)
                    && board.Children.All(track => track.Duration.TimeSpan == TimeSpan.FromMilliseconds(expected)),
                    "局部反馈轨道数或时长不符：" + name);
                foreach (var fraction in new[] { 0d, .25 })
                {
                    board.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(expected * fraction));
                    await WaitForDiagnosticsFrameAsync();
                    await WaitForDiagnosticsFrameAsync();
                    var valid = fraction == 0
                        ? Math.Abs(target.Opacity - .68) < .01 && Math.Abs(Shift() - start) < .05
                        : target.Opacity is > .68 and < .99 && (reduced ? Shift() == 0 : Shift() / start is > 0 and < 1);
                    Require(valid, $"{name} {fraction} 起点或中帧不符，透明度={target.Opacity} 位移={Shift()}");
                    await FrameAsync(fraction == 0 ? "start" : "middle");
                }
            }
            else Require(HomeMotion.CurrentBoard(target) is null, "静态对照仍启动局部动画：" + name);
        }
        finally
        {
            CompositionTarget.Rendering -= Pause;
            HomeMotion.CurrentBoard(target)?.Resume();
        }
        await UntilAsync(() => HomeMotion.CurrentBoard(target) is null);
        Require(target.Opacity == 1 && Shift() == 0, "落定后仍有残留：" + name);
        await FrameAsync("end");
    }

    private async Task CheckLocalReversalAsync(string name, FrameworkElement target, Action toggle,
        Func<bool> opened, Func<bool> closed, bool hideOnReverse)
    {
        using var scope = new ProbeMotionScope();
        HomeMotion.ApplyPreference(UiAnimationLevel.Full, HomeMotion.GpuPreferenceEnabled);
        if (!HomeMotion.AnimationsEnabled || NativePanelContrast) return;
        void Pause(object? sender, object args) => HomeMotion.CurrentBoard(target)?.Pause();
        CompositionTarget.Rendering += Pause;
        try
        {
            toggle();
            await UntilAsync(opened);
            var first = HomeMotion.CurrentBoard(target) ?? throw new InvalidOperationException(name + " 没有可反向的入场");
            first.Pause();
            first.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(35));
            await WaitForDiagnosticsFrameAsync();
            await WaitForDiagnosticsFrameAsync();
            var opacity = target.Opacity;
            var y = ((TranslateTransform)target.RenderTransform).Y;
            Require(opacity is > .68 and < .99 && Math.Abs(y) is > 0 and < 4, name + " 反向前未取得中间帧");
            CheckGpuSwitchDuringMotion(name, () => ReferenceEquals(HomeMotion.CurrentBoard(target), first));
            toggle();
            await UntilAsync(closed);
            if (hideOnReverse)
            {
                Require(HomeMotion.CurrentBoard(target) is null && target.Visibility == Visibility.Collapsed,
                    name + " 收起后仍在播放");
                toggle();
                await UntilAsync(opened);
            }
            var next = HomeMotion.CurrentBoard(target) ?? throw new InvalidOperationException(name + " 没有新一轮入场");
            next.Pause();
            next.SeekAlignedToLastTick(TimeSpan.Zero);
            await WaitForDiagnosticsFrameAsync();
            await WaitForDiagnosticsFrameAsync();
            var from = target.Opacity;
            var fromY = ((TranslateTransform)target.RenderTransform).Y;
            File.AppendAllText(Path.Combine(_options.Paths.LogDirectory, "local-reveal.txt"),
                $"{name} reverse before={opacity:F4}/{y:F3} after={from:F4}/{fromY:F3} hidden={hideOnReverse}{Environment.NewLine}");
            Require(!ReferenceEquals(first, next) && (hideOnReverse
                ? Math.Abs(from - .68) < .01 && Math.Abs(fromY + 4) < .05
                : Math.Abs(from - opacity) < .01 && Math.Abs(fromY - y) < .05), name + " 反向时姿态跳变");
            HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, HomeMotion.GpuPreferenceEnabled);
            Require(HomeMotion.CurrentBoard(target) is null && target.Opacity == 1
                && ((TranslateTransform)target.RenderTransform).Y == 0, name + " 换档未收尾");
            if (hideOnReverse) toggle();
            await UntilAsync(closed);
        }
        finally
        {
            CompositionTarget.Rendering -= Pause;
            HomeMotion.CurrentBoard(target)?.Resume();
        }
    }

    private async Task CheckMissingSummaryAsync(EmbyItem owner, EmbyItem special)
    {
        using var preferences = new ProbeMotionScope();
        var dialog = new MissingEpisodesDialog(owner, [special], (_, _) => Task.FromResult<byte[]?>(null))
        { XamlRoot = _root.XamlRoot };
        var shown = dialog.ShowAsync();
        try
        {
            await LayoutAsync(dialog);
            var summary = Get<TextBlock>(dialog, "Summary");
            var list = Get<ListView>(dialog, "List");
            var toggle = Get<ToggleSwitch>(dialog, "SpecialsSwitch");
            var empty = summary.Text;
            Require(toggle.Focus(FocusState.Keyboard) && !toggle.IsOn && list.Items.Count == 0
                && list.Visibility == Visibility.Collapsed && !string.IsNullOrWhiteSpace(empty)
                && HomeMotion.CurrentBoard(summary) is null, "遗漏集空态或开关焦点异常");
            await SaveProbeScreenAsync("missing-count-before-screen.png", PopupContaining(dialog));
            void Flip() => ((IToggleProvider)new ToggleSwitchAutomationPeer(toggle).GetPattern(PatternInterface.Toggle)).Toggle();
            foreach (var level in new[] { UiAnimationLevel.Off, UiAnimationLevel.Reduced, UiAnimationLevel.Full })
            {
                HomeMotion.ApplyPreference(level, HomeMotion.GpuPreferenceEnabled);
                await CheckLocalRevealAsync("missing-count-" + level, summary, dialog, 135, 4,
                    Flip, () => toggle.IsOn && list.Items.Count == 1, () =>
                    {
                        Require(ReferenceEquals(FocusManager.GetFocusedElement(dialog.XamlRoot), toggle)
                            && summary.Text != empty && summary.Text.Contains('1') && list.Visibility == Visibility.Visible
                            && list.Items.Single() is MissingEpisodeRow row && ReferenceEquals(row.Episode, special),
                            "筛选没有立即显示特别篇及数量，或开关丢失焦点");
                    });
                Flip();
                await UntilAsync(() => !toggle.IsOn && list.Items.Count == 0 && HomeMotion.CurrentBoard(summary) is null);
                Require(summary.Text == empty && list.Visibility == Visibility.Collapsed && summary.Opacity == 1,
                    "反向筛选后没有恢复空态");
            }
            await CheckLocalReversalAsync("missing-count", summary, Flip, () => list.Items.Count == 1,
                () => list.Items.Count == 0, hideOnReverse: false);
            Require(summary.Text == empty && list.Visibility == Visibility.Collapsed
                && ReferenceEquals(FocusManager.GetFocusedElement(dialog.XamlRoot), toggle), "快速切换后摘要、列表或焦点错误");
        }
        finally
        {
            dialog.Hide();
            await shown;
        }
    }

    private async Task AniBtEpisodeSearchAsync()
    {
        var mpServer = new AniBtMoviePilotProbeServer();
        var aniBt = new AniBtProbeServer();
        using var fixture = await CreateFixture(mpServer, aniBt).SelectDefaultAsync();
        var mp = await ConnectMoviePilotAsync(fixture);
        var service = (AniBtService)fixture.Services.GetService(typeof(AniBtService))!;
        var shell = new ShellPage();
        shell.Attach(fixture.Services);
        // 两级原生菜单不应覆盖实屏采样的四角；固定在上方内侧，截图仍保留遮挡检查。
        var anchor = new Button
        {
            Content = "版本来源",
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(120, 80, 0, 0)
        };
        _root.Children.Add(shell);
        _root.Children.Add(anchor);
        var owner = new EmbyItem { Id = "anime", Name = "离线示例动画", Type = EmbyItemType.Series, Genres = ["日本动画"] };
        var episode = new EmbyItem
        {
            Id = "virtual-episode",
            Name = "这是用于检查窄窗口换行与搜索入口的较长单集标题",
            Type = EmbyItemType.Episode,
            ParentIndexNumber = 2,
            IndexNumber = 4
        };
        var panel = new AniBtSearchPanel { Padding = new Thickness(16) };
        MissingEpisodesDialog? missingDialog = null;
        MenuFlyout? menu = null;
        var topMost = _window!.TopMost;
        try
        {
            // 在展开菜单之前置顶；截图时才抬高宿主会把原生弹出层压到宿主后面。
            _window.TopMost = true;
            // 上一个分区可能留在360 DIP；原生两级菜单需要宽窗，不能让菜单覆盖像素采样角点。
            ResizeProbeClient(1040, 800);
            await LayoutAsync(anchor);
            menu = ItemCommands.Build(fixture.Session, shell, anchor, new CardItem(owner, fixture.Images, 170));
            var versions = menu.Items.OfType<MenuFlyoutSubItem>().Single(item => item.Tag is ItemCommand.MoviePilotVersions);
            Require(versions.Text == "搜索不同版本" && versions.Items.OfType<MenuFlyoutItem>()
                .Select(item => item.Text).SequenceEqual(new[] { "MoviePilot", "AniBT" }), "动画版本入口未折叠为两个来源");
            menu.ShowAt(anchor);
            await LayoutAsync(anchor);
            ((IExpandCollapseProvider)FrameworkElementAutomationPeer.CreatePeerForElement(versions)
                .GetPattern(PatternInterface.ExpandCollapse)).Expand();
            await LayoutAsync(anchor);
            // 两级原生菜单：父菜单与「搜索不同版本」子菜单各是一个浮层，两个都要声明。
            await SaveProbeScreenAsync("anime-version-menu.png", OpenMenuPopups());
            ((IExpandCollapseProvider)FrameworkElementAutomationPeer.CreatePeerForElement(versions)
                .GetPattern(PatternInterface.ExpandCollapse)).Collapse();
            var menuClosed = Pending<bool>();
            menu.Closed += (_, _) => menuClosed.TrySetResult(true);
            menu.Hide();
            await menuClosed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await UntilAsync(() => !VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot)
                .Any(popup => popup.Child is MenuFlyoutPresenter));
            _root.Children.Remove(anchor);
            _root.Children.Remove(shell);

            var still = await CoverMarkedImageAsync(320, 180);
            owner.ImageTags = new() { ["Primary"] = "anonymous-still" };
            var special = new EmbyItem { Id = "special", Name = "特别篇", Type = EmbyItemType.Episode, ParentIndexNumber = 0 };
            var future = new EmbyItem
            {
                Id = "future",
                Name = "预告",
                Type = EmbyItemType.Episode,
                ParentIndexNumber = 2,
                PremiereDate = DateTimeOffset.Now.AddDays(7)
            };
            ResizeInspect(1040, 800);
            await CheckMissingSummaryAsync(owner, special);
            foreach (var anime in new[] { false, true })
            {
                var pending = Pending<byte[]?>();
                var requests = 0;
                CancellationToken lifetime = default;
                missingDialog = new MissingEpisodesDialog(owner, [episode, special, future], (_, token) =>
                {
                    requests++;
                    lifetime = token;
                    return pending.Task;
                }, true, anime)
                { XamlRoot = _root.XamlRoot };
                var shown = missingDialog.ShowAsync();
                ResizeInspect(1040, 800);
                await LayoutAsync(missingDialog);
                var list = Get<ListView>(missingDialog, "List");
                var specials = Get<ToggleSwitch>(missingDialog, "SpecialsSwitch");
                var unaired = Get<ToggleSwitch>(missingDialog, "UnairedSwitch");
                static void Flip(ToggleSwitch toggle) =>
                    ((IToggleProvider)new ToggleSwitchAutomationPeer(toggle).GetPattern(PatternInterface.Toggle)).Toggle();
                var oldRow = (MissingEpisodeRow)list.Items.Single();
                Flip(specials);
                Flip(unaired);
                await UntilAsync(() => list.Items.Count == 3);
                Flip(unaired);
                await UntilAsync(() => list.Items.Count == 2);
                await LayoutAsync(missingDialog);
                Require(requests == 1 && oldRow.Poster is null, "快速切换筛选重复读取了相同剧照");
                var image = Descendants(list.ContainerFromIndex(0)).OfType<Image>().Single(ArtworkArrival.GetIsEnabled);
                using var preference = new ProbeMotionScope();
                try
                {
                    if (anime) HomeMotion.ApplyPreference(false);
                    await CheckDelayedArtworkAsync(image, () => pending.TrySetResult(still), missingDialog, anime ? "missing-off" : "missing");
                    Require(oldRow.Poster is null && list.Items.Cast<MissingEpisodeRow>().All(row => ReferenceEquals(row.Poster, image.Source)),
                        "剧照写入了已经退出的行，或同一图片未共享");
                    Flip(specials);
                    await UntilAsync(() => list.Items.Count == 1);
                    await LayoutAsync(missingDialog);
                    var cached = Descendants(list.ContainerFromIndex(0)).OfType<Image>().Single(ArtworkArrival.GetIsEnabled);
                    Require(requests == 1 && cached.Source is not null && cached.Opacity == 1 && ArtworkArrival.CurrentBoard(cached) is null,
                        "切回单行后缓存剧照消失或重复淡入");
                }
                finally { preference.Restore(); }
                foreach (var width in new[] { 1040, 520 })
                {
                    ResizeInspect(width, 800);
                    await LayoutAsync(missingDialog);
                    await SaveProbeScreenAsync($"missing-search-{anime}-{width}.png", PopupContaining(missingDialog));
                }
                if (anime)
                {
                    var dropdown = Descendants(list.ContainerFromIndex(0)).OfType<DropDownButton>().Single(button => button.Name == "SearchMissingSources");
                    Require(dropdown.Visibility == Visibility.Visible, "动画遗漏集未提供来源选择");
                    dropdown.Flyout.ShowAt(dropdown);
                    await LayoutAsync(missingDialog);
                    // 弹窗还开着，下拉的来源菜单是另一层：两层都要声明。
                    await SaveProbeScreenAsync("missing-anime-sources.png",
                        [.. OpenMenuPopups(), .. PopupContaining(missingDialog)]);
                    var choice = ((MenuFlyout)dropdown.Flyout).Items.OfType<MenuFlyoutItem>().Single(item => item.Name == "MissingAniBt");
                    ((IInvokeProvider)FrameworkElementAutomationPeer.CreatePeerForElement(choice).GetPattern(PatternInterface.Invoke)).Invoke();
                }
                else
                {
                    var button = Descendants(list.ContainerFromIndex(0)).OfType<Button>().Single(button => button.Name == "SearchMissingMoviePilot");
                    Require(button.Visibility == Visibility.Visible, "普通遗漏集未提供 MP 搜索按钮");
                    ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();
                }
                await shown;
                Require(lifetime.IsCancellationRequested, "确认来源后剧照读取未随窗口结束");
                Require(ReferenceEquals(missingDialog.SearchEpisode, episode) && missingDialog.SearchWithAniBt == anime,
                    "遗漏集搜索未保留所点行和来源");
            }

            _root.Children.Add(panel);
            var query = AniBtSearchQuery.From(episode, owner);
            panel.Search(service, mp, fixture.Launcher, query);
            await UntilAsync(() => panel.ViewModel.Results.Count == 2 && !panel.ViewModel.Busy);
            Require(Get<AutoSuggestBox>(panel, "AnimeSearchInput").Text == owner.Name, "AniBT 关键词混入了 MP 季集格式");
            await panel.ViewModel.Results[0].OpenCommand.ExecuteAsync(null);
            Require(aniBt.Requests.Contains("/rss/anime.xml?bgmId=123&episode=4"), "AniBT RSS 没有收到独立分集参数");
            await LayoutAsync(panel);
            RequireLabeledSearch(Get<AutoSuggestBox>(panel, "AnimeSearchInput"));
            await SaveProbeScreenAsync("anibt-episode-resources-screen.png");
            await SaveSettledFrameAsync(panel, "anibt-episode-resources-render.png");
            Require(panel.ViewModel.Browser.Rows.Count == 1,
                $"AniBT 分集资源没有读取到一行：Rows={panel.ViewModel.Browser.Rows.Count}，Empty={panel.ViewModel.Browser.EmptyMessage}，"
                + $"提示开={panel.ViewModel.NoticeOpen}，提示={panel.ViewModel.NoticeMessage}，"
                + $"请求={string.Join("、", aniBt.Requests)}");
            var row = panel.ViewModel.Browser.Rows.Single();
            var downloading = row.DownloadCommand.ExecuteAsync(null);
            var dialog = await DownloadDialogAsync();
            await UntilAsync(() => !dialog.ViewModel.Busy);
            var client = Get<ComboBox>(dialog, "DownloadClient");
            await UntilAsync(() => client.Items.Contains("备用下载器"));
            await LayoutAsync(dialog);
            client.SelectedItem = "备用下载器";
            var path = Get<ComboBox>(dialog, "DownloadPath");
            path.Text = "/downloads/custom-anime";
            await LayoutAsync(dialog);
            await Task.Delay(80);
            Require(dialog.ViewModel.Options == new MoviePilotDownloadOptions("备用下载器", "/downloads/custom-anime"),
                $"AniBT 下载器和自定义路径未进入确认选项：下载器={dialog.ViewModel.Downloader}，路径={dialog.ViewModel.SavePath}");
            await SaveProbeScreenAsync("anibt-episode-download-options.png", PopupContaining(dialog));
            var close = Descendants(dialog).OfType<Button>().Single(button => button.Name == "CloseButton" && Equals(button.Content, dialog.CloseButtonText));
            ((IInvokeProvider)new ButtonAutomationPeer(close).GetPattern(PatternInterface.Invoke)).Invoke();
            await downloading;
            Require(mpServer.MutationAttempts == 0, "取消 AniBT 下载仍然写入 MP");

            var input = Get<AutoSuggestBox>(panel, "AnimeSearchInput");
            var beforeRename = aniBt.SearchCount;
            var animeEditor = Descendants(input).OfType<TextBox>().Single();
            Require(animeEditor.Focus(FocusState.Keyboard), "番剧查询不能键盘聚焦");
            animeEditor.Text = "其他译名";
            await UntilAsync(() => panel.ViewModel.Browser.Rows.Count == 0);
            Require(panel.ViewModel.Episode == 4 && panel.ViewModel.Results.Count == 0, "改词没有作废旧结果或丢失分集范围");
            await LayoutAsync(panel);
            Require(input.Text == "其他译名" && aniBt.SearchCount == beforeRename, "番剧改词未同步或提前发起查询");
            var animeSubmit = RequireLabeledSearch(input);
            new ButtonAutomationPeer(animeSubmit).Invoke();
            await UntilAsync(() => panel.ViewModel.Results.Count == 2 && !panel.ViewModel.Busy);
            Require(aniBt.SearchCount == beforeRename + 1 && panel.ViewModel.Episode == 4, "提交番剧检索次数或分集范围错误");
            await panel.ViewModel.Results[0].OpenCommand.ExecuteAsync(null);
            await panel.ViewModel.ShowAllEpisodesCommand.ExecuteAsync(null);
            Require(aniBt.Requests.Last() == "/api/anime/groups?bgmId=123" && panel.ViewModel.Episode is null,
                "查看全部集数没有移除 RSS 分集条件");
            Require(mpServer.Requests.All(path => !path.Contains("/search/", StringComparison.Ordinal)) && fixture.Actions.Plays == 0,
                "AniBT 查询借用了 MoviePilot 搜索或触发播放");
        }
        finally
        {
            menu?.Hide();
            missingDialog?.Hide();
            foreach (var dialog in OpenDownloads()) dialog.Hide();
            panel.Release();
            Call(shell, "StopMoviePilotMonitoring");
            Call(shell, "ReleaseContent");
            shell.SignInRoot.Detach();
            _root.Children.Remove(panel);
            _root.Children.Remove(anchor);
            _root.Children.Remove(shell);
            _window.TopMost = topMost;
        }

        IEnumerable<MoviePilotDownloadDialog> OpenDownloads() => VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot)
            .SelectMany(popup => Descendants(popup.Child)).OfType<MoviePilotDownloadDialog>().Distinct();

        async Task<MoviePilotDownloadDialog> DownloadDialogAsync()
        {
            await UntilAsync(() => OpenDownloads().Any());
            return OpenDownloads().Single();
        }
    }
}
