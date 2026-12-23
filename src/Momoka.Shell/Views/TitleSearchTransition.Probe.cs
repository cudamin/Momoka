namespace Momoka.Shell.Views;

internal static partial class TitleSearchTransition
{
    // 只在带探针构建观察同一个原生动画，不改变启动、超时或回退路径。
    internal static event Action<Frame, ConnectedAnimation>? Prepared;

    static partial void ObservePrepared(Frame frame, ConnectedAnimation animation)
    {
        try { Prepared?.Invoke(frame, animation); }
        catch (Exception) { /* 诊断故障由探针的完成条件检出，不能使导航取消。 */ }
    }
}
