using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Playback;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.Views;

/// <summary>
/// Jellyfin 专属菜单命令的执行层：「从这里开始播放」「全部下载」「媒体信息」。
/// <para>
/// 和 Emby／飞牛／Plex 的分支分开收在同一个分部里，只给 Jellyfin 菜单摆出来的行接线；所有服务器访问都走
/// <see cref="EmbyClient"/> 的版本方言路由，异步步骤沿用 <see cref="GuardAsync"/>、会话生命周期与卡片回收守卫。
/// </para>
/// </summary>
internal static partial class ItemCommands
{
    /// <summary>
    /// 「从这里开始播放」：从点击的卡片开始，把当前可见卡片序列展开成一条播放队列，再交给主播放器。
    /// <para>
    /// 起点 = 点击卡（之前的卡不进队列，网页端把前面的卡也塞进去是为了「上一项」能退回去，代价是可能退到一张
    /// 不可播的卡，这里不照抄）。可播条目直接入队；剧／季用 <see cref="ItemBatchPlayback.CollectAsync"/> 同源
    /// 分页展开并校验总条数与重复页，季再按 <see cref="ItemDetail.AirOrder"/> 排成播出顺序，起点取容器内第一集
    /// <c>Played != true</c>，全看过退回第一集；合集／文件夹／播放列表按服务器顺序，起点为容器首项。
    /// 季／剧／合集都以 <see cref="PlayLibraryAsync"/> 同一条收集器为准，卡片回收、换号、取消与空容器统一在
    /// 这里转成提示条上的一句人话。
    /// </para>
    /// </summary>
    private static Task PlayAllFromHereAsync(
        EmbySessionScope session,
        IShellActions shell,
        CardItem card,
        IReadOnlyList<CardItem>? visible) =>
        GuardAsync(shell, "从这里开始播放失败", async () =>
        {
            var scope = session;
            var item = card.Item;
            var identity = item.IdentityKey;
            bool Current() => card.IsCurrent && card.Item.IdentityKey == identity && scope.IsAvailable;
            if (!Current()) return;

            var kind = scope.Connection.ServerKind;
            if (!ItemBatchPlayback.CanCollect(item, kind))
            {
                shell.Notify($"「{item.Name}」没有可播放的内容", InfoBarSeverity.Warning);
                return;
            }

            // 先只展开点击的这一张卡：它的展开结果就是队列前缀，起点在这里面算 —— 后面那些卡不参与
            // 「第一集未看」的判断，季与剧的排序也在这里统一成播出顺序。空容器由收集器抛
            // 「没有可播放的内容」；转成提示条上的警告，而不是一条读起来像故障的错误。
            IReadOnlyList<EmbyItem> head;
            try
            {
                head = await ItemBatchPlayback.CollectAsync(scope, [item], Current, scope.Lifetime).ConfigureAwait(true);
            }
            catch (InvalidOperationException error) when (error.Message.Contains("没有可播放的内容", StringComparison.Ordinal))
            {
                if (Current()) shell.Notify($"「{item.Name}」没有可播放的内容", InfoBarSeverity.Warning);
                return;
            }
            if (!Current()) return;
            if (head.Count == 0)
            {
                shell.Notify($"「{item.Name}」没有可播放的内容", InfoBarSeverity.Warning);
                return;
            }
            IReadOnlyList<EmbyItem> ordered = item.Type switch
            {
                EmbyItemType.Season => ItemDetail.AirOrder(head),
                _ => head
            };
            var start = item.Type is EmbyItemType.Series or EmbyItemType.Season ? FirstUnplayed(ordered) : 0;

            var queue = new List<EmbyItem>(ordered);
            if (visible is not null)
            {
                var index = CardIndex(visible, card);
                if (index >= 0 && index + 1 < visible.Count)
                {
                    var rest = visible.Skip(index + 1)
                        .Where(candidate => !ReferenceEquals(candidate, card) && candidate.IsCurrent
                            && candidate.Scope is { IsAvailable: true } source
                            && ReferenceEquals(source.UserStateOwner, scope.UserStateOwner)
                            && ItemBatchPlayback.CanCollect(candidate.Item, kind))
                        .Select(candidate => candidate.Item)
                        .ToArray();
                    if (rest.Length > 0)
                    {
                        var tail = await ItemBatchPlayback.CollectAsync(scope, rest, Current, scope.Lifetime)
                            .ConfigureAwait(true);
                        if (!Current()) return;
                        var seen = new HashSet<string>(queue.Select(entry => entry.IdentityKey), StringComparer.Ordinal);
                        foreach (var entry in tail)
                            if (seen.Add(entry.IdentityKey)) queue.Add(entry);
                    }
                }
            }
            if (!Current()) return;

            var array = queue.ToArray();
            start = Math.Clamp(start, 0, array.Length - 1);
            await shell.PlayAsync(array[start], episodes: new UserPlaybackQueue(array) { CurrentIndex = start })
                .ConfigureAwait(true);
        });

    /// <summary>
    /// 「全部下载」：Jellyfin 的剧／季（10.10.x 起）与合集（12.x 起）整容器下载，复用 <see cref="DownloadGate"/>
    /// 与 <see cref="SaveAsync"/> 的逐项保存和进度提示；每个文件发出前仍按「全部下载」+ 单条「下载」两道权限重查。
    /// </summary>
    private static Task DownloadAllAsync(EmbySessionScope session, IShellActions shell, CardItem card) =>
        GuardAsync(shell, "全部下载失败", async () =>
        {
            var scope = session;
            scope.ThrowIfUnavailable();
            var item = card.Item;
            var permissions = shell.MenuPermissionsFor(scope);
            if (!ItemMenu.Allows(ItemCommand.DownloadAll, permissions, scope.Connection.Capabilities, item))
                throw new InvalidOperationException("当前账号已不允许此操作，请重新打开菜单核对权限");

            var files = await FilesOfAllAsync(scope, item).ConfigureAwait(true);
            scope.ThrowIfUnavailable();
            if (files.Count == 0)
            {
                shell.Notify($"服务器上找不到「{item.Name}」可下载的文件", InfoBarSeverity.Warning);
                return;
            }

            var folder = DownloadPlan.Folder(DownloadRoot(), item);
            if (DownloadGate.CurrentCount == 0) shell.Notify($"「{item.Name}」已排进下载队列");

            await DownloadGate.WaitAsync(CancellationToken.None).ConfigureAwait(true);
            try
            {
                scope.ThrowIfUnavailable();
                await SaveAsync(scope, shell, item, files, folder, ItemCommand.DownloadAll).ConfigureAwait(true);
            }
            finally
            {
                DownloadGate.Release();
            }
        });

    /// <summary>
    /// 「全部下载」要下的文件清单：剧／季沿用 <see cref="FilesOfAsync"/> 的单集列表；合集（12.x 才在菜单上）
    /// 走 <see cref="ItemBatchPlayback.CollectAsync"/> 递归收集可播子项，和后端版本方言的路由校验同一份。
    /// </summary>
    private static async Task<IReadOnlyList<EmbyItem>> FilesOfAllAsync(EmbySessionScope scope, EmbyItem item)
    {
        if (ItemMenu.IsEpisodeSet(item)) return await FilesOfAsync(scope, item).ConfigureAwait(true);
        if (item.Type != EmbyItemType.BoxSet) return [];
        try
        {
            return await ItemBatchPlayback.CollectAsync(scope, [item], () => scope.IsAvailable, scope.Lifetime)
                .ConfigureAwait(true);
        }
        catch (InvalidOperationException error) when (error.Message.Contains("没有可播放的内容", StringComparison.Ordinal))
        {
            return [];
        }
    }

    /// <summary>
    /// 「媒体信息」：按 id 重新问一遍完整条目（列表卡片不带 <c>MediaSources</c>），按当前权限与版本算出
    /// <see cref="JellyfinMediaInfo"/> 模型后弹只读明细。读取与弹窗前都核对卡片仍对应当前条目与会话可用性；
    /// 弹窗期间账号失去权限或卡片回收时直接丢弃迟到结果。
    /// </summary>
    private static Task JellyfinMediaInfoAsync(
        EmbySessionScope session,
        IShellActions shell,
        FrameworkElement owner,
        CardItem card) =>
        GuardAsync(shell, "读取媒体信息失败", async () =>
        {
            if (Root(owner) is null) return;
            var scope = session;
            var item = card.Item;
            var identity = item.IdentityKey;
            bool Current() => card.IsCurrent && card.Item.IdentityKey == identity && scope.IsAvailable;
            if (!Current()) return;
            if (!ItemMenu.Allows(ItemCommand.MoreMediaInfo, shell.MenuPermissionsFor(scope),
                    scope.Connection.Capabilities, item))
                throw new InvalidOperationException("当前账号已不允许此操作，请重新打开菜单核对权限");

            var full = await AskAsync(scope, (client, token) => client.GetItemAsync(item.Id, token))
                .ConfigureAwait(true);
            if (!Current()) return;
            if (!ItemMenu.Allows(ItemCommand.MoreMediaInfo, shell.MenuPermissionsFor(scope),
                    scope.Connection.Capabilities, item))
                throw new InvalidOperationException("当前账号已不允许此操作，请重新打开菜单核对权限");
            if (Root(owner) is null) return;

            var report = JellyfinMediaInfo.Build(full, shell.MenuPermissionsFor(scope).IsAdministrator == true,
                scope.Connection.Capabilities.UsesJellyfin12Routes);
            await JellyfinMediaInfoDialog.ShowAsync(owner, report, shell).ConfigureAwait(true);
        });

    private static int CardIndex(IReadOnlyList<CardItem> cards, CardItem card)
    {
        for (var index = 0; index < cards.Count; index++)
            if (ReferenceEquals(cards[index], card)) return index;
        var identity = card.Item.IdentityKey;
        for (var index = 0; index < cards.Count; index++)
            if (cards[index].Item.IdentityKey == identity) return index;
        return -1;
    }

    private static int FirstUnplayed(IReadOnlyList<EmbyItem> items)
    {
        for (var index = 0; index < items.Count; index++)
            if (items[index].UserData?.Played != true) return index;
        return 0;
    }
}
