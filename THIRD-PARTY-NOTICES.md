# 第三方组件与归属

本文件列出 Momoka 发行包内含的第三方组件、各自的许可证，以及许可证正文在包内的位置。
每条都记了出处，便于升级时重新核对。

---

## 已退役本机整理的 Jellyfin 与 MoviePilot 来源

主树已于 2026-12-05 移除本机整理及关联本地媒体库；以下仅保留历史来源与许可归属，专用常驻开发树继续维护该功能。历史实现核对并适配以下固定源码的可观察行为。媒体库页面使用 Momoka 的 WinUI 控件，文件规则由本地 C# 实现，MoviePilot 识别通过用户配置的服务读取；不随包分发 Jellyfin Web／Server、MoviePilot Python 后端、其运行时或图片资产，也不移植上游完整命名表达式栈。

| 上游与固定提交 | 本次核对入口 | 本地适配与有意差异 |
| --- | --- | --- |
| Jellyfin Web v10.10.7，`f4b8aa0ed4c5b571a3a6cc3bb027bb8ecebe5b68` | `src/components/mediaLibraryCreator/`、`src/controllers/movies/movies.js`、`src/controllers/shows/tvshows.js`、`src/components/filterdialog/filterdialog.js` | 必选电影／电视剧／混合内容，电影和电视分类；以原生分类栏、类型／制片发行商下钻与本机索引适配，不分发 JavaScript、CSS 或商标资产 |
| Jellyfin Server v10.10.7，`aefb9b2cffca3ccb7a95d89af0d9fb2040de6ed3` | `Jellyfin.Api/Controllers/FilterController.cs`、`MediaBrowser.Controller/Library/NameExtensions.cs`、`Emby.Naming/TV/EpisodePathParser.cs` 与 `SeasonPathParser.cs` | Unicode 规范分解去变音的分类身份、无歧义单季单集及季目录上下文；不引入 Diacritics 包、不猜第一季、多集／日播／绝对集号交人工校正 |
| MoviePilot 后端，`5cea0898e3dff199cfc4f02ecf90bfe3988bf59c` | `app/api/endpoints/media.py`、`app/domain/metainfo.py`、`app/domain/meta/infopath.py`、`app/domain/meta/metabase.py` 与 `app/schemas/types.py` | 通过既有连接读取相对路径识别结果、未命中解析字段、来源身份及剧集组；本机独立核验后写 NFO 和图片，不调用服务器整理写入、不内嵌 Python 识别引擎 |

归属分别为 Jellyfin contributors（含对应文件的原作者）与 MoviePilot contributors／jxxghp。固定 Jellyfin Web 的 `package.json` 声明 `GPL-2.0-or-later`；Jellyfin Server 根许可正文为 GPLv2，`Emby.Naming.csproj` 单独声明 `GPL-3.0-only`，不能把整仓许可概括为命名组件的许可。MoviePilot 后端固定提交的根 `LICENSE` 为 GNU GPL 第 3 版正文。以上行为参考不改变其源码各自的版权和许可，也不为这些上游代码授予 Momoka 的微软组件附加许可。Momoka 当前 C# 适配代码及构建资料随对应版本源码提供，项目 GPLv3 全文见随包 `LICENSE`／`LICENSE.GPL-3.0.txt`。

固定来源：[Jellyfin Web](https://github.com/jellyfin/jellyfin-web/tree/f4b8aa0ed4c5b571a3a6cc3bb027bb8ecebe5b68)、[Jellyfin Server](https://github.com/jellyfin/jellyfin/tree/aefb9b2cffca3ccb7a95d89af0d9fb2040de6ed3)、[MoviePilot](https://github.com/jxxghp/MoviePilot/tree/5cea0898e3dff199cfc4f02ecf90bfe3988bf59c)。详细输入边界与未核实范围见[本机整理](docs/本机整理.md)。

## MoviePilot 日历

月历布局和交互参考 MoviePilot-Frontend `e6a30ad4b6091859999f3bbbe7cffbcce782edf1`，以下保留其组件归属与完整 MIT 许可。本地使用 WinUI 原生控件，不分发 Vue 或 FullCalendar。

```text
MoviePilot calendar layout and interaction attribution
Source: MoviePilot-Frontend, commit e6a30ad4b6091859999f3bbbe7cffbcce782edf1
Component: src/views/subscribe/FullCalendarView.vue
Adapted using native WinUI controls in Momoka. Vue and FullCalendar are not bundled.

MIT License

Copyright (c) 2023 jxxghp

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

## 〇、本项目自身的许可证

**自 2026-11-21 起，Momoka 自身代码采用 `GPL-3.0-or-later`**，并附下述微软组件的有限附加许可。GNU GPL 第 3 版正文是仓库根目录的 `LICENSE`；本文件包含明确的项目授权、附加许可和原有归属，两份文件均随发布拷到 exe 根。Copyright (c) 2026 Momoka contributors。

Momoka is free software: you can redistribute it and/or modify it under the terms of the GNU General Public License as published by the Free Software Foundation, either version 3 of the License, or (at your option) any later version.

Momoka is distributed in the hope that it will be useful, but WITHOUT ANY WARRANTY; without even the implied warranty of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the GNU General Public License for more details. You should have received a copy of the GNU General Public License along with Momoka; if not, see <https://www.gnu.org/licenses/>.

这是项目维护者的许可选择，不是更换播放内核的结果。随包 `libmpv-2.dll` 继续使用 LGPL 构建（LGPL-2.1-or-later，静态链 LGPL-3.0 的 FFmpeg），其许可及源码义务保持不变。2026-10-14 的两轮历史判定及本次选择见 `docs/第三方组件许可合规.md`。

### Momoka Microsoft components permission

Additional permission under GNU GPL version 3 section 7

For the portions of Momoka for which the Momoka copyright holders have authority to grant this permission, those copyright holders additionally permit you to link or combine those portions with the Microsoft Windows App SDK, including WinUI 3 and the Windows App Runtime, and with Microsoft WebView2 SDK, loader, and runtime components, in unmodified forms distributed by Microsoft, and to convey the resulting work.

This permission does not require the source code of those Microsoft components to be provided under the GNU General Public License. Those components remain subject to their respective Microsoft or other applicable licenses, and their redistribution must comply with those licenses.

This permission does not grant rights in third-party code or waive obligations under its licenses. In particular, the bundled libmpv, uosc, shaders, fonts, and other third-party components retain their own licenses. Except for the permission stated above, all requirements of the GNU General Public License continue to apply to the covered Momoka code.

这项附加许可仅允许有权授权的 Momoka 代码与上述微软原版组件链接、组合并分发，不授予第三方代码的新权利，不豁免微软组件自身的分发条款，也不把 libmpv、uosc 等组件改为带此例外的 GPL。GPL 本身允许移除附加许可；如移除后仍使用这些组件，分发者须另行确认兼容性。

### 先前 MIT 代码的归属

此前按 MIT 发布的代码仍保留原有授权。以下为原根目录 LICENSE 的完整 MIT 声明，仅用于该部分代码；它不把本次或后续仅按 GPL 授权的新代码重新许可为 MIT。

```text
MIT License

Copyright (c) 2026 Momoka contributors

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and
associated documentation files (the "Software"), to deal in the Software without restriction, including
without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the
following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial
portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT
LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO
EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER
IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE
USE OR OTHER DEALINGS IN THE SOFTWARE.
```

**仍受约束的一角**：`mpv-ui` 里那份 uosc 是 LGPL-2.1，本项目改过它，按 LGPL-2.1 第 2 条，
修改后的 uosc 整体（含新增文件）按 LGPL-2.1 提供（见第二节）。这一条不随内核更换而改变。

完整对应源代码：<https://github.com/cudamin/Momoka>（按发行 tag 取 `assets/mpv-ui`）

---

## 一、播放内核与运行时

### mpv / libmpv — LGPL-2.1-or-later（静态链接 LGPL-3.0 的 FFmpeg，DLL 整体按 LGPL-3.0 分发）

| 项 | 值 |
|---|---|
| 文件 | libmpv-2.dll（exe 根目录，102,803,456 字节 / 98.04 MiB） |
| 上游 | <https://github.com/mpv-player/mpv>，Windows 构建来自 <https://github.com/zhongfly/mpv-winbuild> |
| 版本 | mpv v0.42.0-269-gafd386480（提交 `afd386480c27e8556e9fdef503a9ca82ab754d4f`），PE 时间戳为 2026-12-10 12:23:46 UTC |
| 发布 | 固定批准 release `2026-12-10-afd386480` 的 `mpv-dev-lgpl-x86_64-20261210-git-afd386480c.7z` |
| 归档 SHA256 | `cbc707c66e3d8f16abca355a2c36b4fcc8feb0f7a7fbe9c75e11419e5dfa9f75` |
| 文件 SHA256 | `e20608e3c00a2d4d6329cff1164864cfccbd21ea482832dbbe7fce9989f046d1` |
| 对应源代码 | [mpv 源码](https://github.com/mpv-player/mpv/tree/afd386480c27e8556e9fdef503a9ca82ab754d4f)、[FFmpeg 源码](https://github.com/FFmpeg/FFmpeg/tree/3166f4523bb7c31e18fdcc498d41fc5c284a21ab) |
| 构建脚本 | [zhongfly/mpv-winbuild 固定提交](https://github.com/zhongfly/mpv-winbuild/tree/4b2acbd735cb8ed6501fdcd910e152a84221163f)、工具链 <https://github.com/shinchiro/mpv-winbuild-cmake> |
| 构建记录 | [zhongfly run 48541224249](https://github.com/zhongfly/mpv-winbuild/actions/runs/48541224249) |
| 版权 | Copyright © 2000–2026 mpv/MPlayer/mplayer2 projects |
| 许可正文 | LICENSE.LGPL-2.1.txt、LICENSE.LGPL-3.0.txt、LICENSE.GPL-3.0.txt |

该轮构建以 -Dgpl=false -Dlibmpv=true -Dcplayer=false 配置 mpv，PE 报告 `mpv v0.42.0-269-gafd386480` 与 `FFmpeg N-129786-g3166f4523`，发行 `sha256.txt` 与上述归档摘要一致。Momoka 原样分发该 DLL，未逐字节重建。

### libmpv 内嵌依赖的来源与归属

libmpv-2.dll 静态链接 FFmpeg、libass、fontconfig、FreeType、HarfBuzz、FriBidi、libunibreak、libplacebo、shaderc/LLVM、dav1d、libvpx、aom、SVT-AV1、libjpeg、zimg、libbluray、libarchive、libudfread、libsamplerate、rubberband、speex、lcms2、uchardet、nghttp2、nghttp3、ngtcp2、OpenSSL、libcurl、SDL2、LuaJIT 以及 MinGW-w64/GCC 运行库。各库的精确版本由该轮构建工作流检出的工具链提交固定，`SOURCES.libmpv.txt` 按二进制内可核对的名称列出输入，版权与许可正文保留在各自上游源码树。

Momoka 不随包附带上游依赖的合并声明文本：对应源码与原始许可按上述固定提交可取回。就本次批准构建，Momoka 在发行日起三年内经项目 issue 提供完整对应源码。未尝试逐字节重建 DLL。

### vulkan-1.dll — `Apache-2.0`

| 项 | 值 |
|---|---|
| 文件 | `vulkan-1.dll`（exe 根目录） |
| 对应源代码 | [Khronos Vulkan-Loader v1.4.359 的提交](https://github.com/KhronosGroup/Vulkan-Loader/tree/fbfe4e7b3126dba48e4551fef5c6a19f15d6de12) |
| 版本 | 1.4.359.0（1.4.359.Dev Build） |
| 许可正文 | `LICENSE.Apache-2.0.txt`（exe 根目录） |

批准 DLL 的 47 个静态导入中，非系统的只有 vulkan-1.dll，延迟导入为空，因此该 loader 必须随包放在 exe 旁边。出处与升级检查见 assets/mpv-runtime/README.md。

---

## 二、播放控件（Lua）

### uosc — `LGPL-2.1`

| 项 | 值 |
|---|---|
| 文件 | `mpv-ui\scripts\uosc\`（main.lua + lib + elements + 翻译） |
| 上游 | <https://github.com/tomasklaen/uosc>，基线版本 5.12.0（`main.lua` 的 `uosc_version`） |
| 版本构成 | 20 个上游文件与 5.12.0 一致；`elements/Button.lua`、`PauseIndicator.lua`、`WindowBorder.lua` 与 `intl/it.json`、`pt.json`、`zh-HK.json` 与 5.13.0 一致；`lib/std.lua`、`intl.lua`、`char_conv.lua` 与两个 tag 都不同（接入/整合包补丁）；`elements/Updater.lua` 本地树未包含 |
| 分发来源 | 取自 dyphire/mpv-config 2026.08.12 整合包的 `portable_config/scripts/uosc`（该整合包本身是混合版本，不是纯 5.12.0） |
| 许可正文 | `mpv-ui\LICENSE.LGPL`、`mpv-ui\scripts\uosc\LICENSE.LGPL` |

**已修改。** Momoka 对上游的改动（宿主通道、控制条排布、无边框顶栏、配色、菜单、快捷键、弹幕设置等）在文件头注明改动日期，落点用 `MOMOKA[槽名]` 标记；逐条清单在 `main.lua` 头部，用 `grep -rn "MOMOKA\[" assets/mpv-ui/scripts/uosc` 可枚举 Momoka 的改动。下列差异不是 Momoka 改动，单列备查：`elements/Button.lua`、`PauseIndicator.lua`、`WindowBorder.lua` 与 `intl/it.json`、`pt.json`、`zh-HK.json` 来自上游 5.13.0；`lib/std.lua`、`intl.lua`、`char_conv.lua` 为接入/整合包补丁；`elements/Updater.lua` 本地树未包含。散文说明见仓库内 `assets/mpv-ui/README.md`（该文件不随发布包）。按 LGPL-2.1 第 2 条，**修改后的 uosc 整体（含 `elements/DanmakuPanel.lua`、`elements/SkipButton.lua`、`lib/momoka_shortcuts.lua` 等新增文件）按 LGPL-2.1 提供**。完整对应源码见 <https://github.com/cudamin/Momoka> 的 `assets/mpv-ui`，按发行 tag 固定（如 <https://github.com/cudamin/Momoka/tree/v0.3.5/assets/mpv-ui>），不指向持续变化的 master。

2026-12-30 移除独占播放的弹幕发送功能：删除弹幕输入元件，以及 `main.lua`、`elements/TopBar.lua`、`elements/Menu.lua`、`lib/cursor.lua` 与 `lib/momoka_shortcuts.lua` 中的输入消息、布局预留和焦点接管。弹幕读取、匹配、设置及画面显示继续保留。修改后的 uosc 整体继续按 LGPL-2.1 提供。

2026-12-30 修改 `main.lua` 与 `elements/TopBar.lua`。独占播放的窗口按钮下方靠右显示实时下载速度，随标题栏显隐，缓冲时可单独显示；仅网络流显示有效读数，换片时清除旧值。文件信息与网速由宿主分别控制显隐；电影与剧集文件信息都在第二行，电影组名单独放在片名后的玻璃块中，沿用文件信息行高度并与片名块底边对齐，长文本与网速互相避让。修改后的 uosc 整体继续按 LGPL-2.1 提供。

2026-12-28 修改 `main.lua`、`elements/SkipButton.lua`、`elements/Volume.lua` 与 `elements/Timeline.lua`。独占播放的跳过片头、片尾按钮与音量条共用右沿。窗口较矮时先上移音量条，再缩短滑杆，必要时逐步将跳过按钮向左让开。进度条预览优先向左避开跳过按钮，空间不足就上移，指针和跳转时刻保持原位。修改后的 uosc 整体继续按 LGPL-2.1 提供。

2026-12-30 修改 `main.lua`、`elements/Controls.lua`。独占播放在字幕左侧按当前文件的可转码状态显示「选择码率」，换片或失去权限后收起，菜单由宿主提供。修改后的 uosc 整体继续按 LGPL-2.1 提供。

2026-12-16 修改 `main.lua`、`elements/Controls.lua` 与 `elements/Speed.lua`。独占播放的横向倍速尺改用与下方时间轴一致的背景色与不透明度，拖动按起点位移取整并拦截滚轮穿透、右键取消并复位 1×；倍速尺两侧的上一章节／下一章节按钮仅在至少两章时成对显示，直接在本文件内切换相邻章节不跨片，空间不足时成对收起。修改后的 uosc 整体继续按 LGPL-2.1 提供。

2026-12-14 修改 `elements/DanmakuPanel.lua` 与 `elements/Menu.lua`。独占播放的弹幕菜单首层可调常用设置，并与字幕、音频及章节菜单共用格纹标题风格；状态详情、手动匹配和搜索结果可展开操作。修改后的 uosc 整体继续按 LGPL-2.1 提供。

2026-12-08 修改 `main.lua` 并新增 `elements/DanmakuPanel.lua`：独占播放在视频内用 uosc 菜单显示弹幕设置与匹配，搜索和保存仍由 Momoka 宿主处理。修改后的 uosc 整体继续按 LGPL-2.1 提供。

2026-12-06 修改 `main.lua`：固定关闭时间轴的缓冲秒数提示，初次加载与配置重载均不显示；保留缓存纹理和两端时间。修改后的 uosc 整体继续按 LGPL-2.1 提供。

2026-12-27 修改 `main.lua`，控制条的统计按钮根据统计脚本通知切换高亮。

2026-11-29 修改 `lib/momoka_shortcuts.lua` 与 `elements/Menu.lua`：支持数字动作标识与多种布局字符，按需接收窗口媒体键，区分短跳转按下与松开，并在菜单内屏蔽底层播放快捷键。修改后的 uosc 整体继续按 LGPL-2.1 提供。

2026-11-27 修改 `elements/SkipButton.lua` 与 `lib/momoka_shortcuts.lua`：移除固定的回车／Delete 借键，改由宿主共享快捷键映射随提示显隐分配确认与关闭操作，支持自定义和与普通快捷键共用；提示键按住时占用到松开，并按键名固定绑定标识，避免收起后误触普通动作或把旧长按派给另一键。绘制与点击仍由原元件负责。修改后的 uosc 整体继续按 LGPL-2.1 提供。

### Material Icons Round（字体） — `Apache-2.0`

| 项 | 值 |
|---|---|
| 文件 | `mpv-ui\fonts\MaterialIconsRound-Regular.otf` |
| 上游 | <https://github.com/google/material-design-icons> |
| 许可正文 | `mpv-ui\LICENSE-MaterialIcons.txt` |

### stats.lua（播放统计，简体中文覆盖版） — `LGPL-2.1-or-later`

| 项 | 值 |
|---|---|
| 文件 | `mpv-ui\scripts\stats.lua` |
| 上游 | mpv 内置脚本 `player/lua/stats.lua`（原出处 <https://github.com/Argon-/mpv-stats>） |
| 分发来源 | 取自 dyphire/mpv-config 所用的上游版本 |
| 许可正文 | `LICENSE.LGPL-2.1.txt`（exe 根目录） |

**已修改。** 本文件是 mpv 内置 `stats.lua` 的中文覆盖版：统计项（页面 / 字段 / 顺序 / 计算逻辑）
与上游一致，展示文案译为简体中文。2026-12-05 将 GPU 上下文字段译名调整为“渲染后端”。
2026-12-27 在显示与关闭时通知集成和独占控制条更新统计按钮。
改动说明写在脚本头部。它随 mpv 的许可发布 ——
该文件本身没有独立版权头，按 mpv 仓库 `Copyright` 的规则归 `LGPL-2.1-or-later`，
与随包内核（LGPL 构建）一致。2026-10-14 之前随包的是 GPL 构建，那时这里保守地按
GPL-2.0-or-later 处理；换内核后按文件本身的许可写。

---

## 三、着色器 — 分项许可

全部以可编辑的 GLSL / HOOK 源码分发，各自版权与许可声明保留在源文件内，不随包提供编译后的
着色器缓存。逐项清单、上游地址与本地改动见 `shaders\NOTICE.txt`。

| 文件 | 许可 |
|---|---|
| `shaders\ArtCNN\*.glsl` | MIT |
| `shaders\CfL\*.glsl` | MIT |
| `shaders\Anime4K\glsl\Restore\Anime4K_Restore_CNN_Soft_M.glsl`、`Anime4K_Clamp_Highlights.glsl` | MIT（bloc97） |
| `shaders\igv\KrigBilateral.glsl` | LGPL-3.0-or-later（Shiandow） |
| `shaders\igv\SSimDownscaler.glsl`、`SSimSuperRes.glsl` | LGPL-3.0-or-later |
| `shaders\igv\adaptive-sharpen.glsl` | BSD-2-Clause |
| `shaders\ravu\*.hook` | LGPL-3.0-or-later |
| `shaders\an3223\hdeband.glsl`、`nlmeans_light.glsl` | LGPL-2.1-or-later |

许可正文：`shaders\LICENSE.LGPL-3.0.txt`、`shaders\LICENSE.GPL-3.0.txt`、
`shaders\LICENSE.LGPL-2.1.txt`。

---

## 四、框架与托管依赖

| 组件 | 许可 | 说明 |
|---|---|---|
| Microsoft Windows App SDK / WinUI / Windows App Runtime | 随包二进制适用 Microsoft 软件许可条款 | 随包；另见上文 Momoka 有限附加许可 |
| Microsoft WebView2 SDK / loader | BSD-3-Clause（所用 NuGet 包 LICENSE.txt） | 与 Runtime 分开，保留 NuGet 包许可 |
| Microsoft WebView2 Runtime | Microsoft 软件许可条款（非开源） | 可选，用于「网页控制台」页；另见上文附加许可 |
| CommunityToolkit.Mvvm / WinUI.* | MIT | NuGet |
| Microsoft.Extensions.DependencyInjection | MIT | NuGet |
| System.Security.Cryptography.ProtectedData | MIT | NuGet |

托管依赖各自遵循其许可，版权归各自作者。它们的许可正文由 NuGet 包自身携带。

---

## 五、许可证正文位置一览

| 文件 | 覆盖的组件 |
|---|---|
| `LICENSE` | Momoka 自身代码的 GPL 第 3 版正文；项目授权为 GPL-3.0-or-later |
| `THIRD-PARTY-NOTICES.md` | 项目明确授权、微软组件有限附加许可、先前 MIT 代码与第三方归属 |
| `LICENSE.LGPL-2.1.txt` | libmpv-2.dll 里的 mpv 代码、an3223 着色器 |
| `LICENSE.LGPL-3.0.txt` | libmpv-2.dll 里静态链入的 FFmpeg、ravu 与 igv SSim 系列 |
| `LICENSE.GPL-3.0.txt` | 上一行 LGPL-3.0 正文引用的 GPL-3.0 条款、双许可的另一支 |
| `LICENSE.Apache-2.0.txt` | vulkan-1.dll |
| `NOTICE.txt` | 两个 dll 的出处、归属与构建判定依据 |
| `mpv-ui\LICENSE.LGPL` | uosc |
| `mpv-ui\LICENSE-MaterialIcons.txt` | Material Icons Round 字体 |
| `shaders\LICENSE.LGPL-3.0.txt` | ravu、igv SSim 系列 |
| `shaders\LICENSE.GPL-3.0.txt` | 同上（双许可的另一支） |
| `shaders\LICENSE.LGPL-2.1.txt` | an3223 着色器 |
| `shaders\NOTICE.txt` | 着色器逐项归属与本地改动 |

三份 LGPL/GPL 正文在 exe 根与 `shaders\` 下各有一份，**内容逐字节相同**：前者是
`libmpv-2.dll` 的许可，后者是那批着色器源文件指向的那一份。改一处必须同步另一处，
`tools/verify-publish.ps1` 会比对两处，防止漂移。

完整源代码：<https://github.com/cudamin/Momoka>

许可正文取自 SPDX license-list-data（MIT 与 Apache-2.0 于 2026-10-14 获取，
LGPL/GPL 三份于 2026-10-04 获取），除 `mpv-ui\LICENSE.LGPL` 为随上游分发原样保留。

## WinUI Gallery 关联动画样例

封面关联动画沿用 Microsoft WinUI Gallery（MIT）固定提交 6de91feccadfbb0a796b71caedead5a2284f730e 的 ItemsRepeaterCollectionPage / DetailedInfoPage 原生调用顺序。Copyright (c) Microsoft Corporation. All rights reserved. 来源与本地适配见 [封面关联动画](docs/封面关联动画.md)。

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the Software), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED AS IS, WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.

## WinUI Gallery 详情悬浮卡片动效

顶部缩略卡片沿用桌面 WinUI Gallery 2.10.0（产品提交7b4314a25904c784e5a1b4bb0627f535550d88bd）的 ControlExample.xaml 显示/隐藏动画配置。Copyright (c) Microsoft Corporation. All rights reserved. 适用上节同一MIT许可证全文；来源、必要的Translation/生命周期适配及完整许可见 [详情悬浮卡片](docs/详情悬浮卡片.md)。

## WinUI Gallery 商店详情组合

商店详情的单层透明遮罩、Grid布局、CommandBar、MediaPlayerElement、WebView2及文本截断ToolTip参考 Microsoft WinUI Gallery（MIT）固定提交14a4a1a2b8ddc527dc4a7d5f7e743d7c2bc97db7。Copyright (c) Microsoft Corporation. All rights reserved. 适用上节MIT许可证全文；本地取消与二维alpha适配见开发与验证文档。

## 音乐播放栏的 Fluent 矢量图标

随机、循环（含单曲）和收藏图标取自 Microsoft Fluent UI System Icons，固定提交 `67e6dec1ee956af3ab4c746a2b3bb6a2e5520a44` 的 `assets/Arrow Shuffle`、`Arrow Repeat All`、`Arrow Repeat 1`、`Heart` 下20px SVG。仅提取填充路径用于原生 PathIcon，前景由按钮/主题提供。Copyright (c) 2020 Microsoft Corporation，MIT；适用上节保留的完整 MIT 许可正文。
来源：https://github.com/microsoft/fluentui-system-icons/tree/67e6dec1ee956af3ab4c746a2b3bb6a2e5520a44
