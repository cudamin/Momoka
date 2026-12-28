# 通用弹窗的内部操作与取消

用户打开弹窗后，可以操作其中按钮、下拉框和菜单；取消时弹窗关闭，原页面保持原状。离线小表复用正式 ContentDialog 与点外关闭路径，适合验证实际鼠标输入是否到达弹窗。

## Sub-features

- `dialog-open` 从检查台打开小表，看到标题和内部控件。
- `dialog-inside` 点击内部按钮后弹窗仍在。
- `dialog-picker-menu` 改下拉选项、打开内部菜单并选择菜单项后，父弹窗仍在。
- `more-forms-reference` 从检查台启动设置与单集编辑器的主屏对照，核对切换主题、取消和重开。
- `more-forms-input` 标题框与锁定之间切换，清空、撤销后再次清空，点外取消不穿透。
- `dialog-close` 使用弹窗的「关闭」按钮取消，再打开验证可恢复。
- `dialog-outside` 点击可见遮罩区域后只取消弹窗，不触发后方控件。

## How to get to it (user POV)

- 用户在产品中从相应页面打开编辑或选择对话框，再操作内容并取消；各产品对话框分别记录其入口，通用小表不能代替上传、删除或保存行为。
- 本地图的匿名基线：检查台选择「点外关闭（小表）」，AutomationId: `InspectOutsideDismiss`。种子由[检查台入口](../../../../src/Momoka.Shell/ShellNavigationProbe.Inspect.cs)创建。

## Driving it with Computer Use

Preconditions:

- 主技能 Launch 和 Doctor 成功，本次检查台位于 Windows 主屏，未被其他窗口或工具抢占。
### 点外关闭小表

- 当前 UI 树出现「点外关闭（小表）」，原页状态已记录。

- **打开。** 从当轮 UI 树定位 `InspectOutsideDismiss` 对应的唯一按钮，使用 `sky.click`；刷新树和截图，要求出现「点外面关闭（离线小表）」及「内部点击」。保存 `dialog-open` 证据。
- **内部按钮。** 定位 AutomationId: `InspectDialogInside`，点击「内部点击」并刷新；标题、关闭按钮仍可见，弹窗不能消失。
- **下拉框。** 定位 AutomationId: `InspectDialogPicker`，点击后刷新，选择当轮树中的「第二项」；再次刷新并确认下拉显示「第二项」、父弹窗仍在。
- **内部菜单。** 定位 AutomationId: `InspectDialogMenu`，点击「内部菜单」并刷新；定位 AutomationId: `InspectDialogMenuItem` 对应「离线菜单项」，点击后刷新；菜单关闭，父弹窗仍在。
- **关闭。** 在弹窗内部定位唯一「关闭」按钮，点击后刷新；弹窗标题和内部控件从 UI 树消失，原检查台及原页仍可见。重新选择 `InspectOutsideDismiss`，确认弹窗再次出现；再次关闭。保存动作前后树和截图。
- **点外。** 单独一轮重新打开弹窗。按主技能点外关闭说明，在本次截图中选取确实属于该窗口遮罩且位于后方无副作用控件上方的区域，使用当轮 `screenshotId` 执行一次指针点击并刷新。要求弹窗消失、后方页面未切换。此步骤需要实际指针输入；仅关闭按钮通过不能算点外通过。

### 更多表单与设置实屏

单独打开匿名主屏检查台，确认最初的窗口可见且位于前台。从当轮树找到唯一的「更多表单与设置实屏」，AutomationId: `InspectMoreFormsReference`。正常点击一次，待其自动执行与 `more-forms` 相同的 UIA 流程。按[设置与更多表单对照](../../../../docs/开发与验证.md#设置与更多表单对照)检查设置、单集「更多 → 编辑元数据」、重开和取消，保留各状态主屏截图及完整日志。

仅在 `more-forms-foreground.json` 中 `inspect=true`、`confirmed=true`、`stage=complete` 且 `lost` 为空时继续核对结果。按本次分项断言判定，普通分区和检查台分列。失去前台或遮挡时整轮无效，禁止强行抢焦。点击入口以后的程序设焦、UIA 调用及遮罩处理器不计作实际键鼠。

### 更多表单键鼠取消

另开独立匿名主屏检查台，在当轮树里找到「更多表单键鼠取消」，AutomationId: `InspectMoreFormsInput`。点击后由 UIA 打开单集「更多 → 编辑元数据」，仅准备前件。[键鼠观察入口](../../../../src/Momoka.Shell/ShellNavigationProbe.MoreForms.cs)在弹窗标题显示本步提示，AutomationId: `MoreFormsInputInstruction`。从第 1 步开始记录实际输入，每次只做一个动作，等提示更新再继续。每步约 80 秒，整项上限 900 秒。按主技能保存前后 UI 树和主屏截图，检查台不会自动截图。

1. 在标题输入框的文字区用鼠标左键按下并释放，核对焦点在 `NameBox`。按 Tab 移到 `NameLock`，按 Shift+Tab 回到 `NameBox`。不要切换锁定。
2. 按 Ctrl+A → Backspace → Ctrl+Z → Ctrl+A → Backspace。两次全选都覆盖原题名。两次清空均显示错误并禁用保存，撤销后原文恢复、错误消失且保存可用。
3. 依主技能核对本轮 `screenshotId`，在当前窗体右侧无副作用的空白遮罩上单击一次左键。确认弹窗关闭、底页没有收到按下，页面保持原状。失去主屏前台、输入未到、错序或超时均保留失败，不补焦、不追加点击。读屏另验。

核对 `more-forms-input.json` 和 `more-forms-input-route.json` 来自同一 `run`。前者应有 `Steps=9`、`passed=true`、`underlying=0`、`result=None`。后者的 `reports` 应有 `action=backdrop-press`，并且 `physicalKeys=true`、`physicalPointer=true`，零写入、零播放。入口点击或单独调用关闭处理器不能证明点外取消。

## Gotchas

- 弹窗遮罩属于 Popup；先看当前窗口/相关瞬态窗口，不能因主树没有标题便认为已经关闭。
- 「内部点击」没有业务副作用，因此弹窗继续存在就是该子路径的预期状态。仅收到点击坐标不是处理器收到输入的证据。
- 小表缺少业务保存与失败恢复数据，不能据此宣称具体编辑、上传或删除流程已通过。
- 若窗口被遮住、输入权限被拒绝或桌面锁定，保留失败与证据，按主技能恢复；不得换注入工具绕过。
