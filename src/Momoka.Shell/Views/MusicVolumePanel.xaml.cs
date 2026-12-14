using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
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
}
