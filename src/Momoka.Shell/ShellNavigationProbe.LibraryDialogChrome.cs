using System.Text.Json.Nodes;
using Microsoft.UI.Composition;
using Momoka.Emby;
using Momoka.MoviePilot;
using Momoka.Shell.Media;
using Momoka.Shell.Views;
using Momoka.Theming;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task LibraryDialogChromeAsync()
    {
        var savedTheme = ThemeHost.Current.Id;
        try
        {
            ResizeProbeClient(1100, 900);
            var bytes = await FixtureImageAsync();
            var picture = (await PosterLoader.DecodeAsync(bytes, 320))!;
            var item = new EmbyItem { Id = "library-chrome", Name = "离线示例 · 媒体库窗口", Type = EmbyItemType.Movie };
            foreach (var theme in UiThemes.All)
            {
                ThemeHost.Apply(theme.Id);
                await LayoutAsync(_root);
                var cover = Cover(item, () => Task.FromResult<EmbyItem?>(item));
                var dialogs = new ContentDialog[]
                {
                    MetadataDialog(MetadataSample()),
                    new MetadataDialog(item, new ItemMetadataEdit { Name = item.Name }),
                    new RefreshMetadataDialog(),
                    new CollectionDialog(item, []),
                    cover,
                    new CoverPickerDialog(item, ItemArtwork.SingleKinds.First(), new RemoteImageResult(), cover),
                    new ArtworkViewer("离线示例 · 查看图片", picture),
                    new IdentifyDialog(item, "/offline/movie.mkv", () => Task.FromResult(new List<ExternalIdInfo>()),
                        _ => Task.FromResult(new List<RemoteSearchResult>()), null,
                        (_, _) => throw new InvalidOperationException("表面检查不允许识别写入")),
                    new SubtitleDialog(item, new MediaSource { Id = "offline", Container = "mkv" },
                        _ => Task.FromResult(new List<RemoteSubtitleInfo>()),
                        _ => throw new InvalidOperationException("表面检查不下载字幕"),
                        _ => throw new InvalidOperationException("表面检查不删除字幕")),
                    new MissingEpisodesDialog(item, [], (_, _) => Task.FromResult<byte[]?>(null)),
                    new FnNasMetadataDialog(new JsonObject { ["Name"] = item.Name }, _ => throw new InvalidOperationException("表面检查不保存元数据")),
                    new FnNasMatchDialog(item.Name, (_, _) => Task.FromResult<IReadOnlyList<Momoka.FnNas.FnNasScrapResult>>([])),
                    new FnNasVersionsDialog(item.Name, [])
                };
                foreach (var dialog in dialogs)
                {
                    dialog.XamlRoot = _root.XamlRoot;
                    dialog.RequestedTheme = ElementTheme.Dark;
                    var shown = dialog.ShowAsync().AsTask();
                    try
                    {
                        await LayoutAsync(dialog);
                        if (dialog is IdentifyDialog identify)
                        {
                            RequireSearchRadius(Get<TextBox>(dialog, "NameBox"));
                            await RequireIdentifyFooterAsync(identify);
                        }
                        if (dialog is FnNasMatchDialog)
                            RequireSearchRadius(Get<TextBox>(dialog, "KeywordBox"));
                        if (dialog is CoverDialog)
                            RequireDialogActionRadius(Get<Button>(dialog, "RefreshArtworkButton"));
                        if (dialog is EmbyMetadataDialog editor)
                        {
                            RequireDialogActionRadius(MetadataButton(dialog, "PrimaryButton"));
                            RequireDialogActionRadius(MetadataButton(dialog, "CloseButton"));
                            RequireDialogActionRadius(Get<ToggleButton>(dialog, "NameLock"));
                            RequireDialogActionRadius(Get<Button>(dialog, "PickCreatedDateButton"));
                            var datePicker = Get<CalendarDatePicker>(editor, "PremiereDatePicker");
                            datePicker.ApplyTemplate();
                            var dateBorder = Descendants(datePicker).OfType<Border>().Single(border => border.Name == "Background");
                            Require(datePicker.CornerRadius == (CornerRadius)Application.Current.Resources["EgSearchCornerRadius"]
                                && dateBorder.CornerRadius == datePicker.CornerRadius,
                                "日期字段没有使用输入框的圆角");
                        }
                        if (dialog is ArtworkViewer)
                            Require(ElementCompositionPreview.GetElementChildVisual(Get<Grid>(dialog, "ViewerRoot")) is not null,
                                "看大图的画框没有装上阴影");
                        Require(dialog.CornerRadius == (CornerRadius)Application.Current.Resources["EgCardCornerRadius"],
                            $"{theme.Id}/{dialog.GetType().Name} 未使用统一圆角");
                        Require(dialog.BorderThickness == (Thickness)Application.Current.Resources["EgCardBorderThickness"],
                            $"{dialog.GetType().Name} 未沿用统一的对话框描边宽度");
                        Require(BrushColor(dialog.Background) == ThemeHost.ToColor(theme.Colors.Surface),
                            $"{theme.Id}/{dialog.GetType().Name} 没有使用统一表面");
                        var surface = Descendants(dialog).OfType<Border>().First(border => border.Name == "BackgroundElement");
                        Require(surface.CornerRadius == dialog.CornerRadius && surface.BorderThickness == dialog.BorderThickness
                            && BrushColor(surface.Background) == BrushColor(dialog.Background),
                            $"{dialog.GetType().Name} 模板没有实际消费圆角、描边或背景");
                        var contentScroll = Descendants(dialog).OfType<ScrollViewer>().Single(view => view.Name == "ContentScrollViewer");
                        Require(contentScroll.Content is Grid top && BrushColor(top.Background) == BrushColor(dialog.Background),
                            $"{dialog.GetType().Name} 正文与底栏表面不一致");
                        await SaveProbeScreenAsync($"library-dialog-{dialog.GetType().Name}-{theme.Id}-screen.png", PopupContaining(dialog));
                    }
                    finally { dialog.Hide(); await shown; }
                }
                foreach (var (name, panel) in new (string, UserControl)[]
                {
                    ("FilterPanel", new FilterPanel()), ("LibrarySettingsPanel", new LibrarySettingsPanel())
                })
                {
                    var holder = new Grid();
                    panel.HorizontalAlignment = HorizontalAlignment.Center;
                    panel.VerticalAlignment = VerticalAlignment.Center;
                    holder.Children.Add(panel);
                    _root.Children.Add(holder);
                    try
                    {
                        await LayoutAsync(panel);
                        var border = (Border)panel.FindName("LibraryDialogSurface");
                        Require(BrushColor(border.Background) == ThemeHost.ToColor(theme.Colors.Surface)
                            && border.CornerRadius == (CornerRadius)Application.Current.Resources["EgCardCornerRadius"],
                            $"{theme.Id}/{name} 没有统一圆角或底色");
                        // 两块面板共用正文节奏：正文内边距与关闭键热区是同一套共享角色（EgPanelBodyPadding / EgPanelCloseButtonStyle）。
                        var body = (ScrollViewer)panel.FindName(name == "FilterPanel" ? "FilterScroll" : "SettingsScroll");
                        Require(body.Padding == (Thickness)Application.Current.Resources["EgPanelBodyPadding"],
                            $"{theme.Id}/{name} 正文内边距没有走共享角色 EgPanelBodyPadding（{body.Padding}）");
                        var closeButton = (Button)panel.FindName(name == "FilterPanel" ? "FilterCloseButton" : "SettingsCloseButton");
                        Require(closeButton.Width == 36 && closeButton.Height == 36 && closeButton.Padding == new Thickness(0),
                            $"{theme.Id}/{name} 关闭键热区没有走共享角色 EgPanelCloseButtonStyle");
                        if (panel is LibrarySettingsPanel settings)
                        {
                            await RequireSelectionCornersAsync(settings.ViewCombo);
                            await RequireSelectionCornersAsync(settings.SizeCombo);
                        }
                        await SaveProbeScreenAsync($"library-dialog-{name}-{theme.Id}-screen.png");
                    }
                    finally { _root.Children.Remove(holder); }
                }
                // This ordinary dynamic dialog is the same type MP subscription/resource editors use.
                var ordinary = new ContentDialog { XamlRoot = _root.XamlRoot, Title = "普通 / MP 动态弹窗", Content = "离线样式检查", CloseButtonText = "关闭" };
                var ordinaryShown = ordinary.ShowAsync().AsTask();
                try
                {
                    await LayoutAsync(ordinary);
                    Require(BrushColor(ordinary.Background) == ThemeHost.ToColor(theme.Colors.Surface),
                        "动态确认弹窗没有使用统一表面");
                }
                finally { ordinary.Hide(); await ordinaryShown; }
                var mp = new MoviePilotSeasonPicker { XamlRoot = _root.XamlRoot, CloseButtonText = "关闭" };
                var mpShown = mp.ShowAsync().AsTask();
                try
                {
                    await LayoutAsync(mp);
                    Require(BrushColor(mp.Background) == ThemeHost.ToColor(theme.Colors.Surface), "MP弹窗没有使用统一表面");
                    await SaveProbeScreenAsync($"library-dialog-mp-unified-{theme.Id}-screen.png", PopupContaining(mp));
                }
                finally { mp.Hide(); await mpShown; }
                var confirmationChecked = false;
                await ConfirmDialog.ForLibrary(_root, async dialog =>
                {
                    var shown = dialog.ShowAsync().AsTask();
                    try
                    {
                        await LayoutAsync(dialog);
                        Require(BrushColor(dialog.Background) == ThemeHost.ToColor(theme.Colors.Surface)
                            && dialog.CornerRadius == (CornerRadius)Application.Current.Resources["EgCardCornerRadius"],
                            "媒体库删除确认未使用统一弹窗样式");
                        await SaveProbeScreenAsync($"library-dialog-confirmation-{theme.Id}-screen.png", PopupContaining(dialog));
                        confirmationChecked = true;
                        return ContentDialogResult.None;
                    }
                    finally { dialog.Hide(); await shown; }
                })("删除确认（离线示例）", "本探针不删除真实媒体", "删除");
                Require(confirmationChecked, "库确认表面检查没有完成；不能把安全取消/吞异常当作检查通过");
                await RequireUnifiedMetadataAndTransferAsync(theme, item);
            }
            await CoverLoadingShimmerAsync();
        }
        finally { ThemeHost.Apply(savedTheme); }
    }

    private async Task RequireUnifiedMetadataAndTransferAsync(UiTheme theme, EmbyItem item)
    {
        using var fixture = await CreateFixture(new MoviePilotStorageProbeServer()).SelectDefaultAsync();
        var service = await ConnectMoviePilotAsync(fixture);
        var metadata = MetadataDialog(MetadataSample());
        var transfer = new MoviePilotReorganizeDialog(service,
            new(item.Name, MoviePilotTransferRequest.TypeMovie, "123", null, "", []));
        var seriesTransfer = new MoviePilotSeriesReorganizeDialog(service,
            new(item.Name, MoviePilotTransferRequest.TypeSeries, "123", null, "", []));
        Windows.UI.Color? bodyColor = null;
        Windows.UI.Color? footerColor = null;
        foreach (var dialog in new ContentDialog[] { metadata, transfer, seriesTransfer })
        {
            dialog.XamlRoot = _root.XamlRoot;
            var shown = dialog.ShowAsync().AsTask();
            try
            {
                await LayoutAsync(dialog);
                var contentScroll = Descendants(dialog).OfType<ScrollViewer>().Single(view => view.Name == "ContentScrollViewer");
                var body = (Grid)contentScroll.Content;
                var footer = Descendants(dialog).OfType<Grid>().Single(grid => grid.Name == "CommandSpace");
                var actualBody = BrushColor(body.Background);
                var actualFooter = BrushColor(footer.Background);
                Require(actualBody == ThemeHost.ToColor(theme.Colors.Surface)
                    && actualFooter == actualBody,
                    $"{theme.Id}/{dialog.GetType().Name} 正文与底栏表面不一致");
                if (bodyColor is { } expectedBody && footerColor is { } expectedFooter)
                    Require(actualBody == expectedBody && actualFooter == expectedFooter,
                        "MP整理与Emby元数据弹窗的正文或底栏不一致");
                bodyColor = actualBody;
                footerColor = actualFooter;

                var title = Descendants(dialog).OfType<ContentControl>().Single(control => control.Name == "Title");
                Require(title.Margin == (Thickness)Application.Current.Resources["ContentDialogTitleMargin"],
                    "弹窗标题没有采用统一间距");
                if (dialog == transfer)
                {
                    // 这张表打开后自己异步取整理选项，取完会重算匹配面板和「使用匹配路径」的显隐（两者都可能被收起）。
                    // 先等它落定，再把两者摆出来量几何 —— 这里量的是按钮的样式，匹配逻辑本身在 moviepilot 分区验。
                    await UntilAsync(() => Get<ContentControl>(transfer, "FormPanel").IsEnabled
                        && Get<ComboBox>(transfer, "TargetStorageBox").Items.Count > 0, attempts: 200);
                    var matchedPanel = Get<Border>(transfer, "MatchedPathPanel");
                    var useMatched = Get<Button>(transfer, "UseMatchedPathButton");
                    matchedPanel.Visibility = Visibility.Visible;
                    useMatched.Visibility = Visibility.Visible;
                    await LayoutAsync(transfer);
                    Require(matchedPanel.Visibility == Visibility.Visible && useMatched.Visibility == Visibility.Visible,
                        "单项整理弹窗的匹配面板被它自己的异步加载收起，按钮几何没法量");
                    RequireDialogActionRadius(useMatched);
                    Require(useMatched.ActualHeight >= 32 && useMatched.ActualWidth > 0,
                        "单项整理弹窗的「使用匹配路径」按钮未正常解析或无有效尺寸");
                }
                var actions = dialog switch
                {
                    _ when dialog == metadata => new[] { FooterButton(metadata, "PrimaryButton"), FooterButton(metadata, "CloseButton") },
                    _ when dialog == seriesTransfer => new[] { FooterButton(seriesTransfer, "PrimaryButton"), FooterButton(seriesTransfer, "CloseButton") },
                    _ => new[] { Get<Button>(transfer, "PreviewButton"), Get<Button>(transfer, "QueueButton"), Get<Button>(transfer, "ReorganizeButton") }
                };
                foreach (var action in actions)
                {
                    RequireDialogActionRadius(action);
                    Require(action.MinHeight == 32 && action.Padding == new Thickness(11, 5, 11, 6),
                        "MP整理与元数据底部按钮尺寸未统一");
                    Require(action.ActualHeight >= action.MinHeight && action.ActualWidth > 0,
                        "统一弹窗按钮没有可用的实际尺寸");
                }
                // 底栏只有主键和关闭键时两颗必须同高同线：框架会把默认键的样式换成内置 AccentButtonStyle，
                // 那条样式没有 MinHeight，不钉住就比另一颗矮 1 DIP 并整体下移（2026-12-05 实测）。
                if (actions.Length == 2)
                    Require(Math.Abs(actions[0].ActualHeight - actions[1].ActualHeight) < 0.5
                        && actions[0].ActualOffset.Y == actions[1].ActualOffset.Y,
                        $"弹窗底栏主键与关闭键不同高或不在同一行（Y: P={actions[0].ActualOffset.Y:0.###} C={actions[1].ActualOffset.Y:0.###}，"
                        + $"H: P={actions[0].ActualHeight:0.###} C={actions[1].ActualHeight:0.###}）");
                await SaveProbeScreenAsync($"dialog-unified-{dialog.GetType().Name}-{theme.Id}-screen.png", PopupContaining(dialog));
            }
            finally { dialog.Hide(); await shown; }
        }
    }

    /// <summary>
    /// 识别弹窗填条件那一段的底栏：只有「搜索」和「关闭」两颗（2026-12-05 用户令去掉「移除识别」，那件事在
    /// 详情「更多」菜单上），同一行、同高、紧凑圆角；标识符那几格照网页端摆 IMDb / TheMovieDb / TheTVDB 三家，
    /// 每家下面挂官网 —— 夹具答的是空列表，表单上仍要有这三格。
    /// </summary>
    private static async Task RequireIdentifyFooterAsync(IdentifyDialog dialog)
    {
        dialog.ApplyTemplate();
        var primary = FooterButton(dialog, "PrimaryButton");
        var secondary = FooterButton(dialog, "SecondaryButton");
        var close = FooterButton(dialog, "CloseButton");
        Require(primary.Visibility == Visibility.Visible && close.Visibility == Visibility.Visible,
            "识别弹窗的「搜索」或「关闭」没露面");
        Require(secondary.Visibility != Visibility.Visible,
            "识别弹窗底栏又出现了第二颗行动键（移除识别已经在「更多」菜单上）");
        Require(primary.ActualOffset.Y == close.ActualOffset.Y,
            $"识别弹窗的「搜索」没和「关闭」排在同一行（Y: P={primary.ActualOffset.Y:0.###} C={close.ActualOffset.Y:0.###}，H: P={primary.ActualHeight:0.###} C={close.ActualHeight:0.###}）");
        Require(primary.ActualOffset.X < close.ActualOffset.X, "识别弹窗的「搜索」没有排在「关闭」左边");
        Require(Math.Abs(primary.ActualHeight - close.ActualHeight) < 0.5, "识别弹窗的「搜索」和「关闭」不一样高");
        RequireDialogActionRadius(primary);
        RequireDialogActionRadius(close);

        var columns = Get<StackPanel>(dialog, "ProviderFields").Children.OfType<StackPanel>().ToArray();
        Require(columns.Length == 3, $"识别弹窗的标识符不是网页端那三家：{columns.Length} 格");
        var expected = new[]
        {
            ("IMDb 标识符", "https://www.imdb.com"),
            ("TheMovieDb 标识符", "https://www.themoviedb.org"),
            ("TheTVDB 标识符", "https://www.thetvdb.com")
        };
        for (var index = 0; index < expected.Length; index++)
        {
            var box = columns[index].Children.OfType<TextBox>().Single();
            var link = columns[index].Children.OfType<HyperlinkButton>().SingleOrDefault();
            Require(box.Header as string == expected[index].Item1 && link?.Content as string == expected[index].Item2,
                $"识别弹窗第 {index + 1} 格标识符不是「{expected[index].Item1}」加官网：{box.Header} / {link?.Content}");
        }
        await Task.CompletedTask;
    }

    /// <summary>
    /// 系统弹窗模板里那三颗，按模板名和这一刻的字一起取（它们不是这张表自己的字段；模板里同名的那几份
    /// 靠字分得开，见 MetadataButton）。
    /// </summary>
    private static Button FooterButton(ContentDialog dialog, string name)
    {
        var text = name switch
        {
            "PrimaryButton" => dialog.PrimaryButtonText,
            "SecondaryButton" => dialog.SecondaryButtonText,
            "CloseButton" => dialog.CloseButtonText,
            _ => throw new InvalidOperationException("未知的底栏键：" + name)
        };
        return Descendants(dialog).OfType<Button>()
            .Single(button => button.Name == name && Equals(button.Content?.ToString(), text));
    }

    private static void RequireDialogActionRadius(ButtonBase button)
    {
        button.ApplyTemplate();
        var presenter = Descendants(button).OfType<ContentPresenter>().Single(element => element.Name == "ContentPresenter");
        Require(button.CornerRadius == (CornerRadius)Application.Current.Resources["ControlCornerRadius"]
            && presenter.CornerRadius == button.CornerRadius, $"{button.Name} 的按钮模板没有使用紧凑圆角");
    }

    /// <summary>
    /// 候选封面还没回来时那一格该有流光。<see cref="CoverPickerDialog"/> 的预览是异步取的，
    /// 这里让取图那一趟一直不完成 —— 断言的是「等待中」这一档，不是取到或失败之后的样子。
    /// </summary>
    private async Task CoverLoadingShimmerAsync()
    {
        var item = new EmbyItem { Id = "cover-shimmer", Name = "离线示例 · 封面候选", Type = EmbyItemType.Movie };
        var found = new RemoteImageResult
        {
            Providers = ["离线源"],
            Images =
            [
                new RemoteImageInfo { ProviderName = "离线源", Url = "https://offline.invalid/one.jpg", Width = 1000, Height = 1500, Language = "zh" },
                new RemoteImageInfo { ProviderName = "离线源", Url = "https://offline.invalid/two.jpg", Width = 1000, Height = 1500, Language = "zh" }
            ]
        };
        var cover = Cover(item, () => Task.FromResult<EmbyItem?>(item), remote: async (_, token) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30), token);
            return (byte[]?)null;
        });
        var picker = new CoverPickerDialog(item, ItemArtwork.SingleKinds.First(), found, cover)
        {
            XamlRoot = _root.XamlRoot,
            RequestedTheme = ElementTheme.Dark
        };

        var shown = picker.ShowAsync().AsTask();
        try
        {
            await LayoutAsync(picker);
            var shimmers = Descendants(picker).OfType<Shimmer>()
                .Where(shimmer => shimmer.Visibility == Visibility.Visible).ToArray();
            Require(shimmers.Length > 0, "封面候选没有等待占位");
            foreach (var shimmer in shimmers)
            {
                var visual = ElementCompositionPreview.GetElementChildVisual(shimmer) as SpriteVisual;
                Require(visual is { Size.X: > 0, Size.Y: > 0 }, "封面候选的等待占位没有起流光");
                // 截图要能对上一条稳定的光带：动画停在中点，扫到哪儿就交给运行期，探针只证明这一层在。
                visual!.StopAnimation("Offset.X");
                visual.Offset = new System.Numerics.Vector3(0, 0, 0);
            }
            await SaveProbeScreenAsync("library-dialog-cover-loading-screen.png", PopupContaining(picker));
        }
        finally { picker.Hide(); await shown; }
    }

    private static Windows.UI.Color BrushColor(Brush? brush) => brush switch
    {
        SolidColorBrush solid => solid.Color,
        AcrylicBrush acrylic => acrylic.TintColor,
        _ => default
    };
}
