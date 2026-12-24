# 设置搜索、定位与重开

用户可以搜索设置项并跳到相应分类，关闭后再次打开设置窗口。匿名设置种子使用正式设置窗口和独立数据，允许检查这些用户操作而不改真实配置。

## Sub-features

- `settings-search-match` 搜索「播放后端」，提交后定位到播放器分类中的对应设置行。
- `settings-search-empty` 搜索无匹配词时显示空态。
- `settings-shortcut-dismiss-notice` 在「快捷键」分类搜索 Esc，验证退出与关闭提示共用默认键。
- `settings-reopen` 关闭设置窗口后通过重开按钮再次显示同一设置内容。
- `settings-entry-points` 从主窗口顶部和侧栏设置入口打开对应窗口。

## How to get to it (user POV)

- 普通使用从主窗口顶部设置按钮或侧栏「设置」进入；两个生产入口见 [ShellPage](../../../../src/Momoka.Shell/Views/ShellPage.xaml)，需分别记录验证。
- 匿名种子：检查台选择「聚合设置开窗」，AutomationId: `InspectSettingsOpening`，见[检查台](../../../../src/Momoka.Shell/ShellNavigationProbe.Inspect.cs)。等待初始化结束后，在返回窗口列表中选择本次进程的设置窗口。
- 设置输入框 AccessibleName: `搜索设置`，空态文本是「未找到匹配的设置项」，见 [SettingsPage](../../../../src/Momoka.Shell/Views/SettingsPage.xaml)。
- 「快捷键」分类另有 AccessibleName: `搜索快捷键`，见[快捷键行与筛选](../../../../src/Momoka.Shell/ViewModels/SettingsViewModel.Shortcuts.cs)。
- 匿名重开按钮「重新打开聚合设置」，AutomationId: `SettingsOpeningReopen`；退出该种子的按钮「完成开窗检查」，AutomationId: `SettingsOpeningDone`。入口定义见[设置种子](../../../../src/Momoka.Shell/ShellNavigationProbe.SettingsOpening.cs)。

## Driving it with Computer Use

Preconditions:

- 主技能 Launch 和 Doctor 成功；没有其他会话驱动桌面。
- `InspectSettingsOpening` 会先执行一轮匿名开窗、尺寸和主题检查；等待这轮结束、窗口稳定且「完成开窗检查」存在，再开始外部输入。

- **选择窗口。** 点击 `InspectSettingsOpening` 后刷新窗口列表。设置窗口原生标题为空，必须凭本次程序路径、拥有关系和实际「搜索设置」内容确认唯一窗口，不能猜标题「设置」或复用主窗口截图。
- **输入查询。** 从当前设置树点击「搜索设置」，刷新并确认焦点；用 `Control_L+a` 全选，重新观察焦点后用 `sky.type_text({window: targetWindow, text: "播放后端"})` 输入，每步之后刷新。
- **提交并定位。** 观察匹配建议，再执行 `sky.press_key({window: targetWindow, key: "Return"})` 并刷新；要求播放器分类为当前分类，「播放后端」下拉控件可见可用。只查看其当前值，不改变后端、不起播。
- **空态。** 在相同输入框输入 `verification-no-setting-2026`；刷新后要求出现「未找到匹配的设置项」。保存查询词、空态和仍可用的分类入口。
- **共用 Esc。** 清空全局查询，切到「快捷键」，在「搜索快捷键」中输入 `Esc`。匿名默认设置应同时列出「退出全屏 / 退出播放」与「关闭提示」，后者标注仅在集成播放器生效。保存屏幕与控件树。播放器中的按键优先级另按[弹幕与快捷键](../../../../docs/弹幕与快捷键.md#验证)核对。
- **重开。** 使用该设置窗口的关闭按钮，刷新确认窗口隐藏；重新选择主检查台窗口，点击 `SettingsOpeningReopen` 并刷新窗口列表，重新找到设置窗口。要求设置正文和搜索输入框能恢复，记录实际保留的查询和分类。
- **结束。** 选择本次主检查台窗口，点击 `SettingsOpeningDone`，等待回到检查台，再执行主技能 Cleanup。

## Gotchas

- 主窗口、设置窗口和弹出建议可能是不同窗口或瞬态表面；每次操作前选择实际拥有控件的窗口。
- 种子只覆盖匿名设置正文及重开操作，不证明顶部与侧栏生产入口已收到点击，也不证明真实配置存储。
- 初始自动检查会改变匿名窗口大小和主题；自动动作尚未结束时输入会互相干扰。三分钟种子等待超时后记为受阻，不继续操作已被销毁的页面。
- 不修改安全、隐私或账号设置。若找不到「播放后端」或搜索空态，记录实际查询、候选和缺失前提，不将代码中的设置行存在当运行成功。
