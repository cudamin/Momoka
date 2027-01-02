using Momoka.Emby;

namespace Momoka.Shell.Views;

public sealed partial class MoviePilotSubscriptionPage
{
    private StoreBackdropFade? _storeBackdropFade;
    private StoreBackdropFade? _storeAmbientFade;
    private readonly StoreBackdropStyle.Tint _storeTint = new();
    private readonly StoreAmbientBrush _storeAmbientBrush = new();
    private readonly StoreBackdropStyle.Shade _storeShade = new();

    private void UpdateOverviewWidth()
    {
        // 在中等宽度下图高已独立于简介行数。进入图底渐隐带后逐步放开行宽上限。
        var limit = StoreBackdropStyle.OverviewWidth(HeroOverviewText, StoreAmbient);
        // 取图时环境底尚未排版。按同一坐标原点和预定图高算渐隐带，避免图到后简介突然少一行。
        if (!_accessibility.HighContrast && HeroOverviewText.IsLoaded && HeroOverviewText.ActualHeight > 0
            && (MediaViewModel.BackdropPending || (MediaViewModel.Backdrop is not null && StoreAmbient.ActualHeight == 0))
            && DetailHero.OverviewBelowBackdrop(HeroOverviewText.TransformToVisual(StoreScrollContent).TransformPoint(default).Y,
                HeroOverviewText.LineHeight, MediaViewModel.StoreAmbientHeight))
            limit = (double)Application.Current.Resources["EgProseWidth"];
        var width = 520 + (limit - 520) * MediaViewModel.OverviewTransition;
        if (HeroOverviewText.MaxWidth != width) HeroOverviewText.MaxWidth = width;
    }

    private void PaintStoreBackdrop()
    {
        var storeShown = MediaViewModel.Backdrop is not null && !_accessibility.HighContrast;
        // 预告片盖满视口时只收起剧照，环境底继续垫在视频下面；起播淡入还没盖满时剧照仍留在底下。
        StoreBackdrop.Visibility = storeShown && !TrailerCoversBackdrop ? Visibility.Visible : Visibility.Collapsed;
        _storeShade.Apply(StoreShadeAcross, StoreShadeDown, ThemeHost.Current.IsDark,
            MediaViewModel.PageWidth > 0 ? MediaViewModel.PageWidth : MediaViewModel.StorePageWidth,
            MediaViewModel.StorePreviewMargin.Right, MediaViewModel.StoreBackdropWidth);
        StoreShade.Visibility = storeShown ? Visibility.Visible : Visibility.Collapsed;
        var width = MediaViewModel.StorePageWidth;
        StoreBackdrop.Height = MediaViewModel.StoreBackdropHeight;
        StoreBackdrop.Width = MediaViewModel.StoreBackdropWidth;
        StoreBackdrop.Margin = MediaViewModel.StorePreviewMargin;
        // 环境底和剧照同高，剧情首行中线进入图高 90% 的底部边缘渐变带后可向右延展（2026-12-21）。
        StoreAmbient.Height = MediaViewModel.StoreAmbientHeight;
        StoreAmbient.Visibility = storeShown ? Visibility.Visible : Visibility.Collapsed;
        UpdateOverviewWidth();
        StoreBackdropSides.Background = _storeAmbientBrush.Resolve(MediaViewModel.BackdropPixels,
            StoreAmbient.Visibility == Visibility.Visible, ThemeHost.Current);
        // 窄窗的读数横跨剧照亮部。沿用原图的遮罩，按主题补入少量窗口色；画框移出文字区后再退尽。
        // 宽窗和预告沿用共享画刷的端点色，防止切入视频时露出接缝。
        var transition = MediaViewModel.BackdropTransition;
        NarrowReadingTint.Opacity = ThemeHost.Current.IsDark ? 0.34 : 0.16;
        StoreBackdropAcrylic.Opacity = 0.76 * (1 - transition * transition);
        StoreBackdropAcrylic.Width = StoreBackdrop.Width;
        StoreBackdropAcrylic.Height = StoreBackdrop.Height;
        StoreBackdropAcrylic.Visibility = storeShown && width is > 0 and < DetailHero.StoreWideFloor
            ? Visibility.Visible : Visibility.Collapsed;
        // 右侧剧照／预告在宽版式里带圆角，窄窗铺满整幅时保持直角（同媒体详情页）。
        var previewCorner = MediaViewModel.StoreWide
            ? (CornerRadius)Application.Current.Resources["EgCardCornerRadius"] : default(CornerRadius);
        StoreBackdropContent.CornerRadius = previewCorner;
        StoreTrailerContent.CornerRadius = previewCorner;
        StoreBackdropStyle.ApplyAcrylic(StoreBackdropAcrylicFill, StoreBackdropAcrylicBottom,
            _storeTint.Resolve(MediaViewModel.BackdropPixels, MediaViewModel.Backdrop is not null, ThemeHost.Current.Colors.Window, ThemeHost.Current.IsDark),
            ThemeHost.ToColor(ThemeHost.Current.Colors.Window));
        UpdateStoreTrailer();
    }

}
