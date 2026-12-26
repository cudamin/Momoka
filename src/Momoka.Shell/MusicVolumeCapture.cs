namespace Momoka.Shell;

/// <summary>
/// 停放和归还由截图流程成对执行。继续滚轮前只核对真实命中，不能把用户已经移走的指针拉回来。
/// </summary>
internal static class MusicVolumeCapture
{
    internal static void ClickVolumeButton(Action guard, Func<bool> pointerAtButton, Func<bool> click)
    {
        RequireButton(guard, pointerAtButton);
        if (!click()) throw new InvalidOperationException("音量按钮点击未送达");
    }

    internal static void RequireSingleSliderSet(IEnumerable<string[]> commands, int before, int volume, string step)
    {
        var changes = commands.Where(command => command is ["set" or "add", "volume", _]).Skip(before).ToArray();
        if (changes is not [["set", "volume", var value]] || value != volume.ToString(System.Globalization.CultureInfo.InvariantCulture))
            throw new InvalidOperationException($"{step}应只有一次滑杆设置音量到 {volume}% 的命令，实际收到 {changes.Length} 条音量命令");
    }

    internal static async Task SaveVolumeScreenAsync(
        string name,
        Func<object?> tooltip,
        Func<IEnumerable<object>> openPopups,
        Func<object, object?> popupChild,
        Action guard,
        Func<string, object[], Task> saveProbeScreen,
        Func<bool> pointerAtButton,
        Func<Func<bool>, Task> until)
    {
        // ToolTip.IsOpen 置位与弹层登记可能不同步。漏报会让通用截图流程关闭提示并停放指针。
        object? FindPopup() => tooltip() is { } tip
            ? openPopups().SingleOrDefault(popup => ReferenceEquals(popupChild(popup), tip)) : null;
        object? allowed = null;
        await until(() =>
        {
            RequireButton(guard, pointerAtButton);
            return (allowed = FindPopup()) is not null;
        });
        await saveProbeScreen(name, [allowed!]);
        RequireButton(guard, pointerAtButton);
        if (!ReferenceEquals(allowed, FindPopup()))
            throw new InvalidOperationException("音量提示在截图期间消失或被替换");
    }

    private static void RequireButton(Action guard, Func<bool> pointerAtButton)
    {
        guard();
        if (!pointerAtButton()) throw new InvalidOperationException("音量按钮未命中或指针已被接管，停止输入");
        guard();
    }
}
