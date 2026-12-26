using Momoka.MoviePilot;
using Momoka.Shell.Interop;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    /// <summary>实际输入框/菜单/分组的匿名回归；不移动指针、不授权任何整理写入。</summary>
    private async Task MoviePilotSeriesResourceBrowserAsync(MoviePilotSeriesReorganizeDialog picker, SeriesReorganizeServer server)
    {
        var vm = picker.ViewModel;
        var list = Get<ListView>(picker, "SeriesResources");
        var search = Get<AutoSuggestBox>(picker, "ResourceSearch");
        await LayoutAtWindowSizeAsync(picker, 1120, 960);
        RequireSearchRadius(search);
        Require(!Descendants(picker).OfType<Button>().Any(button => button.Name == "ReloadResources"),
            "整理清单仍显示刷新按钮");
        var toolbarButtons = new[] { "ToggleResourceSelection", "StatusFilterButton", "ResourceSortButton", "ResourceViewButton" };
        foreach (var name in toolbarButtons)
        {
            var button = Get<Button>(picker, name);
            Require(button.CornerRadius == search.CornerRadius, $"整理清单工具栏圆角未对齐：{name}");
        }
        var artwork = Descendants(list).OfType<Border>().First(border => border.Name == "SeriesResourceArtwork");
        Require(artwork.CornerRadius == (CornerRadius)Application.Current.Resources["EgSmallArtworkCornerRadius"],
            "整理清单小封面未使用小图圆角");
        var original = vm.Rows.ToArray();
        var historyReads = server.Queries.Count;
        var topMost = _window!.TopMost;
        try
        {
            _window.TopMost = true;
            var input = Descendants(search).OfType<TextBox>().Single();
            var searchPeer = FrameworkElementAutomationPeer.CreatePeerForElement(search);
            Require(searchPeer is AutoSuggestBoxAutomationPeer && searchPeer.GetAutomationId() == "ResourceSearch",
                "新搜索栏没有实际UIA句柄或原生查询能力");
            // WinUI 文本的 ValuePattern 由原生适配器提供，不是 WinRT IValueProvider。
            // 在真实搜索控件填词，核对内部 TextBox 的文字事件，再通过原生查询 peer 提交；不直接改 VM。
            async Task EnterAsync(string text)
            {
                search.Text = text;
                await LayoutAsync(picker);
                Require(input.Text == text && vm.SearchText == text,
                    $"搜索文字事件未接通：内部文字={input.Text}，查询文字={search.Text}，状态={vm.SearchText}");
                ((AutoSuggestBoxAutomationPeer)searchPeer).Invoke();
            }
            InvokeSeriesButton(picker, "ToggleResourceSelection");
            await EnterAsync("*S01E0?*.mkv E02");
            await UntilAsync(() => vm.Rows.Count == 1 && vm.Rows[0].History.Id == 2);
            Require(vm.SelectedCount == 1 && original.Where(row => row.History.Id != 2).All(row => !row.Selected),
                "搜索没有保留当前匹配选择，或筛掉的资源仍授权整理");
            await SaveProbeScreenAsync("mp-series-search-filtered-screen.png", PopupContaining(picker));
            await EnterAsync("");
            await UntilAsync(() => vm.Rows.Count == 6);
            Require(vm.SelectedCount == 1 && ReferenceEquals(original[1], vm.Rows[1]),
                "清除搜索重选隐藏记录或丢失原行快照");

            await ChooseAsync("StatusFilterButton", "StatusFilterMenu", "StatusSuccess");
            Require(vm.StatusFilter == MoviePilotTransferStatusFilter.Success && vm.Rows.Count == 6, "成功筛选没有采用原记录状态");
            await ChooseAsync("StatusFilterButton", "StatusFilterMenu", "StatusFailed");
            Require(vm.Rows.Count == 0 && vm.EmptyVisibility == Visibility.Visible && vm.SelectedCount == 0 && !picker.IsPrimaryButtonEnabled,
                "失败筛选零结果没有空态或仍能整理成功记录");
            await SaveProbeScreenAsync("mp-series-search-empty-screen.png", PopupContaining(picker));
            await ChooseAsync("StatusFilterButton", "StatusFilterMenu", "StatusAll");
            Require(vm.Rows.Count == 6 && vm.SelectedCount == 0, "全部状态没有恢复未选择资源");
            vm.SetSelected([vm.Rows[1]], true);
            await ChooseAsync("ResourceSortButton", "ResourceSortMenu", "SortTitle");
            Require(vm.Sort == MoviePilotTransferSort.Title && !vm.Descending && Get<MenuFlyoutItem>(picker, "SortDirection").Visibility == Visibility.Visible,
                "标题排序没有提供有效方向");
            await ChooseAsync("ResourceSortButton", "ResourceSortMenu", "SortDirection");
            Require(vm.Descending && vm.Rows.Select(row => row.History.Id).SequenceEqual(new long[] { 6, 5, 4, 3, 2, 1 }),
                "标题降序没有真正改变显示顺序");
            Require(vm.SelectedCount == 1 && vm.Rows.Single(row => row.History.Id == 2).Selected,
                "排序取消了原选择或授权了其它记录");
            await ChooseAsync("ResourceSortButton", "ResourceSortMenu", "SortSize");
            Require(vm.Descending && vm.Rows[0].History.Id == 6, "更换排序字段没有保留方向或未按实际文件大小排序");
            foreach (var sort in new[] { MoviePilotTransferSort.Path, MoviePilotTransferSort.Mode, MoviePilotTransferSort.Time, MoviePilotTransferSort.Status })
            {
                await ChooseAsync("ResourceSortButton", "ResourceSortMenu", "Sort" + sort);
                Require(vm.Sort == sort && vm.Descending, $"排序没有切到 {sort} 或丢失方向");
            }
            await ChooseAsync("ResourceSortButton", "ResourceSortMenu", "SortDefault");
            Require(!vm.Descending && vm.Rows.SequenceEqual(original) && Get<MenuFlyoutItem>(picker, "SortDirection").Visibility == Visibility.Collapsed,
                "默认顺序未还原接口顺序，或留下无效方向入口");
            await ChooseAsync("ResourceViewButton", "ResourceViewMenu", "ViewGrouped");
            Require(vm.Grouped && vm.Groups.Count == 1 && vm.Groups[0].Members.Count == 6, "分组模式不是实际标题分组");
            await LayoutAsync(picker);
            var groupToggle = Descendants(list).OfType<Button>().Single(button => button.Name == "ToggleSeriesResourceGroup");
            Require(FrameworkElementAutomationPeer.CreatePeerForElement(groupToggle)?.GetAutomationId() == "ToggleSeriesResourceGroup",
                "模板中的分组按钮没有运行时UIA句柄");
            InvokeGroup(groupToggle);
            await LayoutAsync(picker);
            Require(vm.Groups[0].Count == 0 && vm.SelectedCount == 1 && picker.IsPrimaryButtonEnabled,
                "折叠分组丢失原勾选，或折叠时不能继续已明确选择的范围");
            InvokeSeriesButton(picker, "ToggleResourceSelection");
            InvokeSeriesButton(picker, "ToggleResourceSelection");
            Require(vm.SelectedCount == 0 && !picker.IsPrimaryButtonEnabled, "折叠分组后清空没有撤销选择");
            var groupSelect = Descendants(list).OfType<Button>().Single(button => button.Name == "SelectSeriesResourceGroup");
            InvokeGroup(groupSelect);
            Require(vm.SelectedCount == 6 && vm.Rows.All(row => row.Selected), "折叠状态的全选本组没有选择实际成员");
            await SaveProbeScreenAsync("mp-series-group-collapsed-screen.png", PopupContaining(picker));
            InvokeGroup(groupToggle);
            await LayoutAsync(picker);
            // 折叠时回收池里的复选框仍可被遍历。逐项找到当前绑定的行，不能让空集合或旧模板代答。
            Require(vm.SelectedCount == 6 && vm.Groups[0].Count == 6 && list.Items.Count == 6, "展开分组没有恢复全部行");
            for (var index = 0; index < list.Items.Count; index++)
            {
                var member = list.Items[index];
                if (index == list.Items.Count - 1 || list.ContainerFromIndex(index) is null)
                {
                    list.ScrollIntoView(member);
                    await LayoutAsync(picker);
                }
                await UntilAsync(() => list.ContainerFromIndex(index) is ListViewItem { IsLoaded: true } container
                    && Descendants(container).OfType<CheckBox>().Any(box => box.Name == "SelectSeriesResource"
                        && ReferenceEquals(box.DataContext, member) && box.IsChecked == true && box.ActualHeight > 0));
                Require(ReferenceEquals(member, vm.Groups[0][index]) && vm.Groups[0][index].Selected,
                    $"展开分组没有恢复第 {index + 1} 行选择");
            }
            CheckSeriesSelectionLayout(list, "grouped");
            await SaveProbeScreenAsync("mp-series-group-expanded-screen.png", PopupContaining(picker));
            await ChooseAsync("ResourceViewButton", "ResourceViewMenu", "ViewList");
            Require(!vm.Grouped && vm.SelectedCount == 6 && ReferenceEquals(list.ItemsSource, vm.Rows), "返回列表模式丢失当前选择或仍显示分组头");
            InvokeSeriesButton(picker, "ToggleResourceSelection");
            var originalTheme = ThemeHost.Current.Id;
            try
            {
                foreach (var theme in Momoka.Theming.UiThemes.All)
                {
                    ThemeHost.Apply(theme.Id);
                    await LayoutAsync(picker);
                    await OpenAsync("ResourceSortButton", "ResourceSortMenu");
                    await CaptureMenuAsync(Get<MenuFlyout>(picker, "ResourceSortMenu"), $"mp-series-menu-{theme.Id}-screen.png");
                    await CloseAsync(Get<MenuFlyout>(picker, "ResourceSortMenu"), () => Get<MenuFlyout>(picker, "ResourceSortMenu").Hide());
                }
            }
            finally { ThemeHost.Apply(originalTheme); }
            Require(server.Queries.Count == historyReads && server.Writes == 0 && server.PreviewIds.Length == 0,
                "搜索、筛选、排序、分组或选择发起了额外历史读取或整理预览/写入");
            foreach (var (width, height) in new[] { (1120, 960), (760, 820), (420, 640) })
            {
                await LayoutAtWindowSizeAsync(picker, width, height);
                var panel = Get<Grid>(picker, "ResourcePanel");
                Require(search.ActualWidth > 120 && list.ActualWidth > 180 && list.ActualHeight > 100, "窄窗搜索或清单被工具栏挤没");
                var bounds = search.TransformToVisual(panel).TransformBounds(new Windows.Foundation.Rect(0, 0, search.ActualWidth, search.ActualHeight));
                Require(Math.Abs(bounds.X) < 1 && Math.Abs(bounds.Right - panel.ActualWidth) < 1, "搜索栏未铺满工具栏宽度");
                var searchFrame = Descendants(input).OfType<Border>().Single(border => border.Name == "BorderElement");
                Require(searchFrame.BorderThickness != default && Math.Abs(searchFrame.ActualHeight - 32) < 1,
                    $"搜索栏描边或高度不正确：{searchFrame.ActualHeight} DIP");
                var selection = Get<Button>(picker, "ToggleResourceSelection");
                var toolbarTop = selection.TransformToVisual(panel).TransformPoint(default).Y;
                foreach (var name in toolbarButtons)
                {
                    var action = Get<Button>(picker, name);
                    var position = action.TransformToVisual(panel).TransformPoint(default);
                    Require(Math.Abs(position.Y - toolbarTop) < 1 && position.X + action.ActualWidth <= panel.ActualWidth + 1,
                        $"{name} 未在同一排或超出工具栏");
                }
                foreach (var (button, menu) in new[]
                {
                    ("StatusFilterButton", "StatusFilterMenu"), ("ResourceSortButton", "ResourceSortMenu"), ("ResourceViewButton", "ResourceViewMenu")
                })
                {
                    var anchor = Get<Button>(picker, button);
                    var frame = Descendants(anchor).OfType<ContentPresenter>().Single(presenter => presenter.Name == "ContentPresenter");
                    Require(Math.Abs(frame.ActualHeight - searchFrame.ActualHeight) < 1,
                        $"{button} 未与搜索栏同高：{frame.ActualHeight} / {searchFrame.ActualHeight} DIP");
                    Require(button == "ResourceViewButton" || frame.BorderThickness != default, $"{button} 丢失描边");
                    await OpenAsync(button, menu);
                    var flyout = Get<MenuFlyout>(picker, menu);
                    var selected = flyout.Items.OfType<RadioMenuFlyoutItem>().Single(item => item.IsChecked);
                    Require(selected.Focus(FocusState.Keyboard), $"{menu} 的已选项不可用键盘聚焦");
                    await UntilAsync(() => ReferenceEquals(FocusManager.GetFocusedElement(selected.XamlRoot), selected));
                    Require(flyout.IsOpen, $"{menu} 聚焦时意外收起");
                    await CaptureMenuAsync(flyout, $"mp-series-{menu}-{width}-screen.png", selected);
                    await CloseAsync(flyout, () => flyout.Hide());
                }
            }
        }
        finally
        {
            foreach (var name in new[] { "StatusFilterMenu", "ResourceSortMenu", "ResourceViewMenu" }) Get<MenuFlyout>(picker, name).Hide();
            _window.TopMost = topMost;
            ResizeInspect(1120, 960);
        }

        static void InvokeGroup(Button button) => ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();
        async Task ChooseAsync(string buttonName, string menuName, string itemName)
        {
            await OpenAsync(buttonName, menuName);
            var item = Get<MenuFlyoutItem>(picker, itemName);
            await CloseAsync(Get<MenuFlyout>(picker, menuName), () => new MenuFlyoutItemAutomationPeer(item).Invoke());
        }
        async Task OpenAsync(string buttonName, string menuName)
        {
            var handle = _window!.Handle;
            Require(handle != nint.Zero, "整理清单探针窗口没有有效句柄");
            // 连续 UIA 调用期间反复抢前台会触发轻关闭，尤其在页面刚切主题时。只读激活结果。
            var activation = Path.Combine(_options.Paths.LogDirectory, "mp-series-menu-activation.txt");
            File.AppendAllText(activation, $"{buttonName}: requested={handle}, foreground={Native.GetForegroundWindow()}\n");
            var button = Get<Button>(picker, buttonName);
            Require(button.IsLoaded && button.ActualWidth > 0 && button.ActualHeight > 0, "菜单按钮未完成布局");
            var menu = Get<MenuFlyout>(picker, menuName);
            Require(!menu.IsOpen && button.IsEnabled, $"整理清单菜单尚未关闭或按钮不可用：{menuName}");
            InvokeSeriesButton(picker, buttonName);
            // 菜单由 UIA 调用后异步展开：刚拍过整页截图的机器上，两秒的上限会把「还没展开」判成超时。
            // 仍以实际展开为验收，等不到照样报红，只把上限放宽到 6 秒。
            try { await UntilAsync(() => menu.IsOpen, attempts: 240); }
            catch (TimeoutException)
            {
                File.AppendAllText(activation, $"{menuName}: timeout, foreground={Native.GetForegroundWindow()}, enabled={button.IsEnabled}, focus={button.FocusState}\n");
                throw;
            }
            var presenter = VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot)
                .SelectMany(popup => Descendants(popup.Child)).OfType<MenuFlyoutPresenter>().Single();
            await LayoutAsync(presenter);
            Require(presenter.CornerRadius == button.CornerRadius, $"整理清单的菜单圆角未对齐：{menuName}");
            Require(BrushColor(presenter.Background).A == 255,
                "整理清单菜单仍为透明背景，长路径会与选项文字重叠");
            var bounds = presenter.TransformToVisual(_root).TransformBounds(new Windows.Foundation.Rect(0, 0, presenter.ActualWidth, presenter.ActualHeight));
            Require(bounds.X >= -1 && bounds.Y >= -1 && bounds.Right <= _root.ActualWidth + 1 && bounds.Bottom <= _root.ActualHeight + 1,
                "整理清单菜单超出窗口可用边界：" + bounds);
            foreach (var name in toolbarButtons)
            {
                var action = Get<Button>(picker, name);
                if (action.Visibility != Visibility.Visible) continue;
                var position = action.TransformToVisual(_root).TransformPoint(default);
                var overlaps = position.X < bounds.Right - 1 && position.X + action.ActualWidth > bounds.Left + 1 &&
                    position.Y < bounds.Bottom - 1 && position.Y + action.ActualHeight > bounds.Top + 1;
                Require(!overlaps, $"展开 {menuName} 时遮挡了 {name}");
            }
            var choices = menu.Items.OfType<RadioMenuFlyoutItem>().ToArray();
            Require(choices.Count(item => item.IsChecked) == 1 && choices.All(item => item.GroupName == choices[0].GroupName),
                "整理清单菜单没有唯一单选标记或共享本组标识");
            foreach (var item in menu.Items.OfType<MenuFlyoutItem>().Where(item => item.Visibility == Visibility.Visible))
            {
                var peer = FrameworkElementAutomationPeer.CreatePeerForElement(item);
                Require(peer is not null && peer.GetAutomationId() == item.Name && peer.GetName() == item.Text,
                    "菜单缺少运行时UIA句柄或名称：" + item.Name);
                var row = Descendants(item).OfType<Grid>().Single(element => element.Name == "LayoutRoot");
                Require(item.ActualHeight <= 32 && item.UseSystemFocusVisuals &&
                    row.CornerRadius == (CornerRadius)Application.Current.Resources["EgListRowCornerRadius"] && item.CornerRadius == row.CornerRadius,
                    $"{menuName} 的 {item.Name} 未使用紧凑行和共享焦点圆角：{item.ActualHeight} DIP");
            }
        }
        async Task CaptureMenuAsync(MenuFlyout menu, string name, MenuFlyoutItem? selected = null)
        {
            var popup = OpenMenuPopup();
            var presenter = Descendants(popup.Child).OfType<MenuFlyoutPresenter>().Single();
            VerifyMenu();
            await SaveProbeScreenAsync(name, [popup, .. PopupContaining(picker)]);
            VerifyMenu();

            void VerifyMenu()
            {
                Require(menu.IsOpen && popup.IsOpen && ReferenceEquals(OpenMenuPopup(), popup)
                    && presenter.IsLoaded && Descendants(popup.Child).Contains(presenter), $"{name} 截图时菜单已关闭或替换");
                if (selected is not null)
                    Require(ReferenceEquals(FocusManager.GetFocusedElement(selected.XamlRoot), selected), $"{name} 菜单焦点已移动");
            }
        }
        async Task CloseAsync(MenuFlyout menu, Action request)
        {
            // IsOpen 会先于呈现器卸载变为 false。这时再次调用同一按钮，WinUI 仍可能忽略打开请求。
            // 截图期间已轻关闭的菜单不会再发一次 Closed。
            var closed = !menu.IsOpen;
            void OnClosed(object? sender, object args) => closed = true;
            menu.Closed += OnClosed;
            try
            {
                request();
                await UntilAsync(() => closed && !menu.IsOpen && !VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot)
                    .SelectMany(popup => Descendants(popup.Child)).OfType<MenuFlyoutPresenter>().Any());
                await LayoutAsync(picker);
            }
            finally { menu.Closed -= OnClosed; }
        }
    }
}
