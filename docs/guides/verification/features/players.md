# 播放页文件信息与实时网速

## Sub-features

- `player-network-speed` 右上窗口按钮下方显示当前视频下载速度，靠右对齐，并随标题栏淡出。
- `player-file-info` 电影与剧集文件信息都放在下方副行；电影组名在片名后独立一块；可独立隐藏，片名主标题保持可见。
- `player-display-preferences` 两个开关可分别关闭和重开，重新打开菜单、重启和恢复偏好后保持对应状态。
- `player-selection-menu-shortcuts` Ctrl+J 打开字幕选择，Ctrl+P 打开选集列表；沿用当前绑定和现有菜单。
- `player-display-shortcuts` 默认 Ctrl+N 切换实时网速、Ctrl+F 切换文件信息，可改绑或解绑，菜单提示与当前绑定同步。
- `player-autoplay-menu` 自动播放下一集仅在剧集单集的右键菜单显示，电影隐藏；切换条目后重开菜单即时更新并保留偏好。

## How to get to it (user POV)

进入视频播放页，右键打开画面菜单，再展开「导航」。通过「显示实时网速」和「显示文件信息」分别控制两项辅助信息。两项默认开启，关闭文件信息不会隐藏片名；关闭网速不会隐藏文件信息。两条管线使用[同一菜单目录](../../../../src/Momoka.Core/Mpv/PlayerMenuCatalog.cs)和[本机播放偏好](../../../../src/Momoka.Core/Configuration/AppSettings.cs)。

也可默认按 Ctrl+N 切换实时网速、Ctrl+F 切换文件信息，在「设置 → 快捷键 → 播放控制」中分别改绑或解绑。菜单和快捷键共用同一持久偏好，集成与内置独占窗口使用当前绑定，菜单右侧提示同步更新。旧用户自定义绑定优先，新增默认键冲突时显示「未设置」。独占菜单打开时 Ctrl+F 保留菜单搜索，关闭菜单后再执行播放动作。

播放电影时，右键菜单的「跳过片头片尾」与「播放信息…」之间不显示「自动播放下一集」。切到剧集后重新打开菜单，该项恢复并沿用原勾选。匿名 `playback` 流程检查电影、单集、电影、单集四次重开，保存 `player-autoplay-*-screen.png` 与 `player-display.txt`；独占菜单 JSON 另用主测试 `player-autoplay-menu-fixture <Shell DLL> <仓库根>` 检查电影队列与迟到点击。

## Driving it with Computer Use

Preconditions:

使用匿名受控播放句柄和已准备好的播放页，不登录、不读取或写入真实服务器。现有 `playback` 分区的[播放辅助信息流程](../../../../src/Momoka.Shell/ShellNavigationProbe.PlayerDisplay.cs)准备状态并驱动真实菜单控件。按操作手册从 `--probe-shell inspect` [检查台](../../../../src/Momoka.Shell/ShellNavigationProbe.Inspect.cs)选择「播放信息快捷键」（AutomationId: `InspectPlayerDisplayShortcuts`），可准备真实键盘验证页面；按操作手册核对本次进程、前台窗口和当前控件树。真实鼠标或键盘步骤必须单独记录，不能把 UIA 操作记成物理输入。

1. 显示播放页标题栏，记录左上片名、文件信息和右上网速。电影与剧集文件信息应在标题下方；电影组名应在片名后独立一块，底边与片名块对齐；网速始终位于窗口按钮下方，读数不能随数值位数变化左右跳动。用长电影名缩窄窗口，集成页的标题与组名分别显示省略号，独占 uosc 按各自分配宽度裁切；两者均不撞窗口按钮，换到剧集后组名块消失，完整文件信息仍在副行。
2. 打开右键菜单「导航」，找到 AutomationId: `PlayerNetworkSpeedToggle`，关闭「显示实时网速」。菜单勾应取消，右上读数消失，片名和文件信息仍可见。重新打开菜单并开启它，核对读数恢复。
3. 找到 AutomationId: `PlayerFileInfoToggle`，关闭「显示文件信息」。电影组名块与文件副行或剧集副行消失，主标题和网速保留。再次打开菜单，确认勾选状态正确，再开启它。
4. 交叉设置为「只显示网速」「只显示文件信息」「两项都关」「两项都开」。逐次保存菜单状态和播放页截图，检查两项互不影响。缩窄窗口并切换全屏，确认文字不相撞，网速仍对齐右侧。
5. 在匿名设置中保存选择，重开播放器并核对状态；导出与恢复同一匿名偏好后再检查，恢复默认应重新开启两项。不得对真实用户设置执行该流程。
6. 在「播放信息快捷键」匿名页面依次按 Ctrl+N → Ctrl+F → Ctrl+N → Ctrl+F，每次只按一组，重新观察本次 UI 树与实屏。页面逐步核对生产入口已处理按键、对应显隐变化、匿名设置严格保存重读，以及菜单勾选与当前快捷键提示。四步都成功后「返回检查台」（AutomationId: `InspectPlayerDisplayDone`）才可用。另用菜单重新开启一项后，按同一快捷键应关闭它；重开匿名播放页后检查选择仍被保存。
7. 进入匿名「设置 → 快捷键 → 播放控制」，分别改绑两动作，回到播放页核对新键生效、旧键失效及菜单提示更新；逐项解绑时菜单快捷键提示清空、原键不再触发该动作，菜单开关仍可用，恢复默认后两键恢复。为旧动作预置 Ctrl+N 或 Ctrl+F 时，应保留旧绑定，新增动作显示「未设置」。独占窗口另验菜单打开时 Ctrl+F 启动菜单搜索且不改变文件信息偏好，关闭菜单后恢复当前绑定。

### 字幕与选集菜单快捷键

在匿名播放器打开 F1 速查，按动作与当前键位搜索，再按 F1 关闭，核对焦点。依次按 Ctrl+A、C、Ctrl+B、Ctrl+M、Ctrl+Q、Ctrl+E，分别核对音轨、章节、版本、弹幕设置、待播队列与倍速。每次关闭后再按下一组。只打开菜单不应改变轨道、版本、速度或队列。有无可用数据、改绑与解除绑定分开检查。独占菜单搜索时输入不应穿透到播放器。

在匿名 `shortcuts` 分区的「新增快捷键命令、失败回执与队列隔离」流程检查，见[播放快捷键流程](../../../../src/Momoka.Shell/ShellNavigationProbe.Shortcuts.cs)。使用该分区准备的受控播放页和假句柄，不起播、不访问真实服务器；从检查台的[浏览导航快捷键](settings-search.md#浏览导航快捷键)入口只运行浏览部分。

播放画面取得键盘焦点后按 Ctrl+J，应展开原字幕列表；在列表打开时按 Ctrl+P，不得穿透打开选集。选择真实菜单行应经生产轨道选择入口写入匿名后端。关闭列表后按 Ctrl+P，应展开当前剧集列表；电影没有选集入口时不展开。匿名设置改绑为 F22/F23 后新键有效、原默认键失效；解绑字幕动作后 F22 不再展开，悬停提示和 UIA 快捷键跟随当前绑定。

核对 `player-selection-menu-shortcuts-evidence.txt` 与 `player-shortcut-subtitle-picker-screen.png`。流程仅在开始时通过检查台无操作文字取得前台并归还指针，集成侧按键送到本次前台窗口，菜单行用 UIA Invoke；独占侧从宿主消息边界验证发往 `uosc/subtitles` 和 `uosc/momoka-ui-episodes` 的命令与电影守卫。后者只证明宿主路由，不证明真实 libmpv/uosc 窗口、物理键盘或外部 mpv；真实独占菜单与跨文件生命周期另验。地图文本检查不产生上述运行证据。

## Gotchas

- `playback` 分区的「播放辅助信息开关与实时网速」使用假句柄提供已知下载速度，经过正式 PlayerViewModel、右键 MenuFlyout 和界面绑定。保存 `player-display-enabled-screen.png`、`player-display-file-hidden-screen.png`、`player-display-both-hidden-screen.png` 与 `player-display.txt`；这些证据只覆盖报告里的匿名状态和控件操作，不证明真实网络测速。
- `player-display-movie-narrow-screen.png` 覆盖 620×540 窄窗中的长电影标题、独立组名块与下方文件信息，`player-display-fullscreen-screen.png` 覆盖电影全屏布局，`player-display-buffering-screen.png` 覆盖标题栏隐藏后缓冲状态单独显示网速；截图结合 `player-display.txt` 的布局、显隐及无命中断言判定。
- `InspectPlayerDisplayShortcuts` 的真实键盘流程保存 `player-display-keyboard-1-screen.png` 至 `player-display-keyboard-4-screen.png`，逐步结果写入 `player-display.txt`；以本次实际按键、生产入口处理回执、显隐、菜单与设置重读断言判定。自动 `playback` 路径调用生产 `ExecuteShortcut` 并从 `IPlayerHostMessages` 边界递送独占动作通知，只证明对应路由、设置与集成界面结果；不能记为真实输入或真实独占窗口。
- [独占本地探针](../../../../src/Momoka.Shell/StandalonePlaybackProbe.cs)在青色样片暂停后复用原 2600ms 等待预算，经正式 `momoka-subline` 与 `momoka-player-display` 消息采样隐藏负对照、电影独立组名块与副行、剧集副行和关闭文件信息。保存 `standalone-player-display-movie-screen.png`、`standalone-player-display-episode-screen.png`、`standalone-player-display-file-hidden-screen.png` 与独立 `standalone-player-display.txt`；每次采样核对主屏和本轮窗口，断言电影与剧集副行比隐藏至少增加 24 个亮像素，关闭副行与隐藏基准相差至多 6 个亮像素；电影独立组名块在上行比隐藏及剧集至少增加 24 个亮像素，剧集与隐藏上行回到基准（相差至多 6 个亮像素）。电影组名块的可读性、裁切与按钮避让仍须审阅本轮实屏，不以亮像素数代替文字语义或精确几何验收。收尾清空文件信息并恢复默认显示状态；本地素材不覆盖网速读数、网速开关可见差异、真实菜单或物理输入。
- 设置层的缺字段默认值、四种开关组合、保存重读、备份恢复、恢复默认与非法值拒绝由 [SettingsTests](../../../../tests/Momoka.Tests/SettingsTests.cs) 覆盖。只保存成功提示不能替代匿名设置文件重读。
- 独占 uosc 是独立渲染管线，需要另验对应菜单、标题区、鼠标显隐、换片与全屏。其长标题和组名使用 ASS clip 裁切，没有主动添加省略号；Lua 几何断言只证明分配区域不相撞。XAML 截图不能证明独占或外部 mpv 的行为；真实网络、真实服务器、外部 mpv、读屏和物理键鼠均按本轮实际证据单列。
