using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Diagnostics;
using Momoka.MoviePilot;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

public sealed partial class MoviePilotDownloadDialog : ContentDialog
{
    public MoviePilotDownloadViewModel ViewModel { get; } = new();
    public MoviePilotDownloadDialog() => InitializeComponent();

    private void OnDismiss(object sender, RoutedEventArgs args) => Hide();

    private async void OnMediaSelected(object sender, ItemClickEventArgs args)
    {
        if (args.ClickedItem is MoviePilotMedia media) await ViewModel.SelectMatchAsync(media);
    }

    private void OnBodySizeChanged(object sender, SizeChangedEventArgs args)
    {
        var narrow = args.NewSize.Width < 360;
        DownloadTitle.Width = args.NewSize.Width;
        Place(DownloadPath, DestinationGrid);
        Place(DownloadMediaSource, IdentityGrid);
        void Place(FrameworkElement field, Grid grid)
        {
            grid.ColumnDefinitions[1].Width = narrow ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
            Grid.SetColumn(field, narrow ? 0 : 1);
            Grid.SetRow(field, narrow ? 1 : 0);
        }
    }

    internal static async Task<MoviePilotDownloadSubmission?> ShowAsync(FrameworkElement owner, MoviePilotService service,
        MoviePilotResource resource, CancellationToken token)
    {
        if (owner.XamlRoot is not { } root || token.IsCancellationRequested) return null;
        var dialog = new MoviePilotDownloadDialog
        {
            XamlRoot = root,
            RequestedTheme = ThemeHost.Current.IsDark ? ElementTheme.Dark : ElementTheme.Light
        };
        dialog.ViewModel.Attach(service, resource);
        Exception? error = null;
        var submitted = false;
        // 提交期间不给关：请求可能已经到了服务器，这时收起只会让人以为没提交、回头再点一次。
        dialog.Closing += (_, args) => { if (dialog.ViewModel.Submitting) args.Cancel = true; };
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            // 先留住弹窗，让「正在添加下载」转完；提交有结果（成功或失败）后自己收起。
            args.Cancel = true;
            if (!dialog.ViewModel.CanSubmit) return;
            try
            {
                dialog.ViewModel.SavePath = dialog.DownloadPath.Text;
                submitted = true;
                error = await dialog.ViewModel.SubmitAsync(token);
                dialog.Hide();
            }
            catch (Exception failure)
            {
                // SubmitAsync 已把提交异常带回；这里只兜底收起动作本身，不让它落到未处理异常。
                Log.Warn("moviepilot", "提交下载后收起下载选项失败", failure);
            }
        };
        using var registration = token.Register(() => owner.DispatcherQueue.TryEnqueue(() =>
        {
            dialog.ViewModel.Cancel();
            dialog.Hide();
        }));
        try
        {
            _ = dialog.ViewModel.ReloadAsync();
            await MoviePilotDialog.ShowAsync(dialog, service);
            return submitted && !token.IsCancellationRequested
                ? new MoviePilotDownloadSubmission(dialog.ViewModel.Options, error) : null;
        }
        catch (Exception error2)
        {
            Log.Warn("moviepilot", "无法显示下载选项", error2);
            return null;
        }
        finally { dialog.ViewModel.Cancel(); }
    }
}
