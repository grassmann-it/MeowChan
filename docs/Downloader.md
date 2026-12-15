# Download pipeline

Normal consumers admit URLs through `Registry`. Providers discover media descriptors, and the session's shared `DownloadQueue` schedules the work. The queue limits active media globally across watched boards and threads, plus at most 256 pending media reservations by default (constructor option `maxPendingDownloads`). Active revision successors reserve pending capacity too. Providers await capacity with cancellation instead of discarding media. Manual and board-discovered work alternate when both are available, with least-recently-served watch scheduling inside each class. Providers await each descriptor admission before producing more work. Admission waits belong to their producers; these limits do not bound simultaneous external callers, metadata watches or their retained snapshots.

A job is reserved by source, board, thread, media ID and absolute destination. Different destinations are distinct jobs; duplicate descriptors for the same target do not create concurrent writes. A stopped watch cannot enqueue late work into its old lifetime.

## Completion and storage

The worker first checks whether stored media can be verified and reused. Otherwise it reads the HTTP body with cancellation and a bounded network-idle deadline. The store writes a temporary file, checks expected size/hash when provided, publishes the file atomically, and commits its manifest. Only then is the medium marked complete.

A pre-existing filename alone is not proof of completion. At the store level, a new store verifies saved bytes before reuse; a running store can reuse verification of unchanged file fingerprints for up to ten minutes.

For journal-backed media work the download queue adds a longer-lived layer. A verification receipt in the SQLite work journal records the verification time and is bound to the original's file stamp (including size, modification time, file identity and volume) and the media manifest. It can be reused after restart. A later observation of the same completed media can skip the repeated read and hash if the receipt is still fresh and the stamp and manifest match. A later observation with an expired receipt can schedule a background recheck; the deadline alone does not schedule one. A detected missing original or changed file stamp takes the regular repair path without waiting for background work. Background checks start only when the queue is idle and not paused. In the desktop app, **Settings → Downloads** sets the receipt lifetime (default 72 hours, range 1–720) and the background rate cap (default 60 files/minute, range 1–600).

An external edit that preserves the stamp can stay unnoticed until the contents are actually checked again. Unrelated files are preserved; ambiguous legacy files are not silently adopted. Provider URLs can change without changing the stable media identity.

A completed original keeps a verification receipt: the file versions of the original and of the media manifest when the original was last hashed. On Windows the version is the USN from the NTFS change journal. On Linux it is the statx identity of the file (device, inode, size, modification and status-change time, and a digest of mode, owner, group, link count, inode flags and birth time), but only on local filesystems with fine-grained times (ext2/3/4, XFS, Btrfs, F2FS, ZFS, bcachefs, tmpfs). A version is issued only when the last change is older than the timestamp granularity (the coarse timer tick on kernels before 6.13 and on OpenZFS, whole seconds on old ext inodes), so a later change always gets another time stamp; a fresh file is waited for up to 25 ms. It is also issued only while no process holds the file open for writing, including a shared writable mapping, which a read lease checks; files of another owner therefore keep hashing. macOS has no such writer check and keeps hashing. While the receipt is younger than the recheck interval (72 hours by default) and both versions are unchanged, a check skips the full hash. Either version is a strong change detector, not a proof of the bytes: bit rot without a metadata change is found when the receipt is renewed. Network, FUSE and whole-second filesystems keep hashing at every recheck. Renewals, first receipts of rows saved before revision keys, and, in the desktop app, the restore-time measurement of migrated completions run in one background lane. It works only while downloads are idle, after a start delay, and within a file rate and a read budget in MiB per minute.

On upgrade, local Linux originals with a matching manifest asset and length can receive a provisional statx receipt without reading the media bytes. Earlier file and manifest stamps must still match. The journal stores the first full-hash deadline in `provisionalUntil`, spread across the configured renewal interval (72 hours by default). The idle worker verifies the bytes within its read budget, including for finished watches, and replaces the provisional receipt after a match.

Journal-backed media work (`EnableResume`) can resume an interrupted transfer. When a transient failure schedules an automatic retry with reusable bytes, the queue keeps the staged `.meowchan-media-<guid>.part` file in the target directory and records a `MediaWork.ResumeReceipt` in the SQLite work journal. The receipt binds the staged file's identity to the media revision, target volume and a validator from the first `200` response with identity encoding and a known length. The validator is a strong `ETag` or, when there is no ETag, a strong `Last-Modified` date.

An eligible retry sends `Range` and `If-Range`. The queue appends bytes only for a matching `206 Partial Content` at the staged offset and expected total length. It requires the same ETag when one was recorded and rejects a conflicting Last-Modified date. A `200` discards the prefix and serves as a fresh download. A range or validator mismatch, `412` or `416` also triggers a clean restart. The store re-reads the staged prefix into the hash and checks the complete file before atomic publication.

An already journaled partial can survive Pause and `StopAllAsync`, including a normal application restart. The queue checks the receipt and file identity again before using the prefix. Pause does not itself create a receipt. Watch removal or a new media revision invalidates the partial, and 404, a terminal failure or quarantine ends its reuse. An original-media filter or an expected MIME type disables resumption. A transient failure that leaves a reusable prefix longer than the one the attempt started with preserves the current retry count. A failed retry without reusable progress follows the normal retry policy.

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
| Media HTTP 404/410 | Up to the configured number of automatic retries (default 2). The delays are 15, 30, 60, 120, then 240 minutes for each further retry. Once the budget is used, work expires with the source marked as removed. Missing archived media and work past the source-end deadline expire immediately. |
| Temporary network/body or exhausted HTTP header policy | At most three outer attempts per episode, with at least 1 then 5 minutes before attempts 2 and 3; then intervention. |
| 401/403, storage/rights/integrity failures | Automatic work suspended; correct the cause and explicitly retry. |
| Requested cancellation | No new transfer-failure attempt. |

Inner 429/5xx header handling remains bounded to three requests per outer attempt;
`Retry-After` and host cooldown can push eligibility later. Repeated HTTP 429
responses without `Retry-After` escalate across host-cooldown expirations until
the host stays quiet for the configured quiet period (default 10 minutes, range
1–60 minutes, alongside initial 15 s and maximum 300 s backoff settings).
Marked Cloudflare and browser-challenge pages are classified distinctly as
browser checks, honor `Retry-After` and host cooldowns, and avoid blind
immediate retries. Chan download workers reject non-media HTTP successes and
validate known media signatures before atomic publication. Polls and restarts do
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
