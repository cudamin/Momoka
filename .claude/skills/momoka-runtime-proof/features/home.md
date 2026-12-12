# 主页

## Sub-features

侧边栏与标题栏、顶部轮播（Hero）、货架（继续观看、最新影片/剧集、按推荐理由分组的货架）、封面卡片与其「更多」菜单、封面预览浮层、账号入口、搜索框。

## How to get to it (user POV)

启动程序就是主页：等它读完已保存的账号与媒体库，轮播与货架自己长出来。货架左右两端的圆钮翻页；卡片右键或「⋯」出菜单；指针停住一秒出封面预览。

## Driving it with prove.ps1

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/prove.ps1 -Scenario home
```

不带展示开关，就是一次普通启动：只读、不写服务器。要拍浮层排版：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/prove.ps1 -Scenario menu
```

## Gotchas

- **本机没有已保存账号时，打开的是登录页**，`screen.png` 就是登录页——这不是主页的证据，清单里会显示，但读的人容易看漏。换机器先确认设置里已有服务器。
- 主页三趟请求（库、继续观看、推荐）要几秒才齐。等待不够会拍到骨架或半排，别把半排当成「少了货架」的 bug。
- 这一张只证明「画出来了」。某个货架的查询参数对不对，用 `--probe-shell --probe-section library` 的断言，别靠看图。
- 轮播是动效，截图只是某一帧；要证明动效本身得用探针，不看截图。
