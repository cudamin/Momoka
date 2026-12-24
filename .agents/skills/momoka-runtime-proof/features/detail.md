# 详情与集页

## Sub-features

电影/剧/季/集四种详情页、头部背景与封面、播放键与「更多」菜单（从头开始、标记已看等）、文件选项（媒体源、音轨、字幕）、季菜单与全部剧季、集列表、演职人员、相似推荐。

## How to get to it (user POV)

媒体库里点一张海报进详情页；剧页点一集进集页。播放键直接起播，文件选项在播放前就能改。

## Driving it with prove.ps1

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/prove.ps1 -Scenario detail
powershell -NoProfile -ExecutionPolicy Bypass -File tools/prove.ps1 -Scenario episode
```

`--show-detail` 点的是**第一张海报**，`--show-episode` 再往里点一张卡。这两个开关只导航、不起播。

## Gotchas

- **拍到的片不是你要验的那部**。第一张海报取决于库的排序，「详情页排版对了」不等于「这部片的元数据对了」。验具体片子要另找入口（探针用匿名假片）。
- `episode` 场景依赖第一张海报是剧；第一张是电影时会停在电影页，看 `manifest.json` 的 `windowTitle` 与截图自己判断。
- 这一页最容易报「闪一下」「错位」：那类问题靠动画探针与元素树渲染帧，实屏单帧看不出来。
- 起播、跳过按钮、字幕渲染不在本场景；见 [播放](playback.md) 与 [momoka-verification](../../momoka-verification/SKILL.md)。
