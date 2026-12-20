# 06: 淘汰 Momoka.DanmakuPerformanceTests 的 Python 源码切片并直测 DanmakuSession

**What to build:** 移除 `Momoka.DanmakuPerformanceTests` 构建期的 Python 源码切片步骤与切片脚本，将其中全部加载归属与自动匹配归属测试改为直接通过内存 `IDanmakuPlaybackHost` 适配器驱动核心生产模块 `DanmakuSession`。完成后，所有弹幕并发归属、换片串口握手、窗口形态修订、设置差量重载与 61 项自动匹配归属回归不再依赖脆弱的字符串锚点，同时完整保留 Lua、呈现与截屏性能探针。

**Blocked by:** 03: 在 DanmakuSession 补齐双源自动匹配、剧季事实缓存、空镜像兜底与已保存匹配恢复; 04: 在 DanmakuSession 与 Core mpv 适配器补齐弹幕发送去重与原生输入状态机; 05: 在 DanmakuSession 补齐独占原生面板状态机并迁移 Momoka.DanmakuPanelTests

**Status:** ready-for-agent

- [ ] **删除构建期 Python 源码切片**：移除 `Momoka.DanmakuPerformanceTests` 工程文件中的构建前 Python 抽取目标与对应源码切片脚本，不再生成切片中间文件，也不再拼凑假播放器视图模型局部类。
- [ ] **直连真实 `DanmakuSession` 接口**：构建轻量、可复用的内存 `IDanmakuPlaybackHost` 测试适配器，将加载归属、自动匹配归属、凭据边界、持久化与工作流测试全部改为直接调用 `DanmakuSession` 与统一匹配规则模块的公开/内部契约，不断言私有字段。
- [ ] **零缩水保留既有覆盖与探针**：原有归属、竞态、同窗换片、缓存性能、客户端生命周期用例一条不删且全部通过；既有的 Lua 运行脚本、呈现报告与截屏验证脚本及其自测保持原样可用。
- [ ] **独立提交与专项回归通过**：对应单个可独立回滚的 Git 提交；运行 `Momoka.DanmakuPerformanceTests`、主测试宿主与 `Momoka.ArchitectureTests` 全部通过且测试汇总格式满足回归 runner 要求。
