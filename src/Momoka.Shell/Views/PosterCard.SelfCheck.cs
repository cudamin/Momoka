namespace Momoka.Shell.Views;

public sealed partial class PosterCard
{
    // This exercises the host template without invoking the card or moving the shared desktop pointer.
    internal async Task CaptureHostStatesAsync(Func<string, Task> capture)
    {
        if (Up<Button>(this) is not { } host || HostPresenter(host) is not { } presenter)
            throw new InvalidOperationException("卡片外层按钮模板尚未实现");

        var group = VisualStateManager.GetVisualStateGroups(presenter)
            .FirstOrDefault(value => value.Name == "CommonStates")
            ?? throw new InvalidOperationException("卡片外层按钮缺少 CommonStates");
        var previous = group.CurrentState?.Name ?? "Normal";

        try
        {
            foreach (var state in HostStates)
            {
                if (!VisualStateManager.GoToState(host, state, false) || group.CurrentState?.Name != state)
                    throw new InvalidOperationException($"卡片外层按钮无法进入 {state}");
                host.UpdateLayout();
                await capture(state);
                if (group.CurrentState?.Name != state)
                    throw new InvalidOperationException($"卡片截图期间 {state} 状态被改变");
            }
        }
        finally
        {
            VisualStateManager.GoToState(host, previous, false);
        }
    }
}
