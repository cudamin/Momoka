# 播放拖边与统计输入恢复回归

[播放底栏菜单](../../GLOSSARY.md#播放底栏菜单)直接编译生产菜单处理器和时间轴。用可控弹层模拟交错关闭、重开和取消，核对底栏、标题栏、音量条与快捷键的状态。点击旧章节、重复点击和切换原生文件时，按播放端点收到的跳转次数及目标位置判定。真实菜单按钮由播放分区的匿名版本菜单探针覆盖。

此项目每次编译以唯一首尾原样提取当前 `PlayerViewModel.Interaction` 的交互/冻结/统计方法，以及 `PlayerPage.ClientRect` 的真实暂停出口与完整拖边冻结/释放和 `PlayerPage.Input` 的提示优先、快捷键/统计队列方法。只有控件值、窗口、播放端点替身，不运行WinUI；21项验证首次UI发布、实际场次/原生文件变化、停止、原暂停、恢复偏好、慢暂停命令顺序、暂停拒绝、统计启闭及迟到读取，并保留旧ResizeFreeze规则/接线检查。新增四项覆盖确认/关闭提示与普通键共用、提示优先于焦点控件和统计输入、长按收起后拦截到松键及漏松键后的新按下恢复。ServiceBoundary执行真实Core新文件范围命令，假handle在执行点拒旧文件，普通命令调用数必须为0；焦点控件由替身模拟，真实 WinUI 物理按键仍需实窗验收。

快捷键回归直接调用生产预览按下、松开与焦点判定代码，核对连续空格的后端暂停／恢复、自动重复、键盘按钮和音量／倍速滑条的默认行为、重绑、按钮与进度条切换焦点后的左右键，以及菜单和弹幕输入让路。假端点记录实际命令与快进快退的按下／松开入口，计时长按及真实 WinUI 焦点由实窗另验。

按项目Release/x64、单节点、禁共享编译与nodeReuse构建后运行本项目DLL。不是完整主套件或实际拖动/键盘/GPU验收。Lua另用`py -B -X utf8 tools/test-stats-input-recovery.py --output <本树全新目录>`，核准随包libmpv，真实stats.lua与LuaJIT/JSON工具，假30个pass、属性、时钟和OSD；不加载媒体、用户配置、窗口或网络。7项验证尾部滚动、关闭恢复、直接页及文件边界。

原红：resize-red5项3失败，stats-red2 7项5失败；最终input-receipt11/11和stats-receipt7/7。初Lua options缺假script-opts、Service夹具缺active及接口成员等过程失败保留，不计产品红。Shell实际最终Release/x64编译0警告0错误，尚未真实WinUI运行或主树交付。

自审新增慢暂停命令500ms实际端点等待，旧190ms状态轮询会先恢复、晚暂停（pause-order-red3 17项1红）。冻结与恢复现在等待file-scoped命令确认，拒绝不取得恢复责任；不能将等待状态轮询当命令顺序。最终18/18、Shell pause-complete-shell-build.log 0警告0错误。老源码接线检查因出口变更原16项1红，改为真实file-scoped出口且保留规则，全部通过。

集成置顶按下：`PlayerPage.OnPointerPressed` 与 `PressOnSkipButton` 提炼到可直引分部 `PlayerPage.Press.cs`，本工程直接链接该生产文件并以真实 `ChromeReveal` 驱动，不再在构建时从 `PlayerPage.Input.cs` 裁取源码。夹具共用 `Momoka.Shell.Views.PlayerPage` 生产分部替身，`PinPointerPressTests` 4 项覆盖置顶/取消置顶不唤出进度条、普通标题按下的完整反馈，以及跳过按钮和画面点击继续收起。
