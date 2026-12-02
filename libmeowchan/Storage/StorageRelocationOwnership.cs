using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MeowChan.Persistence;

namespace MeowChan.Storage;

/// <summary>
/// Positive provenance for explicitly private outputs. Never adopts an existing
/// directory. Profile copies/snapshots revoke the current epoch before exporting
/// absolute references; the epoch is not portable profile data.
/// </summary>
internal sealed class StorageRelocationOwnership(ProfileLease lease)
{
    // The old bare GUID is indistinguishable from user data. Never adopt or
    // rotate it; any receipts depending on it remain protected.
    internal const string EpochName = ".meowchan-relocation-owner-v2";
    private const string EpochHeader = "MeowChan relocation owner v2\n";
    internal const string ReceiptName = ".meowchan-relocation-receipt-v1";
    private readonly string _epochPath = Path.Combine(lease.ProfileDirectory, EpochName);

    internal static bool IsLocalMetadata(string name) => name == EpochName
        || name.StartsWith(EpochName + ".pending-", StringComparison.Ordinal)
            && Guid.TryParseExact(name.AsSpan(EpochName.Length + ".pending-".Length), "N", out _);

    // Called with the profile lock, before any metadata-only profile capture.
    // Write a fresh epoch rather than deleting the old file: a failed/interrupted
    // backup may pin too much, but never publishes a copy before revocation.
    internal void RevokeForProfileCopy()
    {
        lease.EnsureDirectoryIdentity();
        string prefix = OwnerPrefix(lease.ProfileDirectory);
        if (ReadEpoch(_epochPath, prefix) is not null) PublishEpoch(Guid.NewGuid(), prefix, replace: true);
    }

    internal Guid? CurrentEpoch() => CurrentEpoch(lease.ProfileDirectory);

    internal static Guid? CurrentEpoch(string directory)
    {
        try { return ReadOwnerEpoch(directory); }
        catch (Exception error) when (Unavailable(error)) { return null; }
    }

    internal static Guid? ReadOwnerEpoch(string directory) =>
        ReadEpoch(Path.Combine(directory, EpochName), OwnerPrefix(directory));

    internal Guid OpenPrivateEpoch(ProfileAdmissionToken admission) => lease.RunStoreWrite(admission, () =>
    {
        lease.EnsureDirectoryIdentity();
        string prefix = OwnerPrefix(lease.ProfileDirectory);
        return ReadEpoch(_epochPath, prefix) ?? PublishEpoch(Guid.NewGuid(), prefix, replace: false);
    });

    internal Guid? Find(string directory, string identity, RelocationFile[] files)
    {
        try
        {
            if (CurrentEpoch() is not { } epoch) return null;
            string path = Path.Combine(directory, ReceiptName);
            ProfileSnapshot.CheckProfileEntry(path);
            if (RegularProfileFile.ReadBoundedText(path, 512) is not { } receipt) return null;
            string profile = StorageRelocationPaths.DirectoryIdentity(lease.ProfileDirectory).RelocationToken;
            return receipt == Receipt(epoch, profile, directory, identity, files) ? epoch : null;
        }
        catch (Exception error) when (Unavailable(error)) { return null; }
    }

    internal static void MarkPrivateTarget(RelocationJournal journal, RelocationStage stage)
    {
        string root = journal.Request.DestinationRoot;
        WriteNew(Path.Combine(stage.Part(root), ReceiptName), TargetReceipt(journal, stage));
    }

    internal static void RemoveUnpublishedReceipt(RelocationJournal journal, RelocationStage stage, string directory)
    {
        if (stage.PublishedOwnership is null) return;
        string path = Path.Combine(directory, ReceiptName);
        ProfileSnapshot.CheckProfileEntry(path);
        if (RegularProfileFile.ReadBoundedText(path, 512) == TargetReceipt(journal, stage)) File.Delete(path);
    }

    private static string TargetReceipt(RelocationJournal journal, RelocationStage stage) =>
        Receipt(stage.PublishedOwnership!.Value, journal.ProfileIdentity, stage.Target(journal.Request.DestinationRoot),
            stage.TargetIdentity, stage.Files);

    private static string Receipt(Guid epoch, string profile, string directory, string identity, RelocationFile[] files)
        => $"{epoch:N}\n{profile}\n{identity}\n{ProfileInstanceIdentity.PathFingerprint(directory)}\n"
            + Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(files)));

    private static string OwnerPrefix(string directory) =>
        EpochHeader + StorageRelocationPaths.DirectoryIdentity(directory).RelocationToken + "\n"
            + ProfileInstanceIdentity.PathFingerprint(directory) + "\n";

    private static Guid? ReadEpoch(string path, string prefix)
    {
        ProfileSnapshot.CheckProfileEntry(path);
        string? text;
        try
        {
            if ((RegularProfileFile.GetEntryAttributes(path) & FileAttributes.Directory) != 0) return null;
            text = RegularProfileFile.ReadBoundedText(path, prefix.Length + 32);
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        catch (ProfileDocumentTooLargeException) { return null; }
        return text is not null && text.Length == prefix.Length + 32 && text.StartsWith(prefix, StringComparison.Ordinal)
            && Guid.TryParseExact(text.AsSpan(prefix.Length), "N", out Guid epoch) && epoch != Guid.Empty
            && text.AsSpan(prefix.Length).SequenceEqual(epoch.ToString("N").AsSpan()) ? epoch : null;
    }

    private Guid PublishEpoch(Guid epoch, string prefix, bool replace)
    {
        string pending = _epochPath + ".pending-" + Guid.NewGuid().ToString("N");
        bool created = false;
        try
        {
            using (FileStream stream = new(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                Write(stream, prefix + epoch.ToString("N"));
            }
            File.Move(pending, _epochPath, overwrite: replace);
        }
        finally { if (created) File.Delete(pending); }
        return epoch;
    }

    private static void WriteNew(string path, string value)
    {
        using FileStream stream = new(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        Write(stream, value);
    }

    private static void Write(FileStream stream, string value)
    {
        stream.Write(Encoding.UTF8.GetBytes(value));
        stream.Flush(flushToDisk: true);
    }

    internal static bool Unavailable(Exception error) =>
        error is IOException or InvalidDataException or UnauthorizedAccessException or PlatformNotSupportedException;
}
