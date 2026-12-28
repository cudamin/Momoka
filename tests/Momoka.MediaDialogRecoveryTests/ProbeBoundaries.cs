using System.Reflection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private readonly FrameworkElement _root = new() { XamlRoot = new() };
    internal bool FailPendingCapture { get; init; }
    internal int Captures { get; private set; }
    internal string? MisalignedStage { get; init; }
    // 无窗口夹具仅验证分阶段采集、异常和状态结果如何传播，命中与像素由实屏核对。
    private async Task<bool> CaptureFnNasFieldAsync(FnNasMetadataDialog dialog, string stage)
    {
        await SaveProbeScreenAsync($"fnnas-metadata-{stage}-screen.png", PopupContaining(dialog));
        await SaveProbeScreenAsync($"fnnas-metadata-{stage}-settled-screen.png", PopupContaining(dialog));
        return stage != MisalignedStage;
    }
    internal Task IdentifyForFixtureAsync() => IdentifyRecoveryAsync();
    internal Task FnNasForFixtureAsync() => FnNasMetadataRecoveryAsync();
    private static TaskCompletionSource<T> Pending<T>() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static void Require(bool condition, string message) => Momoka.Tests.Assert.True(condition, message);
    private static T Get<T>(object target, string name) =>
        (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;
    private static object? Call(object target, string name, params object?[] args) =>
        target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, args);
    private static Task LayoutAsync(FrameworkElement element) => Task.CompletedTask;
    private static Task SettleAsync() => Task.Delay(1);
    private static async Task UntilAsync(Func<bool> ready)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            if (ready()) return;
            await Task.Delay(1);
        }
        throw new TimeoutException("Source-linked probe did not settle");
    }
    private Task SaveProbeScreenAsync(string name, params object[] allowedPopups)
    {
        Captures++;
        return FailPendingCapture && name.Contains("pending", StringComparison.Ordinal)
            ? Task.FromException(new IOException("anonymous capture failure")) : Task.CompletedTask;
    }
    // 无窗口边界没有真实弹层；生产探针声明弹层的调用在这里退化为空集合。
    private static object[] PopupContaining(object element) => [];
    private static IEnumerable<FrameworkElement> Descendants(FrameworkElement element) =>
        element is IdentifyDialog dialog ? dialog.Candidates.Select(dialog.PickButton) : [];
    private static Button MetadataButton(ContentDialog dialog, string name) => new()
    {
        Invoke = name == "CloseButton" ? dialog.Hide : () => ((FnNasMetadataDialog)dialog).Save()
    };
    private static void MetadataInvoke(Button button)
    {
        Require(button.IsEnabled, "Cannot invoke a disabled source-linked control");
        button.Invoke!();
    }
}

internal static class ProbeTaskBoundary
{
    // WinRT's AsTask is replaced only at the ShowAsync boundary; the probe body remains unchanged.
    internal static Task<T> AsTask<T>(this Task<T> task) => task;
}
