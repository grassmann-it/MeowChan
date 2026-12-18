using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Downloader;
using MeowChan.Http;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tags;

namespace MeowChan.Import;

// Contract: manual-import-v1.md §6 (order of writes, cancellation, interruption).

/// <summary>What the user confirmed for one batch.</summary>
internal sealed record ManualImportOptions(string BatchName, IReadOnlyList<string> Tags, long ReserveBytes = 0)
{
    internal Uri? SourceUrl { get; init; }
    internal LocalImportTargetVolume? TargetVolume { get; init; }
}

/// <summary>Progress of the copy: files finished (copied or failed) of the new files.</summary>
internal sealed record ManualImportCopyProgress(int FilesDone, int FilesTotal, long BytesDone, long BytesTotal);

/// <summary>The written batch and what happened to its files.</summary>
internal sealed record ManualImportResult(ManualImportBatch Batch, ManualImportCatalogSnapshot Catalog)
{
    internal int Copied => Batch.Count(ManualImportItemState.Committed);
    internal int Linked => Batch.Count(ManualImportItemState.Duplicate);
    internal int Failed => Batch.Count(ManualImportItemState.Failed);
}

/// <summary>
/// Copies the new files of a checked plan into a fresh batch folder, in this order: (1) the catalog records the batch as
/// copying with every item planned, before any byte is written; (2) each new file is copied and published in the batch
/// manifest with the SHA-256 measured by the check as its expectation (a changed source fails visibly, the rest goes on);
/// progress is written to the catalog in groups; (3) the catalog records the batch as completed. Source files are only
/// read: never moved, renamed or deleted. Cancellation stops after the current file; finished files stay. A stop between
/// (1) and (3) leaves an interrupted batch that <see cref="FinishInterruptedAsync"/> completes from the manifest.
/// </summary>
internal sealed class ManualImportExecutor
{
    internal const int ProgressFlushFiles = 50;
    internal static readonly TimeSpan ProgressFlushInterval = TimeSpan.FromSeconds(2);

    private readonly ManualImportCatalogStore _catalog;
    private readonly MediaStore _media;
    private readonly TimeProvider _clock;
    private readonly Func<string, long?> _freeSpace;
    private readonly Func<string, string?> _readRecoveryVolume;

    /// <param name="catalog">The profile's import catalog.</param>
    /// <param name="media">The media store that publishes the copies.</param>
    /// <param name="clock">Time source of batch timestamps.</param>
    /// <param name="freeSpace">Free bytes of the volume of a folder; null when unknown (then no space check).</param>
    /// <param name="readRecoveryVolume">Volume probe used to recheck interrupted batches.</param>
    internal ManualImportExecutor(ManualImportCatalogStore catalog, MediaStore media, TimeProvider? clock = null,
        Func<string, long?>? freeSpace = null, Func<string, string?>? readRecoveryVolume = null)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _media = media ?? throw new ArgumentNullException(nameof(media));
        _clock = clock ?? TimeProvider.System;
        _freeSpace = freeSpace ?? AvailableFreeSpace;
        _readRecoveryVolume = readRecoveryVolume ?? DownloadVolumeIdentity.Read;
    }

    /// <summary>Test seam: runs before every catalog write after the plan (progress and completion); throwing simulates a stop.</summary>
    internal Action<ManualImportBatch>? BeforeCatalogUpdateForTests { get; set; }

    internal async Task<ManualImportResult> ExecuteAsync(ManualImportPlan plan, ManualImportOptions options, string downloadRoot,
        ProfileAdmissionToken admission, IProgress<ManualImportCopyProgress>? progress, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(admission);
        ArgumentException.ThrowIfNullOrWhiteSpace(downloadRoot);
        if (plan.Status != ManualImportPlanStatus.Ready) throw new ManualImportException(ManualImportError.InvalidRequest);
        string name = (options.BatchName ?? string.Empty).Trim();
        if (!ManualImportCatalogStore.ValidName(name, ManualImportCatalogStore.MaximumBatchNameLength))
            throw new ManualImportException(ManualImportError.InvalidRequest);
        string[] tags = NormalizeTags(options.Tags, _catalog.MaximumTagsPerBatch);
        ManualImportCandidate[] fresh = plan.New.Where(item => item.Sha256 != null).ToArray();
        ManualImportCandidate[] linked = plan.Items.Where(item => item.Sha256 != null && item.Disposition
            is ManualImportDisposition.AlreadyInLibrary or ManualImportDisposition.DuplicateInSelection).ToArray();
        if (fresh.Length == 0 && linked.Length == 0) throw new ManualImportException(ManualImportError.InvalidRequest);
        token.ThrowIfCancellationRequested();

        Guid batchId = Guid.NewGuid();
        string directory = ManualImportIdentity.BatchDirectory(downloadRoot, batchId);
        LocalImportTargetVolume? targetVolume = options.TargetVolume;
        targetVolume?.Require(directory);
        // Finish whatever an earlier stop left half done before counting room for this batch.
        await FinishInterruptedAsync(admission, token).ConfigureAwait(false);
        ManualImportCatalogSnapshot catalog = _catalog.Read(token);
        if (catalog.ItemCount + fresh.Length + linked.Length > _catalog.MaximumTotalItems)
            throw new ManualImportException(ManualImportError.TooManyImportedFiles);
        if (catalog.Batches.Count >= _catalog.MaximumBatchCount) throw new ManualImportException(ManualImportError.TooManyBatches);
        long needed = fresh.Sum(item => item.Length);
        targetVolume?.Require(directory);
        long? free = needed > 0 ? _freeSpace(targetVolume == null ? downloadRoot : directory) : null;
        targetVolume?.Require(directory);
        if (free is long available && available - Math.Max(0, options.ReserveBytes) < needed)
            throw new ManualImportException(ManualImportError.NotEnoughSpace);

        List<ManualImportItem> items = new();
        Dictionary<Guid, ManualImportCandidate> sources = new();
        // Same-selection twins are linked only once their first file is published; if it fails, the twin's own source is copied instead.
        Dictionary<Guid, ManualImportCandidate> twins = new();
        foreach (ManualImportCandidate candidate in plan.Items.Where(item => item.Sha256 != null && item.Importable))
        {
            Guid id = Guid.NewGuid();
            bool copy = candidate.Disposition == ManualImportDisposition.New;
            items.Add(new ManualImportItem(id, copy ? ManualImportItemState.Planned : ManualImportItemState.Duplicate,
                candidate.Sha256!, candidate.Length, candidate.Name, candidate.Kind, candidate.Extension));
            if (copy) sources[id] = candidate;
            else if (candidate.Disposition == ManualImportDisposition.DuplicateInSelection) twins[id] = candidate;
        }
        ManualImportBatch batch = new(batchId, name, Now(), null, ManualImportBatchState.Copying, directory, plan.SourceLabel,
            plan.IncludeOtherFiles, false, tags, tags.Length == 0, items.ToArray())
        { TargetVolume = targetVolume?.Identity };
        targetVolume?.Require(directory);
        catalog = _catalog.PutBatchAdmitted(batch, catalog.Revision, admission, token);

        HashSet<string>? committedDigests = twins.Count == 0 ? null : new(StringComparer.Ordinal);
        int done = 0, unflushed = 0;
        long bytesDone = 0;
        bool cancelled = false, stopped = false;
        LocalImportTargetChangedException? targetChanged = null;
        Stopwatch sinceFlush = Stopwatch.StartNew();
        progress?.Report(new(0, sources.Count, 0, needed));
        for (int index = 0; index < items.Count; index++)
        {
            ManualImportItem item = items[index];
            bool twin = item.State == ManualImportItemState.Duplicate && twins.ContainsKey(item.Id)
                && !committedDigests!.Contains(item.Sha256);
            if (item.State != ManualImportItemState.Planned && !twin) continue;
            if (stopped || token.IsCancellationRequested) { cancelled |= token.IsCancellationRequested; break; }
            ManualImportCandidate source = twin ? twins[item.Id] : sources[item.Id];
            ManualImportItem outcome;
            try
            {
                outcome = await CopyAsync(item, source, directory, options.SourceUrl, targetVolume, token).ConfigureAwait(false);
            }
            catch (LocalImportTargetChangedException error)
            {
                // Close the admitted batch without recording an asset or leaving it for recovery on another volume.
                targetChanged = error;
                outcome = item with { State = ManualImportItemState.Failed, Failure = ManualImportFailure.Store };
                stopped = true;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                // The current file was not published: it is left out of the batch like the files after it.
                cancelled = true;
                break;
            }
            if (outcome.Failure == ManualImportFailure.NoSpace) stopped = true; // Every later copy would fail the same way.
            items[index] = outcome;
            if (outcome.State == ManualImportItemState.Committed) committedDigests?.Add(outcome.Sha256);
            if (twin) { unflushed++; continue; }
            done++;
            unflushed++;
            bytesDone += item.Length;
            progress?.Report(new(done, sources.Count, bytesDone, needed));
            if (unflushed >= ProgressFlushFiles || sinceFlush.Elapsed >= ProgressFlushInterval)
            {
                batch = batch with { Items = items.ToArray() };
                BeforeCatalogUpdateForTests?.Invoke(batch);
                catalog = _catalog.PutBatchAdmitted(batch, catalog.Revision, admission, CancellationToken.None);
                unflushed = 0;
                sinceFlush.Restart();
            }
        }
        // Files never started (cancelled or stopped) are no part of the batch; they were never copied.
        // A twin whose first file was never published (cancelled or stopped before its turn) is not linked to anything: left out too.
        ManualImportItem[] final = items.Where(item => item.State != ManualImportItemState.Planned
            && !(twins.ContainsKey(item.Id) && item.State == ManualImportItemState.Duplicate
                && !committedDigests!.Contains(item.Sha256))).ToArray();
        batch = batch with
        {
            Items = final, State = ManualImportBatchState.Completed, CompletedAtUtc = Max(Now(), batch.CreatedAtUtc), Cancelled = cancelled,
            TagsApplied = tags.Length == 0 || !final.Any(item => item.State == ManualImportItemState.Committed)
        };
        // The completion is not cancellable: it records what really happened.
        BeforeCatalogUpdateForTests?.Invoke(batch);
        catalog = _catalog.PutBatchAdmitted(batch, catalog.Revision, admission, CancellationToken.None);
        if (!final.Any(item => item.State == ManualImportItemState.Committed))
        {
            if (targetVolume?.Matches(directory) != false) TryDeleteEmptyDirectory(directory);
            string importRoot = ManualImportIdentity.ImportRoot(downloadRoot);
            if (targetVolume?.Matches(importRoot) != false) TryDeleteEmptyDirectory(importRoot);
        }
        if (targetChanged != null) throw targetChanged;
        return new ManualImportResult(batch, catalog);
    }

    private async Task<ManualImportItem> CopyAsync(ManualImportItem item, ManualImportCandidate source, string directory,
        Uri? sourceUrl, LocalImportTargetVolume? targetVolume, CancellationToken token)
    {
        FileStream? stream = null;
        try
        {
            try
            {
                LegacyTrashMediaAccess.RequireAvailable(_catalog.ProfileDirectory, source.SourcePath);
                stream = ManualImportPlanner.OpenSource(source.SourcePath);
                LegacyTrashMediaAccess.RequireAvailable(_catalog.ProfileDirectory, source.SourcePath);
            }
            // Replaced by a link, folder, pipe or device since the check: changed, and nothing was opened blocking.
            catch (InvalidDataException)
            { return item with { State = ManualImportItemState.Failed, Failure = ManualImportFailure.Changed }; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            { return item with { State = ManualImportItemState.Failed, Failure = ManualImportFailure.Unreadable }; }
            await using MeteredReadStream metered = new(stream, TransferMeter.For(TransferMeter.LocalKey));
            stream = null;
            MediaCommitResult committed = await _media.CommitLocalFileAsync(directory, item.RequestedFileName, item.MediaIdentifier,
                item.Name, metered, item.Sha256, item.Length, token, sourceUrl, targetVolume).ConfigureAwait(false);
            return item with { State = ManualImportItemState.Committed, AssetId = committed.AssetId };
        }
        catch (Exception error) when ((error is IOException or UnauthorizedAccessException) &&
            targetVolume?.Matches(directory) == false)
        { throw new LocalImportTargetChangedException(); }
        catch (InvalidDataException) { return item with { State = ManualImportItemState.Failed, Failure = ManualImportFailure.Changed }; }
        catch (ManagedImportFolderException) { return item with { State = ManualImportItemState.Failed, Failure = ManualImportFailure.Store }; }
        catch (IOException error) when (IsDiskFull(error))
        { return item with { State = ManualImportItemState.Failed, Failure = ManualImportFailure.NoSpace }; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A read failure of the source and a write failure of the folder look alike; the source is the likelier one
            // only when the folder is still writable, which a later file shows. Keep the honest generic code.
            return item with { State = ManualImportItemState.Failed, Failure = ManualImportFailure.Store };
        }
        finally
        {
            if (stream != null) await stream.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Completes batches a stop left in <see cref="ManualImportBatchState.Copying"/>: a planned item whose file the batch
    /// manifest records with exactly its id, length and SHA-256 becomes committed; any other planned item failed as
    /// interrupted, and any unreferenced copy matching that item's exact name, length and SHA-256 (plus store temp parts)
    /// is removed under the directory lease. A batch with a confirmed volume stays pending until that volume is visible.
    /// Never copies, guesses from file names, or touches foreign files. Idempotent.
    /// </summary>
    internal async Task<int> FinishInterruptedAsync(ProfileAdmissionToken admission, CancellationToken token)
    {
        ManualImportCatalogSnapshot catalog = _catalog.Read(token);
        int finished = 0;
        foreach (ManualImportBatch interrupted in catalog.Batches.Where(batch => batch.State == ManualImportBatchState.Copying).ToArray())
        {
            token.ThrowIfCancellationRequested();
            LocalImportTargetVolume? targetVolume = null;
            if (interrupted.TargetVolume is { } expectedVolume)
            {
                targetVolume = new(interrupted.Directory, _readRecoveryVolume);
                if (targetVolume.Identity != expectedVolume) continue;
            }
            MediaAssetSnapshot? manifest = null;
            try { manifest = await MediaAssetReader.OpenAsync(interrupted.Directory, token).ConfigureAwait(false); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { }
            // A damaged or unreadable manifest hides what was published: leave the batch for a later attempt.
            if (manifest == null || manifest.Status == MediaManifestStatus.Corrupt) continue;
            if (targetVolume?.Matches(interrupted.Directory) == false) continue;
            MediaAssetReference[] assets = AllAssets(manifest);
            List<(string RequestedFileName, string Sha256, long Length)> unpublished = new();
            ManualImportItem[] items = interrupted.Items.Select(item =>
            {
                if (item.State != ManualImportItemState.Planned) return item;
                MediaAssetReference? asset = manifest.Status == MediaManifestStatus.Available
                    ? assets.FirstOrDefault(candidate => candidate.MediaIdentifier == item.MediaIdentifier
                        && candidate.RequestedFileName == item.RequestedFileName && candidate.Variant == ManualImportIdentity.Variant
                        && candidate.Length == item.Length && string.Equals(candidate.Sha256, item.Sha256, StringComparison.Ordinal))
                    : null;
                if (asset != null) return item with { State = ManualImportItemState.Committed, AssetId = asset.AssetId };
                unpublished.Add((item.RequestedFileName, item.Sha256, item.Length));
                return item with { State = ManualImportItemState.Failed, Failure = ManualImportFailure.Interrupted };
            }).ToArray();
            if (unpublished.Count > 0 || manifest.Status == MediaManifestStatus.Missing)
            {
                try
                {
                    await _media.CleanupUnpublishedLocalImportFilesAsync(interrupted.Directory, unpublished, token, targetVolume)
                        .ConfigureAwait(false);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
                    or LocalImportTargetChangedException)
                {
                    // Target folder is temporarily inaccessible: leave the batch for a later recovery attempt.
                    continue;
                }
            }
            if (targetVolume?.Matches(interrupted.Directory) == false) continue;
            bool anyCommitted = items.Any(item => item.State == ManualImportItemState.Committed);
            ManualImportBatch completed = interrupted with
            {
                Items = items, State = ManualImportBatchState.Completed, CompletedAtUtc = Max(Now(), interrupted.CreatedAtUtc),
                TagsApplied = interrupted.TagsApplied || !anyCommitted
            };
            catalog = _catalog.PutBatchAdmitted(completed, catalog.Revision, admission, CancellationToken.None);
            if (!anyCommitted)
            {
                if (targetVolume?.Matches(interrupted.Directory) != false) TryDeleteEmptyDirectory(interrupted.Directory);
                if (Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(interrupted.Directory)) is { } parent
                    && string.Equals(Path.GetFileName(parent), ManualImportIdentity.FolderName, StringComparison.OrdinalIgnoreCase)
                    && targetVolume?.Matches(parent) != false)
                    TryDeleteEmptyDirectory(parent);
            }
            finished++;
        }
        return finished;
    }

    internal static MediaAssetReference[] AllAssets(MediaAssetSnapshot manifest)
    {
        List<MediaAssetReference> assets = new(manifest.Count);
        for (int offset = 0; offset < manifest.Count; offset += 500) assets.AddRange(manifest.GetPage(offset, 500));
        return assets.ToArray();
    }

    /// <summary>Records that the batch tags were written to the tag store (after the tag write succeeded).</summary>
    internal ManualImportBatch MarkTagsApplied(Guid batchId, ProfileAdmissionToken admission, CancellationToken token)
    {
        ManualImportCatalogSnapshot catalog = _catalog.Read(token);
        ManualImportBatch batch = catalog.Find(batchId) ?? throw new ManualImportException(ManualImportError.Conflict);
        if (batch.TagsApplied) return batch;
        ManualImportBatch next = batch with { TagsApplied = true };
        _catalog.PutBatchAdmitted(next, catalog.Revision, admission, token);
        return next;
    }

    /// <summary>
    /// The loose-file tag subjects of the copied files of a batch: the exact manifest records the import published.
    /// The tag store registers them as local occurrences; the host revalidates them against the catalog before the write.
    /// </summary>
    internal static IReadOnlyList<MediaTagSubject> TagSubjects(ManualImportBatch batch)
    {
        ArgumentNullException.ThrowIfNull(batch);
        List<MediaTagSubject> subjects = new();
        foreach (ManualImportItem item in batch.Items.Where(item => item.State == ManualImportItemState.Committed))
            if (LocalMediaObservation.TryCreate(batch.Thread, batch.Directory, item.RequestedFileName, item.AssetId, item.Length, item.Sha256,
                out LocalMediaObservation? observation))
                subjects.Add(new MediaTagSubject.Local(observation!, null));
        return subjects;
    }

    internal static string[] NormalizeTags(IReadOnlyList<string>? tags, int maximumTags = ManualImportCatalogStore.DefaultMaximumTags)
    {
        List<string> names = new();
        HashSet<string> keys = new(StringComparer.Ordinal);
        foreach (string raw in tags ?? Array.Empty<string>())
        {
            if (!PrivateTagName.TryCreate(raw, out PrivateTagName? name, out _) || name == null)
                throw new ManualImportException(ManualImportError.InvalidRequest);
            if (keys.Add(name.Key)) names.Add(name.Display);
        }
        if (names.Count > maximumTags) throw new ManualImportException(ManualImportError.InvalidRequest);
        return names.ToArray();
    }

    private DateTimeOffset Now()
    {
        DateTimeOffset now = _clock.GetUtcNow().ToUniversalTime();
        // The catalog keeps round-trip text; drop sub-tick noise and keep UTC.
        return new DateTimeOffset(now.UtcDateTime, TimeSpan.Zero);
    }

    private static void TryDeleteEmptyDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private static DateTimeOffset Max(DateTimeOffset left, DateTimeOffset right) => left >= right ? left : right;

    private static bool IsDiskFull(IOException error) =>
        error.HResult is unchecked((int)0x80070070) or unchecked((int)0x80070027) // Windows ERROR_DISK_FULL, ERROR_HANDLE_DISK_FULL
        || (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) && error.HResult == 28; // ENOSPC

    private static long? AvailableFreeSpace(string folder)
    {
        try
        {
            string? root = Path.GetPathRoot(Path.GetFullPath(folder));
            // The deepest existing ancestor decides the volume (the download folder may not exist yet).
            string probe = Path.GetFullPath(folder);
            while (!Directory.Exists(probe) && Path.GetDirectoryName(probe) is { } parent && parent != probe) probe = parent;
            return root == null ? null : new DriveInfo(probe).AvailableFreeSpace;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    private sealed class MeteredReadStream : Stream
    {
        private readonly FileStream _inner;
        private readonly SourceCounters _counters;

        internal MeteredReadStream(FileStream inner, SourceCounters counters)
        {
            _inner = inner;
            _counters = counters;
        }

        public override bool CanRead => true;
        public override bool CanSeek => _inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => _inner.Length;
        public override long Position { get => _inner.Position; set => _inner.Position = value; }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            int read = _inner.Read(buffer, offset, count);
            if (read > 0) Interlocked.Add(ref _counters.DiskRead, read);
            return read;
        }

        public override int Read(Span<byte> buffer)
        {
            int read = _inner.Read(buffer);
            if (read > 0) Interlocked.Add(ref _counters.DiskRead, read);
            return read;
        }

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            int read = await _inner.ReadAsync(buffer.AsMemory(offset, count), cancellationToken).ConfigureAwait(false);
            if (read > 0) Interlocked.Add(ref _counters.DiskRead, read);
            return read;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int read = await _inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read > 0) Interlocked.Add(ref _counters.DiskRead, read);
            return read;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _inner.Dispose();
            base.Dispose(disposing);
        }

        public override ValueTask DisposeAsync() => _inner.DisposeAsync();
    }
}
