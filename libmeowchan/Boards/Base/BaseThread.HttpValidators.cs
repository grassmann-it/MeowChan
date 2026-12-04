using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.Http;
using MeowChan.Persistence;
using Microsoft.Data.Sqlite;

namespace MeowChan.Boards.Base;

public abstract partial class BaseThread
{
    // Providers call these helpers while holding their per-watch check gate.
    private (string Url, long Generation, string Representation)? _httpValidationScope;
    private WatchHttpValidators? _httpValidators;
    private bool _hasHttpSnapshot;
    private DateTimeOffset? _httpCapturedAt;
    private ResourceId HttpValidatorResource => new(Board.ImageBoard.Name, Board.BoardCode, ThreadId);

    internal async Task<(WatchHttpValidators? Validators, bool HasSnapshot)> GetWatchValidatorsAsync(
        string representation, CancellationToken token)
    {
        var scope = (Url, WatchGeneration, representation);
        if (_httpValidationScope != scope)
        {
            _httpValidators = null;
            _httpCapturedAt = null;
            _hasHttpSnapshot = false;
            if (_content is { } content && content.Snapshot.CaptureEnabled)
            {
                try
                {
                    (_httpValidators, _httpCapturedAt) = await content.Catalog.ReadWatchValidatorsAsync(
                        HttpValidatorResource, scope.Url, scope.WatchGeneration, representation, token).ConfigureAwait(false);
                    _hasHttpSnapshot = _httpValidators != null;
                }
                catch (Exception exception) when (exception is IOException or SqliteException)
                {
                    Logger.Debug(exception, "Could not read HTTP validators for thread {ThreadId}", ThreadId);
                }
            }
            _httpValidationScope = scope;
        }
        return (_httpValidators, _hasHttpSnapshot);
    }

    internal async Task RememberWatchValidatorsAsync(WatchHttpValidators? observed, bool notModified,
        DateTimeOffset? capturedAt, CancellationToken token, ContentCancellationScope? scope = null)
    {
        token.ThrowIfCancellationRequested();
        if (notModified)
        {
            if (observed == _httpValidators) return;
            capturedAt = _httpCapturedAt;
        }
        _hasHttpSnapshot = true;
        _httpValidators = observed;
        _httpCapturedAt = null;
        if (observed is not { IsConditional: true } || capturedAt is not { } captured
            || _content is not { } content || _httpValidationScope is not { } key)
            return;
        ThreadContentStatus status = content.Snapshot;
        if (!status.CaptureEnabled || status.LastCapturedAt != captured) return;

        try
        {
            // A 304 is safe on restart only after both capture and media selection
            // settle. The timestamp guard also rejects failed or superseded captures.
            Task<bool> Write(ProfileAdmissionToken owner, CancellationToken commitToken) =>
                content.Catalog.WriteWatchValidatorsAdmittedAsync(owner, HttpValidatorResource, key.Url, key.Generation,
                    key.Representation, captured, observed, commitToken);
            ProfileAdmissionToken? admission = ContentAdmissionFor(token, scope);
            // A monitor's accepted capture and media selection already use this admission.
            // Let shutdown drain the matching validator transaction under the same owner.
            bool saved = await (admission == null
                ? content.WithStoreWriterAsync(owner => Write(owner, token), token)
                : Write(admission, CancellationToken.None))
                .ConfigureAwait(false);
            if (saved) _httpCapturedAt = captured;
        }
        catch (Exception exception) when (exception is IOException or SqliteException)
        {
            Logger.Debug(exception, "Could not save HTTP validators for thread {ThreadId}", ThreadId);
        }
    }
}
