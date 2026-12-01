<div align="center">

<img src="assets/app-icon.png" alt="Momoka app icon" width="96" height="96">

# Momoka

**An all-in-one Windows media client for playback, subscriptions, downloads, metadata scraping, and file management.**

[简体中文](README.md) · [Microsoft Store](https://apps.microsoft.com/detail/9nqjl7k0h8x0?hl=en-US&gl=US) · [GitHub Releases](https://github.com/cudamin/Momoka/releases) · [Issues and feedback](https://github.com/cudamin/Momoka/issues)

![Windows](https://img.shields.io/badge/Windows-10%201809%2B%20%7C%20x64-0078D4?style=flat-square&logo=windows)
![License](https://img.shields.io/github/license/cudamin/Momoka?style=flat-square)

</div>

## Who It Is For and Getting Started

Momoka is for Windows users who already have an Emby, Jellyfin, or fnOS Media server and want to browse and play it from one desktop app. Subscriptions, downloads, and server-side organization also require a separately hosted and configured MoviePilot instance. Local libraries can use your own TMDB API Read Access Token without a media-server sign-in.

1. Make sure your PC runs Windows 10 version 1809 or later (x64) and can reach your media server.
2. Install from the [Microsoft Store](https://apps.microsoft.com/detail/9nqjl7k0h8x0?hl=en-US&gl=US) (recommended: the Store signs and updates the app, so no SmartScreen warning), or download the installer or portable ZIP from [GitHub Releases](https://github.com/cudamin/Momoka/releases). The GitHub builds are unsigned, so Windows SmartScreen may show a warning on first launch.
3. Start Momoka, open **Settings → Servers**, add your server address, and sign in. Then select the libraries you want to browse.

## Screenshots

<table width="100%">
  <tr>
    <td width="33%" align="center" valign="top"><img src="assets/readme/home.jpg" alt="Momoka home screen with media libraries, continue watching, and recently added items" width="100%"><br><em>Libraries, continue watching, and recent additions</em></td>
    <td width="33%" align="center" valign="top"><img src="assets/readme/detail.jpg" alt="Momoka movie details with playback, media information, cast, and similar titles" width="100%"><br><em>Movie details and media information</em></td>
    <td width="33%" align="center" valign="top"><img src="assets/readme/library.gif" alt="Browsing movies, series, and subscribed content in Momoka's library" width="100%"><br><em>Library browsing demo</em></td>
  </tr>
</table>

## Features

- **Media server playback:** Connect to Emby, Jellyfin, and fnOS Media. Plex support is experimental and has not been verified against a live server. The built-in libmpv player runs embedded in the main window or in a dedicated window; Momoka can also launch a local mpv executable.
- **Subscriptions and media organization:** Connect to MoviePilot to search for resources, manage subscriptions, confirm downloads, and review organization jobs and history. AniBT helps find and check anime releases, then hands download or organization tasks to MoviePilot.
- **Library management:** Browse server libraries and, where supported by the server, edit metadata, change artwork, manage subtitles, update watched status, and work with collections or playlists.
- **Local libraries:** Create movie, television, or mixed libraries; identify files with TMDB or your connected MoviePilot service; and optionally watch folders to scrape NFO files and artwork. Videos stay in place. Local libraries offer Jellyfin-style categories, details and local playback, plus confirmed index removal or permanent source-video deletion. See [features and verification limits](docs/本机整理.md).
- **Music:** Emby, Jellyfin, fnOS Music, and Plex share a music interface and playback bar. Plex music library access and playback still need live-server verification.
- **Optional playback features:** Shaders, SVP frame interpolation integration, danmaku, subtitle selection, and real-time subtitle translation. SVP and translation are off by default. Translation requires your own service credentials and sends subtitle text to the selected provider when enabled.
- **Chapter authoring:** Mark, edit, and remove chapters during playback, then export CHP or OGM chapter files without changing the original media or server chapters.

## Download and requirements

- **Microsoft Store:** [Install Momoka](https://apps.microsoft.com/detail/9nqjl7k0h8x0?hl=en-US&gl=US) (recommended)
- **GitHub:** [Browse Releases](https://github.com/cudamin/Momoka/releases). The installer and portable ZIP are unsigned, so Windows SmartScreen may show a warning on first launch.

Requires Windows 10 version 1809 or later, x64. Emby, Jellyfin, or fnOS features require access to the corresponding media server. Resource subscriptions, downloads, and server-side organization require a separately hosted and configured MoviePilot instance. Local files can also be identified independently with your own TMDB API Read Access Token.

Verified compatibility notes: Jellyfin 10.10.7 has been checked for saved-login restoration, library reads, original-quality playback, and resume. The same scope has been checked with fnOS Media Web 0.9.8 / Service 0.8.43. Management writes have not been verified for Jellyfin or fnOS Media. Other coverage boundaries are documented in the [Jellyfin notes](docs/Jellyfin支持.md) and [fnOS notes](docs/飞牛影视.md). Plex has offline protocol and feature coverage. Connecting to, browsing, and playing media from a live Plex server still need verification. See the [Plex notes](docs/Plex支持.md). These version records are not guarantees of compatibility with every release.

## Development and verification

Momoka is built with WinUI 3, .NET 10, and libmpv. Start with the [project rules](CLAUDE.md), then use the [contribution guide](CONTRIBUTING.md), [architecture notes and document map](docs/技术文档.md), and [development and verification guide](docs/开发与验证.md).

## Acknowledgements

Momoka is a client built on the work of the open-source community and the services it connects to:

- **Playback and picture:** [mpv / libmpv](https://github.com/mpv-player/mpv) powers the player, and [uosc](https://github.com/tomasklaen/uosc) provides the standalone-mode controls. uosc, stats.lua, and some bundled shaders are distributed via the [dyphire/mpv-config](https://github.com/dyphire/mpv-config) bundle; the shaders themselves come from [Anime4K](https://github.com/bloc97/Anime4K), [ArtCNN](https://github.com/Artoriuz/ArtCNN), CfL, [ravu](https://github.com/bjin/mpv-prescalers), igv, Shiandow, an3223, and others. The bundled `libmpv-2.dll` is an LGPL build from [zhongfly/mpv-winbuild](https://github.com/zhongfly/mpv-winbuild), and the Vulkan loader comes from [Khronos](https://github.com/KhronosGroup/Vulkan-Loader).
- **Platform and components:** Microsoft's [WinUI 3 / Windows App SDK](https://github.com/microsoft/WindowsAppSDK), the .NET runtime, and [CommunityToolkit](https://github.com/CommunityToolkit/Windows); some animations and icons follow [WinUI Gallery](https://github.com/microsoft/WinUI-Gallery) and [Fluent UI System Icons](https://github.com/microsoft/fluentui-system-icons).
- **Services:** [MoviePilot](https://github.com/jxxghp/MoviePilot) connects subscriptions, downloads, and organization; Emby, Jellyfin, fnOS Media, and Plex provide the media servers; [TMDB](https://www.themoviedb.org) provides metadata, and [AniBT](https://wiki.anibt.net/docs/open-api) helps check anime releases; [DanDanPlay](https://www.dandanplay.com) and [danmu_api](https://github.com/huangxd-/danmu_api) provide danmaku; [SVP](https://www.svp-team.com) provides frame interpolation; real-time subtitle translation can use Google Cloud Translation, Microsoft Translator, or OpenAI Chat Completions-compatible services.
- **Scrobbling:** Thanks to honue and happyTonakai. Their MoviePilot plugins informed how Momoka identifies seasons on Douban and matches individual Bangumi episodes. [MoviePilot plugin sources](https://github.com/honue/moviepilot-plugins/tree/cb277b273ebfea93ba37059a6f1ca5f22233fec1)
- **Community:** Thanks to everyone who reported problems, shared suggestions, and tried new builds.

Third-party projects and services belong to their respective authors and maintainers; Momoka is not affiliated with them. See [Third-Party Notices](THIRD-PARTY-NOTICES.md) for bundled component versions, licenses, and sources.

## Privacy and license

Momoka does not include telemetry, advertising, or usage analytics. Optional media-server, danmaku, and subtitle-translation features send the information needed to provide those features. See the [privacy policy](PRIVACY.md).

Momoka's own code is licensed under [GPL-3.0-or-later](LICENSE), with a limited linking permission for specified Microsoft components. Bundled third-party components retain their own licenses; see [Third-Party Notices](THIRD-PARTY-NOTICES.md).
