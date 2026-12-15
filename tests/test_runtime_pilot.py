"""P-097 runtime pilot: pure planning, pairing, sampling and decision logic. Never publishes or launches .NET."""
import importlib.util
from pathlib import Path
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location('runtime_pilot', ROOT / 'scripts' / 'runtime-pilot.py')
pilot = importlib.util.module_from_spec(spec)
spec.loader.exec_module(pilot)


def variant(name, factor=None, directory=None, rid='linux-x64', size=None):
    return {'name': name, 'rid': rid, 'factor': factor, 'directory': directory or f'/p/{name}',
            'size_options': size if size is not None else ['-p:InvariantGlobalization=false']}


def summary(start=1.0, spread=0.02, desktop=400_000_000, worker=60_000_000, memory_spread=4_000_000,
            workload=None, package=100_000_000, failures=0):
    return {'runs': 10, 'failures': failures, 'start_p50': start, 'start_p95': start, 'start_spread': spread,
            'desktop_bytes_p50': desktop, 'worker_bytes_p50': worker, 'memory_spread': memory_spread,
            'workload_p50': workload, 'memory_kind': 'pss', 'package_bytes': package}


class PublishPlanTests(unittest.TestCase):
    def test_each_pair_differs_from_the_baseline_in_exactly_one_property(self):
        commands = pilot.publish_commands('linux-x64', Path('/out'), ['-p:InvariantGlobalization=false'])
        baseline = [part for part in commands['baseline'] if not part.startswith('/out')]
        for name in ('r2r', 'worker-conserve'):
            other = [part for part in commands[name] if not part.startswith('/out')]
            self.assertEqual(len(other), len(baseline) + 1, name)
            self.assertEqual([part for part in other if part not in baseline],
                             ['-p:PublishReadyToRun=true' if name == 'r2r' else '-p:ConserveMemory=5'])
        self.assertIn('--runtime', commands['baseline'])
        self.assertIn('-p:PublishSingleFile=true', commands['baseline'])

    def test_size_options_must_not_preset_the_measured_factor(self):
        with self.assertRaises(ValueError):
            pilot.publish_commands('linux-x64', Path('/out'), ['-p:PublishReadyToRun=false'])
        with self.assertRaises(ValueError):
            pilot.publish_commands('linux-x64', Path('/out'), ['-p:ConserveMemory=3'])

    def test_desktop_and_worker_conserve_memory_are_separated(self):
        self.assertEqual(pilot.variant_environment(None), {})
        self.assertEqual(pilot.variant_environment('r2r'), {})
        self.assertEqual(pilot.variant_environment('desktop-conserve', 7), {'DOTNET_GCConserveMemory': '7'})
        # The worker-only variant keeps the desktop at the runtime default although its runtimeconfig opts in.
        self.assertEqual(pilot.variant_environment('worker-conserve'), {'DOTNET_GCConserveMemory': '0'})


class ManifestTests(unittest.TestCase):
    def test_valid_manifest_with_paired_variants(self):
        variants = pilot.validate_manifest({'variants': [
            variant('base', directory='/p/base'), variant('r2r', 'r2r'),
            variant('desk', 'desktop-conserve', directory='/p/base'), variant('work', 'worker-conserve')]})
        self.assertEqual(len(variants), 4)

    def test_rejects_changed_size_options(self):
        with self.assertRaisesRegex(ValueError, 'SIZE'):
            pilot.validate_manifest({'variants': [variant('base'), variant('r2r', 'r2r', size=['-p:Other=1'])]})

    def test_rejects_missing_baseline_and_wrong_binaries(self):
        with self.assertRaisesRegex(ValueError, 'baseline'):
            pilot.validate_manifest({'variants': [variant('r2r', 'r2r')]})
        with self.assertRaisesRegex(ValueError, 'reuse'):
            pilot.validate_manifest({'variants': [variant('base'), variant('desk', 'desktop-conserve')]})
        with self.assertRaisesRegex(ValueError, 'paired publish'):
            pilot.validate_manifest({'variants': [variant('base', directory='/same'),
                                                  variant('r2r', 'r2r', directory='/same')]})

    def test_rejects_duplicate_names_unknown_factor_and_second_baseline(self):
        with self.assertRaises(ValueError):
            pilot.validate_manifest({'variants': [variant('base'), variant('base', 'r2r', directory='/x')]})
        with self.assertRaises(ValueError):
            pilot.validate_manifest({'variants': [variant('base'), variant('tier', 'tiered-pgo')]})
        with self.assertRaises(ValueError):
            pilot.validate_manifest({'variants': [variant('a'), variant('b')]})


class SamplingTests(unittest.TestCase):
    def test_abba_order_alternates_direction(self):
        self.assertEqual(pilot.abba_plan(['a', 'b', 'c'], 3), ['a', 'b', 'c', 'c', 'b', 'a', 'a', 'b', 'c'])

    def test_nearest_rank_percentile(self):
        self.assertIsNone(pilot.percentile([], .95))
        self.assertEqual(pilot.percentile([5, 1, 3], .5), 3)
        self.assertEqual(pilot.percentile(list(range(1, 21)), .95), 19)
        self.assertEqual(pilot.percentile([2.0], .95), 2.0)

    def test_smaps_rollup_values_are_bytes(self):
        text = '00400000-7fff [rollup]\nRss:              2048 kB\nPss:              1024 kB\nShared_Clean: 1 kB\n'
        self.assertEqual(pilot.parse_smaps_rollup(text), {'rss': 2048 * 1024, 'pss': 1024 * 1024})

    def test_desktop_and_worker_pss_from_a_fake_proc_tree(self):
        with tempfile.TemporaryDirectory() as temporary:
            proc = Path(temporary)

            def process(pid, parent, name, pss_kb, arguments):
                directory = proc / str(pid)
                directory.mkdir()
                (directory / 'stat').write_text(f'{pid} ({name}) S {parent} 1 1 0')
                (directory / 'cmdline').write_bytes(b'\0'.join(argument.encode() for argument in arguments) + b'\0')
                (directory / 'smaps_rollup').write_text(f'Rss: {pss_kb * 2} kB\nPss: {pss_kb} kB\n')

            process(100, 1, 'MeowChan', 300_000, ['/app/MeowChan'])
            process(101, 100, 'Meow Chan) x', 40_000, ['/app/MeowChan', '--meowchan-plugin-worker'])
            process(102, 101, 'MeowChan', 20_000, ['/app/MeowChan', '--meowchan-plugin-worker'])
            process(103, 100, 'yt-dlp', 90_000, ['/usr/bin/yt-dlp'])
            process(200, 1, 'other', 1, ['/bin/other', '--meowchan-plugin-worker'])
            (proc / 'self').mkdir()
            self.assertEqual(sorted(pilot.descendants(100, proc)), [101, 102, 103])
            sample = pilot.memory_sample(100, proc)
            self.assertEqual(sample, {'desktop_bytes': 300_000 * 1024, 'worker_bytes': 60_000 * 1024,
                                      'workers': 2, 'kind': 'pss'})

    def test_missing_process_has_no_memory_evidence(self):
        with tempfile.TemporaryDirectory() as temporary:
            self.assertIsNone(pilot.process_memory(4242, Path(temporary)))
            self.assertEqual(pilot.memory_sample(4242, Path(temporary))['desktop_bytes'], None)

    def test_summary_ignores_missing_metrics_and_counts_failures(self):
        runs = [{'start_seconds': 1.0, 'desktop_bytes': 10, 'worker_bytes': 2, 'kind': 'pss'},
                {'start_seconds': 3.0, 'desktop_bytes': 14, 'worker_bytes': 4, 'kind': 'pss'},
                {'error': 'readiness probe failed with 1'}]
        result = pilot.summarize(runs)
        self.assertEqual((result['runs'], result['failures']), (3, 1))
        self.assertEqual((result['start_p95'], result['start_spread'], result['memory_spread']), (3.0, 2.0, 4))
        self.assertIsNone(result['workload_p50'])


class DecisionTests(unittest.TestCase):
    def test_reproducible_start_gain_with_affordable_package_is_a_candidate(self):
        result = pilot.decide(summary(), summary(start=0.8, package=120_000_000), 'r2r')
        self.assertEqual(result['decision'], 'promote-candidate')
        self.assertAlmostEqual(result['start_gain'], .2)

    def test_gain_within_baseline_noise_is_not_reproducible(self):
        result = pilot.decide(summary(spread=0.3), summary(start=0.8), 'r2r')
        self.assertEqual(result['decision'], 'stay-1.3')

    def test_package_growth_or_slower_warm_workload_vetoes(self):
        self.assertEqual(pilot.decide(summary(), summary(start=0.5, package=140_000_000), 'r2r')['decision'], 'stay-1.3')
        self.assertEqual(pilot.decide(summary(workload=10.0), summary(desktop=300_000_000, workload=11.0),
                                      'desktop-conserve')['decision'], 'stay-1.3')

    def test_worker_variant_is_judged_on_worker_memory(self):
        self.assertEqual(pilot.decide(summary(), summary(worker=40_000_000), 'worker-conserve')['decision'],
                         'promote-candidate')
        self.assertEqual(pilot.decide(summary(), summary(desktop=200_000_000), 'worker-conserve')['decision'],
                         'stay-1.3')

    def test_missing_rid_evidence_or_failures_stay_in_1_3(self):
        self.assertEqual(pilot.decide(summary(failures=1), summary(start=.5), 'r2r')['decision'], 'stay-1.3')
        no_probe = summary()
        no_probe['start_p95'] = None
        self.assertEqual(pilot.decide(no_probe, summary(desktop=100), 'desktop-conserve')['decision'], 'stay-1.3')

    def test_report_decisions_pair_each_variant_with_its_rid_baseline(self):
        report = {'variants': {
            'base-x64': {'rid': 'linux-x64', 'factor': None, 'summary': summary()},
            'r2r-x64': {'rid': 'linux-x64', 'factor': 'r2r', 'summary': summary(start=.7)},
            'base-arm': {'rid': 'linux-arm64', 'factor': None, 'summary': summary(start=2.0)},
            'r2r-arm': {'rid': 'linux-arm64', 'factor': 'r2r', 'summary': summary(start=1.99)}}}
        result = pilot.decisions(report)
        self.assertEqual(result['r2r-x64']['decision'], 'promote-candidate')
        self.assertEqual(result['r2r-arm']['decision'], 'stay-1.3')
        self.assertNotIn('base-x64', result)


if __name__ == '__main__':
    unittest.main()
