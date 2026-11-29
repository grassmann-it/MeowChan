using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Boards.FourChan;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Updates;
using MeowChan.FolderSources;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Tags;
using MeowChan.Tests.Shared;
using Xunit.Abstractions;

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
    public void TagQueueAndItsBackupPointAtCopiedMediaInEachGeneration()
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
        AssertRelocated(working);
        string backup = Assert.IsType<string>(ProfileUpgrade.SnapshotFor(working.ProfileDirectory));
        Directory.Move(media, Path.Combine(root.Path, "detached-originals"));
        string restored = Path.Combine(root.Path, "restored");
        ProfileSnapshot.Read(backup).Restore(backup, restored);
        using ProfileLease restoredLease = ProfileLease.Acquire(restored);
        AssertRelocated(restoredLease);
        Assert.Equal(originalQueue, File.ReadAllText(Path.Combine(source, TagQueueStore.FileName)));
        Assert.Equal(originalBackup, File.ReadAllText(Path.Combine(source, TagQueueStore.FileName + ".bak")));
        Assert.Equal(originalQueue, File.ReadAllText(Path.Combine(backup, ProfileSnapshot.DataName, TagQueueStore.FileName)));

        void AssertRelocated(ProfileLease lease)
        {
            string directory = lease.ProfileDirectory;
            var entry = Assert.Single(new TagQueueStore(directory, lease).Read().Items);
            Assert.Equal(item with { Directory = entry.Directory }, entry);
            Assert.StartsWith(directory + Path.DirectorySeparatorChar, entry.Directory, StringComparison.Ordinal);
            Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(entry.Directory, name)));
            var document = JsonNode.Parse(File.ReadAllText(Path.Combine(directory, TagQueueStore.FileName + ".bak")));
            Assert.Equal(entry.Directory, (string?)document!["Items"]![0]!["Directory"]);
        }
    }

    [Fact]
    public void RelativeDownloadsAreCapturedFromTheWorkingDirectoryAndRestoredAfterItChanges()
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
            File.WriteAllText(Path.Combine(downloads, "marker.txt"), name);
        }

        string originalDirectory = Environment.CurrentDirectory;
        try
        {
            Environment.CurrentDirectory = root.Path;
            using ProfileLease lease = ProfileUpgrade.Open(source, Path.Combine(source, "defaults"));
            string backup = Assert.IsType<string>(ProfileUpgrade.SnapshotFor(lease.ProfileDirectory));
            ProfileSnapshot snapshot = ProfileSnapshot.Read(backup);
            foreach (var (name, relative) in settings)
            {
                string downloads = Path.GetFullPath(relative, root.Path);
                Assert.Equal(downloads, snapshot.SettingsDownloadRoots![name]);
                Assert.Equal(relative, snapshot.SettingsDownloadValues![name]!.GetValue<string>());
                ProfileExternalMedia media = Assert.Single(snapshot.ManagedMedia!, entry => entry.Root == downloads);
                Assert.Contains(media.Files, file => file.Name == "marker.txt");
                Directory.Move(downloads, Path.Combine(root.Path, "detached-" + Path.GetFileName(relative)));
            }
            Environment.CurrentDirectory = restoreDirectory;
            snapshot.Restore(backup, restored);

            foreach (var (name, relative) in settings)
            {
                foreach (string copy in new[] { lease.ProfileDirectory, restored })
                {
                    string downloads = ReadDownloadPath(copy, name);
                    Assert.StartsWith(copy + Path.DirectorySeparatorChar, downloads, StringComparison.Ordinal);
                    Assert.Equal(name, File.ReadAllText(Path.Combine(downloads, "marker.txt")));
                }
                Assert.Equal(relative, ReadDownloadPath(Path.Combine(backup, ProfileSnapshot.DataName), name));
            }
        }
        finally { Environment.CurrentDirectory = originalDirectory; }

        static string ReadDownloadPath(string directory, string name) =>
            JsonNode.Parse(File.ReadAllText(Path.Combine(directory, name)))!["DownloadPath"]!.GetValue<string>();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BackupRequestNamedMediaIsCapturedAndRestoresFromTheBaseInventory(bool baseSnapshot)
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
            AssertMedia(working.ProfileDirectory);
            // Like the base, the upgrade keeps the stray control-named file with its bytes.
            Assert.Equal(sidecar, File.ReadAllBytes(Path.Combine(working.ProfileDirectory, control)));
        }

        ProfileSnapshot snapshot = ProfileSnapshot.Read(backup);
        snapshot.VerifyData(backup);
        snapshot.VerifyExternalMedia(backup);
        ProfileExternalMedia media = Assert.Single(snapshot.ManagedMedia!);
        Assert.Equal(control, Assert.Single(media.Directories!));
        Assert.Contains(media.Files, file => file.Name == imageName);
        string restored = Path.Combine(root.Path, "restored");
        snapshot.Restore(backup, restored);
        AssertMedia(restored);
        Assert.Equal(sidecar, File.ReadAllBytes(Path.Combine(restored, control)));
        Assert.Equal(image, File.ReadAllBytes(Path.Combine(downloads, imageName)));

        void WriteMedia(string directory)
        {
            Directory.CreateDirectory(Path.Combine(directory, control));
            File.WriteAllBytes(Path.Combine(directory, imageName), image);
            File.WriteAllBytes(Path.Combine(directory, stagedControl), sidecar);
        }

        void AssertMedia(string profile)
        {
            string ownedDownloads = JsonNode.Parse(File.ReadAllText(Path.Combine(profile, "settings.json")))!["DownloadPath"]!.GetValue<string>();
            Assert.StartsWith(profile + Path.DirectorySeparatorChar, ownedDownloads, StringComparison.Ordinal);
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

    [Fact]
    public void SingleFileSelectionsCheckContainmentAndOnlyMapSelectedFilePaths()
    {
        using TempDirectory root = new();
        string source = CreateSource(root.Path);
        string selected = Directory.CreateDirectory(Path.Combine(root.Path, "selected")).FullName;
        string captured = Path.Combine(selected, "captured.png");
        string defaults = Path.Combine(source, "downloads");

        foreach (string parent in new[] { root.Path, Path.GetPathRoot(source)! })
        {
            WriteBooruPath(source, Path.Combine(parent, "planned.png"));
            var error = Assert.Throws<InvalidDataException>(() => ProfileUpgrade.Open(source, defaults));
            Assert.Contains("contains the source profile or is a filesystem root", error.Message, StringComparison.Ordinal);
        }

        File.WriteAllText(captured, "captured original");
        WriteBooruPath(source, captured);
        using ProfileLease lease = ProfileUpgrade.Open(source, defaults);
        string backup = Assert.IsType<string>(ProfileUpgrade.SnapshotFor(lease.ProfileDirectory));
        ProfileSnapshot snapshot = ProfileSnapshot.Read(backup);
        string mapped = JsonNode.Parse(File.ReadAllText(Path.Combine(lease.ProfileDirectory, BooruCatalogStore.FileName)))!
            ["posts"]![0]!["localPath"]!.GetValue<string>();
        Assert.Equal("captured original", File.ReadAllText(mapped));

        string[] uncaptured = ["other.png", Path.Combine("child", "captured.png"), "."];
        for (int index = 0; index < uncaptured.Length; index++)
        {
            string staged = Path.Combine(root.Path, $"staged-{index}");
            snapshot.RestoreData(backup, staged, default);
            WriteBooruPath(staged, Path.GetFullPath(uncaptured[index], selected));
            var error = Assert.Throws<InvalidDataException>(() => ProfileMediaRelocation.Apply(snapshot, backup, staged, staged, default));
            Assert.Contains("was not captured for relocation", error.Message, StringComparison.Ordinal);
        }

        static void WriteBooruPath(string directory, string path) =>
            File.WriteAllText(Path.Combine(directory, BooruCatalogStore.FileName), JsonSerializer.Serialize(new
            {
                version = 1, posts = new[] { new { localPath = path } }
            }));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MediaDocumentsWithBomAreRelocatedAndInspectedOnlyForUtf8(bool utf8)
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
        foreach (var (name, collection, field, _) in documents)
        {
            byte[] before = File.ReadAllBytes(Path.Combine(source, name));
            Assert.Equal(before, File.ReadAllBytes(Path.Combine(backup, ProfileSnapshot.DataName, name)));
            foreach (string copy in new[] { lease.ProfileDirectory, restored })
            {
                string path = Path.Combine(copy, name);
                if (utf8)
                {
                    Assert.Equal(1, snapshot.Profile.Parts[name].Version);
                    string mapped = JsonNode.Parse(File.ReadAllText(path))![collection]![0]![field]!.GetValue<string>();
                    Assert.StartsWith(copy + Path.DirectorySeparatorChar, mapped, StringComparison.Ordinal);
                    Assert.Equal("original media", File.ReadAllText(field == "Directory" ? Path.Combine(mapped, filename) : mapped));
                }
                else
                {
                    Assert.DoesNotContain(name, snapshot.Profile.Parts.Keys);
                    Assert.Equal(before, File.ReadAllBytes(path));
                }
            }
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
        string downloads = Directory.CreateDirectory(Path.Combine(source, "downloads")).FullName;
        const string name = "scan:01\\negative.png";
        byte[] bytes = BooruUiFixtures.Png(7);
        File.WriteAllBytes(Path.Combine(downloads, name), bytes);

        using ProfileLease lease = ProfileUpgrade.Open(source, root.Path);
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(lease.ProfileDirectory, "downloads", name)));
        string backup = Assert.IsType<string>(ProfileUpgrade.SnapshotFor(lease.ProfileDirectory));
        string restored = Path.Combine(root.Path, "restored");
        ProfileSnapshot.Read(backup).Restore(backup, restored);
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(restored, "downloads", name)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ResumedWatchUsesItsOwnCopiedDownloadTree(bool utf16Session)
    {
        using TempDirectory root = new();
        string source = CreateSource(root.Path);
        string current = Directory.CreateDirectory(Path.Combine(root.Path, "current-downloads")).FullName;
        string previous = Directory.CreateDirectory(Path.Combine(root.Path, "previous-downloads")).FullName;
        const string thread = "https://boards.4chan.org/g/thread/123";
        await File.WriteAllTextAsync(Path.Combine(current, "current.txt"), "current marker");
        await File.WriteAllTextAsync(Path.Combine(previous, "previous.txt"), "previous marker");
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

        byte[] bytes = BooruUiFixtures.Png(6);
        using WatchTransport transport = new(bytes);
        using HttpClient client = new(transport, disposeHandler: false);
        await using DesktopSessionHost host = new(source, providers: [new FourChanImageBoard(client)], admitProfileUpgrade: true);
        string directory = await StartAndWaitForDownload(host);
        Assert.StartsWith(host.ProfileDirectory + Path.DirectorySeparatorChar, directory, StringComparison.Ordinal);
        Assert.NotEqual(host.Config.DownloadPath, directory);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(directory, "777.png")));
        Assert.Equal("current marker", await File.ReadAllTextAsync(Path.Combine(host.Config.DownloadPath, "current.txt")));
        Assert.Equal("previous marker", await File.ReadAllTextAsync(Assert.Single(
            Directory.EnumerateFiles(host.ProfileDirectory, "previous.txt", SearchOption.AllDirectories))));
        await host.StopAsync();
        Assert.Equal("current marker", await File.ReadAllTextAsync(Path.Combine(current, "current.txt")));
        Assert.Equal("previous marker", await File.ReadAllTextAsync(Path.Combine(previous, "previous.txt")));
        Assert.Equal(Path.Combine(current, "current.txt"), Assert.Single(Directory.EnumerateFileSystemEntries(current)));
        Assert.Equal(Path.Combine(previous, "previous.txt"), Assert.Single(Directory.EnumerateFileSystemEntries(previous)));
    }

    [UnixLinksFact]
    public async Task ResumedWatchWritesOnlyToTheWorkingCopyOfTheLinkedDownloadRoot()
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
        Assert.Equal(Path.Combine(physical, "original.png"), Assert.Single(Directory.EnumerateFileSystemEntries(physical)));
        Directory.Move(physical, Path.Combine(root.Path, "detached"));
        string restored = Path.Combine(root.Path, "restored");
        ProfileSnapshot.Read(backup).Restore(backup, restored);
        string restoredDownloads = JsonNode.Parse(File.ReadAllText(Path.Combine(restored, "settings.json")))!
            ["DownloadPath"]!.GetValue<string>();
        Assert.Equal("original", await File.ReadAllTextAsync(Path.Combine(restoredDownloads, "original.png")));
        Assert.Empty(Directory.EnumerateFiles(restoredDownloads, "777.png", SearchOption.AllDirectories));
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
        Assert.True(App.NeedsProfileCopyWindow(source));
        using (ProfileLease lease = ProfileUpgrade.Open(source, root.Path))
        {
            Assert.Equal("fr", Config.ReadStartupLanguage(ProfileUpgrade.WorkingDirectoryFor(source)));
            Assert.True(App.NeedsProfileCopyWindow(source));
            Assert.True(App.NeedsProfileCopyWindow(lease.ProfileDirectory));
            ProfileUpgrade.Complete(lease, []);
            Assert.False(App.NeedsProfileCopyWindow(lease.ProfileDirectory));
        }
        Assert.True(ProfileUpgrade.HasPublishedGeneration(source));
        Assert.False(App.NeedsProfileCopyWindow(source));
        Assert.Equal("MeowChan", ProfileRegistry.NormalizeName(null, source));
    }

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
        Assert.False(App.NeedsProfileCopyWindow(profile));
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
        Assert.False(App.NeedsProfileCopyWindow(source));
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
    [InlineData("settings.json", false)]
    [InlineData("settings.json.bak", false)]
    [InlineData("settings.json", true)]
    [InlineData("settings.json.bak", true)]
    public void DownloadPathChangedBetweenInventoryAndCopyPreventsPublication(string settingsName, bool restore)
    {
        using TempDirectory root = new();
        string source = CreateSource(root.Path);
        string original = Directory.CreateDirectory(Path.Combine(root.Path, "A")).FullName;
        string changed = Directory.CreateDirectory(Path.Combine(root.Path, "B")).FullName;
        string media = Path.Combine(changed, "marker.txt");
        File.WriteAllText(media, "original media");
        string settings = Path.Combine(source, settingsName);
        File.WriteAllText(settings, JsonSerializer.Serialize(new { DownloadPath = original }));
        string changedSettings = JsonSerializer.Serialize(new { DownloadPath = changed });
        string restored = Path.Combine(root.Path, "restored");

        if (restore)
        {
            string backup = Directory.CreateDirectory(Path.Combine(root.Path, "snapshot", ProfileUpgrade.SnapshotDirectoryName)).FullName;
            using ProfileLease lease = ProfileLease.Acquire(source);
            var manifest = ProfileManifest.New(Guid.NewGuid(), ProfileManifest.Preparing, new(), []);
            ProfileSnapshot.CaptureUpgrade(lease, backup, manifest, root.Path, ChangeDownloadPath, default).Write(backup);
            Assert.Equal(changedSettings, File.ReadAllText(Path.Combine(backup, ProfileSnapshot.DataName, settingsName)));
            Assert.Throws<InvalidDataException>(() => ProfileSnapshot.Read(backup).Restore(backup, restored));
        }
        else
        {
            Assert.Throws<InvalidDataException>(() =>
            {
                using ProfileLease lease = ProfileUpgrade.Open(source, root.Path, availableBytes: ChangeDownloadPath);
            });
        }

        Assert.False(Directory.Exists(source + ".1.2.0"));
        Assert.False(Directory.Exists(restored));
        Assert.Empty(Directory.EnumerateDirectories(root.Path, "*.pending-*"));
        Assert.Equal(changedSettings, File.ReadAllText(settings));
        Assert.Equal("original media", File.ReadAllText(media));

        long ChangeDownloadPath(string _)
        {
            File.WriteAllText(settings, changedSettings);
            return long.MaxValue;
        }
    }

    [Fact]
    public void CombinedSpaceIsCheckedBeforeCopyingTheFirstFile()
    {
        using TempDirectory root = new();
        string source = CreateSource(root.Path);
        string current = Directory.CreateDirectory(Path.Combine(root.Path, "current")).FullName;
        string previous = Directory.CreateDirectory(Path.Combine(root.Path, "previous")).FullName;
        File.WriteAllBytes(Path.Combine(current, "first"), new byte[1024 * 1024]);
        File.WriteAllBytes(Path.Combine(previous, "second"), new byte[1024 * 1024]);
        new Config { DownloadPath = current }.SaveConfig(source);
        File.WriteAllText(Path.Combine(source, "saved_urls.json"), JsonSerializer.Serialize(new SessionSnapshot
        {
            DownloadDirectories = new() { ["https://boards.4chan.org/g/thread/123"] = previous }
        }));
        bool copied = false;
        ProfileCopySpaceException error = Assert.Throws<ProfileCopySpaceException>(() => ProfileUpgrade.Open(source, root.Path,
            availableBytes: _ => 3 * 1024 * 1024, progress: (_, bytes) => copied |= bytes > 0));
        Assert.True(error.RequiredBytes >= 4 * 1024 * 1024);
        Assert.Equal(3 * 1024 * 1024, error.AvailableBytes);
        Assert.False(copied);
        Assert.False(Directory.Exists(source + ".1.2.0"));
    }

    [Fact]
    public void CancellationInsideOneLargeFileCleansUpThePartialCopy()
    {
        using TempDirectory root = new();
        string source = CreateSource(root.Path);
        const int length = 4 * 1024 * 1024;
        File.WriteAllBytes(Path.Combine(source, "large.bin"), new byte[length]);
        using CancellationTokenSource cancellation = new();
        Assert.Throws<OperationCanceledException>(() => ProfileUpgrade.Open(source, root.Path,
            progress: (path, bytes) =>
            {
                if (Path.GetFileName(path) == "large.bin" && bytes is > 0 and < length) cancellation.Cancel();
            }, token: cancellation.Token));
        Assert.False(Directory.Exists(source + ".1.2.0"));
        Assert.Empty(Directory.EnumerateDirectories(root.Path, "*.pending-*"));
    }

    [Legacy113WriterFact]
    public async Task AbsentLinkedOriginalStopsUpgradeUntilTheDriveReturns()
    {
        using TempDirectory root = new();
        string source = Path.Combine(root.Path, "legacy");
        string drive = Directory.CreateDirectory(Path.Combine(root.Path, "drive")).FullName;
        string offline = Path.Combine(root.Path, "offline");
        File.WriteAllText(Path.Combine(drive, "original.png"), "original");
        using Legacy113ProfileWriter writer = new();
        await writer.WriteAsync(source, drive, "original.png");
        Directory.Move(drive, offline);
        Assert.Throws<InvalidDataException>(() => ProfileUpgrade.Open(source, root.Path));
        Assert.False(Directory.Exists(source + ".1.2.0"));
        Assert.False(Directory.Exists(drive));
        Directory.Move(offline, drive);
        using ProfileLease working = ProfileUpgrade.Open(source, root.Path);
        Assert.Equal("original", File.ReadAllText(Assert.Single(Directory.GetFiles(
            working.ProfileDirectory, "original.png", SearchOption.AllDirectories))));
    }

    [Legacy113WriterFact]
    public async Task SingleLinkedFileCopiesOnlyItsOriginalAndManifestIntoBothCopies()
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
        foreach (string copy in new[] { backup, working.ProfileDirectory, restored })
        {
            string original = Assert.Single(Directory.GetFiles(copy, "original.png", SearchOption.AllDirectories));
            Assert.Equal("kept", File.ReadAllText(original));
            Assert.Equal("{}", File.ReadAllText(Path.Combine(Path.GetDirectoryName(original)!, ".meowchan-manifest.json")));
            Assert.Empty(Directory.GetFiles(copy, "unrelated*", SearchOption.AllDirectories));
        }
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
    public async Task ReleasedWriterCanEditAndReopenTheRestoredGenerationAfterUpgradeUse()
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

        string tags = JsonSerializer.Serialize(new { Version = 1, Revision = 1,
            Tags = new[] { new { Id = Guid.NewGuid(), Name = downloads } }, Threads = Array.Empty<object>(), Media = Array.Empty<object>() });
        await File.WriteAllTextAsync(Path.Combine(source, PrivateTagStore.FileName), tags);

        string working;
        string workingOriginal;
        await using (DesktopSessionHost host = new(source, providers: [], admitProfileUpgrade: true))
        {
            await host.StartAsync();
            Assert.Equal(DesktopSessionState.Ready, host.State);
            Assert.Equal(mediaLinks.Length, host.UpgradeMediaLinksSkipped);
            working = host.ProfileDirectory;
            Assert.NotEqual(source, working);
            Assert.NotEqual(downloads, host.Config.DownloadPath);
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
            Assert.NotEqual(Path.Combine(downloads, originalName), previous.LocalPath);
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
        Assert.Equal(1, snapshot.Profile.Parts[BooruSearchTabStore.FileName].Version);
        Assert.Contains(downloads, snapshot.Profile.ExternalMediaRoots);
        var media = Assert.Single(Assert.IsType<ProfileExternalMedia[]>(snapshot.ManagedMedia));
        Assert.Equal(downloads, media.Root);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(original)), Assert.Single(media.Files).Sha256);
        Assert.Equal(mediaLinks, snapshot.ExcludedMediaLinks ?? []);
        Assert.All(mediaLinks, link => Assert.NotNull(new FileInfo(link).LinkTarget));
        string detached = Path.Combine(root.Path, "detached-downloads");
        Directory.Move(downloads, detached);
        snapshot.Restore(backup, restored);
        string restoredOriginal = Assert.Single(Directory.EnumerateFiles(restored, originalName, SearchOption.AllDirectories));
        string restoredDownloads = Path.GetDirectoryName(restoredOriginal)!;
        foreach (ProfileSnapshotFile file in snapshot.Files)
        {
            string destination = Path.Combine(restored, file.Name);
            string sourceFile = Path.Combine(source, file.Name);
            byte[] restoredBytes = await File.ReadAllBytesAsync(destination);
            string primary = file.Name.EndsWith(".bak", StringComparison.Ordinal) ? file.Name[..^4] : file.Name;
            if (primary is "settings.json" or "saved_urls.json" or "booru-catalog.json")
            {
                JsonObject expected = JsonNode.Parse(await File.ReadAllTextAsync(sourceFile))!.AsObject();
                bool rebound = false;
                void Rebind(JsonObject row, string field, string from, string to)
                {
                    if ((string?)row[field] != from) return;
                    row[field] = to;
                    rebound = true;
                }
                if (primary == "settings.json") Rebind(expected, "DownloadPath", downloads, restoredDownloads);
                if (expected["DownloadDirectories"] is JsonObject assignments)
                    foreach (string url in assignments.Select(pair => pair.Key).ToArray())
                        Rebind(assignments, url, downloads, restoredDownloads);
                if (expected["posts"] is JsonArray posts)
                    foreach (JsonObject post in posts.OfType<JsonObject>())
                        Rebind(post, "localPath", Path.Combine(downloads, originalName), restoredOriginal);
                Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(restoredBytes)), file.Name);
                if (!rebound) Assert.Equal(file.Sha256, Convert.ToHexString(SHA256.HashData(restoredBytes)));
            }
            else Assert.Equal(file.Sha256, Convert.ToHexString(SHA256.HashData(restoredBytes)));
            Assert.Equal(file.Sha256, Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(backup, ProfileSnapshot.DataName, file.Name)))));
            Assert.Equal(file.Sha256, Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(source, file.Name)))));
        }
        Assert.Equal(original, await File.ReadAllBytesAsync(Path.Combine(detached, originalName)));
        Assert.Equal(original, await File.ReadAllBytesAsync(outsideMedia));
        Assert.All(mediaLinks, link => Assert.NotNull(new FileInfo(Path.Combine(detached, Path.GetFileName(link))).LinkTarget));
        Assert.Equal(SHA256.HashData(original), SHA256.HashData(await File.ReadAllBytesAsync(restoredOriginal)));
        string workingCatalog = Path.Combine(working, BooruCatalogStore.FileName);
        string sourceCatalog = Path.Combine(source, BooruCatalogStore.FileName);
        string restoredCatalog = Path.Combine(restored, BooruCatalogStore.FileName);
        string beforeReturn = FileHash(workingCatalog);
        string legacyHash = FileHash(sourceCatalog);
        string beforeEdit = FileHash(restoredCatalog);
        using (Legacy113ProfileWriter returning = new())
            returning.CheckAndEdit(restored, restoredDownloads, originalName, edit: true);
        using (Legacy113ProfileWriter returning = new())
            returning.CheckAndEdit(restored, restoredDownloads, originalName, edit: false);
        Assert.NotEqual(beforeEdit, FileHash(restoredCatalog));
        Assert.Equal(legacyHash, FileHash(sourceCatalog));
        Assert.Equal(beforeReturn, FileHash(workingCatalog));
        Assert.Equal(original, await File.ReadAllBytesAsync(restoredOriginal));
        Assert.Equal(original, await File.ReadAllBytesAsync(Path.Combine(detached, originalName)));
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
    public async Task ReleasedWriterReturnsWithProfileAndExternalTreesDetached()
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
        string workingExternal = Assert.Single(Directory.EnumerateFiles(working, name, SearchOption.AllDirectories),
            path => Path.GetDirectoryName(path) != Path.Combine(working, "downloads"));
        await File.WriteAllBytesAsync(workingExternal, BooruUiFixtures.Png(9));
        Directory.Move(source, Path.Combine(root.Path, "detached-profile"));
        Directory.Move(previous, Path.Combine(root.Path, "detached-media"));
        string backup = Assert.IsType<string>(ProfileUpgrade.SnapshotFor(working));
        string restored = Path.Combine(root.Path, "restored");
        ProfileSnapshot.Read(backup).Restore(backup, restored);

        string restoredDownloads = Path.Combine(restored, "downloads");
        string restoredExternal = Assert.Single(Directory.EnumerateFiles(restored, name, SearchOption.AllDirectories),
            path => Path.GetDirectoryName(path) != restoredDownloads);
        Assert.Equal(internalBytes, await File.ReadAllBytesAsync(Path.Combine(restoredDownloads, name)));
        Assert.Equal(externalBytes, await File.ReadAllBytesAsync(restoredExternal));
        historical.CheckAndEdit(restored, restoredDownloads, name, edit: true, previous: Path.GetDirectoryName(restoredExternal));
        historical.CheckAndEdit(restored, restoredDownloads, name, edit: false, previous: Path.GetDirectoryName(restoredExternal));
        Assert.False(Directory.Exists(source));
        Assert.False(Directory.Exists(previous));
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
        WriteSizedCatalog(path, 119 * MiB, start, post, "", end, ' ');

        long bytesBefore = GC.GetAllocatedBytesForCurrentThread();
        long started = Stopwatch.GetTimestamp();
        var formats = ProfileManifest.Inspect(root.Path);
        TimeSpan elapsed = Stopwatch.GetElapsedTime(started);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - bytesBefore;

        output.WriteLine("119 MiB: {0:F1} ms, {1} bytes allocated", elapsed.TotalMilliseconds, allocated);
        Assert.Equal(2, formats[BooruCatalogStore.FileName].Version);
        Assert.True(elapsed <= TimeSpan.FromSeconds(1.2), $"119 MiB scan took {elapsed.TotalMilliseconds:F1} ms.");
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
    [InlineData(false)]
    [InlineData(true)]
    public void AnOversizedOriginalOrRelocatedBackupNeverPublishesTheUpgrade(bool afterRelocation)
    {
        using TempDirectory root = new();
        string source = Directory.CreateDirectory(Path.Combine(root.Path, "legacy")).FullName;
        string name = afterRelocation ? BooruCatalogStore.FileName + ".bak" : BooruCatalogStore.FileName;
        string path = Path.Combine(source, name);
        if (afterRelocation)
        {
            string oldPath = JsonSerializer.Serialize(Path.Combine(source, "downloads", "original.png"));
            string header = "{\n  \"schemaVersion\": 1,\n  \"posts\": [\n    {\n      \"localPath\": "
                + oldPath + "\n    }\n  ],\n  \"watchers\": [],\n  \"padding\": [\n";
            string item = "    \"" + new string('x', 8192) + "\",\n";
            WriteSizedCatalog(path, MaximumBytes - 1, header, item, "    \"", "\"\n  ]\n}", 'x');
        }
        else
        {
            using FileStream file = File.Create(path);
            file.SetLength(MaximumBytes + 1L);
        }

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
