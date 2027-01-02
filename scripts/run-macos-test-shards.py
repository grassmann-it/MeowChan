#!/usr/bin/env python3
"""Native macOS workers with complete discovery, exact filters and TRX coverage.

Partition whole classes, never display names or theory arguments. xUnit's deferred
(non-serializable) theories retain their discovery testId for all runtime rows;
those rows have distinct executionIds. Ordinary discovered cases require exactly
one result, deferred cases one or more. No result is inferred from console text.
"""
from __future__ import annotations

import argparse
from collections import Counter, defaultdict
from datetime import datetime
import hashlib
import importlib.util
import json
import math
from pathlib import Path
import platform as host_platform
import re
import stat
import subprocess
import sys
import time
import xml.etree.ElementTree as ET

SPEC = importlib.util.spec_from_file_location('mac_watchdog', Path(__file__).with_name('macos-test-watchdog.py'))
watchdog = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(watchdog)
SHARD_COUNT = 8
MAX_REGULAR_WORKERS = 12
MAX_WORKERS = 16
STABILITY_HOST_CLASS = 'MeowChan.DesktopTests.StabilityRunnerHostTests'
PLATFORMS = ('macos-15', 'macos-15-intel')
ARCHITECTURES = {'macos-15': 'arm64', 'macos-15-intel': 'x86_64'}
# Full automatic validation uses the smallest replayed counts with room for
# discovery and startup on each architecture. Manual runs keep their count.
DEFAULT_SHARD_COUNTS = {'macos-15': 10, 'macos-15-intel': 16}
SCHEMA = 1
DISCOVERY_TIMEOUT = 60
REPO_ROOT = Path(__file__).resolve().parents[1]
MAX_TRX_DIAGNOSTIC_BYTES = 32 * 1024 * 1024  # Full Core reports exceed 16 MiB.
MAX_FAILURE_LOG_CHARS = 12 * 1024
FAILURE_OUTCOMES = {'Failed', 'Error', 'Timeout', 'Aborted', 'NotRunnable', 'Disconnected', 'Inconclusive'}
METHOD_NAME = re.compile(r'[A-Za-z_][A-Za-z_0-9`]*(?:[.+][A-Za-z_][A-Za-z_0-9`]*)*\.[A-Za-z_][A-Za-z_0-9]*')
EXECUTION_ID = re.compile(r'[0-9a-fA-F]{8}(?:-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}')
SOURCE_PATH = re.compile(r'(?:[A-Za-z0-9_][A-Za-z0-9_.+-]*/)*[A-Za-z0-9_][A-Za-z0-9_.+-]*\.cs')
STACK_FRAME = re.compile(r'\s*at .+ in (.+):line ([1-9][0-9]{0,8})\s*')
XUNIT_FRAME = re.compile(r'\s*(.+)\(([1-9][0-9]{0,8}),\d+\):\s+at .+')
COLLECTOR_EVENT = re.compile(
    r"^TpTrace Information: .*?, (\d{4}/\d\d/\d\d, \d\d:\d\d:\d\d\.\d{3}), \d+, datacollector\.dll, "
    r"DataCollectionTestCaseEventHandler: Test case '.* - "
    r"([a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12})' (started\.|completed)$")


def require(condition, message):
    if not condition:
        raise ValueError(message)


def write_json(path, value):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(value, indent=2, sort_keys=True) + '\n', encoding='utf-8')


def digest(value):
    return hashlib.sha256(json.dumps(value, sort_keys=True, separators=(',', ':')).encode()).hexdigest()


def validate_inventory(cases):
    require(isinstance(cases, list) and cases, 'Empty discovery inventory')
    ids = {}
    for case in cases:
        require(set(case) == {'id', 'method', 'deferred'}, 'Invalid inventory case schema')
        require(isinstance(case['id'], str) and case['id'], 'Missing discovery testId')
        if case['id'] in ids:
            raise ValueError(f"Duplicate discovery testId {case['id']!r}: "
                             f"{ids[case['id']]!r} and {case['method']!r}")
        ids[case['id']] = case['method']
        # Fail closed rather than allowing filter operators into an exact FQN.
        require(isinstance(case['method'], str) and re.fullmatch(r'[\w.`+]+\.[\w`]+', case['method']),
                f'Unsupported method identity: {case["method"]!r}')
        require(type(case['deferred']) is bool, 'Invalid deferred-theory marker')
    return sorted(cases, key=lambda case: (case['method'], case['id']))


def discovery_inventory(path, evidence_path=None):
    """Read native VSTest protocol records, not human --list-tests output.

    The SDK is pinned by global.json. Missing, changed or partial protocol fails
    closed. Only the console's receive side is read, so host echo lines cannot
    double-count the inventory. We do not persist serialized theory arguments.
    """
    found, completed = [], []
    marker = 'TestRequestSender.OnDiscoveryMessageReceived: Received message: '
    for line in path.read_text(encoding='utf-8-sig').splitlines():
        if marker not in line:
            continue
        message = json.loads(line.split(marker, 1)[1])
        if message['MessageType'] == 'TestDiscovery.TestFound':
            found.extend(message['Payload'])
        elif message['MessageType'] == 'TestDiscovery.Completed':
            completed.append(message['Payload'])
            found.extend(message['Payload'].get('LastDiscoveredTests') or [])
    require(len(completed) == 1, 'Missing/duplicate discovery completion')
    final = completed[0]
    require(final.get('IsAborted') is False and final.get('TotalTests') == len(found),
            'Aborted/incomplete discovery')
    require(not any(final.get(key) for key in ('PartiallyDiscoveredSources', 'NotDiscoveredSources',
                                               'SkippedDiscoverySources')), 'Incomplete discovery sources')
    cases = []
    for test in found:
        require(test.get('ExecutorUri') == 'executor://xunit/VsTestRunner2/netcoreapp', 'Unexpected test adapter')
        serialized = [p['Value'] for p in test.get('Properties', []) if p['Key']['Id'] == 'XunitTestCase']
        require(len(serialized) == 1, 'Missing xUnit case identity')
        cases.append(dict(id=test['Id'], method=test['FullyQualifiedName'],
                          deferred=serialized[0].startswith('Xunit.Sdk.XunitTheoryTestCase,')))
    # Keep compact identities even when validation rejects them: the raw protocol
    # can exceed the watchdog log bound before the offending record is retained.
    if evidence_path is not None:
        write_json(evidence_path, cases)
    return validate_inventory(cases)



def inventory_shape(cases):
    # Case IDs may include a theory's native temporary-directory argument. Those
    # IDs must match THIS worker's TRX, but cannot be compared between machines.
    # Cross-worker planning uses method identity and discovery cardinality only;
    # random/localized display strings are never coverage evidence.
    methods = defaultdict(Counter)
    for case in validate_inventory(cases):
        methods[case['method']]['deferred' if case['deferred'] else 'concrete'] += 1
    return [dict(method=method, concrete=counts['concrete'], deferred=counts['deferred'])
            for method, counts in sorted(methods.items())]


def timing_profile():
    profile = json.loads(Path(__file__).with_name('macos-test-timings.json').read_text(encoding='utf-8'))
    require(profile.get('schema') == 1 and profile.get('algorithm') == 'class-lpt-ms-v1', 'Unknown timing profile')
    require(type(profile.get('fallback_case_ms')) is int and profile['fallback_case_ms'] > 0,
            'Invalid timing fallback')
    require(isinstance(profile.get('classes'), dict) and profile['classes'], 'Missing timing classes')
    for name, entry in profile['classes'].items():
        require(isinstance(name, str) and set(entry) == {'milliseconds', 'cases'}
                and all(type(v) is int and v > 0 for v in entry.values()), 'Invalid class timing')
    overrides = profile.get('native_desktop_classes', {})
    require(isinstance(overrides, dict), 'Invalid native Desktop timings')
    for name, entry in overrides.items():
        require(name.startswith('MeowChan.DesktopTests.') and isinstance(entry, dict)
                and set(entry) == {'cases', *PLATFORMS}
                and all(type(v) is int and v > 0 for v in entry.values()), 'Invalid native Desktop class timing')
    return profile


def last_shard_class(cases, shard_count, native):
    if native and shard_count == 16 and any(
        case['method'].rsplit('.', 1)[0] == STABILITY_HOST_CLASS for case in cases
    ):
        return STABILITY_HOST_CLASS
    return None


def plan_digest(shape, shard_count=SHARD_COUNT, *, native=False):
    # Bind the immutable profile AND algorithm, not machine-local timings. The
    # final gate recomputes this and assignments from the same checked-out source.
    plan = dict(shard_count=shard_count, inventory=shape, timing_profile=timing_profile())
    reserved = last_shard_class(shape, shard_count, native)
    if reserved is not None:
        plan['last_shard_class'] = reserved
    return digest(plan)


def class_weights(cases, profile, platform=None):
    counts = Counter(case['method'].rsplit('.', 1)[0] for case in validate_inventory(cases))
    weights = {}
    native_timings = profile.get('native_desktop_classes', {}) if platform in PLATFORMS else {}
    for name, count in counts.items():
        override = native_timings.get(name)
        measured = (dict(milliseconds=override[platform], cases=override['cases'])
                    if override is not None else profile['classes'].get(name))
        fallback = profile['fallback_case_ms']
        if measured is None:
            weights[name] = count * fallback
        else:
            # Never reduce a measured cost when rows disappear. Added rows pay at
            # least the fallback or historical mean, including deferred theories.
            mean = (measured['milliseconds'] + measured['cases'] - 1) // measured['cases']
            weights[name] = measured['milliseconds'] + max(0, count - measured['cases']) * max(fallback, mean)
    return weights


def balance(weights, initial_loads):
    """Place the longest remaining item on the lightest worker."""
    loads = list(initial_loads)
    bins = [[] for _ in loads]
    for name in sorted(weights, key=lambda name: (-weights[name], name)):
        shard = min(range(len(loads)), key=lambda index: (loads[index], index))
        bins[shard].append(name)
        loads[shard] += weights[name]
    return bins, loads


def partition(cases, profile=None, shard_count=SHARD_COUNT, *, native=False, platform=None):
    """Deterministic measured-runtime LPT; whole classes remain atomic."""
    require(type(shard_count) is int and 1 <= shard_count <= MAX_WORKERS, 'Invalid shard count')
    weights = class_weights(cases, timing_profile() if profile is None else profile, platform)
    methods = defaultdict(set)
    for case in cases:
        methods[case['method'].rsplit('.', 1)[0]].add(case['method'])
    reserved = last_shard_class(cases, shard_count, native)
    if reserved is None:
        bins, _ = balance(weights, [0] * shard_count)
    else:
        # A partial timing observation is a lower bound. Keep the whole class
        # on its own worker, then balance all other classes across the rest.
        del weights[reserved]
        bins, _ = balance(weights, [0] * (shard_count - 1))
        bins.append([reserved])
    require(all(bins), 'Inventory cannot populate all eight shards' if shard_count == 8 else 'Inventory cannot populate all shards')
    return [sorted(method for name in names for method in methods[name]) for names in bins]


def write_settings(path, methods):
    require(methods, 'Refusing an empty filter (would run the whole suite)')
    root = ET.Element('RunSettings')
    config = ET.SubElement(root, 'RunConfiguration')
    ET.SubElement(config, 'MaxCpuCount').text = '1'
    ET.SubElement(config, 'TestCaseFilter').text = '|'.join('FullyQualifiedName=' + method for method in methods)
    ET.ElementTree(root).write(path, encoding='utf-8', xml_declaration=True)


def process_passed(result):
    return (result.get('timeout') is False and result.get('exit_code') == 0
            and result.get('cleanup', {}).get('complete') is True and not result.get('error'))


def trx_coverage(results, inventory, assigned):
    expected = {case['id']: case for case in validate_inventory(inventory) if case['method'] in assigned}
    require(expected, 'No assigned cases')
    files = list(results.glob('*.trx'))
    require(len(files) == 1, 'Expected exactly one untruncated TRX')
    root = ET.parse(files[0]).getroot()
    summary = root.find('./{*}ResultSummary')
    require(summary is not None and summary.get('outcome') in ('Completed', 'Passed'), 'TRX run incomplete/failed')
    counters = summary.find('./{*}Counters')
    require(counters is not None, 'Missing TRX counters')
    definitions = {}
    for test in root.findall('./{*}TestDefinitions/{*}UnitTest'):
        identity = test.get('id')
        method = test.find('./{*}TestMethod')
        require(identity not in definitions and method is not None, 'Duplicate/missing TRX definition')
        definitions[identity] = method.get('className', '') + '.' + method.get('name', '')
    require(set(definitions) == set(expected), 'TRX definition inventory differs from assigned discovery cases')
    rows = root.findall('./{*}Results/{*}UnitTestResult')
    require(rows and int(counters.get('total', '-1')) == len(rows), 'Empty/incomplete TRX results')
    counts, outcomes, executions = Counter(), Counter(), set()
    for row in rows:
        identity, execution, outcome = row.get('testId'), row.get('executionId'), row.get('outcome')
        require(identity in expected, 'Unassigned runtime testId')
        require(definitions[identity] == expected[identity]['method'], 'Runtime method identity changed')
        require(execution and execution not in executions, 'Missing/duplicate runtime executionId')
        executions.add(execution)
        require(outcome in ('Passed', 'NotExecuted'), f'Nonpassing result: {outcome}')
        if outcome == 'NotExecuted':
            reason = row.find('./{*}Output/{*}ErrorInfo/{*}Message')
            require(reason is not None and reason.text and reason.text.strip(), 'Skip without explicit reason')
        counts[identity] += 1
        outcomes[outcome] += 1
    for identity, case in expected.items():
        require(counts[identity] >= 1 if case['deferred'] else counts[identity] == 1,
                f'Missing/duplicate result for {case["method"]} ({identity})')
    require(int(counters.get('passed', '-1')) == outcomes['Passed'], 'TRX passed counter mismatch')
    require(int(counters.get('executed', '-1')) == outcomes['Passed'], 'TRX executed counter mismatch')
    for key in ('failed', 'error', 'timeout', 'aborted', 'notRunnable', 'disconnected', 'inProgress', 'pending'):
        require(int(counters.get(key, '-1')) == 0, f'Nonzero/missing TRX {key} counter')
    return dict(passed=True, discovered_cases=len(expected), runtime_rows=len(rows),
                passed_rows=outcomes['Passed'], explicit_skips=outcomes['NotExecuted'],
                deferred_cases=sum(case['deferred'] for case in expected.values()),
                methods=sorted(set(case['method'] for case in expected.values())))


class DiagnosticTree(ET.TreeBuilder):
    def doctype(self, name, pubid, system):
        raise ValueError('Unexpected diagnostic XML doctype')


def diagnostic_xml(path, max_bytes, started_ns=0):
    try:
        info = path.lstat()
        reparse_point = getattr(info, 'st_file_attributes', 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT
        if (stat.S_ISREG(info.st_mode) and not reparse_point
                and info.st_mtime_ns >= started_ns and 0 < info.st_size <= max_bytes):
            return ET.parse(path, parser=ET.XMLParser(target=DiagnosticTree())).getroot()
    except (OSError, ValueError, LookupError, ET.ParseError):
        pass
    return None


def first_project_frame(stack, repo_root):
    for line in stack.splitlines():
        match = STACK_FRAME.fullmatch(line) or XUNIT_FRAME.fullmatch(line)
        if match is None:
            continue
        source, number = match.groups()
        source = source.replace('\\', '/').removeprefix('/_/')  # SDK deterministic source root
        try:
            relative = (repo_root / source).resolve().relative_to(repo_root).as_posix()
            if len(relative) <= 180 and SOURCE_PATH.fullmatch(relative) and (repo_root / relative).is_file():
                return f'{relative}:{number}'
        except (OSError, RuntimeError, ValueError):
            continue
    return None


def trx_failure_details(root, methods, repo_root):
    """Keep every failed row and select a representative with a source frame."""
    if root is None or root.tag.rsplit('}', 1)[-1] != 'TestRun':
        return None
    results = root.find('./{*}Results')
    if results is None:
        return None
    repo_root = repo_root.resolve()
    methods = {identity: method for identity, method in methods.items()
               if method and len(method) <= 256 and METHOD_NAME.fullmatch(method)}
    cases = Counter()
    failures = {}
    unmapped = []
    failed_cases = 0
    for row_number, row in enumerate(results.iterfind('./{*}UnitTestResult'), 1):
        method = methods.get(row.get('testId'))
        if method:
            cases[method] += 1
        outcome = row.get('outcome')
        if outcome not in FAILURE_OUTCOMES:
            continue
        failed_cases += 1
        execution = row.get('executionId', '')
        stack = row.findtext('./{*}Output/{*}ErrorInfo/{*}StackTrace', '')
        case = dict(case=cases[method] if method else row_number, outcome=outcome,
                    frame=first_project_frame(stack, repo_root),
                    execution_id=execution if EXECUTION_ID.fullmatch(execution) else None)
        if not method:
            unmapped.append(case)
            continue
        failure = failures.setdefault(method, dict(failed_cases=0, frame=None, outcomes=set(), rows=[]))
        failure['failed_cases'] += 1
        failure['outcomes'].add(outcome)
        failure['rows'].append(case)
        if failure['failed_cases'] == 1 or (failure['frame'] is None and case['frame'] is not None):
            failure.update(case)
    for failure in failures.values():
        failure['outcomes'] = sorted(failure['outcomes'])
    return dict(failed_cases=failed_cases, unmapped_cases=len(unmapped), unmapped_rows=unmapped, methods=failures)


def failure_row_label(row):
    label = f'case={row["case"]} outcome={row["outcome"]}'
    if row['execution_id']:
        label += f' execution={row["execution_id"]}'
    return label


def failure_log_lines(context, details, *, complete=False):
    if details is None:
        return [f'{context}: TRX unavailable']
    methods = details['methods']
    lines = [f'{context}: failed methods={len(methods)} cases={details["failed_cases"]} '
             f'unmapped_cases={details["unmapped_cases"]}']
    remaining = MAX_FAILURE_LOG_CHARS - len(lines[0]) - 1
    for index, (method, failure) in enumerate(sorted(methods.items())):
        line = f'{context}: {method} {failure_row_label(failure)}'
        line += f' failed_cases={failure["failed_cases"]} frame={failure["frame"] or "unavailable"}'
        omitted = f'{context}: ... omitted_methods={len(methods) - index}'
        if not complete and len(line) + len(omitted) + 2 > remaining:
            lines.append(omitted)
            break
        lines.append(line)
        remaining -= len(line) + 1
        if complete:
            for row in failure['rows']:
                if row['case'] != failure['case']:
                    lines.append(f'{context}:   {failure_row_label(row)} frame={row["frame"] or "unavailable"}')
    if complete:
        for row in details['unmapped_rows']:
            lines.append(f'{context}: unmapped TRX row {failure_row_label(row)} frame={row["frame"] or "unavailable"}')
    return lines


def native_failure_details(results, inventory, assigned):
    try:
        files = list(results.glob('*.trx'))
        if len(files) == 1:
            assigned = set(assigned)
            methods = {case['id']: case['method'] for case in inventory if case['method'] in assigned}
            root = diagnostic_xml(files[0], MAX_TRX_DIAGNOSTIC_BYTES)
            details = trx_failure_details(root, methods, REPO_ROOT)
            if details is not None:
                summary = root.find('./{*}ResultSummary')
                if summary is not None:
                    outcome = summary.get('outcome')
                    counters = summary.find('./{*}Counters')
                    details['run_status'] = dict(
                        outcome=outcome if outcome in FAILURE_OUTCOMES | {'Completed', 'Passed'} else None,
                        **{key: int(value) for key in ('total', 'executed', 'passed', 'failed', 'aborted', 'timeout')
                           if counters is not None and re.fullmatch(r'[0-9]{1,9}', value := counters.get(key, ''))})
            return details
    except (OSError, RuntimeError):
        pass
    return None


def desktop_test_progress(target, inventory, assigned, cutoff):
    """Read the existing blame collector's start/end events for local discovery IDs."""
    traces = list(target.glob('vstest-diag.datacollector.*.log'))
    if len(traces) != 1:
        return None
    methods = set(assigned)
    remaining = defaultdict(set)
    deferred_classes = set()
    cases = {}
    for case in inventory:
        method = case['method']
        if method in methods:
            class_name = method.rsplit('.', 1)[0]
            identity = case['id']
            cases[identity] = (method, class_name)
            remaining[class_name].add(identity)
            if case['deferred']:
                deferred_classes.add(class_name)

    active = {}
    last_start = last_end = last_completed_class = None
    with traces[0].open(encoding='utf-8-sig', errors='replace') as trace:
        for line in trace:
            event = COLLECTOR_EVENT.match(line)
            if not event:
                continue
            timestamp, identity, transition = event.groups()
            if identity not in cases or (cutoff is not None and timestamp > cutoff):
                continue
            method, class_name = cases[identity]
            observed = dict(method=method, case_id=identity, at=timestamp)
            if transition == 'started.':
                active[identity] = last_start = observed
                continue
            last_end = observed
            active.pop(identity, None)
            if identity in remaining[class_name]:
                remaining[class_name].remove(identity)
                # Discovery cannot tell us how many runtime rows a deferred theory has.
                if not remaining[class_name] and class_name not in deferred_classes:
                    last_completed_class = class_name
    if last_start is None and last_end is None:
        return None
    return dict(last_started_class=last_start['method'].rsplit('.', 1)[0] if last_start else None,
                last_started_test=last_start, last_completed_class=last_completed_class,
                last_completed_test=last_end, open_test_count=len(active),
                open_tests=list(active.values())[-8:])


def desktop_failure_diagnostics(phase, target, result, inventory=(), assigned=()):
    diagnostics = dict(phase=phase, live_processes_at_timeout=None, test_progress=None)
    cutoff = None
    if result['timeout']:
        snapshot = target / 'processes.txt'
        try:
            # The watchdog writes this snapshot before sampling or cleaning up.
            captured = datetime.fromtimestamp(snapshot.stat().st_mtime)
            cutoff = captured.strftime('%Y/%m/%d, %H:%M:%S.%f')[:-3]
            lines = snapshot.read_text(encoding='utf-8', errors='replace').splitlines()
            live = []
            for line in filter(str.strip, lines):
                pid, parent, group, state, elapsed, _ = line.split(None, 5)
                if int(group) == result['pid'] and not state.startswith('Z'):
                    live.append(dict(pid=int(pid), parent_pid=int(parent), state=state, elapsed=elapsed))
            diagnostics['live_processes_at_timeout'] = dict(at=cutoff, count=len(live), processes=live[:16])
        except (OSError, ValueError):
            pass
    if phase == 'execution':
        try:
            diagnostics['test_progress'] = desktop_test_progress(target, inventory, assigned, cutoff)
        except OSError:
            pass
        try:
            with (target / 'console.log').open(encoding='utf-8-sig', errors='replace') as console:
                for line in console:
                    if line.startswith("Data collector 'Blame' message: The specified inactivity time"):
                        diagnostics['blame_inactivity_timeout'] = True
                    if line.startswith('The active test run was aborted. Reason: Test host process crashed'):
                        diagnostics['testhost_aborted'] = True
        except OSError:
            pass
    return diagnostics


def run_suite(name, project, output, shard, budget, shard_count=SHARD_COUNT):
    started = time.monotonic()
    report = dict(name=name, budget_seconds=budget, passed=False)
    phase = 'setup'
    try:
        project = Path(project)
        assembly = project.parent / 'bin/Release/net10.0' / (project.stem + '.dll')
        require(assembly.is_file(), f'Missing built test assembly: {assembly}')
        discovery = output / 'discovery'
        phase = 'discovery'
        command = ['dotnet', 'vstest', str(assembly), '--ListTests', '--Diag:' + str(discovery / 'vstest-diag.log')]
        report['discovery'] = watchdog.run_one('discovery', command, discovery, min(DISCOVERY_TIMEOUT, budget))
        if name == 'desktop' and report['discovery']['timeout']:
            report['remaining_seconds_after_discovery'] = round(max(0, budget - (time.monotonic() - started)), 3)
            report['failure_diagnostics'] = desktop_failure_diagnostics('discovery', discovery, report['discovery'])
        require(process_passed(report['discovery']), 'Discovery process failed/timed out/left children')
        phase = 'planning'
        inventory = discovery_inventory(discovery / 'vstest-diag.log',
                                        discovery / 'discovery-inventory.json')
        report['inventory'] = inventory
        report['inventory_sha256'] = digest(inventory)
        report['plan_sha256'] = plan_digest(inventory_shape(inventory), shard_count, native=True)
        machine = host_platform.machine()
        platform = next((name for name, arch in ARCHITECTURES.items() if arch == machine), None)
        report['assigned'] = assigned = partition(
            inventory, shard_count=shard_count, native=True, platform=platform)[shard - 1]
        settings = output / 'shard.runsettings'
        write_settings(settings, assigned)
        remaining = budget - (time.monotonic() - started)
        report['remaining_seconds_after_discovery'] = round(max(0, remaining), 3)
        require(remaining > 0, 'Suite deadline exhausted during discovery')
        target = output / 'run'
        phase = 'execution'
        command = watchdog.build_test_command(str(project), target, methods=assigned) + ['--settings', str(settings)]
        report['run'] = watchdog.run_one(name, command, target, remaining)
        # A post-cleanup exit 0 is NEVER acceptance after a timeout.
        if not process_passed(report['run']) and name == 'desktop':
            report['failure_diagnostics'] = desktop_failure_diagnostics(
                'execution', target, report['run'], inventory, assigned)
        require(process_passed(report['run']), 'Test process failed/timed out/left children')
        phase = 'coverage'
        report['coverage'] = trx_coverage(target / 'results', inventory, assigned)
        report['passed'] = True
    except Exception as exc:
        report['error'] = str(exc)
        report['failed_phase'] = phase
        if phase in ('execution', 'coverage'):
            details = native_failure_details(target / 'results', inventory, assigned)
            report['test_failures'] = details
            if phase == 'execution':
                methods = details['methods'] if details else {}
                report['failed_methods'] = [dict(method=method, outcome=outcome)
                                            for method in sorted(methods) for outcome in methods[method]['outcomes']]
    report['seconds'] = round(time.monotonic() - started, 2)
    return report


def print_suite_result(result):
    summary = {key: result[key] for key in ('name', 'passed', 'failed_phase', 'budget_seconds',
                                           'remaining_seconds_after_discovery', 'seconds', 'failure_diagnostics')
               if key in result}
    for phase in ('discovery', 'run'):
        if phase in result:
            process = result[phase]
            summary[phase] = {key: process[key] for key in ('timeout', 'exit_code', 'seconds') if key in process}
            summary[phase]['cleanup_complete'] = process.get('cleanup', {}).get('complete')
    print(json.dumps(summary), flush=True)
    if 'test_failures' in result:
        details = result['test_failures']
        if details and 'run_status' in details:
            print(f"{result['name']}: TRX run {json.dumps(details['run_status'])}", flush=True)
        print('\n'.join(failure_log_lines(result['name'], details, complete=True)),
              file=sys.stderr, flush=True)


def suite_budget(name, candidate, completed):
    if not candidate:
        return watchdog.STANDARD_CORE_TIMEOUT if name == 'core' else watchdog.STANDARD_DESKTOP_TIMEOUT
    if name == 'core':
        return watchdog.CANDIDATE_CORE_TIMEOUT
    # The candidate step reserves 30 minutes for the two sequential suites.
    # On a fast core shard, use only its unspent whole seconds for desktop.
    core = completed[0]
    if not core['passed']:
        return watchdog.CANDIDATE_DESKTOP_TIMEOUT
    seconds = core.get('seconds')
    require(type(seconds) in (int, float) and math.isfinite(seconds) and seconds > 0, 'Invalid core duration')
    for phase in ('discovery', 'run'):
        elapsed = core[phase].get('seconds')
        require(type(elapsed) in (int, float) and math.isfinite(elapsed) and elapsed >= 0, 'Invalid core phase duration')
    require(seconds + 0.02 >= core['discovery']['seconds'] + core['run']['seconds'], 'Inconsistent core duration')
    # Times in the manifest are rounded to hundredths of a second. Round up
    # conservatively and include discovery, partitioning and coverage.
    unused = max(0, watchdog.CANDIDATE_CORE_TIMEOUT - math.ceil(seconds + 0.005))
    return watchdog.CANDIDATE_DESKTOP_TIMEOUT + unused


def run_worker(shard, platform, source, output, candidate=False, shard_count=SHARD_COUNT):
    max_workers = MAX_REGULAR_WORKERS if candidate else MAX_WORKERS
    require(SHARD_COUNT <= shard_count <= max_workers and 1 <= shard <= shard_count and platform in PLATFORMS,
            'Invalid shard/count/platform')
    require(sys.platform == 'darwin' and host_platform.machine() == ARCHITECTURES[platform],
            'Worker must run on the requested native macOS architecture')
    require(re.fullmatch('[0-9a-f]{40}', source), 'Expected full source commit')
    actual = subprocess.check_output(['git', 'rev-parse', 'HEAD'], text=True, timeout=10).strip()
    require(source == actual, 'Worker source differs from requested source')
    output = output.resolve() / f'shard-{shard:02}'
    # Never let a rerun/stale result satisfy coverage.
    output.mkdir(parents=True, exist_ok=False)
    manifest = dict(schema=SCHEMA, shard=shard, shard_count=shard_count, platform=platform,
                    source=source, architecture=host_platform.machine(), candidate=candidate, suites=[], passed=False)
    for name, project in watchdog.PROJECTS:
        budget = suite_budget(name, candidate, manifest['suites'])
        result = run_suite(name, project, output / name, shard, budget, shard_count)
        manifest['suites'].append(result)
        write_json(output / 'manifest.json', manifest)
        try:
            print_suite_result(result)
        except OSError:
            pass  # The manifest and worker exit still reflect the suite results.
    manifest['passed'] = all(suite['passed'] for suite in manifest['suites'])
    write_json(output / 'manifest.json', manifest)
    watchdog.bound_evidence(output)
    return manifest['passed']


def aggregate(root, platforms, source, shard_count=SHARD_COUNT, candidate=None):
    """Recheck the actual TRX, not worker booleans; require the complete matrix."""
    require(re.fullmatch('[0-9a-f]{40}', source), 'Expected full source commit')
    require(platforms and len(platforms) == len(set(platforms)) and set(platforms) <= set(PLATFORMS),
            'Invalid aggregate platforms')
    max_workers = MAX_REGULAR_WORKERS if candidate else MAX_WORKERS
    if shard_count is None:
        require(candidate is False, 'Automatic shard counts are for standard validation')
        counts = {platform: DEFAULT_SHARD_COUNTS[platform] for platform in platforms}
    else:
        require(SHARD_COUNT <= shard_count <= max_workers, 'Invalid shard count')
        counts = dict.fromkeys(platforms, shard_count)
    manifests = {}
    for path in root.rglob('manifest.json'):
        manifest = json.loads(path.read_text())
        key = (manifest['platform'], manifest['shard'])
        require(type(manifest['shard']) is int and type(manifest['candidate']) is bool, 'Invalid worker metadata')
        require(manifest['architecture'] == ARCHITECTURES.get(manifest['platform']), 'Wrong native architecture')
        require(key not in manifests, f'Duplicate worker: {key}')
        require(key[0] in counts, f'Unexpected worker platform: {key[0]}')
        require(manifest['schema'] == SCHEMA and manifest['shard_count'] == counts[key[0]], 'Wrong manifest version/count')
        require(candidate is None or manifest['candidate'] is candidate, 'Wrong timeout profile')
        require(counts[key[0]] <= MAX_REGULAR_WORKERS or not manifest['candidate'], 'Invalid candidate shard count')
        require(manifest['source'] == source, 'Wrong source commit')
        require(manifest['passed'] is True, f'Failed worker: {key}')
        manifests[key] = (manifest, path.parent)
    expected = {(platform, shard) for platform, count in counts.items() for shard in range(1, count + 1)}
    require(set(manifests) == expected, f'Missing/extra workers: {sorted(expected ^ set(manifests))}')
    checks, canonical = [], {}
    for platform, count in counts.items():
        observed = defaultdict(list)
        profiles = set()
        for shard in range(1, count + 1):
            manifest, directory = manifests[(platform, shard)]
            profiles.add(manifest['candidate'])
            suites = manifest['suites']
            require([s['name'] for s in suites] == [name for name, _ in watchdog.PROJECTS], 'Missing/duplicate suite')
            for suite in suites:
                name = suite['name']
                budget = suite_budget(name, manifest['candidate'], suites)
                require(suite['budget_seconds'] == budget and 0 < suite['discovery'].get('budget_seconds', 0) <= DISCOVERY_TIMEOUT
                        and 0 < suite['run'].get('budget_seconds', 0) <= budget, 'Unexpected/unbounded process deadline')
                require(suite['passed'] is True and process_passed(suite['discovery']) and process_passed(suite['run']),
                        f'Incomplete process result: {platform}/{shard}/{name}')
                inventory = validate_inventory(suite['inventory'])
                require(digest(inventory) == suite['inventory_sha256'], 'Inventory digest mismatch')
                if name not in canonical:
                    canonical[name] = inventory_shape(inventory)
                require(inventory_shape(inventory) == canonical[name], f'Workers disagree on native inventory: {platform}/{name}')
                require(suite['plan_sha256'] == plan_digest(canonical[name], count, native=True),
                        'Plan digest mismatch')
                assigned = partition(inventory, shard_count=count, native=True, platform=platform)[shard - 1]
                require(suite['assigned'] == assigned, 'Wrong shard assignment')
                coverage = trx_coverage(directory / name / 'run/results', inventory, assigned)
                require(suite['coverage'] == coverage, 'Worker coverage report differs from TRX')
                observed[name].extend(coverage['methods'])
        require(len(profiles) == 1, 'Mixed timeout profiles')
        for name, shape in canonical.items():
            require(Counter(observed[name]) == Counter({method['method']: 1 for method in shape}),
                    f'Missing/duplicate method coverage: {platform}/{name}')
            checks.append(dict(platform=platform, suite=name, methods=len(set(observed[name])),
                               discovered_cases=sum(m['concrete'] + m['deferred'] for m in shape),
                               plan_sha256=plan_digest(shape, count, native=True)))
    result = dict(passed=True, source=source, shard_count=shard_count, platforms=platforms, coverage=checks)
    if shard_count is None:
        result['shard_counts'] = counts
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    sub = parser.add_subparsers(dest='action', required=True)
    run = sub.add_parser('run')
    run.add_argument('--shard', type=int, required=True)
    run.add_argument('--platform', choices=PLATFORMS, required=True)
    run.add_argument('--source', required=True)
    run.add_argument('--candidate-validation', action='store_true')
    run.add_argument('--output', type=Path, default=Path('artifacts/macos-test-shards'))
    gate = sub.add_parser('aggregate')
    gate.add_argument('--input', type=Path, required=True)
    gate.add_argument('--platform', choices=PLATFORMS, action='append', required=True)
    gate.add_argument('--source', required=True)
    gate.add_argument('--report', type=Path, required=True)
    gate.add_argument('--candidate-validation', action=argparse.BooleanOptionalAction)
    run.add_argument('--shard-count', type=int, default=SHARD_COUNT)
    gate.add_argument('--shard-count', type=lambda count: None if count == 'auto' else int(count), default=SHARD_COUNT)
    args = parser.parse_args()
    try:
        if args.action == 'run':
            return int(not run_worker(args.shard, args.platform, args.source, args.output,
                                      args.candidate_validation, args.shard_count))
        result = aggregate(args.input, args.platform, args.source, args.shard_count, args.candidate_validation)
    except Exception as exc:
        result = dict(passed=False, error=str(exc))
    if args.action == 'aggregate':
        write_json(args.report, result)
    print(json.dumps(result), flush=True)
    return int(not result['passed'])


if __name__ == '__main__':
    raise SystemExit(main())
