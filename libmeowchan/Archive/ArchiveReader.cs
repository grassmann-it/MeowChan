using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Diagnostics;
using MeowChan.Persistence;
using MeowChan.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Win32.SafeHandles;
using SQLitePCL;

namespace MeowChan.Archive;

/// <summary>
/// Passive local catalog reader. It needs no provider, session, writer or network connection, and
/// never creates a database, acquires a profile lease, migrates a schema or repairs stored content.
/// </summary>
public sealed partial class ArchiveReader : IAsyncDisposable
{
    private int _disposed;
    private readonly object _readGate = new();
    private readonly HashSet<Task> _reads = new();
    private readonly ProfileDatabaseGate _databaseGate;
    private readonly long _databaseEpoch;

    internal IDisposable PinDatabase() => _databaseGate.Pin(_databaseEpoch);

    private ArchiveReader(string path, bool hasIndexedBacklinks, ProfileDatabaseGate gate, long epoch)
    {
        DatabasePath = path;
        _databaseGate = gate;
        _databaseEpoch = epoch;
        HasIndexedBacklinks = hasIndexedBacklinks;
    }
    public string DatabasePath { get; }
    internal string ProfileDirectory => Path.GetDirectoryName(DatabasePath)!;

    /// <summary>Reads the manifest of a media directory in this profile. Opening an original respects the profile's media trash.</summary>
    public Task<MediaAssetSnapshot> OpenMediaManifestAsync(string mediaDirectory, CancellationToken cancellationToken = default) =>
        AdmitRead(() => Task.Run(() => MediaAssetReader.OpenAsync(mediaDirectory, ProfileDirectory, cancellationToken, presentation: false),
            cancellationToken));

    internal bool HasIndexedBacklinks { get; }

    public static Task<ArchiveReader> OpenAsync(string profileDirectory, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileDirectory);
        string path = Path.Combine(Path.GetFullPath(profileDirectory), "archive.db");
        ProfileDatabaseGate gate = ProfileDatabaseGate.ForDatabase(path);
        long epoch = gate.Epoch;
        return Task.Run(() =>
        {
            using IDisposable pin = gate.Pin(epoch);
            cancellationToken.ThrowIfCancellationRequested();
            if (!File.Exists(path)) throw new FileNotFoundException("The profile has no archive catalog.", path);
            using SqliteConnection connection = ArchiveSql.OpenConnection(path, SqliteOpenMode.ReadOnly);
            using SqliteTransaction validation = connection.BeginTransaction(deferred: true);
            using ArchivePagerReads reads = new(connection, validation);
            ArchiveSql.ValidateSchema(connection, validation);
            bool hasIndexedBacklinks = ArchiveSql.GetPragma(connection, "user_version", validation) >= 2
                && ArchiveSql.HasCurrentQuoteIndex(connection, validation);
            validation.Commit();
            cancellationToken.ThrowIfCancellationRequested();
            return new ArchiveReader(path, hasIndexedBacklinks, gate, epoch);
        }, cancellationToken);
    }

    /// <summary>Count and rows come from one read transaction; each page is an immutable point-in-time result.</summary>
    public Task<ArchiveThreadPage> ListThreadsAsync(int offset = 0, int limit = 100, CancellationToken cancellationToken = default)
    {
        ArchiveValidation.ValidatePage(offset, limit);
        return ReadAsync((connection, transaction) => ArchiveSql.ReadPage(connection, transaction, offset, limit), cancellationToken);
    }

    /// <summary>Filters the local catalog in one read transaction; never opens media directories.</summary>
    public Task<ArchiveThreadPage> SearchThreadsAsync(ArchiveThreadQuery query, int offset = 0, int limit = 100,
        CancellationToken cancellationToken = default)
    {
        return SearchThreadsBySpecAsync(ArchiveSearchRequest.Create(ArchiveSearchSpec.FromLegacy(query)), offset, limit, cancellationToken);
    }

    /// <summary>Freezes the complete ordered matching identities in one local read transaction.</summary>
    public Task<IReadOnlyList<ResourceId>> SelectThreadIdsAsync(ArchiveThreadQuery query,
        CancellationToken cancellationToken = default)
        => SelectThreadIdsBySpecAsync(ArchiveSearchRequest.Create(ArchiveSearchSpec.FromLegacy(query)), cancellationToken);

    /// <summary>Freezes complete matching local thread metadata without accessing media directories.</summary>
    public Task<IReadOnlyList<ArchiveThreadSummary>> SelectThreadSummariesAsync(ArchiveThreadQuery query,
        CancellationToken cancellationToken = default)
        => SelectThreadSummariesBySpecAsync(ArchiveSearchRequest.Create(ArchiveSearchSpec.FromLegacy(query)), cancellationToken);

    /// <summary>Uses the request's frozen date window. WorkFilter is evaluated separately by the desktop.</summary>
    public Task<ArchiveThreadPage> SearchThreadsBySpecAsync(ArchiveSearchRequest request, int offset = 0, int limit = 100,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArchiveValidation.ValidatePage(offset, limit);
        if (request.TagMembership is { } tags)
            // Tag membership lives outside SQL: count and page come from one filtered snapshot.
            return ReadAsync((connection, transaction) => ArchiveThreadPage.FromRanked(
                ArchiveSql.SearchRankedSummaries(connection, transaction, request, cancellationToken)
                    .Where(item => tags.Matches(item.Summary.Id)).ToArray(), offset, limit, request.Spec.RanksByMatchTier), cancellationToken);
        return ReadAsync((connection, transaction) => ArchiveSql.SearchPage(connection, transaction, request, offset, limit, cancellationToken), cancellationToken);
    }

    /// <summary>Uses the same predicate as count and paging in one local read transaction.</summary>
    public Task<IReadOnlyList<ResourceId>> SelectThreadIdsBySpecAsync(ArchiveSearchRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.TagMembership is { } tags)
            return ReadAsync((connection, transaction) => (IReadOnlyList<ResourceId>)Array.AsReadOnly(
                ArchiveSql.SearchIds(connection, transaction, request, cancellationToken).Where(tags.Matches).ToArray()), cancellationToken);
        return ReadAsync((connection, transaction) => ArchiveSql.SearchIds(connection, transaction, request, cancellationToken), cancellationToken);
    }

    /// <summary>Freezes all matching metadata; the desktop applies its captured WorkFilter membership.</summary>
    public Task<IReadOnlyList<ArchiveThreadSummary>> SelectThreadSummariesBySpecAsync(ArchiveSearchRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.TagMembership is { } tags)
            return ReadAsync((connection, transaction) => (IReadOnlyList<ArchiveThreadSummary>)Array.AsReadOnly(
                ArchiveSql.SearchSummaries(connection, transaction, request, cancellationToken)
                    .Where(summary => tags.Matches(summary.Id)).ToArray()), cancellationToken);
        return ReadAsync((connection, transaction) => ArchiveSql.SearchSummaries(connection, transaction, request, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// Like <see cref="SelectThreadSummariesBySpecAsync"/>, with each match's tier when the request ranks by tier. For a
    /// consumer that filters the frozen result itself (the desktop's work filter) and still pages and groups by tier.
    /// </summary>
    internal Task<IReadOnlyList<ArchiveRankedThread>> SelectRankedThreadSummariesBySpecAsync(ArchiveSearchRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.TagMembership is { } tags)
            return ReadAsync((connection, transaction) => (IReadOnlyList<ArchiveRankedThread>)Array.AsReadOnly(
                ArchiveSql.SearchRankedSummaries(connection, transaction, request, cancellationToken)
                    .Where(item => tags.Matches(item.Summary.Id)).ToArray()), cancellationToken);
        return ReadAsync((connection, transaction) => ArchiveSql.SearchRankedSummaries(connection, transaction, request, cancellationToken), cancellationToken);
    }

    /// <summary>Captures posts and attachment metadata in one transaction; its pages never change afterward.</summary>
    public Task<ArchivedThreadView?> ReadThreadAsync(ResourceId id, CancellationToken cancellationToken = default)
    {
        ArchiveValidation.ValidateId(id);
        return ReadAsync((connection, transaction) => ArchiveSql.ReadThreadSnapshot(connection, transaction, id, cancellationToken), cancellationToken);
    }

    /// <summary>P-018: narrow, consistent watch-binding read (opening HTML, attachments, decisions); no reply HTML.</summary>
    internal Task<ArchiveWatchBinding?> ReadWatchBindingAsync(ResourceId id, CancellationToken cancellationToken = default)
    {
        ArchiveValidation.ValidateId(id);
        return ReadAsync((connection, transaction) => ArchiveSql.ReadWatchBinding(connection, transaction, id, cancellationToken), cancellationToken);
    }

    internal Task<ArchiveExportSnapshot?> ReadExportAsync(ResourceId id, CancellationToken cancellationToken, bool includeMedia = true)
    {
        ArchiveValidation.ValidateId(id);
        return ReadSingleExportAsync(id, includeMedia, cancellationToken);
    }

    private async Task<ArchiveExportSnapshot?> ReadSingleExportAsync(ResourceId id, bool includeMedia, CancellationToken token)
    {
        ArchiveExportSnapshot[] snapshots = await ReadExportsAsync((connection, transaction) =>
            ArchiveSql.ReadThreadSnapshot(connection, transaction, id, token) is { } view
                ? new[] { view } : Array.Empty<ArchivedThreadView>(),
            includeMedia, token).ConfigureAwait(false);
        return snapshots.Length == 0 ? null : snapshots[0];
    }

    internal Task<ArchiveExportSnapshot[]> ReadCollectionExportAsync(IReadOnlyList<ResourceId> members, bool includeMedia,
        CancellationToken token) => ReadExportsAsync((connection, transaction) => members
            .Select(id => ArchiveSql.ReadThreadSnapshot(connection, transaction, id, token)
                ?? throw new KeyNotFoundException("A selected thread is not in the local archive.")).ToArray(),
            includeMedia, token);

    // The catalog rows and the directory pins are read in one transaction; the manifests of the pinned directories are
    // then awaited after it (P53-PERF-3), so no thread blocks on a manifest while the read snapshot is open. The caller
    // owns the pinned handles and closes them when the proofs are done, also on failure and cancellation.
    private Task<ArchiveExportSnapshot[]> ReadExportsAsync(Func<SqliteConnection, SqliteTransaction, ArchivedThreadView[]> readViews,
        bool includeMedia, CancellationToken token) => AdmitRead(async () =>
    {
        using ExportDirectoryPins pins = new();
        ExportCandidate[] candidates = await Task.Run(() => ReadSnapshot(DatabasePath, (connection, transaction) =>
            ReadExportCandidates(connection, transaction, readViews(connection, transaction), includeMedia, pins, token), token, _databaseGate, _databaseEpoch), token)
            .ConfigureAwait(false);
        ArchiveExportSnapshot[] snapshots = new ArchiveExportSnapshot[candidates.Length];
        for (int i = 0; i < candidates.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            ExportCandidate candidate = candidates[i];
            var exclusive = new Dictionary<string, ArchiveExportManifestProof>(StringComparer.Ordinal);
            foreach (ExportDirectoryCheck check in candidate.Checks)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    MediaAssetSnapshot manifest = await MediaAssetReader.OpenInDirectoryAsync(check.Directory, check.Handle, token)
                        .ConfigureAwait(false);
                    if (manifest.Status == MediaManifestStatus.Available && manifest.Generation == check.Generation)
                        exclusive.TryAdd(check.Directory, new(check.Identity, check.Generation));
                }
                catch (Exception error) when (IsExportDirectoryProofFailure(error)) { }
            }
            snapshots[i] = new ArchiveExportSnapshot(candidate.View, candidate.Decisions, exclusive);
        }
        return snapshots;
    });

    private sealed record ExportCandidate(ArchivedThreadView View, IReadOnlyList<CandidateDecision> Decisions,
        IReadOnlyList<ExportDirectoryCheck> Checks);

    private sealed record ExportDirectoryCheck(string Directory, SafeFileHandle Handle, ProfileDirectoryIdentity Identity,
        string Generation);

    // Directory handles pinned for an export's manifest proofs; disposing closes every one.
    private sealed class ExportDirectoryPins : IDisposable
    {
        internal Dictionary<string, (SafeFileHandle Handle, ProfileDirectoryIdentity Identity)> Candidates { get; } =
            new(StringComparer.Ordinal);

        public void Dispose()
        {
            foreach (var candidate in Candidates.Values) candidate.Handle.Dispose();
            Candidates.Clear();
        }
    }

    private static ExportCandidate[] ReadExportCandidates(SqliteConnection connection, SqliteTransaction transaction,
        ArchivedThreadView[] views, bool includeMedia, ExportDirectoryPins pins, CancellationToken token)
    {
        var registrations = new Dictionary<ResourceId, Dictionary<string, ArchiveExportMediaRegistration>>();
        if (includeMedia && views.Any(NeedsExclusiveFallback) && ArchiveSql.HasExportMediaRegistrationSchema(connection, transaction))
            foreach (ArchivedThreadView view in views.Where(NeedsExclusiveFallback))
                registrations.Add(view.Summary.Id, ArchiveSql.ReadExportMediaRegistrations(connection, transaction, view.Summary.Id, token));

        var candidates = pins.Candidates;
        foreach (string directory in registrations.Values.SelectMany(paths => paths.Keys).Distinct(StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            SafeFileHandle? handle = null;
            try
            {
                string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
                if (VirtualMediaManifests.OwnsDirectory(path)) continue;
#pragma warning disable CA2000 // Ownership passes to the pins on success. Both failure paths dispose their handles.
                handle = ProfileDirectoryIdentity.OpenDirectory(path);
#pragma warning restore CA2000
                candidates.Add(directory, (handle, ProfileDirectoryIdentity.Capture(handle)));
                handle = null; // Ownership passes to the pins.
            }
            catch (Exception error) when (IsExportDirectoryProofFailure(error)) { }
            finally { handle?.Dispose(); }
        }

        // Pin selected directories before comparing registrations. In particular, a key observed in
        // the ownership scan cannot be recycled into the directory used to read the manifest.
        ExportDirectoryOwners? owners = candidates.Count == 0 ? null : ReadExportDirectoryOwners(connection, transaction, token);
        return views.Select(view =>
        {
            token.ThrowIfCancellationRequested();
            ResourceId id = view.Summary.Id;
            List<ExportDirectoryCheck> checks = new();
            if (owners != null && registrations.TryGetValue(id, out var registered))
                foreach (string directory in view.MediaDirectories)
                {
                    token.ThrowIfCancellationRequested();
                    if (!registered.TryGetValue(directory, out ArchiveExportMediaRegistration? registration)
                        || !candidates.TryGetValue(directory, out var candidate)
                        || candidate.Identity.RelocationToken != registration.DirectoryIdentity
                        || !owners.IsExclusive(directory, candidate.Identity, id)) continue;
                    checks.Add(new(directory, candidate.Handle, candidate.Identity, registration.ManifestGeneration));
                }
            return new ExportCandidate(view, ArchiveCatalog.ReadDecisions(connection, transaction, id), checks);
        }).ToArray();
    }

    private static bool NeedsExclusiveFallback(ArchivedThreadView view) => view.PostCount == 0 || view.Posts.Any(post =>
        post.Attachments?.Any(attachment => attachment.MediaId != null && attachment.AttachmentRevisionKey == null) == true);

    internal static bool IsExportDirectoryProofFailure(Exception error) => error is IOException or InvalidDataException
        or UnauthorizedAccessException or ArgumentException or NotSupportedException or DllNotFoundException or EntryPointNotFoundException;

    private static ExportDirectoryOwners ReadExportDirectoryOwners(SqliteConnection connection,
        SqliteTransaction transaction, CancellationToken token)
    {
        var identities = new Dictionary<string, (ProfileDirectoryIdentity? Identity, bool Unknown)>(StringComparer.Ordinal);
        var owners = new Dictionary<(ulong Device, ulong Inode), ResourceId?>();
        var unknownOwners = new HashSet<ResourceId>();
        using SqliteCommand command = ArchiveSql.Command(connection, transaction, """
            SELECT source,board,thread,directory FROM archive_media_directories
            UNION ALL SELECT source,board,thread,media_directory FROM archive_threads
            """);
        using SqliteDataReader rows = command.ExecuteReader();
        while (rows.Read())
        {
            token.ThrowIfCancellationRequested();
            string directory = rows.GetString(3);
            if (!identities.TryGetValue(directory, out var resolution))
                identities.Add(directory, resolution = ResolveExportDirectory(directory));
            var owner = new ResourceId(rows.GetString(0), rows.GetString(1), rows.GetString(2));
            if (resolution.Identity is { } identity)
            {
                if (!owners.TryAdd(identity.Key, owner) && owners[identity.Key] != owner)
                    owners[identity.Key] = null;
            }
            else if (resolution.Unknown) unknownOwners.Add(owner);
        }
        return new(identities, owners, unknownOwners);
    }

    private static (ProfileDirectoryIdentity? Identity, bool Unknown) ResolveExportDirectory(string directory)
    {
        try
        {
            // Use the same path normalization as MediaAssetReader, then compare the filesystem's directory IDs.
            string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
            if (ProfileDirectoryIdentity.TryCapture(path) is { } identity) return (identity, false);
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0)
                return (null, false);
            return (ProfileDirectoryIdentity.ResolvePhysicalDirectory(path).Identity, false);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        { return (null, false); }
        catch (Exception error) when (IsExportDirectoryProofFailure(error))
        { return (null, true); }
    }

    private sealed record ExportDirectoryOwners(
        Dictionary<string, (ProfileDirectoryIdentity? Identity, bool Unknown)> Identities,
        Dictionary<(ulong Device, ulong Inode), ResourceId?> Owners,
        HashSet<ResourceId> UnknownOwners)
    {
        // An unresolved registration from another thread may be an alias, so it cannot prove exclusivity.
        internal bool IsExclusive(string directory, ProfileDirectoryIdentity opened, ResourceId thread) =>
            (UnknownOwners.Count == 0 || UnknownOwners.Count == 1 && UnknownOwners.Contains(thread))
            && Identities.TryGetValue(directory, out var registration)
            && registration.Identity is { } identity && identity.SameDirectory(opened) && Owners[opened.Key] == thread;
    }

    public Task<IReadOnlyList<string>> GetMediaDirectoriesAsync(ResourceId id, CancellationToken cancellationToken = default)
    {
        ArchiveValidation.ValidateId(id);
        return ReadAsync((connection, transaction) => ArchiveSql.ReadMediaDirectories(connection, transaction, id), cancellationToken);
    }

    internal Task<IReadOnlyList<string>> GetBoardMediaDirectoriesAsync(ResourceId board, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(board);
        return ReadAsync<IReadOnlyList<string>>((connection, transaction) =>
        {
            using SqliteCommand command = ArchiveSql.Command(connection, transaction, """
                SELECT thread, directory FROM archive_media_directories
                WHERE source=$source AND board=$board ORDER BY directory
                """);
            command.Parameters.AddWithValue("$source", board.Source);
            command.Parameters.AddWithValue("$board", board.Board);
            using SqliteDataReader rows = command.ExecuteReader();
            HashSet<string> directories = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            while (rows.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (StorageLayout.FindBoardDirectory(rows.GetString(1), new ResourceId(board.Source, board.Board, rows.GetString(0))) is string directory)
                    directories.Add(directory);
            }
            return directories.ToArray();
        }, cancellationToken);
    }

    public Task<ArchiveQuotePage> GetQuotesAsync(ArchivePostId post, int offset = 0, int limit = 100,
        CancellationToken cancellationToken = default) => QuotePageAsync(post, false, offset, limit, cancellationToken);

    public Task<ArchiveQuotePage> GetBacklinksAsync(ArchivePostId post, int offset = 0, int limit = 100,
        CancellationToken cancellationToken = default) => QuotePageAsync(post, true, offset, limit, cancellationToken);

    // Each prefix is bounded by the number of replies already loaded by the reader, which may span many pages.
    internal Task<ArchiveQuotePage[]> ReadBacklinkPrefixesAsync(ResourceId thread,
        IReadOnlyList<(string PostId, int Length)> prefixes, CancellationToken cancellationToken) =>
        ReadAsync((connection, transaction) =>
        {
            for (int i = 0; i < prefixes.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                (string postId, int length) = prefixes[i];
                ValidatePostId(new ArchivePostId(thread, postId));
                ArgumentOutOfRangeException.ThrowIfNegative(length);
            }
            return ArchiveSql.ReadBacklinkPrefixes(connection, transaction, thread, prefixes, cancellationToken);
        }, cancellationToken);

    private Task<ArchiveQuotePage> QuotePageAsync(ArchivePostId post, bool backlinks, int offset, int limit, CancellationToken cancellationToken)
    {
        ValidatePostId(post);
        ArchiveValidation.ValidatePage(offset, limit);
        return ReadAsync((connection, transaction) => ArchiveSql.ReadQuotes(connection, transaction, post, backlinks, offset, limit, cancellationToken), cancellationToken);
    }

    /// <summary>Resolves a quote against captured local posts only. Missing/external targets never trigger HTTP.</summary>
    public Task<ArchiveQuoteResolution> ResolveQuoteAsync(ArchiveQuote quote, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(quote);
        ValidatePostId(quote.Origin);
        if (quote.Target == null)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new ArchiveQuoteResolution(quote,
                quote.IsExternal ? ArchiveQuoteState.External : ArchiveQuoteState.Unresolved));
        }
        ValidatePostId(quote.Target);
        return ReadAsync((connection, transaction) =>
        {
            ArchivedThreadView? view = ArchiveSql.ReadThread(connection, transaction, quote.Target.Thread);
            if (view == null) return new ArchiveQuoteResolution(quote, ArchiveQuoteState.MissingThread);
            int index = view.FindPostIndex(quote.Target.PostId);
            return index < 0 ? new ArchiveQuoteResolution(quote, ArchiveQuoteState.MissingPost, view.Summary) { View = view }
                : new ArchiveQuoteResolution(quote, ArchiveQuoteState.Captured, view.Summary, view.Posts[index], index) { View = view };
        }, cancellationToken);
    }

    private static void ValidatePostId(ArchivePostId post)
    {
        ArgumentNullException.ThrowIfNull(post);
        ArchiveValidation.ValidateId(post.Thread);
        if (string.IsNullOrWhiteSpace(post.PostId) || post.PostId.Length > 256 || post.PostId.Any(char.IsControl))
            throw new ArgumentException("A post identity must be nonempty and contain no control characters.", nameof(post));
    }

    private Task<T> ReadAsync<T>(Func<SqliteConnection, SqliteTransaction, T> read, CancellationToken cancellationToken) =>
        AdmitRead(() => Task.Run(() => ReadSnapshot(DatabasePath, read, cancellationToken, _databaseGate, _databaseEpoch), cancellationToken));

    private Task<T> AdmitRead<T>(Func<Task<T>> start)
    {
        lock (_readGate)
        {
            ObjectDisposedException.ThrowIf(_disposed != 0, this);
            Task<T> pending = start();
            _reads.Add(pending);
            _ = pending.ContinueWith(completed =>
            {
                lock (_readGate) _reads.Remove(completed);
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return pending;
        }
    }

    private static T ReadSnapshot<T>(string databasePath, Func<SqliteConnection, SqliteTransaction, T> read,
        CancellationToken cancellationToken, ProfileDatabaseGate? gate = null, long? epoch = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using IDisposable pin = (gate ?? ProfileDatabaseGate.ForDatabase(databasePath)).Pin(epoch);
        cancellationToken.ThrowIfCancellationRequested();
        using SqliteConnection connection = ArchiveSql.OpenConnection(databasePath, SqliteOpenMode.ReadOnly);
        using SqliteTransaction transaction = connection.BeginTransaction(deferred: true);
        using ArchivePagerReads reads = new(connection, transaction);
        ArchiveSql.ValidateSchema(connection, transaction);
        T value;
        try { value = read(connection, transaction); }
        catch (Exception) when (cancellationToken.IsCancellationRequested) { throw new OperationCanceledException(cancellationToken); }
        cancellationToken.ThrowIfCancellationRequested();
        transaction.Commit();
        return value;
    }

    // Archive connections are private and non-pooled. Report logical page misses, which may be served by the OS page cache.
    private readonly struct ArchivePagerReads : IDisposable
    {
        private readonly sqlite3? _handle;
        private readonly int _pageSize;

        internal ArchivePagerReads(SqliteConnection connection, SqliteTransaction transaction)
        {
            if (!PerformanceWorkCounters.IsSharedActive) return;
            _handle = connection.Handle;
            _pageSize = ArchiveSql.GetPragma(connection, "page_size", transaction);
        }

        public void Dispose()
        {
            if (_handle != null && raw.sqlite3_db_status(_handle, raw.SQLITE_DBSTATUS_CACHE_MISS, out int pages, out _, 0) == raw.SQLITE_OK)
                MediaReadAttribution.Record(MediaReadLane.ArchivePagerEstimate, (long)_pageSize * pages);
        }
    }

    /// <summary>Closes admission and waits for admitted catalog and manifest reads to complete.</summary>
    public ValueTask DisposeAsync()
    {
        lock (_readGate)
        {
            Volatile.Write(ref _disposed, 1);
            // Reads report their own cancellation/failure to their callers; disposal is a resource barrier.
            return new ValueTask(Task.WhenAll(_reads.Select(read => read.ContinueWith(
                _ => { }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default))));
        }
    }
}
