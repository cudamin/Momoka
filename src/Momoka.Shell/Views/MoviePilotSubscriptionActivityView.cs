using System.Globalization;
using Microsoft.UI.Dispatching;
using Momoka.Diagnostics;
using Momoka.MoviePilot;
using Momoka.Shell.Localization;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

internal sealed class MoviePilotSubscriptionActivityView : IDisposable
{
    private static readonly string?[] Kinds = [null, "created", "updated", "status", "completed", "refresh", "search"];
    private readonly ContentDialog _dialog;
    private readonly ScrollViewer _scroll;
    private readonly MoviePilotActivityBrowser _browser;
    private readonly DispatcherQueueTimer _timer;
    private readonly StackPanel _groups = new() { Spacing = 8 };
    private readonly Dictionary<MoviePilotActivityBrowser.Day, DayView> _views = [];
    private readonly ComboBox _days;
    private readonly ComboBox _kind;
    private readonly CalendarDatePicker _date;
    private readonly Button _expand;
    private readonly Button _collapse;
    private readonly InfoBar _notice = new() { IsClosable = false, Severity = InfoBarSeverity.Informational };
    private bool _syncing;
    private bool _choosingDate;

    internal StackPanel Root { get; } = new() { Spacing = 12 };

    internal MoviePilotSubscriptionActivityView(ContentDialog dialog, ScrollViewer scroll, MoviePilotService service,
        MoviePilotSubscription subscription, Func<bool> owns, bool history)
    {
        _dialog = dialog;
        _scroll = scroll;
        AutomationProperties.SetAutomationId(scroll, "SubscriptionActivityScroll");
        _browser = new(service, subscription, owns, history);
        _browser.Changed += Update;
        _days = Select("时间范围", "SubscriptionActivityDays", ["最近 7 天", "最近 30 天", "全部"]);
        _kind = Select("活动类型", "SubscriptionActivityKind", ["全部", "创建", "订阅更新", "状态变更", "完成", "刷新", "搜索"]);
        _date = new() { Header = UiText.Translate("指定日期"), MinWidth = 180, PlaceholderText = UiText.Translate("选择日期") };
        AutomationProperties.SetAutomationId(_date, "SubscriptionActivityDate");
        var refresh = Button("刷新", "SubscriptionActivityRefresh");
        refresh.VerticalAlignment = VerticalAlignment.Bottom;
        var filters = new WrapRow { Spacing = 12 };
        foreach (var element in new UIElement[] { _days, _date, _kind, refresh }) filters.Children.Add(element);
        _expand = Button("展开全部日期", "SubscriptionActivityExpandAll");
        _collapse = Button("收起全部日期", "SubscriptionActivityCollapseAll");
        var controls = new WrapRow { Spacing = 8 };
        controls.Children.Add(_expand);
        controls.Children.Add(_collapse);
        Root.Children.Add(filters);
        Root.Children.Add(controls);
        Root.Children.Add(_notice);
        Root.Children.Add(_groups);
        Update();

        _days.SelectionChanged += (_, _) =>
        {
            if (_choosingDate) return;
            _choosingDate = true;
            _date.Date = null;
            _choosingDate = false;
            Run(SelectAsync());
        };
        _date.DateChanged += (_, _) =>
        {
            if (_choosingDate) return;
            _choosingDate = true;
            if (_date.Date is not null) _days.SelectedIndex = -1;
            else if (_days.SelectedIndex < 0) _days.SelectedIndex = 0;
            _choosingDate = false;
            Run(SelectAsync());
        };
        _kind.SelectionChanged += (_, _) => Run(SelectAsync());
        refresh.Click += (_, _) => Run(_browser.RefreshAsync(Today(), quiet: false));
        _expand.Click += (_, _) => Run(_browser.ExpandAllAsync(true));
        _collapse.Click += (_, _) => Run(_browser.ExpandAllAsync(false));
        _timer = dialog.DispatcherQueue.CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(15);
        _timer.Tick += OnTick;
        _dialog.Opened += OnOpened;
        _dialog.Closed += OnClosed;
    }

    private void OnOpened(ContentDialog sender, ContentDialogOpenedEventArgs args)
    {
        Run(SelectAsync());
        _timer.Start();
    }

    private void OnClosed(ContentDialog sender, ContentDialogClosedEventArgs args) => Dispose();

    private void OnTick(DispatcherQueueTimer sender, object args)
    {
        if (_browser.Live) Run(_browser.RefreshAsync(Today(), quiet: true));
        else _timer.Stop();
    }

    private Task SelectAsync() => _browser.SelectAsync(_days.SelectedIndex switch { 0 => 7, 1 => 30, _ => null },
        _date.Date is { } date ? DateOnly.FromDateTime(date.DateTime) : null, Kinds[Math.Max(0, _kind.SelectedIndex)], Today());

    private static DateOnly Today() => DateOnly.FromDateTime(DateTime.Today);

    private void Update()
    {
        _syncing = true;
        try
        {
            var anchor = _scroll.VerticalOffset > 0 && _scroll.XamlRoot is not null ? FindAnchor() : null;
            var currentDays = _browser.Days.ToHashSet();
            foreach (var day in _views.Keys.Where(day => !currentDays.Contains(day)).ToArray())
            {
                _groups.Children.Remove(_views[day].Root);
                _views.Remove(day);
            }
            for (var i = 0; i < _browser.Days.Count; i++)
            {
                var day = _browser.Days[i];
                if (!_views.TryGetValue(day, out var view))
                {
                    view = new(this, day);
                    _views.Add(day, view);
                    _groups.Children.Insert(i, view.Root);
                }
                view.Update();
            }
            _expand.Visibility = _collapse.Visibility = Show(_browser.Grouped);
            _expand.IsEnabled = _browser.Days.Any(day => !day.Expanded);
            _collapse.IsEnabled = _browser.Days.Any(day => day.Expanded);
            _notice.Message = _browser.Notice.Length > 0 ? UiText.Translate(_browser.Notice) : "";
            _notice.IsOpen = _browser.Notice.Length > 0;
            _notice.Visibility = Show(_notice.IsOpen);
            if (anchor is { } item && FindPositions().Any(candidate => ReferenceEquals(candidate, item.Element)))
            {
                _scroll.UpdateLayout();
                double offset = Position(item.Element) - item.Y;
                if (Math.Abs(offset) >= 1) _scroll.ChangeView(null, _scroll.VerticalOffset + offset, null, disableAnimation: true);
            }
        }
        finally { _syncing = false; }
    }

    private (FrameworkElement Element, double Y)? FindAnchor()
    {
        foreach (var child in _groups.Children.OfType<FrameworkElement>())
        {
            double top = Position(child);
            if (child.ActualHeight <= 0 || top + child.ActualHeight <= 0) continue;
            var view = _views.Values.First(view => ReferenceEquals(view.Root, child));
            if (top < 0)
                foreach (var row in view.EventPositions)
                {
                    double rowTop = Position(row);
                    if (row.ActualHeight > 0 && rowTop + row.ActualHeight > 0)
                        return (row, rowTop);
                }
            return (child, top);
        }
        return null;
    }

    private IEnumerable<FrameworkElement> FindPositions() => _groups.Children
        .OfType<FrameworkElement>()
        .Select(root => _views.Values.First(view => ReferenceEquals(view.Root, root)))
        .SelectMany(view => view.EventPositions.Prepend(view.Root));

    private double Position(FrameworkElement element) => element.TransformToVisual(_scroll).TransformPoint(default).Y;

    private void Run(Task task) => _ = ObserveAsync(task);

    private static async Task ObserveAsync(Task task)
    {
        try { await task; }
        catch (OperationCanceledException) { }
        catch (Exception error) { Log.Warn("MoviePilot", "读取订阅活动失败", error); }
    }

    public void Dispose()
    {
        _timer.Stop();
        _timer.Tick -= OnTick;
        _dialog.Opened -= OnOpened;
        _dialog.Closed -= OnClosed;
        _browser.Dispose();
    }

    private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private static ComboBox Select(string label, string id, string[] options)
    {
        var combo = new ComboBox { Header = UiText.Translate(label), ItemsSource = options.Select(UiText.Translate).ToArray(), SelectedIndex = 0, MinWidth = 140 };
        AutomationProperties.SetAutomationId(combo, id);
        return combo;
    }

    private static Button Button(string text, string id)
    {
        var button = new Button { Content = UiText.Translate(text), Style = (Style)Application.Current.Resources["EgDialogSecondaryButtonStyle"] };
        AutomationProperties.SetAutomationId(button, id);
        return button;
    }

    private static Expander Expander(string id, object header, UIElement content)
    {
        var expander = new Expander
        {
            Header = header,
            Content = content,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetAutomationId(expander, id);
        return expander;
    }

    private static TextBlock Text(string text = "") => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        IsTextSelectionEnabled = true,
        Style = (Style)Application.Current.Resources["EgBodyStyle"]
    };

    private sealed class DayView
    {
        private readonly MoviePilotActivityBrowser.Day _day;
        private readonly Expander? _expander;
        private readonly StackPanel _events = new() { Spacing = 8 };
        private readonly Dictionary<string, EventView> _rows = new(StringComparer.Ordinal);
        private readonly ProgressBar _progress = new()
        {
            IsIndeterminate = true,
            Style = (Style)Application.Current.Resources["EgActivityBarStyle"]
        };
        private readonly TextBlock _empty = Text(UiText.Translate("暂无订阅活动。"));
        private readonly InfoBar _failure = new() { Severity = InfoBarSeverity.Error, IsClosable = false };
        private readonly Button _retry = Button("重试", "SubscriptionActivityRetryDay");
        private readonly Button _more = Button("加载更多", "SubscriptionActivityMore");

        internal FrameworkElement Root { get; }
        internal IEnumerable<FrameworkElement> EventPositions =>
            _expander?.IsExpanded == false ? [] : _events.Children.OfType<FrameworkElement>();

        internal DayView(MoviePilotSubscriptionActivityView owner, MoviePilotActivityBrowser.Day day)
        {
            _day = day;
            var content = new StackPanel { Spacing = 8 };
            foreach (var element in new UIElement[] { _events, _progress, _empty, _failure, _retry, _more }) content.Children.Add(element);
            _retry.Click += (_, _) => owner.Run(owner._browser.RetryAsync(day));
            _more.Click += (_, _) => owner.Run(owner._browser.MoreAsync(day));
            if (owner._browser.Grouped)
            {
                var date = day.Date!.Value;
                _expander = Expander("SubscriptionActivityDay_" + date.ToString("yyyyMMdd", CultureInfo.InvariantCulture),
                    date.ToString("D", CultureInfo.GetCultureInfo(UiText.Language)), content);
                _expander.Expanding += (_, _) => { if (!owner._syncing) owner.Run(owner._browser.ExpandAsync(day, true)); };
                _expander.Collapsed += (_, _) => { if (!owner._syncing) owner.Run(owner._browser.ExpandAsync(day, false)); };
            }
            Root = _expander is null ? content : _expander;
            Owner = owner;
        }

        private MoviePilotSubscriptionActivityView Owner { get; }

        internal void Update()
        {
            if (_expander is not null && _expander.IsExpanded != _day.Expanded) _expander.IsExpanded = _day.Expanded;
            var ids = _day.Items.Select(item => item.EventId).ToHashSet(StringComparer.Ordinal);
            foreach (var id in _rows.Keys.Where(id => !ids.Contains(id)).ToArray())
            {
                _events.Children.Remove(_rows[id].Root);
                _rows.Remove(id);
            }

            for (var i = 0; i < _day.Items.Count; i++)
            {
                var item = _day.Items[i];
                if (!_rows.TryGetValue(item.EventId, out var row))
                {
                    row = new(Owner, _day, item);
                    _rows.Add(item.EventId, row);
                    _events.Children.Insert(i, row.Root);
                }
                else if (_events.Children[i] != row.Root)
                {
                    _events.Children.Remove(row.Root);
                    _events.Children.Insert(i, row.Root);
                }
                row.Update(item);
            }
            _progress.Visibility = Show(_day.ShowLoading);
            _empty.Visibility = Show(_day.Loaded && _day.Items.Count == 0);
            _failure.Message = UiText.Translate(_day.Error);
            _retry.Visibility = _failure.Visibility = Show(_day.Failed is not null);
            _failure.IsOpen = _day.Failed is not null;
            _retry.IsEnabled = !_day.Busy;
            _more.Visibility = Show(_day.MoreCursor is not null && _day.Failed is null);
            _more.IsEnabled = !_day.Busy;
        }
    }

    private sealed class EventView
    {
        private readonly TextBlock _summary = Text();
        private readonly TextBlock _details = Text();
        private readonly Button _load = Button("查看详情", "SubscriptionActivityDetails");
        private MoviePilotSubscriptionActivity _item;

        internal Expander Root { get; }

        internal EventView(MoviePilotSubscriptionActivityView owner, MoviePilotActivityBrowser.Day day, MoviePilotSubscriptionActivity item)
        {
            _item = item;
            var panel = new StackPanel { Spacing = 8 };
            panel.Children.Add(_summary);
            panel.Children.Add(_load);
            panel.Children.Add(_details);
            Root = Expander("SubscriptionActivityRow", "", panel);
            _load.Click += (_, _) => owner.Run(ShowDetailsAsync(owner, day));
        }

        internal void Update(MoviePilotSubscriptionActivity item)
        {
            if (_item != item)
            {
                _item = item;
                _details.Text = "";
                _load.Visibility = Visibility.Visible;
            }
            Root.Header = UiText.Translate(item.Title) + (item.StartedAt is { } time
                ? " · " + time.ToLocalTime().ToString("g", CultureInfo.GetCultureInfo(UiText.Language)) : "");
            _summary.Text = item.Summary;
        }

        private async Task ShowDetailsAsync(MoviePilotSubscriptionActivityView owner, MoviePilotActivityBrowser.Day day)
        {
            if (!_load.IsEnabled) return;
            var item = _item;
            _load.IsEnabled = false;
            try
            {
                var value = await owner._browser.DetailsAsync(day, item);
                if (value is null || _item != item) return;
                _details.Text = value.Length == 0 ? UiText.Translate("暂无详细记录。") : value;
                _load.Visibility = Visibility.Collapsed;
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                if (owner._browser.Live && _item == item) _details.Text = UiText.Translate(Failure.Describe(error));
            }
            finally { _load.IsEnabled = true; }
        }
    }
}
