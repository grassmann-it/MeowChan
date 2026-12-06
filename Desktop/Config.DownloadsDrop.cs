namespace MeowChan;

public partial class Config
{
    public const int DroppedLinkFileMaxKiBDefault = 256;
    public const int DroppedLinkFileMaxKiBMinimum = 4;
    public const int DroppedLinkFileMaxKiBMaximum = 4096;

    public int DroppedLinkFileMaxKiB { get; set; } = DroppedLinkFileMaxKiBDefault;

    internal long DroppedLinkFileMaxBytes => DroppedLinkFileMaxKiB * 1024L;
}
