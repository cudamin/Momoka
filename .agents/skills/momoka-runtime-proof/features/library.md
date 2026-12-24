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

## Gotchas

- **截图里会有一张弹开的排序菜单**。这是设计好的状态，不是卡住了；要拍收起的卡片墙，用 `home` 场景再从侧边栏走，或另写场景。
- 打开的是第一座库，不一定是你要验的那座。要验指定库得另外加导航，别拿第一座库的截图当另一座的证据。
- 卡片宽窄随窗口算（列数与格宽），窗口没最大化时拍到的列数不是宽窗的排版。
- 字母条在 Emby 与 Jellyfin 上语义不同（跳转 vs 筛选），截图只能证明「这条栏在」，点下去的后果要用 `--probe-shell --probe-section library` 的用例证明。
- 真实库读取会登录并读服务器；只读，不写。
