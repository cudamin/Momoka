# libmpv 的运行时依赖

本目录保存随包 `vulkan-1.dll`、许可正文、来源说明和固定批准清单。Shell 将 DLL 和 .txt 文件复制到 exe 根目录，根目录的 `libmpv-2.dll` 也由 Shell 内容项复制。

三份 LGPL/GPL 正文与 assets/shaders 中同名文件逐字节相同。`SOURCES.libmpv.txt` 给出播放内核的版本、归档摘要和完整来源索引。项目自身采用 GPL-3.0-or-later，微软组件有限附加许可见 THIRD-PARTY-NOTICES.md。

| 项 | 值 |
|---|---|
| 出处 | 2026-09-04 从用户已有便携 mpv 目录原样保存，随后的文件字节持续固定 |
| 版本 | 1.4.359.0（`1.4.359.Dev Build`，Vulkan loader） |
| 大小 | 581,120 字节 |
| SHA256 | `13dd448a97495763b5cce84b8ade84cd2fa13c71f7e871f3c7d509eca845ad0f` |
| 许可 | Apache-2.0（Khronos Vulkan-Loader） |
| 对应源码 | [Vulkan-Loader v1.4.359](https://github.com/KhronosGroup/Vulkan-Loader/tree/fbfe4e7b3126dba48e4551fef5c6a19f15d6de12) |

## 播放内核本身

2026-12-11 改用 zhongfly/mpv-winbuild 的 LGPL x64 构建。该发行同时提供 `ffmpeg-lgpl-x86_64` 资产、`mpv-dev-lgpl-x86_64` 资产和 `sha256.txt`，构建体积与加载开销低于官方容器构建，且维持 LGPL 内核（-Dgpl=false）不变。批准以发行归档摘要、同一发行的 `sha256.txt` 和实际 PE 为依据。

| 项 | 值 |
|---|---|
| 出处 | zhongfly/mpv-winbuild 的固定批准 release `2026-12-10-afd386480`，资产 `mpv-dev-lgpl-x86_64-20261210-git-afd386480c.7z` |
| 版本 | `mpv v0.42.0-269-gafd386480`（提交 `afd386480c27e8556e9fdef503a9ca82ab754d4f`），PE 时间戳为 2026-12-10 12:23:46 UTC |
| 归档 SHA256 | `cbc707c66e3d8f16abca355a2c36b4fcc8feb0f7a7fbe9c75e11419e5dfa9f75` |
| 文件 SHA256 | `e20608e3c00a2d4d6329cff1164864cfccbd21ea482832dbbe7fce9989f046d1` |
| 大小 | 102,803,456 字节（98.04 MiB） |
| 许可 | LGPL-2.1-or-later，静态链接 LGPL-3.0 的 FFmpeg，DLL 整体按 LGPL-3.0 分发 |
| FFmpeg | `N-129786-g3166f4523`（提交 `3166f4523bb7c31e18fdcc498d41fc5c284a21ab`） |
| 构建记录 | [zhongfly run 48541224249](https://github.com/zhongfly/mpv-winbuild/actions/runs/48541224249) |
| 来源索引 | 本目录 [SOURCES.libmpv.txt](SOURCES.libmpv.txt) |

发行标签带日期和短提交，本仓以标签、归档摘要和 DLL 摘要共同定位这份构建。构建工作流固定在该仓库提交 `4b2acbd735cb8ed6501fdcd910e152a84221163f`，运行时检出 `shinchiro/mpv-winbuild-cmake` 并应用 `compile-lgpl-libmpv.patch`；工具体检出与完整配置记录在该轮 run 日志。静态链接的第三方库按二进制内可核对的名称在 `SOURCES.libmpv.txt` 逐项列出，版权与许可正文保留在各自上游源码树。

libmpv-2.dll 由 .gitignore 排除。替换前把旧文件及摘要保存在本次 artifacts，批准值经审阅后定点更新，禁止从待验目录自动生成原生白名单。

## 为什么它必须跟着发

新 DLL 的 PE 导入表已重新核对：47 个静态导入描述符中非系统的只有 `vulkan-1.dll`，延迟导入目录为空。因此 Vulkan loader 必须随包放在 exe 旁边，不能用系统或其他目录的文件替代。

LuaJIT、FFmpeg、libass、libplacebo 等均静态链接进 DLL，随包不需要 lua51.dll 或其余 FFmpeg DLL。升级时重新读取 PE 导入表，核对新出现的非系统依赖、文件版本资源及必要许可和源码，再定点批准。文件版本资源 `v0.42.0-269-gafd386480` 是关于页播放内核版本的来源。
