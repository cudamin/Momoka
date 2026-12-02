using Momoka.Playback;

namespace Momoka.Infrastructure;

/// <summary>
/// Which monitor a window opens on, and where in it. 自检和实屏探针驱动的是真窗口：它会全屏、会拖框、会把画出来的
/// 像素读回来，跑的那一阵总要占住一块屏。占哪块由用户定 —— 2026-12-02 起一律占<b>主屏</b>：本机的第二块屏是
/// 1080×1920 竖屏，1240 DIP 的宽窗用例在它上面会被裁掉右边，裁掉的截图不能当证据。
/// <para>
/// Here rather than in the shell because every case worth being sure of is one this machine is not: a single
/// monitor, a screen narrower than the window's default width, a work area that does not start at the origin.
/// The shell's part is two <c>SetWindowPos</c> calls around these two answers.
/// </para>
/// </summary>
public static class ScreenPlacement
{
    /// <summary>
    /// 将一条窗口尺寸从 DIP 换成物理像素并限制在当前工作区内。
    /// 小工作区优先于页面下限，否则高 DPI 下整个窗口会越出屏幕，标题栏也可能无法操作。
    /// </summary>
    public static int FitAxis(int logical, int minimum, int available, double scale, int inset = 48)
    {
        if (available <= 0) return 0;
        if (!double.IsFinite(scale) || scale <= 0) scale = 1;

        int Pixels(int value) => (int)Math.Min(int.MaxValue, Math.Round(Math.Max(0, value) * scale));
        var floor = Math.Min(available, Pixels(minimum));
        var ceiling = Math.Max(floor, available - Math.Min(available, Pixels(inset)));
        return Math.Clamp(Pixels(logical), floor, ceiling);
    }

    /// <summary>Leave the placement to Windows, which is what every ordinary launch wants.</summary>
    public const int WhereverWindows = 0;

    /// <summary>
    /// Any screen except the main one, and <see cref="WhereverWindows"/>'s behaviour on a machine that has
    /// only the one. Kept for callers that deliberately want the smaller screen; 自检与探针的默认值是
    /// <see cref="Primary"/>。
    /// </summary>
    public const int NotThePrimary = -1;

    /// <summary>
    /// The main screen — the one Windows marks <c>IsPrimary</c>, whatever position it happens to hold in the
    /// enumeration. What a self-check or probe run asks for: 「以后测试在主屏运行」 (2026-12-02 用户令).
    /// <para>
    /// 用标记而不是序号：本机上主屏正好排第一，但那是枚举顺序的巧合，不是契约。命令行写法是
    /// <c>--screen=-2</c>（负数要带等号，否则会被当成另一个开关）。
    /// </para>
    /// </summary>
    public const int Primary = -2;

    /// <summary>
    /// Which of the screens to open on, as an index into <paramref name="primary"/>, or −1 for 「leave it
    /// where Windows put it」.
    /// </summary>
    /// <param name="request">
    /// 1-based in the order the OS enumerates screens, <see cref="Primary"/>, <see cref="NotThePrimary"/>, or
    /// <see cref="WhereverWindows"/>. An index past the last screen reads as
    /// <see cref="WhereverWindows"/> rather than as the nearest one: 「--screen 3」 on a two-monitor desktop
    /// is a mistake, and quietly choosing a different screen than the one asked for hides it.
    /// </param>
    /// <param name="primary">Whether each screen, in that same order, is the main one.</param>
    public static int Choose(int request, IReadOnlyList<bool> primary)
    {
        if (primary.Count == 0) return -1;

        if (request == Primary)
        {
            for (var screen = 0; screen < primary.Count; screen++)
                if (primary[screen]) return screen;

            // 没有一块自称主屏：交给系统摆，而不是猜第一块。
            return -1;
        }

        if (request == NotThePrimary)
        {
            for (var screen = 0; screen < primary.Count; screen++)
                if (!primary[screen]) return screen;

            // Nothing but the main screen, which is a laptop with nothing plugged in. 「Not the primary」
            // has to mean 「then never mind」 there rather than 「screen 1」, or the flag would move the
            // window on a machine where there is nowhere else for it to go.
            return -1;
        }

        return request >= 1 && request <= primary.Count ? request - 1 : -1;
    }

    /// <summary>
    /// A window of <paramref name="width"/>×<paramref name="height"/> centred in <paramref name="work"/> and
    /// never larger than it, or an empty rectangle when there is nothing to place or nowhere to put it.
    /// <para>
    /// The clamp is not defensive tidying. The second screen on the machine this was written for is a
    /// portrait 1080×1920, where the default 1280 wide hangs over the edge of the desktop — and pixels
    /// outside the desktop cannot be read back, which is exactly what the self-check does with them.
    /// </para>
    /// </summary>
    public static WindowBounds Centre(WindowBounds work, int width, int height)
    {
        if (work.Width <= 0 || work.Height <= 0 || width <= 0 || height <= 0) return default;

        var fittedWidth = Math.Min(width, work.Width);
        var fittedHeight = Math.Min(height, work.Height);

        var left = work.Left + ((work.Width - fittedWidth) / 2);
        var top = work.Top + ((work.Height - fittedHeight) / 2);

        return new WindowBounds(left, top, left + fittedWidth, top + fittedHeight);
    }

    /// <summary>
    /// Where a window last left at <paramref name="saved"/> should open now, given the work areas of the
    /// screens attached at this moment. <c>default</c> — an empty rectangle — means 「nothing usable was
    /// recorded」 and is the caller's cue to fall back to its own centred default.
    /// <para>
    /// The desktop is not the one the size was written on. A monitor gets unplugged, a laptop comes back
    /// from a dock, a screen changes resolution — and a window restored verbatim onto a desktop that no
    /// longer has those pixels is a window with no visible title bar, which cannot be moved or closed by
    /// hand. So the saved rectangle is placed on the screen it overlaps most, clamped to fit that screen,
    /// and shifted until all of it is inside.
    /// </para>
    /// <para>
    /// When it overlaps nothing at all the size is still honoured and only the position is given up: the
    /// window is centred on <paramref name="screens"/>[0]. Keeping the size is the point — 「the monitor I
    /// had it on is gone」 is not a reason to also forget how big the user made it.
    /// </para>
    /// </summary>
    /// <param name="saved">The bounds recorded last time, in desktop coordinates. Empty when none were.</param>
    /// <param name="screens">Every attached screen's work area. The first is where a homeless window lands.</param>
    /// <param name="minimumWidth">The window's own floor, itself clamped to the screen: a 900-wide minimum
    /// cannot be honoured on an 800-wide screen, and obeying it there would push the frame off the edge.</param>
    /// <param name="minimumHeight">Likewise for the height.</param>
    public static WindowBounds Restore(
        WindowBounds saved,
        IReadOnlyList<WindowBounds> screens,
        int minimumWidth = 0,
        int minimumHeight = 0)
    {
        if (saved.Width <= 0 || saved.Height <= 0 || screens.Count == 0) return default;

        var seat = screens[0];
        var most = 0L;
        foreach (var screen in screens)
        {
            if (screen.Width <= 0 || screen.Height <= 0) continue;

            var shared = Overlap(saved, screen);
            if (shared <= most) continue;

            most = shared;
            seat = screen;
        }

        if (seat.Width <= 0 || seat.Height <= 0) return default;

        var width = Math.Clamp(saved.Width, Math.Min(minimumWidth, seat.Width), seat.Width);
        var height = Math.Clamp(saved.Height, Math.Min(minimumHeight, seat.Height), seat.Height);

        // most == 0: the screen it was on is not here any more, so the position is meaningless and only
        // the size survives. Otherwise keep the corner the user left it at, pulled inside this screen.
        var left = most > 0
            ? Math.Clamp(saved.Left, seat.Left, seat.Right - width)
            : seat.Left + ((seat.Width - width) / 2);

        var top = most > 0
            ? Math.Clamp(saved.Top, seat.Top, seat.Bottom - height)
            : seat.Top + ((seat.Height - height) / 2);

        return new WindowBounds(left, top, left + width, top + height);
    }

    /// <summary>How many pixels the two rectangles share. 0 when they do not touch.</summary>
    private static long Overlap(WindowBounds left, WindowBounds right)
    {
        var width = Math.Min(left.Right, right.Right) - Math.Max(left.Left, right.Left);
        var height = Math.Min(left.Bottom, right.Bottom) - Math.Max(left.Top, right.Top);

        return width > 0 && height > 0 ? (long)width * height : 0;
    }
}
