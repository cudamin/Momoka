using Momoka.Playback;
using Momoka.Shell.Interop;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

/// <summary>与 owner 同生命周期的浏览键盘适配器；事件只由 owner 持有，不订阅进程级对象。</summary>
internal sealed class BrowseShortcutInput
{
    private readonly FrameworkElement _owner;
    private readonly Func<IReadOnlyDictionary<string, string>?> _bindings;
    private readonly Func<object?> _context;
    private readonly Func<bool> _canHandle;
    private readonly Navigation _navigation;
    private readonly BrowseShortcutSession _session = new();

    internal sealed record Navigation(Action Search, Action Settings, Func<Action?> Home, Func<Action?> Music);

    internal BrowseShortcutInput(FrameworkElement owner, Func<IReadOnlyDictionary<string, string>?> bindings,
        Func<object?> context, Func<bool> canHandle, Navigation navigation)
    {
        _owner = owner;
        _bindings = bindings;
        _context = context;
        _canHandle = canHandle;
        _navigation = navigation;
        owner.PreviewKeyDown += OnKeyDown;
        owner.PreviewKeyUp += OnKeyUp;
        owner.LostFocus += OnLostFocus;
        owner.Unloaded += OnLostFocus;
    }

    private bool Available => _owner.IsLoaded && _canHandle() && !PanelDismissal.HasChildPopup(_owner.XamlRoot)
        && (_context() is not LibraryPage library || !library.BrowsingInputBlocked);

    private string? Lookup(KeyStroke stroke)
    {
        if (_bindings() is not { } bindings || ShortcutCatalog.LookupBrowsing(bindings, stroke) is not { } action)
            return null;
        // 先核对当前页面，避免吃掉另一个页面原生控件的按键。松开修饰键时也会重新核对。
        return Command(action) is null ? null : action;
    }

    private void OnLostFocus(object sender, RoutedEventArgs args) => _session.Cancel();

    private bool ControlOwnsKey(KeyStroke stroke)
    {
        if (stroke.Key == "Tab" || stroke == new KeyStroke("Escape", false, false, false) && _context() is MusicPlayerPage) return true;
        for (var node = _owner.XamlRoot is { } root ? FocusManager.GetFocusedElement(root) as DependencyObject : null;
            node is not null; node = VisualTreeHelper.GetParent(node))
        {
            // 浏览页的编辑、输入法及录制框先处理自己的按键，不能因改绑截走输入。
            if (node is TextBox or PasswordBox or RichEditBox or AutoSuggestBox or NumberBox
                or ShortcutCaptureBox or WebView2 || node is ComboBox { IsEditable: true }) return true;
            if (stroke.Ctrl || stroke.Alt || stroke.Shift) continue;
            if (node is ButtonBase or NavigationViewItem or SelectorItem or ItemContainer
                or ListViewBase or ItemsView or NavigationView or ComboBox
                && stroke.Key is "Space" or "Enter") return true;
            if (node is Slider or ComboBox or ListViewBase or ItemsView or NavigationView
                && stroke.Key is "Left" or "Right" or "Up" or "Down" or "Home" or "End" or "PageUp" or "PageDown") return true;
        }
        return false;
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Handled || !Available || KeyStrokeInterop.Token(args.Key, args.KeyStatus.IsExtendedKey) is not { } token)
        {
            _session.Cancel();
            return;
        }
        var stroke = ShortcutKeyCatalog.Stroke(token, Native.CtrlHeld, Native.AltHeld, Native.ShiftHeld);
        var action = _session.Press((int)args.Key, args.KeyStatus.IsExtendedKey, stroke, Lookup(stroke),
            args.KeyStatus.WasKeyDown, !ControlOwnsKey(stroke), _context(), out var handled);
        args.Handled = handled;
        if (action is not null) Command(action)?.Invoke();
    }

    private void OnKeyUp(object sender, KeyRoutedEventArgs args)
    {
        var available = !args.Handled && Available && _session.PendingStroke is { } stroke && !ControlOwnsKey(stroke);
        if (_session.Release((int)args.Key, args.KeyStatus.IsExtendedKey, available, _context(), Lookup) is not { } action) return;
        args.Handled = true;
        Command(action)?.Invoke();
    }

    // 速查列表和实际按键每次都读取当前页面及导航状态，音乐页不会把操作传给底下的页面。
    private Action? Command(string action) => action switch
    {
        "browse-shortcuts" => OpenGuide,
        _ when _context() is MusicPlayerPage => null,
        ShortcutCatalog.BrowseSearch => _navigation.Search,
        ShortcutCatalog.BrowseSettings => _navigation.Settings,
        "browse-home" => _navigation.Home(),
        "browse-music" => _navigation.Music(),
        _ => PageCommand(_context(), action)
    };

    private void OpenGuide() => _ = ShortcutGuidePanel.ShowAsync(_owner, () => _bindings() is { } bindings
        ? ShortcutGuideRows.Browsing(bindings, id => Command(id) is not null, _context() is MusicPlayerPage)
        : []);

    private static Action? PageCommand(object? page, string action) => (page, action) switch
    {
        (DetailPage detail, "browse-play") when detail.ViewModel.PlayCommand.CanExecute(null)
            => () => detail.ViewModel.PlayCommand.Execute(null),
        (LibraryPage { CanUseFilter: true } library, "browse-filter") => library.InvokeFilter,
        (Page { IsLoaded: true } current, "browse-refresh") => RefreshCommand(current),
        _ => null
    };

    // 只重读当前页面。日历还会重试海报，订阅库的不同标签各自持有读取状态。
    private static Action? RefreshCommand(Page page)
    {
        switch (page)
        {
            case MoviePilotCalendarPage { ViewModel.Busy: false } calendar:
                return calendar.RefreshMonth;
            case MoviePilotSubscriptionsPage subscriptions:
                return subscriptions.RefreshShortcut;
            case MoviePilotSubscriptionPage
            {
                ViewModel: { Busy: false, Working: false },
                MediaViewModel: { Busy: false, Submitting: false }
            } subscription:
                return () => _ = subscription.RefreshSubscriptionStateAsync();
        }
        PageViewModel? model = page switch
        {
            HomePage home => home.ViewModel,
            LibraryPage { CanReloadLibrary: true } library => library.ViewModel,
            DetailPage detail => detail.ViewModel,
            PersonPage person => person.ViewModel,
            MusicLibraryPage music => music.ViewModel,
            _ => null
        };
        return model is { Busy: false } ? () => _ = model.ReloadAsync() : null;
    }
}
