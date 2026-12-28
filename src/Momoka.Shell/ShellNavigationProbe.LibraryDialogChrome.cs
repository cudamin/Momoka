using System.Text.Json.Nodes;
using Microsoft.UI.Composition;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.MoviePilot;
using Momoka.Shell.Media;
using Momoka.Shell.Views;
using Momoka.Theming;
using Windows.Graphics.Imaging;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task LibraryDialogChromeAsync()
    {
        var restoreTheme = ThemeHost.Capture();
        var requested = _root.RequestedTheme;
        try
        {
            ResizeProbeClient(1100, 900);
            var bytes = await FixtureImageAsync();
            var picture = (await PosterLoader.DecodeAsync(bytes, 320))!;
            var item = new EmbyItem { Id = "library-chrome", Name = "离线示例 · 媒体库窗口", Type = EmbyItemType.Movie };
            foreach (var palette in UiThemes.All)
            {
                ThemeHost.Apply(palette.Id);
                var theme = ThemeHost.Current;
                _root.RequestedTheme = theme.IsDark ? ElementTheme.Dark : ElementTheme.Light;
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
                    var shown = dialog.ShowAsync().AsTask();
                    try
                    {
                        await LayoutAsync(dialog);
                        RequirePosterControls(dialog, $"{theme.Id}/{dialog.GetType().Name}");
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
                            RequireDialogActionRadius(Get<ToggleButton>(dialog, "NameLock"), "EgSmallSurfaceCornerRadius");
                            RequireDialogActionRadius(Get<Button>(dialog, "PickCreatedDateButton"), "EgSmallSurfaceCornerRadius");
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
                        Require(BrushColor(dialog.Background) == BrushColor(PanelToken<Brush>("EgSurfaceBrush")),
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
                        Require(BrushColor(border.Background) == BrushColor(PanelToken<Brush>("EgSurfaceBrush"))
                            && border.CornerRadius == (CornerRadius)Application.Current.Resources["EgCardCornerRadius"],
                            $"{theme.Id}/{name} 没有统一圆角或底色");
                        // 两块面板共用正文节奏：正文内边距与关闭键热区是同一套共享角色（EgPanelBodyPadding / EgPanelCloseButtonStyle）。
                        var body = (ScrollViewer)panel.FindName(name == "FilterPanel" ? "FilterScroll" : "SettingsScroll");
                        Require(body.Padding == (Thickness)Application.Current.Resources["EgPanelBodyPadding"],
                            $"{theme.Id}/{name} 正文内边距没有走共享角色 EgPanelBodyPadding（{body.Padding}）");
                        var closeButton = (Button)panel.FindName(name == "FilterPanel" ? "FilterCloseButton" : "SettingsCloseButton");
                        RequirePanelClose(closeButton);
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
                    RequirePosterControls(ordinary, $"{theme.Id}/dynamic");
                    Require(BrushColor(ordinary.Background) == BrushColor(PanelToken<Brush>("EgSurfaceBrush")),
                        "动态确认弹窗没有使用统一表面");
                }
                finally { ordinary.Hide(); await ordinaryShown; }
                var mp = new MoviePilotSeasonPicker { XamlRoot = _root.XamlRoot, CloseButtonText = "关闭" };
                var mpShown = mp.ShowAsync().AsTask();
                try
                {
                    await LayoutAsync(mp);
                    RequirePosterControls(mp, $"{theme.Id}/season");
                    Require(BrushColor(mp.Background) == BrushColor(PanelToken<Brush>("EgSurfaceBrush")), "MP弹窗没有使用统一表面");
                    await SaveProbeScreenAsync($"library-dialog-mp-unified-{theme.Id}-screen.png", PopupContaining(mp));
                }
                finally { mp.Hide(); await mpShown; }
                var confirmation = new ProbeCaptureGuard.LibraryConfirmation(theme.Id);
                var accepted = await ConfirmDialog.ForLibrary(_root, async dialog =>
                {
                    Task<ContentDialogResult>? shown = null;
                    await confirmation.ObserveAsync(async () =>
                    {
                        shown = dialog.ShowAsync().AsTask();
                        confirmation.Stage = "布局";
                        await LayoutAsync(dialog);
                        confirmation.Stage = "控件";
                        RequirePosterControls(dialog, $"{theme.Id}/confirmation");
                        confirmation.Stage = "表面";
                        Require(BrushColor(dialog.Background) == BrushColor(PanelToken<Brush>("EgSurfaceBrush"))
                            && dialog.CornerRadius == (CornerRadius)Application.Current.Resources["EgCardCornerRadius"],
                            "媒体库删除确认未使用统一弹窗样式");
                        confirmation.Stage = "实屏";
                        await SaveProbeScreenAsync($"library-dialog-confirmation-{theme.Id}-screen.png", PopupContaining(dialog));
                    }, async () =>
                    {
                        if (shown is null) return;
                        dialog.Hide();
                        await shown;
                    });
                    return ContentDialogResult.None;
                })("删除确认（离线示例）", "本探针不删除真实媒体", "删除");
                confirmation.RequireCancelledAfterCapture(accepted);
                await RequireUnifiedMetadataAndTransferAsync(theme, item);
            }
            await CoverLoadingShimmerAsync();
            await CheckPosterAppearanceAsync();
        }
        finally
        {
            restoreTheme();
            _root.RequestedTheme = requested;
        }
    }

    // 对已打开的真实表单换档。只向应用的系统通知入口送一次另一档示例，不修改 Windows 或用户设置。
    private async Task CheckPosterAppearanceAsync()
    {
        if (NativePanelContrast) return; // 系统高对比度优先，单独由 hc-system 验证。
        var restoreTheme = ThemeHost.Capture();
        var requested = _root.RequestedTheme;
        var log = Path.Combine(_options.Paths.LogDirectory, "poster-appearance.txt");
        var profiles = new UiAppearance
        {
            SeparateModes = true,
            Dark = new()
            {
                Accent = "#492648",
                Background = "#23182C",
                Foreground = "#808080",
                FontSize = 20,
                FontFamily = "Segoe UI",
                FontWeight = UiAppearanceProfile.SemiBold
            },
            Light = new() { Accent = "#CDE2FF", Background = "#F4F8E9", Foreground = "#9E9489", FontSize = 12 }
        };
        using var fixture = await CreateFixture(new MoviePilotStorageProbeServer()).SelectDefaultAsync();
        var service = await ConnectMoviePilotAsync(fixture);
        using var system = new SystemThemeWatcher(_ => { });
        try
        {
            await LayoutAtClientSizeAsync(_root, 1100, 900);
            foreach (var panel in new[] { "refresh", "transfer" })
            {
                ThemeHost.Apply(new UiSettings { AppearanceMode = UiThemes.ModeDark });
                ContentDialog dialog = panel == "refresh" ? new RefreshMetadataDialog()
                    : new MoviePilotReorganizeDialog(service, StorageTransferContext());
                dialog.XamlRoot = _root.XamlRoot;
                var shown = dialog.ShowAsync().AsTask();
                try
                {
                    await LayoutAsync(dialog);
                    ToggleSwitch? toggle = null;
                    if (dialog is MoviePilotReorganizeDialog transfer)
                        await UntilAsync(() => StoragePickerReady(transfer), attempts: 200);
                    else
                    {
                        toggle = Get<ToggleSwitch>(dialog, "ImagesSwitch");
                        ((IToggleProvider)new ToggleSwitchAutomationPeer(toggle).GetPattern(PatternInterface.Toggle)).Toggle();
                        Require(toggle.IsOn, "替换现有图像没有切到开启状态");
                    }
                    var systemDark = system.IsDark;
                    foreach (var (name, mode, dark, custom) in new[]
                    {
                        ("default-dark", UiThemes.ModeDark, true, false), ("default-light", UiThemes.ModeLight, false, false),
                        ("system-live", UiThemes.ModeSystem, systemDark, true), ("system-simulated", UiThemes.ModeSystem, !systemDark, true),
                        ("custom-light", UiThemes.ModeLight, false, true), ("custom-dark", UiThemes.ModeDark, true, true),
                        ("restored", UiThemes.ModeDark, true, false)
                    })
                    {
                        // 只由模板持有的字段在回收后仍须接收后续字号和字体更新。
                        if (name == "system-live") await Task.Run(() => { GC.Collect(); GC.WaitForPendingFinalizers(); });
                        var ui = new UiSettings { AppearanceMode = mode, Appearance = custom ? profiles : new() };
                        if (name == "system-simulated") ThemeHost.UpdateSystemTheme(dark);
                        else ThemeHost.Apply(ui);
                        var id = $"{panel}-{name}";
                        var selected = ui.Appearance.For(dark);
                        var expected = AppearancePalette.Resolve(ui, dark);
                        var colors = expected.Colors;
                        await LayoutAsync(dialog);
                        Require(ThemeHost.Current.Colors == colors && ThemeHost.CurrentProfile == selected
                            && dialog.ActualTheme == (dark ? ElementTheme.Dark : ElementTheme.Light), $"{id} 外观或档案不符");
                        if (toggle is not null)
                        {
                            foreach (var state in new[] { "PointerOver", "Pressed", "Normal" })
                            {
                                Require(VisualStateManager.GoToState(toggle, state, false), $"{id} 开关缺少 {state}");
                                await LayoutAsync(toggle);
                                RequirePanelSwitch(toggle, false);
                            }
                        }
                        RequirePosterControls(dialog, $"appearance-{id}");
                        var field = Descendants(dialog).OfType<TextBlock>().First(text => PanelVisible(text)
                            && text.Style == PanelToken<Style>("EgPanelFieldLabelStyle"));
                        var surface = BrushColor(PanelPart<Border>(dialog, "BackgroundElement").Background);
                        Require(surface == ThemeHost.ToColor(colors.Surface) && !field.IsTextTrimmed
                            && (selected.FontFamily.Length == 0
                                ? field.FontFamily.Source == UiAppearanceProfile.DefaultFamily && field.FontWeight.Weight == 400
                                : field.FontFamily.Source.StartsWith(selected.FontFamily, StringComparison.Ordinal) && field.FontWeight.Weight >= 600), $"{id} 面板或字段文字异常");
                        var contrast = ThemeColor.Contrast(colors.TextDim, colors.Surface);
                        Require(contrast >= 4.5, $"{id} 辅助文字对比度仅 {contrast:0.00}");
                        await SaveProbeScreenAsync($"appearance-poster-{id}.png", PopupContaining(dialog));
                        File.AppendAllText(log, $"{id} dark={dark} osDark={systemDark} dpi={dialog.XamlRoot.RasterizationScale} "
                            + $"selected={selected.Accent}/{selected.Background}/{selected.Foreground} "
                            + $"effective={colors.Accent.ToRgbHex()}/{colors.Window.ToRgbHex()}/{colors.Text.ToRgbHex()} "
                            + $"surface={surface} field={BrushColor(field.Foreground)} contrast={contrast:0.00} "
                            + $"size={selected.FontSize} label={field.FontSize:0.##} weight={field.FontWeight.Weight} family={field.FontFamily.Source}"
                            + Environment.NewLine);
                    }
                }
                finally { dialog.Hide(); await shown; }
            }
        }
        finally
        {
            restoreTheme();
            _root.RequestedTheme = requested;
        }
    }

    // 表单恢复可用和组合框模板退出 Disabled 可能不在同一帧，等到真正可操作再检查边线。
    private static bool StoragePickerReady(MoviePilotReorganizeDialog transfer)
    {
        var picker = Get<ComboBox>(transfer, "TargetStorageBox");
        if (!Get<ContentControl>(transfer, "FormPanel").IsEnabled || !picker.IsEnabled || picker.Items.Count == 0 || !PanelVisible(picker)) return false;
        var root = PanelPart<Grid>(picker, "LayoutRoot");
        return VisualStateManager.GetVisualStateGroups(root).Any(group => group.Name == "CommonStates"
            && group.CurrentState?.Name is "Normal" or "PointerOver" or "Pressed");
    }

    private async Task RequireUnifiedMetadataAndTransferAsync(UiTheme theme, EmbyItem item)
    {
        using var fixture = await CreateFixture(new MoviePilotStorageProbeServer()).SelectDefaultAsync();
        var service = await ConnectMoviePilotAsync(fixture);
        var metadata = MetadataDialog(MetadataSample());
        var transfer = new MoviePilotReorganizeDialog(service, StorageTransferContext());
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
                Require(actualBody == BrushColor(PanelToken<Brush>("EgSurfaceBrush"))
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
                    await UntilAsync(() => StoragePickerReady(transfer), attempts: 200);
                    var matchedPanel = Get<Border>(transfer, "MatchedPathPanel");
                    var useMatched = Get<Button>(transfer, "UseMatchedPathButton");
                    matchedPanel.Visibility = Visibility.Visible;
                    useMatched.Visibility = Visibility.Visible;
                    await LayoutAsync(transfer);
                    Require(matchedPanel.Visibility == Visibility.Visible && useMatched.Visibility == Visibility.Visible,
                        "单项整理弹窗的匹配面板被它自己的异步加载收起，按钮几何没法量");
                    RequireDialogActionRadius(useMatched);
                    Require(useMatched.ActualHeight >= PanelRowHeight && useMatched.ActualWidth > 0,
                        "单项整理弹窗的「使用匹配路径」按钮未正常解析或无有效尺寸");
                }
                // 整理选项加载中会禁用 FormPanel。等恢复并完成一次布局，再取组合框的正常态边线。
                RequirePosterControls(dialog, $"{theme.Id}/{dialog.GetType().Name}");
                var actions = dialog switch
                {
                    _ when dialog == metadata => new[] { FooterButton(metadata, "PrimaryButton"), FooterButton(metadata, "CloseButton") },
                    _ when dialog == seriesTransfer => new[] { FooterButton(seriesTransfer, "PrimaryButton"), FooterButton(seriesTransfer, "CloseButton") },
                    _ => new[] { Get<Button>(transfer, "PreviewButton"), Get<Button>(transfer, "QueueButton"), Get<Button>(transfer, "ReorganizeButton") }
                };
                foreach (var action in actions)
                {
                    RequireDialogActionRadius(action);
                    Require(action.MinHeight == PanelRowHeight && action.Padding == PanelToken<Thickness>("EgDialogButtonPadding"),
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

    private static void RequireDialogActionRadius(ButtonBase button, string radiusKey = "ControlCornerRadius")
    {
        button.ApplyTemplate();
        var presenter = Descendants(button).OfType<ContentPresenter>().Single(element => element.Name == "ContentPresenter");
        Require(button.CornerRadius == (CornerRadius)Application.Current.Resources[radiusKey]
            && presenter.CornerRadius == button.CornerRadius, $"{button.Name} 的按钮模板没有使用 {radiusKey}");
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
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return (byte[]?)null;
        });
        var picker = new CoverPickerDialog(item, ItemArtwork.SingleKinds.First(), found, cover)
        {
            XamlRoot = _root.XamlRoot,
            RequestedTheme = ElementTheme.Dark
        };

        var preference = HomeMotion.PreferenceLevel;
        var gpu = HomeMotion.GpuPreferenceEnabled;
        var system = new Windows.UI.ViewManagement.UISettings().AnimationsEnabled;
        var samples = new List<object>();
        var pixelsRead = new List<object>();
        var shown = picker.ShowAsync().AsTask();
        try
        {
            await LayoutAsync(picker);
            await WaitForDiagnosticsFrameAsync();
            var grid = Get<GridView>(picker, "Grid");
            var slots = Enumerable.Range(0, grid.Items.Count).Select(i => grid.ContainerFromIndex(i) as GridViewItem
                ?? throw new InvalidOperationException($"候选 {i} 尚未生成容器")).ToArray();
            var shimmers = slots.Select(slot => Descendants(slot).OfType<Shimmer>().Single()).ToArray();
            Require(shimmers.Length == found.Images.Count
                && Descendants(picker).OfType<Shimmer>().Count(s => VisibleArea(s, picker) > 0) == shimmers.Length,
                "封面候选等待占位未完整显示");
            var root = _root.XamlRoot;
            var panel = PopupContaining(picker)[0];
            var child = panel.Child;
            var scale = root.RasterizationScale;
            var popupX = panel.HorizontalOffset;
            var popupY = panel.VerticalOffset;
            var regions = Regions();
            Require(Interop.Native.GetClientRect(_window!.Handle, out var client), "无法读取封面探针客户区");
            foreach (var accelerated in new[] { false, true })
            {
                foreach (var level in new[] { UiAnimationLevel.Full, UiAnimationLevel.Reduced, UiAnimationLevel.Off, UiAnimationLevel.Full })
                {
                    HomeMotion.ApplyPreference(level, accelerated);
                    await WaitForDiagnosticsFrameAsync();
                    var visuals = shimmers.Select(shimmer => ElementCompositionPreview.GetElementChildVisual(shimmer)).ToArray();
                    var expected = system && level == UiAnimationLevel.Full;
                    var visible = shimmers.Count(shimmer => shimmer.IsActive && VisibleArea(shimmer, picker) > 0);
                    var running = visuals.Count(visual => visual is SpriteVisual { Size.X: > 0, Size.Y: > 0 });
                    samples.Add(new { level = level.ToString(), accelerated, system, expected, visible, running });
                    Require(visible == shimmers.Length && (expected ? running == visible : visuals.All(visual => visual is null)),
                        $"封面候选等待占位或流光状态错误，{level} GPU={accelerated} 几何可见 {visible} 动态层 {running}");
                    if (level != UiAnimationLevel.Full)
                        await CaptureSweepAsync(level, accelerated, false);
                }
                await CaptureSweepAsync(UiAnimationLevel.Full, accelerated, system);
            }
            // 记录完成再冻结真实视觉，避免把静止的截图状态带进上面恢复动画的检查。
            if (system)
                foreach (var shimmer in shimmers)
                {
                    var visual = (SpriteVisual)ElementCompositionPreview.GetElementChildVisual(shimmer);
                    visual.StopAnimation("Offset.X");
                    visual.Offset = new System.Numerics.Vector3(0, 0, 0);
                }
            await SaveProbeScreenAsync("library-dialog-cover-loading-screen.png", PopupContaining(picker));

            // 子视觉存在并不能证明光带在扫动。沿每张卡上四分之一处取横截面，避开中间的加载文字和圆角。
            async Task CaptureSweepAsync(UiAnimationLevel level, bool accelerated, bool moving)
            {
                var label = level.ToString().ToLowerInvariant() + (accelerated ? "-gpu" : "");
                var name = $"library-dialog-cover-{label}";
                var firstFile = name + "-screen.png";
                var nextFile = name + "-next-screen.png";
                var thirdFile = moving ? name + "-third-screen.png" : null;
                var before = await ScanAsync(firstFile);
                var after = await ScanAsync(nextFile);
                // 主屏较忙时两次截图可能恰好相隔一个周期，完整档再错开时间取一帧。
                if (moving) await Task.Delay(470);
                var third = thirdFile is null ? after : await ScanAsync(thirdFile);
                for (var i = 0; i < before.Length; i++)
                {
                    // 三通道总和相差至少 9，避免把边缘抖动或微小的颜色舍入误作扫动。
                    var changed = before[i].Sums.Zip(after[i].Sums, third[i].Sums).Count(p =>
                        Math.Abs(p.First - p.Second) >= 9 || Math.Abs(p.First - p.Third) >= 9);
                    pixelsRead.Add(new
                    {
                        label,
                        index = i,
                        moving,
                        changed,
                        before = before[i].Sums,
                        after = after[i].Sums,
                        third = moving ? third[i].Sums : null,
                        firstFile,
                        nextFile,
                        thirdFile,
                        width = client.Width,
                        height = client.Height,
                        scale,
                        popupX,
                        popupY,
                        region = regions[i],
                        columns = before[i].Columns,
                        y = before[i].Y
                    });
                    Require(moving ? changed >= 3 : changed == 0,
                        $"候选 {i} {label} 流光实屏取样变化 {changed}/9 处，期望扫动={moving}");
                }
            }

            ProbeCaptureGuard.ShimmerRegion[] Regions()
            {
                Require(grid.Items.Count == slots.Length && panel.IsOpen && ReferenceEquals(panel.Child, child)
                    && ReferenceEquals(panel.XamlRoot, root) && ReferenceEquals(_root.XamlRoot, root)
                    && ReferenceEquals(PopupContaining(picker)[0], panel) && root.RasterizationScale == scale
                    && panel.HorizontalOffset == popupX && panel.VerticalOffset == popupY, "封面取样期间弹窗、位置或缩放变化");
                return shimmers.Select((shimmer, i) =>
                {
                    Require(ReferenceEquals(grid.ContainerFromIndex(i), slots[i]) && slots[i].Content is CoverChoice choice
                        && ReferenceEquals(choice.Info, found.Images[i]) && choice.IsLoading && choice.Picture is null
                        && ReferenceEquals(Descendants(slots[i]).OfType<Shimmer>().Single(), shimmer)
                        && shimmer.IsLoaded && shimmer.IsActive && ReferenceEquals(shimmer.XamlRoot, root),
                        $"候选 {i} 的容器已复用或流光已离树");
                    var rect = Bounds(shimmer, child);
                    Require(VisibleArea(shimmer, picker) >= rect.Width * rect.Height - 0.5, $"候选 {i} 的流光区域被裁切");
                    return new ProbeCaptureGuard.ShimmerRegion(rect.Left, rect.Top, rect.Width, rect.Height);
                }).ToArray();
            }

            async Task<ProbeCaptureGuard.ShimmerLine[]> ScanAsync(string name)
            {
                Require(Regions().SequenceEqual(regions), "封面取样前候选位置变化");
                await SaveProbeScreenAsync(name, PopupContaining(picker));
                Require(Regions().SequenceEqual(regions), "封面取样期间候选位置变化");
                using var stream = File.OpenRead(Path.Combine(_options.Paths.LogDirectory, name)).AsRandomAccessStream();
                var decoder = await BitmapDecoder.CreateAsync(BitmapDecoder.PngDecoderId, stream);
                Require(decoder.PixelWidth == client.Width && decoder.PixelHeight == client.Height, "封面实屏与原客户区尺寸不符");
                var pixels = (await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore,
                    new BitmapTransform(), ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage)).DetachPixelData();
                return ProbeCaptureGuard.ReadShimmerLines(pixels, client.Width, client.Height, scale, popupX, popupY, regions);
            }
        }
        finally
        {
            HomeMotion.ApplyPreference(preference, gpu);
            picker.Hide();
            await shown;
            await WritePerformanceEvidenceAsync("cover-loading-shimmer.json", samples);
            await WritePerformanceEvidenceAsync("cover-loading-frames.json", pixelsRead);
        }
    }

    private static Windows.UI.Color BrushColor(Brush? brush) => brush switch
    {
        SolidColorBrush solid => solid.Color,
        AcrylicBrush acrylic => acrylic.TintColor,
        _ => default
    };
}
