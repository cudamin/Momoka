using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Momoka.Emby;
using Momoka.FnNas;
using Momoka.Shell.Services;

namespace Momoka.Shell.ViewModels;

/// <summary>
/// 飞牛媒体库的库文件视图（官方 0.9.8 文件视图页 <c>fileViewAdmin/list</c>）。只展示管理员可见的完整行，
/// 进入文件夹用 breadcrumb 栈；行菜单的可见性按官方 <c>Fq</c>：已移除只有「重新加入媒体库」，
/// 其余按目录/刮削/深度给扫描、匹配、解除匹配与删除。
/// </summary>
public sealed partial class FnNasLibraryFilesViewModel : FnNasAdminViewModel
{
    private FnNasLibraryRemovalService? _service;
    private string _libraryGuid = "";
    private readonly Stack<(string? Guid, string Path)> _parents = new();
    public ObservableCollection<FnNasRemovedFile> Entries { get; } = [];
    public string LibraryName { get; private set; } = "";
    public string? FolderGuid { get; private set; }
    [ObservableProperty] public partial string CurrentPath { get; set; } = "媒体库根目录";
    public bool IsOtherLibrary { get; private set; }
    public bool CanGoBack => CanUse && _parents.Count > 0;
    public Visibility BackVisibility => Show(_parents.Count > 0);
    public Visibility EmptyVisibility => Show(IsReady && Entries.Count == 0);
    public string EmptyText => "此文件夹没有文件。";

    /// <summary>官方 <c>depth</c>：根目录为 1，下钻一层后为 2；只有 depth &gt; 1 才给删除入口。</summary>
    public int Depth => _parents.Count + 1;
    public bool CanDeleteRows => Depth > 1;

    internal void AttachFiles(EmbySession session, string sourceKey, FnNasLibraryRemovalService service,
        string libraryGuid, string libraryName, bool otherLibrary)
    {
        Attach(session, sourceKey);
        _service = service;
        _libraryGuid = libraryGuid;
        LibraryName = libraryName;
        IsOtherLibrary = otherLibrary;
    }

    protected override void ResetEditor()
    {
        Entries.Clear();
        FolderGuid = null;
        _parents.Clear();
    }

    public override Task ReloadAsync() => RunAsync("读取库文件失败", ReadCurrentAsync);

    private async Task ReadCurrentAsync(EmbySessionScope scope, CancellationToken token)
    {
        if (_service is null) return;
        var result = await _service.ReadAllAsync(scope, _libraryGuid, FolderGuid, token).ConfigureAwait(true);
        if (!Current(token)) return;
        ApplyDirectory(result);
    }

    private void ApplyDirectory(FnNasRemovedFileDirectory result)
    {
        Entries.Clear();
        foreach (var entry in result.Entries) Entries.Add(entry);
        CurrentPath = result.Path.Length > 0 ? result.Path : "媒体库根目录";
        OnPropertyChanged(nameof(EmptyVisibility));
        BusyChanged();
    }

    internal Task OpenAsync(FnNasRemovedFile entry)
    {
        if (!CanUse || !Entries.Contains(entry) || !entry.CanBrowse) return Task.CompletedTask;
        return RunAsync("读取文件夹失败", async (scope, token) =>
        {
            if (_service is null) return;
            var result = await _service.ReadAllAsync(scope, _libraryGuid, entry.Guid, token).ConfigureAwait(true);
            if (!Current(token)) return;
            _parents.Push((FolderGuid, CurrentPath));
            FolderGuid = entry.Guid;
            ApplyDirectory(result);
            OnPropertyChanged(nameof(BackVisibility));
            OnPropertyChanged(nameof(Depth));
            OnPropertyChanged(nameof(CanDeleteRows));
        });
    }

    internal Task BackAsync()
    {
        if (!CanGoBack || !_parents.TryPeek(out var parent)) return Task.CompletedTask;
        return RunAsync("读取上级文件夹失败", async (scope, token) =>
        {
            if (_service is null) return;
            var result = await _service.ReadAllAsync(scope, _libraryGuid, parent.Guid, token).ConfigureAwait(true);
            if (!Current(token)) return;
            _parents.Pop();
            FolderGuid = parent.Guid;
            ApplyDirectory(result);
            OnPropertyChanged(nameof(BackVisibility));
            OnPropertyChanged(nameof(Depth));
            OnPropertyChanged(nameof(CanDeleteRows));
        });
    }

    public bool CanRestoreRow(FnNasRemovedFile entry) => CanUse && entry.CanRestore;

    public bool CanScanRow(FnNasRemovedFile entry) => CanUse && !entry.Blacked && entry.IsFolder;

    public bool CanRescrapRow(FnNasRemovedFile entry) =>
        CanUse && !entry.Blacked && !IsOtherLibrary && !entry.IsFolder && entry.Guid.Length > 0;

    public bool CanUnscrapRow(FnNasRemovedFile entry) =>
        CanUse && !entry.Blacked && entry.IsScraped && entry.Guid.Length > 0 && entry.MediaGuid.Length > 0;

    public bool CanDeleteRow(FnNasRemovedFile entry) =>
        CanUse && !entry.Blacked && CanDeleteRows && entry.Guid.Length > 0;

    internal Task ReAddAsync(FnNasRemovedFile entry)
    {
        if (!CanRestoreRow(entry) || !Entries.Contains(entry)) return Task.CompletedTask;
        return RunAsync("重新加入媒体库失败", async (scope, token) =>
        {
            if (_service is null) return;
            await _service.RestoreAsync(scope, _libraryGuid, entry.Path, token).ConfigureAwait(true);
            Entries.Remove(entry);
            OnPropertyChanged(nameof(EmptyVisibility));
            if (!Current(token)) return;
            try
            {
                await ReadCurrentAsync(scope, token).ConfigureAwait(true);
                if (Current(token)) Notify("已重新加入媒体库", "已提交恢复，请刷新等待索引更新。", InfoBarSeverity.Success);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                if (Current(token)) Notify("已提交恢复，但刷新失败", Momoka.Diagnostics.Failure.Describe(error)
                    + "。可点刷新重新读取；恢复请求不会重复发送。", InfoBarSeverity.Warning);
            }
        });
    }

    internal Task ScanAsync(FnNasRemovedFile entry)
    {
        if (!CanScanRow(entry) || !Entries.Contains(entry)) return Task.CompletedTask;
        return RunAsync("扫描文件失败", async (scope, token) =>
        {
            if (_service is null) return;
            await _service.ScanFileAsync(scope, _libraryGuid, entry.Path, token).ConfigureAwait(true);
            if (Current(token)) Notify("已提交扫描", $"已提交扫描「{entry.Name}」，服务器在后台处理", InfoBarSeverity.Success);
        });
    }

    internal Task UnscrapAsync(FnNasRemovedFile entry)
    {
        if (!CanUnscrapRow(entry) || !Entries.Contains(entry)) return Task.CompletedTask;
        return RunAsync("解除匹配失败", async (scope, token) =>
        {
            if (_service is null) return;
            await _service.UnscrapFileAsync(scope, entry.Guid, entry.MediaGuid, token).ConfigureAwait(true);
            if (Current(token)) Notify("已解除匹配", $"已解除「{entry.Name}」的匹配", InfoBarSeverity.Success);
            await ReloadAfterWriteAsync(scope, token).ConfigureAwait(true);
        });
    }

    internal Task DeleteAsync(FnNasRemovedFile entry, bool confirmed)
    {
        if (!confirmed || !CanDeleteRow(entry) || !Entries.Contains(entry)) return Task.CompletedTask;
        return RunAsync("删除文件失败", async (scope, token) =>
        {
            if (_service is null) return;
            await _service.DeleteFileAsync(scope, entry.Guid, entry.MediaGuid, true, token).ConfigureAwait(true);
            Entries.Remove(entry);
            OnPropertyChanged(nameof(EmptyVisibility));
            if (Current(token)) Notify("已删除文件", $"已从服务器磁盘删除「{entry.Name}」", InfoBarSeverity.Success);
            await ReloadAfterWriteAsync(scope, token).ConfigureAwait(true);
        });
    }

    internal Task RescrapAsync(FnNasRemovedFile entry, FnNasScrapResult result)
    {
        if (!CanRescrapRow(entry) || result.SourceId.Length == 0) return Task.CompletedTask;
        return RunAsync("手动匹配失败", async (scope, token) =>
        {
            if (_service is null) return;
            var body = FnNasItemActions.FileRescrap(entry.Guid, result, entry.MediaGuid, entry.SeasonNumber, entry.EpisodeNumber);
            await _service.RescrapFileAsync(scope, body, token).ConfigureAwait(true);
            if (Current(token)) Notify("已提交手动匹配", $"已提交「{entry.Name}」的手动匹配，服务器在后台处理", InfoBarSeverity.Success);
            await ReloadAfterWriteAsync(scope, token).ConfigureAwait(true);
        });
    }

    private async Task ReloadAfterWriteAsync(EmbySessionScope scope, CancellationToken token)
    {
        if (!Current(token)) return;
        try
        {
            await ReadCurrentAsync(scope, token).ConfigureAwait(true);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            if (Current(token)) Notify("写入已提交，但刷新失败", Momoka.Diagnostics.Failure.Describe(error)
                + "。可点刷新重新读取；写入不会重复发送。", InfoBarSeverity.Warning);
        }
    }

    protected override void ReadyChanged() => OnPropertyChanged(nameof(EmptyVisibility));

    protected override void BusyChanged()
    {
        base.BusyChanged();
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(Depth));
        OnPropertyChanged(nameof(CanDeleteRows));
    }
}
