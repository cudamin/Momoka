# libmpv 的运行时依赖

本目录保存随包 `vulkan-1.dll`、许可正文、来源说明和固定批准清单。Shell 将 DLL 和 .txt 文件复制到 exe 根目录，根目录的 `libmpv-2.dll` 也由 Shell 内容项复制。

三份 LGPL/GPL 正文与 assets/shaders 中同名文件逐字节相同。LICENSE.libmpv-dependencies.txt 保存精确源码材料中的归属和许可，SOURCES.libmpv.txt 给出完整源码附件、版本和构建索引。项目自身采用 GPL-3.0-or-later，微软组件有限附加许可见 THIRD-PARTY-NOTICES.md。

| 项 | 值 |
|---|---|
| 出处 | 2026-09-04 从用户已有便携 mpv 目录原样保存，随后的文件字节持续固定 |
| 版本 | 1.4.359.0（`1.4.359.Dev Build`，Vulkan loader） |
| 大小 | 581,120 字节 |
| SHA256 | `13dd448a97495763b5cce84b8ade84cd2fa13c71f7e871f3c7d509eca845ad0f` |
| 许可 | Apache-2.0（Khronos Vulkan-Loader） |
| 对应源码 | [Vulkan-Loader v1.4.359](https://github.com/KhronosGroup/Vulkan-Loader/tree/fbfe4e7b3126dba48e4551fef5c6a19f15d6de12) |

## 播放内核本身

2026-12-10 改用 mpv 官方 Windows x64 LGPL 构建。独立批准以官方归档摘要、官方同轮 job 上传摘要和候选 PE 为依据。

| 项 | 值 |
|---|---|
| 出处 | mpv-player/mpv 的固定批准 release `2026-12-03-97f1d5071`，资产 `libmpv-v0.42.0-dev-g97f1d5071-47133079861-x86_64-w64-mingw32-lgpl.zip` |
| 版本 | `mpv v0.42.0-dev-g97f1d5071`（提交 `97f1d50712d2f1256a6a99a5031a91ba9804e65b`），PE 时间戳为 2026-12-03 15:10:01 UTC |
| 归档 SHA256 | `4f74a9f4e8b16ac9dc0eeb95e3ec6977ec37a27318e03771302c3c8910e23b01` |
| 文件 SHA256 | `c15bf9e44d671ecdb6dff648e84e0611a5fe10f7251567ddf9995bf8d0c75af5` |
| 大小 | 132,579,328 字节（126.44 MiB） |
| 许可 | LGPL-2.1-or-later，静态链接 LGPL-3.0 的 FFmpeg，DLL 整体按 LGPL-3.0 分发 |
| 官方构建 | [run 47133079861](https://github.com/mpv-player/mpv/actions/runs/47133079861) |
| 完整对应源码 | [Momoka 0.4.2 的源码附件](https://github.com/cudamin/Momoka/releases/download/v0.4.2/Momoka-0.4.2-libmpv-sources.zip) |
| 源码附件 SHA256 | `2216615df7a7c742d3d56774f5fe42b86f5569ce37af73897c4970992dad74e3` |

上游 git-release 标签会移动。这里的 release 是本仓固定批准标识，以提交、run、归档摘要和 DLL 摘要共同定位实际材料。完整源码 ZIP 保留 90 份容器来源、精确主源码和补丁、255 份 Cargo crate、GCC 与 Rust 运行库源码以及构建记录。仅去除 .git 历史，工作源码和原始许可保留。尚未尝试逐字节重建 DLL。

libmpv-2.dll 由 .gitignore 排除。替换前把旧文件及摘要保存在本次 artifacts，批准值经审阅后定点更新，禁止从待验目录自动生成原生白名单。

## 为什么它必须跟着发

新 DLL 的 PE 静态导入和延迟导入已重新核对。57 个静态导入描述符全部为 Windows 系统 DLL 或 API set，延迟导入目录为空。Vulkan loader 由图形后端动态加载，随包 loader 为 GPU 后端提供备选。现行图形接口默认值从 MpvRenderCheck.PreferredApi 读取。

LuaJIT 静态链接进 DLL，随包不需要 lua51.dll。升级时重新读取 PE 导入表，核对新出现的非系统依赖、文件版本资源及必要许可和源码，再定点批准。文件版本资源 v0.42.0-dev-g97f1d5071 是关于页播放内核版本的来源。
