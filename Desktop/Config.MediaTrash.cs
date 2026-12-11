using System;
using System.IO;
using System.Text.Json;
using MeowChan.Storage;

namespace MeowChan;

public partial class Config
{
    public int MediaTrashDays { get; set; } = MediaTrashPolicy.DefaultDays;
    public int MediaTrashSettingsVersion => 1;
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

    internal void MigrateMediaTrashDays(JsonElement settings)
    {
        // Older serializers wrote 30 even when the user had never chosen a value.
        if (MediaTrashDays == 30 && (!settings.TryGetProperty(nameof(MediaTrashSettingsVersion), out var version)
            || version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out int saved) || saved < 1))
            MediaTrashDays = MediaTrashPolicy.DefaultDays;
    }

    internal static string ReadForeignTrashDownloadPath(string profileDirectory)
    {
        string path = Path.Combine(profileDirectory, SettingsFileName);
        string relativeBase = Path.GetFullPath(Environment.CurrentDirectory);
        if (TryRead(path, relativeBase, out Config? primary, out _, foreignRead: true) == LoadStatus.Valid)
            return primary!.DownloadPath;
        if (TryRead(path + ".bak", relativeBase, out Config? backup, out _, foreignRead: true) == LoadStatus.Valid)
            return backup!.DownloadPath;
        throw new InvalidDataException("The saved profile settings could not be read.");
    }

    private void CopyMediaTrashSettings(Config source) =>
        (MediaTrashDays, MediaTrashGiB, MediaTrashWarning) = (source.MediaTrashDays, source.MediaTrashGiB, source.MediaTrashWarning);
}
