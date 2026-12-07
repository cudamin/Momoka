"""Offline success/failure cases for the actual ROI capture/tracking helpers."""
import argparse
import importlib.util
import json
from pathlib import Path
import tempfile
import unittest

SPEC = importlib.util.spec_from_file_location('danmaku_screen_capture', Path(__file__).with_name('screen-capture.py'))
CAPTURE = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(CAPTURE)


def samples():
    return [{'last_present_qpc': 1_000_000 + i * 1000, 'at': i / 60,
             'x': 500 - i * 2, 'tracking_valid': True, 'accumulated_frames': 1} for i in range(121)]


def succeeds(value):
    return all(item['passed'] for item in CAPTURE.summarize(value, 60_000)['checks'])


class CaptureTests(unittest.TestCase):
    def test_roi_validates_client_and_single_display(self):
        self.assertEqual((110, 220, 210, 240), CAPTURE.validate_rectangle(
            (10, 20, 100, 20), (640, 360), (100, 200), (0, 0, 1920, 1080)))

    def test_roi_rejects_outside_client_or_display(self):
        for roi, client, origin, desktop in [
            ((-1, 0, 100, 20), (640, 360), (0, 0), (0, 0, 1920, 1080)),
            ((630, 0, 100, 20), (640, 360), (0, 0), (0, 0, 1920, 1080)),
            ((0, 0, 100, 20), (640, 360), (1900, 0), (0, 0, 1920, 1080)),
            ((0, 0, 0, 20), (640, 360), (0, 0), (0, 0, 1920, 1080)),
        ]:
            with self.subTest(roi=roi, origin=origin), self.assertRaises(ValueError):
                CAPTURE.validate_rectangle(roi, client, origin, desktop)

    def test_parse_roi_rejects_full_desktop_and_malformed_sizes(self):
        self.assertEqual((1, 2, 600, 32), CAPTURE.parse_roi('1,2,600,32'))
        for value in ['0,0,2560,1440', '0,0,71,8', '0,0,72,7', '-1,0,100,20', '1,2,3', 'a,0,100,20']:
            with self.subTest(value=value), self.assertRaises(argparse.ArgumentTypeError):
                CAPTURE.parse_roi(value)

    def test_profile_filters_colored_video_and_keeps_white_glyphs(self):
        width, height = 128, 16
        data = bytearray([0, 0, 190, 0] * width * height)
        for y in range(4, 12):
            for x in [30, 31, 35, 36, 44, 50]:
                data[(y * width + x) * 4:(y * width + x + 1) * 4] = bytes([235, 235, 235, 0])
        profile, white = CAPTURE.profile_from_bgra(bytes(data), width, height)
        self.assertEqual(48, white)
        self.assertEqual([30, 31, 35, 36, 44, 50], [i for i, value in enumerate(profile) if value])

    def test_correlates_left_right_and_repeated_positions(self):
        profile = [0] * 256
        for i, value in [(60, 40), (61, 90), (66, 55), (72, 100), (77, 20)]:
            profile[i] = value
        for amount in [-5, -2, 0, 3]:
            shifted = [0] * len(profile)
            for i, value in enumerate(profile):
                if 0 <= i + amount < len(profile):
                    shifted[i + amount] = value
            actual, quality = CAPTURE.match_shift(profile, shifted)
            self.assertAlmostEqual(amount, actual, places=5)
            self.assertGreater(quality, .99)

    def test_real_glyph_raster_tracks_three_pixel_motion(self):
        from PIL import Image, ImageDraw, ImageFont
        # Pillow's built-in font is deterministic and needs no machine font path.
        font = ImageFont.load_default(size=28)
        profiles = []
        for offset in (400, 397):
            image = Image.new('RGB', (1000, 60), (190, 0, 0))
            ImageDraw.Draw(image).text((offset, 4), 'MOMOKA MOTION 0123456789 ABCDEFGHIJKLMNOPQRSTUVWXYZ', font=font, fill='white')
            profile, white = CAPTURE.profile_from_bgra(image.tobytes('raw', 'BGRX'), 1000, 60)
            self.assertGreater(white, 100)
            profiles.append(profile)
        shift, quality = CAPTURE.match_shift(*profiles)
        self.assertAlmostEqual(-3, shift, delta=.05)
        self.assertGreater(quality, .95)

    def test_empty_and_large_or_ambiguous_tracks_fail(self):
        self.assertEqual((None, 0.0), CAPTURE.match_shift([0] * 128, [0] * 128))
        with self.assertRaises(ValueError):
            CAPTURE.match_shift([1] * 20, [1] * 20)
        original, shifted = [0] * 128, [0] * 128
        original[50], shifted[82] = 100, 100
        self.assertIsNone(CAPTURE.match_shift(original, shifted)[0])
        periodic = [100 if i % 4 == 0 else 0 for i in range(256)]
        self.assertIsNone(CAPTURE.match_shift(periodic, periodic)[0])

    def test_uniform_actual_presentations_pass(self):
        value = samples()
        self.assertTrue(succeeds(value))
        result = CAPTURE.summarize(value, 60_000)
        self.assertEqual(60, result['metrics']['moving_hz'])
        self.assertEqual(0, result['metrics']['missed_desktop_frames'])

    def test_uniform_motion_ignores_other_desktop_updates_for_speed(self):
        for desktop_hz, motion_hz in ((120, 60), (170, 85)):
            value = [{'last_present_qpc': 1_000_000 + round(i * 60_000 / desktop_hz),
                      'at': round(i * 60_000 / desktop_hz) / 60_000,
                      'x': 500 - (i * motion_hz // desktop_hz) * 2,
                      'tracking_valid': True, 'accumulated_frames': 1}
                     for i in range(desktop_hz * 2 + 1)]
            with self.subTest(desktop_hz=desktop_hz):
                self.assertTrue(succeeds(value))

    def test_uniform_thirty_hz_motion_still_fails_frequency(self):
        value = [{'last_present_qpc': 1_000_000 + i * 500, 'at': i / 120,
                  'x': 500 - (i // 4) * 4, 'tracking_valid': True, 'accumulated_frames': 1}
                 for i in range(241)]
        result = CAPTURE.summarize(value, 60_000)
        self.assertFalse(all(item['passed'] for item in result['checks']))
        self.assertEqual(30, result['metrics']['moving_hz'])
        self.assertLess(result['metrics']['speed_relative_error_p95'], .01)

    def test_freeze_and_catchup_cannot_pass_average_hz(self):
        value = samples()
        for i in range(40, 53):
            value[i]['x'] = value[39]['x']
        self.assertFalse(succeeds(value))
        self.assertGreater(CAPTURE.summarize(value, 60_000)['metrics']['advance_interval_max_ms'], 200)

    def test_backward_jump_fails(self):
        value = samples()
        value[50]['x'] = value[49]['x'] + 5
        self.assertFalse(succeeds(value))
        self.assertEqual(1, CAPTURE.summarize(value, 60_000)['metrics']['backward_steps'])

    def test_missed_frames_are_retained_and_fail(self):
        value = samples()
        value[30]['accumulated_frames'] = 4
        result = CAPTURE.summarize(value, 60_000)
        self.assertFalse(all(item['passed'] for item in result['checks']))
        self.assertEqual(3, result['metrics']['missed_desktop_frames'])

    def test_tracking_loss_is_not_discarded(self):
        value = samples()
        value[30]['x'], value[30]['tracking_valid'] = None, False
        self.assertFalse(succeeds(value))
        self.assertEqual(121, CAPTURE.summarize(value, 60_000)['metrics']['desktop_updates'])

    def test_no_samples_and_invalid_qpc_fail(self):
        self.assertFalse(succeeds([]))
        value = samples()
        value[20]['last_present_qpc'] = value[19]['last_present_qpc']
        self.assertFalse(succeeds(value))

    def test_capture_time_cannot_replace_presentation_time(self):
        value = samples()
        value[30]['at'] += .01
        self.assertFalse(succeeds(value))

    def test_malformed_frame_fields_fail_without_losing_report(self):
        for key, broken in [('last_present_qpc', None), ('accumulated_frames', 0),
                            ('at', float('nan')), ('x', True)]:
            value = samples()
            value[30][key] = broken
            with self.subTest(key=key):
                self.assertFalse(succeeds(value))

    def test_truncated_interval_fails(self):
        self.assertFalse(succeeds(samples()[:20]))

    def test_speed_alternating_burst_fails(self):
        value = samples()
        position = 500
        for i, sample in enumerate(value):
            sample['x'] = position
            position -= .4 if i % 2 == 0 else 3.6
        self.assertFalse(succeeds(value))
        self.assertGreater(CAPTURE.summarize(value, 60_000)['metrics']['speed_relative_error_p95'], .35)

    def test_receipt_ownership_and_stamps(self):
        value = {'phase': 'ready', 'hwnd': 123, 'pid': 456, 'qpc_frequency': 10_000_000,
                 'capture_rectangle_client': {'x': 2, 'y': 4, 'width': 640, 'height': 40},
                 'prepared': {'utc': 'anonymous', 'qpc': 100}, 'started': None, 'ended': None}
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / 'danmaku-motion-ready.json'
            path.write_text(json.dumps(value), encoding='utf-8')
            self.assertEqual(value, CAPTURE.read_receipt(path, 'ready'))
            for key, broken in [('pid', 0), ('qpc_frequency', 0), ('phase', 'failed')]:
                changed = {**value, key: broken}
                path.write_text(json.dumps(changed), encoding='utf-8')
                with self.subTest(key=key), self.assertRaises(ValueError):
                    CAPTURE.read_receipt(path, 'ready')
        begun = {**value, 'phase': 'measure-start', 'started': {'utc': 'anonymous', 'qpc': 200}}
        self.assertEqual(begun, CAPTURE.receipt_matches(begun, value))
        self.assertEqual(200, CAPTURE.receipt_qpc(begun, 'started'))
        with self.assertRaises(ValueError):
            CAPTURE.receipt_matches({**begun, 'pid': 789}, value)
        with self.assertRaises(ValueError):
            CAPTURE.receipt_qpc(value, 'started')

    def test_receipt_measurement_edges_cannot_be_truncated(self):
        value = samples()
        start, end, frequency = 1_000_000, 1_120_000, 60_000
        self.assertTrue(all(item['passed'] for item in CAPTURE.boundary_checks(value, start, end, frequency)))
        self.assertTrue(all(item['passed'] for item in CAPTURE.boundary_checks(value[1:-1], start, end, frequency)))
        for clipped in (value[3:], value[:-3], value[30:-30], []):
            with self.subTest(count=len(clipped)):
                self.assertFalse(all(item['passed'] for item in CAPTURE.boundary_checks(clipped, start, end, frequency)))


if __name__ == '__main__':
    unittest.main()
