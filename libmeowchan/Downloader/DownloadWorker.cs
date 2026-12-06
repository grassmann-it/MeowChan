namespace MeowChan.Downloader;

using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Http;
using MeowChan.Storage;
using MeowChan.Persistence;
using Serilog;

/// <summary>Publishes a medium only after its contents and manifest are committed.</summary>
public sealed class DownloadWorker
{
    private static readonly MediaStore DefaultStore = new MediaStore();
    private readonly DownloadItem _item;
    private readonly BandwidthLimiter _limiter;
    private readonly MediaStore _store;
    private readonly TimeSpan _bodyIdleTimeout;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger _logger;
    private readonly bool _notifyThread;
    internal Action? AuthorizePublication { get; init; }
    internal Func<CancellationToken, ValueTask<IDisposable>>? AcquirePublicationFence { get; init; }
    internal WorkStateStore? LocalOriginalWorkStore { get; init; }
    internal Action<int>? BytesReceived { get; init; }
    internal MediaCommitResult? CompletedResult { get; private set; }
    internal bool EnableResume { get; init; }
    internal MediaDownloadPartial? PartialDownload { get; set; }
    internal long InitialPartialOffset { get; private set; }
    internal Func<long, CancellationToken, Task<bool>>? CheckFullTransferSpace { get; init; }
    internal long? FullTransferDemand { get; set; }
    internal bool TargetBlocked { get; private set; }
    internal long ReceivedBodyBytes { get; private set; }
    internal bool DownloadedFromNetwork { get; private set; }
    internal long? ExpectedBodyBytes { get; private set; }
    internal string? TransferHost { get; private set; }
    internal TimeSpan? RetryAfterDelay { get; private set; }

    public DownloadWorker(DownloadItem downloadItem, BandwidthLimiter bandwidthLimiter, MediaStore? store = null,
        TimeSpan? bodyIdleTimeout = null, TimeProvider? timeProvider = null, ILogger? logger = null, bool notifyThread = true)
    {
        _item = downloadItem ?? throw new ArgumentNullException(nameof(downloadItem));
        _limiter = bandwidthLimiter ?? throw new ArgumentNullException(nameof(bandwidthLimiter));
        _store = store ?? DefaultStore;
        _bodyIdleTimeout = bodyIdleTimeout ?? HttpDeadlineSettings.Current.BodyIdle;
        IdleTimeoutReadStream.ValidateTimeout(_bodyIdleTimeout, nameof(bodyIdleTimeout));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger ?? Serilog.Core.Logger.None;
        _notifyThread = notifyThread;
    }

    public Task ExecuteAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_item.ContentProfileLease is not ProfileLease expected)
            return ExecuteCoreAsync(_item, cancellationToken, drainLateBody: false);
        // Direct public compatibility is a new execution, not a continuation of a
        // token once borrowed by an item. Acquire synchronously, before any I/O or
        // async scheduling, and own it until all execution/disposal work has ended.
        ProfileAdmissionToken admission = expected.Admission.EnterOrdinaryWriter(cancellationToken);
        return ExecuteOwnedAsync(expected, admission, cancellationToken);
    }

    private async Task ExecuteOwnedAsync(ProfileLease expected, ProfileAdmissionToken admission,
        CancellationToken cancellationToken)
    {
        using (admission)
            await ExecuteAdmittedAsync(expected, admission, cancellationToken).ConfigureAwait(false);
    }

    // The queue owns this token through worker disposal AND its own result finally.
    // Never enter Ordinary here: accepted jobs must finish behind pending Exclusive.
    internal Task ExecuteAdmittedAsync(ProfileLease? expected, ProfileAdmissionToken? admission,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (expected == null)
        {
            if (_item.ContentProfileLease != null || admission != null)
                throw new InvalidOperationException("Profile media execution requires the actual expected profile lease; bind it from Root/runtime wiring.");
            return ExecuteCoreAsync(_item, cancellationToken, drainLateBody: false);
        }
        DownloadItem execution = _item.WithProfileWriteAdmission(admission
            ?? throw new InvalidOperationException("Profile media execution requires the queue job's producer admission."), expected);
        execution.RequireProfileWriteAdmission(expected);
        return ExecuteCoreAsync(execution, cancellationToken, drainLateBody: true);
    }

    private async Task ExecuteCoreAsync(DownloadItem execution, CancellationToken cancellationToken, bool drainLateBody)
    {
        // The queue fence already handles its owner fence; direct calls keep the item's fence.
        DownloadItem acquiringItem = execution.WithPublicationAuthorization(execution.AuthorizePublication + AuthorizePublication)
            .WithPublicationFence(AcquirePublicationFence ?? execution.AcquirePublicationFence);
        LocalOriginalTargetProof? localTarget = null;
        MediaCommitResult? restored = await _store.TryRestoreAsync(acquiringItem, cancellationToken,
            LocalOriginalWorkStore == null ? null : proof => localTarget = proof).ConfigureAwait(false);
        if (restored != null)
        {
            DiscardPartial();
            CompletedResult = restored;
            if (_notifyThread) NotifyDownloaded();
            return;
        }
        if (_notifyThread)
        {
            if (_item.Thread is MeowChan.Boards.Base.BaseThread thread) thread.MarkMediaPending(_item.MediaIdentifier, _item.DestinationPath, _item.Variant);
            else _item.Thread.MarkMediaPending(_item.MediaIdentifier, _item.DestinationPath);
        }

        await using IOriginalMediaFilterLease? filterLease = acquiringItem.Filter == null ? null
            : await acquiringItem.Filter.AcquireAsync(acquiringItem, cancellationToken).ConfigureAwait(false);
        _store.PrepareDownloadDirectory(acquiringItem, cancellationToken);
        // A verified prefix has reserved space for its tail. A local copy would need a new, full staging file.
        if (PartialDownload == null && LocalOriginalWorkStore is { } workStore && filterLease == null
            && await _store.TryCopyLocalOriginalAsync(acquiringItem, workStore, localTarget, cancellationToken).ConfigureAwait(false) is { } copied)
        {
            DiscardPartial();
            CompletedResult = copied;
            if (_notifyThread) NotifyDownloaded();
            return;
        }
        bool resumable = EnableResume && filterLease == null && acquiringItem.ExpectedMimeType == null;
        if (PartialDownload is { } partial)
        {
            if (resumable && _store.CanResumeDownload(acquiringItem, partial))
            {
                InitialPartialOffset = partial.Offset;
                try
                {
                    await DownloadResponseAsync(acquiringItem, filterLease, resumable, cancellationToken, drainLateBody).ConfigureAwait(false);
                    return;
                }
                catch (ResumeMediaFromStartException) { }
            }
            DiscardPartial();
            if (!await CanStartFullTransferAsync(acquiringItem, partial.Validator.Length, cancellationToken).ConfigureAwait(false)) return;
        }
        await DownloadResponseAsync(acquiringItem, filterLease, resumable, cancellationToken, drainLateBody).ConfigureAwait(false);
    }

    private async Task DownloadResponseAsync(DownloadItem acquiringItem, IOriginalMediaFilterLease? filterLease,
        bool resumable, CancellationToken cancellationToken, bool drainLateBody)
    {
        MediaDownloadPartial? prefix = PartialDownload;
        using HttpRequestMessage request = new(HttpMethod.Get, acquiringItem.DownloadUri);
        if (resumable) request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("identity"));
        prefix?.Validator.SetRange(request, prefix.Offset);
        ReceivedBodyBytes = 0;
        ExpectedBodyBytes = prefix?.Remaining;
        TransferHost = null;
        RetryAfterDelay = null;
        HttpClient client = acquiringItem.ImageBoard.GetHttpClient();
        using HttpResponseMessage response = await client.SendAsync(request,
            HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        TransferHost = response.RequestMessage?.RequestUri?.IdnHost;
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
            RetryAfterDelay = ParseRetryAfter(response.Headers.RetryAfter, _timeProvider);
        MeowChan.Http.BrowserChallengeException.ThrowIfPresent(response);
        MediaRangeValidator? validator = resumable ? MediaRangeValidator.FromResponse(response, acquiringItem.DownloadUri) : null;
        long? contentLength = response.Content.Headers.ContentLength;
        if (prefix != null)
        {
            if (response.StatusCode == HttpStatusCode.OK)
            {
                long length = contentLength ?? prefix.Validator.Length;
                DiscardPartial();
                prefix = null;
                if (!await CanStartFullTransferAsync(acquiringItem, length, cancellationToken).ConfigureAwait(false)) return;
            }
            else if (response.StatusCode == HttpStatusCode.PartialContent)
            {
                if (!prefix.Validator.MatchesTail(response, acquiringItem.DownloadUri, prefix.Offset))
                    throw new ResumeMediaFromStartException();
                validator = prefix.Validator;
            }
            else if (response.IsSuccessStatusCode
                || response.StatusCode is HttpStatusCode.PreconditionFailed or HttpStatusCode.RequestedRangeNotSatisfiable)
                throw new ResumeMediaFromStartException();
        }
        // An unavailable media file is a failed media job, never a thread-removal signal.
        response.EnsureSuccessStatusCode();
        if (response.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.PartialContent))
            throw new HttpRequestException(HttpRequestError.InvalidResponse, response.StatusCode.ToString(), statusCode: response.StatusCode);
        if (response.StatusCode == HttpStatusCode.PartialContent && prefix == null)
            throw new InvalidDataException("An unsolicited partial media response cannot be published.");
        if (prefix == null && FullTransferDemand is long checkedLength && contentLength > checkedLength
            && !await CanStartFullTransferAsync(acquiringItem, contentLength.Value, cancellationToken).ConfigureAwait(false)) return;
        ExpectedBodyBytes = prefix?.Remaining ?? contentLength;
        string? actualMime = response.Content.Headers.ContentType?.MediaType;
        string? expectedMimeType = acquiringItem.ExpectedMimeType;
        string extension = Path.GetExtension(acquiringItem.DestinationPath);
        bool htmlHeader = string.Equals(actualMime, "text/html", StringComparison.OrdinalIgnoreCase)
            || string.Equals(actualMime, "application/xhtml+xml", StringComparison.OrdinalIgnoreCase);
        // Booru originals (including the unknown-extension fallback) retain their existing policy.
        bool sniffChanBody = expectedMimeType == null && acquiringItem.Thread is not IExternalMediaWorkOwner;
        if (expectedMimeType == null && !sniffChanBody && htmlHeader)
            expectedMimeType = MediaMimeValidation.FromExtension(extension);
        MediaMimeValidation.ValidateContentType(expectedMimeType, actualMime);
        ChanMediaBodyValidation? chanValidation = sniffChanBody
            ? new ChanMediaBodyValidation(ChanMediaFormats.IsKnownExtension(extension), validator?.Length)
            : null;
        // Transport completeness is independent of provider metadata, including absent provider size.
        DownloadItem verifiedItem = acquiringItem.WithTransportLength(validator?.Length ?? contentLength);
        Stream? raw = await OpenBodyAsync(response.Content, cancellationToken, drainLateBody).ConfigureAwait(false);
        Stream? mime = null;
        Stream? profile = null;
        try
        {
            Stream body = raw;
            mime = acquiringItem.ExpectedMimeType is string expectedMime ? MediaMimeValidation.WrapBody(raw, expectedMime) : null;
            if (mime != null)
            {
                raw = null;
                body = mime;
            }
            if (drainLateBody)
            {
                profile = new ProfileBodyStream(body);
                mime = null;
                raw = null;
                body = profile;
            }
            async Task AccountAndSniffChanReadAsync(ReadOnlyMemory<byte> bytes, CancellationToken token)
            {
                if (!bytes.IsEmpty) await RecordAndThrottleAsync(bytes.Length, token).ConfigureAwait(false);
                chanValidation!.ValidateRead(bytes.Span, endOfStream: bytes.IsEmpty);
            }

            using IdleTimeoutReadStream timedSource = new(body, _bodyIdleTimeout, _timeProvider,
                chanValidation == null ? null : AccountAndSniffChanReadAsync);
            // Chan reads have already been counted, even if sniffing rejected the block.
            Func<int, CancellationToken, Task>? throttle = chanValidation == null ? RecordAndThrottleAsync : null;
            MediaCommitResult completed;
            if (validator != null)
            {
                completed = await _store.CommitDownloadAsync(verifiedItem, timedSource, cancellationToken, throttle,
                    validator, prefix, partial => PartialDownload = partial, chanValidation).ConfigureAwait(false);
                PartialDownload = null;
            }
            else if (filterLease == null)
                completed = await _store.CommitAsync(verifiedItem, timedSource, cancellationToken, throttle).ConfigureAwait(false);
            else
                completed = await filterLease.CommitAsync(verifiedItem, timedSource, _store,
                    throttle ?? (static (_, _) => Task.CompletedTask), cancellationToken).ConfigureAwait(false);
            CompletedResult = completed;
            DownloadedFromNetwork = true;
            // CommitAsync deliberately finishes its short manifest commit after publishing the file,
            // even when cancellation arrives then. This is a verified completion, not a partial file.
            if (_notifyThread) NotifyDownloaded();
            _logger.Debug("Saved verified media {MediaId} to {Path} ({Length} bytes)",
                _item.MediaIdentifier, completed.Path, completed.Length);
        }
        finally
        {
            if (profile != null) await profile.DisposeAsync().ConfigureAwait(false);
            if (mime != null) await mime.DisposeAsync().ConfigureAwait(false);
            if (raw != null) await raw.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task<bool> CanStartFullTransferAsync(DownloadItem item, long length, CancellationToken cancellationToken)
    {
        long demand = Math.Max(item.ExpectedSize ?? 0, length);
        FullTransferDemand = demand;
        if (CheckFullTransferSpace == null || await CheckFullTransferSpace(demand, cancellationToken).ConfigureAwait(false)) return true;
        TargetBlocked = true;
        return false;
    }

    private void DiscardPartial()
    {
        if (PartialDownload is { } partial) _store.DiscardDownloadPartial(partial);
        PartialDownload = null;
    }

    private void NotifyDownloaded()
    {
        if (_item.Thread is MeowChan.Boards.Base.BaseThread thread) thread.MarkMediaAsDownloaded(_item.MediaIdentifier, _item.DestinationPath, _item.Variant);
        else _item.Thread.MarkMediaAsDownloaded(_item.MediaIdentifier, _item.DestinationPath);
    }

    private Task RecordAndThrottleAsync(int bytes, CancellationToken cancellationToken)
    {
        // Count body bytes as they are read, including interrupted or failed attempts.
        // Restoring an existing file never enters this path.
        ReceivedBodyBytes += bytes;
        BytesReceived?.Invoke(bytes);
        return _limiter.ThrottleAsync(bytes, cancellationToken);
    }

    private async Task<Stream> OpenBodyAsync(HttpContent content, CancellationToken cancellationToken, bool drainLateBody)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using CancellationTokenSource deadline = new CancellationTokenSource(_bodyIdleTimeout, _timeProvider);
        using AsyncCancellationLink linked = new AsyncCancellationLink(cancellationToken, deadline.Token);
        Task<Stream>? opening = null;
        try
        {
            opening = content.ReadAsStreamAsync(linked.Token);
            return await opening.WaitAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException exception)
        {
            linked.RequestCancellation();
            if (opening != null)
            {
                // A profile owner cannot release while a late body can still
                // create a stream needing disposal. Unbound callers retain the
                // existing bounded standalone timeout behavior.
                Task disposal = DisposeLateBodyAsync(opening);
                if (drainLateBody) await disposal.ConfigureAwait(false);
                else _ = disposal;
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (deadline.IsCancellationRequested)
                throw new TimeoutException("The media response did not provide its body stream within the idle timeout.", exception);
            throw;
        }
    }

    // IdleTimeoutReadStream keeps standalone timeouts bounded by detaching an
    // uncooperative read. Profile execution must additionally join that actual
    // read after disposing its stream, before its counted async owner can end.
    private sealed class ProfileBodyStream(Stream inner) : Stream
    {
        private Task<int>? _pending;
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ValueTask<int> read = inner.ReadAsync(buffer, cancellationToken);
            if (read.IsCompletedSuccessfully) return read;
            _pending = read.AsTask();
            return new ValueTask<int>(_pending);
        }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override async ValueTask DisposeAsync()
        {
            try { await inner.DisposeAsync().ConfigureAwait(false); }
            finally
            {
                // The worker already owns the read/timeout failure. Join the read without rethrowing it.
                if (_pending is Task pending)
                    await pending.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
            GC.SuppressFinalize(this);
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static TimeSpan? ParseRetryAfter(RetryConditionHeaderValue? header, TimeProvider timeProvider)
    {
        if (header == null) return null;
        TimeSpan delay;
        if (header.Delta is TimeSpan delta) delay = delta;
        else if (header.Date is DateTimeOffset date) delay = date - timeProvider.GetUtcNow();
        else return null;
        if (delay <= TimeSpan.Zero) return TimeSpan.Zero;
        TimeSpan maximum = TimeSpan.FromHours(1);
        return delay > maximum ? maximum : delay;
    }

    private static async Task DisposeLateBodyAsync(Task<Stream> opening)
    {
        // HttpContent implementations may ignore the supplied token. A stream
        // produced after the bounded wait still needs an owner to dispose it.
        try
        {
            await using Stream stream = await opening.ConfigureAwait(false);
        }
        catch (Exception) { }
    }
}
