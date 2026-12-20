using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.FnNas;
using Momoka.MoviePilot;
using Momoka.Shell.Platform;
using Momoka.Shell.Presentation;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

internal static partial class ItemCommands
{
    private const string FnNasLanguage = "zh-CN";
    private static Task FnNasMatchAsync(
        EmbySessionScope session,
        IShellActions shell,
        FrameworkElement owner,
        CardItem card,
        Action? changed) =>
        GuardAsync(shell, "手动匹配失败", async () =>
        {
            if (Root(owner) is not { } root) return;

            var item = card.Item;
            var files = await AskAsync(session, (client, token) =>
                client.FnNas.GetItemFilesAsync(client.FnNasConnection, item.Id, token)).ConfigureAwait(true);
            var versions = files.Select(FnNasVersion.From).ToList();

            var dialog = new FnNasMatchDialog(item.Name, async (source, keyword, cancellationToken) =>
            {
                session.ThrowIfUnavailable();
                var found = await session.ExecuteAsync((client, token) => client.FnNas.SearchScrapAsync(
                        client.FnNasConnection,
                        FnNasItemActions.SearchScrap(item.Id, source, keyword, FnNasLanguage), token), cancellationToken)
                    .ConfigureAwait(true);
                cancellationToken.ThrowIfCancellationRequested();
                session.ThrowIfUnavailable();
                return found.Select(FnNasScrapResult.From).Where(result => result.SourceId.Length > 0).ToList();
            })
            {
                XamlRoot = root
            };

            if (await dialog.ShowAsync() != ContentDialogResult.Primary || dialog.Selected is not { } selected) return;

            var body = FnNasItemActions.Rescrap(item, selected.Result, versions);
            await TellAsync(session, (client, token) =>
                client.FnNas.RescrapAsync(client.FnNasConnection, body, token), shell, ItemCommand.FnNasMatch).ConfigureAwait(true);

            shell.Notify($"已提交「{item.Name}」的手动匹配，服务器在后台处理");
            changed?.Invoke();
        });
}
