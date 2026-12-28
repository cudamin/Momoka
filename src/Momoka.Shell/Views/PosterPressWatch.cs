using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace Momoka.Shell.Views;

/// <summary>按压时钟结束后，手指仍可能按住。只在缩放尚未释放期间接续偏好监听，不再启动动画。</summary>
internal sealed class PosterPressWatch
{
    private readonly MotionPreferenceWatch _preferences;
    private readonly CompositeTransform _transform;

    internal PosterPressWatch(FrameworkElement owner, CompositeTransform transform)
    {
        _transform = transform;
        _preferences = new MotionPreferenceWatch(owner, Check);
    }

    internal void Start()
    {
        _preferences.Start();
        Check();
    }

    internal void Stop() => _preferences.Stop();

    private void Check()
    {
        // 只归还几何尺寸。按钮仍按住，遮罩、命中与预览抑制状态均由原来的指针流程管理。
        if (_preferences.AnimationsEnabled) return;
        Stop();
        _transform.ScaleX = _transform.ScaleY = 1;
    }
}
