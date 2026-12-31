using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.FnNas;
using Momoka.Playback;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.Views;

/// <summary>
/// 飞牛「更多」菜单上那几件事。菜单行由 <see cref="ItemMenu"/> 排，这里把它们接到官方前端核对过的
/// <c>item/*</c>、<c>scrap/*</c> 接口上；Emby/Jellyfin 的同一批命令仍留在 <c>ItemCommands.Server.cs</c>。
/// </summary>
internal static partial class ItemCommands
{
    private static readonly ConditionalWeakTable<object, HashSet<string>> ContinueRemovals = new();

    private static Task FnNasRemoveContinueAsync(
        EmbySessionScope session,
        IShellActions shell,
        FrameworkElement owner,
        CardItem card,
        Action? changed) =>
        GuardAsync(shell, "从继续观看移除失败", async () =>
        {
            var item = card.Item;
            if (!session.Connection.Capabilities.UsesNativeLayout || !card.IsCurrent || !card.AllowResumeRemoval
                || !item.IsFnNasResumeRecord || string.IsNullOrWhiteSpace(item.Id)) return;
            var pending = ContinueRemovals.GetValue(session.UserStateOwner, static _ => new(StringComparer.Ordinal));
            lock (pending)
                if (!pending.Add(item.Id)) return;
            try
            {
                var identity = item.IdentityKey;
                // 官方 0.9.8 删除 play/list 的 guid，没有 HideFromResume 或 ts:0。
                // 增加确认是有意保护播放记录；服务端断点语义尚无真实写入证据。
                if (!await ConfirmDialog.ForLibrary(owner)("从继续观看移除",
                        $"将删除「{item.Name}」的这条播放记录，并从继续观看中移除。此操作可能影响断点续播。", "移除")
                    .ConfigureAwait(true)) return;
                if (!card.IsCurrent || card.Item.IdentityKey != identity || !card.AllowResumeRemoval
                    || !card.Item.IsFnNasResumeRecord) return;
                await TellAsync(session, (client, token) => client.RemoveFnNasContinueWatchingAsync(item.Id, token),
                    shell, ItemCommand.RemoveContinueWatching).ConfigureAwait(true);
                shell.Notify($"已从继续观看移除「{item.Name}」");
                // 只重读该页，不调用媒体删除/Remember，也不猜测服务器返回的进度。
                changed?.Invoke();
            }
            finally
            {
                lock (pending) pending.Remove(item.Id);
            }
        });

    private static Task FnNasRefreshAsync(
        EmbySessionScope session,
        IShellActions shell,
        FrameworkElement owner,
        CardItem card) =>
        GuardAsync(shell, "刷新元数据失败", async () =>
        {
            if (Root(owner) is not { } root) return;

            // 飞牛的刷新只有两档，没有「替换现有图像／缩略图」这两颗开关；把 Emby 那两行藏起来，
            // 免得用户以为它们会生效。
            var dialog = new RefreshMetadataDialog(supportsThumbnailReplacement: false, supportsImageReplacement: false)
            {
                XamlRoot = root
            };
            // 人物只走 person/refresh（正文 guid + refresh_mode），和条目的 item/refresh 不同。
            if (card.Item.Type == EmbyItemType.Person)
            {
                if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
                var personBody = FnNasItemActions.PersonRefresh(card.Item.Id, FnNasItemActions.RefreshMode(dialog.Mode));
                await TellAsync(session, (client, token) => client.FnNas.RefreshPersonAsync(
                        client.FnNasConnection, personBody, token), shell, ItemCommand.RefreshMetadata).ConfigureAwait(true);
                shell.Notify($"已请求刷新「{card.Item.Name}」的元数据，服务器在后台处理");
                return;
            }
            // 媒体库卡片的刷新走 mdb/refresh（正文 mdb_guid + refresh_mode），不是条目的 item/refresh。
            if (card.Item.Type == EmbyItemType.CollectionFolder)
            {
                if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
                var libraryBody = FnNasItemActions.RefreshLibrary(card.Item.Id, FnNasItemActions.RefreshMode(dialog.Mode));
                await TellAsync(session, (client, token) => client.FnNas.RefreshLibraryAsync(
                        client.FnNasConnection, libraryBody, token), shell, ItemCommand.RefreshMetadata).ConfigureAwait(true);
                shell.Notify($"已请求刷新「{card.Item.Name}」的元数据，服务器在后台处理");
                return;
            }
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

            var body = FnNasItemActions.Refresh(card.Item.Id, FnNasItemActions.RefreshMode(dialog.Mode));
            await TellAsync(session, (client, token) =>
                client.FnNas.RefreshItemAsync(client.FnNasConnection, body, token), shell, ItemCommand.RefreshMetadata).ConfigureAwait(true);

            shell.Notify($"已请求刷新「{card.Item.Name}」的元数据，服务器在后台处理");
        });

    private static Task FnNasEditAsync(
        EmbySessionScope session,
        IShellActions shell,
        FrameworkElement owner,
        CardItem card,
        Action? changed) =>
        GuardAsync(shell, "编辑元数据失败", async () =>
        {
            if (Root(owner) is not { } root) return;

            var item = card.Item;
            // 人物有独立的 person/getEditDetail 与 saveEditDetail，字段只有名称、简介与是否官方。
            if (item.Type == EmbyItemType.Person)
            {
                var personDetail = await AskAsync(session, (client, token) =>
                    client.FnNas.GetPersonEditDetailAsync(client.FnNasConnection, item.Id, token)).ConfigureAwait(true);
                var personDialog = new FnNasPersonEditDialog(personDetail, body => TellAsync(session, (client, token) =>
                    client.FnNas.SavePersonEditDetailAsync(client.FnNasConnection, body, token), shell, ItemCommand.EditMetadata))
                { XamlRoot = root };
                await personDialog.ShowAsync();
                if (!personDialog.Changed) return;

                shell.Notify($"已保存「{personDialog.Edit.Name}」的元数据");
                changed?.Invoke();
                return;
            }

            var detail = await AskAsync(session, (client, token) =>
                client.FnNas.GetItemEditDetailAsync(client.FnNasConnection, item.Id, token)).ConfigureAwait(true);

            var dialog = new FnNasMetadataDialog(detail, body => TellAsync(session, (client, token) =>
                client.FnNas.SaveItemEditDetailAsync(client.FnNasConnection, body, token), shell, ItemCommand.EditMetadata))
            { XamlRoot = root };
            await dialog.ShowAsync();
            if (!dialog.Changed) return;

            shell.Notify($"已保存「{dialog.Edit.Name}」的元数据");
            changed?.Invoke();
        });

    private static Task FnNasManageEpisodesAsync(
        EmbySessionScope session,
        IShellActions shell,
        FrameworkElement owner,
        CardItem card,
        Action? changed) =>
        GuardAsync(shell, "管理剧集失败", async () =>
        {
            if (Root(owner) is not { } root) return;
            var item = card.Item;
            if (item.Type != EmbyItemType.Season) return;

            var files = await AskAsync(session, (client, token) =>
                client.FnNas.GetItemFilesAsync(client.FnNasConnection, item.Id, token)).ConfigureAwait(true);
            var episodes = FnNasManageEpisodes.Create(item.Name, item.FnNasTrimId ?? "", files);
            if (episodes.Rows.Count == 0)
            {
                shell.Notify($"服务器上没有「{item.Name}」的剧集文件", InfoBarSeverity.Warning);
                return;
            }

            var dialog = new FnNasManageEpisodesDialog(episodes,
                body => TellAsync(session, (client, token) => client.FnNas.BatchRescrapAsync(
                    client.FnNasConnection, body, token), shell, ItemCommand.FnNasManageEpisodes),
                (deleteFile, mediaGuids) => TellAsync(session, (client, token) => client.FnNas.BatchDeleteMediaAsync(
                    client.FnNasConnection, FnNasItemActions.BatchDeleteMedia(deleteFile, mediaGuids), token),
                    shell, ItemCommand.FnNasManageEpisodes))
            { XamlRoot = root };
            await dialog.ShowAsync();
            if (!dialog.Changed) return;

            shell.Notify(dialog.Summary.Length > 0 ? dialog.Summary : $"已更新「{item.Name}」的剧集");
            changed?.Invoke();
            shell.RefreshFavorites();
        });

    private static Task FnNasLibraryFilesAsync(EmbySessionScope session, IShellActions shell, FrameworkElement owner,
        CardItem card, Action? changed) =>
        GuardAsync(shell, "打开库文件视图失败", () =>
        {
            if (card.Item.Type != EmbyItemType.CollectionFolder) return Task.CompletedTask;
            shell.OpenFnNasLibraryFiles(session, card.Item, owner, changed);
            return Task.CompletedTask;
        });

    private static Task FnNasLibrarySettingsAsync(EmbySessionScope session, IShellActions shell, CardItem card) =>
        GuardAsync(shell, "打开库设置失败", () =>
        {
            if (card.Item.Type != EmbyItemType.CollectionFolder) return Task.CompletedTask;
            shell.OpenFnNasLibrarySettings(session, card.Item);
            return Task.CompletedTask;
        });

    /// <summary>文件视图单文件手动匹配：关掉文件视图后由调用方弹出匹配表并提交单文件 rescrap。</summary>
    internal static Task FnNasMatchFileAsync(EmbySessionScope session, IShellActions shell, FrameworkElement owner,
        FnNasRemovedFile entry, Action? changed) =>
        GuardAsync(shell, "手动匹配失败", async () =>
        {
            if (Root(owner) is not { } root) return;
            var dialog = new FnNasMatchDialog(entry.Name, async (source, keyword, cancellationToken) =>
            {
                session.ThrowIfUnavailable();
                var found = await session.ExecuteAsync((client, token) => client.FnNas.SearchScrapAsync(
                        client.FnNasConnection,
                        FnNasItemActions.SearchScrap(entry.Guid, source, keyword, FnNasLanguage), token), cancellationToken)
                    .ConfigureAwait(true);
                cancellationToken.ThrowIfCancellationRequested();
                session.ThrowIfUnavailable();
                return found.Select(FnNasScrapResult.From).Where(result => result.SourceId.Length > 0).ToList();
            })
            { XamlRoot = root };

            if (await dialog.ShowAsync() != ContentDialogResult.Primary || dialog.Selected is not { } selected) return;

            var body = FnNasItemActions.FileRescrap(entry.Guid, selected.Result, entry.MediaGuid, entry.SeasonNumber, entry.EpisodeNumber);
            await TellAsync(session, (client, token) =>
                client.FnNas.RescrapAsync(client.FnNasConnection, body, token), shell, ItemCommand.FnNasMatch).ConfigureAwait(true);

            shell.Notify($"已提交「{entry.Name}」的手动匹配，服务器在后台处理");
            changed?.Invoke();
        });

    private static Task FnNasVersionsAsync(
        EmbySessionScope session,
        IShellActions shell,
        FrameworkElement owner,
        CardItem card,
        Action? changed,
        Action<CardItem>? removed = null) =>
        GuardAsync(shell, "读取版本失败", async () =>
        {
            if (Root(owner) is not { } root) return;

            var item = card.Item;
            var files = await AskAsync(session, (client, token) =>
                client.FnNas.GetItemFilesAsync(client.FnNasConnection, item.Id, token)).ConfigureAwait(true);
            var versions = files.Select(FnNasVersion.From).Where(version => version.Path.Length > 0).ToList();
            if (versions.Count == 0)
            {
                shell.Notify($"服务器上没有「{item.Name}」的版本信息", InfoBarSeverity.Warning);
                return;
            }

            var allowRemoval = shell.FnNasRemovalAvailable && ItemMenu.Allows(ItemCommand.RemoveFromLibrary,
                shell.MenuPermissionsFor(session), session.Connection.Capabilities, item);
            var dialog = new FnNasVersionsDialog(item.Name, versions, allowRemoval) { XamlRoot = root };
            var result = await dialog.ShowAsync();
            if (result == ContentDialogResult.Secondary && allowRemoval && dialog.Selected is { } selected)
            {
                await FnNasRemoveConfirmedAsync(session, shell, owner, card, files.Select(FnNasVersion.From).ToArray(),
                    selected.MediaGuid, changed, removed).ConfigureAwait(true);
                return;
            }
            if (result != ContentDialogResult.Primary || dialog.Selected is not { } chosen) return;
            if (chosen.MediaGuid.Length == 0)
            {
                shell.Notify("这一版没有文件标识，无法单独删除", InfoBarSeverity.Warning);
                return;
            }

            var (title, body) = ("删除这个版本",
                $"将从服务器磁盘删除「{chosen.Path}」。此操作无法撤销。"
                    + (versions.Count == 1 ? "这是这个条目的最后一个版本，删除后条目会一起移除。" : ""));
            if (!await ConfirmDialog.ForLibrary(owner)(title, body, "删除").ConfigureAwait(true)) return;

            await TellAsync(session, (client, token) => client.FnNas.DeleteItemAsync(
                    client.FnNasConnection, item.Id, FnNasItemActions.Delete(deleteFile: true, [chosen.MediaGuid]), token), shell, ItemCommand.ManageVersions)
                .ConfigureAwait(true);

            item.MediaSources.RemoveAll(source => source.Id == chosen.MediaGuid);
            shell.Notify($"已删除「{item.Name}」的一个版本");
            if (versions.Count == 1 && files.Count == 1 && removed is not null) removed(card);
            else changed?.Invoke();
            shell.RefreshFavorites();
        });

    private static Task FnNasUnmatchAsync(
        EmbySessionScope session,
        IShellActions shell,
        FrameworkElement owner,
        CardItem card,
        Action? changed) =>
        GuardAsync(shell, "解除匹配失败", async () =>
        {
            var item = card.Item;
            var agreed = await ConfirmDialog.ForLibrary(owner)("解除匹配",
                $"将清除「{item.Name}」现有的元数据，并断开与当前匹配影片的关联。此操作无法撤销。", "解除匹配")
                .ConfigureAwait(true);
            if (!agreed) return;

            await TellAsync(session, (client, token) =>
                client.FnNas.UnscrapAsync(client.FnNasConnection, item.Id, token), shell, ItemCommand.FnNasUnmatch).ConfigureAwait(true);

            shell.Notify($"已解除「{item.Name}」的匹配");
            changed?.Invoke();
            shell.RefreshFavorites();
        });

    private static Task FnNasRestartAsync(EmbySessionScope session, IShellActions shell, CardItem card) =>
        GuardAsync(shell, "重新播放失败", async () =>
        {
            var item = card.Item;
            if (!session.Connection.Capabilities.UsesNativeLayout || !session.IsAvailable || !card.IsCurrent
                || !card.AllowResumeRemoval || !item.IsFnNasResumeRecord || string.IsNullOrWhiteSpace(item.Id)
                || !ReferenceEquals(item.Source?.UserStateOwner, session.UserStateOwner)) return;
            var identity = item.IdentityKey;
            var itemId = item.Id;
            var mediaGuid = item.MediaSources.FirstOrDefault()?.Id ?? "";
            // 官方 RestartPlay：先 POST play/record ts:0 把服务器断点归零，成功后从头起播（ExactStart 跳过续播点）。
            await TellAsync(session, (client, token) => client.FnNas.ReportPlaybackAsync(client.FnNasConnection,
                FnNasItemActions.RestartRecord(itemId, mediaGuid), token), shell, ItemCommand.RestartPlay).ConfigureAwait(true);
            if (!session.IsAvailable || !card.IsCurrent || !card.AllowResumeRemoval || !item.IsFnNasResumeRecord
                || item.Id != itemId || item.IdentityKey != identity
                || !ReferenceEquals(item.Source?.UserStateOwner, session.UserStateOwner)) return;
            var choice = new PlaybackChoice(null, null, null, false, 0) { ExactStart = true };
            await shell.PlayAsync(item, choice: choice).ConfigureAwait(true);
        });

    private static Task FnNasScanLibraryAsync(EmbySessionScope session, IShellActions shell, CardItem card) =>
        GuardAsync(shell, "扫描媒体库失败", async () =>
        {
            var item = card.Item;
            if (item.Type != EmbyItemType.CollectionFolder || string.IsNullOrWhiteSpace(item.Id)) return;
            await TellAsync(session, (client, token) => client.FnNas.ScanLibraryAsync(client.FnNasConnection, item.Id, null, token),
                shell, ItemCommand.ScanLibrary).ConfigureAwait(true);
            shell.Notify($"已提交扫描「{item.Name}」，服务器在后台处理");
        });

    private static Task FnNasLibraryPosterAsync(EmbySessionScope session, IShellActions shell, FrameworkElement owner,
        CardItem card, Action? changed) =>
        GuardAsync(shell, "编辑库封面失败", async () =>
        {
            if (Root(owner) is not { } root) return;
            var item = card.Item;
            var dialog = new FnNasLibraryPosterDialog(item.Name,
                () => AskAsync(session, (client, token) => client.FnNas.GetLibraryPosterAsync(client.FnNasConnection, item.Id, token)),
                (bytes, filename) => AskAsync(session, (client, token) =>
                    client.FnNas.UploadLibraryPosterAsync(client.FnNasConnection, bytes, filename, token)),
                (type, poster) => TellAsync(session, (client, token) => client.FnNas.SetLibraryPosterAsync(
                    client.FnNasConnection, FnNasItemActions.SetLibraryPoster(item.Id, type, poster), token),
                    shell, ItemCommand.FnNasLibraryPoster))
            { XamlRoot = root };
            await dialog.ShowAsync();
            if (!dialog.Changed) return;
            shell.Notify($"已保存「{item.Name}」的封面");
            changed?.Invoke();
        });
    private static Task FnNasDeleteAsync(
        EmbySessionScope session,
        IShellActions shell,
        FrameworkElement owner,
        CardItem card,
        Action? changed,
        Action<CardItem>? removed) =>
        GuardAsync(shell, "删除失败", async () =>
        {
            var item = card.Item;
            if (Root(owner) is not { } root) return;

            // 官方 0.9.8 删除确认是两键：危险键「移出并删除文件」（delete_file=1）与「仅移出媒体库」（delete_file=0）。
            var (title, _) = ItemMenu.DeletePrompt(item);
            var body = $"将从媒体库中移出「{item.Name}」。「移出并删除文件」会同时删除服务器磁盘上的文件，此操作无法撤销。"
                + (item.Type is EmbyItemType.Series or EmbyItemType.Season ? "里面的所有单集都会被处理。" : "");
            var dialog = new ContentDialog
            {
                XamlRoot = root,
                RequestedTheme = ThemeHost.Current.IsDark ? ElementTheme.Dark : ElementTheme.Light,
                Title = title,
                Content = body,
                PrimaryButtonText = "移出并删除文件",
                SecondaryButtonText = "仅移出媒体库",
                CloseButtonText = Localization.UiText.Translate("取消"),
                PrimaryButtonStyle = (Style)Application.Current.Resources["EgDialogDangerButtonStyle"],
                SecondaryButtonStyle = (Style)Application.Current.Resources["EgDialogSecondaryButtonStyle"],
                DefaultButton = ContentDialogButton.Close,
                Style = (Style)Application.Current.Resources["EgPosterDialogStyle"]
            };
            ContentDialogResult result;
            try
            {
                result = await dialog.ShowAsync();
            }
            catch (Exception error)
            {
                Log.Warn(Category, "无法显示删除确认对话框", error);
                return;
            }
            if (result is not (ContentDialogResult.Primary or ContentDialogResult.Secondary)) return;
            var deleteFile = result == ContentDialogResult.Primary;

            await TellAsync(session, (client, token) => client.FnNas.DeleteItemAsync(
                    client.FnNasConnection, item.Id, FnNasItemActions.Delete(deleteFile, []), token), shell, ItemCommand.Delete)
                .ConfigureAwait(true);

            shell.Notify(deleteFile ? $"已移出并删除「{item.Name}」" : $"已将「{item.Name}」移出媒体库");
            if (removed is not null) removed(card);
            else changed?.Invoke();
            shell.RefreshFavorites();
        });

}
