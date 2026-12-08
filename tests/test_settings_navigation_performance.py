#!/usr/bin/env python3
"""Compare five passing baseline and five passing candidate Settings smoke runs."""

import argparse
import csv
import json
import math
import re
import statistics
import sys
from pathlib import Path


SCENARIO = "settings-navigation-benchmark"
PREFIX = "SETTINGS_NAVIGATION_BENCHMARK "
FIXTURE = {
    "Tier": "R25", "Threads": 800, "MediaFiles": 50_000, "Tags": 1024,
    "ThreadTagAssignments": 2500, "MediaTagAssignments": 5000, "BooruPosts": 0,
}
PAGES = ("Downloads", "Archive", "Media", "Tagging", "Booru", "Rules", "Sources", "Status")
PHASES = ("shell.settings.ensure", "shell.settings.construct", "shell.settings.attach", "shell.settings.focus")


def read_run(path, candidate):
    results = json.loads((path / "results.json").read_text(encoding="utf-8"))
    result, = results["results"]
    if not results["passed"] or not result["passed"] or result["scenario"] != SCENARIO:
        raise ValueError(f"{path}: expected a passing {SCENARIO} smoke run")
    log = (path / result["mode"] / "output.log").read_text(encoding="utf-8")
    line, = [line for line in log.splitlines() if line.startswith(PREFIX)]
    data = json.loads(line[len(PREFIX):])
    if data["configuration"] != "Release" or data["fixture"] != FIXTURE:
        raise ValueError(f"{path}: expected the unchanged R25 fixture and a Release build")
    if not re.fullmatch(r"[a-fA-F0-9]{40}", data["commit"]):
        raise ValueError(f"{path}: missing product commit SHA")
    geometry = data["geometry"]
    if not all(math.isfinite(geometry[key]) and geometry[key] > 0 for key in ("width", "height", "scale")):
        raise ValueError(f"{path}: invalid window geometry or scale")
    if geometry["scale"] != result["actual_render_scaling"]:
        raise ValueError(f"{path}: render scale differs from the runner observation")

    metrics = {}
    if candidate:
        metrics["Settings placeholder frame"] = data["placeholderFrameMs"]
        if metrics["Settings placeholder frame"] is None or metrics["Settings placeholder frame"] >= data["editorReadyMs"]:
            raise ValueError(f"{path}: no placeholder frame before the editor")
        for phase in PHASES:
            sample = data["editorPhases"][phase]
            if sample["count"] != 1:
                raise ValueError(f"{path}: expected one {phase} observation")
            metrics[phase] = sample["ms"]
    elif data["placeholderFrameMs"] is not None:
        raise ValueError(f"{path}: baseline already used the Settings placeholder")
    metrics["Settings editor ready"] = data["editorReadyMs"]
    routes = {}
    for page in PAGES:
        metrics[f"{page} frame"] = data["switches"][page]["frameMs"]
        routes[page] = data["switches"][page]["route"]
    if any(not math.isfinite(value) or value < 0 for value in metrics.values()):
        raise ValueError(f"{path}: invalid sample duration")
    return data["runId"], data["commit"], geometry, routes, data["loadAtClick"], metrics


def summarize(before_paths, after_paths, output):
    before = [read_run(path, candidate=False) for path in before_paths]
    after = [read_run(path, candidate=True) for path in after_paths]
    all_runs = before + after
    if len({run[0] for run in all_runs}) != 10:
        raise ValueError("Expected ten independent benchmark runs")
    if any(run[1] != group[0][1] for group in (before, after) for run in group) or before[0][1] == after[0][1]:
        raise ValueError("Expected one distinct product commit per group")
    if any(run[2:4] != all_runs[0][2:4] for run in all_runs):
        raise ValueError("The window geometry, render scale and navigation routes must match across both groups")

    def summary(group, metric):
        values = [run[5][metric] for run in group if metric in run[5]]
        return (statistics.median(values), max(values)) if values else (None, None)

    def display(value):
        return "" if value is None else f"{value:.3f}"

    writer = csv.writer(output, delimiter="\t", lineterminator="\n")
    writer.writerow(["metric", "before_sha", "before_median_ms", "before_max_ms", "before_load_at_click",
                     "after_sha", "after_median_ms", "after_max_ms", "after_load_at_click", "delta_median_ms"])
    before_load = " | ".join(run[4] for run in before)
    after_load = " | ".join(run[4] for run in after)
    for metric in ("Settings placeholder frame", "Settings editor ready", *PHASES, *(f"{page} frame" for page in PAGES)):
        before_median, before_max = summary(before, metric)
        after_median, after_max = summary(after, metric)
        delta = after_median - before_median if before_median is not None else None
        writer.writerow([metric, before[0][1], display(before_median), display(before_max), before_load,
                         after[0][1], display(after_median), display(after_max), after_load, display(delta)])

    placeholder_ms, _ = summary(after, "Settings placeholder frame")
    before_editor_ms, _ = summary(before, "Settings editor ready")
    after_editor_ms, _ = summary(after, "Settings editor ready")
    if placeholder_ms > 100 or after_editor_ms - before_editor_ms > 50:
        raise ValueError(f"Settings budgets exceeded: placeholder {placeholder_ms:.3f} ms, "
                         f"editor delta {after_editor_ms - before_editor_ms:.3f} ms")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--before", type=Path, nargs=5, required=True, metavar="RUN")
    parser.add_argument("--after", type=Path, nargs=5, required=True, metavar="RUN")
    args = parser.parse_args()
    try:
        summarize(args.before, args.after, sys.stdout)
    except (OSError, KeyError, TypeError, ValueError) as error:
        parser.exit(1, f"{error}\n")


if __name__ == "__main__":
    main()
