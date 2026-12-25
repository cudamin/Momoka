using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Runtime.CompilerServices;

namespace Momoka.Shell.Views;

/// <summary>
/// 绑定的 <see cref="UIElement.Visibility"/> 从 Collapsed 变回 Visible 时的短入场：由下方 8 DIP 淡入。
/// <para>
/// 只做入场，退出仍由绑定立即收起 —— 属性已经被绑定改成 Collapsed，没有可播的退出帧。
/// 动画总开关关闭、元素没有 XamlRoot 或第一次上树时不播，直接停在最终状态；
/// 与 <see cref="SurfaceMotion"/> 共用透明度和单轴位移，步骤可用 StepOffset 指定横移方向。
/// </para>
/// <para>
/// 收起要等这一轮交出去才算数：视图模型先清空再填回同一排（货架整排重填、媒体信息表重算），
/// 两次通知落在同一轮，屏上从没少过这块，不补入场，正在播的入场接着播完。排不进下一轮时按收起立即复位。
/// </para>
/// <para>
/// 不要用在自己在管 Opacity／RenderTransform 的元素上（PosterCard、HomeBanner、Shimmer 等），
/// 两边会互相抢同一组属性。它服务的是那些由视图模型 Visibility 直接控制的普通面板。
/// </para>
/// </summary>
public static class VisibilityReveal
{
    internal const int EnterMilliseconds = 160;
    internal const double EnterOffset = 8;
    internal const double EnterOpacity = 0.66;
    internal const int StepMilliseconds = 195;

    /// <summary>向前一步从右、退回一步从左。只在显现时读取，不在布局或加载时另起动画。</summary>
    public static readonly DependencyProperty StepOffsetProperty = DependencyProperty.RegisterAttached(
        "StepOffset", typeof(double), typeof(VisibilityReveal), new PropertyMetadata(0d));

    public static double GetStepOffset(DependencyObject target) => (double)target.GetValue(StepOffsetProperty)!;
    public static void SetStepOffset(DependencyObject target, double value) => target.SetValue(StepOffsetProperty, value);

    /// <summary>固定操作键的点击位置，只有其内容横移，按钮本身淡入。用于内容是静态面板的按钮。</summary>
    public static readonly DependencyProperty ContentOffsetProperty = DependencyProperty.RegisterAttached(
        "ContentOffset", typeof(double), typeof(VisibilityReveal), new PropertyMetadata(0d));

    public static double GetContentOffset(DependencyObject target) => (double)target.GetValue(ContentOffsetProperty)!;
    public static void SetContentOffset(DependencyObject target, double value) => target.SetValue(ContentOffsetProperty, value);

    private static readonly ConditionalWeakTable<FrameworkElement, Watch> Watches = new();

    internal static Microsoft.UI.Xaml.Media.Animation.Storyboard? CurrentBoard(FrameworkElement element) =>
        Watches.TryGetValue(element, out var watch) ? watch.CurrentBoard : null;

    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled",
        typeof(bool),
        typeof(VisibilityReveal),
        new PropertyMetadata(false, OnIsEnabledChanged));

    public static void SetIsEnabled(DependencyObject target, bool value)
    {
        target.SetValue(IsEnabledProperty, value);
        // 生产环境里 DP 元数据回调也会走到 Apply；这里直接接一次，让测试替身不必实现元数据回调，
        // Apply 本身按元素去重，重复调用不会多挂一个订阅。
        if (target is FrameworkElement element) Apply(element, value);
    }

    public static bool GetIsEnabled(DependencyObject target) =>
        target.GetValue(IsEnabledProperty) is true;

    private static void OnIsEnabledChanged(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        if (target is FrameworkElement element) Apply(element, args.NewValue is true);
    }

    private static void Apply(FrameworkElement element, bool enabled)
    {
        if (enabled)
        {
            Watches.GetValue(element, static owner => new Watch(owner));
        }
        else if (Watches.TryGetValue(element, out var watch))
        {
            watch.Dispose();
            Watches.Remove(element);
        }
    }

    private sealed class Watch : IDisposable
    {
        private readonly FrameworkElement _element;
        private SurfaceMotion? _motion;
        private bool _horizontal;
        internal Microsoft.UI.Xaml.Media.Animation.Storyboard? CurrentBoard => _motion?.CurrentBoard;
        private readonly long _token;
        private bool _visible;
        private bool _hiding;
        private bool _queued;

        internal Watch(FrameworkElement element)
        {
            _element = element;
            _visible = element.Visibility == Visibility.Visible;
            _token = element.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, OnVisibilityChanged);
        }

        private void OnVisibilityChanged(DependencyObject sender, DependencyProperty property)
        {
            if (_element.Visibility == Visibility.Visible)
            {
                if (_visible) return;
                _visible = true;
                if (_hiding)
                {
                    // 收起还没交出这一轮就又显示：屏上从没少过这块。
                    _hiding = false;
                    return;
                }
                if (!_element.IsLoaded || _element.XamlRoot is null || !HomeMotion.AnimationsEnabled || ParentIsRevealing())
                {
                    _motion?.Collapse();
                    return;
                }
                var step = GetStepOffset(_element);
                var offset = GetContentOffset(_element);
                var drift = offset != 0 && _element is ContentControl { Content: FrameworkElement content } ? content : _element;
                var horizontal = step != 0 || drift != _element;
                if (_motion is null || horizontal != _horizontal || _motion.DriftTarget != drift)
                {
                    _motion?.Collapse();
                    _motion = new SurfaceMotion(_element, horizontal, drift);
                    _horizontal = horizontal;
                }
                _motion.Enter(step != 0 ? StepMilliseconds : EnterMilliseconds,
                    drift != _element ? offset : step != 0 ? step : EnterOffset, startOpacity: EnterOpacity);
            }
            else
            {
                _visible = false;
                _hiding = true;
                if (_queued) return;
                _queued = true;
                if (!_element.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Normal, Hidden)) Hidden();
            }
        }

        // 登录、编辑器等包含独立出现的子面板。同一轮换步时无论绑定的通知顺序如何，都只动外层。
        private bool ParentIsRevealing()
        {
            for (var parent = VisualTreeHelper.GetParent(_element); parent is not null; parent = VisualTreeHelper.GetParent(parent))
                if (parent is FrameworkElement owner && (owner.Visibility == Visibility.Collapsed
                    || VisibilityReveal.CurrentBoard(owner) is not null || HomeMotion.CurrentBoard(owner) is not null)) return true;
            return false;
        }

        /// <summary>收起已经交出这一轮：现在才复位，下一次显示重新从下方淡入。</summary>
        private void Hidden()
        {
            _queued = false;
            if (!_hiding) return;
            _hiding = false;
            _motion?.Collapse();
        }

        public void Dispose()
        {
            _hiding = false;
            _element.UnregisterPropertyChangedCallback(UIElement.VisibilityProperty, _token);
            if (_motion?.IsAnimating == true) _motion.Collapse();
        }
    }
}
