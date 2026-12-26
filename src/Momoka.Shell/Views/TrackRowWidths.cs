namespace Momoka.Shell.Views;

/// <summary>两条轨道自然宽并排。长的一侧可用短侧让出的空间，双长时平分剩余宽度。</summary>
internal static class TrackRowWidths
{
    internal const double Gap = 14;

    internal static (double Audio, double Subtitle) Fit(double width, double audio, double subtitle)
    {
        var room = Math.Max(0, width - Gap);
        var half = Math.Floor(room / 2);
        return (Math.Max(half, room - subtitle), Math.Max(room - half, room - audio));
    }
}
