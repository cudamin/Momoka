using Microsoft.UI.Xaml.Controls;
using Momoka.Emby;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>
/// 「更多」菜单上的「移除识别…」（2026-11-28 用户令）：把服务器上这个条目的元数据整个重置掉
/// （<c>POST /Items/Metadata/Reset</c>）。这里跑的是生产那条命令本身 —— 真实 <c>ItemCommands.Server.cs</c>
/// 的 <c>ResetMetadataAsync</c>（构建时原样提取）、真实 <c>ConfirmDialog</c> 与 <c>EmbyClient</c>，
/// 传输层是登记过端点的替身。
/// <para>
/// 要盯住的三件事：①没确认之前一个请求都不许发；②确认之后只发这一趟、只点名这一个条目，成了报一句
/// 「已移除」并让这一页重读；③被服务器或权限拒绝时如实报错，不算改动、也不重读 —— 那一页要是跟着重读，
/// 屏上就像「重置过了」。
/// </para>
/// </summary>
internal static class ResetMetadataCommandTests
{
    public static void Register()
    {
        Test("移除识别：先问一句，取消就一个请求都不发", () =>
        {
            using var f = new DeleteFixture(MediaServerKind.Emby);
            f.Dialogs.ConfirmResult = ContentDialogResult.None;
            var changed = 0;

            f.Await(f.Command("ResetMetadataAsync", () => changed++, f.RemovedCallback()));

            var dialog = f.Dialogs.Confirmations.Single();
            Assert.Equal("移除「anonymous movie」的识别", dialog.Title);
            Assert.Equal(ItemIdentify.RemovePrompt("anonymous movie"), (string)dialog.Content!);
            Assert.Equal("移除识别", dialog.PrimaryButtonText);
            Assert.Equal(0, f.Transport.ResetWrites);
            Assert.Equal(0, changed);
            Assert.Equal(0, f.Actions.Notices.Count);
        });

        Test("移除识别：确认后只重置这一个条目，报一句已移除并重读这一页", () =>
        {
            using var f = new DeleteFixture(MediaServerKind.Emby);
            var changed = 0;

            f.Await(f.Command("ResetMetadataAsync", () => changed++, f.RemovedCallback()));

            Assert.Equal(1, f.Transport.ResetWrites);
            Assert.Equal(1, changed);
            Assert.Equal(0, f.Removed);
            Assert.Equal(0, f.Actions.Refreshes);
            var notice = f.Actions.Notices.Single();
            Assert.Contains("已移除「anonymous movie」的识别", notice.Message);
            Assert.Equal("Informational", notice.Severity);
            // 重置之后屏上那个片名就来自被清掉的那一份：没重读的详情页还挂着旧字。
            var item = f.Card.Item;
            Assert.Equal("anonymous movie", item.Name);
        });

        Test("移除识别：服务器拒绝时如实报错，不算改动也不重读", () =>
        {
            using var f = new DeleteFixture(MediaServerKind.Emby);
            f.Transport.ResetStatus = System.Net.HttpStatusCode.InternalServerError;
            var changed = 0;

            f.Await(f.Command("ResetMetadataAsync", () => changed++, f.RemovedCallback()));

            Assert.Equal(1, f.Transport.ResetWrites);
            Assert.Equal(0, changed);
            var notice = f.Actions.Notices.Single();
            Assert.Contains("移除识别失败", notice.Message);
            Assert.Equal("Error", notice.Severity);
        });

        Test("移除识别：确认后权限降级不发请求，报一句要重新核对权限", () =>
        {
            using var f = new DeleteFixture(MediaServerKind.Emby);
            f.Actions.Permissions = new ItemMenuPermissions(IsAdministrator: false);
            var changed = 0;

            f.Await(f.Command("ResetMetadataAsync", () => changed++, f.RemovedCallback()));

            // 问话发生在权限核对之前（那一下是本地对话框，不碰服务器），所以先看到一句问话。
            Assert.Equal(1, f.Dialogs.Confirmations.Count);
            Assert.Equal(0, f.Transport.ResetWrites);
            Assert.Equal(0, changed);
            Assert.Contains("当前账号已不允许此操作", f.Actions.Notices.Single().Message);
        });
    }
}
