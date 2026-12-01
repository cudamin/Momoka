using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;

namespace Momoka.Shell.Views;

/// <summary>
/// 音乐页歌词栏的跟唱动效：换句时两行明暗交接，正在唱的那一句平滑滚到行首。
/// <para>
/// 明暗的终值归绑定（<c>MusicLyricLine.ActiveOpacity</c>）。这里只在真换句时补一段从另一档过来的过渡，
/// 播完把动画撤掉，露出绑定写好的本地值；不写本地值，所以列表重填、容器回收复用都不会凭空播一段。
/// 过渡途中再换句，从屏上此刻的值接上。
/// </para>
/// <para>
/// 应用或系统关掉界面动画、元素不在树上时不播，直接停在绑定值，滚动也改成一步到位。
/// 过渡只有 <see cref="FadeMilliseconds"/>，途中关掉开关不追停，下一次换句起就不再播。
/// </para>
/// </summary>
internal static class LyricMotion
{
    /// <summary>与播放页控件条显隐的过渡同一档时长。</summary>
    internal const int FadeMilliseconds = 220;

    private static readonly ConditionalWeakTable<UIElement, Storyboard> Fades = new();

    /// <summary>
    /// <paramref name="line"/> 的绑定已经写成 <paramref name="to"/>：从 <paramref name="from"/> 补一段过渡过去。
    /// 拿不到这一行（还没实现或已被回收）时什么也不做。
    /// </summary>
    internal static void Fade(UIElement? line, double from, double to)
    {
        if (line is null) return;
        if (Fades.TryGetValue(line, out var running))
        {
            // 上一段还没播完：从屏上此刻的值接上，不闪回另一档。
            from = line.Opacity;
            Fades.Remove(line);
            running.Stop();
        }
        if (!HomeMotion.AnimationsEnabled || line.XamlRoot is null || Math.Abs(from - to) < 0.001) return;

        var fade = new DoubleAnimation
        {
            From = from,
            To = to,
            Duration = new Duration(TimeSpan.FromMilliseconds(FadeMilliseconds)),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        Storyboard.SetTarget(fade, line);
        Storyboard.SetTargetProperty(fade, "Opacity");
        var board = new Storyboard();
        board.Children.Add(fade);
        board.Completed += (_, _) =>
        {
            if (!Fades.TryGetValue(line, out var current) || !ReferenceEquals(current, board)) return;
            Fades.Remove(line);
            board.Stop();
        };
        Fades.Add(line, board);
        try
        {
            board.Begin();
        }
        catch (Exception)
        {
            // 关闭窗口或离树时平台可能拒绝启动：撤掉这一段的记录，停在绑定值，下一次换句照常播。
            Fades.Remove(line);
        }
    }

    /// <summary>
    /// 把已经实现的 <paramref name="row"/> 送到 <paramref name="viewer"/> 的行首，落点与列表 ScrollIntoView 的
    /// Leading 对齐相同；开着动画时滑过去，关了一步到位。拿不到滚动容器、这一行或平台不接时返回 false，
    /// 由调用方交给 ScrollIntoView。
    /// </summary>
    internal static bool Glide(ScrollViewer? viewer, FrameworkElement? row)
    {
        if (viewer is null || row is null) return false;
        var top = row.TransformToVisual(viewer).TransformPoint(new Point(0, 0)).Y;
        var target = Math.Clamp(viewer.VerticalOffset + top, 0, viewer.ScrollableHeight);
        if (Math.Abs(target - viewer.VerticalOffset) < 0.5) return true;
        return viewer.ChangeView(null, target, null, disableAnimation: !HomeMotion.AnimationsEnabled);
    }
}
