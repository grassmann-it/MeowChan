#!/usr/bin/env python3
"""Run the fixed Legacy Trash POSIX cases and require all real crash rows."""
import os
from pathlib import Path
import runpy
import xml.etree.ElementTree as ET


WATCHDOG = runpy.run_path(str(Path(__file__).with_name('macos-test-watchdog.py')))
PROJECT = dict(WATCHDOG['PROJECTS'])['core']
TEST_CLASS = 'MeowChan.Tests.Storage.LegacyTrashPosixTests'
FACTS = (
    'ParkAndRestoreMoveTheAcceptedInodeAndPreserveAnOccupiedOriginal',
    'IdenticalBytesFromAnotherInodeAreReturnedAfterTheLastSourceCheck',
    'ReleasesRestoredOriginalOnlyAfterEnumeratingTheEntirePinnedStage',
    'ANewOccupantBlocksCompensationAndTheExactDisplacedInodeCanBeReturnedToAnotherName',
    'AVerifiedParkedFileCannotBePermanentlyDeleted',
    'ACompletedNativeMoveWithoutFinalJournalUpdateIsRecoveredWhenTheLeaseReopens',
)
CRASH = 'KillingTheProcessAtAParkingCheckpointPreservesTheCorrectInodes'
CHECKPOINTS = ('parking-before-native-move', 'parking-after-native-move', 'parking-after-durable-displacement')
EXPECTED = {f'{TEST_CLASS}.{method}': method for method in FACTS}
EXPECTED.update({f'{TEST_CLASS}.{CRASH}(checkpoint: "{phase}")': CRASH for phase in CHECKPOINTS})
# Exact parent FQNs keep the child-only fact out of this invocation. The crash
# helper independently starts the same built assembly with its own child filter.
PARENT_FILTER = '|'.join(f'FullyQualifiedName={TEST_CLASS}.{method}' for method in (*FACTS, CRASH))


def require(condition, message):
    if not condition:
        raise ValueError(message)


def read_trx(results):
    files = list(results.rglob('*.trx'))
    require(len(files) == 1, f'Expected one original TRX, found {len(files)}')
    return ET.parse(files[0]).getroot()


def require_passed(root, rows):
    summaries = root.findall('./{*}ResultSummary')
    require(len(summaries) == 1 and summaries[0].get('outcome') in ('Completed', 'Passed'),
            'TRX run incomplete or failed')
    summary = summaries[0]
    require(summary.find('.//{*}ErrorInfo') is None and not any(
        info.get('outcome') in ('Error', 'Failed') for info in summary.findall('.//{*}RunInfo')),
        'TRX reports a run error')
    counters = summary.findall('./{*}Counters')
    require(len(counters) == 1, 'Expected one TRX counter set')
    counts = counters[0].attrib
    expected_counts = dict(total=9, executed=9, passed=9, failed=0)
    require(expected_counts.keys() <= counts.keys()
            and all(int(value) == expected_counts.get(key, 0) for key, value in counts.items()),
            f'TRX counters do not report nine unskipped passes: {counts}')

    definitions = {}
    for definition in root.findall('./{*}TestDefinitions/{*}UnitTest'):
        identity = definition.get('id')
        method = definition.find('./{*}TestMethod')
        require(identity and identity not in definitions and method is not None
                and method.get('className') == TEST_CLASS and method.get('name') in (*FACTS, CRASH),
                'Unexpected, missing or duplicate TRX method definition')
        definitions[identity] = method.get('name')

    seen, executions, used = set(), set(), set()
    for row in rows:
        name, identity, execution = (row.get(key) for key in ('testName', 'testId', 'executionId'))
        require(name in EXPECTED and name not in seen and definitions.get(identity) == EXPECTED[name],
                f'Unexpected, duplicate or mismatched case: {name!r}')
        require(execution and execution not in executions, f'Missing or duplicate executionId: {name!r}')
        require(row.get('outcome') == 'Passed', f'Nonpassing result: {name!r} ({row.get("outcome")})')
        seen.add(name)
        executions.add(execution)
        used.add(identity)
    require(seen == EXPECTED.keys(), f'Missing cases: {sorted(EXPECTED.keys() - seen)}')
    require(used == definitions.keys(), 'TRX has unused method definitions')


def main():
    output = Path(os.environ['RUNNER_TEMP']).resolve() / 'intel-legacy-trash-diagnosis'
    target = output / 'parent'
    target.mkdir()
    rows, errors = [], []
    try:
        command = ['/usr/bin/env', '-u', 'MEOWCHAN_CRASH_CHILD', '-u', 'MEOWCHAN_CRASH_MARKER',
                   'MEOWCHAN_CRASH_RUN=1']
        command += WATCHDOG['build_test_command'](PROJECT, target) + ['--filter', PARENT_FILTER]
        process = WATCHDOG['run_one']('legacy-trash', command, target, 300)
        require(not process['timeout'] and process['exit_code'] == 0 and process['cleanup']['complete'],
                'Test process failed, timed out or left children; see parent/result.json and parent/console.log')
    except Exception as error:
        errors.append(str(error))
    # Report original rows even when the process fails or the TRX cannot pass.
    try:
        root = read_trx(target / 'results')
        rows = root.findall('./{*}Results/{*}UnitTestResult')
        require_passed(root, rows)
    except Exception as error:
        errors.append(str(error))

    lines = ['### Intel macOS Legacy Trash POSIX', '',
             'FAIL' if errors else 'PASS: six facts and three real crash checkpoint rows.', '', '```text']
    lines.extend(f'{row.get("outcome", "?")}: {row.get("testName", "?")}' for row in rows)
    lines.extend(f'Missing: {name}' for name in EXPECTED if not any(row.get('testName') == name for row in rows))
    lines.extend(f'Error: {error}' for error in errors)
    lines.append('```')
    report = '\n'.join(lines) + '\n'
    print(report, end='')
    (output / 'rows.md').write_text(report, encoding='utf-8')
    with Path(os.environ['GITHUB_STEP_SUMMARY']).open('a', encoding='utf-8') as summary:
        summary.write(report)
    return int(bool(errors))


if __name__ == '__main__':
    raise SystemExit(main())
