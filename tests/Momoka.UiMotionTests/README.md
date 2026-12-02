# Momoka.UiMotionTests

`HomeMotion`（页面与货架入场）、`SurfaceMotion`（常驻元素/浮层进出）、`GlyphPulse`（图标脉冲）与货架焦点重试的独立回归。

生产文件按原样链接进本工程，WinUI 类型与时钟由 `UiBoundaries.cs` 提供：

- `Storyboard.Advance(ms)` 推进假时钟；`AutoReverse` 与 `CubicEase` 的 EaseIn/EaseOut 都按生产的语义走；
- `FrameworkElement` 的 `XamlRoot` 可设为 `null`，用来模拟真正离树；
- 三个动效文件均原样链接；系统 `UISettings` 提供可控事件，后台通知通过假 DispatcherQueue 回到 UI 线程。
- `ShelfStrip` 的键盘、焦点、排队与离树方法由构建任务原样提取；只替换视口、容器实现与 Focus 返回值。

覆盖的是**时间轴与值**：起点、中点、落点、打断续接、重复显示不重播、关掉动画立即落定、
元素自己的 RenderTransform 不被抢占、离树复位、图标脉冲的峰值与回位、连点不越弹越大。
新增进行中关闭系统/应用动画、零时长、Begin 失败、完成回收、迟到回调、缺源目标与页面离树检查。货架持续拒绝聚焦时只能投递一次，后续布局恢复；换来源及离树的旧回调不再操作新状态。

2026-11-13 当前源码 34/34，失败0、跳过0。用同一测试及原始 `29e9188` 四个生产文件运行独立负例，34项中21失败，包括持续拒绝焦点产生无界队列；恢复当前源码再次34/34。负例复制项目在 ignored `work/`，不属于干净检出运行前提。

P8可靠性检查补充注册/退订前后异常12项，当前46/46。三动效仍原样链接；注入UISettings add/remove失败验证本地钟/Active记录、终值、回调一次、重复启动及迟到拒绝。remove前失败明确保留一个假原生handle，释放未知不算零泄漏；用例断言后只结束该fake事件边界，不偷偷清产品状态。实际本机并未观察到此WinRT故障，不把故障注入通过说成原生释放实测。

不覆盖真实渲染、合成器补间、材质像素、原生键盘与 Narrator —— 这些由主树最终运行验收。

2026-11-14 动效施工 S3：原样链接 `ShellPage.SidebarMotion.cs`，验证 Loaded 幂等、双开关、
离树静态回退、旧原生通知与旧队列、注册/退订失败。`ShellPage.Sidebar.cs` 的实际 Loaded/Unloaded
调用由 PageContract 补接线契约，不能把本专项称为真实 XAML 事件测试。
构建任务另从当前 `ShellPage.Music.cs` 原样提取 `PlaceMusicBar` 与 `PlaceMusicBarMargins`，
以真实 SurfaceMotion/假时钟验证退出中重开、尺寸变化、关闭系统/应用动画和音乐墙末行避让。
首页待 Loaded 票据补系统动画关闭撤销、恢复不重播与回收后旧通知拒绝。
待 Loaded 的注册前后、退订前后异常及音乐栏 Begin 拒绝均有当轮行为断言。
当前 **80/80、0 失败、0 跳过**；原生像素、真实系统设置通知与资源释放仍需最终整合验收。
音乐方法提取的缺起点、重复起点和缺终点均实际拒绝，合法源恢复成功；不删除失败读数。

2026-11-14 轮播鼠标柔光：原样链接 `BannerPointerGlow`，覆盖首次装饰层未布局、DIP光心同步、移动不重播、
移出重入与迟到回调、触摸/笔和重复退出、高对比度/透明效果判定边界、关动画、卸载和宽窄边界。
同时解析实际 `HomeBanner.xaml` 检查非命中装饰层、绝对圆形径向画刷及阅读遮罩顺序；假画刷不证明像素。
原生像素入口为匿名检查台 `--probe-shell inspect --screen 1` 的 `InspectHomeGlow`，显式调用生产状态，
核对1280/760 DIP增亮、移动、关闭恢复与零播放，仍不等于真实鼠标送达或真实系统设置回退。

2026-11-16 界面动效补全：原样链接 `VisibilityReveal`，覆盖首次可见不播、收起再显示淡入、收起打断、
关应用/系统动画、无 XamlRoot、元素自有 ScaleTransform 不抢占、关闭附加属性退订。
媒体库、订阅墙、空态与详情剧集列表的接线依赖实际 XAML 绑定，仍需最终整合探针与截图；
本专项只证明时间轴、值与订阅生命周期。当前 **98/98、0 失败、0 跳过**。

2026-12-01 动效审查批次：原样链接 `MotionPreferenceWatch`（加载流光等循环效果共用的双开关观察），覆盖应用/系统开关各自回调与读数、两开关独立、未观察不回调、后台通知回 UI 线程、重复 Start 不叠加、Stop 后排队与晚到通知拒绝、重启后旧代拒绝、注册前后异常报未观察且不泄漏、退订被拒先撤销代次。`Shimmer` 的实际接线由 PageContract 的源契约检查；Composition 扫光画面不在本专项内。当前 **113/113、0 失败、0 跳过**。
同批原样链接 `ToastPresence`（外壳顶部提示条）：覆盖从上方淡入、到点先往上淡出再关、显示中换字不重播、淡出途中新提示从当前帧接回且旧落定作废、关闭钮退场在播时报真、关应用/系统动画当场关、指针与键盘焦点各自暂停倒计时、停留中新提示不倒计时、关上后清停留且不重启倒计时、两种关闭路径后下一条照常淡入。InfoBar 的 Closing/Closed 顺序按 microsoft-ui-xaml `8463f45` 的 `InfoBar.cpp` 模拟，`ShellPage` 的实际接线由 PageContract 源契约检查；真实指针、焦点与画面未在本专项验证。当前 **125/125、0 失败、0 跳过**。
同批改 `VisibilityReveal`：收起要等这一轮交出去才复位，同一轮里收起又显示（视图模型清空再填回同一排）不补入场、正在播的入场接着播完，排不进下一轮时按收起立即复位。用例在收起后排空元素自己的调度队列，表示收起已经上屏；真实帧序未在本专项验证。当前 **128/128、0 失败、0 跳过**。
同批原样链接 `LyricMotion`（音乐页歌词跟唱）：覆盖换句两行明暗交接、播完露出绑定值且过程中不写本地值，过渡途中再换句从当前值接上，关应用/系统动画、离树、拿不到行或两档相同不播，平台拒绝启动后下一次换句照常播；滑到行首的落点、开关门控、夹在可滚范围与已在位不滚，以及拿不到滚动容器、行未实现或平台不接时交还 `ScrollIntoView`。`MusicPlayerPage` 的实际接线由 PageContract 源契约检查；真实列表回收、滚动与画面未在本专项验证。当前 **137/137、0 失败、0 跳过**。
同批给 `SurfaceMotion.Enter` 加落定回调（音乐播放页要等淡入盖满再收起下面的内容区）：覆盖落定后才报一次、淡入途中收起或复位作废、淡入途中再叫一次跟着这一次落定且不重播、早已显示着当场兑现，关应用/系统动画、不在树上与平台拒绝启动当场兑现，淡入途中关动画随落定兑现。`ShellPage`／`MusicPlayerPage` 的接线由 PageContract 源契约检查；真实画面未在本专项验证。当前 **140/140、0 失败、0 跳过**。
同批给 `SurfaceMotion` 加横向构造（侧栏媒体库预览沿图标栏进出）：覆盖只动 Opacity 与 X、位移取负时从左侧滑入并往左淡出、落定回调只报一次、淡出途中重新显示从当前不透明度与位移接上、复位把 X 归零。旧实现没有横向构造，两项用例编译即报 CS1739。`ShellPage` 的接线由 SidebarPreviewTests 检查；真实画面未在本专项验证。当前 **142/142、0 失败、0 跳过**。
同批给 `HomeMotion` 加横向入口 `RevealHorizontally`（日历翻月沿左右箭头横移）：覆盖只动 Opacity 与 X、位移为正从右侧滑入、为负从左侧、纵向不动、落定归零，以及横向途中换成纵向淡入时横移先归零、不停在半路。旧实现没有这个入口，两项用例无法对旧代码运行；改用临时变异把落定与中断时的复位改回只归零纵向，两项都失败，第二项失败时留下一段在播的淡入，后面用例的复位检查连带报泄漏（共 93 项失败），恢复原文件后 144/144。日历页的接线由 PageContract 源契约检查；真实画面未在本专项验证。当前 **144/144、0 失败、0 跳过**。
同批原样链接 `StoreTrailerPresence`（媒体详情与订阅详情右上角那支商店预告片画面的进出）：覆盖起播从加载时的 0 不透明度淡入 200ms、盖满才报一次且全程不位移，此前收着（不透明度 1）的本地预告先压到 0 再淡入；用户关掉从当前不透明度淡出 150ms、淡完才报，淡入途中关掉则盖满的回调作废；页面当场收（换条目、离页、失败）时待报回调全部作废、不透明度回到 1；重复的起播通知不重播、盖满时都报；关应用/系统动画或画面不在树上当场显示并报，淡入途中关应用动画当场盖满并报。旧实现没有这个组件，链接的源文件缺失，编译即报 CS2001。两页的实际接线由 PageContract 源契约检查；真实视频画面与网页预告未在本专项验证。当前 **153/153、0 失败、0 跳过**。

```powershell
& "$HOME/.dotnet/dotnet.exe" restore ./tests/Momoka.UiMotionTests/Momoka.UiMotionTests.csproj --disable-parallel -m:1 -p:BuildInParallel=false
& "$HOME/.dotnet/dotnet.exe" build ./tests/Momoka.UiMotionTests/Momoka.UiMotionTests.csproj -c Release --no-restore -m:1 -p:BuildInParallel=false -p:UseSharedCompilation=false -p:MSBuildNodeReuse=false
& "$HOME/.dotnet/dotnet.exe" run --project ./tests/Momoka.UiMotionTests/Momoka.UiMotionTests.csproj -c Release --no-build --no-restore
```
