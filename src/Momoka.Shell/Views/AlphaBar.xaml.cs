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
/// **写哪几个字由外面给**（<see cref="SetLetters"/>）。网页端那一列不是 #、A…Z，而是库里真的有的
/// 首字 —— 中文库就是 阿、奥、八…，所以这一列在 Emby 上跟服务器走，其余服务器仍用默认字母表。
/// </para>
/// </summary>
public sealed partial class AlphaBar : UserControl
{
    /// <summary>Row height floor: below this the glyphs stop being readable and the strip is hidden.</summary>
    private const double MinRow = 9;

    /// <summary>Row height ceiling — the web client's own density, ~20px at 100%.</summary>
    private const double MaxRow = 20;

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
        // the collection rarely changes, and when it does it is replaced whole.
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

        if (_buttons.Count > 0) _buttons[_letters[0]].IsTabStop = true;
        if (_currentLetter is { } current && !_buttons.ContainsKey(current)) _currentLetter = null;

        ApplyButtonStyles();
        Resize();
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

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => Resize();

    /// <summary>
    /// Fits the strip to the height it was given: the row height is what is left after the rail's own
    /// padding and margins, capped at the web client's density. A library with forty-odd prefixes gets
    /// smaller rows rather than a strip taller than the window; below <see cref="MinRow"/> it hides,
    /// which is the same rule as before for short windows.
    /// </summary>
    private void Resize()
    {
        if (_buttons.Count == 0 || ActualHeight <= 0) return;

        var chrome = Rail.Margin.Top + Rail.Margin.Bottom + Rail.Padding.Top + Rail.Padding.Bottom;
        var row = Math.Floor((ActualHeight - chrome) / _buttons.Count);
        if (row < MinRow)
        {
            VisualStateManager.GoToState(this, "Hidden", false);
            return;
        }

        VisualStateManager.GoToState(this, "Full", false);
        row = Math.Min(row, MaxRow);
        var font = Math.Clamp(Math.Round(row * 0.62, 1), 9, 13);
        foreach (var button in _buttons.Values)
        {
            button.Height = row;
            button.FontSize = font;
        }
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
    /// 这一条此刻真的画出来了没有。库页把它放进结果区右侧那条 Auto 列（实际是浮在右缘、靠让位留空），
    /// 所以「页面要它显示」与「它自己因为窗口太矮收起来了」是两件事：前者看
    /// <see cref="UIElement.Visibility"/>，后者是这里。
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
