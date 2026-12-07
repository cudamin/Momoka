# 独占弹幕面板宿主专项

编译链接当前 `PlayerViewModel.DanmakuPanel.cs` 全文，从真实 JSON 动作入口验证视频内面板的打开、偏好修改、来源搜索、结果选择、失败恢复与身份失效。播放命令、字体扫描、偏好保存和弹幕服务是进程内可控边界，不创建窗口、不联网、不读取真实设置。

```powershell
& "$HOME/.dotnet/dotnet.exe" restore ./tests/Momoka.DanmakuPanelTests/Momoka.DanmakuPanelTests.csproj --configfile ./nuget.config
& "$HOME/.dotnet/dotnet.exe" build ./tests/Momoka.DanmakuPanelTests/Momoka.DanmakuPanelTests.csproj -c Release --no-restore
& "$HOME/.dotnet/dotnet.exe" run --project ./tests/Momoka.DanmakuPanelTests/Momoka.DanmakuPanelTests.csproj -c Release --no-build --no-restore
```

该专项证明宿主消息与所有权契约；Lua 菜单真实输入由 `tools/test-uosc.py` 覆盖，真实视频窗口的视觉、指针和 DPI 验收另行记录。
