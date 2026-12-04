# 本地媒体库页面离线契约

编译链接实际 LocalLibraryViewModel、LocalLibraryGroup、PageViewModel 和 LocalLibraryArtwork，使用与Shell相同的MVVM生成器。协调器、WinUI值类型与图片解码是受控边界；Core配置与条目模型使用实际源代码。

链接生产 `LocalLibraryPage.xaml.cs` 与 `IShellContent`，检查工具栏居中换行、按需重试，以及刷新和源目录按钮已经移除。受控 SynchronizationContext 覆盖重复刷新、离页或移除及迟到失败。本机作品的打开所在文件夹仍核对当前条目和实际目录，单集菜单中的元数据补全只处理选中集。实际控件交互另由 `local-media` 实窗探针覆盖。

验证当前库过滤、稳定作品集合与卡复用、通知排队后换库或离页、属性通知内重入、加载状态通知内取消及缺失目录不交给会创建目录的launcher。另运行首页导航与XAML源码接线契约，以及本机海报路径、12MiB读取上限和取消的实际临时文件测试。

本地作品移出专项执行真实页面 VM 的确认与取消边界：剧集确认时带上同一作品全部已入库集数；确认后刷新本地索引，取消不调用移出服务，执行失败会显示错误且保留作品。Core 文件专项另验证视频与元数据保留、重载后的防重记录和索引保存失败回滚。

不读取用户设置或媒体，不启动WinUI窗口、Explorer或播放器，不连接服务器。该夹具不能证明真实布局、图片解码、输入、滚动、Frame返回前进或外部文件夹打开结果。

```powershell
& "$HOME/.dotnet/dotnet.exe" run --project tests/Momoka.LocalLibraryPageTests/Momoka.LocalLibraryPageTests.csproj -c Release
```
