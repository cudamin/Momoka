<div align="center">

<img src="assets/readme/banner.jpg" alt="Momoka · Windows 媒体客户端" width="100%">

**原生 WinUI 3 + libmpv 打造的 Windows 媒体客户端**
一站式连接 **Emby · Jellyfin · 飞牛影视**。

[English](README_EN.md) · [微软商店](https://apps.microsoft.com/detail/9nqjl7k0h8x0?hl=zh-CN&gl=CN) · [GitHub Releases](https://github.com/cudamin/Momoka/releases) · [问题反馈](https://github.com/cudamin/Momoka/issues) · [社区讨论](https://github.com/cudamin/Momoka/discussions) · [Telegram](https://t.me/Ebizuka_Tomo) · [QQ群](https://qm.qq.com/q/vXph3vMyFW)

[![GitHub Stars](https://img.shields.io/github/stars/cudamin/Momoka?style=flat-square&logo=github)](https://github.com/cudamin/Momoka/stargazers)
[![GitHub Release](https://img.shields.io/github/v/release/cudamin/Momoka?style=flat-square&color=0078D4)](https://github.com/cudamin/Momoka/releases)
[![Microsoft Store](https://img.shields.io/badge/Microsoft%20Store-下载安装-0078D4?style=flat-square&logo=microsoft)](https://apps.microsoft.com/detail/9nqjl7k0h8x0?hl=zh-CN&gl=CN)
![Windows](https://img.shields.io/badge/Windows-10%201809%2B%20%7C%20x64-0078D4?style=flat-square&logo=windows)
![License](https://img.shields.io/github/license/cudamin/Momoka?style=flat-square)

</div>

## 界面预览

<table width="100%">
  <tr>
    <td width="33%" align="center" valign="top"><img src="assets/readme/home.jpg" alt="Momoka 首页：媒体库、继续观看和最近添加内容" width="100%"><br><em>媒体库、继续观看与最近添加</em></td>
    <td width="33%" align="center" valign="top"><img src="assets/readme/detail.jpg" alt="Momoka 电影详情：播放、版本与媒体信息、演职人员和更多类似内容" width="100%"><br><em>电影详情、版本与演职人员</em></td>
    <td width="33%" align="center" valign="top"><img src="assets/readme/library.gif" alt="Momoka 浏览电影、剧集与订阅内容的媒体库页面" width="100%"><br><em>原生 WinUI 3 媒体库浏览</em></td>
  </tr>
</table>

## 为什么选择 Momoka

- **真·原生 Windows 体验**：基于 WinUI 3 与 .NET 10 打造，告别 Electron / 网页套壳的高内存占用；内置多套深浅色主题、流畅动效与高 DPI 适配。
- **内置 libmpv 强力内核**：支持窗口内集成播放、独占窗口（uosc 控制条）与外部本机 mpv；轻松驾驭高码率原画、音轨/双语字幕与硬解调优。
- **播放码率选择**　默认原画直放。Emby、Jellyfin、飞牛影视和 Plex 支持当前视频转码时，可在字幕左侧选择较低码率或切回原画。四端转码已做离线验证，真实服务器转码待验。详见[播放菜单与工具](docs/播放菜单与工具.md#选择码率)。
- **发烧级画质与观影增强**：随包集成 Anime4K、ArtCNN、CfL、ravu 等超分/去色带着色器；可选接入 **SVP 补帧**、**弹弹play / danmu_api 弹幕**、字幕筛选与**实时字幕翻译**。
- **多端聚合 + 追剧闭环**：统一浏览 Emby、Jellyfin、飞牛影视（含音乐库），并可选接入 **MP** 与 **AniBT**，在客户端内直接完成搜片、订阅、下载确认与整理记录查看。
- **克制、干净、开源**：无广告、无遥测、无使用统计，凭据使用 Windows DPAPI 本地加密保存。

## 核心能力一览

| 维度 | Momoka 支持情况 |
| --- | --- |
| **媒体服务器** | Emby、Jellyfin、飞牛影视（视频与音乐共用统一界面）；Plex 处于实验性阶段 |
| **播放引擎** | 内置 `libmpv`（集成模式 / 独占模式 + uosc），亦可调用本机外部 `mpv` |
| **画质与弹幕** | 内置 Anime4K / ArtCNN 等着色器、可选 SVP 补帧、弹幕匹配与缓存、Bangumi 官方评分 |
| **字幕与章节** | 字幕筛选、双语偏好、自定义字体样式、可选实时字幕翻译（自备密钥），以及播放中标记并导出 CHP / OGM 章节 |
| **订阅与整理** | 对接 MP 搜索资源、管理订阅、确认下载与查看整理任务/历史；AniBT 番剧核对 |
| **媒体库管理** | 按服务器能力浏览、编辑元数据、换封面、管理字幕、标记观看状态、维护合集与播放列表 |

MP 封面动效：主页订阅与订阅库「详情」海报墙共用媒体库的连接动画生命周期；热门订阅仅在封面加载时显示加载流光，点击封面走普通导航。缺图或关闭动画时正常打开详情。历史开发件结论为：本轮开发件 8 态及稳定图连续采样通过，候选连续性仍未验证；已保留候选失败回执。本批已合入本地 master，由用户自行验收，本次合并不补验。进展见[待交付批次第 339 条](docs/待交付批次.md#339-热门订阅封面流光与主页订阅库进入详情的封面关联动画2026-12-30已合入本地-master用户自行验收)。

> **隐私与可选功能说明**：SVP 与实时字幕翻译默认关闭；实时字幕翻译需自备服务密钥，启用后会把文字字幕发送给所选服务。

## 下载与运行

1. **系统要求**：Windows 10 1809 或更高版本（x64），以及可访问的 Emby、Jellyfin 或飞牛影视服务器（订阅与整理功能需另行部署 MP）。
2. **获取应用**：
   - **Microsoft Store（推荐）**：[点此安装 Momoka](https://apps.microsoft.com/detail/9nqjl7k0h8x0?hl=zh-CN&gl=CN) — 由微软商店签名并自动更新，无 SmartScreen 警告。
   - **Winget（命令行安装）**：`winget install 9NQJL7K0H8X0`（直接拉取微软商店签名版）。
   - **GitHub Releases**：[下载安装器或免安装压缩包](https://github.com/cudamin/Momoka/releases) — 未做代码签名，首次运行可能出现 SmartScreen 提示。
3. **连接服务器**：启动后打开 **设置 → 服务器**，填入服务器地址并登录，选择需要展示的媒体库即可开播。

## 已核对的版本与能力边界

- **Jellyfin**：`10.10.7` 已验证保存登录恢复、媒体库读取、原画播放和续播；管理写入未验证。其它覆盖边界见 [Jellyfin 支持说明](docs/Jellyfin支持.md)。
- **飞牛影视**：网页 `0.9.8` / 服务 `0.8.43` 已验证相同范围；管理写入未验证。详见 [飞牛影视说明](docs/飞牛影视.md)。
- **Plex**：已有离线协议与功能回归（封面更多菜单、媒体信息、刷新与分区扫描等均为离线验证），真实服务器连接、浏览、播放与写入仍待验证，详见 [Plex 支持说明](docs/Plex支持.md)。

以上版本记录仅反映实际测试范围，不代表对所有历史或未来版本的兼容保证。

## 开发与验证

Momoka 使用 WinUI 3、.NET 10 与 libmpv 构建。欢迎提交 Issue、分享使用体验或参与开发：

- 项目规则与规范：[CLAUDE.md](CLAUDE.md)
- 开发环境与提交前检查：[贡献指南](CONTRIBUTING.md)
- 整体架构与验证说明：[架构总览](docs/架构总览.md) · [开发和验证说明](docs/开发与验证.md)

如果 Momoka 改善了你的 Windows 观影体验，欢迎点亮右上角的 **Star** 支持项目持续维护。

## 致谢

Momoka 是站在开源社区和服务提供方肩膀上的客户端，主要借力如下：

- **播放与画面**：[mpv / libmpv](https://github.com/mpv-player/mpv) 提供播放内核，[uosc](https://github.com/tomasklaen/uosc) 提供独占模式的控制条；uosc、stats.lua 与部分随包着色器经 [dyphire/mpv-config](https://github.com/dyphire/mpv-config) 整合包分发，着色器本体来自 [Anime4K](https://github.com/bloc97/Anime4K)、[ArtCNN](https://github.com/Artoriuz/ArtCNN)、CfL、[ravu](https://github.com/bjin/mpv-prescalers)、igv、Shiandow、an3223 等作者；`libmpv-2.dll` 使用 [zhongfly/mpv-winbuild](https://github.com/zhongfly/mpv-winbuild) 的 LGPL 构建，Vulkan 加载器来自 [Khronos](https://github.com/KhronosGroup/Vulkan-Loader)。
- **平台与组件**：Microsoft 的 [WinUI 3 / Windows App SDK](https://github.com/microsoft/WindowsAppSDK)、.NET 运行时与 [CommunityToolkit](https://github.com/CommunityToolkit/Windows)；部分界面动效和图标参考 [WinUI Gallery](https://github.com/microsoft/WinUI-Gallery) 与 [Fluent UI System Icons](https://github.com/microsoft/fluentui-system-icons)。
- **服务生态**：[MP](https://github.com/jxxghp/MoviePilot) 串起订阅、下载与整理；Emby、Jellyfin、飞牛影视与 Plex 提供媒体服务；[AniBT](https://wiki.anibt.net/docs/open-api) 提供番剧资源核对；[弹弹play](https://www.dandanplay.com) 与 [danmu_api](https://github.com/huangxd-/danmu_api) 提供弹幕；[SVP](https://www.svp-team.com) 提供补帧；实时字幕翻译可接 Google Cloud Translation、Microsoft Translator 或兼容 OpenAI Chat Completions 的服务。
- **社区**：感谢每一位反馈问题、提出建议和帮忙试用新版本的朋友。

这些项目与服务归各自作者和维护者所有，Momoka 与它们没有隶属关系。随包第三方组件的版本、许可证与出处见[第三方组件声明](THIRD-PARTY-NOTICES.md)。

## 隐私与许可

Momoka 不含遥测、广告或使用统计。启用的媒体服务器、弹幕和字幕翻译功能会向相应服务发送完成该功能所需的信息，详见[隐私政策](PRIVACY.md)。

Momoka 自身代码按 [GPL-3.0-or-later](LICENSE) 授权，并附有限的微软组件链接许可。随包第三方组件保留各自许可，详见[第三方组件声明](THIRD-PARTY-NOTICES.md)。
