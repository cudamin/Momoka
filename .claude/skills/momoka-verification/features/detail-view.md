# 剧集与单集详情查看

用户打开媒体详情后，应看到对应标题、季集和文件信息；展开操作菜单后可取消而不改变媒体。此地图只覆盖查看与取消，播放和服务器写入另按项目授权验证。

## Sub-features

- `detail-series` 查看剧集标题及季集区域。
- `detail-episode` 查看单集标题与文件区域。
- `detail-menu-cancel` 打开「更多」菜单后使用 Escape 取消，留在原详情。
- `detail-return` 从正常媒体入口进入并返回原列表，保留原查询或滚动位置。
- `mp-subscription-detail` 核对入库提示与封面位置，关闭选季后立即重开，检查搜索资源和更多菜单。

## How to get to it (user POV)

- 普通使用从媒体库、搜索结果或主页的明确详情操作进入；不得点击海报本体或卡片中央来试探是否起播。
- 匿名剧集种子：检查台选择「剧集详情」，AutomationId: `InspectDetail`。
- 匿名单集种子：检查台选择「单集文件」，AutomationId: `InspectFile`。两者定义在[检查台](../../../../src/Momoka.Shell/ShellNavigationProbe.Inspect.cs)。
- 正式详情操作按钮 AccessibleName: `更多`，见 [DetailPage](../../../../src/Momoka.Shell/Views/DetailPage.xaml)。
- MoviePilot 订阅详情从订阅列表的详情入口进入。匿名检查台的「MP 订阅详情」使用 AutomationId: `InspectMoviePilotDetail`，通过[匿名服务](../../../../src/Momoka.Shell/ShellNavigationProbe.MoviePilotJourney.cs)打开「漫长的旅途」第一季。[订阅详情](../../../../src/Momoka.Shell/Views/MoviePilotSubscriptionPage.xaml)的菜单入口为 AccessibleName: `搜索资源` 和 AccessibleName: `更多`。

## Driving it with Computer Use

Preconditions:

- 主技能 Launch 和 Doctor 成功，能够定位本次要验证的检查台入口。
- 准备记录标题和季集区域，禁止进入播放、预告、已看、收藏、编辑或删除操作。

- **剧集。** 用当前索引点击 `InspectDetail`，刷新并等待正文稳定。要求显示剧集详情而非搜索页；初始种子名为「离线示例 · 媒体导航与封面管理」，详情读取后标题可能使用夹具正式值「离线测试剧集」，以当前正式数据和季集区域一起判定。记录实际标题，不能只用检查台按钮存在当通过。
- **菜单取消。** 在详情局部树中找到唯一的「更多」按钮，点击并刷新，保存菜单确实出现的树和截图；执行 `sky.press_key({window: targetWindow, key: "Escape"})` 并刷新。要求菜单消失、原详情标题和季集区域仍在。
- **单集。** 使用新观察定位 `InspectFile` 并点击，刷新；要求出现「离线单集 a」对应的单集详情及可用的文件信息状态。若夹具无媒体源导致文件区域为空，记录所缺前提，不把空区域当作已验证的多版本或音轨选择。
- **返回。** 另用带真实导航历史的匿名流程从明确详情操作进入，之后触发实际返回按钮或 `Alt+Left`，核对原列表词、标签及滚动状态。局部种子直接挂页，没有可供断言的 Shell 历史，因此本地图种子不满足此子功能。
- **MoviePilot 订阅详情。** 选择「MP 订阅详情」，等页面显示「漫长的旅途」，检查封面右侧的入库徽标。打开订阅选季，先点右上角关闭，再重开点底部取消。两次均应留在原页，其他按钮持续可用。打开「搜索资源」核对标题、IMDb 和「搜索字幕」，选择「搜索字幕」后取消选站。再点操作排末尾的横三点，核对管理菜单可关闭。记录打开和关闭时的页面。

## Gotchas

- 「MP 订阅操作」从搜索页开始。「MP 订阅详情」直接打开详情，收起检查台其他按钮并保留「结束检查」。两者的媒体库都没有可播放条目。使用 `moviepilot-subscription-detail` 匿名分区检查封面在左，右侧徽标与封面顶边对齐，播放键与封面底边对齐，以及取消时是否短暂刷新。另用 `moviepilot` 分区核对零入库和字幕结果。不要将程序内探针记为人工输入或真实播放。
- 匿名 `Series()` 与 `Episode()` 只提供基本数据，详细元数据、多音轨、多版本、长简介和预告未必具备。缺失前提应报告未验证。
- 查看菜单与取消没有验证任何写入。任何真实媒体播放或服务器写入仍需相应当次授权。
- 「更多」可能在不同版式出现多个实例；从当前可见详情区域和实际控件角色确认唯一目标，不能复用其他页面的索引。
- 初始传入标题与异步读取后的正式标题可能不同，先等待正文完成，保存实际状态，避免把中间帧当最终证明。
