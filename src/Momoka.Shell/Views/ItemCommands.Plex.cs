using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Playback;
using Momoka.Plex;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.Views;

/// <summary>
/// Plex 封面菜单专属的执行层：容器展开播放、加入播放列表/合集、媒体信息、刷新元数据与带确认的扫描。
/// 其余命令（普通电影/单集播放、详情、已看写入的回读分离）仍走通用分支，不改变 Emby/Jellyfin/飞牛行为。
/// </summary>
internal static partial class ItemCommands
{
    private const int PlexDialogPageSize = 200;
    private const int PlexDialogMaxEntries = 10_000;

    private sealed class PlexWriteReadback
    {
        internal bool Playlist;
        internal bool Collection;
    }

    private static readonly ConditionalWeakTable<object, PlexWriteReadback> PlexWriteReadbacks = new();

    /// <summary>返回 true 表示这条命令已由 Plex 专属路径接手。</summary>
    private static bool PlexInvoke(ItemCommand command, IShellActions shell, FrameworkElement owner, CardItem card,
        EmbySessionScope scope, Action? changed, Action<CardItem>? watched)
    {
        switch (command)
        {
            case ItemCommand.Play when card.Item.Type is EmbyItemType.Series or EmbyItemType.Season
                or EmbyItemType.BoxSet or EmbyItemType.Playlist:
                _ = PlexPlayContainerAsync(scope, shell, owner, card, shuffle: false);
                return true;
            case ItemCommand.Shuffle:
                _ = PlexPlayContainerAsync(scope, shell, owner, card, shuffle: true);
                return true;
            case ItemCommand.AddToPlaylist:
                _ = PlexAddToPlaylistAsync(scope, shell, owner, card);
                return true;
            case ItemCommand.AddToCollection:
                _ = PlexAddToCollectionAsync(scope, shell, owner, card);
                return true;
            case ItemCommand.MediaInfo:
                _ = PlexMediaInfoAsync(scope, shell, owner, card);
                return true;
            case ItemCommand.RefreshMetadata:
                _ = PlexRefreshMetadataAsync(scope, shell, owner, card);
                return true;
            case ItemCommand.ScanLibraryFiles:
                _ = PlexScanLibraryAsync(scope, shell, owner, card);
                return true;
            default:
                return false;
        }
    }

    private static Task PlexPlayContainerAsync(EmbySessionScope scope, IShellActions shell, FrameworkElement owner,
        CardItem card, bool shuffle) =>
        GuardAsync(shell, shuffle ? "随机播放失败" : "播放失败", async () =>
        {
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(scope.Lifetime);
            var subject = card.Item;
            var identity = subject.IdentityKey;
            void Unloaded(object sender, RoutedEventArgs args) => lifetime.Cancel();
            owner.Unloaded += Unloaded;
            using var unregister = new UnloadedRegistration(owner, Unloaded);
            bool Current() => !lifetime.IsCancellationRequested && scope.IsAvailable
                && card.IsCurrent && card.Item.IdentityKey == identity;
            if (!Current()) return;
            var items = await scope.ExecuteAsync((client, token) => client.CollectPlexPlayQueueAsync(subject, token),
                lifetime.Token).ConfigureAwait(true);
            if (!Current()) return;
            if (items.Count == 0)
            {
                shell.Notify($"「{subject.Name}」没有可播放的内容", InfoBarSeverity.Warning);
                return;
            }
            var queue = shuffle ? PlexPlayQueue.Shuffle(items, Random.Shared).ToArray() : items.ToArray();
            await shell.PlayAsync(queue[0], episodes: new UserPlaybackQueue(queue)).ConfigureAwait(true);
        });

    private static Task PlexAddToPlaylistAsync(EmbySessionScope scope, IShellActions shell, FrameworkElement owner,
        CardItem card) =>
        GuardAsync(shell, "加入播放列表失败", async () =>
        {
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(scope.Lifetime);
            var subject = card.Item;
            var identity = subject.IdentityKey;
            void Unloaded(object sender, RoutedEventArgs args) => lifetime.Cancel();
            owner.Unloaded += Unloaded;
            using var unregister = new UnloadedRegistration(owner, Unloaded);
            bool Current() => !lifetime.IsCancellationRequested && scope.IsAvailable
                && card.IsCurrent && card.Item.IdentityKey == identity;
            if (!Current() || Root(owner) is not { } root) return;
            var readback = PlexWriteReadbacks.GetOrCreateValue(scope.UserStateOwner);
            if (readback.Playlist)
            {
                readback.Playlist = false;
                shell.Notify("上一次加入播放列表的结果未能确认，请先核对播放列表后再决定是否重试", InfoBarSeverity.Warning);
                return;
            }

            var containers = await ReadPlexVideoPlaylistsAsync(scope, lifetime.Token, Current).ConfigureAwait(true);
            if (!Current()) return;
            var editable = containers.Select(container => container.Item).ToArray();
            var choice = await PlexMenuDialogs.PlaylistAsync(owner, editable, lifetime.Token).ConfigureAwait(true);
            if (choice is null || !Current()) return;

            PlexContainer? existing = null;
            if (choice.PlaylistId is { } id)
            {
                existing = containers.FirstOrDefault(container => container.Id == id);
                if (existing is null)
                {
                    shell.Notify("所选播放列表已不在当前列表中，请重新打开菜单", InfoBarSeverity.Warning);
                    return;
                }
            }
            else if (choice.NewName is not { Length: > 0 })
            {
                return;
            }

            var confirmed = false;
            try
            {
                await scope.ExecuteAsync(async (client, token) =>
                {
                    var revision = scope.PermissionRevision;
                    void Guard()
                    {
                        token.ThrowIfCancellationRequested();
                        scope.ThrowIfNotAvailable();
                        if (!Current() || scope.PermissionRevision != revision)
                            throw new OperationCanceledException("账号或页面已更新，请重新打开菜单");
                    }
                    if (existing is not null)
                        await client.AddToPlexContainerAsync(existing, [subject.Id], token, () => confirmed = true, Guard)
                            .ConfigureAwait(false);
                    else
                        await client.CreatePlexContainerAsync(PlexContainerKind.Playlist, choice.NewName!, null, null,
                            [subject.Id], token, () => confirmed = true, Guard).ConfigureAwait(false);
                }, lifetime.Token).ConfigureAwait(true);
            }
            catch (OperationCanceledException) when (confirmed)
            {
            }
            catch (PlexWriteUncertainException)
            {
                readback.Playlist = true;
                shell.Notify("未能确认加入播放列表的结果，请先重新读取播放列表核对后再操作", InfoBarSeverity.Warning);
                return;
            }

            if (!confirmed || !scope.IsAvailable) return;
            if (existing is not null)
                shell.Notify($"已把「{subject.Name}」加入播放列表「{existing.Item.Name}」", InfoBarSeverity.Success);
            else
                shell.Notify($"已新建播放列表「{choice.NewName}」，并加入「{subject.Name}」", InfoBarSeverity.Success);
        });

    private static Task PlexAddToCollectionAsync(EmbySessionScope scope, IShellActions shell, FrameworkElement owner,
        CardItem card) =>
        GuardAsync(shell, "添加到合集失败", async () =>
        {
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(scope.Lifetime);
            var subject = card.Item;
            var identity = subject.IdentityKey;
            void Unloaded(object sender, RoutedEventArgs args) => lifetime.Cancel();
            owner.Unloaded += Unloaded;
            using var unregister = new UnloadedRegistration(owner, Unloaded);
            bool Current() => !lifetime.IsCancellationRequested && scope.IsAvailable
                && card.IsCurrent && card.Item.IdentityKey == identity;
            if (!Current() || Root(owner) is not { } root) return;
            if (subject.Type is not (EmbyItemType.Movie or EmbyItemType.Series)
                || subject.PlexSectionId is not { Length: > 0 } section)
            {
                shell.Notify("当前条目缺少可用的 Plex 媒体库分区，无法添加到合集", InfoBarSeverity.Warning);
                return;
            }
            var readback = PlexWriteReadbacks.GetOrCreateValue(scope.UserStateOwner);
            if (readback.Collection)
            {
                readback.Collection = false;
                shell.Notify("上一次加入合集的结果未能确认，请先核对合集后再决定是否重试", InfoBarSeverity.Warning);
                return;
            }

            var itemType = subject.Type == EmbyItemType.Movie ? "movie" : "show";
            var containers = await ReadPlexCollectionsAsync(scope, section, itemType, lifetime.Token, Current)
                .ConfigureAwait(true);
            if (!Current()) return;
            var editable = containers.Select(container => container.Item).ToArray();
            var dialog = new CollectionDialog(subject, editable) { XamlRoot = root };
            using var registration = LibraryBatchDialogs.CancelDialog(owner, dialog, lifetime.Token);
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || !Current()) return;

            var chosen = dialog.Chosen;
            var newName = dialog.NewName;
            if (chosen is null && newName is not { Length: > 0 }) return;
            PlexContainer? existing = null;
            if (chosen is not null)
            {
                existing = containers.FirstOrDefault(container => container.Id == chosen.Id);
                if (existing is null)
                {
                    shell.Notify("所选合集已不在当前列表中，请重新打开菜单", InfoBarSeverity.Warning);
                    return;
                }
            }

            var confirmed = false;
            try
            {
                await scope.ExecuteAsync(async (client, token) =>
                {
                    var revision = scope.PermissionRevision;
                    void Guard()
                    {
                        token.ThrowIfCancellationRequested();
                        scope.ThrowIfNotAvailable();
                        if (!Current() || scope.PermissionRevision != revision)
                            throw new OperationCanceledException("账号或页面已更新，请重新打开菜单");
                    }
                    if (existing is not null)
                        await client.AddToPlexContainerAsync(existing, [subject.Id], token, () => confirmed = true, Guard)
                            .ConfigureAwait(false);
                    else
                        await client.CreatePlexContainerAsync(PlexContainerKind.Collection, newName!, section, itemType,
                            [subject.Id], token, () => confirmed = true, Guard).ConfigureAwait(false);
                }, lifetime.Token).ConfigureAwait(true);
            }
            catch (OperationCanceledException) when (confirmed)
            {
            }
            catch (PlexWriteUncertainException)
            {
                readback.Collection = true;
                shell.Notify("未能确认加入合集的结果，请先重新查看合集核对后再操作", InfoBarSeverity.Warning);
                return;
            }

            if (!confirmed || !scope.IsAvailable) return;
            if (existing is not null)
                shell.Notify($"已把「{subject.Name}」加入合集「{existing.Item.Name}」", InfoBarSeverity.Success);
            else
                shell.Notify($"已新建合集「{newName}」，并放入「{subject.Name}」", InfoBarSeverity.Success);
        });

    private static Task PlexMediaInfoAsync(EmbySessionScope scope, IShellActions shell, FrameworkElement owner,
        CardItem card) =>
        GuardAsync(shell, "读取媒体信息失败", async () =>
        {
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(scope.Lifetime);
            var subject = card.Item;
            var identity = subject.IdentityKey;
            void Unloaded(object sender, RoutedEventArgs args) => lifetime.Cancel();
            owner.Unloaded += Unloaded;
            using var unregister = new UnloadedRegistration(owner, Unloaded);
            bool Current() => !lifetime.IsCancellationRequested && scope.IsAvailable
                && card.IsCurrent && card.Item.IdentityKey == identity;
            if (!Current() || Root(owner) is not { } root) return;
            var info = await scope.ExecuteAsync((client, token) => client.GetPlexMediaInfoAsync(subject.Id, token),
                lifetime.Token).ConfigureAwait(true);
            if (!Current()) return;
            await PlexMenuDialogs.MediaInfoAsync(owner, subject.Name, info, lifetime.Token).ConfigureAwait(true);
        });

    private static Task PlexRefreshMetadataAsync(EmbySessionScope scope, IShellActions shell, FrameworkElement owner,
        CardItem card) =>
        GuardAsync(shell, "刷新元数据失败", async () =>
        {
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(scope.Lifetime);
            var subject = card.Item;
            var identity = subject.IdentityKey;
            void Unloaded(object sender, RoutedEventArgs args) => lifetime.Cancel();
            owner.Unloaded += Unloaded;
            using var unregister = new UnloadedRegistration(owner, Unloaded);
            bool Current() => !lifetime.IsCancellationRequested && scope.IsAvailable
                && card.IsCurrent && card.Item.IdentityKey == identity;
            if (!Current()) return;
            var confirmed = false;
            try
            {
                await scope.ExecuteAsync(async (client, token) =>
                {
                    var revision = scope.PermissionRevision;
                    void Guard()
                    {
                        token.ThrowIfCancellationRequested();
                        scope.ThrowIfNotAvailable();
                        if (!Current() || scope.PermissionRevision != revision)
                            throw new OperationCanceledException("条目或页面已更新，请重新打开菜单");
                    }
                    await client.RefreshPlexMetadataAsync(subject.Id, token, () => confirmed = true, Guard)
                        .ConfigureAwait(false);
                }, lifetime.Token).ConfigureAwait(true);
            }
            catch (OperationCanceledException) when (confirmed)
            {
            }
            catch (PlexWriteUncertainException)
            {
                shell.Notify("未能确认刷新元数据请求是否送达，请刷新媒体库核对后再操作", InfoBarSeverity.Warning);
                return;
            }
            if (confirmed && scope.IsAvailable)
                shell.Notify($"已请求刷新「{subject.Name}」的元数据，服务器在后台处理", InfoBarSeverity.Success);
        });

    private static Task PlexScanLibraryAsync(EmbySessionScope scope, IShellActions shell, FrameworkElement owner,
        CardItem card) =>
        GuardAsync(shell, "扫描媒体库文件失败", async () =>
        {
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(scope.Lifetime);
            var subject = card.Item;
            var identity = subject.IdentityKey;
            void Unloaded(object sender, RoutedEventArgs args) => lifetime.Cancel();
            owner.Unloaded += Unloaded;
            using var unregister = new UnloadedRegistration(owner, Unloaded);
            bool Current() => !lifetime.IsCancellationRequested && scope.IsAvailable
                && card.IsCurrent && card.Item.IdentityKey == identity;
            if (!Current() || Root(owner) is null) return;
            if (subject.PlexSectionId is not { Length: > 0 } section)
            {
                shell.Notify("无法读取 Plex 媒体库分区编号，未发送扫描请求", InfoBarSeverity.Warning);
                return;
            }
            var agreed = await ConfirmDialog.ForLibrary(owner)("扫描媒体库文件",
                $"将请求服务器扫描「{subject.Name}」的媒体库文件。扫描在后台进行，稍后刷新媒体库查看结果。", "扫描")
                .ConfigureAwait(true);
            if (!agreed || !Current()) return;

            var confirmed = false;
            try
            {
                await scope.ExecuteAsync(async (client, token) =>
                {
                    var revision = scope.PermissionRevision;
                    void Guard()
                    {
                        token.ThrowIfCancellationRequested();
                        scope.ThrowIfNotAvailable();
                        if (!Current() || scope.PermissionRevision != revision)
                            throw new OperationCanceledException("账号或页面已更新，请重新打开菜单");
                    }
                    await client.ScanPlexLibraryAsync(section, token, () => confirmed = true, Guard).ConfigureAwait(false);
                }, lifetime.Token).ConfigureAwait(true);
            }
            catch (OperationCanceledException) when (confirmed)
            {
            }
            catch (PlexWriteUncertainException)
            {
                shell.Notify("未能确认扫描请求是否送达，请稍后刷新媒体库核对后再操作", InfoBarSeverity.Warning);
                return;
            }
            if (confirmed && scope.IsAvailable)
                shell.Notify($"已请求扫描「{subject.Name}」的媒体库文件，服务器在后台处理", InfoBarSeverity.Success);
        });

    private static async Task<List<PlexContainer>> ReadPlexVideoPlaylistsAsync(EmbySessionScope scope,
        CancellationToken token, Func<bool> current)
    {
        var containers = new List<PlexContainer>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var start = 0;
        int? declaredTotal = null;
        for (var pages = 0; pages < 64; pages++)
        {
            var offset = start;
            var page = await scope.ExecuteAsync((client, requestToken) =>
                client.GetPlexVideoPlaylistsAsync(offset, PlexDialogPageSize, requestToken), token).ConfigureAwait(true);
            if (!current()) return containers;
            if (declaredTotal is { } previous && page.DeclaredTotal is { } declared && declared != previous)
                throw new InvalidDataException("Plex 播放列表分页总数发生变化，请刷新后重试");
            if (page.DeclaredTotal is { } total) declaredTotal = total;
            foreach (var container in page.Items)
                if (container.CanEdit && ids.Add(container.Id)) containers.Add(container);
            if (!page.HasMore) return containers;
            if (page.Consumed <= 0) throw new InvalidDataException("Plex 播放列表分页没有前进，请刷新后重试");
            start = checked(start + page.Consumed);
            if (declaredTotal is { } known && start >= known) return containers;
            if (start > PlexDialogMaxEntries)
                throw new InvalidDataException("Plex 播放列表过多，无法一次列完");
        }
        throw new InvalidDataException("Plex 播放列表分页过多，已停止读取");
    }

    private static async Task<List<PlexContainer>> ReadPlexCollectionsAsync(EmbySessionScope scope, string section,
        string itemType, CancellationToken token, Func<bool> current)
    {
        var containers = new List<PlexContainer>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var start = 0;
        int? declaredTotal = null;
        for (var pages = 0; pages < 64; pages++)
        {
            var offset = start;
            var page = await scope.ExecuteAsync((client, requestToken) =>
                client.GetPlexCollectionsAsync(section, itemType, offset, PlexDialogPageSize, requestToken), token)
                .ConfigureAwait(true);
            if (!current()) return containers;
            if (declaredTotal is { } previous && page.DeclaredTotal is { } declared && declared != previous)
                throw new InvalidDataException("Plex 合集分页总数发生变化，请刷新后重试");
            if (page.DeclaredTotal is { } total) declaredTotal = total;
            foreach (var container in page.Items)
                if (container.CanEdit && ids.Add(container.Id)) containers.Add(container);
            if (!page.HasMore) return containers;
            if (page.Consumed <= 0) throw new InvalidDataException("Plex 合集分页没有前进，请刷新后重试");
            start = checked(start + page.Consumed);
            if (declaredTotal is { } known && start >= known) return containers;
            if (start > PlexDialogMaxEntries)
                throw new InvalidDataException("Plex 合集过多，无法一次列完");
        }
        throw new InvalidDataException("Plex 合集分页过多，已停止读取");
    }
}
