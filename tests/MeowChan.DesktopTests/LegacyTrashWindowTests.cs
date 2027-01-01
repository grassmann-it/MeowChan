using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SkiaSharp;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Updates;
using MeowChan.Favorites;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Storage;
using ArchiveCatalog = MeowChan.Archive.ArchiveCatalog;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class LegacyTrashWindowTests
{
    [Fact]
    public void TrashUsesTheOriginalDisplayNameFromTheJournalAndSupportsOlderRows()
    {
        const string diskName = "3b77f70ac244f6ab.jpg";
        var entry = Entry(diskName, LegacyTrashPhase.Parked);
        var occurrence = QuickTagSurfaceTests.Entry("123", 'a') with { Name = "landscape-copy-1.jpg" };
        var journal = entry with { OwnerRevision = JsonSerializer.Serialize(new LegacyTrashOwner(occurrence, null, null, "current", 0)) };
        Assert.Equal("landscape-copy-1.jpg", LegacyTrashWindow.DisplayFileName(journal));
        Assert.Equal(diskName, journal.Snapshot.Original.Name);
        Assert.Equal(diskName, LegacyTrashWindow.DisplayFileName(entry));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RestoreThroughManagedRecycleBinRefreshesTheCurrentMediaView(bool keepSelection)
    {
        if (!OperatingSystem.IsLinux()) return;
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using var temp = new TempDirectory();
            string root = ProfileDirectoryIdentity.ResolvePhysicalDirectory(temp.Path).Path;
            string profile = Path.Combine(root, "profile"), downloads = Path.Combine(root, "downloads");
            new Config
            {
                DownloadPath = downloads, DownloadsPaused = true, FirstRunSetupVersion = 1, Language = "en",
                SaveUrlsOnExit = false, WorkspaceMode = "Advanced", AutomaticUpdateChecks = false
            }.SaveConfig(profile);

            const string restoredName = "match-returned.bmp", keptName = "match-kept.bmp", hiddenName = "hidden.bmp";
            ResourceId restoredThread = ArchiveCleanupFixtures.Id("123"), keptThread = ArchiveCleanupFixtures.Id("456");
            string original = Path.Combine(ArchiveCleanupFixtures.DirectoryFor(downloads, restoredThread), restoredName);
            using (ProfileLease lease = ProfileLease.Acquire(profile))
            await using (ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease))
            {
                await SaveBmpAsync(catalog, restoredThread, restoredName, 0);
                if (keepSelection)
                {
                    await SaveBmpAsync(catalog, keptThread, keptName, 1);
                    await SaveBmpAsync(catalog, ArchiveCleanupFixtures.Id("789"), hiddenName, 2);
                }
            }

            await using DesktopSessionHost host = new(profile, [],
                updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
            await using var main = new MainWindow(host)
            {
                Width = 1440, Height = 900, Classes = { MotionPolicy.OffClass },
                ProfileRegistryPath = Path.Combine(root, "profiles.json")
            };
            main.Show();
            main.PlatformImpl!.Activated?.Invoke();
            await main.StartupTimingRestoreTask.WaitAsync(TimeSpan.FromSeconds(10));
            var library = await MediaLibraryIndexBuilder.BuildAsync(host.OpenArchiveReaderAsync, MediaAssetReader.OpenAsync);
            var occurrence = Assert.Single(library.Entries, entry => entry.Name == restoredName);
            var approval = await host.PrepareLegacyTrashAsync(occurrence);
            await host.ParkLegacyTrashAsync(approval);
            Assert.False(File.Exists(original));

            Click(main.FindControl<Button>("MediaNavigationButton")!);
            MediaPage page = Assert.IsType<MediaPage>(main.MediaPageForTests);
            await page.BuildTask;
            await page.PresentTask;
            Assert.Equal(MainWindow.WorkspacePage.Media, main.SelectedPage);
            TextBlock empty = Find<TextBlock>(page, "MediaEmpty");
            Task originalBuild = page.BuildTask;
            if (keepSelection)
            {
                page.NameFilter.Text = "match";
                await BooruTestSupport.WaitAsync(() => page.ShownEntries.Count == 1, "the current name filter");
                Assert.Equal(keptName, Assert.Single(page.ShownEntries).Name);
                page.Grid.SelectedIndex = 0;
            }
            else
            {
                Assert.Empty(page.ShownEntries);
                Assert.True(empty.IsEffectivelyVisible);
                Assert.Equal(Texts.T("media.empty"), empty.Text);

                var (managed, bin, restore) = await OpenBinAsync();
                Click(Find<Button>(bin, "LegacyTrashRefresh"));
                await BooruTestSupport.WaitAsync(() => restore.IsEffectivelyEnabled, "the refreshed recycle bin");
                File.WriteAllBytes(original, [99]);
                LegacyTrashEntryObservation occupant = LegacyMediaPosixFile.Inspect(approval.Snapshot.Original);
                Click(restore);
                Assert.DoesNotContain(bin.OwnedWindows, child => child.IsVisible);
                await BooruTestSupport.WaitAsync(() => restore.IsEffectivelyEnabled, "refused restore and its journal refresh");
                await AssertDialogErrorAsync(bin, "legacyTrash.nameConflict");
                Assert.Equal(occupant, LegacyMediaPosixFile.Inspect(approval.Snapshot.Original));
                Assert.Equal(new byte[] { 99 }, File.ReadAllBytes(original));
                File.Delete(original);
                await CloseBinAsync(managed, bin);
                Assert.Same(originalBuild, page.BuildTask);
                Assert.Empty(page.ShownEntries);
            }

            var (owner, legacy, restoreButton) = await OpenBinAsync();
            Click(restoreButton);
            Assert.DoesNotContain(legacy.OwnedWindows, child => child.IsVisible);
            await BooruTestSupport.WaitAsync(() => Find<TextBlock>(legacy, "LegacyTrashEmpty").IsVisible
                && Find<Button>(legacy, "LegacyTrashClose").IsEffectivelyEnabled, "the restored file leaving the recycle bin");
            Assert.Equal(approval.Snapshot.Evidence.Identity, LegacyMediaPosixFile.Inspect(approval.Snapshot.Original).Identity);
            Assert.Equal(occurrence.Sha256, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(original))).ToLowerInvariant());
            await CloseBinAsync(owner, legacy);

            Assert.NotSame(originalBuild, page.BuildTask);
            await page.BuildTask;
            await page.PresentTask;
            Assert.Equal(MainWindow.WorkspacePage.Media, main.SelectedPage);
            Assert.Same(page, main.MediaPageForTests);
            string[] expected = keepSelection ? [keptName, restoredName] : [restoredName];
            await BooruTestSupport.WaitAsync(() => !empty.IsEffectivelyVisible
                && expected.SequenceEqual(page.ShownEntries.Select(entry => entry.Name).Order()),
                "the restored media projection to replace the empty state");
            Assert.False(empty.IsEffectivelyVisible);
            Assert.Equal(expected, page.ShownEntries.Select(entry => entry.Name).Order().ToArray());
            Assert.Equal(expected.Length, page.Grid.ItemCount);
            Assert.Equal(occurrence.Sha256, Assert.Single(page.ShownEntries, entry => entry.Name == restoredName).Sha256);
            if (keepSelection)
            {
                Assert.Equal("match", page.NameFilter.Text);
                Assert.Equal(keptName, Assert.Single(page.SelectedTiles).Entry.Name);
            }

            async Task<(Window Managed, Window Bin, Button Restore)> OpenBinAsync()
            {
                Button manager = Find<Button>(page, "MediaManagedImages");
                if (manager.IsEffectivelyVisible)
                {
                    Assert.True(manager.IsEffectivelyEnabled);
                    Click(manager);
                }
                else
                {
                    Button more = Find<Button>(page, "MediaMore");
                    Assert.True(more.IsEffectivelyVisible);
                    MenuFlyout menu = Assert.IsType<MenuFlyout>(more.Flyout);
                    menu.ShowAt(more);
                    MenuItem entry = Assert.Single(menu.Items.OfType<MenuItem>(), item => item.Name == manager.Name);
                    Assert.True(entry.Command?.CanExecute(entry.CommandParameter) == true);
                    menu.Hide();
                    entry.Command!.Execute(entry.CommandParameter);
                }
                Window managed = await PromptAsync(main, "ManagedMediaDialog");
                Find<TabControl>(managed, "ManagedMediaTabs").SelectedIndex = 1;
                Button open = Find<Button>(managed, "OpenLegacyTrash");
                await BooruTestSupport.WaitAsync(() => open.IsEffectivelyVisible && open.IsEffectivelyEnabled, "the managed recycle bin entry");
                Click(open);
                Window bin = await PromptAsync(managed, "LegacyTrashWindow");
                Button restore = Find<Button>(bin, "LegacyTrashRestore");
                await BooruTestSupport.WaitAsync(() => restore.IsEffectivelyVisible && restore.IsEffectivelyEnabled, "the parked BMP");
                return (managed, bin, restore);
            }

            static async Task CloseBinAsync(Window managed, Window bin)
            {
                Click(Find<Button>(bin, "LegacyTrashClose"));
                Button close = Find<Button>(managed, "ManagedMediaClose");
                await BooruTestSupport.WaitAsync(() => close.IsEffectivelyEnabled, "closing the managed dialog after its child");
                Click(close);
                await BooruTestSupport.WaitAsync(() => !managed.IsVisible && !bin.IsVisible, "both recycle bin dialogs closed");
            }

            async Task SaveBmpAsync(ArchiveCatalog catalog, ResourceId thread, string name, byte blue)
            {
                string directory = ArchiveCleanupFixtures.DirectoryFor(downloads, thread);
                // A 1 x 1, 24-bit BMP with a distinct pixel per file so their tiles cannot group.
                byte[] bmp = Convert.FromHexString("424D3A00000000000000360000002800000001000000010000000100180000000000040000000000000000000000000000000000000000000000");
                bmp[54] = blue;
                await ArchiveCleanupFixtures.AssetsAsync(directory, new ArchiveCleanupFixtures.Asset("17", "original", name, name, bmp));
                CapturedPost post = new(thread.Thread!, 1, PostFieldPresence.Attachments, Attachments:
                    [new(0, "17", Url: "https://offline.invalid/" + name, OriginalFileName: name,
                        PlannedPath: Path.Combine(directory, name), ExpectedSize: bmp.Length)]);
                await catalog.CapturePreservingRevisionsAsync(new(thread, "https://offline.invalid/" + thread.Thread, "Saved thread",
                    MeowChan.Interfaces.ThreadSourceState.Archived, DateTimeOffset.UnixEpoch, directory, [post]));
            }
        });
    }

    [Fact]
    public void EmptyBinOpensWithoutRecoveryOrMutationAndEscCloses() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        var actions = ReadOnly(() => []);
        Window owner = OpenOwner();
        using var dialog = new LegacyTrashWindow(actions) { Classes = { MotionPolicy.OffClass } };
        try
        {
            Task shown = dialog.ShowDialog(owner);
            // The empty message can appear before the native resize reaches ClientSize.
            await BooruTestSupport.WaitAsync(() => Find<TextBlock>(dialog, "LegacyTrashEmpty").IsVisible
                && dialog.ClientSize == new Size(640, 400), "compact empty recycle bin");
            Assert.Equal(new Size(640, 400), dialog.ClientSize);
            Assert.Equal(Texts.T("legacyTrash.title"), dialog.Title);
            Assert.False(Find<Button>(dialog, "LegacyTrashRestore").IsVisible);
            Assert.False(Find<Button>(dialog, "LegacyTrashReturn").IsVisible);
            Assert.False(Find<Button>(dialog, "LegacyTrashRelease").IsVisible);
            Assert.False(Find<Button>(dialog, "LegacyTrashPurge").IsEnabled);
            Escape(dialog);
            await shown;
        }
        finally { owner.Close(); }
    });

    [Theory]
    [InlineData(760, 640, 1.0)]
    [InlineData(480, 400, 1.5)]
    public void PreviousEntriesUseTheMainListAreaAndReviewOnlyTheResolvedFile(int width, int height, double scaling) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        LegacyTrashEntry parked = Entry("already-parked.bin", LegacyTrashPhase.Parked);
        var shortKey = new FavoriteAssetKey(BooruMediaIdentity.Thread("44821"), "private-id", "original", new string('A', 64));
        var longKey = shortKey with { Thread = new ResourceId("archive", "g", new string('9', 160)) };
        var pending = new List<FavoriteAssetKey> { shortKey, longKey };
        LegacyTrashEntry candidate = Entry("resolved.bin", LegacyTrashPhase.Parked);
        var snapshot = candidate.Snapshot;
        var ownerSelection = new LegacyTrashSelection(snapshot.Root, snapshot.OriginalPath, "owner", ["private-reference"], false);
        var actions = ReadOnly(() => [parked]) with
        {
            Migration = new(
                _ => Task.FromResult<IReadOnlyList<FavoriteAssetKey>>(pending.ToArray()),
                (key, _) => { Assert.True(pending.Remove(key)); return Task.CompletedTask; },
                (key, _) =>
                {
                    Assert.Equal(shortKey, key);
                    return Task.FromResult(new LegacyTrashPreview(null!, null!, ownerSelection, snapshot));
                },
                (_, key, _) => { Assert.True(pending.Remove(key)); return Task.CompletedTask; })
        };
        Window owner = OpenOwner();
        string previousLanguage = Texts.Language;
        Texts.SetLanguage("de");
        using var dialog = new LegacyTrashWindow(actions) { Width = width, Height = height, Classes = { MotionPolicy.OffClass } };
        try
        {
            Task shown = dialog.ShowDialog(owner);
            dialog.SetRenderScaling(scaling);
            ListBox entries = Find<ListBox>(dialog, "LegacyTrashEntries");
            ListBox previous = Find<ListBox>(dialog, "MediaTrashPending");
            Button toggle = Find<Button>(dialog, "MediaTrashSwitchList");
            await BooruTestSupport.WaitAsync(() => toggle.IsEffectivelyEnabled && entries.IsVisible, "parked list first");
            Assert.False(previous.IsVisible);
            Assert.Equal(Texts.T("mediaTrash.pendingCount", 2), toggle.Content);
            Click(toggle);
            await BooruTestSupport.WaitAsync(() => previous.IsVisible && previous.ContainerFromIndex(1) != null, "previous entries in shared list");
            Assert.False(entries.IsVisible);
            Assert.False(Find<Button>(dialog, "LegacyTrashPurge").IsVisible);
            var first = Assert.IsType<ListBoxItem>(previous.ContainerFromIndex(0));
            var last = Assert.IsType<ListBoxItem>(previous.ContainerFromIndex(1));
            Assert.Contains(first.GetVisualDescendants().OfType<TextBlock>(), line => line.Text == Texts.T("mediaTrash.pendingBooru", "44821"));
            Assert.Contains(last.GetVisualDescendants().OfType<TextBlock>(), line => line.Text?.EndsWith(longKey.Thread.Thread!, StringComparison.Ordinal) == true);
            Assert.True(first.Bounds.Bottom <= last.Bounds.Top);
            Assert.True(last.Bounds.Height > first.Bounds.Height);
            Assert.True(last.Focus());
            previous.SelectedItem = longKey;
            Click(Find<Button>(dialog, "MediaTrashKeepPending"));
            await BooruTestSupport.WaitAsync(() => previous.ItemCount == 1 && toggle.IsEffectivelyEnabled, "only selected mark removed");
            Assert.Equal(shortKey, Assert.Single(pending));
            Button park = Find<Button>(dialog, "MediaTrashParkPending");
            Click(park);
            Window prompt = await PromptAsync(dialog, "MediaTrashMigrationConfirm");
            TextBlock message = Find<TextBlock>(prompt, "MediaTrashMigrationConfirm.message");
            Assert.Equal(Texts.T("mediaTrash.pendingPark", snapshot.Original.Name, SizeText.Format(snapshot.Evidence.Length)), message.Text);
            Assert.DoesNotContain(snapshot.Root, message.Text!);
            prompt.UpdateLayout();
            Assert.Equal(16, message.TranslatePoint(default, prompt)!.Value.X, 1);
            Escape(prompt);
            await BooruTestSupport.WaitAsync(() => park.IsEffectivelyEnabled, "park available after cancel");
            Assert.Equal(shortKey, Assert.Single(pending));
            Click(park);
            prompt = await PromptAsync(dialog, "MediaTrashMigrationConfirm");
            Click(Find<Button>(prompt, "MediaTrashMigrationConfirm.accept"));
            await BooruTestSupport.WaitAsync(() => toggle.IsEffectivelyEnabled && previous.ItemCount == 0, "parked mark removed");
            Assert.Empty(pending);
            Click(toggle);
            Assert.Same(parked, entries.SelectedItem);
            Click(Find<Button>(dialog, "LegacyTrashClose"));
            await shown;
        }
        finally { owner.Close(); Texts.SetLanguage(previousLanguage); }
    });

    [Fact]
    public void RestoreUsesOneActionAndRefreshesAfterAnOccupiedName() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        LegacyTrashEntry parked = Entry("original.bin", LegacyTrashPhase.Parked);
        LegacyTrashEntry? approved = null;
        int reads = 0;
        var actions = ReadOnly(() => { reads++; return [parked]; }) with
        {
            Restore = (entry, _) =>
            {
                approved = entry;
                throw new LegacyTrashNameConflictException();
            }
        };
        Window owner = OpenOwner();
        using var dialog = new LegacyTrashWindow(actions) { Classes = { MotionPolicy.OffClass } };
        try
        {
            Task shown = dialog.ShowDialog(owner);
            Button restore = Find<Button>(dialog, "LegacyTrashRestore");
            await BooruTestSupport.WaitAsync(() => restore.IsVisible && restore.IsEffectivelyEnabled, "parked file can be restored");
            Click(restore);
            Assert.DoesNotContain(dialog.OwnedWindows, child => child.IsVisible);
            await BooruTestSupport.WaitAsync(() => reads == 2 && restore.IsEffectivelyEnabled, "refresh after occupied destination");
            Assert.Same(parked, approved);
            await AssertDialogErrorAsync(dialog, "legacyTrash.nameConflict");
            Find<Expander>(dialog, "LegacyTrashRecoveryDetails").IsExpanded = true;
            dialog.UpdateLayout();
            Assert.Equal(parked.OriginalPath, Find<SelectableTextBlock>(dialog, "LegacyTrashOriginalPath").Text);
            Click(Find<Button>(dialog, "LegacyTrashClose"));
            await shown;
        }
        finally { owner.Close(); }
    });

    [Fact]
    public void EmptyConfirmationUsesExactDisplayedRowsAndNeverPurgesAConflictOrNewArrival() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        LegacyTrashEntry parked = Entry("kept.bin", LegacyTrashPhase.Parked);
        LegacyTrashEntry conflict = Entry("conflict.bin", LegacyTrashPhase.RecoveryRequired);
        LegacyTrashEntry missing = Entry("missing.bin", LegacyTrashPhase.Parked);
        LegacyTrashEntry newArrival = Entry("arrived.bin", LegacyTrashPhase.Parked);
        var rows = new List<LegacyTrashEntry> { parked, conflict, missing };
        var purged = new List<LegacyTrashEntry>();
        var actions = ReadOnly(() => rows.ToArray()) with
        {
            VerifyParked = (entries, _) =>
            {
                Assert.DoesNotContain(conflict, entries);
                return Task.FromResult(new TrashPurgeReview(entries.Where(entry => entry != missing)
                    .Select(entry => new TrashPurgeCandidate(entry, TrashProtection.None)).ToArray()));
            },
            Purge = (entry, _, _) =>
            {
                purged.Add(entry);
                rows.Remove(entry);
                return Task.CompletedTask;
            }
        };
        Window owner = OpenOwner();
        using var dialog = new LegacyTrashWindow(actions) { Classes = { MotionPolicy.OffClass } };
        try
        {
            Task shown = dialog.ShowDialog(owner);
            Button empty = Find<Button>(dialog, "LegacyTrashPurge");
            await BooruTestSupport.WaitAsync(() => empty.IsEffectivelyEnabled && empty.IsVisible, "reviewable parked file");

            Click(empty);
            Window prompt = await PromptAsync(dialog, "LegacyTrashPurgeConfirm");
            AssertPurgePrompt(prompt, parked, all: true);
            Escape(prompt);
            await BooruTestSupport.WaitAsync(() => empty.IsEffectivelyEnabled, "cancelled purge confirmation");
            Assert.Empty(purged);

            Click(empty);
            prompt = await PromptAsync(dialog, "LegacyTrashPurgeConfirm");
            rows.Add(newArrival);
            Click(Find<Button>(prompt, "LegacyTrashPurgeConfirm.accept"));
            await BooruTestSupport.WaitAsync(() => empty.IsEffectivelyEnabled && purged.Count == 1, "confirmed one purge and refreshed");
            Assert.Same(parked, Assert.Single(purged));
            Assert.Equal(new[] { conflict, missing, newArrival }, rows);
            Click(Find<Button>(dialog, "LegacyTrashClose"));
            await shown;
        }
        finally { owner.Close(); }
    });

    [Fact]
    public void BulkDeletionCountsOnlyConfirmedJournalResults() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        var first = Entry("first.bin", LegacyTrashPhase.Parked) with { DeletedAt = DateTimeOffset.UtcNow };
        var second = Entry("second.bin", LegacyTrashPhase.Parked) with { DeletedAt = first.DeletedAt.AddMinutes(-1) };
        var third = Entry("third.bin", LegacyTrashPhase.Parked) with { DeletedAt = first.DeletedAt.AddMinutes(-2) };
        var rows = new List<LegacyTrashEntry> { first, second, third };
        var actions = ReadOnly(() => rows.ToArray()) with
        {
            Purge = (entry, _, _) =>
            {
                if (entry == second) throw new LegacyTrashRecoveryRequiredException();
                Assert.Same(first, entry);
                Assert.True(rows.Remove(entry));
                return Task.CompletedTask;
            }
        };
        Window owner = OpenOwner();
        using var dialog = new LegacyTrashWindow(actions) { Classes = { MotionPolicy.OffClass } };
        try
        {
            Task shown = dialog.ShowDialog(owner);
            Button empty = Find<Button>(dialog, "LegacyTrashPurge");
            await BooruTestSupport.WaitAsync(() => empty.IsEffectivelyEnabled, "three parked rows");
            Click(empty);
            Window prompt = await PromptAsync(dialog, "LegacyTrashPurgeConfirm");
            Assert.Equal(Texts.Count("mediaTrash.purgeMany", 3, 3, SizeText.Format(MediaTrashPolicy.Size(rows))),
                Find<TextBlock>(prompt, "LegacyTrashPurgeConfirm.message").Text);
            Click(Find<Button>(prompt, "LegacyTrashPurgeConfirm.accept"));
            await BooruTestSupport.WaitAsync(() => empty.IsEffectivelyEnabled, "bulk deletion refreshes after the refusal");
            Assert.Equal(Texts.T("mediaTrash.purgePartial", 1, 3), Find<TextBlock>(dialog, "LegacyTrashStatus").Text);
            Assert.Equal(new[] { second, third }, rows);
            await AssertDialogErrorAsync(dialog, "legacyTrash.recoveryRequired");
            Assert.DoesNotContain(dialog.OwnedWindows, child => child.IsVisible);
            Click(Find<Button>(dialog, "LegacyTrashClose"));
            await shown;
        }
        finally { owner.Close(); }
    });

    [Fact]
    public void BoundaryChangeClosesBulkConfirmationBeforeAnyMutation() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory folder = new();
        LegacyTrashEntry parked = ParkedEntryOnDisk(folder.Path, "protected.bin", [3, 5, 7]);
        string payload = Path.Combine(parked.Payload.AbsoluteDirectory, parked.Payload.Name);
        bool visible = true;
        var actions = ReadOnly(() => [parked]) with
        {
            FilterVisible = (rows, _) => Task.FromResult<(IReadOnlyList<LegacyTrashEntry> Visible, int Hidden)>(
                visible ? (rows, 0) : ([], rows.Count))
        };
        Window owner = OpenOwner();
        using var dialog = new LegacyTrashWindow(actions) { Classes = { MotionPolicy.OffClass } };
        try
        {
            Task shown = dialog.ShowDialog(owner);
            Button empty = Find<Button>(dialog, "LegacyTrashPurge");
            await BooruTestSupport.WaitAsync(() => empty.IsEffectivelyEnabled, "authorized parked file");
            ContextGestures.Settle(dialog);
            Image preview = Find<Image>(dialog, "LegacyTrashPreviewImage");
            Click(empty);
            Window prompt = await PromptAsync(dialog, "LegacyTrashPurgeConfirm");
            visible = false;
            dialog.RefreshContentBoundary();
            Assert.False(prompt.IsVisible);
            Assert.Null(Find<TextBlock>(dialog, "MediaTrashUsage").Text);
            Assert.Null(preview.Source);
            Assert.Equal(0, Find<ListBox>(dialog, "LegacyTrashEntries").ItemCount);
            await BooruTestSupport.WaitAsync(() => Find<Button>(dialog, "LegacyTrashClose").IsEffectivelyEnabled,
                "hidden row remains inaccessible after refresh");
            Assert.Equal(new byte[] { 3, 5, 7 }, File.ReadAllBytes(payload));
            Assert.Equal(LegacyTrashPhase.Parked, parked.Phase);
            Assert.False(empty.IsEnabled);
            Click(Find<Button>(dialog, "LegacyTrashClose"));
            await shown;
        }
        finally { owner.Close(); }
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReturnConflictReviewsExactObjectAndDestinationBeforePassingApproval(bool independentlyObserved) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        LegacyTrashEntry conflict = Entry("original.bin", LegacyTrashPhase.RecoveryRequired);
        LegacyTrashLocation source = new(Path.Combine(conflict.Snapshot.Root, conflict.StageName), "stage-id", "payload");
        var identity = new LegacyTrashObjectId("vol-2", "file-7", "creation-8");
        LegacyTrashLocation blocked = conflict.Snapshot.Original with { Name = "occupied.bin" };
        conflict = conflict with
        {
            RecoveryReason = LegacyTrashRecoveryReason.ReturnConflict,
            RecoveryRevision = 3,
            Displaced = new(LegacyTrashEntryKind.Regular, identity),
            DisplacedLocation = source,
            DisplacedFrom = blocked
        };
        LegacyTrashLocation target = conflict.Snapshot.Original with { Name = "chosen.bin" };
        var preview = new LegacyTrashReturnPreview(conflict.Id, conflict.RecoveryRevision, source, target,
            new(identity, 312, new string('b', 64), 1));
        LegacyTrashEntry shownEntry = conflict;
        LegacyTrashReturnPreview? submitted = null;
        var actions = ReadOnly(() => [shownEntry]) with
        {
            CanPurge = false,
            InspectConflict = (entry, _) =>
            {
                Assert.Same(conflict, entry);
                return Task.FromResult(new LegacyTrashConflictObservation(independentlyObserved, independentlyObserved));
            },
            PrepareReturn = (entry, name, _) =>
            {
                Assert.Same(conflict, entry);
                Assert.Equal(target.Name, name);
                return Task.FromResult(preview);
            },
            Return = (approval, _) =>
            {
                submitted = approval;
                shownEntry = conflict with
                {
                    DisplacedLocation = target, RecoveryReason = LegacyTrashRecoveryReason.Returned, RecoveryRevision = 4
                };
                return Task.CompletedTask;
            }
        };
        Window owner = OpenOwner();
        using var dialog = new LegacyTrashWindow(actions) { Classes = { MotionPolicy.OffClass } };
        try
        {
            Task shown = dialog.ShowDialog(owner);
            Button returnButton = Find<Button>(dialog, "LegacyTrashReturn");
            await BooruTestSupport.WaitAsync(() => returnButton.IsEffectivelyVisible && returnButton.IsEffectivelyEnabled, "returnable conflict");
            ContextGestures.Settle(dialog);
            Assert.False(Find<Button>(dialog, "LegacyTrashRestore").IsVisible);
            Assert.False(Find<Button>(dialog, "LegacyTrashPurge").IsVisible);
            Assert.True(Find<TextBlock>(dialog, "LegacyTrashPurgeUnavailable").IsVisible);
            Expander details = Find<Expander>(dialog, "LegacyTrashRecoveryDetails");
            Assert.False(details.IsExpanded);
            Assert.Null(details.Content);
            details.IsExpanded = true;
            dialog.UpdateLayout();
            string occupiedLabel = Texts.T(independentlyObserved ? "legacyTrash.blockedFile" : "legacyTrash.recordedReturnPath");
            await BooruTestSupport.WaitAsync(() => AutomationProperties.GetName(Find<SelectableTextBlock>(dialog,
                "LegacyTrashBlockedPath")) == occupiedLabel, "the current observations apply only to this conflict");
            Assert.Equal(Texts.T("legacyTrash.returnChoose"), returnButton.Content);
            Assert.Equal(Path.Combine(blocked.AbsoluteDirectory, blocked.Name),
                Find<SelectableTextBlock>(dialog, "LegacyTrashBlockedPath").Text);
            Assert.Equal(blocked.Name, Find<TextBlock>(dialog, "LegacyTrashRetainedName").Text);
            SelectableTextBlock candidate = Find<SelectableTextBlock>(dialog, "LegacyTrashCandidatePath");
            dialog.UpdateLayout();
            Assert.True(candidate.IsEffectivelyVisible && candidate.Bounds.Height > 0);
            Assert.Equal(preview.SourcePath, candidate.Text);
            Assert.Equal(Texts.T(independentlyObserved ? "legacyTrash.retainedFile" : "legacyTrash.candidatePath"),
                AutomationProperties.GetName(candidate));
            Assert.Contains(identity.FileId, Find<SelectableTextBlock>(dialog, "LegacyTrashCandidateIdentity").Text);
            details.IsExpanded = false;

            Window confirmation = await ReviewReturnAsync();
            Escape(confirmation);
            await BooruTestSupport.WaitAsync(() => returnButton.IsEffectivelyEnabled, "cancelled return confirmation");
            Assert.Null(submitted);

            confirmation = await ReviewReturnAsync();
            Click(Find<Button>(confirmation, "LegacyTrashReturnAccept"));
            await BooruTestSupport.WaitAsync(() => submitted != null && !returnButton.IsVisible
                && Find<Button>(dialog, "LegacyTrashClose").IsEffectivelyEnabled, "recorded alternate return");
            Assert.Same(preview, submitted);
            details.IsExpanded = true;
            dialog.UpdateLayout();
            Assert.Equal(preview.TargetPath, Find<SelectableTextBlock>(dialog, "LegacyTrashCandidatePath").Text);
            Click(Find<Button>(dialog, "LegacyTrashClose"));
            await shown;

            async Task<Window> ReviewReturnAsync()
            {
                Click(returnButton);
                Window chooser = await PromptAsync(dialog, "LegacyTrashReturnNameDialog");
                Assert.Equal(conflict.Snapshot.Original.AbsoluteDirectory,
                    Find<SelectableTextBlock>(chooser, "LegacyTrashReturnFolder").Text);
                Find<TextBox>(chooser, "LegacyTrashReturnName").Text = target.Name;
                Button review = Find<Button>(chooser, "LegacyTrashReturnReview");
                await BooruTestSupport.WaitAsync(() => review.IsEffectivelyEnabled, "name ready for review");
                Click(review);
                Window prompt = await PromptAsync(dialog, "LegacyTrashReturnConfirm");
                Assert.Equal(preview.SourcePath, Find<SelectableTextBlock>(prompt, "LegacyTrashReturnSource").Text);
                SelectableTextBlock destination = Find<SelectableTextBlock>(prompt, "LegacyTrashReturnTarget");
                prompt.UpdateLayout();
                Assert.True(destination.IsEffectivelyVisible && destination.Bounds.Height > 0);
                Assert.Equal(preview.TargetPath, destination.Text);
                Expander returnDetails = Find<Expander>(prompt, "LegacyTrashReturnDetails");
                Assert.False(returnDetails.IsExpanded);
                returnDetails.IsExpanded = true;
                prompt.UpdateLayout();
                Assert.Contains(identity.FileId, Find<SelectableTextBlock>(prompt, "LegacyTrashReturnIdentity").Text);
                return prompt;
            }
        }
        finally { owner.Close(); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RecheckFindsTheAlreadyReturnedFileThroughTheRealJournal(bool returnConflict)
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) return;
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using var temp = new TempDirectory();
            string directory = ProfileDirectoryIdentity.ResolvePhysicalDirectory(temp.Path).Path;
            string profile = Path.Combine(directory, "profile");
            string root = Path.Combine(directory, "legacy-downloads");
            string originalDirectory = Directory.CreateDirectory(Path.Combine(root, "thread")).FullName;
            new Config { DownloadPath = root, FirstRunSetupVersion = 1, Language = "en", SaveUrlsOnExit = false }.SaveConfig(profile);

            var original = new LegacyTrashLocation(originalDirectory, LegacyMediaPosixFile.CaptureDirectoryToken(originalDirectory), "photo.png");
            string originalPath = Path.Combine(originalDirectory, original.Name);
            byte[] contents = [24, 72, 114];
            File.WriteAllBytes(originalPath, contents);
            LegacyTrashEntryObservation displaced = LegacyMediaPosixFile.Inspect(original);
            LegacyTrashObjectId archivedIdentity = Assert.IsType<LegacyTrashObjectId>(displaced.Identity) with { FileId = "previous-original" };
            string rootIdentity = LegacyMediaPosixFile.CaptureDirectoryToken(root);
            Guid id = Guid.NewGuid();
            string stageName = LegacyTrashEntry.StageNamePrefix + id.ToString("N");
            string stageIdentity = LegacyMediaPosixFile.CreateStageDirectory(root, rootIdentity, stageName);
            var snapshot = new LegacyTrashSnapshot(root, rootIdentity, original, new(archivedIdentity, 2, new string('a', 64), 1));
            var staged = new LegacyTrashLocation(Path.Combine(root, stageName), stageIdentity, "payload");
            string stagePath = Path.Combine(staged.AbsoluteDirectory, staged.Name);
            LegacyTrashRecoveryReason interrupted = returnConflict ? LegacyTrashRecoveryReason.ReturnConflict : LegacyTrashRecoveryReason.Displacement;
            MediaLibraryEntry ownerOccurrence = new(new ResourceId("4chan", "g", "100"), original.Name, 1, DateTimeOffset.UnixEpoch,
                null, null, null, null, null, null, originalDirectory, "asset-" + original.Name, snapshot.Evidence.Sha256,
                snapshot.Evidence.Length, "media-" + original.Name, "original", original.Name, SavedMediaKind.Image,
                MediaLibraryPresence.Present, true, false);
            string ownerRevision = JsonSerializer.Serialize(new LegacyTrashOwner(ownerOccurrence, null, null, new string('b', 64), 0));
            var interruptedRow = new LegacyTrashEntry(id, snapshot, stageIdentity, ownerRevision, [], DateTimeOffset.UtcNow,
                LegacyTrashPhase.RecoveryRequired, interrupted, displaced, staged, RecoveryRevision: 1, DisplacedFrom: original);
            using (ProfileLease lease = ProfileLease.Acquire(profile))
                new LegacyTrashStore(lease).Insert(interruptedRow);

            await using DesktopSessionHost host = new(profile, [],
                updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
            await using var main = new MainWindow(host) { Classes = { MotionPolicy.OffClass } };
            main.Show();
            main.PlatformImpl!.Activated?.Invoke();
            await main.StartupTimingRestoreTask.WaitAsync(TimeSpan.FromSeconds(10));
            Task shown = main.OpenLegacyTrashAsync();
            var dialog = (LegacyTrashWindow)await PromptAsync(main, "LegacyTrashWindow");
            Button recheck = Find<Button>(dialog, "LegacyTrashRecheck");
            await BooruTestSupport.WaitAsync(() => recheck.IsVisible && recheck.IsEffectivelyEnabled, "recheck available on the interrupted row");
            Assert.Equal(interrupted, LegacyTrashStore.FindByOriginalPath(profile, originalPath)?.RecoveryReason);
            ContextGestures.Settle(dialog);
            Expander details = Find<Expander>(dialog, "LegacyTrashRecoveryDetails");
            Assert.False(details.IsExpanded);
            details.IsExpanded = true;
            dialog.UpdateLayout();
            Assert.Equal(stagePath, Find<SelectableTextBlock>(dialog, "LegacyTrashCandidatePath").Text);

            Click(recheck);
            Button close = Find<Button>(dialog, "LegacyTrashClose");
            await BooruTestSupport.WaitAsync(() => !recheck.IsVisible && close.IsEffectivelyEnabled,
                "already-returned journal row shown after recheck");
            Assert.False(details.IsExpanded);
            details.IsExpanded = true;
            dialog.UpdateLayout();
            Assert.Equal(originalPath, Find<SelectableTextBlock>(dialog, "LegacyTrashCandidatePath").Text);
            Assert.False(Find<Button>(dialog, "LegacyTrashReturn").IsVisible);
            Assert.False(Find<Border>(dialog, DialogFrame.ErrorStripName).IsVisible);
            Assert.Equal(LegacyTrashRecoveryReason.MismatchReturned, LegacyTrashStore.FindByOriginalPath(profile, originalPath)?.RecoveryReason);
            Assert.Equal(displaced, LegacyMediaPosixFile.Inspect(original));
            Assert.Equal(contents, File.ReadAllBytes(originalPath));
            Assert.False(File.Exists(stagePath));
            Click(close);
            await shown;
        });
    }

    private static LegacyTrashEntry Entry(string name, LegacyTrashPhase phase)
    {
        string root = Path.GetFullPath("fixture-legacy-root");
        var snapshot = new LegacyTrashSnapshot(root, "root-id", new(Path.Combine(root, "existing"), "directory-id", name),
            new(new("vol-1", "file-1", "creation-1"), 15, new string('a', 64), 1));
        return new(Guid.NewGuid(), snapshot, "stage-id", "owner-revision", [], DateTimeOffset.UtcNow, phase);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void ReleaseOriginalRequiresFreshProofAndExplicitConfirmation(bool verificationFails, bool revalidationFails) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        LegacyTrashEntry settled = Entry("original.bin", LegacyTrashPhase.RecoveryRequired);
        settled = settled with
        {
            RecoveryReason = LegacyTrashRecoveryReason.Returned,
            RecoveryRevision = 7,
            Displaced = new(LegacyTrashEntryKind.Regular, new("vol-1", "other-file", "other-creation")),
            DisplacedLocation = settled.Snapshot.Original with { Name = "alternate.bin" },
            DisplacedFrom = settled.Payload
        };
        var preview = new LegacyTrashReleasePreview(settled.Id, settled.RecoveryRevision, settled.Snapshot, settled.StageIdentity!);
        LegacyTrashReleasePreview? submitted = null;
        bool released = false;
        int checks = 0;
        var actions = ReadOnly(() => released ? [] : [settled]) with
        {
            PrepareReleaseOriginal = (entry, _) =>
            {
                Assert.Same(settled, entry);
                checks++;
                if (verificationFails) throw new LegacyTrashRecoveryRequiredException();
                return Task.FromResult(preview);
            },
            ReleaseOriginal = (approval, _) =>
            {
                submitted = approval;
                if (revalidationFails) throw new LegacyTrashRecoveryRequiredException();
                released = true;
                return Task.CompletedTask;
            }
        };
        Window owner = OpenOwner();
        using var dialog = new LegacyTrashWindow(actions) { Classes = { MotionPolicy.OffClass } };
        try
        {
            Task shown = dialog.ShowDialog(owner);
            Button release = Find<Button>(dialog, "LegacyTrashRelease");
            await BooruTestSupport.WaitAsync(() => release.IsVisible && release.IsEffectivelyEnabled, "original path may be checked for release");
            Assert.Equal(0, checks);
            Click(release);
            if (verificationFails)
            {
                await AssertDialogErrorAsync(dialog, "legacyTrash.releaseUnverified");
                Assert.Equal(1, checks);
                Assert.Empty(dialog.OwnedWindows);
                Assert.Null(submitted);
            }
            else
            {
                Window prompt = await PromptAsync(dialog, "LegacyTrashReleaseConfirm");
                Assert.Equal(1, checks);
                Assert.Equal(settled.OriginalPath, Find<SelectableTextBlock>(prompt, "LegacyTrashReleasePath").Text);
                Assert.Contains(settled.Snapshot.Evidence.Identity.FileId, Find<SelectableTextBlock>(prompt, "LegacyTrashReleaseIdentity").Text);
                Escape(prompt);
                await BooruTestSupport.WaitAsync(() => release.IsEffectivelyEnabled, "release cancelled");
                Assert.Null(submitted);

                Click(release);
                prompt = await PromptAsync(dialog, "LegacyTrashReleaseConfirm");
                Click(Find<Button>(prompt, "LegacyTrashReleaseAccept"));
                Button close = Find<Button>(dialog, "LegacyTrashClose");
                await BooruTestSupport.WaitAsync(() => close.IsEffectivelyEnabled && submitted != null, "release result and refreshed journal");
                Assert.Equal(2, checks);
                Assert.Same(preview, submitted);
                Assert.Equal(!revalidationFails, Find<TextBlock>(dialog, "LegacyTrashEmpty").IsVisible);
                if (revalidationFails)
                    await AssertDialogErrorAsync(dialog, "legacyTrash.releaseUnverified");
                else
                    Assert.False(Find<Border>(dialog, DialogFrame.ErrorStripName).IsVisible);
            }
            Click(Find<Button>(dialog, "LegacyTrashClose"));
            await shown;
        }
        finally { owner.Close(); }
    });

    [Fact]
    public void ParkedBooruDownloadDoesNotLeakItsExistenceAfterLoweringRatingLimit() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var temp = new TempDirectory();
        string root = ProfileDirectoryIdentity.ResolvePhysicalDirectory(temp.Path).Path;
        string profile = Path.Combine(root, "profile"), downloads = Path.Combine(root, "downloads");
        new Config
        {
            DownloadPath = downloads, DownloadsPaused = true, FirstRunSetupVersion = 1, Language = "en",
            SaveUrlsOnExit = false, WorkspaceMode = "Advanced", AutomaticUpdateChecks = false
        }.SaveConfig(profile);

        string explicitPath, generalPath;
        byte[] explicitBytes = [1, 2, 3, 4, 5], generalBytes = [6, 7, 8, 9, 10];
        using (ProfileLease lease = ProfileLease.Acquire(profile))
        {
            lease.Admission.CompleteStartup();
            SetContentCeiling(lease, BooruPostClaimRating.Explicit);
            BooruCatalogStore catalog = new(profile, lease);
            explicitPath = await SeedBooruOriginalAsync(downloads, catalog, "901", "explicit-booru.png",
                BooruPostClaimRating.Explicit, "e", explicitBytes);
            generalPath = await SeedBooruOriginalAsync(downloads, catalog, "902", "general-booru.png",
                BooruPostClaimRating.General, "g", generalBytes);
        }

        await using DesktopSessionHost host = new(profile, [],
            updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
        await using var main = new MainWindow(host)
        {
            Width = 1440, Height = 900, Classes = { MotionPolicy.OffClass },
            ProfileRegistryPath = Path.Combine(root, "profiles.json")
        };
        main.Show();
        main.PlatformImpl!.Activated?.Invoke();
        await main.StartupTimingRestoreTask.WaitAsync(TimeSpan.FromSeconds(10));

        var library = await MediaLibraryIndexBuilder.BuildAsync(host.OpenArchiveReaderAsync, MediaAssetReader.OpenAsync,
            readBooruCatalog: host.ReadBooruCatalog);
        MediaLibraryEntry explicitEntry = Assert.Single(library.Entries, entry => entry.BooruPostId == "901");
        MediaLibraryEntry generalEntry = Assert.Single(library.Entries, entry => entry.BooruPostId == "902");
        await host.ParkLegacyTrashAsync(await host.PrepareLegacyTrashAsync(explicitEntry));
        await host.ParkLegacyTrashAsync(await host.PrepareLegacyTrashAsync(generalEntry));
        Assert.False(File.Exists(explicitPath));
        Assert.False(File.Exists(generalPath));
        IReadOnlyList<LegacyTrashEntry> allParked = await host.ReadLegacyTrashAsync();
        Assert.Equal(2, allParked.Count);
        LegacyTrashEntry explicitParked = Assert.Single(allParked, row => row.OriginalPath == explicitPath);

        SetContentCeiling(host.ProfileLeaseForTests, BooruPostClaimRating.General);

        Task shown = main.OpenLegacyTrashAsync();
        var dialog = (LegacyTrashWindow)await PromptAsync(main, "LegacyTrashWindow");
        ListBox list = Find<ListBox>(dialog, "LegacyTrashEntries");
        TextBlock usage = Find<TextBlock>(dialog, "MediaTrashUsage");
        Button restore = Find<Button>(dialog, "LegacyTrashRestore");
        await BooruTestSupport.WaitAsync(() => usage.IsVisible && restore.IsVisible && restore.IsEffectivelyEnabled,
            "only the allowed Booru entry is shown");
        Assert.Equal(1, list.ItemCount);
        Assert.Equal(Texts.T("mediaTrash.usageOne", SizeText.Format(generalBytes.Length)), usage.Text);
        await BooruTestSupport.WaitAsync(() =>
        {
            dialog.UpdateLayout();
            return dialog.GetVisualDescendants().OfType<Expander>()
                .Any(control => control.Name == "LegacyTrashRecoveryDetails" && control.IsEffectivelyVisible);
        }, "the allowed entry's recovery details");
        Find<Expander>(dialog, "LegacyTrashRecoveryDetails").IsExpanded = true;
        dialog.UpdateLayout();
        Assert.Equal(generalPath, Find<SelectableTextBlock>(dialog, "LegacyTrashOriginalPath").Text);
        Assert.All(dialog.GetVisualDescendants().OfType<TextBlock>(), text =>
        {
            Assert.DoesNotContain("explicit-booru.png", text.Text ?? string.Empty, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(explicitPath, text.Text ?? string.Empty, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(Path.Combine("booru", "901"), text.Text ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        });

        Click(restore);
        Assert.DoesNotContain(dialog.OwnedWindows, child => child.IsVisible);
        await BooruTestSupport.WaitAsync(() => !list.IsVisible && !usage.IsVisible && Find<Button>(dialog, "LegacyTrashClose").IsEffectivelyEnabled,
            "only hidden Booru entry remains after restoring the visible one");
        Assert.Equal(generalBytes, File.ReadAllBytes(generalPath));
        Assert.False(File.Exists(explicitPath));
        Assert.Null(list.SelectedItem);
        Assert.True(Find<TextBlock>(dialog, "LegacyTrashEmpty").IsVisible);
        Assert.False(usage.IsVisible);
        Assert.Null(usage.Text);
        Assert.False(restore.IsVisible);
        Assert.False(Find<Button>(dialog, "LegacyTrashPurge").IsEnabled);
        Assert.DoesNotContain(dialog.GetVisualDescendants().OfType<SelectableTextBlock>(),
            block => block.Name == "LegacyTrashOriginalPath");
        Click(Find<Button>(dialog, "LegacyTrashClose"));
        await shown;

        await Assert.ThrowsAsync<InvalidDataException>(() => host.RestoreLegacyTrashAsync(explicitParked));
        Assert.False(File.Exists(explicitPath));

        SetContentCeiling(host.ProfileLeaseForTests, BooruPostClaimRating.Explicit);
        var (visibleAfterRaise, hiddenAfterRaise) = await host.FilterVisibleLegacyTrashAsync(await host.ReadLegacyTrashAsync());
        Assert.Equal(0, hiddenAfterRaise);
        Assert.Equal(explicitParked.Id, Assert.Single(visibleAfterRaise).Id);
        await host.RestoreLegacyTrashAsync(explicitParked);
        Assert.Equal(explicitBytes, File.ReadAllBytes(explicitPath));
    });

    [Fact]
    public void EmptyRecycleBinExcludesBooruEntriesAboveCurrentContentLimit() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruPostClaim explicitClaim = new("danbooru", "901", BooruPostClaimPresence.Rating,
            Rating: BooruPostClaimRating.Explicit, RawRating: "e");
        BooruCatalogSnapshot catalog = new(BooruCatalogSnapshot.CurrentSchemaVersion,
            [new BooruPostRecord(explicitClaim.SourceId, explicitClaim.PostId, explicitClaim, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch)], []);
        BooruPostClaimRating ceiling = BooruPostClaimRating.Explicit;

        LegacyTrashEntry explicitBooru = EntryWithOwner("explicit-booru.png", LegacyTrashPhase.Parked,
            BooruMediaIdentity.Thread("901"), booruPostId: "901");
        LegacyTrashEntry regularDownload = EntryWithOwner("kept.bin", LegacyTrashPhase.Parked,
            new ResourceId("4chan", "g", "123"));
        var rows = new List<LegacyTrashEntry> { explicitBooru, regularDownload };
        var purged = new List<LegacyTrashEntry>();

        Task<(IReadOnlyList<LegacyTrashEntry> Visible, int Hidden)> FilterVisible(IReadOnlyList<LegacyTrashEntry> entries, CancellationToken _)
        {
            var settings = new BooruContentSettings(ceiling, string.Empty, []);
            var profile = new BooruContentProfileSnapshot(BooruContentProfileState.Ready, settings, new(1, settings));
            var boundary = new MediaContentBoundary(profile.Filter, () => catalog);
            return Task.FromResult(LegacyTrashSelection.FilterByContentBoundary(entries, boundary));
        }

        var actions = ReadOnly(() => rows.ToArray()) with
        {
            Purge = (entry, _, _) =>
            {
                purged.Add(entry);
                rows.Remove(entry);
                return Task.CompletedTask;
            },
            FilterVisible = FilterVisible
        };

        Window owner = OpenOwner();
        using var dialog = new LegacyTrashWindow(actions) { Classes = { MotionPolicy.OffClass } };
        try
        {
            Task shown = dialog.ShowDialog(owner);
            ListBox list = Find<ListBox>(dialog, "LegacyTrashEntries");
            Button emptyBin = Find<Button>(dialog, "LegacyTrashPurge");
            TextBlock usage = Find<TextBlock>(dialog, "MediaTrashUsage");
            await BooruTestSupport.WaitAsync(() => list.ItemCount == 2 && emptyBin.IsEffectivelyEnabled,
                "both parked entries visible under Explicit ceiling");
            Assert.Equal(Texts.T("mediaTrash.usage", 2, SizeText.Format(MediaTrashPolicy.Size(rows))), usage.Text);

            // Lower the ceiling while the dialog is still open, then invoke bulk Empty directly.
            ceiling = BooruPostClaimRating.General;
            Click(emptyBin);
            Window prompt = await PromptAsync(dialog, "LegacyTrashPurgeConfirm");
            AssertPurgePrompt(prompt, regularDownload, all: true);
            Click(Find<Button>(prompt, "LegacyTrashPurgeConfirm.accept"));
            await BooruTestSupport.WaitAsync(() => purged.Count == 1 && !list.IsVisible && !usage.IsVisible
                && Find<Button>(dialog, "LegacyTrashClose").IsEffectivelyEnabled,
                "only allowed entry purged and no hidden counts shown");
            Assert.Same(regularDownload, Assert.Single(purged));
            Assert.Same(explicitBooru, Assert.Single(rows));
            Assert.Null(usage.Text);
            Assert.False(emptyBin.IsEnabled);
            Assert.DoesNotContain(dialog.GetVisualDescendants().OfType<SelectableTextBlock>(),
                block => block.Name == "LegacyTrashOriginalPath");

            // Raise ceiling, open purge confirmation for the Explicit entry, then lower ceiling before accepting.
            ceiling = BooruPostClaimRating.Explicit;
            Click(Find<Button>(dialog, "LegacyTrashRefresh"));
            await BooruTestSupport.WaitAsync(() => list.ItemCount == 1 && emptyBin.IsEffectivelyEnabled,
                "explicit entry visible again after raising ceiling");
            Click(emptyBin);
            prompt = await PromptAsync(dialog, "LegacyTrashPurgeConfirm");
            AssertPurgePrompt(prompt, explicitBooru, all: true);
            ceiling = BooruPostClaimRating.General;
            Click(Find<Button>(prompt, "LegacyTrashPurgeConfirm.accept"));
            await BooruTestSupport.WaitAsync(() => !list.IsVisible && !usage.IsVisible && Find<Button>(dialog, "LegacyTrashClose").IsEffectivelyEnabled,
                "explicit entry skipped on post-confirmation recheck");
            Assert.Single(purged);
            Assert.Same(explicitBooru, Assert.Single(rows));
            Assert.Null(usage.Text);
            Click(Find<Button>(dialog, "LegacyTrashClose"));
            await shown;
        }
        finally { owner.Close(); }
    });

    private static LegacyTrashEntry EntryWithOwner(string name, LegacyTrashPhase phase, ResourceId thread, string? booruPostId = null)
    {
        LegacyTrashEntry baseline = Entry(name, phase);
        MediaLibraryEntry occurrence = new(thread, name, 1, DateTimeOffset.UnixEpoch, null, null, null, null, null, null,
            baseline.Snapshot.Original.AbsoluteDirectory, "asset-" + name, baseline.Snapshot.Evidence.Sha256,
            baseline.Snapshot.Evidence.Length, "media-" + name, "original", name, SavedMediaKind.Image,
            MediaLibraryPresence.Present, true, false) { BooruPostId = booruPostId };
        LegacyTrashOwner owner = new(occurrence, null, booruPostId, new string('b', 64), 0);
        return baseline with { OwnerRevision = JsonSerializer.Serialize(owner) };
    }

    private static void SetContentCeiling(ProfileLease lease, BooruPostClaimRating ceiling)
    {
        BooruContentProfileStore store = new(lease);
        using ProfileAdmissionToken writer = lease.Admission.EnterOrdinaryWriter();
        store.SaveAdmitted(new BooruContentSettings(ceiling, string.Empty, []), store.Load().Revision, writer);
    }

    private static async Task<string> SeedBooruOriginalAsync(string downloadsRoot, BooruCatalogStore catalog, string id,
        string fileName, BooruPostClaimRating rating, string rawRating, byte[] bytes)
    {
        string directory = Path.Combine(downloadsRoot, "booru", id);
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, fileName);
        await File.WriteAllBytesAsync(path, bytes);
        var item = new
        {
            MediaIdentifier = BooruMediaIdentity.MediaIdentifier(id),
            Variant = "original",
            SourceUrl = "https://offline.invalid/booru/" + id,
            FileName = fileName,
            OriginalFileName = fileName,
            Length = bytes.Length,
            Sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)),
            Md5 = Convert.ToBase64String(MD5.HashData(bytes))
        };
        await File.WriteAllTextAsync(Path.Combine(directory, ".meowchan-manifest.json"),
            JsonSerializer.Serialize(new { Version = 1, Entries = new Dictionary<string, object> { [fileName] = item } }));
        MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(directory);
        MediaAssetReference asset = Assert.Single(manifest.GetPage());
        catalog.UpsertPost(new BooruPostClaim("danbooru", id, BooruPostClaimPresence.Rating, Rating: rating, RawRating: rawRating),
            DateTimeOffset.UnixEpoch);
        catalog.LinkLocalAsset("danbooru", id, asset.AssetId, path);
        return path;
    }

    private static LegacyTrashWindow.Actions ReadOnly(Func<IReadOnlyList<LegacyTrashEntry>> read) => new(
        _ => Task.FromResult(read()),
        _ => throw new Xunit.Sdk.XunitException("Unexpected recovery."),
        (_, _) => throw new Xunit.Sdk.XunitException("Unexpected restore."),
        (_, _, _) => throw new Xunit.Sdk.XunitException("Unexpected purge."),
        (_, _, _) => throw new Xunit.Sdk.XunitException("Unexpected return preview."),
        (_, _) => throw new Xunit.Sdk.XunitException("Unexpected return."),
        (_, _) => throw new Xunit.Sdk.XunitException("Unexpected original release preview."),
        (_, _) => throw new Xunit.Sdk.XunitException("Unexpected original release."),
        CanPurge: true,
        InspectConflict: (_, _) => Task.FromResult(default(LegacyTrashConflictObservation)));

    [Fact]
    public void PermanentDeletionUsesOnePromptAndTargetsTheSelectedRow() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        var first = Entry("first.bin", LegacyTrashPhase.Parked);
        var second = Entry("second.bin", LegacyTrashPhase.Parked);
        var rows = new List<LegacyTrashEntry> { first, second };
        var actions = ReadOnly(() => rows.ToArray()) with { Purge = (entry, _, _) =>
        {
            Assert.Same(second, entry);
            Assert.True(rows.Remove(entry));
            return Task.CompletedTask;
        } };
        Window owner = OpenOwner();
        using var dialog = new LegacyTrashWindow(actions) { Classes = { MotionPolicy.OffClass } };
        try
        {
            Task shown = dialog.ShowDialog(owner);
            var list = Find<ListBox>(dialog, "LegacyTrashEntries");
            var delete = Find<Button>(dialog, "MediaTrashPurgeSelected");
            await BooruTestSupport.WaitAsync(() => list.ItemCount == 2 && delete.IsEffectivelyEnabled, "trash ready");
            list.SelectedItem = second;
            Click(delete);
            Window prompt = await PromptAsync(dialog, "LegacyTrashPurgeConfirm");
            AssertPurgePrompt(prompt, second, all: false);
            Assert.Equal(2, rows.Count);
            Click(Find<Button>(prompt, "LegacyTrashPurgeConfirm.accept"));
            await BooruTestSupport.WaitAsync(() => rows.Count == 1 && delete.IsEffectivelyEnabled, "selected file deleted");
            Assert.Same(first, Assert.Single(rows));
            Click(Find<Button>(dialog, "LegacyTrashClose"));
            await shown;
        }
        finally { owner.Close(); }
    });

    [Fact]
    public void EmptyTrashExplainsProtectionUntilProtectedFilesAreIncluded() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        var prompt = MediaTrashPrompt.Build("TrashTest", Texts.T("legacyTrash.title"), null,
            [(5L, TrashProtection.Favorite, null)], emptyBin: true);
        CheckBox include = Assert.IsType<CheckBox>(prompt.Remember);
        string protection = Texts.T("mediaTrash.protectionSummary", Texts.Count("mediaTrash.protectedFavorite", 1, 1));
        Assert.False(prompt.Accept.IsEnabled);
        Assert.Equal(Texts.T("mediaTrash.purgeOnlyProtected"), prompt.Message.Text);
        Assert.Equal(protection, prompt.Detail!.Text);

        include.IsChecked = true;
        Assert.True(prompt.Accept.IsEnabled);
        Assert.Equal(Texts.Count("mediaTrash.purgeMany", 1, 1, SizeText.Format(5)), prompt.Message.Text);
        Assert.Equal(Texts.T("mediaTrash.purgeIrreversibleOne") + Environment.NewLine + protection, prompt.Detail!.Text);

        include.IsChecked = false;
        Assert.False(prompt.Accept.IsEnabled);
        Assert.Equal(Texts.T("mediaTrash.purgeOnlyProtected"), prompt.Message.Text);
        Assert.Equal(protection, prompt.Detail!.Text);
    });

    private static void AssertPurgePrompt(Window prompt, LegacyTrashEntry expected, bool all)
    {
        Assert.Equal(all ? Texts.T("legacyTrash.emptyBin").TrimEnd('…') : Texts.T("legacyTrash.purge"), prompt.Title);
        const string id = "LegacyTrashPurgeConfirm";
        string size = SizeText.Format(expected.Snapshot.Evidence.Length);
        TextBlock message = Find<TextBlock>(prompt, id + ".message");
        Assert.Equal(all ? Texts.Count("mediaTrash.purgeMany", 1, 1, size)
            : Texts.T("mediaTrash.purgeFile", expected.Snapshot.Original.Name, size), message.Text);
        Assert.DoesNotContain(prompt.GetVisualDescendants().OfType<CheckBox>(), control => control.IsVisible);
        Assert.Same(Find<Button>(prompt, id + ".cancel"), prompt.FocusManager?.GetFocusedElement());
        prompt.UpdateLayout();
        Assert.Equal(16, message.TranslatePoint(default, prompt)!.Value.X, 1);
    }

    private static Window OpenOwner()
    {
        var owner = new Window { Width = 900, Height = 750, Classes = { MotionPolicy.OffClass } };
        owner.Show();
        return owner;
    }

    private static void Escape(Window window) => window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });

    private static void Click(Button button)
    {
        Assert.True(button.IsEffectivelyEnabled);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static T Find<T>(Control parent, string id) where T : Control => Assert.Single(parent.GetVisualDescendants().OfType<T>(),
        control => control.Name == id || AutomationProperties.GetAutomationId(control) == id);

    private static async Task AssertDialogErrorAsync(Window dialog, string key)
    {
        Border strip = Find<Border>(dialog, DialogFrame.ErrorStripName);
        // The scroll content can be outside the visual tree while the strip is collapsed.
        await BooruTestSupport.WaitAsync(() => strip.IsEffectivelyVisible, "legacy trash error strip visible for " + key);
        dialog.UpdateLayout();
        TextBlock error = Find<TextBlock>(strip, "LegacyTrashError");
        Assert.True(error.IsEffectivelyVisible);
        Assert.Equal(Texts.T(key), error.Text);
    }

    private static async Task<Window> PromptAsync(Window owner, string id)
    {
        await BooruTestSupport.WaitAsync(() => owner.OwnedWindows.Any(Matches), id);
        return Assert.Single(owner.OwnedWindows, Matches);
        bool Matches(Window window) => window.IsVisible && AutomationProperties.GetAutomationId(window) == id;
    }

    [Fact]
    public void ParkedImageEntryDisplaysDecodedThumbnailAndReleasesCacheLeaseOnClose() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var temp = new TempDirectory();
        byte[] png = EncodeTestPng(24, 18, SKColors.SteelBlue);
        LegacyTrashEntry parked = ParkedEntryOnDisk(temp.Path, "sample-photo.png", png);
        Window owner = OpenOwner();
        using var dialog = new LegacyTrashWindow(ReadOnly(() => [parked])) { Classes = { MotionPolicy.OffClass } };
        try
        {
            Task shown = dialog.ShowDialog(owner);
            await BooruTestSupport.WaitAsync(() => dialog.CurrentPreviewStatusForTests == LegacyTrashWindow.PreviewStatus.Image,
                "parked image preview decoded");
            // A cache hit can finish before ShowDialog has attached its content presenter.
            ContextGestures.Settle(dialog);
            await BooruTestSupport.WaitAsync(() => dialog.GetVisualDescendants().OfType<Border>()
                .Any(control => control.Name == "LegacyTrashPreview" && control.IsEffectivelyVisible && control.Bounds.Width > 0),
                "the decoded preview to be mounted in the trash dialog");
            Border preview = Find<Border>(dialog, "LegacyTrashPreview");
            Image image = Find<Image>(dialog, "LegacyTrashPreviewImage");
            StackPanel placeholder = Find<StackPanel>(dialog, "LegacyTrashPreviewPlaceholder");
            ListBox entries = Find<ListBox>(dialog, "LegacyTrashEntries");
            Button restore = Find<Button>(dialog, "LegacyTrashRestore");
            Button purge = Find<Button>(dialog, "MediaTrashPurgeSelected");
            Assert.Equal("rotate-ccw", IconButtons.KeyOf(restore));
            Assert.Equal("trash-2", IconButtons.KeyOf(purge));
            Assert.Equal("trash-2", IconButtons.KeyOf(Find<Button>(dialog, "LegacyTrashPurge")));
            Assert.Equal("refresh-cw", IconButtons.KeyOf(Find<Button>(dialog, "LegacyTrashRefresh")));
            Assert.Null(IconButtons.KeyOf(Find<Button>(dialog, "LegacyTrashClose")));

            Bitmap shownBitmap = Assert.IsType<Bitmap>(dialog.CurrentPreviewBitmapForTests);
            Assert.Same(shownBitmap, image.Source);
            Assert.True(image.IsVisible);
            Assert.False(placeholder.IsVisible);
            Assert.Equal(Texts.T("legacyTrash.preview", "sample-photo.png"), AutomationProperties.GetName(preview));
            Assert.False(preview.Focusable);
            Assert.False(preview.IsTabStop);
            await BooruTestSupport.WaitAsync(() => entries.IsKeyboardFocusWithin, "initial focus on the trash entries");
            Assert.True(restore.IsVisible && restore.IsEffectivelyEnabled);
            Assert.True(purge.IsVisible && purge.IsEffectivelyEnabled);
            Assert.True(MediaTileThumbnails.Cache.LeasesOf(shownBitmap) >= 1);

            Click(Find<Button>(dialog, "LegacyTrashClose"));
            await shown;
            Assert.Equal(0, MediaTileThumbnails.Cache.LeasesOf(shownBitmap));
        }
        finally { owner.Close(); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ParkedEntryActionsStayRightAlignedBelowScrollableDetails(bool minimumSize) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var temp = new TempDirectory();
        LegacyTrashEntry parked = ParkedEntryOnDisk(temp.Path, "sample.png", EncodeTestPng(24, 18, SKColors.SteelBlue));
        Window owner = OpenOwner();
        using var dialog = new LegacyTrashWindow(ReadOnly(() => [parked])) { Classes = { MotionPolicy.OffClass } };
        Size size = minimumSize ? new Size(dialog.MinWidth, dialog.MinHeight) : new Size(768, 648);
        dialog.Width = size.Width;
        dialog.Height = size.Height;
        try
        {
            Task shown = dialog.ShowDialog(owner);
            Button restore = Find<Button>(dialog, "LegacyTrashRestore");
            Button purge = Find<Button>(dialog, "MediaTrashPurgeSelected");
            await BooruTestSupport.WaitAsync(() => restore.IsEffectivelyVisible && restore.IsEffectivelyEnabled,
                "parked entry actions available");
            dialog.UpdateLayout();
            Assert.Equal(size, dialog.ClientSize);

            var scroll = Find<ScrollViewer>(dialog, "LegacyTrashDetailScroll");
            var expander = Find<Expander>(dialog, "LegacyTrashRecoveryDetails");
            var refresh = Find<Button>(dialog, "LegacyTrashRefresh");
            Assert.True(scroll.ClipToBounds);
            AssertActionLayout();

            if (minimumSize)
            {
                scroll.ScrollToEnd();
                dialog.UpdateLayout();
            }
            Assert.True(InDialog(scroll).Contains(InDialog(expander)));

            expander.IsExpanded = true;
            ContextGestures.Settle(dialog);
            var originalPath = Find<SelectableTextBlock>(expander, "LegacyTrashOriginalPath");
            originalPath.BringIntoView();
            ContextGestures.Settle(dialog);
            Rect pathRect = InDialog(originalPath);
            Rect viewport = InDialog(scroll);
            Assert.True(pathRect.Height > 0 && viewport.Contains(pathRect), $"Original path {pathRect} is outside viewport {viewport}.");
            AssertActionLayout();

            Click(Find<Button>(dialog, "LegacyTrashClose"));
            await shown;

            Rect InDialog(Control control) => new(control.TranslatePoint(default, dialog)!.Value, control.Bounds.Size);

            void AssertActionLayout()
            {
                Rect viewport = InDialog(scroll), restoreRect = InDialog(restore), purgeRect = InDialog(purge);
                Assert.True(viewport.Height > 0 && restoreRect.Height > 0 && purgeRect.Height > 0);
                Assert.Equal(viewport.Right, purgeRect.Right, 1);
                Assert.Equal(WorkspaceMetrics.Space8, purgeRect.Left - restoreRect.Right, 1);
                Assert.Equal(purgeRect.Top, restoreRect.Top, 1);
                Assert.Equal(WorkspaceMetrics.Space8, restoreRect.Top - viewport.Bottom, 1);
                Assert.True(Math.Max(restoreRect.Bottom, purgeRect.Bottom) < InDialog(refresh).Top);
            }
        }
        finally { owner.Close(); }
    });

    [Fact]
    public void WideTrashDetailKeepsItsHeightWhenTheSelectionChanges() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var temp = new TempDirectory();
        byte[] png = EncodeTestPng(48, 36, SKColors.SteelBlue);
        var present = ParkedEntryOnDisk(temp.Path, "present.png", png, deletedAt: DateTimeOffset.UtcNow);
        var missing = ParkedEntryOnDisk(temp.Path, "missing.png", png, deletedAt: DateTimeOffset.UtcNow.AddMinutes(-1), writePayload: false);
        Window owner = OpenOwner();
        using var dialog = new LegacyTrashWindow(ReadOnly(() => [present, missing]))
        {
            Width = 960, Height = 760, Classes = { MotionPolicy.OffClass }
        };
        try
        {
            Task shown = dialog.ShowDialog(owner);
            var list = Find<ListBox>(dialog, "LegacyTrashEntries");
            await BooruTestSupport.WaitAsync(() => list.ItemCount == 2, "both trash rows");
            var scroll = Find<ScrollViewer>(dialog, "LegacyTrashDetailScroll");

            list.SelectedItem = present;
            await BooruTestSupport.WaitAsync(() => dialog.CurrentPreviewStatusForTests == LegacyTrashWindow.PreviewStatus.Image,
                "the existing trash image");
            ContextGestures.Settle(dialog);
            Size before = scroll.Bounds.Size;
            Assert.True(before.Height > 0);
            Assert.Equal(200, Find<Border>(dialog, "LegacyTrashPreview").Bounds.Width);

            list.SelectedItem = missing;
            await BooruTestSupport.WaitAsync(() => dialog.CurrentPreviewStatusForTests == LegacyTrashWindow.PreviewStatus.Missing,
                "the missing trash image state");
            ContextGestures.Settle(dialog);
            var recovery = Find<Expander>(dialog, "LegacyTrashRecoveryDetails");
            Assert.True(recovery.IsEffectivelyVisible);
            recovery.IsExpanded = true;
            ContextGestures.Settle(dialog);
            Assert.Equal(before, scroll.Bounds.Size);
            if (Environment.GetEnvironmentVariable("MEOWCHAN_CAPTURE_TRASH_DETAIL") is { Length: > 0 } directory)
            {
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                BooruComponentDispatcher.DrainJobs();
                using WriteableBitmap frame = dialog.CaptureRenderedFrame()
                    ?? throw new InvalidOperationException("The trash dialog did not render a frame.");
                frame.Save(Path.Combine(directory, "trash-stable-detail.png"), PngBitmapEncoderOptions.Default);
            }

            Click(Find<Button>(dialog, "LegacyTrashClose"));
            await shown;
        }
        finally { owner.Close(); }
    });

    [Theory]
    [InlineData(2)]
    [InlineData(40)]
    public void ParkedPreviewChangesSizeWithoutReplacingItsBitmapOrClippingActions(int count) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using var temp = new TempDirectory();
            var parked = ParkedEntryOnDisk(temp.Path, "small.png", EncodeTestPng(48, 36, SKColors.SteelBlue));
            LegacyTrashEntry[] rows = [parked, .. Enumerable.Range(1, count - 1).Select(_ => parked with { Id = Guid.NewGuid() })];
            Window owner = OpenOwner();
            using var dialog = new LegacyTrashWindow(ReadOnly(() => rows)) { Width = 760, Height = 640, Classes = { MotionPolicy.OffClass } };
            try
            {
                Task shown = dialog.ShowDialog(owner);
                var list = Find<ListBox>(dialog, "LegacyTrashEntries");
                await BooruTestSupport.WaitAsync(() => list.ItemCount == count, "trash rows loaded");
                list.SelectedItem = parked;
                await BooruTestSupport.WaitAsync(() => dialog.CurrentPreviewStatusForTests == LegacyTrashWindow.PreviewStatus.Image,
                    "small image decoded");
                Bitmap bitmap = Assert.IsType<Bitmap>(dialog.CurrentPreviewBitmapForTests);
                var preview = Find<Border>(dialog, "LegacyTrashPreview");
                var image = Find<Image>(dialog, "LegacyTrashPreviewImage");
                var detailScroll = Find<ScrollViewer>(dialog, "LegacyTrashDetailScroll");
                var expander = Find<Expander>(dialog, "LegacyTrashRecoveryDetails");
                var restore = Find<Button>(dialog, "LegacyTrashRestore");
                var purge = Find<Button>(dialog, "MediaTrashPurgeSelected");
                foreach (var (width, height, expectedWidth, expectedHeight) in new[]
                {
                    (760, 640, 200, 150), (639, 560, 128, 96), (640, 559, 128, 96), (640, 560, 200, 150),
                    (480, 400, 96, 72)
                })
                {
                    dialog.PlatformImpl!.Resize(new Size(width, height), WindowResizeReason.User);
                    ContextGestures.Settle(dialog);
                    Assert.Equal(new Size(expectedWidth, expectedHeight), preview.Bounds.Size);
                    Assert.Same(bitmap, dialog.CurrentPreviewBitmapForTests);
                    Assert.True(image.Bounds.Width <= bitmap.Size.Width && image.Bounds.Height <= bitmap.Size.Height);
                    var row = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(0));
                    Assert.True(list.Bounds.Height >= 3 * row.Bounds.Height);
                    expander.BringIntoView();
                    ContextGestures.Settle(dialog);
                    Assert.True(InDialog(detailScroll).Contains(InDialog(expander)));
                    Assert.True(InDialog(restore).Top >= InDialog(detailScroll).Bottom);
                    Assert.True(new Rect(dialog.ClientSize).Contains(InDialog(restore)));
                    Assert.True(new Rect(dialog.ClientSize).Contains(InDialog(purge)));
                }
                Click(Find<Button>(dialog, "LegacyTrashClose"));
                await shown;

                Rect InDialog(Control control) => new(control.TranslatePoint(default, dialog)!.Value, control.Bounds.Size);
            }
            finally { owner.Close(); }
        });

    [Fact]
    public void ProtectedTrashPreviewsNeverOpenThePayloadAndRecheckPrivacyLive() =>
        HiddenShellAndPreferenceFlushTests.RunWithShell(async (host, shell) =>
        {
            using var temp = new TempDirectory();
            LegacyTrashEntry parked = ParkedEntryOnDisk(temp.Path, "protected.mp4", Guid.NewGuid().ToByteArray()) with
            {
                OwnerRevision = EntryWithOwner("protected.mp4", LegacyTrashPhase.Parked,
                    BooruMediaIdentity.Thread("901"), booruPostId: "901").OwnerRevision
            };
            BooruCatalogStore catalog = Assert.IsType<BooruCatalogStore>(host.LocalMediaCatalog);
            catalog.UpsertPost(new BooruPostClaim("danbooru", "901", BooruPostClaimPresence.Rating,
                Rating: BooruPostClaimRating.Explicit, RawRating: "e"), DateTimeOffset.UtcNow);
            BooruContentProfileStore store = new(host.ProfileLeaseForTests);
            void SaveTreatment(BooruPreviewTreatment treatment)
            {
                BooruContentProfileSnapshot snapshot;
                using (ProfileAdmissionToken writer = host.ProfileLeaseForTests.Admission.EnterOrdinaryWriter())
                    snapshot = store.SaveAdmitted(new(BooruPostClaimRating.Explicit, string.Empty, []) { SensitivePreviewTreatment = treatment },
                        store.Load().Revision, writer);
                host.LocalMediaContent.Publish(snapshot);
            }

            SaveTreatment(BooruPreviewTreatment.Hide);
            int decodes = 0;
            byte[] poster = EncodeTestPng(32, 24, SKColors.MediumSeaGreen);
            var actions = ReadOnly(() => [parked]) with
            {
                AllowsPreview = host.AllowsLegacyTrashPreview,
                LocalPreview = shell.LocalMediaPreviewPrivacy.For(LocalPreviewArea.Media)
            };
            using var dialog = new LegacyTrashWindow(actions)
            {
                Classes = { MotionPolicy.OffClass },
                VideoPosterDecoderForTests = (_, _, _) =>
                {
                    Interlocked.Increment(ref decodes);
                    return Task.FromResult<byte[]?>(poster);
                }
            };
            Task shown = dialog.ShowDialog(shell);
            try
            {
                await BooruTestSupport.WaitAsync(() => dialog.CurrentPreviewStatusForTests == LegacyTrashWindow.PreviewStatus.Hidden,
                    "automatically selected private trash entry remains hidden");
                AssertHiddenPreview();
                Assert.Equal(0, Volatile.Read(ref decodes));

                SaveTreatment(BooruPreviewTreatment.Blur);
                Assert.False(host.AllowsLegacyTrashPreview(parked, CancellationToken.None));
                SaveTreatment(BooruPreviewTreatment.Show);
                host.LocalMediaContent.SetPreviewPrivacy(true);
                Assert.False(host.AllowsLegacyTrashPreview(parked, CancellationToken.None));
                host.LocalMediaContent.SetPreviewPrivacy(false);
                dialog.RefreshBooruPreviewPrivacy();
                await BooruTestSupport.WaitAsync(() => dialog.CurrentPreviewStatusForTests == LegacyTrashWindow.PreviewStatus.VideoPoster,
                    "unprotected trash entry shows its decoded poster");
                ContextGestures.Settle(dialog);
                Image image = Find<Image>(dialog, "LegacyTrashPreviewImage");
                Assert.True(image.IsEffectivelyVisible);
                Assert.Same(Assert.IsType<Bitmap>(dialog.CurrentPreviewBitmapForTests), image.Source);
                Assert.False(Find<StackPanel>(dialog, "LegacyTrashPreviewPlaceholder").IsEffectivelyVisible);
                Assert.Equal(1, Volatile.Read(ref decodes));

                shell.LocalMediaPreviewPrivacy.Apply(new Config { LocalMediaPreviewPrivacyEnabled = true, LocalMediaPreviewPrivacyMedia = true });
                Assert.Equal(LegacyTrashWindow.PreviewStatus.Hidden, dialog.CurrentPreviewStatusForTests);
                AssertHiddenPreview();
                Assert.Null(image.Source);
                Assert.Equal(1, Volatile.Read(ref decodes));
            }
            finally
            {
                dialog.Close();
                await shown;
            }

            void AssertHiddenPreview()
            {
                ContextGestures.Settle(dialog);
                Border preview = Find<Border>(dialog, "LegacyTrashPreview");
                TextBlock caption = Find<TextBlock>(preview, "LegacyTrashPreviewPlaceholderText");
                Assert.True(caption.IsEffectivelyVisible);
                Assert.Equal(Texts.T("booru.previewPrivacy.hidden"), caption.Text);
                Assert.Null(dialog.CurrentPreviewBitmapForTests);
                Assert.DoesNotContain(preview.GetVisualDescendants().OfType<Image>(),
                    image => image.Name == "LegacyTrashPreviewImage" && (image.IsEffectivelyVisible || image.Source != null));
            }
        });

    [Fact]
    public void MissingParkedFileShowsPlaceholderEvenWhenThumbnailCacheIsWarm() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var temp = new TempDirectory();
        byte[] png = EncodeTestPng(16, 12, SKColors.CornflowerBlue);
        LegacyTrashEntry missing = ParkedEntryOnDisk(temp.Path, "missing-photo.png", png, writePayload: false);
        string cacheKey = missing.Snapshot.Evidence.Sha256.ToLowerInvariant() + ":" + missing.Snapshot.Evidence.Length;
        using (MemoryStream stream = new(png, writable: false))
        {
            Bitmap? created = new(stream);
            try
            {
                Bitmap warm = MediaTileThumbnails.Cache.Add(cacheKey, created);
                created = null;
                MediaTileThumbnails.Release(warm);
            }
            finally { created?.Dispose(); }
        }
        Assert.True(MediaTileThumbnails.Cache.Contains(cacheKey));

        Window owner = OpenOwner();
        using var dialog = new LegacyTrashWindow(ReadOnly(() => [missing])) { Classes = { MotionPolicy.OffClass } };
        try
        {
            Task shown = dialog.ShowDialog(owner);
            await BooruTestSupport.WaitAsync(() => dialog.CurrentPreviewStatusForTests == LegacyTrashWindow.PreviewStatus.Missing,
                "missing file placeholder shown");
            Image image = Find<Image>(dialog, "LegacyTrashPreviewImage");
            StackPanel placeholder = Find<StackPanel>(dialog, "LegacyTrashPreviewPlaceholder");
            TextBlock caption = Find<TextBlock>(dialog, "LegacyTrashPreviewPlaceholderText");

            Assert.False(image.IsVisible);
            Assert.Null(image.Source);
            Assert.Null(dialog.CurrentPreviewBitmapForTests);
            Assert.True(placeholder.IsVisible);
            Assert.Equal(Texts.T("legacyTrash.previewMissing"), caption.Text);

            string stageDir = Directory.CreateDirectory(Path.Combine(missing.Snapshot.Root, missing.StageName)).FullName;
            File.WriteAllBytes(Path.Combine(stageDir, "payload"), png);
            Click(Find<Button>(dialog, "LegacyTrashRefresh"));
            await BooruTestSupport.WaitAsync(() => dialog.CurrentPreviewStatusForTests == LegacyTrashWindow.PreviewStatus.Image,
                "refresh picks up restored payload file");
            Assert.True(image.IsVisible);
            Assert.NotNull(image.Source);
            Assert.False(placeholder.IsVisible);

            Click(Find<Button>(dialog, "LegacyTrashClose"));
            await shown;
        }
        finally { owner.Close(); }
    });

    [Fact]
    public void MismatchedPayloadAndNonMediaFilesShowUnavailablePlaceholder() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var temp = new TempDirectory();
        byte[] png = EncodeTestPng(16, 12, SKColors.Coral);
        LegacyTrashEntry mismatched = ParkedEntryOnDisk(temp.Path, "tampered.png", png,
            deletedAt: DateTimeOffset.UtcNow, shaOverride: new string('f', 64));
        LegacyTrashEntry document = ParkedEntryOnDisk(temp.Path, "notes.pdf", [1, 2, 3, 4, 5],
            deletedAt: DateTimeOffset.UtcNow.AddMinutes(-1));
        Window owner = OpenOwner();
        using var dialog = new LegacyTrashWindow(ReadOnly(() => [mismatched, document])) { Classes = { MotionPolicy.OffClass } };
        try
        {
            Task shown = dialog.ShowDialog(owner);
            await BooruTestSupport.WaitAsync(() => dialog.CurrentPreviewStatusForTests == LegacyTrashWindow.PreviewStatus.Unavailable,
                "mismatched image payload rejected");
            Border preview = Find<Border>(dialog, "LegacyTrashPreview");
            Image image = Find<Image>(dialog, "LegacyTrashPreviewImage");
            TextBlock caption = Find<TextBlock>(dialog, "LegacyTrashPreviewPlaceholderText");
            Assert.Equal(Texts.T("legacyTrash.preview", "tampered.png"), AutomationProperties.GetName(preview));
            Assert.False(image.IsVisible);
            Assert.Null(image.Source);
            Assert.Equal(Texts.T("legacyTrash.previewUnavailable"), caption.Text);

            ListBox list = Find<ListBox>(dialog, "LegacyTrashEntries");
            list.SelectedItem = document;
            await BooruTestSupport.WaitAsync(() => ReferenceEquals(list.SelectedItem, document)
                && dialog.CurrentPreviewStatusForTests == LegacyTrashWindow.PreviewStatus.Unavailable,
                "non-media payload shows unavailable placeholder");
            Assert.Equal(Texts.T("legacyTrash.preview", "notes.pdf"), AutomationProperties.GetName(preview));
            Assert.False(image.IsVisible);
            Assert.Equal(Texts.T("legacyTrash.previewUnavailable"), caption.Text);

            Click(Find<Button>(dialog, "LegacyTrashClose"));
            await shown;
        }
        finally { owner.Close(); }
    });

    [Fact]
    public void RecheckWaitsForSupersededVideoHandleToClose() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var temp = new TempDirectory();
        LegacyTrashEntry video = ParkedEntryOnDisk(temp.Path, "drain.mp4", Guid.NewGuid().ToByteArray());
        LegacyTrashEntry interrupted = ParkedEntryOnDisk(temp.Path, "interrupted.png", [1],
            deletedAt: video.DeletedAt.AddMinutes(-1), writePayload: false) with { Phase = LegacyTrashPhase.Parking };
        TaskCompletionSource<Stream> opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource canceled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        bool recovered = false;
        var actions = ReadOnly(() => [video, interrupted]) with
        {
            Recover = _ =>
            {
                Assert.False(opened.Task.Result.CanRead);
                recovered = true;
                return Task.FromResult<IReadOnlyList<LegacyTrashEntry>>([interrupted]);
            }
        };
        Window owner = OpenOwner();
        using var dialog = new LegacyTrashWindow(actions)
        {
            VideoPosterDecoderForTests = async (stream, _, token) =>
            {
                using var registration = token.Register(() => canceled.TrySetResult());
                opened.TrySetResult(stream);
                await release.Task;
                token.ThrowIfCancellationRequested();
                return null;
            }
        };
        try
        {
            Task shown = dialog.ShowDialog(owner);
            await opened.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Find<ListBox>(dialog, "LegacyTrashEntries").SelectedItem = interrupted;
            await canceled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await BooruTestSupport.WaitAsync(() => dialog.CurrentPreviewStatusForTests == LegacyTrashWindow.PreviewStatus.Unavailable,
                "the replacement preview has finished");
            Button recheck = Find<Button>(dialog, "LegacyTrashRecheck");
            Click(recheck);
            await Task.Delay(650); // The former 500 ms drain would let recovery run while this handle is open.
            Assert.False(recovered);
            Assert.False(recheck.IsEnabled);
            release.TrySetResult();
            await BooruTestSupport.WaitAsync(() => recovered && recheck.IsEnabled, "recovery after the video handle closes");
            Click(Find<Button>(dialog, "LegacyTrashClose"));
            await shown;
        }
        finally
        {
            release.TrySetResult();
            owner.Close();
        }
    });

    [Fact]
    public void ParkedVideoEntryShowsCachedPosterWithoutPlayerAndFallsBackWhenPosterUnavailable() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var temp = new TempDirectory();
        string posterCache = Path.Combine(temp.Path, "cache", VideoPosterCache.DirectoryName);
        Directory.CreateDirectory(posterCache);
        byte[] videoBytes = [0x1A, 0x45, 0xDF, 0xA3, 0x01, 0x02, 0x03, 0x04];
        LegacyTrashEntry withPoster = ParkedEntryOnDisk(temp.Path, "clip.webm", videoBytes, deletedAt: DateTimeOffset.UtcNow);
        byte[] posterPng = EncodeTestPng(32, 24, SKColors.MediumSeaGreen);
        File.WriteAllBytes(Path.Combine(posterCache, withPoster.Snapshot.Evidence.Sha256.ToLowerInvariant() + ".png"), posterPng);
        LegacyTrashEntry withoutPoster = ParkedEntryOnDisk(temp.Path, "no-frame.mp4", [0x00, 0x00, 0x00, 0x18, 0x66, 0x74, 0x79, 0x70],
            deletedAt: DateTimeOffset.UtcNow.AddMinutes(-1));

        var actions = ReadOnly(() => [withPoster, withoutPoster]) with { PosterCacheDirectory = posterCache };
        Window owner = OpenOwner();
        using var dialog = new LegacyTrashWindow(actions)
        {
            Classes = { MotionPolicy.OffClass },
            VideoPosterDecoderForTests = (_, _, _) => Task.FromResult<byte[]?>(null)
        };
        try
        {
            Task shown = dialog.ShowDialog(owner);
            await BooruTestSupport.WaitAsync(() => dialog.CurrentPreviewStatusForTests == LegacyTrashWindow.PreviewStatus.VideoPoster,
                "cached video poster shown");
            Image image = Find<Image>(dialog, "LegacyTrashPreviewImage");
            MediaBadgeView badges = Find<MediaBadgeView>(dialog, "LegacyTrashPreviewBadges");
            Bitmap posterBitmap = Assert.IsType<Bitmap>(dialog.CurrentPreviewBitmapForTests);
            Assert.Same(posterBitmap, image.Source);
            Assert.True(image.IsVisible);
            Assert.Equal(MediaBadgeKind.Video, badges.State.Kind);
            Assert.DoesNotContain(badges.Plan.Badges, placed => placed.Badge.Id == MediaBadgeId.PlayMark);

            ListBox list = Find<ListBox>(dialog, "LegacyTrashEntries");
            list.SelectedItem = withoutPoster;
            await BooruTestSupport.WaitAsync(() => dialog.CurrentPreviewStatusForTests == LegacyTrashWindow.PreviewStatus.VideoUnavailable,
                "video without poster falls back to placeholder");
            Assert.Equal(0, MediaTileThumbnails.Cache.LeasesOf(posterBitmap));
            Assert.False(image.IsVisible);
            Assert.Equal(Texts.T("legacyTrash.previewVideoUnavailable"), Find<TextBlock>(dialog, "LegacyTrashPreviewPlaceholderText").Text);

            Click(Find<Button>(dialog, "LegacyTrashClose"));
            await shown;
        }
        finally { owner.Close(); }
    });

    [Fact]
    public void NarrowWindowAdaptsPreviewLayoutAndSelectionSwitchReleasesLeaseWithoutStealingFocus() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var temp = new TempDirectory();
        byte[] png = EncodeTestPng(20, 15, SKColors.Goldenrod);
        LegacyTrashEntry present = ParkedEntryOnDisk(temp.Path, "first.png", png, deletedAt: DateTimeOffset.UtcNow);
        LegacyTrashEntry missing = ParkedEntryOnDisk(temp.Path, "second.png", png, deletedAt: DateTimeOffset.UtcNow.AddMinutes(-1), writePayload: false);
        Window owner = OpenOwner();
        using var dialog = new LegacyTrashWindow(ReadOnly(() => [present, missing]))
        {
            Classes = { MotionPolicy.OffClass },
            Width = 480,
            Height = 400
        };
        try
        {
            Task shown = dialog.ShowDialog(owner);
            await BooruTestSupport.WaitAsync(() => dialog.CurrentPreviewStatusForTests == LegacyTrashWindow.PreviewStatus.Image,
                "narrow dialog preview loaded");
            Border preview = Find<Border>(dialog, "LegacyTrashPreview");
            Grid header = Find<Grid>(dialog, "LegacyTrashDetailHeader");
            Control details = (Control)header.Children[1];
            ListBox entries = Find<ListBox>(dialog, "LegacyTrashEntries");
            Bitmap firstBitmap = Assert.IsType<Bitmap>(dialog.CurrentPreviewBitmapForTests);

            Assert.Equal(96, preview.Width);
            Assert.Equal(72, preview.Height);
            Assert.Equal(1, Grid.GetColumn(details));
            Assert.Equal(0, Grid.GetRow(details));
            await BooruTestSupport.WaitAsync(() => entries.IsKeyboardFocusWithin, "initial focus on the narrow trash entries");

            entries.SelectedItem = missing;
            await BooruTestSupport.WaitAsync(() => dialog.CurrentPreviewStatusForTests == LegacyTrashWindow.PreviewStatus.Missing,
                "selection switch updates preview to missing placeholder");
            Assert.Equal(0, MediaTileThumbnails.Cache.LeasesOf(firstBitmap));
            Assert.True(entries.IsFocused || entries.IsKeyboardFocusWithin);

            dialog.MinWidth = 360;
            dialog.Width = 380;
            Dispatcher.UIThread.RunJobs();
            dialog.UpdateLayout();
            await BooruTestSupport.WaitAsync(() => Grid.GetRow(details) == 1 && Grid.GetColumn(details) == 0,
                "ultra-narrow dialog stacks preview above details");

            Escape(dialog);
            await shown;
        }
        finally { owner.Close(); }
    });

    [Fact]
    public void PreviewTextsExistInEnglishGermanAndEveryBundledLanguagePack()
    {
        string[] previewKeys =
        [
            "legacyTrash.preview",
            "legacyTrash.previewLoading",
            "legacyTrash.previewMissing",
            "legacyTrash.previewUnavailable",
            "legacyTrash.previewVideoUnavailable"
        ];
        string previous = Texts.Language;
        try
        {
            Texts.Initialize();
            foreach (string key in previewKeys)
            {
                var entry = Assert.Single(LegacyTrashCatalog.Entries, row => row.Key == key);
                Texts.SetLanguage("en");
                Assert.Equal(entry.English, Texts.T(key));
                Texts.SetLanguage("de");
                Assert.Equal(entry.German, Texts.T(key));
                Assert.NotEqual(entry.English, entry.German);
            }

            foreach (string code in Texts.BundledPackCodes())
            {
                using Stream pack = Texts.OpenBundledPack(code);
                using JsonDocument json = JsonDocument.Parse(pack);
                JsonElement strings = json.RootElement.GetProperty("strings");
                Texts.SetLanguage(code);
                foreach (string key in previewKeys)
                {
                    var entry = LegacyTrashCatalog.Entries.Single(row => row.Key == key);
                    Assert.True(strings.TryGetProperty(key, out JsonElement value), $"{code}: {key}");
                    string translated = value.GetString()!;
                    Assert.False(string.IsNullOrWhiteSpace(translated), $"{code}: {key}");
                    Assert.NotEqual(entry.English, translated);
                    Assert.Equal(translated, Texts.T(key));
                    string[] expectedPlaceholders = Regex.Matches(entry.English, @"\{[0-9]+\}").Select(m => m.Value).Order().ToArray();
                    string[] actualPlaceholders = Regex.Matches(translated, @"\{[0-9]+\}").Select(m => m.Value).Order().ToArray();
                    Assert.Equal(expectedPlaceholders, actualPlaceholders);
                }
                string formatted = Texts.T("legacyTrash.preview", "photo.png");
                Assert.Contains("photo.png", formatted, StringComparison.Ordinal);
                Assert.DoesNotContain("{0}", formatted, StringComparison.Ordinal);
            }
        }
        finally { Texts.SetLanguage(previous); }
    }

    [Fact]
    public void LargeDialogFallsBackToCompactLayoutWhenWarningsSqueezeAvailableDetailHeight() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var temp = new TempDirectory();
        LegacyTrashEntry parked = ParkedEntryOnDisk(temp.Path, "large-sample.png", EncodeTestPng(24, 18, SKColors.SteelBlue));
        parked = parked with
        {
            Snapshot = parked.Snapshot with { Evidence = parked.Snapshot.Evidence with { Length = 1024L * 1024 * 1024 } }
        };
        LegacyTrashEntry[] rows = [parked, .. Enumerable.Range(1, 5).Select(_ => parked with { Id = Guid.NewGuid() })];
        FavoriteAssetKey[] pending =
        [
            new(new ResourceId("4chan", "g", "100"), "media-1", "original", new string('a', 64))
        ];
        var actions = ReadOnly(() => rows) with
        {
            ReadPolicy = () => new MediaTrashPolicy(0, 1, 80),
            Restore = (_, _) => throw new LegacyTrashNameConflictException(),
            Migration = new LegacyTrashWindow.MigrationActions(
                _ => Task.FromResult<IReadOnlyList<FavoriteAssetKey>>(pending),
                (_, _) => Task.CompletedTask,
                (_, _) => throw new NotSupportedException(),
                (_, _, _) => throw new NotSupportedException())
        };
        Window owner = OpenOwner();
        using var dialog = new LegacyTrashWindow(actions) { Width = 640, Height = 560, Classes = { MotionPolicy.OffClass } };
        try
        {
            Task shown = dialog.ShowDialog(owner);
            Button restore = Find<Button>(dialog, "LegacyTrashRestore");
            Button purge = Find<Button>(dialog, "MediaTrashPurgeSelected");
            await BooruTestSupport.WaitAsync(() => restore.IsEffectivelyVisible && restore.IsEffectivelyEnabled,
                "squeezed trash actions available");
            Click(restore);
            await AssertDialogErrorAsync(dialog, "legacyTrash.nameConflict");
            ContextGestures.Settle(dialog);

            Border preview = Find<Border>(dialog, "LegacyTrashPreview");
            ScrollViewer scroll = Find<ScrollViewer>(dialog, "LegacyTrashDetailScroll");
            Expander expander = Find<Expander>(dialog, "LegacyTrashRecoveryDetails");
            Button refresh = Find<Button>(dialog, "LegacyTrashRefresh");

            Assert.True(Find<TextBlock>(dialog, "MediaTrashSizeWarning").IsEffectivelyVisible);
            Assert.True(Find<Button>(dialog, "MediaTrashSwitchList").IsEffectivelyVisible);
            Assert.Equal(new Size(128, 96), preview.Bounds.Size);
            Assert.True(scroll.Bounds.Height >= 40, $"Detail scroll height {scroll.Bounds.Height} collapsed under banners.");
            AssertActionsAboveFooter();

            expander.IsExpanded = true;
            ContextGestures.Settle(dialog);
            SelectableTextBlock originalPath = Find<SelectableTextBlock>(expander, "LegacyTrashOriginalPath");
            originalPath.BringIntoView();
            ContextGestures.Settle(dialog);
            Assert.True(InDialog(scroll).Contains(InDialog(originalPath)));
            AssertActionsAboveFooter();

            Click(Find<Button>(dialog, "LegacyTrashClose"));
            await shown;

            Rect InDialog(Control control) => new(control.TranslatePoint(default, dialog)!.Value, control.Bounds.Size);

            void AssertActionsAboveFooter()
            {
                Rect viewport = InDialog(scroll), restoreRect = InDialog(restore), purgeRect = InDialog(purge);
                Assert.True(viewport.Height >= 40 && restoreRect.Height > 0 && purgeRect.Height > 0);
                Assert.True(new Rect(dialog.ClientSize).Contains(restoreRect));
                Assert.True(new Rect(dialog.ClientSize).Contains(purgeRect));
                Assert.Equal(viewport.Right, purgeRect.Right, 1);
                Assert.Equal(WorkspaceMetrics.Space8, restoreRect.Top - viewport.Bottom, 1);
                Assert.True(Math.Max(restoreRect.Bottom, purgeRect.Bottom) < InDialog(refresh).Top);
            }
        }
        finally { owner.Close(); }
    });

    [Theory]
    [InlineData("de", false)]
    [InlineData("ru", false)]
    [InlineData("fr", false)]
    [InlineData("pl", false)]
    [InlineData("ru", true)]
    [InlineData("de", true)]
    public void MultiRowEntryActionsStayRightAlignedAboveFooterWithUsableScrollViewport(string language, bool minimumSize) =>
        CheckEntryActions(language, minimumSize, longPath: false);

    [Fact]
    public void EveryLineOfALongOriginalPathCanBeScrolledIntoViewAtMinimumSize() =>
        CheckEntryActions("de", minimumSize: true, longPath: true);

    private static void CheckEntryActions(string language, bool minimumSize, bool longPath) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            string previous = Texts.Language;
            Texts.Initialize();
            Texts.SetLanguage(language);
            using var temp = new TempDirectory();
            LegacyTrashEntry conflict = Entry("conflict-photo.png", LegacyTrashPhase.RecoveryRequired);
            if (longPath)
            {
                var original = conflict.Snapshot.Original;
                string nested = string.Join(Path.DirectorySeparatorChar, Enumerable.Repeat("saved-archive", 24));
                conflict = conflict with { Snapshot = conflict.Snapshot with
                    { Original = original with { AbsoluteDirectory = Path.Combine(original.AbsoluteDirectory, nested) } } };
            }
            LegacyTrashLocation source = new(Path.Combine(conflict.Snapshot.Root, conflict.StageName), "stage-id", "payload");
            var identity = new LegacyTrashObjectId("vol-2", "file-7", "creation-8");
            conflict = conflict with
            {
                RecoveryReason = LegacyTrashRecoveryReason.ReturnConflict,
                RecoveryRevision = 3,
                Displaced = new(LegacyTrashEntryKind.Regular, identity),
                DisplacedLocation = source,
                DisplacedFrom = conflict.Snapshot.Original with { Name = "occupied.png" }
            };
            LegacyTrashEntry parkedOne = ParkedEntryOnDisk(temp.Path, "one.png", EncodeTestPng(24, 18, SKColors.SteelBlue));
            LegacyTrashEntry parkedTwo = ParkedEntryOnDisk(temp.Path, "two.png", EncodeTestPng(24, 18, SKColors.SeaGreen));
            Window owner = OpenOwner();
            using var dialog = new LegacyTrashWindow(ReadOnly(() => [conflict, parkedOne, parkedTwo]))
            {
                Classes = { MotionPolicy.OffClass }
            };
            Size size = minimumSize ? new Size(dialog.MinWidth, dialog.MinHeight) : new Size(768, 648);
            dialog.Width = size.Width;
            dialog.Height = size.Height;
            try
            {
                Task shown = dialog.ShowDialog(owner);
                ListBox list = Find<ListBox>(dialog, "LegacyTrashEntries");
                await BooruTestSupport.WaitAsync(() => list.ItemCount == 3, "conflict and parked entries loaded");
                list.SelectedItems!.Clear();
                list.SelectedItems.Add(conflict);
                list.SelectedItems.Add(parkedOne);
                list.SelectedItems.Add(parkedTwo);
                ContextGestures.Settle(dialog);

                ScrollViewer scroll = Find<ScrollViewer>(dialog, "LegacyTrashDetailScroll");
                Expander expander = Find<Expander>(dialog, "LegacyTrashRecoveryDetails");
                Button refresh = Find<Button>(dialog, "LegacyTrashRefresh");
                Button[] multiActions =
                [
                    Find<Button>(dialog, "LegacyTrashReturn"),
                    Find<Button>(dialog, "LegacyTrashRecheck"),
                    Find<Button>(dialog, "LegacyTrashRestore"),
                    Find<Button>(dialog, "MediaTrashPurgeSelected")
                ];
                Assert.All(multiActions, button => Assert.True(button.IsEffectivelyVisible, $"{language}: {button.Name}"));
                Assert.Contains("2", Assert.IsType<string>(Find<Button>(dialog, "LegacyTrashRestore").Content));
                AssertActionsLayout(multiActions);

                list.SelectedItems.Clear();
                list.SelectedItems.Add(conflict);
                ContextGestures.Settle(dialog);
                Assert.True(expander.IsVisible);
                expander.IsExpanded = true;
                ContextGestures.Settle(dialog);
                SelectableTextBlock originalPath = Find<SelectableTextBlock>(expander, "LegacyTrashOriginalPath");
                ContextGestures.Settle(dialog);
                Assert.Equal(conflict.OriginalPath, originalPath.Text);
                Size pathSize = originalPath.Bounds.Size;
                double height = scroll.Viewport.Height;
                Assert.True(pathSize.Width > 0 && pathSize.Height > 0 && height > 0);
                if (longPath) Assert.True(pathSize.Height > height);
                // A short value must fit in one view. For a taller value, prove full-width
                // visibility of every slice, including the middle of multi-screen paths.
                double step = pathSize.Height <= height ? height : height / 2;
                for (double top = 0; top < pathSize.Height; top += step)
                {
                    Rect part = new(0, top, pathSize.Width, Math.Min(step, pathSize.Height - top));
                    originalPath.BringIntoView(part);
                    ContextGestures.Settle(dialog);
                    Rect visiblePart = new(originalPath.TranslatePoint(part.Position, dialog)!.Value, part.Size);
                    Assert.True(InDialog(scroll).Contains(visiblePart),
                        $"{language} ({minimumSize}): original path section {visiblePart} outside scroll viewport {InDialog(scroll)}.");
                }
                AssertActionsLayout([Find<Button>(dialog, "LegacyTrashReturn"), Find<Button>(dialog, "LegacyTrashRecheck")]);

                Escape(dialog);
                await shown;

                Rect InDialog(Control control) => new(control.TranslatePoint(default, dialog)!.Value, control.Bounds.Size);

                void AssertActionsLayout(Button[] visibleActions)
                {
                    Rect viewport = InDialog(scroll);
                    Assert.True(viewport.Height >= 40, $"{language} ({minimumSize}): detail scroll height {viewport.Height} too small.");
                    double footerTop = InDialog(refresh).Top;
                    foreach (Button action in visibleActions)
                    {
                        Rect box = InDialog(action);
                        Assert.True(box.Width > 0 && box.Height > 0, $"{language}: {action.Name} bounds {box}");
                        Assert.True(new Rect(dialog.ClientSize).Contains(box), $"{language}: {action.Name} clipped {box}");
                        Assert.True(box.Top >= viewport.Bottom + WorkspaceMetrics.Space8 - 1,
                            $"{language}: {action.Name} {box} overlaps detail scroll {viewport}");
                        Assert.True(box.Bottom < footerTop, $"{language}: {action.Name} {box} crosses footer top {footerTop}");
                        Assert.True(box.Right <= viewport.Right + 1, $"{language}: {action.Name} {box} exceeds right edge {viewport.Right}");
                    }
                    double rightmostAction = visibleActions.Max(action => InDialog(action).Right);
                    Assert.Equal(viewport.Right, rightmostAction, 1);
                }
            }
            finally
            {
                owner.Close();
                Texts.SetLanguage(previous);
            }
        });

    private static LegacyTrashEntry ParkedEntryOnDisk(
        string baseDirectory,
        string name,
        byte[] content,
        DateTimeOffset? deletedAt = null,
        bool writePayload = true,
        string? shaOverride = null)
    {
        string root = Directory.CreateDirectory(Path.Combine(baseDirectory, "trash-root")).FullName;
        string originalDir = Directory.CreateDirectory(Path.Combine(root, "existing")).FullName;
        Guid id = Guid.NewGuid();
        string sha = shaOverride ?? Convert.ToHexStringLower(SHA256.HashData(content));
        var snapshot = new LegacyTrashSnapshot(root, "root-id", new(originalDir, "directory-id", name),
            new(new("vol-1", "file-" + id.ToString("N"), "creation-1"), content.Length, sha, 1));
        var entry = new LegacyTrashEntry(id, snapshot, "stage-id", "owner-revision", [],
            deletedAt ?? DateTimeOffset.UtcNow, LegacyTrashPhase.Parked);
        if (writePayload)
        {
            string stageDir = Directory.CreateDirectory(Path.Combine(root, entry.StageName)).FullName;
            File.WriteAllBytes(Path.Combine(stageDir, "payload"), content);
        }
        return entry;
    }

    private static byte[] EncodeTestPng(int width, int height, SKColor color)
    {
        using SKBitmap bitmap = new(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        bitmap.Erase(color);
        using SKImage image = SKImage.FromBitmap(bitmap);
        using SKData data = image.Encode(SKEncodedImageFormat.Png, 90);
        return data.ToArray();
    }
}
