using Momoka.Diagnostics;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

public sealed partial class MusicVolumePanel : UserControl
{
    public MusicPlaybackViewModel ViewModel { get; private set; } = null!;
    public MusicControlIcons Icons { get; } = new();

    public MusicVolumePanel() => InitializeComponent();

    internal void Attach(MusicPlaybackViewModel viewModel)
    {
        ViewModel = viewModel;
        Bindings.Update();
    }

    private async void OnMute(object sender, RoutedEventArgs args)
    {
        try { await ViewModel.ToggleMuteAsync(); }
        catch (Exception error) { Log.Warn("音乐", "切换静音失败", error); }
    }

    private async void OnVolume(object sender, RangeBaseValueChangedEventArgs args)
    {
        if (ViewModel is null || Math.Abs(args.NewValue - ViewModel.Volume) <= 0.1) return;
        try { await ViewModel.SetVolumeAsync(args.NewValue); }
        catch (Exception error) { Log.Warn("音乐", "调整音量失败", error); }
    }

    private async void OnWheel(object sender, PointerRoutedEventArgs args)
    {
        if (ViewModel is null || args.Handled) return;
        var properties = args.GetCurrentPoint(this).Properties;
        if (MusicVolumeWheel.Step(properties.MouseWheelDelta, properties.IsHorizontalMouseWheel) is not { } step) return;
        args.Handled = true;
        try { await ViewModel.StepVolumeAsync(step); }
        catch (Exception error) { Log.Warn("音乐", "音量条滚轮调整音量失败", error); }
    }
}

/// <summary>音量条里的滑杆不自行消费滚轮；整条音量面板统一换算音量步长，避免滑杆与滚轮各调一次。</summary>
public sealed class MusicVolumeSlider : Slider
{
    protected override void OnPointerWheelChanged(PointerRoutedEventArgs e)
    {
    }
}
