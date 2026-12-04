#!/usr/bin/env python3
"""P-097 runtime pilot: paired ReadyToRun / GC ConserveMemory measurements against the SIZE release (1.2.0 V12 acceptance).

Measurement only. Changes no product default and builds nothing unless ``publish`` is asked to run the printed commands.

Factors, exactly one per comparison:
  r2r                  paired publish, ``-p:PublishReadyToRun=true`` vs. the SIZE publish options unchanged
  desktop-conserve     same binaries; desktop started with ``DOTNET_GCConserveMemory=<level>``. The worker never
                       inherits it: WorkerConnection clears the worker environment.
  worker-conserve      paired publish, ``-p:ConserveMemory=<level>`` (runtimeconfig ``System.GC.ConserveMemory``);
                       the desktop is started with ``DOTNET_GCConserveMemory=0``, which overrides the runtimeconfig value
                       for the desktop process only, so only the worker changes.

Subcommands:
  publish  --rid R --output DIR [--run]   print (or run) the baseline and the paired variant publishes for one RID
  measure  --manifest M --output O        serial ABBA runs of each variant on a fresh copy of one profile
  decide   --report O                     per RID: promote only on a reproducible gain at acceptable cost

Metrics per run: start time until the main window is visible (``--ready-command``; default xdotool on Linux),
desktop PSS and summed worker PSS after ``--drain`` seconds (``/proc/<pid>/smaps_rollup``; RSS where PSS is
unavailable, labelled as such), optional warm workload duration (``--workload-command``), and package bytes.
A RID without evidence for a metric is reported as such; its shipping decision stays in 1.3.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import math
import os
from pathlib import Path
import shlex
import shutil
import signal
import subprocess
import sys
import tempfile
import time

FACTORS = ('r2r', 'desktop-conserve', 'worker-conserve')
DEFAULT_LEVEL = 5
WORKER_SWITCH = '--meowchan-plugin-worker'
# Identical to the release publish in .github/workflows/dotnet-desktop.yml; SIZE options are passed through verbatim.
BASE_PUBLISH = ['dotnet', 'publish', 'MeowChan.csproj', '--configuration', 'Release', '--self-contained', 'true',
                '--no-restore', '-p:PublishSingleFile=true', '-p:EnableCompressionInSingleFile=true']
# A gain must be reproducible: larger than this relative change AND than the baseline's own spread.
MIN_START_GAIN = 0.05
MIN_MEMORY_GAIN = 0.05
MAX_PACKAGE_GROWTH = 0.25
MAX_THROUGHPUT_LOSS = 0.05


def publish_commands(rid: str, output: Path, size_options: list[str], level: int = DEFAULT_LEVEL) -> dict[str, list[str]]:
    """The baseline and both paired publishes; each pair differs in exactly one MSBuild property."""
    base = BASE_PUBLISH + ['--runtime', rid] + list(size_options)
    for option in size_options:
        name = option.split('=', 1)[0].lower()
        if name in ('-p:publishreadytorun', '-p:conservememory'):
            raise ValueError(f'SIZE options must not already set the measured factor: {option}')
    return {
        'baseline': base + ['--output', str(output / rid / 'baseline')],
        'r2r': base + ['-p:PublishReadyToRun=true', '--output', str(output / rid / 'r2r')],
        'worker-conserve': base + [f'-p:ConserveMemory={level}', '--output', str(output / rid / 'worker-conserve')],
    }


def variant_environment(factor: str | None, level: int = DEFAULT_LEVEL) -> dict[str, str]:
    """Environment overrides for the desktop process of one variant (the worker environment is cleared by the host)."""
    if factor is None or factor == 'r2r':
        return {}
    if factor == 'desktop-conserve':
        return {'DOTNET_GCConserveMemory': str(level)}
    if factor == 'worker-conserve':
        return {'DOTNET_GCConserveMemory': '0'}
    raise ValueError(f'Unknown factor: {factor}')


def validate_manifest(manifest: dict) -> list[dict]:
    """Every variant names one RID, one factor (or the baseline) and the same SIZE options as its baseline."""
    variants = manifest.get('variants')
    if not isinstance(variants, list) or not variants:
        raise ValueError('The manifest needs a non-empty "variants" list.')
    baselines = {}
    for variant in variants:
        for key in ('name', 'rid', 'directory'):
            if not isinstance(variant.get(key), str) or not variant[key]:
                raise ValueError(f'Variant field "{key}" is required: {variant}')
        factor = variant.get('factor')
        if factor is not None and factor not in FACTORS:
            raise ValueError(f'Unknown factor {factor!r} in {variant["name"]}')
        if factor is None:
            if variant['rid'] in baselines:
                raise ValueError(f'Two baselines for {variant["rid"]}')
            baselines[variant['rid']] = variant
    names = [variant['name'] for variant in variants]
    if len(set(names)) != len(names):
        raise ValueError('Variant names must be unique.')
    for variant in variants:
        baseline = baselines.get(variant['rid'])
        if baseline is None:
            raise ValueError(f'No SIZE baseline for {variant["rid"]}')
        if variant.get('size_options', []) != baseline.get('size_options', []):
            raise ValueError(f'{variant["name"]} changes the SIZE options; only one factor may differ.')
        if variant.get('factor') == 'desktop-conserve' and variant['directory'] != baseline['directory']:
            raise ValueError(f'{variant["name"]}: desktop-conserve must reuse the baseline binaries.')
        if variant.get('factor') in ('r2r', 'worker-conserve') and variant['directory'] == baseline['directory']:
            raise ValueError(f'{variant["name"]}: {variant["factor"]} needs its own paired publish.')
    return variants


def abba_plan(names: list[str], repetitions: int) -> list[str]:
    """Serial order that alternates direction each repetition, so drift does not favour one variant."""
    order = []
    for repetition in range(repetitions):
        order.extend(names if repetition % 2 == 0 else list(reversed(names)))
    return order


def percentile(values: list[float], fraction: float) -> float | None:
    """Nearest-rank percentile; None without samples."""
    if not values:
        return None
    ordered = sorted(values)
    rank = max(1, math.ceil(fraction * len(ordered)))
    return ordered[rank - 1]


def parse_smaps_rollup(text: str) -> dict[str, int]:
    """Bytes of Rss/Pss from /proc/<pid>/smaps_rollup (values are in kB there)."""
    result = {}
    for line in text.splitlines():
        parts = line.split()
        if len(parts) >= 3 and parts[0] in ('Rss:', 'Pss:') and parts[2] == 'kB':
            result[parts[0][:-1].lower()] = int(parts[1]) * 1024
    return result


def process_memory(pid: int, proc: Path = Path('/proc')) -> dict[str, int | str] | None:
    try:
        values = parse_smaps_rollup((proc / str(pid) / 'smaps_rollup').read_text())
    except OSError:
        return None
    if 'pss' in values:
        return {'bytes': values['pss'], 'kind': 'pss'}
    if 'rss' in values:
        return {'bytes': values['rss'], 'kind': 'rss'}
    return None


def descendants(root: int, proc: Path = Path('/proc')) -> list[int]:
    """All live descendants of root, from /proc/<pid>/stat parent links."""
    children: dict[int, list[int]] = {}
    for entry in proc.iterdir() if proc.exists() else ():
        if not entry.name.isdigit():
            continue
        try:
            stat = (entry / 'stat').read_text()
        except OSError:
            continue
        # The command name may contain spaces and parentheses; the parent pid follows the last ')'.
        fields = stat[stat.rfind(')') + 2:].split()
        if len(fields) >= 2:
            children.setdefault(int(fields[1]), []).append(int(entry.name))
    result, pending = [], [root]
    while pending:
        for child in children.get(pending.pop(), []):
            result.append(child)
            pending.append(child)
    return result


def is_worker(pid: int, proc: Path = Path('/proc')) -> bool:
    try:
        arguments = (proc / str(pid) / 'cmdline').read_bytes().split(b'\0')
    except OSError:
        return False
    return WORKER_SWITCH.encode() in arguments


def memory_sample(pid: int, proc: Path = Path('/proc')) -> dict:
    desktop = process_memory(pid, proc)
    workers = [process_memory(child, proc) for child in descendants(pid, proc) if is_worker(child, proc)]
    workers = [worker for worker in workers if worker is not None]
    kinds = {sample['kind'] for sample in workers} | ({desktop['kind']} if desktop else set())
    return {
        'desktop_bytes': desktop['bytes'] if desktop else None,
        'worker_bytes': sum(sample['bytes'] for sample in workers) if workers else 0,
        'workers': len(workers),
        'kind': kinds.pop() if len(kinds) == 1 else ('mixed' if kinds else None),
    }


def package_bytes(directory: Path) -> int:
    return sum(path.stat().st_size for path in directory.rglob('*') if path.is_file() and not path.is_symlink())


def default_ready_command() -> str | None:
    if sys.platform.startswith('linux') and shutil.which('xdotool'):
        return 'xdotool search --sync --onlyvisible --pid {pid}'
    return None


def summarize(runs: list[dict]) -> dict:
    def values(key):
        return [run[key] for run in runs if run.get(key) is not None]
    start = values('start_seconds')
    desktop = values('desktop_bytes')
    worker = values('worker_bytes')
    workload = values('workload_seconds')
    return {
        'runs': len(runs), 'failures': sum(1 for run in runs if run.get('error')),
        'start_p50': percentile(start, .5), 'start_p95': percentile(start, .95),
        'start_spread': (max(start) - min(start)) if len(start) > 1 else None,
        'desktop_bytes_p50': percentile(desktop, .5), 'worker_bytes_p50': percentile(worker, .5),
        'memory_spread': (max(desktop) - min(desktop)) if len(desktop) > 1 else None,
        'workload_p50': percentile(workload, .5),
        'memory_kind': next((run['kind'] for run in runs if run.get('kind')), None),
    }


def relative_gain(baseline: float | None, variant: float | None) -> float | None:
    if baseline is None or variant is None or baseline <= 0:
        return None
    return (baseline - variant) / baseline


def decide(baseline: dict, variant: dict, factor: str) -> dict:
    """Promote only on a reproducible start-p95 or memory-after-drain gain with acceptable package/throughput cost."""
    reasons = []
    if baseline['failures'] or variant['failures']:
        return {'decision': 'stay-1.3', 'reasons': ['runs failed; no evidence']}
    start_gain = relative_gain(baseline['start_p95'], variant['start_p95'])
    memory_key = 'worker_bytes_p50' if factor == 'worker-conserve' else 'desktop_bytes_p50'
    memory_gain = relative_gain(baseline[memory_key], variant[memory_key])
    start_noise = (baseline['start_spread'] or 0) / baseline['start_p95'] if baseline['start_p95'] else None
    memory_noise = ((baseline['memory_spread'] or 0) / baseline['desktop_bytes_p50']
                    if baseline['desktop_bytes_p50'] else None)
    gained = False
    if start_gain is not None and start_noise is not None and start_gain >= max(MIN_START_GAIN, start_noise):
        gained = True
        reasons.append(f'start p95 {start_gain:.1%} faster')
    if memory_gain is not None and memory_noise is not None and memory_gain >= max(MIN_MEMORY_GAIN, memory_noise):
        gained = True
        reasons.append(f'{memory_key} {memory_gain:.1%} lower')
    if not gained:
        reasons.append('no reproducible start or memory gain')
    growth = None
    if baseline.get('package_bytes') and variant.get('package_bytes') is not None:
        growth = (variant['package_bytes'] - baseline['package_bytes']) / baseline['package_bytes']
        if growth > MAX_PACKAGE_GROWTH:
            gained = False
            reasons.append(f'package grows {growth:.1%}')
    loss = relative_gain(baseline['workload_p50'], variant['workload_p50'])
    if loss is not None and -loss > MAX_THROUGHPUT_LOSS:
        gained = False
        reasons.append(f'warm workload {-loss:.1%} slower')
    if baseline['start_p95'] is None or baseline[memory_key] is None:
        gained = False
        reasons.append('metric missing for this RID')
    return {'decision': 'promote-candidate' if gained else 'stay-1.3', 'start_gain': start_gain,
            'memory_gain': memory_gain, 'package_growth': growth, 'reasons': reasons}


def copy_profile(source: Path, destination: Path) -> None:
    # The pilot never touches the original profile; each run starts from the same copied state.
    shutil.copytree(source, destination, symlinks=True)


def stop(process: subprocess.Popen, grace: float) -> None:
    if process.poll() is not None:
        return
    if os.name == 'nt':
        process.terminate()
    else:
        process.send_signal(signal.SIGTERM)
    try:
        process.wait(grace)
    except subprocess.TimeoutExpired:
        process.kill()
        process.wait()


def run_once(variant: dict, profile: Path, scratch: Path, args) -> dict:
    executable = Path(variant['directory']) / variant.get('executable', 'MeowChan')
    run_profile = scratch / 'profile'
    copy_profile(profile, run_profile)
    environment = dict(os.environ)
    environment.update(variant_environment(variant.get('factor'), variant.get('level', DEFAULT_LEVEL)))
    environment['MEOWCHAN_PROFILE'] = str(run_profile)
    environment['MEOWCHAN_DISABLE_UPDATE_CHECK'] = '1'
    result: dict = {'variant': variant['name']}
    started = time.monotonic()
    process = subprocess.Popen([str(executable)], env=environment, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    try:
        ready = args.ready_command or default_ready_command()
        if ready is None:
            result['start_seconds'] = None
            result['start_note'] = 'no readiness probe on this platform'
        else:
            probe = subprocess.run(shlex.split(ready.format(pid=process.pid)), timeout=args.timeout,
                                   stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
            if probe.returncode != 0:
                raise RuntimeError(f'readiness probe failed with {probe.returncode}')
            result['start_seconds'] = time.monotonic() - started
        if args.workload_command:
            began = time.monotonic()
            subprocess.run(shlex.split(args.workload_command.format(pid=process.pid, profile=run_profile)),
                           timeout=args.timeout, check=True)
            result['workload_seconds'] = time.monotonic() - began
        time.sleep(args.drain)
        if process.poll() is not None:
            raise RuntimeError(f'the desktop exited early with {process.returncode}')
        result.update(memory_sample(process.pid))
    except Exception as error:  # Evidence keeps the failure instead of dropping the run.
        result['error'] = str(error)
    finally:
        stop(process, args.grace)
    return result


def measure(args) -> dict:
    manifest = json.loads(Path(args.manifest).read_text())
    variants = validate_manifest(manifest)
    profile = Path(manifest['profile'])
    if not profile.is_dir():
        raise ValueError(f'Profile copy not found: {profile}')
    by_name = {variant['name']: variant for variant in variants}
    runs: dict[str, list[dict]] = {name: [] for name in by_name}
    for name in abba_plan(list(by_name), args.repetitions):
        with tempfile.TemporaryDirectory(prefix='meowchan-runtime-pilot-') as scratch:
            runs[name].append(run_once(by_name[name], profile, Path(scratch), args))
    report = {'manifest': manifest, 'manifest_sha256': hashlib.sha256(Path(args.manifest).read_bytes()).hexdigest(),
              'repetitions': args.repetitions, 'drain_seconds': args.drain, 'variants': {}}
    for name, variant in by_name.items():
        summary = summarize(runs[name])
        summary['package_bytes'] = package_bytes(Path(variant['directory']))
        report['variants'][name] = {'rid': variant['rid'], 'factor': variant.get('factor'),
                                    'summary': summary, 'runs': runs[name]}
    report['decisions'] = decisions(report)
    return report


def decisions(report: dict) -> dict:
    result = {}
    baselines = {entry['rid']: entry for entry in report['variants'].values() if entry['factor'] is None}
    for name, entry in report['variants'].items():
        if entry['factor'] is None:
            continue
        baseline = baselines[entry['rid']]
        result[name] = {'rid': entry['rid'], 'factor': entry['factor'],
                        **decide(baseline['summary'], entry['summary'], entry['factor'])}
    return result


def main(argv=None) -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    commands = parser.add_subparsers(dest='command', required=True)
    publish = commands.add_parser('publish')
    publish.add_argument('--rid', required=True)
    publish.add_argument('--output', type=Path, required=True)
    publish.add_argument('--size-option', action='append', default=[], help='SIZE publish option, repeated verbatim')
    publish.add_argument('--level', type=int, default=DEFAULT_LEVEL, choices=range(1, 10))
    publish.add_argument('--run', action='store_true', help='run the publishes instead of printing them')
    run = commands.add_parser('measure')
    run.add_argument('--manifest', type=Path, required=True)
    run.add_argument('--output', type=Path, required=True)
    run.add_argument('--repetitions', type=int, default=10)
    run.add_argument('--drain', type=float, default=60)
    run.add_argument('--timeout', type=float, default=120)
    run.add_argument('--grace', type=float, default=15)
    run.add_argument('--ready-command')
    run.add_argument('--workload-command')
    decide_parser = commands.add_parser('decide')
    decide_parser.add_argument('--report', type=Path, required=True)
    args = parser.parse_args(argv)
    if args.command == 'publish':
        for name, command in publish_commands(args.rid, args.output, args.size_option, args.level).items():
            print(f'# {name}\n' + shlex.join(command))
            if args.run:
                subprocess.run(command, check=True)
        print('# desktop-conserve reuses the baseline publish with DOTNET_GCConserveMemory set for the desktop only')
        return 0
    if args.command == 'measure':
        report = measure(args)
        args.output.write_text(json.dumps(report, indent=2, sort_keys=True))
        print(json.dumps(report['decisions'], indent=2, sort_keys=True))
        return 0
    report = json.loads(args.report.read_text())
    print(json.dumps(decisions(report), indent=2, sort_keys=True))
    return 0


if __name__ == '__main__':
    sys.exit(main())
