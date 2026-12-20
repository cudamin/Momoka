# PERF-05 / PERF-07 / PERF-15 离线专项夹具

运行必须 `--output <全新目录>`。本工程不再有构建期 Python 源码提取步骤：直接引用本树实际 `Momoka.Core` 并通过内存 `IDanmakuPlaybackHost` 适配器驱动真实 `DanmakuSession`、`DanmakuMatchRules` 与 `DandanPlayClient`，链接原有 `DanmakuTests.cs` 与 Shell 探针类。加载归属、自动匹配归属、凭据边界、持久化与工作流测试不再读取或拼接 `PlayerViewModel` 源码。Python 启动器与失败出口回归仍覆盖其余两个源提取工程，并核对本工程已无源提取目标或 `extract-ownership.py`：`tools/test-python-launcher.py`。

同片重选保稿回归直接观察 `DanmakuSession.Draft` 与发送到宿主的 `DanmakuCommand.InputState(PreserveDraft: true)`；实际输入框草稿保留仍由弹幕发送/来源专项验证，不能拿此参数测试当真实输入框验收。

独立入口，不修改 `Momoka.sln`、原有测试 `Program.cs` / csproj、共享 Lua 工具或批准清单。只替代 UI 呈现、播放器后端和宿主发送边界；不将它当作真实 WinUI 或 native 播放验收。

## C#（先 Release 编译，再运行）

在当前工作树根执行；首次 restore 指向已安装的本地包来源。项目 `NuGet.Config` 清空网络来源。下例只读用户级 NuGet 包缓存作本地源，所有新状态写本树 `work`；可用另一个已准备的本地 nupkg feed 替换。需要 Core 固定的三个分析器包，缺包时失败，不自动下载、降级或关闭生产分析器。

```powershell
$env:DOTNET_CLI_HOME = Join-Path (Get-Location) 'work/perf-danmaku-lua/dotnet-cli'
$env:NUGET_PACKAGES = Join-Path (Get-Location) 'work/perf-danmaku-lua/nuget-packages'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
& 'C:/Users/89400/.dotnet/dotnet.exe' restore ./tests/Momoka.DanmakuPerformanceTests/Momoka.DanmakuPerformanceTests.csproj --configfile ./tests/Momoka.DanmakuPerformanceTests/NuGet.Config --source "$env:USERPROFILE/.nuget/packages" --disable-parallel -m:1 -p:BuildInParallel=false -p:UseSharedCompilation=false -p:MSBuildNodeReuse=false
& 'C:/Users/89400/.dotnet/dotnet.exe' build ./tests/Momoka.DanmakuPerformanceTests/Momoka.DanmakuPerformanceTests.csproj -c Release --no-restore -m:1 -p:BuildInParallel=false -p:UseSharedCompilation=false -p:MSBuildNodeReuse=false
& 'C:/Users/89400/.dotnet/dotnet.exe' run --project ./tests/Momoka.DanmakuPerformanceTests/Momoka.DanmakuPerformanceTests.csproj -c Release --no-build --no-restore -- --output ./work/perf-danmaku-lua/cache-final-new
```

只有前一条成功才运行后一条；证据目录必须全新，旧结果保留。`--help` 显示用法，未知/重复/缺失参数退出 2。`--measure-only` 只收集公开 API 样本，不代表通过回归。每种 40,000 条负载（24/300 字符）预热后测 5 次：FIFO 队列、调用返回/总耗时、线程、缓存命中和 HTTP 计数。合成 handler 没有 inner handler，不创建 socket；凭据是固定占位值。不读取用户 settings/cache。保留自己的缓存用于复核，不递归删除其他路径。

C# 新用例涵盖大缓存 UI 让出、预取消、后台读取消与闸门释放、排队取消、损坏缓存重取、非法项和同时间稳定排序；真实宿主加载方法涵盖旧片结果、被替换请求、不可用时迟到结果及 clear 前置边界。Q-014 以可控应答顺序覆盖换片、手动重选、换连接和手动搜索，核对零条与读取失败的分支。Q-015 以实际匹配请求核对同源同剧首播年复用、跨剧/跨来源时的元数据读取与电影年份，换片事件提交次序由自然接续专项另验。TMDB 优先用例走真实自动匹配和手动搜索方法：电影用条目自身编号、单集用所属剧编号并带集号，没有父条目时回读 `ProviderIds`；Jellyfin 标题标记仅作字段缺失时的编号回退，编号未命中按净片名搜索，附带年份不重复进入标题或 danmu_api 文件名，手动匹配缓存键仍不随标题标记改变。danmu_api 文件名、自动作品搜索、候选核对和零条替换共用有效媒体年份；缺失时才从 Jellyfin 标题标记回退，单集优先采用剧首播年，并以自动入口反例防止误选同名异年库。候选作品标题含 `SxxExx` 或零季标记时，弹弹play 与 danmu_api 均不把它清理后当作有效季作品；另有无 TMDB 标题查询正例保留 `S7 … Episode 55` 连续集号匹配。编号候选季标记对不上时回退标题搜索；手动搜索另有 Q-016 覆盖有编号时不发标题、无编号时回退标题、编号无结果不改发标题，以及 danmu_api 不发编号；danmu_api 手动搜索还覆盖季与首播日期筛选、`startDate` 首播日期显示和日期不匹配。自动匹配回归以匿名电影与剧集单集验证通用入口，并覆盖续季换名、同作品平台行、连续编号集标题、无法确认季集、非电影或单集的媒体类型及不完整搜索结果。新增续季反例验证裸作品集候选无完整目录佐证或查询被截断时不会读取错误合集，测试名为「danmu_api 续季裸集名需要明确季集候选，目录无结果时不保留初始合集」和「danmu_api 续季集号搜索被截断时不采用初始合集或部分候选」。普通视频、音乐视频、预告片、音频及剧集/季容器均保持零自动匹配请求。Core 规则测试同时检查这些类型在 `CanAutoMatch`、候选接受、替代来源筛选及官方 TMDB／标题匹配入口均不匹配。断言请求参数、候选选择、回退次序、提示与实际加载条数。DM-018 用真实自动匹配核对无结果时的提示与日志：开启「显示弹幕」才产生一次以「弹幕匹配失败」起头的提示、关闭时只写日志；特别篇跳过自动匹配也给出手动搜索提示且零请求；日志逐通道记录模式、条目与搜索片名、季集、TMDB、弹弹play 编号／片名通道与 danmu_api 的结果或错误、保留选择数，编号通道出错后回退片名仍无结果时两段错误都保留。提示的实际 InfoBar／OSD 呈现、位置与读屏不在该离线夹具内。原有弹幕测试同时验证签名、重定向、凭据轮换、发送授权/不重试和缓存失效，全部使用进程内替身。

## Lua（随包 LuaJIT，无媒体/窗口）

本树 `libmpv-2.dll` 必须与固定批准清单的 native entry 匹配；新树只取得相同批准字节的副本。夹具只初始化 `config=no / load-scripts=no / vo=null / ao=null / video=no / audio=no / idle=yes` 的 libmpv context，脚本路径只指本轮生成的合成脚本，不启动用户 `mpv.exe`，不加载任何媒体或网络。

```powershell
py ./tests/Momoka.DanmakuPerformanceTests/run-lua.py --root . --output ./work/perf-danmaku-lua/lua-final-new
py ./tests/Momoka.DanmakuPerformanceTests/run-lua.py --root . --output ./work/perf-danmaku-lua/lua-real-timers-new --real-timers
py ./tools/test-uosc.py --root . --output ./work/perf-danmaku-lua/uosc-final-new
# 预期退出 1；验证“断言失败不能算通过”的工具出口，保留失败证据。
py ./tests/Momoka.DanmakuPerformanceTests/run-lua.py --root . --output ./work/perf-danmaku-lua/lua-failure-new --inject-failure
```

Lua 专项采用真实脚本、真实 LuaJIT/JSON、假时钟/字幕属性/OSD 计数；链接原有功能测试中的实际 libass 接收检查。`--real-timers` 另开两个空闲 context，实际使用随包 Lua timer event loop，验证暂停尺寸稳定、文件取消、EOF 停轮询和新 cue 恢复；弹幕另以 48 次回调、每次 2 ms 合成工作和一次 122 ms 阻塞检查绝对截止时间不累积漂移、迟到时只画一次并跳过错过的显示时隙。它不加载媒体，字幕/尺寸/overlay 仍为合成边界，只证明原生 Lua 排程行为，不能代替实屏。不能与 `--baseline-source` 合用。

`run-lua.py --baseline-source <目录>` 只取明确命名 `baseline-momoka_danmaku.lua` / `baseline-momoka_subtitle_translation.lua` 的基点副本，可复测同夹具旧行为，结果标注 baseline，不能冒充最终修复测试。

- PERF-07：四万条/十次 20ms 连续 resize，静止零重排，快速变化只在稳定后一次重排；持续拖动 500ms 上界，暂停仍能 settle，seek 立即回显及强制刷新待定尺寸，宽高无效/返回原尺寸，旧 timeout 跨 clear/config/start/end/后继文件拒绝，文本宽度/转义复用且不采信 JSON 的 derived fields。
- PERF-15：暂停静态/clear/EOF 三段 60 秒计数；相同 cue 不再序列化，同画面不再格式化或提交；新片/新字幕/清除后恢复；字幕时间/轨道/显隐立即失效；相同/不同译文、字号/尺寸提交；晚 load-script 无需重放 file-loaded。播放期间仍保留 20Hz 属性校验，**不是零成本**；EOF/卸载时停轮询。

## 参考实现证据

### 弹幕实际合成节拍

弹幕使用单调时钟插值；`time-pos` 微小回退不硬重置，明确 seek、playback-restart、换片或大幅时间跳变才重新锚定。刷新优先显示器读数、无有效值回退 60 Hz，上限 480 Hz；按显示栅格绝对截止时间排程，迟到只画当前一帧并跳过旧时隙，不以本次绘制结束时间重新累计整段间隔。合成时钟和真实 Lua timer 回归不能代替实际展示证据。

`py tests/Momoka.DanmakuPerformanceTests/run-presentation.py --output artifacts/danmaku-presentation-new` 使用固定摘要的两段匿名本地视频、随包内核与当前生产 Lua，观察未附着窗口的 640×360 D3D11 composition 交换链、单个异步请求、清空后的原始像素与换片恢复。所有输出目录必须全新；不读取用户设置、访问网络或打开音频设备。刷新率显式固定 60 Hz，只是隔离绘制诊断；未附着、无音频的 Present 行为可能不符合真实显示节拍，媒体慢放或快放都失败，不通过缩短断言或修改同步开关洗绿。

**纠正旧指标口径。** `vo-passes/count` 是着色器 GPU 计时样本环长度，不是累计合成帧数。不同 fresh／redraw 阶段、不同着色器的样本池不能相加或作差后换算成合成 Hz。正式报告只在 `shader_diagnostics` 保留两端原始数据，并标明不能作为帧计数；删除旧 `osd_gpu_hz`／合成帧数指标。历史原始报告与失败记录仍保留，但其中这类 Hz 数值撤回帧率含义，不能用于确认旧版本或本次已达到 50 Hz。

Lua 轨迹以生产 `media_clock.at`／`position` 配对 ASS 坐标，另外记录同一次 render 进入／退出时间，不用返回后的时戳代替计算时刻，也不在测量起止额外调用 render。当前 60 Hz 隔离诊断要求 Lua 有效向左移动超过 50 次／秒、零向右回跳、最长停顿不超过 50 ms、移动间隔 P95 不超过两个显示帧，以及配置轨迹的速度误差 P95 不超过 15%、最大不超过 35%。起止必须仍是同一片、有效媒体时钟、未 EOF、`display-sync-active=true`，媒体按实时推进；清空后字形消失且不复活。Lua 坐标不是已显示像素，缺少实际展示采样必须标为未验证并退出 1，因此单独跑本未附着工作流不能通过实际流畅度验收。`--baseline-source <本地Lua快照>` 使用同一断言，`--inject-failure` 必须退出 1；工具继续拒绝 URL、UNC、重解析路径、错误摘要和已有目录，保留失败证据。

实际展示采集入口为 `screen-capture.py`，协议采用明确目标窗口 `window_hwnd`、`process_id`、局部 `roi`、`qpc_frequency` 和 `samples`；每项样本含 `at`、实际字形轨迹 `x`、桌面更新时间 `last_present_qpc`、`accumulated_frames`。`at` 来自 Desktop Duplication 的 `LastPresentTime`／QPC，不能用抓图循环的到达时间；`AccumulatedFrames > 1` 表示采集遗漏，不能当应用卡顿或通过，追踪失败也不得丢弃以抹平曲线。只保存获准窗口的局部弹幕区域，不保存完整桌面。输出 `results.json` 顶层采用上述协议，并含检查、指标、失败与覆盖边界；实际位置来自单行白字的列投影相关，需窄条 ROI、对比背景和不歧义的文字，跟踪丢失保留 `x=null`／`tracking_valid=false` 并失败。

先只运行不占桌面的工具自测：

```powershell
py -B tests/Momoka.DanmakuPerformanceTests/screen-capture.py --self-test
```

实际采集须在串行桌面验收中先核对窗口、所属 PID 和无私人内容的客户区；下面是待填 HWND／PID／矩形的示意，不能照抄执行。矩形使用物理像素 `x,y,width,height`，必须完全位于目标客户区及同一显示器。`--seconds` 接受 1.2–10 秒；`--minimum-hz` 不得低于 50，高刷验收还须与同条件网页对比，不能降低它洗绿。输出目录必须全新，ROI PNG 在采集结束后编码，避免图片写盘挤占实时采样。当前工具和协议存在不代表已经采得实屏结果。

```powershell-example
py -B tests/Momoka.DanmakuPerformanceTests/screen-capture.py --window <已核对的HWND> --pid <对应PID> --roi <客户区x,y,width,height> --seconds 3 --minimum-hz 50 --output <全新目录>
```

集成、独占和哔哩哔哩当前网页端须在同一显示器、刷新率、DPI、可视区尺寸、1 倍速及相近弹幕速度／密度下顺序采集。先证明采集无遗漏，再比较实际位置的有效更新率、最长停顿、P95／P99、向右回跳与速度波动，保留原始轨迹、时间戳和局部图。固定 60 Hz 的基础门槛仍为有效移动超过 50 次／秒、零向右回跳、最长停顿不超过 50 ms；这只是基础回归，还须达到同条件网页对照的观感，不能将 50 Hz 直接当作高刷屏的完整验收。真实服务播放仍遵守 CLAUDE.md 的授权边界，优先匿名本地素材。

`py tests/Momoka.DanmakuPerformanceTests/run-presentation.py --self-test` 不创建原生上下文。它覆盖固定内核摘要的接受与错误 DLL、旧 DLL、错误批准摘要拒绝，报告收尾、缺字段／无效时长、200 ms 停顿、右跳、速度交替、错误采样时戳、媒体慢放／EOF／跨片、缺实际展示数据与伪造 QPC／漏帧等反例；完整通过用例模拟了合格的实际展示采样，不把“有字段”当真实取证。另核对批准摘要、历史体验刷新章节仍保留 GPU 失败与未提交状态。任何失败都须写出非通过报告、原始观测及已算指标，退出 1；自测不代表 GPU 或实屏通过。

源码核对固定为 mpv `afd386480c27e8556e9fdef503a9ca82ab754d4f`。`player/playloop.c::handle_osd_redraw` 在正常播放时让 OSD 随视频帧重绘，`player/video.c::handle_display_sync_frame` 决定重复帧和同步补偿。`copy_frame_info_to_mp` 已移至 `video/out/gpu_next/video.c`，`video/out/gpu_next/video.c::copy_frame_info_to_mp` 将 `pass->num_samples` 限于 `VO_PERF_SAMPLE_COUNT` 后写入 `count`，`player/command.c::get_frame_perf` 输出该长度及相应样本。上游构建归档 `mpv-dev-lgpl-x86_64-20261210-git-afd386480c.7z` 的 SHA256 为 `cbc707c66e3d8f16abca355a2c36b4fcc8feb0f7a7fbe9c75e11419e5dfa9f75`，文件与完整来源索引见[播放器源码索引](../../assets/mpv-runtime/SOURCES.libmpv.txt)。Lua timer、属性写入和 shader 样本数都不能证明实际展示达到刷新率。

既有 ASS 转义与随包 `assets/mpv-ui/scripts/uosc/lib/utils.lua` 的 `ass_escape`（反斜杠与花括号分支）逐行核对，本次保留既有转义结果与换行政策。上述固定源码的 `player/lua/defaults.lua` 仍将 one-shot 定时器设为 `oneshot=true`，kill 清除定时器与截止时点，resume 按剩余间隔或 timeout 重排。overlay update 调用 `osd-overlay`，remove 发送 `format=none`。对应 DLL SHA256 固定为 `e20608e3c00a2d4d6329cff1164864cfccbd21ea482832dbbe7fce9989f046d1`，实际 native-timer 用例另证随包运行语义。此前旧内核的 GPU 失败记录继续保留，新内核的实际绘制与实屏结果须分别重验。

## 集成与批准边界

本树不发布、不改桌面快捷方式、不合父树或 master，不 push、不杀进程、不修改真实媒体/账号/设置。`assets/mpv-runtime/approved-payload.json` 原样保留；这两份已变 Lua 的旧批准 size/SHA 必然仍指向基点。父会话审查每文件差异和测试后，逐项更新这两条 UI 批准项并实际执行完整批准校验；不得从待测整体扫描重建清单或刷新 native/其他批准项。

合成 CPU 计时不等于真实播放帧延迟。resize 的全片重排成本依然存在（只合并次数、缓存文本并复用工作表）；文本派生缓存增加有限内存，拖动时 lane planning 最多滞后约 500ms，画布立即更新。主树全量测试、适用运行/截图、最终批准校验和交付由父会话以整合后的代码完成。


## 2026-10-30 客户端关停反证修复

Task.Run热缓存使Dispose与读取finally并发，不能只取消当前VM的一票后立即释放semaphore。正式DandanPlayClient在每个公开读/搜/发入口登记完整operation，统一ShutdownAsync先关入场并取消，再等所有operation退出才释放HTTP与gate；IDisposable不堵UI，应用VM真正关停先await。包括已被替换的旧票，已有发送仍不重试/重发。新增3项实际client及原样LoadDanmakuAsync关闭反例，与原49项合计52全通过；不靠catch ObjectDisposedException遮掩未排空。shutdown触发的已发写仍可能结果不明，不宣称server撤销。
