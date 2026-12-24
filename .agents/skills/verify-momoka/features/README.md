# Momoka 离线操作地图

先按[启动与预检](../SKILL.md#launch)准备本树开发件。每次命令从新的匿名环境开始，检查台提供页面、样本和模拟服务响应。保持主屏可见，一次只运行一项。

| 功能 | 检查台 AutomationId | 操作后核对 |
| --- | --- | --- |
| [合集移除](collections.md) | `InspectLibraryCollections` | 菜单随权限变化，成员从 2 变 1，媒体仍有 2 部 |
| [花絮与特典](extras.md) | `InspectDetailExtras` | 菜单过滤、独立选片、失败恢复和取消 |
| [音乐分页](music.md) | `InspectMusicPaging` | 追加到末项，失败后保留首屏并能重试 |

每条命令驱动整项，按子功能逐条核对[证据](../SKILL.md#evidence)。记录实际走过的入口与缺口。若样本不满足前提，保留报告，在对应 Gotchas 写明缺什么并记失败。新入口补进对应功能页，同步脚本和回归用例。发布件的展示场景见[实跑取证地图](../../momoka-runtime-proof/features/README.md)。
