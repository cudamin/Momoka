# Transport, credentials and errors

`PlexHttp` owns the HTTP API transport for Plex. Use `PlexEndpoint` for media-server API paths. The shared `EmbyRealtimeConnection` owns the Plex notification WebSocket, including connection, rejection of redirects and reconnection. `PlexRealtimeProtocol` interprets notification events. [Shared connection](../../../../src/Momoka.Core/Emby/EmbyRealtimeConnection.cs) · [Plex notification events](../../../../src/Momoka.Core/Media/PlexRealtimeProtocol.cs)

## 地址归一

`PlexEndpoint.TryNormalize` 先从原始 authority 判断端口是否被显式写出（在 `/`、`\`、`?` 或 `#` 之前）。只有 IPv6 字面量闭合方括号后的冒号才算它的端口。`Uri.Authority` 会丢掉显式的 scheme 默认端口，所以不能回答这个问题；让 `Uri` 校验并提供数字端口。把 `Uri.Host` 原样交给 `UriBuilder`，不要给 IPv6 主机再套一对方括号。

纯 HTTP 主机不带端口用 32400；显式 HTTP 端口（含 80）优先。HTTPS 不带端口保留 443。反向代理路径保留，浏览器专用的 `/web` 或 `/web/index.html` 后缀剥掉，userinfo 拒绝。`PlexEndpoint.ToDisplayString` 保留 HTTP `:80`，让 normalize → display → normalize 稳定往返；`EmbyServerAddress` 中共享的显示调用把 Plex 分支委托给这个函数，也同样保留 `:80`。离线用例用占位 DNS、IPv4 与 IPv6 地址覆盖纯函数与直接/共享显示往返，不经过传输或账号交换。

## Headers

| Header | Sent when | Why |
| --- | --- | --- |
| `X-Plex-Token` | A token is available | The credential. Never a query string, never a log line, never a launch argument. |
| `X-Plex-Client-Identifier` | Always, when known | Stable across restarts, so the server attributes a stream to this device instead of inventing a player per launch. Comes from `DeviceIdentity.DeviceId`. |
| `X-Plex-Product`, `X-Plex-Platform`, `X-Plex-Version` | Always | Plex's own product identification. |
| `Accept: application/json` | Always | Plex defaults to XML; JSON is what this client parses. |

`MediaServerHeaders.Create(device, token, MediaServerKind.Plex)` returns the token and the client
identifier for **playback** — that list is attached only by `PlaybackHttpTransport` to its upstream
request. mpv/libmpv and `mpv.exe` receive anonymous random-port loopback URLs and no native headers or
proxy; the file is fetched with the same credentials and no query string.

The transport sends a token only when one is given. `GET /identity` is called with `PlexCall.Anonymous`,
and the test suite pins that no token reaches it.

## Where a request may go

- Server requests stay on the server's own origin, and `PlexEndpoint.Api` / `Special` refuse a relative
  path that would leave it or climb out of the base path.
- Redirects are followed at most three times, and **only** within the same scheme, host and port. A
  redirect that changes origin ends the request instead of replaying the token at the new host. A
  non-`GET` redirect that is not 307/308 is refused rather than replayed with a changed method.
- Account sign-in and the conditional nonAnonymousAccount profile read use the fixed account authority
  inside `PlexHttp`. Sign-in sends the password in the body; `GET /api/v2/user` sends only token headers
  and validates the bare current account identity and explicit anonymous flag. Both reject foreign
  redirects, and neither accepts a caller-provided authority or path.

## Credentials at rest

The Plex account password and the resulting token go into the existing DPAPI vault
(`CredentialVault` / `ISecretProtector`) under the same `AccountProfile` as every other backend. There is
no Plex-specific store. The token is written to `AccountProfile.ProtectedAccessToken`; the password to
`ProtectedPassword` when 「记住密码」 is on.

A Plex server does not describe its users, so the account id and name are carried on
`PlexConnection` (`EmbyConnection.UserId` / `UserName`) rather than fetched. Restore validates them by
calling the server root with the saved token: a 401 there means the token is no longer good for that
server, which is the same contract `EmbyTokenExpiredException` has for Emby.

## Errors

| Condition | Raised | Message policy |
| --- | --- | --- |
| 401 | `PlexApiException` with `IsTokenExpired` | Locally generated; the session re-authenticates once, then `PlexMediaAdapter.Translate` turns it into `EmbyTokenExpiredException`. |
| 403 | `PlexApiException` with `IsAuthenticationFailure` | Locally generated. |
| 404 | `PlexApiException` | Locally generated; the path is not echoed. |
| Other non-2xx | `PlexApiException` with the status only | The response body and `ReasonPhrase` may echo the request credentials, so neither is read into the message. |
| Timeout / connection failure | `PlexApiException` | 「连接 Plex 服务器超时」 / 「无法连接 Plex 服务器」. |
| Caller cancelled | `OperationCanceledException` | Preserved as cancellation, not translated into a transport failure. |

Server error bodies are never surfaced, logged or used to build a message. `PlexMediaTests` and
`PlexProtocolTests` pin this with a fixture that puts the token in both the body and the reason phrase.

## Response shape

- Server answers are wrapped in `MediaContainer`; `PlexClient.RootAsync` unwraps it. The v2 account
  success response is a bare object: read `id`, `authToken` and `username` (or `title`) from that same
  object, never combine a top-level token with a nested `user`. The current official auth form passes
  the response through; the official desktop UserModel declares integer `id` and string profile fields.
  See [official static evidence](v2-login-official-evidence.json). Numeric XML-string coercion below
  belongs to PMS metadata, not account authentication. String account ids / legacy signin envelopes
  have no evidence here and are rejected rather than guessed.
- Numeric and boolean attributes arrive as **strings** as often as numbers (`"viewCount": "0"`,
  `"default": "1"`). Read them through `Text` / `Number` / `Integer` / `Flag`, never with a typed
  deserialiser.
- The item array is named after its contents: `Metadata`, `Directory` or `Video`. Read all three.
- Paging is `X-Plex-Container-Start` / `X-Plex-Container-Size` **headers**, and the totals come back as
  `totalSize` / `size` on the container.
