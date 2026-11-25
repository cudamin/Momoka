using CommunityToolkit.Mvvm.ComponentModel;
using Momoka.Configuration;
using Momoka.Shell.Localization;

namespace Momoka.Shell.ViewModels;

/// <summary>目录列表里的一行：一个目录就是一个本地媒体库，保存时才要求名称和目录同时有效。</summary>
public sealed partial class LocalMediaLibraryRow : ObservableObject
{
    public LocalMediaLibraryRow(LocalMediaLibrarySettings settings, string status, bool persisted)
    {
        Id = settings.Id;
        Name = settings.Name;
        Directory = settings.SourceDirectory;
        ContentTypeIndex = !persisted ? -1 : settings.ContentType switch
        {
            LocalMediaLibraryType.Movies => 0,
            LocalMediaLibraryType.Series => 1,
            LocalMediaLibraryType.Mixed => 2,
            _ => -1
        };
        Recursive = settings.Recursive;
        MonitorEnabled = settings.MonitorEnabled;
        Status = status;
        Saved = persisted;
    }

    public string Id { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    public partial string Name { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    public partial string Directory { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    public partial int ContentTypeIndex { get; set; } = -1;

    [ObservableProperty]
    public partial bool Recursive { get; set; } = true;

    [ObservableProperty]
    public partial bool MonitorEnabled { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRemove))]
    [NotifyPropertyChangedFor(nameof(SaveLabel))]
    public partial bool Saved { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    [NotifyPropertyChangedFor(nameof(CanRemove))]
    [NotifyPropertyChangedFor(nameof(Editable))]
    public partial bool Busy { get; set; }

    [ObservableProperty]
    public partial string Status { get; set; } = "";

    public bool Editable => !Busy;
    public bool CanSave => !Busy && ContentTypeIndex is >= 0 and <= 2
        && !string.IsNullOrWhiteSpace(Name) && !string.IsNullOrWhiteSpace(Directory);
    public bool CanRemove => !Busy;
    public string SaveLabel => Saved ? "保存" : "添加";

    public LocalMediaLibrarySettings ToSettings() => new()
    {
        Id = Id,
        Name = Name.Trim(),
        SourceDirectory = Directory.Trim(),
        ContentType = ContentTypeIndex switch
        {
            0 => LocalMediaLibraryType.Movies,
            1 => LocalMediaLibraryType.Series,
            2 => LocalMediaLibraryType.Mixed,
            _ => throw new InvalidOperationException(UiText.Translate("请选择电影、电视剧或混合内容。"))
        },
        Recursive = Recursive,
        MonitorEnabled = MonitorEnabled
    };

    public void MarkSaved(string status)
    {
        Saved = true;
        Status = status;
    }
}
