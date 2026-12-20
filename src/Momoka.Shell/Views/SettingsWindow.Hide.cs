namespace Momoka.Shell.Views;

internal sealed partial class SettingsWindow
{
    internal void Hide()
    {
        if (!_open) return;

        _open = false;
        // 退出置顶带排在隐藏之前：先隐藏再退出，最后一帧还会压在画面上一会儿；而留着不退出，这扇窗收起来
        // 之后会一直挂在下一次切过去的应用上面 —— 那不是用户要的「显示在画面最前方」。
        if (_abovePlayer)
        {
            _abovePlayer = false;
            ApplyBand();
        }
        PauseSystemAppearance();
        Page?.ReleaseHosted();
        _window.AppWindow.Hide();
        // 收起来之后再换底材：先恢复会在最后一帧闪一下 Mica。窗口在屏上时这一档由页面的分类通知管，
        // 这里只保证收起后不把「网页控制台」的档位带到下一次打开。
        SetMicaSuspended(false);
        Hidden?.Invoke();
    }
}
