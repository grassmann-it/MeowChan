using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Downloader;
using MeowChan.Favorites;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

[Collection("Booru exact navigation")]
public sealed class FavoriteOriginalContentBoundaryTests
{
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    [InlineData(false, true, false, true)]
    [InlineData(false, true, false, true, true)]
    public async Task ExportRechecksTheLiveContentBoundaryAtPublication(bool changeCatalog, bool duringCopy, bool existingTarget,
        bool blacklist = false, bool withSidecar = false)
    {
        using TempDirectory fixture = new();
        string profile = Directory.CreateDirectory(Path.Combine(fixture.Path, "profile")).FullName;
        string destination = Directory.CreateDirectory(Path.Combine(fixture.Path, "export")).FullName;
        string foreign = Path.Combine(destination, "foreign.txt");
        await File.WriteAllTextAsync(foreign, "keep");
        new Config
        {
            DownloadPath = Path.Combine(profile, "media"), FirstRunSetupVersion = 1, AutomaticUpdateChecks = false
        }.SaveConfig(profile);
        string rulesPath = Path.Combine(profile, BooruContentProfileStore.FileName);
        WriteCeiling(changeCatalog ? "general" : "explicit", 1);

        await using DesktopSessionHost session = new(profile, []);
        await session.StartAsync();
        Assert.Equal(DesktopSessionState.Ready, session.State);
        BooruCatalogStore catalog = Assert.IsType<BooruCatalogStore>(session.LocalMediaCatalog);
        DateTimeOffset initial = DateTimeOffset.UnixEpoch;
        catalog.UpsertPost(Claim("41", BooruPostClaimRating.General), initial);
        catalog.UpsertPost(Claim("42", changeCatalog ? BooruPostClaimRating.General : BooruPostClaimRating.Explicit), initial);

        FavoriteExportAsset allowed = MakeOriginal(profile, "41", [1, 2, 3]);
        FavoriteExportAsset laterBlocked = MakeOriginal(profile, "42", [4, 5, 6]);
        Assert.True(session.AllowsMediaSidecar(allowed.Key.Thread));
        Assert.True(session.AllowsMediaSidecar(laterBlocked.Key.Thread));
        OriginalExportSidecarOptions? sidecar = withSidecar ? new() : null;

        string? existingPath = null;
        if (existingTarget)
        {
            FavoriteExportResult initialExport = await FavoriteOriginalExporter.ExportAsync([laterBlocked], destination,
                filenameTemplate: null, sidecar: sidecar, cancellationToken: default, publishWithContentCheck: session.PublishFavoriteOriginal,
                contentStagingDirectory: profile);
            FavoriteExportItem copied = Assert.Single(initialExport.Items);
            Assert.Equal(FavoriteExportStatus.Copied, copied.Status);
            existingPath = Assert.IsType<string>(copied.Path);
        }

        bool revoked = false, wrappedBlockedOutput = false, inspectedAbortedDestination = false;
        void Revoke()
        {
            if (changeCatalog) catalog.UpsertPost(Claim("42", BooruPostClaimRating.Explicit), initial.AddMinutes(1));
            else if (blacklist) WriteCeiling("explicit", 2, "blocked_tag");
            else WriteCeiling("general", 2);
            Assert.False(session.AllowsMediaSidecar(laterBlocked.Key.Thread));
            revoked = true;
        }

        // At this point the export input is frozen, as it is when the dialog opens.
        if (!duringCopy) Revoke();
        FavoriteOriginalExporter.Hooks hooks = new()
        {
            WrapOutput = (asset, output) =>
            {
                if (asset.Key == laterBlocked.Key)
                {
                    wrappedBlockedOutput = true;
                    Assert.True(duringCopy, "An original already outside the boundary must never reach staging.");
                    Assert.True(session.AllowsMediaSidecar(asset.Key.Thread));
                    Assert.True(File.Exists(Assert.IsType<FileStream>(output).Name));
                    Revoke();
                }
                return output;
            },
            AfterStagingFlushed = (asset, temporary) =>
            {
                if (asset.Key != laterBlocked.Key) return;
                Assert.True(revoked);
                Assert.Equal(new byte[] { 4, 5, 6 }, File.ReadAllBytes(temporary));
                // Crash image: inspect the actual destination after durable plaintext staging,
                // with the writer stopped here, before any recheck, unwind, cleanup or restart.
                string[] files = Directory.GetFiles(destination, "*", SearchOption.AllDirectories);
                Assert.DoesNotContain(temporary, files);
                Assert.DoesNotContain(files.Where(path => path != existingPath),
                    path => File.ReadAllBytes(path).AsSpan().SequenceEqual(new byte[] { 4, 5, 6 }));
                Assert.Equal(profile, Path.GetDirectoryName(temporary));
                inspectedAbortedDestination = true;
            }
        };
        FavoriteExportResult result = await FavoriteOriginalExporter.ExportWithHooksAsync([allowed, laterBlocked],
            destination, hooks, filenameTemplate: null, sidecar: sidecar, publishWithContentCheck: session.PublishFavoriteOriginal,
            contentStagingDirectory: profile);

        Assert.True(revoked);
        Assert.Equal(duringCopy, wrappedBlockedOutput);
        Assert.Equal(duringCopy, inspectedAbortedDestination);
        Assert.Empty(Directory.GetFiles(profile, ".favorite-pending-*"));
        Assert.Collection(result.Items,
            item =>
            {
                Assert.Equal(FavoriteExportStatus.Copied, item.Status);
                Assert.Equal(allowed.Key, item.Key);
                Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(item.Path!));
            },
            item =>
            {
                Assert.Equal(FavoriteExportStatus.Failed, item.Status);
                Assert.Equal(laterBlocked.Key, item.Key);
                Assert.Null(item.Path);
                Assert.Equal("This medium is outside the current content boundary.", item.Error);
            });
        Assert.Equal("keep", await File.ReadAllTextAsync(foreign));
        List<string> expectedFiles = [foreign, result.Items[0].Path!];
        if (withSidecar) expectedFiles.Add(result.Items[0].Path! + ".json");
        if (existingPath != null)
        {
            Assert.Equal(new byte[] { 4, 5, 6 }, await File.ReadAllBytesAsync(existingPath));
            expectedFiles.Add(existingPath);
            if (withSidecar) expectedFiles.Add(existingPath + ".json");
        }
        Assert.Equal(expectedFiles.Order(StringComparer.Ordinal),
            Directory.GetFiles(destination, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal));

        void WriteCeiling(string maximum, long revision, string blacklistRule = "") => File.WriteAllText(rulesPath, JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            revision,
            settings = new { maximumRating = maximum, globalBlacklist = blacklistRule, sourceBlacklists = Array.Empty<string>() }
        }));
    }

    [Fact]
    public async Task StartupRemovesAbandonedProfileStagingOriginalAndSidecars()
    {
        using TempDirectory fixture = new();
        string profile = Directory.CreateDirectory(Path.Combine(fixture.Path, "profile")).FullName;
        new Config
        {
            DownloadPath = Path.Combine(profile, "media"), FirstRunSetupVersion = 1, AutomaticUpdateChecks = false
        }.SaveConfig(profile);
        string stem = Path.Combine(profile, ".favorite-pending-" + Guid.NewGuid().ToString("N"));
        string[] residues = [stem, stem + ".json", stem + ".xmp"];
        foreach (string path in residues) File.WriteAllBytes(path, [4, 5, 6]);
        string unrelated = stem + ".txt";
        File.WriteAllText(unrelated, "keep");
        string directory = Directory.CreateDirectory(Path.Combine(profile, ".favorite-pending-" + Guid.NewGuid().ToString("N"))).FullName;
        string nested = Path.Combine(directory, Path.GetFileName(stem));
        File.WriteAllText(nested, "keep inside directory");

        await using DesktopSessionHost session = new(profile, []);
        await session.StartAsync();
        Assert.Equal(DesktopSessionState.Ready, session.State);
        Assert.All(residues, path => Assert.False(File.Exists(path)));
        Assert.Equal("keep", File.ReadAllText(unrelated));
        Assert.Equal("keep inside directory", File.ReadAllText(nested));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task ForeignVolumeFallbackPublishesOnlyAfterJournaledCopy(bool withSidecar, bool crossVolume)
    {
        using TempDirectory fixture = new();
        string profile = Directory.CreateDirectory(Path.Combine(fixture.Path, "profile")).FullName;
        string destination = Path.Combine(fixture.Path, "export");
        byte[] bytes = [4, 5, 6];
        FavoriteExportAsset asset = MakeOriginal(profile, "42", bytes);
        List<string> pending = [];
        int attemptedRenames = 0;
        FavoriteOriginalExporter.Hooks hooks = new()
        {
            ExternalRenameError = (from, _) =>
            {
                Assert.Equal(profile, Path.GetDirectoryName(from));
                Assert.Empty(Directory.GetFiles(destination, "*", SearchOption.AllDirectories));
                attemptedRenames++;
                return crossVolume ? DifferentVolumeError : 5;
            },
            BeforeDestinationCopy = path =>
            {
                Assert.False(File.Exists(path));
                Assert.True(FavoriteOriginalExporter.IsProfileStagingFile(Path.GetFileName(path)));
                string journal = JournalPath(profile, path);
                using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(journal));
                Assert.Equal(path, document.RootElement.GetProperty("Path").GetString());
                pending.Add(path);
            },
            AfterDestinationFlushed = path =>
            {
                Assert.Contains(path, pending);
                Assert.True(File.Exists(JournalPath(profile, path)));
                if (OperatingSystem.IsWindows()) Assert.True(File.GetAttributes(path).HasFlag(FileAttributes.Hidden));
                Assert.All(Directory.GetFiles(destination, "*", SearchOption.AllDirectories),
                    file => Assert.Contains(file, pending));
            }
        };
        FavoriteExportResult result = await FavoriteOriginalExporter.ExportWithHooksAsync([asset], destination, hooks,
            filenameTemplate: null, sidecar: withSidecar ? new() : null,
            publishWithContentCheck: (_, publish) => publish?.Invoke(), contentStagingDirectory: profile);

        Assert.Equal(1, attemptedRenames);
        Assert.Equal(crossVolume ? (withSidecar ? 2 : 1) : 0, pending.Count);
        FavoriteExportItem item = Assert.Single(result.Items);
        Assert.Equal(crossVolume ? FavoriteExportStatus.Copied : FavoriteExportStatus.Failed, item.Status);
        string[] files = Directory.GetFiles(destination, "*", SearchOption.AllDirectories);
        if (crossVolume)
        {
            Assert.Equal(bytes, File.ReadAllBytes(item.Path!));
            Assert.Contains(item.Path!, files);
            if (withSidecar) Assert.Contains(item.Path + ".json", files);
            Assert.Equal(withSidecar ? 2 : 1, files.Length);
            Assert.All(files, file => Assert.False(File.GetAttributes(file).HasFlag(FileAttributes.Hidden)));
        }
        else Assert.Empty(files);
        Assert.Empty(Directory.GetFiles(profile, FavoriteExportPendingJournal.Prefix + "*"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ForeignVolumeCrashImageIsCleanedOnNextStartOrExport(bool startup)
    {
        using TempDirectory fixture = new();
        string profile = Directory.CreateDirectory(Path.Combine(fixture.Path, "profile")).FullName;
        string destination = Directory.CreateDirectory(Path.Combine(fixture.Path, "export")).FullName;
        new Config
        {
            DownloadPath = Path.Combine(profile, "media"), FirstRunSetupVersion = 1, AutomaticUpdateChecks = false
        }.SaveConfig(profile);
        FavoriteExportAsset asset = MakeOriginal(profile, "42", [4, 5, 6]);
        List<(string Path, byte[] Bytes, byte[] Marker)> crashImage = [];
        FavoriteOriginalExporter.Hooks hooks = new()
        {
            ExternalRenameError = (_, _) => DifferentVolumeError,
            AfterDestinationFlushed = path =>
            {
                string marker = JournalPath(profile, path);
                crashImage.Add((path, File.ReadAllBytes(path), File.ReadAllBytes(marker)));
                FavoriteExportPendingJournal.Recover(profile);
                Assert.True(File.Exists(path)); // Recovery must not delete another export's live pending files.
            }
        };
        FavoriteExportResult result = await FavoriteOriginalExporter.ExportWithHooksAsync([asset], destination, hooks,
            filenameTemplate: null, sidecar: new(), publishWithContentCheck: (_, publish) => publish?.Invoke(),
            contentStagingDirectory: profile);
        string published = Assert.IsType<string>(Assert.Single(result.Items).Path);
        Assert.Equal(2, crashImage.Count);

        // Restore the exact on-disk state observed before publication, without killing the test runner.
        foreach (var (path, bytes, marker) in crashImage)
        {
            Assert.False(File.Exists(path));
            File.WriteAllBytes(path, bytes);
            File.WriteAllBytes(JournalPath(profile, path), marker);
        }
        string unplugged = Path.Combine(fixture.Path, "unplugged");
        Directory.Move(destination, unplugged);
        FavoriteExportPendingJournal.Recover(profile);
        Assert.All(crashImage, entry => Assert.True(File.Exists(JournalPath(profile, entry.Path))));
        Directory.Move(unplugged, destination);

        if (startup)
        {
            await using DesktopSessionHost session = new(profile, []);
            await session.StartAsync();
            Assert.Equal(DesktopSessionState.Ready, session.State);
        }
        else
        {
            // An empty export must also recover markers, regardless of the new destination.
            await FavoriteOriginalExporter.ExportAsync([], Path.Combine(fixture.Path, "different-export"),
                filenameTemplate: null, sidecar: null, cancellationToken: default, contentStagingDirectory: profile);
        }

        Assert.Empty(Directory.GetFiles(profile, FavoriteExportPendingJournal.Prefix + "*"));
        Assert.All(crashImage, entry => Assert.False(File.Exists(entry.Path)));
        Assert.Equal(new byte[] { 4, 5, 6 }, File.ReadAllBytes(published));
        Assert.True(File.Exists(published + ".json"));
    }

    [Fact]
    public void VolumeRootDirectoryDoesNotGainADotSegment()
    {
        using TempDirectory fixture = new();
        // Use the fixture's drive root on Windows (e.g. E:\), and / on Unix.
        // This only resolves the root, never writes export data there.
        string root = Path.GetPathRoot(fixture.Path)!;
        Assert.Equal(root, FavoriteOriginalExporter.EnsureSafeDirectory(root));
    }

    [Fact]
    public void JournalCanonicalizesADotSegmentBeforeRegisteringTheDestination()
    {
        using TempDirectory fixture = new();
        string profile = Directory.CreateDirectory(Path.Combine(fixture.Path, "profile")).FullName;
        string mount = Directory.CreateDirectory(Path.Combine(fixture.Path, "mount")).FullName;
        string leaf = ".favorite-pending-" + Guid.NewGuid().ToString("N");
        string target = Path.Combine(mount, leaf);
        string marker = JournalPath(profile, target);
        using (var entry = new FavoriteExportPendingJournal.Entry(profile, Path.Combine(mount, ".", leaf), default))
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(marker));
            Assert.Equal(target, document.RootElement.GetProperty("Path").GetString());
            using FileStream output = entry.OpenWrite();
            output.WriteByte(42);
            output.Flush(flushToDisk: true);
        }
        Assert.False(File.Exists(target));
        Assert.False(File.Exists(marker));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RecoveryLeavesReplacementMountAndMarkerUntouched(bool replacementHasPending)
    {
        using TempDirectory fixture = new();
        string profile = Directory.CreateDirectory(Path.Combine(fixture.Path, "profile")).FullName;
        string mount = Directory.CreateDirectory(Path.Combine(fixture.Path, "mount")).FullName;
        string offline = Path.Combine(fixture.Path, "offline");
        string leaf = ".favorite-pending-" + Guid.NewGuid().ToString("N");
        string target = Path.Combine(mount, leaf);
        string marker = JournalPath(profile, target);
        byte[] crashMarker;
        using (var entry = new FavoriteExportPendingJournal.Entry(profile, target, default))
            crashMarker = File.ReadAllBytes(marker);
        File.WriteAllBytes(marker, crashMarker);
        File.WriteAllBytes(target, [4, 5, 6]);
        Directory.Move(mount, offline);
        Directory.CreateDirectory(mount);
        if (replacementHasPending) File.WriteAllBytes(target, [7, 8, 9]);

        FavoriteExportPendingJournal.Recover(profile);

        Assert.Equal(replacementHasPending, File.Exists(target));
        if (replacementHasPending) Assert.Equal(new byte[] { 7, 8, 9 }, File.ReadAllBytes(target));
        Assert.Equal(crashMarker, File.ReadAllBytes(marker));
        Assert.Equal(new byte[] { 4, 5, 6 }, File.ReadAllBytes(Path.Combine(offline, leaf)));

        Directory.Move(mount, Path.Combine(fixture.Path, "replacement"));
        Directory.Move(offline, mount);
        FavoriteExportPendingJournal.Recover(profile);
        Assert.False(File.Exists(target));
        Assert.False(File.Exists(marker));
    }

    [Theory]
    [InlineData("remounted", true)]
    [InlineData("different-volume", false)]
    [InlineData("legacy-remounted", false)]
    [InlineData("legacy-unchanged", true)]
    [InlineData("missing-directory-identity", false)]
    public void RecoveryRequiresTheSameVolumeToIgnoreAReassignedDeviceNumber(string scenario, bool removesPending)
    {
        bool remounted = scenario is "remounted" or "legacy-remounted";
        if (remounted && !ProfileDirectoryIdentity.UsesBootLocalDeviceNumber) return;
        using TempDirectory fixture = new();
        string profile = Directory.CreateDirectory(Path.Combine(fixture.Path, "profile")).FullName;
        string destination = Directory.CreateDirectory(Path.Combine(fixture.Path, "export")).FullName;
        string target = Path.Combine(destination, ".favorite-pending-" + Guid.NewGuid().ToString("N"));
        string marker = JournalPath(profile, target);
        string volume = Assert.IsType<string>(DownloadVolumeIdentity.Read(destination, requireExistingDirectory: true));
        JsonObject crashImage;
        using (var entry = new FavoriteExportPendingJournal.Entry(profile, target, default))
            crashImage = Assert.IsType<JsonObject>(JsonNode.Parse(File.ReadAllText(marker)));

        if (remounted)
        {
            // Simulate a reboot/replug by changing only the boot-local device number, not the inode/birth time.
            string identity = crashImage["DirectoryIdentity"]!.GetValue<string>();
            crashImage["DirectoryIdentity"] = (identity[0] == '0' ? "1" : "0") + identity[1..];
        }
        if (scenario == "different-volume") crashImage["VolumeIdentity"] = volume + ":other";
        if (scenario == "missing-directory-identity") crashImage.Remove("DirectoryIdentity");
        if (scenario.StartsWith("legacy-", StringComparison.Ordinal)) crashImage.Remove("VolumeIdentity");
        File.WriteAllText(marker, crashImage.ToJsonString());
        File.WriteAllBytes(target, [4, 5, 6]);

        FavoriteExportPendingJournal.Recover(profile);

        Assert.Equal(!removesPending, File.Exists(target));
        Assert.Equal(!removesPending, File.Exists(marker));
        if (scenario == "remounted") Assert.Equal(volume, crashImage["VolumeIdentity"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("completed", false)]
    [InlineData("cancelled", false)]
    [InlineData("preflight-failed", true)]
    public void OriginalExportOnlyRestoresBrowseAndStartAfterRetryablePreparationFailure(string scenario, bool canEdit) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory fixture = new();
            string destination = Directory.CreateDirectory(Path.Combine(fixture.Path, "export")).FullName;
            FavoriteExportAsset asset = MakeOriginal(fixture.Path, "42", [4, 5, 6]);
            TaskCompletionSource preparing = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
            string? openedFolder = null;
            ArchivePage page = new()
            {
                LastExportDirectoryPreference = destination,
                OpenExportFolder = path => { openedFolder = path; return Task.CompletedTask; },
                ReadSidecarExportRatings = () =>
                {
                    if (scenario != "cancelled") throw new IOException("Preparation failed.");
                    preparing.TrySetResult();
                    resume.Task.GetAwaiter().GetResult();
                    throw new OperationCanceledException();
                }
            };
            // The origin provides a top-level without needing the archive page to be activated.
            Button origin = new();
            Window owner = new() { Content = origin };
            owner.Show();
            Task shown = page.OpenOriginalExportAsync([asset], origin);
            Window dialog = Assert.Single(owner.OwnedWindows);
            try
            {
                dialog.UpdateLayout();
                Button browse = Find<Button>("OriginalExportBrowse"), start = Find<Button>("OriginalExportStart");
                Button close = Find<Button>("OriginalExportClose");
                CheckBox xmp = Option<CheckBox>("OriginalExportDigiKamXmp");
                if (scenario != "completed")
                {
                    xmp.IsChecked = true;
                    Option<CheckBox>("OriginalExportRating").IsChecked = true;
                    Option<SettingsNumberInput>("OriginalExportSidecarPairLimit").Value = 42;
                }
                Assert.True(browse.IsEnabled);
                Assert.True(start.IsEnabled);
                Click(start);
                if (scenario == "cancelled")
                {
                    await preparing.Task.WaitAsync(BooruComponentDispatcher.Cancellation);
                    Assert.False(browse.IsEnabled);
                    Click(close);
                    resume.SetResult();
                }
                // The finally block restores Close (and hands primary styling to it on successful export).
                await BooruTestSupport.WaitAsync(() => CommandBindings.ActionId(close) == "export.close",
                    "original export stopped");
                Assert.Equal(canEdit, browse.IsEnabled);
                Assert.Equal(canEdit, start.IsEnabled);
                Assert.Equal(canEdit, xmp.IsEnabled);
                Assert.Equal(destination, Find<TextBox>("OriginalExportDestination").Text);
                if (scenario == "preflight-failed") Assert.Equal("Preparation failed.", Find<TextBlock>("OriginalExportError").Text);
                if (scenario == "completed")
                {
                    Assert.Single(Directory.GetFiles(destination, "*", SearchOption.AllDirectories));
                    Button open = Assert.Single(dialog.GetLogicalDescendants().OfType<Button>(),
                        button => CommandBindings.ActionId(button) == "location.open-folder");
                    Assert.True(open.IsEnabled);
                    Click(open);
                    Assert.Equal(destination, openedFolder);
                }

                T Find<T>(string name) where T : Control =>
                    Assert.Single(dialog.GetLogicalDescendants().OfType<T>(), item => item.Name == name);
                T Option<T>(string id) where T : Control => Assert.Single(dialog.GetLogicalDescendants().OfType<T>(),
                    item => AutomationProperties.GetAutomationId(item) == id);
                static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            finally
            {
                resume.TrySetResult();
                dialog.Close();
                owner.Close();
                await shown;
            }
        });

    [Theory]
    [InlineData("before-copy")]
    [InlineData("first-chunk")]
    [InlineData("after-flush")]
    public async Task RevokingForeignVolumeExportStopsWritingAndRemovesPendingFiles(string revokeAt)
    {
        using TempDirectory fixture = new();
        string profile = Directory.CreateDirectory(Path.Combine(fixture.Path, "profile")).FullName;
        string destination = Path.Combine(fixture.Path, "export");
        new Config
        {
            DownloadPath = Path.Combine(profile, "media"), FirstRunSetupVersion = 1, AutomaticUpdateChecks = false
        }.SaveConfig(profile);
        string rulesPath = Path.Combine(profile, BooruContentProfileStore.FileName);
        WriteContentCeiling(rulesPath, "explicit", 1);
        await using DesktopSessionHost session = new(profile, []);
        await session.StartAsync();
        BooruCatalogStore catalog = Assert.IsType<BooruCatalogStore>(session.LocalMediaCatalog);
        catalog.UpsertPost(Claim("42", BooruPostClaimRating.Explicit), DateTimeOffset.UnixEpoch);
        FavoriteExportAsset asset = MakeOriginal(profile, "42", new byte[600_000]);
        Assert.True(session.AllowsMediaSidecar(asset.Key.Thread));

        bool revoked = false;
        int written = 0, chunks = 0;
        FavoriteOriginalExporter.Hooks hooks = new()
        {
            ExternalRenameError = (_, _) => DifferentVolumeError,
            BeforeDestinationCopy = _ => RevokeAt("before-copy"),
            AfterDestinationChunk = (_, count) =>
            {
                written += count;
                chunks++;
                RevokeAt("first-chunk");
            },
            AfterDestinationFlushed = _ => RevokeAt("after-flush")
        };
        FavoriteExportResult result = await FavoriteOriginalExporter.ExportWithHooksAsync([asset], destination, hooks,
            filenameTemplate: null, publishWithContentCheck: session.PublishFavoriteOriginal, contentStagingDirectory: profile);

        Assert.True(revoked);
        if (revokeAt == "before-copy") Assert.Equal(0, chunks);
        else if (revokeAt == "first-chunk")
        {
            Assert.Equal(1, chunks);
            Assert.True(written > 0 && written < asset.Length);
        }
        else Assert.Equal(asset.Length, (long)written);
        FavoriteExportItem item = Assert.Single(result.Items);
        Assert.Equal(FavoriteExportStatus.Failed, item.Status);
        Assert.Equal("This medium is outside the current content boundary.", item.Error);
        Assert.Null(item.Path);
        Assert.Empty(Directory.GetFiles(destination, "*", SearchOption.AllDirectories));
        Assert.Empty(Directory.GetFiles(profile, FavoriteExportPendingJournal.Prefix + "*"));
        Assert.Empty(Directory.GetFiles(profile, ".favorite-pending-*"));

        void RevokeAt(string point)
        {
            if (revokeAt != point) return;
            WriteContentCeiling(rulesPath, "general", 2);
            Assert.False(session.AllowsMediaSidecar(asset.Key.Thread));
            revoked = true;
        }
    }

    private static int DifferentVolumeError => OperatingSystem.IsWindows() ? 17 : 18;

    private static string JournalPath(string profile, string path) =>
        Path.Combine(profile, FavoriteExportPendingJournal.Prefix + Path.GetFileName(path));

    [Fact]
    public async Task GuardedExportCannotStageInsideTheChosenDestination()
    {
        using TempDirectory fixture = new();
        string profile = Directory.CreateDirectory(Path.Combine(fixture.Path, "profile")).FullName;
        FavoriteExportAsset asset = MakeOriginal(profile, "42", [4, 5, 6]);
        bool reachedCopy = false;
        FavoriteOriginalExporter.Hooks hooks = new()
        {
            WrapOutput = (_, output) => { reachedCopy = true; return output; }
        };
        FavoriteExportResult result = await FavoriteOriginalExporter.ExportWithHooksAsync([asset], fixture.Path,
            hooks, filenameTemplate: null, publishWithContentCheck: (_, publish) => publish?.Invoke(), contentStagingDirectory: profile);

        Assert.False(reachedCopy);
        Assert.Equal(FavoriteExportStatus.Failed, Assert.Single(result.Items).Status);
        Assert.Equal(asset.Manifest.FindById(asset.AssetId)!.Path,
            Assert.Single(Directory.GetFiles(fixture.Path, "*", SearchOption.AllDirectories)));
    }

    [Fact]
    public async Task FavoriteAndLabelWritesFollowTheContentBoundary()
    {
        using TempDirectory fixture = new();
        string profile = Directory.CreateDirectory(Path.Combine(fixture.Path, "profile")).FullName;
        new Config
        {
            DownloadPath = Path.Combine(profile, "media"), FirstRunSetupVersion = 1, AutomaticUpdateChecks = false
        }.SaveConfig(profile);
        string rulesPath = Path.Combine(profile, BooruContentProfileStore.FileName);
        WriteContentCeiling(rulesPath, "general", 1);

        await using DesktopSessionHost session = new(profile, []);
        await session.StartAsync();
        Assert.Equal(DesktopSessionState.Ready, session.State);
        BooruCatalogStore catalog = Assert.IsType<BooruCatalogStore>(session.LocalMediaCatalog);
        catalog.UpsertPost(Claim("42", BooruPostClaimRating.Explicit), DateTimeOffset.UnixEpoch);
        FavoriteExportAsset blocked = MakeOriginal(profile, "42", [4, 5, 6]);
        FavoriteEntry favorite = new(blocked.Key, blocked.Length, blocked.OriginalFileName);
        Assert.False(session.AllowsLocalMediaThread(blocked.Key.Thread));

        await Assert.ThrowsAsync<InvalidOperationException>(() => session.SetFavoriteAsync(favorite, true));
        Assert.DoesNotContain(session.GetFavorites(), item => item.Key == blocked.Key);
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.SetMediaLabelAsync(blocked.Key, "red"));
        Assert.Null(session.GetMediaLabel(blocked.Key));

        WriteContentCeiling(rulesPath, "explicit", 2);
        Assert.True(session.AllowsLocalMediaThread(blocked.Key.Thread));
        Assert.True(await session.SetFavoriteAsync(favorite, true));
        Assert.Contains(session.GetFavorites(), item => item.Key == blocked.Key);
        Assert.True((await session.SetMediaLabelAsync(blocked.Key, "red")).Changed);
    }

    [Fact]
    public async Task RatingWritesFollowTheContentBoundaryByDefault()
    {
        using TempDirectory fixture = new();
        string profile = Directory.CreateDirectory(Path.Combine(fixture.Path, "profile")).FullName;
        new Config
        {
            DownloadPath = Path.Combine(profile, "media"), FirstRunSetupVersion = 1, AutomaticUpdateChecks = false
        }.SaveConfig(profile);
        string rulesPath = Path.Combine(profile, BooruContentProfileStore.FileName);
        WriteContentCeiling(rulesPath, "general", 1);

        await using DesktopSessionHost session = new(profile, []);
        await session.StartAsync();
        Assert.Equal(DesktopSessionState.Ready, session.State);
        BooruCatalogStore catalog = Assert.IsType<BooruCatalogStore>(session.LocalMediaCatalog);
        catalog.UpsertPost(Claim("42", BooruPostClaimRating.Explicit), DateTimeOffset.UnixEpoch);
        FavoriteExportAsset blocked = MakeOriginal(profile, "42", [4, 5, 6]);
        Assert.False(session.AllowsLocalMediaThread(blocked.Key.Thread));

        // Default rating writes (Gallery keys, Media page menu, QuickTag popover) must reject blocked provider posts.
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.SetMediaRatingAsync(blocked.Key, 4));
        Assert.Null(session.GetMediaRating(blocked.Key));

        WriteContentCeiling(rulesPath, "explicit", 2);
        Assert.True(session.AllowsLocalMediaThread(blocked.Key.Thread));
        Assert.True((await session.SetMediaRatingAsync(blocked.Key, 4)).Changed);
        Assert.Equal(4, session.GetMediaRating(blocked.Key));

        // Tightening the boundary again must also refuse clearing the rating of a now-blocked post.
        WriteContentCeiling(rulesPath, "general", 3);
        Assert.False(session.AllowsLocalMediaThread(blocked.Key.Thread));
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.SetMediaRatingAsync(blocked.Key, null));
        Assert.Equal(4, session.GetMediaRating(blocked.Key));
    }

    [Fact]
    public async Task DeletionMarksRemainPrivateAcrossContentRevocationAndReopen()
    {
        using TempDirectory fixture = new();
        string profile = Directory.CreateDirectory(Path.Combine(fixture.Path, "profile")).FullName;
        new Config
        {
            DownloadPath = Path.Combine(profile, "media"), FirstRunSetupVersion = 1, AutomaticUpdateChecks = false
        }.SaveConfig(profile);
        string rulesPath = Path.Combine(profile, BooruContentProfileStore.FileName);
        WriteContentCeiling(rulesPath, "general", 1);
        FavoriteExportAsset saved = MakeOriginal(profile, "42", [4, 5, 6]);
        MediaAssetReference asset = saved.Manifest.FindById(saved.AssetId)!;
        GalleryEntry entry = new(new(saved.Key.Thread, saved.Manifest.Directory, saved.AssetId),
            saved.Manifest, asset, null, null, Historical: false, Unassigned: true);

        await using (DesktopSessionHost session = new(profile, []))
        {
            await session.StartAsync();
            Assert.Equal(0L, await session.LoadMediaRejectsAsync());
            BooruCatalogStore catalog = Assert.IsType<BooruCatalogStore>(session.LocalMediaCatalog);
            catalog.UpsertPost(Claim("42", BooruPostClaimRating.Explicit), DateTimeOffset.UnixEpoch);
            await Assert.ThrowsAsync<InvalidOperationException>(() => session.SetMediaRejectedAsync(entry, true));
            Assert.Equal<long?>(0L, session.MediaRejectRevision);

            WriteContentCeiling(rulesPath, "explicit", 2);
            Assert.Equal(new MediaRejectCommit(true, 1), await session.SetMediaRejectedAsync(entry, true));
            Assert.True(session.IsMediaRejected(entry, session.ReadLocalMediaBoundary()));
            Assert.Equal(new MediaRejectCommit(false, 1), await session.SetMediaRejectedAsync(entry, true));

            WriteContentCeiling(rulesPath, "general", 3);
            Assert.False(session.IsMediaRejected(entry, session.ReadLocalMediaBoundary()));
            await Assert.ThrowsAsync<InvalidOperationException>(() => session.SetMediaRejectedAsync(entry, false));
            Assert.Equal<long?>(1L, session.MediaRejectRevision);
        }

        await using DesktopSessionHost reopened = new(profile, []);
        await reopened.StartAsync();
        Assert.Equal(1L, await reopened.LoadMediaRejectsAsync());
        Assert.False(reopened.IsMediaRejected(entry, reopened.ReadLocalMediaBoundary()));
        WriteContentCeiling(rulesPath, "explicit", 4);
        Assert.True(reopened.IsMediaRejected(entry, reopened.ReadLocalMediaBoundary()));
        Assert.Equal(new MediaRejectCommit(true, 2), await reopened.SetMediaRejectedAsync(entry, false));
        Assert.False(reopened.IsMediaRejected(entry, reopened.ReadLocalMediaBoundary()));
    }

    [Fact]
    public async Task EnqueueTagQueueReadsBooruCatalogOnceForBatch()
    {
        using TempDirectory fixture = new();
        string profile = Directory.CreateDirectory(Path.Combine(fixture.Path, "profile")).FullName;
        new Config
        {
            DownloadPath = Path.Combine(profile, "media"), FirstRunSetupVersion = 1, AutomaticUpdateChecks = false
        }.SaveConfig(profile);
        string rulesPath = Path.Combine(profile, BooruContentProfileStore.FileName);
        WriteContentCeiling(rulesPath, "general", 1);

        await using DesktopSessionHost session = new(profile, []);
        await session.StartAsync();
        Assert.Equal(DesktopSessionState.Ready, session.State);
        BooruCatalogStore catalog = Assert.IsType<BooruCatalogStore>(session.LocalMediaCatalog);
        string[] allowedPosts = ["11", "12", "13", "14"];
        foreach (string id in allowedPosts)
            catalog.UpsertPost(Claim(id, BooruPostClaimRating.General), DateTimeOffset.UnixEpoch);
        catalog.UpsertPost(Claim("42", BooruPostClaimRating.Explicit), DateTimeOffset.UnixEpoch);

        TagQueueItem[] allowedItems = allowedPosts.Select((id, index) => MakeQueueItem(profile, id, [(byte)(index + 1), 2, 3])).ToArray();
        int before = session.BooruCatalogReads;
        TagQueueAddResult added = await session.EnqueueTagQueueAsync(allowedItems);
        Assert.Equal(allowedPosts.Length, added.Added);
        Assert.Equal(1, session.BooruCatalogReads - before);

        TagQueueItem blockedItem = MakeQueueItem(profile, "42", [9, 8, 7]);
        before = session.BooruCatalogReads;
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.EnqueueTagQueueAsync([allowedItems[0], blockedItem]));
        Assert.Equal(1, session.BooruCatalogReads - before);
        Assert.Equal(allowedPosts.Length, session.GetTagQueue()!.Count);
    }

    [Fact]
    public void MediaRatingsManagerRefreshesContentBoundaryAndReadsBooruCatalogOnce() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory fixture = new();
        string profile = Directory.CreateDirectory(Path.Combine(fixture.Path, "profile")).FullName;
        new Config
        {
            DownloadPath = Path.Combine(profile, "media"), FirstRunSetupVersion = 1, AutomaticUpdateChecks = false
        }.SaveConfig(profile);
        string rulesPath = Path.Combine(profile, BooruContentProfileStore.FileName);
        WriteContentCeiling(rulesPath, "explicit", 1);

        await using DesktopSessionHost session = new(profile, []);
        await session.StartAsync();
        Assert.Equal(DesktopSessionState.Ready, session.State);
        BooruCatalogStore catalog = Assert.IsType<BooruCatalogStore>(session.LocalMediaCatalog);
        catalog.UpsertPost(Claim("41", BooruPostClaimRating.General), DateTimeOffset.UnixEpoch);
        catalog.UpsertPost(Claim("42", BooruPostClaimRating.Explicit), DateTimeOffset.UnixEpoch);
        catalog.UpsertPost(Claim("43", BooruPostClaimRating.General), DateTimeOffset.UnixEpoch);

        FavoriteExportAsset first = MakeOriginal(profile, "41", [1, 2, 3]);
        FavoriteExportAsset blocked = MakeOriginal(profile, "42", [4, 5, 6]);
        FavoriteExportAsset third = MakeOriginal(profile, "43", [7, 8, 9]);
        await session.SetMediaRatingAsync(first.Key, 5);
        await session.SetMediaRatingAsync(blocked.Key, 4);
        await session.SetMediaRatingAsync(third.Key, 3);

        using MediaRatingsManagerDialog dialog = new(session);
        try
        {
            int beforeShow = session.BooruCatalogReads;
            dialog.Show();
            await BooruTestSupport.WaitAsync(() =>
                dialog.GetVisualDescendants().OfType<ListBox>().FirstOrDefault(c => c.Name == "MediaRatingsList") is { ItemCount: 3 },
                "ratings list loaded");
            Assert.Equal(1, session.BooruCatalogReads - beforeShow);

            ListBox list = dialog.GetVisualDescendants().OfType<ListBox>().Single(c => c.Name == "MediaRatingsList");
            TextBox identity = dialog.GetVisualDescendants().OfType<TextBox>().Single(c => c.Name == "MediaRatingsIdentity");
            Button remove = dialog.GetVisualDescendants().OfType<Button>().Single(c => c.Name == "MediaRatingsRemove");
            Button confirm = dialog.GetVisualDescendants().OfType<Button>().Single(c => c.Name == "MediaRatingsConfirmRemove");

            list.SelectedItem = list.Items.Cast<object>().Single(item => item.ToString()!.Contains("booru-danbooru-42", StringComparison.Ordinal));
            Assert.True(remove.IsEnabled);
            Assert.NotNull(remove.Command);
            Assert.True(remove.Command.CanExecute(remove.CommandParameter));
            remove.Command.Execute(remove.CommandParameter);
            Assert.True(confirm.IsVisible);
            Assert.Contains("booru-danbooru-42", identity.Text ?? string.Empty);

            WriteContentCeiling(rulesPath, "general", 2);
            int beforeRefresh = session.BooruCatalogReads;
            dialog.RefreshContentBoundary();
            Assert.Equal(1, session.BooruCatalogReads - beforeRefresh);

            Assert.False(confirm.IsVisible);
            Assert.DoesNotContain("booru-danbooru-42", identity.Text ?? string.Empty);
            Assert.Equal(2, list.ItemCount);
            Assert.DoesNotContain(list.Items.Cast<object>(), item => item.ToString()!.Contains("booru-danbooru-42", StringComparison.Ordinal));
        }
        finally { dialog.Close(); }
    });

    private static void WriteContentCeiling(string rulesPath, string maximum, long revision) =>
        File.WriteAllText(rulesPath, JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            revision,
            settings = new { maximumRating = maximum, globalBlacklist = "", sourceBlacklists = Array.Empty<string>() }
        }));

    private static BooruPostClaim Claim(string id, BooruPostClaimRating rating) =>
        new("danbooru", id, BooruPostClaimPresence.Rating | BooruPostClaimPresence.Tags, Rating: rating,
            Tags: id == "42" ? [new("blocked_tag", BooruPostClaimTagCategory.General)] : []);

    private static FavoriteExportAsset MakeOriginal(string profile, string post, byte[] bytes)
    {
        string directory = Directory.CreateDirectory(Path.Combine(profile, "media", post)).FullName;
        const string name = "photo.png";
        string path = Path.Combine(directory, name);
        File.WriteAllBytes(path, bytes);
        string digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
        MediaAssetReference asset = new(digest, BooruMediaIdentity.MediaIdentifier(post), "original",
            name, path, bytes.Length, digest, "https://offline.invalid/photo.png", name, true);
        MediaAssetSnapshot manifest = new(directory, MediaManifestStatus.Available, 1, null, [asset]);
        return FavoriteExportAsset.From(BooruMediaIdentity.Thread(post), manifest, asset);
    }

    private static TagQueueItem MakeQueueItem(string profile, string post, byte[] bytes)
    {
        FavoriteExportAsset asset = MakeOriginal(profile, post, bytes);
        TagQueueItem item = new(asset.Key.Thread, asset.Manifest.Directory, asset.AssetId, asset.Key.Sha256, asset.Length,
            asset.Key.MediaIdentifier, asset.Key.Variant, null, null, null, post, false, null, "photo.png",
            SavedMediaKind.Image, TagQueueState.Open, DateTimeOffset.UnixEpoch);
        Assert.True(item.IsValid());
        return item;
    }
}
