using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Diagnostics;
using Momoka.FnNas;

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
    private readonly HashSet<string> _deleted = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FrameworkElement> _rowElements = new(StringComparer.Ordinal);
    private string _tab = "all";
    private bool _submitting;
    private bool _released;
    private bool _confirmingDelete;
    private bool _closeApproved;

    public bool Changed { get; private set; }
    public string Summary { get; private set; } = "";

    public FnNasManageEpisodesDialog(FnNasManageEpisodes episodes, Func<JsonObject, Task> rescrap,
        Func<bool, IReadOnlyList<string>, Task> delete)
    {
        InitializeComponent();
        RequestedTheme = ThemeHost.Current.IsDark ? ElementTheme.Dark : ElementTheme.Light;
        Title = episodes.SeasonName.Length > 0 ? "管理剧集 · " + episodes.SeasonName : "管理剧集";
        AutomationProperties.SetAutomationId(this, "FnNasManageEpisodesDialog");
        _episodes = episodes;
        _rescrap = rescrap;
        _delete = delete;
        SeasonTitle.Text = episodes.SeasonName.Length > 0 ? episodes.SeasonName : "管理剧集";
        SeasonTips.Visibility = episodes.HasTrimId ? Visibility.Visible : Visibility.Collapsed;
        Closing += (_, args) => { if (_submitting && !_released && !_closeApproved) args.Cancel = true; };
        Opened += (_, _) => RefreshAll();
    }

    private void RefreshAll()
    {
        var tabs = _episodes.ReadTabs();
        UnknownTab.Visibility = tabs.ShowUnknownTab ? Visibility.Visible : Visibility.Collapsed;
        VersionsTab.Visibility = tabs.ShowMultipleVersionsTab ? Visibility.Visible : Visibility.Collapsed;
        MarkedTab.Content = tabs.MarkedCount > 0 ? $"待删除 ({tabs.MarkedCount})" : "待删除";
        if (_tab == "unknown" && !tabs.ShowUnknownTab) _tab = "all";
        if (_tab == "versions" && !tabs.ShowMultipleVersionsTab) _tab = "all";
        if (_tab == "marked" && tabs.MarkedCount == 0) _tab = "all";
        RefreshRows();
    }

    private void RefreshRows()
    {
        AllTab.IsChecked = _tab == "all";
        UnknownTab.IsChecked = _tab == "unknown";
        VersionsTab.IsChecked = _tab == "versions";
        MarkedTab.IsChecked = _tab == "marked";
        var tabs = _episodes.ReadTabs();
        FileList.Items.Clear();
        _rowElements.Clear();
        GroupBar.Children.Clear();
        GroupBar.Visibility = Visibility.Collapsed;

        IReadOnlyList<FnNasManageEpisodes.Row> rows;
        if (_tab == "unknown")
        {
            rows = tabs.UnknownEpisodeFiles;
        }
        else if (_tab == "versions")
        {
            rows = tabs.MultipleVersionsFiles;
        }
        else if (_tab == "marked")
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
            FileList.Items.Add(new TextBlock { Text = "没有符合条件的文件。", Style = (Style)Application.Current.Resources["EgBodyStyle"] });
    }

    private void BuildGroupBar(FnNasManageEpisodes.Grouping grouping)
    {
        GroupBar.Visibility = Visibility.Visible;
        for (var position = 0; position < grouping.Groups.Count; position++)
        {
            if (grouping.HiddenGroupIndices.Contains(position)) continue;
            var group = grouping.Groups[position];
            if (group.Files.Count == 0) continue;
            var button = new Button { Content = group.Label, Tag = group };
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
            Style = (Style)Application.Current.Resources["EgBodyStyle"],
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        if (row.FilePath.Length > 0 && row.FilePath != row.DisplayName)
            text.Children.Add(new TextBlock
            {
                Text = row.FilePath,
                Style = (Style)Application.Current.Resources["EgCaptionStyle"],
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
                Style = (Style)Application.Current.Resources["EgBodyStyle"],
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(label, 1);
            grid.Children.Add(label);
        }

        var toggle = new Button
        {
            Tag = row.MediaGuid,
            VerticalAlignment = VerticalAlignment.Center,
            Content = new FontIcon { Glyph = row.MarkedForDeletion ? "\uE7A7" : "\uE74D" }
        };
        ToolTipService.SetToolTip(toggle, row.MarkedForDeletion ? "撤销删除标记" : "标记删除");
        toggle.Click += OnToggleMark;
        Grid.SetColumn(toggle, 2);
        grid.Children.Add(toggle);

        _rowElements[row.MediaGuid] = grid;
        FileList.Items.Add(grid);
    }

    private static StackPanel NumberInput(string label, string? value, EventHandler<string> changed)
    {
        var panel = new StackPanel { Spacing = 2 };
        panel.Children.Add(new TextBlock { Text = label, Style = (Style)Application.Current.Resources["EgCaptionStyle"] });
        var box = new TextBox { Width = 70, MaxLength = 6, Tag = label, Text = value ?? "", PlaceholderText = "未知" };
        box.TextChanged += (_, _) => changed(box, box.Text);
        panel.Children.Add(box);
        return panel;
    }

    private void OnTabAll(object sender, RoutedEventArgs e) => SwitchTab("all");
    private void OnTabUnknown(object sender, RoutedEventArgs e) => SwitchTab("unknown");
    private void OnTabVersions(object sender, RoutedEventArgs e) => SwitchTab("versions");
    private void OnTabMarked(object sender, RoutedEventArgs e) => SwitchTab("marked");

    private void SwitchTab(string tab)
    {
        _tab = tab;
        Problem.IsOpen = false;
        RefreshRows();
    }

    private void OnToggleMark(object sender, RoutedEventArgs e)
    {
        if (_submitting || sender is not Button { Tag: string guid }) return;
        _episodes.ToggleMarkedForDeletion(guid);
        RefreshAll();
    }

    private async void OnSubmit(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true;
        if (_submitting || _confirmingDelete) return;
        var pendingDelete = _episodes.PendingDeletion().Where(row => !_deleted.Contains(row.MediaGuid)).ToArray();
        var pendingRescrap = _episodes.PendingRescrap();
        if (pendingDelete.Length == 0 && pendingRescrap.Count == 0)
        {
            _episodes.ClearDrafts();
            CloseDialog();
            return;
        }
        if (pendingDelete.Length > 0)
        {
            ShowConfirm(pendingDelete.Length);
            return;
        }
        await RunAsync(() => SubmitRescrapAsync(pendingRescrap));
    }

    private void ShowConfirm(int count)
    {
        _confirmingDelete = true;
        ConfirmTitle.Text = $"移出 {count} 个文件？";
        ConfirmPanel.IsHitTestVisible = true;
        ConfirmPanel.Visibility = Visibility.Visible;
        Problem.IsOpen = false;
    }

    private void OnConfirmCancel(object sender, RoutedEventArgs e)
    {
        if (_submitting) return;
        _confirmingDelete = false;
        ConfirmPanel.Visibility = Visibility.Collapsed;
    }

    private async void OnConfirmRemoveOnly(object sender, RoutedEventArgs e) => await ConfirmDeleteAsync(deleteFile: false);
    private async void OnConfirmDelete(object sender, RoutedEventArgs e) => await ConfirmDeleteAsync(deleteFile: true);

    private async Task ConfirmDeleteAsync(bool deleteFile)
    {
        if (_submitting || !_confirmingDelete) return;
        var pendingDelete = _episodes.PendingDeletion().Where(row => !_deleted.Contains(row.MediaGuid))
            .Select(row => row.MediaGuid).ToArray();
        if (pendingDelete.Length == 0)
        {
            _confirmingDelete = false;
            ConfirmPanel.Visibility = Visibility.Collapsed;
            return;
        }
        await RunAsync(async () =>
        {
            await _delete(deleteFile, pendingDelete).ConfigureAwait(true);
            _confirmingDelete = false;
            foreach (var guid in pendingDelete) _deleted.Add(guid);
            Changed = true;
            Summary = deleteFile ? $"已移出并删除 {pendingDelete.Length} 个文件" : $"已移出 {pendingDelete.Length} 个文件";
            ConfirmPanel.Visibility = Visibility.Collapsed;
            var pendingRescrap = _episodes.PendingRescrap();
            if (pendingRescrap.Count > 0)
            {
                await SubmitRescrapAsync(pendingRescrap).ConfigureAwait(true);
                Summary += "，并更新了季/集号";
            }
            _episodes.ClearDrafts();
            CloseDialog();
        });
    }

    private async Task SubmitRescrapAsync(IReadOnlyList<FnNasManageEpisodes.Row> pendingRescrap)
    {
        if (_episodes.RescrapBody() is not { } body)
        {
            // 没有 trim_id 的条目改不了号：官方也不发空请求。
            if (pendingRescrap.Count > 0) throw new InvalidOperationException("这一季没有刮削标识，无法提交季/集号修改");
            return;
        }
        await _rescrap(body).ConfigureAwait(true);
        Changed = true;
        Summary = $"已更新 {pendingRescrap.Count} 个文件的季/集号";
        _episodes.ClearDrafts();
        CloseDialog();
    }

    private void CloseDialog()
    {
        _closeApproved = true;
        Hide();
    }

    private async Task RunAsync(Func<Task> work)
    {
        _submitting = true;
        IsPrimaryButtonEnabled = false;
        Problem.IsOpen = false;
        try
        {
            await work().ConfigureAwait(true);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            Problem.Message = $"操作失败：{Failure.Describe(error)}";
            Problem.IsOpen = true;
        }
        finally
        {
            _submitting = false;
            IsPrimaryButtonEnabled = true;
            ConfirmPanel.IsHitTestVisible = true;
        }
    }

    private void OnClosing(ContentDialog sender, ContentDialogClosingEventArgs args)
    {
        args.Cancel = _submitting && !_released && !_closeApproved;
    }

    internal void Release()
    {
        _released = true;
        Hide();
    }
}
