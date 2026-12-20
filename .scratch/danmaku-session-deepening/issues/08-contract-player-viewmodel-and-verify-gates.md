# 08: 收缩播放器视图模型为薄 WinUI 适配器并完成全闸门与文档验收

**What to build:** 将桌面壳播放器视图模型的弹幕部分正式切换为委托核心 `DanmakuSession`（经由生产 `IDanmakuPlaybackHost` 与 Core mpv 线协议适配器），删除已迁移的约 1,600+ 行重复编排逻辑与约 55 个私有字段，让播放器视图模型彻底远离 7,930 行冻结上限；同时保持集成界面绑定、独占 uosc 面板/输入桥接、导航探针与 `MomokaProbes=false` 精简发布双轨兼容，通过全量离线闸门检查并同步架构文档。

**Blocked by:** 05: 在 DanmakuSession 补齐独占原生面板状态机并迁移 Momoka.DanmakuPanelTests; 06: 淘汰 Momoka.DanmakuPerformanceTests 的 Python 源码切片并直测 DanmakuSession; 07: 移除 Momoka.DanmakuSourceBoundaryTests 对播放器视图模型的源码切片

**Status:** ready-for-agent

- [ ] **播放器视图模型薄适配器收口**：在桌面壳实现生产 `IDanmakuPlaybackHost`（组合 Core mpv 线协议适配器、媒体会话元数据查询、播放状态读取、通知与 `ShellPrefs` 偏好广播），让播放器视图模型仅保留 WinUI 所需的可观察属性转发、`Visibility`／提示级别映射、UI 命令与生命周期/事件转发，彻底删除重复的匹配、加载、推送、发送与原生面板编排代码。
- [ ] **生命周期与容器释放归属不变**：播放器视图模型关闭时妥善取消并清理其持有的 `DanmakuSession` 状态与定时器/取消令牌，不越权释放容器单例（如 `DandanPlayClient`）。
- [ ] **探针与双轨构建兼容**：核对并保持现有弹幕发送导航探针及 `Momoka.DanmakuSourceBoundaryTests` 中的探针测试正常工作；同时验证默认带探针与精简发布（`MomokaProbes=false`）两套 Release 构建均零错误零告警。
- [ ] **结构与架构红线全部达标**：运行结构守卫测试确认 `PlayerViewModel` 家族总行数大幅下降且远低于 7,930 上限；运行 `Momoka.ArchitectureTests` 确认 Core 零 UI 引用且命名空间双向环 `<= 13`。
- [ ] **同步项目文档与执行全量离线闸门**：按项目文档维护规则同步更新架构总览与源码结构中的弹幕模块职责映射；运行闸门 1 质量脚本、闸门 2 主测试宿主（0 失败 0 跳过）与全量离线回归套件（`run-regressions.ps1 -All`），全部通过后以清晰摘要交付验收实证（提醒：提交前不将 `.scratch/` 临时票据目录纳入 Git）。
