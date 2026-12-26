namespace Microsoft.UI.Xaml
{
    public sealed class Style(string key)
    {
        internal string Key { get; } = key;
    }
    internal static class VisualStateManager
    {
        internal static bool GoToState(Momoka.Shell.Views.PosterCard card, string state, bool transitions)
        {
            card.CaptionStateReading = state;
            return true;
        }
    }
}

namespace Momoka.Shell.Views
{
    // 此专项只检查给定卡片应使用哪种样式。字号与本地属性的切换由 SystemThemeTests 覆盖。
    internal static class InterfaceTypography
    {
        internal static void ChangeStyle(PosterCard.CaptionText text, Microsoft.UI.Xaml.Style style) => text.Style = style;
    }

    public sealed partial class PosterCard
    {
        internal sealed class CaptionText
        {
            internal Microsoft.UI.Xaml.Style? Style { get; set; }
        }
        private readonly CaptionText TitleLine = new();
        private readonly CaptionText SubLine = new();
        public bool OnScrim { get; set; }
        internal string CaptionStateReading { get; set; } = "";
        internal string? TitleStyleReading => TitleLine.Style?.Key;
        internal string? SubtitleStyleReading => SubLine.Style?.Key;
    }
}
