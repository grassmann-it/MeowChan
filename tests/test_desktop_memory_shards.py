import importlib.util
from pathlib import Path
import sys
import tempfile
import unittest


ROOT = Path(__file__).resolve().parents[1]
SPEC = importlib.util.spec_from_file_location('desktop_memory_shards', ROOT / 'scripts/run-desktop-test-shards.py')
runner = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(runner)


class DesktopMemoryShardTests(unittest.TestCase):
    def test_partition_keeps_theories_and_methods_with_their_exact_class(self):
        cases = [
            dict(id='1', method='Desktop.A.One', deferred=False),
            dict(id='2', method='Desktop.A.One', deferred=False),
            dict(id='3', method='Desktop.A.Two', deferred=True),
            dict(id='4', method='Desktop.AB.One', deferred=False),
            dict(id='5', method='Desktop.Area.B.One', deferred=False),
        ]
        self.assertEqual(runner.partition(cases, 2, set()),
                         [['Desktop.A.One', 'Desktop.A.Two', 'Desktop.AB.One'], ['Desktop.Area.B.One']])
        self.assertEqual(runner.partition(cases, 1, {'Desktop.A'}), [['Desktop.A.One', 'Desktop.A.Two']])
        with self.assertRaisesRegex(ValueError, 'Undiscovered test classes'):
            runner.partition(cases, 1, {'Desktop.Absent'})

    def test_clip_guard_languages_get_dedicated_processes(self):
        english = runner.CLIP_GUARD_CLASS + '.WorkspaceControlsFitInEnglish'
        german = runner.CLIP_GUARD_CLASS + '.WorkspaceControlsFitInGerman'
        cases = [
            dict(id='1', method='Desktop.A.One', deferred=False),
            dict(id='2', method=english, deferred=False),
            dict(id='3', method=english, deferred=False),
            dict(id='4', method=german, deferred=False),
        ]
        self.assertEqual(runner.partition(cases, 8, set()), [[english], [german], ['Desktop.A.One']])
        self.assertEqual(runner.partition(cases, 8, {runner.CLIP_GUARD_CLASS}), [[english], [german]])

    @unittest.skipUnless(sys.platform == 'linux', 'the memory guard uses Linux procfs')
    def test_rss_limit_covers_child_that_starts_its_own_session(self):
        with tempfile.TemporaryDirectory(dir=ROOT) as temp:
            output = Path(temp) / 'memory'
            pid_path = Path(temp) / 'pid'
            child = ('import os, sys, time; from pathlib import Path; '
                     'Path(sys.argv[1]).write_text(str(os.getpid())); payload = bytearray(96 * 1024**2); time.sleep(20)')
            parent = ('import subprocess, sys, time; '
                      'subprocess.Popen([sys.executable, "-c", sys.argv[1], sys.argv[2]], start_new_session=True); '
                      'time.sleep(20)')
            result = runner.run_guarded([sys.executable, '-c', parent, child, str(pid_path)], output, 8, 48 * 1024)
            self.assertEqual(result['error'], 'memory_limit')
            self.assertLess(result['exit_code'], 0)
            self.assertGreaterEqual(result['peak_rss_plus_swap_kib'], 48 * 1024)
            pid = pid_path.read_text()
            status = runner.process_stat(runner.PROC / pid / 'stat')
            self.assertTrue(status is None or status[3] == 'Z')


if __name__ == '__main__':
    unittest.main()
