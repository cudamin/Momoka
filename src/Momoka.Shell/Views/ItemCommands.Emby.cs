using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Emby;
using Momoka.Playback;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.Views;

/// <summary>
/// Emby 分支「更多」菜单新增的那几条动作：从头播放、从这里播放、转到季、合集遗漏项。
/// 和 <c>ItemCommands.Server.cs</c> 里已有的单条命令同一个形状（守卫 → 问服务器 → 交回外壳），
/// 单独一个 partial 方便离线夹具直接编译真实控制流，不把共享块再撑大。
/// </summary>
internal static partial class ItemCommands
{
    /// <summary>从头播放：用正式零起点选择起播；剧集在详情页有集列表时把邻居一起带上。</summary>
    private static void PlayFromBeginning(EmbySessionScope session, IShellActions shell, CardItem card,
        IReadOnlyList<EmbyItem>? siblings)
    {
        if (!card.IsCurrent || !session.IsAvailable) return;
        _ = GuardAsync(shell, "从头播放失败", () => shell.PlayAsync(card.Item,
            choice: new PlaybackChoice(null, null, null, false, 0), episodes: siblings));
    }

    /// <summary>
    /// 从这里播放：按用户此刻看到的列表顺序，从点击的卡片起往后收成队列（不请求服务器，见差距矩阵 §5.1）。
    /// 收集仍走 <see cref="ItemBatchPlayback.CollectAsync"/>：纯电影/单集列表零网络，含剧/季/合集才展开子项。
    /// 收齐后按卡片身份与来源可用性再核对一次，卡片回收/换账号/断线就丢弃。
    /// </summary>
    private static Task PlayFromHereAsync(EmbySessionScope session, IShellActions shell, CardItem card,
        IReadOnlyList<EmbyItem>? items)
    {
        var selected = items ?? [];
        return GuardAsync(shell, "从这里播放失败", async () =>
        {
            if (selected.Count == 0)
            {
                shell.Notify("这张卡片不在当前列表里，无法从这里播放", InfoBarSeverity.Warning);
                return;
            }

            var item = card.Item;
            var identity = item.IdentityKey;
            bool Current() => card.IsCurrent && card.Item.IdentityKey == identity && session.IsAvailable;
            if (!Current()) return;

            var collected = await ItemBatchPlayback.CollectAsync(session, selected, Current, session.Lifetime)
                .ConfigureAwait(true);
            if (!Current()) return;

            if (collected.Count == 0)
            {
                shell.Notify($"从「{item.Name}」起没有可播放的内容", InfoBarSeverity.Warning);
                return;
            }

            var queue = collected.ToArray();
            await shell.PlayAsync(queue[0], choice: new PlaybackChoice(null, null, null, false, 0),
                episodes: new UserPlaybackQueue(queue)).ConfigureAwait(true);
        });
    }

    /// <summary>转到季：单集只带了季 id，按 id 读回季条目再交给外壳开详情页。</summary>
    private static Task OpenSeasonAsync(EmbySessionScope session, IShellActions shell, EmbyItem item) =>
        GuardAsync(shell, "打开所属季失败", async () =>
        {
            if (item.SeasonId is not { Length: > 0 } seasonId) return;
            var season = await AskAsync(session, (client, token) => client.GetItemAsync(seasonId, token))
                .ConfigureAwait(true);
            if (!session.IsAvailable) return;
            shell.OpenItem(season);
        });

    /// <summary>
    /// 查看遗漏项：合集的遗漏清单走 <c>Collections/{id}/Missing</c>（Emby 4.10.0.24 起），
    /// 弹表和剧/季的遗漏集共用外壳那一个入口；卡片被回收/换卡后迟到的响应丢弃。
    /// </summary>
    private static Task MissingItemsAsync(EmbySessionScope session, IShellActions shell, CardItem card) =>
        GuardAsync(shell, "查看遗漏项失败", async () =>
        {
            var item = card.Item;
            var identity = item.IdentityKey;
            var missing = await AskAsync(session, (client, token) => client.GetMissingCollectionItemsAsync(item.Id, token))
                .ConfigureAwait(true);
            if (!card.IsCurrent || card.Item.IdentityKey != identity || !session.IsAvailable) return;
            shell.ShowMissingEpisodes(item, missing);
        });

    /// <summary>
    /// 当前列表里从 <paramref name="card"/> 起往后（含它自己）的条目；卡片不在列表里返回 null。
    /// 顺序就是屏上顺序，排序/筛选/字母前缀都不用复刻（网页端普通网格同样是取当前已加载的卡片）。
    /// </summary>
    internal static IReadOnlyList<EmbyItem>? PlayFromHere(IEnumerable<CardItem> cards, CardItem card)
    {
        var rows = cards.ToList();
        var index = rows.FindIndex(row => ReferenceEquals(row, card));
        if (index < 0)
            index = rows.FindIndex(row => ReferenceEquals(row.Item, card.Item)
                || row.Item.IdentityKey == card.Item.IdentityKey);
        if (index < 0) return null;
        return rows.Skip(index).Where(row => row.Scope?.Key == card.Scope?.Key).Select(row => row.Item).ToArray();
    }
}
