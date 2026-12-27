using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Momoka.Shell.Views;

/// <summary>不确定等待在减动效时改用静态标记。保留原生控件、进度值和读屏语义。</summary>
public static class ProgressMotion
{
    public static readonly DependencyProperty StillTemplateProperty = DependencyProperty.RegisterAttached(
        "StillTemplate", typeof(ControlTemplate), typeof(ProgressMotion), new PropertyMetadata(null, OnTemplateChanged));
    private static readonly DependencyProperty StateProperty = DependencyProperty.RegisterAttached(
        "State", typeof(State), typeof(ProgressMotion), new PropertyMetadata(null));

    public static ControlTemplate? GetStillTemplate(DependencyObject owner) => owner.GetValue(StillTemplateProperty) as ControlTemplate;
    public static void SetStillTemplate(DependencyObject owner, ControlTemplate? template) => owner.SetValue(StillTemplateProperty, template);

    private static void OnTemplateChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is not Control owner || owner is not (ProgressBar or ProgressRing)) return;
        if (owner.GetValue(StateProperty) is State previous)
        {
            previous.Dispose();
            owner.ClearValue(StateProperty);
        }
        if (args.NewValue is ControlTemplate template) owner.SetValue(StateProperty, new State(owner, template));
    }

    private sealed class State : IDisposable
    {
        private readonly Control _owner;
        private readonly ControlTemplate _still;
        private readonly DependencyProperty _indeterminate;
        private MotionPreferenceWatch? _motion;
        private long _visibleToken;
        private long _modeToken;
        private long _activeToken;
        private bool _loaded;
        private bool _installed;
        private bool _pendingLayout;

        internal State(Control owner, ControlTemplate template)
        {
            _owner = owner;
            _still = template;
            _indeterminate = owner is ProgressRing ? ProgressRing.IsIndeterminateProperty : ProgressBar.IsIndeterminateProperty;
            owner.Loaded += OnLoaded;
            owner.Unloaded += OnUnloaded;
            if (owner.IsLoaded) Start();
        }

        private void OnLoaded(object sender, RoutedEventArgs args) => Start();
        private void OnUnloaded(object sender, RoutedEventArgs args) => Stop();
        private void OnChanged(DependencyObject sender, DependencyProperty property) => Refresh();

        private void Start()
        {
            if (_loaded) return;
            _loaded = true;
            _visibleToken = _owner.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, OnChanged);
            _modeToken = _owner.RegisterPropertyChangedCallback(_indeterminate, OnChanged);
            if (_owner is ProgressRing) _activeToken = _owner.RegisterPropertyChangedCallback(ProgressRing.IsActiveProperty, OnChanged);
            Refresh();
        }

        private void Refresh()
        {
            if (_owner.Visibility != Visibility.Visible) CancelLayout();
            if (!_loaded || _owner.Visibility != Visibility.Visible || _owner is ProgressRing { IsActive: false }
                || _owner.GetValue(_indeterminate) is not true)
            {
                _motion?.Stop();
                Restore();
                return;
            }

            _motion ??= new MotionPreferenceWatch(_owner, Refresh);
            _motion.Start();
            if (_motion.AnimationsEnabled) Restore();
            else if (!_installed && _owner.ReadLocalValue(Control.TemplateProperty) == DependencyProperty.UnsetValue)
            {
                CancelLayout();
                // WinUI 复用 TemplateSettings.ClipRect。只解除旧模板对这份几何体的占用。
                if (_owner is ProgressBar bar && NativeParts(bar).Border is { } old)
                    old.Clip = null;
                _installed = true;
                _owner.Template = _still;
                // 同帧恢复原生模板时，等待条不能在静态模板尚未实例化时就清掉它。
                // 只应用控件自身的模板，不强制整页布局。
                if (_owner is ProgressBar) _owner.ApplyTemplate();
            }
        }

        private void Restore()
        {
            if (!_installed) return;
            _installed = false;
            // 切换主题、样式或离开时只撤销自己设置的模板。
            if (!ReferenceEquals(_owner.Template, _still)) return;
            _owner.ClearValue(Control.TemplateProperty);
            if (_loaded && _owner is ProgressBar { Visibility: Visibility.Visible })
            {
                _pendingLayout = true;
                _owner.LayoutUpdated += RestoreBarGeometry;
            }
        }

        private static (Grid? Root, Border? Border) NativeParts(ProgressBar bar)
        {
            if (VisualTreeHelper.GetChildrenCount(bar) == 0 || VisualTreeHelper.GetChild(bar, 0) is not Grid root
                || root.FindName("ProgressBarRoot") is not Border { Child: Border { Clip: RectangleGeometry clip } border }
                || !ReferenceEquals(clip, bar.TemplateSettings.ClipRect)) return default;
            return (root, border);
        }

        private void CancelLayout()
        {
            if (!_pendingLayout) return;
            _pendingLayout = false;
            _owner.LayoutUpdated -= RestoreBarGeometry;
        }

        // 换模板后控件尺寸可能不变，原生 SizeChanged 不再重算。只在第一次自然布局后补缺失的尺寸。
        private void RestoreBarGeometry(object? sender, object args)
        {
            if (!_pendingLayout) return;
            CancelLayout();
            if (_owner is not ProgressBar { IsLoaded: true, Visibility: Visibility.Visible } bar
                || bar.ReadLocalValue(Control.TemplateProperty) != DependencyProperty.UnsetValue
                || NativeParts(bar).Root is not { ActualHeight: > 0, ActualWidth: > 0 } root
                || root.FindName("ProgressBarTrack") is not FrameworkElement { ActualWidth: > 0 } track) return;
            if (bar.IsIndeterminate)
            {
                RestoreAnimationRange(bar);
                if (!_loaded || bar.Visibility != Visibility.Visible || !ReferenceEquals(root, NativeParts(bar).Root)) return;
            }
            var clip = bar.TemplateSettings.ClipRect;
            if (clip.Rect.Width <= 0 || clip.Rect.Height <= 0)
            {
                var pad = bar.Padding;
                clip.Rect = new(pad.Left, pad.Top, Math.Max(0, root.ActualWidth - pad.Left - pad.Right),
                    Math.Max(0, root.ActualHeight - pad.Top - pad.Bottom));
            }
            if (bar.IsIndeterminate)
            {
                Fill("IndeterminateProgressBarIndicator", .4);
                Fill("IndeterminateProgressBarIndicator2", bar.ShowPaused || bar.ShowError ? 1 : .6);
            }
            else if (bar.Maximum > bar.Minimum && bar.Value > bar.Minimum)
                Fill("DeterminateProgressBarIndicator", (bar.Value - bar.Minimum) / (bar.Maximum - bar.Minimum));

            void Fill(string name, double fraction)
            {
                if (root.FindName(name) is FrameworkElement { ActualWidth: 0 } part && !(part.Width > 0))
                    part.Width = track.ActualWidth * fraction;
            }
        }

        // 等尺寸重套模板时，WinUI 可能在根节点宽度仍为零时计算只读的动画端点。
        // 原生 Padding 回调能在同帧重新计算位移、裁切和宽度。避开调用方的本地值和绑定。
        private static void RestoreAnimationRange(ProgressBar bar)
        {
            var property = ProgressBar.PaddingProperty;
            if (bar.TemplateSettings is
                {
                    ContainerAnimationStartPosition: < 0, ContainerAnimationEndPosition: > 0,
                    Container2AnimationStartPosition: < 0, Container2AnimationEndPosition: > 0
                }
                || bar.ReadLocalValue(property) != DependencyProperty.UnsetValue || bar.GetBindingExpression(property) is not null) return;
            var pad = bar.Padding;
            var temporary = new Thickness(pad.Left, pad.Top, pad.Right, pad.Bottom + .5);
            try { bar.Padding = temporary; }
            finally
            {
                // 属性回调中若发生了外部赋值，保留它。
                if (bar.ReadLocalValue(property) is Thickness current && current.Equals(temporary)
                    && bar.GetBindingExpression(property) is null) bar.ClearValue(property);
            }
        }

        private void Stop()
        {
            if (!_loaded) return;
            _loaded = false;
            CancelLayout();
            _owner.UnregisterPropertyChangedCallback(UIElement.VisibilityProperty, _visibleToken);
            _owner.UnregisterPropertyChangedCallback(_indeterminate, _modeToken);
            if (_owner is ProgressRing) _owner.UnregisterPropertyChangedCallback(ProgressRing.IsActiveProperty, _activeToken);
            _motion?.Stop();
            Restore();
        }

        public void Dispose()
        {
            _owner.Loaded -= OnLoaded;
            _owner.Unloaded -= OnUnloaded;
            Stop();
        }
    }
}
