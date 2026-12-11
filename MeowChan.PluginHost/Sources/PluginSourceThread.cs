using System.Net;
using System.Threading.Channels;
using MeowChan.Archive;
using MeowChan.Boards.Base;
using MeowChan.Downloader;
using MeowChan.Interfaces;
using MeowChan.Http;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginSdk;
using MeowChan.Storage;

namespace MeowChan.PluginHost.Sources;

internal sealed class PluginSourceThread(PluginSourceBoard board, string threadId, Uri canonical) : BaseThread
{
    private readonly Dictionary<string, DownloadItem> _knownMedia = new(StringComparer.Ordinal);
    private readonly Channel<byte> _readGate = CreateReadGate();

    private static Channel<byte> CreateReadGate()
    {
        Channel<byte> gate = Channel.CreateBounded<byte>(1);
        gate.Writer.TryWrite(0);
        return gate;
    }
    private DateTimeOffset? _retryAt;
    // P-038: candidate-set version (bumped on every change of _knownMedia) and the fingerprint of the last
    // completed local pre-round. Only while the retry deadline is pending may an identical pre-round be skipped.
    private long _knownMediaVersion;
    private LocalSelectionFingerprint? _lastLocalRound;
    internal int LocalRoundsForTests { get; private set; }
    private SourceCheckDeferredException? _deferredHistory;
    private Exception? _retryFailure;
    private TimeProvider _clock = TimeProvider.System;
    // P-098 shadow pilot (off by default): the last fully applied read's key and result.
    private UnchangedBodyPilot.Baseline? _pilotBaseline;
    private PluginSourceImageBoard Source => (PluginSourceImageBoard)Board.ImageBoard;
    public override IBoard Board { get; } = board;
    public override string ThreadId { get; } = threadId;
    public override Uri ThreadUri { get; } = canonical;
    public override string NiceName => $"{Title} ({ThreadId})";
    public override bool SupportsContent => true;
    internal override bool LatestMediaObservationWins => true;
    internal override bool RoutesChanMedia => true;
    private string _catalogOpeningText = string.Empty;
    public string CatalogOpeningText
    {
        get => _catalogOpeningText;
        set { _catalogOpeningText = value; SetOpeningTitle(value); }
    }
    internal void SetCatalogOpeningText(string text, string? html)
    {
        _catalogOpeningText = text;
        SetOpeningTitle(text, html: html);
    }
    protected override TimeSpan MinimumRecheckInterval => TimeSpan.FromSeconds(10);

    public override async Task checkThreadAsync(DownloadQueue queue, CancellationToken cancellationToken = default)
    {
        await _readGate.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Before the base check marks the thread "Checking": a switched-off source is an expected state, so the
            // thread neither flips through Checking/Error nor reaches the worker. Terminal threads never read the source.
            if (SourceState == ThreadSourceState.Active && !Source.Enabled) throw Unavailable(null);
            try { await CheckCoreAsync(queue, cancellationToken).ConfigureAwait(false); }
            // Disabled while this check was already running: its lifetime cancelled (or refused) the read.
            catch (PluginWorkerException exception) when (exception.Code == "source_unavailable") { throw Unavailable(exception); }
            catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested && !Source.Enabled)
            { throw Unavailable(exception); }
        }
        finally
        {
            // History is retired before this clear; the gate still excludes a successor.
            SetRequestProgress(null);
            _readGate.Writer.TryWrite(0);
        }
    }

    private static SourceUnavailableException Unavailable(Exception? inner) =>
        new("The source plugin is disabled or unavailable.", inner);

    protected override Task WaitForSourceAvailableAsync(CancellationToken cancellationToken) =>
        Source.WaitUntilAvailableAsync(cancellationToken);

    private async Task CheckCoreAsync(DownloadQueue queue, CancellationToken token)
    {
        _clock = queue.Clock;
        await base.checkThreadAsync(queue, token).ConfigureAwait(false);
        int knownBefore = _knownMedia.Count;
        await RestorePluginContentCandidatesAsync(_knownMedia, token).ConfigureAwait(false);
        if (_knownMedia.Count != knownBefore) _knownMediaVersion++;
        await CaptureContentAsync(null, token).ConfigureAwait(false);
        if (SourceState != ThreadSourceState.Active)
        {
            if (SourceState == ThreadSourceState.NotFound) await CaptureSourceStateAsync(SourceState, token).ConfigureAwait(false);
            await EnqueueKnownMediaAsync(queue, _knownMedia, token).ConfigureAwait(false);
            await SettleTerminalWorkAsync().ConfigureAwait(false);
            return;
        }
        using CancellationTokenSource lifetime = Source.LinkLifetime(token);
        // Keep the original monitor generation while source disable/cancel uses
        // its linked child. Retire this explicit scope before lifetime is disposed.
        using ContentCancellationScope contentScope = BindContentCancellationScope(token, lifetime.Token);
        token = lifetime.Token;
        // P-038: check the retry deadline first. A rejected early attempt repeats the local pre-round only when
        // its inputs changed (media, rules, target, generation or local evidence such as a lost file); a due
        // check always runs it, so replaced/missing files and repairs reach the queue without a new response.
        bool retryPending = _retryAt is DateTimeOffset pending && pending > _clock.GetUtcNow();
        LocalSelectionFingerprint fingerprint = CaptureLocalSelectionFingerprint(_knownMediaVersion);
        bool skipLocalRound = retryPending && _lastLocalRound == fingerprint;
        // Previously captured, still eligible media need not wait for fresh metadata admission.
        bool selectedKnownMedia = !skipLocalRound && _knownMedia.Count > 0
            && await EnqueueKnownMediaAsync(queue, _knownMedia, token, contentScope).ConfigureAwait(false);
        if (selectedKnownMedia)
        {
            LocalRoundsForTests++;
            // Evidence changed by this round itself (e.g. a cleared rejection) is part of its result.
            _lastLocalRound = CaptureLocalSelectionFingerprint(_knownMediaVersion);
        }
        if (_retryAt is DateTimeOffset due && due > _clock.GetUtcNow())
            throw _deferredHistory ?? new SourceCheckDeferredException(due, "source_failure_retry", false, _retryFailure);
        using var history = new Http.PluginHostHttp.MetadataHistory(progress =>
        {
            if (!token.IsCancellationRequested) SetRequestProgress(progress);
        });
        var operation = new PluginOperationContext(Url, WatchGeneration);
        history.Bind(operation);
        bool pilot = UnchangedBodyPilot.IsEnabled(Source.Name);
        if (pilot) history.ExpectBodyEvidence();
        (string Execution, string Configuration) revision = default;
        ThreadReadResult result;
        SourceValidators? sentValidators = null;
        using (IDisposable admission = await queue.AcquireMetadataAsync(Source.Name, queue.GetThreadPriority(this), token).ConfigureAwait(false))
            result = await Source.InvokeAsync(async (worker, cancellation) =>
            {
                var identity = worker.Identity;
                revision = (identity.ExecutionRevision, identity.ConfigurationRevision);
                var (saved, hasSnapshot) = await GetWatchValidatorsAsync(
                    System.Text.Json.JsonSerializer.Serialize(new[] { identity.ExecutionRevision, identity.ConfigurationRevision }),
                    cancellation).ConfigureAwait(false);
                SourceValidators? validators = saved == null ? null : new(saved.EntityTag, saved.LastModified, saved.ProviderRevision);
                sentValidators = hasSnapshot ? validators : null;
                ThreadReadRequest sent = new(new SourceThreadId(Source.Name, Board.BoardCode, ThreadId), validators, hasSnapshot);
                return await Source.ReadValidatedThreadAsync(worker, sent, operation, cancellation).ConfigureAwait(false);
            }, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        switch (result)
        {
            case PluginSdk.ThreadSnapshot observed:
                if (!pilot)
                {
                    await ApplyAsync(observed.Snapshot, queue, token, contentScope).ConfigureAwait(false);
                    return;
                }
                // The shadow pilot never skips work: the read is applied in full, then the prediction is checked.
                UnchangedBodyEvidence? evidence = history.CompletedBodyEvidence();
                string? key = UnchangedBodyPilot.Key(Source.Name, ThreadUri, revision.Execution, revision.Configuration,
                    WatchGeneration, DownloadDirectory, evidence);
                UnchangedBodyPilot.Baseline? previous = _pilotBaseline;
                _pilotBaseline = null; // Only a completed apply may become the base.
                await ApplyAsync(observed.Snapshot, queue, token, contentScope).ConfigureAwait(false);
                _pilotBaseline = UnchangedBodyPilot.Observe(Source.Name, previous, key,
                    UnchangedBodyPilot.ResultDigest(observed.Snapshot), evidence?.Length ?? 0);
                return;
            case ThreadUnchanged unchanged:
                _retryAt = null;
                _deferredHistory = null;
                _retryFailure = null;
                // A partial Unchanged keeps each validator field of the accepted baseline it confirmed.
                await RememberWatchValidatorsAsync(ToHttpValidators(MergeUnchanged(unchanged.Validators, sentValidators)), notModified: true,
                    capturedAt: null, token, contentScope).ConfigureAwait(false);
                if (!selectedKnownMedia)
                    await EnqueueKnownMediaAsync(queue, _knownMedia, token, contentScope).ConfigureAwait(false);
                return;
            case ThreadNotFound:
                _pilotBaseline = null;
                await ObserveSourceEndWithCancellationAsync(ThreadSourceState.NotFound, null, token).ConfigureAwait(false);
                await CaptureSourceStateAsync(ThreadSourceState.NotFound, token, contentScope).ConfigureAwait(false);
                await EnqueueKnownMediaAsync(queue, _knownMedia, token, contentScope).ConfigureAwait(false);
                await SettleTerminalWorkAsync().ConfigureAwait(false);
                return;
            case ThreadDeferred deferred:
                _retryAt = history.InitialNoSend || deferred.RetryAt > _clock.GetUtcNow().AddSeconds(10)
                    ? deferred.RetryAt : _clock.GetUtcNow().AddSeconds(10);
                // Keep host history authoritative; only fill an evidence gap with
                // validated SDK facts. Proven initial no-send waits stay neutral.
                throw _deferredHistory = new SourceCheckDeferredException(_retryAt.Value, deferred.ReasonCode, history.InitialNoSend,
                    PluginSourceDiagnostics.DeferredFailure(history, deferred.ReasonCode, deferred.HttpStatusCode, deferred.RetryAt));
            case ThreadFailure failure:
                _retryAt = failure.Failure.RetryAt is DateTimeOffset retry && retry > _clock.GetUtcNow().AddSeconds(10)
                    ? retry : _clock.GetUtcNow().AddSeconds(10);
                _deferredHistory = null;
                // Only an exact echo of the last unambiguous host failure may supply
                // typed facts. An older operation-wide failure is not the SDK result's cause.
                throw _retryFailure = PluginSourceDiagnostics.FinalFailure(history, failure.Failure);
            default: throw new PluginWorkerException("invalid_source_result", "Unsupported thread result.");
        }
    }

    private static SourceValidators? MergeUnchanged(SourceValidators? returned, SourceValidators? sent)
        => sent == null ? returned : new(returned?.EntityTag ?? sent.EntityTag, returned?.LastModified ?? sent.LastModified,
            returned?.Revision ?? sent.Revision);

    private static WatchHttpValidators? ToHttpValidators(SourceValidators? validators)
        => validators == null ? null : new(validators.EntityTag, validators.LastModified, validators.Revision);

    private static MediaProviderSizeHint? Hint(SourceSizeHint? hint) => hint == null ? null
        : new(hint.RawValue, hint.UnitLabel, (MediaSizePrecision)(int)hint.Precision);

    private sealed record ObservedCandidate(string MediaId, string Variant, Uri Url, string? OriginalFileName,
        long? ExpectedSize, string? ExpectedMd5, string? ExpectedSha256, string? ExpectedSha1,
        MediaProviderSizeHint? ProviderSizeHint, string Destination, string? Legacy, string AcquisitionKey,
        Uri? ThumbnailUrl);

    private static bool SameArchivedMedia(Uri savedUrl, long? savedSize, string? savedMd5, string? savedSha256, string? savedSha1,
        Uri observedUrl, long? observedSize, string? observedMd5, string? observedSha256, string? observedSha1)
    {
        string savedFile = Path.GetFileName(savedUrl.AbsolutePath);
        string observedFile = Path.GetFileName(observedUrl.AbsolutePath);
        return savedFile.Length > 0 && string.Equals(savedFile, observedFile, StringComparison.OrdinalIgnoreCase)
            && (savedSize is null || observedSize is null || savedSize == observedSize)
            && (savedMd5 is null || observedMd5 is null || string.Equals(savedMd5, observedMd5, StringComparison.Ordinal))
            && (savedSha256 is null || observedSha256 is null || string.Equals(savedSha256, observedSha256, StringComparison.OrdinalIgnoreCase))
            && (savedSha1 is null || observedSha1 is null || string.Equals(savedSha1, observedSha1, StringComparison.Ordinal));
    }

    private async Task ApplyAsync(SourceThreadSnapshot snapshot, DownloadQueue queue, CancellationToken token,
        ContentCancellationScope contentScope)
    {
        if (!Source.Router.TryResolve(snapshot.Url, out SourceResourceKind kind, out string boardId, out string? id, out _)
            || kind != SourceResourceKind.Thread || boardId != Board.BoardCode || id != ThreadId)
            throw new PluginWorkerException("invalid_source_result", "Snapshot URL does not identify the requested thread.");
        ResourceId resource = new(Source.Name, Board.BoardCode, ThreadId);
        string outputRoot = MediaOutputRoot;
        await LoadSavedMediaDestinationsAsync(token).ConfigureAwait(false);
        List<CapturedPost> posts = new();
        Dictionary<string, ObservedCandidate> candidates = new(StringComparer.Ordinal);
        Dictionary<string, List<AttachmentRevisionReference>> references = new(StringComparer.Ordinal);
        foreach (SourcePost post in snapshot.Posts)
        {
            List<CapturedAttachment> attachments = new();
            foreach (SourceAttachment attachment in post.Attachments ?? Array.Empty<SourceAttachment>())
            {
                Uri? attachmentUrl = attachment.Url;
                string? originalFileName = attachment.OriginalFileName;
                long? expectedSize = attachment.ExpectedSize;
                string? expectedMd5 = attachment.ExpectedMd5;
                string? expectedSha256 = attachment.ExpectedSha256;
                string? expectedSha1 = attachment.ExpectedSha1;
                MediaProviderSizeHint? providerSizeHint = Hint(attachment.ProviderSizeHint);
                // 2ch originals retain the archive URL. The media store can bind that revision to verified local bytes.
                // Other archive adapters keep the existing provider metadata for files still present on disk.
                if (snapshot.SourceState == SourceThreadState.Archived && !attachment.IsDeleted && attachment.MediaId != null && attachmentUrl != null
                    && (Source.Name != "2ch" || attachment.Variant != "original"))
                {
                    if (FindSavedMediaMetadata(attachment.MediaId, attachment.Variant) is { } saved
                        && SameArchivedMedia(saved.DownloadUri, saved.ExpectedSize, saved.ExpectedMd5, saved.ExpectedSha256, saved.ExpectedSha1,
                            attachmentUrl, expectedSize, expectedMd5, expectedSha256, expectedSha1))
                    {
                        attachmentUrl = saved.DownloadUri;
                        originalFileName = saved.OriginalFileName;
                        expectedSize = saved.ExpectedSize;
                        expectedMd5 = saved.ExpectedMd5;
                        expectedSha256 = saved.ExpectedSha256;
                        expectedSha1 = saved.ExpectedSha1;
                        providerSizeHint = saved.ProviderSizeHint;
                    }
                    else if (_knownMedia.TryGetValue(MediaKey(attachment.MediaId, attachment.Variant), out DownloadItem? known)
                        && IsMediaDownloaded(attachment.MediaId, attachment.Variant) && File.Exists(known.DestinationPath)
                        && SameArchivedMedia(known.DownloadUri, known.ExpectedSize, known.ExpectedMd5, known.ExpectedSha256, known.ExpectedSha1,
                            attachmentUrl, expectedSize, expectedMd5, expectedSha256, expectedSha1))
                    {
                        attachmentUrl = known.DownloadUri;
                        originalFileName = known.OriginalFileName;
                        expectedSize = known.ExpectedSize;
                        expectedMd5 = known.ExpectedMd5;
                        expectedSha256 = known.ExpectedSha256;
                        expectedSha1 = known.ExpectedSha1;
                        providerSizeHint = known.ProviderSizeHint;
                    }
                }
                string? destination = null;
                string? attachmentRevisionKey = null;
                MediaProviderMetadata? provider = attachment.MediaId == null ? null
                    : new(attachment.MediaId, attachment.Variant, attachmentUrl?.AbsoluteUri!, originalFileName,
                        expectedSize, expectedMd5, expectedSha256) { ExpectedSha1 = expectedSha1, ProviderSizeHint = providerSizeHint };
                // New incomplete metadata also gets a key; only deletion markers without an identity have none.
                if (provider != null)
                    attachmentRevisionKey = MediaRevisionKeys.CreateAttachmentKey(resource, post.PostId, attachment.Position, provider);
                if (!attachment.IsDeleted && attachment.MediaId != null && attachmentUrl != null)
                {
                    // Original source identities remain byte-for-byte compatible with 0.9.
                    string mediaId = attachment.MediaId;
                    string extension = attachment.Extension ?? Path.GetExtension(attachmentUrl.AbsolutePath);
                    try { destination = StorageLayout.GetPluginMediaPath(outputRoot, Source.Name, Board.BoardCode, ThreadId, mediaId, extension, attachment.Variant); }
                    // Host validation of one attachment is deterministic: skip and mark that item, never fail the snapshot.
                    // Corrected metadata on a later poll is cleared by content selection (ThreadContentRuntime).
                    catch (ArgumentException rejected) { ReportRejectedMedia(mediaId, attachment.Variant, null, "Rejected attachment metadata: " + rejected.Message); }
                    if (destination != null)
                    {
                        string? legacy = attachment.Variant != "original" ? null : Source.Name switch
                        {
                            "4chan" => LegacyPath(outputRoot, originalFileName),
                            "8kun" => LegacyPath(outputRoot, mediaId + extension),
                            _ => null
                        };
                        string key = MediaKey(mediaId, attachment.Variant);
                        (destination, legacy) = ResolveStandaloneMediaPath(_knownMedia, key, mediaId, attachment.Variant,
                            destination, legacy);
                        string acquisitionKey = MediaRevisionKeys.CreateAcquisitionKey(resource, provider!);
                        if (!references.TryGetValue(acquisitionKey, out List<AttachmentRevisionReference>? acquisitionReferences))
                            references[acquisitionKey] = acquisitionReferences = new();
                        acquisitionReferences.Add(new(resource, post.PostId, attachment.Position, attachmentRevisionKey!));
                        candidates[key] = new ObservedCandidate(mediaId, attachment.Variant, attachmentUrl, originalFileName,
                            expectedSize, expectedMd5, expectedSha256, expectedSha1, providerSizeHint, destination, legacy, acquisitionKey,
                            attachment.ThumbnailUrl);
                    }
                }
                attachments.Add(new CapturedAttachment(attachment.Position, attachment.MediaId, attachment.Variant,
                    attachmentUrl?.AbsoluteUri, originalFileName, destination, expectedSize,
                    expectedMd5, attachment.IsDeleted)
                {
                    Width = attachment.Width, Height = attachment.Height,
                    ExpectedSha256 = expectedSha256, ExpectedSha1 = expectedSha1, ProviderSizeHint = providerSizeHint,
                    AttachmentRevisionKey = attachmentRevisionKey
                });
            }
            string? html = post.TextFormat == SourceTextFormat.Html ? post.Text
                : post.Text == null ? null : WebUtility.HtmlEncode(post.Text).Replace("\n", "<br>", StringComparison.Ordinal);
            posts.Add(new CapturedPost(post.PostId, post.Ordinal, (PostFieldPresence)(int)post.Fields,
                post.PostedAt, post.Subject, post.Author, html, post.IsDeleted, attachments.AsReadOnly()));
        }
        Dictionary<string, DownloadItem> observedMedia = new(StringComparer.Ordinal);
        foreach (var candidate in candidates)
        {
            ObservedCandidate item = candidate.Value;
            observedMedia[candidate.Key] = new DownloadItem(item.Url, item.Destination, Source, this, item.MediaId,
                item.ExpectedSize, item.ExpectedMd5, item.OriginalFileName, item.Legacy, item.Variant)
            {
                ExpectedSha256 = item.ExpectedSha256, ExpectedSha1 = item.ExpectedSha1, ProviderSizeHint = item.ProviderSizeHint,
                ThumbnailUri = item.ThumbnailUrl,
                AcquisitionRevisionKey = item.AcquisitionKey,
                AttachmentReferences = Array.AsReadOnly(references[item.AcquisitionKey].ToArray()),
                MediaIntegrityPolicy = Source.MediaIntegrityPolicy
            };
        }
        token.ThrowIfCancellationRequested();
        // Captures carry raw source metadata, never an OP/identity display fallback.
        string title = string.IsNullOrWhiteSpace(snapshot.Title) ? SourceTitle : snapshot.Title;
        ThreadSourceState state = snapshot.SourceState == SourceThreadState.Archived ? ThreadSourceState.Archived : ThreadSourceState.Active;
        CapturedThreadSnapshot capture = new(resource, Url, title,
            state, DateTimeOffset.UtcNow, DownloadDirectory, posts.AsReadOnly())
            { DecimalPostOrder = Source.Description.PostOrder == PostOrderKind.DecimalPostId };
        _knownMediaVersion++;
        IReadOnlyList<DownloadItem>? selected = await AcceptChanObservationAsync(_knownMedia, observedMedia,
            capture, state == ThreadSourceState.Archived, token, contentScope).ConfigureAwait(false);
        _retryAt = null;
        _deferredHistory = null;
        _retryFailure = null;
        await EnqueueSelectedMediaAsync(queue, selected, token).ConfigureAwait(false);
        await RememberWatchValidatorsAsync(ToHttpValidators(snapshot.Validators), notModified: false,
            selected == null ? null : capture.CapturedAt, token, contentScope).ConfigureAwait(false);
        if (state != ThreadSourceState.Active) await SettleTerminalWorkAsync().ConfigureAwait(false);
    }

    private string? LegacyPath(string outputRoot, string? filename)
    {
        if (string.IsNullOrEmpty(filename) || filename.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || filename.Contains('/') || filename.Contains('\\') || filename is "." or ".." || Path.IsPathRooted(filename)) return null;
        // Legacy providers only emitted portable board/thread IDs. Opaque plugin IDs have no legacy layout.
        try { _ = StorageLayout.GetThreadDirectory(outputRoot, Source.Name, Board.BoardCode, ThreadId); }
        catch (ArgumentException) { return null; }
        return Path.Combine(outputRoot, Board.BoardCode, ThreadId, filename);
    }

    protected override Task WaitForNextCheckAsync(TimeSpan interval, CancellationToken cancellationToken)
    {
        if (_retryAt is DateTimeOffset due && due - _clock.GetUtcNow() > interval) interval = due - _clock.GetUtcNow();
        return Task.Delay(interval, _clock, cancellationToken);
    }
}
