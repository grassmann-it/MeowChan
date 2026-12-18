namespace MeowChan.Boards.Base;

using System;
using System.IO;
using System.ComponentModel;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Downloader;
using MeowChan.Interfaces;
using MeowChan.Http;
using MeowChan.Storage;
using MeowChan.Notifications;
using MeowChan.Archive;
using MeowChan.Persistence;
using System.Text.Json;
using Serilog;

/// <summary>
/// Passive thread state. The session explicitly starts and stops its polling lifetime.
/// Property notifications are asynchronous, coalesced invalidations. UI clients must dispatch them.
/// </summary>
public abstract partial class BaseThread : IThread, ICheckRequestSource
{
    private readonly object _monitoringLock = new object();
    private PollingTrigger _checkTrigger = new PollingTrigger();
    private DownloadQueue? _monitoringQueue;
    private readonly object _stateLock = new object();
    private CancellationTokenSource? _monitoringCancellation;
    private Task? _monitoringTask;
    // CancellationToken is only the exact invocation key, never authority. Values
    // are immutable borrowed admissions installed before that monitor is scheduled.
    // No ambient token, epoch lookup, or DownloadItem carries this binding.
    private readonly Dictionary<CancellationToken, ProfileAdmissionToken> _contentMonitorAdmissions = new();
    private TimeSpan _monitoringInterval = TimeSpan.FromSeconds(60);
    private AdaptiveRecheckPolicy? _adaptiveRecheck;
    private HashSet<string> _downloadedMedia = new HashSet<string>(StringComparer.Ordinal);
    private readonly HashSet<(string MediaId, string Variant)> _downloadedVariants = new();
    private int CompletedCountLocked => _downloadedMedia.Count + _downloadedVariants.Count;
    private static readonly StringComparer DestinationComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    // P-089: a single verified destination is held directly as its string; only media verified at several
    // destinations allocate a set. Values are string or HashSet<string> (DestinationComparer).
    private readonly Dictionary<(string MediaId, string Variant), object> _verifiedDestinations = new();
    private readonly Dictionary<string, Dictionary<string, FailureInfo>> _destinationFailures = new Dictionary<string, Dictionary<string, FailureInfo>>(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _mediaFailures = new Dictionary<string, string>(StringComparer.Ordinal);
    private readonly Dictionary<(string MediaId, string Variant), string> _rejectedMedia = new();
    private volatile ThreadSourceState _sourceState = ThreadSourceState.Active;
    private RequestPolicyProgress? _requestProgress;
    // Raw source metadata and display-only OP excerpt have separate provenance.
    private string _title = string.Empty;
    private string _openingTitle = string.Empty;
    private string _visibleOpeningTitle = string.Empty;
    private string _openingTitleWithSpoilers = string.Empty;
    private string? _providerTitleSnapshot;
    // Computed once per input change (called under _stateLock); _title/_openingTitle writers reset it.
    private string? _displayTitleCache;
    private string LegacyTitleLocked => _displayTitleCache ??=
        ThreadTitleText.LegacyIndexTitle(new ResourceId(Board.ImageBoard.Name, Board.BoardCode, ThreadId), _title, _openingTitle);
    // Preserve the public virtual Title extension point without mistaking the base
    // getter's display fallback for provider metadata. Title is synchronous: this
    // thread-local, instance-specific scope cannot change another thread's UI read.
    [ThreadStatic] private static BaseThread? s_sourceTitleRead;
    internal string SourceTitle
    {
        get
        {
            BaseThread? previous = s_sourceTitleRead;
            try { s_sourceTitleRead = this; return Title ?? string.Empty; }
            finally { s_sourceTitleRead = previous; }
        }
    }
    private volatile ThreadActivity _activity = ThreadActivity.Pending;
    private FailureInfo? _lastCheckFailure;
    private readonly CoalescedSubscriptions<PropertyChangedEventHandler> _propertyChanges;
    private readonly SingleOwnerCallback<Action<IThread>> _removal = new SingleOwnerCallback<Action<IThread>>();
    private int _totalMediaCount;
    private ThreadContentContext? _content;
    private bool _contentCandidatesRestored;
    private Func<ThreadSourceState, DateTimeOffset, CapturedThreadSnapshot?, CancellationToken, Task>? _endSink;
    private Func<Task>? _captureSettledSink;
    private DateTimeOffset? _firstEndObservation;
    private TimeProvider _timeProvider = TimeProvider.System;
    private CapturedThreadSnapshot? _restoredFinalSnapshot;
    /// <summary>Providers opt in when their poll path supplies captured posts and uses durable selection.</summary>
    public virtual bool SupportsContent => false;
    internal virtual bool RoutesChanMedia => false;

    protected BaseThread()
    {
        _propertyChanges = new CoalescedSubscriptions<PropertyChangedEventHandler>(
            handler => handler(this, new PropertyChangedEventArgs(string.Empty)),
            exception => Logger.Error(exception, "Thread property observer failed for {ThreadId}", ThreadId));
    }

    protected ILogger Logger => Board.ImageBoard.Logger;
    public event PropertyChangedEventHandler? PropertyChanged
    {
        add { if (value != null) _propertyChanges.Add(value); }
        remove { if (value != null) _propertyChanges.Remove(value); }
    }
    public IDisposable RegisterRemovalSink(Action<IThread> sink) => _removal.Register(sink);
    internal void SetLifecycleSinks(Func<ThreadSourceState, DateTimeOffset, CapturedThreadSnapshot?, CancellationToken, Task> endSink, Func<Task> captureSettledSink)
    {
        _endSink = endSink;
        _captureSettledSink = captureSettledSink;
    }
    internal void SetTimeProvider(TimeProvider timeProvider) => _timeProvider = timeProvider;

    internal void RestoreDurableState(WorkResource resource)
    {
        WatchGeneration = resource.Generation;
        ArchivesOnce = resource.ArchiveOnce;
        _archiveOncePending = resource.CapturePending;
        if (ArchivesOnce && resource.ArchiveOnceFailure is { } failure)
        {
            SetCheckFailure(failure);
            Activity = ThreadActivity.Error;
        }
        OutputDirectory = resource.OutputRoot;
        _firstEndObservation = resource.EndObservedAt;
        if (resource.FinalSnapshotJson != null)
        {
            CapturedThreadSnapshot snapshot = JsonSerializer.Deserialize<CapturedThreadSnapshot>(resource.FinalSnapshotJson)
                ?? throw new InvalidDataException("The durable final snapshot contains null.");
            // The work barrier can settle with capture disabled. Only a confirmed archive commit
            // for this observation makes it safe to drop reply HTML.
            RememberFinalSnapshot(snapshot);
        }
        if (resource.Source != ThreadSourceStateValue.Active)
            MarkPollingTerminal(resource.Source == ThreadSourceStateValue.Archived ? ThreadSourceState.Archived : ThreadSourceState.NotFound);
    }

    internal long WatchGeneration { get; private set; }
    internal DownloadItem BindRestoredMediaFilter(DownloadItem item, bool explicitRetry = false)
        => _content?.BindRestoredMediaFilter(item, this, explicitRetry) ?? item;

    internal void PublishMediaFilterOmission(string mediaIdentifier, string destinationPath, bool noMatch, string reason, string variant = "original")
    {
        if (!noMatch) { ReportMediaFailure(mediaIdentifier, new MediaFilterOmissionException(false, reason), destinationPath, variant); return; }
        lock (_stateLock)
        {
            if (_destinationFailures.TryGetValue(mediaIdentifier, out Dictionary<string, FailureInfo>? failures))
            { failures.Remove(GetDestinationKey(destinationPath)); RefreshMediaFailureLocked(mediaIdentifier); }
            _activity = _mediaFailures.Count > 0 ? ThreadActivity.Error
                : CompletedCountLocked >= _totalMediaCount - (_content?.Snapshot.ExcludedMedia ?? 0) ? ThreadActivity.Finished : ThreadActivity.Downloading;
        }
        OnPropertyChanged();
    }

    internal void RestoreDurableMedia(IReadOnlyList<MediaWork> media, bool restoreVerification)
    {
        lock (_stateLock)
        {
            _totalMediaCount = Math.Max(_totalMediaCount, media.Select(item => (item.MediaIdentifier, item.Variant)).Distinct().Count());
            foreach (MediaWork item in media)
            {
                _journalDestinations.TryAdd((item.MediaIdentifier, item.Variant), (item.DestinationPath, item.LegacyPath));
                if (item.Status == MediaWorkStatus.Succeeded)
                {
                    AddCompletedLocked(item.MediaIdentifier, item.Variant);
                    if (restoreVerification && item.VerificationReceipt != null)
                        AddVerifiedDestinationLocked((item.MediaIdentifier, item.Variant), GetDestinationKey(item.DestinationPath));
                }
                else if (item.Status != MediaWorkStatus.Excluded && item.HasFailure)
                {
                    if (!_destinationFailures.TryGetValue(item.MediaIdentifier, out Dictionary<string, FailureInfo>? failures))
                        _destinationFailures[item.MediaIdentifier] = failures = new Dictionary<string, FailureInfo>(DestinationComparer);
                    failures[item.DestinationPath] = item.FailureReason switch
                    {
                        MediaWorkFailureReason.ResponseEnded => new(FailureKind.Network, string.Empty) { DiagnosticCode = FailureDiagnostics.ResponseEndedCode },
                        MediaWorkFailureReason.BrowserChallenge => new(FailureKind.Http, string.Empty) { DiagnosticCode = BrowserChallengeException.Code },
                        MediaWorkFailureReason.Storage => new(FailureKind.Storage, item.Failure ?? string.Empty),
                        _ => new(item.HttpStatus != null ? FailureKind.Http : FailureKind.Unknown,
                            item.Failure ?? string.Empty, item.HttpStatus is int status ? (System.Net.HttpStatusCode)status : null)
                    };
                    RefreshMediaFailureLocked(item.MediaIdentifier);
                }
            }
        }
        OnPropertyChanged();
    }
    public FailureInfo? LastCheckFailure { get { lock (_stateLock) { return _lastCheckFailure; } } }

    public ThreadSnapshot GetSnapshot(DownloadCounts downloads)
    {
        lock (_stateLock)
        {
            Dictionary<string, FailureInfo> failures = new Dictionary<string, FailureInfo>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, Dictionary<string, FailureInfo>> entry in _destinationFailures)
                failures.Add(entry.Key, entry.Value.Values.Last());
            return new ThreadSnapshot(new ResourceId(Board.ImageBoard.Name, Board.BoardCode, ThreadId),
                Url, _providerTitleSnapshot ?? LegacyTitleLocked, DownloadDirectory, _activity, _sourceState, _requestProgress,
                _totalMediaCount, CompletedCountLocked,
                new ReadOnlyDictionary<string, FailureInfo>(failures), _lastCheckFailure, downloads)
            {
                Content = _content?.Snapshot,
                DisplayTitleSource = new(_providerTitleSnapshot ?? _title, _visibleOpeningTitle, _openingTitleWithSpoilers),
                LastCheckAtUtc = _lastCheckAtUtc,
                NextCheckAtUtc = _nextCheckAtUtc,
                Endgame = _sourceState == ThreadSourceState.Active && _activity is not (ThreadActivity.SourceUnavailable or ThreadActivity.Stopped)
                    && Volatile.Read(ref _monitoringQueue)?.AdaptiveRecheck != null ? Volatile.Read(ref _endgame) : null
            };
        }
    }

    private void SetCheckFailure(FailureInfo? failure, DateTimeOffset? checkedAt = null)
    {
        lock (_stateLock)
        {
            _lastCheckFailure = failure;
            if (checkedAt.HasValue) _lastCheckAtUtc = checkedAt;
        }
        OnPropertyChanged(nameof(LastCheckFailure));
    }

    public abstract IBoard Board { get; }
    public abstract string ThreadId { get; }
    public abstract string NiceName { get; }
    public abstract Uri ThreadUri { get; }
    public string Url => ThreadUri.ToString();
    public string DownloadDirectory => StorageLayout.GetThreadDirectory(OutputDirectory, this);
    protected string OutputDirectory { get; private set; } = "Downloads";
    private Func<string>? _mediaOutputRoot;
    private Func<DownloadRootBinding?>? _readConfirmedChanRoot;
    private Func<CancellationToken, Task<IDisposable>>? _enterChanMediaAdmission;
    private Func<CancellationToken, Task>? _beforeChanMediaAdmission;
    private bool _durableFinalSnapshot;
    private readonly Dictionary<(string MediaId, string Variant), (string Destination, string? Legacy)> _journalDestinations = new();
    private readonly Dictionary<(string MediaId, string Variant), string> _finalDestinations = new();

    internal void SetChanMediaRouting(Func<string> readRoot, Func<DownloadRootBinding?> readConfirmedRoot,
        Func<CancellationToken, Task<IDisposable>> enter,
        Func<CancellationToken, Task> beforeAdmission, bool durableFinalSnapshot)
    {
        _mediaOutputRoot = readRoot;
        _readConfirmedChanRoot = readConfirmedRoot;
        _enterChanMediaAdmission = enter;
        _beforeChanMediaAdmission = beforeAdmission;
        _durableFinalSnapshot = durableFinalSnapshot;
    }

    internal string MediaOutputRoot => _mediaOutputRoot?.Invoke() ?? OutputDirectory;
    internal Func<ThreadWorkSnapshot?>? ReadJournalWork { get; set; }
    internal bool HasChanMediaRouting => _enterChanMediaAdmission != null;
    internal async ValueTask<IDisposable?> EnterChanMediaAdmissionAsync(CancellationToken token) =>
        _enterChanMediaAdmission == null ? null : await _enterChanMediaAdmission(token).ConfigureAwait(false);

    internal Task LoadSavedMediaDestinationsAsync(CancellationToken cancellationToken) =>
        _content?.LoadSavedDestinationsAsync(cancellationToken) ?? Task.CompletedTask;

    internal CandidateMetadata? FindSavedMediaMetadata(string mediaId, string variant)
    {
        CandidateMetadata? metadata = _content?.FindDecision(mediaId, variant)?.Metadata;
        if (metadata == null) return null;
        string? savedPath = _content?.FindPreviouslySavedDestination(mediaId, variant);
        if (savedPath != null && File.Exists(savedPath)) return metadata;
        return IsMediaDownloaded(mediaId, variant) && File.Exists(metadata.DestinationPath) ? metadata : null;
    }

    internal void RememberJournalDestination(DownloadItem item)
    {
        lock (_stateLock)
            _journalDestinations.TryAdd((item.MediaIdentifier, item.Variant), (item.DestinationPath, item.LegacyPath));
    }

    internal (string Destination, string? Legacy) ResolveStandaloneMediaPath(
        IReadOnlyDictionary<string, DownloadItem> known, string key, string mediaId, string variant,
        string destination, string? legacy)
    {
        if (HasChanMediaRouting) return (destination, legacy);
        lock (_stateLock)
            if (_journalDestinations.TryGetValue((mediaId, variant), out var saved)) return saved;
        if (known.TryGetValue(key, out DownloadItem? previous))
            return (previous.DestinationPath, previous.LegacyPath);
        return (_content?.FindPreviouslySavedDestination(mediaId, variant) ?? destination, legacy);
    }

    private (string Destination, string? Legacy) ResolveObservedMediaPath(string mediaId, string variant,
        string destination, string? legacy, string outputRoot)
    {
        string? final;
        lock (_stateLock)
        {
            if (_journalDestinations.TryGetValue((mediaId, variant), out var saved)) return saved;
            final = _finalDestinations.GetValueOrDefault((mediaId, variant));
        }
        if (_content?.FindDecision(mediaId, variant) is { } decision)
            return (decision.Metadata.DestinationPath, decision.Metadata.LegacyPath);
        string? accepted = final ?? _content?.FindPreviouslySavedDestination(mediaId, variant)
            ?? _content?.FindCapturedDestination(mediaId, variant);
        string directory = Path.GetDirectoryName(destination)!;
        string? previousRoot = StorageLayout.FindThreadRoot(directory, this);
        if (previousRoot == null) return (accepted ?? destination, legacy);
        if (accepted != null)
            outputRoot = StorageLayout.FindThreadRoot(Path.GetDirectoryName(accepted)!, this) ?? previousRoot;
        if (DestinationComparer.Equals(previousRoot, outputRoot)) return (accepted ?? destination, legacy);
        if (legacy != null)
            legacy = Path.Combine(outputRoot, Path.GetRelativePath(previousRoot, legacy));
        return (accepted ?? Path.Combine(StorageLayout.GetThreadDirectory(outputRoot, this), Path.GetFileName(destination)), legacy);
    }

    internal DownloadItem RouteObservedMedia(DownloadItem item, string outputRoot)
    {
        var (destination, legacy) = ResolveObservedMediaPath(item.MediaIdentifier, item.Variant, item.DestinationPath,
            item.LegacyPath, outputRoot);
        return item.WithObservedPaths(destination, legacy);
    }

    internal DownloadRootBinding? ConfirmedChanRoot => _readConfirmedChanRoot?.Invoke();

    private CapturedThreadSnapshot RouteObservedCapture(CapturedThreadSnapshot snapshot, string outputRoot) =>
        snapshot with { Posts = snapshot.Posts.Select(post => post.Attachments == null ? post : post with
        {
            Attachments = post.Attachments.Select(attachment => attachment is { MediaId: { } id, PlannedPath: { } path }
                ? attachment with { PlannedPath = ResolveObservedMediaPath(id, attachment.Variant, path, null, outputRoot).Destination }
                : attachment).ToArray()
        }).ToArray() };

    internal CapturedThreadSnapshot RouteFrozenObservedCapture(CapturedThreadSnapshot snapshot, string outputRoot)
    {
        CapturedPost[]? routedPosts = null;
        for (int postIndex = 0; postIndex < snapshot.Posts.Count; postIndex++)
        {
            CapturedPost post = snapshot.Posts[postIndex];
            if (post.Attachments is not { Count: > 0 } attachments) continue;

            CapturedAttachment[]? routedAttachments = null;
            for (int index = 0; index < attachments.Count; index++)
            {
                CapturedAttachment attachment = attachments[index];
                if (attachment is not { MediaId: { } id, PlannedPath: { } path }) continue;
                string destination = ResolveObservedMediaPath(id, attachment.Variant, path, null, outputRoot).Destination;
                if (string.Equals(destination, path, StringComparison.Ordinal)) continue;
                routedAttachments ??= attachments.ToArray();
                routedAttachments[index] = attachment with { PlannedPath = destination };
            }
            if (routedAttachments is null) continue;
            routedPosts ??= snapshot.Posts.ToArray();
            routedPosts[postIndex] = post with { Attachments = Array.AsReadOnly(routedAttachments) };
        }
        return routedPosts is null ? snapshot : snapshot with { Posts = Array.AsReadOnly(routedPosts) };
    }

    private void RememberFinalSnapshot(CapturedThreadSnapshot? snapshot)
    {
        _restoredFinalSnapshot = snapshot;
        if (snapshot == null || !_durableFinalSnapshot) return;
        lock (_stateLock)
            foreach (CapturedPost post in snapshot.Posts)
                foreach (CapturedAttachment attachment in post.Attachments ?? Array.Empty<CapturedAttachment>())
                    if (attachment.MediaId != null && attachment.PlannedPath != null)
                        _finalDestinations.TryAdd((attachment.MediaId, attachment.Variant), attachment.PlannedPath);
    }
    protected virtual TimeSpan MinimumRecheckInterval => TimeSpan.FromMilliseconds(1);

    public ThreadSourceState SourceState
    {
        get { lock (_stateLock) { return _sourceState; } }
    }

    public RequestPolicyProgress? RequestProgress
    {
        get { lock (_stateLock) { return _requestProgress; } }
    }

    /// <summary>Providers clear this in finally after request and body processing finish.</summary>
    protected void SetRequestProgress(RequestPolicyProgress? progress)
    {
        lock (_stateLock)
        {
            if (_requestProgress == progress) return;
            _requestProgress = progress;
        }
        OnPropertyChanged(nameof(RequestProgress));
    }

    public IReadOnlyDictionary<string, string> MediaFailures
    {
        get
        {
            lock (_stateLock)
            {
                return new Dictionary<string, string>(_mediaFailures, StringComparer.Ordinal);
            }
        }
    }

    public virtual string Title
    {
        get { lock (_stateLock) { return ReferenceEquals(s_sourceTitleRead, this) ? _title : LegacyTitleLocked; } }
        set
        {
            // Missing metadata never invalidates a known real title. In particular,
            // "Unknown" and "Thread 123" are not magic placeholder strings.
            if (string.IsNullOrWhiteSpace(value)) return;
            lock (_stateLock)
            {
                if (_title == value) return;
                _title = value;
                _displayTitleCache = null;
                _providerTitleSnapshot = null;
            }
            OnPropertyChanged();
            OnPropertyChanged(nameof(NiceName));
        }
    }

    internal void SetOpeningTitle(string? plainText, bool restoreOnly = false, string? html = null)
    {
        if (restoreOnly)
        {
            lock (_stateLock)
                if (_openingTitle.Length > 0) return;
        }

        string display = ThreadTitleText.FromPlainText(plainText);
        string visible = html == null ? ThreadTitleText.FromVisiblePlainText(plainText) : ThreadTitleText.FromHtml(html);
        string revealed = html == null ? visible : ThreadTitleText.FromHtml(html, showSpoilers: true);
        lock (_stateLock)
        {
            if (restoreOnly && _openingTitle.Length > 0
                || _openingTitle == display && _visibleOpeningTitle == visible && _openingTitleWithSpoilers == revealed) return;
            _openingTitle = display;
            _visibleOpeningTitle = visible;
            _openingTitleWithSpoilers = revealed;
            _displayTitleCache = null;
        }
        OnPropertyChanged();
    }

    internal void RestoreTitleMetadata(string sourceTitle, string openingTitle, string? openingHtml = null)
    {
        string current = SourceTitle;
        if (string.IsNullOrWhiteSpace(current) && !string.IsNullOrWhiteSpace(sourceTitle))
        {
            Title = sourceTitle;
            current = SourceTitle;
        }
        RememberProviderTitle(current);
        SetOpeningTitle(openingTitle, restoreOnly: true, html: openingHtml);
        OnPropertyChanged();
    }

    private void RememberProviderTitle(string title)
    {
        // Mirror a provider-owned virtual title during awaited bind/observation,
        // not from GetSnapshot: passive snapshots must not execute external getters.
        if (string.IsNullOrWhiteSpace(title)) return;
        lock (_stateLock) _providerTitleSnapshot = title;
    }

    public string Status
    {
        get
        {
            ThreadActivity activity = Activity;
            return activity switch
            {
                ThreadActivity.NoMedia => "No media found",
                ThreadActivity.NotFound => "Not found",
                _ => activity.ToString()
            };
        }
    }

    public ThreadActivity Activity
    {
        get { lock (_stateLock) { return _activity; } }
        set
        {
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            ThreadActivity previous;
            FailureInfo? failure = null;
            string? stage = null;
            lock (_stateLock)
            {
                if (_mediaFailures.Count > 0 && value is ThreadActivity.Finished or ThreadActivity.Downloading or ThreadActivity.Pending)
                    value = ThreadActivity.Error;
                if (_activity == value) return;
                previous = _activity;
                _activity = value;
                if (value == ThreadActivity.Error)
                {
                    if ((failure = _lastCheckFailure) != null) stage = "source check";
                    else if ((failure = _content?.Snapshot.SelectionFailure) != null) stage = "media selection";
                    else if ((failure = _destinationFailures.Values.SelectMany(failures => failures.Values).FirstOrDefault()) != null)
                        stage = "attachment";
                }
            }
            if (!IsRoutineActivity(previous) || !IsRoutineActivity(value)) Interlocked.Increment(ref _stateVersion);
            OnPropertyChanged();
            // A switched-off source moves every watched thread of it at once; the source itself reports that single
            // transition, so entering or leaving the state is only a debug detail per thread. Every recheck flips
            // between the routine states, so only entering or leaving an error, gone or stopped state is information.
            if (value == ThreadActivity.Error)
            {
                Logger.Write(ActivityLogLevel(previous, value),
                    "Thread {ThreadId} activity changed to: {Activity} ({Source}/{Board}; stage: {FailureStage}; kind: {FailureKind}; HTTP: {HttpStatus}; code: {DiagnosticCode})",
                    ThreadId, value, Board.ImageBoard.Name, Board.BoardCode, stage, failure?.Kind, (int?)failure?.HttpStatusCode, failure?.DiagnosticCode);
            }
            else Logger.Write(ActivityLogLevel(previous, value), "Thread {ThreadId} activity changed to: {Activity}", ThreadId, value);
        }
    }

    internal static Serilog.Events.LogEventLevel ActivityLogLevel(ThreadActivity previous, ThreadActivity value) =>
        value == ThreadActivity.SourceUnavailable || previous == ThreadActivity.SourceUnavailable
            || IsRoutineActivity(previous) && IsRoutineActivity(value)
            ? Serilog.Events.LogEventLevel.Debug : Serilog.Events.LogEventLevel.Information;

    internal static bool IsRoutineActivity(ThreadActivity activity) => activity is ThreadActivity.Pending
        or ThreadActivity.Checking or ThreadActivity.Downloading or ThreadActivity.Finished or ThreadActivity.NoMedia;

    public int TotalMediaCount
    {
        get { lock (_stateLock) { return _totalMediaCount; } }
        set
        {
            lock (_stateLock)
            {
                if (_totalMediaCount == value) return;
                _totalMediaCount = value;
            }
            OnPropertyChanged();
            OnPropertyChanged(nameof(Progress));
        }
    }

    public int DownloadedMediaCount
    {
        get { lock (_stateLock) { return CompletedCountLocked; } }
    }

    public string Progress
    {
        get
        {
            lock (_stateLock)
            {
                if (_totalMediaCount == 0) return "0 / 0 (0%)";
                double percent = (double)CompletedCountLocked / _totalMediaCount * 100;
                return $"{CompletedCountLocked} / {_totalMediaCount} ({percent:0.##}%)";
            }
        }
    }

    /// <summary>Gets a snapshot, or replaces the completed-media set with a copy.</summary>
    public HashSet<string> DownloadedMedia
    {
        get
        {
            lock (_stateLock)
            {
                return new HashSet<string>(_downloadedMedia, StringComparer.Ordinal);
            }
        }
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            HashSet<string> snapshot = new HashSet<string>(value, StringComparer.Ordinal);
            lock (_stateLock)
            {
                _downloadedMedia = snapshot;
                _verifiedDestinations.Clear();
                _downloadedVariants.Clear();
                foreach (string mediaIdentifier in snapshot)
                    _verifiedDestinations[(mediaIdentifier, "original")] = string.Empty;
            }
            Interlocked.Increment(ref _localMediaEvidence);
            OnPropertyChanged(nameof(DownloadedMedia));
            OnPropertyChanged(nameof(DownloadedMediaCount));
            OnPropertyChanged(nameof(Progress));
        }
    }

    public void StartMonitoring(DownloadQueue queue, string outputDirectory, TimeSpan interval)
        => StartMonitoringCore(null, queue, outputDirectory, interval);

    // Registry.StartWatchProducer passes its exact Use.Admission. Registry retains
    // that Use until StopMonitoringAsync has awaited this complete monitor lifetime.
    internal void StartMonitoringAdmitted(ProfileAdmissionToken admission, DownloadQueue queue,
        string outputDirectory, TimeSpan interval)
    {
        ArgumentNullException.ThrowIfNull(admission);
        _content?.ValidateAdmission(admission);
        StartMonitoringCore(admission, queue, outputDirectory, interval);
    }

    private void StartMonitoringCore(ProfileAdmissionToken? admission, DownloadQueue queue,
        string outputDirectory, TimeSpan interval)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        if (interval.TotalMilliseconds < 1 || interval.TotalMilliseconds > uint.MaxValue - 1)
            throw new ArgumentOutOfRangeException(nameof(interval));

        lock (_monitoringLock)
        {
            if (_monitoringTask != null) return;
            _checkTrigger = new PollingTrigger();
            _monitoringQueue = queue;
            OutputDirectory = outputDirectory;
            _monitoringInterval = interval;
            CancellationTokenSource cancellation = new CancellationTokenSource();
            CancellationToken token = cancellation.Token;
            _monitoringCancellation = cancellation;
            if (admission != null) _contentMonitorAdmissions.Add(token, admission);
            _monitoringTask = Task.Run(() => ArchivesOnce
                ? ArchiveOnceAsync(queue, token)
                : MonitorAsync(queue, token));
        }
    }

    internal bool HasRunningMonitor
    {
        get
        {
            lock (_monitoringLock)
                return _monitoringTask is { IsCompleted: false }
                    && _monitoringCancellation is { IsCancellationRequested: false };
        }
    }

    public CheckRequestStatus RequestCheck()
    {
        lock (_monitoringLock)
        {
            if (!CanRequestSourceCheck) return CheckRequestStatus.Unsupported;
            if (_monitoringQueue?.IsPaused == true) return CheckRequestStatus.Paused;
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
                _adaptiveRecheck = null;
                if (cancellation != null) _contentMonitorAdmissions.Remove(cancellation.Token);
                cancellation?.Dispose();
            }
        }
        SetNextCheck(null);
    }

    private ProfileAdmissionToken? ContentAdmissionFor(CancellationToken cancellationToken)
    {
        // A saved callback from a drained/cancelled monitor must fail, never fall
        // back to standalone ownership or pick up a successor's current admission.
        cancellationToken.ThrowIfCancellationRequested();
        lock (_monitoringLock)
            return _contentMonitorAdmissions.GetValueOrDefault(cancellationToken);
    }

    // Explicit provider child-cancellation bridge. Only a known original monitor
    // token can lend monitor authority; an ordinary direct check stays standalone.
    // The scope is passed explicitly, never installed as ambient/current state.
    internal ContentCancellationScope BindContentCancellationScope(CancellationToken monitorToken,
        CancellationToken childToken)
    {
        ProfileAdmissionToken? admission = ContentAdmissionFor(monitorToken);
        childToken.ThrowIfCancellationRequested();
        if (admission != null) _content?.ValidateAdmission(admission);
        return new ContentCancellationScope(this, monitorToken, childToken, admission);
    }

    internal sealed class ContentCancellationScope : IDisposable
    {
        private readonly BaseThread _owner;
        private readonly ThreadContentContext? _content;
        private readonly CancellationToken _monitorToken;
        private readonly CancellationToken _childToken;
        private readonly ProfileAdmissionToken? _admission;
        private int _retired;

        internal ContentCancellationScope(BaseThread owner, CancellationToken monitorToken,
            CancellationToken childToken, ProfileAdmissionToken? admission)
        {
            _owner = owner;
            _content = owner._content;
            _monitorToken = monitorToken;
            _childToken = childToken;
            _admission = admission;
        }

        internal ProfileAdmissionToken? Resolve(BaseThread owner, CancellationToken childToken)
        {
            if (!ReferenceEquals(owner, _owner) || !ReferenceEquals(owner._content, _content)
                || childToken != _childToken || Volatile.Read(ref _retired) != 0)
                throw new InvalidOperationException("Content cancellation scope is retired or belongs to another invocation.");
            childToken.ThrowIfCancellationRequested();
            ProfileAdmissionToken? bound = owner.ContentAdmissionFor(_monitorToken);
            if (!ReferenceEquals(bound, _admission))
                throw new InvalidOperationException("Content monitor generation is no longer bound.");
            return _admission;
        }

        internal CancellationToken MonitorToken => _monitorToken;

        // Borrowed authority only: no admission is acquired or disposed here. A
        // saved scope rejects even when its disposed linked CTS was never cancelled.
        public void Dispose() => Interlocked.Exchange(ref _retired, 1);
    }

    private ProfileAdmissionToken? ContentAdmissionFor(CancellationToken cancellationToken,
        ContentCancellationScope? scope) => scope == null ? ContentAdmissionFor(cancellationToken)
            : scope.Resolve(this, cancellationToken);

    private void UpdateAdaptiveRecheckLocked(AdaptiveRecheckSettings? settings)
    {
        if (_adaptiveRecheck?.Settings != settings)
            _adaptiveRecheck = settings == null ? null : new AdaptiveRecheckPolicy(settings);
    }

    private AdaptiveRecheckSettings? GetAdaptiveRecheckSettings(DownloadQueue queue)
        => queue.AdaptiveRecheck is { } settings && SupportsContent ? settings : null;

    private void ObserveAdaptivePosts(IReadOnlyList<CapturedPost> posts, CancellationToken monitorToken)
    {
        lock (_monitoringLock)
            if (_adaptiveRecheck != null && _monitoringCancellation?.Token == monitorToken && !monitorToken.IsCancellationRequested)
                _adaptiveRecheck.ObservePosts(posts);
    }

    private async Task MonitorAsync(DownloadQueue queue, CancellationToken cancellationToken)
    {
        try
        {
            TimeSpan firstDelay;
            lock (_monitoringLock)
            {
                firstDelay = _firstCheckDelay;
                _firstCheckDelay = TimeSpan.Zero;
            }
            if (firstDelay > TimeSpan.Zero)
            {
                SetNextCheck(queue.UtcNow + firstDelay);
                await _checkTrigger.WaitOrDelayAsync(token => Task.Delay(firstDelay, queue.Clock, token), cancellationToken)
                    .ConfigureAwait(false);
            }
            bool firstCheck = true;
            while (!cancellationToken.IsCancellationRequested)
            {
                _checkTrigger.Consume();
                if (firstCheck)
                {
                    firstCheck = false;
                    if (MeowChan.Diagnostics.PerformanceWorkCounters.IsSharedActive)
                        MeowChan.Diagnostics.PerformanceWorkCounters.Shared.AddFirstCheck();
                }
                SourceCheckDeferredException? deferredCheck = null;
                bool sourceUnavailable = false;
                bool succeeded = false;
                ThreadActivity previousActivity = Activity;
                try
                {
                    await queue.WaitUntilResumedAsync(cancellationToken).ConfigureAwait(false);
                    AdaptiveRecheckSettings? adaptive = GetAdaptiveRecheckSettings(queue);
                    lock (_monitoringLock)
                        UpdateAdaptiveRecheckLocked(adaptive);
                    await checkThreadAsync(queue, cancellationToken).ConfigureAwait(false);
                    SetCheckFailure(null, queue.UtcNow);
                    succeeded = true;
                }
                catch (SourceCheckDeferredException deferred)
                {
                    // Only proven initial no-send admission may bypass the normal check floor.
                    deferredCheck = deferred;
                    if (deferred.Failure != null)
                        SetCheckFailure(FailureInfo.FromException(deferred.Failure, media: false),
                            deferred.InitialNoSend ? null : queue.UtcNow);
                    if (LastCheckFailure != null) Activity = ThreadActivity.Error;
                    else if (Activity == ThreadActivity.Checking) Activity = previousActivity;
                }
                catch (SourceUnavailableException)
                {
                    // A switched-off source is expected, not an error: neutral state, no failure record, no stack trace.
                    sourceUnavailable = true;
                    SetCheckFailure(null);
                    Activity = ThreadActivity.SourceUnavailable;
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
                    SetCheckFailure(FailureInfo.FromException(exception, media: false), queue.UtcNow);
                    Activity = ThreadActivity.Error;
                    Logger.Error(exception, "Error checking thread {ThreadId}", ThreadId);
                }
                cancellationToken.ThrowIfCancellationRequested();
                if (sourceUnavailable)
                {
                    // No polling while the source is off: wait for its availability signal (an explicit check request
                    // only re-tests it) instead of re-checking every cycle.
                    SetNextCheck(null);
                    await _checkTrigger.WaitOrDelayAsync(WaitForSourceAvailableAsync, cancellationToken).ConfigureAwait(false);
                    continue;
                }
                long finished = System.Diagnostics.Stopwatch.GetTimestamp();
                if (SourceState != ThreadSourceState.Active && !(_content?.NeedsRetry ?? false))
                {
                    // Keep the owned lifetime available for explicit retry of known terminal media.
                    SetNextCheck(null);
                    await _checkTrigger.WaitForRequestAsync(cancellationToken).ConfigureAwait(false);
                    continue;
                }
                TimeSpan interval;
                AdaptiveRecheckSettings? currentAdaptive = GetAdaptiveRecheckSettings(queue);
                lock (_monitoringLock)
                {
                    UpdateAdaptiveRecheckLocked(currentAdaptive);
                    interval = _adaptiveRecheck?.AfterCheck(succeeded) ?? _monitoringInterval;
                }
                TimeSpan minimumInterval = MinimumRecheckInterval;
                if (interval < minimumInterval) interval = minimumInterval;
                if (deferredCheck != null)
                {
                    TimeSpan due = deferredCheck.Remaining(queue.UtcNow);
                    interval = deferredCheck.InitialNoSend ? due : (due > interval ? due : interval);
                }
                else if (succeeded && currentAdaptive is { FollowUpJitter.Ticks: > 0 })
                {
                    // P-096: spread synchronized watches. Only an automatic follow-up after success; failures and provider
                    // deadlines keep their exact delay, a manual check still wakes the wait at once.
                    TimeSpan planned = interval;
                    interval = currentAdaptive.WithFollowUpJitter(interval);
                    MeowChan.Diagnostics.PerformanceDiagnostics.Record("watch.jitter", "follow-up", watch: Url,
                        value: (long)(interval - planned).TotalMilliseconds);
                }
                bool useCatalogEndgame = succeeded && deferredCheck == null && currentAdaptive != null
                    && CatalogEndgameSource.Supports(Board.ImageBoard.Name);
                // Once per check end (or endgame interval change); the shell counts down from the final scheduled time.
                if (!useCatalogEndgame) SetNextCheck(queue.UtcNow + interval);
                bool requested = await _checkTrigger.WaitOrDelayAsync(
                    token => useCatalogEndgame
                        ? WaitWithCatalogEndgameAsync(queue, interval, minimumInterval, token)
                        : WaitForNextCheckAsync(interval, token), cancellationToken).ConfigureAwait(false);
                if (requested && deferredCheck?.InitialNoSend != true)
                {
                    TimeSpan remaining = minimumInterval - System.Diagnostics.Stopwatch.GetElapsedTime(finished);
                    if (remaining > TimeSpan.Zero) await Task.Delay(remaining, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // A requested stop cancels both the provider request and the polling delay.
        }
        catch (Exception exception)
        {
            SetCheckFailure(FailureInfo.FromException(exception, media: false));
            Activity = ThreadActivity.Error;
            Logger.Error(exception, "Monitoring stopped unexpectedly for thread {ThreadId}", ThreadId);
        }
    }

    protected virtual Task WaitForNextCheckAsync(TimeSpan interval, CancellationToken cancellationToken)
    {
        return Task.Delay(interval, cancellationToken);
    }

    /// <summary>Completes when a source reported through <see cref="SourceUnavailableException"/> may be polled again.
    /// The default re-tests once per monitoring interval; sources with an availability signal complete on it.</summary>
    protected virtual Task WaitForSourceAvailableAsync(CancellationToken cancellationToken)
    {
        TimeSpan interval;
        lock (_monitoringLock) { interval = _monitoringInterval; }
        return Task.Delay(interval, cancellationToken);
    }

    /// <summary>Ends source polling after the current snapshot without stopping queued media jobs.</summary>
    protected void MarkPollingTerminal(ThreadSourceState state)
    {
        if (state != ThreadSourceState.Archived && state != ThreadSourceState.NotFound)
            throw new ArgumentOutOfRangeException(nameof(state));
        lock (_stateLock)
        {
            if (_sourceState == state) return;
            _sourceState = state;
        }
        OnPropertyChanged(nameof(SourceState));
    }

    protected Task ObserveSourceEndAsync(ThreadSourceState state, CapturedThreadSnapshot? finalSnapshot = null) =>
        ObserveSourceEndWithCancellationAsync(state, finalSnapshot, CancellationToken.None);

    internal async Task ObserveSourceEndWithCancellationAsync(ThreadSourceState state, CapturedThreadSnapshot? finalSnapshot, CancellationToken cancellationToken)
    {
        if (state == ThreadSourceState.Active) throw new ArgumentOutOfRangeException(nameof(state));
        cancellationToken.ThrowIfCancellationRequested();
        DateTimeOffset first = _firstEndObservation ?? _timeProvider.GetUtcNow();
        if (finalSnapshot != null) finalSnapshot = ArchiveCatalog.StampObservedAttachments(finalSnapshot);
        if (_endSink != null) await _endSink(state, first, finalSnapshot, cancellationToken).ConfigureAwait(false);
        _firstEndObservation ??= first;
        RememberFinalSnapshot(finalSnapshot);
        MarkPollingTerminal(state);
    }


    public virtual Task checkThreadAsync(DownloadQueue queue, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(queue);
        cancellationToken.ThrowIfCancellationRequested();
        Activity = ThreadActivity.Checking;
        return Task.CompletedTask;
    }

    public virtual Task EnqueueMediaDownloadsAsync(DownloadQueue queue, CancellationToken cancellationToken = default)
    {
        return checkThreadAsync(queue, cancellationToken);
    }

    internal void AttachContent(ThreadContentContext content)
    {
        lock (_monitoringLock)
        {
            if (_monitoringTask != null) throw new InvalidOperationException("Attach content services before starting monitoring.");
            _content = content;
            if (_restoredFinalSnapshot != null) content.RememberPostIds(_restoredFinalSnapshot.Posts);
            _contentCandidatesRestored = false;
        }
    }

    /// <summary>Explicitly opts a current watch in/out; previously captured content remains available.</summary>
    public Task SetCaptureEnabledAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        ThreadContentContext content = _content ?? throw new NotSupportedException("This watch has no content services.");
        // A direct user call owns Ordinary/Startup independently of any monitor.
        return content.WithStoreWriterAsync(admission => SetCaptureEnabledCoreAsync(admission, content, enabled,
            cancellationToken), cancellationToken);
    }

    internal Task SetCaptureEnabledAdmittedAsync(ProfileAdmissionToken admission, bool enabled,
        CancellationToken cancellationToken = default)
    {
        ThreadContentContext content = _content ?? throw new NotSupportedException("This watch has no content services.");
        return SetCaptureEnabledCoreAsync(admission, content, enabled, cancellationToken);
    }

    private async Task SetCaptureEnabledCoreAsync(ProfileAdmissionToken admission, ThreadContentContext content,
        bool enabled, CancellationToken cancellationToken)
    {
        using IDisposable? routing = await EnterChanMediaAdmissionAsync(cancellationToken).ConfigureAwait(false);
        await content.SetCaptureEnabledAdmittedAsync(admission, enabled, cancellationToken,
            CaptureRoute(routing == null ? null : MediaOutputRoot)).ConfigureAwait(false);
        if (enabled) CompactFinalSnapshotAfterCommit(content);
        OnPropertyChanged();
    }

    protected Task RestoreContentCandidatesAsync(Dictionary<string, DownloadItem> media, CancellationToken cancellationToken) =>
        RestoreContentCandidatesCoreAsync(media, cancellationToken, false);

    internal Task RestorePluginContentCandidatesAsync(Dictionary<string, DownloadItem> media, CancellationToken cancellationToken) =>
        RestoreContentCandidatesCoreAsync(media, cancellationToken, true);

    private async Task RestoreContentCandidatesCoreAsync(Dictionary<string, DownloadItem> media, CancellationToken cancellationToken, bool tupleKeys)
    {
        string Key(string id, string variant) => tupleKeys || variant != "original" ? MediaKey(id, variant) : id;
        if (_restoredFinalSnapshot is { } final) RestoreFinalMedia(final, media, tupleKeys, cancellationToken);
        if (ArchivesOnce || _content == null || _contentCandidatesRestored) return;
        IReadOnlyList<DownloadItem> restored = await _content.RestoreCandidatesAsync(this, cancellationToken).ConfigureAwait(false);
        foreach (DownloadItem item in restored) media.TryAdd(Key(item.MediaIdentifier, item.Variant), item);
        _contentCandidatesRestored = true;
    }

    internal static string MediaKey(string id, string variant) => JsonSerializer.Serialize(new[] { id, variant });

    protected Task CaptureContentAsync(CapturedThreadSnapshot? observed, CancellationToken cancellationToken)
        => CaptureContentAsync(observed, cancellationToken, null);

    internal Task CaptureContentAsync(CapturedThreadSnapshot? observed, CancellationToken cancellationToken,
        ContentCancellationScope? scope)
        => CaptureContentAsync(observed, cancellationToken, scope, null);

    private Task CaptureContentAsync(CapturedThreadSnapshot? observed, CancellationToken cancellationToken,
        ContentCancellationScope? scope, string? admittedRoot)
    {
        ThreadContentContext? content = _content;
        ProfileAdmissionToken? admission = ContentAdmissionFor(cancellationToken, scope);
        CancellationToken monitorToken = scope?.MonitorToken ?? cancellationToken;
        if (content == null) return CaptureContentCoreAsync(null, null, observed, cancellationToken, monitorToken, null);
        if (admission != null) return CaptureAsync(admission);
        return content.WithStoreWriterAsync(CaptureAsync, cancellationToken);

        async Task CaptureAsync(ProfileAdmissionToken owner)
        {
            using IDisposable? routing = admittedRoot == null
                ? await EnterChanMediaAdmissionAsync(cancellationToken).ConfigureAwait(false) : null;
            await CaptureContentCoreAsync(owner, content, observed, cancellationToken, monitorToken,
                CaptureRoute(admittedRoot ?? (routing == null ? null : MediaOutputRoot))).ConfigureAwait(false);
        }
    }

    private Func<CapturedThreadSnapshot, bool, CapturedThreadSnapshot>? CaptureRoute(string? root) =>
        root == null ? null : (snapshot, freshlyFrozen) => freshlyFrozen && !ArchivesOnce && snapshot.SourceState == ThreadSourceState.Active
            ? RouteFrozenObservedCapture(snapshot, root) : RouteObservedCapture(snapshot, root);

    private async Task CaptureContentCoreAsync(ProfileAdmissionToken? admission, ThreadContentContext? content,
        CapturedThreadSnapshot? observed, CancellationToken cancellationToken, CancellationToken monitorToken,
        Func<CapturedThreadSnapshot, bool, CapturedThreadSnapshot>? route)
    {
        if (content != null) content.ValidateAdmission(admission!);
        bool restoredObservation = observed == null;
        observed ??= _restoredFinalSnapshot;
        if (observed != null)
        {
            ResourceId id = new(Board.ImageBoard.Name, Board.BoardCode, ThreadId);
            if (observed.Id != id) throw new ArgumentException("Title observation belongs to another thread.", nameof(observed));
            cancellationToken.ThrowIfCancellationRequested();
            if (ArchivesOnce && !restoredObservation && _restoredFinalSnapshot == null)
            {
                CapturedThreadSnapshot frozen = ArchiveCatalog.StampObservedAttachments(route?.Invoke(observed, false) ?? observed);
                await PublishArchiveOnceProgressAsync(frozen, null, settled: false, cancellationToken).ConfigureAwait(false);
                RememberFinalSnapshot(frozen);
            }
            CapturedPost? opening = ThreadTitleText.OpeningPost(id, observed.Posts);
            if (restoredObservation) RestoreTitleMetadata(observed.Title, ArchiveText.PlainText(opening?.Html), opening?.Html);
            else
            {
                if (!string.IsNullOrWhiteSpace(observed.Title)) Title = observed.Title;
                RememberProviderTitle(SourceTitle);
                // Absent OP/field is a partial observation. An explicitly empty OP
                // can clear its display excerpt, but never a known provider title.
                if (opening != null) SetOpeningTitle(ArchiveText.PlainText(opening.Html), html: opening.Html);
            }
        }
        if (content != null) await content.CaptureAdmittedAsync(admission!, observed, cancellationToken,
            restoredObservation: restoredObservation, route: route).ConfigureAwait(false);
        if (content != null) CompactFinalSnapshotAfterCommit(content);
        if (!restoredObservation && observed != null) ObserveAdaptivePosts(observed.Posts, monitorToken);
        OnPropertyChanged();
    }

    private void CompactFinalSnapshotAfterCommit(ThreadContentContext content)
    {
        // P-028: destinations were recorded when the snapshot was remembered; the durable copy is unchanged.
        if (_restoredFinalSnapshot is not { } final || !content.IsCommitted(final)) return;
        CapturedThreadSnapshot compact = ThreadContentContext.CompactCommitted(final);
        content.RememberCommitted(compact);
        Interlocked.CompareExchange(ref _restoredFinalSnapshot, compact, final);
    }

    protected Task CaptureSourceStateAsync(ThreadSourceState state, CancellationToken cancellationToken)
        => CaptureSourceStateAsync(state, cancellationToken, null);

    internal async Task CaptureSourceStateAsync(ThreadSourceState state, CancellationToken cancellationToken,
        ContentCancellationScope? scope)
    {
        ProfileAdmissionToken? admission = ContentAdmissionFor(cancellationToken, scope);
        ThreadContentContext? content = _content;
        if (content != null)
        {
            if (admission != null) await content.RecordSourceStateAdmittedAsync(admission, state, cancellationToken).ConfigureAwait(false);
            else await content.RecordSourceStateAsync(state, cancellationToken).ConfigureAwait(false);
        }
        OnPropertyChanged();
    }

    /// <summary>Closes the terminal capture barrier only after final media metadata is admitted.</summary>
    protected async Task SettleTerminalWorkAsync()
    {
        if (ArchivesOnce || SourceState == ThreadSourceState.Active || _content?.NeedsRetry == true ||
            SourceState == ThreadSourceState.Archived && _restoredFinalSnapshot == null) return;
        if (_captureSettledSink != null) await _captureSettledSink().ConfigureAwait(false);
    }

    protected Task EnqueueKnownMediaAsync(DownloadQueue queue, IReadOnlyDictionary<string, DownloadItem> media,
        CancellationToken cancellationToken) => EnqueueKnownMediaAsync(queue, media, cancellationToken, null);

    internal async Task<bool> EnqueueKnownMediaAsync(DownloadQueue queue, IReadOnlyDictionary<string, DownloadItem> media,
        CancellationToken cancellationToken, ContentCancellationScope? scope)
    {
        IReadOnlyList<DownloadItem>? selected;
        using (IDisposable? routing = _content == null ? null
            : await EnterChanMediaAdmissionAsync(cancellationToken).ConfigureAwait(false))
            selected = await SelectKnownMediaAsync(media, cancellationToken, scope,
                routing == null ? null : MediaOutputRoot).ConfigureAwait(false);
        await EnqueueSelectedMediaAsync(queue, selected, cancellationToken).ConfigureAwait(false);
        return selected != null;
    }

    internal async Task<IReadOnlyList<DownloadItem>?> AcceptChanObservationAsync(Dictionary<string, DownloadItem> known,
        Dictionary<string, DownloadItem> observed, CapturedThreadSnapshot snapshot, bool archived,
        CancellationToken token, ContentCancellationScope? scope = null)
    {
        if (_beforeChanMediaAdmission != null) await _beforeChanMediaAdmission(token).ConfigureAwait(false);
        using IDisposable? routing = await EnterChanMediaAdmissionAsync(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        // The freshly built paths and failed earlier attempts are provisional.
        // Rebase them here and hold the default through the first durable write.
        string? root = routing == null ? null : MediaOutputRoot;
        if (archived)
            await ObserveSourceEndWithCancellationAsync(ThreadSourceState.Archived,
                root == null ? snapshot : RouteObservedCapture(snapshot, root), token).ConfigureAwait(false);
        foreach (KeyValuePair<string, DownloadItem> item in observed) known[item.Key] = item.Value;
        await CaptureContentAsync(snapshot, token, scope, root).ConfigureAwait(false);
        return await SelectKnownMediaAsync(known, token, scope, root).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<DownloadItem>?> SelectKnownMediaAsync(IReadOnlyDictionary<string, DownloadItem> media,
        CancellationToken cancellationToken, ContentCancellationScope? scope, string? root)
    {
        ProfileAdmissionToken? admission = ContentAdmissionFor(cancellationToken, scope);
        cancellationToken.ThrowIfCancellationRequested();
        HashSet<(string MediaId, string Variant)> known = media.Values.Select(item => (item.MediaIdentifier, item.Variant)).ToHashSet();
        lock (_stateLock)
        {
            known.UnionWith(_downloadedMedia.Select(id => (id, "original")));
            known.UnionWith(_downloadedVariants);
        }
        TotalMediaCount = known.Count;
        ThreadContentContext? content = _content;
        IEnumerable<DownloadItem> candidates = root == null ? media.Values : media.Values.Select(item => RouteObservedMedia(item, root));
        IReadOnlyList<DownloadItem>? selected = content == null ? media.Values.ToArray()
            : admission != null ? await content.SelectAdmittedAsync(admission, this, candidates, cancellationToken).ConfigureAwait(false)
            : await content.SelectAsync(this, candidates, cancellationToken).ConfigureAwait(false);
        if (selected == null) { Activity = ThreadActivity.Error; OnPropertyChanged(); return null; }
        int selectedCount = TotalMediaCount - (_content?.Snapshot.ExcludedMedia ?? 0);
        Activity = MediaFailures.Count > 0 ? ThreadActivity.Error : TotalMediaCount == 0
            ? SourceState == ThreadSourceState.NotFound ? ThreadActivity.NotFound : ThreadActivity.NoMedia
            : selectedCount == 0 || DownloadedMediaCount >= selectedCount ? ThreadActivity.Finished : ThreadActivity.Downloading;
        // Selection reconstructs descriptors from catalog metadata. Freeze the same settings
        // that governed the durable path before releasing the Chan admission gate.
        return root != null && content != null && ConfirmedChanRoot is { } confirmedRoot
            ? selected.Select(item => item.WithConfirmedChanRoot(confirmedRoot)).ToArray() : selected;
    }

    internal async Task EnqueueSelectedMediaAsync(DownloadQueue queue, IReadOnlyList<DownloadItem>? selected,
        CancellationToken cancellationToken)
    {
        if (selected == null) return;
        // A provider can drop a post between observations. Its saved destination remains
        // locally recoverable even though this snapshot no longer proposes that descriptor.
        if (ReadJournalWork?.Invoke() is { NeedsStorageCheck: true } journal)
            await queue.ReconcileUnobservedTargetsAsync(this, journal, selected, cancellationToken).ConfigureAwait(false);
        foreach (DownloadItem item in selected)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await queue.EnqueueObservedMediaAsync(item, cancellationToken,
                _content == null && HasChanMediaRouting ? this : null).ConfigureAwait(false);
        }
        OnPropertyChanged();
    }

    public bool IsMediaDownloaded(string mediaIdentifier)
    {
        lock (_stateLock) { return _downloadedMedia.Contains(mediaIdentifier); }
    }

    public void MarkMediaAsDownloaded(string mediaIdentifier, string? destinationPath = null) => MarkMediaAsDownloaded(mediaIdentifier, destinationPath, "original");

    internal void MarkMediaAsDownloaded(string mediaIdentifier, string? destinationPath, string variant)
    {
        ArgumentNullException.ThrowIfNull(mediaIdentifier);
        string destinationKey = GetDestinationKey(destinationPath);
        bool mediaChanged;
        bool failuresChanged;
        bool statusChanged;
        lock (_stateLock)
        {
            AddVerifiedDestinationLocked((mediaIdentifier, variant), destinationKey);
            mediaChanged = AddCompletedLocked(mediaIdentifier, variant);
            if (variant == "original")
            {
                _downloadedVariants.Remove((mediaIdentifier, ArchivePreviewMedia.Variant));
                _verifiedDestinations.Remove((mediaIdentifier, ArchivePreviewMedia.Variant));
            }
            failuresChanged = _destinationFailures.TryGetValue(mediaIdentifier, out Dictionary<string, FailureInfo>? failures)
                && failures.Remove(destinationKey);
            if (failuresChanged) RefreshMediaFailureLocked(mediaIdentifier);
            bool allCompleted = CompletedCountLocked >= _totalMediaCount - (_content?.Snapshot.ExcludedMedia ?? 0);
            if (!mediaChanged && !failuresChanged && !(_activity == ThreadActivity.Downloading && _mediaFailures.Count == 0 && allCompleted))
                return;
            ThreadActivity nextStatus = _activity;
            if (_mediaFailures.Count > 0) nextStatus = ThreadActivity.Error;
            else if (_activity == ThreadActivity.SourceUnavailable) nextStatus = _activity; // The source state outranks saved media.
            else if (allCompleted) nextStatus = ThreadActivity.Finished;
            else if (failuresChanged && _activity == ThreadActivity.Error) nextStatus = ThreadActivity.Downloading;
            statusChanged = _activity != nextStatus;
            _activity = nextStatus;
        }
        NotifyMediaStateChanged(mediaChanged, failuresChanged, statusChanged);
    }

    public void MarkMediaPending(string mediaIdentifier, string? destinationPath = null) => MarkMediaPending(mediaIdentifier, destinationPath, "original");

    internal void MarkMediaPending(string mediaIdentifier, string? destinationPath, string variant)
    {
        ArgumentNullException.ThrowIfNull(mediaIdentifier);
        string destinationKey = GetDestinationKey(destinationPath);
        bool statusChanged;
        lock (_stateLock)
        {
            if (!InvalidateDestinationLocked(mediaIdentifier, destinationKey, destinationPath == null, variant)) return;
            statusChanged = _activity == ThreadActivity.Finished;
            if (statusChanged) _activity = _mediaFailures.Count > 0 ? ThreadActivity.Error : ThreadActivity.Pending;
        }
        NotifyMediaStateChanged(true, false, statusChanged);
    }

    public void ReportMediaFailure(string mediaIdentifier, Exception exception, string? destinationPath = null) => ReportMediaFailure(mediaIdentifier, exception, destinationPath, "original");

    internal void ReportMediaFailure(string mediaIdentifier, Exception exception, string? destinationPath, string variant)
    {
        ArgumentNullException.ThrowIfNull(mediaIdentifier);
        ArgumentNullException.ThrowIfNull(exception);
        string destinationKey = GetDestinationKey(destinationPath);
        bool mediaChanged;
        bool statusChanged;
        lock (_stateLock)
        {
            mediaChanged = InvalidateDestinationLocked(mediaIdentifier, destinationKey, destinationPath == null, variant);
            if (!_destinationFailures.TryGetValue(mediaIdentifier, out Dictionary<string, FailureInfo>? failures))
            {
                failures = new Dictionary<string, FailureInfo>(DestinationComparer);
                _destinationFailures.Add(mediaIdentifier, failures);
            }
            failures[destinationKey] = FailureInfo.FromException(exception, media: true);
            RefreshMediaFailureLocked(mediaIdentifier);
            statusChanged = _activity != ThreadActivity.Error;
            _activity = ThreadActivity.Error;
        }
        NotifyMediaStateChanged(mediaChanged, true, statusChanged);
    }

    /// <summary>Marks one attachment whose metadata the host rejected; nothing was downloaded, so no completion is invalidated.</summary>
    internal void ReportRejectedMedia(string mediaIdentifier, string variant, string? destinationPath, string message)
    {
        string destinationKey = string.IsNullOrWhiteSpace(destinationPath) ? string.Empty : destinationPath;
        bool statusChanged;
        lock (_stateLock)
        {
            if (_rejectedMedia.TryGetValue((mediaIdentifier, variant), out string? previous) && previous != destinationKey
                && _destinationFailures.TryGetValue(mediaIdentifier, out Dictionary<string, FailureInfo>? stale)) stale.Remove(previous);
            _rejectedMedia[(mediaIdentifier, variant)] = destinationKey;
            if (!_destinationFailures.TryGetValue(mediaIdentifier, out Dictionary<string, FailureInfo>? failures))
                _destinationFailures.Add(mediaIdentifier, failures = new Dictionary<string, FailureInfo>(DestinationComparer));
            FailureInfo failure = new(FailureKind.InvalidData, message);
            if (failures.TryGetValue(destinationKey, out FailureInfo? existing) && existing == failure && _activity == ThreadActivity.Error) return;
            failures[destinationKey] = failure;
            RefreshMediaFailureLocked(mediaIdentifier);
            statusChanged = _activity != ThreadActivity.Error;
            _activity = ThreadActivity.Error;
        }
        NotifyMediaStateChanged(false, true, statusChanged);
    }

    /// <summary>Corrected metadata supersedes an earlier rejection; the caller recomputes Activity.</summary>
    internal void ClearRejectedMedia(string mediaIdentifier, string variant)
    {
        lock (_stateLock)
        {
            if (!_rejectedMedia.Remove((mediaIdentifier, variant), out string? destinationKey)) return;
            Interlocked.Increment(ref _localMediaEvidence);
            if (_destinationFailures.TryGetValue(mediaIdentifier, out Dictionary<string, FailureInfo>? failures) && failures.Remove(destinationKey))
                RefreshMediaFailureLocked(mediaIdentifier);
        }
    }

    // The empty key represents an old completion/failure without a known destination.
    private static string GetDestinationKey(string? destinationPath)
    {
        if (destinationPath == null) return string.Empty;
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        return Path.GetFullPath(destinationPath);
    }

    private bool InvalidateDestinationLocked(string mediaIdentifier, string destinationKey, bool allDestinations, string variant)
    {
        // An unspecified old marker cannot prove that a different destination is intact.
        if (!allDestinations && RetainsOtherVerifiedDestinationLocked((mediaIdentifier, variant), destinationKey)) return false;
        _verifiedDestinations.Remove((mediaIdentifier, variant));
        return variant == "original" ? _downloadedMedia.Remove(mediaIdentifier) : _downloadedVariants.Remove((mediaIdentifier, variant));
    }

    private void AddVerifiedDestinationLocked((string MediaId, string Variant) key, string destination)
    {
        if (!_verifiedDestinations.TryGetValue(key, out object? existing)) _verifiedDestinations.Add(key, destination);
        else if (existing is HashSet<string> many) many.Add(destination);
        else if (!DestinationComparer.Equals((string)existing, destination))
            _verifiedDestinations[key] = new HashSet<string>(DestinationComparer) { (string)existing, destination };
    }

    // Removes the destination and the unspecified legacy marker; true when another verified destination remains.
    private bool RetainsOtherVerifiedDestinationLocked((string MediaId, string Variant) key, string destination)
    {
        if (!_verifiedDestinations.TryGetValue(key, out object? existing)) return false;
        if (existing is not HashSet<string> many)
        {
            string single = (string)existing;
            if (DestinationComparer.Equals(single, destination) || single.Length == 0) return false;
            return true;
        }
        many.Remove(destination);
        many.Remove(string.Empty);
        if (many.Count == 1) _verifiedDestinations[key] = many.First();
        return many.Count > 0;
    }

    private bool AddCompletedLocked(string id, string variant) => variant == "original" ? _downloadedMedia.Add(id) : _downloadedVariants.Add((id, variant));

    internal bool IsMediaDownloaded(string id, string variant)
    { lock (_stateLock) return variant == "original" ? _downloadedMedia.Contains(id) : _downloadedVariants.Contains((id, variant)); }

    internal bool IsMediaDownloaded(string id, string variant, string destinationPath)
    {
        string destination = GetDestinationKey(destinationPath);
        lock (_stateLock) return _verifiedDestinations.TryGetValue((id, variant), out object? paths)
            && (paths is HashSet<string> many ? many.Contains(destination) : DestinationComparer.Equals((string)paths, destination));
    }

    private void RefreshMediaFailureLocked(string mediaIdentifier)
    {
        Dictionary<string, FailureInfo> failures = _destinationFailures[mediaIdentifier];
        if (failures.Count == 0)
        {
            _destinationFailures.Remove(mediaIdentifier);
            _mediaFailures.Remove(mediaIdentifier);
            return;
        }
        _mediaFailures[mediaIdentifier] = string.Join("; ", failures.Values.Select(failure => failure.Message));
    }

    // P-038: bumped whenever completed, failed or rejected media change, including file loss detected by the queue.
    private long _localMediaEvidence;

    /// <summary>
    /// P-038: inputs of the local media pre-round besides the candidate set: rule revision, storage relocation
    /// (target), output root, watch generation and local media evidence. Equal values mean an identical selection.
    /// </summary>
    internal LocalSelectionFingerprint CaptureLocalSelectionFingerprint(long candidateVersion) => new(candidateVersion,
        _content?.RuleRevision, _content?.RelocationRevision ?? 0, MediaOutputRoot, WatchGeneration,
        Interlocked.Read(ref _localMediaEvidence));

    private void NotifyMediaStateChanged(bool mediaChanged, bool failuresChanged, bool statusChanged)
    {
        if (mediaChanged || failuresChanged) Interlocked.Increment(ref _localMediaEvidence);
        if (mediaChanged)
        {
            OnPropertyChanged(nameof(DownloadedMedia));
            OnPropertyChanged(nameof(DownloadedMediaCount));
            OnPropertyChanged(nameof(Progress));
        }
        if (failuresChanged) OnPropertyChanged(nameof(MediaFailures));
        if (statusChanged) OnPropertyChanged(nameof(Status));
    }

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        // Request progress, the next automatic check time and routine activity flips are projection-only;
        // the Activity setter counts the others.
        if (propertyName is not (nameof(RequestProgress) or nameof(Activity) or nameof(NextCheckAtUtc)))
            Interlocked.Increment(ref _stateVersion);
        _propertyChanges.Signal();
    }

    private DateTimeOffset? _lastCheckAtUtc;
    private DateTimeOffset? _nextCheckAtUtc;
    private TimeSpan _firstCheckDelay;

    /// <summary>
    /// When the monitor checks automatically next; null while it waits for a request, a source signal or is not running.
    /// Written once when a check ends (or the staggered first check is scheduled), never per second.
    /// </summary>
    internal DateTimeOffset? NextCheckAtUtc { get { lock (_stateLock) return _nextCheckAtUtc; } }

    private void SetNextCheck(DateTimeOffset? next)
    {
        lock (_stateLock)
        {
            if (_nextCheckAtUtc == next) return;
            _nextCheckAtUtc = next;
        }
        OnPropertyChanged(nameof(NextCheckAtUtc));
    }

    /// <summary>
    /// Delays the first automatic check of the next monitor start (restored watches start staggered). An explicit
    /// check request still starts it at once.
    /// </summary>
    internal void DelayFirstCheck(TimeSpan delay)
    {
        lock (_monitoringLock) _firstCheckDelay = delay > TimeSpan.Zero ? delay : TimeSpan.Zero;
    }

    private long _stateVersion;

    /// <summary>
    /// Advances with every observable change except request progress and a flip between routine activities
    /// (checking, downloading, finished, ...). Observers compare it to tell state from progress, because the
    /// coalesced <see cref="PropertyChanged"/> notification carries no property name.
    /// </summary>
    internal long StateVersion => Interlocked.Read(ref _stateVersion);

    public void NotifyThreadRemoval(bool abort)
    {
        CancellationTokenSource? cancellation;
        lock (_monitoringLock) { cancellation = _monitoringCancellation; }
        RequestStop(cancellation);
        _removal.Current?.Invoke(this);
    }

    private static void RequestStop(CancellationTokenSource? cancellation)
    {
        try { cancellation?.Cancel(); }
        catch (ObjectDisposedException)
        {
            // A concurrent stop already drained this lifetime and released its token source.
        }
    }
}

/// <summary>P-038: value identity of everything the local media pre-round depends on.</summary>
internal readonly record struct LocalSelectionFingerprint(long CandidateVersion, string? RuleRevision, long RelocationRevision,
    string OutputRoot, long Generation, long LocalEvidence);
