using Momoka.MoviePilot;
using Momoka.Shell.Localization;
using Momoka.Shell.Presentation;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

/// <summary>订阅完成／归档历史列表；历史活动沿用活动弹窗的 history=true 入口。</summary>
public sealed partial class MoviePilotSubscriptionHistoryView : UserControl
{
    internal MoviePilotSubscriptionHistoryViewModel ViewModel { get; } = new();
    private bool _attached;
    private bool _noticeOpen;
    private bool _morePending;

    public MoviePilotSubscriptionHistoryView()
    {
        InitializeComponent();
        TypePicker.Header = UiText.Translate("类型");
        TypePicker.ItemsSource = new[] { UiText.Translate("电影"), UiText.Translate("电视剧") };
        TypePicker.SelectedIndex = 0;
        Empty.Text = UiText.Translate("暂无完成或归档的订阅历史。");
        More.Content = UiText.Translate("加载更多");
        ViewModel.Changed += OnChanged;
    }

    internal void Attach(MoviePilotService service, string mediaType, bool canChooseType,
        ConfirmRequest confirm)
    {
        ViewModel.Attach(service, mediaType, canChooseType,
            (title, message, primary) => confirm(UiText.Translate(title), message, UiText.Translate(primary)));
        _attached = true;
        TypePicker.IsEnabled = canChooseType;
        TypePicker.SelectedIndex = mediaType == "电视剧" ? 1 : 0;
        Sync();
    }

    internal void Detach()
    {
        _attached = false;
        ViewModel.Detach();
        Rows.Children.Clear();
        Sync();
    }

    internal Task ActivateAsync() => ViewModel.ActivateAsync();
    internal void Deactivate() => ViewModel.Deactivate();

    private void OnChanged(object? sender, EventArgs args)
    {
        if (!DispatcherQueue.HasThreadAccess)
        {
            DispatcherQueue.TryEnqueue(Sync);
            return;
        }
        Sync();
    }

    private void Sync()
    {
        Count.Text = ViewModel.CountText;
        Progress.Visibility = ViewModel.Busy ? Visibility.Visible : Visibility.Collapsed;
        var noticeOpened = !_noticeOpen && ViewModel.NoticeOpen;
        _noticeOpen = ViewModel.NoticeOpen;
        Notice.IsOpen = ViewModel.NoticeOpen;
        Notice.Visibility = ViewModel.NoticeOpen ? Visibility.Visible : Visibility.Collapsed;
        Notice.Message = ViewModel.Notice;
        Notice.Severity = InfoBarSeverity.Error;
        Empty.Visibility = ViewModel.Empty ? Visibility.Visible : Visibility.Collapsed;
        HistoryRetry.Visibility = ViewModel.CanRetry ? Visibility.Visible : Visibility.Collapsed;
        More.IsEnabled = !ViewModel.Busy && _attached;
        More.Visibility = ViewModel.HasMore ? Visibility.Visible : Visibility.Collapsed;
        TypePicker.IsEnabled = ViewModel.CanChooseType && !ViewModel.Busy;
        SyncRows();
        if (_morePending && !ViewModel.Busy)
        {
            _morePending = false;
            if (ViewModel.NoticeOpen && More.Visibility == Visibility.Visible) RevealFooter(focusMore: true);
        }
        else if (noticeOpened)
        {
            RevealFooter(focusMore: false);
        }
    }

    /// <summary>续页失败后把错误说明与续读键带回当前视口；还焦只针对用户刚点的续读键。</summary>
    private void RevealFooter(bool focusMore)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            UpdateLayout();
            if (More.Visibility == Visibility.Visible)
                More.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = 1 });
            else
                Notice.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
            if (focusMore) More.Focus(FocusState.Keyboard);
        });
    }

    private void SyncRows()
    {
        if (!_attached) return;
        // 读更多或弹出确认层时，已有行和焦点保持原位。重读或换连接即使编号重用也要换掉旧操作。
        var keep = 0;
        while (keep < Rows.Children.Count && keep < ViewModel.Items.Count
            && Rows.Children[keep] is Border row && ReferenceEquals(row.Tag, ViewModel.Items[keep])) keep++;
        while (Rows.Children.Count > keep) Rows.Children.RemoveAt(Rows.Children.Count - 1);
        foreach (var item in ViewModel.Items.Skip(keep))
        {
            var title = new TextBlock
            {
                Text = MoviePilotSubscriptionText.Title(item),
                Style = (Style)Application.Current.Resources["EgBodyStyle"],
                TextWrapping = TextWrapping.Wrap
            };
            var metadata = new TextBlock
            {
                Text = MoviePilotSubscriptionText.Metadata(item),
                Style = (Style)Application.Current.Resources["EgCaptionStyle"],
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["EgTextDimBrush"]
            };
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var activity = new Button { Content = UiText.Translate("查看活动"), Style = (Style)Application.Current.Resources["EgSecondaryButtonStyle"] };
            var delete = new Button { Content = UiText.Translate("删除"), Style = (Style)Application.Current.Resources["EgSecondaryButtonStyle"] };
            AutomationProperties.SetAutomationId(activity, $"SubscriptionHistoryActivity_{item.Id}");
            AutomationProperties.SetAutomationId(delete, $"SubscriptionHistoryDelete_{item.Id}");
            activity.Click += (_, _) =>
            {
                if (ViewModel.Service is { } service)
                    _ = MoviePilotSubscriptionActions.ActivityAsync(this, item, service, () => ViewModel.Owns(item), history: true);
            };
            delete.Click += async (_, _) => await ViewModel.DeleteAsync(item);
            actions.Children.Add(activity); actions.Children.Add(delete);
            Rows.Children.Add(new Border
            {
                Tag = item,
                Padding = new Thickness(14),
                BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["EgBorderBrush"],
                BorderThickness = new Thickness(1),
                CornerRadius = (CornerRadius)Application.Current.Resources["EgCardCornerRadius"],
                Child = new StackPanel { Spacing = 6, Children = { title, metadata, actions } }
            });
        }
    }

    internal static string MediaTypeAt(int selectedIndex) => selectedIndex switch
    {
        0 => "电影",
        1 => "电视剧",
        _ => ""
    };

    private async void OnTypeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_attached || MediaTypeAt(TypePicker.SelectedIndex) is not { Length: > 0 } mediaType) return;
        await ViewModel.SetMediaTypeAsync(mediaType);
    }

    private void OnRetry(object sender, RoutedEventArgs e) => _ = ViewModel.ReloadAsync();
    private void OnMore(object sender, RoutedEventArgs e)
    {
        _morePending = true;
        _ = ViewModel.LoadMoreAsync();
    }
}
