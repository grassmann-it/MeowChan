namespace MeowChan.Boards.Base;

using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using MeowChan.Downloader;
using MeowChan.Interfaces;
using MeowChan.Http;
using MeowChan.Notifications;
using Serilog;

/// <summary>A passive board with one explicitly owned, nonoverlapping polling lifetime.</summary>
public abstract class BaseBoard : IBoard, INotifyPropertyChanged, ICheckRequestSource
{
    private readonly object _monitoringLock = new object();
    private PollingTrigger _checkTrigger = new PollingTrigger();
    protected object StateLock { get; } = new object();
    private FailureInfo? _lastCheckFailure;
    private readonly CoalescedSubscriptions<PropertyChangedEventHandler> _propertyChanges;
    private readonly SingleOwnerCallback<Func<IThread, CancellationToken, ValueTask>> _discovery = new SingleOwnerCallback<Func<IThread, CancellationToken, ValueTask>>();
    private RequestPolicyProgress? _requestProgress;
    private ObservedCatalogPages? _directCatalogPages;
    internal Action<ObservedCatalogPages?>? CatalogPagesChanged { get; set; }
    internal bool ObservesCatalogPages => CatalogPagesChanged != null && SessionQueue?.AdaptiveRecheck != null;
    internal void PublishCatalogPages(ObservedCatalogPages? pages) => CatalogPagesChanged?.Invoke(pages);

    // Inside the classic adapter's catalog gate. Only its accepted response can update the page proof.
    // acceptedRoot is the root of the catalog document the board just accepted; the caller keeps it alive.
    internal void PublishDirectCatalogPages(Uri? requested, Uri? actual, System.Text.Json.JsonElement? acceptedRoot, bool conditionalNotModified,
        CancellationToken token)
    {
        if (!ObservesCatalogPages || CatalogEndgameSource.CatalogEndpoint(ImageBoard.Name, BoardCode, BoardUri) is not { } endpoint
            || requested != endpoint || actual != null && actual != endpoint)
        {
            _directCatalogPages = null;
        }
        else
        {
            DateTimeOffset now = SessionQueue!.UtcNow;
            _directCatalogPages = acceptedRoot is { } root ? NumberedCatalogPages.Read(root, now, token)
                : conditionalNotModified && _directCatalogPages != null ? _directCatalogPages with { ObservedAtUtc = now } : null;
        }
        PublishCatalogPages(_directCatalogPages);
    }
    /// <summary>
    /// P-067: the sink owner's admission revision (rules, suppression, ended watches, transient refusals). An
    /// unchanged catalog snapshot that already reached the same sink at the same revision is not reported again.
    /// Null keeps the previous behavior: every check reports every listed thread.
    /// </summary>
    internal Func<long>? DiscoveryRevision { get; set; }
    private IEnumerable<IThread>? _deliveredCatalog;
    private object? _deliveredSink;
    private long _deliveredRevision;
    private long _skippedDiscoveryRounds;
    internal long SkippedDiscoveryRounds => Interlocked.Read(ref _skippedDiscoveryRounds);
    private CancellationTokenSource? _monitoringCancellation;
    private Task? _monitoringTask;
    private DownloadQueue? _sessionQueue;
    internal void AttachSessionQueue(DownloadQueue queue) => _sessionQueue = queue;
    internal long WatchGeneration { get; set; }
    internal DownloadQueue? SessionQueue => _sessionQueue;
    private TimeSpan _monitoringInterval = TimeSpan.FromSeconds(60);

    public abstract IImageBoard ImageBoard { get; }
    public abstract string BoardCode { get; }
    public abstract string Name { get; protected set; }
    public abstract string NiceName { get; }
    public abstract Uri BoardUri { get; }
    protected BaseBoard()
    {
        _propertyChanges = new CoalescedSubscriptions<PropertyChangedEventHandler>(
            handler => handler(this, new PropertyChangedEventArgs(string.Empty)),
            exception => Logger.Error(exception, "Board property observer failed for {BoardCode}", BoardCode));
    }

    protected ILogger Logger => ImageBoard.Logger;
    public event PropertyChangedEventHandler? PropertyChanged
    {
        add => _propertyChanges.Add(value);
        remove => _propertyChanges.Remove(value);
    }
    public IDisposable RegisterDiscoverySink(Func<IThread, CancellationToken, ValueTask> sink) => _discovery.Register(sink);
    public FailureInfo? LastCheckFailure { get { lock (StateLock) { return _lastCheckFailure; } } }
    public BoardSnapshot GetSnapshot(string downloadDirectory)
    {
        lock (StateLock)
        {
            return new BoardSnapshot(new ResourceId(ImageBoard.Name, BoardCode), BoardUri.AbsoluteUri,
                Name, downloadDirectory, _requestProgress, _lastCheckFailure);
        }
    }

    private void SetCheckFailure(FailureInfo? failure)
    {
        lock (StateLock) { _lastCheckFailure = failure; }
        OnPropertyChanged(nameof(LastCheckFailure));
    }

    public RequestPolicyProgress? RequestProgress
    {
        get { lock (StateLock) { return _requestProgress; } }
    }

    /// <summary>Providers clear this in finally after request and body processing finish.</summary>
    protected void SetRequestProgress(RequestPolicyProgress? progress)
    {
        lock (StateLock)
        {
            if (_requestProgress == progress) return;
            _requestProgress = progress;
        }
        OnPropertyChanged(nameof(RequestProgress));
    }

    public abstract Task<IEnumerable<IThread>> GetThreadsAsync(CancellationToken cancellationToken = default);


    public void StartMonitoring(int intervalInSeconds)
    {
        TimeSpan interval = TimeSpan.FromSeconds(intervalInSeconds);
        if (interval.TotalMilliseconds < 1 || interval.TotalMilliseconds > uint.MaxValue - 1)
            throw new ArgumentOutOfRangeException(nameof(intervalInSeconds));

        lock (_monitoringLock)
        {
            if (_monitoringTask != null) return;
            _checkTrigger = new PollingTrigger();
            _monitoringInterval = interval;
            CancellationTokenSource cancellation = new CancellationTokenSource();
            CancellationToken token = cancellation.Token;
            _monitoringCancellation = cancellation;
            _monitoringTask = Task.Run(() => MonitorAsync(token));
        }
    }

    public CheckRequestStatus RequestCheck()
    {
        lock (_monitoringLock)
        {
            if (_sessionQueue?.IsPaused == true) return CheckRequestStatus.Paused;
            if (_monitoringCancellation == null || _monitoringCancellation.IsCancellationRequested
                || _monitoringTask == null || _monitoringTask.IsCompleted) return CheckRequestStatus.Stopping;
            return _checkTrigger.Request();
        }
    }

    public void UpdateMonitoringInterval(TimeSpan interval)
    {
        if (interval.TotalMilliseconds < 1 || interval.TotalMilliseconds > uint.MaxValue - 1)
            throw new ArgumentOutOfRangeException(nameof(interval));
        lock (_monitoringLock) { _monitoringInterval = interval; }
    }

    /// <summary>Requests a stop. Await StopMonitoringAsync before releasing or restarting a board.</summary>
    public void StopMonitoring()
    {
        CancellationTokenSource? cancellation;
        lock (_monitoringLock) { cancellation = _monitoringCancellation; }
        RequestStop(cancellation);
    }

    public async Task StopMonitoringAsync()
    {
        Task? monitoringTask;
        CancellationTokenSource? cancellation;
        lock (_monitoringLock)
        {
            monitoringTask = _monitoringTask;
            cancellation = _monitoringCancellation;
        }
        RequestStop(cancellation);
        if (monitoringTask == null) return;
        await monitoringTask.ConfigureAwait(false);
        lock (_monitoringLock)
        {
            if (ReferenceEquals(_monitoringTask, monitoringTask))
            {
                _monitoringTask = null;
                _monitoringCancellation = null;
                cancellation?.Dispose();
            }
        }
    }

    internal TimeSpan NextMonitoringInterval
    {
        get
        {
            lock (_monitoringLock)
                return _sessionQueue?.BoardWatcherInterval?.Invoke(this) ?? _monitoringInterval;
        }
    }

    private async Task MonitorAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                _checkTrigger.Consume();
                SourceCheckDeferredException? deferredCheck = null;
                try
                {
                    if (_sessionQueue != null) await _sessionQueue.WaitUntilResumedAsync(cancellationToken).ConfigureAwait(false);
                    await CheckForNewThreadsAsync(cancellationToken).ConfigureAwait(false);
                    SetCheckFailure(null);
                }
                catch (SourceCheckDeferredException deferred)
                {
                    PublishCatalogPages(null);
                    // Only proven initial no-send admission may bypass the normal check floor.
                    deferredCheck = deferred;
                    if (deferred.Failure != null) SetCheckFailure(FailureInfo.FromException(deferred.Failure, media: false));
                }
                catch (QueueStoppingException)
                {
                    // The queue can close its source gate before this watch's own token is cancelled.
                    return;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    PublishCatalogPages(null);
                    SetCheckFailure(FailureInfo.FromException(exception, media: false));
                    Logger.Error(exception, "Error checking for new threads on board {BoardCode}", BoardCode);
                }
                cancellationToken.ThrowIfCancellationRequested();
                // The persisted policy is the override. Session updates only affect the fallback.
                TimeSpan interval = NextMonitoringInterval;
                if (deferredCheck != null)
                {
                    TimeSpan due = deferredCheck.Remaining(_sessionQueue?.UtcNow ?? DateTimeOffset.UtcNow);
                    interval = deferredCheck.InitialNoSend ? due : (due > interval ? due : interval);
                }
                await _checkTrigger.WaitOrDelayAsync(token => WaitForNextCheckAsync(interval, token), cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // A requested stop cancels catalog requests and suppresses late discoveries.
        }
        catch (Exception exception)
        {
            SetCheckFailure(FailureInfo.FromException(exception, media: false));
            Logger.Error(exception, "Monitoring stopped unexpectedly for board {BoardCode}", BoardCode);
        }
        finally { PublishCatalogPages(null); }
    }

    protected virtual Task WaitForNextCheckAsync(TimeSpan interval, CancellationToken cancellationToken)
    {
        return Task.Delay(interval, cancellationToken);
    }

    protected virtual async Task CheckForNewThreadsAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        IEnumerable<IThread> threads = await GetThreadsAsync(cancellationToken).ConfigureAwait(false);
        // Read the revision before reporting: a change while this round runs makes the next round report again.
        Func<IThread, CancellationToken, ValueTask>? owner = _discovery.Current;
        long? revision = owner == null ? null : DiscoveryRevision?.Invoke();
        if (revision is long current && ReferenceEquals(threads, _deliveredCatalog) && ReferenceEquals(owner, _deliveredSink)
            && current == _deliveredRevision)
        {
            Interlocked.Increment(ref _skippedDiscoveryRounds);
            return;
        }
        _deliveredCatalog = null;
        foreach (IThread thread in threads)
        {
            if (cancellationToken.IsCancellationRequested) return;
            Func<IThread, CancellationToken, ValueTask>? sink = _discovery.Current;
            if (sink != null) await sink(thread, cancellationToken).ConfigureAwait(false);
        }
        // Only a complete round to the same sink counts as delivered; a failed sink call threw above.
        if (revision is long delivered && !cancellationToken.IsCancellationRequested && ReferenceEquals(owner, _discovery.Current))
        {
            _deliveredCatalog = threads;
            _deliveredSink = owner;
            _deliveredRevision = delivered;
        }
    }

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null) => _propertyChanges.Signal();

    private static void RequestStop(CancellationTokenSource? cancellation)
    {
        try { cancellation?.Cancel(); }
        catch (ObjectDisposedException)
        {
            // Another stop has already drained and released the same lifetime.
        }
    }
}
