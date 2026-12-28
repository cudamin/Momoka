using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace Momoka.Shell.Views;

/// <summary>
/// 常驻元素与浮层的短进出：只动 Opacity 与 RenderTransform 沿一条轴的位移（默认 Y；横向构造时动 X，
/// 给贴着图标栏出来的侧栏预览用），不碰布局、可见性与其它属性。
/// <para>
/// 打断从当前不透明度与位移接上，不闪回起点；第一次显示沿那条轴轻推一段（位移为正从下方或右侧来，
/// 为负从上方或左侧来）。系统或设置关掉界面动画、元素不在树上时立即落定 —— 调用方照常按
/// 「该显示/该收起」调用，不必自己判断开关。
/// </para>
/// <para>
/// 退出完成后元素停在不可见那一档（Opacity 0），由调用方的落定回调收起 Visibility。
/// 显示也可带落定回调，在元素整片显示出来之后才调（关动画或不在树上时当场调）：调用方要等这一刻
/// 再动被它盖住的东西。两种回调都在被反向打断、<see cref="Settle"/> 或 <see cref="Collapse"/> 时作废。
/// <see cref="Settle"/> 与 <see cref="Collapse"/> 分别把值复位到「显示着」与「收起」两档，供页面释放、
/// 重新上树或跳过动画的路径使用；两档都让下一次 <see cref="Enter"/> 重新从起点淡入。
/// </para>
/// </summary>
internal sealed class SurfaceMotion
{
    internal const int EnterMilliseconds = 180;
    internal const int ExitMilliseconds = 140;
    internal const double EnterOffset = 12;
    internal const double ExitOffset = 8;

    private readonly MotionPreferenceWatch _preferences;
    private readonly FrameworkElement _element;
    private readonly bool _horizontal;
    private Storyboard? _board;
    private EventHandler<object>? _completed;
    private Action? _landed;
    private double _finalOpacity;
    private double _finalOffset;
    private int _generation;
    private bool _shown;
    private bool _reduced;

    // 保持按钮命中区域不动时，只在内容上平移。透明度、离树与偏好始终归宿主管。
    internal FrameworkElement DriftTarget { get; }

    internal SurfaceMotion(FrameworkElement element, bool horizontal = false, FrameworkElement? driftTarget = null)
    {
        _element = element;
        DriftTarget = driftTarget ?? element;
        _horizontal = horizontal;
        _preferences = new MotionPreferenceWatch(element, ApplyPreference);
    }

    internal bool IsAnimating => _board is not null;
    internal Storyboard? CurrentBoard => _board;

    /// <summary>元素此刻是不是停在「显示着」那一档；重复显示不必重播。</summary>
    internal bool IsShown => _shown;

    internal void Enter(int milliseconds = EnterMilliseconds, double offset = EnterOffset, Action? landed = null, double startOpacity = 0)
    {
        if (milliseconds <= 0 || !HomeMotion.AnimationsEnabled || _element.XamlRoot is null)
        {
            Settle();
            landed?.Invoke();
            return;
        }

        // 已经在显示档（含正在淡入）：重复打开不该把它从头再淡一遍；
        // 落定回调跟着手上这一次淡入走，早已落定就是现在。
        if (_shown)
        {
            if (IsAnimating) _landed += landed;
            else landed?.Invoke();
            return;
        }

        var drift = PrepareDrift(out var reduced);
        var opacity = _element.Opacity;
        if (!IsAnimating && opacity >= 1 && OffsetOf(drift) == 0)
        {
            // 第一次显示：元素刚从 Collapsed 变回可见，还没有画过一帧，这一步不会闪。
            opacity = Math.Clamp(startOpacity, 0, 1);
            _element.Opacity = opacity;
            Place(drift, offset);
        }

        _shown = true;
        Play(opacity, 1, drift, OffsetOf(drift), 0, milliseconds, EasingMode.EaseOut, reduced, landed);
    }

    internal void Exit(int milliseconds = ExitMilliseconds, double offset = ExitOffset, Action? landed = null)
    {
        if (milliseconds <= 0 || !HomeMotion.AnimationsEnabled || _element.XamlRoot is null)
        {
            Collapse();
            landed?.Invoke();
            return;
        }

        if (!_shown)
        {
            // 连续收到离开、失焦、收起时共用同一个结束时刻，不重新计时。
            if (IsAnimating) _landed += landed;
            else landed?.Invoke();
            return;
        }

        _shown = false;
        var drift = PrepareDrift(out var reduced);
        Play(_element.Opacity, 0, drift, OffsetOf(drift), offset, milliseconds, EasingMode.EaseIn, reduced, landed);
    }

    private TranslateTransform? PrepareDrift(out bool reduced)
    {
        reduced = HomeMotion.IsReduced;
        return reduced ? null : HomeMotion.DriftFor(DriftTarget);
    }

    /// <summary>停掉动画，复位到「显示着」；待落定的回调作废。</summary>
    internal void Settle() => Reset(shown: true);

    /// <summary>停掉动画，复位到「收起」；待落定的回调作废。元素本身的 Visibility 由调用方收起。</summary>
    internal void Collapse() => Reset(shown: false);

    private void Reset(bool shown)
    {
        Cancel();
        _shown = shown;
        _element.Opacity = 1;
        Place(DriftTarget.RenderTransform as TranslateTransform, 0);
    }

    private void Play(double fromOpacity, double toOpacity, TranslateTransform? drift, double fromOffset, double toOffset,
        int milliseconds, EasingMode mode, bool reduced, Action? landed)
    {
        // 先行换档回调可以在完整档中途反向。Cancel 会抄回旧时钟的中帧，须在停表后再归零。
        var clearOffset = reduced && (_finalOffset != 0 || (!_reduced && IsAnimating));
        Cancel();
        if (clearOffset) Place(DriftTarget.RenderTransform as TranslateTransform, 0);
        _reduced = reduced;
        var generation = _generation;
        _landed = landed;
        _finalOpacity = toOpacity;
        _finalOffset = drift is null ? 0 : toOffset;
        if (_reduced) milliseconds = Math.Min(milliseconds, HomeMotion.ShortFadeMilliseconds);

        var ease = new CubicEase { EasingMode = mode };
        var board = new Storyboard();
        board.AddDouble(_element, "Opacity", fromOpacity, toOpacity, milliseconds, ease);
        if (drift is not null)
            board.AddDouble(drift, _horizontal ? "X" : "Y", fromOffset, toOffset, milliseconds, ease);

        _board = board;
        _element.Unloaded += OnUnloaded;
        _completed = (_, _) =>
        {
            if (generation == _generation && ReferenceEquals(_board, board)) Finish();
        };
        board.Completed += _completed;
        _preferences.Start();
        if (!_preferences.AnimationsEnabled)
        {
            Finish();
            return;
        }
        try
        {
            board.Begin();
        }
        catch (Exception)
        {
            // 关闭窗口或离树可能使平台拒绝启动；落定与取消的语义仍由当前调用决定。
            Finish();
        }
    }

    private void Finish()
    {
        var landed = _landed;
        var opacity = _finalOpacity;
        var offset = _finalOffset;
        Cancel();
        _element.Opacity = opacity;
        Place(DriftTarget.RenderTransform as TranslateTransform, offset);
        landed?.Invoke();
    }

    private void Cancel()
    {
        var board = _board;
        _board = null;
        if (board is not null && _completed is not null) board.Completed -= _completed;
        _completed = null;
        _landed = null;
        _generation++;
        _preferences.Stop();
        if (board is null) return;
        _element.Unloaded -= OnUnloaded;

        // 先把动画值抄回本地值，Stop 之后不跳回起点（打断时新动画从这里接上）。
        var opacity = _element.Opacity;
        var drift = DriftTarget.RenderTransform as TranslateTransform;
        var offset = OffsetOf(drift);
        board.StopForCleanup(nameof(SurfaceMotion));
        _element.Opacity = opacity;
        Place(drift, offset);
    }

    /// <summary>位移那条轴上此刻的值；没有可用的 TranslateTransform 时为 0。</summary>
    private double OffsetOf(TranslateTransform? drift) => drift is null ? 0 : _horizontal ? drift.X : drift.Y;

    private void Place(TranslateTransform? drift, double offset)
    {
        if (drift is null) return;
        if (_horizontal) drift.X = offset;
        else drift.Y = offset;
    }

    private void ApplyPreference()
    {
        if (_board is not null && (!_preferences.AnimationsEnabled || _reduced != HomeMotion.IsReduced)) Finish();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        // Repeater 回收的幻影仍带着 XamlRoot；只有真离树才把值复位，免得下次上来是透明的。
        if (_element.XamlRoot is not null) return;
        Reset(shown: _shown);
    }
}
