using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Windows.Foundation;
using Windows.UI.ViewManagement;

namespace Momoka.Shell.Views;

/// <summary>
/// 一直跑着的效果（加载流光这类循环动画）要同时听两个开关：应用设置里的「界面动画」和 Windows 的
/// 「动画效果」。属主需要观察时 <see cref="Start"/>、不需要时 <see cref="Stop"/>；任一开关变化都在属主的
/// UI 线程上回调一次，属主再读 <see cref="AnimationsEnabled"/> 决定开还是停。
/// <para>
/// 系统通知可能从别的线程来，也可能在 Stop 之后才排到队：每次 Start／Stop 换一代，旧代的通知一律丢弃。
/// 平台拒绝订阅时收不到之后的「减少动画」通知，<see cref="AnimationsEnabled"/> 报假，属主停在静态那一档。
/// </para>
/// </summary>
internal sealed class MotionPreferenceWatch
{
    private static readonly UISettings SystemSettings = new();
    private readonly DependencyObject _owner;
    private readonly Action _changed;
    private TypedEventHandler<UISettings, UISettingsAnimationsEnabledChangedEventArgs>? _systemChanged;
    private int _lifetime;
    private bool _active;
    private bool _observing;

    internal MotionPreferenceWatch(DependencyObject owner, Action changed)
    {
        _owner = owner;
        _changed = changed;
    }

    /// <summary>正在观察、系统订阅成功，且应用与 Windows 两个开关都开着。</summary>
    internal bool AnimationsEnabled => _active && _observing && HomeMotion.AnimationsEnabled;

    /// <summary>重复调用不叠加订阅。</summary>
    internal void Start()
    {
        if (_active) return;
        _active = true;
        var lifetime = ++_lifetime;
        HomeMotion.PreferenceChanged += OnPreferenceChanged;
        _systemChanged = (_, _) => OnSystemPreferenceChanged(lifetime);
        try
        {
            SystemSettings.AnimationsEnabledChanged += _systemChanged;
            _observing = true;
        }
        catch (Exception)
        {
            // 平台拒绝观察时无法保证收到之后的「减少动画」通知：报未观察，属主停在静态那一档。
            _observing = false;
            try { SystemSettings.AnimationsEnabledChanged -= _systemChanged; }
            catch (Exception) { /* 残留的原生订阅由生命周期代次拒绝，不声称已释放。 */ }
        }
    }

    internal void Stop()
    {
        if (!_active) return;
        _active = false;
        _observing = false;
        ++_lifetime;
        HomeMotion.PreferenceChanged -= OnPreferenceChanged;
        var systemChanged = _systemChanged;
        _systemChanged = null;
        if (systemChanged is null) return;
        try { SystemSettings.AnimationsEnabledChanged -= systemChanged; }
        catch (Exception) { /* 代次已撤销，晚到或排队的旧通知不会再回调属主。 */ }
    }

    private void OnPreferenceChanged()
    {
        if (_active) _changed();
    }

    private void OnSystemPreferenceChanged(int lifetime)
    {
        if (!_active || lifetime != _lifetime) return;
        void ApplyCurrentPreference()
        {
            if (_active && lifetime == _lifetime) _changed();
        }
        if (_owner.DispatcherQueue.HasThreadAccess) ApplyCurrentPreference();
        else _owner.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.High, ApplyCurrentPreference);
    }
}
