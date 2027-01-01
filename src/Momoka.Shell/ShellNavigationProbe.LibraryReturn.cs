using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Momoka.Emby;
using Momoka.Shell.Interop;
using Momoka.Shell.Presentation;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    // 从首页的真实库卡进入，在分页后的非行首卡上打开详情。返回后只读，不补滚动或焦点。
    private async Task LibraryReturnAsync()
    {
        await RunLibraryReturnAsync(viaDisplay: false);
        await RunLibraryReturnAsync(viaDisplay: true);
        await CompactMissingSourceAsync();
    }

    private async Task CompactMissingSourceAsync()
    {
        using var fixture = await CreateFixture().SelectDefaultAsync();
        var episode = Episode("a");
        episode.SeriesName = Series().Name;
        episode.ParentIndexNumber = 1;
        var image = await FixtureImageAsync(400, 600);
        fixture.Transport.Reply = DetailReplies([episode, Season("a"), Series()], _ => image, episode,
            getOnlyMessage: "紧凑单集只允许读取匿名详情");
        await WithProbeFrameAsync(async frame =>
        {
            ResizeProbeClient(760, 900);
            Require(frame.Navigate(typeof(DetailPage), DetailRequest.For(fixture.Services, episode)), "单集详情导航失败");
            var page = (DetailPage)frame.Content;
            page.AttachWindow(_window!);
            await UntilAsync(() => page.IsReady && page.ViewModel.IsCompact);
            await LayoutAsync(page);
            var value = Get<TextBlock>(page, "CompactAudioText");
            var picker = Get<EgPicker>(page, "AudioPicker");
            RequireMissingSource(page, value, picker);
            await SaveProbeScreenAsync("library-route-episode-missing-screen.png");

            episode.MediaSources = [ResponsiveSource()];
            await page.ViewModel.ReloadAsync();
            await LayoutAsync(page);
            Require(((FrameworkElement)value.Parent).Visibility == Visibility.Collapsed
                && picker is { Visibility: Visibility.Visible, ActualWidth: > 0, SelectedItem: TrackRow }
                && ReferenceEquals(picker.SelectedItem, page.ViewModel.SelectedAudio) && fixture.Actions.Plays == 0,
                "响应恢复后紧凑音轨选择器或原有自动行未恢复");
            await SaveProbeScreenAsync("library-route-episode-recovered-screen.png");
        });
    }

    private static void RequireMissingSource(DetailPage page, TextBlock value, EgPicker picker)
    {
        Require(page.ViewModel.PlayTarget is not null && page.ViewModel.AudioTracks.Count == 0
            && page.ViewModel.SelectedAudio is null && picker.Visibility == Visibility.Collapsed
            && value is { IsLoaded: true, Visibility: Visibility.Visible, ActualWidth: > 0, ActualHeight: > 0 }
            && value.Text == Localization.UiText.Translate("未知"), "未返回媒体源时音频行空白或仍提供空列表");
    }


    private static LibraryDetailIdentity ReadLibraryDetail(DetailPage page) =>
        new((page.NavigationRequest as DetailRequest)?.Item.IdentityKey, page.CurrentItem?.IdentityKey);

    private async Task CheckLibraryDetailFocusAsync(ShellPage shell, DetailPage page, string prefix, int width, string identity, List<string> failures)
    {
        var body = Get<ScrollView>(page, "Body");
        var readings = new List<object>();
        Record("entry", body);
        // 自动分区仅验证程序移焦。即使目标相同，也不能把 Pointer 或程序导航写成真实 Tab。
        var next = FocusManager.TryMoveFocus(FocusNavigationDirection.Next,
            new FindNextElementOptions { SearchRoot = shell.XamlRoot.Content });
        await LayoutAsync(page);
        await SaveProbeScreenAsync($"{prefix}-{width}-next-screen.png");
        Record("next", Get<Button>(page, "ColumnWatchedButton"));
        if (!next || !ReferenceEquals(shell.Pages.Content, page)) failures.Add($"{width} 向前移动一次焦点失败或离开详情");
        await WritePerformanceEvidenceAsync($"{prefix}-{width}-focus.json", new { width, identity, next, readings, input = "programmatic", physicalTab = false });

        void Record(string stage, Control expected)
        {
            var current = FocusManager.GetFocusedElement(shell.XamlRoot) as FrameworkElement;
            var bounds = current is { IsLoaded: true } ? Bounds(current, _root) : default;
            var fits = bounds.Width > 0 && bounds.Height > 0 && bounds.Left >= -1 && bounds.Top >= -1
                && bounds.Right <= _root.ActualWidth + 1 && bounds.Bottom <= _root.ActualHeight + 1;
            var onTarget = ReferenceEquals(current, expected);
            var detail = ReadLibraryDetail(page);
            readings.Add(new
            {
                stage,
                name = current?.Name,
                expected = expected.Name,
                detail,
                onTarget,
                fits,
                state = (current as Control)?.FocusState.ToString(),
                body.IsTabStop,
                body.VerticalOffset,
                bounds.X,
                bounds.Y,
                bounds.Width,
                bounds.Height
            });
            if (!detail.Matches(identity)) failures.Add($"{width} 详情 {stage} 导航或载入条目改变");
            if (!fits || !onTarget || body.IsTabStop || Math.Abs(body.VerticalOffset) > 1
                || stage == "entry" && body.FocusState != FocusState.Keyboard)
                failures.Add($"{width} 详情 {stage} 焦点 {current?.Name}，预期 {expected.Name} 可见、置顶且不新增停靠点");
        }
    }

    // 复用原匿名分页、打开详情和只读返回检查。正反方向各自从新导航到的正文开始，不程序搬回起点。
    private async Task LibraryDetailKeyboardAsync()
    {
        Require(_options.InspectShell && !DualScreenProbe.IsPaired, "详情按键只在独立匿名检查台观察");
        var run = Guid.NewGuid().ToString("N");
        foreach (var direction in new[] { FocusNavigationDirection.Next, FocusNavigationDirection.Previous })
        {
            await RunLibraryReturnAsync(viaDisplay: false, direction, run);
            await RunLibraryReturnAsync(viaDisplay: true, direction, run);
        }
    }

    private async Task ObserveLibraryDetailTabAsync(ShellPage shell, DetailPage page, string prefix, int width,
        FocusNavigationDirection direction, string run, int step, string identity)
    {
        var reverse = direction == FocusNavigationDirection.Previous;
        var body = Get<ScrollView>(page, "Body");
        // 此夹具无可播放源。正文首个可用操作是已看。商店详情的面包屑收起，正文之前是标题栏账号。
        var expected = reverse ? Get<Button>(shell, "AccountButton") : Get<Button>(page, "ColumnWatchedButton");
        var root = shell.XamlRoot;
        var window = _window!;
        var id = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(window.Handle);
        var record = new LibraryDetailFirstTab(reverse);
        var readings = new List<object>();
        var prompt = new TextBlock
        {
            Style = (Style)Application.Current.Resources["EgBodyStyle"],
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(12, 0, 12, 24),
            TextWrapping = TextWrapping.Wrap,
            IsHitTestVisible = false
        };
        AutomationProperties.SetAutomationId(prompt, "LibraryDetailKeyboardInstruction");
        AutomationProperties.SetLiveSetting(prompt, AutomationLiveSetting.Polite);
        static string Describe(object? item) => item is FrameworkElement element
            ? $"{element.GetType().Name}/{element.Name}" : item?.GetType().Name ?? "none";
        long Foreground() => Native.GetForegroundWindow() == window.Handle ? window.Handle.ToInt64() : 0;
        bool Current() => record.Current && Native.GetForegroundWindow() == window.Handle
            && Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(id, Microsoft.UI.Windowing.DisplayAreaFallback.Nearest).IsPrimary
            && ReferenceEquals(shell.Pages.Content, page) && ReadLibraryDetail(page).Matches(identity)
            && ReferenceEquals(page.XamlRoot, root) && ReferenceEquals(body.XamlRoot, root)
            && ReferenceEquals(expected.XamlRoot, root) && expected is { IsLoaded: true, IsEnabled: true, IsTabStop: true }
            && !body.IsTabStop && Math.Abs(body.VerticalOffset) <= 1;
        bool On(Control target)
        {
            var box = Bounds(target, _root);
            return ReferenceEquals(FocusManager.GetFocusedElement(root), target) && target.FocusState == FocusState.Keyboard
                && box.Width > 0 && box.Height > 0 && box.Left >= -1 && box.Top >= -1
                && box.Right <= _root.ActualWidth + 1 && box.Bottom <= _root.ActualHeight + 1;
        }
        void Activated(bool active) { if (!active) record.Invalidate(); }
        void Key(object sender, KeyRoutedEventArgs args)
        {
            if (args.Key is Windows.System.VirtualKey.Shift or Windows.System.VirtualKey.LeftShift or Windows.System.VirtualKey.RightShift) return;
            var source = args.OriginalSource;
            var fromBody = false;
            for (var node = source as DependencyObject; node is not null; node = VisualTreeHelper.GetParent(node))
                if (ReferenceEquals(node, body)) { fromBody = true; break; }
            var tab = args.Key == Windows.System.VirtualKey.Tab;
            var shift = Native.ShiftHeld;
            var control = Native.CtrlHeld;
            var alt = Native.AltHeld;
            var repeated = args.KeyStatus.WasKeyDown;
            record.Press(tab, shift, control, alt, repeated, Current() && fromBody && On(body));
            readings.Add(new
            {
                stage = "press",
                tab,
                shift,
                control,
                alt,
                repeated,
                fromBody,
                source = Describe(source),
                focus = Describe(FocusManager.GetFocusedElement(root)),
                state = body.FocusState.ToString(),
                foreground = Foreground(),
                record.ValidKey
            });
        }
        void Getting(object sender, GettingFocusEventArgs args)
        {
            record.Move(Current() && args.InputDevice == FocusInputDeviceKind.Keyboard && args.FocusState == FocusState.Keyboard,
                args.Direction == direction, ReferenceEquals(args.OldFocusedElement, body), ReferenceEquals(args.NewFocusedElement, expected));
            readings.Add(new
            {
                stage = "move",
                device = args.InputDevice.ToString(),
                direction = args.Direction.ToString(),
                state = args.FocusState.ToString(),
                old = Describe(args.OldFocusedElement),
                proposed = Describe(args.NewFocusedElement),
                foreground = Foreground(),
                record.ValidMove
            });
        }
        void Capture(string stage)
        {
            var actual = FocusManager.GetFocusedElement(root) as Control;
            var bounds = actual is { IsLoaded: true } ? Bounds(actual, _root) : default;
            readings.Add(new
            {
                stage,
                detail = ReadLibraryDetail(page),
                actual = Describe(actual),
                state = actual?.FocusState.ToString(),
                foreground = Foreground(),
                body.IsTabStop,
                body.VerticalOffset,
                bounds.X,
                bounds.Y,
                bounds.Width,
                bounds.Height,
                scale = root.RasterizationScale
            });
        }
        var passed = false;
        var path = $"{prefix}-{width}-focus.json";
        Task SaveAsync() => WritePerformanceEvidenceAsync(path, new
        {
            run,
            process = Environment.ProcessId,
            hwnd = window.Handle.ToInt64(),
            step,
            width,
            identity,
            direction = direction.ToString(),
            expected = expected.Name,
            record.Keys,
            record.Moves,
            record.ValidKey,
            record.ValidMove,
            record.Current,
            physicalTab = passed,
            readings
        });
        KeyEventHandler key = Key;
        _root.Children.Add(prompt);
        try
        {
            shell.AddHandler(UIElement.PreviewKeyDownEvent, key, handledEventsToo: true);
            shell.GettingFocus += Getting;
            window.FocusChanged += Activated;
            Capture("entry");
            Require(Current() && On(body), "详情首键开始前正文未持有主屏键盘焦点");
            await SaveAsync();
            Require(Current() && On(body) && record.Keys == 0 && record.Moves == 0, "详情首键提示前已有输入或移焦");
            prompt.Text = $"第 {step}/6 步  {width} DIP  请按一次 {(reverse ? "Shift+Tab" : "Tab")}，勿按确认键。";
            await UntilAsync(() => !Current() || record.Keys != 0 || record.Moves != 0, attempts: 2400);
            prompt.Visibility = Visibility.Collapsed;
            await WaitForDiagnosticsFrameAsync();
            Capture("settled");
            var beforeShot = Current() && On(expected);
            if (Current()) await SaveProbeScreenAsync($"{prefix}-{width}-tab-screen.png");
            Capture("after");
            passed = beforeShot && record.Complete(Current() && On(expected));
            Require(passed, $"详情 {direction} 首键、目标或持焦状态不符，详见 {path}");
        }
        finally
        {
            window.FocusChanged -= Activated;
            shell.GettingFocus -= Getting;
            shell.RemoveHandler(UIElement.PreviewKeyDownEvent, key);
            _root.Children.Remove(prompt);
            await SaveAsync();
        }
    }

    private async Task RunLibraryReturnAsync(bool viaDisplay, FocusNavigationDirection? direction = null, string? run = null)
    {
        const int total = 180;
        using var fixture = CreateFixture();
        var library = ProbeLibrary("return", "匿名电影库", poster: "cover");
        library.Subviews = [];
        var movies = HomeMovies("return-", total);
        // 相邻两片同名。即使误开了邻片，标题检查也会通过，必须另核来源及条目身份。
        for (var i = 1; i < movies.Length; i += 2) movies[i - 1].Name = movies[i].Name;
        var poster = await StoreCarouselPictureAsync(2, 400, 600);
        var backdrop = await StoreCarouselPictureAsync(3);
        var reads = new List<int>();
        var failures = new List<string>();
        var observations = new List<object>();
        var phase = "主页";
        var prefix = viaDisplay ? "library-route" : "library-return";
        if (direction is not null) prefix += direction == FocusNavigationDirection.Next ? "-key-next" : "-key-previous";
        var controls = new List<object>();
        var held = Pending<bool>();
        var release = Pending<bool>();
        fixture.Settings.AggregateMode = false;
        fixture.Settings.Ui.ShowHomeBanner = false;
        fixture.Settings.Ui.HomeRows = HomeLayout.Save(HomeLayout.Plan(null, [library]));
        var reply = WithImages(path => path.Contains("/Backdrop", StringComparison.Ordinal) ? backdrop : poster,
            (request, path) =>
            {
                if (path.EndsWith("/Views", StringComparison.Ordinal)) return Json(new { Items = new[] { library }, TotalRecordCount = 1 });
                if (path.EndsWith("/Items/Latest", StringComparison.Ordinal)) return Json(movies.Take(5));
                if (path.EndsWith("/Items/Resume", StringComparison.Ordinal) || path.EndsWith("/Shows/NextUp", StringComparison.Ordinal))
                    return Json(new ItemsResult());
                if (path.EndsWith("/Items", StringComparison.Ordinal))
                {
                    if (Query(request, "ParentId") != library.Id) return Json(new ItemsResult());
                    var start = int.Parse(Query(request, "StartIndex") ?? "0", CultureInfo.InvariantCulture);
                    var limit = int.Parse(Query(request, "Limit") ?? "30", CultureInfo.InvariantCulture);
                    reads.Add(start);
                    return Json(new ItemsResult { Items = movies.Skip(start).Take(limit).ToList(), TotalRecordCount = total });
                }
                if (path.Contains("/Items/return-", StringComparison.Ordinal) && movies.FirstOrDefault(movie =>
                    movie.Id == path[(path.LastIndexOf('/') + 1)..]) is { } film) return Json(film);
                return null;
            }, "详情往返只允许读取匿名片库");
        fixture.Transport.Reply = reply;
        await fixture.SelectAsync($"{prefix}.invalid");
        using var extra = new ServiceCollection().BuildServiceProvider();
        var shell = new ShellPage();
        var actions = new KeyboardJourneyActions(shell);
        using var preference = new ProbeMotionScope();
        try
        {
            ResizeProbeClient(1280, 800);
            shell.Attach(new KeyboardJourneyServices(fixture.Services, extra, actions));
            Field(shell, "_window", _window);
            _root.Children.Add(shell);
            await shell.StartAsync();
            await UntilAsync(() => shell.Pages.Content is HomePage { IsReady: true } && HomeButton() is not null, 240);
            Invoke(HomeButton()!);
            var back = Get<Button>(shell, "BackButton");
            phase = "滚动分页";
            var page = await ReadyAsync();
            var wall = Get<ItemsView>(page, "CardWall");
            var scroll = wall.ScrollView!;
            while (page.ViewModel.WindowEnd < 120)
            {
                var end = page.ViewModel.WindowEnd;
                var height = scroll.ScrollableHeight;
                await ScrollToNextPageAsync(scroll, () => page.ViewModel.WindowEnd > end && !page.ViewModel.Busy
                    && scroll.ScrollableHeight > height && scroll.State == ScrollingInteractionState.Idle);
            }
            Require(reads.Any(index => index > 0), "未通过滚动读取后续卡片");
            foreach (var width in viaDisplay ? new[] { 760 } : new[] { 1280, 760 })
            {
                phase = $"{width} 选择非行首卡";
                var before = await ReadyAsync();
                var view = before.ViewModel;
                var columns = view.GridColumns;
                Require(columns > 1 && view.View == LibraryView.Poster, "不是多列海报墙");
                wall = Get<ItemsView>(before, "CardWall");
                scroll = wall.ScrollView!;
                var repeater = Descendants(wall).OfType<ItemsRepeater>().First();
                var target = 75 / columns * columns + columns - 1 - view.WindowStart;
                Require(target > 0 && target < view.Cards.Count, "中段卡片不在已读窗口内");
                var card = view.Cards[target];
                var identity = card.Item.IdentityKey;
                var sameTitleIdentity = view.Cards.FirstOrDefault(other => other.Title == card.Title
                    && other.Item.IdentityKey != identity)?.Item.IdentityKey;
                Require(sameTitleIdentity is not null, "未载入另一张同名海报");
                if (viaDisplay)
                {
                    phase = "切换视图";
                    var lead = target - target % columns;
                    var leadIdentity = view.Cards[lead].Item.IdentityKey;
                    wall.StartBringItemIntoView(lead, new BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = 0 });
                    await UntilAsync(() => repeater.TryGetElement(lead) is ItemContainer row && InViewport(row, scroll)
                        && Math.Abs(Y(row, scroll)) < 2 && scroll.State == ScrollingInteractionState.Idle);
                    foreach (var mode in new[] { LibraryView.List, LibraryView.Poster })
                    {
                        phase = $"显示设置切换 {mode}";
                        Invoke(Get<Button>(before, "LibrarySettingsButton"));
                        await UntilAsync(() => before.SettingsOverlay.Visibility == Visibility.Visible && before.OverlayMotionSettled);
                        var combo = before.SettingsPane.ViewCombo;
                        Require(combo.Focus(FocusState.Keyboard), "显示设置的视图选择框不能获得焦点");
                        combo.IsDropDownOpen = true;
                        var option = combo.Items.OfType<ComboBoxItem>().Single(item => item.Tag is LibraryView value && value == mode);
                        await UntilAsync(() => combo.IsDropDownOpen && option.IsLoaded && option.ActualHeight > 0);
                        var peer = new ComboBoxItemDataAutomationPeer(option, new ComboBoxAutomationPeer(combo));
                        ((Microsoft.UI.Xaml.Automation.Provider.ISelectionItemProvider)peer.GetPattern(PatternInterface.SelectionItem)).Select();
                        combo.IsDropDownOpen = false;
                        await UntilAsync(() => !combo.IsDropDownOpen && view.View == mode && !view.Busy && HomeMotion.CurrentBoard(wall) is null);
                        Invoke(before.SettingsScrim);
                        await UntilAsync(() => before.SettingsOverlay.Visibility == Visibility.Collapsed);
                        await ReadyAsync();
                        await SaveProbeScreenAsync($"{prefix}-{mode}-screen.png");
                        var leadIndex = view.Cards.ToList().FindIndex(item => item.Item.IdentityKey == leadIdentity);
                        // 列表的行首应可见，同行末项可能已在屏外。只在目标可见时核对它的实际模板。
                        var anchor = leadIndex >= 0 ? repeater.TryGetElement(leadIndex) as ItemContainer : null;
                        var visibleLead = anchor is not null && InViewport(anchor, scroll) ? BoundIdentity(anchor, mode) : null;
                        var sameRow = visibleLead == leadIdentity;
                        var targetIdentity = target < view.Cards.Count ? view.Cards[target].Item.IdentityKey : null;
                        var cell = targetIdentity is null ? null : repeater.TryGetElement(target) as ItemContainer;
                        var targetVisible = cell is not null && InViewport(cell, scroll);
                        var visibleTarget = targetVisible ? BoundIdentity(cell!, mode) : null;
                        controls.Add(new
                        {
                            stage = phase,
                            lead,
                            leadIndex,
                            leadIdentity,
                            visibleLead,
                            sameRow,
                            target,
                            targetIdentity,
                            targetVisible,
                            visibleTarget,
                            mode = view.View.ToString(),
                            scroll.VerticalOffset
                        });
                        Require(sameRow && targetIdentity == identity && (!targetVisible || visibleTarget == identity)
                            && (mode == LibraryView.Poster ? wall.Layout is UniformGridLayout : wall.Layout is StackLayout),
                            $"{mode} 布局、行首或目标影片不符");
                    }
                    phase = "海报操作层";
                    Require(view.Cards[target].Item.IdentityKey == identity, "视图切换后原卡片身份改变");
                }
                wall.StartBringItemIntoView(target, new BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = 0.4 });
                await UntilAsync(() => repeater.TryGetElement(target) is ItemContainer row && InViewport(row, scroll)
                    && Painted(row, identity) && scroll.State == ScrollingInteractionState.Idle);
                var container = (ItemContainer)repeater.TryGetElement(target);
                if (viaDisplay) await FocusPosterActionsAsync(Descendants(container).OfType<PosterCard>().Single());
                else Require(container.Focus(FocusState.Keyboard), "中段卡片不能聚焦");
                await UntilAsync(() => ReferenceEquals(FocusManager.GetFocusedElement(before.XamlRoot), container)
                    && container.FocusState == FocusState.Keyboard && wall.CurrentItemIndex == target
                    && scroll.State == ScrollingInteractionState.Idle && InViewport(container, scroll));
                await SaveProbeScreenAsync($"{prefix}-{width}-before-screen.png");
                if (viaDisplay) ObserveCover("海报操作层", container, identity);
                var y = Y(container, scroll);
                var offset = scroll.VerticalOffset;
                Require(offset > scroll.ViewportHeight && repeater.GetElementIndex(container) == target && Painted(container, identity),
                    "打开详情前的卡片位置或身份变化");
                var history = (LibraryRequest)before.NavigationRequest!;
                phase = $"{width} 打开详情";
                new ItemContainerAutomationPeer(container).Invoke();
                await UntilAsync(() => shell.Pages.Content is DetailPage { IsReady: true } detail
                    && Get<TextBlock>(detail, "TitleText").Text == card.Title && back.IsEnabled && back.IsLoaded, 240);
                var saved = new
                {
                    history.AnchorIndex,
                    history.AnchorY,
                    history.AnchorColumns,
                    history.AnchorIdentityKey,
                    openedIdentity = history.OpenedCard?.Identity,
                    sameIdentity = history.AnchorIdentityKey == identity,
                    opening = history.OpenedCard?.Identity == identity,
                    keyboard = history.OpenedCard?.Keyboard,
                    history.ScrollOffset
                };
                var detailPage = (DetailPage)shell.Pages.Content;
                var detailAtEntry = ReadLibraryDetail(detailPage);
                if (!detailAtEntry.FromKeyboard(identity, history.AnchorIdentityKey, history.OpenedCard))
                    failures.Add($"{width} 键盘打开的卡片、记录的锚点、详情请求或载入的影片不一致");
                if (width != 1280) ResizeProbeClient(width, 800);
                await UntilAsync(() => Math.Abs(_root.ActualWidth - width) < 1);
                await SaveProbeScreenAsync($"{prefix}-{width}-detail-screen.png");
                Require(ReferenceEquals(shell.Pages.Content, detailPage) && ReadLibraryDetail(detailPage).Matches(identity),
                    $"{width} 详情布局后不再对应原影片");
                RequireMissingSource(detailPage, Get<TextBlock>(detailPage, "ColumnAudioText"), Get<EgPicker>(detailPage, "ColumnAudioPicker"));
                if (direction is { } firstKey)
                {
                    phase = $"{width} 详情首键 {firstKey}";
                    var step = (firstKey == FocusNavigationDirection.Next ? 0 : 3) + (viaDisplay ? 3 : width == 1280 ? 1 : 2);
                    await ObserveLibraryDetailTabAsync(shell, detailPage, prefix, width, firstKey, run!, step, identity);
                }
                else await CheckLibraryDetailFocusAsync(shell, detailPage, prefix, width, identity, failures);
                var detailBeforeBack = ReadLibraryDetail(detailPage);
                if (!ReferenceEquals(shell.Pages.Content, detailPage) || !detailBeforeBack.Matches(identity))
                    failures.Add($"{width} 返回前详情已离开或影片改变");
                phase = $"{width} 返回片库";
                if (viaDisplay)
                {
                    // 只暂缓服务边界的原卡海报，保留列表、其他卡片和生产图片路径。
                    var path = $"/Items/{card.Item.Id}/Images/Primary";
                    fixture.Transport.Reply = async (request, token) =>
                    {
                        if (request.RequestUri!.AbsolutePath.Contains(path, StringComparison.Ordinal))
                        {
                            held.TrySetResult(true);
                            await release.Task.WaitAsync(token).ConfigureAwait(false);
                        }
                        return await reply(request, token).ConfigureAwait(false);
                    };
                }
                Invoke(back);
                var after = await ReadyAsync();
                var returnedWall = Get<ItemsView>(after, "CardWall");
                var returnedScroll = returnedWall.ScrollView!;
                var returnedRepeater = Descendants(returnedWall).OfType<ItemsRepeater>().First();
                // 空闲可能先于异步定位、换列后的图片重读和焦点交还。保留早期实屏并独立记录收尾。
                var elapsed = System.Diagnostics.Stopwatch.StartNew();
                var resize = Get<Microsoft.UI.Dispatching.DispatcherQueueTimer>(after, "_gridResize");
                var samples = new List<object>();
                double previous = double.NaN;
                var stable = 0;
                void Sample(string stage)
                {
                    var item = returnedRepeater.TryGetElement(target) as ItemContainer;
                    var cover = item is null ? null : Descendants(item).OfType<PosterCard>().FirstOrDefault();
                    var restoring = Get<bool>(after, "_restoringAnchor");
                    var offsetNow = returnedScroll.VerticalOffset;
                    var quiet = !restoring && !resize.IsRunning && !after.ViewModel.Busy
                        && returnedScroll.State == ScrollingInteractionState.Idle
                        && Math.Abs(previous - offsetNow) <= 1 && offsetNow >= -1 && offsetNow <= returnedScroll.ScrollableHeight + 1
                        && cover?.Card?.ImagePending != true && cover?.PosterArrivalRunning != true;
                    stable = quiet ? stable + 1 : 0;
                    previous = offsetNow;
                    samples.Add(new
                    {
                        stage,
                        ms = elapsed.ElapsedMilliseconds,
                        restoring,
                        resizing = resize.IsRunning,
                        offsetNow,
                        returnedScroll.ScrollableHeight,
                        top = item is { IsLoaded: true } ? Y(item, returnedScroll) : (double?)null,
                        current = returnedWall.CurrentItemIndex,
                        state = returnedScroll.State.ToString(),
                        pending = cover?.Card?.ImagePending,
                        fading = cover?.PosterArrivalRunning,
                        focus = (FocusManager.GetFocusedElement(after.XamlRoot) as FrameworkElement)?.Name,
                        stable
                    });
                }
                Sample("ready");
                await SaveProbeScreenAsync($"{prefix}-{width}-early-screen.png");
                Sample("early");
                if (viaDisplay)
                {
                    // 页面就绪早于返回后的图片重读。等匿名 HTTP 真正到达后再检查暂缓，保留原超时。
                    await UntilAsync(() => held.Task.IsCompleted
                        && returnedRepeater.TryGetElement(target) is ItemContainer
                        && after.ViewModel.Cards[target].ImagePending);
                    var delayed = returnedRepeater.TryGetElement(target) as ItemContainer;
                    var pending = held.Task.IsCompleted && delayed is not null && after.ViewModel.Cards[target].ImagePending;
                    controls.Add(new { stage = "原卡海报暂缓", requested = held.Task.IsCompleted, pending });
                    if (!pending) failures.Add("未实际暂缓原卡海报");
                    if (delayed is not null) ObserveCover("海报待图", delayed, identity);
                    release.TrySetResult(true);
                }
                // 等待读数稳定，不以目标索引、焦点、Y 或图片成功作为退出条件。错位也会如实落盘。
                for (var i = 0; i < 80 && stable < 3; i++) { await Task.Delay(40); Sample("settle"); }
                if (stable < 3) failures.Add($"{width} 视口或图片在限时内未稳定");
                await SaveProbeScreenAsync($"{prefix}-{width}-after-screen.png");
                Sample("after");
                if (stable < 4) failures.Add($"{width} 截图期间视口或图片又变化");
                var index = after.ViewModel.Cards.ToList().FindIndex(item => item.Item.IdentityKey == identity);
                var row = index >= 0 ? returnedRepeater.TryGetElement(index) as ItemContainer : null;
                var focus = FocusManager.GetFocusedElement(after.XamlRoot) as FrameworkElement;
                var visible = row is not null && InViewport(row, returnedScroll);
                var painted = row is not null && Painted(row, identity);
                if (viaDisplay && row is not null) ObserveCover("海报到达", row, identity);
                var focused = row is { FocusState: FocusState.Keyboard } && ReferenceEquals(focus, row);
                var current = returnedWall.CurrentItemIndex;
                var returnedIdentity = row is null ? null : BoundIdentity(row, LibraryView.Poster);
                var focusedIdentity = focus is ItemContainer active ? BoundIdentity(active, LibraryView.Poster) : null;
                var currentIdentity = current >= 0 && current < after.ViewModel.Cards.Count
                    ? after.ViewModel.Cards[current].Item.IdentityKey : null;
                if (returnedIdentity != identity || focusedIdentity != identity || currentIdentity != identity)
                    failures.Add($"{width} 返回的海报、焦点或当前项不是原影片");
                var actualY = visible ? Y(row!, returnedScroll) : (double?)null;
                var returnedColumns = after.ViewModel.GridColumns;
                var neighbors = new List<object>();
                if (actualY is { } baseline && returnedWall.Layout is UniformGridLayout layout && returnedColumns > 0)
                {
                    var stride = layout.MinItemHeight + layout.MinRowSpacing;
                    var step = layout.MinItemWidth + layout.MinColumnSpacing;
                    var start = index - index % returnedColumns;
                    var left = returnedRepeater.TryGetElement(start) is ItemContainer leader
                        ? leader.TransformToVisual(returnedScroll).TransformPoint(new()).X : double.NaN;
                    // 只核对可见行，包含上下两行只露出海报或标题的部分，防止虚拟化把末卡单独排成一行。
                    for (var i = Math.Max(0, start - returnedColumns); i < Math.Min(after.ViewModel.Cards.Count, start + 2 * returnedColumns); i++)
                    {
                        var expectedY = baseline + (i / returnedColumns - index / returnedColumns) * stride;
                        if (expectedY + layout.MinItemHeight <= 0 || expectedY >= returnedScroll.ViewportHeight) continue;
                        var cell = returnedRepeater.TryGetElement(i) as ItemContainer;
                        var point = cell?.TransformToVisual(returnedScroll).TransformPoint(new());
                        var same = cell is { IsLoaded: true, ActualWidth: > 0 } && returnedRepeater.GetElementIndex(cell) == i
                            && Descendants(cell).OfType<PosterCard>().Any(p => p.Card?.Item.IdentityKey == after.ViewModel.Cards[i].Item.IdentityKey);
                        var aligned = same && point is { } position && Math.Abs(position.Y - expectedY) <= 3
                            && Math.Abs(position.X - left - (i % returnedColumns) * step) <= 3;
                        neighbors.Add(new { i, x = point?.X, y = point?.Y, expectedY, same, aligned });
                        if (!aligned) failures.Add($"{width} 第 {i + 1} 张卡缺失或错行");
                    }
                }
                if (neighbors.Count == 0) failures.Add($"{width} 未核对相邻卡片");
                observations.Add(new
                {
                    width,
                    columns,
                    returnedColumns,
                    identity,
                    target,
                    index,
                    y,
                    actualY,
                    offset,
                    saved,
                    sameTitleIdentity,
                    detailAtEntry,
                    detailBeforeBack,
                    returnedIdentity,
                    focusedIdentity,
                    currentIdentity,
                    samples,
                    neighbors,
                    returnedScroll.ViewportHeight,
                    returnedScroll.ScrollableHeight,
                    realized = row is not null,
                    first = returnedWall.TryGetItemIndex(0, 0, out var first) ? first : -1,
                    returnedScroll.VerticalOffset,
                    visible,
                    painted,
                    focused,
                    current,
                    control = focus?.GetType().Name,
                    name = focus?.Name,
                    state = (focus as Control)?.FocusState.ToString(),
                    reused = ReferenceEquals(before, after)
                });
                if (width == 760 && columns == after.ViewModel.GridColumns) failures.Add("未发生跨列数重排");
                if (!visible || !painted) failures.Add($"{width} 原卡片或海报不可见");
                if (width == 1280 && actualY is { } top && Math.Abs(top - y) > 3) failures.Add($"同宽返回原卡片偏移 {top - y:F1} DIP");
                if (!focused || current != index) failures.Add($"{width} 键盘焦点或当前项未回到原卡片");
            }
            Require(actions.Plays == 0 && fixture.Transport.Requests.All(r => r.StartsWith("GET ", StringComparison.Ordinal)),
                "详情往返触发了播放或写入");
            Require(failures.Count == 0, string.Join("；", failures));
        }
        finally
        {
            release.TrySetResult(true);
            Call(shell, "StopMoviePilotMonitoring");
            shell.Favorites.Dispose();
            RemoveProbeShell(shell);
            preference.Restore();
            await WritePerformanceEvidenceAsync($"{prefix}.json", new
            {
                phase,
                total,
                reads,
                observations,
                controls,
                failures,
                actions.Plays,
                run,
                process = Environment.ProcessId,
                direction = direction?.ToString()
            });
        }

        void ObserveCover(string stage, ItemContainer row, string identity)
        {
            var tile = Descendants(row).OfType<PosterCard>().Single();
            var surface = tile.ConnectedPosterSurface;
            var image = tile.ConnectedPoster;
            var source = image.Source as BitmapSource;
            var center = surface.TransformToVisual(_root).TransformPoint(new(surface.ActualWidth / 2, surface.ActualHeight / 2));
            var hit = VisualTreeHelper.FindElementsInHostCoordinates(center, _root).Contains(row);
            var same = tile.Card?.Item.IdentityKey == identity;
            var radius = surface.CornerRadius.TopLeft;
            var keyboard = row.FocusState == FocusState.Keyboard && ReferenceEquals(FocusManager.GetFocusedElement(row.XamlRoot), row);
            controls.Add(new
            {
                stage,
                identity = tile.Card?.Item.IdentityKey,
                hit,
                same,
                keyboard,
                center.X,
                center.Y,
                surface.ActualWidth,
                surface.ActualHeight,
                radius,
                stretch = image.Stretch.ToString(),
                width = source?.PixelWidth,
                height = source?.PixelHeight,
                pending = tile.Card?.ImagePending
            });
            if (!hit || !same || !keyboard || radius <= 0 || surface.ActualWidth <= 0 || surface.ActualHeight <= 0)
                failures.Add($"{stage} 的封面、命中或焦点异常");
        }

        Button? HomeButton() => shell.Pages.Content is HomePage home ? Descendants(home).OfType<Button>().FirstOrDefault(button =>
            button is { IsLoaded: true, IsEnabled: true, ActualWidth: > 0, ActualHeight: > 0, Content: PosterCard { Card: { } item } }
            && item.Item.Id == library.Id) : null;

        async Task<LibraryPage> ReadyAsync()
        {
            await UntilAsync(() => shell.Pages.Content is LibraryPage { IsReady: true, IsLoaded: true } panel
                && panel.HeadingText == library.Name && panel.ViewModel.TotalCount == total && !panel.ViewModel.Busy
                && Get<ItemsView>(panel, "CardWall") is
                {
                    Opacity: 1, ScrollView:
                    {
                        ViewportHeight: > 0, ScrollableHeight: > 0,
                        State: ScrollingInteractionState.Idle
                    }
                } cards && HomeMotion.CurrentBoard(cards) is null, 240);
            var current = (LibraryPage)shell.Pages.Content;
            await LayoutAsync(current);
            return current;
        }

        static double Y(FrameworkElement row, ScrollView scroll) => row.TransformToVisual(scroll).TransformPoint(new()).Y;

        static bool InViewport(ItemContainer row, ScrollView scroll) => row is { IsLoaded: true, ActualHeight: > 0 }
            && Y(row, scroll) >= -1 && Y(row, scroll) + row.ActualHeight <= scroll.ViewportHeight + 1;

        static string? BoundIdentity(ItemContainer row, LibraryView mode) => mode == LibraryView.List
            ? Descendants(row).OfType<EpisodeRow>().FirstOrDefault()?.Card?.Item.IdentityKey
            : Descendants(row).OfType<PosterCard>().FirstOrDefault()?.Card?.Item.IdentityKey;

        static bool Painted(ItemContainer row, string identity) => Descendants(row).OfType<PosterCard>().Any(poster =>
            poster.Card is { ImagePending: false } card && card.Item.IdentityKey == identity && !poster.PosterArrivalRunning
            && poster.ConnectedPoster is { ActualWidth: > 0, Source: BitmapSource { PixelWidth: > 0 } });
    }
}
