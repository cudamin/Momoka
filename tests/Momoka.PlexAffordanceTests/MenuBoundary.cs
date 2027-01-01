namespace Momoka.Shell.Views;

/// <summary>详情页提取片段只用到的菜单可用性边界：本夹具不承载更多入口刷新。</summary>
internal static class ItemMenuAvailability
{
    internal static void Attach(object page, Momoka.Emby.EmbySession session, object shell,
        Func<Momoka.Shell.Presentation.CardItem, bool>? canSelect = null,
        Func<Momoka.Shell.Presentation.CardItem, bool>? listContext = null, Action? header = null)
    { }
    internal static void Detach(object page) { }
    internal static void RefreshHeader(object page) { }
    internal static void Refresh(PosterCard poster) { }
}

internal static partial class ItemCommands
{
    internal static IReadOnlyList<Momoka.Emby.EmbyItem>? PlayFromHere(Momoka.Tests.ReflectedDetail viewModel,
        Momoka.Shell.Presentation.CardItem card) => null;
}
