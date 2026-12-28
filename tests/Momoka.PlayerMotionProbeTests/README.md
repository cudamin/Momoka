# PlayerMotionProbe 最终全屏阶段离线回归

此夹具原样编译当前 `PlayerMotionProbe.cs` 的“加载页直接进入全屏再退出”整段调用，以及其真实 `Write`、`Require`、`Until`。构建时若首尾边界缺失或不唯一立即失败，运行时核对编译来源路径与 SHA-256；不是另写一个动效判据。

只替代 PlayerPage 的现有状态/完成任务、HostWindow 窗口读数、取样计时器与日志端点，均由测试控制回调顺序。不创建 UI、加载 native、播放本地/真实媒体、移动鼠标、登录或读取真实设置/凭据。

覆盖已完成同步路径、超过旧 500ms 才到达的同一完成序列（旧源红、新源绿）、窗口/pose/合成交接不同完成顺序、入口未开始、完成后仍未全屏或残留变换、延迟退场、原浏览矩形恢复、取消/异常/两条有界超时失败。等待不以 Identity 为条件；完成后错误姿势仍必须被原断言拒绝。

## 当前源

在此工作树根用本机 SDK 10.0.400 串行运行；默认本地包缓存缺包时停止，不升级或下载替代包：

```powershell
$dotnet = "$HOME/.dotnet/dotnet.exe"
$project = './tests/Momoka.PlayerMotionProbeTests/Momoka.PlayerMotionProbeTests.csproj'
& $dotnet restore $project --source "$HOME/.nuget/packages" --disable-parallel -m:1 -p:BuildInParallel=false -p:NuGetAudit=false
& $dotnet build $project -c Release --no-restore -m:1 -p:BuildInParallel=false -p:UseSharedCompilation=false -p:MSBuildNodeReuse=false
& $dotnet run --project $project -c Release --no-build --no-restore -- (Get-Location).Path
```

`MotionProbeSource` 可显式指向保存于本树 artifacts 的旧提交源，另用独立 `IntermediateOutputPath` / `OutputPath` 构建后传 `pre-fix-control <本树绝对根>`。这个模式要求原进场断言确实失败，用于红对照；当前修复源不能靠它声明通过。不要用旧程序集代替 current-source 回归。

## 运行覆盖缺口

离线夹具只验证给定次序和观测逻辑。用同一工作树的带探针验证件，按[隔离缩放像素回归](../../docs/开发与验证.md#隔离缩放像素回归)生成本地六色彩条及同名首帧，独立运行 `--probe-player-motion <本地彩条> --screen=-2`。按本次进程号找到对应日志，核实主屏、完成信号、自动全屏、停止与退出码。真实 WinUI 帧、原生窗口、任务栏、交换链和关闭行为须另看本轮实屏及运行证据。

## R18 停止交接

[夹具](Program.cs)提取 `ObserveStopHandoffAsync`，在 `PrepareStopAsync` 返回后读新客户区，等 `ExitFade` 完成。覆盖有效矩形、仅原客户区、黄蓝交界抖动、越界、零样本、外进程、错误类名、矩形读取失败和停止异常传播。用例总数按本次运行器汇总读取。

窗口模式须改铺到新客户区并淡出。全屏模式直接收起，按末次矩形和黄、蓝两区的亮度分别判定，不以时长判定。交界读数须有效，变化只作诊断。采样与两种判据见[开发与验证的 R18 表](../../docs/开发与验证.md#隔离缩放像素回归)。
