#!/usr/bin/env python3
"""Run the two fixed Intel poster cases; preserve each original TRX and log."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import runpy
import subprocess
import tempfile
import xml.etree.ElementTree as ET


WATCHDOG = runpy.run_path(str(Path(__file__).with_name('macos-test-watchdog.py')))
PROJECT = dict(WATCHDOG['PROJECTS'])['desktop']
TEST_CLASS = 'MeowChan.DesktopTests.VideoPosterNativeTests'
CASES = (
    ('reader-mp4', TEST_CLASS + '.ReaderPortraitMp4ProducesARealFirstFrameWithoutAnyDisplay', False),
    ('vp8-vp9-control', TEST_CLASS + '.ShippedVp8AndVp9FixturesProduceRealFramesAndPersistentOfflinePostersWithoutAnyDisplay', True),
)


def is_xunit_case_failure(info, method):
    # xUnit also logs the failed case as a VSTest Error message. Only
    # accept that companion message for the exact failed result below.
    prefix, end, message = info.findtext('./{*}Text', '').strip().partition(']')
    return bool(end) and prefix.startswith('[xUnit.net ') and message.strip() == f'{method} [FAIL]'


def outcome(target, method, process):
    """A missing match, a test result, and a broken invocation are not equivalent."""
    if process['timeout'] or not process['cleanup']['complete'] or process['exit_code'] not in (0, 1):
        raise ValueError('dotnet did not finish normally; see result.json and console.log')
    code = process['exit_code']
    files = list((target / 'results').glob('*.trx'))
    if not files and code == 0:
        # VSTest may omit the TRX on an empty exact filter. Do not equate any
        # other no-TRX exit (e.g. no adapter, failed host) with a missing case.
        if b'No test matches the given testcase filter' in (target / 'console.log').read_bytes():
            return 'Missing', 'VSTest reported no filter match'
    if len(files) != 1:
        raise ValueError('Expected exactly one original TRX')
    root = ET.parse(files[0]).getroot()
    summary = root.find('./{*}ResultSummary')
    if summary is None or summary.get('outcome') not in ('Completed', 'Passed', 'Failed'):
        raise ValueError('Incomplete or aborted TRX run')
    counters = summary.find('./{*}Counters')
    rows = root.findall('./{*}Results/{*}UnitTestResult')
    if (counters is None or int(counters.get('total', '-1')) != len(rows)
            or any(int(counters.get(key, '0')) for key in
                   ('error', 'timeout', 'aborted', 'notRunnable', 'disconnected', 'inProgress', 'pending'))):
        raise ValueError('Invalid or infrastructure-failure TRX counters')
    run_errors = [info for info in summary.findall('./{*}RunInfos/{*}RunInfo') if info.get('outcome') == 'Error']
    definitions = root.findall('./{*}TestDefinitions/{*}UnitTest')
    if not rows and not definitions and code == 0 and summary.get('outcome') != 'Failed':
        if run_errors:
            raise ValueError('TRX reports a run-level error without a case')
        return 'Missing', 'Completed TRX has no test results'
    if len(rows) != 1 or len(definitions) != 1:
        raise ValueError('Expected exactly one case result and definition')
    row, definition = rows[0], definitions[0]
    identity = definition.find('./{*}TestMethod')
    if (not row.get('testId') or row.get('testId') != definition.get('id')
            or identity is None or identity.get('className', '') + '.' + identity.get('name', '') != method):
        raise ValueError('TRX did not identify the exact expected case')
    raw = row.get('outcome')
    if any(int(counters.get(key, '-1')) != expected
           for key, expected in (('passed', int(raw == 'Passed')), ('failed', int(raw == 'Failed')))):
        raise ValueError('TRX result and counters disagree')
    if run_errors and (raw != 'Failed' or not all(is_xunit_case_failure(info, method) for info in run_errors)):
        raise ValueError('TRX reports a run-level error outside the expected case failure')
    if raw == 'Failed':
        return 'Failed', raw
    if code == 0 and summary.get('outcome') != 'Failed':
        if raw == 'Passed':
            return 'Passed', raw
        if raw in ('NotExecuted', 'Skipped'):
            return 'Skipped/NotExecuted', raw
    raise ValueError(f'Unexpected TRX result {raw!r} with dotnet exit {code}')


def run_case(output, name, method, control, *, watchdog_seconds=180):
    target = output / name
    target.mkdir()
    phases = target / 'native-phases.json'
    report = dict(test=method, status='Infrastructure failure')
    try:
        with tempfile.TemporaryDirectory(prefix=f'poster-{name}-', dir=output.parent) as temp:
            # One test host and private temp/profile per case. The primary's
            # mandatory macOS attribute must work without the VP8/VP9 opt-in.
            command = ['/usr/bin/env', '-u', 'DISPLAY', '-u', 'WAYLAND_DISPLAY',
                       '-u', 'OCHAN_PROFILE', '-u', 'MEOWCHAN_VIDEO_POSTER_NATIVE',
                       '-u', 'VLC_PLUGIN_PATH', '-u', 'VLC_DATA_PATH',
                       f'TMPDIR={temp}', f'MEOWCHAN_PROFILE={Path(temp) / "profile"}',
                       f'MEOWCHAN_VIDEO_POSTER_PHASES={phases}']
            if control:
                command.append('MEOWCHAN_VIDEO_POSTER_NATIVE=1')
            command += WATCHDOG['build_test_command'](PROJECT, target)
            command += ['--filter', f'FullyQualifiedName={method}']
            # Keep the native-03 VSTest hang settings (2 min), and a shorter
            # process-group watchdog than the existing full Desktop suite.
            process = WATCHDOG['run_one'](name, command, target, watchdog_seconds)
        report['status'], report['detail'] = outcome(target, method, process)
    except Exception as error:
        # A broken invocation must not prevent the independent control.
        report['detail'] = repr(error)
    report['nativePhasesWritten'] = phases.is_file()
    (target / 'case.json').write_text(json.dumps(report, indent=2) + '\n', encoding='utf-8')
    return report


def plugin_inventory(library):
    observed = {}
    for path in sorted(library.rglob('*')):
        if not path.is_file() or path.name == 'plugins.dat':
            continue
        stat = path.stat()
        with path.open('rb') as binary:
            digest = hashlib.file_digest(binary, 'sha256').hexdigest()
        observed[str(path.relative_to(library))] = dict(size=stat.st_size, mtime=stat.st_mtime_ns // 10**9, sha256=digest)
    if not observed:
        raise ValueError('Missing Intel LibVLC payload')
    return observed


def cache_experiment(output):
    """Keep A, B and their evidence separate, on the same freshly built payload."""
    library = (Path(PROJECT).parent / 'bin/Release/net10.0/libvlc/osx-x64/lib').resolve(strict=True)
    cache = library / 'vlc/plugins/plugins.dat'
    if cache.exists() or cache.is_symlink():
        raise ValueError('The experiment requires the fresh uncached Release payload')
    env = {key: value for key, value in os.environ.items()
           if not key.startswith('DYLD_') and key not in ('VLC_PLUGIN_PATH', 'VLC_DATA_PATH', 'VLC_VERBOSE')}
    original = plugin_inventory(library)
    phases = {}
    try:
        with tempfile.TemporaryDirectory(prefix='poster-vlc-probe-', dir=output.parent) as temp:
            exe = Path(temp) / 'poster-vlc-probe'
            source = Path(__file__).with_name('native-video') / 'probe-vlc-cache.c'
            subprocess.run(['/usr/bin/clang', '-arch', 'x86_64', str(source), '-L', str(library),
                            '-Wl,-rpath,' + str(library), '-lvlc', '-o', str(exe)], env=env, check=True, timeout=30)

            def measure(mode, label):
                log = output / (label + '.log')
                try:
                    result = subprocess.run([exe, mode], env=env, capture_output=True, timeout=20)
                except subprocess.TimeoutExpired as error:
                    log.write_bytes((error.stdout or b'') + (error.stderr or b''))
                    return dict(status='Watchdog timeout')
                log.write_bytes(result.stdout + result.stderr)
                if result.returncode:
                    return dict(status='Infrastructure failure', exitCode=result.returncode)
                lines = result.stdout.splitlines()
                try:
                    return dict(status='Completed', **json.loads(lines[-1]))
                except (IndexError, ValueError):
                    return dict(status='Infrastructure failure', detail='Missing native timing record')

            generation = measure('generate', 'cache-generation')
            if generation['status'] != 'Completed':
                raise ValueError(f'Native cache generation did not complete: {generation}')
            cached = cache.read_bytes()
            if not cached or plugin_inventory(library) != original:
                raise ValueError('A/B cache generation did not preserve the checked Intel libraries')
            cache.unlink()
            for label, enable in (('A1', False), ('B1', True), ('B2', True), ('A2', False)):
                if enable:
                    cache.write_bytes(cached)
                else:
                    cache.unlink(missing_ok=True)
                phases[label] = measure('measure', label)

        (output / 'vlc-cache-ab.json').write_text(json.dumps(dict(
            cacheSha256=hashlib.sha256(cached).hexdigest(), cacheBytes=len(cached),
            payload=original, engine=phases), indent=2) + '\n', encoding='utf-8')
        baseline = output / 'without-cache'
        baseline.mkdir()
        # A is allowed to be red. A hung runner may spend at most 60 seconds
        # before the process-group cleanup, leaving time for both unchanged B cases.
        original_result = run_case(baseline, *CASES[0], watchdog_seconds=60)
        process = baseline / CASES[0][0] / 'result.json'
        if process.is_file():
            baseline_process = json.loads(process.read_text(encoding='utf-8'))
            if not baseline_process['cleanup']['complete']:
                raise RuntimeError('The uncached test process group has not been released')
            if baseline_process['timeout']:
                original_result.update(status='Watchdog timeout', detail='Uncached control exceeded its 60-second allowance')
                (process.parent / 'case.json').write_text(json.dumps(original_result, indent=2) + '\n', encoding='utf-8')

        cache.write_bytes(cached)
        candidate = output / 'with-cache'
        candidate.mkdir()
        candidate_results = [run_case(candidate, *case) for case in CASES]
        if plugin_inventory(library) != original:
            raise ValueError('A/B test runs changed the checked Intel libraries')
    finally:
        cache.unlink(missing_ok=True)
    engine_uses_cache = (all(phase['status'] == 'Completed' for phase in phases.values())
        and max(phases[label]['loadedPluginImages'] for label in ('B1', 'B2')) < min(
            phases[label]['loadedPluginImages'] for label in ('A1', 'A2')))
    print(f'VLC engine A/B: {phases}; fewer dynamic plugin loads with cache: {engine_uses_cache}', flush=True)
    reports = [('A / uncached portrait', original_result)]
    reports.extend((f'B / cached {case[0]}', report) for case, report in zip(CASES, candidate_results))
    return reports, engine_uses_cache and all(case_passed(report) for report in candidate_results)


def case_passed(report):
    return report['status'] == 'Passed' and report['nativePhasesWritten']


def main(cache_ab=False):
    output = Path(os.environ['RUNNER_TEMP']).resolve() / 'intel-poster-diagnosis'
    if cache_ab:
        reports, success = cache_experiment(output)
    else:
        reports = [(case[0], run_case(output, *case)) for case in CASES]
        success = all(case_passed(report) for _, report in reports)
    lines = ['| Poster case | Result | Native phase file |', '| --- | --- | --- |']
    for name, report in reports:
        print(f'{name}: {report["status"]} — {report["detail"]}', flush=True)
        phases = 'written' if report['nativePhasesWritten'] else 'unavailable'
        lines.append(f'| {name} | {report["status"]} | {phases} |')
    with Path(os.environ['GITHUB_STEP_SUMMARY']).open('a', encoding='utf-8') as summary:
        summary.write('\n'.join(lines) + '\n')
    return int(not success)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--cache-ab', action='store_true')
    raise SystemExit(main(cache_ab=parser.parse_args().cache_ab))
