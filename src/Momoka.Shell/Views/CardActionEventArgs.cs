using Microsoft.UI.Xaml;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.Views;

/// <summary>
/// What <see cref="PosterCard.ActionRequested"/> carries. The card itself is not in here: the sender is
/// the <see cref="PosterCard"/>, whose <see cref="PosterCard.Card"/> is the only copy that is certain
/// to be the one on screen after a container has been recycled.
/// </summary>
public sealed class CardActionEventArgs(CardAction action, FrameworkElement anchor) : EventArgs
{
    public CardAction Action { get; } = action;

    /// <summary>The button that was pressed, so 更多 opens its menu at the button and not at the card.</summary>
    public FrameworkElement Anchor { get; } = anchor;

    /// <summary>只随本次按钮写入传递。菜单与共享状态的其他副本没有这份回执。</summary>
    internal Action? Confirmed { get; init; }
}
