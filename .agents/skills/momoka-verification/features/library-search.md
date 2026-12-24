# 媒体库搜索

用户在搜索页输入关键词并提交，看到当前来源下的媒体结果；再次输入时结果应跟随当前查询。匿名种子提供正式搜索页和内存媒体目录，用于验证输入与提交路径。

## Sub-features

- `library-search-submit` 输入关键词并通过回车提交。
- `library-search-again` 更换关键词再次提交，输入框与当前结果保持一致。
- `library-search-source` 切换搜索来源，保留所选来源并显示对应状态。
- `library-search-empty` 无匹配时显示明确空态，不保留上次结果。

## How to get to it (user POV)

- 普通使用从主窗口顶部搜索按钮或标题搜索框进入搜索页；这些入口位于 [ShellPage](../../../../src/Momoka.Shell/Views/ShellPage.xaml)，需分别验证导航。
- 匿名局部种子：检查台选择「媒体库」，AutomationId: `InspectLibrary`。它准备查询词「离线示例」的正式搜索页，入口见[检查台](../../../../src/Momoka.Shell/ShellNavigationProbe.Inspect.cs)。
- 页内输入框 AccessibleName: `搜索媒体库`；来源标签包括 AccessibleName: `媒体库搜索`。控件定义在 [LibraryPage](../../../../src/Momoka.Shell/Views/LibraryPage.xaml)。

## Driving it with Computer Use

Preconditions:

- 主技能 Launch 和 Doctor 成功，当前树中可定位「媒体库」检查台按钮。
- 选择「媒体库」后，先确认「搜索媒体库」输入框和媒体库来源标签已可见；没有控件时记录无法开始。

- **准备。** 使用当轮索引点击 `InspectLibrary` 并刷新。确认媒体库来源处于选中状态，记录输入框原词和结果。
- **输入。** 从刚返回的树点击「搜索媒体库」输入框，刷新并核对焦点；下一步用 `sky.press_key({window: targetWindow, key: "Control_L+a"})` 全选，再次观察焦点后用 `sky.type_text({window: targetWindow, text: "verification-query"})` 输入。每一步动作后均刷新。
- **提交。** 确认输入框显示 `verification-query` 后，执行 `sky.press_key({window: targetWindow, key: "Return"})` 并刷新，等待加载状态结束；截图和树应同时显示当前词与本次结果 `item0`、`item1`。
- **再次提交。** 同样从目标输入框真实输入 `verification-query-two` 并按回车；要求输入框更新、加载结束，结果仍可正常操作，记录新的状态。
- **其他来源。** 切换实际可见来源标签，观察选中来源和提示；服务未准备时记录未满足前提，不发真实请求。来源切换不能用内部 `SelectedIndex` 赋值代替。
- **空态。** 需要能够对某个查询返回零结果的匿名夹具；当前局部种子对 `/Items` 固定返回 `item0`、`item1`，因此该子功能记为未验证。不要把「随便输入一个不存在的词」写成已证明空态。

## Gotchas

- 种子响应固定返回两项，提交验证只能证明真实输入、提交和渲染；不能证明服务端按词匹配、零结果或请求取消。固定数据边界见[探针夹具](../../../../src/Momoka.Shell/ShellNavigationProbe.cs)。
- `InspectLibrary` 直接准备局部页面，不能证明 Shell 顶部两种入口、返回历史或跨服务器搜索。
- AutoSuggestBox 可能展示建议；提交前观察当前焦点和建议选中项，防止回车选择了建议而未提交预定词。
- 本流程不点击海报本体或卡片中央，不起播、不收藏、不标记观看状态。详情导航另用明确控件入口验证。
