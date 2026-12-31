# Endpoint map: Momoka's Emby calls → Jellyfin 12.2.0

## Ordinary single-account video playlists (2026-11-12)

The main table keeps its original 12.2.0 snapshot; new source evidence is fixed server/web 10.10.7, with 10.11.1 read only to assess Move indexing. Directory uses versioned current-user Items; per-playlist `GET Playlists/{id}/Users/{userId}` returns native CanEdit, independently of administrator/collection/deletion grants. Creation `POST Playlists` sends `Name/Ids/UserId/MediaType=Video/Users=[]/IsPublic=false` JSON; add `POST Items` uses query `Ids/UserId`, remove `DELETE Items` uses `EntryIds`, Move `POST` uses member `PlaylistItemId` and zero-based `newIndex`. Empty video lists must not take Audio or public defaults. Emby's `SkipDuplicates` and `Items/Delete` are not Jellyfin parameters/routes.

Received 2xx headers confirm writes before optional creation-ID reading; sent writes without a receipt become `PlaylistWriteUncertainException` and require independent readback. Fixed files/hashes, the old Move limitation, intended snapshot-only duplicate filtering and anonymous actual-client evidence are recorded in this file. No live management write, new collaborative permission UI or real playback has been verified.

The left column is what `EmbyClient*.cs`, `EmbyServerGateway` and `EmbyUrl` call today, taken from [momoka-emby-api's endpoint list](../../momoka-emby-api/references/endpoints.md). The right column is the Jellyfin 12.2.0 route with the same purpose, from `work/jellyfin/openapi.json`. Paths are written with the specification's parameter names; the two products spell them differently (`{Id}` vs `{itemId}`, `{MediaSourceId}` vs `{routeMediaSourceId}`), which is a naming difference, not a routing one.

"Absent" means the shape does not exist in the 12.2.0 document — not that the server refuses it. See [Version drift](#version-drift-and-what-it-costs) for why that distinction matters.

## Browsing and items

| Momoka today | Jellyfin 12.2.0 | Note |
| --- | --- | --- |
| `GET /Users/{UserId}/Views` | `GET /UserViews` | `userId` is a query parameter |
| `GET /Users/{UserId}/Items` | `GET /Items` | `userId` query; see the `GetItems` behaviour change below |
| `GET /Users/{UserId}/Items/{Id}` | `GET /Items/{itemId}` | `userId` query |
| `GET /Users/{UserId}/Items/Resume` | `GET /UserItems/Resume` | `userId` query; the route name is `UserItems`, not `Items` |
| `GET /Users/{UserId}/Items/Latest` | `GET /Items/Latest` | `userId` query; returns a bare array of `BaseItemDto`, not a query-result envelope |
| `GET /Items` | `GET /Items` | unchanged; `OrderVersionsByAddedAsync` by `Ids` still works |
| `GET /Items/{Id}/Similar` | `GET /Items/{itemId}/Similar` | |
| `GET /Genres`, `GET /Years` | same | |
| `GET /Tags` | **absent** | Tags come back from `GET /Items/Filters` alongside genres and years |
| `GET /Shows/NextUp` | same | |
| `GET /Shows/Upcoming` | same | TV Upcoming: `userId`, `parentId`, paging, legal `fields` and image options only. Do not send Emby's `SortBy`, `SortOrder`, `Recursive`, item types, date filters or collection grouping. |
| `GET /Shows/{Id}/Seasons`, `/Episodes` | `GET /Shows/{seriesId}/Seasons`, `/Episodes` | |
| `POST /Items/{Id}` | `POST /Items/{itemId}` | |
| `POST /Items/{Id}/Refresh` | `POST /Items/{itemId}/Refresh` | |
| `DELETE /Items/{Id}` | `DELETE /Items/{itemId}` | Jellyfin also documents `DELETE /Items` with a body |
| `GET /Items/{Id}/Download` | `GET /Items/{itemId}/Download` | |
| `POST /Collections` | same | |
| `POST /Collections/{Id}/Items` | `POST /Collections/{collectionId}/Items` | |
| `POST /Collections/{Id}/Items/Delete` | `DELETE /Collections/{collectionId}/Items` | Member removal only; `Ids` query, never delete media. |

Jellyfin also documents `GET /Items/Filters2` next to the legacy `GET /Items/Filters`; the latter is what Momoka's `GetFilterValuesAsync` matches.

## Movie library trailers (2026-12-31)

Fixed Jellyfin Web **10.10.7**, commit `f4b8aa0ed4c5b571a3a6cc3bb027bb8ecebe5b68`, `src/controllers/movies/movietrailers.js`: `getPageData` initializes `IncludeItemTypes=Trailer`, `Recursive=true`, `SortBy=SortName`, `SortOrder=Ascending` with no `ParentId` or premiere-date cutoff. `reloadItems` calls `ApiClient.getItems(currentUserId, query)`; `topParentId` only namespaces saved browsing preferences. An empty `Items` array displays `MessageNothingHere` and `MessageNoTrailersFound`.

Its pinned `jellyfin-apiclient` **1.11.0**, commit `0595869949a6da0b9e62f6a2c4a4e349f5282109`, `src/apiClient.js` `getItems`, maps that call to `GET Users/{userId}/Items`. Momoka uses the same user-scoped item query; its existing 12.x route mapping selects `GET Items?UserId=...` on newer servers. Both versions query trailers across libraries and retain sorting, filtering and paging. Only Emby's trailer feed has the separate 180-day cutoff.

Do not infer the Web call from the name of `GET /Trailers`: fixed server 10.10.7 (`aefb9b2cffca3ccb7a95d89af0d9fb2040de6ed3`) `Jellyfin.Api/Controllers/TrailersController.cs` exposes that route, but it is not what this Web tab calls. The reported HTTP 500 came from Momoka's old `/Trailers` path with the current movie-library parent. This correction follows the fixed Web source; no real-server request, runtime probe or automated acceptance was run for this change, at the user's request. Public source snapshots are retained under `artifacts/jellyfin-trailers/upstream/`.

## Extras route exception (2026-11-11)

`EmbyClient.Extras.cs` uses `GET Items/{itemId}/SpecialFeatures?UserId=` for both the fixed 10.10.7 controller and inspected server revision `8466670`. The 10.10.7 `UserLibraryController.GetSpecialFeatures` already declares this top-level route; its user-path alias is obsolete and excluded from API discovery. Do not run this call through the generic old-version user-path map. It returns an enumerable of `BaseItemDto`, not `QueryResult`; the controller filters `GetExtras()` by `BaseItem.DisplayExtraTypes`.

The fixed 10.10.7 Web `itemDetails.js` gates the section on `SpecialFeatureCount > 0`. Momoka preserves that prerequisite, hides an actually empty playable result, retries errors and restores an attempt after reloading the detail. The extra plays its own item/file from exact zero, without inheriting the feature's queue or resume point. Offline fixtures and the native probe boundary are separate from real-server results. AdditionalParts remains a separate assessment.

## Skip markers: media segments (10.10+)

Jellyfin `ChapterInfo` carries no marker type. Since 10.10, `GET /MediaSegments/{itemId}` returns `Items[]` with `Type`, `StartTicks` and `EndTicks`. Types include `Intro`, `Outro`, `Recap`, `Preview`, `Commercial` and `Unknown`; only `Intro` and `Outro` produce skip buttons. Momoka reads segments only for playable-item details requesting `Fields=Chapters` on a supported server and treats 404 as no server markers. The player can still recognize its own chapters. Sources checked on 2026-11-03: Jellyfin master `MediaSegmentsController`, `MediaSegmentDto` and the official media-segments documentation. This was source verification, not live coverage of every server version.

## Metadata edit (fixed 10.10.7)

The native Jellyfin metadata form preserves unchanged list arrays, quotes entries containing list delimiters or quotes, and supports doubled quotes inside a quoted entry. The fixed 10.10.7 `ItemUpdateController` assigns `Tags` as an array and `SqliteItemRepository` stores them joined by `|`; commas are legitimate content. Metadata saves submit a cloned original document, close only on success, keep failed drafts and allow retries, and block closing while the request is pending.

## Images

| Momoka today | Jellyfin 12.2.0 | Note |
| --- | --- | --- |
| `GET` / `POST` / `DELETE` `/Items/{Id}/Images/{Type}` | same | |
| `GET` / `DELETE` `/Items/{Id}/Images/{Type}/{Index}` | same | |
| `GET /Items/{Id}/RemoteImages` | `GET /Items/{itemId}/RemoteImages` | |
| `GET /Images/Remote` | **absent** | The server-side proxy for a remote candidate has no documented Jellyfin equivalent; check `RemoteImages/Providers` and `RemoteImages/Download` before assuming one |
| `POST /Items/{Id}/RemoteImages/Download` | `POST /Items/{itemId}/RemoteImages/Download` | |
| `GET` / `POST` `/Users/{Id}/Images/Primary` | `GET` / `POST` `/UserImage` | `userId` query; the current user's image lives at a top-level route |
| `POST /Users/{Id}/Images/Primary/Delete` | `DELETE /UserImage` | `userId` query |

Jellyfin additionally documents a path-segment form, `GET /Items/{itemId}/Images/{imageType}/{imageIndex}/{tag}/{format}/{maxWidth}/{maxHeight}/{percentPlayed}/{unplayedCount}`, for clients that prefer not to use query parameters. Momoka's `EmbyUrl.Image` uses query parameters (`maxWidth`, `quality`, `tag`); the query form still exists in the document.

Jellyfin **requires Base64 text for both item images and user avatars**. `ImageController.SetItemImage` reads `GetFromBase64Stream(Request.Body)` in both the 10.11 source and current source. Emby item uploads remain raw bytes. Share the HTTP transport, but select the body representation by product; a matching route does not establish an identical upload contract.

## Subtitles

| Momoka today | Jellyfin 12.2.0 | Note |
| --- | --- | --- |
| `GET /Items/{Id}/RemoteSearch/Subtitles/{Language}` | `GET /Items/{itemId}/RemoteSearch/Subtitles/{language}` | |
| `POST /Items/{Id}/RemoteSearch/Subtitles/{SubtitleId}` | `POST /Items/{itemId}/RemoteSearch/Subtitles/{subtitleId}` | |
| `DELETE /Items/{Id}/Subtitles/{Index}` | `DELETE /Videos/{itemId}/Subtitles/{index}` | Moves from `Items` to `Videos` |
| `GET /Videos/{Id}/{MediaSourceId}/Subtitles/{Index}/Stream.{Format}` | `GET /Videos/{routeItemId}/{routeMediaSourceId}/Subtitles/{routeIndex}/Stream.{routeFormat}` | Same shape, different parameter names |

Jellyfin also documents `POST /Videos/{itemId}/Subtitles` (upload an external subtitle), a `.../{routeStartPositionTicks}/Stream.{routeFormat}` variant, and `GET /Videos/{itemId}/{mediaSourceId}/Subtitles/{index}/subtitles.m3u8`.

The escaping rule from the Emby skill still holds: `{subtitleId}` is a plugin-made marker and must be `Uri.EscapeDataString`-escaped.

## Playback

| Momoka today | Jellyfin 12.2.0 | Note |
| --- | --- | --- |
| `GET /Videos/{Id}/stream` (+ `Static=true`, `MediaSourceId`) | same | The document lists `static` and `mediaSourceId` |
| `POST /Sessions/Playing` | same | |
| `POST /Sessions/Playing/Progress` | same | |
| `POST /Sessions/Playing/Stopped` | same | |

Jellyfin additionally documents `POST /Sessions/Playing/Ping` (the progress heartbeat needs a `playSessionId`), `POST /Sessions/Capabilities` and `/Sessions/Capabilities/Full`. A third-party compatibility note in the scratch tree reports that official clients call the capabilities route immediately after login and treat a 404 as fatal — worth knowing if progress reporting is added, and worth verifying rather than copying.

For manual bitrate selection, `POST /Items/{itemId}/PlaybackInfo` confirms the selected source and play session. Request `GET /Videos/{itemId}/master.m3u8` with explicit video and audio limits and stop with `DELETE /Videos/ActiveEncodings`. Keep the configured base path and Jellyfin authorization header. Checked against `jellyfin/jellyfin` tag `v10.10.7`, `Jellyfin.Api/Controllers/{MediaInfoController,DynamicHlsController,HlsSegmentController}.cs`. Live transcoding remains unverified.

## User state

| Momoka today | Jellyfin 12.2.0 | Note |
| --- | --- | --- |
| `POST` / `DELETE` `/Users/{UserId}/PlayedItems/{Id}` | `POST` / `DELETE` `/UserPlayedItems/{itemId}` | No user segment |
| `POST` / `DELETE` `/Users/{UserId}/FavoriteItems/{Id}` | `POST` / `DELETE` `/UserFavoriteItems/{itemId}` | No user segment |
| `POST /Users/{UserId}/Items/{Id}/HideFromResume` | **absent** | The nearest documented lever is `POST /UserItems/{itemId}/UserData` with `UpdateUserItemDataDto`; verify against the server before relying on it |

`UserItemDataDto` keeps its name and its fields (`Played`, `PlaybackPositionTicks`, `UnplayedItemCount`, `IsFavorite`, `Likes`, …) in Jellyfin, so the existing DTO and the "no body is not a failure" rule in `PostForJsonAsync` / `DeleteForJsonAsync` carry over.

Jellyfin also documents `GET`/`POST /UserItems/{itemId}/UserData` and `POST`/`DELETE /UserItems/{itemId}/Rating` (the like/dislike pair Momoka deliberately does not expose).

## Retired: library management and environment browsing

Momoka used to call the virtual-folder write family, `/Library/VirtualFolders/Query`, `/Libraries/AvailableOptions`, `/Library/MediaFolders`, `/Library/SelectableMediaFolders`, `/ScheduledTasks*`, `/System/Configuration/{key}` and the whole `/Environment/*` group from its native library-management page. That page retired on 2026-10-16, so none of them is mapped here any more. The library routes still called are `GET /Library/VirtualFolders` (the notifications page's library picker) and `POST /Library/Refresh` (the item menu's "scan library").

## Login

| Momoka today | Jellyfin 12.2.0 | Note |
| --- | --- | --- |
| `POST /Users/AuthenticateByName` | same | |
| `GET /Users/Public` | same | |

Jellyfin also documents `GET /Users/Me` (the user behind the token), `POST /Users/AuthenticateWithQuickConnect`, `POST /Users/ForgotPassword` and `/ForgotPassword/Pin`.

`AuthenticationResult` keeps its name and shape (`User`, `SessionInfo`, `AccessToken`, `ServerId`), so the login response DTO carries over.

Momoka's native user-management page used to call `GET /Users/Query`, `POST /Users/New`, `GET`/`POST` `/Users/{Id}`, `/Users/{Id}/Policy`, `/Users/{Id}/Password`, `/Users/{Id}/Delete`, `/Users/{Id}/Configuration/Partial`, `/Users/{sourceId}/CopyData`, `/Users/CopyDataOptions` and `/Users/{Id}/Connect/Link*`. That page retired on 2026-10-16 along with its Emby-only gaps.

## System and notifications

| Momoka today | Jellyfin 12.2.0 | Note |
| --- | --- | --- |
| `GET /System/Info`, `/System/Info/Public` | same | `/System/Info` declares a stricter policy (`FirstTimeSetupOrIgnoreParentalControl`) than the default authorization; `/System/Info/Public` declares no `security` at all |
| `GET /Notifications/Types`, `/Notifications/Services/Defaults`, `POST /Notifications/Services/Test` | **absent** | Jellyfin has no notification-services API |
| `GET /Notifications/Services`, `GET`/`POST`/`DELETE` `/Notifications/Services/Configured` | **absent** | These were already Emby specification gaps; on Jellyfin the whole area is gone |
| `GET /Users` (notification user list) | `GET /Users` | Present |
| `GET /Library/VirtualFolders` (notification library list) | same | Present |

Momoka's native console used to call `GET`/`POST` `/System/Configuration`, `POST /System/Restart`, `/System/Shutdown`, `GET /System/ActivityLog/Entries`, `GET /Sessions` and `GET /Localization/Cultures`, `/Countries`. It retired on 2026-10-16.

Jellyfin also documents `/System/Info/Storage`, `/System/Endpoint`, `/System/Logs` and `/System/Ping`.

## No documented equivalent

Collecting the "absent" rows, these features have no route in the Jellyfin 12.2.0 document:

- Tag enumeration as its own endpoint (`/Tags`) — the values are still reachable through `/Items/Filters`.
- The remote-image proxy (`/Images/Remote`).
- The identification-image proxy (`/Items/RemoteSearch/Image`). Candidate text and applying a selection remain usable without requesting either proxy.
- Hiding an item from resume (`…/HideFromResume`).
- The entire notifications surface.
- `GET /Shows/Missing` — Jellyfin expresses missing episodes as a filter instead: `GET /Items` carries `isMissing` and `is4K` parameters. This is the exact inverse of the Emby situation recorded in `EmbyFilterBy`, where those two parameters are the ones Emby silently drops.

That last row is the reason this skill exists as a sibling rather than a paragraph: the same two words mean "the server ignores it" on one product and "this is the documented way" on the other.

## Jellyfin Web console routes (fixed 10.10.7)

Jellyfin Web uses `web/index.html#/dashboard`. In-document route switching uses the same `Emby.Page.show` shim as the Emby console. The admin routes are `/dashboard`, `/dashboard/settings`, `/dashboard/users`, `/dashboard/libraries{,/display,/metadata,/nfo}`, `/dashboard/playback/{transcoding,resume,streaming,trickplay}`, `/dashboard/{devices,activity,livetv,recordings}`, `/dashboard/plugins{,/catalog}`, `/dashboard/{networking,keys,logs,tasks}`, and `/metadata` for the metadata manager. Plugin pages come from `web/ConfigurationPages?enableInMainMenu=true`, not Emby's three-parameter shape. This is the Web UI surface, not a server REST contract.

## Version drift and what it costs

### Subtitle version targets (2026-11-07)

2026-11-12 local upload adds `POST Videos/{versionItemId}/Subtitles` to the fixed binding. JSON: `Data` (original-byte Base64), `Language`, `Format`, `IsForced`, `IsHearingImpaired`, no IsDefault/MediaSourceId query. Explicit EnableSubtitleManagement grants upload. Both fixed controllers await upload then queue metadata refresh before 204, unlike unconfirmed remote-download receipts. Lost/non-204 upload stays read-only; complete 204 survives tail page/source cancellation and failed readback never replays POST. Source files, hashes and offline/native boundaries are recorded above.

Fixed Jellyfin 10.10.7 (`aefb9b2cffca3ccb7a95d89af0d9fb2040de6ed3`) and 12.4 (`83d0d0e7f76e23e2e085c8ff67d28b772d35967d`) `BaseItem.GetVersionInfo` set each file source's `Id` to its own version item's GUID. Search and download use `Items/{versionItemId}/RemoteSearch/Subtitles/...`; deletion uses `Videos/{versionItemId}/Subtitles/{index}`. Their subtitle controllers consume the route ID and have no `MediaSourceId` query parameter. `UserLibraryController.GetItem` also reads that exact version, including the legacy user-prefixed forwarding route.

`ServerSubtitles` captures a nonempty GUID source ID as its Jellyfin operation target, uses it for search/download/delete/readback, and still requires a unique source with the original ID/path and unchanged complete subtitle snapshot before deletion. It never falls back to the parent item when the source is unavailable. 10.10.7 can sort a non-3D alternate ahead of a 3D main file; 12.4 prioritizes the queried item, but an explicitly chosen alternate still needs this target binding. Offline coverage exercises both DTO orders; it does not execute server sorting or real file deletion.

The same fixed controllers return 204 after catching provider failures; successful download queues metadata refresh separately. `DownloadProvidesConfirmation` therefore rejects a Jellyfin request completion as a reliable candidate receipt. The dialog keeps `Touched=false`, records `NeedsRefresh` before the automatic read, and permits only read-only recovery or closing until reopened. Read-back tracks have no remote candidate ID: a changed list is displayed and handed to the original parent, but does not claim that this candidate was installed. Anonymous dialog coverage includes unchanged, added and delayed tracks, read errors and closing/source ownership; neither fixture establishes provider/server write processing.

Jellyfin 12.0 (2026-09-07) is the release that moved the API surface this skill describes. What its notes say, verbatim where it matters:

- "Support for the legacy `/emby/` and `/mediabrowser/` addresses has been removed, and the deprecated way of signing in is now disabled, including on existing servers."
- "`GetItems` is now asynchronous and applies `recursive` when filters are requested, limited to requests that include `includeItemTypes`. The same query can return a different result set than it did on 10.11." — this lands directly on Momoka's main query in `ItemQuery`.
- "`ItemByName` responses are restricted and people are deduplicated."
- "Swashbuckle has been updated to v10, which changes the generated OpenAPI document. SDKs need to be regenerated." — so the *document* changed shape, not only the routes.
- "As a general reminder of our API support policy: if an endpoint is not listed in the OpenAPI specification it should not be used, and if an endpoint or parameter is marked obsolete it should not be used. Deprecations will normally be marked for an entire major release cycle before removal."

Removed routes named in the same notes: `POST /Users/{userId}/EasyPassword`, `GET /Items/{itemId}/CriticReviews`, `GET /Environment/NetworkShares`, `POST /System/MediaEncoder/Path`, `GET /LiveTv/Recordings/Groups/{groupId}`, and the `GET` alias of `/QuickConnect/Initiate`. Newly obsolete but still functional: `GetTrailers`, `GetArtists`, `GetAlbumArtists`, `GetArtistByName`, `GetMusicGenre`, the music-genre instant-mix routes, `GetRecordingsSeries` and the startup routes. The HLS controllers are hidden from the document.

### Why the legacy shapes are not a safe shortcut

A third-party Jellyfin client in `work/moviepilot-protocol-20260924-M8nFhS/backend-v2/app/modules/jellyfin/jellyfin.py` builds `Users/{user}/Items`, `Users/{user}/Items/Latest` and `Users/{user}/Items/Resume`, and sends `Authorization: MediaBrowser Token="…"`. It works against the servers it targets. So the Emby-shaped routes do still answer somewhere, and a "just try it" test on one server will not tell you which contract you are on.

The two readings are both true and both needed:

- **Observed**: a real client uses those paths, and Jellyfin's parser has kept the aliases.
- **Documented**: Jellyfin's stated policy is that unlisted endpoints must not be used, and 12.0 removed a batch of exactly this kind of leftover.

Choose the documented route, and when a feature has no documented route, record the server version you measured it against instead of quietly depending on the alias.

### Re-verifying the map

```bash
curl --fail --show-error --silent "http://host:8096/openapi.json" -o work/jellyfin-openapi.json
```

Then compare by structure, not by literal grep — parameter names differ between products and between Jellyfin versions, so a text search reports false gaps. Normalising every `{…}` segment to a placeholder before matching is enough to line the two documents up; that is how the tables above were produced.

The snapshot these tables come from is `work/jellyfin/openapi.json`, sha256 `bd31bb194443d1c57616fa0a8521e099b17d096b92794e471c0e0725c50949c8`, `info.version` `12.2.0`, 294 paths. Nothing in these tables has been exercised against a running Jellyfin server.
