using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Momoka.Configuration;
using Momoka.MoviePilot;
using Momoka.Shell.Localization;
using Momoka.Shell.Presentation;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

public sealed partial class MoviePilotSubscriptionEditor : UserControl
{
    public MoviePilotSubscriptionEditorViewModel ViewModel { get; } = new();
    private ContentDialog? _dialog;
    private Func<Task>? _remove;
    private bool _saved;
    private bool _narrow;
    private bool _syncingPath;
    private readonly FeedbackMotion _siteChevron;
    private readonly FeedbackMotion _filterChevron;
    private int _siteChange;
    private int _filterChange;
    public MoviePilotSubscriptionEditor()
    {
        InitializeComponent();
        _siteChevron = new FeedbackMotion(SubscriptionSitesInput);
        _filterChevron = new FeedbackMotion(FilterGroupsInput);
        // 就地展开的列表没有浮层的轻关闭，点字段和面板之外时收起。
        // 用 handledEventsToo 是因为按钮一类的子控件会先把 PointerPressed 标掉。
        EditorRoot.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnEditorPointerPressed), true);
        ViewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(ViewModel.IntervalMode) or nameof(ViewModel.BestVersion)) LayoutFields();
            if (args.PropertyName == nameof(ViewModel.SavePath)) SyncPathSelection();
            if (args.PropertyName == nameof(ViewModel.SitesExpanded))
                SyncChoicePanel(ViewModel.SitesExpanded, SiteChevronRotation, SubscriptionSitesPanel);
            if (args.PropertyName == nameof(ViewModel.FilterGroupsExpanded))
                SyncChoicePanel(ViewModel.FilterGroupsExpanded, FilterGroupsChevronRotation, FilterGroupsPanel);
            if (args.PropertyName == nameof(ViewModel.Working) && ViewModel.Working) CollapseChoicePanels();
        };
        ViewModel.Paths.CollectionChanged += (_, _) => SyncPathSelection();
    }
    internal void Set(MoviePilotSubscription subscription, MoviePilotService? service = null)
    {
        ViewModel.Attach(subscription, service);
        LayoutFields();
        SyncPathSelection();
    }
    internal MoviePilotSubscriptionEdit Read() => ViewModel.Read();

    internal static async Task<MoviePilotSubscriptionEdit?> ShowAsync(FrameworkElement owner, MoviePilotSubscription subscription,
        MoviePilotService? service = null, Func<MoviePilotSubscriptionEdit, Task>? save = null, Func<Task>? remove = null)
    {
        if (owner.XamlRoot is null) return null;
        var editor = new MoviePilotSubscriptionEditor();
        editor.Set(subscription, service);
        var title = new Grid { ColumnSpacing = 12 };
        title.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        title.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        title.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        title.Children.Add(new FontIcon { Glyph = "\uE9D5" });
        var heading = new StackPanel { Spacing = 4 };
        heading.Children.Add(new TextBlock { Text = UiText.Translate("编辑订阅"), Style = (Style)Application.Current.Resources["EgDialogTitleStyle"] });
        heading.Children.Add(new TextBlock { Text = MoviePilotSubscriptionText.Title(subscription), Style = (Style)Application.Current.Resources["EgCaptionStyle"], TextTrimming = TextTrimming.CharacterEllipsis });
        Grid.SetColumn(heading, 1); title.Children.Add(heading);
        var dialog = new ContentDialog
        {
            Style = (Style)Application.Current.Resources["EgPosterDialogStyle"],
            XamlRoot = owner.XamlRoot,
            RequestedTheme = owner.ActualTheme,
            Title = title,
            Content = editor,
            PrimaryButtonText = UiText.Translate("保存"),
            CloseButtonText = UiText.Language == UiLanguages.English ? UiText.Translate("关闭对话框") : "关闭",
            SecondaryButtonText = remove is null ? "" : UiText.Translate("取消订阅"),
            DefaultButton = ContentDialogButton.None
        };
        dialog.Resources["ContentDialogMaxWidth"] = 740d;
        dialog.SecondaryButtonStyle = (Style)Application.Current.Resources["EgDialogDangerButtonStyle"];
        var close = new Button { Content = new FontIcon { Glyph = "\uE8BB" }, Style = (Style)Application.Current.Resources["EgPanelCloseButtonStyle"] };
        AutomationProperties.SetAutomationId(close, "DismissSubscriptionEditor"); AutomationProperties.SetName(close, UiText.Translate("关闭编辑订阅"));
        close.Click += (_, _) => { if (!editor.ViewModel.Working) dialog.Hide(); };
        Grid.SetColumn(close, 2); title.Children.Add(close);
        editor._dialog = dialog; editor._remove = remove;
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            args.Cancel = true;
            if (editor.ViewModel.Working) return;
            var deferral = args.GetDeferral();
            try
            {
                var draft = editor.Read();
                editor.ViewModel.Working = true;
                if (save is not null) await save(draft);
                editor._saved = true;
                args.Cancel = false;
            }
            catch (OperationCanceledException) { }
            catch (Exception error) { editor.ViewModel.ReportSave(error); }
            finally { editor.ViewModel.Working = false; deferral.Complete(); }
        };
        dialog.SecondaryButtonClick += (_, args) =>
        {
            args.Cancel = true;
            if (editor.ViewModel.Working) return;
            editor.RemoveConfirmation.Visibility = Visibility.Visible;
            // 等确认行排好后，让键盘默认落在保留键上。收起或关闭后不再抢焦点。
            editor.DispatcherQueue.TryEnqueue(() =>
            {
                if (editor.RemoveConfirmation.Visibility == Visibility.Visible && editor.KeepSubscription.IsLoaded && editor.KeepSubscription.IsEnabled)
                    editor.KeepSubscription.Focus(FocusState.Programmatic);
            });
        };
        dialog.Closing += (_, args) => { if (editor.ViewModel.Working) args.Cancel = true; };
        editor.ViewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(editor.ViewModel.Working)) return;
            dialog.IsPrimaryButtonEnabled = dialog.IsSecondaryButtonEnabled = !editor.ViewModel.Working;
            close.IsEnabled = !editor.ViewModel.Working;
        };
        var root = owner.XamlRoot;
        void Resize()
        {
            editor.Width = Math.Max(220, Math.Min(660, root.Size.Width - 100));
            title.Width = editor.Width;
            editor.EditorScroll.MaxHeight = Math.Max(120, Math.Min(680, root.Size.Height - 218));
        }
        void OnRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => Resize();
        root.Changed += OnRootChanged;
        try
        {
            Resize();
            _ = editor.ViewModel.ReloadAsync();
            editor.Loaded += (_, _) => editor.SavePathInput.Text = editor.ViewModel.SavePath;
            await MoviePilotDialog.ShowAsync(dialog, service);
            return editor._saved ? editor.Read() : null;
        }
        finally { root.Changed -= OnRootChanged; editor.ViewModel.Cancel(); }
    }

    private void OnTabChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (BasicFields is null || AdvancedFields is null) return;
        CollapseChoicePanels();
        var advanced = sender.SelectedItem == AdvancedTab;
        // 只有原先收着的那一组才算换了页签：初始化那一次选中「基础」、选回当前页签都不播。
        var shown = advanced ? AdvancedFields : BasicFields;
        var switched = shown.Visibility != Visibility.Visible;
        BasicFields.Visibility = advanced ? Visibility.Collapsed : Visibility.Visible;
        AdvancedFields.Visibility = advanced ? Visibility.Visible : Visibility.Collapsed;
        // 回顶跟着动画开关走：关了动画就直接跳，不滚过去（同 ShelfStrip 翻页）。
        EditorScroll.ChangeView(null, 0, null, disableAnimation: !HomeMotion.AnimationsEnabled);
        // 新露面的那一组字段从下方 6 DIP 淡入 150ms，与其它换标签同档（2026-12-01 动效审查）。
        if (switched) HomeMotion.Reveal(shown, 0, 150, 6);
    }
    private async void OnRetry(object sender, RoutedEventArgs args) => await ViewModel.ReloadAsync();
    private void OnClearFilters(object sender, RoutedEventArgs args) { foreach (var row in ViewModel.FilterGroups) row.Selected = false; }
    private void CollapseChoicePanels()
    {
        ViewModel.SitesExpanded = false;
        ViewModel.FilterGroupsExpanded = false;
    }
    private void SyncChoicePanel(bool expanded, RotateTransform rotation, FrameworkElement panel)
    {
        var sites = panel == SubscriptionSitesPanel;
        var motion = sites ? _siteChevron : _filterChevron;
        var from = rotation.Angle;
        motion.Stop();
        rotation.Angle = expanded ? 180 : 0;
        var to = rotation.Angle;
        if (from != to && IsLoaded && HomeMotion.AnimationsEnabled)
        {
            // 先写终值，反向只走余下的角度，点得再快也不会等一整段旋转。
            var board = new Storyboard();
            var duration = Math.Max(65, (int)(Math.Abs(to - from) / 180 * (expanded ? 160 : 125)));
            board.AddDouble(rotation, "Angle", from, to, duration);
            motion.Play(board);
        }

        var version = sites ? ++_siteChange : ++_filterChange;
        if (!expanded) return;
        // 等绑定更新后再把列表滚进视野。是否还展开只看当前步骤，不能等装饰箭头转完。
        DispatcherQueue.TryEnqueue(() =>
        {
            var current = sites ? version == _siteChange && ViewModel.SitesExpanded
                : version == _filterChange && ViewModel.FilterGroupsExpanded;
            if (current && panel.IsLoaded && panel.Visibility == Visibility.Visible)
                panel.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = HomeMotion.AnimationsEnabled });
        });
    }
    private void OnEditorPointerPressed(object sender, PointerRoutedEventArgs args)
    {
        var source = args.OriginalSource as DependencyObject;
        if (ViewModel.SitesExpanded && !IsInsideChoice(source, SubscriptionSitesInput, SubscriptionSitesPanel))
            ViewModel.SitesExpanded = false;
        if (ViewModel.FilterGroupsExpanded && !IsInsideChoice(source, FilterGroupsInput, FilterGroupsPanel))
            ViewModel.FilterGroupsExpanded = false;
    }
    private static bool IsInsideChoice(DependencyObject? source, FrameworkElement field, FrameworkElement panel) =>
        source is not null && (Within(source, field) || Within(source, panel));
    private static bool Within(DependencyObject source, DependencyObject root)
    {
        for (var node = source; node is not null; node = VisualTreeHelper.GetParent(node))
            if (ReferenceEquals(node, root)) return true;
        return false;
    }
    private void OnPathSelected(object sender, SelectionChangedEventArgs args)
    {
        if (_syncingPath) return;
        if (SavePathInput.SelectedItem is not MoviePilotSubscriptionChoice choice) return;
        ViewModel.SavePath = choice.Value;
        SavePathInput.Text = choice.Value;
    }
    private void SyncPathSelection()
    {
        if (SavePathInput is null || _syncingPath) return;
        _syncingPath = true;
        try
        {
            SavePathInput.SelectedItem = ViewModel.Paths.FirstOrDefault(path => path.Value == ViewModel.SavePath);
            SavePathInput.Text = ViewModel.SavePath;
        }
        finally { _syncingPath = false; }
    }
    private void OnKeepSubscription(object sender, RoutedEventArgs args)
    {
        if (_dialog is not null && DialogControls.TemplatePart(_dialog, "CommandSpace") is Grid footer
            && DialogControls.TemplatePart(footer, "SecondaryButton") is Button remove)
            remove.Focus(FocusState.Programmatic);
        RemoveConfirmation.Visibility = Visibility.Collapsed;
    }

    private async void OnConfirmRemove(object sender, RoutedEventArgs args)
    {
        if (_remove is null || ViewModel.Working) return;
        ViewModel.Working = true;
        var removed = false;
        try { await _remove(); removed = true; }
        catch (OperationCanceledException) { }
        catch (Exception error) { ViewModel.ReportSave(error); }
        finally { ViewModel.Working = false; }
        if (removed) _dialog?.Hide();
    }
    private void OnBodySizeChanged(object sender, SizeChangedEventArgs args)
    {
        _narrow = args.NewSize.Width < 560;
        LayoutFields();
    }
    private void LayoutFields()
    {
        if (UpgradeFields is null) return;
        Arrange(EpisodeFields, ViewModel.IsSeries ? [KeywordField, TotalField, StartField] : [KeywordField]);
        Arrange(QualityFields, [QualityField, ResolutionField, EffectField]);
        Arrange(IntervalFields, ViewModel.IntervalMode == 1 ? [IntervalModeField, IntervalHoursField] : [IntervalModeField]);
        Arrange(DestinationFields, [DownloaderField, SavePathField]);
        Arrange(UpgradeFields, ViewModel.IsSeries && ViewModel.BestVersion ? [UpgradeField, FullUpgradeField, ImdbField] : [UpgradeField, ImdbField]);
        Arrange(MatchFields, [IncludeField, ExcludeField]);
        Arrange(GroupFields, ViewModel.GroupVisibility == Visibility.Visible ? [GroupField, SeasonField] : [SeasonField]);
    }
    private void Arrange(Grid grid, FrameworkElement[] fields)
    {
        var columns = _narrow ? 1 : fields.Length;
        grid.ColumnDefinitions.Clear(); grid.RowDefinitions.Clear();
        for (var i = 0; i < columns; i++) grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        for (var i = 0; i < (_narrow ? fields.Length : 1); i++) grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
        for (var i = 0; i < fields.Length; i++) { Grid.SetRow(fields[i], _narrow ? i : 0); Grid.SetColumn(fields[i], _narrow ? 0 : i); Grid.SetColumnSpan(fields[i], 1); }
    }
}
