import importlib.util
import json
from pathlib import Path
import tempfile
import unittest
from types import SimpleNamespace

spec = importlib.util.spec_from_file_location('gui', Path(__file__).resolve().parents[1] / 'scripts/run-gui-ci-scenes.py')
gui = importlib.util.module_from_spec(spec)
spec.loader.exec_module(gui)

EXPECTED_FAMILIES = {
    'NORMAL': ['normal-core', 'normal-grid', 'normal-settings-page', 'normal-diagnostics',
               'sources-page', 'normal-board-admission', 'pause-controls', 'rules-page', 'settings-core',
               'settings-fields-en-1', 'settings-fields-en-2', 'settings-fields-de-1', 'settings-fields-de-2'],
    'MODES': ['locked-profile', 'no-tray', 'tray-failure', 'download-session', 'selection'],
    'READER': ['reader-navigation', 'reader-owned-navigation', 'reader-gallery-roundtrip',
               'reader-list-gallery-return', 'reader-returns', 'reader-stability', 'reader-groups',
               'gallery-close', 'video-lifecycle', 'window-minimum'],
    'GIF': ['gif-playback-core', 'gif-successors', 'gif-verified-failures', 'gif-reader-association', 'gif-ownership'],
    'GALLERY_ERRORS': ['gallery-errors-retirement-clip', 'gallery-errors-layout-roots',
                       'gallery-errors-notifications', 'gallery-errors-failure-reader-return'],
}
EXPECTED_INVENTORY = sum(EXPECTED_FAMILIES.values(), [])


class CollectionTests(unittest.TestCase):
    def entry(self, name):
        return dict(id=name, mode='reader-ux', scenario='reader-ux+' + name,
                    environment=['MEOWCHAN_' + name.upper() + '_ONLY=1'], error=None, skip=None)

    def test_collects_after_ordinary_failure(self):
        calls = []
        def run(command, env, **kwargs):
            calls.append(command)
            destination = Path(command[command.index('--output') + 1])
            destination.mkdir(exist_ok=True)
            (destination / 'results.json').write_text(json.dumps(dict(
                passed=True, selected_modes=['reader-ux'],
                results=[dict(mode='reader-ux', error=None, exit_code=0,
                              scenario='reader-ux+' + destination.name, passed=True)])))
            return SimpleNamespace(returncode=1 if destination.name == 'a' else 0)
        with tempfile.TemporaryDirectory() as tmp:
            output = Path(tmp)
            self.assertEqual(gui.collect([self.entry(n) for n in 'abc'], list('abc'),
                                        Path('smoke.dll'), output, 180, run=run), 1)
            report = json.loads((output / 'collection.json').read_text())
            self.assertEqual(len(calls), 3)
            self.assertEqual([r['passed'] for r in report['results']], [False, True, True])
            self.assertTrue(report['complete'])
            self.assertFalse(report['passed'])
            self.assertEqual(len({c[c.index('--output') + 1] for c in calls}), 3)

    def test_success_native_flags_and_selector_isolation(self):
        import os
        from unittest.mock import patch
        def run(command, env, **kwargs):
            self.assertIn('--allow-native-desktop', command)
            self.assertNotIn('MEOWCHAN_STALE_ONLY', env)
            self.assertNotIn('MEOWCHAN_GALLERY_TRANSITION_REVIEW', env)
            self.assertEqual(kwargs['timeout'], 345)
            self.assertEqual(env['MEOWCHAN_A_ONLY'], '1')
            self.assertEqual(command[command.index('--timeout') + 1], '300')
            destination = Path(command[command.index('--output') + 1])
            destination.mkdir(exist_ok=True)
            (destination / 'results.json').write_text(json.dumps(dict(
                passed=True, selected_modes=['reader-ux'], results=[dict(mode='reader-ux', error=None, exit_code=0, scenario='reader-ux+a', passed=True)])))
            return SimpleNamespace(returncode=0)
        with tempfile.TemporaryDirectory() as tmp, patch.dict(os.environ, {'MEOWCHAN_STALE_ONLY': '1', 'MEOWCHAN_GALLERY_TRANSITION_REVIEW': 'observe'}):
            self.assertEqual(gui.collect([self.entry('a')], ['a'], Path('smoke.dll'),
                                        Path(tmp), 300, native=True, run=run), 0)
            with self.assertRaises(ValueError):
                gui.collect([], [], Path('smoke.dll'), Path(tmp), 300)

    def test_missing_duplicate_and_skipped_entries_fail_closed(self):
        with tempfile.TemporaryDirectory() as tmp:
            e = self.entry('a')
            self.assertEqual(gui.collect([e, e], ['a', 'missing'], Path('a'), Path(tmp), 180,
                                        run=lambda *a, **kw: self.fail('must not invoke')), 1)

    def test_reader_baseline_atomic_transition_preserves_old_coverage(self):
        with self.assertRaises(ValueError):
            gui.reader_baseline([{'id': 'reader-ux'}])
        entries = [{'id': n} for n in gui.READER]
        self.assertEqual(gui.reader_baseline(entries), gui.READER)
        with self.assertRaises(ValueError):
            gui.reader_baseline([{'id': 'reader-owned-navigation'}, {'id': 'reader-ux'}])
        required = gui.NORMAL + gui.MODES + gui.READER + gui.GIF + gui.GALLERY_ERRORS
        self.assertEqual(len(required), len(set(required)))
        self.assertNotIn('reader-ux', required)
        self.assertEqual(gui.NORMAL, EXPECTED_FAMILIES['NORMAL'])

    def test_missing_receipt_quarantines_but_prelaunch_failure_continues(self):
        for prelaunch in (False, True):
            calls = []
            def run(command, **kwargs):
                calls.append(command)
                if prelaunch:
                    raise gui.RunnerNotStarted('fixture launch error')
                return SimpleNamespace(returncode=1)
            with tempfile.TemporaryDirectory() as tmp:
                output = Path(tmp)
                self.assertEqual(gui.collect([self.entry(n) for n in 'ab'], list('ab'),
                    Path('a'), output, 180, run=run), 1)
                self.assertEqual(len(calls), 2 if prelaunch else 1)
                self.assertEqual((output / 'unsafe-cleanup').exists(), not prelaunch)
                self.assertFalse(json.loads((output / 'collection.json').read_text())['passed'])

    def test_outer_deadline_has_bounded_grace_and_quarantines(self):
        import io
        import subprocess
        from unittest.mock import Mock, patch
        process = Mock(pid=123, returncode=-15)
        process.wait.side_effect = [subprocess.TimeoutExpired(['runner'], 1), None]
        with patch.object(gui.subprocess, 'Popen', return_value=process):
            result = gui.bounded_runner(['runner'], env={}, stdout=io.StringIO(), stderr=-2, timeout=1)
        self.assertTrue(result.outer_timeout)
        process.terminate.assert_called_once()
        self.assertEqual(process.wait.call_args_list[-1].kwargs['timeout'], 20)
        calls = []
        def run(command, **kwargs):
            calls.append(command)
            return result
        with tempfile.TemporaryDirectory() as tmp:
            self.assertEqual(gui.collect([self.entry(n) for n in 'ab'], list('ab'),
                Path('a'), Path(tmp), 180, run=run), 1)
            self.assertEqual(len(calls), 1)
            self.assertTrue((Path(tmp) / 'unsafe-cleanup').exists())

    def test_timeout_keeps_scene_markers_without_accepting_failed_receipt(self):
        def run(command, **kwargs):
            output = Path(command[command.index('--output') + 1])
            app_output = output / 'reader-ux'
            app_output.mkdir()
            (app_output / 'output.log').write_text(
                'SMOKE reader layout ready\nSMOKE native click: open reader\n'
                'SMOKE dispatcher pulse after click\nSMOKE APP noise\n', encoding='utf-8')
            (output / 'results.json').write_text(json.dumps(dict(passed=False, selected_modes=['reader-ux'],
                results=[dict(mode='reader-ux', error=None, exit_code=124, timed_out=True, passed=False)])))
            return SimpleNamespace(returncode=1)

        identifier = 'reader-returns'
        with tempfile.TemporaryDirectory() as tmp:
            output = Path(tmp)
            self.assertEqual(gui.collect([self.entry(identifier)], [identifier], Path('a'), output, 180, run=run), 1)
            row, = json.loads((output / 'collection.json').read_text())['results']
            self.assertFalse(row['passed'])
            self.assertTrue(row['cleanup_proven'])
            self.assertEqual(row['app_exit_code'], 124)
            self.assertEqual(row['timeout_evidence'], dict(phase='app',
                last_smoke_marker='SMOKE dispatcher pulse after click',
                last_dispatcher_marker='SMOKE dispatcher pulse after click',
                last_layout_marker='SMOKE reader layout ready', last_input_marker='SMOKE native click: open reader'))

    def test_all_gallery_leaves_keep_private_audio_and_exact_receipts(self):
        import sys
        from unittest.mock import patch
        calls = []
        entries = [dict(id=n, mode='normal', scenario='normal+' + n, error=None, skip=None,
                       environment=['MEOWCHAN_GALLERY_TEST_ONLY=1', 'MEOWCHAN_REQUIRE_FUNCTIONAL_AUDIO=1',
                                    'MEOWCHAN_VIDEO_FIXTURE={repo}/fixture.webm']) for n in gui.GALLERY_ERRORS]
        def run(command, **kwargs):
            calls.append(command)
            self.assertIn('scripts/with-private-null-audio.py', command)
            self.assertIn('MEOWCHAN_REQUIRE_FUNCTIONAL_AUDIO=1', command)
            self.assertEqual(command[command.index('--timeout') + 1], '300')
            self.assertEqual(kwargs['timeout'], 390)
            output = Path(command[command.index('--output') + 1])
            (output / 'results.json').write_text(json.dumps(dict(passed=True, selected_modes=['normal'],
                results=[dict(mode='normal', scenario='normal+' + output.name, error=None, passed=True, exit_code=0)])))
            (output / 'private-audio.json').write_text(json.dumps(dict(status='passed',
                readiness=dict(before={'ready': True}, after={'ready': True}),
                cleanup=dict(complete=True, processes={'child': {'exit_code': 0}}))))
            return SimpleNamespace(returncode=0)
        with tempfile.TemporaryDirectory() as tmp, patch.object(sys, 'platform', 'linux'):
            self.assertEqual(gui.collect(entries, gui.GALLERY_ERRORS, Path('a'), Path(tmp), 180, run=run), 0)
            self.assertEqual(len(calls), 4)
            self.assertTrue(json.loads((Path(tmp) / 'collection.json').read_text())['coverage_complete'])

    def test_full_settings_field_rounds_keep_the_planned_deadline(self):
        names = [name for name in gui.NORMAL if name.startswith('settings-fields-')]
        self.assertEqual(len(names), 4)
        for name in names:
            minimum = 420 if name in ('settings-fields-de-1', 'settings-fields-en-1') else 300
            for default in (180, 300, 400, 480):
                self.assertEqual(gui.plan.scene_timeout(name, default), max(default, minimum))
        self.assertEqual(gui.plan.scene_timeout('settings-core', 180), 180)

    def test_only_the_complete_reader_navigation_journey_gets_the_longer_deadline(self):
        for default in (180, 300, 400, 480, 600):
            with self.subTest(default=default):
                self.assertEqual(gui.plan.scene_timeout('reader-navigation', default), max(480, default))
                for other in gui.READER:
                    if other != 'reader-navigation':
                        self.assertEqual(gui.plan.scene_timeout(other, default), default)

    def test_split_families_are_exact_and_unsplit_modes_not_in_default(self):
        self.assertEqual(len(gui.GIF), 5)
        self.assertEqual(len(gui.GALLERY_ERRORS), 4)
        inventory = gui.NORMAL + gui.MODES + gui.READER + gui.GIF + gui.GALLERY_ERRORS
        for family, expected in EXPECTED_FAMILIES.items():
            self.assertEqual(getattr(gui, family), expected, family)
        self.assertEqual(inventory, EXPECTED_INVENTORY)
        self.assertEqual(len(inventory), 37)
        self.assertNotIn('gif-playback', inventory)
        self.assertNotIn('gallery-error', inventory)
        self.assertNotIn('reader-ux', inventory)

    def test_real_runner_deadline_reaps_owned_process(self):
        import io
        import sys
        import time
        started = time.monotonic()
        with tempfile.TemporaryFile(mode='w+') as log:
            result = gui.bounded_runner([sys.executable, '-c', 'import time; time.sleep(30)'],
                env={}, stdout=log, stderr=-2, timeout=.05)
        self.assertTrue(result.outer_timeout)
        self.assertLess(time.monotonic() - started, 10)
        self.assertIsNotNone(result.returncode)

    def test_missing_gif_leaf_fails_without_hiding_other_leaves(self):
        calls = []
        entries = [self.entry(n) for n in gui.GIF[1:]]
        def run(command, **kwargs):
            calls.append(command)
            output = Path(command[command.index('--output') + 1])
            (output / 'results.json').write_text(json.dumps(dict(passed=True, selected_modes=['reader-ux'],
                results=[dict(mode='reader-ux', scenario='reader-ux+' + output.name, error=None, passed=True, exit_code=0)])))
            return SimpleNamespace(returncode=0)
        with tempfile.TemporaryDirectory() as tmp:
            self.assertEqual(gui.collect(entries, gui.GIF, Path('a'), Path(tmp), 180, run=run), 1)
            self.assertEqual(len(calls), 4)
            report = json.loads((Path(tmp) / 'collection.json').read_text())
            self.assertFalse(report['coverage_complete'])
            self.assertFalse(report['passed'])

    def test_discovery_failure_retains_report_and_manifest(self):
        import sys
        from unittest.mock import patch
        with tempfile.TemporaryDirectory() as tmp, patch.object(sys, 'argv', ['runner', '--assembly',
                'absent.dll', '--output', tmp, '--timeout', '300']), patch('subprocess.run', side_effect=OSError('fixture')):
            self.assertEqual(gui.main(), 1)
            self.assertTrue((Path(tmp) / 'scene-shard.json').exists())
            report = json.loads((Path(tmp) / 'collection.json').read_text())
            self.assertFalse(report['complete'])
            self.assertFalse(report['passed'])




class NativeShardTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.root = Path(__file__).resolve().parents[1]
        spec = importlib.util.spec_from_file_location('plan', cls.root / 'scripts/gui-ci-plan.py')
        cls.plan = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(cls.plan)

    def test_required_scenes_exactly_once_and_bounded(self):
        required = gui.full_scene_inventory()
        for runner_os, arch, workers, job_minutes, limit_minutes in (
                ('Linux', 'X64', 5, 75, 73), ('Linux', 'ARM64', 5, 75, 73),
                ('Windows', 'X64', 5, 95, 73), ('macOS', 'ARM64', 8, 85, 66),
                ('macOS', 'X64', 8, 115, 66)):
            with self.subTest(runner_os=runner_os, arch=arch):
                groups = [self.plan.scenes_for(required, shard, workers) for shard in range(1, workers + 1)]
                self.assertCountEqual([n for group in groups for n in group], EXPECTED_INVENTORY)
                self.assertTrue(all(groups))
                self.assertLessEqual(max(map(len, groups)), 11 if workers == 5 else 5)
                for shard in range(1, workers + 1):
                    report = self.plan.budgets(required, shard, runner_os, workers=workers, runner_arch=arch)
                    self.assertFalse(report['whole_job_worst_case_fits'])
                    self.assertEqual(report['job_timeout_seconds'], job_minutes * 60)
                    self.assertEqual(report['offline_step_seconds'], (32 if runner_os == 'macOS' else 35) * 60)
                    self.assertLessEqual(report['declared_app_plus_offline_seconds'], limit_minutes * 60)
                    self.assertTrue(report['app_plus_offline_fits'])

    def test_four_portable_lanes_expose_insufficient_capacity(self):
        required = gui.full_scene_inventory()
        groups = [self.plan.scenes_for(required, shard, 4) for shard in range(1, 5)]
        self.assertCountEqual([n for group in groups for n in group], EXPECTED_INVENTORY)
        self.assertLessEqual(max(map(len, groups)), 11)
        reports = [self.plan.budgets(required, shard, 'Linux', workers=4) for shard in range(1, 5)]
        self.assertGreater(sum(row['declared_app_plus_offline_seconds'] for row in reports), 4 * 73 * 60)
        self.assertTrue(any(not row['app_plus_offline_fits'] for row in reports))

    def test_explicit_portable_shard_uses_five_worker_assignment_and_matching_budget(self):
        import sys
        from unittest.mock import patch

        entries = [dict(id=name, environment=[]) for name in EXPECTED_INVENTORY]
        listing = SimpleNamespace(returncode=0, stdout='\n'.join(map(json.dumps, entries)))
        with tempfile.TemporaryDirectory() as tmp, patch.object(sys, 'platform', 'linux'), \
                patch.object(sys, 'argv', ['runner', '--assembly', 'fixture.dll', '--output', tmp,
                                          '--timeout', '200', '--shard', '5']), \
                patch.dict('os.environ', {'GUI_CI_SCENARIO': 'all'}), \
                patch('subprocess.run', return_value=listing), patch.object(gui, 'collect', return_value=0) as collect:
            self.assertEqual(gui.main(), 0)
            manifest = json.loads((Path(tmp) / 'scene-shard.json').read_text())
            self.assertEqual(manifest['workers'], 5)
            required = self.plan.scenes_for(EXPECTED_INVENTORY, 5, 5, timeout=200)
            self.assertEqual(manifest['required'], required)
            self.assertEqual(collect.call_args.args[1], required)
            self.assertEqual(manifest['budgets']['scene_app_seconds'],
                             sum(self.plan.scene_timeout(name, 200) for name in required))

    def test_workflow_owners_and_gates_match_for_every_worker(self):
        import re
        source = (self.root / '.github/workflows/dotnet-desktop.yml').read_text()
        blocks = re.split(r'(?m)^      - name: ', source)
        steps = {}
        for block in blocks:
            identifier = re.search(r'(?m)^        id: (\w+)$', block)
            condition = re.search(r'(?m)^        if: (.+)$', block)
            if identifier and condition:
                steps[identifier[1]] = {'if': condition[1]}
        from tests.test_validation_gate import balance, predicate
        for scenario in ('all', 'gui-only'):
            for row in balance.matrix('workflow_dispatch', 'validate', scenario, 'all', 'lane-c', 5, 9)['include']:
                runner_os = 'macOS' if row['mac_shard'] else 'Linux' if row['os'].startswith('ubuntu') else 'Windows'
                required = row['required'].split(',')
                for step in self.plan.PREREQUISITES + ['smoke_normal'] + list(self.plan.DEDICATED):
                    observed = predicate(steps[step]['if'], 'workflow_dispatch', 'validate', scenario,
                                         row['full'], runner_os, 'X64', row=row)
                    self.assertEqual(observed, step in required, (row['os'], row['lane'], scenario, step))
        upload = next(b for b in blocks if b.startswith('Upload regression and graphical evidence'))
        self.assertIn('if: always()', upload)
        self.assertIn('artifacts/desktop-smoke/**', upload)
        gate = next(b for b in blocks if b.startswith('Fail validation after collecting all evidence'))
        self.assertIn('balance-validation.py verify-cell', gate)

    def test_cleanup_failure_quarantines_remainder_with_evidence(self):
        calls = []
        def run(command, env, **kwargs):
            calls.append(command)
            output = Path(command[command.index('--output') + 1])
            (output / 'results.json').write_text(json.dumps(dict(passed=False,
                selected_modes=['reader-ux'], results=[dict(mode='reader-ux', passed=False, exit_code=1, error='Process cleanup failed: Operation not permitted')])) )
            return SimpleNamespace(returncode=1)
        with tempfile.TemporaryDirectory() as tmp:
            output = Path(tmp)
            entries = [CollectionTests().entry(n) for n in 'ab']
            self.assertEqual(gui.collect(entries, list('ab'), Path('a'), output, 300, run=run), 1)
            self.assertEqual(len(calls), 1)
            self.assertTrue((output / 'unsafe-cleanup').exists())
            self.assertTrue((output / 'a/runner.log').exists())
            report = json.loads((output / 'collection.json').read_text())
            self.assertIn('desktop unsafe', report['results'][1]['error'])
            self.assertFalse(report['passed'])

    def test_cleanup_preflight_distinguishes_product_failures(self):
        spec = importlib.util.spec_from_file_location('safety', self.root / 'scripts/gui-ci-safety.py')
        safety = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(safety)
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            result = root / 'results.json'
            result.write_text(json.dumps({'results': [{'error': 'ordinary assertion failure'}]}))
            self.assertEqual(safety.cleanup_failures(root), [])
            result.write_text(json.dumps({'results': [{'error': 'Process cleanup failed: EPERM'}]}))
            self.assertEqual(safety.cleanup_failures(root), [str(result)])
            result.unlink()
            (root / 'unsafe-cleanup').write_text('missing receipt')
            self.assertEqual(safety.cleanup_failures(root), [str(root / 'unsafe-cleanup')])


if __name__ == '__main__':
    unittest.main()
