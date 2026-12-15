using MeowChan.Gallery;

namespace MeowChan.Desktop;

internal sealed partial class DesktopSessionHost
{
    private GalleryFileMetadataStore? _galleryFileMetadata;
    internal GalleryFileMetadataStore GalleryFileMetadata => _galleryFileMetadata ??= new(_profileLease);
}
