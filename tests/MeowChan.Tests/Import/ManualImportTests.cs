using System.Runtime.CompilerServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Text;
using MeowChan.Archive;
using MeowChan.Gallery;
using MeowChan.Import;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tags;

namespace MeowChan.Tests.Import;

/// <summary>
/// Manual import, phase 1 (contract manual-import-v1): the catalog store, the planner (selection, kinds, limits,
/// hashing, dedupe), the executor (copy only, collision-safe names, manifest, failure, cancellation, interruption),
/// the media index projection and the loose-file tag path. Temp profiles only; sources are never changed.
/// </summary>
public sealed class ManualImportTests
{
    private static readonly byte[] Png = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3 };
    private static readonly byte[] Jpg = { 0xFF, 0xD8, 0xFF, 0xE0, 4, 5, 6, 7 };
    private static readonly byte[] Webm = { 0x1A, 0x45, 0xDF, 0xA3, 9, 9 };

    private static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private sealed class Fixture : IDisposable
    {
        public readonly TempDirectory Temp = new();
        public string Profile => System.IO.Path.Combine(Temp.Path, "profile");
        public string Downloads => System.IO.Path.Combine(Temp.Path, "downloads");
        public string Source => System.IO.Path.Combine(Temp.Path, "source");
        public readonly ProfileLease Lease;
        public readonly ManualImportCatalogStore Store;

        public Fixture()
        {
            Directory.CreateDirectory(Source);
            Lease = ProfileLease.Acquire(Profile);
            Store = new ManualImportCatalogStore(Profile, Lease);
        }

        public string Write(string relative, byte[] bytes)
        {
            string path = System.IO.Path.Combine(Source, relative);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, bytes);
            return path;
        }

        public Task<ManualImportPlan> PlanAsync(ManualImportRequest? request = null, ManualImportLimits? limits = null,
            ManualImportKnownMedia? known = null, IProgress<ManualImportCheckProgress>? progress = null, CancellationToken token = default) =>
            ManualImportPlanner.PlanAsync(request ?? new ManualImportRequest(new[] { Source }), limits ?? ManualImportLimits.Default, Downloads,
                _ => Task.FromResult(known ?? ManualImportKnownMedia.Empty), progress, token);

        public ManualImportExecutor Executor(Func<string, long?>? freeSpace = null) => new(Store, new MediaStore(), freeSpace: freeSpace ?? (_ => null));

        public void Dispose() { Lease.Dispose(); Temp.Dispose(); }
    }

    private static ManualImportBatch Batch(Guid? id = null, ManualImportBatchState state = ManualImportBatchState.Completed, params ManualImportItem[] items) =>
        new(id ?? Guid.NewGuid(), "Import 2026-11-13 10:00", DateTimeOffset.Parse("2026-11-13T10:00:00Z"),
            state == ManualImportBatchState.Completed ? DateTimeOffset.Parse("2026-11-13T10:01:00Z") : null, state,
            System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dl", "meowchan-import", "x"), "Urlaub", false, false, new[] { "cat" }, false, items);

    private static ManualImportItem Item(ManualImportItemState state = ManualImportItemState.Committed) =>
        new(Guid.NewGuid(), state, Sha(Png), Png.Length, "IMG 1.png", SavedMediaKind.Image, ".png",
            state == ManualImportItemState.Committed ? new string('a', 64) : null, state == ManualImportItemState.Failed ? ManualImportFailure.Changed : null);

    // ---- Catalog ----

    [Fact]
    public void CatalogStartsEmptyWithoutWritingAndSurvivesRestartWithBackup()
    {
        using Fixture fixture = new();
        Assert.Empty(fixture.Store.Read().Batches);
        Assert.False(File.Exists(fixture.Store.FilePath));
        ManualImportBatch batch = Batch(items: Item());
        using (ProfileAdmissionToken admission = fixture.Lease.Admission.EnterStoreWriter())
        {
            ManualImportCatalogSnapshot written = fixture.Store.PutBatchAdmitted(batch, 0, admission);
            Assert.Equal(1, written.Revision);
            fixture.Store.PutBatchAdmitted(batch with { TagsApplied = true }, 1, admission);
            Assert.Throws<ManualImportException>(() => fixture.Store.PutBatchAdmitted(batch, 1, admission));
        }
        Assert.True(File.Exists(fixture.Store.FilePath + ".bak"));
        ManualImportCatalogSnapshot read = new ManualImportCatalogStore(fixture.Profile, fixture.Lease).Read();
        ManualImportBatch again = Assert.Single(read.Batches);
        Assert.Equal(2, read.Revision);
        Assert.True(again.TagsApplied);
        Assert.Equal(batch.Items.Single(), again.Items.Single());
        Assert.Equal(batch.CreatedAtUtc, again.CreatedAtUtc);
        // Nothing in the file names a source path; only the file name and the folder label are kept.
        Assert.DoesNotContain(fixture.Source, File.ReadAllText(fixture.Store.FilePath));
    }

    [Fact]
    public void FiveCatalogPublicationsMatchTheTextWriterIncludingUnicodeBackupAndCancellation()
    {
        string source = ReadCatalogSource();
        int start = source.IndexOf("private void Publish(ManualImportCatalogSnapshot snapshot, byte[] bytes", StringComparison.Ordinal);
        int end = source.IndexOf("private void CheckBackup()", start, StringComparison.Ordinal);
        string publish = source[start..end];
        Assert.Contains("AtomicJsonFile.WriteAllUtf8(_path, bytes, backupCurrentFile: true, token, allowEquivalentWindowsAcl: true)", publish);
        Assert.DoesNotContain("GetString(", publish);
        Assert.DoesNotContain("GetBytes(", publish);

        using Fixture fixture = new();
        string path = fixture.Store.FilePath;
        string control = Path.Combine(fixture.Profile, "legacy-writer.json");
        using ProfileAdmissionToken admission = fixture.Lease.Admission.EnterStoreWriter();
        ManualImportBatch batch = Batch(items: Item() with { Name = "猫-ä.png" }) with { Name = "Révision 猫", Tags = ["blå", "猫"] };
        for (int revision = 0; revision < 5; revision++)
        {
            var snapshot = fixture.Store.PutBatchAdmitted(batch with { TagsApplied = revision % 2 == 0 }, revision, admission);
            string legacy = Encoding.UTF8.GetString(ManualImportCatalogStore.Serialize(snapshot));
            Assert.Contains('\n', legacy);
            AtomicJsonFile.WriteAllText(control, legacy, backupCurrentFile: true, allowEquivalentWindowsAcl: true);
            Assert.Equal(File.ReadAllBytes(control), File.ReadAllBytes(path));
            if (revision > 0) Assert.Equal(File.ReadAllBytes(control + ".bak"), File.ReadAllBytes(path + ".bak"));

            if (revision == 0)
            {
                // Both writers rotate the existing bytes without changing the prior snapshot's line endings.
                string crlf = legacy.Replace("\n", "\r\n", StringComparison.Ordinal);
                File.WriteAllText(control, crlf);
                File.WriteAllText(path, crlf);
            }
            if (OperatingSystem.IsWindows())
            {
                Assert.Equal(new FileInfo(control).GetAccessControl(AccessControlSections.Access).GetSecurityDescriptorBinaryForm(),
                    new FileInfo(path).GetAccessControl(AccessControlSections.Access).GetSecurityDescriptorBinaryForm());
                if (revision > 0)
                    Assert.Equal(new FileInfo(control + ".bak").GetAccessControl(AccessControlSections.Access).GetSecurityDescriptorBinaryForm(),
                        new FileInfo(path + ".bak").GetAccessControl(AccessControlSections.Access).GetSecurityDescriptorBinaryForm());
            }
        }

        Assert.ThrowsAny<OperationCanceledException>(() =>
            fixture.Store.PutBatchAdmitted(batch, 5, admission, new CancellationToken(canceled: true)));
        Assert.Equal(File.ReadAllBytes(control), File.ReadAllBytes(path));
        Assert.Equal(File.ReadAllBytes(control + ".bak"), File.ReadAllBytes(path + ".bak"));
        var read = Assert.Single(new ManualImportCatalogStore(fixture.Profile, fixture.Lease).Read().Batches);
        Assert.Equal(batch.Name, read.Name);
        Assert.Equal(batch.Tags, read.Tags);
        Assert.Equal(batch.Items[0].Name, Assert.Single(read.Items).Name);
    }

    private static string ReadCatalogSource([CallerFilePath] string caller = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(caller)!,
            "../../../libmeowchan/Import/ManualImportCatalog.cs")));

    [Fact]
    public void ReadsAreServedFromTheCacheUntilTheFileChangesAndTheBackupIsParsedOnlyOnce()
    {
        using Fixture fixture = new();
        ManualImportBatch batch = Batch(items: Item());
        using ProfileAdmissionToken admission = fixture.Lease.Admission.EnterStoreWriter();
        ManualImportCatalogSnapshot written = fixture.Store.PutBatchAdmitted(batch, 0, admission);
        // The write primed the cache: neither the viewer reads nor the next writes parse the primary again.
        for (int index = 0; index < 5; index++) Assert.Same(written, fixture.Store.Read());
        Assert.Equal(0, fixture.Store.ReadCounts.Full);
        long revision = written.Revision;
        for (int index = 0; index < 6; index++)
            revision = fixture.Store.PutBatchAdmitted(batch with { TagsApplied = index % 2 == 0 }, revision, admission).Revision;
        (long full, long cached, long backupParses) = fixture.Store.ReadCounts;
        Assert.Equal(0, full);
        Assert.True(cached >= 11);
        Assert.True(backupParses <= 1, "backup parsed " + backupParses + " times");
        Assert.Equal(7, fixture.Store.Read().Revision);

        // A different process or the user replaced the file: the next read parses it, whatever the cache holds.
        string text = File.ReadAllText(fixture.Store.FilePath);
        File.WriteAllText(fixture.Store.FilePath, text.Replace("\"Revision\": 7,", "\"Revision\": 7,\n  \"Extra\": 1,"));
        Assert.Equal(ManualImportError.CatalogDamaged, Assert.Throws<ManualImportException>(() => fixture.Store.Read()).Error);
        Assert.Equal(1, fixture.Store.ReadCounts.Full);

        // A fresh store (restart) reads the file once and then answers from memory.
        File.WriteAllText(fixture.Store.FilePath, text);
        ManualImportCatalogStore restarted = new(fixture.Profile, fixture.Lease);
        Assert.Equal(7, restarted.Read().Revision);
        Assert.Equal(7, restarted.Read().Revision);
        Assert.Equal((1L, 1L), (restarted.ReadCounts.Full, restarted.ReadCounts.Cached));
    }

    [Fact]
    public void SameBytesAfterAtomicReplacementReuseTheCachedSnapshot()
    {
        using Fixture fixture = new();
        using ProfileAdmissionToken admission = fixture.Lease.Admission.EnterStoreWriter();
        ManualImportCatalogSnapshot written = fixture.Store.PutBatchAdmitted(Batch(items: Item()), 0, admission);
        string replacement = Path.Combine(fixture.Temp.Path, "replacement.json");
        byte[] expectedBytes = ManualImportCatalogStore.Serialize(written);
        // The catalog has one canonical byte representation on Windows and Unix; the replacement must preserve it.
        Assert.DoesNotContain((byte)'\r', expectedBytes);
        Assert.Equal(expectedBytes, File.ReadAllBytes(fixture.Store.FilePath));
        File.Copy(fixture.Store.FilePath, replacement);
        File.Replace(replacement, fixture.Store.FilePath, destinationBackupFileName: null);
        Assert.Equal(expectedBytes, File.ReadAllBytes(fixture.Store.FilePath));

        for (int index = 0; index < 3; index++) Assert.Same(written, fixture.Store.Read());
        Assert.Equal(0, fixture.Store.ReadCounts.Full);
    }

    [Fact]
    public void ABackupChangedBehindTheStoresBackIsCheckedAgain()
    {
        using Fixture fixture = new();
        ManualImportBatch batch = Batch(items: Item());
        using ProfileAdmissionToken admission = fixture.Lease.Admission.EnterStoreWriter();
        fixture.Store.PutBatchAdmitted(batch, 0, admission);
        fixture.Store.PutBatchAdmitted(batch with { TagsApplied = true }, 1, admission);
        fixture.Store.PutBatchAdmitted(batch, 2, admission);
        string newer = "{\"Version\": 3, \"Anything\": true}";
        File.WriteAllText(fixture.Store.FilePath + ".bak", newer);
        Assert.Equal(ManualImportError.CatalogNewer, Assert.Throws<ManualImportException>(
            () => fixture.Store.PutBatchAdmitted(batch with { TagsApplied = true }, 3, admission)).Error);
        Assert.Equal(newer, File.ReadAllText(fixture.Store.FilePath + ".bak"));
        File.WriteAllText(fixture.Store.FilePath + ".bak", "damaged");
        fixture.Store.PutBatchAdmitted(batch with { TagsApplied = true }, 3, admission);
        Assert.Equal(4, fixture.Store.Read().Revision);
    }

    [Theory]
    [InlineData("\"Version\": 1,", "\"Version\": 1, \"Extra\": 1,")]
    [InlineData("\"Revision\": 1,", "\"Revision\": 1, \"Revision\": 1,")]
    [InlineData("\"State\": \"Committed\"", "\"State\": \"committed\"")]
    [InlineData("\"Kind\": \"Image\"", "\"Kind\": \"Video\"")]
    public void StrictParserRejectsUnknownDuplicateOrInconsistentFieldsAndNeverOverwritesTheDamagedFile(string find, string replace)
    {
        using Fixture fixture = new();
        using ProfileAdmissionToken admission = fixture.Lease.Admission.EnterStoreWriter();
        fixture.Store.PutBatchAdmitted(Batch(items: Item()), 0, admission);
        string text = File.ReadAllText(fixture.Store.FilePath);
        Assert.Contains(find, text);
        string damaged = text.Replace(find, replace);
        File.WriteAllText(fixture.Store.FilePath, damaged);
        Assert.Equal(ManualImportError.CatalogDamaged, Assert.Throws<ManualImportException>(() => fixture.Store.Read()).Error);
        Assert.Equal(ManualImportError.CatalogDamaged, Assert.Throws<ManualImportException>(
            () => fixture.Store.PutBatchAdmitted(Batch(items: Item()), 1, admission)).Error);
        Assert.Equal(damaged, File.ReadAllText(fixture.Store.FilePath));
    }

    [Fact]
    public void UppercaseHexIsDamagedAndANewerCatalogOrBackupIsNeverReplaced()
    {
        using Fixture fixture = new();
        using ProfileAdmissionToken admission = fixture.Lease.Admission.EnterStoreWriter();
        ManualImportItem item = Item();
        fixture.Store.PutBatchAdmitted(Batch(items: item), 0, admission);
        string text = File.ReadAllText(fixture.Store.FilePath);
        File.WriteAllText(fixture.Store.FilePath, text.Replace(item.Sha256, item.Sha256.ToUpperInvariant()));
        Assert.Equal(ManualImportError.CatalogDamaged, Assert.Throws<ManualImportException>(() => fixture.Store.Read()).Error);

        string newer = "{\"Version\": 3, \"Anything\": true}";
        File.WriteAllText(fixture.Store.FilePath, newer);
        Assert.Equal(ManualImportError.CatalogNewer, Assert.Throws<ManualImportException>(() => fixture.Store.Read()).Error);
        Assert.Throws<ManualImportException>(() => fixture.Store.PutBatchAdmitted(Batch(items: Item()), 0, admission));
        Assert.Equal(newer, File.ReadAllText(fixture.Store.FilePath));

        // A newer backup blocks writes too, so rotating the current file into .bak never destroys it.
        File.WriteAllText(fixture.Store.FilePath, text);
        File.WriteAllText(fixture.Store.FilePath + ".bak", newer);
        Assert.Equal(ManualImportError.CatalogNewer, Assert.Throws<ManualImportException>(
            () => fixture.Store.PutBatchAdmitted(Batch(items: Item()), 1, admission)).Error);
        Assert.Equal(newer, File.ReadAllText(fixture.Store.FilePath + ".bak"));
    }

    [Fact]
    public void ConfiguredTotalAndSizeLimitsStopGrowthButNotStateChanges()
    {
        using Fixture fixture = new();
        using ProfileAdmissionToken admission = fixture.Lease.Admission.EnterStoreWriter();
        ManualImportBatch first = Batch(items: new[] { Item(), Item() });
        fixture.Store.PutBatchAdmitted(first, 0, admission);
        fixture.Store.MaximumTotalItems = 2;
        Assert.Equal(ManualImportError.TooManyImportedFiles, Assert.Throws<ManualImportException>(
            () => fixture.Store.PutBatchAdmitted(Batch(items: Item()), 1, admission)).Error);
        // Changing existing items is no growth.
        fixture.Store.PutBatchAdmitted(first with { TagsApplied = true }, 1, admission);
        fixture.Store.DocumentLimitBytes = ManualImportCatalogStore.MinimumDocumentLimitBytes;
        ManualImportItem[] many = Enumerable.Range(0, 4000).Select(_ => Item()).ToArray();
        fixture.Store.MaximumTotalItems = 10_000;
        Assert.Equal(ManualImportError.CatalogTooLarge, Assert.Throws<ManualImportException>(
            () => fixture.Store.PutBatchAdmitted(Batch(items: many), 2, admission)).Error);
        Assert.Equal(2, fixture.Store.Read().Revision);
    }

    [Fact]
    public void TheBatchCountAndTagLimitsAreSettingsThatStopOnlyGrowthAndNeverMakeACatalogUnreadable()
    {
        Assert.Equal((100_000, 1_000, 1_000_000, 32, 256), (ManualImportCatalogStore.DefaultMaximumBatches, ManualImportCatalogStore.MinimumMaximumBatches,
            ManualImportCatalogStore.MaximumBatchesCeiling, ManualImportCatalogStore.DefaultMaximumTags, ManualImportCatalogStore.MaximumTagsCeiling));
        using Fixture fixture = new();
        Assert.Throws<ArgumentOutOfRangeException>(() => fixture.Store.MaximumBatchCount = ManualImportCatalogStore.MinimumMaximumBatches - 1);
        Assert.Throws<ArgumentOutOfRangeException>(() => fixture.Store.MaximumBatchCount = ManualImportCatalogStore.MaximumBatchesCeiling + 1);
        Assert.Throws<ArgumentOutOfRangeException>(() => fixture.Store.MaximumTagsPerBatch = 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => fixture.Store.MaximumTagsPerBatch = ManualImportCatalogStore.MaximumTagsCeiling + 1);
        // Reading accepts a batch with more tags than the default write limit (a lowered setting never hides saved data).
        string[] tags = Enumerable.Range(0, 100).Select(index => "tag" + index).ToArray();
        using ProfileAdmissionToken admission = fixture.Lease.Admission.EnterStoreWriter();
        ManualImportBatch first = Batch(items: Item()) with { Tags = tags };
        fixture.Store.PutBatchAdmitted(first, 0, admission);
        Assert.Equal(100, Assert.Single(fixture.Store.Read().Batches).Tags.Count);
        // The batch count is checked against the configured limit (the minimum is 1,000, so fill up to it with small batches).
        fixture.Store.MaximumTotalItems = 5_000;
        fixture.Store.MaximumBatchCount = ManualImportCatalogStore.MinimumMaximumBatches;
        long revision = 1;
        for (int index = 1; index < ManualImportCatalogStore.MinimumMaximumBatches; index++)
            fixture.Store.PutBatchAdmitted(Batch(items: Item()), revision++, admission);
        Assert.Equal(ManualImportError.TooManyBatches, Assert.Throws<ManualImportException>(
            () => fixture.Store.PutBatchAdmitted(Batch(items: Item()), revision, admission)).Error);
        // Changing an existing batch is no growth, and raising the setting lifts the refusal.
        fixture.Store.PutBatchAdmitted(first with { TagsApplied = true }, revision++, admission);
        fixture.Store.MaximumBatchCount = 2_000;
        fixture.Store.PutBatchAdmitted(Batch(items: Item()), revision, admission);
        Assert.Equal(ManualImportCatalogStore.MinimumMaximumBatches + 1, fixture.Store.Read().Batches.Count);
    }

    // ---- Planner ----

    [Fact]
    public async Task PlannerSortsKindsSkipsHiddenAndLinksHashesOnceAndFindsDuplicates()
    {
        using Fixture fixture = new();
        fixture.Write("a.png", Png);
        fixture.Write("sub/b.JPG", Jpg);
        fixture.Write("sub/again.png", Png);
        fixture.Write("clip.webm", Webm);
        fixture.Write("notes.txt", Encoding.UTF8.GetBytes("hello"));
        fixture.Write("paper.pdf", Encoding.UTF8.GetBytes("%PDF-1.4"));
        fixture.Write(".hidden.png", Png);
        fixture.Write(".secret/c.png", Jpg);
        if (!OperatingSystem.IsWindows())
            File.CreateSymbolicLink(Path.Combine(fixture.Source, "link.png"), Path.Combine(fixture.Source, "a.png"));
        List<ManualImportCheckProgress> reports = new();

        ManualImportPlan plan = await fixture.PlanAsync(known: new ManualImportKnownMedia(new Dictionary<string, int> { [Sha(Webm)] = 3 }, true),
            progress: new SynchronousProgress<ManualImportCheckProgress>(reports.Add));

        Assert.Equal(ManualImportPlanStatus.Ready, plan.Status);
        Assert.True(plan.DuplicateCheckComplete);
        Assert.Equal("source", plan.SourceLabel);
        Dictionary<string, ManualImportCandidate> byName = plan.Items.ToDictionary(item => item.Name);
        Assert.Equal(ManualImportDisposition.New, byName["a.png"].Disposition);
        Assert.Equal(Sha(Png), byName["a.png"].Sha256);
        Assert.Equal(ManualImportDisposition.New, byName["b.JPG"].Disposition);
        Assert.Equal(".jpg", byName["b.JPG"].Extension);
        Assert.Equal(ManualImportDisposition.DuplicateInSelection, byName["again.png"].Disposition);
        Assert.Equal((ManualImportDisposition.AlreadyInLibrary, 3), (byName["clip.webm"].Disposition, byName["clip.webm"].ExistingOccurrences));
        Assert.Equal(ManualImportDisposition.Unsupported, byName["notes.txt"].Disposition);
        Assert.Equal(ManualImportDisposition.OtherFilesOff, byName["paper.pdf"].Disposition);
        Assert.DoesNotContain(".hidden.png", byName.Keys);
        Assert.DoesNotContain("c.png", byName.Keys);
        Assert.DoesNotContain("link.png", byName.Keys);
        Assert.Equal(4, plan.ImportableFiles);
        Assert.Equal(reports.Last().FilesTotal, reports.Last().FilesDone);

        ManualImportPlan flat = await fixture.PlanAsync(new ManualImportRequest(new[] { fixture.Source }, IncludeSubfolders: false, IncludeOtherFiles: true));
        Assert.DoesNotContain(flat.Items, item => item.Name is "b.JPG" or "again.png");
        Assert.Equal(ManualImportDisposition.New, flat.Items.Single(item => item.Name == "paper.pdf").Disposition);
    }

    [Fact]
    public async Task LimitsAreReportedBeforeHashingAndOneFileOverTheLimitIsLeftOut()
    {
        using Fixture fixture = new();
        for (int index = 0; index < 5; index++) fixture.Write($"f{index}.png", Png.Append((byte)index).ToArray());
        bool askedLibrary = false;
        ManualImportPlan tooMany = await ManualImportPlanner.PlanAsync(new ManualImportRequest(new[] { fixture.Source }),
            new ManualImportLimits(3, long.MaxValue, long.MaxValue), fixture.Downloads,
            _ => { askedLibrary = true; return Task.FromResult(ManualImportKnownMedia.Empty); }, null, default);
        Assert.Equal(ManualImportPlanStatus.TooManyFiles, tooMany.Status);
        Assert.All(tooMany.Items, item => Assert.Null(item.Sha256));
        Assert.False(askedLibrary);

        ManualImportPlan tooLarge = await fixture.PlanAsync(limits: new ManualImportLimits(100, Png.Length * 2, long.MaxValue));
        Assert.Equal(ManualImportPlanStatus.BatchTooLarge, tooLarge.Status);

        ManualImportPlan oneTooLarge = await fixture.PlanAsync(new ManualImportRequest(new[] { fixture.Write("big.png", new byte[64]), fixture.Write("ok.png", Png) }),
            new ManualImportLimits(100, long.MaxValue, 32));
        Assert.Equal(ManualImportDisposition.TooLarge, oneTooLarge.Items.Single(item => item.Name == "big.png").Disposition);
        Assert.Equal(ManualImportDisposition.New, oneTooLarge.Items.Single(item => item.Name == "ok.png").Disposition);
    }

    [Fact]
    public async Task TheDownloadFolderIsNeverImportedAndAMissingRootIsUnreadable()
    {
        using Fixture fixture = new();
        string inside = Path.Combine(fixture.Downloads, "4chan", "g", "1", "x.png");
        Directory.CreateDirectory(Path.GetDirectoryName(inside)!);
        File.WriteAllBytes(inside, Png);
        fixture.Write("y.png", Jpg);
        // A selected parent of the download folder is walked, but the download folder itself is pruned.
        ManualImportPlan plan = await fixture.PlanAsync(new ManualImportRequest(new[] { fixture.Temp.Path, inside, Path.Combine(fixture.Source, "gone.png") }));
        Assert.DoesNotContain(plan.Items, item => item.SourcePath.StartsWith(fixture.Downloads, StringComparison.Ordinal) && item.Disposition != ManualImportDisposition.Skipped);
        Assert.Equal(ManualImportDisposition.Skipped, plan.Items.Single(item => item.SourcePath == inside).Disposition);
        Assert.Equal(ManualImportDisposition.New, plan.Items.Single(item => item.Name == "y.png").Disposition);
        Assert.Equal(ManualImportDisposition.Unreadable, plan.Items.Single(item => item.Name == "gone.png").Disposition);
    }

    private static void MakeFifo(string path)
    {
        using System.Diagnostics.Process process = System.Diagnostics.Process.Start(
            new System.Diagnostics.ProcessStartInfo("mkfifo") { ArgumentList = { path }, RedirectStandardError = true })!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    // A reader blocked in open(2) on a FIFO is released by a read-write open (which never blocks on Linux).
    private static void ReleaseFifo(string path)
    {
        try { File.OpenHandle(path, FileMode.Open, FileAccess.ReadWrite).Dispose(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    [Fact]
    public async Task APipeWithAMediaNameIsNeverOpenedByTheCheckAndIsLeftOut()
    {
        if (!OperatingSystem.IsLinux()) return; // mkfifo is a Unix tool; other systems have no such entry in a folder.
        using Fixture fixture = new();
        fixture.Write("ok.png", Png);
        string pipe = Path.Combine(fixture.Source, "pipe.png");
        MakeFifo(pipe);
        try
        {
            ManualImportPlan folder = await fixture.PlanAsync().WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal(ManualImportDisposition.Unsupported, folder.Items.Single(item => item.Name == "pipe.png").Disposition);
            Assert.Equal(ManualImportDisposition.New, folder.Items.Single(item => item.Name == "ok.png").Disposition);
            Assert.Equal(1, folder.ImportableFiles);

            // Selected directly (a drop of the pipe itself) it is left out the same way.
            ManualImportPlan single = await fixture.PlanAsync(new ManualImportRequest(new[] { pipe })).WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal(ManualImportDisposition.Unsupported, single.Items.Single().Disposition);
            Assert.Equal(0, single.ImportableFiles);
        }
        finally { ReleaseFifo(pipe); }
    }

    [Fact]
    public async Task ASourceReplacedByAPipeAfterTheCheckFailsAsChangedWithoutBlocking()
    {
        if (!OperatingSystem.IsLinux()) return;
        using Fixture fixture = new();
        string a = fixture.Write("a.png", Png);
        fixture.Write("b.jpg", Jpg);
        ManualImportPlan plan = await fixture.PlanAsync();
        File.Delete(a);
        MakeFifo(a);
        try
        {
            using ProfileAdmissionToken admission = fixture.Lease.Admission.EnterStoreWriter();
            ManualImportResult result = await fixture.Executor().ExecuteAsync(plan, new ManualImportOptions("X", Array.Empty<string>()),
                fixture.Downloads, admission, null, default).WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal(ManualImportFailure.Changed, result.Batch.Items.Single(item => item.Name == "a.png").Failure);
            Assert.Equal(ManualImportItemState.Committed, result.Batch.Items.Single(item => item.Name == "b.jpg").State);
        }
        finally { ReleaseFifo(a); }
    }

    [Fact]
    public async Task PathsAreComparedWithoutCaseOnCaseInsensitiveFileSystemsAndExactlyOtherwise()
    {
        using Fixture fixture = new();
        string inside = Path.Combine(fixture.Downloads, "4chan", "g", "1", "x.png");
        Directory.CreateDirectory(Path.GetDirectoryName(inside)!);
        File.WriteAllBytes(inside, Png);
        // The same download folder spelled in another case (what a case-insensitive volume accepts as the same folder).
        string shouted = Path.Combine(fixture.Temp.Path, "DOWNLOADS");
        Task<ManualImportPlan> Plan(bool? ignoreCase, string root) => ManualImportPlanner.PlanAsync(new ManualImportRequest(new[] { fixture.Temp.Path, inside }),
            ManualImportLimits.Default, root, _ => Task.FromResult(ManualImportKnownMedia.Empty), null, default, ignoreCase);

        ManualImportPlan insensitive = await Plan(true, shouted);
        Assert.DoesNotContain(insensitive.Items, item => item.Disposition != ManualImportDisposition.Skipped && item.SourcePath.StartsWith(fixture.Downloads, StringComparison.Ordinal));
        Assert.Equal(ManualImportDisposition.Skipped, insensitive.Items.Single(item => item.SourcePath == inside).Disposition);
        // Exact comparison keeps the other spelling a different folder: its content would be walked and planned.
        ManualImportPlan exact = await Plan(false, shouted);
        Assert.Contains(exact.Items, item => item.SourcePath.StartsWith(fixture.Downloads, StringComparison.Ordinal) && item.Disposition == ManualImportDisposition.New);
        // The real spelling is protected either way.
        Assert.DoesNotContain((await Plan(false, fixture.Downloads)).Items, item => item.SourcePath.StartsWith(fixture.Downloads, StringComparison.Ordinal) && item.Disposition == ManualImportDisposition.New);

        // The same file named twice in two spellings is one item on a case-insensitive file system.
        string photo = fixture.Write("Photo.png", Png), other = fixture.Write("photo.png", Jpg);
        ManualImportRequest both = new(new[] { photo, other });
        Task<ManualImportPlan> Both(bool? ignoreCase) => ManualImportPlanner.PlanAsync(both, ManualImportLimits.Default, fixture.Downloads,
            _ => Task.FromResult(ManualImportKnownMedia.Empty), null, default, ignoreCase);
        Assert.Single((await Both(true)).Items);
        Assert.Equal(2, (await Both(false)).Items.Count);
        // The default follows the platform.
        Assert.Equal(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS(), ManualImportPlanner.CaseInsensitiveFileSystem);
    }

    [Fact]
    public async Task ACancelledCheckThrowsAndAnIncompleteIndexIsReported()
    {
        using Fixture fixture = new();
        fixture.Write("a.png", Png);
        using CancellationTokenSource cancel = new();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.PlanAsync(token: cancel.Token));
        ManualImportPlan plan = await fixture.PlanAsync(known: new ManualImportKnownMedia(new Dictionary<string, int>(), complete: false));
        Assert.False(plan.DuplicateCheckComplete);
        Assert.Equal(ManualImportDisposition.New, Assert.Single(plan.Items).Disposition);
    }

    // ---- Executor ----

    [Fact]
    public async Task ImportCopiesOnlyNewFilesUnderItemNamesAndLeavesSourcesUntouched()
    {
        using Fixture fixture = new();
        string a = fixture.Write("a.png", Png), b = fixture.Write("b.jpg", Jpg), twin = fixture.Write("twin.png", Png);
        DateTime stamp = File.GetLastWriteTimeUtc(a);
        ManualImportPlan plan = await fixture.PlanAsync();
        using ProfileAdmissionToken admission = fixture.Lease.Admission.EnterStoreWriter();

        ManualImportResult result = await fixture.Executor().ExecuteAsync(plan, new ManualImportOptions("Holiday", new[] { "cat", "Cat", "dog" }),
            fixture.Downloads, admission, null, default);

        ManualImportBatch batch = result.Batch;
        Assert.Equal((2, 1, 0), (result.Copied, result.Linked, result.Failed));
        Assert.Equal(ManualImportBatchState.Completed, batch.State);
        Assert.Equal(new[] { "cat", "dog" }, batch.Tags);
        Assert.False(batch.TagsApplied);
        Assert.Equal(ManualImportIdentity.BatchDirectory(fixture.Downloads, batch.Id), batch.Directory);
        Assert.StartsWith(Path.Combine(fixture.Downloads, "meowchan-import") + Path.DirectorySeparatorChar, batch.Directory);
        // Sources are only read.
        Assert.Equal(Png, File.ReadAllBytes(a)); Assert.Equal(Jpg, File.ReadAllBytes(b)); Assert.Equal(Png, File.ReadAllBytes(twin));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(a));

        MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(batch.Directory);
        Assert.Equal(MediaManifestStatus.Available, manifest.Status);
        foreach (ManualImportItem item in batch.Items.Where(item => item.State == ManualImportItemState.Committed))
        {
            MediaAssetReference asset = manifest.FindById(item.AssetId!)!;
            Assert.Equal(item.RequestedFileName, asset.RequestedFileName);
            Assert.Equal(item.Id.ToString("N") + item.Extension, Path.GetFileName(asset.Path));
            Assert.Equal(MediaStore.LocalImportSourceUrl, asset.SourceUrl);
            Assert.Equal(item.Name, asset.OriginalFileName);
            Assert.Equal(item.Sha256, asset.Sha256);
        }
        Assert.DoesNotContain(fixture.Source, File.ReadAllText(Path.Combine(batch.Directory, ".meowchan-manifest.json")));
        Assert.Equal(2, Directory.GetFiles(batch.Directory).Count(path => !Path.GetFileName(path).StartsWith('.')));
        Assert.Equal(ManualImportItemState.Duplicate, batch.Items.Single(item => item.Name == "twin.png").State);
    }

    private static async Task<ManualImportKnownMedia> KnownFromImportsAsync(Fixture fixture)
    {
        (IReadOnlyList<MediaLibraryEntry> entries, _) = await ManualImportMediaProjection.EntriesAsync(fixture.Store.Read(),
            (directory, token) => MediaAssetReader.OpenAsync(directory, token));
        return ManualImportKnownMedia.From(new MediaLibrarySnapshot(entries, Array.Empty<MediaLibraryThreadState>(), Array.Empty<string>(), true));
    }

    private static async Task<ManualImportBatch> ImportAsync(Fixture fixture, ManualImportPlan plan, string name)
    {
        using ProfileAdmissionToken admission = fixture.Lease.Admission.EnterStoreWriter();
        return (await fixture.Executor().ExecuteAsync(plan, new ManualImportOptions(name, Array.Empty<string>()), fixture.Downloads, admission, null, default)).Batch;
    }

    [Fact]
    public async Task ADeletedManagedCopyIsCopiedAgainEvenWithMatchingManifestMetadata()
    {
        using Fixture fixture = new();
        string original = fixture.Write("a.png", Png);
        ManualImportBatch first = await ImportAsync(fixture, await fixture.PlanAsync(), "First");
        MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(first.Directory);
        File.Delete(manifest.GetPage().Single().Path); // Manifest record and catalog stay, the bytes are gone.
        Assert.True(File.Exists(original));

        ManualImportPlan plan = await fixture.PlanAsync(known: await KnownFromImportsAsync(fixture));
        ManualImportCandidate candidate = Assert.Single(plan.Items);
        Assert.Equal(ManualImportDisposition.New, candidate.Disposition);
        ManualImportBatch second = await ImportAsync(fixture, plan, "Second");
        Assert.Equal(ManualImportItemState.Committed, Assert.Single(second.Items).State);
        Assert.Equal(Png, File.ReadAllBytes((await MediaAssetReader.OpenAsync(second.Directory)).GetPage().Single().Path));
    }

    [Fact]
    public async Task AVerifiedExistingCopyStillLinksTheDuplicateWithoutCopying()
    {
        using Fixture fixture = new();
        fixture.Write("a.png", Png);
        await ImportAsync(fixture, await fixture.PlanAsync(), "First");
        ManualImportPlan plan = await fixture.PlanAsync(known: await KnownFromImportsAsync(fixture));
        ManualImportCandidate candidate = Assert.Single(plan.Items);
        Assert.Equal(ManualImportDisposition.AlreadyInLibrary, candidate.Disposition);
        Assert.False(candidate.ExistingUnverified);
        ManualImportBatch second = await ImportAsync(fixture, plan, "Second");
        Assert.Equal(ManualImportItemState.Duplicate, Assert.Single(second.Items).State);
        Assert.False(Directory.Exists(second.Directory) && Directory.GetFiles(second.Directory).Any(path => !Path.GetFileName(path).StartsWith('.')));
    }

    [Fact]
    public async Task ASameSelectionTwinIsCopiedWhenTheFirstCopyFails()
    {
        using Fixture fixture = new();
        string a = fixture.Write("a.png", Png), b = fixture.Write("b.png", Png);
        ManualImportPlan plan = await fixture.PlanAsync();
        ManualImportCandidate firstSource = plan.New.Single();
        File.WriteAllBytes(firstSource.SourcePath, Png.Concat(new byte[] { 42 }).ToArray()); // The first source changed after the check.
        ManualImportBatch batch = await ImportAsync(fixture, plan, "Twins");
        Assert.Equal(2, batch.Items.Count);
        Assert.Equal(ManualImportFailure.Changed, batch.Items.Single(item => item.Failure != null).Failure);
        ManualImportItem copied = batch.Items.Single(item => item.State == ManualImportItemState.Committed);
        Assert.Equal(Sha(Png), copied.Sha256);
        Assert.Equal(Png, File.ReadAllBytes((await MediaAssetReader.OpenAsync(batch.Directory)).FindById(copied.AssetId!)!.Path));
    }

    [Fact]
    public async Task FiftyNewImportsLinkTheirFiftySameSelectionTwinsInOrder()
    {
        using Fixture fixture = new();
        string[] fresh = Enumerable.Range(0, 50).Select(i => fixture.Write($"new-{i:D2}.png", [.. Png, (byte)i])).ToArray();
        string[] twins = Enumerable.Range(0, 50).Select(i => fixture.Write($"twin-{i:D2}.png", [.. Png, (byte)i])).ToArray();
        ManualImportPlan plan = await fixture.PlanAsync(new ManualImportRequest([.. fresh, .. twins]));
        Assert.All(plan.Items.Take(50), item => Assert.Equal(ManualImportDisposition.New, item.Disposition));
        Assert.All(plan.Items.Skip(50), item => Assert.Equal(ManualImportDisposition.DuplicateInSelection, item.Disposition));

        ManualImportBatch batch = await ImportAsync(fixture, plan, "Fifty pairs");
        Assert.Equal(100, batch.Items.Count);
        Assert.All(batch.Items.Take(50), item => Assert.Equal(ManualImportItemState.Committed, item.State));
        Assert.All(batch.Items.Skip(50), item => Assert.Equal(ManualImportItemState.Duplicate, item.State));
        Assert.Equal(batch.Items.Take(50).Select(item => item.Sha256), batch.Items.Skip(50).Select(item => item.Sha256));
        Assert.Equal(plan.Items.Select(item => item.Name), batch.Items.Select(item => item.Name));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReplacementTwinsBecomeLinkTargetsAndUnstartedTwinsAreOmitted(bool cancel)
    {
        using Fixture fixture = new();
        string first = fixture.Write("a.png", Png);
        string other = fixture.Write("b.jpg", Jpg);
        string replacement = fixture.Write("c.png", Png);
        string laterTwin = fixture.Write("d.png", Png);
        string otherTwin = fixture.Write("e.jpg", Jpg);
        ManualImportPlan plan = await fixture.PlanAsync(new ManualImportRequest([first, other, replacement, laterTwin, otherTwin]));
        File.WriteAllBytes(first, [.. Png, 42]);

        using CancellationTokenSource cancellation = new();
        using ProfileAdmissionToken admission = fixture.Lease.Admission.EnterStoreWriter();
        ManualImportResult result = await fixture.Executor().ExecuteAsync(plan, new ManualImportOptions("Replacement", []),
            fixture.Downloads, admission, new SynchronousProgress<ManualImportCopyProgress>(progress =>
            {
                if (cancel && progress.FilesDone == 1) cancellation.Cancel();
            }), cancellation.Token);

        Assert.Equal(cancel, result.Batch.Cancelled);
        Assert.Equal(ManualImportFailure.Changed, result.Batch.Items[0].Failure);
        if (cancel)
            Assert.Equal(["a.png"], result.Batch.Items.Select(item => item.Name));
        else
        {
            Assert.Equal([ManualImportItemState.Failed, ManualImportItemState.Committed, ManualImportItemState.Committed,
                ManualImportItemState.Duplicate, ManualImportItemState.Duplicate], result.Batch.Items.Select(item => item.State));
            Assert.Equal(2, result.Copied);
            Assert.Equal(2, result.Linked);
        }
    }

    [Fact]
    public async Task AChangedSourceFailsAloneAndAForeignFileAtTheDestinationIsNeverOverwritten()
    {
        using Fixture fixture = new();
        string a = fixture.Write("a.png", Png);
        fixture.Write("b.jpg", Jpg);
        ManualImportPlan plan = await fixture.PlanAsync();
        File.WriteAllBytes(a, Png.Concat(new byte[] { 42 }).ToArray()); // Changed after the check.
        using ProfileAdmissionToken admission = fixture.Lease.Admission.EnterStoreWriter();
        ManualImportExecutor executor = fixture.Executor();
        ManualImportResult result = await executor.ExecuteAsync(plan, new ManualImportOptions("X", Array.Empty<string>()), fixture.Downloads, admission, null, default);
        Assert.Equal(ManualImportFailure.Changed, result.Batch.Items.Single(item => item.Name == "a.png").Failure);
        Assert.Equal(ManualImportItemState.Committed, result.Batch.Items.Single(item => item.Name == "b.jpg").State);
        Assert.True(result.Batch.TagsApplied); // No tags requested.
        Assert.Empty(Directory.GetFiles(result.Batch.Directory, "*.part"));

        // A foreign file already at an item's destination stays; the copy gets a conflict name.
        MediaStore store = new();
        string directory = Path.Combine(fixture.Temp.Path, "conflict");
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, "item.png"), Jpg);
        await using MemoryStream source = new(Png);
        MediaCommitResult committed = await store.CommitLocalFileAsync(directory, "item.png", "item", "x.png", source, Sha(Png), Png.Length, default);
        Assert.Equal(Jpg, File.ReadAllBytes(Path.Combine(directory, "item.png")));
        Assert.NotEqual(Path.Combine(directory, "item.png"), committed.Path);
        Assert.Equal(Png, File.ReadAllBytes(committed.Path));
        // A retry of the same item with the same bytes reuses the published file.
        await using MemoryStream again = new(Png);
        MediaCommitResult retried = await store.CommitLocalFileAsync(directory, "item.png", "item", "x.png", again, Sha(Png), Png.Length, default);
        Assert.True(retried.Reused);
        Assert.Equal(committed.AssetId, retried.AssetId);
    }

    [Fact]
    public async Task CancellationStopsAfterTheCurrentFileAndKeepsWhatIsFinished()
    {
        using Fixture fixture = new();
        for (int index = 0; index < 4; index++) fixture.Write($"f{index}.png", Png.Append((byte)index).ToArray());
        ManualImportPlan plan = await fixture.PlanAsync();
        using CancellationTokenSource cancel = new();
        using ProfileAdmissionToken admission = fixture.Lease.Admission.EnterStoreWriter();
        ManualImportResult result = await fixture.Executor().ExecuteAsync(plan, new ManualImportOptions("X", new[] { "t" }), fixture.Downloads, admission,
            new SynchronousProgress<ManualImportCopyProgress>(progress => { if (progress.FilesDone == 1) cancel.Cancel(); }), cancel.Token);
        Assert.True(result.Batch.Cancelled);
        Assert.Equal(ManualImportBatchState.Completed, result.Batch.State);
        Assert.Equal(ManualImportItemState.Committed, Assert.Single(result.Batch.Items).State);
        Assert.False(result.Batch.TagsApplied);
        Assert.Single(Directory.GetFiles(result.Batch.Directory).Where(path => !Path.GetFileName(path).StartsWith('.')));
    }

    [Fact]
    public async Task AnInterruptedBatchIsCompletedFromItsManifestBeforeTheNextImport()
    {
        using Fixture fixture = new();
        fixture.Write("a.png", Png);
        fixture.Write("b.jpg", Jpg);
        ManualImportPlan plan = await fixture.PlanAsync();
        ManualImportExecutor crashing = fixture.Executor();
        // The stop lands after both files were published but before the catalog recorded them.
        crashing.BeforeCatalogUpdateForTests = _ => throw new IOException("simulated stop");
        using ProfileAdmissionToken admission = fixture.Lease.Admission.EnterStoreWriter();
        await Assert.ThrowsAsync<IOException>(() => crashing.ExecuteAsync(plan, new ManualImportOptions("X", Array.Empty<string>()),
            fixture.Downloads, admission, null, default));
        ManualImportCatalogSnapshot catalog = fixture.Store.Read();
        ManualImportBatch interrupted = Assert.Single(catalog.Batches);
        Assert.Equal(ManualImportBatchState.Copying, interrupted.State);
        Assert.All(interrupted.Items, item => Assert.Equal(ManualImportItemState.Planned, item.State));
        // A third planned item never reached the folder.
        ManualImportItem unpublished = new(Guid.NewGuid(), ManualImportItemState.Planned, Sha(Webm), Webm.Length, "c.webm", SavedMediaKind.Video, ".webm");
        fixture.Store.PutBatchAdmitted(interrupted with { Items = interrupted.Items.Append(unpublished).ToArray() }, catalog.Revision, admission);

        Assert.Equal(1, await fixture.Executor().FinishInterruptedAsync(admission, default));
        ManualImportBatch finished = Assert.Single(fixture.Store.Read().Batches);
        Assert.Equal(ManualImportBatchState.Completed, finished.State);
        MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(finished.Directory);
        Assert.Equal(2, finished.Count(ManualImportItemState.Committed));
        Assert.All(finished.Items.Where(item => item.State == ManualImportItemState.Committed), item => Assert.NotNull(manifest.FindById(item.AssetId!)));
        Assert.Equal(ManualImportFailure.Interrupted, finished.Find(unpublished.Id)!.Failure);
        Assert.Equal(0, await fixture.Executor().FinishInterruptedAsync(admission, default));
    }

    [Fact]
    public async Task InterruptedImportWaitsForItsSavedVolumeWhileOtherImportsContinue()
    {
        using Fixture fixture = new();
        fixture.Write("a.webm", Webm);
        ManualImportPlan plan = await fixture.PlanAsync();
        ManualImportExecutor crashing = fixture.Executor();
        crashing.BeforeCatalogUpdateForTests = _ => throw new IOException("simulated stop after manifest publication");
        ManualImportOptions bound = new("Video", [])
        {
            SourceUrl = new Uri("https://example.test/video"),
            TargetVolume = new(ManualImportIdentity.ImportRoot(fixture.Downloads), _ => "volume-a")
        };
        using ProfileAdmissionToken admission = fixture.Lease.Admission.EnterStoreWriter();
        await Assert.ThrowsAsync<IOException>(() => crashing.ExecuteAsync(plan, bound, fixture.Downloads, admission, null, default));

        ManualImportCatalogStore reopened = new(fixture.Profile, fixture.Lease);
        ManualImportBatch interrupted = Assert.Single(reopened.Read().Batches);
        ManualImportItem planned = Assert.Single(interrupted.Items);
        Assert.Equal("volume-a", interrupted.TargetVolume);
        Assert.Equal(ManualImportBatchState.Copying, interrupted.State);
        Assert.Equal(ManualImportItemState.Planned, planned.State);
        Assert.Equal(new ProfilePartFormat(2, "1.2.0", "1.2.0"),
            ProfileManifest.Inspect(fixture.Profile)[ManualImportCatalogStore.FileName]);
        MediaAssetSnapshot original = await MediaAssetReader.OpenAsync(interrupted.Directory);
        MediaAssetReference committed = Assert.Single(original.GetPage());

        string offline = Path.Combine(fixture.Temp.Path, "unmounted");
        Directory.Move(fixture.Downloads, offline);
        string? visibleVolume = null;
        ManualImportExecutor recovery = new(reopened, new MediaStore(), freeSpace: _ => null,
            readRecoveryVolume: _ => visibleVolume);
        Assert.Equal(0, await recovery.FinishInterruptedAsync(admission, default));
        Assert.False(Directory.Exists(interrupted.Directory));
        Assert.Equal(ManualImportBatchState.Copying, reopened.Read().Find(interrupted.Id)!.State);

        // A replacement may expose the old directory but must not be used to cancel or clean the old receipt.
        visibleVolume = "volume-b";
        Directory.CreateDirectory(interrupted.Directory);
        string foreignPart = Path.Combine(interrupted.Directory, ".meowchan-media-" + Guid.NewGuid().ToString("N") + ".part");
        File.WriteAllText(foreignPart, "foreign");
        string secondRoot = Path.Combine(fixture.Temp.Path, "other-downloads");
        ManualImportResult second = await recovery.ExecuteAsync(plan, new ManualImportOptions("Other", []),
            secondRoot, admission, null, default);
        Assert.Equal(1, second.Copied);
        ManualImportCatalogSnapshot mixed = new ManualImportCatalogStore(fixture.Profile, fixture.Lease).Read();
        Assert.Null(mixed.Find(second.Batch.Id)!.TargetVolume);
        ManualImportBatch waiting = mixed.Find(interrupted.Id)!;
        Assert.Equal(ManualImportBatchState.Copying, waiting.State);
        Assert.Null(waiting.CompletedAtUtc);
        Assert.Equal(planned, Assert.Single(waiting.Items));
        Assert.Equal("foreign", File.ReadAllText(foreignPart));

        Directory.Move(fixture.Downloads, Path.Combine(fixture.Temp.Path, "replacement"));
        Directory.Move(offline, fixture.Downloads);
        visibleVolume = "volume-a";
        Assert.Equal(1, await recovery.FinishInterruptedAsync(admission, default));
        ManualImportBatch restored = reopened.Read().Find(interrupted.Id)!;
        Assert.Equal(ManualImportBatchState.Completed, restored.State);
        ManualImportItem recovered = Assert.Single(restored.Items);
        Assert.Equal(ManualImportItemState.Committed, recovered.State);
        Assert.Equal(committed.AssetId, recovered.AssetId);
        Assert.Equal(Webm, File.ReadAllBytes(committed.Path));
        Assert.Equal(0, await recovery.FinishInterruptedAsync(admission, default));
    }

    [Fact]
    public async Task ManifestFailureRollbackAndInterruptedRecoveryLeaveNoOrphanedMediaFiles()
    {
        using Fixture fixture = new();
        fixture.Write("a.png", Png);
        ManualImportPlan plan = await fixture.PlanAsync();
        MediaStore failingStore = new((source, destination, overwrite) =>
        {
            if (Path.GetFileName(destination) == MediaStore.ManifestFileName)
                throw new IOException("Synthetic manifest publication failure.");
            File.Move(source, destination, overwrite);
        });
        using ProfileAdmissionToken admission = fixture.Lease.Admission.EnterStoreWriter();

        ManualImportResult failed = await new ManualImportExecutor(fixture.Store, failingStore, freeSpace: _ => null)
            .ExecuteAsync(plan, new ManualImportOptions("Failed", Array.Empty<string>()), fixture.Downloads, admission, null, default);
        Assert.Equal(0, failed.Copied);
        Assert.Equal(ManualImportFailure.Store, Assert.Single(failed.Batch.Items).Failure);
        Assert.False(Directory.Exists(failed.Batch.Directory));
        Assert.False(Directory.Exists(ManualImportIdentity.ImportRoot(fixture.Downloads)));

        // Recovery after a hard stop between file move and manifest publication removes verified unpublished copies
        // and store temporary parts while preserving committed assets and foreign files.
        Guid batchId = Guid.NewGuid();
        string batchDir = ManualImportIdentity.BatchDirectory(fixture.Downloads, batchId);
        Directory.CreateDirectory(batchDir);
        ManualImportItem committedItem = new(Guid.NewGuid(), ManualImportItemState.Planned, Sha(Png), Png.Length, "a.png", SavedMediaKind.Image, ".png");
        ManualImportItem orphanedItem = new(Guid.NewGuid(), ManualImportItemState.Planned, Sha(Jpg), Jpg.Length, "b.jpg", SavedMediaKind.Image, ".jpg");
        await using (MemoryStream pngStream = new(Png))
            await new MediaStore().CommitLocalFileAsync(batchDir, committedItem.RequestedFileName, committedItem.MediaIdentifier,
                committedItem.Name, pngStream, committedItem.Sha256, committedItem.Length, default);
        string orphanedPath = Path.Combine(batchDir, orphanedItem.RequestedFileName);
        string tempPartPath = Path.Combine(batchDir, ".meowchan-media-" + Guid.NewGuid().ToString("N") + ".part");
        string foreignPath = Path.Combine(batchDir, "foreign.txt");
        File.WriteAllBytes(orphanedPath, Jpg);
        File.WriteAllBytes(tempPartPath, Webm);
        File.WriteAllText(foreignPath, "keep");

        ManualImportBatch interrupted = new(batchId, "Crash", DateTimeOffset.UtcNow, null, ManualImportBatchState.Copying,
            batchDir, "source", false, false, Array.Empty<string>(), true, new[] { committedItem, orphanedItem });
        fixture.Store.PutBatchAdmitted(interrupted, fixture.Store.Read().Revision, admission);

        Assert.Equal(1, await fixture.Executor().FinishInterruptedAsync(admission, default));
        ManualImportBatch recovered = fixture.Store.Read().Find(interrupted.Id)!;
        Assert.Equal(ManualImportBatchState.Completed, recovered.State);
        Assert.Equal(ManualImportItemState.Committed, recovered.Find(committedItem.Id)!.State);
        Assert.Equal(ManualImportFailure.Interrupted, recovered.Find(orphanedItem.Id)!.Failure);
        Assert.True(File.Exists(Path.Combine(batchDir, committedItem.RequestedFileName)));
        Assert.False(File.Exists(orphanedPath));
        Assert.False(File.Exists(tempPartPath));
        Assert.True(File.Exists(foreignPath));
    }

    [Fact]
    public async Task NotEnoughSpaceOrTotalLimitRefusesBeforeAnythingIsWritten()
    {
        using Fixture fixture = new();
        fixture.Write("a.png", Png);
        ManualImportPlan plan = await fixture.PlanAsync();
        using ProfileAdmissionToken admission = fixture.Lease.Admission.EnterStoreWriter();
        ManualImportException space = await Assert.ThrowsAsync<ManualImportException>(() => fixture.Executor(_ => Png.Length + 10L)
            .ExecuteAsync(plan, new ManualImportOptions("X", Array.Empty<string>(), ReserveBytes: 100), fixture.Downloads, admission, null, default));
        Assert.Equal(ManualImportError.NotEnoughSpace, space.Error);
        fixture.Store.MaximumTotalItems = 1;
        await fixture.Executor().ExecuteAsync(plan, new ManualImportOptions("X", Array.Empty<string>()), fixture.Downloads, admission, null, default);
        ManualImportException total = await Assert.ThrowsAsync<ManualImportException>(() => fixture.Executor()
            .ExecuteAsync(plan, new ManualImportOptions("Y", Array.Empty<string>()), fixture.Downloads, admission, null, default));
        Assert.Equal(ManualImportError.TooManyImportedFiles, total.Error);
        Assert.Single(fixture.Store.Read().Batches);
        Assert.Single(Directory.GetDirectories(ManualImportIdentity.ImportRoot(fixture.Downloads)));
        await Assert.ThrowsAsync<ManualImportException>(() => fixture.Executor()
            .ExecuteAsync(plan, new ManualImportOptions("  ", Array.Empty<string>()), fixture.Downloads, admission, null, default));
    }

    // ---- Media library and tags ----

    [Fact]
    public async Task ImportedFilesAreLooseTaggableMediaInTheIndexGalleryCacheAndTagStore()
    {
        using Fixture fixture = new();
        fixture.Write("a.png", Png);
        fixture.Write("b.jpg", Jpg);
        ManualImportPlan plan = await fixture.PlanAsync();
        using ProfileAdmissionToken admission = fixture.Lease.Admission.EnterStoreWriter();
        ManualImportBatch batch = (await fixture.Executor().ExecuteAsync(plan, new ManualImportOptions("Holiday", new[] { "cat" }),
            fixture.Downloads, admission, null, default)).Batch;

        // No archive catalog at all: the index still shows the imports.
        MediaLibrarySnapshot index = await MediaLibraryIndexBuilder.BuildAsync(token => ArchiveReader.OpenAsync(fixture.Profile, token),
            MediaAssetReader.OpenAsync, readImportCatalog: () => fixture.Store.Read());
        Assert.True(index.Complete);
        Assert.Equal(2, index.Entries.Count);
        Assert.All(index.Entries, entry =>
        {
            Assert.Equal(MediaLibraryPresence.Present, entry.Presence);
            Assert.True(ManualImportIdentity.IsImportThread(entry.Thread));
            Assert.Equal("Holiday", entry.ThreadTitle);
            Assert.NotNull(entry.LocalSlot);
            Assert.IsType<MediaTagSubject.Local>(MediaTagSubjects.Of(entry));
        });
        IReadOnlyList<GalleryEntry> gallery = await MediaLibraryGallery.ResolveAsync(index.Entries, _ => throw new InvalidOperationException("no archive"),
            MediaAssetReader.OpenAsync, default, null, () => fixture.Store.Read());
        Assert.Equal(2, gallery.Count);
        Assert.All(gallery, entry => Assert.IsType<MediaTagSubject.Local>(MediaTagSubjects.Of(entry)));

        string cache = Path.Combine(fixture.Temp.Path, "media-index.json");
        MediaLibraryIndexCacheSync.Save(cache, index);
        MediaLibrarySnapshot cached = MediaLibraryIndexCacheSync.Load(cache)!;
        Assert.Equal(index.Entries.Select(entry => entry.ImportItemId), cached.Entries.Select(entry => entry.ImportItemId));
        // Imported files are a version 4 feature: a version 3 document never carries them and is no cache.
        string document = File.ReadAllText(cache);
        Assert.Contains("\"Im\":", document);
        File.WriteAllText(cache, document.Replace("\"Version\":4", "\"Version\":3"));
        Assert.Null(MediaLibraryIndexCacheSync.Load(cache));
        File.WriteAllText(cache, document);

        // Revalidation reads the import catalog and the batch manifest, never the archive.
        IReadOnlyList<MediaTagSubject> subjects = ManualImportExecutor.TagSubjects(batch);
        LocalMediaObservation[] observations = subjects.Cast<MediaTagSubject.Local>().Select(subject => subject.Observation).ToArray();
        Func<CancellationToken, Task<ArchiveReader>> noArchive = _ => throw new InvalidOperationException("archive opened");
        Assert.All(await LocalMediaTagRevalidation.CheckAsync(observations, noArchive, MediaAssetReader.OpenAsync, true, default, () => fixture.Store.Read()),
            check => Assert.Equal(LocalMediaCheck.Verified, check));
        Assert.All(await LocalMediaTagRevalidation.CheckAsync(observations, noArchive, MediaAssetReader.OpenAsync, true, default, null),
            check => Assert.Equal(LocalMediaCheck.Unreadable, check));

        PrivateTagStore tags = new(fixture.Profile, fixture.Lease);
        PrivateTagCommit commit = tags.DefineAndSetMediaSubjects("cat", subjects);
        Assert.Equal(2, commit.Snapshot.LocalAssignments.Count);
        Assert.All(observations, observation => Assert.True(commit.Snapshot.ResolveLocal(observation).IsRegistered));
        Assert.Equal(0, (await LocalMediaTagRevalidation.InspectAsync(commit.Snapshot, noArchive, MediaAssetReader.OpenAsync, default,
            () => fixture.Store.Read())).OrphanedFiles);

        // A changed copy is refused for a new tag, and a vanished batch is missing.
        ManualImportItem first = batch.Items.First(item => item.State == ManualImportItemState.Committed);
        File.WriteAllBytes(Path.Combine(batch.Directory, first.RequestedFileName), Webm);
        IReadOnlyList<LocalMediaCheck> changed = await LocalMediaTagRevalidation.CheckAsync(observations, noArchive, MediaAssetReader.OpenAsync, true, default,
            () => fixture.Store.Read());
        Assert.Contains(LocalMediaCheck.Changed, changed);
        Assert.Contains(LocalMediaCheck.Verified, changed);
        Assert.All(await LocalMediaTagRevalidation.CheckAsync(observations, noArchive, MediaAssetReader.OpenAsync, true, default,
            () => ManualImportCatalogSnapshot.Empty), check => Assert.Equal(LocalMediaCheck.Missing, check));
    }

    [Fact]
    public async Task ImportTagRevalidationScansTheBatchOnceAndKeepsTheFirstCommittedItemForEachAsset()
    {
        using Fixture fixture = new();
        for (int i = 0; i < 100; i++) fixture.Write($"file-{i:D3}.png", [.. Png, (byte)i]);
        ManualImportBatch batch = await ImportAsync(fixture, await fixture.PlanAsync(), "A hundred targets");
        LocalMediaObservation[] observations = ManualImportExecutor.TagSubjects(batch).Cast<MediaTagSubject.Local>()
            .Select(subject => subject.Observation).ToArray();
        Assert.Equal(100, observations.Length);
        var originalScan = new CountedImportItems(batch.Items);
        foreach (LocalMediaObservation observation in observations)
            Assert.NotNull(originalScan.FirstOrDefault(candidate => candidate.State == ManualImportItemState.Committed
                && candidate.AssetId == observation.AssetId));
        Assert.Equal(5_050, originalScan.Visits);

        var counted = new CountedImportItems(batch.Items);
        int manifestReads = 0;

        Assert.All(await Check(observations, batch with { Items = counted }), status => Assert.Equal(LocalMediaCheck.Verified, status));
        Assert.Equal(100, counted.Visits);
        Assert.Equal(1, manifestReads);

        var single = new CountedImportItems(batch.Items);
        Assert.Equal(LocalMediaCheck.Verified, Assert.Single(await Check([observations[0]], batch with { Items = single })));
        Assert.Equal(1, single.Visits);

        ManualImportItem first = batch.Items[0];
        ManualImportItem failed = first with { Id = Guid.NewGuid(), State = ManualImportItemState.Failed };
        ManualImportItem wrongSlot = first with { Id = Guid.NewGuid() };
        LocalMediaObservation[] repeated = [observations[0], observations[0]];
        Assert.All(await Check(repeated, batch with { Items = [failed, first, wrongSlot] }),
            status => Assert.Equal(LocalMediaCheck.Verified, status));
        Assert.All(await Check(repeated, batch with { Items = [failed, wrongSlot, first] }),
            status => Assert.Equal(LocalMediaCheck.NotLoose, status));
        Assert.All(await Check(repeated, batch with { Items = [failed] }),
            status => Assert.Equal(LocalMediaCheck.Missing, status));
        Assert.All(await Check(repeated, batch with { Directory = fixture.Source }),
            status => Assert.Equal(LocalMediaCheck.Missing, status));

        File.WriteAllBytes(Path.Combine(batch.Directory, first.RequestedFileName), new byte[first.Length]);
        Assert.All(await Check(repeated, batch), status => Assert.Equal(LocalMediaCheck.Changed, status));

        Task<IReadOnlyList<LocalMediaCheck>> Check(LocalMediaObservation[] targets, ManualImportBatch current) =>
            LocalMediaTagRevalidation.CheckAsync(targets, _ => throw new InvalidOperationException("archive opened"),
                (directory, token) => { manifestReads++; return MediaAssetReader.OpenAsync(directory, token); },
                verifyBytes: true, default, () => new ManualImportCatalogSnapshot(1, [current]));
    }

    private sealed class CountedImportItems(IReadOnlyList<ManualImportItem> items) : IReadOnlyList<ManualImportItem>
    {
        public int Visits { get; private set; }
        public int Count => items.Count;
        public ManualImportItem this[int index]
        {
            get { Visits++; return items[index]; }
        }
        public IEnumerator<ManualImportItem> GetEnumerator()
        {
            for (int index = 0; index < Count; index++) yield return this[index];
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public async Task UnchangedImportBatchesAreKeptByManifestIdentityAndNeverPinnedInTheCache()
    {
        using Fixture fixture = new();
        fixture.Write("a.png", Png);
        ManualImportPlan plan = await fixture.PlanAsync();
        using ProfileAdmissionToken admission = fixture.Lease.Admission.EnterStoreWriter();
        ManualImportBatch first = (await fixture.Executor().ExecuteAsync(plan, new ManualImportOptions("One", Array.Empty<string>()),
            fixture.Downloads, admission, null, default)).Batch;
        fixture.Write("b.jpg", Jpg);
        ManualImportBatch second = (await fixture.Executor().ExecuteAsync(await fixture.PlanAsync(request: new ManualImportRequest(new[] { Path.Combine(fixture.Source, "b.jpg") })),
            new ManualImportOptions("Two", Array.Empty<string>()), fixture.Downloads, admission, null, default)).Batch;
        int opens = 0;
        MediaManifestCache manifests = new((directory, token) => { opens++; return MediaAssetReader.OpenAsync(directory, token); }, identity: true);
        Task<MediaLibrarySnapshot> Build(MediaLibrarySnapshot? previous) => MediaLibraryIndexBuilder.BuildAsync(
            token => ArchiveReader.OpenAsync(fixture.Profile, token), manifests, previous, readImportCatalog: () => fixture.Store.Read());

        MediaLibrarySnapshot cold = await Build(null);
        Assert.Equal(2, cold.Entries.Count);
        Assert.Equal(2, opens);
        Assert.Equal(2, cold.ProviderManifests.Count);
        Assert.All(cold.ProviderManifests, state => Assert.NotNull(state.Identity));

        // Nothing changed: nothing is opened again, and the entries are the very same objects.
        manifests.Invalidate();
        MediaLibrarySnapshot warm = await Build(cold);
        Assert.Equal(2, opens);
        Assert.All(warm.Entries.Zip(cold.Entries), pair => Assert.Same(pair.Second, pair.First));
        Assert.True(MediaLibrarySnapshot.SameContent(cold, warm));

        List<MediaLibraryEntry> emitted = new();
        List<MediaLibraryManifestState> emittedManifests = new();
        int pages = 0;
        var projected = await ManualImportMediaProjection.EntriesAsync(fixture.Store.Read(), manifests, warm,
            emitEntry: emitted.Add, emitManifest: emittedManifests.Add, batchSize: 1,
            beforePage: _ => { pages++; return Task.CompletedTask; });
        Assert.Empty(projected.Entries);
        Assert.Empty(projected.Manifests);
        Assert.Equal(0, projected.Unreadable);
        Assert.Equal(2, pages);
        Assert.Equal(warm.Entries.OrderBy(entry => entry.Name), emitted.OrderBy(entry => entry.Name));
        Assert.Equal(warm.ProviderManifests.OrderBy(state => state.Directory), emittedManifests.OrderBy(state => state.Directory));
        Assert.Equal(2, opens);

        // The saved index carries the batch manifest identities, so a restart keeps them too.
        string cache = Path.Combine(fixture.Temp.Path, "media-index.json");
        MediaLibraryIndexCacheSync.Save(cache, warm);
        MediaLibrarySnapshot loaded = MediaLibraryIndexCacheSync.Load(cache)!;
        Assert.True(MediaLibrarySnapshot.SameContent(warm, loaded));
        manifests.Invalidate();
        await Build(loaded);
        Assert.Equal(2, opens);

        // A manifest that changed is read again (and only that one).
        string manifestPath = Path.Combine(first.Directory, MediaStore.ManifestFileName);
        File.AppendAllText(manifestPath, " ");
        manifests.Invalidate();
        MediaLibrarySnapshot after = await Build(warm);
        Assert.Equal(3, opens);
        Assert.Equal(2, after.Entries.Count);
        Assert.All(after.Entries, entry => Assert.Equal(MediaLibraryPresence.Present, entry.Presence));
        Assert.Equal(2, after.ProviderManifests.Count);

        // A renamed batch changes what its entries derive from the catalog: they are rebuilt, not kept stale.
        ManualImportCatalogSnapshot catalog = fixture.Store.Read();
        fixture.Store.PutBatchAdmitted(second with { Name = "Renamed" }, catalog.Revision, admission);
        manifests.Invalidate();
        MediaLibrarySnapshot renamed = await Build(after);
        Assert.Contains(renamed.Entries, entry => entry.ThreadTitle == "Renamed");

        emitted.Clear();
        var unbatched = await ManualImportMediaProjection.EntriesAsync(fixture.Store.Read(), manifests, after,
            emitEntry: emitted.Add, batchSize: 0, beforePage: _ => throw new InvalidOperationException("Paging is disabled."));
        Assert.Empty(unbatched.Entries);
        Assert.Equal(0, unbatched.Unreadable);
        Assert.Equal(renamed.Entries.OrderBy(entry => entry.Name), emitted.OrderBy(entry => entry.Name));

        // Pinning: the index build never keeps a batch manifest in the page's cache.
        Assert.Equal(0, KeptCount(manifests));
    }

    private static int KeptCount(MediaManifestCache cache) =>
        ((System.Collections.IDictionary)typeof(MediaManifestCache).GetField("_slots", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .GetValue(cache)!).Count;

    private sealed class SynchronousProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
