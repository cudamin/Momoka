using System.Collections.ObjectModel;
using System.ComponentModel;
using Momoka.Diagnostics;
using Momoka.Playback;
using Momoka.Shell.Interop;
using Momoka.Shell.Localization;
using Momoka.Shell.ViewModels;
using Windows.System;

namespace Momoka.Shell.Views;

public sealed partial class ShortcutGuidePanel : UserControl
{
    private readonly ObservableCollection<ShortcutGuideRow> _matches = [];
    private List<ShortcutGuideRow> _rows = [];

    public ShortcutGuidePanel()
    {
        InitializeComponent();
        ShortcutGuideSearch.PlaceholderText = UiText.Translate("搜索操作或按键");
        AutomationProperties.SetName(ShortcutGuideSearch, ShortcutGuideSearch.PlaceholderText);
        AutomationProperties.SetName(ShortcutGuideList, UiText.Translate("快捷键"));
        ShortcutGuideList.ItemsSource = _matches;
        ShortcutGuideEmpty.Text = UiText.Translate("没有匹配的快捷键");
    }

    internal static async Task ShowAsync(FrameworkElement owner, Func<List<ShortcutGuideRow>> getRows,
        PlayerViewModel? player = null, ShellPage? shell = null)
    {
        if (owner.XamlRoot is not { } root || PanelDismissal.HasChildPopup(root)) return;
        try
        {
            var panel = new ShortcutGuidePanel();
            var action = player is null ? ShortcutGuideRows.Browse : ShortcutGuideRows.Player;
            var dialog = new ContentDialog
            {
                XamlRoot = root,
                Content = panel,
                Style = (Style)Application.Current.Resources["EgDialogSurfaceStyle"],
                RequestedTheme = owner.ActualTheme,
                Title = UiText.Translate(ShortcutCatalog.Label(action)),
                CloseButtonText = UiText.Translate("完成")
            };
            void Close() => dialog.Hide();
            void OwnerUnloaded(object sender, RoutedEventArgs args) => Close();
            void Refresh()
            {
                panel._rows = getRows();
                panel.Filter();
            }
            void QueueChanged(object? sender, EventArgs args) => Refresh();
            void PlaybackChanged(object? sender, PropertyChangedEventArgs args)
            {
                if (args.PropertyName is nameof(PlayerViewModel.EpisodeControlsVisible) or nameof(PlayerViewModel.VersionControlsVisible)
                    or nameof(PlayerViewModel.DanmakuAvailable) or nameof(PlayerViewModel.SkipOffered) or nameof(PlayerViewModel.Tracks))
                    Refresh();
            }
            Refresh();
            dialog.Opened += (_, _) => panel.ShortcutGuideSearch.Focus(FocusState.Keyboard);
            dialog.PreviewKeyDown += (_, args) =>
            {
                if (args.Handled || KeyStrokeInterop.Token(args.Key, args.KeyStatus.IsExtendedKey) is not { } token) return;
                var key = ShortcutKeyCatalog.Stroke(token, Native.CtrlHeld, Native.AltHeld, Native.ShiftHeld);
                if (!panel._rows.Any(row => row.Id == action && row.Stroke == key)) return;
                // 允许 F1 等功能键直接收起。改成字符或编辑快捷键后，搜索框仍正常输入和全选。
                if (panel.ShortcutGuideSearch.FocusState != FocusState.Unfocused && IsEditingKey(args.Key, key)) return;
                args.Handled = true;
                if (!args.KeyStatus.WasKeyDown) Close();
            };
            owner.Unloaded += OwnerUnloaded;
            ShellPrefs.ShortcutsChanged += Refresh;
            if (shell is not null) shell.NoticeChanged += Refresh;
            if (player is not null)
            {
                player.PlayerHidden += Close;
                player.PlaybackStarted += Close;
                player.QueueChanged += QueueChanged;
                player.ChaptersChanged += Refresh;
                player.PropertyChanged += PlaybackChanged;
            }
            try { await dialog.ShowAsync(); }
            finally
            {
                owner.Unloaded -= OwnerUnloaded;
                ShellPrefs.ShortcutsChanged -= Refresh;
                if (shell is not null) shell.NoticeChanged -= Refresh;
                if (player is not null)
                {
                    player.PlayerHidden -= Close;
                    player.PlaybackStarted -= Close;
                    player.QueueChanged -= QueueChanged;
                    player.ChaptersChanged -= Refresh;
                    player.PropertyChanged -= PlaybackChanged;
                }
            }
        }
        catch (Exception error) { Log.Error("快捷键", "打开快捷键速查失败", error); }
    }

    private static bool IsEditingKey(VirtualKey key, KeyStroke stroke)
    {
        if (key is >= VirtualKey.F1 and <= VirtualKey.F24) return false;
        if (!stroke.Ctrl && !stroke.Alt) return true;
        return key is VirtualKey.Control or VirtualKey.Menu or VirtualKey.Shift or VirtualKey.Tab
            or VirtualKey.Left or VirtualKey.Right or VirtualKey.Home or VirtualKey.End or VirtualKey.Back or VirtualKey.Delete
            || stroke.Ctrl && key is VirtualKey.A or VirtualKey.C or VirtualKey.X or VirtualKey.V or VirtualKey.Y or VirtualKey.Z;
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs args) => Filter();

    private void Filter()
    {
        if (ShortcutGuideList is null || ShortcutGuideEmpty is null) return;
        var query = ShortcutGuideSearch.Text;
        var matches = _rows.Where(row => row.Matches(query)).ToArray();
        if (_matches.SequenceEqual(matches)) return;
        _matches.Clear();
        foreach (var row in matches) _matches.Add(row);
        ShortcutGuideEmpty.Visibility = matches.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ShortcutGuideList.Visibility = matches.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }
}
