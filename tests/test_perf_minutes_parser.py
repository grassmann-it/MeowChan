"""Unit tests for scripts/perf/parse-perf-minutes.py and schema alignment with Desktop/PerformanceMinuteReport.cs."""
from __future__ import annotations

import importlib.util
import json
import re
import tempfile
import unittest
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parent.parent
PARSER_PATH = REPO_ROOT / "scripts" / "perf" / "parse-perf-minutes.py"
CSHARP_REPORT_PATH = REPO_ROOT / "Desktop" / "PerformanceMinuteReport.cs"

spec = importlib.util.spec_from_file_location("parse_perf_minutes", PARSER_PATH)
assert spec is not None and spec.loader is not None
parser_mod = importlib.util.module_from_spec(spec)
spec.loader.exec_module(parser_mod)


SAMPLE_LOG_LINES = [
    "2026-12-05 03:04:00.100 +01:00 [INF] Desktop session started.",
    (
        "2026-12-05 03:04:00.250 +01:00 [INF] PERF_MINUTE v=1 kind=minute ts=2026-12-05T02:04:00Z "
        "uptime_s=60 elapsed_s=60.0 recheck_files=20 recheck_read=120.0MiB legacy_files=2 legacy_read=8.0MiB "
        "first_checks=144 captures=40 capture_read=12.5MiB capture_write=2.0MiB "
        "dl_done=10 dl_ok=9 dl_fail=1 dl_reused=0 dl_bytes=48.0MiB dl_active=3 dl_pending=5 dl_wait=0 "
        "net_down=50.0MiB net_up=256KiB disk_write=48.0MiB disk_read=128.0MiB http_req=180 http_err=1 "
        "gc_heap=380.0MiB gc_committed=480.0MiB gc_live=290.0MiB gc_alloc=150.0MiB gc_frag=20.0MiB gc_loh=48.0MiB "
        "gc_g0=55 gc_g1=12 gc_g2=2 gc_pause_ms=28 trim_runs=0 trim_post=0 "
        "proc_rss=952.0MiB proc_cpu_pct=153.0 proc_threads=57 tp_threads=16 tp_queue=2 "
        "workers=4 worker_slots=4 worker_rss=219.0MiB worker_cpu_ms=4200 worker_temp=1.0MiB "
        "worker_calls=150 worker_err=0 worker_starts=4 "
        "diag_events=510 diag_proj=22/45.5ms diag_work_cache=6/11.2ms diag_work_sql=90/38.4ms "
        "diag_queue=10/610.0ms diag_hashes=22 diag_manifests=8 "
        "diag_top=queue.worker:610.0ms,host.projection.capture:45.5ms,work.conditional:38.4ms"
    ),
    (
        "2026-12-05 03:07:01.050 +01:00 [INF] PERF_MINUTE v=1 kind=minute ts=2026-12-05T02:07:01Z "
        "uptime_s=241 elapsed_s=60.0 recheck_files=12 recheck_read=64.0MiB legacy_files=0 legacy_read=0B "
        "first_checks=0 captures=15 capture_read=1.5MiB capture_write=512KiB "
        "dl_done=2 dl_ok=2 dl_fail=0 dl_reused=0 dl_bytes=16.0MiB dl_active=0 dl_pending=0 dl_wait=0 "
        "net_down=16.5MiB net_up=64KiB disk_write=16.0MiB disk_read=64.0MiB http_req=30 http_err=0 "
        "gc_heap=340.0MiB gc_committed=420.0MiB gc_live=260.0MiB gc_alloc=42.0MiB gc_frag=16.0MiB gc_loh=32.0MiB "
        "gc_g0=18 gc_g1=4 gc_g2=1 gc_pause_ms=9 trim_runs=1 trim_post=1 "
        "proc_rss=933.0MiB proc_cpu_pct=31.0 proc_threads=36 tp_threads=10 tp_queue=0 "
        "workers=4 worker_slots=4 worker_rss=313.0MiB worker_cpu_ms=900 worker_temp=0B "
        "worker_calls=30 worker_err=0 worker_starts=0 "
        "diag_events=180 diag_proj=8/12.0ms diag_work_cache=2/2.5ms diag_work_sql=20/8.0ms "
        "diag_queue=2/120.0ms diag_hashes=12 diag_manifests=2 "
        "diag_top=queue.worker:120.0ms,host.projection.capture:12.0ms,work.conditional:8.0ms"
    ),
    (
        "2026-12-05 03:07:30.000 +01:00 [INF] PERF_SESSION v=1 uptime_s=270 elapsed_s=270.0 "
        "recheck_files=32 recheck_read=184.0MiB legacy_files=2 legacy_read=8.0MiB first_checks=144 "
        "captures=55 capture_read=14.0MiB capture_write=2.5MiB dl_done=12 dl_ok=11 dl_fail=1 dl_reused=0 "
        "dl_bytes=64.0MiB net_down=66.5MiB net_up=320KiB disk_write=64.0MiB disk_read=192.0MiB "
        "http_req=210 http_err=1 gc_alloc=192.0MiB gc_g0=73 gc_g1=16 gc_g2=3 gc_pause_ms=37 "
        "trim_runs=1 trim_post=1 worker_calls=180 worker_err=0 worker_starts=4 diag_events=690 "
        "diag_top=queue.worker:730.0ms"
    ),
]


class PerfMinutesParserTests(unittest.TestCase):
    def test_tsv_columns_match_csharp_formatter_header_exactly(self) -> None:
        source = CSHARP_REPORT_PATH.read_text(encoding="utf-8")
        def columns(name: str) -> tuple[str, ...]:
            def header(constant: str) -> str:
                match = re.search(rf"(?:internal|private) const string {constant}\s*=\s*(.*?);", source, re.DOTALL)
                self.assertIsNotNone(match, f"Could not locate PerformanceMinuteFormatter.{constant}")
                parts = re.findall(r'"([^"]*)"|([A-Za-z_][A-Za-z0-9_]*)', match.group(1))
                return "".join(text.replace(r"\t", "\t") if not reference else header(reference)
                               for text, reference in parts)

            return tuple(header(name).split("\t"))

        self.assertEqual(columns("TsvHeader"), parser_mod.TSV_COLUMNS)
        previous = columns("MediaReadTsvHeader")
        self.assertEqual(previous, parser_mod.TSV_COLUMNS[:len(previous)])
        legacy = columns("LegacyTsvHeader")
        self.assertEqual(legacy, parser_mod.TSV_COLUMNS[:len(legacy)])

    def test_all_csharp_minute_line_keys_are_parsed_by_python(self) -> None:
        source = CSHARP_REPORT_PATH.read_text(encoding="utf-8")
        match = re.search(r"FormatMinuteLine\(in PerformanceMinuteDelta d\)(.*?)FormatSessionLine", source, re.DOTALL)
        helper = re.search(r"ProcessDiskReadTokens\(in PerformanceMinuteDelta d\)(.*?)FormatMinuteLine", source, re.DOTALL)
        self.assertIsNotNone(match)
        self.assertIsNotNone(helper)
        csharp_keys = set(re.findall(r"\b([a-z][a-z0-9_]*)=", match.group(1) + helper.group(1)))
        parser_source = PARSER_PATH.read_text(encoding="utf-8")
        fn_match = re.search(r"def parse_minute_log_line.*?\n\ndef ", parser_source, re.DOTALL)
        self.assertIsNotNone(fn_match)
        python_keys = set(re.findall(r'kv\.get\("([a-z][a-z0-9_]*)"', fn_match.group(0)))
        python_keys.update(parser_mod.MEDIA_READ_TOKENS)
        python_keys.update(parser_mod.SQLITE_READ_TOKENS)
        self.assertEqual(csharp_keys, python_keys)

    def test_binary_size_conversion_uses_exact_binary_units(self) -> None:
        self.assertAlmostEqual(parser_mod.parse_binary_size_to_mib("0B"), 0.0)
        self.assertAlmostEqual(parser_mod.parse_binary_size_to_mib("512KiB"), 0.5)
        self.assertAlmostEqual(parser_mod.parse_binary_size_to_mib("64.0MiB"), 64.0)
        self.assertAlmostEqual(parser_mod.parse_binary_size_to_mib("1.5GiB"), 1536.0)
        self.assertAlmostEqual(parser_mod.parse_binary_size_to_mib("1.0TiB"), 1048576.0)

    def test_process_disk_read_preserves_measured_zero_and_unavailable(self) -> None:
        rows, _ = parser_mod.load_perf_minutes([
            SAMPLE_LOG_LINES[1] + " proc_disk_read=128MiB disk_read_unattributed=0B proc_disk_read_source=linux_read_bytes",
            SAMPLE_LOG_LINES[2],
        ])
        self.assertEqual(rows[0]["proc_disk_read_mib"], 128.0)
        self.assertEqual(rows[0]["disk_read_unattributed_mib"], 0.0)
        self.assertEqual(rows[0]["proc_disk_read_source"], "linux_read_bytes")
        for columns in (parser_mod.TSV_COLUMNS, parser_mod.TSV_COLUMNS[:-3]):
            with tempfile.TemporaryDirectory() as tmp:
                path = Path(tmp) / "minutes.tsv"
                parser_mod.write_tsv(path, rows, columns)
                recovered, _ = parser_mod.load_perf_minutes(path.read_text(encoding="utf-8").splitlines())
                self.assertEqual(recovered[1]["proc_disk_read_mib"], "")
                self.assertEqual(recovered[1]["disk_read_unattributed_mib"], "")
                self.assertEqual(recovered[1]["proc_disk_read_source"], "")
                if columns == parser_mod.TSV_COLUMNS:
                    self.assertEqual(recovered[0], rows[0])

    def test_sqlite_estimates_and_original_remainder_are_independent(self) -> None:
        rows, _ = parser_mod.load_perf_minutes([
            SAMPLE_LOG_LINES[1] + " proc_disk_read=128MiB disk_read_unattributed=20MiB"
            " archive_index_pager_est=4MiB journal_pager_est=6MiB archive_pager_est=8MiB disk_read_unattributed_est=2MiB",
            SAMPLE_LOG_LINES[2],
        ])
        for column, value in {
            "archive_index_pager_est_mib": 4.0, "journal_pager_est_mib": 6.0, "archive_pager_est_mib": 8.0,
            "disk_read_unattributed_mib": 20.0, "disk_read_unattributed_est_mib": 2.0,
        }.items():
            self.assertEqual(rows[0][column], value)
            self.assertEqual(rows[1][column], "")

    def test_parse_log_lines_and_roundtrip_through_tsv(self) -> None:
        rows, sessions = parser_mod.load_perf_minutes(SAMPLE_LOG_LINES)
        self.assertEqual(len(rows), 2)
        self.assertEqual(len(sessions), 1)
        self.assertEqual(sessions[0]["recheck_read"], "184.0MiB")

        first = rows[0]
        self.assertEqual(first["zeit"], "02:04:00")
        self.assertEqual(first["uptime_s"], 60)
        self.assertEqual(first["recheck_files"], 20)
        self.assertAlmostEqual(first["recheck_mib"], 120.0)
        self.assertEqual(first["first_checks"], 144)
        self.assertAlmostEqual(first["capture_read_mib"], 12.5)
        self.assertAlmostEqual(first["dl_mib"], 48.0)
        self.assertAlmostEqual(first["gc_heap_mib"], 380.0)
        self.assertEqual(first["workers"], 4)
        self.assertEqual(first["diag_proj_count"], 22)
        self.assertAlmostEqual(first["diag_proj_ms"], 45.5)

        with tempfile.TemporaryDirectory() as tmp:
            tsv_path = Path(tmp) / "minutes.tsv"
            parser_mod.write_tsv(tsv_path, rows, list(parser_mod.TSV_COLUMNS))
            reloaded, reloaded_sessions = parser_mod.load_perf_minutes(
                tsv_path.read_text(encoding="utf-8").splitlines()
            )
            self.assertEqual(reloaded_sessions, [])
            self.assertEqual(len(reloaded), 2)
            self.assertEqual(reloaded[0]["uptime_s"], 60)
            self.assertAlmostEqual(reloaded[0]["recheck_mib"], 120.0)
            self.assertAlmostEqual(reloaded[1]["capture_write_mib"], 0.5)
            self.assertEqual(reloaded[1]["diag_top"], first_top := rows[1]["diag_top"])
            self.assertIn("queue.worker:120.0ms", first_top)

    def test_join_with_external_dogfood_tsv_and_cli_compare(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            log_path = root / "meowchan.log"
            log_path.write_text("\n".join(SAMPLE_LOG_LINES) + "\n", encoding="utf-8")

            ext_path = root / "external.tsv"
            ext_path.write_text(
                "zeit\tuptime_s\tcpu_pct\trss_mib\thwm_mib\tread_mib_min\tthreads\tworker_rss_mib\tworkers\n"
                "03:04:00\t60\t153\t952\t973\t398\t57\t219\t4\n"
                "03:07:01\t241\t31\t933\t977\t53\t36\t313\t4\n",
                encoding="utf-8",
            )

            out_tsv = root / "joined.tsv"
            out_json = root / "report.json"
            exit_code = parser_mod.main(
                [
                    str(log_path),
                    "--join-external",
                    str(ext_path),
                    "--tsv-out",
                    str(out_tsv),
                    "--json-out",
                    str(out_json),
                    "--compare",
                    str(log_path),
                    "--quiet",
                ]
            )
            self.assertEqual(exit_code, 0)

            tsv_lines = out_tsv.read_text(encoding="utf-8").splitlines()
            self.assertEqual(len(tsv_lines), 3)
            header = tsv_lines[0].split("\t")
            row0 = dict(zip(header, tsv_lines[1].split("\t"), strict=True))
            row1 = dict(zip(header, tsv_lines[2].split("\t"), strict=True))
            self.assertEqual(row0["ext_read_mib_min"], "398")
            # 398 - (120 + 8 + 12.5) = 257.5
            self.assertEqual(row0["unexplained_read_mib"], "257.5")
            # 53 - (64 + 0 + 1.5) clamps to 0
            self.assertEqual(row1["unexplained_read_mib"], "0")

            report = json.loads(out_json.read_text(encoding="utf-8"))
            self.assertEqual(report["schema_version"], 1)
            self.assertEqual(report["row_count"], 2)
            self.assertAlmostEqual(report["summary"]["start"]["recheck_mib"]["mean"], 120.0)
            self.assertAlmostEqual(report["summary"]["steady"]["recheck_mib"]["mean"], 64.0)


if __name__ == "__main__":
    unittest.main()
