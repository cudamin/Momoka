# 在详情页选择花絮与特典

用户可以单独选择幕后制作或删减片段，从头观看，保留正片续播位置。

## Sub-features

- `extras-select` 从宽版与紧凑版入口选择一个独立片段。
- `extras-retry` 读取失败后重试，关闭或离页后拒绝旧选择。
- `extras-empty` 无花絮时隐藏按钮，单集仍保留连播。

## How to get to it (user POV)

打开电影或单集详情，在操作区选择“花絮与特典”。电影用宽版和紧凑版两种入口。单集样本从没有花絮开始，检查随后恢复的入口。

## Driving it with verify.py

Preconditions:

- 两种匿名电影来源都提供幕后制作、删减片段、重复项和不可用项，播放由记录器接收。
- **选择片段。** 运行 `py -X utf8 .claude/skills/verify-momoka/scripts/verify.py extras`。`InspectDetailExtras` 调用 `ColumnExtrasButton` 和 `CompactExtrasButton`。对照 `detail-extras-menu-*` 截图，只有两个有效选项。首项应把独立片段从零交给播放边界，正片续播点不变。
- **失败与取消。** 同一命令制造读取失败，调用 `ExtraRetry` 恢复菜单。对照 `detail-extras-failed-*` 截图和 `detail-extras-receipt.json`，两家均应有 `RetryRecovered`、`StaleRejected`、`LateRejected` 为真，各两次模拟选片，关闭、离页不追加请求。
- **空态与恢复。** 核对 `detail-extras-empty-*` 截图和“详情花絮特典验证”结果，单集的连播保留，花絮入口在内容返回后重新出现。电影回执 `EmptyHidden` 和 `Restored` 均为真。

## Gotchas

- 选片只验到播放交接。回执的 `RealPlayback`、`RealNetwork` 为夹具声明，不能当作系统级监测。缺宽窄菜单、片段或重试项均报失败。单集样本仅验显隐与连播，未在单集内选片。
