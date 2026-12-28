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
        {'name': 'measure-start', 'at': 0, 'media_time': 0, 'serial': 1, 'loaded': True,
         'eof': False, 'display_sync': True,
         'passes': {'fresh': [{'desc': 'overlay', 'count': 40}, {'desc': 'upload frame', 'count': 15}]}},
        {'name': 'measure-end', 'at': 2, 'file_elapsed': 2.5, 'media_time': 2, 'serial': 1,
         'loaded': True, 'eof': False, 'display_sync': True,
         'passes': {'fresh': [{'desc': 'overlay', 'count': 160}, {'desc': 'upload frame', 'count': 75}]}},
    ]
    for name in ('clear-settled', 'clear-still-empty'):
        states.append({'name': name, 'video_sync': 'audio', 'inflight': 0, 'busy': False,
                       'pending': False, 'timer': False, 'show': False, 'comments': 0})
    states.append({'name': 'successor-visible', 'serial': 2, 'show': True, 'display_sync': True})
    return {'states': states, 'lua_positions': [{'at': i / 60, 'x': 1000 - i, 'expected_speed': 60,
                                               'media_position': i / 60, 'render_enter': i / 60 - 0.0002,
                                               'render_exit': i / 60 + 0.0002}
                                              for i in range(121)],
            'actual_presentation': {
                'source': 'desktop-duplication', 'window_hwnd': 123, 'process_id': 456,
                'roi': [0, 0, 640, 100], 'qpc_frequency': 60000000,
                'samples': [{'at': i / 60, 'x': 1000 - i, 'last_present_qpc': 60000000 + i * 1000000,
                             'accumulated_frames': 1} for i in range(121)]},
            'native': [{'success': True}], 'max_inflight': 1}


class ReportTests(unittest.TestCase):
    def native_preflight(self, observed_digest, approved_digest):
        native_hash = next(node for node in TREE.body if isinstance(node, ast.Assign)
                           and any(isinstance(target, ast.Name) and target.id == 'NATIVE_HASH'
                                   for target in node.targets))
        first = next(i for i, node in enumerate(TREE.body) if isinstance(node, ast.Assign)
                     and any(isinstance(target, ast.Name) and target.id == 'native'
                             for target in node.targets))
        last = next(i for i, node in enumerate(TREE.body) if isinstance(node, ast.Assign)
                    and any(isinstance(target, ast.Name) and target.id == 'fixtures'
                            for target in node.targets))
        preflight = compile(ast.Module(body=[native_hash, *TREE.body[first:last]], type_ignores=[]),
                            str(SOURCE), 'exec')
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            (root / 'libmpv-2.dll').write_bytes(b'anonymous native boundary')
            manifest = root / 'assets/mpv-runtime/approved-payload.json'
            manifest.parent.mkdir(parents=True)
            manifest.write_text(json.dumps({'native': [
                {'path': 'libmpv-2.dll', 'sha256': approved_digest}]}), encoding='utf-8')
            namespace = {'root': root, 'local_path': lambda path: path, 'json': json,
                         'hashlib': SimpleNamespace(sha256=lambda data: SimpleNamespace(
                             hexdigest=lambda: observed_digest))}
            exec(preflight, namespace)

    def test_presentation_uses_reviewed_december_native_identity(self):
        constant = next(node.value for node in TREE.body if isinstance(node, ast.Assign)
                        and any(isinstance(target, ast.Name) and target.id == 'NATIVE_HASH'
                                for target in node.targets))
        expected = 'e20608e3c00a2d4d6329cff1164864cfccbd21ea482832dbbe7fce9989f046d1'
        self.assertEqual(expected, ast.literal_eval(constant))
        self.native_preflight(expected, expected)

    def test_presentation_rejects_wrong_native_or_approval_digest(self):
        expected = 'e20608e3c00a2d4d6329cff1164864cfccbd21ea482832dbbe7fce9989f046d1'
        for observed, approved, message in [
                ('0' * 64, expected, 'fixed approved digest'),
                (expected, '0' * 64, 'requires explicit review'),
                ('fe583af31036bf3f3adacf6659e1bd448b568091b0334675573a3e303ec89d17',
                 expected, 'fixed approved digest')]:
            with self.subTest(observed=observed, approved=approved):
                with self.assertRaisesRegex(SystemExit, message):
                    self.native_preflight(observed, approved)

    def test_presentation_documents_current_fixed_source_and_digest(self):
        readme = SOURCE.with_name('README.md').read_text(encoding='utf-8')
        self.assertIn('afd386480c27e8556e9fdef503a9ca82ab754d4f', readme)
        self.assertIn('e20608e3c00a2d4d6329cff1164864cfccbd21ea482832dbbe7fce9989f046d1', readme)
        self.assertIn('video/out/gpu_next/video.c::copy_frame_info_to_mp', readme)
        _, report = self.finalize(payload())
        self.assertIn('mpv afd38648 video/out/gpu_next/video.c',
                      report['shader_diagnostics']['source'])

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
        progress_sections = (root / 'PROGRESS.md').read_text(encoding='utf-8').split('\n## ')
        progress = next(section for section in progress_sections
                        if section.startswith('2026-12-07 弹幕仍然顿挫：实际合成节拍与异步绘制'))
        for required in ('按用户令刷新本地体验', 'GPU三红保留',
                         'experience-refresh-20261207/receipt.json'):
            self.assertIn(required, progress)
        ledger_sections = (root / 'docs/待交付批次.md').read_text(encoding='utf-8').split('\n### ')
        ledger = next(section for section in ledger_sections
                      if section.startswith('219. 弹幕平滑移动与速度默认值'))
        for required in ('按用户令刷新本地体验', 'GPU三红保留', '未提交'):
            self.assertIn(required, ledger)

    def test_documented_entry_and_evidence_limits_remain_explicit(self):
        root = SOURCE.parents[2]
        readme = SOURCE.with_name('README.md').read_text(encoding='utf-8')
        for required in ('run-presentation.py --self-test', '50', '不能代替实屏', '退出 1', '缺字段',
                         'vo-passes/count', '不是累计合成帧数', 'media_clock.at', 'shader_diagnostics',
                         'screen-capture.py', 'LastPresentTime', 'AccumulatedFrames', '哔哩哔哩',
                         '--window', '--pid', '--roi', '--minimum-hz', 'tracking_valid=false'):
            self.assertIn(required, readme)
        development = (root / 'docs/开发与验证.md').read_text(encoding='utf-8')
        paragraph = next(line for line in development.splitlines() if line.startswith('弹幕的隔离绘制诊断用'))
        for required in ('--self-test', '未附着', '媒体慢放或快放仍为失败', '不能用 Lua 回调频率替代',
                         'vo-passes/count', '不是累计合成帧数', 'screen-capture.py'):
            self.assertIn(required, paragraph)
        self.assertFalse((root / '.agents/skills').exists())
        skill = (root / '.claude/skills/momoka-danmaku/SKILL.md').read_text(encoding='utf-8')
        self.assertIn('](references/pitfalls.md#七滚动弹幕的时钟与合成节拍)', skill)
        pitfalls = (root / '.claude/skills/momoka-danmaku/references/pitfalls.md').read_text(encoding='utf-8')
        heading = '## 七、滚动弹幕的时钟与合成节拍\n'
        self.assertIn(heading, pitfalls)
        clock_and_cadence = pitfalls.split(heading, 1)[1].split('\n## ', 1)[0]
        for required in ('微小回退', '绝对截止', '480 Hz', '60 Hz', '跳过', 'cadence-pending', 'yes/no',
                         '清除失败只重试一次', '不能替代实屏', 'vo-passes/count', '不是累计合成帧数',
                         'screen-capture.py', 'LastPresentTime', 'AccumulatedFrames'):
            self.assertIn(required, clock_and_cadence)
        guide = (root / 'docs/弹幕与快捷键.md').read_text(encoding='utf-8')
        for required in ('微小回退', '绝对截止', '480 Hz', 'vo-passes/count', '不是累计合成帧数',
                         'screen-capture.py', '哔哩哔哩', '同一显示器'):
            self.assertIn(required, guide)
        for section in (clock_and_cadence, guide):
            for required in ('仍高于视频帧率', '连续稳定 5 秒', '只尝试恢复一次', '持续过载', '估算值', '最多 12 秒',
                             '分频后调高倍速', '连续一秒没有重复帧余量'):
                self.assertIn(required, section)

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
        self.assertEqual(60, report['metrics']['actual_display_position_hz'])
        self.assertEqual(0, report['metrics']['lua_backward_steps'])
        self.assertNotIn('Visible positions', json.dumps(report))

    def test_shader_sample_ring_lengths_are_never_reported_as_frame_rates(self):
        code, report = self.finalize(payload())
        self.assertEqual(0, code)
        for name in ('osd_gpu_composites', 'osd_gpu_hz', 'new_frame_uploads'):
            self.assertNotIn(name, report['metrics'])
        self.assertEqual(payload()['states'][0]['passes'], report['shader_diagnostics']['measure_start'])

    def test_missing_actual_display_samples_cannot_pass(self):
        value = payload()
        del value['actual_presentation']
        code, report = self.finalize(value)
        self.assertEqual(1, code)
        self.assertTrue(any(not item['passed'] and 'Actual display presentation' in item['name']
                            for item in report['checks']))

    def test_render_return_timestamps_are_not_accepted_as_trajectory_time(self):
        value = payload()
        for item in value['lua_positions']:
            item['render_enter'] = item['at'] - 0.002
            item['render_exit'] = item['at'] - 0.001
            item['media_position'] = (1000 - item['x']) / 60
        code, report = self.finalize(value)
        self.assertEqual(1, code)
        self.assertTrue(any(not item['passed'] for item in report['checks']))

    def test_render_work_does_not_change_the_sampled_clock_trajectory(self):
        value = payload()
        for index, item in enumerate(value['lua_positions']):
            item['render_enter'] = item['at'] - 0.0001
            item['render_exit'] = item['at'] + (0.005 if index % 2 else 0.0002)
        code, report = self.finalize(value)
        self.assertEqual(0, code)
        self.assertEqual(0, report['metrics']['lua_speed_relative_error_max'])

    def test_actual_display_regressions_cannot_be_hidden_by_smooth_lua(self):
        for change in ('plateau', 'backward', 'alternating', 'missed_frames', 'invalid_qpc', 'short_capture',
                       'lost_tracking', 'invalid_metadata', 'empty_samples'):
            with self.subTest(change=change):
                value = payload()
                actual = value['actual_presentation']
                samples = actual['samples']
                if change == 'plateau':
                    for index in range(40, 52):
                        samples[index]['x'] = samples[39]['x']
                elif change == 'backward':
                    samples[60]['x'] = samples[59]['x'] + 5
                elif change == 'alternating':
                    for index in range(1, len(samples)):
                        samples[index]['x'] = samples[index - 1]['x'] - (0.2 if index % 2 else 1.8)
                elif change == 'missed_frames':
                    samples[60]['accumulated_frames'] = 2
                elif change == 'invalid_qpc':
                    samples[60]['last_present_qpc'] = samples[59]['last_present_qpc']
                elif change == 'short_capture':
                    actual['samples'] = samples[:61]
                elif change == 'lost_tracking':
                    samples[60]['x'] = None
                elif change == 'invalid_metadata':
                    actual['window_hwnd'] = 0
                else:
                    actual['samples'] = []
                code, report = self.finalize(value)
                self.assertEqual(1, code)
                self.assertEqual(value, report['raw'])

    def test_two_hundred_ms_plateau_cannot_pass_with_average_above_fifty_hz(self):
        value = payload()
        for index in range(40, 52):
            value['lua_positions'][index]['x'] = value['lua_positions'][39]['x']
        code, report = self.finalize(value)
        self.assertEqual(1, code)
        self.assertTrue(any(not item['passed'] for item in report['checks']))
        self.assertGreaterEqual(report['metrics']['lua_advance_interval_max_ms'], 200)

    def test_rightward_jump_cannot_pass_with_high_average_frequency(self):
        value = payload()
        value['lua_positions'][60]['x'] = value['lua_positions'][59]['x'] + 5
        code, report = self.finalize(value)
        self.assertEqual(1, code)
        self.assertTrue(any(not item['passed'] for item in report['checks']))
        self.assertEqual(1, report['metrics']['lua_backward_steps'])

    def test_alternating_speed_cannot_pass_with_constant_average_speed(self):
        value = payload()
        for index in range(1, len(value['lua_positions'])):
            value['lua_positions'][index]['x'] = value['lua_positions'][index - 1]['x'] - (0.2 if index % 2 else 1.8)
        code, report = self.finalize(value)
        self.assertEqual(1, code)
        self.assertTrue(any(not item['passed'] for item in report['checks']))
        self.assertGreater(report['metrics']['lua_speed_relative_error_p95'], 0.75)

    def test_shader_sample_ring_lengths_do_not_change_display_acceptance(self):
        value = payload()
        value['states'][0]['passes']['fresh'][0]['count'] = 150
        code, report = self.finalize(value)
        self.assertEqual(0, code)
        self.assertFalse(report['shader_diagnostics']['reliable_as_frame_counter'])
        self.assertEqual(150, report['shader_diagnostics']['measure_start']['fresh'][0]['count'])

    def test_shader_sample_ring_reset_does_not_invent_a_frame_counter_reset(self):
        value = payload()
        value['states'][0]['passes']['fresh'][0]['count'] = 200
        code, report = self.finalize(value)
        self.assertEqual(0, code)
        self.assertEqual(value, report['raw'])

    def test_eof_at_measurement_end_cannot_pass(self):
        value = payload()
        value['states'][1]['eof'] = True
        value['states'][1]['loaded'] = False
        code, report = self.finalize(value)
        self.assertEqual(1, code)
        self.assertTrue(any(not item['passed'] for item in report['checks']))

    def test_file_boundary_during_measurement_cannot_pass(self):
        value = payload()
        value['states'][1]['serial'] = 2
        value['states'][-1]['serial'] = 3
        code, report = self.finalize(value)
        self.assertEqual(1, code)
        self.assertTrue(any(not item['passed'] for item in report['checks']))

    def test_trailing_stall_is_not_dropped_from_intervals(self):
        value = payload()
        for index in range(109, 121):
            value['lua_positions'][index]['x'] = value['lua_positions'][108]['x']
        code, report = self.finalize(value)
        self.assertEqual(1, code)
        self.assertGreaterEqual(report['metrics']['lua_advance_interval_max_ms'], 199.9)

    def test_missing_expected_speed_fails_with_original_observations(self):
        value = payload()
        del value['lua_positions'][60]['expected_speed']
        code, report = self.finalize(value)
        self.assertEqual(1, code)
        self.assertEqual(value, report['raw'])

    def test_display_sync_missing_at_start_cannot_pass(self):
        value = payload()
        value['states'][0]['display_sync'] = False
        code, report = self.finalize(value)
        self.assertEqual(1, code)
        self.assertTrue(any(not item['passed'] for item in report['checks']))

    def test_rounded_near_simultaneous_samples_do_not_invent_speed_bursts(self):
        value = payload()
        value['lua_positions'] = []
        for index in range(121):
            at = index / 60
            value['lua_positions'].append({'at': at, 'x': round(1000 - at * 60, 2), 'expected_speed': 60,
                                           'media_position': at, 'render_enter': at, 'render_exit': at + 0.0001})
            if index < 120:
                at += 0.0001
                value['lua_positions'].append({'at': at, 'x': round(1000 - at * 60, 2), 'expected_speed': 60,
                                               'media_position': at, 'render_enter': at, 'render_exit': at + 0.0001})
        code, report = self.finalize(value)
        self.assertEqual(0, code)
        self.assertTrue(all(item['passed'] for item in report['checks']))

    def test_malformed_or_nonfinite_observations_keep_failed_reports(self):
        for change in ('null_position', 'nonfinite_position', 'null_state',
                       'missing_eof', 'missing_start_media', 'invalid_timestamp'):
            with self.subTest(change=change):
                value = payload()
                if change == 'null_position':
                    value['lua_positions'][60] = None
                elif change == 'nonfinite_position':
                    value['lua_positions'][60]['x'] = float('inf')
                elif change == 'null_state':
                    value['states'][0] = None
                elif change == 'missing_eof':
                    del value['states'][1]['eof']
                elif change == 'missing_start_media':
                    del value['states'][0]['media_time']
                else:
                    value['lua_positions'][60]['at'] = value['lua_positions'][59]['at'] - 0.01
                code, report = self.finalize(value)
                self.assertEqual(1, code)
                self.assertEqual(value, report['raw'])

    def test_missing_media_time_preserves_failed_report(self):
        value = payload()
        del value['states'][1]['media_time']
        code, report = self.finalize(value)
        self.assertEqual(1, code)
        self.assertTrue(any(not item['passed'] for item in report['checks']))
        self.assertEqual(value, report['raw'])
        self.assertIn('lua_position_hz', report['metrics'])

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
