using Momoka.Configuration;
using Momoka.Mpv;
using Momoka.Playback;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class Program
{
    private static int Main()
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        Case("R046 shared extraction verifies current sources and fences display updates after file changes", async () =>
        {
            ProductionProof.Verify();
            var display = new PlayerDisplayBoundary();
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var blocker = display.HoldAsync(release.Task);
            var expired = display.PushAsync();
            display.Playback.ActiveFileGeneration++;
            release.SetResult();
            await Task.WhenAll(blocker, expired);
            Assert.Equal(0, display.Playback.Calls.Count, "display updates queued for A must not reach B");
            display.ShowFileInfo = false;
            await display.PushAsync();
            Assert.Equal(1, display.Playback.Calls.Count);
            var call = display.Playback.Calls[0];
            Assert.Equal(display.Playback.ActiveFileGeneration, call.File);
            Assert.Equal("script-message|momoka-player-display|no|yes|yes", string.Join('|', call.Arguments));
        });
        Case("batch5 explicit pending video retains EOF with automatic episode playback disabled", async () =>
        {
            await using var f = new ServiceFixture();
            f.Settings.Playback.AutoPlayNextEpisode = false;
            var queue = new SessionPlaybackQueue();
            queue.Begin();
            var running = f.BeginContinuable(retain: false, queue: queue);
            await f.WaitUntilStarted();
            var next = f.Scope.Bind(new Momoka.Emby.EmbyItem { Id = "queued", Type = Momoka.Emby.EmbyItemType.Movie });
            Assert.True(queue.Add(next, f.Scope, next: true), "live queue can be added after ticket creation");
            f.EndNative();
            var result = await running;
            Assert.NotNull(result.Continuation, "live explicit queue controls EOF retention without changing settings");
            Assert.False(f.Settings.Playback.AutoPlayNextEpisode);
            Assert.Equal(0, f.NativeHandle.Native.DestroyCalls);
            await result.Continuation!.DisposeAsync();
            Assert.Equal(1, f.NativeHandle.Native.DestroyCalls);
        });
        Case("batch5 cleared pending video does not retain EOF", async () =>
        {
            await using var f = new ServiceFixture();
            f.Settings.Playback.AutoPlayNextEpisode = false;
            var queue = new SessionPlaybackQueue(); queue.Begin();
            var next = f.Scope.Bind(new Momoka.Emby.EmbyItem { Id = "queued", Type = Momoka.Emby.EmbyItemType.Movie });
            Assert.True(queue.Add(next, f.Scope, next: false));
            var running = f.BeginContinuable(retain: false, queue: queue);
            await f.WaitUntilStarted();
            queue.Clear();
            f.EndNative();
            var result = await running;
            Assert.Null(result.Continuation);
            Assert.Equal(1, f.NativeHandle.Native.DestroyCalls);
        });
        Case("R046 Natural EOF hands an ended reusable context to caller without destroying it", async () =>
        {
            await using var f = new ServiceFixture();
            f.Settings.Playback.AutoPlayNextEpisode = true;
            var running = f.BeginContinuable();
            await f.WaitUntilStarted();
            f.EndNative();
            var result = await running;
            Assert.Equal(PlaybackEndReason.EndOfFile, result.Exit.Reason, "EOF must not become Stopped");
            Assert.NotNull(result.Continuation, "caller owns the ended context until successor or dispose");
            Assert.Equal(0, f.NativeHandle.Native.DestroyCalls);
            await result.Continuation!.DisposeAsync();
            Assert.Equal(1, f.NativeHandle.Native.DestroyCalls);
            Assert.False(f.Service.IsPlaying);
        });
        Case("R046 Natural EOF next request swaps the exact handle and old lease cannot stop B", async () =>
        {
            await using var f = new ServiceFixture();
            f.Settings.Playback.AutoPlayNextEpisode = true;
            var running = f.BeginContinuable();
            await f.WaitUntilStarted();
            f.EndNative();
            var result = await running;
            Assert.NotNull(result.Continuation);
            var handle = f.NativeHandle;
            var next = f.BeginContinuable("B", retain: false);
            await f.WaitUntilStarted("B");
            f.NativeHandle.Ready();
            await result.Continuation!.DisposeAsync();
            Assert.Equal(1, f.BackendStarts);
            Assert.True(ReferenceEquals(handle, f.NativeHandle));
            Assert.Equal("B", handle.Native.File);
            Assert.Equal(0, handle.Native.DestroyCalls);
            f.EndNative();
            await next;
            Assert.Equal(1, handle.Native.DestroyCalls);
        });
        Case("R046 final episode/no successor caller disposal is idempotent", async () =>
        {
            await using var f = new ServiceFixture();
            f.Settings.Playback.AutoPlayNextEpisode = true;
            var running = f.BeginContinuable();
            await f.WaitUntilStarted();
            f.EndNative();
            var result = await running;
            Assert.NotNull(result.Continuation);
            await result.Continuation!.DisposeAsync();
            await result.Continuation.DisposeAsync();
            Assert.Equal(1, f.NativeHandle.Native.DestroyCalls);
            Assert.False(f.Service.IsPlaying);
        });
        Case("R046 disabled auto never retains EOF", async () =>
        {
            await using var f = new ServiceFixture();
            f.Settings.Playback.AutoPlayNextEpisode = false;
            var running = f.BeginContinuable();
            await f.WaitUntilStarted();
            f.EndNative();
            var result = await running;
            Assert.Null(result.Continuation);
            Assert.Equal(1, f.NativeHandle.Native.DestroyCalls);
        });
        Case("R046 opt-out caller keeps old disposal contract", async () =>
        {
            await using var f = new ServiceFixture();
            f.Settings.Playback.AutoPlayNextEpisode = true;
            var running = f.BeginContinuable(retain: false);
            await f.WaitUntilStarted();
            f.EndNative();
            var result = await running;
            Assert.Null(result.Continuation);
            Assert.Equal(1, f.NativeHandle.Native.DestroyCalls);
        });
        foreach (var reason in new[] { LibMpvNative.EndFileQuit, LibMpvNative.EndFileStop, LibMpvNative.EndFileError })
            Case("R046 non-natural end " + reason + " never retained", async () =>
            {
                await using var f = new ServiceFixture();
                f.Settings.Playback.AutoPlayNextEpisode = true;
                var running = f.BeginContinuable();
                await f.WaitUntilStarted();
                f.EndNative(reason);
                var result = await running;
                Assert.Null(result.Continuation);
                Assert.Equal(1, f.NativeHandle.Native.DestroyCalls);
            });
        Case("R046 source revoke releases parked context without another request", async () =>
        {
            await using var f = new ServiceFixture();
            f.Settings.Playback.AutoPlayNextEpisode = true;
            var running = f.BeginContinuable();
            await f.WaitUntilStarted();
            f.EndNative();
            var result = await running;
            Assert.NotNull(result.Continuation);
            f.RevokeSource();
            await ServiceFixture.UntilAsync(() => f.NativeHandle.Native.DestroyCalls == 1);
            await result.Continuation!.DisposeAsync();
            Assert.False(f.Service.IsPlaying);
            Assert.Equal(1, f.NativeHandle.Native.DestroyCalls);
        });
        Case("R046 StopAsync closes retained EOF and caller late dispose is safe", async () =>
        {
            await using var f = new ServiceFixture();
            f.Settings.Playback.AutoPlayNextEpisode = true;
            var running = f.BeginContinuable();
            await f.WaitUntilStarted();
            f.EndNative();
            var result = await running;
            Assert.NotNull(result.Continuation);
            await f.Service.StopAsync();
            await result.Continuation!.DisposeAsync();
            Assert.False(f.Service.IsPlaying);
            Assert.Equal(1, f.NativeHandle.Native.DestroyCalls);
        });
        Case("R046 EOF then Shutdown preserves A EOF but rejects retention and swap", async () =>
        {
            await using var f = new HandleFixture();
            ServiceFixture.End(f, LibMpvNative.EndFileEof);
            f.Dispatch(LibMpvNative.EventShutdown);
            var exit = await f.Handle.WaitForExitAsync(CancellationToken.None);
            Assert.Equal(PlaybackEndReason.EndOfFile, exit.Reason);
            Assert.False(f.Handle.TryRetainAfterEndOfFile());
            Assert.False(f.Handle.CanSwapTo(HandleFixture.Request("B")));
            Assert.False(await f.Handle.SwapToAsync(HandleFixture.Request("B"), CancellationToken.None));
        });
        Case("R046 parked Q cancels preparation and never reopens B", async () =>
        {
            await using var f = new ServiceFixture();
            f.Settings.Playback.AutoPlayNextEpisode = true;
            var running = f.BeginContinuable();
            await f.WaitUntilStarted();
            f.EndNative();
            var a = await running;
            Assert.NotNull(a.Continuation);
            f.NativeHandle.Dispatch(LibMpvNative.EventShutdown);
            var rejected = f.BeginContinuable("B", retain: false, continuation: a.Continuation);
            await ExpectCanceled(rejected);
            f.ObservedExpectedFailure(rejected);
            await a.Continuation!.DisposeAsync();
            Assert.Equal(1, f.BackendStarts);
            Assert.False(f.Service.IsPlaying);
            Assert.Equal(1, f.NativeHandle.Native.DestroyCalls);
        });
        Case("R046 incompatible successor intentionally replaces rather than canceling on own cleanup", async () =>
        {
            await using var f = new ServiceFixture();
            f.Settings.Playback.AutoPlayNextEpisode = true;
            var running = f.BeginContinuable();
            await f.WaitUntilStarted();
            f.EndNative();
            var a = await running;
            Assert.NotNull(a.Continuation);
            f.Settings.Mpv.Backend = Momoka.Configuration.MpvBackendKind.ExternalMpv;
            var replacement = new EndedHandle();
            f.NextBackendStart = (_, _) => Task.FromResult<IPlaybackHandle>(replacement);
            var next = f.BeginContinuable("B", retain: false, continuation: a.Continuation);
            await f.WaitUntilStarted("B");
            await a.Continuation!.DisposeAsync();
            Assert.Equal(2, f.BackendStarts);
            Assert.False(replacement.Stopped);
            replacement.End();
            await next;
            Assert.Equal(1, replacement.Disposes);
        });
        Case("R046 rejected loadfile fallback failure still releases retained old handle", async () =>
        {
            await using var f = new ServiceFixture();
            f.Settings.Playback.AutoPlayNextEpisode = true;
            var running = f.BeginContinuable();
            await f.WaitUntilStarted();
            f.EndNative();
            var a = await running;
            Assert.NotNull(a.Continuation);
            f.NativeHandle.Native.LoadResult = _ => -12;
            f.NextBackendStart = (_, _) => Task.FromException<IPlaybackHandle>(new IOException("anonymous fallback fails"));
            var next = f.BeginContinuable("B", retain: false, continuation: a.Continuation);
            try { await next; throw new AssertionException("expected failed fallback"); }
            catch (IOException) { }
            f.ObservedExpectedFailure(next);
            await a.Continuation!.DisposeAsync();
            Assert.Equal(1, f.NativeHandle.Native.DestroyCalls);
            Assert.False(f.Service.IsPlaying);
        });
        Case("R046 old lease disposal after B parks cannot stop B", async () =>
        {
            await using var f = new ServiceFixture();
            f.Settings.Playback.AutoPlayNextEpisode = true;
            var running = f.BeginContinuable();
            await f.WaitUntilStarted();
            f.EndNative();
            var a = await running;
            var next = f.BeginContinuable("B", continuation: a.Continuation);
            await f.WaitUntilStarted("B");
            f.NativeHandle.Ready();
            f.EndNative();
            var b = await next;
            Assert.NotNull(b.Continuation);
            await a.Continuation!.DisposeAsync();
            Assert.Equal(0, f.NativeHandle.Native.DestroyCalls);
            Assert.False(b.Continuation!.Lifetime.IsCancellationRequested);
            await b.Continuation.DisposeAsync();
            Assert.Equal(1, f.NativeHandle.Native.DestroyCalls);
        });
        Case("R046 Stop and dispose and source revocation concurrent close exactly once", async () =>
        {
            await using var f = new ServiceFixture();
            f.Settings.Playback.AutoPlayNextEpisode = true;
            var running = f.BeginContinuable();
            await f.WaitUntilStarted();
            f.EndNative();
            var a = await running;
            var stopping = Task.Run(() => f.Service.StopAsync());
            var disposing = Task.Run(async () => await a.Continuation!.DisposeAsync());
            f.RevokeSource();
            await Task.WhenAll(stopping, disposing);
            Assert.Equal(1, f.NativeHandle.Native.DestroyCalls);
            Assert.False(f.Service.IsPlaying);
        });
        Case("R046 parked handle refuses stale scoped shader transaction", async () =>
        {
            await using var f = new ServiceFixture();
            f.Settings.Playback.AutoPlayNextEpisode = true;
            var running = f.BeginContinuable();
            await f.WaitUntilStarted();
            f.EndNative();
            var a = await running;
            var writes = f.NativeHandle.Native.SetAttempts;
            Assert.False(await f.Service.SetShaderGroupAsync(null));
            Assert.Equal(writes, f.NativeHandle.Native.SetAttempts);
            await a.Continuation!.DisposeAsync();
        });
        Case("R046 canceled successor before service admission leaves caller cleanup", async () =>
        {
            await using var f = new ServiceFixture();
            f.Settings.Playback.AutoPlayNextEpisode = true;
            var running = f.BeginContinuable();
            await f.WaitUntilStarted();
            f.EndNative();
            var a = await running;
            var next = f.BeginContinuable("B", retain: false, token: new CancellationToken(true), continuation: a.Continuation);
            await ExpectCanceled(next);
            f.ObservedExpectedFailure(next);
            Assert.Equal(1, f.BackendStarts);
            await a.Continuation!.DisposeAsync();
            Assert.False(f.Service.IsPlaying);
        });
        Case("R046 custom configuration context never opts into EOF retention", async () =>
        {
            await using var f = new HandleFixture();
            var signature = new PlaybackLaunchSignature(VideoPipelineKind.Standalone, [], [], [], []) { UsesCustomConfig = true };
            var context = new LibMpvHandle(f.Native.Context, null, signature, _ => signature);
            var status = typeof(LibMpvHandle).GetField("_status", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            status.SetValue(context, new PlayerStatus { Loaded = true });
            var exit = (TaskCompletionSource<PlaybackExit>)typeof(LibMpvHandle).GetField("_exit", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(context)!;
            exit.SetResult(new PlaybackExit(PlaybackEndReason.EndOfFile, 100, 0, null));
            typeof(LibMpvHandle).GetField("_finishedReason", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(context, PlaybackEndReason.EndOfFile);
            Assert.False(context.TryRetainAfterEndOfFile(), "custom configs do not use same-signature inline reuse");
        });
        Case("R046 source canceled in retention boundary does not leak or deadlock registration", async () =>
        {
            await using var f = new ServiceFixture();
            f.Settings.Playback.AutoPlayNextEpisode = true;
            f.Handle.BeforeRetention = f.RevokeSource;
            var running = f.BeginContinuable();
            await f.WaitUntilStarted();
            f.EndNative();
            var result = await running;
            if (result.Continuation is { } lease) await lease.DisposeAsync();
            Assert.Equal(PlaybackEndReason.EndOfFile, result.Exit.Reason);
            Assert.Equal(1, f.NativeHandle.Native.DestroyCalls);
            Assert.False(f.Service.IsPlaying);
        });
        Case("R046 lease Dispose while next request waits for gate cannot wait for B duration", async () =>
        {
            await using var f = new ServiceFixture();
            f.Settings.Playback.AutoPlayNextEpisode = true;
            var running = f.BeginContinuable();
            await f.WaitUntilStarted();
            f.EndNative();
            var a = await running;
            using var afterSwap = new CommandPause();
            f.Handle.AfterSwap = afterSwap;
            var next = Task.Run(() => f.BeginContinuable("B", retain: false, continuation: a.Continuation));
            await afterSwap.WaitAsync();
            var release = a.Continuation!.DisposeAsync().AsTask();
            await release.WaitAsync(TimeSpan.FromSeconds(2));
            afterSwap.Release();
            await f.WaitUntilStarted("B");
            Assert.Equal(0, f.NativeHandle.Native.DestroyCalls);
            f.NativeHandle.Ready();
            f.EndNative();
            await next;
            Assert.Equal(1, f.NativeHandle.Native.DestroyCalls);
        });
        Case("R046 superseded delayed successor cannot consume or stop newer parked B", async () =>
        {
            await using var f = new ServiceFixture();
            f.Settings.Playback.AutoPlayNextEpisode = true;
            var first = f.BeginContinuable();
            await f.WaitUntilStarted();
            f.EndNative();
            var a = await first;
            using var held = new CommandPause();
            f.Handle.AfterHandOver = held.Block;
            var old = Task.Run(() => f.BeginContinuable("superseded", retain: false, continuation: a.Continuation));
            await held.WaitAsync();
            var latest = f.BeginContinuable("B", continuation: a.Continuation);
            await f.WaitUntilStarted("B");
            f.NativeHandle.Ready();
            f.EndNative();
            var b = await latest;
            Assert.NotNull(b.Continuation);
            held.Release();
            await ExpectCanceled(old);
            // Task.Run unwraps the actual task; remove only that observed expected failure from cleanup.
            f.RemoveObservedExpectedFailureByState();
            Assert.True(f.Service.IsPlaying, "late old request must not clear parked B");
            Assert.Equal(0, f.NativeHandle.Native.DestroyCalls);
            Assert.False(b.Continuation!.Lifetime.IsCancellationRequested);
            await a.Continuation!.DisposeAsync();
            await b.Continuation.DisposeAsync();
            Assert.Equal(1, f.NativeHandle.Native.DestroyCalls);
        });
        Case("R046 delayed local stop cannot send quit to a reused server window", async () =>
        {
            await using var f = new ServiceFixture();
            var first = f.BeginContinuable(retain: false);
            await f.WaitUntilStarted();
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            f.Handle.StopBoundary = async stop =>
            {
                f.Handle.StopBoundary = null;
                entered.SetResult();
                await resume.Task;
                try { await stop(); }
                finally { stopped.SetResult(); }
            };
            var local = f.BeginLocal();
            Task<PlaybackResult> next;
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                next = f.BeginContinuable("B", retain: false);
                await f.WaitUntilStarted("B");
                f.NativeHandle.Ready();
            }
            finally { resume.SetResult(); }
            await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var quitB = f.NativeHandle.Native.Commands.Any(command => command.File == "B" && command.Arguments[0] == "quit");
            f.EndNative();
            await first;
            await next;
            await ExpectCanceled(local);
            f.ObservedExpectedFailure(local);
            Assert.Equal(1, f.BackendStarts, "B must reuse the original handle");
            Assert.False(quitB, "the original local request must not send quit to B");
        });
        Case("R046 superseded local cleanup cannot destroy a newer parked server window", async () =>
        {
            await using var f = new ServiceFixture();
            f.Settings.Playback.AutoPlayNextEpisode = true;
            var first = f.BeginContinuable(retain: false);
            await f.WaitUntilStarted();
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            f.Handle.StopBoundary = async _ =>
            {
                // Isolate post-gate cleanup from the independently covered deferred quit.
                f.Handle.StopBoundary = null;
                entered.SetResult();
                await resume.Task;
            };
            var local = f.BeginLocal();
            PlaybackResult b;
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                var next = f.BeginContinuable("B");
                await f.WaitUntilStarted("B");
                f.NativeHandle.Ready();
                f.EndNative();
                b = await next;
            }
            finally { resume.SetResult(); }
            await first;
            await ExpectCanceled(local);
            f.ObservedExpectedFailure(local);
            Assert.NotNull(b.Continuation);
            Assert.True(f.Service.IsPlaying, "B must remain parked after the old request is canceled");
            Assert.Equal(0, f.NativeHandle.Native.DestroyCalls);
            await b.Continuation!.DisposeAsync();
            Assert.Equal(1, f.NativeHandle.Native.DestroyCalls);
        });
        Case("R046 superseded local plan cannot capture B as its predecessor", async () =>
        {
            await using var f = new ServiceFixture();
            var first = f.BeginContinuable(retain: false);
            await f.WaitUntilStarted();
            using var planning = new CommandPause();
            f.Settings.Audio.PassthroughCodecs = new PausedPassthroughCodecs(planning);
            var local = Task.Run(() => f.BeginLocal());
            Task<PlaybackResult> next;
            try
            {
                // Option construction in the actual planner happens after local admission and before it reads the predecessor.
                await planning.WaitAsync();
                next = f.BeginContinuable("B", retain: false);
                await f.WaitUntilStarted("B");
                f.NativeHandle.Ready();
            }
            finally { planning.Release(); }
            await ExpectCanceled(local.WaitAsync(TimeSpan.FromSeconds(5)));
            f.RemoveObservedExpectedFailureByState();
            var quitB = f.NativeHandle.Native.Commands.Any(command => command.File == "B" && command.Arguments[0] == "quit");
            f.EndNative();
            await first;
            await next;
            Assert.Equal(1, f.BackendStarts, "B must reuse the original handle");
            Assert.False(quitB, "the canceled local plan must not capture or stop B");
        });
        foreach (var parked in new[] { false, true })
        {
            Case($"R046 current local request replaces a {(parked ? "parked" : "playing")} server window", async () =>
            {
                await using var f = new ServiceFixture();
                f.Settings.Playback.AutoPlayNextEpisode = parked;
                var first = f.BeginContinuable();
                await f.WaitUntilStarted();
                PlaybackContinuation? continuation = null;
                if (parked)
                {
                    f.EndNative();
                    continuation = (await first).Continuation;
                    Assert.NotNull(continuation);
                }
                var replacement = new EndedHandle();
                f.NextBackendStart = (_, _) => Task.FromResult<IPlaybackHandle>(replacement);
                var local = f.BeginLocal();
                await f.WaitUntilStarted("local");
                Assert.Equal(1, f.NativeHandle.Native.DestroyCalls);
                if (continuation is not null) await continuation.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));
                Assert.False(replacement.Stopped);
                replacement.End();
                var result = await local;
                Assert.Equal(PlaybackEndReason.EndOfFile, result.Exit.Reason);
                Assert.Equal(parked ? PlaybackEndReason.EndOfFile : PlaybackEndReason.Stopped, (await first).Exit.Reason);
                Assert.Equal(2, f.BackendStarts);
                Assert.Equal(1, replacement.Disposes);
            });
        }
        Case("R046 lease queued behind a successor stops waiting when the successor claims it", async () =>
        {
            await using var f = new ServiceFixture();
            f.Settings.Playback.AutoPlayNextEpisode = true;
            var running = f.BeginContinuable();
            await f.WaitUntilStarted();
            f.EndNative();
            var a = await running;
            var gate = (SemaphoreSlim)typeof(PlaybackService).GetField("_gate", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(f.Service)!;
            await gate.WaitAsync();
            Task<PlaybackResult> next;
            Task release;
            try
            {
                next = f.BeginContinuable("B", retain: false, continuation: a.Continuation);
                // BeginContinuable can still be preparing metadata/audio. This case is specifically
                // release BEHIND a successor: observe its actual semaphore waiter before enqueueing
                // lease disposal, rather than assuming Task creation established queue order.
                var waiterHead = typeof(SemaphoreSlim).GetField("m_asyncHead", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                    ?? throw new AssertionException("Pinned .NET semaphore waiter boundary changed; review fixture");
                var waiting = System.Diagnostics.Stopwatch.StartNew();
                while (waiterHead.GetValue(gate) is null)
                {
                    if (waiting.Elapsed > TimeSpan.FromSeconds(3)) throw new AssertionException("Successor did not reach the held player gate");
                    await Task.Delay(2);
                }
                release = a.Continuation!.DisposeAsync().AsTask();
            }
            finally { gate.Release(); }
            await release.WaitAsync(TimeSpan.FromSeconds(2));
            await f.WaitUntilStarted("B");
            Assert.Equal(0, f.NativeHandle.Native.DestroyCalls);
            f.NativeHandle.Ready();
            f.EndNative();
            await next;
        });
        Case("R046 external backend EOF retains neither handle nor lease", async () =>
        {
            await using var f = new ServiceFixture();
            f.Settings.Playback.AutoPlayNextEpisode = true;
            f.Settings.Mpv.Backend = MpvBackendKind.ExternalMpv;
            var running = f.BeginContinuable();
            await f.WaitUntilStarted();
            f.EndNative();
            var result = await running;
            Assert.Null(result.Continuation);
            Assert.Equal(1, f.NativeHandle.Native.DestroyCalls);
        });
        Case("R046 integrated composition handle never opts into natural window retention", async () =>
        {
            await using var f = new HandleFixture();
            var integrated = new LibMpvHandle(f.Native.Context, new InertSurface(), null, null);
            Assert.False(integrated.TryRetainAfterEndOfFile());
            Assert.Equal(0, f.Native.ForbiddenCalls);
        });
        Case("R046 EOF then Q before retention returns an admission veto instead of reopening B", async () =>
        {
            await using var f = new ServiceFixture();
            f.Settings.Playback.AutoPlayNextEpisode = true;
            f.Handle.BeforeRetention = () => f.NativeHandle.Dispatch(LibMpvNative.EventShutdown);
            var running = f.BeginContinuable();
            await f.WaitUntilStarted();
            f.EndNative();
            var a = await running;
            Assert.Equal(PlaybackEndReason.EndOfFile, a.Exit.Reason);
            Assert.NotNull(a.Continuation, "a closed native context must veto automatic continuation even when not retained");
            Assert.True(a.Continuation!.Lifetime.IsCancellationRequested);
            var next = f.BeginContinuable("B", retain: false, continuation: a.Continuation);
            await ExpectCanceled(next);
            f.ObservedExpectedFailure(next);
            await a.Continuation.DisposeAsync();
            Assert.Equal(1, f.BackendStarts);
            Assert.Equal(1, f.NativeHandle.Native.DestroyCalls);
            Assert.False(f.Service.IsPlaying);
        });
        Case("R046 admitted successor startup error returns selected-source failure without automatic fallback", async () =>
        {
            await using var f = new ServiceFixture();
            f.Settings.Playback.AutoPlayNextEpisode = true;
            var running = f.BeginContinuable();
            await f.WaitUntilStarted();
            var nativeBeforeRetention = f.NativeHandle.NativeGeneration;
            f.EndNative();
            var a = await running;
            Assert.NotNull(a.Continuation);
            Assert.Equal(nativeBeforeRetention + 1, f.NativeHandle.NativeGeneration, "EOF retention fences the completed A file");
            var replacement = new EndedHandle();
            string? requestedSource = null;
            f.NextBackendStart = (request, _) =>
            {
                requestedSource = request.MediaSourceId;
                replacement.End();
                return Task.FromResult<IPlaybackHandle>(replacement);
            };
            var serviceGeneration = f.Service.Generation;
            var nativeGeneration = f.NativeHandle.NativeGeneration;
            var next = f.BeginContinuable("B", retain: false, continuation: a.Continuation, alternateSource: true);
            await f.WaitUntilStarted("B");
            Assert.Equal(serviceGeneration + 1, f.Service.Generation, "B still owns one new Service attempt");
            // EOF retention already advanced A. HandOver is inert for an already-ended file;
            // B's actual Swap advances once more, not two times after the retained generation.
            Assert.Equal(nativeGeneration + 1, f.NativeHandle.NativeGeneration, "Swap advances from the retained EOF generation");
            Assert.Equal(nativeBeforeRetention + 2, f.NativeHandle.NativeGeneration, "retention plus Swap fence both files");
            f.NativeHandle.Dispatch(LibMpvNative.EventStartFile);
            f.EndNative(LibMpvNative.EndFileError);
            PlaybackResult result;
            try { result = await next; }
            catch (OperationCanceledException)
            {
                f.ObservedExpectedFailure(next);
                throw new AssertionException("normal selected-source failure cleanup was mistaken for user closing the predecessor");
            }
            // ff31c732: the user, not the player, chooses another media version. The injected
            // alternative succeeds if called, so Error/null/one-start explicitly reject auto fallback.
            Assert.Equal(PlaybackEndReason.Error, result.Exit.Reason);
            Assert.True(result.Exit.IsFailure);
            Assert.Null(result.Continuation, "a failed non-retaining B cannot park another lease");
            Assert.Null(requestedSource, "no alternative source may reach the backend factory");
            Assert.Equal(1, f.BackendStarts, "only A starts a backend; B reuses and fails its selected source");
            Assert.Equal(1, f.NativeHandle.Native.DestroyCalls);
            Assert.Equal(0, replacement.Disposes, "the unused alternative is not adopted or disposed");
            Assert.False(replacement.Stopped);
            Assert.False(f.Service.IsPlaying);
            Assert.Equal(0, f.Http.Calls);
            await a.Continuation!.DisposeAsync();
            await a.Continuation.DisposeAsync();
            Assert.Equal(1, f.NativeHandle.Native.DestroyCalls, "late predecessor disposal remains idempotent");
            Assert.Equal(1, f.BackendStarts);
            Assert.Equal(0, replacement.Disposes);
        });
        return Run();
    }
    private static async Task ExpectCanceled(Task work)
    {
        try { await work; throw new AssertionException("expected cancellation"); }
        catch (OperationCanceledException) { }
    }

    private sealed class PausedPassthroughCodecs(CommandPause planning) : List<string>, IEnumerable<string>
    {
        IEnumerator<string> IEnumerable<string>.GetEnumerator()
        {
            planning.Block();
            return GetEnumerator();
        }
    }

    private static void Case(string name, Func<Task> work) => Test(name, () => work().WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult());
}
