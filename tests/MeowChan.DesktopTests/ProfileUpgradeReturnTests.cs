using MeowChan.Desktop.Feedback;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Notifications;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Boards.FourChan;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Updates;
using MeowChan.FolderSources;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tags;
using MeowChan.Tests.Shared;
using Xunit.Abstractions;
using ArchiveCatalog = MeowChan.Archive.ArchiveCatalog;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ProfileUpgradeReturnTests
{
    [Theory]
    [InlineData("restored-profile", "ProfileUpgradeRestored")]
    [InlineData(null, "ProfileUpgradeRestoreFailed")]
    public void RestoreResultHasOneLocalizedCloseActionAndAnExplanatoryMessage(string? destination, string id) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Window window = App.CreateProfileRestoreNotice(destination);
            Assert.Equal(id, AutomationProperties.GetAutomationId(window));
            window.Show();
            try
            {
                ContextGestures.Settle(window);
                Border footer = Assert.Single(window.GetVisualDescendants().OfType<Border>(), control => control.Classes.Contains("workspace-dialog-footer"));
                Button close = Assert.Single(footer.GetVisualDescendants().OfType<Button>());
                Assert.Equal(Texts.T("profile.switch.close"), close.Content);
                TextBlock details = SidePanelDesignTests.ById<TextBlock>(window, id + ".message");
                string? message = details.Text;
                if (destination == null)
                {
                    Assert.Equal(ProfileUpgradeCatalog.Failed, window.Title);
                    Assert.Equal(Texts.T("profile.status.unexpected"), message);
                }
                else
                {
                    Assert.IsType<SelectableTextBlock>(details);
                    Assert.Contains(Texts.T("postFilter.recovery.done"), message);
                    Assert.Contains(destination, message);
                    Assert.Contains("--profile", message);
                }
            }
            finally { window.Close(); }
        });

    [Fact]
    public void StandaloneCopyAppearsOnTheTaskbarAndFocusesItsCancelAction() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ProfileCopyWindow window = new("Profile copy");
        Assert.True(window.ShowInTaskbar);
        try
        {
            window.Show();
            Button cancel = SidePanelDesignTests.ById<Button>(window, "ProfileCopyCancel");
            TextBlock status = SidePanelDesignTests.ById<TextBlock>(window, "ProfileCopyStatus");
            await BooruTestSupport.WaitAsync(() => cancel.IsFocused, "Cancel to have initial focus");
            Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(status));
        }
        finally { window.Close(); }
    });

    [Fact]
    public void ReplacingAnUnidentifiedLegacyDirectoryKeepsThePublishedWorkingCopyAvailable()
    {
        using TempDirectory root = new();
        string source = CreateSource(root.Path);
        string working;
        using (ProfileLease lease = ProfileUpgrade.Open(source, root.Path))
        {
            working = lease.ProfileDirectory;
            ProfileUpgrade.Complete(lease, []);
        }

        Directory.Move(source, Path.Combine(root.Path, "detached"));
        Assert.Equal(source, CreateSource(root.Path));
        Assert.Null(ProfileInstanceIdentity.TryRead(source));
        using ProfileLease reopened = ProfileUpgrade.Open(source, root.Path, out bool changed);
        Assert.Equal(working, reopened.ProfileDirectory);
        Assert.True(changed);
    }

    [Fact]
    public void ReplacingLegacyContentsInPlaceKeepsThePublishedWorkingCopyAvailable()
    {
        using TempDirectory root = new();
        string source = CreateSource(root.Path);
        string working;
        using (ProfileLease lease = ProfileUpgrade.Open(source, root.Path))
        {
            working = lease.ProfileDirectory;
            ProfileUpgrade.Complete(lease, []);
        }
        // Keep the directory identity, filenames and lengths identical to the capture.
        string journal = Path.Combine(source, "unfinished.journal");
        DateTime written = File.GetLastWriteTimeUtc(journal);
        File.WriteAllText(journal, "another");
        File.SetLastWriteTimeUtc(journal, written.AddSeconds(2));
        Assert.Null(ProfileInstanceIdentity.TryRead(source));
        using ProfileLease reopened = ProfileUpgrade.Open(source, root.Path, out bool changed);
        Assert.Equal(working, reopened.ProfileDirectory);
        Assert.True(changed);
    }

    [Theory]
    [InlineData("deleted")]
    [InlineData("moved")]
    [InlineData("device")]
    [InlineData("id")]
    public async Task PublishedUpgradeReopensAndRestoresWhenLegacySourceChanges(string change)
    {
        using TempDirectory root = new();
        string source = CreateSource(root.Path, ".oChan");
        Assert.Null(ProfileInstanceIdentity.TryRead(source));
        string working;
        string backup;
        await using (DesktopSessionHost first = new(source, providers: [], admitProfileUpgrade: true))
        {
            await first.StartAsync();
            Assert.Equal(DesktopSessionState.Ready, first.State);
            working = first.ProfileDirectory;
            backup = Assert.IsType<string>(first.PreUpgradeSnapshot);
        }

        switch (change)
        {
            case "deleted": Directory.Delete(source, recursive: true); break;
            case "moved": Directory.Move(source, Path.Combine(root.Path, "moved")); break;
            case "device":
                string index = Path.Combine(backup, ProfileSnapshot.FileName);
                JsonObject oldSnapshot = JsonNode.Parse(File.ReadAllText(index))!.AsObject();
                foreach (JsonObject file in oldSnapshot["files"]!.AsArray().OfType<JsonObject>()) file.Remove("lastWriteUtc");
                string identity = ProfileDirectoryIdentity.Capture(source).DiscardToken;
                // An older snapshot still records the inode and a different device number.
                oldSnapshot["sourceIdentity"] = (identity[0] == '0' ? '1' : '0') + identity[1..];
                File.WriteAllText(index, oldSnapshot.ToJsonString());
                break;
            case "id":
                using (ProfileLease legacy = ProfileLease.Acquire(source))
                    Assert.NotEqual(ProfileManifest.Read(working)!.ProfileId, ProfileInstanceIdentity.ReadOrCreate(legacy).Id);
                break;
        }

        string discovered = Config.ResolveDefaultProfileDirectory(root.Path);
        Assert.Equal(source, discovered);
        await using DesktopSessionHost reopened = new(discovered, providers: [], admitProfileUpgrade: true);
        await reopened.StartAsync();
        Assert.Equal(DesktopSessionState.Ready, reopened.State);
        Assert.Equal(working, reopened.ProfileDirectory);
        Assert.Equal(backup, reopened.PreUpgradeSnapshot);
        Assert.Equal(change != "device", reopened.LegacyProfileSourceChanged);
        string restored = Path.Combine(root.Path, "restored");
        ProfileSnapshot.Read(backup).Restore(backup, restored);
        Assert.Equal("pending", File.ReadAllText(Path.Combine(restored, "unfinished.journal")));
        if (change is "deleted" or "moved") Assert.False(Directory.Exists(source));
    }

    [Fact]
    public void SwappingTheSourceBeforePublicationStillRefusesTheUpgrade()
    {
        if (OperatingSystem.IsWindows()) return;
        using TempDirectory root = new();
        string source = CreateSource(root.Path);
        string detached = Path.Combine(root.Path, "detached");

        Assert.Throws<InvalidDataException>(() => ProfileUpgrade.Open(source, root.Path, beforePublish: () =>
        {
            Directory.Move(source, detached);
            Directory.CreateDirectory(source);
        }));
        Assert.False(Directory.Exists(source + ".1.2.0"));
        Assert.Empty(Directory.EnumerateDirectories(root.Path, "*.pending-*"));
        Assert.Equal("pending", File.ReadAllText(Path.Combine(detached, "unfinished.journal")));
    }

    [Fact]
    public async Task CancellationAfterTheCopyReleasesTheHostAndLeavesThePublishedCopyRetryable()
    {
        using TempDirectory root = new();
        string source = CreateSource(root.Path);
        using CancellationTokenSource cancellation = new();
        string? working = null;
        Assert.Throws<OperationCanceledException>(() => new DesktopSessionHost(source, providers: [], admitProfileUpgrade: true,
            upgradeCancellation: cancellation.Token, updateSessionFactory: (directory, config) =>
            {
                working = directory;
                cancellation.Cancel();
                return new UpdateSession(directory, config);
            }));

        Assert.Equal(ProfileManifest.Preparing, ProfileManifest.Read(Assert.IsType<string>(working))!.State);
        Directory.Delete(source, recursive: true);
        await using DesktopSessionHost reopened = new(source, providers: [], admitProfileUpgrade: true);
        await reopened.StartAsync();
        Assert.Equal(DesktopSessionState.Ready, reopened.State);
        Assert.Equal(working, reopened.ProfileDirectory);
        Assert.True(reopened.LegacyProfileSourceChanged);
    }

    [Fact]
    public void TagQueueAndItsBackupRetainTheOriginalMediaPath()
    {
        using TempDirectory root = new();
        string source = CreateSource(root.Path);
        string media = Directory.CreateDirectory(Path.Combine(root.Path, "queued-originals")).FullName;
        const string name = "queued.png";
        byte[] bytes = BooruUiFixtures.Png(7);
        File.WriteAllBytes(Path.Combine(media, name), bytes);
        TagQueueItem item = new(new ResourceId("fixture", "g", "123"), media, "asset",
            Convert.ToHexStringLower(SHA256.HashData(bytes)), bytes.Length, "media", "original", null, null, null, null,
            false, null, name, SavedMediaKind.Image, TagQueueState.Open, DateTimeOffset.UnixEpoch);
        using (ProfileLease legacy = ProfileLease.Acquire(source))
        {
            legacy.Admission.CompleteStartup();
            TagQueueStore queue = new(source, legacy);
            Assert.Equal(1, queue.Add([item]).Added);
            queue.SetCursor(1);
        }
        string originalQueue = File.ReadAllText(Path.Combine(source, TagQueueStore.FileName));
        string originalBackup = File.ReadAllText(Path.Combine(source, TagQueueStore.FileName + ".bak"));

        using ProfileLease working = ProfileUpgrade.Open(source, root.Path);
        AssertOriginalQueue(working);
        string backup = Assert.IsType<string>(ProfileUpgrade.SnapshotFor(working.ProfileDirectory));
        string restored = Path.Combine(root.Path, "restored");
        ProfileSnapshot.Read(backup).Restore(backup, restored);
        using ProfileLease restoredLease = ProfileLease.Acquire(restored);
        AssertOriginalQueue(restoredLease);
        Assert.Equal(originalQueue, File.ReadAllText(Path.Combine(source, TagQueueStore.FileName)));
        Assert.Equal(originalBackup, File.ReadAllText(Path.Combine(source, TagQueueStore.FileName + ".bak")));
        Assert.Equal(originalQueue, File.ReadAllText(Path.Combine(backup, ProfileSnapshot.DataName, TagQueueStore.FileName)));

        void AssertOriginalQueue(ProfileLease lease)
        {
            string directory = lease.ProfileDirectory;
            var entry = Assert.Single(new TagQueueStore(directory, lease).Read().Items);
            Assert.Equal(item, entry);
            Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(entry.Directory, name)));
            var document = JsonNode.Parse(File.ReadAllText(Path.Combine(directory, TagQueueStore.FileName + ".bak")));
            Assert.Equal(entry.Directory, (string?)document!["Items"]![0]!["Directory"]);
        }
    }

    [Fact]
    public void RelativeDownloadSettingsKeepTheirBytesAndResolveAgainstTheStartupDirectory()
    {
        using TempDirectory root = new();
        string source = CreateSource(root.Path, "profil");
        string restoreDirectory = Directory.CreateDirectory(Path.Combine(root.Path, "restore-cwd")).FullName;
        string restored = Path.Combine(root.Path, "restored");
        (string Name, string Relative)[] settings =
            [("settings.json", "downloads"), ("settings.json.bak", Path.Combine("previous", "..", "previous-downloads"))];
        foreach (var (name, relative) in settings)
        {
            File.WriteAllText(Path.Combine(source, name), JsonSerializer.Serialize(new { DownloadPath = relative }));
            string downloads = Directory.CreateDirectory(Path.GetFullPath(relative, root.Path)).FullName;
            File.WriteAllText(Path.Combine(downloads, "marker.txt"), "capture: " + name);
            string startupDownloads = Directory.CreateDirectory(Path.GetFullPath(relative, restoreDirectory)).FullName;
            File.WriteAllText(Path.Combine(startupDownloads, "marker.txt"), "startup: " + name);
        }

        string originalDirectory = Environment.CurrentDirectory;
        try
        {
            Environment.CurrentDirectory = root.Path;
            using ProfileLease lease = ProfileUpgrade.Open(source, Path.Combine(source, "defaults"));
            string backup = Assert.IsType<string>(ProfileUpgrade.SnapshotFor(lease.ProfileDirectory));
            ProfileSnapshot snapshot = ProfileSnapshot.Read(backup);
            Assert.Empty(snapshot.ManagedMedia!);
            Assert.Equal(settings.Select(pair => Path.GetFullPath(pair.Relative, root.Path)).Order(StringComparer.Ordinal),
                snapshot.Profile.ExternalMediaRoots);
            Environment.CurrentDirectory = restoreDirectory;
            snapshot.Restore(backup, restored);

            foreach (var (name, relative) in settings)
            {
                foreach (string copy in new[] { lease.ProfileDirectory, restored, Path.Combine(backup, ProfileSnapshot.DataName) })
                    Assert.Equal(relative, ReadDownloadPath(copy, name));
            }

            AssertEffectiveDestination("settings.json", settings[0].Relative);
            // Force the real config loader to use the saved backup without altering either snapshot.
            File.Delete(Path.Combine(restored, "settings.json"));
            AssertEffectiveDestination("settings.json.bak", settings[1].Relative);
        }
        finally { Environment.CurrentDirectory = originalDirectory; }

        void AssertEffectiveDestination(string name, string relative)
        {
            // Profile-only restore preserves the relative value. The launcher determines its base.
            string effective = Config.LoadConfig(restored).DownloadPath;
            Assert.Equal(Path.GetFullPath(relative, restoreDirectory), effective);
            Assert.Equal("startup: " + name, File.ReadAllText(Path.Combine(effective, "marker.txt")));
            Assert.Equal("capture: " + name, File.ReadAllText(Path.Combine(Path.GetFullPath(relative, root.Path), "marker.txt")));
        }

        static string ReadDownloadPath(string directory, string name) =>
            JsonNode.Parse(File.ReadAllText(Path.Combine(directory, name)))!["DownloadPath"]!.GetValue<string>();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OlderUpgradeRestoresMediaStoredInsideDataAndRebindsPathsOnlyWithMarker(bool hasRelocationMarker)
    {
        using TempDirectory root = new();
        string source = Path.Combine(root.Path, "legacy");
        string originalDownloads = Path.Combine(source, "downloads");
        string currentDownloads = Path.Combine(source, "new-downloads");
        string missingDownloads = Path.Combine(source, "missing-downloads");
        string externalDownloads = Directory.CreateDirectory(Path.Combine(root.Path, "external-downloads")).FullName;
        string backup = Path.Combine(root.Path, "old-generation", "before-upgrade");
        string data = Path.Combine(backup, "data");
        string mediaName = Path.Combine("downloads", "original.png");
        byte[] image = BooruUiFixtures.Png(7);
        byte[] settings = JsonSerializer.SerializeToUtf8Bytes(new { DownloadPath = currentDownloads });
        byte[] catalog = JsonSerializer.SerializeToUtf8Bytes(new
        {
            posts = new JsonObject[]
            {
                new() { ["localPath"] = Path.Combine(source, mediaName), ["localAssetId"] = "original",
                    ["originalOutputRoot"] = originalDownloads },
                new() { ["originalOutputRoot"] = originalDownloads },
                new() { ["originalOutputRoot"] = missingDownloads },
                new() { ["originalOutputRoot"] = externalDownloads },
                new()
            }
        });
        Directory.CreateDirectory(Path.Combine(data, "downloads"));
        Directory.CreateDirectory(Path.Combine(data, "new-downloads"));
        File.WriteAllBytes(Path.Combine(data, "settings.json"), settings);
        string catalogName = BooruCatalogStore.FileName;
        string catalogBackup = catalogName + ".bak";
        File.WriteAllBytes(Path.Combine(data, catalogName), catalog);
        File.WriteAllBytes(Path.Combine(data, catalogBackup), catalog);
        File.WriteAllBytes(Path.Combine(data, mediaName), image);

        var manifest = ProfileManifest.New(Guid.NewGuid(), ProfileManifest.Preparing, new(), []);
        var snapshot = new ProfileSnapshot(ProfileSnapshot.UpgradeVersion, source, DateTimeOffset.UtcNow, manifest,
            ["downloads", "new-downloads"],
            [Entry(catalogName, catalog), Entry(catalogBackup, catalog), Entry(mediaName, image), Entry("settings.json", settings)],
            LegacyDownloads: currentDownloads, ManagedMedia: [], MediaRelocationVersion: 1,
            SettingsDownloadRoots: new() { ["settings.json"] = currentDownloads },
            SettingsDownloadValues: new() { ["settings.json"] = JsonValue.Create(currentDownloads) });
        if (hasRelocationMarker)
            snapshot.Write(backup);
        else
        {
            // Writer 165a23852 included profile-local media in data/ and had no relocation metadata.
            var oldIndex = new
            {
                snapshot.Version, snapshot.SourceDirectory, snapshot.CreatedUtc, snapshot.Profile,
                snapshot.Directories,
                Files = snapshot.Files.Select(file => new { file.Name, file.Length, file.Sha256, file.LastWriteUtc }),
                snapshot.ExternalMedia, snapshot.LegacyDownloads, snapshot.ManagedMedia
            };
            File.WriteAllBytes(Path.Combine(backup, ProfileSnapshot.FileName),
                JsonSerializer.SerializeToUtf8Bytes(oldIndex, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        }

        string restored = Path.Combine(root.Path, "restored");
        ProfileSnapshot saved = ProfileSnapshot.Read(backup);
        Assert.Empty(saved.ManagedMedia!);
        Assert.Equal(hasRelocationMarker ? 1 : 0, saved.MediaRelocationVersion);
        saved.Restore(backup, restored);
        saved.VerifyData(backup);

        string restoredImage = Path.Combine(restored, mediaName);
        Assert.False(Directory.Exists(source));
        Assert.False(Directory.Exists(Path.Combine(restored, "missing-downloads")));
        Assert.False(Directory.Exists(Path.Combine(restored, "upgrade-downloads")));
        Assert.Equal(hasRelocationMarker ? Path.Combine(restored, "new-downloads") : currentDownloads,
            Config.LoadConfig(restored).DownloadPath);
        foreach (string name in new[] { catalogName, catalogBackup })
        {
            JsonArray posts = JsonNode.Parse(File.ReadAllText(Path.Combine(restored, name)))!["posts"]!.AsArray();
            string boundRoot = hasRelocationMarker ? Path.Combine(restored, "downloads") : originalDownloads;
            Assert.Equal(hasRelocationMarker ? restoredImage : Path.Combine(source, mediaName), (string?)posts[0]!["localPath"]);
            Assert.Equal("original", (string?)posts[0]!["localAssetId"]);
            Assert.Equal(boundRoot, (string?)posts[0]!["originalOutputRoot"]);
            Assert.Equal(boundRoot, (string?)posts[1]!["originalOutputRoot"]);
            Assert.False(posts[1]!.AsObject().ContainsKey("originalOutputVolume"));
            Assert.Equal(missingDownloads, (string?)posts[2]!["originalOutputRoot"]);
            Assert.Equal(externalDownloads, (string?)posts[3]!["originalOutputRoot"]);
            Assert.False(posts[4]!.AsObject().ContainsKey("originalOutputRoot"));
        }
        Assert.Equal(image, File.ReadAllBytes(restoredImage));

        static ProfileSnapshotFile Entry(string name, byte[] bytes) =>
            new(name, bytes.Length, Convert.ToHexString(SHA256.HashData(bytes)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RestoreRebindsOnlyCopiedBooruOutputVolumesAndRejectsUnknownDestinations(bool knownVolume)
    {
        using TempDirectory root = new();
        string source = Path.Combine(root.Path, "legacy-profile");
        string copied = Path.Combine(source, "copied");
        string missing = Path.Combine(source, "not-copied");
        string linked = Path.Combine(source, "linked-downloads");
        string external = Directory.CreateDirectory(Path.Combine(root.Path, "external")).FullName;
        string marker = Path.Combine(external, "original.png");
        File.WriteAllText(marker, "external original");
        string backup = Path.Combine(root.Path, "snapshot");
        string data = Directory.CreateDirectory(Path.Combine(backup, ProfileSnapshot.DataName)).FullName;
        Directory.CreateDirectory(Path.Combine(data, "copied"));
        // An older snapshot can include a copy of a linked external download root.
        Directory.CreateDirectory(Path.Combine(backup, "media", "0"));
        string target = Path.Combine(root.Path, "restored-profile");
        const string oldVolume = "test:source-volume";
        const string newVolume = "test:destination-volume";
        byte[] catalog = JsonSerializer.SerializeToUtf8Bytes(new
        {
            posts = new[] { external, linked, missing, copied }.Select(path => new
            {
                originalIntent = "Requested", originalOutputRoot = path, originalOutputVolume = oldVolume
            })
        });
        string[] names = [BooruCatalogStore.FileName, BooruCatalogStore.FileName + ".bak"];
        foreach (string name in names) File.WriteAllBytes(Path.Combine(data, name), catalog);
        var manifest = ProfileManifest.New(Guid.NewGuid(), ProfileManifest.Preparing, new(), []);
        var snapshot = new ProfileSnapshot(ProfileSnapshot.UpgradeVersion, source, DateTimeOffset.UtcNow, manifest,
            ["copied"], names.Select(name => new ProfileSnapshotFile(name, catalog.Length,
                Convert.ToHexString(SHA256.HashData(catalog)))).ToArray(),
            LegacyDownloads: linked, ManagedMedia: [new(linked, [], [], PhysicalRoot: external)], MediaRelocationVersion: 1);
        List<string> probes = [];
        var operation = new ProfileCopyOperation
        {
            ReadDownloadVolume = path =>
            {
                probes.Add(path);
                Assert.True(Directory.Exists(path));
                Assert.False(Directory.Exists(target));
                Assert.Equal("copied", Path.GetFileName(path));
                Assert.StartsWith(target + ".pending-", Path.GetDirectoryName(path)!, StringComparison.Ordinal);
                return knownVolume ? newVolume : null;
            }
        };

        if (knownVolume)
        {
            snapshot.RestoreData(backup, target, operation, rebindPaths: true);
            Assert.Equal(2, probes.Count);
            Assert.True(Directory.Exists(Path.Combine(target, "upgrade-downloads", "1")));
            foreach (string name in names)
            {
                JsonArray posts = JsonNode.Parse(File.ReadAllText(Path.Combine(target, name)))!["posts"]!.AsArray();
                Assert.Equal(new[] { external, linked, missing, Path.Combine(target, "copied") },
                    posts.Select(post => (string?)post!["originalOutputRoot"]));
                Assert.Equal(new[] { oldVolume, oldVolume, oldVolume, newVolume },
                    posts.Select(post => (string?)post!["originalOutputVolume"]));
                Assert.All(posts, post => Assert.Equal("Requested", (string?)post!["originalIntent"]));
            }
        }
        else
        {
            var error = Assert.Throws<InvalidDataException>(() => snapshot.RestoreData(backup, target, operation, rebindPaths: true));
            Assert.Contains(Path.Combine(target, "copied"), error.Message, StringComparison.Ordinal);
            Assert.Single(probes);
            Assert.False(Directory.Exists(target));
        }
        Assert.Empty(Directory.GetDirectories(root.Path, "restored-profile.pending-*"));
        Assert.Equal("external original", File.ReadAllText(marker));
        foreach (string name in names) Assert.Equal(catalog, File.ReadAllBytes(Path.Combine(data, name)));
    }

    [Fact]
    public void OlderExternalMediaInventoryIsVerifiedWithAnEmptyManagedMediaList()
    {
        using TempDirectory root = new();
        string source = Path.Combine(root.Path, "legacy");
        string downloads = Directory.CreateDirectory(Path.Combine(root.Path, "downloads")).FullName;
        string backup = Path.Combine(root.Path, "old-generation", "before-upgrade");
        string data = Directory.CreateDirectory(Path.Combine(backup, "data")).FullName;
        string original = Path.Combine(downloads, "original.png");
        byte[] settings = JsonSerializer.SerializeToUtf8Bytes(new { DownloadPath = downloads });
        byte[] image = BooruUiFixtures.Png(7);
        File.WriteAllBytes(Path.Combine(data, "settings.json"), settings);
        File.WriteAllBytes(original, image);

        var manifest = ProfileManifest.New(Guid.NewGuid(), ProfileManifest.Preparing, new(), []);
        new ProfileSnapshot(ProfileSnapshot.ManualVersion, source, DateTimeOffset.UtcNow, manifest, [],
            [Entry("settings.json", settings)], ExternalMedia: new(downloads, [Entry("original.png", image)]),
            ManagedMedia: []).Write(backup);

        string restored = Path.Combine(root.Path, "restored");
        var snapshot = ProfileSnapshot.Read(backup);
        snapshot.Restore(backup, restored);
        Assert.Equal(downloads, Config.LoadConfig(restored).DownloadPath);

        image[0] ^= 0xff;
        File.WriteAllBytes(original, image);
        Assert.Throws<InvalidDataException>(() => snapshot.Restore(backup, Path.Combine(root.Path, "damaged")));
        Assert.False(Directory.Exists(Path.Combine(root.Path, "damaged")));

        static ProfileSnapshotFile Entry(string name, byte[] bytes) =>
            new(name, bytes.Length, Convert.ToHexString(SHA256.HashData(bytes)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BackupRequestNamedFilesRestoreFromProfileOnlyAndEarlierMediaInventories(bool baseSnapshot)
    {
        using TempDirectory root = new();
        string source = Directory.CreateDirectory(Path.Combine(root.Path, "legacy")).FullName;
        string downloads = Directory.CreateDirectory(Path.Combine(root.Path, "downloads")).FullName;
        const string control = ".meowchan-profile-backup-request";
        const string stagedControl = control + ".pending-0123456789abcdef0123456789abcdef";
        string imageName = Path.Combine(control, "original.png");
        byte[] image = BooruUiFixtures.Png(7);
        byte[] sidecar = "media metadata"u8.ToArray();
        byte[] settings = JsonSerializer.SerializeToUtf8Bytes(new { DownloadPath = downloads });
        File.WriteAllBytes(Path.Combine(source, "settings.json"), settings);
        WriteMedia(downloads);

        string backup;
        if (baseSnapshot)
        {
            // Assemble the version 2 inventory emitted by 9ed14d9f4 independently of the current capture path.
            backup = Path.Combine(root.Path, "base-generation", ProfileUpgrade.SnapshotDirectoryName);
            string data = Directory.CreateDirectory(Path.Combine(backup, "data")).FullName;
            File.WriteAllBytes(Path.Combine(data, "settings.json"), settings);
            File.WriteAllBytes(Path.Combine(data, control), sidecar);
            WriteMedia(Path.Combine(backup, "media", "0"));
            ProfileManifest manifest = ProfileManifest.New(Guid.NewGuid(), ProfileManifest.Preparing, new(), []);
            new ProfileSnapshot(2, source, DateTimeOffset.UtcNow, manifest, [],
                [Entry(control, sidecar), Entry("settings.json", settings)], LegacyDownloads: downloads,
                ManagedMedia: [new(downloads, [Entry(stagedControl, sidecar), Entry(imageName, image)], [control])],
                MediaRelocationVersion: 1, SettingsDownloadRoots: new() { ["settings.json"] = downloads },
                SettingsDownloadValues: new() { ["settings.json"] = JsonValue.Create(downloads) }).Write(backup);
        }
        else
        {
            File.WriteAllBytes(Path.Combine(source, control), sidecar);
            using ProfileLease working = ProfileUpgrade.Open(source, downloads);
            backup = Assert.IsType<string>(ProfileUpgrade.SnapshotFor(working.ProfileDirectory));
            AssertOriginalMediaPaths(working.ProfileDirectory, downloads, relocated: false);
            // Like the base, the upgrade keeps the stray control-named file with its bytes.
            Assert.Equal(sidecar, File.ReadAllBytes(Path.Combine(working.ProfileDirectory, control)));
        }

        ProfileSnapshot snapshot = ProfileSnapshot.Read(backup);
        snapshot.VerifyData(backup);
        snapshot.VerifyExternalMedia(backup);
        string restored = Path.Combine(root.Path, "restored");
        if (baseSnapshot)
        {
            ProfileExternalMedia media = Assert.Single(snapshot.ManagedMedia!);
            Assert.Equal(control, Assert.Single(media.Directories!));
            Assert.Contains(media.Files, file => file.Name == imageName);
            Assert.Throws<ProfileRestoreOverlapException>(() => snapshot.Restore(backup, Path.Combine(downloads, "restore")));
            long total = snapshot.Files.Sum(file => file.Length) + media.Files.Sum(file => file.Length);
            var space = Assert.Throws<ProfileCopySpaceException>(() =>
                snapshot.Restore(backup, restored, availableBytes: _ => total - 1));
            Assert.Equal(total, space.RequiredBytes);
            string capturedOriginal = Path.Combine(backup, "media", "0", imageName);
            File.WriteAllBytes(capturedOriginal, image.Select(value => (byte)(value ^ 1)).ToArray());
            Assert.Throws<InvalidDataException>(() => snapshot.VerifyExternalMedia(backup));
            Assert.Throws<InvalidDataException>(() => snapshot.Restore(backup, restored));
            Assert.False(Directory.Exists(restored));
            File.WriteAllBytes(capturedOriginal, image);
        }
        else
        {
            Assert.Empty(snapshot.ManagedMedia!);
            Assert.False(Directory.Exists(Path.Combine(backup, "media")));
        }
        snapshot.Restore(backup, restored);
        AssertOriginalMediaPaths(restored, downloads, relocated: baseSnapshot);
        Assert.Equal(sidecar, File.ReadAllBytes(Path.Combine(restored, control)));
        Assert.Equal(image, File.ReadAllBytes(Path.Combine(downloads, imageName)));

        void WriteMedia(string directory)
        {
            Directory.CreateDirectory(Path.Combine(directory, control));
            File.WriteAllBytes(Path.Combine(directory, imageName), image);
            File.WriteAllBytes(Path.Combine(directory, stagedControl), sidecar);
        }

        void AssertOriginalMediaPaths(string profile, string configured, bool relocated)
        {
            string ownedDownloads = JsonNode.Parse(File.ReadAllText(Path.Combine(profile, "settings.json")))!["DownloadPath"]!.GetValue<string>();
            if (relocated) Assert.StartsWith(profile + Path.DirectorySeparatorChar, ownedDownloads, StringComparison.Ordinal);
            else
            {
                Assert.Equal(configured, ownedDownloads);
                Assert.False(Directory.Exists(Path.Combine(profile, "upgrade-downloads")));
            }
            Assert.Equal(image, File.ReadAllBytes(Path.Combine(ownedDownloads, imageName)));
            Assert.Equal(sidecar, File.ReadAllBytes(Path.Combine(ownedDownloads, stagedControl)));
        }

        static ProfileSnapshotFile Entry(string name, byte[] content) => new(name, content.Length,
            Convert.ToHexString(SHA256.HashData(content)));
    }

    [Fact]
    public async Task DamagedBooruBackupWithAnUnpairedSurrogateLeavesAReadyProfileStartable()
    {
        using TempDirectory root = new();
        string profile = CreateSource(root.Path);
        string catalog = Path.Combine(profile, BooruCatalogStore.FileName);
        await File.WriteAllTextAsync(catalog, """{"schemaVersion":1,"posts":[],"watchers":[]}""");
        using (ProfileLease lease = ProfileLease.Acquire(profile)) ProfileUpgrade.Complete(lease, []);
        const string damaged = """{"\uDEAD":1""";
        await File.WriteAllTextAsync(catalog + ".bak", damaged);

        var formats = ProfileManifest.Inspect(profile);
        Assert.Equal(1, formats[BooruCatalogStore.FileName].Version);
        Assert.DoesNotContain(BooruCatalogStore.FileName + ".bak", formats);
        int opened = 0;
        await using DesktopSessionHost host = new(profile, providers: [], admitProfileUpgrade: true,
            sessionStoreFactory: (directory, lease) =>
            {
                opened++;
                Assert.Equal(1, new BooruCatalogStore(directory, lease).Read().SchemaVersion);
                return new SessionStore(directory, lease);
            });
        await host.StartAsync();
        Assert.Equal(DesktopSessionState.Ready, host.State);
        Assert.Equal(1, opened);
        Assert.Equal(damaged, await File.ReadAllTextAsync(catalog + ".bak"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExternalFileReferencesInAncestorDirectoriesPreserveTheirPaths(bool omitMediaInventory)
    {
        using TempDirectory root = new();
        string source = CreateSource(root.Path);
        string[] paths = [Path.Combine(root.Path, "planned.png"), Path.Combine(Path.GetPathRoot(source)!, "planned.png")];
        string document = JsonSerializer.Serialize(new { version = 1, posts = paths.Select(localPath => new { localPath }) });
        File.WriteAllText(Path.Combine(source, BooruCatalogStore.FileName), document);
        using ProfileLease lease = ProfileUpgrade.Open(source, root.Path);
        string backup = Assert.IsType<string>(ProfileUpgrade.SnapshotFor(lease.ProfileDirectory));
        ProfileSnapshot snapshot = ProfileSnapshot.Read(backup);
        if (omitMediaInventory)
        {
            (snapshot with { ManagedMedia = null, LegacyDownloads = null }).Write(backup);
            snapshot = ProfileSnapshot.Read(backup);
            Assert.Null(snapshot.ManagedMedia);
        }
        string restored = Path.Combine(root.Path, "restored");
        snapshot.Restore(backup, restored);
        foreach (string copy in new[] { lease.ProfileDirectory, Path.Combine(backup, ProfileSnapshot.DataName), restored })
        {
            Assert.Equal(document, File.ReadAllText(Path.Combine(copy, BooruCatalogStore.FileName)));
            Assert.False(Directory.Exists(Path.Combine(copy, "upgrade-downloads")));
        }
    }

    [UnixLinksFact]
    public void CaseInsensitiveReservedMediaDirectoriesAreSkippedByPreflightAndBothSnapshotKinds()
    {
        using TempDirectory root = new();
        string source = CreateSource(root.Path);
        string legacyDownloads = Path.Combine(root.Path, "external");
        string reserved = Directory.CreateDirectory(Path.Combine(source, "Upgrade-Downloads")).FullName;
        string numbered = Directory.CreateDirectory(Path.Combine(source, "Upgrade-Downloads-1")).FullName;
        string reservedLink = Path.Combine(source, "Upgrade-Downloads-2");
        string missingTarget = Path.Combine(root.Path, "offline");
        Directory.CreateSymbolicLink(reservedLink, missingTarget);
        Directory.CreateSymbolicLink(Path.Combine(numbered, "offline"), missingTarget);
        const long mediaBytes = 1L << 30;
        foreach (string directory in new[] { reserved, numbered })
        {
            using FileStream media = File.Create(Path.Combine(directory, "large.bin"));
            media.SetLength(mediaBytes);
        }

        var aliases = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [Path.Combine(source, "upgrade-downloads")] = reserved,
            [Path.Combine(source, "upgrade-downloads-1")] = numbered,
            [Path.Combine(source, "upgrade-downloads-2")] = reservedLink,
        };
        ProfileDirectoryIdentity? CaptureEntry(string path) =>
            ProfileDirectoryIdentity.TryCaptureEntry(aliases.GetValueOrDefault(path, path));

        ProfileSnapshot.CheckProfileTree(source, legacyDownloads, default, CaptureEntry);
        using ProfileLease lease = ProfileLease.Acquire(source);
        var manifest = ProfileManifest.New(Guid.NewGuid(), ProfileManifest.Preparing, [], []);
        var operation = new ProfileCopyOperation { CaptureEntryIdentity = CaptureEntry };
        const long freeBytes = 64 * 1024;
        string upgrade = Path.Combine(root.Path, "upgrade");
        string manual = Path.Combine(root.Path, "manual");
        var upgradeSnapshot = ProfileSnapshot.CaptureUpgrade(lease, upgrade, manifest, legacyDownloads, _ => freeBytes, operation);
        var manualSnapshot = ProfileSnapshot.CaptureManual(lease, manual, manifest, legacyDownloads, _ => freeBytes, operation);
        foreach (var (snapshot, destination) in new[] { (upgradeSnapshot, upgrade), (manualSnapshot, manual) })
        {
            Assert.Empty(snapshot.Directories);
            Assert.DoesNotContain(snapshot.Files, file => file.Name.StartsWith("Upgrade-Downloads", StringComparison.Ordinal));
            string data = Path.Combine(destination, ProfileSnapshot.DataName);
            Assert.Equal("pending", File.ReadAllText(Path.Combine(data, "unfinished.journal")));
            foreach (string path in new[] { reserved, numbered, reservedLink })
                Assert.False(Path.Exists(Path.Combine(data, Path.GetFileName(path))));
        }

        // A lowercase path with a distinct identity must not exclude the uppercase entry.
        aliases[Path.Combine(source, "upgrade-downloads")] = numbered;
        var space = Assert.Throws<ProfileCopySpaceException>(() =>
            ProfileSnapshot.CaptureUpgrade(lease, Path.Combine(root.Path, "distinct"), manifest, legacyDownloads, _ => freeBytes, operation));
        Assert.Equal(2 * (mediaBytes + upgradeSnapshot.Files.Sum(file => file.Length)), space.RequiredBytes);
    }

    [UnixLinksFact]
    public void BooruCatalogRootsSkipCoveredPathsAndPathsUnderLinkedParents()
    {
        using TempDirectory root = new();
        string source = CreateSource(root.Path);
        string downloads = Directory.CreateDirectory(Path.Combine(source, "downloads")).FullName;
        string external = Directory.CreateDirectory(Path.Combine(root.Path, "external")).FullName;
        Directory.CreateDirectory(Path.Combine(external, "FK"));
        string covered = Path.Combine(downloads, "FK");
        string ordinaryLink = Path.Combine(source, "ordinary-link");
        Directory.CreateSymbolicLink(covered, external);
        Directory.CreateSymbolicLink(ordinaryLink, external);
        string[] paths = [downloads, covered, Path.Combine(ordinaryLink, "FK")];
        File.WriteAllText(Path.Combine(source, BooruCatalogStore.FileName),
            JsonSerializer.Serialize(new { posts = paths.Select(localPath => new { localPath }) }));

        Assert.Equal(downloads, Assert.Single(ProfileMediaRelocation.ProfileMediaDirectories(source)));
        var error = Assert.Throws<ProfileLinkedEntryException>(() => ProfileSnapshot.CheckProfileTree(source, root.Path, default));
        Assert.Equal(ordinaryLink, error.Path);
    }

    [UnixLinksFact]
    public void BoundBooruRootsFromTheCatalogBackupMustBeOrdinaryProfileSubdirectories()
    {
        using TempDirectory root = new();
        string profile = CreateSource(root.Path);
        string historicalRoot = Directory.CreateDirectory(Path.Combine(profile, "historical-media")).FullName;
        string external = Directory.CreateDirectory(Path.Combine(root.Path, "external")).FullName;
        string externalChild = Directory.CreateDirectory(Path.Combine(external, "child")).FullName;
        string link = Path.Combine(profile, "ordinary-link");
        Directory.CreateSymbolicLink(link, external);
        string ordinaryFile = Path.Combine(profile, "notes.txt");
        File.WriteAllText(ordinaryFile, "profile data");
        string[] candidates = [historicalRoot, profile, externalChild, ordinaryFile, Path.Combine(link, "child")];
        File.WriteAllText(Path.Combine(profile, BooruCatalogStore.FileName + ".bak"),
            JsonSerializer.Serialize(new { posts = candidates.Select(originalOutputRoot => new { originalOutputRoot }) }));

        Assert.Equal(
            new[] { Path.Combine(profile, "downloads"), historicalRoot }.OrderBy(path => path, StringComparer.Ordinal),
            ProfileMediaRelocation.ProfileMediaDirectories(profile).OrderBy(path => path, StringComparer.Ordinal));
        var error = Assert.Throws<ProfileLinkedEntryException>(() => ProfileSnapshot.CheckProfileTree(profile, root.Path, default));
        Assert.Equal(link, error.Path);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MediaDocumentsWithBomKeepTheirBytesAndDeclareFormatsOnlyForUtf8(bool utf8)
    {
        using TempDirectory root = new();
        string source = CreateSource(root.Path);
        string originals = Directory.CreateDirectory(Path.Combine(root.Path, "originals")).FullName;
        string imports = Directory.CreateDirectory(Path.Combine(root.Path, "imports")).FullName;
        const string filename = "original.png";
        string original = Path.Combine(originals, filename);
        File.WriteAllText(original, "original media");
        File.WriteAllText(Path.Combine(imports, filename), "original media");
        Encoding encoding = utf8 ? Encoding.UTF8 : Encoding.Unicode;
        var documents = new[]
        {
            (PrivateTagStore.FileName, "LocalOccurrences", "Directory", JsonSerializer.Serialize(new
            {
                Version = 1, LocalOccurrences = new[] { new { Directory = originals, RequestedFile = filename } }, Note = "invalid-byte-marker"
            })),
            (BooruCatalogStore.FileName, "posts", "localPath", JsonSerializer.Serialize(new
            {
                version = 1, posts = new[] { new { localPath = original } }
            })),
            ("local-imports.json.bak", "Batches", "Directory", JsonSerializer.Serialize(new
            {
                Version = 1, Batches = new[] { new { Directory = imports } }
            })),
        };
        foreach (var (name, _, _, json) in documents)
        {
            byte[] bytes = encoding.GetBytes(json);
            if (utf8 && name == PrivateTagStore.FileName)
                bytes[json.IndexOf("invalid-byte-marker", StringComparison.Ordinal)] = 0xff;
            File.WriteAllBytes(Path.Combine(source, name), [.. encoding.GetPreamble(), .. bytes]);
        }

        using ProfileLease lease = ProfileUpgrade.Open(source, Path.Combine(source, "defaults"));
        string backup = Assert.IsType<string>(ProfileUpgrade.SnapshotFor(lease.ProfileDirectory));
        string restored = Path.Combine(root.Path, "restored");
        ProfileSnapshot snapshot = ProfileSnapshot.Read(backup);
        snapshot.Restore(backup, restored);
        foreach (var (name, _, _, _) in documents)
        {
            byte[] before = File.ReadAllBytes(Path.Combine(source, name));
            foreach (string copy in new[] { Path.Combine(backup, ProfileSnapshot.DataName), lease.ProfileDirectory, restored })
                Assert.Equal(before, File.ReadAllBytes(Path.Combine(copy, name)));
            if (utf8) Assert.Equal(1, snapshot.Profile.Parts[name].Version);
            else Assert.DoesNotContain(name, snapshot.Profile.Parts.Keys);
        }

        string tabs = BooruSearchTabStore.FileName;
        File.WriteAllText(Path.Combine(restored, tabs), """{"version":21,"state":{}}""", encoding);
        if (utf8)
        {
            var error = Assert.Throws<InvalidDataException>(() => ProfileManifest.Inspect(restored));
            Assert.Contains("unsupported format 21", error.Message, StringComparison.Ordinal);
        }
        else Assert.DoesNotContain(tabs, ProfileManifest.Inspect(restored).Keys);
    }

    [Fact]
    public async Task DamagedFolderCatalogSurvivesUpgradeAndOnlyBlocksFolderSources()
    {
        using TempDirectory root = new();
        string source = CreateSource(root.Path);
        byte[] bytes = Encoding.UTF8.GetBytes(new string('x', 256));
        string original = Path.Combine(source, FolderSourceCatalog.FileName);
        await File.WriteAllBytesAsync(original, bytes);

        await using DesktopSessionHost host = new(source, providers: [], admitProfileUpgrade: true);
        await host.StartAsync();
        Assert.Equal(DesktopSessionState.Ready, host.State);
        Assert.Equal(FolderSourceError.CatalogDamaged, host.FolderSourcesBlocked());
        string backup = Assert.IsType<string>(host.PreUpgradeSnapshot);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(original));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(backup, ProfileSnapshot.DataName, FolderSourceCatalog.FileName)));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(host.ProfileDirectory, FolderSourceCatalog.FileName)));
    }

    [Fact]
    public void NativeUnixNamesRoundTripThroughUpgradeAndRestore()
    {
        if (OperatingSystem.IsWindows()) return;
        using TempDirectory root = new();
        string source = CreateSource(root.Path);
        string downloads = Directory.CreateDirectory(Path.Combine(source, "profile-data")).FullName;
        const string name = "scan:01\\negative.png";
        byte[] bytes = BooruUiFixtures.Png(7);
        File.WriteAllBytes(Path.Combine(downloads, name), bytes);

        using ProfileLease lease = ProfileUpgrade.Open(source, root.Path);
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(lease.ProfileDirectory, "profile-data", name)));
        string backup = Assert.IsType<string>(ProfileUpgrade.SnapshotFor(lease.ProfileDirectory));
        string restored = Path.Combine(root.Path, "restored");
        ProfileSnapshot.Read(backup).Restore(backup, restored);
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(restored, "profile-data", name)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ResumedWatchUsesItsOriginalDownloadAssignment(bool utf16Session)
    {
        using TempDirectory root = new();
        string source = CreateSource(root.Path);
        string current = Directory.CreateDirectory(Path.Combine(root.Path, "current-downloads")).FullName;
        string previous = Directory.CreateDirectory(Path.Combine(source, "alte-downloads")).FullName;
        const string thread = "https://boards.4chan.org/g/thread/123";
        await File.WriteAllTextAsync(Path.Combine(current, "current.txt"), "current marker");
        await File.WriteAllTextAsync(Path.Combine(previous, "previous.txt"), "previous marker");
        string large = Path.Combine(previous, "large.bin");
        using (FileStream media = File.Create(large)) media.SetLength(1L << 30);
        if (!OperatingSystem.IsWindows())
            Directory.CreateSymbolicLink(Path.Combine(previous, "offline"), Path.Combine(root.Path, "missing"));
        using (ProfileLease lease = ProfileLease.Acquire(source))
        {
            Config settings = Config.LoadConfig(source, lease);
            settings.DownloadPath = current;
            settings.AutomaticUpdateChecks = false;
            settings.SaveConfig(source);
            lease.Admission.CompleteStartup();
            if (utf16Session)
            {
                var session = new SessionSnapshot { ThreadUrls = [thread], DownloadDirectories = new() { [thread] = previous } };
                await File.WriteAllTextAsync(Path.Combine(source, "saved_urls.json"), JsonSerializer.Serialize(session), Encoding.Unicode);
                string configFile = Path.Combine(source, "settings.json");
                await File.WriteAllTextAsync(configFile, await File.ReadAllTextAsync(configFile), Encoding.BigEndianUnicode);
            }
            else new WorkStateStore(source, lease).CommitIntent(new WorkResource
            {
                Url = thread, OutputRoot = previous, Generation = 2, Intent = WorkIntent.Watching, IsThread = true
            });
        }

        // Preflight and capture must both skip the watch root, even on a tight copy budget.
        using (ProfileLease opened = ProfileUpgrade.Open(source, current, availableBytes: _ => 32 * 1024 * 1024,
            progress: (path, _) => Assert.False(path.StartsWith(previous + Path.DirectorySeparatorChar, StringComparison.Ordinal))))
        {
            string backup = Assert.IsType<string>(ProfileUpgrade.SnapshotFor(opened.ProfileDirectory));
            ProfileSnapshot snapshot = ProfileSnapshot.Read(backup);
            Assert.DoesNotContain("alte-downloads", snapshot.Directories);
            Assert.DoesNotContain(snapshot.Files, file => file.Name.StartsWith("alte-downloads" + Path.DirectorySeparatorChar, StringComparison.Ordinal));
            Assert.False(Directory.Exists(Path.Combine(opened.ProfileDirectory, "alte-downloads")));
        }

        byte[] bytes = BooruUiFixtures.Png(6);
        using WatchTransport transport = new(bytes);
        using HttpClient client = new(transport, disposeHandler: false);
        await using DesktopSessionHost host = new(source, providers: [new FourChanImageBoard(client)], admitProfileUpgrade: true);
        string directory = await StartAndWaitForDownload(host);
        Assert.StartsWith(previous + Path.DirectorySeparatorChar, directory + Path.DirectorySeparatorChar, StringComparison.Ordinal);
        Assert.Equal(current, host.Config.DownloadPath);
        string newMediaPath = StorageLayout.GetMediaPath(current, "4chan", "g", "123", "777", ".png");
        Assert.Equal(bytes, await File.ReadAllBytesAsync(newMediaPath));
        Assert.False(File.Exists(Path.Combine(directory, "777.png")));
        await host.StopAsync();
        Assert.Equal("current marker", await File.ReadAllTextAsync(Path.Combine(current, "current.txt")));
        Assert.Equal("previous marker", await File.ReadAllTextAsync(Path.Combine(previous, "previous.txt")));
        Assert.False(Directory.Exists(Path.Combine(host.ProfileDirectory, "upgrade-downloads")));
    }

    [UnixLinksFact]
    public async Task ResumedWatchWritesThroughTheOriginalLinkedDownloadRoot()
    {
        using TempDirectory root = new();
        string source = CreateSource(root.Path);
        string physical = Directory.CreateDirectory(Path.Combine(root.Path, "drive")).FullName;
        string downloads = Path.Combine(root.Path, "downloads");
        Directory.CreateSymbolicLink(downloads, physical);
        await File.WriteAllTextAsync(Path.Combine(physical, "original.png"), "original");
        using (ProfileLease lease = ProfileLease.Acquire(source))
        {
            Config settings = Config.LoadConfig(source, lease);
            settings.DownloadPath = downloads;
            settings.SaveConfig(source);
            lease.Admission.CompleteStartup();
            new WorkStateStore(source, lease).CommitIntent(new WorkResource
            {
                Url = "https://boards.4chan.org/g/thread/123", OutputRoot = downloads,
                Generation = 2, Intent = WorkIntent.Watching, IsThread = true
            });
        }

        byte[] bytes = BooruUiFixtures.Png(6);
        using WatchTransport transport = new(bytes);
        using HttpClient client = new(transport, disposeHandler: false);
        await using DesktopSessionHost host = new(source, providers: [new FourChanImageBoard(client)], admitProfileUpgrade: true);
        string directory = await StartAndWaitForDownload(host);
        Assert.StartsWith(host.Config.DownloadPath + Path.DirectorySeparatorChar, directory + Path.DirectorySeparatorChar,
            StringComparison.Ordinal);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(directory, "777.png")));
        Assert.Equal("original", await File.ReadAllTextAsync(Path.Combine(host.Config.DownloadPath, "original.png")));
        await host.StopAsync();

        string backup = Assert.IsType<string>(ProfileUpgrade.SnapshotFor(host.ProfileDirectory));
        Assert.Equal(downloads, host.Config.DownloadPath);
        string physicalOutput = Path.Combine(physical, Path.GetRelativePath(downloads, directory), "777.png");
        Assert.Equal(bytes, await File.ReadAllBytesAsync(physicalOutput));
        string restored = Path.Combine(root.Path, "restored");
        ProfileSnapshot.Read(backup).Restore(backup, restored);
        string restoredDownloads = JsonNode.Parse(File.ReadAllText(Path.Combine(restored, "settings.json")))!
            ["DownloadPath"]!.GetValue<string>();
        Assert.Equal(downloads, restoredDownloads);
        Assert.Equal(physical, new DirectoryInfo(downloads).LinkTarget);
        Assert.Empty(Directory.EnumerateFiles(restored, "777.png", SearchOption.AllDirectories));
    }

    private static async Task<string> StartAndWaitForDownload(DesktopSessionHost host)
    {
        TaskCompletionSource<string> downloaded = new(TaskCreationOptions.RunContinuationsAsynchronously);
        void ReadSnapshot()
        {
            var watch = host.GetView().Threads.SingleOrDefault();
            if (watch?.Snapshot.CompletedMedia == 1) downloaded.TrySetResult(watch.Snapshot.DownloadDirectory);
        }
        host.StateChanged += ReadSnapshot;
        try
        {
            await host.StartAsync();
            ReadSnapshot();
            return await downloaded.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally { host.StateChanged -= ReadSnapshot; }
    }

    [Fact]
    public void StartupShowsCopyProgressForLegacyOrPreparingProfilesAndSkipsAReadyGeneration()
    {
        using TempDirectory root = new();
        string source = CreateSource(root.Path, ".MeowChan");
        Config config = Config.LoadConfig(source);
        config.Language = "fr";
        config.SaveConfig();
        Assert.Equal("fr", Config.ReadStartupLanguage(source));
        Assert.Equal(ProfileUpgrade.StartupWork.Upgrade, ProfileUpgrade.StartupWorkFor(source));
        using (ProfileLease lease = ProfileUpgrade.Open(source, root.Path))
        {
            Assert.Equal("fr", Config.ReadStartupLanguage(ProfileUpgrade.WorkingDirectoryFor(source)));
            Assert.Equal(ProfileUpgrade.StartupWork.Upgrade, ProfileUpgrade.StartupWorkFor(source));
            Assert.Equal(ProfileUpgrade.StartupWork.Upgrade, ProfileUpgrade.StartupWorkFor(lease.ProfileDirectory));
            ProfileUpgrade.Complete(lease, []);
            Assert.Equal(ProfileUpgrade.StartupWork.Open, ProfileUpgrade.StartupWorkFor(lease.ProfileDirectory));
        }
        Assert.True(ProfileUpgrade.HasPublishedGeneration(source));
        Assert.Equal(ProfileUpgrade.StartupWork.Open, ProfileUpgrade.StartupWorkFor(source));
        Assert.Equal("MeowChan", ProfileRegistry.NormalizeName(null, source));
    }

    [Theory]
    [InlineData(1380, false)]
    [InlineData(740, true)]
    public void FreshMigrationOpensWithoutAReturnPromptAndOffersReturnInProfileBackups(int width, bool compact) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory root = new();
        string source = CreateSource(root.Path);
        Config settings = Config.LoadConfig(source);
        settings.FirstRunSetupPending = false;
        settings.Language = "en";
        settings.WindowWidth = width;
        settings.SaveConfig();
        await using DesktopSessionHost session = new(source, providers: [], admitProfileUpgrade: true);
        Assert.True(session.OfferProfileReturnAtStartup);
        Assert.False(session.LegacyProfileSourceChanged);
        // Keep this headless interaction check free of transitions that can outlive its scoped clock.
        await using MainWindow main = new(session)
        {
            Classes = { MotionPolicy.OffClass },
            ProfileRegistryPath = Path.Combine(root.Path, "profiles.json")
        };
        const string returnPromptId = "ProfileUpgradeReturn";
        using IDisposable reduceDialogMotion = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (AutomationProperties.GetAutomationId(window) == returnPromptId) window.Classes.Add(MotionPolicy.OffClass);
        });
        using IDisposable reduceExpanderMotion = Expander.TemplateAppliedEvent.AddClassHandler<Expander>((expander, args) =>
        {
            // Semi's expander chevron has a template transition outside the workspace motion styles.
            if (ReferenceEquals(TopLevel.GetTopLevel(expander), main) && args.NameScope.Find("PART_PathIcon") is Control chevron)
                chevron.Transitions = null;
        });
        var lifetime = new ClassicDesktopStyleApplicationLifetime();
        App.SetMainWindow(lifetime, main);
        main.Show();
        main.PlatformImpl!.Activated?.Invoke();

        main.UpdateLayout();
        await BooruTestSupport.WaitAsync(() =>
            main.FindControl<WorkspaceBanner>("ShellActionErrorBanner") is { IsEffectivelyVisible: true, Type: NotificationType.Warning }
            && main.FindControl<TextBlock>("ShellActionError")?.Text?.Contains(ProfileUpgradeCatalog.MigratedMessage, StringComparison.Ordinal) == true,
            "the visible migration completion notification");
        Assert.DoesNotContain(main.GetVisualDescendants().OfType<FeedbackToastContent>(),
            toast => toast.Message == ProfileUpgradeCatalog.MigratedMessage);
        await main.StartupTimingRestoreTask;
        Assert.True(session.State == DesktopSessionState.Ready, session.StartupError);
        Assert.True(main.StartupProfileDecision.IsCompletedSuccessfully);
        Assert.DoesNotContain(main.OwnedWindows, window =>
            AutomationProperties.GetAutomationId(window) is returnPromptId or "ProfileUpgradeSourceChanged");

        Activate(main, main.FindControl<Button>("SettingsNavigationButton")!);
        Assert.True(main.SettingsPageVisible);
        SettingsEditor editor = main.SettingsEditor;
        BooruReviewTestPlatform.Resize(main, width);
        ContextGestures.Settle(main);
        Assert.Equal(width, main.ClientSize.Width);
        Assert.True(editor.CanOpenSectionNavigation);
        const string storageSection = "settings.worker-budgets";
        var categories = editor.FindControl<ScrollViewer>("SettingsCategories")!;
        var sections = editor.FindControl<SectionNavigationControl>("SettingsSections")!;
        Assert.Equal(!compact, categories.IsEffectivelyVisible);
        Assert.Equal(compact, sections.IsEffectivelyVisible);
        if (compact)
        {
            Assert.False(sections.IsExpanded);
            ToggleButton opener = Assert.Single(sections.GetVisualDescendants().OfType<ToggleButton>(),
                button => button.IsEffectivelyVisible);
            Activate(main, opener);
            Assert.True(sections.IsExpanded);
            ContextGestures.Settle(main);
        }
        Control navigation = compact ? sections : categories;
        Button storage = Assert.Single(navigation.GetVisualDescendants().OfType<Button>(),
            button => button.IsEffectivelyVisible && Equals(button.Tag, storageSection));
        Activate(main, storage);
        ContextGestures.Settle(main);
        Expander backups = SidePanelDesignTests.ById<Expander>(editor, "ProfileBackups");
        Assert.True(backups.IsEffectivelyVisible);
        Assert.True(Assert.Single((await session.ReadProfileBackupsAsync()).Entries).BeforeUpgrade);
        // Keep the real Expanded event and backup read, without requiring the headless render clock
        // to finish a theme transition before the actions become available.
        backups.ContentTransition = null;
        backups.IsExpanded = true;
        const string returnId = "ProfileBackupRestore-before-upgrade";
        IEnumerable<Button> BackupButtons() => backups.GetVisualDescendants().OfType<Button>()
            .Where(button => button.IsEffectivelyVisible);
        await BooruTestSupport.WaitAsync(() =>
        {
            main.UpdateLayout();
            return BackupButtons().Any(button => AutomationProperties.GetAutomationId(button) == returnId);
        }, "the visible pre-upgrade restore action");

        Button restore = Assert.Single(BackupButtons(), button => AutomationProperties.GetAutomationId(button) == returnId);
        Assert.Equal("Return to 1.1.3…", restore.Content);
        Assert.True(restore.IsEffectivelyEnabled);
        Assert.Contains(BackupButtons(), button => AutomationProperties.GetAutomationId(button) == "ProfileBackupOpen-before-upgrade");
        Activate(main, restore);
        await BooruTestSupport.WaitAsync(() => main.OwnedWindows.Any(window => window.IsVisible &&
            AutomationProperties.GetAutomationId(window) == returnPromptId), "the restore prompt from profile backups");
        Window prompt = Assert.Single(main.OwnedWindows, window => window.IsVisible && AutomationProperties.GetAutomationId(window) == returnPromptId);
        Button accept = SidePanelDesignTests.ById<Button>(prompt, returnPromptId + ".accept");
        Assert.True(accept.IsEffectivelyVisible && accept.IsEffectivelyEnabled);
        Button close = Assert.Single(prompt.GetVisualDescendants().OfType<Button>(), button => Equals(button.Content, Texts.T("profile.switch.close")));
        Assert.True(close.IsEffectivelyVisible && close.IsEffectivelyEnabled);
        close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await BooruTestSupport.WaitAsync(() => !prompt.IsVisible && !main.OwnedWindows.Contains(prompt) && restore.IsEffectivelyEnabled,
            "the restore prompt to close and re-enable the backup action");

        static void Activate(Window window, Button button)
        {
            Assert.True(button.IsEffectivelyVisible && button.IsEffectivelyEnabled);
            Assert.True(button.IsTabStop);
            Assert.True(button.Focus(NavigationMethod.Tab));
            Assert.Same(button, window.FocusManager?.GetFocusedElement());
            window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
            window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FirstStartupCreatesAProfileWithAMissingParent(bool commandLineProfile)
    {
        using TempDirectory root = new();
        string missingParent = Path.Combine(root.Path, "new-parent");
        string target = Path.Combine(missingParent, commandLineProfile ? "chosen-profile" : ".MeowChan");
        string profile = commandLineProfile ? Config.ResolveProfileOverrides(target, null, null)!
            : Config.ResolveDefaultProfileDirectory(missingParent);
        Assert.Equal(target, profile);
        Assert.Equal(ProfileUpgrade.StartupWork.Open, ProfileUpgrade.StartupWorkFor(profile));
        Assert.False(Directory.Exists(missingParent));

        using ProfileLease lease = ProfileUpgrade.Open(profile, root.Path);
        Assert.Equal(target, lease.ProfileDirectory);
        Assert.True(lease.WasEmptyAtAcquisition);
        Assert.True(Directory.Exists(target));
        Assert.False(ProfileUpgrade.HasPublishedGeneration(target));
    }

    [Fact]
    public void ReadyProfileInventoryKeepsTheStartupWindowResponsiveAndCancelable() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory root = new();
        string source = CreateSource(root.Path);
        string working;
        using (ProfileLease lease = ProfileUpgrade.Open(source, root.Path))
        {
            working = lease.ProfileDirectory;
            ProfileUpgrade.Complete(lease, []);
        }
        Assert.Equal(ProfileUpgrade.StartupWork.Open, ProfileUpgrade.StartupWorkFor(source));
        Assert.Null(ProfileInstanceIdentity.TryRead(source));

        using ManualResetEventSlim releaseInventory = new();
        TaskCompletionSource<int> inspecting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int uiThread = Environment.CurrentManagedThreadId;
        ProfileCopyWindow progress = new("MeowChan");
        progress.Show();
        Task<DesktopSessionHost> opening = App.OpenSessionAtStartupAsync(progress, () => source, (path, _) =>
        {
            if (path != Path.Combine(source, "unfinished.journal")) return;
            inspecting.SetResult(Environment.CurrentManagedThreadId);
            if (!releaseInventory.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("The UI did not release the inventory.");
        });
        try
        {
            Assert.NotEqual(uiThread, await inspecting.Task.WaitAsync(TimeSpan.FromSeconds(10)));
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                Assert.False(opening.IsCompleted);
                Assert.True(progress.IsVisible);
                Assert.Equal(Texts.T("profile.switch.openName", ProfileRegistry.NormalizeName(null, source)), progress.Title);
                Assert.Equal(Texts.T("profile.state.checking"), SidePanelDesignTests.ById<TextBlock>(progress, "ProfileCopyStatus").Text);
                Button cancel = SidePanelDesignTests.ById<Button>(progress, "ProfileCopyCancel");
                Assert.True(cancel.IsEnabled);
                cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.False(cancel.IsEnabled);
            });
            releaseInventory.Set();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            {
                await using DesktopSessionHost host = await opening;
            });
            using ProfileLease reopened = ProfileLease.Acquire(working);
            Assert.Equal(ProfileManifest.Ready, ProfileManifest.Read(reopened.ProfileDirectory)?.State);
        }
        finally
        {
            releaseInventory.Set();
            progress.Close();
        }
    });

    [Fact]
    public void InsufficientSpaceLeavesTheSourceGenerationUntouched()
    {
        using TempDirectory root = new();
        string source = CreateSource(root.Path);
        byte[] settings = File.ReadAllBytes(Path.Combine(source, "settings.json"));
        ProfileCopySpaceException failure = Assert.Throws<ProfileCopySpaceException>(() => ProfileUpgrade.Open(source, root.Path, availableBytes: _ => 0));
        Assert.Contains("insufficient space", failure.Message, StringComparison.Ordinal);
        Assert.True(failure.RequiredBytes > 0);
        Assert.Equal(0, failure.AvailableBytes);
        Assert.Equal(Texts.T("profile.copy.insufficientSpace", SizeText.Format(failure.RequiredBytes), SizeText.Format(0)),
            App.StartupFailureMessage(failure));
        Assert.Equal(settings, File.ReadAllBytes(Path.Combine(source, "settings.json")));
        Assert.False(Directory.Exists(source + ".1.2.0"));
    }

    [Theory]
    [InlineData("settings.json")]
    [InlineData("settings.json.bak")]
    public void ChangedInProfileDownloadExclusionPreventsPublication(string settingsName)
    {
        using TempDirectory root = new();
        string source = CreateSource(root.Path);
        string original = Directory.CreateDirectory(Path.Combine(source, "A")).FullName;
        string changed = Directory.CreateDirectory(Path.Combine(source, "B")).FullName;
        string settings = Path.Combine(source, settingsName);
        File.WriteAllText(settings, JsonSerializer.Serialize(new { DownloadPath = original }));
        string changedSettings = JsonSerializer.Serialize(new { DownloadPath = changed });

        string file = Path.Combine(changed, "externalizing.png");
        File.WriteAllText(file, "media");
        var progress = new List<(string Path, long Bytes)>();
        Assert.Throws<InvalidDataException>(() => ProfileUpgrade.Open(source, root.Path, availableBytes: _ =>
        {
            File.WriteAllText(settings, changedSettings);
            return long.MaxValue;
        }, progress: (path, bytes) => progress.Add((path, bytes))));
        Assert.DoesNotContain(progress, entry => entry.Path == file && entry.Bytes > 0);
        Assert.False(Directory.Exists(source + ".1.2.0"));
        Assert.Empty(Directory.EnumerateDirectories(root.Path, "*.pending-*"));
        Assert.Equal(changedSettings, File.ReadAllText(settings));
        Assert.True(Directory.Exists(original));
        Assert.True(Directory.Exists(changed));
    }

    [Theory]
    [InlineData("settings.json", false)]
    [InlineData("settings.json.bak", false)]
    [InlineData("settings.json", true)]
    [InlineData("settings.json.bak", true)]
    public void ChangingBetweenExternalDownloadPathsPreventsPublication(string settingsName, bool duringCopy)
    {
        using TempDirectory root = new();
        string source = CreateSource(root.Path);
        string settings = Path.Combine(source, settingsName);
        string first = JsonSerializer.Serialize(new { DownloadPath = Path.Combine(root.Path, "external-A") });
        string second = JsonSerializer.Serialize(new { DownloadPath = Path.Combine(root.Path, "external-B") });
        File.WriteAllText(settings, first);
        bool changed = false;

        var error = Assert.Throws<InvalidDataException>(() => ProfileUpgrade.Open(source, root.Path,
            availableBytes: _ =>
            {
                if (!duringCopy) Change();
                return long.MaxValue;
            }, progress: (path, bytes) =>
            {
                if (duringCopy && path == Path.Combine(source, "unfinished.journal") && bytes > 0 && !changed) Change();
            }));
        if (!duringCopy) Assert.Contains("DownloadPath", error.Message, StringComparison.Ordinal);
        Assert.Contains(settingsName, error.Message, StringComparison.Ordinal);
        Assert.True(changed);
        Assert.False(ProfileUpgrade.HasPublishedGeneration(source));
        Assert.Empty(Directory.EnumerateDirectories(root.Path, "*.pending-*"));

        void Change()
        {
            File.WriteAllText(settings, second);
            changed = true;
        }
    }

    [Fact]
    public void CancellationInsideOneLargeFileCleansUpThePartialCopy()
    {
        using TempDirectory root = new();
        string source = CreateSource(root.Path);
        const int length = 4 * 1024 * 1024;
        string large = Path.Combine(source, "large.bin");
        File.WriteAllBytes(large, new byte[length]);
        string hash = FileHash(large);
        using CancellationTokenSource cancellation = new();
        Assert.Throws<OperationCanceledException>(() => ProfileUpgrade.Open(source, root.Path,
            progress: (path, bytes) =>
            {
                if (Path.GetFileName(path) == "large.bin" && bytes is > 0 and < length) cancellation.Cancel();
            }, token: cancellation.Token));
        Assert.False(Directory.Exists(source + ".1.2.0"));
        Assert.Empty(Directory.EnumerateDirectories(root.Path, "*.pending-*"));
        Assert.Equal(hash, FileHash(large));
    }

    [Legacy113WriterFact]
    public async Task ReleasedArchiveSurvivesAnInterruptedUpgradeAndWritesThroughTheNewSession()
    {
        using TempDirectory root = new();
        string source = Path.Combine(root.Path, "legacy");
        string media = Directory.CreateDirectory(Path.Combine(root.Path, "downloads")).FullName;
        using (Legacy113ProfileWriter released = new()) await released.WriteArchiveThreadAsync(source, media);
        string digest = FileHash(Path.Combine(source, "archive.db"));
        Assert.Throws<IOException>(() => ProfileUpgrade.Open(source, media, beforePublish: () => throw new IOException("interrupted")));
        Assert.False(ProfileUpgrade.HasPublishedGeneration(source));
        var resource = new ResourceId("4chan", "g", "123");
        for (int start = 0; start < 2; start++)
        {
            using ProfileLease working = ProfileUpgrade.Open(source, media);
            string backup = Assert.IsType<string>(ProfileUpgrade.SnapshotFor(working.ProfileDirectory));
            Assert.Equal(digest, FileHash(Path.Combine(backup, ProfileSnapshot.DataName, "archive.db")));
            await using (ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(working.ProfileDirectory, working))
            {
                await using (ArchiveReader reader = await ArchiveReader.OpenAsync(working.ProfileDirectory))
                    Assert.Equal(start == 0 ? "Released archive" : "Updated title", Assert.Single((await reader.ListThreadsAsync()).Items).Title);
                await catalog.UpdateObservedTitleAsync(resource, "Updated title");
            }
            ProfileUpgrade.Complete(working, [media]);
        }
        Assert.Equal(digest, FileHash(Path.Combine(source, "archive.db")));
    }

    [Legacy113WriterFact]
    public async Task AbsentLinkedOriginalKeepsItsPathWhileTheDriveIsOffline()
    {
        using TempDirectory root = new();
        string source = Path.Combine(root.Path, "legacy");
        string drive = Directory.CreateDirectory(Path.Combine(root.Path, "drive")).FullName;
        string offline = Path.Combine(root.Path, "offline");
        File.WriteAllText(Path.Combine(drive, "original.png"), "original");
        using Legacy113ProfileWriter writer = new();
        await writer.WriteAsync(source, drive, "original.png");
        Directory.Move(drive, offline);
        using ProfileLease working = ProfileUpgrade.Open(source, root.Path);
        Assert.False(Directory.Exists(drive));
        Assert.False(Directory.Exists(Path.Combine(working.ProfileDirectory, "upgrade-downloads")));
        Assert.Empty(Directory.EnumerateFiles(working.ProfileDirectory, "original.png", SearchOption.AllDirectories));
        Assert.Equal(await File.ReadAllBytesAsync(Path.Combine(source, BooruCatalogStore.FileName)),
            await File.ReadAllBytesAsync(Path.Combine(working.ProfileDirectory, BooruCatalogStore.FileName)));
        Assert.Equal("original", await File.ReadAllTextAsync(Path.Combine(offline, "original.png")));
    }

    [Legacy113WriterFact]
    public async Task SingleLinkedFileAndItsManifestStayAtTheSharedLocation()
    {
        using TempDirectory root = new();
        string source = Path.Combine(root.Path, "legacy");
        string shared = Directory.CreateDirectory(Path.Combine(root.Path, "shared")).FullName;
        string downloads = Path.Combine(source, "downloads");
        using Legacy113ProfileWriter writer = new();
        await writer.WriteAsync(source, downloads, "original.png", originalDirectory: shared);
        File.WriteAllText(Path.Combine(shared, "original.png"), "kept");
        File.WriteAllText(Path.Combine(shared, ".meowchan-manifest.json"), "{}");
        File.WriteAllText(Path.Combine(shared, "unrelated.png"), "private");
        if (!OperatingSystem.IsWindows())
            File.CreateSymbolicLink(Path.Combine(shared, "unrelated-link"), Path.Combine(shared, "unrelated.png"));

        using ProfileLease working = ProfileUpgrade.Open(source, root.Path);
        string backup = Assert.IsType<string>(ProfileUpgrade.SnapshotFor(working.ProfileDirectory));
        string restored = Path.Combine(root.Path, "restored");
        ProfileSnapshot.Read(backup).Restore(backup, restored);
        foreach (string copy in new[] { Path.Combine(backup, ProfileSnapshot.DataName), working.ProfileDirectory, restored })
        {
            Assert.Empty(Directory.GetFiles(copy, "*.png", SearchOption.AllDirectories));
            Assert.Empty(Directory.GetFiles(copy, ".meowchan-manifest.json", SearchOption.AllDirectories));
            string path = JsonNode.Parse(File.ReadAllText(Path.Combine(copy, BooruCatalogStore.FileName)))!
                ["posts"]![0]!["localPath"]!.GetValue<string>();
            Assert.Equal(Path.Combine(shared, "original.png"), path);
        }
        Assert.Equal("kept", File.ReadAllText(Path.Combine(shared, "original.png")));
        Assert.Equal("{}", File.ReadAllText(Path.Combine(shared, ".meowchan-manifest.json")));
        Assert.Equal("private", File.ReadAllText(Path.Combine(shared, "unrelated.png")));
    }

    [Fact]
    public void UnknownWritablePartStopsBeforePublishingAnUpgrade()
    {
        using TempDirectory root = new();
        string source = CreateSource(root.Path);
        string tabs = Path.Combine(source, BooruSearchTabStore.FileName);
        const string future = """{"version":21,"state":{}}""";
        File.WriteAllText(tabs, future);
        var failure = Assert.Throws<InvalidDataException>(() => ProfileUpgrade.Open(source, root.Path));
        Assert.Contains("unsupported format 21", failure.Message, StringComparison.Ordinal);
        Assert.Equal(future, File.ReadAllText(tabs));
        Assert.False(Directory.Exists(source + ".1.2.0"));
    }

    [Fact]
    public void DamagedSnapshotCannotBeRestoredOrAdmittedForTheFirstTime()
    {
        using TempDirectory root = new();
        string source = CreateSource(root.Path);
        string target;
        using (ProfileLease lease = ProfileUpgrade.Open(source, root.Path))
            target = lease.ProfileDirectory;
        string backup = Assert.IsType<string>(ProfileUpgrade.SnapshotFor(target));
        string damaged = Path.Combine(backup, ProfileSnapshot.DataName, "settings.json");
        byte[] bytes = File.ReadAllBytes(damaged);
        bytes[^1] ^= 1;
        File.WriteAllBytes(damaged, bytes);
        string restore = Path.Combine(root.Path, "restored");
        var snapshot = ProfileSnapshot.Read(backup);
        Assert.Throws<InvalidDataException>(() => snapshot.Restore(backup, restore));
        Assert.Throws<InvalidDataException>(() => ProfileUpgrade.Open(source, root.Path));
        Assert.Throws<InvalidDataException>(() => ProfileUpgrade.Open(target, root.Path));
        Assert.False(Directory.Exists(restore));
        Assert.Equal(ProfileManifest.Preparing, ProfileManifest.Read(target)!.State);
        Assert.NotEqual(bytes, File.ReadAllBytes(Path.Combine(source, "settings.json")));
    }

    [Fact]
    public void CancellationAtPublicationLeavesOneRetryableGeneration()
    {
        using TempDirectory root = new();
        string source = CreateSource(root.Path);
        using CancellationTokenSource cancellation = new();
        Assert.Throws<OperationCanceledException>(() => ProfileUpgrade.Open(source, root.Path,
            beforePublish: cancellation.Cancel, token: cancellation.Token));
        Assert.False(Directory.Exists(source + ".1.2.0"));
        Assert.Empty(Directory.EnumerateDirectories(root.Path, "*.pending-*"));
        Guid generation;
        using (ProfileLease first = ProfileUpgrade.Open(source, root.Path))
        {
            var manifest = ProfileManifest.Read(first.ProfileDirectory)!;
            Assert.Equal(ProfileManifest.Preparing, manifest.State);
            generation = manifest.Generation;
            Assert.Throws<IOException>(() => ProfileUpgrade.Open(source, root.Path));
        }
        using ProfileLease second = ProfileUpgrade.Open(source, root.Path);
        Assert.Equal(generation, ProfileManifest.Read(second.ProfileDirectory)!.Generation);
        ProfileUpgrade.Complete(second, []);
        Assert.Equal(ProfileManifest.Ready, ProfileManifest.Read(second.ProfileDirectory)!.State);
        Assert.Single(Directory.EnumerateDirectories(root.Path, "*.1.2.0"));
    }

    [Fact]
    public void PrivateV4ReviewReceiptIsPreservedAsItsOwnStoreFixture()
    {
        using TempDirectory root = new();
        string source = CreateSource(root.Path);
        var operation = Guid.NewGuid();
        var document = $$"""
            {"Version":4,"Revision":1,"Tags":[],"Threads":[],"Media":[],"LocalOccurrences":[],"LocalMedia":[],
             "Aliases":[],"LastReview":{"OperationId":"{{operation:D}}","Revision":1}
            }
            """;
        File.WriteAllText(Path.Combine(source, PrivateTagStore.FileName), document);
        using ProfileLease lease = ProfileUpgrade.Open(source, root.Path);
        Assert.Equal("1.2.0", ProfileManifest.Read(lease.ProfileDirectory)!.Parts[PrivateTagStore.FileName].MinimumReader);
        var store = new PrivateTagStore(lease.ProfileDirectory, lease);
        Assert.Equal(new PrivateTagReviewReceipt(operation, 1), store.LastReviewReceipt());
        string backup = Assert.IsType<string>(ProfileUpgrade.SnapshotFor(lease.ProfileDirectory));
        string restored = Path.Combine(root.Path, "review-restored");
        ProfileSnapshot.Read(backup).Restore(backup, restored);
        Assert.Equal(document, File.ReadAllText(Path.Combine(restored, PrivateTagStore.FileName)));
    }

    [Legacy113WriterFact]
    public async Task ProfileOnlyRestoreKeepsMigratedBooruTabsAndTheReleasedWriterCanEditOtherData()
    {
        using TempDirectory root = new();
        string source = Path.Combine(root.Path, "original");
        string downloads = Directory.CreateDirectory(Path.Combine(root.Path, "downloads")).FullName;
        const string originalName = "original.png";
        byte[] original = BooruUiFixtures.Png(5);
        await File.WriteAllBytesAsync(Path.Combine(downloads, originalName), original);
        string outside = Directory.CreateDirectory(Path.Combine(root.Path, "outside-downloads")).FullName;
        string outsideMedia = Path.Combine(outside, "uncopied.png");
        await File.WriteAllBytesAsync(outsideMedia, original);
        string[] mediaLinks = [];
        if (OperatingSystem.IsLinux())
        {
            mediaLinks = [Path.Combine(downloads, "FK"), Path.Combine(downloads, "file-link.png")];
            Directory.CreateSymbolicLink(mediaLinks[0], outside);
            File.CreateSymbolicLink(mediaLinks[1], outsideMedia);
        }
        using (Legacy113ProfileWriter historical = new())
        {
            await historical.WriteAsync(source, downloads, originalName);
            await historical.WriteTabsAsync(source, draft: false);
        }
        string originalTabsHash = FileHash(Path.Combine(source, BooruTabDocument.FileName));

        string tags = JsonSerializer.Serialize(new { Version = 1, Revision = 1,
            Tags = new[] { new { Id = Guid.NewGuid(), Name = downloads } }, Threads = Array.Empty<object>(), Media = Array.Empty<object>() });
        await File.WriteAllTextAsync(Path.Combine(source, PrivateTagStore.FileName), tags);

        string working;
        string workingOriginal;
        await using (DesktopSessionHost host = new(source, providers: [], admitProfileUpgrade: true))
        {
            await host.StartAsync();
            Assert.Equal(DesktopSessionState.Ready, host.State);
            Assert.Equal(0, host.UpgradeMediaLinksSkipped);
            working = host.ProfileDirectory;
            Assert.NotEqual(source, working);
            Assert.Equal(downloads, host.Config.DownloadPath);
            workingOriginal = Path.Combine(host.Config.DownloadPath, originalName);
            Assert.Equal(original, await File.ReadAllBytesAsync(workingOriginal));
        }

        await BooruSearchTabPersistenceTests.ReopenLegacyPageWithKnownEndAsync(working, editDeferredTab: true);
        using (ProfileLease lease = ProfileLease.Acquire(working))
        {
            var catalog = new BooruCatalogStore(working, lease);
            var previous = Assert.Single(catalog.Read().Posts);
            Assert.Equal("fixture-asset", previous.LocalAssetId);
            Assert.NotNull(previous.LocalPath);
            Assert.Equal(original, await File.ReadAllBytesAsync(previous.LocalPath));
            Assert.Equal(workingOriginal, previous.LocalPath);
            catalog.UpsertPost(new BooruPostClaim("e621", "123", BooruPostClaimPresence.None), DateTimeOffset.UtcNow);
        }

        await using (DesktopSessionHost reopened = new(source, providers: [], admitProfileUpgrade: true))
        {
            await reopened.StartAsync();
            Assert.Equal(DesktopSessionState.Ready, reopened.State);
            Assert.Equal(working, reopened.ProfileDirectory);
            Assert.Equal(2, ProfileManifest.Read(working)!.Parts[BooruCatalogStore.FileName].Version);
        }
        await BooruSearchTabPersistenceTests.ReopenLegacyPageWithKnownEndAsync(working, editDeferredTab: false);

        string backup = Assert.IsType<string>(ProfileUpgrade.SnapshotFor(working));
        string restored = Path.Combine(root.Path, "restored");
        ProfileSnapshot snapshot = ProfileSnapshot.Read(backup);
        Assert.Equal(BooruTabDocument.Version, snapshot.Profile.Parts[BooruTabDocument.FileName].Version);
        Assert.Contains(downloads, snapshot.Profile.ExternalMediaRoots);
        Assert.Empty(Assert.IsType<ProfileExternalMedia[]>(snapshot.ManagedMedia));
        Assert.Equal(0, snapshot.MediaRelocationVersion);
        Assert.False(Directory.Exists(Path.Combine(backup, "media")));
        Assert.False(Directory.Exists(Path.Combine(working, "upgrade-downloads")));
        Assert.All(mediaLinks, link => Assert.NotNull(new FileInfo(link).LinkTarget));
        long profileBytes = snapshot.Files.Sum(file => file.Length);
        var space = Assert.Throws<ProfileCopySpaceException>(() =>
            snapshot.Restore(backup, restored, availableBytes: _ => profileBytes - 1));
        Assert.Equal(profileBytes, space.RequiredBytes);
        Assert.Equal(profileBytes - 1, space.AvailableBytes);
        Assert.False(Directory.Exists(restored));
        snapshot.Restore(backup, restored, availableBytes: _ => profileBytes);
        Assert.Equal(snapshot.Files.Select(file => file.Name), Directory.EnumerateFiles(restored, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(restored, path)).Order(StringComparer.Ordinal));
        foreach (ProfileSnapshotFile file in snapshot.Files)
        {
            Assert.Equal(file.Sha256, FileHash(Path.Combine(restored, file.Name)));
            Assert.Equal(file.Sha256, FileHash(Path.Combine(backup, ProfileSnapshot.DataName, file.Name)));
            if (file.Name == BooruTabDocument.FileName)
            {
                Assert.Equal(originalTabsHash, FileHash(Path.Combine(source, file.Name)));
                Assert.Equal(new FileInfo(Path.Combine(source, file.Name)).Length, file.SourceLength);
            }
            else Assert.Equal(file.Sha256, FileHash(Path.Combine(source, file.Name)));
        }
        Assert.Equal(original, await File.ReadAllBytesAsync(outsideMedia));
        string workingCatalog = Path.Combine(working, BooruCatalogStore.FileName);
        string sourceCatalog = Path.Combine(source, BooruCatalogStore.FileName);
        string restoredCatalog = Path.Combine(restored, BooruCatalogStore.FileName);
        string beforeReturn = FileHash(workingCatalog);
        string legacyHash = FileHash(sourceCatalog);
        string beforeEdit = FileHash(restoredCatalog);
        Legacy113ProfileWriter.CheckMigratedBooruTabs(restored);
        using (Legacy113ProfileWriter returning = new())
        {
            returning.CheckLegacyBooruTabs(source);
            returning.CheckAndEditNonTabData(restored, downloads, originalName, edit: true);
        }
        using (Legacy113ProfileWriter returning = new())
            returning.CheckAndEditNonTabData(restored, downloads, originalName, edit: false);
        Assert.NotEqual(beforeEdit, FileHash(restoredCatalog));
        Assert.Equal(legacyHash, FileHash(sourceCatalog));
        Assert.Equal(beforeReturn, FileHash(workingCatalog));
        Assert.Equal(original, await File.ReadAllBytesAsync(workingOriginal));
        Assert.True(File.Exists(Path.Combine(working, BooruCatalogStore.FileName)));
        Assert.Equal(1, ProfileManifest.Inspect(restored)[BooruCatalogStore.FileName].Version);
    }

    [Legacy113WriterFact]
    public void ReleasedWriterCanEditTheEmptyReturnCatalogAfterVerifyingANativeMixedProfileSnapshot()
    {
        using TempDirectory root = new();
        string native = Path.Combine(root.Path, "native");
        using (ProfileLease lease = ProfileUpgrade.Open(native, root.Path))
        {
            Config settings = Config.LoadConfig(native, lease);
            settings.DownloadPath = Path.Combine(native, "downloads");
            settings.SaveConfig(native);
            var catalog = new BooruCatalogStore(native, lease);
            catalog.UpsertPost(new BooruPostClaim("danbooru", "123", BooruPostClaimPresence.None), DateTimeOffset.UnixEpoch);
            catalog.UpsertPost(new BooruPostClaim("e621", "123", BooruPostClaimPresence.None), DateTimeOffset.UnixEpoch);
            catalog.UpsertWatcher(new("fixture-watcher", "danbooru", "cat", "Active", DateTimeOffset.UnixEpoch));
            ProfileUpgrade.Complete(lease, []);
            using ProfileAdmissionToken admission = lease.Admission.EnterStartupWriter();
            ProfileSnapshotRequest.Schedule(lease, admission);
        }
        using (ProfileUpgrade.Open(native, root.Path)) { }
        string backup = Assert.Single(ProfileSnapshotRequest.ReadStatus(native).Entries).Path;
        var snapshot = ProfileSnapshot.Read(backup);
        snapshot.VerifyData(backup);
        Assert.Equal(2, snapshot.Profile.Parts[BooruCatalogStore.FileName].Version);
        string original = Path.Combine(native, BooruCatalogStore.FileName);
        string hash = FileHash(original);

        // Exercise the return artifact with the release writer after the native snapshot is verified.
        string restored = Directory.CreateDirectory(Path.Combine(root.Path, "legacy-return")).FullName;
        string downloads = Path.Combine(restored, "downloads");
        using (Legacy113ProfileWriter returning = new())
            returning.CheckEmptyReturnAndEdit(restored, downloads, edit: true);
        using (Legacy113ProfileWriter returning = new())
            returning.CheckEmptyReturnAndEdit(restored, downloads, edit: false);
        Assert.Equal(hash, FileHash(original));
        snapshot.VerifyData(backup);
    }

    private static string FileHash(string path)
    {
        using FileStream file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file));
    }

    [Legacy113WriterFact]
    public async Task RestoreKeepsOriginalPathsEvenWhenTheProfileAndMediaAreDetached()
    {
        using TempDirectory root = new();
        string source = Path.Combine(root.Path, "original");
        string downloads = Path.Combine(source, "downloads");
        string previous = Directory.CreateDirectory(Path.Combine(root.Path, "older-downloads")).FullName;
        const string name = "original.png";
        byte[] internalBytes = BooruUiFixtures.Png(5);
        byte[] externalBytes = BooruUiFixtures.Png(6);
        await File.WriteAllBytesAsync(Path.Combine(previous, name), externalBytes);
        using Legacy113ProfileWriter historical = new();
        await historical.WriteAsync(source, downloads, name, previous);
        Directory.CreateDirectory(downloads);
        await File.WriteAllBytesAsync(Path.Combine(downloads, name), internalBytes);
        await historical.WriteTabsAsync(source, draft: false);

        string working;
        await using (DesktopSessionHost host = new(source, providers: [], admitProfileUpgrade: true))
        {
            await host.StartAsync();
            Assert.Equal(DesktopSessionState.Ready, host.State);
            working = host.ProfileDirectory;
        }
        Assert.Empty(Directory.EnumerateFiles(working, name, SearchOption.AllDirectories));
        string detachedProfile = Path.Combine(root.Path, "detached-profile");
        string detachedMedia = Path.Combine(root.Path, "detached-media");
        Directory.Move(source, detachedProfile);
        Directory.Move(previous, detachedMedia);
        string backup = Assert.IsType<string>(ProfileUpgrade.SnapshotFor(working));
        string restored = Path.Combine(root.Path, "restored");
        ProfileSnapshot.Read(backup).Restore(backup, restored);

        Assert.Empty(Directory.EnumerateFiles(restored, name, SearchOption.AllDirectories));
        Legacy113ProfileWriter.CheckMigratedBooruTabs(restored);
        historical.CheckAndEditNonTabData(restored, downloads, name, edit: true, previous: previous);
        historical.CheckAndEditNonTabData(restored, downloads, name, edit: false, previous: previous);
        Assert.False(Directory.Exists(source));
        Assert.False(Directory.Exists(previous));
        Assert.Equal(internalBytes, await File.ReadAllBytesAsync(Path.Combine(detachedProfile, "downloads", name)));
        Assert.Equal(externalBytes, await File.ReadAllBytesAsync(Path.Combine(detachedMedia, name)));
    }

    private sealed class WatchTransport(byte[] bytes) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            HttpContent content = request.RequestUri!.AbsolutePath switch
            {
                "/g/777.png" => new ByteArrayContent(bytes),
                "/boards.json" => new StringContent("""{"boards":[{"board":"g","title":"Technology"}]}"""),
                "/g/thread/123.json" => new StringContent(JsonSerializer.Serialize(new
                {
                    posts = new[] { new { no = 123, sub = "Watch fixture", tim = 777, filename = "fixture", ext = ".png",
                        fsize = bytes.Length, md5 = Convert.ToBase64String(MD5.HashData(bytes)) } }
                })),
                _ => throw new InvalidOperationException("Unexpected watch request: " + request.RequestUri)
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }

    private static string CreateSource(string parent, string name = "legacy")
    {
        string source = Path.Combine(parent, name);
        using ProfileLease lease = ProfileLease.Acquire(source);
        Config initial = Config.LoadConfig(source, lease);
        initial.DownloadPath = Path.Combine(source, "downloads");
        initial.AutomaticUpdateChecks = false;
        initial.SaveConfig(source);
        File.WriteAllText(Path.Combine(source, "unfinished.journal"), "pending");
        return source;
    }
}

[Collection("Background performance")]
public sealed class BooruProfileFormatTests(ITestOutputHelper output)
{
    private const int MiB = 1024 * 1024;
    private const int MaximumBytes = BooruCatalogStore.MaximumDocumentBytes;

    [Fact]
    public void Scanning119MiBStaysWithinTheTimeAndAllocationBudgets()
    {
        using TempDirectory root = new();
        string path = Path.Combine(root.Path, BooruCatalogStore.FileName);
        const string start = """{"posts":[{}""";
        const string end = """],"watchers":[],"schemaVersion":2}""";
        string tags = string.Join(',', Enumerable.Range(0, 46).Select(index =>
            $$"""{"name":"detailed_fixture_tag_{{index}}","category":"general"}"""));
        string post = $$""",{"sourceId":"e621","postId":"123","claim":{"fields":"tags","tags":[{{tags}}]},"findings":[]}""";
        long seedStarted = Stopwatch.GetTimestamp();
        WriteSizedCatalog(path, 119 * MiB, start, post, "", end, ' ');
        TimeSpan seedIo = Stopwatch.GetElapsedTime(seedStarted);

        long bytesBefore = GC.GetAllocatedBytesForCurrentThread();
        long started = Stopwatch.GetTimestamp();
        var formats = ProfileManifest.Inspect(root.Path);
        TimeSpan elapsed = Stopwatch.GetElapsedTime(started);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - bytesBefore;
        long fileBytes = new FileInfo(path).Length;

        output.WriteLine("119 MiB: scan {0:F1} ms, seedIo {1:F1} ms, file {2} bytes, {3} bytes allocated",
            elapsed.TotalMilliseconds, seedIo.TotalMilliseconds, fileBytes, allocated);
        Assert.Equal(2, formats[BooruCatalogStore.FileName].Version);
        Assert.True(elapsed <= TimeSpan.FromSeconds(1.2),
            $"119 MiB scan took {elapsed.TotalMilliseconds:F1} ms (seedIo {seedIo.TotalMilliseconds:F1} ms, file {fileBytes} bytes, allocated {allocated} bytes).");
        Assert.InRange(allocated, 0, 4 * MiB);
    }

    [Theory]
    [InlineData("booru-catalog.json")]
    [InlineData("booru-catalog.json.bak")]
    public void ScansThroughLongUnicodeTokensToAnEscapedTopLevelMarker(string name)
    {
        using TempDirectory root = new();
        const string start = "{\"label\":\"";
        string label = new string('x', 64 * 1024 - start.Length - 4) + new string('雪', 32 * 1024);
        const string end = "\",\"posts\":[{\"schemaVersion\":99}],\"\\u0073CHEMAVERSION\":2,\"watchers\":[]}";
        File.WriteAllText(Path.Combine(root.Path, name), start + label + end, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        Assert.Equal(new ProfilePartFormat(2, "1.2.0", "1.2.0"), ProfileManifest.Inspect(root.Path)[name]);
    }

    [Fact]
    public void AReplacementCharacterInABomCatalogPropertyNameDoesNotHideTheFormatMarker()
    {
        using TempDirectory root = new();
        string name = BooruCatalogStore.FileName + ".bak";
        byte[] json = """{"unknown":[],"schemaVersion":2}"""u8.ToArray();
        json[2] = 0xff;
        File.WriteAllBytes(Path.Combine(root.Path, name), [.. Encoding.UTF8.Preamble, .. json]);

        Assert.Equal(new ProfilePartFormat(2, "1.2.0", "1.2.0"), ProfileManifest.Inspect(root.Path)[name]);
    }

    [Theory]
    [InlineData("1,\"version\":2", "invalid format marker")]
    [InlineData("1.0", "invalid format marker")]
    [InlineData("\"1\"", "invalid format marker")]
    [InlineData("2147483648", "invalid format marker")]
    [InlineData("21", "unsupported format 21")]
    public void RejectsLateInvalidAndFutureMarkers(string marker, string message)
    {
        using TempDirectory root = new();
        string path = Path.Combine(root.Path, BooruCatalogStore.FileName + ".bak");
        File.WriteAllText(path, "{\"posts\":[" + new string(' ', 96 * 1024) + "],\"schemaVersion\":" + marker + "}");
        var failure = Assert.Throws<InvalidDataException>(() => ProfileManifest.Inspect(root.Path));
        Assert.Contains(message, failure.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{\"schemaVersion\":21,\"posts\":[")]
    [InlineData("{\"schemaVersion\":1,\"version\":2,\"posts\":[")]
    [InlineData("{\"schemaVersion\":1} {\"schemaVersion\":21}")]
    public void DamagedJsonLeavesTheFormatUndeclaredAndTheCatalogUnreadable(string document)
    {
        using TempDirectory root = new();
        using ProfileLease lease = ProfileLease.Acquire(root.Path);
        string path = Path.Combine(root.Path, BooruCatalogStore.FileName);
        File.WriteAllText(path, document);
        Assert.DoesNotContain(BooruCatalogStore.FileName, ProfileManifest.Inspect(root.Path));
        Assert.Throws<InvalidDataException>(() => new BooruCatalogStore(root.Path, lease).Read());
        Assert.Equal(document, File.ReadAllText(path));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    public void AppliesTheInclusive128MiBReadBoundary(int offset)
    {
        using TempDirectory root = new();
        string path = Path.Combine(root.Path, BooruCatalogStore.FileName);
        WriteSizedCatalog(path, MaximumBytes + offset, """{"posts":[],"watchers":[],"schemaVersion":""",
            new string(' ', 16 * 1024), "", "1}", ' ');

        if (offset > 0)
            Assert.Throws<InvalidDataException>(() => ProfileManifest.Inspect(root.Path));
        else
            Assert.Equal(1, ProfileManifest.Inspect(root.Path)[BooruCatalogStore.FileName].Version);
    }

    [Fact]
    public void TheReadLimitAlsoAppliesWhenTheOpenCatalogGrows()
    {
        using TempDirectory root = new();
        string path = Path.Combine(root.Path, BooruCatalogStore.FileName);
        using FileStream writer = new(path, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite);
        using FileStream reader = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var bounded = new ProfileBooruCatalogReadStream(reader);
        writer.SetLength(MaximumBytes + 1L);
        Assert.Throws<InvalidDataException>(() => bounded.CopyTo(Stream.Null));
    }

    [Theory]
    [InlineData("booru-catalog.json")]
    [InlineData("booru-catalog.json.bak")]
    public void AnOversizedCatalogPreventsProfileUpgrade(string name)
    {
        using TempDirectory root = new();
        string source = Directory.CreateDirectory(Path.Combine(root.Path, "legacy")).FullName;
        string path = Path.Combine(source, name);
        using (FileStream file = File.Create(path))
            file.SetLength(MaximumBytes + 1L);

        byte[] hash;
        using (FileStream original = File.OpenRead(path))
            hash = SHA256.HashData(original);
        var failure = Assert.Throws<InvalidDataException>(() =>
            ProfileUpgrade.Open(source, Path.Combine(source, "downloads")));
        Assert.Contains("catalog exceeds its bounded size", failure.Message, StringComparison.Ordinal);
        using (FileStream original = File.OpenRead(path))
            Assert.Equal(hash, SHA256.HashData(original));
        Assert.False(Directory.Exists(source + ".1.2.0"));
        Assert.Empty(Directory.EnumerateDirectories(root.Path, "*.pending-*"));
    }

    private static void WriteSizedCatalog(string path, int length, string header, string item,
        string beforePadding, string footer, char pad)
    {
        using StreamWriter file = new(path, append: false, new UTF8Encoding(false), bufferSize: 64 * 1024);
        int remaining = length - Encoding.UTF8.GetByteCount(header + beforePadding + footer);
        int itemBytes = Encoding.UTF8.GetByteCount(item);
        file.Write(header);
        while (remaining >= itemBytes)
        {
            file.Write(item);
            remaining -= itemBytes;
        }
        file.Write(beforePadding);
        file.Write(new string(pad, remaining));
        file.Write(footer);
    }
}
