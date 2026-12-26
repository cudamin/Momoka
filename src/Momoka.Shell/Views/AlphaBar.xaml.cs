using CommunityToolkit.WinUI;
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
/// **上限 27 格、放不下就裁、不缩不滚**，三条都对着本机 4.10.1.0 的源码：
/// <c>setPrefixes</c> 第一句把超过 27 的前缀截掉（<c>27 &lt; prefixes.length &amp;&amp; (prefixes.length = 27)</c>），
/// 竖排那一行的 <c>hiddenScrollY</c> 把纵向滚动关掉（用户 2026-12-11 实测「网页端滚不了」）。
/// 上一版本先是按条目数压字号、后又套可滚的 ScrollViewer，两次都是自己发明的规则。
/// </para>
/// <para>
/// **亮哪一格也由外面给，滚动不参与**（2026-12-11 用户令「默认不选中、往下滑别自己切」）。
/// Jellyfin 的 <c>updateControls</c> 只读查询里的 <c>NameStartsWith</c>，Emby 的滚动跟随不学：
/// 这里只有 <see cref="SetCurrent"/> 一句话说了算，没人调它就一格都不亮。
/// </para>
/// </summary>
public sealed partial class AlphaBar : UserControl
{
    /// <summary>
    /// 这一列最多几格。不是我们挑的数：<c>alphapicker.js</c> 的 <c>setPrefixes</c> 就是这么截的，
    /// 本机电影库 46 个首字到网页端只剩前 27 个 —— 用户看到的「可选项比网页端多那么多」正是差这一截。
    /// </summary>
    private const int MaxRows = 27;

    /// <summary>一格的固定高度，与 XAML 里按钮的 <c>Height</c> 一致（网页端 1.4em 落在 ~18）。</summary>
    private const double RowHeight = 18;

    /// <summary>一列至少要能露出三行才值得画；再矮就整条收起，和上一版「太矮就收」是同一条规则。</summary>
    private const double MinStripHeight = 3 * RowHeight;

    /// <summary># then A–Z: what the bar writes when nobody supplied a prefix list.</summary>
    private static readonly string[] DefaultAlphabet = ["#", "A", "B", "C", "D", "E", "F", "G", "H", "I", "J", "K", "L", "M", "N", "O", "P", "Q", "R", "S", "T", "U", "V", "W", "X", "Y", "Z"];

    private readonly Dictionary<string, Button> _buttons = new(StringComparer.Ordinal);

    /// <summary>服务器给的那一列，已经截到 <see cref="MaxRows"/>。</summary>
    private IReadOnlyList<string> _letters = DefaultAlphabet;

    /// <summary>这一列此刻真画出来的那几格：高度不够时是 <see cref="_letters"/> 的前缀。</summary>
    private IReadOnlyList<string> _shown = [];

    private string? _currentLetter;
    private FrameworkElement? _pulsing;

    public AlphaBar()
    {
        InitializeComponent();

        // 按钮在代码里建（见 Build）：字表是一列循环，点击接线与按钮表也在那里 —— 三件事放在一起，
        // 才不用把字母表在 XAML 里再写一遍。XAML 里那个 StackPanel 只管居中与承载。
        Build();
    }

    /// <summary>A letter was clicked. The letter itself is the argument — the bar holds nothing else.</summary>
    public event EventHandler<string>? JumpRequested;

    /// <summary>
    /// Replaces the strip with <paramref name="letters"/>, in the order given. Null or empty restores
    /// the #、A…Z list. More than 27 entries are cut to the first 27 — that is the web client's own
    /// ceiling (see <see cref="MaxRows"/>), not a display choice.
    /// <para>
    /// Order matters: it is the grid's sort order, so the n-th button is the n-th group's first item.
    /// The caller decides what those characters are (see <c>LibraryViewModel.AlphaLetters</c>).
    /// </para>
    /// </summary>
    public void SetLetters(IReadOnlyList<string>? letters)
    {
        IReadOnlyList<string> next = letters is { Count: > 0 } ? letters : DefaultAlphabet;
        if (next.Count > MaxRows) next = [.. next.Take(MaxRows)];
        // 同一个首字只占一格，方向键和高度裁切也要按真实的按钮顺序走。
        var unique = next.Distinct(StringComparer.Ordinal).ToArray();
        if (unique.SequenceEqual(_letters, StringComparer.Ordinal)) return;

        _letters = unique;
        Build();
    }

    private void Build()
    {
        StopPulse();
        Letters.Children.Clear();
        _buttons.Clear();

        _shown = [];
        if (_currentLetter is { } current && !_letters.Contains(current)) _currentLetter = null;
        UpdateState();
    }

    private void AppendButton(string letter)
    {
        var button = new Button
        {
            Content = letter,
            Style = (Style)Resources[letter == _currentLetter ? "EgAlphaCurrentStyle" : "EgAlphaButtonStyle"],
            IsTabStop = false,
            UseSystemFocusVisuals = true
        };
        button.Click += (_, _) => JumpRequested?.Invoke(this, letter);
        button.GotFocus += (_, _) => ActivateTabStop(button);
        button.KeyDown += OnLetterKeyDown;
        _buttons[letter] = button;
        Letters.Children.Add(button);
    }

    /// <summary>
    /// 这一列放得下几格：从控件高度里减掉栏杆自己的外边距与内边距，按固定行高整除。
    /// 放不下的那几格不画 —— 网页端 <c>hiddenScrollY</c> 下也是被裁掉，不是缩小或滚走。
    /// </summary>
    private int Capacity()
    {
        if (ActualHeight <= 0) return 0;

        var chrome = Rail.Margin.Top + Rail.Margin.Bottom + Rail.Padding.Top + Rail.Padding.Bottom;
        return Math.Max(0, (int)Math.Floor((ActualHeight - chrome) / RowHeight));
    }

    /// <summary>
    /// 点亮一格，或者一格都不亮（<c>null</c>）。**这一句就是唯一的来源**：库页给的是「当前筛的是哪个
    /// 首字」，不是「滚到哪儿了」—— 滚动跟随已按用户令撤掉（2026-12-11「往下滑别自己切」）。
    /// </summary>
    public void SetCurrent(string? letter)
    {
        var changed = _currentLetter != letter;
        if (changed)
        {
            StopPulse();
            if (_currentLetter is { } previous && _buttons.TryGetValue(previous, out var old))
                old.Style = (Style)Resources["EgAlphaButtonStyle"];
            _currentLetter = letter;
        }
        if (letter is null || !_buttons.TryGetValue(letter, out var current)) return;
        if (!HasFocusedButton() && !current.IsTabStop) ActivateTabStop(current);
        if (!changed) return;

        current.Style = (Style)Resources["EgAlphaCurrentStyle"];
        // 只在当前文字上确认，不改命中区，也不覆盖 Button 模板给内容层设置的变换。
        if (Drawn && Visibility == Visibility.Visible && HomeMotion.AnimationsEnabled
            && current.FindDescendant<TextBlock>() is { } label && GlyphPulse.Play(label))
            _pulsing = label;
    }

    private void StopPulse()
    {
        if (_pulsing is null) return;
        GlyphPulse.Stop(_pulsing);
        _pulsing = null;
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => UpdateState();

    /// <summary>
    /// 太矮就整条收起。容量变化只增删尾部，保留可见按钮、焦点和当前首字。
    /// </summary>
    private void UpdateState()
    {
        if (_letters.Count == 0) return;

        var chrome = Rail.Margin.Top + Rail.Margin.Bottom + Rail.Padding.Top + Rail.Padding.Bottom;
        var fits = ActualHeight > 0 && ActualHeight - chrome >= MinStripHeight;
        VisualStateManager.GoToState(this, fits ? "Full" : "Hidden", false);
        if (!fits)
        {
            StopPulse();
            return;
        }

        var capacity = Math.Min(Capacity(), _letters.Count);
        var previous = _shown.Count;
        if (capacity == previous) return;
        if (capacity < previous)
        {
            var last = _buttons[_shown[capacity - 1]];
            for (var i = previous - 1; i >= capacity; i--)
            {
                var removed = _buttons[_shown[i]];
                if (_shown[i] == _currentLetter) StopPulse();
                // 移除前把焦点交给末格。用户已经离开这一栏时只迁移 Tab 停靠点。
                var focus = removed.FocusState;
                if (removed.IsTabStop || focus != FocusState.Unfocused) last.IsTabStop = true;
                if (focus != FocusState.Unfocused) last.Focus(focus);
                _buttons.Remove(_shown[i]);
                Letters.Children.RemoveAt(i);
            }
        }
        _shown = [.. _letters.Take(capacity)];
        for (var i = previous; i < capacity; i++) AppendButton(_shown[i]);
        if (previous == 0 && _shown.Count > 0) _buttons[_shown[0]].IsTabStop = true;
    }

    /// <summary>
    /// The picker is a one-dimensional control, so arrow keys stay inside it. Home/End mirror the
    /// standard list navigation keys and Enter/Space remain the Button's own invocation path.
    /// </summary>
    private void OnLetterKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (sender is not Button { Content: string letter }) return;

        var index = _shown.ToList().IndexOf(letter);
        if (index < 0) return;
        var next = e.Key switch
        {
            VirtualKey.Up or VirtualKey.Left => index - 1,
            VirtualKey.Down or VirtualKey.Right => index + 1,
            VirtualKey.Home => 0,
            VirtualKey.End => _shown.Count - 1,
            _ => index
        };

        next = Math.Clamp(next, 0, _shown.Count - 1);
        if (next == index) return;

        if (!_buttons.TryGetValue(_shown[next], out var target)) return;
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
    internal IReadOnlyList<string> LettersHeld => _shown;

    internal string? CurrentLetter => _currentLetter;

    /// <summary>
    /// 这一条此刻真的画出来了没有。库页把它当成浮在右缘的覆盖层，所以「页面要它显示」与「它自己
    /// 因为窗口太矮收起来了」是两件事：前者看 <see cref="UIElement.Visibility"/>，后者是这里。
    /// </summary>
    internal bool Drawn => Root.Visibility == Visibility.Visible && Rail.Visibility == Visibility.Visible;

    internal double RailRightInset => Rail.Margin.Right;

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
