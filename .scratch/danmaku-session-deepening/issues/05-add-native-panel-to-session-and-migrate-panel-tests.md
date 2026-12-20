# 05: 在 DanmakuSession 补齐独占原生面板状态机并迁移 Momoka.DanmakuPanelTests

**What to build:** 将独占播放模式下 uosc 原生弹幕面板的完整状态机迁入 `DanmakuSession`，在 Core mpv 线协议适配器补齐原生面板白名单状态 JSON 序列化与指令解析，并直接把 `Momoka.DanmakuPanelTests` 从手写的播放器视图模型局部类假桩迁移到 `DanmakuSession` + 真实 Core mpv 线协议适配器。完成后，原生面板的安全白名单、握手延迟打开、偏好校验与并发搜索/加载归属全部直测真实核心生产模块。

**Blocked by:** 02: 建立播放宿主接缝、Core mpv 线协议适配器与 DanmakuSession 核心主干; 03: 在 DanmakuSession 补齐双源自动匹配、剧季事实缓存、空镜像兜底与已保存匹配恢复

**Status:** ready-for-agent

- [ ] **独占原生面板状态机迁入 Core**：`DanmakuSession` 完整承接原生面板上下文生成与失效、脚本未就绪时的待打开排队与就绪补推、字体目录加载、结果集 ID 与候选索引绑定、以及 `open` / `close` / `set` / `cancelSearch` / `restore` / `search` / `load` 全动作处理。
- [ ] **严格白名单安全与输入边界**：原生面板下发的 JSON 快照仅包含白名单外观偏好、搜索默认值、字体名列表、状态文案与候选摘要，绝不包含 `danmu_api` 服务地址、令牌密文或任何凭据；所有入站面板请求继续执行体积上限、白名单动作、类型/数值范围、TMDB/季号/首播日期格式与当前播放/文件代次校验。
- [ ] **淘汰 `Momoka.DanmakuPanelTests` 手写局部类假桩**：删除该测试工程中对播放器视图模型局部类的直接编译链接与手写边界桩，改为实例化真实的 `DanmakuSession` 与真实的 Core mpv 线协议适配器（仅在最底层命令接收器与宿主元数据/设置处设替身）。
- [ ] **保持测试入口与既有覆盖不缩水**：保留 `Momoka.DanmakuPanelTests` 独立工程入口与回归清单登记不变，原有全部 20 项原生面板契约、白名单防泄露、握手与并发归属用例全部通过并按需补充边界用例。
- [ ] **离线验收全绿**：全方案 Release 构建、`Momoka.Tests`、`Momoka.DanmakuPanelTests` 与 `Momoka.ArchitectureTests`（Core 双向环 `<= 13`）全部通过。
