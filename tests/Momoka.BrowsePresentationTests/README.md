# 浏览页面首帧与图片放行回归

直接链接当前树 `Presentation/BrowsePresentation.cs`。Frame、Loaded/Unloaded、Rendering、DispatcherQueue、Storyboard 和系统偏好只模拟原生事件交付；导航代次、取消、图片等待与动画所有权执行生产代码。

覆盖首帧之后低优先级放行、快速换页的迟到回调、应用/系统关闭动画、未进入 UI 树的调用、动画异常、队列拒绝和异步请求自己的门控归属。补充清空 ExecutionContext 后按所属 Frame 捕获、尚无视觉父节点的 Page.Frame、同 UI 线程两窗口隔离与旧 Task 不被新导航替换。默认没有窗口、登录、真实网络、媒体播放或用户设置读取。

2026-11-13新增关联动画呈现责任三项：成功只抑制整页淡入、失败恢复原180ms淡入、关联先成功再Loaded不重播。三条均保留所属Frame首帧图片门控，当前22/22，失败0、跳过0。

后续系统订阅add/remove前后异常与Storyboard.Stop异常五项验证门控最终放行，旧失败系统观察不能取消新动画；当前27/27。Stop先捕获并清本地TCS，在finally释放图片等待，原生停止/退订失败只记本地收尾，不冒称native已释放。

2026-11-14施工补充五项，当前32/32：呈现策略按本次访问选择None、Fade、Native或ConnectedPending；Native/None仍在首帧后放行图片，关联启动后迟到失败不会重播整页，启动拒绝只回退一次，新访问不继承旧票据。Native在此仅验证不叠加自定义fade与门控，实际采用路由需原生候选验收。

```powershell
& 'C:\Users\89400\.dotnet\dotnet.exe' restore tests/Momoka.BrowsePresentationTests/Momoka.BrowsePresentationTests.csproj
& 'C:\Users\89400\.dotnet\dotnet.exe' build tests/Momoka.BrowsePresentationTests/Momoka.BrowsePresentationTests.csproj -c Release --no-restore -p:Platform=x64 -p:BuildInParallel=false -p:UseSharedCompilation=false -p:MSBuildNodeReuse=false -m:1
& 'C:\Users\89400\.dotnet\dotnet.exe' run --project tests/Momoka.BrowsePresentationTests/Momoka.BrowsePresentationTests.csproj -c Release --no-build -p:Platform=x64
```

通过不证明 WinRT 事件之间的实际 ExecutionContext 传递、实屏第一帧、图片解码、动画观感或网页速度验收；这些由父交付会话的原生导航探针与实屏对照完成。
