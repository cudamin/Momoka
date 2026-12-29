# 花絮与特典回归

2026-12-29 用户令「去掉花絮与特典按钮」：详情宽窄两个操作区不再提供花絮与特典入口，详情不再预读附加内容，也没有原生花絮菜单探针或 `InspectDetailExtras` 自检项。Core 的附加内容协议与过滤规则保留，供 `extras-fixture` 继续覆盖。

`extras-fixture` 执行实际 Core 规则与 `EmbyClient.GetSpecialFeaturesAsync`，覆盖 Emby 4.10.1 的视频前提、Jellyfin 的数量前提、各自路由与鉴权、裸数组、无效编号、取消、错误及可播放过滤。HTTP 仅到 `.invalid` 内存传输，不使用真实服务器。

先编译本树 Release/x64 Tests/Core，再运行：

```powershell
& "$env:USERPROFILE\.dotnet\dotnet.exe" build tests/Momoka.Tests/Momoka.Tests.csproj -c Release -p:Platform=x64 -m:1
& "$env:USERPROFILE\.dotnet\dotnet.exe" tests/Momoka.Tests/bin/x64/Release/net10.0/Momoka.Tests.dll extras-fixture
```

`Momoka.DetailImageArrivalTests` 和 `Momoka.SubtitleDialogTests` 逐字提取的详情生命周期里留有历史上无作用的 `ResetExtras()` 外部 partial 边界；不删改提取正文，运行这两项可确认既有图片/字幕调用覆盖不断线。

多段正片 AdditionalParts 没有实现，本说明不对它做实现评估。以上均不证明真实服务器或播放管线运行结果。
