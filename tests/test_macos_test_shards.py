"""Native inventory/sharding/gate contracts; no full .NET suite or GUI needed."""
from contextlib import redirect_stderr, redirect_stdout
import copy
from datetime import datetime
import importlib.util
import io
import json
import os
from pathlib import Path
import tempfile
import unittest
from unittest import mock
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
SPEC = importlib.util.spec_from_file_location('mac_shards', ROOT / 'scripts/run-macos-test-shards.py')
runner = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(runner)
SOURCE = 'a' * 40
OK = dict(timeout=False, exit_code=0, cleanup=dict(complete=True))


def inventory():
    # Each class stays on one worker, including all theory rows/methods.
    return [dict(id=f'{i}-{j}', method=f'Example.C{i:02}.Theory', deferred=False)
            for i in range(16) for j in range(1 + i % 3)]


def stability_cases():
    cls = 'MeowChan.DesktopTests.StabilityRunnerHostTests'
    methods = [('HappyPathRunsThreeBoardsWithNineGetsAndSurvivesTheOfflinePhase', 2),
               ('AnUnexpectedCatalogResponseStopsTheChanAfterOneRequestAndLaterBoardsAreNotRun', 4),
               ('AnIntegrityMismatchIsAFailureWithoutAnExceptionAndOtherBoardsStillRun', 2)]
    methods.extend((f'Fact{i}', 1) for i in range(15))
    return [dict(id=f'{method}-{i}', method=f'{cls}.{method}', deferred=False)
            for method, count in methods for i in range(count)]


def write_trx(path, cases):
    root = ET.Element('TestRun')
    results = ET.SubElement(root, 'Results')
    definitions = ET.SubElement(root, 'TestDefinitions')
    for i, case in enumerate(cases):
        test = ET.SubElement(definitions, 'UnitTest', id=case['id'])
        cls, method = case['method'].rsplit('.', 1)
        ET.SubElement(test, 'TestMethod', className=cls, name=method)
        for j in range(2 if case['deferred'] else 1):
            ET.SubElement(results, 'UnitTestResult', testId=case['id'], executionId=f'{i}-{j}',
                          testName='Runtime-random (commas, ") | FullyQualifiedName=Other.Test', outcome='Passed')
    summary = ET.SubElement(root, 'ResultSummary', outcome='Completed')
    ET.SubElement(summary, 'Counters', total=str(len(results)), passed=str(len(results)), executed=str(len(results)),
                  **{k: '0' for k in ('failed', 'error', 'timeout', 'aborted', 'notRunnable', 'disconnected', 'inProgress', 'pending')})
    path.parent.mkdir(parents=True, exist_ok=True)
    ET.ElementTree(root).write(path)
    return root


class ShardTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)

    def test_partition_covers_every_method_once_and_keeps_classes_atomic(self):
        cases = inventory() + [dict(id='extra', method='Example.C01.Another', deferred=True)]
        bins = runner.partition(cases)
        flat = [m for b in bins for m in b]
        self.assertEqual(8, len(bins))
        self.assertTrue(all(bins))
        self.assertEqual(len(flat), len(set(flat)))
        self.assertEqual(set(flat), {c['method'] for c in cases})
        self.assertEqual(bins, runner.partition(list(reversed(cases))))
        self.assertEqual(next(i for i, b in enumerate(bins) if 'Example.C01.Theory' in b),
                         next(i for i, b in enumerate(bins) if 'Example.C01.Another' in b))

    def test_native_sixteen_reserves_the_complete_stability_class_and_balances_the_rest(self):
        stability = stability_cases()
        other = inventory() + [dict(id='similar', method='MeowChan.DesktopTests.OtherStabilityRunnerHostTests.Fact',
                                    deferred=False)]
        cases = other + stability
        bins = runner.partition(cases, shard_count=16, native=True)
        expected = sorted({case['method'] for case in stability})
        self.assertEqual(expected, bins[-1])
        self.assertEqual(runner.partition(other, shard_count=15), bins[:-1])
        self.assertEqual(bins, runner.partition(cases[::-1], shard_count=16, native=True))
        allocated = [case['id'] for shard in bins for case in cases if case['method'] in shard]
        self.assertEqual(sorted(case['id'] for case in cases), sorted(allocated))
        self.assertEqual(23, sum(case['method'] in bins[-1] for case in cases))
        path = self.root / 'stability.runsettings'
        runner.write_settings(path, bins[-1])
        self.assertEqual('|'.join(f'FullyQualifiedName={method}' for method in expected),
                         ET.parse(path).findtext('./RunConfiguration/TestCaseFilter'))
        self.assertEqual(runner.partition(cases, shard_count=12),
                         runner.partition(cases, shard_count=12, native=True))
        self.assertEqual(runner.partition(other, shard_count=16),
                         runner.partition(other, shard_count=16, native=True))
        shape = runner.inventory_shape(cases)
        self.assertNotEqual(runner.plan_digest(shape, 16), runner.plan_digest(shape, 16, native=True))
        self.assertEqual(runner.plan_digest(shape, 12), runner.plan_digest(shape, 12, native=True))

    def test_measured_low_row_costs_are_separated_and_growth_has_fallback(self):
        profile = dict(fallback_case_ms=10, classes={
            'Example.C00': dict(milliseconds=10000, cases=1),
            'Example.C01': dict(milliseconds=9000, cases=2)})
        cases = inventory()
        bins = runner.partition(cases, profile)
        self.assertNotEqual(next(i for i, b in enumerate(bins) if 'Example.C00.Theory' in b),
                            next(i for i, b in enumerate(bins) if 'Example.C01.Theory' in b))
        self.assertEqual(bins, runner.partition(list(reversed(cases)), profile))
        weights = runner.class_weights(cases, profile)
        self.assertEqual(30, weights['Example.C02'])  # Unseen class: three rows.
        cases.append(dict(id='new', method='Example.C01.New', deferred=True))
        self.assertEqual(13500, runner.class_weights(cases, profile)['Example.C01'])
        self.assertEqual(9000, runner.class_weights(cases[:1] + [cases[1]], profile)['Example.C01'])

    def test_plan_digest_binds_timing_profile_and_gate_rejects_changed_weights(self):
        shape = runner.inventory_shape(inventory())
        before = runner.plan_digest(shape)
        self.matrix()
        profile = copy.deepcopy(runner.timing_profile())
        profile['fallback_case_ms'] += 1
        with mock.patch.object(runner, 'timing_profile', return_value=profile):
            self.assertNotEqual(before, runner.plan_digest(shape))
            with self.assertRaisesRegex(ValueError, 'Plan digest mismatch'):
                runner.aggregate(self.root, ['macos-15'], SOURCE)

    def test_invalid_timing_profile_fails_closed(self):
        profile = runner.timing_profile()
        invalid = [dict(profile, schema=99), dict(profile, classes={}),
                   dict(profile, fallback_case_ms=0), dict(profile, fallback_case_ms=True),
                   dict(profile, classes={'N.Class': dict(milliseconds=-1, cases=2)}),
                   dict(profile, classes={'N.Class': dict(milliseconds=1, cases=0)})]
        for value in invalid:
            with self.subTest(value=str(value)[:50]), \
                 mock.patch.object(Path, 'read_text', return_value=json.dumps(value)), \
                 self.assertRaises(ValueError):
                runner.timing_profile()

    def test_checked_in_measured_profile_balances_full_class_inventory(self):
        profile = runner.timing_profile()
        cases = [dict(id=f'{name}-{i}', method=name + '.Measured', deferred=False)
                 for name, entry in profile['classes'].items() for i in range(entry['cases'])]
        weights = runner.class_weights(cases, profile)
        bins = runner.partition(cases, profile)
        flat = [method for shard in bins for method in shard]
        self.assertEqual(len(profile['classes']), len(flat))
        self.assertEqual(len(flat), len(set(flat)))
        self.assertEqual({c['method'] for c in cases}, set(flat))
        loads = [sum(weights[m.rsplit('.', 1)[0]] for m in shard) for shard in bins]
        peak = max(loads)
        self.assertLess(peak - min(loads), 1000)
        # The last (lightest) class on the busiest shard went to a least-loaded
        # shard. Its weight bounds how far that final load can exceed the mean.
        last_weight = min(weights[method.rsplit('.', 1)[0]] for method in bins[loads.index(peak)])
        self.assertLessEqual(len(bins) * peak, sum(weights.values()) + (len(bins) - 1) * last_weight)

    def test_measured_partition_avoids_equal_case_count_weight_trap(self):
        weights = {'Example.A': 8000, 'Example.B': 2000, 'Example.C': 8000, 'Example.D': 2000}
        profile = dict(fallback_case_ms=1, classes={name: dict(milliseconds=weight, cases=1)
                                                    for name, weight in weights.items()})
        cases = [dict(id=name, method=name + '.Measured', deferred=False) for name in weights]
        bins = runner.partition(cases, profile, shard_count=2)
        self.assertCountEqual([case['method'] for case in cases], [method for shard in bins for method in shard])
        loads = [sum(weights[method.rsplit('.', 1)[0]] for method in shard) for shard in bins]
        # Equal case counts give the retired planner alphabetical round robin.
        # That puts A and C together for a 16 s peak while LPT reaches 10 s.
        alphabetical = sorted(weights)
        count_peak = max(sum(weights[name] for name in alphabetical[lane::2]) for lane in range(2))
        self.assertEqual([10000, 10000], loads)
        self.assertLess(10 * max(loads), 7 * count_peak)

    def test_empty_or_invalid_inventory_fails_instead_of_running_unfiltered(self):
        for cases in ([], inventory()[:1], inventory() + inventory()[:1],
                      [dict(id='evil', method='X.Y|FullyQualifiedName~Any', deferred=False)]):
            with self.subTest(cases=cases[:1]), self.assertRaises(ValueError):
                runner.partition(cases)
        with self.assertRaises(ValueError):
            runner.write_settings(self.root / 'bad.xml', [])

    def test_settings_uses_exact_fqns_in_a_file_not_display_name_or_substring(self):
        path = self.root / 'filter.runsettings'
        runner.write_settings(path, ['N.Type.Test', 'N.Type.TestLong'])
        root = ET.parse(path).getroot()
        self.assertEqual('FullyQualifiedName=N.Type.Test|FullyQualifiedName=N.Type.TestLong',
                         root.find('./RunConfiguration/TestCaseFilter').text)
        self.assertEqual('1', root.find('./RunConfiguration/MaxCpuCount').text)

    def discovery_log(self, *, aborted=False, total=2, complete=True):
        tests = []
        for i in range(2):
            tests.append(dict(Id=f'id-{i}', FullyQualifiedName='N.Class.Test', DisplayName=f'random({i}, )',
                              ExecutorUri='executor://xunit/VsTestRunner2/netcoreapp',
                              Properties=[dict(Key=dict(Id='XunitTestCase'), Value=':F:Class:Test')]))
        messages = [dict(MessageType='TestDiscovery.TestFound', Payload=tests[:1])]
        if complete:
            messages.append(dict(MessageType='TestDiscovery.Completed', Payload=dict(
                IsAborted=aborted, TotalTests=total, LastDiscoveredTests=tests[1:], FullyDiscoveredSources=['X.dll'])))
        path = self.root / 'discovery.log'
        path.write_text('\n'.join('prefix TestRequestSender.OnDiscoveryMessageReceived: Received message: ' + json.dumps(m)
                                  for m in messages))
        return path

    def test_discovery_accounts_for_batches_and_final_batch_without_parsing_display(self):
        cases = runner.discovery_inventory(self.discovery_log())
        self.assertEqual(['id-0', 'id-1'], [c['id'] for c in cases])
        self.assertEqual({'N.Class.Test'}, {c['method'] for c in cases})

    def test_duplicate_ids_fail_closed_and_preserve_compact_rejected_evidence(self):
        for other_method in ('N.Class.Test', 'N.Other.Test'):
            with self.subTest(other_method=other_method):
                path = self.discovery_log()
                lines = path.read_text().splitlines()
                lines[1] = lines[1].replace('id-1', 'id-0').replace('N.Class.Test', other_method)
                path.write_text('\n'.join(lines))
                evidence = self.root / 'discovery-inventory.json'
                with self.assertRaisesRegex(ValueError, "Duplicate discovery testId 'id-0'.*N.Class.Test"):
                    runner.discovery_inventory(path, evidence)
                cases = json.loads(evidence.read_text())
                self.assertEqual(['id-0', 'id-0'], [c['id'] for c in cases])
                self.assertEqual(other_method, cases[1]['method'])
                self.assertNotIn('DisplayName', evidence.read_text())
                self.assertNotIn('XunitTestCase', evidence.read_text())
                path.write_bytes(b'x' * (9 * 1024 * 1024))
                runner.watchdog.bound_evidence(self.root)
                self.assertEqual(cases, json.loads(evidence.read_text()))
                self.assertTrue(path.read_bytes().startswith(b'[Evidence truncated;'))

    def test_identical_display_names_are_not_duplicate_identities(self):
        path = self.discovery_log()
        path.write_text(path.read_text().replace('random(1, )', 'random(0, )'))
        self.assertEqual(2, len(runner.discovery_inventory(path)))

    def test_keyboard_alias_rows_keep_all_eight_distinct_name_inputs(self):
        source = (ROOT / 'tests/MeowChan.DesktopTests/BooruHitKeyboardTests.cs').read_text()
        theory = source[source.index('    [Theory]'):source.index('    [Fact]')]
        import re
        names = re.findall(r'InlineData\(nameof\(Avalonia.Input.Key.(\w+)\)', theory)
        self.assertEqual(['Up', 'Down', 'Home', 'End', 'Enter', 'Return', 'Left', 'Space'], names)
        self.assertIn('string keyName, string expected', theory)
        self.assertIn('Enum.Parse<Key>(keyName)', theory)

    def test_discovery_requires_real_nonaborted_complete_inventory(self):
        for kwargs in (dict(aborted=True), dict(total=3), dict(complete=False)):
            with self.subTest(kwargs=kwargs), self.assertRaises(ValueError):
                runner.discovery_inventory(self.discovery_log(**kwargs))

    def coverage(self, change=None, *, cases=None):
        cases = cases or inventory()
        path = self.root / 'results/tests.trx'
        root = write_trx(path, cases)
        if change:
            change(root)
            ET.ElementTree(root).write(path)
        return runner.trx_coverage(path.parent, cases, sorted({c['method'] for c in cases}))

    def test_runtime_rows_match_case_ids_and_methods_not_random_display_strings(self):
        result = self.coverage()
        self.assertTrue(result['passed'])
        self.assertEqual(len(inventory()), result['runtime_rows'])

    def test_deferred_theory_rows_share_case_id_but_have_distinct_execution_ids(self):
        cases = [dict(id='deferred', method='N.Class.Deferred', deferred=True)]
        self.assertEqual(2, self.coverage(cases=cases)['runtime_rows'])
        cases[0]['deferred'] = False
        def duplicate(root):
            row = copy.deepcopy(root.find('./Results/UnitTestResult'))
            row.set('executionId', 'another')
            root.find('./Results').append(row)
            for key in ('total', 'passed', 'executed'):
                root.find('./ResultSummary/Counters').set(key, '2')
        with self.assertRaises(ValueError):
            self.coverage(duplicate, cases=cases)

    def test_missing_extra_duplicate_empty_failed_or_incomplete_results_fail_closed(self):
        def remove(root):
            results = root.find('Results')
            results.remove(results[0])
        mutations = [remove,
                     lambda r: r.find('Results').clear(),
                     lambda r: r.find('./Results/UnitTestResult').set('testId', 'unassigned'),
                     lambda r: r.find('./Results/UnitTestResult').set('outcome', 'Failed'),
                     lambda r: r.find('./ResultSummary').set('outcome', 'Aborted'),
                     lambda r: r.find('./TestDefinitions/UnitTest/TestMethod').set('name', 'Wrong'),
                     lambda r: r.find('./Results')[1].set('executionId', r.find('./Results')[0].get('executionId'))]
        for mutate in mutations:
            with self.subTest(mutate=mutate), self.assertRaises(ValueError):
                self.coverage(mutate)

    def test_only_explicit_skips_are_accounted_not_silent_nonexecution(self):
        def skip(root):
            row = root.find('./Results/UnitTestResult')
            row.set('outcome', 'NotExecuted')
            counters = root.find('./ResultSummary/Counters')
            counters.set('passed', str(len(inventory()) - 1))
            counters.set('executed', str(len(inventory()) - 1))
            return row
        with self.assertRaises(ValueError):
            self.coverage(skip)
        def explicit(root):
            output = ET.SubElement(skip(root), 'Output')
            ET.SubElement(ET.SubElement(output, 'ErrorInfo'), 'Message').text = 'Existing opt-in fixture'
        self.assertEqual(1, self.coverage(explicit)['explicit_skips'])

    def test_missing_or_multiple_or_truncated_trx_cannot_pass(self):
        cases = inventory()
        for payload in (None, '<TestRun>'):
            path = self.root / 'tests.trx'
            if payload:
                path.write_text(payload)
            with self.assertRaises((ValueError, ET.ParseError)):
                runner.trx_coverage(self.root, cases, [c['method'] for c in cases])
        write_trx(self.root / 'a.trx', cases)
        write_trx(self.root / 'b.trx', cases)
        with self.assertRaises(ValueError):
            runner.trx_coverage(self.root, cases, [c['method'] for c in cases])

    def matrix(self, platforms=('macos-15',), count=8, desktop_cases=None):
        core = runner.validate_inventory(inventory())
        desktop = runner.validate_inventory(desktop_cases) if desktop_cases is not None else core
        plans = {name: (cases, runner.partition(cases, shard_count=count, native=True))
                 for name, cases in (('core', core), ('desktop', desktop))}
        for platform in platforms:
            for shard in range(1, count + 1):
                directory = self.root / platform / f'shard-{shard:02}'
                suites = []
                for name, _ in runner.watchdog.PROJECTS:
                    cases, bins = plans[name]
                    assigned = bins[shard - 1]
                    target = directory / name / 'run/results'
                    write_trx(target / 'tests.trx', [c for c in cases if c['method'] in assigned])
                    suites.append(dict(name=name, passed=True, budget_seconds=300 if name == 'core' else 600,
                                       discovery=dict(OK, budget_seconds=60), run=dict(OK, budget_seconds=250),
                                       inventory=cases, inventory_sha256=runner.digest(cases), assigned=assigned,
                                       plan_sha256=runner.plan_digest(runner.inventory_shape(cases), count, native=True),
                                       coverage=runner.trx_coverage(target, cases, assigned)))
                runner.write_json(directory / 'manifest.json', dict(schema=1, shard=shard, shard_count=count,
                    platform=platform, architecture=runner.ARCHITECTURES[platform], source=SOURCE, candidate=False, suites=suites, passed=True))

    def test_candidate_desktop_can_use_only_the_remaining_time_after_core(self):
        self.assertEqual(390, runner.suite_budget('core', True, []))
        self.assertEqual(600, runner.suite_budget('desktop', False, []))
        for seconds, expected in [(119.62, 1680), (120, 1679), (389.99, 1410), (390.2, 1410)]:
            with self.subTest(seconds=seconds):
                core = dict(passed=True, seconds=seconds, discovery=dict(seconds=10), run=dict(seconds=100))
                self.assertEqual(expected, runner.suite_budget('desktop', True, [core]))
        self.assertEqual(1410, runner.suite_budget('desktop', True, [dict(passed=False, seconds=1)]))
        for invalid in [None, 0, -1, True, '1', float('nan'), float('inf')]:
            with self.subTest(seconds=invalid), self.assertRaisesRegex(ValueError, 'Invalid core duration'):
                runner.suite_budget('desktop', True, [dict(passed=True, seconds=invalid)])
        with self.assertRaisesRegex(ValueError, 'Inconsistent core duration'):
            runner.suite_budget('desktop', True, [dict(passed=True, seconds=110, discovery=dict(seconds=12), run=dict(seconds=100))])

    def test_candidate_gate_recomputes_desktop_deadline_from_core_duration(self):
        self.matrix()
        for path in self.root.rglob('manifest.json'):
            data = json.loads(path.read_text())
            data['candidate'] = True
            core, desktop = data['suites']
            core.update(budget_seconds=390, seconds=310.5)
            core['discovery']['seconds'] = 35
            core['run']['seconds'] = 240
            desktop.update(budget_seconds=1489)
            runner.write_json(path, data)
        self.assertTrue(runner.aggregate(self.root, ['macos-15'], SOURCE, 8, candidate=True)['passed'])
        desktop['budget_seconds'] += 1
        runner.write_json(path, data)
        with self.assertRaisesRegex(ValueError, 'deadline'):
            runner.aggregate(self.root, ['macos-15'], SOURCE, 8, candidate=True)

    def test_aggregate_requires_both_suites_and_all_eight_native_workers_per_platform(self):
        self.matrix(runner.PLATFORMS)
        result = runner.aggregate(self.root, list(runner.PLATFORMS), SOURCE)
        self.assertTrue(result['passed'])
        self.assertEqual(4, len(result['coverage']))
        (self.root / 'macos-15/shard-08/manifest.json').unlink()
        with self.assertRaises(ValueError):
            runner.aggregate(self.root, list(runner.PLATFORMS), SOURCE)

    def test_gate_requires_identical_inventory_and_plan_across_native_architectures(self):
        arm, intel = runner.PLATFORMS
        self.matrix((arm,))
        self.matrix((intel,), desktop_cases=inventory() + stability_cases())
        self.assertTrue(runner.aggregate(self.root / arm, [arm], SOURCE)['passed'])
        self.assertTrue(runner.aggregate(self.root / intel, [intel], SOURCE)['passed'])
        with self.assertRaisesRegex(ValueError, 'Workers disagree on native inventory: macos-15-intel/desktop'):
            runner.aggregate(self.root, [arm, intel], SOURCE)

    def test_ninth_worker_is_required_with_new_shard_count(self):
        self.matrix(count=9)
        self.assertTrue(runner.aggregate(self.root, ['macos-15'], SOURCE, 9, candidate=False)['passed'])
        with self.assertRaisesRegex(ValueError, 'Wrong timeout profile'):
            runner.aggregate(self.root, ['macos-15'], SOURCE, 9, candidate=True)
        (self.root / 'macos-15/shard-09/manifest.json').unlink()
        with self.assertRaisesRegex(ValueError, 'Missing/extra workers'):
            runner.aggregate(self.root, ['macos-15'], SOURCE, 9)

    def test_extended_native_gate_requires_worker_sixteen_and_preserves_candidate_bound(self):
        stability = stability_cases()
        self.matrix(runner.PLATFORMS, count=16, desktop_cases=inventory() + stability)
        result = runner.aggregate(self.root, list(runner.PLATFORMS), SOURCE, 16, candidate=False)
        self.assertTrue(result['passed'])
        self.assertEqual(4, len(result['coverage']))
        worker = self.root / 'macos-15-intel/shard-16'
        path = worker / 'manifest.json'
        manifest = json.loads(path.read_text())
        desktop = manifest['suites'][1]
        self.assertEqual(sorted({case['method'] for case in stability}), desktop['assigned'])
        self.assertEqual(23, desktop['coverage']['discovered_cases'])
        trx = worker / 'desktop/run/results/tests.trx'
        original = trx.read_bytes()
        write_trx(trx, stability[1:])
        with self.assertRaisesRegex(ValueError, 'TRX definition inventory differs'):
            runner.aggregate(self.root, list(runner.PLATFORMS), SOURCE, 16, candidate=False)
        trx.write_bytes(original)
        with self.assertRaisesRegex(ValueError, 'Invalid shard count'):
            runner.aggregate(self.root, list(runner.PLATFORMS), SOURCE, 16, candidate=True)
        path.unlink()
        with self.assertRaisesRegex(ValueError, 'Missing/extra workers'):
            runner.aggregate(self.root, list(runner.PLATFORMS), SOURCE, 16, candidate=False)

    def test_aggregate_rejects_source_inventory_assignment_status_and_suite_tampering(self):
        mutations = [lambda m: m.update(source='b'*40), lambda m: m.update(passed=False),
                     lambda m: m['suites'].pop(), lambda m: m['suites'][0].update(assigned=[]),
                     lambda m: m['suites'][0]['inventory'].pop(),
                     lambda m: m['suites'][0].update(run=dict(OK, timeout=True)),
                     lambda m: m['suites'][0].update(run=dict(OK, cleanup=dict(complete=False)))]
        self.matrix()
        path = self.root / 'macos-15/shard-01/manifest.json'
        original = path.read_text()
        for mutate in mutations:
            m = json.loads(original)
            mutate(m)
            runner.write_json(path, m)
            with self.subTest(mutate=mutate), self.assertRaises(ValueError):
                runner.aggregate(self.root, ['macos-15'], SOURCE)
        path.write_text(original)
        # A lying passed boolean must not hide missing runtime evidence.
        next((path.parent / 'core/run/results').glob('*.trx')).unlink()
        with self.assertRaises(ValueError):
            runner.aggregate(self.root, ['macos-15'], SOURCE)

    def test_native_theory_argument_case_ids_may_differ_between_workers_not_methods_or_counts(self):
        self.matrix()
        directory = self.root / 'macos-15/shard-02'
        path = directory / 'manifest.json'
        manifest = json.loads(path.read_text())
        for suite in manifest['suites']:
            for case in suite['inventory']:
                case['id'] = 'different-native-temp-argument-' + case['id']
            suite['inventory_sha256'] = runner.digest(suite['inventory'])
            target = directory / suite['name'] / 'run/results'
            write_trx(target / 'tests.trx', [c for c in suite['inventory'] if c['method'] in suite['assigned']])
            suite['coverage'] = runner.trx_coverage(target, suite['inventory'], suite['assigned'])
        runner.write_json(path, manifest)
        self.assertTrue(runner.aggregate(self.root, ['macos-15'], SOURCE)['passed'])
        # Same method names but missing theory rows is NOT a matching inventory.
        suite = manifest['suites'][0]
        suite['inventory'].pop()
        suite['inventory_sha256'] = runner.digest(suite['inventory'])
        runner.write_json(path, manifest)
        with self.assertRaises(ValueError):
            runner.aggregate(self.root, ['macos-15'], SOURCE)

    def test_aggregate_rejects_duplicate_workers(self):
        self.matrix()
        first = self.root / 'macos-15/shard-01/manifest.json'
        runner.write_json(self.root / 'duplicate/manifest.json', json.loads(first.read_text()))
        with self.assertRaises(ValueError):
            runner.aggregate(self.root, ['macos-15'], SOURCE)

    def test_deadline_exit_zero_is_not_success_and_old_budgets_remain(self):
        self.assertFalse(runner.process_passed(dict(OK, timeout=True)))
        self.assertEqual((300, 600, 390, 1410), (runner.watchdog.STANDARD_CORE_TIMEOUT,
                         runner.watchdog.STANDARD_DESKTOP_TIMEOUT, runner.watchdog.CANDIDATE_CORE_TIMEOUT,
                         runner.watchdog.CANDIDATE_DESKTOP_TIMEOUT))

    def test_discovery_time_is_deducted_from_execution_deadline(self):
        project = self.root / 'Probe.csproj'
        assembly = self.root / 'bin/Release/net10.0/Probe.dll'
        assembly.parent.mkdir(parents=True)
        assembly.touch()
        output = self.root / 'out'
        def run(name, command, target, timeout):
            target.mkdir(parents=True)
            return OK
        with mock.patch.object(runner.watchdog, 'run_one', side_effect=run) as invoke, \
             mock.patch.object(runner, 'discovery_inventory', return_value=inventory()), \
             mock.patch.object(runner, 'trx_coverage', return_value=dict(passed=True)), \
             mock.patch.object(runner.time, 'monotonic', side_effect=[0, 12, 14]):
            result = runner.run_suite('core', str(project), output, 1, 300)
        self.assertTrue(result['passed'], result)
        self.assertEqual(60, invoke.call_args_list[0].args[-1])
        self.assertEqual(288, invoke.call_args_list[1].args[-1])
        self.assertIn('--settings', invoke.call_args_list[1].args[1])

    def test_desktop_execution_timeout_reports_last_transitions_and_pre_cleanup_processes(self):
        project = self.root / 'Probe.csproj'
        assembly = self.root / 'bin/Release/net10.0/Probe.dll'
        assembly.parent.mkdir(parents=True)
        assembly.touch()
        cases = [dict(id=f'00000000-0000-0000-0000-{i:012}', method=f'Example.{name}.Test', deferred=deferred)
                 for i, (name, deferred) in enumerate((('Finished', False), ('Theory', True), ('Open', False)))]
        finished, theory, pending = (case['id'] for case in cases)

        def run(name, command, target, timeout):
            target.mkdir(parents=True)
            if name == 'discovery':
                return dict(OK, seconds=9)
            snapshot = target / 'processes.txt'
            snapshot.write_text('50 1 50 S 09:48 dotnet test\n51 50 50 R 09:47 testhost\n'
                                '52 50 50 Z+ 00:01 defunct\n53 1 53 R 00:03 unrelated\n', encoding='utf-8')
            cutoff = datetime(2026, 12, 8, 12, 26, 30).timestamp()
            os.utime(snapshot, (cutoff, cutoff))
            transitions = [(0, finished, 'started.'), (1, finished, 'completed'),
                           (2, theory, 'started.'), (3, theory, 'completed'),
                           (4, pending, 'started.'), (31, pending, 'completed')]
            trace = target / 'vstest-diag.datacollector.26-12-08.log'
            trace.write_text(''.join(f'TpTrace Information: 0 : 51, 4, 2026/12/08, 12:26:{second:02}.000, '
                                     f"123, datacollector.dll, DataCollectionTestCaseEventHandler: Test case "
                                     f"'Display(arg: private-data) - {identity}' {event}\n"
                                     for second, identity, event in transitions), encoding='utf-8')
            return dict(OK, timeout=True, pid=50)

        with mock.patch.object(runner.watchdog, 'run_one', side_effect=run), \
             mock.patch.object(runner, 'discovery_inventory', return_value=cases), \
             mock.patch.object(runner.time, 'monotonic', side_effect=[0, 12, 613]):
            report = runner.run_suite('desktop', project, self.root / 'out', 1, 600, shard_count=1)
        self.assertFalse(report['passed'], report)
        self.assertEqual('Test process failed/timed out/left children', report['error'])
        self.assertEqual(9, report['discovery']['seconds'])
        self.assertEqual(588, report['remaining_seconds_after_discovery'])
        diagnostics = report['failure_diagnostics']
        self.assertEqual('execution', diagnostics['phase'])
        live = diagnostics['live_processes_at_timeout']
        self.assertEqual('2026/12/08, 12:26:30.000', live['at'])
        self.assertEqual(2, live['count'])
        self.assertEqual([50, 51], [p['pid'] for p in live['processes']])
        progress = diagnostics['test_progress']
        self.assertEqual('Example.Open', progress['last_started_class'])
        self.assertEqual('Example.Finished', progress['last_completed_class'])
        self.assertEqual('Example.Theory.Test', progress['last_completed_test']['method'])
        self.assertEqual(1, progress['open_test_count'])
        self.assertEqual([dict(method='Example.Open.Test', case_id=pending, at='2026/12/08, 12:26:04.000')],
                         progress['open_tests'])
        self.assertNotIn('private-data', json.dumps(diagnostics))

    def test_timeout_distinguishes_empty_process_snapshot_from_missing_inventory(self):
        result = dict(OK, timeout=True, pid=50)
        diagnostics = runner.desktop_failure_diagnostics('discovery', self.root, result)
        self.assertIsNone(diagnostics['live_processes_at_timeout'])
        (self.root / 'processes.txt').write_text('\n', encoding='utf-8')
        diagnostics = runner.desktop_failure_diagnostics('discovery', self.root, result)
        self.assertEqual(0, diagnostics['live_processes_at_timeout']['count'])
        self.assertEqual([], diagnostics['live_processes_at_timeout']['processes'])
        self.assertIsNone(diagnostics['test_progress'])

    def test_worker_logs_deduplicated_failures_and_missing_trx_without_private_output(self):
        project = self.root / 'Probe.csproj'
        assembly = self.root / 'bin/Release/net10.0/Probe.dll'
        assembly.parent.mkdir(parents=True)
        assembly.touch()
        cases = [dict(id=str(i), method=f'Example.Tests.Test{i:02}', deferred=i == 0) for i in range(12)]
        other_cases = [dict(id=f'other-{i}', method=f'Example.Other{i}.Test', deferred=False) for i in range(7)]
        source = 'tests/MeowChan.Tests/ProfileDatabaseDrainTests.cs'
        private = 'private-assertion-data'
        output = self.root / 'out'
        original_trx = None

        def run(name, command, target, timeout):
            nonlocal original_trx
            target.mkdir(parents=True)
            if name == 'discovery':
                return dict(OK, command=command)
            if name == 'core':
                path = target / 'results/tests.trx'
                root = write_trx(path, cases)
                for row in root.findall('./Results/UnitTestResult'):
                    row.set('outcome', 'Failed')
                    row.set('testName', private)
                    error_info = ET.SubElement(ET.SubElement(row, 'Output'), 'ErrorInfo')
                    ET.SubElement(error_info, 'Message').text = private
                    if row.get('executionId') == '0-1':
                        ET.SubElement(error_info, 'StackTrace').text = (
                            f'/private/{private}.cs(40,0): at Example.Dependency.Load()\n'
                            f'/_/{source}(41,0): at Example.Tests.Test00({private})')
                ET.ElementTree(root).write(path)
                original_trx = path.read_bytes()
            return dict(OK, exit_code=7, command=command, error=private)

        projects = (('core', project), ('desktop', project))
        with mock.patch.object(runner.sys, 'platform', 'darwin'), \
             mock.patch.object(runner.host_platform, 'machine', return_value='arm64'), \
             mock.patch.object(runner.subprocess, 'check_output', return_value=SOURCE), \
             mock.patch.object(runner.watchdog, 'PROJECTS', projects), \
             mock.patch.object(runner.watchdog, 'run_one', side_effect=run), \
             mock.patch.object(runner, 'discovery_inventory', return_value=cases + other_cases), \
             redirect_stdout(io.StringIO()) as stdout, redirect_stderr(io.StringIO()) as stderr:
            self.assertFalse(runner.run_worker(1, 'macos-15', SOURCE, output))

        job_log = stdout.getvalue() + stderr.getvalue()
        self.assertIn('"exit_code": 7', job_log)
        self.assertIn('core: failed methods=12 cases=13 unmapped_cases=0', job_log)
        self.assertEqual(1, job_log.count('Example.Tests.Test00'))
        self.assertIn(f'Test00 case=2 outcome=Failed failed_cases=2 frame={source}:41', job_log)
        self.assertIn('Example.Tests.Test11 case=1 outcome=Failed failed_cases=1 frame=unavailable', job_log)
        self.assertIn('desktop: TRX unavailable', job_log)
        for forbidden in (str(self.root), private, 'Runtime-random', 'execution=0-1'):
            self.assertNotIn(forbidden, job_log)
        manifest = json.loads((output / 'shard-01/manifest.json').read_text())
        self.assertEqual(private, manifest['suites'][0]['run']['error'])
        self.assertEqual(original_trx, (output / 'shard-01/core/run/results/tests.trx').read_bytes())

    def test_failure_log_text_budget_counts_every_omitted_method(self):
        root = ET.Element('TestRun')
        results = ET.SubElement(root, 'Results')
        methods = {str(i): f'Example.Tests.{"LongName" * 28}{i:02}' for i in range(80)}
        for identity in methods:
            ET.SubElement(results, 'UnitTestResult', testId=identity, outcome='Failed')
        details = runner.trx_failure_details(root, methods, self.root)
        lines = runner.failure_log_lines('desktop', details)
        shown = len(lines) - 2
        self.assertGreater(shown, 10)
        self.assertLess(shown, len(methods))
        self.assertEqual(f'desktop: ... omitted_methods={len(methods) - shown}', lines[-1])
        self.assertLessEqual(len('\n'.join(lines) + '\n'), runner.MAX_FAILURE_LOG_CHARS)

    def test_worker_continues_after_core_failure_and_refuses_stale_result_reuse(self):
        def run(name, project, directory, shard, budget, shard_count):
            return dict(name=name, passed=name == 'desktop')
        with mock.patch.object(runner.sys, 'platform', 'darwin'), \
             mock.patch.object(runner.host_platform, 'machine', return_value='arm64'), \
             mock.patch.object(runner.subprocess, 'check_output', return_value=SOURCE + '\n'), \
             mock.patch.object(runner, 'run_suite', side_effect=run) as suites:
            self.assertFalse(runner.run_worker(1, 'macos-15', SOURCE, self.root))
            self.assertEqual(['core', 'desktop'], [call.args[0] for call in suites.call_args_list])
            self.assertEqual([300, 600], [call.args[-2] for call in suites.call_args_list])
            self.assertEqual([8, 8], [call.args[-1] for call in suites.call_args_list])
            with self.assertRaises(FileExistsError):
                runner.run_worker(1, 'macos-15', SOURCE, self.root)
        manifest = json.loads((self.root / 'shard-01/manifest.json').read_text())
        self.assertFalse(manifest['passed'])
        self.assertEqual(2, len(manifest['suites']))

    def test_worker_rejects_non_native_architecture(self):
        with mock.patch.object(runner.sys, 'platform', 'linux'), self.assertRaises(ValueError):
            runner.run_worker(1, 'macos-15', SOURCE, self.root)
        with mock.patch.object(runner.sys, 'platform', 'darwin'), \
             mock.patch.object(runner.host_platform, 'machine', return_value='x86_64'), self.assertRaises(ValueError):
            runner.run_worker(1, 'macos-15', SOURCE, self.root)

    def test_trx_and_inventory_are_never_truncated_for_artifact_budget(self):
        size = 8 * 1024 * 1024 + 1
        for name in ('proof.trx', 'manifest.json', 'shard.runsettings', 'console.log'):
            (self.root / name).write_bytes(b'x' * size)
        runner.watchdog.bound_evidence(self.root)
        for name in ('proof.trx', 'manifest.json', 'shard.runsettings'):
            self.assertEqual(size, (self.root / name).stat().st_size)
        self.assertTrue((self.root / 'console.log').read_bytes().startswith(b'[Evidence truncated;'))


if __name__ == '__main__':
    unittest.main()
