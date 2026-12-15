using System;
using System.Collections.Generic;
using MeowChan.Gallery;

namespace MeowChan.Desktop;

internal sealed partial class GalleryViewer
{
    private readonly GallerySlideshowShuffle _slideshowShuffle = new(Random.Shared);
    private IReadOnlyList<GalleryEntry> _slideshowEntries = [];

    private void RestartSlideshowOrder()
    {
        _slideshowShuffle.Restart();
        if (_entry != null && _playbackPreferences.Order == GallerySlideshowOrder.Shuffle)
            _slideshowShuffle.Show(_entry);
        UpdateSlideshowAvailability();
    }

    private int SlideshowStep() => _playbackPreferences.Order switch
    {
        GallerySlideshowOrder.Reverse => _previous.IsEnabled ? SpreadTurnDelta(-1) : 0,
        GallerySlideshowOrder.Shuffle => ShuffleStep(),
        _ => _next.IsEnabled ? SpreadTurnDelta(1) : 0
    };

    private int ShuffleStep()
    {
        int position = _filmstrip.CurrentIndex;
        if (position < 0 || _slideshowShuffle.Next(_slideshowEntries, AssociationRevision) is not int next) return 0;
        int offset = next - position;
        return (offset < 0 ? _galleryPreviousAvailable : _galleryNextAvailable) ? offset : 0;
    }
}
