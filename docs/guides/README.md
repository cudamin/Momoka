# Momoka 开发专题

按问题查阅相关专题。常设规则见 [CLAUDE.md](../../CLAUDE.md)，项目结构见[架构总览](../架构总览.md)，构建和测试命令见[开发与验证](../开发与验证.md)。日常维护、打包和发布仍用 [momoka-release](../../.claude/skills/momoka-release/SKILL.md)。

## 服务接入

| 要查的问题 | 参考资料 |
| --- | --- |
| 登录、请求地址、接口字段和入库通知 | [Emby](emby/README.md)、[Jellyfin](jellyfin/README.md)、[飞牛影视](fnnas/README.md)、[Plex](plex/README.md) |
| 各服务能用哪些功能，哪些经过实服验证 | [后端能力矩阵](../后端能力矩阵.md) |
| 搜索、订阅、下载确认和整理 | [MoviePilot](moviepilot/README.md) |
| 上游新版本改了什么，当前适配到哪一版 | [版本对照与适配](upstream-sync/README.md) · [查询工具](../../tools/upstream-sync/check_upstream.py) |

## 播放和界面

| 要查的问题 | 参考资料 |
| --- | --- |
| 起播、续播、切集、进度上报和播放器退出 | [播放流程](playback/README.md) |
| 字幕选轨、双语样式或弹幕匹配出错 | [字幕](subtitles/README.md)、[弹幕](danmaku/README.md) |
| 声道、设备、音量、HDR 和画质选项如何生效 | [音频输出](audio-output/README.md)、[视频输出](video-output/README.md)、[着色器](shaders/README.md) |
| 设置页、导航、窗口、绑定和主题 | [WinUI](winui/README.md)、[前端一致性](../前端一致性.md) |

## 验证和审查

实际播放或写入服务器前，先核对[授权范围](../rules/验证与交付.md#播放相关改动的验证三档)。

| 想确认什么 | 怎么查 |
| --- | --- |
| 点击、输入或关闭弹窗后，界面和数据是否正确 | 按[操作手册](verification/README.md)启动匿名检查台，从[功能地图](verification/features/README.md)选场景。用 [control.ps1](../../tools/verification/control.ps1) 管理窗口和证据。 |
| 从合集中移除影片、音乐分页失败后重试 | 按[离线操作指南](offline-verification/README.md)运行 [verify.py](../../tools/offline-verification/verify.py)，核对截图和操作回执。 |
| 发布件能否启动、窗口出现耗时和内存占用 | 按[实跑取证](runtime-proof/README.md)运行 [prove.ps1](../../tools/prove.ps1)。普通启动可能访问已配置的媒体库。 |
| 修改音频选项后，随包内核实际读到什么 | 先看[音频输出离线验证](../开发与验证.md#音频输出离线验证)，再用[无声采集器](../../tools/audio-output/probe-audio-native.py)。 |
| 如何分区审查、保存进度和汇总问题 | [全项目代码审查](code-review/README.md) |
