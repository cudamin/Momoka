namespace Momoka.Shell;

/// <summary>原生动效诊断的实际屏幕标记读数；没有窗口、业务或平台动画替身。</summary>
internal sealed record MotionMarkerFrame(double AtMs, bool AfterDisable, bool Stable, int Left, int Top,
    int Right, int Bottom, int Pixels, double Green)
{
    internal bool Visible => Pixels > 0;
}

internal sealed record MotionCandidateDecision(string Outcome, string Reason, bool NativeIntermediate,
    bool DisableSettled, bool HistorySettled, bool FirstContentComparable);

internal readonly record struct MotionMarkerRegion(int Left, int Top, int Right, int Bottom);

internal sealed record MotionRouteFailure(string Route, string ExceptionType, string Message);

internal readonly record struct VolumeScreenReading(double Fraction, double Residual, double AudibleError, double MutedError,
    double AudibleInk, double MutedInk, int Contrast)
{
    // 投影仅表示实屏图形在两张静态端点之间的位置，不当成动画时钟或依赖属性。
    internal bool Intermediate => Fraction is > .06 and < .94 && Residual < .45;
    // 两端相反方向的高对比区域各自归一，防止只有来源淡出时投影经过中间值。
    internal bool Intact => Contrast >= 48 && Fraction is >= -.06 and <= 1.06 && Residual < .45
        && AudibleInk + MutedInk is >= .65 and <= 1.35;
    internal bool Mixed => Intermediate && Intact && AudibleInk >= .08 && MutedInk >= .08;
    internal bool CanTurn(bool reverse) => Mixed && (!reverse || Fraction >= .30);
    internal bool Near(bool muted) => (muted ? MutedError : AudibleError) <= .035;
}

// 仅在实屏轮切换旧保存值。切换前后的同一驱动必须保持活动，完整档还要继续收到渲染帧。
internal readonly record struct VolumePreferenceControl(bool Before, bool After, bool SameDriver, bool SameLevel,
    int BeforeCount, int AfterCount, long BeforeSettledAt, long AfterSettledAt)
{
    internal bool Continued(bool saved, string path, int finalCount) =>
        Before == saved && After == !saved && SameDriver && SameLevel && BeforeSettledAt == 0 && AfterSettledAt == 0
        && BeforeCount == AfterCount && (path switch
        {
            "Rendering" => BeforeCount > 0 && finalCount > AfterCount,
            "Storyboard" => BeforeCount == 0 && finalCount == 0,
            _ => false
        });
}

internal static class MotionProbeEvidence
{
    internal static VolumeScreenReading VolumeFrame(byte[] audible, byte[] muted, byte[] current)
    {
        if (audible.Length == 0 || audible.Length % 4 != 0 || audible.Length != muted.Length || audible.Length != current.Length)
            throw new ArgumentException("静音实屏裁切尺寸不一致");
        // 只用 BGRA 的三个颜色分量。屏幕 DC 的第四分量不参与判断。
        double dot = 0, full = 0, distance = 0, remaining = 0;
        double audibleInk = 0, mutedInk = 0, audibleSpan = 0, mutedSpan = 0;
        var contrast = 0;
        for (var index = 0; index < current.Length; index++)
        {
            if (index % 4 == 3) continue;
            var edge = muted[index] - audible[index];
            var value = current[index] - audible[index];
            // 同一通道相对裁切左上背景的对比度，不把有色背景本身算成前景。
            contrast = Math.Max(contrast, Math.Abs(current[index] - current[index % 4]));
            if (edge < -96)
            {
                audibleInk += edge * (edge - value);
                audibleSpan += edge * edge;
            }
            else if (edge > 96)
            {
                mutedInk += edge * value;
                mutedSpan += edge * edge;
            }
            dot += value * edge;
            full += edge * edge;
            distance += value * value;
            remaining += (edge - value) * (edge - value);
        }
        if (full < 3 * 8 * 48 * 48 || audibleSpan < 3 * 8 * 96 * 96 || mutedSpan < 3 * 8 * 96 * 96)
            throw new InvalidOperationException("有声与静音的实屏端点不可区分");
        var fraction = dot / full;
        return new(fraction, Math.Sqrt(Math.Max(0, distance / full - fraction * fraction)),
            Math.Sqrt(distance / full), Math.Sqrt(remaining / full), audibleInk / audibleSpan, mutedInk / mutedSpan, contrast);
    }

    internal static bool HasVolumeReturn(IReadOnlyList<(long At, long End, VolumeScreenReading Shape)> frames,
        long request, long applied)
    {
        if (request <= 0 || applied < request || !frames.Any(x => x.End <= request && x.Shape.Mixed)
            || frames.Any(x => x.End < x.At || !x.Shape.Intact || x.Shape.Fraction >= .965))
            return false;
        // 横跨 UIA 请求或回报的图不能作可信的峰值或回程。先见峰值，再见明确回落的双图形。
        var peak = frames.Where(x => x.End <= request || x.At >= applied).MaxBy(x => x.Shape.Fraction);
        return peak.Shape.Mixed && frames.Any(x => x.At >= applied && x.At >= peak.End
            && x.Shape.Mixed && x.Shape.Fraction < peak.Shape.Fraction - .015);
    }

    internal static bool VolumeRunMatches(string expected, string path, string? fallback, int renderingCount,
        bool started, long start, long command, long feedback, long applied, long settled, long observed) =>
        path is "Rendering" or "Storyboard" or "Static"
        && expected == path && fallback is null && started == (expected != "Static")
        && (path == "Rendering" ? renderingCount > 0 : renderingCount == 0)
        && start > 0 && start <= command && command <= feedback && feedback <= applied && applied <= observed
        && feedback <= settled && settled <= observed && (!started || applied <= settled);

    // 仅统计控件内比同进程空闲帧新增的前景。原生条要有一段连续颜色，静态三点要留出两个间隔。
    internal static (int LongestRun, bool ThreeDots, int MaxDelta, bool Visible) ProgressInk(byte[] idle, byte[] busy,
        int width, int height, MotionMarkerRegion area, double scale, bool still, byte red, byte green, byte blue)
    {
        if (width <= 0 || height <= 0 || (long)width * height * 4 != idle.Length || busy.Length != idle.Length
            || !double.IsFinite(scale) || scale <= 0 || area.Left < 0 || area.Right < area.Left || area.Right >= width
            || area.Top < 0 || area.Bottom < area.Top || area.Bottom >= height)
            throw new ArgumentException("进度条帧尺寸或取样区域无效");
        var center = (area.Left + area.Right + 1) * 0.5;
        var best = 0;
        var delta = 0;
        var dots = false;
        for (var y = area.Top; y <= area.Bottom; y++)
        {
            var run = 0;
            var left = 0;
            var middle = 0;
            var right = 0;
            var gap = false;
            for (var x = area.Left; x <= area.Right; x++)
            {
                var i = (y * width + x) * 4;
                var change = Math.Max(Math.Abs(busy[i] - idle[i]),
                    Math.Max(Math.Abs(busy[i + 1] - idle[i + 1]), Math.Abs(busy[i + 2] - idle[i + 2])));
                delta = Math.Max(delta, change);
                if (busy[i + 3] < 192 || Math.Abs(busy[i] - blue) > 40 || Math.Abs(busy[i + 1] - green) > 40
                    || Math.Abs(busy[i + 2] - red) > 40 || idle[i + 3] >= 64 && change < 48)
                {
                    run = 0;
                    continue;
                }
                best = Math.Max(best, ++run);
                // EgStillProgressBarTemplate 每点宽 4 DIP，间距 4 DIP。只认同一行的三个中心。
                var offset = (x + 0.5 - center) / scale;
                if (Math.Abs(offset + 8) <= 2) left++;
                if (Math.Abs(offset) <= 2) middle++;
                if (Math.Abs(offset - 8) <= 2) right++;
                if (Math.Abs(Math.Abs(offset) - 4) <= 0.6) gap = true;
            }
            dots |= !gap && Math.Min(left, Math.Min(middle, right)) >= Math.Max(2, Math.Floor(2 * scale));
        }
        return (best, dots, delta, still ? dots && best < 8 * scale : !dots && best >= 8 * scale);
    }

    internal static bool HasMarkerPair(IReadOnlyList<MotionMarkerFrame> samples) =>
        samples.Count >= 2 && samples[^2].AtMs >= 0 && samples[^1].AtMs > samples[^2].AtMs
        && double.IsFinite(samples[^1].AtMs) && SamePresentation(samples[^2], samples[^1]);

    internal static MotionMarkerRegion RepositionArea(MotionMarkerFrame first, double step, int width, int height)
    {
        if (!first.Stable || !first.Visible || !double.IsFinite(step) || step <= 0 || first.Top < step
            || first.Left < 0 || first.Right < first.Left || first.Right >= width || first.Bottom < first.Top || first.Bottom >= height)
            throw new ArgumentException("待播补位的起始标记或目标超出客户区");
        const int margin = 12;
        return new(Math.Max(0, first.Left - margin), Math.Max(0, first.Top - (int)Math.Ceiling(step) - margin),
            Math.Min(width - 1, first.Right + margin), Math.Min(height - 1, first.Bottom + margin));
    }

    internal static bool MutePairInFlight(double surface, double panel) =>
        surface is > 0 and < 1 && panel is > 0 and < 1 && Math.Abs(surface - panel) < 0.35;

    /// <summary>路由串行运行，失败仍保留并继续下一路；全部完成后汇总拒绝，不能吞成通过。</summary>
    internal static async Task RunRoutesAsync(IEnumerable<string> routes,
        Func<string, Task> sample)
    {
        var failures = new List<MotionRouteFailure>();
        foreach (var route in routes)
        {
            try { await sample(route); }
            catch (Exception error) { failures.Add(new(route, error.GetType().Name, error.Message)); }
        }
        if (failures.Count > 0) throw new InvalidOperationException("原生候选检查失败：" + string.Join("；",
            failures.Select(value => value.Route + "：" + value.ExceptionType + "：" + value.Message)));
    }

    internal static MotionMarkerFrame Read(byte[] bgra, int width, int height, bool stable, double atMs, bool afterDisable,
        MotionMarkerRegion? region = null)
    {
        ArgumentNullException.ThrowIfNull(bgra);
        if (width <= 0 || height <= 0 || (long)width * height * 4 != bgra.Length
            || !double.IsFinite(atMs) || atMs < 0)
            throw new ArgumentException("实际帧尺寸或时间无效");
        var area = region ?? new MotionMarkerRegion(0, 0, width - 1, height - 1);
        if (area.Left < 0 || area.Top < 0 || area.Right >= width || area.Bottom >= height
            || area.Right < area.Left || area.Bottom < area.Top)
            throw new ArgumentException("实际帧标记区域无效");
        var left = width;
        var top = height;
        var right = -1;
        var bottom = -1;
        var pixels = 0;
        long green = 0;
        for (var y = area.Top; y <= area.Bottom; y++)
            for (var x = area.Left; x <= area.Right; x++)
            {
                var index = (y * width + x) * 4;
                var g = bgra[index + 1];
                if (g < 80 || g < bgra[index] + 60 || g < bgra[index + 2] + 60) continue;
                left = Math.Min(left, x);
                top = Math.Min(top, y);
                right = Math.Max(right, x);
                bottom = Math.Max(bottom, y);
                pixels++;
                green += g;
            }
        return new(atMs, afterDisable, stable, left, top, right, bottom, pixels, pixels == 0 ? 0 : (double)green / pixels);
    }

    internal static MotionMarkerFrame ReadCrop(byte[] bgra, int width, int height, bool stable, double atMs,
        bool afterDisable, MotionCaptureBounds bounds)
    {
        if (width != bounds.Width || height != bounds.Height)
            throw new ArgumentException("动效真实裁切帧与采屏区域尺寸不一致");
        var read = Read(bgra, width, height, stable, atMs, afterDisable);
        // PNG contains only the actual screen ROI. Compare every trial in original client pixels,
        // including the full-client invisible sentinel, so cropping cannot relax the +/-1 judgement.
        return read.Visible ? read with
        {
            Left = read.Left + bounds.Area.Left,
            Top = read.Top + bounds.Area.Top,
            Right = read.Right + bounds.Area.Left,
            Bottom = read.Bottom + bounds.Area.Top
        } : read with { Left = bounds.ClientWidth, Top = bounds.ClientHeight };
    }

    internal static bool SamePresentation(MotionMarkerFrame sample, MotionMarkerFrame settled) =>
        sample.Stable && settled.Stable && sample.Visible && settled.Visible
        && Math.Abs(sample.Left - settled.Left) <= 1 && Math.Abs(sample.Top - settled.Top) <= 1
        && Math.Abs(sample.Right - settled.Right) <= 1 && Math.Abs(sample.Bottom - settled.Bottom) <= 1
        && Math.Abs(sample.Green - settled.Green) <= 5
        && Math.Abs(sample.Pixels - settled.Pixels) <= Math.Max(8, settled.Pixels * 0.03);

    internal static MotionCandidateDecision Evaluate(IReadOnlyList<MotionMarkerFrame> baseline,
        IReadOnlyList<MotionMarkerFrame> native, IReadOnlyList<MotionMarkerFrame> disabled,
        IReadOnlyList<MotionMarkerFrame> history, MotionDisableDispatchRead? disableDispatch = null)
    {
        if (new[] { baseline, native, disabled, history }.Any(frames => frames.Count < 3
            || frames.Any(frame => !frame.Stable || !double.IsFinite(frame.AtMs) || frame.AtMs < 0)
            || frames.Zip(frames.Skip(1)).Any(pair => pair.First.AtMs > pair.Second.AtMs)
            || !frames[^1].Visible))
            return new("inconclusive", "missing-or-unstable-presented-frames", false, false, false, false);
        var baselineFinal = baseline[^1];
        if (!baseline.TakeLast(3).All(frame => SamePresentation(frame, baselineFinal)))
            return new("inconclusive", "baseline-not-settled", false, false, false, false);
        if (new[] { native, disabled, history }.Any(frames => !SamePresentation(frames[^1], baselineFinal)))
            return new("retained", "candidate-final-presentation-differs-from-control", false, false, false, false);
        var intermediate = native.Any(frame => frame.Visible && !SamePresentation(frame, native[^1]));
        var afterDisable = disabled.Where(frame => frame.AfterDisable).Take(3).ToArray();
        var disableSettled = afterDisable.Length == 3 && afterDisable.All(frame => SamePresentation(frame, baselineFinal));
        var historySettled = history.Take(3).All(frame => SamePresentation(frame, baselineFinal));
        var firstBaseline = baseline.First(frame => frame.Visible).AtMs;
        var firstNative = native.First(frame => frame.Visible).AtMs;
        var comparable = firstNative <= firstBaseline + 50;
        if (!intermediate)
            return new("inconclusive", "native-intermediate-not-observed", false, disableSettled, historySettled, comparable);
        if (!disabled.Any(frame => !frame.AfterDisable && frame.Visible && !SamePresentation(frame, baselineFinal)))
            return new("inconclusive", "disable-before-native-start-not-proved", true, disableSettled, historySettled, comparable);
        // UI队列卡住时仍有真实后台帧：不能把排队时刻当作已关闭，再用迟到的末态洗绿。
        // 三次捕获不是DWM帧号；这里只拒绝关闭请求之后连续三次实屏仍未实际执行的响应延迟。
        if (disableDispatch?.RequestedAtMs is { } requested
            && (disableDispatch.AppliedAtMs is null
                || disabled.Count(frame => frame.AtMs > requested && !frame.AfterDisable) >= 3))
            return new("retained", "in-flight-disable-dispatch-delayed-over-next-three-captures", true,
                false, historySettled, comparable);
        if (!disableSettled)
            return new("retained", "in-flight-transition-did-not-settle-on-next-presented-frames", true, false, historySettled, comparable);
        if (!historySettled)
            return new("retained", "history-replayed-or-delayed-after-animation-disabled", true, true, false, comparable);
        if (!comparable)
            return new("retained", "first-marker-content-delayed-over-control", true, true, true, false);
        return new("candidate-only", "app-preference-and-history-checked-system-change-still-required", true, true, true, true);
    }
}
