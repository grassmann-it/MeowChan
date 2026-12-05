using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using MeowChan.Archive;
using MeowChan.Persistence;

namespace MeowChan.Desktop;

/// <summary>
/// The work state that can change a thread's saved media count: intent, source, capture and every media
/// item's generation, target and status. A repair or a new download changes it; progress elsewhere does not.
/// </summary>
internal sealed record ArchiveMediaCountWorkStamp(WorkIntent Intent, ThreadSourceStateValue Source, bool CapturePending,
    DateTimeOffset? EndObserved, ArchiveMediaCountWorkStamp.Item[] Items)
{
    internal sealed record Item(long Generation, string Identity, string Variant, string? Acquisition,
        string? Asset, string Destination, MediaWorkStatus Status, int Attempts, DateTimeOffset? LastAttempt);

    internal static ArchiveMediaCountWorkStamp From(ThreadWorkSnapshot work) => new(work.Intent, work.Source,
        work.CapturePending, work.EndObservedAt, work.Media.Select(item => new Item(item.Generation, item.MediaIdentifier,
            item.Variant, item.AcquisitionRevisionKey, item.CommittedAssetId, item.DestinationPath, item.Status, item.Attempts,
            item.LastAttemptAt)).ToArray());

    internal bool SameAs(ArchiveMediaCountWorkStamp? other) => ReferenceEquals(this, other) || other != null
        && Intent == other.Intent && Source == other.Source && CapturePending == other.CapturePending
        && EndObserved == other.EndObserved && Items.SequenceEqual(other.Items);

    internal static bool Same(ArchiveMediaCountWorkStamp? left, ArchiveMediaCountWorkStamp? right) =>
        left == null ? right == null : left.SameAs(right);
}

/// <summary>
/// Saved media counts of the shown archive rows, keyed by thread and valid for one archive revision plus one
/// work stamp (P-084). A row whose summary revision, primary media directory and work stamp are unchanged is
/// served from here: no manifest inventory, no file stat and no directory SQL. Dispatcher-owned.
/// </summary>
/// <remarks>
/// Unknown/error results are never kept, so they are retried by the next scan. <see cref="Clear"/> starts a new
/// epoch; a scan that began in an older epoch cannot store its results (explicit refresh, other query or profile).
/// </remarks>
internal sealed class ArchiveMediaCountCache
{
    private sealed record Entry(ArchiveThreadSummary Summary, ArchiveMediaCountWorkStamp? Work, ArchiveThreadMediaCount Count);
    private readonly Dictionary<ResourceId, Entry> _entries = new();
    private readonly Dictionary<string, (ThreadWorkSnapshot Source, ArchiveMediaCountWorkStamp Stamp)> _stamps = new(StringComparer.Ordinal);

    internal int Epoch { get; private set; }
    internal int Count => _entries.Count;
    internal int RetainedWorkSnapshotCount => _stamps.Count;
    /// <summary>Work stamps built from a new snapshot instance.</summary>
    internal long StampsBuilt { get; private set; }
    /// <summary>Work stamps reused because the session returned the same snapshot instance.</summary>
    internal long StampsReused { get; private set; }

    /// <summary>The stamp of a work snapshot; an unchanged snapshot instance reuses its stamp without restamping its media.</summary>
    internal ArchiveMediaCountWorkStamp? Stamp(ThreadWorkSnapshot? work)
    {
        if (work == null) return null;
        if (_stamps.TryGetValue(work.Url, out var prior) && ReferenceEquals(prior.Source, work))
        {
            StampsReused++;
            return prior.Stamp;
        }
        ArchiveMediaCountWorkStamp stamp = ArchiveMediaCountWorkStamp.From(work);
        _stamps[work.Url] = (work, stamp);
        StampsBuilt++;
        return stamp;
    }

    internal static bool SameSummary(ArchiveThreadSummary cached, ArchiveThreadSummary current) => ReferenceEquals(cached, current)
        || cached.Id == current.Id && cached.Revision == current.Revision
        && StringComparer.Ordinal.Equals(cached.MediaDirectory, current.MediaDirectory);

    internal bool TryGet(ArchiveThreadSummary summary, ArchiveMediaCountWorkStamp? work,
        [NotNullWhen(true)] out ArchiveThreadMediaCount? count)
    {
        if (_entries.TryGetValue(summary.Id, out Entry? entry) && SameSummary(entry.Summary, summary)
            && ArchiveMediaCountWorkStamp.Same(entry.Work, work))
        {
            count = entry.Count;
            return true;
        }
        count = null;
        return false;
    }

    /// <summary>Keeps a complete count for its revision and stamp; unknown or failed counts drop the entry instead.</summary>
    internal bool Store(int epoch, ArchiveThreadSummary summary, ArchiveMediaCountWorkStamp? work, ArchiveThreadMediaCount count)
    {
        if (epoch != Epoch) return false;
        if (count.SavedVersions == null || count.Error != null)
        {
            _entries.Remove(summary.Id);
            return false;
        }
        _entries[summary.Id] = new Entry(summary, work, count);
        return true;
    }

    /// <summary>Bounds the cache to the shown rows (one result page).</summary>
    internal void Retain(IReadOnlyCollection<ArchiveThreadRow> rows)
    {
        HashSet<ResourceId> ids = rows.Select(row => row.Summary.Id).ToHashSet();
        HashSet<string> urls = rows.Select(row => row.Summary.Url).ToHashSet(StringComparer.Ordinal);
        foreach (ResourceId id in _entries.Keys.Where(id => !ids.Contains(id)).ToArray()) _entries.Remove(id);
        foreach (string url in _stamps.Keys.Where(url => !urls.Contains(url)).ToArray()) _stamps.Remove(url);
    }

    /// <summary>
    /// Drops strong references to old <see cref="ThreadWorkSnapshot"/> graphs while the window is hidden
    /// without discarding cached counts, avoiding extra manifest scans when the window is restored.
    /// </summary>
    internal void ReleaseWorkSnapshotReferences() => _stamps.Clear();

    internal void Clear()
    {
        Epoch++;
        _entries.Clear();
        _stamps.Clear();
    }
}
