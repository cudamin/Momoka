using Momoka.Emby;
using Momoka.FnNas;
using Momoka.Shell.Services;

namespace Momoka.Shell.ViewModels;

/// <summary>
/// 飞牛媒体库的库文件视图（官方 0.9.8 文件视图页 <c>fileViewAdmin/list</c>）。只展示管理员可见的完整行，
/// 进入文件夹用 breadcrumb 栈；行菜单的可见性按官方 <c>Fq</c>：已移除只有「重新加入媒体库」，
/// 其余按目录/刮削/深度给扫描、匹配、解除匹配与删除。
/// </summary>
public sealed class FnNasLibraryFilesViewModel : FnNasDirectoryViewModel
{
    private protected override bool AllFiles => true;
    public bool IsOtherLibrary { get; private set; }
    public bool CanDeleteRows => Depth > 1;
    public string EmptyText => "此文件夹没有文件。";

    internal void AttachFiles(EmbySession session, string sourceKey, FnNasLibraryRemovalService service,
        string libraryGuid, bool otherLibrary)
    {
        IsOtherLibrary = otherLibrary;
        AttachDirectory(session, sourceKey, service, libraryGuid);
    }

    public bool CanRestoreRow(FnNasRemovedFile entry) => CanUse && entry.CanRestore;

    public bool CanScanRow(FnNasRemovedFile entry) => CanUse && !entry.Blacked && entry.IsFolder;

    public bool CanRescrapRow(FnNasRemovedFile entry) =>
        CanUse && !entry.Blacked && !IsOtherLibrary && !entry.IsFolder && entry.Guid.Length > 0;

    public bool CanUnscrapRow(FnNasRemovedFile entry) =>
        CanUse && !entry.Blacked && entry.IsScraped && entry.Guid.Length > 0 && entry.MediaGuid.Length > 0;

    public bool CanDeleteRow(FnNasRemovedFile entry) =>
        CanUse && !entry.Blacked && CanDeleteRows && entry.Guid.Length > 0;

    internal Task ReAddAsync(FnNasRemovedFile entry) => RestoreAsync(entry);

    internal Task ScanAsync(FnNasRemovedFile entry)
    {
        if (!CanScanRow(entry) || !Entries.Contains(entry)) return Task.CompletedTask;
        return RunAsync("扫描文件失败", async (scope, token) =>
        {
            if (Service is null) return;
            await Service.ScanFileAsync(scope, LibraryGuid, entry.Path, token).ConfigureAwait(true);
            if (Current(token)) Notify("已提交扫描", $"已提交扫描「{entry.Name}」，服务器在后台处理", InfoBarSeverity.Success);
        });
    }

    internal Task UnscrapAsync(FnNasRemovedFile entry)
    {
        if (!CanUnscrapRow(entry) || !Entries.Contains(entry)) return Task.CompletedTask;
        return RunAsync("解除匹配失败", async (scope, token) =>
        {
            if (Service is null) return;
            await Service.UnscrapFileAsync(scope, entry.Guid, entry.MediaGuid, token).ConfigureAwait(true);
            if (Current(token)) Notify("已解除匹配", $"已解除「{entry.Name}」的匹配", InfoBarSeverity.Success);
            await ReloadAfterWriteAsync(scope, token).ConfigureAwait(true);
        });
    }

    internal Task DeleteAsync(FnNasRemovedFile entry, bool confirmed)
    {
        if (!confirmed || !CanDeleteRow(entry) || !Entries.Contains(entry)) return Task.CompletedTask;
        return RunAsync("删除文件失败", async (scope, token) =>
        {
            if (Service is null) return;
            await Service.DeleteFileAsync(scope, entry.Guid, entry.MediaGuid, true, token).ConfigureAwait(true);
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
            if (Service is null) return;
            var body = FnNasItemActions.FileRescrap(entry.Guid, result, entry.MediaGuid, entry.SeasonNumber, entry.EpisodeNumber);
            await Service.RescrapFileAsync(scope, body, token).ConfigureAwait(true);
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

    protected override void BusyChanged()
    {
        base.BusyChanged();
        OnPropertyChanged(nameof(Depth));
        OnPropertyChanged(nameof(CanDeleteRows));
    }
}
