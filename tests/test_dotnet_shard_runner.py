import importlib.util
import io
import json
import os
import signal
import subprocess
import sys
import tempfile
import unittest
import xml.etree.ElementTree as ET
from contextlib import redirect_stderr, redirect_stdout
from functools import partial
from pathlib import Path
from unittest import mock


ROOT = Path(__file__).parents[1]
RUNNER_PATH = ROOT / "scripts" / "run-dotnet-shards.py"
SPEC = importlib.util.spec_from_file_location("dotnet_shard_runner", RUNNER_PATH)
runner = importlib.util.module_from_spec(SPEC)
sys.modules[SPEC.name] = runner
assert SPEC.loader is not None
SPEC.loader.exec_module(runner)


EXPECTED_SHARDS = {
    "shard-01": ["tests/MeowChan.Tests/MeowChan.Tests.csproj"],
    "shard-02": ["tests/MeowChan.DesktopTests/MeowChan.DesktopTests.csproj"],
    "shard-03": ["tests/MeowChan.PluginRuntime.Tests/MeowChan.PluginRuntime.Tests.csproj"],
    "shard-04": ["tests/MeowChan.PluginFilters.Tests/MeowChan.PluginFilters.Tests.csproj"],
    "shard-05": ["tests/MeowChan.SourceAdapter.Tests/MeowChan.SourceAdapter.Tests.csproj"],
    "shard-06": [
        "tests/MeowChan.OfficialPlugins.Tests/MeowChan.OfficialPlugins.Tests.csproj",
        "tests/MeowChan.ExamplePlugins.Tests/MeowChan.ExamplePlugins.Tests.csproj",
    ],
    "shard-07": [
        "tests/MeowChan.PluginCompiler.Tests/MeowChan.PluginCompiler.Tests.csproj",
        "tests/MeowChan.PluginHost.Configuration.Tests/MeowChan.PluginHost.Configuration.Tests.csproj",
        "tests/MeowChan.PluginSdk.Tests/MeowChan.PluginSdk.Tests.csproj",
    ],
    "shard-08": [
        "tests/MeowChan.ImageHeader.Tests/MeowChan.ImageHeader.Tests.csproj",
        "tests/MeowChan.MetadataFilters.Tests/MeowChan.MetadataFilters.Tests.csproj",
        "tests/MeowChan.OriginalMediaHttp.Tests/MeowChan.OriginalMediaHttp.Tests.csproj",
    ],
}


class FakeProcess:
    def __init__(self, *, timeout_first=False):
        self.pid = 4242
        self.returncode = None
        self.timeout_first = timeout_first
        self.wait_calls = 0
        self.signals = []
        self.killed = False

    def wait(self, timeout=None):
        self.wait_calls += 1
        if self.timeout_first and self.wait_calls == 1:
            raise subprocess.TimeoutExpired("fake", timeout)
        self.returncode = 124 if self.killed else 0
        return self.returncode

    def send_signal(self, value):
        self.signals.append(value)

    def terminate(self):
        self.signals.append("terminate")

    def kill(self):
        self.killed = True

EXPECTED_LANES = {
    "lane-a": ["shard-02", "shard-08"],
    "lane-b": ["shard-01", "shard-06"],
    "lane-c": ["shard-03", "shard-07"],
    "lane-d": ["shard-04", "shard-05"],
}


class DotnetShardRunnerTests(unittest.TestCase):
    def test_reused_results_ignore_prior_trx_when_current_failure_produces_none(self):
        project_path = EXPECTED_SHARDS["shard-03"][0]
        project = Path(project_path).stem
        prior_xml = (b'<TestRun><Results><UnitTestResult testId="1" outcome="Failed"/></Results>'
                     b'<TestDefinitions><UnitTest id="1"><TestMethod className="Foreign.Tests" '
                     b'name="PriorFailure"/></UnitTest></TestDefinitions></TestRun>')
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            directory = root / "shard-03" / project
            directory.mkdir(parents=True)
            legacy = directory / (project + ".trx")
            legacy.write_bytes(prior_xml)
            future_ns = 2_000_000_000_000_000_000
            os.utime(legacy, ns=(future_ns, future_ns))
            attempts = []

            def launch(command, **kwargs):
                if command[2] != project_path:
                    return FakeProcess()
                logger = next(arg for arg in command if arg.startswith("trx;LogFileName="))
                trx = directory / logger.split("=", 1)[1]
                attempts.append(trx)
                if len(attempts) == 1:
                    trx.write_bytes(prior_xml.replace(b"Foreign.Tests", b"Current.Tests")
                                    .replace(b"PriorFailure", b"CurrentFailure"))
                    os.utime(trx, ns=(future_ns, future_ns))
                return mock.Mock(returncode=23)

            def shard(name, projects, **kwargs):
                return runner.run_shard(name, projects, project_runner=partial(runner.run_project, popen_factory=launch), **kwargs)

            def run():
                with redirect_stdout(io.StringIO()) as output, redirect_stderr(io.StringIO()) as diagnostics:
                    code = runner.run_all(results_root=root, repo_root=ROOT, dotnet="dotnet", lane="lane-c",
                        shard_timeout_seconds=10, light_shard_timeout_seconds=10, project_timeout_seconds=10,
                        light_project_timeout_seconds=10, cleanup_grace_seconds=0, shard_runner=shard)
                self.assertEqual(1, code)
                self.assertEqual(23, json.loads((directory / "status.json").read_text())["exit_code"])
                return output.getvalue(), diagnostics.getvalue()

            with mock.patch.object(runner.time, "time_ns", return_value=future_ns - 1):
                status = f"shard-03 {project}: failed exit=23"
                log, diagnostics = run()
                self.assertIn(status + " failed tests: Current.Tests.CurrentFailure\n", log)
                self.assertIn("Current.Tests.CurrentFailure case=1 outcome=Failed", diagnostics)
                retry_log, diagnostics = run()
                self.assertIn(status + "\n", retry_log)
                self.assertNotIn("failed tests:", retry_log)
                self.assertEqual(f"shard-03 {project}: TRX unavailable\n", diagnostics)
            self.assertEqual(prior_xml, legacy.read_bytes())
            self.assertTrue(attempts[0].is_file())
            self.assertFalse(attempts[1].exists())

    def test_normal_project_failure_prints_safe_cases_and_frames_beyond_ten_methods(self):
        project = Path(EXPECTED_SHARDS["shard-03"][0]).stem
        private = r"\\private-host\share\case-98.7"
        source = "tests/MeowChan.Tests/ProfileDatabaseDrainTests.cs"
        later_source = "libmeowchan/Persistence/ProfileDatabaseGate.cs"
        execution = "00000000-0000-0000-0000-000000000001"
        with tempfile.TemporaryDirectory() as temporary:
            directory = Path(temporary) / "shard-03" / project

            def launch(command, **kwargs):
                if command[2] != EXPECTED_SHARDS["shard-03"][0]:
                    return FakeProcess()
                root = ET.Element("TestRun", xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010")
                results = ET.SubElement(root, "Results")
                definitions = ET.SubElement(root, "TestDefinitions")
                def row(identity, member, outcome="Failed", cls="Example.Tests", stack=None):
                    result = ET.SubElement(results, "UnitTestResult", testId=identity, outcome=outcome, testName=private)
                    error_info = ET.SubElement(ET.SubElement(result, "Output"), "ErrorInfo")
                    ET.SubElement(error_info, "Message").text = private
                    if stack:
                        result.set("executionId", execution)
                        ET.SubElement(error_info, "StackTrace").text = stack
                    unit = ET.SubElement(definitions, "UnitTest", id=identity, name=private)
                    ET.SubElement(unit, "TestMethod", className=cls, name=member)
                for i in range(runner.MAX_FAILURE_NAMES + 1):
                    row(str(i), f"Test{i:02}({private})")
                row("repeat", "Test00", stack=(f"   at Dependency.Entry({private}) in {private}/Example.cs:line 91\n"
                                               f"   at Example.Tests.Test00({private}) in {ROOT / source}:line 39\n"
                                               f"   at Product.Call() in {ROOT / later_source}:line 11"))
                row("ok", "PassedCase", "Passed")
                row("skip", "SkippedCase", "NotExecuted")
                row("path", "Member", cls=private)
                row("ambiguous", "First")
                row("ambiguous", "Second")
                ET.SubElement(results, "UnitTestResult", testId="missing", outcome="Failed", testName=private)
                logger = next(arg for arg in command if arg.startswith("trx;LogFileName="))
                ET.ElementTree(root).write(directory / logger.split("=", 1)[1])
                (directory / "Sequence_other.xml").write_text('<TestSequence><Test Name="Example.Other"/></TestSequence>')
                kwargs["stdout"].write(private.encode())
                return mock.Mock(returncode=23)

            def shard(name, projects, **kwargs):
                return runner.run_shard(name, projects, project_runner=partial(runner.run_project, popen_factory=launch), **kwargs)

            with mock.patch.object(runner.time, "time_ns", return_value=1), \
                 redirect_stdout(io.StringIO()) as output, redirect_stderr(io.StringIO()) as diagnostics:
                code = runner.run_all(results_root=Path(temporary), repo_root=ROOT, dotnet="dotnet", lane="lane-c",
                    shard_timeout_seconds=10, light_shard_timeout_seconds=10, project_timeout_seconds=10,
                    light_project_timeout_seconds=10, cleanup_grace_seconds=0, shard_runner=shard)
            self.assertEqual(1, code)
            self.assertEqual(23, json.loads((directory / "status.json").read_text())["exit_code"])
            log = output.getvalue()
            detail = diagnostics.getvalue()
            names = ", ".join(f"Example.Tests.Test{i:02}" for i in range(runner.MAX_FAILURE_NAMES))
            self.assertIn(f"shard-03 {project}: failed exit=23 failed tests: {names}, ... (omitted_methods=1)\n", log)
            self.assertIn("failed methods=11 cases=16 unmapped_cases=4", detail)
            self.assertEqual(1, detail.count("Example.Tests.Test00"))
            self.assertIn(f"Test00 case=2 outcome=Failed execution={execution} failed_cases=2 frame={source}:39", detail)
            self.assertIn("Example.Tests.Test10 case=1 outcome=Failed failed_cases=1 frame=unavailable", detail)
            for forbidden in (private, temporary, str(ROOT), later_source, "PassedCase", "SkippedCase", "First", "Second", "Example.Other"):
                self.assertNotIn(forbidden, log + detail)
            self.assertIn(private.encode(), next(directory.glob("*.trx")).read_bytes())

    def test_unusable_trx_and_unsafe_or_ambiguous_sequence_leave_process_status(self):
        with tempfile.TemporaryDirectory() as temporary:
            directory = Path(temporary)
            project = dict(project="Example.Tests.csproj", results_directory=temporary, status="timed_out", exit_code=124,
                           command=runner.build_test_command("dotnet", "Example.Tests.csproj", directory))
            shards = [dict(shard="shard-03", projects=[project])]
            def report():
                with redirect_stdout(io.StringIO()) as output:
                    runner._print_project_failures(shards, 0)
                return output.getvalue()
            fallback = "shard-03 Example.Tests: timed_out exit=124\n"
            self.assertEqual(fallback, report())
            trx = directory / "Example.Tests.trx"
            trx.write_text("<TestRun>")
            sequence = directory / "Sequence_attempt.xml"
            for last in ('DisplayName="Private.User"', 'Name="C:\\Users\\private.Test"', 'Name="NoClass"'):
                sequence.write_text(f'<TestSequence><Test Name="Earlier.Test"/><Test {last}/></TestSequence>')
                self.assertEqual(fallback, report())
            sequence.write_text('<TestSequence><Test Name="Known.Last(98.7)" DisplayName="Private.User"/></TestSequence>')
            observed = fallback.rstrip() + " last observed: Known.Last (hang cause unknown)\n"
            self.assertEqual(observed, report())
            trx.write_text('<?xml version="1.0" encoding="unknown-encoding"?><TestRun/>')
            self.assertEqual(observed, report())
            trx.write_text('<!DOCTYPE TestRun [<!ENTITY value "Case">]><TestRun/>')
            self.assertIsNone(runner._diagnostic_xml(trx, 0))
            with mock.patch.object(runner, "MAX_DIAGNOSTIC_BYTES", 8):
                self.assertEqual(fallback, report())
            self.assertIsNone(runner._diagnostic_xml(sequence, sequence.stat().st_mtime_ns + 1))
            (directory / "Sequence_another.xml").write_bytes(sequence.read_bytes())
            self.assertEqual(fallback, report())

    @unittest.skipUnless(hasattr(os, "mkfifo"), "POSIX special files")
    def test_blame_skips_fifo_and_symlinks_without_opening_them(self):
        with tempfile.TemporaryDirectory() as temporary:
            directory = Path(temporary) / "results"
            directory.mkdir()
            target = Path(temporary) / "outside"
            target.mkdir()
            xml = target / "Sequence_old.xml"
            xml.write_text('<TestSequence><Test Name="Outside.Test"/></TestSequence>')
            (directory / "attachment").symlink_to(target, target_is_directory=True)
            (directory / "Sequence_link.xml").symlink_to(xml)
            os.mkfifo(directory / "Sequence_pipe.xml")
            with mock.patch.object(ET, "parse") as reader:
                self.assertIsNone(runner._last_observed(directory, 0))
                reader.assert_not_called()
            current = directory / "Sequence_run.xml"
            current.write_text('<TestSequence><Test Name="Current.Test"/></TestSequence>')
            self.assertEqual("Current.Test", runner._last_observed(directory, 0))

    def test_eight_shards_are_disjoint_and_cover_expected_projects(self):
        self.assertEqual({key: list(value) for key, value in runner.SHARDS.items()}, EXPECTED_SHARDS)
        projects = [project for shard in runner.SHARDS.values() for project in shard]
        self.assertEqual(len(projects), len(set(projects)))
        self.assertEqual(len(runner.SHARDS), 8)

    def test_four_lanes_cover_each_shard_once_and_keep_desktop_tests_alone(self):
        self.assertEqual({key: list(value) for key, value in runner.LANE_SHARDS.items()}, EXPECTED_LANES)
        self.assertEqual(sorted(shard for lane in runner.LANE_SHARDS.values() for shard in lane), sorted(runner.SHARDS))
        self.assertEqual(len({shard for lane in runner.LANE_SHARDS.values() for shard in lane}), 8)
        self.assertEqual(runner.LANE_SHARDS["lane-a"][0], "shard-02")

    def test_command_has_private_results_directory_and_hang_diagnostics(self):
        results = Path("test-results/offline-shards/shard-01/MeowChan.Tests")
        command = runner.build_test_command("dotnet", EXPECTED_SHARDS["shard-01"][0], results)
        self.assertEqual(command[0:3], ["dotnet", "test", EXPECTED_SHARDS["shard-01"][0]])
        self.assertIn("--no-build", command)
        self.assertIn("--no-restore", command)
        self.assertIn("--blame-hang", command)
        self.assertIn("--blame-hang-timeout", command)
        self.assertIn("--results-directory", command)
        self.assertIn(str(results), command)
        self.assertIn("--logger", command)
        self.assertIn("trx;LogFileName=MeowChan.Tests.trx", command)

    def test_process_isolation_uses_new_session_or_windows_process_group(self):
        self.assertEqual(runner.process_creation_kwargs(False), {"start_new_session": True})
        self.assertIn("creationflags", runner.process_creation_kwargs(True))

    def test_posix_timeout_escalates_the_entire_process_group(self):
        process = FakeProcess(timeout_first=True)
        with mock.patch.object(runner.os, "getpgid", return_value=process.pid), mock.patch.object(
            runner.os, "killpg"
        ) as killpg:
            runner.terminate_process_tree(process, cleanup_grace_seconds=0, is_windows=False)
        self.assertEqual(killpg.call_args_list[0].args, (process.pid, signal.SIGTERM))
        self.assertEqual(killpg.call_args_list[1].args, (process.pid, signal.SIGKILL))

    def test_windows_timeout_uses_taskkill_tree_fallback(self):
        process = FakeProcess(timeout_first=True)
        with mock.patch.object(runner.subprocess, "run") as taskkill:
            runner.terminate_process_tree(process, cleanup_grace_seconds=0, is_windows=True)
        taskkill.assert_called_once()
        self.assertEqual(taskkill.call_args.args[0], ["taskkill", "/PID", "4242", "/T", "/F"])

    def test_project_deadline_records_timeout_evidence(self):
        process = FakeProcess(timeout_first=True)
        with tempfile.TemporaryDirectory() as temporary, mock.patch.object(
            runner.os, "getpgid", return_value=process.pid
        ), mock.patch.object(runner.os, "killpg") as killpg:
            result = runner.run_project(
                EXPECTED_SHARDS["shard-01"][0],
                shard_directory=Path(temporary),
                repo_root=ROOT,
                dotnet="dotnet",
                timeout_seconds=0.001,
                cleanup_grace_seconds=0,
                popen_factory=lambda *args, **kwargs: process,
                is_windows=False,
            )
            evidence = json.loads(
                (Path(temporary) / "MeowChan.Tests" / "status.json").read_text()
            )
        self.assertEqual(result.status, "timed_out")
        self.assertEqual(evidence["status"], "timed_out")
        self.assertEqual(evidence["exit_code"], 124)
        self.assertEqual(killpg.call_count, 2)

    def test_run_shard_keeps_projects_sequential_and_records_each_status(self):
        calls = []

        def fake_project(project, **kwargs):
            calls.append(project)
            directory = kwargs["shard_directory"] / Path(project).stem
            result = runner.ProjectResult(
                project=project,
                project_name=Path(project).stem,
                status="passed",
                exit_code=0,
                duration_seconds=0.0,
                timeout_seconds=kwargs["timeout_seconds"],
                results_directory=str(directory),
                log_file=str(directory / "project.log"),
                command=[],
            )
            runner._write_json(directory / "status.json", runner.asdict(result))
            return result

        with tempfile.TemporaryDirectory() as temporary:
            result = runner.run_shard(
                "shard-07",
                EXPECTED_SHARDS["shard-07"],
                results_root=Path(temporary),
                repo_root=ROOT,
                dotnet="dotnet",
                shard_timeout_seconds=10,
                project_timeout_seconds=5,
                cleanup_grace_seconds=0,
                project_runner=fake_project,
                is_windows=False,
            )
            self.assertEqual(calls, EXPECTED_SHARDS["shard-07"])
            self.assertEqual(result.status, "passed")
            self.assertEqual(result.exit_code, 0)
            self.assertTrue((Path(temporary) / "shard-07" / "status.json").is_file())

    def test_lane_aggregate_collects_only_its_two_shards(self):
        called = []

        def fake_shard(shard, projects, **kwargs):
            called.append(shard)
            return runner.ShardResult(
                shard=shard,
                status="passed",
                exit_code=0,
                duration_seconds=0.0,
                timeout_seconds=kwargs["shard_timeout_seconds"],
            )

        with tempfile.TemporaryDirectory() as temporary:
            exit_code = runner.run_all(
                results_root=Path(temporary),
                repo_root=ROOT,
                dotnet="dotnet",
                shard_timeout_seconds=10,
                light_shard_timeout_seconds=5,
                project_timeout_seconds=10,
                light_project_timeout_seconds=5,
                cleanup_grace_seconds=0,
                lane="lane-a",
                shard_runner=fake_shard,
                is_windows=False,
            )
            aggregate = json.loads((Path(temporary) / "aggregate-status.json").read_text())
        self.assertEqual(exit_code, 0)
        self.assertEqual(set(called), set(EXPECTED_LANES["lane-a"]))
        self.assertEqual(aggregate["lane"], "lane-a")
        self.assertEqual([item["shard"] for item in aggregate["shards"]], EXPECTED_LANES["lane-a"])

    def test_aggregate_collects_other_shards_after_one_runner_error(self):
        called = []

        def fake_shard(shard, projects, **kwargs):
            called.append(shard)
            if shard == "shard-03":
                raise RuntimeError("synthetic shard failure")
            return runner.ShardResult(
                shard=shard,
                status="passed",
                exit_code=0,
                duration_seconds=0.0,
                timeout_seconds=kwargs["shard_timeout_seconds"],
            )

        with tempfile.TemporaryDirectory() as temporary, mock.patch.object(
            runner, "_print_project_failures", side_effect=BrokenPipeError
        ):
            root = Path(temporary)
            exit_code = runner.run_all(
                results_root=root,
                repo_root=ROOT,
                dotnet="dotnet",
                shard_timeout_seconds=10,
                light_shard_timeout_seconds=5,
                project_timeout_seconds=10,
                light_project_timeout_seconds=5,
                cleanup_grace_seconds=0,
                shard_runner=fake_shard,
                is_windows=False,
            )
            self.assertEqual(exit_code, 1)
            self.assertEqual(set(called), set(runner.SHARDS))
            aggregate = json.loads((root / "aggregate-status.json").read_text())
            self.assertEqual(aggregate["aggregate_status"], "failed")
            self.assertEqual(len(aggregate["shards"]), 8)
            self.assertEqual(
                next(item for item in aggregate["shards"] if item["shard"] == "shard-03")["status"],
                "runner_error",
            )
            self.assertIn("aggregate_status=failed", (root / "aggregate-status.txt").read_text())

    def test_workflow_uses_two_shard_lanes_and_keeps_macos_watchdog_separate(self):
        workflow = (ROOT / ".github" / "workflows" / "dotnet-desktop.yml").read_text()
        start = workflow.index("      - name: Run core and desktop offline test shards")
        end = workflow.index("      - name: Run native macOS offline test shard", start)
        shard_step = workflow[start:end]
        self.assertIn("python scripts/run-dotnet-shards.py --lane \"${{ matrix.lane }}\"", shard_step)
        self.assertIn("timeout-minutes: 35", shard_step)
        self.assertNotIn("timeout --", shard_step)
        self.assertNotIn("dotnet test MeowChan.sln", shard_step)
        self.assertNotIn("macos-test-watchdog.py", shard_step)
        self.assertIn('matrix.full &&', workflow)
        self.assertIn('name: validation-${{ matrix.os }}-${{ matrix.lane }}-${{ runner.arch }}', workflow)
        self.assertIn('lane-a', workflow)
        self.assertIn('lane-d', workflow)
        mac_step = workflow[end : workflow.index("      - name: Check package layout fixtures", end)]
        self.assertIn("python3 scripts/run-macos-test-shards.py run", mac_step)
        self.assertIn("--shard \"${{ matrix.mac_shard }}\"", mac_step)
        self.assertNotIn("run-dotnet-shards.py", mac_step)


if __name__ == "__main__":
    unittest.main()
