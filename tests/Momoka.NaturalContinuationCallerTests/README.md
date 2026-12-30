# R046 实际 VM 自然接续 caller：无窗口回归

独立控制台专项。构建时用 SDK 自带 Roslyn 从当前树逐字提取 `PlayerViewModel` 接续调用链的完整语法节点，与实际 Core DLL、窄 fake 播放边界一起编译；运行时验证自然 EOF 接续的暂存、顺序、来源失效和起播确认。不启动窗口、不连网络、不读真实配置或凭据。

## 真实与 fake 的边界

- 按 `global.json` 选中的 SDK 自带 Roslyn 按完整语法节点逐字提取当前树 `PlayerViewModel.Transport.StartPlaybackAsync`（含全部分支、递归和 finally）、`NextEpisodeToAutoPlay`、Play 包装、Stop、解析单集/父剧/兄弟列表、Enter/Leave，以及完整 `OnNowPlayingChanged` 和原所有权字段。没有手写新状态机，没有以 next 纯 decision 代替真实 caller。
- 实际 Core DLL 提供 `PlaybackContinuation`、`PlaybackResult/Ticket`、`StartIntent`、`EpisodeNavigation`、DTO、实际 `EmbySession.Capture/ExecuteAsync` 与匿名缓存 scope。lease 通过真实内部二参构造函数 `(Func<Task>, Task contextClosed)` 创建，取消通过真实内部 `CancelAsync` 反射调用；release 是计数托管回执。
- `FakePlayback.PlayAsync` 只保留与当前 Core 对齐的六参调用边界：ticket、scope、VM lifetime、preparation、独立 continuation token、expected lease；Validate/Stop/Play 的返回和 admission 由测试输入控制。**它不是实际 PlaybackService、PlayOperation、handle 或 native lease 的实现。** `Consumed` 是显式 fake 回执输入，绝非手抄 service/native 状态机；旧 Dispose 的 caller 等待/令牌传递可验证，实际 service gate 争用和原生换手仍归主线程。
- 元数据走实际 Scope/Client 的只读 GET 调用，但 `HttpMessageHandler` 只允许匿名 `.invalid` 的逐例内存路由；不使用网络传输，不创建真实 HTTP backend、不登录/restore，不读取配置、DPAPI 或凭据。无 SettingsStore，保护器任何调用直接失败；配置只用新建内存对象。图片/着色器/音量写回/WinUI 展示端点 inert；原 VM 的 hold、idle、item/source/reference 判断不替换。
- `ManagedQueue` 是纯托管同步上下文，不是 UI dispatcher、App、WinUI 窗口或桌面输入。无 libmpv/native/media、文件播放、后台真实服务或用户 mutex。

## 可执行覆盖

最初 50 个动态案例按下表分组；其后有的随产品改动退役（如 2026-11-03 去掉连播提示后的两种取消时点，见 `CallerCases.cs` 注释），也陆续加入了跨季查询归属、章节跳过、会话与用户队列、跨剧父级（R10）等用例，当前共 90 项，以运行输出的 `results.json` 为准。

| 范围 | 断言 |
| --- | --- |
| 自然末尾/不接续 | 末集、兄弟空、当前不在列表、下一季、auto 关闭/EOF 前关闭、非 Episode、UserQuit/Stopped/Error：真实结果 lease 恰一次 release，B 不启动 |
| 异常 | 最终 Noticed、RefreshRequested、自动下一集 Noticed、following Capture、release、Leave 回调异常；B 的 Refresh/Noticed/release 异常递归传播：每层 lease/finally 仍收尾 |
| 后继拒绝 | Validate 失败、不可 play、noSources、metadata 抛错、Series 无单集：B 不进入 Play；A release 完成 |
| 取消/Q | 原 scope 在 Capture 前/metadata 中撤销；lease 在 Refresh/下一集提示/metadata 中取消；准备在封面/metadata 中取消；旧 intent、Stop、VM lifetime：不启动 B，无遗留 hold |
| contextClosed fence | Q 的 closed Task 已完成但 lease cancel 回调尚未执行，真实 VM 仍传 expected lease/独立 token；fake admission 明确拒绝。**不据此声称验证实际 Core fence** |
| 正常继任 | fake 接受 B 后标记旧租约已消费，B 挂起期间显式 old Dispose 立即完成且恰一次；不等待 B 结束、不取消 B、无 Leave。B 结束后实际递归收尾 |
| 顺序/所有权 | C/B/A 依次 release，回执 hold=3/2/1、idle 均 false；最外层 hold=0 才 Leave，Leave 时 idle 仍 false，随后 idle 完成。旧 A 回来时 B 仍播放、hold=1、idle pending、B preparation owner/令牌保留 |
| 原行为 | following/siblings 在 Refresh 前捕获；默认源改 C 不挪走绑定 B，同 ID 跨源不混用；pending adoption 用 ReferenceEquals，同 ID 列表定位用 IdentityKey；换片预停失败只恢复原 DTO 引用；series 解析和多递归 finally 保持原路径 |
| 展示邻接调用 | 真实 `OnNowPlayingChanged` 在提交条目和来源后到达 `NotePlayerDisplay` 的托管回执；同 ID 跨来源换片再次通知，过期、仅音频及停止通知不误发。不执行显示偏好逻辑或原生推送 |

Play 的现有异常包装在内部 finally Leave 后仍可能再次 Leave；本 fixture 单独钉住既有两次调用，不在测试边界偷偷修成一次。它不是本题产品修复请求。lease release 抛错时 idle 仍在外层 finally 完成，但 cleanup 成功没有被声称。

## 来源与 fail closed

`Sources.json` 列出构建读取的 20 份来源：5 份 `PlayerViewModel*.cs` 是提取对象，其余 Core 播放/Emby 来源和 `ShaderCommandGenerationTests` 的辅助文件只做语法核对并记进来源事实。构建核对 C#/XML 语法、namespace/class/member 唯一、完整 Start 签名、唯一 await using、独立取消与 expected lease 传递；每个提取节点记下 offset/length/hash，并确认与原文本逐字一致。运行时再核当前树每份来源与每个提取成员的 SHA256 都等于本次构建所见、来源清单未改，并绑定构建时本树，记录实际 fixture/Core DLL hash；构建后改过来源或运行别处产物，都会在跑任何用例前失败。

2026-12-01 起仓库不再固定这些来源的整文件 SHA256。以前这 20 份文件的任何改动（注释、展示文案、相邻方法）都会让全方案构建报 `R046 SOURCE_HASH_MISMATCH`，必须手工重钉；现在无关改动照常构建。提取的调用链改了签名、去掉 await using、改了 PlayAsync 参数或 expected lease 传递时，上面的结构核对仍在构建期失败，其余行为变化交给动态用例判定。代价是改这些文件不再强制有人回头复核本专项。

`Test-SourceExtraction.ps1` 先调用 `Run-Caller.ps1` 构建并实跑当前源，再在本树 artifacts 下写独立只读输入，不碰产品：缺 Start、缺跨季入口、缺取消方法、重复 Start/Next、非法语法、错 namespace、缺 await using、外树入口共 9 个反例均预期 build 退出 1；另有 1 个无关改动（命名空间行后加一行注释）预期构建成功，提取出的方法逐字不变、偏移随之后移，且这份来自改动输入的产物在运行时被来源核对拒绝（退出 2，不跑用例）。最后重编译 untouched 当前源，再 no-build 跑实际 caller，不能运行失败提取后的旧产物。

## 复跑

```powershell
$root = (Get-Location).Path
& (Join-Path $root 'tests/Momoka.NaturalContinuationCallerTests/Run-Caller.ps1')
& (Join-Path $root 'tests/Momoka.NaturalContinuationCallerTests/Test-SourceExtraction.ps1')
```

第一行只跑实际 caller，`tools/run-regressions.ps1 -Suite Momoka.NaturalContinuationCallerTests` 调用的也是它；第二行是提取器反例，前后各自带一次 Run-Caller。两个脚本都接受 `-Dotnet`、`-Packages`，默认用用户目录下的 `.dotnet/dotnet.exe` 与 `.nuget/packages`；SDK 按 `global.json` 的 `rollForward` 策略接受同主版本、不低于固定版本的版本。

脚本按自身目录确定本树。只读取固定本机包缓存中的现有 3 份 analyzer nupkg，复制到本树 offline feed，缺包停止；所有 CLI home/temp/packages/http cache/logs 留本树。仅当次 `NuGetAudit=false`、`DOTNET_GENERATE_ASPNET_CERTIFICATE=false`；Release `--no-restore -m:1 -p:BuildInParallel=false -p:UseSharedCompilation=false -p:MSBuildNodeReuse=false`。当前 compile 零警告零错误才运行 `--no-build --no-restore`。不升级或新增测试框架包。

改动来源后无需同步任何清单。要提取新成员时改 `SourceExtractor/ExtractCaller.cs` 的成员表，要多读一份来源时改 `Sources.json`；不得改产品来适配 fixture。

## 历史

2026-10-24 建立本专项时的逐次构建/运行证据、主树整合证据，以及 2026-10-24 至 2026-11-30 间每次来源改动后的整文件 pin 同步记录，都在精简前的说明里：`git show e39aa53:tests/Momoka.NaturalContinuationCallerTests/README.md`。
