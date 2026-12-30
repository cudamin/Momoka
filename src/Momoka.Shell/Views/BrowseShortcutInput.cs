using Momoka.Playback;
using Momoka.Shell.Interop;

namespace Momoka.Shell.Views;

/// <summary>与 owner 同生命周期的浏览键盘适配器；事件只由 owner 持有，不订阅进程级对象。</summary>
internal sealed class BrowseShortcutInput
{
    private readonly FrameworkElement _owner;
    private readonly Func<IReadOnlyDictionary<string, string>?> _bindings;
    private readonly Func<object?> _context;
    private readonly Func<bool> _canHandle;
    private readonly Action _search;
    private readonly Action _settings;
    private readonly BrowseShortcutSession _session = new();

    internal BrowseShortcutInput(FrameworkElement owner, Func<IReadOnlyDictionary<string, string>?> bindings,
        Func<object?> context, Func<bool> canHandle, Action search, Action settings)
    {
        _owner = owner;
        _bindings = bindings;
        _context = context;
        _canHandle = canHandle;
        _search = search;
        _settings = settings;
        owner.PreviewKeyDown += OnKeyDown;
        owner.PreviewKeyUp += OnKeyUp;
        owner.LostFocus += OnLostFocus;
        owner.Unloaded += OnLostFocus;
    }

    private bool Available => _owner.IsLoaded && _canHandle() && !PanelDismissal.HasChildPopup(_owner.XamlRoot)
        && (_context() is not LibraryPage library || !library.BrowsingInputBlocked);

    private string? Lookup(KeyStroke stroke) => _bindings() is { } bindings
        ? ShortcutCatalog.LookupBrowsing(bindings, stroke) : null;

    private void OnLostFocus(object sender, RoutedEventArgs args) => _session.Cancel();

    private bool ControlOwnsKey(KeyStroke stroke)
    {
        if (stroke.Key == "Tab") return true;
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
        if (action is not null) Execute(action);
    }

    private void OnKeyUp(object sender, KeyRoutedEventArgs args)
    {
        var available = !args.Handled && Available && _session.PendingStroke is { } stroke && !ControlOwnsKey(stroke);
        if (_session.Release((int)args.Key, args.KeyStatus.IsExtendedKey, available, _context(), Lookup) is not { } action) return;
        args.Handled = true;
        Execute(action);
    }

    private void Execute(string action)
    {
        if (action == ShortcutCatalog.BrowseSearch) _search();
        else if (action == ShortcutCatalog.BrowseSettings) _settings();
    }
}
