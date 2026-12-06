using System;
using System.Collections.Generic;
using MeowChan.Interfaces;
using MeowChan.Persistence;

namespace MeowChan.Desktop.Feedback;

/// <summary>One thread download that transitioned to a finished state during the active session.</summary>
internal sealed record CompletedThreadDownload(long WatchId, string Label, int CompletedMedia);

/// <summary>
/// Detects real transitions of watched threads into a finished download state while preventing startup-restore floods
/// and repeated notifications on idle rechecks with no newly saved media.
/// </summary>
internal sealed class DownloadCompletionTracker
{
    private const int MaxLabelLength = 80;

    private readonly record struct ObservedThread(int LastNotifiedCompletedMedia, bool WasCompletedIntent);

    private readonly Dictionary<long, ObservedThread> _observed = new();
    private bool _seeded;

    internal bool IsSeeded => _seeded;

    /// <summary>Records the initial restored session snapshot without emitting any notifications.</summary>
    internal void Seed(IReadOnlyList<DesktopThreadEntry> threads)
    {
        ArgumentNullException.ThrowIfNull(threads);
        _observed.Clear();
        foreach (DesktopThreadEntry entry in threads)
        {
            ThreadSnapshot snapshot = entry.Snapshot;
            bool finished = IsFinished(snapshot);
            bool completedIntent = snapshot.Work?.Intent == WorkIntent.Completed;
            _observed[entry.WatchId] = new ObservedThread(
                LastNotifiedCompletedMedia: finished ? snapshot.CompletedMedia : 0,
                WasCompletedIntent: completedIntent);
        }
        _seeded = true;
    }

    /// <summary>
    /// Compares <paramref name="threads"/> against previous observations and returns only threads that newly finished
    /// saving media (or transitioned to <see cref="WorkIntent.Completed"/>) since the last observation.
    /// </summary>
    internal IReadOnlyList<CompletedThreadDownload> Observe(IReadOnlyList<DesktopThreadEntry> threads)
    {
        ArgumentNullException.ThrowIfNull(threads);
        if (!_seeded)
        {
            Seed(threads);
            return Array.Empty<CompletedThreadDownload>();
        }

        List<CompletedThreadDownload>? completed = null;
        HashSet<long> present = new();
        foreach (DesktopThreadEntry entry in threads)
        {
            present.Add(entry.WatchId);
            ThreadSnapshot snapshot = entry.Snapshot;
            bool finished = IsFinished(snapshot);
            bool completedIntent = snapshot.Work?.Intent == WorkIntent.Completed;

            if (_observed.TryGetValue(entry.WatchId, out ObservedThread previous))
            {
                bool newlySavedBatch = finished && snapshot.CompletedMedia > previous.LastNotifiedCompletedMedia;
                bool newlyCompletedIntent = completedIntent && !previous.WasCompletedIntent
                    && (snapshot.CompletedMedia > 0 || snapshot.Work?.ArchiveOnce == true);
                if (newlySavedBatch || newlyCompletedIntent)
                {
                    completed ??= new List<CompletedThreadDownload>();
                    completed.Add(new CompletedThreadDownload(entry.WatchId, ThreadLabel(snapshot), snapshot.CompletedMedia));
                    _observed[entry.WatchId] = new ObservedThread(
                        Math.Max(previous.LastNotifiedCompletedMedia, snapshot.CompletedMedia),
                        completedIntent);
                }
                else
                {
                    _observed[entry.WatchId] = new ObservedThread(
                        previous.LastNotifiedCompletedMedia,
                        completedIntent);
                }
            }
            else
            {
                // Newly added thread after restore: if it already finished before the first observed frame, notify once.
                bool notifyImmediately = (finished && snapshot.CompletedMedia > 0)
                    || (completedIntent && (snapshot.CompletedMedia > 0 || snapshot.Work?.ArchiveOnce == true));
                if (notifyImmediately)
                {
                    completed ??= new List<CompletedThreadDownload>();
                    completed.Add(new CompletedThreadDownload(entry.WatchId, ThreadLabel(snapshot), snapshot.CompletedMedia));
                }
                _observed[entry.WatchId] = new ObservedThread(
                    LastNotifiedCompletedMedia: notifyImmediately ? snapshot.CompletedMedia : 0,
                    WasCompletedIntent: completedIntent);
            }
        }

        if (_observed.Count > present.Count)
        {
            List<long>? removed = null;
            foreach (long watchId in _observed.Keys)
            {
                if (!present.Contains(watchId))
                {
                    removed ??= new List<long>();
                    removed.Add(watchId);
                }
            }
            if (removed != null)
            {
                foreach (long watchId in removed) _observed.Remove(watchId);
            }
        }

        return completed ?? (IReadOnlyList<CompletedThreadDownload>)Array.Empty<CompletedThreadDownload>();
    }

    internal static bool IsFinished(ThreadSnapshot snapshot)
    {
        if (snapshot.Downloads.Active > 0 || snapshot.Downloads.Queued > 0)
            return false;
        return snapshot.Activity == ThreadActivity.Finished || snapshot.Work?.Intent == WorkIntent.Completed;
    }

    internal static string ThreadLabel(ThreadSnapshot snapshot)
    {
        string raw = !string.IsNullOrWhiteSpace(snapshot.Title)
            ? snapshot.Title.Trim()
            : string.IsNullOrWhiteSpace(snapshot.Id.Thread)
                ? "/" + snapshot.Id.Board + "/"
                : "/" + snapshot.Id.Board + "/" + snapshot.Id.Thread;
        return raw.Length <= MaxLabelLength ? raw : raw[..(MaxLabelLength - 1)].TrimEnd() + "…";
    }
}
