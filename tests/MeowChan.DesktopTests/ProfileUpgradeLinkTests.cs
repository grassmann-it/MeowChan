using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Persistence;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using ArchiveCatalog = MeowChan.Archive.ArchiveCatalog;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ProfileUpgradeLinkTests
{
    [LinuxLinksFact]
    public void ExternalFileAndDirectoryLinksAreSkippedInUpgradeAndReturn()
    {
        using TempDirectory root = new();
        string downloads = Directory.CreateDirectory(Path.Combine(root.Path, "downloads")).FullName;
        string nested = Directory.CreateDirectory(Path.Combine(downloads, "nested")).FullName;
        string outside = Directory.CreateDirectory(Path.Combine(root.Path, "outside")).FullName;
        string original = Path.Combine(outside, "private.png");
        File.WriteAllText(original, "private");
        File.WriteAllText(Path.Combine(downloads, "top.png"), "top");
        File.WriteAllText(Path.Combine(nested, "nested.png"), "nested");
        string source = WriteLegacyProfile(root.Path, downloads);
        var links = new FileSystemInfo[]
        {
            File.CreateSymbolicLink(Path.Combine(downloads, "file-link"), original),
            Directory.CreateSymbolicLink(Path.Combine(downloads, "FK"), outside),
            File.CreateSymbolicLink(Path.Combine(nested, "dangling-link"), original + ".missing"),
            Directory.CreateSymbolicLink(Path.Combine(nested, "cycle-link"), downloads),
        };
        string?[] targets = links.Select(link => link.LinkTarget).ToArray();
        string[] expected = links.Select(link => link.FullName).Order(StringComparer.Ordinal).ToArray();
        string assignment = Path.Combine(links[1].FullName, "board");
        File.WriteAllText(Path.Combine(source, "saved_urls.json"), JsonSerializer.Serialize(new
        {
            DownloadDirectories = new Dictionary<string, string> { ["test"] = assignment }
        }));
        var log = new LogCapture();
        using var logger = new LoggerConfiguration().WriteTo.Sink(log).CreateLogger();
        var startup = DesktopSessionHost.OpenProfileForStartup(source, logger, temporary: false, progress: null, CancellationToken.None);
        using ProfileLease working = startup.Lease;
        Assert.Equal(expected.Length, startup.MediaLinksSkipped);
        LogEvent warning = Assert.Single(log.Events, entry => entry.Level == LogEventLevel.Warning);
        Assert.Equal(expected.Length, Assert.IsType<ScalarValue>(warning.Properties["Count"]).Value);
        Assert.Equal(expected, Assert.IsType<SequenceValue>(warning.Properties["LinkedPaths"]).Elements
            .Select(value => Assert.IsType<string>(Assert.IsType<ScalarValue>(value).Value)));

        string backup = Assert.IsType<string>(startup.Snapshot);
        var snapshot = ProfileSnapshot.Read(backup);
        Assert.Equal(expected, snapshot.ExcludedMediaLinks);
        var media = Assert.Single(snapshot.ManagedMedia!);
        Assert.Equal(new[] { Path.Combine("nested", "nested.png"), "top.png" }, media.Files.Select(file => file.Name));
        Assert.Equal("nested", Assert.Single(media.Directories!));
        snapshot.VerifyExternalMedia(backup);
        string restored = Path.Combine(root.Path, "restored");
        snapshot.Restore(backup, restored);
        foreach (string profile in new[] { working.ProfileDirectory, restored })
        {
            string owned = ReadDownloadPath(profile);
            Assert.StartsWith(profile + Path.DirectorySeparatorChar, owned, StringComparison.Ordinal);
            Assert.Equal("top", File.ReadAllText(Path.Combine(owned, "top.png")));
            Assert.Equal("nested", File.ReadAllText(Path.Combine(owned, "nested", "nested.png")));
            foreach (FileSystemInfo link in links)
            {
                string absent = Path.Combine(owned, Path.GetRelativePath(downloads, link.FullName));
                Assert.False(Path.Exists(absent));
                Assert.Null(new FileInfo(absent).LinkTarget);
            }
            string mapped = JsonNode.Parse(File.ReadAllText(Path.Combine(profile, "saved_urls.json")))!["DownloadDirectories"]!["test"]!.GetValue<string>();
            Assert.Equal(Path.Combine(owned, "FK", "board"), mapped);
        }
        Assert.Equal(downloads, ReadDownloadPath(source));
        Assert.Equal("private", File.ReadAllText(original));
        Assert.Equal(targets, links.Select(link => new FileInfo(link.FullName).LinkTarget));

        ProfileUpgrade.Complete(working, []);
        working.Dispose();
        var reopened = DesktopSessionHost.OpenProfileForStartup(source, logger, temporary: false, progress: null, CancellationToken.None);
        using (reopened.Lease) Assert.Equal(0, reopened.MediaLinksSkipped);
        Assert.Single(log.Events, entry => entry.Level == LogEventLevel.Warning);
    }

    [LinuxLinksFact]
    public void SelectedBooruFileLinkIsRecordedAndItsRelocatedPathStaysAbsent()
    {
        using TempDirectory root = new();
        string original = Path.Combine(root.Path, "private.png");
        File.WriteAllText(original, "private");
        string shared = Directory.CreateDirectory(Path.Combine(root.Path, "shared")).FullName;
        string linked = Path.Combine(shared, "original.png");
        File.CreateSymbolicLink(linked, original);
        string source = WriteLegacyProfile(root.Path, Path.Combine(root.Path, "downloads"));
        File.WriteAllText(Path.Combine(source, "booru-catalog.json"), JsonSerializer.Serialize(new
        {
            version = 1, posts = new[] { new { localAssetId = "asset", localPath = linked } }
        }));
        using ProfileLease working = ProfileUpgrade.Open(source, root.Path);
        string backup = Assert.IsType<string>(ProfileUpgrade.SnapshotFor(working.ProfileDirectory));
        var snapshot = ProfileSnapshot.Read(backup);
        Assert.Equal(linked, Assert.Single(snapshot.ExcludedMediaLinks!));
        Assert.Empty(Assert.Single(snapshot.ManagedMedia!, media => media.Root == shared).Files);
        string restored = Path.Combine(root.Path, "restored");
        snapshot.Restore(backup, restored);
        foreach (string profile in new[] { working.ProfileDirectory, restored })
        {
            string mapped = JsonNode.Parse(File.ReadAllText(Path.Combine(profile, "booru-catalog.json")))!["posts"]![0]!["localPath"]!.GetValue<string>();
            Assert.StartsWith(profile + Path.DirectorySeparatorChar, mapped, StringComparison.Ordinal);
            Assert.Null(new FileInfo(mapped).LinkTarget);
            Assert.False(File.Exists(mapped));
        }
        Assert.Equal(original, new FileInfo(linked).LinkTarget);
        Assert.Equal("private", File.ReadAllText(linked));
    }

    [UnixLinksFact]
    public async Task BooruAndArchiveCaseAliasesOfAnExcludedLinkRestoreWithTheSourceOffline()
    {
        using TempDirectory root = new();
        string downloads = Directory.CreateDirectory(Path.Combine(root.Path, "downloads")).FullName;
        string outside = Directory.CreateDirectory(Path.Combine(root.Path, "outside")).FullName;
        string link = Path.Combine(downloads, "FK");
        string alias = Path.Combine(downloads, "fk");
        Directory.CreateSymbolicLink(link, outside);
        Directory.CreateDirectory(Path.Combine(outside, "thread"));
        File.WriteAllText(Path.Combine(outside, "thread", "original.png"), "outside");
        string archivePath = Path.Combine(alias, "thread");
        string booruPath = Path.Combine(archivePath, "original.png");
        string source = WriteLegacyProfile(root.Path, downloads);
        WriteBooruPath(source, booruPath);
        using (ProfileLease lease = ProfileLease.Acquire(source))
        {
            await using ArchiveCatalog archive = await ArchiveCatalog.OpenAsync(source, lease);
            await archive.RegisterThreadAsync(new(new("4chan", "g", "123"), "https://boards.4chan.org/g/thread/123",
                "Archived thread", archivePath, CaptureEnabled: false));
        }

        string working;
        string backup;
        if (RegularProfileFile.GetUnixLinkIdentity(alias) is not null)
        {
            using ProfileLease lease = ProfileUpgrade.Open(source, root.Path);
            working = lease.ProfileDirectory;
            backup = Assert.IsType<string>(ProfileUpgrade.SnapshotFor(working));
        }
        else
        {
            // Model the lookup on a case-insensitive mount while keeping the inventory spelling intact.
            string Lookup(string entry)
            {
                Assert.False(entry.StartsWith(alias + Path.DirectorySeparatorChar, StringComparison.Ordinal));
                return entry == alias ? link : entry;
            }

            string generation = Path.Combine(root.Path, "generation");
            backup = Path.Combine(generation, ProfileUpgrade.SnapshotDirectoryName);
            working = Path.Combine(generation, ProfileUpgrade.WorkingDirectoryName);
            var profile = ProfileManifest.New(Guid.NewGuid(), ProfileManifest.Preparing, new(), []);
            using ProfileLease lease = ProfileLease.Acquire(source);
            var captured = ProfileSnapshot.CaptureUpgrade(lease, backup, profile, root.Path, _ => long.MaxValue, default,
                mediaReferenceLookup: Lookup);
            captured.Write(backup);
            captured.RestoreData(backup, working, default);
            ProfileMediaRelocation.Apply(captured, backup, working, working, default);
        }

        var snapshot = ProfileSnapshot.Read(backup);
        Assert.Equal(link, Assert.Single(snapshot.ExcludedMediaLinks!));
        Assert.Equal(link, snapshot.ExcludedMediaReferences![booruPath]);
        Assert.Equal(link, snapshot.ExcludedMediaReferences[archivePath]);
        Directory.Move(downloads, Path.Combine(root.Path, "detached-downloads"));
        Directory.Move(outside, Path.Combine(root.Path, "detached-outside"));
        string restored = Path.Combine(root.Path, "restored");
        snapshot.Restore(backup, restored);
        foreach (string profile in new[] { working, restored })
        {
            string owned = ReadDownloadPath(profile);
            string mapped = Path.Combine(owned, "fk", "thread");
            Assert.Equal(Path.Combine(mapped, "original.png"), ReadBooruPath(profile));
            await using ArchiveReader archive = await ArchiveReader.OpenAsync(profile);
            Assert.Equal(mapped, Assert.Single((await archive.ListThreadsAsync()).Items).MediaDirectory);
            Assert.False(Path.Exists(Path.Combine(owned, "fk")));
        }
    }

    [LinuxLinksFact]
    public void ASeparateLowercaseDirectoryKeepsItsReferencedOriginalOnCaseSensitiveVolumes()
    {
        using TempDirectory root = new();
        string downloads = Directory.CreateDirectory(Path.Combine(root.Path, "downloads")).FullName;
        string lower = Directory.CreateDirectory(Path.Combine(downloads, "fk")).FullName;
        string link = Path.Combine(downloads, "FK");
        Directory.CreateSymbolicLink(link, Path.Combine(root.Path, "offline"));
        string original = Path.Combine(lower, "original.png");
        File.WriteAllText(original, "regular original");
        string source = WriteLegacyProfile(root.Path, downloads);
        WriteBooruPath(source, original);

        using ProfileLease lease = ProfileUpgrade.Open(source, root.Path);
        string backup = Assert.IsType<string>(ProfileUpgrade.SnapshotFor(lease.ProfileDirectory));
        var snapshot = ProfileSnapshot.Read(backup);
        Assert.Equal(link, Assert.Single(snapshot.ExcludedMediaLinks!));
        Assert.Empty(snapshot.ExcludedMediaReferences!);
        string restored = Path.Combine(root.Path, "restored");
        snapshot.Restore(backup, restored);
        Assert.Equal("regular original", File.ReadAllText(ReadBooruPath(lease.ProfileDirectory)));
        Assert.Equal("regular original", File.ReadAllText(ReadBooruPath(restored)));
    }

    [UnixLinksFact]
    public void ExplicitLinkedRootAndLinkedAncestorKeepRegularMediaInBothCopies()
    {
        AssertLinkedRootIsCopied(PathThroughLink);
        AssertLinkedRootIsCopied((parent, target) =>
            Path.Combine(PathThroughLink(parent, Path.GetDirectoryName(target)!), Path.GetFileName(target)));

        static string PathThroughLink(string parent, string target)
        {
            string link = Path.Combine(parent, "root-link");
            Directory.CreateSymbolicLink(link, Path.GetRelativePath(parent, target));
            return link;
        }
    }

    [UnixLinksFact]
    public void MissingDownloadPathUsesTheLinkedLegacyDefaultInBothCopies()
    {
        using TempDirectory root = new();
        string drive = Directory.CreateDirectory(Path.Combine(root.Path, "drive")).FullName;
        string physical = Directory.CreateDirectory(Path.Combine(drive, "oChan")).FullName;
        string downloads = Path.Combine(root.Path, "Downloads");
        Directory.CreateSymbolicLink(downloads, drive);
        string legacyDefault = Path.Combine(downloads, "oChan");
        string source = WriteLegacyProfile(root.Path, legacyDefault);
        File.WriteAllText(Path.Combine(source, "settings.json"), """{"Language":"de","AutomaticUpdateChecks":false}""");
        File.WriteAllText(Path.Combine(physical, "original.png"), "default download");
        WriteBooruPath(source, Path.Combine(legacyDefault, "original.png"));

        using ProfileLease working = ProfileUpgrade.Open(source, legacyDefault);
        string backup = Assert.IsType<string>(ProfileUpgrade.SnapshotFor(working.ProfileDirectory));
        Assert.Equal("default download", File.ReadAllText(ReadBooruPath(working.ProfileDirectory)));
        Directory.Move(drive, Path.Combine(root.Path, "detached"));
        string restored = Path.Combine(root.Path, "restored");
        ProfileSnapshot.Read(backup).Restore(backup, restored);
        Assert.Equal(Path.Combine(ReadDownloadPath(restored), "original.png"), ReadBooruPath(restored));
        Assert.Equal("default download", File.ReadAllText(ReadBooruPath(restored)));
    }

    [UnixLinksFact]
    public void CaseVariantOfLinkedDownloadRootRelocatesToTheSameCopiedOriginal()
    {
        using TempDirectory root = new();
        string drive = Directory.CreateDirectory(Path.Combine(root.Path, "drive")).FullName;
        string downloads = Path.Combine(root.Path, "DL");
        string alias = Path.Combine(root.Path, "dl");
        Directory.CreateSymbolicLink(downloads, drive);
        File.WriteAllText(Path.Combine(drive, "original.png"), "linked original");
        string source = WriteLegacyProfile(root.Path, downloads);
        WriteBooruPath(source, Path.Combine(alias, "original.png"));

        string working;
        string backup;
        if (RegularProfileFile.GetUnixLinkIdentity(alias) is not null)
        {
            using ProfileLease lease = ProfileUpgrade.Open(source, root.Path);
            working = lease.ProfileDirectory;
            backup = Assert.IsType<string>(ProfileUpgrade.SnapshotFor(working));
        }
        else
        {
            string generation = Path.Combine(root.Path, "generation");
            backup = Path.Combine(generation, ProfileUpgrade.SnapshotDirectoryName);
            working = Path.Combine(generation, ProfileUpgrade.WorkingDirectoryName);
            var manifest = ProfileManifest.New(Guid.NewGuid(), ProfileManifest.Preparing, new(), []);
            using ProfileLease lease = ProfileLease.Acquire(source);
            ProfileSnapshot captured = ProfileSnapshot.CaptureUpgrade(lease, backup, manifest, root.Path, _ => long.MaxValue, default,
                mediaReferenceLookup: path => path == alias ? downloads : path);
            captured.Write(backup);
            captured.RestoreData(backup, working, default);
            ProfileMediaRelocation.Apply(captured, backup, working, working, default);
        }

        ProfileSnapshot snapshot = ProfileSnapshot.Read(backup);
        Assert.Equal(downloads, snapshot.MediaRootAliases![alias]);
        Assert.Single(snapshot.ManagedMedia!);
        Directory.Move(drive, Path.Combine(root.Path, "detached"));
        string restored = Path.Combine(root.Path, "restored");
        snapshot.Restore(backup, restored);
        foreach (string profile in new[] { working, restored })
        {
            Assert.Equal(Path.Combine(ReadDownloadPath(profile), "original.png"), ReadBooruPath(profile));
            Assert.Equal("linked original", File.ReadAllText(ReadBooruPath(profile)));
        }
    }

    [UnixLinksFact]
    public void RootLinkResolvesParentAfterFollowingAnIntermediateLink()
    {
        AssertLinkedRootIsCopied((parent, intended) =>
        {
            string pool = Directory.CreateDirectory(Path.Combine(parent, "pool")).FullName;
            string mistaken = Directory.CreateDirectory(Path.Combine(pool, Path.GetFileName(intended))).FullName;
            File.WriteAllText(Path.Combine(mistaken, "original.png"), "wrong drive");
            string active = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(intended)!, "active")).FullName;
            Directory.CreateSymbolicLink(Path.Combine(pool, "active"), active);
            string link = Path.Combine(parent, "root-link");
            Directory.CreateSymbolicLink(link, Path.Combine(pool, "active", "..", Path.GetFileName(intended)));
            return link;
        });
    }

    [UnixLinksFact]
    public void OfflineAndCyclicDownloadRootsLeaveTheSourceUnchangedAndCanRetry()
    {
        AssertUnavailableRootCanRetry(cycle: false);
        AssertUnavailableRootCanRetry(cycle: true);
    }

    private static void AssertUnavailableRootCanRetry(bool cycle)
    {
        using TempDirectory root = new();
        string link = Path.Combine(root.Path, "root-link");
        string target = Path.Combine(root.Path, "drive");
        Directory.CreateSymbolicLink(link, cycle ? link : target);
        string downloads = Path.Combine(link, "downloads");
        string source = WriteLegacyProfile(root.Path, downloads);
        string settings = File.ReadAllText(Path.Combine(source, "settings.json"));
        var error = Assert.Throws<ProfileDownloadRootUnavailableException>(() => ProfileUpgrade.Open(source, root.Path));
        Assert.Equal(downloads, error.Path);
        Assert.Contains(downloads, App.StartupFailureMessage(error), StringComparison.Ordinal);
        Assert.False(ProfileUpgrade.HasPublishedGeneration(source));
        Assert.Empty(Directory.EnumerateDirectories(root.Path, "*.pending-*"));
        Assert.Equal(Path.Combine(source, "settings.json"), Assert.Single(Directory.EnumerateFileSystemEntries(source)));
        Assert.Equal(settings, File.ReadAllText(Path.Combine(source, "settings.json")));
        Assert.Equal(cycle ? link : target, new DirectoryInfo(link).LinkTarget);

        Directory.CreateDirectory(Path.Combine(target, "downloads"));
        File.WriteAllText(Path.Combine(target, "downloads", "original.png"), "original");
        if (cycle)
        {
            File.Delete(link);
            Directory.CreateSymbolicLink(link, target);
        }
        using ProfileLease working = ProfileUpgrade.Open(source, root.Path);
        Assert.Equal("original", File.ReadAllText(Path.Combine(ReadDownloadPath(working.ProfileDirectory), "original.png")));
    }

    [UnixLinksFact]
    public void PhysicalDownloadRootCannotOverlapTheSourceProfile()
    {
        using TempDirectory root = new();
        string link = Path.Combine(root.Path, "root-link");
        string source = WriteLegacyProfile(root.Path, link);
        Directory.CreateSymbolicLink(link, root.Path);
        var error = Assert.Throws<InvalidDataException>(() => ProfileUpgrade.Open(source, root.Path));
        Assert.Contains(link, error.Message, StringComparison.Ordinal);
        Assert.Contains("overlaps the source profile", error.Message, StringComparison.Ordinal);
        Assert.False(ProfileUpgrade.HasPublishedGeneration(source));
        Assert.Equal(Path.Combine(source, "settings.json"), Assert.Single(Directory.EnumerateFileSystemEntries(source)));
    }

    [WindowsJunctionFact]
    public void WindowsJunctionRootIsCopiedAndNestedLinksStayExcluded()
    {
        AssertLinkedRootIsCopied((parent, target) => CreateJunction(Path.Combine(parent, "root-link"), target));
    }

    [WindowsJunctionFact]
    public void MainAndBackupCatalogExcludeCaseVariantsOfTheSameJunctionOnRestore()
    {
        using TempDirectory root = new();
        string downloads = Directory.CreateDirectory(Path.Combine(root.Path, "downloads")).FullName;
        string outside = Directory.CreateDirectory(Path.Combine(root.Path, "outside")).FullName;
        File.WriteAllText(Path.Combine(outside, "original.png"), "excluded original");
        CreateJunction(Path.Combine(downloads, "FK"), outside);
        string source = WriteLegacyProfile(root.Path, downloads);
        WriteBooruPath(source, Path.Combine(downloads, "FK", "original.png"));
        WriteBooruPath(source, Path.Combine(downloads, "fk", "original.png"), backup: true);

        using ProfileLease working = ProfileUpgrade.Open(source, root.Path);
        string backup = Assert.IsType<string>(ProfileUpgrade.SnapshotFor(working.ProfileDirectory));
        string restored = Path.Combine(root.Path, "restored");
        Directory.Move(outside, Path.Combine(root.Path, "detached"));
        ProfileSnapshot.Read(backup).Restore(backup, restored);
        foreach (string profile in new[] { working.ProfileDirectory, restored })
        {
            string owned = ReadDownloadPath(profile);
            Assert.Equal(Path.Combine(owned, "FK", "original.png"), ReadBooruPath(profile));
            Assert.Equal(Path.Combine(owned, "fk", "original.png"), ReadBooruPath(profile, backup: true));
            Assert.False(Path.Exists(Path.Combine(owned, "FK")));
        }
    }

    private static string CreateJunction(string link, string target)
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

    private static void AssertLinkedRootIsCopied(Func<string, string, string> linkDownloads)
    {
        using TempDirectory root = new();
        string drive = Directory.CreateDirectory(Path.Combine(root.Path, "drive")).FullName;
        string physical = Directory.CreateDirectory(Path.Combine(drive, "downloads")).FullName;
        string outside = Directory.CreateDirectory(Path.Combine(root.Path, "outside")).FullName;
        File.WriteAllText(Path.Combine(physical, "original.png"), "original");
        File.WriteAllText(Path.Combine(outside, "private.png"), "private");
        string nestedLink = Path.Combine(physical, "FK");
        if (OperatingSystem.IsWindows()) CreateJunction(nestedLink, outside);
        else Directory.CreateSymbolicLink(nestedLink, outside);
        string downloads = linkDownloads(root.Path, physical);
        string source = WriteLegacyProfile(root.Path, downloads);
        WriteBooruPath(source, Path.Combine(downloads, "original.png"));
        using ProfileLease working = ProfileUpgrade.Open(source, root.Path);
        string backup = Assert.IsType<string>(ProfileUpgrade.SnapshotFor(working.ProfileDirectory));
        var snapshot = ProfileSnapshot.Read(backup);
        Assert.Equal(nestedLink, Assert.Single(snapshot.ExcludedMediaLinks!));
        var media = Assert.Single(snapshot.ManagedMedia!);
        Assert.Equal(downloads, media.Root);
        Assert.Equal(physical, media.PhysicalRoot);
        Assert.Equal("original.png", Assert.Single(media.Files).Name);
        snapshot.VerifyExternalMedia(backup);
        Assert.Throws<ProfileRestoreOverlapException>(() => snapshot.Restore(backup, Path.Combine(physical, "restore")));
        Directory.Move(drive, Path.Combine(root.Path, "detached"));
        Assert.False(File.Exists(Path.Combine(downloads, "original.png")));
        string restored = Path.Combine(root.Path, "restored");
        snapshot.Restore(backup, restored);
        foreach (string profile in new[] { working.ProfileDirectory, restored })
        {
            string owned = ReadDownloadPath(profile);
            Assert.StartsWith(profile + Path.DirectorySeparatorChar, owned, StringComparison.Ordinal);
            string original = ReadBooruPath(profile);
            Assert.Equal(Path.Combine(owned, "original.png"), original);
            Assert.Equal("original", File.ReadAllText(original));
            Assert.False(Path.Exists(Path.Combine(owned, "FK")));
        }
        Assert.Equal(downloads, ReadDownloadPath(source));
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
