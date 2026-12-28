namespace Momoka.Shell;

/// <summary>同一次横幅展示的事件时间，单位为毫秒。关动画时 Closed 可以在 Tick 处理器返回前发生。</summary>
internal sealed class UpdateFocusProbeEvidence
{
    public double Got { get; private set; } = -1;
    public double Lost { get; private set; } = -1;
    public double Tick { get; private set; } = -1;
    public double Closed { get; private set; } = -1;
    public bool Automatic { get; private set; }
    public int Count { get; private set; }

    internal void Focus(double ms) { Count++; Got = ms; }
    internal void Blur(double ms) { Count++; Lost = ms; }
    internal void Fire(double ms) { Count++; Tick = ms; }
    internal void Close(double ms, bool automatic) { Count++; Closed = ms; Automatic = automatic; }

    internal void Validate()
    {
        var restart = Math.Min(Tick, Closed) - Lost;
        if (!(Count == 4 && Got >= 0 && Lost - Got > 6000 && restart is >= 6000 and <= 8500
            && Automatic && Math.Abs(Tick - Closed) <= 1000))
            throw new InvalidOperationException($"更新横幅计时异常，事件 {Count} 次，聚焦 {Lost - Got:F1} 毫秒，离焦后 {restart:F1} 毫秒，自动关闭 {Automatic}");
    }
}
