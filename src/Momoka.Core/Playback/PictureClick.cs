namespace Momoka.Playback;

/// <summary>鼠标按下的输入时刻与屏幕像素坐标。用系统双击设置比较激活窗口的两次画面轻点。</summary>
internal readonly record struct PictureClick(ulong TimestampMicroseconds, int X, int Y)
{
    public bool Matches(PictureClick second, uint milliseconds, int width, int height) =>
        second.TimestampMicroseconds >= TimestampMicroseconds
        && second.TimestampMicroseconds - TimestampMicroseconds <= milliseconds * 1000UL
        && Math.Abs((long)second.X - X) * 2 < width
        && Math.Abs((long)second.Y - Y) * 2 < height;
}
