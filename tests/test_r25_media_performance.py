"""Verify and summarize five Release R25 runs per Media package revision.

Run with --baseline SHA DIR --headers SHA DIR --after SHA DIR --output report.tsv.
Each DIR contains one subdirectory per independent run, each with media-scale-R25.json.
Use the same smoke probe and window geometry on all three revisions.
"""

import argparse
import csv
import json
import math
import re
from pathlib import Path
from statistics import median


def require(condition, message):
    if not condition:
        raise AssertionError(message)


def step(report, name):
    matches = [item for item in report["steps"] if item["Step"] == name]
    require(len(matches) == 1, f"Expected exactly one R25 step named {name!r}")
    return matches[0]


def mark(marks, phase, outcome):
    offsets = (item["OffsetMs"] for item in marks if item["Phase"] == phase and item["Outcome"] == outcome)
    offset = next(offsets, None)
    require(offset is not None, f"Missing timing mark {phase} ({outcome})")
    return offset


def read_run(path):
    report = json.loads(path.read_text(encoding="utf-8"))
    require(report["tier"] == "R25" and report["configuration"] == "Release", f"{path}: expected Release R25")
    cold = step(report, "navigate to first tile and thumbnail")
    details = cold["Details"]
    geometry = details["geometry"]
    require(all(geometry[key] > 0 for key in ("width", "height", "scaling")), f"{path}: invalid window geometry")
    fixture = {key: value for key, value in report["fixture"].items() if not key.endswith("Milliseconds")}
    signature = geometry, fixture, report["os"], report["runtime"], report["processors"]
    load = report["loadAverageAtStart"], report["loadAverageAtEnd"]
    require(all(load), f"{path}: system load at start and end is required")
    marks = report["timingMarks"]
    click = mark(marks, "benchmark.media.cold", "click")
    click_returned = mark(marks, "benchmark.media.cold", "click-returned")
    click_marks = [item for item in marks if click <= item["OffsetMs"] <= click_returned]

    def span(phase):
        return mark(click_marks, phase, "end") - mark(click_marks, phase, "begin")

    ensure = span("media.host.ensure")
    attach = span("media.host.attach")
    after_click = [item for item in marks if item["OffsetMs"] >= click_returned]
    measure = mark(after_click, "media.grid.measure", "begin")
    callbacks = [
        item["OffsetMs"] for item in marks
        if item["Phase"].startswith("media.page.dataCallback.") and item["Outcome"] == "begin"
        and click <= item["OffsetMs"] <= measure
    ]
    metrics = {
        "first_tile_ms": details["firstTileMs"],
        "first_thumbnail_ms": details["firstThumbnailMs"],
        "restore_ms": step(report, "taskbar restore to accepted selection")["Details"]["usableMs"],
        "revisit_ms": step(report, "navigate back to retained tiles")["Details"]["firstTileMs"],
        "filter_open_ms": step(report, "first filter click to visible focused fields")["Details"]["firstFilterOpenMs"],
        "attach_header_ms": span("media.host.attach.header"),
        "attach_grid_ms": span("media.host.attach.grid"),
        "attach_rest_ms": span("media.host.attach.rest"),
        "ensure_outside_attach_ms": ensure - attach,
        "click_outside_ensure_ms": click_returned - click - ensure,
    }
    if callbacks:
        metrics["click_to_first_data_callback_ms"] = min(callbacks) - click
        metrics["first_data_callback_to_grid_measure_ms"] = measure - min(callbacks)
    mark(marks, "media.filter.firstOpen", "visible-focused")
    require(all(math.isfinite(value) and value >= 0 for value in metrics.values()), f"{path}: invalid duration")
    return report["at"], signature, load, metrics


def check_runs(groups, output, headers_reverted=False):
    summaries = {}
    seen = set()
    signature = None
    with output.open("w", encoding="utf-8", newline="") as stream:
        writer = csv.writer(stream, delimiter="\t")
        writer.writerow(["revision", "commit", "run", "load_start", "load_end", "metric", "ms"])
        for revision, (commit, directory) in groups.items():
            require(re.fullmatch(r"[a-f0-9]{40,64}", commit), f"{revision}: supply the full Git SHA")
            paths = sorted(Path(directory).glob("*/media-scale-R25.json"))
            require(len(paths) == 5, f"{revision}: expected exactly five R25 reports in {directory}")
            samples = {}
            for path in paths:
                at, run_signature, load, metrics = read_run(path)
                require(at not in seen, f"{path}: duplicate run timestamp {at}")
                seen.add(at)
                if signature is None:
                    signature = run_signature
                require(signature == run_signature, f"{path}: fixture, runtime, hardware or geometry changed")
                for metric, value in metrics.items():
                    samples.setdefault(metric, []).append(value)
                    writer.writerow([revision, commit, at, *load, metric, f"{value:.3f}"])
            summaries[revision] = {metric: median(values) for metric, values in samples.items()}
            for metric, values in samples.items():
                for summary, value in (("median", median(values)), ("maximum", max(values))):
                    writer.writerow([revision, commit, summary, "", "", metric, f"{value:.3f}"])

    baseline, headers, after = (summaries[label] for label in ("baseline", "headers", "after"))
    failures = []
    headers_met = baseline["first_tile_ms"] - headers["first_tile_ms"] >= 40
    if not headers_met and not headers_reverted:
        failures.append("Header changes save less than 40 ms on first tile. Revert the header commit and measure C alone.")
    if headers_met and headers_reverted:
        failures.append("Header changes meet the 40 ms gate. Measure the combined revision.")
    for metric, limit in (("first_tile_ms", 500), ("first_thumbnail_ms", 750),
                          ("restore_ms", baseline["restore_ms"]), ("revisit_ms", baseline["revisit_ms"])):
        if after[metric] > limit:
            failures.append(f"{metric}: median {after[metric]:.3f} ms exceeds {limit:.3f} ms")
    require(not failures, "\n".join(failures))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for label in ("baseline", "headers", "after"):
        parser.add_argument(f"--{label}", required=True, nargs=2, metavar=("SHA", "DIR"))
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--headers-reverted", action="store_true", help="The after reports are from the build with A reverted.")
    args = parser.parse_args()
    check_runs({label: getattr(args, label) for label in ("baseline", "headers", "after")}, args.output, args.headers_reverted)
