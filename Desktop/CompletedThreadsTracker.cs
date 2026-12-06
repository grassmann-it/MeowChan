using System;
using System.Collections.Generic;
using System.Linq;
using MeowChan.Persistence;

namespace MeowChan.Desktop;

/// <summary>A thread that left the active view because its durable work completed normally.</summary>
internal sealed record CompletedThreadNotice(long Sequence, ResourceId Id, string Url, string Title);

/// <summary>
/// Reconciles the active threads the projection has already observed against the current view and the
/// durable work snapshots. A thread that leaves <see cref="DesktopSessionView.Threads"/> with
/// <see cref="WorkIntent.Completed"/> produces exactly one notice; a manually removed thread
/// (<see cref="WorkIntent.Suppressed"/>) produces none. Progress frames that only add threads do not
/// materialize a work snapshot.
/// </summary>
internal sealed class CompletedThreadsTracker
{
    private const int MaximumRecent = 64;
    private readonly Dictionary<string, ObservedThread> _observed = new(StringComparer.Ordinal);
    private readonly Queue<CompletedThreadNotice> _recent = new();
    private readonly record struct ObservedThread(ResourceId Id, string Title);

    public long Sequence { get; private set; }
    public IReadOnlyList<CompletedThreadNotice> Recent { get; private set; } =
        Array.AsReadOnly(Array.Empty<CompletedThreadNotice>());

    /// <summary>Begins observing the current active threads without reporting any of them as newly completed.</summary>
    internal void Initialize(IReadOnlyList<DesktopThreadEntry> threads)
    {
        _observed.Clear();
        foreach (DesktopThreadEntry thread in threads)
            _observed[thread.Snapshot.Url] = new ObservedThread(thread.Snapshot.Id, thread.Snapshot.Title);
    }

    /// <summary>
    /// Reconciles <paramref name="threads"/> against the previously observed set and returns the threads
    /// that completed since the last observation. <paramref name="readWorkSnapshots"/> is called only when
    /// an observed thread has left the view.
    /// </summary>
    internal IReadOnlyList<CompletedThreadNotice> Observe(IReadOnlyList<DesktopThreadEntry> threads,
        Func<IReadOnlyList<ThreadWorkSnapshot>> readWorkSnapshots)
    {
        int present = 0;
        foreach (DesktopThreadEntry thread in threads)
            if (_observed.ContainsKey(thread.Snapshot.Url)) present++;

        if (present == _observed.Count)
        {
            foreach (DesktopThreadEntry thread in threads)
                if (!_observed.ContainsKey(thread.Snapshot.Url))
                    _observed.Add(thread.Snapshot.Url, new ObservedThread(thread.Snapshot.Id, thread.Snapshot.Title));
            return Array.Empty<CompletedThreadNotice>();
        }

        IReadOnlyList<ThreadWorkSnapshot> works = readWorkSnapshots();
        Dictionary<string, ObservedThread> current = new(threads.Count, StringComparer.Ordinal);
        foreach (DesktopThreadEntry thread in threads)
            current[thread.Snapshot.Url] = new ObservedThread(thread.Snapshot.Id, thread.Snapshot.Title);

        List<CompletedThreadNotice>? added = null;
        foreach (KeyValuePair<string, ObservedThread> observed in _observed)
        {
            if (current.ContainsKey(observed.Key) || !IsCompleted(works, observed.Key)) continue;
            added ??= new List<CompletedThreadNotice>();
            added.Add(new CompletedThreadNotice(++Sequence, observed.Value.Id, observed.Key, observed.Value.Title));
        }

        _observed.Clear();
        foreach (KeyValuePair<string, ObservedThread> item in current)
            _observed.Add(item.Key, item.Value);

        if (added == null) return Array.Empty<CompletedThreadNotice>();
        foreach (CompletedThreadNotice notice in added)
        {
            _recent.Enqueue(notice);
            if (_recent.Count > MaximumRecent) _recent.Dequeue();
        }
        Recent = Array.AsReadOnly(_recent.ToArray());
        return added;
    }

    private static bool IsCompleted(IReadOnlyList<ThreadWorkSnapshot> works, string url)
    {
        for (int index = 0; index < works.Count; index++)
            if (works[index].Url == url && works[index].Intent == WorkIntent.Completed) return true;
        return false;
    }
}
