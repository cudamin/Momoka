# P7 隔离窗口生命周期回归

窗口激活专项原样链接 `HostWindow.IslandFocus.cs`。Win32 默认窗口过程先把输入交还宿主，只有先前由岛接键、原键盘控件仍在原位时才请求一次 Restore。还原框架接受请求而键盘仍停在宿主的情况，确认只在原控件、焦点状态、岛、线程、窗口归属均有效时，通过可见内容岛的输入控制器归还一次。若这次同步操作把原控件的焦点样式改成程序化，检查原控件、接键者和前台归属后只还原一次键盘提示，再复核实际接键者。没有向不可见子窗直接设置焦点的路径。框架拒绝、实际已送达、点击、重复与嵌套激活、弹窗、编辑器、焦点转移及页面失效时均不接管。手动核对主屏设置页的轮播图版式，Tab 进入后切出再切回，确认仍有四边焦点提示，再按一次 Tab 进入下一行。实屏和实际键入须各自留证。

原样链接 `src/Momoka.Shell/Windowing/FrameworkWindowResearch.cs`；Window/AppWindow 是事件与调用结果边界，不存在 HWND、真实激活、用户配置或播放。

原有 6 项覆盖草稿/内容保留、用户Close取消并隐藏、Dispose真正关闭、重复调用、订阅解除、Activate/Hide/Close失败保持正确状态与重试、延迟Closed不提前释放。

先以用户级 SDK restore，按 Release、单节点、禁共享编译与nodeReuse构建，然后运行本工程。2026-11-13 原有 6 项通过、0 失败、0 跳过，构建 0 警告 0 错误。新增激活专项另验。

真实双宿主研究入口在 `--probe-shell inspect` 的 `InspectWindowHostResearch` 和 `InspectWindowHostFailure`；主会话须同轮运行成功与注入异常路径，核对报告/截图及关闭清理。本夹具不证明真实框架窗口、mpv合成、HDR、不同DPI显示器、Narrator或主宿主迁移兼容性。
