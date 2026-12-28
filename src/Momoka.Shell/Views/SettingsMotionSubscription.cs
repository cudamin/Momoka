using Windows.UI.ViewManagement;

namespace Momoka.Shell.Views;

/// <summary>设置列表可随缓存窗口反复挂载。系统拒绝观察时仍允许静态增删和排序。</summary>
internal sealed class SettingsMotionSubscription
{
    private readonly UISettings _settings = new();
    private Registration? _registration;

    // 每次挂载拥有独立的回调。退订失败时也要断开对原列表的引用。
    private sealed class Registration
    {
        internal volatile Action<UISettings>? Callback;
        internal void OnChanged(UISettings sender, UISettingsAnimationsEnabledChangedEventArgs args) => Callback?.Invoke(sender);
    }

    internal bool IsWatching => _registration?.Callback is not null;

    internal void Start(Action<UISettings> changed)
    {
        if (IsWatching) return;
        Stop();
        if (_registration is not null) return; // 旧订阅尚未确认移除，不能叠加新监听。
        _registration = new Registration();
        try
        {
            _settings.AnimationsEnabledChanged += _registration.OnChanged;
            _registration.Callback = changed;
        }
        catch (Exception)
        {
            Stop(); // 注册可能已部分生效。
        }
    }

    internal void Stop()
    {
        if (_registration is null) return;
        _registration.Callback = null;
        try
        {
            _settings.AnimationsEnabledChanged -= _registration.OnChanged;
            _registration = null;
        }
        catch (Exception)
        {
            // 原生退订结果未知。保留已失效的句柄，下次挂载前重试。
        }
    }
}
