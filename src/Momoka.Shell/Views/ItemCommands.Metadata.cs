using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.Views;

internal static partial class ItemCommands
{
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
        session.Connection.Capabilities.UsesNativeLayout
            ? FnNasEditAsync(session, shell, owner, card, changed)
            : GuardAsync(shell, "编辑元数据失败", async () =>
        {
            if (Root(owner) is not { } root) return;

            var item = card.Item;
            if (session.Connection.Capabilities.UsesEmbyMetadataEditor)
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
}
