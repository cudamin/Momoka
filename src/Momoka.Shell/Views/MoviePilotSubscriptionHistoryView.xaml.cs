using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Momoka.MoviePilot;
using Momoka.Shell.Localization;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

/// <summary>订阅完成／归档历史列表；历史活动沿用活动弹窗的 history=true 入口。</summary>
public sealed partial class MoviePilotSubscriptionHistoryView : UserControl
{
    internal MoviePilotSubscriptionHistoryViewModel ViewModel { get; } = new();
    private bool _attached;

    public MoviePilotSubscriptionHistoryView()
    {
        InitializeComponent();
        TypePicker.Header = UiText.Translate("类型");
        TypePicker.ItemsSource = new[] { UiText.Translate("电影"), UiText.Translate("电视剧") };
        TypePicker.SelectedIndex = 0;
        Refresh.Content = UiText.Translate("刷新");
        Empty.Text = UiText.Translate("暂无完成或归档的订阅历史。");
        More.Content = UiText.Translate("加载更多");
        ViewModel.Changed += OnChanged;
    }

    internal void Attach(MoviePilotService service, string mediaType, bool canChooseType,
        ConfirmRequest confirm)
    {
        ViewModel.Attach(service, mediaType, canChooseType,
            (title, message, primary) => confirm(UiText.Translate(title), UiText.Translate(message), UiText.Translate(primary)));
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
        Notice.IsOpen = ViewModel.NoticeOpen;
        Notice.Visibility = ViewModel.NoticeOpen ? Visibility.Visible : Visibility.Collapsed;
        Notice.Message = ViewModel.Notice;
        Notice.Severity = InfoBarSeverity.Error;
        Empty.Visibility = ViewModel.Empty ? Visibility.Visible : Visibility.Collapsed;
        Refresh.IsEnabled = More.IsEnabled = !ViewModel.Busy && _attached;
        More.Visibility = ViewModel.HasMore ? Visibility.Visible : Visibility.Collapsed;
        TypePicker.IsEnabled = ViewModel.CanChooseType && !ViewModel.Busy;
        RebuildRows();
    }

    private void RebuildRows()
    {
        if (!_attached) return;
        Rows.Children.Clear();
        foreach (var item in ViewModel.Items)
        {
            var title = new TextBlock
            {
                Text = item.Title,
                Style = (Style)Application.Current.Resources["EgBodyStyle"],
                TextWrapping = TextWrapping.Wrap
            };
            var metadata = new TextBlock
            {
                Text = string.Join(" · ", new[] { item.Media.SourceLabel, item.Media.MediaId, item.Media.Type, item.Media.Season is { } season ? UiText.Format("第 {0} 季", season) : "" }.Where(value => !string.IsNullOrWhiteSpace(value))),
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

    private void OnRefresh(object sender, RoutedEventArgs e) => _ = ViewModel.ReloadAsync();
    private void OnMore(object sender, RoutedEventArgs e) => _ = ViewModel.LoadMoreAsync();
}
