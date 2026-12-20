namespace Momoka.Shell;

/// <summary>
/// 音量探针截屏后恢复悬停指针的共享流程。生产探针与离线夹具都通过这里执行同一段顺序，
/// 不再需要从探针文件里按文本截取局部函数。
/// </summary>
internal static class MusicVolumeCapture
{
    internal static async Task SaveVolumeScreenAsync(
        string name,
        Func<object?> tooltip,
        Func<IEnumerable<object>> openPopups,
        Func<object, object?> popupChild,
        (int X, int Y) target,
        Action guard,
        Func<string, object[], Task> saveProbeScreen,
        Func<int, int, bool> movePointer,
        Func<bool> pointerAtButton,
        Func<Func<bool>, Task> until)
    {
        guard();
        await saveProbeScreen(name, openPopups()
            .Where(popup => ReferenceEquals(popupChild(popup), tooltip())).ToArray());
        // 截图可能等待弹层收尾并暂时挪开指针。继续滚轮前重新核对窗口归属和实际按钮命中。
        guard();
        Require(movePointer(target.X, target.Y), "音量截图后恢复悬停指针失败");
        await until(pointerAtButton);
        guard();
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
