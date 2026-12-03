import os
from pathlib import Path
import runpy
import tempfile
import unittest
from contextlib import redirect_stdout
from io import StringIO
from unittest.mock import patch


ROOT = Path(__file__).resolve().parents[1]
RUNNER = runpy.run_path(str(ROOT / 'scripts/run-intel-poster-diagnosis.py'))
READER, CONTROL = RUNNER['CASES']


def trx(case, outcome, suite='Completed'):
    test_class, method = case.rsplit('.', 1)
    return f'''<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
  <Results><UnitTestResult testId="case-id" executionId="run-id" testName="Display name" outcome="{outcome}" /></Results>
  <TestDefinitions><UnitTest id="case-id">
    <TestMethod className="{test_class}" name="{method}" />
  </UnitTest></TestDefinitions>
  <ResultSummary outcome="{suite}">
    <Counters total="1" passed="{int(outcome == 'Passed')}" failed="{int(outcome == 'Failed')}" />
  </ResultSummary>
</TestRun>'''.encode()


def process(code, *, timeout=False, cleaned=True):
    return dict(exit_code=code, timeout=timeout, cleanup=dict(complete=cleaned))


class IntelPosterDiagnosisTests(unittest.TestCase):
    def test_exact_trx_outcomes(self):
        classify = RUNNER['outcome']
        with tempfile.TemporaryDirectory() as temp:
            target = Path(temp)
            results = target / 'results'
            results.mkdir()
            report = results / 'original.trx'
            for raw, status, code in (('Passed', 'Passed', 0), ('Failed', 'Failed', 1),
                                      ('NotExecuted', 'Skipped/NotExecuted', 0), ('Skipped', 'Skipped/NotExecuted', 0)):
                with self.subTest(raw=raw):
                    report.write_bytes(trx(READER[1], raw, 'Failed' if code else 'Completed'))
                    self.assertEqual((status, raw), classify(target, READER[1], process(code)))
            for data, result in ((trx(CONTROL[1], 'Passed'), process(0)),
                                 (trx(READER[1], 'Passed'), process(1)),
                                 (trx(READER[1], 'Passed'), process(0, timeout=True)),
                                 (trx(READER[1], 'Passed'), process(0, cleaned=False)),
                                 (trx(READER[1], 'Failed', 'Aborted'), process(1))):
                report.write_bytes(data)
                with self.assertRaises(ValueError):
                    classify(target, READER[1], result)

    def test_missing_match_is_not_an_unexplained_no_trx_exit(self):
        classify = RUNNER['outcome']
        with tempfile.TemporaryDirectory() as temp:
            target = Path(temp)
            console = target / 'console.log'
            console.write_text('The test host exited unexpectedly', encoding='utf-8')
            with self.assertRaises(ValueError):
                classify(target, READER[1], process(0))
            console.write_text('No test matches the given testcase filter', encoding='utf-8')
            self.assertEqual('Missing', classify(target, READER[1], process(0))[0])
            with self.assertRaises(ValueError):
                classify(target, READER[1], process(1))

    def test_exact_xunit_failure_log_is_not_a_runner_error(self):
        classify = RUNNER['outcome']
        raw = trx(READER[1], 'Failed', 'Failed')
        expected = f'[xUnit.net 00:00:24.50]     {READER[1]} [FAIL]'
        other_case = f'[xUnit.net 00:00:24.50]     {CONTROL[1]} [FAIL]'
        with tempfile.TemporaryDirectory() as temp:
            target = Path(temp)
            results = target / 'results'
            results.mkdir()
            report = results / 'original.trx'
            def write_run_errors(*messages):
                entries = ''.join(f'<RunInfo outcome="Error"><Text>{text}</Text></RunInfo>' for text in messages)
                report.write_bytes(raw.replace(b'</ResultSummary>', f'<RunInfos>{entries}</RunInfos></ResultSummary>'.encode()))

            write_run_errors(expected)
            self.assertEqual(('Failed', 'Failed'), classify(target, READER[1], process(1)))
            for messages in ((other_case,), (expected, 'The test host exited unexpectedly')):
                with self.subTest(messages=messages):
                    write_run_errors(*messages)
                    with self.assertRaises(ValueError):
                        classify(target, READER[1], process(1))

    def test_control_runs_after_failed_reader_and_raw_evidence_is_unchanged(self):
        calls = []

        def fake_run(name, command, target, timeout):
            case = (READER, CONTROL)[len(calls)]
            self.assertEqual(case[0], name)
            self.assertEqual(f'FullyQualifiedName={case[1]}', command[command.index('--filter') + 1])
            self.assertEqual(case[2], 'MEOWCHAN_VIDEO_POSTER_NATIVE=1' in command)
            self.assertIn('--no-build', command)
            self.assertIn('--no-restore', command)
            self.assertEqual('Release', command[command.index('--configuration') + 1])
            self.assertEqual('2min', command[command.index('--blame-hang-timeout') + 1])
            self.assertLessEqual(timeout, RUNNER['WATCHDOG']['STANDARD_DESKTOP_TIMEOUT'])
            (target / 'results').mkdir()
            report = target / 'results/original.trx'
            console = target / 'console.log'
            failed = name == READER[0]
            raw = trx(case[1], 'Failed' if failed else 'Passed', 'Failed' if failed else 'Completed')
            report.write_bytes(raw)
            console.write_bytes(b'native output\r\n')
            (target / 'native-phases.json').write_text('{}', encoding='utf-8')
            calls.append((report, raw, console))
            return process(int(failed))

        with tempfile.TemporaryDirectory() as temp:
            output = Path(temp) / 'intel-poster-diagnosis'
            output.mkdir()
            summary = Path(temp) / 'summary.md'
            env = dict(RUNNER_TEMP=temp, GITHUB_STEP_SUMMARY=str(summary))
            with (patch.dict(os.environ, env), patch.dict(RUNNER['WATCHDOG'], run_one=fake_run),
                  redirect_stdout(StringIO())):
                self.assertEqual(1, RUNNER['main']())
            self.assertIn('| reader-mp4 | Failed | written |', summary.read_text(encoding='utf-8'))
            self.assertIn('| vp8-vp9-control | Passed | written |', summary.read_text(encoding='utf-8'))
            for report, raw, console in calls:
                self.assertEqual(raw, report.read_bytes())
                self.assertEqual(b'native output\r\n', console.read_bytes())


if __name__ == '__main__':
    unittest.main()
