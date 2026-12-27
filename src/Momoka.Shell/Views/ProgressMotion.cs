using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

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
            if (ReferenceEquals(_owner.Template, _still)) _owner.ClearValue(Control.TemplateProperty);
        }

        private void Stop()
        {
            if (!_loaded) return;
            _loaded = false;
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
