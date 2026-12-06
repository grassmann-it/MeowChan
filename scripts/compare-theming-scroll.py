#!/usr/bin/env python3
"""Prepare and compare native Reader and filmstrip scroll runs for the theming review."""

import argparse
import difflib
import hashlib
import json
import math
import os
from pathlib import Path
import platform
import statistics
import subprocess
import tempfile


ROOT = Path(__file__).resolve().parents[1]
BASELINE = "68ae6235d"
SMOKE = "tests/MeowChan.DesktopSmoke"
PROBE = f"{SMOKE}/ScrollComparisonProbe.cs"
PREFIX = "SCROLL_COMPARISON "
SURFACES = {
    "reader": (("--reader-ux",), "MEOWCHAN_READER_POST_WIDTH_ONLY"),
    "gallery-filmstrip": ((), "MEOWCHAN_MEDIA_FIT_BENCHMARK"),
}
PROFILES = {"standard", "density-80", "density-125", "shape-0", "shape-150"}


def baseline_patch():
    def diff(path, before, after):
        return "".join(difflib.unified_diff(
            before.splitlines(keepends=True), after.splitlines(keepends=True),
            f"a/{path}" if before else "/dev/null", f"b/{path}",
        ))

    def insert(filename, anchor, code, before_anchor):
        path = f"{SMOKE}/{filename}"
        before = subprocess.check_output(
            ["git", "--no-pager", "show", f"{BASELINE}:{path}"], cwd=ROOT, text=True,
        )
        if before.count(anchor) != 1:
            raise ValueError(f"Expected one instrumentation point in baseline {path}")
        return diff(path, before, before.replace(anchor, code + anchor if before_anchor else anchor + code))

    reader = insert("ReaderPostWidthChecks.cs", "    internal static async Task RunAsync(MainWindow window)\n    {\n", """\
        if (ScrollComparisonProbe.Enabled)
        {
            await ScrollComparisonProbe.RunReaderAsync(window);
            return;
        }
""", before_anchor=False)
    gallery = insert("GalleryFitBenchmark.cs", "            List<object> samples = new();\n", """\
            if (ScrollComparisonProbe.Enabled)
            {
                await ScrollComparisonProbe.RunGalleryAsync(window, viewer, entry);
                return;
            }
""", before_anchor=True)
    return reader + gallery + diff(PROBE, "", (ROOT / PROBE).read_text(encoding="utf-8"))


def number(value):
    return type(value) in (int, float) and math.isfinite(value)


def validate(row, expected_surface, expected_scale):
    if row["surface"] != expected_surface or row["variant"] != "Dark" or row["samples"] != 90:
        raise ValueError(f"Unexpected desktop fixture in {row['surface']}/{row['profile']}")
    for key in ("widthDip", "heightDip", "stepDip", "actualDistanceDip", "scale", "p95Ms"):
        if not number(row[key]) or row[key] <= 0:
            raise ValueError(f"Invalid measurement: {key}")
    if abs(row["scale"] - expected_scale) > 0.025:
        raise ValueError(f"Expected DPI scale {expected_scale}, measured {row['scale']}")
    if abs(row["actualDistanceDip"] - row["samples"] * row["stepDip"]) > 1:
        raise ValueError("Scroll trajectory was clipped")
    frames, allocations = row["frameMs"], row["uiBytesPerFrame"]
    if (len(frames) != 90 or not all(number(value) and value > 0 for value in frames)
            or len(allocations) != 90 or not all(type(value) is int and value >= 0 for value in allocations)):
        raise ValueError("Missing or invalid per-frame samples")
    if row["p95Ms"] != sorted(frames)[85] or row["uiBytes"] != sum(allocations):
        raise ValueError("Sample summary differs from raw data")


def read_samples(text, surface, scale, profiles):
    if "SMOKE PASS:" not in text:
        raise ValueError(f"{surface} smoke did not report success")
    rows = {}
    for line in text.splitlines():
        if not line.startswith(PREFIX):
            continue
        row = json.loads(line[len(PREFIX):])
        validate(row, surface, scale)
        profile = row["profile"]
        if profile in rows:
            raise ValueError(f"Duplicate measurement for {surface}/{profile}")
        rows[profile] = row
    if set(rows) != profiles:
        raise ValueError(f"Expected {sorted(profiles)} for {surface}, got {sorted(rows)}")
    return rows


def require_same_workload(baseline, candidate):
    for key in ("scale", "widthDip", "heightDip", "stepDip", "samples", "actualDistanceDip"):
        tolerance = 1 if key == "actualDistanceDip" else 0.01
        if abs(baseline[key] - candidate[key]) > tolerance:
            raise ValueError(f"Non-comparable {key}: {baseline[key]} vs {candidate[key]}")


def metric(left, right, key):
    a = [row[key] for row in left]
    b = [row[key] for row in right]
    deltas = [end - start for start, end in zip(a, b, strict=True)]
    positive = sum(delta > 0 for delta in deltas)
    count = len(deltas)
    probability = sum(math.comb(count, k) for k in range(positive, count + 1)) / 2 ** count

    def distribution(values):
        return {"min": min(values), "median": statistics.median(values), "max": max(values)}

    return {
        "reference": distribution(a), "candidate": distribution(b), "pairedDeltas": deltas,
        "medianDelta": statistics.median(deltas), "positivePairs": positive, "signTestP": probability,
        "regression": probability <= 0.05,
    }


def compare(reference, candidate):
    for a, b in zip(reference, candidate, strict=True):
        require_same_workload(reference[0], a)
        require_same_workload(a, b)
    return {key: metric(reference, candidate, key) for key in ("p95Ms", "uiBytes")}


def run_smoke(executable, surface, version, pair, output, timeout, scale):
    args, selector = SURFACES[surface]
    profiles = {"standard"} if version == "baseline" else PROFILES.copy()
    if version == "candidate" and surface == "reader":
        profiles.update(("typography-min", "typography-max"))
    env = {key: value for key, value in os.environ.items()
           if not key.upper().startswith(("MEOWCHAN_", "OCHAN_", "GIT_"))}
    env.update(MEOWCHAN_MOTION="off", MEOWCHAN_SCROLL_COMPARE="1",
               MEOWCHAN_DENSITY_PERF="1" if version == "candidate" else "0")
    env[selector] = "1"
    log = output / f"{surface}-{pair:02d}-{version}.log"
    print(f"{surface}, pair {pair}, {version} → {log}", flush=True)
    with tempfile.TemporaryDirectory(prefix="scratch-", dir=output) as scratch, log.open("wb") as stream:
        env.update(TMPDIR=scratch, TEMP=scratch, TMP=scratch)
        result = subprocess.run([str(executable), *args], cwd=scratch, env=env,
                                stdout=stream, stderr=subprocess.STDOUT, timeout=timeout, check=False)
    if result.returncode:
        raise ValueError(f"{surface}/{version} exited {result.returncode}. See {log}")
    return read_samples(log.read_text(encoding="utf-8", errors="replace"), surface, scale, profiles)


def binary_info(executable, revision):
    assemblies = [executable]
    managed = executable.with_suffix(".dll")
    if managed != executable and managed.is_file():
        assemblies.append(managed)
    checksums = {}
    for binary in assemblies:
        with binary.open("rb") as stream:
            checksums[binary.name] = hashlib.file_digest(stream, "sha256").hexdigest()
    return {"revision": revision, "sha256": checksums}


def run_comparison(args):
    baseline, candidate = args.baseline.resolve(), args.candidate.resolve()
    if baseline == candidate:
        raise ValueError("Provide two separate prebuilt smoke apphosts")
    report = {
        "referenceMachine": {"os": platform.platform(), "arch": platform.machine(),
                             "cpu": platform.processor(), "logicalCpus": os.cpu_count(), "scale": args.scale},
        "baseline": binary_info(baseline, BASELINE), "candidate": binary_info(candidate, args.candidate_revision),
        "surfaces": {},
    }
    args.output = args.output.resolve()
    args.output.mkdir(parents=True, exist_ok=False)
    failed = False
    for surface in SURFACES:
        rows = {"baseline": [], "candidate": []}
        for pair in range(1, args.repeats + 1):
            order = ("baseline", "candidate") if pair % 2 else ("candidate", "baseline")
            for version in order:
                executable = baseline if version == "baseline" else candidate
                rows[version].append(run_smoke(executable, surface, version, pair, args.output, args.timeout, args.scale))
        reference = [sample["standard"] for sample in rows["baseline"]]
        standard = [sample["standard"] for sample in rows["candidate"]]
        against_baseline = compare(reference, standard)
        against_standard = {
            profile: compare(standard, [sample[profile] for sample in rows["candidate"]])
            for profile in sorted(rows["candidate"][0]) if profile != "standard"
        }
        report["surfaces"][surface] = {"baselineVsCandidate": against_baseline, "candidateProfiles": against_standard}
        for profile, metrics in {"baseline-vs-candidate": against_baseline, **against_standard}.items():
            for key, result in metrics.items():
                print(f"{surface}/{profile} {key}: median delta {result['medianDelta']:+.3f}, "
                      f"{result['positivePairs']}/{args.repeats} higher, p={result['signTestP']:.4f}")
                failed |= result["regression"]
    report["regression"] = failed
    (args.output / "comparison.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    return int(failed)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    prepare = commands.add_parser("prepare", help=f"write the instrumentation patch for {BASELINE}")
    prepare.add_argument("--output", type=Path, required=True)
    run = commands.add_parser("run", help="compare two prebuilt apphosts in the current native display session")
    run.add_argument("--baseline", type=Path, required=True)
    run.add_argument("--candidate", type=Path, required=True)
    run.add_argument("--candidate-revision", required=True)
    run.add_argument("--output", type=Path, required=True, help="new directory for raw logs and comparison.json")
    run.add_argument("--repeats", type=int, default=5)
    run.add_argument("--scale", type=float, default=1.5)
    run.add_argument("--timeout", type=int, default=180)
    args = parser.parse_args()
    try:
        if args.command == "prepare":
            with args.output.open("x", encoding="utf-8", newline="\n") as patch:
                patch.write(baseline_patch())
            return 0
        if args.repeats < 5 or not number(args.scale) or args.scale <= 0 or args.timeout <= 0:
            parser.error("run requires at least five pairs and positive scale and timeout values")
        return run_comparison(args)
    except (OSError, KeyError, ValueError, subprocess.SubprocessError) as error:
        parser.exit(2, f"{error}\n")


if __name__ == "__main__":
    raise SystemExit(main())
