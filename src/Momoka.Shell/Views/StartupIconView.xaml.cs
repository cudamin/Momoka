using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Momoka.Shell.Views;

public sealed partial class StartupIconView : UserControl
{
    private bool _opened;

    public StartupIconView() : this(null) { }

    internal StartupIconView(BitmapImage? icon)
    {
        InitializeComponent();
        // 独立首帧才需要登记主题根并等待解码。外壳里的同款视图继承主题，直接接手图源。
        if (icon is null)
        {
            ThemeHost.Register(this);
            Mark.ImageOpened += OnOpened;
            icon = new BitmapImage(new Uri("ms-appx:///app-icon.png"));
        }
        Mark.Source = icon;
    }

    internal BitmapImage Source => (BitmapImage)Mark.Source;

    private void OnOpened(object sender, RoutedEventArgs args) => _opened = true;

    internal async Task<bool> WaitForFrameAsync()
    {
        var frame = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        // 读出尺寸时仍可能只有底色。图标打开后跨过一次绘制，再把 UI 线程交给外壳。
        // 静态画面不会持续触发 Rendered，Rendering 则在订阅期间每帧都会回调。
        var drawing = false;
        void OnRendering(object? sender, object args)
        {
            if (!_opened || !Mark.IsLoaded || Mark.ActualWidth <= 0) return;
            if (drawing) frame.TrySetResult(true);
            drawing = true;
        }

        void OnFailed(object sender, ExceptionRoutedEventArgs args) => frame.TrySetResult(false);
        void OnUnloaded(object sender, RoutedEventArgs args) => frame.TrySetResult(false);

        CompositionTarget.Rendering += OnRendering;
        Mark.ImageFailed += OnFailed;
        Unloaded += OnUnloaded;
        try
        {
            // 最小化或被遮挡时可能收不到提交事件。正常路径首帧即继续，不规定展示时长。
            return await frame.Task.WaitAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(true);
        }
        catch (TimeoutException) { return false; }
        finally
        {
            CompositionTarget.Rendering -= OnRendering;
            Mark.ImageOpened -= OnOpened;
            Mark.ImageFailed -= OnFailed;
            Unloaded -= OnUnloaded;
        }
    }
}
