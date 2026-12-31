# 媒体库搜索

用户在搜索页输入关键词并提交，看到当前来源下的媒体结果；再次输入时结果应跟随当前查询。匿名种子提供正式搜索页和内存媒体目录，用于验证输入与提交路径。

## Sub-features

- `title-search-history` 在标题栏展开、筛选和删除最近搜索，选择历史词或提交后核对结果。
- `library-search-submit` 输入关键词并通过回车提交。
- `library-search-again` 更换关键词再次提交，输入框与当前结果保持一致。
- `library-search-source` 切换搜索来源，保留所选来源并显示对应状态。
- `library-search-empty` 无匹配时显示明确空态，不保留上次结果。

- `library-preview-keyboard` 检查海报预览的首个 Tab 和 Shift+Tab，以及收起后的焦点归还。
- `library-keyboard-journey` 匿名登录、切换来源、搜索、打开详情与设置，再返回原结果。
- `library-detail-keyboard` 滚动分页后进详情，检查首次 Tab 和 Shift+Tab 以及返回后的原卡焦点。
- `library-filter-input` 交替使用鼠标和键盘，核对焦点、遮罩、退场反向和缓存页返回。

## How to get to it (user POV)

- 侧栏布局下，窗口宽度达到 700 DIP 时，搜索框固定在标题栏居中，宽度上限 600 DIP。低于 700 DIP 时从放大镜进入页内输入框。两种入口见 [ShellPage](../../../../src/Momoka.Shell/Views/ShellPage.xaml)，需分别验证。
- 匿名局部种子：检查台选择「媒体库」，AutomationId: `InspectLibrary`。它准备查询词「离线示例」的正式搜索页，入口见[检查台](../../../../src/Momoka.Shell/ShellNavigationProbe.Inspect.cs)。
- 选择「预览首个 Tab 与 Shift+Tab」，AutomationId: `InspectPreviewKeyboard`。每次只按[屏内提示](../../../../src/Momoka.Shell/ShellNavigationProbe.PreviewAccessibility.cs)操作，提示的 AutomationId: `PreviewKeyboardInstruction`。
- 完整键盘流程选择「手动完成键盘验收（屏内提示）」，AutomationId: `InspectKeyboardJourneyManual`。两种续跑入口的 AutomationId: `InspectKeyboardJourneyManualFromSearch` 和 AutomationId: `InspectKeyboardJourneyManualFromResult` 只准备后半程。
- 页内输入框 AccessibleName: `搜索媒体库`，左侧来源下拉 AccessibleName: `搜索来源`。见 [LibraryPage](../../../../src/Momoka.Shell/Views/LibraryPage.xaml) 和[搜索框布局](../../../../src/Momoka.Shell/Views/TitleSearchBar.cs)。

- 选择「片库详情首个 Tab 与 Shift+Tab」，AutomationId: `InspectLibraryDetailKeyboard`。核对[详情首键提示](../../../../src/Momoka.Shell/ShellNavigationProbe.LibraryReturn.cs)的 AutomationId: `LibraryDetailKeyboardInstruction`。
- 「筛选键鼠往返」入口的 AutomationId: `InspectFilterInput` 单独准备三张电影卡片。工具栏入口为 AutomationId: `FilterButton`，AccessibleName: `筛选`。面板标题旁的关闭按钮为 AutomationId: `FilterCloseButton`，AccessibleName: `关闭筛选`。同名的整页遮罩 `FilterScrim` 是另一个按钮。见[筛选面板](../../../../src/Momoka.Shell/Views/FilterPanel.xaml)与[交替输入记录](../../../../src/Momoka.Shell/ShellNavigationProbe.FilterReturn.cs)。

## Driving it with Computer Use

Preconditions:

- 主技能 Launch 和 Doctor 成功，当前树中可定位「媒体库」检查台按钮。
- 选择「媒体库」后，先确认「搜索媒体库」输入框和左侧来源下拉已可见；没有控件时记录无法开始。

- **准备。** 使用当轮索引点击 `InspectLibrary` 并刷新。确认媒体库来源处于选中状态，记录输入框原词和结果。
- **输入。** 从刚返回的树点击「搜索媒体库」输入框，刷新并核对焦点；下一步用 `sky.press_key({window: targetWindow, key: "Control_L+a"})` 全选，再次观察焦点后用 `sky.type_text({window: targetWindow, text: "verification-query"})` 输入。每一步动作后均刷新。
- **提交。** 确认输入框显示 `verification-query` 后，执行 `sky.press_key({window: targetWindow, key: "Return"})` 并刷新，等待加载状态结束；截图和树应同时显示当前词与本次结果 `item0`、`item1`。
- **再次提交。** 同样从目标输入框真实输入 `verification-query-two` 并按回车；要求输入框更新、加载结束，结果仍可正常操作，记录新的状态。
- **其他来源。** 在已启用 MoviePilot 的匿名页中展开左侧来源下拉，检查亚克力背景及五项文字。用鼠标或方向键选择来源，关闭后核对选择和输入焦点。未连接时保留选中项并显示恢复提示，关闭 MoviePilot 时隐藏下拉并回到媒体库。不得用内部 `SelectedIndex` 赋值代替实际输入。
- **选站。** 另选「资源搜索」，AutomationId: `InspectResources`，连接匿名服务。输入新词并点击查询，改选站点后取消，核对没有搜索或保存改动。再次提交并确认后搜索，检查站点范围和结果。另按[站点记忆](../../../../docs/开发与验证.md#搜索页紧凑布局与站点记忆)核对「直接按默认站点搜索」沿用已保存的默认搜索站点，恢复结果时不重复弹窗。
- **空态。** 需要能够对某个查询返回零结果的匿名夹具；当前局部种子对 `/Items` 固定返回 `item0`、`item1`，因此该子功能记为未验证。不要把「随便输入一个不存在的词」写成已证明空态。

### 标题栏最近搜索

用 `search` 分区的[匿名主窗口](../../../../src/Momoka.Shell/ShellNavigationProbe.Sidebar.cs)核对标题栏。实际键鼠操作需单独使用可交互的匿名主窗口，不能用已打开搜索页的 `InspectLibrary` 代替。

1. 在主页或片库找到 AutomationId: `TitleSearchBox`。分别点击输入区和用 Tab 移入，确认下方展开亚克力「最近搜索」面板，仍在当前页。没有记录时检查空态。程序化焦点恢复时面板不展开。
2. 有两条不同记录时，输入其中一条的部分文字，核对面板只显示匹配的词。清空输入后删除一条，重新展开，确认只少了该条且仍在当前页。启用 MoviePilot 时，切换来源也应留在原页。
3. 分别选择历史词、输入后按回车、点击查询按钮，确认每次只进入搜索页一次，关键词与来源正确。再次提交时复用当前页。另验 Ctrl+K 直接进入搜索页并聚焦输入框。

### 海报预览首键

独占主屏，从新的匿名检查台选择 `InspectPreviewKeyboard`。每步先核对当前前台窗口和 `PreviewKeyboardInstruction`，按键后立即刷新观察。程序将焦点放在宿主并打开预览，每个方向均从刚打开的弹层起步。

1. 看到第 1 步提示后按一次 Tab，焦点应到详情按钮。等程序收起预览并重新打开，看到第 2 步提示后按一次 Shift+Tab，焦点应到播放按钮。不要按 Enter 或空格。
2. 检查 `preview-keyboard.txt` 的同一 `run` 和 `process`。两个方向各有 `keys=1 moves=1`、`validKey=True`、`validMove=True`、`current=True` 和 `returned=True`。两次收起后宿主均取回键盘焦点，`actions=0 hostClicks=0 plays=0`，末项为 `complete steps=2 plays=0`。
3. 对照 `preview-keyboard-next` 和 `preview-keyboard-previous` 各自的 `-start-screen.png` 与 `-focus-screen.png`。结合 `bounds`、`scale` 和实屏检查目标及焦点框。失去前台、当步弹层关闭重开、方向错误、重复按键或超时都保留失败。自动分区的程序移焦与直接聚焦均不能证明真实 Tab，读屏另验。

### 键盘登录到设置

独占主屏，从新检查台选择 `InspectKeyboardJourneyManual`。按[匿名提示](../../../../src/Momoka.Shell/ShellNavigationProbe.KeyboardJourneyFixture.cs)逐步操作。只在本次夹具内输入屏内提供的匿名值，输入口令时暂停截图，不记录口令。每步先核对当前窗口、焦点及提示，每个动作后刷新观察。手动每步最多 300 秒，用例上限 900 秒。超时或取消保留现场，不能算通过。

1. 第 1 至 3 步，依次输入地址、用户名和口令，每步按 Enter。输入用户名先按 Ctrl+A。第 4、5 步，按 Enter 打开账号菜单，确认焦点到第二来源后再按 Enter。菜单应关闭，主页就绪。
2. 第 6 步，主窗缩到 660 DIP，在可见的放大镜 `SearchButton` 上按 Enter。700 DIP 起改用标题搜索框，该入口另验。第 7 步，在搜索框输入 `keyboard-query` 后按 Enter，核对第二来源的一条结果。
3. 第 8、9 步，主窗变为 760 DIP。确认焦点在结果的导航容器，按 Enter 进入详情。确认焦点在侧栏页脚 `SidebarSettings`，再按 Enter 打开独立设置窗。标题栏 `SettingsButton` 已收起。主窗保留详情，独立窗有 32 DIP 空标题栏。若进入[主窗内设置](settings-search.md#主窗内设置)，这一步未通过。
4. 第 10 步，在独立窗的设置搜索框按 Tab，确认离开，再按 Shift+Tab 返回。第 11 步，确认当前窗口后按 Alt+F4，仅隐藏设置窗。第 12 步，确认焦点回到主窗后按 Alt+左箭头，核对原词、第二来源和原结果。

保存[阶段与回执](../../../../src/Momoka.Shell/ShellNavigationProbe.KeyboardJourney.cs)中的 `keyboard-journey-stage.json` 和 `keyboard-journey-receipt.json`，核对 `run`、`process` 及各阶段 `hwnd`。完整流程应有 12 个步骤的 `-passed`，末项为 `complete`，两种播种标记均为假，`settingsTabSequence=2`，`plays=0`、`AuthenticationPosts=1`、`RejectedWrites=0`。返回后应只有第二来源的原影片，空表和同来源的其他影片都不通过。

每个 `-passed` 应有 `stageKeyValid=true`、`keyWindow` 与 `hwnd` 相同，`keyTarget` 对应本步目标。第 1 至 9 步分别收到一次 Enter。第 10 步 `stageKeys=2`，其余各步 `stageKeys=1`。第 11、12 步分别检查当前窗口收到的 Alt+F4 与 Alt+左箭头，`lastKey` 依次为 `F4`、`Left`。单独隐藏窗口或通过其他入口返回不能通过。若系统组合键未送达，保留 `-invalid` 或 `-timeout` 和实际输入记录。

查看提示插入前的 `keyboard-journey-settings-open.json` 与 `keyboard-journey-settings-open-screen.png`，核对 `manualPromptInserted=false`、两个窗口句柄、尺寸和入口。再看 `keyboard-journey-settings-760-screen.png` 与 `keyboard-journey-return-760-screen.png`。文件名中的 760 指主窗宽度，独立窗实际宽度看 `settingsWidth`。

### 片库详情首键

独占主屏，从新的匿名检查台选择 `InspectLibraryDetailKeyboard`。程序从主页库卡进入片库，滚动加载后打开非行首卡，进入详情后不再程序移焦。每次等 `LibraryDetailKeyboardInstruction` 更新，再按一次提示键，立即刷新观察。每步约一分钟，不按 Enter 或空格，不点击补焦。

1. 前三步按 Tab，后三步按 Shift+Tab。每组依次检查 1280 DIP 同宽返回、详情缩至 760 DIP 后返回、先切列表再切回海报并暂缓原卡图片的 760 DIP 返回。每次都从刚打开的详情正文 `Body` 起步。前进预期为已看按钮 `ColumnWatchedButton`，后退预期为标题栏账号 `AccountButton`。
2. 对照 `library-return-key-` 和 `library-route-key-` 两组 `next` 与 `previous` 文件。核对六份 `-focus.json` 的 `run`、`process`、`step` 和 `identity`。每份 `Keys=1`、`Moves=1`、`ValidKey=true`、`ValidMove=true`、`Current=true`、`physicalTab=true`。检查 `press` 的原始来源、`move` 的方向和目标、`settled` 与 `after` 的 `Keyboard` 焦点。对照 `-detail-screen.png` 与 `-tab-screen.png` 的实际焦点框和可见范围。
3. 核对程序点击返回后的原卡身份、键盘焦点及视口。同宽偏差不超过 3 DIP，跨列后原卡仍可见，暂缓的海报到达后焦点不变，`Plays=0` 且没有失败项。程序打开和返回不证明手动导航。自动 `library-return` 的 `physicalTab=false` 与 `Pointer` 状态均不能证明真实 Tab。

### 筛选键鼠往返

独占主屏，在本次匿名检查台选择「筛选键鼠往返」。每步先读新树和提示，核对当前窗口及焦点，再做一个动作。每步约有一分钟，按 Ctrl+Shift+Q 取消时保留已记录步骤，不计为通过。

1. 用鼠标点击「筛选」，按 Esc，按 Enter，再用鼠标点击面板标题旁的「关闭筛选」，按 Enter，最后按 Esc。
2. 打开时焦点在面板关闭按钮，遮罩挡住原入口。第一次 Esc 后焦点归还原入口，遮罩不再拦截。此时按 Enter，应从退场中重新打开。用鼠标关闭后原入口可再次接收 Enter。
3. 最后一次 Esc 触发检查台自动离页和返回。排序按钮由程序设为新焦点，旧回调不得把它移回筛选。手动返回操作需另验。
4. 保留每步 UI 树、主屏截图、`filter-input.txt` 和用例回执。鼠标两次各应有 `press=1 release=1`，按键四次各有 `keys=1`，六次均为 `valid=True`，并有 `complete writes=0 plays=0`。核对打开、退场、反向、关闭、返回五个阶段的焦点和命中结果。

## Gotchas

- 单独运行主屏 `preview-layout`，核对 `preview-accessibility.txt` 中 A 图挂起时 `demands=2`，换卡后 `oldCancelled=True`，B 图显示后再释放 A 图。要求 `decodedAfterB=true`、`mutations=0`、`demands=0`、`current=True` 和 `actions=0 plays=0`。对照 `preview-late-a-held-screen.png`、`preview-late-b-ready-screen.png`、`preview-late-b-after-screen.png` 检查标题、图片和焦点。这里使用程序聚焦，只验证跨卡图片迟到。旧 UIA 调用若为 `crossRound=unobserved`，跨卡异步调用仍未验证。

- `InspectKeyboardJourneyManualFromSearch` 播种前六步，从第 7 步开始。`InspectKeyboardJourneyManualFromResult` 播种前七步，从第 8 步开始。两者都不能证明第 6 步或完整流程。核对 `seededIdentity` 与 `seededSearch`，提示里提到的历史步骤需独立回执。
- `InspectKeyboardJourney` 也需实际键盘输入。各阶段起始焦点由程序定位，`narratorTested=false`，读屏与全程自主寻焦另验。`InspectKeyboardJourneyFailure` 是名称异常反例，单列预期失败。

- 工具若只触发 Invoke，没有实际的鼠标按下和松开，则鼠标链路仍未验证。无法区分同名按钮时停止该步，不猜坐标。自动 `filter-return` 的控件调用和命中记录单列。
- 动画允许时，检查台把退场暂停在第 70 毫秒，待下一次输入或离页再继续，此过程不计作自然计时。动画禁用只验证静态落点。
- 自动 `filter-return` 分别核对筛选与设置的 `open`、`exit`、`reverse`、`closed` 和 `return` 五个阶段。无附加后缀的 PNG 是页面渲染图。主屏用 `-screen.png` 保存窗口实拍，副屏只用 `-render.png` 保存根视图渲染图。检查台的主屏实拍由操作人另存。
- 种子响应固定返回两项，提交验证只能证明真实输入、提交和渲染；不能证明服务端按词匹配、零结果或请求取消。固定数据边界见[探针夹具](../../../../src/Momoka.Shell/ShellNavigationProbe.cs)。
- `InspectLibrary` 直接准备局部页面，不能证明 Shell 顶部两种入口、返回历史或跨服务器搜索。
- AutoSuggestBox 可能展示建议；提交前观察当前焦点和建议选中项，防止回车选择了建议而未提交预定词。
- 本流程不点击海报本体或卡片中央，不起播、不收藏、不标记观看状态。详情导航另用明确控件入口验证。
