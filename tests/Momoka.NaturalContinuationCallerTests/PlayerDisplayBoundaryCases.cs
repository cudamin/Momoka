using Momoka.Emby;
using Momoka.Playback;

namespace Momoka.NaturalContinuationCallerTests;

internal static class PlayerDisplayBoundaryCases
{
    internal static void Register(CaseRunner runner, string output) =>
        runner.Test("now-playing-notifies-display-with-committed-item-and-source", () => Run(output));

    private static async Task Run(string output)
    {
        await using var f = new Fixture(output, "player-display-boundary");
        var a = f.Episode("same");
        var b = f.Episode("same", f.B);
        var observed = new List<(EmbyItem? Item, EmbyItem? Current, EmbySessionScope? Scope)>();
        f.Vm.PlayerDisplayNoted = () => observed.Add((f.Vm.NowPlaying, f.Vm.CurrentItem, f.Vm.PlayingScope));

        var first = f.Plan();
        var aRun = f.Start(a);
        await Signals.Done(first.Accepted.Task);
        Check.Equal(1, observed.Count, "first actual NowPlaying caller reaches display boundary");
        Verify(0, a, f.A);
        var firstGeneration = f.Playback.Generation;

        var second = f.Plan();
        var bRun = f.Start(b, replace: true);
        await Signals.Done(second.Accepted.Task);
        Check.Equal(2, observed.Count, "same-ID cross-source replacement notifies display again");
        Verify(1, b, f.B);

        f.Vm.NotifyForFixture(new PlaybackUpdate<EmbyItem?>(firstGeneration, a));
        f.Vm.NotifyForFixture(new PlaybackUpdate<EmbyItem?>(f.Playback.Generation, a) { AudioOnly = true });
        Check.Equal(2, observed.Count, "stale and audio-only announcements never reach video display boundary");
        Check.Same(b, f.Vm.CurrentItem, "ignored announcements preserve the current video");
        Check.Same(f.B.UserStateOwner, f.Vm.PlayingScope?.UserStateOwner, "ignored announcements preserve the current source");

        first.Result.TrySetResult(Fixture.Stopped());
        second.Result.TrySetResult(Fixture.Stopped());
        await Signals.Done(Task.WhenAll(aRun, bRun));
        Check.Equal(2, observed.Count, "stop announcements do not republish a display for a missing item");
        Check.Equal(2, f.Tape.Count("player-display"), "both source-linked event calls have observable boundary receipts");

        void Verify(int index, EmbyItem item, EmbySessionScope scope)
        {
            Check.Same(item, observed[index].Item, "display sees the exact announced item");
            Check.Same(item, observed[index].Current, "CurrentItem is committed before display notification");
            Check.Same(scope.UserStateOwner, observed[index].Scope?.UserStateOwner,
                "captured source is committed before display notification");
        }
    }
}
