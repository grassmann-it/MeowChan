using System.Security.Cryptography;
using System.Text;
using MeowChan.Archive;
using MeowChan.Downloader;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Rules;
using MeowChan.Storage;
using MeowChan.Tests.Tags;
using MeowChan.Tests.GoalFixtures;

namespace MeowChan.Tests;

public sealed class ArchiveHtmlExportTests
{
    private static readonly ResourceId Id = new("4chan", "g", "123");
    private static readonly byte[] Bytes = [1, 4, 9, 16];
    private static readonly string Md5 = Convert.ToBase64String(MD5.HashData(Bytes));

    [Fact]
    public async Task ExportIsIndependentAndInertWithMatchingMediaLocalQuotesAndVisibleOmissions()
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(directory.Path, lease);
        string media = await SaveAsync(directory.Path);
        await catalog.CaptureAsync(Snapshot(media));
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(directory.Path);
        string destination = Path.Combine(directory.Path, "export");
        ArchiveHtmlExportResult result = await ArchiveHtmlExporter.ExportAsync(reader, Id, destination);
        Assert.Equal(2, result.PostCount);
        Assert.Equal(1, result.FileCount);
        Assert.Collection(result.Omissions, issue => Assert.Equal(ArchiveExportOmissionReason.Unavailable, issue.Reason),
            issue => Assert.Equal(ArchiveExportOmissionReason.DifferentVersion, issue.Reason));
        string moved = Path.Combine(directory.Path, "moved folder");
        Directory.Move(destination, moved);
        Directory.Delete(media, true);
        string html = await File.ReadAllTextAsync(Path.Combine(moved, "index.html"));
        Assert.Contains("href=\"#p-313234\"", html);
        Assert.Contains("Post not captured", html);
        Assert.Contains("Other thread, outside this export", html);
        Assert.Contains("External reference", html);
        Assert.Contains("&lt;img src=x onerror=alert(1)&gt;", html);
        Assert.DoesNotContain("<script", html);
        Assert.DoesNotContain("secret-script", html);
        Assert.DoesNotContain(directory.Path, html);
        // The only address in the page is the fixed credit link of the About dialog, never captured content.
        Assert.Equal(1, html.Split("https://").Length - 1);
        Assert.Contains("<a href=\"https://grassmann-it.de\" rel=\"noopener noreferrer\">grassmann-it.de</a>", html);
        Assert.Contains("Content-Security-Policy", html);
        Assert.Contains("Removed at source", html);
        Assert.Contains("<article id=\"p-313233\" class=\"op\">", html); // The thread-number post is the OP.
        Assert.Contains("<article id=\"p-313234\">", html);
        Assert.Equal(Bytes, await File.ReadAllBytesAsync(Assert.Single(Directory.GetFiles(Path.Combine(moved, "media")))));
        Assert.True(File.Exists(Path.Combine(moved, "style.css")));
        Assert.Empty(Directory.GetDirectories(directory.Path, ".meowchan-export-*"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HtmlExportOmitsPersonDetailsForAnExportedOriginal(bool collection)
    {
        await using NativeTransferArchiveFixture fixture = await NativeTransferArchiveFixture.CreateAsync();
        using TempDirectory output = new();
        string destination = Path.Combine(output.Path, "export");
        MediaPersonTransferFixture.Assign(fixture);

        await using ArchiveReader reader = await ArchiveReader.OpenAsync(fixture.ProfilePath);
        if (collection)
            await ArchiveCollectionHtmlExporter.ExportAsync(reader, [fixture.ThreadId], destination);
        else
            await ArchiveHtmlExporter.ExportAsync(reader, fixture.ThreadId, destination);

        bool copiedAssignedOriginal = false;
        foreach (string file in Directory.GetFiles(destination, "*", SearchOption.AllDirectories))
        {
            byte[] content = await File.ReadAllBytesAsync(file);
            copiedAssignedOriginal |= content.AsSpan().SequenceEqual(fixture.StrictBytes.Span);
            MediaPersonTransferFixture.AssertNoPersonDetails(Path.GetRelativePath(destination, file));
            MediaPersonTransferFixture.AssertNoPersonDetails(Encoding.UTF8.GetString(content));
        }
        Assert.True(copiedAssignedOriginal);
    }

    [Fact]
    public async Task ParkedArchiveOriginalIsOmittedEvenWhenAnIdenticalFileOccupiesItsOldName()
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        string directory = await SaveAsync(temp.Path);
        await catalog.CaptureAsync(Snapshot(directory));
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);
        var before = await reader.OpenMediaManifestAsync(directory);
        var asset = Assert.Single(before.GetPage());
        var reservation = LegacyTrashMediaAccessTests.Reserve(lease, asset.Path, Bytes, LegacyTrashPhase.Parked);
        string stage = Path.Combine(temp.Path, "held-original");
        File.Move(asset.Path, stage);
        await File.WriteAllBytesAsync(asset.Path, Bytes);

        var parked = await ArchiveHtmlExporter.ExportAsync(reader, Id, Path.Combine(temp.Path, "parked-export"));
        Assert.Equal(0, parked.FileCount);
        Assert.Contains(parked.Omissions, omission => omission.Reason == ArchiveExportOmissionReason.Unavailable);
        await Assert.ThrowsAsync<LegacyTrashMediaUnavailableException>(() => before.OpenVerifiedReadAsync(asset.AssetId));

        File.Delete(asset.Path);
        File.Move(stage, asset.Path);
        new LegacyTrashStore(lease).Remove(reservation);
        var restored = await ArchiveHtmlExporter.ExportAsync(reader, Id, Path.Combine(temp.Path, "restored-export"));
        Assert.Equal(1, restored.FileCount);
    }

    [Fact]
    public async Task PreservedRulesAndTextOnlyChoiceExplainIntentWithoutReevaluation()
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(directory.Path, lease);
        string media = await SaveAsync(directory.Path);
        await catalog.CaptureAsync(Snapshot(media));
        MediaRuleStore rules = new(directory.Path, lease);
        await rules.LoadAsync();
        await rules.SaveAsync(new[] { new MediaRule(MediaRuleScope.Global, types: new MediaTypeSelection(MediaTypeSelectionMode.Selected)) });
        await catalog.GetOrCreateDecisionAsync(new CandidateMetadata(new CandidateKey(Id, "456"),
            new Uri("https://stub.test/456.bin"), Path.Combine(media, "456.bin"), Bytes.Length, Md5, extension: ".bin"), rules);
        await rules.SaveAsync(Array.Empty<MediaRule>());
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(directory.Path);
        ArchiveHtmlExportResult excluded = await ArchiveHtmlExporter.ExportAsync(reader, Id, Path.Combine(directory.Path, "excluded"));
        Assert.Equal(0, excluded.FileCount);
        Assert.Equal(2, excluded.Omissions.Count(issue => issue.Reason == ArchiveExportOmissionReason.ExcludedByRule));
        ArchiveHtmlExportResult text = await ArchiveHtmlExporter.ExportAsync(reader, Id, Path.Combine(directory.Path, "text"), new(false));
        Assert.All(text.Omissions, issue => Assert.Equal(ArchiveExportOmissionReason.MediaNotIncluded, issue.Reason));
        Assert.Equal(0, text.FileCount);
    }

    [Fact]
    public async Task CorruptSavedBytesAreOmittedWithoutRepairOrFalseMediaLink()
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(directory.Path, lease);
        string media = await SaveAsync(directory.Path);
        await catalog.CaptureAsync(Snapshot(media));
        string file = Path.Combine(media, "456.bin");
        await File.WriteAllBytesAsync(file, new byte[] { 0, 0, 0, 0 });
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(directory.Path);
        ArchiveHtmlExportResult result = await ArchiveHtmlExporter.ExportAsync(reader, Id, Path.Combine(directory.Path, "export"));
        Assert.Equal(0, result.FileCount);
        Assert.Contains(result.Omissions, issue => issue.Reason == ArchiveExportOmissionReason.VerificationFailed);
        Assert.DoesNotContain("href=\"media/", await File.ReadAllTextAsync(result.IndexPath));
        Assert.Equal(new byte[] { 0, 0, 0, 0 }, await File.ReadAllBytesAsync(file));
    }

    [Fact]
    public async Task CancellationAfterStagingAndPublicationCollisionLeaveExistingExportsIntact()
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(directory.Path, lease);
        await catalog.CaptureAsync(Snapshot(directory.Path));
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(directory.Path);
        string existing = Path.Combine(directory.Path, "existing");
        Directory.CreateDirectory(existing);
        await File.WriteAllTextAsync(Path.Combine(existing, "index.html"), "KEEP");
        await Assert.ThrowsAsync<IOException>(() => ArchiveHtmlExporter.ExportAsync(reader, Id, existing));
        using CancellationTokenSource cancellation = new();
        string cancelled = Path.Combine(directory.Path, "cancelled");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ArchiveHtmlExporter.ExportAsync(reader, Id, cancelled,
            progress: new InlineProgress(_ => cancellation.Cancel()), cancellationToken: cancellation.Token));
        Assert.False(Directory.Exists(cancelled));
        Assert.Empty(Directory.GetDirectories(directory.Path, ".meowchan-export-*"));
        string collision = Path.Combine(directory.Path, "collision");
        await Assert.ThrowsAsync<IOException>(() => ArchiveHtmlExporter.ExportAsync(reader, Id, collision,
            progress: new InlineProgress(_ => { Directory.CreateDirectory(collision); File.WriteAllText(Path.Combine(collision, "index.html"), "KEEP2"); })));
        Assert.Equal("KEEP", await File.ReadAllTextAsync(Path.Combine(existing, "index.html")));
        Assert.Equal("KEEP2", await File.ReadAllTextAsync(Path.Combine(collision, "index.html")));
        Assert.Empty(Directory.GetDirectories(directory.Path, ".meowchan-export-*"));
    }

    [Fact]
    public async Task MediaOnlyThreadExportsCurrentGalleryWithoutInventingPosts()
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(directory.Path, lease);
        string media = await SaveAsync(directory.Path);
        await catalog.RegisterThreadAsync(new ArchiveThreadRegistration(Id, "https://boards.4chan.org/g/thread/123", "Media only", media, false));
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(directory.Path);
        ArchiveHtmlExportResult result = await ArchiveHtmlExporter.ExportAsync(reader, Id, Path.Combine(directory.Path, "gallery"));
        Assert.Equal(0, result.PostCount);
        Assert.Equal(1, result.FileCount);
        Assert.Contains("No post text was captured", await File.ReadAllTextAsync(result.IndexPath));
    }

    [Fact]
    public async Task ExportUsesMatchingRetainedRevisionAndImmutableCaptureDespiteLaterChanges()
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(directory.Path, lease);
        string media = await SaveAsync(directory.Path);
        await catalog.CaptureAsync(Snapshot(media));
        await SaveAsync(directory.Path, new byte[] { 8, 8, 8, 8 });
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(directory.Path);
        bool changed = false;
        ArchiveHtmlExportResult result = await ArchiveHtmlExporter.ExportAsync(reader, Id, Path.Combine(directory.Path, "revision"),
            progress: new InlineProgress(_ =>
            {
                if (changed) return;
                changed = true;
                catalog.CaptureAsync(Snapshot(media) with { Posts = new[] { new CapturedPost("125", 2, PostFieldPresence.All, Html: "new capture") } })
                    .GetAwaiter().GetResult();
            }));
        Assert.Equal(2, result.PostCount);
        Assert.Equal(3, (await reader.ReadThreadAsync(Id))!.PostCount);
        Assert.Equal(Bytes, await File.ReadAllBytesAsync(Assert.Single(Directory.GetFiles(Path.Combine(result.Directory, "media")))));
        Assert.DoesNotContain("new capture", await File.ReadAllTextAsync(result.IndexPath));
    }

    [Fact]
    public async Task OutputWriteFailureRemovesStagingAndNeverPublishesSuccess()
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(directory.Path, lease);
        await catalog.CaptureAsync(Snapshot(directory.Path));
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(directory.Path);
        string output = Path.Combine(directory.Path, "failed");
        Exception? failure = await Record.ExceptionAsync(() => ArchiveHtmlExporter.ExportAsync(reader, Id, output,
            progress: new InlineProgress(_ =>
            {
                string stage = Assert.Single(Directory.GetDirectories(directory.Path, ".meowchan-export-*"));
                Directory.CreateDirectory(Path.Combine(stage, "index.html"));
            })));
        Assert.True(failure is IOException or UnauthorizedAccessException, failure?.ToString());
        Assert.False(Directory.Exists(output));
        Assert.Empty(Directory.GetDirectories(directory.Path, ".meowchan-export-*"));
    }

    [Fact]
    public async Task ExportPreservesFullObservedTextBeyondTheReaderDisplayLimit()
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(directory.Path, lease);
        string body = new string('λ', 70_000) + " full-tail-marker";
        await catalog.CaptureAsync(Snapshot(directory.Path) with { Posts = new[] { new CapturedPost("123", 0, PostFieldPresence.All, Html: body) } });
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(directory.Path);
        ArchiveHtmlExportResult result = await ArchiveHtmlExporter.ExportAsync(reader, Id, Path.Combine(directory.Path, "long"), new(false));
        Assert.Contains(body, System.Net.WebUtility.HtmlDecode(await File.ReadAllTextAsync(result.IndexPath)));
    }

    [Fact]
    public async Task ExportMarkerHistoryAndExplicitUpdateSurviveRestart()
    {
        using TempDirectory directory = new();
        string profile = Path.Combine(directory.Path, "profile");
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        string media = await SaveAsync(profile);
        await catalog.CaptureAsync(Snapshot(media));
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);
        string destination = Path.Combine(directory.Path, "meowchan-test");
        ArchiveHtmlExportResult first = await ArchiveHtmlExporter.ExportAsync(reader, Id, destination, new(false));
        Assert.Equal(1, first.Metadata!.Generation);
        Assert.True(File.Exists(Path.Combine(destination, ArchiveExportMetadataFile.Name)));
        ExportHistoryStore history = new(profile, lease);
        Assert.True((await history.RecordPublishedAsync(first)).HistoryRecorded);
        ExportHistoryStore reopened = new(profile, lease);
        Assert.Single(await reopened.ListVerifiedAsync(Id));
        await catalog.CaptureAsync(Snapshot(media) with { Posts = new[] { new CapturedPost("125", 2, PostFieldPresence.All, Html: "later") } });
        ArchiveHtmlExportResult next = await ArchiveHtmlExporter.UpdateAsync(reader, Id, destination,
            first.Metadata.ExportId, first.Metadata.Generation);
        Assert.Equal(2, next.Metadata!.Generation);
        Assert.Equal(first.Metadata.ExportId, next.Metadata.ExportId);
        Assert.False(next.Metadata.Options.IncludeMedia);
        Assert.Equal(0, next.FileCount);
        Assert.Contains("later", await File.ReadAllTextAsync(next.IndexPath));
        Assert.Null(next.BackupDirectory);
        await Assert.ThrowsAsync<IOException>(() => ArchiveHtmlExporter.UpdateAsync(reader, Id, destination,
            first.Metadata.ExportId, first.Metadata.Generation));
    }

    [Fact]
    public async Task ModifiedExportRequiresExplicitBackupAndMaliciousInventoryCannotEscape()
    {
        using TempDirectory directory = new();
        string profile = Path.Combine(directory.Path, "profile");
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        await catalog.CaptureAsync(Snapshot(profile));
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);
        string destination = Path.Combine(directory.Path, "meowchan-test");
        ArchiveHtmlExportResult first = await ArchiveHtmlExporter.ExportAsync(reader, Id, destination, new(false));
        await File.AppendAllTextAsync(first.IndexPath, "USER EDIT");
        await File.WriteAllTextAsync(Path.Combine(destination, "notes.txt"), "KEEP");
        ArchiveExportInspection inspection = await ArchiveHtmlExporter.InspectAsync(destination, Id);
        Assert.True(inspection.RequiresBackup);
        await Assert.ThrowsAsync<IOException>(() => ArchiveHtmlExporter.UpdateAsync(reader, Id, destination,
            first.Metadata!.ExportId, 1, new(false)));
        Assert.Contains("USER EDIT", await File.ReadAllTextAsync(first.IndexPath));
        ArchiveHtmlExportResult updated = await ArchiveHtmlExporter.UpdateAsync(reader, Id, destination,
            first.Metadata!.ExportId, 1, new(false), confirmPreserveBackup: true);
        Assert.NotNull(updated.BackupDirectory);
        Assert.Equal("KEEP", await File.ReadAllTextAsync(Path.Combine(updated.BackupDirectory!, "notes.txt")));
        string marker = Path.Combine(destination, ArchiveExportMetadataFile.Name);
        string json = await File.ReadAllTextAsync(marker);
        await File.WriteAllTextAsync(marker, json.Replace("index.html", "../outside", StringComparison.Ordinal));
        await Assert.ThrowsAsync<InvalidDataException>(() => ArchiveHtmlExporter.InspectAsync(destination, Id));
    }

    [Fact]
    public async Task RenameFaultRollsBackOriginalExport()
    {
        using TempDirectory directory = new();
        string profile = Path.Combine(directory.Path, "profile");
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        await catalog.CaptureAsync(Snapshot(profile));
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);
        string destination = Path.Combine(directory.Path, "meowchan-test");
        ArchiveHtmlExportResult first = await ArchiveHtmlExporter.ExportAsync(reader, Id, destination, new(false));
        string oldHtml = await File.ReadAllTextAsync(first.IndexPath);
        ArchiveExportFaults.AfterOldRename = () => throw new IOException("injected first rename failure");
        try
        {
            await Assert.ThrowsAsync<IOException>(() => ArchiveHtmlExporter.UpdateAsync(reader, Id, destination,
                first.Metadata!.ExportId, 1, new(false)));
        }
        finally { ArchiveExportFaults.AfterOldRename = null; }
        Assert.Equal(oldHtml, await File.ReadAllTextAsync(first.IndexPath));
        Assert.Equal(1, (await ArchiveHtmlExporter.InspectAsync(destination, Id)).Metadata.Generation);
    }

    [Fact]
    public async Task RestartRecoveryRestoresTargetAfterFirstRename()
    {
        using TempDirectory directory = new();
        string profile = Path.Combine(directory.Path, "profile");
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        await catalog.CaptureAsync(Snapshot(profile));
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);
        string destination = Path.Combine(directory.Path, "meowchan-test");
        ArchiveHtmlExportResult first = await ArchiveHtmlExporter.ExportAsync(reader, Id, destination, new(false));
        string backupName = ".meowchan-export-backup-" + Guid.NewGuid().ToString("N");
        string backup = Path.Combine(directory.Path, backupName);
        string journal = Path.Combine(directory.Path, ".meowchan-export-journal-" +
            ArchiveExportTargetLease.Key(destination) + ".json");
        await File.WriteAllTextAsync(journal, System.Text.Json.JsonSerializer.Serialize(
            new ArchiveExportJournal(backupName, first.Metadata!.ExportId, 2, false)));
        Directory.Move(destination, backup);
        ArchiveHtmlExportResult updated = await ArchiveHtmlExporter.UpdateAsync(reader, Id, destination,
            first.Metadata.ExportId, first.Metadata.Generation, new(false));
        Assert.Equal(2, updated.Metadata!.Generation);
        Assert.False(File.Exists(journal));
        Assert.False(Directory.Exists(backup));
    }

    [Fact]
    public async Task PublishedRenameFaultRollsBackAndRetainsOldContent()
    {
        using TempDirectory directory = new();
        string profile = Path.Combine(directory.Path, "profile");
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        await catalog.CaptureAsync(Snapshot(profile));
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);
        string destination = Path.Combine(directory.Path, "meowchan-test");
        ArchiveHtmlExportResult first = await ArchiveHtmlExporter.ExportAsync(reader, Id, destination, new(false));
        ArchiveExportFaults.AfterNewRename = () => throw new IOException("injected second rename failure");
        try
        {
            await Assert.ThrowsAsync<IOException>(() => ArchiveHtmlExporter.UpdateAsync(reader, Id, destination,
                first.Metadata!.ExportId, 1, new(false)));
        }
        finally { ArchiveExportFaults.AfterNewRename = null; }
        Assert.Equal(1, (await ArchiveHtmlExporter.InspectAsync(destination, Id)).Metadata.Generation);
    }

    [Fact]
    public async Task IndexCommitFailureDoesNotReclassifyPublishedFilesAsFailure()
    {
        using TempDirectory directory = new();
        string profile = Path.Combine(directory.Path, "profile");
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        await catalog.CaptureAsync(Snapshot(profile));
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);
        ArchiveHtmlExportResult export = await ArchiveHtmlExporter.ExportAsync(reader, Id,
            Path.Combine(directory.Path, "meowchan-test"));
        await File.WriteAllTextAsync(Path.Combine(profile, "export-history.json"), "not json");
        ArchiveExportOperationResult recorded = await new ExportHistoryStore(profile, lease).RecordPublishedAsync(export);
        Assert.False(recorded.HistoryRecorded);
        Assert.NotNull(recorded.HistoryError);
        Assert.True(File.Exists(export.IndexPath));
        Assert.Equal(export.Metadata!.ExportId, (await ArchiveHtmlExporter.InspectAsync(export.Directory, Id)).Metadata.ExportId);
    }

    [Fact]
    public async Task LegacyHintNeedsExplicitAssociationAndPreservesOldFolderOnUpdate()
    {
        using TempDirectory directory = new();
        string profile = Path.Combine(directory.Path, "profile");
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        await catalog.CaptureAsync(Snapshot(profile));
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);
        string legacy = Path.Combine(directory.Path, "ochan-20260101-123");
        Directory.CreateDirectory(legacy);
        await File.WriteAllTextAsync(Path.Combine(legacy, "index.html"),
            "<!doctype html><html><body><p>4chan /g/ 123</p><p>old text</p></body></html>");
        Assert.Single(ArchiveExportLegacy.FindCandidates(directory.Path, Id));
        await Assert.ThrowsAsync<InvalidDataException>(() => ArchiveHtmlExporter.InspectAsync(legacy, Id));
        ArchiveExportInspection adopted = await ArchiveExportLegacy.AssociateAsync(reader, Id, legacy);
        Assert.True(adopted.Metadata.AdoptedLegacy);
        Assert.False(adopted.Metadata.Options.IncludeMedia);
        Assert.Null(adopted.Metadata.LastCapturedAt);
        Assert.Null(adopted.Metadata.CaptureRevision);
        Assert.Null(adopted.Metadata.PostCount);
        await Assert.ThrowsAsync<IOException>(() => ArchiveHtmlExporter.UpdateAsync(reader, Id, legacy,
            adopted.Metadata.ExportId, 1, new(false)));
        // Previously adopted markers wrote true without a historical media selection.
        await File.WriteAllTextAsync(Path.Combine(legacy, ArchiveExportMetadataFile.Name),
            System.Text.Json.JsonSerializer.Serialize(adopted.Metadata with { Options = new(true) }));
        ArchiveHtmlExportResult updated = await ArchiveHtmlExporter.UpdateAsync(reader, Id, legacy,
            adopted.Metadata.ExportId, 1, confirmPreserveBackup: true);
        Assert.False(updated.Metadata!.Options.IncludeMedia);
        Assert.Contains("old text", await File.ReadAllTextAsync(Path.Combine(updated.BackupDirectory!, "index.html")));
    }

    [Fact]
    public async Task LessCompleteReplacementKeepsOldMediaAsBackup()
    {
        using TempDirectory directory = new();
        string profile = Path.Combine(directory.Path, "profile");
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        string media = await SaveAsync(directory.Path);
        await catalog.CaptureAsync(Snapshot(media));
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);
        string destination = Path.Combine(directory.Path, "meowchan-test");
        ArchiveHtmlExportResult first = await ArchiveHtmlExporter.ExportAsync(reader, Id, destination);
        Directory.Delete(media, true);
        ArchiveHtmlExportResult less = await ArchiveHtmlExporter.UpdateAsync(reader, Id, destination,
            first.Metadata!.ExportId, 1, confirmPreserveBackup: true);
        Assert.Equal(0, less.FileCount);
        Assert.NotNull(less.BackupDirectory);
        Assert.Single(Directory.GetFiles(Path.Combine(less.BackupDirectory!, "media")));
    }

    [Fact]
    public void HasMissingMediaPathsEvaluatesMediaInventoriesByOrdinalPath()
    {
        static ArchiveExportFile Entry(string path) => new(path, 1, "0");

        CountingEnumerable<ArchiveExportFile> emptyNext = new(Array.Empty<ArchiveExportFile>());
        Assert.False(ArchiveExportReplacement.HasMissingMediaPaths(Array.Empty<ArchiveExportFile>(), emptyNext, out int emptyLookups));
        Assert.Equal(0, emptyNext.Enumerated);
        Assert.Equal(0, emptyLookups);

        CountingEnumerable<ArchiveExportFile> populatedNext = new([Entry("media/a.png")]);
        Assert.False(ArchiveExportReplacement.HasMissingMediaPaths(Array.Empty<ArchiveExportFile>(), populatedNext, out int emptyOldLookups));
        Assert.Equal(0, populatedNext.Enumerated);
        Assert.Equal(0, emptyOldLookups);

        Assert.True(ArchiveExportReplacement.HasMissingMediaPaths([Entry("media/a.png")], Array.Empty<ArchiveExportFile>(), out int missingFromEmptyLookups));
        Assert.Equal(1, missingFromEmptyLookups);

        ArchiveExportFile[] identical = [Entry("index.html"), Entry("media/a.png"), Entry("media/b.webm")];
        Assert.False(ArchiveExportReplacement.HasMissingMediaPaths(identical, identical, out int identicalLookups));
        Assert.Equal(2, identicalLookups);

        Assert.False(ArchiveExportReplacement.HasMissingMediaPaths(
            [Entry("media/a.png"), Entry("media/b.webm"), Entry("index.html")],
            [Entry("style.css"), Entry("media/b.webm"), Entry("media/a.png")],
            out int reorderedLookups));
        Assert.Equal(2, reorderedLookups);

        CountingEnumerable<ArchiveExportFile> incompleteCurrent = new([Entry("media/a.png"), Entry("media/b.webm"), Entry("media/c.jpg")]);
        CountingEnumerable<ArchiveExportFile> incompleteNext = new([Entry("media/a.png"), Entry("media/c.jpg")]);
        Assert.True(ArchiveExportReplacement.HasMissingMediaPaths(incompleteCurrent, incompleteNext, out int incompleteLookups));
        Assert.Equal(2, incompleteCurrent.Enumerated);
        Assert.Equal(2, incompleteNext.Enumerated);
        Assert.Equal(2, incompleteLookups);

        Assert.True(ArchiveExportReplacement.HasMissingMediaPaths([Entry("media/a.png")], [Entry("media/A.png")], out int caseLookups));
        Assert.Equal(1, caseLookups);
        Assert.True(ArchiveExportReplacement.HasMissingMediaPaths([Entry("media/a.png")], [Entry("MEDIA/a.png")], out int prefixCaseLookups));
        Assert.Equal(1, prefixCaseLookups);

        CountingEnumerable<ArchiveExportFile> nonMediaNext = new([Entry("index.html")]);
        Assert.False(ArchiveExportReplacement.HasMissingMediaPaths(
            [Entry("index.html"), Entry("style.css"), Entry("threads/1.html")],
            nonMediaNext,
            out int nonMediaLookups));
        Assert.Equal(0, nonMediaNext.Enumerated);
        Assert.Equal(0, nonMediaLookups);

        Assert.False(ArchiveExportReplacement.HasMissingMediaPaths(
            [Entry("index.html"), Entry("style.css"), Entry("media/a.png")],
            [Entry("index.html"), Entry("media/a.png")],
            out int mixedNonMediaLookups));
        Assert.Equal(1, mixedNonMediaLookups);
    }

    [Theory]
    [InlineData(1_000)]
    [InlineData(10_000)]
    public void HasMissingMediaPathsUsesLinearPassInsteadOfQuadraticScan(int count)
    {
        ArchiveExportFile[] current = Enumerable.Range(0, count)
            .Select(index => new ArchiveExportFile($"media/{index:D5}.bin", 1, "0"))
            .ToArray();
        ArchiveExportFile[] next = Enumerable.Range(0, count)
            .Select(index => new ArchiveExportFile($"media/{index:D5}.bin", 1, "0"))
            .ToArray();

        long referenceComparisons = 0;
        bool referenceMissing = current.Any(old =>
            old.Path.StartsWith("media/", StringComparison.Ordinal) &&
            !next.Any(file =>
            {
                referenceComparisons++;
                return string.Equals(file.Path, old.Path, StringComparison.Ordinal);
            }));

        CountingEnumerable<ArchiveExportFile> countedCurrent = new(current);
        CountingEnumerable<ArchiveExportFile> countedNext = new(next);
        bool helperMissing = ArchiveExportReplacement.HasMissingMediaPaths(countedCurrent, countedNext, out int lookupCount);

        Assert.False(referenceMissing);
        Assert.Equal(referenceMissing, helperMissing);
        Assert.Equal((long)count * (count + 1) / 2, referenceComparisons);
        Assert.Equal(count, countedCurrent.Enumerated);
        Assert.Equal(count, countedNext.Enumerated);
        Assert.Equal(count, lookupCount);

        ArchiveExportFile[] missingFirstNext = next[1..];
        bool referenceMissingFirst = current.Any(old =>
            old.Path.StartsWith("media/", StringComparison.Ordinal) &&
            !missingFirstNext.Any(file => file.Path == old.Path));
        CountingEnumerable<ArchiveExportFile> countedMissingCurrent = new(current);
        CountingEnumerable<ArchiveExportFile> countedMissingNext = new(missingFirstNext);
        bool helperMissingFirst = ArchiveExportReplacement.HasMissingMediaPaths(countedMissingCurrent, countedMissingNext, out int missingLookups);

        Assert.True(referenceMissingFirst);
        Assert.Equal(referenceMissingFirst, helperMissingFirst);
        Assert.Equal(1, countedMissingCurrent.Enumerated);
        Assert.Equal(count - 1, countedMissingNext.Enumerated);
        Assert.Equal(1, missingLookups);

        ArchiveExportFile[] nonMediaCurrent = Enumerable.Range(0, count)
            .Select(index => new ArchiveExportFile($"pages/{index:D5}.html", 1, "0"))
            .ToArray();
        bool referenceNonMedia = nonMediaCurrent.Any(old =>
            old.Path.StartsWith("media/", StringComparison.Ordinal) &&
            !next.Any(file => file.Path == old.Path));
        CountingEnumerable<ArchiveExportFile> countedNonMediaCurrent = new(nonMediaCurrent);
        CountingEnumerable<ArchiveExportFile> countedUnusedNext = new(next);
        bool helperNonMedia = ArchiveExportReplacement.HasMissingMediaPaths(countedNonMediaCurrent, countedUnusedNext, out int nonMediaLookups);

        Assert.False(referenceNonMedia);
        Assert.Equal(referenceNonMedia, helperNonMedia);
        Assert.Equal(count, countedNonMediaCurrent.Enumerated);
        Assert.Equal(0, countedUnusedNext.Enumerated);
        Assert.Equal(0, nonMediaLookups);
    }

    private sealed class CountingEnumerable<T>(IEnumerable<T> items) : IEnumerable<T>
    {
        public int Enumerated { get; private set; }

        public IEnumerator<T> GetEnumerator()
        {
            foreach (T item in items)
            {
                Enumerated++;
                yield return item;
            }
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public async Task ReplacementKeepsBackupWhenOnePostLosesItsLinkToTheSameImage()
    {
        using TempDirectory directory = new();
        string profile = Path.Combine(directory.Path, "profile");
        string media = Path.Combine(directory.Path, "originals");
        byte[] png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");
        await LocalMediaTagResolverTests.WriteLegacyManifestAsync(media, ("first.png", "one", png), ("second.png", "two", png));
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        string firstPost = Id.Thread!, secondPost = "124";
        await catalog.CapturePreservingRevisionsAsync(Snapshot(media) with
        {
            Posts =
            [
                new(firstPost, 0, PostFieldPresence.Attachments, Attachments: [new(0, "one", ExpectedSize: png.Length)]),
                new(secondPost, 1, PostFieldPresence.Attachments, Attachments: [new(0, "two", ExpectedSize: png.Length)])
            ]
        });
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);
        string destination = Path.Combine(directory.Path, "export");
        ArchiveHtmlExportResult initial = await ArchiveHtmlExporter.ExportAsync(reader, Id, destination);
        Assert.Equal(2, initial.PostCount);
        Assert.Equal(1, initial.FileCount);
        ArchiveHtmlExportResult unchanged = await ArchiveHtmlExporter.UpdateAsync(reader, Id, destination,
            initial.Metadata!.ExportId, initial.Metadata.Generation);
        Assert.Null(unchanged.BackupDirectory);
        ArchiveExportInspection before = await ArchiveHtmlExporter.InspectAsync(destination, Id);
        byte[] oldPage = await File.ReadAllBytesAsync(initial.IndexPath);
        string oldHtml = await File.ReadAllTextAsync(initial.IndexPath);
        string link = "<a class=\"thumb\" href=\"media/" + Convert.ToHexString(SHA256.HashData(png)).ToLowerInvariant() + ".png\"";
        Assert.Contains(link, Article(oldHtml, firstPost));
        Assert.Contains(link, Article(oldHtml, secondPost));

        MediaRuleStore rules = new(profile, lease);
        await rules.LoadAsync();
        await rules.SaveAsync([new MediaRule(MediaRuleScope.Global, types: new MediaTypeSelection(MediaTypeSelectionMode.Selected))]);
        await catalog.GetOrCreateDecisionAsync(new CandidateMetadata(new CandidateKey(Id, "one"),
            new Uri("https://offline.invalid/first.png"), Path.Combine(media, "first.png"), png.Length, extension: ".png"), rules);
        IOException confirmation = await Assert.ThrowsAsync<IOException>(() => ArchiveHtmlExporter.UpdateAsync(
            reader, Id, destination, before.Metadata.ExportId, before.Metadata.Generation, expectedObservedFingerprint: before.ObservedFingerprint));
        Assert.Contains("Confirm keeping its backup", confirmation.Message);
        Assert.Equal(oldPage, await File.ReadAllBytesAsync(initial.IndexPath));

        ArchiveHtmlExportResult updated = await ArchiveHtmlExporter.UpdateAsync(reader, Id, destination,
            before.Metadata.ExportId, before.Metadata.Generation, confirmPreserveBackup: true,
            expectedObservedFingerprint: before.ObservedFingerprint);
        string backup = Assert.IsType<string>(updated.BackupDirectory);
        Assert.Equal(oldPage, await File.ReadAllBytesAsync(Path.Combine(backup, "index.html")));
        Assert.Equal(initial.PostCount, updated.PostCount);
        Assert.Equal(initial.FileCount, updated.FileCount);
        Assert.Equal(new ArchiveExportOmission(firstPost, "one", ArchiveExportOmissionReason.ExcludedByRule), Assert.Single(updated.Omissions));
        string newHtml = await File.ReadAllTextAsync(updated.IndexPath);
        Assert.DoesNotContain(link, Article(newHtml, firstPost));
        Assert.Contains(link, Article(newHtml, secondPost));
        Assert.Equal(png, await File.ReadAllBytesAsync(Assert.Single(Directory.GetFiles(Path.Combine(destination, "media")))));
        Assert.Equal(png, await File.ReadAllBytesAsync(Assert.Single(Directory.GetFiles(Path.Combine(backup, "media")))));

        static string Article(string html, string postId) =>
            html.Split("<article id=\"" + ArchiveHtmlExporter.PostAnchor(postId) + "\"")[1].Split("</article>")[0];
    }

    [Fact]
    public async Task SelectionFingerprintRejectsSubsequentEditAndConcurrentUpdate()
    {
        using TempDirectory directory = new();
        string profile = Path.Combine(directory.Path, "profile");
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        await catalog.CaptureAsync(Snapshot(profile));
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);
        string destination = Path.Combine(directory.Path, "meowchan-test");
        ArchiveHtmlExportResult first = await ArchiveHtmlExporter.ExportAsync(reader, Id, destination);
        ArchiveExportInspection selected = await ArchiveHtmlExporter.InspectAsync(destination, Id);
        await File.AppendAllTextAsync(first.IndexPath, "edited after selection");
        await Assert.ThrowsAsync<IOException>(() => ArchiveHtmlExporter.UpdateAsync(reader, Id, destination,
            first.Metadata!.ExportId, 1, confirmPreserveBackup: true,
            expectedObservedFingerprint: selected.ObservedFingerprint));
        ArchiveExportInspection current = await ArchiveHtmlExporter.InspectAsync(destination, Id);
        Task<ArchiveHtmlExportResult> one = ArchiveHtmlExporter.UpdateAsync(reader, Id, destination,
            first.Metadata!.ExportId, 1, confirmPreserveBackup: true,
            expectedObservedFingerprint: current.ObservedFingerprint);
        Task<ArchiveHtmlExportResult> two = ArchiveHtmlExporter.UpdateAsync(reader, Id, destination,
            first.Metadata.ExportId, 1, confirmPreserveBackup: true,
            expectedObservedFingerprint: current.ObservedFingerprint);
        await Task.WhenAll(one.ContinueWith(_ => { }), two.ContinueWith(_ => { }));
        _ = Assert.Single(new[] { one, two }, task => task.IsCompletedSuccessfully);
        _ = Assert.Single(new[] { one, two }, task => task.IsFaulted);
    }

    [Fact]
    public async Task ChangedLengthThenSameLengthEditInvalidatesSelectedReplacement()
    {
        using TempDirectory directory = new();
        string profile = Path.Combine(directory.Path, "profile");
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        await catalog.CaptureAsync(Snapshot(profile));
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);
        string destination = Path.Combine(directory.Path, "export");
        ArchiveHtmlExportResult first = await ArchiveHtmlExporter.ExportAsync(reader, Id, destination, new(false));
        await File.AppendAllTextAsync(first.IndexPath, "A");
        ArchiveExportInspection selected = await ArchiveHtmlExporter.InspectAsync(destination, Id);
        Assert.Contains("index.html", selected.ModifiedPaths);
        await File.WriteAllTextAsync(first.IndexPath, (await File.ReadAllTextAsync(first.IndexPath))[..^1] + "B");

        await Assert.ThrowsAsync<IOException>(() => ArchiveHtmlExporter.UpdateAsync(reader, Id, destination,
            first.Metadata!.ExportId, 1, new(false), confirmPreserveBackup: true,
            expectedObservedFingerprint: selected.ObservedFingerprint));
        Assert.Equal(1, (await ArchiveHtmlExporter.InspectAsync(destination, Id)).Metadata.Generation);
    }

    [Fact]
    public async Task HistoryLoadRestoresOnlyMatchingJournaledFallbackAfterOldRename()
    {
        using TempDirectory directory = new();
        string profile = Path.Combine(directory.Path, "profile");
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        await catalog.CaptureAsync(Snapshot(profile));
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);
        string destination = Path.Combine(directory.Path, "export");
        ArchiveHtmlExportResult first = await ArchiveHtmlExporter.ExportAsync(reader, Id, destination, new(false));
        ExportHistoryStore history = new(profile, lease);
        Assert.True((await history.RecordPublishedAsync(first)).HistoryRecorded);
        ArchiveExportInspection before = await ArchiveHtmlExporter.InspectAsync(destination, Id);
        string backupName = ".meowchan-export-backup-" + Guid.NewGuid().ToString("N");
        string backup = Path.Combine(directory.Path, backupName);
        string journal = Path.Combine(directory.Path, ".meowchan-export-journal-" + ArchiveExportTargetLease.Key(destination) + ".json");
        await File.WriteAllTextAsync(journal, System.Text.Json.JsonSerializer.Serialize(
            new ArchiveExportJournal(backupName, first.Metadata!.ExportId, 2, false, before.ObservedFingerprint)));
        Directory.Move(destination, backup);

        (ExportHistoryEntry _, ArchiveExportInspection? inspection) = Assert.Single(await history.ListVerifiedAsync(Id));
        Assert.NotNull(inspection);
        Assert.Equal(1, inspection.Metadata.Generation);
        Assert.True(Directory.Exists(destination));
        Assert.False(Directory.Exists(backup));
        Assert.False(File.Exists(journal));
    }

    [Fact]
    public async Task HistoryLoadLeavesMismatchedFallbackAndJournalUntouched()
    {
        using TempDirectory directory = new();
        string profile = Path.Combine(directory.Path, "profile");
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        await catalog.CaptureAsync(Snapshot(profile));
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);
        string destination = Path.Combine(directory.Path, "export");
        ArchiveHtmlExportResult first = await ArchiveHtmlExporter.ExportAsync(reader, Id, destination, new(false));
        ExportHistoryStore history = new(profile, lease);
        Assert.True((await history.RecordPublishedAsync(first)).HistoryRecorded);
        ArchiveExportInspection before = await ArchiveHtmlExporter.InspectAsync(destination, Id);
        string backupName = ".meowchan-export-backup-" + Guid.NewGuid().ToString("N");
        string backup = Path.Combine(directory.Path, backupName);
        string journal = Path.Combine(directory.Path, ".meowchan-export-journal-" + ArchiveExportTargetLease.Key(destination) + ".json");
        await File.WriteAllTextAsync(journal, System.Text.Json.JsonSerializer.Serialize(
            new ArchiveExportJournal(backupName, Guid.NewGuid(), 2, false, before.ObservedFingerprint)));
        Directory.Move(destination, backup);

        Assert.Null(Assert.Single(await history.ListVerifiedAsync(Id)).Inspection);
        Assert.False(Directory.Exists(destination));
        Assert.True(Directory.Exists(backup));
        Assert.True(File.Exists(journal));
    }

    [Fact]
    public async Task SymlinkedInventoryFileCannotBeUsedAsUpdateTarget()
    {
        using TempDirectory directory = new();
        string profile = Path.Combine(directory.Path, "profile");
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        await catalog.CaptureAsync(Snapshot(profile));
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);
        string destination = Path.Combine(directory.Path, "meowchan-test");
        ArchiveHtmlExportResult first = await ArchiveHtmlExporter.ExportAsync(reader, Id, destination);
        string outside = Path.Combine(directory.Path, "outside.html");
        File.Move(first.IndexPath, outside);
        try { File.CreateSymbolicLink(first.IndexPath, outside); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or PlatformNotSupportedException or IOException) { return; }
        await Assert.ThrowsAsync<InvalidDataException>(() => ArchiveHtmlExporter.InspectAsync(destination, Id));
        await Assert.ThrowsAsync<InvalidDataException>(() => ArchiveHtmlExporter.UpdateAsync(reader, Id, destination,
            first.Metadata!.ExportId, 1, confirmPreserveBackup: true));
        Assert.True(File.Exists(outside));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RestartAfterSecondRenameKeepsPublishedTargetAndOnlyDeletesUnchangedBackup(bool modifyBackup)
    {
        using TempDirectory directory = new();
        string profile = Path.Combine(directory.Path, "profile");
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        await catalog.CaptureAsync(Snapshot(profile));
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);
        string destination = Path.Combine(directory.Path, "meowchan-test");
        ArchiveHtmlExportResult first = await ArchiveHtmlExporter.ExportAsync(reader, Id, destination);
        ArchiveExportInspection before = await ArchiveHtmlExporter.InspectAsync(destination, Id);
        string candidate = Path.Combine(directory.Path, "candidate");
        await ArchiveHtmlExporter.ExportAsync(reader, Id, candidate);
        string candidateMarker = Path.Combine(candidate, ArchiveExportMetadataFile.Name);
        ArchiveExportMetadata newMetadata = System.Text.Json.JsonSerializer.Deserialize<ArchiveExportMetadata>(
            await File.ReadAllTextAsync(candidateMarker))! with { ExportId = first.Metadata!.ExportId, Generation = 2 };
        await File.WriteAllTextAsync(candidateMarker, System.Text.Json.JsonSerializer.Serialize(newMetadata));
        string backupName = ".meowchan-export-backup-" + Guid.NewGuid().ToString("N");
        string backup = Path.Combine(directory.Path, backupName);
        string journal = Path.Combine(directory.Path, ".meowchan-export-journal-" +
            ArchiveExportTargetLease.Key(destination) + ".json");
        await File.WriteAllTextAsync(journal, System.Text.Json.JsonSerializer.Serialize(new ArchiveExportJournal(
            backupName, first.Metadata.ExportId, 2, false, before.ObservedFingerprint)));
        Directory.Move(destination, backup);
        Directory.Move(candidate, destination);
        if (modifyBackup) await File.WriteAllTextAsync(Path.Combine(backup, "user-notes.txt"), "preserve");
        ArchiveExportReplacement.Recover(destination);
        Assert.Equal(2, (await ArchiveHtmlExporter.InspectAsync(destination, Id)).Metadata.Generation);
        Assert.Equal(modifyBackup, Directory.Exists(backup));
        Assert.False(File.Exists(journal));
    }

    [Fact]
    public async Task NullInventoryHashIsRejectedAsInvalidMarker()
    {
        using TempDirectory directory = new();
        string profile = Path.Combine(directory.Path, "profile");
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        await catalog.CaptureAsync(Snapshot(profile));
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);
        string destination = Path.Combine(directory.Path, "meowchan-test");
        await ArchiveHtmlExporter.ExportAsync(reader, Id, destination);
        string marker = Path.Combine(destination, ArchiveExportMetadataFile.Name);
        string json = await File.ReadAllTextAsync(marker);
        await File.WriteAllTextAsync(marker, System.Text.RegularExpressions.Regex.Replace(json,
            "\"Sha256\"\\s*:\\s*\"[0-9A-F]+\"", "\"Sha256\": null", System.Text.RegularExpressions.RegexOptions.None,
            TimeSpan.FromSeconds(1)));
        await Assert.ThrowsAsync<InvalidDataException>(() => ArchiveHtmlExporter.InspectAsync(destination, Id));
    }

    [Fact]
    public async Task CreateOnlyRecoversRenamedOldExportAndStillRejectsExistingTarget()
    {
        using TempDirectory directory = new();
        string profile = Path.Combine(directory.Path, "profile");
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        await catalog.CaptureAsync(Snapshot(profile));
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);
        string destination = Path.Combine(directory.Path, "meowchan-test");
        ArchiveHtmlExportResult first = await ArchiveHtmlExporter.ExportAsync(reader, Id, destination);
        string backupName = ".meowchan-export-backup-" + Guid.NewGuid().ToString("N");
        string backup = Path.Combine(directory.Path, backupName);
        string journal = Path.Combine(directory.Path, ".meowchan-export-journal-" +
            ArchiveExportTargetLease.Key(destination) + ".json");
        await File.WriteAllTextAsync(journal, System.Text.Json.JsonSerializer.Serialize(new ArchiveExportJournal(
            backupName, first.Metadata!.ExportId, 2, false)));
        Directory.Move(destination, backup);
        await Assert.ThrowsAsync<IOException>(() => ArchiveHtmlExporter.ExportAsync(reader, Id, destination));
        Assert.Equal(1, (await ArchiveHtmlExporter.InspectAsync(destination, Id)).Metadata.Generation);
        Assert.False(Directory.Exists(backup));
    }

    [Fact]
    public async Task CleanupFailureLeavesVerifiedNewExportPublished()
    {
        using TempDirectory directory = new();
        string profile = Path.Combine(directory.Path, "profile");
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        await catalog.CaptureAsync(Snapshot(profile));
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);
        string destination = Path.Combine(directory.Path, "meowchan-test");
        ArchiveHtmlExportResult first = await ArchiveHtmlExporter.ExportAsync(reader, Id, destination);
        ArchiveExportFaults.BeforeBackupCleanup = () => throw new IOException("injected backup cleanup failure");
        ArchiveHtmlExportResult published;
        try
        {
            published = await ArchiveHtmlExporter.UpdateAsync(reader, Id, destination,
                first.Metadata!.ExportId, 1);
        }
        finally { ArchiveExportFaults.BeforeBackupCleanup = null; }
        Assert.Equal(2, published.Metadata!.Generation);
        Assert.NotNull(published.BackupDirectory);
        Assert.True(Directory.Exists(published.BackupDirectory));
        Assert.Contains(published.Warnings, warning => warning.Contains("backup", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(2, (await ArchiveHtmlExporter.InspectAsync(destination, Id)).Metadata.Generation);
    }

    [Fact]
    public async Task ExistingProfileChildCannotBecomeAnUpdateOrLegacyAssociationTarget()
    {
        using TempDirectory directory = new();
        string profile = Path.Combine(directory.Path, "profile");
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        await catalog.CaptureAsync(Snapshot(profile));
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);
        string inside = Path.Combine(profile, "prior-export");
        ArchiveHtmlExportResult first = await ArchiveHtmlExporter.ExportAsync(reader, Id, inside);
        await Assert.ThrowsAsync<InvalidDataException>(() => ArchiveHtmlExporter.UpdateAsync(reader, Id, inside,
            first.Metadata!.ExportId, 1));
        string legacy = Path.Combine(profile, "ochan-legacy");
        Directory.CreateDirectory(legacy);
        await File.WriteAllTextAsync(Path.Combine(legacy, "index.html"), "<p>4chan /g/ 123</p>");
        await Assert.ThrowsAsync<InvalidDataException>(() => ArchiveExportLegacy.AssociateAsync(reader, Id, legacy));
    }

    [Theory]
    [InlineData("modified-html")]
    [InlineData("missing-css")]
    [InlineData("extra-file")]
    public async Task RecoveryNeverDeletesCleanFallbackWhenPublishedTargetHasChanged(string change)
    {
        using TempDirectory directory = new();
        string profile = Path.Combine(directory.Path, "profile");
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        await catalog.CaptureAsync(Snapshot(profile));
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);
        string destination = Path.Combine(directory.Path, "export");
        ArchiveHtmlExportResult first = await ArchiveHtmlExporter.ExportAsync(reader, Id, destination, new(false));
        ArchiveExportInspection before = await ArchiveHtmlExporter.InspectAsync(destination, Id);
        string candidate = Path.Combine(directory.Path, "candidate");
        ArchiveHtmlExportResult next = await ArchiveHtmlExporter.ExportAsync(reader, Id, candidate, new(false));
        await File.WriteAllTextAsync(Path.Combine(candidate, ArchiveExportMetadataFile.Name),
            System.Text.Json.JsonSerializer.Serialize(next.Metadata! with { ExportId = first.Metadata!.ExportId, Generation = 2 }));
        string backupName = ".meowchan-export-backup-" + Guid.NewGuid().ToString("N");
        string backup = Path.Combine(directory.Path, backupName);
        string journal = Path.Combine(directory.Path, ".meowchan-export-journal-" + ArchiveExportTargetLease.Key(destination) + ".json");
        await File.WriteAllTextAsync(journal, System.Text.Json.JsonSerializer.Serialize(new ArchiveExportJournal(
            backupName, first.Metadata.ExportId, 2, false, before.ObservedFingerprint)));
        Directory.Move(destination, backup);
        Directory.Move(candidate, destination);
        if (change == "modified-html") await File.AppendAllTextAsync(Path.Combine(destination, "index.html"), "USER EDIT");
        else if (change == "missing-css") File.Delete(Path.Combine(destination, "style.css"));
        else await File.WriteAllTextAsync(Path.Combine(destination, "personal-note.txt"), "KEEP");
        ArchiveExportInspection damaged = await ArchiveHtmlExporter.InspectAsync(destination, Id);
        Assert.True(damaged.RequiresBackup);

        IOException failure = Assert.Throws<IOException>(() => ArchiveExportReplacement.Recover(destination));

        Assert.Contains("manual review", failure.Message);
        Assert.Contains(backup, failure.Message);
        Assert.True(File.Exists(journal));
        Assert.Equal(before.ObservedFingerprint, (await ArchiveHtmlExporter.InspectAsync(backup, Id)).ObservedFingerprint);
        Assert.Equal(damaged.ObservedFingerprint, (await ArchiveHtmlExporter.InspectAsync(destination, Id)).ObservedFingerprint);
    }

    [Fact]
    public void BodyMarksGreentextLinesAndKeepsEveryCharacterEncoded()
    {
        Assert.Equal("<span class=\"greentext\">&gt;be me</span>\n&gt;&gt;123 reply\n<span class=\"greentext\">&gt;&lt;b&gt;x</span>\nplain &amp; text",
            ArchiveHtmlExporter.BodyHtml(">be me\n>>123 reply\n><b>x\nplain & text"));
        Assert.Equal("&gt;&gt;&gt;/g/ board", ArchiveHtmlExporter.BodyHtml(">>>/g/ board"));
        // Greentext has its own colour in both schemes; post bodies read in Noto Sans when it is installed, never downloaded.
        Assert.Contains(".greentext{color:var(--greentext)}", ArchiveHtmlExporter.Css);
        Assert.Contains("@media (prefers-color-scheme:light)", ArchiveHtmlExporter.Css);
        Assert.Contains("--read:\"Noto Sans\",", ArchiveHtmlExporter.Css);
        Assert.Contains(".body{font:1rem/1.45 var(--read);", ArchiveHtmlExporter.Css);
    }

    [Fact]
    public void BodyStylesSpoilersCodeLinksAndDeadReferencesLikeTheReader()
    {
        string text = "a secret b code >>9 gone https://x.example/p c";
        ArchiveTextMark[] marks = [new(ArchiveTextMarkKind.Spoiler, 2, 6), new(ArchiveTextMarkKind.Code, 11, 4)];
        string html = ArchiveHtmlExporter.BodyHtml(text, marks, new HashSet<string> { ">>9" }, "(Post not captured)");
        Assert.Equal("a <span class=\"spoiler\" tabindex=\"0\">secret</span> b <span class=\"code\">code</span> "
            + "<s class=\"dead\">&gt;&gt;9</s> <span class=\"note\">(Post not captured)</span> gone "
            + "<span class=\"link\">https://x.example/p</span> c", html);
        // A spoiler over a greentext line keeps the line break outside both spans.
        Assert.Equal("<span class=\"spoiler\" tabindex=\"0\"><span class=\"greentext\">&gt;x</span></span>\ny",
            ArchiveHtmlExporter.BodyHtml(">x\ny", [new ArchiveTextMark(ArchiveTextMarkKind.Spoiler, 0, 3)]));
        // A spoiler hides its text in its own colour until hovered or focused; an external link is only coloured and
        // underlined (it has no target); reference links below the text are not underlined.
        Assert.Contains(".spoiler{background:var(--spoiler);color:var(--spoiler);", ArchiveHtmlExporter.Css);
        Assert.Contains(".spoiler:hover,.spoiler:focus{color:var(--text)}", ArchiveHtmlExporter.Css);
        Assert.Contains(".link{color:var(--accent);text-decoration:underline}", ArchiveHtmlExporter.Css);
        Assert.Contains(".quote{text-decoration:none}", ArchiveHtmlExporter.Css);
    }

    // Reader-card layout in the page: reply posts are cards that fit their content up to a maximum width (no full-width
    // cards), the opening post stays on the page, narrow screens drop the floating thumbnail, print uses white paper.
    [Fact]
    public void TheStyleSheetFitsReplyCardsToTheirContentAndPrintsWithoutTheDarkBackground()
    {
        string css = ArchiveHtmlExporter.Css;
        Assert.Contains("main{display:flex;flex-direction:column;align-items:flex-start;", css);
        Assert.Contains("article{box-sizing:border-box;max-width:min(100%,52rem);", css);
        Assert.Contains("article.op{align-self:stretch;max-width:100%;background:transparent;border-color:transparent;", css);
        Assert.Contains("@media (max-width:560px){", css);
        int print = css.IndexOf("@media print{", StringComparison.Ordinal);
        Assert.True(print > 0);
        Assert.Contains("--bg:#fff;--panel:#fff;--card:#fff;", css[print..]);
    }

    [Fact]
    public void PlainTextWithMarksKeepsTheTextAndFindsSpoilersCodeAndExternalLinks()
    {
        string[] samples =
        [
            "<p>Hello <s>spoiler &amp; text</s> end</p>",
            "<a href=\"#p9\" class=\"quotelink\">&gt;&gt;9</a><br>see <a href=\"https://example.org/a?b=1\">link</a>",
            "<pre class=\"prettyprint\">int x = 1;\nint y;</pre>after",
            "  <span class=\"spoiler\">hidden</span>  ",
            "<a href=\"https://boards.4chan.org/g/thread/1#p2\">&gt;&gt;2</a> <code>c</code>",
            "<s>unclosed spoiler",
            "plain text only",
            "<s>&#xE001;</s> weird",
        ];
        foreach (string html in samples)
        {
            (string text, IReadOnlyList<ArchiveTextMark> marks) = ArchiveText.PlainTextWithMarks(html);
            Assert.Equal(ArchiveText.PlainText(html), text);
            Assert.All(marks, mark => Assert.True(mark.Start >= 0 && mark.Length > 0 && mark.Start + mark.Length <= text.Length));
        }
        (string body, IReadOnlyList<ArchiveTextMark> found) = ArchiveText.PlainTextWithMarks(samples[1]);
        ArchiveTextMark link = Assert.Single(found);
        Assert.Equal(ArchiveTextMarkKind.Link, link.Kind);
        Assert.Equal("link", body.Substring(link.Start, link.Length)); // The >>9 anchor is internal: no mark.
        (string spoilerText, IReadOnlyList<ArchiveTextMark> spoilers) = ArchiveText.PlainTextWithMarks(samples[3]);
        ArchiveTextMark spoiler = Assert.Single(spoilers);
        Assert.Equal("hidden", spoilerText.Substring(spoiler.Start, spoiler.Length));
        (string codeText, IReadOnlyList<ArchiveTextMark> code) = ArchiveText.PlainTextWithMarks(samples[2]);
        Assert.Equal("int x = 1;\nint y;", codeText.Substring(code.Single().Start, code.Single().Length));
        Assert.Empty(ArchiveText.PlainTextWithMarks(samples[6]).Marks);
        Assert.Empty(ArchiveText.PlainTextWithMarks(samples[4]).Marks.Where(mark => mark.Kind == ArchiveTextMarkKind.Link));
        Assert.Equal("c", ArchiveText.PlainTextWithMarks(samples[4]).Text[^1..]);
    }

    [Fact]
    public void PlainTextWithMarksPreservesNestedSpansAndSameKindFormatting()
    {
        // An unmarked nested <span> (such as a quote span) must not prematurely close an outer spoiler span.
        (string nestedSpanText, IReadOnlyList<ArchiveTextMark> nestedSpanMarks) =
            ArchiveText.PlainTextWithMarks("<span class=\"spoiler\">before <span class=\"quote\">&gt;quoted</span> after</span>");
        Assert.Equal("before >quoted after", nestedSpanText);
        ArchiveTextMark fullSpoiler = Assert.Single(nestedSpanMarks);
        Assert.Equal(ArchiveTextMarkKind.Spoiler, fullSpoiler.Kind);
        Assert.Equal("before >quoted after", nestedSpanText.Substring(fullSpoiler.Start, fullSpoiler.Length));
        Assert.Equal("<span class=\"spoiler\" tabindex=\"0\">before &gt;quoted after</span>",
            ArchiveHtmlExporter.BodyHtml(nestedSpanText, nestedSpanMarks));

        // An outer unmarked <span> wrapping a spoiler leaves the spoiler bounds intact.
        (string wrappedText, IReadOnlyList<ArchiveTextMark> wrappedMarks) =
            ArchiveText.PlainTextWithMarks("<span class=\"quote\"><span class=\"spoiler\">secret</span></span> tail");
        Assert.Equal("secret tail", wrappedText);
        ArchiveTextMark wrappedSpoiler = Assert.Single(wrappedMarks);
        Assert.Equal(ArchiveTextMarkKind.Spoiler, wrappedSpoiler.Kind);
        Assert.Equal("secret", wrappedText.Substring(wrappedSpoiler.Start, wrappedSpoiler.Length));

        // Nested same-kind tags (<pre><code>...</code></pre> or <span class="spoiler"><s>...</s></span>) keep outer spans intact.
        (string nestedCodeText, IReadOnlyList<ArchiveTextMark> nestedCodeMarks) =
            ArchiveText.PlainTextWithMarks("<pre>prefix <code>inner</code> suffix</pre>");
        Assert.Equal("prefix inner suffix", nestedCodeText);
        ArchiveTextMark fullCode = Assert.Single(nestedCodeMarks);
        Assert.Equal(ArchiveTextMarkKind.Code, fullCode.Kind);
        Assert.Equal("prefix inner suffix", nestedCodeText.Substring(fullCode.Start, fullCode.Length));

        (string nestedSpoilerText, IReadOnlyList<ArchiveTextMark> nestedSpoilerMarks) =
            ArchiveText.PlainTextWithMarks("<span class=\"spoiler\">a <s>b</s> c</span>");
        Assert.Equal("a b c", nestedSpoilerText);
        ArchiveTextMark outerSpoiler = Assert.Single(nestedSpoilerMarks);
        Assert.Equal(ArchiveTextMarkKind.Spoiler, outerSpoiler.Kind);
        Assert.Equal("a b c", nestedSpoilerText.Substring(outerSpoiler.Start, outerSpoiler.Length));

        // Unclosed nested unmarked tags still close the outer spoiler cleanly at the end of the post.
        (string unclosedText, IReadOnlyList<ArchiveTextMark> unclosedMarks) =
            ArchiveText.PlainTextWithMarks("<span class=\"spoiler\">secret <span class=\"quote\">unclosed");
        Assert.Equal("secret unclosed", unclosedText);
        ArchiveTextMark unclosedSpoiler = Assert.Single(unclosedMarks);
        Assert.Equal(ArchiveTextMarkKind.Spoiler, unclosedSpoiler.Kind);
        Assert.Equal("secret unclosed", unclosedText.Substring(unclosedSpoiler.Start, unclosedSpoiler.Length));
    }

    private sealed class InlineProgress(Action<ArchiveHtmlExportProgress> report) : IProgress<ArchiveHtmlExportProgress>
    { public void Report(ArchiveHtmlExportProgress value) => report(value); }
    private static CapturedThreadSnapshot Snapshot(string media) => new(Id, "https://boards.4chan.org/g/thread/123", "<Title> & stuff",
        ThreadSourceState.Archived, DateTimeOffset.UtcNow, media,
        new[] {
            new CapturedPost("123", 0, PostFieldPresence.All, Html: "&lt;img src=x onerror=alert(1)&gt;<script>secret-script</script>\n<a href='#p124'>&gt;&gt;124</a><a href='#p999'>&gt;&gt;999</a><a href='/a/thread/400#p400'>&gt;&gt;400</a><a href='https://external.test/#p9'>&gt;&gt;9</a>",
                Attachments: new[] { new CapturedAttachment(0, "456", Url: "https://stub.test/media/456.bin", OriginalFileName: "../<evil>.bin", ExpectedSize: Bytes.Length, ExpectedMd5: Md5),
                    new CapturedAttachment(1, "missing"), new CapturedAttachment(2, "456", Url: "https://stub.test/media/456.bin", ExpectedMd5: Convert.ToBase64String(MD5.HashData(new byte[] { 5, 5, 5, 5 }))) }),
            new CapturedPost("124", 1, PostFieldPresence.All, Html: "retained", IsDeleted: true)
        });
    private static async Task<string> SaveAsync(string root, byte[]? payload = null)
    {
        payload ??= Bytes;
        using StubImageBoard board = new();
        DownloadItem item = new(new Uri("https://stub.test/media/456.bin"), Path.Combine(root, "media", "456.bin"),
            board, board.GetThread(new Uri("https://stub.test/g/thread/123")), "456", expectedSize: payload.Length, expectedMd5: Convert.ToBase64String(MD5.HashData(payload)));
        using MemoryStream source = new(payload, false);
        MediaCommitResult result = await new MediaStore().CommitAsync(item, source, CancellationToken.None);
        string directory = Path.GetDirectoryName(result.Path)!;
        await CommittedMediaTestFixture.BindAsync(directory, Id, Snapshot(directory).Posts);
        return directory;
    }
}
