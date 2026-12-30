---
name: "momoka-playback"
description: "Momoka playback: libmpv and external-mpv backends, integrated and standalone pipelines, playback planning and progress, resume, OSD, subtitles, audio tracks and source switching. Use when touching Core/Playback, Core/Mpv, PlayerViewModel, PlayerPage, or assets/mpv-ui Lua/uosc controls, including standalone menus and gestures; authorization and verification policy live in CLAUDE.md."
---

# Momoka — playback

Momoka is a WinUI 3 + .NET desktop client, unpackaged and x64, with libmpv as its built-in playback core. Work from the current checkout; names, paths and option values come from source, not old comments.

Policy lives in [CLAUDE.md](../../../CLAUDE.md): playback authorization and probe coverage, credentials, navigation, dependency upgrades and verification gates. Use [momoka-winui-shell](../momoka-winui-shell/SKILL.md) for architecture, [momoka-verification](../momoka-verification/SKILL.md) for evidence, [momoka-emby-api](../momoka-emby-api/SKILL.md) for REST; commands in [docs/开发与验证.md](../../../docs/开发与验证.md). Subdomain owners: [subtitles](../momoka-subtitles/SKILL.md), [audio](../momoka-audio-output/SKILL.md), [video](../momoka-video-output/SKILL.md), [shaders](../mpv-shader-quality/SKILL.md).

## Backend and planner

- The backend choice is per play. Everything above the `IPlaybackBackend` seam sees a request in and a handle out.
- **Write cost-sensitive code for the IPC backend.** In-process reads are synchronous and nearly free; each piped `mpv.exe` read is a round trip and wants stacking. Batching belongs to the handle, not the caller.
- `HasControlChannel` answers whether a channel opened; the external handle is always control-type. Confusing the two once reported a default snapshot (volume 100, unmuted) as a reading. No channel means position/pause unknown, not zero.
- Put new playback decisions in pure planning code. [Architecture tests](../../../tests/Momoka.ArchitectureTests/README.md) guard the compiled Planner boundary.
- Keep server-facing reporting, including the progress timer, in PlaybackService, not the UI window that started playback: the v1 timer stopped when that window closed and left the item marked playing.

## Lifecycle, generations and shutdown

- `PlaybackService.Lifecycle` owns pending requests, the active attempt and retained inline handles. A new choice cancels an unestablished backend without quitting a compatible running one.
- **The playback generation is the boundary.** Every async callback rechecks it on return and drops itself if stale; a late previous-episode result must never land in the new one. Check it when applying an update, and check file generation at native command execution because inline switching reuses the handle.
- **Cancellation is not an error.** Stop, close and episode switches cancel in-flight work; none may surface as an error notice.
- Every admitted start gets a matching stop. `ShutdownAsync` drains normal playback plus already-admitted manual watched-report pairs; `StopAsync` stays reusable. A manual start already sent keeps its chance to send the matching stop. Detail: [lifecycle contracts](references/lifecycle.md).
- Capture `EmbySessionScope` before metadata preparation and reuse it. A default management-source change must not revoke an available scope or stop its film; revoking the captured identity must reach the once-only Stop/Finish/release path even with reporting disabled. Never pair old item IDs with new credentials.
- Cross-season episode reads own one CTS in `PlayerViewModel`: release before cancelling, and keep query ownership plus play intent in results/errors/finally so an old read cannot clear the next film.
- Natural EOF retention is leased to automatic episode callers and allowed only for a reusable standalone non-custom context. A consumed lease cannot stop or wait for a successor, even on the same parked handle.
- Playlist `MPV_END_FILE_REASON_REDIRECT` (reason 5) is playlist expansion, not film end or HTTP 3xx. Keep exit state and the swap-old-event filter.

## Reporting, resume, watched

- Reports go through `EmbyClient`; one body shape serves the three `Sessions/Playing*` endpoints, with `PlayMethod=DirectStream` for the original file and `Transcode` for a server rendition. Cadence lives in `PlaybackReportCadence` and is pinned by `PlaybackTests`; body/transport detail: [reports and transport](references/reports-transport.md).
- **A control channel does not prove volume is known.** Report `VolumeLevel` only from a live `IPlayerControl` with `HasControlChannel` and `VolumeKnown` true plus a finite value; otherwise null. The initial 100 must never masquerade as a reading; `IsMuted` ignores `VolumeKnown`.
- Resume uses item user data; barely-started and nearly-finished both mean "nothing to resume". `EmbyItem.HasResumePosition` is the rule; `EmbyTests` covers both ends.
- Watched thresholds: global `MarkWatchedPercent` and `DonghuaMarkWatchedPercent`. `DonghuaRule` needs an animation genre/tag plus a matching studio from item or parent metadata; don't infer translated aliases. EOF marks watched regardless of percent.
- `MarkUnplayed` clears resume position; 「从继续观看中移除」 deliberately does not. The client method is the authority.
- Manual watched-stop takeover is gated by the target item's captured scope, not `session.Connection`; capture once before container episode lookup and retain it through the start/stop pair. A default-selection change must not redirect it, and revocation must not fall back to another account.

## Tracks, episodes, chapters

- `TrackSelection.Resolve` returns `AutoTracks(audio, subtitle)`. An empty audio-language list means no restriction but format rules still apply; a named list with no match behaves the same. A format preference may override the server default.
- `SubtitleChoice` keeps 「no suitable subtitle, let mpv's `slang` decide」 (`None`) distinct from 「explicitly no subtitles」 (`Off`). Collapsing them into one nullable is a bug.
- `SubtitleMpvConfig` turns the subtitle settings into the mpv recognition set (`slang`, `subs-match-os-language=no`, `subs-with-matching-audio`, `subs-fallback`, `subs-fallback-forced`). Planner and `PlanLocal` put the four options in `PlayerOptions`; both backends consume them, `InlineSwitch.PerFilmNames` rewrites/restores them on swap, and the launch signature excludes them. `PlanLocal` conservatively disables subtitles in `ForcedOnly` (mpv cannot block a normal track matching `slang`). mpv has only flat `slang` plus one global fallback pair: 「其他语言」 ahead of a language is honored only by client track selection, not by mpv's ordering.
- Subtitle matching uses language fields only; title hints are separate soft ranking. `其他字幕` is a subtitle wildcard, never evidence an audio language is understood. Resolve final audio before `ForeignAudioOnly`; unmatched named languages use the server/container default only when the fallback setting allows.
- `EpisodeNavigation.Step` accepts only −1/+1 and walks the supplied queue without narrowing to a season. Series/episode playback uses whole-series aired order, dated specials included; explicit user queues keep their own order and end.
- **Chapters exist twice and both are right.** Emby's scan and mpv's `chapter-list` disagree on remuxed files; mpv wins the seek bar, Emby's index wins thumbnails. Names follow mpv, images follow Emby; don't mix.
- 跳过 prefers server data and merges non-overlapping player intervals; shapes, heuristics and merge rule: [skip markers](references/skip-markers.md). Bar ticks follow whichever list arrived last.

## Output, subtitles, screenshots

Read [measured mpv/libass pitfalls and user rulings](references/mpv-pitfalls.md) before changing subtitle appearance, volume, devices, screenshots, custom `mpv.conf` or window aspect.

- Ask the shipped libmpv for a default (`option-info/<name>/default-value`, `/choices` on a bare context), not the manual. To inspect subtitles use `vo=null` plus `screenshot-to-file … subtitles`; `vo=image` writes the bare frame.
- `sub-ass-override` defaults to `scale`, so ASS/SSA ignores most appearance rows unless 外观应用范围 is forced; `sub-codepage` defaults to 自动识别.
- **Never use `dwidth`/`dheight` to shape the window**; they are VO-level and fall back to the output size. Read `video-params/aspect` (fallback `video-params/w`/`h` + `par`; explicit `video-aspect-override` wins), and keep the poll waiting for `video-params/w`. `PlaybackTests` guards the display pair.
- Screenshot format/quality rows, the constant `MpvBaseline.ScreenshotTemplate` and conditional-card rules follow the dated rulings in the reference; confirm the command result instead of assuming a file was saved.
- Integrated fullscreen/maximize, resize pause and page transitions need independent generations; a superseded resize release must not unpause the next drag. [The handoff fixture](../../../tests/Momoka.ResizeHandoffTests/README.md) runs the production methods.
- Conditional screenshot controls: keep format selection; show WebP lossless only for WebP and quality/compression only for lossy WebP; a refresh must not reset stored dependents. Follow [the visibility policy](../../../docs/rules/架构与代码规范.md#功能可用性与显隐) and [the transition checks](../momoka-verification/SKILL.md#capability-dependent-visibility).

## Shell side and interaction ownership

- `PlayerViewModel` is where playback state converges and the only VM in DI: a film keeps playing behind the library page, so state outlives navigation. Start at `PlayerPage.xaml` / `.xaml.cs`, then find the current partials.
- `PlayerPage` is a sibling `UserControl` of the navigation shell, not a `Frame` page; it hosts the integrated composition surface and owns the title bar, window controls and dragging. Standalone uses mpv's native window and uosc; don't infer one pipeline from the other.
- Keep the integrated page's 10 Hz ticker running while active: it drives `ViewModel.Tick()` (coalesced seeks, 跳过 offer, settled size checks) and pointer polling after cursor hide. `ChromeReveal.Pending == false` only means the OSD finished collapsing. Keep the idle tick cheap; never `new` elements per tick.
- Volume commands and persistence belong to the resident VM; the save delay settles independently of the page ticker so standalone/uosc saves without `PlayerPage`. Follow the audio-output skill for confirmed readings and failed writes.
- `InteractionContext` scopes delayed input to the play attempt, playback generation and item; old menus, delayed taps, speed-wheel animations and multi-command rows must not target a replacement file. Subtitle drops also hold the original page presentation generation across WinRT and `sub-add`; see [the drop fixture](../../../tests/Momoka.SubtitleDropOwnershipTests/README.md).
- Native menus use snapshot ids (`snapshot-id:index`), never bare row numbers against live lists; file boundaries discard menus and pending presses. `VideoWindowShortcuts` maps settings to mpv keys; uosc suspends host bindings while a menu owns keyboard.

## Verification

- `py tools/test-uosc.py --output <fresh-local-directory>` runs bundled uosc in the shipped libmpv Lua runtime with fake input/properties/clock. It checks behavior, not strings, and creates no window or media; real pointer/DPI/rendering acceptance stays separate.
- `tests/Momoka.Tests` references Core; put playback rules in testable code instead of moving UI predicates into Core. Suites: `PlaybackTests`, `PlaybackLifecycleTests`, `BackendLifecycleTests`, `AudioOutputTests`, `InlineSwitchTests`, `MpvUiTests`, `PlayerInteractionTests`, `PlayerVolumeGestureTests`, `PlayerPaletteTests`, `ItemDetailTests`, `StartupArgsTests`, `SettingsTests`. Register new suites in `Program.cs`.
- Fixtures: `Momoka.NaturalEpisodeContinuationTests`, `Momoka.NaturalContinuationCallerTests`, `Momoka.ShaderCommandGenerationTests`, `Momoka.LibMpvEndFileTests`, `Momoka.ResizeHandoffTests`, `Momoka.SubtitleDropOwnershipTests`; in `Momoka.Tests`, `MarkedWatchedSourceTests` and `R044` in `PlaybackSourceRevocationTests`. Evidence for those boundaries only, not clean-checkout prerequisites.
- Changing playback synchronisation: check stop/close, episode switch, auto-next, resume, reporting, write-back and cancellation. Probes only for their paths; server write-back needs CLAUDE authorization.
- `libmpv-2.dll` lives in the working-tree root, is linked by `Momoka.Shell.csproj` and copied next to the exe on publish; it is untracked, so a new worktree needs an explicit matching copy.
- **Open items:** real native cleanup time, window continuity and server-side exactly-once; real mouse input, remote servers and external mpv for the standalone probe; the unused playlist-insert tail and list-target safety/credential prerequisites.

## References

| Need | Read |
| --- | --- |
| Shutdown/lease/generation detail, inline-swap signatures, native diagnostics | [lifecycle contracts](references/lifecycle.md) |
| Report body, cadence evidence, credential/loopback/redirect/HLS rules, external IPC | [reports and transport](references/reports-transport.md) |
| Emby/Jellyfin/Plex skip markers, chapterskip heuristics, merge precedence | [skip markers](references/skip-markers.md) |
| Measured libmpv/libass defaults, subtitle appearance traps, volume/audio devices, screenshot rulings, custom mpv.conf, dwidth incidents | [mpv pitfalls](references/mpv-pitfalls.md) |
