using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Http;

namespace MeowChan.Archive;

internal sealed record ArchiveExportUpdate(ArchiveExportInspection Existing, bool ConfirmPreserveBackup);
internal sealed record ArchiveExportPublication(string? BackupDirectory, string? Warning);
internal sealed record ArchiveExportJournal(string BackupName, Guid ExportId, int Generation, bool PreserveBackup,
    string? BackupFingerprint = null);

/// <summary>Cross-process lock for a destination. The stable lock file is intentionally retained.</summary>
internal sealed class ArchiveExportTargetLease : IDisposable
{
    private readonly FileStream _stream;
    private ArchiveExportTargetLease(FileStream stream) => _stream = stream;
    public static ArchiveExportTargetLease Acquire(string destination)
    {
        ArchiveExportMetadataFile.RejectLinks(Path.GetDirectoryName(destination)!);
        string lockPath = Path.Combine(Path.GetDirectoryName(destination)!, ".meowchan-export-lock-" + Key(destination));
        return new ArchiveExportTargetLease(new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
    }
    internal static string Key(string destination) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        OperatingSystem.IsWindows() ? destination.ToUpperInvariant() : destination)))[..24];
    public void Dispose() => _stream.Dispose();
}

internal static class ArchiveExportReplacement
{
    private static string ReadJournalText(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        if (bytes.Length > 0) Interlocked.Add(ref TransferMeter.For(TransferMeter.LocalKey).DiskRead, bytes.Length);
        using MemoryStream input = new(bytes, writable: false);
        using StreamReader reader = new(input, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private static string JournalPath(string destination) => Path.Combine(Path.GetDirectoryName(destination)!,
        ".meowchan-export-journal-" + ArchiveExportTargetLease.Key(destination) + ".json");

    /// <summary>Restores only a missing history destination backed by its exact interrupted update.</summary>
    internal static void RecoverHistory(string destination, ResourceId thread, Guid exportId, int generation)
    {
        if (!Path.IsPathFullyQualified(destination) || Path.GetDirectoryName(destination) == null) return;
        if (Directory.Exists(destination) || File.Exists(destination) || !File.Exists(JournalPath(destination))) return;
        using ArchiveExportTargetLease lease = ArchiveExportTargetLease.Acquire(destination);
        if (Directory.Exists(destination) || File.Exists(destination)) return;
        string journalPath = JournalPath(destination);
        if (!File.Exists(journalPath)) return;
        FileInfo info = new(journalPath);
        if (info.LinkTarget != null || info.Length > 2048) throw new InvalidDataException("Export recovery journal is unsafe.");
        ArchiveExportJournal? journal;
        try { journal = JsonSerializer.Deserialize<ArchiveExportJournal>(ReadJournalText(journalPath)); }
        catch (JsonException ex) { throw new InvalidDataException("Export recovery journal is invalid.", ex); }
        if (journal == null || journal.ExportId != exportId || journal.Generation != (long)generation + 1 ||
            journal.BackupFingerprint == null || journal.BackupFingerprint.Length != 64 ||
            !journal.BackupFingerprint.All(Uri.IsHexDigit) || journal.BackupName == null ||
            !journal.BackupName.StartsWith(".meowchan-export-backup-", StringComparison.Ordinal) ||
            journal.BackupName.Length != ".meowchan-export-backup-".Length + 32 ||
            !Guid.TryParseExact(journal.BackupName[".meowchan-export-backup-".Length..], "N", out _))
            throw new InvalidDataException("Export recovery journal does not match its history entry.");
        string backup = Path.Combine(Path.GetDirectoryName(destination)!, journal.BackupName);
        ArchiveExportInspection fallback = ArchiveExportMetadataFile.InspectAsync(backup, thread).GetAwaiter().GetResult();
        if (fallback.Metadata.ExportId != exportId || fallback.Metadata.Generation != generation ||
            fallback.ObservedFingerprint != journal.BackupFingerprint)
            throw new InvalidDataException("Export recovery backup does not match its history entry and journal.");
        Recover(destination);
    }

    internal static void Recover(string destination)
    {
        string journalPath = JournalPath(destination);
        if (!File.Exists(journalPath)) return;
        FileInfo journalInfo = new(journalPath);
        if (journalInfo.LinkTarget != null || journalInfo.Length > 2048) throw new InvalidDataException("Export recovery journal is unsafe.");
        ArchiveExportJournal? journal;
        try { journal = JsonSerializer.Deserialize<ArchiveExportJournal>(ReadJournalText(journalPath)); }
        catch (JsonException ex) { throw new InvalidDataException("Export recovery journal is invalid.", ex); }
        if (journal == null || journal.ExportId == Guid.Empty || journal.Generation < 1 ||
            !journal.BackupName.StartsWith(".meowchan-export-backup-", StringComparison.Ordinal) ||
            journal.BackupName.Length != ".meowchan-export-backup-".Length + 32 ||
            !Guid.TryParseExact(journal.BackupName[".meowchan-export-backup-".Length..], "N", out _))
            throw new InvalidDataException("Export recovery journal is invalid.");
        string backup = Path.Combine(Path.GetDirectoryName(destination)!, journal.BackupName);
        ArchiveExportMetadataFile.RejectLinks(backup);
        ArchiveExportMetadataFile.RejectLinks(destination);
        if (!Directory.Exists(destination) && Directory.Exists(backup))
            Directory.Move(backup, destination);
        if (!Directory.Exists(destination)) throw new IOException("Export recovery could not find either target or fallback.");
        ArchiveExportInspection current = ArchiveExportMetadataFile.InspectAsync(destination).GetAwaiter().GetResult();
        bool published = current.Metadata.ExportId == journal.ExportId && current.Metadata.Generation == journal.Generation;
        if (published)
        {
            if (current.RequiresBackup)
                throw new IOException($"The published export has changed or failed verification. Recovery requires manual review; " +
                    $"the target '{destination}', any fallback at '{backup}', and recovery journal have been retained.");
            if (Directory.Exists(backup) && !journal.PreserveBackup && journal.BackupFingerprint != null)
            {
                try
                {
                    ArchiveExportInspection fallback = ArchiveExportMetadataFile.InspectAsync(backup).GetAwaiter().GetResult();
                    if (fallback.ObservedFingerprint == journal.BackupFingerprint && !fallback.RequiresBackup)
                        Directory.Delete(backup, true);
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
                { /* Keep an uncertain fallback for manual review. */ }
            }
        }
        else if (Directory.Exists(backup))
            throw new IOException("Export recovery found two divergent folders; manual review is required.");
        File.Delete(journalPath);
    }

    internal static async Task<ArchiveExportPublication> PublishAsync(string stage, string destination, ArchiveExportUpdate update,
        ArchiveExportMetadata next, CancellationToken token)
    {
        ArchiveExportInspection current = await ArchiveExportMetadataFile.InspectAsync(destination,
            update.Existing.Metadata.Thread, token).ConfigureAwait(false);
        if (current.Metadata.ExportId != update.Existing.Metadata.ExportId ||
            current.Metadata.Generation != update.Existing.Metadata.Generation ||
            current.ObservedFingerprint != update.Existing.ObservedFingerprint ||
            !current.ModifiedPaths.SequenceEqual(update.Existing.ModifiedPaths) ||
            !current.ExtraPaths.SequenceEqual(update.Existing.ExtraPaths))
            throw new IOException("The selected export changed; inspect it again before updating.");
        bool reduction = current.Metadata.PostCount > next.PostCount ||
            HasMissingMediaPaths(current.Metadata.Files, next.Files);
        bool preserve = current.RequiresBackup || reduction || current.Metadata.AdoptedLegacy ||
            await ArchiveExportPageComparison.RequiresBackupAsync(current.Directory, current.Metadata.Files, stage, next.Files,
                [("index.html", current.Metadata.PostCount, next.PostCount)], "", token).ConfigureAwait(false);
        if (preserve && !update.ConfirmPreserveBackup)
            throw new IOException("The previous export contains changed, extra, or omitted content. Confirm keeping its backup before replacing.");
        string backupName = ".meowchan-export-backup-" + Guid.NewGuid().ToString("N");
        string backup = Path.Combine(Path.GetDirectoryName(destination)!, backupName);
        string journalPath = JournalPath(destination);
        string pending = journalPath + ".pending-" + Guid.NewGuid().ToString("N");
        token.ThrowIfCancellationRequested();
        try
        {
            await using (FileStream stream = new(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await JsonSerializer.SerializeAsync(stream, new ArchiveExportJournal(backupName, next.ExportId,
                    next.Generation, preserve, current.ObservedFingerprint), cancellationToken: token).ConfigureAwait(false);
                await stream.FlushAsync(token).ConfigureAwait(false);
                stream.Flush(true);
            }
            ArchiveExportFaults.BeforeJournalPublish?.Invoke();
            token.ThrowIfCancellationRequested();
            File.Move(pending, journalPath);
        }
        finally { if (File.Exists(pending)) File.Delete(pending); }
        // Cancellation is deliberately ignored after the journal is published.
        try
        {
            Directory.Move(destination, backup);
            ArchiveExportFaults.AfterOldRename?.Invoke();
            Directory.Move(stage, destination);
            ArchiveExportFaults.AfterNewRename?.Invoke();
            ArchiveExportInspection published = await ArchiveExportMetadataFile.InspectAsync(destination,
                next.Thread, CancellationToken.None).ConfigureAwait(false);
            if (published.Metadata.ExportId != next.ExportId || published.Metadata.Generation != next.Generation || published.RequiresBackup)
                throw new IOException("The published export failed verification.");
        }
        catch (Exception failure)
        {
            try
            {
                if (Directory.Exists(destination) && Directory.Exists(backup))
                    Directory.Move(destination, destination + ".failed-" + Guid.NewGuid().ToString("N"));
                if (!Directory.Exists(destination) && Directory.Exists(backup)) Directory.Move(backup, destination);
                if (Directory.Exists(destination)) File.Delete(journalPath);
            }
            catch (Exception recoveryFailure)
            {
                throw new IOException($"The export replacement failed and could not restore the target. " +
                    $"The fallback remains at '{backup}' (target '{destination}').", new AggregateException(failure, recoveryFailure));
            }
            if (!Directory.Exists(destination))
                throw new IOException($"The export replacement failed; retained fallback: '{backup}'.", failure);
            throw;
        }
        // The verified new target is authoritative from here. Cleanup cannot roll it back.
        string? warning = null;
        if (!preserve)
        {
            try
            {
                ArchiveExportInspection fallback = await ArchiveExportMetadataFile.InspectAsync(backup,
                    token: CancellationToken.None).ConfigureAwait(false);
                if (fallback.ObservedFingerprint == current.ObservedFingerprint && !fallback.RequiresBackup)
                {
                    ArchiveExportFaults.BeforeBackupCleanup?.Invoke();
                    Directory.Delete(backup, true);
                }
                else
                    warning = "The previous export changed during cleanup; its remaining backup was kept.";
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            { warning = "The new export is published, but its previous backup could not be completely removed: " + ex.Message; }
        }
        try { File.Delete(journalPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { warning = "The new export is published, but its recovery journal could not be removed: " + ex.Message; }
        return new ArchiveExportPublication(Directory.Exists(backup) ? backup : null, warning);
    }

    internal static bool HasMissingMediaPaths(IEnumerable<ArchiveExportFile> currentFiles, IEnumerable<ArchiveExportFile> nextFiles) =>
        HasMissingMediaPaths(currentFiles, nextFiles, out _);

    internal static bool HasMissingMediaPaths(IEnumerable<ArchiveExportFile> currentFiles, IEnumerable<ArchiveExportFile> nextFiles,
        out int lookupCount)
    {
        ArgumentNullException.ThrowIfNull(currentFiles);
        ArgumentNullException.ThrowIfNull(nextFiles);
        HashSet<string>? nextPaths = null;
        lookupCount = 0;
        foreach (ArchiveExportFile old in currentFiles)
        {
            if (!old.Path.StartsWith("media/", StringComparison.Ordinal)) continue;
            nextPaths ??= nextFiles.Select(file => file.Path).ToHashSet(StringComparer.Ordinal);
            lookupCount++;
            if (!nextPaths.Contains(old.Path)) return true;
        }
        return false;
    }
}

internal static class ArchiveExportFaults
{
    internal static Action? BeforeJournalPublish;
    internal static Action? AfterOldRename;
    internal static Action? AfterNewRename;
    internal static Action? BeforeBackupCleanup;
}
