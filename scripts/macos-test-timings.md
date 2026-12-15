# Native macOS test scheduling observations

`macos-test-timings.json` is an advisory, checked-in scheduling input, **not a
coverage manifest or a deadline**. All native workers and the final gate use the
same file from the requested source commit. The plan digest binds both inventory
shape and this profile. An absent/malformed profile or mismatching digest fails
closed. No live machine timing or random theory display text affects assignment.

## Planner

- Keep each class (including all its methods/theory rows) on one of the requested native or portable workers.
- Use the maximum observed summed test duration per class across the sources.
  Store integer milliseconds; tie-break by class name, then shard index.
- Assign the next heaviest class to the currently lightest worker (LPT).
- New classes use the profile's median observed per-case cost (97 ms in this
  revision). Added discovery rows cost at least that fallback or the historical
  class mean, whichever is larger. Removed rows do not reduce historical cost.
  Even zero-duration/skipped-only classes have positive weight. Deferred runtime
  rows contribute time but their shared testId counts as one discovery identity.
- The profile includes measured slower Core classes. Unmeasured classes use
  the same per-case fallback. See the [Validate CI guide](../docs/development/validate-ci-sharding.md)
  for the current measurement and worker counts.
- Coverage still requires the entire discovered inventory, exact method filters,
  every native worker, and the original TRX/timeout/cleanup checks. Timings from
  failed runs are useful observations but never make a failed run acceptable.

## Evidence and initial replay (2026-11-16)

Complete Linux/Windows desktop TRX files came from
`/tmp/ochan-{linux,windows}-lane-a-retest.zip` (source `99dce90ce...`). Native TRX
observations came from run **43928862043**, artifacts **14258408621** (Intel3),
**14259562352** (Intel4), **14259617366** (Intel7), **14259294495** (Intel8).
The failed Intel6 job **133516453772** supplied partial console timings only.
Each input's SHA-256 and observed duration are recorded in the JSON provenance.
Partial console sums are lower bounds, not extrapolated finished classes or
coverage evidence; every included class also has TRX identity counts.

Intel6 was still progressing when its unchanged 600-second suite deadline
expired. Its case-count assignment bundled expensive low-row classes:
`StabilityRunnerHostTests` alone contributed about **207 seconds across 23 rows**.
There was no completed desktop TRX, so it remains a failed worker.

Replay on Intel6's actual complete discovery inventory (**13,084 cases, 774
classes**) verified that the new plan covers every method exactly once and is
unchanged when inventory order is reversed. Predicted summed-duration loads:

| Shard | Former case-count plan (s) | Measured LPT plan (s) |
|---|---:|---:|
| 1 | 196.08 | 407.47 |
| 2 | 255.16 | 407.47 |
| 3 | 541.57 | 407.47 |
| 4 | 530.14 | 407.47 |
| 5 | 273.09 | 407.47 |
| 6 | 658.41 | 407.47 |
| 7 | 364.24 | 407.47 |
| 8 | 441.06 | 407.47 |

These are scheduling estimates, **not guaranteed wall times**: host throughput,
parallel execution, startup/discovery, partial observations, and platform-specific
costs differ. Native validation must still pass the existing deadlines. A future
class larger than the deadline needs diagnosis, not a longer timeout or a skip.

## Intel native-05 and native-07 rebalance (2026-12-03)

Both Intel workers in run **47035681974** reached the Desktop watchdog while
VSTest was still reporting results. The 600 s suite budget left 583.089 s for
VSTest on 05 and 587.924 s on 07 after discovery and setup. Neither worker
produced a Desktop TRX. The watchdog had already recorded the timeout before
reading the parent process's exit 0. [Intel job 05][intel05] · [Intel job 07][intel07]

The hosted source was `0b7ac86dbcb147ad2075c98bd33b33d0db2abaff`.
The VSTest execution traces from artifacts **15693603104** (05) and
**15693689528** (07) contain these verified observations. Each result matched a
local discovery UUID and exact method name. The counts also matched VSTest's
cumulative `ExecutedTests` counter. Trace hashes are in the profile provenance.

| Worker | Observed / assigned IDs | Complete classes | Time from complete classes | Profile weights raised or added |
|---|---:|---:|---:|---:|
| Intel 05 | 1,049 / 1,060 | 64 | 581.316 s | 43 |
| Intel 07 | 1,156 / 1,240 | 65 | 623.985 s | 45 |

Intel 05 reported 1,049 passes. Intel 07 reported 1,153 passes and 3 skips.
Five classes lacked full observations and contribute no new profile weights.
On 05, `YtDlpImportTests` had 42 of 52 results (19.362 s) and
`BooruSortLocalizationLifetimeTests` had zero of one. On 07,
`ReaderSidebarShortcutTests` had 8 of 57 results (2.101 s) and
`StatisticsCurrentRatesLayoutTests` and `StatisticsResetContractTests` had zero
of four and 31, respectively. All prior effective class weights and the 97 ms
fallback are retained or exceeded on these inventories.

The planner from `e995ceb27c442bc6350a00f952593c5b35f2d103` reproduced both
captured Intel filters (514 methods on 05 and 617 on 07). The successful
ARM64 native-06 job **144011330940** supplied an independent inventory from the
same hosted source (artifact **15687326432**). All three inventories have the
same method names and concrete/deferred case counts. Each replay assigns all
8,298 methods and 16,450 local discovery IDs exactly once, with whole classes
kept together. Worker 16 receives the 18 methods and 23 IDs in
`StabilityRunnerHostTests` in every plan. [ARM64 job 06][arm06]

These are summed class estimates. Each column applies the combined Intel
weights to its assignment. The projections are identical for the Intel and
ARM64 inventories.

| Worker | Original assignment (s) | Assignment with 05 data (s) | Assignment with 05 + 07 data (s) |
|---|---:|---:|---:|
| 01 | 475.929 | 491.086 | 499.976 |
| 02 | 475.929 | 492.578 | 499.975 |
| 03 | 475.928 | 516.736 | 499.976 |
| 04 | 475.928 | 501.299 | 499.975 |
| 05 | 626.308 | 529.160 | 499.975 |
| 06 | 475.928 | 488.325 | 499.975 |
| 07 | 686.260 | 552.530 | 499.975 |
| 08 | 475.928 | 489.888 | 499.976 |
| 09 | 475.928 | 497.855 | 499.976 |
| 10 | 475.927 | 497.708 | 499.975 |
| 11 | 475.928 | 486.010 | 499.976 |
| 12 | 475.927 | 489.402 | 499.975 |
| 13 | 475.927 | 486.197 | 499.975 |
| 14 | 475.927 | 493.231 | 499.975 |
| 15 | 475.928 | 487.625 | 499.975 |
| 16 | 357.000 | 357.000 | 357.000 |

In the combined plan, raising incomplete classes to at least their measured
lower bounds in a sensitivity replay puts the largest projected load at
514.293 s on worker 14. This is 73.796 s below the tighter observed VSTest
budget. The model omits the unobserved cases' actual runtimes. Running the new
assignment on the native runners is required to verify wall-clock time and
coverage against the existing gates.

[intel05]: https://github.com/grassmann-it/MeowChan/actions/runs/47035681974/job/144011331217
[intel07]: https://github.com/grassmann-it/MeowChan/actions/runs/47035681974/job/144011331222
[arm06]: https://github.com/grassmann-it/MeowChan/actions/runs/47035681974/job/144011330940

## Intel native-12 follow-up (2026-12-03)

Intel native-12 in the same run reached the Desktop watchdog with work still
in progress. Discovery took 18.14 s of the 600 s suite budget. VSTest started
with 579.377 s remaining. The suite took 613.49 s including diagnostic sampling
and cleanup, and produced no Desktop TRX. The final collector start was another
ordinary case in `TaggingPagePanelTests`. ARM64 native-12 finished Desktop in
345.37 s with two assertion failures. The separate Intel Core failure is also
independent of Desktop scheduling. [Intel job 12][intel12] · [ARM64 job 12][arm12]

The Intel trace from artifact **15696953527** on hosted source
`0b7ac86dbcb147ad2075c98bd33b33d0db2abaff` matched 1,011 of 1,113 assigned IDs
and records 1,007 passes, 2 failures and 2 skips. The 62 completely observed
classes account for 579.541 s. The trace hash is recorded in the profile. The
update adds 4 timings and raises 40, using complete classes whose measured
cost exceeds the previous effective weight. Five classes had incomplete
observations. `TaggingPagePanelTests` had 11 of 36 results (31.679 s), while
`ApphostPlaybackDiagnosticsTests`, `TaggingPageShellTests`,
`TrayStatsPresenterTests`, and `WorkViewOverviewDifferenceTests` had no results.

Replay used the complete Intel native-12 discovery inventory and the separate
ARM64 native-05 inventory from artifact **15696185808**. The Intel assignment
reproduced the historical filter (621 methods, 1,113 IDs), and the ARM64
assignment reproduced its historical filter (514 methods, 1,060 IDs). Across
both inventories, each plan assigns all 8,298 methods and 16,450 local discovery
IDs once. Worker 16 remains dedicated to `StabilityRunnerHostTests`.
Under the updated weights, the original hosted worker 12 projects to 712.083 s.
The following table reweights the public `6518b2ea1` assignment and the new
assignment using the same measurements.

| Worker | Public assignment (s) | New assignment (s) | New with observed partial floors (s) |
|---|---:|---:|---:|
| 01 | 500.549 | 515.720 | 515.720 |
| 02 | 504.715 | 515.719 | 515.719 |
| 03 | 513.514 | 515.719 | 515.719 |
| 04 | 506.726 | 515.719 | 530.037 |
| 05 | 513.020 | 515.720 | 515.720 |
| 06 | 510.797 | 515.719 | 515.719 |
| 07 | 521.876 | 515.720 | 515.720 |
| 08 | 551.560 | 515.719 | 515.719 |
| 09 | 511.887 | 515.719 | 515.719 |
| 10 | 502.601 | 515.719 | 515.719 |
| 11 | 526.844 | 515.719 | 515.719 |
| 12 | 568.916 | 515.719 | 515.719 |
| 13 | 499.975 | 515.718 | 515.718 |
| 14 | 499.975 | 515.718 | 515.718 |
| 15 | 502.831 | 515.719 | 515.719 |
| 16 | 357.000 | 357.000 | 357.000 |

The public assignment leaves 10.461 s of modeled room on worker 12 against
Intel 12's observed VSTest budget. The new assignment leaves at least
49.340 s across the projected workers even when incomplete observations
from all three Intel jobs are counted as lower bounds. These sums omit
unobserved cases' actual runtimes and do not predict host throughput.
The existing native gates remain responsible for measuring runtime and
verifying exact coverage.

[intel12]: https://github.com/grassmann-it/MeowChan/actions/runs/47035681974/job/144011331249
[arm12]: https://github.com/grassmann-it/MeowChan/actions/runs/47035681974/job/144011331087

## Refresh

Save completed native TRX artifacts and refresh with the offline generator:

```sh
python3 scripts/update-macos-test-timings.py \
  --trx runNN-artifactAA-intel3=/path/to/desktop.trx \
  --trx runNN-artifactBB-arm4=/path/to/desktop.trx \
  --partial-console runNN-jobCC-intel6=/path/to/partial-console.log \
  --output scripts/macos-test-timings.json
```

Repeat `--trx` for every retained source (including broad desktop inventories so
partial-only classes have reference counts). The generator is order-independent,
uses maxima rather than letting fast/failed observations erase slower ones, and
records input hashes. Review the diff and planner tests before committing. Do not
refresh independently inside CI workers: they must agree on the immutable plan.
