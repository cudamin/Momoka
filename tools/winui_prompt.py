"""Project UserPromptSubmit hook shared by Codex and Claude Code."""
import json
import re
import sys


WINUI = re.compile(
    r"\b(?:winui(?:\s*3)?(?!-app)|windows[ -]*app[ -]*sdk|xaml(?:compiler)?|"
    r"microsoft\.ui|momoka\.shell|appwindow|navigationview|contentdialog|ui|mica)\b"
    r"|界面|控件|弹窗|对话框|标题栏|导航栏|菜单|按钮|布局|无障碍|读屏|主题色|[深浅]色(?:主题|模式)"
    r"|(?<!时间)窗口|(?:设置|详情|播放|搜索|首|主)页|页面|列表滚动|滚动(?:性能|卡顿)",
    re.I | re.ASCII,
)


def context(event):
    if not isinstance(event, dict) or event.get("hook_event_name") != "UserPromptSubmit":
        return None
    prompt = event.get("prompt")
    if isinstance(prompt, str) and WINUI.search(prompt):
        return {"hookSpecificOutput": {
            "hookEventName": "UserPromptSubmit",
            "additionalContext": "涉及 Momoka 的 WinUI 3 或 Windows App SDK 开发时，按项目规则查阅当前客户端用户级技能 winui-app。",
        }}


if __name__ == "__main__":
    try:
        result = context(json.load(sys.stdin.buffer))
    except (ValueError, RecursionError):
        result = None
    if result:
        print(json.dumps(result))
