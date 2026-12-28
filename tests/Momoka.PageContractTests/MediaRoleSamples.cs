namespace Momoka.Tests;

// 匿名黑白底图验收过的独立参考。与生产资源分开，避免用被测配色算法生成预期。
internal static class MediaRoleSamples
{
    internal static readonly (string Key, string Role, string Color)[] Captions =
    [
        ("EgOnScrimBrush", "EgMediaCaptionForegroundBrush", "#FFFFFFFF"),
        ("EgOnScrimDimBrush", "EgMediaCaptionSecondaryBrush", "#FFC9D0D9")
    ];

    internal static readonly (string Key, string Dark, string Light)[] Colors =
    [
        ("EgMediaScrimBrush", "#B40C0E11", "#B40C0E11"),
        ("EgMediaRatingForegroundBrush", "#FFFFCD60", "#FFFFCD60"),
        ("EgMediaInfoBrush", "#FFB1D2FA", "#FFB8D2F0"),
        ("EgMediaAccentBrush", "#FF6EE7C5", "#FFBCD6BE"),
        ("EgMediaDangerBrush", "#FFF6C3C0", "#FFEDC6C3"),
        ("EgMediaWarningBrush", "#FFECCC7E", "#FFDBCEB0"),
        ("EgTextOnWarningBrush", "#FF161616", "#FFFFFFFF")
    ];
}
