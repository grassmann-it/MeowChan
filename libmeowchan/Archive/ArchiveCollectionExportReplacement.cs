using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace MeowChan.Archive;

internal sealed record ArchiveCollectionExportUpdate(ArchiveCollectionExportInspection Existing, bool ConfirmPreserveBackup);
internal sealed record ArchiveCollectionExportJournal(string BackupName, Guid ExportId, int Generation, bool PreserveBackup,
    string? BackupFingerprint = null);

internal static class ArchiveCollectionExportReplacement
{
    private static string JournalPath(string destination) => Path.Combine(Path.GetDirectoryName(destination)!,
        ".meowchan-collection-export-journal-" + ArchiveExportTargetLease.Key(destination) + ".json");

    /// <summary>Restores only a missing history destination backed by its exact interrupted update.</summary>
    internal static void RecoverHistory(string destination, System.Collections.Generic.IReadOnlyList<ResourceId> members, Guid exportId, int generation)
    {
        if (!Path.IsPathFullyQualified(destination) || Path.GetDirectoryName(destination) == null) return;
        if (Directory.Exists(destination) || File.Exists(destination) || !File.Exists(JournalPath(destination))) return;
        using ArchiveExportTargetLease lease = ArchiveExportTargetLease.Acquire(destination);
        if (Directory.Exists(destination) || File.Exists(destination)) return;
        string journalPath = JournalPath(destination);
        if (!File.Exists(journalPath)) return;
        FileInfo info = new(journalPath);
        if (info.LinkTarget != null || info.Length > 2048) throw new InvalidDataException("Export recovery journal is unsafe.");
        ArchiveCollectionExportJournal? journal;
        try { journal = JsonSerializer.Deserialize<ArchiveCollectionExportJournal>(File.ReadAllText(journalPath)); }
        catch (JsonException ex) { throw new InvalidDataException("Export recovery journal is invalid.", ex); }
        if (journal == null || journal.ExportId != exportId || journal.Generation != (long)generation + 1 ||
            journal.BackupFingerprint == null || journal.BackupFingerprint.Length != 64 ||
            !journal.BackupFingerprint.All(Uri.IsHexDigit) || journal.BackupName == null ||
            !journal.BackupName.StartsWith(".meowchan-collection-export-backup-", StringComparison.Ordinal) ||
            journal.BackupName.Length != ".meowchan-collection-export-backup-".Length + 32 ||
            !Guid.TryParseExact(journal.BackupName[".meowchan-collection-export-backup-".Length..], "N", out _))
            throw new InvalidDataException("Export recovery journal does not match its history entry.");
        string backup = Path.Combine(Path.GetDirectoryName(destination)!, journal.BackupName);
        ArchiveCollectionExportInspection fallback = ArchiveCollectionExportMetadataFile.InspectAsync(backup, members).GetAwaiter().GetResult();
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
        ArchiveCollectionExportJournal? journal;
        try { journal = JsonSerializer.Deserialize<ArchiveCollectionExportJournal>(File.ReadAllText(journalPath)); }
        catch (JsonException ex) { throw new InvalidDataException("Export recovery journal is invalid.", ex); }
        if (journal == null || journal.ExportId == Guid.Empty || journal.Generation < 1 ||
            journal.BackupName == null || !journal.BackupName.StartsWith(".meowchan-collection-export-backup-", StringComparison.Ordinal) ||
            journal.BackupName.Length != ".meowchan-collection-export-backup-".Length + 32 ||
            !Guid.TryParseExact(journal.BackupName[".meowchan-collection-export-backup-".Length..], "N", out _))
            throw new InvalidDataException("Export recovery journal is invalid.");
        string backup = Path.Combine(Path.GetDirectoryName(destination)!, journal.BackupName);
        ArchiveCollectionExportMetadataFile.RejectLinks(backup);
        ArchiveCollectionExportMetadataFile.RejectLinks(destination);
        if (!Directory.Exists(destination) && Directory.Exists(backup))
            Directory.Move(backup, destination);
        if (!Directory.Exists(destination)) throw new IOException("Export recovery could not find either target or fallback.");
        ArchiveCollectionExportInspection current = ArchiveCollectionExportMetadataFile.InspectAsync(destination).GetAwaiter().GetResult();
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
                    ArchiveCollectionExportInspection fallback = ArchiveCollectionExportMetadataFile.InspectAsync(backup).GetAwaiter().GetResult();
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

    internal static async Task<ArchiveExportPublication> PublishAsync(string stage, string destination, ArchiveCollectionExportUpdate update,
        ArchiveCollectionExportMetadata next, CancellationToken token)
    {
        ArchiveCollectionExportInspection current = await ArchiveCollectionExportMetadataFile.InspectAsync(destination,
            update.Existing.Metadata.Members.Select(member => member.Thread).ToArray(), token).ConfigureAwait(false);
        if (current.Metadata.ExportId != update.Existing.Metadata.ExportId ||
            current.Metadata.Generation != update.Existing.Metadata.Generation ||
            current.ObservedFingerprint != update.Existing.ObservedFingerprint ||
            !current.ModifiedPaths.SequenceEqual(update.Existing.ModifiedPaths) ||
            !current.ExtraPaths.SequenceEqual(update.Existing.ExtraPaths))
            throw new IOException("The selected export changed; inspect it again before updating.");
        bool reduction = current.Metadata.Members.Any(old => !next.Members.Any(member => member.Thread == old.Thread && member.PostCount >= old.PostCount)) || current.Metadata.Files.Any(old =>
            old.Path.StartsWith("media/", StringComparison.Ordinal) &&
            !next.Files.Any(file => file.Path == old.Path));
        bool preserve = current.RequiresBackup || reduction ||
            await LosesPageMediaLinkAsync(current, stage, token).ConfigureAwait(false);
        if (preserve && !update.ConfirmPreserveBackup)
            throw new IOException("The previous export contains changed, extra, or omitted content. Confirm keeping its backup before replacing.");
        string backupName = ".meowchan-collection-export-backup-" + Guid.NewGuid().ToString("N");
        string backup = Path.Combine(Path.GetDirectoryName(destination)!, backupName);
        string journalPath = JournalPath(destination);
        string pending = journalPath + ".pending-" + Guid.NewGuid().ToString("N");
        token.ThrowIfCancellationRequested();
        try
        {
            await using (FileStream stream = new(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await JsonSerializer.SerializeAsync(stream, new ArchiveCollectionExportJournal(backupName, next.ExportId,
                    next.Generation, preserve, current.ObservedFingerprint), cancellationToken: token).ConfigureAwait(false);
                await stream.FlushAsync(token).ConfigureAwait(false);
                stream.Flush(true);
            }
            ArchiveCollectionExportFaults.BeforeJournalPublish?.Invoke();
            token.ThrowIfCancellationRequested();
            File.Move(pending, journalPath);
        }
        finally { if (File.Exists(pending)) File.Delete(pending); }
        // Cancellation is deliberately ignored after the journal is published.
        try
        {
            Directory.Move(destination, backup);
            ArchiveCollectionExportFaults.AfterOldRename?.Invoke();
            Directory.Move(stage, destination);
            ArchiveCollectionExportFaults.AfterNewRename?.Invoke();
            ArchiveCollectionExportInspection published = await ArchiveCollectionExportMetadataFile.InspectAsync(destination,
                next.Members.Select(member => member.Thread).ToArray(), CancellationToken.None).ConfigureAwait(false);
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
                ArchiveCollectionExportInspection fallback = await ArchiveCollectionExportMetadataFile.InspectAsync(backup,
                    token: CancellationToken.None).ConfigureAwait(false);
                if (fallback.ObservedFingerprint == current.ObservedFingerprint && !fallback.RequiresBackup)
                {
                    ArchiveCollectionExportFaults.BeforeBackupCleanup?.Invoke();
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

    // Receipts list media collection-wide. Compare links within each rendered
    // post (or media-only gallery), including repeated links to one deduplicated file.
    private static readonly Regex PageArticle = new(
        @"^<article id=""(?<id>p-[0-9a-f]*|saved-media)""",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex PageMediaLink = new(
        @"<a class=""(?:thumb|name)"" href=""\.\./(?<path>media/[0-9a-f]{64}\.[a-z0-9]+)""",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static async Task<bool> LosesPageMediaLinkAsync(ArchiveCollectionExportInspection current, string stage,
        CancellationToken token)
    {
        var oldMedia = current.Metadata.Files.Where(file => file.Path.StartsWith("media/", StringComparison.Ordinal))
            .Select(file => file.Path).ToHashSet(StringComparer.Ordinal);
        if (oldMedia.Count == 0) return false;
        foreach (ArchiveCollectionMember member in current.Metadata.Members)
        {
            var before = await ReadLinksAsync(current.Directory, member.PagePath).ConfigureAwait(false);
            if (before.Count == 0) continue;
            var after = await ReadLinksAsync(stage, member.PagePath).ConfigureAwait(false);
            if (before.Any(link => after.GetValueOrDefault(link.Key) < link.Value)) return true;
        }
        return false;

        async Task<Dictionary<(string Article, string Media), int>> ReadLinksAsync(string root, string page)
        {
            string path = Path.Combine(root, page);
            ArchiveCollectionExportMetadataFile.RejectLinks(path);
            using StreamReader reader = File.OpenText(path);
            var links = new Dictionary<(string Article, string Media), int>();
            string? article = null;
            while (await reader.ReadLineAsync(token).ConfigureAwait(false) is { } line)
            {
                if (line.StartsWith("<article ", StringComparison.Ordinal))
                {
                    Match start = PageArticle.Match(line);
                    article = start.Success ? start.Groups["id"].Value : null;
                }
                if (article != null)
                    foreach (Match match in PageMediaLink.Matches(line))
                    {
                        string media = match.Groups["path"].Value;
                        if (!oldMedia.Contains(media)) continue;
                        var key = (article, media);
                        links[key] = links.GetValueOrDefault(key) + 1;
                    }
                if (line.EndsWith("</article>", StringComparison.Ordinal)) article = null;
            }
            return links;
        }
    }
}


internal static class ArchiveCollectionExportFaults
{
    internal static Action? BeforeJournalPublish;
    internal static Action? AfterOldRename;
    internal static Action? AfterNewRename;
    internal static Action? BeforeBackupCleanup;
}
