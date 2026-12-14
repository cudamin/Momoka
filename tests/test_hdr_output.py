"""Offline checks for the windowless libmpv HDR evidence tool."""
import ctypes as c
import hashlib
import importlib.util
from pathlib import Path, PureWindowsPath
import tempfile
import unittest
from unittest.mock import Mock, patch


TOOL = Path(__file__).resolve().parents[1] / 'tools/test-hdr-output.py'
spec = importlib.util.spec_from_file_location('hdr_output', TOOL)
probe = importlib.util.module_from_spec(spec)
spec.loader.exec_module(probe)


class HdrOutputTests(unittest.TestCase):
    def test_fixed_anonymous_gradients(self):
        self.assertEqual(set(probe.FIXTURES), {'pq', 'hlg'})
        for transfer, sha in probe.FIXTURES.values():
            data = probe.gradient(transfer)
            self.assertEqual(hashlib.sha256(data).hexdigest(), sha)
            self.assertTrue(data.startswith(bytes.fromhex('1a45dfa3')))

    def test_payload_size_and_content_are_checked(self):
        entry = {'size': TOOL.stat().st_size, 'sha256': hashlib.sha256(TOOL.read_bytes()).hexdigest()}
        probe.verify(TOOL, entry)
        for change in ({'size': 1}, {'sha256': '0' * 64}):
            with self.assertRaises(ValueError):
                probe.verify(TOOL, entry | change)

    def test_separate_dark_window_clip_preserves_existing_files(self):
        with tempfile.TemporaryDirectory() as directory, patch.object(probe, 'OUT', Path(directory)), \
                patch.object(probe, 'local', lambda path: path), patch.object(probe.os, 'name', 'nt'), \
                patch('sys.argv', ['test-hdr-output.py', '--window-fixture']), patch.object(probe, 'load_core') as load:
            self.assertEqual(probe.main(), 0)
            clip = probe.OUT / 'pq-window.mkv'
            self.assertEqual(probe.digest(clip), 'f7df09d2a7cf9d042867f1455eeb13d6edf9fcaef1d7a3069dd9266ebc0f891b')
            clip.write_bytes(b'another file')
            with self.assertRaisesRegex(ValueError, 'window test fixture hash'):
                probe.main()
            self.assertEqual(clip.read_bytes(), b'another file')
            load.assert_not_called()

    def test_unc_and_relative_paths_rejected_before_access(self):
        for name in (r'\\example.invalid\share\input.mkv', 'relative.mkv', 'C:relative.mkv', 'https://example.invalid'):
            with self.assertRaises(ValueError):
                probe.local(PureWindowsPath(name))

    def test_log_only_records_swapchain_enums_from_the_renderer(self):
        state = {'warnings': 0}

        def emit(text, prefix=b'vo/gpu-next/libplacebo', severity=50):
            log = probe.Log(prefix, b'v', text, severity)
            probe.read_event(probe.Event(2, 0, 0, c.addressof(log)), state)

        sdr = b'Initial swap chain configuration: format: R10G10B10A2_UNORM, color space: RGB_FULL_G22_NONE_P709.\n'
        emit(sdr, prefix=b'other')
        emit(b'private path ' + sdr)
        self.assertEqual(state, {'warnings': 0})
        emit(sdr)
        self.assertEqual(state['space'], 'RGB_FULL_G22_NONE_P709')
        emit(b'New swap chain configuration received from hint: format: R10G10B10A2_UNORM, '
             b'color space: RGB_FULL_G2084_NONE_P2020.\n')
        emit(b'private path', severity=20)
        self.assertEqual(state, {'format': 'R10G10B10A2_UNORM', 'space': 'RGB_FULL_G2084_NONE_P2020',
                                 'warnings': 1})
        emit(b"Failed to query swap chain's output information\n", b'vo/gpu-next/d3d11', 20)
        self.assertTrue(state['outputQueryUnavailable'])
        self.assertEqual(state['warnings'], 1)
        emit(b'Failed to apply color space', b'vo/gpu-next/d3d11', 20)
        self.assertEqual(state['warnings'], 2)

    def test_matching_input_target_and_chain_required(self):
        options = {'target-peak': '1000', 'target-colorspace-hint': 'yes'}
        sample = {
            'vo': 'gpu-next', 'composition': 'composition', 'options': options,
            'input': {'gamma': 'pq', 'primaries': 'bt.2020', 'pixelformat': 'yuv420p10',
                      'colormatrix': 'bt.2020-ncl'},
            'target': {'gamma': 'pq', 'primaries': 'bt.2020', 'pixelformat': 'rgb10a2',
                       'max-luma': '1000.000000'},
            'swapchain': {'format': 'R10G10B10A2_UNORM', 'space': 'RGB_FULL_G2084_NONE_P2020', 'warnings': 0},
        }
        self.assertTrue(probe.matches(sample, 'pq', 'pq', options))
        for group, key, value in (
                ('target', 'gamma', 'gamma2.2'), ('target', 'primaries', 'bt.709'), ('target', 'gamma', None),
                ('target', 'max-luma', '203.000000'), ('target', 'pixelformat', 'rgba8'),
                ('swapchain', 'space', None), ('swapchain', 'space', 'RGB_FULL_G22_NONE_P709'),
                ('swapchain', 'warnings', 1), ('input', 'gamma', 'hlg'), ('input', 'pixelformat', 'yuv420p'),
                ('options', 'target-peak', 'auto')):
            with self.subTest(group=group, key=key, value=value):
                changed = sample | {group: sample[group] | {key: value}}
                self.assertFalse(probe.matches(changed, 'pq', 'pq', options))

    def test_rejected_option_stops_before_loading_and_frees_handle(self):
        mpv = Mock()
        mpv.mpv_create.return_value = 1
        mpv.mpv_request_log_messages.return_value = 0
        mpv.mpv_set_option_string.return_value = -5
        with self.assertRaisesRegex(RuntimeError, 'rejected'):
            probe.capture(mpv, 'version', Path('never-opened.mkv'), [('auto', {})])
        mpv.mpv_command.assert_not_called()
        mpv.mpv_terminate_destroy.assert_called_once_with(1)

    def test_end_of_file_and_dropped_events_fail_closed(self):
        for event_id in (1, 7, 24):
            with self.assertRaises(RuntimeError):
                probe.read_event(probe.Event(event_id, 0, 0, None), {})


if __name__ == '__main__':
    unittest.main()
