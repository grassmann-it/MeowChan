using System.Security.Cryptography;
using System.Text.Json.Nodes;
using MeowChan.Archive;
using MeowChan.Boards.FourChan;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Localization;
using MeowChan.Downloader;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.PluginHost.Activation;
using MeowChan.PluginHost.Configuration;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginSdk;
using MeowChan.Storage;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

/// <summary>
/// Plays full offline DesktopSessionHost startups (plus second restarts) against
/// realistic v1.1.3 and early-1.2.0 profile shapes materialized from embedded fixtures.
/// </summary>
[Collection("Delivered plugin hosts")]
public sealed class UpgradeProfileStartupTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(90);

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Early12PreVolumePausedRelocationJournalStartsAndMigratesVolumesOnlyOnExactMatch(
        bool atCurrentName, bool wrongTargetDevice)
    {
        using TempDirectory root = new();
        string profile = Directory.CreateDirectory(Path.Combine(root.Path, "early12-profile")).FullName;
        string downloads = Directory.CreateDirectory(Path.Combine(root.Path, "downloads")).FullName;
        string targetRoot = Directory.CreateDirectory(Path.Combine(root.Path, "relocation-target")).FullName;
        UpgradeProfileFixtureSupport.WriteEarly12Settings(profile, downloads);
        var (threadDir, _, _, _) = UpgradeProfileFixtureSupport.WriteIndentedV4MediaDirectory(downloads);
        await UpgradeProfileFixtureSupport.WriteV113ArchiveAsync(profile, threadDir);
        UpgradeProfileFixtureSupport.MarkEarly12ReadyProfile(profile, downloads);

        string initialJournalPath = UpgradeProfileFixtureSupport.WriteEarly12PausedRelocationJournalWithoutVolumes(
            profile, targetRoot, atCurrentName, wrongTargetDevice);
        byte[] initialBytes = File.ReadAllBytes(initialJournalPath);
        string currentPath = Path.Combine(profile, StorageRelocationJournal.FileName);
        string legacyPath = Path.Combine(profile, StorageRelocationJournal.LegacyFileName);

        using DesktopPluginFixtures offline = new() { RejectAll = true };
        byte[]? migratedBytes = null;
        for (int start = 0; start < 2; start++)
        {
            await using DesktopSessionHost host = UpgradeProfileFixtureSupport.CreateOfflineHost(
                profile, offline, providers: [], admitProfileUpgrade: true);
            await host.StartAsync().WaitAsync(Deadline);
            Assert.True(host.State == DesktopSessionState.Ready, host.StartupError);
            Assert.Equal(profile, host.ProfileDirectory);
            Assert.True(host.CatalogReadable);

            StorageRelocationService service = Assert.IsType<StorageRelocationService>(host.StorageRelocation);
            StorageRelocationStatus status = Assert.IsType<StorageRelocationStatus>(await service.GetStatusAsync());
            Assert.Equal(StorageRelocationState.Paused, status.State);
            Assert.Equal(new Guid("ec01eb65-5dc8-4721-9eb3-55ea0e105656"), status.OperationId);
            await host.DisposeAsync().AsTask().WaitAsync(Deadline);

            using ProfileLease lease = ProfileLease.Acquire(profile);
            RelocationJournal checkpoint = Assert.IsType<RelocationJournal>(new StorageRelocationJournal(lease).Read());
            Assert.Equal(StorageRelocationState.Paused, checkpoint.State);
            Assert.Null(checkpoint.Selection.Directories);
            if (!atCurrentName) Assert.Equal(initialBytes, File.ReadAllBytes(legacyPath));
            if (wrongTargetDevice)
            {
                Assert.Null(checkpoint.ProfileVolume);
                Assert.Null(checkpoint.TargetVolume);
                Assert.Equal(atCurrentName, File.Exists(currentPath));
                if (atCurrentName) Assert.Equal(initialBytes, File.ReadAllBytes(currentPath));
                Assert.Empty(Directory.GetFiles(profile, StorageRelocationJournal.FileName + ".pre-volume-*"));
            }
            else
            {
                Assert.Equal(DownloadVolumeIdentity.Read(profile, requireExistingDirectory: true), checkpoint.ProfileVolume);
                Assert.Equal(DownloadVolumeIdentity.Read(targetRoot, requireExistingDirectory: true), checkpoint.TargetVolume);
                Assert.NotNull(checkpoint.ProfileVolume);
                Assert.NotNull(checkpoint.TargetVolume);
                if (atCurrentName)
                {
                    string backup = Assert.Single(Directory.GetFiles(profile, StorageRelocationJournal.FileName + ".pre-volume-*"));
                    Assert.Equal(initialBytes, File.ReadAllBytes(backup));
                }
                migratedBytes ??= File.ReadAllBytes(currentPath);
                Assert.Equal(migratedBytes, File.ReadAllBytes(currentPath));
            }
        }
        Assert.Empty(offline.Requests);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Early12PreVolumeCopyingStageRelocationJournalPausesAndMigratesVolumesOnce(
        bool atCurrentName, bool wrongStageDevice)
    {
        using TempDirectory root = new();
        string profile = Directory.CreateDirectory(Path.Combine(root.Path, "early12-stage")).FullName;
        string downloads = Directory.CreateDirectory(Path.Combine(root.Path, "downloads")).FullName;
        string targetRoot = Directory.CreateDirectory(Path.Combine(root.Path, "relocation-target")).FullName;
        UpgradeProfileFixtureSupport.WriteEarly12Settings(profile, downloads);
        var (threadDir, _, _, manifestBytes) = UpgradeProfileFixtureSupport.WriteIndentedV4MediaDirectory(downloads);
        await UpgradeProfileFixtureSupport.WriteV113ArchiveAsync(profile, threadDir);
        UpgradeProfileFixtureSupport.MarkEarly12ReadyProfile(profile, downloads);

        var (initialJournalPath, _) = UpgradeProfileFixtureSupport.WriteEarly12CopyingStageRelocationJournalWithoutVolumes(
            profile, downloads, threadDir, targetRoot, manifestBytes, atCurrentName, wrongStageDevice);
        byte[] initialBytes = File.ReadAllBytes(initialJournalPath);
        string currentPath = Path.Combine(profile, StorageRelocationJournal.FileName);
        string legacyPath = Path.Combine(profile, StorageRelocationJournal.LegacyFileName);

        using DesktopPluginFixtures offline = new() { RejectAll = true };
        byte[]? settledBytes = null;
        for (int start = 0; start < 2; start++)
        {
            await using DesktopSessionHost host = UpgradeProfileFixtureSupport.CreateOfflineHost(
                profile, offline, providers: [], admitProfileUpgrade: true);
            await host.StartAsync().WaitAsync(Deadline);
            Assert.True(host.State == DesktopSessionState.Ready, host.StartupError);
            Assert.True(host.CatalogReadable);
            await using (ArchiveReader reader = await host.OpenArchiveReaderAsync())
                Assert.Equal(threadDir, Assert.Single(await reader.GetMediaDirectoriesAsync(UpgradeProfileFixtureSupport.ThreadId)));

            StorageRelocationService service = Assert.IsType<StorageRelocationService>(host.StorageRelocation);
            StorageRelocationStatus status = Assert.IsType<StorageRelocationStatus>(await service.GetStatusAsync());
            Assert.Equal(StorageRelocationState.Paused, status.State);
            await host.DisposeAsync().AsTask().WaitAsync(Deadline);

            using ProfileLease lease = ProfileLease.Acquire(profile);
            RelocationJournal checkpoint = Assert.IsType<RelocationJournal>(new StorageRelocationJournal(lease).Read());
            Assert.Equal(StorageRelocationState.Paused, checkpoint.State);
            if (!atCurrentName) Assert.Equal(initialBytes, File.ReadAllBytes(legacyPath));
            if (wrongStageDevice)
            {
                Assert.Null(checkpoint.ProfileVolume);
                Assert.Null(checkpoint.TargetVolume);
                Assert.Empty(Directory.GetFiles(profile, StorageRelocationJournal.FileName + ".pre-volume-*"));
            }
            else
            {
                Assert.Equal(DownloadVolumeIdentity.Read(profile, requireExistingDirectory: true), checkpoint.ProfileVolume);
                Assert.Equal(DownloadVolumeIdentity.Read(targetRoot, requireExistingDirectory: true), checkpoint.TargetVolume);
                if (atCurrentName)
                {
                    string backup = Assert.Single(Directory.GetFiles(profile, StorageRelocationJournal.FileName + ".pre-volume-*"));
                    Assert.Equal(initialBytes, File.ReadAllBytes(backup));
                }
            }
            settledBytes ??= File.ReadAllBytes(currentPath);
            Assert.Equal(settledBytes, File.ReadAllBytes(currentPath));
        }
        Assert.Empty(offline.Requests);
    }

    [Theory]
    [InlineData(MediaStore.ManifestFileName, false)]
    [InlineData(".meowchan-manifest-publishing.json", false)]
    [InlineData(".ochan-manifest.json", false)]
    [InlineData(MediaStore.ManifestFileName, true)]
    public async Task V113ProfileWithOldManifestShapesStartsOfflineVerifiesAssetAndCompactsWithBackup(
        string manifestFileName, bool downloadsInsideOldProfile)
    {
        using TempDirectory root = new();
        string source = Directory.CreateDirectory(Path.Combine(root.Path, "v113-manifest")).FullName;
        string downloads = Directory.CreateDirectory(Path.Combine(downloadsInsideOldProfile ? source : root.Path, "downloads")).FullName;
        UpgradeProfileFixtureSupport.WriteV113Settings(source, downloads);
        UpgradeProfileFixtureSupport.WriteV113SavedUrls(source, downloads);
        var (threadDir, mediaPath, _, originalManifestBytes) =
            UpgradeProfileFixtureSupport.WriteIndentedV4MediaDirectory(downloads, manifestFileName);
        string archivePath = await UpgradeProfileFixtureSupport.WriteV113ArchiveAsync(source, threadDir);
        string workPath = UpgradeProfileFixtureSupport.WriteV113WorkState(source, downloads, mediaPath);
        string archiveDigest = UpgradeProfileFixtureSupport.FileSha256(archivePath);
        string workDigest = UpgradeProfileFixtureSupport.FileSha256(workPath);
        Assert.Null(ProfileManifest.Read(source));

        using DesktopPluginFixtures offline = new() { RejectAll = true };
        using HttpClient offlineClient = offline.Client();
        string? workingProfile = null;
        for (int start = 0; start < 2; start++)
        {
            FourChanImageBoard board = new(offlineClient);
            await using DesktopSessionHost host = UpgradeProfileFixtureSupport.CreateOfflineHost(
                source, offline, providers: [board], admitProfileUpgrade: true);
            await host.StartAsync().WaitAsync(Deadline);
            Assert.True(host.State == DesktopSessionState.Ready, host.StartupError);
            Assert.True(host.IsPaused);
            Assert.NotEqual(source, host.ProfileDirectory);
            workingProfile ??= host.ProfileDirectory;
            Assert.Equal(workingProfile, host.ProfileDirectory);
            Assert.Equal(start == 0, host.OfferProfileReturnAtStartup);
            Assert.Equal(downloads, host.Config.DownloadPath);
            if (downloadsInsideOldProfile)
            {
                string backup = Assert.IsType<string>(host.PreUpgradeSnapshot);
                Assert.False(Directory.Exists(Path.Combine(workingProfile, "downloads")));
                Assert.False(Directory.Exists(Path.Combine(backup, ProfileSnapshot.DataName, "downloads")));
            }

            await using (ArchiveReader reader = await host.OpenArchiveReaderAsync())
            {
                ArchivedThreadView thread = Assert.IsType<ArchivedThreadView>(
                    await reader.ReadThreadAsync(UpgradeProfileFixtureSupport.ThreadId));
                Assert.Equal("Released 1.1.3 thread", thread.Summary.Title);
                Assert.Equal(threadDir, thread.Summary.MediaDirectory);
                CapturedPost post = Assert.Single(thread.GetPosts());
                Assert.Equal(UpgradeProfileFixtureSupport.ThreadMediaIdentifier, Assert.Single(post.Attachments!).MediaId);
            }

            MediaAssetSnapshot snapshot = await MediaAssetReader.OpenAsync(threadDir);
            Assert.Equal(MediaManifestStatus.Available, snapshot.Status);
            Assert.Equal(4, snapshot.ManifestVersion);
            MediaAssetReference asset = Assert.Single(snapshot.GetPage());
            Assert.Equal(UpgradeProfileFixtureSupport.ThreadAssetId, asset.AssetId);
            await using (Stream verified = await snapshot.OpenVerifiedReadAsync(asset.AssetId))
            {
                using MemoryStream readBack = new();
                await verified.CopyToAsync(readBack);
                Assert.Equal(UpgradeProfileFixtureSupport.ReadBytes("v113-sample-original.png"), readBack.ToArray());
            }

            ThreadWorkSnapshot work = Assert.Single(host.GetThreadWorkSnapshots(), entry => entry.Url == UpgradeProfileFixtureSupport.ThreadUrl);
            MediaWork row = Assert.Single(work.Media);
            Assert.Equal(UpgradeProfileFixtureSupport.ThreadAssetId, row.CommittedAssetId);
            Assert.Null(row.VerificationReceipt);
            Assert.Null(row.TargetVolume);
            Assert.Equal(MediaWorkStatus.NeedsIntervention, row.Status);
            Assert.True(row.CanRecoverLegacyTarget);

            if (start == 0)
            {
                IThread threadHandle = board.GetThread(new Uri(UpgradeProfileFixtureSupport.ThreadUrl));
                byte[] pngBytes = UpgradeProfileFixtureSupport.ReadBytes("v113-sample-original.png");
                DownloadItem item = new(new Uri(UpgradeProfileFixtureSupport.ThreadMediaUrl), mediaPath, board, threadHandle,
                    UpgradeProfileFixtureSupport.ThreadMediaIdentifier, expectedSize: pngBytes.Length,
                    expectedMd5: UpgradeProfileFixtureSupport.ThreadMediaMd5);
                using MemoryStream stream = new(pngBytes, writable: false);
                MediaCommitResult commit = await new MediaStore().CommitAsync(item, stream, CancellationToken.None);
                Assert.True(commit.Reused);
                Assert.Equal(UpgradeProfileFixtureSupport.ThreadAssetId, commit.AssetId);

                byte[] compactBytes = File.ReadAllBytes(Path.Combine(threadDir, MediaStore.ManifestFileName));
                Assert.True(compactBytes.Length < originalManifestBytes.Length);
                Assert.DoesNotContain((byte)'\n', compactBytes);
                if (manifestFileName == ".ochan-manifest.json")
                {
                    Assert.Equal(originalManifestBytes, File.ReadAllBytes(Path.Combine(threadDir, ".ochan-manifest.json")));
                }
                else
                {
                    string backup = Assert.Single(Directory.GetFiles(threadDir, MediaStore.ManifestFileName + ".pre-compact-*"));
                    Assert.Equal(originalManifestBytes, File.ReadAllBytes(backup));
                }
            }
        }

        Assert.Equal(archiveDigest, UpgradeProfileFixtureSupport.FileSha256(archivePath));
        Assert.Equal(workDigest, UpgradeProfileFixtureSupport.FileSha256(workPath));
        Assert.Empty(offline.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LocalSourceFollowsItsVerifiedCopyOnlyWhenItsBuildMatches(bool changedBuild)
    {
        const string pluginId = "test.local.profile-upgrade";
        const string sourceId = "local-upgrade";
        const string fileName = "LocalUpgrade.cs";
        using TempDirectory root = new();
        string profile = Directory.CreateDirectory(Path.Combine(root.Path, "legacy")).FullName;
        string downloads = Directory.CreateDirectory(Path.Combine(root.Path, "downloads")).FullName;
        UpgradeProfileFixtureSupport.WriteV113Settings(profile, downloads);
        string localPlugins = Directory.CreateDirectory(Path.Combine(profile, "plugins")).FullName;
        string sourcePath = Path.Combine(localPlugins, fileName);
        const string sourceText = """
            using System;
            using System.Threading;
            using System.Threading.Tasks;
            using MeowChan.PluginSdk;

            public sealed class LocalUpgrade : ISourcePlugin
            {
                private const string Host = "local-upgrade.invalid";
                private static readonly SettingsSchema Schema = new("1", Array.Empty<SettingDefinition>());

                public PluginDescription Describe() => new("test.local.profile-upgrade", "Local upgrade fixture", "1.0.0",
                    "1.1.0", "Reads a synthetic thread.",
                    [new("local-upgrade", "Local upgrade fixture", new Uri("https://" + Host + "/"),
                        SourceCapabilities.ThreadRead,
                        [new(SourceResourceKind.Thread, Host, "/{board}/thread/{thread}", IsCanonical: true)],
                        [], Schema)], [], Schema, []);

                public Task<CatalogReadResult> ReadCatalogAsync(CatalogReadRequest request, PluginCallContext context,
                    CancellationToken cancellationToken) => throw new NotSupportedException();

                public Task<ThreadReadResult> ReadThreadAsync(ThreadReadRequest request, PluginCallContext context,
                    CancellationToken cancellationToken) => Task.FromResult<ThreadReadResult>(
                        new ThreadSnapshot(new SourceThreadSnapshot(request.Thread,
                            new Uri("https://" + Host + "/" + request.Thread.BoardId + "/thread/" + request.Thread.ThreadId),
                            "Thread from the local worker", SourceThreadState.Active, [])));
            }
            """;
        await File.WriteAllTextAsync(sourcePath, sourceText);

        using DesktopPluginFixtures offline = new() { RejectAll = true };
        PluginReleaseSnapshot original;
        await using (DesktopSessionHost legacy = UpgradeProfileFixtureSupport.CreateOfflineHost(profile, offline, admitProfileUpgrade: false))
        {
            await legacy.StartAsync().WaitAsync(Deadline);
            Assert.True(legacy.State == DesktopSessionState.Ready, legacy.StartupError);
            PluginSession plugins = Assert.IsType<PluginSession>(legacy.Plugins);
            PluginProfileSnapshot saved = await plugins.ProfileStore.ReadAsync();
            if (!UpgradeProfileFixtureSupport.Plugin(saved, pluginId).Enabled)
                saved = await plugins.SetPluginEnabledAsync(pluginId, true, saved.Revision, default);
            original = Assert.IsType<PluginReleaseSnapshot>(UpgradeProfileFixtureSupport.Plugin(saved, pluginId).Active);
        }

        if (changedBuild)
            await File.WriteAllTextAsync(sourcePath, sourceText.Replace("Thread from the local worker", "Changed response", StringComparison.Ordinal));

        for (int startup = 0; startup < 2; startup++)
        {
            await using DesktopSessionHost host = UpgradeProfileFixtureSupport.CreateOfflineHost(profile, offline);
            await host.StartAsync().WaitAsync(Deadline);
            Assert.True(host.State == DesktopSessionState.Ready, host.StartupError);
            Assert.NotEqual(profile, host.ProfileDirectory);
            PluginSession plugins = Assert.IsType<PluginSession>(host.Plugins);
            PluginActivationSnapshot current = UpgradeProfileFixtureSupport.Plugin(await plugins.ProfileStore.ReadAsync(), pluginId);
            Assert.True(current.Enabled);
            PluginCandidateSnapshot copied = Assert.Single(current.Candidates, candidate => candidate.IsPresent);
            Assert.Equal(Path.Combine(host.ProfileDirectory, "plugins", fileName), copied.CandidatePath);
            if (changedBuild)
            {
                Assert.Null(current.Active);
                Assert.Equal(original.CandidateId, current.SelectedCandidateId);
                Assert.Equal(PluginActivationProblems.InstalledBuildChanged, current.Problem);
                Assert.Null(copied.Problem);
                Assert.NotEqual(original.ExecutionRevision, copied.Artifact!.ExecutionRevision);
                Assert.Empty(offline.Requests);
                return;
            }
            Assert.Null(current.Problem);
            PluginReleaseSnapshot active = Assert.IsType<PluginReleaseSnapshot>(current.Active);
            Assert.NotEqual(original.CandidateId, active.CandidateId);
            Assert.Equal(active.CandidateId, current.SelectedCandidateId);
            Assert.Equal(original.ExecutionRevision, active.ExecutionRevision);
            Assert.Equal(original.Configuration.Revision, active.Configuration.Revision);
            Uri url = new("https://local-upgrade.invalid/demo/thread/123");
            var source = Assert.Single(plugins.Sources, source => source.CanHandle(url));
            Assert.Equal(sourceId, source.Name);
            var request = new ThreadReadRequest(new SourceThreadId(sourceId, "demo", "123"));
            ThreadReadResult result = await source.InvokeAsync((worker, token) =>
                worker.ReadThreadAsync(request, new PluginOperationContext(url.AbsoluteUri, 0), token), default).WaitAsync(Deadline);
            Assert.Equal("Thread from the local worker", Assert.IsType<MeowChan.PluginSdk.ThreadSnapshot>(result).Snapshot.Title);
        }
        Assert.Empty(offline.Requests);
    }

    [Fact]
    public async Task V113V1AndEarly12V2PluginCandidatesStartOfflineMigrateAndPruneObsoletePaths()
    {
        const string fourChanId = "meowchan.official.4chan";
        using TempDirectory root = new();
        string reference = Directory.CreateDirectory(Path.Combine(root.Path, "reference")).FullName;
        UpgradeProfileFixtureSupport.WriteEarly12Settings(reference, Path.Combine(reference, "downloads"));

        using DesktopPluginFixtures offline = new() { RejectAll = true };
        string shippedManifestPath;
        PluginDescription shippedDescription;
        string shippedExecutionRevision;
        await using (DesktopSessionHost referenceHost = UpgradeProfileFixtureSupport.CreateOfflineHost(
            reference, offline, admitProfileUpgrade: false))
        {
            await referenceHost.StartAsync().WaitAsync(Deadline);
            Assert.True(referenceHost.State == DesktopSessionState.Ready, referenceHost.StartupError);
            PluginSession referencePlugins = Assert.IsType<PluginSession>(referenceHost.Plugins);
            PluginActivationSnapshot shipped = UpgradeProfileFixtureSupport.Plugin(
                await referencePlugins.ProfileStore.ReadAsync(), fourChanId);
            shippedManifestPath = Assert.IsType<string>(shipped.Candidates.Single().CandidatePath);
            shippedDescription = shipped.Active!.Description;
            shippedExecutionRevision = shipped.Active.ExecutionRevision;

            // Form A: v1.1.3 manifestless profile with V1 plugin-state/state.json (old install path + unowned local candidate).
            string v113Profile = Directory.CreateDirectory(Path.Combine(root.Path, "v113-plugins")).FullName;
            string v113Downloads = Directory.CreateDirectory(Path.Combine(root.Path, "v113-downloads")).FullName;
            UpgradeProfileFixtureSupport.WriteV113Settings(v113Profile, v113Downloads);
            var oldV1 = await UpgradeProfileFixtureSupport.StageDeliveredBundleAsync(
                referencePlugins, Path.Combine(root.Path, "v113-install", "plugins"), shippedManifestPath,
                shippedDescription with { SdkVersion = "1.1.0" }, 0x41);
            var v1Foreign = await UpgradeProfileFixtureSupport.StageDeliveredBundleAsync(
                referencePlugins, Path.Combine(root.Path, "v113-foreign-local"), shippedManifestPath,
                shippedDescription with { SdkVersion = "1.1.0" }, 0x42);
            PluginProfileStore v1SeedStore = new(v113Profile);
            PluginProfileSnapshot v1SeedState = await v1SeedStore.ApplyStartupAsync([oldV1.Candidate], 0);
            v1SeedState = await v1SeedStore.ObserveCandidateAsync(v1Foreign.Candidate, v1SeedState.Revision);
            // A real v1.1.3 profile has only the V1 state.json, without any 1.2 pre-v2 backup sidecars.
            File.Delete(v1SeedStore.PreV2BackupPath);
            File.Delete(v1SeedStore.PreV2BackupSha256Path);
            byte[] originalV1Bytes = File.ReadAllBytes(v1SeedStore.StorePath);

            // Form B: early-1.2 Ready profile with V2 plugin-state/state.json and stale missing delivered candidates.
            string early12Profile = Directory.CreateDirectory(Path.Combine(root.Path, "early12-plugins")).FullName;
            string early12Downloads = Directory.CreateDirectory(Path.Combine(root.Path, "early12-downloads")).FullName;
            UpgradeProfileFixtureSupport.WriteEarly12Settings(early12Profile, early12Downloads);
            var install1 = await UpgradeProfileFixtureSupport.StageDeliveredBundleAsync(
                referencePlugins, Path.Combine(root.Path, "early12-install-1", "plugins"), shippedManifestPath,
                shippedDescription, 0x51);
            var install2 = await UpgradeProfileFixtureSupport.StageDeliveredBundleAsync(
                referencePlugins, Path.Combine(root.Path, "early12-install-2", "plugins"), shippedManifestPath,
                shippedDescription, 0x52);
            var foreignLocal = await UpgradeProfileFixtureSupport.StageDeliveredBundleAsync(
                referencePlugins, Path.Combine(root.Path, "early12-foreign-local"), shippedManifestPath,
                shippedDescription, 0x53);
            PluginProfileStore earlySeedStore = new(early12Profile);
            PluginProfileSnapshot earlySeedState = await earlySeedStore.ApplyBundledStartupAsync([install1.Candidate], [install1.Proof], [], 0);
            earlySeedState = await earlySeedStore.ObserveCandidateAsync(foreignLocal.Candidate, earlySeedState.Revision);
            earlySeedState = await earlySeedStore.ApplyBundledStartupAsync([install2.Candidate], [install2.Proof], [], earlySeedState.Revision);
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(earlySeedStore.StorePath)!, "state.pre-inventory-*.json"));
            byte[] preCleanupV2Bytes = File.ReadAllBytes(earlySeedStore.StorePath);
            UpgradeProfileFixtureSupport.MarkEarly12ReadyProfile(early12Profile, early12Downloads);

            await referenceHost.DisposeAsync().AsTask().WaitAsync(Deadline);

            // Play through Form A (v1.1.3 V1 -> V2 migration across two starts).
            string? v113Working = null;
            for (int start = 0; start < 2; start++)
            {
                await using DesktopSessionHost host = UpgradeProfileFixtureSupport.CreateOfflineHost(
                    v113Profile, offline, admitProfileUpgrade: true);
                await host.StartAsync().WaitAsync(Deadline);
                Assert.True(host.State == DesktopSessionState.Ready, host.StartupError);
                v113Working ??= host.ProfileDirectory;
                Assert.NotEqual(v113Profile, v113Working);
                PluginSession plugins = Assert.IsType<PluginSession>(host.Plugins);
                Assert.Equal(originalV1Bytes, File.ReadAllBytes(plugins.ProfileStore.PreV2BackupPath));
                Assert.True(File.Exists(plugins.ProfileStore.PreV2BackupSha256Path));
                BundledCandidateReselectionPreview reselections = await plugins.ProfileStore.PreviewBundledReselectionsAsync();
                BundledCandidateReselection row = Assert.Single(reselections.Rows, item => item.PluginId == fourChanId);
                Assert.True(row.CanConfirm, row.BlockedReason);
                PluginActivationSnapshot plugin = UpgradeProfileFixtureSupport.Plugin(await plugins.ProfileStore.ReadAsync(), fourChanId);
                Assert.Contains(plugin.Candidates, candidate => candidate.CandidateId == v1Foreign.Candidate.CandidateId && !candidate.IsPresent);
            }
            Assert.Equal(originalV1Bytes, File.ReadAllBytes(v1SeedStore.StorePath));

            // Play through Form B (early-1.2 V2 stale candidate pruning + one backup + idempotent second start).
            long revisionAfterFirstStart = -1;
            byte[]? settledStateBytes = null;
            for (int start = 0; start < 2; start++)
            {
                await using DesktopSessionHost host = UpgradeProfileFixtureSupport.CreateOfflineHost(
                    early12Profile, offline, admitProfileUpgrade: true);
                await host.StartAsync().WaitAsync(Deadline);
                Assert.True(host.State == DesktopSessionState.Ready, host.StartupError);
                Assert.Equal(early12Profile, host.ProfileDirectory);
                PluginSession plugins = Assert.IsType<PluginSession>(host.Plugins);
                PluginProfileSnapshot current = await plugins.ProfileStore.ReadAsync();
                PluginActivationSnapshot fourChan = UpgradeProfileFixtureSupport.Plugin(current, fourChanId);
                Assert.Equal(shippedExecutionRevision, fourChan.Active!.ExecutionRevision);
                Assert.Equal(install2.Candidate.CandidateId, fourChan.LastGood!.CandidateId);
                Assert.DoesNotContain(fourChan.Candidates, candidate => candidate.CandidateId == install1.Candidate.CandidateId);
                Assert.Contains(fourChan.Candidates, candidate => candidate.CandidateId == install2.Candidate.CandidateId && !candidate.IsPresent);
                Assert.Contains(fourChan.Candidates, candidate => candidate.CandidateId == foreignLocal.Candidate.CandidateId && !candidate.IsPresent);
                Assert.Equal(3, fourChan.Candidates.Count);
                string inventoryBackup = Assert.Single(
                    Directory.GetFiles(Path.GetDirectoryName(plugins.ProfileStore.StorePath)!, "state.pre-inventory-*.json"));
                Assert.Equal(preCleanupV2Bytes, File.ReadAllBytes(inventoryBackup));
                if (start == 0)
                {
                    revisionAfterFirstStart = current.Revision;
                    settledStateBytes = File.ReadAllBytes(plugins.ProfileStore.StorePath);
                }
                else
                {
                    Assert.Equal(revisionAfterFirstStart, current.Revision);
                    Assert.Equal(settledStateBytes, File.ReadAllBytes(plugins.ProfileStore.StorePath));
                }
            }
        }
        Assert.Empty(offline.Requests);
    }

    [Theory]
    [InlineData("1.1.0", false, true, false)]
    [InlineData("1.1.0", false, true, true)]
    [InlineData("1.2.0", true, true, true)]
    [InlineData("1.2.0", true, false, false)]
    public async Task EndchanBeforeMagratheaMigratesCleanlyAcrossV113AndEarly12Startups(
        string previousSdk, bool hadAliases, bool enabled, bool hasEndchanRight)
    {
        const string pluginId = "meowchan.source.endchan";
        using TempDirectory root = new();
        string reference = Directory.CreateDirectory(Path.Combine(root.Path, "reference")).FullName;
        UpgradeProfileFixtureSupport.WriteEarly12Settings(reference, Path.Combine(reference, "downloads"));

        string profile = Directory.CreateDirectory(Path.Combine(root.Path, "endchan-profile")).FullName;
        string downloads = Directory.CreateDirectory(Path.Combine(root.Path, "downloads")).FullName;
        SourceMediaIntegrityPermission? expectedRight = hasEndchanRight
            ? new(pluginId, "endchan", true, 3) : null;
        Action<JsonObject>? addRight = expectedRight is null ? null : settings =>
        {
            string key = SourceMediaIntegrityPermission.CreateKey(pluginId, "endchan");
            settings["SourceMediaIntegrityPermissions"] = new JsonObject
            {
                [key] = new JsonObject
                {
                    ["PluginOwnerId"] = pluginId,
                    ["SourceId"] = "endchan",
                    ["AllowProviderSizeMd5Mismatch"] = true,
                    ["Revision"] = 3
                }
            };
        };

        bool isV113 = previousSdk == "1.1.0";
        if (isV113) UpgradeProfileFixtureSupport.WriteV113Settings(profile, downloads, addRight);
        else UpgradeProfileFixtureSupport.WriteEarly12Settings(profile, downloads, addRight);

        using DesktopPluginFixtures offline = new() { RejectAll = true };
        byte[]? originalV1State = null;
        await using (DesktopSessionHost referenceHost = UpgradeProfileFixtureSupport.CreateOfflineHost(
            reference, offline, admitProfileUpgrade: false))
        {
            await referenceHost.StartAsync().WaitAsync(Deadline);
            Assert.True(referenceHost.State == DesktopSessionState.Ready, referenceHost.StartupError);
            PluginSession referencePlugins = Assert.IsType<PluginSession>(referenceHost.Plugins);
            PluginActivationSnapshot shipped = UpgradeProfileFixtureSupport.Plugin(
                await referencePlugins.ProfileStore.ReadAsync(), pluginId);
            string manifestPath = Assert.IsType<string>(shipped.Candidates.Single().CandidatePath);
            PluginDescription target = shipped.Active!.Description;
            SourceDescription retained = target.Sources.Single(source => source.SourceId == "endchan");
            SourceDescription added = target.Sources.Single(source => source.SourceId == "magrathea");
            if (hadAliases)
                retained = retained with { Routes = [.. retained.Routes, .. added.Routes.Select(route => route with { IsCanonical = false })] };
            PluginDescription predecessor = isV113
                ? Endchan113.Describe()
                : target with { PluginVersion = "1.0.1", SdkVersion = previousSdk, Sources = [retained] };

            PluginProfileStore seedStore = new(profile);
            if (isV113)
            {
                var old = await UpgradeProfileFixtureSupport.StageDeliveredBundleAsync(
                    referencePlugins, Path.Combine(root.Path, "v113-endchan", "plugins"), manifestPath, predecessor, 0x61);
                await seedStore.ApplyStartupAsync([old.Candidate], 0);
                originalV1State = File.ReadAllBytes(seedStore.StorePath);
            }
            else
            {
                var first = await UpgradeProfileFixtureSupport.StageDeliveredBundleAsync(
                    referencePlugins, Path.Combine(root.Path, "early12-first", "plugins"), manifestPath, predecessor, 0x62);
                string[] restricted = hasEndchanRight ? ["endchan"] : [];
                PluginProfileSnapshot state = await seedStore.ApplyBundledStartupAsync([first.Candidate], [first.Proof], restricted, 0);
                if (!enabled)
                    await seedStore.SetEnabledAsync(pluginId, false, state.Revision);
                UpgradeProfileFixtureSupport.MarkEarly12ReadyProfile(profile, downloads);
            }
        }

        if (isV113)
        {
            await using (DesktopSessionHost first = UpgradeProfileFixtureSupport.CreateOfflineHost(
                profile, offline, admitProfileUpgrade: true, acceptBundledPlugins: false))
            {
                await first.StartAsync().WaitAsync(Deadline);
                Assert.True(first.State == DesktopSessionState.Ready, first.StartupError);
                PluginSession plugins = Assert.IsType<PluginSession>(first.Plugins);
                Assert.Equal(originalV1State!, File.ReadAllBytes(plugins.ProfileStore.PreV2BackupPath));
                PluginProfileSnapshot snapshot = await plugins.ProfileStore.ReadAsync();
                Assert.Null(UpgradeProfileFixtureSupport.Plugin(snapshot, pluginId).Active);
                BundledCandidateReselection row = Assert.Single(
                    (await plugins.ProfileStore.PreviewBundledReselectionsAsync()).Rows,
                    item => item.PluginId == pluginId);
                if (hasEndchanRight)
                {
                    Assert.False(row.CanConfirm);
                    Assert.Equal("inherited-grants", row.BlockedReason);
                    Assert.Empty(offline.Requests);
                    return;
                }
                Assert.True(row.CanConfirm, row.BlockedReason);
                await plugins.ProfileStore.ConfirmBundledReselectionAsync(row, snapshot.Revision);
            }

            await using DesktopSessionHost second = UpgradeProfileFixtureSupport.CreateOfflineHost(
                profile, offline, admitProfileUpgrade: true, acceptBundledPlugins: false);
            await second.StartAsync().WaitAsync(Deadline);
            Assert.True(second.State == DesktopSessionState.Ready, second.StartupError);
            AssertEndchanSplitActive(second, expectedEnabled: true, right: null);
        }
        else
        {
            foreach (bool accept in new[] { true, false })
            {
                await using DesktopSessionHost host = UpgradeProfileFixtureSupport.CreateOfflineHost(
                    profile, offline, admitProfileUpgrade: true, acceptBundledPlugins: accept);
                await host.StartAsync().WaitAsync(Deadline);
                Assert.True(host.State == DesktopSessionState.Ready, host.StartupError);
                AssertEndchanSplitActive(host, enabled, expectedRight);
                PluginSession plugins = Assert.IsType<PluginSession>(host.Plugins);
                Assert.True(File.Exists(plugins.ProfileStore.PreReselectionBackupPath));
            }
        }
        Assert.Empty(offline.Requests);

        static void AssertEndchanSplitActive(DesktopSessionHost host, bool expectedEnabled, SourceMediaIntegrityPermission? right)
        {
            PluginSession plugins = Assert.IsType<PluginSession>(host.Plugins);
            PluginActivationSnapshot plugin = UpgradeProfileFixtureSupport.Plugin(
                plugins.ProfileStore.ReadAsync().GetAwaiter().GetResult(), pluginId);
            Assert.NotNull(plugin.Active);
            Assert.Null(plugin.Problem);
            Assert.Equal(expectedEnabled, plugin.Enabled);
            Assert.Equal(new[] { "endchan", "magrathea" },
                plugin.Active.Configuration.SourceSettings.Keys.Order(StringComparer.Ordinal));
            foreach (var (sourceId, url) in new[]
            {
                ("endchan", "https://endchan.net/demo/res/123.html"),
                ("endchan", "https://endchan.org/demo/res/123.html"),
                ("magrathea", "https://magrathea.endchan.net/demo/thread/123.html")
            })
            {
                var adapter = Assert.Single(plugins.Sources, source => source.CanHandle(new Uri(url)));
                Assert.Equal(sourceId, adapter.Name);
                Assert.Equal(expectedEnabled, adapter.Enabled);
            }
            if (right is not null)
            {
                KeyValuePair<string, SourceMediaIntegrityPermission> saved = Assert.Single(host.Config.SourceMediaIntegrityPermissions);
                Assert.Equal(right, saved.Value);
                Assert.DoesNotContain(host.Config.SourceMediaIntegrityPermissions.Values, item => item.SourceId == "magrathea");
            }
        }
    }

    [Fact]
    public async Task V113BooruCatalogAndEarly12PendingFenceStartOfflineAndUpgradeSchemaOnce()
    {
        using TempDirectory root = new();
        using DesktopPluginFixtures offline = new() { RejectAll = true };

        // Part A: manifestless v1.1.3 profile with Schema 1 booru-catalog.json + Booru112 tabs.
        string v113Profile = Directory.CreateDirectory(Path.Combine(root.Path, "v113-booru")).FullName;
        string v113Downloads = Directory.CreateDirectory(Path.Combine(root.Path, "v113-downloads")).FullName;
        UpgradeProfileFixtureSupport.WriteV113Settings(v113Profile, v113Downloads);
        var (sourceCatalogPath, localOriginalPath) = UpgradeProfileFixtureSupport.WriteV113BooruCatalog(v113Profile, v113Downloads);
        UpgradeProfileFixtureSupport.WriteBooru112Tabs(v113Profile);
        byte[] originalCatalogBytes = File.ReadAllBytes(sourceCatalogPath);

        string workingProfile;
        await using (DesktopSessionHost first = UpgradeProfileFixtureSupport.CreateOfflineHost(
            v113Profile, offline, providers: [], admitProfileUpgrade: true))
        {
            await first.StartAsync().WaitAsync(Deadline);
            Assert.True(first.State == DesktopSessionState.Ready, first.StartupError);
            workingProfile = first.ProfileDirectory;
            Assert.NotEqual(v113Profile, workingProfile);
            BooruCatalogSnapshot catalog = Assert.IsType<BooruCatalogSnapshot>(first.ReadBooruCatalog());
            Assert.Equal(1, catalog.SchemaVersion);
            Assert.Equal(2, catalog.Posts.Count);
            BooruPostRecord linked = Assert.IsType<BooruPostRecord>(catalog.TryGetPost("danbooru", "42"));
            Assert.Equal(BooruOriginalIntent.Linked, linked.OriginalIntent);
            Assert.Equal(UpgradeProfileFixtureSupport.BooruAssetId, linked.LocalAssetId);
            Assert.Equal(localOriginalPath, linked.LocalPath);
            Assert.Single(linked.Findings);
            BooruPostRecord cancelled = Assert.IsType<BooruPostRecord>(catalog.TryGetPost("danbooru", "99"));
            Assert.Equal(BooruOriginalIntent.Cancelled, cancelled.OriginalIntent);
            Assert.Equal(BooruPostClaimRating.Sensitive, cancelled.Post.Rating);
            BooruWatcherRecord watcher = Assert.Single(catalog.Watchers);
            Assert.Equal("watcher-v113", watcher.WatcherId);
            Assert.Equal("42", watcher.HighWaterMark);
            Assert.True(watcher.BaselineEstablished);
        }

        // First scoped post upgrades Schema 1 -> Schema 2 and preserves exact Schema 1 bytes once.
        using (ProfileLease lease = ProfileLease.Acquire(workingProfile))
        {
            lease.Admission.CompleteStartup();
            BooruSearchTabState tabs = Assert.IsType<BooruSearchTabState>(new BooruSearchTabStore(lease).Read());
            Assert.Equal(BooruTabDocument.MaximumTabs, tabs.Tabs.Length);
            BooruCatalogStore store = new(workingProfile, lease);
            store.UpsertPost(new BooruPostClaim("e621", "777", BooruPostClaimPresence.None), DateTimeOffset.UnixEpoch);
            Assert.Equal(2, store.Read().SchemaVersion);
        }
        string preScopedBackup = Assert.Single(Directory.GetFiles(workingProfile, BooruCatalogStore.FileName + ".pre-scoped-*"));
        Assert.Equal(originalCatalogBytes, File.ReadAllBytes(preScopedBackup));
        Assert.Equal(originalCatalogBytes, File.ReadAllBytes(sourceCatalogPath));

        await using (DesktopSessionHost second = UpgradeProfileFixtureSupport.CreateOfflineHost(
            v113Profile, offline, providers: [], admitProfileUpgrade: true))
        {
            await second.StartAsync().WaitAsync(Deadline);
            Assert.True(second.State == DesktopSessionState.Ready, second.StartupError);
            Assert.Equal(workingProfile, second.ProfileDirectory);
            BooruCatalogSnapshot catalog = Assert.IsType<BooruCatalogSnapshot>(second.ReadBooruCatalog());
            Assert.Equal(2, catalog.SchemaVersion);
            Assert.Equal(3, catalog.Posts.Count);
            Assert.NotNull(catalog.TryGetPost(new BooruPostKey("e621", BooruPostKey.DefaultInstance, "777")));
            Assert.Equal(preScopedBackup, Assert.Single(Directory.GetFiles(workingProfile, BooruCatalogStore.FileName + ".pre-scoped-*")));
        }

        // Part B: early-1.2 profile with booru-content.json V1 + booru-content-pending.json Bit 29.
        string early12Profile = Directory.CreateDirectory(Path.Combine(root.Path, "early12-booru")).FullName;
        string early12Downloads = Directory.CreateDirectory(Path.Combine(root.Path, "early12-downloads")).FullName;
        UpgradeProfileFixtureSupport.WriteEarly12Settings(early12Profile, early12Downloads);
        UpgradeProfileFixtureSupport.WriteV113BooruCatalog(early12Profile, early12Downloads);
        UpgradeProfileFixtureSupport.WriteEarly12BooruContentV1(early12Profile);
        string pendingPath = UpgradeProfileFixtureSupport.WriteEarly12BooruPendingBit29(early12Profile);
        byte[] originalPendingBytes = File.ReadAllBytes(pendingPath);
        UpgradeProfileFixtureSupport.MarkEarly12ReadyProfile(early12Profile, early12Downloads);

        for (int start = 0; start < 2; start++)
        {
            await using DesktopSessionHost host = UpgradeProfileFixtureSupport.CreateOfflineHost(
                early12Profile, offline, providers: [], admitProfileUpgrade: true);
            await host.StartAsync().WaitAsync(Deadline);
            Assert.True(host.State == DesktopSessionState.Ready, host.StartupError);
            await host.DisposeAsync().AsTask().WaitAsync(Deadline);

            using ProfileLease lease = ProfileLease.Acquire(early12Profile);
            BooruContentProfileSnapshot content = new BooruContentProfileStore(lease).Load();
            Assert.Equal(BooruContentProfileState.Ready, content.State);
            Assert.False(content.UsesNamedProfiles);
            Assert.Equal(BooruPostClaimRating.Sensitive, content.Settings.MaximumRating);
            Assert.Equal("fixture_blocked_tag", content.Settings.GlobalBlacklist);
            BooruPendingContentStore pending = new(lease);
            Assert.Equal(BooruPendingContentStore.RecheckOriginal | BooruPostClaimPresence.Rating,
                pending.For(BooruPostKey.FromLegacy("danbooru", "99")));
            Assert.Equal(originalPendingBytes, File.ReadAllBytes(pendingPath));
        }
        Assert.Empty(offline.Requests);
    }

    [Fact]
    public async Task SettingsWithoutNewFieldsStartOfflineWithDefaultsAndMigrateRev2VerificationWindow()
    {
        using TempDirectory root = new();
        using DesktopPluginFixtures offline = new() { RejectAll = true };

        // Part A: realistic v1.1.3 settings.json without any 1.2 fields.
        string v113Profile = Directory.CreateDirectory(Path.Combine(root.Path, "v113-settings")).FullName;
        string v113Downloads = Directory.CreateDirectory(Path.Combine(root.Path, "v113-downloads")).FullName;
        string v113SettingsPath = UpgradeProfileFixtureSupport.WriteV113Settings(v113Profile, v113Downloads);
        byte[] originalV113Bytes = File.ReadAllBytes(v113SettingsPath);

        string workingProfile;
        await using (DesktopSessionHost host = UpgradeProfileFixtureSupport.CreateOfflineHost(
            v113Profile, offline, providers: [], admitProfileUpgrade: true))
        {
            await host.StartAsync().WaitAsync(Deadline);
            Assert.True(host.State == DesktopSessionState.Ready, host.StartupError);
            workingProfile = host.ProfileDirectory;
            Assert.NotEqual(v113Profile, workingProfile);
            Config cfg = host.Config;
            Assert.Null(cfg.LoadWarning);
            Assert.Equal("de", cfg.Language);
            Assert.Equal("Dark", cfg.Theme);
            Assert.Equal("Simple", cfg.WorkspaceMode);
            Assert.True(cfg.CompactDensity);
            Assert.Equal("Table", cfg.ArchiveThreadLayout);
            Assert.Equal(380, cfg.ArchiveSplitWidth);
            Assert.Equal(90, cfg.RecheckTimer);
            Assert.Equal(12, cfg.MaxParallelDownloads);
            Assert.Equal(40, cfg.ParallelDownloadsSafetyLimit);
            Assert.Equal(2_097_152, cfg.BandwidthLimiter);
            Assert.Equal(37, cfg.VideoVolume);
            Assert.True(cfg.VideoStartMuted);
            Assert.True(cfg.CloseToTray);
            Assert.False(cfg.MinimizeToTray);
            Assert.Equal(3, cfg.PluginMaximumProductionWorkers);
            Assert.Equal(7, cfg.PluginWorkerIdleMinutes);
            Assert.Equal(32, cfg.BooruCatalogLimitMiB);
            Assert.Equal(12, cfg.BooruSavedTabs);

            // Every new 1.2 limit/budget must default cleanly without rewriting settings.json on load.
            Assert.Equal(Config.CurrentPreferenceDefaultsRevision, cfg.PreferenceDefaultsRevision);
            Assert.True(cfg.TileHoverPreview);
            Assert.True(cfg.ReaderHoverEnlarge);
            Assert.Equal(DownloadQueue.CompletedMediaVerificationDefaultHours, cfg.CompletedMediaVerificationHours);
            Assert.Equal(DownloadQueue.CompletedMediaVerificationsDefaultPerMinute, cfg.CompletedMediaVerificationsPerMinute);
            Assert.Equal(Config.CompletedMediaVerificationBacklogDefault, cfg.CompletedMediaVerificationBacklog);
            Assert.Equal(VerifiedManifestStamp.HistoryDefault, cfg.MediaVerificationHistoryLimit);
            Assert.Equal(MediaStore.WriterManifestCacheDefaultMiB, cfg.WriterManifestCacheMiB);
            Assert.Equal(WorkStateStore.JournalStartupCacheDefaultMiB, cfg.JournalStartupCacheMiB);
            Assert.Equal(Config.ParallelDownloadsPerSourceDefault, cfg.ParallelDownloadsPerSource);
            Assert.Equal(Config.PluginSourcesPerWorkerDefault, cfg.PluginSourcesPerWorker);
            Assert.True(cfg.AdaptiveRecheckEnabled);
            Assert.True(cfg.CheckInactiveMediaOnlyOnChange);
            Assert.Equal(Config.DirtyResourceBudgetDefault, cfg.DirtyResourceBudget);
            Assert.Equal(Config.DirtyResourceBudgetDefault, host.WorkStateDirtyBudget);
            Assert.Equal(Config.TrayHostProbeMinutesDefault, cfg.TrayHostProbeMinutes);
            Assert.Equal(Registry.CompletionScanVisibleMillisecondsDefault, cfg.CompletionScanVisibleMilliseconds);
            Assert.Equal(Registry.CompletionScanTrayMillisecondsDefault, cfg.CompletionScanTrayMilliseconds);
            Assert.Equal(Config.DownloadTrimAfterJobsDefault, cfg.DownloadTrimAfterJobs);
            Assert.Equal(Config.BooruPreviewCacheMiBDefault, cfg.BooruPreviewCacheMiB);
            Assert.Equal(Config.ImageTileDiskCacheMiBDefault, cfg.ImageTileDiskCacheMiB);
            Assert.Equal(Config.PixelBufferReleaseSecondsDefault, cfg.PixelBufferReleaseSeconds);
            Assert.Equal(originalV113Bytes, File.ReadAllBytes(Path.Combine(workingProfile, "settings.json")));

            Config draft = cfg.Clone();
            draft.VideoVolume = 55;
            Assert.True(await host.ApplySettingsAsync(draft).WaitAsync(Deadline));
            Assert.Equal(originalV113Bytes, File.ReadAllBytes(Path.Combine(workingProfile, "settings.json.bak")));
        }
        Assert.Equal(originalV113Bytes, File.ReadAllBytes(v113SettingsPath));

        await using (DesktopSessionHost reopened = UpgradeProfileFixtureSupport.CreateOfflineHost(
            v113Profile, offline, providers: [], admitProfileUpgrade: true))
        {
            await reopened.StartAsync().WaitAsync(Deadline);
            Assert.True(reopened.State == DesktopSessionState.Ready, reopened.StartupError);
            Assert.Equal(55, reopened.Config.VideoVolume);
            Assert.Equal(DownloadQueue.CompletedMediaVerificationDefaultHours, reopened.Config.CompletedMediaVerificationHours);
        }

        // Part B: realistic early-1.2 settings.json with PreferenceDefaultsRevision 2 and 24 h default -> 72 h.
        string early12Profile = Directory.CreateDirectory(Path.Combine(root.Path, "early12-settings")).FullName;
        string early12Downloads = Directory.CreateDirectory(Path.Combine(root.Path, "early12-downloads")).FullName;
        string early12SettingsPath = UpgradeProfileFixtureSupport.WriteEarly12Settings(early12Profile, early12Downloads);
        byte[] originalEarly12Bytes = File.ReadAllBytes(early12SettingsPath);
        UpgradeProfileFixtureSupport.MarkEarly12ReadyProfile(early12Profile, early12Downloads);

        for (int start = 0; start < 2; start++)
        {
            await using DesktopSessionHost host = UpgradeProfileFixtureSupport.CreateOfflineHost(
                early12Profile, offline, providers: [], admitProfileUpgrade: true);
            await host.StartAsync().WaitAsync(Deadline);
            Assert.True(host.State == DesktopSessionState.Ready, host.StartupError);
            Assert.Equal(early12Profile, host.ProfileDirectory);
            // Start 0 migrates early-1.2 revision-2 defaults (24 h -> 72 h, hover on); after saving opt-out, start 1 keeps them.
            Assert.Equal(start == 0 ? 72 : 24, host.Config.CompletedMediaVerificationHours);
            Assert.Equal(start == 0, host.Config.TileHoverPreview);
            Assert.Equal(start == 0, host.Config.ReaderHoverEnlarge);
            Assert.Equal(45, host.Config.CompletedMediaVerificationsPerMinute);
            Assert.Equal(42, host.Config.VideoVolume);
            Assert.Equal(Config.CurrentPreferenceDefaultsRevision, host.Config.PreferenceDefaultsRevision);
            Assert.Equal(Config.PluginSourcesPerWorkerDefault, host.Config.PluginSourcesPerWorker);
            Assert.Equal(Config.ParallelDownloadsPerSourceDefault, host.Config.ParallelDownloadsPerSource);
            if (start == 0)
            {
                Assert.Equal(originalEarly12Bytes, File.ReadAllBytes(early12SettingsPath));
                Config draft = host.Config.Clone();
                draft.CompletedMediaVerificationHours = 24;
                draft.TileHoverPreview = false;
                draft.ReaderHoverEnlarge = false;
                Assert.True(await host.ApplySettingsAsync(draft).WaitAsync(Deadline));
                Assert.Equal(originalEarly12Bytes, File.ReadAllBytes(early12SettingsPath + ".bak"));
            }
        }
        Assert.Empty(offline.Requests);
    }

    [Fact]
    public async Task RealisticV113FullProfileUpgradesAndRestartsOffline()
    {
        const string fourChanId = "meowchan.official.4chan";
        const string endchanId = "meowchan.source.endchan";
        using TempDirectory root = new();
        string reference = Directory.CreateDirectory(Path.Combine(root.Path, "reference")).FullName;
        UpgradeProfileFixtureSupport.WriteEarly12Settings(reference, Path.Combine(reference, "downloads"));

        string source = Directory.CreateDirectory(Path.Combine(root.Path, "v113-full")).FullName;
        string downloads = Directory.CreateDirectory(Path.Combine(root.Path, "downloads")).FullName;
        UpgradeProfileFixtureSupport.WriteV113Settings(source, downloads);
        UpgradeProfileFixtureSupport.WriteV113SavedUrls(source, downloads);
        var (threadDir, mediaPath, _, _) = UpgradeProfileFixtureSupport.WriteIndentedV4MediaDirectory(downloads);
        await UpgradeProfileFixtureSupport.WriteV113ArchiveAsync(source, threadDir);
        UpgradeProfileFixtureSupport.WriteV113WorkState(source, downloads, mediaPath);
        UpgradeProfileFixtureSupport.WriteV113BooruCatalog(source, downloads);
        UpgradeProfileFixtureSupport.WriteBooru112Tabs(source);
        UpgradeProfileFixtureSupport.WriteV113PrivateTags(source);
        string sourcePackPath = UpgradeProfileFixtureSupport.ExtractV113RussianLanguagePack(Path.Combine(source, "LanguagePacks"));
        byte[] sourcePackBytes = File.ReadAllBytes(sourcePackPath);

        using DesktopPluginFixtures offline = new() { RejectAll = true };
        byte[] originalV1PluginBytes;
        await using (DesktopSessionHost referenceHost = UpgradeProfileFixtureSupport.CreateOfflineHost(
            reference, offline, admitProfileUpgrade: false))
        {
            await referenceHost.StartAsync().WaitAsync(Deadline);
            Assert.True(referenceHost.State == DesktopSessionState.Ready, referenceHost.StartupError);
            PluginSession referencePlugins = Assert.IsType<PluginSession>(referenceHost.Plugins);
            PluginProfileSnapshot referenceState = await referencePlugins.ProfileStore.ReadAsync();
            PluginActivationSnapshot shipped4Chan = UpgradeProfileFixtureSupport.Plugin(referenceState, fourChanId);
            PluginActivationSnapshot shippedEndchan = UpgradeProfileFixtureSupport.Plugin(referenceState, endchanId);
            var old4Chan = await UpgradeProfileFixtureSupport.StageDeliveredBundleAsync(
                referencePlugins, Path.Combine(root.Path, "v113-old-install", "plugins"),
                shipped4Chan.Candidates.Single().CandidatePath!,
                shipped4Chan.Active!.Description with { SdkVersion = "1.1.0" }, 0x71);
            var oldEndchan = await UpgradeProfileFixtureSupport.StageDeliveredBundleAsync(
                referencePlugins, Path.Combine(root.Path, "v113-old-install", "plugins"),
                shippedEndchan.Candidates.Single().CandidatePath!,
                Endchan113.Describe(), 0x72);
            PluginProfileStore seedStore = new(source);
            await seedStore.ApplyStartupAsync([old4Chan.Candidate, oldEndchan.Candidate], 0);
            originalV1PluginBytes = File.ReadAllBytes(seedStore.StorePath);
        }

        string sourceSettingsDigest = UpgradeProfileFixtureSupport.FileSha256(Path.Combine(source, "settings.json"));
        string sourceArchiveDigest = UpgradeProfileFixtureSupport.FileSha256(Path.Combine(source, "archive.db"));
        string workingProfile;

        // First startup: upgrades into <source>.1.2.0, migrates V1->V2 plugin state, surfaces confirmable reselections.
        await using (DesktopSessionHost first = UpgradeProfileFixtureSupport.CreateOfflineHost(
            source, offline, admitProfileUpgrade: true, acceptBundledPlugins: false))
        {
            await first.StartAsync().WaitAsync(Deadline);
            Assert.True(first.State == DesktopSessionState.Ready, first.StartupError);
            Assert.True(first.OfferProfileReturnAtStartup);
            workingProfile = first.ProfileDirectory;
            Assert.NotEqual(source, workingProfile);
            string backup = Assert.IsType<string>(first.PreUpgradeSnapshot);
            Assert.Equal(sourceArchiveDigest, UpgradeProfileFixtureSupport.FileSha256(Path.Combine(backup, ProfileSnapshot.DataName, "archive.db")));
            Assert.Equal(sourcePackBytes, File.ReadAllBytes(Path.Combine(workingProfile, "LanguagePacks", "ru.json")));
            Assert.Equal(1, Assert.IsType<BooruCatalogSnapshot>(first.ReadBooruCatalog()).SchemaVersion);
            Assert.Single(Assert.IsType<PrivateTagStoreSnapshot>(first.GetPrivateTagSnapshot().Snapshot).Tags);

            PluginSession plugins = Assert.IsType<PluginSession>(first.Plugins);
            Assert.Equal(originalV1PluginBytes, File.ReadAllBytes(plugins.ProfileStore.PreV2BackupPath));
            PluginProfileSnapshot state = await plugins.ProfileStore.ReadAsync();
            foreach (string id in new[] { fourChanId, endchanId })
            {
                BundledCandidateReselection row = Assert.Single(
                    (await plugins.ProfileStore.PreviewBundledReselectionsAsync()).Rows,
                    item => item.PluginId == id);
                Assert.True(row.CanConfirm, row.BlockedReason);
                state = await plugins.ProfileStore.ConfirmBundledReselectionAsync(row, state.Revision);
            }
            Assert.True(File.Exists(plugins.ProfileStore.PreReselectionBackupPath));
        }

        // Second startup: reopens published generation, activates 4chan + Endchan/Magrathea, restores thread & media.
        await using (DesktopSessionHost second = UpgradeProfileFixtureSupport.CreateOfflineHost(
            source, offline, admitProfileUpgrade: true, acceptBundledPlugins: false))
        {
            await second.StartAsync().WaitAsync(Deadline);
            Assert.True(second.State == DesktopSessionState.Ready, second.StartupError);
            Assert.Equal(workingProfile, second.ProfileDirectory);
            Assert.False(second.OfferProfileReturnAtStartup);
            PluginSession plugins = Assert.IsType<PluginSession>(second.Plugins);
            Assert.Contains(plugins.Sources, s => s.Name == "4chan" && s.Enabled);
            Assert.Contains(plugins.Sources, s => s.Name == "endchan" && s.Enabled);
            Assert.Contains(plugins.Sources, s => s.Name == "magrathea" && s.Enabled);
            Assert.Single(second.GetView().Threads, entry => entry.Snapshot.Id == UpgradeProfileFixtureSupport.ThreadId);
            await using ArchiveReader reader = await second.OpenArchiveReaderAsync();
            ArchivedThreadView thread = Assert.IsType<ArchivedThreadView>(
                await reader.ReadThreadAsync(UpgradeProfileFixtureSupport.ThreadId));
            Assert.Equal("Released 1.1.3 thread", thread.Summary.Title);
            MediaAssetSnapshot media = await MediaAssetReader.OpenAsync(thread.Summary.MediaDirectory);
            Assert.Equal(UpgradeProfileFixtureSupport.ThreadAssetId, Assert.Single(media.GetPage()).AssetId);
        }

        Assert.Equal(sourceSettingsDigest, UpgradeProfileFixtureSupport.FileSha256(Path.Combine(source, "settings.json")));
        Assert.Equal(sourceArchiveDigest, UpgradeProfileFixtureSupport.FileSha256(Path.Combine(source, "archive.db")));
        Assert.Empty(offline.Requests);
    }

    [Fact]
    public async Task RealisticEarly12FullProfileRecoversWalAndRestartsOffline()
    {
        const string fourChanId = "meowchan.official.4chan";
        using TempDirectory root = new();
        string reference = Directory.CreateDirectory(Path.Combine(root.Path, "reference")).FullName;
        UpgradeProfileFixtureSupport.WriteEarly12Settings(reference, Path.Combine(reference, "downloads"));

        string profile = Directory.CreateDirectory(Path.Combine(root.Path, "early12-full")).FullName;
        string downloads = Directory.CreateDirectory(Path.Combine(root.Path, "downloads")).FullName;
        string relocationTarget = Directory.CreateDirectory(Path.Combine(root.Path, "relocation-target")).FullName;
        string downloadVolume = Assert.IsType<string>(DownloadVolumeIdentity.Read(downloads, requireExistingDirectory: true));

        UpgradeProfileFixtureSupport.WriteEarly12Settings(profile, downloads, settings =>
        {
            settings["DownloadRootBinding"] = new JsonObject
            {
                ["Path"] = ProfileLease.NormalizeDirectory(downloads),
                ["Volume"] = downloadVolume
            };
        });
        UpgradeProfileFixtureSupport.WriteV113SavedUrls(profile, downloads);
        var (threadDir, mediaPath, _, _) = UpgradeProfileFixtureSupport.WriteIndentedV4MediaDirectory(downloads);
        UpgradeProfileFixtureSupport.WriteV113BooruCatalog(profile, downloads);
        UpgradeProfileFixtureSupport.WriteEarly12BooruContentV1(profile);
        UpgradeProfileFixtureSupport.WriteEarly12BooruPendingBit29(profile);

        using DesktopPluginFixtures offline = new() { RejectAll = true };
        string staleCandidateId;
        await using (DesktopSessionHost referenceHost = UpgradeProfileFixtureSupport.CreateOfflineHost(
            reference, offline, admitProfileUpgrade: false))
        {
            await referenceHost.StartAsync().WaitAsync(Deadline);
            Assert.True(referenceHost.State == DesktopSessionState.Ready, referenceHost.StartupError);
            PluginSession referencePlugins = Assert.IsType<PluginSession>(referenceHost.Plugins);
            PluginActivationSnapshot shipped4Chan = UpgradeProfileFixtureSupport.Plugin(
                await referencePlugins.ProfileStore.ReadAsync(), fourChanId);
            string manifestPath = Assert.IsType<string>(shipped4Chan.Candidates.Single().CandidatePath);
            PluginDescription description = shipped4Chan.Active!.Description;
            var install1 = await UpgradeProfileFixtureSupport.StageDeliveredBundleAsync(
                referencePlugins, Path.Combine(root.Path, "early-install-1", "plugins"), manifestPath, description, 0x81);
            var install2 = await UpgradeProfileFixtureSupport.StageDeliveredBundleAsync(
                referencePlugins, Path.Combine(root.Path, "early-install-2", "plugins"), manifestPath, description, 0x82);
            staleCandidateId = install1.Candidate.CandidateId;
            PluginProfileStore seedStore = new(profile);
            PluginProfileSnapshot state = await seedStore.ApplyBundledStartupAsync([install1.Candidate], [install1.Proof], [], 0);
            await seedStore.ApplyBundledStartupAsync([install2.Candidate], [install2.Proof], [], state.Revision);
        }

        // Publish profile.json Ready first, then plant simulated crash WAL files and pre-volume relocation journal.
        UpgradeProfileFixtureSupport.MarkEarly12ReadyProfile(profile, downloads);
        await UpgradeProfileFixtureSupport.WriteV113ArchiveAsync(profile, threadDir, walUpdatedTitle: "Recovered WAL thread");
        UpgradeProfileFixtureSupport.WriteV113WorkState(profile, downloads, mediaPath,
            includeEarlyReceipt: true, receiptVolume: downloadVolume, leaveWal: true);
        UpgradeProfileFixtureSupport.WriteEarly12PausedRelocationJournalWithoutVolumes(
            profile, relocationTarget, atCurrentName: false, wrongTargetDevice: false);

        for (int start = 0; start < 2; start++)
        {
            await using DesktopSessionHost host = UpgradeProfileFixtureSupport.CreateOfflineHost(
                profile, offline, admitProfileUpgrade: true, acceptBundledPlugins: false);
            await host.StartAsync().WaitAsync(Deadline);
            Assert.True(host.State == DesktopSessionState.Ready, host.StartupError);
            Assert.Equal(profile, host.ProfileDirectory);
            Assert.Equal(72, host.Config.CompletedMediaVerificationHours);
            Assert.Equal(Config.PluginSourcesPerWorkerDefault, host.Config.PluginSourcesPerWorker);

            await using (ArchiveReader reader = await host.OpenArchiveReaderAsync())
            {
                ArchivedThreadView thread = Assert.IsType<ArchivedThreadView>(
                    await reader.ReadThreadAsync(UpgradeProfileFixtureSupport.ThreadId));
                Assert.Equal("Recovered WAL thread", thread.Summary.Title);
            }

            ThreadWorkSnapshot work = Assert.Single(host.GetThreadWorkSnapshots(), entry => entry.Url == UpgradeProfileFixtureSupport.ThreadUrl);
            MediaWork row = Assert.Single(work.Media);
            Assert.Equal(MediaWorkStatus.Succeeded, row.Status);
            Assert.Equal(4, row.Attempts);
            Assert.Equal(downloadVolume, row.TargetVolume);
            Assert.NotNull(row.VerificationReceipt);
            Assert.Null(row.VerificationReceipt!.Stamp.AssetId);

            PluginSession plugins = Assert.IsType<PluginSession>(host.Plugins);
            PluginActivationSnapshot fourChan = UpgradeProfileFixtureSupport.Plugin(await plugins.ProfileStore.ReadAsync(), fourChanId);
            Assert.NotNull(fourChan.Active);
            Assert.DoesNotContain(fourChan.Candidates, candidate => candidate.CandidateId == staleCandidateId);
            Assert.Single(Directory.GetFiles(Path.GetDirectoryName(plugins.ProfileStore.StorePath)!, "state.pre-inventory-*.json"));

            StorageRelocationService relocation = Assert.IsType<StorageRelocationService>(host.StorageRelocation);
            StorageRelocationStatus relocationStatus = Assert.IsType<StorageRelocationStatus>(await relocation.GetStatusAsync());
            Assert.Equal(StorageRelocationState.Paused, relocationStatus.State);
            await host.DisposeAsync().AsTask().WaitAsync(Deadline);

            Assert.False(File.Exists(Path.Combine(profile, "archive.db-wal")));
            Assert.False(File.Exists(Path.Combine(profile, "work-state.sqlite-wal")));
            using ProfileLease lease = ProfileLease.Acquire(profile);
            RelocationJournal journal = Assert.IsType<RelocationJournal>(new StorageRelocationJournal(lease).Read());
            Assert.Equal(DownloadVolumeIdentity.Read(profile, requireExistingDirectory: true), journal.ProfileVolume);
            Assert.Equal(DownloadVolumeIdentity.Read(relocationTarget, requireExistingDirectory: true), journal.TargetVolume);
            Assert.Equal(BooruPendingContentStore.RecheckOriginal | BooruPostClaimPresence.Rating,
                new BooruPendingContentStore(lease).For(BooruPostKey.FromLegacy("danbooru", "99")));
            Assert.Equal(BooruContentProfileState.Ready, new BooruContentProfileStore(lease).Load().State);
        }
        Assert.Empty(offline.Requests);
    }
}

[Collection("Localization")]
public sealed class UpgradeProfileLanguageStartupTests : IDisposable
{
    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    [Fact]
    public async Task UpgradedV113ProfileLoadsReleasedRussianUserPackAcrossTwoStarts()
    {
        using TempDirectory root = new();
        string source = Directory.CreateDirectory(Path.Combine(root.Path, "v113-lang")).FullName;
        string downloads = Directory.CreateDirectory(Path.Combine(root.Path, "downloads")).FullName;
        UpgradeProfileFixtureSupport.WriteV113Settings(source, downloads, settings => settings["Language"] = "ru");
        string sourcePackPath = UpgradeProfileFixtureSupport.ExtractV113RussianLanguagePack(Path.Combine(source, "LanguagePacks"));
        byte[] originalPackBytes = File.ReadAllBytes(sourcePackPath);

        using DesktopPluginFixtures offline = new() { RejectAll = true };
        for (int start = 0; start < 2; start++)
        {
            await using DesktopSessionHost host = UpgradeProfileFixtureSupport.CreateOfflineHost(
                source, offline, providers: [], admitProfileUpgrade: true);
            await host.StartAsync().WaitAsync(TimeSpan.FromSeconds(45));
            Assert.True(host.State == DesktopSessionState.Ready, host.StartupError);
            Assert.Equal("ru", host.Config.Language);

            string workingPackDir = Path.Combine(host.ProfileDirectory, "LanguagePacks");
            Texts.Initialize(workingPackDir);
            Texts.SetLanguage(host.Config.Language);
            Assert.Empty(Texts.Warnings);
            Assert.Equal("ru", Texts.Language);
            Assert.Equal("Настройки", Texts.Own("settings.title"));
            Assert.Null(Texts.Own("plugins.filesHint"));
            Assert.Equal(originalPackBytes, File.ReadAllBytes(Path.Combine(workingPackDir, "ru.json")));
        }
        Assert.Equal(originalPackBytes, File.ReadAllBytes(sourcePackPath));
        Assert.Empty(offline.Requests);
    }
}
