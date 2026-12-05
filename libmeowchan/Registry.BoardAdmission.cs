using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Admission;
using MeowChan.Boards.Base;
using MeowChan.Interfaces;
using MeowChan.Persistence;

namespace MeowChan;

public sealed partial class Registry
{
    private BoardAdmissionStore? _boardAdmission;
    public void ConfigureBoardAdmission(BoardAdmissionStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        lock (_state)
        {
            if (_restored || _standaloneStartup != null || _producerStopRequested || _stopping)
                throw new InvalidOperationException("Configure admission before starting or restoring watches.");
            ProfileLease? lease = BoundProfileLease;
            if (lease != null && !ReferenceEquals(lease, store.ProfileLease))
                throw new InvalidOperationException("Admission storage belongs to a different profile lease.");
            _boardAdmission = store;
            _queue.BoardWatcherInterval = board => store.Get(board.BoardUri.AbsoluteUri).WatcherInterval;
        }
        if (store.LoadWarning != null) Warn(store.LoadWarning);
    }

    public BoardAdmissionPolicy GetBoardAdmissionPolicy(string url) => _boardAdmission?.Get(url) ?? BoardAdmissionPolicy.All;

    public BoardAdmissionTarget? ClassifyAdmission(string url)
    {
        if (Resolve(url, out Resource? resource) != AdmissionStatus.Added || resource == null) return null;
        lock (_state) return new(resource.Url, resource.Board != null,
            _watches.TryGetValue(resource.Key, out Watch? watch)
                && watch is { Ready: true, Stopping: false }
                && watch.Thread is not BaseThread { ArchivesOnce: true });
    }

    internal ResourceId? ResolveBoardAdmissionIdentity(string url) =>
        Resolve(url, out Resource? resource) == AdmissionStatus.Added && resource is { Board: not null }
            ? new(resource.Key.Source, resource.Key.Board) : null;

    /// <summary>Only catalog HTTP; never starts a watch, persists intent, or fetches thread/media endpoints.</summary>
    public async Task<BoardAdmissionPreview> PreviewBoardAdmissionAsync(string url, CancellationToken cancellationToken = default)
    {
        if (Resolve(url, out Resource? resource) != AdmissionStatus.Added || resource?.Board == null)
            throw new ArgumentException("A supported board URL is required.", nameof(url));
        IBoard board = resource.Board;
        IThread[] entries = (await board.GetThreadsAsync(cancellationToken).ConfigureAwait(false)).ToArray();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_stopping, this);
            var threads = entries.Select(thread =>
            {
                ResourceKey key = Key(thread);
                bool watching = _watches.TryGetValue(key, out Watch? watch) && watch is { Ready: true, Stopping: false };
                string threadUrl = thread.ThreadUri.AbsoluteUri;
                return new BoardCatalogThread(thread.ThreadId, threadUrl, thread.Title, thread.CatalogOpeningText,
                    _suppressed.Contains(key) || _workResources.TryGetValue(key, out WorkResource? work) && work.Intent == WorkIntent.Suppressed,
                    watching, watching && !_session.DiscoveredThreadUrls.Contains(threadUrl, StringComparer.Ordinal));
            }).ToArray();
            return new(resource.Url, board.NiceName, GetBoardAdmissionPolicy(resource.Url), Array.AsReadOnly(threads))
            { BoardCode = board.BoardCode };
        }
        finally { _gate.Release(); }
    }

    /// <summary>Publishes a durable selection before starting monitoring. Explicit includes reactivate suppressed threads.</summary>
    public async Task<AdmissionResult> ApplyBoardAdmissionAsync(string url, BoardAdmissionPolicy policy, IReadOnlyCollection<string>? reactivateThreadUrls = null)
    {
        using ProfileAdmissionToken? admission = EnterRegistryWriter();
        return await ApplyBoardAdmissionAdmittedAsync(url, policy, reactivateThreadUrls, admission).ConfigureAwait(false);
    }

    internal async Task<AdmissionResult> ApplyBoardAdmissionAdmittedAsync(string url, BoardAdmissionPolicy policy,
        IReadOnlyCollection<string>? reactivateThreadUrls, ProfileAdmissionToken? admission)
    {
        ValidateRegistryAdmission(admission);
        ArgumentNullException.ThrowIfNull(policy);
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_stopping, this);
            EnsureRestoredForPersistence();
            if (Resolve(url, out Resource? resource) != AdmissionStatus.Added || resource?.Board == null)
                throw new ArgumentException("A supported board URL is required.", nameof(url));
            foreach (string exception in policy.Exceptions.Keys)
            {
                if (Resolve(exception, out Resource? candidate) != AdmissionStatus.Added || candidate?.Thread == null
                    || candidate.Url != exception || Key(candidate.Thread.Board) != resource.Key) throw new ArgumentException("Thread choices must belong to this board.");
            }
            if (_boardAdmission == null) throw new InvalidOperationException("Durable board admission storage is not configured.");
            int? previousInterval = _boardAdmission.Get(resource.Url).WatcherIntervalMinutes;
            if (admission != null) _boardAdmission.SaveAdmitted(resource.Url, policy, admission);
            else _boardAdmission.Save(resource.Url, policy);
            if (previousInterval != policy.WatcherIntervalMinutes)
            {
                IBoard? watched;
                lock (_state) watched = _watches.TryGetValue(resource.Key, out Watch? watch) && !watch.Stopping ? watch.Board : null;
                if (watched != null && watched is not BaseBoard)
                    watched.UpdateMonitoringInterval(ResolveBoardMonitoringInterval(watched, _boardInterval));
            }
        }
        finally { _gate.Release(); }
        foreach (var choice in policy.Exceptions.Where(pair => pair.Value == ThreadAdmissionException.Include
            && reactivateThreadUrls?.Contains(pair.Key, StringComparer.Ordinal) == true))
            await AddAdmittedAsync(choice.Key, admission).ConfigureAwait(false);
        SignalChanged();
        // Use normal admission so a previous stopping board lifetime is drained before replacement.
        return await AddAdmittedAsync(url, admission).ConfigureAwait(false);
    }

    private bool AllowsBoardDiscovery(IBoard board, IThread thread)
    {
        BoardAdmissionPolicy policy = _boardAdmission?.Get(board.BoardUri.AbsoluteUri) ?? BoardAdmissionPolicy.All;
        return policy.Evaluate(new(thread.ThreadId, thread.ThreadUri.AbsoluteUri, thread.Title, thread.CatalogOpeningText)).Included;
    }

    // BaseBoard reads the live override when scheduling the next wait, so its setter keeps the fallback.
    private TimeSpan ResolveBoardMonitoringInterval(IBoard board, TimeSpan globalInterval) => board is BaseBoard
        ? globalInterval
        : GetBoardAdmissionPolicy(board.BoardUri.AbsoluteUri).WatcherInterval ?? globalInterval;
}
