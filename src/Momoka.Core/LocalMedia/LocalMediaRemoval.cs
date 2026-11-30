namespace Momoka.LocalMedia;

/// <summary>作品卡操作整个作品；剧集分类中的单集卡只操作明确选择的一集。</summary>
public enum LocalMediaRemovalScope { Work, Episode }

/// <summary>一次用户确认的本地媒体库移出或删除请求。</summary>
public sealed class LocalMediaRemovalRequest
{
    internal LocalMediaRemovalRequest(string libraryId, IReadOnlyList<LocalMediaLibraryEntry> entries,
        IReadOnlyList<LocalMediaRemovalSnapshot> snapshots, bool deleteSourceFiles = false,
        LocalMediaRemovalScope scope = LocalMediaRemovalScope.Work)
    {
        LibraryId = libraryId;
        Entries = Array.AsReadOnly(entries.ToArray());
        Snapshots = snapshots;
        DeleteSourceFiles = deleteSourceFiles;
        Scope = scope;
    }

    public string LibraryId { get; }
    public IReadOnlyList<LocalMediaLibraryEntry> Entries { get; }
    /// <summary>为 true 时，确认动作会永久删除源视频文件；元数据文件仍保留。</summary>
    public bool DeleteSourceFiles { get; }
    public LocalMediaRemovalScope Scope { get; }
    internal IReadOnlyList<LocalMediaRemovalSnapshot> Snapshots { get; }
}

public sealed record LocalMediaRemovalItemResult(string EntryId, string SourcePath, bool Removed, string Message);

public sealed record LocalMediaRemovalResult(IReadOnlyList<LocalMediaRemovalItemResult> Items)
{
    public int RemovedCount => Items.Count(item => item.Removed);
    public int FailureCount => Items.Count(item => !item.Removed);
    public bool Success => FailureCount == 0;
}

public sealed record LocalMediaFileDeletionItemResult(string EntryId, string SourcePath, bool FileDeleted,
    bool IndexUpdated, string Message);

public sealed record LocalMediaFileDeletionResult(IReadOnlyList<LocalMediaFileDeletionItemResult> Items)
{
    public int DeletedCount => Items.Count(item => item.FileDeleted);
    public int FailureCount => Items.Count(item => !item.FileDeleted || !item.IndexUpdated);
    public bool Success => FailureCount == 0;
}

internal sealed record LocalMediaRemovalSnapshot(string EntryId, string SourcePath, string RootPath,
    LocalMediaFileIdentity? FileIdentity)
{
    internal LocalMediaRemovalSnapshot(string entryId, string sourcePath, string rootPath)
        : this(entryId, sourcePath, rootPath, null) { }
}
