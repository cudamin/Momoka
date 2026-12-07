"""Exercise the actual GPU report finalizer without a display or native DLL."""
import ast
import contextlib
import hashlib
import io
import json
import math
from pathlib import Path
from types import SimpleNamespace
import tempfile
import unittest
import sys


SOURCE = Path(__file__).with_name('run-presentation.py')
TREE = ast.parse(SOURCE.read_text(encoding='utf-8'))
START = next(i for i, node in enumerate(TREE.body)
             if isinstance(node, ast.Assign)
             and any(isinstance(target, ast.Name) and target.id == 'checks' for target in node.targets))
FINALIZER = compile(ast.Module(body=TREE.body[START:], type_ignores=[]), str(SOURCE), 'exec')


def payload():
    states = [
        {'name': 'measure-start', 'at': 0, 'media_time': 0},
        {'name': 'measure-end', 'at': 2, 'file_elapsed': 2.5, 'media_time': 2, 'serial': 1,
         'display_sync': True, 'passes': {'fresh': [{'desc': 'overlay', 'count': 160}]}},
    ]
    for name in ('clear-settled', 'clear-still-empty'):
        states.append({'name': name, 'video_sync': 'audio', 'inflight': 0, 'busy': False,
                       'pending': False, 'timer': False, 'show': False, 'comments': 0})
    states.append({'name': 'successor-visible', 'serial': 2, 'show': True, 'display_sync': True})
    return {'states': states, 'frames': [{'at': i / 60, 'x': 1000 - i} for i in range(121)],
            'native': [{'success': True}], 'max_inflight': 1}


class ReportTests(unittest.TestCase):
    def test_approved_lua_matches_source(self):
        root = SOURCE.parents[2]
        manifest = json.loads((root / 'assets/mpv-runtime/approved-payload.json').read_text(encoding='utf-8'))
        entry = next(item for item in manifest['files']
                     if item['path'] == 'mpv-ui/scripts/momoka_danmaku.lua')
        source = (root / entry['source']).read_bytes()
        self.assertEqual(len(source), entry['size'])
        self.assertEqual(hashlib.sha256(source).hexdigest(), entry['sha256'])

    def test_experience_refresh_keeps_gpu_failure_open(self):
        root = SOURCE.parents[2]
        progress = (root / 'PROGRESS.md').read_text(encoding='utf-8').split('\n## ', 1)[0]
        for required in ('按用户令刷新本地体验', 'GPU三红保留',
                         'experience-refresh-20261207/receipt.json'):
            self.assertIn(required, progress)
        ledger = (root / 'docs/待交付批次.md').read_text(encoding='utf-8').split('\n### ', 1)[0]
        for required in ('按用户令刷新本地体验', 'GPU三红保留', '未提交'):
            self.assertIn(required, ledger)

    def test_documented_entry_and_evidence_limits_remain_explicit(self):
        root = SOURCE.parents[2]
        readme = SOURCE.with_name('README.md').read_text(encoding='utf-8')
        for required in ('run-presentation.py --self-test', '50', '不能代替实屏', '退出 1', '缺字段'):
            self.assertIn(required, readme)
        development = (root / 'docs/开发与验证.md').read_text(encoding='utf-8')
        paragraph = next(line for line in development.splitlines() if line.startswith('弹幕的真实 GPU 合成节拍用'))
        for required in ('--self-test', '未附着', '媒体慢放仍为失败', '不能用 Lua 回调频率替代'):
            self.assertIn(required, paragraph)
        for folder in ('.agents', '.claude'):
            skill = (root / folder / 'skills/momoka-danmaku/SKILL.md').read_text(encoding='utf-8')
            paragraph = next(line for line in skill.splitlines() if line.startswith('- 实际平滑度必须覆盖 OSD 合成：'))
            for required in ('cadence-pending', 'yes/no', '清除失败仅重试一次', '不能替代实屏观感'):
                self.assertIn(required, paragraph)

    def finalize(self, value, inject=False):
        pictures = {name: {'captured': True, 'white_pixels_top_half': white}
                    for name, white in [('measure-end', 50), ('successor-visible', 50),
                                        ('clear-settled', 0), ('clear-still-empty', 0)]}
        with tempfile.TemporaryDirectory() as directory:
            namespace = {'payload': value, 'pictures': pictures, 'logs': [], 'cpu_seconds': 0.1,
                         'wall_seconds': 3, 'ALLOWED_ERROR': ('allowed', 'error'),
                         'args': SimpleNamespace(inject_failure=inject, baseline_source=None),
                         'snapshot_bytes': b'anonymous Lua', 'native_hash': 'anonymous-digest',
                         'FIXTURES': {}, 'entry': {'version': 'fixture'}, 'options': {},
                         'output': Path(directory), 'json': json, 'math': math, 'sys': sys}
            import hashlib
            namespace['hashlib'] = hashlib
            with contextlib.redirect_stdout(io.StringIO()), self.assertRaises(SystemExit) as stopped:
                exec(FINALIZER, namespace)
            report = json.loads((Path(directory) / 'results.json').read_text(encoding='utf-8'))
            return stopped.exception.code, report

    def test_complete_observation_succeeds(self):
        code, report = self.finalize(payload())
        self.assertEqual(0, code)
        self.assertTrue(all(item['passed'] for item in report['checks']))

    def test_missing_media_time_preserves_failed_report(self):
        value = payload()
        del value['states'][1]['media_time']
        code, report = self.finalize(value)
        self.assertEqual(1, code)
        self.assertTrue(any(not item['passed'] for item in report['checks']))
        self.assertEqual(value, report['raw'])
        self.assertIn('osd_gpu_hz', report['metrics'])

    def test_missing_stage_preserves_raw_observations(self):
        value = payload()
        value['states'] = value['states'][:1]
        code, report = self.finalize(value)
        self.assertEqual(1, code)
        self.assertEqual(value, report['raw'])

    def test_zero_elapsed_fails_with_report(self):
        value = payload()
        value['states'][1]['at'] = 0
        code, report = self.finalize(value)
        self.assertEqual(1, code)
        self.assertTrue(any(not item['passed'] for item in report['checks']))

    def test_no_result_fails_with_report(self):
        code, report = self.finalize(None)
        self.assertEqual(1, code)
        self.assertFalse(report['completed'])

    def test_slow_media_cannot_pass_with_fast_overlay_counters(self):
        value = payload()
        value['states'][1]['media_time'] = 0.2
        code, report = self.finalize(value)
        self.assertEqual(1, code)
        check = next(item for item in report['checks'] if item['name'] == 'Media advances at real time')
        self.assertFalse(check['passed'])

    def test_injected_failure_cannot_pass(self):
        code, report = self.finalize(payload(), inject=True)
        self.assertEqual(1, code)
        self.assertFalse(report['checks'][-1]['passed'])


if __name__ == '__main__':
    unittest.main()
