using Microsoft.Extensions.DependencyInjection;
using Momoka.MoviePilot;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task MoviePilotSubscriptionEditorAsync()
    {
        using var server = new MoviePilotJourneyServer();
        using var fixture = await CreateFixture(server).SelectDefaultAsync();
        await ConnectMoviePilotAsync(fixture);
        var service = fixture.Services.GetRequiredService<MoviePilotService>();
        var subscription = (await service.SubscriptionsAsync(default)).Single(item => item.Id == 4);
        ContentDialog? dialog = null;
        Task? showing = null;
        await InspectMoviePilotDialogsAsync(InspectAsync, () => CloseMoviePilotDialogAsync(dialog ?? FindEditor(), showing));

        async Task InspectAsync()
        {
            ResizeInspect(1000, 900);
            Require(FindEditor() is null, "打开订阅编辑器前存在上一张编辑表单");
            showing = MoviePilotSubscriptionEditor.ShowAsync(_root, subscription, service,
                draft => service.UpdateSubscriptionAsync(subscription, draft, default));
            await UntilAsync(() => showing.IsCompleted || (dialog = FindEditor()) is not null);
            if (showing.IsCompleted || dialog is null)
            {
                await showing.WaitAsync(MoviePilotDialogTimeout);
                throw new InvalidOperationException("订阅编辑器未打开或已提前关闭");
            }
            var editor = (MoviePilotSubscriptionEditor)dialog.Content;
            await UntilAsync(() => !editor.ViewModel.Busy && editor.ViewModel.Paths.Count > 0);
            await LayoutAsync(editor);
            var paths = Get<ComboBox>(editor, "SavePathInput");
            Require(paths.Text == "/downloads/series" && paths.SelectedItem is MoviePilotSubscriptionChoice { Value: "/downloads/series" },
                "编辑器没有显示实际保存路径");
            foreach (var theme in Momoka.Theming.UiThemes.All)
            {
                await ApplyMoviePilotPaletteAsync(dialog, theme);
                RequirePosterControls(dialog, $"mp-editor-basic-{theme.Id}-1000.png");
                await SaveProbeScreenAsync($"mp-editor-basic-{theme.Id}-1000.png", PopupContaining(dialog));
            }
            var flyoutTheme = ThemeHost.Current;
            await ApplyMoviePilotPaletteAsync(dialog, Momoka.Theming.UiThemes.All[0]);
            var sites = Get<ToggleButton>(editor, "SubscriptionSitesInput");
            var panel = Get<Border>(editor, "SubscriptionSitesPanel");
            await CheckChoiceAsync(sites, "sites", panel, "SiteChevronRotation", "_siteChevron");
            sites.IsChecked = true;
            await LayoutAsync(editor);
            Require(panel.Visibility == Visibility.Visible && panel.ActualHeight > 40
                && Math.Abs(panel.ActualWidth - sites.ActualWidth) < 0.5,
                $"订阅站点的列表没有在字段下方就地展开（展开={editor.ViewModel.SitesExpanded}，可见={panel.Visibility}，"
                    + $"面板 {panel.ActualWidth:0.#}×{panel.ActualHeight:0.#}，字段宽 {sites.ActualWidth:0.#}）");
            var options = Descendants(panel).OfType<CheckBox>().ToArray();
            Require(options.Length == editor.ViewModel.Sites.Count
                && options.All(option => Math.Abs(option.ActualHeight - PanelRowHeight) < 0.5),
                "订阅站点的列表没有按组合框下拉的统一行高排布");
            var sample = editor.ViewModel.Sites.FirstOrDefault(row => !row.Selected) ?? editor.ViewModel.Sites[0];
            var wasSelected = sample.Selected;
            sample.Selected = !wasSelected;
            await LayoutAsync(editor);
            RequirePosterControls(dialog, "mp-editor-sites-panel-1000.png");
            await SaveProbeScreenAsync("mp-editor-sites-panel-1000.png", PopupContaining(dialog));
            sample.Selected = wasSelected;
            sites.IsChecked = false;
            await LayoutAsync(editor);
            Require(panel.Visibility == Visibility.Collapsed, "订阅站点的列表没有收回去");
            await ApplyMoviePilotPaletteAsync(dialog, flyoutTheme);
            paths.SelectedItem = editor.ViewModel.Paths.Single(path => path.Value == "/downloads/anime");
            await LayoutAsync(editor);
            Require(editor.Read().SavePath == "/downloads/anime", "选择目录没有写入真实路径");
            var tabs = Get<SelectorBar>(editor, "EditorTabs");
            RequireSelectorTab(tabs, Get<SelectorBarItem>(editor, "BasicTab"));
            tabs.SelectedItem = Get<SelectorBarItem>(editor, "AdvancedTab");
            Get<TextBox>(editor, "IncludeInput").Text = "WEB-DL";
            await LayoutAsync(editor);
            RequireSelectorTab(tabs, Get<SelectorBarItem>(editor, "AdvancedTab"));
            RequirePosterControls(dialog, "mp-editor-advanced-1000.png");
            await SaveProbeScreenAsync("mp-editor-advanced-1000.png", PopupContaining(dialog));
            var filters = Get<ToggleButton>(editor, "FilterGroupsInput");
            await CheckChoiceAsync(filters, "filters", Get<Border>(editor, "FilterGroupsPanel"), "FilterGroupsChevronRotation", "_filterChevron");
            await LayoutAtWindowSizeAsync(editor, 520, 900);
            Require(editor.ActualWidth <= _root.ActualWidth && Get<Grid>(editor, "MatchFields").ColumnDefinitions.Count == 1,
                "窄窗编辑表没有重排为单列");
            RequirePosterControls(dialog, "mp-editor-advanced-520.png");
            await SaveProbeScreenAsync("mp-editor-advanced-520.png", PopupContaining(dialog));
            var save = Descendants(dialog).OfType<Button>().Single(button => button.Name == "PrimaryButton");
            ((IInvokeProvider)new ButtonAutomationPeer(save).GetPattern(PatternInterface.Invoke)).Invoke();
            await showing.WaitAsync(MoviePilotDialogTimeout);
            Require(server.Subscriptions.Writes.Count == 1 && server.Subscriptions.WriteBodies.Single().Count == 3
                && server.Subscriptions.Items[4]["save_path"]!.ToString() == "/downloads/anime"
                && server.Subscriptions.Items[4]["include"]!.ToString() == "WEB-DL", "编辑未增量保存路径和规则");

            async Task CheckChoiceAsync(ToggleButton field, string key, Border choices, string rotationName, string motionName)
            {
                var rotation = Get<RotateTransform>(editor, rotationName);
                var motion = Get<FeedbackMotion>(editor, motionName);
                var provider = FrameworkElementAutomationPeer.CreatePeerForElement(field)?.GetPattern(PatternInterface.Toggle)
                    as IToggleProvider ?? throw new InvalidOperationException(key + " 未提供原生切换操作");
                var samples = new List<object>();
                using var preference = new ProbeMotionScope();
                HomeMotion.ApplyPreference(true);
                try
                {
                    await UntilAsync(() => field.IsLoaded && field.IsEnabled && field.ActualHeight > 0);
                    field.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
                    await LayoutAsync(field);
                    Require(field.Focus(FocusState.Keyboard), key + " 无法获得焦点");
                    provider.Toggle();
                    await UntilAsync(() => field.IsChecked == true && choices.Visibility == Visibility.Visible);
                    if (HomeMotion.DecorativeAnimationsEnabled && !new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast)
                    {
                        var turn = motion.Current ?? throw new InvalidOperationException(key + " 展开没有启动旋转");
                        var reveal = VisibilityReveal.CurrentBoard(choices) ?? throw new InvalidOperationException(key + " 展开没有启动面板入场");
                        turn.Pause();
                        reveal.Pause();
                        foreach (var ms in new[] { 0, 50, 105 })
                        {
                            turn.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(ms));
                            reveal.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(ms));
                            await Task.Delay(60);
                            samples.Add(new { ms, rotation.Angle, choices.Opacity, choices.ActualHeight });
                            Require(choices.ActualHeight > 0 && field.IsEnabled && choices.IsHitTestVisible
                                && (ms == 0 ? Math.Abs(rotation.Angle) < .1 : rotation.Angle is > 0 and < 194),
                                $"{key} {ms}ms 展开状态错误，角度 {rotation.Angle:F1}、高度 {choices.ActualHeight:F1}");
                            await SaveProbeScreenAsync($"mp-editor-{key}-{ms:000}-screen.png", PopupContaining(dialog));
                        }
                        turn.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(42));
                        await Task.Delay(45);
                        var current = rotation.Angle;
                        provider.Toggle();
                        await UntilAsync(() => field.IsChecked == false && choices.Visibility == Visibility.Collapsed);
                        var reverse = motion.Current ?? throw new InvalidOperationException(key + " 关闭没有旋转");
                        reverse.Pause();
                        reverse.SeekAlignedToLastTick(TimeSpan.Zero);
                        await Task.Delay(45);
                        Require(Math.Abs(current - rotation.Angle) < 0.1, $"{key} 关闭跳帧 {current:F1} → {rotation.Angle:F1}");
                        samples.Add(new { current, resumed = rotation.Angle });
                        await SaveProbeScreenAsync($"mp-editor-{key}-reverse-screen.png", PopupContaining(dialog));
                        provider.Toggle();
                        await UntilAsync(() => field.IsChecked == true && choices.Visibility == Visibility.Visible);
                    }
                    HomeMotion.ApplyPreference(false);
                    Require(motion.Current is null && rotation.Angle == 180 && choices.Opacity == 1
                        && ReferenceEquals(FocusManager.GetFocusedElement(field.XamlRoot), field), key + " 中断后焦点、角度或可见性错误");
                    provider.Toggle();
                    await UntilAsync(() => field.IsChecked == false && choices.Visibility == Visibility.Collapsed);
                    Require(motion.Current is null && rotation.Angle == 0, key + " 关闭动画后箭头未同步收回");
                    await WritePerformanceEvidenceAsync($"motion-choice-{key}.json", samples);
                }
                finally { preference.Restore(); }
            }
        }

        ContentDialog? FindEditor() => VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot)
            .SelectMany(popup => Descendants(popup.Child)).OfType<ContentDialog>()
            .FirstOrDefault(value => value.Content is MoviePilotSubscriptionEditor);
    }
}
