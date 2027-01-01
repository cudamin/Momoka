namespace Momoka.Shell;

internal readonly record struct PosterContinuityFrame(double StartMs, double EndMs, int Left, int Top,
    int Right, int Bottom, int Pixels, bool Stable = true);

internal readonly record struct PosterContinuityBounds(int Left, int Top, int Right, int Bottom);

internal sealed record PosterContinuityDecision(string Outcome, string Reason, int Frames,
    int IntermediateFrames, int BlankFrames, double MaxGapMs);

/// <summary>检查同一实屏标记的有效采样；通过只表示这些采样未观测缺图，不代表穷尽 DWM 呈现帧。</summary>
internal static class ConnectedPosterContinuity
{
    internal static string? SelectRoundTrip(string? requested, bool captureScreen)
    {
        if (!captureScreen || string.IsNullOrEmpty(requested)) return null;
        return requested is "home-0" or "home-1" or "home-2" or "library-0" or "library-1" or "library-2"
            ? requested : throw new ArgumentException("封面采屏案例须为 home-0 至 home-2 或 library-0 至 library-2", nameof(requested));
    }

    internal static bool RequireAnimationEnabled(bool full, bool hasPoster, bool animationEnabled)
    {
        if (full && hasPoster && !animationEnabled)
            throw new InvalidOperationException("无法验证完整封面动画：系统当前关闭动画，不能用普通导航回退代替连续性验收。");
        return hasPoster && animationEnabled;
    }

    internal static PosterContinuityBounds ProjectMarker(double left, double top, double width, double height,
        double raster, int imageWidth = 260, int imageHeight = 375)
    {
        var missing = new PosterContinuityBounds(0, 0, -1, -1);
        if (!double.IsFinite(left) || !double.IsFinite(top) || !double.IsFinite(width) || !double.IsFinite(height)
            || !double.IsFinite(raster) || left < 0 || top < 0 || width <= 0 || height <= 0 || raster <= 0
            || imageWidth < 6 || imageHeight <= 0)
            return missing;
        // 标记图左侧六分之一为红条。UniformToFill 按较大轴缩放，再从表面中心裁剪。
        var scale = Math.Max(width / imageWidth, height / imageHeight);
        var horizontalCrop = (width - imageWidth * scale) / 2;
        var markerRight = Math.Min(width, horizontalCrop + imageWidth / 6 * scale);
        var markerLeft = Math.Max(0, horizontalCrop);
        if (markerRight <= markerLeft) return missing;
        var pixelLeft = Math.Floor((left + markerLeft) * raster);
        var pixelTop = Math.Floor(top * raster);
        var pixelRight = Math.Ceiling((left + markerRight) * raster) - 1;
        var pixelBottom = Math.Ceiling((top + height) * raster) - 1;
        if (!double.IsFinite(pixelLeft) || !double.IsFinite(pixelTop) || !double.IsFinite(pixelRight)
            || !double.IsFinite(pixelBottom) || pixelRight > int.MaxValue || pixelBottom > int.MaxValue)
            return missing;
        return new((int)pixelLeft, (int)pixelTop, (int)pixelRight, (int)pixelBottom);
    }

    internal static PosterContinuityDecision Evaluate(IReadOnlyList<PosterContinuityFrame> frames,
        PosterContinuityBounds source, PosterContinuityBounds target, double invokeAtMs, double settledAtMs,
        double maxFrameGapMs = 25, int minimumPixels = 16, int positionTolerance = 4)
    {
        ArgumentNullException.ThrowIfNull(frames);
        var maxGap = 0d;
        var blanks = 0;
        var intermediate = 0;
        PosterContinuityDecision Result(string outcome, string reason) =>
            new(outcome, reason, frames.Count, intermediate, blanks, maxGap);

        if (frames.Count < 3 || !Valid(source) || !Valid(target)
            || !double.IsFinite(invokeAtMs) || !double.IsFinite(settledAtMs) || invokeAtMs < 0 || settledAtMs <= invokeAtMs
            || !double.IsFinite(maxFrameGapMs) || maxFrameGapMs <= 0 || minimumPixels <= 0 || positionTolerance < 0
            || Near(source, target, positionTolerance))
            return Result("unverified", "invalid-observation-window-or-endpoints");

        var minimumWidth = Math.Min(Width(source), Width(target));
        var minimumHeight = Math.Min(Height(source), Height(target));
        var minimumArea = Math.Min(Width(source) * Height(source), Width(target) * Height(target));
        var maximumWidth = Math.Max(Width(source), Width(target));
        var maximumHeight = Math.Max(Height(source), Height(target));
        // Gravity 会在两端联合矩形外下探；按端点尺寸给有限弧线余量，而不是把路径限定为直线。
        var arcMargin = Math.Max(maximumWidth, maximumHeight) * 0.25 + positionTolerance;
        for (var index = 0; index < frames.Count; index++)
        {
            var frame = frames[index];
            if (!double.IsFinite(frame.StartMs) || !double.IsFinite(frame.EndMs) || frame.StartMs < 0
                || frame.EndMs < frame.StartMs || !frame.Stable || frame.Pixels < 0
                || index > 0 && (frame.StartMs <= frames[index - 1].StartMs || frame.StartMs < frames[index - 1].EndMs))
                return Result("unverified", "invalid-or-unstable-capture");
            maxGap = Math.Max(maxGap, frame.EndMs - frame.StartMs);
            if (index > 0) maxGap = Math.Max(maxGap, frame.StartMs - frames[index - 1].StartMs);
            if (frame.Pixels < minimumPixels) { blanks++; continue; }
            var bounds = Bounds(frame);
            if (!Valid(bounds) || frame.Pixels > Width(bounds) * Height(bounds))
                return Result("unverified", "invalid-marker-reading");
            // 完整红条的宽高、面积和填充率应接近单图；残片、稀疏噪点、双端点联合框都不作连续性证据。
            var area = Width(bounds) * Height(bounds);
            if (Width(bounds) < minimumWidth * 0.75 || Height(bounds) < minimumHeight * 0.75
                || Width(bounds) > maximumWidth + 2d * positionTolerance
                || Height(bounds) > maximumHeight + 2d * positionTolerance
                || area < minimumArea * 0.6 || frame.Pixels < minimumArea * 0.5 || frame.Pixels < area * 0.5
                || bounds.Left < Math.Min(source.Left, target.Left) - arcMargin
                || bounds.Top < Math.Min(source.Top, target.Top) - arcMargin
                || bounds.Right > Math.Max(source.Right, target.Right) + arcMargin
                || bounds.Bottom > Math.Max(source.Bottom, target.Bottom) + arcMargin)
                return Result("unverified", "marker-outside-single-poster-envelope");
            if (frame.StartMs >= invokeAtMs && frame.EndMs <= settledAtMs
                && !Near(bounds, source, positionTolerance) && !Near(bounds, target, positionTolerance)) intermediate++;
        }
        if (blanks > 0) return Result("failed", "marker-missing-in-captured-frame");
        if (maxGap > maxFrameGapMs) return Result("unverified", "capture-gap-exceeds-limit");
        // 跨过动作边界的捕获不能充当边界之前或之后的实证。落位边界可覆盖高清图接替后的观察期。
        var before = frames.Where(frame => frame.EndMs < invokeAtMs).ToArray();
        var after = frames.Where(frame => frame.StartMs >= settledAtMs).ToArray();
        if (before.Length == 0 || after.Length == 0
            || before.Any(frame => !Near(Bounds(frame), source, positionTolerance))
            || after.Any(frame => !Near(Bounds(frame), target, positionTolerance)))
            return Result("unverified", "source-or-target-boundary-not-observed");
        if (intermediate == 0) return Result("unverified", "intermediate-position-not-observed");
        return Result("passed", "sampled-marker-continuous");
    }

    // Direct 和等进度的自定义前进没有重力弧。投影到两端连线检出反向、越界，再查最后一跳。
    internal static PosterContinuityDecision EvaluateDirect(IReadOnlyList<PosterContinuityFrame> frames,
        PosterContinuityBounds source, PosterContinuityBounds target, double invokeAtMs, double settledAtMs, int tolerance = 4)
    {
        var result = Evaluate(frames, source, target, invokeAtMs, settledAtMs, positionTolerance: tolerance);
        if (result.Outcome != "passed") return result;
        var dx = target.Left - (double)source.Left;
        var dy = target.Top - (double)source.Top;
        var length = Math.Sqrt(dx * dx + dy * dy);
        if (length <= 2 * tolerance) return result with { Outcome = "unverified", Reason = "short-projected-travel" };
        var furthest = 0d;
        var near = false;
        foreach (var frame in frames)
        {
            var x = frame.Left - (double)source.Left;
            var y = frame.Top - (double)source.Top;
            var along = (x * dx + y * dy) / length;
            if (along > length + tolerance || Math.Abs(x * dy - y * dx) / length > 2 * tolerance)
                return result with { Outcome = "failed", Reason = "landing-overshoot" };
            if (along < furthest - tolerance) return result with { Outcome = "failed", Reason = "landing-reversed" };
            if (!near && Near(Bounds(frame), target, tolerance) && length - furthest > Math.Max(3 * tolerance, length / 4))
                return result with { Outcome = "failed", Reason = "landing-jump" };
            near |= Near(Bounds(frame), target, tolerance);
            furthest = Math.Max(furthest, along);
        }
        return result;
    }

    private static PosterContinuityBounds Bounds(PosterContinuityFrame frame) =>
        new(frame.Left, frame.Top, frame.Right, frame.Bottom);
    private static bool Valid(PosterContinuityBounds bounds) =>
        bounds.Left >= 0 && bounds.Top >= 0 && bounds.Right >= bounds.Left && bounds.Bottom >= bounds.Top;
    private static double Width(PosterContinuityBounds bounds) => bounds.Right - (double)bounds.Left + 1;
    private static double Height(PosterContinuityBounds bounds) => bounds.Bottom - (double)bounds.Top + 1;
    private static bool Near(PosterContinuityBounds current, PosterContinuityBounds expected, int tolerance) =>
        Math.Abs(current.Left - (double)expected.Left) <= tolerance && Math.Abs(current.Top - (double)expected.Top) <= tolerance
        && Math.Abs(current.Right - (double)expected.Right) <= tolerance && Math.Abs(current.Bottom - (double)expected.Bottom) <= tolerance;
}
