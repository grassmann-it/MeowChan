"""Unit tests for scripts/acceptance/run-native-acceptance.py and INT-R10 DesktopSmoke registration."""

from __future__ import annotations

import importlib.util
import json
from pathlib import Path
import re
import subprocess
import tempfile
import unittest
from unittest import mock


ROOT = Path(__file__).resolve().parents[1]
RUNNER_PATH = ROOT / "scripts/acceptance/run-native-acceptance.py"
SMOKE_SCENARIOS = ROOT / "tests/MeowChan.DesktopSmoke/SmokeScenarios.cs"
SMOKE_RUNS = ROOT / "tests/MeowChan.DesktopSmoke/SmokeScenarios.Runs.cs"
CI_SCENES = ROOT / "scripts/run-gui-ci-scenes.py"

SPEC = importlib.util.spec_from_file_location("run_native_acceptance", RUNNER_PATH)
assert SPEC is not None and SPEC.loader is not None
runner_mod = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(runner_mod)

CI_SPEC = importlib.util.spec_from_file_location("run_gui_ci_scenes", CI_SCENES)
assert CI_SPEC is not None and CI_SPEC.loader is not None
ci_scenes = importlib.util.module_from_spec(CI_SPEC)
CI_SPEC.loader.exec_module(ci_scenes)


class NativeAcceptanceRunnerTests(unittest.TestCase):
    def test_inventory_matches_run_gui_ci_scenes_and_registry(self) -> None:
        self.assertEqual(len(runner_mod.BASE_29_SCENES), 29)
        self.assertEqual(len(runner_mod.GALLERY_ERROR_SCENES), 4)
        self.assertEqual(list(runner_mod.ALL_33_SCENES), ci_scenes.full_scene_inventory())

        scenarios_src = SMOKE_SCENARIOS.read_text(encoding="utf-8")
        runs_src = SMOKE_RUNS.read_text(encoding="utf-8")
        registered_ids = set(re.findall(r'(?:Mode|Root|Branch|Nested|Alternative)\("([a-z0-9-]+)"', scenarios_src))
        registered_selectors = set(re.findall(r'"(MEOWCHAN_[A-Z0-9_]+_ONLY)"', scenarios_src))
        bound_runs = set(re.findall(r'^        \["([a-z0-9-]+)"\] = new\(SmokeStage\.', runs_src, flags=re.MULTILINE))

        # Every registry ID and INT-R10 ID referenced by the acceptance runner must exist in SmokeScenarios.cs.
        for scenario_id in runner_mod.ALL_REGISTRY_IDS:
            self.assertIn(scenario_id, registered_ids, f"Unregistered registry id: {scenario_id}")
        for scenario_id in runner_mod.INT_R10_REGISTRY_IDS:
            self.assertIn(scenario_id, bound_runs, f"Unbound INT-R10 run id: {scenario_id}")

        # Every MEOWCHAN_*_ONLY selector named in the acceptance runner script must be registered.
        script_selectors = set(re.findall(r"MEOWCHAN_[A-Z0-9_]+_ONLY", RUNNER_PATH.read_text(encoding="utf-8")))
        self.assertTrue(script_selectors.issubset(registered_selectors), script_selectors - registered_selectors)

    def test_refuses_output_inside_repository_checkout(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            fake_dll = Path(tmp) / "MeowChan.DesktopSmoke.dll"
            fake_dll.write_bytes(b"")
            inside = ROOT / "tmp-illegal-evidence"
            with self.assertRaises(ValueError):
                runner_mod.main(
                    ["--assembly", str(fake_dll), "--output", str(inside), "--phase", "int-r10"],
                    repo_root=ROOT,
                )

    def test_all_phases_pass_with_fail_closed_evidence_and_summary(self) -> None:
        calls: list[list[str]] = []

        def fake_run(command: list[str], *, cwd: Path, env: dict[str, str], timeout: int) -> subprocess.CompletedProcess[str]:
            calls.append(command)
            if "scripts/run-gui-ci-scenes.py" in command:
                out = Path(command[command.index("--output") + 1])
                out.mkdir(parents=True, exist_ok=True)
                ids = list(runner_mod.ALL_33_SCENES)
                (out / "collection.json").write_text(
                    json.dumps(
                        {
                            "required": ids,
                            "results": [{"id": i, "passed": True, "cleanup_proven": True} for i in ids],
                            "complete": True,
                            "coverage_complete": True,
                            "passed": True,
                        }
                    ),
                    encoding="utf-8",
                )
            elif "--registry" in command:
                out = Path(command[command.index("--output") + 1])
                out.mkdir(parents=True, exist_ok=True)
                selected = [command[i + 1] for i, token in enumerate(command) if token == "--only"]
                (out / "registry.json").write_text(
                    json.dumps(
                        {
                            "complete": True,
                            "interrupted": False,
                            "counts": {"passed": len(selected), "failed": 0, "skipped": 0},
                            "failed": [],
                            "results": [{"id": i, "status": "passed", "passed": True} for i in selected],
                        }
                    ),
                    encoding="utf-8",
                )
            else:
                out = Path(command[command.index("--output") + 1])
                mode = command[command.index("--mode") + 1]
                out.mkdir(parents=True, exist_ok=True)
                (out / "results.json").write_text(
                    json.dumps(
                        {
                            "passed": True,
                            "selected_modes": [mode],
                            "results": [{"mode": mode, "passed": True, "exit_code": 0, "error": None}],
                        }
                    ),
                    encoding="utf-8",
                )
                if "--report" in command:
                    audio = Path(command[command.index("--report") + 1])
                    audio.write_text(
                        json.dumps({"status": "passed", "cleanup": {"complete": True}}),
                        encoding="utf-8",
                    )
            return subprocess.CompletedProcess(command, 0, "ok\n", "")

        with tempfile.TemporaryDirectory() as tmp:
            fake_dll = Path(tmp) / "MeowChan.DesktopSmoke.dll"
            fake_dll.write_bytes(b"")
            out_dir = Path(tmp) / "evidence"
            with mock.patch.object(runner_mod.sys, "platform", "linux"):
                rc = runner_mod.main(
                    ["--assembly", str(fake_dll), "--output", str(out_dir), "--phase", "all"],
                    repo_root=ROOT,
                    runner=fake_run,
                )
            self.assertEqual(rc, 0)
            report = json.loads((out_dir / "native-acceptance-report.json").read_text(encoding="utf-8"))
            self.assertTrue(report["passed"])
            by_phase = {p["phase"]: p for p in report["phases"]}
            self.assertEqual(by_phase["scenes"]["passed_count"], 33)
            self.assertEqual(by_phase["dedicated"]["passed_count"], 8)
            self.assertEqual(by_phase["registry"]["passed_count"], len(runner_mod.ALL_REGISTRY_IDS))
            summary = (out_dir / "native-acceptance-summary.md").read_text(encoding="utf-8")
            self.assertIn("BESTANDEN", summary)
            # 1 scenes call + 8 dedicated calls + 1 registry call = 10 calls.
            self.assertEqual(len(calls), 10)

    def test_int_r10_phase_fails_closed_when_one_scenario_skipped(self) -> None:
        def fake_run(command: list[str], *, cwd: Path, env: dict[str, str], timeout: int) -> subprocess.CompletedProcess[str]:
            out = Path(command[command.index("--output") + 1])
            out.mkdir(parents=True, exist_ok=True)
            selected = [command[i + 1] for i, token in enumerate(command) if token == "--only"]
            results = [{"id": i, "status": "passed", "passed": True} for i in selected[:-1]]
            results.append({"id": selected[-1], "status": "skipped", "passed": None})
            (out / "registry.json").write_text(
                json.dumps(
                    {
                        "complete": True,
                        "interrupted": False,
                        "counts": {"passed": len(selected) - 1, "failed": 0, "skipped": 1},
                        "failed": [],
                        "results": results,
                    }
                ),
                encoding="utf-8",
            )
            return subprocess.CompletedProcess(command, 1, "", "skipped\n")

        with tempfile.TemporaryDirectory() as tmp:
            fake_dll = Path(tmp) / "MeowChan.DesktopSmoke.dll"
            fake_dll.write_bytes(b"")
            out_dir = Path(tmp) / "evidence-fail"
            rc = runner_mod.main(
                ["--assembly", str(fake_dll), "--output", str(out_dir), "--phase", "int-r10"],
                repo_root=ROOT,
                runner=fake_run,
            )
            self.assertEqual(rc, 1)
            report = json.loads((out_dir / "native-acceptance-report.json").read_text(encoding="utf-8"))
            self.assertFalse(report["passed"])
            self.assertIn("FEHLGESCHLAGEN", (out_dir / "native-acceptance-summary.md").read_text(encoding="utf-8"))


if __name__ == "__main__":
    unittest.main()
