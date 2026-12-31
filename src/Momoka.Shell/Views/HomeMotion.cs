using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Momoka.Configuration;
using Windows.UI.ViewManagement;

namespace Momoka.Shell.Views;

/// <summary>
/// 页面和货架的短促进场：淡入配合轻上浮（左右翻页的内容改走横向），只动 Opacity 与 RenderTransform，不改变布局或可见性。
/// 系统关闭动画时直接落定；重新播放、离树和播放结束都清掉旧动画，虚拟化容器不会带回半透明状态。
/// </summary>
internal static class HomeMotion
{
    private const int DurationMs = 440;
    internal const int ShortFadeMilliseconds = 100;
    private const int ShelfLimit = 4;
    private const int StaggerMs = 36;
    private static readonly UISettings Settings = new();
    private static readonly ConditionalWeakTable<FrameworkElement, MotionPreferenceWatch> Watches = new();
    private static readonly ConditionalWeakTable<FrameworkElement, Motion> Active = new();
    private static readonly ConditionalWeakTable<FrameworkElement, WaitingEntrance> Waiting = new();
    private static readonly ConditionalWeakTable<ItemsRepeater, ShelfEntrance> Shelves = new();

    internal static UiAnimationLevel PreferenceLevel { get; private set; } = UiAnimationLevel.Full;
    internal static bool GpuPreferenceEnabled { get; private set; }
    internal static bool HardwareAccelerationRequested { get; private set; }
    internal static bool PreferenceEnabled => PreferenceLevel != UiAnimationLevel.Off;
    internal static bool SystemAnimationsEnabled => Settings.AnimationsEnabled;
    internal static UiAnimationLevel EffectiveLevel => PreferenceEnabled && SystemAnimationsEnabled ? PreferenceLevel : UiAnimationLevel.Off;
    internal static bool AnimationsEnabled => EffectiveLevel != UiAnimationLevel.Off;
    internal static bool IsReduced => EffectiveLevel == UiAnimationLevel.Reduced;
    internal static bool DecorativeAnimationsEnabled => EffectiveLevel == UiAnimationLevel.Full;
    internal static bool ConnectedAnimationsEnabled => EffectiveLevel == UiAnimationLevel.Full;

    internal static Storyboard? CurrentBoard(FrameworkElement target) =>
        Active.TryGetValue(target, out var motion) ? motion.Board : null;

    // 仅支持交接的效果订阅加速偏好。旧 GPU 保存值的变化只发偏好回执。
    internal static event Action? LevelChanged;
    internal static event Action? AccelerationChanged;
    internal static event Action? PreferenceChanged;

    internal static void ApplyPreference(bool enabled) =>
        ApplyPreference(enabled ? UiAnimationLevel.Full : UiAnimationLevel.Off, GpuPreferenceEnabled);

    /// <summary>切换档位时撤销旧入场。仅兼容值有变时保留当前效果。</summary>
    internal static void ApplyPreference(UiAnimationLevel level, bool gpu) =>
        ApplyPreference(level, gpu, HardwareAccelerationRequested);

    internal static void ApplyPreference(UiAnimationLevel level, bool gpu, bool acceleration)
    {
        var changedLevel = PreferenceLevel != level;
        var changedPreference = changedLevel || GpuPreferenceEnabled != gpu;
        var changedAcceleration = HardwareAccelerationRequested != acceleration;
        if (!changedPreference && !changedAcceleration) return;
        PreferenceLevel = level;
        GpuPreferenceEnabled = gpu;
        HardwareAccelerationRequested = acceleration;
        if (changedLevel)
        {
            foreach (var entrance in Shelves.Select(pair => pair.Value).ToArray()) entrance.Detach();
            foreach (var element in Active.Select(pair => pair.Key).ToArray()) Stop(element);
            foreach (var element in Waiting.Select(pair => pair.Key).ToArray()) Stop(element);
            LevelChanged?.Invoke();
        }
        if (changedAcceleration) AccelerationChanged?.Invoke();
        if (changedPreference) PreferenceChanged?.Invoke();
    }

    /// <summary>
    /// 进场动画真正落在的元素：ItemsRepeater 直接子的第一个视觉孩子（模板根）。直接子本身 —— 不管是
    /// 框架包的 ContentPresenter 还是模板根被直接当直接子用 —— 是框架 arrange/viewport 要操纵的对象，
    /// 碰不得（见 <see cref="Play"/> 里的占用冲突）。模板还没应用（直接子没有视觉孩子）时返回
    /// null，调用方放弃这一次动画：宁可少一段入场，不可碰直接子。Reveal/Stop 一律经由这里拿目标，
    /// 别处不许再摸 Repeater 的直接子。
    /// <para>
    /// 矮窗档那一段行程（<see cref="HomeFoldMotion"/>）量的、动的也是这个元素 —— 同一处定义，免得
    /// 「量的是甲、动的是乙」。
    /// </para>
    /// </summary>
    internal static FrameworkElement? TargetOf(FrameworkElement repeaterChild)
    {
        return VisualTreeHelper.GetChildrenCount(repeaterChild) > 0
            ? VisualTreeHelper.GetChild(repeaterChild, 0) as FrameworkElement
            : null;
    }

    /// <summary>只让已经实现的货架依次进场，绝不为了动画强制创建视口外的卡片。</summary>
    internal static void Enter(FrameworkElement? root, ItemsRepeater? repeater, int count)
    {
        if (repeater is null) return;

        if (root?.XamlRoot is null || !AnimationsEnabled)
        {
            StopEnter(repeater);
            return;
        }
        // 数据可能晚于 Loaded。纵向 HomeRowsLayout 会实现全部行，屏外行不等动画才可读。
        var entrance = Shelves.GetValue(repeater, owner => new ShelfEntrance(root, owner));
        for (var row = 0; row < Math.Min(count, IsReduced ? 1 : ShelfLimit); row++)
            if (repeater.TryGetElement(row) is FrameworkElement shelf) entrance.Prepare(row, shelf);
    }

    internal static void Reveal(FrameworkElement element)
    {
        // 设置窗口内的所有原生托管页共用短促页面刷新；别的媒体页面保留原来的入场节奏。
        for (var parent = VisualTreeHelper.GetParent(element); parent is not null; parent = VisualTreeHelper.GetParent(parent))
            if (parent is SettingsPage)
            {
                RevealSection(element, SettingsPage.PageTransitionDurationMs, SettingsPage.PageTransitionDistance);
                return;
            }
        Reveal(element, 0);
    }

    /// <summary>播放返回时结束本页的入场，包括稍后实现货架与等待 Loaded 的动画。</summary>
    internal static void StopEnter(ItemsRepeater repeater)
    {
        if (Shelves.TryGetValue(repeater, out var entrance)) entrance.Detach();
    }

    private static void RevealWhenLoaded(FrameworkElement element, int delay)
    {
        if (!AnimationsEnabled)
        {
            Stop(element);
            return;
        }
        if (element.IsLoaded)
        {
            RevealShelf(element, delay);
            return;
        }

        Stop(element);
        var waiting = new WaitingEntrance(element, delay);
        Waiting.Add(element, waiting);
        try { waiting.Start(); }
        catch (Exception)
        {
            // 待加载观察失败也保持可读，不给晚到 Loaded 留下一段旧入场。
            Stop(element);
        }
    }

    internal static void Reveal(FrameworkElement element, int delay, int durationMs = DurationMs, double distance = 20)
        => Play(element, delay, durationMs, distance, horizontal: false);

    /// <summary>
    /// 横向的同一段淡入：位移为正从右侧滑入，为负从左侧。给左右箭头翻页的内容用（日历翻月），方向跟着用户按的
    /// 那只箭头；打断、离树与关动画的落定和纵向那一段相同，只把横移归零，纵向位移不碰。
    /// </summary>
    internal static void RevealHorizontally(FrameworkElement element, int delay, int durationMs, double distance)
        => Play(element, delay, durationMs, distance, horizontal: true);

    internal static void RevealSection(FrameworkElement section, int duration, double distance) =>
        Play(section, 0, duration, distance, horizontal: false, startOpacity: 0.68);

    private static void RevealShelf(FrameworkElement element, int delay) =>
        Play(element, delay, 285, 14, horizontal: false, startOpacity: 0.60);

    private static void Play(FrameworkElement element, int delay, int durationMs, double distance, bool horizontal,
        double startOpacity = 0)
    {
        if (Active.TryGetValue(element, out var previous))
        {
            startOpacity = element.Opacity;
            delay = 0;
            if (horizontal == previous.Horizontal && element.RenderTransform is TranslateTransform position)
            {
                var current = horizontal ? position.X : position.Y;
                if (Math.Sign(current) == Math.Sign(distance)) distance = current;
            }
        }
        StopCore(element, horizontal);
        if (element.XamlRoot is null || !AnimationsEnabled || durationMs <= 0) return;
        if (IsReduced)
        {
            delay = 0;
            durationMs = Math.Min(durationMs, ShortFadeMilliseconds);
            distance = 0;
        }

        // 2026-09-16 十六报：这一段原来是 composition 的 SetIsTranslationEnabled + GetElementVisual +
        // StartAnimation。系统窗口动画被打开的这一天现形 —— 动画关着的时候这里全部短路，雷埋着不响；
        // 一旦真跑，元素被 GetElementVisual 占用之后，WinUI 3 的渲染遍还要对同一份 visual 调 Scale，
        // 便以「Calling Scale API is not allowed ... GetElementVisual property in use」告终，界面线程
        // 未处理异常当场带走进程（走到「主页」时崩，八个闸门日全绿、一个系统开关全崩）。改走 XAML
        // Storyboard：Opacity 与 RenderTransform 都不参与布局、不占用 composition，与 HomeBanner 的
        // Rise/Push 同一条路。
        var drift = distance == 0 ? null : DriftFor(element);
        if (drift is not null)
        {
            if (horizontal) drift.X = distance;
            else drift.Y = distance;
        }
        element.Opacity = startOpacity;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var begin = TimeSpan.FromMilliseconds(delay);
        var duration = TimeSpan.FromMilliseconds(durationMs);
        var board = new Storyboard();
        board.AddDouble(element, "Opacity", startOpacity, 1, duration, ease, begin);
        if (drift is not null)
            board.AddDouble(drift, horizontal ? "X" : "Y", distance, 0, duration, ease, begin);

        var motion = new Motion(element, board, horizontal);
        Active.Add(element, motion);
        try
        {
            motion.Start();
        }
        catch (Exception)
        {
            // 进场失败不能把内容停在透明上，也不能保留关闭窗口后失效的系统订阅。
            Stop(element);
        }
    }

    /// <summary>
    /// 进场用的位移 Transform：未设置或只有系统默认单位矩阵时安装 TranslateTransform，已有 TranslateTransform
    /// 就接着用，别的 Transform（页面自己摆的缩放之类）不抢 —— 那一档只淡入、不上浮。
    /// </summary>
    internal static TranslateTransform? DriftFor(FrameworkElement element)
    {
        if (element.RenderTransform is TranslateTransform existing) return existing;
        if (!HasDefaultTransform(element)) return null;

        var drift = new TranslateTransform();
        element.RenderTransform = drift;
        return drift;
    }

    internal static bool HasDefaultTransform(FrameworkElement element)
    {
        if (element.RenderTransform is not (null or MatrixTransform { Matrix.IsIdentity: true })) return false;
        var local = element.ReadLocalValue(UIElement.RenderTransformProperty);
        return local is null || local == DependencyProperty.UnsetValue;
    }

    /// <summary>恢复最终画面；没有正在播放的动画时也必须保持不透明，尤其是离树的自检实例。</summary>
    internal static void Stop(FrameworkElement? element) => StopCore(element, horizontal: false);

    private static void StopCore(FrameworkElement? element, bool horizontal)
    {
        if (element is null) return;

        if (Watches.TryGetValue(element, out var watch)) watch.Stop();
        if (Waiting.TryGetValue(element, out var waiting))
        {
            Waiting.Remove(element);
            waiting.Stop();
        }

        if (!Active.TryGetValue(element, out var motion))
        {
            element.Opacity = 1;
            if (element.RenderTransform is TranslateTransform resting)
            {
                if (horizontal) resting.X = 0;
                else resting.Y = 0;
            }
            return;
        }

        // 先摘下记录，Completed 引发的递归 Stop 便不会二次清理。Stop 释放 HoldEnd 的值，
        // 落点再用本地值写死一遍，反复 Stop 也幂等。
        Active.Remove(element);
        motion.Stop();
        element.Opacity = 1;
        if (element.RenderTransform is not TranslateTransform drift) return;
        // 只归零这一段动过的那条轴，另一条轴原样留给别的调用方。
        if (motion.Horizontal) drift.X = 0;
        else drift.Y = 0;
    }

    // 一个模板从等待加载交给入场时复用观察者。系统拒绝退订后，下次使用先重试，
    // 已排队的旧通知只持有撤销的代次，不能让模板一直驻留。
    private static bool StartWatch(FrameworkElement element)
    {
        var watch = Watches.GetValue(element, static target => new MotionPreferenceWatch(target, () =>
        {
            if (Watches.TryGetValue(target, out var current) && !current.AnimationsEnabled) Stop(target);
        }));
        watch.Start();
        return watch.AnimationsEnabled;
    }

    private sealed class WaitingEntrance(FrameworkElement element, int delay)
    {
        internal void Start()
        {
            element.Loaded += OnLoaded;
            element.Unloaded += OnUnloaded;
            if (!StartWatch(element)) HomeMotion.Stop(element);
        }

        internal void Stop()
        {
            element.Loaded -= OnLoaded;
            element.Unloaded -= OnUnloaded;
        }

        private bool IsCurrent => Waiting.TryGetValue(element, out var current) && ReferenceEquals(current, this);

        private void OnUnloaded(object sender, RoutedEventArgs args)
        {
            if (IsCurrent) HomeMotion.Stop(element);
        }

        private void OnLoaded(object sender, RoutedEventArgs args)
        {
            if (IsCurrent) RevealShelf(element, delay);
        }
    }

    private sealed class Motion
    {
        private readonly FrameworkElement _element;
        private readonly Storyboard _board;
        internal Storyboard Board => _board;
        private readonly EventHandler<object> _completed;

        internal Motion(FrameworkElement element, Storyboard board, bool horizontal)
        {
            _element = element;
            _board = board;
            Horizontal = horizontal;
            _completed = (_, _) => StopCurrent();
        }

        /// <summary>这一段动的是横移（X）而不是上浮（Y）；落定时只归零这一条轴。</summary>
        internal bool Horizontal { get; }

        internal void Start()
        {
            _element.Unloaded += OnUnloaded;
            _board.Completed += _completed;
            if (StartWatch(_element)) _board.Begin();
            else HomeMotion.Stop(_element);
        }

        internal void Stop()
        {
            _element.Unloaded -= OnUnloaded;
            _board.Completed -= _completed;
            _board.StopForCleanup(nameof(HomeMotion));
        }

        private void OnUnloaded(object sender, RoutedEventArgs args) => StopCurrent();

        private void StopCurrent()
        {
            if (Active.TryGetValue(_element, out var current) && ReferenceEquals(current, this))
                HomeMotion.Stop(_element);
        }
    }

    /// <summary>监听只活到页面离树；元素回收时取消待播放和正在播放的动画。</summary>
    private sealed class ShelfEntrance
    {
        private readonly FrameworkElement _root;
        private readonly ItemsRepeater _repeater;

        private readonly FrameworkElement?[] _targets = new FrameworkElement?[ShelfLimit];
        private readonly bool[] _played = new bool[ShelfLimit];

        internal ShelfEntrance(FrameworkElement root, ItemsRepeater repeater)
        {
            _root = root;
            _repeater = repeater;
            root.Unloaded += OnRootUnloaded;
            repeater.ElementPrepared += OnPrepared;
            repeater.ElementClearing += OnClearing;
        }

        private void OnPrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
        {
            if (args.Element is FrameworkElement element) Prepare(args.Index, element);
        }

        internal void Prepare(int index, FrameworkElement element)
        {
            if ((uint)index >= ShelfLimit || _root.XamlRoot is null || !AnimationsEnabled || _played[index]
                || index != 0 && IsReduced) return;
            var target = TargetOf(element);
            if (target is null || ReferenceEquals(_targets[index], target)) return;
            if (_targets[index] is { } previous) Stop(previous);
            _targets[index] = target;
            RevealWhenLoaded(target, index * StaggerMs);
        }

        private void OnClearing(ItemsRepeater sender, ItemsRepeaterElementClearingEventArgs args)
        {
            if (args.Element is not FrameworkElement element || TargetOf(element) is not { } target) return;
            var index = Array.IndexOf(_targets, target);
            if (index < 0) return;
            // Loaded 之前回收还没上过屏，允许新模板接手。已经播过则原地复用，避免返回时空闪。
            _played[index] = !Waiting.TryGetValue(target, out _);
            _targets[index] = null;
            Stop(target);
        }

        private void OnRootUnloaded(object sender, RoutedEventArgs e) => Detach();

        internal void Detach()
        {
            _root.Unloaded -= OnRootUnloaded;
            _repeater.ElementPrepared -= OnPrepared;
            _repeater.ElementClearing -= OnClearing;
            Shelves.Remove(_repeater);

            foreach (var target in _targets)
                if (target is not null) Stop(target);
        }
    }
}
