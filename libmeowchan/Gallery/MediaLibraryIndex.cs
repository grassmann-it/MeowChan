using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Gallery;

/// <summary>Whether a media occurrence has a locally saved file.</summary>
internal enum MediaLibraryPresence { Present, Missing }

/// <summary>
/// One media occurrence for the archive-wide media page: a captured attachment of a post, or a saved
/// file not assigned to any post. Derived data only; it carries no tags, favorites or ratings and is
/// never authority for writing, deleting or verifying anything. <see cref="LocalSlot"/> is the manifest's requested
/// file name when the gallery build found this entry locally taggable (a loose view of a file with no bound view),
/// otherwise null; it lets the one tag resolver name the local occurrence locator without reopening the manifest.
/// </summary>
internal sealed record MediaLibraryEntry(
    ResourceId Thread, string ThreadTitle, long ThreadRevision,
    DateTimeOffset FirstSeenAt, DateTimeOffset? LastCapturedAt,
    string? PostId, long? PostOrdinal, DateTimeOffset? PostedAt, int? Position, string? AttachmentRevisionKey,
    string? Directory, string? AssetId, string? Sha256, long? Length,
    string? MediaId, string Variant, string? Name, SavedMediaKind Kind,
    MediaLibraryPresence Presence, bool Unassigned, bool Historical, string? LocalSlot = null)
{
    /// <summary>
    /// The Danbooru post id when this is a downloaded provider medium (see <see cref="BooruMediaIdentity"/>), else null.
    /// Additive projection field: such an entry has no chan post, no bound version and no local tag slot, and carries no
    /// provider claims itself; the claims are read from the Booru catalog when a view needs them.
    /// </summary>
    internal string? BooruPostId { get; init; }

    internal BooruPostKey? BooruIdentity =>
        BooruPostId is { } postId && BooruMediaIdentity.TryGetPostKey(Thread, out BooruPostKey identity)
            && identity.PostId == postId ? identity : null;

    /// <summary>
    /// The import item id (32 hex digits) when this is a manually imported file (see <see cref="Import.ManualImportIdentity"/>),
    /// else null. Additive projection field: such an entry has no chan post and no bound version; it is a loose file whose
    /// <see cref="LocalSlot"/> names its tag locator, and its batch is the borrowed thread identity.
    /// </summary>
    internal string? ImportItemId { get; init; }

    /// <summary>
    /// The item id (32 hex digits) when this is a file of a read-only folder source (see <see cref="FolderSources.FolderSourceIdentity"/>),
    /// else null. Additive projection field: such an entry is a loose file in its virtual media folder; until its bytes are hashed
    /// it is present without <see cref="Sha256"/> (shown, never written to). Never saved in the index cache: the shadow catalog
    /// is cheap to project again.
    /// </summary>
    internal string? FolderItemId { get; init; }

    // Managed images are filtered by their metadata and opened in the managed store's viewer.
    internal Guid? ManagedImageId { get; init; }
    internal bool IsDifferentSavedVersion { get; init; }
    internal bool HasSavedVersionChoices { get; init; }
    // A source claim for sizing the stage before opening the original.
    internal double? DisplayAspect { get; init; }
    internal static double? AspectOf(int? width, int? height) =>
        width is > 0 && height is > 0 ? (double)width.Value / height.Value : null;

    /// <summary>True for an entry that comes from a local catalog (Danbooru, manual import, folder source) instead of an archived thread.</summary>
    internal bool IsCatalogMedium => BooruPostId != null || ImportItemId != null || FolderItemId != null;

    // The catalog projections carry their origin through cache reads. Other entries come from
    // archived imageboard threads, including unassigned downloads and imported thread archives.
    internal MediaSourceKind SourceKind => BooruPostId != null ? MediaSourceKind.Booru
        : ImportItemId != null || FolderItemId != null || ManagedImageId != null ? MediaSourceKind.Local : MediaSourceKind.Imageboard;

    /// <summary>True when this occurrence is a clearly marked preview-only fallback thumbnail, never an original.</summary>
    internal bool IsPreviewOnly => ArchivePreviewMedia.IsPreviewVariant(Variant);
}

/// <summary>What one thread's entries were derived from; equal state means the entries can be reused.</summary>
internal sealed record MediaLibraryThreadState(ResourceId Thread, long Revision,
    IReadOnlyList<MediaLibraryManifestState> Manifests, bool Complete);

/// <summary>A media directory and the manifest generation it had when read (null: missing or unreadable).</summary>
internal sealed record MediaLibraryManifestState(string Directory, string? Generation)
{
    /// <summary>
    /// The identity of the manifest file whose bytes had <see cref="Generation"/> (see <see cref="MediaManifestRead"/>), or
    /// null when it could not be pinned. A later build that sees the same identity knows the generation without reading
    /// and hashing the manifest again. Part of the value: equal states also agree about what can be skipped.
    /// </summary>
    internal RegularProfileFileIdentity? Identity { get; init; }
}

internal sealed record MediaLibraryProgress(int ThreadsDone, int ThreadsTotal, int Reused);

/// <summary>An immutable, complete or partial index over all archived threads.</summary>
internal sealed class MediaLibrarySnapshot
{
    internal MediaLibrarySnapshot(IEnumerable<MediaLibraryEntry> entries, IEnumerable<MediaLibraryThreadState> threads,
        IEnumerable<string> warnings, bool complete, IEnumerable<MediaLibraryManifestState>? providerManifests = null,
        IReadOnlyList<ArchiveThreadSummary>? archiveThreads = null)
        : this(Array.AsReadOnly(entries.ToArray()), Array.AsReadOnly(threads.ToArray()), Array.AsReadOnly(warnings.ToArray()),
            complete, Array.AsReadOnly(providerManifests?.ToArray() ?? Array.Empty<MediaLibraryManifestState>()),
            archiveThreads ?? Array.Empty<ArchiveThreadSummary>())
    {
    }

    internal static MediaLibrarySnapshot FromSharedEntries(IReadOnlyList<MediaLibraryEntry> entries,
        IReadOnlyList<MediaLibraryThreadState> threads, IReadOnlyList<string> warnings, bool complete,
        IReadOnlyList<MediaLibraryManifestState> providerManifests, IReadOnlyList<ArchiveThreadSummary> archiveThreads) =>
        new(entries, threads, warnings, complete, providerManifests, archiveThreads);

    private MediaLibrarySnapshot(IReadOnlyList<MediaLibraryEntry> entries, IReadOnlyList<MediaLibraryThreadState> threads,
        IReadOnlyList<string> warnings, bool complete, IReadOnlyList<MediaLibraryManifestState> providerManifests,
        IReadOnlyList<ArchiveThreadSummary> archiveThreads)
    {
        Entries = entries;
        Threads = threads;
        Warnings = warnings;
        Complete = complete;
        ProviderManifests = providerManifests;
        ArchiveThreads = archiveThreads;
    }

    internal static MediaLibrarySnapshot Empty { get; } = new(Array.Empty<MediaLibraryEntry>(),
        Array.Empty<MediaLibraryThreadState>(), Array.Empty<string>(), true);

    internal IReadOnlyList<MediaLibraryEntry> Entries { get; }
    internal IReadOnlyList<MediaLibraryThreadState> Threads { get; }
    internal IReadOnlyList<ArchiveThreadSummary> ArchiveThreads { get; }
    /// <summary>Per-thread problems. A thread with a problem keeps whatever could be read and is marked incomplete.</summary>
    internal IReadOnlyList<string> Warnings { get; }
    /// <summary>False when the build was cancelled or a thread could not be read completely.</summary>
    internal bool Complete { get; }
    /// <summary>
    /// The manifests the downloaded provider entries and the manually imported batches were derived from (one per media
    /// folder, with identity, stored in the same list), so the next build can keep an entry whose manifest file did not change. Not shown anywhere; empty when unknown.
    /// </summary>
    internal IReadOnlyList<MediaLibraryManifestState> ProviderManifests { get; }

    /// <summary>
    /// Whether two indexes hold the same entries in the same order and the same derivation states (warnings are not
    /// persisted and do not count). Decides whether the cache file needs to be written again.
    /// </summary>
    internal static bool SameContent(MediaLibrarySnapshot? left, MediaLibrarySnapshot? right)
    {
        if (ReferenceEquals(left, right)) return true;
        if (left == null || right == null || left.Entries.Count != right.Entries.Count || left.Threads.Count != right.Threads.Count
            || left.ProviderManifests.Count != right.ProviderManifests.Count) return false;
        if (!ReferenceEquals(left.Entries, right.Entries))
        {
            using var a = left.Entries.GetEnumerator();
            using var b = right.Entries.GetEnumerator();
            while (a.MoveNext() && b.MoveNext())
                if (!ReferenceEquals(a.Current, b.Current) && a.Current != b.Current) return false;
        }
        for (int index = 0; index < left.Threads.Count; index++)
            if (!SameState(left.Threads[index], right.Threads[index])) return false;
        return SameManifests(left.ProviderManifests, right.ProviderManifests);
    }

    private static bool SameState(MediaLibraryThreadState left, MediaLibraryThreadState right) =>
        ReferenceEquals(left, right) || left.Thread == right.Thread && left.Revision == right.Revision && left.Complete == right.Complete
            && SameManifests(left.Manifests, right.Manifests);

    private static bool SameManifests(IReadOnlyList<MediaLibraryManifestState> left, IReadOnlyList<MediaLibraryManifestState> right)
    {
        if (ReferenceEquals(left, right)) return true;
        if (left.Count != right.Count) return false;
        for (int index = 0; index < left.Count; index++)
            if (left[index] != right[index]) return false;
        return true;
    }
}

/// <summary>
/// Builds the media index from the catalog and the per-thread media manifests, read-only. A thread is
/// reused from the previous index when its catalog revision, its media directories and every manifest
/// generation are unchanged. Otherwise it is read again through the same selection the gallery uses,
/// so the page and the gallery agree about what a thread contains.
/// </summary>
internal static class MediaLibraryIndexBuilder
{
    // A real manifest generation is a hex digest. Unknown or unreadable inputs still have a null generation.
    private const string MissingManifest = "missing";
    private const int FirstTileBatchSize = 64;
    /// <summary>
    /// Builds with a plain manifest opener: every manifest is read and hashed, as the builder always did; no file
    /// identity is recorded or used.
    /// </summary>
    internal static Task<MediaLibrarySnapshot> BuildAsync(
        Func<CancellationToken, Task<ArchiveReader>> openReader,
        Func<string, CancellationToken, Task<MediaAssetSnapshot>> openManifest,
        MediaLibrarySnapshot? previous = null, IProgress<MediaLibraryProgress>? progress = null,
        CancellationToken cancellationToken = default, Func<BooruCatalogSnapshot?>? readBooruCatalog = null,
        Func<Import.ManualImportCatalogSnapshot?>? readImportCatalog = null, Func<FolderSources.FolderSourceCatalogSnapshot?>? readFolderSources = null)
    {
        ArgumentNullException.ThrowIfNull(openManifest);
        return BuildAsync(openReader, new MediaManifestCache(openManifest, identity: false), previous, progress, cancellationToken, readBooruCatalog,
            readImportCatalog, readFolderSources);
    }

    /// <summary>
    /// Builds through <paramref name="manifests"/>. When it pins manifest file identities, a thread whose catalog revision,
    /// media folders and every manifest file identity equal the previous complete state is reused without opening any
    /// manifest; the result is the same as reading them, because equal identity means equal bytes and so equal generation.
    /// </summary>
    internal static async Task<MediaLibrarySnapshot> BuildAsync(
        Func<CancellationToken, Task<ArchiveReader>> openReader,
        MediaManifestCache manifests,
        MediaLibrarySnapshot? previous = null, IProgress<MediaLibraryProgress>? progress = null,
        CancellationToken cancellationToken = default, Func<BooruCatalogSnapshot?>? readBooruCatalog = null,
        Func<Import.ManualImportCatalogSnapshot?>? readImportCatalog = null, Func<FolderSources.FolderSourceCatalogSnapshot?>? readFolderSources = null,
        Func<ResourceId, bool>? mayRead = null, Func<MediaLibrarySnapshot, Task>? publishFirstTiles = null,
        MediaLibrarySnapshot? archiveIndex = null)
    {
        if (previous == null && archiveIndex == null && publishFirstTiles is { } publish)
        {
            // Read the newest few threads before collecting all catalog pages. The full pass checks
            // these threads against the current catalog and may reuse their finished projections.
            const int firstThreadLimit = 4;
            bool published = false;
            MediaLibrarySnapshot? firstThreads = null;
            try
            {
                firstThreads = await BuildCoreAsync(openReader, manifests, null, null, cancellationToken, null, null, null,
                    mayRead, null, null, 0, null, PublishAsync, firstThreadLimit: firstThreadLimit).ConfigureAwait(false);
            }
            catch (FileNotFoundException) when (readBooruCatalog != null || readImportCatalog != null || readFolderSources != null)
            {
                // The normal pass can still find local sources in a profile without an archive.
            }
            if (published)
            {
                previous = firstThreads;
                publishFirstTiles = null;
            }

            async Task PublishAsync(MediaLibrarySnapshot first)
            {
                await publish(first).ConfigureAwait(false);
                published = true;
            }
        }
        return await BuildCoreAsync(openReader, manifests, previous, progress, cancellationToken, readBooruCatalog, readImportCatalog,
            readFolderSources, mayRead, null, null, 0, null, publishFirstTiles, archiveIndex).ConfigureAwait(false);
    }

    /// <summary>Feeds derived occurrences and manifest fences to a bounded consumer as each catalog page is read.</summary>
    internal static async Task<bool> ProjectAsync(Func<CancellationToken, Task<ArchiveReader>> openReader,
        MediaManifestCache manifests, CancellationToken token, Func<BooruCatalogSnapshot?> readBooruCatalog,
        Func<Import.ManualImportCatalogSnapshot?> readImportCatalog, Func<FolderSources.FolderSourceCatalogSnapshot?> readFolderSources,
        Func<ResourceId, bool> mayRead, Action<MediaLibraryEntry> emitEntry, Action<MediaLibraryManifestState> emitManifest,
        int batchSize, Func<CancellationToken, Task>? beforePage)
    {
        var result = await BuildCoreAsync(openReader, manifests, null, null, token, readBooruCatalog, readImportCatalog,
            readFolderSources, mayRead, emitEntry, emitManifest, batchSize, beforePage, null).ConfigureAwait(false);
        return result.Complete;
    }

    private static async Task<MediaLibrarySnapshot> BuildCoreAsync(
        Func<CancellationToken, Task<ArchiveReader>> openReader, MediaManifestCache manifests,
        MediaLibrarySnapshot? previous, IProgress<MediaLibraryProgress>? progress, CancellationToken cancellationToken,
        Func<BooruCatalogSnapshot?>? readBooruCatalog, Func<Import.ManualImportCatalogSnapshot?>? readImportCatalog,
        Func<FolderSources.FolderSourceCatalogSnapshot?>? readFolderSources, Func<ResourceId, bool>? mayRead,
        Action<MediaLibraryEntry>? emitEntry, Action<MediaLibraryManifestState>? emitManifest, int batchSize,
        Func<CancellationToken, Task>? beforePage, Func<MediaLibrarySnapshot, Task>? publishFirstTiles,
        MediaLibrarySnapshot? archiveIndex = null, int firstThreadLimit = 0)
    {
        ArgumentNullException.ThrowIfNull(openReader);
        ArgumentNullException.ThrowIfNull(manifests);
        Dictionary<ResourceId, MediaLibraryThreadState> priorStates = (archiveIndex == null ? previous : null)?.Threads
            .Where(state => state.Complete).ToDictionary(state => state.Thread) ?? new();
        Dictionary<ResourceId, ArchiveThreadSummary>? priorSummaries = archiveIndex == null
            ? previous?.ArchiveThreads.ToDictionary(summary => summary.Id) : null;
        ILookup<ResourceId, MediaLibraryEntry> priorEntries = ((archiveIndex == null ? previous : null)?.Entries ?? Array.Empty<MediaLibraryEntry>())
            .ToLookup(entry => entry.Thread);

        List<MediaLibraryEntry> entries = new();
        List<MediaLibraryThreadState> states = new();
        List<string> warnings = archiveIndex?.Warnings.ToList() ?? new();
        List<ArchiveThreadSummary> summaries = new();
        bool complete = archiveIndex?.Complete ?? true, foundMedia = false;
        void AddEntry(MediaLibraryEntry entry)
        {
            if (emitEntry == null) entries.Add(entry);
            else emitEntry(entry);
            foundMedia = true;
        }
        void Warn(string warning)
        {
            if (emitEntry == null) warnings.Add(warning);
        }
        // A profile whose archive catalog does not exist yet can still hold downloaded provider media (Danbooru does not
        // create archived threads), so a missing catalog only counts when there is nothing else to show.
        ArchiveReader? reader = null;
        FileNotFoundException? noArchive = null;
        try { if (archiveIndex == null) reader = await openReader(cancellationToken).ConfigureAwait(false); }
        catch (FileNotFoundException error) when (readBooruCatalog != null || readImportCatalog != null || readFolderSources != null) { noArchive = error; }
        await using ArchiveReader? readerGuard = reader;
        List<(ArchiveThreadSummary Summary, IReadOnlyList<string>? Directories)> threads = new();
        if (reader != null && emitEntry == null)
        {
            if (firstThreadLimit == 0) threads = await ReadThreadListAsync(reader, cancellationToken).ConfigureAwait(false);
            else
            {
                MediaIndexPage page = await reader.ReadFirstMediaIndexPageAsync(firstThreadLimit, cancellationToken).ConfigureAwait(false);
                for (int i = 0; i < page.Items.Count; i++) threads.Add((page.Items[i], page.Directories?[i]));
            }
        }
        var threadPages = emitEntry != null && reader != null
            ? StreamThreadsAsync(reader, beforePage, cancellationToken)
            : EnumerateThreads(threads);

        int firstPresent = 0;
        int done = 0, reused = 0;
        progress?.Report(new(0, threads.Count, 0));
        await foreach (var (summary, pageDirectories) in threadPages.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (mayRead?.Invoke(summary.Id) == false) continue;
            if (emitEntry == null) summaries.Add(summary);
            try
            {
                IReadOnlyList<string> directories = pageDirectories ?? (await reader!.GetMediaDirectoriesAsync(summary.Id, cancellationToken)
                    .ConfigureAwait(false)).Distinct(StringComparer.Ordinal).ToArray();
                priorStates.TryGetValue(summary.Id, out MediaLibraryThreadState? prior);
                if (priorSummaries?.TryGetValue(summary.Id, out var savedSummary) == true && savedSummary != summary)
                    prior = null;
                if (prior != null && prior.Revision == summary.Revision && Unchanged(prior, directories, manifests, cancellationToken))
                {
                    // Same catalog revision, same folders, every manifest file untouched since it was read: nothing to open.
                    entries.AddRange(priorEntries[summary.Id]);
                    states.Add(prior);
                    reused++;
                    done++;
                    progress?.Report(new(done, threads.Count, reused));
                    continue;
                }
                var (state, threadManifests) = await ReadThreadManifestsAsync(summary, directories, manifests, Warn, cancellationToken,
                    preserveReservedGeneration: emitManifest != null).ConfigureAwait(false);
                if (state.Complete && prior != null && SameState(prior, state))
                {
                    entries.AddRange(priorEntries[summary.Id]);
                    reused++;
                }
                else
                {
                    // Posts without their text: the projection reads attachments and order only, never a post's HTML.
                    ArchivedThreadView? view = await reader!.ReadThreadMediaAsync(summary.Id, cancellationToken).ConfigureAwait(false);
                    if (view == null)
                    {
                        // Deleted since the page read.
                        if (emitEntry == null) summaries.RemoveAt(summaries.Count - 1);
                        done++;
                        progress?.Report(new(done, threads.Count, reused));
                        continue;
                    }
                    if (view.Summary != summary || !view.MediaDirectories.SequenceEqual(directories, StringComparer.Ordinal))
                    {
                        // A concurrent capture or replacement invalidated the page. Retry this thread on the next build.
                        state = state with { Complete = false };
                    }
                    else if (emitEntry == null)
                    {
                        foreach (MediaLibraryEntry entry in EntriesOf(view, threadManifests, cancellationToken))
                        {
                            entries.Add(entry);
                            if (publishFirstTiles != null && entry.Presence == MediaLibraryPresence.Present
                                && !BooruMediaIdentity.IsProviderNamespace(entry.Thread) && ++firstPresent == FirstTileBatchSize)
                            {
                                // The initial viewport can render while the remaining threads are checked.
                                // A partial snapshot is never a cache or an input to a subsequent refresh.
                                MediaLibraryEntry[] first = entries.Where(item => !BooruMediaIdentity.IsProviderNamespace(item.Thread))
                                    .TakeLast(FirstTileBatchSize * 2).ToArray();
                                await publishFirstTiles(new MediaLibrarySnapshot(first, states.Append(state), [], complete: false)).ConfigureAwait(false);
                                publishFirstTiles = null;
                            }
                        }
                    }
                    else
                    {
                        // Only present gallery occurrences are relevant. Use the same
                        // post bindings, loose-file ordering and local tagging rules.
                        foreach (var entry in GallerySelection.BuildCancellable(view, threadManifests,
                            allSavedVersions: false, includeOtherMedia: true, cancellationToken, displaySavedVersions: true).Entries)
                            AddEntry(EntryOf(summary, entry));
                    }
                }
                if (!state.Complete) complete = false;
                if (emitManifest == null) states.Add(state);
                else foreach (var manifest in state.Manifests) emitManifest(manifest);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
                || emitEntry == null && error is Microsoft.Data.Sqlite.SqliteException)
            {
                complete = false;
                Warn(Describe(summary.Id) + ": thread could not be read.");
            }
            done++;
            progress?.Report(new(done, threads.Count, reused));
        }
        // Downloaded provider posts are always derived again from the local catalog (cheap, no thread revision to reuse).
        // An unreadable catalog keeps what the previous index showed instead of making the local media vanish.
        IReadOnlyList<MediaLibraryManifestState> providerManifests = Array.Empty<MediaLibraryManifestState>();
        if (readBooruCatalog != null)
        {
            BooruCatalogSnapshot? booru = null;
            try { booru = readBooruCatalog(); }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ObjectDisposedException) { }
            if (booru == null)
            {
                if (mayRead == null)
                    entries.AddRange((previous?.Entries ?? Array.Empty<MediaLibraryEntry>()).Where(entry => entry.BooruPostId != null && manifests.MayReuseDirectory(entry.Directory)));
                providerManifests = previous?.ProviderManifests ?? providerManifests;
                complete = false;
                Warn("Danbooru: the local catalog could not be read.");
            }
            else
            {
                BooruMediaProjection.Result projected = await BooruMediaProjection.EntriesAsync(booru, manifests, previous, cancellationToken, mayRead,
                    emitEntry != null ? AddEntry : null, emitManifest, batchSize, beforePage).ConfigureAwait(false);
                entries.AddRange(projected.Entries);
                providerManifests = projected.Manifests;
                int unreadable = projected.Unreadable;
                if (unreadable > 0) { complete = false; Warn("Danbooru: " + unreadable + " media folder(s) could not be read."); }
            }
        }
        // Imported files are derived again from the import catalog each time, like Danbooru media; an unreadable catalog
        // keeps the imports the previous index showed (the index is then incomplete).
        if (readImportCatalog != null)
        {
            Import.ManualImportCatalogSnapshot? imports = null;
            try { imports = readImportCatalog(); }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ObjectDisposedException
                or Import.ManualImportException) { }
            if (imports == null)
            {
                if (mayRead == null)
                    entries.AddRange((previous?.Entries ?? Array.Empty<MediaLibraryEntry>()).Where(entry => entry.ImportItemId != null && manifests.MayReuseDirectory(entry.Directory)));
                complete = false;
                Warn("Imports: the import catalog could not be read.");
            }
            else
            {
                ManualImportMediaProjection.Result imported = await ManualImportMediaProjection.EntriesAsync(imports, manifests, previous, cancellationToken,
                    emitEntry != null ? AddEntry : null, emitManifest, batchSize, beforePage).ConfigureAwait(false);
                entries.AddRange(imported.Entries);
                // The manifest states of the batches ride along with the provider manifests (the same list in the cache file);
                // a folder is named once, so a state kept from the previous index never doubles one that was just read.
                HashSet<string> importFolders = imported.Manifests.Select(state => state.Directory).ToHashSet(StringComparer.Ordinal);
                providerManifests = providerManifests.Where(state => !importFolders.Contains(state.Directory)).Concat(imported.Manifests).ToArray();
                if (imported.Unreadable > 0) { complete = false; Warn("Imports: " + imported.Unreadable + " media folder(s) could not be read."); }
            }
        }
        // Folder source files are projected again from the shadow catalog each time (no file is opened); an unreadable catalog
        // keeps the folder files the previous index showed (the index is then incomplete).
        if (readFolderSources != null)
        {
            FolderSources.FolderSourceCatalogSnapshot? folders = null;
            try { folders = readFolderSources(); }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ObjectDisposedException
                or Microsoft.Data.Sqlite.SqliteException) { }
            if (folders == null)
            {
                // Only the matching real leaf could refer to a parked file. The shadow catalog
                // is required to prove which physical directory owns a virtual folder item.
                var reservations = manifests.Reservations;
                if (mayRead == null)
                    entries.AddRange((previous?.Entries ?? Array.Empty<MediaLibraryEntry>()).Where(entry => entry.FolderItemId != null
                        && (reservations == null || reservations.IsEmpty || entry.Name is { } name && !reservations.ContainsName(name))));
                complete = false;
                Warn(FolderCatalogWarning);
            }
            else
            {
                int projected = 0;
                foreach (var entry in FolderSourceProjection.StreamEntries(folders, cancellationToken, manifests.Reservations))
                {
                    if (beforePage != null && batchSize > 0 && projected++ % batchSize == 0)
                        await beforePage(cancellationToken).ConfigureAwait(false);
                    AddEntry(entry);
                }
            }
        }
        if (noArchive != null && entries.Count == 0 && !foundMedia) throw noArchive;
        if (archiveIndex != null)
        {
            IReadOnlyList<MediaLibraryEntry> combined = entries.Count == 0 ? archiveIndex.Entries
                : new SegmentedMediaEntries([archiveIndex.Entries, entries.AsReadOnly()]);
            return MediaLibrarySnapshot.FromSharedEntries(combined, archiveIndex.Threads, warnings.AsReadOnly(),
                complete, Array.AsReadOnly(providerManifests.ToArray()), archiveIndex.ArchiveThreads);
        }
        return new MediaLibrarySnapshot(entries, states, warnings, complete, providerManifests, summaries.AsReadOnly());
    }

    internal static async Task<(MediaLibraryThreadState State, IReadOnlyList<MediaAssetSnapshot> Manifests)> ReadThreadManifestsAsync(
        ArchiveThreadSummary summary, IReadOnlyList<string> directories, MediaManifestCache manifests,
        Action<string> warn, CancellationToken token, bool preserveReservedGeneration = false)
    {
        List<MediaAssetSnapshot> snapshots = new(directories.Count);
        List<MediaLibraryManifestState> states = new(directories.Count);
        bool complete = true;
        foreach (string directory in directories)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                MediaManifestRead read = await manifests.ReadAsync(directory, token).ConfigureAwait(false);
                MediaAssetSnapshot manifest = read.Snapshot;
                snapshots.Add(manifest);
                string? generation = !preserveReservedGeneration && manifest.HasReservedAssets ? null : manifest.Generation;
                if (manifest.Status == MediaManifestStatus.Missing && manifests.AreManifestsMissing(directory))
                    generation = MissingManifest;
                states.Add(new(directory, generation) { Identity = preserveReservedGeneration ? read.FileIdentity : read.Identity });
                if (manifest.Status == MediaManifestStatus.Corrupt)
                {
                    complete = false;
                    warn(Describe(summary.Id) + ": media manifest is damaged.");
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                states.Add(new(directory, null));
                complete = false;
                warn(Describe(summary.Id) + ": media folder could not be read.");
            }
        }
        return (new(summary.Id, summary.Revision, states.AsReadOnly(), complete), snapshots);
    }

    private static async IAsyncEnumerable<(ArchiveThreadSummary, IReadOnlyList<string>?)> EnumerateThreads(
        List<(ArchiveThreadSummary, IReadOnlyList<string>?)> threads,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token = default)
    {
        await Task.CompletedTask.ConfigureAwait(false);
        foreach (var thread in threads)
        {
            token.ThrowIfCancellationRequested();
            yield return thread;
        }
    }

    // The consumer checks the archive input identities before publishing. A changed
    // catalog is retried in a new revision, so no catch-up list or visited set is needed.
    private static async IAsyncEnumerable<(ArchiveThreadSummary, IReadOnlyList<string>?)> StreamThreadsAsync(
        ArchiveReader reader, Func<CancellationToken, Task>? beforePage,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
    {
        ArchiveThreadCursor? cursor = null;
        while (true)
        {
            if (beforePage != null) await beforePage(token).ConfigureAwait(false);
            MediaIndexPage page = await reader.ReadMediaIndexPageAsync(cursor, null, token).ConfigureAwait(false);
            for (int i = 0; i < page.Items.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                yield return (page.Items[i], page.Directories?[i]);
            }
            if (page.Items.Count < ArchiveReader.MediaIndexPageSize) yield break;
            cursor = page.Cursors[^1];
        }
    }

    /// <summary>
    /// Every thread of the catalog in capture order, by keyset pages (each page its own short read). The order key of the first row is
    /// the cutoff ("Stichtag"): a thread captured while the pages are read moves above the cursor and would be missed, but its key is
    /// then later than the cutoff, so one more pass over the threads newer than the cutoff picks it up. Such a thread is listed once,
    /// with its newest summary, in front (where the capture order puts it); a thread deleted meanwhile is skipped when it is read.
    /// </summary>
    internal static Task<List<(ArchiveThreadSummary Summary, IReadOnlyList<string>? Directories)>> ReadThreadListAsync(
        ArchiveReader reader, CancellationToken cancellationToken) => ReadThreadListAsync(reader.ReadMediaIndexPageAsync, cancellationToken);

    /// <summary>The same over any page source; a test can change the catalog between two pages.</summary>
    internal static async Task<List<(ArchiveThreadSummary Summary, IReadOnlyList<string>? Directories)>> ReadThreadListAsync(
        Func<ArchiveThreadCursor?, string?, CancellationToken, Task<MediaIndexPage>> readPage, CancellationToken cancellationToken)
    {
        List<(ArchiveThreadSummary Summary, IReadOnlyList<string>? Directories)> threads = new();
        string? cutoff = null;
        ArchiveThreadCursor? cursor = null;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            MediaIndexPage page = await readPage(cursor, null, cancellationToken).ConfigureAwait(false);
            for (int index = 0; index < page.Items.Count; index++) threads.Add((page.Items[index], page.Directories?[index]));
            if (page.Items.Count == 0) break;
            cutoff ??= page.Cursors[0].OrderKey;
            cursor = page.Cursors[^1];
            if (page.Items.Count < ArchiveReader.MediaIndexPageSize) break;
        }
        if (cutoff == null) return threads;
        List<(ArchiveThreadSummary Summary, IReadOnlyList<string>? Directories)> newer = new();
        cursor = null;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            MediaIndexPage page = await readPage(cursor, cutoff, cancellationToken).ConfigureAwait(false);
            for (int index = 0; index < page.Items.Count; index++) newer.Add((page.Items[index], page.Directories?[index]));
            if (page.Items.Count < ArchiveReader.MediaIndexPageSize) break;
            cursor = page.Cursors[^1];
        }
        if (newer.Count == 0) return threads;
        HashSet<ResourceId> moved = newer.Select(thread => thread.Summary.Id).ToHashSet();
        newer.AddRange(threads.Where(thread => !moved.Contains(thread.Summary.Id)));
        return newer;
    }

    /// <summary>The warning of a build that could not read the folder source catalog (and kept the folder files it showed before).</summary>
    internal const string FolderCatalogWarning = "Folders: the folder source catalog could not be read.";

    /// <summary>
    /// <paramref name="previous"/> with its folder source files replaced by <paramref name="folderEntries"/> (P-061): what a full build
    /// gives when only the shadow catalog changed, because a build appends the folder files after everything else and derives them
    /// from the catalog alone. Threads, provider manifests, warnings and completeness stay those of <paramref name="previous"/>. The
    /// same instance when the folder files are the same entries. Null when the previous index kept stale folder files (its catalog
    /// could not be read): only a full build may replace those.
    /// </summary>
    internal static MediaLibrarySnapshot? WithFolderSources(MediaLibrarySnapshot previous, IReadOnlyList<MediaLibraryEntry> folderEntries)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(folderEntries);
        if (previous.Warnings.Contains(FolderCatalogWarning)) return null;
        int first = previous.Entries.Count;
        while (first > 0 && previous.Entries[first - 1].FolderItemId != null) first--;
        // Folder files only ever stand at the end; anything else is not an index this patch understands.
        for (int index = 0; index < first; index++) if (previous.Entries[index].FolderItemId != null) return null;
        bool same = previous.Entries.Count - first == folderEntries.Count;
        for (int index = 0; same && index < folderEntries.Count; index++) same = ReferenceEquals(previous.Entries[first + index], folderEntries[index]);
        if (same) return previous;
        MediaLibraryEntry[] entries = new MediaLibraryEntry[first + folderEntries.Count];
        for (int index = 0; index < first; index++) entries[index] = previous.Entries[index];
        for (int index = 0; index < folderEntries.Count; index++) entries[first + index] = folderEntries[index];
        return MediaLibrarySnapshot.FromSharedEntries(Array.AsReadOnly(entries), previous.Threads, previous.Warnings,
            previous.Complete, previous.ProviderManifests, Array.Empty<ArchiveThreadSummary>());
    }

    // Reuse by generation: the identity is bookkeeping about how the generation was learned, not part of what was read.
    internal static bool SameState(MediaLibraryThreadState prior, MediaLibraryThreadState current) =>
        prior.Revision == current.Revision && prior.Manifests.Count == current.Manifests.Count
        && prior.Manifests.Zip(current.Manifests).All(pair => pair.First.Directory == pair.Second.Directory
            && pair.First.Generation == pair.Second.Generation && pair.First.Generation != null);

    // True only when every folder is the same as before, in the same order, and each manifest file still has the identity
    // it had while the recorded generation was read. Anything unknown (no identity, a custom opener) means "read it".
    private static bool Unchanged(MediaLibraryThreadState prior, IReadOnlyList<string>? directories, MediaManifestCache manifests,
        CancellationToken cancellationToken)
    {
        if (!manifests.UsesIdentity || directories != null && prior.Manifests.Count != directories.Count) return false;
        for (int index = 0; index < prior.Manifests.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            MediaLibraryManifestState state = prior.Manifests[index];
            if (state.Generation == null || directories != null && !string.Equals(state.Directory, directories[index], StringComparison.Ordinal))
                return false;
            if (state.Generation == MissingManifest)
            {
                if (!manifests.AreManifestsMissing(state.Directory)) return false;
            }
            else if (state.Identity is not { } identity || manifests.Probe(state.Directory) != identity) return false;
        }
        return true;
    }

    internal static bool ManifestsUnchanged(MediaLibraryThreadState prior, MediaManifestCache manifests, CancellationToken token) =>
        prior.Complete && Unchanged(prior, null, manifests, token);

    internal static string Describe(ResourceId id) => id.Source + " /" + id.Board + "/ " + id.Thread;

    /// <summary>
    /// The index entry of one gallery occurrence of a saved file. The thread's own media tab uses it to hand its selection to the
    /// same tag dialog and export plan as the media page, so both describe an occurrence with exactly the same facts.
    /// </summary>
    internal static MediaLibraryEntry EntryOf(ArchiveThreadSummary summary, GalleryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(summary);
        ArgumentNullException.ThrowIfNull(entry);
        CapturedPost? post = entry.Post;
        return new MediaLibraryEntry(summary.Id, summary.Title, summary.Revision, summary.FirstSeenAt, summary.LastCapturedAt,
            post?.PostId, post?.Ordinal, post?.PostedAt, entry.Attachment?.Position, entry.AttachmentResolution?.Binding?.Reference.RevisionKey,
            entry.Manifest.Directory, entry.Asset.AssetId, entry.Asset.Sha256.ToLowerInvariant(), entry.Asset.Length,
            entry.Asset.MediaIdentifier, entry.Asset.Variant, entry.Asset.OriginalFileName ?? Path.GetFileName(entry.Asset.Path),
            entry.Kind, MediaLibraryPresence.Present, entry.Unassigned, entry.Historical,
            entry.LocalTagEligible ? entry.Asset.RequestedFileName : null)
        {
            IsDifferentSavedVersion = entry.IsDifferentSavedVersion,
            HasSavedVersionChoices = entry.AttachmentResolution?.SavedVersions is { Count: > 1 },
            DisplayAspect = ArchivePreviewMedia.IsPreviewVariant(entry.Asset.Variant) || entry.IsDifferentSavedVersion
                ? null : MediaLibraryEntry.AspectOf(entry.Attachment?.Width, entry.Attachment?.Height)
        };
    }

    /// <summary>
    /// The occurrences of one thread: every attachment the gallery would show (current versions, all
    /// media kinds), every saved file without a post, and every captured attachment without a saved file.
    /// </summary>
    internal static IEnumerable<MediaLibraryEntry> EntriesOf(ArchivedThreadView view, IReadOnlyList<MediaAssetSnapshot> manifests,
        CancellationToken cancellationToken = default)
    {
        ArchiveThreadSummary summary = view.Summary;
        GalleryThreadResult selected = GallerySelection.BuildCancellable(view, manifests, allSavedVersions: false,
            includeOtherMedia: true, cancellationToken, displaySavedVersions: true);
        Dictionary<string, CapturedPost> posts = new(StringComparer.Ordinal);
        for (int offset = 0; offset < view.PostCount; offset += 500)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (CapturedPost post in view.GetPosts(offset, 500)) posts[post.PostId] = post;
        }
        HashSet<(string Post, int Position)> found = new();
        foreach (GalleryEntry entry in selected.Entries)
        {
            CapturedPost? post = entry.Post;
            if (post != null && entry.Attachment != null) found.Add((post.PostId, entry.Attachment.Position));
            yield return EntryOf(summary, entry);
        }
        foreach (CapturedPost post in posts.Values.OrderBy(post => post.Ordinal).ThenBy(post => post.PostId, StringComparer.Ordinal))
            foreach (CapturedAttachment attachment in (post.Attachments ?? Array.Empty<CapturedAttachment>()).OrderBy(item => item.Position))
            {
                if (!ThreadMediaPositions.Includes(attachment) || found.Contains((post.PostId, attachment.Position))) continue;
                string? name = attachment.OriginalFileName;
                yield return new MediaLibraryEntry(summary.Id, summary.Title, summary.Revision, summary.FirstSeenAt, summary.LastCapturedAt,
                    post.PostId, post.Ordinal, post.PostedAt, attachment.Position, attachment.AttachmentRevisionKey,
                    null, null, null, null, attachment.MediaId, attachment.Variant, name,
                    SavedMediaTypes.Classify(name ?? attachment.Url ?? string.Empty), MediaLibraryPresence.Missing, false, false);
            }
    }
}
