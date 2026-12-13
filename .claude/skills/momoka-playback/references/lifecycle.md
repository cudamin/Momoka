# Playback lifecycle contracts

Detail behind the one-line lifecycle rules in the main skill. Read this when touching the gate, leases, inline swap or ordered shutdown.

## Attempt and gate ordering

- A `PlayingAttempt` owns one handle, one `PlaybackRequest`, its playback generation and track state. Automatic callers add an EOF continuation lease; ordinary playback does not.
- `PlaybackService` receives a backend factory, not an instance, so the choice stays per play.
- A local replacement may request stop before taking the gate because an active predecessor still owns it. The built-in handle admits the stop against the predecessor's native file generation and commits to closing before another file can take over.
- After taking the gate, the service rechecks both the predecessor handle and the playback generation before claiming a parked lease or releasing the window. A delayed stop must not act on a possible successor.
- A consumed old lease cannot stop or wait for the next playback, even when the successor later parks on the same handle. Only the current holder may release a parked handle.
- Natural EOF retention needs a reusable standalone non-custom context; inline and integrated sessions establish fresh handle state.
- The [managed continuation fixture](../../../../tests/Momoka.NaturalEpisodeContinuationTests/README.md) exercises the production service with controlled endpoints, not real window/uosc/native playback.

## Shutdown deadlines

- App close keeps the dispatcher/session alive while playback drains, with a 25-second outer deadline and an explicit incomplete-report warning on timeout. That deadline is a safety margin, not proof that a timed-out write was never applied.
- Individual HTTP reports have a five-second cancellation deadline. Reports are serialized per attempt; a successful threshold stop suppresses later progress and stop reports.
- Closing must not cancel a buffered final `loadfile` reply from an external process; process exit and the IPC reply are separate events.

## Inline swap and native gate

- Inline signatures contain required pipeline options, UI/keys and the non-film baseline. Keep `start-file` subscribed; swap state and queued native commands share the native gate.
- Any failed reset, including header restoration, rejects reuse. A successful DLL binding is process-wide and cannot switch modules until restart; a failed binding does not pin the path.
- The native gate checks file generation independently of the service generation across handoff, `Swap` and destruction. An inactive retained handle cannot start a shader transaction in the native-Swap-before-service-adoption gap.
- [Momoka.ShaderCommandGenerationTests](../../../../tests/Momoka.ShaderCommandGenerationTests/README.md) runs real service/handle/gate control flow with synthetic endpoints.

## Updates and diagnostics

- `PlaybackUpdate<T>` carries playback and source generations through UI dispatch; check both when applying the callback, not only before queuing.
- Native command execution also checks file generation because inline switching reuses the handle. Shader transactions capture `IFileScopedPlayerControl.FileGeneration` before queue/reads and send it through every write and rollback.
- Native diagnostics retain severity and error codes, not raw text that can echo headers.
- External IPC validates the child PID before authentication. `EnableIpc=false` disables observation/control/progress, not the authenticated startup/quit transport; failure there stops startup and never falls back to credentials in arguments or temporary files.

## Tests

`PlaybackLifecycleTests`, `BackendLifecycleTests`, `Momoka.NaturalContinuationCallerTests`, `Momoka.ShaderCommandGenerationTests`, `MarkedWatchedSourceTests`, `R044` in `PlaybackSourceRevocationTests` and `Momoka.LibMpvEndFileTests` cover the stated boundaries. Real native cleanup time, window continuity and server-side exactly-once remain unverified.
