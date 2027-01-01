import re
import runpy
import shlex
import tempfile
import unittest
from contextlib import redirect_stdout
from io import StringIO
from pathlib import Path


WORKFLOW = Path(__file__).parents[1] / ".github" / "workflows" / "dotnet-desktop.yml"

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


class DotnetDesktopWorkflowContractTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        workflow = WORKFLOW.read_text(encoding="utf-8")
        start = workflow.index("      - name: Run core and desktop offline test shards")
        end = workflow.index("      - name: Run native macOS offline test shard", start)
        cls.step = workflow[start:end]

    def test_non_macos_step_uses_selected_two_shard_lane_runner(self):
        self.assertIn("python scripts/run-dotnet-shards.py --lane \"${{ matrix.lane }}\"", self.step)
        self.assertIn("--results-root test-results/offline-shards", self.step)
        self.assertEqual(self.step.count("python scripts/run-dotnet-shards.py"), 1)
        self.assertNotIn("dotnet test MeowChan.sln", self.step)
        self.assertNotIn("timeout --", self.step)

    def test_runner_declares_exactly_eight_disjoint_shards(self):
        runner = (WORKFLOW.parents[2] / "scripts" / "run-dotnet-shards.py").read_text(encoding="utf-8")
        self.assertIn('"shard-01"', runner)
        self.assertIn('"shard-08"', runner)
        shard_keys = set(re.findall(r'"(shard-\d{2})":\s*\(', runner))
        self.assertEqual(shard_keys, set(EXPECTED_SHARDS))
        projects = re.findall(r'"(tests/[^"\n]+\.csproj)"', runner)
        self.assertEqual(len(projects), len(set(projects)))
        self.assertEqual(set(projects), {project for shard in EXPECTED_SHARDS.values() for project in shard})

    def test_each_project_has_private_trx_directory_and_deadline(self):
        self.assertIn("--results-root test-results/offline-shards", self.step)
        self.assertIn("timeout-minutes: 35", self.step)
        self.assertIn("scripts/run-dotnet-shards.py", self.step)

    def test_matrix_expression_has_balanced_parentheses_outside_strings(self):
        workflow = WORKFLOW.read_text(encoding="utf-8")
        expression = next(line for line in workflow.splitlines()
                          if line.strip().startswith("matrix: ${{ fromJSON("))
        expression = re.sub(r"'(?:[^']|'')*'", "", expression)
        depth = 0
        for char in expression:
            depth += (char == "(") - (char == ")")
            self.assertGreaterEqual(depth, 0, "Unexpected closing parenthesis in matrix expression")
        self.assertEqual(0, depth)

    def test_workflow_uses_the_checked_in_planner(self):
        workflow = WORKFLOW.read_text(encoding="utf-8")
        self.assertIn('matrix: ${{ fromJSON(needs.validate-plan.outputs.matrix) }}', workflow)
        self.assertIn('scripts/balance-validation.py matrix', workflow)
        self.assertIn('name: validation-${{ matrix.os }}-${{ matrix.lane }}-${{ runner.arch }}', workflow)

    def test_mac_step_is_outside_shard_step_and_non_macos_guard_remains(self):
        self.assertIn("if: runner.os != 'macOS'", self.step)
        self.assertNotIn("macos-test-watchdog.py", self.step)

    def test_both_linux_smoke_installs_configure_the_x64_mirror_before_apt(self):
        for path, step_name in (
            (WORKFLOW, "Install Linux media runtime and virtual display"),
            (WORKFLOW.with_name("desktop-smoke-registry.yml"),
             "Install Linux virtual display, private session bus and null audio"),
        ):
            with self.subTest(workflow=path.name):
                workflow = path.read_text(encoding="utf-8")
                step = workflow.split(f"      - name: {step_name}\n", 1)[1].split("\n      - ", 1)[0]
                guard = step.index('if [[ "$RUNNER_ARCH" == X64 ]]; then')
                helper = step.index("sudo python3 -I scripts/configure-ubuntu-ci-mirrors.py", guard)
                self.assertLess(helper, step.index("\n          fi", guard))
                self.assertLess(helper, step.index("sudo apt-get update"))
                self.assertIn("sudo apt-get install --yes --no-install-recommends vlc libvlc5 libvlccore9 ", step)

    def test_ubuntu_mirror_override_preserves_all_fallbacks_for_each_us_ec2_region(self):
        configure = runpy.run_path(WORKFLOW.parents[2] / "scripts/configure-ubuntu-ci-mirrors.py")["configure_mirror_list"]
        with tempfile.TemporaryDirectory() as root:
            mirrors = Path(root) / "apt-mirrors.txt"
            sources = Path(root) / "sources.list.d" / "ubuntu.sources"
            sources.parent.mkdir()
            signed_sources = (
                "Types: deb\nURIs: mirror+file:/etc/apt/apt-mirrors.txt\n"
                "Suites: noble noble-updates noble-backports noble-security\n"
                "Components: main universe restricted multiverse\n"
                "Signed-By: /usr/share/keyrings/ubuntu-archive-keyring.gpg\n"
            )
            sources.write_text(signed_sources)
            for region in ("us-east-1", "us-west-2", "us-east-2", "us-west-1"):
                with self.subTest(region=region):
                    ec2 = f"{region}.ec2.archive.ubuntu.com/ubuntu/"
                    mirrors.write_text(
                        f"http://{ec2}\tpriority:1\n"
                        "https://archive.ubuntu.com/ubuntu/\tpriority:2\n"
                        "https://security.ubuntu.com/ubuntu/\tpriority:3\n"
                    )
                    expected = (
                        f"https://{ec2}\tpriority:1\n"
                        "https://azure.archive.ubuntu.com/ubuntu/\tpriority:2\n"
                        "https://archive.ubuntu.com/ubuntu/\tpriority:3\n"
                        "https://security.ubuntu.com/ubuntu/\tpriority:4\n"
                    )
                    with redirect_stdout(StringIO()) as output:
                        configure(mirrors)
                    self.assertEqual(expected, mirrors.read_text())
                    self.assertIn(expected, output.getvalue())
                    with redirect_stdout(StringIO()) as output:
                        configure(mirrors)
                    self.assertEqual(expected, mirrors.read_text())
                    self.assertEqual("", output.getvalue())
                    self.assertEqual(signed_sources, sources.read_text())

    def test_ubuntu_mirror_override_leaves_other_lists_untouched(self):
        configure = runpy.run_path(WORKFLOW.parents[2] / "scripts/configure-ubuntu-ci-mirrors.py")["configure_mirror_list"]
        ec2 = "us-west-2.ec2.archive.ubuntu.com"
        fallbacks = (
            "https://archive.ubuntu.com/ubuntu/\tpriority:2\n"
            "https://security.ubuntu.com/ubuntu/\tpriority:3\n"
        )
        with tempfile.TemporaryDirectory() as root:
            mirrors = Path(root) / "apt-mirrors.txt"
            configure(mirrors)
            self.assertFalse(mirrors.exists())
            for other in (
                "http://azure.archive.ubuntu.com/ubuntu/\tpriority:1\n" + fallbacks,
                "http://ports.ubuntu.com/ubuntu-ports/\n",
                "http://eu-west-1.ec2.archive.ubuntu.com/ubuntu/\tpriority:1\n" + fallbacks,
                "http://us-west-3.ec2.archive.ubuntu.com/ubuntu/\tpriority:1\n" + fallbacks,
                f"http://{ec2}.example.invalid/ubuntu/\tpriority:1\n" + fallbacks,
                f"http://{ec2}@example.invalid/ubuntu/\tpriority:1\n" + fallbacks,
                f"http://{ec2}:80/ubuntu/\tpriority:1\n" + fallbacks,
                f"http://{ec2}/ubuntu/;unexpected\tpriority:1\n" + fallbacks,
                f"http://{ec2}/ubuntu/\tpriority:1\n" + fallbacks.replace("priority:3", "priority:1"),
                f"http://{ec2}/ubuntu/\tpriority:1\n" + fallbacks + "https://example.invalid/ubuntu/\n",
            ):
                with self.subTest(mirror_list=other):
                    mirrors.write_text(other)
                    with redirect_stdout(StringIO()) as output:
                        configure(mirrors)
                    self.assertEqual(other, mirrors.read_text())
                    self.assertEqual("", output.getvalue())

    def matrix(self, *, event="workflow_dispatch", platform="all", scenario="all", mode="validate",
               portable_shards=5, macos_shards=9, offline_lane="lane-c"):
        from tests.test_validation_gate import balance
        return balance.matrix(event, mode, scenario, platform, offline_lane, portable_shards, macos_shards)["include"]

    def test_evaluated_full_matrix_has_expected_workers_per_platform(self):
        for event, mode in (("push", ""), ("pull_request", ""), ("workflow_dispatch", "validate"),
                            ("workflow_dispatch", "prerelease-candidate"), ("workflow_dispatch", "stable-candidate")):
            rows = self.matrix(event=event, mode=mode)
            self.assertEqual(33, len(rows))
            for platform in ("macos-15", "macos-15-intel"):
                native = [row for row in rows if row["os"] == platform]
                self.assertEqual(list(range(1, 10)), [row["mac_shard"] for row in native])
                self.assertEqual(["native"], [row["lane"] for row in native if row["full"]])
                if mode in ("prerelease-candidate", "stable-candidate"):
                    with self.assertRaisesRegex(ValueError, "Candidates require all"):
                        self.matrix(platform=platform, mode=mode)
                else:
                    # The Booru vault proof follows the single selected macOS architecture.
                    if platform == "macos-15-intel":
                        native[0] = dict(native[0], required=native[0]["required"] + ",native_booru_keyring")
                    self.assertEqual(native, self.matrix(platform=platform, mode=mode))

    def test_composition_fixture_uses_the_local_plugin_build(self):
        workflow = WORKFLOW.read_text(encoding="utf-8")
        probe = workflow.split("id: smoke_cache_image", 1)[1].split("      - name:", 1)[0]
        self.assertIn("!contains(matrix.tasks, 'smoke_1_1_registry')", probe)
        restore = workflow.split("id: smoke_cache\n", 1)[1].split("      - name:", 1)[0]
        self.assertIn("if: steps.smoke_cache_image.outputs.version != ''", restore)

    def test_original_profile_generators_get_their_pinned_sdk_before_replay(self):
        workflow = WORKFLOW.read_text(encoding="utf-8")
        before, replay = workflow.split("      - name: Replay genuine 1.0.0 and 1.0.1 profiles", 1)
        setup = before.rsplit("      - name: ", 1)[1]
        self.assertIn("uses: actions/setup-dotnet@v6", setup)
        self.assertIn("dotnet-version: '10.0.111'", setup)
        self.assertIn("if: contains(matrix.tasks, 'upgrade_replay')", setup)
        self.assertIn("global-json-file: global.json", before)
        self.assertIn("for version in 1.0.0 1.0.1; do", replay.split("      - name: ", 1)[0])

    def test_explicit_counts_size_the_matrix_without_changing_scope(self):
        for platform, options, count in (("windows-2022", dict(portable_shards=7), 7),
                                         ("macos-15-intel", dict(macos_shards=10), 10)):
            rows = self.matrix(platform=platform, **options)
            self.assertEqual(count, len(rows))
            self.assertTrue(all(r["os"] == platform and r["workers"] == count for r in rows))
            self.assertEqual(1, sum(r["full"] for r in rows))
            self.assertCountEqual(["upgrade_replay", "upgrade_102_replay"],
                                  [task for r in rows for task in r["tasks"] if task.startswith("upgrade")])
        for options in (dict(portable_shards=3), dict(portable_shards=13, macos_shards=16), dict(macos_shards=17)):
            with self.assertRaises(ValueError):
                self.matrix(**options)

    def test_extended_manual_macos_counts_reassign_only_the_existing_native_scope(self):
        for scenario in ("all", "gui-only"):
            previous = self.matrix(scenario=scenario, portable_shards=12, macos_shards=12)
            for count in (14, 16):
                with self.subTest(scenario=scenario, count=count):
                    rows = self.matrix(scenario=scenario, portable_shards=12, macos_shards=count)
                    self.assertEqual(36 + 2 * count, len(rows))
                    self.assertEqual([r for r in previous if not r["mac_shard"]],
                                     [r for r in rows if not r["mac_shard"]])
                    for platform in ("macos-15", "macos-15-intel"):
                        old = [r for r in previous if r["os"] == platform]
                        new = [r for r in rows if r["os"] == platform]
                        self.assertEqual(list(range(1, count + 1)), [r["mac_shard"] for r in new])
                        self.assertEqual(f"native-{count:02}", new[-1]["lane"])
                        self.assertEqual(["native"], [r["lane"] for r in new if r["full"]])
                        self.assertTrue(all(r["workers"] == count for r in new))
                        self.assertCountEqual([s for r in old if r["scenes"] for s in r["scenes"].split(",")],
                                              [s for r in new if r["scenes"] for s in r["scenes"].split(",")])
                        self.assertCountEqual([task for r in old for task in r["tasks"]],
                                              [task for r in new for task in r["tasks"]])
                        for row in new:
                            self.assertEqual(scenario == "all", "mac_tests" in row["required"].split(","))
        for options in (dict(event="push"), dict(event="pull_request"), dict(mode="stable-candidate"),
                        dict(mode="prerelease-candidate"), dict(mode="offline-retest"),
                        dict(scenario="media-input"), dict(platform="windows-2022")):
            with self.subTest(**options), self.assertRaisesRegex(ValueError, "Invalid macOS shard count"):
                self.matrix(macos_shards=16, **options)

    def test_focused_native_input_scenarios_do_not_expand_mac_shards(self):
        for scenario in ("media-input", "gallery-features", "gallery-errors", "gif-playback", "selection"):
            for platform in ("all", "macos-15", "macos-15-intel"):
                rows = self.matrix(platform=platform, scenario=scenario)
                native = [r for r in rows if r["os"].startswith("macos-")]
                self.assertEqual(2 if platform == "all" else 1, len(native))
                self.assertTrue(all(r["full"] and r["mac_shard"] == 1 for r in native))

    def test_gui_only_uses_default_workers_without_offline_work(self):
        rows = self.matrix(scenario="gui-only")
        self.assertEqual(33, len(rows))
        for platform in ("macos-15", "macos-15-intel"):
            native = [row for row in rows if row["os"] == platform]
            self.assertEqual(list(range(1, 10)), [row["mac_shard"] for row in native])
            self.assertEqual(native, self.matrix(platform=platform, scenario="gui-only"))
        for platform in ("ubuntu-24.04", "ubuntu-24.04-arm", "windows-2022"):
            lanes = self.matrix(platform=platform, scenario="gui-only")
            self.assertEqual(["lane-a", "lane-b", "lane-c", "lane-d", "lane-e"], [row["lane"] for row in lanes])

    def test_candidate_gate_explicitly_requires_cross_worker_coverage_gate(self):
        workflow = WORKFLOW.read_text()
        gate = workflow.split("  release-candidate-gate:\n")[1].split("  macos-diagnose:")[0]
        self.assertIn("needs: [validate, macos-offline-gate,", gate)
        self.assertIn("--required validate,macos-offline-gate,", gate)
        offline_gate = workflow.split("  macos-offline-gate:\n")[1].split("  library-package:")[0]
        self.assertIn("needs: [validate, validate-plan]", offline_gate)
        self.assertIn("always()", offline_gate)
        self.assertIn("inputs.scenario == 'all'", offline_gate)
        self.assertIn("pattern: macos-offline-macos-*", offline_gate)
        self.assertIn("scripts/run-macos-test-shards.py aggregate", offline_gate)
        self.assertIn("--platform macos-15 --platform macos-15-intel", offline_gate)
        self.assertNotIn("continue-on-error", offline_gate)

    def test_offline_retest_matrix_is_one_nonfull_lane_on_nonmacos(self):
        for lane in ("lane-a", "lane-b", "lane-c", "lane-d", "lane-e"):
            rows = self.matrix(mode="offline-retest", offline_lane=lane)
            self.assertEqual(["ubuntu-24.04", "ubuntu-24.04-arm", "windows-2022"], [r["os"] for r in rows])
            self.assertTrue(all(r["lane"] == lane and r["workers"] == 5 and not r["full"] for r in rows))
        single = self.matrix(mode="offline-retest", platform="windows-2022", offline_lane="lane-d")
        self.assertEqual(["windows-2022"], [row["os"] for row in single])
        for invalid in (dict(offline_lane="lane-l"), dict(platform="macos-15"), dict(scenario="selection")):
            with self.assertRaises(ValueError):
                self.matrix(mode="offline-retest", **invalid)

    def test_offline_retest_input_defaults_to_lane_c(self):
        workflow = WORKFLOW.read_text(encoding="utf-8")
        block = workflow[workflow.index("      offline_lane:"):workflow.index("      scenario:")]
        self.assertIn("default: lane-c", block)
        self.assertEqual([f"lane-{letter}" for letter in "abcdefghijkl"], re.findall(r"- (lane-\w)", block))
        self.assertIn("          - offline-retest\n", workflow)

    def test_candidate_and_existing_matrix_branches_never_use_retest_lane(self):
        workflow = WORKFLOW.read_text(encoding="utf-8")
        for mode in ("validate", "prerelease-candidate", "stable-candidate"):
            self.assertEqual(self.matrix(mode=mode, offline_lane="lane-a"),
                             self.matrix(mode=mode, offline_lane="lane-l"))
        candidate = workflow[workflow.index("id: candidate_matrix"):]
        candidate = candidate[:candidate.index("      - uses: actions/setup-dotnet")]
        self.assertNotIn("offline", candidate)
        self.assertIn('test "${{ inputs.platform }}" = all', candidate)

    def test_guard_is_first_step_and_rejects_invalid_scope(self):
        workflow = WORKFLOW.read_text(encoding="utf-8")
        start = workflow.index("      - name: Reject offline retest outside its bounded scope")
        self.assertLess(workflow.index("      - uses: actions/checkout@v7"), start)
        self.assertLess(start, workflow.index("      - uses: actions/setup-dotnet@v6"))
        guard = workflow[start:workflow.index("      - name: Require the complete current-source candidate matrix")]
        self.assertNotIn("continue-on-error", guard)
        self.assertIn("lane-[a-l]", guard)
        self.assertIn("macos-*", guard)
        self.assertIn('"$RUNNER_OS" != macOS', guard)
        self.assertIn('"$RETEST_SCENARIO" = all', guard)


if __name__ == "__main__":
    unittest.main()
