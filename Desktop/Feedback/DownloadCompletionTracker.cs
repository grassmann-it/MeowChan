using System;
using System.Collections.Generic;
using MeowChan.Interfaces;
using MeowChan.Persistence;

namespace MeowChan.Desktop.Feedback;

/// <summary>One thread download that transitioned to a finished state during the active session.</summary>
internal sealed record CompletedThreadDownload(long WatchId, string Label, int CompletedMedia);

/// <summary>Tracks download transitions on the projection worker for one enabled period.</summary>
internal sealed class DownloadCompletionTracker(IReadOnlyList<DesktopThreadEntry> baseline)
{
    private const int MaxLabelLength = 80;

    private readonly record struct ObservedThread(int AccountedCompletedMedia, bool WasCompletedIntent);

    private IReadOnlyList<DesktopThreadEntry>? _baseline = baseline;
    private readonly Dictionary<long, ObservedThread> _observed = new();
    private readonly List<(long WatchId, ObservedThread State)> _changes = new();
    private List<CompletedThreadDownload>? _completed;

    internal void BeginCapture<T>(IReadOnlyDictionary<long, T> activeWatches)
    {
        // If a capture failed, discard its staged changes and compare against the last published state.
        _changes.Clear();
        _completed = null;
        if (_baseline is not { } threads) return;

        _observed.EnsureCapacity(threads.Count);
        foreach (DesktopThreadEntry thread in threads)
            if (activeWatches.ContainsKey(thread.WatchId))
                _observed[thread.WatchId] = new ObservedThread(
                    thread.Snapshot.CompletedMedia, thread.Snapshot.Work?.Intent == WorkIntent.Completed);
        _baseline = null;
    }

    // Called by the host when it retires the identity. A watch admitted again receives a new ID.
    internal void Forget(long watchId) => _observed.Remove(watchId);

    internal void Observe(long watchId, ThreadSnapshot snapshot)
    {
        bool completedIntent = snapshot.Work?.Intent == WorkIntent.Completed;
        bool seen = _observed.TryGetValue(watchId, out ObservedThread previous);
        bool gainedMedia = snapshot.CompletedMedia > previous.AccountedCompletedMedia;
        if (seen && !gainedMedia && completedIntent == previous.WasCompletedIntent) return;

        bool newlySavedBatch = gainedMedia && IsFinished(snapshot);
        bool newlyCompletedIntent = completedIntent && !previous.WasCompletedIntent
            && (snapshot.CompletedMedia > 0 || snapshot.Work?.ArchiveOnce == true);
        bool notify = newlySavedBatch || newlyCompletedIntent;
        if (notify)
        {
            _completed ??= new List<CompletedThreadDownload>();
            _completed.Add(new CompletedThreadDownload(watchId, ThreadLabel(snapshot), snapshot.CompletedMedia));
        }
        if (notify || !seen || completedIntent != previous.WasCompletedIntent)
            _changes.Add((watchId, new ObservedThread(
                notify ? Math.Max(previous.AccountedCompletedMedia, snapshot.CompletedMedia) : previous.AccountedCompletedMedia,
                completedIntent)));
    }

    internal IReadOnlyList<CompletedThreadDownload>? CommitCapture()
    {
        foreach (var (watchId, state) in _changes)
            _observed[watchId] = state;
        var completed = _completed;
        _completed = null;
        return completed;
    }

    private static bool IsFinished(ThreadSnapshot snapshot)
    {
        if (snapshot.Downloads.Active > 0 || snapshot.Downloads.Queued > 0)
            return false;
        return snapshot.Activity == ThreadActivity.Finished || snapshot.Work?.Intent == WorkIntent.Completed;
    }

    private static string ThreadLabel(ThreadSnapshot snapshot)
    {
        string raw = !string.IsNullOrWhiteSpace(snapshot.Title)
            ? snapshot.Title.Trim()
            : string.IsNullOrWhiteSpace(snapshot.Id.Thread)
                ? "/" + snapshot.Id.Board + "/"
                : "/" + snapshot.Id.Board + "/" + snapshot.Id.Thread;
        return raw.Length <= MaxLabelLength ? raw : raw[..(MaxLabelLength - 1)].TrimEnd() + "…";
    }
}
