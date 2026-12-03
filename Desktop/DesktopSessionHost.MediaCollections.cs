namespace MeowChan.Desktop;

internal sealed partial class DesktopSessionHost
{
    private MediaCollectionStore? _mediaCollections;
    internal MediaCollectionStore MediaCollections => _mediaCollections ??= new(_profileLease);
}
