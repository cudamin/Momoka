<div align="center">

<img src="assets/readme/banner.jpg" alt="Momoka · Native Windows Media Client" width="100%">

**Native WinUI 3 + libmpv desktop media client for Windows**
Connect **Emby, Jellyfin, and fnOS Media** in one clean app, with optional **MoviePilot** subscription & download management.

[简体中文](README.md) · [Microsoft Store](https://apps.microsoft.com/detail/9nqjl7k0h8x0?hl=en-US&gl=US) · [GitHub Releases](https://github.com/cudamin/Momoka/releases) · [Issues](https://github.com/cudamin/Momoka/issues) · [Discussions](https://github.com/cudamin/Momoka/discussions)

[![GitHub Stars](https://img.shields.io/github/stars/cudamin/Momoka?style=flat-square&logo=github)](https://github.com/cudamin/Momoka/stargazers)
[![GitHub Release](https://img.shields.io/github/v/release/cudamin/Momoka?style=flat-square&color=0078D4)](https://github.com/cudamin/Momoka/releases)
[![Microsoft Store](https://img.shields.io/badge/Microsoft%20Store-Install-0078D4?style=flat-square&logo=microsoft)](https://apps.microsoft.com/detail/9nqjl7k0h8x0?hl=en-US&gl=US)
![Windows](https://img.shields.io/badge/Windows-10%201809%2B%20%7C%20x64-0078D4?style=flat-square&logo=windows)
![License](https://img.shields.io/github/license/cudamin/Momoka?style=flat-square)

</div>

## Screenshots

<table width="100%">
  <tr>
    <td width="33%" align="center" valign="top"><img src="assets/readme/home.jpg" alt="Momoka home screen with media libraries, continue watching, and recently added items" width="100%"><br><em>Libraries, continue watching, and recent additions</em></td>
    <td width="33%" align="center" valign="top"><img src="assets/readme/detail.jpg" alt="Momoka movie details with playback, media information, cast, and similar titles" width="100%"><br><em>Movie details, versions, and cast</em></td>
    <td width="33%" align="center" valign="top"><img src="assets/readme/library.gif" alt="Browsing movies, series, and subscribed content in Momoka's library" width="100%"><br><em>Native WinUI 3 library browsing</em></td>
  </tr>
</table>

## Why Momoka

- **True Native Windows UI:** Built with WinUI 3 and .NET 10 instead of an Electron or web wrapper—fast startup, crisp high-DPI rendering, smooth animations, and multiple dark/light themes.
- **Built-in `libmpv` Powerhouse:** Play embedded inside the main window, switch to a dedicated player window with `uosc` controls, or launch your own external `mpv`.
- **Playback bitrate**　Start with the original file. When the server supports transcoding for the current video, use the button immediately left of Subtitles to choose a lower bitrate or return to the original. Emby, Jellyfin, FN TV and Plex transcoding have offline coverage. Live server verification is pending.
- **Enthusiast Playback Upgrades:** Ships with Anime4K, ArtCNN, CfL, and ravu GPU shaders; optionally enables **SVP frame interpolation**, **danmaku** (DanDanPlay / `danmu_api`), subtitle filtering, and **real-time subtitle translation**.
- **All-in-One Self-Hosted Workflow:** Browse Emby, Jellyfin, and fnOS Media (video & music) in one place, and optionally pair with **MoviePilot** and **AniBT** to search, subscribe, confirm downloads, and track organization jobs.
- **Private & Open Source:** Zero telemetry, zero ads, zero analytics. Credentials are encrypted locally with Windows DPAPI.

## Features

| Area | Capabilities |
| --- | --- |
| **Media Servers** | Emby, Jellyfin, and fnOS Media (unified video & music experience); Plex support is experimental |
| **Playback Engine** | Built-in `libmpv` (embedded or dedicated window with `uosc`), plus external local `mpv` launch |
| **Video & Enhancements** | Bundled Anime4K / ArtCNN / ravu shaders, optional SVP interpolation, danmaku caching, Bangumi ratings |
| **Subtitles & Chapters** | Dual-subtitle preferences, custom fonts/styles, optional real-time translation (BYO API key), and CHP / OGM chapter authoring & export |
| **Subscriptions & Media Ops** | MoviePilot search, subscriptions, download confirmation, and organization history; AniBT anime release matching |
| **Library Management** | Browse libraries, edit metadata, change artwork, manage subtitles, toggle watched status, and organize collections or playlists (where supported) |

> **Privacy note on optional features:** SVP and real-time subtitle translation are disabled by default. Translation requires your own service credentials and sends subtitle text to the provider you choose when enabled.

## Getting Started

1. **Requirements:** Windows 10 version 1809 or later (x64) with access to an Emby, Jellyfin, or fnOS Media server (subscriptions and organization require a separately hosted MoviePilot instance).
2. **Install Momoka:**
   - **Microsoft Store (Recommended):** [Install from Microsoft Store](https://apps.microsoft.com/detail/9nqjl7k0h8x0?hl=en-US&gl=US) — signed and auto-updated by the Store with no SmartScreen warning.
   - **Winget (CLI):** `winget install 9NQJL7K0H8X0` (installs the signed Microsoft Store build).
   - **GitHub Releases:** [Download installer or portable ZIP](https://github.com/cudamin/Momoka/releases) — unsigned builds, so Windows SmartScreen may prompt on first launch.
3. **Connect:** Open **Settings → Servers**, enter your server URL, sign in, and pick the libraries you want to browse.

## Verified Compatibility Notes

- **Jellyfin:** `10.10.7` has been checked for saved-login restoration, library reads, original-quality playback, and resume. Management writes have not been verified. See [Jellyfin notes](docs/Jellyfin支持.md).
- **fnOS Media:** Web `0.9.8` / Service `0.8.43` has been checked for the same scope. Management writes have not been verified. See [fnOS notes](docs/飞牛影视.md).
- **Plex:** Offline protocol and feature coverage exist; connecting to, browsing, and playing media from a live Plex server still need verification. See [Plex notes](docs/Plex支持.md).

These version records reflect tested baselines and are not guarantees of compatibility with every release.

## Development and verification

Momoka is built with WinUI 3, .NET 10, and libmpv. Issues, feedback, and pull requests are welcome:

- Project rules: [CLAUDE.md](CLAUDE.md)
- Development setup & pre-commit checks: [Contribution guide](CONTRIBUTING.md)
- Architecture & verification: [Architecture overview](docs/架构总览.md) · [Development and verification guide](docs/开发与验证.md)

The main branch retired local file organization and its associated media libraries on December 5, 2026. See the [retirement notes](docs/本机整理.md).

If Momoka makes your Windows media setup better, consider giving the repository a **Star** to support ongoing development.

## Acknowledgements

Momoka is a client built on the work of the open-source community and the services it connects to:

- **Playback and picture:** [mpv / libmpv](https://github.com/mpv-player/mpv) powers the player, and [uosc](https://github.com/tomasklaen/uosc) provides the standalone-mode controls. uosc, stats.lua, and some bundled shaders are distributed via the [dyphire/mpv-config](https://github.com/dyphire/mpv-config) bundle; the shaders themselves come from [Anime4K](https://github.com/bloc97/Anime4K), [ArtCNN](https://github.com/Artoriuz/ArtCNN), CfL, [ravu](https://github.com/bjin/mpv-prescalers), igv, Shiandow, an3223, and others. The bundled `libmpv-2.dll` is an LGPL build from [zhongfly/mpv-winbuild](https://github.com/zhongfly/mpv-winbuild), and the Vulkan loader comes from [Khronos](https://github.com/KhronosGroup/Vulkan-Loader).
- **Platform and components:** Microsoft's [WinUI 3 / Windows App SDK](https://github.com/microsoft/WindowsAppSDK), the .NET runtime, and [CommunityToolkit](https://github.com/CommunityToolkit/Windows); some animations and icons follow [WinUI Gallery](https://github.com/microsoft/WinUI-Gallery) and [Fluent UI System Icons](https://github.com/microsoft/fluentui-system-icons).
- **Services:** [MoviePilot](https://github.com/jxxghp/MoviePilot) connects subscriptions, downloads, and organization; Emby, Jellyfin, fnOS Media, and Plex provide the media servers; [TMDB](https://www.themoviedb.org) provides metadata, and [AniBT](https://wiki.anibt.net/docs/open-api) helps check anime releases; [DanDanPlay](https://www.dandanplay.com) and [danmu_api](https://github.com/huangxd-/danmu_api) provide danmaku; [SVP](https://www.svp-team.com) provides frame interpolation; real-time subtitle translation can use Google Cloud Translation, Microsoft Translator, or OpenAI Chat Completions-compatible services.
- **Community:** Thanks to everyone who reported problems, shared suggestions, and tried new builds.

Third-party projects and services belong to their respective authors and maintainers; Momoka is not affiliated with them. See [Third-Party Notices](THIRD-PARTY-NOTICES.md) for bundled component versions, licenses, and sources.

## Privacy and license

Momoka does not include telemetry, advertising, or usage analytics. Optional media-server, danmaku, and subtitle-translation features send the information needed to provide those features. See the [privacy policy](PRIVACY.md).

Momoka's own code is licensed under [GPL-3.0-or-later](LICENSE), with a limited linking permission for specified Microsoft components. Bundled third-party components retain their own licenses; see [Third-Party Notices](THIRD-PARTY-NOTICES.md).
