using System.Text.Json.Nodes;
using Momoka.Configuration;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Shell.Views;
using Momoka.Theming;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private Task MetadataLayoutAsync() => ForMetadataLanguagesAsync(MetadataLayoutInLanguageAsync);

    private static async Task ForMetadataLanguagesAsync(Func<Task> scenario)
    {
        var saved = Localization.UiText.Language;
        try
        {
            foreach (var locale in new[] { UiLanguages.Chinese, UiLanguages.English })
            {
                // 每种语言重新创建真实 XAML 控件，避免只切换 UiText 而沿用另一语言的 x:Uid 标题。
                Localization.UiLanguage.Initialize(locale);
                await scenario();
            }
        }
        finally { Localization.UiLanguage.Initialize(saved); }
    }

    private static string MetadataPrefix => Localization.UiText.Language == UiLanguages.English ? "metadata-en" : "metadata";

    private async Task MetadataLayoutInLanguageAsync()
    {
        var restore = ThemeHost.Capture();
        try
        {
            await LayoutMetadataWidthsAsync(large: false);
            ThemeHost.Apply(new UiSettings
            {
                AppearanceMode = ThemeHost.Current.IsDark ? UiThemes.ModeDark : UiThemes.ModeLight,
                Appearance = new() { Shared = new UiAppearanceProfile { FontSize = 20 } }
            });
            await LayoutMetadataWidthsAsync(large: true);
        }
        finally { restore(); }
    }

    private async Task LayoutMetadataWidthsAsync(bool large)
    {
        var prefix = MetadataPrefix + (large ? "-large" : "");
        foreach (var (width, height) in new[] { (1100, 940), (760, 820), (540, 680) })
        {
            if (large && width != 540) continue;
            await LayoutAtClientSizeAsync(_root, width, height);
            var json = MetadataSample();
            var dialog = MetadataDialog(json);
            // 这个用例的表单曾在打开后半秒内被意外关掉（2026-12-04 两次实跑：一次图标被裁成 0×0，一次弹层已不在
            // 打开列表里）。谁关的只能从关闭那一刻的调用栈看出来，所以非本用例主动关闭的那一下连栈一起记进日志。
            Task<ContentDialogResult>? shown = null;
            var closing = false;
            dialog.Closing += (_, args) =>
            {
                if (closing) return;
                Log.Info("外壳探针", $"元数据布局弹窗被意外关闭：result={args.Result} 已完成={shown?.IsCompleted}\n{Environment.StackTrace}");
            };
            shown = dialog.ShowAsync().AsTask();
            try
            {
                await LayoutAsync(dialog);
                var scroll = Get<ScrollViewer>(dialog, "EditorScroll");
                Require(!dialog.Edit.ApplyTo((JsonObject)json.DeepClone()), "打开完整表单不应改变任何字段");
                Require(Get<TextBlock>(dialog, "ItemPathText").Text.Contains("E04", StringComparison.Ordinal), "文件路径未展示");
                Get<Expander>(dialog, "AdditionalFields").IsExpanded = true;
                await LayoutAsync(dialog);
                MetadataIconButtonsFit(dialog);
                Get<Expander>(dialog, "AdditionalFields").IsExpanded = false;
                // A negative control on the real template proves the check catches text-button padding.
                var lockButton = Get<ToggleButton>(dialog, "NameLock");
                lockButton.Padding = new Thickness(11, 5, 11, 6);
                await LayoutAsync(dialog);
                var rejected = false;
                try { MetadataIconButtonsFit(dialog); }
                catch (InvalidOperationException) { rejected = true; }
                finally { lockButton.Padding = new Thickness(0); }
                Require(rejected, "锁图标内边距负对照未被识别");
                await LayoutAsync(dialog);
                MetadataIconButtonsFit(dialog);
                Require(Get<TextBox>(dialog, "NameBox").Text == "正因为我全裸两次，才领悟到一个道理……",
                    "标题未从服务器整份元数据读入");
                Require(Get<ToggleButton>(dialog, "NameLock").IsChecked == true
                    && Get<ToggleSwitch>(dialog, "LockItemSwitch").IsOn, "字段锁与整项锁未还原");
                Require(Get<FrameworkElement>(dialog, "IndexRow").Visibility == Visibility.Visible
                    && Get<TextBox>(dialog, "ParentIndexBox").Visibility == Visibility.Visible, "单集必须显示季和集编号");
                var indices = Get<FrameworkElement>(dialog, "IndexRow");
                var seasonNumber = Get<TextBox>(dialog, "ParentIndexBox");
                var episodeNumber = Get<TextBox>(dialog, "IndexBox");
                var english = Localization.UiText.Language == UiLanguages.English;
                var episodeHeader = english ? "Episode number" : "集编号";
                Require(Equals(seasonNumber.Header, english ? "Season number" : "季编号")
                    && Equals(episodeNumber.Header, episodeHeader)
                    && Equals(dialog.Title, (english ? "Edit metadata" : "编辑元数据") + " — 离线示例 · S01E04")
                    && AutomationProperties.GetName(lockButton) == (english ? "Lock Title to prevent automatic updates" : "锁定标题，阻止自动刷新覆盖")
                    && Get<TextBlock>(Get<MetadataListEditor>(dialog, "GenresEditor"), "HeaderText").Text == (english ? "Genres" : "类型"),
                    "元数据标题、分组、编号或锁的辅助名称与界面语言不一致");
                RequireIndexFields(indices, seasonNumber, episodeNumber, sideBySide: width != 540);
                foreach (var field in new[] { "NameBox", "SortNameBox", "DateCreatedBox", "OverviewBox", "ProductionYearBox" })
                {
                    var box = Get<TextBox>(dialog, field);
                    Require(box.ActualWidth >= 160, $"{width} 窗口的 {field} 太窄");
                    var bounds = box.TransformToVisual(scroll).TransformBounds(new(0, 0, box.ActualWidth, box.ActualHeight));
                    Require(bounds.X >= -1 && bounds.Right <= scroll.ActualWidth + 1, $"{width} 的 {field} 越出内容区");
                }
                var primary = MetadataButton(dialog, "PrimaryButton");
                var primaryBox = primary.TransformToVisual(_root).TransformBounds(new(0, 0, primary.ActualWidth, primary.ActualHeight));
                Require(primaryBox.Bottom <= _root.ActualHeight && primaryBox.Right <= _root.ActualWidth,
                    "保存按钮被窄窗或长表单裁掉");
                await CheckMetadataLabelsAsync(dialog, scroll, $"{prefix}-episode-{width}", large);
                await SaveProbeScreenAsync($"{prefix}-episode-{width}-top-screen.png", PopupContaining(dialog));
                await MetadataBringAsync(dialog, Get<TextBox>(dialog, "OverviewBox"));
                await SaveProbeScreenAsync($"{prefix}-episode-{width}-ratings-screen.png", PopupContaining(dialog));
                await MetadataBringAsync(dialog, Get<StackPanel>(dialog, "ExternalIdsSection"));
                await SaveProbeScreenAsync($"{prefix}-episode-{width}-people-screen.png", PopupContaining(dialog));
                if (width == 1100) await CheckMetadataLinkWidthAsync(dialog);
                await ScrollProbeAsync(scroll, scroll.ScrollableHeight);
                await SaveProbeScreenAsync($"{prefix}-episode-{width}-settings-screen.png", PopupContaining(dialog));
                var finalBox = Bounds(primary, _root);
                Require(scroll.ScrollableHeight > 800 && scroll.VerticalOffset > 500
                    && Math.Abs(scroll.VerticalOffset - scroll.ScrollableHeight) <= 1
                    && Math.Abs(primaryBox.Y - finalBox.Y) <= 1 && Math.Abs(primaryBox.X - finalBox.X) <= 1,
                    "长表单没有实际滚动到底部，或保存按钮随正文移动");
                Require(Get<ComboBox>(dialog, "LanguageBox").SelectedItem is ComboBoxItem { Tag: "zh" }
                    && Get<ComboBox>(dialog, "CountryBox").SelectedItem is ComboBoxItem { Tag: "CN" }, "语言和国家没有选中原值");
                var people = Get<MetadataListEditor>(dialog, "PeopleEditor");
                Require(people.Rows.Count == 9 && people.IsLocked, "人物或人物锁定未还原");
                // 真实控件反复跨过两格各 240 加列间距的边界。量实际边界，不读 Grid.Column 或生产判断。
                if (width == 1100)
                {
                    var originalMax = indices.MaxWidth;
                    try
                    {
                        foreach (var (limit, paired) in new[] { (491, false), (492, true), (493, true), (491, false) })
                        {
                            indices.MaxWidth = limit;
                            await LayoutAsync(indices);
                            Require(Math.Abs(indices.ActualWidth - limit) <= 1, "季集边界未送达实际输入行");
                            RequireIndexFields(indices, seasonNumber, episodeNumber, paired);
                        }
                    }
                    finally { indices.MaxWidth = originalMax; }
                    await LayoutAsync(indices);
                    RequireIndexFields(indices, seasonNumber, episodeNumber, sideBySide: true);
                }
                dialog.SetItemType(EmbyItemType.Season);
                await LayoutAsync(dialog);
                Require(Math.Abs(episodeNumber.ActualWidth - indices.ActualWidth) <= 1
                    && Math.Abs(episodeNumber.ActualHeight - indices.ActualHeight) <= 1, "单季编号残留空列或行距");
                Require(Get<TextBox>(dialog, "ParentIndexBox").Visibility == Visibility.Collapsed
                    && Equals(episodeNumber.Header, seasonNumber.Header)
                    && Get<ComboBox>(dialog, "VideoFormatBox").Visibility == Visibility.Collapsed, "季页显示了无效字段");
                dialog.SetItemType(EmbyItemType.Movie);
                Require(Get<FrameworkElement>(dialog, "IndexRow").Visibility == Visibility.Collapsed
                    && Get<ComboBox>(dialog, "VideoFormatBox").Visibility == Visibility.Visible, "电影字段显隐错误");
                dialog.SetItemType(EmbyItemType.Episode);
                Require(Get<TextBox>(dialog, "ParentIndexBox").Visibility == Visibility.Visible
                    && Equals(episodeNumber.Header, episodeHeader) && dialog.Edit.Basic.ParentIndexNumber == "1", "恢复单集时偏好或编号丢失");
                await LayoutAsync(dialog);
                RequireIndexFields(indices, seasonNumber, episodeNumber, sideBySide: width != 540);
            }
            finally { closing = true; dialog.Hide(); await shown; }
        }
    }

    private async Task CheckMetadataLabelsAsync(EmbyMetadataDialog dialog, ScrollViewer scroll, string prefix, bool large)
    {
        var measurements = new List<object>();
        var scale = scroll.XamlRoot.RasterizationScale;
        var tolerance = 1 / scale + 0.01;
        var english = Localization.UiText.Language == UiLanguages.English;
        foreach (var (key, expected, accessory) in new[]
        {
            ("NameBox", english ? "Title" : "标题", "NameLock"),
            ("SortNameBox", english ? "Sort title" : "排序标题", "SortNameLock"),
            ("DateCreatedBox", english ? "Date added" : "加入日期", "PickCreatedDateButton"),
            ("ParentIndexBox", english ? "Season number" : "季编号", ""),
            ("IndexBox", english ? "Episode number" : "集编号", ""),
            ("CommunityRatingBox", english ? "Community rating" : "社区评分", "CommunityRatingLock"),
            ("OverviewBox", english ? "Overview" : "概要", "OverviewLock")
        })
        {
            var field = Get<TextBox>(dialog, key);
            var presenter = PanelPart<ContentPresenter>(field, "HeaderContentPresenter");
            var label = Descendants(presenter).OfType<TextBlock>().Single(block => block.Text == expected);
            var header = Bounds(label, field);
            var frame = Bounds(PanelPart<Border>(field, "BorderElement"), scroll);
            var right = accessory.Length == 0 ? default : Bounds(Get<FrameworkElement>(dialog, accessory), scroll);
            bool Near(double a, double b) => Math.Abs(a - b) <= tolerance;
            var gap = right.Left - frame.Right;
            var offset = right.Bottom - frame.Bottom;
            var aligned = accessory.Length == 0 || (Near(gap, 8) && Near(offset, 0) && Near(right.Width, 36) && Near(right.Height, 32));
            var fits = !label.IsTextTrimmed && (!large || label.FontSize > 12) && header.Width > 0 && header.Height > 0
                && header.Left >= -tolerance && header.Top >= -tolerance
                && header.Right <= field.ActualWidth + tolerance && header.Bottom <= field.ActualHeight + tolerance
                && frame.Left >= -tolerance && frame.Right <= scroll.ActualWidth + tolerance;
            measurements.Add(new
            {
                key,
                expected,
                label.IsTextTrimmed,
                label.FontSize,
                fits,
                accessory,
                aligned,
                gap = accessory.Length == 0 ? (double?)null : gap,
                offset = accessory.Length == 0 ? (double?)null : offset,
                frame.X,
                frame.Y,
                frame.Width,
                frame.Height
            });
            Require(aligned && fits, $"{prefix} {key} 字段名被裁切或行末按钮错位，标签 {header}，输入框 {frame}，按钮 {right}");
        }
        await WritePerformanceEvidenceAsync(prefix + "-labels.json", new
        {
            language = Localization.UiText.Language,
            large,
            scale,
            scroll.VerticalOffset,
            scroll.ActualWidth,
            measurements
        });
    }

    private static void RequireIndexFields(FrameworkElement row, TextBox season, TextBox episode, bool sideBySide)
    {
        var first = season.TransformToVisual(row).TransformBounds(new(0, 0, season.ActualWidth, season.ActualHeight));
        var second = episode.TransformToVisual(row).TransformBounds(new(0, 0, episode.ActualWidth, episode.ActualHeight));
        var gap = PanelToken<double>("EgSpaceM");
        var tolerance = 1 / row.XamlRoot.RasterizationScale + 0.01;
        bool Near(double a, double b) => Math.Abs(a - b) <= tolerance;
        Require(first.Width > 0 && second.Height > 0 && Near(first.Left, 0) && Near(second.Right, row.ActualWidth)
            && Near(first.Width, second.Width) && Near(second.Bottom, row.ActualHeight)
            && (sideBySide ? Near(first.Bottom, second.Bottom) && Near(second.Left - first.Right, gap)
                : Near(second.Left, 0) && Near(second.Top - first.Bottom, gap)),
            $"季集编号应{(sideBySide ? "等分同排" : "整行上下排")}，实际 {row.ActualWidth}，季 {first}，集 {second}");
    }

    private async Task CheckMetadataLinkWidthAsync(EmbyMetadataDialog dialog)
    {
        var rows = Get<StackPanel>(dialog, "ExternalIdRows");
        var box = Descendants(rows).OfType<TextBox>().Single(b => AutomationProperties.GetAutomationId(b) == "ProviderId_Imdb");
        var link = Descendants(rows).OfType<HyperlinkButton>().Single(b => AutomationProperties.GetAutomationId(b) == "ProviderLink_Imdb");
        var row = (Grid)box.Parent;
        var label = Localization.UiText.Language == UiLanguages.English ? "IMDb ID" : "IMDb 标识符";
        Require(Equals(box.Header, label) && AutomationProperties.GetName(box) == label, "标识符标签与辅助名称不一致");
        var original = box.Text;
        var width = box.ActualWidth;
        var gap = PanelToken<double>("EgSpaceS");
        var tolerance = 1 / box.XamlRoot.RasterizationScale + 0.01;
        Require(link.NavigateUri is not null && link.Visibility == Visibility.Visible && link.ActualWidth > 0
            && Math.Abs(row.ActualWidth - width - gap - link.ActualWidth) <= tolerance, "标识符链接与输入框间距错误");
        // WinUI 在本机不公开 TextBox 的 WinRT IValueProvider。经真实编辑选区触发链接重算。
        Require(box.IsEnabled && !box.IsReadOnly && original.Length > 0 && box.Focus(FocusState.Keyboard),
            "标识符输入框无法编辑");
        await UntilAsync(() => ReferenceEquals(FocusManager.GetFocusedElement(box.XamlRoot), box));
        box.SelectAll();
        Require(box.SelectedText == original, "未选中原标识符");
        box.SelectedText = "";
        await UntilAsync(() => box.Text.Length == 0 && dialog.Edit.ProviderIds["Imdb"].Length == 0
            && link.NavigateUri is null && link.Visibility == Visibility.Collapsed);
        await LayoutAsync(box);
        Require(Math.Abs(box.ActualWidth - row.ActualWidth) <= tolerance, "外链消失后仍占用输入框右侧间距");
        await SaveProbeScreenAsync($"{MetadataPrefix}-link-cleared-screen.png", PopupContaining(dialog));
        Require(ReferenceEquals(FocusManager.GetFocusedElement(box.XamlRoot), box), "清空后标识符输入框丢失焦点");
        box.SelectedText = original;
        await UntilAsync(() => box.Text == original && link.NavigateUri is not null && link.Visibility == Visibility.Visible);
        await LayoutAsync(box);
        Require(Math.Abs(box.ActualWidth - width) <= tolerance && dialog.Edit.ProviderIds["Imdb"] == original,
            "恢复标识符后未还原链接、列宽或原值");
    }

    private async Task MetadataListsAsync()
    {
        ResizeProbeClient(900, 900);
        var dialog = MetadataDialog(MetadataSample());
        var shown = dialog.ShowAsync().AsTask();
        using var preference = new ProbeMotionScope();
        try
        {
            HomeMotion.ApplyPreference(true);
            await LayoutAsync(dialog);
            await CheckLockAsync(Get<ToggleButton>(dialog, "NameLock"), "Name", true);
            var people = Get<MetadataListEditor>(dialog, "PeopleEditor");
            var rows = people.Rows;
            await MetadataBringAsync(dialog, people);
            MetadataInvoke(Get<Button>(people, "AddButton"));
            await LayoutAsync(Get<TextBox>(people, "EntryNameBox"));
            Require(!Get<Button>(people, "ApplyEntryButton").IsEnabled, "空人物不能提交");
            Get<TextBox>(people, "EntryNameBox").Text = "离线新演员";
            Get<TextBox>(people, "EntryRoleBox").Text = "新角色 (voice)";
            await UntilAsync(() => Get<Button>(people, "ApplyEntryButton").IsEnabled);
            MetadataInvoke(Get<Button>(people, "ApplyEntryButton"));
            await UntilAsync(() => rows.Count == 10);
            Require(ReferenceEquals(rows, people.Rows) && rows[^1].Person?.Role == "新角色 (voice)", "添加人物替换了集合或丢失角色");
            var added = rows[^1];
            var list = Get<ListView>(people, "Entries");
            Require(list.CanDragItems && list.CanReorderItems && list.AllowDrop, "人物列表没有原生重排入口");
            list.SelectedItem = rows[0];
            await LayoutAsync(list);
            MetadataInvoke(Get<Button>(people, "MoveDownButton"));
            await UntilAsync(() => rows[1].Name == "山下大辉");
            var edited = rows[1];
            var editButton = Descendants(list).OfType<Button>().Single(button => button.Name == "EditEntry" && ReferenceEquals(button.Tag, edited));
            Require(AutomationProperties.GetName(editButton).Length > 0, "模板编辑按钮没有可访问名称");
            MetadataInvoke(editButton);
            await LayoutAsync(Get<TextBox>(people, "EntryNameBox"));
            Get<TextBox>(people, "EntryRoleBox").Text = "这段取消后不应写回";
            MetadataInvoke(Get<Button>(people, "CancelEntryButton"));
            await SettleAsync();
            Require(ReferenceEquals(rows[1], edited) && rows[1].Person?.Role == "Rein Garland (voice)", "取消人物编辑改了草稿");
            list.SelectedItem = added;
            await LayoutAsync(list);
            var remove = Descendants(list).OfType<Button>().Single(button => button.Name == "RemoveEntry" && ReferenceEquals(button.Tag, added));
            MetadataInvoke(remove);
            await UntilAsync(() => rows.Count == 9);
            var applied = MetadataSample();
            Require(dialog.Edit.ApplyTo(applied), "重排后没有要保存的改动");
            Require(applied["People"]![1]!["Id"]!.GetValue<string>() == "person-0"
                && applied["People"]![1]!["Future"]!.GetValue<string>() == "preserved", "人物重排丢了身份或未知字段");
            var genres = Get<MetadataListEditor>(dialog, "GenresEditor");
            await MetadataBringAsync(dialog, genres);
            MetadataInvoke(Get<Button>(genres, "AddButton"));
            await LayoutAsync(Get<TextBox>(genres, "EntryNameBox"));
            Get<TextBox>(genres, "EntryNameBox").Text = "科幻,奇幻";
            await UntilAsync(() => Get<Button>(genres, "ApplyEntryButton").IsEnabled);
            MetadataInvoke(Get<Button>(genres, "ApplyEntryButton"));
            await UntilAsync(() => genres.Rows.Count == 1);
            Require(dialog.Edit.Genres.Single() == "科幻,奇幻", "列表输入被错误按逗号拆分");
            await CheckLockAsync(Get<ToggleButton>(genres, "LockToggle"), "Genres", false);
            Require(!dialog.Edit.LockedFields.Contains("Genres") && genres.Rows.Count == 1,
                "解锁不应该清空已有条目");
            await SaveProbeScreenAsync("metadata-list-edited-screen.png", PopupContaining(dialog));
            var empty = Get<TextBlock>(genres, "EmptyText");
            Require(empty.Visibility == Visibility.Collapsed, "已有类型时仍显示空态");
            MetadataInvoke(Descendants(genres).OfType<Button>().Single(b => b.Name == "RemoveEntry"));
            await UntilAsync(() => genres.Rows.Count == 0 && empty.Visibility == Visibility.Visible);
            if (HomeMotion.AnimationsEnabled)
                await SampleLibraryMotionAsync("最后一项移除", empty, () => empty.Opacity);
            await UntilAsync(() => VisibilityReveal.CurrentBoard(empty) is null);
            Require(empty.Opacity == 1 && dialog.Edit.Genres.Count == 0, "空态半透明或类型仍会提交");
            await SaveProbeScreenAsync("metadata-empty-screen.png", PopupContaining(dialog));
        }
        finally { preference.Restore(); dialog.Hide(); await shown; }

        async Task CheckLockAsync(ToggleButton button, string field, bool initial)
        {
            var icon = (FontIcon)button.Content;
            // 截图期间原生弹层可能重建自动化树。每次从当前在树的按钮取得切换模式。
            void ToggleLock()
            {
                Require(button.IsLoaded && button.IsEnabled && button.ActualWidth > 0 && button.ActualHeight > 0,
                    field + " 锁定按钮未显示");
                var peer = FrameworkElementAutomationPeer.CreatePeerForElement(button)?.GetPattern(PatternInterface.Toggle)
                    as IToggleProvider ?? throw new InvalidOperationException(field + " 锁定按钮缺少切换模式");
                peer.Toggle();
            }
            Require(button.Focus(FocusState.Keyboard), field + " 锁不可获得焦点");
            await LayoutAsync(button);
            CheckState(initial);
            Require(GlyphPulse.CurrentBoard(icon) is null, field + " 初始化触发了回弹");
            var animated = HomeMotion.AnimationsEnabled;
            using var samples = new ConfirmedPulseSamples(icon) { HoldFirst = animated };
            ToggleLock();
            await UntilAsync(() => button.IsChecked != initial);
            CheckState(!initial);
            if (animated)
            {
                Require(samples.Count == 1, field + " 用户切换后没有图标回弹");
                var board = GlyphPulse.CurrentBoard(icon)!;
                var scale = (ScaleTransform)icon.RenderTransform;
                try
                {
                    await PoseAsync(0, "start");
                    await PoseAsync(GlyphPulse.HalfMilliseconds, "peak");
                    Require(Math.Abs(scale.ScaleX - GlyphPulse.Peak) < .002, field + " 未到达峰值");
                    await PoseAsync(GlyphPulse.HalfMilliseconds * 1.7, "fall");
                    var before = scale.ScaleX;
                    ToggleLock();
                    await UntilAsync(() => button.IsChecked == initial);
                    await WaitForDiagnosticsFrameAsync();
                    CheckState(initial);
                    var after = scale.ScaleX;
                    var elapsed = board.GetCurrentTime().TotalMilliseconds;
                    Record("reversed", elapsed);
                    Require(before > 1 && before < GlyphPulse.Peak && Math.Abs(before - after) < .003
                        && elapsed < GlyphPulse.HalfMilliseconds && samples.Count == 1 && GlyphPulse.CurrentBoard(icon) == board,
                        $"{field} 折返跳变 {before:F4} → {after:F4}，时钟 {elapsed:F1}ms，已用 {samples.Count} 条");
                }
                finally { if (GlyphPulse.CurrentBoard(icon) == board) board.Resume(); }
                await UntilAsync(() => GlyphPulse.CurrentBoard(icon) is null);
                Require(scale.ScaleX == 1 && scale.ScaleY == 1, field + " 回弹未落定");
                Record("rest", 2 * GlyphPulse.HalfMilliseconds);

                async Task PoseAsync(double time, string phase)
                {
                    board.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(time));
                    await WaitForDiagnosticsFrameAsync();
                    Record(phase, board.GetCurrentTime().TotalMilliseconds);
                    if (field == "Genres") await SaveProbeScreenAsync($"metadata-lock-{phase}-screen.png", PopupContaining(dialog));
                }

                void Record(string phase, double time) => File.AppendAllText(Path.Combine(_options.Paths.LogDirectory, "metadata-motion.txt"),
                    FormattableString.Invariant($"{field} {phase} t={time:F3} scale={scale.ScaleX:F5},{scale.ScaleY:F5} boards={samples.Count} locked={button.IsChecked}\n"));
            }
            else ToggleLock();
            await UntilAsync(() => button.IsChecked == initial);
            HomeMotion.ApplyPreference(false);
            try
            {
                foreach (var target in new[] { !initial, initial })
                {
                    ToggleLock();
                    await UntilAsync(() => button.IsChecked == target);
                    CheckState(target);
                    Require(GlyphPulse.CurrentBoard(icon) is null, field + " 关闭动画后仍回弹");
                }
            }
            finally { HomeMotion.ApplyPreference(true); }

            void CheckState(bool locked) => Require(button.IsChecked == locked && dialog.Edit.LockedFields.Contains(field) == locked
                && icon.Glyph == (locked ? "\uE72E" : "\uE785") && ReferenceEquals(FocusManager.GetFocusedElement(button.XamlRoot), button),
                field + " 锁状态、字形、表单值或焦点错误");
        }
    }

    private Task MetadataSaveAsync() => ForMetadataLanguagesAsync(MetadataSaveInLanguageAsync);

    private async Task MetadataSaveInLanguageAsync()
    {
        ResizeProbeClient(900, 900);
        var attempts = 0;
        var pending = Pending<bool>();
        var dialog = MetadataDialog(MetadataSample(), _ =>
        {
            attempts++;
            return attempts == 1 ? Task.FromException<bool>(new InvalidOperationException("离线模拟：服务器暂不可用")) : pending.Task;
        });
        var shown = dialog.ShowAsync().AsTask();
        try
        {
            await LayoutAsync(dialog);
            var title = Get<TextBox>(dialog, "NameBox");
            title.Text = "";
            await UntilAsync(() => !dialog.IsPrimaryButtonEnabled && Get<InfoBar>(dialog, "Problem").IsOpen);
            Require(!dialog.IsPrimaryButtonEnabled && Get<InfoBar>(dialog, "Problem").IsOpen
                && Get<InfoBar>(dialog, "Problem").Message == (Localization.UiText.Language == UiLanguages.English ? "Enter a name." : "名称不能为空"),
                "空标题仍可保存或没有本地化提示");
            await LayoutAsync(dialog);
            await SaveProbeScreenAsync($"{MetadataPrefix}-empty-title-screen.png", PopupContaining(dialog));
            title.Text = "离线修改后的标题";
            await UntilAsync(() => dialog.IsPrimaryButtonEnabled);
            MetadataInvoke(MetadataButton(dialog, "PrimaryButton"));
            await UntilAsync(() => attempts == 1 && !Get<bool>(dialog, "_saving"));
            Require(!shown.IsCompleted && title.Text == "离线修改后的标题" && Get<InfoBar>(dialog, "Problem").IsOpen
                && dialog.IsPrimaryButtonEnabled, "失败丢失了表单、输入、反馈或重试入口");
            await SaveProbeScreenAsync($"{MetadataPrefix}-save-failed-screen.png", PopupContaining(dialog));
            MetadataInvoke(MetadataButton(dialog, "PrimaryButton"));
            await UntilAsync(() => attempts == 2 && Get<bool>(dialog, "_saving"));
            Require(!dialog.IsPrimaryButtonEnabled && Get<ProgressBar>(dialog, "SavingProgress").Visibility == Visibility.Visible,
                "保存中仍可重复提交或没有进度");
            MetadataInvoke(MetadataButton(dialog, "CloseButton"));
            await SettleAsync();
            Require(!shown.IsCompleted, "保存仍进行时取消丢了写入结果");
            pending.TrySetResult(true);
            Require(await shown == ContentDialogResult.Primary && dialog.Changed, "重试成功未返回已确认结果");
        }
        finally { pending.TrySetResult(false); dialog.Hide(); await shown; }
        var cancelledWrites = 0;
        var cancelled = MetadataDialog(MetadataSample(), _ => { cancelledWrites++; return Task.FromResult(true); });
        var cancelledShown = cancelled.ShowAsync().AsTask();
        try
        {
            await LayoutAsync(cancelled);
            Get<TextBox>(cancelled, "NameBox").Text = "取消这个修改";
            MetadataInvoke(MetadataButton(cancelled, "CloseButton"));
            Require(await cancelledShown == ContentDialogResult.None && cancelledWrites == 0, "取消表单发起了保存");
        }
        finally { cancelled.Hide(); await cancelledShown; }
    }

    private EmbyMetadataDialog MetadataDialog(JsonObject sample, Func<EmbyMetadataEdit, Task<bool>>? save = null)
    {
        var dialog = new EmbyMetadataDialog("离线示例 · S01E04", EmbyMetadataEdit.Read(sample), MetadataChoices(),
            save ?? (_ => throw new InvalidOperationException("布局检查不允许提交")))
        { XamlRoot = _root.XamlRoot };
        dialog.SetItemType(EmbyItemType.Episode);
        return dialog;
    }

    private static EmbyMetadataEditorInfo MetadataChoices() => new()
    {
        ParentalRatingOptions = [new() { Name = "TV-14", Value = 14 }, new() { Name = "PG-13", Value = 13 }],
        Cultures = [new() { Name = "Chinese", DisplayName = "中文", TwoLetterISOLanguageName = "zh" },
                    new() { Name = "Japanese", DisplayName = "日语", TwoLetterISOLanguageName = "ja" }],
        Countries = [new() { Name = "China", DisplayName = "中国", TwoLetterISORegionName = "CN" },
                     new() { Name = "Japan", DisplayName = "日本", TwoLetterISORegionName = "JP" }],
        ExternalIdInfos = [new() { Name = "IMDb", Key = "Imdb", UrlFormatString = "https://example.test/title/{0}" },
                           new() { Name = "TheTVDB", Key = "Tvdb", UrlFormatString = "https://example.test/episode/{0}" }]
    };

    private static JsonObject MetadataSample()
    {
        var item = JsonNode.Parse("""
            {"Id":"metadata-fixture", "Type":"Episode", "Name":"正因为我全裸两次，才领悟到一个道理……",
             "Path":"/offline/Downloads/被放逐的作家/Season 01/S01E04 1080p.mkv", "Overview":"Rein's old guild learns he dispelled their enchantments, and Cornelius hires an assassin.",
             "DateCreated":"2026-10-28T09:33:45.1234567Z", "PremiereDate":"2026-10-28T00:00:00.1234567+09:00",
             "ProductionYear":2026, "IndexNumber":4, "ParentIndexNumber":1, "OfficialRating":"TV-14", "CustomRating":"TV-14",
             "ProviderIds":{"Imdb":"tt50122563","Tvdb":"12022342"}, "PreferredMetadataLanguage":"zh", "PreferredMetadataCountryCode":"CN",
             "LockedFields":["Name","Cast","FutureLock"], "LockData":true, "People":[]}
            """)!.AsObject();
        var names = new[] { "山下大辉", "琳恩", "青山吉能", "富田美忧", "潘惠美", "小原好美", "冈本信彦", "古川慎", "柴田理惠" };
        var roles = new[] { "Rein Garland (voice)", "Lily Flambert (voice)", "Margaret Ells (voice)", "Mirabelle (voice)", "Elsie Zra (voice)",
                            "Nina (voice)", "Half (voice)", "Cornelius (voice)", "Mother of Assassins (voice)" };
        for (var i = 0; i < names.Length; i++) item["People"]!.AsArray().Add(new JsonObject
        { ["Id"] = $"person-{i}", ["Name"] = names[i], ["Role"] = roles[i], ["Type"] = "Actor", ["Future"] = "preserved" });
        return item;
    }

    private static void MetadataIconButtonsFit(EmbyMetadataDialog dialog)
    {
        foreach (ButtonBase required in new ButtonBase[] { Get<ToggleButton>(dialog, "NameLock"), Get<Button>(dialog, "PickCreatedDateButton") })
            Require(required.ActualWidth == PanelToken<double>("EgSpace2XL") && required.ActualHeight == PanelRowHeight
                && IconOf(required) is not null, $"{required.Name} 未按行内图标尺寸显示");
        foreach (var control in Descendants(dialog).OfType<Control>().Where(control =>
            control is Button or ToggleButton && IconOf(control) is not null && control.Width == PanelToken<double>("EgSpace2XL")))
        {
            var icon = IconOf(control)!;
            var reference = new FontIcon { Glyph = icon.Glyph, FontFamily = icon.FontFamily, FontSize = icon.FontSize };
            reference.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            var size = reference.DesiredSize;
            var bounds = icon.TransformToVisual(control).TransformBounds(new(0, 0, icon.ActualWidth, icon.ActualHeight));
            Require(control.Padding == new Thickness(0) && control.HorizontalContentAlignment == HorizontalAlignment.Center
                && control.VerticalContentAlignment == VerticalAlignment.Center, "图标小格仍继承了文字按钮内边距");
            Require(icon.ActualWidth + 0.5 >= size.Width && icon.ActualHeight + 0.5 >= size.Height,
                $"{control.Name} 图标自然尺寸 {size.Width:0.0}×{size.Height:0.0} 被裁成 {icon.ActualWidth:0.0}×{icon.ActualHeight:0.0}（btn={control.ActualWidth:0.0}×{control.ActualHeight:0.0} vis={control.Visibility} loaded={icon.IsLoaded}）");
            Require(bounds.Left >= 0 && bounds.Top >= 0 && bounds.Right <= control.ActualWidth + 0.5
                && bounds.Bottom <= control.ActualHeight + 0.5,
                $"{control.Name} 图标越出按钮：{bounds}，按钮 {control.ActualWidth:0.0}×{control.ActualHeight:0.0}");
        }
    }

    private static FontIcon? IconOf(Control control) => control switch
    {
        Button button => button.Content as FontIcon,
        ToggleButton toggle => toggle.Content as FontIcon,
        _ => null
    };

    private static Button MetadataButton(ContentDialog dialog, string name) => Descendants(dialog).OfType<Button>().Single(button =>
        button.Name == name && Equals(button.Content, name == "PrimaryButton" ? dialog.PrimaryButtonText : dialog.CloseButtonText));
    private static void MetadataInvoke(Button button) =>
        ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();
    private static async Task MetadataBringAsync(EmbyMetadataDialog dialog, FrameworkElement element)
    {
        var scroll = Get<ScrollViewer>(dialog, "EditorScroll");
        var offset = element.TransformToVisual(scroll).TransformPoint(new(0, 0)).Y + scroll.VerticalOffset;
        await ScrollProbeAsync(scroll, offset);
        await LayoutAsync(element);
    }
}
