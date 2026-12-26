# 音乐列表与随机播放

## Sub-features

- `music-library-reopen` 同一曲库重进、切回歌曲、清空搜索或从专辑返回后，曲目完整且顺序一致。
- `music-library-retry` 首屏读取失败时只在错误栏提供重试，成功后收起。
- `music-library-more` 加载更多时在表尾追加，失败重试保留已有歌曲和顺序。
- `music-playback-shuffle` 底栏和播放页共用随机播放开关，本机保存开关状态，歌曲列表保持原序。

## How to get to it (user POV)

从侧栏进入[音乐库](../../../../src/Momoka.Shell/Views/MusicLibraryPage.xaml)，选择「歌曲」。点歌后可从[底栏](../../../../src/Momoka.Shell/Views/MusicPlayerBar.xaml)切换随机播放，也可以点歌名进入[播放页](../../../../src/Momoka.Shell/Views/MusicPlayerPage.xaml)操作。

## Driving it with Computer Use

Preconditions:

使用带匿名数据的音乐库和受控音频后端。检查台的通用媒体库搜索样例没有音乐侧栏。用于复跑的主屏命令见[音乐媒体库](../../../../docs/音乐媒体库.md#本批验证)，其中 `page-tabs` 运行[侧栏与列表流程](../../../../src/Momoka.Shell/ShellNavigationProbe.Music.cs)，`music-controls` 运行[播放模式流程](../../../../src/Momoka.Shell/ShellNavigationProbe.MusicModes.cs)。手动操作时每次从当前控件树定位目标。

1. 记录首屏歌名和顺序。点主页，再从侧栏打开同一音乐库。核对数量和顺序一致，工具栏只有数量和搜索框。检查 `music-library-first-screen.png`、`music-library-reopen-screen.png` 与 `music-library-narrow-screen.png`，窄窗换行后每行应居中。
2. 选择「专辑」再切回 AccessibleName: `歌曲`。在 AccessibleName: `搜索音乐` 中提交首曲歌名，核对唯一匹配项。清空搜索并提交，核对原顺序。进入专辑时标题变为专辑名，分区栏收起，返回后恢复库名和歌曲分区。
3. 匿名服务模拟首屏失败时，检查 `music-library-error-screen.png`，列表应为空。服务恢复后点击错误栏里的 AccessibleName: `重试`，核对 `music-library-retried-screen.png` 中列表恢复且错误栏消失。另用超过 80 首的样例，点击 AutomationId: `MusicTrackLoadMore`，验证追加和续页失败重试。
4. 使用双曲播放样例，在播放页打开再关闭 AccessibleName: `随机播放`，核对底栏选中状态同步。切到单曲循环后重新开启随机，确认自然结束能换到另一曲。关闭随机并收起播放页，从底栏分别开启和关闭随机，检查 `music-shuffle-on-screen.png` 与 `music-shuffle-off-screen.png`。
5. 核对 `music-playback-modes.json` 中 `workflowCompleted` 为真。对 `page` 和 `bar` 两个入口，打开、关闭各有记录。报告里的 `savedShuffle` 来自重读同一匿名设置文件，`restoredShuffle` 来自新建的播放器，两者都应与操作后的状态一致。

## Gotchas

- 侧栏样例只有 12 首歌。短页、大库、续页失败重试、取消和队列补齐由 [MusicPagingTests](../../../../tests/Momoka.MusicViewModelTests/MusicPagingTests.cs) 与[离线播放测试](../../../../tests/Momoka.MusicViewModelTests/Program.cs) 覆盖。宽度不足 760 DIP 时底栏收起随机按钮，可从底栏队列或播放页操作。
- 新安装和旧版列表设置都默认顺序播放。用[设置测试](../../../../tests/Momoka.Tests/SettingsTests.cs)核对偏好导出、导入和恢复默认均保留本机选择。匿名文件重读覆盖播放器重新初始化，进程重启、真实服务器和真实音频播放需分别取证。
