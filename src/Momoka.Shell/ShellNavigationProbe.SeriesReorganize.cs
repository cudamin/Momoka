using System.Net;
using System.Text.Json;
using Momoka.Configuration;
using Momoka.Infrastructure;
using Momoka.MoviePilot;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Momoka.Theming;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private static readonly TimeSpan MoviePilotDialogTimeout = TimeSpan.FromSeconds(5);

    private async Task InspectMoviePilotDialogsAsync(Func<Task> inspect, Func<Task> close)
    {
        var restoreTheme = ThemeHost.Capture();
        var requested = _root.RequestedTheme;
        try { await WithMoviePilotDialogCleanupAsync(inspect, close); }
        finally
        {
            restoreTheme();
            _root.RequestedTheme = requested;
            ResizeInspect(1420, 980);
        }
    }

    // 三种表单都在创建时固定了 RequestedTheme。切换色板时按系统实际深浅同步已打开的弹窗。
    private async Task ApplyMoviePilotPaletteAsync(ContentDialog dialog, UiTheme palette)
    {
        ThemeHost.Apply(palette);
        var expected = ThemeHost.Current.IsDark ? ElementTheme.Dark : ElementTheme.Light;
        _root.RequestedTheme = dialog.RequestedTheme = expected;
        await LayoutAsync(dialog);
        Require(_root.ActualTheme == expected && dialog.ActualTheme == expected,
            $"{palette.Id}/{dialog.GetType().Name} 主题未切换到 {expected}");
    }

    // 同一 XamlRoot 只允许一张 ContentDialog。检查失败和关窗失败同时保留，方便区分后续弹窗被占用的原因。
    private static async Task WithMoviePilotDialogCleanupAsync(Func<Task> inspect, Func<Task> close)
    {
        Exception? failure = null;
        try { await inspect(); }
        catch (Exception error) { failure = error; throw; }
        finally
        {
            try { await close(); }
            catch (Exception error) when (failure is not null && !ReferenceEquals(failure, error))
            {
                throw new AggregateException("MoviePilot 检查与关闭弹窗均失败", failure, error);
            }
        }
    }

    private async Task CloseMoviePilotDialogAsync(ContentDialog? dialog, Task? showing)
    {
        if (showing is null) return;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var phases = new List<string>();
        void Mark(string phase) => phases.Add($"{watch.ElapsedMilliseconds} ms {phase}");
        void Closing(ContentDialog sender, ContentDialogClosingEventArgs args) => Mark($"closing cancel={args.Cancel} result={args.Result}");
        void Closed(ContentDialog sender, ContentDialogClosedEventArgs args) => Mark($"closed result={args.Result}");
        if (dialog is not null)
        {
            dialog.Closing += Closing;
            dialog.Closed += Closed;
        }
        try
        {
            Mark($"start type={dialog?.GetType().Name} task={showing.Status} loaded={dialog?.IsLoaded}");
            if (!showing.IsCompleted && dialog is not null)
            {
                // 提交中 Closing 会拒绝 Hide，等待匿名服务完成，不能绕过写保护。
                await UntilAsync(() => showing.IsCompleted || (dialog switch
                {
                    MoviePilotReorganizeDialog form => !Get<bool>(form, "_submitting"),
                    { Content: MoviePilotSubscriptionEditor editor } => !editor.ViewModel.Working,
                    _ => true
                }));
                Mark("submission-settled");
                if (!showing.IsCompleted) dialog.Hide();
                Mark($"hide-returned task={showing.Status} loaded={dialog.IsLoaded}");
            }
            await showing.WaitAsync(MoviePilotDialogTimeout);
            Mark("show-task-complete");
            if (dialog is not null) await UntilAsync(() => !DialogsFor(_root.XamlRoot).Contains(dialog));
            Mark("popup-removed");
        }
        catch (TimeoutException error)
        {
            throw new TimeoutException("MoviePilot 弹窗关闭超时：" + string.Join("；", phases), error);
        }
        finally
        {
            if (dialog is not null)
            {
                dialog.Closing -= Closing;
                dialog.Closed -= Closed;
            }
            Mark($"finish task={showing.Status} loaded={dialog?.IsLoaded}");
            File.AppendAllLines(Path.Combine(_options.Paths.LogDirectory, "mp-dialog-close.txt"), phases);
        }
    }

    private async Task MoviePilotSeriesReorganizeAsync()
    {
        var server = new SeriesReorganizeServer(await FixtureImageAsync());
        using var fixture = await CreateFixture(server).SelectDefaultAsync();
        var service = await ConnectMoviePilotAsync(fixture);
        var context = new MoviePilotTransferContext("学生会也有洞！", MoviePilotTransferRequest.TypeSeries, "283938", null, "", [])
        { BrowseSeriesHistory = true };
        var restoreTheme = ThemeHost.Capture();
        var originalRequested = _root.RequestedTheme;
        ContentDialog? active = null;
        Task<ContentDialogResult>? operation = null;
        await InspectMoviePilotDialogsAsync(InspectAsync, CloseAsync);

        Task<ContentDialogResult> OpenAsync(ContentDialog dialog)
        {
            Require(operation is null || operation.IsCompletedSuccessfully, "上一张剧整理弹窗尚未关闭");
            active = dialog;
            operation = MoviePilotDialog.ShowAsync(dialog, service);
            return operation;
        }

        Task CloseAsync()
        {
            server.PendingHistory?.TrySetResult(true);
            return CloseMoviePilotDialogAsync(active, operation);
        }

        async Task InspectAsync()
        {
            var picker = new MoviePilotSeriesReorganizeDialog(service, context) { XamlRoot = _root.XamlRoot };
            var showing = OpenAsync(picker);
            await UntilAsync(() => picker.ViewModel.IsReady && !picker.ViewModel.Busy);
            Require(picker.ViewModel.Rows.Count == 6 && server.Queries.All(query => query.Contains("title=tmdbid=283938", StringComparison.Ordinal)),
                "剧整理清单未按当前剧 TMDB 编号读取资源");
            await LayoutAsync(picker);
            Require(Get<TextBlock>(picker, "SeriesQuery").Text == "tmdbid=283938", "当前剧筛选条件未固定显示");
            var list = Get<ListView>(picker, "SeriesResources");
            Require(list.SelectionMode == ListViewSelectionMode.None && list.IsItemClickEnabled && !list.IsMultiSelectCheckBoxEnabled,
                "清单仍有会在重排时丢失的原生选择，或关闭了整行选择入口");
            await LayoutAtWindowSizeAsync(picker, 760, 960);
            var selectionBox = SeriesRowBox(list, picker.ViewModel.Rows[0])
                ?? throw new InvalidOperationException("剧集清单首行勾选框未呈现");
            var peer = FrameworkElementAutomationPeer.CreatePeerForElement(selectionBox);
            Require(peer is CheckBoxAutomationPeer && peer.GetName().Contains("学生会也有洞", StringComparison.Ordinal)
                && peer.GetAutomationId() == "SelectSeriesResource", "剧集勾选框缺少名称或无法定位");
            var toggle = (IToggleProvider)peer!.GetPattern(PatternInterface.Toggle);
            CheckSeriesSelectionLayout(list, picker.ViewModel.Rows, "initial");
            await SaveProbeScreenAsync("mp-series-initial-screen.png", PopupContaining(picker));
            var selectedCount = Get<TextBlock>(picker, "SelectedResourcesCount");
            await CheckSelectionCountAsync(selectedCount, toggle.Toggle, true, "mp-series-count-add-screen.png", PopupContaining(picker));
            Require(picker.ViewModel.SelectedCount == 1 && picker.ViewModel.Rows[0].Selected && selectionBox.IsChecked == true,
                "复选框勾选未同步列表选择或重复切换");
            await LayoutAsync(picker);
            CheckSeriesSelectionLayout(list, picker.ViewModel.Rows, "checked");
            await SaveProbeScreenAsync("mp-series-checked-screen.png", PopupContaining(picker));
            Require(selectionBox.Focus(FocusState.Keyboard), "剧集勾选框无法获得键盘焦点");
            await UntilAsync(() => ReferenceEquals(FocusManager.GetFocusedElement(picker.XamlRoot), selectionBox));
            CheckSeriesSelectionLayout(list, picker.ViewModel.Rows, "keyboard");
            await SaveProbeScreenAsync("mp-series-keyboard-screen.png", PopupContaining(picker));
            await CheckSelectionCountAsync(selectedCount, toggle.Toggle, false, "mp-series-count-remove-screen.png", PopupContaining(picker));
            Require(ReferenceEquals(FocusManager.GetFocusedElement(picker.XamlRoot), selectionBox), "计数动效抢走复选框焦点");
            Require(picker.ViewModel.SelectedCount == 0 && !picker.ViewModel.Rows[0].Selected, "取消勾选未同步列表选择");
            Require(picker.ViewModel.SelectedCount == 0 && !picker.IsPrimaryButtonEnabled, "清单不能默认授权整理所有文件");
            picker.ViewModel.SetSelected([picker.ViewModel.Rows[0]], true);
            picker.ViewModel.SetSelected([picker.ViewModel.Rows[1]], true);
            Require(picker.ViewModel.SelectedCount == 2 && picker.IsPrimaryButtonEnabled, "多选与批量按钮没有同步");
            var retained = picker.ViewModel.Rows[0];
            var selectionAction = Get<Button>(picker, "ToggleResourceSelection");
            Require(Equals(selectionAction.Content, "全选"), "部分勾选时合并按钮未提供全选");
            InvokeSeriesButton(picker, "ToggleResourceSelection");
            Require(picker.ViewModel.SelectedCount == 6 && Equals(selectionAction.Content, "清空选择"), "全选后按钮未切换到清空");
            InvokeSeriesButton(picker, "ToggleResourceSelection");
            Require(picker.ViewModel.SelectedCount == 0 && !picker.IsPrimaryButtonEnabled && ReferenceEquals(retained, picker.ViewModel.Rows[0]),
                "清空选择丢失行对象或没有关闭继续入口");
            await MoviePilotSeriesResourceBrowserAsync(picker, server);
            InvokeSeriesButton(picker, "ToggleResourceSelection");
            Require(picker.ViewModel.SelectedCount == 6 && picker.ViewModel.Rows.All(row => row.Selected),
                "全选未选齐当前剧资源或没有同步复选框");
            foreach (var width in new[] { 1120, 760, 420 })
            {
                await LayoutAtWindowSizeAsync(picker, width, 960);
                await Task.Delay(200);
                Require(list.ActualWidth > 180 && list.ActualHeight > 100, "窄窗资源清单被压没");
                Require(selectionAction.ActualWidth > 30 &&
                    Get<TextBlock>(picker, "SelectedResourcesCount").ActualWidth > 30, "窄窗的选择工具不可见");
                RequirePosterControls(picker, $"mp-series-reorganize-{width}-screen.png");
                CheckSeriesSelectionLayout(list, picker.ViewModel.Rows, $"width={width}");
                await SaveProbeScreenAsync($"mp-series-reorganize-{width}-screen.png", PopupContaining(picker));
            }
            ResizeInspect(760, 960);
            foreach (var theme in UiThemes.All)
            {
                await ApplyMoviePilotPaletteAsync(picker, theme);
                Require(list.SelectionMode == ListViewSelectionMode.None && !list.IsMultiSelectCheckBoxEnabled,
                    "资源选择区仍残留原生方形灰色竖带");
                Require(picker.ViewModel.SelectedCount == 6 && picker.ViewModel.Rows.All(row => row.Selected),
                    "主题切换丢失剧集勾选状态");
                CheckSeriesSelectionLayout(list, picker.ViewModel.Rows, theme.Id);
                var primary = Descendants(picker).OfType<Button>().Single(button => button.Name == "PrimaryButton");
                var close = Descendants(picker).OfType<Button>().Single(button => button.Name == "CloseButton");
                Require(primary.Background is SolidColorBrush actionBrush && close.Background is SolidColorBrush closeBrush &&
                    actionBrush.Color != closeBrush.Color, "批量整理与取消使用相同背景，主要操作不清晰");
                RequirePosterControls(picker, $"mp-series-reorganize-{theme.Id}-screen.png");
                await SaveProbeScreenAsync($"mp-series-reorganize-{theme.Id}-screen.png", PopupContaining(picker));
            }
            picker.ViewModel.ClearSelection();
            picker.ViewModel.SetSelected([picker.ViewModel.Rows[0]], true);
            picker.ViewModel.SetSelected([picker.ViewModel.Rows[1]], true);
            InvokeSeriesButton(picker, "PrimaryButton");
            Require(await showing.WaitAsync(MoviePilotDialogTimeout) == ContentDialogResult.Primary && picker.SelectedHistories.Count == 2,
                "批量入口没有把实际选择交回下一张表单");
            var chosen = picker.SelectedHistories;
            var optionsBeforeCancel = server.OptionReads;
            ThemeHost.Apply(new UiSettings { AppearanceMode = UiThemes.ModeLight, TransparencyEffects = ThemeHost.TransparencyEnabled });
            _root.RequestedTheme = ElementTheme.Light;
            var canceled = new MoviePilotSeriesReorganizeDialog(service, context) { XamlRoot = _root.XamlRoot };
            var canceling = OpenAsync(canceled);
            await UntilAsync(() => !canceled.ViewModel.Busy && canceled.ViewModel.Rows.Count == 6);
            await LayoutAsync(canceled);
            var lightList = Get<ListView>(canceled, "SeriesResources");
            var lightBox = SeriesRowBox(lightList, canceled.ViewModel.Rows[0])
                ?? throw new InvalidOperationException("浅色剧集清单首行勾选框未呈现");
            var lightToggle = (IToggleProvider)new CheckBoxAutomationPeer(lightBox).GetPattern(PatternInterface.Toggle);
            lightToggle.Toggle();
            Require(canceled.ActualTheme == ElementTheme.Light && canceled.ViewModel.SelectedCount == 1 && lightBox.Focus(FocusState.Keyboard),
                "浅色剧集清单未能聚焦已勾选项");
            await LayoutAsync(canceled);
            CheckSeriesSelectionLayout(lightList, canceled.ViewModel.Rows, "light");
            await SaveProbeScreenAsync("mp-series-reorganize-light-screen.png", PopupContaining(canceled));
            InvokeSeriesButton(canceled, "CloseButton");
            Require(await canceling.WaitAsync(MoviePilotDialogTimeout) == ContentDialogResult.None && server.OptionReads == optionsBeforeCancel && server.PreviewIds.Length == 0,
                "取消清单仍读取整理选项或自动发预览");
            restoreTheme();
            _root.RequestedTheme = originalRequested;
            var episodeContext = new MoviePilotTransferContext(context.Title, MoviePilotTransferRequest.TypeSeries, context.MediaId,
                1, "1", [new MoviePilotTransferFile("单集", chosen[0].TargetPath)]);
            var episodeForm = new MoviePilotReorganizeDialog(service, episodeContext);
            Require(Get<StackPanel>(episodeForm, "HistoryLookupPanel").Visibility == Visibility.Collapsed &&
                Get<ComboBox>(episodeForm, "TypeBox").SelectedIndex == 0 &&
                Get<TextBox>(episodeForm, "SeasonBox").Text.Length == 0 && Get<TextBox>(episodeForm, "EpisodeBox").Text.Length == 0,
                "单集没有直接展示自动整理表单");
            var selectedContext = MoviePilotSeriesTransfer.CreateContext(context, chosen);
            var form = new MoviePilotReorganizeDialog(service, selectedContext, chosen) { XamlRoot = _root.XamlRoot };
            var editing = OpenAsync(form);
            try
            {
                await UntilAsync(() => !Get<ProgressRing>(form, "PreviewRing").IsActive &&
                    Get<ContentControl>(form, "FormPanel").IsEnabled && Get<Button>(form, "PreviewButton").IsEnabled);
            }
            catch (TimeoutException)
            {
                throw new TimeoutException("批量表单未就绪："
                    + $"ring={Get<ProgressRing>(form, "PreviewRing").IsActive}"
                    + $"，form={Get<ContentControl>(form, "FormPanel").IsEnabled}"
                    + $"，preview={Get<Button>(form, "PreviewButton").IsEnabled}"
                    + $"，行数={form.Lines.Count}"
                    + $"，问题={Get<InfoBar>(form, "Problem").Message}");
            }
            await LayoutAsync(form);
            Require(Get<StackPanel>(form, "HistoryLookupPanel").Visibility == Visibility.Collapsed &&
                Get<TextBlock>(form, "ReorganizeSubtitle").Text == "共 2 项",
                "预选批量表单仍要求再次匹配媒体库文件");
            Require(Get<TextBox>(form, "SeasonBox").Text == "" && Get<TextBox>(form, "EpisodeBox").Text == "",
                "多选不同集时默认把它们改成同一集");
            InvokeSeriesButton(form, "PreviewButton");
            await UntilAsync(() => !Get<ProgressRing>(form, "PreviewRing").IsActive &&
                Get<Border>(form, "ConfirmationPanel").Visibility == Visibility.Visible);
            Require(server.PreviewIds.SequenceEqual(chosen.Select(history => history.Id)), "预览没有仅带选中的 logids");
            Require(form.Lines.Count == 2 && !Get<Button>(form, "ReorganizeButton").IsEnabled,
                "批量预览不完整或未经确认直接可提交");
            RequirePosterControls(form, "mp-series-reorganize-preview-screen.png");
            await SaveProbeScreenAsync("mp-series-reorganize-preview-screen.png", PopupContaining(form));
            // 复现预览取证时中断。只接受本次注入的异常，并在同一 XamlRoot 上继续打开重试清单。
            var interrupted = new InvalidOperationException("匿名剧整理预览检查中断");
            try
            {
                await WithMoviePilotDialogCleanupAsync(() => Task.FromException(interrupted), CloseAsync);
                throw new InvalidOperationException("预览检查中断被错误地当成成功");
            }
            catch (InvalidOperationException error) when (ReferenceEquals(error, interrupted))
            {
                Require(editing.IsCompletedSuccessfully && await editing == ContentDialogResult.None && DialogsFor(_root.XamlRoot).Length == 0,
                    "预览检查中断后未取消当前表单或仍有弹窗残留");
            }
            Require(server.Writes == 0 && fixture.Actions.Plays == 0, "选择、预览和取消不应写文件或播放");

            server.FailHistory = true;
            var retry = new MoviePilotSeriesReorganizeDialog(service, context) { XamlRoot = _root.XamlRoot };
            var retrying = OpenAsync(retry);
            await UntilAsync(() => retry.ViewModel.IsReady && !retry.ViewModel.Busy);
            Require(retry.ViewModel.NoticeOpen && retry.ViewModel.Rows.Count == 0 && !retry.IsPrimaryButtonEnabled,
                "读取失败仍留可执行旧资源");
            Require(retry.ViewModel.NoticeTitle?.Contains("重新打开", StringComparison.Ordinal) == true, "读取失败缺少重新加载指引");
            await LayoutAsync(retry);
            RequirePosterControls(retry, "mp-series-reorganize-failed-screen.png");
            await SaveProbeScreenAsync("mp-series-reorganize-failed-screen.png", PopupContaining(retry));
            retry.Hide();
            await retrying.WaitAsync(MoviePilotDialogTimeout);

            server.FailHistory = false;
            var reopened = new MoviePilotSeriesReorganizeDialog(service, context) { XamlRoot = _root.XamlRoot };
            var reopening = OpenAsync(reopened);
            await UntilAsync(() => !reopened.ViewModel.Busy && reopened.ViewModel.Rows.Count == 6);
            Require(!reopened.ViewModel.NoticeOpen && reopened.ViewModel.SelectedCount == 0, "重新打开未恢复资源或保留了旧授权");
            reopened.Hide();
            await reopening.WaitAsync(MoviePilotDialogTimeout);

            server.EmptyHistory = true;
            var empty = new MoviePilotSeriesReorganizeDialog(service, context) { XamlRoot = _root.XamlRoot };
            var showingEmpty = OpenAsync(empty);
            await UntilAsync(() => empty.ViewModel.IsReady && !empty.ViewModel.Busy);
            Require(empty.ViewModel.EmptyVisibility == Visibility.Visible && !empty.IsPrimaryButtonEnabled,
                "空清单没有明确空态或仍允许整理");
            Require(empty.ViewModel.EmptyMessage.Contains("重新打开", StringComparison.Ordinal), "空清单缺少重新加载指引");
            await LayoutAsync(empty);
            RequirePosterControls(empty, "mp-series-reorganize-empty-screen.png");
            await SaveProbeScreenAsync("mp-series-reorganize-empty-screen.png", PopupContaining(empty));
            empty.Hide();
            await showingEmpty.WaitAsync(MoviePilotDialogTimeout);
            server.EmptyHistory = false;
            server.PendingHistory = Pending<bool>();
            var late = new MoviePilotSeriesReorganizeDialog(service, context) { XamlRoot = _root.XamlRoot };
            var cancelLate = OpenAsync(late);
            await UntilAsync(() => late.ViewModel.Busy);
            late.Hide();
            await cancelLate.WaitAsync(MoviePilotDialogTimeout);
            server.PendingHistory.TrySetResult(true);
            server.PendingHistory = null;
            await UntilAsync(() => server.LateHistoryReturned);
            await Task.Delay(150);
            Require(late.ViewModel.Rows.Count == 0 && !late.ViewModel.CanContinue, "取消后迟到的资源重新回填清单");
            var unavailable = new MoviePilotSeriesReorganizeDialog(service, context) { XamlRoot = _root.XamlRoot };
            var closing = OpenAsync(unavailable);
            await UntilAsync(() => !unavailable.ViewModel.Busy && unavailable.ViewModel.Rows.Count == 6);
            fixture.Settings.MoviePilot.Enabled = false;
            Require(await closing.WaitAsync(MoviePilotDialogTimeout) == ContentDialogResult.None, "连接失效没有关闭剧整理清单");
            Require(server.Writes == 0 && fixture.Actions.Plays == 0, "恢复与显隐不应发生真实副作用");
        }
    }

    // 分组重排时上一批模板可暂留在可视化树中。只读取仍属于这条记录的当前容器。
    private static CheckBox? SeriesRowBox(ListView list, MoviePilotSeriesTransferRow member)
    {
        if (list.ContainerFromItem(member) is not ListViewItem { IsLoaded: true, ContentTemplateRoot: Grid row } container
            || !ReferenceEquals(container.Content, member) || !ReferenceEquals(row.DataContext, member) || !PanelVisible(row))
            return null;
        var bounds = Bounds(row, list);
        if (bounds.Bottom <= 0 || bounds.Top >= list.ActualHeight) return null;
        return row.FindName("SelectSeriesResource") is CheckBox { IsLoaded: true } box && PanelVisible(box)
            && ReferenceEquals(box.DataContext, member) ? box : null;
    }

    // WinUI 的方框在控件内部靠左，焦点范围和实际绘制的方框不能混为一谈。
    private void CheckSeriesSelectionLayout(ListView list, IEnumerable<MoviePilotSeriesTransferRow> members, string step)
    {
        var count = 0;
        foreach (var member in members)
        {
            if (SeriesRowBox(list, member) is not { } box) continue;
            Require(box.IsChecked == member.Selected, $"{step} 剧集第 {member.History.Id} 行勾选状态与资源不一致");
            var row = (Grid)VisualTreeHelper.GetParent(box);
            var bounds = Bounds(row, list);
            var hit = Bounds(box, row);
            var mark = Bounds(Descendants(box).OfType<FrameworkElement>().Single(e => e.Name == "NormalRectangle"), row);
            var art = Bounds(Descendants(row).OfType<Border>().Single(e => e.Name == "SeriesResourceArtwork"), row);
            var gap = art.Left - mark.Right;
            var offset = mark.Top + mark.Height / 2 - bounds.Height / 2;
            var posterOffset = art.Top + art.Height / 2 - bounds.Height / 2;
            var margin = box.FocusVisualMargin;
            var left = hit.Left + margin.Left;
            var right = hit.Right - margin.Right;
            var top = hit.Top + margin.Top;
            var bottom = hit.Bottom - margin.Bottom;
            var sample = $"{step} scale={list.XamlRoot.RasterizationScale} row={bounds} mark={mark} art={art} gap={gap} offset={offset} checked={box.IsChecked}"
                + $" hit={hit} posterOffset={posterOffset} theme={box.ActualTheme} focus={box.FocusState} ring={left},{top},{right},{bottom}";
            if (step == "expanded") sample += $" member={member.History.Id}";
            File.AppendAllText(Path.Combine(_options.Paths.LogDirectory, "mp-series-selection.txt"), sample + "\n");
            Require(mark.Width > 0 && mark.Height > 0 && mark.Left >= 12 && Math.Abs(mark.Left - gap) <= 1
                && Math.Abs(art.Left - 48) <= 1 && Math.Abs(offset) <= 1 && Math.Abs(posterOffset) <= 1,
                "剧集勾选框或海报未在预留区域居中：" + sample);
            Require(hit.Width >= 23 && hit.Height >= 31 && hit.Left >= 0 && hit.Right <= art.Left && hit.Top >= 0 && hit.Bottom <= bounds.Height
                && mark.Left >= hit.Left - 1 && mark.Right <= hit.Right + 1 && mark.Top >= hit.Top - 1 && mark.Bottom <= hit.Bottom + 1,
                "剧集勾选框操作区未包住方框或越过边界：" + sample);
            Require(box.UseSystemFocusVisuals && left >= 4 && art.Left - right >= 4 && top >= 0 && bottom <= bounds.Height
                && Math.Abs(mark.Left - left - (right - mark.Right)) <= 1 && Math.Abs(mark.Top - top - (bottom - mark.Bottom)) <= 1
                && left <= hit.Left && right >= hit.Right && top <= hit.Top && bottom >= hit.Bottom,
                "剧集勾选框焦点环偏心、压住海报或未包含操作区：" + sample);
            count++;
        }
        Require(count > 0, "剧集清单没有可测量的勾选框：" + step);
    }

    private static void InvokeSeriesButton(ContentDialog dialog, string name)
    {
        var button = Descendants(dialog).OfType<Button>().Single(button => button.Name == name);
        Require(AutomationProperties.GetAutomationId(button).Length > 0 || button.Name.Length > 0,
            $"剧整理按钮 {name} 没有自动化句柄");
        var peer = FrameworkElementAutomationPeer.CreatePeerForElement(button);
        Require(button.IsLoaded && button.IsEnabled && peer?.GetPattern(PatternInterface.Invoke) is IInvokeProvider,
            $"剧整理按钮 {name} 当前不可调用");
        ((IInvokeProvider)peer!.GetPattern(PatternInterface.Invoke)).Invoke();
    }

    private sealed class SeriesReorganizeServer(byte[] image) : HttpMessageHandler
    {
        internal List<string> Queries { get; } = [];
        internal bool FailHistory { get; set; }
        internal bool EmptyHistory { get; set; }
        internal long[] PreviewIds { get; private set; } = [];
        internal int Writes { get; private set; }
        internal int OptionReads { get; private set; }
        internal TaskCompletionSource<bool>? PendingHistory { get; set; }
        internal bool LateHistoryReturned { get; private set; }
        private static string Source(long id) => $"/Downloads/BT/[Nekomoe kissaten] Seitokai ni mo Ana wa Aru! [0{id}][1080p].mkv";
        private static string Target(long id) => $"/Downloads_link/电视剧/学生会也有洞！ (2026) {{tmdbid=283938}}/Season 01/学生会也有洞！ S01E0{id} 1080p-Nekomoe kissaten.mkv";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Require(request.RequestUri!.Host == "moviepilot.invalid", "剧整理探针拒绝真实网络");
            var path = request.RequestUri.AbsolutePath;
            if (path.EndsWith("login/access-token", StringComparison.Ordinal)) return Json(new { access_token = "fixture" });
            if (path.EndsWith("dashboard/system", StringComparison.Ordinal)) return Json(new { success = true, data = new { version = "v3.0.1" } });
            if (path.EndsWith("system/cache/image", StringComparison.Ordinal)) return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(image) };
            if (path.EndsWith("history/transfer", StringComparison.Ordinal))
            {
                Queries.Add(Uri.UnescapeDataString(request.RequestUri.Query));
                if (PendingHistory is { } pending)
                {
                    await pending.Task;
                    LateHistoryReturned = true;
                }
                if (FailHistory) return new HttpResponseMessage(HttpStatusCode.BadRequest);
                var list = EmptyHistory ? Array.Empty<object>() : Enumerable.Range(1, 6).Select(index => (object)new
                {
                    id = (long)index,
                    title = "学生会也有洞！",
                    type = "电视剧",
                    media_source = "themoviedb",
                    media_id = "283938",
                    tmdbid = 283938,
                    year = "2026",
                    seasons = "S01",
                    episodes = $"E0{index}",
                    mode = "softlink",
                    status = true,
                    date = "2026-10-28 10:00:00",
                    src = Source(index),
                    dest = Target(index),
                    image = "https://images.invalid/poster.png",
                    size = 375_000_000L,
                    src_fileitem = new { storage = "local", type = "file", path = Source(index), size = 375_000_000L + index },
                    dest_fileitem = new { storage = "local", type = "file", path = Target(index) }
                }).ToArray();
                return Json(new { success = true, data = new { total = list.Length, list } });
            }
            if (path.EndsWith("storage/options", StringComparison.Ordinal)) OptionReads++;
            if (path.EndsWith("storage/options", StringComparison.Ordinal)) return Json(new[] { new { name = "本地", type = "local" } });
            if (path.EndsWith("system/global/user", StringComparison.Ordinal)) return Json(new { RECOGNIZE_SOURCE = "themoviedb" });
            if (path.EndsWith("media/source", StringComparison.Ordinal)) return Json(new[] { new { media_source = "themoviedb", name = "TheMovieDb", media_types = new[] { "电影", "电视剧" } } });
            if (path.EndsWith("storage/directories", StringComparison.Ordinal)) return Json(new[] { new { library_storage = "local", library_path = "/Downloads_link", transfer_type = "softlink", scraping = true, library_type_folder = true } });
            if (path.EndsWith("transfer/manual/target-path", StringComparison.Ordinal)) return Json(new
            { success = true, data = new { target_storage = "local", target_path = "/Downloads_link", transfer_type = "softlink", scrape = true, library_type_folder = true, library_category_folder = false } });
            if (path.EndsWith("storage/list", StringComparison.Ordinal))
            {
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                var source = body.RootElement.GetProperty("path").GetString();
                return Json(new { success = true, data = new[] { new { storage = "local", type = "file", path = source } } });
            }
            if (path.EndsWith("transfer/manual", StringComparison.Ordinal))
            {
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                var data = body.RootElement;
                if (!data.GetProperty("preview").GetBoolean())
                {
                    Writes++;
                    throw new InvalidOperationException("本探针不允许实际整理写入");
                }
                PreviewIds = data.TryGetProperty("logids", out var ids)
                    ? ids.EnumerateArray().Select(id => id.GetInt64()).ToArray() : [data.GetProperty("logid").GetInt64()];
                return Json(new
                {
                    success = true,
                    data = new
                    {
                        items = PreviewIds.Select(id => new
                        { source = Source(id), target = Target(id), title = "学生会也有洞！", state = "preview", success = true }).ToArray()
                    }
                });
            }
            throw new InvalidOperationException("剧整理探针拒绝未登记的请求：" + path);
        }
    }
}
