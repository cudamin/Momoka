using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Services;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private static async Task RequireChevronAsync(Button button, bool open, int arc = 180)
    {
        var icon = Descendants(button).OfType<FontIcon>().Single(item => item.Visibility == Visibility.Visible
            && item.Glyph == (arc == 90 ? "\uE76C" : "\uE70D"));
        await UntilAsync(() => ChevronMotion.GetIsOpen(icon) == open && ChevronMotion.CurrentBoard(icon) is null);
        var angle = (icon.RenderTransform as RotateTransform)?.Angle;
        Require(ChevronMotion.GetIsOpen(icon) == open && angle == (open ? arc : 0),
            $"{button.Name} 开合箭头与实际状态不一致，展开={open}，角度={angle}");
    }

    // 在真实排序按钮上取生产时钟的中间帧，再在同一帧关菜单，验证折返、禁动画和焦点。
    private async Task CheckSortChevronAsync(Button button, FontIcon icon)
    {
        using var preference = new ProbeMotionScope();
        HomeMotion.ApplyPreference(true);
        var menu = button.Flyout;
        Require(button.Focus(FocusState.Keyboard) && !menu.IsOpen, "排序菜单必须从键盘焦点、关闭状态开始");
        var animate = HomeMotion.DecorativeAnimationsEnabled && !new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;
        // 弹层建模板可能超过箭头的整段时长，在生产开合事件之后立即冻结，随后等首帧。
        void PauseTurn(object? sender, object args) => ChevronMotion.CurrentBoard(icon)?.Pause();
        if (animate) menu.Opening += PauseTurn;
        try
        {
            InvokeButton(button);
            await UntilAsync(() => menu.IsOpen && OpenMenuPopups().Length > 0);
            Require(ChevronMotion.GetIsOpen(icon),
                $"排序菜单已开，箭头没有跟随，附加属性={ChevronMotion.GetFollowFlyout(icon)}，加载={icon.IsLoaded}，变换={icon.RenderTransform?.GetType().Name}");
        }
        finally { menu.Opening -= PauseTurn; }
        if (animate)
        {
            var turn = ChevronMotion.CurrentBoard(icon) ?? throw new InvalidOperationException(
                $"排序菜单未启动箭头旋转，变换={icon.RenderTransform?.GetType().Name}，局部值={icon.ReadLocalValue(UIElement.RenderTransformProperty)?.GetType().Name}，尺寸={icon.ActualWidth}，加载={icon.IsLoaded}");
            var rotation = (RotateTransform)icon.RenderTransform;
            var samples = new List<double>();
            foreach (var ms in new[] { 0, 36, 90 })
            {
                turn.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(ms));
                await Task.Delay(60);
                samples.Add(rotation.Angle);
                await SaveProbeScreenAsync($"sort-chevron-{ms:000}-screen.png", OpenMenuPopups());
            }
            Require(Math.Abs(samples[0]) < 0.1 && samples[1] > 0 && samples[1] < samples[2] && samples[2] < 180,
                "排序箭头中间帧不连续：" + string.Join(",", samples));
            menu.Closed += PauseTurn;
            try
            {
                menu.Hide();
                await UntilAsync(() => !menu.IsOpen && !ChevronMotion.GetIsOpen(icon));
            }
            finally { menu.Closed -= PauseTurn; }
            var reverse = ChevronMotion.CurrentBoard(icon) ?? throw new InvalidOperationException("关闭排序菜单未折返");
            reverse.SeekAlignedToLastTick(TimeSpan.Zero);
            await Task.Delay(45);
            Require(Math.Abs(samples[^1] - rotation.Angle) < 0.1, "排序菜单反向跳回了起点");
            await WritePerformanceEvidenceAsync("sort-chevron.json", new { samples, reverse = rotation.Angle });
        }
        else menu.Hide();
        HomeMotion.ApplyPreference(false);
        await UntilAsync(() => !menu.IsOpen && OpenMenuPopups().Length == 0);
        await RequireChevronAsync(button, false);
        Require(ReferenceEquals(FocusManager.GetFocusedElement(button.XamlRoot), button), "关闭菜单后焦点未归还排序按钮");
        InvokeButton(button);
        await UntilAsync(() => menu.IsOpen && ChevronMotion.GetIsOpen(icon) && OpenMenuPopups().Length > 0);
        Require(ChevronMotion.CurrentBoard(icon) is null, "关闭动画后重新打开排序菜单仍有动效");
        await RequireChevronAsync(button, true);
        menu.Hide();
        await UntilAsync(() => !menu.IsOpen && OpenMenuPopups().Length == 0);
        await RequireChevronAsync(button, false);
    }

    private async Task CheckSelectionCountAsync(TextBlock count, Action select, bool increasing, string screen,
        params Popup[] popups)
    {
        using var preference = new ProbeMotionScope();
        HomeMotion.ApplyPreference(true);
        var before = count.Text;
        Require(count.IsLoaded && count.ActualHeight > 0 && LibraryMotion.CurrentBoard(count) is null,
            $"{count.Name} 尚未显示或初次显示已播放计数");
        select();
        await UntilAsync(() => count.Text != before);
        if (!HomeMotion.DecorativeAnimationsEnabled || new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast)
        {
            Require(LibraryMotion.CurrentBoard(count) is null, $"{count.Name} 未尊重系统动画偏好");
            return;
        }
        var board = LibraryMotion.CurrentBoard(count) ?? throw new InvalidOperationException($"{count.Name} 计数变化没有反馈");
        board.Pause();
        try
        {
            var movement = (CompositeTransform)count.RenderTransform;
            board.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(15));
            await Task.Delay(45);
            var first = movement.TranslateY;
            await SaveProbeScreenAsync(screen, popups);
            board.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(70));
            await Task.Delay(45);
            var second = movement.TranslateY;
            Require((increasing ? first > 0 : first < 0) && Math.Abs(second) < Math.Abs(first),
                $"{count.Name} 计数方向或回位异常，{first} 到 {second}");
            File.AppendAllText(Path.Combine(_options.Paths.LogDirectory, "library-motion.txt"),
                $"{count.Name} 15ms={first:0.###} 70ms={second:0.###} 增加={increasing}\n");
        }
        finally { board.Resume(); }
        await UntilAsync(() => LibraryMotion.CurrentBoard(count) is null);
        Require(count.RenderTransform is not CompositeTransform, $"{count.Name} 计数未复位");
    }

    // 保留实际控件触发的轨道，两个方向分别检查。旧观察器第一次通知就会销毁常规轨道。
    private static void CheckGpuSwitchDuringMotion(string name, Func<bool> current)
    {
        using var original = new ProbeMotionScope();
        var level = HomeMotion.PreferenceLevel;
        Require(HomeMotion.AnimationsEnabled && current(), $"{name} 尚未开始，无法验证执行路径切换");
        HomeMotion.ApplyPreference(level, !HomeMotion.GpuPreferenceEnabled);
        Require(!original.IsCurrent && HomeMotion.PreferenceLevel == level && current(), $"{name} 被同档 GPU 切换打断");
        original.Restore();
        Require(original.IsCurrent && current(), $"{name} 被 GPU 偏好恢复打断");
    }

    // 独立动画由合成器推进，UI 线程轮询可能只读到基值。冻结生产时钟取样后恢复正常收尾。
    private async Task SampleLibraryMotionAsync(string name, FrameworkElement target, Func<double> read,
        Microsoft.UI.Xaml.Media.Animation.Storyboard? board = null, bool switchGpu = false, string? screen = null)
    {
        try
        {
            await UntilAsync(() => (board ??= LibraryMotion.CurrentBoard(target) ?? HomeMotion.CurrentBoard(target)
                ?? GlyphPulse.CurrentBoard(target) ?? VisibilityReveal.CurrentBoard(target)) is not null);
        }
        catch (TimeoutException)
        {
            throw new InvalidOperationException($"{name} 未启动，{target.Name} {target.GetType().Name}，尺寸 {target.ActualWidth}×{target.ActualHeight}，变换 {target.RenderTransform?.GetType().Name}");
        }
        board!.Pause();
        try
        {
            board.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(15));
            await Task.Delay(45);
            var first = read();
            if (switchGpu)
            {
                if (HomeMotion.IsReduced)
                    Require(board.Children.Count > 0 && board.Children.All(track => track is DoubleAnimation
                        && track.Duration.TimeSpan == TimeSpan.FromMilliseconds(100)), $"{name} 仍有长回弹或附加关键帧");
                var transform = target.RenderTransform;
                CheckGpuSwitchDuringMotion(name, () => ReferenceEquals(board, LibraryMotion.CurrentBoard(target))
                    && ReferenceEquals(transform, target.RenderTransform));
            }
            if (screen is not null) await SaveProbeScreenAsync(screen);
            board.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(70));
            await Task.Delay(45);
            var second = read();
            File.AppendAllText(Path.Combine(_options.Paths.LogDirectory, "library-motion.txt"),
                $"{name}  15ms={first:0.####}  70ms={second:0.####}  档位={HomeMotion.EffectiveLevel}  轨道={board.Children.Count}  GPU往返验证={switchGpu}\n");
            Require(Math.Abs(first - second) > .0001, $"{name} 两帧没有变化 {first} → {second}");
        }
        finally
        {
            if (!switchGpu || ReferenceEquals(board, LibraryMotion.CurrentBoard(target))) board.Resume();
        }
    }

    private async Task LibraryMotionAsync()
    {
        using var fixture = CreateFixture();
        var server = new LibraryBatchServer(MediaServerKind.Emby, await FixtureImageAsync());
        fixture.Transport.Reply = server.ReplyAsync;
        await fixture.SelectAsync("library-motion.invalid");
        var capabilities = new ServerCapabilities(fixture.Session);
        await capabilities.ProbeAsync();
        fixture.Actions.MenuPermissions = scope => capabilities.PermissionsFor(scope.Key);
        var frame = new Frame { CacheSize = 2 };
        using var preference = new ProbeMotionScope();
        _root.Children.Add(frame);
        try
        {
            ResizeProbeClient(1060, 820);
            HomeMotion.ApplyPreference(true);
            var request = fixture.LibraryRoot("电影", "1", "movies", fixture.Session.Capture());
            Require(frame.Navigate(typeof(LibraryPage), request, new SuppressNavigationTransitionInfo()), "匿名电影库导航失败");
            var page = (LibraryPage)frame.Content;
            var view = page.ViewModel;
            await UntilAsync(() => page.IsReady && !view.Busy && view.Cards.Count == 3);
            await LayoutAsync(page);
            var animated = HomeMotion.AnimationsEnabled;
            await VerifyFilterCacheReturnAsync(frame, page, closing: false);
            if (animated) await VerifyFilterCacheReturnAsync(frame, page, closing: true);
            var tabs = Get<WrapRow>(page, "LibrarySections").Children.OfType<ToggleButton>().ToArray();
            var pill = Get<Border>(page, "SectionPill");
            var items = tabs.Single(tab => Equals(tab.Tag, LibrarySection.Items));
            var favorites = tabs.Single(tab => Equals(tab.Tag, LibrarySection.Favorites));
            await UntilAsync(() => favorites.IsLoaded && favorites.ActualWidth > 0 && page.XamlRoot.IsHostVisible);
            Require(favorites.Focus(FocusState.Keyboard) && ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), favorites),
                "分类签没有键盘焦点");
            Toggle(favorites);
            var slides = animated && !new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;
            if (slides)
                await SampleLibraryMotionAsync("分类滑动", pill, () => Transform(pill)?.TranslateX ?? 0,
                    switchGpu: true, screen: "library-motion-pill-full.png");
            await UntilAsync(() => view.Section == LibrarySection.Favorites && !view.Busy);
            var focused = FocusManager.GetFocusedElement(page.XamlRoot) as FrameworkElement;
            Require(ReferenceEquals(focused, favorites) && favorites.FocusState != FocusState.Unfocused && favorites.IsChecked == true,
                $"换分类丢失焦点或选择，选中={favorites.IsChecked}，焦点={favorites.FocusState}，加载={favorites.IsLoaded}，当前={focused?.GetType().Name}/{focused?.Name}/{focused?.Tag}");
            Toggle(items);
            await UntilAsync(() => view.Section == LibrarySection.Items && !view.Busy && pill.Visibility == Visibility.Collapsed);
            Require(tabs.Single(tab => tab.IsChecked == true) == items && Settled(pill) && !pill.IsHitTestVisible,
                "反向切换没有回到影片或滑块拦截输入");
            RequirePageTab(items);
            if (slides)
            {
                using var full = new ProbeMotionScope();
                HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, HomeMotion.GpuPreferenceEnabled);
                Require(favorites.Focus(FocusState.Keyboard), "精简分类签无法聚焦");
                Toggle(favorites);
                await SampleLibraryMotionAsync("精简分类滑动", pill, () => Transform(pill)?.TranslateX ?? 0,
                    switchGpu: true, screen: "library-motion-pill-reduced.png");
                await UntilAsync(() => view.Section == LibrarySection.Favorites && !view.Busy && Settled(pill));
                Require(ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), favorites)
                    && favorites.IsChecked == true && pill.Visibility == Visibility.Collapsed && !pill.IsHitTestVisible,
                    "精简分类签抢焦点、残留底色或拦截输入");
                Toggle(items);
                await UntilAsync(() => view.Section == LibrarySection.Items && !view.Busy && Settled(pill));
                RequirePageTab(items);
            }

            Invoke(Get<Button>(page, "SortButton"));
            await UntilAsync(() => page.SortList.IsLoaded && page.SortList.Items.Count > 0);
            var active = page.SortList.Items.OfType<ViewModels.SortEntry>().Single(entry => entry.IsChecked);
            page.SortList.ScrollIntoView(active);
            Button? arrow = null;
            await UntilAsync(() => (arrow = Descendants(page.SortList).OfType<Button>()
                .FirstOrDefault(button => button.Tag is EmbySortOption && button.Visibility == Visibility.Visible)) is not null);
            var indicator = Get<FontIcon>(page, "SortArrow");
            var glyph = indicator.Glyph;
            Invoke(arrow!);
            if (animated) await SampleLibraryMotionAsync("升降序翻转", indicator, () => Transform(indicator)?.Rotation ?? 0);
            await UntilAsync(() => !view.Busy && Settled(indicator) && indicator.Glyph != glyph);
            Require(view.SortDescending != active.Descending && view.SortGlyph == indicator.Glyph, "排序方向与箭头不同步");
            Get<Flyout>(page, "SortMenu").Hide();
            await UntilAsync(() => !page.SortList.IsLoaded);

            Invoke(Get<Button>(page, "FilterButton"));
            await UntilAsync(() => page.FilterOverlay.Visibility == Visibility.Visible);
            var surface = (FrameworkElement)page.FilterPane.Content;
            if (animated) await SampleLibraryMotionAsync("面板展开", surface, () => Scale(surface));
            await UntilAsync(() => page.OverlayMotionSettled);
            var favorite = Descendants(page.FilterPane).OfType<ToggleSwitch>().Single(toggle => AutomationProperties.GetName(toggle) == "收藏");
            Toggle(favorite);
            await UntilAsync(() => !view.Busy && view.FilterCount == 1);
            await SaveSettledFrameAsync(page, "library-motion-filter.png");
            var chips = Get<WrapRow>(page, "LibraryFilterChips");
            var badge = Get<InfoBadge>(page, "FilterBadge");
            Invoke(page.FilterScrim);
            if (animated)
                await SampleLibraryMotionAsync("筛选徽章", badge, () => Scale(badge));
            await UntilAsync(() => page.FilterOverlay.Visibility == Visibility.Collapsed && Settled(badge));
            Require(badge.Value == 1 && badge.ActualWidth > 0 && chips.Visibility == Visibility.Collapsed && chips.ActualHeight == 0,
                $"Emby 媒体库生效筛选仍铺出标签行（{chips.Visibility}，{chips.ActualHeight}）");
            await SaveSettledFrameAsync(page, "library-motion-results.png");
            view.ClearFiltersCommand.Execute(null);
            await UntilAsync(() => !view.Busy && view.FilterCount == 0 && chips.Visibility == Visibility.Collapsed);

            var settings = Get<Button>(page, "LibrarySettingsButton");
            Invoke(settings);
            await UntilAsync(() => page.SettingsOverlay.Visibility == Visibility.Visible && page.OverlayMotionSettled);
            var panel = page.SettingsPane;
            await LayoutAsync(panel);
            panel.SetCardSize(LibraryCardSize.Large);
            if (animated) await SampleLibraryMotionAsync("图像大小", panel.SizeCombo, () => Scale(panel.SizeCombo));
            await UntilAsync(() => !view.Busy && Settled(panel.SizeCombo) && view.CardSize == LibraryCardSize.Large);
            var row = panel.FieldRows.Children.OfType<Grid>().First();
            var toggle = row.Children.OfType<ToggleSwitch>().Single();
            var label = row.Children.OfType<TextBlock>().Single();
            Require(toggle.Style == PanelToken<Style>("EgPanelSwitchStyle") && toggle.MinHeight == PanelRowHeight
                && PanelVisible(PanelPart<Grid>(toggle, "SwitchAreaGrid")), "动态字段开关没有使用媒体库面板样式");
            var wasOn = toggle.IsOn;
            Toggle(toggle);
            if (animated) await SampleLibraryMotionAsync("显示字段", label, () => Transform(label)?.TranslateX ?? 0);
            await UntilAsync(() => !view.Busy && toggle.IsOn != wasOn && Settled(label));
            Require(view.Display.Fields.SequenceEqual(panel.Current.Fields), "字段开关没有同步到媒体库");
            panel.SetView(LibraryView.List);
            if (animated) await SampleLibraryMotionAsync("设置重排", panel.GroupSection, () => Transform(panel.GroupSection)?.TranslateY ?? 0);
            await UntilAsync(() => !view.Busy && panel.SizeSection.Visibility == Visibility.Collapsed && view.View == LibraryView.List);
            using (new ProbeMotionScope())
            {
                HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, HomeMotion.GpuPreferenceEnabled);
                panel.SetView(LibraryView.Poster);
                if (animated)
                    await SampleLibraryMotionAsync("精简设置重排", panel.GroupSection,
                        () => Transform(panel.GroupSection)?.TranslateY ?? 0, switchGpu: true);
                await UntilAsync(() => !view.Busy && Settled(panel.GroupSection) && panel.SizeSection.ActualHeight > 0);
            }
            await SaveSettledFrameAsync(page, "library-motion-settings.png");
            Invoke(page.SettingsScrim);
            await UntilAsync(() => page.SettingsOverlay.Visibility == Visibility.Collapsed);

            var wall = Get<ItemsView>(page, "CardWall");
            var container = Descendants(wall).OfType<ItemContainer>().First(value => value.Child is PosterCard { Card: not null });
            var card = (PosterCard)container.Child;
            Require(container.Focus(FocusState.Keyboard), "多选入口的海报没有获得键盘焦点");
            Button? more = null;
            await UntilAsync(() => (more = Get<Button?>(card, "MoreButton")) is { IsLoaded: true, ActualWidth: > 0 }
                && Get<Grid>(card, "Hover").Visibility == Visibility.Visible);
            new ButtonAutomationPeer(more!).Invoke();
            MenuFlyoutItem? select = null;
            await UntilAsync(() => (select = VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot)
                .SelectMany(popup => Descendants(popup.Child)).OfType<MenuFlyoutItem>()
                .FirstOrDefault(item => AutomationProperties.GetAutomationId(item) == "LibrarySelectItem")) is not null);
            new MenuFlyoutItemAutomationPeer(select!).Invoke();
            var count = Get<TextBlock>(page, "LibrarySelectionCount");
            await UntilAsync(() => wall.SelectedItems.Count == 1 && count.ActualHeight > 0);
            await LayoutAsync(count);
            new AppBarButtonAutomationPeer(Get<AppBarButton>(page, "LibrarySelectLoaded")).Invoke();
            if (animated) await SampleLibraryMotionAsync("多选计数", count, () => Transform(count)?.TranslateY ?? 0);
            await UntilAsync(() => wall.SelectedItems.Count == 3 && Settled(count) && count.Text.Contains('3'));
            await SaveSettledFrameAsync(page, "library-motion-selection.png");
            new AppBarButtonAutomationPeer(Get<AppBarButton>(page, "LibraryEndSelection")).Invoke();
            await UntilAsync(() => wall.SelectionMode == ItemsViewSelectionMode.None && wall.SelectedItems.Count == 0);

            ResizeProbeClient(760, 740);
            await LayoutAsync(page);
            Invoke(settings);
            await UntilAsync(() => page.SettingsOverlay.Visibility == Visibility.Visible);
            HomeMotion.ApplyPreference(false);
            Require(Settled((FrameworkElement)panel.Content) && page.OverlayMotionSettled,
                "中途关动画没有立即复位");
            panel.SetView(LibraryView.List);
            Require(panel.SizeSection.Visibility == Visibility.Collapsed && Settled(panel.GroupSection),
                "禁动画仍等待设置重排");
            Invoke(page.SettingsScrim);
            await UntilAsync(() => page.SettingsOverlay.Visibility == Visibility.Collapsed);
            Toggle(favorites);
            await UntilAsync(() => view.Section == LibrarySection.Favorites && !view.Busy);
            Require(pill.Visibility == Visibility.Collapsed && Settled(pill) && favorites.IsChecked == true,
                "禁动画仍留下分类滑块");
            Require(server.Writes.Count == 0 && server.ExtendedWrites.Count == 0 && fixture.Actions.Plays == 0,
                "动效流程产生了媒体写入或播放");
            await File.AppendAllTextAsync(Path.Combine(_options.Paths.LogDirectory, "library-motion.txt"),
                $"动画开关 {animated}，缩放 {page.XamlRoot.RasterizationScale}，反向、焦点、禁动画和零媒体写入通过\n");
        }
        finally
        {
            if (frame.Content is LibraryPage page) page.Release();
            _root.Children.Remove(frame);
            preference.Restore();
            ResizeInspect(1420, 980);
        }

        static CompositeTransform? Transform(FrameworkElement target) => target.RenderTransform as CompositeTransform;
        static bool Settled(FrameworkElement target) => LibraryMotion.CurrentBoard(target) is null
            && target.RenderTransform is null or MatrixTransform { Matrix.IsIdentity: true };
        static double Scale(FrameworkElement target) => (Transform(target)?.ScaleX ?? 1) - 1;
        static void Invoke(FrameworkElement target) =>
            ((IInvokeProvider)FrameworkElementAutomationPeer.CreatePeerForElement(target).GetPattern(PatternInterface.Invoke)).Invoke();
        static void Toggle(FrameworkElement target) =>
            ((IToggleProvider)FrameworkElementAutomationPeer.CreatePeerForElement(target).GetPattern(PatternInterface.Toggle)).Toggle();
    }

    private async Task VerifyFilterCacheReturnAsync(Frame frame, LibraryPage page, bool closing)
    {
        var filter = Get<Button>(page, "FilterButton");
        var stage = closing ? "closing" : "open";
        new ButtonAutomationPeer(filter).Invoke();
        await UntilAsync(() => page.FilterOverlay.Visibility == Visibility.Visible && page.OverlayMotionSettled);
        var motion = Get<SurfaceMotion>(page, "_filterMotion");
        if (closing)
        {
            new ButtonAutomationPeer(page.FilterScrim).Invoke();
            await UntilAsync(() => !motion.IsShown && motion.IsAnimating);
            var board = motion.CurrentBoard!;
            board.Pause();
            board.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(70));
        }
        await SaveReturnFrameAsync(frame, $"motion25filter-{stage}-before.png");
        Require(page.ViewModel.NavigationReuseEligible && page.FilterOverlay.Visibility == Visibility.Visible
            && motion.IsAnimating == closing, "筛选离页前没有进入指定状态 " + stage);

        Require(frame.Navigate(typeof(Page), null, new SuppressNavigationTransitionInfo()), "筛选离页失败");
        Require(page.FilterOverlay.Visibility == Visibility.Collapsed && page.OverlayMotionSettled,
            "离页未同步收起筛选遮罩或撤销动画 " + stage);
        await LayoutAsync((Page)frame.Content);
        await UntilAsync(() => !page.IsLoaded);
        frame.GoBack(new SuppressNavigationTransitionInfo());
        Require(ReferenceEquals(frame.Content, page), "返回未复用缓存根库，无法验证筛选残留");
        await LayoutAsync(page);
        await UntilAsync(() => page.IsLoaded && page.IsReady && !page.ViewModel.Busy && filter.ActualWidth > 0);
        var point = filter.TransformToVisual(_root).TransformPoint(new(filter.ActualWidth / 2, filter.ActualHeight / 2));
        var hits = VisualTreeHelper.FindElementsInHostCoordinates(point, _root).ToArray();
        Require(page.FilterOverlay.Visibility == Visibility.Collapsed && page.OverlayMotionSettled
            && hits.Contains(filter) && !hits.Contains(page.FilterScrim), "缓存根库返回后筛选遮罩仍拦截输入 " + stage);
        await SaveReturnFrameAsync(frame, $"motion25filter-{stage}-return.png");
    }
}
