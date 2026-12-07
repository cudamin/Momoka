"""Real danmaku presentation through an unattached D3D11 composition swapchain.

No visible window, audio, network, user settings or display changes. The explicit
60 Hz override makes this an isolated GPU scheduling regression, not screen proof.
"""
import argparse
import ctypes
import hashlib
import json
import math
import os
from pathlib import Path
import subprocess
import sys
import time

NATIVE_HASH = 'fe583af31036bf3f3adacf6659e1bd448b568091b0334675573a3e303ec89d17'
FIXTURES = {
    'standalone-red.mp4': 'bff2e52bb5a21c3c055b234c8ec2bfc0883c40f12f4c36eaec8f115295078b94',
    'standalone-cyan.mp4': '14e64adb6f501bea147b0c50099851495793e44d2675cdd25fba194a8313aa49',
}
ALLOWED_ERROR = ('vo/gpu-next/d3d11', "Failed to query swap chain's output information")

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--root', type=Path, default=Path(__file__).resolve().parents[2])
parser.add_argument('--output', type=Path, help='A new evidence directory.')
parser.add_argument('--self-test', action='store_true', help='Test report finalization without a native context.')
parser.add_argument('--baseline-source', type=Path, help='Explicit local Lua snapshot; identical assertions apply.')
parser.add_argument('--inject-failure', action='store_true')
args = parser.parse_args()
if args.self_test:
    if args.output or args.baseline_source or args.inject_failure:
        parser.error('--self-test cannot be combined with a GPU workflow.')
    sys.exit(subprocess.call([sys.executable, str(Path(__file__).with_name('test-presentation-report.py'))]))
if args.output is None:
    parser.error('--output is required for a GPU workflow.')


def local_path(value, must_exist=True):
    raw = str(value)
    if '://' in raw or raw.startswith(('\\', '//')):
        raise ValueError('Only ordinary local paths are allowed.')
    absolute = Path(os.path.abspath(raw))
    for item in [absolute, *absolute.parents]:
        if item.exists():
            attributes = item.stat(follow_symlinks=False).st_file_attributes
            if attributes & 0x400:
                raise ValueError('Reparse paths are not allowed: ' + item.name)
    if must_exist and not absolute.exists():
        raise FileNotFoundError(absolute)
    return absolute


root = local_path(args.root)
output = local_path(args.output, must_exist=False)
if output.exists():
    parser.error('--output must name a new directory; prior evidence is preserved.')
native = local_path(root / 'libmpv-2.dll')
native_hash = hashlib.sha256(native.read_bytes()).hexdigest()
if native_hash != NATIVE_HASH:
    raise SystemExit('The bundled native DLL does not match its fixed approved digest.')
manifest = json.loads((root / 'assets/mpv-runtime/approved-payload.json').read_text(encoding='utf-8-sig'))
entry = next(x for x in manifest['native'] if x['path'] == 'libmpv-2.dll')
if entry['sha256'] != NATIVE_HASH:
    raise SystemExit('The native approval changed; this fixture requires explicit review.')
fixtures = []
for name, expected in FIXTURES.items():
    path = local_path(root / 'tests/fixtures' / name)
    if hashlib.sha256(path.read_bytes()).hexdigest() != expected:
        raise SystemExit('Anonymous media fixture digest mismatch: ' + name)
    fixtures.append(path)
source = local_path(args.baseline_source or root / 'assets/mpv-ui/scripts/momoka_danmaku.lua')
snapshot_bytes = source.read_bytes()
snapshot = snapshot_bytes.decode('utf-8')

# Observe the return of production render, preserving its draw implementation.
# This exact anchor exists in both the regressed snapshot and current production.
anchor = '\nlocal function sync_timer()'
if snapshot.count(anchor) != 1:
    raise SystemExit('Cannot locate the single production render instrumentation boundary.')
instrument = r'''
local presentation_actual_render = render
render = function(...)
    local result = presentation_actual_render(...)
    if presentation_start and presentation_phase == 'measure' then
        local x = tonumber(overlay.data:match('pos%(([%d%.%-]+),'))
        if x then presentation_frames[#presentation_frames + 1] = {at=mp.get_time()-presentation_start,x=x} end
    end
    return result
end
'''
instrumented = snapshot.replace(anchor, instrument + anchor)
output.mkdir(parents=True, exist_ok=False)
(output / 'source.lua').write_bytes(snapshot_bytes)

prelude = r'''
local presentation_mp = require('mp')
local presentation_start, presentation_phase, presentation_file_start
local presentation_frames, presentation_native, presentation_states = {}, {}, {}
local presentation_inflight, presentation_max_inflight = 0, 0
local presentation_async = presentation_mp.command_native_async
presentation_mp.command_native_async = function(command, callback)
    if type(command) ~= 'table' or command.name ~= 'osd-overlay' then
        return presentation_async(command, callback)
    end
    presentation_inflight = presentation_inflight + 1
    presentation_max_inflight = math.max(presentation_max_inflight, presentation_inflight)
    local request_phase, request_format = presentation_phase, command.format
    return presentation_async(command, function(success, result, failure)
        presentation_inflight = presentation_inflight - 1
        presentation_native[#presentation_native + 1] = {phase=request_phase,format=request_format,
            success=success,error=failure,at=presentation_start and presentation_mp.get_time()-presentation_start or 0}
        if callback then callback(success, result, failure) end
    end)
end
'''

epilogue = r'''
local function presentation_state(name)
    local state = {name=name,phase=presentation_phase,at=mp.get_time(),
        video_sync=mp.get_property('video-sync'),display_sync=mp.get_property_native('display-sync-active'),
        inflight=presentation_inflight,busy=draw_busy == true,pending=draw_pending ~= nil,
        timer=timer:is_enabled(),show=options.show,comments=#comments,layout=#layout,
        serial=serial,overlay_text=overlay.data,file_elapsed=mp.get_time()-presentation_file_start,
        media_time=mp.get_property_number('time-pos'),
        passes=name ~= 'measure-start' and mp.get_property_native('vo-passes') or nil}
    presentation_states[#presentation_states+1] = state
    return state
end
local function presentation_load(id)
    mp.commandv('script-message','momoka-danmaku-begin',tostring(serial),tostring(id),utils.format_json({show=true,speed=1}))
    local entries={}
    for i=1,20 do entries[i]={time=0,mode=1,color=16777215,text='Anonymous scrolling '..i} end
    mp.commandv('script-message','momoka-danmaku-chunk',tostring(serial),tostring(id),utils.format_json(entries))
    mp.commandv('script-message','momoka-danmaku-commit',tostring(serial),tostring(id))
end
local function presentation_stage(name)
    presentation_state(name)
    mp.commandv('script-message','presentation-stage',name)
end
local file_count=0
mp.register_event('file-loaded',function()
    file_count=file_count+1
    presentation_file_start=mp.get_time()
    if file_count == 1 then
        presentation_phase='warmup'
        presentation_load(1)
        mp.add_timeout(0.5,function()
            presentation_phase='measure'
            presentation_frames={}
            presentation_start=mp.get_time()
            presentation_state('measure-start')
            mp.add_timeout(2.0,function()
                presentation_phase='clear-request'
                presentation_stage('measure-end')
            end)
        end)
    else
        presentation_phase='successor'
        presentation_load(1)
        mp.add_timeout(0.7,function() presentation_stage('successor-visible') end)
    end
end)
mp.register_script_message('presentation-clear',function()
    presentation_phase='cleared'
    mp.commandv('script-message','momoka-danmaku-clear',tostring(serial),tostring(highest_transfer+1))
    mp.add_timeout(0.2,function()
        presentation_stage('clear-settled')
        mp.add_timeout(0.25,function() presentation_stage('clear-still-empty') end)
    end)
end)
mp.register_script_message('presentation-finish',function()
    presentation_stage('finished')
    mp.commandv('script-message','presentation-result',utils.format_json({frames=presentation_frames,
        native=presentation_native,states=presentation_states,max_inflight=presentation_max_inflight}))
end)
'''
script = output / 'presentation.lua'
script.write_text(prelude + instrumented + epilogue, encoding='utf-8', newline='\n')


class Event(ctypes.Structure):
    _fields_ = [('id', ctypes.c_int), ('error', ctypes.c_int), ('userdata', ctypes.c_uint64), ('data', ctypes.c_void_p)]


class Message(ctypes.Structure):
    _fields_ = [('count', ctypes.c_int), ('args', ctypes.POINTER(ctypes.c_char_p))]


class Log(ctypes.Structure):
    _fields_ = [('prefix', ctypes.c_char_p), ('level', ctypes.c_char_p), ('text', ctypes.c_char_p), ('log_level', ctypes.c_int)]


class ByteArray(ctypes.Structure):
    _fields_ = [('data', ctypes.c_void_p), ('size', ctypes.c_size_t)]


class NodeUnion(ctypes.Union):
    _fields_ = [('pointer', ctypes.c_void_p), ('number', ctypes.c_int64), ('double', ctypes.c_double)]


class Node(ctypes.Structure):
    _fields_ = [('value', NodeUnion), ('format', ctypes.c_int)]


class NodeList(ctypes.Structure):
    _fields_ = [('count', ctypes.c_int), ('values', ctypes.POINTER(Node)), ('keys', ctypes.POINTER(ctypes.c_char_p))]


def read_node(node):
    if node.format == 1:
        return ctypes.string_at(node.value.pointer).decode('utf-8', 'replace')
    if node.format == 3:
        return bool(node.value.number)
    if node.format == 4:
        return node.value.number
    if node.format == 5:
        return node.value.double
    if node.format in (7, 8):
        items = ctypes.cast(node.value.pointer, ctypes.POINTER(NodeList)).contents
        if node.format == 7:
            return [read_node(items.values[i]) for i in range(items.count)]
        return {items.keys[i].decode(): read_node(items.values[i]) for i in range(items.count)}
    if node.format == 9:
        data = ctypes.cast(node.value.pointer, ctypes.POINTER(ByteArray)).contents
        return ctypes.string_at(data.data, data.size)
    return None


directories = [os.add_dll_directory(str(root)), os.add_dll_directory(str(local_path(root / 'assets/mpv-runtime')))]
mpv = ctypes.CDLL(str(native))
mpv.mpv_create.restype = ctypes.c_void_p
mpv.mpv_initialize.argtypes = [ctypes.c_void_p]
mpv.mpv_set_option_string.argtypes = [ctypes.c_void_p, ctypes.c_char_p, ctypes.c_char_p]
mpv.mpv_command.argtypes = [ctypes.c_void_p, ctypes.POINTER(ctypes.c_char_p)]
mpv.mpv_command_ret.argtypes = [ctypes.c_void_p, ctypes.POINTER(ctypes.c_char_p), ctypes.POINTER(Node)]
mpv.mpv_free_node_contents.argtypes = [ctypes.POINTER(Node)]
mpv.mpv_request_log_messages.argtypes = [ctypes.c_void_p, ctypes.c_char_p]
mpv.mpv_wait_event.argtypes = [ctypes.c_void_p, ctypes.c_double]
mpv.mpv_wait_event.restype = ctypes.POINTER(Event)
mpv.mpv_terminate_destroy.argtypes = [ctypes.c_void_p]

handle = mpv.mpv_create()
payload, logs, pictures = None, [], {}
cpu_start, wall_start = time.process_time(), time.monotonic()


def command(*values):
    array = (ctypes.c_char_p * (len(values) + 1))(*[str(x).encode('utf-8') for x in values], None)
    result = mpv.mpv_command(handle, array)
    if result < 0:
        raise RuntimeError('Isolated command failed: ' + str(values[0]))


def picture(name):
    array = (ctypes.c_char_p * 3)(b'screenshot-raw', b'window', None)
    node = Node()
    result = mpv.mpv_command_ret(handle, array, ctypes.byref(node))
    try:
        if result < 0:
            pictures[name] = {'captured': False, 'error': result}
            return
        values = read_node(node)
        data = values.get('data', b'')
        w, h, stride = values.get('w', 0), values.get('h', 0), values.get('stride', 0)
        valid = values.get('format') in ('bgr0', 'bgra') and w > 0 and h > 0 and len(data) >= h * stride
        white = 0
        if valid:
            for y in range(h // 2):
                for x in range(w):
                    index = y * stride + x * 4
                    if min(data[index:index + 3]) > 150:
                        white += 1
        pictures[name] = {'captured': valid, 'width': w, 'height': h, 'format': values.get('format'),
                          'white_pixels_top_half': white, 'sha256': hashlib.sha256(data).hexdigest()}
    finally:
        mpv.mpv_free_node_contents(ctypes.byref(node))


options = {
    'config': 'no', 'load-scripts': 'no', 'osc': 'no', 'load-stats-overlay': 'no', 'terminal': 'no',
    'vo': 'gpu-next', 'gpu-api': 'd3d11', 'gpu-context': 'd3d11', 'd3d11-output-mode': 'composition',
    'd3d11-exclusive-fs': 'no', 'd3d11-composition-size': '640x360', 'force-window': 'immediate',
    'ao': 'null', 'audio': 'no', 'idle': 'yes', 'access-references': 'no', 'load-unsafe-playlists': 'no',
    'input-default-bindings': 'no', 'input-vo-keyboard': 'no', 'input-media-keys': 'no',
    'hwdec': 'no', 'video-sync': 'audio', 'display-fps-override': '60', 'scripts': str(script),
}
try:
    for name, value in options.items():
        if mpv.mpv_set_option_string(handle, name.encode(), value.encode()) < 0:
            raise RuntimeError('Rejected isolated option: ' + name)
    mpv.mpv_request_log_messages(handle, b'warn')
    if mpv.mpv_initialize(handle) < 0:
        raise RuntimeError('Isolated GPU context initialization failed.')
    command('loadfile', fixtures[0], 'replace')
    deadline = time.monotonic() + 20
    while time.monotonic() < deadline and payload is None:
        event = mpv.mpv_wait_event(handle, 0.025).contents
        if event.id == 16:
            message = ctypes.cast(event.data, ctypes.POINTER(Message)).contents
            values = [message.args[i].decode('utf-8', 'replace') for i in range(message.count)]
            if values and values[0] == 'presentation-stage':
                stage = values[1]
                if stage == 'measure-end':
                    picture(stage)
                    command('script-message', 'presentation-clear')
                elif stage == 'clear-settled':
                    picture(stage)
                elif stage == 'clear-still-empty':
                    picture(stage)
                    command('loadfile', fixtures[1], 'replace')
                elif stage == 'successor-visible':
                    picture(stage)
                    command('script-message', 'presentation-finish')
            elif values and values[0] == 'presentation-result':
                payload = json.loads(values[1])
        elif event.id == 2:
            item = ctypes.cast(event.data, ctypes.POINTER(Log)).contents
            logs.append({'prefix': item.prefix.decode('utf-8', 'replace'), 'level': item.level.decode(),
                         'text': item.text.decode('utf-8', 'replace').strip()})
finally:
    mpv.mpv_terminate_destroy(handle)
    for directory in directories:
        directory.close()
cpu_seconds, wall_seconds = time.process_time() - cpu_start, time.monotonic() - wall_start

checks = []


def check(name, passed, detail=''):
    checks.append({'name': name, 'passed': bool(passed), 'detail': str(detail)})


check('Real anonymous GPU workflow completed', payload is not None)
metrics = {}
if payload:
    try:
        states = {x['name']: x for x in payload['states']}
        start, end = states['measure-start'], states['measure-end']
        elapsed = end['at'] - start['at']
        if not math.isfinite(elapsed) or elapsed <= 0:
            raise ValueError('Measurement duration must be finite and positive.')
        frames = payload['frames']
        moving = [(b['at'] - a['at']) * 1000 for a, b in zip(frames, frames[1:]) if b['x'] < a['x'] - 0.001]
        updates = sum(b['x'] < a['x'] - 0.001 for a, b in zip(frames, frames[1:]))

        def pass_count(state, word):
            passes = state.get('passes') or {}
            return sum(item.get('count', 0) for group in passes.values() for item in group
                       if word in item.get('desc', ''))

        overlays = pass_count(end, 'overlay')
        fresh = pass_count(end, 'upload frame')
        gpu_elapsed = end['file_elapsed']
        if not math.isfinite(gpu_elapsed) or gpu_elapsed <= 0:
            raise ValueError('GPU duration must be finite and positive.')
        metrics = {'elapsed_seconds': elapsed, 'position_updates': updates, 'position_hz': updates / elapsed,
                   'position_interval_p95_ms': sorted(moving)[int(0.95 * (len(moving) - 1))] if moving else None,
                   'osd_gpu_composites': overlays, 'osd_gpu_hz': overlays / gpu_elapsed, 'new_frame_uploads': fresh,
                   'cpu_seconds': cpu_seconds, 'wall_seconds': wall_seconds, 'max_async_inflight': payload['max_inflight']}
        metrics['media_advance_per_wall_second'] = (end['media_time']-start['media_time'])/elapsed
        check('Media advances at real time', 0.8 <= metrics['media_advance_per_wall_second'] <= 1.2,
              metrics['media_advance_per_wall_second'])
        check('OSD actually composites above 50 fps', overlays / gpu_elapsed > 50, metrics['osd_gpu_hz'])
        check('Visible positions advance above 50 fps', updates / elapsed > 50, metrics['position_hz'])
        check('Native display-sync is active during scrolling', end.get('display_sync') is True)
        check('At most one native overlay request is in flight', payload['max_inflight'] <= 1)
        failed_native = [x for x in payload['native'] if not x.get('success')]
        check('Every actual native asynchronous overlay command succeeds', not failed_native, failed_native)
        for name in ('clear-settled', 'clear-still-empty'):
            state = states[name]
            check(name + ': restores audio clock and drains draw queue',
                  state['video_sync'] == 'audio' and state['inflight'] == 0 and not state['busy'] and not state['pending']
                  and not state['timer'] and not state['show'] and state['comments'] == 0)
            image = pictures.get(name, {})
            check(name + ': actual rendered image contains no white comment pixels',
                  image.get('captured') and image.get('white_pixels_top_half') == 0, image)
        for name in ('measure-end', 'successor-visible'):
            image = pictures.get(name, {})
            check(name + ': actual rendered image contains white comment pixels',
                  image.get('captured') and image.get('white_pixels_top_half', 0) > 10, image)
        check('Next media file owns a fresh serial and restores scrolling',
              states['successor-visible']['serial'] > end['serial'] and states['successor-visible']['show']
              and states['successor-visible']['display_sync'] is True)
    except (KeyError, TypeError, ValueError, ZeroDivisionError) as error:
        check('Presentation observations are complete and valid', False,
              type(error).__name__ + ': ' + str(error))
unexpected = [x for x in logs if x['level'] in ('error', 'fatal')
              and (x['prefix'], x['text']) != ALLOWED_ERROR]
check('No unexpected native or Lua errors', not unexpected, unexpected)
if args.inject_failure:
    check('Injected regression must fail the process', False, 'Intentional assertion failure.')
report = {
    'mode': 'baseline' if args.baseline_source else 'current', 'completed': payload is not None,
    'source_sha256': hashlib.sha256(snapshot_bytes).hexdigest(), 'native_sha256': native_hash,
    'fixture_sha256': FIXTURES, 'mpv_version': entry['version'], 'checks': checks, 'metrics': metrics,
    'coverage': 'Real local decoder, production danmaku transfer/render/draw, GPU pass counters and raw window screenshots '
                'through an unattached 640x360 D3D11 composition swapchain at explicit 60 Hz. No visible window, audio, '
                'user settings, accounts, network or screen-output proof. Baseline assertions remain identical.',
    'known_unattached_swapchain_error': [x for x in logs if (x['prefix'], x['text']) == ALLOWED_ERROR],
    'logs': logs, 'pictures': pictures, 'raw': payload, 'options': options,
}
(output / 'results.json').write_text(json.dumps(report, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
for item in checks:
    print(('PASS ' if item['passed'] else 'FAIL ') + item['name'] + ': ' + item['detail'])
print(json.dumps(metrics, ensure_ascii=False))
sys.exit(0 if payload and checks and all(x['passed'] for x in checks) else 1)
