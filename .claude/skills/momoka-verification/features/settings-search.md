# 设置搜索、外观、界面动画、快捷键与重开

用户可以搜索设置项并跳到相应分类，关闭后再次打开设置窗口。匿名设置种子使用正式设置窗口和独立数据，允许检查这些用户操作而不改真实配置。

## Sub-features

- `settings-search-match` 搜索「播放后端」，提交后定位到播放器分类中的对应设置行。
- `settings-search-empty` 搜索无匹配词时显示空态。
- `settings-appearance-search` 从其他分类搜索常驻的高级项，提交后滚动到控件并交接焦点。
- `settings-appearance-color` 选择模式，预览颜色，取消、确认与恢复默认。
- `settings-appearance-preset` 选择主题预设，切换深浅、微调颜色并核对独立保存与字体保留。
- `settings-appearance-profile` 调整文字，切换深浅并核对共用与独立偏好。
- `settings-motion-search` 搜索「UI 动画」，核对三档的定位、相邻行和焦点。独立硬件加速开关只在完整档显示，旧 GPU 选项始终不可达。
- `settings-motion-preferences` 逐档选择并切换独立硬件加速开关，核对中断与重开。另用匿名旧值验证十二种存档组合和启动恢复。
- `browse-shortcut-entry` 浏览时打开并聚焦搜索或打开设置，改绑和解绑立即生效。
- `settings-shortcut-filter` 分类与当前按键取交集，空态、动作计数和从属参数同步。
- `settings-shortcut-availability` 在匿名设置中核对弹幕分类随开关隐藏与恢复。
- `settings-shortcut-rebind` 键盘录制、冲突取消与替换、清除绑定和恢复全部。
- `settings-shortcut-dismiss-notice` 在「快捷键」分类搜索 Esc，验证退出与关闭提示共用默认键。
- `settings-reopen` 关闭设置窗口后通过重开按钮再次显示同一设置内容。
- `settings-inline-host` 设置页承载于主窗时不重复标题，返回后恢复主页历史。
- `settings-entry-points` 从主窗口可见的设置入口打开对应窗口。
- `settings-update-banner` 核对启动和手动检查的版本更新横幅、下载链接及打开失败后的重试。

## How to get to it (user POV)

- 普通使用从侧栏「设置」进入，见 [ShellPage](../../../../src/Momoka.Shell/Views/ShellPage.xaml)。按实际可见入口记录。
- 启动时发现较新的正式版，主窗口顶部会显示横幅。在「设置 → 关于」点击「检查更新」，发现新版后在设置窗口顶部显示横幅。两处的「打开下载页」链接使用同一自动化标识 `OpenUpdateDownload`，见[提示条](../../../../src/Momoka.Shell/Views/ToastBar.cs)。
- 匿名种子：检查台选择「聚合设置开窗」，AutomationId: `InspectSettingsOpening`，见[检查台](../../../../src/Momoka.Shell/ShellNavigationProbe.Inspect.cs)。等待初始化结束后，在返回窗口列表中选择本次进程的设置窗口。
- 另开匿名检查台选择「主窗内设置布局与返回」，AutomationId: `InspectSettingsInlineHost`。独立窗的侧栏入口另按[键盘登录到设置](library-search.md#键盘登录到设置)操作。
- 设置输入框 AccessibleName: `搜索设置`，空态文本是「未找到匹配的设置项」，见 [SettingsPage](../../../../src/Momoka.Shell/Views/SettingsPage.xaml)。
- 「界面 → 高级」与其他分组一样常驻，含 AccessibleName: `界面基础字号`，见[外观设置](../../../../src/Momoka.Shell/ViewModels/AppearanceSettings.cs)。选色浮层中的 AutomationId: `HtmlColorHexBox` 见[颜色选择器](../../../../src/Momoka.Shell/Views/HtmlColorPicker.xaml)。
- 「界面 → 界面外观」在颜色模式后提供 AccessibleName: `主题预设`，选项来自[成对主题预设](../../../../src/Momoka.Core/Theming/AppearancePresets.cs)，选择与刷新由[外观设置](../../../../src/Momoka.Shell/ViewModels/AppearanceSettings.cs)负责。
- 「设置 → 界面 → 界面偏好」中的下拉框 AccessibleName: `UI 动画` 提供「关闭、精简、完整」。完整档下一行为 AccessibleName: `UI 动画 GPU 硬件加速`，再下一行为 AccessibleName: `封面文字对齐`。精简和关闭档隐藏加速行，封面文字对齐紧接下拉框。核对[设置行](../../../../src/Momoka.Shell/ViewModels/SettingsViewModel.Cards.About.cs)和[英文资源](../../../../src/Momoka.Shell/Localization/SettingsEnglish.json)中的 UI animations（Off、Reduced、Full）、GPU hardware acceleration for UI animations 与 Cover caption alignment。匿名新装初始为完整，旧 GPU 字段缺省时按关读取。新独立开关在新装和旧版升级后默认关闭，由用户主动开启。隐藏加速行保留其选择，不留说明或空白。
- 同一分类的「详情页外观」有下拉框 AccessibleName: `右上角显示`。切换[右上角内容](../../../../src/Momoka.Shell/ViewModels/SettingsViewModel.DetailCustomization.cs)可收放「预告片」卡里的 AccessibleName: `详情页自动播放`。
- 「快捷键」分类另有 AccessibleName: `搜索快捷键`、AccessibleName: `快捷键分类` 和 AutomationId: `ClearShortcutSearchButton`，见[快捷键行与筛选](../../../../src/Momoka.Shell/ViewModels/SettingsViewModel.Shortcuts.cs)和[按键录制](../../../../src/Momoka.Shell/Views/ShortcutCaptureBox.xaml.cs)。
- 匿名重开按钮「重新打开聚合设置」，AutomationId: `SettingsOpeningReopen`；退出该种子的按钮「完成开窗检查」，AutomationId: `SettingsOpeningDone`。入口定义见[设置种子](../../../../src/Momoka.Shell/ShellNavigationProbe.SettingsOpening.cs)。

## Driving it with Computer Use

Preconditions:

- 主技能 Launch 和 Doctor 成功；没有其他会话驱动桌面。
- `InspectSettingsOpening` 会先执行一轮匿名开窗、尺寸和主题检查；等待这轮结束、窗口稳定且「完成开窗检查」存在，再开始外部输入。

- **选择窗口。** 点击 `InspectSettingsOpening` 后刷新窗口列表。设置窗口原生标题为空，必须凭本次程序路径、拥有关系和实际「搜索设置」内容确认唯一窗口，不能猜标题「设置」或复用主窗口截图。
- **输入查询。** 从当前设置树点击「搜索设置」，刷新并确认焦点；用 `Control_L+a` 全选，重新观察焦点后用 `sky.type_text({window: targetWindow, text: "播放后端"})` 输入，每步之后刷新。
- **提交并定位。** 观察匹配建议，再执行 `sky.press_key({window: targetWindow, key: "Return"})` 并刷新；要求播放器分类为当前分类，「播放后端」下拉控件可见可用。只查看其当前值，不改变后端、不起播。
- **空态。** 在相同输入框输入 `verification-no-setting-2026`；刷新后要求出现「未找到匹配的设置项」。保存查询词、空态和仍可用的分类入口。
- **常驻分组搜索。** 确认「界面 → 高级」下方的设置直接可见，默认无行间线。切到「主页」。按 Ctrl+F 搜索「界面基础字号」，仅输入时应留在主页。按回车后应切到界面，滚动到「高级」中的数字框且焦点在框内。
- **动画搜索。** 从「主页」按 Ctrl+F 搜索「UI 动画」，按回车后焦点应到下拉框，档位不变。在三个档位分别搜索旧名称「GPU 动画加速」，均不应出现对应建议。英文环境用 UI animations 和旧名称 GPU acceleration for animations 复验。
- **独立加速。** 在完整档搜索「UI 动画 GPU 硬件加速」，提交后焦点应到开关。默认应为关闭，用空格开启后立即保存。切到精简和关闭时加速行及说明一起隐藏，搜索不返回此项；切回完整仍为开启。关闭并重开设置窗后保留值。英文环境核对 GPU hardware acceleration for UI animations。只操作匿名设置，不改变系统或视频播放设置。
- **三档选择。** 在匿名设置中展开「UI 动画」，用方向键和回车依次选「精简」「关闭」「完整」。每次核对控件名称、说明和选中值。选「关闭」时切到其他分类再返回，仍应选中「关闭」。重开窗口后再次核对档位。全程不起播。
- **键盘顺序。** 完整档按 Tab 应从「UI 动画」到「UI 动画 GPU 硬件加速」，再到「封面文字对齐」，Shift+Tab 原路返回。精简和关闭档按 Tab 直接从下拉框到封面文字对齐，没有加速控件、说明或空隙，控件树中也不能有隐藏的焦点停靠点。
- **中途更改。** Windows 允许动画时，把「右上角显示」从「背景图/预告」改为「艺术图」，等「详情页自动播放」收起，再选回「背景图/预告」。在该行淡入时换档，另试切分类、关窗与重开。记录起始、中间和结束画面，核对相邻卡片、裁切和焦点。旧动画不得回写状态、留下残影或抢走焦点。未捕获中间帧就记为未验。
- **配色。** 依次选择「跟随系统」「浅色」「深色」，每次核对唯一选中项、焦点和窗口深浅。打开「强调色」，输入 `#12` 时应有错误提示且不能完成。输入 `#000000`，核对原始 HEX 和「对比度调整后」，点「取消」保留原值。重新打开并提交 `#FFB45E`，关闭再开应保留。点「默认」再取消，确认刚才的颜色仍在。最后点「默认」和「完成」恢复单色。对「应用背景色」「主要文字颜色」分别试 `#23182C` 和 `#FFFFFF`。
- **字体与分开保存。** 从匿名默认值开始，选「深色」，在「高级」开启「分别设置浅色和深色模式」。将字号改成 20、12，每次回车后核对标题大于正文、正文大于说明，焦点留在数字框。点「恢复字号」应为 14。选择 `Segoe UI` 和「半粗」，切到浅色应为原字体，回深色应恢复刚才的选择。关闭分开设置应回到共用值，再开启仍保留深色偏好。点「恢复当前外观」行的「恢复默认」，核对颜色模式、分开设置和透明效果保持原值。
- **分类键盘顺序。** 从快捷键搜索框按 Tab 应到已选分类，再按一次到首个按键框。用 Shift+Tab 沿原路返回。设置有效筛选后，分类和首个结果间应多停一次「清空筛选」。用方向键切换分类，Home 跳到「全部」，End 跳到最后一项，回车或空格确认。核对焦点框和分类选中状态，不能停在空白分组上。
- **分类与交集。** 在「快捷键」用 Tab 进入「搜索快捷键」，输入 `Alt + [`。用 Tab 和方向键选择「字幕」，应只剩「字幕缩小」。保持查询选「播放与进度」，应为 0 项并给出空态。清空文字后应保留分类。输入「长按快进倍速」，「快进」、跨度和倍速一起出现，计为 1 项。用键盘激活「清空筛选」，应回到「全部」、搜索词清空、焦点在输入框。另验搜索框内 × 只清文字。
- **跨分类定位。** 选中「截图」，按 Ctrl+F 在全局搜索框输入「长按快进倍速」。仅输入时保留「截图」。提交后局部筛选应解除，目标数字框进入视口并获得焦点。
- **可用性。** 在匿名内置播放器设置中打开「弹幕 → 启用弹幕」，保留默认来源。到「快捷键」选择「弹幕」，把「弹幕显示开关」改绑为 Ctrl+F9。回「弹幕」关闭该服务，再看快捷键应隐藏弹幕标签和行，选中「全部」。保持分类不变，重新开启服务，弹幕分类和绑定应一起恢复。仅验本地开关，不尝试匹配或播放。
- **改绑。** 在新的匿名设置窗口搜索「播放 / 暂停」，用 Tab 移到按键框，按回车进入录制，按 Ctrl+F9。改搜 `Ctrl+F9` 应能找到该动作。重新录制 `M`，在冲突框取消，原绑定应保持。再录一次并选择「替换」，当前结果应改为「静音」，查「播放 / 暂停」应显示 `M`。用行内「清除快捷键」解绑，搜索「未设置」核对此行。保持筛选执行「恢复默认快捷键」，应同时恢复播放的空格和静音的 `M`。另验录制开始后点到别处取消，在搜索框输入空格只修改查询。
- **共用 Esc。** 清空全局查询，切到「快捷键」，确认「全部」已选中，在「搜索快捷键」中输入 `Esc`。匿名默认设置应同时列出「退出全屏 / 退出播放」与「关闭提示」，后者标注仅在集成播放器生效。保存屏幕与控件树。播放器中的按键优先级另按[弹幕与快捷键](../../../../docs/弹幕与快捷键.md#验证)核对。
- **重开。** 使用该设置窗口的关闭按钮，刷新确认窗口隐藏；重新选择主检查台窗口，点击 `SettingsOpeningReopen` 并刷新窗口列表，重新找到设置窗口。要求设置正文和搜索输入框能恢复，记录实际保留的查询和分类。
- **结束。** 选择本次主检查台窗口，点击 `SettingsOpeningDone`，等待回到检查台，再执行主技能 Cleanup。

### 主题预设

在新的匿名 `InspectSettingsOpening` 设置窗中选择「界面」，确认颜色模式后能找到「主题预设」。先把字号设为 18、字重设为半粗并记下透明效果。展开下拉框，按[中文目录](../../../../docs/前端一致性.md#25-色彩和主题角色)依次选择全部 28 套，核对默认后紧接赤陶，复古暖棕后依次为靛蓝、珊瑚红，夜枭后为北境。每次查看强调色、应用背景色、主要文字颜色与当前预览，再分别切换浅色和深色。中文界面所有选项应为中文，英文界面显示对应译名；更改显示语言后已保存的预设保持不变。预设名称应保留，配色随模式切换，字号、字重和透明效果保持原值。用 Esc 关闭下拉框不应改变当前选择。

选择奶油猫后打开强调色，输入 `#FFB45E` 并完成，下拉框应显示「自定义」。关闭再开设置窗，核对自定义颜色仍在。再次选择奶油猫，三项颜色应恢复预设，字体偏好保持原值。开启「分别设置浅色和深色模式」，在深色选常绿森林、浅色选晴空蓝，往返切换应各自保留；关闭后应回到原共用预设，重新开启仍有两档选择。最后使用「恢复当前外观」，只将活动档的预设、颜色和字体恢复默认。

展开时核对每项左侧均有圆形 Aa 色样，圆底与字母分别对应该预设的应用背景与强调色；收起后已选项仍显示色样。切换深浅模式和自定义颜色，色样应同步，其他普通下拉不应出现圆圈或占位间距。沿列表滚动到最后一项，核对名称和色样完整显示，再用键盘选择、Esc 取消与重新打开。名称保留原生焦点、选中及高对比度文字，读屏不重复播报 Aa。

核对名称右侧的四段配色预览条依次展示窗口背景、卡片底色、正文、强调色，展开列表与收起的已选项都应可见。缩窄设置窗并检查长名称和较大文字，预览条应随名称右侧剩余空间缩小，名称与原生下拉箭头仍在可用区域。切换深浅及微调颜色后核对四段同步；其他普通下拉既无预览条，也无条带占位。分别保留展开、收起与窄窗截图，装饰条不应增加读屏节点或点击目标。

自动流程单跑 `settings` 分区的[外观检查](../../../../src/Momoka.Shell/ShellNavigationProbe.SettingsAppearance.cs)。它操作生产 ComboBox 和模式控件，核对 28 套预设的深浅配色、实际 Aa 色样与匿名保存重读；检查 `settings-appearance-evidence.txt` 和 `settings-appearance-preset-*-screen.png`，展开图应实际展示列表顶部、中部和底部的中文选项，并逐张核对名称右侧四段预览条。自动设置控件、实际键鼠、系统跟随与高对比度分别记证据。

### 浏览导航快捷键

匿名主屏检查台选择「浏览搜索与设置快捷键」，AutomationId: `InspectBrowseShortcuts`，见[检查台入口](../../../../src/Momoka.Shell/ShellNavigationProbe.Inspect.cs)与[浏览流程](../../../../src/Momoka.Shell/ShellNavigationProbe.BrowseShortcuts.cs)。此入口先通过检查台的无操作文字取得前台，按所有权归还指针后再自动向本次前台窗口发送按键，执行期间不要同时输入；`shortcuts` 分区也运行同一流程。

在匿名主页按 F1，按名称或当前按键筛选，输入无匹配文字后清空，再按 F1 关闭并核对焦点。进入有筛选入口的影视库按 Ctrl+Shift+F，关闭后按 F5，只刷新当前页。进入匿名详情按 Ctrl+Enter，确认请求目标只到匿名播放边界。回到浏览页按 Alt+Home 回主页，有音乐底栏时按 Ctrl+Shift+M 展开再按 Esc 收起。核对日历 F5 单次执行，改绑和解绑后旧键不再刷新。

流程从未登录输入框验证快捷键不穿透，再进入匿名浏览页按 Ctrl+K，应打开搜索页并聚焦输入框。输入词后把焦点移回导航，再按 Ctrl+K，应复用搜索页并保留词。编辑框中按 Ctrl+, 不打开设置，账号弹层打开时 Ctrl+K 不穿透。回到导航焦点后按 Ctrl+, 应打开独立设置窗并保留浏览页面。匿名改绑后新键有效、旧键失效，解绑后均不执行；菜单快捷键另按[字幕与选集菜单快捷键](players.md#字幕与选集菜单快捷键)核对。

核对本次 `browse-shortcuts.json` 的阶段、页面、搜索焦点、设置窗状态与 `plays=0`，并查看 `browse-shortcut-search-screen.png`。程序设焦、匿名身份准备和自动发送按键分别记录；该回执不证明真实服务器、读屏或用户手动操作。地图及文档文本检查只证明入口可定位，不算运行通过。

### 主窗内设置

单独从检查台选择 `InspectSettingsInlineHost`。等[匿名检查](../../../../src/Momoka.Shell/ShellNavigationProbe.SettingsOpening.cs)完成，期间不要干预输入。检查台从正式 `ShellPage.Open` 开始将设置页放入主页所在的 Frame。核对 `settings-inline-host-1100-screen.png` 和 `settings-inline-host-760-screen.png`，主窗 48 DIP 标题栏下紧接设置页，不重复独立窗标题，不显示路径条，搜索框与正文不重叠。

检查回执应记录用例成功。探针在拍图后才用程序填入无匹配词，核对空态出现及清空后消失，再通过 UIA 调用返回按钮。应回到主页，历史栈恢复原深度，可前进，未起播。两张图仅展示布局，真实键入和返回按键另验。

### 设置下拉选择实屏

单独打开匿名主屏检查台，确认窗口自然取得前台。用当轮树找到唯一「设置下拉选择实屏」，AutomationId: `InspectSelectionSurfaces`，正常点击一次。按[设置下拉选择实屏](../../../../docs/开发与验证.md#设置下拉选择实屏)检查五组主屏图和回执，特别对照蓝灰自定义背景上的媒体和版式两行。失去前台或遮挡时保留失败。只计这次入口点击，后续 UIA 展开与选取、程序设焦和物理键鼠分别记录。

### 设置双宿主实屏

另开匿名主屏检查台，在当轮树确认唯一「设置双宿主实屏」，AutomationId: `InspectSelectionHosts`。自然取得前台后正常点击一次。按[设置双宿主实屏](../../../../docs/开发与验证.md#设置双宿主实屏)依次检查页内回退和独立设置窗的深色、浅色、蓝灰、深浅分设和大字。深色展开中另验切换与复原，共 44 张实屏。逐组核验前台、选择和字段焦点。只计本次入口点击，后续 UIA 和程序设焦单列。

### 设置下拉键鼠选择

另开匿名主屏检查台并核对前台，找到唯一「设置下拉键鼠选择」，AutomationId: `InspectSelectionInput`。按[设置下拉键鼠选择](../../../../docs/开发与验证.md#设置下拉键鼠选择)随当轮提示单击、悬停、Esc 取消，再用 Shift+Tab、Tab、空格、一次向下键和 Enter 完成选择。核验八对实屏和 `selection-input.json`，失焦或顺序错误保留失败，不能用 UIA 代替键鼠。

### 设置下拉纯键盘

在独立匿名主屏检查台核对前台，找到唯一「设置下拉纯键盘」，AutomationId: `InspectSelectionKeyboard`。点击后只用键盘，逐步等待[提示框](../../../../src/Momoka.Shell/ShellNavigationProbe.KeyboardManualPrompt.cs)更新，AutomationId: `KeyboardManualInstruction`。按[设置下拉纯键盘](../../../../docs/开发与验证.md#设置下拉纯键盘)检查首次 Tab 进入、取消、再次进入与提交。保存 `selection-keyboard.json` 与八对状态记录，勿与鼠标悬停流程合并。

## Gotchas

- **匿名恢复和导出。** 运行 `settings` 分区，核对[设置探针](../../../../src/Momoka.Shell/ShellNavigationProbe.Settings.cs)的四张主屏图。占用匿名主文件时，`settings-read-blocked-screen.png` 应提示暂停保存和重启。关于页的 `settings-backup-error-screen.png` 应显示固定写入提示，`settings-restore-invalid-screen.png` 应拒绝无偏好文件，`settings-restore-confirm-screen.png` 应说明缺项使用默认值且默认取消。文件选择器用匿名委托替代，另在隔离环境手动核对原生选择框。勿选用实际设置文件做覆盖测试。
- **持久化与通知。** 用 [SettingsTests](../../../../tests/Momoka.Tests/SettingsTests.SchemaRecovery.cs) 核对版号冲突、旧字段和无偏好文件，用 [设置页夹具](../../../../tests/Momoka.Tests/SettingsPageStateTests.cs) 核对导出失败后重试、恢复取消零写入及图片预算和轮换秒数的独立通知。通知次数只说明是否触发整页刷新入口。

- `InspectSettingsOpening` 拒绝联网，没有模拟发布数据。验证更新横幅时，先结束检查台，再按[版本更新横幅](../../../../docs/开发与验证.md#版本更新横幅)单独运行 `shell` 分区。匿名更新源先返回正式版，再返回预发布版。核对启动提示等待已有警告关闭，关闭自动检查后仍能在独立设置窗口手动检查，隐藏窗口后旧链接消失，迟到的结果不会覆盖新提示。模拟浏览器记录目标地址，实际浏览器启动和文件下载另验。
- [正式分支](../../../../src/Momoka.Shell/Views/ShellPage.xaml.cs)在 `ShowSettings` 中仅当 `SettingsWindow.TryCreate` 返回空且无可用独立窗时才进入上述回退。该检查未触发真实建窗失败，也不验证 `Show` 失败。`--probe-shell inspect` 不与 `--probe-section` 合用，单跑 `settings` 分区不执行此检查。

- 主窗口、设置窗口和弹出建议可能是不同窗口或瞬态表面；每次操作前选择实际拥有控件的窗口。
- 每次只验证一条路径，切换工作流时重新按 Launch 和 Doctor 取得匿名窗口。匿名字体目录只提供 Microsoft YaHei UI 和 Segoe UI。记录屏幕与 UI 树中的选中、焦点、裁切和计数。系统高对比度、跨 DPI、文字缩放和缺字回退各自取证。
- [检查台的匿名设置服务](../../../../src/Momoka.Shell/ShellNavigationProbe.cs)在本轮隔离目录保存设置。`InspectSettingsOpening` 不覆盖侧栏入口或播放器响应。实际按键映射另验，录制时 Esc 本身可绑定。勿在普通用户配置上练习恢复默认。
- **十二种组合。** 另跑[设置偏好探针](../../../../src/Momoka.Shell/ShellNavigationProbe.SettingsAnimation.cs)的 `motion-preferences` 分区。探针预置两组匿名旧值，在完整档通过 UIA Toggle 切换新独立开关的开、关，每组通过 UIA 选择三档。新开关开、关各覆盖以下顺序，GPU 旧值开时走「精简 → 关闭 → 完整」，GPU 旧值关时走「精简 → 关闭 → 完整」。关闭后先切分类再返回。核对 `gpuSource=anonymous-fixture`、`levelSource=UIA.SelectionItem`、`accelerationRequested`，十二组中仅完整档为 `gpuVisible=true`，精简和关闭为 `gpuVisible=false`。预置旧值不计作用户操作。
- **保存与启动。** 每次选择后严格读回匿名存档，档位应更新，GPU 旧值应保持不变，新独立开关值与控件一致。用同一构建的新进程重放十二组匿名快照，走普通设置读取路径模拟启动。核对 `gpuSource=anonymous-snapshot`、进程号变化、英文控件、`accelerationRequested` 和截图。重开设置窗口不能证明重启恢复。匿名快照不覆盖完整的用户启动。勿复制真实配置。
- **迁移与撤销。** 见[匿名设置测试](../../../../tests/Momoka.Tests/SettingsTests.AnimationPreferences.cs)和[设置页测试](../../../../tests/Momoka.Tests/SettingsPageStateTests.cs)。缺新档时按旧开关读取，开启对应完整，关掉对应关闭。两者共存时有效新档优先。新独立开关缺省或旧版升级后按关闭读取，旧 GPU 值不能开启它。另验损坏文件恢复、保存失败与重试、严格导入和自检拒绝非法值且零写入。切档、导出和恢复备份后，GPU 兼容字段应分别保留缺省、显式关、显式开，新独立偏好应保留，备份不带身份。用户主动全局恢复默认应重置三项，仅「恢复当前外观」应保留三项。
- **恢复默认。** 仅在首进程的[匿名独立窗](../../../../src/Momoka.Shell/ShellNavigationProbe.SettingsOpening.cs)核对 `motion-preferences-reset.json`。通过 UIA 开启新独立开关，再选择精简并保留预置的 GPU 旧值开。把基础字号从 14 改为 18，点「恢复当前外观」应回到 14，三项动画偏好不变。搜索框由程序填词，按钮由 UIA 调用。在「关于」点「恢复默认设置」，先取消再确认。取消应返回 `None`，保存、动效和全局通知均为零，主备文件字节及写入时间不变。确认应返回 `Primary`，三种通知各一次，三个偏好字段均缺省，旧动画开关为真，两组匿名身份保留。核对成功提示和重建后的完整档及关闭的新独立开关。`motion-preferences-reset-before-screen.png` 和 `motion-preferences-reset-after-screen.png` 只拍界面页，弹窗以关闭结果为证。
- **系统限制。** Windows 禁用动画时立即静止，保留三项存档值。系统恢复后按原档位重新计算，不补播旧入场。真实系统切换须有授权并记录原值和还原结果，模拟通知单列。
- **证据边界。** 分开记录主屏实拍、渲染图、UIA 名称与状态、实际键鼠和读屏。性能轮另跑，固定档位、画面和时序，只改变新独立加速偏好，另保留旧 GPU 输入的负对照，记录实际启动、完成与回退原因。相同档位应画面等效，关闭档均应静止。存档值、Composition 调用或 GPU 占用不能证明加速。采用仍须同画面 CPU 收益、实际呈现与可关联动作的硬件队列证据，不能把此设置探针当作性能验收。回退不得改写偏好。模拟故障与真实设备分别记录。
- 初始自动检查会改变匿名窗口大小和主题；自动动作尚未结束时输入会互相干扰。三分钟种子等待超时后记为受阻，不继续操作已被销毁的页面。
- 不修改安全、隐私或账号设置。若找不到「播放后端」或搜索空态，记录实际查询、候选和缺失前提，不将代码中的设置行存在当运行成功。
