# 音乐封面墙加载更多

音乐库有多页时，用户可以接着浏览到末项。下一页暂时读不到时，首批条目保留并可重试。

## Sub-features

- `music-append` 在专辑、艺术家、歌单三种封面墙追加余页。
- `music-retry` 首次追加失败后原地重试，恢复末项焦点。

## How to get to it (user POV)

进入音乐库，分别选择专辑、艺术家或歌单。在各自的封面墙选择“加载更多”。出现读取错误时再次使用同一个按钮。

## Driving it with verify.py

Preconditions:

- 每类准备 81、160 项两套匿名数据。首批 80 项，底部悬浮音乐栏可见。
- **追加。** 运行 `py -X utf8 .claude/skills/verify-momoka/scripts/verify.py music`。`InspectMusicPaging` 在 600、760、1280 三档调用 `MusicWallLoadMore`。检查按钮不被音乐栏覆盖，加载到末页后隐藏。核对 `music-paging-receipt.json` 的 18 组记录，行数等于总数，末项编号为总数减一。
- **重试。** 同一命令让 760 宽的 160 项歌单第二页首次失败。首屏仍可读，错误提示与按钮保留。再次调用后 `retry=true`，`offsetRequests` 为 `[0, 80, 80]`。对照 `music-paging-Playlists-160-760-screen.png`，焦点框落在“匿名音乐 160”。另两张实屏分别检查第 160 张专辑和第 81 位艺术家。

## Gotchas

- 分类由夹具预置，截图的“歌曲”可能仍高亮。这里验各类的加载按钮和末项，分类点击和高亮同步另验。占位封面来自匿名样本。没有余页、未出现预期重试或缺任何组合都算失败。
