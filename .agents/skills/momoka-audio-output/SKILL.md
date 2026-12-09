---
name: "momoka-audio-output"
description: "Momoka 的音频输出设置（设置→音频输出）与 mpv 音频选项的落地链路：设备枚举/核对/回退、声道布局、直通、响度（音量均衡/DRC/下混归一化）、全局延迟、音量记忆，以及随包 libmpv 的无声隔离探针与设置页离线验证。Use when touching AudioSettings, MpvOutputOptions audio section, AudioDeviceCatalogue, PlayerMenuCatalog's 音频 group, the volume/delay paths in PlayerViewModel, or the 设置→音频输出 card; playback terrain is momoka-playback, settings-page traps are momoka-winui-shell."
---

# Momoka — 音频输出

**政策在 [CLAUDE.md](../../../CLAUDE.md)**：播放授权三档、闸门与交付。播放地形见 [momoka-playback](../momoka-playback/SKILL.md)，设置页与行模板见 [momoka-winui-shell](../momoka-winui-shell/SKILL.md)，证据判读见 [momoka-verification](../momoka-verification/SKILL.md)。历史音频审查与阶段报告位于本机 `work/`，不是干净检出的前提；当前行为以源码和本轮随包内核读数为准。

## 地形

- **设置模型** `Core/Configuration/AppSettings.cs` 的 `AudioSettings`：Channels、PassthroughCodecs、DynamicRange、ExclusiveMode、Device、DelayMilliseconds、Volume、VolumeNormalize、NormalizeDownmix。影视共享音量上限 `MaxVolume = 130` 与随包 mpv 默认一致；纯音乐播放单独通过 `MusicVolumeMaximum = 100` 显式下发 `volume-max`，不得将其收窄到视频路径。
- **启动选项** `Core/Mpv/MpvOutputOptions.cs` 的 `Build` 音频段统一下发声道、直通、DRC、设备、独占、滤镜、下混归一化、音量和延迟。`audioDevice` 覆盖位：null＝未核对，照设置原样；空串＝本次名单未找到，省略 `audio-device`，尝试系统默认。名单可能为空或枚举失败，不能把空串解释成确证设备离线。
- **设备目录** `Core/Playback/AudioDeviceCatalogue.cs`：每次 `LoadAsync` 重新枚举，只共享尚在执行的读取；`Known` 是最近完成的一份展示快照（包括空名单），不能用于起播在线判定。一次性原生句柄禁配置/自动脚本/视频，安全选项失败中止；`Selectable` 去掉 mpv 自己的 `auto`。设置下拉空串就是「跟随系统默认设备」。
- **核对接线** `PlaybackService.ResolveAudioDeviceAsync` → `PlaybackPlanner.Plan` → `Build`。只核对内置后端；外部 mpv 有自己的设备表，不能拿随包枚举替它做主。设置行明确这一限制，也不保证播放中拔插或端点被占用时一定有声。
- **播放器菜单** `Core/Mpv/PlayerMenuCatalog.cs` 音频组直接引用 `MpvOutputOptions.DynAudNorm` / `LoudNorm`；设置页的 `VolumeNormalizers` 也使用这两个常量，不能复制第二份滤镜串。
- **运行期音量** `VolumeMemory` 管理确认值、UI已知旧回声窗口、暂存的新读数、待保存版本与结算时间；`PlayerViewModel` 负责UI线程与持久化。首次可信读数到达前，`StepVolumeAsync` → `PlaybackService.AdjustVolumeAsync` 串行发 `add volume` 并读回；之后的绝对音量由 `SetVolumeAsync` 收命令确认。失败、无控制通道或已换代不能把用户要求值当成成功音量。
- **临时音频延迟** `PlaybackService.ChangeAudioDelayAsync` 在同一播放句柄/代次上串行发 `add audio-delay` 或绝对 `set`，读回成功后再让 `PlayerViewModel` 更新数值。字幕延迟交由 [momoka-subtitles](../momoka-subtitles/SKILL.md) 处理。

## 支付过学费的规则

- **失效端点不是 mpv 自己回退。** 随包 v0.41.0-923 对强制指定的不存在设备报「no sound」。应用层起播前重新枚举，不在本次表里就省略设备选项；不能把上次非空表缓存一辈子，也不改用户保存的选择。
- **请求值不是真实端点。** `audio-device=auto` 只表示请求自动；`current-ao=wasapi` 只表示驱动。诊断保留「请求值与驱动」措辞，不改称实际耳机/音箱。
- **音量必须是真读数。** `PlayerStatus.VolumeKnown` 由内外后端在收到有限音量值后置真；默认100、未装载和无控制状态不能持久化。首次实际100也需要发状态通知。UI输入须确认，迟到确认不得覆盖已收到的更新原生值。
- **加载期不能用显示值推算绝对音量或累计步长。** `_volumeReady` 为假时，滚轮／方向键从 `NudgeVolume` 直接保留本次原始 delta，显示更新用 `_pushing` 防止属性回调再发命令；视频显示在0或130边界、音乐显示在0或100边界都不吞实际步长。滑杆属性回调使用生成器的 `oldValue/newValue` 本次差值，不能每次减同一个旧状态基准（100→95→90是-5/-5，不是-5/-10）。内核相加后读回，读不回则不确认、不保存；回到UI时仍须核对取消和播放代次。首次相对手势批次未排空时，即使旧状态或第一条读回让ready变真，后续手势仍相对发送；在途计数按播放代次隔离，旧片返回不减少新片批次。批次排空后的已确认音量仍保持原绝对分支。 相对批次未排空时，实际读回/status仍观察与保存，但显示回填延后；保留拖动基准，避免95→90、读回32、继续85变成+53。读回失败不重置在途用户基准，最后动作结束才显示最近已确认值；取消/换代不回填旧批次。 同代相对读回按成功输入版本确认，服务串行不代表UI派发顺序；较旧成功迟到不覆盖新成功，较新失败不抹早成功，计数仍全部排空。
- **旧回声不能在强制结算时冒充新读数。** `Request` 记录已知前值，连续本地请求保留保护窗内各个已知旧值；`Observe` 遇这些旧值不入 `Queued`，也不顶掉暂存的新70。因此37→请求60→旧37→确认60→`FlushQueued`不能保存37，旧37在确认后才由UI队列送到也同样拒绝；确认前后不同的真实70仍保留，目标状态已到或1.2秒保护过期后真实回到37正常接收。没有状态序号时，保护窗内恰好回到已知旧值与旧回声无法区分；仅在本窗口暂挡，不永久禁用该音量。`Accept`只回填当前请求确认，不覆盖已接受的新原生值。
- **保存时钟不属于页面。** 独占/uosc播放没有挂载的WinUI播放页。音量变化后由VM自己的可取消延时结算；相同回声不推迟时钟，原生连调保留最新值。写盘失败保留同一待保存版本、可重试并限频，不能先清pending再假装成功。换片/停止/关闭及时结算；新片观察重置不丢失败待存值。
- **延迟有双单位。** 全局设置毫秒，mpv临时值秒。起播UI种到全局值；微调交给内核相对相加，不能从UI缓存加完再绝对写回。清零才是绝对set 0。拒绝或读不回时不显示虚假的成功值；新片不接旧片的读回和排队命令。
- **NumberBox清空不归零。** NaN提交忽略，灰字保留当前设置；真实失焦/回车后的配置文件才是保存证据，UIA setValue返回成功不是提交成功。
- **直通绕过处理链。** 音量均衡、下混归一化和软件音量不作用于直通轨；DTS和DTS-HD同开按DTS-HD处理，不是叠两层效果。
- **DRC依赖片源。** `ad-lavc-ac3drc` 只对带动态范围元数据的AC-3/E-AC-3解码生效，不能把它当成所有编码通用的对白增强或音量均衡。
- **下混归一化是防削波，不是对白增强。** 它缩小混音矩阵，不单独抬高中置。`loudnorm`动态模式会重采样到192kHz，`dynaudnorm`与`loudnorm`也都不保证每集绝对同响度。
- **音频设置页不实时推送。** 改动从下次播放生效；临时滤镜、声道、延迟不保存，音量记忆是明确例外。同窗换片按 `InlineSwitch.FilmScoped` 恢复该场选项，不是假定每场都重建mpv进程。
- **备份/恢复保留本机音量。** `SettingsPreferences` 复制音频偏好后恢复目的地 `Volume`；新增字段先确认它是偏好还是运行记忆，不照旧注释猜名单。

## 五层验证

1. **规则与假后端**：`AudioOutputTests` 覆盖枚举新鲜度/并发/失败恢复、VolumeMemory时序与护栏（旧回声强制结算、新70保留、失败版本／换片）、绝对音量命令确认、延迟相对/清零/失败/换片。`PlayerVolumeGestureTests.Run(shellAssemblyPath, sourceRoot)` 显式反射本树当前x64 Release Shell的真实VM、生成器属性回调和真实服务，不复制算法；挂起假后端覆盖未知入口连续-5/-5、反向、滑杆、显示边界、旧状态、读回失败／拒绝、取消与复用句柄换代、强制结算／失败保存。它使用内存设置与可控UI队列，不启动App或native；正式测试入口由共享Program单独注册，缺注册不算已运行。`PlaybackTests` 保留Build/Plan设备覆盖与音频选项；`SettingsTests`、`InlineSwitchTests` 覆盖清洗/备份与同窗复位。先编译当前测试，不运行旧程序集。
2. **随包内核无声采集**：按[开发文档的准备条件与命令](../../../docs/开发与验证.md#音频输出离线验证)，先运行不加载DLL的[安全/失败夹具](scripts/test-probe-audio-native.py)，再运行[原生采集器](scripts/probe-audio-native.py)。原生采集需要匹配的x64 Python、未入库的 `libmpv-2.dll` 与随库依赖；缺少时只运行夹具，并将原生采集记为未覆盖。报告在采集前独占创建，记录DLL哈希、默认值/候选、滤镜循环、延迟连调与四个零信号用例；`bootstrap` 和每个用例保留输入、阶段、已执行选项及初始化/日志订阅返回码。固定禁配置/脚本/视频/独占；失败中止并留部分报告，未执行步骤不填作成功。`completed` 和退出0只代表采集完整，仍须判读命令返回码、读回和警告；失效端点的预期失败单列，不当成采集器失败。
3. **隔离Shell接线**：当前正式测试项目引用仅有 Core，另选择性编译无 WinUI 依赖的 Shell 源文件；需要真实VM或控件时可用独立WinUI宿主、独立AppPaths、假HTTP/后端。`--probe-subtitles inspect` 能承载临时默认设置和真实设置页；等待探针就绪后，关闭假字幕对话框，通过设置分类导航到音频页。它只允许另带 `--screen` / `--theme`，不能组合 `--show-settings`；注入的是空设备目录且不创建播放服务，不覆盖真实设备枚举、起播回退或运行期音量/延迟接线，退出码只证明字幕断言通过。参数与留屏限制见[开发文档](../../../docs/开发与验证.md#命令行开关)。本机 `work/stage6-shell-probe` 是历史辅助宿主，不是干净检出的正式入口，复用前先读并核对资源与当前源码。
4. **视觉与操作**：检查音频页受影响宽度、下拉与NumberBox输入/失焦/清空/保存失败提示；用实际隔离设置文件核对落盘。无声探针不验证听感、真实功放、独占音频、设备热拔插或所有DPI。
5. **项目门禁**：按CLAUDE.md执行适用构建、格式、测试、发布与自检。分支树发布只刷新自己的 `<中文简述>.lnk`，不改主树快捷方式。普通闸门4可能使用真实账号，不是离线；旧版同红仅说明症状之前存在，不证明环境归因或未执行路径没回归，不能改基线洗绿。

## 边界

真实服务器播放、独占听测、热拔插和功放直通验证须按主规程授权。内置后端＋独占模式可读取经 `MpvCustomConfig` 清洗的自定义 mpv.conf；集成模式只读固定关，外部后端隐藏并忽略该项偏好。参考配置的注释不是已启用选项，`auto-safe`默认也不是因为他人选了多声道列表就变成缺陷。
