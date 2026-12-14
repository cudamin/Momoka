namespace Momoka.Shell.Views;

/// <summary>每次切换从上一帧的进度出发，按剩余距离缩短时长。</summary>
internal readonly record struct GlyphTransition(double From, double Target, double Milliseconds)
{
    internal static GlyphTransition Start(double from, double target, bool isTransport, bool animationsEnabled)
    {
        var distance = Math.Abs(target - from);
        var duration = animationsEnabled && distance >= 0.001 ? (isTransport ? 180 : 150) * distance : 0;
        return new(from, target, duration);
    }

    internal double At(double elapsedMilliseconds)
    {
        if (elapsedMilliseconds >= Milliseconds) return Target;
        var fraction = elapsedMilliseconds / Milliseconds;
        return From + (Target - From) * fraction * fraction * (3 - 2 * fraction);
    }

    internal static (double Audible, double Silent) VolumeOpacities(double progress) => (1 - progress, progress);
}

/// <summary>One closed four-vertex half of the solid transport glyph.</summary>
internal readonly record struct GlyphQuad(GlyphPoint A, GlyphPoint B, GlyphPoint C, GlyphPoint D);

/// <summary>A point in the transport glyph's 20-by-20 design space.</summary>
internal readonly record struct GlyphPoint(double X, double Y);

/// <summary>The two filled halves used to continuously morph pause bars into a play triangle.</summary>
internal readonly record struct TransportGlyphFrame(GlyphQuad Left, GlyphQuad Right);

/// <summary>
/// Geometry interpolation for the pause/play icon. Each icon is two closed, filled quadrilaterals with a stable
/// vertex correspondence, so every intermediate frame is actual shape motion rather than a cross-fade.
/// </summary>
internal static class TransportGlyphShape
{
    internal const double Extent = 20;

    private static readonly TransportGlyphFrame Paused = new(
        new(new(4, 2), new(8.5, 2), new(8.5, 18), new(4, 18)),
        new(new(11.5, 2), new(16, 2), new(16, 18), new(11.5, 18)));

    private static readonly TransportGlyphFrame Playing = new(
        new(new(4, 2), new(10.5, 6), new(10.5, 14), new(4, 18)),
        new(new(10.5, 6), new(17, 10), new(17, 10), new(10.5, 14)));

    /// <summary>0 is the two pause bars; 1 is the solid right-pointing play triangle.</summary>
    internal static TransportGlyphFrame At(double progress)
    {
        var amount = double.IsFinite(progress) ? Math.Clamp(progress, 0, 1) : 0;
        return new(Interpolate(Paused.Left, Playing.Left, amount),
            Interpolate(Paused.Right, Playing.Right, amount));
    }

    private static GlyphQuad Interpolate(GlyphQuad from, GlyphQuad to, double amount) => new(
        Lerp(from.A, to.A, amount), Lerp(from.B, to.B, amount),
        Lerp(from.C, to.C, amount), Lerp(from.D, to.D, amount));

    private static GlyphPoint Lerp(GlyphPoint from, GlyphPoint to, double amount) => new(
        from.X + (to.X - from.X) * amount,
        from.Y + (to.Y - from.Y) * amount);
}
