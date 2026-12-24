# Reports, cadence and transport security

## Progress reports

- Endpoints: `Sessions/Playing`, `Sessions/Playing/Progress`, `Sessions/Playing/Stopped`, through `EmbyClient`.
- **One body shape serves all three** (`Emby/PlaybackReport.cs`) because Emby ignores unknown fields. `EventName` is `timeupdate` / `pause` / `unpause`; `PlayMethod` is always `DirectStream`.
- Final-stop `Failed` comes from `PlaybackExit.IsFailure`, true only for `PlaybackEndReason.Error`. User quit, client stop and EOF are not failures.
- Reports have a five-second cancellation deadline; this is not server-side idempotency and does not prove a timed-out write was rejected. Per attempt, progress/pause/threshold-stop/final-stop reports are serialized; a successful threshold stop suppresses later ones.
- `MarkedWatched` reflects a successful write-back, not merely the threshold decision.

## Cadence evidence

`PlaybackReportCadence.For` is the authority; `PlaybackTests` pins the values.

- Emby Web 4.10.1.0 uses a 10-second progress timer; its `shouldSkipProgressReport` also floors `timeupdate` at 10 seconds (a ≥5-second jump may send early).
- Jellyfin Web 10.10.7 uses the same 10-second timer; `jellyfin-apiclient` 1.11.0 applies a 10-second `timeupdate` floor.
- 飞牛影视's official frontend 0.9.8 uses `PLAYER_RECORD_INTERVAL` = 15 seconds.
- Plex Web is closed-source minified; the 10-second cadence is a user ruling (2026-11-24), not a source conclusion.
- 飞牛音乐 has no progress/pause/stop reporting; it only emits `track_play` at start, so no timer is scheduled (user ruling 2026-11-25).
- `ProgressReportIntervalSeconds` is retired; `PlaybackService.ReportIntervalOverride` is an internal fixture seam.

## Credential and loopback transport

- `EmbyUrl.Stream` carries no `api_key`; `PlaybackHttpTransport` owns the authenticated GET/HEAD resources.
- Both backends receive only anonymous random-port loopback capability URLs plus cleared native `http-header-fields` and `http-proxy`. Credentials never enter native state, URLs, process arguments or logs.
- Same-origin redirects retain headers. Leaving that origin drops every supplied header for the rest of the chain, including a later return to the original origin. Initial foreign resources get no authentication.
- External startup verifies the child PID before IPC loading and never puts resources in process arguments; failed startup transport stops startup and never falls back to credentials in arguments or temporary files.
- Range/If-Range and relevant length/range/content metadata are forwarded without whole-file buffering. A native disconnect cancels that single upstream request; Stop/Dispose cancel transport before waiting for native shutdown.
- Inline swap assigns a fresh file owner and retires the prior transport after the replacement load command. Track reads/events reverse-map external filenames to the service's original subtitle identity; dynamic HTTP `sub-add`/`audio-add` use the same owner.
- Authenticated HLS, DASH and nested playlists are unsupported. Recognized extensions, content types and cleartext signatures fail instead of exposing relative loopback resources or restoring credentials to absolute references.
- Upstream uses .NET system proxy/certificate validation; custom mpv HTTP options do not configure it. This is not real-server acceptance or support for authenticated nested streams.

## External IPC

- `EnableIpc=false` disables observation/control/progress, not the authenticated startup/quit transport. Failure to establish that transport stops startup.
- IPC validates the child PID before authentication; process exit must not cancel a buffered final `loadfile` reply.
- The channel does not defend against malicious code already running as the same user.

## Tests

`PlaybackHttpTransportTests` covers the external header boundary, inline-swap header clearing and custom-config isolation; `HttpRedirectTests` covers cross-origin rules; `PlaybackTests` covers cadence and body rules.
