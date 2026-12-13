using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Momoka.Shell.Views;

public sealed partial class StartupIconView : UserControl
{
    public StartupIconView()
    {
        InitializeComponent();
        ThemeHost.Register(this);
    }

    internal BitmapImage Source => (BitmapImage)Mark.Source;

    internal async Task<bool> WaitForFrameAsync()
    {
        var frame = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnRendered(object? sender, RenderedEventArgs args)
        {
            if (Mark.IsLoaded && Mark.ActualWidth > 0 && Source.PixelWidth > 0)
                frame.TrySetResult(true);
        }

        void OnFailed(object sender, ExceptionRoutedEventArgs args) => frame.TrySetResult(false);
        void OnUnloaded(object sender, RoutedEventArgs args) => frame.TrySetResult(false);

        CompositionTarget.Rendered += OnRendered;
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
            CompositionTarget.Rendered -= OnRendered;
            Mark.ImageFailed -= OnFailed;
            Unloaded -= OnUnloaded;
        }
    }
}
