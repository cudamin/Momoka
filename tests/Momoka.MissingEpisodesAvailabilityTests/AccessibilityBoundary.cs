namespace Windows.UI.ViewManagement;

internal sealed class AccessibilitySettings
{
    internal static bool Contrast { get; set; }
    internal bool HighContrast => Contrast;
}
