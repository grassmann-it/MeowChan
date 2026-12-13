using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using MeowChan.Lifecycle;
using MeowChan.Persistence;
using Microsoft.Data.Sqlite;

namespace MeowChan.Tests;

public sealed class ManagedMediaStoreTests
{
    private const string CrashProfile = "MEOWCHAN_MANAGED_MEDIA_TEST_CRASH_PROFILE";
    private const string CrashTarget = "MEOWCHAN_MANAGED_MEDIA_TEST_CRASH_TARGET";
    private const string CrashRevision = "MEOWCHAN_MANAGED_MEDIA_TEST_CRASH_REVISION";
    private const string CrashAcknowledgement = "managed-purge-probe.txt";

    [Fact]
    public async Task ParkRestoreAndPurgeKeepAnIndependentSharedOriginalAndRejectReplayedIntent()
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        string original = Path.Combine(temp.Path, "original.bmp");
        byte[] bytes = ManagedMediaBmpCodecTests.Bmp();
        File.WriteAllBytes(original, bytes);
        Guid operation = Guid.NewGuid();
        ManagedMediaEntry parked;
        using (ProfileLease lease = Ready(profile))
        using (ProfileAdmissionToken writer = lease.Admission.EnterOrdinaryWriter())
        {
            ManagedMediaStore store = new(lease);
            using FileStream source = File.OpenRead(original);
            ManagedMediaEntry imported = await store.ImportAsync(source, "original.bmp", "image/bmp", bytes.Length,
                Sha(bytes), writer, sourceReference: "existing-item", operationId: operation);
            Assert.Equal(operation, imported.Id);
            Assert.Equal(imported, await Add(store, bytes, writer, operation, "existing-item"));
            await Assert.ThrowsAsync<InvalidDataException>(() => Add(store, bytes, writer, operation, "another-item"));
            await Assert.ThrowsAsync<ManagedMediaRevisionException>(() => store.PurgeAsync(imported.Id, imported.Revision, writer));
            parked = await store.ParkAsync(imported.Id, imported.Revision, writer);
            Assert.Empty(await store.ListAsync(trashed: false));
            await Assert.ThrowsAsync<ManagedMediaRevisionException>(() => store.OpenOriginalAsync(parked.Id, parked.Revision));
        }

        using (ProfileLease lease = Ready(profile))
        using (ProfileAdmissionToken writer = lease.Admission.EnterOrdinaryWriter())
        {
            ManagedMediaStore store = new(lease);
            Assert.Equal(parked, Assert.Single(await store.ListAsync(trashed: true)));
            ManagedMediaEntry restored = await store.RestoreAsync(parked.Id, parked.Revision, writer);
            Assert.Equal(bytes, await Original(store, restored));
            parked = await store.ParkAsync(restored.Id, restored.Revision, writer);
            ManagedMediaChange result = await store.PurgeAsync(parked.Id, parked.Revision, writer);
            Assert.Null(result.Entry);
            Assert.True(result.DatabaseBytesAfter < result.DatabaseBytesBefore);
            Assert.Empty(await store.ListAsync(trashed: true));
            await Assert.ThrowsAsync<InvalidOperationException>(() => Add(store, bytes, writer, operation, "existing-item"));
        }
        Assert.Equal(bytes, File.ReadAllBytes(original));
    }

    [Fact]
    public async Task CompressionReclaimsClosedDatabaseBytesAndRestoresExactPayloadAfterRestart()
    {
        using TempDirectory temp = new();
        byte[] original = ManagedMediaBmpCodecTests.Bmp(topDown: true);
        ManagedMediaEntry compressed;
        using (ProfileLease lease = Ready(temp.Path))
        using (ProfileAdmissionToken writer = lease.Admission.EnterOrdinaryWriter())
        {
            ManagedMediaStore store = new(lease);
            ManagedMediaEntry initial = await Add(store, original, writer);
            ManagedMediaCompressionPreview preview = await store.PreviewCompressionAsync(initial.Id, initial.Revision);
            Assert.True(preview.CanCompress);
            Assert.True(preview.EstimatedNetSavings > 0);
            Assert.True(preview.TemporaryBytes > preview.CompressedLength);
            ManagedMediaChange change = await store.CompressAsync(initial.Id, initial.Revision, writer);
            compressed = Assert.IsType<ManagedMediaEntry>(change.Entry);
            Assert.True(compressed.IsCompressed);
            Assert.Equal(initial.Sha256, compressed.Sha256);
            Assert.True(change.DatabaseBytesAfter < change.DatabaseBytesBefore);
            Assert.False(File.Exists(Path.Combine(temp.Path, ManagedMediaDatabase.FileName + "-journal")));
            await Assert.ThrowsAsync<ManagedMediaRevisionException>(() => store.ParkAsync(initial.Id, initial.Revision, writer));
        }
        using ProfileLease reopened = Ready(temp.Path);
        ManagedMediaStore fresh = new(reopened);
        Assert.Equal(compressed, Assert.Single(await fresh.ListAsync(trashed: false)));
        Assert.Equal(original, await Original(fresh, compressed));
    }

    [Fact]
    public async Task FirstTinyImportRequiresSpaceForTheDatabaseAndJournalBeforeCreatingEither()
    {
        using TempDirectory folder = new();
        using ProfileLease lease = Ready(folder.Path);
        using ProfileAdmissionToken writer = lease.Admission.EnterOrdinaryWriter();
        byte[] png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aNSsAAAAASUVORK5CYII=");
        const long reserve = 5 * 1024 * 1024;
        const long offered = 20 * 1024;
        ManagedMediaStore store = new(lease, () => reserve) { FreeBytesForTests = () => reserve + offered };
        using MemoryStream first = new(png, writable: false);
        ProfileCopySpaceException failure = await Assert.ThrowsAsync<ProfileCopySpaceException>(() =>
            store.ImportAsync(first, "pixel.png", "image/png", png.Length, Sha(png), writer));
        Assert.Equal(offered, failure.AvailableBytes);
        Assert.True(failure.RequiredBytes > 7 * ManagedMediaDatabase.NewDatabasePageSize);
        Assert.Null(ProfileInstanceIdentity.TryRead(folder.Path));
        Assert.Empty(Directory.GetFiles(folder.Path, "*managed-media.sqlite*"));

        store.FreeBytesForTests = () => long.MaxValue;
        using MemoryStream retry = new(png, writable: false);
        ManagedMediaEntry imported = await store.ImportAsync(retry, "pixel.png", "image/png", png.Length, Sha(png), writer);
        Assert.Equal(png, await Original(store, imported));
    }

    [Fact]
    public async Task SmallWritesAndReclamationFitTheReserveInAnEstablishedSqliteContainer()
    {
        using TempDirectory folder = new();
        using ProfileLease lease = Ready(folder.Path);
        using ProfileAdmissionToken writer = lease.Admission.EnterOrdinaryWriter();
        const long reserve = 5 * 1024 * 1024;
        const long usable = 2 * 1024 * 1024;
        ManagedMediaStore store = new(lease, () => reserve);
        byte[] backing = new byte[4 * 1024 * 1024];
        backing[^1] = 123;
        ManagedMediaEntry retained = await Add(store, backing, writer);
        await Add(store, backing, writer);
        await Add(store, backing, writer);
        // Simulate an existing profile written by the former FULL implementation.
        using (SqliteConnection db = ManagedMediaDatabase.Open(folder.Path, write: true)!)
        using (SqliteCommand pragma = db.CreateCommand())
        {
            pragma.CommandText = "PRAGMA auto_vacuum=FULL";
            pragma.ExecuteNonQuery();
        }
        string path = Path.Combine(folder.Path, ManagedMediaDatabase.FileName);
        Assert.True(new FileInfo(path).Length >= 12 * 1024 * 1024);
        store.FreeBytesForTests = () => reserve + usable;

        byte[] small = ManagedMediaBmpCodecTests.Bmp();
        ManagedMediaEntry original = await Add(store, small, writer);
        ManagedMediaEntry parked = await store.ParkAsync(original.Id, original.Revision, writer);
        ManagedMediaEntry restored = await store.RestoreAsync(parked.Id, parked.Revision, writer);
        ManagedMediaCompressionPreview preview = await store.PreviewCompressionAsync(restored.Id, restored.Revision);
        Assert.True(preview.CanCompress);
        Assert.True(preview.TemporaryBytes < usable);
        ManagedMediaChange compressed = await store.CompressAsync(restored.Id, restored.Revision, writer);
        ManagedMediaEntry packed = Assert.IsType<ManagedMediaEntry>(compressed.Entry);
        Assert.True(compressed.DatabaseBytesAfter < compressed.DatabaseBytesBefore);
        Assert.Equal(small, await Original(store, packed));
        parked = await store.ParkAsync(packed.Id, packed.Revision, writer);
        await store.PurgeAsync(parked.Id, parked.Revision, writer);
        Assert.Empty(await store.ListAsync(trashed: true));
        Assert.Equal(backing, await Original(store, retained));
        Assert.True(new FileInfo(path).Length >= 12 * 1024 * 1024);

        using SqliteConnection reopened = ManagedMediaDatabase.Open(folder.Path, write: false)!;
        using SqliteCommand mode = reopened.CreateCommand();
        mode.CommandText = "PRAGMA auto_vacuum";
        Assert.Equal(2L, Assert.IsType<long>(mode.ExecuteScalar()));
    }

    [Fact]
    public async Task ReclamationChecksAvailableSpaceBeforeEachMultiPageBatch()
    {
        using TempDirectory folder = new();
        using ProfileLease lease = Ready(folder.Path);
        using ProfileAdmissionToken writer = lease.Admission.EnterOrdinaryWriter();
        const long reserve = 5 * 1024 * 1024;
        const long usable = 6 * 1024 * 1024;
        ManagedMediaStore store = new(lease, () => reserve);
        byte[] backing = new byte[8 * 1024 * 1024];
        backing[^1] = 123;
        ManagedMediaEntry other = await Add(store, backing, writer);
        byte[] payload = new byte[512 * 1024];
        ManagedMediaEntry pending = await Add(store, payload, writer);
        ManagedMediaEntry parked = await store.ParkAsync(pending.Id, pending.Revision, writer);
        string path = Path.Combine(folder.Path, ManagedMediaDatabase.FileName);
        long length = new FileInfo(path).Length;

        int checks = 0;
        const long tight = 128 * 1024;
        store.FreeBytesForTests = () => reserve + (++checks == 1 ? usable : tight);
        ProfileCopySpaceException refusal = await Assert.ThrowsAsync<ProfileCopySpaceException>(() =>
            store.PurgeAsync(parked.Id, parked.Revision, writer));
        Assert.Equal(2, checks);
        Assert.Equal(tight, refusal.AvailableBytes);
        Assert.True(refusal.RequiredBytes > tight);
        Assert.Equal(parked, Assert.Single(await store.ListAsync(trashed: true)));
        Assert.Equal(length, new FileInfo(path).Length);

        checks = 0;
        store.FreeBytesForTests = () => { checks++; return reserve + usable; };
        ManagedMediaChange result = await store.PurgeAsync(parked.Id, parked.Revision, writer);
        // The payload occupied about 128 pages. Batches must drain multiple
        // pragma steps, with a space probe before starting each batch.
        Assert.InRange(checks, 5, 8);
        Assert.True(result.DatabaseBytesBefore - result.DatabaseBytesAfter >= payload.Length / 2);
        Assert.Empty(await store.ListAsync(trashed: true));
        Assert.Equal(backing, await Original(store, other));
    }

    [Fact]
    public async Task FreeSpaceIsRecheckedBeforeCommitAfterSqlHasChangedTheRow()
    {
        using TempDirectory folder = new();
        using ProfileLease lease = Ready(folder.Path);
        using ProfileAdmissionToken writer = lease.Admission.EnterOrdinaryWriter();
        const long reserve = 5 * 1024 * 1024;
        ManagedMediaStore store = new(lease, () => reserve);
        byte[] bytes = ManagedMediaBmpCodecTests.Bmp();
        ManagedMediaEntry original = await Add(store, bytes, writer);
        store.FreeBytesForTests = () => reserve + 1024 * 1024;
        store.BeforeCommitForTests = () => store.FreeBytesForTests = () => reserve;
        await Assert.ThrowsAsync<ProfileCopySpaceException>(() => store.ParkAsync(original.Id, original.Revision, writer));
        Assert.Equal(original, Assert.Single(await store.ListAsync(trashed: false)));
        Assert.Empty(await store.ListAsync(trashed: true));
        Assert.Equal(bytes, await Original(store, original));
    }

    [Fact]
    public async Task TrashAndPurgeKeepThePreviousRevisionIfRollbackSpaceIsUnavailable()
    {
        using TempDirectory folder = new();
        using ProfileLease lease = Ready(folder.Path);
        using ProfileAdmissionToken writer = lease.Admission.EnterOrdinaryWriter();
        ManagedMediaStore store = new(lease);
        byte[] bytes = ManagedMediaBmpCodecTests.Bmp();
        ManagedMediaEntry active = await Add(store, bytes, writer);
        store.FreeBytesForTests = () => 0;
        await Assert.ThrowsAsync<ProfileCopySpaceException>(() => store.ParkAsync(active.Id, active.Revision, writer));
        Assert.Equal(active, Assert.Single(await store.ListAsync(trashed: false)));

        store.FreeBytesForTests = null;
        ManagedMediaEntry parked = await store.ParkAsync(active.Id, active.Revision, writer);
        store.FreeBytesForTests = () => 0;
        await Assert.ThrowsAsync<ProfileCopySpaceException>(() => store.RestoreAsync(parked.Id, parked.Revision, writer));
        await Assert.ThrowsAsync<ProfileCopySpaceException>(() => store.PurgeAsync(parked.Id, parked.Revision, writer));
        Assert.Equal(parked, Assert.Single(await store.ListAsync(trashed: true)));
        Assert.Empty(await store.ListAsync(trashed: false));
    }

    [Fact]
    public async Task InterruptedWritesAndSpaceRefusalsPreserveThePrecedingCommit()
    {
        using TempDirectory temp = new();
        byte[] bytes = ManagedMediaBmpCodecTests.Bmp();
        using ProfileLease lease = Ready(temp.Path);
        using ProfileAdmissionToken writer = lease.Admission.EnterOrdinaryWriter();
        ManagedMediaStore store = new(lease);
        Guid import = Guid.NewGuid();
        store.BeforeCommitForTests = () => throw new IOException("Synthetic failure before commit.");
        await Assert.ThrowsAsync<IOException>(() => Add(store, bytes, writer, import));
        Assert.Empty(await store.ListAsync(trashed: false));
        store.BeforeCommitForTests = null;
        ManagedMediaEntry entry = await Add(store, bytes, writer, import);
        store.FreeBytesForTests = () => 0;
        await Assert.ThrowsAsync<ProfileCopySpaceException>(() => store.CompressAsync(entry.Id, entry.Revision, writer));
        store.FreeBytesForTests = null;
        using CancellationTokenSource cancellation = new();
        store.BeforeCommitForTests = cancellation.Cancel;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.ParkAsync(entry.Id, entry.Revision, writer, cancellation.Token));
        Assert.Equal(entry, Assert.Single(await store.ListAsync(trashed: false)));
        Assert.Equal(bytes, await Original(store, entry));

        store.BeforeCommitForTests = null;
        store.MeasureBytesForTests = () => throw new IOException("Synthetic measurement failure.");
        ManagedMediaChange committed = await store.CompressAsync(entry.Id, entry.Revision, writer);
        Assert.Null(committed.DatabaseBytesBefore);
        Assert.Null(committed.DatabaseBytesAfter);
        Assert.Equal(committed.Entry, Assert.Single(await store.ListAsync(trashed: false)));
    }

    [Fact]
    public async Task AbruptProcessExitDuringPurgeRestoresThePreviousJournaledPayload()
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        byte[] bytes = new byte[3 * 1024 * 1024];
        new Random(2178).NextBytes(bytes);
        ManagedMediaEntry parked;
        using (ProfileLease lease = Ready(profile))
        using (ProfileAdmissionToken writer = lease.Admission.EnterOrdinaryWriter())
        {
            ManagedMediaStore store = new(lease);
            ManagedMediaEntry entry = await Add(store, bytes, writer);
            parked = await store.ParkAsync(entry.Id, entry.Revision, writer);
        }

        ProcessStartInfo start = new(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = temp.Path,
        };
        start.ArgumentList.Add("vstest");
        start.ArgumentList.Add(typeof(ManagedMediaStoreTests).Assembly.Location);
        start.ArgumentList.Add("--TestCaseFilter:FullyQualifiedName=MeowChan.Tests.ManagedMediaStoreTests.ManagedPurgeCrashProbe");
        start.Environment[CrashProfile] = profile;
        start.Environment[CrashTarget] = parked.Id.ToString("N");
        start.Environment[CrashRevision] = parked.Revision.ToString(CultureInfo.InvariantCulture);
        using (Process child = Process.Start(start) ?? throw new InvalidOperationException("The managed media crash probe did not start."))
        using (CancellationTokenSource deadline = new(TimeSpan.FromSeconds(90)))
        {
            Task<string> output = child.StandardOutput.ReadToEndAsync();
            Task<string> errors = child.StandardError.ReadToEndAsync();
            try { await child.WaitForExitAsync(deadline.Token); }
            finally
            {
                if (!child.HasExited)
                {
                    child.Kill(entireProcessTree: true);
                    await child.WaitForExitAsync().WaitAsync(TestWait.Timeout);
                }
            }
            Assert.NotEqual(0, child.ExitCode);
            bool reached = File.Exists(Path.Combine(profile, CrashAcknowledgement));
            Assert.True(reached, $"The probe did not reach its purge transaction. {await output} {await errors}");
        }
        using ProfileLease recovered = Ready(profile);
        using ProfileAdmissionToken recoverWriter = recovered.Admission.EnterOrdinaryWriter();
        ManagedMediaStore reopened = new(recovered);
        Assert.Equal(parked, Assert.Single(await reopened.ListAsync(trashed: true)));
        ManagedMediaEntry restored = await reopened.RestoreAsync(parked.Id, parked.Revision, recoverWriter);
        Assert.Equal(bytes, await Original(reopened, restored));
    }

    [Fact]
    public async Task ManagedPurgeCrashProbe()
    {
        if (Environment.GetEnvironmentVariable(CrashProfile) is not { } profile) return;
        Guid id = Guid.ParseExact(Environment.GetEnvironmentVariable(CrashTarget)!, "N");
        long revision = long.Parse(Environment.GetEnvironmentVariable(CrashRevision)!, CultureInfo.InvariantCulture);
        using ProfileLease lease = Ready(profile);
        using ProfileAdmissionToken writer = lease.Admission.EnterOrdinaryWriter();
        ManagedMediaStore store = new(lease)
        {
            BeforeCommitForTests = () =>
            {
                Assert.True(File.Exists(Path.Combine(profile, ManagedMediaDatabase.FileName + "-journal")));
                File.WriteAllText(Path.Combine(profile, CrashAcknowledgement), id.ToString("N"));
                Environment.Exit(73);
            }
        };
        await store.PurgeAsync(id, revision, writer);
    }

    [Fact]
    public async Task CopiedDatabaseRequiresTheProfileIdentityAndAProfileRestoreIsIndependent()
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        string backup = Path.Combine(profile + ".backups", "backup");
        string restored = Path.Combine(temp.Path, "restored");
        string foreign = Path.Combine(temp.Path, "foreign");
        byte[] bytes = ManagedMediaBmpCodecTests.Bmp();
        using ProfileLease lease = Ready(profile);
        using ProfileAdmissionToken writer = lease.Admission.EnterOrdinaryWriter();
        ManagedMediaStore store = new(lease);
        ManagedMediaEntry first = await Add(store, bytes, writer);
        ManagedMediaEntry second = await Add(store, bytes, writer);
        Assert.NotEqual(first.Id, second.Id);
        ManagedMediaEntry parked = await store.ParkAsync(first.Id, first.Revision, writer);
        ManagedMediaEntry compressed = Assert.IsType<ManagedMediaEntry>((await store.CompressAsync(second.Id, second.Revision, writer)).Entry);

        using (ProfileLease other = Ready(foreign))
        {
            ProfileInstanceIdentity.ReadOrCreate(other);
            string db = Path.Combine(foreign, ManagedMediaDatabase.FileName);
            File.Copy(Path.Combine(profile, ManagedMediaDatabase.FileName), db);
            byte[] unchanged = File.ReadAllBytes(db);
            await Assert.ThrowsAsync<InvalidDataException>(() => new ManagedMediaStore(other).ListAsync(trashed: false));
            Assert.Equal(unchanged, File.ReadAllBytes(db));
        }

        ProfileInstanceIdentity identity = Assert.IsType<ProfileInstanceIdentity>(ProfileInstanceIdentity.TryRead(profile));
        ProfileManifest manifest = ProfileManifest.New(identity.Id, ProfileManifest.Ready, new(), []);
        ProfileSnapshot snapshot = ProfileSnapshot.CaptureManual(lease, backup, manifest, temp.Path, _ => long.MaxValue, default);
        Assert.Contains(snapshot.Files, file => file.Name == ManagedMediaDatabase.FileName);
        snapshot.Restore(backup, restored, availableBytes: _ => long.MaxValue);
        using ProfileLease copy = Ready(restored);
        using ProfileAdmissionToken copyWriter = copy.Admission.EnterOrdinaryWriter();
        ManagedMediaStore copyStore = new(copy);
        Assert.Equal(parked, Assert.Single(await copyStore.ListAsync(trashed: true)));
        Assert.Equal(bytes, await Original(copyStore, compressed));
        await copyStore.PurgeAsync(parked.Id, parked.Revision, copyWriter);
        Assert.Equal(parked, Assert.Single(await store.ListAsync(trashed: true)));
        Assert.Empty(await copyStore.ListAsync(trashed: true));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LegacyVersionTwoShapeIsDetectedButNeverInterpretedAsCurrentPayload(bool knownSchema)
    {
        using TempDirectory temp = new();
        using ProfileLease lease = Ready(temp.Path);
        using ProfileAdmissionToken writer = lease.Admission.EnterOrdinaryWriter();
        string legacy = Path.Combine(temp.Path, ManagedMediaDatabase.LegacyFileName);
        using (SqliteConnection db = new(new SqliteConnectionStringBuilder { DataSource = legacy, Pooling = false }.ToString()))
        {
            db.Open();
            using SqliteCommand sql = db.CreateCommand();
            sql.CommandText = "PRAGMA application_id=1296256067; PRAGMA user_version=2;" + (knownSchema ? """
                CREATE TABLE trash_entries(id,owner_source,owner_board,owner_thread,root,relative_directory,asset_id,file_name,
                    display_name,sha256,byte_length,deleted_at,expires_at,phase);
                CREATE TABLE trash_preferences(id,retention_days);
                CREATE TABLE compression_backups(id,owner_source,owner_board,owner_thread,batch_id,item_id,root,relative_directory,
                    asset_id,file_name,pack_file_name,sha256,byte_length,pack_length,owner_bytes,created_at,phase);
                """ : "CREATE TABLE another_v2_shape(payload);");
            sql.ExecuteNonQuery();
        }
        byte[] before = File.ReadAllBytes(legacy);
        ManagedMediaStore store = new(lease);
        Assert.Equal(knownSchema ? ManagedMediaLegacyState.TrashAndCompressionV2 : ManagedMediaLegacyState.Unrecognized,
            await store.ReadLegacyStateAsync());
        Assert.Empty(await store.ListAsync(trashed: false));
        await Add(store, ManagedMediaBmpCodecTests.Bmp(), writer);
        Assert.Equal(before, File.ReadAllBytes(legacy));
    }

    private static ProfileLease Ready(string path)
    {
        ProfileLease lease = ProfileLease.Acquire(path);
        try { lease.Admission.CompleteStartup(); return lease; }
        catch { lease.Dispose(); throw; }
    }

    private static async Task<ManagedMediaEntry> Add(ManagedMediaStore store, byte[] bytes, ProfileAdmissionToken writer,
        Guid? operation = null, string? source = null)
    {
        using MemoryStream stream = new(bytes, writable: false);
        return await store.ImportAsync(stream, "original.bmp", "image/bmp", bytes.Length, Sha(bytes), writer,
            operationId: operation, sourceReference: source);
    }

    private static async Task<byte[]> Original(ManagedMediaStore store, ManagedMediaEntry entry)
    {
        using Stream source = await store.OpenOriginalAsync(entry.Id, entry.Revision);
        Assert.True(source.CanSeek);
        using MemoryStream output = new();
        await source.CopyToAsync(output);
        return output.ToArray();
    }

    private static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}
