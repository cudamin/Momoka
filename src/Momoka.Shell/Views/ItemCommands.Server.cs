using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Infrastructure;

namespace Momoka.Shell.Views;

/// <summary>
/// 「更多」菜单上会碰服务器的那几条 —— 合集、下载、封面图、字幕、识别与刷新、扫库、从继续观看中移除、删除。
/// <para>
/// 和菜单本身分成两个文件，只为一件事：一个文件还能从头读到尾。哪几条出现在菜单上是
/// <see cref="ItemMenu"/> 的事，搭菜单是 <c>ItemCommands.cs</c> 的事，这里是每一条按下去之后真正发生的事。
/// </para>
/// <para>
/// 每一条都长一个样子：<see cref="GuardAsync"/> 包住，出错就写一行日志、在提示条上说一句人话；改不动手上这张
/// 卡片的（改了封面、删掉了条目、从继续观看里拿掉了）喊一声 <c>changed</c> 让整页重读。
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
    /// 这几条命令共用的外壳：出错写日志加一句提示，取消和「窗口已经没了」两种照旧不出声。
    /// <para>
    /// 一处而不是八处 —— 八份一模一样的 try/catch 里，迟早有一份漏掉最后那句 <see cref="IShellActions.Notify"/>，
    /// 而那种漏法的症状是「点了没反应」，最难查。
    /// </para>
    /// </summary>
    private static async Task GuardAsync(IShellActions shell, string failure, Func<Task> work)
    {
        try
        {
            await work().ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception error)
        {
            Log.Warn(Category, failure, error);
            shell.Notify($"{failure}：{Failure.Describe(error)}", InfoBarSeverity.Error);
        }
    }

    /// <summary>
    /// 一次请求。每一条命令都是「问服务器一次」，取消令牌一律给 <see cref="CancellationToken.None"/>：菜单点下去
    /// 之后翻到别的页，这一趟照样该走完 —— 用户要的是那件事做成，不是那一页还在。
    /// </summary>
    private static async Task<T> AskAsync<T>(EmbySessionScope session, Func<EmbyClient, CancellationToken, Task<T>> work)
    {
        session.ThrowIfUnavailable();
        var result = await session.ExecuteAsync(work, CancellationToken.None).ConfigureAwait(false);
        session.ThrowIfUnavailable();
        return result;
    }

    /// <inheritdoc cref="AskAsync{T}"/>
    private static async Task TellAsync(EmbySessionScope session, Func<EmbyClient, CancellationToken, Task> work,
        IShellActions? shell = null, ItemCommand? command = null)
    {
        session.ThrowIfUnavailable();
        if (shell is not null && command is { } action && !ItemMenu.Allows(action, shell.MenuPermissionsFor(session), session.Connection.ServerKind))
            throw new InvalidOperationException("当前账号已不允许此操作，请重新打开菜单核对权限");
        await session.ExecuteAsync(work, CancellationToken.None).ConfigureAwait(false);
        session.ThrowIfUnavailable();
    }

    private static void RequirePermission(IShellActions shell, EmbySessionScope session, ItemCommand command)
    {
        if (!ItemMenu.Allows(command, shell.MenuPermissionsFor(session), session.Connection.ServerKind))
            throw new InvalidOperationException("当前账号已不允许此操作，请重新打开菜单核对权限");
    }

    /// <summary>
    /// 取一段字节，取不到就是空。
    /// <para>
    /// 单独一个而不是直接用 <see cref="AskAsync{T}"/>：<c>EmbyClient</c> 那几个取字节的接口返回的是
    /// <c>Task&lt;byte[]&gt;</c>（非空），而面板那头要的是 <c>Task&lt;byte[]?&gt;</c>（「这一张没有」是常事）。
    /// 在这里把类型搬一次，比在每一处调用点上写一个强制转换干净 —— 也免得 lambda 被推成非空的那个类型，
    /// 然后在赋值处报一条「可空性与目标类型不匹配」。
    /// </para>
    /// </summary>
    private static async Task<byte[]?> FetchAsync(EmbySessionScope session, Func<EmbyClient, CancellationToken, Task<byte[]>> work,
        CancellationToken cancellationToken = default)
    {
        session.ThrowIfUnavailable();
        var bytes = await session.ExecuteAsync(work, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        session.ThrowIfUnavailable();
        return bytes;
    }

    /// <summary>重新问一遍这个条目，问不到就是空。理由同 <see cref="FetchAsync"/>。</summary>
    private static async Task<EmbyItem?> ReloadAsync(EmbySessionScope session, string itemId) =>
        await AskAsync(session, (client, token) => client.GetItemAsync(itemId, token)).ConfigureAwait(false);

    /// <summary>
    /// 弹对话框要的那个根。取不到就什么都不做 —— 这一句只在窗口已经关掉的路上成立，那时候也没有人在等这张表。
    /// </summary>
    private static XamlRoot? Root(FrameworkElement owner) => owner.XamlRoot;

    /// <summary>打开所属剧集。手上只有剧集 id，所以先按 id 问回那个条目再交给外壳。</summary>
    private static void OpenSeries(EmbySessionScope session, IShellActions shell, EmbyItem item)
    {
        if (item.SeriesId is not { Length: > 0 } seriesId) return;

        _ = GuardAsync(shell, "打开剧集失败", async () =>
        {
            var series = await AskAsync(session, (client, token) => client.GetItemAsync(seriesId, token))
                .ConfigureAwait(true);
            shell.OpenItem(series);
        });
    }

    /// <summary>
    /// 查看遗漏集：按这部剧问一遍服务器（<c>Shows/Missing</c>），再把清单交给外壳去弹那张表。
    /// <para>
    /// 季那一档问的还是它所属的那部剧，再在本地按季号筛（<see cref="ItemDetail.MissingInSeason"/>）——
    /// 这条接口只承诺认 <c>ParentId</c>，拿季 id 当父传进去不一定认，而季号是每条遗漏集自己带着的一位。
    /// </para>
    /// <para>
    /// 剧集 id 问不出来就明说一句：季的 <c>SeriesId</c> 理论上总在，缺了的时候能做的只有「无处可问」，而不是
    /// 弹一张空表让用户以为这部剧一集都不缺。
    /// </para>
    /// <para>
    /// 弹表那一头是外壳（<see cref="IShellActions.ShowMissingEpisodes"/>）：表上每一行的剧照要容器里的
    /// <c>EmbyImageStore</c>，而这里是个静态类、够不到它。
    /// </para>
    /// </summary>
    private static Task MissingEpisodesAsync(
        EmbySessionScope session,
        IShellActions shell,
        CardItem card) =>
        GuardAsync(shell, "查看遗漏集失败", async () =>
        {
            var item = card.Item;
            var seriesId = item.Type == EmbyItemType.Series ? item.Id : item.SeriesId;

            if (seriesId is not { Length: > 0 })
            {
                shell.Notify($"问不出「{item.Name}」所属的剧集，看不到遗漏集", InfoBarSeverity.Warning);
                return;
            }

            // 两个筛选都不发（null）：整份拿回来，两颗开关在本地筛（ItemDetail.MissingShown）—— 拨一下开关就
            // 出结果，不必每拨一次问一趟服务器。这两个参数是筛选而不是「要不要带上」，见 EmbyClient 那段。
            var missing = await AskAsync(session, (client, token) =>
                    client.GetMissingEpisodesAsync(seriesId, isUnaired: null, isSpecialSeason: null, token))
                .ConfigureAwait(true);

            var rows = item.Type == EmbyItemType.Season
                ? ItemDetail.MissingInSeason(missing, item.IndexNumber)
                : missing;

            shell.ShowMissingEpisodes(item, rows);
        });

    /// <summary>
    /// 编辑元数据. Reads the item back before showing the form — the grid's copy came from a browse query
    /// with a limited field set, so editing from it would offer a blank 简介 and then save that blank
    /// over the real one.
    /// </summary>
    private static Task EditAsync(
        EmbySessionScope session,
        IShellActions shell,
        FrameworkElement owner,
        CardItem card,
        Action? changed) =>
        session.Connection.IsFnNas
            ? FnNasEditAsync(session, shell, owner, card, changed)
            : GuardAsync(shell, "编辑元数据失败", async () =>
        {
            if (Root(owner) is not { } root) return;

            var item = card.Item;
            if (session.Connection.ServerKind == MediaServerKind.Emby)
            {
                var editor = new EmbyMetadataEditor(session);
                var document = await editor.LoadAsync(item.Id, CancellationToken.None).ConfigureAwait(true);
                var embyDialog = new EmbyMetadataDialog(item.Name, document.Edit, document.Info,
                    edit => { RequirePermission(shell, session, ItemCommand.EditMetadata); return editor.SaveAsync(document, edit, CancellationToken.None); })
                { XamlRoot = root };
                embyDialog.SetItemType(item.Type);
                if (await embyDialog.ShowAsync() == ContentDialogResult.Primary && embyDialog.Changed)
                {
                    shell.Notify($"已保存「{embyDialog.Edit.Basic.Name}」的元数据");
                    changed?.Invoke();
                }
                return;
            }

            var json = await AskAsync(session, (client, token) => client.GetItemJsonAsync(item.Id, token))
                .ConfigureAwait(true);

            var dialog = new MetadataDialog(item, ItemMetadataEdit.Read(json), async edit =>
            {
                // A failed request must not mutate the baseline and make the retry look unchanged.
                var updated = (System.Text.Json.Nodes.JsonObject)json.DeepClone();
                if (!edit.ApplyTo(updated)) return false;
                await TellAsync(session, (client, token) => client.UpdateItemAsync(item.Id, updated, token), shell, ItemCommand.EditMetadata)
                    .ConfigureAwait(true);
                return true;
            })
            { XamlRoot = root };

            if (await dialog.ShowAsync() != ContentDialogResult.Primary || !dialog.Changed) return;

            shell.Notify($"已保存「{dialog.Edit.Name}」的元数据");

            // A metadata save can change the title, the sort position and the artwork at once, and no
            // amount of patching one card covers that.
            changed?.Invoke();
        });

    /// <summary>
    /// 添加到合集：列出服务器上现有的合集让人挑一个，或者当场新建一个。
    /// <para>
    /// 已经在那个合集里的条目再加一次，服务器自己忽略，所以这里不必先查一遍「在不在里头」—— 那是一趟请求换一句
    /// 没人需要的提示。
    /// </para>
    /// </summary>
    private static Task CollectAsync(
        EmbySessionScope session,
        IShellActions shell,
        FrameworkElement owner,
        CardItem card) =>
        GuardAsync(shell, "添加到合集失败", async () =>
        {
            if (Root(owner) is not { } root) return;

            var item = card.Item;
            var collections = await AskAsync(session, (client, token) => client.GetCollectionsAsync(token))
                .ConfigureAwait(true);

            var dialog = new CollectionDialog(item, collections) { XamlRoot = root };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

            if (dialog.Chosen is { } existing)
            {
                var management = new CollectionManagement(session, () => shell.MenuPermissionsFor(session));
                await management.AddAsync(existing.Id, item, CancellationToken.None).ConfigureAwait(true);

                shell.Notify($"已把「{item.Name}」加入合集「{existing.Name}」");
                return;
            }

            if (dialog.NewName is not { Length: > 0 } name) return;
            var creator = new CollectionManagement(session, () => shell.MenuPermissionsFor(session));
            var created = await creator.CreateAsync(name, item, CancellationToken.None).ConfigureAwait(true);

            shell.Notify($"已新建合集「{created.Name ?? name}」，并放入「{item.Name}」");
        });

    private static Task RemoveCollectionMemberAsync(EmbySessionScope session, IShellActions shell, CardItem card, Action? changed) =>
        GuardAsync(shell, "移出合集失败", async () =>
        {
            if (card.CollectionMembership is not { } membership || !membership.Matches(card.Item)) return;
            var management = new CollectionManagement(session, () => shell.MenuPermissionsFor(session));
            await management.RemoveAsync(membership, card.Item, CancellationToken.None).ConfigureAwait(true);
            shell.Notify($"已从合集中移出「{card.Item.Name}」");
            if (membership.Matches(card.Item)) changed?.Invoke();
        });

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

            var folder = DownloadPlan.Folder(DownloadPlan.DefaultRoot, item);

            // 前面还有一个在下：先说一句，不然点下去要等上十几分钟才有动静。
            if (DownloadGate.CurrentCount == 0) shell.Notify($"「{item.Name}」已排进下载队列");

            await DownloadGate.WaitAsync(CancellationToken.None).ConfigureAwait(true);
            try
            {
                scope.ThrowIfUnavailable();
                await SaveAsync(scope, shell, item, files, folder).ConfigureAwait(true);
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
        string folder)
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
            if (!ItemMenu.Allows(ItemCommand.Download, shell.MenuPermissionsFor(scope)))
                throw new InvalidOperationException("当前账号已不允许下载，请重新打开菜单核对权限");
            var download = await scope.ExecuteAsync((client, token) => client.DownloadToFileAsync(file.Id, path, progress, token), CancellationToken.None)
                .ConfigureAwait(true);

            saved++;
            last = download.Path;
        }

        // 最后那一句要说清落在哪儿：这是用户唯一一次看得到完整路径的机会。判断在 Core（四个分支都是用户看得见
        // 的文字，而在这儿它们一条测试都碰不到）。
        var (text, warning) = DownloadPlan.Summary(item.Name, folder, last, files.Count, saved, skipped);
        shell.Notify(text, warning ? InfoBarSeverity.Warning : InfoBarSeverity.Informational);
    }

    /// <summary>
    /// 修改媒体封面图：打开那张面板（2026-09-13 按参考图重做）。面板上每一种图各占一格，每一格能换、能删、
    /// 能看大图，面板自己按需问服务器 —— 这里只把「怎么问」这件事的接线交进去。
    /// <para>
    /// 换完喊一声 <c>changed</c>：封面换了之后服务器上那个图片标签也变了，而缓存是按标签存的 —— 重读这一页
    /// 就会自己去取新的那张，不重读的话屏上还是旧封面，看着像没换成。
    /// </para>
    /// <para>
    /// <b>上传那一趟要按文件名报内容类型。</b>图片的字节和它的 <c>Content-Type</c> 要分开交
    /// （见 <c>EmbyClient.UploadImageAsync</c>），而服务器的图片处理那一头是按后者选解码器的 —— 所以文件名
    /// 一路带到这儿来，见 <see cref="PickedArtwork"/>。
    /// </para>
    /// </summary>
    private static Task CoverAsync(
        EmbySessionScope session,
        IShellActions shell,
        FrameworkElement owner,
        CardItem card,
        Action? changed) =>
        GuardAsync(shell, "修改封面图失败", async () =>
        {
            if (Root(owner) is not { } root) return;

            var item = card.Item;

            var dialog = new CoverDialog(
                item,
                async (id, type, search, token) =>
                {
                    session.ThrowIfUnavailable();
                    var result = await session.ExecuteAsync((client, requestToken) =>
                        client.GetRemoteImagesAsync(id, type, search, requestToken), token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    session.ThrowIfUnavailable();
                    return result;
                },
                (id, type, tag, width, index) => FetchAsync(session, (client, token) =>
                    client.GetImageBytesAsync(id, type, tag, width, token, index)),
                (id, type, chosen) => TellAsync(session, (client, token) => client.ApplyRemoteImageAsync(
                    id, type, chosen.Url, chosen.ProviderName, token), shell, ItemCommand.ChangeCover),
                (id, type, index) => TellAsync(session, (client, token) =>
                    client.DeleteImageAsync(id, type, index, token), shell, ItemCommand.ChangeCover),
                (id, type, picked) => TellAsync(session, (client, token) => client.UploadImageAsync(
                    id, type, picked.Bytes, ArtworkFile.ContentType(picked.FileName), token), shell, ItemCommand.ChangeCover),
                id => ReloadAsync(session, id),
                session.Connection.IsJellyfin ? null : (address, cancellationToken) => FetchAsync(session, (client, token) =>
                    client.GetRemoteImageBytesAsync(address, token), cancellationToken))
            {
                XamlRoot = root
            };

            await dialog.ShowAsync();

            // 面板里改过才要重读这一页 —— 打开看了一眼就关掉，那张卡片一个像素都不必动。
            if (!session.IsAvailable || (!dialog.Touched && !dialog.NeedsRefresh)) return;

            if (dialog.Touched) shell.Notify($"已更新「{item.Name}」的封面图");
            changed?.Invoke();
        });

    /// <summary>
    /// 搜索和修改字幕。先按 id 把这个条目重新问一遍 —— 要的是它的媒体源：搜字幕和挂字幕都得点名是哪一个文件，
    /// 而卡片那一份来自列表接口，不带媒体源。
    /// <para>
    /// 搜、下、删三件事由这张表自己按下按钮时调回来（三个委托），而不是「选好了再回来一次做」：一次打开可能
    /// 搜好几轮、删两条再下一条，把它拆成「对话框返回一个选择」的形状反而要在这里重放一遍那几步。
    /// </para>
    /// </summary>
    private static Task SubtitlesAsync(
        EmbySessionScope session,
        IShellActions shell,
        FrameworkElement owner,
        CardItem card,
        Action? changed) =>
        GuardAsync(shell, "字幕操作失败", async () =>
        {
            if (Root(owner) is not { } root) return;

            if (session.Connection.IsFnNas)
            {
                await FnNasSubtitlesAsync(session, shell, owner, card, changed).ConfigureAwait(true);
                return;
            }

            var item = card.Item;
            using var pageLifetime = new CancellationTokenSource();
            Page? page = null;
            for (DependencyObject? ancestor = owner; ancestor is not null; ancestor = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(ancestor))
            {
                if (ancestor is not Page candidate) continue;
                page = candidate;
                break;
            }
            bool PageIsCurrent() => !pageLifetime.IsCancellationRequested && ReferenceEquals(owner.XamlRoot, root)
                && (page is null || page.IsLoaded && ReferenceEquals(page.XamlRoot, root));
            void OnPageUnloaded(object sender, RoutedEventArgs args) => pageLifetime.Cancel();
            void OnOwnerUnloaded(object sender, RoutedEventArgs args)
            {
                // Recycled item containers can raise Unloaded while still attached to the same root.
                if (!ReferenceEquals(owner.XamlRoot, root)) pageLifetime.Cancel();
            }
            owner.Unloaded += OnOwnerUnloaded;
            if (page is not null) page.Unloaded += OnPageUnloaded;
            try
            {
                var full = await AskAsync(session, (client, token) =>
                        client.GetItemAsync(item.Id, token, EmbyFields.Files))
                    .ConfigureAwait(true);

                if (full.DefaultMediaSource is not { } source)
                {
                    shell.Notify($"服务器上找不到「{item.Name}」的媒体文件", InfoBarSeverity.Warning);
                    return;
                }

                if (!PageIsCurrent()) return;
                var targets = new List<SubtitleDialogTarget>();
                var operations = new List<ServerSubtitles>();
                foreach (var file in session.Connection.IsJellyfin ? full.MediaSources : [source])
                {
                    var subtitles = new ServerSubtitles(session, full, file, pageLifetime.Token);
                    operations.Add(subtitles);
                    targets.Add(new SubtitleDialogTarget
                    {
                        Source = file,
                        Search = search => { RequirePermission(shell, session, ItemCommand.Subtitles); return subtitles.SearchAsync(search); },
                        Download = subtitle => { RequirePermission(shell, session, ItemCommand.Subtitles); return subtitles.DownloadAsync(subtitle); },
                        Delete = stream => { RequirePermission(shell, session, ItemCommand.Subtitles); return subtitles.DeleteAsync(stream); },
                        Reload = subtitles.ReadReloadAsync,
                        AcceptReload = subtitles.AcceptReload,
                        SupportsForcedOnly = subtitles.SupportsForcedOnly,
                        DownloadProvidesConfirmation = subtitles.DownloadProvidesConfirmation,
                        Upload = subtitles.SupportsUpload ? subtitles.UploadAsync : null,
                        CanUpload = () => subtitles.CanUpload && shell.MenuPermissionsFor(session).CanUploadSubtitles == true
                    });
                }
                var dialog = new SubtitleDialog(full, targets, () => PageIsCurrent() && session.IsAvailable)
                {
                    XamlRoot = root
                };
                void AvailabilityChanged(object? sender, EventArgs args) =>
                    owner.DispatcherQueue.TryEnqueue(dialog.RefreshUploadAvailability);
                foreach (var subtitles in operations)
                {
                    subtitles.AvailabilityChanged += AvailabilityChanged;
                    subtitles.StartObservingAvailability();
                }
                try { await dialog.ShowAsync(); }
                finally
                {
                    foreach (var subtitles in operations)
                    {
                        subtitles.StopObservingAvailability();
                        subtitles.AvailabilityChanged -= AvailabilityChanged;
                    }
                }

                // 这一页上「字幕」那个下拉列的是这个文件的轨道，动过就得重读一遍，否则新下的那条挑不到。
                if ((dialog.Touched || dialog.NeedsRefresh) && session.IsAvailable && PageIsCurrent()) changed?.Invoke();
            }
            finally
            {
                owner.Unloaded -= OnOwnerUnloaded;
                if (page is not null) page.Unloaded -= OnPageUnloaded;
            }
        });

    /// <summary>
    /// 识别：打开那张表，让人把候选挑一条落下来（照 Emby 网页端 <c>components/itemidentifier</c> 做的那一张）。
    /// <para>
    /// 先按 id 把这个条目重新问一遍 —— 表顶上「路径」那一行要的是服务器上这个文件，而卡片那一份来自列表
    /// 接口，不带路径。
    /// </para>
    /// <para>
    /// 搜、落地、移除识别三件事由那张表自己按下按钮时调回来（三个委托），而不是「选好了再回来一次做」：
    /// 一次打开可能搜好几轮、试几条再落地，拆成「对话框返回一个选择」的形状反而要在这里重放一遍那几步。
    /// </para>
    /// </summary>
    private static Task IdentifyAsync(
        EmbySessionScope session,
        IShellActions shell,
        FrameworkElement owner,
        CardItem card,
        Action? changed) =>
        GuardAsync(shell, "识别失败", async () =>
        {
            if (Root(owner) is not { } root) return;

            var item = card.Item;

            var full = await AskAsync(session, (client, token) =>
                    client.GetItemAsync(item.Id, token, EmbyFields.Files))
                .ConfigureAwait(true);

            var dialog = new IdentifyDialog(
                item,
                full.Path,
                () => AskAsync(session, (client, token) => client.GetExternalIdInfosAsync(item.Id, token)),
                query => AskAsync(session, (client, token) => client.SearchRemoteAsync(item.Type, query, token)),
                session.Connection.IsJellyfin ? null : result => result.ImageUrl is { Length: > 0 } url
                    ? FetchAsync(session, (client, token) =>
                        client.GetRemoteSearchImageAsync(url, result.SearchProviderName, token))
                    : Task.FromResult<byte[]?>(null),
                (result, replaceImages) => TellAsync(session, (client, token) =>
                    client.ApplyRemoteSearchResultAsync(item.Id, result, replaceImages, token), shell, ItemCommand.Identify),
                session.Connection.IsJellyfin ? null : () => TellAsync(session, (client, token) => client.ResetMetadataAsync(item.Id, token), shell, ItemCommand.Identify))
            {
                XamlRoot = root
            };

            await dialog.ShowAsync();

            // 表里改过服务器上的东西才重读这一页 —— 打开看了一眼、搜了两轮就关掉，那张卡片一个像素都不必动。
            if (!session.IsAvailable || !dialog.Touched) return;

            shell.Notify($"已更新「{item.Name}」的识别");
            changed?.Invoke();
        });

    /// <summary>
    /// 移除识别：「更多」菜单上那一条。把服务器上这个条目的元数据整个重置掉（<c>POST /Items/Metadata/Reset</c>）。
    /// <para>
    /// 先问一句再发 —— 这不是「刷新元数据」那条「缺什么补什么」，重置会把现有的元数据整份换掉，手改过的片名、
    /// 简介和分级一起没掉。话在 Core（<see cref="ItemIdentify.RemovePrompt"/>），和识别表里那一段共用同一句：
    /// 同一个动作在两处各写一句，迟早一处说轻了。
    /// </para>
    /// <para>
    /// 做完必须重读这一页：卡片上的片名和简介都来自被重置掉的那一份，不重读就还挂着旧字。
    /// </para>
    /// </summary>
    private static Task ResetMetadataAsync(
        EmbySessionScope session,
        IShellActions shell,
        FrameworkElement owner,
        CardItem card,
        Action? changed) =>
        GuardAsync(shell, "移除识别失败", async () =>
        {
            if (Root(owner) is not { } root) return;

            var item = card.Item;

            var agreed = await ConfirmDialog.ForLibrary(owner)(
                $"移除「{item.Name}」的识别", ItemIdentify.RemovePrompt(item.Name), "移除识别").ConfigureAwait(true);
            if (!agreed) return;

            await TellAsync(session, (client, token) => client.ResetMetadataAsync(item.Id, token),
                shell, ItemCommand.ResetMetadata).ConfigureAwait(true);

            shell.Notify($"已移除「{item.Name}」的识别");
            changed?.Invoke();
        });

    /// <summary>
    /// 刷新元数据信息：先照 Emby 网页端那张表问一遍（一档刷新模式加两颗替换开关），再按选的那一档发出去。
    /// <para>
    /// 这一条从前是「缺什么补什么、现有的一个字不动」直接发、什么都不问；改成先弹表，是因为同一张表上还有
    /// 「替换所有元数据」那一档 —— 它会把现有元数据盖掉，而那正是用户按下这一条时最该先看见的一件事。服务器
    /// 在后台做，这里只报「已请求」，说「已刷新」是替服务器说话。
    /// </para>
    /// </summary>
    private static Task RefreshAsync(
        EmbySessionScope session,
        IShellActions shell,
        FrameworkElement owner,
        CardItem card) =>
        session.Connection.IsFnNas
            ? FnNasRefreshAsync(session, shell, owner, card)
            : GuardAsync(shell, "刷新元数据失败", async () =>
        {
            if (Root(owner) is not { } root) return;

            var dialog = new RefreshMetadataDialog(!session.Connection.IsJellyfin) { XamlRoot = root };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

            await TellAsync(session, (client, token) => client.RefreshItemAsync(
                    card.Item.Id, dialog.Mode, dialog.ReplaceImages, dialog.ReplaceThumbnails, token), shell, ItemCommand.RefreshMetadata)
                .ConfigureAwait(true);

            shell.Notify($"已请求刷新「{card.Item.Name}」的元数据，服务器在后台处理");
        });

    /// <summary>重新扫描媒体库：整台服务器扫一遍，也就是网页控制台里那颗按钮。管理员账号才用得了。</summary>
    private static void ScanLibrary(EmbySessionScope session, IShellActions shell) =>
        _ = GuardAsync(shell, "扫描媒体库失败", async () =>
        {
            await TellAsync(session, (client, token) => client.ScanLibraryAsync(token), shell, ItemCommand.ScanLibrary).ConfigureAwait(true);
            shell.Notify("已开始扫描媒体库，服务器在后台处理");
        });

    /// <summary>
    /// 从继续观看中移除。进度留着 —— 下次打开这个条目照旧从上次的地方接着播，它只是不再列在那一排里。
    /// <para>
    /// 做完必须重读这一页：这张卡片要从屏上消失，而「消失」是打不出补丁的。
    /// </para>
    /// </summary>
    private static void HideFromResume(
        EmbySessionScope session,
        IShellActions shell,
        CardItem card,
        Action? changed) =>
        Run(
            session,
            shell,
            "从继续观看中移除失败",
            (client, token) => client.HideFromResumeAsync(card.Item.Id, hide: true, token),
            _ =>
            {
                shell.Notify($"已把「{card.Item.Name}」从继续观看中移除");
                changed?.Invoke();
            });

    /// <summary>
    /// 删除。<b>连磁盘上的文件一起删，删完没得恢复</b>，所以先问一句，而且那句话里要写清删的是什么、删到哪一步。
    /// <para>
    /// 确认框那颗默认键是「取消」（见 <see cref="ConfirmDialog"/>），所以一次误敲回车不会删掉一部电影。
    /// </para>
    /// </summary>
    private static Task DeleteAsync(
        EmbySessionScope session,
        IShellActions shell,
        FrameworkElement owner,
        CardItem card,
        Action? changed,
        Action<CardItem>? removed) =>
        session.Connection.IsFnNas
            ? FnNasDeleteAsync(session, shell, owner, card, changed, removed)
            : GuardAsync(shell, "删除失败", async () =>
        {
            var item = card.Item;

            // 问话本身在 Core（ItemMenu.DeletePrompt）：这是唯一一句「按下去就没得恢复」的话，而一叠单集要多
            // 说一句「里面的所有单集都会被删除」—— 少了它，一次点击和用户以为的事情差着二十四个文件。
            var (title, body) = ItemMenu.DeletePrompt(item);

            var agreed = await ConfirmDialog.ForLibrary(owner)(title, body, "删除").ConfigureAwait(true);

            if (!agreed) return;

            await TellAsync(session, (client, token) => client.DeleteItemAsync(item.Id, token), shell, ItemCommand.Delete).ConfigureAwait(true);

            shell.Notify($"已删除「{item.Name}」");
            if (removed is not null) removed(card);
            else changed?.Invoke();
            shell.RefreshFavorites();
        });
}
