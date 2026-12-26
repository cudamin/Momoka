using Microsoft.UI.Xaml;

namespace Momoka.Shell.Views;

public sealed partial class MusicPlayerPage
{
    private MusicSeekInput? _seekInput;

    private bool AcceptsInput => _attached && IsHitTestVisible && Visibility == Visibility.Visible;

    private void BeginInput()
    {
        IsHitTestVisible = IsTabStop = true;
        Visibility = Visibility.Visible;
    }

    // 退场时画面还在，但底栏已经接手焦点和指针。不要用 IsEnabled 让整页先闪一下禁用色。
    private void EndInput()
    {
        IsHitTestVisible = IsTabStop = false;
        _seekInput?.Cancel();
        VolumeToolTip.IsOpen = false;
        VolumeButton.Flyout?.Hide();
        QueueButton.Flyout?.Hide();
        MoreButton.Flyout?.Hide();
    }

    private async void OnPlay(object sender, RoutedEventArgs args) { if (AcceptsInput) await ViewModel.TogglePauseAsync(); }

    private void AttachSeekInput() => _seekInput ??= new MusicSeekInput(this, SeekSlider, () => _attached ? ViewModel : null);
}
