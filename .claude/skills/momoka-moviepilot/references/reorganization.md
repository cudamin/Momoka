# 历史记录、预览与重新整理

## 找的是哪一份文件

Emby 的 `Path` 常是 MoviePilot 已整理后的目标，甚至是软链接。不要直接把它当新下载源提交。

1. 通过 `history/transfer` 的片名/文件名查询分页收齐候选，读取 `id/src/dest/src_fileitem/dest_fileitem/mode/status`。
2. 精确匹配 Emby 当前路径，原目标匹配优先于后续记录的源路径匹配。多个候选需要明确选择；零候选不能退而整理父目录。
3. 提交原记录的 `logid` 或支持的 `logids`。已成功移动的记录从原目标重新整理，其余通常从原源重新整理；以该版本服务端实现为准。
4. 预览前确认服务端可见的具体 FileItem。只按文件清单处理；目录、缺文件或批量截断不应悄悄扩大/缩小用户范围。

`from_history` 表示**复用旧识别结果**，不是“从原记录找文件”。打开它可能把用户手填的新媒体编号、季号、集号覆盖回旧值。修改季集应保留 `logid`，关闭 `from_history`。

## 目录配置是整体

`transfer/manual/target-path` 不只返回路径，还可能返回：

- `target_storage`、`target_path`、`transfer_type`；
- `scrape`；
- `library_type_folder`、`library_category_folder`。

路径正确但漏掉类型分类，仍可能把电视剧放到 Emby 库扫描范围外。默认值来自匹配结果，不能一律写 false。更换目录后，应重新核对这组配置。

MoviePilot v3.3.0 后端固定提交 `39e6617a975078f17c1ab649cc6afdd6235f9e72` 的
`app/api/endpoints/storage.py`、`app/application/storage.py`、`app/api/endpoints/transfer.py` 提供
存储实例 `id/name/type` 与按实例的目录匹配。前端 v3.3.1 固定提交
`df34668939d4b65050c7e1ed7dcc24ca0f76afa7` 的 `src/utils/storage.ts` 和
`src/components/dialog/ReorganizeDialog.vue` 先匹配精确 ID，再按配置顺序解析旧类型别名。
没有 ID 的旧服务器继续使用类型引用。按实例和目录路径组合选择，手填跨多个实例的同一目录时须先选存储。
预览和最终提交沿用同一实例引用。新版预览的 `source_storage` 和 `source_item.storage` 用于核对本地源，
有矛盾则不能确认。旧响应可缺这两个字段。自动路径的匹配结果供选择和参考，预览响应没有目标存储字段，
需要固定实例和目录时使用「使用匹配路径」或从表单明确选择。

## 不可跳过的提交边界

- `preview:true` 只出预览；预览成功不等于实际已整理。请求体与对应版本必须能证明这是只读操作。
- v3.3.8 后端 `b1608bb8` 的 `transferhistory.py` 按记录恢复分段，缺失字段可能沿用输入。`from_history` 必须排除手填的 `episode_part` 和季集规则，保留用户草稿供关闭开关后使用。
- 所有选择文件都必须出现在预览中，源和目标明确，无失败才允许确认。仅 `success:true` 或“有一行绿色”不足以提交一批文件。
- 逐项状态按结构化字段显示。外部自由文本不进入提示、异常和日志。路径存在链接、认证信息等无法完整展示的内容时隐藏该项；无法核对本次源、目标或可能清理的旧目标时禁止提交。正常本地路径和云端对象键保留原拼写供确认。
- 修改表单任意字段、新选择记录、连接/账号变化均使旧预览失效；异步回话核对发起时的版本，避免新表单套上旧预览。
- `reorganize` 可能清理匹配的成功历史和旧目标；`skip_success` 与它的优先级要查版本。即使 `reorganize:false`，按 logid 重整也可能清理原目标，不能把关掉开关当作无副作用。
- 检查其他软链接是否以旧目标为源：按旧目标路径查询完整历史，不能只按原片名查；同一批次内存在这种依赖也先停。提交前重核原历史快照，包括 FileItem 的存储、类型、路径及复用的媒体身份，路径字符串相同不代表仍是同一个文件。客户端重核无法代替服务端原子提交，检查与执行之间仍有竞态。
- Fixed upstream `48874bc` resolves cleanup history again from the actual source storage/path during execution; the selected `logid` alone does not bound deletion. Before preview and again before submission, read the complete source-path history and reject unconfirmed or ambiguous cleanup candidates, including a successful move target reused as another source. Do not enlarge the user's confirmation to unrelated histories. Raw history paths and FileItem identity must agree. The server exposes no conditional cleanup snapshot, so this client preflight is not atomic and background queue execution retains a larger race window.
- For deletion, the history end proving ownership of the current local library file must also be a local file with the matching path, even when only the other end is deleted. Valid destination matches precede source fallback; deleting destination/all requires destination ownership. Softlink dependency checks compare storage and path together; explicit different storages are different files, while contradictory or unavailable identity remains blocked. Retain protection for one local source referenced by different local/cloud destinations.
- 清理一个链接可能让未点名的另一个链接失效；不自动级联重整、删除或修复。
- 确认必须列明实际源、目标、方式、清理/覆盖影响。同一个 WinUI XamlRoot 不能同时显示两张 ContentDialog；用同窗确认或正确结束前一弹窗，不能把弹框异常吞成“用户取消”。
- AniBT uses `PrepareForConfirmationAsync` to collect the complete read-only batch and return a sealed confirmation token. Automatically show its actual MoviePilot source/target/method/old-history effects or final Emby movie/whole-series target and candidate after loading or changing a result; the single Reorganize click confirms and submits it. Do not add a separate preview click. Submit consumes that token without replacing it with a new search/preview; changed choices, cancellation and connection loss invalidate it. Without an original history, normalized exact title plus the existing year policy is required; unrelated/substring/year-mismatched first results never authorize Apply. [Actual-source confirmation tests](../../../../tests/Momoka.AniBtConfirmationTests/README.md) cover the sealed plan and inline dialog, not real pixels or shared-server mutations.
- Reusing a main-series TMDB identity requires a television plan and verified source/ID/type details for both the Bangumi candidate and TMDB series. Match the library title and verified candidate aliases independently against the TMDB series; source titles alone cannot authorize replacement. History may supply a missing ID only when every selected file has an exact associated television history with the same TMDB primary identity. Insufficient evidence retains Bangumi; explicit identity/type conflicts reject the plan before preview or write. Preserve current season/episode numbers and batch-cache details. `AniBtEnabled` hides the entries without clearing connection or duplicate-submission state.
- 提交中锁住再次提交，拿不到明确回执不自动再发一次。只有鉴权在副作用前明确拒绝时，才可按客户端契约重登一次；超时不证明服务器没做。
- 预览使用文件集合和回执快照并只消费一次；实际发出过的历史/文件在本进程内不能靠重新预览绕过防重。accepted、部分成功和不明回执后保留逐项结果，先去 MoviePilot 核对。当前没有自动核对后解锁的流程，不能把重启客户端当成安全重试证明。

## 如何判断成功

- `accepted`：已接收，尚未完成。
- `completed`：对应文件完成。按预览与逐文件回执核对源、明确返回的存储及目标文件（`target`，目录为 `target_dir`），仅返回目标时必须唯一。乱序不影响核对，缺失、矛盾、重复、无效或多余的行不得确认整批成功。
- `failed/retry_wait/manual_review/skipped` 各自如实显示；部分成功保留逐文件回执，不能把整批重新发出。
- 若老版本只返回空成功信封，报告“服务器已接收，完成状态待确认”，不能伪造 completed。
- 核对整理历史新记录及目标文件；源文件保留与否要符合所选整理方式。AniBT 在用户 2026-10-29 要求后统一对一批中唯一明确 `completed` 且目标有效的文件请求一次媒体库重扫，复制／硬链接／软链接／原路径重整同样覆盖；`accepted`／`skipped`／矛盾回执仍不触发，身份改变不能向旧库重扫。目标存储不同，即使路径字符串相同也不能当旧目标未变；非本地对象路径只要求非空，不套本地绝对路径规则。扫描只说已请求，收录／移除由服务器决定；失败保留已完成整理与手动恢复，不能据此解除重整防重。真实刷新仍须按授权范围，不把离线回归当真实全库重扫授权。
- Emby 可能在刷新后重新命名条目，旧 ID 也可能失效；以季集、路径和媒体身份验证，不只对标题。没有播放就不能报告播放通过。

## 夹具优先覆盖

软链接再次作为源的历史链；移动与复制/链接的源选择；多候选；分页未收齐；主身份跨来源冲突；任一文件预览缺失；修改字段后旧回话；换服务器但相同 logid；依赖旧目标的其他记录；部分成功与请求结果不明。
