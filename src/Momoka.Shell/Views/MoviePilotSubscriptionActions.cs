using Momoka.MoviePilot;
using Momoka.Shell.Localization;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

/// <summary>订阅封面的分享、活动与文件统计弹窗。业务调用及访问期由视图模型持有。</summary>
internal static class MoviePilotSubscriptionActions
{
    private static readonly HashSet<XamlRoot> OpenRoots = [];
    internal static Task ShareAsync(FrameworkElement owner, MoviePilotSubscriptionsViewModel host,
        MoviePilotSubscriptionCard card, MoviePilotService service) =>
        ShowAsync(owner, card.Subscription, service, () => !host.Working && host.Owns(card), "分享订阅");

    internal static Task ActivityAsync(FrameworkElement owner, MoviePilotSubscriptionsViewModel host,
        MoviePilotSubscriptionCard card, MoviePilotService service, bool history = false, Func<bool>? owns = null) =>
        ShowAsync(owner, card.Subscription, service, owns ?? (() => !host.Working && host.Owns(card)), "订阅活动", history);

    internal static Task ActivityAsync(FrameworkElement owner, MoviePilotSubscription subscription, MoviePilotService service,
        Func<bool> owns, bool history) => ShowAsync(owner, subscription, service, owns, "订阅活动", history);

    internal static Task FilesAsync(FrameworkElement owner, MoviePilotSubscriptionsViewModel host,
        MoviePilotSubscriptionCard card, MoviePilotService service) =>
        ShowAsync(owner, card.Subscription, service, () => !host.Working && host.Owns(card), "文件统计");

    internal static Task LogsAsync(FrameworkElement owner, MoviePilotSubscriptionsViewModel host,
        MoviePilotSubscriptionCard card, MoviePilotService service) =>
        ShowLogsAsync(owner, card.Subscription, service, () => !host.Working && host.Owns(card));

    private static async Task ShowLogsAsync(FrameworkElement owner, MoviePilotSubscription subscription,
        MoviePilotService service, Func<bool> owns)
    {
        if (owner.XamlRoot is not { } root || !OpenRoots.Add(root)) return;
        try { await MoviePilotSubscriptionLogsDialog.ShowAsync(owner, subscription, service, owns); }
        finally { OpenRoots.Remove(root); }
    }

    private static async Task ShowAsync(FrameworkElement owner, MoviePilotSubscription subscription,
        MoviePilotService service, Func<bool> owns, string title, bool history = false)
    {
        if (owner.XamlRoot is not { } root || !OpenRoots.Add(root)) return;
        try { await ShowCoreAsync(owner, subscription, service, owns, title, history); }
        finally { OpenRoots.Remove(root); }
    }

    private static async Task ShowCoreAsync(FrameworkElement owner, MoviePilotSubscription subscription,
        MoviePilotService service, Func<bool> owns, string title, bool history = false)
    {
        if (owner.XamlRoot is not { } root || !owns() || !service.Available) return;
        using var vm = new MoviePilotSubscriptionActionsViewModel();
        vm.Attach(service, subscription, owns);
        MoviePilotSubscriptionActivityView? activityView = null;
        var panel = new StackPanel { Spacing = (double)Application.Current.Resources["EgSpaceM"] };
        DialogControls.Apply(panel);
        panel.Children.Add(Text(subscription.Media.Display));
        var progress = new ProgressBar
        {
            IsIndeterminate = true,
            Visibility = Visibility.Collapsed,
            Style = (Style)Application.Current.Resources["EgActivityBarStyle"]
        };
        var notice = new InfoBar { IsClosable = true };
        panel.Children.Add(progress);
        panel.Children.Add(notice);
        var scroll = new ScrollViewer { Padding = DialogControls.ScrollBarLane, Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var dialog = new ContentDialog
        {
            Style = (Style)Application.Current.Resources["EgPosterDialogStyle"],
            XamlRoot = root,
            RequestedTheme = owner.ActualTheme,
            Title = UiText.Translate(title),
            Content = scroll,
            CloseButtonText = UiText.Translate("关闭订阅弹窗"),
            DefaultButton = ContentDialogButton.None
        };
        dialog.Resources["ContentDialogMaxWidth"] = 820d;
        AutomationProperties.SetAutomationId(dialog, "SubscriptionActionDialog");
        void Resize()
        {
            panel.Width = Math.Max(200, Math.Min(720, root.Size.Width - 100));
            scroll.MaxHeight = Math.Max(120, root.Size.Height - 230);
        }
        void SizeChanged(XamlRoot sender, XamlRootChangedEventArgs args) => Resize();
        root.Changed += SizeChanged;
        Resize();
        Action sync = () => { };
        vm.PropertyChanged += (_, _) =>
        {
            progress.Visibility = vm.Busy ? Visibility.Visible : Visibility.Collapsed;
            notice.IsOpen = vm.NoticeOpen;
            notice.Visibility = vm.NoticeOpen ? Visibility.Visible : Visibility.Collapsed;
            notice.Title = vm.NoticeTitle;
            notice.Message = vm.NoticeMessage;
            notice.Severity = vm.NoticeSeverity;
            sync();
        };
        notice.Visibility = Visibility.Collapsed;
        if (title == "分享订阅")
        {
            panel.Children.Add(Text("将订阅规则公开分享到 MoviePilot 社区。"));
            var shareTitle = new TextBox
            {
                Header = "标题",
                IsReadOnly = true,
                Text = subscription.Media.Title + (subscription.Media.Season is { } season ? $" S{season:00}" : "")
            };
            var comment = new TextBox { Header = "分享说明", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 90 };
            var user = new TextBox { Header = "分享人" };
            Id(shareTitle, "SubscriptionShareTitle"); Id(comment, "SubscriptionShareComment"); Id(user, "SubscriptionShareUser");
            panel.Children.Add(shareTitle); panel.Children.Add(comment); panel.Children.Add(user);
            dialog.PrimaryButtonText = "分享";
            sync = () =>
            {
                dialog.IsPrimaryButtonEnabled = !vm.Busy && !string.IsNullOrWhiteSpace(comment.Text) && !string.IsNullOrWhiteSpace(user.Text);
                comment.IsEnabled = user.IsEnabled = !vm.Busy;
            };
            comment.TextChanged += (_, _) => sync(); user.TextChanged += (_, _) => sync(); sync();
            dialog.PrimaryButtonClick += async (_, args) =>
            {
                args.Cancel = true;
                if (vm.Busy) return;
                var deferral = args.GetDeferral();
                try { args.Cancel = !await vm.ShareAsync(comment.Text, user.Text); }
                finally { deferral.Complete(); }
            };
            dialog.Closing += (_, args) => { if (vm.Busy) args.Cancel = true; };
        }
        else if (title == "订阅活动")
        {
            activityView = new(dialog, scroll, service, subscription, owns, history);
            panel.Children.Add(activityView.Root);
        }
        else
        {
            var retry = Button(UiText.Translate("刷新"), "SubscriptionFilesRefresh");
            var rows = new StackPanel { Spacing = 8 };
            panel.Children.Add(retry); panel.Children.Add(rows);
            async Task Read()
            {
                var files = await vm.LoadFilesAsync();
                if (files is null) return;
                rows.Children.Clear(); rows.Children.Add(Text(files.Summary));
                foreach (var episode in files.Episodes)
                {
                    var row = new Expander
                    {
                        Header = $"{episode.Label} · {episode.Status}",
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        Content = Text(string.IsNullOrEmpty(episode.Files) ? "暂无入库或下载文件。" : episode.Files)
                    };
                    Id(row, "SubscriptionFileRow"); rows.Children.Add(row);
                }
            }
            sync = () => retry.IsEnabled = !vm.Busy;
            retry.Click += async (_, _) => await Read();
            dialog.Opened += async (_, _) => await Read();
        }
        void Invalidate() { activityView?.Dispose(); vm.Cancel(); dialog.Hide(); }
        void Unloaded(object sender, RoutedEventArgs args) => Invalidate();
        void AvailabilityChanged(object? sender, EventArgs args)
        {
            if (!service.Available || !service.IsCurrentSubscription(subscription) || !owns())
                owner.DispatcherQueue.TryEnqueue(Invalidate);
        }
        owner.Unloaded += Unloaded;
        service.AvailabilityChanged += AvailabilityChanged;
        try { await MoviePilotDialog.ShowAsync(dialog, service); }
        finally
        {
            service.AvailabilityChanged -= AvailabilityChanged;
            owner.Unloaded -= Unloaded;
            root.Changed -= SizeChanged;
            activityView?.Dispose();
            vm.Cancel();
        }
    }

    private static void Id(DependencyObject element, string id) => AutomationProperties.SetAutomationId(element, id);
    private static TextBlock Text(string text, string? id = null)
    {
        var block = new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
            Style = (Style)Application.Current.Resources["EgBodyStyle"]
        };
        if (id is not null) Id(block, id);
        return block;
    }
    private static Button Button(string text, string id)
    {
        var button = new Button { Content = text, Style = (Style)Application.Current.Resources["EgDialogSecondaryButtonStyle"] };
        Id(button, id);
        return button;
    }
}
