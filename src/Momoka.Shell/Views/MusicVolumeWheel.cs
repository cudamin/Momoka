namespace Momoka.Shell.Views;

/// <summary>音乐音量的滚轮步长：悬停按钮和展开后的音量条共用同一套换算。</summary>
internal static class MusicVolumeWheel
{
    internal const double StepPerNotch = 2;

    internal static double? Step(int wheelDelta, bool horizontal)
    {
        if (horizontal || wheelDelta == 0) return null;
        return wheelDelta / 120d * StepPerNotch;
    }
}
