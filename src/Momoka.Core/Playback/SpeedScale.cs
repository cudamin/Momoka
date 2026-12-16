namespace Momoka.Playback;

/// <summary>横向倍速尺。与内置 uosc 的 elements/Speed.lua 使用相同的默认步距与取整方向。</summary>
public static class SpeedScale
{
    public const int TickCount = 11;
    public const double Step = 0.1;
    public const double Minimum = 0.1;
    public const double Maximum = 20;

    public static double Shift(double start, double steps) =>
        Math.Round(Math.Clamp(start + steps * Step, Minimum, Maximum), 6);

    // 只对位移取整。按下时即使是 1.25× 也要原样保留，连续位置负责带动刻度。
    public static (double Center, double Speed) Drag(double start, double distance, double width)
    {
        if (width <= 0 || !double.IsFinite(width) || !double.IsFinite(distance)) return (start, start);
        var steps = -distance / (width / TickCount);
        var whole = Math.CopySign(Math.Floor(Math.Abs(steps) + 0.5 + 1e-9), steps);
        return (Shift(start, steps), Shift(start, whole));
    }

    public static (int Notch, double X, double Opacity) Tick(double center, int index, double width)
    {
        var position = center * 10;
        var notch = (int)Math.Floor(position + 0.5) + index - TickCount / 2;
        var offset = (notch - position) / TickCount;
        return (notch, width * (0.5 + offset), Math.Clamp(1.2 - 2 * Math.Abs(offset), 0, 1));
    }
}
