# 媒体恢复与输入回归（R07／R08）

实际Core协议与回执/季集规则，匿名HTTP，不连接服务器、不读取用户设置、不播放。

用例在 `MediaRecoveryTests.cs`，随主测试运行，名以 `R07-`、`R08-` 开头，共 16 项：飞牛明确禁止权限时菜单与执行判据一致（R07-007）、MoviePilot 显式端口往返（R08-002）、登录 401 区分二次验证与密码错误且只写一次（R08-003）、同一订阅 ID 的身份字段变化拒绝混合统计（R08-004）。最终实际WinUI与主树交付仍按CLAUDE.md串行验收。

```powershell
& "$HOME/.dotnet/dotnet.exe" build ./tests/Momoka.Tests/Momoka.Tests.csproj -c Release --no-restore
& "$HOME/.dotnet/dotnet.exe" run --project ./tests/Momoka.Tests/Momoka.Tests.csproj -c Release --no-build
```

## 并入主测试（2026-12-01）

原独立工程 `tests/Momoka.MediaRecoveryTests` 已退役。它另外注册的 `AniBtReceiptStateTests` 与 `AniBtPrepareConcurrencyTests` 本来就在主测试里逐条运行，不再重复；自有 16 项原样移入，断言未改。原红与过程失败的证据仍在当时工作树的 `artifacts/media-recovery`。
