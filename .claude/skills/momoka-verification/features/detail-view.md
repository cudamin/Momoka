# 剧集与单集详情查看

用户打开媒体详情后，应看到对应标题、季集和文件信息；展开操作菜单后可取消而不改变媒体。此地图覆盖查看、取消与匿名菜单操作，真实播放和服务器写入另按项目授权验证。

## Sub-features

- `detail-series` 查看剧集标题及季集区域。
- `detail-episode` 查看单集标题与文件区域。
- `detail-layout` 分区用宽窄电影与单集详情打开「更多」。查看 `detail-continue-menu-*-screen.png` 和 `detail-continue-menu.txt`：电影不显示「连播」，单集的「连播」紧跟「从头开始」。开启后重开菜单，勾应在该行最右侧；关闭后重开，勾消失。两态的图标和文字都应与普通菜单对齐，整列图标前不多留空位。
- `emby-card-menu` 分区从单集卡片复核同一偏好和菜单顺序。详情和卡片的无障碍信息都应包含当前开关状态；实际读屏效果另验。
- 从 `emby-card-menu` 的真实卡片打开「转换…」，用匿名服务核对取消、重复触发、回执与权限变化；`metadata` 分区核对转换表单和切换目标。任务已接收、回执未知和实服后台完成分别记录。
- `detail-menu-cancel` 打开「更多」菜单后使用 Escape 取消，留在原详情。
- `detail-return` 从正常媒体入口进入并返回原列表，保留原查询或滚动位置。
- `mp-subscription-detail` 核对入库提示与封面位置，关闭选季后立即重开，检查搜索资源和更多菜单。
- `mp-popular-filters` 分别操作排序菜单、风格菜单和评分滑块，检查条件、查询次数及历史往返。
- `mp-popular-loading` 核对热门海报等待、到图、失败、缺图与离页迟到，以及完整、精简和关闭动画的占位。
- `mp-popular-navigation` 从热门海报进入详情，完整和关闭两档都只普通导航、正常取图，不准备封面关联动画。
- `mp-subscription-connected` 从订阅库「详情」海报墙进入详情，核对源图接力、原生前进动画完成及落位后持续保留同一位图，另验关闭动画与缺图回退。
- `mp-subscription-shell-connected` 从正式 Shell 的主页订阅与订阅库「详情」海报墙进入详情，采样覆盖离页至落位后同图持续保留，核对来源保留、原生前进动画与关闭／缺图回退；历史开发件与候选结论见下文，本轮修复效果待用户手验。

## How to get to it (user POV)

- 普通使用从媒体库、搜索结果或主页的明确详情操作进入；不得点击海报本体或卡片中央来试探是否起播。
- 匿名剧集种子：检查台选择「剧集详情」，AutomationId: `InspectDetail`。
- 匿名单集种子：检查台选择「单集文件」，AutomationId: `InspectFile`。两者定义在[检查台](../../../../src/Momoka.Shell/ShellNavigationProbe.Inspect.cs)。
- 正式详情操作按钮 AccessibleName: `更多`，见 [DetailPage](../../../../src/Momoka.Shell/Views/DetailPage.xaml)。
- MoviePilot 订阅详情从订阅列表的详情入口进入。匿名检查台的「MP 订阅详情」使用 AutomationId: `InspectMoviePilotDetail`，通过[匿名服务](../../../../src/Momoka.Shell/ShellNavigationProbe.MoviePilotJourney.cs)打开「漫长的旅途」第一季。[订阅详情](../../../../src/Momoka.Shell/Views/MoviePilotSubscriptionPage.xaml)的菜单入口为 AccessibleName: `搜索资源` 和 AccessibleName: `更多`。
- MoviePilot 热门入口从侧栏「订阅·电影／订阅·电视剧」进入[订阅库页](../../../../src/Momoka.Shell/Views/MoviePilotSubscriptionsPage.xaml)，再选 AutomationId: `PopularTabButton`。热门卡片的模板内按钮为 `OpenCard`，无障碍名称取作品标题，见[热门视图](../../../../src/Momoka.Shell/Views/MoviePilotSubscriptionPopularView.xaml)；此按钮打开媒体详情。匿名原生流程由[热门回归](../../../../src/Momoka.Shell/ShellNavigationProbe.SubscriptionPopular.cs)准备数据并操作正式控件，没有对应的检查台种子按钮。
- MoviePilot 关联动画入口为同一订阅库的 AutomationId: `DetailTabButton`。此页签内的 `PosterWall` 使用[订阅封面控件](../../../../src/Momoka.Shell/Views/MoviePilotSubscriptionPoster.xaml)的 AutomationId: `SubscriptionCover`；沿[海报墙](../../../../src/Momoka.Shell/Views/MoviePilotSubscriptionPosterWallView.xaml.cs)原有订阅打开路径进入详情。
- 主页订阅也使用同一 AutomationId: `SubscriptionCover`，通过[主页订阅视图](../../../../src/Momoka.Shell/Views/MoviePilotSubscriptionsView.xaml.cs)进入详情；[正式 Shell 双入口探针](../../../../src/Momoka.Shell/ShellNavigationProbe.SubscriptionConnected.cs)分别驱动主页和订阅库。

## Driving it with Computer Use

Preconditions:

- 主技能 Launch 和 Doctor 成功，能够定位本次要验证的检查台入口。
- 准备记录标题和季集区域，禁止进入播放、预告、已看、收藏、编辑或删除操作。

- **剧集。** 用当前索引点击 `InspectDetail`，刷新并等待正文稳定。要求显示剧集详情而非搜索页；初始种子名为「离线示例 · 媒体导航与封面管理」，详情读取后标题可能使用夹具正式值「离线测试剧集」，以当前正式数据和季集区域一起判定。记录实际标题，不能只用检查台按钮存在当通过。
- **菜单取消。** 在详情局部树中找到唯一的「更多」按钮，点击并刷新，保存菜单确实出现的树和截图；执行 `sky.press_key({window: targetWindow, key: "Escape"})` 并刷新。要求菜单消失、原详情标题和季集区域仍在。
- **单集。** 使用新观察定位 `InspectFile` 并点击，刷新；要求出现「离线单集 a」对应的单集详情及可用的文件信息状态。若夹具无媒体源导致文件区域为空，记录所缺前提，不把空区域当作已验证的多版本或音轨选择。
- **返回。** 另用带真实导航历史的匿名流程从明确详情操作进入，之后触发实际返回按钮或 `Alt+Left`，核对原列表词、标签及滚动状态。局部种子直接挂页，没有可供断言的 Shell 历史，因此本地图种子不满足此子功能。
- **MoviePilot 订阅详情。** 选择「MP 订阅详情」，等页面显示「漫长的旅途」，检查封面右侧的入库徽标。打开订阅选季，先点右上角关闭，再重开点底部取消。两次均应留在原页，其他按钮持续可用。打开「搜索资源」核对标题、IMDb 和「搜索字幕」，选择「搜索字幕」后取消选站。打开横三点菜单，核对「搜索资源」仍是主操作，点击「文件统计」应展开订阅季并滚到筛选框。记录打开与关闭状态。
- 在详情页顶部且没有浮层时，拖动窗口边缘，检查不同宽度的中间帧。核对本次日志中的 `detail-drag.txt`、`detail-drag-*.png` 与对应 UI 树。读数应反映连续变化，图中按钮没有越界。程序设定宽度的截图另行记录。

### MoviePilot 热门筛选折叠

用 `moviepilot-popular` 分区单独验证[热门视图](../../../../src/Momoka.Shell/Views/MoviePilotSubscriptionPopularView.xaml)的[筛选交互](../../../../src/Momoka.Shell/Views/MoviePilotSubscriptionPopularView.xaml.cs)。

1. 从匿名订阅库进入 `SubscriptionTabPopular`。排序与风格默认显示热度、全部，评分常驻并显示全部。核对工具条居中，评分胶囊与按钮等高，圆点、星标和滑轨跟随主题。
2. 分别打开 `SortButton` 和 `GenreButton`，选时间和动作，核对勾选和开合箭头。经 `PopularRating` 连续调到 2、6、10、7，读数立即变化，停下后只新增一次查询。关闭风格菜单或重选当前排序，保留结果且不新增查询。
3. 滑到 8 后立即切到 `SubscriptionTabHistory` 再返回，仍为时间、动作、≥ 8。缩至 420 DIP，评分应整组换行。切浅色电视剧，评分恢复为全部。选动作冒险再选战争政治，重开后应看见当前风格的勾。要求热门读取 8 次，写入 0 次。
4. 查看 `mp-popular-*-screen.png`。菜单选择和滑块调值通过原生自动化接口完成，关闭浮层用程序调用。物理键鼠、触屏与读屏另验。

### MoviePilot 热门加载与订阅海报进详情

来源关联封面接收契约：`UseConnectedPoster` 仅在首载正文和封面均为空、连接戳、媒体身份、季号、来源封面地址及有效像素匹配时接收来源封面。同地址封面保留同一位图的行为继续保留，并按下述用户要求扩展至详情返回不同地址的情况。

**异址封面直接复用。** 用户明确要求「直接复用图片，不换图」：本次详情停留一直保留来源位图。列表 poster 与详情 poster_path 地址即使不同，也不取图、不解码、不替换该封面。复用要求有效像素和同一来源引用；Cancel 或重新 Attach、外部替换或清空、像素失效均撤销复用资格，之后恢复正常加载。代价是保持来源解码尺寸，本次停留不采纳详情封面 URL 变化；封面更新需重新进入详情，再按当前来源图或正常加载路径呈现。普通入口和背景图继续正常加载。

**电影封面手验边界。** 用户反馈上一版从主页电影和订阅库电影进入详情，封面将到位时短暂消失，电视剧正常；本轮离线证据只证明异址详情曾触发换图，未实屏确认视觉根因与效果。按用户要求，本次未运行探针、Doctor 或 prove，也未执行自动桌面验收；本批已合入本地 master，由用户自行验收，AI 未运行测试或探针。原「热门订阅动画」候选与回执属于分支历史，当前验收入口见 [PROGRESS](../../../../PROGRESS.md) 合并收尾记录，第 339 条仍开放。以下保留自动验收配方及历史实证，均不能替代本次手验结果；历史中的原第 335 条对应当前第 339 条，不因合并重新执行。

该匿名原生用例使用当前树的带探针验证件，独占主屏运行 `moviepilot` 分区。热门入口从真实 `MoviePilotSubscriptionsPage` 的 `PopularTabButton` 发出 UIA Toggle，再对当前作品的 `OpenCard` 发出 UIA Invoke，进入详情只普通导航，不准备关联动画。关联动画则从订阅库「详情」的 `DetailTabButton` 发出 UIA Toggle，再对 `PosterWall` 中当前订阅的 `SubscriptionCover` 发出 UIA Invoke；封面沿原有 `Open(subscription)` 生产调用链进入真实 `Frame.Navigate` 与详情页 `Attach`，不由探针直接调用 `Prepare` 或 `Attach`。`InspectMoviePilotDetail` 直接挂详情，不能代替此入口。

```powershell
$verifyProbeExe = (Resolve-Path ./artifacts/probe-publish/win-x64/Momoka.exe).Path
powershell -NoProfile -ExecutionPolicy Bypass -File tools/probe-gate.ps1 -Section moviepilot -SingleScreen -Exe $verifyProbeExe -CopyScreenshots
if ($LASTEXITCODE -ne 0) { throw 'MoviePilot 分区验证失败。' }
```

在本轮 `shell-probe-scope.txt` 和结果中确认执行了「MoviePilot 热门订阅封面常态显示与打开详情」（`MoviePilotPopularPosterAsync`），再逐项核对以下结果。命令跑的是整个 `moviepilot` 分区，报告中其他失败仍须保留。

1. **加载流光。** `CheckPopularLoadingAsync` 在匿名回环图片请求到达后暂缓响应：完整档且系统允许动画时，海报位置有静态底和 Composition 流光，三次主屏扫描至少三列发生变化；精简和关闭档只留静态占位，关闭档两次扫描一致。恢复完整档后扫光恢复。到图或失败后停止，缺图不启动，切标签释放后迟到图片不能复活卡片。核对 `mp-popular-loading-shimmer.json` 与 `mp-popular-loading-full-{first,second,third}-screen.png`、`mp-popular-loading-off-{first,second}-screen.png`。
2. **热门普通导航。** `CheckPopularNavigationAsync` 核对完整和关闭两档均为 `prepared=false`，不接力源海报，沿正常详情取图流程等待，且只打开一次详情、读取一次详情。核对 `mp-popular-navigation.json`，不能用订阅海报墙的关联回执代替此反向断言。
3. **订阅海报前进接图。** `CheckSubscriptionPosterConnectedAsync` 在图片加载边界设置暂缓响应：完整档且系统允许时，`Frame.Navigate` 返回即复用源卡同一个已解码海报，原生回执有 `Started`、`Completed` 且终态唯一；动画完成后同图持续保留，放行边界后详情模型与画刷仍引用来源位图，同地址不重复取图或解码。来源 `Picture` 保留 `ArtworkArrival` 的普通晚到图淡入；关联快照准备前、同图回填后和保护释放后三处由 `ArtworkArrival.Stop` 结束淡入并恢复不透明。该三处的离线回归通过不等于本轮原生 UI 已通过；须核对 `mp-subscription-connected.json`、`mp-subscription-connected-source-screen.png`、`mp-subscription-connected-handoff-screen.png` 与 `mp-subscription-connected-full-final-screen.png`。
4. **订阅海报普通导航回退。** 关闭动画和缺图分别仍只打开一次详情，无已启动的关联动画，也不播种源海报；关闭档沿正常详情取图流程等待，缺图显示缺图字形。核对同一 JSON 的 `off`、`missing` 阶段，以及 `mp-subscription-connected-off-final-screen.png`、`mp-subscription-connected-missing-final-screen.png`。所有阶段服务写入为零。

本轮共同契约：主页订阅与订阅库「详情」海报墙共用媒体库的连接动画生命周期；热门订阅仅保留加载流光，封面点击走普通导航。离页立即取消请求、图片加载和操作权限，保留源卡片集合与已解码封面供平台捕获；再次 Attach 或最终 Release 时才清理上一趟呈现。

正式 Shell 连续性补验由 `SubscriptionConnectedShellAsync` 执行：从正式 Shell 的 HomePage 与 MoviePilotSubscriptionsPage 分别开始，后者先通过 `DetailTabButton` 的 UIA Toggle 切到海报墙，两者再从 `SubscriptionCover` 的 UIA Invoke 沿生产 `OpenSubscription` 进入真实详情。核对本轮 `shell-probe-scope.txt` 的「MoviePilot 主页与订阅库封面连续进入详情」，不能用前述独立 Frame 用例或直接 `Prepare` 代替。

主页与订阅库都分别覆盖稳定有图，以及刚到图的真实淡入仍在运行时立即 UIA 点击：前者测连续飞行，后者专门测淡入交接，不将两种证据互换。

稳定有图的 Full 采屏先于 UIA Invoke 开始，并持续到落位后同图持续保留的采样；核对离页后源卡片、源位图及画刷仍保留，详情立即复用同一位图，原生 Started／Completed 且终态唯一，采样收齐后模型与目标画刷仍持有来源位图。source／target 分别由控件几何独立投影到屏幕像素，不能用首末采样反推期望位置；须同时核对投影值、捕获区域、DPI、UniformToFill 的缩放与裁剪。Full 且系统动画有效时必须完成真实原生飞行验收，静态回退不能冒充 Full 通过；系统动画无效时记完整动画未验证，并单列静态回退结果。

连续性要求有效采样不缺图且观察到封面位于端点之间的实际飞行帧；平台 Gravity 弧线是允许的原生轨迹，不得因偏离端点直线而误拒，也不能把源位置直接跳到目标位置当通过。最大采样间隔及单次捕获耗时的 25 ms 上限不放宽，超限记未验证，不因采屏慢而放宽判据。核对 `mp-subscription-shell-connected.json`、`mp-{home,wall}-shell-full-continuity.json`，以及各入口的 `-source-screen.png`、`-flight-*-screen.png` 和 `-final-screen.png`。

刚到图场景须先暂缓真实图片响应，放行后观察 `ArtworkArrival.CurrentBoard(sourceSurface) != null` 且 `sourceSurface.Opacity < 1`，在真实淡入仍在运行时立即 UIA Invoke；Prepare 后须 `CurrentBoard == null` 且 `Opacity == 1`，并核对源卡片／位图／画刷保留、详情立即复用同一位图、原生 Started／Completed 且终态唯一、落位后同图持续保留。读取总回执中 `mp-{home,wall}-shell-arriving` 的 `arrivalRunningAtClick`、`arrivalStoppedByPreparation` 和接图证据；刚到图不跑连续采样，不能充当连续性通过，淡入初期的截图也不能替代稳定图的连续飞行实证。Off 与缺图各自核对普通导航、单次打开和读取、零服务写入。

订阅连续性探针在整流程首个场景前按真实窗口尺寸和原 ROI 公式，在采屏时钟开始前建立两个独立缓冲池，各 256 个独立像素帧；每池 128 MiB 仅限制预分配。两池由强引用保留到流程退出，耗尽后继续分配并保留全部帧，不强制或禁止 GC，最大间隔与单次捕获的 25 ms 门槛不变。261×491 像素区域双池像素为 250.294921875 MiB，含保守预算元数据为 250.330322265625 MiB，这是预算估算，非实测私有内存，也不是总采样内存上限。全部帧仍交给原判定器，不能提前停止、丢弃或重复使用旧帧。`f70af261` 两轮失败均保留；`40afb276` 候选整分区 42/44、两项失败，候选连续性仍未验证，仅执行订阅库四态与主页稳定 Full，主页后三态未执行。采屏失败维持 `Win32Exception`，记录阶段、`NativeErrorCode`、`observedLastError`；`GetDC` 没有最后错误语义，记录 0／unavailable，其余值仅为当时观察，不能据此确定根因。新缓冲回归不等于新候选通过，历史与待验入口见 [PROGRESS](../../../../PROGRESS.md)。

本轮开发件 8 态及稳定图连续采样通过，候选连续性仍未验证。v7 运行 `shell-probe-20261230-050736700-19372` 的主页／订阅库稳定 Full、刚到图、Off、缺图八态均通过；稳定 Full 订阅库为 161 帧、42 个中段、0 空白，最大间隔 17.7031 ms，主页为 119 帧、42 个中段、0 空白，最大间隔 8.6134 ms，均为 `passed`。刚到图两入口的 `arrivalRunningAtClick`、`arrivalStoppedByPreparation` 均为 true，源图保留、立即复用、Started／Completed 与高清替换均经断言，仍不计连续采样；Off／缺图打开与读取各一次、零服务写入。MoviePilot 主屏整分区最终 44/44，失败 0、退出 0，`screenFailure=false`，报告 `artifacts/popular-shimmer/continuity-debug-v7/summary.json`。早期 dev 首轮 43/44 的探针服务接线已修；第二轮 42/44 的 Gravity 弧线误拒与大间隙、取消重新订阅的 Chrome 遮挡，以及 v4／v5／v6 未通过完整连续性验收的记录均按历史保留，详见 [PROGRESS](../../../../PROGRESS.md)。采样连续只说明已捕获帧中未观察到缺图，不代表穷尽 DWM 呈现帧或自然帧率；间隔过大、端点或中间位置未观察到时应记未验证。

6a35ad5e 双池候选失败：主屏最终 43/44，失败 1、退出 1，候选连续性仍未验证。订阅库稳定 Full 为 147 帧、37 个中段、0 空白，最大间隔 13.7144 ms，判定 passed；主页稳定 Full 为 106 帧、36 个中段、0 空白，最大间隔 240.8382 ms，仍未验证。仅 5 态，主页后 3 态未执行；双池预备和强保留已生效也不能证明根因已消除，25 ms 门槛与全帧判定不变。最终报告与后续因果诊断见 [PROGRESS](../../../../PROGRESS.md)，原始 JSON 和历史失败继续保留。

延后 PNG 诊断与候选调整：PID31136 GC 诊断最终 41/44、三项失败，存在跟踪开销，正式候选 43/44 历史不变。连接动画采屏期间窗口移动，143 帧中 36 帧 invalid，home 未执行；菜单取屏前已关闭；管理截图有 Chrome PID29704 遮挡，均未查明调用者或产品归因。60 秒跟踪共 17 次 GC、0 丢事件，含 Induced NonConcurrent gen2 两次、InducedNotForced Background gen2 一次，无 PMFullGC，不能识别托管或原生调用者。跟踪与采样没有共同事件标记，只能粗略关联；诊断不能替代正式验收，原始报告入口见 [PROGRESS](../../../../PROGRESS.md)。

延后编码仍在原位取证：marker 在八态前只生成一次，source/final 在原位 guard/capture，flight 保留原帧；两入口采完或失败退出后，最终 JSON 和所有 PNG 独立尝试，原错误保留。额外 14×1280×850×4 = 60,928,000 B = 58.10546875 MiB 仅全窗保留像素估算，不含双池、flight 额外帧、对象头、编码器与解码图，不是总量或实测私有内存。25 ms、ROI 与全帧判定不变；减少主动编码干扰仅是候选调整，未确定 GC 根因。新候选仍待验，第 335 条仍开放，未合并、未推送。

be52b2fb 双候选两轮实屏：首轮主屏 42/44，失败 2、退出 1，mpv PID376 遮挡连续进入详情与媒体管理；复跑主屏 43/44，失败 1、退出 1，mpv PID31476、point=936,519 遮挡，连续性仍未验证。unobstructed 仅是目录名，不能证明无遮挡；两轮不能互补为通过。首轮仅 wall 稳定 Full 不完整，prepared/retained/reused=true、opened=1、唯一 Started/Completed，保留 5 帧，无 continuity JSON 与 final，其余 7 态未执行。

复跑 wall 稳定 Full 为 160 帧、38 中段、0 空白，最大单次捕获 12.2419 ms、最大间隔 12.2552 ms，passed，为唯一 continuity JSON。复跑 wall arriving 仅失败收口，缺 arrival flags/DetailReads/writes/sampled，其后 6 态未执行；25 ms、ROI 与全帧判定不变。arriving 失败在 final 截图 GuardVisible，不是 source；screenFailure=false 不等于逐项像素通过。热门流光 Full/Off 与普通导航通过，不能代替主页／订阅库连续性通过。截至前两轮结束时，候选未推广、快捷方式未刷新，普通 prove 待验，第 335 条仍开放，未合并、未推送。实际归档、候选身份和两轮独立审查见 [PROGRESS](../../../../PROGRESS.md)。

2026-12-30 用户明确叫停自动验收，改为仅用户手验，不再运行探针、Doctor/prove、构建或 UI。桌面热门订阅动画.lnk 已交付，指向同 be52 普通候选，Target/WorkingDirectory/Icon 与 DLL SHA256 匹配，回执 `artifacts/motion-deferred-images/manual-shortcut-receipt.json`；这是独立手验入口，不是候选推广。最后队列运行 PID9656 为 42/44，失败 2、退出 1，2026-12-30 16:34:56 自然结束，未杀进程；两红为订阅首屏季统计的 Chrome PID29704 遮挡、无图季恢复 Timeout，未完成完整交付。连续转场在 shell-probe.json 标记 Passed=true，未继续完整审查，不作为完整交付通过。此前失败均保留，手验结果尚未回传，第 335 条仍开放，未合并、未推送。

## Gotchas

- 「MP 订阅操作」从搜索页开始。「MP 订阅详情」直接打开详情，收起检查台其他按钮并保留「结束检查」。两者的媒体库都没有可播放条目。使用 `moviepilot-subscription-detail` 匿名分区检查封面在左，右侧徽标与封面顶边对齐，首个可播集与电影主键分别指向匹配目标，取消选季不触发刷新。主次操作保持在同一行，统计失败仅提供只读重试。另用 `moviepilot` 分区核对零入库和字幕结果。不要将程序内探针记为人工输入或真实播放。
- 匿名 `Series()` 与 `Episode()` 只提供基本数据，详细元数据、多音轨、多版本、长简介和预告未必具备。缺失前提应报告未验证。
- 查看菜单与取消没有验证任何写入。任何真实媒体播放或服务器写入仍需相应当次授权。
- 「更多」可能在不同版式出现多个实例；从当前可见详情区域和实际控件角色确认唯一目标，不能复用其他页面的索引。
- 初始传入标题与异步读取后的正式标题可能不同，先等待正文完成，保存实际状态，避免把中间帧当最终证明。
- 热门加载、普通导航与订阅海报用例只使用匿名内存 HTTP 与回环 PNG，不读取真实服务器、不播放、不写服务器。UIA 自动化不证明物理键鼠或读屏；订阅海报只验证前进关联动画，返回动画另验。原生回执证明启动和完成，首尾与接图截图不证明飞行中间帧或自然帧率。Windows 禁用动画时本轮只覆盖静态回退，必须按 JSON 的有效动画状态报告，不能把未扫动或未飞行记成通过完整动画。
