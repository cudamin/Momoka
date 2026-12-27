using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

/// <summary>
/// 同一发布在其它站点的清单（网页端 TorrentMoreSourcesDialog）。每一行指向那一站真实的
/// <see cref="MoviePilotResourceRow"/>，下载仍走原卡片的确认与防重，不另造候选。
/// </summary>
public sealed partial class MoviePilotMoreSourcesDialog : ContentDialog
{
    private MoviePilotResourceRow? _pendingDownload;

    internal MoviePilotResourceInput CardActions { get; }
    public IReadOnlyList<MoviePilotResourceRow> Rows { get; }

    public MoviePilotMoreSourcesDialog(IReadOnlyList<MoviePilotResourceRow> rows)
    {
        Rows = rows;
        InitializeComponent();
        CardActions = new MoviePilotResourceInput(SourceList);
        Closed += (_, _) =>
        {
            var row = _pendingDownload;
            _pendingDownload = null;
            if (row is null) return;
            // 同一时刻只能开一层 ContentDialog：等本层关完，再让那一行打开下载确认。
            DispatcherQueue.TryEnqueue(() =>
            {
                if (row.DownloadCommand.CanExecute(null)) row.DownloadCommand.Execute(null);
            });
        };
    }

    /// <summary>选中这一站的资源；返回 false 表示这一行没有可执行的下载入口。</summary>
    internal bool ChooseSource(MoviePilotResourceRow row)
    {
        if (CardActions.Consume(row) || !Rows.Contains(row) || !row.DownloadCommand.CanExecute(null)) return false;
        _pendingDownload = row;
        Hide();
        return true;
    }

    private void OnSourceClick(object sender, ItemClickEventArgs args)
    {
        if (args.ClickedItem is MoviePilotResourceRow row) ChooseSource(row);
    }

    private void OnClose(object sender, RoutedEventArgs args) => Hide();
}
