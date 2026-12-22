# 音乐库歌曲乱序

## Sub-features

- `music-library-reopen` 自动乱序默认开启，从侧栏重新进入同一音乐库，首曲改变，歌曲集合不变。
- `music-library-toggle` 关闭时恢复原序并记住选择，窄窗重新开启后立即打乱。
- `music-library-refresh` 刷新、切换分区再切回、清空搜索后恢复本次顺序。
- `music-library-more` 追加下一页，首屏歌曲保持原位，列表末尾无重复和遗漏。

## How to get to it (user POV)

从侧栏或主页打开音乐库，确认当前选中「歌曲」且搜索框为空。见[音乐库页面](../../../../src/Momoka.Shell/Views/MusicLibraryPage.xaml)和[侧栏操作流程](../../../../src/Momoka.Shell/ShellNavigationProbe.Music.cs)。

## Driving it with Computer Use

Preconditions:

- 使用已准备好的匿名音乐库。检查台的媒体库搜索种子没有音乐侧栏。可复跑的自动入口为带探针程序的 `music-layout` 分区，操作与截图见[音乐媒体库](../../../../docs/音乐媒体库.md#本批验证)。
- 交互检查时用当前控件树定位歌曲列表，记录总数和首屏歌名。点主页后再次从侧栏进入，核对首曲和集合，保存两次画面。
- 关闭 AccessibleName: `自动乱序`，确认列表恢复原序，重新进库后开关仍关闭。缩窄窗口，从标题下方重新打开开关，再次进库核对首曲变化。检查 `music-library-off-reopen-render.png` 与 `music-library-on-narrow-render.png`。
- 点 AccessibleName: `刷新音乐`，再依次选择专辑和 AccessibleName: `歌曲`。提交搜索后清空并再次提交，每次核对原首屏顺序。
- 超过 80 首时滚到表尾，调用 AutomationId: `MusicTrackLoadMore`，核对列表追加且原有歌曲不移位。

## Gotchas

- 匿名侧栏流程使用 12 首不同歌名，覆盖重新进入、开关写入与回读、刷新、分区和搜索。短页、大库、取消和队列补齐由 [MusicPagingTests](../../../../tests/Momoka.MusicViewModelTests/MusicPagingTests.cs) 与[离线播放测试](../../../../tests/Momoka.MusicViewModelTests/Program.cs) 覆盖。主页入口和真实服务须分别取证。
- 空库和单曲库无法更换首曲。无需点击歌曲或开启随机播放。
