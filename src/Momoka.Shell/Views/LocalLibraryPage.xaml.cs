using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using System.ComponentModel;
using Momoka.LocalMedia;
using Momoka.Shell.Localization;
using Momoka.Shell.Platform;
using Momoka.Shell.Services;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

internal sealed record LocalLibraryRequest(LocalLibraryCoordinator Service, string LibraryId, ISystemLauncher Launcher,
    Func<LocalMediaLibraryEntry, Task>? Play = null, Func<LocalLibraryGroup, Task>? Open = null)
{
    internal const string Prefix = "local-library:";
    internal string Key => Prefix + LibraryId;
}

public sealed partial class LocalLibraryPage : Page, IShellContent
{
    private LocalLibraryRequest? _request;
    private readonly HashSet<FrameworkElement> _hoveredGroups = [];
    private readonly Dictionary<FrameworkElement, (long Token, LocalLibraryGroup? Group)> _groupArtwork = [];
    private readonly Dictionary<LocalLibraryGroup, FrameworkElement> _artworkOwners = [];
    private GroupMenuInteraction? _groupMenu;
    public LocalLibraryViewModel ViewModel { get; } = new();
    public object? NavigationRequest => _request;

    public LocalLibraryPage()
    {
        InitializeComponent();
        ViewModel.UseConfirm(ConfirmDialog.ForLibrary(this));
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        Unloaded += (_, _) => { DismissGroupMenu(); if (XamlRoot is null) ReleaseGroupArtwork(); };
    }

    protected override void OnNavigatedTo(NavigationEventArgs args)
    {
        base.OnNavigatedTo(args);
        if (args.Parameter is LocalLibraryRequest request) Attach(request);
    }

    internal void Attach(LocalLibraryRequest request)
    {
        DismissGroupMenu();
        ReleaseGroupArtwork();
        _request = request;
        Tag = request.Key;
        ViewModel.Attach(request.Service, request.LibraryId, request.Launcher, action => DispatcherQueue.TryEnqueue(() => action()),
            request.Play, request.Open);
        BuildBrowseTabs();
    }

    public static Visibility Show(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    private void OnRefresh(object sender, RoutedEventArgs args) => _ = ViewModel.ReloadAsync();
    private void OnRetryIncomplete(object sender, RoutedEventArgs args) => _ = ViewModel.RetryIncompleteAsync();
    private void OnOpenSource(object sender, RoutedEventArgs args) => ViewModel.OpenSourceDirectory();

    private void BuildBrowseTabs()
    {
        if (LocalLibraryTabs is null) return;
        LocalLibraryTabs.Items.Clear();
        foreach (var tab in ViewModel.BrowseTabs)
        {
            LocalLibraryTabs.Items.Add(new SelectorBarItem
            {
                Text = tab.Label,
                Tag = tab.Key,
                IsSelected = tab.Key == ViewModel.SelectedBrowseTabKey
            });
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(LocalLibraryViewModel.ContentType) or nameof(LocalLibraryViewModel.BrowseTabs))
            DispatcherQueue.TryEnqueue(BuildBrowseTabs);
    }

    private void OnBrowseTabChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (sender.SelectedItem is SelectorBarItem { Tag: string key })
            ViewModel.SelectBrowseTab(key);
    }

    private void OnBrowseFacet(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { Tag: LocalLibraryGenre facet })
            ViewModel.ChooseBrowseFacet(facet);
    }

    private void OnBrowseGroupBack(object sender, RoutedEventArgs args) => ViewModel.LeaveBrowseGroup();

    /// <summary>点一张作品卡：交给外壳打开现有详情页，不在这一页另造一套详情。</summary>
    private void OnGroupInvoked(ItemsView sender, ItemsViewItemInvokedEventArgs args)
    {
        if (args.InvokedItem is LocalLibraryGroup group) _ = ViewModel.OpenAsync(group);
    }

    private void OnGroupLoaded(object sender, RoutedEventArgs args)
    {
        if (sender is not FrameworkElement surface) return;
        if (!_groupArtwork.ContainsKey(surface))
        {
            var token = surface.RegisterPropertyChangedCallback(FrameworkElement.TagProperty, OnGroupTagChanged);
            _groupArtwork.Add(surface, (token, null));
        }
        UseGroupArtwork(surface);
    }

    private void OnGroupUnloaded(object sender, RoutedEventArgs args)
    {
        // ItemsView can recycle a still-attached template without another Loaded (as with PosterCard).
        if (sender is not FrameworkElement surface || surface.XamlRoot is not null) return;
        if (ReferenceEquals(_groupMenu?.Surface, sender)) DismissGroupMenu();
        _hoveredGroups.Remove(surface);
        if (_groupArtwork.Remove(surface, out var state))
        {
            surface.UnregisterPropertyChangedCallback(FrameworkElement.TagProperty, state.Token);
            ReleaseGroupArtwork(surface, state.Group);
        }
    }

    private void OnGroupTagChanged(DependencyObject sender, DependencyProperty property)
    {
        if (sender is FrameworkElement surface) UseGroupArtwork(surface);
    }

    private void UseGroupArtwork(FrameworkElement surface)
    {
        if (!_groupArtwork.TryGetValue(surface, out var state)) return;
        var group = surface.Tag as LocalLibraryGroup;
        if (!ReferenceEquals(state.Group, group))
        {
            if (ReferenceEquals(_groupMenu?.Surface, surface)) DismissGroupMenu();
            ReleaseGroupArtwork(surface, state.Group);
            _groupArtwork[surface] = (state.Token, group);
        }
        if (surface.XamlRoot is null || group is null) return;
        _artworkOwners[group] = surface;
        _ = group.EnsurePosterAsync();
    }

    private void ReleaseGroupArtwork(FrameworkElement surface, LocalLibraryGroup? group)
    {
        if (group is null || !_artworkOwners.TryGetValue(group, out var owner) || !ReferenceEquals(owner, surface)) return;
        _artworkOwners.Remove(group);
        group.ReleasePoster();
    }

    private void ReleaseGroupArtwork()
    {
        foreach (var (surface, state) in _groupArtwork)
            surface.UnregisterPropertyChangedCallback(FrameworkElement.TagProperty, state.Token);
        _groupArtwork.Clear();
        foreach (var group in _artworkOwners.Keys) group.ReleasePoster();
        _artworkOwners.Clear();
    }

    /// <summary>悬停或键盘焦点进入卡片时浮出操作；焦点仍在卡内时不能收起按钮。</summary>
    private void OnGroupPointerEntered(object sender, PointerRoutedEventArgs args)
    {
        if (sender is FrameworkElement surface) _hoveredGroups.Add(surface);
        ShowGroupActions(sender, true);
    }

    private void OnGroupPointerExited(object sender, PointerRoutedEventArgs args)
    {
        if (sender is not FrameworkElement surface) return;
        _hoveredGroups.Remove(surface);
        ShowGroupActions(surface, HasGroupFocus(surface) || HasGroupMenu(surface));
    }

    private void OnGroupGotFocus(object sender, RoutedEventArgs args) => ShowGroupActions(sender, true);

    private void OnGroupLostFocus(object sender, RoutedEventArgs args)
    {
        if (sender is not FrameworkElement surface) return;
        // Wait for the native focus transaction so moving to another action in this card stays visible.
        DispatcherQueue.TryEnqueue(() => ShowGroupActions(surface, _hoveredGroups.Contains(surface) || HasGroupFocus(surface) || HasGroupMenu(surface)));
    }

    private static bool HasGroupFocus(FrameworkElement surface)
    {
        if (surface.XamlRoot is not { } root) return false;
        for (var focused = FocusManager.GetFocusedElement(root) as DependencyObject; focused is not null;
            focused = VisualTreeHelper.GetParent(focused))
            if (ReferenceEquals(focused, surface)) return true;
        return false;
    }

    private static void ShowGroupActions(object sender, bool show)
    {
        if (sender is not FrameworkElement surface) return;
        if (surface.FindName("GroupActions") is UIElement actions)
        {
            actions.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            actions.Opacity = show ? 1 : 0;
        }
        if (surface.FindName("GroupHoverShade") is UIElement shade) shade.Opacity = show ? 0.78 : 0;
    }

    /// <summary>操作层上的点击不再交给作品卡，否则按一下收藏会顺带打开详情页。</summary>
    private void OnGroupActionTapped(object sender, TappedRoutedEventArgs args) => args.Handled = true;

    private void OnGroupWatched(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { Tag: LocalLibraryGroup group }) _ = ViewModel.ToggleWatchedAsync(group);
    }

    private void OnGroupFavorite(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { Tag: LocalLibraryGroup group }) _ = ViewModel.ToggleFavoriteAsync(group);
    }

    /// <summary>卡上的「更多」：播放、打开目录、移出/删除作品、重试和刷新。</summary>
    private void OnGroupMore(object sender, RoutedEventArgs args)
    {
        if (sender is not FrameworkElement { Tag: LocalLibraryGroup group } anchor) return;
        ShowGroupMenu(anchor, group);
    }

    private void OnGroupContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        if (sender is not FrameworkElement { Tag: LocalLibraryGroup group } anchor) return;
        ShowGroupMenu(anchor, group);
        args.Handled = true;
    }

    private void ShowGroupMenu(FrameworkElement anchor, LocalLibraryGroup group)
    {
        DismissGroupMenu();
        var menu = new MenuFlyout();
        var interaction = new GroupMenuInteraction(menu, anchor, FindGroupSurface(anchor), group);
        _groupMenu = interaction;
        if (interaction.Surface is { } surface)
        {
            ShowGroupActions(surface, true);
            surface.Unloaded += OnMenuSurfaceUnloaded;
        }
        menu.Closed += (_, _) => { interaction.Open = false; FinishGroupMenu(interaction); };
        var play = new MenuFlyoutItem { Text = "播放", Tag = group, Icon = new FontIcon { Glyph = "\uE768" } };
        play.Click += OnGroupPlay;
        menu.Items.Add(play);
        var open = new MenuFlyoutItem { Text = "打开所在文件夹", Tag = group, Icon = new FontIcon { Glyph = "\uE838" } };
        open.Click += OnGroupOpenLocation;
        menu.Items.Add(open);
        menu.Items.Add(new MenuFlyoutSeparator());
        var remove = new MenuFlyoutItem { Text = UiText.Translate("移出媒体库"), Tag = group, Icon = new FontIcon { Glyph = "\uE74D" } };
        remove.Click += OnGroupRemove;
        menu.Items.Add(remove);
        var delete = new MenuFlyoutItem
        {
            Text = UiText.Translate("删除本地文件"),
            Tag = group,
            Icon = new FontIcon { Glyph = "\uE74D" }
        };
        delete.Click += OnGroupDelete;
        menu.Items.Add(delete);
        if (group.Incomplete)
        {
            var retry = new MenuFlyoutItem { Text = UiText.Translate("重试本库未完成项"), Icon = new FontIcon { Glyph = "\uE72C" } };
            retry.Click += (_, _) => _ = RunGroupMenuCommandAsync(interaction, ViewModel.RetryIncompleteAsync);
            menu.Items.Add(retry);
        }
        var refresh = new MenuFlyoutItem { Text = "刷新媒体库", Icon = new FontIcon { Glyph = "\uE72C" } };
        refresh.Click += (_, _) => _ = RunGroupMenuCommandAsync(interaction, ViewModel.ReloadAsync);
        menu.Items.Add(refresh);
        try { menu.ShowAt(anchor); }
        catch { DismissGroupMenu(); throw; }
    }

    private void OnGroupRemove(object sender, RoutedEventArgs args)
    {
        RunGroupMenuCommand(sender, ViewModel.RemoveGroupAsync);
    }

    private void OnGroupDelete(object sender, RoutedEventArgs args)
    {
        RunGroupMenuCommand(sender, ViewModel.DeleteGroupFilesAsync);
    }

    private void OnGroupPlay(object sender, RoutedEventArgs args)
    {
        RunGroupMenuCommand(sender, ViewModel.PlayAsync);
    }

    private void OnGroupOpenLocation(object sender, RoutedEventArgs args)
    {
        RunGroupMenuCommand(sender, group => { ViewModel.OpenLocation(group); return Task.CompletedTask; });
    }

    private void RunGroupMenuCommand(object sender, Func<LocalLibraryGroup, Task> command)
    {
        if (sender is MenuFlyoutItem item && _groupMenu is { } interaction && interaction.Menu.Items.Contains(item))
            _ = RunGroupMenuCommandAsync(interaction, () => command(interaction.Group));
    }

    private async Task RunGroupMenuCommandAsync(GroupMenuInteraction interaction, Func<Task> command)
    {
        if (!ReferenceEquals(_groupMenu, interaction) || interaction.Running) return;
        interaction.Running = true;
        try { await command(); }
        catch (OperationCanceledException) { /* An abandoned confirmation is cancellation, not a failure. */ }
        catch (Exception)
        {
            if (ReferenceEquals(_groupMenu, interaction))
            {
                ViewModel.NoticeTitle = UiText.Translate("操作失败");
                ViewModel.NoticeMessage = UiText.Translate("请刷新媒体库后重试。");
                ViewModel.NoticeSeverity = InfoBarSeverity.Error;
                ViewModel.NoticeOpen = true;
            }
        }
        finally { interaction.Running = false; FinishGroupMenu(interaction); }
    }

    // MenuFlyout and ContentDialog move focus to PopupRoot. Keep the card alive until both have closed.
    private bool HasGroupMenu(FrameworkElement surface) => ReferenceEquals(_groupMenu?.Surface, surface);

    private void FinishGroupMenu(GroupMenuInteraction interaction)
    {
        if (interaction.Open || interaction.Running || !ReferenceEquals(_groupMenu, interaction)) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (interaction.Open || interaction.Running || !ReferenceEquals(_groupMenu, interaction)) return;
            _groupMenu = null;
            if (interaction.Surface is not { } surface) return;
            surface.Unloaded -= OnMenuSurfaceUnloaded;
            if (!IsLoaded || !surface.IsLoaded || !ReferenceEquals(surface.Tag, interaction.Group)
                || !ViewModel.Groups.Contains(interaction.Group) || !ReferenceEquals(surface.XamlRoot, XamlRoot))
            {
                ShowGroupActions(surface, false);
                return;
            }
            ShowGroupActions(surface, true);
            var target = interaction.Anchor as Control ?? surface.FindName("GroupMore") as Control ?? surface as Control;
            if (target is { IsLoaded: true, IsEnabled: true } && ReferenceEquals(target.XamlRoot, XamlRoot))
                target.Focus(FocusState.Keyboard);
            ShowGroupActions(surface, _hoveredGroups.Contains(surface) || HasGroupFocus(surface));
        });
    }

    private static FrameworkElement? FindGroupSurface(FrameworkElement anchor)
    {
        for (DependencyObject? node = anchor; node is not null; node = VisualTreeHelper.GetParent(node))
            if (node is ItemContainer surface) return surface;
        return null;
    }

    private void OnMenuSurfaceUnloaded(object sender, RoutedEventArgs args)
    {
        if (ReferenceEquals(_groupMenu?.Surface, sender)) DismissGroupMenu();
    }

    private void DismissGroupMenu()
    {
        if (_groupMenu is not { } interaction) return;
        _groupMenu = null;
        if (interaction.Surface is { } surface)
        {
            surface.Unloaded -= OnMenuSurfaceUnloaded;
            ShowGroupActions(surface, false);
        }
        interaction.Menu.Hide();
    }

    private sealed class GroupMenuInteraction(MenuFlyout menu, FrameworkElement anchor, FrameworkElement? surface, LocalLibraryGroup group)
    {
        internal MenuFlyout Menu { get; } = menu;
        internal FrameworkElement Anchor { get; } = anchor;
        internal FrameworkElement? Surface { get; } = surface;
        internal LocalLibraryGroup Group { get; } = group;
        internal bool Open { get; set; } = true;
        internal bool Running { get; set; }
    }

    public void Release() { DismissGroupMenu(); ReleaseGroupArtwork(); _hoveredGroups.Clear(); ViewModel.Cancel(); }
    protected override void OnNavigatedFrom(NavigationEventArgs args) { Release(); base.OnNavigatedFrom(args); }
}
