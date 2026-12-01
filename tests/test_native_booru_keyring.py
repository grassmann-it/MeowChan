from contextlib import nullcontext, redirect_stdout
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
        cleanup_source = (ROOT / 'tests/MeowChan.PluginRuntime.Tests/BooruSecretStoreTests.MacCleanup.cs').read_text(encoding='utf-8')
        self.assertEqual(list(runner.MAC_CLEANUP_PHASES),
                         re.findall(r'\[MacCleanupFact\]\s+public async Task (\w+)\(', cleanup_source))
        self.assertIn(f'MacCleanupRoot = "{runner.MAC_CLEANUP_ROOT}"', cleanup_source)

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

    @unittest.skipUnless(os.name == 'posix', 'macOS restoration fixture uses POSIX paths and permissions')
    def test_mac_restores_original_default_and_search_list_after_success_or_abort(self):
        outcomes = {
            'success': None,
            'phase': 'phase failed',
            'unlock': 'unlock-keychain failed',
            'switch': r'default-keychain could not complete \(TimeoutExpired\)',
            'two keychains': None,
            'abort in B': 'retry interrupted',
        }
        for scenario, error in outcomes.items():
            with self.subTest(scenario=scenario), tempfile.TemporaryDirectory() as temporary:
                directory = Path(temporary)
                keychain = directory / 'booru-test.keychain-db'
                alternate = directory / 'booru-alternate.keychain-db'
                original = directory / 'original default.keychain-db'
                other = directory / 'other.keychain-db'
                for existing in (original, other):
                    existing.touch(mode=0o600)
                original_list = [str(other), str(original)]
                search_list = original_list.copy()
                default = str(original)
                mutations = []
                locked = set()

                def security(argv, **options):
                    nonlocal default, search_list
                    self.assertEqual(argv[0], '/usr/bin/security')
                    self.assertEqual(options['env']['LC_ALL'], 'C')
                    command, *args = argv[1:]
                    domain = ['-d', 'user']
                    if command == 'default-keychain' and args in ([], domain):
                        return subprocess.CompletedProcess(argv, 0, f'    "{default}"\n', '')
                    if command == 'list-keychains' and args == domain:
                        output = ''.join(f'    "{path}"\n' for path in search_list)
                        return subprocess.CompletedProcess(argv, 0, output, '')

                    mutations.append(command)
                    if command == 'create-keychain':
                        Path(args[-1]).touch(mode=0o600)
                        search_list.append(args[-1])
                    elif command == 'lock-keychain':
                        locked.add(args[-1])
                    elif command == 'unlock-keychain':
                        if scenario == 'unlock':
                            stderr = 'security: SecKeychainUnlock: User interaction is not allowed.\n'
                            return subprocess.CompletedProcess(argv, 1, '', stderr)
                        locked.discard(args[-1])
                    elif command == 'list-keychains':
                        self.assertEqual(args[:3], [*domain, '-s'])
                        search_list = args[3:]
                    elif command == 'default-keychain':
                        self.assertEqual(args[:3], [*domain, '-s'])
                        (default,) = args[3:]
                        if scenario == 'switch' and default == str(keychain):
                            raise subprocess.TimeoutExpired(argv, options['timeout'])
                    elif command == 'delete-keychain':
                        victim = Path(args[0])
                        self.assertIn(victim, (keychain, alternate))
                        self.assertEqual(Path(default), keychain if victim == alternate else original)
                        victim.unlink()
                        search_list = [path for path in search_list if path != str(victim)]
                    return subprocess.CompletedProcess(argv, 0, '', '')

                entered = False
                two_keychains = scenario in ('two keychains', 'abort in B')
                phases = []

                def phase(_directory, name, _run_id):
                    self.assertEqual(search_list, [default])
                    phases.append((name, Path(default), default in locked))
                    if scenario == 'abort in B' and name == runner.MAC_CLEANUP_PHASES[2]:
                        raise RuntimeError('retry interrupted')

                outcome = self.assertRaisesRegex(RuntimeError, error) if error else nullcontext()
                with mock.patch.object(runner.subprocess, 'run', side_effect=security), outcome:
                    with runner.private_keychain(directory) as vault:
                        entered = True
                        self.assertEqual(default, str(keychain))
                        self.assertEqual(search_list, [str(keychain)])
                        if scenario == 'phase':
                            raise RuntimeError('phase failed')
                        if two_keychains:
                            with mock.patch.object(runner, 'run_phase', side_effect=phase):
                                runner.run_mac_cleanup(directory, 'fixture', *vault)
                self.assertEqual(entered, two_keychains or scenario in ('success', 'phase'))
                if two_keychains:
                    expected = list(zip(runner.MAC_CLEANUP_PHASES, (keychain, keychain, alternate, keychain),
                                        (False, True, False, False)))
                    self.assertEqual(phases, expected[:3] if error else expected)
                    self.assertFalse(alternate.exists())
                expected_switches = 4 if two_keychains else 2
                self.assertEqual(mutations.count('default-keychain'), 0 if scenario == 'unlock' else expected_switches)
                self.assertEqual(default, str(original))
                self.assertEqual(search_list, original_list)
                self.assertFalse(keychain.exists())

    def test_mac_aborts_before_mutation_if_default_is_absent_or_uncertain(self):
        domain = ('-d', 'user')
        list_argv = ['/usr/bin/security', 'list-keychains', *domain]
        user_argv = ['/usr/bin/security', 'default-keychain', *domain]
        effective_argv = ['/usr/bin/security', 'default-keychain']
        listing = '    "/test job/other.keychain-db"\n'
        user_missing = 'security: SecKeychainCopyDomainDefault user: A default keychain could not be found.\n'
        effective_missing = 'security: SecKeychainCopyDefault: A default keychain could not be found.\n'
        denied = 'security: SecKeychainCopyDomainDefault user: User interaction is not allowed.\n'
        cases = (
            ('missing user default', [(user_argv, 1, '', user_missing)], 'No macOS user default keychain'),
            ('unreadable user default', [(user_argv, 1, '', denied)], 'state could not be read'),
            ('missing effective default', [(user_argv, 0, listing, ''), (effective_argv, 1, '', effective_missing)],
             'effective macOS default keychain does not match'),
        )
        for scenario, reads, error in cases:
            with self.subTest(scenario=scenario), tempfile.TemporaryDirectory() as temporary:
                directory = Path(temporary)
                results = {tuple(result[0]): subprocess.CompletedProcess(*result)
                           for result in [(list_argv, 0, listing, ''), *reads]}

                def security(argv, **_options):
                    if tuple(argv) not in results:
                        self.fail(f'Unexpected security {argv[1]} invocation')
                    return results[tuple(argv)]

                with mock.patch.object(runner.subprocess, 'run', side_effect=security) as run:
                    with self.assertRaisesRegex(RuntimeError, error):
                        with runner.private_keychain(directory):
                            self.fail('Reached the test phases without a restorable default')
                self.assertEqual([tuple(call.args[0]) for call in run.call_args_list], list(results))
                self.assertEqual(list(directory.iterdir()), [])

    def test_rejects_self_hosted_job_before_opening_a_vault(self):
        env = dict(GITHUB_ACTIONS='true', RUNNER_ENVIRONMENT='self-hosted', RUNNER_OS='macOS')
        with (mock.patch.dict(os.environ, env), mock.patch.object(runner.sys, 'platform', 'darwin'),
              mock.patch.object(runner, 'private_keychain') as keychain):
            with self.assertRaisesRegex(RuntimeError, 'requires a GitHub-hosted'):
                runner.main()
            keychain.assert_not_called()
