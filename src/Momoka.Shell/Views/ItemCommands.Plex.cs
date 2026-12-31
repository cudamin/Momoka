using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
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

    // 只在写入结果未知时记下这次操作。账号释放后无需保存核对提示。
    private static readonly ConditionalWeakTable<object, object> UncertainPlaylists = new();
    private static readonly ConditionalWeakTable<object, object> UncertainCollections = new();

    /// <summary>返回 true 表示这条命令已由 Plex 专属路径接手。</summary>
    private static bool PlexInvoke(ItemCommand command, IShellActions shell, FrameworkElement owner, CardItem card,
        EmbySessionScope scope, Action? changed, Action<CardItem>? watched)
    {
        return command switch
        {
            ItemCommand.Play when card.Item.Type is EmbyItemType.Series or EmbyItemType.Season
                or EmbyItemType.BoxSet or EmbyItemType.Playlist => Run("播放失败", op => op.PlayAsync(shuffle: false)),
            ItemCommand.Shuffle => Run("随机播放失败", op => op.PlayAsync(shuffle: true)),
            ItemCommand.AddToPlaylist => Run("加入播放列表失败", op => op.AddAsync(PlexContainerKind.Playlist)),
            ItemCommand.AddToCollection => Run("添加到合集失败", op => op.AddAsync(PlexContainerKind.Collection)),
            ItemCommand.MediaInfo => Run("读取媒体信息失败", op => op.MediaInfoAsync()),
            ItemCommand.RefreshMetadata => Run("刷新元数据失败", op => op.RefreshMetadataAsync()),
            ItemCommand.ScanLibraryFiles => Run("扫描媒体库文件失败", op => op.ScanLibraryAsync()),
            _ => false
        };

        bool Run(string failure, Func<PlexMenuAction, Task> run)
        {
            _ = GuardAsync(shell, failure, async () =>
            {
                using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(scope.Lifetime);
                var operation = new PlexMenuAction(scope, shell, owner, card, card.Item, lifetime.Token);
                void Unloaded(object sender, RoutedEventArgs args) => lifetime.Cancel();
                owner.Unloaded += Unloaded;
                using var unregister = new UnloadedRegistration(owner, Unloaded);
                if (operation.Current) await run(operation).ConfigureAwait(true);
            });
            return true;
        }
    }

    private sealed class PlexMenuAction(EmbySessionScope scope, IShellActions shell, FrameworkElement owner,
        CardItem card, EmbyItem subject, CancellationToken lifetime)
    {
        private readonly string _identity = subject.IdentityKey;
        internal bool Current => !lifetime.IsCancellationRequested && scope.IsAvailable
            && card.IsCurrent && card.Item.IdentityKey == _identity;

        internal async Task PlayAsync(bool shuffle)
        {
            var items = await scope.ExecuteAsync((client, token) => client.CollectPlexPlayQueueAsync(subject, token),
                lifetime).ConfigureAwait(true);
            if (!Current) return;
            if (items.Count == 0)
            {
                shell.Notify($"「{subject.Name}」没有可播放的内容", InfoBarSeverity.Warning);
                return;
            }
            var queue = shuffle ? PlexPlayQueue.Shuffle(items, Random.Shared).ToArray() : items.ToArray();
            await shell.PlayAsync(queue[0], episodes: new UserPlaybackQueue(queue)).ConfigureAwait(true);
        }

        internal async Task MediaInfoAsync()
        {
            if (Root(owner) is null) return;
            var info = await scope.ExecuteAsync((client, token) => client.GetPlexMediaInfoAsync(subject.Id, token),
                lifetime).ConfigureAwait(true);
            if (Current) await PlexMenuDialogs.MediaInfoAsync(owner, subject.Name, info, lifetime).ConfigureAwait(true);
        }

        internal async Task RefreshMetadataAsync()
        {
            if (await WriteAsync((client, token, confirm, guard) => client.RefreshPlexMetadataAsync(subject.Id, token, confirm, guard),
                "未能确认刷新元数据请求是否送达，请刷新媒体库核对后再操作", stale: "条目或页面已更新，请重新打开菜单").ConfigureAwait(true))
                shell.Notify($"已请求刷新「{subject.Name}」的元数据，服务器在后台处理", InfoBarSeverity.Success);
        }

        internal async Task ScanLibraryAsync()
        {
            if (Root(owner) is null) return;
            if (subject.PlexSectionId is not { Length: > 0 } section)
            {
                shell.Notify("无法读取 Plex 媒体库分区编号，未发送扫描请求", InfoBarSeverity.Warning);
                return;
            }
            var agreed = await ConfirmDialog.ForLibrary(owner)("扫描媒体库文件",
                $"将请求服务器扫描「{subject.Name}」的媒体库文件。扫描在后台进行，稍后刷新媒体库查看结果。", "扫描")
                .ConfigureAwait(true);
            if (!agreed || !Current) return;
            if (await WriteAsync((client, token, confirm, guard) => client.ScanPlexLibraryAsync(section, token, confirm, guard),
                "未能确认扫描请求是否送达，请稍后刷新媒体库核对后再操作").ConfigureAwait(true))
                shell.Notify($"已请求扫描「{subject.Name}」的媒体库文件，服务器在后台处理", InfoBarSeverity.Success);
        }

        internal async Task AddAsync(PlexContainerKind kind)
        {
            if (Root(owner) is not { } root) return;
            var playlist = kind == PlexContainerKind.Playlist;
            string? section = null;
            string? itemType = null;
            if (!playlist)
            {
                if (subject.Type is not (EmbyItemType.Movie or EmbyItemType.Series)
                    || subject.PlexSectionId is not { Length: > 0 } id)
                {
                    shell.Notify("当前条目缺少可用的 Plex 媒体库分区，无法添加到合集", InfoBarSeverity.Warning);
                    return;
                }
                section = id;
                itemType = subject.Type == EmbyItemType.Movie ? "movie" : "show";
            }
            var title = playlist ? "播放列表" : "合集";
            var pending = playlist ? UncertainPlaylists : UncertainCollections;
            if (pending.Remove(scope.UserStateOwner))
            {
                shell.Notify($"上一次加入{title}的结果未能确认，请先核对{title}后再决定是否重试", InfoBarSeverity.Warning);
                return;
            }

            var containers = await ReadContainersAsync(title, section, itemType).ConfigureAwait(true);
            if (!Current) return;
            var editable = containers.Select(container => container.Item).ToArray();
            string? selected;
            string? newName;
            if (playlist)
            {
                var choice = await PlexMenuDialogs.PlaylistAsync(owner, editable, lifetime).ConfigureAwait(true);
                if (choice is null || !Current) return;
                (selected, newName) = choice;
            }
            else
            {
                var dialog = new CollectionDialog(subject, editable) { XamlRoot = root };
                using var registration = LibraryBatchDialogs.CancelDialog(owner, dialog, lifetime);
                if (await dialog.ShowAsync() != ContentDialogResult.Primary || !Current) return;
                selected = dialog.Chosen?.Id;
                newName = dialog.NewName;
            }

            if (selected is null && newName is not { Length: > 0 }) return;
            var existing = selected is null ? null : containers.FirstOrDefault(container => container.Id == selected);
            if (selected is not null && existing is null)
            {
                shell.Notify($"所选{title}已不在当前列表中，请重新打开菜单", InfoBarSeverity.Warning);
                return;
            }
            var uncertain = playlist ? "未能确认加入播放列表的结果，请先重新读取播放列表核对后再操作"
                : "未能确认加入合集的结果，请先重新查看合集核对后再操作";
            if (!await WriteAsync((client, token, confirm, guard) => existing is not null
                ? client.AddToPlexContainerAsync(existing, [subject.Id], token, confirm, guard)
                : client.CreatePlexContainerAsync(kind, newName!, section, itemType, [subject.Id], token, confirm, guard),
                uncertain, pending).ConfigureAwait(true)) return;

            var message = existing is not null ? $"已把「{subject.Name}」加入{title}「{existing.Item.Name}」"
                : playlist ? $"已新建播放列表「{newName}」，并加入「{subject.Name}」" : $"已新建合集「{newName}」，并放入「{subject.Name}」";
            shell.Notify(message, InfoBarSeverity.Success);
        }

        private async Task<List<PlexContainer>> ReadContainersAsync(string title, string? section, string? itemType)
        {
            var containers = new List<PlexContainer>();
            var ids = new HashSet<string>(StringComparer.Ordinal);
            var start = 0;
            int? declaredTotal = null;
            for (var pages = 0; pages < 64; pages++)
            {
                var offset = start;
                var page = await scope.ExecuteAsync((client, token) => section is null
                    ? client.GetPlexVideoPlaylistsAsync(offset, PlexDialogPageSize, token)
                    : client.GetPlexCollectionsAsync(section, itemType!, offset, PlexDialogPageSize, token), lifetime)
                    .ConfigureAwait(true);
                if (!Current) return containers;
                if (declaredTotal is { } previous && page.DeclaredTotal is { } declared && declared != previous)
                    throw new InvalidDataException($"Plex {title}分页总数发生变化，请刷新后重试");
                if (page.DeclaredTotal is { } total) declaredTotal = total;
                foreach (var container in page.Items)
                    if (container.CanEdit && ids.Add(container.Id)) containers.Add(container);
                if (!page.HasMore) return containers;
                if (page.Consumed <= 0) throw new InvalidDataException($"Plex {title}分页没有前进，请刷新后重试");
                start = checked(start + page.Consumed);
                if (declaredTotal is { } known && start >= known) return containers;
                if (start > PlexDialogMaxEntries) throw new InvalidDataException($"Plex {title}过多，无法一次列完");
            }
            throw new InvalidDataException($"Plex {title}分页过多，已停止读取");
        }

        // 权限可能在网络预检期间改变。在真正发写前再核对一次，已收到的回执不因随后的取消而丢失。
        private async Task<bool> WriteAsync(Func<EmbyClient, CancellationToken, Action, Action, Task> send,
            string uncertain, ConditionalWeakTable<object, object>? pending = null, string stale = "账号或页面已更新，请重新打开菜单")
        {
            var confirmed = false;
            try
            {
                await scope.ExecuteAsync((client, token) =>
                {
                    var revision = scope.PermissionRevision;
                    void Guard()
                    {
                        token.ThrowIfCancellationRequested();
                        scope.ThrowIfNotAvailable();
                        if (!Current || scope.PermissionRevision != revision) throw new OperationCanceledException(stale);
                    }
                    return send(client, token, () => confirmed = true, Guard);
                }, lifetime).ConfigureAwait(true);
            }
            catch (OperationCanceledException) when (confirmed)
            {
            }
            catch (PlexWriteUncertainException)
            {
                pending?.GetOrCreateValue(scope.UserStateOwner);
                shell.Notify(uncertain, InfoBarSeverity.Warning);
                return false;
            }
            return confirmed && scope.IsAvailable;
        }
    }
}
