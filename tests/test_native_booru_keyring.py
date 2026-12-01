from contextlib import redirect_stdout
from io import StringIO
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import unittest
from unittest import mock

from tests.test_validation_gate import ROOT, load

with mock.patch.object(sys, 'path', [str(ROOT / 'scripts'), *sys.path]):
    runner = load('native_booru_keyring', 'run-native-booru-keyring.py')


def trx_contents(phase):
    return f'''<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
  <Results><UnitTestResult testId="test-id" executionId="run-id" outcome="Passed" /></Results>
  <TestDefinitions><UnitTest id="test-id">
    <TestMethod className="{runner.TEST_CLASS}" name="{phase}" />
  </UnitTest></TestDefinitions>
  <ResultSummary outcome="Completed"><Counters total="1" executed="1" passed="1" /></ResultSummary>
</TestRun>'''


class NativeBooruKeyringTests(unittest.TestCase):
    def test_exact_native_phase_order_and_target_match_csharp(self):
        source = (ROOT / 'tests/MeowChan.PluginRuntime.Tests/BooruSecretStoreTests.cs').read_text(encoding='utf-8')
        self.assertEqual(list(runner.PHASES), re.findall(r'\[NativeStoreFact\]\s+public void (\w+)\(', source))
        self.assertIn(f'NativeRun = "{runner.RUN_ID_ENV}"', source)
        self.assertIn(f'"{runner.TARGET_PREFIX}" + Guid.ParseExact', source)

    def test_trx_rejects_missing_skipped_empty_duplicate_and_wrong_results(self):
        phase = runner.PHASES[0]
        passed = trx_contents(phase)
        for contents in (None, '', passed.replace('Passed', 'NotExecuted'), passed.replace('passed="1"', 'passed="0"'),
                         passed.replace('<Results>', '<Results><UnitTestResult />'),
                         passed.replace('testId="test-id"', 'testId="other-test-id"'), trx_contents(runner.PHASES[1])):
            with self.subTest(contents=contents), tempfile.TemporaryDirectory() as temporary:
                trx = Path(temporary) / 'phase.trx'
                if contents is not None:
                    trx.write_text(contents, encoding='utf-8')
                with self.assertRaises(RuntimeError):
                    runner.require_passed(trx, phase)
        with tempfile.TemporaryDirectory() as temporary:
            trx = Path(temporary) / 'phase.trx'
            trx.write_text(passed, encoding='utf-8')
            runner.require_passed(trx, phase)
            (trx.parent / 'extra.trx').write_text(passed, encoding='utf-8')
            with self.assertRaises(RuntimeError):
                runner.require_passed(trx, phase)

    def test_hosted_windows_runs_four_commands_with_one_id_and_cleans_up(self):
        calls = []

        def fake_process(command, *, env, **options):
            index = len(calls)
            phase = runner.PHASES[index]
            calls.append(env[runner.RUN_ID_ENV])
            self.assertEqual(command[:3], ['dotnet', 'test', str(runner.PROJECT)])
            self.assertIn('--no-build', command)
            self.assertIn('--no-restore', command)
            self.assertEqual(command[command.index('--filter') + 1], f'FullyQualifiedName={runner.TEST_CLASS}.{phase}')
            self.assertEqual(options['stdout'], subprocess.DEVNULL)
            self.assertEqual(options['stderr'], subprocess.DEVNULL)
            results = Path(command[command.index('--results-directory') + 1])
            (results / 'phase.trx').write_text(trx_contents(phase), encoding='utf-8')
            process = mock.MagicMock()
            process.__enter__.return_value = process
            process.wait.return_value = 0
            return process

        with tempfile.TemporaryDirectory() as temporary, redirect_stdout(StringIO()) as log:
            env = dict(GITHUB_ACTIONS='true', RUNNER_ENVIRONMENT='github-hosted', RUNNER_OS='Windows', RUNNER_TEMP=temporary)
            with (mock.patch.dict(os.environ, env), mock.patch.object(runner.sys, 'platform', 'win32'),
                  mock.patch.object(runner, 'ASSEMBLY', mock.Mock(**{'is_file.return_value': True})),
                  mock.patch.object(runner.signal, 'signal'), mock.patch.object(runner.subprocess, 'Popen', side_effect=fake_process),
                  mock.patch.object(runner, 'delete_windows_target') as cleanup):
                runner.main()
                self.assertEqual(len(calls), 4)
                self.assertEqual(len(set(calls)), 1)
                self.assertRegex(calls[0], r'^[0-9a-f]{32}$')
                cleanup.assert_called_once_with(calls[0])
                self.assertNotIn(calls[0], log.getvalue())
            self.assertEqual(list(Path(temporary).iterdir()), [])

    def test_mac_restores_list_and_absent_default_even_when_a_phase_fails(self):
        with tempfile.TemporaryDirectory() as temporary:
            directory = Path(temporary)
            keychain = directory / 'booru-test.keychain-db'
            search_list = ['/test job/original.keychain-db', '/test job/other.keychain-db']
            paths = [search_list, [], [str(keychain)], [str(keychain)], search_list, []]

            def change(command, *args):
                if command == 'create-keychain':
                    keychain.touch()
                if command == 'delete-keychain':
                    keychain.unlink()

            with (mock.patch.object(runner, 'keychain_paths', side_effect=paths),
                  mock.patch.object(runner, 'change_keychain', side_effect=change) as change_keychain):
                with self.assertRaisesRegex(RuntimeError, 'phase failed'):
                    with runner.private_keychain(directory):
                        raise RuntimeError('phase failed')
            self.assertEqual(change_keychain.call_args_list[-3:], [
                mock.call('delete-keychain', str(keychain)),
                mock.call('list-keychains', '-d', 'user', '-s', *search_list),
                mock.call('default-keychain', '-d', 'user', '-s'),
            ])

    def test_rejects_self_hosted_job_before_opening_a_vault(self):
        env = dict(GITHUB_ACTIONS='true', RUNNER_ENVIRONMENT='self-hosted', RUNNER_OS='macOS')
        with (mock.patch.dict(os.environ, env), mock.patch.object(runner.sys, 'platform', 'darwin'),
              mock.patch.object(runner, 'private_keychain') as keychain):
            with self.assertRaisesRegex(RuntimeError, 'requires a GitHub-hosted'):
                runner.main()
            keychain.assert_not_called()
