import argparse
import csv
from datetime import datetime
import json
import fcntl
import os
from pathlib import Path
import pwd
import select
import shutil
import signal
import sqlite3
import subprocess
import sys
import tempfile
import time

REPO = Path(__file__).resolve().parents[2]
APP = REPO / 'bin/Debug/net10.0/MeowChan'
ANCESTOR = REPO.parent / 'acc-r16/perf'
CLI = argparse.ArgumentParser(description='Sample an isolated MeowChan test run on Linux.')
CLI.add_argument('run')
CLI.add_argument('duration', type=int)
CLI.add_argument('--root', type=Path, required=True, help='Evidence directory under acc-r16/perf with a synthetic seed/')
CLI.add_argument('--settings', default='{}')
CLI.add_argument('--mode', choices=['tray', 'visible', 'gallery', 'query'], default='tray')
CLI.add_argument('--warm-db', type=Path)
CLI.add_argument('--verify-each-image', action='store_true')
CLI.add_argument('--gallery-tray', action='store_true')
CLI.add_argument('--gallery-close-tray', action='store_true')
CLI.add_argument('--show-perf', action='store_true')
CLI.add_argument('--old-profile', action='store_true')
CLI.add_argument('--bootstrap-receipt', action='store_true')
CLI.add_argument('--completed-receipt-fixture', action='store_true')
CLI.add_argument('--bundled-workers', action='store_true')
CLI.add_argument('--watch-count', type=int, default=0)
CLI.add_argument('--inner', action='store_true', help=argparse.SUPPRESS)
CLI.add_argument('--interval', type=int, default=60)
CLI.add_argument('--tray-at', type=int, default=60)
CLI.add_argument('--binary', type=Path, default=APP)
CLI.add_argument('--idle-page', choices=['downloads', 'media'])
CLI.add_argument('--synthetic-corpus', action='store_true',
                 help='Use root/corpus as the read-only media directory shared by the runs')
args = CLI.parse_args()
ROOT = args.root.resolve(strict=True)
if not ROOT.is_relative_to(ANCESTOR) or ROOT == ANCESTOR:
    CLI.error(f'--root must be a directory below {ANCESTOR}')
APP = args.binary.resolve(strict=True)
allowed = [REPO / f'bin/{configuration}/net10.0/MeowChan' for configuration in ('Debug', 'Release')]
for pattern in ('dogfood-int-r50b-*', 'dogfood-int-r22-*', 'dogfood-int-r16-*', 'dogfood-int-r13pre-*'):
    allowed.extend(path / 'MeowChan' for path in REPO.parent.parent.glob(pattern))
if APP not in allowed or not os.access(APP, os.X_OK):
    CLI.error(f'unsupported executable: {APP}')
if args.mode == 'gallery':
    args.duration = max(args.duration, 240)
if not args.run or not args.run.isascii() or not all(c.isalnum() or c in '-_' for c in args.run):
    CLI.error('run must contain only ASCII letters, digits, hyphens or underscores')
if args.duration <= 0 or args.interval < 5 or args.tray_at < 0:
    CLI.error('duration must be positive, interval at least 5, and tray-at non-negative')
if args.idle_page and (args.mode != 'visible' or args.show_perf):
    CLI.error('--idle-page requires --mode visible and no --show-perf')
out = ROOT / args.run
profile = out / 'profile'
ownership_path = ANCESTOR / '.meowperf-real-pids.json'


def proc_stat(pid):
    return Path(f'/proc/{pid}/stat').read_text().rsplit(')', 1)[1].split()


def live_owned(known):
    live = []
    for pid, start_ticks in known.items():
        try:
            stat = proc_stat(pid)
            if stat[0] not in ('Z', 'X') and int(stat[19]) == start_ticks:
                live.append(int(pid))
        except FileNotFoundError:
            pass
    return sorted(live)


def record_owned(known):
    temp = ownership_path.with_suffix('.tmp')
    temp.write_text(json.dumps(known), encoding='utf-8')
    temp.replace(ownership_path)


def load1():
    return float(Path('/proc/loadavg').read_text().split()[0])


def run_idle_in_xvfb(command, extra_env):
    from _helpers import build_isolated_env, configure_xvfb_app_environment

    processes = []
    with tempfile.TemporaryDirectory(prefix='mcperf-', dir='/tmp') as tmp, (out / 'desktop.log').open('w') as log:
        workdir = Path(tmp)
        env = build_isolated_env(workdir, profile=profile, extra=extra_env)
        configure_xvfb_app_environment(env)

        def launch(argv, **kwargs):
            process = subprocess.Popen(argv, env=env, stderr=log, **kwargs)
            processes.append(process)
            return process

        def read_ready(stream):
            if not select.select([stream], [], [], 10)[0] or not (value := stream.readline().strip()):
                raise RuntimeError('Private desktop service failed to start')
            return value

        try:
            read_fd, write_fd = os.pipe()
            with os.fdopen(read_fd) as display:
                try:
                    launch(['Xvfb', '-displayfd', str(write_fd), '-screen', '0', '1414x900x24', '-nolisten', 'tcp'],
                           pass_fds=(write_fd,), stdout=log)
                finally:
                    os.close(write_fd)
                env['DISPLAY'] = ':' + read_ready(display)
            bus = launch(['dbus-daemon', '--nofork', '--print-address=1', '--config-file=' + str(workdir / 'bus.conf')],
                         stdout=subprocess.PIPE, text=True)
            env['DBUS_SESSION_BUS_ADDRESS'] = read_ready(bus.stdout)
            launch(['openbox'], stdout=log)
            sample = launch(command, stdout=log)
            returncode = sample.wait(timeout=args.duration + 730)
            timed_out = False
        except subprocess.TimeoutExpired:
            returncode, timed_out = 124, True
        finally:
            for process in reversed(processes):
                if process.poll() is not None:
                    continue
                process.terminate()
                try:
                    process.wait(timeout=5)
                except subprocess.TimeoutExpired:
                    process.kill()
                    process.wait(timeout=3)
        return {'returncode': returncode, 'timed_out': timed_out,
                'cleanup_proven': all(process.poll() is not None for process in processes)}


if not args.inner:
    lock = (ANCESTOR / '.meowperf-real.lock').open('a')
    fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
    sys.path.insert(0, str(REPO / 'scripts/acceptance'))
    sys.dont_write_bytecode = True
    from _helpers import run_in_private_xvfb

    previous = json.loads(ownership_path.read_text()) if ownership_path.exists() else {}
    if live_owned(previous):
        raise RuntimeError(f'previous measurement PIDs still alive: {live_owned(previous)}')
    seed = ROOT / 'seed'
    if seed.is_symlink() or any(path.is_symlink() for path in seed.rglob('*')):
        CLI.error('seed must be a local test fixture without symbolic links')
    corpus = ROOT / 'corpus'
    if args.synthetic_corpus and (not corpus.is_dir() or corpus.is_symlink()
                                  or any(path.is_symlink() for path in corpus.rglob('*'))):
        CLI.error('corpus must be a local test fixture without symbolic links')
    out.mkdir()
    (out / 'preflight.json').write_text(json.dumps({
        'binary': str(APP), 'previous_owned': previous, 'previous_live': [],
        'invocation': sys.argv[1:],
    }, indent=2))
    shutil.copytree(seed, profile)
    if args.warm_db:
        warm = args.warm_db.resolve(strict=True)
        assert warm.is_relative_to(ROOT) and warm.name == 'media-phash.db'
        shutil.copy2(warm, profile / warm.name)
    (out / 'downloads').mkdir()
    if args.watch_count or args.bundled_workers:
        urls = [f'https://boards.4chan.org/g/thread/{90001000 + i}' for i in range(args.watch_count)]
        if args.bundled_workers:
            urls.extend(['https://boards.4chan.org/g/thread/90000001',
                         'https://8kun.top/tech/res/90000002.html',
                         'https://lainchan.org/λ/res/90000003.html'])
        (profile / 'saved_urls.json').write_text(json.dumps({
            'SchemaVersion': 1, 'ThreadUrls': urls, 'DiscoveredThreadUrls': [], 'BoardUrls': [],
            'SuppressedThreadUrls': [], 'DownloadDirectories': {},
        }))
    settings_path = profile / 'settings.json'
    settings = json.loads(settings_path.read_text())
    if args.old_profile:
        from upgrade_113_runner import (
            write_indented_v4_media, write_settings_from_template,
            write_v113_archive_db, write_v113_saved_urls, write_v113_work_state,
        )
        download = out / 'downloads'
        write_settings_from_template(profile, 'v113-settings.json', download)
        write_v113_saved_urls(profile, download)
        thread_folder, media_file, _ = write_indented_v4_media(download)
        write_v113_work_state(profile, download, media_file)
        write_v113_archive_db(profile, thread_folder)
        (profile / 'folder-sources.db').unlink()
        settings = json.loads(settings_path.read_text())
        settings.update(Language='en', WorkspaceMode='Advanced', StatusPageSegment='statistics')
        if args.bootstrap_receipt:
            from upgrade_113_runner import linux_download_volume_identity
            volume = linux_download_volume_identity(download)
            settings['DownloadRootBinding'] = {'Path': str(download), 'Volume': volume}
            with sqlite3.connect(profile / 'work-state.sqlite') as db:
                db.execute("update work_resources set payload=json_set(payload,'$.intent',2)")
                db.execute("update work_media set payload=json_set(payload,'$.httpStatus',NULL)")
            if args.completed_receipt_fixture:
                (profile / 'saved_urls.json').unlink()
    settings.update(json.loads(args.settings))
    if args.show_perf:
        settings['StatusPageSegment'] = 'performance'
    if args.idle_page:
        settings['CloseToTray'] = False
        settings['LastWorkspacePage'] = args.idle_page
    settings['DownloadPath'] = str(corpus if args.synthetic_corpus else out / 'downloads')
    settings_path.write_text(json.dumps(settings, indent=2))
    clean_env = {key: value for key, value in os.environ.items()
                 if not key.startswith(('MEOWCHAN_', 'OCHAN_'))}
    os.environ.clear()
    os.environ.update(clean_env)
    inner = [sys.executable, __file__, *sys.argv[1:], '--inner']
    environment = {
        'DOTNET_ROOT': '/usr/share/dotnet',
        'MEOWCHAN_PERF_MINUTES': '1',
        'MEOWCHAN_PERF_MINUTES_FILE': str(out / 'app-minutes.tsv'),
        'MEOWCHAN_PERF_MINUTES_INTERVAL_S': str(args.interval),
    }
    if args.idle_page:
        result = run_idle_in_xvfb(inner, environment)
    else:
        result = run_in_private_xvfb(
            ['/usr/bin/python3', str(REPO / 'scripts/with-fake-tray-host.py'), '--', *inner],
            timeout_s=args.duration + 600 + 120, profile=profile, log_path=out / 'desktop.log', extra_env=environment)
        result.pop('output')
    (out / 'harness.json').write_text(json.dumps(result, indent=2))
    known = json.loads(ownership_path.read_text()) if ownership_path.exists() else {}
    after = live_owned(known)
    (out / 'after.json').write_text(json.dumps({'live_owned_pids': after, 'load1': load1()}))
    sys.exit(0 if result['returncode'] == 0 and result['cleanup_proven'] and not after else 1)

assert os.environ['MEOWCHAN_DESKTOP_SMOKE_XVFB'] == '1'
assert os.environ['MEOWCHAN_PROFILE'] == str(profile)
assert os.environ['DISPLAY'].startswith(':')
HZ = os.sysconf('SC_CLK_TCK')
events = (out / 'events.tsv').open('w', buffering=1)
print('uptime_s\tevent\tdetail', file=events)
def event(name, detail=''):
    print(f'{time.monotonic()-started:.3f}\t{name}\t{detail}', file=events)
def cli(*command, check=True):
    result = subprocess.run(command, capture_output=True, text=True, timeout=7, check=False)
    if check and result.returncode:
        raise RuntimeError(f'{command!r}: rc={result.returncode}: {result.stderr.strip()}')
    return result.stdout.strip()
def tray(command):
    return cli('gdbus', 'call', '--session', '--dest', 'org.meowchan.TraySmoke',
               '--object-path', '/StatusNotifierWatcher',
               '--method', 'org.meowchan.TraySmoke.Control', command)
def tray_menu():
    return cli('gdbus', 'call', '--session', '--dest', 'org.meowchan.TraySmoke',
               '--object-path', '/StatusNotifierWatcher',
               '--method', 'org.meowchan.TraySmoke.MenuEntries')
def window(pid, title=True):
    for line in cli('xdotool', 'search', '--onlyvisible', '--pid', str(pid), check=False).splitlines():
        if line.isdigit():
            if not title:
                return line
            name = cli('xdotool', 'getwindowname', line, check=False)
            if name == 'MeowChan' or name.endswith(' – MeowChan'):
                return line
    return None
def shot(name):
    subprocess.run(['import', '-window', 'root', str(out / (name + '.png'))],
                   check=True, timeout=10)
def colorful(region):
    raw = subprocess.check_output(['import', '-window', 'root', '-crop', region,
                                   '-depth', '8', 'rgb:-'], timeout=10)
    colors = zip(raw[0::3], raw[1::3], raw[2::3])
    return sum(max(pixel) - min(pixel) > 85 for pixel in colors) >= len(raw) / 9

def wait_color(region, expected):
    until = time.monotonic() + 40
    while time.monotonic() < until:
        if colorful(region) == expected:
            return
        time.sleep(0.65)
    raise RuntimeError(f'Xvfb did not reach expected color={expected} for {region}')

def photo_palette(number):
    from PIL import Image
    with Image.open(ROOT / 'media' / f'{number:03d}.png') as source:
        small = source.convert('RGB').resize((192, 192), resample=Image.Resampling.NEAREST)
        return {bytes(pixel) for pixel in small.get_flattened_data()}

def wait_photo(palette, expected):
    until = time.monotonic() + 14
    while time.monotonic() < until:
        raw = subprocess.check_output(['import', '-window', 'root', '-crop', '110x150+620+340',
                                       '-depth', '8', 'rgb:-'], timeout=10)
        pixels = len(raw) // 3
        matched = sum(raw[i:i + 3] in palette for i in range(0, len(raw), 3))
        if pixels and matched >= pixels * .7:
            event('photo_confirmed', f'{expected:03d} {matched/pixels:.3f}')
            return
        time.sleep(0.35)
    shot(f'photo-{expected:03d}-timeout')
    raise RuntimeError(f'Photo {expected:03d} did not become visible')

def read_fields(path):
    return dict((key, value.strip().split()[0])
                for line in path.read_text().splitlines() if ':' in line
                for key, value in [line.split(':', 1)] if value.strip())
def descendants(pid):
    remaining = [pid]
    while remaining:
        current = remaining.pop()
        yield current
        for task in (Path('/proc') / str(current) / 'task').glob('*/children'):
            try:
                remaining.extend(map(int, task.read_text().split()))
            except OSError:
                continue
def read_process(pid):
    proc = Path('/proc') / str(pid)
    stat = proc_stat(pid)
    info = read_fields(proc / 'status')
    io = read_fields(proc / 'io')
    try:
        mem = read_fields(proc / 'smaps_rollup')
    except OSError:
        mem = {}
    return [int(stat[19]), (int(stat[11]) + int(stat[12])) / HZ,
            *[info.get(key, '') for key in ('VmRSS', 'VmHWM', 'RssAnon', 'RssFile', 'Threads')],
            mem.get('Pss', ''), mem.get('Private_Dirty', ''), io['read_bytes'], io['rchar'],
            info.get('VmSwap', ''), mem.get('SwapPss', ''), info.get('RssShmem', '')]
def process_name(pid):
    try:
        return Path(os.readlink(f'/proc/{pid}/exe')).name
    except OSError:
        return ''

def terminate_owned(app, known):
    owned = dict(known)
    if app.poll() is None:
        for pid in descendants(app.pid):
            try:
                owned.setdefault(pid, int(proc_stat(pid)[19]))
            except FileNotFoundError:
                pass
    record_owned(owned)
    pidfds = {}
    for pid in live_owned(owned):
        try:
            fd = os.pidfd_open(pid)
        except ProcessLookupError:
            continue
        if live_owned({pid: owned[pid]}):
            pidfds[pid] = fd
        else:
            os.close(fd)
    try:
        for sig, timeout in ((signal.SIGTERM, 5), (signal.SIGKILL, 3)):
            for pid, fd in pidfds.items():
                try:
                    signal.pidfd_send_signal(fd, sig)
                    event('cleanup_signal', f'{pid} {sig.name}')
                except ProcessLookupError:
                    pass
            until = time.monotonic() + timeout
            while time.monotonic() < until:
                app.poll()
                if not live_owned(owned) and app.poll() is not None:
                    event('cleanup_proven', sorted(owned))
                    return
                time.sleep(0.1)
        raise RuntimeError(f'Owned processes did not exit: {sorted(pidfds)}')
    finally:
        for fd in pidfds.values():
            os.close(fd)


with (out / 'host-gates.tsv').open('w', buffering=1) as gates:
    print('time_iso\twait_s\tload_1m', file=gates)
    gate_started = time.monotonic()
    while True:
        waited = time.monotonic() - gate_started
        gate_load = load1()
        print(datetime.now().astimezone().isoformat(timespec='seconds'),
              f'{waited:.1f}', gate_load, sep='\t', file=gates)
        if gate_load <= 6 or waited >= 600:
            break
        time.sleep(min(10, 600 - waited))
started = time.monotonic()
event('pre_exec_load', gate_load)
if gate_load > 6:
    event('pre_exec_load_exception', 'load above 6 after 600 seconds')
previous = json.loads(ownership_path.read_text()) if ownership_path.exists() else {}
if live_owned(previous):
    raise RuntimeError(f'previous measurement PIDs still alive: {live_owned(previous)}')
event('pre_exec_no_owned_pids')
with (out / 'app.log').open('w') as log:
    runtime = str(Path(os.environ['XDG_RUNTIME_DIR']).parent)
    desktop = Path(pwd.getpwuid(os.getuid()).pw_dir) / 'Desktop'
    hide_desktop = ['--tmpfs', str(desktop)] if desktop.is_dir() else []
    app = subprocess.Popen(['bwrap', '--die-with-parent', '--unshare-net', '--ro-bind', '/', '/',
                            '--dev-bind', '/dev', '/dev', '--bind', str(out), str(out),
                            '--bind', runtime, runtime, *hide_desktop,
                            str(APP), '--profile', str(profile), '--accept-bundled-plugins'],
                           cwd=out, stdout=log, stderr=subprocess.STDOUT)
    known_workers = {}
    known_app = {}
    try:
        known_app[app.pid] = int(proc_stat(app.pid)[19])
        record_owned(known_app)
        event('launch', str(app.pid))
        app_pid = None
        main_window = None
        hidden = False
        recovered = False
        next_sample = 0
        gallery_stage = 0
        query_complete = False
        perf_open = False
        idle_started = None
        last_hash_count = None
        hash_path = None
        log_tail = ''
        platform_reported = False
        idle_page_promoted = False
        shell_ready = False
        with (out / 'proc.tsv').open('w', buffering=1) as counter, (out / 'app.log').open(errors='replace') as app_log:
            writer = csv.writer(counter, delimiter='\t')
            writer.writerow(['uptime_s', 'phase', 'role', 'pid', 'start_ticks', 'cpu_s', 'rss_kib',
                             'hwm_kib', 'anon_kib', 'file_kib', 'threads', 'pss_kib',
                             'private_dirty_kib', 'read_bytes', 'rchar', 'swap_kib', 'swap_pss_kib', 'shmem_kib'])
            while True:
                age = time.monotonic() - started
                if args.idle_page:
                    if idle_started is None and age > 120:
                        raise RuntimeError('No idle-page start within 120 seconds')
                    if idle_started is not None and age > idle_started + args.duration + 1:
                        break
                elif age > args.duration + 0.9:
                    break
                if app.poll() is not None:
                    raise RuntimeError(f'app exited rc={app.returncode}, age={age:.2f}s')
                new_log = log_tail + app_log.read()
                for failure in ('Desktop startup failed.', 'Failed to restore the desktop session.'):
                    if failure in new_log:
                        event('startup_failed', failure)
                        raise RuntimeError(failure)
                platform_reported |= 'Platform MeowChan' in new_log
                shell_ready |= 'shell-session-ready' in new_log
                if args.idle_page:
                    idle_page_promoted |= f'live-promoted:{args.idle_page} at ' in new_log
                log_tail = new_log[-80:]
                children = set(descendants(app.pid))
                eligible = [pid for pid in children if process_name(pid) == 'MeowChan']
                if len(eligible) > 1:
                    raise RuntimeError(f'Multiple MeowChan processes in own run: {eligible}')
                if len(eligible) == 1 and app_pid is None:
                    app_pid = eligible[0]
                    known_app[app_pid] = read_process(app_pid)[0]
                    record_owned(known_app | known_workers)
                    event('app_pid', str(app_pid))
                if hash_path is None:
                    for directory in (profile, out / 'profile.1.2.0/profile'):
                        candidate = directory / 'media-phash.db'
                        if candidate.is_file():
                            hash_path = candidate
                            event('phash_db_seen', str(hash_path))
                            break
                if age >= next_sample:
                    event('host_sample', f'load1={load1()}')
                    if hash_path is not None:
                        try:
                            with sqlite3.connect(hash_path.as_uri() + '?mode=ro', uri=True, timeout=0.1) as db:
                                hash_count = db.execute('select count(*) from photo_hashes').fetchone()[0]
                            if hash_count != last_hash_count:
                                last_hash_count = hash_count
                                event('phash_rows', str(hash_count))
                        except sqlite3.Error:
                            pass
                    for pid in sorted(children):
                        name = process_name(pid)
                        if pid != app_pid and name not in ('MeowChan.PluginWorker', 'MeowChan.PluginCompiler'):
                            continue
                        try:
                            data = read_process(pid)
                        except (OSError, KeyError):
                            continue
                        role = 'app' if pid == app_pid else name.removeprefix('MeowChan.').lower()
                        if role != 'app' and pid not in known_workers:
                            known_workers[pid] = data[0]
                            record_owned(known_app | known_workers)
                            event('child', f'{role} {pid} start_ticks={data[0]}')
                        phase = 'tray' if hidden else 'gallery' if gallery_stage == 2 else 'visible' if main_window else 'startup'
                        if idle_started is not None:
                            phase = args.idle_page
                        writer.writerow([f'{age:.3f}', phase, role, pid, *data])
                    seconds = 5 if age < 119 or gallery_stage == 2 else 30
                    if idle_started is not None:
                        next_sample = idle_started + ((age - idle_started) // seconds + 1) * seconds
                    else:
                        next_sample = (int(age) // seconds + 1) * seconds
                if app_pid is not None and main_window is None:
                    main_window = window(app_pid)
                    if main_window:
                        name = cli('xdotool', 'getwindowname', main_window)
                        event('first_main_window', f'{main_window} {name}')
                if not recovered and app_pid and main_window:
                    for manifest in (profile / 'profile.json', out / 'profile.1.2.0/profile/profile.json'):
                        try:
                            ready = json.loads(manifest.read_text()).get('state') == 'ready'
                        except (OSError, ValueError):
                            continue
                        if ready and platform_reported:
                            recovered = True
                            event('profile_ready', str(manifest))
                            break
                if args.idle_page and recovered and shell_ready and idle_page_promoted and idle_started is None:
                    current_window = window(app_pid)
                    if not current_window:
                        continue
                    cli('xdotool', 'windowactivate', '--sync', current_window)
                    cli('xdotool', 'mousemove', '2', '2')
                    shot(f'{args.idle_page}-idle-start')
                    idle_started = time.monotonic() - started
                    next_sample = idle_started
                    event('idle_page', args.idle_page)
                if args.show_perf and age >= 25 and not perf_open and recovered:
                    target = window(app_pid)
                    cli('xdotool', 'windowactivate', '--sync', target)
                    cli('xdotool', 'key', 'ctrl+shift+s')
                    time.sleep(3)
                    shot('performance-visible')
                    perf_open = True
                    event('performance_visible')
                tray_at = 240 if args.gallery_tray else 145 if args.show_perf else args.tray_at
                if (args.mode == 'tray' or args.gallery_tray and gallery_stage == 3) and age >= tray_at and not hidden and main_window:
                    event('tray_menu', tray_menu())
                    shot('main-before-tray')
                    target = window(app_pid)
                    if not target:
                        raise RuntimeError('No current MeowChan main window')
                    event('action_window', target)
                    cli('xdotool', 'windowactivate', '--sync', target)
                    if args.gallery_tray and not args.gallery_close_tray:
                        cli('xdotool', 'windowminimize', target)
                    else:
                        cli('xdotool', 'key', 'alt+F4')
                    deadline = time.monotonic() + 10
                    while time.monotonic() < deadline and window(app_pid, title=False):
                        time.sleep(0.2)
                    if window(app_pid, title=False):
                        all_visible = cli('xdotool', 'search', '--onlyvisible', '--pid', str(app_pid), check=False)
                        for wid in all_visible.splitlines():
                            if wid.isdigit():
                                event('unexpected_visible_window', f'{wid} ' + cli('xdotool', 'getwindowname', wid, check=False))
                        shot('tray-transition-failed')
                        raise RuntimeError('App still has a visible window 10 s after tray input')
                    hidden = True
                    event('tray_entered')
                    shot('tray-hidden')
                if args.mode == 'query' and age >= 65 and not query_complete and recovered:
                    target = window(app_pid)
                    cli('xdotool', 'windowactivate', '--sync', target)
                    cli('xdotool', 'mousemove', '447', '835', 'click', '1')
                    wait_color('55x55+88+209', True)
                    cli('xdotool', 'mousemove', '120', '241', 'click', '1')
                    time.sleep(0.7)
                    event('query_sent')
                    cli('xdotool', 'key', 'alt+s')
                    until = time.monotonic() + 30
                    while time.monotonic() < until:
                        for wid in cli('xdotool', 'search', '--onlyvisible', '--pid', str(app_pid),
                                       check=False).splitlines():
                            title = cli('xdotool', 'getwindowname', wid, check=False)
                            if 'similar' in title.lower():
                                query_complete = True
                                event('query_window', title)
                                break
                        if query_complete:
                            break
                        time.sleep(0.14)
                    if not query_complete:
                        shot('query-missing')
                        raise RuntimeError('No similar photos window observed')
                    time.sleep(2.5)
                    shot('query-result')
                    event('query_result_sampled')
                    time.sleep(1.0)
                    cli('xdotool', 'key', 'Escape')
                    time.sleep(0.65)
                    shot('query-closed')
                    event('query_dismissed')
                if args.mode == 'gallery' and age >= 45 and gallery_stage == 0 and recovered:
                    target = window(app_pid)
                    if not target:
                        raise RuntimeError('No current MeowChan main window')
                    event('action_window', target)
                    cli('xdotool', 'windowactivate', '--sync', target)
                    cli('xdotool', 'mousemove', '447', '835', 'click', '1')
                    wait_color('55x55+88+209', True)
                    shot('media')
                    event('media_opened')
                    gallery_stage = 1
                if args.mode == 'gallery' and gallery_stage == 1:
                    trigger = out / 'gallery-actions.json'
                    if not trigger.is_file():
                        trigger = ROOT / 'gallery-actions.json'
                    if trigger.is_file():
                        actions = json.loads(trigger.read_text())
                        for action in actions['open']:
                            cli('xdotool', *action)
                        wait_color('48x22+670+118', True)
                        if args.verify_each_image:
                            position = 23
                            palettes = {n: photo_palette(n) for n in range(13, 24)}
                            wait_photo(palettes[position], position)
                        shot('gallery-open')
                        event('gallery_opened')
                        gallery_stage = 2
                        navigated = 0
                        next_key = time.monotonic()
                if gallery_stage == 2 and time.monotonic() >= next_key:
                    if navigated == len(actions['keys']):
                        shot('gallery-final')
                        cli('xdotool', 'key', 'Escape')
                        wait_color('48x22+670+118', False)
                        shot('gallery-closed')
                        event('gallery_closed')
                        gallery_stage = 3
                    else:
                        key = actions['keys'][navigated]
                        cli('xdotool', 'key', key)
                        event('gallery_key', key)
                        if args.verify_each_image:
                            position += -1 if key == 'Right' else 1
                            wait_photo(palettes[position], position)
                        navigated += 1
                        if navigated == 10:
                            time.sleep(0.65)
                            shot('gallery-step-10')
                        next_key = time.monotonic() + (0.25 if args.verify_each_image else 1.5)
                time.sleep(0.18 if not main_window or not recovered else 0.43)
        if (app_pid is None or main_window is None or not recovered
                or ((args.mode == 'tray' or args.gallery_tray) and not hidden)
                or (args.mode == 'gallery' and gallery_stage != 3)
                or (args.mode == 'query' and not query_complete)
                or (args.show_perf and not perf_open)):
            raise RuntimeError('required measurement phase missing')
        if args.idle_page:
            shot(f'{args.idle_page}-idle-end')
        if hidden:
            before_restore = time.monotonic()
            tray('activate')
            while time.monotonic() - before_restore < 10 and not window(app_pid):
                time.sleep(0.10)
            restore = time.monotonic() - before_restore
            event('tray_restored', f'{restore:.3f}s visible={bool(window(app_pid))}')
            shot('tray-restored')
        if args.idle_page:
            current_window = window(app_pid)
            if not current_window:
                raise RuntimeError('No application window after the idle phase')
            cli('xdotool', 'windowactivate', '--sync', current_window)
            cli('xdotool', 'key', 'alt+F4')
        else:
            menu = tray_menu()
            event('shutdown_menu', menu)
            tray('click-menu-item:Quit')
        rc = app.wait(timeout=25)
        left = live_owned(known_app | known_workers)
        event('exit', f'{rc}; live_owned_pids={sorted(left)}')
        if left:
            raise RuntimeError(f'Own PID still live after launcher exit: {sorted(left)}')
        sys.exit(rc)
    finally:
        terminate_owned(app, known_app | known_workers)
