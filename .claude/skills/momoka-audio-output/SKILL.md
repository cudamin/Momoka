---
name: "momoka-audio-output"
description: "Momoka 的音频输出设置（设置→音频输出）与 mpv 音频选项的落地链路：设备枚举/核对/回退、声道布局、直通、响度（音量均衡/DRC/下混归一化）、全局延迟、音量记忆，以及随包 libmpv 的无声隔离探针与设置页离线验证。Use when touching AudioSettings, MpvOutputOptions audio section, AudioDeviceCatalogue, PlayerMenuCatalog's 音频 group, the volume/delay paths in PlayerViewModel, or the 设置→音频输出 card; playback terrain is momoka-playback, settings-page traps are momoka-winui-shell."
---

# Momoka — 音频输出

政策：[CLAUDE.md](../../../CLAUDE.md)。播放地形：[momoka-playback](../momoka-playback/SKILL.md)；设置页行模板：[momoka-winui-shell](../momoka-winui-shell/SKILL.md)；证据判读：[momoka-verification](../momoka-verification/SKILL.md)。本技能只记音频专有的判断与实测陷阱，行为细节以当前源码和测试为准。

## 导航（入口，不抄成员清单）

- 设置与存储：`AudioSettings`（`src/Momoka.Core/Configuration/AppSettings.cs`）；启动选项：`MpvOutputOptions.BuildAudio`（`src/Momoka.Core/Mpv/MpvOutputOptions.cs`）。
- 设备：`AudioDeviceCatalogue` 每次 `LoadAsync` 重新枚举，`Known` 只是最近完成的展示快照（含空名单），不能拿来判起播在线；下拉不含 mpv 自己的 `auto`，空串＝跟随系统默认。
- 接线：`PlaybackService.ResolveAudioDeviceAsync → PlaybackPlanner.Plan → BuildAudio`。只核对内置后端；外部 mpv 有自己的设备表，不套随包枚举。`null`＝未核对、照设置原样；空串＝本次名单没找到、省略 `audio-device`；名单为空或枚举失败不等于确证设备离线。
- 菜单与设置共用 `MpvOutputOptions.DynAudNorm` / `LoudNorm`，不复制第二份滤镜串；运行期音量由 `VolumeMemory` 管状态、`PlayerViewModel` 管 UI 线程与持久化；延迟在 `PlaybackService.ChangeAudioDelayAsync`。

**音量上限。** 影视共享 `MaxVolume = 130`，与随包 mpv 的 `volume-max` 默认一致；纯音乐显式下发 `volume-max = MusicVolumeMaximum = 100`，不得把这条上限收窄到视频路径。手改文件写出超上限的值时 mpv 会拒绝起播，存储端与下发端都要夹取。

## 判断准则

- **请求值不是成功音量。** 用户要的值、默认 100、未装载、无控制通道、非有限值都不能持久化，也不能当成读数上报；首次真实 100 也要发状态通知。
- **读不回就不确认、不保存。** 绝对音量靠命令返回确认；相对手势把 delta 串行交给内核，由内核读回。旧回声在保护窗内暂挡，确认后不得把旧值当新读数；换片/停止/取消不沿用旧批次；写盘失败保留同一待保存版本、限频重试。完整时序由 `AudioOutputTests`、`PlayerVolumeGestureTests` 和 `MusicPlaybackTests` 锁定，不在文档里重抄。
- **延迟有双单位。** 全局设置毫秒，mpv 临时值秒；微调用相对 `add audio-delay`，清零才是绝对 `set 0`；拒绝或读不回不显示虚假成功值，新片不接旧片的读回与排队命令（`AudioOutputTests`）。
- **直通绕过处理链。** 音量均衡、下混归一化和软件音量不作用于直通轨；DTS 与 DTS-HD 同开按 DTS-HD 处理，不是叠两层效果。手改设置里的陌生编解码名由目录过滤，顺序也按目录走，不按勾选顺序拼给 mpv（`AudioOutputTests`）。`ad-lavc-ac3drc` 只对带动态范围元数据的 AC-3/E-AC-3 解码生效，不是所有编码通用的对白增强。
- **下混归一化防削波，不是对白增强。** 它缩小混音矩阵，不单独抬高中置；`loudnorm` 动态模式会重采样到 192 kHz，`dynaudnorm` / `loudnorm` 都不保证每集绝对同响度。
- **设置页不实时推送。** 改动从下次播放生效；临时滤镜、声道、延迟不保存，音量记忆是明确例外。同窗换片按 `InlineSwitch.FilmScoped` 恢复本场选项。
- **备份/恢复保留本机音量。** 音频偏好整组搬，`Audio.Volume` 留目的地的值；新增字段先判断它是偏好还是本机运行记忆（`AudioOutputTests`）。
- **NumberBox 清空不归零（WinUI 实测）。** NaN 提交忽略、灰字保留当前设置；真实失焦/回车后的配置文件才算保存证据，UIA `setValue` 成功不等于提交成功。

## 五层验证

1. **规则与假后端。** 先编译当前 Release 主测试，再跑 `AudioOutputTests`、`PlayerVolumeGestureTests`、`MusicPlaybackTests`、`PlaybackTests`、`SettingsTests`；命令见[本地改动时按组跑主测试](../../../docs/开发与验证.md#本地改动时按组跑主测试)。这些套件覆盖枚举新鲜度/并发/失败恢复、音量真读数与旧回声、延迟相对/清零/换片、直通目录顺序、设备核对与备份音量。
2. **随包内核无声采集。** 按[音频输出离线验证](../../../docs/开发与验证.md#音频输出离线验证)先跑不加载 DLL 的[安全/失败夹具](scripts/test-probe-audio-native.py)，再跑[原生采集器](scripts/probe-audio-native.py)。原生采集需要匹配的 x64 Python、未入库的 `libmpv-2.dll` 与随库依赖；缺少时只跑夹具，把原生采集记为未覆盖。采集固定禁配置/脚本/视频/独占，记录 DLL 哈希、默认值/候选、滤镜循环、延迟连调与四个零信号用例；`completed` 和退出 0 只代表采集完整，仍须判读返回码、读回与警告，失效端点的预期失败单列。
3. **隔离 Shell 接线。** `--probe-subtitles inspect` 可承载临时默认设置和真实设置页，但只允许另带 `--screen`/`--theme`，注入空设备目录且不创建播放服务；它不覆盖真实设备枚举、起播回退或运行期音量/延迟接线。参数与留屏限制见[命令行开关](../../../docs/开发与验证.md#命令行开关)。
4. **视觉与操作。** 检查音频页受影响宽度、下拉与 NumberBox 输入/失焦/清空/保存失败提示，用实际隔离设置文件核对落盘；无声探针不验证听感、真实功放、独占音频、热拔插或所有 DPI。
5. **项目门禁。** 按 CLAUDE.md 跑适用构建、格式、测试、发布与自检；普通闸门 4 可能使用真实账号，不是离线。

## 边界

真实服务器播放、独占听测、热拔插和功放直通须按主规程授权。内置后端＋独占模式可读取经 `MpvCustomConfig` 清洗的自定义 mpv.conf；集成模式只读固定关，外部后端隐藏并忽略该偏好。参考配置里的注释不是已启用选项，`auto-safe` 也不因为别人选了多声道列表就变成缺陷。
