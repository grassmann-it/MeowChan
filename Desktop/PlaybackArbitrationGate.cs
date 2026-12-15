using System;
using System.Threading.Tasks;

namespace MeowChan.Desktop;

/// <summary>Gives the gallery exclusive ownership of media playback while it is opening or visible.</summary>
internal sealed class PlaybackArbitrationGate
{
    private readonly object _sync = new();
    private Task _releaseTask = Task.CompletedTask;
    private bool _galleryOwnsPlayback;
    private long _galleryClaim;

    internal VideoDecodingSession? VideoDecoding { get; init; }

    internal bool GalleryOwnsPlayback
    {
        get { lock (_sync) return _galleryOwnsPlayback; }
    }

    internal long GalleryClaimVersion
    {
        get { lock (_sync) return _galleryClaim; }
    }

    /// <summary>Claims playback for the gallery and releases the competing inline players once per handoff.</summary>
    internal Task EnterGalleryAsync(Func<Task> releaseInlinePlayers, out long claim)
    {
        ArgumentNullException.ThrowIfNull(releaseInlinePlayers);
        lock (_sync)
        {
            claim = ++_galleryClaim;
            if (_galleryOwnsPlayback) return _releaseTask;
            _galleryOwnsPlayback = true;
            _releaseTask = releaseInlinePlayers();
            return _releaseTask;
        }
    }

    internal bool IsCurrentGalleryClaim(long claim)
    {
        lock (_sync) return _galleryOwnsPlayback && claim == _galleryClaim;
    }

    /// <summary>Returns playback to the inline surfaces. A cancelled start may release only its own claim.</summary>
    internal void ExitGallery(long? claim = null)
    {
        lock (_sync)
        {
            if (claim.HasValue && claim.Value != _galleryClaim) return;
            _galleryOwnsPlayback = false;
            _releaseTask = Task.CompletedTask;
        }
    }
}
