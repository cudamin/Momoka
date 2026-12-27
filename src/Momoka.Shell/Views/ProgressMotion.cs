using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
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

    // WinUI 在进度条尺寸不变时重建模板，可能给新指示条和裁剪区都留下零宽度。
    // 保留原生布局，只让等待动画退到 Normal。尺寸变化触发的重复请求也不能重启它。
    private sealed partial class StillBarStates : VisualStateManager
    {
        protected override bool GoToStateCore(Control control, FrameworkElement templateRoot, string stateName,
            VisualStateGroup group, VisualState state, bool useTransitions)
        {
            if (stateName == "Indeterminate" && group.Name == "CommonStates")
            {
                stateName = "Normal";
                state = group.States.Single(s => s.Name == stateName);
                useTransitions = false;
            }
            return base.GoToStateCore(control, templateRoot, stateName, group, state, useTransitions);
        }
    }

    private sealed record BarLayer(Grid Layout, Border Surface, ContentControl Marker, StillBarStates States);

    private sealed class State : IDisposable
    {
        private readonly Control _owner;
        private readonly ControlTemplate _still;
        private readonly DependencyProperty _indeterminate;
        private MotionPreferenceWatch? _motion;
        private long _visibleToken;
        private long _modeToken;
        private long _activeToken;
        private long _errorToken;
        private long _pausedToken;
        private bool _loaded;
        private bool _ringInstalled;
        private BarLayer? _layer;
        private bool _resumeBar;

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
            else
            {
                _activeToken = _owner.RegisterPropertyChangedCallback(Control.TemplateProperty, OnChanged);
                _errorToken = _owner.RegisterPropertyChangedCallback(ProgressBar.ShowErrorProperty, OnChanged);
                _pausedToken = _owner.RegisterPropertyChangedCallback(ProgressBar.ShowPausedProperty, OnChanged);
            }
            Refresh();
        }

        private void Refresh()
        {
            if (!_loaded || _owner.Visibility != Visibility.Visible || _owner is ProgressRing { IsActive: false }
                || _owner.GetValue(_indeterminate) is not true
                || _owner is ProgressBar barOwner && (barOwner.ShowError || barOwner.ShowPaused
                    || barOwner.ReadLocalValue(Control.TemplateProperty) != DependencyProperty.UnsetValue))
            {
                _motion?.Stop();
                Restore();
                return;
            }

            _motion ??= new MotionPreferenceWatch(_owner, Refresh);
            _motion.Start();
            if (_motion.AnimationsEnabled && HomeMotion.DecorativeAnimationsEnabled) Restore();
            else if (_owner.ReadLocalValue(Control.TemplateProperty) == DependencyProperty.UnsetValue)
            {
                if (_owner is ProgressBar bar)
                {
                    if (_layer is null) ShowBarMarker(bar);
                }
                else if (!_ringInstalled)
                {
                    _ringInstalled = true;
                    _owner.Template = _still;
                }
            }
        }

        private void ShowBarMarker(ProgressBar bar)
        {
            bar.ApplyTemplate();
            if (VisualTreeHelper.GetChildrenCount(bar) == 0 || VisualTreeHelper.GetChild(bar, 0) is not Grid layout
                || VisualStateManager.GetCustomVisualStateManager(layout) is not null) return;
            var surface = layout.Children.OfType<Border>().FirstOrDefault(part => part.Name == "ProgressBarRoot");
            if (surface?.Child is not Border { Clip: { } clip } || !ReferenceEquals(clip, bar.TemplateSettings.ClipRect)
                || surface.ReadLocalValue(UIElement.OpacityProperty) != DependencyProperty.UnsetValue) return;

            var marker = new ContentControl { Template = _still, IsHitTestVisible = false, IsTabStop = false };
            AutomationProperties.SetAccessibilityView(marker, AccessibilityView.Raw);
            marker.SetBinding(Control.ForegroundProperty, new Binding { Source = bar, Path = new PropertyPath(nameof(Control.Foreground)) });
            marker.SetBinding(Control.BackgroundProperty, new Binding { Source = bar, Path = new PropertyPath(nameof(Control.Background)) });
            if (!VisualStateManager.GoToState(bar, "Normal", false)) return;
            var states = new StillBarStates();
            _layer = new BarLayer(layout, surface, marker, states);
            _resumeBar = true;
            VisualStateManager.SetCustomVisualStateManager(layout, states);
            // 透明保留原生布局及裁剪。静态标记只负责绘制，读屏仍使用原有进度条。
            surface.Opacity = 0;
            layout.Children.Add(marker);
            marker.ApplyTemplate();
        }

        private void Restore()
        {
            if (_ringInstalled)
            {
                _ringInstalled = false;
                if (ReferenceEquals(_owner.Template, _still)) _owner.ClearValue(Control.TemplateProperty);
            }
            if (_owner is not ProgressBar bar || !_resumeBar) return;
            if (_layer is { } layer)
            {
                _layer = null;
                layer.Layout.Children.Remove(layer.Marker);
                if (layer.Surface.ReadLocalValue(UIElement.OpacityProperty) is 0d) layer.Surface.ClearValue(UIElement.OpacityProperty);
                if (ReferenceEquals(VisualStateManager.GetCustomVisualStateManager(layer.Layout), layer.States))
                    VisualStateManager.SetCustomVisualStateManager(layer.Layout, null);
            }
            // 隐藏或离树时只清理。再次可见且仍在等待时才重启原生动画。
            if (!bar.IsIndeterminate || bar.ReadLocalValue(Control.TemplateProperty) != DependencyProperty.UnsetValue)
                _resumeBar = false;
            else if (bar.IsLoaded && bar.Visibility == Visibility.Visible)
            {
                _resumeBar = false;
                var state = bar.ShowError ? "IndeterminateError" : bar.ShowPaused ? "IndeterminatePaused" : "Indeterminate";
                VisualStateManager.GoToState(bar, state, false);
            }
        }

        private void Stop()
        {
            if (!_loaded) return;
            _loaded = false;
            _owner.UnregisterPropertyChangedCallback(UIElement.VisibilityProperty, _visibleToken);
            _owner.UnregisterPropertyChangedCallback(_indeterminate, _modeToken);
            if (_owner is ProgressRing) _owner.UnregisterPropertyChangedCallback(ProgressRing.IsActiveProperty, _activeToken);
            else
            {
                _owner.UnregisterPropertyChangedCallback(Control.TemplateProperty, _activeToken);
                _owner.UnregisterPropertyChangedCallback(ProgressBar.ShowErrorProperty, _errorToken);
                _owner.UnregisterPropertyChangedCallback(ProgressBar.ShowPausedProperty, _pausedToken);
            }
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
