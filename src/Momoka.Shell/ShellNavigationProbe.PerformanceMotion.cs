using Momoka.Configuration;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private static readonly Windows.UI.ViewManagement.UISettings SystemSettings = new();
    private const string MotionVariable = "MOMOKA_PROBE_MOTION";
    private const string GpuVariable = "MOMOKA_PROBE_GPU";
    private const string PerformanceMotionImplementation = "three-level";

    private static void ApplyProbeMotion(UiSettings ui)
    {
        PerformanceProbeRules.ApplyMotionOverrides(ui, Environment.GetEnvironmentVariable(MotionVariable),
            Environment.GetEnvironmentVariable(GpuVariable));
        HomeMotion.ApplyPreference(ui.AnimationLevel, ui.GpuAnimationsEnabled);
    }

    private static IDisposable UsePerformanceMotion(UiSettings ui)
    {
        var level = HomeMotion.PreferenceLevel;
        var gpu = HomeMotion.GpuPreferenceEnabled;
        var restore = new ProbePageScope(() => HomeMotion.ApplyPreference(level, gpu));
        try
        {
            ApplyProbeMotion(ui);
            return restore;
        }
        catch
        {
            restore.Dispose();
            throw;
        }
    }

    // 来源分开记录。系统禁用时两项用户选择保持原样，关联动画由完整档与系统许可共同决定。
    private static object ReadPerformanceMotion(UiSettings ui)
    {
        Require(HomeMotion.PreferenceLevel == ui.AnimationLevel && HomeMotion.GpuPreferenceEnabled == ui.GpuAnimationsEnabled,
            "测量期间窗口动效与匿名夹具设置不一致");
        var effective = HomeMotion.EffectiveLevel;
        return new
        {
            levelSource = Environment.GetEnvironmentVariable(MotionVariable) is null ? "fixture" : "probe",
            gpuSource = Environment.GetEnvironmentVariable(GpuVariable) is null ? "fixture" : "probe",
            animationLevel = ui.AnimationLevel.ToString(),
            gpuPreference = ui.GpuAnimationsEnabled,
            systemAnimationsEnabled = SystemSettings.AnimationsEnabled,
            effectiveLevel = effective.ToString(),
            expectedConnectedPath = effective == UiAnimationLevel.Full ? "ConnectedAnimation" : "None"
        };
    }
}
