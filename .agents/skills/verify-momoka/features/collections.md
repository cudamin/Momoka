# 从合集中移除影片

把一部影片移出合集后，用户还能从媒体库找到原片，收藏和观看进度保留。

## Sub-features

- `collection-menu` 在宽窄窗口检查可用、权限收回和恢复时的菜单。
- `collection-remove` 移除第一部并刷新成员，保留原媒体和观看状态。

## How to get to it (user POV)

在媒体库打开一个有两部影片的合集，从影片卡片的“更多”菜单选择“从合集中移除”。

## Driving it with verify.py

Preconditions:

- 检查台为 Emby 和 Jellyfin 各生成“匿名合集”，包含“第一部”和“第二部”。
- **打开菜单。** 在树根运行 `py -X utf8 .claude/skills/verify-momoka/scripts/verify.py collections`。`InspectLibraryCollections` 通过 `MoreButton` 打开第二部的菜单。对照两种来源的 `1100-menu`、`760-menu` 和 `denied` 实屏。收回权限时两项合集操作都消失，恢复后重开可见。
- **移除与复核。** 同一命令继续打开第一部菜单并调用“从合集中移除”。两张 `removed-screen.png` 应只剩第二部，`LibraryItemCount` 显示“共 1 项”。`collections-receipt.json` 每家只有一条针对 `collection-first` 的关系写入，刷新后只剩 `collection-second`，`MediaCount=2`、`Plays=0`。核对“合集移除与权限”通过，含对第一部收藏和续播点的独立回读。

## Gotchas

- 第二部的菜单截图只证明入口可用。实际移除对象看回执。卡片上的“删除”会影响媒体，不能拿它代替移除关系。
- 若第二次开菜单超时，保留 `shell-probe.json` 和 `collections-window-ownership.txt`，确认桌面无人共用后另起一轮。两种来源缺一即失败。这里只验证匿名单卡操作，批量移除另验。
