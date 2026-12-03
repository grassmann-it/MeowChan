using MeowChan.Gallery;

namespace MeowChan.Desktop;

internal sealed partial class DesktopSessionHost
{
    private MediaCollectionStore? _mediaCollections;
    internal MediaCollectionStore MediaCollections => _mediaCollections ??= new(_profileLease);
    private MediaAlbumStore? _mediaAlbums;
    internal MediaAlbumStore MediaAlbums => _mediaAlbums ??= new(_profileLease);
}
