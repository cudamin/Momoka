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
        ScrollView? tracedScroll = null;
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
                var end = view.WindowEnd;
                await TriggerPerformancePageAsync(scroll, () => view.WindowEnd > end && !view.Busy);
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
            new ButtonAutomationPeer(Get<Button>(poster, "MoreButton")).Invoke();
            MenuFlyoutItem? select = null;
            await UntilAsync(() => (select = VisualTreeHelper.GetOpenPopupsForXamlRoot(page.XamlRoot)
                .SelectMany(popup => Descendants(popup.Child)).OfType<MenuFlyoutItem>()
                .FirstOrDefault(item => AutomationProperties.GetAutomationId(item) == "LibrarySelectItem")) is not null);
            new MenuFlyoutItemAutomationPeer(select!).Invoke();
            await UntilAsync(() => wall.SelectedItems.Count == 1 && !select!.IsLoaded && Visible(target));
            Require(repeater.TryGetElement(target) is ItemContainer first && first.Focus(FocusState.Keyboard), "首行无法接收键盘焦点");
            await WaitForDiagnosticsFrameAsync();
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

            phase = "海报转列表";
            await OpenSettingsAsync();
            var panel = page.SettingsPane;
            panel.SetView(LibraryView.List);
            if (HomeMotion.AnimationsEnabled)
                await SampleLibraryMotionAsync("整墙切换", wall, () => wall.Opacity);
            await CloseSettingsAsync();
            CheckReading(phase, LibraryView.List);
            await SaveProbeScreenAsync("library-switch-list-screen.png");

            phase = "列表快速往返";
            await OpenSettingsAsync();
            panel.SetView(LibraryView.Poster);
            panel.SetView(LibraryView.List);
            panel.SetView(LibraryView.Poster);
            await CloseSettingsAsync();
            CheckReading(phase, LibraryView.Poster);
            await SaveProbeScreenAsync("library-switch-poster-screen.png");

            phase = "禁动画往返";
            HomeMotion.ApplyPreference(false);
            foreach (var next in new[] { LibraryView.List, LibraryView.Poster })
            {
                await OpenSettingsAsync();
                panel.SetView(next);
                Require(HomeMotion.CurrentBoard(wall) is null && wall.Opacity == 1 && wall.IsHitTestVisible,
                    "关闭动画后仍启动整墙入场或遮挡输入");
                await CloseSettingsAsync();
                CheckReading(phase, next);
            }
            HomeMotion.ApplyPreference(true);
            if (reads.Skip(readCount).Contains(0) || !view.Cards.Contains(loadedAnchor))
                failures.Add("仅切换海报和列表却重读首页或替换原卡");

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
            await UntilAsync(() => Math.Abs(page.ActualWidth - 760) < 1);
            await WaitForDiagnosticsFrameAsync();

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

            async Task OpenSettingsAsync()
            {
                Invoke(Get<Button>(page, "LibrarySettingsButton"));
                await UntilAsync(() => page.SettingsOverlay.Visibility == Visibility.Visible && page.OverlayMotionSettled);
                Require(page.SettingsPane.ViewCombo.Focus(FocusState.Keyboard), "视图选择框不能接收键盘焦点");
            }

            async Task CloseSettingsAsync()
            {
                await UntilAsync(() => !view.Busy && view.Cards.Count > 0 && HomeMotion.CurrentBoard(wall) is null);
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
            observed?.UnregisterPropertyChangedCallback(UIElement.OpacityProperty, observer);
            if (frame.Content is LibraryPage page) page.Release();
            _root.Children.Remove(frame);
            HomeMotion.ApplyPreference(preference);
            ResizeInspect(1420, 980);
            await WritePerformanceEvidenceAsync("library-view-switch.json", new { phase, total, readings, reads, scrollTrace, extraReveals, failures });
        }

        void OnBringing(ScrollView sender, ScrollingBringingIntoViewEventArgs args) =>
            scrollTrace.Add(new { phase, args.CorrelationId, args.TargetVerticalOffset, sender.VerticalOffset });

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
            // 匿名请求可能先于 XAML 岛完成。先等滚动器和真实容器就绪，再核对连续渲染帧与落点。
            await UntilAsync(() => page.IsLoaded && page.IsReady && !page.ViewModel.Busy
                && wall.IsLoaded && wall.XamlRoot is { IsHostVisible: true }
                && wall.ScrollView is { IsLoaded: true, ViewportHeight: > 0, ScrollableHeight: > 0 }
                && wall.TryGetItemIndex(0, 0, out var index) && index >= 0, attempts: 240);
            await WaitForDiagnosticsFrameAsync();
            await UntilAsync(() => page.IsReady && !page.ViewModel.Busy && !page.SwitchingView && wall.Opacity == 1 && HomeMotion.CurrentBoard(wall) is null
                && wall.ScrollView is { ScrollableHeight: > 0, State: ScrollingInteractionState.Idle });
        }
    }
}
