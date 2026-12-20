# 07: 移除 Momoka.DanmakuSourceBoundaryTests 对播放器视图模型的源码切片

**What to build:** 将 `Momoka.DanmakuSourceBoundaryTests` 中针对播放器视图模型弹幕连接指纹、设置变更重载与发送输入重置的 Python 源码切片彻底移除，改为直接面向核心 `DanmakuSession` 断言这些来源边界与隐私隔离行为，同时保持与本 Spec 无关的 WinUI 弹幕面板、设置行与导航探针边界检查不变。

**Blocked by:** 03: 在 DanmakuSession 补齐双源自动匹配、剧季事实缓存、空镜像兜底与已保存匹配恢复; 04: 在 DanmakuSession 与 Core mpv 适配器补齐弹幕发送去重与原生输入状态机

**Status:** ready-for-agent

- [ ] **解除对播放器视图模型弹幕局部文件的切片依赖**：从 `Momoka.DanmakuSourceBoundaryTests` 的抽取脚本与工程配置中移除对播放器视图模型连接指纹、设置变更与输入重置代码块的字符串切片，不再生成对应的宿主切片文件。
- [ ] **直接断言 `DanmakuSession` 来源与隐私边界**：通过内存 `IDanmakuPlaybackHost` 直接驱动 `DanmakuSession`，完整覆盖来源模式切换（含扩展/收缩）、`danmu_api` 地址与旧令牌变更触发重载、旧令牌未清除阻断请求、不向日志泄露令牌密文，以及换片/重置时的输入草稿清理或保留行为。
- [ ] **严守 Out of Scope 边界**：不修改与本 Spec 无关的 WinUI 弹幕面板控件、设置视图模型与发送探针既有边界断言，保持其继续通过（注意记录探针调用对播放器视图模型转发入口的依赖，留给下一单 Contract 同步收口）。
- [ ] **独立提交与专项回归通过**：对应单个可独立回滚的 Git 提交；运行 `Momoka.DanmakuSourceBoundaryTests` 与主测试宿主全部通过且满足回归 runner 汇总校验。
