namespace Momoka.Infrastructure;

/// <summary>A window rectangle in screen pixels, in <c>RECT</c>'s own field order.</summary>
public readonly record struct WindowBounds(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;

    public int Height => Bottom - Top;
}
