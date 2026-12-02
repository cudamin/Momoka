using System.Text.Json.Nodes;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Momoka.Emby;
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
                        (_, _) => throw new InvalidOperationException("表面检查不允许识别写入"),
                        () => throw new InvalidOperationException("表面检查不允许移除识别")),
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
                        Require(BrushColor(dialog.Background) == ThemeHost.ToColor(theme.Colors.Window),
                            $"{theme.Id}/{dialog.GetType().Name} 背景与设置侧栏不一致");
                        var surface = Descendants(dialog).OfType<Border>().First(border => border.Name == "BackgroundElement");
                        Require(surface.CornerRadius == dialog.CornerRadius && surface.BorderThickness == dialog.BorderThickness
                            && BrushColor(surface.Background) == BrushColor(dialog.Background),
                            $"{dialog.GetType().Name} 模板没有实际消费圆角、描边或背景");
                        var contentScroll = Descendants(dialog).OfType<ScrollViewer>().Single(view => view.Name == "ContentScrollViewer");
                        Require(contentScroll.Content is Grid top && BrushColor(top.Background) == ThemeHost.ToColor(theme.Colors.Window),
                            $"{dialog.GetType().Name} 正文仍被框架顶层叠色覆盖");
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
                        Require(BrushColor(border.Background) == ThemeHost.ToColor(theme.Colors.Window)
                            && border.CornerRadius == (CornerRadius)Application.Current.Resources["EgCardCornerRadius"],
                            $"{theme.Id}/{name} 没有统一圆角或底色");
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
                var ordinary = new ContentDialog { XamlRoot = _root.XamlRoot, Title = "普通 / MP 动态窗口保持原样", Content = "离线样式检查", CloseButtonText = "关闭" };
                var ordinaryShown = ordinary.ShowAsync().AsTask();
                try
                {
                    await LayoutAsync(ordinary);
                    Require(BrushColor(ordinary.Background) == ThemeHost.ToColor(theme.Colors.Surface),
                        "媒体库样式污染了普通/MP动态弹窗");
                }
                finally { ordinary.Hide(); await ordinaryShown; }
                var mp = new MoviePilotSeasonPicker { XamlRoot = _root.XamlRoot, CloseButtonText = "关闭" };
                var mpShown = mp.ShowAsync().AsTask();
                try
                {
                    await LayoutAsync(mp);
                    Require(BrushColor(mp.Background) == ThemeHost.ToColor(theme.Colors.Surface), "MP专有弹窗背景被改成库底色");
                    await SaveProbeScreenAsync($"library-dialog-mp-unchanged-{theme.Id}-screen.png", PopupContaining(mp));
                }
                finally { mp.Hide(); await mpShown; }
                var confirmationChecked = false;
                await ConfirmDialog.ForLibrary(_root, async dialog =>
                {
                    var shown = dialog.ShowAsync().AsTask();
                    try
                    {
                        await LayoutAsync(dialog);
                        Require(BrushColor(dialog.Background) == ThemeHost.ToColor(theme.Colors.Window)
                            && dialog.CornerRadius == (CornerRadius)Application.Current.Resources["EgCardCornerRadius"],
                            "媒体库删除确认未使用局部库样式");
                        await SaveProbeScreenAsync($"library-dialog-confirmation-{theme.Id}-screen.png", PopupContaining(dialog));
                        confirmationChecked = true;
                        return ContentDialogResult.None;
                    }
                    finally { dialog.Hide(); await shown; }
                })("删除确认（离线示例）", "本探针不删除真实媒体", "删除");
                Require(confirmationChecked, "库确认表面检查没有完成；不能把安全取消/吞异常当作检查通过");
            }
            await CoverLoadingShimmerAsync();
        }
        finally { ThemeHost.Apply(savedTheme); }
    }

    /// <summary>
    /// 识别弹窗的底栏：三颗（主、次、取消）同一行、同高、紧凑圆角，行动键都在「取消」左边。
    /// 2026-11-28 用户令「移除识别按钮、搜索按钮调整大小后移动到取消按钮左边」—— 尺寸由系统弹窗那三颗
    /// 自带，位置只能量：同一行、从左到右依次是主键、次键、关闭键。
    /// </summary>
    private static async Task RequireIdentifyFooterAsync(IdentifyDialog dialog)
    {
        dialog.ApplyTemplate();
        var buttons = new[] { "PrimaryButton", "SecondaryButton", "CloseButton" }
            .Select(name => FooterButton(dialog, name)).ToArray();
        foreach (var button in buttons)
        {
            RequireDialogActionRadius(button);
            Require(button.Visibility == Visibility.Visible, $"识别弹窗「{button.Name}」没露面");
        }

        var primary = buttons[0];
        var secondary = buttons[1];
        var close = buttons[2];
        Require(primary.ActualOffset.Y == close.ActualOffset.Y && secondary.ActualOffset.Y == close.ActualOffset.Y,
            "识别弹窗的行动键没和「取消」排在同一行");
        Require(primary.ActualOffset.X < secondary.ActualOffset.X && secondary.ActualOffset.X < close.ActualOffset.X,
            "识别弹窗的行动键没有排在「取消」左边");
        Require(Math.Abs(primary.ActualHeight - close.ActualHeight) < 0.5
            && Math.Abs(secondary.ActualHeight - close.ActualHeight) < 0.5,
            "识别弹窗的行动键和「取消」不一样高");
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
