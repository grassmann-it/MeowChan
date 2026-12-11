#!/usr/bin/env python3
"""Parse, summarize, join and compare unified MeowChan MEOWCHAN_PERF_MINUTES output.

Accepts either:
  1. Desktop log files containing `PERF_MINUTE v=1 ...` / `PERF_SESSION v=1 ...` lines, or
  2. Direct TSV files written via `MEOWCHAN_PERF_MINUTES_FILE`.

Designed to integrate directly with `scripts/perf/meowperf-real.sh` (z120-perfbench) and
external dogfood TSVs (`zeit`, `uptime_s`, `cpu_pct`, `rss_mib`, `hwm_mib`, `read_mib_min`,
`threads`, `worker_rss_mib`, `workers`). Uses binary units (KiB/MiB/GiB, 1 MiB = 1,048,576 B).
"""
from __future__ import annotations

import argparse
import csv
import json
import math
import re
import sys
from pathlib import Path
from typing import Any

MEDIA_READ_TOKENS = (
    "receipt_read", "legacy_block_read", "folder_phash_read", "original_sha_read",
    "image_read", "poster_read", "native_input_read", "native_staged", "catalog_read",
    "archive_pager_est", "proc_rchar",
)

SQLITE_READ_TOKENS = ("archive_index_pager_est", "journal_pager_est", "disk_read_unattributed_est")

TSV_COLUMNS: tuple[str, ...] = (
    "zeit",
    "uptime_s",
    "kind",
    "elapsed_s",
    "recheck_files",
    "recheck_mib",
    "legacy_files",
    "legacy_mib",
    "first_checks",
    "captures",
    "capture_read_mib",
    "capture_write_mib",
    "dl_done",
    "dl_ok",
    "dl_fail",
    "dl_reused",
    "dl_mib",
    "dl_active",
    "dl_pending",
    "dl_wait",
    "net_down_mib",
    "net_up_mib",
    "disk_write_mib",
    "disk_read_mib",
    "http_req",
    "http_err",
    "gc_heap_mib",
    "gc_committed_mib",
    "gc_live_mib",
    "gc_alloc_mib",
    "gc_frag_mib",
    "gc_loh_mib",
    "gc_g0",
    "gc_g1",
    "gc_g2",
    "gc_pause_ms",
    "trim_runs",
    "trim_post",
    "proc_rss_mib",
    "proc_cpu_pct",
    "proc_threads",
    "tp_threads",
    "tp_queue",
    "workers",
    "worker_slots",
    "worker_rss_mib",
    "worker_cpu_ms",
    "worker_temp_mib",
    "worker_calls",
    "worker_err",
    "worker_starts",
    "diag_events",
    "diag_proj_count",
    "diag_proj_ms",
    "diag_work_cache_count",
    "diag_work_cache_ms",
    "diag_work_sql_count",
    "diag_work_sql_ms",
    "diag_queue_count",
    "diag_queue_ms",
    "diag_hashes",
    "diag_manifests",
    "diag_top",
    "phase",
    *(f"{name}_mib" for name in MEDIA_READ_TOKENS),
    "proc_disk_read_mib",
    "disk_read_unattributed_mib",
    "proc_disk_read_source",
    *(f"{name}_mib" for name in SQLITE_READ_TOKENS),
)

OPTIONAL_DISK_READ_COLUMNS = {"proc_disk_read_mib", "disk_read_unattributed_mib", *(f"{name}_mib" for name in (*MEDIA_READ_TOKENS, *SQLITE_READ_TOKENS))}

BINARY_UNITS: dict[str, int] = {
    "B": 1,
    "KiB": 1024,
    "MiB": 1024**2,
    "GiB": 1024**3,
    "TiB": 1024**4,
}

SIZE_TOKEN_RE = re.compile(r"^(?P<num>\d+(?:\.\d+)?)\s*(?P<unit>B|KiB|MiB|GiB|TiB)$")
COUNT_MS_RE = re.compile(r"^(?P<count>\d+)/(?P<ms>\d+(?:\.\d+)?)ms$")
TS_TIME_RE = re.compile(r"T(?P<hms>\d{2}:\d{2}:\d{2})Z$")

SUMMARY_METRICS: tuple[tuple[str, str], ...] = (
    ("proc_cpu_pct", "Host CPU %"),
    ("proc_rss_mib", "Host RSS MiB"),
    ("recheck_mib", "Recheck Read MiB/min"),
    ("legacy_mib", "Legacy Read MiB/min"),
    ("first_checks", "First Checks/min"),
    ("capture_read_mib", "Capture Read MiB/min"),
    ("capture_write_mib", "Capture Write MiB/min"),
    ("dl_done", "Downloads Done/min"),
    ("dl_mib", "Download Bytes MiB/min"),
    ("disk_read_mib", "MediaStore Disk Read MiB/min"),
    ("gc_heap_mib", "GC Heap MiB"),
    ("gc_alloc_mib", "GC Alloc MiB/min"),
    ("gc_g2", "GC Gen2/min"),
    ("gc_pause_ms", "GC Pause ms/min"),
    ("workers", "Plugin Workers"),
    ("worker_slots", "Plugin Worker Slots"),
    ("worker_rss_mib", "Plugin Worker RSS MiB"),
    ("diag_events", "PerfDiag Events/min"),
)


def parse_binary_size_to_mib(token: str) -> float:
    match = SIZE_TOKEN_RE.match(token.strip())
    if not match:
        raise ValueError(f"Unsupported binary size token: {token!r}")
    value = float(match.group("num"))
    factor = BINARY_UNITS[match.group("unit")]
    return (value * factor) / (1024.0 * 1024.0)


def parse_count_ms(token: str) -> tuple[int, float]:
    match = COUNT_MS_RE.match(token.strip())
    if not match:
        raise ValueError(f"Unsupported count/ms token: {token!r}")
    return int(match.group("count")), float(match.group("ms"))


def format_mib(value: float) -> str:
    rounded = round(value, 2)
    if rounded == 0:
        return "0"
    text = f"{rounded:.2f}".rstrip("0").rstrip(".")
    return text


def parse_kv_payload(payload: str) -> dict[str, str]:
    result: dict[str, str] = {}
    for token in payload.strip().split():
        if "=" not in token:
            continue
        key, value = token.split("=", 1)
        if key:
            result[key] = value
    return result


def parse_minute_log_line(line: str) -> dict[str, Any] | None:
    marker = "PERF_MINUTE "
    idx = line.find(marker)
    if idx < 0:
        return None
    kv = parse_kv_payload(line[idx + len(marker) :])
    if kv.get("v") != "1":
        return None

    ts = kv.get("ts", "")
    ts_match = TS_TIME_RE.search(ts)
    zeit = ts_match.group("hms") if ts_match else "00:00:00"

    proj_count, proj_ms = parse_count_ms(kv.get("diag_proj", "0/0.0ms"))
    wc_count, wc_ms = parse_count_ms(kv.get("diag_work_cache", "0/0.0ms"))
    ws_count, ws_ms = parse_count_ms(kv.get("diag_work_sql", "0/0.0ms"))
    q_count, q_ms = parse_count_ms(kv.get("diag_queue", "0/0.0ms"))

    return {
        "zeit": zeit,
        "uptime_s": int(kv.get("uptime_s", "0")),
        "kind": kv.get("kind", "minute"),
        "elapsed_s": float(kv.get("elapsed_s", "0.0")),
        "recheck_files": int(kv.get("recheck_files", "0")),
        "recheck_mib": parse_binary_size_to_mib(kv.get("recheck_read", "0B")),
        "legacy_files": int(kv.get("legacy_files", "0")),
        "legacy_mib": parse_binary_size_to_mib(kv.get("legacy_read", "0B")),
        "first_checks": int(kv.get("first_checks", "0")),
        "captures": int(kv.get("captures", "0")),
        "capture_read_mib": parse_binary_size_to_mib(kv.get("capture_read", "0B")),
        "capture_write_mib": parse_binary_size_to_mib(kv.get("capture_write", "0B")),
        "dl_done": int(kv.get("dl_done", "0")),
        "dl_ok": int(kv.get("dl_ok", "0")),
        "dl_fail": int(kv.get("dl_fail", "0")),
        "dl_reused": int(kv.get("dl_reused", "0")),
        "dl_mib": parse_binary_size_to_mib(kv.get("dl_bytes", "0B")),
        "dl_active": int(kv.get("dl_active", "0")),
        "dl_pending": int(kv.get("dl_pending", "0")),
        "dl_wait": int(kv.get("dl_wait", "0")),
        "net_down_mib": parse_binary_size_to_mib(kv.get("net_down", "0B")),
        "net_up_mib": parse_binary_size_to_mib(kv.get("net_up", "0B")),
        "disk_write_mib": parse_binary_size_to_mib(kv.get("disk_write", "0B")),
        "disk_read_mib": parse_binary_size_to_mib(kv.get("disk_read", "0B")),
        "http_req": int(kv.get("http_req", "0")),
        "http_err": int(kv.get("http_err", "0")),
        "gc_heap_mib": parse_binary_size_to_mib(kv.get("gc_heap", "0B")),
        "gc_committed_mib": parse_binary_size_to_mib(kv.get("gc_committed", "0B")),
        "gc_live_mib": parse_binary_size_to_mib(kv.get("gc_live", "0B")),
        "gc_alloc_mib": parse_binary_size_to_mib(kv.get("gc_alloc", "0B")),
        "gc_frag_mib": parse_binary_size_to_mib(kv.get("gc_frag", "0B")),
        "gc_loh_mib": parse_binary_size_to_mib(kv.get("gc_loh", "0B")),
        "gc_g0": int(kv.get("gc_g0", "0")),
        "gc_g1": int(kv.get("gc_g1", "0")),
        "gc_g2": int(kv.get("gc_g2", "0")),
        "gc_pause_ms": int(kv.get("gc_pause_ms", "0")),
        "trim_runs": int(kv.get("trim_runs", "0")),
        "trim_post": int(kv.get("trim_post", "0")),
        "proc_rss_mib": parse_binary_size_to_mib(kv.get("proc_rss", "0B")),
        "proc_cpu_pct": float(kv.get("proc_cpu_pct", "0.0")),
        "proc_threads": int(kv.get("proc_threads", "0")),
        "tp_threads": int(kv.get("tp_threads", "0")),
        "tp_queue": int(kv.get("tp_queue", "0")),
        "workers": int(kv.get("workers", "0")),
        "worker_slots": int(kv.get("worker_slots", "0")),
        "worker_rss_mib": parse_binary_size_to_mib(kv.get("worker_rss", "0B")),
        "worker_cpu_ms": int(kv.get("worker_cpu_ms", "0")),
        "worker_temp_mib": parse_binary_size_to_mib(kv.get("worker_temp", "0B")),
        "worker_calls": int(kv.get("worker_calls", "0")),
        "worker_err": int(kv.get("worker_err", "0")),
        "worker_starts": int(kv.get("worker_starts", "0")),
        "diag_events": int(kv.get("diag_events", "0")),
        "diag_proj_count": proj_count,
        "diag_proj_ms": proj_ms,
        "diag_work_cache_count": wc_count,
        "diag_work_cache_ms": wc_ms,
        "diag_work_sql_count": ws_count,
        "diag_work_sql_ms": ws_ms,
        "diag_queue_count": q_count,
        "diag_queue_ms": q_ms,
        "diag_hashes": int(kv.get("diag_hashes", "0")),
        "diag_manifests": int(kv.get("diag_manifests", "0")),
        "diag_top": kv.get("diag_top", "none"),
        "phase": kv.get("phase", ""),
        **{f"{name}_mib": parse_binary_size_to_mib(token) if (token := kv.get(name)) else "" for name in (*MEDIA_READ_TOKENS, *SQLITE_READ_TOKENS)},
        "proc_disk_read_mib": parse_binary_size_to_mib(token) if (token := kv.get("proc_disk_read")) else "",
        "disk_read_unattributed_mib": parse_binary_size_to_mib(token) if (token := kv.get("disk_read_unattributed")) else "",
        "proc_disk_read_source": kv.get("proc_disk_read_source", ""),
    }


def parse_session_log_line(line: str) -> dict[str, str] | None:
    marker = "PERF_SESSION "
    idx = line.find(marker)
    if idx < 0:
        return None
    kv = parse_kv_payload(line[idx + len(marker) :])
    return kv if kv.get("v") == "1" else None


def coerce_tsv_row(raw: dict[str, str]) -> dict[str, Any]:
    int_fields = {
        "uptime_s",
        "recheck_files",
        "legacy_files",
        "first_checks",
        "captures",
        "dl_done",
        "dl_ok",
        "dl_fail",
        "dl_reused",
        "dl_active",
        "dl_pending",
        "dl_wait",
        "http_req",
        "http_err",
        "gc_g0",
        "gc_g1",
        "gc_g2",
        "gc_pause_ms",
        "trim_runs",
        "trim_post",
        "proc_threads",
        "tp_threads",
        "tp_queue",
        "workers",
        "worker_slots",
        "worker_cpu_ms",
        "worker_calls",
        "worker_err",
        "worker_starts",
        "diag_events",
        "diag_proj_count",
        "diag_work_cache_count",
        "diag_work_sql_count",
        "diag_queue_count",
        "diag_hashes",
        "diag_manifests",
    }
    str_fields = {"zeit", "kind", "diag_top", "proc_disk_read_source", "phase"}
    row: dict[str, Any] = {}
    for col in TSV_COLUMNS:
        val = raw.get(col, "")
        if col in str_fields:
            row[col] = val
        elif col in int_fields:
            row[col] = int(val) if val != "" else 0
        elif col in OPTIONAL_DISK_READ_COLUMNS and val == "":
            row[col] = ""
        else:
            row[col] = float(val) if val != "" else 0.0
    return row


def load_perf_minutes(lines: list[str]) -> tuple[list[dict[str, Any]], list[dict[str, str]]]:
    non_empty = [line.rstrip("\r\n") for line in lines if line.strip()]
    if not non_empty:
        return [], []
    if non_empty[0].startswith("zeit\tuptime_s\tkind\t"):
        reader = csv.DictReader(non_empty, delimiter="\t")
        return [coerce_tsv_row(item) for item in reader], []

    rows: list[dict[str, Any]] = []
    sessions: list[dict[str, str]] = []
    for line in non_empty:
        parsed = parse_minute_log_line(line)
        if parsed is not None:
            rows.append(parsed)
            continue
        session = parse_session_log_line(line)
        if session is not None:
            sessions.append(session)
    return rows, sessions


def load_external_tsv(path: Path) -> list[dict[str, str]]:
    with path.open("r", encoding="utf-8", newline="") as handle:
        reader = csv.DictReader(handle, delimiter="\t")
        return list(reader)


def join_with_external(
    rows: list[dict[str, Any]],
    external_rows: list[dict[str, str]],
    tolerance_s: int = 15,
) -> tuple[list[dict[str, Any]], list[str]]:
    if not external_rows:
        return [dict(row) for row in rows], list(TSV_COLUMNS)

    ext_keys = [key for key in external_rows[0].keys() if key not in ("zeit", "uptime_s")]
    indexed: list[tuple[int, dict[str, str]]] = []
    for ext in external_rows:
        raw_uptime = ext.get("uptime_s", "")
        if raw_uptime == "":
            continue
        indexed.append((int(float(raw_uptime)), ext))

    joined: list[dict[str, Any]] = []
    for row in rows:
        merged = dict(row)
        uptime = int(row["uptime_s"])
        best_ext: dict[str, str] | None = None
        best_dist = tolerance_s + 1
        for ext_uptime, ext in indexed:
            dist = abs(ext_uptime - uptime)
            if dist < best_dist:
                best_dist = dist
                best_ext = ext
        for key in ext_keys:
            merged[f"ext_{key}"] = best_ext.get(key, "") if best_ext is not None else ""
        if best_ext is not None and best_ext.get("read_mib_min", "") != "":
            ext_read = float(best_ext["read_mib_min"])
            explained = float(row["recheck_mib"]) + float(row["legacy_mib"]) + float(row["capture_read_mib"])
            merged["unexplained_read_mib"] = max(0.0, ext_read - explained)
        else:
            merged["unexplained_read_mib"] = ""
        joined.append(merged)

    columns = list(TSV_COLUMNS) + [f"ext_{key}" for key in ext_keys] + ["unexplained_read_mib"]
    return joined, columns


def percentile(values: list[float], p: float) -> float:
    if not values:
        return 0.0
    ordered = sorted(values)
    if len(ordered) == 1:
        return ordered[0]
    rank = (len(ordered) - 1) * p
    low = math.floor(rank)
    high = math.ceil(rank)
    if low == high:
        return ordered[low]
    return ordered[low] + (ordered[high] - ordered[low]) * (rank - low)


def summarize_rows(rows: list[dict[str, Any]]) -> dict[str, dict[str, float]]:
    stats: dict[str, dict[str, float]] = {}
    if not rows:
        return stats
    for key, _ in SUMMARY_METRICS:
        values = [float(row[key]) for row in rows if key in row and row[key] != ""]
        if not values:
            continue
        stats[key] = {
            "mean": sum(values) / len(values),
            "median": percentile(values, 0.50),
            "p95": percentile(values, 0.95),
            "max": max(values),
        }
    return stats


def format_tsv_value(column: str, value: Any) -> str:
    if value == "" or value is None:
        return ""
    if isinstance(value, str):
        return value
    if isinstance(value, int):
        return str(value)
    if column in ("elapsed_s", "proc_cpu_pct") or column.endswith("_ms"):
        return f"{value:.1f}"
    return format_mib(float(value))


def write_tsv(path: Path, rows: list[dict[str, Any]], columns: list[str]) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    with path.open("w", encoding="utf-8", newline="\n") as handle:
        handle.write("\t".join(columns) + "\n")
        for row in rows:
            handle.write("\t".join(format_tsv_value(col, row.get(col, "")) for col in columns) + "\n")


def print_summary(
    label: str,
    rows: list[dict[str, Any]],
    baseline_rows: list[dict[str, Any]] | None = None,
) -> str:
    stats = summarize_rows(rows)
    base_stats = summarize_rows(baseline_rows) if baseline_rows else None
    lines = [f"=== {label} (n={len(rows)}) ==="]
    if not stats:
        lines.append("  (no minute rows)")
        return "\n".join(lines)
    if base_stats is None:
        lines.append(f"{'Metric':<30} {'Mean':>9} {'Median':>9} {'P95':>9} {'Max':>9}")
        for key, title in SUMMARY_METRICS:
            if key not in stats:
                continue
            s = stats[key]
            lines.append(f"{title:<30} {s['mean']:>9.2f} {s['median']:>9.2f} {s['p95']:>9.2f} {s['max']:>9.2f}")
    else:
        lines.append(f"{'Metric':<30} {'Base Ø':>9} {'Curr Ø':>9} {'Delta':>9} {'Base P95':>9} {'Curr P95':>9}")
        for key, title in SUMMARY_METRICS:
            if key not in stats or key not in base_stats:
                continue
            b = base_stats[key]
            c = stats[key]
            delta = c["mean"] - b["mean"]
            lines.append(
                f"{title:<30} {b['mean']:>9.2f} {c['mean']:>9.2f} {delta:>+9.2f} {b['p95']:>9.2f} {c['p95']:>9.2f}"
            )
    return "\n".join(lines)


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(
        description="Parse MeowChan MEOWCHAN_PERF_MINUTES log/TSV output for meowperf-real.sh."
    )
    parser.add_argument("input", nargs="?", default="-", help="Log or TSV file path, or '-' for stdin.")
    parser.add_argument("--tsv-out", type=Path, help="Write normalized (or joined) TSV to this path.")
    parser.add_argument("--json-out", type=Path, help="Write structured JSON report to this path.")
    parser.add_argument("--join-external", type=Path, help="Join with external dogfood/meowperf TSV by uptime_s.")
    parser.add_argument("--join-tolerance", type=int, default=15, help="Max uptime_s delta for external join (default 15).")
    parser.add_argument("--compare", type=Path, help="Compare summary against a baseline log or TSV.")
    parser.add_argument("--start-cutoff", type=int, default=180, help="Uptime seconds separating start vs steady phase.")
    parser.add_argument("--exclude-final", action="store_true", help="Exclude partial kind=final rows from summaries.")
    parser.add_argument("--quiet", action="store_true", help="Suppress text summary on stdout.")
    args = parser.parse_args(argv)

    if args.input == "-":
        raw_lines = sys.stdin.read().splitlines()
    else:
        raw_lines = Path(args.input).read_text(encoding="utf-8", errors="replace").splitlines()

    rows, sessions = load_perf_minutes(raw_lines)
    columns = list(TSV_COLUMNS)
    out_rows = rows
    if args.join_external is not None:
        ext_rows = load_external_tsv(args.join_external)
        out_rows, columns = join_with_external(rows, ext_rows, tolerance_s=args.join_tolerance)

    if args.tsv_out is not None:
        write_tsv(args.tsv_out, out_rows, columns)

    summary_rows = [r for r in rows if not (args.exclude_final and r.get("kind") == "final")]
    start_rows = [r for r in summary_rows if int(r["uptime_s"]) <= args.start_cutoff]
    steady_rows = [r for r in summary_rows if int(r["uptime_s"]) > args.start_cutoff]

    baseline_rows: list[dict[str, Any]] | None = None
    baseline_start: list[dict[str, Any]] | None = None
    baseline_steady: list[dict[str, Any]] | None = None
    if args.compare is not None:
        base_lines = args.compare.read_text(encoding="utf-8", errors="replace").splitlines()
        parsed_base, _ = load_perf_minutes(base_lines)
        baseline_rows = [r for r in parsed_base if not (args.exclude_final and r.get("kind") == "final")]
        baseline_start = [r for r in baseline_rows if int(r["uptime_s"]) <= args.start_cutoff]
        baseline_steady = [r for r in baseline_rows if int(r["uptime_s"]) > args.start_cutoff]

    if args.json_out is not None:
        payload = {
            "schema_version": 1,
            "row_count": len(out_rows),
            "sessions": sessions,
            "summary": {
                "all": summarize_rows(summary_rows),
                "start": summarize_rows(start_rows),
                "steady": summarize_rows(steady_rows),
            },
            "rows": out_rows,
        }
        args.json_out.parent.mkdir(parents=True, exist_ok=True)
        args.json_out.write_text(json.dumps(payload, indent=2) + "\n", encoding="utf-8")

    if not args.quiet:
        print(print_summary("Overall", summary_rows, baseline_rows))
        if start_rows:
            print()
            print(print_summary(f"Start (<= {args.start_cutoff}s)", start_rows, baseline_start))
        if steady_rows:
            print()
            print(print_summary(f"Steady (> {args.start_cutoff}s)", steady_rows, baseline_steady))

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
