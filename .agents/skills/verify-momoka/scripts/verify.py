"""Run one allowlisted native Momoka journey. Requires Windows, Python 3.11+ and WinApp CLI."""

import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import time
import uuid


ROOT = Path(__file__).resolve().parents[4]
# 探针与自检只存在于带探针验证件；上架发布件（artifacts/publish/win-x64）已剥离探针。
BIN = ROOT / 'artifacts/probe-publish/win-x64'
EXE = BIN / 'Momoka.exe'
ARGS = ['--probe-shell', 'inspect', '--screen=-2']
CASES = {
    'collections': ('InspectLibraryCollections', '合集移除与权限', 'collections'),
    'extras': ('InspectDetailExtras', '详情花絮特典验证', 'detail-extras'),
    'music': ('InspectMusicPaging', '音乐墙分页与重试', 'music-paging'),
}


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


def command(*args, timeout=30):
    return subprocess.run(args, cwd=ROOT, capture_output=True, text=True, encoding='utf-8',
                          errors='replace', check=True, timeout=timeout).stdout.strip()


def digest(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def doctor():
    require(os.name == 'nt' and EXE.is_file() and EXE.resolve() == EXE,
            f'请先运行 tools/publish.ps1 -WithProbes 生成带探针验证件 {EXE}')
    version = command('winapp', '--version')
    require(tuple(map(int, version.split('.')[:2])) >= (0, 7), '需要 WinApp CLI 0.7+')
    # Reuse the repository predicates. prove.ps1 -Doctor itself creates a plan directory.
    check = r'''
        $ErrorActionPreference = 'Stop'
        . ./tools/proof-common.ps1
        if (Get-Process -Name Momoka -ErrorAction SilentlyContinue) { exit 2 }
        $who = [Environment]::UserDomainName + '\' + [Environment]::UserName
        if (!(Test-ProofDesktopLock $who).Ok) { exit 3 }
        if (!(Compare-ProofFreshness './SHELL_ASSEMBLY' $PWD.Path).Ok) { exit 4 }
    '''.replace('SHELL_ASSEMBLY', (BIN / 'Momoka.dll').relative_to(ROOT).as_posix())
    try:
        command('powershell.exe', '-NoProfile', '-NonInteractive', '-Command', check)
    except subprocess.CalledProcessError as error:
        reasons = {2: '已有 Momoka 进程', 3: '桌面锁被占用', 4: '本树 Shell 早于源码，请重新构建'}
        raise RuntimeError(reasons.get(error.returncode, '无法核对构建或桌面锁')) from error
    return dict(commit=command('git', 'rev-parse', 'HEAD'),
                changes=command('git', '--no-optional-locks', 'status', '--short'),
                winapp=version, executable=str(EXE), arguments=ARGS,
                sha256={name: digest(BIN / name)
                        for name in ('Momoka.exe', 'Momoka.dll', 'Momoka.Core.dll')})


def read_json(path):
    return json.loads(path.read_text(encoding='utf-8-sig'))


def check_receipt(feature, rows):
    if feature == 'music':
        families = {'Albums': 'MusicAlbum', 'Artists': 'MusicArtist', 'Playlists': 'Playlist'}
        expected = {(name, n, w) for name in families for n in (81, 160) for w in (600, 760, 1280)}
        for row in rows:
            key = (row['section'], row['total'], row['width'])
            require(key in expected, f'重复或意外分页 {key}')
            expected.remove(key)
            name, total, _ = key
            retry = key == ('Playlists', 160, 760)
            require(row['rows'] == total and row['lastId'] == f'music-paging-{families[name]}-{total - 1}'
                    and row['retry'] is retry and row['offsetRequests'] == ([0, 80, 80] if retry else [0, 80]),
                    f'分页尾项或重试次数不符 {key}')
        require(not expected, f'缺少分页 {expected}')
        return
    for kind in ('Emby', 'Jellyfin'):
        if feature == 'collections':
            row, = [r for r in rows if r['Product'] == kind]
            route = 'POST /media/emby/Collections/set/Items/Delete' if kind == 'Emby' else 'DELETE /media/Collections/set/Items'
            require(len(rows) == 2 and row['Writes'] == [route + '?Ids=collection-first']
                    and row['Reads'] >= 2 and row['RemainingMembers'] == ['collection-second']
                    and row['MediaCount'] == 2 and row['Plays'] == 0, f'{kind} 移除关系回执异常')
        else:
            group = [r for r in rows if r['Kind'] == kind]
            require(len(rows) == 6 and len(group) == 3 and all(
                r['RealNetwork'] == r['RealPlayback'] == 0 for r in group), f'{kind} 花絮边界异常')
            for width in (1280, 760):
                choice, = [r for r in group if r.get('Width') == width]
                require(choice['StartTicks'] == 0 and choice['ExactStart'] is True
                        and choice['Options'] == ['幕后制作 · 幕后花絮', '删减片段 · 删减片段']
                        and not choice['ParentPassed'] and not choice['QueuePassed'], '花絮选择或起点异常')
            outcome, = [r for r in group if 'Width' not in r]
            require(outcome['PlaybackCalls'] == 2 and all(outcome[k] is True for k in (
                'EmptyHidden', 'Restored', 'RetryRecovered', 'StaleRejected', 'LateRejected')), '花絮恢复异常')


def verify_files(logs, feature, pid):
    _, label, prefix = CASES[feature]
    report = read_json(logs / 'shell-probe.json')
    require(len(report) == 1 and report[0]['Name'] == label and report[0]['Passed'] is True,
            f'必须恰好通过「{label}」，请查看 shell-probe.json')
    require((logs / 'shell-probe-ready.txt').read_text() == str(pid), '就绪 PID 不符')
    require(any(re.search(r'主窗口开在第 \d+ 块屏幕（共 \d+ 块，主屏）', p.read_text(encoding='utf-8-sig'))
                for p in logs.glob('app-*.log')), '缺少主屏日志')
    check_receipt(feature, read_json(logs / f'{prefix}-receipt.json'))
    names = {
        'collections': [f'collections-{k}-{s}' for k in ('Emby', 'Jellyfin')
                        for s in ('1100-menu', '760-menu', 'denied', 'removed')],
        'music': ['music-paging-Albums-160-1280', 'music-paging-Artists-81-600', 'music-paging-Playlists-160-760'],
        'extras': [f'detail-extras-{s}' for k in ('Emby', 'Jellyfin') for s in
                   (f'{k}-1280', f'{k}-760', f'menu-{k}-1280', f'menu-{k}-760', f'failed-{k}', f'empty-{k}')]
                  + [f'detail-extras-empty-episode-{mode}-{w}' for mode in (True, False) for w in (1280, 760)],
    }[feature]
    for name in names:
        path = logs / f'{name}-screen.png'
        with path.open('rb') as image:
            require(image.read(8) == b'\x89PNG\r\n\x1a\n' and path.stat().st_size > 1024, f'截图异常 {path}')
    return len(names)


def run_dir(base, before, pid):
    candidates = [p for p in base.glob(f'shell-probe-*-{pid}') if p not in before]
    if not candidates:
        return None
    require(len(candidates) == 1, '无法唯一确定新目录')
    path = candidates[0]
    require(re.fullmatch(rf'shell-probe-\d{{8}}-\d{{9}}-{pid}', path.name)
            and path.resolve() == path and path.is_dir(), '拒绝不明目录或重解析路径')
    return path


def archive(base, before, output, pid):
    run = run_dir(base, before, pid)
    require(run is not None, '找不到本次检查目录')
    logs = run / 'logs'
    require(logs.resolve() == logs and all(p.is_file() and p.resolve() == p for p in logs.iterdir()),
            '日志目录含未知条目，保留现场')
    shutil.copytree(logs, output / 'logs')
    require((output / 'logs/shell-probe-ready.txt').read_text() == str(pid), '未确认目录归属，保留现场')
    for name in ('fixtures', 'cache', 'screenshots'):
        child = run / name
        if child.exists():
            require(child.resolve() == child and child.is_dir(), f'拒绝清理 {child}')
            shutil.rmtree(child)
            require(not child.exists(), f'临时数据仍存在 {child}')


def drive(feature, facts, output):
    selector = CASES[feature][0]
    base = Path(os.environ['LOCALAPPDATA']) / 'Momoka/logs'
    require(base.resolve() == base, '请核对本机日志目录')
    before = set(base.glob('shell-probe-*'))
    env = dict(os.environ, WINAPP_UI_WORKFLOW_ID=uuid.uuid4().hex)
    if (Path.home() / '.dotnet/dotnet.exe').is_file():
        env.setdefault('DOTNET_ROOT', str(Path.home() / '.dotnet'))
    process = subprocess.Popen([EXE, *ARGS], cwd=BIN, env=env)
    facts.update(pid=process.pid, selector=selector, actions=[])
    hwnd = None

    def ui(*args):
        result = subprocess.run(['winapp', 'ui', *args, '--json'], env=env, text=True,
                                encoding='utf-8', capture_output=True, timeout=40, check=True)
        return json.loads(result.stdout)

    def button(target):
        require(process.poll() is None, '检查台提前退出')
        result = ui('wait-for', target, '--type', 'Button', '-w', hwnd, '-t', '15000')
        element = result['element']
        require(result['found'] and element['automationId'] == target and element['isEnabled']
                and element['isInvokable'], f'无法定位可用控件 {target}')
        return element

    def invoke(target):
        element = button(target)
        windows = ui('list-windows', '-a', str(process.pid))
        require(process.poll() is None and any(str(w['hwnd']) == hwnd and w['processId'] == process.pid
                and w['className'] == 'MomokaHost' for w in windows), '窗口归属已变')
        if target != 'InspectDone':
            require(not report.exists(), '操作前已有检查结果，拒绝混用')
        action = dict(control=element, time=time.time())
        facts['actions'].append(action)
        result = action['result'] = ui('invoke', target, '--action', 'invoke', '-w', hwnd)
        require(str(result['hwnd']) == hwnd and result['performedAction'] == 'invoke', 'UIA 调用失败')

    def wait_until(probe, seconds):
        deadline = time.monotonic() + seconds
        while process.poll() is None and time.monotonic() < deadline:
            value = probe()
            if value:
                return value
            time.sleep(0.2)
        raise RuntimeError(f'等待 {selector} 超时或进程提前退出 {process.poll()}')

    try:
        run = wait_until(lambda: run_dir(base, before, process.pid), 30)
        facts['source'] = str(run)
        ready = run / 'logs/shell-probe-ready.txt'
        wait_until(lambda: ready.is_file() and ready.read_text() == str(process.pid), 30)
        host, = [w for w in ui('list-windows', '-a', str(process.pid))
                 if w['processId'] == process.pid and w['className'] == 'MomokaHost' and w['hwnd']]
        hwnd = facts['hwnd'] = str(host['hwnd'])
        report = run / 'logs/shell-probe.json'
        facts['ready'] = button('InspectDone')
        invoke(selector)
        wait_until(lambda: report.is_file() and report.stat().st_size, 200)
    finally:
        try:
            if hwnd and process.poll() is None:
                invoke('InspectDone')
                process.wait(timeout=15)
        finally:
            if process.poll() is None:
                facts['forcedStop'] = True
                process.terminate()  # Popen holds the original Windows process handle.
                process.wait(timeout=10)
            facts['exit'] = process.returncode
            try:
                subprocess.run(['winapp', 'ui', 'yield'], env=env, check=True, timeout=15)
            finally:
                archive(base, before, output, process.pid)
                facts['cleaned'] = True
    require(facts.get('cleaned') and process.returncode == 0, f'检查退出 {process.returncode}，请检查本轮日志')
    facts['screenshots'] = verify_files(output / 'logs', feature, process.pid)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('feature', choices=['doctor', *CASES])
    feature = parser.parse_args().feature
    try:
        facts = doctor()
        if feature == 'doctor':
            print(json.dumps(facts, indent=2, ensure_ascii=False))
            return
        output = ROOT / 'artifacts/verify-momoka' / (time.strftime('%Y%m%d-%H%M%S-') + feature + '-' + uuid.uuid4().hex[:8])
        output.mkdir(parents=True)
        print(output, flush=True)
        facts.update(feature=feature, verified=False)
        try:
            drive(feature, facts, output)
            facts['verified'] = True
        except Exception as error:
            facts['error'] = str(error)
            raise
        finally:
            (output / 'run.json').write_text(json.dumps(facts, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
        print(f"已核对 {feature} 回执及 {facts['screenshots']} 张截图文件，请逐张检查画面。")
    except (OSError, RuntimeError, ValueError, KeyError, subprocess.SubprocessError) as error:
        raise SystemExit(str(error)) from error


if __name__ == '__main__':
    main()
