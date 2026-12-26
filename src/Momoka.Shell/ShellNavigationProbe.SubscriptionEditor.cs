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
            sites.IsChecked = true;
            await LayoutAsync(editor);
            var panel = Get<Border>(editor, "SubscriptionSitesPanel");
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
            tabs.SelectedItem = Get<SelectorBarItem>(editor, "AdvancedTab");
            Get<TextBox>(editor, "IncludeInput").Text = "WEB-DL";
            await LayoutAsync(editor);
            RequirePosterControls(dialog, "mp-editor-advanced-1000.png");
            await SaveProbeScreenAsync("mp-editor-advanced-1000.png", PopupContaining(dialog));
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
        }

        ContentDialog? FindEditor() => VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot)
            .SelectMany(popup => Descendants(popup.Child)).OfType<ContentDialog>()
            .FirstOrDefault(value => value.Content is MoviePilotSubscriptionEditor);
    }
}
