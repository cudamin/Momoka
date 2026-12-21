using Microsoft.UI.Xaml;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.Views;

public sealed partial class HomePage
{
    private XamlRoot? _carouselLayoutRoot;

    /// <summary>2026-12-21 沉浸模式退役：主页轮播只剩商店版式（留白、圆角、1860 封顶居中），通栏轮播随之移除。</summary>
    internal bool BannerImmersive => false;
    internal bool BannerShown => Banner.Visibility == Visibility.Visible;
    /// <summary>商店轮播主图左沿到底边那一圈的留白（DIP）。</summary>
    private double BannerOverlayLeftInset => 24;

    /// <summary>
    /// 商店模式主页内容的最大宽度（DIP）。2026-11-18 用户令「主页的轮播图的宽度还有下方媒体库的最大宽度
    /// 锁定为1860」：轮播与下方货架共用商店模式的页边距，达到上限后居中。这个数就是
    /// <see cref="DetailHero.StoreCardMaxWidth"/>：媒体详情页与订阅详情页的卡片最大宽度读同一个常量。
    /// </summary>
    internal static readonly double StoreContentMaxWidth = DetailHero.StoreCardMaxWidth;

    private void OnAppearanceChanged(UiSettings ui)
    {
        if (_released || !ReferenceEquals(ui, _homeSettings?.Settings.Ui)) return;
        SyncCarouselLayout();
    }

    /// <summary>商店轮播：圆角留白，与下方货架共用左右边界；2026-12-21 起不再有通栏轮播分支。</summary>
    private void SyncCarouselLayout()
    {
        if (_released) return;
        var inset = StoreContentInset();
        var zone = new Thickness(inset, 20, inset, 0);
        if (BannerZone.Margin != zone) BannerZone.Margin = zone;
        var padding = Overlay.Padding;
        if (padding.Left != inset || padding.Right != inset)
            Overlay.Padding = new Thickness(inset, padding.Top, inset, padding.Bottom);
        SyncBannerCorners();
        var margin = Scroller.Margin;
        if (margin.Top != 0) Scroller.Margin = new Thickness(margin.Left, 0, margin.Right, margin.Bottom);
        PlaceLibraryOverlay();
        PaintInk();
        ScheduleOverlay();
    }

    /// <summary>
    /// 轮播的圆角剪在哪一层。商店模式是 16：大图自己那层（HeroClip）总按模式拨。外圈
    /// <c>BannerCard</c> 只在整宽大图时剪：商店版式的主卡与推荐卡各自剪圆角，外圈再剪一道就会把骑在主卡
    /// 左右沿上的翻页圆键裁掉伸出去的半颗（2026-12-01 按参考图重做）。
    /// </summary>
    private void SyncBannerCorners()
    {
        var corners = (CornerRadius)Application.Current.Resources["EgCardCornerRadius"];
        var outer = Banner.Layout == CarouselLayout.Store ? new CornerRadius(0) : corners;
        if (BannerCard.CornerRadius != outer) BannerCard.CornerRadius = outer;
        // 大图自己也是一张卡片：圆点在卡片下面之后，外圈的 BannerCard 只剪最外沿，大图的另外两角在内部。
        Banner.SetCardCornerRadius(corners);
    }

    /// <summary>
    /// 商店模式的圆角落对了没有：整宽大图看外圈 <c>BannerCard</c>，商店版式外圈必须是 0、圆角在主卡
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
        if (!_released && BannerZone.Margin.Left != StoreContentInset())
            SyncCarouselLayout();
    }

    private void PaintInk()
    {
        if (_released) return;
        _actions?.SetTitleStrip(TitleStrip.Plain);
        _actions?.RefreshHomeHeader();
    }
}
