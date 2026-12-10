using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Momoka.Shell.Views;

/// <summary>
/// The letter jump bar on a library grid's right edge, in the form the web client's alphaPicker takes
/// on the desktop: a vertical strip of one-character buttons that scrolls the grid to the first item
/// whose name starts there.
/// <para>
/// The bar is dumb: it raises <see cref="JumpRequested"/> and draws whatever
/// <see cref="SetCurrent"/> tells it. The count-to-index arithmetic, the query and the scrolling live
/// where the grid lives — this control knows nothing about items or scroll offsets.
/// </para>
/// <para>
/// **写哪几个字由外面给**（<see cref="SetLetters"/>）。网页端 <c>alphapicker.js</c> 画的就是
/// <c>options.prefixes</c> —— 服务器 <c>/Items/Prefixes</c> 的答复 —— 中文库是 阿、奥、八…，不是 A–Z。
/// </para>
/// <para>
/// 条目放不下时**不缩字、不截断**：网页端给竖排那一行加了 <c>scrollY hiddenScrollY</c>，整列自己滚、
/// 滚动条藏起来。这里就是同一件事（见 XAML 的 Scroller）—— 上一版按条目数压字号，六十多个首字被压成
/// 13px 一行，用户一眼看出「可选项比网页端多那么多」。
/// </para>
/// </summary>
public sealed partial class AlphaBar : UserControl
{
    /// <summary>一列至少要能露出三行才值得画；再矮就整条收起，和上一版「太矮就收」是同一条规则。</summary>
    private const double MinStripHeight = 3 * 18;

    /// <summary># then A–Z: what the bar writes when nobody supplied a prefix list.</summary>
    private static readonly string[] DefaultAlphabet = ["#", "A", "B", "C", "D", "E", "F", "G", "H", "I", "J", "K", "L", "M", "N", "O", "P", "Q", "R", "S", "T", "U", "V", "W", "X", "Y", "Z"];

    private readonly Dictionary<string, Button> _buttons = new(StringComparer.Ordinal);

    private readonly StackPanel _panel = new()
    {
        Spacing = 0,
        TabFocusNavigation = KeyboardNavigationMode.Once,
        XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled
    };

    private IReadOnlyList<string> _letters = DefaultAlphabet;
    private string? _currentLetter;

    public AlphaBar()
    {
        InitializeComponent();

        // Built here rather than in markup: the list is a loop, and the loop is also where the click
        // wiring and the button map live — keeping the three together is the whole point of not
        // writing the alphabet out in XAML. StackPanel directly rather than another ItemsRepeater:
        // the collection is replaced whole when it changes.
        Letters.Content = _panel;
        Build();
    }

    /// <summary>A letter was clicked. The letter itself is the argument — the bar holds nothing else.</summary>
    public event EventHandler<string>? JumpRequested;

    /// <summary>
    /// Replaces the strip with <paramref name="letters"/>, in the order given. Null or empty restores
    /// the #、A…Z list.
    /// <para>
    /// Order matters: it is the grid's sort order, so the n-th button is the n-th group's first item.
    /// The caller decides what those characters are (see <c>LibraryViewModel.AlphaLetters</c>).
    /// </para>
    /// </summary>
    public void SetLetters(IReadOnlyList<string>? letters)
    {
        var next = letters is { Count: > 0 } ? letters : DefaultAlphabet;
        if (next.Count == _letters.Count && next.SequenceEqual(_letters, StringComparer.Ordinal)) return;

        _letters = [.. next];
        Build();
    }

    private void Build()
    {
        _panel.Children.Clear();
        _buttons.Clear();

        foreach (var letter in _letters)
        {
            // A prefix list could in principle repeat a character; two buttons for one group is a bug,
            // so the second is dropped rather than silently replacing the first in the map.
            if (_buttons.ContainsKey(letter)) continue;
            var button = new Button
            {
                Content = letter,
                Style = (Style)Resources["EgAlphaButtonStyle"],
                IsTabStop = false,
                UseSystemFocusVisuals = true
            };
            button.Click += (_, _) => JumpRequested?.Invoke(this, letter);
            button.GotFocus += (_, _) => ActivateTabStop(button);
            button.KeyDown += OnLetterKeyDown;
            _buttons[letter] = button;
            _panel.Children.Add(button);
        }

        if (_letters.Count > 0 && _buttons.TryGetValue(_letters[0], out var first)) first.IsTabStop = true;
        if (_currentLetter is { } current && !_buttons.ContainsKey(current)) _currentLetter = null;

        ApplyButtonStyles();
        UpdateState();
    }

    /// <summary>
    /// Lights one letter up, or none. Given the letter rather than asked to work it out: which letter
    /// the grid is on depends on the sort order and the rows, which are the grid's facts.
    /// </summary>
    public void SetCurrent(string? letter)
    {
        _currentLetter = letter;
        ApplyButtonStyles();
        if (!HasFocusedButton() && letter is not null && _buttons.TryGetValue(letter, out var current))
            ActivateTabStop(current);
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => UpdateState();

    /// <summary>太矮就整条收起；高度够了就交给里面那一列自己滚（网页端也不缩字、不截断）。</summary>
    private void UpdateState()
    {
        if (_buttons.Count == 0) return;

        var chrome = Rail.Margin.Top + Rail.Margin.Bottom + Rail.Padding.Top + Rail.Padding.Bottom;
        var state = ActualHeight > 0 && ActualHeight - chrome < MinStripHeight ? "Hidden" : "Full";
        VisualStateManager.GoToState(this, state, false);
    }

    private void ApplyButtonStyles()
    {
        var plain = (Style)Resources["EgAlphaButtonStyle"];
        var current = (Style)Resources["EgAlphaCurrentStyle"];

        foreach (var (value, button) in _buttons)
            button.Style = value == _currentLetter ? current : plain;
    }

    /// <summary>
    /// The picker is a one-dimensional control, so arrow keys stay inside it. Home/End mirror the
    /// standard list navigation keys and Enter/Space remain the Button's own invocation path.
    /// </summary>
    private void OnLetterKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (sender is not Button { Content: string letter }) return;

        var index = _letters.ToList().IndexOf(letter);
        if (index < 0) return;
        var next = e.Key switch
        {
            VirtualKey.Up or VirtualKey.Left => index - 1,
            VirtualKey.Down or VirtualKey.Right => index + 1,
            VirtualKey.Home => 0,
            VirtualKey.End => _letters.Count - 1,
            _ => index
        };

        next = Math.Clamp(next, 0, _letters.Count - 1);
        if (next == index) return;

        if (!_buttons.TryGetValue(_letters[next], out var target)) return;
        ActivateTabStop(target);
        e.Handled = target.Focus(FocusState.Keyboard);
    }

    private bool HasFocusedButton()
    {
        foreach (var button in _buttons.Values)
            if (button.FocusState != FocusState.Unfocused) return true;
        return false;
    }

    private void ActivateTabStop(Button target)
    {
        target.IsTabStop = true;
        foreach (var button in _buttons.Values)
            if (!ReferenceEquals(button, target)) button.IsTabStop = false;
    }

    /// <summary>
    /// 自检：which letters the bar holds, and which one is lit — the two facts about it a report can read
    /// without a window.
    /// </summary>
    internal IReadOnlyList<string> LettersHeld => [.. _buttons.Keys];

    internal string? CurrentLetter => _currentLetter;

    /// <summary>
    /// 这一条此刻真的画出来了没有。库页把它当成浮在右缘的覆盖层，所以「页面要它显示」与「它自己
    /// 因为窗口太矮收起来了」是两件事：前者看 <see cref="UIElement.Visibility"/>，后者是这里。
    /// </summary>
    internal bool Drawn => Root.Visibility == Visibility.Visible && Rail.Visibility == Visibility.Visible;

    /// <summary>
    /// 栏杆在给定祖先坐标系里的左右沿。**不能拿这个控件的原点顶替**：它自己撑满整条行，原点在结果区
    /// 左端，真正画出来的那条栏杆右对齐在里面（库页比的是封面与栏杆，不是这个透明外壳）。
    /// </summary>
    internal (double Left, double Right) RailBounds(FrameworkElement ancestor)
    {
        if (!Drawn || ancestor is null) return (0, 0);
        var point = Rail.TransformToVisual(ancestor).TransformPoint(new Windows.Foundation.Point(0, 0));
        return (point.X, point.X + Rail.ActualWidth);
    }
}
