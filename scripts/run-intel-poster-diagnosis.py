#!/usr/bin/env python3
"""Run the two fixed Intel poster cases; preserve each original TRX and log."""
import json
import os
from pathlib import Path
import runpy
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


def run_case(output, name, method, control):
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
            process = WATCHDOG['run_one'](name, command, target, 180)
        report['status'], report['detail'] = outcome(target, method, process)
    except Exception as error:
        # A broken invocation must not prevent the independent control.
        report['detail'] = repr(error)
    report['nativePhasesWritten'] = phases.is_file()
    (target / 'case.json').write_text(json.dumps(report, indent=2) + '\n', encoding='utf-8')
    return report


def main():
    output = Path(os.environ['RUNNER_TEMP']).resolve() / 'intel-poster-diagnosis'
    reports = [run_case(output, *case) for case in CASES]
    lines = ['| Poster case | Result | Native phase file |', '| --- | --- | --- |']
    for (name, _, _), report in zip(CASES, reports):
        print(f'{name}: {report["status"]} — {report["detail"]}', flush=True)
        phases = 'written' if report['nativePhasesWritten'] else 'unavailable'
        lines.append(f'| {name} | {report["status"]} | {phases} |')
    with Path(os.environ['GITHUB_STEP_SUMMARY']).open('a', encoding='utf-8') as summary:
        summary.write('\n'.join(lines) + '\n')
    return int(not all(report['status'] == 'Passed' and report['nativePhasesWritten'] for report in reports))


if __name__ == '__main__':
    raise SystemExit(main())
