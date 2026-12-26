using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Emby;
using Momoka.FnNas;
using Momoka.Shell.Services;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

/// <summary>
/// 飞牛媒体库「库文件视图」表。读取、文件夹栈与写入后的独立回读归 <see cref="FnNasLibraryFilesViewModel"/>；
/// 这里只把每行画出来，并按官方 <c>Fq</c> 规则挂上行菜单。
/// </summary>
public sealed partial class FnNasLibraryFilesDialog : ContentDialog
{
    private readonly Func<FnNasRemovedFile, Task> _match;
    private FnNasRemovedFile? _pendingDelete;
    private Button? _deleteAnchor;
    private bool _released;
    private readonly DialogControls.Confirmation _confirmation;

    internal FnNasLibraryFilesViewModel ViewModel { get; } = new();

    internal FnNasLibraryFilesDialog(EmbySession session, string sourceKey, FnNasLibraryRemovalService service,
        EmbyItem item, Func<FnNasRemovedFile, Task> match)
    {
        InitializeComponent();
        _confirmation = new DialogControls.Confirmation(this, EditorArea, ConfirmPanel, ConfirmCancel);
        RequestedTheme = ThemeHost.Current.IsDark ? ElementTheme.Dark : ElementTheme.Light;
        Title = "库文件视图 · " + item.Name;
        AutomationProperties.SetAutomationId(this, "FnNasLibraryFilesDialog");
        _match = match;
        ViewModel.AttachFiles(session, sourceKey, service, item.Id, item.Name, item.FnNasOtherLibrary);
        ViewModel.Entries.CollectionChanged += (_, _) => RefreshRows();
        // 行操作按 CanUse 判可见，而目录替换发生在 Busy 为真时：Busy 落下后补画一次，否则行菜单按钮会丢。
        ViewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(FnNasLibraryFilesViewModel.CanUse) or nameof(FnNasLibraryFilesViewModel.CanDeleteRows))
                RefreshRows();
        };
        Opened += async (_, _) =>
        {
            await ViewModel.ReloadAsync();
            RefreshRows();
        };
        Closed += (_, _) => ViewModel.Dispose();
        Closing += (_, args) => { if (ViewModel.Busy && !_released) args.Cancel = true; };
    }

    private void RefreshRows()
    {
        Files.Items.Clear();
        foreach (var entry in ViewModel.Entries) Files.Items.Add(BuildRow(entry));
    }

    private FrameworkElement BuildRow(FnNasRemovedFile entry)
    {
        var grid = new Grid { ColumnSpacing = 10, Tag = entry, Name = "FnNasFileRow" };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var text = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock
        {
            Text = entry.Name,
            Style = (Style)Resources["EgPanelListTitleStyle"],
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        text.Children.Add(new TextBlock
        {
            Text = entry.Status + (entry.Path.Length > 0 ? " · " + entry.Path : ""),
            Style = (Style)Resources["EgPanelListCaptionStyle"],
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        grid.Children.Add(text);

        if (HasRowActions(entry))
        {
            var more = new Button
            {
                Name = "FnNasFileMore",
                Style = (Style)Application.Current.Resources["EgPanelIconButtonStyle"],
                Tag = entry,
                VerticalAlignment = VerticalAlignment.Center,
                Content = new FontIcon { Glyph = "\uE712" }
            };
            DialogControls.LabelIcon(more, "更多");
            more.Click += (_, _) => ShowRowMenu(more, entry);
            Grid.SetColumn(more, 1);
            grid.Children.Add(more);
        }
        return grid;
    }

    private bool HasRowActions(FnNasRemovedFile entry) =>
        ViewModel.CanRestoreRow(entry) || ViewModel.CanScanRow(entry) || ViewModel.CanRescrapRow(entry)
        || ViewModel.CanUnscrapRow(entry) || ViewModel.CanDeleteRow(entry);

    private void ShowRowMenu(Button anchor, FnNasRemovedFile entry)
    {
        var menu = new MenuFlyout { MenuFlyoutPresenterStyle = (Style)Application.Current.Resources["EgPanelMenuPresenterStyle"] };
        if (ViewModel.CanRestoreRow(entry))
        {
            AddItem(menu, "重新加入媒体库", async () =>
            {
                await ViewModel.ReAddAsync(entry);
                RefreshRows();
            });
        }
        else
        {
            if (ViewModel.CanScanRow(entry))
                AddItem(menu, "扫描文件", async () =>
                {
                    await ViewModel.ScanAsync(entry);
                    RefreshRows();
                });
            if (ViewModel.CanRescrapRow(entry))
                AddItem(menu, "手动匹配影片", async () =>
                {
                    Hide();
                    await Task.Yield();
                    await _match(entry);
                });
            if (ViewModel.CanUnscrapRow(entry))
                AddItem(menu, "解除匹配影片", async () =>
                {
                    await ViewModel.UnscrapAsync(entry);
                    RefreshRows();
                });
            if (ViewModel.CanDeleteRow(entry))
            {
                menu.Items.Add(new MenuFlyoutSeparator());
                AddItem(menu, "删除文件", () =>
                {
                    _pendingDelete = entry;
                    ConfirmTitle.Text = $"删除「{entry.Name}」？";
                    _deleteAnchor = anchor;
                    _confirmation.Show();
                    return Task.CompletedTask;
                });
            }
        }
        if (menu.Items.Count == 0) return;
        menu.ShowAt(anchor);
    }

    private static void AddItem(MenuFlyout menu, string text, Func<Task> action)
    {
        var item = DialogControls.MenuItem(text);
        item.Click += async (_, _) => await action();
        menu.Items.Add(item);
    }

    private async void OnItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is FrameworkElement { Tag: FnNasRemovedFile entry })
        {
            await ViewModel.OpenAsync(entry);
            RefreshRows();
        }
    }

    private async void OnBack(object sender, RoutedEventArgs e)
    {
        await ViewModel.BackAsync();
        RefreshRows();
    }

    private async void OnRefresh(object sender, RoutedEventArgs e)
    {
        await ViewModel.ReloadAsync();
        RefreshRows();
    }

    private void OnConfirmCancel(object sender, RoutedEventArgs e)
    {
        _pendingDelete = null;
        _confirmation.Hide();
        // 权限变化会重建行。旧入口已经卸载时，回到仍可用的列表，保留原来的权限绑定。
        if (!(_deleteAnchor is { IsLoaded: true, IsEnabled: true } anchor && anchor.Focus(FocusState.Programmatic)) && Files.IsEnabled)
            Files.Focus(FocusState.Programmatic);
        _deleteAnchor = null;
    }

    private async void OnConfirmDelete(object sender, RoutedEventArgs e)
    {
        var entry = _pendingDelete;
        _pendingDelete = null;
        _deleteAnchor = null;
        _confirmation.Hide();
        if (entry is null) return;
        await ViewModel.DeleteAsync(entry, confirmed: true);
        RefreshRows();
    }

    internal void Release()
    {
        _released = true;
        ViewModel.Cancel();
        Hide();
    }
}
