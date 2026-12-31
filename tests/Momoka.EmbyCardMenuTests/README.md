# Emby 封面「更多」菜单新增命令专项

本项目是 Emby 媒体卡片「更多」菜单新增命令的用户流程回归：从 `PosterCard` / 单集行的右键、悬停更多按钮与键盘菜单键进入，驱动真实 `MenuFlyout`（`ItemCommands.Show` → `ItemMenu.For` 装配 → 点击委托 → `ItemCommands.Invoke` → 真实动作与守卫），覆盖成功、失败、取消、卡片回收/改绑、来源退出、换默认与权限快照收紧。独立运行，不修改 `Momoka.Tests` / `Momoka.PageContractTests` 的公共 Program 或 csproj；已登记 `Momoka.sln` 与 `tools/regression-suites.json`，普通 Core 或页面契约运行不会自动执行它。

## 实际执行的源码与替代边界

- compile-link 实际 `ItemCommands.cs`、`ItemCommands.Queue.cs`、`ItemCommands.Requests.cs`、`ItemCommands.Root.cs`、`ItemCommands.Emby.cs`、`ItemCommands.MediaInfo.cs`、`CardItem.cs`（含 `CardItem.HomeLibraryCover.cs`）、`IShellActions.cs`、`PosterCache.cs`、`UiText.cs` 与英文资源，以及实际 Core（`ItemMenu`、`ItemMenu.Emby`、`EmbyClient`、`EmbySession`、`EmbySessionScope`、`ItemDetail`、`ItemBatchPlayback` 等）。
- 只替换 WinUI 值类型与点击事件分发（`MenuFlyout` / `MenuFlyoutItem` / `MenuFlyoutSubItem` / `MenuFlyoutSeparator` / `FrameworkElement` 等），以及与本专项无关的对话框命令（`MediaInfoDialog` 记录参数后立即返回）。`ItemCommands.Show` / `Build` / `Invoke` / `Rows` 与全部 Emby 命令处理均为生产源码。
- 所有 HTTP 进入内存 handler，记录每条请求的方法与路径；凭据保护器记录并拒绝任何调用。不登录、不探测真实服务器、不读配置/凭据/DPAPI、不启动原生播放器或窗口。
- 断言菜单行签名与 `ItemMenu.Allows` / `ItemMenu.Supports` 共用同一权限快照与条目，核对点击前权限收紧后的拒绝与重排。

因此本项目证明实际控制流、菜单装配/点击一致性、竞态取消与失败提示，**不证明 WinUI 像素、实际指针/键盘投递、弹窗真实渲染、真实 Emby 服务器的 `Collections/{id}/Missing` 返回或真实策略字段**。后两类由匿名离线探针分区 `emby-card-menu` 与真实服务器补足。

## 离线命令

~~~powershell
& '<当前树绝对路径>\.dotnet\dotnet.exe' run --project tests/Momoka.EmbyCardMenuTests/Momoka.EmbyCardMenuTests.csproj -c Release
~~~

或经统一回归入口：

~~~powershell
& '<当前树绝对路径>\tools\run-regressions.ps1' -Suite Momoka.EmbyCardMenuTests
~~~

## 覆盖用例（32 项）

- 菜单入口与装配：右键电影卡片弹出真实菜单且逐行与 Core 一致；键盘菜单键与悬停更多打开同一张菜单且悬停锚在按钮上；单集和影视库卡片没有连播或空组。合集、播放列表、收藏和观看标记同组，「多选」紧随其后单独成组，点击仍进入多选；「从这里播放」只在卡片属于当前列表时出现；`PlayFromHere` 按引用或身份定位，不在列表返回 `null`；菜单关闭后旧行点击不再执行；打开后权限快照收紧时旧行点击被拒且菜单重排。
- 多选资格变化。直播媒体库仅剩「打开」和「多选」时，核对分隔线和多选行的标识。打开后失去资格时，点击旧行无效，重排会隐藏入口。恢复资格后可以重新选择，关闭菜单后旧行失效，整个过程没有 HTTP 请求。
- 从头播放：零起点选择起播、剧集带集列表；起播失败提示；来源退出后不执行。
- 从这里播放：按列表顺序从点击卡起收成队列；列表在菜单打开后变化提示无法播放；收集容器子项失败提示；收集期间卡片改绑或来源退出时迟到子项不播；起播失败提示。
- 播放器队列：「下一项播放」与「追加到队尾」分别入队。
- 打开所属季：单集读取季条目并跳转；失败提示；响应前来源退出不跳转。
- 合集遗漏项：请求 `Collections/{id}/Missing` 并把清单交给外壳；响应前卡片改绑或来源退出时迟到清单丢弃；失败提示；旧服务器（< 4.10.3.0）不摆「查看遗漏项」。
- 媒体信息：按需读 `MediaSources,Path,Tags` 并弹出信息表；响应前卡片改绑或来源退出不弹窗；失败提示且取不到 `XamlRoot` 不发请求；正常换默认不撤销原卡来源，仍读原账号。
- 单集行：悬停更多与右键同样驱动菜单动作。
