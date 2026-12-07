"""Measure an explicit window ROI using DXGI Desktop Duplication.

LastPresentTime supplies timestamps. The acquired desktop remains a GPU texture;
only a validated client ROI is copied to CPU memory and saved. Tracking requires
a narrow single line of white comments on a contrasting background. No UI input.
COM declarations checked against Microsoft WinSDK dxgi1_2.h and d3d11.h in
microsoft/win32metadata, generation/WinSDK/RecompiledIdlHeaders (2026-12-08).
"""
import argparse
import ctypes as C
import hashlib
import json
import math
import os
from pathlib import Path
import subprocess
import sys
import time
import uuid

UINT, INT, HRESULT, PTR = C.c_uint32, C.c_int32, C.c_int32, C.c_void_p
CALL = getattr(C, 'WINFUNCTYPE', C.CFUNCTYPE)
NOT_FOUND, WAIT_TIMEOUT = 0x887A0002, 0x887A0027
MAX_CPU_BYTES = 128 * 1024 * 1024


class GUID(C.Structure):
    _fields_ = [('data', C.c_ubyte * 16)]

    def __init__(self, value):
        super().__init__((C.c_ubyte * 16).from_buffer_copy(uuid.UUID(value).bytes_le))


class Point(C.Structure):
    _fields_ = [('x', INT), ('y', INT)]


class Rect(C.Structure):
    _fields_ = [('left', INT), ('top', INT), ('right', INT), ('bottom', INT)]


class OutputDesc(C.Structure):
    _fields_ = [('device_name', C.c_wchar * 32), ('desktop', Rect),
                ('attached', INT), ('rotation', UINT), ('monitor', PTR)]


class PointerPosition(C.Structure):
    _fields_ = [('position', Point), ('visible', INT)]


class FrameInfo(C.Structure):
    _fields_ = [('last_present', C.c_int64), ('last_mouse', C.c_int64),
                ('accumulated', UINT), ('coalesced', INT), ('protected', INT),
                ('pointer', PointerPosition), ('metadata_size', UINT), ('pointer_shape_size', UINT)]


class SampleDesc(C.Structure):
    _fields_ = [('count', UINT), ('quality', UINT)]


class TextureDesc(C.Structure):
    _fields_ = [('width', UINT), ('height', UINT), ('mips', UINT), ('array_size', UINT),
                ('format', UINT), ('sample', SampleDesc), ('usage', UINT),
                ('bind', UINT), ('cpu_access', UINT), ('misc', UINT)]


class Box(C.Structure):
    _fields_ = [('left', UINT), ('top', UINT), ('front', UINT),
                ('right', UINT), ('bottom', UINT), ('back', UINT)]


class Mapped(C.Structure):
    _fields_ = [('data', PTR), ('row_pitch', UINT), ('depth_pitch', UINT)]


def com(pointer, slot, result, *arguments):
    if not pointer:
        raise ValueError('COM operation requires a live interface.')
    table = C.cast(pointer, C.POINTER(C.POINTER(PTR))).contents
    return CALL(result, PTR, *arguments)(table[slot])


def checked(value, operation):
    if value < 0:
        raise OSError(operation + ' failed with HRESULT 0x%08X' % (value & 0xffffffff))


def release(pointer):
    if pointer:
        com(pointer, 2, UINT)(pointer)


def query(pointer, identifier):
    result = PTR()
    checked(com(pointer, 0, HRESULT, C.POINTER(GUID), C.POINTER(PTR))(
        pointer, C.byref(GUID(identifier)), C.byref(result)), 'QueryInterface')
    return result


def parse_roi(value):
    try:
        values = tuple(int(part) for part in value.split(','))
    except ValueError as error:
        raise argparse.ArgumentTypeError('ROI must be x,y,width,height integers.') from error
    if len(values) != 4:
        raise argparse.ArgumentTypeError('ROI must contain four integers.')
    x, y, width, height = values
    if x < 0 or y < 0 or not 72 <= width <= 2048 or not 8 <= height <= 256:
        raise argparse.ArgumentTypeError('ROI must be nonnegative, 72..2048 px wide and 8..256 px high.')
    return values


def validate_rectangle(roi, client_size, origin, desktop):
    x, y, width, height = roi
    if x < 0 or y < 0 or width <= 0 or height <= 0:
        raise ValueError('ROI must have positive size and nonnegative client coordinates.')
    if x + width > client_size[0] or y + height > client_size[1]:
        raise ValueError('ROI extends beyond the selected window client area.')
    left, top = origin[0] + x, origin[1] + y
    right, bottom = left + width, top + height
    if left < desktop[0] or top < desktop[1] or right > desktop[2] or bottom > desktop[3]:
        raise ValueError('ROI must remain entirely within one attached display.')
    return left, top, right, bottom


def profile_from_bgra(data, width, height):
    from PIL import Image, ImageChops
    image = Image.frombytes('RGB', (width, height), data, 'raw', 'BGRX')
    red, green, blue = image.split()
    darkest = ImageChops.darker(ImageChops.darker(red, green), blue)
    brightest = ImageChops.lighter(ImageChops.lighter(red, green), blue)
    light = darkest.point(lambda value: 255 if value >= 140 else 0)
    neutral = ImageChops.subtract(brightest, darkest).point(lambda value: 255 if value <= 105 else 0)
    mask = ImageChops.multiply(light, neutral)
    white = mask.histogram()[255]
    columns = list(mask.resize((width, 1), Image.Resampling.BOX).getdata())
    return columns, white


def match_shift(previous, current, maximum=32):
    if len(previous) != len(current) or len(previous) < maximum * 2 + 8:
        raise ValueError('Tracking profiles must have the same sufficient width.')
    norm = math.sqrt(sum(value * value for value in previous) * sum(value * value for value in current))
    if norm <= 0:
        return None, 0.0
    scores = {}
    nonzero = [(index, value) for index, value in enumerate(previous) if value]
    for shift in range(-maximum, maximum + 1):
        scores[shift] = sum(value * current[index + shift] for index, value in nonzero
                            if 0 <= index + shift < len(current)) / norm
    best = max(scores, key=lambda shift: (scores[shift], -abs(shift)))
    quality = scores[best]
    if abs(best) == maximum:
        return None, quality
    alternatives = [score for shift, score in scores.items() if abs(shift - best) >= 3]
    if alternatives and max(alternatives) >= quality - 0.025:
        return None, quality
    left, center, right = scores[best - 1], scores[best], scores[best + 1]
    denominator = left - 2 * center + right
    subpixel = 0.5 * (left - right) / denominator if denominator < -1e-9 else 0
    return best + max(-0.5, min(0.5, subpixel)), quality


def percentile(values, fraction):
    return sorted(values)[max(0, math.ceil(len(values) * fraction) - 1)] if values else None


def summarize(samples, frequency, minimum_hz=50):
    checks = []

    def check(name, success, detail=None):
        checks.append({'name': name, 'passed': bool(success), 'detail': detail})

    if type(frequency) is not int or frequency <= 0 or not isinstance(samples, list) or len(samples) < 2:
        check('At least two real presentation samples exist', False)
        return {'checks': checks, 'metrics': {}}
    required = all(isinstance(sample, dict) and type(sample.get('last_present_qpc')) is int
                   and sample['last_present_qpc'] > 0 and type(sample.get('accumulated_frames')) is int
                   and sample['accumulated_frames'] >= 1 and type(sample.get('at')) in (int, float)
                   and math.isfinite(sample['at']) for sample in samples)
    if not required:
        check('Presentation frame fields are complete and finite', False)
        return {'checks': checks, 'metrics': {}}
    times = [sample['last_present_qpc'] for sample in samples]
    valid_times = all(b > a for a, b in zip(times, times[1:]))
    check('Presentation QPC timestamps strictly advance', valid_times)
    timing_matches = all(abs(sample['at'] - (sample['last_present_qpc'] - times[0]) / frequency) <= 0.000001
                         for sample in samples)
    check('Sample times are derived from presentation QPC values', timing_matches)
    elapsed = (times[-1] - times[0]) / frequency
    valid_tracks = all(type(sample.get('x')) in (int, float) and math.isfinite(sample['x'])
                       and sample.get('tracking_valid') is True for sample in samples)
    check('Every frame retains an unambiguous white-text track', valid_tracks)
    missed = sum(max(0, sample['accumulated_frames'] - 1) for sample in samples[1:])
    check('Capture did not miss desktop presentation updates', missed == 0, missed)
    check('Recorded interval is at least one second', elapsed >= 1, elapsed)
    metrics = {'elapsed_seconds': elapsed, 'desktop_updates': len(samples),
               'desktop_update_hz': (len(samples) - 1) / elapsed if elapsed > 0 else None,
               'missed_desktop_frames': missed, 'tracking_failures': sum(not x.get('tracking_valid') for x in samples)}
    if valid_times and valid_tracks and elapsed > 0:
        advances, backwards, intervals, speeds = 0, 0, [], []
        last_move = samples[0]['at']
        for a, b in zip(samples, samples[1:]):
            delta = a['x'] - b['x']
            if delta > 0.1:
                advances += 1
                motion_seconds = b['at'] - last_move
                intervals.append(motion_seconds * 1000)
                # Other windows can update the desktop while this glyph is unchanged.
                # Measure displacement over its complete interval, retaining repeats
                # in the independent frequency and maximum-stop checks below.
                speeds.append(delta / motion_seconds)
                last_move = b['at']
            elif delta < -0.35:
                backwards += 1
        intervals.append((samples[-1]['at'] - last_move) * 1000)
        median_speed = percentile(speeds, 0.5)
        errors = [abs(speed - median_speed) / median_speed for speed in speeds] if median_speed and median_speed > 0 else []
        metrics.update({'moving_updates': advances, 'moving_hz': advances / elapsed,
                        'backward_steps': backwards, 'advance_interval_max_ms': max(intervals),
                        'advance_interval_p95_ms': percentile(intervals, 0.95),
                        'speed_median_px_per_second': median_speed,
                        'speed_relative_error_p95': percentile(errors, 0.95)})
        check('Actual white-text motion exceeds the requested frequency', advances / elapsed > minimum_hz, advances / elapsed)
        check('Actual white-text motion has no rightward jumps', backwards == 0, backwards)
        check('Actual white-text motion never stops longer than 50 ms', max(intervals) <= 50, max(intervals))
        check('Actual motion intervals have p95 at most two 60 Hz frames',
              percentile(intervals, 0.95) <= 1000 / 30 + 0.001, percentile(intervals, 0.95))
        check('Actual tracked speed has p95 relative deviation at most 35 percent',
              bool(errors) and percentile(errors, 0.95) <= 0.35, percentile(errors, 0.95))
    return {'checks': checks, 'metrics': metrics}


def read_receipt(path, phase=None):
    value = json.loads(Path(path).read_text(encoding='utf-8-sig'))
    if not isinstance(value, dict):
        raise ValueError('Motion receipt must be a JSON object.')
    if phase is not None and value.get('phase') != phase:
        raise ValueError('Unexpected motion receipt phase.')
    roi = value.get('capture_rectangle_client')
    if not isinstance(roi, dict) or any(type(roi.get(key)) is not int for key in ('x', 'y', 'width', 'height')):
        raise ValueError('Motion receipt has no integer client ROI.')
    if type(value.get('pid')) is not int or value['pid'] <= 0 or type(value.get('hwnd')) is not int or value['hwnd'] <= 0:
        raise ValueError('Motion receipt must name an explicit positive HWND and PID.')
    if type(value.get('qpc_frequency')) is not int or value['qpc_frequency'] <= 0:
        raise ValueError('Motion receipt requires a positive QPC frequency.')
    parse_roi(','.join(str(roi[key]) for key in ('x', 'y', 'width', 'height')))
    return value


def receipt_matches(value, ready):
    for key in ('pid', 'hwnd', 'capture_rectangle_client', 'qpc_frequency', 'prepared'):
        if value.get(key) != ready.get(key):
            raise ValueError('Motion receipt ownership or measurement generation changed: ' + key)
    return value


def receipt_qpc(value, key):
    stamp = value.get(key)
    if not isinstance(stamp, dict) or type(stamp.get('qpc')) is not int or stamp['qpc'] <= 0:
        raise ValueError('Motion receipt has no valid ' + key + ' QPC timestamp.')
    return stamp['qpc']


def boundary_checks(samples, start_qpc, end_qpc, frequency):
    # The baseline is a real 60 Hz display; allow at most two display periods at
    # either edge, never silently accept only the easy middle of a two-second run.
    tolerance = 2 / 60
    first = (samples[0]['last_present_qpc'] - start_qpc) / frequency if samples else None
    last = (end_qpc - samples[-1]['last_present_qpc']) / frequency if samples else None
    return [{'name': 'Capture includes the start boundary within two 60 Hz display periods',
             'passed': first is not None and 0 <= first <= tolerance,
             'detail': {'gap_seconds': first, 'maximum_seconds': tolerance}},
            {'name': 'Capture includes the end boundary within two 60 Hz display periods',
             'passed': last is not None and 0 <= last <= tolerance,
             'detail': {'gap_seconds': last, 'maximum_seconds': tolerance}}]


class WindowTarget:
    def __init__(self, hwnd, pid, roi):
        self.hwnd, self.pid, self.roi = hwnd, pid, roi
        self.user = C.WinDLL('user32', use_last_error=True)
        self.user.IsWindow.argtypes = [PTR]
        self.user.IsWindowVisible.argtypes = [PTR]
        self.user.IsIconic.argtypes = [PTR]
        self.user.GetWindowThreadProcessId.argtypes = [PTR, C.POINTER(UINT)]
        self.user.GetClientRect.argtypes = [PTR, C.POINTER(Rect)]
        self.user.ClientToScreen.argtypes = [PTR, C.POINTER(Point)]
        self.user.GetAncestor.argtypes, self.user.GetAncestor.restype = [PTR, UINT], PTR
        self.user.WindowFromPoint.argtypes, self.user.WindowFromPoint.restype = [Point], PTR
        self.root = self.user.GetAncestor(hwnd, 2)
        self.initial = self.geometry()

    def geometry(self):
        owner = UINT()
        if not self.user.IsWindow(self.hwnd) or not self.user.IsWindowVisible(self.hwnd) or self.user.IsIconic(self.hwnd):
            raise ValueError('Selected target window is absent, hidden or minimized.')
        self.user.GetWindowThreadProcessId(self.hwnd, C.byref(owner))
        if owner.value != self.pid:
            raise ValueError('Selected HWND no longer belongs to the explicitly supplied PID.')
        rect, origin = Rect(), Point()
        if not self.user.GetClientRect(self.hwnd, C.byref(rect)) or not self.user.ClientToScreen(self.hwnd, C.byref(origin)):
            raise C.WinError(C.get_last_error())
        return (rect.right - rect.left, rect.bottom - rect.top), (origin.x, origin.y)

    def validate(self, desktop):
        geometry = self.geometry()
        if geometry != self.initial:
            raise ValueError('Target client geometry changed during capture.')
        rectangle = validate_rectangle(self.roi, *geometry, desktop)
        left, top, right, bottom = rectangle
        # Conservative ownership guard, not proof against every interior popup.
        points = [(left + 1, top + 1), (right - 2, top + 1), (left + 1, bottom - 2),
                  (right - 2, bottom - 2), ((left + right) // 2, (top + bottom) // 2)]
        for x, y in points:
            actual = self.user.WindowFromPoint(Point(x, y))
            if not actual or self.user.GetAncestor(actual, 2) != self.root:
                raise ValueError('Target ROI is covered by another top-level window.')
        return rectangle


class Duplication:
    def __init__(self, target):
        self.target = target
        self.factory = self.adapter = self.output = self.output1 = self.device = self.context = self.duplication = self.staging = None
        self.acquired = False
        try:
            dxgi = C.WinDLL('dxgi')
            create = dxgi.CreateDXGIFactory1
            create.argtypes, create.restype = [C.POINTER(GUID), C.POINTER(PTR)], HRESULT
            self.factory = PTR()
            checked(create(C.byref(GUID('770aae78-f26f-4dba-a829-253c83d1b387')), C.byref(self.factory)), 'CreateDXGIFactory1')
            selected = False
            for adapter_index in range(32):
                adapter = PTR()
                code = com(self.factory, 12, HRESULT, UINT, C.POINTER(PTR))(self.factory, adapter_index, C.byref(adapter))
                if code & 0xffffffff == NOT_FOUND:
                    break
                checked(code, 'EnumAdapters1')
                try:
                    for output_index in range(32):
                        output = PTR()
                        code = com(adapter, 7, HRESULT, UINT, C.POINTER(PTR))(adapter, output_index, C.byref(output))
                        if code & 0xffffffff == NOT_FOUND:
                            break
                        checked(code, 'EnumOutputs')
                        desc = OutputDesc()
                        try:
                            checked(com(output, 7, HRESULT, C.POINTER(OutputDesc))(output, C.byref(desc)), 'GetDesc')
                            desktop = tuple(getattr(desc.desktop, key) for key in ('left', 'top', 'right', 'bottom'))
                            if desc.attached:
                                try:
                                    target.validate(desktop)
                                except ValueError as error:
                                    if 'one attached display' in str(error):
                                        continue
                                    raise
                                if desc.rotation not in (0, 1):
                                    raise ValueError('Rotated displays are not supported by this coordinate mapping.')
                                self.adapter, self.output, self.desktop = adapter, output, desktop
                                adapter, output, selected = None, None, True
                                break
                        finally:
                            release(output)
                    if selected:
                        break
                finally:
                    release(adapter)
            if not selected:
                raise ValueError('No attached DXGI output contains the complete validated ROI.')
            self.output1 = query(self.output, '00cddea8-939b-4b83-a340-a685226666cc')
            create_device = C.WinDLL('d3d11').D3D11CreateDevice
            create_device.argtypes = [PTR, UINT, PTR, UINT, C.POINTER(UINT), UINT, UINT, C.POINTER(PTR), C.POINTER(UINT), C.POINTER(PTR)]
            create_device.restype = HRESULT
            self.device, self.context, feature = PTR(), PTR(), UINT()
            checked(create_device(self.adapter, 0, None, 0x20, None, 0, 7, C.byref(self.device), C.byref(feature), C.byref(self.context)), 'D3D11CreateDevice')
            self.duplication = PTR()
            checked(com(self.output1, 22, HRESULT, PTR, C.POINTER(PTR))(
                self.output1, self.device, C.byref(self.duplication)), 'DuplicateOutput')
            self.width, self.height = target.roi[2:]
            desc = TextureDesc(self.width, self.height, 1, 1, 87, SampleDesc(1, 0), 3, 0, 0x20000, 0)
            self.staging = PTR()
            checked(com(self.device, 5, HRESULT, C.POINTER(TextureDesc), PTR, C.POINTER(PTR))(
                self.device, C.byref(desc), None, C.byref(self.staging)), 'CreateTexture2D ROI staging')
        except BaseException:
            self.close()
            raise

    def next(self):
        rectangle = self.target.validate(self.desktop)
        info, resource, texture = FrameInfo(), PTR(), None
        code = com(self.duplication, 8, HRESULT, UINT, C.POINTER(FrameInfo), C.POINTER(PTR))(
            self.duplication, 100, C.byref(info), C.byref(resource))
        if code & 0xffffffff == WAIT_TIMEOUT:
            return None
        checked(code, 'AcquireNextFrame')
        self.acquired = True
        try:
            if info.last_present == 0:
                return {'mouse_only': True}
            if info.protected:
                raise ValueError('Desktop Duplication reports protected content masked out.')
            texture = query(resource, '6f15aaf2-d208-4e89-9ab4-489535d34f9c')
            left, top, right, bottom = rectangle
            box = Box(left - self.desktop[0], top - self.desktop[1], 0,
                      right - self.desktop[0], bottom - self.desktop[1], 1)
            com(self.context, 46, None, PTR, UINT, UINT, UINT, UINT, PTR, UINT, C.POINTER(Box))(
                self.context, self.staging, 0, 0, 0, 0, texture, 0, C.byref(box))
            mapped = Mapped()
            checked(com(self.context, 14, HRESULT, PTR, UINT, UINT, UINT, C.POINTER(Mapped))(
                self.context, self.staging, 0, 1, 0, C.byref(mapped)), 'Map ROI staging')
            try:
                data = b''.join(C.string_at(mapped.data + row * mapped.row_pitch, self.width * 4) for row in range(self.height))
            finally:
                com(self.context, 15, None, PTR, UINT)(self.context, self.staging, 0)
            return {'last_present_qpc': int(info.last_present), 'accumulated_frames': int(info.accumulated), 'data': data}
        finally:
            release(texture)
            release(resource)
            checked(com(self.duplication, 14, HRESULT)(self.duplication), 'ReleaseFrame')
            self.acquired = False

    def close(self):
        if self.acquired and self.duplication:
            com(self.duplication, 14, HRESULT)(self.duplication)
            self.acquired = False
        for name in ('staging', 'duplication', 'context', 'device', 'output1', 'output', 'adapter', 'factory'):
            release(getattr(self, name, None))
            setattr(self, name, None)


def capture(args):
    if os.name != 'nt':
        raise RuntimeError('DXGI capture is available only on Windows.')
    output = args.output.resolve()
    if output.exists():
        raise ValueError('Output must name a new directory; earlier evidence is never overwritten.')
    output.mkdir(parents=True, exist_ok=False)
    report = {'source': 'desktop-duplication', 'window_hwnd': args.window, 'process_id': args.pid,
              'roi': list(args.roi) if args.roi else None, 'samples': [], 'checks': [], 'errors': [],
              'raw_desktop_frames': [],
              'collector_source_sha256': hashlib.sha256(Path(__file__).read_bytes()).hexdigest(),
              'coverage': 'Actual desktop update QPC and explicitly owned client ROI pixels only. '
                          'Narrow single-line white-text correlation. No whole-desktop CPU copy or saved image. '
                          'Five ownership points cannot exclude every possible interior popup.'}
    frames, duplication, old_dpi, user = [], None, None, C.WinDLL('user32', use_last_error=True)
    user.SetThreadDpiAwarenessContext.argtypes, user.SetThreadDpiAwarenessContext.restype = [PTR], PTR
    try:
        ready = read_receipt(args.receipt, 'ready') if args.receipt else None
        if ready:
            args.window, args.pid = ready['hwnd'], ready['pid']
            args.roi = tuple(ready['capture_rectangle_client'][key] for key in ('x', 'y', 'width', 'height'))
            report.update({'window_hwnd': args.window, 'process_id': args.pid, 'roi': list(args.roi),
                           'measurement_ready_receipt': ready})
        old_dpi = user.SetThreadDpiAwarenessContext(PTR(-4))
        if not old_dpi:
            raise C.WinError(C.get_last_error())
        target = WindowTarget(args.window, args.pid, args.roi)
        duplication = Duplication(target)
        frequency = C.c_int64()
        kernel = C.WinDLL('kernel32')
        kernel.QueryPerformanceFrequency.argtypes = [C.POINTER(C.c_int64)]
        if not kernel.QueryPerformanceFrequency(C.byref(frequency)):
            raise C.WinError(C.get_last_error())
        report['qpc_frequency'] = frequency.value
        report['display_desktop_rect'] = list(duplication.desktop)
        captured, first_qpc, mouse, start_qpc, end_qpc, end_seen = [], None, 0, None, None, None
        deadline = time.monotonic() + (12 if ready else args.seconds)
        start_path = args.receipt.with_name('danmaku-motion-measure-start.json') if ready else None
        end_path = args.receipt.with_name('danmaku-motion-measure-end.json') if ready else None
        while time.monotonic() < deadline:
            if ready:
                if start_qpc is None and start_path.exists():
                    started = receipt_matches(read_receipt(start_path, 'measure-start'), ready)
                    start_qpc = receipt_qpc(started, 'started')
                    report['measurement_start_receipt'] = started
                if end_qpc is None and end_path.exists():
                    ended = receipt_matches(read_receipt(end_path, 'measure-end'), ready)
                    end_qpc = receipt_qpc(ended, 'ended')
                    report['measurement_end_receipt'] = ended
                    end_seen = time.monotonic()
                if end_seen is not None and time.monotonic() - end_seen >= 0.15:
                    break
            frame = duplication.next()
            if frame is None:
                continue
            if frame.get('mouse_only'):
                mouse += 1
                continue
            if end_qpc is not None and frame['last_present_qpc'] >= end_qpc:
                if frame['last_present_qpc'] == end_qpc:
                    frames.append(frame.pop('data'))
                    captured.append(frame)
                    report['raw_desktop_frames'].append(dict(frame))
                break
            if ready and (start_qpc is None or frame['last_present_qpc'] < start_qpc):
                continue
            if len(frames) * args.roi[2] * args.roi[3] * 4 >= MAX_CPU_BYTES:
                raise ValueError('ROI capture exceeded its 128 MiB evidence budget.')
            data = frame.pop('data')
            frames.append(data)
            captured.append(frame)
            report['raw_desktop_frames'].append(dict(frame))
        if ready:
            if start_qpc is None or end_qpc is None or end_qpc <= start_qpc:
                raise ValueError('Both matching measurement-boundary receipts are required.')
            filtered = [(frame, data) for frame, data in zip(captured, frames)
                        if start_qpc <= frame['last_present_qpc'] <= end_qpc]
            captured, frames = [item[0] for item in filtered], [item[1] for item in filtered]
            if report['measurement_start_receipt']['qpc_frequency'] != frequency.value:
                raise ValueError('Receipt and collector QPC frequencies differ.')
            report['receipt_synchronized'] = True
        # Analyze only after acquisition; correlation/PNG work cannot steal frame time.
        previous, x = None, 0.0
        for frame, data in zip(captured, frames):
            columns, white = profile_from_bgra(data, args.roi[2], args.roi[3])
            shift, quality = (0.0, 1.0) if previous is None else match_shift(previous, columns)
            valid = white >= 12 and shift is not None and quality >= 0.70
            if shift is not None:
                x += shift
            if first_qpc is None:
                first_qpc = frame['last_present_qpc']
            frame.update({'at': (frame['last_present_qpc'] - first_qpc) / frequency.value,
                          'x': x if valid else None, 'tracking_valid': valid, 'match_quality': quality,
                          'white_pixels': white, 'shift_px': shift, 'roi_sha256': hashlib.sha256(data).hexdigest()})
            report['samples'].append(frame)
            previous = columns
        report['mouse_only_updates_ignored'] = mouse
        report.update(summarize(report['samples'], frequency.value, args.minimum_hz))
        if ready:
            report['checks'].extend(boundary_checks(report['samples'], start_qpc, end_qpc, frequency.value))
    except (OSError, ValueError, RuntimeError, ImportError) as error:
        report['errors'].append(type(error).__name__ + ': ' + str(error))
        report['checks'].append({'name': 'Capture workflow completed without errors', 'passed': False, 'detail': str(error)})
    finally:
        if duplication:
            try:
                duplication.close()
            except (OSError, ValueError) as error:
                report['errors'].append('Native cleanup: ' + str(error))
        if old_dpi:
            if not user.SetThreadDpiAwarenessContext(old_dpi):
                report['errors'].append('Failed to restore the collector thread DPI context.')
        # PNG encoding after capture cannot silently consume the frame budget.
        try:
            from PIL import Image
            for index, data in enumerate(frames):
                Image.frombytes('RGB', args.roi[2:], data, 'raw', 'BGRX').save(output / ('roi-%05d.png' % index))
        except (OSError, ImportError) as error:
            report['errors'].append(type(error).__name__ + ': ' + str(error))
            report['checks'].append({'name': 'Every retained ROI image was saved', 'passed': False})
        report['passed'] = bool(report['checks']) and not report['errors'] and all(item['passed'] for item in report['checks'])
        (output / 'results.json').write_text(json.dumps(report, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
    return report


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--self-test', action='store_true')
    parser.add_argument('--receipt', type=Path, help='Exact fresh danmaku-motion-ready.json; attach now and wait for matching start/end receipts.')
    parser.add_argument('--window', type=lambda value: int(value, 0), help='Exact HWND, decimal or 0x hexadecimal.')
    parser.add_argument('--pid', type=int, help='Expected process owner; must match the HWND.')
    parser.add_argument('--roi', type=parse_roi, help='Client-relative physical pixel x,y,width,height.')
    parser.add_argument('--seconds', type=float, default=3)
    parser.add_argument('--minimum-hz', type=float, default=50, help='Moving-update threshold; never below 50 Hz.')
    parser.add_argument('--output', type=Path)
    args = parser.parse_args()
    if args.self_test:
        if args.window or args.pid or args.roi or args.output or args.receipt:
            parser.error('--self-test cannot be combined with capture arguments.')
        return subprocess.call([sys.executable, '-B', str(Path(__file__).with_name('test-screen-capture.py'))])
    if args.receipt:
        if args.window or args.pid or args.roi:
            parser.error('--receipt supplies ownership/ROI and cannot be mixed with --window/--pid/--roi.')
        if args.output is None:
            parser.error('--output is required for receipt-synchronized capture.')
    elif not args.window or not args.pid or args.roi is None or args.output is None:
        parser.error('--window, --pid, --roi and --output are required for real capture.')
    if not math.isfinite(args.seconds) or not 1.2 <= args.seconds <= 10:
        parser.error('--seconds must be finite and between 1.2 and 10.')
    if not math.isfinite(args.minimum_hz) or args.minimum_hz < 50:
        parser.error('--minimum-hz must be finite and at least 50.')
    report = capture(args)
    for check in report['checks']:
        print(('PASS ' if check['passed'] else 'FAIL ') + check['name'] + ': ' + str(check.get('detail', '')))
    print(json.dumps(report.get('metrics', {}), ensure_ascii=False))
    return 0 if report['passed'] else 1


if __name__ == '__main__':
    sys.exit(main())
