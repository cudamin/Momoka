using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Momoka.Emby;
using Momoka.FnNas;
using Momoka.Shell.Services;

namespace Momoka.Shell.ViewModels;

/// <summary>两种管理员目录共用浏览与恢复。只有库文件视图读取所有条目，恢复目录只显示可进入的目录和已移除项。</summary>
public abstract partial class FnNasDirectoryViewModel : FnNasAdminViewModel
{
    private readonly List<string> _folders = [];
    private readonly HashSet<string> _restoring = new(StringComparer.Ordinal);
    private protected FnNasLibraryRemovalService? Service { get; private set; }
    private protected string LibraryGuid { get; private set; } = "";
    private protected abstract bool AllFiles { get; }
    public ObservableCollection<FnNasRemovedFile> Entries { get; } = [];
    public string? FolderGuid => _folders.LastOrDefault();
    [ObservableProperty] public partial string CurrentPath { get; set; } = "媒体库根目录";
    public bool CanGoBack => CanUse && _folders.Count > 0;
    public Visibility BackVisibility => Show(_folders.Count > 0);
    public Visibility EmptyVisibility => Show(IsReady && Entries.Count == 0);

    /// <summary>官方 depth 根目录为 1，下钻一层后为 2。</summary>
    public int Depth => _folders.Count + 1;

    internal void AttachDirectory(EmbySession session, string sourceKey, FnNasLibraryRemovalService service, string libraryGuid)
    {
        Service = service;
        LibraryGuid = libraryGuid;
        Attach(session, sourceKey);
    }

    protected override void ResetEditor()
    {
        _folders.Clear();
        _restoring.Clear();
        Entries.Clear();
        CurrentPath = "媒体库根目录";
        ClearSelection();
    }

    private protected virtual void ClearSelection() { }

    public override Task ReloadAsync() => RunAsync(AllFiles ? "读取库文件失败" : "读取已移除文件失败", ReadCurrentAsync);

    private protected Task ReadCurrentAsync(EmbySessionScope scope, CancellationToken token) =>
        ReadDirectoryAsync(scope, token, FolderGuid);

    internal Task OpenAsync(FnNasRemovedFile entry)
    {
        if (!CanUse || !entry.CanBrowse || !Entries.Contains(entry)) return Task.CompletedTask;
        return RunAsync("读取文件夹失败", (scope, token) =>
            ReadDirectoryAsync(scope, token, entry.Guid, () => _folders.Add(entry.Guid)));
    }

    internal Task BackAsync()
    {
        if (!CanGoBack) return Task.CompletedTask;
        var parent = _folders.Count > 1 ? _folders[^2] : null;
        return RunAsync("读取上级文件夹失败", (scope, token) =>
            ReadDirectoryAsync(scope, token, parent, () => _folders.RemoveAt(_folders.Count - 1)));
    }

    private async Task ReadDirectoryAsync(EmbySessionScope scope, CancellationToken token, string? folder, Action? navigate = null)
    {
        if (Service is null) return;
        var result = await Service.ReadDirectoryAsync(scope, LibraryGuid, folder, AllFiles, token).ConfigureAwait(true);
        if (!Current(token)) return;
        // 读失败或撤权时，保留原目录、选择和回退路径。成功才推进目录栈。
        navigate?.Invoke();
        Entries.Clear();
        foreach (var entry in result.Entries) Entries.Add(entry);
        CurrentPath = result.Path.Length > 0 ? result.Path : "媒体库根目录";
        ClearSelection();
        OnPropertyChanged(nameof(EmptyVisibility));
        if (navigate is not null) OnPropertyChanged(nameof(BackVisibility));
    }

    private protected Task RestoreAsync(FnNasRemovedFile entry)
    {
        if (!CanUse || !entry.CanRestore || !Entries.Contains(entry) || Service is null) return Task.CompletedTask;
        return RunAsync(AllFiles ? "重新加入媒体库失败" : "恢复已移除文件失败", async (scope, token) =>
        {
            if (!_restoring.Add(entry.Path)) return;
            try
            {
                await Service.RestoreAsync(scope, LibraryGuid, entry.Path, token).ConfigureAwait(true);
                // 服务层会过滤索引尚未更新的已确认行。离页时同样保留确认结果，不再发起刷新。
                Entries.Remove(entry);
                ClearSelection();
                OnPropertyChanged(nameof(EmptyVisibility));
                if (!Current(token)) return;
                try
                {
                    await ReadCurrentAsync(scope, token).ConfigureAwait(true);
                    if (!Current(token)) return;
                    if (AllFiles) Notify("已重新加入媒体库", "已提交恢复，请刷新等待索引更新。", InfoBarSeverity.Success);
                    else Notify("已提交恢复", "已恢复，请从媒体库重新打开；索引更新可能稍有延迟。", InfoBarSeverity.Success);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    if (Current(token)) Notify("已提交恢复，但刷新失败", Momoka.Diagnostics.Failure.Describe(error)
                        + "。可点刷新重新读取；恢复请求不会重复发送。", InfoBarSeverity.Warning);
                }
            }
            finally { _restoring.Remove(entry.Path); }
        });
    }

    protected override void ReadyChanged() => OnPropertyChanged(nameof(EmptyVisibility));

    protected override void BusyChanged()
    {
        base.BusyChanged();
        OnPropertyChanged(nameof(CanGoBack));
    }
}
