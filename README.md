<div align="center">

<img src="assets/app-icon.png" alt="Momoka 应用图标" width="96" height="96">

# Momoka

**Windows 端播放、订阅、下载、刮削与文件管理一体化媒体客户端**

[English](README_EN.md) · [微软商店](https://apps.microsoft.com/detail/9nqjl7k0h8x0?hl=zh-CN&gl=CN) · [GitHub Releases](https://github.com/cudamin/Momoka/releases) · [问题反馈](https://github.com/cudamin/Momoka/issues) · [Telegram](https://t.me/Ebizuka_Tomo) · [QQ群](https://qm.qq.com/q/vXph3vMyFW)

![Windows](https://img.shields.io/badge/Windows-10%201809%2B%20%7C%20x64-0078D4?style=flat-square&logo=windows)
![License](https://img.shields.io/github/license/cudamin/Momoka?style=flat-square)

</div>

## 适合谁与快速开始

适合已经在使用 Emby、Jellyfin 或飞牛影视媒体服务器，并希望在 Windows 上集中浏览和播放的用户。订阅、下载和服务器整理功能还需要单独部署并配置 MoviePilot。本机整理可不登录媒体服务器，使用自备 TMDB API 读访问令牌识别本地文件。

1. 确认电脑运行 Windows 10 1809 或更高版本（x64），并能访问你的媒体服务器。
2. 从[微软商店](https://apps.microsoft.com/detail/9nqjl7k0h8x0?hl=zh-CN&gl=CN)安装（推荐；商店负责签名和更新，不会出现 SmartScreen 提示）。也可以从 [GitHub Releases](https://github.com/cudamin/Momoka/releases) 下载安装器或免安装包；这两份未做代码签名，首次运行可能出现 SmartScreen 提示。
3. 启动 Momoka，打开“设置 → 服务器”，添加服务器地址并登录，然后选择要浏览的媒体库。

更多选型与设置：[Emby Windows 客户端怎么选](https://yuanshenqidon.dpdns.org/emby-windows-client) · [Jellyfin 字幕怎么设置](https://yuanshenqidon.dpdns.org/jellyfin-subtitles) · [Momoka 与 Jellyfin Media Player 对比](https://yuanshenqidon.dpdns.org/momoka-vs-jellyfin-media-player)。

## 界面预览

<table width="100%">
  <tr>
    <td width="33%" align="center" valign="top"><img src="assets/readme/home.jpg" alt="Momoka 首页：媒体库、继续观看和最近添加内容" width="100%"><br><em>媒体库、继续观看和最近添加</em></td>
    <td width="33%" align="center" valign="top"><img src="assets/readme/detail.jpg" alt="Momoka 电影详情：播放、版本与媒体信息、演职人员和更多类似内容" width="100%"><br><em>电影详情与媒体信息</em></td>
    <td width="33%" align="center" valign="top"><img src="assets/readme/library.gif" alt="Momoka 浏览电影、剧集与订阅内容的媒体库页面" width="100%"><br><em>媒体库浏览演示</em></td>
  </tr>
</table>

## 功能

- **媒体库播放**：连接 Emby、Jellyfin、飞牛影视；Plex 支持仍属实验性，尚未用真实服务器验证。内置 libmpv 可在主窗口集成播放或独占窗口播放，也可调用本机 mpv。
- **资源订阅与整理**：连接 MoviePilot 搜索资源、管理订阅、确认下载，并查看整理任务与历史。AniBT 可按番剧检索和核对资源，再交由 MoviePilot 下载或整理。
- **媒体文件管理**：按服务器支持情况浏览媒体库、编辑元数据、换封面、管理字幕、标记观看状态，以及执行合集、播放列表等操作。
- **本机整理**：创建电影、电视剧或混合媒体库，使用 TMDB 或已连接的 MoviePilot 识别文件，按需监控并刮削 NFO、海报与剧照。视频保持原位；首页本地库支持 Jellyfin 风格分类、详情与本机播放，以及确认后移出索引或永久删除源视频。[功能与验证边界](docs/本机整理.md)
- **音乐库**：Emby、Jellyfin、飞牛音乐和 Plex 共用音乐界面和播放栏。Plex 的曲库读取与音乐播放仍待实服验证。
- **可选播放增强**：着色器、SVP 补帧接入、弹幕、字幕筛选与实时字幕翻译。SVP 和实时翻译默认关闭；翻译需自备服务密钥，启用后会把文字字幕发送给所选服务。
- **章节制作**：在播放器中标记、编辑和删除章节，并导出 CHP 或 OGM 章节文件；不修改原媒体或服务器章节。

## 下载与运行

- **Microsoft Store**：[安装 Momoka](https://apps.microsoft.com/detail/9nqjl7k0h8x0?hl=zh-CN&gl=CN)（推荐）
- **GitHub**：[查看 Releases](https://github.com/cudamin/Momoka/releases)。安装器和免安装包未做代码签名，首次运行可能出现 SmartScreen 提示。

系统要求：Windows 10 版本 1809 或更高版本，x64。Emby、Jellyfin 或飞牛影视需要各自可访问的媒体服务器；资源订阅、下载和服务器整理需要自行部署并配置 MoviePilot。本机整理也可使用自备 TMDB API 读访问令牌，不需要媒体服务器。

已核对的版本与能力边界：Jellyfin 10.10.7 已验证保存登录恢复、媒体库读取、原画播放和续播；飞牛影视网页 0.9.8 / 服务 0.8.43 已验证相同范围。Jellyfin 与飞牛影视的管理写入未验证。其它覆盖边界见 [Jellyfin 支持说明](docs/Jellyfin支持.md) 与 [飞牛影视说明](docs/飞牛影视.md)。Plex 已有离线协议与功能回归，真实服务器连接、浏览和播放仍待验证，详见 [Plex 支持说明](docs/Plex支持.md)。这些版本记录不是对所有版本的兼容保证。

## 开发与验证

Momoka 使用 WinUI 3、.NET 10 与 libmpv。项目规则先看 [CLAUDE.md](CLAUDE.md)；开发环境和提交前检查见 [贡献指南](CONTRIBUTING.md)；整体架构、专题文档入口和验证范围见[技术文档](docs/技术文档.md)与[开发和验证说明](docs/开发与验证.md)。

## 致谢

Momoka 是站在开源社区和服务提供方肩膀上的客户端，主要借力如下：

- **播放与画面**：[mpv / libmpv](https://github.com/mpv-player/mpv) 提供播放内核，[uosc](https://github.com/tomasklaen/uosc) 提供独占模式的控制条；uosc、stats.lua 与部分随包着色器经 [dyphire/mpv-config](https://github.com/dyphire/mpv-config) 整合包分发，着色器本体来自 [Anime4K](https://github.com/bloc97/Anime4K)、[ArtCNN](https://github.com/Artoriuz/ArtCNN)、CfL、[ravu](https://github.com/bjin/mpv-prescalers)、igv、Shiandow、an3223 等作者；`libmpv-2.dll` 使用 [zhongfly/mpv-winbuild](https://github.com/zhongfly/mpv-winbuild) 的 LGPL 构建，Vulkan 加载器来自 [Khronos](https://github.com/KhronosGroup/Vulkan-Loader)。
- **平台与组件**：Microsoft 的 [WinUI 3 / Windows App SDK](https://github.com/microsoft/WindowsAppSDK)、.NET 运行时与 [CommunityToolkit](https://github.com/CommunityToolkit/Windows)；部分界面动效和图标参考 [WinUI Gallery](https://github.com/microsoft/WinUI-Gallery) 与 [Fluent UI System Icons](https://github.com/microsoft/fluentui-system-icons)。
- **服务生态**：[MoviePilot](https://github.com/jxxghp/MoviePilot) 串起订阅、下载与整理；Emby、Jellyfin、飞牛影视与 Plex 提供媒体服务；[AniBT](https://wiki.anibt.net/docs/open-api) 提供番剧资源核对；[弹弹play](https://www.dandanplay.com) 与 [danmu_api](https://github.com/huangxd-/danmu_api) 提供弹幕；[SVP](https://www.svp-team.com) 提供补帧；实时字幕翻译可接 Google Cloud Translation、Microsoft Translator 或兼容 OpenAI Chat Completions 的服务。
- **打格子**：感谢 honue 与 happyTonakai。豆瓣的分季识别参考了 honue 的「豆瓣书影音档案」插件，Bangumi 的单集匹配参考了两位作者的「Bangumi打格子」插件。[MoviePilot 插件源码](https://github.com/honue/moviepilot-plugins/tree/cb277b273ebfea93ba37059a6f1ca5f22233fec1)
- **社区**：感谢每一位反馈问题、提出建议和帮忙试用新版本的朋友。

这些项目与服务归各自作者和维护者所有，Momoka 与它们没有隶属关系。随包第三方组件的版本、许可证与出处见[第三方组件声明](THIRD-PARTY-NOTICES.md)。

## 隐私与许可

Momoka 不含遥测、广告或使用统计。启用的媒体服务器、弹幕和字幕翻译功能会向相应服务发送完成该功能所需的信息，详见[隐私政策](PRIVACY.md)。

Momoka 自身代码按 [GPL-3.0-or-later](LICENSE) 授权，并附有限的微软组件链接许可。随包第三方组件保留各自许可，详见[第三方组件声明](THIRD-PARTY-NOTICES.md)。
