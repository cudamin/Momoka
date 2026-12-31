using System.Text.Json.Serialization;
using Momoka.Shell.Views;

namespace Momoka.Shell;

// 所有检查点均在计时窗口外读取。实际焦点只留控件类型，不采集文本或其他窗口信息。
internal sealed record SettingsRowsCheckpoint(string Step, long Qpc, string[] Labels, int Matches, bool SameSwitch,
    bool Loaded, bool SameRoot, string? FocusType, bool Focused, string FocusState, bool Foreground)
{
    internal string? Validate(string[] original, bool expanded)
    {
        if (!Labels.SequenceEqual(expanded ? original : original[..1])) return "从属行顺序不符";
        if (Matches != 1) return "上级开关数量不符";
        if (!SameSwitch) return "上级开关被替换";
        if (!Loaded) return "上级开关已卸载";
        if (!SameRoot) return "上级开关不在当前窗口";
        if (!Foreground) return "窗口失去前台";
        if (!Focused) return "焦点离开上级开关";
        return FocusState == "Unfocused" ? "开关状态为未聚焦" : null;
    }
}

// 只在采样窗口外冻结一次。保留实际轨道、首次落定时点和失败原因，不能由开关状态倒推路径。
internal sealed record SettingsRowsProbeExecution(
    [property: JsonPropertyName("lastPath")] string LastPath,
    [property: JsonPropertyName("lastFallbackReason")] string? LastFallbackReason,
    [property: JsonPropertyName("lastTrackCount")] int LastTrackCount,
    [property: JsonPropertyName("lastCompositionCount")] int LastCompositionCount,
    [property: JsonPropertyName("lastOpacityCount")] int LastOpacityCount,
    [property: JsonPropertyName("lastDurationMs")] int LastDurationMs,
    [property: JsonPropertyName("lastGhostCount")] int LastGhostCount,
    [property: JsonPropertyName("lastMovedSections")] int LastMovedSections,
    [property: JsonPropertyName("addedFromOpacity")] double? AddedFromOpacity,
    [property: JsonPropertyName("removedAtReverseOpacity")] double? RemovedAtReverseOpacity,
    [property: JsonPropertyName("lastQueuedAt")] long LastQueuedAt,
    [property: JsonPropertyName("lastLayoutAt")] long LastLayoutAt,
    [property: JsonPropertyName("lastBeganAt")] long LastBeganAt,
    [property: JsonPropertyName("lastEndedAt")] long LastEndedAt)
{
    [JsonPropertyName("lastTurnAt")]
    public long LastTurnAt { get; init; }
    [JsonPropertyName("lastPreparedAt")]
    public long LastPreparedAt { get; init; }
    [JsonPropertyName("lastReadyFrameAt")]
    public long LastReadyFrameAt { get; init; }
    [JsonPropertyName("copyPreparation")]
    public SettingsRowsMotion.CopyPreparation CopyPreparation { get; init; }

    internal static SettingsRowsProbeExecution Read(SettingsRowsMotion motion) => new(
        // 历史回执含外接合成轨道数。当前设置行仅用 Storyboard，兼容字段固定为零，另记实际淡变数。
        motion.LastPath, motion.LastFallbackReason, motion.LastTrackCount, 0, motion.LastOpacityCount,
        motion.LastDurationMs, motion.LastGhostCount, motion.LastMovedSections,
        motion.AddedFromOpacity, motion.RemovedAtReverseOpacity, motion.LastQueuedAt, motion.LastLayoutAt,
        motion.LastBeganAt, motion.LastEndedAt)
    {
        LastTurnAt = motion.LastTurnAt,
        LastPreparedAt = motion.LastPreparedAt,
        LastReadyFrameAt = motion.LastReadyFrameAt,
        CopyPreparation = motion.LastCopyPreparation
    };

    internal bool IsWaitingForStart(long start, long input, int copies) =>
        start <= LastQueuedAt && LastQueuedAt <= input && LastBeganAt == 0 && LastEndedAt == 0
        && LastFallbackReason is null && LastGhostCount == copies && LastPath == "Static"
        && LastTrackCount == 0 && LastOpacityCount == 0 && LastCompositionCount == 0 && LastDurationMs == 0
        && (copies == 0 ? LastLayoutAt == 0 : LastQueuedAt <= LastLayoutAt && LastLayoutAt <= input);

    // 从收起态出发。允许输入到显示有延迟，但两次折返必须能在实屏上分别识别。
    internal static bool HasTwoTurns(long start, long close, long reopen, (long At, int Top)[] frames)
    {
        if (frames.Length < 5 || frames[0].At >= start || start >= close || close >= reopen) return false;
        var bottom = frames[^1].Top;
        var top = frames[0].Top;
        var peak = top;
        var trough = bottom;
        var phase = 0;
        for (var i = 1; i < frames.Length; i++)
        {
            var (at, y) = frames[i];
            if (at <= frames[i - 1].At || y < top - 2 || y > bottom + 2) return false;
            if (phase == 0 && y > top + 2)
            {
                if (at < start || at >= reopen) return false;
                phase = 1;
            }
            if (phase == 1)
            {
                peak = Math.Max(peak, y);
                if (peak >= bottom - 2) return false;
                if (y >= peak - 2) continue;
                if (at < close) return false;
                phase = 2;
            }
            if (phase == 2)
            {
                trough = Math.Min(trough, y);
                if (trough <= top + 2) return false;
                if (y <= trough + 2) continue;
                if (at < reopen || y >= bottom - 2) return false;
                phase = 3;
            }
            else if (phase == 3 && y < frames[i - 1].Top - 2) return false;
        }
        return phase == 3;
    }

    // 独立按实屏两端和固定 100 ms 时长复算。只接受中间 30% 时间窗内的真实交接，拒绝触底再展开。
    internal static bool IsReducedMidpoint(double? firstMs, double? inputMs, double? turnMs, int? collapsedTop,
        int expandedTop, long reverseQpc, (long At, int Top)[] frames)
    {
        if (firstMs is not (> 0 and < 28) || inputMs is not (> 0 and < 28) || inputMs < firstMs
            || turnMs is not (>= 35 and <= 65) || collapsedTop is not { } end || expandedTop - end <= 4
            || reverseQpc <= 0 || frames.Length < 3) return false;
        var minimum = frames.Min(x => x.Top);
        var expected = end + (expandedTop - end) * Math.Pow(1 - turnMs.Value / 100, 3);
        if (minimum <= end + 2 || minimum >= expandedTop - 2 || Math.Abs(minimum - expected) > 2
            || Math.Abs(frames[0].Top - expandedTop) > 2 || Math.Abs(frames[^1].Top - expandedTop) > 2
            || frames[0].At >= reverseQpc) return false;
        var reached = false;
        for (var i = 1; i < frames.Length; i++)
        {
            var delta = frames[i].Top - frames[i - 1].Top;
            if (frames[i].At <= frames[i - 1].At || (reached ? delta < -2 : delta > 2)) return false;
            reached |= frames[i].At >= reverseQpc && frames[i].Top == minimum;
        }
        return reached;
    }

    internal bool IsFadingIn(long start, long input, bool reduced, double observedMs, double elapsed)
    {
        var duration = reduced ? 100 : 160;
        return observedMs >= 28 && elapsed >= observedMs && elapsed < duration * .8 && LastDurationMs == duration
            && LastBeganAt >= start && LastBeganAt <= input && LastEndedAt == 0 && AddedFromOpacity == 0
            && LastFallbackReason is null && LastPath == "Storyboard" && LastCompositionCount == 0
            && LastOpacityCount == 1 && LastTrackCount >= LastOpacityCount && LastGhostCount == 0;
    }

    internal string? Validate(long startQpc, long endQpc, int rows, bool expanding, bool animated, bool reduced,
        bool interrupted = false)
    {
        if (LastFallbackReason is not null) return $"发生回退 {LastFallbackReason}，不能计入路径对照";
        if (!animated)
            return LastPath == "Static" && LastTrackCount == 0 && LastCompositionCount == 0 && LastOpacityCount == 0
                && LastDurationMs == 0 && LastGhostCount == 0 && LastMovedSections == 0
                && LastQueuedAt == 0 && LastLayoutAt == 0
                && LastBeganAt == 0 && LastEndedAt == 0 && AddedFromOpacity is null && RemovedAtReverseOpacity is null
                ? null : "关闭后仍有动画或旧回执";
        var ghosts = expanding || reduced ? 0 : rows;
        var fades = expanding ? rows : ghosts;
        if (LastPath != "Storyboard" || LastCompositionCount != 0 || LastOpacityCount != fades)
            return $"执行路径、合成或淡变轨道数不符 {LastPath} / {LastCompositionCount} / {LastOpacityCount}";
        if (LastDurationMs != (reduced ? 100 : 160) || LastGhostCount != ghosts || LastMovedSections < 1
            || LastTrackCount < LastMovedSections + 1 + fades)
            return $"时长、删除副本、相邻分组或轨道数不符 {LastDurationMs} / {LastGhostCount} / {LastMovedSections} / {LastTrackCount}";
        if (!(startQpc <= LastQueuedAt && LastQueuedAt <= LastLayoutAt && LastLayoutAt <= LastBeganAt
            && LastBeganAt <= endQpc && (interrupted ? LastEndedAt == 0 : LastBeganAt <= LastEndedAt && LastEndedAt <= endQpc)))
            return "执行回执不在本次输入的 QPC 窗口内，或动画未正确落定";
        return null;
    }
}

// 取设置页左侧空白边缘的 5×9 实屏像素。比较同次流程的底材，不能把某种壁纸或深浅主题写成预期。
internal readonly record struct SettingsBackdropSample(int Red, int Green, int Blue)
{
    internal const int Left = 4, Top = 135, Width = 5, Height = 9;

    internal static SettingsBackdropSample Read(byte[] bgra, int width, int height)
    {
        if (width < Left + Width || height < Top + Height || (long)width * height * 4 != bgra.Length)
            throw new ArgumentException("设置截图底材取样越界");
        var red = 0;
        var green = 0;
        var blue = 0;
        for (var y = Top; y < Top + Height; y++)
            for (var x = Left; x < Left + Width; x++)
            {
                var index = (y * width + x) * 4;
                blue += bgra[index];
                green += bgra[index + 1];
                red += bgra[index + 2];
            }
        const int count = Width * Height;
        return new(red / count, green / count, blue / count);
    }

    internal bool Matches(SettingsBackdropSample other) => Math.Abs(Red - other.Red) <= 1
        && Math.Abs(Green - other.Green) <= 1 && Math.Abs(Blue - other.Blue) <= 1;
}

internal readonly record struct SettingsBackdropFrame(SettingsBackdropSample Color, bool Foreground, string State)
{
    internal bool Matches(SettingsBackdropFrame other) => Foreground == other.Foreground && State == other.State
        && Color.Matches(other.Color);
}

internal sealed class SettingsBackdropStability(SettingsBackdropFrame? reference)
{
    private SettingsBackdropFrame? _first;
    internal int Total { get; private set; }
    internal int Invalid { get; private set; }
    internal int Stable { get; private set; }
    internal bool Ready => Stable >= 4;
    internal SettingsBackdropFrame? Last { get; private set; }

    internal void Observe(SettingsBackdropFrame? frame)
    {
        Total++;
        Last = frame;
        if (frame is null) Invalid++;
        if (frame is not { } current || reference is { } expected && !current.Matches(expected))
        {
            _first = null;
            Stable = 0;
            return;
        }
        // 与这一段的第一帧比，不能让每帧只漂一个色阶的渐变通过。
        if (_first is not { } first || !current.Matches(first))
        {
            _first = current;
            Stable = 0;
        }
        Stable++;
    }
}

// 坐标均为同一张客户区截图上的物理像素。比较失焦和聚焦两张原图中的四段直边，
// 跳过圆角。直边内外还要保持原色，拒绝整块底色切换、文字变化或只亮一条横线。
internal readonly record struct SettingsFocusBounds(int Left, int Top, int Right, int Bottom, double Scale)
{
    internal SettingsFocusEdges Measure(byte[] idle, byte[] active, int width, int height)
    {
        if (width <= 0 || height <= 0 || width > idle.Length / 4 / height || width * height * 4 != idle.Length
            || active.Length != idle.Length || !double.IsFinite(Scale) || Scale is < 1 or > 5)
            throw new ArgumentException("焦点框对照的截图或缩放无效");
        var pad = (int)Math.Ceiling(8 * Scale);
        var radius = (int)Math.Ceiling(5 * Scale);
        if (Left < pad || Left >= Right || Right >= width - pad || Top < pad || Top >= Bottom || Bottom >= height - pad
            || Right - Left <= 2 * pad || Bottom - Top <= 2 * pad)
            throw new ArgumentException("焦点框对照越出实屏或控件过小");
        return new(Edge(Left, Top, Bottom, true), Edge(Top, Left, Right, false),
            Edge(Right, Top, Bottom, true), Edge(Bottom, Left, Right, false));

        int Edge(int axis, int start, int end, bool vertical)
        {
            start += pad;
            end -= pad;
            var best = 0;
            for (var line = axis - radius; line <= axis + radius; line++)
            {
                var count = 0;
                for (var along = start; along < end; along++)
                    if (Delta(line, along) >= 48 && Delta(axis - pad, along) <= 16 && Delta(axis + pad, along) <= 16)
                        count++;
                best = Math.Max(best, count);
            }
            return (int)(100L * best / (end - start));

            int Delta(int across, int along)
            {
                var i = (vertical ? along * width + across : across * width + along) * 4;
                return Math.Max(Math.Abs(active[i] - idle[i]),
                    Math.Max(Math.Abs(active[i + 1] - idle[i + 1]), Math.Abs(active[i + 2] - idle[i + 2])));
            }
        }
    }
}

internal readonly record struct SettingsFocusEdges(int Left, int Top, int Right, int Bottom)
{
    public bool Visible => Left >= 65 && Top >= 65 && Right >= 65 && Bottom >= 65;
}

// 只留当前线程已知窗口的角色。宿主在前台和 XAML 逻辑焦点命中，都不能证明键盘消息送到了岛。
internal readonly record struct SettingsFocusInput(string Active, string Keyboard, bool IslandHasFocus, bool SystemVisuals)
{
    public bool DeliveredToIsland => Active == "host" && Keyboard == "island" && IslandHasFocus;

    internal static string Role(nint hwnd, nint host, nint island, nint witness, Func<nint, nint, bool> isChild)
    {
        if (hwnd == 0) return "none";
        if (hwnd == host) return "host";
        if (island != 0 && (hwnd == island || isChild(island, hwnd))) return "island";
        if (witness != 0 && (hwnd == witness || isChild(witness, hwnd))) return "witness";
        return host != 0 && isChild(host, hwnd) ? "host-child" : "other";
    }
}

internal readonly record struct SettingsFocusReading(SettingsFocusBounds Bounds, string Foreground, string Backdrop,
    bool Primary, bool Loaded, string Owner, string FocusState, int Activations)
{
    public SettingsFocusInput Input { get; init; }

    internal static bool CompletedSwitch(IReadOnlyList<bool> transitions, bool witnessHidden) =>
        witnessHidden && transitions is [false, true];

    // Next 是导航 API。Pointer 只证明到达控件，原图与四边判定原样留档，不能计入键盘证据。
    internal bool AcceptsFocus(bool navigation, bool comparable, SettingsFocusEdges edges) =>
        comparable && (FocusState == "Keyboard" ? edges.Visible : navigation && FocusState == "Pointer");

    internal bool KeyboardEvidence(bool comparable, SettingsFocusEdges edges) =>
        Input.DeliveredToIsland && AcceptsFocus(false, comparable, edges);

    // 程序激活按 GettingFocus 的实际设备判读。鼠标模式仍要求原控件接键，键盘模式须有四边提示。
    internal bool ActivationEvidence(bool mouseActivation, bool comparable, SettingsFocusEdges edges) =>
        Input.DeliveredToIsland && comparable
        && (FocusState == "Keyboard" ? edges.Visible : mouseActivation && FocusState == "Pointer");

    internal bool Matches(SettingsFocusReading after, string foreground, string owner) =>
        this == after && Primary && Loaded && Foreground == foreground && Owner == owner;

    // 同一线程上的临时窗口须真正接键，原岛只保留逻辑焦点。IsInputActive 先变为 false 时，
    // 控制器仍可能是 Active；这种过渡帧不能进入失活基准。无控制器和实色模式也可取证。
    internal bool Inactive(SettingsFocusReading after, SettingsFocusBounds expected) =>
        Matches(after, "witness", "target") && Activations == 0 && Bounds == expected && FocusState == "Keyboard"
        && Input is { Active: "witness", Keyboard: "witness", IslandHasFocus: false } && MaterialInactive(Backdrop);

    private static bool MaterialInactive(string state)
    {
        const string connected = "requested=True/connected=True/";
        if (!state.StartsWith(connected, StringComparison.Ordinal))
            return state is "requested=False/connected=False/no-controller" or "requested=True/connected=False/no-controller"
                or "requested=False/connected=False/" or "requested=True/connected=False/";
        return state[connected.Length..].Split(',').All(entry => entry.StartsWith("Fallback/", StringComparison.Ordinal)
            && entry.Contains("/active=False/", StringComparison.Ordinal));
    }

    internal bool Comparable(SettingsFocusReading other) => Bounds == other.Bounds && Backdrop == other.Backdrop
        && Foreground == "host" && other.Foreground == Foreground && Primary && other.Primary && Loaded && other.Loaded;
}
