# 设置

## Sub-features

分类卡片（界面、播放、通知、关于等）、主题与外观、材质（Mica/亚克力）档位、播放行为、通知接管、网络与代理、开机自启、工具入口。

## How to get to it (user POV)

侧边栏的「设置」打开第二个窗口，左边卡片切分类，右边是这一类的行。

## Driving it with prove.ps1

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/prove.ps1 -Scenario settings
```

证据窗是**第二个窗口**：脚本取这个进程里除主窗之外面积最大的那扇。要指定卡片用程序自己的写法 `--show-settings 关于`，把它塞进 `-Exe` 那套参数不在脚本里，直接改场景表或先跑 `-Plan` 看参数。

## Gotchas

- **设置窗口的原生标题是空的**，所以 `tools/shot.ps1 -WindowTitle 设置` 找不到它。本工具不按标题找，按「同进程、非主窗、面积最大」找。
- 打开时默认落在「界面」；拍的是哪一页看截图，别按场景名想当然。
- 这次只读：不拨开关、不写设置。要证明某颗开关真的落盘，按[momoka-verification](../../momoka-verification/SKILL.md) 用隔离探针，或让用户自己拨。
- 主题截图只代表当前主题。颜色类改动要覆盖在用主题与浅色状态，用探针的多主题用例，不是多跑几次本场景。
