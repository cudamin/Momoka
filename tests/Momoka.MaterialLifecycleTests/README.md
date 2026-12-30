# WinUI 材质生命周期

设置卡片下拉另链接生产 `ComboBoxPopupChrome` 与 `SettingsCardPopupMaterial`：模拟 WinUI 属性／可视树边界，覆盖宿主 Base／BaseAlt、卡片与画布一次合成、透明关闭、连接失败后重开、高对比度资源切换、同一 Popup 换边框、卸载恢复原内容和订阅释放。底材目标为原生边框内的 `SystemBackdropElement`，不在 Popup 上重复挂接，不改原生 `ThemeShadow` 或 Z。这里只证明控制流，真实设置窗和页内设置的像素见 `selection-hosts`，不能拿模拟高对比度充当系统实测。

完整编译链接生产 `IslandMicaBackdrop`、`HostWindow.Backdrop`、`DetailMenuBackdrop`、`DetailMenuSurface`。WinUI/控制器、窗口目标与主题值为匿名边界；同引用赋值不会重连，默认配置按 target 独立登记。

覆盖不支持、构造/属性/配置/连接失败、false 回执、部分连接后的失败清理、状态读取失败、同值重试、宿主激活快照、系统 Fallback 与连接结果的区别、主/子菜单主题更新和独立释放，以及真实附加属性 Loaded/Unloaded/替换/禁用的控制流。每项结束核对主题订阅归零；Dispose 抛异常只证明释放被尝试及登记清理，不证明 native 资源已释放。

运行 `tools/run-regressions.ps1 -Suite Momoka.MaterialLifecycleTests`。真实系统状态、菜单像素和窗口行为另由匿名 `--probe-shell --probe-section materials` / `InspectDetailMenu` 验证。此项目不创建 HWND、不读取保存账号、不启动播放，不把模拟高对比度称为系统实测。
