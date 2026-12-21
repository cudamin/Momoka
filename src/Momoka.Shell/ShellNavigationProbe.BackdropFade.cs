using Momoka.Emby;
using Momoka.Shell.Views;
using Momoka.Theming;
using Momoka.Shell.Presentation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    /// <summary>
    /// 2026-12-21 用户令「移除沉浸模式和相关代码」：整页背景及其亚克力渐变层退役，任何宽度、任何类型的
    /// 媒体详情都只剩商店版式 —— 整页背景层收起、底部渐变不画、滚动不压暗主题收边。
    /// </summary>
    private static void RequireDetailBackdropFade(DetailPage page)
    {
        Require(!page.ViewModel.BackdropShown && Get<Border>(page, "BackdropFade").Visibility == Visibility.Collapsed
            && Get<Grid>(page, "Backdrop").Visibility == Visibility.Collapsed,
            "商店版式仍显示整页背景或底部渐变");
        Require(!Descendants(page).OfType<Border>().Any(border => border.Name == "BackdropShade"), "重复阅读遮罩仍然存在");
        Require(Get<Grid>(page, "HeroBand").Background is null or SolidColorBrush { Color.A: 0 }
            && Get<StackPanel>(page, "HeroTail").Background is null or SolidColorBrush { Color.A: 0 },
            "滚动内容再次压暗主题收边");
    }

    private static void RequireHomeWithoutBottomFade(HomeBanner banner) =>
        Require(Get<Grid>(banner, "Band").Children.OfType<Border>()
            .All(border => border.VerticalAlignment != VerticalAlignment.Bottom), "主页仍有底部渐变");
}
