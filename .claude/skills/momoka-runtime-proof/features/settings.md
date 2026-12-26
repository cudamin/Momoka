# 设置

## Sub-features

界面外观与高级选项、快捷键搜索与分类、播放行为、通知接管、网络与代理、开机自启、工具入口。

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
- 本场景只读。按[设置操作流程](../../momoka-verification/features/settings-search.md)在匿名窗口验证常驻分组的搜索定位、配色、字体和改绑。持久化另查隔离保存与重读结果。
- 主题截图只代表画面中实际生效的状态。按[验证矩阵](../../momoka-verification/references/winui-validation.md#materials)区分深色、浅色、跟随系统和高对比度证据。
