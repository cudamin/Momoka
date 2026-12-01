using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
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
        vm.Attach(service, subscription, owns, history);
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(Text(subscription.Media.Display));
        var progress = new ProgressBar { IsIndeterminate = true, Visibility = Visibility.Collapsed };
        var notice = new InfoBar { IsClosable = true };
        panel.Children.Add(progress);
        panel.Children.Add(notice);
        var scroll = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var dialog = new ContentDialog
        {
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
            var filters = new WrapRow { Spacing = 12 };
            var days = new ComboBox { Header = UiText.Translate("时间范围"), ItemsSource = new[] { "最近 7 天", "最近 30 天", "全部" }.Select(UiText.Translate).ToArray(), SelectedIndex = 0, MinWidth = 140 };
            var kind = new ComboBox { Header = UiText.Translate("活动类型"), ItemsSource = new[] { "全部", "创建", "订阅更新", "状态变更", "完成", "刷新", "搜索" }.Select(UiText.Translate).ToArray(), SelectedIndex = 0, MinWidth = 140 };
            // WinUI Gallery (6de91fe), Samples/CalendarDatePicker/CalendarDatePickerPage.xaml (Header/Placeholder); Learn Calendar date picker (2026-12-01) documents Date/DateChanged.
            var date = new CalendarDatePicker { Header = UiText.Translate("指定日期"), MinWidth = 180, PlaceholderText = UiText.Translate("选择日期") };
            Id(days, "SubscriptionActivityDays"); Id(kind, "SubscriptionActivityKind"); Id(date, "SubscriptionActivityDate");
            var retry = Button(UiText.Translate("刷新"), "SubscriptionActivityRefresh");
            filters.Children.Add(days); filters.Children.Add(date); filters.Children.Add(kind); filters.Children.Add(retry);
            panel.Children.Add(filters);
            var rows = new StackPanel { Spacing = 8 };
            var empty = Text(UiText.Translate("暂无订阅活动。"), "SubscriptionActivityEmpty");
            var more = Button(UiText.Translate("加载更多"), "SubscriptionActivityMore");
            panel.Children.Add(empty); panel.Children.Add(rows); panel.Children.Add(more);
            var kinds = new string?[] { null, "created", "updated", "status", "completed", "refresh", "search" };
            var detailButtons = new List<Button>();
            async Task Read(bool next)
            {
                if (vm.Busy) return;
                if (!next) { rows.Children.Clear(); detailButtons.Clear(); }
                DateOnly? selectedDate = date.Date is { } picked ? DateOnly.FromDateTime(picked.DateTime) : null;
                int? period = selectedDate is not null ? null : days.SelectedIndex switch { 0 => 7, 1 => 30, _ => (int?)null };
                await vm.LoadActivityAsync(period, kinds[Math.Max(0, kind.SelectedIndex)], next, selectedDate);
                foreach (var activity in vm.Activities.Skip(rows.Children.Count))
                {
                    var content = new StackPanel { Spacing = 8 };
                    content.Children.Add(Text(activity.Summary));
                    var details = Text("");
                    var load = Button(UiText.Translate("查看详情"), "SubscriptionActivityDetails");
                    load.Click += async (_, _) =>
                    {
                        var value = await vm.LoadDetailsAsync(activity);
                        if (value is null) return;
                        details.Text = string.IsNullOrWhiteSpace(value) ? UiText.Translate("暂无详细记录。") : value;
                        load.Visibility = Visibility.Collapsed;
                    };
                    detailButtons.Add(load); content.Children.Add(load); content.Children.Add(details);
                    var row = new Expander
                    {
                        Header = activity.Title + " · " + activity.StartedAt?.ToLocalTime().ToString("MM-dd HH:mm"),
                        Content = content,
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        HorizontalContentAlignment = HorizontalAlignment.Stretch
                    };
                    Id(row, "SubscriptionActivityRow"); rows.Children.Add(row);
                }
                sync();
            }
            sync = () =>
            {
                days.IsEnabled = retry.IsEnabled = more.IsEnabled = !vm.Busy;
                date.IsEnabled = kind.IsEnabled = !vm.Busy;
                foreach (var button in detailButtons) button.IsEnabled = !vm.Busy;
                more.Visibility = vm.HasMore ? Visibility.Visible : Visibility.Collapsed;
                empty.Visibility = vm.IsReady && !vm.Busy && !vm.NoticeOpen && vm.Activities.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            };
            var changingDate = false;
            days.SelectionChanged += async (_, _) =>
            {
                if (changingDate) return;
                if (date.Date is not null)
                {
                    changingDate = true;
                    date.Date = null;
                    changingDate = false;
                }
                await Read(false);
            };
            date.DateChanged += async (_, _) =>
            {
                if (changingDate) return;
                if (date.Date is not null && days.SelectedIndex != 2)
                {
                    changingDate = true;
                    days.SelectedIndex = 2;
                    changingDate = false;
                }
                await Read(false);
            };
            kind.SelectionChanged += async (_, _) => await Read(false);
            retry.Click += async (_, _) => await Read(false);
            more.Click += async (_, _) => await Read(true);
            dialog.Opened += async (_, _) => await Read(false);
            sync();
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
        void Invalidate() { vm.Cancel(); dialog.Hide(); }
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
        var button = new Button { Content = text, Style = (Style)Application.Current.Resources["EgSecondaryButtonStyle"] };
        Id(button, id);
        return button;
    }
}
