using System;
using MeowChan.Storage;

namespace MeowChan;

public partial class Config
{
    public int MediaTrashDays { get; set; } = MediaTrashPolicy.DefaultDays;
    public int MediaTrashGiB { get; set; } = MediaTrashPolicy.DefaultGiB;
    public int MediaTrashWarning { get; set; } = MediaTrashPolicy.DefaultWarning;

    internal MediaTrashPolicy TrashPolicy => new(
        Math.Clamp(MediaTrashDays, MediaTrashPolicy.MinDays, MediaTrashPolicy.MaxDays),
        Math.Clamp(MediaTrashGiB, MediaTrashPolicy.MinGiB, MediaTrashPolicy.MaxGiB),
        Math.Clamp(MediaTrashWarning, MediaTrashPolicy.MinWarning, MediaTrashPolicy.MaxWarning));

    private void NormalizeMediaTrashSettings() =>
        (MediaTrashDays, MediaTrashGiB, MediaTrashWarning) = TrashPolicy;

    private void ValidateMediaTrashSettings()
    {
        if (MediaTrashDays != TrashPolicy.Days) throw new ArgumentOutOfRangeException(nameof(MediaTrashDays));
        if (MediaTrashGiB != TrashPolicy.GiB) throw new ArgumentOutOfRangeException(nameof(MediaTrashGiB));
        if (MediaTrashWarning != TrashPolicy.WarningPercent) throw new ArgumentOutOfRangeException(nameof(MediaTrashWarning));
    }

    private void CopyMediaTrashSettings(Config source) =>
        (MediaTrashDays, MediaTrashGiB, MediaTrashWarning) = (source.MediaTrashDays, source.MediaTrashGiB, source.MediaTrashWarning);
}
