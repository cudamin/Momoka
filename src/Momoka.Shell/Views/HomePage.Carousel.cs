using Microsoft.UI.Xaml;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.Views;

public sealed partial class HomePage
{
    private XamlRoot? _carouselLayoutRoot;

    internal bool BannerImmersive => _homeSettings?.Settings.Ui.EnableImmersive == true;
    internal bool BannerShown => Banner.Visibility == Visibility.Visible;
    private double BannerOverlayLeftInset => BannerImmersive ? 36 : 24;

    /// <summary>
    /// 商店模式主页内容的最大宽度（DIP）。2026-11-18 用户令「主页的轮播图的宽度还有下方媒体库的最大宽度
    /// 锁定为1860」：轮播与下方货架共用商店模式的页边距，达到上限后居中。沉浸轮播仍走通栏。
    /// <para>
    /// 2026-11-24 起这个数就是 <see cref="DetailHero.StoreCardMaxWidth"/>：用户令「媒体详情页和订阅详情页的
    /// 卡片最大宽度，要和主页轮播图的最大宽度一致」，两处读同一个常量，不再各写一个字面 1860。
    /// </para>
    /// </summary>
    internal static readonly double StoreContentMaxWidth = DetailHero.StoreCardMaxWidth;

    private void OnAppearanceChanged(UiSettings ui)
    {
        if (_released || !ReferenceEquals(ui, _homeSettings?.Settings.Ui)) return;
        if (_headerScroll.Enabled == BannerImmersive)
        {
            _headerScroll.Update(BannerImmersive, Scroller.VerticalOffset);
            SyncCarouselLayout();
            return;
        }

        // ScrollPresenter 693f472aeaf89c6dff66256ee6fcd453e5d553b8,
        // controls/dev/ScrollPresenter/ScrollPresenter.cpp ArrangeOverride updates anchored offsets
        // and raises ViewChanged during layout. A mode reflow is not a user's downward gesture.
        // Complete that one layout under the reset guard, then resume direction from its final offset.
        var reflowing = _reflowingHeader;
        _reflowingHeader = true;
        try
        {
            _headerScroll.Reset(BannerImmersive, Scroller.VerticalOffset);
            SyncCarouselLayout();
            UpdateLayout();
        }
        finally
        {
            _reflowingHeader = reflowing;
            if (!_released) ResetHeaderScroll();
        }
    }

    /// <summary>恢复主树 171a1e6 的通栏轮播与 SyncBleed；商店保留后来加入的圆角留白。</summary>
    private void SyncCarouselLayout()
    {
        if (_released) return;
        var immersive = BannerImmersive;
        var inset = immersive ? 0 : StoreContentInset();
        var zone = new Thickness(inset, immersive ? 0 : 20, inset, 0);
        if (BannerZone.Margin != zone) BannerZone.Margin = zone;
        // 商店轮播和下方货架共用左右边界。
        var (shelfLeft, shelfRight) = immersive ? (36d, 20d) : (inset, inset);
        var padding = Overlay.Padding;
        if (padding.Left != shelfLeft || padding.Right != shelfRight)
            Overlay.Padding = new Thickness(shelfLeft, padding.Top, shelfRight, padding.Bottom);
        SyncBannerCorners();
        var top = immersive && BannerShown ? -ChromeHeight : 0;
        var margin = Scroller.Margin;
        if (margin.Top != top) Scroller.Margin = new Thickness(margin.Left, top, margin.Right, margin.Bottom);
        PlaceLibraryOverlay();
        PaintInk();
        ScheduleOverlay();
    }

    /// <summary>
    /// 轮播的圆角剪在哪一层。商店模式是 16、沉浸通栏是 0；大图自己那层（HeroClip）总按模式拨。外圈
    /// <c>BannerCard</c> 只在整宽大图时剪：商店版式的主卡与推荐卡各自剪圆角，外圈再剪一道就会把骑在主卡
    /// 左右沿上的翻页圆键裁掉伸出去的半颗（2026-12-01 按参考图重做）。版式在设置里换档时页面也喊这一句。
    /// </summary>
    private void SyncBannerCorners()
    {
        var corners = BannerImmersive ? new CornerRadius(0) : (CornerRadius)Application.Current.Resources["EgCardCornerRadius"];
        var outer = Banner.Layout == CarouselLayout.Store ? new CornerRadius(0) : corners;
        if (BannerCard.CornerRadius != outer) BannerCard.CornerRadius = outer;
        // 大图自己也是一张卡片：圆点在卡片下面之后，外圈的 BannerCard 只剪最外沿，大图的另外两角在内部。
        Banner.SetCardCornerRadius(corners);
    }

    /// <summary>
    /// 商店模式（非沉浸）的圆角落对了没有：整宽大图看外圈 <c>BannerCard</c>，商店版式外圈必须是 0、圆角在主卡
    /// 自己那层。四角一样大才算（只剪两个角的圆角卡在截图里像被切了一刀）。自检 <c>BannerCardRead</c>
    /// 与主页夹具共用这一判。
    /// </summary>
    internal static bool StoreCornersHold(CarouselLayout layout, CornerRadius outer, CornerRadius card) =>
        layout == CarouselLayout.Store
            ? outer == new CornerRadius(0) && card.TopLeft > 0 && card.TopLeft == card.BottomRight
            : outer.TopLeft > 0 && outer.TopLeft == outer.BottomRight;

    /// <summary>
    /// 按窗口宽度选择页边距，再用页面可用宽度决定是否封顶居中。
    /// </summary>
    private double StoreContentInset()
    {
        var inset = StorePageLayout.HorizontalInset(XamlRoot?.Size.Width ?? ActualWidth);
        return Math.Max(inset, (ActualWidth - StoreContentMaxWidth) / 2);
    }

    private void OnCarouselWindowLayoutChanged(XamlRoot sender, XamlRootChangedEventArgs e)
    {
        if (!_released && !BannerImmersive && BannerZone.Margin.Left != StoreContentInset())
            SyncCarouselLayout();
    }

    private void PaintInk()
    {
        if (_released) return;
        _actions?.SetTitleStrip(BannerImmersive && BannerShown && HeaderMode == HomeHeaderMode.Top
            ? TitleStrip.OnScrim : TitleStrip.Plain);
        _actions?.RefreshHomeHeader();
    }
}
