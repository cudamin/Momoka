using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Windows.Foundation;
using Windows.UI.ViewManagement;

namespace Momoka.Shell.Views;

/// <summary>
/// 从 <see cref="Start"/> 到 <see cref="Stop"/>，在属主的 UI 线程上通知应用动画档位和 Windows 动画许可的变化。
/// <para>
/// 系统通知可以跨线程排队。停止时断开旧代对属主的引用，重启后旧通知无效。
/// 系统订阅未确认可用时，<see cref="AnimationsEnabled"/> 返回假，属主保持静止。
/// </para>
/// </summary>
internal sealed class MotionPreferenceWatch
{
    private static readonly UISettings SystemSettings = new();
    private readonly DependencyObject _owner;
    private readonly Action _changed;
    private TypedEventHandler<UISettings, UISettingsAnimationsEnabledChangedEventArgs>? _systemChanged;
    private volatile WatchLifetime? _lifetime;
    private bool _started;

    // 每次挂载单独计数，旧通知尚未出队也不会推迟新一代的前台恢复。
    private sealed class WatchLifetime
    {
        internal volatile MotionPreferenceWatch? Watch;
        internal int QueuedChanges;
        internal bool ApplyingDisable;
        internal void OnChanged(UISettings sender, UISettingsAnimationsEnabledChangedEventArgs args) =>
            Watch?.OnSystemPreferenceChanged(this);
    }

    internal MotionPreferenceWatch(DependencyObject owner, Action changed)
    {
        _owner = owner;
        _changed = changed;
    }

    /// <summary>正在观察、系统订阅成功，且应用与 Windows 两个开关都开着。</summary>
    internal bool AnimationsEnabled => _lifetime is { Watch: not null, ApplyingDisable: false } && HomeMotion.AnimationsEnabled;

    /// <summary>当前观察期间的系统通知仍未处理完，新输入可据此决定是否更换订阅。</summary>
    internal bool HasQueuedChanges => _lifetime is { Watch: not null } lifetime && Volatile.Read(ref lifetime.QueuedChanges) != 0;

    /// <summary>重复调用不叠加订阅。</summary>
    internal void Start()
    {
        if (_started) return;
        _started = true;
        HomeMotion.LevelChanged += OnPreferenceChanged;
        StopSystemWatch();
        if (_lifetime is not null) return; // 原生退订仍未确认，不能叠加监听。
        var lifetime = _lifetime = new WatchLifetime();
        _systemChanged = lifetime.OnChanged;
        try
        {
            SystemSettings.AnimationsEnabledChanged += _systemChanged;
            lifetime.Watch = this;
        }
        catch (Exception)
        {
            StopSystemWatch(); // 注册可能部分生效，仍保留应用档位通知。
        }
    }

    internal void Stop()
    {
        if (_started)
        {
            _started = false;
            HomeMotion.LevelChanged -= OnPreferenceChanged;
        }
        StopSystemWatch();
    }

    private void StopSystemWatch()
    {
        if (_lifetime is not { } lifetime) return;
        lifetime.Watch = null;
        try
        {
            SystemSettings.AnimationsEnabledChanged -= _systemChanged;
            _systemChanged = null;
            _lifetime = null;
        }
        catch (Exception)
        {
            // 原生结果未知，只保留失效代次，下一次停止或挂载时重试退订。
        }
    }

    private void OnPreferenceChanged()
    {
        if (_started) _changed();
    }

    private void OnSystemPreferenceChanged(WatchLifetime lifetime)
    {
        if (lifetime != _lifetime) return;
        var enabled = SystemSettings.AnimationsEnabled;
        var queue = _owner.DispatcherQueue;
        // 关闭立即落定。若后台的关闭还在排队，前台收到的重新开启也按原顺序交给属主。
        if (queue.HasThreadAccess && (!enabled || Volatile.Read(ref lifetime.QueuedChanges) == 0))
        {
            _changed();
            return;
        }

        Interlocked.Increment(ref lifetime.QueuedChanges);
        if (!queue.TryEnqueue(DispatcherQueuePriority.High, ApplyChange)) Interlocked.Decrement(ref lifetime.QueuedChanges);

        void ApplyChange()
        {
            try
            {
                // 排队委托只持有代次。即使一直没有出队，停止后也不能持有控件。
                if (lifetime.Watch is not { } watch) return;
                // 此次关闭只约束原有观察者。属主在回调中重启时，新一代直接读取当前偏好。
                lifetime.ApplyingDisable = !enabled;
                watch._changed();
            }
            finally
            {
                lifetime.ApplyingDisable = false;
                Interlocked.Decrement(ref lifetime.QueuedChanges);
            }
        }
    }
}
