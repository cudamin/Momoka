# 多版本（Multipart）

一个 `Media` 是一个可选版本；它的有序 `Part` 文件变成 `MediaSource.MediaParts` 与 `PlaybackRequest.MediaParts`，再由 `MpvMediaResource.Build` 在全部 URL 经传输映射后构造一条 EDL 时间线。不要把 Parts 展开成多个版本，也不要用第一个 Part 代替不完整时间线。Part 时长缺失/非正/非有限/溢出或内部流布局不兼容的版本拒绝，保留其他可用 `Media` 版本。多 Part 的服务端外挂字幕因需要并行时间线而隐藏；保留内嵌轨与单 Part 外挂。显式隐藏的旧轨选择被拒绝。

固定 mpv `270367e8af` 源码：`demux_edl.c` 解析 UTF-8 字节长度引用，使用命名 `length` 且不带 `start` 参数，从第一个 Part 选 `layout=this` 并累加段时长；未知原生长度可能变成一秒，不要依赖这个兜底。`demux_timeline.c` 重基时间戳并在内部 EOF 继续，只有最后一段产生整文件 EOF；EDL 需要启用 `access-references`。离线探针只接受批准的 DLL 与自生成 PCM，输出为空，没有配置、脚本或自动外挂；它不证明后端、窗口或服务器行为。

固定官方 `plexinc/plex-for-kodi` `97191f248a20223bb93296789c010ff2204a9c76`，`lib/_included_packages/plexnet/nowplayingmanager.py:171-187` 上报 `timeline.item.key`，不是 `Part.key`；`lib/player.py:174-186` 使用当前播放加 Part 偏移。`PlexPlaybackSelection.MetadataKey` 是条目元数据路径；上报位置与时长仍在整版本时钟上。见 [Plex 支持](../../../../docs/Plex支持.md) 与 `PlexMultipartTests`。
