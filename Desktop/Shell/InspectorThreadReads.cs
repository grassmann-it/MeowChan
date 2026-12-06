using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.Diagnostics;
using MeowChan.Storage;

namespace MeowChan.Desktop;

/// <summary>The posts the inspector projects from: a complete thread, or only its opening and latest posts.</summary>
internal sealed record InspectorPostSource(ArchivedThreadView Thread, bool Complete);

/// <summary>The manifests of one thread's media directories, read once per media state and shared by posts and media.</summary>
internal sealed record InspectorManifestSet(IReadOnlyList<MediaAssetSnapshot> Manifests, Exception? Failure)
{
    internal bool Complete => Failure == null && Manifests.All(manifest => manifest.Status == MediaManifestStatus.Available);
}

/// <summary>
/// P-056: the inspector's posts and media share their archive reads per selection state. One entry belongs to the
/// selected thread's captured content (watch, thread, capture revision). Posts take a point projection (opening and
/// latest posts) unless filters or "media only" need every post; media and gallery take the complete thread; a complete
/// read, pending or done, also serves posts. Manifests are shared per media state (directory and completed counts). A new
/// selection or revision replaces the entry: its pending reads are cancelled and its generation ends, so an answer that
/// arrives later is discarded (<see cref="Accept"/>). UI-thread affine except the counters.
/// </summary>
internal sealed class InspectorThreadReads : IDisposable
{
    internal delegate Task<ArchivedThreadView?> FullRead(ResourceId thread, CancellationToken token);
    internal delegate Task<ArchivedThreadExcerpt?> ExcerptRead(ResourceId thread, int recent, CancellationToken token);
    internal delegate Task<MediaAssetSnapshot> ManifestRead(string directory, string? profileDirectory, CancellationToken token);

    private readonly FullRead _readFull;
    private readonly ExcerptRead _readExcerpt;
    private readonly ManifestRead _readManifest;
    private Entry? _entry;
    private long _generation;
    private long _fullReads, _excerptReads, _manifestReads, _sharedReads, _discarded;

    internal InspectorThreadReads(FullRead readFull, ExcerptRead readExcerpt, ManifestRead? readManifest = null)
    {
        _readFull = readFull;
        _readExcerpt = readExcerpt;
        _readManifest = readManifest ?? ((directory, profile, token) => MediaAssetReader.OpenAsync(directory, profile, token));
    }

    internal long Generation => Interlocked.Read(ref _generation);
    /// <summary>Complete thread reads started.</summary>
    internal long FullReads => Interlocked.Read(ref _fullReads);
    /// <summary>Point projections (opening and latest posts) started.</summary>
    internal long ExcerptReads => Interlocked.Read(ref _excerptReads);
    /// <summary>Manifest sets started (one per media state, not per directory).</summary>
    internal long ManifestReads => Interlocked.Read(ref _manifestReads);
    /// <summary>Requests served by a read another consumer started.</summary>
    internal long SharedReads => Interlocked.Read(ref _sharedReads);
    /// <summary>Answers that arrived after their selection state had ended.</summary>
    internal long Discarded => Interlocked.Read(ref _discarded);

    /// <summary>
    /// Names the selection state and returns its generation. The same captured content keeps its entry and generation
    /// (only the media state moves on); other content cancels the previous entry's reads.
    /// </summary>
    internal long Select(MainWindow.InspectorThreadStamp stamp)
    {
        if (_entry is { } entry && SameContent(entry.Stamp, stamp))
        {
            entry.Stamp = stamp;
            return Generation;
        }
        _entry?.Dispose();
        _entry = new Entry(stamp);
        long generation = Interlocked.Increment(ref _generation);
        PerformanceDiagnostics.Record("inspector.reads.select", request: generation, revision: stamp.Content.Revision ?? -1);
        return generation;
    }

    /// <summary>Ends the current state (selection cleared or previews paused); pending reads are cancelled.</summary>
    internal void Reset()
    {
        if (_entry == null) return;
        _entry.Dispose();
        _entry = null;
        Interlocked.Increment(ref _generation);
    }

    /// <summary>True when an answer of <paramref name="generation"/> may still be shown; otherwise it is counted as discarded.</summary>
    internal bool Accept(long generation)
    {
        if (generation == Generation && _entry != null) return true;
        Interlocked.Increment(ref _discarded);
        PerformanceDiagnostics.Record("inspector.reads.discard", request: generation, value: Generation);
        return false;
    }

    /// <summary>The complete thread of the state, read once and shared.</summary>
    internal async Task<ArchivedThreadView?> ReadThreadAsync(long generation, CancellationToken token)
    {
        Entry entry = Current(generation);
        Task<ArchivedThreadView?> read = Usable(entry.Full) ? Shared(entry.Full!) : (entry.Full = StartFull(entry, generation));
        try { return await read.WaitAsync(token).ConfigureAwait(false); }
        catch when (read.IsFaulted || read.IsCanceled)
        {
            Interlocked.CompareExchange(ref entry.Full, null, read);
            throw;
        }
    }

    /// <summary>
    /// The posts for the opening post and the latest <paramref name="recent"/> posts. A complete read of the state, pending
    /// or done, is used as it is; otherwise <paramref name="needsFull"/> chooses between a complete read and a point projection.
    /// </summary>
    internal async Task<InspectorPostSource?> ReadPostsAsync(long generation, int recent, bool needsFull, CancellationToken token)
    {
        Entry entry = Current(generation);
        if (needsFull || Usable(entry.Full))
            return await ReadThreadAsync(generation, token).ConfigureAwait(false) is { } thread ? new InspectorPostSource(thread, true) : null;
        Task<ArchivedThreadExcerpt?> read;
        if (Usable(entry.Excerpt) && entry.ExcerptRecent >= recent) read = Shared(entry.Excerpt!);
        else
        {
            Interlocked.Increment(ref _excerptReads);
            PerformanceDiagnostics.Record("inspector.reads.thread", "excerpt", generation, value: recent);
            ResourceId thread = entry.Stamp.Thread;
            CancellationToken shared = entry.Token;
            entry.ExcerptRecent = recent;
            read = entry.Excerpt = Task.Run(() => _readExcerpt(thread, recent, shared), shared);
        }
        try { return (await read.WaitAsync(token).ConfigureAwait(false))?.ToView() is { } view ? new InspectorPostSource(view, false) : null; }
        catch when (read.IsFaulted || read.IsCanceled)
        {
            Interlocked.CompareExchange(ref entry.Excerpt, null, read);
            throw;
        }
    }

    internal async Task<ReaderQuoteGraph> ReadQuoteGraphAsync(long generation, ArchivedThreadView thread, CancellationToken token)
    {
        Entry entry = Current(generation);
        Task<ReaderQuoteGraph> graph = Usable(entry.Graph) ? Shared(entry.Graph!)
            : (entry.Graph = Task.Run(() => ReaderQuoteGraph.Build(thread, entry.Token), entry.Token));
        return await graph.WaitAsync(token).ConfigureAwait(false);
    }

    /// <summary>
    /// The manifests of <paramref name="directories"/> for the media state <paramref name="media"/>. A pending set or a
    /// complete one is shared; an incomplete set is read again by the next request (a directory may come back).
    /// </summary>
    internal async Task<InspectorManifestSet> ReadManifestsAsync(long generation, MainWindow.InspectorThreadStamp media,
        IReadOnlyList<string> directories, string? profileDirectory, CancellationToken token)
    {
        Entry entry = Current(generation);
        Task<InspectorManifestSet>? read = entry.Manifests;
        bool reusable = read != null && entry.ManifestStamp == media && entry.ManifestProfile == profileDirectory
            && entry.ManifestDirectories.SequenceEqual(directories, StringComparer.Ordinal)
            && (!read.IsCompleted || read.IsCompletedSuccessfully && read.Result.Complete);
        if (reusable) read = Shared(read!);
        else
        {
            Interlocked.Increment(ref _manifestReads);
            PerformanceDiagnostics.Record("inspector.reads.manifests", "read", generation, value: directories.Count);
            string[] list = directories.ToArray();
            CancellationToken shared = entry.Token;
            entry.ManifestStamp = media;
            entry.ManifestDirectories = list;
            entry.ManifestProfile = profileDirectory;
            read = entry.Manifests = Task.Run(() => ReadManifestSetAsync(list, profileDirectory, _readManifest, shared), shared);
        }
        return await read!.WaitAsync(token).ConfigureAwait(false);
    }

    /// <summary>Reads each directory's manifest; an unreadable directory is recorded, the others are still read.</summary>
    internal static async Task<InspectorManifestSet> ReadManifestSetAsync(IReadOnlyList<string> directories, string? profileDirectory,
        ManifestRead read, CancellationToken token)
    {
        List<MediaAssetSnapshot> manifests = new(directories.Count);
        Exception? failure = null;
        foreach (string directory in directories)
        {
            token.ThrowIfCancellationRequested();
            try { manifests.Add(await read(directory, profileDirectory, token).ConfigureAwait(false)); }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                failure ??= error;
                Serilog.Log.Debug("Could not read one inspector media directory ({FailureType}).", error.GetType().Name);
            }
        }
        token.ThrowIfCancellationRequested();
        return new InspectorManifestSet(manifests, failure);
    }

    public void Dispose() => Reset();

    // With a revision the captured content names the archive state; without one only the identical stamp does.
    private static bool SameContent(MainWindow.InspectorThreadStamp first, MainWindow.InspectorThreadStamp second) =>
        first.Content == second.Content && (first.Content.Revision != null || first == second);

    private static bool Usable<T>(Task<T>? read) => read is { IsFaulted: false, IsCanceled: false };

    private Task<T> Shared<T>(Task<T> read)
    {
        Interlocked.Increment(ref _sharedReads);
        PerformanceDiagnostics.Record("inspector.reads.shared", request: Generation);
        return read;
    }

    private Task<ArchivedThreadView?> StartFull(Entry entry, long generation)
    {
        Interlocked.Increment(ref _fullReads);
        PerformanceDiagnostics.Record("inspector.reads.thread", "full", generation);
        ResourceId thread = entry.Stamp.Thread;
        CancellationToken shared = entry.Token;
        return Task.Run(() => _readFull(thread, shared), shared);
    }

    private Entry Current(long generation)
    {
        if (generation != Generation || _entry is not { } entry)
            throw new OperationCanceledException("The inspector selection changed before its read started.");
        return entry;
    }

    private sealed class Entry : IDisposable
    {
        private readonly CancellationTokenSource _cancellation = new();
        internal Entry(MainWindow.InspectorThreadStamp stamp)
        {
            Stamp = stamp;
            Token = _cancellation.Token;
        }
        internal MainWindow.InspectorThreadStamp Stamp;
        internal readonly CancellationToken Token;
        internal Task<ArchivedThreadView?>? Full;
        internal Task<ArchivedThreadExcerpt?>? Excerpt;
        internal Task<ReaderQuoteGraph>? Graph;
        internal int ExcerptRecent;
        internal Task<InspectorManifestSet>? Manifests;
        internal MainWindow.InspectorThreadStamp ManifestStamp;
        internal string[] ManifestDirectories = Array.Empty<string>();
        internal string? ManifestProfile;

        public void Dispose()
        {
            _cancellation.Cancel();
            _cancellation.Dispose();
        }
    }
}
