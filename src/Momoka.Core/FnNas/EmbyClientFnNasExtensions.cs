using Momoka.Emby;
using Momoka.Media;

namespace Momoka.FnNas;

/// <summary>
/// 飞牛影视专属入口以扩展方式挂到已认证客户端上：协议客户端、管理连接与飞牛筛选/用户状态补读。
/// 这样 Emby 命名空间不必引用飞牛类型，飞牛命名空间仍是唯一持有这些能力的地方。
/// </summary>
public static class EmbyClientFnNasExtensions
{
    extension(EmbyClient client)
    {
        /// <summary>飞牛管理页通过已捕获的 session scope 取得协议客户端，不另保存或复制当前账号。</summary>
        public FnNasClient FnNas => FnNasOf(client);

        public FnNasConnection FnNasConnection => ConnectionOf(client);
    }

    private static FnNasClient FnNasOf(EmbyClient client) => client.Connection.IsFnNas
        ? client.Transport.FnNasClient()
        : throw new NotSupportedException("当前连接不是飞牛影视");

    private static FnNasConnection ConnectionOf(EmbyClient client) => client.Connection.IsFnNas
        ? new(client.Connection.ApiBase, client.Connection.AccessToken)
        : throw new NotSupportedException("当前连接不是飞牛影视");

    private static FnNasMediaAdapter Media(EmbyClient client) => new(FnNasOf(client), ConnectionOf(client));

    /// <summary>飞牛筛选面板的可选标签，与 <c>item/list</c> 的 <c>tags</c> 同一套名字。</summary>
    public static Task<FnNasFilterOptions> GetFnNasFilterOptionsAsync(this EmbyClient client,
        string? ancestorGuid, string? parentGuid, string? type, bool favorites, string language, CancellationToken cancellationToken) =>
        client.Connection.IsFnNas
            ? Media(client).GetFilterOptionsAsync(ancestorGuid, parentGuid, type, favorites, language, cancellationToken)
            : throw new NotSupportedException("当前服务器不支持飞牛筛选标签");

    /// <summary>飞牛状态写入确认后的独立补读；只取条目用户状态，不重新提交已确认的操作。</summary>
    public static Task<EmbyUserData?> GetFnNasUserDataAsync(this EmbyClient client, string itemId, CancellationToken cancellationToken) =>
        client.Connection.IsFnNas
            ? Media(client).GetUserDataAsync(itemId, cancellationToken)
            : throw new NotSupportedException("当前服务器不是飞牛影视");

    /// <summary>删除飞牛单条播放记录；独立于 Emby 隐藏续播，不伪造进度或已看状态。</summary>
    public static Task RemoveFnNasContinueWatchingAsync(this EmbyClient client, string itemId, CancellationToken cancellationToken) =>
        client.Connection.IsFnNas
            ? FnNasOf(client).RemoveContinueWatchingAsync(ConnectionOf(client), itemId, cancellationToken)
            : throw new NotSupportedException("当前服务器不是飞牛影视");
}
