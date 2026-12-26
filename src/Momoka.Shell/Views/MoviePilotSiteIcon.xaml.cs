using Momoka.MoviePilot;
using Momoka.Shell.Media;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

public sealed partial class MoviePilotSiteIcon : UserControl
{
    public static readonly DependencyProperty RowProperty = DependencyProperty.Register(
        nameof(Row), typeof(MoviePilotResourceRow), typeof(MoviePilotSiteIcon), new PropertyMetadata(null, OnRowChanged));
    // 行样式由使用图标的模板解析。这里创建子树时还未接入列表，无法查到宿主的局部主题字典。
    public static readonly DependencyProperty InitialStyleProperty = DependencyProperty.Register(
        nameof(InitialStyle), typeof(Style), typeof(MoviePilotSiteIcon), new PropertyMetadata(null));
    private CancellationTokenSource? _load;

    public Style? InitialStyle
    {
        get => (Style?)GetValue(InitialStyleProperty);
        set => SetValue(InitialStyleProperty, value);
    }

    public MoviePilotResourceRow? Row
    {
        get => (MoviePilotResourceRow?)GetValue(RowProperty);
        set => SetValue(RowProperty, value);
    }

    public MoviePilotSiteIcon()
    {
        InitializeComponent();
        Loaded += (_, _) => BeginLoad();
        Unloaded += (_, _) => CancelLoad();
    }

    private static void OnRowChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args) =>
        ((MoviePilotSiteIcon)sender).BeginLoad();

    private void CancelLoad()
    {
        var previous = _load;
        _load = null;
        previous?.Cancel();
        previous?.Dispose();
        Icon.Source = null;
        Initial.Visibility = Visibility.Visible;
    }

    private void BeginLoad()
    {
        CancelLoad();
        Initial.Text = Row?.SiteInitial ?? "?";
        if (!IsLoaded || Row is not { } row) return;
        var source = _load = new();
        _ = LoadAsync(row, source.Token);
    }

    private async Task LoadAsync(MoviePilotResourceRow row, CancellationToken token)
    {
        try
        {
            var bytes = await row.FetchSiteIconAsync(token).ConfigureAwait(true);
            token.ThrowIfCancellationRequested();
            var bitmap = await PosterLoader.DecodeAsync(bytes, 32).ConfigureAwait(true);
            await row.ValidateSiteIconAsync(token).ConfigureAwait(true);
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(Row, row) || !IsLoaded || bitmap is null) return;
            Icon.Source = bitmap;
            Initial.Visibility = Visibility.Collapsed;
        }
        catch (Exception error) when (error is OperationCanceledException or MoviePilotException or IOException
            or HttpRequestException or ArgumentException or System.Runtime.InteropServices.COMException)
        {
            // 图标不可用或容器已回收时保留站点首字，不影响资源列表。
        }
    }
}
