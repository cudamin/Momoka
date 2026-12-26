using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Momoka.Playback;
using Momoka.Shell.Interop;
using Momoka.Shell.Localization;
using Windows.System;

namespace Momoka.Shell.Views;

/// <summary>
/// 抓一个键盘组合键的方框（见 XAML 头部）。往外说的只有一件事：<see cref="Committed"/> —— 用户敲定了一个组合键
/// （token 串，见 <see cref="ShortcutCatalog.Serialize"/>），或按 × 清除（空串）。屏上显示什么由 <see cref="Combo"/>
/// 绑进来（VM 用 <see cref="ShortcutCatalog.Format"/> 算好的 display 串）；抓键那一下不改 <see cref="Combo"/>，
/// 由 VM 决定成不成（冲突就拦下），成了才回头把新的 display 串推回来，所以没有两Way回声那套麻烦。
/// </summary>
public sealed partial class ShortcutCaptureBox : UserControl
{
    private bool _capturing;
    private VirtualKey? _pendingModifier;
    internal bool IsCapturing => _capturing;

    public ShortcutCaptureBox()
    {
        InitializeComponent();

        // 模板稍后绑定动作名。保留 x:Uid 载入的原始译文，复用控件时不能在旧动作名后继续拼接。
        var clearLabel = AutomationProperties.GetName(ClearButton);
        RegisterPropertyChangedCallback(AutomationProperties.NameProperty, (owner, _) =>
        {
            var action = AutomationProperties.GetName(owner);
            AutomationProperties.SetName(((ShortcutCaptureBox)owner).ClearButton,
                string.IsNullOrWhiteSpace(action) ? clearLabel : $"{clearLabel} · {action}");
        });

        ComboBorder.PointerPressed += (_, _) => StartCapture(FocusState.Pointer);
        ClearButton.Click += (_, _) => FinishCapture("");
        KeyDown += OnKeyDown;
        KeyUp += OnKeyUp;
        LostFocus += (_, _) => { if (_capturing) FinishCapture(); };
        Unloaded += (_, _) => { if (_capturing) FinishCapture(animate: false); };

        UpdateDisplay();
    }

    public static readonly DependencyProperty ComboProperty = DependencyProperty.Register(
        nameof(Combo), typeof(string), typeof(ShortcutCaptureBox), new PropertyMetadata("", OnComboChanged));

    /// <summary>屏上显示的那串。VM 用 <see cref="ShortcutCatalog.Format"/> 算好塞进来，本控件只显示、不解析。</summary>
    public string Combo
    {
        get => (string)GetValue(ComboProperty);
        set => SetValue(ComboProperty, value);
    }

    private static void OnComboChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        // 抓键中不跟外面的更新走 —— 屏上正显示着「按快捷键…」，等这一轮抓完自己会刷。
        var box = (ShortcutCaptureBox)sender;
        if (!box._capturing) box.UpdateDisplay();
    }

    /// <summary>用户敲定了一个组合键（token）或按 × 清除（空串）。绑不绑得上由听者（VM）判，可能被拦下。</summary>
    public event EventHandler<string>? Committed;

    private void StartCapture(FocusState focus)
    {
        if (_capturing || (FocusState != focus && !Focus(focus))) return;
        _capturing = true;
        UpdateDisplay(animate: true);
    }

    private void FinishCapture(string? token = null, bool animate = true)
    {
        var wasCapturing = _capturing;
        var previous = Combo;
        _pendingModifier = null;
        _capturing = false;
        // 空串是清除，null 是取消。提交可能同步回填或移除当前搜索结果，始终显示实际绑定值。
        if (token is not null) Committed?.Invoke(this, token);
        UpdateDisplay(animate && (wasCapturing || previous != Combo));
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        // 只有录制框自己的键才参与录制，内层清除按钮独立处理回车和空格。
        if (!ReferenceEquals(e.OriginalSource, this)) return;
        if (e.KeyStatus.WasKeyDown)
        {
            // 录键提交后焦点仍留在这里，按住回车或空格产生的重复事件不能重新开始录制。
            if (_capturing || e.Key is VirtualKey.Space or VirtualKey.Enter) e.Handled = true;
            return;
        }

        if (!_capturing)
        {
            // 键盘用户按空格/回车「进入捕获」，和点一下方框一个意思。别的键放过去 —— 方向键还要在设置列表里
            // 导航。要绑空格本身，就是进了捕获之后再按一下空格（那一下才被抓）。
            if (e.Key is VirtualKey.Space or VirtualKey.Enter)
            {
                StartCapture(FocusState.Keyboard);
                e.Handled = true;
            }

            return;
        }

        if (IsModifier(e.Key))
        {
            _pendingModifier = e.Key;
            e.Handled = true;
            return;
        }

        _pendingModifier = null;
        e.Handled = true;

        if (KeyStrokeInterop.Token(e.Key, e.KeyStatus.IsExtendedKey) is not { } token) return; // 认不出的键，忽略、继续等

        var stroke = ShortcutKeyCatalog.Stroke(token, Native.CtrlHeld, Native.AltHeld, Native.ShiftHeld);

        FinishCapture(ShortcutCatalog.Serialize(stroke));
    }

    private void OnKeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, this) || !_capturing || _pendingModifier != e.Key || !IsModifier(e.Key)) return;
        _pendingModifier = null;
        e.Handled = true;
        if (KeyStrokeInterop.Token(e.Key, e.KeyStatus.IsExtendedKey) is not { } token) return;
        FinishCapture(ShortcutCatalog.Serialize(ShortcutKeyCatalog.Stroke(token, false, false, false)));
    }

    private static bool IsModifier(VirtualKey key) => key is
        VirtualKey.Control or VirtualKey.LeftControl or VirtualKey.RightControl or
        VirtualKey.Menu or VirtualKey.LeftMenu or VirtualKey.RightMenu or
        VirtualKey.Shift or VirtualKey.LeftShift or VirtualKey.RightShift;

    private void UpdateDisplay(bool animate = false)
    {
        ComboLabel.Text = _capturing ? UiText.Translate("按快捷键…")
            : string.IsNullOrEmpty(Combo) ? UiText.Translate("未设置") : Combo;
        AutomationProperties.SetItemStatus(this, ComboLabel.Text);
        VisualStateManager.GoToState(this, _capturing ? "Capturing" : "Normal", true);
        if (animate && IsLoaded) HomeMotion.RevealSection(ComboLabel, 135, 4);
    }
}
