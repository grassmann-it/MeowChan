# Download pipeline

Normal consumers admit URLs through `Registry`. Providers discover media descriptors, and the session's shared `DownloadQueue` schedules the work. The queue limits active media globally across watched boards and threads, plus at most 256 pending media reservations by default (constructor option `maxPendingDownloads`). Active revision successors reserve pending capacity too. Providers await capacity with cancellation instead of discarding media. Manual and board-discovered work alternate when both are available, with least-recently-served watch scheduling inside each class. Providers await each descriptor admission before producing more work. Admission waits belong to their producers; these limits do not bound simultaneous external callers, metadata watches or their retained snapshots.

A job is reserved by source, board, thread, media ID and absolute destination. Different destinations are distinct jobs; duplicate descriptors for the same target do not create concurrent writes. A stopped watch cannot enqueue late work into its old lifetime.

## Completion and storage

The worker first checks whether stored media can be verified and reused. Otherwise it reads the HTTP body with cancellation and a bounded network-idle deadline. The store writes a temporary file, checks expected size/hash when provided, publishes the file atomically, and commits its manifest. Only then is the medium marked complete.

A pre-existing filename alone is not proof of completion. A new store verifies saved bytes before reuse. A running store can reuse verification of unchanged file fingerprints for up to ten minutes; an external edit preserving every fingerprint can defer detection until that deadline. Unrelated files are preserved; ambiguous legacy files are not silently adopted. Provider URLs can change without changing the stable media identity.

Journal-backed media work (`EnableResume`) can resume an interrupted transfer. When a transient failure schedules an automatic retry, the queue keeps the worker's staged `.meowchan-media-<guid>.part` file in the target directory together with the media revision, the file identity and a range validator taken from the first `200` response: a strong `ETag`, or a strong `Last-Modified` date when no ETag exists, plus the expected length, with identity encoding only. The retry sends `Range` and `If-Range`. Only a `206 Partial Content` whose `Content-Range` starts at the staged offset, ends at the validated length and repeats the validator appends to the staged file; `200` discards the prefix and continues as a fresh download, and any other range or validator mismatch, `412` or `416` restarts cleanly. The store re-reads the staged prefix into the hash, so expected size and hash are checked over the complete file before atomic publication. Partials are tracked only in memory for the running queue: cancelling the running transfer (including pause), watch removal, 404, intervention, quarantine, a new media revision and `StopAllAsync` delete them, and media behind an original-media filter or with an expected MIME type are never resumed. A resumed attempt counts as a normal outer attempt.

A missing medium does not remove its parent thread. The public `ThreadSnapshot` exposes source availability, typed activity/failures and actual queued/active media separately, so a source becoming archived or unavailable does not imply that every known medium was saved.

## Queue APIs

| API | Meaning |
| --- | --- |
| `TryEnqueue(DownloadItem)` | Attempts immediate admission; false also includes full capacity. Acceptance is not completion. |
| `EnqueueAsync(DownloadItem, CancellationToken)` | Waits for fair capacity admission. False means duplicate or closed ownership; cancellation ends the admission wait. |
| `GetCapacitySnapshot()` | Active jobs, pending reservations including successors, and callers waiting for admission. |
| `SetThreadPriority(IThread, DownloadPriority)` | Manual or board-discovery scheduling class; neither bypasses HTTP rate policy. |
| `WaitForIdleAsync()` | Waits until currently admitted media work has finished or been cancelled. Source monitoring can later add work. |
| `CancelDownloadsForThreadAsync(IThread)` | Cancels and awaits media belonging to that watch instance. |
| `StopAllAsync()` | Cancels and awaits the queue. Use session `StopAsync` to stop source polling as well. |
| `UpdateMaxParallelDownloads(int)` | Changes the global concurrency limit. |
| `UpdateMaxBandwidth(long)` | Changes the shared byte budget, in bytes per second. |
| `GetThreadCounts(threads)` | Returns queued/active counts for the requested watch instances. |

The synchronous stop/cancel adapters request cancellation; use the async APIs when completion is required. `DownloadWorker` and `MediaStore` are pipeline components; hosts should share the queue/store ownership rather than construct competing writers for one target.

## Custom provider descriptors

A custom provider supplies a `DownloadItem` with its resolved provider and thread objects:

```csharp
DownloadItem item = new DownloadItem(
    downloadUri: mediaUri,
    destinationPath: absoluteDestination,
    imageBoard: provider,
    thread: thread,
    mediaIdentifier: mediaId,
    expectedSize: expectedSize,
    expectedMd5: base64Md5,
    originalFileName: originalName);
bool admitted = await queue.EnqueueAsync(item, cancellationToken);
```

The variables come from the provider's parsed response; the MD5 value is the provider's Base64 encoding, not hexadecimal. Keep source/board/thread/media identifiers stable, validate paths through the storage layout, and propagate cancellation while producing descriptors. Never mark a file complete merely because enqueue returned `true`.

The [session documentation](Registry.md) describes cancellation and persistence ownership. The package consumer sample provides a runnable custom provider.

## Pause and resume

`DownloadQueue.SetPaused(true)` prevents new worker reservations. Already reserved
transfers finish normally; pending admission remains bounded even when worker
slots are free. Resume dispatches retained jobs with the existing fairness policy.
`WaitUntilResumedAsync(token)` lets provider polling share the same gate and is
cancellation aware. Built-in `BaseThread` and registry-owned `BaseBoard` polling
use this gate before each check. An already running metadata check can finish.
Independent third-party pollers must use this gate themselves; Registry cannot
intercept requests inside an arbitrary provider implementation.

The desktop offers Pause/Resume in its header and menu and atomically persists the
state in settings. Paused startup applies before restoration starts any watches.
Pause persistence is independent of saved URL lists. Removing watches and closing
the application still work while paused. Failed settings writes leave the previous
runtime pause state intact.

## Retry and source-end policy

Media work is keyed by watch generation, stable media identity/revision and target.
Provider URL changes alone do not reset history. Built-in Registry sessions apply
this policy in memory by default; restart durability requires the explicit
`IWorkStateStore` described in [persistence ownership](Registry.md#persistence-ownership).
The desktop supplies a SQLite `WorkStateStore` independently of post capture.

| Failure | Automatic outer attempts |
| --- | --- |
| Media HTTP 404 | Earliest pauses of 15/30/60/120/240 minutes after successive failures, then at least 240 minutes. No immediate confirmation retry. |
| Temporary network/body or exhausted HTTP header policy | At most three outer attempts per episode, with at least 1 then 5 minutes before attempts 2 and 3; then intervention. |
| 410, 401/403, storage/rights/integrity failures | Automatic work suspended; correct the cause and explicitly retry. |
| Requested cancellation | No new transfer-failure attempt. |

Inner 429/5xx header handling remains bounded to three requests per outer attempt;
`Retry-After` and host cooldown can push eligibility later. Polls and restarts do
not start a fresh episode. Check-now respects due times. Manual media retry allows
one outer attempt, coalesces repeated requests and retains the failure stage.
Pause, cancellation, queue admission and source limits still apply. Verified
success or a genuinely new media revision resets failure history.

A durably recorded archived/not-found source starts a fixed 12-hour follow-up
window. Restore and pause do not move its end. At expiry, no new automatic 404
work starts; already active transfers may finish. A completed thread can retain
missing 404 media. Exhausted non-404 work or capture/storage failures require
intervention. Manual repair after completion does not restart remote polling or
the deadline. A source-end timestamp never committed before a crash cannot be
recovered retrospectively. Due times describe earliest admission, not a transfer SLA.
