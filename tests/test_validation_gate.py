#!/usr/bin/env python3
"""Regression tests for the final validation gate's required-step selection."""
import importlib.util
import json
import os
import re
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path
from unittest import mock

from tests.workflow_shell import workflow_bash

ROOT = Path(__file__).resolve().parent.parent
WORKFLOW = ROOT / ".github/workflows/dotnet-desktop.yml"


def load(name, filename):
    spec = importlib.util.spec_from_file_location(name, ROOT / "scripts" / filename)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


compute = load("compute_required", "compute-validation-required.py")
with mock.patch.object(sys, "path", [str(ROOT / "scripts"), *sys.path]):
    balance = load("balance_validation", "balance-validation.py")
aggregate = load("aggregate_gates", "aggregate-release-gates.py")
SCENARIOS = list(compute.TARGETED_STEPS)
PLATFORMS = [("Linux", "lane-a", "X64"), ("Windows", "lane-a", "X64"), ("macOS", "native", "ARM64")]


class Ctx:
    def __init__(self, **values):
        self.__dict__.update(values)

    def __getattr__(self, name):
        return ""


def workflow_steps():
    """Return {id: if-expression or None} for the validate job's steps."""
    steps, current = {}, None
    # Scope to validate: independent candidate jobs have their own required
    # phases and must not masquerade as validation/offline-retest steps.
    text = WORKFLOW.read_text(encoding="utf-8")
    validate = re.search(r"^  validate:\n(.*?)(?=^  [a-z][a-z0-9-]+:|\Z)", text, re.M | re.S)[1]
    for line in validate.splitlines():
        m = re.match(r"^      - (?:name:.*|uses:.*)$", line)
        if m:
            current = {"id": None, "if": None}
            continue
        if current is None:
            continue
        m = re.match(r"^\s+id: (\w+)\s*$", line)
        if m:
            current["id"] = m.group(1)
            steps[current["id"]] = current
        m = re.match(r"^        if: (.*)$", line)
        if m:
            current["if"] = m.group(1).strip()
    return {k: v["if"] for k, v in steps.items()}


def predicate(expr, event, mode, scenario, full, runner_os, arch, lane=None, shard=None, row=None,
              platform="all", build_outcome="success"):
    if expr is None:
        return True
    py = re.sub(r"!(?!=)", " not ", expr).replace("&&", " and ").replace("||", " or ")
    py = py.replace("always()", "True").replace("true", "True")
    row = row or dict(full=full, lane=lane or ("native" if runner_os == "macOS" else "lane-a"),
                      mac_shard=shard or (1 if runner_os == "macOS" else 0), balanced=False, scenes="", tasks=[])
    env = {
        "github": Ctx(event_name=event), "inputs": Ctx(mode=mode, scenario=scenario, platform=platform),
        "matrix": Ctx(**row), "runner": Ctx(os=runner_os, arch=arch),
        "contains": lambda values, value: value in values,
        "steps": Ctx(smoke_cache_image=Ctx(outputs=Ctx(version="")), build_all=Ctx(outcome=build_outcome)),
    }
    return bool(eval(py, {"__builtins__": {}}, env))


def runs(step_if, scenario, runner_os, arch="X64", event="workflow_dispatch", mode="validate"):
    return predicate(step_if, event, mode, scenario, True, runner_os, arch)


def outcomes(required, skipped=(), failed=()):
    return {n: {"outcome": "skipped" if n in skipped else "failure" if n in failed else "success"} for n in required}


class RequiredSelectionTests(unittest.TestCase):
    def req(self, scenario, os_="Linux", lane="lane-a", event="workflow_dispatch", mode="validate", arch="X64"):
        return compute.required_steps(event, mode, scenario, lane, os_, arch)

    def test_empty_scenario_on_push_and_pr_uses_full_requirements(self):
        for event in ("push", "pull_request"):
            required = self.req("", event=event)
            self.assertIn("build_all", required)
            self.assertIn("core_tests", required)
            self.assertEqual(required, self.req("all"))

    def test_selected_scenario_requires_its_steps_and_build_prerequisites(self):
        required = self.req("gallery-features")
        for step in ("record_source", "smoke_restore", "smoke_assets", "smoke_build", "plugin_delivery", "linux_setup", "gallery_features"):
            self.assertIn(step, required)
        self.assertNotIn("media_input", required)
        self.assertNotIn("build_all", required)
        self.assertNotIn("core_tests", required)
        self.assertIn("prepare_desktop", self.req("gif-playback", "Windows"))
        self.assertIn("prepare_desktop", self.req("gif-playback", "macOS", "native", arch="ARM64"))

    def test_nonfull_lanes_only_require_record_source_when_targeted(self):
        self.assertEqual(self.req("media-input", "Linux", "lane-b"), ["record_source"])
        self.assertEqual(self.req("all", "Linux", "lane-b"), ["record_source", "core_tests"])

    def test_skipped_selected_scenario_fails_gate(self):
        for scenario in SCENARIOS:
            required = self.req(scenario)
            step = compute.TARGETED_STEPS[scenario][-1]
            result = aggregate.step_gate(outcomes(required, skipped={step}), required)
            self.assertFalse(result["passed"], scenario)
            self.assertIn(step, result["requiredNotSuccessful"])
        required = self.req("gif-playback")
        self.assertFalse(aggregate.step_gate(outcomes(required, skipped={"smoke_build"}), required)["passed"])
        self.assertFalse(aggregate.step_gate({"record_source": {"outcome": "success"}}, required)["passed"])

    def test_successful_targeted_scenario_passes_gate(self):
        for scenario in SCENARIOS:
            required = self.req(scenario)
            observed = outcomes(required, skipped={"build_all", "core_tests", "dev_build"})
            self.assertTrue(aggregate.step_gate(observed, required)["passed"], scenario)

    def test_failed_targeted_step_fails_gate(self):
        required = self.req("media-input")
        self.assertFalse(aggregate.step_gate(outcomes(required, failed={"media_input"}), required)["passed"])


class WorkflowConsistencyTests(unittest.TestCase):
    def test_native_booru_keyring_commands_and_exit_status(self):
        workflow = WORKFLOW.read_text(encoding="utf-8")
        step = workflow.split("        id: native_booru_keyring\n", 1)[1].split("\n      - ", 1)[0]
        self.assertIn("        shell: bash\n", step)
        body = step.split("        run: |\n", 1)[1]
        runner = "scripts/run-native-booru-keyring.py"
        both = [runner, runner + " --mac-cleanup"]
        stub = """python() {
            echo "$*"
            if [[ $# == 1 ]]; then return "$NORMAL_EXIT"; fi
            return "$CLEANUP_EXIT"
        }
        """
        cases = (
            ("macos-15", "ARM64", 0, 0, both, 0),
            ("macos-15", "ARM64", 7, 0, [runner], 7),
            ("macos-15", "ARM64", 0, 9, both, 9),
            ("macos-15", "X64", 0, 0, [runner], 1),
            ("macos-15-intel", "X64", 0, 0, [runner], 0),
            ("windows-2022", "X64", 0, 0, [runner], 0),
        )
        for platform, arch, normal, cleanup, expected, status in cases:
            with self.subTest(platform=platform, arch=arch, normal=normal, cleanup=cleanup):
                script = stub + body.replace("${{ matrix.os }}", platform)
                result = subprocess.run([workflow_bash(), "--noprofile", "--norc", "-e", "-o", "pipefail"],
                                        input=script.encode(), capture_output=True, timeout=10,
                                        env=dict(os.environ, RUNNER_ARCH=arch, NORMAL_EXIT=str(normal),
                                                 CLEANUP_EXIT=str(cleanup)))
                self.assertEqual(result.stdout.decode().splitlines(), expected)
                self.assertEqual(result.returncode, status, result.stderr)

    def test_native_booru_keyring_selector_and_required_outcome(self):
        step = "native_booru_keyring"
        steps = workflow_steps()
        self.assertLess(list(steps).index("build_all"), list(steps).index(step))
        windows = ("windows-2022", "lane-c")
        arm_mac = ("macos-15", "native")
        intel_mac = ("macos-15-intel", "native")
        cases = (
            ("push", "validate", "", "all", "lane-c", [windows, arm_mac]),
            ("pull_request", "validate", "", "all", "lane-c", [windows, arm_mac]),
            ("workflow_dispatch", "stable-candidate", "all", "all", "lane-c", [windows, arm_mac]),
            ("workflow_dispatch", "validate", "all", "all", "lane-c", [windows, arm_mac]),
            ("workflow_dispatch", "validate", "all", "macos-15", "lane-c", [arm_mac]),
            ("workflow_dispatch", "validate", "all", "macos-15-intel", "lane-c", [intel_mac]),
            ("workflow_dispatch", "offline-retest", "all", "windows-2022", "lane-c", [windows]),
            ("workflow_dispatch", "offline-retest", "all", "all", "lane-c", [windows]),
            ("workflow_dispatch", "offline-retest", "all", "windows-2022", "lane-b", []),
            ("workflow_dispatch", "validate", "gui-only", "all", "lane-c", []),
            ("workflow_dispatch", "validate", "selection", "macos-15", "lane-c", []),
        )
        for event, mode, scenario, platform, lane, expected in cases:
            for portable_shards, macos_shards in ((4, 8), (5, 9), (12, 12)):
                with self.subTest(mode=mode, scenario=scenario, platform=platform, lane=lane,
                                  portable_shards=portable_shards, macos_shards=macos_shards):
                    rows = balance.matrix(event, mode, scenario, platform, lane, portable_shards, macos_shards)["include"]
                    selected = []
                    for row in rows:
                        required = row["required"].split(",")
                        selected_by_workflow = predicate(steps[step], event, mode, scenario, row["full"], "", "",
                                                         row=row, platform=platform)
                        self.assertEqual(step in required, selected_by_workflow)
                        if not selected_by_workflow:
                            continue
                        selected.append((row["os"], row["lane"]))
                        self.assertIn("build_all", required)
                        self.assertFalse(predicate(steps[step], event, mode, scenario, row["full"], "", "",
                                                   row=row, platform=platform, build_outcome="failure"))
                        self.assertFalse(aggregate.step_gate(outcomes(required, skipped={step}), required)["passed"])
                        self.assertFalse(aggregate.step_gate(outcomes(required, failed={step}), required)["passed"])
                        self.assertFalse(aggregate.step_gate(outcomes(set(required) - {step}), required)["passed"])
                    self.assertCountEqual(expected, selected)

    def test_required_steps_exist_and_actually_run_per_workflow_predicates(self):
        steps = workflow_steps()
        for scenario in set(SCENARIOS) - {"gui-only"}:
            for os_, lane, arch in PLATFORMS:
                required = compute.required_steps("workflow_dispatch", "validate", scenario, lane, os_, arch)
                for step in required:
                    self.assertIn(step, steps, step)
                    self.assertTrue(runs(steps[step], scenario, os_, arch), f"{step} skipped for {scenario} on {os_}")

    def test_scenario_steps_are_not_forced_when_workflow_skips_them(self):
        steps = workflow_steps()
        for scenario in ("selection", "gallery-errors", "gif-playback", "gallery-features", "media-input"):
            required = compute.required_steps("workflow_dispatch", "validate", scenario, "lane-a", "Linux", "X64")
            for step in ("smoke_normal", "first_run", "media_input", "gif_playback", "gallery_errors", "gallery_features"):
                if step not in required:
                    continue
                self.assertTrue(runs(steps[step], scenario, "Linux"))

    def test_full_requirements_run_on_push_and_pull_request(self):
        self.check_planned_workflow("push", "", "")
        self.check_planned_workflow("pull_request", "", "")

    def check_planned_workflow(self, event, mode, scenario):
        steps = workflow_steps()
        rows = balance.matrix(event, mode, scenario, "all", "lane-c", 5, 9)["include"]
        for row in rows:
            platform = row["os"]
            os_ = "macOS" if row["mac_shard"] else "Linux" if platform.startswith("ubuntu") else "Windows"
            arch = "ARM64" if platform in ("macos-15", "ubuntu-24.04-arm") else "X64"
            required = row["required"].split(",")
            for step in required:
                self.assertTrue(predicate(steps[step], event, mode, scenario, row["full"], os_, arch, row=row),
                                (platform, row["lane"], step))
                self.assertFalse(aggregate.step_gate(outcomes(required, skipped={step}), required)["passed"])
                self.assertFalse(aggregate.step_gate(outcomes(required, failed={step}), required)["passed"])
            checks = (*balance.GUI_TASKS, *balance.UPGRADES, *balance.gui.SPLIT_FAMILIES,
                      "smoke_plugins", "smoke_1_1_registry", "smoke_normal", "tray_host")
            for step in checks:
                self.assertEqual(step in required,
                                 predicate(steps[step], event, mode, scenario, row["full"], os_, arch, row=row),
                                 (platform, row["lane"], step))

    def test_each_worker_requires_offline_and_only_its_assigned_gui(self):
        self.check_planned_workflow("workflow_dispatch", "stable-candidate", "all")
        self.check_planned_workflow("workflow_dispatch", "validate", "gui-only")
        self.assertFalse(predicate(workflow_steps()["mac_tests"], "workflow_dispatch", "validate",
                                   "media-input", True, "macOS", "X64"))

    def test_balanced_cell_rejects_a_skipped_scene_or_replayed_step(self):
        row = balance.matrix("push", "", "", "windows-2022", "lane-c", 5, 9)["include"][0]
        required = row["required"].split(",")
        assigned = row["scenes"].split(",")
        smoke = [dict(id=name, passed=True, cleanup_proven=True) for name in assigned]
        collection = dict(required=assigned, results=smoke, passed=True, complete=True, coverage_complete=True)
        source = "a" * 40
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory)
            (path / "collection.json").write_text(json.dumps(collection), encoding="utf-8")
            manifest = dict(source=source, inventory=balance.scenes.full_scene_inventory(), required=assigned)
            (path / "scene-shard.json").write_text(json.dumps(manifest), encoding="utf-8")
            balance.verify_cell(row, outcomes(required), path, source)
            with self.assertRaisesRegex(ValueError, "Wrong source"):
                balance.verify_cell(row, outcomes(required), path, "b" * 40)
            with self.assertRaisesRegex(ValueError, "Unexpected GUI/upgrade result"):
                balance.verify_cell(row, outcomes(required + ["gif_playback"]), path, source)
            smoke.pop()
            (path / "collection.json").write_text(json.dumps(collection), encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "Missing/duplicate GUI results"):
                balance.verify_cell(row, outcomes(required), path, source)

    def test_workflow_keeps_continue_on_error_fail_fast_false_and_script_gate(self):
        text = WORKFLOW.read_text(encoding="utf-8")
        self.assertIn("fail-fast: false", text)
        self.assertIn("scripts/balance-validation.py verify-cell", text)
        self.assertNotIn("required=(record_source)", text)
        for step in ("smoke_build", "gallery_features", "media_input"):
            block = text[text.index(f"id: {step}\n"):]
            self.assertIn("continue-on-error: true", block.split("      - ")[0])


def job_conditions():
    """Return {job: if-expression} for the workflow's top-level jobs."""
    jobs, current = {}, None
    in_jobs = False
    for line in WORKFLOW.read_text(encoding="utf-8").splitlines():
        if line == "jobs:":
            in_jobs = True
        elif in_jobs and (m := re.match(r"^  ([a-z][\w-]*):\s*$", line)):
            current = m.group(1)
            jobs[current] = None
        elif in_jobs and current and (m := re.match(r"^    if: (.*)$", line)):
            expr = m.group(1).strip()
            jobs[current] = expr[3:-2].strip() if expr.startswith("${{") else expr
    return jobs


class OfflineRetestTests(unittest.TestCase):
    def req(self, lane="lane-c", os_="Linux", scenario="all"):
        return compute.required_steps("workflow_dispatch", "offline-retest", scenario, lane, os_, "X64")

    def test_guard_rejects_invalid_scope(self):
        for lane in ("lane-m", "native", ""):
            with self.assertRaises(ValueError):
                self.req(lane=lane)
        with self.assertRaises(ValueError):
            self.req(os_="macOS")
        for scenario in ("selection", "gui-only", "media-input"):
            with self.assertRaises(ValueError):
                self.req(scenario=scenario)

    def test_required_steps_include_the_native_runtime_for_linux(self):
        steps = workflow_steps()
        for lane in ("lane-a", "lane-b", "lane-c", "lane-d"):
            for os_ in ("Linux", "Windows"):
                required = self.req(lane=lane, os_=os_)
                native_runtime = ["linux_setup"] if os_ == "Linux" else []
                self.assertEqual(["offline_retest_guard", "record_source", "restore_release", "build_all",
                                  "process_probe", *native_runtime, "core_tests"], required)
                for step in required:
                    self.assertIn(step, steps)
                    self.assertTrue(
                        predicate(steps[step], "workflow_dispatch", "offline-retest", "all", False, os_, "X64"), step)

    def test_only_build_and_core_test_steps_run_on_a_nonfull_lane(self):
        expected = {"checkout_source", "offline_retest_guard", "setup_dotnet", "record_source", "dev_build",
                    "restore_release", "retain_release_assets", "build_all", "process_probe", "core_tests",
                    "validation_summary"}
        for os_ in ("Linux", "Windows"):
            ran = {step for step, expr in workflow_steps().items()
                   if predicate(expr, "workflow_dispatch", "offline-retest", "all", False, os_, "X64")}
            self.assertEqual(expected | ({"linux_setup"} if os_ == "Linux" else set()), ran)

    def test_linux_native_runtime_is_installed_before_the_offline_shard(self):
        steps = list(workflow_steps())
        self.assertLess(steps.index("linux_setup"), steps.index("core_tests"))

    def test_mode_cannot_run_any_staging_release_or_packaging_job(self):
        for job, expr in job_conditions().items():
            ran = predicate(expr, "workflow_dispatch", "offline-retest", "all", False, "Linux", "X64")
            # The always-run status rollup does no staging/release/package work.
            self.assertEqual(job in {"validate-plan", "validate", "full-sweep-aggregate"}, ran, job)

    def test_smoke_retest_runs_only_reusable_smoke_and_status_rollup(self):
        for job, expr in job_conditions().items():
            ran = predicate(expr, "workflow_dispatch", "smoke-retest", "all", False, "Linux", "X64")
            self.assertEqual(job in {"smoke-retest", "full-sweep-aggregate"}, ran, job)

    def test_platform_retest_is_isolated_and_requires_both_platforms(self):
        for job, expr in job_conditions().items():
            ran = predicate(expr, "workflow_dispatch", "platform-retest", "all", False, "Windows", "X64")
            self.assertEqual(job in {"platform-retest", "full-sweep-aggregate"}, ran, job)
        workflow = WORKFLOW.read_text(encoding="utf-8")
        block = workflow.split("\n  platform-retest:\n", 1)[1].split("\n  full-sweep-aggregate:", 1)[0]
        self.assertEqual(re.findall(r"^          - os: (.+)$", block, re.M), ["windows-2022", "macos-15-intel"])
        self.assertNotIn("continue-on-error", block)
        self.assertIn("strict=platform-retest", workflow)
        self.assertIn("fail-fast: false", block)
        self.assertIn("scripts/retest-windows-gallery.py", block)
        self.assertIn('--scenes "$GUI_CI_SCENES"', block)
        for group in re.findall(r"^            scenes: (.+)$", block, re.M):
            names = group.split(",")
            self.assertEqual(len(names), len(set(names)))
            self.assertTrue(set(names) <= set(balance.scenes.full_scene_inventory()))

    def test_windows_retest_requires_every_parameter_and_no_skips(self):
        import io
        import xml.etree.ElementTree as ET
        retest = load("windows_gallery", "retest-windows-gallery.py")
        root = ET.Element("TestRun")
        for name in retest.CASES:
            ET.SubElement(root, "UnitTestResult", testName=retest.PREFIX + name, outcome="Passed")
        self.assertEqual(len(root), 8)
        retest.verify(io.BytesIO(ET.tostring(root)))
        for outcome in ("Failed", "NotExecuted"):
            root[0].set("outcome", outcome)
            with self.assertRaises(ValueError):
                retest.verify(io.BytesIO(ET.tostring(root)))
        root.remove(root[0])
        with self.assertRaises(ValueError):
            retest.verify(io.BytesIO(ET.tostring(root)))
        root.append(root[0])
        with self.assertRaises(ValueError):
            retest.verify(io.BytesIO(ET.tostring(root)))

    def test_candidate_modes_keep_complete_requirements(self):
        for mode in ("prerelease-candidate", "stable-candidate"):
            required = compute.required_steps("workflow_dispatch", mode, "all", "lane-a", "Linux", "X64")
            self.assertIn("candidate_matrix", required)
            self.assertIn("smoke_normal", required)
            self.assertNotIn("offline_retest_guard", required)
            self.assertEqual(compute.required_steps("workflow_dispatch", mode, "all", "lane-a", "Linux", "X64"),
                             compute.required_steps("workflow_dispatch", mode, "", "lane-a", "Linux", "X64"))


if __name__ == "__main__":
    unittest.main()
