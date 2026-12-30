using System.Runtime.CompilerServices;
using Momoka.Emby;
using Momoka.Playback;
using Momoka.Shell.Localization;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.Views;

/// <summary>
/// 媒体库播放与扫描，以及条目或媒体库的原生转换表单。
/// <para>
/// 媒体库播放先展开可播视频再交给播放器（<see cref="ItemBatchPlayback.CollectAsync"/>），
/// 转换与扫描提交服务器后台处理。动作显隐归 <see cref="ItemMenu"/>，这里负责执行与生命周期。
/// </para>
/// </summary>
internal static partial class ItemCommands
{
    private sealed class ConversionOperations
    {
        internal HashSet<string> Active { get; } = new(StringComparer.Ordinal);
        internal HashSet<string> Uncertain { get; } = new(StringComparer.Ordinal);
    }

    private static readonly ConditionalWeakTable<object, ConversionOperations> ConversionStates = new();

    /// <summary>
    /// 播放 / 随机播放一张媒体库卡片：先把这个库里的视频收齐，再整列交给播放器。
    /// <para>
    /// 收集是异步的，而卡片可能在这段时间里被回收或换了账号 —— 收齐之后要按身份再核对一次；
    /// 取消与断线沿用会话的生命周期。空库在提示条上明说，不弹一张空播放页。
    /// </para>
    /// </summary>
    private static Task PlayLibraryAsync(EmbySessionScope session, IShellActions shell, CardItem card, bool shuffle) =>
        GuardAsync(shell, shuffle ? "随机播放失败" : "播放失败", async () =>
        {
            var item = card.Item;
            var identity = item.IdentityKey;
            bool Current() => card.IsCurrent && card.Item.IdentityKey == identity && session.IsAvailable;

            var collected = await ItemBatchPlayback.CollectAsync(session, [item], Current, session.Lifetime)
                .ConfigureAwait(true);
            if (!Current()) return;

            if (collected.Count == 0)
            {
                shell.Notify($"「{item.Name}」没有可播放的内容", InfoBarSeverity.Warning);
                return;
            }

            var queue = collected.ToArray();
            if (shuffle)
                for (var index = queue.Length - 1; index > 0; index--)
                {
                    var swap = Random.Shared.Next(index + 1);
                    (queue[index], queue[swap]) = (queue[swap], queue[index]);
                }

            await shell.PlayAsync(queue[0], episodes: new UserPlaybackQueue(queue)).ConfigureAwait(true);
        });

    /// <summary>读取当前服务器的转换选项，确认后为这张卡片提交一次后台转换任务。</summary>
    private static Task ConvertLibraryAsync(EmbySessionScope session, IShellActions shell, FrameworkElement owner, CardItem card) =>
        GuardAsync(shell, "转换失败", async () =>
        {
            if (Root(owner) is not { } root || !card.IsCurrent) return;
            var item = card.Item;
            var identity = item.IdentityKey;
            var revision = session.PermissionRevision;
            var ids = new[] { item.Id };
            var state = ConversionStates.GetOrCreateValue(session.UserStateOwner);
            lock (state)
                if (!state.Active.Add(item.Id)) return;
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(session.Lifetime);
            var revoked = 0;
            // A ContentDialog can reparent the invoking element; the page owns the visit.
            FrameworkElement visit = owner;
            for (var parent = VisualTreeHelper.GetParent(owner); parent is not null; parent = VisualTreeHelper.GetParent(parent))
                if (parent is Page page) { visit = page; break; }
            bool Current() => Volatile.Read(ref revoked) == 0 && !lifetime.IsCancellationRequested
                && card.IsCurrent && card.Item.IdentityKey == identity && session.IsAvailable
                && session.PermissionRevision == revision;
            void Revoke()
            {
                Interlocked.Exchange(ref revoked, 1);
                lifetime.Cancel();
            }
            void EndVisit(object sender, RoutedEventArgs args) => Revoke();
            void PermissionsChanged(object? sender, EmbySessionScope changed)
            {
                if (ReferenceEquals(changed.UserStateOwner, session.UserStateOwner)) Revoke();
            }
            void RootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
            {
                if (Root(owner) != root) Revoke();
            }
            void Guard()
            {
                lifetime.Token.ThrowIfCancellationRequested();
                if (!Current()) throw new OperationCanceledException("条目或账号权限已更新，请重新打开菜单");
                RequirePermission(shell, session, ItemCommand.Convert);
            }
            visit.Unloaded += EndVisit;
            root.Changed += RootChanged;
            session.Session.PermissionsChanged += PermissionsChanged;
            try
            {
                Guard();
                bool uncertain;
                lock (state) uncertain = state.Uncertain.Contains(item.Id);
                if (uncertain)
                {
                    var retry = new ContentDialog
                    {
                        XamlRoot = root,
                        RequestedTheme = owner.ActualTheme,
                        Title = UiText.Translate("核对转换任务"),
                        Content = UiText.Translate("上一次转换提交的结果未能确认。请先在服务器的转换任务中核对，确认需要再次转换后再继续。"),
                        PrimaryButtonText = UiText.Translate("再次转换"),
                        CloseButtonText = UiText.Translate("取消"),
                        DefaultButton = ContentDialogButton.Close,
                        Style = (Style)Application.Current.Resources["EgPosterDialogStyle"]
                    };
                    retry.Opened += (_, _) => { if (lifetime.IsCancellationRequested) retry.Hide(); };
                    using var registration = LibraryBatchDialogs.CancelDialog(owner, retry, lifetime.Token);
                    if (await retry.ShowAsync() != ContentDialogResult.Primary || !Current()) return;
                    lock (state) state.Uncertain.Remove(item.Id);
                }

                var available = await session.ExecuteAsync((client, token) =>
                    client.GetConversionOptionsAsync(ids, null, token), lifetime.Token).ConfigureAwait(true);
                if (!Current()) return;
                var selection = await LibraryBatchDialogs.ConvertAsync(owner, 1, available,
                    (target, token) => session.ExecuteAsync((client, requestToken) =>
                        client.GetConversionOptionsAsync(ids, target, requestToken), token), lifetime.Token).ConfigureAwait(true);
                if (selection is null || !Current()) return;

                var confirmed = false;
                try
                {
                    await session.ExecuteAsync(async (client, token) =>
                    {
                        // Options may have changed while the user filled the form. A failed reread never sends a write.
                        var latest = await client.GetConversionOptionsAsync(ids, selection.TargetId, token).ConfigureAwait(false);
                        EmbyConversion.Validate(latest, selection);
                        Guard();
                        await client.CreateConversionJobAsync(ids, selection, token,
                            () => confirmed = true, Guard).ConfigureAwait(false);
                    }, lifetime.Token).ConfigureAwait(true);
                }
                catch (OperationCanceledException) when (confirmed)
                {
                    // The server accepted the task before this visit or source was cancelled.
                }
                catch (EmbyConversionWriteUncertainException)
                {
                    lock (state) state.Uncertain.Add(item.Id);
                    if (session.IsAvailable)
                        shell.Notify("未能确认转换任务是否提交，请先在服务器中核对转换任务后再操作", InfoBarSeverity.Warning);
                    return;
                }
                if (confirmed && session.IsAvailable) shell.Notify("已提交转换任务，服务器在后台处理");
            }
            finally
            {
                visit.Unloaded -= EndVisit;
                root.Changed -= RootChanged;
                session.Session.PermissionsChanged -= PermissionsChanged;
                lock (state) state.Active.Remove(item.Id);
            }
        });

    /// <summary>
    /// 扫描媒体库文件：网页端媒体库卡片上那一条，只扫这一个库（<c>Items/{id}/Refresh</c>，递归、Default），
    /// 和「重新扫描媒体库」那种整台服务器扫一遍不是同一件事。
    /// </summary>
    private static Task ScanLibraryFilesAsync(EmbySessionScope session, IShellActions shell, CardItem card) =>
        GuardAsync(shell, "扫描媒体库文件失败", async () =>
        {
            await TellAsync(session, (client, token) => client.ScanLibraryFilesAsync(card.Item.Id, token),
                shell, ItemCommand.ScanLibraryFiles).ConfigureAwait(true);
            shell.Notify($"已开始扫描「{card.Item.Name}」的文件，服务器在后台处理");
        });
}
