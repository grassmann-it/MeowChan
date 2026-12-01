using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using MeowChan.Persistence;

namespace MeowChan.Secrets;

// This file is local-only. ProfileSnapshot excludes it and SettingsTransfer only serializes portable configuration.
internal sealed record BooruAccountSelection(Guid? Reference, int Grants, Guid[] PendingDeletion)
{
    internal static readonly BooruAccountSelection Empty = new(null, 0, []);
    internal const int MaximumPending = 64;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false
    };

    internal static BooruAccountSelection Read(ProfileLease lease, string slot) => lease.RunExclusive(() =>
    {
        lease.EnsureDirectoryIdentity();
        return ReadFile(PathOf(lease, slot));
    });

    internal static string[] ListSlots(ProfileLease lease) => lease.RunExclusive(() =>
    {
        lease.EnsureDirectoryIdentity();
        return RegularProfileFile.EnumerateEntryPaths(lease.ProfileDirectory)
            .Select(path => Path.GetFileName(path))
            .Where(name => BooruSecretReference.IsSelectionFile(name))
            .Select(name => name[(BooruSecretReference.FileName.Length + 1)..].ToUpperInvariant())
            .ToArray();
    });

    internal static void Write(ProfileLease lease, string slot, BooruAccountSelection value)
    {
        using ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter();
        lease.RunStoreWrite(admission, () =>
        {
            lease.EnsureDirectoryIdentity();
            string path = PathOf(lease, slot);
            if (value.Reference is null && value.PendingDeletion.Length == 0) File.Delete(path);
            else ProfileSnapshot.PublishJson(path, value, Json);
            return true;
        });
    }

    private static string PathOf(ProfileLease lease, string slot) =>
        Path.Combine(lease.ProfileDirectory, BooruSecretReference.FileName + "-" + slot);

    private static BooruAccountSelection ReadFile(string path)
    {
        string? json = RegularProfileFile.ReadBoundedText(path, 4096);
        if (json is null) return Empty;
        BooruAccountSelection? value;
        try { value = JsonSerializer.Deserialize<BooruAccountSelection>(json, Json); }
        catch (JsonException) { throw new InvalidDataException("The profile account selection is invalid."); }
        if (value is null || value.Reference == Guid.Empty || value.Grants is < 0 or > 3
            || value.Reference is null && value.Grants != 0
            || value.PendingDeletion is not { Length: <= MaximumPending }
            || value.PendingDeletion.Any(id => id == Guid.Empty || id == value.Reference)
            || value.PendingDeletion.Distinct().Count() != value.PendingDeletion.Length)
            throw new InvalidDataException("The profile account selection is invalid.");
        return value;
    }
}
