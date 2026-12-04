using CommunityToolkit.Mvvm.ComponentModel;
using Momoka.LocalMedia;
using Momoka.MoviePilot;

namespace Momoka.Shell.ViewModels;

public sealed partial class LocalMediaRow(LocalMediaSource source, string libraryId, string libraryName) : ObservableObject
{
    public LocalMediaSource Source { get; } = source;
    public string LibraryId { get; } = libraryId;
    public string LibraryName { get; } = libraryName;
    public string SourcePath => Source.Path;
    public string FileName => Path.GetFileName(Source.Path);
    internal LocalMediaPlan? Plan { get; set; }
    internal int ScanOrder { get; init; }
    internal bool ImportSucceeded { get; set; }
    internal bool NeedsAttention => !Ready && !ImportSucceeded;
    internal string ConnectionStamp { get; set; } = "";
    internal MoviePilotLocalParsedMetadata? ParsedMetadata { get; set; }
    private bool _attempted;
    internal bool Attempted
    {
        get => _attempted;
        set
        {
            _attempted = value;
            OnPropertyChanged(nameof(CanRetry));
            OnPropertyChanged(nameof(CanRetryNow));
        }
    }
    [ObservableProperty] public partial bool Selected { get; set; }
    [ObservableProperty] public partial string Recognized { get; set; } = "等待识别";
    [ObservableProperty] public partial string VideoPath { get; set; } = "";
    [ObservableProperty] public partial string Status { get; set; } = "";
    [ObservableProperty] public partial string ResultDetails { get; set; } = "";
    public IReadOnlyList<LocalMediaItemResult> Results { get; internal set; } = [];
    [ObservableProperty] public partial bool Ready { get; set; }
    [ObservableProperty] public partial bool RetryAvailable { get; set; }
    public bool CanRetry => RetryAvailable && !Attempted;
    private bool _pageEditable = true;
    internal bool PageEditable
    {
        get => _pageEditable;
        set { _pageEditable = value; OnPropertyChanged(nameof(CanRetryNow)); }
    }
    public bool CanRetryNow => PageEditable && CanRetry;
    partial void OnRetryAvailableChanged(bool value)
    {
        OnPropertyChanged(nameof(CanRetry));
        OnPropertyChanged(nameof(CanRetryNow));
    }
}

public sealed record LocalMediaCandidate(string Label, string Id, bool Series)
{
    internal MoviePilotMedia? MoviePilot { get; init; }
}
