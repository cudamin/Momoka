"""Exercise the project hook over stdin, including calls from a subdirectory."""
import json
import subprocess
import sys
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
SCRIPT = "tools/winui_prompt.py"
EVENT = "UserPromptSubmit"


class WinuiPromptTests(unittest.TestCase):
    def run_hook(self, data):
        result = subprocess.run([sys.executable, "-I", ROOT / SCRIPT], cwd=ROOT / "docs",
                                input=data, capture_output=True, timeout=5, check=True)
        self.assertEqual(b"", result.stderr)
        return result.stdout

    def test_clients_use_the_same_project_hook(self):
        for path in (".codex/hooks.json", ".claude/settings.json"):
            handlers = json.loads((ROOT / path).read_text(encoding="utf-8"))["hooks"][EVENT]
            hook, = [h for group in handlers for h in group["hooks"] if SCRIPT in str(h)]
            self.assertEqual("command", hook["type"])
            if path == ".codex/hooks.json":
                self.assertIn(SCRIPT, hook["commandWindows"])
                self.assertIn(SCRIPT, hook["command"])
            else:
                self.assertIn("${CLAUDE_PROJECT_DIR}/" + SCRIPT, hook["args"])

    def test_only_a_fixed_skill_hint_is_returned(self):
        for prompt in ("检查WinUI 3环境", "调整 SettingsPage.xaml", "WindowsAppSDK 部署",
                       "修改播放页的按钮", "改页面的深色主题", "优化列表滚动性能", "修复无障碍朗读"):
            with self.subTest(prompt=prompt):
                data = {"hook_event_name": EVENT, "prompt": prompt + " PRIVATE_SAMPLE"}
                output = json.loads(self.run_hook(json.dumps(data, ensure_ascii=False).encode()))
                self.assertEqual({"hookSpecificOutput"}, output.keys())
                hint = output["hookSpecificOutput"]
                self.assertEqual(EVENT, hint["hookEventName"])
                self.assertIn("winui-app", hint["additionalContext"])
                self.assertNotIn("PRIVATE_SAMPLE", hint["additionalContext"])

    def test_silent_for_unrelated_or_invalid_input(self):
        for prompt in ("跑日常维护", "更新 README", "优化服务端性能", "调整重试时间窗口", "winui-app 技能改成钩子", None):
            with self.subTest(prompt=prompt):
                self.assertEqual(b"", self.run_hook(json.dumps({"hook_event_name": EVENT, "prompt": prompt}).encode()))
        for data in (b"not JSON", b"[]", b'{"hook_event_name":"SessionStart","prompt":"XAML"}'):
            self.assertEqual(b"", self.run_hook(data))


if __name__ == "__main__":
    unittest.main()
