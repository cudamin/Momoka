using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;

namespace Momoka.Shell.Views;

/// <summary>
/// 歌词换句时交接明暗，将当前行平滑移到歌词视口中间。
/// <para>
/// 明暗的终值归绑定（<c>MusicLyricLine.ActiveOpacity</c>）。这里只在真换句时补一段从另一档过来的过渡，
/// 播完把动画撤掉，露出绑定写好的本地值；不写本地值，所以列表重填、容器回收复用都不会凭空播一段。
/// 过渡途中再换句，从屏上此刻的值接上。
/// </para>
/// <para>
/// 应用或系统关掉界面动画、元素不在树上时不播，直接停在绑定值，滚动也改成一步到位。
/// 换句中途关动画、离树、容器回收或关闭播放页时停表，绑定继续负责最终明暗。
/// </para>
/// </summary>
internal static class LyricMotion
{
    /// <summary>与播放页控件条显隐的过渡同一档时长。</summary>
    internal const int FadeMilliseconds = 220;

    private static readonly ConditionalWeakTable<FrameworkElement, FeedbackMotion> Fades = new();

    internal static Storyboard? CurrentBoard(FrameworkElement line) =>
        Fades.TryGetValue(line, out var feedback) ? feedback.Current : null;

    internal static void Stop(UIElement? line)
    {
        if (line is FrameworkElement text && Fades.TryGetValue(text, out var motion)) motion.Stop();
    }

    internal static void Fade(UIElement? line, double from, double to)
    {
        if (line is not FrameworkElement text) return;
        if (CurrentBoard(text) is { } current)
        {
            from = text.Opacity;
            // ActiveOpacity 先于 ActiveLyric 通知。x:Bind 已经覆盖屏上读数时，按原轨道的
            // 三次缓出和当前时钟恢复亮度。暂停、拖回和连续反向都沿用实际的起讫值。
            if (Math.Abs(from - to) < 0.001 && current.Children[0] is DoubleAnimation { From: double start, To: double end })
            {
                var remaining = 1 - Math.Clamp(current.GetCurrentTime().TotalMilliseconds / FadeMilliseconds, 0, 1);
                from = end + (start - end) * remaining * remaining * remaining;
            }
            Stop(text);
        }
        if (!HomeMotion.AnimationsEnabled || text.XamlRoot is null || !text.IsLoaded || Math.Abs(from - to) < 0.001) return;

        var board = new Storyboard();
        board.AddDouble(text, "Opacity", from, to, FadeMilliseconds);
        Fades.GetValue(text, static owner => new FeedbackMotion(owner)).Play(board);
    }

    /// <summary>
    /// 根据实际行高居中，超高的行保留开头。首次定位与关动画时直接落定。
    /// </summary>
    internal static bool Glide(ScrollViewer? viewer, FrameworkElement? row, bool immediate = false)
    {
        if (viewer is null || row is null) return false;
        var top = row.TransformToVisual(viewer).TransformPoint(new Point(0, 0)).Y;
        var inset = Math.Max(0, (viewer.ActualHeight - row.ActualHeight) / 2);
        var target = Math.Clamp(viewer.VerticalOffset + top - inset, 0, viewer.ScrollableHeight);
        if (Math.Abs(target - viewer.VerticalOffset) < 0.5) return true;
        return viewer.ChangeView(null, target, null, disableAnimation: immediate || !HomeMotion.AnimationsEnabled);
    }
}
