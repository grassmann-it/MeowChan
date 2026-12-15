using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using MeowChan.Archive;
using MeowChan.Boards.FourChan;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Downloader;
using MeowChan.FolderSources;
using MeowChan.Persistence;
using MeowChan.Rules;
using MeowChan.Storage;
using MeowChan.Tags;
using MeowChan.Tests.Shared;
using Microsoft.Data.Sqlite;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using ArchiveCatalog = MeowChan.Archive.ArchiveCatalog;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ProfileUpgradeLinkTests
{
    [LinuxLinksFact]
    public async Task LargeExternalMediaAndItsLinksAreOutsideTheUpgradeAndReturn()
    {
        using TempDirectory root = new();
        string downloads = Directory.CreateDirectory(Path.Combine(root.Path, "downloads")).FullName;
        string outside = Directory.CreateDirectory(Path.Combine(root.Path, "outside")).FullName;
        string original = Path.Combine(downloads, "original.png");
        byte[] image = BooruUiFixtures.Png(7);
        await File.WriteAllBytesAsync(original, image);
        string large = Path.Combine(downloads, "large.bin");
        using (FileStream file = File.Create(large)) file.SetLength(1L << 30);
        string missing = Path.Combine(root.Path, "offline", "downloads");
        var links = new FileSystemInfo[]
        {
            File.CreateSymbolicLink(Path.Combine(downloads, "file-link"), original),
            Directory.CreateSymbolicLink(Path.Combine(downloads, "FK"), outside),
            Directory.CreateSymbolicLink(Path.Combine(downloads, "dangling-link"), missing),
            Directory.CreateSymbolicLink(Path.Combine(downloads, "cycle-link"), "cycle-link"),
        };
        string?[] targets = links.Select(link => link.LinkTarget).ToArray();
        string[] externalEntries = Directory.GetFileSystemEntries(downloads).Order(StringComparer.Ordinal).ToArray();
        string source = WriteLegacyProfile(root.Path, downloads);
        string thread = "https://boards.4chan.org/g/thread/123";
        string assignment = Path.Combine(downloads, "FK", "thread");
        File.WriteAllText(Path.Combine(source, "settings.json.bak"), JsonSerializer.Serialize(new { DownloadPath = missing }));
        File.WriteAllText(Path.Combine(source, "saved_urls.json"), JsonSerializer.Serialize(new
        {
            DownloadDirectories = new Dictionary<string, string> { [thread] = assignment }
        }));
        WriteBooruPath(source, original);
        var id = new ResourceId("4chan", "g", "123");
        using (ProfileLease lease = ProfileLease.Acquire(source))
        {
            lease.Admission.CompleteStartup();
            await using ArchiveCatalog archive = await ArchiveCatalog.OpenAsync(source, lease);
            await archive.RegisterThreadAsync(new(id, thread, "Archived thread", assignment, CaptureEnabled: false));
            new WorkStateStore(source, lease).CommitIntent(new WorkResource
            {
                Url = thread, OutputRoot = assignment, Generation = 2, Intent = WorkIntent.Suppressed, IsThread = true
            });
            Assert.True(LocalMediaObservation.TryCreate(id, downloads, Path.GetFileName(original),
                new string('c', 64), image.Length, Convert.ToHexStringLower(SHA256.HashData(image)),
                out var observation));
            new PrivateTagStore(source, lease).DefineAndSetMediaSubjects("local tag",
                [new MediaTagSubject.Local(observation!, null)]);
        }
        var expected = Directory.EnumerateFiles(source).Where(path => Path.GetFileName(path) is not
                (".meowchan-profile.lock" or ".ochan-profile.lock"))
            .ToDictionary(path => Path.GetFileName(path), File.ReadAllBytes, StringComparer.Ordinal);
        long profileBytes = expected.Values.Sum(bytes => (long)bytes.Length);
        long available = 2 * profileBytes;
        Assert.True(new FileInfo(large).Length > 100 * available);
        ProfileCopySpaceException failure = Assert.Throws<ProfileCopySpaceException>(() =>
            ProfileUpgrade.Open(source, root.Path, availableBytes: _ => available - 1));
        Assert.Equal(available, failure.RequiredBytes);
        Assert.Equal(available - 1, failure.AvailableBytes);
        Assert.False(ProfileUpgrade.HasPublishedGeneration(source));

        using (ProfileLease working = ProfileUpgrade.Open(source, root.Path, availableBytes: _ => available,
            progress: (path, _) => Assert.StartsWith(source, path, StringComparison.Ordinal)))
        {
            string backup = Assert.IsType<string>(ProfileUpgrade.SnapshotFor(working.ProfileDirectory));
            ProfileSnapshot snapshot = ProfileSnapshot.Read(backup);
            Assert.Empty(snapshot.ManagedMedia!);
            Assert.Null(snapshot.ExcludedMediaLinks);
            Assert.Equal(0, snapshot.MediaRelocationVersion);
            Assert.Equal(new[] { downloads, missing }, snapshot.Profile.ExternalMediaRoots);
            Assert.Equal(profileBytes, snapshot.Files.Sum(file => file.Length));
            Assert.Equal(expected.Keys.Order(StringComparer.Ordinal), snapshot.Files.Select(file => file.Name));
            snapshot.VerifyData(backup);
            snapshot.VerifyExternalMedia(backup);
            Assert.False(Directory.Exists(Path.Combine(backup, "media")));

            // The external root is allowed as a restore parent. The target is still a fresh directory.
            string restored = Path.Combine(downloads, "restored");
            snapshot.Restore(backup, restored, availableBytes: _ => profileBytes);
            foreach (string copy in new[] { source, working.ProfileDirectory, Path.Combine(backup, "data"), restored })
            {
                foreach (var (name, bytes) in expected) Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(copy, name)));
                Assert.False(Directory.Exists(Path.Combine(copy, "upgrade-downloads")));
                Assert.Equal(downloads, ReadDownloadPath(copy));
                Assert.Equal(original, ReadBooruPath(copy));
                Assert.Equal(assignment, JsonNode.Parse(File.ReadAllText(Path.Combine(copy, "saved_urls.json")))!
                    ["DownloadDirectories"]![thread]!.GetValue<string>());
                Assert.Equal(downloads, JsonNode.Parse(File.ReadAllText(Path.Combine(copy, PrivateTagStore.FileName)))!
                    ["LocalOccurrences"]![0]!["Directory"]!.GetValue<string>());
            }
            Assert.Equal(expected.Keys.Order(StringComparer.Ordinal), Directory.EnumerateFiles(restored)
                .Select(Path.GetFileName).Order(StringComparer.Ordinal));
            await using (ArchiveReader archive = await ArchiveReader.OpenAsync(restored))
                Assert.Equal(assignment, Assert.Single((await archive.ListThreadsAsync()).Items).MediaDirectory);
            using (ProfileLease restoredLease = ProfileLease.Acquire(restored))
                Assert.Equal(assignment, Assert.Single(new WorkStateStore(restored, restoredLease).LoadResources()).OutputRoot);
            Directory.Delete(restored, recursive: true);
        }

        var log = new LogCapture();
        using var logger = new LoggerConfiguration().WriteTo.Sink(log).CreateLogger();
        var reopened = DesktopSessionHost.OpenProfileForStartup(source, logger, temporary: false, progress: null, CancellationToken.None);
        using (reopened.Lease)
        {
            Assert.Equal(0, reopened.MediaLinksSkipped);
            Assert.False(reopened.LegacySourceChanged);
        }
        Assert.DoesNotContain(log.Events, entry => entry.Level == LogEventLevel.Warning);
        Assert.Equal(externalEntries, Directory.GetFileSystemEntries(downloads).Order(StringComparer.Ordinal));
        Assert.Equal(targets, links.Select(link => new FileInfo(link.FullName).LinkTarget));
        Assert.Equal(image, await File.ReadAllBytesAsync(original));
        Assert.Equal(1L << 30, new FileInfo(large).Length);
        Assert.False(Directory.Exists(missing));
    }

    [LinuxLinksFact]
    public void ExternalBooruFileLinkKeepsItsOriginalPath()
    {
        using TempDirectory root = new();
        string original = Path.Combine(root.Path, "private.png");
        File.WriteAllText(original, "private");
        string linked = Path.Combine(root.Path, "original.png");
        File.CreateSymbolicLink(linked, original);
        string source = WriteLegacyProfile(root.Path, Path.Combine(root.Path, "downloads"));
        WriteBooruPath(source, linked);
        using ProfileLease working = ProfileUpgrade.Open(source, root.Path);
        string backup = Assert.IsType<string>(ProfileUpgrade.SnapshotFor(working.ProfileDirectory));
        string restored = Path.Combine(root.Path, "restored");
        ProfileSnapshot.Read(backup).Restore(backup, restored);
        foreach (string profile in new[] { working.ProfileDirectory, restored })
        {
            Assert.Equal(linked, ReadBooruPath(profile));
            Assert.Empty(Directory.EnumerateFiles(profile, "*.png", SearchOption.AllDirectories));
        }
        Assert.Equal(original, new FileInfo(linked).LinkTarget);
        Assert.Equal("private", File.ReadAllText(linked));
    }

    [UnixLinksFact]
    public void ExplicitLinkedRootAndLinkedAncestorKeepTheirOriginalSpelling()
    {
        AssertLinkedRootIsPreserved(PathThroughLink);
        AssertLinkedRootIsPreserved((parent, target) =>
            Path.Combine(PathThroughLink(parent, Path.GetDirectoryName(target)!), Path.GetFileName(target)));

        static string PathThroughLink(string parent, string target)
        {
            string link = Path.Combine(parent, "root-link");
            Directory.CreateSymbolicLink(link, Path.GetRelativePath(parent, target));
            return link;
        }
    }

    [UnixLinksFact]
    public void MissingDownloadPathKeepsTheLinkedLegacyDefaultAsMetadata()
    {
        using TempDirectory root = new();
        string drive = Directory.CreateDirectory(Path.Combine(root.Path, "drive")).FullName;
        string downloads = Path.Combine(root.Path, "Downloads");
        Directory.CreateSymbolicLink(downloads, drive);
        string legacyDefault = Path.Combine(downloads, "oChan");
        string source = WriteLegacyProfile(root.Path, legacyDefault);
        const string settings = """{"Language":"de","AutomaticUpdateChecks":false}""";
        File.WriteAllText(Path.Combine(source, "settings.json"), settings);
        string original = Path.Combine(legacyDefault, "original.png");
        WriteBooruPath(source, original);

        using ProfileLease working = ProfileUpgrade.Open(source, legacyDefault);
        string backup = Assert.IsType<string>(ProfileUpgrade.SnapshotFor(working.ProfileDirectory));
        var snapshot = ProfileSnapshot.Read(backup);
        Assert.Equal(legacyDefault, Assert.Single(snapshot.Profile.ExternalMediaRoots));
        Directory.Move(drive, Path.Combine(root.Path, "detached"));
        string restored = Path.Combine(root.Path, "restored");
        snapshot.Restore(backup, restored);
        foreach (string profile in new[] { working.ProfileDirectory, restored })
        {
            Assert.Equal(settings, File.ReadAllText(Path.Combine(profile, "settings.json")));
            Assert.Equal(original, ReadBooruPath(profile));
            Assert.False(Directory.Exists(Path.Combine(profile, "upgrade-downloads")));
        }
    }

    [UnixLinksFact]
    public void OfflineAndCyclicDownloadRootsPassStartupWithoutResolvingLinks()
    {
        using TempDirectory root = new();
        string offline = Path.Combine(root.Path, "offline");
        string cycle = Path.Combine(root.Path, "cycle");
        string missing = Path.Combine(root.Path, "drive");
        Directory.CreateSymbolicLink(offline, missing);
        Directory.CreateSymbolicLink(cycle, cycle);
        foreach (string link in new[] { offline, cycle })
        {
            string downloads = Path.Combine(link, "downloads");
            string source = WriteLegacyProfile(root.Path, downloads, "profile-" + Path.GetFileName(link));
            string settings = File.ReadAllText(Path.Combine(source, "settings.json"));
            using ProfileLease working = ProfileUpgrade.Open(source, root.Path);
            string backup = Assert.IsType<string>(ProfileUpgrade.SnapshotFor(working.ProfileDirectory));
            Assert.Equal(downloads, Assert.Single(ProfileSnapshot.Read(backup).Profile.ExternalMediaRoots));
            Assert.Equal(downloads, ReadDownloadPath(working.ProfileDirectory));
            Assert.Equal(settings, File.ReadAllText(Path.Combine(source, "settings.json")));
            Assert.False(Directory.Exists(Path.Combine(working.ProfileDirectory, "upgrade-downloads")));
        }
        Assert.Empty(Directory.EnumerateDirectories(root.Path, "*.pending-*"));
        Assert.False(Directory.Exists(missing));
        Assert.Equal(missing, new DirectoryInfo(offline).LinkTarget);
        Assert.Equal(cycle, new DirectoryInfo(cycle).LinkTarget);
    }

    [UnixLinksFact]
    public void ExternalLinkPointingAtAProfileAncestorIsOnlyMetadata()
    {
        using TempDirectory root = new();
        string link = Path.Combine(root.Path, "root-link");
        string source = WriteLegacyProfile(root.Path, link);
        Directory.CreateSymbolicLink(link, root.Path);
        using ProfileLease working = ProfileUpgrade.Open(source, root.Path);
        Assert.Equal(link, Assert.Single(ProfileManifest.Read(working.ProfileDirectory)!.ExternalMediaRoots));
        Assert.Equal(link, ReadDownloadPath(working.ProfileDirectory));
        Assert.Equal(root.Path, new DirectoryInfo(link).LinkTarget);
        Assert.False(Directory.Exists(Path.Combine(working.ProfileDirectory, "upgrade-downloads")));
    }

    [WindowsJunctionFact]
    public void WindowsJunctionRootKeepsItsOriginalPath()
    {
        AssertLinkedRootIsPreserved((parent, target) => CreateJunction(Path.Combine(parent, "root-link"), target));
    }

    [WindowsJunctionFact]
    public void MainAndBackupCatalogKeepCaseVariantsOfTheSameJunction()
    {
        using TempDirectory root = new();
        string downloads = Directory.CreateDirectory(Path.Combine(root.Path, "downloads")).FullName;
        string outside = Directory.CreateDirectory(Path.Combine(root.Path, "outside")).FullName;
        string junction = CreateJunction(Path.Combine(downloads, "FK"), outside);
        try
        {
            string mainPath = Path.Combine(junction, "original.png");
            string backupPath = Path.Combine(downloads, "fk", "original.png");
            string source = WriteLegacyProfile(root.Path, downloads);
            WriteBooruPath(source, mainPath);
            WriteBooruPath(source, backupPath, backup: true);

            using ProfileLease working = ProfileUpgrade.Open(source, root.Path);
            string backup = Assert.IsType<string>(ProfileUpgrade.SnapshotFor(working.ProfileDirectory));
            string restored = Path.Combine(root.Path, "restored");
            Directory.Move(outside, Path.Combine(root.Path, "detached"));
            ProfileSnapshot.Read(backup).Restore(backup, restored);
            foreach (string profile in new[] { working.ProfileDirectory, restored })
            {
                Assert.Equal(downloads, ReadDownloadPath(profile));
                Assert.Equal(mainPath, ReadBooruPath(profile));
                Assert.Equal(backupPath, ReadBooruPath(profile, backup: true));
                Assert.False(Directory.Exists(Path.Combine(profile, "upgrade-downloads")));
            }
            Assert.NotNull(new DirectoryInfo(junction).LinkTarget);
        }
        finally
        {
            // Recursive Windows cleanup passes nested junctions to DeleteVolumeMountPoint (dotnet/runtime#86249).
            Directory.Delete(junction, recursive: false);
        }
    }

    internal static string CreateJunction(string link, string target)
    {
        using Process process = Process.Start(new ProcessStartInfo("cmd.exe")
        {
            ArgumentList = { "/d", "/c", "mklink", "/J", link, target },
            UseShellExecute = false,
            CreateNoWindow = true,
        })!;
        Assert.True(process.WaitForExit(10_000));
        Assert.Equal(0, process.ExitCode);
        Assert.True(File.GetAttributes(link).HasFlag(FileAttributes.ReparsePoint));
        return link;
    }

    [UnixLinksFact]
    public void InProfileMediaSubtreesAreSkippedByUpgradeAndManualBackup()
    {
        using TempDirectory root = new();
        string source = Path.Combine(root.Path, "legacy");
        string downloads = Path.Combine(source, "downloads");
        WriteLegacyProfile(root.Path, downloads);
        string nested = Directory.CreateDirectory(Path.Combine(source, "nested")).FullName;
        string previous = Path.Combine(nested, "previous-downloads");
        string folders = Path.Combine(source, "folder-source");
        string external = Path.Combine(root.Path, "offline-folder-source");
        string[] mediaRoots = [downloads, previous, folders, Path.Combine(source, "upgrade-downloads"),
            Path.Combine(source, "upgrade-downloads-old")];
        string missing = Path.Combine(root.Path, "missing");
        foreach (string directory in mediaRoots)
        {
            Directory.CreateDirectory(directory);
            using (FileStream file = File.Create(Path.Combine(directory, "large.bin"))) file.SetLength(1L << 30);
            Directory.CreateSymbolicLink(Path.Combine(directory, "FK"), missing);
        }

        File.WriteAllText(Path.Combine(source, "settings.json.bak"), JsonSerializer.Serialize(new { DownloadPath = previous }));
        string retained = Path.Combine(nested, "retained.txt");
        File.WriteAllText(retained, "profile payload");
        string prefixNeighbor = Path.Combine(source, "downloads-profile-data");
        Directory.CreateDirectory(prefixNeighbor);
        File.WriteAllText(Path.Combine(prefixNeighbor, "retained.txt"), "same prefix");
        string dbPath = Path.Combine(source, FolderSourceCatalog.FileName);
        using (SqliteConnection db = ArchiveSql.OpenConnection(dbPath, SqliteOpenMode.ReadWriteCreate))
        {
            using SqliteCommand command = db.CreateCommand();
            command.CommandText = """
                PRAGMA user_version=1;
                CREATE TABLE roots(path TEXT);
                INSERT INTO roots VALUES ($inside), ($outside), ($profile), (' '), (NULL);
                """;
            command.Parameters.AddWithValue("$inside", folders);
            command.Parameters.AddWithValue("$outside", external);
            command.Parameters.AddWithValue("$profile", source);
            command.ExecuteNonQuery();
        }

        using (ProfileLease.Acquire(source)) { } // Materialize the protocol marker before measuring profile bytes.
        long profileBytes = Directory.EnumerateFiles(source)
            .Where(path => Path.GetFileName(path) is not (".meowchan-profile.lock" or ".ochan-profile.lock"))
            .Sum(path => new FileInfo(path).Length) + new FileInfo(retained).Length
            + new FileInfo(Path.Combine(prefixNeighbor, "retained.txt")).Length;

        using (ProfileLease working = ProfileUpgrade.Open(source, root.Path, availableBytes: _ => 2 * profileBytes,
            progress: CheckProgress))
        {
            string backup = Assert.IsType<string>(ProfileUpgrade.SnapshotFor(working.ProfileDirectory));
            var snapshot = ProfileSnapshot.Read(backup);
            Assert.Equal(external, Assert.Single(snapshot.Profile.ExternalMediaRoots));
            Assert.Equal(profileBytes, snapshot.Files.Sum(file => file.Length));
            Assert.Empty(snapshot.ManagedMedia!);
            Assert.False(Directory.Exists(Path.Combine(backup, "media")));
            AssertProfileOnly(Path.Combine(backup, "data"));
            AssertProfileOnly(working.ProfileDirectory);
        }

        File.WriteAllText(Path.Combine(downloads, "new.txt"), "new media after upgrade");
        using (ProfileUpgrade.Open(source, root.Path, out bool sourceChanged)) Assert.False(sourceChanged);

        string manualBackup = Path.Combine(root.Path, "manual");
        using (ProfileLease original = ProfileLease.Acquire(source))
        {
            var manifest = ProfileManifest.New(Guid.NewGuid(), ProfileManifest.Ready, new(), []);
            var snapshot = ProfileSnapshot.CaptureManual(original, manualBackup, manifest, root.Path, _ => 2 * profileBytes,
                new(CheckProgress, null, CancellationToken.None));
            Assert.Equal(profileBytes, snapshot.Files.Sum(file => file.Length));
            AssertProfileOnly(Path.Combine(manualBackup, "data"));
            snapshot.VerifyData(manualBackup);
        }
        Assert.All(mediaRoots, directory =>
        {
            Assert.Equal(1L << 30, new FileInfo(Path.Combine(directory, "large.bin")).Length);
            Assert.Equal(missing, new DirectoryInfo(Path.Combine(directory, "FK")).LinkTarget);
        });

        void CheckProgress(string path, long _) => Assert.DoesNotContain(mediaRoots,
            directory => path == directory || path.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.Ordinal));

        void AssertProfileOnly(string profile)
        {
            Assert.All(mediaRoots, directory => Assert.False(Path.Exists(Path.Combine(profile, Path.GetRelativePath(source, directory)))));
            Assert.Equal(downloads, ReadDownloadPath(profile));
            Assert.Equal("profile payload", File.ReadAllText(Path.Combine(profile, "nested", "retained.txt")));
            Assert.Equal("same prefix", File.ReadAllText(Path.Combine(profile, "downloads-profile-data", "retained.txt")));
            Assert.Equal(File.ReadAllBytes(dbPath), File.ReadAllBytes(Path.Combine(profile, Path.GetFileName(dbPath))));
        }
    }

    [Fact]
    public async Task BothSnapshotsExcludeAnInProfileDownloadRootKnownOnlyFromHistoricalMediaAdmissions()
    {
        using TempDirectory root = new();
        string a = Path.Combine(root.Path, "a");
        string c = Path.Combine(root.Path, "c");
        string d = Path.Combine(root.Path, "d");
        string source = WriteLegacyProfile(root.Path, d);
        string b = Path.Combine(source, "nested", "old-downloads");
        File.WriteAllText(Path.Combine(source, "settings.json.bak"), JsonSerializer.Serialize(new { DownloadPath = c }));
        const string url = "https://boards.4chan.org/g/thread/123";
        ResourceId id = new("4chan", "g", "123");
        string directory = StorageLayout.GetThreadDirectory(b, id.Source, id.Board, "123");
        string original = Path.Combine(directory, "777.png");
        Uri mediaUrl = new("https://i.4cdn.org/g/777.png");
        byte[] image = BooruUiFixtures.Png(7);
        using (ProfileLease lease = ProfileLease.Acquire(source))
        {
            WorkStateStore work = new(source, lease);
            work.CommitIntent(new WorkResource { Url = url, OutputRoot = a, Generation = 1, IsThread = true, Intent = WorkIntent.Watching });
            await new SessionStore(source, lease).SaveAsync(new SessionSnapshot { ThreadUrls = [url], DownloadDirectories = { [url] = a } });
            await using ArchiveCatalog archive = await ArchiveCatalog.OpenAsync(source, lease);
            await archive.RegisterThreadAsync(new(id, url, "Fixture", StorageLayout.GetThreadDirectory(a, id.Source, id.Board, "123"), true));
            MediaRuleStore rules = new(source, lease);
            await rules.LoadAsync();
            using (ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter())
                await archive.GetOrCreateDecisionAdmittedAsync(admission, new CandidateMetadata(new(id, "777"),
                    mediaUrl, original, image.Length, null, "777.png", extension: ".png"), rules,
                    previouslySaved: true, registerMediaDirectory: true);
            FourChanImageBoard board = new();
            using MemoryStream bytes = new(image);
            await new MediaStore().CommitAsync(new DownloadItem(mediaUrl, original, board, board.GetThread(new Uri(url)),
                "777", originalFileName: "777.png"), bytes, CancellationToken.None);
            Assert.True(work.CommitMedia(new MediaWork { ResourceUrl = url, Generation = 1, MediaIdentifier = "777",
                DestinationPath = original, DownloadUrl = mediaUrl.AbsoluteUri, Status = MediaWorkStatus.Succeeded }));
        }
        File.WriteAllText(Path.Combine(source, "nested", "retained.txt"), "profile payload");

        string manifestPath = Path.Combine(directory, MediaStore.ManifestFileName);
        using (FileStream locked = new(manifestPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        using (ProfileLease lease = ProfileLease.Acquire(source))
        {
            await Assert.ThrowsAnyAsync<IOException>(() => MediaAssetReader.OpenAsync(directory));
            var profile = ProfileManifest.New(Guid.NewGuid(), ProfileManifest.Ready, new(), []);
            foreach (bool upgrade in new[] { false, true })
            {
                string kind = upgrade ? "upgrade" : "manual";
                string backup = Path.Combine(root.Path, "snapshots", kind);
                var snapshot = upgrade
                    ? ProfileSnapshot.CaptureUpgrade(lease, backup, profile, root.Path, _ => long.MaxValue, default)
                    : ProfileSnapshot.CaptureManual(lease, backup, profile, root.Path, _ => long.MaxValue, default);
                Assert.False(Directory.Exists(Path.Combine(backup, "data", "nested", "old-downloads")));
                snapshot.VerifyData(backup);
                string restored = Path.Combine(root.Path, "restored-" + kind);
                snapshot.Restore(backup, restored);
                Assert.False(Directory.Exists(Path.Combine(restored, "nested", "old-downloads")));
                Assert.Equal("profile payload", File.ReadAllText(Path.Combine(restored, "nested", "retained.txt")));
                await using ArchiveReader reader = await ArchiveReader.OpenAsync(restored);
                Assert.Contains(directory, await reader.GetMediaDirectoriesAsync(id));
            }
        }
        Assert.Equal(image, await File.ReadAllBytesAsync(original));
        Assert.Equal(original, Assert.Single((await MediaAssetReader.OpenAsync(directory)).GetPage(0, 1)).Path);
    }

    [LinuxLinksFact]
    public void LinksInTheProfileFailBeforeTheLeaseCanWrite()
    {
        using TempDirectory root = new();
        string source = WriteLegacyProfile(root.Path, Path.Combine(root.Path, "downloads"));
        string nested = Directory.CreateDirectory(Path.Combine(source, "nested")).FullName;
        string link = Path.Combine(nested, "link");
        File.CreateSymbolicLink(link, Path.Combine(root.Path, "missing"));
        string[] before = Directory.GetFileSystemEntries(source).Order(StringComparer.Ordinal).ToArray();
        string settings = File.ReadAllText(Path.Combine(source, "settings.json"));
        Assert.Equal(link, Assert.Throws<ProfileLinkedEntryException>(() => ProfileUpgrade.Open(source, root.Path)).Path);
        Assert.Equal(before, Directory.GetFileSystemEntries(source).Order(StringComparer.Ordinal));
        Assert.Equal(settings, File.ReadAllText(Path.Combine(source, "settings.json")));
        Assert.Equal(Path.Combine(root.Path, "missing"), new FileInfo(link).LinkTarget);
        Assert.False(ProfileUpgrade.HasPublishedGeneration(source));

        string alias = Path.Combine(root.Path, "profile-link");
        Directory.CreateSymbolicLink(alias, source);
        Assert.Equal(alias, Assert.Throws<ProfileLinkedEntryException>(() => ProfileUpgrade.Open(alias, root.Path)).Path);
        Assert.Equal(before, Directory.GetFileSystemEntries(source).Order(StringComparer.Ordinal));

        using ProfileLease lease = ProfileLease.Acquire(source);
        string manual = Path.Combine(root.Path, "manual");
        var manifest = ProfileManifest.New(Guid.NewGuid(), ProfileManifest.Ready, new(), []);
        Assert.Equal(link, Assert.Throws<ProfileLinkedEntryException>(() =>
            ProfileSnapshot.CaptureManual(lease, manual, manifest, root.Path, _ => long.MaxValue, default)).Path);
        Assert.False(Directory.Exists(manual));
    }

    [Fact]
    public void StartupLinkMessagesAreAvailableInAllTwelveLanguages()
    {
        string previous = Texts.Language;
        Texts.Initialize();
        try
        {
            Assert.Equal(12, Texts.Languages.Count);
            foreach (LanguageInfo language in Texts.Languages)
            {
                Texts.SetLanguage(language.Code);
                Assert.NotNull(Texts.Own("profile.upgrade.startupTitle"));
                Assert.NotNull(Texts.Own("profile.upgrade.mediaLinksSkipped"));
                Assert.NotNull(Texts.Own("profile.upgrade.linkedProfileEntry"));
                Assert.NotNull(Texts.Own("profile.upgrade.downloadRootUnavailable"));
                Assert.Contains(4.ToString(Texts.Culture), ProfileUpgradeCatalog.MediaLinksSkipped(4), StringComparison.Ordinal);
                const string path = "profile/nested/link";
                string message = App.StartupFailureMessage(new ProfileLinkedEntryException(path));
                Assert.Contains(path, message, StringComparison.Ordinal);
                Assert.NotEqual(Texts.T("profile.status.unexpected"), message);
            }
            Texts.SetLanguage("de");
            Assert.Equal("4 verknüpfte Einträge wurden unverändert gelassen.", ProfileUpgradeCatalog.MediaLinksSkipped(4));
            Assert.Contains("starte MeowChan neu", App.StartupFailureMessage(new ProfileLinkedEntryException("profile/link")),
                StringComparison.Ordinal);
        }
        finally { Texts.SetLanguage(previous); }
    }

    private static void AssertLinkedRootIsPreserved(Func<string, string, string> linkDownloads)
    {
        using TempDirectory root = new();
        string drive = Directory.CreateDirectory(Path.Combine(root.Path, "drive")).FullName;
        string physical = Directory.CreateDirectory(Path.Combine(drive, "downloads")).FullName;
        string outside = Directory.CreateDirectory(Path.Combine(root.Path, "outside")).FullName;
        File.WriteAllText(Path.Combine(physical, "original.png"), "original");
        File.WriteAllText(Path.Combine(outside, "private.png"), "private");
        string nestedLink = Path.Combine(physical, "FK");
        bool windows = OperatingSystem.IsWindows();
        if (windows) CreateJunction(nestedLink, outside);
        else Directory.CreateSymbolicLink(nestedLink, outside);
        string? downloads = null;
        try
        {
            downloads = linkDownloads(root.Path, physical);
            string source = WriteLegacyProfile(root.Path, downloads);
            WriteBooruPath(source, Path.Combine(downloads, "original.png"));
            using ProfileLease working = ProfileUpgrade.Open(source, root.Path);
            string backup = Assert.IsType<string>(ProfileUpgrade.SnapshotFor(working.ProfileDirectory));
            var snapshot = ProfileSnapshot.Read(backup);
            Assert.Empty(snapshot.ManagedMedia!);
            Assert.Equal(downloads, Assert.Single(snapshot.Profile.ExternalMediaRoots));
            Assert.NotNull(new DirectoryInfo(nestedLink).LinkTarget);
            Assert.Equal("original", File.ReadAllText(Path.Combine(physical, "original.png")));
            Assert.Equal("private", File.ReadAllText(Path.Combine(outside, "private.png")));
            string detached = Path.Combine(root.Path, "detached");
            Directory.Move(drive, detached);
            nestedLink = Path.Combine(detached, Path.GetRelativePath(drive, nestedLink));
            string restored = Path.Combine(root.Path, "restored");
            snapshot.Restore(backup, restored);
            foreach (string profile in new[] { working.ProfileDirectory, restored })
            {
                Assert.Equal(downloads, ReadDownloadPath(profile));
                Assert.Equal(Path.Combine(downloads, "original.png"), ReadBooruPath(profile));
                Assert.False(Directory.Exists(Path.Combine(profile, "upgrade-downloads")));
            }
            Assert.Equal(downloads, ReadDownloadPath(source));
        }
        finally
        {
            if (windows)
            {
                if (downloads is not null) Directory.Delete(downloads, recursive: false);
                Directory.Delete(nestedLink, recursive: false);
            }
        }
    }

    private static string WriteLegacyProfile(string parent, string downloads, string name = "legacy")
    {
        string profile = Directory.CreateDirectory(Path.Combine(parent, name)).FullName;
        File.WriteAllText(Path.Combine(profile, "settings.json"),
            JsonSerializer.Serialize(new { DownloadPath = downloads, Language = "de", AutomaticUpdateChecks = false }));
        return profile;
    }

    private static string ReadDownloadPath(string profile) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(profile, "settings.json")))!["DownloadPath"]!.GetValue<string>();

    private static void WriteBooruPath(string profile, string path, bool backup = false) =>
        File.WriteAllText(Path.Combine(profile, backup ? "booru-catalog.json.bak" : "booru-catalog.json"), JsonSerializer.Serialize(new
        {
            version = 1, posts = new[] { new { localAssetId = "asset", localPath = path } }
        }));

    private static string ReadBooruPath(string profile, bool backup = false) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(profile, backup ? "booru-catalog.json.bak" : "booru-catalog.json")))!["posts"]![0]!["localPath"]!.GetValue<string>();

    private sealed class LogCapture : ILogEventSink
    {
        internal List<LogEvent> Events { get; } = [];
        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }
}

internal sealed class LinuxLinksFactAttribute : FactAttribute
{
    public LinuxLinksFactAttribute()
    {
        if (!OperatingSystem.IsLinux()) Skip = "Exercises Linux filesystem symlinks.";
    }
}

internal sealed class UnixLinksFactAttribute : FactAttribute
{
    public UnixLinksFactAttribute()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) Skip = "Exercises Unix filesystem symlinks.";
    }
}

internal sealed class WindowsJunctionFactAttribute : FactAttribute
{
    public WindowsJunctionFactAttribute()
    {
        if (!OperatingSystem.IsWindows()) Skip = "Requires a Windows directory junction.";
    }
}
