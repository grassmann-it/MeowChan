namespace MeowChan;

public partial class Config
{
    public bool LocalMediaPreviewPrivacyEnabled { get; set; }
    public bool LocalMediaPreviewPrivacyDownloads { get; set; } = true;
    public bool LocalMediaPreviewPrivacyArchive { get; set; } = true;
    public bool LocalMediaPreviewPrivacyMedia { get; set; } = true;
    public bool LocalMediaPreviewPrivacyTagging { get; set; } = true;
    public bool LocalMediaPreviewPrivacyFilmstrip { get; set; } = true;
}
