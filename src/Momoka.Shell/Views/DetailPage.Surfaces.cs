using Momoka.Emby;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

/// <summary>
/// 商店版式的正文纸面、面板卡面与尾部留白。2026-12-21 用户令「移除沉浸模式和相关代码」后，详情页只剩商店这一档：
/// 原沉浸档的半透明洗色、透明面板与 <c>Showcase</c> 通知一并退役。
/// </summary>
public sealed partial class DetailPage
{
    /// <summary>正文那张纸的底色（商店版式恒透明，透出的是外壳那块窗口画布）。</summary>
    private readonly SolidColorBrush _sheetBrush = new();

    /// <summary>商店模式：电影、剧、季、单集四类详情页都走商店版式。</summary>
    private bool PlainMode => ViewModel.ItemType is EmbyItemType.Movie or EmbyItemType.Series or EmbyItemType.Season or EmbyItemType.Episode;

    private void ApplyPlainSurfaces()
    {
        // 商店顶部直接在渐隐剧照上排海报、标题与操作，不再用整块卡面覆盖背景。
        // 内部 HeroCard 判断仍负责旧的文件选项与简介排版，视觉框单独收起。
        HeroCardTop.Background = null;
        HeroCardBottom.Background = null;
        PlainHeroSurface.Background = null;
        PlainHeroSurface.Opacity = 0;
        HeroScrim.Opacity = 0;
        foreach (var panel in BodyPanels)
        {
            DetailSectionCard.Apply(panel, true, panel == InfoPanel ? new Thickness(24) : ViewModel.BodyPanelPadding);
            panel.Background = StoreCardMaterialSource.Background;
            panel.BorderThickness = default;
        }
        // 资源回调的顺序不固定；信息卡那块的底（商店固定面色）由那一支最后定。
        PaintBackdropReading();
    }

    /// <summary>正文面板（共用商店卡面底）。</summary>
    private IEnumerable<StackPanel> BodyPanels =>
        BodySheet.Children.OfType<StackPanel>();

    /// <summary>正文里那四条卡片带。</summary>
    private IEnumerable<ShelfStrip> BodyStrips => [EpisodeStrip, SeasonRow, CastRow, SimilarRow];

    /// <summary>第一帧之前准备本页的正文画刷与商店背景衰减层。</summary>
    private void PrepareShowcase()
    {
        StoreAmbient.SizeChanged += (_, _) => UpdateOverviewWidth();
        Overview.Loaded += (_, _) => UpdateOverviewWidth();
        _storeBackdropFade = new StoreBackdropFade(StoreBackdropContent, StoreBackdrop, StoreBackdropMask);
        _storeAmbientFade = new StoreBackdropFade(StoreAmbientContent, StoreAmbient, StoreAmbientMask,
            StoreBackdropFadeShape.AmbientSymmetric);
        _sheetBrush.Color = Microsoft.UI.Colors.Transparent;
        BodyPaper.Background = _sheetBrush;
        BodySheet.Background = null;

        // 展示卡面跟随外壳资源换色：换主题、高对比度都重铺一遍面板底。
        StoreCardMaterialSource.RegisterPropertyChangedCallback(Border.BackgroundProperty, (_, _) => ApplyPlainSurfaces());
        MicaLayerSource.RegisterPropertyChangedCallback(Border.BackgroundProperty, (_, _) => ApplyPlainSurfaces());
        HeroContentLayerSource.RegisterPropertyChangedCallback(Border.BackgroundProperty, (_, _) => ApplyPlainSurfaces());
    }

    /// <summary>换了主题：商店版式的纸面保持透明。</summary>
    private void RefreshShowcaseBrushes()
    {
        _sheetBrush.Color = Microsoft.UI.Colors.Transparent;
    }

    /// <summary>首次显示和尺寸变化后统一应用卡面及尾部留白。</summary>
    private void SettleShowcase()
    {
        PaintStoreBackdrop();
        PaintScrim();
        _sheetBrush.Color = Microsoft.UI.Colors.Transparent;
        ApplyPlainSurfaces();
        foreach (var strip in BodyStrips) strip.OnScrim = false;

        PaintBackdropReading();

        HeroTail.MinHeight = ViewModel.TailMinHeight;

        // 清掉旧版为补满封面写过的行距和操作块上边距。
        // 自己的高度可能没变，SizeChanged 不会再来，所以在这里主动排一次
        // （见 DetailPage.LayoutHeroColumn）。
        LayoutHeroColumn();

        PaintWash(force: true);
    }
}
