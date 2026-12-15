# Unified Per-Minute Performance Diagnostics (`MEOWCHAN_PERF_MINUTES`)

MeowChan provides one opt-in, culture-independent, machine-parseable per-minute performance report that unifies:

1. **Background rechecks & legacy targets** (`recheck_files`, `recheck_read`, `legacy_files`, `legacy_read`)
2. **Watch first checks** (`first_checks`, for start-ramp verification)
3. **Archive captures** (`captures`, `capture_read`, `capture_write` in UTF-8 post content bytes)
4. **Downloads & transfer I/O** (`dl_done`, `dl_ok`, `dl_fail`, `dl_reused`, `dl_bytes`, queue occupancy `dl_active`/`dl_pending`/`dl_wait`, plus `TransferMeter` `net_down`, `net_up`, `disk_write`, `disk_read`, `http_req`, `http_err`)
5. **Managed GC / heap & host process** (`gc_heap`, `gc_committed`, `gc_live`, `gc_alloc`, `gc_frag`, `gc_loh`, `gc_g0`, `gc_g1`, `gc_g2`, `gc_pause_ms`, `trim_runs`, `trim_post`, `proc_rss`, `proc_cpu_pct`, `proc_threads`, `tp_threads`, `tp_queue`)
6. **Plugin workers** (`workers`, `worker_slots`, `worker_rss`, `worker_cpu_ms`, `worker_temp`, `worker_calls`, `worker_err`, `worker_starts`)
7. **`PerformanceDiagnostics` phase summary** (`diag_events`, `diag_proj`, `diag_work_cache`, `diag_work_sql`, `diag_queue`, `diag_hashes`, `diag_manifests`, `diag_top`)

## Sampling Overhead in Normal Operation

When neither `MEOWCHAN_PERF_MINUTES` nor `MEOWCHAN_PERF_MINUTES_FILE` is enabled:

- `DesktopSessionHost.StartPerformanceMinutes()` returns immediately without starting a timer or task.
- `PerformanceWorkCounters.IsSharedActive` stays `false`; hot-path hooks (`DownloadQueue`, `DownloadQueue.LegacyTargets`, `BaseThread`, `ArchiveCatalog`, `WorkerConnection`, `MediaStore`) execute only a single predicted-not-taken volatile read and perform zero allocations, zero `AsyncLocal` access, and zero post-summing loops.
- `PerformanceDiagnostics.HasPhaseObserver` stays `false`; `PerformanceDiagnostics.Measure` returns `default` without calling `Stopwatch.GetTimestamp()` or allocating, and hot call sites guard string concatenations (`watch`, `asset`, dynamic phase suffixes).
- Media read sites increment monotonic byte counters for the live Performance view. The archive pager estimate is sampled only while performance counters are active.

## Environment Variables

| Variable | Default | Range / Values | Purpose |
| --- | --- | --- | --- |
| `MEOWCHAN_PERF_MINUTES` | unset (off) | `1` / `true` to enable, `0` / `false` to force off | Enables `PERF_MINUTE v=1` and `PERF_PREVIEW v=1` log lines per interval and one `PERF_SESSION v=1` summary on graceful shutdown. |
| `MEOWCHAN_PERF_MINUTES_FILE` | unset | Fully qualified path (no symlinks) | Appends one tab-separated row per interval (writing the 78-column header once on a new/empty file). Automatically uses a sibling file for the previous 63- and 66-column schemas. Also activates reporting unless `MEOWCHAN_PERF_MINUTES` is explicitly `0`/`false`. |
| `MEOWCHAN_PERF_MINUTES_INTERVAL_S` | `60` | `5` .. `3600` seconds (clamped) | Sampling cadence; default `60` aligns directly with 1-minute `/proc` samplers. |

## Log Line Format (`PERF_MINUTE v=1` / `PERF_SESSION v=1`)

Every emitted log line is:
- Single line, no tabs, `CultureInfo.InvariantCulture` (decimal `.` even in `de-DE` locales).
- Strictly whitespace-delimited `key=value` tokens after the prefix (`PERF_MINUTE` or `PERF_SESSION`), with **no embedded spaces inside values**.
- Binary byte units only (`B`, `KiB`, `MiB`, `GiB`, `TiB`, `1 KiB = 1024 B`), e.g. `0B`, `512KiB`, `64.0MiB`, `1.5GiB`.
- Free of URLs, file paths, and profile paths.

Example:

```text
PERF_MINUTE v=1 kind=minute ts=2026-12-05T12:04:00Z uptime_s=240 elapsed_s=60.0 recheck_files=12 recheck_read=64.0MiB legacy_files=1 legacy_read=3.0MiB first_checks=41 captures=18 capture_read=1.5MiB capture_write=512KiB dl_done=25 dl_ok=22 dl_fail=1 dl_reused=2 dl_bytes=128.0MiB dl_active=4 dl_pending=12 dl_wait=1 net_down=130.0MiB net_up=128KiB disk_write=128.0MiB disk_read=67.0MiB http_req=60 http_err=2 gc_heap=412.0MiB gc_committed=512.0MiB gc_live=320.5MiB gc_alloc=96.0MiB gc_frag=24.0MiB gc_loh=64.0MiB gc_g0=40 gc_g1=8 gc_g2=1 gc_pause_ms=14 trim_runs=1 trim_post=2 proc_rss=952.0MiB proc_cpu_pct=15.0 proc_threads=36 tp_threads=12 tp_queue=3 workers=2 worker_slots=4 worker_rss=220.0MiB worker_cpu_ms=0 worker_temp=2.0MiB worker_calls=45 worker_err=1 worker_starts=1 diag_events=105 diag_proj=12/18.0ms diag_work_cache=3/4.5ms diag_work_sql=48/22.5ms diag_queue=25/410.0ms diag_hashes=13 diag_manifests=4 diag_top=queue.worker:410.0ms,work.conditional:22.5ms,host.projection.capture:18.0ms
```

On graceful shutdown, if at least 1 second elapsed since the last tick, a final partial row with `kind=final` is emitted, followed by one `PERF_SESSION v=1 ...` line containing cumulative session totals.

A companion `PERF_PREVIEW v=1` line uses the same `uptime_s` and reports byte counts as integers. Each `owner_*` value gives bitmap count, preview bytes, primary bytes, direct bytes and leases. Each cache value gives entry count, uniquely active bytes, warm bytes, active bytes evicted from the cache and leases. The line also records image and poster inputs, decode and native buffers, Booru's encoded cache and Booru decode queue occupancy.

## Direct TSV Schema (`MEOWCHAN_PERF_MINUTES_FILE`, 78 Columns)

All size columns are binary MiB (`bytes / 1048576`, invariant `.`, up to 2 decimals); `zeit` is UTC `HH:mm:ss`; `uptime_s` is integer seconds since process start (matching external dogfood TSVs).

`zeit`, `uptime_s`, `kind`, `elapsed_s`, `recheck_files`, `recheck_mib`, `legacy_files`, `legacy_mib`, `first_checks`, `captures`, `capture_read_mib`, `capture_write_mib`, `dl_done`, `dl_ok`, `dl_fail`, `dl_reused`, `dl_mib`, `dl_active`, `dl_pending`, `dl_wait`, `net_down_mib`, `net_up_mib`, `disk_write_mib`, `disk_read_mib`, `http_req`, `http_err`, `gc_heap_mib`, `gc_committed_mib`, `gc_live_mib`, `gc_alloc_mib`, `gc_frag_mib`, `gc_loh_mib`, `gc_g0`, `gc_g1`, `gc_g2`, `gc_pause_ms`, `trim_runs`, `trim_post`, `proc_rss_mib`, `proc_cpu_pct`, `proc_threads`, `tp_threads`, `tp_queue`, `workers`, `worker_slots`, `worker_rss_mib`, `worker_cpu_ms`, `worker_temp_mib`, `worker_calls`, `worker_err`, `worker_starts`, `diag_events`, `diag_proj_count`, `diag_proj_ms`, `diag_work_cache_count`, `diag_work_cache_ms`, `diag_work_sql_count`, `diag_work_sql_ms`, `diag_queue_count`, `diag_queue_ms`, `diag_hashes`, `diag_manifests`, `diag_top`.

The next columns are `phase`, `receipt_read_mib`, `legacy_block_read_mib`, `folder_phash_read_mib`, `original_sha_read_mib`, `image_read_mib`, `poster_read_mib`, `native_input_read_mib`, `native_staged_mib`, `catalog_read_mib`, `archive_pager_est_mib`, and `proc_rchar_mib`. The phase identifies the UI state at sampling time. Receipt and legacy counts come from read blocks. Archive pager bytes are estimated from SQLite cache misses and page size. Native staging records the copy size. Linux supplies logical reads in `proc_rchar_mib` alongside physical device reads when both counters are available.

The final three columns are `proc_disk_read_mib`, `disk_read_unattributed_mib`, `proc_disk_read_source`. The corresponding log tokens are `proc_disk_read`, `disk_read_unattributed`, `proc_disk_read_source`. These values cover the interval given by `elapsed_s`. An unavailable reading leaves all three fields blank in TSV and omits the log tokens. The Performance tab export also appends three CPU display fields.

On upgrade, an exact 63- or 66-column header leaves the old file untouched and directs new rows to a sibling with `.schema-78` before the extension (e.g. `app-minutes.schema-78.tsv` for `app-minutes.tsv`). Subsequent writes reuse that file. Unrecognized headers are rejected at either path. The parser reads all three schemas.

The existing `disk_read_mib` remains app-counted. The OS counter covers native libraries in the process. It does not sample separately running workers; Linux can fold in accounting for children that have been waited for. Linux `read_bytes` and macOS `ri_diskio_bytesread` can miss cache hits; Linux fallback `rchar` and Windows `ReadTransferCount` can include non-disk I/O. `disk_read_unattributed_mib` is the positive part of the difference, not a component attribution. In the Performance tab, both rates use the same rolling window, and the diagnostic note appears after two consecutive completed minute buckets at or above the configured threshold (64 MiB/min by default; range 1–16384).

## Integration with `scripts/perf/meowperf-real.sh`

The Linux sampler comes from the INT-R21 acceptance evidence (`sample.py`). It uses
the acceptance Xvfb harness, a private tray host and Bubblewrap with networking
disabled. It needs the harness tools, `bwrap`, `xdotool`, `gdbus`, and ImageMagick.
Gallery runs that verify each image also need Pillow.

Put a synthetic or disposable test fixture in `$E/seed`, where `E` is a directory
under the worktree's sibling `acc-r16/perf`. Keep any media paths inside the test
area. The sampler copies that seed into a fresh `$E/<run>/profile` before launch.
Gallery modes also use `$E/gallery-actions.json` and an optional `$E/media` fixture.
Pass the existing candidate executable explicitly:

```sh
scripts/perf/meowperf-real.sh tray 190 --root "$E" --binary "$APP" --bundled-workers
python3 scripts/perf/parse-perf-minutes.py "$E/tray/app-minutes.tsv" --exclude-final
```

The sampler serializes runs and checks that previously recorded PIDs have exited.
It waits up to 600 seconds for a one-minute host load of 6 or less and records an
exception if the load stays higher. It samples only the launched app and its own
worker descendants. The run directory contains `events.tsv` with phase and
cleanup markers, raw `proc.tsv` counters, and `app-minutes.tsv` with the opt-in app
report. Derive CPU and process read rates from consecutive samples for the same
PID and start tick. Linux writes `linux_read_bytes` or `linux_rchar` in
`proc_disk_read_source`.

For manual sampling with an external dogfood TSV:

1. Launch the sandboxed MeowChan instance with:
   ```sh
   MEOWCHAN_PERF_MINUTES=1 MEOWCHAN_PERF_MINUTES_FILE="$RUN_DIR/app-minutes.tsv"
   ```
2. Parse either the desktop log or `app-minutes.tsv` and correlate with the external `/proc` TSV by `uptime_s`:
   ```sh
   python3 scripts/perf/parse-perf-minutes.py "$RUN_DIR/app-minutes.tsv" \
     --join-external "$RUN_DIR/external.tsv" \
     --tsv-out "$RUN_DIR/joined.tsv" \
     --json-out "$RUN_DIR/summary.json" \
     --exclude-final
   ```
3. Or parse log lines directly with POSIX `awk`:
   ```awk
   /PERF_MINUTE v=1 / {
       delete kv
       for (i = 1; i <= NF; i++) if (split($i, p, "=") == 2) kv[p[1]] = p[2]
       print kv["uptime_s"], kv["recheck_read"], kv["capture_read"], kv["dl_bytes"], kv["gc_heap"], kv["worker_rss"]
   }
   ```
