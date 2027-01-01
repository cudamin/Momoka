using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    /// <summary>
    /// 2026-12-21 用户令「移除沉浸模式和相关代码」：整页背景及其亚克力渐变层退役，任何宽度、任何类型的
    /// 媒体详情都只剩商店版式。逐一检查退役的视觉节点与实际在用的图层。
    /// </summary>
    private static void RequireDetailBackdropFade(DetailPage page)
    {
        Require(!Descendants(page).OfType<FrameworkElement>().Any(element =>
            element.Name is "Backdrop" or "BackdropPicture" or "BackdropFade" or "BackdropEdgeFade" or "BackdropShade" or "TitleWash"),
            "商店版式仍有整页背景、阅读遮罩或标题栏洗色");
        var store = Get<Grid>(page, "StoreBackdrop");
        var expected = page.ViewModel.StoreBackdropVisibility == Visibility.Visible
            && !NativePanelContrast && !page.StoreTrailer.CoversBackdrop;
        Require((store.Visibility == Visibility.Visible) == expected && !store.IsHitTestVisible,
            "商店剧照显隐异常或拦截输入");
        if (expected)
            Require(Math.Abs(store.ActualHeight - page.ViewModel.StoreBackdropHeight) < 1.5
                && Math.Abs(store.ActualWidth - page.ViewModel.StoreBackdropWidth) < 1.5,
                "商店剧照宽高未跟随版式");
        Require(Get<Grid>(page, "HeroBand").Background is null or SolidColorBrush { Color.A: 0 }
            && Get<StackPanel>(page, "HeroTail").Background is null or SolidColorBrush { Color.A: 0 },
            "滚动内容再次压暗主题收边");
    }

    private static void RequireHomeWithoutBottomFade(HomeBanner banner) =>
        Require(Get<Grid>(banner, "Band").Children.OfType<Border>()
            .All(border => border.VerticalAlignment != VerticalAlignment.Bottom), "主页仍有底部渐变");
}
