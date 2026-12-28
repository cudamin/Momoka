# 媒体库

## Sub-features

库名与分区标签（推荐、电影、电视节目、收藏、预告、文件夹）、分类栏、数量与排序/筛选/视图设置工具栏、卡片墙与列宽自适应、右侧字母条、文件夹下钻页、加载失败重试。

## How to get to it (user POV)

侧边栏点任意一座媒体库；分区用顶部那一行切；排序/筛选/设置在工具栏右侧；字母条点一格跳转（Emby）或筛掉别的条目（Jellyfin）。

## Driving it with prove.ps1

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/prove.ps1 -Scenario library
```

`--show-library` 会把程序停在「某座媒体库 + 排序菜单弹开」的状态——浮层等不出来，所以程序自己摆好。

## 匿名操作与对照

在本树带探针验证件按[媒体库操作流程](../../momoka-verification/features/library-search.md)分别运行 `library-return` 和 `filter-return`。打开详情再返回，记录原条目标识、相对视口位置及键盘焦点。切换宽度或视图后确认原条目仍可定位。面板另查快速反向、关闭后命中和焦点归还。

独占匿名检查台按[片库详情首键](../../momoka-verification/features/library-search.md#片库详情首键)检查六次 Tab 或 Shift+Tab。自动分区的焦点读数单列。

用 `poster-contrast` 对照同一内容的黑图、白图和缺图。`design-tokens` 分别保存原值、改一个参数及恢复值的三套主屏截图和控件属性。`motion-posters` 核对可见时的帧更新、静止和回收。全程使用匿名夹具，普通展示场景不能替代这些步骤。

另开匿名检查台按[键盘登录到设置](../../momoka-verification/features/library-search.md#键盘登录到设置)运行 `InspectKeyboardJourneyManual`。完整路径含窄窗搜索、详情、侧栏设置与返回，续跑只记实际操作的步骤。

另开匿名检查台按[海报预览首键](../../momoka-verification/features/library-search.md#海报预览首键)检查真实 Tab 和 Shift+Tab。主屏 `preview-layout` 的跨卡图片迟到单列。

## 海报「更多」的输入框

用[设置与更多表单对照](../../../../docs/开发与验证.md#设置与更多表单对照)单独运行 `more-forms`。核对主屏回执和完整匿名日志。先拍设置页轮播图张数的内层输入框，再从片库单集海报的「更多」打开「编辑元数据」。将相同主题下的普通、聚焦、清除和移焦恢复分开比较。程序设焦、UIA 操作和关闭处理器分别记录。真实键盘、指针命中与读屏另验。仅用匿名夹具，取消后确认零写入。

## Gotchas

- **截图里会有一张弹开的排序菜单**。这是设计好的状态，不是卡住了；要拍收起的卡片墙，用 `home` 场景再从侧边栏走，或另写场景。
- 打开的是第一座库，不一定是你要验的那座。要验指定库得另外加导航，别拿第一座库的截图当另一座的证据。
- 卡片宽窄随窗口算（列数与格宽），窗口没最大化时拍到的列数不是宽窗的排版。
- 字母条在 Emby 与 Jellyfin 上语义不同（跳转 vs 筛选），截图只能证明「这条栏在」，点下去的后果要用 `--probe-shell --probe-section library` 的用例证明。
- 真实库读取会登录并读服务器；只读，不写。
