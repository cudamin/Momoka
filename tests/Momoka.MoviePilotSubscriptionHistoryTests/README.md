# MoviePilot 订阅历史页面回归

该专项执行主测试宿主中的历史页夹具源码，加载当前工作树的 x64 Release `Momoka.dll`，检查电影／电视剧分页、删除回填、页面离开取消、连接变化清空及删除确认边界。请求使用匿名 `StubTransport`，不启动 WinUI 窗口，也不连接真实 MoviePilot 服务。历史活动的 `history=true` 列表、分页与详情请求由主测试宿主中的 `MoviePilotSubscriptionActivityTests` 覆盖。

同时通过匿名 SSE 传输和可控 UI 队列执行正式日志 ViewModel，验证取消后的排队日志不回填、刷新时旧流不能结束新流状态，以及连接变化后旧日志和直接重载失效；这些断言不证明实际弹窗、DispatcherQueue、文件框或 UIA 行为。

在仓库根目录运行：

```powershell
./tools/run-regressions.ps1 -Suite Momoka.MoviePilotSubscriptionHistoryTests
```

统一 runner 会先编译当前 x64 Release Shell，再编译并运行本专项；报告与分阶段日志保存在 `artifacts/regressions/` 下的新目录。
