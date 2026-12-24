using Microsoft.UI.Xaml.Controls;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.Views;

/// <summary>
/// 「下载」「全部下载」共用的执行链：收集文件、排队、逐项存到磁盘并报进度。
/// <para>
/// 单独一个分部而不是留在 <c>ItemCommands.Server.cs</c>：Jellyfin 的「全部下载」要复用同一条队列与守卫，
/// 而离线夹具只链接下载这一段真实代码，不必把合集/字幕/识别那些带对话框的命令一起拖进去。
/// </para>
/// </summary>
internal static partial class ItemCommands
{
    /// <summary>
    /// 下载排成一队，一次只下一个。
    /// <para>
    /// 十几个 G 的文件同时下四个，只会让四个都慢，而提示条上那一行读数还会互相盖 —— 那一行一次只说得清一件事。
    /// 静态的：队列是这台机器的，跟哪一页发起的无关。
    /// </para>
    /// </summary>
    private static readonly SemaphoreSlim DownloadGate = new(1, 1);

    /// <summary>
    /// 下载落点。生产恒为 <see cref="DownloadPlan.DefaultRoot"/>；离线流程夹具临时指到自己的目录，
    /// 免得测试文件落进用户「视频」文件夹。
    /// </summary>
    internal static Func<string> DownloadRoot { get; set; } = () => DownloadPlan.DefaultRoot;

    /// <summary>
    /// 下载到设备。落点是写死的一个文件夹（<see cref="DownloadPlan"/>），提示条上报进度，下完那一句里带着路径。
    /// <para>
    /// 一部剧或者一季会先问回它的单集列表，一个个下进同一个子文件夹；一个文件就是一趟。整队排在
    /// <see cref="DownloadGate"/> 后面。
    /// </para>
    /// </summary>
    private static Task DownloadAsync(EmbySessionScope session, IShellActions shell, CardItem card) =>
        GuardAsync(shell, "下载失败", async () =>
        {
            var scope = session;
            scope.ThrowIfUnavailable();
            var item = card.Item;
            var files = await FilesOfAsync(scope, item).ConfigureAwait(true);
            scope.ThrowIfUnavailable();

            if (files.Count == 0)
            {
                shell.Notify($"服务器上找不到「{item.Name}」可下载的文件", InfoBarSeverity.Warning);
                return;
            }

            var folder = DownloadPlan.Folder(DownloadRoot(), item);

            // 前面还有一个在下：先说一句，不然点下去要等上十几分钟才有动静。
            if (DownloadGate.CurrentCount == 0) shell.Notify($"「{item.Name}」已排进下载队列");

            await DownloadGate.WaitAsync(CancellationToken.None).ConfigureAwait(true);
            try
            {
                scope.ThrowIfUnavailable();
                await SaveAsync(scope, shell, item, files, folder, ItemCommand.Download).ConfigureAwait(true);
            }
            finally
            {
                DownloadGate.Release();
            }
        });

    /// <summary>
    /// 这个条目背后有哪几个文件。一个文件的条目要重新按 id 问一遍 —— 卡片那一份来自列表接口，不带媒体源，而
    /// 后缀名只有媒体源说得出来。
    /// <para>
    /// 一叠单集这里<b>不筛</b>：单集列表带不带媒体源要看服务器的版本（自检里印着这台答的是几分之几），带的话
    /// 一趟就够，不带的话由 <see cref="SaveAsync"/> 在下每一个之前补问一次。在这里筛掉的下场是「找不到可下载的
    /// 文件」—— 明明二十四集都在。
    /// </para>
    /// <para>
    /// 「拿哪个 id 去问单集列表」是 <see cref="DownloadPlan.EpisodeQuery"/> 的事（剧用自己的、季用它所属剧的
    /// 加一个季筛选），搬进 Core 才有单测钉得住。
    /// </para>
    /// </summary>
    private static async Task<IReadOnlyList<EmbyItem>> FilesOfAsync(EmbySessionScope scope, EmbyItem item)
    {
        if (!ItemMenu.IsEpisodeSet(item))
        {
            var full = await scope.ExecuteAsync((client, token) =>
                    client.GetItemAsync(item.Id, token, EmbyFields.Files), CancellationToken.None)
                .ConfigureAwait(true);

            return full.DefaultMediaSource is null ? [] : [full];
        }

        if (DownloadPlan.EpisodeQuery(item) is not ({ Length: > 0 } show, var seasonId)) return [];

        return await scope.ExecuteAsync((client, token) => client.GetEpisodesAsync(
                show,
                seasonId,
                token,
                EmbyFields.Files), CancellationToken.None)
            .ConfigureAwait(true);
    }

    /// <summary>一个个存下来，边下边在提示条上报进度。</summary>
    private static async Task SaveAsync(
        EmbySessionScope scope,
        IShellActions shell,
        EmbyItem item,
        IReadOnlyList<EmbyItem> files,
        string folder,
        ItemCommand command = ItemCommand.Download)
    {
        var index = 0;
        var saved = 0;
        var skipped = 0;
        var last = "";

        foreach (var file in files)
        {
            scope.ThrowIfUnavailable();
            index++;

            // 手上这一份没带媒体源就补问一次：后缀名只有它说得出来，而没有后缀的影片双击打不开。
            var source = file.DefaultMediaSource;
            if (source is null)
            {
                var full = await scope.ExecuteAsync((client, token) =>
                        client.GetItemAsync(file.Id, token, EmbyFields.Files), CancellationToken.None)
                    .ConfigureAwait(true);

                source = full.DefaultMediaSource;
            }

            if (source is null)
            {
                skipped++;
                continue;
            }

            var path = Path.Combine(folder, DownloadPlan.FileName(file, source));
            var head = files.Count > 1
                ? $"「{item.Name}」第 {index}/{files.Count} 个"
                : $"「{file.Name}」";

            // Progress<T> 在界面线程上造出来，所以回调自己会回到界面线程 —— 下载那一头跑在线程池上。
            var progress = new Progress<(long Done, long? Total)>(state =>
                shell.Notify($"正在下载 {head}{DownloadPlan.Portion(state.Done, state.Total)}"));

            shell.Notify($"正在下载 {head}…");

            scope.ThrowIfUnavailable();
            var permissions = shell.MenuPermissionsFor(scope);
            if (command == ItemCommand.DownloadAll)
            {
                // 全部下载：容器本身仍要允许「全部下载」（类型/版本/策略），每一个文件也要仍允许单条下载。
                if (!ItemMenu.Allows(ItemCommand.DownloadAll, permissions, scope.Connection.Capabilities, item)
                    || !ItemMenu.Allows(ItemCommand.Download, permissions, scope.Connection.Capabilities, file))
                    throw new InvalidOperationException("当前账号已不允许此操作，请重新打开菜单核对权限");
            }
            else if (!ItemMenu.Allows(ItemCommand.Download, permissions, scope.Connection.Capabilities))
            {
                throw new InvalidOperationException("当前账号已不允许下载，请重新打开菜单核对权限");
            }
            var download = await scope.ExecuteAsync((client, token) => client.DownloadToFileAsync(file.Id, path, progress, token), CancellationToken.None)
                .ConfigureAwait(true);

            saved++;
            last = download.Path;
        }

        // 最后那一句要说清落在哪儿：这是用户唯一一次看得到完整路径的机会。判断在 Core（四个分支都是用户看得见的
        // 文字，而在这儿它们一条测试都碰不到）。
        var (text, warning) = DownloadPlan.Summary(item.Name, folder, last, files.Count, saved, skipped);
        shell.Notify(text, warning ? InfoBarSeverity.Warning : InfoBarSeverity.Informational);
    }
}
