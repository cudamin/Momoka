using System.Text.Json.Nodes;
using Momoka.Emby;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    // Real controls and UIA Invoke/Toggle; text is assigned through control properties. No pointer,
    // server session, HTTP, account or notification delivery is used by these anonymous delegates.
    private Task ReviewMetadataEditorAsync() => ForMetadataLanguagesAsync(ReviewLocalizedMetadataEditorAsync);

    private async Task ReviewLocalizedMetadataEditorAsync()
    {
        var english = Localization.UiText.Language == Configuration.UiLanguages.English;
        var prefix = english ? "review-metadata-en" : "review-metadata";
        foreach (var width in new[] { 1100, 760, 540 })
        {
            await LayoutAtClientSizeAsync(_root, width, width == 540 ? 680 : 900);
            var original = new JsonObject
            {
                ["Id"] = "offline-review-metadata",
                ["Name"] = "离线标签与草稿",
                ["Tags"] = new JsonArray("Sci-Fi, Fantasy"),
                ["Genres"] = new JsonArray("动画")
            };
            var attempts = 0;
            var pending = Pending<bool>();
            JsonObject? submitted = null;
            var dialog = new MetadataDialog(new EmbyItem { Id = "offline-review-metadata", Name = "离线标签与草稿", Type = width == 540 ? EmbyItemType.Episode : EmbyItemType.Movie },
                ItemMetadataEdit.Read(original), async edit =>
                {
                    attempts++;
                    submitted = (JsonObject)original.DeepClone();
                    var changed = edit.ApplyTo(submitted);
                    if (attempts == 1) throw new InvalidOperationException("离线模拟：保存暂不可用，未访问服务器");
                    await pending.Task;
                    return changed;
                })
            { XamlRoot = _root.XamlRoot, RequestedTheme = ElementTheme.Dark };
            var shown = dialog.ShowAsync().AsTask();
            try
            {
                await LayoutAsync(dialog);
                Require(!dialog.Edit.ApplyTo((JsonObject)original.DeepClone()), "含逗号标签的原样表单改变了数据");
                var title = Get<TextBox>(dialog, "NameBox");
                var tags = Get<TextBox>(dialog, "TagsBox");
                title.Text = "离线修改后保留的草稿";
                tags.Text = "\"Sci-Fi, Fantasy\"、新标签";
                await UntilAsync(() => dialog.IsPrimaryButtonEnabled);
                ReviewEditorBounds(dialog);
                var scroll = Get<ScrollViewer>(dialog, "EditorScroll");
                var prompt = Get<InfoBar>(dialog, "Problem");
                var progress = Get<ProgressBar>(dialog, "SavingProgress");
                Require(Equals(dialog.Title, (english ? "Edit metadata" : "编辑元数据") + " — 离线标签与草稿")
                    && Equals(title.Header, english ? "Name" : "名称"), "Jellyfin 标题或名称未跟随应用语言");
                var originalWidth = title.ActualWidth;
                Require(originalWidth >= (width == 540 ? 410 : 610), "Jellyfin 短片名使多列编辑器缩到最小宽度");
                Require(!prompt.IsOpen && progress.Visibility == Visibility.Collapsed, "编辑状态意外残留旧的保存反馈");
                await SaveProbeScreenAsync($"{prefix}-{width}-editing-screen.png", PopupContaining(dialog));
                if (width == 540) Require(scroll.ScrollableHeight > 0, "窄窗单集表单未形成可滚动尾部");
                if (scroll.ScrollableHeight > 0) await ScrollProbeAsync(scroll, scroll.ScrollableHeight);
                Require(Math.Abs(scroll.ScrollableHeight - scroll.VerticalOffset) <= 1,
                    "未滚动到表单尾部，无法验证反馈区是否脱离正文");
                MetadataInvoke(MetadataButton(dialog, "PrimaryButton"));
                await UntilAsync(() => attempts == 1 && !Get<bool>(dialog, "_saving"));
                Require(!shown.IsCompleted && title.Text == "离线修改后保留的草稿"
                    && tags.Text == "\"Sci-Fi, Fantasy\"、新标签" && Get<InfoBar>(dialog, "Problem").IsOpen
                    && dialog.IsPrimaryButtonEnabled, "Jellyfin 表保存失败丢了输入、反馈或重试入口");
                Require(submitted?["Tags"] is JsonArray { Count: 2 } values && values[0]?.GetValue<string>() == "Sci-Fi, Fantasy",
                    "实际表单把单个带逗号标签拆开");
                await LayoutAsync(dialog);
                CheckStatus(prompt);
                Require(prompt.Message.StartsWith(english ? "Could not save." : "保存失败：", StringComparison.Ordinal),
                    "保存失败提示没有随表单切换语言");
                var message = Descendants(prompt).OfType<TextBlock>().Single(block => block.Text == prompt.Message);
                Require(!message.IsTextTrimmed && PanelVisible(message) && message.ActualWidth > 0 && message.ActualHeight > 0,
                    "保存失败提示没有完整文本");
                await SaveProbeScreenAsync($"{prefix}-{width}-failed-screen.png", PopupContaining(dialog));
                MetadataInvoke(MetadataButton(dialog, "PrimaryButton"));
                await UntilAsync(() => attempts == 2 && Get<bool>(dialog, "_saving"));
                Require(!dialog.IsPrimaryButtonEnabled && !Get<ScrollViewer>(dialog, "EditorScroll").IsEnabled
                    && Get<ProgressBar>(dialog, "SavingProgress").Visibility == Visibility.Visible, "保存中缺少进度或允许重复编辑");
                MetadataInvoke(MetadataButton(dialog, "CloseButton"));
                await SettleAsync();
                Require(!shown.IsCompleted, "在途保存被取消按钮丢弃");
                CheckStatus(progress);
                Require(!prompt.IsOpen && prompt.Visibility == Visibility.Collapsed, "重试期间错误条仍占用空间");
                await SaveProbeScreenAsync($"{prefix}-{width}-saving-screen.png", PopupContaining(dialog));
                pending.TrySetResult(true);
                Require(await shown == ContentDialogResult.Primary && dialog.Changed && attempts == 2,
                    "重试成功未关闭或未交付已确认结果");
                Require(original["Name"]?.GetValue<string>() == "离线标签与草稿" && original["Tags"]!.AsArray().Count == 1,
                    "匿名保存修改了原始文档，下一次重试会变成假无改动");

                void CheckStatus(FrameworkElement status)
                {
                    ReviewEditorBounds(dialog);
                    var box = Bounds(status, _root);
                    var editor = Bounds(scroll, _root);
                    Require(status.Visibility == Visibility.Visible && box.Height > 0 && box.Width > 0
                        && box.Top >= 0 && box.Left >= 0 && box.Right <= _root.ActualWidth + 1
                        && Math.Abs(editor.Top - box.Bottom - 12) <= 1 && Math.Abs(title.ActualWidth - originalWidth) <= 1,
                        $"{width} 保存反馈被裁切、跟随内容滚动或导致字段变宽，状态 {box}，正文 {editor}");
                }
            }
            finally { pending.TrySetResult(false); dialog.Hide(); await shown; }

            var cancelledWrites = 0;
            var cancelled = new MetadataDialog(new EmbyItem { Name = "取消草稿", Type = width == 540 ? EmbyItemType.Season : EmbyItemType.Movie }, ItemMetadataEdit.Read(original),
                _ => { cancelledWrites++; return Task.FromResult(true); })
            { XamlRoot = _root.XamlRoot, RequestedTheme = ElementTheme.Dark };
            var cancelledShown = cancelled.ShowAsync().AsTask();
            try
            {
                await LayoutAsync(cancelled);
                if (width == 540)
                {
                    var season = Get<TextBox>(cancelled, "IndexBox");
                    await ScrollProbeAsync(Get<ScrollViewer>(cancelled, "EditorScroll"), Get<ScrollViewer>(cancelled, "EditorScroll").ScrollableHeight);
                    Require(Equals(season.Header, english ? "Season number" : "季号")
                        && Get<TextBox>(cancelled, "ParentIndexBox").Visibility == Visibility.Collapsed
                        && Math.Abs(season.ActualWidth - Get<TextBox>(cancelled, "NameBox").ActualWidth) <= 1,
                        "单季编号未使用当前语言的整行标题");
                    await SaveProbeScreenAsync($"{prefix}-{width}-season-screen.png", PopupContaining(cancelled));
                }
                Get<TextBox>(cancelled, "NameBox").Text = "取消后不保存";
                MetadataInvoke(MetadataButton(cancelled, "CloseButton"));
                Require(await cancelledShown == ContentDialogResult.None && cancelledWrites == 0, "取消Jellyfin表触发保存委托");
            }
            finally { cancelled.Hide(); await cancelledShown; }
        }
    }

    private async Task ReviewNotificationEditorAsync()
    {
        foreach (var width in new[] { 1100, 760 })
            foreach (var missing in new[] { false, true })
            {
                await LayoutAtClientSizeAsync(_root, width, 900);
                var entry = new UserNotificationInfo
                {
                    Id = "offline-notification",
                    FriendlyName = "离线通知草稿",
                    NotifierKey = "offline-service",
                    EventIds = ["playback.stop", "unlisted-event"],
                    UserIds = ["u1"],
                    LibraryIds = ["l1"],
                    DeviceIds = ["d1"]
                };
                var attempts = 0;
                var testCalls = 0;
                UserNotificationInfo? saved = null;
                var context = new NotificationEditorContext(entry.Clone(), false,
                    [new() { Id = "playback", Name = "播放事件", Events = [new() { Id = "playback.stop", Name = "播放停止" }, new() { Id = "playback.start", Name = "播放开始" }] }],
                    missing ? [new() { Id = "u2", Name = "其他用户" }] : null,
                    missing ? [new() { Guid = "l2", Name = "其他媒体库" }] : null,
                    missing ? [new() { Id = "d2", Name = "其他设备" }] : null,
                    value =>
                    {
                        saved = value.Clone();
                        attempts++;
                        return attempts == 1 ? Task.FromException(new InvalidOperationException("离线模拟保存失败，未发送通知")) : Task.CompletedTask;
                    },
                    _ => { testCalls++; throw new InvalidOperationException("此探针不得发送测试通知"); });
                var dialog = new NotificationEditDialog(context) { XamlRoot = _root.XamlRoot, RequestedTheme = ElementTheme.Dark };
                var shown = dialog.ShowAsync().AsTask();
                try
                {
                    await LayoutAsync(dialog);
                    ReviewEditorBounds(dialog);
                    var title = Get<TextBox>(dialog, "NameBox");
                    title.Text = "离线修改后的通知";
                    var events = Get<StackPanel>(dialog, "EventList");
                    var stop = Descendants(events).OfType<CheckBox>().Single(box => Equals(box.Tag, "playback.stop"));
                    var start = Descendants(events).OfType<CheckBox>().Single(box => Equals(box.Tag, "playback.start"));
                    Require(stop.IsChecked == true && start.IsChecked == false, "事件勾选未按原有ID还原");
                    MetadataInvoke(MetadataButton(dialog, "PrimaryButton"));
                    await UntilAsync(() => attempts == 1 && !Get<bool>(dialog, "_saving"));
                    Require(!shown.IsCompleted && Get<InfoBar>(dialog, "ResultBar").IsOpen && title.Text == "离线修改后的通知",
                        "通知保存失败丢了草稿或反馈");
                    Require(saved is not null && saved.EventIds.Order().SequenceEqual(entry.EventIds.Order()), "只改名称丢失原事件ID");
                    ReviewNotificationScope(saved!);
                    var scroll = (ScrollViewer)dialog.Content;
                    await ScrollProbeAsync(scroll, scroll.ScrollableHeight);
                    await SaveProbeScreenAsync($"review-notification-{(missing ? "missing" : "failed")}-{width}-draft-screen.png", PopupContaining(dialog));
                    ((IToggleProvider)new CheckBoxAutomationPeer(stop).GetPattern(PatternInterface.Toggle)).Toggle();
                    ((IToggleProvider)new CheckBoxAutomationPeer(start).GetPattern(PatternInterface.Toggle)).Toggle();
                    Require(stop.IsChecked == false && start.IsChecked == true, "UIA Toggle没有改变真实事件控件");
                    MetadataInvoke(MetadataButton(dialog, "PrimaryButton"));
                    await UntilAsync(() => shown.IsCompleted);
                    Require(saved is not null && saved.EventIds.Order().SequenceEqual(new[] { "playback.start", "unlisted-event" }.Order()),
                        "改选事件没有保存有效ID或清掉了未列出的原事件");
                    ReviewNotificationScope(saved!);
                    Require(attempts == 2 && testCalls == 0 && entry.FriendlyName == "离线通知草稿",
                        "通知编辑污染原条目、发送了测试通知或重复保存");
                }
                finally { dialog.Hide(); await shown; }
            }
    }

    private static void ReviewNotificationScope(UserNotificationInfo entry) => Require(
        entry.UserIds.SequenceEqual(["u1"]) && entry.LibraryIds.SequenceEqual(["l1"]) && entry.DeviceIds.SequenceEqual(["d1"]),
        "通知名单失败或缺项清空了未编辑的范围限制");

    private void ReviewEditorBounds(ContentDialog dialog)
    {
        foreach (var name in new[] { "PrimaryButton", "CloseButton" })
        {
            var button = MetadataButton(dialog, name);
            var bounds = button.TransformToVisual(_root).TransformBounds(new(0, 0, button.ActualWidth, button.ActualHeight));
            Require(button.ActualWidth > 0 && button.ActualHeight > 0 && bounds.Left >= -1 && bounds.Top >= -1
                && bounds.Right <= _root.ActualWidth + 1 && bounds.Bottom <= _root.ActualHeight + 1,
                $"{dialog.GetType().Name}/{name} 在当前宽度被裁掉");
        }
    }
}
