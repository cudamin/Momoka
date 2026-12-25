using Momoka.Infrastructure;
using Momoka.Shell.Localization;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

/// <summary>
/// The HTML 颜色选择器, in the shape of the page it was modelled on (rapidtables'): a saturation×value
/// square over the current hue, a hue bar, the six numbers R/G/B/H/S/V, and the six-digit code. What
/// makes it this app's rather than a copy is the empty string: 「不设置」 is a value the three 字幕颜色
/// rows carry (it means mpv's own default stands), so a button for it is part of the control.
/// <para>
/// <see cref="Color"/> is a plain string dependency property so a settings row can two-way-bind it with
/// x:Bind and no glue code. Everything the pointer does updates only what is on screen; <see cref="Color"/>
/// is written on a commit — pointer release, a number box settling, six hex digits typed — because across
/// the two-way binding a write is a settings save, and a drag across the square must not be forty of them.
/// </para>
/// </summary>
public sealed partial class HtmlColorPicker : UserControl
{
    private readonly HtmlColorSelection _selection = new();
    private int _h => _selection.Hue;
    private int _s => _selection.Saturation;
    private int _v => _selection.Value;

    /// <summary>
    /// True while this control is putting a value on the screen or through <see cref="Color"/>, so its
    /// own echoes are not read as edits. One flag, not one per control: the refresh paths run together.
    /// </summary>
    private bool _quiet;
    private string? _pendingHex;

    /// <summary>
    /// Whether each drag surface currently holds the pointer. WinUI's <c>UIElement</c> has no
    /// 「is captured」 to ask, so the two drags keep their own answer — set on press, cleared on release
    /// and on the one press that never got its release (a pointer lifted outside the window).
    /// </summary>
    private bool _squareDragging;
    private bool _hueDragging;
    private SettingColorRow? _appearanceRow;
    private Flyout? _appearanceFlyout;
    private bool _appearanceHexValid = true;

    internal void ConfigureAppearance(SettingColorRow row, Flyout flyout)
    {
        _appearanceRow = row;
        _appearanceFlyout = flyout;
        AppearanceEffective.DataContext = row;
        AppearanceConfirm.Visibility = Visibility.Visible;
        AppearancePresets.Visibility = Visibility.Visible;
        ClearButton.Visibility = Visibility.Collapsed;
        if (AppearancePresets.Children.Count > 0) return;
        for (var index = 0; index < 6; index++) AppearancePresets.ColumnDefinitions.Add(new ColumnDefinition());
        for (var index = 0; index < 2; index++) AppearancePresets.RowDefinitions.Add(new RowDefinition());
        var colors = new[] { ("中性灰", "#808080"), ("浅灰", "#C0C0C0"), ("深灰", "#404040"), ("白色", "#FFFFFF"),
            ("黑色", "#000000"), ("灰蓝", "#78909C"), ("雾绿", "#91B7A4"), ("米灰", "#B8B2A7"),
            ("淡紫", "#A89DB8"), ("浅粉", "#C49BA7"), ("柔黄", "#C4B57C"), ("青灰", "#79A6AB") };
        for (var index = 0; index < colors.Length; index++)
        {
            var (name, hex) = colors[index];
            HtmlColor.TryParse(hex, out var rgb);
            var button = new Button
            {
                Background = new SolidColorBrush(ToColor(rgb)),
                Height = 28,
                MinWidth = 0,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(0),
                Tag = hex
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, UiText.Translate(name));
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(button, "AppearancePreset" + index);
            Grid.SetColumn(button, index % 6);
            Grid.SetRow(button, index / 6);
            button.Click += (_, _) => { _selection.SetHex(hex); Refresh(validEdit: true); Commit(); };
            AppearancePresets.Children.Add(button);
        }
    }

    internal void OnAppearanceOpened(object? sender, object args)
    {
        if (_appearanceRow is not { } row) return;
        row.BeginEdit();
        row.EditInvalidated += CloseStalePicker;
        _selection.SetHex(row.Color);
        _appearanceHexValid = true;
        Refresh(validEdit: true);
    }

    private void CloseStalePicker() => _appearanceFlyout?.Hide();

    internal void OnAppearanceClosed(object? sender, object args)
    {
        if (_appearanceRow is not { } row) return;
        row.EditInvalidated -= CloseStalePicker;
        row.CancelEdit();
    }

    internal void OnAppearanceOwnerUnloaded(object sender, RoutedEventArgs args) => OnAppearanceClosed(sender, args);
    private void OnAppearanceDefault(object sender, RoutedEventArgs args)
    {
        _appearanceRow?.PreviewDefault();
        _selection.SetHex(_appearanceRow?.DefaultColor);
        Refresh(validEdit: true);
    }
    private void OnAppearanceCancel(object sender, RoutedEventArgs args)
    {
        _appearanceRow?.CancelEdit();
        _appearanceFlyout?.Hide();
    }
    private void OnAppearanceComplete(object sender, RoutedEventArgs args)
    {
        if (!_appearanceHexValid) return;
        Commit();
        if (_appearanceRow?.CommitEdit() == true) _appearanceFlyout?.Hide();
    }

    public HtmlColorPicker()
    {
        InitializeComponent();

        SatValSquare.PointerPressed += OnSquarePressed;
        SatValSquare.PointerMoved += OnSquareMoved;
        SatValSquare.PointerReleased += OnSquareReleased;
        HueBar.PointerPressed += OnHuePressed;
        HueBar.PointerMoved += OnHueMoved;
        HueBar.PointerReleased += OnHueReleased;
        SatValSquare.PointerCaptureLost += (_, _) => CancelDrag();
        SatValSquare.PointerCanceled += (_, _) => CancelDrag();
        HueBar.PointerCaptureLost += (_, _) => CancelDrag();
        HueBar.PointerCanceled += (_, _) => CancelDrag();
        Unloaded += (_, _) => CancelDrag();

        RedBox.ValueChanged += OnRgbChanged;
        GreenBox.ValueChanged += OnRgbChanged;
        BlueBox.ValueChanged += OnRgbChanged;
        HueBox.ValueChanged += OnHsvChanged;
        SaturationBox.ValueChanged += OnHsvChanged;
        ValueBox.ValueChanged += OnHsvChanged;

        HexBox.TextChanging += OnHexTextChanging;
        HexBox.TextChanged += OnHexTextChanged;
        HexBox.LostFocus += OnHexLostFocus;

        ClearButton.Click += (_, _) => SetColor("");

        // The thumbs are placed by arithmetic on the two surfaces' size, and the first Refresh runs before
        // any of that size exists. Re-placing them when it arrives is what keeps the circle off the corner
        // on the first open.
        SatValSquare.SizeChanged += (_, _) => Refresh();
        HueBar.SizeChanged += (_, _) => Refresh();

        Refresh();
    }

    public static readonly DependencyProperty ColorProperty = DependencyProperty.Register(
        nameof(Color), typeof(string), typeof(HtmlColorPicker), new PropertyMetadata(string.Empty, OnColorPropertyChanged));

    /// <summary><c>#RRGGBB</c>, or the empty string for 「不设置」. Two-way-bound to a settings row.</summary>
    public string Color
    {
        get => (string)GetValue(ColorProperty);
        set => SetValue(ColorProperty, value);
    }

    private static void OnColorPropertyChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var picker = (HtmlColorPicker)sender;
        if (picker._quiet) return;

        // From outside — the row the picker is bound to. Nothing here commits back: only the user's own
        // gestures do, and they go through SetColor.
        picker._selection.SetHex(args.NewValue as string);

        picker.Refresh();
    }

    /// <summary>Commits one colour through the binding — the one door every user gesture ends at.</summary>
    private void SetColor(string value)
    {
        _quiet = true;
        try { Color = value; }
        finally { _quiet = false; }
    }

    private void OnSquarePressed(object sender, PointerRoutedEventArgs e)
    {
        if (!SatValSquare.CapturePointer(e.Pointer)) return;
        _squareDragging = true;
        DragSquare(e);
    }

    private void OnSquareMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_squareDragging) DragSquare(e);
    }

    private void OnSquareReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_squareDragging) return;

        _squareDragging = false;
        SatValSquare.ReleasePointerCapture(e.Pointer);
        DragSquare(e);
        Commit();
    }

    private void OnHuePressed(object sender, PointerRoutedEventArgs e)
    {
        if (!HueBar.CapturePointer(e.Pointer)) return;
        _hueDragging = true;
        DragHue(e);
    }

    private void OnHueMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_hueDragging) DragHue(e);
    }

    private void OnHueReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_hueDragging) return;

        _hueDragging = false;
        HueBar.ReleasePointerCapture(e.Pointer);
        DragHue(e);
        Commit();
    }

    private void CancelDrag()
    {
        if (!_squareDragging && !_hueDragging) return;
        _squareDragging = false;
        _hueDragging = false;
        _selection.SetHex(Color);
        Refresh();
    }

    /// <summary>Where in the square the pointer sits, as saturation across and value down.</summary>
    private void DragSquare(PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(SatValSquare).Position;
        _selection.SetHsv(_h, ToPercent(point.X, SatValSquare.ActualWidth),
            100 - ToPercent(point.Y, SatValSquare.ActualHeight));
        Refresh(validEdit: true);
        if (_appearanceRow is not null) Commit();
    }

    /// <summary>Where in the hue bar the pointer sits, as 0–360.</summary>
    private void DragHue(PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(HueBar).Position;
        _selection.SetHsv((int)Math.Round(360 * Math.Clamp(point.Y / Math.Max(1, HueBar.ActualHeight), 0, 1)), _s, _v);
        Refresh(validEdit: true);
        if (_appearanceRow is not null) Commit();
    }

    private static int ToPercent(double position, double extent) =>
        (int)Math.Round(100 * Math.Clamp(position / Math.Max(1, extent), 0, 1));

    private void OnRgbChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_quiet) return;

        // An emptied number box reports NaN rather than zero; casting that to a byte would throw. A
        // cleared channel simply means nothing new was said, so the current one stands until a number is.
        var (currentR, currentG, currentB) = HtmlColor.Rgb(_selection.Rgb);
        var r = Channel(RedBox.Value, currentR);
        var g = Channel(GreenBox.Value, currentG);
        var b = Channel(BlueBox.Value, currentB);
        _selection.SetRgb(HtmlColor.Pack(r, g, b));
        Refresh(validEdit: true);
        Commit();
    }

    private void OnHsvChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_quiet) return;

        _selection.SetHsv(Axis(HueBox.Value, _h, max: 360),
            Axis(SaturationBox.Value, _s, max: 100), Axis(ValueBox.Value, _v, max: 100));
        Refresh(validEdit: true);
        Commit();
    }

    /// <summary>A 0–255 channel as typed, clamped; NaN (a cleared box) keeps what it was.</summary>
    private static byte Channel(double value, byte current) =>
        double.IsFinite(value) ? (byte)Math.Clamp(value, 0, 255) : current;

    /// <summary>An H/S/V axis as typed, clamped to its own ceiling; NaN (a cleared box) keeps what it was.</summary>
    private static int Axis(double value, int current, int max) =>
        double.IsFinite(value) ? (int)Math.Clamp(Math.Round(value), 0, max) : current;

    private void OnHexTextChanging(TextBox sender, TextBoxTextChangingEventArgs e) =>
        _pendingHex = _quiet ? null : sender.Text;

    private void OnHexTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_quiet || _pendingHex is not { } text) return;
        _pendingHex = null;
        if (_appearanceRow is not null)
        {
            if (!HtmlColor.TryParseExact(text, out var rgb))
            {
                _appearanceHexValid = false;
                AppearanceColorComplete.IsEnabled = false;
                AppearanceColorError.Text = UiText.Translate("请输入六位颜色代码，例如 #808080");
                return;
            }
            _selection.SetRgb(rgb);
        }
        else if (!_selection.SetHex(text)) return;
        _appearanceHexValid = true;
        Refresh();
        Commit();
    }

    private void OnHexLostFocus(object sender, RoutedEventArgs e)
    {
        if (_appearanceRow is null || _appearanceHexValid) RedrawHex();
    }

    /// <summary>The current state as a colour, out through the binding.</summary>
    private void Commit() => SetColor(HtmlColor.Format(CurrentColor()));

    /// <summary>The state as a packed <c>RRGGBB</c> — the one form every reader here wants.</summary>
    private int CurrentColor() => _selection.Rgb;

    /// <summary>Draws the state onto everything, quietly — the number boxes included.</summary>
    private void Refresh(bool validEdit = false)
    {
        if (validEdit) _appearanceHexValid = true;
        _quiet = true;
        try
        {
            var rgb = CurrentColor();
            var (r, g, b) = HtmlColor.Rgb(rgb);

            var (hueR, hueG, hueB) = HtmlColor.FromHsv(_h, 100, 100);
            HueBase.Fill = new SolidColorBrush(ToColor(HtmlColor.Pack(hueR, hueG, hueB)));
            PreviewBlock.Background = new SolidColorBrush(ToColor(rgb));

            // The thumbs sit on Canvas, which sizes children by Left/Top rather than by alignment. Half a
            // thumb in from each edge keeps the circle inside the square at the corners.
            var squareWidth = Math.Max(0, SatValSquare.ActualWidth - 12);
            var squareHeight = Math.Max(0, SatValSquare.ActualHeight - 12);
            var hueHeight = Math.Max(0, HueBar.ActualHeight - 6);
            Canvas.SetLeft(SatValThumb, _s / 100.0 * squareWidth);
            Canvas.SetTop(SatValThumb, (100 - _v) / 100.0 * squareHeight);
            Canvas.SetLeft(HueThumb, -2);
            Canvas.SetTop(HueThumb, _h / 360.0 * hueHeight);

            RedBox.Value = r;
            GreenBox.Value = g;
            BlueBox.Value = b;
            HueBox.Value = _h;
            SaturationBox.Value = _s;
            ValueBox.Value = _v;

            if (_appearanceRow is null || _appearanceHexValid) RedrawHex();
            if (_appearanceRow is not null)
            {
                AppearanceColorComplete.IsEnabled = _appearanceHexValid;
                AppearanceColorError.Text = _appearanceHexValid ? "" : UiText.Translate("请输入六位颜色代码，例如 #808080");
            }
        }
        finally { _quiet = false; }
    }

    private void RedrawHex()
    {
        var quiet = _quiet;
        _quiet = true;
        try
        {
            var hex = HtmlColor.Format(CurrentColor());
            if (!string.Equals(HexBox.Text, hex, StringComparison.Ordinal)) HexBox.Text = hex;
        }
        finally { _quiet = quiet; }
    }

    internal static async Task<(bool Ok, string Detail)> ProbeExactInputAsync(HtmlColorPicker picker)
    {
        var exact = true;
        var values = new List<string>();
        await Task.Delay(50);
        foreach (var hex in new[] { "#123456", "#AC5D5D", "#FE0102" })
        {
            picker.HexBox.Text = hex;
            await Task.Delay(50);
            values.Add($"{hex}:{picker.Color}/{picker.HexBox.Text}");
            exact &= picker.Color == hex && picker.HexBox.Text == hex;
        }
        picker.Color = "#123456";
        await Task.Delay(50);
        picker.RedBox.Value = 19;
        await Task.Delay(50);
        var rgb = picker.Color == "#133456";
        picker.SetColor("");
        await Task.Delay(50);
        var cleared = picker.Color.Length == 0;
        picker.HexBox.Text = "#12";
        await Task.Delay(50);
        picker.OnHexLostFocus(picker.HexBox, new RoutedEventArgs());
        await Task.Delay(50);
        var quietRestore = picker.Color.Length == 0;
        picker.Color = "#123456";
        picker._squareDragging = true;
        picker._selection.SetHex("#FE0102");
        picker.CancelDrag();
        var cancelledDrag = !picker._squareDragging && !picker._hueDragging
            && picker.Color == "#123456" && picker._selection.Hex == "#123456";
        return (exact && rgb && cleared && quietRestore && cancelledDrag,
            $"真实控件假数据：HEX 精确={exact}、RGB 精确={rgb}、清空={cleared}、失焦不写旧值={quietRestore}、中断拖动复位={cancelledDrag}；{string.Join("；", values)}");
    }

    private static Windows.UI.Color ToColor(int rgb)
    {
        var (r, g, b) = HtmlColor.Rgb(rgb);
        return Windows.UI.Color.FromArgb(255, r, g, b);
    }
}
