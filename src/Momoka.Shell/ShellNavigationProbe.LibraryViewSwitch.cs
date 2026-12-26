using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Momoka.Emby;
using Momoka.Shell.Views;
using Momoka.Shell.Presentation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task LibraryViewSwitchAsync()
    {
        const int total = 1000;
        using var fixture = CreateFixture();
        await fixture.SelectAsync("view-switch.invalid");
        var server = new LibraryBatchServer(MediaServerKind.Emby, await FixtureImageAsync());
        var reads = new List<int>();
        fixture.Transport.Reply = (request, token) =>
        {
            Require(request.Method == HttpMethod.Get, "视图切换只能读取匿名媒体库");
            if (Query(request, "ParentId") != "switch" || !request.RequestUri!.AbsolutePath.EndsWith("/Items", StringComparison.Ordinal))
                return server.ReplyAsync(request, token);
            var start = int.Parse(Query(request, "StartIndex") ?? "0", CultureInfo.InvariantCulture);
            var limit = int.Parse(Query(request, "Limit") ?? "100", CultureInfo.InvariantCulture);
            reads.Add(start);
            return Task.FromResult(Json(new ItemsResult
            {
                TotalRecordCount = total,
                Items = Enumerable.Range(start, Math.Clamp(total - start, 0, limit)).Select(i => new EmbyItem
                {
                    Id = $"switch-{i}",
                    Name = $"匿名影片 {i + 1}",
                    Type = EmbyItemType.Movie,
                    UserData = new(),
                    ImageTags = new() { ["Primary"] = "fixture" }
                }).ToList()
            }));
        };

        var frame = new Frame { CacheSize = 0 };
        var preference = HomeMotion.PreferenceEnabled;
        var failures = new List<string>();
        var readings = new List<object>();
        var scrollTrace = new List<object>();
        var panelFocus = new List<object>();
        object? keyboardEntry = null;
        ScrollView? tracedScroll = null;
        ItemsView? tracedWall = null;
        var phase = "首次进入";
        var extraReveals = new HashSet<string>();
        ItemsView? observed = null;
        long observer = 0;
        _root.Children.Add(frame);
        try
        {
            ResizeProbeClient(1060, 820);
            HomeMotion.ApplyPreference(true);
            var page = OpenLibrary();
            var view = page.ViewModel;
            var wall = Get<ItemsView>(page, "CardWall");
            await ReadyAsync(page, wall);
            Require(view.View == LibraryView.Poster, "匿名媒体库没有从海报开始");
            phase = "滚动分页";
            var scroll = wall.ScrollView!;
            while (view.WindowEnd < 500)
            {
                scroll.UpdateLayout();
                var height = scroll.ScrollableHeight;
                var end = view.WindowEnd;
                await ScrollToNextPageAsync(scroll, () => view.WindowEnd > end && !view.Busy
                    && scroll.ScrollableHeight > height && scroll.State == ScrollingInteractionState.Idle);
            }
            Require(reads.Any(start => start > 0), "没有通过滚动请求下一页");
            var repeater = Descendants(wall).OfType<ItemsRepeater>().First();
            var target = 450 / view.GridColumns * view.GridColumns;
            wall.StartBringItemIntoView(target, new BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = 0 });
            await UntilAsync(() => Visible(target) && Visible(target + 1) && Math.Abs(Y(target)) < 2
                && scroll.State == ScrollingInteractionState.Idle);

            phase = "海报菜单选择";
            var poster = Descendants(repeater.TryGetElement(target + 1)).OfType<PosterCard>().Single();
            var selected = poster.Card!.Item.IdentityKey;
            await FocusPosterActionsAsync(poster);
            new ButtonAutomationPeer(Get<Button>(poster, "MoreButton")).Invoke();
            MenuFlyoutItem? select = null;
            await UntilAsync(() => (select = VisualTreeHelper.GetOpenPopupsForXamlRoot(page.XamlRoot)
                .SelectMany(popup => Descendants(popup.Child)).OfType<MenuFlyoutItem>()
                .FirstOrDefault(item => AutomationProperties.GetAutomationId(item) == "LibrarySelectItem")) is not null);
            new MenuFlyoutItemAutomationPeer(select!).Invoke();
            await UntilAsync(() => wall.SelectedItems.Count == 1 && !select!.IsLoaded && Visible(target));
            Require(repeater.TryGetElement(target) is ItemContainer first && first.Focus(FocusState.Keyboard), "首行无法接收键盘焦点");
            await UntilAsync(() => Visible(target) && scroll.State == ScrollingInteractionState.Idle
                && ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), repeater.TryGetElement(target)));
            Require(wall.TryGetItemIndex(0, 0, out var anchor) && anchor > 0 && Visible(anchor), "未取得库中段的首个可见条目");
            var identity = view.Cards[anchor].Item.IdentityKey;
            var focused = view.Cards[target].Item.IdentityKey;
            var loadedAnchor = view.Cards[anchor];
            var readCount = reads.Count;
            CheckReading("初始海报", LibraryView.Poster);
            await SaveProbeScreenAsync("library-switch-before-screen.png");
            tracedScroll = scroll;
            scroll.BringingIntoView += OnBringing;
            scroll.ScrollCompleted += OnCompleted;
            tracedWall = wall;
            wall.GotFocus += OnWallFocus;

            phase = "海报转列表";
            await OpenSettingsAsync();
            var panel = page.SettingsPane;
            SwitchFromCombo(LibraryView.List);
            if (HomeMotion.AnimationsEnabled)
                await SampleLibraryMotionAsync("整墙切换", wall, () => wall.Opacity);
            await CloseSettingsAsync();
            CheckReading(phase, LibraryView.List);
            await SaveProbeScreenAsync("library-switch-list-screen.png");
            CheckReading(phase + "拍屏后", LibraryView.List);

            phase = "列表快速往返";
            await OpenSettingsAsync();
            SwitchFromCombo(LibraryView.Poster);
            SwitchFromCombo(LibraryView.List);
            SwitchFromCombo(LibraryView.Poster);
            await CloseSettingsAsync();
            CheckReading(phase, LibraryView.Poster);
            await SaveProbeScreenAsync("library-switch-poster-screen.png");
            CheckReading(phase + "拍屏后", LibraryView.Poster);

            phase = "禁动画往返";
            HomeMotion.ApplyPreference(false);
            foreach (var next in new[] { LibraryView.List, LibraryView.Poster, LibraryView.List, LibraryView.Poster })
            {
                await OpenSettingsAsync();
                SwitchFromCombo(next);
                Require(HomeMotion.CurrentBoard(wall) is null && wall.Opacity == 1 && wall.IsHitTestVisible,
                    "关闭动画后仍启动整墙入场或遮挡输入");
                await CloseSettingsAsync();
                CheckReading(phase, next);
                await SaveProbeScreenAsync($"library-switch-disabled-{next}-{readings.Count}-screen.png");
                CheckReading(phase + "拍屏后", next);
            }
            if (reads.Skip(readCount).Contains(0) || !view.Cards.Contains(loadedAnchor))
                failures.Add("仅切换海报和列表却重读首页或替换原卡");

            phase = "主动移焦";
            await OpenSettingsAsync();
            SwitchFromCombo(LibraryView.List);
            Invoke(page.SettingsScrim);
            await UntilAsync(() => page.SettingsOverlay.Visibility == Visibility.Collapsed);
            var other = Get<Button>(page, "SortButton");
            Require(other.Focus(FocusState.Keyboard), "无法主动移到排序按钮");
            await ReadyAsync(page, wall);
            Require(ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), other), "换视图结束后抢走用户已转移的焦点");
            readings.Add(new { phase, focus = other.Name });
            var fromToolbar = ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), other) && other.FocusState == FocusState.Keyboard;
            Require(fromToolbar, "进入设置前键盘焦点没有留在排序按钮");
            await OpenSettingsAsync();
            // 从工具栏经下拉项返回海报。ItemsView 首次接收焦点会定位当前项，分两步检查进入和移焦。
            var combo = panel.ViewCombo;
            combo.IsDropDownOpen = true;
            var option = combo.Items.OfType<ComboBoxItem>().Single(item => item.Tag is LibraryView.Poster);
            await UntilAsync(() => combo.IsDropDownOpen && option.IsLoaded && option.ActualHeight > 0);
            var peer = new ComboBoxItemDataAutomationPeer(option, new ComboBoxAutomationPeer(combo));
            ((Microsoft.UI.Xaml.Automation.Provider.ISelectionItemProvider)peer.GetPattern(PatternInterface.SelectionItem)).Select();
            combo.IsDropDownOpen = false;
            await UntilAsync(() => !combo.IsDropDownOpen && view.View == LibraryView.Poster);
            await CloseSettingsAsync();
            var targetIndex = target + 1;
            await UntilAsync(() => Visible(target) && Visible(targetIndex));
            var entry = (ItemContainer)repeater.TryGetElement(target);
            Require(entry.Focus(FocusState.Keyboard), "设置关闭后不能从工具栏进入首行");
            await LayoutAsync(wall);
            await ReadyAsync(page, wall);
            var entryIndex = repeater.GetElementIndex(entry);
            Require(entryIndex == target && ReferenceEquals(entry, FocusManager.GetFocusedElement(page.XamlRoot))
                && entry.FocusState == FocusState.Keyboard && Visible(target) && Visible(targetIndex)
                && view.Cards[entryIndex].Item.IdentityKey == focused, "从工具栏进入时首行焦点、可见性或卡片身份不符");
            var active = (ItemContainer)repeater.TryGetElement(targetIndex);
            Require(active.Focus(FocusState.Keyboard), "设置关闭后不能主动聚焦第二张卡片");
            await LayoutAsync(wall);
            await ReadyAsync(page, wall);
            var currentIndex = repeater.GetElementIndex(active);
            var focusIndex = FocusManager.GetFocusedElement(page.XamlRoot) is ItemContainer row ? repeater.GetElementIndex(row) : -1;
            var visible = Visible(targetIndex);
            keyboardEntry = new { entryIndex, targetIndex, currentIndex, focusIndex, visible, selected = active.IsSelected, fromToolbar };
            Require(visible && ReferenceEquals(repeater.TryGetElement(targetIndex), active) && targetIndex == currentIndex
                && currentIndex == focusIndex && active.FocusState == FocusState.Keyboard && active.IsSelected
                && view.Cards[currentIndex].Item.IdentityKey == selected, "主动进入已选卡片后移焦、错行或选择丢失");
            HomeMotion.ApplyPreference(true);

            phase = "显示字段";
            await OpenSettingsAsync();
            panel.SetField(LibraryField.Director, true);
            await UntilAsync(() => !view.Busy && view.Fields.Contains(LibraryField.Director));
            phase = "图像大小";
            panel.SetCardSize(LibraryCardSize.Large);
            await UntilAsync(() => !view.Busy && view.CardSize == LibraryCardSize.Large);
            await CloseSettingsAsync();
            phase = "调整窗口";
            ResizeProbeClient(760, 740);
            await UntilAsync(() => Math.Abs(page.ActualWidth - 760) < 1 && scroll.ViewportWidth is > 0 and <= 760);
            await ReadyAsync(page, wall);

            phase = "准备表格列";
            await OpenSettingsAsync();
            foreach (var field in new[] { LibraryField.Title, LibraryField.Genres, LibraryField.Overview, LibraryField.Tagline, LibraryField.Studios })
                panel.SetField(field, true);
            await UntilAsync(() => !view.Busy && view.Cards.Count > 0);
            phase = "切换表格";
            panel.SetView(LibraryView.Table);
            await CloseSettingsAsync();
            await UntilAsync(() => page.TableScroll.ScrollableWidth > 1);
            page.TableScroll.ChangeView(140, null, null, disableAnimation: true);
            await UntilAsync(() => page.TableScroll.HorizontalOffset > 1);
            readings.Add(new { phase, page.TableScroll.HorizontalOffset });

            phase = "关动画换列表";
            await OpenSettingsAsync();
            panel.SetView(LibraryView.List);
            HomeMotion.ApplyPreference(false);
            Require(HomeMotion.CurrentBoard(wall) is null && wall.Opacity == 1 && wall.IsHitTestVisible,
                "中断整墙入场后透明度或命中未恢复");
            panel.SetView(LibraryView.Poster);
            panel.SetView(LibraryView.List);
            await CloseSettingsAsync();
            Require(wall.Layout is StackLayout && page.TableScroll.HorizontalScrollMode == ScrollMode.Disabled,
                "禁动画切到列表后仍沿用表格横滚");

            phase = "恢复已保存视图";
            HomeMotion.ApplyPreference(true);
            page.Release();
            frame.Content = null;
            var restored = OpenLibrary();
            var restoredWall = Get<ItemsView>(restored, "CardWall");
            await ReadyAsync(restored, restoredWall);
            Require(restored.ViewModel.View == LibraryView.List && restoredWall.Layout is StackLayout,
                "重新进入媒体库没有恢复最后选择的列表");
            Require(fixture.Actions.Plays == 0 && fixture.Transport.Requests.All(r => r.StartsWith("GET ", StringComparison.Ordinal)),
                "视图切换触发了播放或写入");
            if (extraReveals.Count > 0) failures.Add("额外整墙入场：" + string.Join('、', extraReveals));
            Require(failures.Count == 0, string.Join("；", failures));

            double Y(int index) => repeater.TryGetElement(index).TransformToVisual(scroll).TransformPoint(new()).Y;
            bool Visible(int index) => index >= 0 && repeater.TryGetElement(index) is FrameworkElement { IsLoaded: true, ActualHeight: > 0 } row
                && Y(index) < scroll.ViewportHeight && Y(index) + row.ActualHeight > 0;

            void SwitchFromCombo(LibraryView next)
            {
                var clearedWithFocus = 0;
                void OnClearing(ItemsRepeater sender, ItemsRepeaterElementClearingEventArgs args)
                {
                    if (args.Element is ItemContainer { FocusState: not FocusState.Unfocused }) clearedWithFocus++;
                }
                repeater.ElementClearing += OnClearing;
                try { panel.SetView(next); }
                finally { repeater.ElementClearing -= OnClearing; }
                var keptFocus = ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), panel.ViewCombo);
                scrollTrace.Add(new { phase, next = next.ToString(), clearedWithFocus, keptFocus });
                Require(keptFocus && clearedWithFocus == 0,
                    $"{phase}切到{next}时选择框失焦或焦点跳到回收行，带焦回收 {clearedWithFocus} 次");
                CheckPanelFocus("切换后", next);
            }

            async Task OpenSettingsAsync()
            {
                Invoke(Get<Button>(page, "LibrarySettingsButton"));
                await UntilAsync(() => page.SettingsOverlay.Visibility == Visibility.Visible && page.OverlayMotionSettled);
                Require(page.SettingsPane.ViewCombo.Focus(FocusState.Keyboard), "视图选择框不能接收键盘焦点");
                await UntilAsync(() => ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), page.SettingsPane.ViewCombo));
            }

            void CheckPanelFocus(string point, LibraryView expected)
            {
                var current = FocusManager.GetFocusedElement(page.XamlRoot) as FrameworkElement;
                var inPanel = ReferenceEquals(current, panel.ViewCombo);
                panelFocus.Add(new { phase, point, view = view.View.ToString(), current = current?.Name, inPanel });
                if (!inPanel || view.View != expected)
                    failures.Add($"{phase}{point}视图或焦点错误，预期 {expected}，实际为 {view.View} {current?.GetType().Name}/{current?.Name}");
            }

            async Task CloseSettingsAsync()
            {
                await UntilAsync(() => !view.Busy && view.Cards.Count > 0 && HomeMotion.CurrentBoard(wall) is null);
                if (phase is "海报转列表" or "列表快速往返" or "禁动画往返") CheckPanelFocus("关闭前", view.View);
                Invoke(page.SettingsScrim);
                await UntilAsync(() => page.SettingsOverlay.Visibility == Visibility.Collapsed);
                await ReadyAsync(page, wall);
            }

            void CheckReading(string label, LibraryView expected)
            {
                var anchorIndex = view.Cards.ToList().FindIndex(card => card.Item.IdentityKey == identity);
                var focusIndex = view.Cards.ToList().FindIndex(card => card.Item.IdentityKey == focused);
                var selectedIds = wall.SelectedItems.OfType<CardItem>().Select(card => card.Item.IdentityKey).ToArray();
                var focus = FocusManager.GetFocusedElement(page.XamlRoot) as FrameworkElement;
                var onItem = Visible(focusIndex) && repeater.TryGetElement(focusIndex) is ItemContainer container
                    && ReferenceEquals(container, focus) && container.FocusState == FocusState.Keyboard;
                var selectionOk = selectedIds.SequenceEqual([selected]) && wall.SelectionMode == ItemsViewSelectionMode.Multiple
                    && repeater.TryGetElement(target + 1) is ItemContainer { IsSelected: true };
                var visible = Visible(anchorIndex);
                readings.Add(new
                {
                    label,
                    view = view.View.ToString(),
                    loaded = view.Cards.Count,
                    identity,
                    anchorIndex,
                    actualIndex = wall.TryGetItemIndex(0, 0, out var first) ? first : -1,
                    focusIndex = focus is ItemContainer focusedRow ? repeater.GetElementIndex(focusedRow) : -1,
                    visible,
                    anchorY = visible ? Y(anchorIndex) : (double?)null,
                    scroll.VerticalOffset,
                    selected,
                    selectedIds,
                    selectionOk,
                    focused,
                    onItem,
                    focus = focus?.Name,
                    control = focus?.GetType().Name
                });
                if (view.View != expected || (expected == LibraryView.Poster ? wall.Layout is not UniformGridLayout : wall.Layout is not StackLayout))
                    failures.Add(label + "视图错误");
                if (!visible) failures.Add($"{label}锚点不可见，索引 {anchorIndex}，共载入 {view.Cards.Count} 项");
                if (!selectionOk) failures.Add(label + "选择丢失");
                if (!onItem) failures.Add(label + "键盘焦点未返回原条目");
            }
        }
        finally
        {
            if (tracedScroll is not null)
            {
                tracedScroll.BringingIntoView -= OnBringing;
                tracedScroll.ScrollCompleted -= OnCompleted;
            }
            if (tracedWall is not null) tracedWall.GotFocus -= OnWallFocus;
            observed?.UnregisterPropertyChangedCallback(UIElement.OpacityProperty, observer);
            if (frame.Content is LibraryPage page) page.Release();
            _root.Children.Remove(frame);
            HomeMotion.ApplyPreference(preference);
            ResizeInspect(1420, 980);
            await WritePerformanceEvidenceAsync("library-view-switch.json", new { phase, total, readings, reads, scrollTrace, panelFocus, keyboardEntry, extraReveals, failures });
        }

        void OnWallFocus(object sender, RoutedEventArgs args)
        {
            if (sender is ItemsView { XamlRoot: { } root } wall && FocusManager.GetFocusedElement(root) is ItemContainer row
                && Descendants(wall).OfType<ItemsRepeater>().FirstOrDefault() is { } repeater)
                scrollTrace.Add(new { phase, gotFocus = repeater.GetElementIndex(row), wall.CurrentItemIndex });
        }

        void OnBringing(ScrollView sender, ScrollingBringingIntoViewEventArgs args) =>
            scrollTrace.Add(new { phase, args.CorrelationId, args.TargetVerticalOffset, sender.VerticalOffset, target = args.RequestEventArgs.TargetElement?.GetType().Name });

        void OnCompleted(ScrollView sender, ScrollingScrollCompletedEventArgs args) =>
            scrollTrace.Add(new { phase, args.CorrelationId, sender.VerticalOffset });

        LibraryPage OpenLibrary()
        {
            observed?.UnregisterPropertyChangedCallback(UIElement.OpacityProperty, observer);
            Require(frame.Navigate(typeof(LibraryPage), new LibraryRequest
            {
                Services = fixture.Services,
                Title = "匿名媒体库视图切换",
                Source = fixture.Session.Capture(),
                ParentId = "switch",
                CollectionType = "movies",
                Section = LibrarySection.Items
            }, new SuppressNavigationTransitionInfo()), "匿名媒体库导航失败");
            var page = frame.Content as LibraryPage ?? throw new InvalidOperationException("导航后未找到匿名媒体库页面");
            observed = Get<ItemsView>(page, "CardWall");
            observer = observed.RegisterPropertyChangedCallback(UIElement.OpacityProperty, (sender, _) =>
            {
                if (((ItemsView)sender).Opacity < 1 && phase is not ("海报转列表" or "列表快速往返" or "切换表格" or "关动画换列表"))
                    extraReveals.Add(phase);
            });
            return page;
        }

        static async Task ReadyAsync(LibraryPage page, ItemsView wall)
        {
            // 匿名请求可能先于 XAML 岛完成。静止窗口不保证再绘制两帧，直接核对首行的实际容器。
            await UntilAsync(() =>
            {
                if (!page.IsLoaded || !page.IsReady || page.ViewModel.Busy || page.SwitchingView
                    || !wall.IsLoaded || wall.XamlRoot is not { IsHostVisible: true }
                    || wall.Opacity != 1 || HomeMotion.CurrentBoard(wall) is not null) return false;
                wall.UpdateLayout();
                return wall.ScrollView is { IsLoaded: true, ViewportHeight: > 0, ScrollableHeight: > 0, State: ScrollingInteractionState.Idle }
                    && wall.TryGetItemIndex(0, 0, out var index) && index >= 0
                    && Descendants(wall).OfType<ItemsRepeater>().FirstOrDefault()?.TryGetElement(index)
                        is ItemContainer { IsLoaded: true, ActualHeight: > 0 };
            }, attempts: 240);
        }
    }
}
