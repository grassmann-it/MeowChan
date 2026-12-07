#!/usr/bin/env python3
"""Run an already-built DesktopTests assembly in sequential, memory-guarded Linux shards."""

import argparse
from collections import defaultdict
import importlib.util
import os
from pathlib import Path
import signal
import subprocess
import sys
import time
import xml.etree.ElementTree as ET


ROOT = Path(__file__).resolve().parents[1]
DEFAULT_ASSEMBLY = ROOT / 'tests/MeowChan.DesktopTests/bin/Debug/net10.0/MeowChan.DesktopTests.dll'
PROC = Path('/proc')
POLL_SECONDS = 0.1
CLIP_GUARD_CLASS = 'MeowChan.DesktopTests.WindowClipGuardTests'
VERIFY_CGROUP = """\
import os
from pathlib import Path
import sys

entry = next(line[3:] for line in Path('/proc/self/cgroup').read_text().splitlines() if line.startswith('0::'))
scope = Path('/sys/fs/cgroup') / entry.lstrip('/')
if (scope / 'memory.max').read_text().strip() != sys.argv[1] or (scope / 'memory.swap.max').read_text().strip() != '0':
    sys.exit('systemd scope did not apply the requested memory and swap limits')
os.execvp(sys.argv[2], sys.argv[2:])
"""
SPEC = importlib.util.spec_from_file_location('desktop_inventory', Path(__file__).with_name('run-macos-test-shards.py'))
planner = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(planner)


def partition(cases, size, selected):
    methods = defaultdict(set)
    for case in planner.validate_inventory(cases):
        name, _ = case['method'].rsplit('.', 1)
        methods[name].add(case['method'])
    missing = selected - methods.keys()
    if missing:
        raise ValueError(f'Undiscovered test classes: {", ".join(sorted(missing))}')
    names = sorted(selected or methods.keys())
    dedicated = []
    if CLIP_GUARD_CLASS in names:
        names.remove(CLIP_GUARD_CLASS)
        # Each language owns a short viewport matrix and a fresh testhost.
        dedicated.extend([method] for method in sorted(methods[CLIP_GUARD_CLASS]))
    return dedicated + [sorted(method for name in names[start:start + size] for method in methods[name])
                        for start in range(0, len(names), size)]


def process_stat(path):
    try:
        # comm can contain spaces and parentheses. The remaining fields start at state.
        fields = path.read_text().rsplit(')', 1)[1].split()
        return int(fields[1]), int(fields[3]), int(fields[19]), fields[0]
    except (FileNotFoundError, ProcessLookupError, PermissionError):
        return None


def process_tree(session, tracked):
    children = defaultdict(list)
    members = {}
    pending = []
    for entry in PROC.iterdir():
        if not entry.name.isdecimal():
            continue
        pid = int(entry.name)
        stat = process_stat(entry / 'stat')
        if stat is None:
            continue
        parent, process_session, start, state = stat
        members[pid] = (start, state)
        children[parent].append(pid)
        if process_session == session or tracked.get(pid) == start:
            pending.append(pid)
    seen = set()
    while pending:
        pid = pending.pop()
        if pid not in seen:
            seen.add(pid)
            pending.extend(children[pid])
    return {pid: members[pid][0] for pid in seen if members[pid][1] != 'Z'}


def memory_kib(pids):
    rss = swap = 0
    for pid in pids:
        try:
            for line in (PROC / str(pid) / 'status').read_text().splitlines():
                if line.startswith('VmRSS:'):
                    rss += int(line.split()[1])
                elif line.startswith('VmSwap:'):
                    swap += int(line.split()[1])
        except (FileNotFoundError, ProcessLookupError):
            continue
    return rss, swap


def kill_tree(process, tracked):
    tracked = process_tree(process.pid, tracked)
    try:
        os.killpg(process.pid, signal.SIGKILL)
    except ProcessLookupError:
        pass
    deadline = time.monotonic() + 5
    while tracked:
        for pid, start in tracked.items():
            stat = process_stat(PROC / str(pid) / 'stat')
            if stat is not None and stat[2] == start:
                try:
                    os.kill(pid, signal.SIGKILL)
                except ProcessLookupError:
                    pass
        if time.monotonic() >= deadline:
            raise RuntimeError('shard process tree did not terminate after SIGKILL')
        time.sleep(0.01)
        tracked = process_tree(process.pid, tracked)
    process.wait(timeout=max(0.01, deadline - time.monotonic()))


def run_guarded(command, output, timeout, memory_limit_kib):
    output.mkdir()
    peak_rss = peak_total = 0
    tracked = {}
    started = time.monotonic()
    error = None
    with (output / 'process.log').open('wb') as log:
        process = subprocess.Popen(command, cwd=ROOT, stdout=log, stderr=subprocess.STDOUT, start_new_session=True)
        try:
            while True:
                tracked = process_tree(process.pid, tracked)
                rss, swap = memory_kib(tracked)
                peak_rss = max(peak_rss, rss)
                peak_total = max(peak_total, rss + swap)
                if rss + swap >= memory_limit_kib:
                    error = 'memory_limit'
                    break
                if process.poll() is not None:
                    tracked.pop(process.pid, None)
                    if not tracked:
                        break
                remaining = timeout - (time.monotonic() - started)
                if remaining <= 0:
                    error = 'timeout'
                    break
                time.sleep(min(POLL_SECONDS, remaining))
        finally:
            if process.returncode is None or tracked:
                kill_tree(process, tracked)
    result = dict(exit_code=process.returncode, error=error, peak_rss_kib=peak_rss,
                  peak_rss_plus_swap_kib=peak_total, seconds=round(time.monotonic() - started, 2))
    print(f'{output.name}: {error or f"exit {process.returncode}"}, '
          f'peak RSS {peak_rss / 1024:.1f} MiB, peak RSS + swap {peak_total / 1024:.1f} MiB', flush=True)
    return result


def run(args):
    limit = args.memory_mib * 1024
    args.output.mkdir(parents=True, exist_ok=False)
    manifest = dict(shard_size=args.shard_size, memory_limit_kib=limit, kernel_limit=args.kernel_limit,
                    shards=[], passed=False)
    receipt = args.output / 'manifest.json'
    base = [args.dotnet, 'vstest', str(args.assembly)]
    if args.kernel_limit:
        limit_bytes = str(limit * 1024)
        base = ['systemd-run', '--user', '--scope', '--quiet', '--expand-environment=no',
                f'--property=MemoryMax={limit_bytes}', '--property=MemorySwapMax=0', '--',
                sys.executable, '-c', VERIFY_CGROUP, limit_bytes, *base]
    discovery = args.output / 'discovery'
    try:
        result = run_guarded(base + ['--ListTests', f'--Diag:{discovery / "vstest.log"}'],
                             discovery, min(60, args.timeout), limit)
        manifest['discovery'] = result
        if result['error'] or result['exit_code']:
            raise ValueError('DesktopTests discovery failed')
        inventory = planner.discovery_inventory(discovery / 'vstest.log', discovery / 'inventory.json')
        batches = partition(inventory, args.shard_size, set(args.classes))
        manifest['planned_shards'] = len(batches)
        for index, methods in enumerate(batches, 1):
            shard = args.output / f'shard-{index:03}'
            settings = shard.with_suffix('.runsettings')
            planner.write_settings(settings, methods)
            result = run_guarded(base + [f'--Settings:{settings}', '--Logger:trx;LogFileName=desktop.trx',
                                         f'--ResultsDirectory:{shard}'], shard, args.timeout, limit)
            manifest['shards'].append(dict(shard=shard.name, methods=methods, **result))
            if result['error'] == 'memory_limit':
                raise ValueError(f'{shard.name} reached the memory limit')
            if not result['error'] and result['exit_code'] == 0:
                try:
                    manifest['shards'][-1]['coverage'] = planner.trx_coverage(shard, inventory, methods)
                except (ValueError, ET.ParseError) as error:
                    manifest['shards'][-1]['error'] = str(error)
            planner.write_json(receipt, manifest)
        manifest['passed'] = all(shard.get('coverage', {}).get('passed') is True for shard in manifest['shards'])
    except Exception as error:
        manifest['error'] = str(error)
        raise
    finally:
        planner.write_json(receipt, manifest)
    return int(not manifest['passed'])


def positive_int(value):
    number = int(value)
    if number < 1:
        raise argparse.ArgumentTypeError('expected a positive integer')
    return number


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--assembly', type=Path, default=DEFAULT_ASSEMBLY, help='path to the prebuilt test DLL')
    parser.add_argument('--output', type=Path, required=True, help='new directory for TRX, logs and manifest')
    parser.add_argument('--shard-size', type=positive_int, default=8, help='maximum test classes per process (default: 8)')
    parser.add_argument('--class', dest='classes', action='append', default=[], help='run an exact discovered class, repeatable')
    parser.add_argument('--memory-mib', type=positive_int, default=1400, help='process-tree RSS + swap stop threshold (default: 1400 MiB)')
    parser.add_argument('--kernel-limit', action='store_true',
                        help='also enforce MemoryMax and disable swap in a transient systemd user scope')
    parser.add_argument('--timeout', type=positive_int, default=1800, help='seconds per shard (default: 1800)')
    parser.add_argument('--dotnet', default=os.environ.get('DOTNET', 'dotnet'))
    args = parser.parse_args()
    if sys.platform != 'linux' or not (PROC / 'self/status').is_file():
        parser.error('the memory guard requires Linux procfs')
    args.assembly = args.assembly.resolve()
    args.output = args.output.resolve()
    if not args.assembly.is_file():
        parser.error(f'missing prebuilt assembly: {args.assembly}')
    try:
        return run(args)
    except (OSError, ValueError, RuntimeError, subprocess.SubprocessError) as error:
        print(str(error), file=sys.stderr)
        return 1


if __name__ == '__main__':
    raise SystemExit(main())
