using Microsoft.UI.Xaml;
using Momoka.Emby;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.Views;

/// <summary>
/// 「媒体信息」弹窗（Emby 增强项）：按需读一次条目详情（<see cref="EmbyFields.MediaInfo"/>，约 1.7KB），
/// 把媒体信息表摆出来。单独一份 partial，离线夹具只需在边界桩里给 <c>PresentMediaInfo</c> 一个替身，
/// 不必编译 WinUI 对话框本身。
/// </summary>
internal static partial class ItemCommands
{
    private static Task MediaInfoAsync(EmbySessionScope session, IShellActions shell, FrameworkElement owner, CardItem card) =>
        GuardAsync(shell, "读取媒体信息失败", async () =>
        {
            if (Root(owner) is null) return;
            var item = card.Item;
            var identity = item.IdentityKey;
            var full = await AskAsync(session, (client, token) => client.GetItemAsync(item.Id, token, EmbyFields.MediaInfo))
                .ConfigureAwait(true);

            // 卡片被回收/换卡、来源退出或换账号之后，迟到的响应一律丢弃，不再弹窗。
            if (!card.IsCurrent || card.Item.IdentityKey != identity || !session.IsAvailable || Root(owner) is null)
                return;

            await PresentMediaInfo(owner, full, ItemDetail.MediaInfo(full, full.DefaultMediaSource)).ConfigureAwait(true);
        });
}
