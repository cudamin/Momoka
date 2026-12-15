using Momoka.Shell.Views;

namespace Momoka.Tests;

internal static class ResumeRemovalFocusTests
{
    internal static void Register(Action<string, Action> test)
    {
        test("resume/focus-returned-to-host-during-fade-captures-next-neighbor", () =>
        {
            var cards = new List<CardItem>
            {
                new(),
                new(),
                new()
            };
            var target = cards[1];
            var hostOwnsFocus = false;

            Check(!ResumeRemovalFocusContract.TryCaptureFocusNeighbor(
                cards, target, hostOwnsFocus, out var beforeIndex, out var beforeNeighbor),
                "the open flyout presenter is not the card host before fade completion");
            Equal(-1, beforeIndex, "pre-fade non-owner state captures no index");
            Check(beforeNeighbor is null, "pre-fade non-owner state captures no neighbor");

            // Closing the flyout returns focus to the card host while its removal animation is finishing.
            hostOwnsFocus = true;
            Check(ResumeRemovalFocusContract.TryCaptureFocusNeighbor(
                cards, target, hostOwnsFocus, out var focusIndex, out var neighbor),
                "the host owns focus after fade and should capture a neighbor");
            Equal(1, focusIndex, "use the target's index in the pre-removal collection");
            Check(ReferenceEquals(cards[2], neighbor), "capture the next card, not an unrelated shelf item");
        });

        test("resume/focus-moved-away-after-fade-does-not-capture-or-steal", () =>
        {
            var cards = new List<CardItem>
            {
                new(),
                new(),
                new()
            };
            var target = cards[1];
            var focusAfterFadeOwnedByTarget = false;

            Check(!ResumeRemovalFocusContract.TryCaptureFocusNeighbor(
                cards, target, focusAfterFadeOwnedByTarget, out var focusIndex, out var neighbor),
                "focus outside the target host after fade must not schedule a focus restore");
            Equal(-1, focusIndex, "no target index is captured after the user moves focus away");
            Check(neighbor is null, "no neighbor may be focused after user movement");
        });
    }

    private static void Equal<T>(T expected, T actual, string message) =>
        Check(EqualityComparer<T>.Default.Equals(expected, actual),
            $"{message}: expected={expected}; actual={actual}");

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
