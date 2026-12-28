# 设置从属行的动效测试

本专项覆盖设置页中由上级开关控制的从属行。行数据和交互资格随操作立即更新。可见行复用原控件，收起时下面的卡片跟随裁切底边上移。

| 动画档位 | 目标时长 | 展开与收起 |
| --- | --- | --- |
| 完整 | 160 ms | 新增行淡入。普通开关、有效选项、无重置命令的数字和有效滑块用独立显示值淡出，不保留原选项或写入回调。文本、密码、命令和其他复杂行直接移除，仍保留补位。副本不接收指针和键盘焦点，无障碍视图为 Raw。 |
| 精简 | 100 ms | 保留展开淡入、裁切和补位。收起时跳过删除副本和对应的淡出轨道。 |
| 关闭 | 立即 | 直接显示最终布局，不排队、不生成副本。恢复动画后从现有可见行继续。 |

[SettingsRowsMotion](../../src/Momoka.Shell/Views/SettingsRowsMotion.cs) 合并同轮增删，以一次显式布局读取终态。[SettingsRowsLayout](../../src/Momoka.Shell/Views/SettingsRowsLayout.cs) 移动裁切底边、圆角下缘与视口附近的后续分组，避免逐帧改变卡片高度。反向操作按本轮 Storyboard 的实际时钟和三次缓出曲线接续。过期的排队任务和完成事件不能覆盖新方向。

[SettingsRowsFades](../../src/Momoka.Shell/Views/SettingsRowsFades.cs) 把全部透明度轨道交给同一块 Storyboard。仅切换 GPU 偏好不改变设置行的时长、缓动、裁切、位移或淡变数，也不中断已排队或正在运行的动画。切换档位或关闭系统动画时，收尾一次并恢复终态。布局或 Storyboard 启动失败时立即显示最终内容，记下失败阶段和错误码，下一次操作仍可重新播放。

## 在仓库根目录运行

```powershell
dotnet restore ./tests/Momoka.SettingsRowsMotionTests/Momoka.SettingsRowsMotionTests.csproj --configfile nuget.config -p:Configuration=Release
dotnet build ./tests/Momoka.SettingsRowsMotionTests/Momoka.SettingsRowsMotionTests.csproj -c Release --no-restore -m:1 -p:UseSharedCompilation=false
dotnet run --project ./tests/Momoka.SettingsRowsMotionTests/Momoka.SettingsRowsMotionTests.csproj -c Release --no-build --no-restore
```

[项目](Momoka.SettingsRowsMotionTests.csproj) 直接编译生产动效源码和[执行回执](../../src/Momoka.Shell/ShellNavigationProbe.SettingsRowsExecution.cs)。[行操作测试](Program.cs) 和[路径测试](ExecutionTests.cs) 通过可控时钟、视图及系统边界检查快速反向、父级隐藏、离树、恢复、旧回调、切档及故障清理。五条从属行的对照同时检查起止值、缓动、布局次数和半程读数。异常仅在测试边界注入，未覆盖真实设备故障。以本次运行打印的通过、失败和跳过数为准。

## 实屏和性能复验

[Shell 设置行探针](../../src/Momoka.Shell/ShellNavigationProbe.SettingsRowsJourney.cs) 提供两种互斥的取证方式。

- 用 `motion-rows` 驱动真实设置页，检查连续画面、相邻分组、裁切、键盘焦点和命中。检查 `lastPath`、`lastFallbackReason`、`lastOpacityCount` 和本轮时钟。`lastCompositionCount` 保留旧回执字段，当前设置行固定为零。`Next` 单列导航模式及原始四边结果，显式键盘焦点与窗口切回都须在同一底材上出现完整焦点框。真实 Tab 需另用实际键盘输入核验。
- 用 `performance-rows` 分开测量相同操作的开销。先确认同档画面、时序与工作量一致，再结合配对测量和系统轨迹判断开销。早期五条透明度轨道采用独立合成的结果仅供原型比较。保留失败进程的原始回执，`errors` 为空时也要核对进程退出、探针判定和完整样本数。
