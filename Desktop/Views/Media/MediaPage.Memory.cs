using System;
using MeowChan.Gallery;

namespace MeowChan;

public sealed partial class MediaPage
{
    /// <summary>
    /// Drops the derived media index and presentation caches while the window is hidden in the tray or minimized.
    /// The entries are derived data: the cache file and the archive remain authoritative, so the page reads the cache
    /// again on the next show and rebuilds only what changed. This matters for a large library, where the index, the
    /// per-sort orders and the shown rows are the largest holder after the archived threads themselves.
    /// </summary>
    internal void ReleaseHiddenState(bool deferAudioProbe)
    {
        if (_lifetime.IsCancellationRequested) return;
        SuspendHiddenPanel();
        // Stop index and presentation work before dropping their references. Audio results do not retain the
        // presentation graph; without the opt-in, let the already-started file check finish and save its results.
        _building?.Cancel();
        _building = null;
        _presenting?.Cancel();
        _presenting = null;
        _presentPending = false;
        _presentPendingKeepsView = false;
        _progress = null;
        _mediaCountRequest?.Cancel();
        _mediaCountRequest = null;
        _tagCounting?.Cancel();
        _tagCounting = null;
        if (deferAudioProbe) DeferAudioProbe();
        _audioUnknown = 0;

        // A cache load is a cheap file read compared with the in-memory graph it replaces; try it again when shown.
        _cacheTried = false;
        _cacheFile?.ReleaseRetainedIndex();
        _manifests.Clear();
        _snapshot = null;
        _presentIndex = null;
        _lastPresent = null;
        _tagCountIndex = null;
        TagCounts = null;
        _tagSidebar.SetCounts(null, counting: false);
        _sourceTagCache.Clear();
        _sourceArtistCache.Clear();
        _booruCatalogWarm = false;
        ReleaseHandover();
        _shown = Array.Empty<MediaLibraryEntry>();
        UpdatePanelEmptyAction();
        _tiles = Array.Empty<MediaLibraryTile>();
        PresentPositions = Array.Empty<int>();
        _passingTagOccurrences = null;
        _sizeMatches = Array.Empty<MediaLibraryEntry>();
        _sizeIncludesMissing = false;
        _userOrder = null;
        _optionsFor = null;
        _threadTitlesFor = null;
        _threadTitles = null;
        _mediaCountIndex = null;
        _mediaCountThread = null;
        _threadMedia = null;
        _mediaViewRanks = null;
        _untagged = null;
        _untaggedTiles = null;
        _stampProjection = null;
        _taggableTiles = Array.Empty<MediaLibraryTile>();
        _stampOmittedTiles = 0;
        SetPanelRow(null);
        _panelWanted = null;
        _panelDirty = false;
        _panel?.ShowEmpty();
        _ = ReleasePanelVideos();

        // The rows keep every tile and entry alive; the grid shows an empty page until ActivateAsync rebuilds it.
        _grid.ItemsSource = null;
        UpdateStatus();
    }

    internal bool HasRetainedPresentationCacheForTests =>
        _lastPresent != null || _tagCountIndex != null || TagCounts != null || (_sourceTagCache.HasCachedIndex || _sourceArtistCache.HasCachedIndex);

    internal bool IsBooruCatalogWarmForTests => _booruCatalogWarm;
}
