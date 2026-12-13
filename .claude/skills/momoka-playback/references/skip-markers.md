# Skip markers: server shapes and player fallback

The 跳过 offer (`SkipSectionPlanner` / `SkipCoordinator`) prefers server markers. Player chapters fill only the kinds the server did not provide.

## Server shapes

- **Emby** writes `EmbyItem.Chapters` with `ChapterInfo.MarkerType`: an opening runs `IntroStart` → the next `IntroEnd`; the ending runs `CreditsStart` → run time. Chapter titles and lengths are not consulted.
- **Jellyfin 10.10+** answers `GET /MediaSegments/{itemId}` with `Intro` / `Outro`, both ends known. Jellyfin chapters carry no marker type, so its server half exists only through media segments.
- **Plex** answers `Marker` entries when the detail request carries `includeMarkers=1` (`intro` / `credits`). Plex chapters arrive with the same request and feed the seek bar and fallback.
- Jellyfin/Plex markers arrive as `EmbyItem.SkipMarkers`. `SkipSectionPlanner.Resolve` prefers that list; otherwise it parses Emby's chapter markers. A server-provided kind is never replaced by the player's guess.

## Player fallback (chapterskip.lua)

`ResolveFromPlayer` reads mpv's `chapter-list` with chapterskip.lua's recognition (dyphire/mpv-config):

- Titles: `OP` / `Opening` / `Intro Start` / `片头` for an opening; `ED` / `Ending` / `Credits` / `片尾` for an ending.
- Unlabelled chapter of 80–100 seconds in the first or last two chapters; the 200-second intro window and 300-second outro window decide nearness. Zero duration permits title matches but not the heuristic.
- An opening runs to the next chapter. A player ending also stops at the next chapter, not the file end, so a post-credits preview stays put.
- Two opening candidates inside the intro window: keep the second. A recap and the titles both look like openings; the titles follow the recap.

## Merge

`Merge(server, player)` drops a player section only when it overlaps a server section of the same kind. A distinct chapter survives: a chapter named Opening at 0–80 is kept even when Emby misdetects `IntroStart` at 8:55. Result stays in playing order.

## Wiring

`SkipCoordinator.UpdateSections` keeps a standing offer; `RefineChapterMarksAsync` and status chapter lists both feed it, and bar ticks follow whichever arrived last. Chapter thumbnails follow Emby's `/Items/{id}/Images/Chapter/{index}`, not mpv. `ChapterTimeline` maps position to chapter; `SkipSections` owns interval math.

## Tests

`PlaybackTests` covers Emby shapes, Jellyfin/Plex segments, missing/out-of-range ends, the title/position rules, second-opening preference, merge examples and standing-offer behaviour. Keep recognition in the pure seams, not the WinUI page.
