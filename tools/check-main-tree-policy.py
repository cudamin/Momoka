"""Check the repository's layered development policy and the routes to its authoritative sections.

Run: py tools/check-main-tree-policy.py --self-test
Reads selected repository documents and runs in-memory counterexamples. The checks
pin decisions and links to their owners and catch specific retired or conflicting
phrases. They cannot validate arbitrary wording or product behavior.
It also enforces the structural rules that prose alone used to carry: forbidden
package kinds, policy or skill mirrors in tool-private directories, static project
layering, release version / NOTICE / approved-payload consistency, and personal
machine paths in core rule documents.
No application or Git mutations.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import os
import subprocess
import tempfile
import xml.etree.ElementTree as ET
from pathlib import Path
from posixpath import dirname, relpath
import re

POLICY = "CLAUDE.md"
AGENTS = "AGENTS.md"
RULE_ARCH = "docs/rules/架构与代码规范.md"
RULE_SECURITY = "docs/rules/安全与凭据.md"
RULE_VERIFY = "docs/rules/验证与交付.md"
RULE_RELEASE = "docs/rules/发布与依赖.md"
RULE_COLLAB = "docs/rules/协作与文档.md"
POLICY_FILES = (POLICY, AGENTS, RULE_ARCH, RULE_SECURITY, RULE_VERIFY, RULE_RELEASE, RULE_COLLAB)

PACKAGE_REF = re.compile(r"<PackageReference\b[^>]*>")
PROJECT_REF = re.compile(r"<ProjectReference\b[^>]*>")
ATTRIBUTE = re.compile(r'(\w+)="([^"]*)"')
PERSONAL_PATH = re.compile(r"(?:[A-Za-z]:\\Users\\|(?<![A-Za-z0-9_])/[a-z]/Users/|(?<![A-Za-z0-9_])/Users/)")
VERSION_FORMAT = re.compile(r"^\d+\.\d\.\d$")
REPO_TREE_URL = "https://github.com/cudamin/Momoka/tree/v"
# 工具私有目录不得镜像政策或技能；.claude 是唯一允许放技能的位置。
MIRRORED_NAMES = ("SKILL.md", "CLAUDE.md", "AGENTS.md")
ALLOWED_HIDDEN_DIRS = {".claude", ".github", ".git"}
SKIP_DIRS = {"bin", "obj", "work", "artifacts", "node_modules", ".git", "outputs", "shots"}

DOC = "docs/开发与验证.md"
SKILL = ".claude/skills/momoka-verification/SKILL.md"
WINUI_VALIDATION = ".claude/skills/momoka-verification/references/winui-validation.md"
RELEASE = ".claude/skills/momoka-release/SKILL.md"
RELEASE_DETAILS = ".claude/skills/momoka-release/references/release-details.md"
RUNTIME_PROOF = ".claude/skills/momoka-runtime-proof/SKILL.md"
CODE_REVIEW = ".claude/skills/momoka-project-code-review/SKILL.md"
FRONTEND = "docs/前端一致性.md"
LEDGER = "docs/待交付批次.md"
MATRIX = "docs/后端能力矩阵.md"
PULL_REQUEST_TEMPLATE = ".github/PULL_REQUEST_TEMPLATE.md"
WINUI_SHELL = ".claude/skills/momoka-winui-shell/SKILL.md"
RETIRED_GALLERY_MAP = ".claude/skills/momoka-winui-shell/references/gallery-source-map.md"
RELEASE_PACKAGING = "Close delivery items, package, and publish"
RELEASE_STAGES = ("Select the candidate", "Verify and repair", RELEASE_PACKAGING)
RELEASE_STEP_COUNTS = {"日常维护": 4, RELEASE_PACKAGING: 4}

# Each entry maps owner file -> section title -> tuples of fragments belonging to one decision
# (a paragraph, bullet or table row) inside that section.
DECISIONS: dict[str, dict[str, tuple[tuple[str, ...], ...]]] = {
    POLICY: {
        "优先级与完成条件": (
            ("P0 红线", "授权", "真实数据与凭据", "证据真实性"),
            ("P1 必做", "阻断", "检查并集"),
            ("P2 默认", "等效实现", "证据", "不突破硬性依赖边界"),
            ("上下文压缩后先重读", "当前工作树"),
            ("可独立回滚", "一个 Git 提交", "新增或扩展", "#每次修改的测试与交付"),
            ("待提交差异", "调用链", "错误出口"),
            ("失败", "未执行", "不适用", "缺少", "未验证"),
        ),
        "用户自行验收": (
            ("我自己验收", "我来测试", "不强制新增、扩展或运行测试", "不跑探针", "不为了合并再补跑"),
            ("优先于本仓库所有规则、手册和技能", "项目规则及工具改动", "不额外构建测试项目或探针件"),
            ("AI 未运行测试或探针", "不算本轮受阻", "不自动追加待统一验证任务", "合并仍须用户授权"),
        ),
        "每次修改的测试与交付": (
            ("AI 承担验收时的默认要求", "#用户自行验收"),
            ("每个逻辑变更必须新增或扩展相关测试", "纯重构", "文案", "配置", "文档", "项目规则", "验证工具",
             "按实际改动面选择", "禁止仅运行既有测试代替编写相关测试"),
            ("每个新增功能必须编写", "可重复执行", "模拟真实用户使用流程测试", "在本次代码上通过后才能交付",
             "正常页面、控件或命令入口", "沿生产调用链", "用户可观察的最终结果", "实际驱动控件",
             "不能仅调用底层辅助函数或检查源码字符串代替流程测试", "替身只放在服务或系统边界", "授权要求"),
            ("每次修改或新增功能都须逐项提供本次验收实证", "本次改动对应的代码或产物",
             "实际运行截图", "页面和状态", "相同环境和输入下改动前后的实测数据", "测量条件、指标和单位",
             "功能变更或缺陷修复附操作步骤和实际结果", "文档、项目规则和工具改动附直接覆盖改动的检查输出"),
            ("测试入口、输入、操作步骤、预期结果、实际测试命令和本次结果", "交付回复逐项写明实际结果并附证据或可查阅的路径",
             "缺少必需实证标为未验证", "说明阻碍和补验入口", "所有必需测试须在本次代码上通过，并提供对应实证，才算完成交付",
             "未编写、未执行、跳过或失败都阻断交付", "不能免测"),
        ),
        "规则执行表": (
            ("测试临时目录", "FixtureDirectory", "check-main-tree-policy.py", "TestHarnessTests"),
            ("用例中断", "CardImageContext", "ItemUserStateContext", "library-resume-paging-fixture", "detail-action-readiness-fixture"),
            ("探针自测", "probe-gate.ps1 -Mode selftest", "results.json", "Remove-RegressionFixture"),
            ("清理工作树只走", "tools/remove-worktree.ps1", "失败即停", "test-remove-worktree.ps1"),
            ("已合并临时树", "关联桌面快捷方式", "同一次清理", "自动推断分支", "质量入口", "Windows CI"),
            ("发布目录", "Move-WorktreeToDeleteHolding", "test-maintenance.ps1", "test-release-maintenance.ps1"),
        ),
        "按改动内容查阅规则": (
            ("架构与代码规范", "docs/rules/架构与代码规范.md"),
            ("安全与凭据", "docs/rules/安全与凭据.md"),
            ("验证与交付", "docs/rules/验证与交付.md"),
            ("发布与依赖", "docs/rules/发布与依赖.md"),
            ("协作与文档", "docs/rules/协作与文档.md"),
        ),
        "按任务选用技能": (
            ("跑日常维护", f"{RELEASE}#日常维护", "维护范围内", "提交检查", "推送到 GitHub"),
            ("通用技能", "winui-app", "用户级技能目录", "不绑定特定切换器路径"),
            ("交付回复用简体中文", "实际通过、失败或待验", "不贴代码"),
        ),
    },
    AGENTS: {
        "Momoka 跨工具规则路由指引": (
            ("极简薄路由入口", "不复述、不另立任何项目规则"),
            ("上下文压缩后", "必须先读当前工作树的", "[CLAUDE.md](CLAUDE.md)"),
            (".claude/skills/*/SKILL.md", "禁止在工具私有目录镜像规则或技能"),
        ),
    },
    RULE_ARCH: {
        "动手前核对项目配置": (
            ("global.json", ".csproj", "nuget.config", "前滚策略", "$HOME/.dotnet/dotnet.exe"),
            ("未跟踪的原生库", "libmpv-2.dll", "ReparsePoint", "隐式依赖", "记录缺件及受阻的检查"),
        ),
        "分层与代码风格": (
            ("禁止 Core 引用 Shell", "框架外运行时", "ViewModels 禁止回依赖 Views", "架构专项"),
            ("Core.Diagnostics 不依赖其他 Core 命名空间", "Core.Infrastructure 仅允许依赖 Momoka 与 Core.Diagnostics",
             "Core 命名空间双向环只减不增"),
            ("后端能力矩阵", "显隐、契约测试", "分管线检查", "仅内置独占管线可用", "MpvCustomConfig"),
            ("ViewModel 行数预算由", "DevelopmentStructureTests", "登记[源码结构]"),
            ("文本编码与行尾由", "tools/check-diff.ps1", "tools/check-scripts.ps1"),
            ("AgreementsTests", "逐项更新并运行", "BannedSymbols.txt", "NoWarn", "实测现场与失效条件", "async void", "兜底异常"),
        ),
        "异常、并发与数据兼容": (
            ("丢弃迟到结果", "复查该身份及权限", "切换默认账号", "原账号退出"),
            ("结果未知", "禁止对回执丢失的写入盲目重发", "实际调用次数"),
            ("损坏文件", "无效输入须报错且不写入", "旧快照不能覆盖新值"),
        ),
        "参考与复刻先读源码": (
            ("版本源码", "固定提交或版本", "未引用外部实现", "直接查本仓"),
        ),
        "界面材质与平台冲突确认": (
            ("微软官方指南", "WinUI Gallery 源码只作参考", "不作标准", "前端一致性"),
            ("平台硬限制", "先只读核对版本与依据", "硬限制不能靠确认解除"),
            ("跟随系统、浅色、深色", "系统浅色配色", "旧色板只用于兼容和诊断", "Windows 高对比度优先"),
            ("主题预设", "AppearancePresets", "当前有效深浅", "继续微调", "当前活动档",
             "保留字体、字号、字重、颜色模式和透明效果"),
            ("EgDialogSurfaceStyle", "EgDetailMenuPresenterStyle", "商店版式薄表面",
             "旧半透明叠层和按钮亚克力档位已退役", "WinUI 验证矩阵"),
        ),
        "功能可用性与显隐": (
            ("MoviePilot 字幕", "始终显示", "保留选中项", "阻止请求"),
        ),
        "弹窗": (
            ("点外关闭", "只返回取消", "禁止触发保存或确认"),
            ("EgDialogSurfaceStyle", "DialogChromeTests", "IsLightDismissEnabled"),
        ),
    },
    FRONTEND: {
        "2.5 色彩和主题角色": (
            ("主题预设", "原生下拉框", "28 套中文名称", "显示名称与稳定标识分离",
             "默认、赤陶、暖砂、奶油猫、莓果粉、常绿森林、晴空蓝、复古暖棕、靛蓝、珊瑚红",
             "青瓷、矩阵、青柠、夜枭、北境、暖灰、松石绿、暮蓝",
             "暮橙、流光、玫瑰松、紫水晶、日光、古寺、东京之夜、极简黑白、深海蓝、雾蓝",
             "每套预设提供深浅配色", "清空该档的颜色微调", "保留字体、字号、字重、颜色模式和透明效果"),
            ("自定义", "已选预设仍提供未修改颜色的基础值", "重新应用该套颜色"),
            ("圆形 Aa 色样", "圆底使用当前模式下该预设的应用背景色", "字母使用强调色",
             "收起的已选项", "普通设置下拉不显示色样或占位间距", "不产生额外读屏节点"),
            ("名称右侧", "四段配色预览条", "窗口背景、卡片底色、正文、强调色", "展开与收起时均显示",
             "预览条宽度随剩余空间缩小", "不挤出名称和原生下拉箭头",
             "同步当前生效配色", "普通下拉不显示预览条，也不预留条带空间", "不额外增加点击或读屏目标"),
            ("默认共用预设", "选择预设只影响当前档", "恢复当前外观", "颜色微调、字体、字号和字重重置为默认"),
        ),
    },
    RULE_SECURITY: {
        "凭据": (
            ("客户端持久化须走", "ISecretProtector", "DPAPI", "wrangler secret", "wrangler.jsonc", "DandanPlayBuiltIn"),
            ("凭据禁止进入 URL", "子进程参数", "禁止鉴权跨源", "按未支持处理"),
            ("占位令牌", "禁止出口", "check-report-credentials.py", "--file", "疑似值必须为零"),
            ("隐私", "最小必需字段", "保存位置与撤销方式", "PRIVACY.md", "无遥测、广告和使用统计"),
        ),
    },
    RULE_VERIFY: {
        "播放相关改动的验证（三档）": (
            ("默认展示", "不起播", "隔离目录"),
            ("隔离本地播放", "不登录、不上报", "拒绝 URL", "两段哈希"),
            ("真实服务器播放或写入", "明确授权", "账号和操作", "未获授权改用匿名夹具"),
        ),
        "四道闸门与日常交付": (
            ("本节各级检查均适用", "每次修改的测试与交付", "测试和验收实证要求", "混合批次取各项必需检查的并集"),
            ("提交级", "编译受影响项目及测试", "运行新增或扩展的用例", "纯文档补相关文档测试", "不发布应用"),
            ("批次级", "日常 UI 按改动运行相关测试", "libmpv-2.dll", "禁止绕过发布", "自动发布本树", "刷新快捷方式", "体验刷新不销账", "仅合并不触发"),
            ("统一交付级", "用户明确要求", "目标提交", "已纳入", "最终整合代码", "闸门 1", "闸门 2", "闸门 3"),
            ("交付即统一验证", "新增或扩展的相关测试在最终整合代码上的结果", "被阻断项的具体原因"),
            ("纯文档交付", "规则与技能", "文档验收", "混合批次"),
            ("候选件验收", "候选目录", "-Exe", "原样切换", "快捷方式"),
            ("四闸全验", "发新版本", "升级依赖或分析器", "失败、跳过或未执行", "阻断"),
            ("四闸全验", "不含本次改动", "-UpdateBaseline", "不能当基线", "新增红禁止直接写入基线",
             "相对基线无新增红", "既有红逐条登记"),
            ("高风险 XAML", "首次引用控件基样式", "跨资源字典取键", "字典加载顺序",
             "匿名隔离", "应用模板", "无法安全隔离或加载失败时，暂缓体验发布"),
            ("本地桌面体验", "需要 libmpv 才能出现或验证", "`playback` 探针分区", "拿不准时按播放相关处理",
             "Momoka.lnk", "含批准 `libmpv-2.dll`", "独立快捷方式", "禁止用于安装包"),
            ("tools/quality.ps1", "0 警告、0 错误", "-SkipBuild", "-SkipDuplication", "仅供定位", "重复率超预算", "提交说明写理由"),
            ("编译成功才可", "--no-build", "失败 0、跳过 0", "tools/run-regressions.ps1", "deferred", "-All -IncludeExternal",
             "summary.json", "无延期、跳过、失败及遗漏"),
            ("tools/publish.ps1", "verify-publish.ps1", "TargetPath", "WorkingDirectory", "tools/shortcut.ps1",
             "无空格或标点", "<中文简述>.lnk", "不带 `Momoka-` 前缀", "改了什么或新增了什么功能"),
            ("本次发布件", "selfcheck-diff.ps1", "selfcheck-baseline.txt", "check-report-credentials.py --file",
             "缺项", "通过降级", "只比较既有报告", "禁止靠接纳失败"),
        ),
        "探针范围与复验": (
            ("日常改动与统一交付", "只跑受影响分区", "仅合并不跑探针", "高风险"),
            ("普通发版", "预发布", "核心冒烟", "-Profile smoke", "再补受影响分区", "专项证据"),
            ("高风险改动", "大规模重构", "框架升级", "最终整合代码", "-Profile all",
             "默认不跑的必需项按分区显式补验"),
            ("按需全量检查", "用户明确要求全验或全量探针", "不设定时任务", "不触发发版"),
            ("shell-probe-scope.txt", "分区结果不能冒充全量", "保留首次失败报告", "只复跑受影响分区",
             "疑似偶发失败单独登记", "未解释的新增失败仍阻断", "禁止用重试结果更新基线"),
        ),
        "资源占用与等待": (
            ("SelfCheckRun.MutexName", "只读探针", "可中断等待", "释放后由正式操作重新取得锁", "竞争失败继续等待"),
            ("禁止结束用户或其他会话的进程、绕过锁", "最多等待 30 秒", "跳过本次发布", "快捷方式仍指向旧版"),
            ("超时或确需用户处理", "具体占用", "未完成检查"),
            ("宿主系统写入可见状态", "匿名测试标识", "自清理测试状态", "禁止残留测试项"),
        ),
        "工程韧性与并发冲突防御": (
            ("并行开发冲突", "bin/", "obj/", "artifacts/"),
            ("配置注入隔离", "tests/"),
            ("文档维护时效", "7 天", "stale", "显式提示", "禁止无限制积压"),
            ("既定例外登记", "待交付批次台账", "selfcheck-baseline.txt", "Agreements.txt", "禁止为规避告警"),
        ),
    },
    RULE_RELEASE: {
        "无人值守执行": (
            ("日常维护", "销账", "日志", "打包和发布", "无需等待用户确认", "本轮授权"),
            ("AI 自行决定执行中的技术取舍", "修复", "复验", "继续下一步"),
            ("只记录受阻事项", "完成其余独立步骤", "最终汇报", "恢复入口"),
        ),
        "发布状态与销账": (
            ("第二、三段各用一位", "满十向前进位", "`0.1.9 → 0.2.0`", "Directory.Build.props", "UpdateTests",
             "实际程序集", "清单身份", "store-identity.json", "自包含与框架依赖"),
            ("预发布与正式发布均须明确上传授权", "四闸", "验收全过", "目标提交", "SHA-256", "上传状态",
             "tools/installer.ps1", "Mandatory Label\\Low"),
            ("默认发布 `Pre-release`", "保持原有 `Latest` 指向", "不生成微软商店安装包",
             "用户明确要求正式版时", "设为 GitHub `Latest`", "未签名的微软商店 MSIX 供用户上传"),
            ("`Momoka <版本号>`", "`v<版本号>`", "预发布状态仅用 GitHub 的 `Pre-release` 标记"),
            ("简体中文", "普通用户角度", "新增功能和问题修复", "MoviePilot 和各媒体库的适配版本", "安装包未签名",
             "推荐从微软商店下载", "安装步骤、验证结果和已知问题留在各自的项目记录里", "省略技术术语和代码"),
            ("日志复查", "发版前主动复查已有应用日志", "候选件验收时再复查本轮闸门、探针和运行日志",
             "操作、失败阶段和有证据的原因", "PROGRESS.md", "待交付批次台账", "核对原因再归并",
             "当前候选已包含修复时引用原记录", "当前候选版本复现时重开", "无结果、环境或上游问题可沿用仍适用的结论",
             "原因、触发条件或影响变化时重新排查", "AI 根据问题归属、当前版本的复现证据和实际影响自行决定是否修复",
             "需要修复的直接处理并重跑受影响检查", "其余记录结论和依据", "必需检查失败、跳过或未执行仍阻断"),
            ("只关闭已合入 master", "目标提交", "必需检查全过", "交付产物已核对", "继续保留"),
            ("合并后的代码必须重新验证", "分支报告只覆盖该分支", "原样切换到主树实际目录", "刷新并核对快捷方式"),
            ("先完成目标范围内的待交付事项", "打发行包前销账已满足条件的条目",
             "要求核对发行包或上传结果的条目，在取得对应证据后销账"),
            ("check-release-ledger.py", "promote-publish.ps1", "installer.ps1", "publish.ps1", "本条关闭", "本条仍开放"),
            ("仅关闭台账记录", "按用户令关闭，未经验证", "未经验证的关闭不算交付通过"),
        ),
        "依赖与分析器升级": (
            ("稳定发行版", "传递依赖", "未核", "NuGetAudit=false", "不替代依赖维护的漏洞审计", "先还原", "四道闸门"),
            ("独立可信来源", "tools/refresh-analyzers.ps1 -Check", "禁止从待验发布目录反向生成白名单"),
            ("分发权未核实", "适用的对应源码义务", "禁止装入发行包"),
        ),
    },
    RULE_COLLAB: {
        "Git 与协作": (
            ("唯一长期主树", "一个写入会话", "主树已有他人/用户未提交改动时用独立工作树"),
            ("只在用户明确要求合并时合入 master", "未合并保留分支"),
            ("按内容确认全部进入 master", "工作树干净", "没有未保留改动或独有提交", "没有其他会话占用",
             "立即删除分支快捷方式、临时分支及其工作树", "任一项不明则登记待清理", "未合并分支禁止删除"),
            ("清理工作树只走 `tools/remove-worktree.ps1`", "git clean -ffdx", "Windows 回收站", "120 万条",
             "git worktree remove", "robocopy", "失败即停"),
            ("只暂存本任务", "禁止将 `.gitignore` 排除", "libmpv-2.dll", "不写死协作者模型版本", "获明确上传授权后", "git push origin master"),
        ),
        "文档查阅与维护": (
            ("对外支持文档", "已实测服务端版本", "未验证范围", "严禁写入私网 IP"),
            ("官网仓库与 Worker", "cudamin/Mmoka-web-cloudflare-", "本仓库不保留", "tests/danmaku-credential.test.mjs"),
            ("只在", "CLAUDE.md", "薄路由约束", "同步链接它的手册、技能与受影响检查", "退役旧指令"),
            ("可复用的结论放回维护入口", "删除重复文档前核对链接", "保留独有的许可、证据及未决事项"),
            ("交接文档", "handoff", "系统临时目录", "脱敏且不重复已有产物"),
            ("文档验收", "check-docs.py", "check-main-tree-policy.py --self-test", "check-report-credentials.py", "纯文档不构建应用"),
            ("进展按月分卷", "只保留当月记录与归档索引", "docs/archive/progress/", "PROGRESS-<YYYY-MM>.md",
             "跨文档锚点改指对应月份卷", "规则、技能、检查工具与测试按根文件与归档卷并集读取"),
        ),
    },
    RELEASE: {
        "日常维护": (
            ("明确要求", "跑日常维护", "依次", "GitHub Release", "明确的发版请求"),
            ("1. ", "补齐", "剩余工作", "最终整合代码", "统一交付验证", "复验", "核对交付结果后关闭", "仍受阻的部分保留"),
            ("2. ", "每个分卷实际读到的字节位置", "AI 根据复现证据和影响自行决定是否修复", "需要修复时直接处理",
             "补测试", "重新验收受影响的交付事项", "恢复为待交付", "覆盖缺口"),
            ("3. ", "刷新桌面快捷方式", "tools/shortcut.ps1", "Momoka.lnk", "artifacts/publish/win-x64/Momoka.exe",
             "TargetPath", "WorkingDirectory", "libmpv-2.dll", "不改为指向候选件或体验件", "补验入口"),
            ("4. ", "适用的提交检查", "整个待推送范围", "授权范围和提交检查均满足", "git push origin master", "回读远端提交"),
        ),
        "Select the candidate": (
            ("1. ", "pending-delivery ledger", "complete the remaining work for each included batch"),
            ("2. ", "Before building the release candidate", "review existing application logs",
             "Decide independently which new errors warrant a fix", "make the fixes directly", "add regression tests"),
        ),
        "Verify and repair": (
            ("ordinary release", "-Profile smoke -SingleScreen", "remaining affected sections", "-Section",
             "-Profile all", "shell-probe-scope.txt", "skipped by default"),
            ("2. ", "complete gate 2 command", "docs/开发与验证.md#现行规范先读这里", "`-ExternalNode`",
             "`-ExternalNodeModules`", "`-ExternalBrowser`", "summary.json"),
            ("Before promoting the candidate", "review the new gate, probe, and runtime logs",
             "decide which newly logged errors need a fix", "Diagnose each failed check",
             "fix product or test issues in scope", "rerun the affected checks"),
            ("After all required checks pass", "references/release-details.md#resume-candidate-promotion",
             "promote-publish.ps1", "TargetPath", "WorkingDirectory"),
        ),
        RELEASE_PACKAGING: (
            ("1. ", "Before packaging", "close the ledger items", "required checks passed",
             "local deliverable was checked", "awaiting package or upload evidence open"),
            ("2. ", "Build and verify", "requested distributables", "only remaining requirement was a package check that now passes",
             "For a stable release, carry the previous test version's updates into the notes"),
            ("3. ", "publish the Release", "Read back"),
            ("4. ", "only remaining requirement was an upload check that now passes", "preserve the release tag"),
        ),
    },
    RELEASE_DETAILS: {
        "Triage application logs": (
            ("all retained parts", "only a time window", "from the beginning", "rotated"),
            ("log-review.json", "source and part name", "byte offset", "SHA-256 of the reviewed prefix",
             "partial", "after recording the findings"),
            ("new part", "shorter", "prefix has changed", "read failure", "run ID"),
        ),
        "Write GitHub release notes": (
            ("bro", ".cc-switch", "SKILL.md", "plain human language"),
            ("carry the previous test version's updates into the notes", "include its 新增功能 and 问题修复 entries as well",
             "cover every change since the previous stable release", "instead of only what came after the test version"),
        ),
        "Store package only": (
            ("docs/开发与验证.md#单独生成商店包", "verified", "MSIX path and SHA-256"),
        ),
        "Resume candidate promotion": (
            ("promotion.json", "before moving", "relative paths and SHA-256", "previous-*", "publish lock", "shortcut name"),
            ("official directory matches the verified candidate", "shortcut", "ledger"),
            ("candidate still matches", "previous official", "promote-publish.ps1"),
            ("official directory is missing", "one new backup", "restore", "Assert-PublishProcessesStopped"),
            ("conflicting directory", "preserve", "rebuild and verify"),
        ),
        "Assemble and verify the distributables": (
            ("Before the first remote write", "already authorized channel and actions", "previous Latest tag",
             "expected asset names and SHA-256", "compare the remote commit", "complete missing steps"),
        ),
    },
}

# Consumer documents route to the layered owner file and anchor instead of restating mandatory decisions.
ROUTES: dict[str, tuple[tuple[str, str], ...]] = {
    "CONTRIBUTING.md": (
        (POLICY, "每次修改的测试与交付"),
        (RULE_COLLAB, "文档查阅与维护"),
    ),
    POLICY: (
        (RULE_ARCH, "动手前核对项目配置"),
        (RULE_ARCH, "分层与代码风格"),
        (RULE_ARCH, "异常并发与数据兼容"),
        (RULE_ARCH, "参考与复刻先读源码"),
        (RULE_ARCH, "界面材质与平台冲突确认"),
        (RULE_ARCH, "功能可用性与显隐"),
        (RULE_ARCH, "弹窗"),
        (RULE_SECURITY, "凭据"),
        (RULE_VERIFY, "播放相关改动的验证三档"),
        (RULE_VERIFY, "四道闸门与日常交付"),
        (RULE_VERIFY, "资源占用与等待"),
        (RULE_VERIFY, "工程韧性与并发冲突防御"),
        (RULE_RELEASE, "发布状态与销账"),
        (RULE_RELEASE, "依赖与分析器升级"),
        (RULE_COLLAB, "git-与协作"),
        (RULE_COLLAB, "文档查阅与维护"),
        (RELEASE, "日常维护"),
    ),
    AGENTS: (
        (POLICY, "按改动内容查阅规则"),
        (POLICY, "按任务选用技能"),
    ),
    PULL_REQUEST_TEMPLATE: (
        (POLICY, "每次修改的测试与交付"),
    ),
    DOC: (
        (RULE_COLLAB, "git-与协作"),
        (RULE_VERIFY, "四道闸门与日常交付"),
        (RULE_VERIFY, "探针范围与复验"),
        (RULE_VERIFY, "资源占用与等待"),
        (RULE_RELEASE, "发布状态与销账"),
        (RULE_VERIFY, "播放相关改动的验证三档"),
        (POLICY, "每次修改的测试与交付"),
    ),
    SKILL: (
        (RULE_COLLAB, "git-与协作"),
        (RULE_VERIFY, "四道闸门与日常交付"),
        (RULE_VERIFY, "探针范围与复验"),
        (RULE_VERIFY, "资源占用与等待"),
        (RULE_RELEASE, "发布状态与销账"),
        (POLICY, "每次修改的测试与交付"),
    ),
    RUNTIME_PROOF: (
        (RULE_VERIFY, "播放相关改动的验证三档"),
    ),
    CODE_REVIEW: (
        (RULE_COLLAB, "git-与协作"),
    ),
    RELEASE: (
        (RULE_COLLAB, "git-与协作"),
        (RULE_RELEASE, "无人值守执行"),
        (POLICY, "每次修改的测试与交付"),
        (RULE_VERIFY, "四道闸门与日常交付"),
        (RULE_VERIFY, "探针范围与复验"),
        (RULE_VERIFY, "资源占用与等待"),
        (RULE_RELEASE, "发布状态与销账"),
        (RULE_VERIFY, "播放相关改动的验证三档"),
        (RULE_SECURITY, "凭据"),
    ),
    RULE_RELEASE: (
        (RULE_VERIFY, "探针范围与复验"),
    ),
    RELEASE_DETAILS: (
        (RULE_RELEASE, "发布状态与销账"),
    ),
    FRONTEND: (
        (RULE_ARCH, "界面材质与平台冲突确认"),
        (RULE_VERIFY, "四道闸门与日常交付"),
        (POLICY, "每次修改的测试与交付"),
    ),
    LEDGER: (
        (RULE_COLLAB, "git-与协作"),
        (RULE_VERIFY, "四道闸门与日常交付"),
        (RULE_RELEASE, "发布状态与销账"),
        (POLICY, "每次修改的测试与交付"),
    ),
    MATRIX: (
        (RULE_VERIFY, "播放相关改动的验证三档"),
    ),
    WINUI_SHELL: (
        (RULE_ARCH, "动手前核对项目配置"),
        (RULE_ARCH, "界面材质与平台冲突确认"),
        (RULE_ARCH, "参考与复刻先读源码"),
        (RULE_VERIFY, "四道闸门与日常交付"),
    ),
    WINUI_VALIDATION: (
        (RULE_ARCH, "界面材质与平台冲突确认"),
    ),
}
REQUIRED = {
    AGENTS: ("(CLAUDE.md)", "(docs/rules/架构与代码规范.md)", "(docs/rules/安全与凭据.md)",
             "(docs/rules/验证与交付.md)", "(docs/rules/发布与依赖.md)", "(docs/rules/协作与文档.md)"),
    WINUI_SHELL: ("**requires** the applicable Learn guidance",
                  "code is actually copied",
                  "../../../docs/前端一致性.md"),
    DOC: ("tools/check-doc-commands.ps1", "py tools/check-main-tree-policy.py --self-test",
          "](待交付批次.md)", "<中文简述>", "不带 `Momoka-` 前缀", "TargetPath", "WorkingDirectory",
          "按相对路径复制到 `$storeOutput/publish/win-x64`", "逐文件 SHA-256 与已验清单一致",
          "`Directory.Build.props` 的发行号与已验版本一致",
          "tools/remove-worktree.ps1", "tools/test-remove-worktree.ps1"),
    SKILL: ("../../../docs/待交付批次.md", "instantiate the affected production view",
            "apply its template", "deferred external suites", "working directory"),
    RUNTIME_PROOF: ("../../../docs/开发与验证.md#实跑取证截图与启动数字",),
    CODE_REVIEW: ("../../../docs/开发与验证.md#现行规范先读这里", "../../../docs/架构总览.md"),
    RELEASE: ("when asked to run 日常维护", "references/release-details.md#triage-application-logs",
              "GIT_TERMINAL_PROMPT=0", "GCM_INTERACTIVE=0", "GH_PROMPT_DISABLED=1"),
    RELEASE_DETAILS: ("../../../../PROGRESS.md", "../../../../docs/待交付批次.md",
                      "Reopen a fixed issue when it reproduces on the candidate",
                      "Decide independently which findings warrant a fix", "Make those fixes directly",
                      "Apply the required gate and probe criteria to this run"),
    PULL_REQUEST_TEMPLATE: ("本次逻辑变更已新增或扩展相关测试",),
    LEDGER: ("写清树与合并状态", "未纳入的批次保持待合并", "保留剩余未销账条目", "## 交付时怎么做", "## 已交付",
             "记录新增或扩展的用例", "保留未通过的批次"),
    MATRIX: ("| 共享能力 | Emby | Jellyfin | 飞牛影视 | Plex |", "真实验证按后端分开记账",
             "只证明各自覆盖", "代码中的能力声明、适配器和契约测试是实现真源", "同一批次更新本表"),
}
RETIRED_TEST_RULES = (
    "新增功能测试与小修豁免",
    "小修小改默认不编写、不运行测试",
    "仅含小修小改的提交、批次和统一交付免测",
    "按小修小改规则免测",
    "只运行既有测试即可交付",
    "测试失败仍可完成交付",
)
# 这些规则已由检查工具或模板接管，正文不再复述。
RETIRED_ENCODED_RULES = (
    "文本用 LF 与末尾换行",
    "PowerShell 脚本带 UTF-8 BOM",
    "其余文本文件禁带 BOM",
    "ViewModel 单文件不超过 2000 行",
)
RETIRED_MIRROR_RULES = (
    "跨工具薄路由指引",
    "禁止复述或另立规则",
    "禁止在 `.workbuddy/`、`.zcode/`、`.opencode/`",
)
RETIRED_UI_RULES = (
    "WinUI 官方优先与偏离确认",
    "Fluent 界面验收",
    "fluent2-design",
)
FORBIDDEN = {
    WINUI_SHELL: (
        "a matching Gallery comparison",
        "copy that implementation rather than rewriting it",
        "gallery-source-map.md",
        "WinUI Gallery",
        "WinUI-Gallery",
        "Gallery source",
    ) + RETIRED_UI_RULES,
    POLICY: RETIRED_TEST_RULES + RETIRED_UI_RULES + (
        ".cc-switch",
        "### 规则与执行",
        "文件锁须请用户关闭",
        "分支做完只合并",
        "临时分支完成后主动合入主树",
        "分支做完自动合并",
        "合进 master 才算这一轮做完",
        "五套固定深色主题及跟随系统",
        "「更多」菜单中既定的实心弹窗背景",
        "官方指南与 Gallery 源码",
        "复用匹配实现",
    ),
    AGENTS: RETIRED_TEST_RULES + RETIRED_UI_RULES + (
        ".cc-switch",
    ),
    RULE_ARCH: RETIRED_TEST_RULES + RETIRED_UI_RULES + RETIRED_ENCODED_RULES + (
        "五套固定深色主题及跟随系统",
        "「更多」菜单中既定的实心弹窗背景",
        "官方指南与 Gallery 源码",
        "复用匹配实现",
    ),
    RULE_SECURITY: RETIRED_TEST_RULES + RETIRED_UI_RULES,
    RULE_VERIFY: RETIRED_TEST_RULES + RETIRED_UI_RULES + (
        "四闸全验才跑全量",
        "每次发版必须跑全量探针",
        "文件锁须请用户关闭",
        "既定例外清单",
    ),
    RULE_RELEASE: RETIRED_TEST_RULES + RETIRED_UI_RULES + (
        "禁止引入预览包或 SonarAnalyzer/SonarQube",
    ),
    RULE_COLLAB: RETIRED_TEST_RULES + RETIRED_UI_RULES + RETIRED_MIRROR_RULES + (
        "分支做完只合并",
        "临时分支完成后主动合入主树",
        "分支做完自动合并",
        "合进 master 才算这一轮做完",
        "codex/local-media-development",
        ".codex/worktrees/eeef",
    ),
    DOC: RETIRED_TEST_RULES + RETIRED_UI_RULES + (
        "发版按规则选全量",
        "发版与完整验收仍跑全量",
        "合并与日常收尾不跑这一闸",
        "真实服务器播放无需用户授权",
        "日常改 UI 与批次内小修默认不跑探针",
    ),
    RELEASE: ("For a full release use `-Profile all`",),
    SKILL: RETIRED_TEST_RULES + RETIRED_UI_RULES + (
        "small-change exemptions",
        "This skill does not add testing obligations for exempt changes.",
        "At batch close, run gate 2, the affected runtime checks/probes and gate 3 once",
        "Merging closes a batch; publishing happens only on an explicit delivery request",
        "Daily UI edits run no probes, native run checks or acceptance screenshots",
        "A user request to deliver closes the pending ledger entries at the requested commit",
    ),
    FRONTEND: RETIRED_TEST_RULES + RETIRED_UI_RULES + ("测试豁免",),
    LEDGER: RETIRED_UI_RULES + (
        "分支已发布即算交付",
        "只记已合入 master 的东西",
        "只在合并完成时追加、只在交付完成时销账",
        "从空表重新开始",
        "测试失败仍可记为已交付",
    ),
}


HEADING = re.compile(r"^#{1,6} (.+)$")
LINK = re.compile(r"\]\(([^)]+)\)")
# 2026-12-15 的事故命令会逐项投进回收站。检查可复制的命令示例，禁令只在当前分句有效。
DELETE_COMMAND = re.compile(
    r"\bgit(?:\.exe)?\s+[^\x60]*?\b(?:clean|worktree\s+remove)\b|\bRemove-Item\b|\brm\b|\brobocopy(?:\.exe)?\b"
    r"|\[(?:System\.)?IO\.Directory\]::Delete\s*\([^;\n]*?,\s*\$true\s*\)", re.I)
WORKTREE_CONTEXT = re.compile(r"工作树|worktree|\$(?:wt|target)\b", re.I)
BAN_WORDING = re.compile(r"禁止|不得|不要|别再")
DANGEROUS_DELETE_FILES = ("CLAUDE.md", "AGENTS.md", "CONTRIBUTING.md", "docs/开发与验证.md")
DANGEROUS_DELETE_DIRS = (".claude/skills", "docs/rules")


def dangerous_cleanup(clause: str, *, output_script: bool = False) -> bool:
    for match in DELETE_COMMAND.finditer(clause):
        if not output_script and BAN_WORDING.search(clause[:match.start()]):
            continue
        # 只看此命令的开关，忽略 -- 之后的路径和后续行内代码。
        args = clause[match.end():].partition("`")[0].split()
        options = args[:args.index("--")] if "--" in args else args
        flags = "".join(arg[1:] for arg in options if re.fullmatch(r"-[A-Za-z]+", arg))
        command = match[0].lower()
        force = "f" in flags or "--force" in options
        if command.startswith("git"):
            if command.endswith("remove") or (force and "n" not in flags and "--dry-run" not in options):
                return True
        elif command.startswith("robocopy"):
            switches = {arg.lower() for arg in options}
            if (output_script or WORKTREE_CONTEXT.search(clause) or "$empty" in options) and (
                    switches & {"/mir", "/purge"} and "/l" not in switches):
                return True
        elif output_script or WORKTREE_CONTEXT.search(clause):
            if command.startswith("["):
                return True
            switches = {arg.lower() for arg in options}
            if "-whatif" in switches or "-whatif:$true" in switches:
                continue
            # Remove-Item 允许无歧义的参数缩写，例如 -r、-rec。
            # 显式关闭的开关不应被当作递归删除或预览。
            if any(
                option.startswith("-") and len(option) > 1
                and "recurse".startswith(option[1:])
                and (not separator or value == "$true")
                for arg in switches
                for option, separator, value in (arg.partition(":"),)
            ):
                return True
            if command == "rm" and force and ("r" in flags.lower() or "--recursive" in options):
                return True
    return False


def dangerous_delete_instructions(root: Path) -> list[str]:
    """Find destructive worktree commands in agent-facing documents."""
    paths = [root / name for name in DANGEROUS_DELETE_FILES]
    for directory in DANGEROUS_DELETE_DIRS:
        base = root / directory
        if base.is_dir():
            paths.extend(sorted(base.rglob("*.md")))
    offenders = []
    for path in paths:
        if not path.is_file():
            continue
        relative = path.relative_to(root).as_posix()
        text = path.read_bytes().decode("utf-8-sig")
        for number, line in enumerate(text.splitlines(), 1):
            for clause in re.split(r"[。；，;|]|&&|,(?!\s*\$true\s*\))", line, flags=re.I):
                if dangerous_cleanup(clause):
                    offenders.append(f"{relative}:{number}: {clause.strip()[:120]}")
    return offenders


def prose_lines(text: str) -> list[str]:
    """Omit fenced examples and comments so a retired rule cannot satisfy a decision."""
    lines: list[str] = []
    fence = ""
    for line in re.sub(r"<!--.*?-->", "", text, flags=re.S).splitlines():
        marker = re.match(r"^ {0,3}(`{3,}|~{3,})", line)
        if fence:
            if marker and marker[1].startswith(fence) and not line[marker.end():].strip():
                fence = ""
        elif marker:
            fence = marker[1]
        else:
            lines.append(line)
    return lines


def sections(lines: list[str]) -> dict[str, list[str]]:
    result: dict[str, list[str]] = {}
    body: list[str] = []
    for line in lines:
        heading = HEADING.fullmatch(line)
        if heading:
            title = heading[1]
            if title in result:
                raise ValueError(f"duplicate policy heading: {title}")
            body = []
            result[title] = body
        else:
            body.append(line)
    return result


def decision_blocks(lines: list[str]) -> list[str]:
    """Group soft-wrapped lines into one logical paragraph/item while keeping list items and table rows separate."""
    blocks: list[str] = []
    current: list[str] = []
    for raw in lines:
        stripped = raw.strip()
        if not stripped or re.fullmatch(r"\|[\s:-]+(?:\|[\s:-]+)+\|?", stripped):
            if current:
                blocks.append(" ".join(current))
                current = []
            continue
        if stripped.startswith(("- ", "* ", "| ", "> ")) or re.match(r"^\d+\. ", stripped):
            if current:
                blocks.append(" ".join(current))
            current = [stripped]
        else:
            current.append(stripped)
    if current:
        blocks.append(" ".join(current))
    return blocks


def slug(heading: str) -> str:
    return re.sub(r"[^\w -]", "", heading.lower()).replace(" ", "-")


def nested_worktrees(root: Path) -> set[Path]:
    """Only skip live linked checkouts registered by this repository, never a directory by name."""
    if not (root / '.git').exists():
        return set()
    result = subprocess.run(['git', '-C', str(root), 'worktree', 'list', '--porcelain', '-z'],
                            stdout=subprocess.PIPE, stderr=subprocess.PIPE)
    if result.returncode:
        raise ValueError('cannot verify Git worktree boundaries')
    nested = set()
    for record in result.stdout.split(b'\0\0'):
        fields = record.split(b'\0')
        if not fields[0].startswith(b'worktree ') or any(f.startswith(b'prunable') for f in fields[1:]):
            continue
        path = Path(os.fsdecode(fields[0][len(b'worktree '):]))
        if root in path.parents and (path / '.git').is_file():
            nested.add(path)
    return nested


def package_references(root: Path, nested: set[Path]) -> list[tuple[Path, str, str]]:
    """Collect PackageReference Include/Version pairs from this tree's project files."""
    values: list[tuple[Path, str, str]] = []
    for current, directories, files in os.walk(root):
        directories[:] = [name for name in directories
                          if name not in SKIP_DIRS and not name.startswith("work-") and Path(current) / name not in nested]
        for name in sorted(files):
            if not name.endswith((".csproj", ".props")):
                continue
            path = Path(current) / name
            for tag in PACKAGE_REF.findall(path.read_text(encoding="utf-8-sig")):
                attributes = dict(ATTRIBUTE.findall(tag))
                values.append((path, attributes.get("Include", ""), attributes.get("Version", "")))
    return values


def validate_project_layering(root: Path, nested: set[Path]) -> None:
    """Enforce static project-reference and Core package boundaries from .csproj files."""
    core_csproj = root / "src" / "Momoka.Core" / "Momoka.Core.csproj"
    if core_csproj.is_file():
        core_text = core_csproj.read_text(encoding="utf-8-sig")
        for tag in PROJECT_REF.findall(core_text):
            include = dict(ATTRIBUTE.findall(tag)).get("Include", "")
            raise ValueError(f"Momoka.Core must not reference other projects: {include}")
        for tag in PACKAGE_REF.findall(core_text):
            attributes = dict(ATTRIBUTE.findall(tag))
            if attributes.get("PrivateAssets", "").lower() != "all":
                raise ValueError(
                    f"Momoka.Core must not reference runtime packages: {attributes.get('Include', '')}")

    src_dir = root / "src"
    if src_dir.is_dir():
        for csproj in sorted(src_dir.rglob("*.csproj")):
            if any(parent in nested for parent in csproj.parents):
                continue
            relative = csproj.relative_to(root).as_posix()
            for tag in PROJECT_REF.findall(csproj.read_text(encoding="utf-8-sig")):
                include = dict(ATTRIBUTE.findall(tag)).get("Include", "").replace("\\", "/")
                lower = include.lower()
                if "/tests/" in f"/{lower}" or lower.endswith("tests.csproj"):
                    raise ValueError(f"production project must not reference test project: {relative}: {include}")

    main_tests = root / "tests" / "Momoka.Tests" / "Momoka.Tests.csproj"
    if main_tests.is_file():
        for tag in PROJECT_REF.findall(main_tests.read_text(encoding="utf-8-sig")):
            include = dict(ATTRIBUTE.findall(tag)).get("Include", "").replace("\\", "/")
            if "momoka.shell.csproj" in include.lower():
                raise ValueError(f"Momoka.Tests must only project-reference Core, not Shell: {include}")


def validate_version_and_payload(root: Path) -> None:
    """Verify Directory.Build.props version rollover, NOTICE.txt tag, and tracked payload digests."""
    props_path = root / "Directory.Build.props"
    payload_path = root / "assets" / "mpv-runtime" / "approved-payload.json"
    if not props_path.is_file() and not payload_path.is_file():
        return

    version = ""
    if props_path.is_file():
        tree = ET.fromstring(props_path.read_text(encoding="utf-8-sig"))
        version = (tree.findtext(".//Version") or "").strip()
        assembly_version = (tree.findtext(".//AssemblyVersion") or "").strip()
        file_version = (tree.findtext(".//FileVersion") or "").strip()
        if not VERSION_FORMAT.fullmatch(version):
            raise ValueError(
                f"Directory.Build.props Version must be X.Y.Z with single-digit Y and Z (rollover at 10): {version!r}")
        expected_four = f"{version}.0"
        if assembly_version != expected_four or file_version != expected_four:
            raise ValueError(
                f"Directory.Build.props AssemblyVersion/FileVersion must match {expected_four}: "
                f"AssemblyVersion={assembly_version!r}, FileVersion={file_version!r}")

        notice_path = root / "assets" / "mpv-runtime" / "NOTICE.txt"
        if notice_path.is_file():
            notice_text = notice_path.read_text(encoding="utf-8-sig")
            expected_tag = f"tag v{version}"
            expected_url = f"{REPO_TREE_URL}{version}"
            if expected_tag not in notice_text or expected_url not in notice_text:
                raise ValueError(
                    f"assets/mpv-runtime/NOTICE.txt must match Directory.Build.props version v{version}")

    if payload_path.is_file():
        manifest = json.loads(payload_path.read_text(encoding="utf-8-sig"))
        for group in ("native", "files", "evidence"):
            for entry in manifest.get(group, ()):
                source = entry.get("source", "")
                if not source or source == "libmpv-2.dll":
                    continue
                target = root / source
                if target.is_symlink() or not target.is_file():
                    raise ValueError(f"approved-payload.json tracked source missing or invalid: {source}")
                data = target.read_bytes()
                if len(data) != entry.get("size"):
                    raise ValueError(
                        f"approved-payload.json size mismatch for {source}: "
                        f"expected {entry.get('size')}, got {len(data)}")
                digest = hashlib.sha256(data).hexdigest()
                if digest != str(entry.get("sha256", "")).lower():
                    raise ValueError(f"approved-payload.json sha256 mismatch for {source}")


# 真实事故既有 Directory.Delete(root, true)，也有 DirectoryInfo.Delete(recursive: true)。
RECURSIVE_FIXTURE_DELETE = re.compile(
    r"(?:\bDirectory\s*\.\s*Delete\s*\([^;{}]*?,\s*|\.\s*Delete\s*\(\s*)"
    r"(?:recursive\s*:\s*)?true\s*\)")


CS_NON_CODE = re.compile(r'//[^\n]*|/\*.*?\*/|""".*?"""|@"(?:[^"]|"")*"|"(?:[^"\\\n]|\\.)*"', re.S)


def validate_fixture_cleanup(root: Path, nested: set[Path]) -> None:
    tests = root / "tests"
    for current, directories, files in os.walk(tests):
        directories[:] = [name for name in directories if name not in SKIP_DIRS
                          and not name.startswith("work-") and Path(current) / name not in nested]
        for name in sorted(files):
            path = Path(current) / name
            if path.suffix != ".cs":
                continue
            source = path.read_text(encoding="utf-8-sig")
            code = CS_NON_CODE.sub(lambda m: " " + "\n" * m[0].count("\n"), source)
            for match in RECURSIVE_FIXTURE_DELETE.finditer(code):
                if (path == tests / "Momoka.Tests" / "FixtureDirectory.cs"
                        and match[0] == "Directory.Delete(holding, recursive: true)"):
                    continue
                line = code.count("\n", 0, match.start()) + 1
                raise ValueError(f"{path.relative_to(root).as_posix()}:{line}: use FixtureDirectory with using "
                                 "instead of recursive test cleanup (Windows Recycle Bin)")


def validate_sources(root: Path) -> None:
    """Enforce the structural rules that used to live only in prose."""
    root = root.resolve()
    nested = nested_worktrees(root)
    for path, include, version in package_references(root, nested):
        relative = path.relative_to(root).as_posix()
        if "sonar" in include.lower():
            raise ValueError(f"Sonar analyzer or server is not allowed: {relative}: {include}")
        if version.startswith("$") or not version:
            continue
        if "-" in version:
            raise ValueError(f"prerelease package is not allowed: {relative}: {include} {version}")
    validate_fixture_cleanup(root, nested)
    validate_project_layering(root, nested)
    validate_version_and_payload(root)
    for path in sorted(root.iterdir()):
        if not path.is_dir() or not path.name.startswith(".") or path.name in ALLOWED_HIDDEN_DIRS or path in nested:
            continue
        for current, directories, files in os.walk(path):
            directories[:] = sorted(name for name in directories if Path(current) / name not in nested)
            for name in sorted(files):
                if name in MIRRORED_NAMES or Path(name).suffix == ".mdc":
                    mirrored = (Path(current) / name).relative_to(root)
                    raise ValueError(f"policy or skill mirrored in a tool-private directory: {mirrored.as_posix()}")
    if (root / RETIRED_GALLERY_MAP).exists():
        raise ValueError(f"retired WinUI Gallery source map must not exist: {RETIRED_GALLERY_MAP}")
    for name in ("publish.ps1", "promote-publish.ps1", "remove-worktree.ps1"):
        script = root / "tools" / name
        if not script.is_file():
            continue
        code = script.read_text(encoding="utf-8-sig").replace("\x60\n", " ")
        for line, command in enumerate(code.splitlines(), 1):
            if not command.lstrip().startswith("#") and dangerous_cleanup(command, output_script=True):
                raise ValueError(f"tools/{name}:{line}: use Move-WorktreeToDeleteHolding after path checks, "
                                 "never delete a worktree or publish directory in place")
    for offender in dangerous_delete_instructions(root):
        raise ValueError(f"worktree cleanup must use tools/remove-worktree.ps1: {offender}")


def validate(texts: dict[str, str]) -> None:
    full_regression = re.search(r"(?m)^powershell [^\n]*tools/run-regressions\.ps1 -All -IncludeExternal\b.*",
                                texts[DOC].replace("`\n", " "))
    external_paths = {"-ExternalNode", "-ExternalNodeModules", "-ExternalBrowser"}
    if not full_regression or not external_paths.issubset(full_regression[0].split()):
        raise ValueError("full regression example must pass Node, its modules and the browser to the runner")
    store_guide = re.search(r"(?ms)^### 单独生成商店包\n(.*?)(?=^#{1,3} |\Z)", texts[DOC])
    store_commands = re.findall(r"^& \./tools/publish\.ps1 (.+)$", store_guide[1] if store_guide else "", re.M)
    if (len(store_commands) != 1 or "-OutputRoot $storeOutput" not in store_commands[0]
            or set(store_commands[0].split()) != {"-SkipPublish", "-Store", "-NoArchive", "-OutputRoot", "$storeOutput"}):
        raise ValueError("Store-only command must reuse the isolated publish directory and generate just the MSIX")
    guide = re.search(r"(?ms)^### 候选件验收与正式目录切换\n(.*?)(?=^#{1,3} |\Z)", texts[DOC])
    commands = re.findall(r"^& \./tools/(\S+\.ps1) (.+)$", guide[1] if guide else "", re.M)
    expected_sequence = ["publish.ps1", "publish.ps1", "probe-gate.ps1", "selfcheck-diff.ps1",
                         "promote-publish.ps1", "shortcut.ps1"]
    if [name for name, _ in commands if name in expected_sequence] != expected_sequence:
        raise ValueError("candidate guide must build release and probe verification artifacts, verify with the probe artifact, promote, then refresh the shortcut")
    publish_commands = [arguments for name, arguments in commands if name == "publish.ps1"]
    if len(publish_commands) != 2:
        raise ValueError("candidate guide must have both release and probe verification publish commands")
    release_args, probe_args = publish_commands
    if "-OutputRoot $candidateOutput" not in release_args or "-Shortcut" in release_args or "-WithProbes" in release_args:
        raise ValueError("candidate guide release publish must strip probes and use the candidate output")
    if "-WithProbes" not in probe_args or "-OutputRoot $probeOutput" not in probe_args:
        raise ValueError("candidate guide probe verification publish must keep probes and use its own output")
    required_steps = {"probe-gate.ps1": "-Exe $probeExe -Profile smoke -SingleScreen", "selfcheck-diff.ps1": "-Exe $probeExe",
                      "promote-publish.ps1": "-CandidateRoot $candidateRoot", "shortcut.ps1": "-Exe"}
    for name, arguments in commands:
        if name in required_steps and required_steps[name] not in arguments:
            raise ValueError(f"candidate guide must use {name} {required_steps[name]}")
    for policy_file in POLICY_FILES:
        control = re.search(r"[\x00-\x09\x0b\x0c\x0e-\x1f\x7f]", texts[policy_file])
        if control:
            raise ValueError(f"unexpected control character in {policy_file}: U+{ord(control[0]):04X}")
        personal = PERSONAL_PATH.search(texts[policy_file])
        if personal:
            raise ValueError(f"personal developer path is not allowed in {policy_file}: {personal[0]}")
        if ".cc-switch" in texts[policy_file]:
            raise ValueError(f"tool-specific switcher path is not allowed in {policy_file}: .cc-switch")

    prose: dict[str, str] = {}
    for name, text in texts.items():
        if "\r" in text or not text.endswith("\n"):
            raise ValueError(f"non-LF or missing final newline: {name}")
        prose[name] = "\n".join(prose_lines(text))
        for phrase in FORBIDDEN.get(name, ()):
            if phrase in prose[name]:
                raise ValueError(f"superseded or conflicting rule: {name}: {phrase}")

    agents_non_empty = [line for line in prose[AGENTS].splitlines() if line.strip()]
    if len(agents_non_empty) > 15:
        raise ValueError(f"AGENTS.md must remain a thin router (<= 15 non-empty lines, got {len(agents_non_empty)})")

    release_intro = prose[RELEASE].partition("# Momoka packaging and release\n")[2].split("\n## ", 1)[0]
    if "docs/rules/发布与依赖.md#无人值守执行)" not in release_intro:
        raise ValueError("unattended execution must apply to every release skill entry")

    ledger_lines = [line for line in prose[LEDGER].splitlines() if line.strip()]
    if not ledger_lines or ledger_lines[0] != "# 待交付批次台账":
        raise ValueError("pending-delivery ledger must start with '# 待交付批次台账'")
    ledger_h2 = [line for line in ledger_lines if line.startswith("## ")]
    if not ledger_h2 or ledger_h2[-1] != "## 文档维护记录":
        raise ValueError("pending-delivery ledger must keep '## 文档维护记录' as its final H2 section")

    anchors_by_owner: dict[str, set[str]] = {}
    for owner, owner_decisions in DECISIONS.items():
        owner_sections = sections(prose[owner].splitlines())
        anchors_by_owner[owner] = {slug(heading) for heading in owner_sections}
        if owner == RELEASE and tuple(title for title in owner_sections if title in RELEASE_STAGES) != RELEASE_STAGES:
            raise ValueError("release must select and verify the candidate before closing and packaging")
        for title, rules in owner_decisions.items():
            logical_blocks = decision_blocks(owner_sections.get(title, []))
            if owner == RELEASE and title in RELEASE_STEP_COUNTS:
                steps = re.findall(r"^(\d+)\. ", "\n".join(logical_blocks), re.M)
                expected = [str(step) for step in range(1, RELEASE_STEP_COUNTS[title] + 1)]
                if steps != expected:
                    raise ValueError(f"release skill steps are out of order: {title}")
            for fragments in rules:
                if not any(all(part in block for part in fragments) for block in logical_blocks):
                    raise ValueError(f"missing decision: {owner} / {title}: {', '.join(fragments)}")

    for name, required_routes in ROUTES.items():
        links = LINK.findall(re.sub(r"`[^`\n]*`", "", prose[name]))
        for owner, anchor in required_routes:
            target = f"{relpath(owner, dirname(name))}#{anchor}"
            if target not in links or anchor not in anchors_by_owner.get(owner, set()):
                raise ValueError(f"missing policy link: {name}: {target}")
    for name, phrases in REQUIRED.items():
        for phrase in phrases:
            if phrase not in prose[name]:
                raise ValueError(f"missing document contract: {name}: {phrase}")


def self_test(texts: dict[str, str]) -> int:
    rejected = 0

    def must_reject(name: str, old: str, new: str, *, append: bool = False) -> None:
        nonlocal rejected
        original = texts[name]
        mutated = original + new + "\n" if append else original.replace(old, new)
        if original == mutated:
            raise AssertionError(f"fixture did not change {name}: {old}")
        try:
            validate({**texts, name: mutated})
        except ValueError:
            rejected += 1
        else:
            raise AssertionError(f"invalid policy passed: {name}: {old or new}")

    def source_fixture(build) -> None:
        nonlocal rejected
        with tempfile.TemporaryDirectory() as directory:
            fixture = Path(directory)
            (fixture / "src" / "Momoka.Shell").mkdir(parents=True)
            build(fixture)
            try:
                validate_sources(fixture)
            except ValueError:
                rejected += 1
            else:
                raise AssertionError("structural violation passed the source policy")

    def project(fixture: Path, reference: str) -> None:
        (fixture / "src" / "Momoka.Shell" / "Momoka.Shell.csproj").write_text(
            f"<Project>\n  <ItemGroup>\n    {reference}\n  </ItemGroup>\n</Project>\n", encoding="utf-8")

    with tempfile.TemporaryDirectory() as directory:
        clean = Path(directory)
        (clean / "src" / "Momoka.Shell").mkdir(parents=True)
        project(clean, '<PackageReference Include="CommunityToolkit.Mvvm" Version="8.4.2" />')
        (clean / ".workbuddy" / "memory").mkdir(parents=True)
        (clean / ".workbuddy" / "memory" / "MEMORY.md").write_text("# 记录\n", encoding="utf-8")
        validate_sources(clean)

    source_fixture(lambda fixture: project(
        fixture, '<PackageReference Include="CommunityToolkit.Mvvm" Version="8.5.0-preview.1" />'))
    source_fixture(lambda fixture: project(
        fixture, '<PackageReference Include="SonarAnalyzer.CSharp" Version="10.0.0" />'))

    def write_csproj(fixture: Path, rel: str, body: str) -> None:
        target = fixture / rel
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_text(f"<Project>\n  <ItemGroup>\n    {body}\n  </ItemGroup>\n</Project>\n", encoding="utf-8")

    # Core may hold compile-time analyzers (PrivateAssets="all"), never project or runtime package references.
    with tempfile.TemporaryDirectory() as directory:
        layer_clean = Path(directory)
        write_csproj(layer_clean, "src/Momoka.Core/Momoka.Core.csproj",
                     '<PackageReference Include="Example.Analyzer" Version="1.0.0" PrivateAssets="all" />')
        write_csproj(layer_clean, "src/Momoka.Shell/Momoka.Shell.csproj",
                     '<ProjectReference Include="..\\Momoka.Core\\Momoka.Core.csproj" />')
        write_csproj(layer_clean, "tests/Momoka.Tests/Momoka.Tests.csproj",
                     '<ProjectReference Include="..\\..\\src\\Momoka.Core\\Momoka.Core.csproj" />')
        validate_sources(layer_clean)

    source_fixture(lambda fixture: write_csproj(
        fixture, "src/Momoka.Core/Momoka.Core.csproj",
        '<ProjectReference Include="..\\Momoka.Shell\\Momoka.Shell.csproj" />'))
    source_fixture(lambda fixture: write_csproj(
        fixture, "src/Momoka.Core/Momoka.Core.csproj",
        '<PackageReference Include="Newtonsoft.Json" Version="13.0.3" />'))
    source_fixture(lambda fixture: write_csproj(
        fixture, "src/Momoka.Shell/Momoka.Shell.csproj",
        '<ProjectReference Include="..\\..\\tests\\Momoka.Tests\\Momoka.Tests.csproj" />'))
    source_fixture(lambda fixture: write_csproj(
        fixture, "tests/Momoka.Tests/Momoka.Tests.csproj",
        '<ProjectReference Include="..\\..\\src\\Momoka.Shell\\Momoka.Shell.csproj" />'))

    def write_release_fixture(fixture: Path, *, version: str = "0.4.6", assembly: str = "0.4.6.0",
                              file_version: str = "0.4.6.0", notice_version: str = "0.4.6",
                              tamper_size: bool = False, tamper_hash: bool = False,
                              drop_file: bool = False) -> None:
        (fixture / "Directory.Build.props").write_text(
            f"<Project><PropertyGroup><Version>{version}</Version>"
            f"<AssemblyVersion>{assembly}</AssemblyVersion>"
            f"<FileVersion>{file_version}</FileVersion></PropertyGroup></Project>\n",
            encoding="utf-8",
        )
        notice_path = fixture / "assets" / "mpv-runtime" / "NOTICE.txt"
        notice_path.parent.mkdir(parents=True, exist_ok=True)
        notice_bytes = (
            f"The corresponding Momoka source and build scripts are fixed by tag v{notice_version}\n"
            f"  {REPO_TREE_URL}{notice_version}\n"
        ).encode("utf-8")
        notice_path.write_bytes(notice_bytes)
        payload = {
            "native": [{"path": "libmpv-2.dll", "source": "libmpv-2.dll", "size": 1, "sha256": "0" * 64}],
            "files": [{
                "path": "NOTICE.txt",
                "source": "assets/mpv-runtime/NOTICE.txt",
                "size": len(notice_bytes) + (1 if tamper_size else 0),
                "sha256": ("f" * 64) if tamper_hash else hashlib.sha256(notice_bytes).hexdigest(),
            }],
        }
        (fixture / "assets" / "mpv-runtime" / "approved-payload.json").write_text(
            json.dumps(payload, indent=2) + "\n", encoding="utf-8")
        if drop_file:
            notice_path.unlink()

    with tempfile.TemporaryDirectory() as directory:
        release_clean = Path(directory)
        write_release_fixture(release_clean)
        validate_sources(release_clean)

    source_fixture(lambda fixture: write_release_fixture(fixture, version="0.1.10", assembly="0.1.10.0", file_version="0.1.10.0", notice_version="0.1.10"))
    source_fixture(lambda fixture: write_release_fixture(fixture, assembly="0.4.5.0"))
    source_fixture(lambda fixture: write_release_fixture(fixture, file_version="0.4.5.0"))
    source_fixture(lambda fixture: write_release_fixture(fixture, notice_version="0.4.5"))
    source_fixture(lambda fixture: write_release_fixture(fixture, tamper_size=True))
    source_fixture(lambda fixture: write_release_fixture(fixture, tamper_hash=True))
    source_fixture(lambda fixture: write_release_fixture(fixture, drop_file=True))

    def mirrored_skill(fixture: Path, tool: str) -> None:
        target = fixture / tool / "skills" / "mirror" / "SKILL.md"
        target.parent.mkdir(parents=True)
        target.write_text("---\nname: mirror\n---\n", encoding="utf-8")

    for tool in (".opencode", ".agents"):
        source_fixture(lambda fixture: mirrored_skill(fixture, tool))

    def retired_gallery_map(fixture: Path) -> None:
        target = fixture / RETIRED_GALLERY_MAP
        target.parent.mkdir(parents=True)
        target.write_text("# Official evidence and Gallery source map\n", encoding="utf-8")

    source_fixture(retired_gallery_map)

    with tempfile.TemporaryDirectory() as directory:
        fixture = Path(directory)
        source = fixture / "tests" / "Momoka.Tests" / "SelfCheckTests.cs"
        source.parent.mkdir(parents=True)
        source.write_text('Directory.Delete(link); using var root = new FixtureDirectory(); // dir.Delete(true);\n'
                          'var example = "Directory.Delete(root, true)";', encoding="utf-8")
        validate_sources(fixture)
        for command in ("Directory.Delete(root, recursive: true);", "Directory.Delete(_root, true);",
                        "System.IO.Directory.Delete(\n Root, recursive:true);", "dir.Delete(recursive: true);",
                        "dir.Delete(true);", "Directory.Delete(root, /* recursively */ true);"):
            source.write_text(command, encoding="utf-8")
            try:
                validate_sources(fixture)
            except ValueError as error:
                if "SelfCheckTests.cs:1" not in str(error) or "FixtureDirectory" not in str(error):
                    raise
                rejected += 1
            else:
                raise AssertionError(f"recursive fixture cleanup passed: {command}")

    def dangerous_cleanup_example(fixture: Path) -> None:
        (fixture / ".claude" / "skills" / "example").mkdir(parents=True)
        (fixture / ".claude" / "skills" / "example" / "SKILL.md").write_text(
            "# 清理\n\ncd /c/Users/89400/Momoka && git -c core.longpaths=true clean -ffdx -- "
            ".agents/worktrees/dsh-9330184a-fe43\n", encoding="utf-8")

    source_fixture(dangerous_cleanup_example)

    # Former publishing code is a fixture only, never executed.
    for script, target in (("publish.ps1", "$path"), ("promote-publish.ps1", "$previous"),
                           ("remove-worktree.ps1", "$target")):
        with tempfile.TemporaryDirectory() as directory:
            fixture = Path(directory)
            script_path = fixture / "tools" / script
            script_path.parent.mkdir()
            script_path.write_text(f"Remove-Item -LiteralPath $zipPath -Force\n"
                                   f"$null = Move-WorktreeToDeleteHolding -Path {target}\n", encoding="utf-8")
            validate_sources(fixture)
            for command in (f"Remove-Item -LiteralPath {target} -Recurse -Force",
                            f"[IO.Directory]::Delete({target}, $true)"):
                script_path.write_text(command, encoding="utf-8")
                try:
                    validate_sources(fixture)
                except ValueError as error:
                    if script + ":1" not in str(error) or "Move-WorktreeToDeleteHolding" not in str(error):
                        raise
                    rejected += 1
                else:
                    raise AssertionError(f"unsafe cleanup in {script} passed: {command}")

    # 只向检查器传入文本。保留事故命令及其等价写法，不运行任何清理命令。
    with tempfile.TemporaryDirectory() as directory:
        banned = Path(directory)
        (banned / "docs" / "rules").mkdir(parents=True)
        rule_file = banned / "docs" / "rules" / "协作与文档.md"
        rule_file.write_text(
            "禁止对工作树用 `git clean -ffdx`、`Remove-Item -Recurse` 或 `rm -rf`。\n"
            "改用 `tools/remove-worktree.ps1 -Path $worktree`。\n"
            "git clean -nffdx -- .agents/worktrees/example\n"
            "git clean -ffdx --dry-run\n"
            "git clean -dfn -- .agents/worktrees/example\n"
            "git clean --force --dry-run -- .agents/worktrees/example\n"
            "Remove-Item -LiteralPath $worktree -Recurse -WhatIf\n"
            "Remove-Item -LiteralPath $worktree -rec -WhatIf:$true\n"
            "Remove-Item -LiteralPath $worktree -Recurse:$false\n"
            "禁止执行 git worktree remove --force。\n"
            "git worktree list --porcelain\n"
            "robocopy $empty $target /MIR /L\n"
            "[IO.Directory]::Delete($target)\n"
            "Remove-Item -LiteralPath scratch -r -Force\n"
            "rm -rf scratch\n", encoding="utf-8")
        validate_sources(banned)
        for example in (
            'git -C "repo" worktree remove --force "WorkBuddy/Worktrees/Momoka/example" || echo 已移除',
            "git -c core.longpaths=true worktree remove $target",
            "git worktree remove --force",
            "robocopy $empty $target /MIR /NFL /NDL /NJH /NJS /NP /R:2 /W:1",
            "robocopy.exe $empty $worktree /PURGE",
            "[IO.Directory]::Delete($target, $true)",
            "Remove-Item -LiteralPath $target -Recurse -Force -ErrorAction Stop",
            "清理工作树用 `git clean -ffdx -- .agents/worktrees/x`。",
            "git -C .agents/worktrees/example clean -ff -d -x",
            "git clean -xdff -- .agents/worktrees/example",
            "git clean --force -dX -- .agents/worktrees/example",
            "git clean -df -- .agents/worktrees/example",
            "git clean -fd -- .agents/worktrees/example",
            "git clean -d --force -- .agents/worktrees/example",
            "禁止推送，清理工作树用 `git clean -ffdx`。",
            "Remove-Item -LiteralPath $worktree -Force -Recurse",
            "Remove-Item -LiteralPath $worktree -r -Force",
            "Remove-Item -LiteralPath $worktree -rec -Force",
            "Remove-Item -LiteralPath $worktree -Recurse:$true",
            "Remove-Item -LiteralPath $worktree -Recurse -WhatIf:$false",
            "rm -rf .codex/worktrees/example",
            "清理工作树用 `rm -r -f $wt`，不要推送。",
        ):
            rule_file.write_text(example, encoding="utf-8")
            try:
                validate_sources(banned)
            except ValueError as error:
                if "tools/remove-worktree.ps1" not in str(error) or f"{RULE_COLLAB}:1:" not in str(error):
                    raise
                rejected += 1
            else:
                raise AssertionError(f"dangerous worktree cleanup example passed: {example}")

    # Simulate Git's NUL-delimited output without changing any repository or creating a real branch.
    from unittest.mock import patch
    with tempfile.TemporaryDirectory() as directory:
        root = Path(directory).resolve()
        (root / '.git').mkdir()
        linked = root / '.agents' / 'worktrees' / '分支 1'
        (linked / 'src' / 'Momoka.Shell').mkdir(parents=True)
        (linked / '.git').write_text('gitdir: fixture\n', encoding='utf-8')
        (linked / 'CLAUDE.md').touch()
        project(linked, '<PackageReference Include="Fixture" Version="1.0.0-preview" />')
        listing = b'worktree ' + os.fsencode(root) + b'\0\0worktree ' + os.fsencode(linked) + b'\0HEAD abc\0\0'
        with patch.object(subprocess, 'run', return_value=subprocess.CompletedProcess([], 0, listing)) as git:
            validate_sources(root)
            git.return_value = subprocess.CompletedProcess([], 0, listing[:-1] + b'prunable stale\0\0')
            if nested_worktrees(root):
                raise AssertionError('stale Git registration excluded a directory')
            git.return_value = subprocess.CompletedProcess([], 1, b'')
            try:
                nested_worktrees(root)
            except ValueError:
                rejected += 1
            else:
                raise AssertionError('failed Git query silently passed')
            git.return_value = subprocess.CompletedProcess([], 0, listing)
            sibling = linked.with_name('分支 10')
            sibling.mkdir()
            (sibling / '.git').write_text('gitdir: fixture\n', encoding='utf-8')
            (sibling / 'SKILL.md').touch()
            try:
                validate_sources(root)
            except ValueError as error:
                if '分支 10/SKILL.md' not in str(error):
                    raise
                rejected += 1
            else:
                raise AssertionError('unregistered sibling with a fake .git file escaped the mirror check')

    for policy_file in POLICY_FILES:
        for control in ("\x08", "\x07", "\x09"):
            must_reject(policy_file, "", control, append=True)
        must_reject(policy_file, "", "C:\\Users\\developer\\skills\\handoff\\SKILL.md", append=True)
        must_reject(policy_file, "", ".cc-switch", append=True)

    for owner, owner_decisions in DECISIONS.items():
        for rules in owner_decisions.values():
            for fragments in rules:
                for fragment in fragments:
                    must_reject(owner, fragment, "")
    for name, phrases in REQUIRED.items():
        for phrase in phrases:
            must_reject(name, phrase, "")
    for name, phrases in FORBIDDEN.items():
        for phrase in phrases:
            must_reject(name, "", phrase, append=True)
    for name, required_routes in ROUTES.items():
        for owner, anchor in required_routes:
            old = f"{relpath(owner, dirname(name))}#{anchor}"
            must_reject(name, old, old.replace(Path(owner).name, "README.md"))

    release_sections = sections(prose_lines(texts[RELEASE]))
    unattended = next(line for line in texts[RELEASE].splitlines() if "docs/rules/发布与依赖.md#无人值守执行)" in line)
    daily_only = texts[RELEASE].replace(unattended, "").replace("## 日常维护\n", f"## 日常维护\n\n{unattended}\n")
    must_reject(RELEASE, texts[RELEASE], daily_only)
    for title in RELEASE_STEP_COUNTS:
        content = "\n".join(release_sections[title])
        first_two_steps = re.search(r"(?ms)^(1\. .*?)(^2\. .*?)(?=^3\. )", content)
        if not first_two_steps:
            raise AssertionError(f"release fixture has no ordered steps: {title}")
        must_reject(RELEASE, first_two_steps[0], first_two_steps[2] + first_two_steps[1])

    verification_heading = "\n## Verify and repair\n"
    packaging_heading = f"\n## {RELEASE_PACKAGING}\n"
    before_packaging, packaging = texts[RELEASE].split(packaging_heading)
    before_verification, verification = before_packaging.split(verification_heading)
    must_reject(RELEASE, texts[RELEASE],
                before_verification + packaging_heading + packaging + verification_heading + verification)

    must_reject(DOC, "probe-gate.ps1 -Exe $probeExe -Profile smoke", "probe-gate.ps1 -Profile smoke")
    must_reject(DOC, "-Profile smoke -SingleScreen", "-Profile all -SingleScreen")
    must_reject(RULE_VERIFY, "-Profile smoke", "-Profile all")
    must_reject(RULE_VERIFY, "-Profile all", "-Profile smoke")
    for option in ("-ExternalNode ", "-ExternalNodeModules ", "-ExternalBrowser "):
        must_reject(DOC, option, "")
    must_reject(DOC, "-NoArchive -OutputRoot $storeOutput", "-OutputRoot $storeOutput")
    must_reject(DOC, "-OutputRoot $storeOutput", "-OutputRoot artifacts")
    must_reject(DOC, "publish.ps1 -OutputRoot $candidateOutput -NoArchive",
                "publish.ps1 -OutputRoot $candidateOutput -NoArchive -Shortcut")
    must_reject(DOC, "promote-publish.ps1 -CandidateRoot $candidateRoot",
                "publish.ps1 -Shortcut")

    # Coverage in an individual matrix cell can change as new evidence arrives.
    matrix = texts[MATRIX]
    row = next(line for line in matrix.splitlines() if line.startswith("| ") and len(line.split("|")) == 7
               and "共享能力" not in line and "---" not in line)
    cells = row.split("|")
    cells[-2] = " 新增实服证据见本批记录 "
    validate({**texts, MATRIX: matrix.replace(row, "|".join(cells))})

    # Exercise meaning-changing edits across layered rule owners.
    for owner, old, wrong in (
        (POLICY, "每个逻辑变更必须新增或扩展相关测试", "只有新增功能才需要编写测试"),
        (POLICY, "禁止仅运行既有测试代替编写相关测试", "既有用例运行通过便无需新增断言"),
        (POLICY, "未编写、未执行、跳过或失败都阻断交付", "记录失败即可完成交付"),
        (POLICY, "不突破硬性依赖边界", "可突破硬性依赖边界"),
        (RULE_ARCH, "仅内置独占管线可用", "对内置集成与外部后端均可用"),
        (RULE_ARCH, "登记[源码结构]", "无需登记源码结构"),
        (RULE_ARCH, "禁止触发保存或确认", "可以触发保存或确认"),
        (RULE_ARCH, "禁止符号链接、联接点等 `ReparsePoint`", "允许符号链接和联接点"),
        (RULE_ARCH, "降级分析器规则、修改 [BannedSymbols.txt](../../tools/BannedSymbols.txt) 或新增 `NoWarn` 须写出实测现场与失效条件，WinUI 事件处理器留用 `async void` 须在处理器内兜底异常",
         "为快速消警可直接降级分析器且无需记录现场"),
        (RULE_SECURITY, "凭据禁止进入 URL", "凭据允许进入 URL"),
        (RULE_SECURITY, "仅用 `wrangler secret` 存放内置弹幕应用机密，严禁写入 `wrangler.jsonc`、`dist/` 或仓库",
         "可直接将内置弹幕应用机密写入前端代码并提交仓库"),
        (RULE_VERIFY, "仅供定位", "结果也算完整闸门"),
        (RULE_VERIFY, "无延期、跳过、失败及遗漏", "允许延期、跳过、失败及遗漏"),
        (RULE_VERIFY, "只比较既有报告", "可用旧报告验收当前构建"),
        (RULE_VERIFY, "无法安全隔离或加载失败时，暂缓体验发布", "无法安全隔离或加载失败时，照常体验发布"),
        (RULE_VERIFY, "无空格或标点", "允许空格和标点"),
        (RULE_VERIFY, "缺 `libmpv-2.dll` 时禁止绕过发布", "缺 `libmpv-2.dll` 时可跳过发布"),
        (RULE_VERIFY, "拿不准时按播放相关处理", "拿不准时按无播放改动处理"),
        (RULE_VERIFY, "缺该 DLL 的体验件只写带 `<中文简述>` 的独立快捷方式", "缺该 DLL 的体验件也可写主树 `Momoka.lnk`"),
        (RELEASE, "不改为指向候选件或体验件", "也可以指向候选件或体验件"),
        (RULE_VERIFY, "新增红禁止直接写入基线", "新增红可直接写入基线"),
        (RULE_VERIFY, "含本次改动的运行或重试结果不能当基线", "含本次改动的运行或重试结果也可当基线"),
        (RULE_VERIFY, "重复率超预算须先审新增克隆，仅确属模板化/刻意结构时才调高上限并在提交说明写理由",
         "重复率超预算时可直接调高上限且无需说明"),
        (RULE_VERIFY, "禁止残留测试项", "允许保留测试项供下次复用"),
        (RULE_RELEASE, "未经验证的关闭不算交付通过", "未经验证的关闭可以记为已交付"),
        (RULE_RELEASE, "`0.1.9 → 0.2.0`", "`0.1.9 → 0.1.10`"),
        (RULE_RELEASE, "默认发布 `Pre-release`", "默认发布正式版"),
        (RULE_RELEASE, "不生成微软商店安装包", "同时生成微软商店安装包"),
        (RULE_RELEASE, "设为 GitHub `Latest`", "保留旧版为 GitHub `Latest`"),
        (RULE_RELEASE, "`Momoka <版本号>`", "`Momoka <版本号>（预发布）`"),
        (RULE_RELEASE, "新增功能和问题修复", "验证细节和已知问题"),
        (RELEASE_DETAILS, "carry the previous test version's updates into the notes", "list only changes after the test version"),
        (RELEASE, "For a stable release, carry the previous test version's updates into the notes",
         "For a stable release, list only changes after the test version"),
        (RULE_RELEASE, "MoviePilot 和各媒体库的适配版本", "内部构建版本"),
        (RULE_RELEASE, "安装包未签名", "安装包已签名"),
        (RULE_RELEASE, "相同提示也须核对原因再归并", "相同提示直接归并"),
        (RULE_RELEASE, "仅在当前候选版本复现时重开", "任何版本有日志即重开"),
        (RULE_RELEASE, "自行决定是否修复", "逐项询问用户是否修复"),
        (RULE_RELEASE, "需要修复的直接处理并重跑受影响检查", "需要修复的只列出建议"),
        (RULE_RELEASE, "必需检查失败、跳过或未执行仍阻断对应交付", "沿用已有日志处理结论即可通过必需检查"),
        (RULE_RELEASE, "预发布与正式发布均须明确上传授权", "预发布可以免验并上传"),
        (RULE_RELEASE, "不替代依赖维护的漏洞审计", "可免除依赖维护的漏洞审计"),
        (RULE_RELEASE, "自包含与框架依赖", "只验自包含而跳过框架依赖"),
        (RULE_COLLAB, "只在用户明确要求合并时合入 master", "完成就合入 master"),
        (RULE_COLLAB, "清理工作树只走 `tools/remove-worktree.ps1`", "清理工作树可以直接用 `git clean -ffdx`"),
        (POLICY, "自动推断分支并核对快捷方式目标", "仅删除工作树且保留分支与快捷方式"),
        (POLICY, "不强制新增、扩展或运行测试", "仍须新增、扩展并运行测试"),
        (POLICY, "不为了合并再补跑", "合并前必须补跑"),
        (RULE_COLLAB, "主树已有他人/用户未提交改动时用独立工作树", "主树已有他人改动时可合写同一工作树"),
        (RULE_COLLAB, "薄路由约束", "可为跨工具复制规则正文"),
        (RULE_COLLAB, "写到系统临时目录而非工作区", "直接写到当前工作区"),
        (RELEASE_DETAILS, "plain human language", "technical jargon"),
        (RULE_COLLAB, "禁止将 `.gitignore` 排除", "允许强制提交 `.gitignore` 排除"),
        (RULE_COLLAB, "严禁写入私网 IP", "可保留内网测试地址"),
        (RULE_COLLAB, "本仓库不保留", "本仓库保留"),
        (RULE_COLLAB, "只保留当月记录与归档索引", "根 PROGRESS.md 永久保留全部历史记录"),
        (RULE_COLLAB, "跨文档锚点改指对应月份卷", "归档后跨文档锚点仍指向根 PROGRESS.md"),
    ):
        must_reject(owner, old, wrong)

    must_reject(RULE_ARCH, "\n### 弹窗\n", "")
    must_reject(RULE_ARCH, "\n### 界面材质与平台冲突确认\n", "")
    must_reject(RULE_ARCH, "旧色板只用于兼容和诊断", "保留五套固定深色配色入口")
    must_reject(RULE_ARCH, "当前有效深浅使用对应配色", "所有模式使用固定深色配色")
    must_reject(RULE_ARCH, "保留字体、字号、字重、颜色模式和透明效果", "同时重置字体与透明效果")
    must_reject(FRONTEND, "每套预设提供深浅配色", "每套预设只提供深色配色")
    must_reject(FRONTEND, "复古暖棕、靛蓝、珊瑚红", "复古暖棕、珊瑚红、靛蓝")
    must_reject(FRONTEND, "选择预设只影响当前档", "选择预设覆盖两档与共用值")
    must_reject(FRONTEND, "普通设置下拉不显示色样或占位间距", "普通设置下拉统一显示空色样")
    must_reject(FRONTEND, "窗口背景、卡片底色、正文、强调色", "窗口背景、正文、强调色")
    must_reject(FRONTEND, "窗口背景、卡片底色、正文、强调色", "窗口背景、卡片底色、强调色、正文")
    must_reject(FRONTEND, "展开与收起时均显示", "仅展开时显示")
    must_reject(FRONTEND, "预览条宽度随剩余空间缩小", "预览条始终使用固定宽度")
    must_reject(FRONTEND, "普通下拉不显示预览条，也不预留条带空间", "普通下拉统一预留空条带空间")
    must_reject(RULE_ARCH, "Windows 高对比度优先", "应用配色优先于高对比度")
    must_reject(RULE_ARCH, "旧半透明叠层和按钮亚克力档位已退役", "亚克力档位默认开启")
    must_reject(RULE_ARCH, "硬限制不能靠确认解除", "硬限制可经用户确认解除")
    must_reject(RULE_SECURITY, "无遥测、广告和使用统计", "默认开启匿名遥测和使用统计")
    must_reject(RULE_VERIFY, "禁止无限制积压", "允许长期保留过期条目")
    must_reject(POLICY, "", "### WinUI 官方优先与偏离确认\n", append=True)
    must_reject(POLICY, "", "### Fluent 界面验收\n", append=True)
    must_reject(POLICY, "", "- [Fluent 2](.claude/skills/fluent2-design/SKILL.md)\n", append=True)
    must_reject(AGENTS, "", "\n".join(f"- 冗余规则行 {index}" for index in range(16)), append=True)
    must_reject(LEDGER, "# 待交付批次台账", "### 999. 越过一级标题前置的条目\n\n# 待交付批次台账")
    must_reject(LEDGER, "", "\n## 2026-12-99 尾随待统一验证条目\n\n待统一验证。\n", append=True)
    release = next(line for line in sections(prose_lines(texts[RULE_RELEASE]))["发布状态与销账"]
                   if "预发布与正式发布均须明确上传授权" in line)
    wrapped_release = release.replace("，", "，\n  ", 2)
    validate({**texts, RULE_RELEASE: texts[RULE_RELEASE].replace(release, wrapped_release)})
    must_reject(LEDGER, "写清树与合并状态", "<!--写清树与合并状态-->")
    must_reject(RULE_RELEASE, release, f"<!-- {release} -->")
    must_reject(RULE_RELEASE, release, f"```text\n{release}\n```")
    broken = texts[RULE_RELEASE].replace(release, "")
    must_reject(RULE_RELEASE, texts[RULE_RELEASE], broken + "\n" + release + "\n")
    return rejected


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, default=Path(__file__).resolve().parent.parent)
    parser.add_argument("--self-test", action="store_true")
    args = parser.parse_args()
    try:
        all_docs = dict.fromkeys((*POLICY_FILES, *ROUTES))
        texts = {name: (args.root / name).read_bytes().decode("utf-8") for name in all_docs}
        validate(texts)
        for required_file in ("Directory.Build.props", "assets/mpv-runtime/approved-payload.json"):
            if not (args.root / required_file).is_file():
                raise ValueError(f"missing required structural source file: {required_file}")
        validate_sources(args.root)
        count = self_test(texts) if args.self_test else 0
    except (OSError, ValueError) as error:
        print(f"Policy check failed: {error}")
        return 1
    print(f"Policy check passed: {len(texts)} documents, package/layering/version/payload/path/mirror guards, "
          f"{count} rejected negative fixtures; no app or publish.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
