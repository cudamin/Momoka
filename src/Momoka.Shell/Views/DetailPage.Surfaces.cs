using Momoka.Shell.Presentation;

namespace Momoka.Shell.Views;

/// <summary>
/// 商店版式的正文纸面、面板卡面与尾部留白。2026-12-21 用户令「移除沉浸模式和相关代码」后，详情页只剩商店这一档：
/// 原沉浸档的半透明洗色、透明面板与 <c>Showcase</c> 通知一并退役。
/// </summary>
public sealed partial class DetailPage
{
    private void ApplyPlainSurfaces()
    {
        foreach (var panel in BodyPanels)
        {
            DetailSectionCard.Apply(panel, true, default);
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
        BodyPaper.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);

        // 展示卡面跟随外壳资源换色：换主题、高对比度都重铺一遍面板底。
        StoreCardMaterialSource.RegisterPropertyChangedCallback(Border.BackgroundProperty, (_, _) => ApplyPlainSurfaces());
    }

    /// <summary>首次显示和尺寸变化后统一应用卡面及尾部留白。</summary>
    internal void SettleShowcase()
    {
        PaintStoreBackdrop();
        ApplyTailBackground();
        ApplyPlainSurfaces();
        foreach (var strip in BodyStrips) strip.OnScrim = false;

        PaintBackdropReading();

        HeroTail.MinHeight = ViewModel.TailMinHeight;

        // 清掉旧版为补满封面写过的行距和操作块上边距。
        // 自己的高度可能没变，SizeChanged 不会再来，所以在这里主动排一次
        // （见 DetailPage.LayoutHeroColumn）。
        LayoutHeroColumn();

        _actions?.SetTitleStrip(TitleStrip.PagePainted);
    }
}
