using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.FnNas;
using Momoka.Plex;
using Momoka.Shell.Media;
using Momoka.Shell.Presentation;
using Momoka.Shell.Services;
using Momoka.Shell.Views;
using Momoka.Theming;
using Windows.UI.ViewManagement;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    // 不写系统设置。系统开启时直接走平台；普通桌面额外把随包 HighContrast 字典放到本探针的查询范围，
    // 对同一批真控件量实际画刷。截图和日志用 hc-resources，和系统高对比度取证分开。
    private async Task InPosterThemesAsync(Func<string, Task> check)
    {
        var restoreTheme = ThemeHost.Capture();
        var requested = _root.RequestedTheme;
        var transparency = ThemeHost.TransparencyEnabled;
        var dictionaries = Application.Current.Resources.MergedDictionaries;
        var failures = new List<string>();
        var native = new AccessibilitySettings().HighContrast;
        var palette = dictionaries.Single(d => d.Source?.OriginalString.EndsWith("Palette.xaml", StringComparison.Ordinal) == true);
        var contrast = (ResourceDictionary)palette.ThemeDictionaries["HighContrast"];
        try
        {
            foreach (var tag in native ? new[] { "hc-system" } : new[] { "dark", "light", "hc-resources" })
            {
                var light = tag == "light" || tag.StartsWith("hc-", StringComparison.Ordinal)
                    && BrushColor((Brush)contrast["EgWindowBrush"]).G > 127;
                ThemeHost.Apply(new UiSettings
                {
                    Theme = UiThemes.DefaultId,
                    AppearanceMode = light ? UiThemes.ModeLight : UiThemes.ModeDark,
                    TransparencyEffects = transparency
                });
                _root.RequestedTheme = light ? ElementTheme.Light : ElementTheme.Dark;
                var overlay = new ResourceDictionary();
                if (tag == "hc-resources")
                {
                    foreach (var pair in contrast) overlay[pair.Key] = pair.Value;
                    dictionaries.Add(overlay);
                }
                try
                {
                    await LayoutAsync(_root);
                    Require(_root.ActualTheme == _root.RequestedTheme && ThemeHost.Current.IsDark != light, $"{tag} 主题没有落定");
                    try { await check(tag); }
                    catch (Exception error) when (error is InvalidOperationException or TimeoutException)
                    {
                        failures.Add($"{tag} {error}");
                    }
                }
                finally
                {
                    if (tag == "hc-resources") dictionaries.Remove(overlay);
                }
            }
            Require(failures.Count == 0, string.Join(Environment.NewLine, failures));
        }
        finally
        {
            restoreTheme();
            _root.RequestedTheme = requested;
            await LayoutAsync(_root);
        }
    }

    private static void ApplyPosterContrast(FrameworkElement element, string tag)
    {
        if (tag != "hc-resources") return;
        var overlay = new ResourceDictionary();
        foreach (var source in new[] { "OptionSelection", "TextInputs", "FormInputs", "DialogControls" })
        {
            var dictionary = new ResourceDictionary { Source = new Uri($"ms-appx:///Theme/{source}.xaml") };
            foreach (var pair in (ResourceDictionary)dictionary.ThemeDictionaries["HighContrast"]) overlay[pair.Key] = pair.Value;
        }
        element.Resources.MergedDictionaries.Add(overlay);
    }

    private async Task PosterSampleAsync(string tag, ContentDialog dialog, string? label = null,
        Func<Task>? ready = null, Func<Task>? inspect = null, bool keepDark = false)
    {
        dialog.XamlRoot = _root.XamlRoot;
        ApplyPosterContrast(dialog, tag);
        var operation = dialog.ShowAsync().AsTask();
        try
        {
            await LayoutAsync(dialog);
            if (ready is not null) { await ready(); await LayoutAsync(dialog); }
            var id = $"{tag}-{label ?? dialog.GetType().Name}";
            await SaveProbeScreenAsync($"poster-{id}.png", PopupContaining(dialog));
            RequirePosterControls(dialog, id, tag.StartsWith("hc-", StringComparison.Ordinal), keepDark);
            if (inspect is not null) await inspect();
        }
        finally { dialog.Hide(); await operation; }
    }

    // ShowAsync 内部 new ContentDialog 的路径必须找到已打开的窗体，不能把服务提前返回算成通过。
    private async Task PosterCommandAsync(string tag, string name, Func<Task> open, Func<ContentDialog, Task>? ready = null,
        Func<ContentDialog, Task>? inspect = null)
    {
        Require(DialogsFor(_root.XamlRoot).Length == 0, "上一个表单尚未关闭");
        var task = open();
        ContentDialog? dialog = null;
        try
        {
            await UntilAsync(() => (dialog = DialogsFor(_root.XamlRoot).SingleOrDefault()) is not null || task.IsCompleted);
            if (dialog is null)
            {
                await task;
                throw new InvalidOperationException($"{name} 没有打开表单");
            }
            ApplyPosterContrast(dialog, tag);
            if (ready is not null) await ready(dialog);
            await LayoutAsync(dialog);
            await SaveProbeScreenAsync($"poster-{tag}-{name}.png", PopupContaining(dialog));
            RequirePosterControls(dialog, $"{tag}-{name}", tag.StartsWith("hc-", StringComparison.Ordinal));
            if (inspect is not null) await inspect(dialog);
        }
        finally { dialog?.Hide(); await task; }
    }

    private Task PosterMetadataAsync() => InPosterThemesAsync(async tag =>
    {
        await LayoutAtClientSizeAsync(_root, 1312, 854);
        var item = new EmbyItem { Id = "offline", Name = "夏日列车", Type = EmbyItemType.Movie };
        var saves = 0;
        var editor = MetadataDialog(MetadataSample(), _ => { saves++; throw NoPosterWrite(); });
        await PosterSampleAsync(tag, editor, inspect: () => CheckEditorAsync(tag, editor));
        Require(saves == 0 && !editor.Changed, "取消元数据编辑时意外提交人物改动");
        await PosterSampleAsync(tag, new MetadataDialog(item, new ItemMetadataEdit { Name = item.Name }));
        await PosterSampleAsync(tag, new FnNasMetadataDialog(new JsonObject { ["Name"] = item.Name }, _ => throw NoPosterWrite()));
        await PosterSampleAsync(tag, new CollectionDialog(item, []));
        await CheckPosterRefreshAsync(tag);
        var identify = new IdentifyDialog(item, "/offline/movie.mkv", () => Task.FromResult(new List<ExternalIdInfo>()),
            _ => Task.FromResult(new List<RemoteSearchResult> { new() { Name = item.Name, ProductionYear = 2026 } }),
            null, (_, _) => throw NoPosterWrite());
        await PosterSampleAsync(tag, identify, inspect: () => CheckIdentifyStagesAsync(tag, identify, item.Name));
        var source = new MediaSource
        {
            Id = "movie",
            Container = "mkv",
            Path = "/offline/movie.mkv",
            MediaStreams = [new MediaStream { Index = 1, Type = "Subtitle", Codec = "srt", IsExternal = true, Title = "离线字幕" }]
        };
        var subtitle = new SubtitleDialog(item, source, _ => Task.FromResult(new List<RemoteSubtitleInfo>()),
            _ => throw NoPosterWrite(), _ => throw NoPosterWrite());
        await PosterSampleAsync(tag, subtitle, inspect: () => CheckSubtitleConfirmationAsync(tag, subtitle, "DeleteSubtitleButton"));
        await CheckSubtitleUploadAsync(tag);
        var missing = new MissingEpisodesDialog(new EmbyItem { Id = "series", Name = item.Name, Type = EmbyItemType.Series },
            [new EmbyItem { Id = "episode", Type = EmbyItemType.Episode, Name = "林间小站", ParentIndexNumber = 1, IndexNumber = 3 }],
            (_, _) => Task.FromResult<byte[]?>(null), canSearch: true, anime: true);
        await PosterSampleAsync(tag, missing, inspect: async () =>
        {
            var sourceButton = Descendants(missing).OfType<DropDownButton>().Single(button => button.Name == "SearchMissingSources");
            await CheckPosterFlyoutAsync(tag, "missing-sources", sourceButton, (MenuFlyout)sourceButton.Flyout, missing);
        });
        var bytes = await FixtureImageAsync();
        var cover = Cover(item, () => Task.FromResult<EmbyItem?>(item), remote: (_, _) => Task.FromResult<byte[]?>(bytes));
        var found = new RemoteImageResult
        {
            Providers = ["离线源"],
            Images = [new RemoteImageInfo { ProviderName = "离线源", Url = "https://offline.invalid/cover", Width = 800, Height = 1200 }]
        };
        await PosterSampleAsync(tag, cover, inspect: async () =>
        {
            // 和生产换图入口一样，把正文交给仍然打开的外层窗口，验证真正的资源查找范围。
            var picker = new CoverPickerDialog(item, ItemArtwork.SingleKinds.First(), found, cover);
            await CheckCoverPanelAsync(tag, cover, picker, async () =>
            {
                var grid = Get<GridView>(picker, "Grid");
                await UntilAsync(() => grid.Items.OfType<CoverChoice>().Any(c => c.Picture is not null)
                    && Descendants(grid).OfType<GridViewItem>().Any(PanelVisible));
                grid.SelectedIndex = 0;
                await UntilAsync(() => cover.IsPrimaryButtonEnabled && picker.Picked is not null);
            });
            var confirm = (Task<ContentDialogResult>)Call(cover, "AskAsync", "移除封面", "要移除这张封面吗？", "移除")!;
            try
            {
                await LayoutAsync(cover);
                Require(cover.DefaultButton == ContentDialogButton.Close, "封面确认没有默认取消");
                RequirePosterControls(cover, $"{tag}-cover-confirm", tag.StartsWith("hc-", StringComparison.Ordinal));
                await SaveProbeScreenAsync($"poster-{tag}-cover-confirm.png", PopupContaining(cover));
            }
            finally
            {
                Get<TaskCompletionSource<ContentDialogResult>?>(cover, "_panelCompletion")?.TrySetResult(ContentDialogResult.None);
                await confirm;
            }
            await LayoutAsync(cover);
            Require(cover.DefaultButton == ContentDialogButton.Primary && cover.PrimaryButtonStyle == PanelToken<Style>("EgDialogPrimaryButtonStyle"),
                "封面确认取消后没有恢复原主键");
            var picture = (await PosterLoader.DecodeAsync(bytes, 320))!;
            await CheckCoverPanelAsync(tag, cover, new ArtworkViewer(item.Name, picture));
        });
    });

    private async Task CheckIdentifyStagesAsync(string tag, IdentifyDialog dialog, string title)
    {
        var query = Get<TextBox>(dialog, "NameBox");
        query.Text = title;
        ClickDialogPrimary(dialog);
        await UntilAsync(() => dialog.Candidates.Count == 1 && PanelVisible(Get<StackPanel>(dialog, "ResultsArea")));
        await LayoutAsync(dialog);
        var choice = Descendants(dialog).OfType<Button>().Single(b => b.Tag is IdentifyCandidate && PanelVisible(b));
        Require(choice.Style == PanelToken<Style>("EgDialogSecondaryButtonStyle") && AutomationProperties.GetName(choice) == title
            && dialog.DefaultButton == ContentDialogButton.Secondary, "无海报的识别候选未提供带片名的次要操作或返回入口");
        var highContrast = tag.StartsWith("hc-", StringComparison.Ordinal);
        RequirePosterControls(dialog, $"{tag}-identify-results", highContrast);
        await SaveProbeScreenAsync($"poster-{tag}-identify-results.png", PopupContaining(dialog));
        MetadataInvoke(choice);
        var replace = Get<CheckBox>(dialog, "ReplaceImages");
        await UntilAsync(() => PanelVisible(replace));
        Require(replace.IsChecked == false && Get<TextBlock>(dialog, "ChosenName").Text == title
            && dialog.DefaultButton == ContentDialogButton.Primary, "识别确认没有保留候选，或默认替换了图像");
        ((IToggleProvider)new CheckBoxAutomationPeer(replace).GetPattern(PatternInterface.Toggle)).Toggle();
        await UntilAsync(() => replace.IsChecked == true);
        await LayoutAsync(dialog);
        RequirePosterControls(dialog, $"{tag}-identify-confirm", highContrast);
        await SaveProbeScreenAsync($"poster-{tag}-identify-confirm.png", PopupContaining(dialog));
        MetadataInvoke(FooterButton(dialog, "SecondaryButton"));
        await UntilAsync(() => PanelVisible(choice) && dialog.DefaultButton == ContentDialogButton.Secondary);
        MetadataInvoke(FooterButton(dialog, "SecondaryButton"));
        await UntilAsync(() => PanelVisible(query));
        Require(query.Text == title && !dialog.Touched && !Get<InfoBar>(dialog, "Problem").IsOpen,
            "返回候选和搜索条件时丢了草稿或执行了识别");
    }

    private async Task CheckPosterRefreshAsync(string tag)
    {
        var emby = new RefreshMetadataDialog();
        var jellyfin = new RefreshMetadataDialog(false);
        await PosterSampleAsync(tag, emby, inspect: () => CheckRows(emby, true, true));
        await PosterSampleAsync(tag, jellyfin, "JellyfinRefresh", inspect: () => CheckRows(jellyfin, true, false));
        var dialog = new RefreshMetadataDialog(supportsThumbnailReplacement: false, supportsImageReplacement: false)
        {
            XamlRoot = _root.XamlRoot
        };
        ApplyPosterContrast(dialog, tag);
        var shown = dialog.ShowAsync().AsTask();
        try
        {
            await LayoutAsync(dialog);
            await CheckRows(dialog, false, false);
            var name = $"refresh-fnnas-{tag}";
            await SaveProbeScreenAsync($"{name}.png", PopupContaining(dialog));
            RequirePosterControls(dialog, name, tag.StartsWith("hc-", StringComparison.Ordinal));
            await CheckRows(dialog, false, false);
        }
        finally { dialog.Hide(); await shown; }

        Task CheckRows(RefreshMetadataDialog sample, bool images, bool thumbnails)
        {
            var imageRow = Get<StackPanel>(sample, "ImagesRow");
            var thumbnailRow = Get<StackPanel>(sample, "ThumbnailsRow");
            Require(PanelVisible(Get<ComboBox>(sample, "ModeBox")) && sample.Mode == "all"
                && !sample.ReplaceImages && !sample.ReplaceThumbnails, $"{tag} 刷新模式或默认替换选项不正确");
            Require((images ? PanelVisible(imageRow) : !PanelVisible(imageRow) && imageRow.Visibility == Visibility.Collapsed)
                && (thumbnails ? PanelVisible(thumbnailRow) : !PanelVisible(thumbnailRow) && thumbnailRow.Visibility == Visibility.Collapsed),
                $"{tag} 刷新替换选项与服务能力不符，预期图片 {images}、缩略图 {thumbnails}");
            return Task.CompletedTask;
        }
    }

    private async Task CheckCoverPanelAsync(string tag, CoverDialog cover, ContentDialog panel, Func<Task>? ready = null)
    {
        var original = cover.Content;
        var choice = (Task<ContentDialogResult>)Call(cover, "ShowPanelAsync", panel)!;
        try
        {
            Require(!choice.IsCompleted && panel.Content is null && cover.Content != original, "封面子面板未装入外层弹窗");
            if (ready is not null) await ready();
            await LayoutAsync(cover);
            var id = $"{tag}-{panel.GetType().Name}";
            await SaveProbeScreenAsync($"poster-{id}.png", PopupContaining(cover));
            RequirePosterControls(cover, id, tag.StartsWith("hc-", StringComparison.Ordinal));
        }
        finally
        {
            Get<TaskCompletionSource<ContentDialogResult>?>(cover, "_panelCompletion")?.TrySetResult(ContentDialogResult.None);
            await choice;
        }
        await LayoutAsync(cover);
        Require(cover.Content == original && cover.DefaultButton == ContentDialogButton.Primary, "退出换图后未恢复原面板");
    }

    private async Task CheckPosterFlyoutAsync(string tag, string name, FrameworkElement anchor, MenuFlyout menu,
        ContentDialog? parent = null, bool expectDetail = false)
    {
        Require(PanelVisible(anchor), $"{name} 入口不可见");
        if (expectDetail) menu.ShowAtMenuAnchor(anchor);
        else menu.ShowAt(anchor);
        try
        {
            await UntilAsync(() => menu.IsOpen && menu.Items.OfType<MenuFlyoutItem>().Any(PanelVisible));
            await LayoutAsync(anchor);
            RequirePosterMenu(tag.StartsWith("hc-", StringComparison.Ordinal), inFrame: true, expectDetail: expectDetail);
            if (name == "StatusFilter") CheckStatusIcons(menu, tag.StartsWith("hc-", StringComparison.Ordinal));
            await SaveProbeScreenAsync($"poster-{tag}-{name}.png",
                parent is null ? OpenMenuPopups() : [.. PopupContaining(parent), .. OpenMenuPopups()]);
            Require(menu.IsOpen, $"{name} 截图期间已关闭");
            RequirePosterMenu(tag.StartsWith("hc-", StringComparison.Ordinal), inFrame: true, expectDetail: expectDetail);
        }
        finally { menu.Hide(); }
        await UntilAsync(() => OpenMenuPopups().Length == 0);
    }

    private static InvalidOperationException NoPosterWrite() => new("控件检查不允许提交或更改媒体");

    private static void Aligned(FrameworkElement field, ButtonBase action)
    {
        var offset = field.TransformToVisual(action).TransformPoint(new(0, 0));
        Require(Math.Abs(offset.Y) < 1 && Math.Abs(field.ActualHeight - action.ActualHeight) < 1 && offset.X + field.ActualWidth <= 0,
            $"{action.Name} 未与输入区域对齐（高 {field.ActualHeight}/{action.ActualHeight}，偏移 {offset}）");
    }

    // 键盘聚焦会请求自动滚动。等实际输入区域进入视口，避免同时发第二个要求不同偏移的 ChangeView。
    private static async Task RevealEditorFieldAsync(ScrollViewer scroll, Control field)
    {
        Require(field.Focus(FocusState.Keyboard), $"{field.Name} 无法获得键盘焦点");
        await LayoutAsync(field);
        field.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = 0.25 });
        await UntilAsync(InViewport);
        await LayoutAsync(field);
        Require(InViewport(), $"{field.Name} 滚动后没有完整留在视口");

        bool InViewport()
        {
            var y = field.TransformToVisual(scroll).TransformPoint(new(0, 0)).Y;
            return PanelVisible(field) && y >= -1 && y + field.ActualHeight <= scroll.ViewportHeight + 1;
        }
    }

    // 同一扇窗口先缩小再还原，分别量取原生 ContentDialog 和页内搜索实际参与布局的表面、底栏与遮罩。
    private async Task CheckPosterViewportAsync(string tag, string view, FrameworkElement dialog, int width, int height,
        string screenshot, Action? checkContent = null)
    {
        var native = dialog as ContentDialog;
        var search = dialog as MoviePilotSearchDialog;
        var surface = native is null ? Get<Border>(search!, "SearchDialogSurface") : DialogDismiss.Surface(native)
            ?? throw new InvalidOperationException($"{view} 缺少弹窗表面");
        FrameworkElement footer = native is null ? Get<Border>(search!, "SearchDialogCommands") : PanelPart<Grid>(native, "CommandSpace");
        var gap = PanelToken<double>("EgSpaceM");
        Require(native is null || DialogBounds.GetTitleBarGap(native) == gap, $"{view} 未使用海报弹窗的标题栏间距");
        var originalWidth = (int)Math.Round(_root.ActualWidth);
        var originalHeight = (int)Math.Round(_root.ActualHeight);
        await MeasureAsync("initial", originalWidth, originalHeight);
        try
        {
            await LayoutAtClientSizeAsync(dialog, width, height);
            await LayoutAsync(dialog);
            await MeasureAsync("short", width, height);
            await SaveProbeScreenAsync(screenshot, native is null ? [] : PopupContaining(native));
        }
        finally { await LayoutAtClientSizeAsync(dialog, originalWidth, originalHeight); }
        await MeasureAsync("restored", originalWidth, originalHeight);

        async Task MeasureAsync(string phase, int expectedWidth, int expectedHeight)
        {
            var focus = "-";
            var offset = 0d;
            var limit = 0d;
            if (phase == "short" && dialog is EmbyMetadataDialog editor)
            {
                var scroll = Get<ScrollViewer>(editor, "EditorScroll");
                var last = Get<ToggleSwitch>(editor, "LockItemSwitch");
                RequireBodyLane(scroll);
                await ScrollProbeAsync(scroll, scroll.ScrollableHeight);
                Require(last.Focus(FocusState.Keyboard), "锁定项目开关无法聚焦");
                await LayoutAsync(last);
                var field = Bounds(last, scroll);
                offset = scroll.VerticalOffset;
                limit = scroll.ScrollableHeight;
                Require(ReferenceEquals(FocusManager.GetFocusedElement(editor.XamlRoot), last) && PanelVisible(last)
                    && field.Top >= -1 && field.Bottom <= scroll.ViewportHeight + 1 && field.Left >= -1
                    && field.Right <= scroll.ActualWidth - scroll.Padding.Right + 1 && scroll.ScrollableWidth < 1
                    && limit > 0 && Math.Abs(offset - limit) < 1 && Bounds(scroll, _root).Bottom <= Bounds(footer, _root).Top + 1,
                    $"{tag} 末行未完整进入视口或被底栏遮挡 {field}，滚动 {offset}/{limit}");
                focus = last.Name;
            }
            var first = Bounds(surface, _root);
            await LayoutAsync(dialog);
            checkContent?.Invoke();
            var frame = Bounds(surface, _root);
            var buttons = Bounds(footer, _root);
            var overlay = native is null ? Get<Grid>(search!, "DialogRoot") : DialogDismiss.Overlay(native)
                ?? throw new InvalidOperationException($"{view} 缺少独立遮罩");
            var caption = Windowing.HostWindow.BrowseTitleBarHeight(dialog.XamlRoot);
            var w = _root.ActualWidth;
            var h = _root.ActualHeight;
            var line = FormattableString.Invariant($"{tag} {view}-{phase} root={w:0.##}x{h:0.##} caption={caption:0.##} gap={gap:0.##} surface={Box(frame)} footer={Box(buttons)} smoke={overlay.ActualWidth:0.##}x{overlay.ActualHeight:0.##} focus={focus} scroll={offset:0.##}/{limit:0.##}");
            File.AppendAllText(Path.Combine(_options.Paths.LogDirectory, "poster-viewport.txt"), line + Environment.NewLine);
            Require(Math.Abs(w - expectedWidth) <= 1 && Math.Abs(h - expectedHeight) <= 1 && PanelVisible(overlay)
                && PanelVisible(surface) && PanelVisible(footer)
                && Math.Abs(first.Top - frame.Top) <= 1 && Math.Abs(first.Height - frame.Height) <= 1,
                $"弹窗越界、遮罩不完整或尺寸未稳定，初始 {first}，{line}");
            ProbeCaptureGuard.RequireDialogWidth(w, frame.Left, frame.Width, buttons.Left, buttons.Right, overlay.ActualWidth);
            ProbeCaptureGuard.RequireDialogHeight(h, caption, gap, frame.Top, frame.Height, buttons.Top, buttons.Bottom, overlay.ActualHeight);
        }

        static string Box(Windows.Foundation.Rect rect) =>
            FormattableString.Invariant($"{rect.X:0.##},{rect.Y:0.##},{rect.Width:0.##},{rect.Height:0.##}");
    }

    private async Task CheckEditorAsync(string tag, EmbyMetadataDialog editor)
    {
        var highContrast = tag.StartsWith("hc-", StringComparison.Ordinal);
        var text = Get<TextBox>(editor, "NameBox");
        var title = PanelPart<Border>(text, "BorderElement");
        var locked = Get<ToggleButton>(editor, "NameLock");
        var date = Get<CalendarDatePicker>(editor, "PremiereDatePicker");
        var clear = Get<Button>(editor, "ClearPremiereDate");
        var stamp = Get<Button>(editor, "PickCreatedDateButton");
        var scroll = Get<ScrollViewer>(editor, "EditorScroll");
        Aligned(title, locked);
        Aligned(PanelPart<Border>(Get<TextBox>(editor, "DateCreatedBox"), "BorderElement"), stamp);
        Aligned(PanelPart<Border>(date, "Background"), clear);
        Require(locked.IsChecked == true, "样本必须包含已锁定的字段");
        var checkedFace = PanelPart<ContentPresenter>(locked, "ContentPresenter");
        var selected = PanelToken<Brush>(highContrast ? "EgAccentBrush" : "EgAccentSoftBrush");
        Require(BrushColor(checkedFace.Background) == BrushColor(selected), $"{tag} 字段锁选中底色 {BrushColor(checkedFace.Background)} != {BrushColor(selected)}");
        var caption = PanelPart<ContentPresenter>(text, "HeaderContentPresenter");
        Require(Descendants(caption).OfType<TextBlock>().Any(label => label.Text == text.Header as string
            && Math.Abs(label.FontSize - ThemeHost.CurrentProfile.Scale(PanelToken<double>("EgCaptionFontSize"))) < 0.01 && label.Margin.Bottom == 6), "标题没用共享字段标签");
        Require(text.Focus(FocusState.Keyboard), "标题没有收到键盘焦点");
        await UntilAsync(() => ReferenceEquals(FocusManager.GetFocusedElement(text.XamlRoot), text) && PanelTextFocused(title));
        await LayoutAsync(text);
        RequirePanelText(text, highContrast);
        await WaitForTitleFrameAsync(true);
        await SaveProbeScreenAsync($"poster-{tag}-focused.png", PopupContaining(editor));
        Require(locked.Focus(FocusState.Keyboard), "字段锁无法接收焦点");
        await UntilAsync(() => ReferenceEquals(FocusManager.GetFocusedElement(text.XamlRoot), locked) && !PanelTextFocused(title));
        await LayoutAsync(text);
        RequirePanelText(text, highContrast);
        Require(text.FocusState == FocusState.Unfocused, "锁按钮聚焦后标题仍在编辑");
        await WaitForTitleFrameAsync(false);
        await SaveProbeScreenAsync($"poster-{tag}-unfocused.png", PopupContaining(editor));

        // 模板状态可能比合成器先更新，焦点框已移到锁按钮时，文字框本身仍是前一帧。
        // 用同一帧中始终静止的排序标题作参照。高对比度允许两态使用相同的系统背景。
        async Task WaitForTitleFrameAsync(bool focused)
        {
            var reference = PanelPart<Border>(Get<TextBox>(editor, "SortNameBox"), "BorderElement");
            var topMost = _window!.TopMost;
            try
            {
                _window.TopMost = true;
                await WaitForDiagnosticsFrameAsync();
                if (!highContrast)
                {
                    for (var attempt = 0; ; attempt++)
                    {
                        var screen = CompositionPlaybackProbe.CaptureMotionFrame(_window.Handle, 0, null).Pixels;
                        Require(screen.Stable, "标题取样时窗口位置或尺寸发生改变");
                        var current = Sample(title);
                        var rest = Sample(reference);
                        if (ProbeCaptureGuard.TitleFillMatches(current, rest, focused)) break;
                        Require(attempt < 7, $"{tag} 标题聚焦={focused}，实屏 COLORREF={current:X6}，静止参照={rest:X6}");
                        await WaitForDiagnosticsFrameAsync();

                        uint Sample(Border field)
                        {
                            var point = field.TransformToVisual(_root).TransformPoint(new(field.ActualWidth * 0.75, field.ActualHeight / 2));
                            var scale = field.XamlRoot.RasterizationScale;
                            return CompositionProbePixels.ColorRef(screen.Bytes, screen.Width, screen.Height,
                                (int)Math.Round(point.X * scale), (int)Math.Round(point.Y * scale));
                        }
                    }
                }
                Require(PanelTextFocused(title) == focused && ReferenceEquals(FocusManager.GetFocusedElement(text.XamlRoot),
                    focused ? (Control)text : locked), "标题取样时焦点发生变化");
            }
            finally { _window.TopMost = topMost; }
        }

        // 在已通过的实际树上逐项破坏，确保检查能抓出模板回退与缺失的安全带。
        var rejected = false;
        var lane = scroll.Padding;
        try { scroll.Padding = new Thickness(0); RequireBodyLane(scroll); }
        catch (InvalidOperationException) { rejected = true; }
        finally { scroll.Padding = lane; }
        Require(rejected, "缺少滚动安全带的反例被接受");
        rejected = false;
        var radius = title.CornerRadius;
        try { title.CornerRadius = new CornerRadius(0); RequirePanelText(text, highContrast); }
        catch (InvalidOperationException) { rejected = true; }
        finally { title.CornerRadius = radius; }
        Require(rejected, "只有外层圆角正确的反例被接受");
        rejected = false;
        var footer = PanelPart<Grid>(editor, "CommandSpace");
        var visible = Descendants(footer).OfType<Button>().Where(PanelVisible).ToArray();
        RequirePanelSlots(editor, visible);
        try { RequirePanelSlots(editor, visible.Where(b => b.Name != "PrimaryButton").ToArray()); }
        catch (InvalidOperationException) { rejected = true; }
        Require(rejected, "缺少保存按钮的反例被接受");
        MetadataInvoke(stamp);
        var flyout = Get<Flyout>(editor, "CreatedDateFlyout");
        try
        {
            var time = Get<TimePicker>(editor, "AddedTimePicker");
            await UntilAsync(() => time.IsLoaded);
            await LayoutAsync(time);
            await SaveProbeScreenAsync($"poster-{tag}-created.png", [.. PopupContaining(editor), .. PopupContaining(time)]);
            RequirePosterControls((FrameworkElement)flyout.Content, $"{tag}-created", highContrast);
        }
        finally { flyout.Hide(); }
        await UntilAsync(() => OpenMenuPopups().Length == 0);
        var additional = Get<Expander>(editor, "AdditionalFields");
        additional.IsExpanded = true;
        await LayoutAsync(Get<TextBox>(editor, "OriginalTitleBox"));
        await RevealEditorFieldAsync(scroll, date);
        Require(PanelVisible(clear), "日期的清除按钮没有出现");
        await SaveProbeScreenAsync($"poster-{tag}-date.png", PopupContaining(editor));
        RequirePosterControls(editor, $"{tag}-date", highContrast);
        foreach (var key in new[] { "Imdb", "Tvdb" })
        {
            var link = Descendants(editor).OfType<HyperlinkButton>().Single(b => AutomationProperties.GetAutomationId(b) == "ProviderLink_" + key);
            var box = Descendants(editor).OfType<TextBox>().Single(b => AutomationProperties.GetAutomationId(b) == "ProviderId_" + key);
            Require(link.NavigateUri is not null && PanelVisible(link) && link.Style == PanelToken<Style>("EgPanelIconLinkStyle"),
                $"{key} 链接没有使用行内图标样式");
            Aligned(PanelPart<Border>(box, "BorderElement"), link);
        }
        var dateRow = (Grid)date.Parent;
        var dateFrame = PanelPart<Border>(date, "Background");
        var initialDate = date.Date;
        var dateWidth = dateFrame.ActualWidth;
        var released = clear.ActualWidth + dateRow.ColumnSpacing;
        var tolerance = 1 / date.XamlRoot.RasterizationScale;
        MetadataInvoke(clear);
        await UntilAsync(() => date.Date is null && clear.Visibility == Visibility.Collapsed);
        await LayoutAsync(date);
        Require(Math.Abs(dateFrame.ActualWidth - dateRow.ActualWidth) <= tolerance
            && Math.Abs(dateFrame.ActualWidth - dateWidth - released) <= tolerance,
            $"清除日期后应收回 {released}，实际 {dateFrame.ActualWidth - dateWidth}");
        date.Date = initialDate;
        await UntilAsync(() => PanelVisible(clear));
        await LayoutAsync(date);
        Require(Math.Abs(dateFrame.ActualWidth - dateWidth) <= tolerance, "重选日期后没有恢复原宽度");
        Aligned(dateFrame, clear);
        var people = Get<MetadataListEditor>(editor, "PeopleEditor");
        ApplyPosterContrast(people, tag);
        var add = Get<Button>(people, "AddButton");
        await RevealEditorFieldAsync(scroll, add);
        MetadataInvoke(add);
        var draft = Get<Flyout>(people, "DraftFlyout");
        try
        {
            var name = Get<TextBox>(people, "EntryNameBox");
            await UntilAsync(() => name.IsLoaded);
            await LayoutAsync(name);
            await SaveProbeScreenAsync($"poster-{tag}-person.png", [.. PopupContaining(editor), .. PopupContaining(name)]);
            RequirePosterControls((FrameworkElement)draft.Content, $"{tag}-person", highContrast);
        }
        finally { draft.Hide(); }
        await UntilAsync(() => OpenMenuPopups().Length == 0);
        await CheckPersonOrderAsync(tag, editor, people, scroll);
        await CheckPosterViewportAsync(tag, "editor", editor, 540, 680, $"viewport-{tag}-editor-end.png");
        Require(text.Focus(FocusState.Programmatic), "恢复宽窗后无法返回标题输入框");
        await RevealEditorFieldAsync(scroll, text);
        text.Text = "";
        var problem = Get<InfoBar>(editor, "Problem");
        await UntilAsync(() => problem.IsOpen);
        await LayoutAsync(problem);
        RequirePosterControls(problem, $"{tag}-problem", highContrast);
        await SaveProbeScreenAsync($"poster-{tag}-validation.png", PopupContaining(editor));
    }

    private async Task CheckPersonOrderAsync(string tag, EmbyMetadataDialog editor, MetadataListEditor people, ScrollViewer scroll)
    {
        var entries = Get<ListView>(people, "Entries");
        var up = Get<Button>(people, "MoveUpButton");
        var down = Get<Button>(people, "MoveDownButton");
        var original = people.Rows.ToArray();
        Require(original.Length >= 3 && !PanelVisible(up) && !PanelVisible(down), "未选择人物时应隐藏排序按钮");
        entries.SelectedItem = original[1];
        await UntilAsync(() => entries.ContainerFromIndex(1) is ListViewItem { IsSelected: true } && PanelVisible(up) && PanelVisible(down));
        // 人物列表由编辑器正文统一滚动，画面同时保留第二行与末尾的两个按钮。
        await LayoutAsync(people);
        await ScrollProbeAsync(scroll, scroll.VerticalOffset + Bounds(down, scroll).Bottom - scroll.ViewportHeight + 8);
        await LayoutAsync(people);
        var row = (ListViewItem)entries.ContainerFromIndex(1);
        var face = PanelPart<ListViewItemPresenter>(row, "Root");
        var labels = Descendants(row).OfType<TextBlock>().Where(t => PanelVisible(t)
            && (t.Text == original[1].Name || t.Text == original[1].Description)).ToArray();
        Require(row.IsSelected && labels.Length == 2 && labels.All(t => BrushColor(t.Foreground) == BrushColor(face.SelectedForeground)),
            "选中人物的姓名与角色没有继承选中行前景");
        var style = PanelToken<Style>("EgDialogSecondaryButtonStyle");
        Require(up.Style == style && down.Style == style && up.IsEnabled && down.IsEnabled
            && Bounds(row, scroll).Y >= -1 && Bounds(down, scroll).Bottom <= scroll.ViewportHeight + 1
            && Bounds(down, scroll).Right <= scroll.ActualWidth - scroll.Padding.Right + 1, "人物排序按钮样式或视口位置不符");
        Aligned(up, down);
        RequirePosterControls(people, $"emby-people-{tag}", tag.StartsWith("hc-", StringComparison.Ordinal));
        await SaveProbeScreenAsync($"emby-people-{tag}.png", PopupContaining(editor));

        MetadataInvoke(up);
        await UntilAsync(() => entries.SelectedIndex == 0 && ReferenceEquals(people.Rows[0], original[1])
            && up.Visibility == Visibility.Collapsed && PanelVisible(down));
        MetadataInvoke(down);
        await UntilAsync(() => entries.SelectedIndex == 1 && PanelVisible(up) && PanelVisible(down));
        entries.SelectedIndex = -1;
        await UntilAsync(() => up.Visibility == Visibility.Collapsed && down.Visibility == Visibility.Collapsed);
        Require(people.Rows.SequenceEqual(original) && !editor.Changed, "人物上移再下移未复原或触发保存");
    }

    private static void RequireTrailerFrame(ContentDialog preview, FrameworkElement video, Button browser)
    {
        Require(PanelVisible(browser) && browser.Style == PanelToken<Style>("EgDialogSecondaryButtonStyle")
            && preview.DefaultButton == ContentDialogButton.Close, "预告网页外框按钮或关闭默认键错误");
        var body = PanelPart<ContentPresenter>(preview, "Content");
        var hint = ((Grid)browser.Parent).Children.OfType<TextBlock>().Single();
        foreach (var part in new[] { video, hint, browser })
        {
            var bounds = part.TransformToVisual(body).TransformBounds(new(0, 0, part.ActualWidth, part.ActualHeight));
            Require(PanelVisible(part) && bounds.X >= -1 && bounds.Y >= -1
                && bounds.Right <= body.ActualWidth + 1 && bounds.Bottom <= body.ActualHeight + 1,
                $"预告窗口中 {part.GetType().Name} 超出正文 {body.ActualWidth}×{body.ActualHeight}，实际 {bounds}");
        }
        Require(Math.Abs(video.ActualHeight - video.ActualWidth * 9 / 16) <= 1, "预告视口未保持 16:9");
    }

    private Task PosterServiceDialogsAsync() => InPosterThemesAsync(async tag =>
    {
        await LayoutAtClientSizeAsync(_root, 1312, 854);
        var item = new EmbyItem { Id = "offline", Name = "夏日列车", Type = EmbyItemType.Movie };
        var video = new Border
        {
            Background = PanelToken<Brush>("EgWindowBrush"),
            Child = new TextBlock
            {
                Text = "离线预览 · 未加载网页",
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Style = PanelToken<Style>("EgPanelHintStyle")
            }
        };
        var preview = YouTubePlayerDialog.Create(_root.XamlRoot, "预告片 · 离线外框", video, out var browser);
        await PosterSampleAsync(tag, preview, "TrailerFrame", inspect: () =>
            CheckPosterViewportAsync(tag, "trailer", preview, 600, 560, $"poster-{tag}-TrailerFrame-narrow.png",
                () => RequireTrailerFrame(preview, video, browser)));
        var playlists = new[] { new EmbyItem { Id = "list", Name = "周末片单", Type = EmbyItemType.Playlist } };
        await PosterSampleAsync(tag, new CollectionDialog(item, [new EmbyItem { Id = "collection", Name = "夏日合集", Type = EmbyItemType.BoxSet }]), "CollectionList");
        await PosterCommandAsync(tag, "LibraryBatchPlaylist", () => LibraryBatchDialogs.PlaylistAsync(_root, 2, playlists, default), async dialog =>
        {
            await LayoutAsync(dialog);
            var list = PanelPart<ComboBox>(dialog, "BatchPlaylist");
            await LayoutAsync(list);
            await RequireSelectionCornersAsync(list);
            list.SelectedIndex = 0;
            await UntilAsync(() => dialog.IsPrimaryButtonEnabled);
        });
        await CheckConversionChoicesAsync(tag);
        await PosterCommandAsync(tag, "ConfirmDialog", () => ConfirmDialog.ForLibrary(_root)("删除确认", "是否删除离线示例？", "删除"), CheckCancelAsync);
        await PosterCommandAsync(tag, "FnNasAdmin", () => new FnNasAdminDialogs("PosterLibraryConfirm").For(_root)("媒体库设置", "确定移除此目录？", "移除"), CheckCancelAsync);

        static Task CheckCancelAsync(ContentDialog dialog)
        {
            Require(dialog.DefaultButton == ContentDialogButton.Close && !string.IsNullOrWhiteSpace(dialog.CloseButtonText), "确认框默认键没有保留取消");
            return Task.CompletedTask;
        }
        await PosterCommandAsync(tag, "PlexPlaylist", () => PlexMenuDialogs.PlaylistAsync(_root, playlists, default));
        await PosterCommandAsync(tag, "PlexMediaInfo", () => PlexMenuDialogs.MediaInfoAsync(_root, item.Name,
            new PlexMediaInfo("movie", item.Name, [new("v1", "1080p", "MKV", 7800, 1260000000, 6000000,
                [new("file-a", "/offline/a.mkv", "a.mkv", 1260000000, 6000000, [new("video", "HEVC")])])]), default));
        await PosterSampleAsync(tag, new ItemMediaInfoDialog(item, [new InfoRow("容器", "MKV"), new InfoRow("视频", "HEVC")]));
        await PosterSampleAsync(tag, MediaInfoDialog.Create(_root.XamlRoot, "夏日列车\n视频  HEVC · 1080p\n音频  AAC 2.0"), "PlaybackMediaInfo", keepDark: true);
        using var fixture = CreateFixture();
        await PosterCommandAsync(tag, "JellyfinMediaInfo", () => JellyfinMediaInfoDialog.ShowAsync(_root,
            new JellyfinMediaInfoReport(item.Name, [new("1080p", [new("容器", "MKV")], [new("Video", "视频", [new("编码", "HEVC")])])]), fixture.Actions), async dialog =>
        {
            await LayoutAsync(dialog);
            var copies = Descendants(dialog).OfType<Button>().Where(b => AutomationProperties.GetAutomationId(b)
                .StartsWith("MediaInfoCopy", StringComparison.Ordinal)).ToArray();
            Require(copies.Length == 2 && copies.All(b => PanelVisible(b) && new ButtonAutomationPeer(b).GetName() == "复制这一块"),
                "Jellyfin 版本和流的复制按钮没有可读名称");
        });
        await CheckEmptyChoicesAsync(tag, item, fixture.Actions);
        var state = new FnNasSubtitleProbeState { Administrator = true };
        var restores = 0;
        fixture.Transport.Reply = (request, token) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/api/v1/scrap/removeFromBlackByPath", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref restores);
                throw NoPosterWrite();
            }
            if (!request.RequestUri!.AbsolutePath.EndsWith("/api/v1/fileViewAdmin/list", StringComparison.Ordinal))
                return state.ReplyAsync(request, token);
            var child = request.RequestUri.Query.Contains("fv_guid=folder", StringComparison.Ordinal);
            return Task.FromResult(FnNasEnvelope(new
            {
                mdb_name = "飞牛电影",
                dir = child ? "/offline/电影" : "",
                jump_list = Array.Empty<object>(),
                list = child ? [new { guid = "m2", media_guid = "file-b", file_name = "b.mkv", path = "/offline/电影/b.mkv", type = "Movie", trim_id = "trim-2", blacked = 0 }]
                    : new object[]
                    {
                        new { guid = "m1", media_guid = "file-a", file_name = "a.mkv", path = "/offline/a.mkv", type = "Movie", trim_id = "trim-1", blacked = 1 },
                        new { guid = "folder", file_name = "电影", path = "/offline/电影", type = "Directory", blacked = 0 }
                    }
            }));
        };
        await fixture.SelectAsync(host: "fn-subtitles.invalid", kind: MediaServerKind.FnNas);
        var scope = fixture.Session.Capture();
        var library = scope.Bind(new EmbyItem { Id = "library", Type = EmbyItemType.CollectionFolder, Name = "飞牛电影" });
        var service = fixture.Services.GetRequiredService<FnNasLibraryRemovalService>();
        var files = new FnNasLibraryFilesDialog(fixture.Session, scope.Key, service, library, _ => throw NoPosterWrite());
        await PosterSampleAsync(tag, files, ready: () => UntilAsync(() => !files.ViewModel.Busy && files.ViewModel.Entries.Count > 0),
            inspect: async () =>
            {
                await CheckFileMenuAsync(tag, files);
                await files.ViewModel.OpenAsync(files.ViewModel.Entries.Single(row => row.CanBrowse));
                await UntilAsync(() => files.ViewModel.Depth == 2 && files.ViewModel.CanUse && files.ViewModel.Entries.Count == 1);
                await LayoutAsync(files);
                await CheckFileMenuAsync(tag, files, confirmDelete: true);
            });
        var removed = new FnNasRemovedFilesDialog(fixture.Session, scope.Key, service, library.Id, library.Name);
        await PosterSampleAsync(tag, removed, ready: () => UntilAsync(() => removed.ViewModel.CanUse && removed.ViewModel.Entries.Count == 2),
            inspect: () => CheckRemovedFolderAsync(tag, removed));
        Require(restores == 0, "查看并关闭已移除目录意外触发恢复");
        var load = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        var poster = new FnNasLibraryPosterDialog(library.Name, () => load.Task,
            (_, _) => throw NoPosterWrite(), (_, _) => throw NoPosterWrite());
        try
        {
            await PosterSampleAsync(tag, poster, ready: async () =>
            {
                var busy = Get<ProgressBar>(poster, "BusyBar");
                var pick = Get<Button>(poster, "PickButton");
                await UntilAsync(() => PanelVisible(busy));
                await LayoutAsync(poster);
                Require(!poster.IsPrimaryButtonEnabled && !pick.IsEnabled, "读取封面时保存或选图仍可用");
                RequireRadioGroup(poster, tag, 2, enabled: false, selected: null);
                await SaveProbeScreenAsync($"fn-poster-loading-{tag}.png", PopupContaining(poster));
                load.SetResult(new JsonObject { ["name"] = library.Name, ["poster_type"] = 0 });
                await UntilAsync(() => poster.IsPrimaryButtonEnabled && Get<RadioButton>(poster, "MultipleOption").IsChecked == true);
                Require(!PanelVisible(busy) && pick.IsEnabled, "读取完成后选图未恢复或进度条仍在显示");
            }, inspect: () => CheckLibraryPosterModeAsync(tag, poster));
        }
        finally { load.TrySetCanceled(); }
        await PosterSampleAsync(tag, new FnNasPersonEditDialog(new JsonObject { ["name"] = "匿名演员", ["biography"] = "离线演员简介" }, _ => throw NoPosterWrite()));
        var removals = new List<(bool DeleteFile, IReadOnlyList<string> Ids)>();
        var episodes = new FnNasManageEpisodesDialog(FnNasManageEpisodes.Create("第一季", "trim-s",
            [new JsonObject { ["media_guid"] = "m1", ["filename"] = "S01E01.mkv", ["season_number"] = 1, ["episode_number"] = 1 }]),
            _ => throw NoPosterWrite(), (deleteFile, ids) =>
            {
                removals.Add((deleteFile, ids));
                return Task.FromException(new InvalidOperationException("离线移出演示失败"));
            });
        await PosterSampleAsync(tag, episodes, inspect: async () =>
        {
            var all = Get<ToggleButton>(episodes, "AllTab");
            Require(all.IsChecked == true, "首次打开没有选中全部文件");
            RequireEpisodeTab(all, tag);
            var mark = Descendants(episodes).OfType<Button>().Single(b => b.Tag is "m1");
            Require(new ButtonAutomationPeer(mark).GetName() == "标记删除", "文件行缺少删除标记名称");
            foreach (var label in new[] { "季", "集" })
            {
                var box = Descendants(episodes).OfType<TextBox>().Single(b => b.Tag as string == label);
                Require(new TextBoxAutomationPeer(box).GetName() == label && box.Header as string == label
                    && Descendants(box).OfType<TextBlock>().Count(b => PanelVisible(b) && b.Text == label) == 1,
                    $"{label}号输入需要且仅需一个可见标签与可访问名称");
                Aligned(PanelPart<Border>(box, "BorderElement"), mark);
            }
            MetadataInvoke(mark);
            await LayoutAsync(episodes);
            ClickDialogPrimary(episodes);
            var cover = Get<Border>(episodes, "ConfirmPanel");
            await UntilAsync(() => PanelVisible(cover));
            await LayoutAsync(cover);
            await RequireConfirmationFocus(episodes, Get<ListView>(episodes, "FileList"));
            var marked = Get<ToggleButton>(episodes, "MarkedTab");
            Require(!episodes.IsPrimaryButtonEnabled && !all.IsEnabled && !marked.IsEnabled && all.IsChecked == true && marked.IsChecked == false,
                "内层确认期间外层确定或页签仍可用，或改动了当前选项");
            RequirePosterControls(episodes, $"{tag}-episode-confirm", tag.StartsWith("hc-", StringComparison.Ordinal));
            await SaveProbeScreenAsync($"poster-{tag}-episode-confirm.png", PopupContaining(episodes));
            MetadataInvoke(Get<Button>(episodes, "ConfirmCancel"));
            await UntilAsync(() => cover.Visibility == Visibility.Collapsed);
            await UntilAsync(() => PanelVisible(PanelPart<Grid>(episodes, "CommandSpace")));
            Require(episodes.DefaultButton == ContentDialogButton.Primary && episodes.IsPrimaryButtonEnabled && marked.IsEnabled && removals.Count == 0
                && all.IsChecked == true && marked.IsChecked == false
                && ReferenceEquals(FocusManager.GetFocusedElement(episodes.XamlRoot), all), "取消没有保留全部文件的选择和焦点或误发出移除请求");
            ClickDialogPrimary(episodes);
            await UntilAsync(() => PanelVisible(cover));
            await RequireConfirmationFocus(episodes, Get<ListView>(episodes, "FileList"));
            MetadataInvoke(Get<Button>(episodes, "ConfirmRemoveOnly"));
            var problem = Get<InfoBar>(episodes, "Problem");
            await UntilAsync(() => problem.IsOpen && PanelVisible(problem));
            await LayoutAsync(problem);
            Require(cover.Visibility == Visibility.Collapsed && marked.IsEnabled && marked.Content as string == "待删除 (1)"
                && episodes.IsPrimaryButtonEnabled && !episodes.Changed && removals.Count == 1 && !removals[0].DeleteFile
                && removals[0].Ids.SequenceEqual(["m1"]) && problem.Message.Contains("失败", StringComparison.Ordinal),
                "移出失败提示被遮挡、待删除标记丢失或误删磁盘文件");
            var undo = Descendants(episodes).OfType<Button>().Single(b => b.Tag is "m1" && PanelVisible(b));
            Require(marked.IsChecked == true && all.IsChecked == false && ReferenceEquals(FocusManager.GetFocusedElement(episodes.XamlRoot), marked)
                && new ButtonAutomationPeer(undo).GetName() == "撤销删除标记",
                "移出失败后没有选中待删除并显示可撤销的文件");
            RequireEpisodeTab(marked, tag);
            RequirePosterControls(episodes, $"{tag}-episode-failure", tag.StartsWith("hc-", StringComparison.Ordinal));
            await SaveProbeScreenAsync($"poster-{tag}-episode-failure.png", PopupContaining(episodes));
            MetadataInvoke(undo);
            await UntilAsync(() => all.IsChecked == true && marked.IsChecked == false && !problem.IsOpen
                && Descendants(episodes).OfType<TextBox>().Any(b => b.Tag is "集" && PanelVisible(b)));
            Require(marked.Content as string == "待删除" && removals.Count == 1, "撤销标记没有恢复可编辑行或误提交");
        });
        await CheckEpisodeTabsAsync(tag);
        await CheckEpisodeGroupsAsync(tag);
        var match = new FnNasMatchDialog(item.Name, (_, _) => Task.FromResult<IReadOnlyList<FnNasScrapResult>>(
        [
            new("夏日列车", "tmdb", "1", "Movie", "2024-01-01"),
            new("夏日列车特别篇", "tmdb", "2", "TV", "2023-01-01")
        ]));
        var results = Get<ListView>(match, "Results");
        await PosterSampleAsync(tag, match, ready: async () =>
        {
            await UntilAsync(() => Get<bool>(match, "_active"));
            MetadataInvoke(Get<Button>(match, "SearchButton"));
            await UntilAsync(() => results.Items.Count == 2 && !match.IsPrimaryButtonEnabled);
            results.SelectedIndex = 0;
            await UntilAsync(() => match.IsPrimaryButtonEnabled && results.ContainerFromIndex(1) is ListViewItem);
        }, inspect: () =>
        {
            RequireCandidateCaptions(results, tag.StartsWith("hc-", StringComparison.Ordinal));
            return Task.CompletedTask;
        });
        await PosterSampleAsync(tag, new FnNasVersionsDialog(item.Name, [new FnNasVersion("file-a", "/offline/a.mkv", 1260000000, "1080p")], true));
        var movie = scope.Bind(new EmbyItem
        {
            Id = "movie",
            Type = EmbyItemType.Movie,
            Name = item.Name,
            MediaSources = [new() { Id = "file-a", Path = "/media/movie.1080p.mkv" }, new() { Id = "file-b", Path = "/media/movie.2160p.mkv" }]
        });
        fixture.Actions.MenuPermissions = _ => new ItemMenuPermissions(IsAdministrator: true, CanDeleteContent: true);
        var card = new CardItem(movie, fixture.Images, 180);
        var delete = typeof(ItemCommands).GetMethod("FnNasDeleteAsync", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        await PosterCommandAsync(tag, "FnNasDelete", () => (Task)delete.Invoke(null, [scope, fixture.Actions, _root, card, null, null])!, async dialog =>
        {
            await CheckCancelAsync(dialog);
            Require(dialog.PrimaryButtonText == "移出并删除文件" && dialog.SecondaryButtonText == "仅移出媒体库"
                && dialog.PrimaryButtonStyle == PanelToken<Style>("EgDialogDangerButtonStyle"), "飞牛移出与删除没有区分危险动作");
        });
        var subtitles = movie.MediaSources.Select(source => new FnNasSubtitles(scope, movie, source,
            () => new ItemMenuPermissions(IsAdministrator: true, CanManageSubtitles: true), () => true)).ToArray();
        var subtitle = new FnNasSubtitleDialog(movie.Name, subtitles, () => true, (_, _) => throw NoPosterWrite());
        await PosterSampleAsync(tag, subtitle, ready: () => UntilAsync(() => !Get<bool>(subtitle, "_busy") && Get<FnNasSubtitles>(subtitle, "_service").CanWrite
            && Descendants(subtitle).OfType<Button>().Any(b => b.DataContext is FnNasSubtitleRow && PanelVisible(b))),
            inspect: () => CheckSubtitleConfirmationAsync(tag, subtitle, "DeleteFnNasSubtitleButton"));
        Require(state.Writes.Count == 0, "飞牛控件检查意外提交了写入");
    });

    private async Task CheckConversionChoicesAsync(string tag)
    {
        var choices = new EmbyConversionOptions
        {
            Targets = [new() { Id = "original", Name = "原始媒体文件夹" },
                new() { Id = "late", Name = "延迟目标" }, new() { Id = "retry", Name = "重试目标" }],
            Options = ["Profile", "Quality", "UnwatchedOnly", "SyncNewContent", "ItemLimit"],
            ProfileOptions = [new() { Id = "mobile", Name = "移动设备", Description = "由服务器提供的配置说明",
                    IsDefault = true, EnableQualityOptions = true },
                new() { Id = "custom", Name = "自定义", EnableQualityOptions = true }],
            QualityOptions = [new() { Id = "4mbps", Name = "4 Mbps", IsDefault = true },
                new() { Id = "custom", Name = "自定义" }]
        };
        var late = Pending<EmbyConversionOptions>();
        var retryReads = 0;
        var delayedToken = CancellationToken.None;
        Task<EmbyConversionOptions> Read(string target, CancellationToken token)
        {
            if (target == "late") { delayedToken = token; return late.Task; }
            if (target == "retry" && ++retryReads == 1) throw new InvalidOperationException("匿名选项读取失败");
            return Task.FromResult(choices);
        }
        Task<EmbyConversionSelection?>? operation = null;
        await PosterCommandAsync(tag, "ItemConversion", () => operation = LibraryBatchDialogs.ConvertAsync(_root, 1, choices, Read, default),
            async dialog =>
            {
                // 匿名读取可同步完成，此时弹窗可能还只有外框，尚未挂载内容。
                await UntilAsync(() => dialog.IsPrimaryButtonEnabled && Descendants(dialog).OfType<ComboBox>()
                    .Count(box => box.Name is ("BatchConversionProfile" or "BatchConversionQuality") && PanelVisible(box)) == 2);
                var profiles = PanelPart<ComboBox>(dialog, "BatchConversionProfile");
                var qualities = PanelPart<ComboBox>(dialog, "BatchConversionQuality");
                Require(profiles.SelectedItem is EmbyConversionProfile { Id: "mobile" }
                    && qualities.SelectedItem is EmbyConversionQuality { Id: "4mbps" }
                    && PanelPart<TextBlock>(dialog, "BatchConversionProfileDescription").Text == "由服务器提供的配置说明",
                    "转换表单没有使用服务器默认配置、画质及说明");
                await RequireSelectionCornersAsync(profiles);
            }, async dialog =>
            {
                var targets = PanelPart<ComboBox>(dialog, "BatchConversionTarget");
                var profiles = PanelPart<ComboBox>(dialog, "BatchConversionProfile");
                var qualities = PanelPart<ComboBox>(dialog, "BatchConversionQuality");
                var bitrate = PanelPart<NumberBox>(dialog, "BatchConversionBitrate");
                var limit = PanelPart<NumberBox>(dialog, "BatchConversionLimit");
                targets.SelectedIndex = 1;
                await UntilAsync(() => delayedToken.CanBeCanceled);
                Require(!dialog.IsPrimaryButtonEnabled, "转换目标读取时仍可提交");
                targets.SelectedIndex = 0;
                await UntilAsync(() => dialog.IsPrimaryButtonEnabled);
                Require(delayedToken.IsCancellationRequested, "切换转换目标没有取消前一次读取");
                late.SetResult(new EmbyConversionOptions { Targets = choices.Targets });
                await LayoutAsync(dialog);
                Require(profiles.SelectedItem is EmbyConversionProfile { Id: "mobile" }, "旧转换目标的迟到响应覆盖了当前配置");

                targets.SelectedIndex = 2;
                var retry = PanelPart<Button>(dialog, "BatchConversionRetry");
                await UntilAsync(() => retry.Visibility == Visibility.Visible);
                Require(!dialog.IsPrimaryButtonEnabled, "读取转换目标失败后仍可提交");
                limit.Value = 2;
                Require(!dialog.IsPrimaryButtonEnabled, "读取失败后编辑数字重新启用了转换");
                InvokeButton(retry);
                await UntilAsync(() => dialog.IsPrimaryButtonEnabled);
                Require(retryReads == 2 && retry.Visibility == Visibility.Collapsed, "转换选项重试没有恢复表单");
                targets.SelectedIndex = 0;
                await UntilAsync(() => dialog.IsPrimaryButtonEnabled);
                profiles.SelectedIndex = 1;
                qualities.SelectedIndex = 1;
                bitrate.Value = 6.5;
                limit.Value = 1.5;
                Require(!dialog.IsPrimaryButtonEnabled, "转换数量允许小数");
                limit.Value = 3;
                var automatic = PanelPart<ToggleSwitch>(dialog, "BatchConversionNewContent");
                ((Microsoft.UI.Xaml.Automation.Provider.IToggleProvider)new ToggleSwitchAutomationPeer(automatic)
                    .GetPattern(PatternInterface.Toggle)).Toggle();
                Require(dialog.IsPrimaryButtonEnabled && bitrate.Visibility == Visibility.Visible, "自定义转换不能填写码率");
                InvokeButton((Button)DialogDismiss.TemplatePart(dialog, "PrimaryButton")!);
                var result = await operation!;
                Require(result is
                {
                    TargetId: "original", Profile: "custom", Quality: "custom", Bitrate: 6_500_000,
                    Container: "mkv", VideoCodec: "h264", AudioCodec: "aac", SyncNewContent: true, ItemLimit: 3
                },
                    "转换按钮没有提交所选服务器目标、自定义码率、自动转换和项目限制");
            });

        using var cancellation = new CancellationTokenSource();
        var pending = Pending<EmbyConversionOptions>();
        var readToken = CancellationToken.None;
        var cancelled = LibraryBatchDialogs.ConvertAsync(_root, 1, choices, (_, token) =>
        {
            readToken = token;
            return pending.Task;
        }, cancellation.Token);
        try
        {
            await UntilAsync(() => readToken.CanBeCanceled);
            cancellation.Cancel();
            Require(await cancelled is null && readToken.IsCancellationRequested, "取消转换表单没有取消读取或仍返回提交");
        }
        finally
        {
            cancellation.Cancel();
            pending.TrySetResult(choices);
            await cancelled;
        }
        await PosterCommandAsync(tag, "ConversionNoTarget", () => LibraryBatchDialogs.ConvertAsync(_root, 1, new(), Read, default),
            ready: dialog => UntilAsync(() => Descendants(dialog).OfType<TextBlock>()
                .Any(block => block.Name == "BatchConversionStatus" && PanelVisible(block))),
            inspect: dialog =>
            {
                Require(!dialog.IsPrimaryButtonEnabled && PanelPart<TextBlock>(dialog, "BatchConversionStatus").Text.Length > 0,
                    "没有转换目标时仍可提交或没有解释");
                return Task.CompletedTask;
            });
    }

    private async Task CheckEmptyChoicesAsync(string tag, EmbyItem item, IShellActions actions)
    {
        var collection = new CollectionDialog(item, [], allowCreate: false) { Title = "将 2 项加入合集" };
        await PosterSampleAsync(tag, collection, "CollectionNoCreate", inspect: () =>
        {
            Require(!collection.IsPrimaryButtonEnabled && collection.Chosen is null && collection.NewName is null
                && !PanelVisible(Get<TextBox>(collection, "NewBox")) && !PanelVisible(Get<ListView>(collection, "List")),
                "多选没有可用合集时仍能提交或新建");
            return CheckHintAsync(collection, "暂无可用合集，请先创建合集。");
        });
        await PosterCommandAsync(tag, "BatchEmpty", () => LibraryBatchDialogs.PlaylistAsync(_root, 2, [], default),
            inspect: dialog => CheckPlaylistAsync(dialog, batch: true));
        await PosterCommandAsync(tag, "PlexEmpty", () => PlexMenuDialogs.PlaylistAsync(_root, [], default),
            inspect: dialog => CheckPlaylistAsync(dialog, batch: false));
        await PosterCommandAsync(tag, "PlexNoVersion", () => PlexMenuDialogs.MediaInfoAsync(_root, item.Name,
            new PlexMediaInfo("movie", item.Name, []), default),
            inspect: dialog => CheckHintAsync(dialog, "服务器没有返回可显示的媒体版本"));
        await PosterCommandAsync(tag, "PlexNoPart", () => PlexMenuDialogs.MediaInfoAsync(_root, item.Name,
            new PlexMediaInfo("movie", item.Name, [new("v1", "1080p", "MKV", 0, 0, 0, [])]), default),
            inspect: dialog => CheckHintAsync(dialog, "该版本没有返回分段文件"));
        await PosterCommandAsync(tag, "JellyfinNoSource", () => JellyfinMediaInfoDialog.ShowAsync(_root,
            new JellyfinMediaInfoReport(item.Name, []), actions), inspect: dialog =>
            {
                var copies = Descendants(dialog).OfType<Button>().Where(b => AutomationProperties.GetAutomationId(b)
                    .StartsWith("MediaInfoCopy", StringComparison.Ordinal));
                Require(!copies.Any(), "无源报告仍提供复制操作");
                return CheckHintAsync(dialog, "服务器没有返回这个条目的媒体源信息。");
            });
        await PosterCommandAsync(tag, "JellyfinNoField", () => JellyfinMediaInfoDialog.ShowAsync(_root,
            new JellyfinMediaInfoReport(item.Name, [new("1080p", [], [new("Video", "视频", [])])]), actions),
            inspect: dialog => CheckHintAsync(dialog, "（没有更多字段）"));

        static Task CheckHintAsync(ContentDialog dialog, string text)
        {
            var hint = Descendants(dialog).OfType<TextBlock>().Single(label => PanelVisible(label) && label.Text == text);
            Require(hint.Style == PanelToken<Style>("EgPanelHintStyle") && hint.TextWrapping == TextWrapping.Wrap
                && Math.Abs(hint.FontSize - ThemeHost.CurrentProfile.Scale(PanelToken<double>("EgCaptionFontSize"))) < 0.01 && !hint.IsTextTrimmed
                && BrushColor(hint.Foreground) == BrushColor(PanelToken<Brush>("EgTextDimBrush")),
                $"{text} 没有沿用面板提示样式，或文字被裁切");
            return Task.CompletedTask;
        }

        static async Task CheckPlaylistAsync(ContentDialog dialog, bool batch)
        {
            var name = PanelPart<TextBox>(dialog, batch ? "BatchPlaylistName" : "PlexPlaylistName");
            var duplicates = batch ? PanelPart<CheckBox>(dialog, "BatchPlaylistSkipDuplicates") : null;
            Require(!Descendants(dialog).OfType<ComboBox>().Any(PanelVisible) && PanelVisible(name) && !dialog.IsPrimaryButtonEnabled
                && (!batch || duplicates?.IsChecked == true && PanelVisible(duplicates)), "无列表时新建、去重或空名称校验异常");
            await CheckHintAsync(dialog, batch ? "将所选 2 项添加到已有播放列表，或新建播放列表。" : "把这一项加入已有视频播放列表，或新建一个视频播放列表。");
            name.Text = "周末片单";
            await UntilAsync(() => dialog.IsPrimaryButtonEnabled && (duplicates is null || !PanelVisible(duplicates)));
            name.Text = " ";
            await UntilAsync(() => !dialog.IsPrimaryButtonEnabled && (duplicates is null || PanelVisible(duplicates)));
        }
    }

    private async Task CheckRemovedFolderAsync(string tag, FnNasRemovedFilesDialog dialog)
    {
        var model = dialog.ViewModel;
        var list = Get<ListView>(dialog, "FnNasRemovedList");
        var back = Get<Button>(dialog, "FnNasRemovedBack");
        var folder = model.Entries.Single(row => row.CanBrowse);
        var root = model.CurrentPath;
        Require(list.IsItemClickEnabled && back.Visibility == Visibility.Collapsed && model.Entries.Any(row => row.IsRemoved),
            "已移除根目录缺少可进入的文件夹、恢复项或意外显示返回键");
        list.SelectedItem = folder;
        await UntilAsync(() => ReferenceEquals(model.Selected, folder) && list.ContainerFromItem(folder) is ListViewItem { IsSelected: true });
        Require(!dialog.IsPrimaryButtonEnabled, "普通文件夹不应启用恢复");
        await model.OpenAsync(folder);
        await UntilAsync(() => model.CanGoBack && PanelVisible(back) && back.IsEnabled);
        await LayoutAsync(dialog);
        Require(model.FolderGuid == folder.Guid && model.CurrentPath == folder.Path && list.Items.Count == 0 && !dialog.IsPrimaryButtonEnabled
            && Descendants(dialog).OfType<TextBlock>().Any(t => PanelVisible(t) && t.Text == model.EmptyText),
            "子目录应只显示空目录提示，不能恢复正常媒体");
        Require(back.Style == PanelToken<Style>("EgDialogSecondaryButtonStyle"), "返回上级未使用次级按钮");
        RequireBodyLane(list);
        RequirePosterControls(dialog, $"fn-folder-{tag}", tag.StartsWith("hc-", StringComparison.Ordinal));
        await SaveProbeScreenAsync($"fn-folder-{tag}.png", PopupContaining(dialog));

        MetadataInvoke(back);
        await UntilAsync(() => model.CanUse && model.FolderGuid is null && back.Visibility == Visibility.Collapsed && list.Items.Count == 2);
        Require(!model.CanGoBack && model.CurrentPath == root && model.Selected is null && !dialog.IsPrimaryButtonEnabled
            && model.Entries.Contains(folder) && model.Entries.Any(row => row.IsRemoved), "返回上级没有恢复原目录和未选中状态");
    }

    private static async Task CheckLibraryPosterModeAsync(string tag, FnNasLibraryPosterDialog dialog)
    {
        var multiple = Get<RadioButton>(dialog, "MultipleOption");
        var single = Get<RadioButton>(dialog, "SingleOption");
        Require(FrameworkElementAutomationPeer.CreatePeerForElement(multiple)?.GetName() == "多张封面墙"
            && FrameworkElementAutomationPeer.CreatePeerForElement(single)?.GetName() == "单张封面"
            && single.IsChecked == false && PanelVisible(multiple) && PanelVisible(single), "封面模式初始选择或可访问名称错误");
        RequireRadioGroup(dialog, tag, 2, enabled: true, selected: multiple);
        SelectPanelRadio(single);
        await LayoutAsync(dialog);
        Require(single.IsChecked == true && multiple.IsChecked == false && !dialog.IsPrimaryButtonEnabled,
            "选择单张封面后仍选中多张，或无图可保存");
        RequireRadioGroup(dialog, tag, 2, enabled: true, selected: single);
        SelectPanelRadio(multiple);
        await LayoutAsync(dialog);
        Require(multiple.IsChecked == true && single.IsChecked == false && dialog.IsPrimaryButtonEnabled && !dialog.Changed,
            "切回封面墙未恢复，或切换时已经提交");
        RequireRadioGroup(dialog, tag, 2, enabled: true, selected: multiple);
    }

    private static string RequireRadioGroup(ContentDialog dialog, string tag, int count, bool enabled, RadioButton? selected)
    {
        var radios = Descendants(dialog).OfType<RadioButton>().Where(PanelVisible).ToArray();
        Require(radios.Length == count && (selected is null || radios.Contains(selected)), $"{tag} 单选项数量或选中对象错误");
        foreach (var radio in radios)
        {
            Require(radio.IsEnabled == enabled && radio.IsChecked == (radio == selected), $"{tag}/{radio.Name} 单选状态错误");
            RequirePanelRadio(radio, tag.StartsWith("hc-", StringComparison.Ordinal));
        }
        return $"enabled={radios.Count(radio => radio.IsEnabled)}/{radios.Length} selected={radios.SingleOrDefault(radio => radio.IsChecked == true)?.Name}";
    }

    private static void SelectPanelRadio(RadioButton radio)
    {
        // 切换选中项会更新自动化树，不能跨布局持有手工构造的旧 Peer。
        if (!radio.IsEnabled || !PanelVisible(radio) || FrameworkElementAutomationPeer.CreatePeerForElement(radio)
            ?.GetPattern(PatternInterface.SelectionItem) is not ISelectionItemProvider selection)
            throw new InvalidOperationException($"{radio.Name} 没有可用的单选操作");
        selection.Select();
    }

    private static void RequireCandidateCaptions(ListView results, bool highContrast)
    {
        // WinUI 把 Opacity 存为单精度，依赖属性读回时扩为 double。
        for (var i = 0; i < 2; i++)
        {
            var row = (ListViewItem)results.ContainerFromIndex(i);
            var labels = Descendants(row).OfType<TextBlock>().Where(PanelVisible).ToArray();
            var face = PanelPart<ListViewItemPresenter>(row, "Root");
            var ink = row.IsSelected ? BrushColor(face.SelectedForeground) : BrushColor(row.Foreground);
            Require(row.IsSelected == (i == 0) && labels.Length == 2 && labels[0].Opacity == 1
                && BrushColor(labels[0].Foreground) == BrushColor(labels[1].Foreground)
                && (BrushColor(labels[0].Foreground) == ink || !row.IsSelected && BrushColor(labels[0].Foreground) == BrushColor(face.PointerOverForeground))
                && labels[1].Opacity == (highContrast ? 1 : (double)0.72f),
                $"匹配候选 {i} 的标题和说明没有随行选中态继承前景，实际 {string.Join(",", labels.Select(l => $"{l.Text}/{l.Opacity}/{BrushColor(l.Foreground)}"))}");
        }
    }

    private static void RequireEpisodeTab(ToggleButton tab, string tag)
    {
        if (tag != "hc-resources")
        {
            RequirePageTab(tab);
            return;
        }
        Require(tab.IsChecked == true && tab.Style == PanelToken<Style>("EgPageTabStyle")
            && BrushColor(PanelPart<Border>(tab, "TabFill").Background) == BrushColor(PanelToken<Brush>("EgPageTabSelectedBackground"))
            && BrushColor(PanelPart<ContentPresenter>(tab, "TabLabel").Foreground) == BrushColor(PanelToken<Brush>("EgPageTabSelectedForeground")),
            $"{tag}/{tab.Name} 页签未使用高对比度选中颜色");
    }

    private static (string? State, Windows.UI.Color Ink) EpisodeTabFace(ToggleButton tab)
    {
        var label = PanelPart<ContentPresenter>(tab, "TabLabel");
        var root = (FrameworkElement)VisualTreeHelper.GetParent(label);
        var state = VisualStateManager.GetVisualStateGroups(root).Single(group => group.Name == "CommonStates").CurrentState?.Name;
        return (state, BrushColor(label.Foreground));
    }

    private static string RequireEpisodeTabs(ContentDialog dialog, string tag, bool enabled, ToggleButton selected)
    {
        var tabs = Descendants(Get<Border>(dialog, "EpisodeTabs")).OfType<ToggleButton>().Where(PanelVisible).ToArray();
        Require(tabs.Length == 4 && tabs.Contains(selected), $"{tag} 剧集页签数量或选中对象错误");
        foreach (var tab in tabs)
        {
            Require(tab.IsEnabled == enabled && tab.IsChecked == (tab == selected), $"{tag}/{tab.Name} 页签状态错误");
            if (!enabled)
            {
                var (state, actual) = EpisodeTabFace(tab);
                var expectedState = tab == selected ? "CheckedDisabled" : "Disabled";
                var expected = BrushColor(PanelToken<Brush>("EgTextFaintBrush"));
                Require(state == expectedState && actual == expected,
                    $"{tag}/{selected.Name}/{tab.Name} 确认期间页签未显示禁用态，实际 {state}/{actual}，应为 {expectedState}/{expected}");
            }
        }
        if (enabled) RequireEpisodeTab(selected, tag);
        return $"enabled={tabs.Count(tab => tab.IsEnabled)}/{tabs.Length} selected={selected.Name}";
    }

    private async Task CheckEpisodeTabsAsync(string tag)
    {
        var state = FnNasManageEpisodes.Create("第一季", "trim-s",
        [
            new JsonObject { ["media_guid"] = "m1", ["filename"] = "S01E01-A.mkv", ["season_number"] = 1, ["episode_number"] = 1 },
            new JsonObject { ["media_guid"] = "m2", ["filename"] = "S01E01-B.mkv", ["season_number"] = 1, ["episode_number"] = 1 },
            new JsonObject { ["media_guid"] = "m3", ["filename"] = "特别篇.mkv", ["season_number"] = 1, ["episode_number"] = -1 }
        ]);
        var writes = 0;
        Task RejectWrite()
        {
            writes++;
            throw NoPosterWrite();
        }
        var dialog = new FnNasManageEpisodesDialog(state, _ => RejectWrite(), (_, _) => RejectWrite());
        await PosterSampleAsync(tag, dialog, "episode-tabs", ready: async () =>
        {
            var list = Get<ListView>(dialog, "FileList");
            var cover = Get<Border>(dialog, "ConfirmPanel");
            var marked = Get<ToggleButton>(dialog, "MarkedTab");
            var problem = Get<InfoBar>(dialog, "Problem");
            Button? MarkButton() => Descendants(list).OfType<Button>().SingleOrDefault(button => button.Tag is "m1" && PanelVisible(button));
            await UntilAsync(() => MarkButton() is not null);
            MetadataInvoke(MarkButton()!);
            await UntilAsync(() => marked.Content as string == "待删除 (1)");
            foreach (var (name, guid) in new[] { ("MarkedTab", "m1"), ("UnknownTab", "m3"), ("VersionsTab", "m2") })
            {
                var tab = Get<ToggleButton>(dialog, name);
                Toggle(tab);
                await UntilAsync(() => tab.IsChecked == true && list.Items.Count == 1 && list.Items[0] is Grid row && row.Tag as string == guid);
                // Rendered 是窗口级回调，确认层可能在一帧中途才出现。保留这次读数，从确认层已可见的
                // 第一次 Rendering 起配对提交。原生禁用色可能晚于父层禁用，只有确认层完全挡住页签、
                // 命中和 UIA 均已隔离时才允许保留旧色读数。截屏后还要核对已被遮住的模板本身。
                var readings = new List<string>();
                var coverage = new List<string>();
                var rendered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var panelFrameStarted = false;
                void Read(string stage)
                {
                    Require(PanelVisible(cover) && !list.IsEnabled, $"{tag}/{name}/{stage} 确认层消失或列表仍可交互");
                    var expected = BrushColor(PanelToken<Brush>("EgTextFaintBrush"));
                    var tabs = Descendants(Get<Border>(dialog, "EpisodeTabs")).OfType<ToggleButton>().Where(PanelVisible).ToArray();
                    Require(tabs.Length == 4 && tabs.Contains(tab), $"{tag}/{name}/{stage} 剧集页签数量或选中对象错误");
                    foreach (var item in tabs)
                    {
                        var (state, ink) = EpisodeTabFace(item);
                        readings.Add($"{tag}/{name}/{item.Name} {stage} enabled={item.IsEnabled} checked={item.IsChecked} state={state} ink={ink} expected={expected}");
                        Require(!item.IsEnabled && item.IsChecked == (item == tab), $"{tag}/{name}/{stage}/{item.Name} 页签状态错误");
                    }
                }
                void RequireEpisodeCover(string stage)
                {
                    var tabs = Descendants(Get<Border>(dialog, "EpisodeTabs")).OfType<ToggleButton>().Where(PanelVisible).ToArray();
                    Require(tabs.Length == 4 && cover.IsHitTestVisible && cover.Opacity == 1 && cover.Background is SolidColorBrush fill
                        && fill.Color.A == 255 && fill.Opacity == 1, $"{tag}/{name}/{stage} 确认层未完全遮挡或无法命中");
                    foreach (var item in tabs)
                    {
                        var box = Bounds(item, cover);
                        var point = item.TransformToVisual(null).TransformPoint(new(item.ActualWidth / 2, item.ActualHeight / 2));
                        var hit = VisualTreeHelper.FindElementsInHostCoordinates(point, dialog).FirstOrDefault();
                        var peer = FrameworkElementAutomationPeer.CreatePeerForElement(item);
                        var toggle = peer?.GetPattern(PatternInterface.Toggle) as IToggleProvider;
                        var covered = hit is not null && Inside(hit, cover);
                        var line = FormattableString.Invariant($"{tag}/{name}/{item.Name} {stage} panel={cover.ActualWidth:0.##},{cover.ActualHeight:0.##} rect={box.X:0.##},{box.Y:0.##},{box.Width:0.##},{box.Height:0.##} hit={covered} peer={peer?.IsEnabled()} toggle={toggle?.ToggleState}");
                        coverage.Add(line);
                        Require(box.Left >= 0 && box.Top >= 0 && box.Right <= cover.ActualWidth && box.Bottom <= cover.ActualHeight
                            && covered && peer is not null && !peer.IsEnabled() && toggle is not null
                            && toggle.ToggleState == (item == tab ? ToggleState.On : ToggleState.Off), line);
                    }
                }
                void OnRendering(object? sender, object args)
                {
                    if (rendered.Task.IsCompleted || panelFrameStarted) return;
                    try
                    {
                        if (!PanelVisible(cover)) return;
                        Read("rendering");
                        panelFrameStarted = true;
                    }
                    catch (Exception error) { rendered.TrySetException(error); }
                }
                void OnRendered(object? sender, RenderedEventArgs args)
                {
                    if (rendered.Task.IsCompleted) return;
                    try
                    {
                        if (!panelFrameStarted)
                        {
                            if (PanelVisible(cover)) Read("partial");
                            return;
                        }
                        Read("rendered");
                        RequireEpisodeCover("rendered");
                        rendered.TrySetResult();
                    }
                    catch (Exception error) { rendered.TrySetException(error); }
                }
                CompositionTarget.Rendering += OnRendering;
                CompositionTarget.Rendered += OnRendered;
                string before;
                try
                {
                    ClickDialogPrimary(dialog);
                    await UntilAsync(() => PanelVisible(cover));
                    await RequireConfirmationFocus(dialog, list);
                    Read("focus");
                    await rendered.Task.WaitAsync(TimeSpan.FromSeconds(3));
                    await SaveProbeScreenAsync($"fn-tab-confirm-{tag}-{name}.png", PopupContaining(dialog));
                    Read("captured");
                    RequireEpisodeCover("captured");
                    before = RequireEpisodeTabs(dialog, tag, enabled: false, selected: tab);
                }
                finally
                {
                    CompositionTarget.Rendering -= OnRendering;
                    CompositionTarget.Rendered -= OnRendered;
                    File.AppendAllLines(Path.Combine(_options.Paths.LogDirectory, "fn-tab-frames.txt"), readings);
                    File.AppendAllLines(Path.Combine(_options.Paths.LogDirectory, "fn-tab-cover.txt"), coverage);
                }
                MetadataInvoke(Get<Button>(dialog, "ConfirmCancel"));
                await UntilAsync(() => cover.Visibility == Visibility.Collapsed && tab.IsEnabled && dialog.IsPrimaryButtonEnabled);
                await LayoutAsync(dialog);
                Require(ReferenceEquals(FocusManager.GetFocusedElement(dialog.XamlRoot), tab) && tab.IsChecked == true
                    && list.Items.Count == 1 && list.Items[0] is Grid file && file.Tag as string == guid
                    && state.PendingDeletion().Single().MediaGuid == "m1" && !dialog.Changed, $"{tag}/{name} 取消后失焦、错行或丢失标记");
                Require(writes == 0 && !problem.IsOpen, $"{tag}/{name} 取消后仍尝试提交或显示错误");
                var after = RequireEpisodeTabs(dialog, tag, enabled: true, selected: tab);
                File.AppendAllText(Path.Combine(_options.Paths.LogDirectory, "fn-tab-states.txt"),
                    $"{tag} {name} confirm={before} cancel={after} focus={tab.Name} pending={state.PendingDeletion().Count} writes={writes}\n");
                await SaveProbeScreenAsync($"fn-tab-restored-{tag}-{name}.png", PopupContaining(dialog));
            }
        });
    }

    private async Task CheckEpisodeGroupsAsync(string tag)
    {
        var width = (int)Math.Round(_root.ActualWidth);
        var height = (int)Math.Round(_root.ActualHeight);
        try
        {
            await LayoutAtClientSizeAsync(_root, 580, 790);
            var files = Enumerable.Range(0, 36).Select(index => new JsonObject
            {
                ["media_guid"] = $"m{index}",
                ["filename"] = $"演示文件 {index + 1}.mkv",
                ["season_number"] = 1,
                ["episode_number"] = 1 + index * FnNasManageEpisodes.GroupSize
            }).ToArray();
            var dialog = new FnNasManageEpisodesDialog(FnNasManageEpisodes.Create("长篇第一季", "trim-s", files),
                _ => throw NoPosterWrite(), (_, _) => throw NoPosterWrite());
            await PosterSampleAsync(tag, dialog, "episode-groups", ready: async () =>
            {
                var scroll = Get<ScrollViewer>(dialog, "GroupScroll");
                var bar = Get<WrapRow>(dialog, "GroupBar");
                await UntilAsync(() => PanelVisible(scroll) && bar.Children.Count == files.Length && scroll.ScrollableHeight > 0);
                var last = (Button)bar.Children.Last();
                RequireBodyLane(scroll);
                Require(last.Focus(FocusState.Keyboard), "窄窗无法聚焦末组");
                last.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
                await UntilAsync(() => scroll.VerticalOffset > 0);
                await LayoutAsync(scroll);
                var bounds = last.TransformToVisual(scroll).TransformBounds(new(0, 0, last.ActualWidth, last.ActualHeight));
                Require(bounds.X >= -1 && bounds.Y >= -1 && bounds.Right <= scroll.ActualWidth + 1 && bounds.Bottom <= scroll.ActualHeight + 1
                    && scroll.ScrollableWidth == 0, $"窄窗最后分组被裁切 {bounds}，视口 {scroll.ActualWidth}×{scroll.ActualHeight}");
                MetadataInvoke(last);
                var list = Get<ListView>(dialog, "FileList");
                await UntilAsync(() =>
                {
                    if (list.ContainerFromIndex(files.Length - 1) is not ListViewItem row || !PanelVisible(row)) return false;
                    var box = row.TransformToVisual(list).TransformBounds(new(0, 0, row.ActualWidth, row.ActualHeight));
                    return box.Y >= -1 && box.X >= -1 && box.Bottom <= list.ActualHeight + 1 && box.Right <= list.ActualWidth + 1;
                });
                Require(Math.Abs(scroll.ActualHeight - 3 * last.ActualHeight - 2 * bar.RowSpacing) <= 1,
                    "末组上方应显示三整排，不能露出上一排底边");
            });
        }
        finally { await LayoutAtClientSizeAsync(_root, width, height); }
    }

    private static async Task RequireConfirmationFocus(ContentDialog dialog, ListView underlying)
    {
        var cancel = Get<Button>(dialog, "ConfirmCancel");
        await UntilAsync(() => ReferenceEquals(FocusManager.GetFocusedElement(dialog.XamlRoot), cancel));
        Require(!PanelVisible(PanelPart<Grid>(dialog, "CommandSpace")) && dialog.DefaultButton == ContentDialogButton.None,
            "内层确认时外层底栏仍有第二套取消键或默认键");
        Require(cancel.IsEnabled && PanelVisible(cancel) && !underlying.IsEnabled, "确认区域未接管焦点或下层列表仍能交互");
    }

    // 复用 Jellyfin 的版本、授权和内存文件选择器，只允许匿名读取。由真实选择按钮打开草稿，右上角关闭。
    private async Task CheckSubtitleUploadAsync(string tag)
    {
        using var fixture = CreateFixture();
        var server = new JellyfinUploadProbeServer();
        var writes = 0;
        fixture.Transport.Reply = (request, token) =>
        {
            if (request.Method == HttpMethod.Get) return server.Reply(request, token);
            Interlocked.Increment(ref writes);
            throw NoPosterWrite();
        };
        await fixture.SelectAsync("jellyfin-upload.invalid", kind: MediaServerKind.Jellyfin);
        var scope = fixture.Session.Capture();
        Require(scope.CanUploadSubtitles == true, "匿名账号没有获得 Jellyfin 字幕上传授权");
        var item = await scope.ExecuteAsync((client, token) => client.GetItemAsync(JellyfinUploadA, token, EmbyFields.Files), CancellationToken.None);
        var services = item.MediaSources.Select(source => new ServerSubtitles(scope, item, source)).ToArray();
        var dialog = CreateJellyfinUploadDialog(item, services, scope);
        ApplyPosterContrast(dialog, tag);
        var shown = dialog.ShowAsync().AsTask();
        try
        {
            await LayoutAsync(dialog);
            var pick = Get<Button>(dialog, "PickSubtitleButton");
            var submit = Get<Button>(dialog, "UploadSubtitleButton");
            var draft = Get<StackPanel>(dialog, "UploadDraft");
            Require(PanelVisible(pick) && pick.IsEnabled && !submit.IsEnabled && draft.Visibility == Visibility.Collapsed
                && Get<Grid>(dialog, "ForcedOnlyRow").Visibility == Visibility.Collapsed,
                "选文件前应隐藏上传草稿及 Jellyfin 不支持的强制搜索筛选");
            MetadataInvoke(pick);
            await UntilAsync(() => !Get<bool>(dialog, "_busy") && PanelVisible(draft) && submit.IsEnabled);
            await LayoutAsync(dialog);
            Require(Get<TextBlock>(dialog, "UploadFileText").Text.Contains("原字节.srt", StringComparison.Ordinal),
                "上传草稿未显示匿名文件选择器的文件名");
            var language = Get<ComboBox>(dialog, "UploadLanguageBox");
            var forced = Get<ToggleSwitch>(dialog, "UploadForced");
            var hearing = Get<ToggleSwitch>(dialog, "UploadHearingImpaired");
            Require(!forced.IsOn && !hearing.IsOn && language.SelectedItem is ComboBoxItem { Tag: "chi" }, "字幕上传默认语言或标记错误");
            await RequireSelectionCornersAsync(language);
            language.SelectedItem = language.Items.OfType<ComboBoxItem>().Single(option => option.Tag is "eng");
            foreach (var toggle in new[] { forced, hearing })
            {
                Require(toggle.Style == PanelToken<Style>("EgPanelCompactLabeledSwitchStyle"),
                    $"{toggle.Name} 带标题的开关未使用紧凑样式");
                ((IToggleProvider)new ToggleSwitchAutomationPeer(toggle).GetPattern(PatternInterface.Toggle)).Toggle();
            }
            await UntilAsync(() => forced.IsOn && hearing.IsOn && language.SelectedItem is ComboBoxItem { Tag: "eng" });
            await LayoutAsync(dialog);
            var scroll = Get<ScrollViewer>(dialog, "SubtitleScroll");
            var section = Get<StackPanel>(dialog, "UploadSection");
            var top = section.TransformToVisual(scroll).TransformPoint(new(0, 0)).Y + scroll.VerticalOffset;
            await ScrollProbeAsync(scroll, top - PanelRowHeight / 2);
            await LayoutAsync(dialog);
            CheckField(language, language.Header, language.HeaderTemplate, PanelPart<Border>(language, "Background"));
            foreach (var toggle in new[] { forced, hearing })
                CheckField(toggle, toggle.Header, toggle.HeaderTemplate, PanelPart<Grid>(toggle, "SwitchAreaGrid"));
            RequireInView(pick);
            RequireInView(submit);
            RequireBodyLane(scroll);
            await SaveProbeScreenAsync($"poster-{tag}-subtitle-upload.png", PopupContaining(dialog));
            RequirePosterControls(dialog, $"{tag}-subtitle-upload", tag.StartsWith("hc-", StringComparison.Ordinal));
            Require(!shown.IsCompleted && PanelVisible(draft) && forced.IsOn && hearing.IsOn && submit.IsEnabled
                && language.SelectedItem is ComboBoxItem { Tag: "eng" }, "实拍期间上传草稿被关闭或选择状态发生变化");
            MetadataInvoke(Get<Button>(dialog, "HeaderCloseButton"));
            await UntilAsync(() => shown.IsCompleted);
            Require(await shown == ContentDialogResult.None && !dialog.Touched && !dialog.NeedsRefresh
                && writes == 0 && server.Writes == 0 && fixture.Actions.Plays == 0,
                "取消字幕上传草稿不应写入、触发父级刷新或播放");

            void RequireInView(FrameworkElement element)
            {
                var bounds = element.TransformToVisual(scroll).TransformBounds(new(0, 0, element.ActualWidth, element.ActualHeight));
                Require(PanelVisible(element) && bounds.X >= -1 && bounds.Y >= -1 && bounds.Bottom <= scroll.ActualHeight + 1
                    && bounds.Right <= scroll.ActualWidth - scroll.Padding.Right + 1,
                    $"上传草稿 {element.Name} 越出正文或遮住滚动条，实际 {bounds}");
            }

            void CheckField(Control control, object header, DataTemplate template, FrameworkElement input)
            {
                Require(control.IsEnabled && header is string { Length: > 0 } && template == PanelToken<DataTemplate>("EgPanelFieldHeaderTemplate")
                    && !string.IsNullOrWhiteSpace(AutomationProperties.GetName(control)), $"{control.Name} 未采用共享标题模板或缺少读屏名称");
                var label = Descendants(control).OfType<TextBlock>().Single(text => PanelVisible(text)
                    && text.Style == PanelToken<Style>("EgPanelFieldLabelStyle") && text.Text == (string)header);
                RequireInView(control);
                RequireInView(label);
                RequireInView(input);
                var end = label.TransformToVisual(input).TransformPoint(new(0, label.ActualHeight)).Y;
                Require(end <= 1 - label.Margin.Bottom, $"{control.Name} 标题和输入区域之间未保留字段间距");
            }
        }
        finally
        {
            if (!shown.IsCompleted) dialog.Hide();
            await shown;
        }
    }

    private async Task CheckSubtitleConfirmationAsync(string tag, ContentDialog dialog, string action)
    {
        var delete = Descendants(dialog).OfType<Button>().First(b => b.Name == action && PanelVisible(b) && b.IsEnabled);
        var confirm = Get<Border>(dialog, "DeleteConfirmation");
        MetadataInvoke(delete);
        await UntilAsync(() => PanelVisible(confirm));
        await LayoutAsync(confirm);
        var id = $"{tag}-{dialog.GetType().Name}-confirm";
        RequirePosterControls(dialog, id, tag.StartsWith("hc-", StringComparison.Ordinal));
        await SaveProbeScreenAsync($"poster-{id}.png", PopupContaining(dialog));
        await CheckDangerStatesAsync(Get<Button>(dialog, "ConfirmDeleteButton"), id);
        MetadataInvoke(Get<Button>(dialog, "CancelDeleteButton"));
        await UntilAsync(() => confirm.Visibility == Visibility.Collapsed && delete.IsEnabled);
    }

    private async Task CheckFileMenuAsync(string tag, FnNasLibraryFilesDialog files, bool confirmDelete = false)
    {
        var more = Descendants(files).OfType<Button>().First(b => b.Name == "FnNasFileMore"
            && (confirmDelete || b.Tag is FnNasRemovedFile { Blacked: true }));
        Require(PanelVisible(more) && new ButtonAutomationPeer(more).GetName() == "更多", "库文件视图没有可读的行操作入口");
        var panel = Get<Border>(files, "ConfirmPanel");
        Require(panel.Visibility == Visibility.Collapsed, "库文件删除确认层提前显示");
        MetadataInvoke(more);
        var highContrast = tag.StartsWith("hc-", StringComparison.Ordinal);
        try
        {
            var text = confirmDelete ? "删除文件" : "重新加入媒体库";
            MenuFlyoutItem? action = null;
            await UntilAsync(() => (action = OpenMenuPopups().SelectMany(p => Descendants(p.Child)).OfType<MenuFlyoutItem>()
                .SingleOrDefault(row => row.Text == text && PanelVisible(row))) is not null);
            await LayoutAsync(more);
            RequirePosterMenu(highContrast, inFrame: true);
            var menuName = confirmDelete ? "folder-menu" : "file-menu";
            await SaveProbeScreenAsync($"poster-{tag}-{menuName}.png", [.. PopupContaining(files), .. OpenMenuPopups()]);
            RequirePosterMenu(highContrast, inFrame: true);
            if (confirmDelete) new MenuFlyoutItemAutomationPeer(action!).Invoke();
        }
        finally { foreach (var popup in OpenMenuPopups()) popup.IsOpen = false; }
        await UntilAsync(() => OpenMenuPopups().Length == 0);
        if (!confirmDelete) return;
        await UntilAsync(() => PanelVisible(panel));
        await LayoutAsync(panel);
        Require(more.Tag is FnNasRemovedFile row && Get<TextBlock>(files, "ConfirmTitle").Text == $"删除「{row.Name}」？",
            "确认层没有显示待删除的文件名");
        await RequireConfirmationFocus(files, Get<ListView>(files, "Files"));
        Require(!more.IsEnabled, "文件确认期间行菜单入口仍能交互");
        RequirePosterControls(files, $"{tag}-file-confirm", highContrast);
        await SaveProbeScreenAsync($"poster-{tag}-file-confirm.png", PopupContaining(files));
        MetadataInvoke(Descendants(panel).OfType<Button>().Single(b => b.Content as string == "取消"));
        await UntilAsync(() => panel.Visibility == Visibility.Collapsed && more.IsEnabled);
        await UntilAsync(() => PanelVisible(PanelPart<Grid>(files, "CommandSpace")));
        Require(files.DefaultButton == ContentDialogButton.Close && ReferenceEquals(FocusManager.GetFocusedElement(files.XamlRoot), more), "取消文件删除后没有恢复行菜单入口焦点");
    }

    private Task PosterMenuThemesAsync() => InPosterThemesAsync(async tag =>
    {
        _window!.Activate();
        await CheckPosterCardMenusAsync(tag);
        await CheckPosterBatchMenuAsync(tag);
    });

    private async Task CheckPosterCardMenusAsync(string tag)
    {
        await LayoutAtClientSizeAsync(_root, 1060, 930);
        var bytes = await FixtureImageAsync(300, 450);
        foreach (var kind in new[] { MediaServerKind.Emby, MediaServerKind.Jellyfin, MediaServerKind.Plex, MediaServerKind.FnNas })
        {
            using var fixture = CreateFixture();
            var plex = new PlexMenuProbeServer();
            var emby = new EmbyCardMenuProbeServer(bytes);
            fixture.Transport.AllowPlexProfile = kind == MediaServerKind.Plex;
            fixture.Transport.Reply = kind switch
            {
                MediaServerKind.Plex => plex.ReplyAsync,
                MediaServerKind.Jellyfin => new JellyfinCardMenuServer(true, bytes).ReplyAsync,
                MediaServerKind.FnNas => new FnNasSubtitleProbeState { Administrator = true }.ReplyAsync,
                _ => emby.ReplyAsync
            };
            await fixture.SelectAsync($"{kind.ToString().ToLowerInvariant()}-menu.invalid", kind: kind);
            var scope = fixture.Session.Capture();
            fixture.Actions.MenuPermissions = _ => new ItemMenuPermissions(IsAdministrator: true, CanManageSubtitles: true);
            var item = scope.Bind(kind == MediaServerKind.Plex ? plex.MovieSeed() : new EmbyItem
            {
                Id = "movie",
                Name = "夏日列车",
                Type = EmbyItemType.Movie,
                FnNasTrimId = "trim-1"
            });
            if (kind == MediaServerKind.Plex) fixture.Actions.PlexMenu = plex.Caps;
            var writes = 0;
            if (kind == MediaServerKind.FnNas) fixture.Actions.FnNasRemove = (_, _, _, _, _) =>
            {
                writes++;
                throw NoPosterWrite();
            };
            var canSelect = scope.Connection.Capabilities.SupportsBatchSelection;
            Require(canSelect == (kind != MediaServerKind.FnNas), $"{kind} 多选能力与媒体库不符");
            var card = new CardItem(item, fixture.Images, 180);
            var owner = new Button { Content = $"{kind} · {item.Name} · 更多", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
            _root.Children.Add(owner);
            MenuFlyout? menu = null;
            try
            {
                await LayoutAsync(owner);
                // 切换主题时首个临时菜单可能随系统焦点重置被关闭。重走入口，截图前后都核对同一张菜单。
                for (var attempt = 0; attempt < 2; attempt++)
                {
                    menu = ItemCommands.Show(fixture.Session, fixture.Actions, owner, card, null,
                        select: canSelect ? _ => () => throw NoPosterWrite() : null,
                        playFromHere: row => ItemCommands.PlayFromHere([card], row), visible: [card]);
                    await UntilAsync(() => OpenMenuPopups().Length > 0);
                    await LayoutAsync(owner);
                    if (!menu.IsOpen && attempt == 0) continue;
                    var highContrast = tag.StartsWith("hc-", StringComparison.Ordinal);
                    RequirePosterMenu(highContrast, inFrame: true);
                    var selection = menu.Items.OfType<MenuFlyoutItem>()
                        .SingleOrDefault(row => AutomationProperties.GetAutomationId(row) == "LibrarySelectItem");
                    Require((selection is not null) == canSelect, $"{kind} 多选行与服务能力不符");
                    if (selection is not null)
                        Require(PanelVisible(selection) && selection.Style == PanelToken<Style>("EgPanelMenuItemStyle")
                            && selection.Text == "多选", $"{kind} 多选行没有使用普通菜单行的模板");
                    RequireStreamlinedItemMenu(menu.Items, item);
                    if (kind == MediaServerKind.Emby)
                        Require(menu.Items.Any(row => row.Tag is ItemCommand.PlayAllFromHere), "Emby 实际列表缺少从这里播放");
                    if (kind == MediaServerKind.Plex) Require(menu.Items.Any(row => row.Tag is ItemCommand.AddToCollection)
                        && menu.Items.Any(row => row.Tag is ItemCommand.AddToPlaylist), "Plex 授权后菜单缺少合集或播放列表");
                    if (kind == MediaServerKind.FnNas) Require(menu.Items.Any(row => row.Tag is ItemCommand.RemoveFromLibrary), "飞牛管理员菜单缺少移出媒体库");
                    Require(!menu.Items.Any(row => AutomationProperties.GetAutomationId(row) == "SessionVideoQueue"),
                        $"{kind} 没有待播项却出现会话队列");
                    await SaveProbeScreenAsync($"poster-{tag}-menu-{kind}.png", OpenMenuPopups());
                    if (menu.IsOpen || attempt != 0) break;
                }
                Require(menu?.IsOpen == true && writes == 0 && fixture.Actions.Plays == 0, $"{tag}/{kind} 菜单截图期间关闭、播放或写入");
                RequirePosterMenu(tag.StartsWith("hc-", StringComparison.Ordinal), inFrame: true);
                if (kind == MediaServerKind.Emby)
                {
                    menu!.Hide();
                    await UntilAsync(() => OpenMenuPopups().Length == 0);
                    await CheckPosterQueueAsync(tag, fixture, owner, card);
                    await CheckPosterMovieMenusAsync(tag, fixture, owner);
                    Require(emby.WriteRequests == 0, $"{tag} 展开 MoviePilot 菜单时发生 Emby 写入");
                }
                else if (kind == MediaServerKind.Plex)
                {
                    menu!.Hide();
                    await UntilAsync(() => OpenMenuPopups().Length == 0);
                    await CheckPosterMenuFillAsync(tag, fixture, owner, card, plex);
                }
                if (kind != MediaServerKind.Emby)
                {
                    menu!.Hide();
                    await UntilAsync(() => OpenMenuPopups().Length == 0);
                    var episode = new CardItem(scope.Bind(new EmbyItem
                    {
                        Id = "episode",
                        Type = EmbyItemType.Episode,
                        Name = "第一集",
                        SeriesId = "series"
                    }), fixture.Images, 180);
                    menu = ItemCommands.Show(fixture.Session, fixture.Actions, owner, episode, null);
                    await UntilAsync(() => menu.IsOpen);
                    RequireStreamlinedItemMenu(menu.Items, episode.Item);
                }
            }
            finally
            {
                menu?.Hide();
                _root.Children.Remove(owner);
                await UntilAsync(() => OpenMenuPopups().Length == 0);
            }

            // 详情菜单有独立的系统材质，不能让页面版式探针的前置失败挡住两级菜单验收。
            if (kind == MediaServerKind.Emby)
            {
                fixture.Transport.Reply = DetailReplies([item], _ => bytes, getOnlyMessage: "详情菜单只能读取匿名电影");
                await WithProbeFrameAsync(async frame =>
                {
                    await LayoutAtClientSizeAsync(_root, 1280, 1080);
                    var page = await NavigateDetailAsync(frame, fixture.Services, item);
                    page.AttachWindow(_window!);
                    await CheckDetailMenuAcrylicAsync(page, fixture, tag, poster: true);
                    Require(fixture.Actions.Plays == 0, "展开详情菜单触发了播放");
                });
                await LayoutAtClientSizeAsync(_root, 1060, 930);
            }
        }
    }

    private static string RequireItemMenuGroups(IEnumerable<MenuFlyoutItemBase> entries)
    {
        var labels = new List<string>();
        var separator = true;
        foreach (var entry in entries)
        {
            var rule = entry is MenuFlyoutSeparator;
            Require(!rule || !separator, "更多菜单开头或相邻分组之间出现多余分隔线");
            separator = rule;
            var label = entry switch
            {
                MenuFlyoutItem item => item.Text,
                MenuFlyoutSubItem group => group.Text,
                MenuFlyoutSeparator => "│",
                _ => throw new InvalidOperationException("更多菜单包含未知控件：" + entry.GetType().Name)
            };
            Require(label is not ("连播" or "Autoplay")
                && AutomationProperties.GetAutomationId(entry) is not ("CardContinueMenuItem" or "DetailContinueMenuItem"),
                "更多菜单仍有连播入口");
            labels.Add(label);
        }
        Require(!separator, "更多菜单为空或以分隔线结尾");
        return string.Join(" ", labels);
    }

    private static void RequireStreamlinedItemMenu(IEnumerable<MenuFlyoutItemBase> entries, EmbyItem item)
    {
        RequireItemMenuGroups(entries);
        var emby = item.Source?.Connection.ServerKind == MediaServerKind.Emby;
        foreach (var entry in entries)
        {
            if (item.Source?.Connection.ServerKind is MediaServerKind.Jellyfin or MediaServerKind.FnNas)
                Require(entry.Tag is not (ItemCommand.MarkPlayed or ItemCommand.MarkUnplayed or ItemCommand.Favorite or ItemCommand.Unfavorite),
                    $"{item.Type} 更多菜单重复了卡片的观看或收藏按钮");
            Require(entry.Tag is not ItemCommand.Details || emby && !string.IsNullOrEmpty(item.PlaylistItemId),
                $"{item.Type} 普通卡片更多菜单仍有详细信息入口");
            Require(entry.Tag is not ItemCommand.OpenSeries, $"{item.Type} 仍有网页桌面菜单未提供的打开所属剧集入口");
            Require(!emby || entry.Tag is not (ItemCommand.MediaInfo or ItemCommand.MoreMediaInfo),
                $"Emby {item.Type} 更多菜单仍有网页未提供的入口：{entry.Tag}");
            Require(!emby || entry.Tag is not ItemCommand.OpenSeason
                || item.Type == EmbyItemType.Episode && !string.IsNullOrEmpty(item.SeasonId), "Emby 打开所属季没有真实父季");
            Require(!item.IsPlayable || entry.Tag is not (ItemCommand.Play or ItemCommand.RestartPlay)
                || item.IsFnNasResumeRecord && !entries.Any(row => row.Tag is ItemCommand.PlayFromBeginning),
                $"{item.Type} 单个视频更多菜单仍有重复播放入口");
            if (entry is MenuFlyoutSubItem submenu) RequireStreamlinedItemMenu(submenu.Items, item);
        }
    }

    private async Task CheckPosterQueueAsync(string tag, Fixture fixture, Button owner, CardItem card)
    {
        fixture.Actions.HasPendingVideoQueue = true;
        try
        {
            foreach (var resume in new[] { true, false })
            {
                fixture.Actions.CanResumeVideoQueue = resume;
                var menu = ItemCommands.Show(fixture.Session, fixture.Actions, owner, card, null);
                await CapturePosterSubmenuAsync(tag, owner, menu, resume ? "queue" : "queue-clear", "SessionVideoQueue", "本次播放队列",
                    resume ? [("ResumeVideoQueue", "继续本次队列"), ("ClearVideoQueue", "清空待播项")] : [("ClearVideoQueue", "清空待播项")]);
                Require(fixture.Actions.QueueCommands == 0 && fixture.Actions.Plays == 0, $"{tag} 展开子菜单触发了队列命令或播放");
            }
        }
        finally
        {
            fixture.Actions.CanResumeVideoQueue = false;
            fixture.Actions.HasPendingVideoQueue = false;
        }
    }

    private async Task CheckPosterMovieMenusAsync(string tag, Fixture fixture, Button owner)
    {
        var item = fixture.Session.Capture().Bind(new EmbyItem
        {
            Id = "anime",
            Name = "离线示例动画",
            Type = EmbyItemType.Movie,
            Genres = ["日本动画"]
        });
        var card = new CardItem(item, fixture.Images, 180);
        var original = owner.Content;
        owner.Content = $"Emby · {item.Name} · 更多";
        try
        {
            await LayoutAsync(owner);
            await CheckPosterMenuFillAsync(tag, fixture, owner, card);
            fixture.Actions.MoviePilotEnabled = fixture.Actions.MoviePilotMediaManagementEnabled = fixture.Actions.MoviePilotSmartReorganizeEnabled = true;
            MenuFlyout Open() => ItemCommands.Show(fixture.Session, fixture.Actions, owner, card, null);
            await CapturePosterSubmenuAsync(tag, owner, Open(), "sources", "SearchVersionSources", "搜索不同版本",
                [("ItemMoviePilotVersions", "MoviePilot"), ("ItemAniBtVersions", "AniBT")]);
            await CapturePosterSubmenuAsync(tag, owner, Open(), "reorganize", "MoviePilotReorganizeMenu", "重新整理",
                [("ItemMoviePilotReorganize", "手动整理…"), ("ItemMoviePilotSmartReorganize", "智能整理"), ("ItemAniBtScrape", "AniBT 识别")]);
            await CapturePosterSubmenuAsync(tag, owner, Open(), "management", "MoviePilotMediaManagement", "媒体管理",
                [("ItemMoviePilotDeleteRecord", "仅删除记录"), ("ItemMoviePilotDeleteSource", "删记录和源文件"),
                 ("ItemMoviePilotDeleteDestination", "删记录和库文件"), ("ItemMoviePilotDeleteAll", "删除记录及两端")]);
            Require(fixture.Actions.Plays == 0 && fixture.Actions.QueueCommands == 0, $"{tag} 展开来源、整理或管理时执行了命令");
        }
        finally
        {
            owner.Content = original;
            fixture.Actions.MoviePilotEnabled = fixture.Actions.MoviePilotMediaManagementEnabled = fixture.Actions.MoviePilotSmartReorganizeEnabled = false;
        }
    }

    // 保留按完整权限直接展开的样本。这里额外从权限未知的同一张菜单等待通知，不重新调用 Show。
    private async Task CheckPosterMenuFillAsync(string tag, Fixture fixture, Button owner, CardItem card, PlexMenuProbeServer? plex = null)
    {
        var shell = fixture.Actions;
        var requests = fixture.Transport.Requests.Count;
        var previous = shell.PlexMenu;
        var stages = new List<string>();
        ItemCommand[] plexRows = [ItemCommand.AddToPlaylist, ItemCommand.AddToCollection, ItemCommand.MediaInfo, ItemCommand.RefreshMetadata];
        var service = plex is null ? "MoviePilot" : "Plex";
        if (plex is not null) shell.PlexMenu = null;
        var menu = ItemCommands.Show(fixture.Session, shell, owner, card, null);
        try
        {
            await UntilAsync(() => menu.IsOpen && OpenMenuPopups().Length == 1);
            await LayoutAsync(owner);
            var presenter = Descendants(OpenMenuPopup().Child).OfType<MenuFlyoutPresenter>().Single(PanelVisible);
            CheckRows();
            if (plex is not null)
            {
                shell.PlexMenu = plex.Caps;
                fixture.Session.NotifyPermissionsChanged(fixture.Session.Capture());
                await UntilAsync(() => menu.Items.Any(row => row.Tag is ItemCommand.RefreshMetadata));
                await LayoutAsync(owner);
                await CaptureAsync($"permission-plex-{tag}.png", plexRows);
                Require(plex.Writes.Count == 0, $"{tag} Plex 补齐能力时发生写入");
            }
            else
            {
                shell.MoviePilotEnabled = true;
                shell.RaiseMoviePilotAvailabilityChanged();
                await LayoutAsync(owner);
                CheckRows(ItemCommand.MoviePilotSubtitles, ItemCommand.MoviePilotVersions, ItemCommand.MoviePilotReorganizeMenu);
                CheckChildren(ItemCommand.MoviePilotVersions, ItemCommand.MoviePilotVersions, ItemCommand.AniBtVersions);
                CheckChildren(ItemCommand.MoviePilotReorganizeMenu, ItemCommand.MoviePilotReorganize, ItemCommand.AniBtScrape);

                shell.MoviePilotMediaManagementEnabled = shell.MoviePilotSmartReorganizeEnabled = true;
                shell.RaiseMoviePilotAvailabilityChanged();
                await LayoutAsync(owner);
                await CaptureAsync($"permission-moviepilot-{tag}.png", ItemCommand.MoviePilotSubtitles, ItemCommand.MoviePilotVersions,
                    ItemCommand.MoviePilotReorganizeMenu, ItemCommand.MoviePilotMediaManagement);
                CheckChildren(ItemCommand.MoviePilotVersions, ItemCommand.MoviePilotVersions, ItemCommand.AniBtVersions);
                CheckChildren(ItemCommand.MoviePilotReorganizeMenu, ItemCommand.MoviePilotReorganize, ItemCommand.MoviePilotSmartReorganize,
                    ItemCommand.AniBtScrape);
                CheckChildren(ItemCommand.MoviePilotMediaManagement, ItemCommand.MoviePilotDeleteRecord, ItemCommand.MoviePilotDeleteSource,
                    ItemCommand.MoviePilotDeleteDestination, ItemCommand.MoviePilotDeleteAll);

                shell.MoviePilotEnabled = shell.MoviePilotMediaManagementEnabled = shell.MoviePilotSmartReorganizeEnabled = false;
                shell.RaiseMoviePilotAvailabilityChanged();
                await UntilAsync(() => !menu.IsOpen && OpenMenuPopups().Length == 0);
                stages.Add("closed");
            }
            Require(fixture.Transport.Requests.Count == requests, $"{tag}/{service} 补齐菜单时意外发起网络请求");
            Require(shell.Plays == 0 && shell.QueueCommands == 0 && shell.Opened == 0, $"{tag}/{service} 补齐菜单时执行了命令");
            File.AppendAllText(Path.Combine(_options.Paths.LogDirectory, "menu-fill.txt"), $"{tag} {service} {string.Join(' ', stages)}\n");

            async Task CaptureAsync(string name, params ItemCommand[] expected)
            {
                CheckRows(expected);
                var before = menu.Items.ToArray();
                await SaveProbeScreenAsync(name, OpenMenuPopup());
                Require(menu.Items.SequenceEqual(before), $"{tag}/{service} 补权实拍期间菜单行被替换");
                CheckRows(expected);
            }

            void CheckRows(params ItemCommand[] expected)
            {
                RequireStreamlinedItemMenu(menu.Items, card.Item);
                var visible = Descendants(presenter).OfType<MenuFlyoutItemBase>().Where(PanelVisible).ToArray();
                Require(menu.IsOpen && Descendants(OpenMenuPopup().Child).Contains(presenter) && PanelVisible(presenter)
                    && presenter.Style == PanelToken<Style>("EgPanelMenuPresenterStyle") && visible.Length > 0 && visible.All(menu.Items.Contains),
                    $"{tag}/{service} 补齐时关闭或替换了原菜单");
                var rows = menu.Items.Where(row => row.Tag is ItemCommand command && (plex is not null ? plexRows.Contains(command)
                    : ItemMenu.IsMoviePilot(command) || command is ItemCommand.AniBtVersions or ItemCommand.AniBtScrape)).ToArray();
                Require(rows.Select(row => row.Tag).OfType<ItemCommand>().SequenceEqual(expected)
                    && rows.All(row => visible.Contains(row) && row.IsEnabled && row.Style == PanelToken<Style>(
                        row is MenuFlyoutSubItem ? "EgPanelSubMenuItemStyle" : "EgPanelMenuItemStyle")),
                    $"{tag}/{service} 补齐后菜单行的能力、顺序、归属或样式不符，应为 {string.Join(',', expected)}");
                RequirePosterMenu(tag.StartsWith("hc-", StringComparison.Ordinal), inFrame: true);
                var stage = expected.Length == 0 ? "empty" : string.Join(',', expected);
                if (stages.LastOrDefault() != stage) stages.Add(stage);
            }

            void CheckChildren(ItemCommand parent, params ItemCommand[] expected)
            {
                var group = menu.Items.OfType<MenuFlyoutSubItem>().Single(row => row.Tag is ItemCommand command && command == parent);
                Require(group.Items.Count == expected.Length && group.Items.Select(row => row.Tag).OfType<ItemCommand>().SequenceEqual(expected)
                    && group.Items.All(row => row is MenuFlyoutItem && row.IsEnabled && row.Style == PanelToken<Style>("EgPanelMenuItemStyle")),
                    $"{tag}/{parent} 补齐后子项或样式不符");
            }
        }
        finally
        {
            menu.Hide();
            shell.PlexMenu = previous;
            await UntilAsync(() => OpenMenuPopups().Length == 0);
        }
    }

    private async Task CheckPosterBatchMenuAsync(string tag)
    {
        using var fixture = CreateFixture();
        var server = new LibraryBatchServer(MediaServerKind.Emby, await FixtureImageAsync());
        fixture.Transport.Reply = server.ReplyAsync;
        await fixture.SelectAsync("poster-batch.invalid", kind: MediaServerKind.Emby);
        var source = fixture.Session.Capture();
        var capabilities = new Momoka.Services.ServerCapabilities(fixture.Session);
        await capabilities.ProbeAsync();
        fixture.Actions.MenuPermissions = scope => capabilities.PermissionsFor(scope.Key);
        var frame = AddProbeFrame();
        LibraryPage? page = null;
        try
        {
            page = NavigateLibrary(frame, fixture.LibraryRoot("匿名多选", "1", "movies", source));
            await UntilAsync(() => page.IsReady && !page.ViewModel.Busy && page.ViewModel.Cards.Count == 3);
            await LayoutAtClientSizeAsync(page, 1100, 900);
            var card = Descendants(page).OfType<PosterCard>().First(row => row.Card?.Item.Id == "101");
            card.EnsureActionLayer();
            MetadataInvoke(Get<Button>(card, "MoreButton"));
            MenuFlyoutItem? SelectRow() => OpenMenuPopups().SelectMany(p => Descendants(p.Child)).OfType<MenuFlyoutItem>()
                .SingleOrDefault(item => AutomationProperties.GetAutomationId(item) == "LibrarySelectItem" && PanelVisible(item));
            await UntilAsync(() => SelectRow() is not null);
            ((IInvokeProvider)FrameworkElementAutomationPeer.CreatePeerForElement(SelectRow()).GetPattern(PatternInterface.Invoke)).Invoke();
            var wall = Get<ItemsView>(page, "CardWall");
            var all = Get<AppBarButton>(page, "LibrarySelectLoaded");
            await UntilAsync(() => wall.SelectedItems.Count == 1 && PanelVisible(all) && OpenMenuPopups().Length == 0);
            new AppBarButtonAutomationPeer(all).Invoke();
            var actions = Get<AppBarButton>(page, "LibraryBatchActions");
            await UntilAsync(() => wall.SelectedItems.Count == 3 && actions.IsEnabled && PanelVisible(actions));
            new AppBarButtonAutomationPeer(actions).Invoke();
            await CapturePosterSubmenuAsync(tag, actions, Get<MenuFlyout>(page, "LibraryBatchMenu"), "batch-play", "LibraryBatchPlayback", "播放",
                [("LibraryBatchPlay", "立即播放"), ("LibraryBatchPlayFromBeginning", "从头播放")]);
            Require(wall.SelectedItems.Count == 3 && fixture.Actions.Plays == 0 && server.Writes.Count == 0 && server.ExtendedWrites.Count == 0,
                $"{tag} 展开批量播放改变了选择或意外执行命令");
        }
        finally
        {
            server.SecondWriteRelease.TrySetResult();
            server.MetadataRelease.TrySetResult();
            foreach (var popup in OpenMenuPopups()) popup.IsOpen = false;
            ClearAndRemoveProbeFrame(frame, page);
        }
    }

    private async Task CapturePosterSubmenuAsync(string tag, FrameworkElement owner, MenuFlyout menu, string name,
        string parentId, string title, (string Id, string Text)[] expected)
    {
        try
        {
            await UntilAsync(() => menu.IsOpen && menu.Items.OfType<MenuFlyoutSubItem>()
                .Any(row => AutomationProperties.GetAutomationId(row) == parentId && PanelVisible(row)));
            var submenu = menu.Items.OfType<MenuFlyoutSubItem>().Single(row => AutomationProperties.GetAutomationId(row) == parentId);
            submenu.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
            await LayoutAsync(owner);
            ((IExpandCollapseProvider)FrameworkElementAutomationPeer.CreatePeerForElement(submenu)
                .GetPattern(PatternInterface.ExpandCollapse)).Expand();
            await UntilAsync(() => OpenMenuPopups().Length == 2 && submenu.Items.All(item => PanelVisible(item)));
            await LayoutAsync(owner);
            var opened = Presenters();
            CheckLayers();
            await SaveProbeScreenAsync($"menu-{name}-{tag}.png", OpenMenuPopups());
            CheckLayers();
            File.AppendAllText(Path.Combine(_options.Paths.LogDirectory, "menu-layers.txt"),
                $"menu-{name}-{tag} {parentId} {opened.Length} {string.Join(',', expected.Select(row => row.Id))}\n");

            MenuFlyoutPresenter[] Presenters() => OpenMenuPopups().SelectMany(p => Descendants(p.Child))
                .OfType<MenuFlyoutPresenter>().Where(PanelVisible).ToArray();

            void CheckLayers()
            {
                var current = Presenters();
                Require(menu.IsOpen && current.Length == 2 && opened.Length == 2 && opened.All(current.Contains)
                    && current.All(p => p.Style == PanelToken<Style>("EgPanelMenuPresenterStyle"))
                    && menu.Items.Contains(submenu) && PanelVisible(submenu) && submenu.Text == title
                    && submenu.Style == PanelToken<Style>("EgPanelSubMenuItemStyle"), $"{tag}/{name} 两级菜单关闭、被替换或样式不符");
                var parent = current.Single(p => Descendants(p).Contains(submenu));
                var children = Descendants(current.Single(p => p != parent)).OfType<MenuFlyoutItemBase>().Where(PanelVisible).ToArray();
                Require(children.Length == expected.Length && submenu.Items.All(item => children.Contains(item)
                        && item.Style == PanelToken<Style>("EgPanelMenuItemStyle"))
                    && children.OfType<MenuFlyoutItem>().Select(item => (AutomationProperties.GetAutomationId(item), item.Text)).SequenceEqual(expected),
                    $"{tag}/{name} 子菜单的归属、顺序、文字或样式不符");
                RequirePosterMenu(tag.StartsWith("hc-", StringComparison.Ordinal), inFrame: true);
            }
        }
        finally
        {
            menu.Hide();
            await UntilAsync(() => OpenMenuPopups().Length == 0);
        }
    }

    private void RequirePosterMenu(bool highContrast = false, bool inFrame = false, bool expectDetail = false)
    {
        var menus = OpenMenuPopups().SelectMany(p => Descendants(p.Child)).OfType<MenuFlyoutPresenter>().Where(PanelVisible).ToArray();
        Require(menus.Length > 0, "海报菜单没有实际打开");
        foreach (var menu in menus)
        {
            // 原生菜单可以伸出 XAML 岛，主题实拍仅覆盖客户区。
            if (inFrame)
            {
                var bounds = menu.TransformToVisual(_root).TransformBounds(new(0, 0, menu.ActualWidth, menu.ActualHeight));
                ProbeCaptureGuard.RequireMenuBounds(bounds.X, bounds.Y, bounds.Width, bounds.Height, _root.ActualWidth, _root.ActualHeight);
            }
            var detail = menu.Style == PanelToken<Style>("EgDetailMenuPresenterStyle");
            Require(!expectDetail || detail, "详情或订阅菜单退回普通表面");
            if (!detail)
            {
                var frame = Descendants(menu).OfType<Border>().First();
                Require(menu.CornerRadius == PanelToken<CornerRadius>("EgSmallSurfaceCornerRadius")
                    && menu.Padding == PanelToken<Thickness>("EgMenuPadding") && menu.BorderThickness == PanelToken<Thickness>("EgCardBorderThickness")
                    && frame.CornerRadius == menu.CornerRadius && frame.BorderThickness == menu.BorderThickness,
                    $"菜单模板圆角、边线或内距不一致（{frame.CornerRadius}/{frame.BorderThickness}/{menu.Padding}）");
                Require(BrushColor(frame.Background) == BrushColor(PanelToken<Brush>("EgSurfaceBrush"))
                    && BrushColor(frame.BorderBrush) == BrushColor(PanelToken<Brush>("EgBorderBrush"))
                    && (!highContrast || frame.Background is SolidColorBrush { Color.A: 255 }), "菜单模板没有应用当前表面与边线");
            }
            else RequireDetailMenuMaterial(menu);
            var rows = Descendants(menu).OfType<MenuFlyoutItemBase>().Where(c => c is not MenuFlyoutSeparator && PanelVisible(c)).ToArray();
            Require(rows.Length > 0, "菜单行没有实现");
            foreach (var item in rows)
            {
                var row = PanelPart<Grid>(item, "LayoutRoot");
                var state = VisualStateManager.GetVisualStateGroups(row).Single(group => group.Name == "PaddingSizeStates").CurrentState;
                var expectedPadding = PanelToken<Thickness>("EgPanelMenuRowPadding");
                Require(item.Padding == expectedPadding, $"{item.GetType().Name}/{item.Tag} 未采用共享菜单行内距 {item.Padding}");
                // 笔、鼠标、键盘会切到 SDK 的窄档。此处是静态资源，不能拿默认档或同名主题键代替帧值。
                if (state?.Name == "NarrowPadding")
                {
                    var frame = state.Storyboard.Children.OfType<ObjectAnimationUsingKeyFrames>().Single().KeyFrames.Single();
                    expectedPadding = (Thickness)frame.Value;
                }
                else Require(state?.Name == "DefaultPadding", $"菜单行缺少内距状态 {state?.Name}");
                Require(row.Padding == expectedPadding,
                    $"{item.GetType().Name}/{state?.Name} 模板内距为 {row.Padding}，应为 {expectedPadding}");
                Require(item.ActualHeight >= PanelRowHeight && item.CornerRadius == PanelToken<CornerRadius>("EgListRowCornerRadius")
                    && row.CornerRadius == item.CornerRadius,
                    $"{item.GetType().Name}/{item.Tag} 未采用菜单行高度或模板圆角，实际 {item.ActualHeight} / {item.CornerRadius}");
            }
        }
    }
}
