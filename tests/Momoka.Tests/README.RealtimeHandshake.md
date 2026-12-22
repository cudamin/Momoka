# R-001：实时握手禁止自动重定向

## 当前行为与取舍

实际 `EmbyRealtimeConnection.ListenOnceAsync` 将 `HttpMessageInvoker` 传入 `ClientWebSocket.ConnectAsync`，其 `SocketsHttpHandler` 明确 `AllowAutoRedirect=false`。同源和跨源重定向一律当作握手失败，不把身份头或查询令牌带到下一站；保持原来源指数退避重连。2026-11-10 另按官方首页删除通用库轮询，见媒体库实时更新文档。默认代理、禁 Cookie 与不复用握手连接的行为保留。反向代理应直接接收既有 WebSocket 端点，而不是依赖客户端自动换端点。

2026-12-22 按 Emby 官方 JS/C# 客户端与服务端行为，仅对 `MediaServerKind.Emby` 的 WebSocket 握手线缆 URI 追加 `api_key` 查询参数（公开 URL 仍无令牌，内部 `EmbyRealtimeWireUri.ToString()` 脱敏，仅 `ConnectAsync` 取用）；Jellyfin／Plex／飞牛／REST 不恢复 URL 令牌，重定向仍全拒。握手异常统一转成不含原始 URI、原始消息与 `InnerException` 的脱敏 `WebSocketException`，日志只记类型。Emby 实时连接受「设置 → 通知 → Emby 实时库通知」开关门控，默认关闭，只在已连接 Emby 服务器时显示；`EmbyRealtimeWatch.Attach` 默认 `allowEmby=false`，关闭时整个跳过 Emby 来源，开启才带 `api_key`，Jellyfin/Plex 照常连接且 URL 无令牌。

## 执行

在当前工作树根目录，先按 `CLAUDE.md` 的 Release 串行标志成功编译当前 `tests/Momoka.Tests/Momoka.Tests.csproj` 与 Core，再运行：

```powershell
& "$HOME/.dotnet/dotnet.exe" run --project ./tests/Momoka.Tests/Momoka.Tests.csproj -c Release --no-build --no-restore -- realtime-handshake-fixture
```

当前 90 项：30 项三产品实际重定向边界、1 项等待首响应取消、Emby 令牌例外金丝雀（成功、401/403/500、连接拒绝、超时、同源/跨源 301/302/303/307/308、换令牌、超长帧、防扩散回归共 19 项）、新增 2 项 Emby 实时开关（默认关闭/缺键旧文件/备份恢复往返、Watch 关闭零 Emby 连接与 Jellyfin/Plex 照常无 URL 令牌/开启才带 `api_key`）、原有协议／101／重连／来源退出／退避回归、Plex 原生通知、Jellyfin 应用心跳，以及 16 项飞牛任务监控。注册于完整 Core；分套读数不能与完整 Core 相加。

2026-12-22 金丝雀用例使用每个用例独立占位令牌，断言仅授权 Emby 首站请求行收到 `api_key`（同时保留原鉴权头），所有日志、异常 `ToString()`/堆栈、线缆 URI `ToString()`、诊断文本与二跳端点的占位令牌计数为 0；并断言 Jellyfin、Plex、飞牛及 REST/图片/字幕地址工具仍不在 URL 携带令牌。官方客户端依据与本机最小实验见 `work/emby-ws-api-key-experiment/REPORT.md`，真实 Emby 会话挂载与 `LibraryChanged` 送达仍按媒体库实时更新文档待实服复验。

2026-11-09 新增范围与固定上游证据见 [媒体库实时更新](../../docs/媒体库实时更新.md)。Plex Watch 实际接收并回调来源；有效与无效样例也逐条直接断言解析结果，避免混合计数提前满足。Jellyfin 在回环上验证立即／周期／更新／重连心跳，阻塞发送替身另验证周期更新不取消网络写入、无并行发送；替身不代替真实 socket 回环。

## 真实执行的隔离边界

- 实际 Core、session、实时连接、`ClientWebSocket` 与默认网络 handler；REST 恢复为严格限制回环主机的匿名假传输。
- `EmbyRealtimeTests.Redirect.cs` 直接调用真正的一次 `ListenOnceAsync`，不启动自动重连，避免把返回原端点的重连误当同源跳转。
- 301／302／303／307／308 × Emby／Jellyfin／Plex × 同源相对位置／跨端口绝对位置；原站确实收到占位身份，第二站异步监听实际 TCP／HTTP 并统计请求行与请求头中的占位令牌，已接收但读取未完成时被取消仍计一次请求，不当作零。
- 原站 3xx 回复后一次握手必须抛 `WebSocketException`，第二站请求及身份字段为零、没有库变更通知或待接受的下一跳。等待首响应的取消不能等满 15 秒握手截止。
- 既有 101 连接、令牌替换后的重连、source-key 回调、收消息或退避中的来源退出仍执行。

## 原红与绿色证据

本树 `artifacts/staged-repair/batch07/r001/` 保留构建、读数、退出码、输入与产物 SHA256。修前产品源码对应 base `8865cc4dda46da100c06f5cd7cea413a6719604e`、新增边界测试共 37 项 **17 过／20 败**：Emby 第二站实收两类自定义身份字段；Jellyfin 标准 `Authorization` 被清除，但仍发下一跳，所以“请求必须为零”失败。没有真实凭据或真实服务器泄漏证据。

修后 37 项全过；观察器的取消计数随后收紧，因此修前与最终测试源码哈希不同，两次输入分别保存，不能称为完全相同的测试字节。后续补充证据以实际日志和 hash 为准，不擦掉原红。`.NET` 官方 v10.0.0／v10.0.11 源码与本机 10.0.11 reference XML 用于核对 overload、handler 默认代理／Cookie／连接生命周期；回环 IO 才是本轮运行证据，官方源码不替代本机运行结果。

## 未覆盖

本专项未建立 TLS 回环或模拟 HTTPS→HTTP 降级，不运行用户配置代理、真实令牌保存、WinUI 页面、native 或播放。本地全拒跳转策略对 TLS 同样配置为不跳转，但不宣称真实 TLS 链已验。2026-11-10 的独立只读实服握手/心跳结果见媒体库实时更新文档；它不属于匿名回环专项，也不证明新媒体事件已实际送达。

## 飞牛官方任务快照

实时专项同时登记 FnNasTaskWatchTests：生产每次成功/失败请求结束后等3秒再读task/running，每来源一条循环。首次成功只建基线，精确TaskItemScrap类型的unique ancestor旧减当前触发目录回调；无status过滤。失败保留基线，最新scope权限/代次、释放、退出和重复附加拒绝旧结果，并异步等待实际读取结束。首页调用者决定Attach/Release，生命周期有意比官方顶层TaskStore更窄，不新增全局后台。

十六项匿名内存HTTP测试使用实际Core、Session和FnNas接口；读取替身能挂起并忽略取消来证明晚结果拒绝和Dispose等待，延迟替身只用于决定性周期步进，生产固定3秒。没有真实服务器、凭据、扫描或媒体。原生飞牛入库推送仍未找到；task快照轮询不是WebSocket推送，也不直接读取媒体货架。

同身份令牌/权限修订跨在途读取时只丢弃该快照，保留上一成功基线，下一周期沿最新客户端继续读取；当前管理员资格失去才结束。修改周期与响应晚归属由新旧令牌及降权恢复匿名样例验证。

相同在线身份重复 Attach 不重启；来源集合变化保留未变身份的成功任务基线，新身份重新建立基线，Release 清除本页基线。资格停止与幂等判断在同一锁内，避免快速降权恢复后误停。
