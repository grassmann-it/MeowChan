using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan.Desktop;

internal sealed record GalleryMediaDetails(int? Rating, string? Label, bool RatingKnown,
    IReadOnlyList<string>? Tags, string? TagsBlocked, IReadOnlyList<string>? Provider, bool ProviderKnown,
    MediaTagSession.PreparedTags? PreparedTags = null)
{
    internal bool Available => RatingKnown && Tags != null && ProviderKnown;
    internal bool CanPreload => RatingKnown && (Tags != null || TagsBlocked != null) && ProviderKnown;
}

internal sealed partial class GalleryViewer
{
    private readonly MediaDetailsRead _detailsRead = new();
    private readonly MediaDetailsRead _markedDecisionsRead = new();
    private readonly Dictionary<GalleryEntry, GalleryMediaDetails> _neighbourDetails = new();
    private CancellationTokenSource? _detailsWarmup;
    private readonly SemaphoreSlim _detailsWarmupSlot = new(1, 1);
    private GalleryMediaDetails? _mediaDetails;
    private bool _detailsPending;
    private bool _hasPresentedDetails;
    private bool _markedDecisionsPending;
    private (bool Selected, bool Pending)? _nextFavorite;
    private bool _metadataSuspended;
    internal Func<GalleryEntry, CancellationToken, Task<GalleryMediaDetails>>? ReadMediaDetails { get; init; }
    internal Func<GalleryEntry, (bool Selected, bool Pending)>? FavoriteState { get; init; }
    internal Func<GalleryEntry, (bool Pending, string? WriteError)>? RatingWriteState { get; init; }
    internal int MediaUnavailableDelayMs { get; set; } = Config.MediaUnavailableDelayMsDefault;
    internal Task MediaDetailsTask { get; private set; } = Task.CompletedTask;

    internal MediaTagSession.PreparedTags? PreparedTagsFor(GalleryEntry entry) =>
        !_detailsPending && ReferenceEquals(entry, _entry) ? _mediaDetails?.PreparedTags : null;

    internal bool TryGetTagReadBlock(GalleryEntry entry, out string? reason)
    {
        reason = null;
        if (ReadMediaDetails == null || !ReferenceEquals(entry, _entry)) return false;
        if (_detailsPending) return true;
        reason = _tagsUnavailableReason;
        return _hasPresentedDetails && _tagNames == null;
    }

    private void BeginMediaDetailsSwitch()
    {
        CancelMediaDetails();
        _detailsPending = true;
        _nextFavorite = null;
    }

    private void CancelMediaDetails()
    {
        _detailsRead.Cancel();
        _markedDecisionsRead.Cancel();
        _markedDecisionsPending = false;
        MediaDetailsTask = Task.CompletedTask;
        CancellationTokenSource? warmup = _detailsWarmup;
        _detailsWarmup = null;
        warmup?.Cancel();
    }

    private void SuspendMediaDetails()
    {
        _metadataSuspended = ReadMediaDetails != null;
        CancelMediaDetails();
        _neighbourDetails.Clear();
    }

    private void ResumeMediaDetails()
    {
        if (!_metadataSuspended) return;
        _metadataSuspended = false;
        if (_entry is { } entry) StartMediaDetails(entry, replaced: false);
    }

    internal void RefreshGalleryRatingWrite()
    {
        if (_entry == null || _detailsPending || RatingWriteState is not { } status) return;
        var (pending, error) = status(_entry);
        bool known = _mediaDetails?.RatingKnown == true;
        SetRating(_ratingValue, error, available: known && !pending, pending: known && pending);
    }

    internal void RefreshMediaDetails()
    {
        if (ReadMediaDetails == null || _entry == null || _terminalRetirement || _metadataSuspended) return;
        _neighbourDetails.Clear();
        StartMediaDetails(_entry, replaced: false);
    }

    private void StartMediaDetails(GalleryEntry entry, bool replaced)
    {
        if (ReadMediaDetails is not { } read) return;
        CancelMediaDetails();
        _detailsPending = true;
        GalleryMediaDetails? cached = replaced ? _neighbourDetails.GetValueOrDefault(entry) : null;
        GalleryTagPanelController? markedController = _marks is { Count: > 0 } ? _tagController : null;
        GalleryEntry[] markedTargets = markedController?.DecisionTargets().ToArray() ?? [];
        if (markedController?.Decisions is { } decisions)
        {
            MediaDetailsTask = _detailsRead.PublishAsync<GalleryPanelDetails>(async token =>
            {
                Task<GalleryMediaDetails?> medium = cached == null
                    ? MediaDetailsRead.ReadAsync(ct => read(entry, ct), token) : Task.FromResult<GalleryMediaDetails?>(cached);
                Task<GalleryDecisionView?> marked = MediaDetailsRead.ReadAsync(ct => Task.FromResult(decisions.View(markedTargets, ct)), token);
                await Task.WhenAll(medium, marked).ConfigureAwait(false);
                return new(await medium.ConfigureAwait(false), await marked.ConfigureAwait(false));
            }, result => result.Medium?.Available == true && result.Marked?.Available == true,
                result => Present(result?.Medium, result?.Marked ?? GalleryDecisionView.Unavailable),
                MediaUnavailableDelayMs, _sessionCancellation);
        }
        else if (cached?.Available == true) Present(cached);
        else MediaDetailsTask = _detailsRead.RunAsync(token => cached != null ? Task.FromResult(cached) : read(entry, token),
            details => details.Available, details => Present(details), MediaUnavailableDelayMs, _sessionCancellation);

        void Present(GalleryMediaDetails? details, GalleryDecisionView? marked = null)
        {
            if (_terminalRetirement || _metadataSuspended || !ReferenceEquals(entry, _entry) || AllowsMedia?.Invoke(entry) == false) return;
            bool tagsChanged = !ReferenceEquals(_mediaDetails?.PreparedTags?.Snapshot, details?.PreparedTags?.Snapshot)
                || _mediaDetails?.TagsBlocked != details?.TagsBlocked
                || (_tagNames == null) != (details?.Tags == null);
            _mediaDetails = details;
            _detailsPending = false;
            _hasPresentedDetails = true;
            if ((FavoriteState?.Invoke(entry) ?? _nextFavorite) is { } favorite)
                SetFavorite(favorite.Selected, favorite.Pending, refreshRow: false, flash: !replaced);
            _nextFavorite = null;
            var (pending, error) = RatingWriteState?.Invoke(entry) ?? (false, null);
            _labelColor = details?.Label;
            SetRating(details?.Rating, error, available: details?.RatingKnown == true && !pending,
                pending: details?.RatingKnown == true && pending, refreshRows: false, flash: !replaced);
            SetMediaTags(details?.Tags, details?.TagsBlocked ?? (details?.Tags == null ? Texts.T("tags.unavailable") : null), rebuildContext: false);
            if (!_tagPanelOpen) RefreshPanelCounter();
            if (ReferenceEquals(markedController, _tagController) && marked != null
                && markedTargets.SequenceEqual(markedController!.DecisionTargets()))
                RetargetTagPanel(entry, refreshTarget: tagsChanged, markedView: marked);
            else RetargetTagPanel(entry, refreshTarget: tagsChanged);
            UpdateContext();
            WarmNeighbourDetails(entry, read);
        }
    }

    private sealed record GalleryPanelDetails(GalleryMediaDetails? Medium, GalleryDecisionView? Marked);

    private void WarmNeighbourDetails(GalleryEntry current, Func<GalleryEntry, CancellationToken, Task<GalleryMediaDetails>> read)
    {
        int at = _filmstrip.CurrentIndex;
        if (_filmstrip.EntryAt(at)?.EntryKey != current.EntryKey)
            at = IndexInList(_slideshowEntries, current);
        if (at < 0) return;
        GalleryEntry[] neighbours = new[] { _filmstrip.EntryAt(at - 1), _filmstrip.EntryAt(at + 1) }
            .OfType<GalleryEntry>().Where(entry => AllowsMedia?.Invoke(entry) != false).Distinct().ToArray();
        foreach (GalleryEntry key in _neighbourDetails.Keys.Where(key => !neighbours.Contains(key)).ToArray())
            _neighbourDetails.Remove(key);
        if (neighbours.All(_neighbourDetails.ContainsKey)) return;
        CancellationTokenSource warmup = CancellationTokenSource.CreateLinkedTokenSource(_sessionCancellation);
        _detailsWarmup = warmup;
        _ = WarmAsync();

        async Task WarmAsync()
        {
            using (warmup)
            {
                CancellationToken token = warmup.Token;
                try
                {
                    await _detailsWarmupSlot.WaitAsync(token);
                    try
                    {
                        foreach (GalleryEntry neighbour in neighbours)
                        {
                            token.ThrowIfCancellationRequested();
                            if (_neighbourDetails.ContainsKey(neighbour)) continue;
                            // One reader at a time even when a synchronous metadata source takes time to observe cancellation.
                            GalleryMediaDetails details = await Task.Run(() => read(neighbour, token), token);
                            if (!token.IsCancellationRequested && details.CanPreload) _neighbourDetails[neighbour] = details;
                        }
                    }
                    finally { _detailsWarmupSlot.Release(); }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    Serilog.Log.Debug(error, "Could not preload gallery metadata");
                }
                finally
                {
                    if (ReferenceEquals(_detailsWarmup, warmup)) _detailsWarmup = null;
                }
            }
        }
    }
}
