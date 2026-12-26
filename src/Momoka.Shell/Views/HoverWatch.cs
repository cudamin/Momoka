using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Windows.Foundation;

namespace Momoka.Shell.Views;

/// <summary>
/// 指针移出窗口时，WinUI 可能只上报最后一个窗内坐标。只要还有操作层显示，
/// 就每 100ms 复核一次物理光标。卡片和外层货架可同时悬停，分别按自己的命中区域判断。
/// </summary>
/// <param name="target">控件内部的命中根节点，避免外层容器拉伸后把空白也算进去。</param>
/// <param name="reveal">进入时显示，事件离开、轮询确认移出或容器回收时收起。</param>
/// <param name="viewport">复用封面的滚动监听，排除压在固定页头或货架边缘下的部分。</param>
internal sealed class HoverWatch(FrameworkElement target, Action<bool> reveal, PreviewScrollWatch? viewport = null)
{
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(100);
    private static readonly List<HoverWatch> Watching = [];

    private static DispatcherQueueTimer? _timer;

    // 货架在静止指针下扩展时可能没有进入事件，逐次移动补报也只登记一次。
    public void Enter()
    {
        if (Watching.Contains(this)) return;

        Watching.Add(this);
        Start();
        reveal(true);
    }

    public void Leave()
    {
        Watching.Remove(this);
        if (Watching.Count == 0) _timer?.Stop();

        reveal(false);
    }

    /// <summary>自检用同一份命中边界核对中心点和矩形外的点。</summary>
    internal bool Probe()
    {
        if (!PhysicalCursorHit.TryReadBounds(target, out var bounds)) return false;

        var centre = new Point(bounds.X + (bounds.Width / 2), bounds.Y + (bounds.Height / 2));
        var beyond = new Point(centre.X + bounds.Width, centre.Y + bounds.Height);

        return bounds.Contains(centre) && !bounds.Contains(beyond);
    }

    private static void Start()
    {
        if (_timer is null)
        {
            _timer = DispatcherQueue.GetForCurrentThread()?.CreateTimer();
            if (_timer is null) return;

            _timer.Interval = Interval;
            _timer.Tick += OnTick;
        }

        if (!_timer.IsRunning) _timer.Start();
    }

    private static void OnTick(DispatcherQueueTimer sender, object args)
    {
        if (Watching.Count == 0)
        {
            sender.Stop();
            return;
        }

        // Leave 会从监听列表移除当前项。
        foreach (var watch in Watching.ToArray())
        {
            if (!watch.CursorOnTarget()) watch.Leave();
        }
    }

    private bool CursorOnTarget()
    {
        // 已回收的容器直接收起。
        if (target.XamlRoot is not { Content: UIElement } root) return false;
        if (target.ActualWidth <= 0 || target.ActualHeight <= 0) return false;

        // 有菜单开着就先不收。更多那颗按钮的菜单弹在卡片外面，指针一进菜单就已经不在卡片上了，而把按钮从
        // 它自己弹出来的菜单底下撤掉，看着像是点歪了。工具提示不算：它是指针停在按钮上才有的，指针本来就
        // 还在卡片上，而它一开就停表反倒会让真正的离开又没人管。
        if (MenuOpen(root)) return true;

        // 读不到几何或光标时按「还在」处理；只有确实量到且不在目标上才收起。
        return !PhysicalCursorHit.TryRead(target, out var over, out _, viewport) || over;
    }

    private static bool MenuOpen(XamlRoot root)
    {
        foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(root))
        {
            if (popup.Child is not (ToolTip or CardPreview)) return true;
        }

        return false;
    }
}
