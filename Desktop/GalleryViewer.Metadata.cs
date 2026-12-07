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
    private MediaDetailsState _detailsState = MediaDetailsState.Loaded;
    private bool DetailsLoading => _detailsState == MediaDetailsState.Loading;
    private bool _refreshTagTargetAfterLoad;
    private bool _metadataSuspended;
    internal Func<GalleryEntry, CancellationToken, Task<GalleryMediaDetails>>? ReadMediaDetails { get; init; }
    internal Func<GalleryEntry, (bool Pending, string? WriteError)>? RatingWriteState { get; init; }
    internal int MediaUnavailableDelayMs { get; set; } = Config.MediaUnavailableDelayMsDefault;
    internal Task MediaDetailsTask { get; private set; } = Task.CompletedTask;

    internal MediaTagSession.PreparedTags? PreparedTagsFor(GalleryEntry entry) =>
        ReferenceEquals(entry, _entry) ? _mediaDetails?.PreparedTags : null;

    private void ResetMediaDetails()
    {
        CancelMediaDetails();
        _mediaDetails = null;
        _ratingAvailable = _ratingPending = false;
        _detailsState = MediaDetailsState.Loading;
        _context.SetLoading(true);
        _ratingStatus.Opacity = 0;
        _ratingStatusButton.IsEnabled = false;
        BeginTagPanelDetailsLoad();
        RefreshPostDecision();
    }

    private void CancelMediaDetails()
    {
        _detailsRead.Cancel();
        _markedDecisionsRead.Cancel();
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
        if (_entry == null || DetailsLoading || RatingWriteState is not { } status) return;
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
        GalleryMediaDetails? cached = replaced ? _neighbourDetails.GetValueOrDefault(entry) : null;
        if (cached?.Available == true)
        {
            Present(cached);
            MediaDetailsTask = Task.CompletedTask;
        }
        else
        {
            MediaDetailsTask = _detailsRead.RunAsync(token => cached != null ? Task.FromResult(cached) : read(entry, token), details => details.Available,
                Present, MediaUnavailableDelayMs, _sessionCancellation);
        }

        void Present(GalleryMediaDetails? details)
        {
            if (_terminalRetirement || _metadataSuspended || !ReferenceEquals(entry, _entry) || AllowsMedia?.Invoke(entry) == false) return;
            bool tagsChanged = !ReferenceEquals(_mediaDetails?.PreparedTags?.Snapshot, details?.PreparedTags?.Snapshot);
            _mediaDetails = details;
            _detailsState = details?.Available == true ? MediaDetailsState.Loaded : MediaDetailsState.Unavailable;
            _context.SetLoading(false);
            _ratingStatus.Opacity = 1;
            _ratingStatusButton.IsEnabled = true;
            EndTagPanelDetailsLoad();
            var (pending, error) = RatingWriteState?.Invoke(entry) ?? (false, null);
            SetRating(details?.Rating, error, available: details?.RatingKnown == true && !pending,
                pending: details?.RatingKnown == true && pending);
            SetLabel(details?.Label);
            SetMediaTags(details?.Tags, details?.TagsBlocked ?? (details?.Tags == null ? Texts.T("tags.unavailable") : null), rebuildContext: false);
            RetargetTagPanel(entry, refreshTarget: _refreshTagTargetAfterLoad || tagsChanged);
            _refreshTagTargetAfterLoad = false;
            UpdateContext();
            WarmNeighbourDetails(entry, read);
        }
    }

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
