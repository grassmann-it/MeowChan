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
        // Read the saved primary document without activating or recovering the profile.
        string path = Path.Combine(profileDirectory, SettingsFileName);
        string text = ReadSettingsText(path, foreignRead: true);
        using var document = JsonDocument.Parse(text, new JsonDocumentOptions { AllowDuplicateProperties = false });
        var settings = document.RootElement;
        if (settings.ValueKind != JsonValueKind.Object
            || settings.TryGetProperty(nameof(SchemaVersion), out var version) && (!version.TryGetInt32(out int schema) || schema != 1))
            throw new InvalidDataException("Foreign profile settings are unsupported.");
        if (!settings.TryGetProperty(nameof(DownloadPath), out var saved))
            return GetDefaultDownloadPath("oChan");
        string? downloads = saved.GetString();
        if (downloads == null || !Path.IsPathFullyQualified(downloads))
            throw new InvalidDataException("The saved download path is ambiguous.");
        return Path.GetFullPath(downloads);
    }

    private void CopyMediaTrashSettings(Config source) =>
        (MediaTrashDays, MediaTrashGiB, MediaTrashWarning) = (source.MediaTrashDays, source.MediaTrashGiB, source.MediaTrashWarning);
}
