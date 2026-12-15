#!/usr/bin/env python3
"""Run the INT-R10 native GUI acceptance suite against a pre-built DesktopSmoke assembly.

Runs exclusively in isolated private silent Xvfb + fresh temporary profiles via the existing
harness runners (`scripts/run-gui-ci-scenes.py`, `scripts/run-desktop-smoke.py`, and
`scripts/with-private-null-audio.py`). Never builds or runs `dotnet test`, never touches
the user's personal profile, and refuses to write evidence inside the repository checkout.
"""

from __future__ import annotations

import argparse
import json
import os
from pathlib import Path
import subprocess
import sys
import time
from typing import Callable


REPO_ROOT = Path(__file__).resolve().parents[2]

BASE_SCENES: tuple[str, ...] = (
    # NORMAL
    "normal-core",
    "normal-grid",
    "normal-settings-page",
    "normal-diagnostics",
    "sources-page",
    "normal-board-admission",
    "pause-controls",
    "rules-page",
    "settings-core",
    "settings-fields-en-1",
    "settings-fields-en-2",
    "settings-fields-de-1",
    "settings-fields-de-2",
    # MODES (5)
    "locked-profile",
    "no-tray",
    "tray-failure",
    "download-session",
    "selection",
    # READER (10)
    "reader-navigation",
    "reader-owned-navigation",
    "reader-gallery-roundtrip",
    "reader-list-gallery-return",
    "reader-returns",
    "reader-stability",
    "reader-groups",
    "gallery-close",
    "video-lifecycle",
    "window-minimum",
    # GIF (5)
    "gif-playback-core",
    "gif-successors",
    "gif-verified-failures",
    "gif-reader-association",
    "gif-ownership",
)

GALLERY_ERROR_SCENES: tuple[str, ...] = (
    "gallery-errors-retirement-clip",
    "gallery-errors-layout-roots",
    "gallery-errors-notifications",
    "gallery-errors-failure-reader-return",
)

ALL_SCENES: tuple[str, ...] = BASE_SCENES + GALLERY_ERROR_SCENES

# Dedicated Linux GUI tasks from .github/workflows/dotnet-desktop.yml (8 runs).
# Every MEOWCHAN_*_ONLY selector listed here is registered in SmokeScenarios.cs.
DEDICATED_TASKS: tuple[dict[str, object], ...] = (
    {
        "id": "smoke_plugins",
        "mode": "plugins",
        "timeout": 300,
        "env": {"MEOWCHAN_PLUGIN_RESELECTION_ONLY": "1"},
        "null_audio": False,
    },
    {
        "id": "first_run",
        "mode": "normal",
        "timeout": 300,
        "env": {"MEOWCHAN_FIRST_RUN_SETUP_ONLY": "1"},
        "null_audio": False,
    },
    {
        "id": "preference_startup",
        "mode": "normal",
        "timeout": 300,
        "env": {"MEOWCHAN_PREFERENCE_STARTUP_ONLY": "1"},
        "null_audio": False,
    },
    {
        "id": "scoped_diagnostics",
        "mode": "normal",
        "timeout": 300,
        "env": {"MEOWCHAN_COMPACT_DIAGNOSTICS_ONLY": "1"},
        "null_audio": False,
    },
    {
        "id": "reader_media",
        "mode": "reader-ux",
        "timeout": 300,
        "env": {
            "MEOWCHAN_VIDEO_FIXTURE": "{repo}/tests/Fixtures/gallery-playback-vp8.webm",
            "MEOWCHAN_READER_MEDIA_INPUT_ONLY": "1",
        },
        "null_audio": False,
    },
    {
        "id": "gallery_features",
        "mode": "normal",
        "timeout": 300,
        "env": {
            "MEOWCHAN_VIDEO_FIXTURE": "{repo}/tests/Fixtures/gallery-playback-vp8.webm",
            "MEOWCHAN_REQUIRE_FUNCTIONAL_AUDIO": "1",
            "MEOWCHAN_GALLERY_PLAYBACK_FEATURES_ONLY": "1",
        },
        "null_audio": True,
    },
    {
        "id": "tray_lifecycle",
        "mode": "tray-lifecycle",
        "timeout": 180,
        "env": {},
        "null_audio": False,
    },
    {
        "id": "tray_host",
        "mode": "tray-host",
        "timeout": 180,
        "env": {},
        "null_audio": False,
    },
)

FEATURE_REGISTRY_IDS: tuple[str, ...] = (
    "booru-workbench",
    "booru-composition",
    "booru-media",
    "downloads-booru-watchers",
    "tagging-page",
    "tagging-mode",
    "media-page",
    "media-page-booru-captures",
    "media-menu-surfaces",
    "settings-reader-display",
    "plugin-page-scale",
    "context-menu-layout",
    "downloads-inspector",
    "downloads-intake",
    "settings-search",
)

INT_R10_REGISTRY_IDS: tuple[str, ...] = (
    "details-action-row",
    "storage-confirmation-surfaces",
    "settings-groups-reset",
    "plugin-page-v120",
)

ALL_REGISTRY_IDS: tuple[str, ...] = FEATURE_REGISTRY_IDS + INT_R10_REGISTRY_IDS


def _ensure_outside_repo(output: Path, repo_root: Path) -> None:
    resolved_out = output.resolve()
    resolved_repo = repo_root.resolve()
    if resolved_out == resolved_repo or resolved_repo in resolved_out.parents:
        raise ValueError(
            f"--output must lie outside the repository checkout ({resolved_repo}) so the worktree stays clean."
        )


def _clean_env(extra: dict[str, str] | None = None) -> dict[str, str]:
    env = {
        key: value
        for key, value in os.environ.items()
        if not (key.startswith("MEOWCHAN_") and key.endswith("_ONLY"))
    }
    if extra:
        env.update(extra)
    return env


def _expand_env(raw: dict[str, str], repo_root: Path) -> dict[str, str]:
    return {k: v.replace("{repo}", str(repo_root)) for k, v in raw.items()}


def _default_run(
    command: list[str],
    *,
    cwd: Path,
    env: dict[str, str],
    timeout: int,
) -> subprocess.CompletedProcess[str]:
    return subprocess.run(
        command,
        cwd=str(cwd),
        env=env,
        capture_output=True,
        text=True,
        timeout=timeout,
    )


def run_scenes_phase(
    assembly: Path,
    output: Path,
    *,
    repo_root: Path,
    scenes_29_only: bool,
    timeout: int,
    allow_native_desktop: bool,
    runner: Callable[..., subprocess.CompletedProcess[str]],
) -> dict[str, object]:
    expected = list(BASE_SCENES if scenes_29_only else ALL_SCENES)
    dest = output / ("scenes-29" if scenes_29_only else "scenes-33")
    command = [
        sys.executable,
        "scripts/run-gui-ci-scenes.py",
        "--assembly",
        str(assembly),
        "--timeout",
        str(timeout),
        "--output",
        str(dest),
    ]
    if scenes_29_only:
        command.extend(["--scenes", ",".join(expected)])
    if allow_native_desktop:
        command.append("--allow-native-desktop")

    started = time.monotonic()
    completed = runner(command, cwd=repo_root, env=_clean_env(), timeout=max(3600, len(expected) * (timeout + 60)))
    duration = round(time.monotonic() - started, 2)
    (output / "phase-scenes.log").write_text(completed.stdout + completed.stderr, encoding="utf-8")

    collection_path = dest / "collection.json"
    errors: list[str] = []
    results: list[dict[str, object]] = []
    if not collection_path.exists():
        errors.append("collection.json was not written")
    else:
        doc = json.loads(collection_path.read_text(encoding="utf-8"))
        results = list(doc.get("results", []))
        if doc.get("complete") is not True:
            errors.append("collection.json complete != true")
        if doc.get("coverage_complete") is not True:
            errors.append("collection.json coverage_complete != true")
        if doc.get("passed") is not True:
            errors.append("collection.json passed != true")
        actual_ids = [r.get("id") for r in results]
        if actual_ids != expected:
            errors.append(f"scene inventory mismatch: expected {len(expected)}, got {len(actual_ids)}")
        failed = [r.get("id") for r in results if not (r.get("passed") is True and r.get("cleanup_proven") is True)]
        if failed:
            errors.append("failed or unproven cleanup scenes: " + ", ".join(map(str, failed)))
    if completed.returncode != 0:
        errors.append(f"run-gui-ci-scenes.py exited with {completed.returncode}")

    return {
        "phase": "scenes",
        "expected_count": len(expected),
        "passed_count": sum(1 for r in results if r.get("passed") is True and r.get("cleanup_proven") is True),
        "passed": len(errors) == 0,
        "duration_seconds": duration,
        "output": str(dest),
        "errors": errors,
        "results": results,
    }


def run_dedicated_phase(
    assembly: Path,
    output: Path,
    *,
    repo_root: Path,
    allow_native_desktop: bool,
    runner: Callable[..., subprocess.CompletedProcess[str]],
) -> dict[str, object]:
    dest_root = output / "dedicated"
    dest_root.mkdir(parents=True, exist_ok=True)
    rows: list[dict[str, object]] = []
    started = time.monotonic()

    for task in DEDICATED_TASKS:
        task_id = str(task["id"])
        mode = str(task["mode"])
        task_timeout = int(task["timeout"])  # type: ignore[arg-type]
        raw_env = dict(task["env"])  # type: ignore[arg-type]
        expanded = _expand_env(raw_env, repo_root)
        use_audio = bool(task["null_audio"]) and sys.platform.startswith("linux")
        task_out = dest_root / task_id

        smoke_cmd = [
            sys.executable,
            "scripts/run-desktop-smoke.py",
            "--assembly",
            str(assembly),
            "--mode",
            mode,
            "--timeout",
            str(task_timeout),
            "--output",
            str(task_out),
        ]
        if allow_native_desktop:
            smoke_cmd.append("--allow-native-desktop")

        audio_report: Path | None = None
        if use_audio:
            audio_report = dest_root / f"{task_id}-audio.json"
            forwarded = [f"{k}={v}" for k, v in expanded.items()]
            command = [
                sys.executable,
                "scripts/with-private-null-audio.py",
                "--report",
                str(audio_report),
                "--",
                "env",
                *forwarded,
                *smoke_cmd,
            ]
        else:
            command = smoke_cmd

        t0 = time.monotonic()
        completed = runner(command, cwd=repo_root, env=_clean_env(expanded), timeout=task_timeout + 120)
        elapsed = round(time.monotonic() - t0, 2)
        (dest_root / f"{task_id}.log").write_text(completed.stdout + completed.stderr, encoding="utf-8")

        errors: list[str] = []
        if completed.returncode != 0:
            errors.append(f"exit code {completed.returncode}")
        results_path = task_out / "results.json"
        if not results_path.exists():
            errors.append("results.json missing")
        else:
            doc = json.loads(results_path.read_text(encoding="utf-8"))
            receipts = doc.get("results", [])
            if doc.get("passed") is not True or doc.get("selected_modes") != [mode] or len(receipts) != 1:
                errors.append("invalid or failing results.json")
            elif receipts[0].get("passed") is not True:
                errors.append(str(receipts[0].get("error") or "mode result failed"))
        if audio_report is not None:
            if not audio_report.exists():
                errors.append("private null-audio report missing")
            else:
                audio = json.loads(audio_report.read_text(encoding="utf-8"))
                if audio.get("status") != "passed" or audio.get("cleanup", {}).get("complete") is not True:
                    errors.append("private null-audio readiness or cleanup failed")

        rows.append(
            {
                "id": task_id,
                "mode": mode,
                "passed": len(errors) == 0,
                "duration_seconds": elapsed,
                "errors": errors,
            }
        )

    return {
        "phase": "dedicated",
        "expected_count": len(DEDICATED_TASKS),
        "passed_count": sum(1 for r in rows if r["passed"]),
        "passed": all(r["passed"] for r in rows),
        "duration_seconds": round(time.monotonic() - started, 2),
        "output": str(dest_root),
        "results": rows,
    }


def run_registry_phase(
    assembly: Path,
    output: Path,
    *,
    phase_name: str,
    ids: tuple[str, ...],
    repo_root: Path,
    timeout: int,
    runner: Callable[..., subprocess.CompletedProcess[str]],
) -> dict[str, object]:
    dest = output / phase_name
    command = [
        sys.executable,
        "scripts/run-desktop-smoke.py",
        "--assembly",
        str(assembly),
        "--registry",
        "--require-passed",
        "--timeout",
        str(timeout),
        "--output",
        str(dest),
    ]
    for scenario_id in ids:
        command.extend(["--only", scenario_id])

    started = time.monotonic()
    completed = runner(command, cwd=repo_root, env=_clean_env(), timeout=max(1800, len(ids) * (timeout + 120)))
    duration = round(time.monotonic() - started, 2)
    (output / f"phase-{phase_name}.log").write_text(completed.stdout + completed.stderr, encoding="utf-8")

    report_path = dest / "registry.json"
    errors: list[str] = []
    results: list[dict[str, object]] = []
    if not report_path.exists():
        errors.append("registry.json was not written")
    else:
        doc = json.loads(report_path.read_text(encoding="utf-8"))
        results = list(doc.get("results", []))
        counts = doc.get("counts", {})
        if doc.get("complete") is not True or doc.get("interrupted") is True:
            errors.append("registry sweep incomplete or interrupted")
        if counts.get("failed", 0) != 0 or counts.get("skipped", 0) != 0:
            errors.append(f"unexpected registry counts: {counts}")
        actual_ids = sorted(str(r.get("id")) for r in results)
        if actual_ids != sorted(ids):
            errors.append(f"registry id mismatch: expected {sorted(ids)}, got {actual_ids}")
        if counts.get("passed", 0) != len(ids):
            errors.append(f"expected {len(ids)} passed registry scenarios, got {counts.get('passed', 0)}")
    if completed.returncode != 0:
        errors.append(f"run-desktop-smoke.py --registry exited with {completed.returncode}")

    return {
        "phase": phase_name,
        "expected_count": len(ids),
        "passed_count": sum(1 for r in results if r.get("status") == "passed" and r.get("passed") is True),
        "passed": len(errors) == 0,
        "duration_seconds": duration,
        "output": str(dest),
        "errors": errors,
        "results": results,
    }


def write_summary_markdown(report: dict[str, object], destination: Path) -> None:
    lines = [
        "# Native Abnahme MeowChan 1.2.0 (INT-R10) — Prüfprotokoll",
        "",
        f"- **Assembly:** `{report['assembly']}`",
        f"- **Phase-Auswahl:** `{report['selected_phase']}`",
        f"- **Gesamtergebnis:** **{'BESTANDEN' if report['passed'] else 'FEHLGESCHLAGEN'}**",
        "",
        "| Phase | Bestanden / Erwartet | Status | Dauer (s) | Hinweise |",
        "|---|---:|---|---:|---|",
    ]
    for phase in report["phases"]:  # type: ignore[index]
        status = "PASS" if phase["passed"] else "FAIL"
        notes = "; ".join(phase.get("errors", []))
        if not notes and phase["phase"] == "dedicated":
            failed = [r["id"] for r in phase.get("results", []) if not r["passed"]]
            notes = ("Fehlgeschlagen: " + ", ".join(failed)) if failed else "OK"
        elif not notes:
            notes = "OK"
        lines.append(
            f"| `{phase['phase']}` | {phase['passed_count']} / {phase['expected_count']} | {status} | {phase['duration_seconds']} | {notes} |"
        )
    destination.write_text("\n".join(lines) + "\n", encoding="utf-8")


def main(
    argv: list[str] | None = None,
    *,
    repo_root: Path = REPO_ROOT,
    runner: Callable[..., subprocess.CompletedProcess[str]] = _default_run,
) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--assembly", required=True, type=Path, help="Path to pre-built MeowChan.DesktopSmoke.dll")
    parser.add_argument("--output", required=True, type=Path, help="Fresh evidence directory outside the repo checkout")
    parser.add_argument(
        "--phase",
        choices=("all", "scenes", "dedicated", "registry", "int-r10"),
        default="all",
        help="Which automated acceptance phase(s) to execute",
    )
    parser.add_argument("--scenes-29-only", action="store_true", help="Run the base scene inventory (omit the 4 gallery-error scenes)")
    parser.add_argument("--timeout", type=int, default=180, help="Per-scene timeout in seconds for Phase 1a")
    parser.add_argument("--registry-timeout", type=int, default=300, help="Per-scenario timeout in seconds for registry runs")
    parser.add_argument("--allow-native-desktop", action="store_true", help="Forward --allow-native-desktop (Windows/macOS only)")
    args = parser.parse_args(argv)

    assembly = args.assembly.resolve()
    if not assembly.is_file():
        print(f"ERROR: DesktopSmoke assembly not found: {assembly}", file=sys.stderr)
        return 2
    output = args.output.resolve()
    _ensure_outside_repo(output, repo_root)
    if output.exists() and any(output.iterdir()):
        print(f"ERROR: Choose a fresh empty --output directory: {output}", file=sys.stderr)
        return 2
    output.mkdir(parents=True, exist_ok=True)

    phases: list[dict[str, object]] = []
    if args.phase in ("all", "scenes"):
        phases.append(
            run_scenes_phase(
                assembly,
                output,
                repo_root=repo_root,
                scenes_29_only=args.scenes_29_only,
                timeout=args.timeout,
                allow_native_desktop=args.allow_native_desktop,
                runner=runner,
            )
        )
    if args.phase in ("all", "dedicated"):
        phases.append(
            run_dedicated_phase(
                assembly,
                output,
                repo_root=repo_root,
                allow_native_desktop=args.allow_native_desktop,
                runner=runner,
            )
        )
    if args.phase in ("all", "registry"):
        phases.append(
            run_registry_phase(
                assembly,
                output,
                phase_name="registry",
                ids=ALL_REGISTRY_IDS,
                repo_root=repo_root,
                timeout=args.registry_timeout,
                runner=runner,
            )
        )
    elif args.phase == "int-r10":
        phases.append(
            run_registry_phase(
                assembly,
                output,
                phase_name="int-r10",
                ids=INT_R10_REGISTRY_IDS,
                repo_root=repo_root,
                timeout=args.registry_timeout,
                runner=runner,
            )
        )

    passed = bool(phases) and all(phase["passed"] is True for phase in phases)
    report = {
        "assembly": str(assembly),
        "selected_phase": args.phase,
        "scenes_29_only": args.scenes_29_only,
        "passed": passed,
        "phases": phases,
    }
    (output / "native-acceptance-report.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    write_summary_markdown(report, output / "native-acceptance-summary.md")
    print(f"NATIVE ACCEPTANCE ({args.phase}): {'PASS' if passed else 'FAIL'} -> {output / 'native-acceptance-summary.md'}")
    return 0 if passed else 1


if __name__ == "__main__":
    sys.exit(main())
