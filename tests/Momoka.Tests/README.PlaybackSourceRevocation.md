# R044：播放所属 scope 实际撤销

这组用例随主测试 `Momoka.Tests` 运行，用例名以 `R044` 开头。直接引用当前工作树的 Momoka.Core，运行真实 PlaybackService.PlayAsync／StopAsync，不复制生命周期实现，不启动 Shell、窗口、native 或真实播放器。

## 前件与边界

- reflection 构造匿名内存 EmbySessionScope.Identity，安装三个 source 和默认身份；不 SignIn、TryRestore、SelectSource、DPAPI、保存账号或读写配置。Session 的 store 为 null，SecretProtector 拒绝任何调用。默认切换只改内存字段并发真实 SourcesChanged 通知。
- 直接 IdentityLifetime.Cancel 模拟 SignOut 最后一步，不调用会 Persist 的 SignOut／EndSource。来源字典刻意保留，断言播放服务不改 sources；其它身份仍 available。session.Dispose 场景只测试真实退出的内存取消／清理，不涉及保存。
- IPlaybackBackend／IPlaybackHandle 为可挂起内存替身；开始／monitor／Stop／Dispose／同句柄交接有明确完成信号和计数。未建立时取消后不宣布开播，迟到句柄 Stop／Dispose 各一次；已建立时等 PlayAsync 完成、Finish 一次，StopAsync 等报告和 Dispose，之后新 source 仍可播放。
- 所有 HTTP 都由注入 handler 捕获，只允许 .invalid 域名的题内 POST 路由。拒绝认证及未安排请求，绝不使用默认网络 handler。上报身份已撤销时允许 ProgressReported=false；不改 Reporting.cs，不借当前默认身份补报，也不重新登录。
- 31 项注册用例覆盖准备、初始轨道读取、运行期（显式 scope／条目 scope、报告开关、控制通道）、在飞报告、普通默认切换、旧撤销／迟消息、新 launch supersede、同句柄／不重用、取消／停止／session 退出、异步清理、自然 EOF／UserQuit 终因及清理失败。矩阵内的组合是注册项；后续成功断言不另计用例。没有跳过项。
- 自然 EOF／UserQuit 已确认后才撤销的对照项保留真实终因及真实位置，不调用额外 client Stop，不把取消当播放错误或伪造用户观看历史。已有报告失败／取消的语义不变；离线证据不是服务器 exactly-once 或观看记录验收。

## 运行

先编译当前 Release 再运行主测试；R044 的 31 项计入主测试总数：

```powershell
& "$HOME/.dotnet/dotnet.exe" build ./tests/Momoka.Tests/Momoka.Tests.csproj -c Release --no-restore
& "$HOME/.dotnet/dotnet.exe" run --project ./tests/Momoka.Tests/Momoka.Tests.csproj -c Release --no-build
```

## 有效红绿与取舍

- 基点 dab7d3c7bf807fc49fdd2999b71d27c6e67a7e65，产品未改时：31 项，12 通过／19 失败／0 跳过／退出 1，red-build-02.log／red-tests-01.log。首次跑器同步等待 warning 的 red-build-01.log 未计证据；改为直接 await 异步入口、没有分析器压制后才取正式红。
- 首修只给 PlayOperation.Startup／Lifetime 链接捕获 scope.Lifetime：重新 Release build 零警告错误，31 项全过／0 失败／0 跳过／退出 0，green-build-01.log／green-tests-01.log。采用现有 monitor 取消 catch、恰一次 Stop task、Finish／release 与 request gate，不另建监听器／源事件／全局 Stop，不修改同窗或 EOF 后端。
- 最终证据为 final-build.log、final-tests.log、format-core.log、format-tests.log、scope-doc-lf.log（全部在本树 artifacts/r044）。只整理同一批 31 项的资源登记和 JSON 释放，不新增播放场景。
- 没有 full Core、SelfCheck mutex、R001／003／005／031 受限链重试、真实 server/native/WinUI/window/App/media 或发布推送。未验证真实后端销毁耗时、同窗视觉、服务器端处理次数／观看记录；本地提交只交主线程限定合并及当前代码重验，不计主树完成，快捷方式仍旧版。

## 主树整合验证（2026-10-24）

来源31项红绿属于 `C:/Users/89400/.codex/worktrees/r044-playback-source-revocation/Momoka`，不代替主树。限定整合时项目已最小入方案，主树当前31项全部通过／0跳过／退出0；完整Core2549项通过（本独立31项不混入Core注册数）。两份夹具仅格式修正，Lifecycle产品与来源逐字相同。主树日志 `artifacts/staged-repair/batch05/r044-*.log`，其中 `r044-final-tests.log` 为最终定向绿，`r044-full-core-tests.log` 为当前完整Core。

## 并入主测试（2026-12-01）

原独立工程 `tests/Momoka.PlaybackSourceRevocationTests` 已退役，入口、夹具和内存后端原样移入主测试，放在 `Momoka.Tests.PlaybackSourceRevocation` 命名空间里，与主测试其它夹具同名类型互不干扰。注册与断言未改，用例仍是 31 项；执行方式从独立工程的异步循环换成主测试的异步桥（`TestHarness.Test(string, Func<Task>)`），两者都在无同步上下文的控制台线程上等待每项完成。上文红绿证据与主树整合记录保留原样，其中的路径属于当时的工作树。
