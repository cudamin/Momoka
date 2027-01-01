# mpv-ui — 独占模式视频窗的 Lua UI（uosc 嵌入版）

独占模式（内置 libmpv 自建 D3D11 顶层窗口）起播时，`LibMpvBackend` 交给 mpv 的 `scripts` 选项指向
**这里的 `scripts/uosc` 目录**（交目录不交文件：mpv 用目录名给脚本命名，脚本名必须是 `uosc`，控制条上
每个按钮的动作都是 `script-binding uosc/…`），uosc 由此装进视频窗：进度条、控制条、音量条、轨道/章节/
版本菜单和暂停指示都画在 mpv 自己的 OSD 层 —— 只装一份，这条老路不再用于 uosc（`load-script` 会把同一份
uosc 按文件名装成第二份 `main`，2026-09-19 撤）。集成模式的画面在 XAML 视觉树里，控件归外壳，**uosc 一概不装**。

2026-09-22 起这一目录还装着第二个脚本 `scripts/stats.lua`（播放统计，见下节）：它两条管线都装，走的是运行期
`load-script`（按文件名 → 脚本名 `stats`，所以文件名不能改），所以「集成模式不装载任何 Lua」这句话从那天起
只对 uosc 成立。

2026-11-27：`elements/SkipButton.lua` 不再固定借用回车和 Delete。确认／关闭提示的自定义按键由宿主共享快捷键映射随提示显隐更新；与普通动作重叠时提示优先，收起后恢复普通动作。`lib/momoka_shortcuts.lua` 将提示键的同一次长按保留到松开，并按键名固定绑定标识，避免恢复后误触普通动作或把旧长按派给另一键；菜单仍接管键盘。元件继续负责绘制与鼠标点击。修改后的 uosc 整体继续按 LGPL-2.1 提供。

2026-11-29：修改 `lib/momoka_shortcuts.lua` 与 `elements/Menu.lua`，支持带数字的动作标识和键盘布局产生的字符，分别发送短跳转的按下和松开。绑定媒体键时启用窗口的媒体输入，菜单打开时屏蔽底层播放快捷键。修改后的 uosc 整体继续按 LGPL-2.1 提供。

2026-11-29：`elements/Menu.lua` 与 `main.lua` 的独占菜单改按集成模式（WinUI MenuFlyout）的风格与尺寸重画：正文 14 DIP（uosc `\fs 18.67`＝14÷0.75）、右列 12 DIP（`\fs 16`）、行高 32、勾选列 44、右缘 16、面板留白 1、圆角 8、悬停白 6%（圆角 4）、分隔线上下各让 4；所有菜单统一同一档字（画面菜单不再单独收字号），选集与版本列表不再画顶部标题行。菜单缩放改为只跟 DPI，不再随全屏/最大化 1.3 放大。修改后的 uosc 整体继续按 LGPL-2.1 提供。

2026-11-29 晚：按用户令「复刻 https://github.com/tomasklaen/uosc 弹窗的大小」「参考 uosc 加上标题」「去掉加载那一栏」再改独占菜单：几何回到 uosc 5.12 默认（行高 36、内容最小宽 260、面板留白 4、正文 17、右列 16），缩放改回 `state.scale`（含全屏/最大化 1.3）；字幕与音频菜单撤下「加载 / 打开文件」行；有标题的根菜单恢复一行「白 80% 底 + 黑格纹 + 黑体居中」标题（字幕/音频/剧集列表/版本），画面菜单仍无标题。选集/版本菜单保持与字幕/音频同款居中＋幕布，只有右键画面菜单贴光标。修改后的 uosc 整体继续按 LGPL-2.1 提供。

2026-11-29 晚（右键菜单）：按用户令「独占模式的右键菜单不行，要求做的跟集成模式一样 间距、字体大小啥的」，画面菜单单独回到集成 MenuFlyout 的紧凑档：正文 12.75 DIP（`EgSublineFontSize`，uosc `\fs 17`）、右列 12 DIP（`\fs 16`）、行高 32、内容最小宽 94＋面板留白 1＝96；缩放只跟 DPI，不乘全屏/最大化 1.3。字幕/音频/剧集/版本仍按上一条的 uosc 5.12 尺寸。修改后的 uosc 整体继续按 LGPL-2.1 提供。

2026-12-06：`main.lua` 将 `buffered_time_threshold` 固定为 `0`，移除进度条上随播放位置移动的缓冲秒数（如 `30s`）；首次加载配置和配置热更新都保持关闭。播放进度、左右时间与缓存范围纹理继续按原有逻辑绘制。修改后的 uosc 整体继续按 LGPL-2.1 提供。

2026-12-14 修改 `elements/DanmakuPanel.lua` 与 `elements/Menu.lua`。独占播放的弹幕设置首层可调字号、不透明度、滚动速度和显示区域，标题与字幕、音频、章节等独占菜单共用浅色格纹标题样式。长状态可展开阅读，自动匹配来源与手动匹配分开显示，手动搜索完成后可直接选择结果。修改后的 uosc 整体继续按 LGPL-2.1 提供。

2026-12-30 修改 `main.lua`、`elements/Controls.lua`。独占播放在字幕左侧按当前文件的可转码状态显示「选择码率」，换片或失去权限后收起，菜单由宿主提供。修改后的 uosc 整体继续按 LGPL-2.1 提供。

2026-12-16 修改 `main.lua`、`elements/Controls.lua` 与 `elements/Speed.lua`。倍速尺改用与下方时间轴一致的背景色与不透明度（不再单独使用 `opacity.speed`），拖动按起点总位移计算并保留起始小数、半格进档，拖动期间拦截滚轮避免穿透到音量条，右键取消并复位 1×；两侧的上一章节／下一章节按钮改用 `has_many_chapters`（两章起显示），直接设置 `chapter` 属性不跨片，窄窗先成对收起。修改后的 uosc 整体继续按 LGPL-2.1 提供。

2026-12-28 修改 `main.lua`、`elements/SkipButton.lua`、`elements/Volume.lua` 与 `elements/Timeline.lua`。独占播放的跳过片头、片尾按钮与音量条共用右沿。窗口较矮时先上移音量条，再缩短滑杆，必要时逐步将跳过按钮向左让开。进度条预览优先向左避开跳过按钮，空间不足就上移，指针和跳转时刻保持原位。修改后的 uosc 整体继续按 LGPL-2.1 提供。

窗口档按钮高 40，图标和文字按 14 DIP 设计，横向内边距 14，图文相隔 8，底边距控制行 12。全屏和最大化按 1.3 倍放大，连同 DPI 一起换算为显示像素。音量条在右侧时沿用它的右边距，提示的显隐和悬停不会移动音量热区。跳过提示出现时，预览与按钮至少相隔 8 个设计像素。超宽章名按字换行，极矮窗口在末行显示省略号。可选缩略图放不下时只保留章名和时间，空间恢复后再显示图片。

2026-12-30 修改 `main.lua` 与 `elements/TopBar.lua`。独占播放的窗口按钮下方靠右显示实时下载速度，随标题栏显隐，缓冲时可单独显示；仅网络流显示有效读数，换片时清除旧值。文件信息与网速由宿主分别控制显隐；电影与剧集文件信息都在第二行，电影组名单独放在片名后的玻璃块中，沿用文件信息行高度并与片名块底边对齐，长文本与网速互相避让。修改后的 uosc 整体继续按 LGPL-2.1 提供。

2026-12-30 移除独占播放的弹幕发送功能：删除弹幕输入元件，以及 `main.lua`、`elements/TopBar.lua`、`elements/Menu.lua`、`lib/cursor.lua` 与 `lib/momoka_shortcuts.lua` 中的输入消息、布局预留和焦点接管。弹幕读取、匹配、设置及画面显示继续保留。修改后的 uosc 整体继续按 LGPL-2.1 提供。

## 出处与版本

- 上游项目：https://github.com/tomasklaen/uosc ，基线版本 **5.12.0**（`main.lua` 里的 `uosc_version`）。
- **实际树是混合版本，不是纯 5.12.0**：逐文件比对，20 个文件与 5.12.0 一致；
  `elements/Button.lua`、`elements/PauseIndicator.lua`、`elements/WindowBorder.lua` 与
  `intl/it.json`、`pt.json`、`zh-HK.json` 与 5.13.0 一致；`lib/std.lua`、`lib/intl.lua`、
  `lib/char_conv.lua` 与两个 tag 都不同（接入/整合包补丁）。升级或复核时按这份清单逐文件比对，
  不能把整目录当成纯 5.12.0。
- 取自本机 dyphire/mpv-config 2026.08.12 整合包（`portable_config/scripts/uosc`）。
- 许可证：**LGPL 2.1**（`LICENSE.LGPL`，随发布附带）；图标字体 Material Icons Rounded 是
  **Apache 2.0**（`fonts/LICENSE-MaterialIcons.txt`，随发布附带）。
- 装箱范围：`scripts/uosc`（main + lib + elements + intl/zh-hans 等翻译）、两个字体文件。
  其余脚本（thumbfast、quality-menu、chapterskip 等）与 `bin/ziggy` 一律不装箱。

## 播放统计脚本 stats.lua（2026-09-22 加入）

- **它是什么**：mpv 内置脚本 `player/lua/stats.lua` 的**简体中文覆盖版**。统计项（6 个页面 / 107 个字段标签 /
  顺序 / 计算逻辑）与参考项目 <https://github.com/dyphire/mpv-config> 所用的那份上游脚本逐项一致，只有展示
  文案译成中文；两份文件的字符串骨架 diff 只有文件头注释 + 两张显示名映射（轨道类型、轨道标记）。
  逐项对照表见 `work/播放统计对照报告.md`。
- **为什么覆盖而不是自绘**：mpv 的内置统计脚本没有任何 i18n 机制，`script-opts/stats.conf` 只管样式与行为，
  一个字的文案都不承载 —— 想改词只有「放一份同名脚本顶掉它」一条路。原来的客户端自绘面板（`PlaybackStats.cs`）
  因此退场，留档在 `work/removed-2026-09-22/`。
- **怎么装**：Core 的 `MpvStats` 在起播时（`mpv_initialize` 之后）发一条运行期 `load-script <绝对路径>`，
  两条 libmpv 管线都发；外置 `mpv.exe` 后端走命令行 `--script=`（它 `--no-config`，读不到用户目录的 scripts/）。
  同时 `MpvBaseline` 里 `load-stats-overlay=no` 关掉内置英文版 —— 不关会有两份脚本抢 `stats/display-stats`
  这个名字。**文件名必须保持 `stats.lua`**：脚本名取自文件名，`script-binding stats/…` 靠它解析。
- **三态循环（2026-09-22 改）**：那颗「统计」按钮不再是二态开关，而是循环 —— 关闭 → **播放统计**（第 1 页）→
  **着色器统计**（第 2 页 `vo_stats`，即 mpv 的 `vo-passes`：帧计时 Frame Timings、新帧 Fresh、重绘 Redraw，全部汉化）
  → 关闭。逻辑集中在 `MOMOKA[cycle]` 那个命名函数 `cycle_stats`，用「当前显示的是第几页」而不是外壳的镜像位当
  状态源，所以键盘、uosc 菜单和集成模式按钮三条入口混用也不会走散。绑定名 `stats/cycle-stats`。着色器统计页
  用 `persistent_overlay` 常驻绘制、不被音量/跳转提示覆盖，随视频输出变化实时重绘；换源（`start-file`）时收面板并
  归位到第 1 页。
- **怎么叫出来**：独占模式归 mpv 的输入层，Core 另绑 `i`（一次性，`display-stats`）/`I`（三态循环，`cycle-stats`），
  uosc 控制条上有「统计」按钮、菜单「工具 → 统计」也走同一条 `cycle-stats`；集成模式的键盘归外壳，播放页那颗
  「统计」按钮发 `script-binding stats/cycle-stats`（`PlayerViewModel.CycleStatsCommand`）。老的 `display-stats-toggle`
  绑定保留未删，作向后兼容入口。
- **画在哪**：mpv 的 OSD 层。独占模式那是它自己的窗口；集成模式那是合成进 XAML 的那一帧，所以两边都看得见。
- **许可证**：与 mpv 项目一致（`LGPL-2.1-or-later` —— 该文件没有独立版权头，按 mpv 仓库 `Copyright`
  的规则归类）。它替换掉的那份内置脚本本来就在随发布一起走的 `libmpv-2.dll` 里，本文件只是把它换成
  中文版放在盘上 —— 出处已在脚本头部写明。发行时附带的是 exe 根那份 `LICENSE.LGPL-2.1.txt`。
  （2026-10-14 之前这里写的是 GPL-2.0-or-later，那是跟着当时随包的 GPL 构建内核保守定的；
  内核换成 LGPL 构建后按文件本身的许可写。）

## 与上游的差异（嵌入版裁剪）

**代码里的权威清单**：Momoka 对上游的每处改动都在文件头注明改动日期，落点用 `MOMOKA[槽名]` 标记；
独占弹幕设置由 `elements/DanmakuPanel.lua` 在视频内绘制，复用 `Menu.lua` 的章节列表、文字输入、滚动与键盘处理。宿主经 `momoka-danmaku-panel-state` 下发外观白名单和匿名结果快照；Lua 经 `momoka-danmaku-panel` 回传设置、搜索和结果索引，不读取服务器地址或凭据。`serial` 与上下文限制迟到消息，编辑草稿会取消旧搜索。升级时保留该模块及 `main.lua` 消息注册。

`main.lua` 顶部有逐条补丁清单。升级 uosc 时用一条命令枚举 Momoka 的改动：

```
grep -rn "MOMOKA\[" assets/mpv-ui/scripts/uosc
```

这条命令**只覆盖 Momoka 的改动**；5.13.0 文件、接入/整合包补丁与 `elements/Updater.lua` 的缺失
不在这份清单里，按上节「出处与版本」逐项核对。

下面是同一批改动的散文说明，全部以「Momoka 宿主独占播什么、播完去哪」为判据：

1. **main.lua**
   - 顶部加了宿主通道（`momoka_notify` / `momoka-ready` 握手）；
   - **模块搜索路径自举**：mpv 只在配置目录扫描装载时把脚本目录加进 `package.path`，
     宿主经 `load-script`/`scripts` 按绝对路径装载时不会加，且此时 `mp.get_script_directory()`
     返回 nil——所以从 `debug.getinfo(1).source` 取自身目录自举，并导出全局 `script_directory`
     供 intl/char_conv/ziggy 兜底（没有这个，uosc 在第一个 require 处就静默死亡）；
   - 默认值改写为嵌入场景专用（无窗口按钮、控制条只留 mpv 自身能应答的项）；
   - 默认菜单删掉删除文件、文件打开、流画质、在线字幕下载等入口；
   - 绑定删掉 open-file / items / first / last / paste 系 / delete-file 系 /
     show-in-directory / open-config-directory / stream-quality / shuffle；
   - `handle_file_end` 与 `file_end_timer` 整块删除（连播只归宿主的 Emby 导航管，
     `pause` 观察器里的 `file_end_timer:kill()` 残留引用一并清掉——nil 索引会让 mpv
     整个销毁脚本，UI 一片空白，实测 2026-09-19）；
   - `options.autoload` 在读入配置后强制为 false。
   - 新增绑定 `momoka-ui-prev/next`（换集）、`momoka-ui-episodes`（要选集菜单）、
     `momoka-ui-versions`（要版本菜单）、`momoka-ui-picture-menu`（要画面菜单）；新增**宿主 → uosc**
     的两条 `mp.register_script_message('momoka-version-count')`（见 `MOMOKA[version-count]`）与
     `mp.register_script_message('momoka-episode-count')`（见 `MOMOKA[episode-count]`，选集按钮
     播电影时不在屏上，2026-09-26 用户令）。
     控制条 2026-09-23 按用户令重排为三组（同日第二轮又改了一次）：**左下**上一集/下一集/统计/
     章节（有章节时）/画面菜单/**选集/版本**，**中下**上一章节/倍速/下一章节，**右下**字幕/音频/
     （空一个按钮宽 `gap:1`）/全屏。六处与旧版不同：
     那颗菜单按钮开的是**画面菜单**（与集成模式的「更多」按钮、独占模式右键同一份
     `PlayerMenuCatalog`；uosc 自带的 ≡ 菜单保留，只是控制条上不再有它的入口）；音频按钮不再带
     「多音轨才显示」的条件（只有一条音轨时也在，简写自带的 `#audio>1` 徽章仍只在一轨以上标数字）；
     「版本」是 Emby 的媒体源切换，上游那颗 mpv 剪辑版本按钮（`<has_many_edition>editions`）已撤，
     免得两颗同名；选集与版本两颗在左下那一组的**尾巴**（左→右：选集倒数第二、版本最后）；
     「版本」那颗**按需露面** —— `has_many_versions` 门（宿主的 `momoka-version-count` 写它），
     只有一版时整颗不在屏上；**字幕与音频**（2026-09-24 用户令「把独占模式下字幕和音频的按钮位置
     互换」，左→右现在是 字幕、音频，空位随之落在音频与全屏之间 —— 与集成模式 `PlayerPage.xaml`
     里「音频在前」的次序相反）与全屏之间空出**一个按钮宽**（那颗 `gap:1`；`gap` 是本项宽度的
     倍数，默认 0.3）。上游的「视频轨」按钮由选集菜单顶替，单曲循环按钮不设（连播归宿主）。
     **绑定名带 `-ui-`、宿主消息名不带，是硬规矩**：mpv 把一条
     `script-message` 也派给同名的脚本绑定，同名就等于「这条消息把自己再叫醒一次」——
     2026-09-19 的实测事故即此（详见下节）。
   - 「轻点空白画面切换暂停」不再用 `mp.add_key_binding('MBTN_LEFT', …)`（旧版即此，已撤）：
     那是一把和 uosc 的 force 绑定抢同一个键的第二条路，命中区状态一陈旧就会把「点菜单」变成
     「暂停」。现在它是 uosc 自己的兜底命中区（动作在 main.lua 的 `momoka_click_pause_zone`，
     每帧在 `lib/utils.lua` 的 `render()` 里、早于所有元素登记一次），于是每一下点击只有一个答主。
     **含双击闸（2026-09-19，修法对齐集成模式的 TapPicture/SecondTapOnPicture）**：单击押后到 mpv
     的双击窗口之外才证实；**第二拍的「按下」当场撤掉押后那一拍**（`cursor:on('primary_down')`）。
     押后窗口＝`input-doubleclick-time`，**值由宿主按 `PictureTap.ClickDelayMilliseconds`（300 毫秒）
     写进装配**（`MpvUi.Build`）—— 集成模式那份押后是同一个常量，两种模式与用户的参考 mpv 配置
     （`C:\mpv_config-2026.08.12` 的 `inputevent.lua` 也拿这个属性做 debounce）于是同一条延迟
     （用户令 2026-09-23）。为什么撤在按下不撤在松开——真窗口实测：双击的第二拍按下当场触发 mpv 内建
     `MBTN_LEFT_DBL`＝全屏，独占全屏切换里 uosc 的 `update_fullormaxed` 会 `cursor:leave()` 把光标挪到
     无穷远，第二拍的松开过不了 ≤6px 位置闸，撤销永远轮不到跑（四条光标事件全到、提交=1、撤销=0、pause
     照翻）。mpv 自己那层无嫌疑：内建 `MBTN_LEFT` 是 `ignore`。第二拍落在控件命中区上不算双击（「点完画面
     马上去点按钮」，押后的暂停照给；控件上 mpv 的 DBL 本就被 uosc 的 ignore 闸住）。**叫醒窗口的那一下
     不作数**（`MOMOKA[click-pause-wake]`，用户令 2026-09-23「先点一下让窗口置顶，然后再点一下触发
     播放」）：判据是 mpv 的 `focused`（w32 的 VO 在 WM_SETFOCUS/WM_KILLFOCUS 上更新），按下时刻距
     窗口变前台 ≤0.4 秒的那一下什么都不做。代价与集成模式同款：轻点暂停比手慢一个押后窗口（300 毫秒）。
     换源/收摊（`start-file`/`end-file`）时作废押后那一拍，不打在新一集身上。
   - 「空白画面滚轮＝音量」（2026-09-19，`momoka_wheel_volume_zone`）：mpv 内建的
     `WHEEL_UP add volume 2` 会带出**左上角**那行「Volume: N%」OSD（`osd-bar=no` 拦不住它的文字，
     uosc 关掉的只是自带 OSC），接管之后音量走 `no-osd add volume 2`（步进与内建同速），反馈改由
     flash 右侧音量条承担；指针落在时间轴/速度条/音量条上时滚轮仍归它们（跳转/倍速/volume_step）。
     音量条自己改音量（拖、滚）也一并 `no-osd`（`elements/Volume.lua` 的 `MOMOKA[vol-osd]`）。
   - `top_bar_controls='right'`：mpv 以 border=no 无边框起播（宿主固定），系统标题栏不存在，
     顶栏画标题与最小化/最大化/关闭（关闭=quit，宿主当停止处理）。**左上角另加一颗返回按钮**
     （`MOMOKA[topbar-back]`，`elements/TopBar.lua`）：点它同样 `quit`＝回到外壳详情页，与集成模式
     左上角的返回同位同义（用户令 2026-09-26）。**可见底与标题那块玻璃同形同色**
     （`MOMOKA[topbar-back-glass]`，用户令 2026-09-28 晚「返回按钮的背景要和标题的背景一致」）：
     两块都高 `size-2*margin`（窗口档 40 的一行里画 30）、同从 `self.ay+margin` 起；返回键那一块
     **四周各让 margin**（左缘＝窗口左缘＋margin，用户令 2026-09-28 更晚「左边的空隙要和上面的一样大」
     —— 于是整簇按 margin 内缩，左缝与上缝同数），它正下方那行文件信息的左缘也落在同一条线上；
     返回键那块的不透明度从写死的 0.55 提到与标题同一档 `config.opacity.title`（静止时不再发灰）。
     返回键与标题之间那条缝从 `margin` 收成 `title_spacing`（1），与返回键正下方那条缝一致
     （用户令 2026-09-28 晚「返回键跟标题的间隙右边要跟下面一致」）。各行玻璃回到 uosc 自家
     「上下各让 margin」那一条（同批用户令「把标题的大小改回跟 mpv_config 项目一样大小」）——
     2026-09-28 那版「整格 top_bar_size 见方贴角、标题条同高」随之撤回，**两模式的返回键大小自此不再相同**
     （集成模式那颗仍是 40×40）。**标题下方的「当前章节＋剩余时间」一行整段撤下**
     （`MOMOKA[topbar-no-chapter]`，用户令 2026-09-28；控制条上的章节菜单照旧）；第二行那句文件信息
     （文件大小 · 分辨率 · 视频编码 · 音频格式 · 组名）走**斜体**（`MOMOKA[topbar-subline-italic]`，用户令
     2026-09-28 晚「标题下方的视频元数据改为斜体」；osd-font 是 Microsoft YaHei、本身没有斜体字面，
     实测 libass 会合成倾斜，见 `work/probe-topbar-look.py` 的 A/B）＋**浅灰字色** `c8c8c8`
     （`MOMOKA[topbar-subline-dim]`，同批用户令「元数据的字体加点灰色」；`ass.txt` 把 `opts.color`
     原样接在 `\1c&H` 后面，所以那里写的是 ASS 的 BBGGRR 顺序 —— 中性灰两个顺序同串，不踩坑）
     ＋**前缀「└ 」树干**（`MOMOKA[topbar-subline-branch]`，用户令 2026-09-28 更晚「把这个添加到元数据
     的前面」；参考项目 uosc 原版给**章节那一行**加的就是这个前缀，这里照它画在副标题上，量字宽与画字
     都用带前缀的那一串，框宽跟着一起宽）。2026-12-30 起，电影组名在片名后独立一块，使用文件信息行高度并与片名块底边对齐，电影、
     剧集与未知类型的文件信息都在第二行并带树干；文件信息与实时网速均可独立关闭，隐藏不会改写原信息。窗口按钮下方靠右用浅灰字显示
     `↓ 12.3 MB/s` 一类的下载速度；随标题栏显隐，网络缓冲时可单独显示。
     **2026-11-29 用户令「真斜体」**：这一行单独换用 **Arial**（`MOMOKA[topbar-subline-font]`）—— 雅黑
     只有合成倾斜，Arial 有真斜体字面，也自带「└」与「·」（Segoe UI 缺 U+2514，会回落到另一支，别换）；
     量、按 Arial 画。只动这一行，`osd-font` 仍是 Microsoft YaHei（菜单、时间码、主标题不变）；集成模式
     同值见 `Styles.xaml` 的 `EgSublineFontFamily`，两头一起改。
     **2026-11-30 用户令「让└和旁边的字体看上去一样斜」**：前缀「└」单独切回**没有斜体字面**的
     Microsoft YaHei UI（`MOMOKA[topbar-subline-prefix-italic]`）。原因是 Arial 的斜体字面把框线 U+2514
     按**正体**设计（框线要能竖着拼接），换了真斜体之后正文斜了、前缀还是正的 —— 用户 2026-11-30 实拍
     指出「前面的⼕不是斜的」。雅黑没有斜体字面，libass 会给它做合成倾斜，倾斜就只落在前缀身上；画完
     前缀用 `{\fnArial}` 切回正文那支字。实测合成角 ≈0.32（集成那头 WinUI/DirectWrite 同一条路，
     也 ≈0.32，两模式观感一致，比 Arial 真斜体的 0.21 略陡，但 7px 高的字形上看不出差）。量宽仍按整串
     在 Arial 下算（雅黑的「└」比 Arial 窄 1~2px，玻璃留的 padding 够容），所以框宽没变（390px）。
   - **右上角另一颗：置顶**（`MOMOKA[topbar-pin]`，用户令 2026-09-28 晚「给独占模式右上角也加个置顶
     图标」）：排在窗口三颗的**左边**，与集成模式那一排同序（置顶、最小化、最大化、关闭）；点它
     `cycle ontop` ＝把这扇 mpv 窗口置顶 —— **不经过宿主**，宿主那头的 `TopMost` 管的是它自己的主窗口
     （集成模式走 `SetPinned`）。图标 `push_pin`（装箱的 MaterialIconsRound 里确有此字形）；**已置顶时
     那颗常亮**（借用悬停那一档的底与反色图标）。**这一套 2026-09-28 深夜第五批反向统一了** ——
     集成那头照这一颗办（用户令「把集成模式右上角的置顶图标换成跟独占模式一样的」）：它现在也是**一颗**
     实心 `push_pin`（形状与尺寸都取自这一支字体的同一颗字形，见 `PlayerPage.xaml` 的 `PinGlyph` 与
     `PlayerPage.Chrome.cs` 的 `WindowPinGlyph`）、已置顶时同样整颗常亮；从前那句「uosc 画不出集成那两颗
     躺着的空心钉／立着的实心钉」随这条令作废，两边不再有那两颗。**2026-12-18 起集成那颗改成同一外轮廓的
     中空版**（用户令「把播放页面的置顶按钮的图标改成中空的，顺便改下阴影」）；独占这一头仍是装箱字体里的
     实心 `push_pin`（字体没有空心字形），状态画在姿势上这一条两边照旧。状态由 main.lua 观察 mpv 的 `ontop` 属性
     送进顶栏（同一个 `create_state_setter`，谁改的都从这里回来）。
   - **独占菜单按 uosc 尺寸 + 本项目暗色皮**（`MOMOKA[menu-style]` / `MOMOKA[menu-title]`）：2026-11-29
     晚用户令「复刻 https://github.com/tomasklaen/uosc 弹窗的大小」并「参考 uosc 加上标题」「去掉加载
     那一栏」。几何回到 uosc 5.12 默认：正文 17（`menu_item_height 36 × 0.48`）、右列 16、行高 36、
     内容最小宽 260、面板留白 4、勾选列 44、右缘 16、圆角 8、悬停白 6%/圆角 4、分隔线上下各让 4；
     **缩放改回 uosc 的 `state.scale`**（含全屏/最大化 1.3），不再只跟 DPI。字幕/音频菜单的
     「加载 / 打开文件」行撤下（`load_command` 不再传），只列现有轨道。有标题的根菜单（字幕、音频、
     剧集列表、版本）恢复一行标题：白 80% 底 + `uosc_textures` 黑格纹 + 黑体居中字（与用户给的参考
     截图一致）；画面菜单不带标题，`'/'` 唤出的搜索框仍占同一行。底板 #13171C、正文白、右列 #C7C9CC、
     描边白 35%、分隔线白 8%，取集成弹层在本机的实拍落点；uosc 画在视频上、没有亚克力可采，底板用实心。
     子菜单与父项对齐、间隔 6；靠右时向左展开，后续层级延续方向，小窗内保证面板不越屏。
     `separator=true` 表示在该项**之后**画分组线，不能吞掉菜单项；绘制、滚动与命中共用行位置，
     分组空隙不能触发命令。选项在 `main.lua`、绘制在 `elements/Menu.lua`，投影使用 `lib/ass.lua`
     的可选 blur。
   - `osd-width`/`osd-height` number 观察兜底：d3d11 窗口管线下 osd-dimensions 的 native 观察
     会漏掉起播初段「画布=视频尺寸→画布=窗口尺寸」的变化，导致控件可见而点击热区全错位。
2. **lib/utils.lua**：目录/播放列表导航（`get_adjacent_files`、`decide_navigation_in_list`、
   `navigate_*`）与删文件（`delete_file`、`delete_file_navigate`）整块删除；`render()` 里
   `cursor:clear_zones()` 之后多登记一个「轻点空白画面切换暂停」的兜底命中区（动作在 main.lua）。
3. **lib/cursor.lua**：`MOMOKA[drag-cancel]` 用 complex 左键回调保留 mpv 在原生拖窗前发出的 canceled 松键，
   取消时只清理拖动，不触发画面暂停、菜单激活或点击转发；原有绑定分组继续允许原生拖窗和光标隐藏。
   `MOMOKA[cursor-hold]` —— 指针正压在**控件本体**的命中区上（进度条 / 时间轴、
   控制条与顶栏那一排按钮、音量条及其静音键、跳过按钮）时，把 mpv 的 `cursor-autohide` 钉成 `no`，
   离开时把装配时的原值还回去（用户令 2026-09-29「只有鼠标停在控件，进度条和上方的按钮还有音量条上的
   时候才不隐藏鼠标，触发渐变的时候不隐藏控件，但是要隐藏鼠标」）。三点要说清：
   - **控件那一半不用改**：uosc 的元件显隐只看 `proximity`，而 `proximity` 只在 `cursor:leave()` 时归零，
     `leave` 挂的是 hover=false / 全屏切换 / 菜单禁用器 —— **mpv 自己收光标不会把 hover 翻假**，所以
     「指针停在唤出带里，控件就被收走」在视频窗里本来就不成立（真窗口实测：压在顶栏带上四秒，
     `showing=false` 而 `top_bar` 的可见度一直是 1.00）。
   - **光标那一半是这里改的**：独占模式的宿主不碰 `cursor-autohide`（`PlayerViewModel.ShowMpvCursor`
     那道 `PictureInHostWindow` 门），于是收光标的是 mpv 自己的默认 1000ms —— 压在音量条上照收
     （同一份取证：右缘那一段 1.16 秒后 `showing` 翻假）。
   - **判据问的是命中区，不是 `proximity`**（2026-09-29 修正）：`cursor:find_zone('primary_down' |
     'primary_click' | 'wheel_up' | 'wheel_down')` 任一命中即算「压在本体上」。问命中区而不是拿元件矩形
     算，是因为**按钮级几何只有元件自己知道** —— 一排控制按钮、顶栏四颗窗口键与返回键、音量条的静音键、
     时间轴的章节圆点，各自注册的都是自己的小矩形，而元件本体（如 `controls` 那条整幅宽的控制条）比它们
     大得多，这一问因此比按元件矩形算更窄也更准。**用 `proximity > 0` 是错的**：那是唤出带，指针离元件
     120px 以内就算数，正把「带子里」也钉住了光标 —— 用户要的恰恰是带子里要藏（`update_proximity` 只有
     进入矩形内、`proximity_raw == 0` 才是 `proximity == 1`）。
   - `no` 是 mpv 认的取值 —— playloop 每拍重算可见性，`cursor_autohide_delay == -1` 那一支直接置真并推
     `VOCTRL_SET_CURSOR_VISIBILITY`，**已经藏着的光标也会当场放回来**；还原之后「静止一秒就藏」在画面
     中间照旧成立。取证：`work/probe-hold-visible.py`（真窗口 + 真 `libmpv`，四个景各停四秒，逐拍读
     `GetCursorInfo` 与 uosc 的 `cursor-autohide`），补丁前后两份读数在
     `work/probe-hold-visible-{before,hold}.txt`。
4. **lib/menus.lua**：`open_subtitle_downloader`（OpenSubtitles 下载，curl 子进程）整块删除，
   外部 API key 不随库发布。
5. **script-opts**：不装箱。播放以 `config=no` 起播，mpv 根本不会读 script-opts；
   全部嵌入值直接写在 main.lua 的 `defaults` 表里，注释即文档。

## 时间轴一致性

集成模式的 `TimelineChapterMap` / `TimelineCache` 与这里的 `Timeline.lua` 对齐：已播放填充、章节菱形命中、片段颜色、未缓存区间纹理、缓存秒数、A/B 循环端点与倍速剩余时间。片段着色不依赖自动跳过设置；广告配对也保留。`MOMOKA[timeline-parity]` 将标题模式统一为小写，补齐 Intro、片尾与 credits 的别名，两种模式同步生效。`MOMOKA[opening-max]` 给片头区间加十分钟上限：整片章节都叫「片头」的文件（牧神记 S01E113 即如此）原本会逐段套色、把时间轴涂满，超过十分钟的片头区间两种模式都不再涂色；片尾与广告不受这条限制，门槛数值两处必须一致（`TimelineChapterMap.OpeningMaxSeconds`）。

集成模式额外使用视频取样支撑的 WinUI 亚克力背景；独占模式仍使用 uosc 的半透明背景。未装箱的 thumbfast、YouTube 热图没有 Emby 数据源，不作为时间轴已有功能。

## 宿主通道（momoka-* script-message）

uosc → 宿主（`MPV_EVENT_CLIENT_MESSAGE`，契约与解析在 `src/Momoka.Core/Mpv/MpvUi.cs` 的
`VideoWindowContract`）：

| 消息 | 值 | 含义 |
| --- | --- | --- |
| `momoka-ready` | uosc 版本号 | 装载握手；`LibMpvHandle` 记 `VideoWindowUiReady` 并进日志 |
| `momoka-episode` | `-1` / `1` | 换集请求 → `PlayerViewModel.StepEpisodeAsync`（Emby 单集导航） |
| `momoka-episodes` | （保留） | 要选集菜单；宿主把本季单集经 `open-menu` 推回 uosc 画 |
| `momoka-episode-index` | 菜单快照 ID:1 起算序号 | 仅在创建菜单的播放身份仍有效时切换所选单集；不重新解释当前列表 |
| `momoka-versions` | （保留） | 要版本菜单；宿主把这一条目的媒体源经 `open-menu` 推回（只有一版时回一行「没有可切换的版本」） |
| `momoka-version-index` | 菜单快照 ID:1 起算序号 | 仅在创建菜单的播放身份仍有效时切换所选版本 |
| `momoka-picture-menu` | （保留） | 要画面菜单；右键、键盘菜单键与控制条那颗按钮走的是同一条绑定 |
| `momoka-menu-index` | 菜单快照 ID:1 起算序号 | 画面菜单点中的一行 → `RunMenuNodeAsync`；解析同一份菜单的命令，执行期间换片或停止会中止剩余命令（与集成模式右键点同一行是同一句执行） |
| `momoka-open-settings` | `subtitle` / `video` / `audio` | 画面菜单末尾那三行「去设置里改」点中的一行（2026-10-01）→ `PlayerViewModel.RequestSettings` → 外壳把设置窗口开在该行那张卡上（`PlayerSettingsLinks` 是这张表的唯一出处，集成模式右键读的也是它） |
| `momoka-skip-take` | （保留） | 点右下角「跳过片头/片尾」按钮 → `PlayerViewModel.TakeSkip`（与集成模式那颗 XAML 按钮、回车同一句 `AcceptSkip`） |
| `momoka-shortcut` | `ShortcutCatalog` 已知动作 ID | 独占键盘交给常驻视图模型执行；不依赖播放页 Attach |
| `momoka-seek` | 0–1 比例 | 预留扩展；当前 uosc 时间轴直接对 mpv seek，不经宿主 |

宿主还会推送 `momoka-shortcuts`（JSON：mpv 键名 → 动作 ID；空动作表示禁用原默认键）。`lib/momoka_shortcuts.lua` 安装键绑定，菜单打开期间卸下并拦住 mpv 原有键盘动作，关闭后恢复最新映射；快捷键设置修改和恢复偏好都会通知常驻视图模型。只覆盖内置独占/uosc，不改变外部 mpv 进程后端。

菜单选择值使用 `VideoMenuSnapshot` 生成的随机快照标识和序号；解析器仍容纳旧整数格式，但执行端没有对应快照时拒绝它。不能再用手写 `momoka-episode-index 2` 当作可执行菜单。`start-file`/`end-file` 关闭菜单、清理未释放的鼠标按下和延迟暂停。

不带 `momoka-` 前缀的 script-message 一律被宿主忽略。其余宿主 → uosc 消息：`open-menu`（菜单的
JSON，shape 与 uosc MenuData 对齐；**只有**右键/菜单键呼出的画面菜单带 `momoka_anchor: true`，uosc
据此把菜单画在光标处而不是屏幕居中、也不压暗整屏幕的幕布 —— 与集成模式的右键浮层一致；选集/版本
自 2026-11-29 起不带这一格，和 uosc 自己的字幕/音频菜单同款：屏幕居中、幕布压暗，见
`MOMOKA[menu-anchor]`，`elements/Menu.lua`）、`momoka-version-count`（这个条目挂了几版文件，控制条上那颗
「版本」按钮按它露面 —— 只有一版时整颗不在屏上；值是一个十进制整数，uosc 那边只看它是否大于 1）、
`momoka-episode-count`（正在放的是不是单集，0＝电影 / 1＝单集；控制条上那颗「选集」按钮按它露面 ——
播电影时整颗不在屏上，2026-09-26 用户令「播放电影的时候不要显示这个按钮」；按钮的 tooltip 同批写死为
「选集」，原来是 `t('Episodes')`、译文表没有就落在英文上）、`momoka-skip-offer`（跳过片头/片尾的 offer
文案，空串＝收摊；右下角那颗「跳过」按钮按它露面 —— 集成模式那颗是 XAML 的、独占模式画面在 mpv 窗口里
故由宿主推文案给 uosc 画，见 `MOMOKA[skip-button]`，`elements/SkipButton.lua`；offer 站多久由宿主
`SkipCoordinator` 判，点它回推 `momoka-skip-take`）与 `momoka-subline`（左上角第二行那句文件信息
「文件大小 · 分辨率 · 视频编码 · 音频格式 · 组名」，空串＝收起；所有类型均显示在返回按钮下方的第二行。
电影组名从文件信息拆出，由 `momoka-subline <file_info> [group]` 的第二个纯文本参数传入，放在片名后面的独立玻璃块中，使用文件信息行高度并与片名块底边对齐；
缺省或空组名不画框，并清除上一部片子的组名。剧集与未知类型保留原文件信息行。
见 `MOMOKA[topbar-subline]`，`elements/TopBar.lua` 的 `set_subline`；集成模式由 XAML 的 `SubtitleBox` 同源呈现，
见 `PlaybackTitles.DisplaySubline` 与 `PlaybackTitles.Group`）。宿主用 `momoka-player-display <show_file_info yes/no> <show_network_speed yes/no> <is_movie yes/no>`
分别推送文件信息、网速的显示偏好及当前电影类型，前两项默认开启；只有第三项显式为 `yes` 才显示独立组名块，
组名与文件信息一起受文件信息开关控制。
网速来自 mpv 的 `cache-speed`（字节/秒），以 `demuxer-via-network` 区分网络流；未知或无效值、本地文件隐藏，
已知零值显示 `↓ 0 B/s`，单位按每 1000 换档，除 `B/s` 外保留一位小数。`paused-for-cache` 只让缓冲时的网速临时露出。
uosc 靠 mpv 属性观察自取其余全部状态（音量、轨道、章节的变化会自动反映到控制窗的选择器——它们读的
是同一份 mpv 状态）。

### 两套名字不许同名（2026-09-19 事故）

`script-message <名字>` 在 mpv 里**同时**喂给同名的脚本绑定。旧版那个按钮叫 `momoka-episodes`、
它发的消息也叫 `momoka-episodes`，于是：按钮 → 消息 → 按钮 → 消息……实测**一秒 1300 条**，
一晚上写了 7.5MB 日志；宿主逐条回推 `open-menu`，菜单被拆了重建一千多次/秒。用户看到的就是
「点选集卡顿／点一集不换／点击变暂停／退不出去」，字幕菜单（uosc 自家菜单）也被同一场风暴打死：
输入状态机根本没机会跑完一帧。上一集/下一集从来没事，正因为它们的绑定叫 `momoka-ui-prev/next`
而消息叫 `momoka-episode` —— 本来就不同名。

规矩：**脚本绑定 ⇒ `momoka-ui-…`，宿主消息 ⇒ `momoka-…`，两边永不同名**。仓库里有两条守卫：
`tests/Momoka.Tests/MpvUiTests.cs` 的「uosc 绑定名与宿主消息名不许同名」（扫源码比对契约键）
与宿主侧的 `EpisodeMenuRequestGate`（幂等请求一秒只放行几条，挡下的条数进日志）。

## 改动时的验证

优先运行随库的离线交互回归（需要 Python `py` 和本树匹配的 libmpv）：

```bash
py tools/test-uosc.py --output work/uosc-interaction-run
```

输出目录必须不存在。运行器复制本树 uosc 到该目录并注入假时钟、属性与命令记录，不改源文件；真实随包 Lua 内核执行菜单替换、键鼠切换、点击所有权、拖动取消与最终精确 seek、重绑键和文件边界。报告 `results.json` 中检查全部通过、错误为空才退出 0。没有媒体、桌面窗口、HTTP 或用户设置访问；这是行为回归，不是视觉、真实鼠标或完整播放验收。下面旧 `work/` 探针不是干净检出的必备工具，复用前先读实现；涉及菜单选择消息的旧整数夹具需要按快照协议更新。

1. 改完 Lua 先过编译检查：`luajit.exe -e "assert(loadfile('<文件>'))"`（本机 luajit 在
   mpv 整合包目录）。**注意这只能抓语法**——运行期 nil（如观察器回调里的残留引用）
   只在 mpv 里才炸，而 uosc 的握手在第一个 require 之前发出，「握手成功」不等于
   「脚本活着」。
2. `work/probe-uosc-window.py` 是带本地测试视频的实拍探针（PrintWindow 截窗口自身表面，
   不被遮挡/虚拟化骗）；`work/bisect6-uosc.py` 走 IPC 读 `user-data/uosc-diag` 心跳——
   若 UI 空白，先开 `--log-file` 查 Lua error，再怀疑渲染。
3. `work/probe-uosc-menu-flow.py <uosc 目录> <tag>` 是**点击流程**的无人探针（vo=null，不需要窗口）：
   它把源目录拷成 `work/probe-<tag>/uosc`（目录名必须是 uosc）、往 `main.lua` 尾部追加只存在于拷贝里
   的探针代码，然后自己扮演宿主跑一遍「点选集 → 回推 open-menu → 点一集 → 点菜单外 → 点字幕按钮」，
   报告每条消息的条数、菜单开关状态、pause 与命中等级。判据：一次点击＝**1** 条 `momoka-episodes`；
   点一集＝**1** 条 `momoka-episode-index`；点菜单外＝menu closed 且 pause 不变；空白处单击＝pause 翻转。
   报告落在 `work/probe-uosc-flow-<tag>.txt`（2026-09-19 修那五条 bug 的前后对照就是它量的）。
3. `work/probe-click-pause-wheel.py <uosc 目录> <tag>` 是**轻点/双击/滚轮**的无人探针（vo=null）：
   用 uosc 自己的入口合成事件，对着命令账数 `cycle pause` 与音量命令。判据：双击（相隔 <双击窗口）
   ＝**0** 条 `cycle pause`；单击＝**1** 条（松手后约 200ms，押后窗口的代价）；两次慢点击＝**2** 条；
   空白处滚轮＝`no-osd add volume 2` 且音量条被 flash；时间轴/速度条/音量条上的滚轮仍归元素自己。
   报告落在 `work/probe-input-<tag>.txt`。
4. `work/probe-input-osd-shot.py <uosc 目录> <tag>` 是**屏上实拍**（真窗口＋合成鼠标）：
   黑底 lavfi 源（`color=c=black` ＋ `audio-file=av://lavfi:sine`，实测唯一能 vid/aid 双全的写法），
   `PrintWindow(PW_RENDERFULLCONTENT)` 抓窗口自身表面（mpv 的 `screenshot-to-file` 不含 OSD 层，
   抓回来全黑）。判据：滚轮那一张的左上角（0,0-420,120）亮像素必须为 0（补丁前是「Volume: N%」
   白字，928 亮像素），右侧音量条区必须亮起来。报告落在 `work/probe-input-osd-<tag>.txt`，
   PNG 在 `work/shots/`。
5. `work/probe-doubleclick-real.py <uosc 目录> <tag>` 是**真窗口双击取证**（真窗口＋合成鼠标，
   含 `d3d11-exclusive-fs=yes` 的独占全屏切换）：uosc 拷贝里注入命令账/提交撤销计数/光标事件
   追踪/`input-bindings` 左键全量 dump。判据：双击后 fullscreen 翻转、pause 不变、命令账无
   `cycle pause`、撤销 ≥1（撤在第二拍按下）。**注意 pump 必须处理 MPV_EVENT_CLIENT_MESSAGE(16)**，
   只收日志会把回包全丢（第一次跑就这么哑的）。报告落在 `work/probe-doubleclick-real-<tag>.txt`。
6. `work/probe-menu-look.py` 与 `work/uosc-menu-look/` 保存 2026-10-07 旧外观的实拍和判据，
   其中白字、颜色和零间距断言已被 2026-10-15 的重绘替代，不能用于验收当前外观。
   当前离线交互回归运行 `py tools/test-uosc.py --output <新目录>`，覆盖分组后的命令/子菜单、
   不可点击的分组空隙、级联间隙与右缘连续向左展开。真实窗口视觉证据另记在 `PROGRESS.md`；
   Lua 回归本身没有窗口、媒体或实际鼠标输入，不代替实拍。
7. 重建发布后跑 `tools/verify-publish.ps1`——它守装箱完整性（入口脚本、工具库、时间轴、
   两个字体、LGPL 文本）。
