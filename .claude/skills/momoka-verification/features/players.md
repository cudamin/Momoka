# 播放页文件信息与实时网速

## Sub-features

- `player-network-speed` 右上窗口按钮下方显示当前视频下载速度，靠右对齐，并随标题栏淡出。
- `player-file-info` 电影文件信息显示在标题右边同一行，剧集仍放在下方副行；可独立隐藏，片名主标题保持可见。
- `player-display-preferences` 两个开关可分别关闭和重开，重新打开菜单、重启和恢复偏好后保持对应状态。

## How to get to it (user POV)

进入视频播放页，右键打开画面菜单，再展开「导航」。通过「显示实时网速」和「显示文件信息」分别控制两项辅助信息。两项默认开启，关闭文件信息不会隐藏片名；关闭网速不会隐藏文件信息。两条管线使用[同一菜单目录](../../../../src/Momoka.Core/Mpv/PlayerMenuCatalog.cs)和[本机播放偏好](../../../../src/Momoka.Core/Configuration/AppSettings.cs)。

## Driving it with Computer Use

Preconditions:

使用匿名受控播放句柄和已准备好的播放页，不登录、不读取或写入真实服务器。现有 `playback` 分区的[播放辅助信息流程](../../../../src/Momoka.Shell/ShellNavigationProbe.PlayerDisplay.cs)准备状态并驱动真实菜单控件；按主技能核对本次进程、前台窗口和当前控件树。真实鼠标或键盘步骤必须单独记录，不能把 UIA 操作记成物理输入。

1. 显示播放页标题栏，记录左上片名、文件信息和右上网速。电影文件信息应在标题右边同一行，剧集仍在下方；网速始终位于窗口按钮下方，读数不能随数值位数变化左右跳动。用长电影名缩窄窗口，集成页的标题与文件信息分别显示省略号，独占 uosc 按各自分配宽度裁切；两者均不撞窗口按钮，换到剧集后副行恢复。
2. 打开右键菜单「导航」，找到 AutomationId: `PlayerNetworkSpeedToggle`，关闭「显示实时网速」。菜单勾应取消，右上读数消失，片名和文件信息仍可见。重新打开菜单并开启它，核对读数恢复。
3. 找到 AutomationId: `PlayerFileInfoToggle`，关闭「显示文件信息」。电影的标题右侧文件信息或剧集副行消失，主标题和网速保留。再次打开菜单，确认勾选状态正确，再开启它。
4. 交叉设置为「只显示网速」「只显示文件信息」「两项都关」「两项都开」。逐次保存菜单状态和播放页截图，检查两项互不影响。缩窄窗口并切换全屏，确认文字不相撞，网速仍对齐右侧。
5. 在匿名设置中保存选择，重开播放器并核对状态；导出与恢复同一匿名偏好后再检查，恢复默认应重新开启两项。不得对真实用户设置执行该流程。

## Gotchas

- `playback` 分区的「播放辅助信息开关与实时网速」使用假句柄提供已知下载速度，经过正式 PlayerViewModel、右键 MenuFlyout 和界面绑定。保存 `player-display-enabled-screen.png`、`player-display-file-hidden-screen.png`、`player-display-both-hidden-screen.png` 与 `player-display.txt`；这些证据只覆盖报告里的匿名状态和控件操作，不证明真实网络测速。
- `player-display-movie-narrow-screen.png` 覆盖 620×540 窄窗中的长电影标题与同排文件信息，`player-display-fullscreen-screen.png` 覆盖电影全屏布局，`player-display-buffering-screen.png` 覆盖标题栏隐藏后缓冲状态单独显示网速；截图结合 `player-display.txt` 的布局、显隐及无命中断言判定。
- [独占本地探针](../../../../src/Momoka.Shell/StandalonePlaybackProbe.cs)在青色样片暂停后复用原 2600ms 等待预算，经正式 `momoka-subline` 与 `momoka-player-display` 消息采样隐藏负对照、电影同排、剧集副行和关闭文件信息。保存 `standalone-player-display-movie-screen.png`、`standalone-player-display-episode-screen.png`、`standalone-player-display-file-hidden-screen.png` 与独立 `standalone-player-display.txt`；每次采样核对主屏和本轮窗口，断言剧集副行至少增加 24 个亮像素、关闭或电影状态的副行与隐藏基准相差至多 6 个亮像素。电影同排的可读性、裁切与按钮避让仍须审阅本轮实屏，不以亮像素数代替文字语义或精确几何验收。收尾清空文件信息并恢复默认显示状态；本地素材不覆盖网速读数、网速开关可见差异、真实菜单或物理输入。
- 设置层的缺字段默认值、四种开关组合、保存重读、备份恢复、恢复默认与非法值拒绝由 [SettingsTests](../../../../tests/Momoka.Tests/SettingsTests.cs) 覆盖。只保存成功提示不能替代匿名设置文件重读。
- 独占 uosc 是独立渲染管线，需要另验对应菜单、标题区、鼠标显隐、换片与全屏。其长标题和文件信息使用 ASS clip 裁切，没有主动添加省略号；Lua 几何断言只证明分配区域不相撞。XAML 截图不能证明独占或外部 mpv 的行为；真实网络、真实服务器、外部 mpv、读屏和物理键鼠均按本轮实际证据单列。
