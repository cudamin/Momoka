"""Probe a built Release Core and the approved libmpv in windowless D3D11 composition.

Run `py tools/test-hdr-output.py` after building Momoka.Core. For the pre-fix
comparison, also put a trusted pre-fix build at artifacts/hdr/Momoka.Core.dll and
pass --with-baseline. Only display facts are synthetic. No Windows switch is read
or written. The swapchain evidence is libplacebo's configuration log, not a
physical display measurement.
"""
import argparse
import ctypes as c
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import stat
import struct
import subprocess
import tempfile
import time


ROOT = Path(__file__).absolute().parents[1]
OUT = ROOT / 'artifacts/hdr-kernel'
FIXTURES = {
    'pq': (16, 'a6986904c215af3ee3e7af764694fc51ffafb169a39b074c190941cd06cb199d'),
    'hlg': (18, 'e17458cfc2a0a06e09f669c2f89c1a57694065605e5be475b728e0e7ce9fd0df'),
}
PIPELINE = {
    'vo': 'gpu-next', 'gpu-api': 'd3d11', 'gpu-context': 'd3d11',
    'd3d11-output-mode': 'composition', 'd3d11-exclusive-fs': 'no',
    'd3d11-composition-size': '128x72', 'force-window': 'immediate',
    'input-default-bindings': 'no', 'input-vo-keyboard': 'no', 'input-media-keys': 'no',
}
ISOLATION = {
    'config': 'no', 'load-scripts': 'no', 'osc': 'no', 'ytdl': 'no', 'terminal': 'no',
    'access-references': 'no', 'load-unsafe-playlists': 'no', 'sub-auto': 'no',
    'audio-file-auto': 'no', 'audio': 'no', 'hwdec': 'no', 'gpu-shader-cache': 'no',
}


def local(path):
    if (not path.is_absolute() or not re.fullmatch('[a-zA-Z]:', path.drive)
            or c.windll.kernel32.GetDriveTypeW(path.anchor) != 3):
        raise ValueError('A local fixed drive is required')
    for part in (*reversed(path.parents), path):
        try:
            if part.lstat().st_file_attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT:
                raise ValueError('Reparse points are not allowed')
        except FileNotFoundError:
            break
    return path


def digest(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def verify(path, entry):
    if path.stat().st_size != entry['size'] or digest(path) != entry['sha256']:
        raise ValueError('Unexpected payload size or hash')


def gradient(transfer, *, window=False):
    """Deterministic High 10 AVC with VUI colour tags and uncompressed I_PCM blocks."""
    def ue(value):
        code = f'{value + 1:b}'
        return '0' * (len(code) - 1) + code

    def bits(s):
        s += '0' * (-len(s) % 8)
        return int(s, 2).to_bytes(len(s) // 8, 'big')

    def nal(kind, data):
        out = bytearray(b'\0\0\0\1' + bytes([kind]))
        for value in data:
            if value <= 3 and out[-2:] == b'\0\0':  # emulation prevention
                out.append(3)
            out.append(value)
        return bytes(out)

    # Progressive 128x80 cropped to 128x72. BT.2020 primaries and non-constant luminance.
    vui = '00110101' + f'{9:08b}{transfer:08b}{9:08b}' + '01' + f'{1:032b}{48:032b}' + '10000'
    sps = (ue(0) + ue(1) + ue(2) * 2 + '00' + ue(0) + ue(2) + ue(1) + '0' + ue(7) + ue(4)
           + '111' + ue(0) * 3 + ue(4) + '1' + vui + '1')
    pps = ue(0) * 2 + '00' + ue(0) * 3 + '000' + ue(0) * 3 + '1001'
    header = nal(0x67, bytes([110, 0, 20]) + bits(sps)) + nal(0x68, bits(pps))
    blocks = []
    for x in range(8):
        # The mounted-window probe also measures moving white overlays on a dark background.
        step = 1 if window else 6
        row = ''.join(f'{64 + step * (16 * x + i):010b}' for i in range(16))
        blocks.append(bits(row * 16 + '1000000000' * 128))
    body = blocks[0] + b''.join(bits(ue(25)) + blocks[i % 8] for i in range(1, 40))

    def frame(index):
        slice_header = ue(0) + ue(2) + ue(0) + '0000' + ue(index) + '00' + ue(0) + ue(1) + ue(25)
        return nal(0x65, bits(slice_header) + body + b'\x80')

    seconds = 60 if window else 10
    return matroska(header + (frame(0) + frame(1)) * (12 * seconds), seconds)


def matroska(avc, seconds):
    """Wrap the IDRs in one-second clusters for repeatable seeking."""
    def element(tag, data):
        if isinstance(data, int):
            data = data.to_bytes(max(1, (data.bit_length() + 7) // 8), 'big')
        return bytes.fromhex(tag) + (0x10000000 | len(data)).to_bytes(4, 'big') + data

    _, sps, pps, *frames = avc.split(b'\0\0\0\1')
    private = (b'\x01' + sps[1:4] + b'\xff\xe1' + len(sps).to_bytes(2, 'big') + sps
               + b'\x01' + len(pps).to_bytes(2, 'big') + pps)
    header = element('1a45dfa3', element('4282', b'matroska') + element('4287', 4) + element('4285', 2))
    info = element('1549a966', element('2ad7b1', 1_000_000) + element('4489', struct.pack('>d', seconds * 1000))
                   + element('4d80', b'test') + element('5741', b'test'))
    video = element('e0', element('b0', 128) + element('ba', 72))
    track = (element('d7', 1) + element('73c5', 1) + element('83', 1) + element('86', b'V_MPEG4/ISO/AVC')
             + element('63a2', private) + element('23e383', 41_666_667) + video)
    tracks = element('1654ae6b', element('ae', track))
    clusters = []
    for second in range(seconds):
        payload = element('e7', second * 1000)
        for i in range(24):
            frame = frames[second * 24 + i]
            payload += element('a3', struct.pack('>BhBI', 0x81, round(i * 1000 / 24), 0x80, len(frame)) + frame)
        clusters.append(element('1f43b675', payload))
    return header + element('18538067', info + tracks + b''.join(clusters))


# Compile a small offline adapter against the actual binary in a private directory.
# No project reference or reimplementation of the production HDR option rules.
PROJECT = '''<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings><NuGetAudit>false</NuGetAudit>
  </PropertyGroup>
  <ItemGroup><Reference Include="Momoka.Core"><HintPath>Momoka.Core.dll</HintPath></Reference></ItemGroup>
</Project>'''
ADAPTER = '''using Momoka.Configuration;
using Momoka.Mpv;
using System.Text.Json;

var result = new Dictionary<string, Dictionary<string, string>>();
var source = new SourceProfile(128, 72, 10, 24, true);
#if BASELINE
if (typeof(HdrOptions).Assembly.GetType("Momoka.Mpv.HdrOutput") is not null)
    throw new InvalidOperationException("Expected a pre-fix Core build");
#endif
foreach (var mode in new[] { "tonemap", "", "passthrough" })
{
    var key = mode == "" ? "auto" : mode;
    var video = new VideoSettings { HdrMode = mode };
#if BASELINE
    result[key] = new(HdrOptions.Build(video, source, true));
#else
    var screen = new HdrDisplay("test", 1, true, true, PeakNits: 1000, WhiteNits: 203);
    var prefs = HdrPreferences.Capture(video);
    var selected = HdrOutput.Decide(prefs, VideoRange.Pq, screen);
    result[key] = new(HdrOptions.Build(video, source, true, selected));
    if (mode == "passthrough")
    {
        result["off"] = new(HdrOptions.TargetOptions(HdrOutput.Decide(prefs, VideoRange.Pq, screen with { Enabled = false })));
        result["hlg"] = new(HdrOptions.TargetOptions(HdrOutput.Decide(prefs, VideoRange.Hlg, screen)));
    }
#endif
}
File.WriteAllText("options.json", JsonSerializer.Serialize(result));
'''


def export_options(work, baseline):
    core = local(ROOT / ('artifacts/hdr/Momoka.Core.dll' if baseline else
                         'src/Momoka.Core/bin/Release/net10.0/Momoka.Core.dll'))
    directory = work / ('baseline' if baseline else 'current')
    directory.mkdir()
    binary = directory / 'Momoka.Core.dll'
    shutil.copyfile(core, binary)
    (directory / 'Probe.csproj').write_text(PROJECT, encoding='utf-8')
    (directory / 'Program.cs').write_text(ADAPTER, encoding='utf-8')
    dotnet = shutil.which('dotnet') or Path.home() / '.dotnet/dotnet.exe'
    build = [dotnet, 'build', '--source', '.', '-p:ImportDirectoryBuildProps=false', '--verbosity', 'quiet']
    if baseline:
        build.append('-p:DefineConstants=BASELINE')
    env = dict(os.environ, DOTNET_CLI_TELEMETRY_OPTOUT='1', DOTNET_NOLOGO='1')
    subprocess.run(build, check=True, cwd=directory, env=env, timeout=90)
    subprocess.run([dotnet, 'bin/Debug/net10.0/Probe.dll'], check=True, cwd=directory, env=env, timeout=15)
    return digest(binary), json.loads((directory / 'options.json').read_text(encoding='utf-8'))


class Event(c.Structure):
    _fields_ = [('id', c.c_int), ('error', c.c_int), ('userdata', c.c_uint64), ('data', c.c_void_p)]


class Log(c.Structure):
    _fields_ = [('prefix', c.c_char_p), ('level', c.c_char_p), ('text', c.c_char_p), ('severity', c.c_int)]


def load_core():
    manifest = local(ROOT / 'assets/mpv-runtime/approved-payload.json')
    entries = {item['path']: item for item in json.loads(manifest.read_text(encoding='utf-8'))['native']}
    lib = local(ROOT / 'libmpv-2.dll')
    vulkan = local(ROOT / 'assets/mpv-runtime/vulkan-1.dll')
    for path in (lib, vulkan):
        verify(path, entries[path.name])
    dependency = c.CDLL(str(vulkan))
    mpv = c.CDLL(str(lib))
    mpv.vulkan = dependency
    p, s = c.c_void_p, c.c_char_p
    signatures = {
        'create': (p,), 'initialize': (c.c_int, p), 'terminate_destroy': (None, p),
        'command': (c.c_int, p, c.POINTER(s)), 'set_option_string': (c.c_int, p, s, s),
        'set_property_string': (c.c_int, p, s, s), 'get_property_string': (p, p, s),
        'free': (None, p), 'wait_event': (c.POINTER(Event), p, c.c_double),
        'request_log_messages': (c.c_int, p, s),
    }
    for name, (result, *args) in signatures.items():
        func = getattr(mpv, 'mpv_' + name)
        func.restype, func.argtypes = result, args
    return mpv, entries[lib.name]


CHAIN = re.compile(r'(?:Initial swap chain configuration|New swap chain configuration received from hint)'
                   r': format: ([A-Z0-9_]+), color space: ([A-Z0-9_]+)\.')


def read_event(event, state):
    if event.id == 2:  # MPV_EVENT_LOG_MESSAGE, keep only the two DXGI enum names
        log = c.cast(event.data, c.POINTER(Log)).contents
        if log.prefix == b'vo/gpu-next/d3d11' and log.severity <= 30:
            if log.text.strip() == b"Failed to query swap chain's output information":
                state['outputQueryUnavailable'] = True
            else:
                state['warnings'] += 1
        elif log.prefix == b'vo/gpu-next/libplacebo':
            match = CHAIN.fullmatch(log.text.decode('utf-8', 'replace').strip())
            if match:
                state['format'], state['space'] = match.groups()
            elif log.severity <= 30:
                state['warnings'] += 1
    elif event.id in (1, 7, 24):  # shutdown, end-file, queue overflow
        raise RuntimeError(f'Playback interrupted (event {event.id})')


def check(code, action):
    if code < 0:
        raise RuntimeError(f'{action} rejected ({code})')


def capture(mpv, version, path, steps):
    handle = mpv.mpv_create()
    if not handle:
        raise RuntimeError('mpv_create failed')
    chain = {'format': None, 'space': None, 'warnings': 0}

    def get(key):
        pointer = mpv.mpv_get_property_string(handle, key.encode())
        if pointer:
            try:
                return c.string_at(pointer).decode()
            finally:
                mpv.mpv_free(pointer)

    def properties(key, fields):
        return {field: get(key + '/' + field) for field in fields.split()}

    def advance():
        # Require continued playback after every change. Drain the log before sampling.
        start = float(get('playback-time') or 0)
        deadline = time.monotonic() + 12
        while time.monotonic() < deadline:
            event = mpv.mpv_wait_event(handle, 0.02).contents
            read_event(event, chain)
            if event.id == 0 and float(get('playback-time') or 0) >= start + 0.35:
                return
        raise RuntimeError('No stable playback after changing output')

    samples = []
    try:
        check(mpv.mpv_request_log_messages(handle, b'v'), 'logging')
        for name, value in (ISOLATION | steps[0][1] | PIPELINE).items():
            check(mpv.mpv_set_option_string(handle, name.encode(), value.encode()), name)
        check(mpv.mpv_initialize(handle), 'init')
        if get('mpv-version') != version:
            raise RuntimeError('Unexpected loaded mpv version')
        args = (c.c_char_p * 3)(b'loadfile', str(path).encode(), None)
        check(mpv.mpv_command(handle, args), 'loadfile')
        for index, (mode, options) in enumerate(steps):
            if index:
                for name, value in options.items():
                    check(mpv.mpv_set_property_string(handle, name.encode(), value.encode()), name)
            advance()
            samples.append({
                'mode': mode, 'seconds': float(get('playback-time')), 'vo': get('current-vo'),
                'composition': get('d3d11-output-mode'), 'swapchain': dict(chain),
                'input': properties('video-params', 'pixelformat gamma primaries colormatrix'),
                'target': properties('video-target-params', 'pixelformat gamma primaries max-luma'),
                'options': {name: get(name) for name in options},
            })
    finally:
        mpv.mpv_terminate_destroy(handle)
    return samples


def matches(sample, source, gamma, options):
    pq = gamma == 'pq'
    target = sample['target']
    expected = 'RGB_FULL_G2084_NONE_P2020' if pq else 'RGB_FULL_G22_NONE_P709'
    return (sample['input'] == {'gamma': source, 'pixelformat': 'yuv420p10', 'primaries': 'bt.2020',
                                'colormatrix': 'bt.2020-ncl'}
            and sample['vo'] == 'gpu-next' and sample['composition'] == 'composition'
            and target['gamma'] == gamma and target['primaries'] == ('bt.2020' if pq else 'bt.709')
            and target['pixelformat'] == 'rgb10a2'
            and sample['swapchain']['format'] == 'R10G10B10A2_UNORM'
            and sample['swapchain']['space'] == expected and sample['swapchain']['warnings'] == 0
            and sample['options'] == options
            and (options.get('target-peak') != '1000' or target['max-luma'] == '1000.000000'))


def run_suite(mpv, version, work, baseline):
    core_hash, options = export_options(work, baseline)
    results = []

    def probe(source, *modes):
        steps = [(mode, options[mode]) for mode in modes]
        samples = capture(mpv, version, OUT / f'{source}.mkv', steps)
        for sample, (mode, applied) in zip(samples, steps, strict=True):
            expected = 'bt.1886' if mode in ('tonemap', 'off') else 'pq'
            if baseline and mode in ('auto', 'passthrough'):
                expected = 'gamma2.2'
            sample['expectedGamma'] = expected
            sample['passed'] = matches(sample, source, expected, applied)
            sample['source'] = source
            sample['start'] = modes[0]
            print('PASS' if sample['passed'] else 'FAIL', source, mode, sample['target']['gamma'],
                  sample['target']['primaries'], sample['swapchain']['space'])
            results.append(sample)

    if baseline:
        for mode in ('tonemap', 'auto', 'passthrough'):
            probe('pq', mode)
    else:
        probe('pq', 'tonemap', 'passthrough', 'off')
        probe('pq', 'auto', 'tonemap', 'auto')
        probe('pq', 'passthrough')
        probe('hlg', 'hlg', 'off')
        options['forced-control'] = {'target-colorspace-hint': 'yes', 'target-colorspace-hint-mode': 'target'}
        probe('pq', 'forced-control')
    return {'coreSha256': core_hash, 'samples': results}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--with-baseline', action='store_true')
    parser.add_argument('--window-fixture', action='store_true', help='Prepare only the dark PQ clip for --probe-composition')
    args = parser.parse_args()
    if os.name != 'nt' or c.sizeof(c.c_void_p) != 8:
        parser.error('Requires Windows x64')
    local(OUT).mkdir(parents=True, exist_ok=True)
    if args.window_fixture:
        path = local(OUT / 'pq-window.mkv')
        data = gradient(FIXTURES['pq'][0], window=True)
        if not path.exists():
            with path.open('xb') as stream:
                stream.write(data)
        if digest(path) != hashlib.sha256(data).hexdigest():
            raise ValueError('Unexpected window test fixture hash')
        print(path.name, digest(path))
        return 0
    mpv, entry = load_core()
    for source, (transfer, sha) in FIXTURES.items():
        path = local(OUT / f'{source}.mkv')
        if not path.exists():
            with path.open('xb') as stream:
                stream.write(gradient(transfer))
        if digest(path) != sha:
            raise ValueError('Unexpected test fixture hash')
    report = {
        'startedUtc': datetime.now(timezone.utc).isoformat(),
        'scope': 'Unattached D3D11 composition. Synthetic display facts. No Windows HDR access. '
                 'Swapchain configuration from libplacebo logs. Physical display unverified.',
        'simulatedDisplay': 'HDR capable, enabled except off, 1000 nits peak, 203 nits white. '
                            'Baseline and forced-control do not consume these facts.',
        'mpv': entry['version'], 'mpvSha256': entry['sha256'], 'pipeline': PIPELINE,
        'fixtureSha256': {name: sha for name, (_, sha) in FIXTURES.items()}, 'runs': {},
    }
    with tempfile.TemporaryDirectory(dir=OUT) as directory:
        for baseline in ([True, False] if args.with_baseline else [False]):
            label = 'baseline' if baseline else 'current'
            report['runs'][label] = run_suite(mpv, entry['version'], Path(directory), baseline)
    report['passed'] = all(s['passed'] for run in report['runs'].values() for s in run['samples'])
    name = 'comparison.json' if args.with_baseline else 'results.json'
    local(OUT / name).write_text(json.dumps(report, indent=2) + '\n', encoding='utf-8')
    return 0 if report['passed'] else 1


if __name__ == '__main__':
    raise SystemExit(main())
