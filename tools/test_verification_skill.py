"""Validate the maintained Momoka verification recipe, not product runtime behavior.

Run: py tools/test_verification_skill.py
Checks the real skill/map and mutation counterexamples without launching the application.
"""
from __future__ import annotations

import json
import re
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
SKILL = ROOT / ".claude/skills/momoka-verification/SKILL.md"
FEATURES = SKILL.parent / "features"
HEADINGS = [
    "Sub-features",
    "How to get to it (user POV)",
    "Driving it with Computer Use",
    "Gotchas",
]
LINK = re.compile(r"!?\[[^\]]*\]\(([^)#]+)(?:#[^)]*)?\)")
HANDLE = re.compile(r"(?:AutomationId|AccessibleName):\s*`([^`]+)`")


def read(path: Path) -> str:
    return path.read_text(encoding="utf-8-sig")


def validate_feature(path: Path, content: str) -> list[str]:
    """Reject an unusable recipe and resolve its documented controls against its sources."""
    issues = []
    if re.findall(r"^## (.+)$", content, re.MULTILINE) != HEADINGS:
        issues.append("four ordered feature sections are required")
    if not re.search(r"^## Driving it with Computer Use\s+Preconditions:", content, re.MULTILINE):
        issues.append("drive preconditions are required")
    if len(re.findall(r"^- `[^`]+`", content, re.MULTILINE)) < 3:
        issues.append("feature cases need stable IDs")
    if re.search(r"element_index\s*:\s*\d+", content):
        issues.append("UI indexes must come from the current observation")

    sources = []
    for link in LINK.findall(content):
        if "://" in link or link.startswith("mailto:"):
            continue
        target = (path.parent / link).resolve()
        if not target.is_file():
            issues.append(f"missing link: {link}")
        elif target.suffix in (".cs", ".xaml"):
            sources.append(read(target))
    if not sources:
        issues.append("the recipe must link its control source")
    source = "\n".join(sources)
    handles = HANDLE.findall(content)
    if not handles:
        issues.append("the recipe needs at least one stable control handle")
    for handle in handles:
        # These recipes document literal ID/name values. Resolving the string in the linked
        # current source detects renamed or invented handles without asserting UI availability.
        if f'"{handle}"' not in source:
            issues.append(f"unknown control handle: {handle}")
    return issues


def motion_doc_issues(recipe: str, privacy: str) -> list[str]:
    """Separate the independent switch from legacy fixture values and hardware evidence."""
    entry, _, rest = recipe.partition("## Driving it with Computer Use")
    drive, _, limits = rest.partition("## Gotchas")
    route = next((line for line in limits.splitlines() if "**十二种组合。**" in line), "")
    groups = re.findall(r"GPU 旧值(开|关)时走「([^」]+)」", route)
    issues = []
    if groups != [(gpu, "精简 → 关闭 → 完整") for gpu in ("开", "关")]:
        issues.append("missing animation combination")
    if "GPU 动画加速" in HANDLE.findall(recipe) or "拨动旧 GPU 开关" in drive:
        issues.append("retired GPU control")

    zh, _, en = privacy.partition("# Momoka Privacy Policy")
    zh = next((p for p in zh.split("\n\n") if p.startswith("**界面动画。**")), "")
    en = next((p for p in en.split("\n\n") if p.startswith("**UI animations.**")), "")
    for section, pattern, issue in (
        (entry, r"匿名新装.*完整.*GPU 字段缺省.*按关读取.*新独立开关.*新装和旧版升级后默认关闭.*用户主动开启", "initial and legacy values"),
        (drive, r"搜索「UI 动画」.*回车.*焦点.*下拉框.*三个档位.*旧名称「GPU 动画加速」.*均不应出现.*GPU acceleration for animations",
         "search old names in all modes"),
        (drive, r"方向键和回车.*精简.*关闭.*完整.*切到其他分类.*返回.*关闭.*重开", "visible level controls"),
        (drive, r"完整档搜索「UI 动画 GPU 硬件加速」.*焦点.*默认应为关闭.*空格开启.*立即保存.*精简和关闭.*一起隐藏.*切回完整仍为开启.*重开.*保留值",
         "independent switch controls"),
        (drive, r"完整档按 Tab.*UI 动画 GPU 硬件加速.*封面文字对齐.*Shift\+Tab.*精简和关闭档.*直接.*没有加速控件、说明或空隙", "focus in all modes"),
        (drive, r"右上角显示.*艺术图.*详情页自动播放.*背景图/预告.*淡入.*换档.*关窗.*重开", "interrupt a real row"),
        (route, r"motion-preferences.*匿名旧值.*UIA Toggle.*新独立开关.*开、关.*UIA.*gpuSource=anonymous-fixture.*levelSource=UIA\.SelectionItem"
                r".*accelerationRequested.*十二组.*仅完整档.*gpuVisible=true.*精简和关闭.*gpuVisible=false.*不计作用户操作", "fixture and UIA inputs"),
        (limits, r"严格读回.*GPU 旧值应保持不变.*新独立开关值与控件一致.*新进程.*十二组匿名快照.*启动.*gpuSource=anonymous-snapshot.*英文控件.*accelerationRequested.*重开.*不能",
         "restart evidence"),
        (limits, r"切档、导出和恢复备份.*缺省、显式关、显式开.*新独立偏好应保留", "preserve legacy values"),
        (limits, r"旧开关.*完整.*关闭.*有效新档优先.*新独立开关缺省或旧版升级后按关闭读取.*旧 GPU 值不能开启它.*严格导入.*自检.*零写入", "migration and invalid input"),
        (limits, r"全局恢复默认.*重置三项.*恢复当前外观.*保留三项", "reset scope"),
        (limits, r"首进程.*motion-preferences-reset\.json.*UIA 开启新独立开关.*精简.*GPU 旧值开.*14 改为 18.*恢复当前外观.*回到 14"
                 r".*先取消再确认.*None.*通知均为零.*主备文件字节及写入时间不变.*Primary.*三种通知各一次"
                 r".*三个偏好字段均缺省.*旧动画开关为真.*两组匿名身份保留.*成功提示.*重建后的完整档及关闭的新独立开关"
                 r".*reset-before-screen\.png.*reset-after-screen\.png.*只拍界面页", "reset dialog evidence"),
        (limits, r"Windows 禁用动画.*立即静止.*保留三项.*恢复.*不补播", "system override"),
        (limits, r"主屏实拍.*UIA.*读屏.*性能.*只改变新独立加速偏好.*旧 GPU 输入的负对照.*实际启动、完成与回退原因.*不能证明加速.*同画面 CPU 收益.*实际呈现.*硬件队列证据.*不能把此设置探针当作性能验收", "evidence limits"),
        (zh, r"UI 动画.*本机 .*settings\.json.*保存档位.*独立.*启动.*不发起网络请求", "local storage zh"),
        (en, r"UI animations.*saves the level.*independent GPU hardware acceleration for UI animations.*settings\.json.*this device.*startup.*no network requests", "local storage en"),
        (zh, r"新加速开关默认关闭.*仅完整档显示.*隐藏时保留你的选择.*不影响视频播放.*Windows 禁用动画.*GPU 动画兼容偏好值继续保留.*旧值没有界面入口.*不会开启新加速开关", "independent values zh"),
        (en, r"new acceleration switch defaults to off.*only in Full mode.*Hiding it preserves your choice.*does not affect video playback.*Windows.*without changing your choice.*GPU animation compatibility preference is retained without a visible legacy switch.*cannot enable the new switch",
         "independent values en"),
        (zh, r"偏好备份.*三项.*不含服务器、账号或凭据.*恢复默认设置", "backup and reset zh"),
        (en, r"preference backups.*all three.*exclude servers, accounts, and credentials.*Reset settings to defaults",
         "backup and reset en"),
    ):
        if not re.search(pattern, section):
            issues.append(issue)
    if re.search(r"MOMOKA_PROBE_|--probe-section|motion-preferences|gpuSource=", drive):
        issues.append("diagnostic flags in user steps")
    return issues


def journey_doc_issues(index: str, settings: str, library: str) -> list[str]:
    """Separate the inline fallback boundary, the independent window and seeded resumes."""
    inline = settings.partition("### 主窗内设置")[2]
    preview = library.partition("### 海报预览首键")[2].partition("\n### ")[0]
    limits = library.partition("## Gotchas")[2]
    keys = library.partition("### 键盘登录到设置")[2]
    detail = library.partition("### 片库详情首键")[2].partition("\n### ")[0]
    issues = []
    for content, pattern, issue in (
        (index, r"\(settings-search\.md#主窗内设置\).*InspectSettingsInlineHost.*ShellPage\.Open.*建窗失败触发另验", "inline map"),
        (index, r"\(library-search\.md#键盘登录到设置\).*InspectKeyboardJourneyManual`.*侧栏.*独立设置窗.*续跑只记", "keyboard map"),
        (inline, r"InspectSettingsInlineHost.*从正式 `ShellPage\.Open` 开始.*1100-screen\.png.*760-screen\.png.*48 DIP", "inline entry"),
        (index, r"\(library-search\.md#片库详情首键\).*InspectLibraryDetailKeyboard.*程序移焦单列", "detail keyboard map"),
        (detail, r"主屏.*InspectLibraryDetailKeyboard.*不再程序移焦.*LibraryDetailKeyboardInstruction.*不点击补焦", "detail origin"),
        (detail, r"前三步按 Tab.*后三步按 Shift\+Tab.*1280 DIP.*760 DIP.*暂缓原卡图片.*Body.*ColumnWatchedButton.*AccountButton",
         "detail directions"),
        (detail, r"六份.*-focus\.json.*run.*process.*step.*identity.*Keys=1.*Moves=1.*ValidKey=true.*ValidMove=true.*Current=true"
                 r".*physicalTab=true.*press.*move.*settled.*after.*Keyboard.*-detail-screen\.png.*-tab-screen\.png", "detail evidence"),
        (detail, r"原卡身份.*键盘焦点.*3 DIP.*跨列.*焦点不变.*Plays=0.*不证明手动导航.*physicalTab=false.*Pointer.*不能证明真实 Tab",
         "detail boundary"),
        (inline, r"空态.*清空.*UIA.*返回按钮.*主页.*历史栈.*未起播", "inline return"),
        (inline, r"ShowSettings.*SettingsWindow\.TryCreate.*返回空.*未触发真实建窗失败.*不验证 `Show` 失败", "creation boundary"),
        (inline, r"--probe-shell inspect.*不与.*--probe-section.*单跑 `settings` 分区不执行", "inspect mode"),
        (index, r"\(library-search\.md#海报预览首键\).*InspectPreviewKeyboard.*直接聚焦不能代替真实按键", "preview map"),
        (preview, r"主屏.*InspectPreviewKeyboard.*前台窗口.*PreviewKeyboardInstruction.*每个方向均从刚打开的弹层起步", "preview start"),
        (preview, r"一次 Tab.*详情按钮.*重新打开.*一次 Shift\+Tab.*播放按钮.*不要按 Enter 或空格", "preview direction"),
        (preview, r"preview-keyboard\.txt.*run.*process.*keys=1 moves=1.*validKey=True.*validMove=True.*current=True"
                  r".*returned=True.*actions=0 hostClicks=0 plays=0.*complete steps=2 plays=0", "preview receipt"),
        (preview, r"preview-keyboard-next.*preview-keyboard-previous.*-start-screen\.png.*-focus-screen\.png.*bounds.*scale"
                  r".*失去前台.*关闭重开.*保留失败.*直接聚焦均不能证明真实 Tab.*读屏另验", "preview evidence"),
        (limits, r"主屏 .*preview-layout.*demands=2.*oldCancelled=True.*B 图显示后再释放 A 图.*decodedAfterB=true"
                 r".*mutations=0.*demands=0.*current=True.*actions=0 plays=0.*a-held-screen.*b-ready-screen.*b-after-screen"
                 r".*程序聚焦.*只验证跨卡图片迟到.*crossRound=unobserved.*跨卡异步调用仍未验证", "late artwork"),
        (keys, r"第 6 步.*660 DIP.*SearchButton.*Enter.*700 DIP.*标题搜索框.*另验", "search entry"),
        (keys, r"760 DIP.*导航容器.*Enter.*详情.*侧栏页脚.*SidebarSettings.*Enter.*独立设置窗.*SettingsButton.*收起.*32 DIP", "sidebar entry"),
        (keys, r"按 Tab.*离开.*Shift\+Tab.*返回.*Alt\+F4.*仅隐藏.*Alt\+左箭头.*原词.*原结果", "keyboard return"),
        (keys, r"stage\.json.*receipt\.json.*run.*process.*hwnd.*12 个步骤.*complete.*settingsTabSequence=2.*plays=0"
               r".*AuthenticationPosts=1.*RejectedWrites=0", "keyboard receipt"),
        (keys, r"返回后应只有第二来源的原影片.*空表.*其他影片都不通过", "keyboard identity"),
        (keys, r"-passed.*stageKeyValid=true.*keyWindow.*hwnd.*keyTarget.*1 至 9 步.*一次 Enter.*10 步.*stageKeys=2"
               r".*stageKeys=1.*Alt\+F4.*Alt\+左箭头.*lastKey.*F4.*Left.*单独隐藏窗口.*不能通过.*-invalid.*-timeout", "keyboard events"),
        (keys, r"settings-open\.json.*settings-open-screen\.png.*manualPromptInserted=false.*settings-760-screen\.png"
               r".*return-760-screen\.png.*760 指主窗宽度.*settingsWidth", "window evidence"),
        (keys, r"ManualFromSearch.*播种前六步.*第 7 步.*ManualFromResult.*播种前七步.*第 8 步"
               r".*都不能证明第 6 步或完整流程.*seededIdentity.*seededSearch", "seed boundary"),
        (keys, r"InspectKeyboardJourney` 也需实际键盘输入.*焦点由程序定位.*narratorTested=false.*读屏.*另验"
               r".*InspectKeyboardJourneyFailure.*单列预期失败", "input boundary"),
    ):
        if not re.search(pattern, content):
            issues.append(issue)
    if "检查台不覆盖侧栏入口" in settings:
        issues.append("obsolete sidebar claim")
    return issues


def moviepilot_poster_doc_issues(index: str, recipe: str) -> list[str]:
    """Separate popular loading/navigation from subscription poster connected motion."""
    flow = recipe.partition("### MoviePilot 热门加载与订阅海报进详情")[2].partition("## Gotchas")[0]
    limits = recipe.partition("## Gotchas")[2]
    issues = []
    for content, pattern, issue in (
        (index, r"detail-view\.md#moviepilot-热门加载与订阅海报进详情.*MoviePilotPopularPosterAsync.*真实 UIA.*热门.*普通导航.*订阅库「详情」.*关联动画.*mp-popular-loading-shimmer\.json.*mp-popular-navigation\.json.*mp-subscription-connected\.json.*返回动画另验",
         "moviepilot poster map"),
        (flow, r"PopularTabButton.*UIA Toggle.*OpenCard.*UIA Invoke.*普通导航.*不准备关联动画",
         "popular production route"),
        (flow, r"DetailTabButton.*UIA Toggle.*PosterWall.*SubscriptionCover.*UIA Invoke.*Open\(subscription\).*生产调用链.*Frame\.Navigate.*详情页.*Attach.*不由探针直接调用.*Prepare.*Attach",
         "subscription production route"),
        (flow, r"InspectMoviePilotDetail.*不能代替此入口", "moviepilot seed boundary"),
        (flow, r"artifacts/probe-publish/win-x64/Momoka\.exe.*?probe-gate\.ps1 -Section moviepilot -SingleScreen -Exe \$verifyProbeExe -CopyScreenshots",
         "moviepilot command"),
        (flow, r"shell-probe-scope\.txt.*MoviePilot 热门订阅封面常态显示与打开详情.*MoviePilotPopularPosterAsync",
         "moviepilot executed case"),
        (flow, r"CheckPopularLoadingAsync.*暂缓响应.*完整档.*系统允许.*静态底.*Composition 流光.*三次主屏.*三列.*精简和关闭档.*静态占位.*两次扫描一致.*到图或失败后停止.*缺图不启动.*迟到图片不能复活",
         "popular loading outcomes"),
        (flow, r"CheckPopularNavigationAsync.*完整和关闭两档.*prepared=false.*不接力源海报.*正常详情取图.*只打开一次详情",
         "popular ordinary navigation"),
        (flow, r"CheckSubscriptionPosterConnectedAsync.*暂缓响应.*Frame\.Navigate.*同一个已解码海报.*Started.*Completed.*终态唯一.*动画完成后同图持续保留.*放行边界后详情模型与画刷仍引用来源位图.*同地址不重复取图或解码",
         "subscription connected outcomes"),
        (flow, r"关闭动画和缺图.*只打开一次详情.*无已启动的关联动画.*不播种源海报.*正常详情取图.*缺图字形.*服务写入为零",
         "subscription fallback outcomes"),
        (limits, r"匿名内存 HTTP 与回环 PNG.*不读取真实服务器、不播放、不写服务器.*UIA 自动化不证明物理键鼠或读屏.*只验证前进关联动画.*返回动画另验.*不证明飞行中间帧或自然帧率.*Windows 禁用动画.*静态回退.*有效动画状态",
         "moviepilot evidence limits"),
    ):
        if not re.search(pattern, content, re.DOTALL):
            issues.append(issue)
    for artifact in (
        "mp-popular-loading-shimmer.json", "mp-popular-loading-full-{first,second,third}-screen.png",
        "mp-popular-loading-off-{first,second}-screen.png", "mp-popular-navigation.json",
        "mp-subscription-connected.json", "mp-subscription-connected-source-screen.png",
        "mp-subscription-connected-handoff-screen.png", "mp-subscription-connected-full-final-screen.png",
        "mp-subscription-connected-off-final-screen.png", "mp-subscription-connected-missing-final-screen.png",
    ):
        if artifact not in flow:
            issues.append("moviepilot evidence file: " + artifact)
    if any(stale in index + recipe for stale in ("mp-popular-connected", "CheckPopularConnectedAsync")):
        issues.append("obsolete popular connected scope")
    return issues


def subscription_continuity_architecture_doc_issues(documents: dict[str, str]) -> list[str]:
    """Keep the architecture map aligned with both production entries and evidence limits."""
    documents = dict(documents)
    documents["cover"] = documents["cover"].partition(
        "### 主页订阅与订阅库「详情」进入 MoviePilot 详情")[2].partition("\n### ")[0]
    documents["structure"] = documents["structure"].partition("## 2. 核心入口")[2].partition("\n## 3.")[0]
    issues = []
    for name, content in documents.items():
        paragraphs = re.split(r"\n\s*\n", content.replace("`", ""))
        for pattern, issue in (
            (r"HomePage.*MoviePilotSubscriptionsView", "home subscription entry"),
            (r"(?=.*CancelForNavigation)(?=.*取消)(?=.*(?:工作|请求))(?=.*权限)(?=.*保留)(?=.*源(?:卡片)?集合)(?=.*已解码封面)",
             "navigation cancellation retains presentation"),
            (r"Attach.*Release.*(?:清理|释放)", "final presentation cleanup"),
            (r"SubscriptionConnectedShellAsync.*ConnectedPosterContinuity", "shell continuity probe roles"),
            (r"(?=.*稳定有图)(?=.*UIA)(?=.*(?:采屏先于.*UIA|点击前))(?=.*连续(?:采屏|采样))(?=.*落位后同图持续保留)",
             "stable full screen capture"),
            (r"刚到图.*不跑连续采样.*不能充当连续性通过", "arrival excludes continuity"),
            (r"本轮开发件 8 态及稳定图连续采样通过，候选连续性仍未验证", "development pass and candidate pending"),
        ):
            if not any(re.search(pattern, paragraph, re.DOTALL) for paragraph in paragraphs):
                issues.append(name + " " + issue)
    if not re.search(r"d414b63a[^。\n]*历史[^。\n]*不能[^。\n]*本轮", documents["cover"]):
        issues.append("cover historical native evidence boundary")
    return issues


def subscription_continuity_doc_issues(documents: dict[str, str]) -> list[str]:
    """Keep both subscription entries and the current evidence boundary explicit."""
    documents = dict(documents)
    documents["progress"] = documents["progress"].partition(
        "# 2026-12-30 MoviePilot 主页与订阅库封面连续性补验")[2].partition("\n# ")[0]
    documents["batches"] = documents["batches"].partition("### 339.")[2].partition(
        "#### 首次范围历史")[0]
    issues = []
    for name, content in documents.items():
        if not re.search(r"主页订阅.*订阅库「详情」.*共用媒体库的连接动画生命周期", content):
            issues.append(name + " subscription entry scope")
        if not re.search(r"热门订阅[^。\n]*加载流光[^。\n]*普通导航", content):
            issues.append(name + " popular ordinary navigation")
    for name, content in documents.items():
        if "本轮开发件 8 态及稳定图连续采样通过，候选连续性仍未验证" not in content:
            issues.append(name + " development pass and candidate pending")
    for name in ("progress", "batches"):
        content = documents[name]
        if not re.search(r"335[^。\n]*仍开放", content):
            issues.append(name + " open batch")
        if not re.search(r"d414b63a[^。\n]*历史[^。\n]*不能[^。\n]*本轮", content):
            issues.append(name + " historical evidence boundary")
    for name in ("recipe", "roles"):
        content = documents[name]
        if not re.search(r"离页[^。\n]*取消[^。\n]*权限[^。\n]*保留[^。\n]*已解码", content):
            issues.append(name + " retained source presentation")
        if not re.search(r"Attach[^。\n]*Release[^。\n]*清", content):
            issues.append(name + " final presentation release")
    recipe = documents["recipe"]
    for pattern, issue in (
        (r"SubscriptionConnectedShellAsync.*正式.*Shell.*HomePage.*MoviePilotSubscriptionsPage", "shell production entries"),
        (r"采屏.*UIA Invoke.*落位后同图持续保留.*采样", "shell capture interval"),
        (r"mp-subscription-shell-connected\.json.*mp-\{home,wall\}-shell-full-continuity\.json", "shell continuity artifacts"),
        (r"采样.*不代表.*DWM.*自然帧率", "sampled evidence boundary"),
    ):
        if not re.search(pattern, recipe):
            issues.append(issue)
    for pattern, issue in (
        (r"(?m)^(?=[^\n]*主页)(?=[^\n]*订阅库)(?=[^\n]*稳定有图)(?=[^\n]*刚到图)[^\n]*$",
         "both source arrival states"),
        (r"刚到图[^。\n]*真实淡入[^。\n]*(?:运行|未结束)[^。\n]*立即[^。\n]*UIA (?:点击|Invoke)",
         "immediate real arrival click"),
        (r"source[^。\n]*target[^。\n]*控件几何[^。\n]*独立投影[^。\n]*(?:不能|不得|不用)[^。\n]*首末采样[^。\n]*反推",
         "independent control geometry"),
        (r"Full[^。\n]*系统动画有效[^。\n]*(?:必须|必验)[^。\n]*原生[^。\n]*静态[^。\n]*不能[^。\n]*Full[^。\n]*通过",
         "effective full native requirement"),
        (r"25\s*ms[^。\n]*上限[^。\n]*(?:不放宽|不得放宽|不能放宽)[^。\n]*超限[^。\n]*未验证",
         "fixed capture gap ceiling"),
        (r"稳定有图[^。\n]*Full[^。\n]*采屏先于 UIA Invoke[^。\n]*落位后同图持续保留[^。\n]*采样",
         "stable full capture interval"),
        (r"刚到图[^。\n]*不跑连续采样[^。\n]*不能充当连续性通过",
         "arrival evidence excludes continuity"),
        (r"订阅连续性探针[^\n]*时钟开始前[^\n]*256 个独立像素帧[^\n]*128 MiB[^\n]*仅限制预分配[^\n]*耗尽后继续分配[^\n]*全部帧[^\n]*25 ms 门槛不变",
         "prepared frame evidence limits"),
    ):
        if not re.search(pattern, recipe):
            issues.append(issue)
    arrival = next((line.replace("`", "") for line in recipe.splitlines()
                    if line.startswith("刚到图场景")), "")
    arrival = re.sub(r"\s+", "", arrival)
    if not all(re.search(pattern, arrival) for pattern in (
        r"CurrentBoard\(sourceSurface\)!=null.*sourceSurface\.Opacity<1.*立即UIAInvoke",
        r"Prepare后.*CurrentBoard==null.*Opacity==1",
        r"源卡片.*位图.*画刷保留.*详情立即复用同一位图.*Started.*Completed.*落位后同图持续保留",
    )):
        issues.append("arrival immediate handoff observations")
    for name in ("progress", "batches"):
        content = documents[name]
        for pattern, issue in (
            (r"首轮[^。\n]*43/44[^。\n]*服务接线[^。\n]*已修", "first native failure"),
            (r"第二轮(?=[^。\n]*42/44)(?=[^。\n]*Gravity)(?=[^。\n]*弧线)(?=[^。\n]*误拒)(?=[^。\n]*采屏)(?=[^。\n]*大间隙)[^。\n]*未验证",
             "second native unverified"),
            (r"取消[^。\n]*重新订阅[^。\n]*Chrome[^。\n]*遮挡", "occluded cancellation case"),
            (r"SubscriptionIdentity[^。\n]*67/67", "subscription identity evidence"),
            (r"这些离线与编译结果不代表原生连续性通过", "offline native evidence boundary"),
        ):
            if not re.search(pattern, content):
                issues.append(name + " " + issue)
        plain_content = content.replace("`", "")
        connected_counts = re.findall(r"Connected(?:AnimationTests)?[^\d。;；\n]*(\d+/\d+)", plain_content)
        if connected_counts != ["226/226"]:
            issues.append(name + " exact connected count")
        connected = re.search(r"本轮\s+Momoka\.ConnectedAnimationTests[^。；\n]*", plain_content)
        if not connected or not all(re.search(pattern, connected.group()) for pattern in (
            r"失败\s*0(?!\d)[^。；\n]*跳过\s*0(?!\d)",
            r"日志\s+artifacts/popular-shimmer/continuity-projection-green\.log(?:$|[，,\s])",
        )):
            issues.append(name + " connected result evidence")
        shell_build = re.search(r"v4\s+Shell\s+Release/x64\s+构建[^。；\n]*", plain_content)
        if not shell_build or not all(re.search(pattern, shell_build.group()) for pattern in (
            r"构建\s*0\s*警告[、，,\s]*0\s*错误",
            r"日志\s+artifacts/popular-shimmer/continuity-native-v4-build\.log(?:$|[，,\s])",
        )):
            issues.append(name + " v4 shell build evidence")
    return issues


def subscription_capture_diagnostic_doc_issues(documents: dict[str, str]) -> list[str]:
    """Keep historical capture failures and the current development/candidate boundary."""
    documents = dict(documents)
    documents["progress"] = documents["progress"].partition(
        "# 2026-12-30 MoviePilot 主页与订阅库封面连续性补验")[2].partition("\n# ")[0]
    documents["batches"] = documents["batches"].partition("### 339.")[2].partition(
        "#### 首次范围历史")[0]
    issues = []
    for name, content in documents.items():
        plain = content.replace("`", "")
        for pattern, issue in (
            (r"v5 原生补验[^\n]*43/44[^\n]*invalid-or-unstable-capture[^\n]*仍未验证", "v5 native remains unverified"),
            (r"首 3 帧[^。\n]*305 ms[^。\n]*Stable=false", "v5 unstable raw frames"),
            (r"旧原始数据[^。\n]*未保留[^。\n]*before/after[^。\n]*诊断[^。\n]*不能定位[^。\n]*原因", "v5 missing diagnostic boundary"),
            (r"v6 诊断补验[^\n]*MotionCaptureBounds[^\n]*before/after[^\n]*原始几何[^\n]*Evaluate[^\n]*全帧[^\n]*不筛选[^\n]*25 ms[^\n]*不变", "v6 raw geometry and unchanged evaluator"),
            (r"本轮开发件 8 态及稳定图连续采样通过，候选连续性仍未验证", "v7 development pass and candidate pending"),
            (r"v7 开发件原生补验[^\n]*shell-probe-20261230-050736700-19372[^\n]*8 态全部通过[^\n]*整分区最终 44/44[^\n]*失败 0[^\n]*退出 0[^\n]*screenFailure=false[^\n]*continuity-debug-v7/summary\.json", "v7 final partition evidence"),
            (r"v7 订阅库稳定 Full[^\n]*161 帧[^\n]*42 个中段[^\n]*0 空白[^\n]*(?<![\d.])17\.7031 ms[^\n]*passed[^\n]*(?<![\d.])17\.6900 ms", "v7 wall sampled evidence"),
            (r"v7 主页稳定 Full[^\n]*119 帧[^\n]*42 个中段[^\n]*0 空白[^\n]*(?<![\d.])8\.6134 ms[^\n]*passed[^\n]*(?<![\d.])8\.6051 ms", "v7 home sampled evidence"),
            (r"v7 两入口刚到图[^\n]*arrivalRunningAtClick[^\n]*arrivalStoppedByPreparation[^\n]*true[^\n]*源图保留[^\n]*立即复用[^\n]*Started／Completed[^\n]*高清替换[^\n]*不跑连续采样", "v7 arrival evidence boundary"),
            (r"v7 Off／缺图[^\n]*打开与读取各一次[^\n]*零服务写入[^\n]*普通导航", "v7 fallback evidence"),
            (r"v7 Shell Release/x64 构建 0 警告、0 错误[^\n]*2:37\.38[^\n]*continuity-native-v7-build\.log[^\n]*Momoka\.dll[^\n]*9A5B3B9E7FFBFF2EC58C4BB7EE41006030D03842FD5B45331F14ED5B8485F337", "v7 shell build identity"),
            (r"v7 架构 17/17[^\n]*continuity-stage-final-architecture\.log", "v7 architecture evidence"),
            (r"v6 Shell Release/x64 构建 0 警告、0 错误[^\n]*continuity-native-v6-build\.log", "v6 shell build evidence"),
            (r"沙箱 alias 路径启动失败[^\n]*3392[^\n]*-2147024846[^\n]*未产生本轮唯一日志[^\n]*未执行新原生用例[^\n]*不能判为产品动画失败或通过[^\n]*真实绝对路径[^\n]*重跑", "v6 launch failure boundary"),
            (r"主测诊断回归[^\n]*109/109[^\n]*失败 0[^\n]*跳过 0[^\n]*continuity-diagnostic-green\.log", "diagnostic targeted test evidence"),
            (r"主测诊断编译 0 警告、0 错误[^\n]*continuity-diagnostic-main-build\.log", "diagnostic main build evidence"),
            (r"v6 真实路径运行[^\n]*shell-probe-20261230-045458849-15488", "v6 real run identity"),
            (r"订阅库稳定 Full[^\n]*98 帧[^\n]*22 个中段[^\n]*0 空白[^\n]*24\.6971 ms[^\n]*passed", "v6 wall sampled pass"),
            (r"主页稳定 Full[^\n]*60 帧[^\n]*13 个中段[^\n]*0 空白[^\n]*capture-gap-exceeds-limit[^\n]*未验证", "v6 home capture remains unverified"),
            (r"单次捕获[^\n]*119\.1084/108\.1416/133\.4891 ms[^\n]*最大开始间隔 133\.4971 ms", "v6 slow capture measurements"),
            (r"所有帧[^。\n]*前后几何一致[^。\n]*首个慢捕获[^。\n]*点击前[^。\n]*与本次导航无关[^。\n]*不能归因 GC", "v6 geometry and cause boundary"),
            (r"仅执行[^。\n]*订阅库四态[^。\n]*主页稳定 Full[^。\n]*主页后 3 态[^。\n]*断言[^。\n]*未执行", "v6 partial native execution"),
            (r"v6 全分区最终 44 项、43 过、1 红[^\n]*退出 1[^\n]*唯一新增红[^\n]*主页采样间隔超限[^\n]*continuity-debug-v6-retry/summary\.json", "v6 final partition boundary"),
            (r"v7[^\n]*同次采屏[^\n]*ReadBoundsMs[^\n]*GuardMs[^\n]*CopyMs[^\n]*AfterBoundsMs[^\n]*GC[^\n]*只读诊断[^\n]*不改变像素和稳定判定", "v7 read only capture stages"),
            (r"阶段诊断红测[^\n]*44 项[^\n]*43 过[^\n]*1 败[^\n]*ReadBoundsMs[^\n]*continuity-capture-stage-red\.log", "capture stage red evidence"),
            (r"阶段诊断四组主测[^\n]*110/110[^\n]*失败 0[^\n]*跳过 0[^\n]*continuity-capture-stage-green\.log", "capture stage targeted green evidence"),
            (r"阶段诊断主测编译 0 警告、0 错误[^\n]*continuity-capture-stage-green-build\.log[^\n]*不能代替 v7 原生验收", "capture stage build boundary"),
            (r"335[^。\n]*仍开放", "diagnostic batch remains open"),
        ):
            if not re.search(pattern, plain):
                issues.append(name + " " + issue)
    return issues


def subscription_candidate_failure_doc_issues(documents: dict[str, str]) -> list[str]:
    """Keep the two published-candidate capture failures distinct from development green."""
    issues = []
    for name, content in documents.items():
        if name == "progress":
            content = content.partition(
                "# 2026-12-30 MoviePilot 主页与订阅库封面连续性补验")[2].partition("\n# ")[0]
        else:
            content = content.partition("### 339.")[2].partition("#### 首次范围历史")[0]
        section = content.partition("f70af261 发布候选两轮历史")[2].partition("- 早期 dev")[0].replace("`", "")
        for pattern, issue in (
            (r"f70af26178c63e21613e6d0efd623dd36e07bb8d[^\n]*干净[^\n]*546 文件[^\n]*continuity-candidate-hashes-f70af261\.json", "published candidate identity"),
            (r"首轮[^\n]*shell-probe-20261230-052631970-11396[^\n]*43/44[^\n]*失败 1、退出 1[^\n]*continuity-candidate-f70af261/summary\.json", "first candidate partition failure"),
            (r"首轮订阅库[^\n]*166 帧、43 个中段、0 空白[^\n]*19\.9518 ms[^\n]*passed[^\n]*主页[^\n]*117 帧、43 个中段、0 空白[^\n]*151\.2335 ms[^\n]*未验证", "first candidate sampled results"),
            (r"原样复跑[^\n]*shell-probe-20261230-053652181-3748[^\n]*43/44[^\n]*失败 1、退出 1[^\n]*continuity-candidate-f70af261-retry/summary\.json", "retry candidate partition failure"),
            (r"复跑订阅库[^\n]*166 帧、43 个中段、0 空白[^\n]*16\.0633 ms[^\n]*passed[^\n]*主页[^\n]*115 帧、43 个中段、0 空白[^\n]*155\.4231 ms[^\n]*未验证", "retry candidate sampled results"),
            (r"两轮[^\n]*订阅库四态与主页稳定 Full[^\n]*主页后 3 态[^\n]*未执行[^\n]*不能记为候选 8 态通过", "candidate partial execution"),
            (r"慢帧[^\n]*151\.2240/155\.4153 ms[^\n]*CopyMs[^\n]*151\.0011/155\.2490 ms[^\n]*GC[^\n]*1/1/1[^\n]*同窗[^\n]*不能确定唯一根因", "candidate diagnostic cause boundary"),
            (r"原始 JSON[^\n]*raw-evidence/[^\n]*continuity-candidate-retry-log-review\.json", "candidate raw evidence retention"),
            (r"普通候选[^\n]*Doctor 5 项[^\n]*prove 11 项[^\n]*pass[^\n]*1729 ms[^\n]*501\.9 MB[^\n]*continuity-proof-home-f70af261/manifest\.json[^\n]*不能代替[^\n]*新候选[^\n]*快捷方式", "ordinary startup evidence boundary"),
            (r"独立帧预分配[^\n]*真实采屏时钟前[^\n]*256[^\n]*每个缓冲只交出一次[^\n]*128 MiB 只限预分配[^\n]*耗尽后继续分配并保留全部帧[^\n]*25 ms[^\n]*不变[^\n]*不滤帧", "frame buffer evidence boundary"),
            (r"缓冲红测 52 项、44 过、8 败、0 跳过[^\n]*motion-frame-buffers/red-tests\.log[^\n]*三组 92/92[^\n]*green-tests\.log[^\n]*四组 118/118[^\n]*main-regression\.log[^\n]*编译 0 警告、0 错误[^\n]*green-build\.log", "frame buffer targeted regression evidence"),
            (r"缓冲 Shell 构建 0 警告、0 错误[^\n]*2:29\.19[^\n]*motion-frame-buffers/shell-build\.log[^\n]*格式检查 exit 0[^\n]*format\.log[^\n]*架构 17/17[^\n]*architecture-with-shell\.log[^\n]*无参启动 exit 2[^\n]*architecture\.log[^\n]*不计作用例失败", "frame buffer shell validation evidence"),
            (r"新双候选仍待构建与实屏验证[^\n]*335 条仍开放", "replacement candidate remains pending"),
        ):
            if not re.search(pattern, section):
                issues.append(name + " " + issue)
    return issues


def subscription_prepared_candidate_doc_issues(documents: dict[str, str]) -> list[str]:
    """Preserve the prepared-frame candidate failure and the next probe's limits."""
    issues = []
    for name, content in documents.items():
        if name == "recipe":
            section = content.partition("订阅连续性探针")[2].partition("\n\n本轮开发件")[0].replace("`", "")
            requirements = (
                (r"整流程首个场景前[^\n]*真实窗口[^\n]*原 ROI[^\n]*两个独立缓冲池[^\n]*各 256 个独立像素帧[^\n]*每池 128 MiB[^\n]*仅限制预分配", "workflow prepared pools"),
                (r"强引用[^\n]*流程退出[^\n]*耗尽后继续分配[^\n]*全部帧[^\n]*不强制或禁止 GC[^\n]*25 ms 门槛不变", "retained pools and unchanged sampling"),
                (r"261×491[^\n]*250\.294921875 MiB[^\n]*250\.330322265625 MiB[^\n]*不是总采样内存上限", "explicit preparation memory cost"),
                (r"40afb276[^\n]*42/44[^\n]*两项失败[^\n]*候选连续性仍未验证", "failed prepared candidate remains unverified"),
                (r"Win32Exception[^\n]*阶段[^\n]*NativeErrorCode[^\n]*observedLastError[^\n]*GetDC[^\n]*unavailable[^\n]*不能据此确定根因", "native failure stage boundary"),
            )
        else:
            if name == "progress":
                content = content.partition(
                    "# 2026-12-30 MoviePilot 主页与订阅库封面连续性补验")[2].partition("\n# ")[0]
            else:
                content = content.partition("### 339.")[2].partition("#### 首次范围历史")[0]
            section = content.partition("40afb276 发布候选失败")[2].partition("- 早期 dev")[0].replace("`", "")
            requirements = (
                (r"40afb2768d5ec89927d1f2655ac029d27190d8c6[^\n]*干净[^\n]*546 文件[^\n]*continuity-candidate-hashes-40afb276\.json", "prepared candidate identity"),
                (r"shell-probe-20261230-061037508-7804[^\n]*42/44[^\n]*失败 2、退出 1[^\n]*screenFailure=false[^\n]*continuity-candidate-40afb276/summary\.json", "prepared candidate final partition failure"),
                (r"订阅库稳定 Full[^\n]*158 帧、43 个中段、0 空白[^\n]*(?<![\d.])8\.1261 ms[^\n]*passed[^\n]*主页稳定 Full[^\n]*112 帧、43 个中段、0 空白[^\n]*(?<![\d.])114\.0110 ms[^\n]*capture-gap-exceeds-limit[^\n]*未验证", "prepared candidate sampled results"),
                (r"5 份回执[^\n]*订阅库四态与主页稳定 Full[^\n]*主页后 3 态[^\n]*未执行[^\n]*不能记为候选 8 态通过", "prepared candidate partial execution"),
                (r"索引 66[^\n]*114\.0030 ms[^\n]*CopyMs[^\n]*113\.7372 ms[^\n]*GC[^\n]*1/1/1[^\n]*同窗[^\n]*不能确定唯一根因", "prepared candidate diagnostic cause boundary"),
                (r"112 帧低于 256 容量[^\n]*未见缓冲耗尽证据[^\n]*单次慢捕获与下一起点大间隔[^\n]*同一事件", "prepared candidate allocation and event limits"),
                (r"侧栏[^\n]*CopyScreen[^\n]*Win32Exception\(6\)[^\n]*缺少 API 阶段[^\n]*不能确认具体失败函数[^\n]*不能断言句柄泄漏", "sidebar native failure uncertainty"),
                (r"普通候选 Doctor/prove 未执行[^\n]*候选已拒绝[^\n]*不能借用 f70af261[^\n]*快捷方式", "rejected candidate ordinary startup boundary"),
                (r"双池全流程预备[^\n]*首个场景前[^\n]*真实窗口[^\n]*原 ROI[^\n]*两个独立[^\n]*各 256[^\n]*每池 128 MiB[^\n]*仅限制预分配", "workflow prepared pools"),
                (r"强引用[^\n]*证据写入后的 finally[^\n]*GC\.KeepAlive[^\n]*耗尽后继续分配并保留全部帧[^\n]*不强制或禁止 GC[^\n]*25 ms[^\n]*不变[^\n]*不滤帧", "retained pools and unchanged sampling"),
                (r"261×491[^\n]*250\.294921875 MiB[^\n]*预算元数据[^\n]*250\.330322265625 MiB[^\n]*不是总采样内存上限", "explicit preparation memory cost"),
                (r"ScreenCopyFailure[^\n]*Win32Exception[^\n]*阶段[^\n]*NativeErrorCode[^\n]*observedLastError[^\n]*GetDC[^\n]*unavailable[^\n]*即时观察值[^\n]*不能据此确定根因", "native failure stage boundary"),
                (r"双池红测 55 项、52 过、3 败、0 跳过[^\n]*motion-frame-buffer-lifetime/red-tests\.log[^\n]*三组 95/95[^\n]*green-tests\.log[^\n]*红绿编译均 0 警告、0 错误[^\n]*red-build\.log[^\n]*green-build\.log[^\n]*不能代替新候选实屏验收", "retained pool regression evidence"),
                (r"双池 Shell 构建 0 警告、0 错误[^\n]*2:17\.18[^\n]*motion-frame-buffer-lifetime/shell-build\.log[^\n]*架构 17/17[^\n]*architecture\.log", "retained pool shell validation evidence"),
                (r"附加四组首跑 76 项、65 过、11 败、0 跳过[^\n]*FixtureDirectory[^\n]*回收站权限拒绝[^\n]*main-regression\.log[^\n]*提权同命令 76/76[^\n]*main-regression-elevated\.log[^\n]*首失败保留", "permission failure and retry evidence"),
                (r"双池定向格式检查 exit 0[^\n]*motion-frame-buffer-lifetime/format\.log[^\n]*工作区加载警告[^\n]*不能称零诊断", "format warning evidence boundary"),
                (r"后续双候选仍待构建与实屏验证[^\n]*335 条仍开放", "replacement candidate remains pending"),
            )
        for pattern, issue in requirements:
            if not re.search(pattern, section):
                issues.append(name + " " + issue)
    return issues


def subscription_retained_candidate_doc_issues(documents: dict[str, str]) -> list[str]:
    """Keep the retained-pool candidate's failure separate from earlier evidence."""
    issues = []
    for name, content in documents.items():
        if name == "progress":
            content = content.partition(
                "# 2026-12-30 MoviePilot 主页与订阅库封面连续性补验")[2].partition("\n# ")[0]
        elif name == "batches":
            content = content.partition("### 339.")[2].partition("#### 首次范围历史")[0]
        section = content.partition("6a35ad5e 双池候选失败")[2].partition("- 早期 dev")[0].replace("`", "")
        if name == "recipe":
            requirements = (
                (r"43/44[^\n]*失败 1、退出 1[^\n]*候选连续性仍未验证", "retained candidate remains unverified"),
                (r"147 帧、37 个中段、0 空白[^\n]*(?<![\d.])13\.7144 ms[^\n]*passed[^\n]*106 帧、36 个中段、0 空白[^\n]*(?<![\d.])240\.8382 ms[^\n]*未验证", "retained candidate sampled results"),
                (r"仅 5 态[^\n]*主页后 3 态未执行[^\n]*双池[^\n]*不能证明根因已消除[^\n]*25 ms[^\n]*不变", "retained candidate evidence limits"),
            )
        else:
            requirements = (
                (r"6a35ad5e4cee13ff7b5ea4ddd009260e56d8eb5d[^\n]*干净[^\n]*continuity-candidate-hashes-6a35ad5e\.json", "retained candidate identity"),
                (r"shell-probe-20261230-064321399-30828[^\n]*自然退出[^\n]*43/44[^\n]*失败 1、退出 1[^\n]*hostFailure=false[^\n]*screenFailure=false[^\n]*continuity-candidate-6a35ad5e/summary\.json", "retained candidate final partition failure"),
                (r"订阅库稳定 Full[^\n]*147 帧、37 个中段、0 空白[^\n]*(?<![\d.])13\.7144 ms[^\n]*passed[^\n]*主页稳定 Full[^\n]*106 帧、36 个中段、0 空白[^\n]*(?<![\d.])240\.8382 ms[^\n]*capture-gap-exceeds-limit[^\n]*未验证", "retained candidate sampled results"),
                (r"5 份回执[^\n]*订阅库四态与主页稳定 Full[^\n]*主页后 3 态[^\n]*未执行[^\n]*不能记为候选 8 态通过", "retained candidate partial execution"),
                (r"索引 63[^\n]*(?<![\d.])240\.8308 ms[^\n]*CopyMs[^\n]*(?<![\d.])239\.7479 ms[^\n]*GC[^\n]*1/1/1[^\n]*同窗[^\n]*不能确定唯一根因", "retained candidate cause boundary"),
                (r"慢捕获与下一起点大间隔[^\n]*同一事件[^\n]*已发布帧[^\n]*低于 256[^\n]*未见已发布回退分配帧[^\n]*不能仅凭帧数推断绝对分配次数", "retained candidate allocation evidence limits"),
                (r"双池[^\n]*已经生效[^\n]*仍失败[^\n]*不能证明根因已消除[^\n]*25 ms[^\n]*全帧[^\n]*不变", "retained candidate evidence limits"),
                (r"continuity-candidate-6a35ad5e-raw/[^\n]*archive-receipt\.json[^\n]*continuity-diagnosis\.json[^\n]*SHA256 一致[^\n]*0 可疑值", "retained candidate raw evidence provenance"),
                (r"普通候选 Doctor/prove 未执行[^\n]*快捷方式未刷新[^\n]*不能借用早期普通启动[^\n]*335 条仍开放", "retained candidate delivery boundary"),
            )
        for pattern, issue in requirements:
            if not re.search(pattern, section):
                issues.append(name + " " + issue)
    return issues


def subscription_deferred_images_doc_issues(documents: dict[str, str]) -> list[str]:
    """Keep diagnostic failures and deferred encoding separate from acceptance."""
    issues = []
    shared = (
        (r"PID31136 GC 诊断[^\n]*41/44[^\n]*三项失败[^\n]*跟踪开销[^\n]*正式候选 43/44 历史不变", "diagnostic and acceptance separation"),
        (r"连接动画[^\n]*窗口移动[^\n]*143 帧中 36 帧 invalid[^\n]*home 未执行[^\n]*菜单[^\n]*取屏前已关闭[^\n]*管理[^\n]*Chrome PID29704 遮挡[^\n]*均未查明调用者或产品归因", "three diagnostic failure limits"),
        (r"60 秒[^\n]*17 次 GC[^\n]*0 丢事件[^\n]*Induced NonConcurrent gen2 两次[^\n]*InducedNotForced Background gen2 一次[^\n]*无 PMFullGC[^\n]*不能识别托管或原生调用者", "gc observations are not attribution"),
        (r"marker[^\n]*八态前只生成一次[^\n]*source/final[^\n]*原位 guard/capture[^\n]*flight[^\n]*保留原帧", "capture before deferred encoding"),
        (r"两入口采完或失败退出后[^\n]*最终 JSON 和所有 PNG 独立尝试[^\n]*原错误保留", "independent evidence writes and original error"),
        (r"14×1280×850×4 = 60,928,000 B = 58\.10546875 MiB[^\n]*仅全窗保留像素估算[^\n]*不含双池、flight 额外帧、对象头、编码器与解码图[^\n]*不是总量或实测私有内存", "incremental retained pixel budget"),
        (r"25 ms、ROI 与全帧判定不变[^\n]*减少主动编码干扰仅是候选调整[^\n]*未确定 GC 根因", "unchanged criteria and causal uncertainty"),
        (r"新候选仍待验[^\n]*335 条仍开放[^\n]*未合并、未推送", "deferred candidate remains pending"),
    )
    for name, content in documents.items():
        section = content.partition("延后 PNG 诊断与候选调整")[2].partition("- 早期 dev")[0].partition("\n## Gotchas")[0].replace("`", "")
        requirements = shared
        if name != "recipe":
            requirements += (
                (r"continuity-candidate-6a35ad5e-gc-diagnostic/summary\.json[^\n]*continuity-candidate-6a35ad5e-gc-trace/[^\n]*诊断不能替代正式验收", "diagnostic evidence provenance"),
                (r"行为红测 87 项、80 过、7 败、0 跳过[^\n]*red-behavior-tests-corrected\.log[^\n]*修后定向 106/106[^\n]*失败 0、跳过 0[^\n]*green-tests\.log[^\n]*不能代表新候选实屏通过", "offline behavior evidence boundary"),
                (r"首次红测编译[^\n]*18 个错误[^\n]*red-build\.log[^\n]*首次测试组名错误[^\n]*red-behavior-tests\.log[^\n]*均不计行为失败", "initial setup failures retained"),
                (r"最终三组 115/115[^\n]*失败 0、跳过 0[^\n]*final-tests\.log[^\n]*Tests 编译 0 警告、0 错误[^\n]*final-tests-build\.log", "final offline validation scope"),
                (r"Shell 编译 0 警告、0 错误[^\n]*5:56\.00[^\n]*shell-build\.log[^\n]*架构 17/17[^\n]*architecture\.log", "current shell and architecture evidence"),
                (r"页面契约首轮 587/774[^\n]*失败 187[^\n]*回收站权限[^\n]*page-contract\.log[^\n]*NU1900[^\n]*提权运行同套件／同产物 774/774[^\n]*page-contract-elevated\.log[^\n]*首失败保留", "page contract permission retry boundary"),
            )
        for pattern, issue in requirements:
            if not re.search(pattern, section):
                issues.append(name + " " + issue)
    return issues


def subscription_deferred_candidate_runs_doc_issues(documents: dict[str, str]) -> list[str]:
    """Prevent separate occluded candidate runs from being combined into a pass."""
    issues = []
    for name, content in documents.items():
        section = content.partition("be52b2fb 双候选两轮实屏")[2].partition("- 早期 dev")[0].partition("\n## Gotchas")[0].replace("`", "")
        requirements = (
            (r"首轮[^\n]*42/44[^\n]*失败 2、退出 1[^\n]*PID376[^\n]*连续进入详情[^\n]*媒体管理", "first candidate run failure"),
            (r"复跑[^\n]*43/44[^\n]*失败 1、退出 1[^\n]*PID31476[^\n]*936,519[^\n]*连续性仍未验证", "retry candidate run failure"),
            (r"unobstructed[^\n]*仅是目录名[^\n]*不能证明无遮挡[^\n]*两轮不能互补为通过", "directory and cross-run evidence limits"),
            (r"首轮仅 wall 稳定 Full 不完整[^\n]*prepared/retained/reused=true[^\n]*opened=1[^\n]*唯一 Started/Completed[^\n]*5 帧[^\n]*无 continuity JSON 与 final[^\n]*其余 7 态未执行", "first run partial lifecycle only"),
            (r"复跑 wall 稳定 Full[^\n]*160 帧、38 中段、0 空白[^\n]*(?<![\d.])12\.2419 ms[^\n]*(?<![\d.])12\.2552 ms[^\n]*passed[^\n]*唯一 continuity JSON", "retry wall full measurements"),
            (r"复跑 wall arriving 仅失败收口[^\n]*缺 arrival flags/DetailReads/writes/sampled[^\n]*其后 6 态未执行[^\n]*25 ms、ROI 与全帧判定不变", "retry remaining coverage limits"),
            (r"arriving 失败在 final 截图 GuardVisible[^\n]*不是 source[^\n]*screenFailure=false 不等于逐项像素通过", "retry precise failure stage"),
            (r"热门流光 Full/Off 与普通导航通过[^\n]*不能代替主页／订阅库连续性通过", "popular loading and navigation scope"),
            (r"截至前两轮结束时，[^\n]*候选未推广、快捷方式未刷新[^\n]*普通 prove 待验[^\n]*335 条仍开放[^\n]*未合并、未推送", "candidate delivery remains blocked"),
            (r"用户明确叫停自动验收[^\n]*仅用户手验[^\n]*不再运行探针、Doctor/prove、构建或 UI", "manual acceptance stop boundary"),
            (r"热门订阅动画\.lnk 已交付[^\n]*be52 普通候选[^\n]*Target/WorkingDirectory/Icon 与 DLL SHA256 匹配[^\n]*manual-shortcut-receipt\.json", "manual shortcut identity"),
            (r"最后队列运行 PID9656[^\n]*42/44[^\n]*失败 2、退出 1[^\n]*2026-12-30 16:34:56 自然结束[^\n]*未杀进程", "last queued run natural exit"),
            (r"订阅首屏季统计[^\n]*Chrome PID29704 遮挡[^\n]*无图季恢复 Timeout[^\n]*未完成完整交付", "last queued run remaining failures"),
            (r"连续转场在 shell-probe\.json 标记 Passed=true[^\n]*未继续完整审查[^\n]*不作为完整交付通过", "last queued transfer report boundary"),
            (r"手验结果尚未回传[^\n]*335 条仍开放[^\n]*未合并、未推送", "manual result remains pending"),
        )
        if name != "recipe":
            requirements += (
                (r"be52b2fba54cb9164a3be2615561cec308edb66b[^\n]*干净工作区[^\n]*各 546 文件[^\n]*仅 Momoka\.dll 不同[^\n]*candidate-pair-receipt\.json", "candidate pair identity"),
                (r"shell-probe-20261230-075157637-23064[^\n]*hostFailure=false[^\n]*screenFailure=false[^\n]*20261230-160021-moviepilot-84ff6356/summary\.json", "first run provenance"),
                (r"shell-probe-20261230-080653473-24460[^\n]*535406 ms[^\n]*hostFailure=false[^\n]*screenFailure=false[^\n]*continuity-candidate-be52b2fb-unobstructed/summary\.json", "retry provenance"),
                (r"-ReportDirectory[^\n]*默认归档[^\n]*-ArchiveDirectory[^\n]*后续归档参数", "archive argument correction"),
                (r"普通 Doctor 5/5[^\n]*ordinary-doctor\.log[^\n]*只读检查[^\n]*不代表普通启动通过", "doctor is not runtime acceptance"),
                (r"PID376 自然退出[^\n]*2026-12-30 16:05:13[^\n]*新 mpv PID31476[^\n]*只查旧 PID 漏查[^\n]*不能推断进程归属或产品原因", "retry obstruction and attribution limits"),
            )
        for pattern, issue in requirements:
            if not re.search(pattern, section):
                issues.append(name + " " + issue)
    return issues


def subscription_poster_reuse_doc_issues(documents: dict[str, str]) -> list[str]:
    """Keep the user's whole-visit reuse contract separate from the visual diagnosis."""
    issues = []
    for name, content in documents.items():
        reuse = next((line for line in content.splitlines() if "异址封面直接复用" in line), "")
        boundary = next((line for line in content.splitlines() if "电影封面手验边界" in line), "")
        for section, pattern, issue in (
            (reuse, r"用户明确要求.*直接复用图片，不换图.*本次详情停留.*来源位图", "user requested whole-visit source reuse"),
            (reuse, r"列表.*poster.*详情.*poster_path.*不同.*不取图、不解码、不替换", "different-address detail cannot replace the source"),
            (reuse, r"有效像素.*同一来源引用.*Cancel.*重新 Attach.*外部替换或清空.*像素失效.*撤销复用资格.*正常加载", "source reuse has explicit invalidation boundaries"),
            (reuse, r"保持来源解码尺寸.*本次停留不采纳详情封面 URL 变化.*封面更新需重新进入详情.*背景图.*正常加载", "reuse tradeoff and backdrop loading remain explicit"),
            (boundary, r"主页电影.*订阅库电影.*短暂消失.*电视剧正常.*只证明.*异址详情.*换图.*未实屏确认.*视觉根因.*效果", "visual root cause remains unverified"),
            (boundary, r"未运行探针、Doctor 或 prove.*热门订阅动画.*339 条仍开放", "manual verification remains the delivery boundary"),
        ):
            if not re.search(pattern, section.replace("`", "")):
                issues.append(name + " " + issue)
    return issues


class VerificationSkillTests(unittest.TestCase):
    def test_current_motion_switch_scope_and_poster_collaborator_are_documented(self) -> None:
        motion = read(ROOT / "docs/WinUI动效施工文档.md")
        current = motion.split("## 2026-12-31 当前分支与复验入口", 1)[1].split("## 2026-12-27 历史分支原型", 1)[0]
        for text in ("新装和旧版升级后默认关闭", "用户主动开启", "十二组合",
                     "UiAnimationHardwareAcceleration", "GpuAnimationsEnabled", "负对照",
                     "UI 帧预约", "硬件队列证据", "原卡", "连续两帧几何",
                     "先接通、以后再优化", "不宣称已经取得稳定的进程 CPU 收益", "1 MiB", "已撤回"):
            self.assertIn(text, current)
        structure = read(ROOT / "docs/源码结构.md")
        self.assertIn("LibraryPosterTransition.cs", structure)
        self.assertIn("页面只负责接线", structure)

    @classmethod
    def setUpClass(cls) -> None:
        cls.skill = read(SKILL)
        cls.index = read(FEATURES / "README.md")
        cls.recipes = sorted(path for path in FEATURES.glob("*.md") if path.name != "README.md")
        cls.example = FEATURES / "dialogs.md"
        cls.example_text = read(cls.example)

    def test_subscription_poster_reuse_contract_and_manual_boundary(self) -> None:
        documents = {
            "recipe": read(FEATURES / "detail-view.md"),
            "animation": read(ROOT / "docs/封面关联动画.md"),
            "roles": read(ROOT / "docs/前端一致性.md"),
        }
        self.assertEqual([], subscription_poster_reuse_doc_issues(documents))

    def test_subscription_poster_reuse_rejects_weakened_contracts(self) -> None:
        documents = {
            "recipe": read(FEATURES / "detail-view.md"),
            "animation": read(ROOT / "docs/封面关联动画.md"),
            "roles": read(ROOT / "docs/前端一致性.md"),
        }
        mutations = (
            ("直接复用图片，不换图", "动画结束后换图", "user requested whole-visit source reuse"),
            ("本次详情停留一直保留来源位图", "仅飞行期间保留来源位图", "user requested whole-visit source reuse"),
            ("不取图、不解码、不替换", "照常取图解码并替换", "different-address detail cannot replace the source"),
            ("有效像素", "非空对象", "source reuse has explicit invalidation boundaries"),
            ("外部替换或清空", "忽略外部换图", "source reuse has explicit invalidation boundaries"),
            ("像素失效", "仍未失效", "source reuse has explicit invalidation boundaries"),
            ("保持来源解码尺寸", "自动升级来源解码尺寸", "reuse tradeoff and backdrop loading remain explicit"),
            ("本次停留不采纳详情封面 URL 变化", "本次停留立即采纳详情封面 URL 变化", "reuse tradeoff and backdrop loading remain explicit"),
            ("封面更新需重新进入详情", "封面更新当场生效", "reuse tradeoff and backdrop loading remain explicit"),
            ("未实屏确认视觉根因与效果", "已实屏确认视觉根因与效果", "visual root cause remains unverified"),
            ("未运行探针、Doctor 或 prove", "已经完成自动桌面验收", "manual verification remains the delivery boundary"),
            ("339 条仍开放", "339 条已关闭", "manual verification remains the delivery boundary"),
        )
        for name, content in documents.items():
            for original, replacement, issue in mutations:
                with self.subTest(name=name, original=original):
                    self.assertIn(original, content, "mutation no longer applies")
                    mutated = dict(documents)
                    mutated[name] = content.replace(original, replacement)
                    self.assertIn(name + " " + issue, subscription_poster_reuse_doc_issues(mutated))

    def test_motion_history_links_reproductions_to_a_unique_batch(self) -> None:
        branch = "codex/ui-motion-9e7f"
        archive = ROOT / "docs/archive/progress"
        notes = (section for path in (ROOT / "PROGRESS.md", *archive.glob("PROGRESS-*.md"))
                 for section in re.split(r"(?m)^# ", read(path)))
        note = next((item for item in notes if branch in item and "resume0631-red/weak" in item), "")
        self.assertRegex(note, r"旧值.*匿名夹具预置.*负对照.*全局恢复前六份匿名快照")
        self.assertRegex(note, r"play-35\.json.*play-55\.json.*Palette\.xbf.*高对比度资源模拟")
        self.assertRegex(note, r"resume0631-player/before/raw.*匿名控制句柄.*改动前")
        self.assertRegex(note, r"resume0631-reset/selected.*runtime0718-a1-scenes/selected.*14/24.*24/24.*12/12")
        self.assertRegex(note, r"library-route\.json.*索引 79.*五列变三列.*键盘焦点一致.*filter-return\.txt.*10 项")
        self.assertRegex(note, r"comparison\.json.*复原的文件摘要.*超时.*不能据文件一致判定实屏通过")
        self.assertRegex(note, r"runtime0718-b0-scenes/playback.*14/15.*超时.*32 次.*test-uosc\.log.*4 项失败")
        self.assertRegex(note, r"runtime0718-b1-scenes/playback.*精简档取消失败.*runtime0718-d0-scenes/playback.*108 × 40 DIP.*15/16.*14 处.*104/104.*104/108")
        self.assertRegex(note, r"runtime0718-b1-scenes/metadata.*14/14.*直接创建.*more-forms-r2.*三次.*超时.*无主屏图.*键鼠取消另验")
        self.assertRegex(note, r"search-pair-1100\.txt.*search-pair-760\.txt.*32 DIP.*36 DIP.*1/3.*mp-history-paging\.txt.*零写入.*31 条.*30 条.*41/42")
        self.assertRegex(note, r"search-contrast-light-Normal-screen\.png.*改前.*S01E20.*1040、600、360 DIP.*83 × 36 DIP.*移位数.*0")
        self.assertRegex(note, r"runtime0718-d0r6-scenes/selection-surfaces.*首帧前.*selection-hosts.*more-forms.*均无可用截图.*1/3")
        self.assertRegex(note, r"runtime0718-d0r4-scenes/more-forms.*空引用.*13/14.*0 DIP.*158 DIP.*命中仍通过")
        self.assertRegex(note, r"runtime0718-ds1r5-scenes/playback.*15/17.*360 DIP.*player-version-menu\.json.*player-skip-layout\.txt.*51 个位置.*1 DIP.*自然帧率")
        batch = re.search(r"待交付批次第 (\d+) 条", note)
        self.assertIsNotNone(batch)
        entries = re.split(r"(?m)^### ", read(ROOT / "docs/待交付批次.md"))
        matches = [item for item in entries if item.startswith(batch[1] + ". ")]
        self.assertEqual(len(matches), 1)
        for term in (branch, "library-return", "filter-return", "motion-preferences",
                     "design-tokens", "poster-contrast", "playback", "test-uosc.py", "more-forms",
                     "metadata", "shortcuts", "InspectMoreFormsReference", "InspectMoreFormsInput",
                     "selection-surfaces", "selection-hosts", "InspectSelectionSurfaces", "InspectSelectionHosts", "moviepilot-resources"):
            self.assertIn(term, matches[0])

    def test_skill_registers_and_routes_to_map(self) -> None:
        self.assertRegex(self.skill, r'\A---\s+name:\s*["\']?momoka-verification["\']?\s+description:\s*[^\n]+\n---')
        self.assertIn("features/README.md", self.skill)
        for section in ("Launch", "Doctor", "Drive", "Evidence", "Cleanup", "Helpers"):
            with self.subTest(section=section):
                self.assertRegex(self.skill, rf"(?m)^## {section}\s*$")

    def test_documented_lifecycle_commands_have_the_shipped_entry(self) -> None:
        helper = SKILL.parent / "scripts/control.ps1"
        self.assertTrue(helper.is_file(), "the command helper must be shipped")
        self.assertIn("scripts/control.ps1", self.skill)
        for action in ("Start", "Doctor", "Cleanup"):
            with self.subTest(action=action):
                self.assertRegex(self.skill, rf"-Action\s+{action}\b")
        self.assertIn("--probe-shell inspect --screen=-2", self.skill)
        self.assertIn("artifacts/verification", self.skill)

    def test_development_guide_routes_to_the_maintained_recipe(self) -> None:
        guide = read(ROOT / "docs/开发与验证.md")
        for target in ("../.claude/skills/momoka-verification/SKILL.md#launch",
                       "../.claude/skills/momoka-verification/features/README.md"):
            with self.subTest(target=target):
                self.assertIn(target.split("#", 1)[0], LINK.findall(guide))
        self.assertIn("tools/test-verification-control.ps1", guide)
        self.assertIn("py tools/test_verification_skill.py", guide)

    def test_player_icon_state_follows_its_own_template(self) -> None:
        roles = read(ROOT / "docs/前端一致性.md")
        guide = read(ROOT / "docs/开发与验证.md")
        self.assertRegex(roles, r"集成播放页返回、窗口和播放控制图标.*PlayerPage\.Input.*WireButtonBrushes.*本键模板"
                                r".*只改变当前按钮.*两个端点.*PlayerInkDimBrush.*红底白叉.*高对比度.*弹幕已开启")
        self.assertRegex(guide, r"PlayerPin\.cs.*playback.*620×540.*player-button-focus-screen\.png"
                                r".*十个按钮.*CommonStates.*悬停、按下、禁用.*回到普通.*player-button-ink\.txt"
                                r".*player-button-\*-pressed-screen\.png.*两个端点.*相邻按钮未变.*不代替真实按键、鼠标或读屏")

    def test_index_covers_every_seed_recipe(self) -> None:
        self.assertGreaterEqual(len(self.recipes), 3)
        self.assertLessEqual(len(self.recipes), 6)
        indexed = {link for link in LINK.findall(self.index) if link.endswith(".md") and "/" not in link}
        self.assertEqual(indexed, {path.name for path in self.recipes})
        self.assertIn("待验", self.index)
        self.assertIn("未覆盖", self.index)

    def test_all_real_recipes_have_current_controls_and_complete_structure(self) -> None:
        for path in self.recipes:
            with self.subTest(recipe=path.name):
                self.assertEqual(validate_feature(path, read(path)), [])

    def test_player_display_recipe_keeps_independent_toggles_and_evidence_boundaries(self) -> None:
        recipe = read(FEATURES / "players.md")
        self.assertIn("players.md", LINK.findall(self.index))
        self.assertEqual(validate_feature(FEATURES / "players.md", recipe), [])
        self.assertIn("`PlayerNetworkSpeedToggle`", recipe)
        self.assertIn("`PlayerFileInfoToggle`", recipe)
        self.assertRegex(recipe, r"只显示网速.*只显示文件信息.*两项都关.*两项都开")
        self.assertRegex(recipe, r"副行消失.*主标题和网速保留")
        self.assertRegex(recipe, r"电影与剧集文件信息应在标题下方.*电影组名应在片名后独立一块")
        self.assertRegex(recipe, r"长电影名缩窄窗口.*集成页.*分别显示省略号.*独占 uosc.*各自分配宽度裁切.*换到剧集后组名块消失")
        self.assertRegex(recipe, r"ASS clip 裁切.*没有主动添加省略号.*几何断言只证明分配区域不相撞")
        roles = read(ROOT / "docs/前端一致性.md")
        self.assertRegex(roles, r"电影与剧集文件信息都在标题下方副行，电影组名在片名后独立一块")
        probe = read(ROOT / "src/Momoka.Shell/ShellNavigationProbe.PlayerDisplay.cs")
        entry = read(ROOT / "src/Momoka.Shell/ShellNavigationProbe.cs")
        self.assertIn("../../../../src/Momoka.Shell/ShellNavigationProbe.PlayerDisplay.cs", LINK.findall(recipe))
        self.assertIn("播放辅助信息开关与实时网速", recipe)
        self.assertIn("播放辅助信息开关与实时网速", self.index)
        self.assertIn('CaseAsync("播放辅助信息开关与实时网速", PlayerDisplayAsync', entry)
        for evidence in ("player-display-enabled-screen.png", "player-display-file-hidden-screen.png",
                         "player-display-both-hidden-screen.png", "player-display-movie-narrow-screen.png",
                         "player-display-fullscreen-screen.png", "player-display-buffering-screen.png",
                         "player-display.txt"):
            with self.subTest(evidence=evidence):
                self.assertIn(evidence, recipe)
                self.assertIn(evidence, probe)
        self.assertNotRegex(recipe, r"player-display-(?:default|toggles)-screen\.png")
        self.assertRegex(recipe, r"playback.*假句柄.*player-display-enabled-screen\.png.*player-display-file-hidden-screen\.png.*player-display-both-hidden-screen\.png.*player-display\.txt")
        self.assertRegex(recipe, r"player-display-movie-narrow-screen\.png.*620×540.*长电影标题.*独立组名块.*下方文件信息"
                                 r".*player-display-fullscreen-screen\.png.*电影全屏布局"
                                 r".*player-display-buffering-screen\.png.*标题栏隐藏后缓冲状态单独显示网速"
                                 r".*player-display\.txt.*布局、显隐及无命中断言")
        self.assertRegex(recipe, r"不证明真实网络测速")
        self.assertRegex(recipe, r"XAML 截图不能证明独占或外部 mpv")

    def test_player_display_shortcuts_keep_current_hints_and_real_input_boundaries(self) -> None:
        recipe = read(FEATURES / "players.md")
        probe = read(ROOT / "src/Momoka.Shell/ShellNavigationProbe.PlayerDisplay.cs")
        inspect = read(ROOT / "src/Momoka.Shell/ShellNavigationProbe.Inspect.cs")
        guide = read(ROOT / "docs/弹幕与快捷键.md")
        self.assertIn("`player-display-shortcuts`", recipe)
        self.assertRegex(recipe, r"Ctrl\+N 切换实时网速、Ctrl\+F 切换文件信息.*分别改绑或解绑")
        self.assertRegex(recipe, r"菜单右侧提示同步更新.*旧用户自定义绑定优先.*新增默认键冲突.*未设置")
        self.assertRegex(recipe, r"独占菜单打开时 Ctrl\+F 保留菜单搜索.*关闭菜单后")
        self.assertRegex(recipe, r"改绑两动作.*新键生效、旧键失效.*逐项解绑.*提示清空.*菜单开关仍可用")
        self.assertIn("../../../../src/Momoka.Shell/ShellNavigationProbe.Inspect.cs", LINK.findall(recipe))
        self.assertIn('AddCheck("InspectPlayerDisplayShortcuts", "播放信息快捷键"', inspect)
        self.assertIn("await PlayerDisplayAsync(inspect: true)", inspect)
        self.assertIn("private Task PlayerDisplayAsync() => PlayerDisplayAsync(inspect: false);", probe)
        self.assertRegex(probe, r"if \(inspect\)\s*\{\s*await InspectShortcutsAsync\(\);")
        for route in ('Call(page, "ExecuteShortcut", action, key, false, false)',
                      'handle.Receive(VideoWindowContract.Shortcut, action)',
                      "ShortcutCatalog.Lookup(settings.Shortcuts.Bindings, stroke)",
                      "vm.HeadlessPlayback == native", "handle.PictureInHostWindow = previousPicture",
                      'Get<DispatcherTimer?>(vm, "_nativeShortcutLayoutTimer")',
                      "IPlaybackHandle, IPlayerControl, IPlayerHostMessages",
                      "VideoWindowContract.Parse(arguments)"):
            self.assertIn(route, probe)
        self.assertIn("row.KeyboardAcceleratorTextOverride == PlayerMenuCatalog.ShortcutTexts(settings.Shortcuts.Bindings)", probe)
        self.assertIn("new SettingsStore(paths, PassthroughSecretProtector.Instance).LoadStrict()", probe)
        self.assertIn('AutomationProperties.SetAutomationId(close, "InspectPlayerDisplayDone")', probe)
        self.assertIn("Ctrl+N → Ctrl+F → Ctrl+N → Ctrl+F", probe)
        self.assertIn("page.AddHandler(UIElement.PreviewKeyDownEvent, witness, true)", probe)
        self.assertIn("Require(args.Handled && args.Key == expectedKey", probe)
        self.assertIn("args.KeyStatus.WasKeyDown", probe)
        self.assertIn('await SaveProbeScreenAsync($"player-display-keyboard-{stage + 1}-screen.png")', probe)
        self.assertIn("catch (Exception error) { done.TrySetException(error); }", probe)
        self.assertIn("Task pendingStep = Task.CompletedTask;", probe)
        self.assertIn("void Observe(object sender, KeyRoutedEventArgs args)", probe)
        self.assertNotIn("async void Observe", probe)
        self.assertIn("pendingStep = CheckKeyAsync(args);", probe)
        self.assertIn("async Task CheckKeyAsync(KeyRoutedEventArgs args)", probe)
        self.assertRegex(probe, r"finally\s*\{\s*page.RemoveHandler\(UIElement.PreviewKeyDownEvent, witness\);"
                                r"\s*//[^\n]*\n\s*try \{ await pendingStep; \}"
                                r"\s*finally \{ _root.Children.Remove\(close\); \}")
        self.assertRegex(recipe, r"player-display-keyboard-1-screen\.png.*player-display-keyboard-4-screen\.png.*player-display\.txt")
        self.assertRegex(recipe, r"ExecuteShortcut.*IPlayerHostMessages.*不能记为真实输入或真实独占窗口")
        self.assertIn("native-input=false native-window=false", probe)
        self.assertRegex(guide, r"Ctrl \+ N.*切换实时网速.*Ctrl \+ F.*切换文件信息.*分别改绑或解绑")
        self.assertRegex(guide, r"菜单右侧的快捷键提示随改绑或解绑同步.*旧用户自定义绑定优先")
        self.assertIn("Ctrl + F 保留菜单搜索", guide)

    def test_standalone_player_display_recipe_matches_sampling_and_restore_contract(self) -> None:
        recipe = read(FEATURES / "players.md")
        probe = read(ROOT / "src/Momoka.Shell/StandalonePlaybackProbe.cs")
        self.assertIn("../../../../src/Momoka.Shell/StandalonePlaybackProbe.cs", LINK.findall(recipe))
        self.assertRegex(recipe, r"青色样片暂停后.*2600ms.*momoka-subline.*momoka-player-display"
                                 r".*隐藏负对照、电影独立组名块与副行、剧集副行和关闭文件信息")
        for evidence in ("standalone-player-display-movie-screen.png", "standalone-player-display-episode-screen.png",
                         "standalone-player-display-file-hidden-screen.png", "standalone-player-display.txt"):
            with self.subTest(evidence=evidence):
                self.assertIn(evidence, recipe)
                self.assertIn(evidence, probe)
        self.assertRegex(recipe, r"主屏和本轮窗口.*至少增加 24 个亮像素.*相差至多 6 个亮像素"
                                 r".*电影独立组名块.*上行.*至少增加 24 个亮像素"
                                 r".*可读性、裁切与按钮避让仍须审阅本轮实屏.*不以亮像素数代替文字语义或精确几何验收"
                                 r".*清空文件信息并恢复默认显示状态.*不覆盖网速读数、网速开关可见差异、真实菜单或物理输入")
        self.assertIn("TimeSpan.FromMilliseconds(2600) - displayWatch.Elapsed", probe)
        sample = probe.split("async Task CheckPlayerDisplayAsync(", 1)[1].split("async Task CheckSkipAsync(", 1)[0]
        self.assertIn("RequireSampleWindow(window)", sample)
        self.assertIn("CompositionPlaybackProbe.BrightPixels(window, top)", sample)
        self.assertIn("CompositionPlaybackProbe.BrightPixels(window, lower)", sample)
        self.assertIn('FrameAsync("hidden-baseline", null)', sample)
        self.assertIn('const string subline = "3.2 GB · 1920×1080 · H.264 · AAC";', sample)
        self.assertIn('VideoWindowContract.Subline, subline, fileGroup', sample)
        self.assertIn('VideoWindowContract.Subline, subline + " · " + fileGroup', sample)
        self.assertIn("movie.Lower >= Math.Max(baseline.Lower, hidden.Lower) + 24", sample)
        self.assertIn("episode.Lower >= Math.Max(baseline.Lower, hidden.Lower) + 24", sample)
        self.assertIn("movie.Top >= Math.Max(baseline.Top, Math.Max(episode.Top, hidden.Top)) + 24", sample)
        self.assertIn("Math.Abs(episode.Top - baseline.Top) <= 6", sample)
        self.assertIn("Math.Abs(hidden.Top - baseline.Top) <= 6", sample)
        self.assertIn("Math.Abs(hidden.Lower - baseline.Lower) <= 6", sample)
        self.assertNotIn("Math.Abs(movie.Lower - baseline.Lower) <= 6", sample)
        self.assertIn('SetPropertyAsync("title", "Momoka-Standalone-Display", token)', sample)
        self.assertIn("(int)Math.Floor(34 * scale)", sample)
        restore = sample.split("finally", 1)[1]
        self.assertIn('SetPropertyAsync("title", previousTitle, token)', restore)
        self.assertIn('VideoWindowContract.Subline, ""', restore)
        self.assertIn('VideoWindowContract.PlayerDisplay, "yes", "yes", "no"', restore)
        self.assertIn('"set-min-visibility", "0", "top_bar"', restore)
        self.assertIn('Trace($"失败：{error.GetType().Name}：{error.Message}")', sample)
        self.assertIn("TimeSpan.FromSeconds(75)", probe)

    def test_moviepilot_detail_recipe_covers_cancel_search_and_evidence_limits(self) -> None:
        detail = read(FEATURES / "detail-view.md")
        self.assertRegex(self.index, r"\(detail-view\.md\).*`InspectMoviePilotDetail`")
        self.assertIn("`mp-subscription-detail`", detail)
        entry = next((line for line in detail.splitlines() if "InspectMoviePilotDetail" in line), "")
        self.assertLessEqual({"InspectMoviePilotDetail", "搜索资源", "更多"}, set(HANDLE.findall(entry)))
        self.assertIn("MoviePilotSubscriptionPage.xaml", entry)

        drive, limits = detail.split("## Driving it with Computer Use", 1)[1].split("## Gotchas", 1)
        self.assertRegex(drive, r"MoviePilot.*选季.*关闭.*重开.*取消.*可用")
        self.assertRegex(drive, r"搜索资源.*搜索字幕.*取消.*选站.*菜单")
        self.assertRegex(limits, r"MP 订阅操作.*搜索页.*MP 订阅详情.*结束检查.*没有可播放")
        self.assertRegex(drive, r"封面右侧的入库徽标")
        self.assertRegex(drive, r"搜索资源.*主操作.*文件统计.*展开.*筛选")
        self.assertRegex(drive, r"拖动.*窗口.*中间帧.*detail-drag")
        self.assertRegex(limits, r"`moviepilot-subscription-detail`.*封面在左.*右侧徽标.*顶边.*首个可播.*电影.*刷新")
        self.assertIn("统计失败", limits)
        self.assertIn("同一行", limits)
        self.assertRegex(limits, r"`moviepilot`.*零入库.*字幕")
        self.assertRegex(limits, r"(?:不|禁止|勿).*探针.*人工输入.*真实播放")

    def test_moviepilot_poster_recipe_covers_real_uia_and_evidence(self) -> None:
        recipe = read(FEATURES / "detail-view.md")
        self.assertEqual(moviepilot_poster_doc_issues(self.index, recipe), [])
        for case in ("mp-popular-loading", "mp-popular-navigation", "mp-subscription-connected"):
            self.assertIn("- `" + case + "`", recipe)
        self.assertLessEqual({"PopularTabButton", "DetailTabButton", "SubscriptionCover"}, set(HANDLE.findall(recipe)))
        source = read(ROOT / "src/Momoka.Shell/ShellNavigationProbe.SubscriptionPopular.cs")
        registration = read(ROOT / "src/Momoka.Shell/ShellNavigationProbe.cs")
        self.assertRegex(registration, r'CaseAsync\("MoviePilot 热门订阅封面常态显示与打开详情", MoviePilotPopularPosterAsync, \d+, ShellProbeSections\.MoviePilot\)')
        for symbol in ("CheckPopularLoadingAsync", "CheckPopularNavigationAsync",
                       "CheckSubscriptionPosterConnectedAsync", "MoviePilotPosterTransition.Observe",
                       "mp-popular-loading-shimmer.json", "mp-popular-navigation.json",
                       "mp-subscription-connected.json", "mp-subscription-connected-handoff-screen.png"):
            with self.subTest(symbol=symbol):
                self.assertTrue(symbol in source, f"missing probe symbol or evidence file: {symbol}")

    def test_moviepilot_poster_recipe_rejects_missing_route_and_overclaims(self) -> None:
        recipe = read(FEATURES / "detail-view.md")
        for original, replacement, issue in (
            ("#moviepilot-热门加载与订阅海报进详情", "#其他", "moviepilot poster map"),
            ("UIA Toggle", "程序设置选中", "popular production route"),
            ("PosterWall", "PopularView", "subscription production route"),
            ("不能代替此入口", "可以代替此入口", "moviepilot seed boundary"),
            ("-SingleScreen", "-DualScreen", "moviepilot command"),
            ("三列发生变化", "一列发生变化", "popular loading outcomes"),
            ("prepared=false", "prepared=true", "popular ordinary navigation"),
            ("终态唯一", "终态可重复", "subscription connected outcomes"),
            ("动画完成后同图持续保留", "动画完成后换成新位图", "subscription connected outcomes"),
            ("同地址不重复取图或解码", "同地址仍重复取图和解码", "subscription connected outcomes"),
            ("服务写入为零", "服务写入不限", "subscription fallback outcomes"),
            ("mp-subscription-connected-handoff-screen.png", "stale-handoff.png",
             "moviepilot evidence file: mp-subscription-connected-handoff-screen.png"),
            ("UIA 自动化不证明物理键鼠或读屏", "UIA 自动化证明物理键鼠和读屏", "moviepilot evidence limits"),
        ):
            with self.subTest(original=original):
                self.assertTrue(original in self.index or original in recipe, f"mutation no longer applies: {original}")
                self.assertIn(issue, moviepilot_poster_doc_issues(self.index.replace(original, replacement),
                                                                 recipe.replace(original, replacement)))

    def test_moviepilot_poster_recipe_rejects_obsolete_popular_connected_scope(self) -> None:
        recipe = read(FEATURES / "detail-view.md")
        for obsolete in ("mp-popular-connected.json", "CheckPopularConnectedAsync"):
            with self.subTest(obsolete=obsolete):
                self.assertIn("obsolete popular connected scope",
                              moviepilot_poster_doc_issues(self.index, recipe + "\n" + obsolete))

    def test_moviepilot_current_docs_agree_on_subscription_detail_scope(self) -> None:
        cover = read(ROOT / "docs/封面关联动画.md")
        roles = read(ROOT / "docs/前端一致性.md")
        structure = read(ROOT / "docs/源码结构.md")
        for document in (cover, roles, structure):
            with self.subTest(document=document[:30]):
                self.assertIn("订阅库「详情」", document)
                self.assertRegex(document, r"热门[^。\n]*普通导航")
        self.assertNotIn("### 热门订阅进入 MoviePilot 详情", cover)
        self.assertRegex(cover, r"SubscriptionCover.*MoviePilotPosterTransition")
        self.assertIn("ImagePending", cover)
        self.assertRegex(structure, r"MoviePilotSubscriptionPosterWallView\.xaml\.cs.*MoviePilotPosterTransition\.cs")

    def test_moviepilot_scope_correction_keeps_first_validation_historical(self) -> None:
        for path in (ROOT / "PROGRESS.md", ROOT / "docs/待交付批次.md"):
            document = read(path)
            with self.subTest(path=path.name):
                self.assertRegex(document, r"范围更正.*热门.*加载.*订阅库「详情」")
                self.assertRegex(document, r"6305e9c6.*旧.*43/43.*不能.*新范围")
                self.assertRegex(document, r"新范围验证.*mp-popular-navigation\.json.*mp-subscription-connected\.json")

    def test_subscription_continuity_architecture_docs_cover_current_lifecycle(self) -> None:
        documents = {
            "cover": read(ROOT / "docs/封面关联动画.md"),
            "structure": read(ROOT / "docs/源码结构.md"),
        }
        self.assertEqual(subscription_continuity_architecture_doc_issues(documents), [])

    def test_subscription_continuity_architecture_docs_reject_stale_contracts(self) -> None:
        documents = {
            "cover": read(ROOT / "docs/封面关联动画.md"),
            "structure": read(ROOT / "docs/源码结构.md"),
        }
        for name in documents:
            for original, replacement, issue in (
                ("HomePage", "OtherPage", "home subscription entry"),
                ("MoviePilotSubscriptionsView", "OtherSubscriptionsView", "home subscription entry"),
                ("CancelForNavigation", "CancelImmediately", "navigation cancellation retains presentation"),
                ("取消", "继续", "navigation cancellation retains presentation"),
                ("权限", "状态", "navigation cancellation retains presentation"),
                ("保留", "清空", "navigation cancellation retains presentation"),
                ("已解码封面", "未到封面", "navigation cancellation retains presentation"),
                ("Attach", "Reuse", "final presentation cleanup"),
                ("Release", "Detach", "final presentation cleanup"),
                ("SubscriptionConnectedShellAsync", "DirectPrepare", "shell continuity probe roles"),
                ("ConnectedPosterContinuity", "ReceiptOnly", "shell continuity probe roles"),
                ("稳定有图", "只有缺图", "stable full screen capture"),
                ("UIA", "内部调用", "stable full screen capture"),
                ("落位后同图持续保留", "落位后替换新图", "stable full screen capture"),
                ("刚到图", "等待稳定", "arrival excludes continuity"),
                ("不跑连续采样", "也跑连续采样", "arrival excludes continuity"),
                ("不能充当连续性通过", "可以充当连续性通过", "arrival excludes continuity"),
                ("本轮开发件 8 态", "本轮开发件 1 态", "development pass and candidate pending"),
                ("连续采样通过", "连续采样待验", "development pass and candidate pending"),
                ("候选连续性仍未验证", "候选连续性已经通过", "development pass and candidate pending"),
            ):
                with self.subTest(name=name, original=original):
                    self.assertTrue(original in documents[name], "mutation no longer applies: " + original)
                    mutated = dict(documents)
                    mutated[name] = documents[name].replace(original, replacement)
                    self.assertIn(name + " " + issue, subscription_continuity_architecture_doc_issues(mutated))
        mutated = dict(documents)
        self.assertIn("d414b63a", documents["cover"])
        mutated["cover"] = documents["cover"].replace("d414b63a", "current-result")
        self.assertIn("cover historical native evidence boundary",
                      subscription_continuity_architecture_doc_issues(mutated))

    def test_subscription_continuity_docs_cover_home_wall_and_current_evidence(self) -> None:
        documents = {
            "progress": read(ROOT / "PROGRESS.md"),
            "batches": read(ROOT / "docs/待交付批次.md"),
            "recipe": read(FEATURES / "detail-view.md"),
            "readme": read(ROOT / "README.md"),
            "roles": read(ROOT / "docs/前端一致性.md"),
        }
        self.assertEqual(subscription_continuity_doc_issues(documents), [])

    def test_subscription_continuity_docs_reject_stale_scope_and_overclaims(self) -> None:
        documents = {
            "progress": read(ROOT / "PROGRESS.md"),
            "batches": read(ROOT / "docs/待交付批次.md"),
            "recipe": read(FEATURES / "detail-view.md"),
            "readme": read(ROOT / "README.md"),
            "roles": read(ROOT / "docs/前端一致性.md"),
        }
        for name, original, replacement, issue in (
            ("readme", "主页订阅", "其他入口", "readme subscription entry scope"),
            ("roles", "共用媒体库的连接动画生命周期", "使用独立动画", "roles subscription entry scope"),
            ("readme", "普通导航", "关联导航", "readme popular ordinary navigation"),
            ("progress", "候选连续性仍未验证", "候选连续性已经通过", "progress development pass and candidate pending"),
            ("batches", "335 条仍开放", "335 条已关闭", "batches open batch"),
            ("progress", "历史，不能代表本轮", "本轮最终验收", "progress historical evidence boundary"),
            ("recipe", "保留源卡片集合与已解码", "清空源卡片集合与已解码", "recipe retained source presentation"),
            ("recipe", "再次 Attach 或最终 Release 时才清", "离页时立即清", "recipe final presentation release"),
            ("recipe", "SubscriptionConnectedShellAsync", "直接调用 Prepare", "shell production entries"),
            ("recipe", "落位后同图持续保留", "等待高清图请求开始", "shell capture interval"),
            ("recipe", "mp-subscription-shell-connected.json", "stale-connected.json", "shell continuity artifacts"),
            ("recipe", "不代表穷尽 DWM 呈现帧或自然帧率", "证明所有帧与自然帧率", "sampled evidence boundary"),
        ):
            with self.subTest(name=name, original=original):
                self.assertIn(original, documents[name], "mutation no longer applies")
                mutated = dict(documents)
                mutated[name] = documents[name].replace(original, replacement)
                self.assertIn(issue, subscription_continuity_doc_issues(mutated))

    def test_subscription_continuity_protocol_rejects_weakened_evidence(self) -> None:
        documents = {
            "progress": read(ROOT / "PROGRESS.md"),
            "batches": read(ROOT / "docs/待交付批次.md"),
            "recipe": read(FEATURES / "detail-view.md"),
            "readme": read(ROOT / "README.md"),
            "roles": read(ROOT / "docs/前端一致性.md"),
        }
        for name, original, replacement, issue in (
            ("recipe", "稳定有图", "仅缺图", "both source arrival states"),
            ("recipe", "刚到图", "等待图片稳定", "both source arrival states"),
            ("recipe", "真实淡入", "人工设置透明度", "immediate real arrival click"),
            ("recipe", "立即 UIA", "等待淡入结束后 UIA", "immediate real arrival click"),
            ("recipe", "独立投影", "由采样估计", "independent control geometry"),
            ("recipe", "不能用首末采样反推", "可以用首末采样反推", "independent control geometry"),
            ("recipe", "系统动画有效", "系统关闭动画", "effective full native requirement"),
            ("recipe", "不能冒充 Full 通过", "可以冒充 Full 通过", "effective full native requirement"),
            ("recipe", "25 ms", "100 ms", "fixed capture gap ceiling"),
            ("recipe", "上限不放宽", "上限可以放宽", "fixed capture gap ceiling"),
            ("recipe", "采屏先于 UIA Invoke", "采屏晚于 UIA Invoke", "stable full capture interval"),
            ("recipe", "sourceSurface.Opacity < 1", "sourceSurface.Opacity == 1", "arrival immediate handoff observations"),
            ("recipe", "落位后同图持续保留", "落位后换成新位图", "arrival immediate handoff observations"),
            ("recipe", "刚到图不跑连续采样", "刚到图也跑连续采样", "arrival evidence excludes continuity"),
            ("recipe", "不能充当连续性通过", "可以充当连续性通过", "arrival evidence excludes continuity"),
            ("recipe", "时钟开始前", "时钟开始后", "prepared frame evidence limits"),
            ("recipe", "256 个独立像素帧", "256 帧共用一个缓冲", "prepared frame evidence limits"),
            ("recipe", "仅限制预分配", "限制全部采样", "prepared frame evidence limits"),
            ("recipe", "耗尽后继续分配", "耗尽后停止采样", "prepared frame evidence limits"),
            ("progress", "43/44", "44/44", "progress first native failure"),
            ("batches", "42/44", "44/44", "batches second native unverified"),
            ("progress", "Gravity", "其他配置", "progress second native unverified"),
            ("batches", "大间隙", "正常间隙", "batches second native unverified"),
            ("progress", "Chrome", "无其他窗口", "progress occluded cancellation case"),
            ("batches", "67/67", "68/68", "batches subscription identity evidence"),
        ):
            with self.subTest(name=name, original=original):
                self.assertTrue(original in documents[name], "mutation no longer applies: " + original)
                mutated = dict(documents)
                mutated[name] = documents[name].replace(original, replacement)
                self.assertIn(issue, subscription_continuity_doc_issues(mutated))

    def test_subscription_continuity_docs_reject_inflated_offline_results(self) -> None:
        documents = {
            "progress": read(ROOT / "PROGRESS.md"),
            "batches": read(ROOT / "docs/待交付批次.md"),
            "recipe": read(FEATURES / "detail-view.md"),
            "readme": read(ROOT / "README.md"),
            "roles": read(ROOT / "docs/前端一致性.md"),
        }
        mutations = (
            ("226/226", "227/227", "exact connected count"),
            ("226/226", "Connected 新数字待定", "exact connected count"),
            ("226/226", "226/226，Connected 999/999", "exact connected count"),
            ("226/226，失败 0、跳过 0", "226/226，失败 1、跳过 0", "connected result evidence"),
            ("226/226，失败 0、跳过 0", "226/226，失败 0、跳过 1", "connected result evidence"),
            ("continuity-projection-green.log", "continuity-native-v4-build.log", "connected result evidence"),
            ("v4 Shell Release/x64", "v3 Shell Release/x64", "v4 shell build evidence"),
            ("v4 Shell Release/x64", "v4 Shell Debug/x64", "v4 shell build evidence"),
            ("构建 0 警告、0 错误", "构建 1 警告、0 错误", "v4 shell build evidence"),
            ("构建 0 警告、0 错误", "构建 0 警告、1 错误", "v4 shell build evidence"),
            ("continuity-native-v4-build.log", "continuity-projection-green.log", "v4 shell build evidence"),
            ("这些离线与编译结果不代表原生连续性通过",
             "这些离线与编译结果代表原生连续性通过", "offline native evidence boundary"),
        )
        for name in ("progress", "batches"):
            for original, replacement, issue in mutations:
                with self.subTest(name=name, original=original, replacement=replacement):
                    self.assertTrue(original in documents[name], "mutation no longer applies: " + original)
                    mutated = dict(documents)
                    mutated[name] = documents[name].replace(original, replacement)
                    self.assertIn(name + " " + issue, subscription_continuity_doc_issues(mutated))

    def test_subscription_capture_diagnostic_docs_keep_current_and_historical_evidence(self) -> None:
        documents = {
            "progress": read(ROOT / "PROGRESS.md"),
            "batches": read(ROOT / "docs/待交付批次.md"),
        }
        self.assertEqual(subscription_capture_diagnostic_doc_issues(documents), [])

    def test_subscription_capture_diagnostic_docs_reject_false_native_green(self) -> None:
        documents = {
            "progress": read(ROOT / "PROGRESS.md"),
            "batches": read(ROOT / "docs/待交付批次.md"),
        }
        for name in documents:
            for original, replacement, issue in (
                ("43/44", "44/44", "v5 native remains unverified"),
                ("invalid-or-unstable-capture", "sampled-marker-continuous", "v5 native remains unverified"),
                ("仍未验证", "已经通过", "v5 native remains unverified"),
                ("首 3 帧", "首 0 帧", "v5 unstable raw frames"),
                ("305 ms", "没有后续不稳定帧", "v5 unstable raw frames"),
                ("Stable=false", "Stable=true", "v5 unstable raw frames"),
                ("未保留", "完整保留", "v5 missing diagnostic boundary"),
                ("不能定位", "已经定位", "v5 missing diagnostic boundary"),
                ("MotionCaptureBounds", "事后估计位置", "v6 raw geometry and unchanged evaluator"),
                ("before/after", "单次估计", "v6 raw geometry and unchanged evaluator"),
                ("全帧、不筛选", "筛除不稳定帧", "v6 raw geometry and unchanged evaluator"),
                ("25 ms 门槛不变", "100 ms 门槛放宽", "v6 raw geometry and unchanged evaluator"),
                ("本轮开发件 8 态", "本轮开发件 1 态", "v7 development pass and candidate pending"),
                ("候选连续性仍未验证", "候选连续性已经通过", "v7 development pass and candidate pending"),
                ("v6 Shell Release/x64 构建 0 警告、0 错误", "v6 Shell Release/x64 构建 1 警告、0 错误", "v6 shell build evidence"),
                ("continuity-native-v6-build.log", "continuity-native-v4-build.log", "v6 shell build evidence"),
                ("-2147024846", "0", "v6 launch failure boundary"),
                ("未产生本轮唯一日志", "已有本轮完整日志", "v6 launch failure boundary"),
                ("未执行新原生用例", "已经执行新原生用例", "v6 launch failure boundary"),
                ("不能判为产品动画失败或通过", "产品动画已经通过", "v6 launch failure boundary"),
                ("真实绝对路径", "旧启动方式", "v6 launch failure boundary"),
                ("109/109", "110/110", "diagnostic targeted test evidence"),
                ("continuity-diagnostic-green.log", "continuity-bounds-red.log", "diagnostic targeted test evidence"),
                ("主测诊断编译 0 警告、0 错误", "主测诊断编译 1 警告、0 错误", "diagnostic main build evidence"),
                ("continuity-diagnostic-main-build.log", "continuity-native-v4-build.log", "diagnostic main build evidence"),
                ("shell-probe-20261230-045458849-15488", "shell-probe-old-run", "v6 real run identity"),
                ("98 帧", "99 帧", "v6 wall sampled pass"),
                ("22 个中段", "0 个中段", "v6 wall sampled pass"),
                ("24.6971 ms", "30 ms", "v6 wall sampled pass"),
                ("60 帧", "61 帧", "v6 home capture remains unverified"),
                ("13 个中段", "0 个中段", "v6 home capture remains unverified"),
                ("capture-gap-exceeds-limit", "sampled-marker-continuous", "v6 home capture remains unverified"),
                ("119.1084/108.1416/133.4891 ms", "无超限捕获", "v6 slow capture measurements"),
                ("133.4971 ms", "13 ms", "v6 slow capture measurements"),
                ("前后几何一致", "前后几何变化", "v6 geometry and cause boundary"),
                ("点击前", "点击后", "v6 geometry and cause boundary"),
                ("不能归因 GC", "已经归因 GC", "v6 geometry and cause boundary"),
                ("订阅库四态", "全部八态", "v6 partial native execution"),
                ("主页后 3 态因断言中止而未执行", "主页后 3 态均已通过", "v6 partial native execution"),
                ("v6 全分区最终 44 项、43 过、1 红", "v6 全分区最终 44 项、44 过、0 红", "v6 final partition boundary"),
                ("continuity-debug-v6-retry/summary.json", "continuity-debug-v5/summary.json", "v6 final partition boundary"),
                ("ReadBoundsMs", "ReadBoundsEstimate", "v7 read only capture stages"),
                ("AfterBoundsMs", "AfterBoundsEstimate", "v7 read only capture stages"),
                ("只读诊断", "自动跳过慢帧", "v7 read only capture stages"),
                ("不改变像素和稳定判定", "修改像素和稳定判定", "v7 read only capture stages"),
                ("44 项、43 过、1 败", "44 项、44 过、0 败", "capture stage red evidence"),
                ("continuity-capture-stage-red.log", "continuity-capture-stage-green.log", "capture stage red evidence"),
                ("110/110", "111/111", "capture stage targeted green evidence"),
                ("continuity-capture-stage-green.log", "continuity-capture-stage-red.log", "capture stage targeted green evidence"),
                ("阶段诊断主测编译 0 警告、0 错误", "阶段诊断主测编译 1 警告、0 错误", "capture stage build boundary"),
                ("不能代替 v7 原生验收", "可代替 v7 原生验收", "capture stage build boundary"),
                ("335 条仍开放", "335 条已关闭", "diagnostic batch remains open"),
            ):
                with self.subTest(name=name, original=original):
                    self.assertIn(original, documents[name], "mutation no longer applies")
                    mutated = dict(documents)
                    mutated[name] = documents[name].replace(original, replacement)
                    self.assertIn(name + " " + issue, subscription_capture_diagnostic_doc_issues(mutated))

    def test_subscription_v7_docs_reject_changed_native_measurements_and_delivery_claims(self) -> None:
        documents = {
            "progress": read(ROOT / "PROGRESS.md"),
            "batches": read(ROOT / "docs/待交付批次.md"),
        }
        mutations = (
            ("shell-probe-20261230-050736700-19372", "shell-probe-old", "v7 final partition evidence"),
            ("8 态全部通过", "5 态全部通过", "v7 final partition evidence"),
            ("整分区最终 44/44", "整分区最终 43/44", "v7 final partition evidence"),
            ("失败 0、退出 0", "失败 1、退出 0", "v7 final partition evidence"),
            ("失败 0、退出 0", "失败 0、退出 1", "v7 final partition evidence"),
            ("screenFailure=false", "screenFailure=true", "v7 final partition evidence"),
            ("continuity-debug-v7/summary.json", "continuity-debug-v6-retry/summary.json", "v7 final partition evidence"),
            ("161 帧、42 个中段", "162 帧、42 个中段", "v7 wall sampled evidence"),
            ("17.7031 ms", "27.7031 ms", "v7 wall sampled evidence"),
            ("17.6900 ms", "27.6900 ms", "v7 wall sampled evidence"),
            ("119 帧、42 个中段", "120 帧、42 个中段", "v7 home sampled evidence"),
            ("8.6134 ms", "28.6134 ms", "v7 home sampled evidence"),
            ("8.6051 ms", "28.6051 ms", "v7 home sampled evidence"),
            ("arrivalRunningAtClick", "arrivalWasIdleAtClick", "v7 arrival evidence boundary"),
            ("arrivalStoppedByPreparation", "arrivalContinuedDuringPreparation", "v7 arrival evidence boundary"),
            ("不跑连续采样", "也跑连续采样", "v7 arrival evidence boundary"),
            ("打开与读取各一次", "重复打开与读取", "v7 fallback evidence"),
            ("零服务写入", "允许服务写入", "v7 fallback evidence"),
            ("v7 Shell Release/x64 构建 0 警告、0 错误", "v7 Shell Release/x64 构建 1 警告、0 错误", "v7 shell build identity"),
            ("2:37.38", "2:51.30", "v7 shell build identity"),
            ("continuity-native-v7-build.log", "continuity-native-v6-build.log", "v7 shell build identity"),
            ("9A5B3B9E7FFBFF2EC58C4BB7EE41006030D03842FD5B45331F14ED5B8485F337", "OLD-SHA", "v7 shell build identity"),
            ("v7 架构 17/17", "v7 架构 16/17", "v7 architecture evidence"),
            ("continuity-stage-final-architecture.log", "continuity-stage-architecture.log", "v7 architecture evidence"),
        )
        for name, content in documents.items():
            for original, replacement, issue in mutations:
                with self.subTest(name=name, original=original):
                    self.assertIn(original, content, "mutation no longer applies")
                    mutated = dict(documents)
                    mutated[name] = content.replace(original, replacement)
                    self.assertIn(name + " " + issue, subscription_capture_diagnostic_doc_issues(mutated))

    def test_subscription_candidate_failures_preserve_native_evidence_boundaries(self) -> None:
        documents = {
            "progress": read(ROOT / "PROGRESS.md"),
            "batches": read(ROOT / "docs/待交付批次.md"),
        }
        self.assertEqual(subscription_candidate_failure_doc_issues(documents), [])

    def test_subscription_candidate_failures_reject_overclaims_and_changed_measurements(self) -> None:
        documents = {
            "progress": read(ROOT / "PROGRESS.md"),
            "batches": read(ROOT / "docs/待交付批次.md"),
        }
        mutations = (
            ("f70af26178c63e21613e6d0efd623dd36e07bb8d", "old-commit", "published candidate identity"),
            ("546 文件", "547 文件", "published candidate identity"),
            ("shell-probe-20261230-052631970-11396", "old-run", "first candidate partition failure"),
            ("continuity-candidate-f70af261/summary.json", "old-summary.json", "first candidate partition failure"),
            ("19.9518 ms", "29.9518 ms", "first candidate sampled results"),
            ("151.2335 ms", "15.2335 ms", "first candidate sampled results"),
            ("shell-probe-20261230-053652181-3748", "old-run", "retry candidate partition failure"),
            ("失败 1、退出 1", "失败 0、退出 0", "retry candidate partition failure"),
            ("16.0633 ms", "26.0633 ms", "retry candidate sampled results"),
            ("155.4231 ms", "15.4231 ms", "retry candidate sampled results"),
            ("主页后 3 态因断言中止而未执行", "主页后 3 态已经通过", "candidate partial execution"),
            ("不能记为候选 8 态通过", "可以记为候选 8 态通过", "candidate partial execution"),
            ("151.2240/155.4153 ms", "没有慢捕获", "candidate diagnostic cause boundary"),
            ("151.0011/155.2490 ms", "没有慢复制", "candidate diagnostic cause boundary"),
            ("不能确定唯一根因", "已经确定唯一根因", "candidate diagnostic cause boundary"),
            ("continuity-candidate-retry-log-review.json", "old-review.json", "candidate raw evidence retention"),
            ("Doctor 5 项", "Doctor 4 项", "ordinary startup evidence boundary"),
            ("prove 11 项", "prove 10 项", "ordinary startup evidence boundary"),
            ("1729 ms", "1000 ms", "ordinary startup evidence boundary"),
            ("501.9 MB", "400 MB", "ordinary startup evidence boundary"),
            ("不能代替新候选启动与快捷方式", "可以代替新候选启动与快捷方式", "ordinary startup evidence boundary"),
            ("256 个独立像素帧", "128 个独立像素帧", "frame buffer evidence boundary"),
            ("真实采屏时钟前", "真实采屏时钟后", "frame buffer evidence boundary"),
            ("每个缓冲只交出一次", "复用已保留帧", "frame buffer evidence boundary"),
            ("128 MiB 只限预分配", "128 MiB 限制全部采样", "frame buffer evidence boundary"),
            ("耗尽后继续分配并保留全部帧", "耗尽后停止采样", "frame buffer evidence boundary"),
            ("不滤帧", "筛除慢帧", "frame buffer evidence boundary"),
            ("缓冲红测 52 项、44 过、8 败、0 跳过", "缓冲红测全部通过", "frame buffer targeted regression evidence"),
            ("三组 92/92", "三组 93/93", "frame buffer targeted regression evidence"),
            ("四组 118/118", "四组 119/119", "frame buffer targeted regression evidence"),
            ("green-build.log", "red-build.log", "frame buffer targeted regression evidence"),
            ("缓冲 Shell 构建 0 警告、0 错误", "缓冲 Shell 构建 1 警告、0 错误", "frame buffer shell validation evidence"),
            ("2:29.19", "2:30.00", "frame buffer shell validation evidence"),
            ("格式检查 exit 0", "格式检查 exit 1", "frame buffer shell validation evidence"),
            ("architecture-with-shell.log", "architecture-old.log", "frame buffer shell validation evidence"),
            ("不计作用例失败", "计作用例失败", "frame buffer shell validation evidence"),
            ("新双候选仍待构建与实屏验证", "新双候选已经通过", "replacement candidate remains pending"),
            ("335 条仍开放", "335 条已关闭", "replacement candidate remains pending"),
        )
        for name, content in documents.items():
            for original, replacement, issue in mutations:
                with self.subTest(name=name, original=original):
                    self.assertIn(original, content, "mutation no longer applies")
                    mutated = dict(documents)
                    mutated[name] = content.replace(original, replacement)
                    self.assertIn(name + " " + issue, subscription_candidate_failure_doc_issues(mutated))

    def test_subscription_prepared_candidate_preserves_failure_and_probe_limits(self) -> None:
        documents = {
            "progress": read(ROOT / "PROGRESS.md"),
            "batches": read(ROOT / "docs/待交付批次.md"),
            "recipe": read(FEATURES / "detail-view.md"),
        }
        self.assertEqual(subscription_prepared_candidate_doc_issues(documents), [])

    def test_subscription_prepared_candidate_rejects_overclaims_and_changed_limits(self) -> None:
        documents = {
            "progress": read(ROOT / "PROGRESS.md"),
            "batches": read(ROOT / "docs/待交付批次.md"),
            "recipe": read(FEATURES / "detail-view.md"),
        }
        shared_mutations = (
            ("250.294921875 MiB", "125.1474609375 MiB", "explicit preparation memory cost"),
            ("250.330322265625 MiB", "125.1651611328125 MiB", "explicit preparation memory cost"),
            ("不是总采样内存上限", "是总采样内存上限", "explicit preparation memory cost"),
            ("不强制或禁止 GC", "采样期间禁止 GC", "retained pools and unchanged sampling"),
            ("unavailable", "0", "native failure stage boundary"),
            ("不能据此确定根因", "已经确定根因", "native failure stage boundary"),
        )
        history_mutations = (
            ("40afb2768d5ec89927d1f2655ac029d27190d8c6", "old-commit", "prepared candidate identity"),
            ("546 文件", "547 文件", "prepared candidate identity"),
            ("shell-probe-20261230-061037508-7804", "old-run", "prepared candidate final partition failure"),
            ("42/44", "44/44", "prepared candidate final partition failure"),
            ("失败 2、退出 1", "失败 0、退出 0", "prepared candidate final partition failure"),
            ("8.1261 ms", "18.1261 ms", "prepared candidate sampled results"),
            ("114.0110 ms", "14.0110 ms", "prepared candidate sampled results"),
            ("112 帧、43 个中段、0 空白", "112 帧、43 个中段、1 空白", "prepared candidate sampled results"),
            ("5 份回执", "8 份回执", "prepared candidate partial execution"),
            ("主页后 3 态因断言中止而未执行", "主页后 3 态已经通过", "prepared candidate partial execution"),
            ("不能记为候选 8 态通过", "可以记为候选 8 态通过", "prepared candidate partial execution"),
            ("索引 66", "索引 67", "prepared candidate diagnostic cause boundary"),
            ("114.0030 ms", "14.0030 ms", "prepared candidate diagnostic cause boundary"),
            ("113.7372 ms", "13.7372 ms", "prepared candidate diagnostic cause boundary"),
            ("不能确定唯一根因", "已经确定唯一根因", "prepared candidate diagnostic cause boundary"),
            ("未见缓冲耗尽证据", "已证明缓冲耗尽", "prepared candidate allocation and event limits"),
            ("同一事件", "两个事件", "prepared candidate allocation and event limits"),
            ("Win32Exception(6)", "Win32Exception(0)", "sidebar native failure uncertainty"),
            ("缺少 API 阶段", "已知 API 阶段", "sidebar native failure uncertainty"),
            ("不能确认具体失败函数", "已经确认具体失败函数", "sidebar native failure uncertainty"),
            ("不能断言句柄泄漏", "已经确认句柄泄漏", "sidebar native failure uncertainty"),
            ("普通候选 Doctor/prove 未执行", "普通候选 Doctor/prove 通过", "rejected candidate ordinary startup boundary"),
            ("不能借用 f70af261", "可以借用 f70af261", "rejected candidate ordinary startup boundary"),
            ("证据写入后的 finally", "首个场景后", "retained pools and unchanged sampling"),
            ("GC.KeepAlive", "弱引用", "retained pools and unchanged sampling"),
            ("双池红测 55 项、52 过、3 败、0 跳过", "双池红测全部通过", "retained pool regression evidence"),
            ("三组 95/95", "三组 96/96", "retained pool regression evidence"),
            ("红绿编译均 0 警告、0 错误", "红绿编译均 1 警告、0 错误", "retained pool regression evidence"),
            ("不能代替新候选实屏验收", "可以代替新候选实屏验收", "retained pool regression evidence"),
            ("双池 Shell 构建 0 警告、0 错误", "双池 Shell 构建 1 警告、0 错误", "retained pool shell validation evidence"),
            ("2:17.18", "2:18.00", "retained pool shell validation evidence"),
            ("附加四组首跑 76 项、65 过、11 败、0 跳过", "附加四组首跑全部通过", "permission failure and retry evidence"),
            ("回收站权限拒绝", "产品断言错误", "permission failure and retry evidence"),
            ("提权同命令 76/76", "提权不同命令 76/76", "permission failure and retry evidence"),
            ("首失败保留", "首失败已删除", "permission failure and retry evidence"),
            ("双池定向格式检查 exit 0", "双池定向格式检查 exit 1", "format warning evidence boundary"),
            ("不能称零诊断", "可以称零诊断", "format warning evidence boundary"),
            ("后续双候选仍待构建与实屏验证", "后续双候选已经通过", "replacement candidate remains pending"),
            ("335 条仍开放", "335 条已关闭", "replacement candidate remains pending"),
        )
        recipe_mutations = (
            ("两个独立缓冲池", "一个共享缓冲池", "workflow prepared pools"),
            ("整流程首个场景前", "每个场景中", "workflow prepared pools"),
            ("各 256 个独立像素帧", "各 128 个独立像素帧", "workflow prepared pools"),
            ("流程退出", "首个场景结束", "retained pools and unchanged sampling"),
            ("42/44", "44/44", "failed prepared candidate remains unverified"),
            ("候选连续性仍未验证", "候选连续性已经通过", "failed prepared candidate remains unverified"),
        )
        for name, content in documents.items():
            mutations = shared_mutations + (recipe_mutations if name == "recipe" else history_mutations)
            for original, replacement, issue in mutations:
                with self.subTest(name=name, original=original):
                    self.assertIn(original, content, "mutation no longer applies")
                    mutated = dict(documents)
                    mutated[name] = content.replace(original, replacement)
                    self.assertIn(name + " " + issue, subscription_prepared_candidate_doc_issues(mutated))

    def test_subscription_retained_candidate_preserves_failure_and_evidence_limits(self) -> None:
        documents = {
            "progress": read(ROOT / "PROGRESS.md"),
            "batches": read(ROOT / "docs/待交付批次.md"),
            "recipe": read(FEATURES / "detail-view.md"),
        }
        self.assertEqual(subscription_retained_candidate_doc_issues(documents), [])

    def test_subscription_retained_candidate_rejects_overclaims_and_changed_measurements(self) -> None:
        documents = {
            "progress": read(ROOT / "PROGRESS.md"),
            "batches": read(ROOT / "docs/待交付批次.md"),
            "recipe": read(FEATURES / "detail-view.md"),
        }
        shared_mutations = (
            ("13.7144 ms", "113.7144 ms", "retained candidate sampled results"),
            ("240.8382 ms", "24.8382 ms", "retained candidate sampled results"),
            ("106 帧、36 个中段、0 空白", "106 帧、36 个中段、1 空白", "retained candidate sampled results"),
            ("不能证明根因已消除", "已经证明根因已消除", "retained candidate evidence limits"),
        )
        history_mutations = (
            ("6a35ad5e4cee13ff7b5ea4ddd009260e56d8eb5d", "old-commit", "retained candidate identity"),
            ("shell-probe-20261230-064321399-30828", "old-run", "retained candidate final partition failure"),
            ("43/44", "44/44", "retained candidate final partition failure"),
            ("失败 1、退出 1", "失败 0、退出 0", "retained candidate final partition failure"),
            ("hostFailure=false", "hostFailure=true", "retained candidate final partition failure"),
            ("5 份回执", "8 份回执", "retained candidate partial execution"),
            ("主页后 3 态因断言中止而未执行", "主页后 3 态已经通过", "retained candidate partial execution"),
            ("不能记为候选 8 态通过", "可以记为候选 8 态通过", "retained candidate partial execution"),
            ("索引 63", "索引 64", "retained candidate cause boundary"),
            ("240.8308 ms", "24.8308 ms", "retained candidate cause boundary"),
            ("239.7479 ms", "23.7479 ms", "retained candidate cause boundary"),
            ("不能确定唯一根因", "已经确定唯一根因", "retained candidate cause boundary"),
            ("同一事件", "两个独立事件", "retained candidate allocation evidence limits"),
            ("未见已发布回退分配帧", "已证明回退分配", "retained candidate allocation evidence limits"),
            ("不能仅凭帧数推断绝对分配次数", "可以仅凭帧数推断绝对分配次数", "retained candidate allocation evidence limits"),
            ("SHA256 一致", "SHA256 未核对", "retained candidate raw evidence provenance"),
            ("0 可疑值", "1 可疑值", "retained candidate raw evidence provenance"),
            ("普通候选 Doctor/prove 未执行", "普通候选 Doctor/prove 通过", "retained candidate delivery boundary"),
            ("快捷方式未刷新", "快捷方式已刷新", "retained candidate delivery boundary"),
            ("不能借用早期普通启动", "可以借用早期普通启动", "retained candidate delivery boundary"),
            ("335 条仍开放", "335 条已关闭", "retained candidate delivery boundary"),
        )
        recipe_mutations = (
            ("43/44", "44/44", "retained candidate remains unverified"),
            ("候选连续性仍未验证", "候选连续性已经通过", "retained candidate remains unverified"),
            ("仅 5 态", "全部 8 态", "retained candidate evidence limits"),
            ("主页后 3 态未执行", "主页后 3 态通过", "retained candidate evidence limits"),
        )
        for name, content in documents.items():
            for original, replacement, issue in shared_mutations + (recipe_mutations if name == "recipe" else history_mutations):
                with self.subTest(name=name, original=original):
                    self.assertIn(original, content, "mutation no longer applies")
                    mutated = dict(documents)
                    mutated[name] = content.replace(original, replacement)
                    self.assertIn(name + " " + issue, subscription_retained_candidate_doc_issues(mutated))

    def test_subscription_deferred_images_preserve_diagnostics_and_pending_status(self) -> None:
        documents = {
            "progress": read(ROOT / "PROGRESS.md"),
            "batches": read(ROOT / "docs/待交付批次.md"),
            "recipe": read(FEATURES / "detail-view.md"),
        }
        self.assertEqual(subscription_deferred_images_doc_issues(documents), [])

    def test_subscription_deferred_images_reject_overclaims_and_lost_failure_evidence(self) -> None:
        documents = {
            "progress": read(ROOT / "PROGRESS.md"),
            "batches": read(ROOT / "docs/待交付批次.md"),
            "recipe": read(FEATURES / "detail-view.md"),
        }
        shared_mutations = (
            ("41/44", "44/44", "diagnostic and acceptance separation"),
            ("正式候选 43/44 历史不变", "正式候选历史改为通过", "diagnostic and acceptance separation"),
            ("143 帧中 36 帧 invalid", "143 帧中 0 帧 invalid", "three diagnostic failure limits"),
            ("home 未执行", "home 已通过", "three diagnostic failure limits"),
            ("取屏前已关闭", "取屏时仍打开", "three diagnostic failure limits"),
            ("Chrome PID29704 遮挡", "没有遮挡", "three diagnostic failure limits"),
            ("均未查明调用者或产品归因", "均已确定为产品缺陷", "three diagnostic failure limits"),
            ("17 次 GC", "18 次 GC", "gc observations are not attribution"),
            ("0 丢事件", "1 丢事件", "gc observations are not attribution"),
            ("无 PMFullGC", "已证明 PMFullGC", "gc observations are not attribution"),
            ("不能识别托管或原生调用者", "已识别产品调用者", "gc observations are not attribution"),
            ("八态前只生成一次", "每态重新生成", "capture before deferred encoding"),
            ("原位 guard/capture", "延后 guard/capture", "capture before deferred encoding"),
            ("保留原帧", "重新抓取帧", "capture before deferred encoding"),
            ("两入口采完或失败退出后", "每态采样前", "independent evidence writes and original error"),
            ("最终 JSON 和所有 PNG 独立尝试", "JSON 失败就跳过 PNG", "independent evidence writes and original error"),
            ("原错误保留", "覆盖原错误", "independent evidence writes and original error"),
            ("60,928,000 B", "6,092,800 B", "incremental retained pixel budget"),
            ("58.10546875 MiB", "5.810546875 MiB", "incremental retained pixel budget"),
            ("仅全窗保留像素估算", "程序总内存实测", "incremental retained pixel budget"),
            ("不是总量或实测私有内存", "就是总量与实测私有内存", "incremental retained pixel budget"),
            ("25 ms、ROI 与全帧判定不变", "放宽为 250 ms 并筛帧", "unchanged criteria and causal uncertainty"),
            ("未确定 GC 根因", "已确定 GC 根因", "unchanged criteria and causal uncertainty"),
            ("新候选仍待验", "新候选已经通过", "deferred candidate remains pending"),
            ("335 条仍开放", "335 条已销账", "deferred candidate remains pending"),
            ("未合并、未推送", "已合并、已推送", "deferred candidate remains pending"),
        )
        historical_mutations = (
            ("诊断不能替代正式验收", "诊断可以替代正式验收", "diagnostic evidence provenance"),
            ("87 项、80 过、7 败、0 跳过", "87 项全部通过", "offline behavior evidence boundary"),
            ("106/106", "107/107", "offline behavior evidence boundary"),
            ("不能代表新候选实屏通过", "代表新候选实屏通过", "offline behavior evidence boundary"),
            ("18 个错误", "0 个错误", "initial setup failures retained"),
            ("均不计行为失败", "均算作行为回归失败", "initial setup failures retained"),
            ("最终三组 115/115", "最终全量 115/115", "final offline validation scope"),
            ("Tests 编译 0 警告、0 错误", "Tests 编译尚未验证", "final offline validation scope"),
            ("5:56.00", "0:56.00", "current shell and architecture evidence"),
            ("架构 17/17", "架构未执行", "current shell and architecture evidence"),
            ("页面契约首轮 587/774", "页面契约首轮 774/774", "page contract permission retry boundary"),
            ("提权运行同套件／同产物", "提权同命令", "page contract permission retry boundary"),
            ("首失败保留", "首失败删除", "page contract permission retry boundary"),
        )
        for name, content in documents.items():
            for original, replacement, issue in shared_mutations + (() if name == "recipe" else historical_mutations):
                with self.subTest(name=name, original=original):
                    self.assertTrue(original in content, "mutation no longer applies: " + original)
                    mutated = dict(documents)
                    mutated[name] = content.replace(original, replacement)
                    self.assertIn(name + " " + issue, subscription_deferred_images_doc_issues(mutated))

    def test_subscription_deferred_candidate_runs_keep_failures_and_distinct_coverage(self) -> None:
        documents = {
            "progress": read(ROOT / "PROGRESS.md"),
            "batches": read(ROOT / "docs/待交付批次.md"),
            "recipe": read(FEATURES / "detail-view.md"),
        }
        self.assertEqual(subscription_deferred_candidate_runs_doc_issues(documents), [])

    def test_subscription_deferred_candidate_runs_reject_cross_run_green_and_false_scope(self) -> None:
        documents = {
            "progress": read(ROOT / "PROGRESS.md"),
            "batches": read(ROOT / "docs/待交付批次.md"),
            "recipe": read(FEATURES / "detail-view.md"),
        }
        shared_mutations = (
            ("42/44", "44/44", "first candidate run failure"),
            ("失败 2、退出 1", "失败 0、退出 0", "first candidate run failure"),
            ("PID376", "PID0", "first candidate run failure"),
            ("43/44", "44/44", "retry candidate run failure"),
            ("PID31476", "PID0", "retry candidate run failure"),
            ("936,519", "0,0", "retry candidate run failure"),
            ("连续性仍未验证", "连续性已经通过", "retry candidate run failure"),
            ("仅是目录名", "就是运行结论", "directory and cross-run evidence limits"),
            ("不能证明无遮挡", "已经证明无遮挡", "directory and cross-run evidence limits"),
            ("两轮不能互补为通过", "两轮互补后通过", "directory and cross-run evidence limits"),
            ("prepared/retained/reused=true", "prepared=false", "first run partial lifecycle only"),
            ("opened=1", "opened=2", "first run partial lifecycle only"),
            ("唯一 Started/Completed", "两次 Started", "first run partial lifecycle only"),
            ("5 帧", "50 帧", "first run partial lifecycle only"),
            ("无 continuity JSON 与 final", "continuity 与 final 均完整", "first run partial lifecycle only"),
            ("其余 7 态未执行", "其余 7 态已通过", "first run partial lifecycle only"),
            ("160 帧、38 中段、0 空白", "160 帧、38 中段、1 空白", "retry wall full measurements"),
            ("12.2419 ms", "112.2419 ms", "retry wall full measurements"),
            ("12.2552 ms", "112.2552 ms", "retry wall full measurements"),
            ("唯一 continuity JSON", "两入口 continuity JSON", "retry wall full measurements"),
            ("缺 arrival flags/DetailReads/writes/sampled", "arrival flags/DetailReads/writes/sampled 全部已验", "retry remaining coverage limits"),
            ("其后 6 态未执行", "其后 6 态已通过", "retry remaining coverage limits"),
            ("25 ms、ROI 与全帧判定不变", "放宽门槛并筛帧", "retry remaining coverage limits"),
            ("arriving 失败在 final 截图 GuardVisible", "arriving 失败在 source 截图", "retry precise failure stage"),
            ("screenFailure=false 不等于逐项像素通过", "screenFailure=false 即全部截图通过", "retry precise failure stage"),
            ("不能代替主页／订阅库连续性通过", "可以代替主页／订阅库连续性通过", "popular loading and navigation scope"),
            ("候选未推广、快捷方式未刷新", "候选已推广、快捷方式已刷新", "candidate delivery remains blocked"),
            ("截至前两轮结束时，", "当前，", "candidate delivery remains blocked"),
            ("普通 prove 待验", "普通 prove 通过", "candidate delivery remains blocked"),
            ("335 条仍开放", "335 条已关闭", "candidate delivery remains blocked"),
            ("用户明确叫停自动验收", "用户授权继续自动验收", "manual acceptance stop boundary"),
            ("仅用户手验", "继续代理自动验收", "manual acceptance stop boundary"),
            ("Target/WorkingDirectory/Icon 与 DLL SHA256 匹配", "仅凭文件名推断一致", "manual shortcut identity"),
            ("最后队列运行 PID9656", "最后队列运行 PID0", "last queued run natural exit"),
            ("2026-12-30 16:34:56 自然结束", "被强制终止", "last queued run natural exit"),
            ("Chrome PID29704 遮挡", "无任何遮挡", "last queued run remaining failures"),
            ("无图季恢复 Timeout", "无图季恢复通过", "last queued run remaining failures"),
            ("连续转场在 shell-probe.json 标记 Passed=true", "连续转场没有任何报告", "last queued transfer report boundary"),
            ("不作为完整交付通过", "作为完整交付通过", "last queued transfer report boundary"),
            ("手验结果尚未回传", "用户手验已经通过", "manual result remains pending"),
        )
        detailed_mutations = (
            ("各 546 文件", "各 545 文件", "candidate pair identity"),
            ("仅 Momoka.dll 不同", "所有文件相同", "candidate pair identity"),
            ("shell-probe-20261230-075157637-23064", "old-run", "first run provenance"),
            ("20261230-160021-moviepilot-84ff6356/summary.json", "missing/summary.json", "first run provenance"),
            ("shell-probe-20261230-080653473-24460", "old-run", "retry provenance"),
            ("535406 ms", "535406 s", "retry provenance"),
            ("hostFailure=false", "hostFailure=true", "retry provenance"),
            ("-ReportDirectory", "-ArchiveDirectory", "archive argument correction"),
            ("普通 Doctor 5/5", "普通 Doctor 未执行", "doctor is not runtime acceptance"),
            ("不代表普通启动通过", "代表普通启动通过", "doctor is not runtime acceptance"),
            ("2026-12-30 16:05:13", "2026-12-30 16:15:13", "retry obstruction and attribution limits"),
            ("只查旧 PID 漏查", "已完整检查全部窗口", "retry obstruction and attribution limits"),
            ("不能推断进程归属或产品原因", "已确定产品原因", "retry obstruction and attribution limits"),
        )
        for name, content in documents.items():
            for original, replacement, issue in shared_mutations + (() if name == "recipe" else detailed_mutations):
                with self.subTest(name=name, original=original):
                    self.assertTrue(original in content, "mutation no longer applies: " + original)
                    mutated = dict(documents)
                    mutated[name] = content.replace(original, replacement)
                    self.assertIn(name + " " + issue, subscription_deferred_candidate_runs_doc_issues(mutated))

    def test_subscription_guidance_distinguishes_files_account_and_playback(self) -> None:
        detail = read(ROOT / "docs/MoviePilot订阅.md")
        self.assertRegex(detail, r"分集剧照最大为 144×81 DIP.*订阅季.*不足 320 DIP.*图下")
        self.assertRegex(detail, r"普通媒体详情单集入口不追加关键词.*自动筛集")
        self.assertRegex(detail, r"订阅季中已播出的集.*搜索资源.*剧名 S0x E0x")
        self.assertRegex(detail, r"订阅进度.*total_episode.*lack_episode.*入库")
        self.assertRegex(detail, r"未入库.*待入库.*缺集.*未播出")
        self.assertRegex(detail, r"统计无效.*电影.*零号.*不推断.*有效.*episodes.*订阅范围.*缺集")
        self.assertRegex(detail, r"零入库.*搜索资源.*电影.*继续播放")
        self.assertRegex(detail, r"统计失败.*重试.*写入")
        self.assertRegex(detail, r"取消订阅.*最后一次.*入库.*更新时间")
        for source in ("MediaDetailView.vue", "SubscribeFilesDialog.vue", "useMediaSubscribe.ts", "query.py"):
            self.assertRegex(detail, rf"github\.com/jxxghp/MoviePilot(?:-Frontend)?/blob/[0-9a-f]{{40}}/[^ )]+/{re.escape(source)}#L\d+")
        self.assertIn("moviepilot-subscription-detail", detail)
        for path in ("架构总览", "前端一致性"):
            text = read(ROOT / "docs" / f"{path}.md")
            self.assertRegex(text, r"订阅详情.*搜索资源.*高对比度")
        self.assertRegex(read(ROOT / "docs/后端能力矩阵.md"), r"订阅详情.*Emby.*Jellyfin.*当前账号.*可播放")

    def test_text_tab_motion_keeps_business_selection_and_focus(self) -> None:
        roles = read(ROOT / "docs/前端一致性.md")
        guide = read(ROOT / "docs/开发与验证.md")
        self.assertRegex(roles, r"音乐库、MoviePilot 订阅、飞牛剧集管理的文字页签.*先更新页面内容.*选中底色"
                                r".*290ms.*100ms.*快速反向.*程序恢复.*跨行.*关闭动画和高对比度.*直接选中"
                                r".*PageTabMotion.*LibraryMotion\.SlidePill.*不接收点击.*焦点")
        self.assertRegex(guide, r"文字页签.*UIA Toggle.*歌曲与专辑.*详情与订阅.*全部文件与待删除"
                                r".*page-tab-motion\.txt.*每处各六组.*唯一选中.*焦点.*反向接续"
                                r".*旧值为关.*九张主屏图.*不用于计时.*物理键盘和读屏另验")

    def test_subscription_action_labels_and_movie_changes(self) -> None:
        detail = read(ROOT / "docs/MoviePilot订阅.md").split("## 订阅与详情", 1)[1].split("\n## ", 1)[0]
        for pattern in (
            r"首个可播集.*播放第 N 集.*继续第 N 集",
            r"六个操作.*集号.*E1.*图标.*电影.*集号.*悬停.*读屏",
            r"搜索资源.*预告片.*更多.*菜单.*次操作.*高亮",
            r"电影.*取消订阅.*心形.*文字.*同色",
            r"编辑器.*取消.*成功.*订阅按钮.*标记",
            r"电影.*点击.*已完成.*只刷新.*相反操作",
            r"正片.*父级.*队列.*原账号.*读取前.*用户状态.*权限版本.*切换账号.*重新匹配",
        ):
            with self.subTest(pattern=pattern):
                self.assertTrue(re.search(pattern, detail), f"订阅详情缺少操作说明 {pattern}")

    def test_movie_review_preserves_the_original_intent_and_account(self) -> None:
        detail = read(ROOT / "docs/MoviePilot订阅.md").split("## 订阅与详情", 1)[1].split("\n## ", 1)[0]
        for pattern in (
            r"点击.*订阅编号.*洗版模式.*只刷新.*相反操作",
            r"电影.*回执不明.*没有订阅编号.*核对后继续.*下载任务.*已核对，允许继续.*不重发",
            r"重读.*解除.*电影.*当前订阅编号.*限制",
            r"确认时没有编号.*新出现的编号.*单独核对",
            r"取消确认.*离页.*切回原账号.*保留.*限制",
            r"核对.*编号.*模式.*新记录.*取消已生效.*旧编号",
        ):
            with self.subTest(pattern=pattern):
                self.assertTrue(re.search(pattern, detail), f"电影核对说明缺少 {pattern}")

    def test_subscription_playback_permissions_and_season_scope(self) -> None:
        guide = read(ROOT / "docs/MoviePilot订阅.md")
        self.assertRegex(guide, r"电影.*缺少零号记录.*入库状态未知.*搜索资源")
        detail = guide.split("## 订阅与详情", 1)[1].split("\n## ", 1)[0]
        self.assertRegex(detail, r"播放权限.*离线.*虚拟.*入库.*可播.*连播队列")
        self.assertRegex(detail, r"切换账号.*同一账号.*重新匹配")
        files = guide.split("## 入库与缺集", 1)[1].split("\n## ", 1)[0]
        self.assertRegex(files, r"剧集组.*季号.*同时匹配.*文件统计.*同号季")
        self.assertRegex(files, r"start_episode.*total_episode.*季标题.*未入库.*待入库.*缺集")
        self.assertRegex(files, r"电影.*零号.*待入库.*缺集.*筛选")
        self.assertRegex(files, r"筛选.*不影响.*首个可播集")

    def test_page_tabs_history_keeps_first_failure_distinct_from_empty(self) -> None:
        guide = read(ROOT / "docs/开发与验证.md")
        recipe = guide.split("`page-tabs` 复用", 1)[1].split("-Section page-tabs", 1)[0]
        self.assertIn("[订阅侧栏流程](../src/Momoka.Shell/ShellNavigationProbe.Sidebar.cs)", recipe)
        self.assertRegex(recipe, r"从热门切到订阅历史.*首次读取失败.*sidebar-moviepilot-history-error-screen\.png"
                                 r".*有重试入口.*不显示空态.*点击重试.*sidebar-moviepilot-history-screen\.png"
                                 r".*已显示空态.*重试键收起.*类型和计数居中")

    def test_history_paging_rechecks_focus_and_read_counters(self) -> None:
        guide = read(ROOT / "docs/MoviePilot订阅.md")
        self.assertRegex(guide, r"历史后续分页失败.*加载更多.*重按已选中的.*保留已读页和滚动位置.*切回历史.*重新读取首页"
                                r".*取消删除.*原删除按钮.*焦点")
        self.assertRegex(guide, r"moviepilot.*ShellNavigationProbe\.SubscriptionPopular\.cs.*首页 30 条.*第二页失败.*未重建"
                                r".*视口内.*31 条.*1、2、2.*取消删除.*焦点.*滚动位置.*零写入.*重按历史页签不增加读取"
                                r".*mp-history-paging\.txt.*error,before-cancel,confirm,cancelled,repeat.*UIA.*实际键鼠")

    def test_subscription_statistics_distinguish_empty_filter_from_missing_range(self) -> None:
        files = read(ROOT / "docs/MoviePilot订阅.md").split("## 入库与缺集", 1)[1].split("\n## ", 1)[0]
        self.assertRegex(files, r"本季订阅.*目标.*已入库.*当前账号可播")
        self.assertRegex(files, r"筛选结果为空.*切回.*全部")
        self.assertRegex(files, r"集数范围.*统计失败.*收起筛选.*连接有效.*刷新文件统计")

    def test_subscription_file_sources_and_playback_fallback(self) -> None:
        detail = read(ROOT / "docs/MoviePilot订阅.md")
        files = detail.split("## 入库与缺集", 1)[1].split("\n## ", 1)[0]
        upstream = ("https://github.com/jxxghp/MoviePilot/blob/"
                    "e17fbc14a0406ae5c0848a1f644bd232ba4f56b2/app/chain/subscribe/query.py")
        for symbol, lines in (("_append_subscribe_library_files", "L516-L541"),
                              ("_append_subscribe_media_servers", "L615-L669")):
            with self.subTest(source=symbol):
                self.assertIn(f"[{symbol}]({upstream}#{lines})", files)
        self.assertRegex(files, r"单集编号.*整部剧.*路径.*分属两条记录")
        for document in ("MoviePilot订阅", "后端能力矩阵"):
            with self.subTest(document=document):
                evidence = next((line for line in read(ROOT / f"docs/{document}.md").splitlines()
                                 if "itemid" in line and "默认组" in line), "")
                self.assertRegex(evidence, r"电影.*默认组.*服务器类型.*当前连接一致.*当前账号.*itemid.*重新查询")
                self.assertRegex(evidence, r"路径.*吻合.*季号.*集号")
                self.assertRegex(evidence, r"非默认组.*唯一路径.*不.*itemid")

    def test_poster_selected_recipe_checks_two_icons_per_frame(self) -> None:
        guide = read(ROOT / "docs/开发与验证.md")
        roles = read(ROOT / "docs/前端一致性.md")
        self.assertRegex(roles, r"EgPosterWatchedBrush.*EgPosterFavoriteBrush.*未选线框.*收藏标记.*订阅墙")
        self.assertRegex(roles, r"palette-initial\.txt.*两组各九项")
        self.assertRegex(guide, r"poster-extremes\.txt.*poster-selected\.txt.*两次匿名写入、零次播放"
                                r".*active.*selected.*3∶1.*24 项.*中央播放键分别判定")
        self.assertIn("py -X utf8 tools/check-poster-play.py $archive --selected\n", guide)

    def test_subscription_facts_order_and_reading_surface(self) -> None:
        for document in ("MoviePilot订阅", "前端一致性"):
            with self.subTest(document=document):
                facts = next((line for line in read(ROOT / f"docs/{document}.md").splitlines()
                              if "960 DIP" in line and "资料卡" in line), "")
                self.assertRegex(facts, r"正文可用宽度.*960 DIP.*右侧栏.*窄窗.*季与剧集.*资料卡.*演员阵容.*推荐.*电影.*正文开头")
        surfaces = read(ROOT / "docs/前端一致性.md")
        reading = next((line for line in surfaces.splitlines() if "订阅详情" in line and "EgWindowBrush" in line), "")
        self.assertRegex(reading, r"窄窗.*EgWindowBrush.*亮部.*760 DIP.*921\.6 DIP.*剧照.*预告.*淡入")

    def test_poster_play_recipe_separates_screen_and_theme_roles(self) -> None:
        guide = read(ROOT / "docs/开发与验证.md")
        roles = read(ROOT / "docs/前端一致性.md")
        self.assertRegex(roles, r"海报中央.*详情封面.*侧栏库预览.*EgOverlayPlayButtonStyle.*EgPlayGlassBrush"
                                r".*TintLuminosityOpacity.*浅色.*0\.55.*深色.*0\.35.*TintOpacity.*0\.55")
        self.assertRegex(guide, r"\$archive.*artifacts/.*尚不存在")
        command = next(line for line in guide.splitlines() if "-Section poster-contrast " in line)
        for flag in ("-Strict", "-SingleScreen", "-NoCoalesce", "-ArchiveDirectory $archive"):
            self.assertIn(flag, command)
        self.assertRegex(guide, r"sourceDirectory.*logs.*\$archive/raw.*--raw.*Palette\.xbf")
        self.assertRegex(guide, r"poster-extremes-bounds\.txt.*700.*1120.*idle.*active.*12 组.*最低对比度"
                                r".*3∶1.*证据无效.*hc-resources.*只模拟.*读屏另验")
        self.assertIn("py -X utf8 tools/check-poster-play.py $archive\n", guide)
        self.assertIn("py -X utf8 tools/test-poster-play.py -v", guide)

    def test_subscription_redesign_record_maps_evidence_to_rechecks(self) -> None:
        branch = "codex/mp-subscription-design-27fe"
        archive = ROOT / "docs/archive/progress"
        notes = [section for path in (ROOT / "PROGRESS.md", *archive.glob("PROGRESS-*.md"))
                 for section in re.split(r"(?m)^# ", read(path)) if branch in section]
        note = next((item for item in notes if "scene-dark-1240-screen.png" in item), "")
        self.assertTrue(note, "订阅详情的同素材对照和实际操作记录缺失")
        for evidence in ("before/film", "review/options.png", "detail-drag.txt", "选季", "搜索字幕", "文件统计",
                         "7429eec7", "jellyfin-fallback", "alignment-green", "menu-red", "editor-sync",
                         "owner-test", "filters-b-SubscriptionIdentityTests.log", "349124dc", "fcb71e31",
                         "header-moviepilot-", "forbidden-run.log", "queue-b-related", "验收报告.md"):
            self.assertIn(evidence, note)
        number = re.search(r"待交付批次第 (\d+) 条", note)
        self.assertIsNotNone(number)
        self.assertNotIn(number[1], ("304", "314"), "Plex 媒体库目录和浏览性能的批次号不能复用")
        merge = next((item for item in notes if "mp-related4/summary.json" in item), "")
        self.assertIn(f"待交付批次第 {number[1]} 条", merge)
        for evidence in ("ca03b277", "40/43", "38/40", "6043/6059", "detail-drag.txt", "english-supplement-02.log"):
            self.assertIn(evidence, merge)
        entries = re.split(r"(?m)^### ", read(ROOT / "docs/待交付批次.md"))
        matches = [item for item in entries if item.startswith(number[1] + ". ")]
        self.assertEqual(1, len(matches), "进展引用的批次必须唯一")
        entry = matches[0]
        self.assertIn(branch, entry)
        for change in ("7429eec7", "86df5aa6", "fcb71e31", "349124dc", "ca03b277"):
            self.assertIn(change, entry)
        self.assertIn("已合入本地 master", entry)
        self.assertRegex(entry, r"mp-related4.*新增.*首页 MP 订阅库入口.*760 DIP.*截断.*保留原基线")
        self.assertRegex(entry, r"真实拖窗.*中间帧.*英文整页.*宽窄双场景")
        self.assertRegex(entry, r"-All -IncludeExternal.*自检隔离.*系统通知.*闸门 3")
        suites = read(ROOT / "tools/regression-suites.json")
        for suite in ("Momoka.SubscriptionIdentityTests", "Momoka.SubscriptionEditorTests", "Momoka.SearchLifetimeTests"):
            self.assertIn(suite, entry)
            self.assertIn(f'"{suite}"', suites)
        commands = read(ROOT / "tests/Momoka.Tests/TestFixtureCommands.cs")
        for command in ("moviepilot-subscription-page-state-fixture", "moviepilot-episode-group-playback-fixture",
                        "moviepilot-subscription-fixture"):
            self.assertIn(command, entry)
            self.assertIn(f'"{command}"', commands)
        sections = read(ROOT / "src/Momoka.Core/Infrastructure/ShellProbeSections.cs")
        for section in ("moviepilot-subscription-detail", "detail-cards", "moviepilot-detail-delete"):
            self.assertIn(section, entry)
            self.assertIn(f'"{section}"', sections)
        self.assertRegex(entry, r"零入库.*搜索资源.*电影.*继续播放")
        self.assertRegex(entry, r"轮播.*TMDB.*超时")
        self.assertRegex(entry, r"Jellyfin.*itemid.*路径.*非默认组")
        self.assertRegex(entry, r"编辑器.*取消.*只刷新.*回执不明.*不重发")
        self.assertRegex(entry, r"筛选结果为空.*全部.*统计失败.*刷新文件统计")
        self.assertRegex(entry, r"中英文.*菜单.*高亮")

    def test_local_reveal_lives_on_new_cards_and_summary_only(self) -> None:
        roles = read(ROOT / "docs/前端一致性.md")
        guide = read(ROOT / "docs/开发与验证.md")
        row = next((s for s in roles.splitlines() if s.startswith("| 订阅日历展开、遗漏集筛选 |")), "")
        self.assertRegex(row, r"第六张.*上方 4 DIP.*160ms.*展开键和前五张卡不动.*数量.*摘要.*下方 4 DIP"
                              r".*135ms.*立即更新.*0\.68.*精简.*100ms.*关闭、系统禁用动画或高对比度.*直接显示")
        self.assertRegex(row, r"HomeMotion\.RevealSection.*ExtraCards.*收起或换月.*整月.*不叠加"
                              r".*Summary.*连拨.*接续.*关闭窗口时停止")
        self.assertRegex(guide, r"`calendar`、`anibt`.*UIA Invoke.*第六张卡.*UIA Toggle.*特别篇.*焦点"
                                r".*local-reveal\.txt.*calendar-extra-\*-screen\.png.*missing-count-\*-screen\.png"
                                r".*一条和两条轨道.*middle.*25%.*不用于计时.*reverse.*轨道均为零.*物理输入和读屏另验")

    def test_integrated_notice_recipes_distinguish_shortcut_and_material_scope(self) -> None:
        settings = read(FEATURES / "settings-search.md")
        playback = read(ROOT / ".claude/skills/momoka-runtime-proof/features/playback.md")
        guide = read(ROOT / "docs/弹幕与快捷键.md")
        surfaces = read(ROOT / "docs/前端一致性.md")
        self.assertIn("settings-shortcut-dismiss-notice", settings)
        self.assertIn("搜索快捷键", HANDLE.findall(settings))
        self.assertIn("退出全屏 / 退出播放」与「关闭提示", settings)
        self.assertIn("按一次 Esc 只关闭顶部提示", playback)
        self.assertIn("「关闭提示」默认用 Esc，仅在集成播放器显示顶部提示时生效", guide)
        self.assertIn("按住不放不会退出全屏或停止播放", guide)
        self.assertIn("顶部提示 → 跳过提示 → 普通动作", guide)
        self.assertIn("-Section shortcuts -CopyScreenshots", guide)
        self.assertIn("-Section settings,playback -CopyScreenshots", guide)
        self.assertRegex(surfaces, r"仅弹幕匹配失败提示使用 `EgFrostBrush` 应用内亚克力.*普通警告沿用系统警告底色.*实色回退")

    def test_update_banner_recipe_uses_anonymous_release_and_browser(self) -> None:
        settings = read(FEATURES / "settings-search.md")
        self.assertIn("[版本更新横幅](settings-search.md)", read(FEATURES / "README.md"))
        self.assertIn("settings-update-banner", settings)
        self.assertIn("OpenUpdateDownload", settings)
        self.assertRegex(settings, r"InspectSettingsOpening.*拒绝联网.*`shell`.*独立设置窗口.*模拟浏览器")

    def test_more_form_input_roles_preserve_local_scope_and_history(self) -> None:
        roles = read(ROOT / "docs/前端一致性.md")
        dialogs = read(ROOT / "docs/海报更多弹窗盘点.md")
        self.assertRegex(roles, r"轮播图张数.*SettingsScroll.*DialogControls\.xaml.*Theme/FormInputs\.xaml"
                                r".*EgControlFillBrush.*EgControlStrokeBrush.*EgControlFillSecondaryBrush"
                                r".*EgControlStrokeSecondaryBrush.*窗口底色和中性强边.*禁用.*高对比度.*系统资源"
                                r".*开发与验证\.md#设置与更多表单对照.*真实内框和清除键")
        self.assertRegex(dialogs, r"SettingsScroll.*DialogControls\.xaml.*Theme/FormInputs\.xaml.*Theme/TextInputs\.xaml.*四个键.*六个背景键"
                                  r".*App\.xaml.*不全局加载.*TextBox.*NumberBox.*AutoSuggestBox.*外部 ID")
        self.assertRegex(dialogs, r"匿名单集.*Emby.*metadata.*Jellyfin、飞牛.*直接创建表单.*渲染图.*InputControlThemeTests")
        self.assertIn("## 原型与模板依据", dialogs)
        self.assertNotIn("静止态采用筛选输入的玻璃底", roles)
        self.assertNotIn("静止输入用玻璃底", dialogs)
        self.assertNotIn("闭合时外框使用玻璃底", dialogs)

    def test_metadata_editors_cover_visible_failures_and_layout_edges(self) -> None:
        roles = read(ROOT / "docs/前端一致性.md")
        self.assertRegex(roles, r"Views/EmbyMetadataDialog\.xaml.*EgPanelHintStyle.*EgSpaceXS.*IndexRow.*正文可用宽度"
                                r".*240 DIP.*EgSpaceM.*季、集.*EgSpaceS.*无链接.*占满整行")
        self.assertRegex(roles, r"Views/MetadataDialog\.xaml.*DialogBody.*672 DIP.*错误条.*进度.*EditorScroll.*滚到底部.*名称框")
        self.assertRegex(roles, r"Views/FnNasMetadataDialog\.xaml.*FormBody.*窗宽.*内距.*边线.*原生清除键")
        guide = read(ROOT / "docs/开发与验证.md")
        section = guide.split("## 设置与更多表单对照", 1)[-1].split("\n## ", 1)[0]
        self.assertRegex(section, r"metadata.*匿名 Emby 和 Jellyfin.*重新创建控件.*中英文.*媒体原文.*海报「更多」")
        self.assertRegex(section, r"metadata-en.*1100、760 和 540 DIP.*top.*ratings.*people.*settings.*应用字号 20.*-large"
                                 r".*-labels\.json.*七项标签.*五个行末按钮.*Windows 文字缩放另验")
        self.assertRegex(section, r"491、492、493、491 DIP.*还原.*link-cleared-screen\.png.*IMDb.*焦点.*勿打开外链"
                                 r".*empty-title-screen\.png.*save-failed-screen\.png.*保稿")
        self.assertRegex(section, r"review-metadata-en.*电影.*540 DIP 单集.*editing.*failed.*saving.*滚到底部.*完整错误文字"
                                 r".*重试入口.*IsOpen.*进度可见.*season.*取消零写入")

    def test_appearance_recipe_covers_focus_color_drafts_and_profile_restoration(self) -> None:
        settings = read(FEATURES / "settings-search.md")
        self.assertLessEqual({"界面基础字号", "HtmlColorHexBox"}, set(HANDLE.findall(settings)))
        drive, limits = settings.split("## Driving it with Computer Use", 1)[1].split("## Gotchas", 1)
        self.assertNotIn("AppearanceAdvanced", settings)
        self.assertIn("常驻高级分组的搜索定位", read(ROOT / "docs/开发与验证.md"))
        self.assertRegex(drive, r"常驻.*主页.*界面基础字号.*回车.*界面.*滚动.*焦点")
        self.assertRegex(drive, r"跟随系统.*浅色.*深色.*#12.*错误.*对比度调整后.*取消.*默认.*完成")
        self.assertRegex(drive, r"字号.*20.*12.*恢复字号.*14.*关闭分开.*共用.*再开启.*恢复当前外观.*透明效果")
        self.assertIn("匿名窗口", limits)
        self.assertIn("实际按键映射", limits)

    def test_resource_choices_keep_selection_geometry_and_local_scope(self) -> None:
        roles = read(ROOT / "docs/前端一致性.md")
        self.assertRegex(roles, r"MoviePilotResourceFacetPicker.*MoviePilotResourceFilterDialog.*Views/MoviePilotResourceFilterStyles\.xaml.*ActiveFilterTag")
        self.assertRegex(roles, r"ChoicesFlyout.*综合筛选.*ResourceFilterOptionStyle.*EgFilterChoiceStyle.*ToggleButton.*ControlFillColorQuarternaryBrush"
                                r".*EgCardStrokeBrush.*高对比度.*EgSmallSurfaceCornerRadius.*92 至 240 DIP.*EgPickerRowHeight.*OptionSelection\.xaml")
        self.assertRegex(roles, r"ResourceFilterLabelStyle.*EgBodyFontSize.*换行.*15 DIP.*ResourceFilterCheckStyle.*11 DIP.*原位"
                                r".*九组分面.*标签.*发布时间.*仅有做种.*排除 HR.*单选或多选.*媒体库筛选.*详情按钮不跟随.*开发与验证\.md#资源搜索选项")
        guide = read(ROOT / "docs/开发与验证.md")
        body = guide.split("### 资源搜索选项", 1)[-1].split("\n#", 1)[0]
        self.assertRegex(body, r"匿名主屏.*moviepilot-resources.*资源搜索.*快捷下拉.*综合筛选.*search-filters\.txt.*search-contrast\.txt")
        self.assertRegex(body, r"1040、600、360 DIP.*20 个季集.*末项.*S01E01.*首项 S01E20.*同时选中.*multi-screen\.png.*focus-screen\.png.*不移位")
        self.assertRegex(body, r"search-contrast-light-Normal-screen\.png.*深色.*边线.*PointerOver.*Pressed.*真实键鼠.*高对比度.*读屏另验")
        self.assertRegex(body, r"标签.*发布时间.*仅有做种.*排除 HR.*全选.*清除.*resource-choices.*1、2、1、20、0.*长站名.*已选摘要.*站点卡.*详情按钮")

    def test_more_forms_restore_distinguishes_placeholder_and_rating(self) -> None:
        body = read(ROOT / "docs/开发与验证.md").split("## 设置与更多表单对照", 1)[-1].split("\n## ", 1)[0]
        self.assertRegex(body, r"clear-state\.json.*before.*after.*empty-blurred\.json.*empty-blurred-screen\.png"
                               r".*内部文本为空.*仍为 9.*placeholderMatches.*placeholderVisible.*占位.*残留文本")
        self.assertRegex(body, r"1100 和 540 DIP.*更多 → 编辑元数据.*家长评分.*无改关闭.*TV-14.*恢复.*未设置"
                               r".*picker-\{closed\|open\|reclosed\|selected\|returned\}.*选中标记.*UIA.*物理输入另验")
        self.assertRegex(body, r"metadata.*飞牛元数据.*人物.*匹配.*fnnas-\{metadata,person,match\}.*field\.json"
                               r".*editing.*failed.*empty.*pending.*540、380 DIP.*清除键右间距.*焦点.*命中.*位置偏移与点击失败分开记")

    def test_poster_contrast_guide_separates_system_theme_and_keyboard_focus(self) -> None:
        guide = read(ROOT / "docs/开发与验证.md")
        roles = read(ROOT / "docs/前端一致性.md")
        row = next((s for s in roles.splitlines() if s.startswith("| 海报选中图标的高对比度底色 |")), "")
        self.assertRegex(row, r"PosterCard\.xaml.*EgPosterSelectedSurfaceStyle.*已看和收藏.*EgPosterSelectedSurfaceOpacity"
                              r".*深浅主题取 0.*高对比度取 1.*EgWindowBrush.*SystemColorWindowTextColor.*24×24 DIP"
                              r".*EgSmallActionCornerRadius.*32×32 DIP.*IsHitTestVisible=False.*AccessibilityView=Raw")
        self.assertRegex(guide, r"poster-contrast.*只生成 .*hc-system.*4 组中央播放键.*8 组选中图标"
                                r".*hc-resources.*12 组和 24 组.*缺组或混用.*归档标签.*不能独立证明")
        self.assertRegex(guide, r"--selected.*poster-selected\.txt.*surface.*area.*外侧暗罩.*8 张"
                                r".*poster-\*-focus-WatchedButton\.png.*poster-\*-focus-FavoriteButton\.png"
                                r".*程序化键盘设焦.*每边中段至少九成.*3∶1.*均应保持不变.*邻键.*焦点环"
                                r".*真实 Tab 顺序和读屏另验.*旧归档")

    def test_selection_hosts_keep_window_inline_and_material_evidence_separate(self) -> None:
        section = read(ROOT / "docs/开发与验证.md").split("## 设置双宿主实屏", 1)[-1].split("\n## ", 1)[0]
        self.assertIn("-Section selection-hosts -Strict -CopyScreenshots -SingleScreen -NoCoalesce -ArchiveDirectory $archive", section)
        self.assertRegex(section, r"selection-hosts\.json.*stage=complete.*inspect=false.*保留失败.*inspect=true")
        self.assertRegex(section, r"ShellPage.*inline.*SettingsWindow.*window.*dark.*light.*商店版式.*全部媒体.*张数 9")
        self.assertRegex(section, r"selection-<宿主>-<变体>-foreground\.json.*active=true.*lost=false")
        self.assertRegex(section, r"closed → open → focused → returned.*数字框聚焦.*各五组.*during-skin.*returned-skin.*44 张.*selection-<宿主>-<变体>-<状态>\.json.*-screen\.png.*surface.*field")
        self.assertRegex(section, r"BaseAlt.*EgCanvasBrush.*islandConnected.*Base.*micaAssigned.*canvasAlpha.*不能证明.*selection-surfaces.*物理键鼠")
        self.assertRegex(section, r"dark.*light.*blue.*#252B3D.*separate.*#E4EDF8.*large")
        self.assertRegex(section, r"同一宿主、条目、焦点和选择.*保持展开")
        self.assertRegex(section, r"profileSize.*rowLabelSize.*rowLabelRect.*14 和 20.*15 和 21\.43.*弹层条目.*Windows 文字缩放")
        self.assertRegex(self.index, r"InspectSelectionHosts.*五组.*44 张实屏")
        self.assertRegex(read(FEATURES / "settings-search.md"), r"InspectSelectionHosts.*蓝灰.*深浅分设.*大字.*44 张实屏")
        self.assertRegex(read(ROOT / ".claude/skills/momoka-runtime-proof/features/settings.md"), r"各五组.*展开期间换色与复原.*44 张主屏图")
        host = read(ROOT / "src/Momoka.Shell/ShellNavigationProbe.SelectionHosts.cs")
        self.assertIn('SelectionHostVariants = ["dark", "light", "blue", "separate", "large"]', host)
        self.assertEqual(host.count("in SelectionHostVariants)"), 2)
        for state in ("closed", "open", "focused", "returned", "during-skin", "returned-skin"):
            self.assertIn(f'await TakeAsync("{state}")', host)

        self.assertIn("InspectSelectionHosts", HANDLE.findall(read(FEATURES / "settings-search.md")))
        self.assertIn("settings-search.md#设置双宿主实屏", self.index)
        self.assertIn("selection-hosts.json", read(ROOT / ".claude/skills/momoka-runtime-proof/features/settings.md"))

    def test_selection_input_requires_pointer_cancel_focus_and_key_commit(self) -> None:
        section = read(ROOT / "docs/开发与验证.md").split("## 设置下拉键鼠选择", 1)[-1].split("\n## ", 1)[0]
        self.assertRegex(section, r"独立匿名主屏.*InspectSelectionInput.*深色 1100 × 760 DIP.*失去前台.*保留失败.*Ctrl\+Shift\+Q")
        self.assertRegex(section, r"左键单击.*轮播图用什么媒体.*全部媒体.*只看电影.*悬停.*不点击.*Esc.*取消.*全部媒体.*焦点回媒体框")
        self.assertRegex(section, r"Shift\+Tab.*轮播图版式.*Tab.*空格.*一次向下键.*只看电影.*键盘焦点.*Enter.*已保存.*商店版式不变")
        self.assertRegex(section, r"click → hover → escape → reverse → tab → space → down → enter.*8 对.*selection-input-<步骤>\.json.*-screen\.png")
        self.assertRegex(section, r"selection-input\.json.*samples.*passed=true.*Steps=8.*Expected=done.*Invalid=false.*index=1.*saved=true.*selection-surfaces.*UIA.*selection-hosts.*读屏另验")
        self.assertIn("InspectSelectionInput", HANDLE.findall(read(FEATURES / "settings-search.md")))
        self.assertIn("settings-search.md#设置下拉键鼠选择", self.index)
        self.assertIn("selection-input.json", read(ROOT / ".claude/skills/momoka-runtime-proof/features/settings.md"))

    def test_selection_keyboard_starts_before_tab_and_preserves_mouse_probe(self) -> None:
        section = read(ROOT / "docs/开发与验证.md").split("## 设置下拉纯键盘", 1)[-1].split("\n## ", 1)[0]
        self.assertRegex(section, r"独立匿名主屏.*InspectSelectionKeyboard.*监听前聚焦.*轮播图版式.*KeyboardManualInstruction.*保留失败")
        self.assertRegex(section, r"Tab 进入媒体框.*空格展开.*Esc 取消.*全部媒体.*Shift\+Tab.*Tab 进入媒体框.*空格重开.*一次向下键.*Enter 提交.*已保存")
        self.assertRegex(section, r"entry-tab → entry-space → escape → reverse → tab → space → down → enter.*八对.*selection-keyboard-<步骤>\.json.*-screen\.png")
        self.assertRegex(section, r"selection-keyboard\.json.*samples.*keyboardOnly=true.*start=layout-fixture.*Steps=8.*Expected=done.*Invalid=false.*passed=true.*index=1.*saved=true")
        self.assertRegex(section, r"selection-input\.json.*keyboardOnly=false.*start=mouse.*分开计.*UIA.*不能代替真实按键.*读屏另验")
        self.assertLessEqual({"InspectSelectionKeyboard", "KeyboardManualInstruction", "InspectSelectionInput"},
                             set(HANDLE.findall(read(FEATURES / "settings-search.md"))))
        recipe = FEATURES / "settings-search.md"
        self.assertIn("ShellNavigationProbe.KeyboardManualPrompt.cs", read(recipe))
        self.assertIn("unknown control handle: AbsentSelectionPrompt",
                      validate_feature(recipe, read(recipe).replace("KeyboardManualInstruction", "AbsentSelectionPrompt")))
        self.assertIn("settings-search.md#设置下拉纯键盘", self.index)
        self.assertIn("selection-keyboard.json", read(ROOT / ".claude/skills/momoka-runtime-proof/features/settings.md"))

    def test_selection_extra_states_cover_live_skin_and_motion_reopen(self) -> None:
        section = read(ROOT / "docs/开发与验证.md").split("## 设置下拉选择实屏", 1)[-1].split("\n## ", 1)[0]
        self.assertRegex(section, r"十对.*selection-dark-<状态>\.json.*-screen\.png.*disabled.*禁用.*焦点")
        self.assertRegex(section, r"before-skin.*during-skin.*returned-skin.*展开中.*浅色.*深色.*选中标记.*容器身份不变")
        self.assertRegex(section, r"界面偏好.*同一个动画下拉.*精简、关闭、完整.*motion-reduced.*motion-off.*motion-full.*-closed.*-open")
        self.assertRegex(section, r"保存完成.*立即生效.*旧 GPU 偏好不变.*系统拒绝.*静止.*跨进程恢复.*负对照另验")

    def test_selection_surface_guide_separates_palette_media_and_layout(self) -> None:
        guide = read(ROOT / "docs/开发与验证.md")
        section = guide.split("## 设置下拉选择实屏", 1)[-1].split("\n## ", 1)[0]
        self.assertIn("-Section selection-surfaces -Strict -CopyScreenshots -SingleScreen -NoCoalesce -ArchiveDirectory $archive", section)
        self.assertRegex(section, r"selection-foreground\.json.*confirmed=true.*stage=complete.*lost.*inspect=false.*保留失败.*inspect=true.*不能强行抢焦")
        self.assertRegex(section, r"1100 × 760 DIP.*dark.*light.*blue.*separate.*large.*#252B3D.*#E4EDF8.*应用字号.*20.*DPI 另验")
        self.assertRegex(section, r"closed → open → reclosed → layout-open → movies → returned.*\.json.*-screen\.png"
                                  r".*轮播图用什么媒体.*全部媒体.*取消.*轮播图版式.*商店版式.*只看电影.*全部媒体.*焦点.*显示主页轮播大图")
        self.assertRegex(section, r"同一画面.*取样位置.*CheckGlyph.*短竖条.*Pill.*唯一性.*UIA.*读屏")
        self.assertRegex(section, r"模拟单选.*筛选多选.*详情文件选项.*命令菜单")
        recipe = read(FEATURES / "settings-search.md")
        self.assertIn("InspectSelectionSurfaces", HANDLE.findall(recipe))
        self.assertRegex(recipe, r"当轮树.*InspectSelectionSurfaces.*开发与验证\.md#设置下拉选择实屏.*遮挡.*UIA.*物理键鼠")
        self.assertIn("settings-search.md#设置下拉选择实屏", self.index)
        self.assertIn("selection-foreground.json", read(ROOT / ".claude/skills/momoka-runtime-proof/features/settings.md"))

    def test_appearance_docs_separate_legacy_palettes_from_current_modes(self) -> None:
        shell = SKILL.parent.parent / "momoka-winui-shell"
        for path in (shell / "SKILL.md", shell / "references/materials.md", SKILL.parent / "references/winui-validation.md"):
            with self.subTest(path=path):
                guide = read(path).lower()
                self.assertNotIn("five fixed dark palettes", guide)
                self.assertIn("legacy palette", guide)
        surfaces = read(ROOT / "docs/前端一致性.md")
        self.assertRegex(surfaces, r"InterfaceTypography.*基础字号 ÷ 14.*Windows 文字缩放.*DPI.*图标、字幕和弹幕")
        self.assertRegex(surfaces, r"颜色与显示.*高级.*界面偏好.*常驻.*EgSettingRowStyle.*默认不.*分隔线.*隐藏功能下方说明")
        self.assertRegex(surfaces, r"HtmlColorPicker.*对比度调整后.*完成.*轻关闭.*旧详情背景和按钮颜色")
        self.assertRegex(surfaces, r"首次开启.*共用值.*关闭后.*再开启.*恢复当前外观.*保留颜色模式")
        self.assertRegex(surfaces, r"界面偏好.*UI 动画.*遵循 Windows 动画设置")
        self.assertRegex(read(ROOT / "docs/架构总览.md"), r"缺少 `Appearance`.*才迁移.*深色偏好.*系统浅色配色")
        self.assertIn("UiThemes.All", read(ROOT / "docs/rules/验证与交付.md"))
        self.assertIn("features/settings-search.md", read(SKILL.parent.parent / "momoka-runtime-proof/features/settings.md"))
        for file in ("AppearanceSettings.cs", "SettingsViewModel.Shortcuts.cs", "ShortcutFilterOption.cs"):
            self.assertIn(file, read(ROOT / "docs/源码结构.md"))

    def test_chapter_preview_keeps_readout_and_skip_button(self) -> None:
        guide = read(ROOT / "docs/前端一致性.md")
        row = next(line for line in guide.splitlines() if line.startswith("| 集成播放器章节预览 |"))
        for expected in ("时刻、章名和竖线", "140ms", "2 DIP", "100ms", "同章内移动不重播", "12 DIP",
                         "跳过按钮", "原命中区", "HomeMotion.RevealSection", "chapter-pointer"):
            self.assertIn(expected, row)

    def test_more_forms_separates_settings_reference_from_real_menu_and_input_scope(self) -> None:
        guide = read(ROOT / "docs/开发与验证.md")
        section = guide.split("## 设置与更多表单对照", 1)[-1].split("\n## ", 1)[0]
        entry = next((s for s in section.splitlines() if "-Section more-forms " in s), "")
        for flag in ("-Exe $probeExe", "-Strict", "-CopyScreenshots", "-SingleScreen", "-NoCoalesce", "-ArchiveDirectory $archive"):
            self.assertIn(flag, entry)
        self.assertRegex(section, r"轮播图张数.*NumberBox.*InputBox.*普通、聚焦、清除与移焦恢复.*settings-dark\.json.*settings-light\.json")
        self.assertRegex(section, r"匿名 Emby.*单集海报.*更多 → 编辑元数据.*MoreButton.*ItemCommand\.EditMetadata"
                                  r".*宽窗和窄窗.*more-forms-\*\.json.*多行文本.*锁定.*日期.*外部 ID.*零写入")
        self.assertRegex(section, r"UIA 调用.*程序设焦.*关闭处理器.*物理键盘.*指针命中.*读屏另验"
                                  r".*metadata-inputs-\*-screen\.png.*直接创建表单.*保存失败、取消和重试")
        skill = read(ROOT / ".claude/skills/momoka-runtime-proof/features/library.md")
        self.assertRegex(skill, r"开发与验证\.md#设置与更多表单对照.*more-forms.*主屏.*轮播图张数.*单集海报.*编辑元数据.*零写入")

    def test_motion_guidance_distinguishes_choice_effect_and_measurement(self) -> None:
        docs = {name: read(ROOT / f"docs/{name}.md") for name in
                ("前端一致性", "开发与验证", "架构总览", "源码结构", "WinUI动效施工文档", "后端能力矩阵")}
        for page in ("library", "settings"):
            docs[page] = read(SKILL.parent.parent / f"momoka-runtime-proof/features/{page}.md")
        cases = [
            ("前端一致性", "「UI 动画」下拉框", "「UI 动画」开关"),
            ("前端一致性", "关闭、精简、完整", "关闭、完整"),
            ("前端一致性", "旧值没有界面入口且不决定加速", "旧值控制新加速开关"),
            ("前端一致性", "EgMediaScrimBrush", "EgScrimBrush"),
            ("前端一致性", "PaletteRoleExtension", "静态色值"),
            ("源码结构", "PaletteRoleExtension.cs", "Styles.xaml"),
            ("源码结构", "WriteableBitmap", "Atlas"),
            ("后端能力矩阵", "两款动态封面仅在完整档", "两款动态封面在精简档"),
            ("后端能力矩阵", "精简或关闭时 APNG 显示静图", "精简时继续播放 APNG"),
            ("library", "library-return", "首张海报"),
            ("library", "poster-contrast", "单张截图"),
            ("settings", "motion-preferences", "打开设置窗口"),
            ("settings", "精简和关闭档隐藏加速行及说明并保留值", "各档均显示新独立加速开关"),
            ("settings", "匿名夹具中分别预置 GPU 旧值开、关", "在下拉框下方拨动开关"),
            ("settings", "通过 UIA 选择精简、关闭、完整", "直接写入存档"),
            ("settings", "motion-rows", "只测最终状态"),
            ("开发与验证", "MOMOKA_PROBE_LIFETIME", "LIFETIME"),
            ("开发与验证", "performance-lifetime-extended.json", "performance-lifetime.json"),
            ("开发与验证", "不得设置 `MOMOKA_PROBE_MOTION` 或 `MOMOKA_PROBE_GPU`", "可同时覆盖动效"),
            ("开发与验证", "MOMOKA_PROBE_REOPEN", "settings.json"),
            ("开发与验证", "同一构建的新进程", "重新显示窗口"),
            ("开发与验证", "分开执行实屏轮和计时轮", "合并计时与截图"),
            ("开发与验证", "匿名夹具预置 GPU 旧值", "用界面切换 GPU 开关"),
            ("开发与验证", "preferenceRole=negative-control", "preferenceRole=accelerated"),
            ("架构总览", "UiSettings.AnimationLevel", "UiSettings.AnimationsEnabled"),
            ("架构总览", "旧 GPU 值不参与选路", "旧 GPU 值决定轨道"),
            ("前端一致性", "只观察档位与系统许可", "同时观察 GPU 开关"),
            ("WinUI动效施工文档", "同档切换旧值属于负对照", "同档切换旧值证明加速"),
            ("WinUI动效施工文档", "完整档用 Rendering", "完整档用新增合成路径"),
            ("源码结构", "SettingsRowsLayout.cs", "SettingsPage.xaml"),
            ("WinUI动效施工文档", "同档常规路径", "关闭动画"),
            ("WinUI动效施工文档", "不能证明加速", "足以证明加速"),
        ]
        def issues(source: dict[str, str]) -> list[str]:
            problems = [f"{name}/{term}" for name, term, _ in cases if term not in source[name]]
            if ("重新定位已实现的 UI 动画开关" in source["开发与验证"]
                    or "可见的「GPU 动画加速」开关" in source["开发与验证"]
                    or "保留原有「UI 动画」开关" in source["前端一致性"]):
                problems.append("stale toggle")
            return problems

        self.assertEqual(issues(docs), [])
        for name, needed, misleading in cases:
            with self.subTest(document=name, requirement=needed):
                changed = {**docs, name: docs[name].replace(needed, misleading)}
                self.assertIn(f"{name}/{needed}", issues(changed))
        self.assertIn("stale toggle", issues({**docs, "前端一致性": docs["前端一致性"] + "保留原有「UI 动画」开关"}))
        self.assertIn("stale toggle", issues({**docs, "开发与验证": docs["开发与验证"] + "可见的「GPU 动画加速」开关"}))
        sections = read(ROOT / "src/Momoka.Core/Infrastructure/ShellProbeSections.cs")
        for section in ("motion-preferences", "motion-rows", "motion-posters", "performance-rows", "performance-posters",
                        "library-return", "filter-return", "preview-layout", "design-tokens", "more-forms", "selection-surfaces", "selection-hosts", "poster-press", "sidebar-pointer", "wall-pointer", "chapter-pointer",
                        "motion-volume", "performance-volume",
                        "fnnas-episode-tabs", "poster-contrast"):
            with self.subTest(section=section):
                self.assertIn(f'"{section}"', sections)
                self.assertIn(section, docs["开发与验证"])

    def test_chapter_pointer_guide_requires_primary_input_and_labels_paused_frames(self) -> None:
        for file in (ROOT / "docs/开发与验证.md", ROOT / ".claude/skills/momoka-runtime-proof/features/playback.md"):
            guide = read(file)
            row = next(line for line in guide.splitlines() if "--probe-shell --probe-section chapter-pointer" in line)
            for expected in ("--probe-shell --probe-section chapter-pointer --screen=-2", "chapter-pointer.json",
                             "指针归还", "不点击、不起播", "暂停定位帧", "不能用于性能计时"):
                self.assertIn(expected, row)

    def test_motion_recipe_matches_current_controls_and_bilingual_privacy(self) -> None:
        recipe = read(FEATURES / "settings-search.md")
        privacy = read(ROOT / "PRIVACY.md")
        self.assertEqual(motion_doc_issues(recipe, privacy), [])
        self.assertRegex(self.index, r"\(settings-search\.md\).*InspectSettingsOpening.*动画.*motion-preferences.*匿名 GPU.*十二种组合")
        self.assertNotIn("GPU 开关", self.index)
        self.assertLessEqual({"UI 动画", "封面文字对齐", "右上角显示", "详情页自动播放"}, set(HANDLE.findall(recipe)))
        english = json.loads(read(ROOT / "src/Momoka.Shell/Localization/SettingsEnglish.json"))
        translated = next(line for line in privacy.splitlines() if line.startswith("**UI animations.**"))
        self.assertNotIn("GPU 动画加速", english)
        self.assertNotIn("GPU acceleration for animations", translated)
        for label in ("UI 动画", "关闭", "精简", "完整"):
            with self.subTest(label=label):
                self.assertIn(english[label], recipe)
                self.assertIn(english[label], translated)

    def test_motion_recipe_rejects_unreachable_steps_and_misleading_claims(self) -> None:
        recipe = read(FEATURES / "settings-search.md")
        privacy = read(ROOT / "PRIVACY.md")
        for original, replacement, issue in (
            ("GPU 旧值开时走「精简 → 关闭 → 完整」", "GPU 旧值开时走「精简 → 完整」", "missing animation combination"),
            ("GPU 旧值关时走", "GPU 旧值开时走", "missing animation combination"),
            ("新装和旧版升级后默认关闭", "新装和旧版升级后默认开启", "initial and legacy values"),
            ("`封面文字对齐`", "`GPU 动画加速`", "retired GPU control"),
            ("档位不变", "拨动旧 GPU 开关", "retired GPU control"),
            ("均不应出现对应建议", "重新出现对应建议", "search old names in all modes"),
            ("方向键和回车", "直接写配置", "visible level controls"),
            ("Shift+Tab 原路返回", "焦点停在空行", "focus in all modes"),
            ("在该行淡入时换档", "动画结束后换档", "interrupt a real row"),
            ("gpuSource=anonymous-fixture", "gpuSource=UIA.Toggle", "fixture and UIA inputs"),
            ("levelSource=UIA.SelectionItem", "levelSource=fixture", "fixture and UIA inputs"),
            ("gpuVisible=false", "gpuVisible=true", "fixture and UIA inputs"),
            ("缺省、显式关、显式开", "显式关、显式开", "preserve legacy values"),
            ("保留三项", "清空三项", "system override"),
            ("新进程", "当前窗口", "restart evidence"),
            ("有效新档优先", "旧开关优先", "migration and invalid input"),
            ("重置三项", "保留三项", "reset scope"),
            ("先取消再确认", "只点确认", "reset dialog evidence"),
            ("通知均为零", "允许多发通知", "reset dialog evidence"),
            ("三个偏好字段均缺省", "显式写入完整和关", "reset dialog evidence"),
            ("不能证明加速", "足以证明加速", "evidence limits"),
            ("**三档选择。**", "**三档选择。** --probe-section", "diagnostic flags in user steps"),
            ("保存档位", "发送档位", "local storage zh"),
            ("no network requests", "a request", "local storage en"),
            ("旧值没有界面入口", "界面提供旧值入口", "independent values zh"),
            ("without a visible legacy switch", "with a visible legacy switch", "independent values en"),
            ("不含服务器、账号或凭据", "含服务器、账号和凭据", "backup and reset zh"),
            ("exclude servers, accounts, and credentials", "include accounts", "backup and reset en"),
        ):
            with self.subTest(issue=issue):
                self.assertTrue(original in recipe or original in privacy, f"mutation no longer applies: {original}")
                broken = motion_doc_issues(recipe.replace(original, replacement), privacy.replace(original, replacement))
                self.assertIn(issue, broken)

    def test_skip_button_stays_clear_of_volume_in_short_windows(self) -> None:
        guide = read(ROOT / "docs/开发与验证.md")
        roles = read(ROOT / "docs/前端一致性.md")
        self.assertRegex(roles, r"集成播放页的跳过片头和片尾.*14.*间隔 8 DIP.*14 DIP.*8 DIP.*最小高度 40 DIP"
                                r".*EgPlayerControlCornerRadius.*1\.3 倍.*12 DIP.*20 DIP.*RailPlacement"
                                r".*上移.*缩短滑杆.*逐步左移.*不移动音量热区")
        recipe = next((s for s in guide.splitlines() if s.startswith("- **集成跳过按钮用例**")), "")
        self.assertNotIn("21／27.3", recipe)
        self.assertRegex(recipe, r"playback.*1100×680.*760×500.*UIA.*40 DIP.*20 DIP.*12 DIP.*1\.3 倍"
                                 r".*560×360.*320×300.*临界值.*英文标题字号加倍.*不压音量条.*重合")
        self.assertRegex(recipe, r"命中区固定.*精简档只淡入.*关闭档.*UIA Invoke.*按键处理器.*回车.*Delete.*Esc.*暂停.*十五秒"
                                 r".*-screen\.png.*主屏截图.*-render\.png.*渲染图.*只检查姿态"
                                 r".*player-skip-layout\.txt.*独占 uosc 与真实媒体播放另验")

    def test_settings_search_pair_keeps_shortcut_geometry_and_distinct_actions(self) -> None:
        roles = read(ROOT / "docs/前端一致性.md")
        self.assertRegex(roles, r"ShortcutSearchBox.*SettingsSearchBox.*Theme/Styles\.xaml.*EgSearchBoxStyle"
                                r".*EgSearchLeadingTextBoxStyle.*EgSearchGlyphStyle.*36 DIP.*EgSearchCornerRadius"
                                r".*32,0,8,0.*VerticalContentAlignment=Center.*E721.*32 DIP.*EgBodyFontSize.*EgTextDimBrush")
        self.assertRegex(roles, r"左栏.*Theme/TextInputs\.xaml.*SettingsScroll.*FormInputs\.xaml.*EgWindowColor"
                                r".*EgBorderStrongColor.*1 DIP.*高对比度.*可点击.*跳过 Tab.*Raw.*关闭命中.*#搜索框同屏核对")
        guide = read(ROOT / "docs/开发与验证.md")
        body = guide.split("### 搜索框同屏核对", 1)[-1].split("\n## ", 1)[0]
        self.assertRegex(body, r"独立设置窗口.*同屏.*以右侧为基准.*普通、悬停、聚焦.*实际内框.*半透明.*高对比度.*主屏和进程")
        self.assertRegex(body, r"Ctrl\+F.*点击放大镜.*建议.*即时筛选.*清除键仅清文字.*清空筛选.*归还焦点.*中文输入法")
        self.assertRegex(body, r"settings.*shortcuts.*设置导航搜索与快捷键搜索共享控件面.*设置输入圆角"
                               r".*SettingsSearchNavigationTests.*KeyboardJourneyTests.*主屏截图和实际输入分开记录")
        self.assertIn("开发与验证.md#搜索框同屏核对", read(ROOT / ".claude/skills/momoka-runtime-proof/features/settings.md"))
        self.assertNotIn("设置的两处搜索保留原颜色／内边距", guide)

    def test_shortcut_recipe_distinguishes_text_filter_and_binding_reset(self) -> None:
        settings = read(FEATURES / "settings-search.md")
        self.assertLessEqual({"快捷键分类", "搜索快捷键", "ClearShortcutSearchButton"}, set(HANDLE.findall(settings)))
        self.assertRegex(settings, r"搜索框.*Tab.*已选分类.*按键框.*Shift\+Tab.*清空筛选")
        self.assertRegex(settings, r"方向键.*Home.*End.*回车.*空格")
        self.assertRegex(settings, r"Alt \+ \[.*字幕缩小.*播放与进度.*0 项.*长按快进倍速.*1 项.*清空筛选.*焦点")
        self.assertRegex(settings, r"按键框.*回车.*Ctrl\+F9.*冲突.*取消.*替换.*静音.*清除快捷键.*恢复默认快捷键")
        self.assertRegex(settings, r"截图.*全局搜索框.*长按快进倍速.*提交.*局部筛选.*焦点")
        self.assertRegex(settings, r"启用弹幕.*改绑.*关闭.*隐藏.*全部.*重新开启.*绑定.*恢复")
        guide = read(ROOT / "docs/弹幕与快捷键.md")
        self.assertRegex(guide, r"加号.*方向箭头.*当前绑定.*默认 →")
        self.assertRegex(guide, r"× 只清空文字.*清空筛选.*全部.*焦点回到搜索框")
        self.assertRegex(guide, r"取交集.*只统计可改绑动作.*跨度和倍速.*1 项")
        self.assertRegex(guide, r"Tab.*已选分类.*方向键.*Home.*End.*清空筛选.*Shift\+Tab")
        self.assertRegex(guide, r"弹幕.*隐藏.*保留绑定.*全部.*恢复可用")
        self.assertRegex(guide, r"快捷键页.*即时筛选.*旧行.*淡出副本.*其他设置")
        self.assertRegex(guide, r"改绑或清除.*录制框.*清除按钮.*焦点.*搜索框.*不抢")
        self.assertIn("settings-appearance-evidence.txt", read(ROOT / "docs/开发与验证.md"))
        self.assertIn("-Section settings,shortcuts -Strict -CopyScreenshots", read(ROOT / "docs/开发与验证.md"))
        self.assertIn("快捷键分类随可用动作更新", read(ROOT / "docs/后端能力矩阵.md"))

    def test_search_families_keep_query_submit_and_clearance(self) -> None:
        roles = read(ROOT / "docs/前端一致性.md")
        self.assertRegex(roles, r"EgSearchMinHeight.*36 DIP.*Find.*五处.*EgSearchBoxStyle.*EgSearchTextBoxStyle.*10,0,6,0"
                                r".*TitleSearchBox.*SearchInput.*MusicSearch.*TextInputs\.xaml.*版本搜索弹层.*SearchInput"
                                r".*SubtitleSearchInput.*DialogControls\.xaml.*垂直居中.*站点选择")
        self.assertRegex(roles, r"WallKeywordBox.*即时筛选.*EgSearchFieldStyle.*TextInputs\.xaml.*EgSearchGlyphStyle.*不命中"
                                r".*32,6,30,6.*两颗清除键")
        guide = read(ROOT / "docs/开发与验证.md")
        self.assertRegex(guide, r"search-pair-1100\.txt.*search-pair-760\.txt.*canvas.*expected.*恢复原主题和窗口底色"
                                r".*浅色截图仅供排查重绘差异")
        self.assertRegex(guide, r"Momoka\.Tests.*Momoka\.ResourceBrowserTests.*SearchLayout\.cs.*MoviePilotSearchShell\.cs"
                                r".*48 DIP.*可拖动区域.*焦点交接.*TitleSearchSource.*SourceTabs.*左侧.*SearchSubmit.*右端")
        self.assertRegex(guide, r"音乐库、版本搜索弹层、字幕页.*一个右侧查询键.*订阅墙.*立即变化.*还原.*一颗可见清除键.*读屏")

    def test_title_search_and_site_confirmation_guidance(self) -> None:
        recipe = read(FEATURES / "library-search.md")
        self.assertLessEqual({"InspectLibrary", "InspectResources", "搜索来源"}, set(HANDLE.findall(recipe)))
        roles = read(ROOT / "docs/前端一致性.md")
        guide = read(ROOT / "docs/开发与验证.md")
        search = guide.split("### 搜索页紧凑布局与站点记忆", 1)[1].split("\n##", 1)[0]
        for text in (recipe, roles, search):
            self.assertRegex(text, r"700 DIP.*固定在.*标题栏.*600 DIP.*低于 700 DIP.*放大镜.*页内")
            self.assertIn("亚克力", text)
        self.assertRegex(guide, r"focusMs.*focused.*searchFixed=true.*历史样本.*searchMotion.*searchCompleted.*不能.*混比")
        self.assertRegex(roles, r"精确资源面板.*片名空间不足时，搜索按钮换行")
        policy = read(ROOT / "docs/rules/架构与代码规范.md")
        self.assertRegex(policy, r"仅在 MoviePilot 已开启时.*来源下拉.*断线.*保留选中项.*阻止请求.*关闭 MoviePilot.*媒体库.*隐藏")
        for text in (search, read(ROOT / "docs/MoviePilot订阅.md")):
            self.assertRegex(text, r"断线.*保留选中项.*阻止请求.*关闭 MoviePilot.*隐藏.*回到媒体库")
            for phrase in ("默认搜索站点", "直接按默认站点搜索", "确认后搜索", "取消不保存", "恢复缓存", "服务端默认"):
                self.assertIn(phrase, text)
        self.assertRegex(search, r"输入新词.*点查询.*选站点甲后取消.*其他窗口.*search-keyword-sites-typed-screen\.png"
                                 r".*离开搜索页后，以原关键词重新进入.*search-keyword-sites-restored-screen\.png")
        self.assertIn("search-subtitle-sites-dialog-screen.png", search)
        privacy = read(ROOT / "PRIVACY.md")
        self.assertRegex(privacy, r"直接按默认站点搜索.*默认关闭.*取消不发送搜索请求.*手动偏好备份仅新增开关状态.*不包含站点映射、站点编号")
        self.assertRegex(privacy, r"Search default sites without asking.*off by default.*only the switch state.*exclude site mappings, site IDs")

    def test_search_dialog_roles_keep_headers_and_local_toolbar_exceptions(self) -> None:
        page = read(ROOT / "docs/前端一致性.md")
        self.assertRegex(page, r"ResourceSearch.*EgSearchBoxStyle.*EgSearchTextBoxStyle.*查询键.*EgPickerRowHeight.*32 DIP")
        self.assertRegex(page, r"VideoQueueSearchTerm.*EgSearchFieldStyle.*TextInputs\.xaml.*TextControlThemeMinHeight.*EgSearchMinHeight.*来源选择.*查找键")
        self.assertRegex(page, r"AnimeSearchInput.*HistoryQuery.*EgSearchBoxStyle.*EgPanelSuggestTextBoxStyle.*含标题.*不能据此.*MediaIdBox.*KeywordBox.*DownloadSearchText.*FilterText")
        self.assertRegex(page, r"DanmakuPanel\.Matching.*TextInputs\.xaml.*只有.*SeasonDateRow.*TextControlThemeMinWidth.*64 DIP.*五格.*右侧圆角.*屏蔽区")
        guide = read(ROOT / "docs/开发与验证.md")
        self.assertRegex(guide, r"1120 × 960.*760 × 820.*420 × 640.*\*S01E0\?\*\.mkv E02.*历史编号 2.*QueryButton.*DeleteButton.*焦点保留.*mp-series-search-<宽度>-screen\.png")
        self.assertRegex(guide, r"视频队列.*1280、760、360 DIP.*清空.*未请求.*下一部.*恰好一次.*next.*video-queue-search-<宽度>-screen\.png.*micro-motion.*不重复拍")
        self.assertRegex(guide, r"历史.*AniBT.*QueryButton.*anibt-episode-resources-screen\.png.*渲染图.*player-danmaku-episode-360-screen\.png.*两个宿主")

    def test_keyboard_and_inline_recipes_preserve_proof_boundaries(self) -> None:
        settings = read(FEATURES / "settings-search.md")
        library = read(FEATURES / "library-search.md")
        self.assertEqual(journey_doc_issues(self.index, settings, library), [])
        self.assertIn("InspectSettingsInlineHost", HANDLE.findall(settings))
        self.assertLessEqual({"InspectLibraryDetailKeyboard", "LibraryDetailKeyboardInstruction"}, set(HANDLE.findall(library)))
        self.assertIn("features/library-search.md#片库详情首键", read(SKILL.parent.parent / "momoka-runtime-proof/features/library.md"))
        self.assertLessEqual({"InspectPreviewKeyboard", "PreviewKeyboardInstruction"}, set(HANDLE.findall(library)))
        self.assertLessEqual({"InspectKeyboardJourneyManual", "InspectKeyboardJourneyManualFromSearch",
                              "InspectKeyboardJourneyManualFromResult"}, set(HANDLE.findall(library)))
        proof = SKILL.parent.parent / "momoka-runtime-proof/features"
        for file, target in (("settings", "settings-search.md#主窗内设置"), ("library", "library-search.md#键盘登录到设置"),
                             ("library", "library-search.md#海报预览首键")):
            with self.subTest(file=file):
                self.assertIn("features/" + target, read(proof / (file + ".md")))

    def test_keyboard_and_inline_claim_mutations_are_rejected(self) -> None:
        docs = [self.index, read(FEATURES / "settings-search.md"), read(FEATURES / "library-search.md")]
        for original, replacement, issue in (
            ("#主窗内设置", "#其他", "inline map"),
            ("#片库详情首键", "#其他", "detail keyboard map"),
            ("不再程序移焦", "先程序移焦", "detail origin"),
            ("后三步按 Shift+Tab", "后三步按 Tab", "detail directions"),
            ("physicalTab=true", "physicalTab=false", "detail evidence"),
            ("`Pointer` 状态均不能证明真实 Tab", "`Pointer` 状态可证明真实 Tab", "detail boundary"),
            ("#键盘登录到设置", "#其他", "keyboard map"),
            ("#海报预览首键", "#其他", "preview map"),
            ("PreviewKeyboardInstruction", "OtherInstruction", "preview start"),
            ("一次 Shift+Tab", "一次 Tab", "preview direction"),
            ("returned=True", "returned=False", "preview receipt"),
            ("直接聚焦均不能证明真实 Tab", "直接聚焦证明真实 Tab", "preview evidence"),
            ("B 图显示后再释放 A 图", "切换前释放 A 图", "late artwork"),
            ("跨卡异步调用仍未验证", "跨卡异步调用已验证", "late artwork"),
            ("从正式 `ShellPage.Open` 开始", "从真实建窗失败开始", "inline entry"),
            ("未触发真实建窗失败", "已触发真实建窗失败", "creation boundary"),
            ("单跑 `settings` 分区不执行", "单跑 `settings` 分区已执行", "inspect mode"),
            ("660 DIP", "760 DIP", "search entry"),
            ("SidebarSettings", "SettingsButton", "sidebar entry"),
            ("Shift+Tab", "Tab", "keyboard return"),
            ("plays=0", "plays=1", "keyboard receipt"),
            ("其他影片都不通过", "其他影片也通过", "keyboard identity"),
            ("stageKeyValid=true", "stageKeyValid=false", "keyboard events"),
            ("stageKeys=1", "stageKeys=0", "keyboard events"),
            ("760 指主窗宽度", "760 指独立窗宽度", "window evidence"),
            ("都不能证明第 6 步或完整流程", "都能证明完整流程", "seed boundary"),
            ("narratorTested=false", "narratorTested=true", "input boundary"),
        ):
            with self.subTest(issue=issue):
                self.assertTrue(any(original in doc for doc in docs))
                self.assertIn(issue, journey_doc_issues(*(doc.replace(original, replacement) for doc in docs)))

    def test_filter_capture_recipe_preserves_manual_and_secondary_boundaries(self) -> None:
        recipe = read(FEATURES / "library-search.md")
        self.assertRegex(recipe, r"自动 .*filter-return.*open.*exit.*reverse.*closed.*return")
        self.assertRegex(recipe, r"主屏.*-screen\.png.*副屏.*-render\.png.*检查台.*另存")
        source = read(ROOT / "src/Momoka.Shell/ShellNavigationProbe.FilterReturn.cs")
        self.assertEqual(re.findall(r'await CaptureAsync\("(\w+)"', source),
                         ["open", "exit", "reverse", "closed", "return"])
        self.assertEqual(source.count("SaveProbeScreenAsync("), 1)
        self.assertIn('if (!manual) await SaveProbeScreenAsync(prefix + "-screen.png");', source)

    def test_filter_input_recipe_separates_observed_mouse_from_invocation(self) -> None:
        recipe = read(FEATURES / "library-search.md")
        self.assertIn("InspectFilterInput", read(FEATURES / "README.md"))
        self.assertLessEqual({"InspectFilterInput", "FilterButton", "FilterCloseButton", "筛选", "关闭筛选"}, set(HANDLE.findall(recipe)))
        self.assertRegex(recipe, r"鼠标.*筛选.*Esc.*Enter.*鼠标.*关闭筛选.*Enter.*Esc")
        self.assertRegex(recipe, r"filter-input\.txt.*press=1 release=1.*keys=1.*valid=True.*complete writes=0 plays=0")
        self.assertRegex(recipe, r"70 毫秒.*不计.*自然")
        self.assertRegex(recipe, r"Invoke.*按下.*松开.*未验证.*坐标")
        self.assertRegex(recipe, r"自动离页.*返回.*排序.*程序")
        self.assertRegex(recipe, r"取消.*不计.*通过")

    def test_player_stop_handoff_uses_separate_bands_and_no_fullscreen_deadline(self) -> None:
        guide = read(ROOT / "docs/开发与验证.md")
        section = guide.split("**关闭前直接返回浏览页（R18）。**", 1)[-1].split("报告位于", 1)[0]
        self.assertRegex(section, r"5/12.*黄区.*1/2.*交界.*7/12.*蓝区.*三处读数均须完整.*只作诊断")
        self.assertRegex(section, r"窗口模式.*2∶1.*末次矩形须是恢复后的客户区.*至少 200 ms.*各至少 4 个.*黄区首尾不同")
        self.assertRegex(section, r"全屏模式.*末次矩形不能是恢复后的客户区.*不以时长判定.*各至多 2 个")
        self.assertIn("exit-fade-screen.png", section)
        fixture = read(ROOT / "tests/Momoka.PlayerMotionProbeTests/README.md")
        self.assertIn("--screen=-2", fixture)
        self.assertIn("开发与验证.md#隔离缩放像素回归", fixture)
        for source in (section, fixture):
            self.assertNotRegex(source, r"全屏[^。\n]*(?:<|少于|小于)\s*200\s*ms")

    def test_more_forms_reference_keeps_foreground_retry_separate_from_input(self) -> None:
        recipe = self.example_text
        self.assertIn("InspectMoreFormsReference", HANDLE.findall(recipe))
        self.assertRegex(self.index, r"dialogs\.md#更多表单与设置实屏.*InspectMoreFormsReference.*主屏和 UIA.*实际键鼠另验")
        self.assertRegex(recipe, r"匿名主屏检查台.*前台.*当轮树.*InspectMoreFormsReference.*点击一次.*more-forms.*UIA.*#设置与更多表单对照")
        self.assertRegex(recipe, r"more-forms-foreground\.json.*inspect=true.*confirmed=true.*stage=complete.*lost.*为空"
                                 r".*普通分区和检查台分列.*整轮无效.*禁止强行抢焦.*不计作实际键鼠")
        guide = read(ROOT / "docs/开发与验证.md")
        body = guide.split("## 设置与更多表单对照", 1)[-1].split("\n## ", 1)[0]
        self.assertRegex(body, r"settings-\{dark\|light\}-variants\.json.*more-forms-\{dark\|light\}-1100-variants\.json"
                               r".*switched.*returned.*同一输入实例.*草稿.*焦点.*临时禁用.*探针注入.*locked.*仍可编辑")
        self.assertRegex(body, r"more-forms-foreground\.json.*inspect=false.*保留该次失败.*dialogs\.md#更多表单与设置实屏"
                               r".*inspect=true.*分开计.*禁止强行抢焦")
        broken = recipe.replace("InspectMoreFormsReference", "InspectMoreFormsStale")
        self.assertIn("unknown control handle: InspectMoreFormsStale", validate_feature(self.example, broken))

    def test_missing_section_is_rejected(self) -> None:
        broken = self.example_text.replace("## Gotchas", "### Gotchas")
        self.assertIn("four ordered feature sections are required", validate_feature(self.example, broken))

    def test_more_form_input_recipe_requires_observed_keys_and_same_run(self) -> None:
        recipe = self.example_text
        self.assertLessEqual({"InspectMoreFormsInput", "MoreFormsInputInstruction"}, set(HANDLE.findall(recipe)))
        self.assertRegex(self.index, r"dialogs\.md#更多表单键鼠取消.*InspectMoreFormsInput.*不穿透.*同轮九步输入")
        body = recipe.split("### 更多表单键鼠取消", 1)[-1].split("\n##", 1)[0]
        self.assertRegex(body, r"独立匿名主屏.*当轮树.*InspectMoreFormsInput.*UIA.*仅准备前件.*MoreFormsInputInstruction"
                               r".*一个动作.*提示更新.*前后 UI 树和主屏截图.*不会自动截图")
        self.assertRegex(body, r"左键按下并释放.*NameBox.*按 Tab.*NameLock.*Shift\+Tab.*NameBox")
        self.assertEqual(re.findall(r"Ctrl\+[AZ]|Backspace", body), ["Ctrl+A", "Backspace", "Ctrl+Z", "Ctrl+A", "Backspace"])
        self.assertRegex(body, r"两次清空.*禁用保存.*原文恢复.*保存可用")
        self.assertRegex(body, r"本轮 `screenshotId`.*右侧.*空白遮罩.*单击一次左键.*底页没有收到按下.*保留失败.*不补焦.*读屏另验")
        self.assertRegex(body, r"more-forms-input\.json.*more-forms-input-route\.json.*同一 `run`.*Steps=9.*passed=true"
                               r".*underlying=0.*result=None.*action=backdrop-press.*physicalKeys=true.*physicalPointer=true.*零写入、零播放")
        broken = recipe.replace("MoreFormsInputInstruction", "MoreFormsObsoleteInstruction")
        self.assertIn("unknown control handle: MoreFormsObsoleteInstruction", validate_feature(self.example, broken))

    def test_missing_preconditions_are_rejected(self) -> None:
        broken = self.example_text.replace("Preconditions:", "Preparation:")
        self.assertIn("drive preconditions are required", validate_feature(self.example, broken))

    def test_invented_control_is_rejected(self) -> None:
        broken = self.example_text.replace("AutomationId: `InspectOutsideDismiss`", "AutomationId: `UnknownVerificationButton`")
        self.assertIn("unknown control handle: UnknownVerificationButton", validate_feature(self.example, broken))

    def test_broken_source_link_is_rejected(self) -> None:
        broken = re.sub(r"ShellNavigationProbe\.[\w.]+\.cs", "NoVerificationSource.cs", self.example_text)
        issues = validate_feature(self.example, broken)
        self.assertTrue(any(issue.startswith("missing link:") for issue in issues))
        self.assertIn("the recipe must link its control source", issues)

    def test_cached_ui_index_is_rejected(self) -> None:
        broken = self.example_text + "\n`sky.click({element_index: 12})`\n"
        self.assertIn("UI indexes must come from the current observation", validate_feature(self.example, broken))

    def test_standalone_chapter_preview_explains_what_moves_and_what_stays(self) -> None:
        guide = read(ROOT / "docs/开发与验证.md")
        section = guide.split("## 独占 uosc 离线交互回归", 1)[1].split("\n## ", 1)[0]
        self.assertRegex(section, r"独占时间轴.*指针竖线.*片头或片尾.*向左.*上移.*round\(8 × state\.scale\)"
                                  r".*竖线、命中章节和实际跳转时刻保持不变.*逐像素.*长标题换行.*省略号"
                                  r".*缩略图放不下时保留时间和章名.*再次显示缩略图.*仅时间.*左侧.*ASS.*主屏显示另验")

    def test_standalone_skip_distinguishes_real_samples_and_lua_input(self) -> None:
        guide = read(ROOT / "docs/开发与验证.md")
        self.assertRegex(guide, r"standalone-red\.mp4.*standalone-cyan\.mp4.*同一个 mpv 窗口.*真实鼠标操作")
        self.assertRegex(guide, r"青色样片暂停.*momoka-skip-offer.*standalone-playback-probe\.txt"
                                r".*standalone-skip-opening-screen\.png.*standalone-skip-ending-screen\.png"
                                r".*standalone-skip-cleared-screen\.png.*亮像素数.*24 个.*6 个.*无音轨"
                                r".*音量条避让、缩放和命中.*#独占-uosc-离线交互回归")
        section = guide.split("## 独占 uosc 离线交互回归", 1)[1].split("\n## ", 1)[0]
        self.assertIn("py tools/test-uosc.py --output work/uosc-interaction-run", section)
        self.assertRegex(section, r"独占界面说明.*assets/mpv-ui/README\.md.*中英文.*760×500.*1100×680"
                                  r".*全屏缩放.*逐像素.*静音热区.*320×300.*100 再到 0.*静音一次.*跳过一次.*暂停零次")

    def test_case_without_stable_control_is_rejected(self) -> None:
        broken = HANDLE.sub("control named by position", self.example_text)
        self.assertIn("the recipe needs at least one stable control handle", validate_feature(self.example, broken))


if __name__ == "__main__":
    unittest.main(verbosity=2)
