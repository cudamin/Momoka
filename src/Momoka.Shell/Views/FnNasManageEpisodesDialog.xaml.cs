using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Diagnostics;
using Momoka.FnNas;
using Momoka.Shell.Localization;

namespace Momoka.Shell.Views;

/// <summary>
/// 飞牛「管理剧集」表。状态、钳制与请求正文全归 <see cref="FnNasManageEpisodes"/>；这里只负责
/// 四个标签页、分组按钮、每行的季/集输入与删除标记，以及提交前的两键确认面板。
/// </summary>
public sealed partial class FnNasManageEpisodesDialog : ContentDialog
{
    private readonly FnNasManageEpisodes _episodes;
    private readonly Func<JsonObject, Task> _rescrap;
    private readonly Func<bool, IReadOnlyList<string>, Task> _delete;
    private readonly Dictionary<string, FrameworkElement> _rowElements = new(StringComparer.Ordinal);
    private bool _submitting;
    private bool _released;
    private readonly DialogControls.Confirmation _confirmation;
    private string[] _pendingDelete = [];

    public bool Changed { get; private set; }
    public string Summary { get; private set; } = "";

    public FnNasManageEpisodesDialog(FnNasManageEpisodes episodes, Func<JsonObject, Task> rescrap,
        Func<bool, IReadOnlyList<string>, Task> delete)
    {
        InitializeComponent();
        _confirmation = new DialogControls.Confirmation(this, EditorArea, ConfirmPanel, ConfirmCancel);
        RequestedTheme = ThemeHost.Current.IsDark ? ElementTheme.Dark : ElementTheme.Light;
        Title = episodes.SeasonName.Length > 0 ? "管理剧集 · " + episodes.SeasonName : "管理剧集";
        AutomationProperties.SetAutomationId(this, "FnNasManageEpisodesDialog");
        _episodes = episodes;
        _rescrap = rescrap;
        _delete = delete;
        SeasonTips.Visibility = episodes.HasTrimId ? Visibility.Visible : Visibility.Collapsed;
        // 只显示三整行，长剧集留出正文滚动区域。
        GroupScroll.MaxHeight = 3 * (double)Application.Current.Resources["EgPickerRowHeight"] + 2 * GroupBar.RowSpacing;
        Opened += (_, _) => RefreshAll();
    }

    private void RefreshAll()
    {
        var tabs = _episodes.ReadTabs();
        UnknownTab.Visibility = tabs.ShowUnknownTab ? Visibility.Visible : Visibility.Collapsed;
        VersionsTab.Visibility = tabs.ShowMultipleVersionsTab ? Visibility.Visible : Visibility.Collapsed;
        MarkedTab.Content = tabs.MarkedCount > 0 ? $"待删除 ({tabs.MarkedCount})" : "待删除";
        if (UnknownTab.IsChecked == true && tabs.ShowUnknownTab || VersionsTab.IsChecked == true && tabs.ShowMultipleVersionsTab
            || MarkedTab.IsChecked == true && tabs.MarkedCount > 0 || AllTab.IsChecked == true)
            RefreshRows(tabs);
        else
            SelectTab(AllTab, tabs);
    }

    private void RefreshRows(FnNasManageEpisodes.Tabs tabs)
    {
        FileList.Items.Clear();
        _rowElements.Clear();
        GroupBar.Children.Clear();
        GroupScroll.Visibility = Visibility.Collapsed;

        IReadOnlyList<FnNasManageEpisodes.Row> rows;
        if (UnknownTab.IsChecked == true)
        {
            rows = tabs.UnknownEpisodeFiles;
        }
        else if (VersionsTab.IsChecked == true)
        {
            rows = tabs.MultipleVersionsFiles;
        }
        else if (MarkedTab.IsChecked == true)
        {
            rows = tabs.MarkedForDeletionFiles;
        }
        else
        {
            var grouping = _episodes.ReadGrouping();
            rows = grouping.SortedFiles;
            if (grouping.GroupsVisible) BuildGroupBar(grouping);
        }

        foreach (var row in rows) AddRow(row);
        if (rows.Count == 0)
            FileList.Items.Add(new TextBlock { Text = "没有符合条件的文件。", Style = (Style)Resources["EgPanelListTitleStyle"] });
    }

    private void BuildGroupBar(FnNasManageEpisodes.Grouping grouping)
    {
        GroupScroll.Visibility = Visibility.Visible;
        for (var position = 0; position < grouping.Groups.Count; position++)
        {
            if (grouping.HiddenGroupIndices.Contains(position)) continue;
            var group = grouping.Groups[position];
            if (group.Files.Count == 0) continue;
            var button = new Button { Content = group.Label, Tag = group, Style = (Style)Application.Current.Resources["EgDialogSecondaryButtonStyle"] };
            button.Click += (_, _) =>
            {
                var first = group.Files.FirstOrDefault();
                if (first is not null && _rowElements.TryGetValue(first.MediaGuid, out var element))
                    FileList.ScrollIntoView(element);
            };
            GroupBar.Children.Add(button);
        }
    }

    private void AddRow(FnNasManageEpisodes.Row row)
    {
        var grid = new Grid { ColumnSpacing = 10, Tag = row.MediaGuid };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var text = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock
        {
            Text = row.DisplayName,
            Style = (Style)Resources["EgPanelListTitleStyle"],
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        if (row.FilePath.Length > 0 && row.FilePath != row.DisplayName)
            text.Children.Add(new TextBlock
            {
                Text = row.FilePath,
                Style = (Style)Resources["EgPanelListCaptionStyle"],
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        grid.Children.Add(text);

        if (row.Editable(_episodes.HasTrimId))
        {
            var inputs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            inputs.Children.Add(NumberInput("季", row.SeasonText, (_, value) => _episodes.SetSeasonDraft(row.MediaGuid, value)));
            inputs.Children.Add(NumberInput("集", row.EpisodeText, (_, value) => _episodes.SetEpisodeDraft(row.MediaGuid, value)));
            Grid.SetColumn(inputs, 1);
            grid.Children.Add(inputs);
        }
        else
        {
            var label = new TextBlock
            {
                Text = row.SeasonEpisodeText.Length > 0 ? row.SeasonEpisodeText : "—",
                Style = (Style)Resources["EgPanelListTitleStyle"],
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(label, 1);
            grid.Children.Add(label);
        }

        var toggle = new Button
        {
            Tag = row.MediaGuid,
            Style = (Style)Application.Current.Resources["EgPanelIconButtonStyle"],
            VerticalAlignment = row.Editable(_episodes.HasTrimId) ? VerticalAlignment.Bottom : VerticalAlignment.Center,
            Content = new FontIcon { Glyph = row.MarkedForDeletion ? "\uE7A7" : "\uE74D" }
        };
        DialogControls.LabelIcon(toggle, row.MarkedForDeletion ? "撤销删除标记" : "标记删除");
        toggle.Click += OnToggleMark;
        Grid.SetColumn(toggle, 2);
        grid.Children.Add(toggle);

        _rowElements[row.MediaGuid] = grid;
        FileList.Items.Add(grid);
    }

    private static TextBox NumberInput(string label, string? value, EventHandler<string> changed)
    {
        var caption = UiText.Translate(label);
        var box = new TextBox
        {
            Header = caption,
            Width = 70,
            MaxLength = 6,
            Tag = label,
            Text = value ?? "",
            PlaceholderText = UiText.Translate("未知")
        };
        AutomationProperties.SetName(box, caption);
        box.TextChanged += (_, _) => changed(box, box.Text);
        return box;
    }

    private void OnTabChanged(object sender, RoutedEventArgs e)
    {
        Problem.IsOpen = false;
        SelectTab((ToggleButton)sender, _episodes.ReadTabs());
    }

    private void SelectTab(ToggleButton selected, FnNasManageEpisodes.Tabs tabs)
    {
        foreach (var tab in new[] { AllTab, UnknownTab, VersionsTab, MarkedTab })
            tab.IsChecked = ReferenceEquals(tab, selected);
        RefreshRows(tabs);
    }

    private void OnToggleMark(object sender, RoutedEventArgs e)
    {
        if (_submitting || _pendingDelete.Length > 0 || sender is not Button { Tag: string guid }) return;
        Problem.IsOpen = false;
        _episodes.ToggleMarkedForDeletion(guid);
        RefreshAll();
    }

    private async void OnSubmit(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true;
        if (_submitting || _pendingDelete.Length > 0) return;
        _pendingDelete = _episodes.PendingDeletion().Select(row => row.MediaGuid).ToArray();
        if (_pendingDelete.Length > 0)
        {
            ConfirmTitle.Text = UiText.Format("移出 {0} 个文件？", _pendingDelete.Length);
            IsPrimaryButtonEnabled = false;
            Problem.IsOpen = false;
            _confirmation.Show();
            return;
        }
        await SubmitAsync();
    }

    private void OnConfirmCancel(object sender, RoutedEventArgs e)
    {
        if (_submitting) return;
        _pendingDelete = [];
        _confirmation.Hide();
        IsPrimaryButtonEnabled = true;
        FocusCurrentTab();
    }

    private void FocusCurrentTab()
    {
        var current = new[] { AllTab, UnknownTab, VersionsTab, MarkedTab }
            .FirstOrDefault(tab => tab.IsChecked == true && tab.Visibility == Visibility.Visible);
        current?.Focus(FocusState.Programmatic);
    }

    private async void OnConfirmRemoveOnly(object sender, RoutedEventArgs e) => await SubmitAsync(deleteFile: false);
    private async void OnConfirmDelete(object sender, RoutedEventArgs e) => await SubmitAsync(deleteFile: true);

    private async Task SubmitAsync(bool? deleteFile = null)
    {
        if (_submitting || _released || deleteFile.HasValue != (_pendingDelete.Length > 0)) return;
        _submitting = true;
        EditorArea.IsEnabled = IsPrimaryButtonEnabled = false;
        ConfirmCancel.IsEnabled = ConfirmRemoveOnly.IsEnabled = ConfirmDelete.IsEnabled = false;
        Problem.IsOpen = false;
        try
        {
            // 确认标题、请求和本地回执使用同一批文件。改号失败也不能撤销已完成的移出。
            if (deleteFile is bool removeFromDisk)
            {
                await _delete(removeFromDisk, _pendingDelete);
                if (_released) return;
                _episodes.ApplyRemoval(_pendingDelete);
                Record(UiText.Format(removeFromDisk ? "已移出并删除 {0} 个文件" : "已移出 {0} 个文件", _pendingDelete.Length));
                RefreshAll();
            }
            var count = _episodes.PendingRescrap().Count;
            if (count > 0)
            {
                var body = _episodes.RescrapBody() ?? throw new InvalidOperationException(UiText.Translate("这一季没有刮削标识，无法提交季/集号修改"));
                await _rescrap(body);
                if (_released) return;
                Record(UiText.Format("已更新 {0} 个文件的季/集号", count));
            }
        }
        catch (OperationCanceledException)
        {
            // 离页或账号切换主动取消，保留未提交的草稿。
            return;
        }
        catch (Exception error)
        {
            if (_released) return;
            // 失败时直接展示能撤销标记的文件，避免最后一行移出失败后界面仍显示空列表。
            if (_pendingDelete.Length > 0 && _episodes.PendingDeletion().Count > 0) SelectTab(MarkedTab, _episodes.ReadTabs());
            var detail = Failure.Describe(error);
            Problem.Message = Changed ? UiText.Format("{0}。操作失败：{1}", Summary, detail) : UiText.Format("操作失败：{0}", detail);
            Problem.IsOpen = true;
            return;
        }
        finally
        {
            _submitting = false;
            if (!_released)
            {
                _confirmation.Hide();
                EditorArea.IsEnabled = IsPrimaryButtonEnabled = true;
                ConfirmCancel.IsEnabled = ConfirmRemoveOnly.IsEnabled = ConfirmDelete.IsEnabled = true;
                if (_pendingDelete.Length > 0) FocusCurrentTab();
            }
            _pendingDelete = [];
        }
        _episodes.ClearDrafts();
        Hide();
    }

    private void Record(string result)
    {
        Summary = Changed ? UiText.Format("{0}，{1}", Summary, result) : result;
        Changed = true;
    }

    private void OnClosing(ContentDialog sender, ContentDialogClosingEventArgs args)
    {
        if (_submitting && !_released) args.Cancel = true;
    }

    internal void Release()
    {
        _released = true;
        Hide();
    }
}
