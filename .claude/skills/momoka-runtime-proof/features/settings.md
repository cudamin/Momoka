# 设置

## Sub-features

界面外观、主题预设与高级选项、快捷键搜索与分类、播放行为、通知接管、网络与代理、开机自启、工具入口。

## How to get to it (user POV)

侧边栏的「设置」打开第二个窗口，左边卡片切分类，右边是这一类的行。

## Driving it with prove.ps1

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/prove.ps1 -Scenario settings
```

证据窗是**第二个窗口**：脚本取这个进程里除主窗之外面积最大的那扇。要指定卡片用程序自己的写法 `--show-settings 关于`，把它塞进 `-Exe` 那套参数不在脚本里，直接改场景表或先跑 `-Plan` 看参数。

按[搜索框同屏核对](../../../../docs/开发与验证.md#搜索框同屏核对)让左侧「搜索设置项」与右侧「搜索快捷键」同屏。先移焦到分类，再分别看两边内框的普通、悬停、聚焦和清除。左侧定位设置，右侧即时筛选。保留对应主屏截图和通过项，键鼠与输入法另验。

## 匿名主题预设

按[主题预设流程](../../momoka-verification/features/settings-search.md#主题预设)从匿名设置窗依目录顺序选择 28 套中文预设，分别核对深浅配色、圆形 Aa 色样、颜色微调后的「自定义」、字体与透明效果保留、共用和独立档的保存与恢复。新增赤陶位于默认之后，靛蓝、珊瑚红紧接复古暖棕，北境紧接夜枭。自动流程运行 `settings` 分区，保留 `settings-appearance-evidence.txt` 与 `settings-appearance-preset-*-screen.png`，至少检查奶油猫、常绿森林、晴空蓝及矩阵、玫瑰松、东京之夜的深浅图和列表顶部、中部、底部展开图。逐张确认列表确实滚到对应位置，收起后色样仍可见，不能只以截图文件名判断覆盖。实屏须显示本轮选择的实际设置页，原生控件状态与匿名存档分别核对；系统跟随、高对比度和实际键鼠按各自范围取证。

展开列表和收起的已选项均须展示名称右侧的四段配色预览条，顺序为窗口背景、卡片底色、正文、强调色。分别保存宽窗与窄窗、长名称和较大文字状态，核对条带使用右侧剩余空间并随其缩小，名称与原生下拉箭头不被挤出。深浅切换及「自定义」颜色微调后，四段随当前生效配色更新；相邻普通下拉不显示条带，也不预留条带空间。装饰条不增加读屏节点或点击目标，截图与控件状态分别记证据。

## 匿名动画操作与对照

按[设置操作流程](../../momoka-verification/features/settings-search.md)在「界面 → 界面偏好」展开「UI 动画」下拉框，逐档核对搜索定位和键盘焦点。完整档显示默认关闭的「UI 动画 GPU 硬件加速」，再接封面文字对齐。精简和关闭档隐藏加速行及说明并保留值，封面文字对齐紧接动画下拉。旧 GPU 选项仍不可达。

另跑 `motion-preferences`。探针在匿名夹具中分别预置 GPU 旧值开、关，通过 UIA Toggle 切换新独立开关的两态，每组都通过 UIA 选择精简、关闭、完整，核对十二种组合的存档和截图。核对回执中的 `gpuSource`、`levelSource`、`gpuVisible` 和 `accelerationRequested`，区分匿名兼容输入、真实开关和实际下拉操作。用同一构建另起进程，按[开发与验证](../../../../docs/开发与验证.md)核对十二组匿名快照和英文界面。

`motion-rows` 要留展开、收起、快速反向时邻卡和焦点的主屏连续帧。`performance-rows` 另开计时轮，核对实际进入的轨道与回退原因。单张截图、保存值和执行路径都不能各自证明加速。

单独按[主窗内设置](../../momoka-verification/features/settings-search.md#主窗内设置)从检查台运行 `InspectSettingsInlineHost`。两档主窗实拍覆盖 `ShellPage.Open` 之后的布局，建窗失败触发另验。独立窗侧栏操作见[键盘登录到设置](../../momoka-verification/features/library-search.md#键盘登录到设置)。

按[设置下拉选择实屏](../../../../docs/开发与验证.md#设置下拉选择实屏)单跑 `selection-surfaces`，再独立核对 `InspectSelectionSurfaces`。检查 `selection-foreground.json` 和五组六态的主屏截图。蓝灰自定义背景先看「轮播图用什么媒体」展开前后，再看相邻「轮播图版式」和恢复后的选中项。保留旧版与候选的取色位置和原图。

独立运行 `selection-hosts`，检查 `selection-hosts.json` 和逐组前台回执。按[设置双宿主实屏](../../../../docs/开发与验证.md#设置双宿主实屏)复核页内回退与独立设置窗各五组状态，连同展开期间换色与复原，共 44 张主屏图。`InspectSelectionHosts` 另跑，保留遮挡或前台失败。

按[设置下拉键鼠选择](../../../../docs/开发与验证.md#设置下拉键鼠选择)独立点击 `InspectSelectionInput`。逐步核对 `selection-input.json` 和 8 对实屏，分清指针悬停、取消、焦点往返、键盘展开及持久提交。

按[设置下拉纯键盘](../../../../docs/开发与验证.md#设置下拉纯键盘)单独点击 `InspectSelectionKeyboard`。核对 `selection-keyboard.json` 中的八次真实按键和每步主屏图。起点是程序聚焦的版式框，从版式框进入媒体框才开始验按键。

## Gotchas

- **设置窗口的原生标题是空的**，所以 `tools/shot.ps1 -WindowTitle 设置` 找不到它。本工具不按标题找，按「同进程、非主窗、面积最大」找。
- 打开时默认落在「界面」；拍的是哪一页看截图，别按场景名想当然。
- 本场景只读。按[设置操作流程](../../momoka-verification/features/settings-search.md)在匿名窗口验证常驻分组的搜索定位、配色、字体和改绑。持久化另查隔离保存与重读结果。
- 主题截图只代表画面中实际生效的状态。按[验证矩阵](../../momoka-verification/references/winui-validation.md#materials)区分深色、浅色、跟随系统和高对比度证据。
