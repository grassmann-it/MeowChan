using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Feedback;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Updates;
using MeowChan.Desktop.WorkViews;
using MeowChan.Favorites;
using MeowChan.FolderSources;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Ratings;
using MeowChan.Storage;
using MeowChan.Tags;
using Microsoft.Data.Sqlite;

using ArchiveCatalog = MeowChan.Archive.ArchiveCatalog;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class MediaTrashWorkflowTests
{
    private static bool SupportsPurge => OperatingSystem.IsWindows() ||
        ((OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) &&
            RuntimeInformation.ProcessArchitecture is Architecture.X64 or Architecture.Arm64);

    public sealed class PurgeFactAttribute : FactAttribute
    {
        public PurgeFactAttribute()
        {
            if (!SupportsPurge) Skip = "Native purge requires Windows or Linux/macOS x64/arm64.";
        }
    }

    public sealed class PurgeTheoryAttribute : TheoryAttribute
    {
        public PurgeTheoryAttribute()
        {
            if (!SupportsPurge) Skip = "Native purge requires Windows or Linux/macOS x64/arm64.";
        }
    }

    public sealed class WindowsPurgeFactAttribute : FactAttribute
    {
        public WindowsPurgeFactAttribute()
        {
            if (!OperatingSystem.IsWindows()) Skip = "Requires native Windows file handling.";
        }
    }

    [PurgeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeletionRechecksTheProfileListAfterApproval(bool alreadyParked)
    {
        using TempDirectory temp = new();
        var (profile, files) = await SeedAsync(temp);
        await using var host = CreateHost(profile);
        await host.StartAsync();
        Assert.True(host.CanPurgeLegacyTrash);
        var occurrence = await host.ResolveGalleryTrashOccurrenceAsync((await ReadGalleryAsync(host))[0], default);
        var preview = await host.PrepareLegacyTrashAsync(occurrence);
        string original = preview.Snapshot.OriginalPath;
        string sibling = files.Single(path => path != original);
        byte[] bytes = File.ReadAllBytes(original), other = File.ReadAllBytes(sibling);
        var favorites = new FavoriteStore(profile, host.ProfileLeaseForTests);
        var key = MediaRejectStore.KeyOf(occurrence)!;
        Assert.True(favorites.SetFavorite(new(key, bytes.Length, occurrence.Name), true));
        var state = ProfileRegistryState.Valid;
        host.ReadKnownTrashProfiles = () => new([], state);
        var parked = alreadyParked ? await host.ParkLegacyTrashAsync(preview) : null;
        string target = parked == null ? original : Path.Combine(parked.Payload.AbsoluteDirectory, parked.Payload.Name);

        TrashProtection approved = await Review();
        Assert.Equal(TrashProtection.Favorite, approved);
        state = ProfileRegistryState.Damaged;
        var refusal = await Assert.ThrowsAsync<LegacyTrashRefusal>(() => Delete(approved));
        Assert.Equal("mediaTrash.profileListUnreadable", refusal.Message);
        Assert.Equal(bytes, File.ReadAllBytes(target));
        Assert.Equal(other, File.ReadAllBytes(sibling));
        Assert.True(favorites.Contains(key));
        if (parked == null)
        {
            Assert.Null(LegacyTrashService.FindByOriginalPath(profile, original));
            Assert.Empty(await host.ReadLegacyTrashAsync());
        }
        else
        {
            Assert.False(File.Exists(original));
            Assert.Equal(parked.Id, Assert.Single(await host.ReadLegacyTrashAsync()).Id);
            Assert.Equal(LegacyTrashPhase.Parked, await host.ReadVisibleLegacyTrashPhaseAsync(parked));
        }

        state = ProfileRegistryState.Valid;
        TrashProtection renewed = await Review();
        Assert.Equal(approved, renewed);
        await Delete(renewed);
        Assert.False(File.Exists(original));
        Assert.False(File.Exists(target));
        Assert.False(favorites.Contains(key));
        Assert.Equal(other, File.ReadAllBytes(sibling));
        Assert.Empty(await host.ReadLegacyTrashAsync());
        Assert.Equal(LegacyTrashPhase.Purged, LegacyTrashService.FindByOriginalPath(profile, original)?.Phase);

        async Task<TrashProtection> Review()
        {
            if (parked == null) return (await host.ReadDirectTrashProtectionAsync(preview, default)).Protection;
            var review = await host.VerifyParkedTrashForPurgeAsync([parked], default);
            Assert.Null(review.Failure);
            var candidate = Assert.Single(review.Candidates);
            Assert.Equal(parked.Id, candidate.Entry.Id);
            return candidate.Protection;
        }

        async Task Delete(TrashProtection consent)
        {
            var entry = parked ?? await host.ParkLegacyTrashAsync(preview, purgeConsent: consent);
            await host.PurgeLegacyTrashAsync(entry, consent: consent);
        }
    }

    [Fact]
    public void ParkingAnArchiveImageKeepsItsSiblingInTheMediaLibrary() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temp = new();
        var (profile, files) = await SeedAsync(temp, fileCount: 1, sameDirectorySibling: true);
        await using var host = CreateHost(profile);
        await using var window = await ShowWindowAsync(host);
        Click(window.FindControl<Button>("MediaNavigationButton")!);
        MediaPage page = Assert.IsType<MediaPage>(window.MediaPageForTests);
        await page.BuildTask;
        await page.PresentTask;
        Assert.Equal(2, page.ShownEntries.Count);
        string parked = Path.GetFileName(files[0]), sibling = Path.GetFileName(files[1]);
        MediaLibraryEntry selected = Assert.Single(page.ShownEntries, entry => entry.Name == parked);

        await window.TrashExistingMediaAsync([selected], () => true, default);
        Assert.False(File.Exists(files[0]));
        var index = Assert.IsType<ArchiveIndexSession>(window.ArchiveIndexForTests);
        MediaLibrarySnapshot fresh = await index.RefreshAsync(force: true);
        Assert.Contains(fresh.Entries, entry => entry.Name == sibling && entry.Presence == MediaLibraryPresence.Present);
        await page.RebuildAsync();
        await page.PresentTask;
        Assert.Equal(sibling, Assert.Single(page.ShownEntries).Name);
    });

    [Theory]
    [InlineData("selection")]
    [InlineData("keyboard")]
    [InlineData("rebound keyboard")]
    [InlineData("toolbar keyboard")]
    [InlineData("context")]
    public void LibraryMovesTheFrozenSelectionAndUndoRestoresIt(string surface) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temp = new();
        var (profile, files) = await SeedAsync(temp);
        await using var host = CreateHost(profile);
        await using var window = await ShowWindowAsync(host);
        Click(window.FindControl<Button>("MediaNavigationButton")!);
        MediaPage page = Assert.IsType<MediaPage>(window.MediaPageForTests);
        await page.BuildTask;
        await page.PresentTask;
        Assert.Equal(2, page.Tiles.Count);
        page.Grid.Selection.SelectRange(0, 1);
        ContextGestures.Settle(window);

        Button direct = Find<Button>(page, "MediaSelectionTrash");
        await BooruTestSupport.WaitAsync(() => direct.IsEffectivelyVisible && direct.IsEffectivelyEnabled,
            "the selected files and their direct trash action");
        Assert.True(direct.IsEffectivelyVisible && direct.IsEffectivelyEnabled);
        Assert.Equal(Texts.T("existingMediaTrash.action"), direct.Content);
        Assert.All(page.SelectedTiles, tile => Assert.True(LegacyTrashSelection.CanOffer(tile.Entry)));
        if (surface == "selection") ContextGestures.Click(direct);
        else
        {
            Control tile = Assert.IsAssignableFrom<Control>(page.Grid.ContainerFromIndex(0));
            if (surface is "keyboard" or "rebound keyboard" or "toolbar keyboard")
            {
                ShortcutBindingsSection previous = ShortcutService.CurrentSection;
                try
                {
                    if (surface is "rebound keyboard" or "toolbar keyboard")
                        ShortcutService.Publish(previous.Set(CommandCatalog.MoveMediaToTrash, [ShortcutGesture.Parse("Primary+Shift+F12")]));
                    KeyGesture gesture = Assert.IsType<KeyGesture>(CommandBindings.Gesture(CommandCatalog.MoveMediaToTrash));
                    var key = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = gesture.Key, KeyModifiers = gesture.KeyModifiers };
                    (surface == "toolbar keyboard" ? direct : tile).RaiseEvent(key);
                    Assert.True(key.Handled);
                }
                finally { ShortcutService.Publish(previous); }
            }
            else
            {
                ContextGestures.MenuKey(tile);
                await BooruTestSupport.WaitAsync(() => page.MediaMenu is { IsOpen: true }, "library context menu");
                MenuItem item = Assert.Single(page.MediaMenu!.Items.OfType<MenuItem>(), item => Equals(item.Tag, CommandCatalog.MoveMediaToTrash));
                Assert.True(item.IsEnabled);
                Assert.Equal(Texts.T("existingMediaTrash.action"), item.Header);
                item.Command!.Execute(null);
                page.MediaMenu.Close();
            }
        }

        Assert.DoesNotContain(window.OwnedWindows, child => child.IsVisible);
        await BooruTestSupport.WaitAsync(() => files.All(file => !File.Exists(file)) && page.ShownEntries.Count == 0,
            "both selected files move and the library is rebuilt");
        Assert.Equal(2, (await host.ReadLegacyTrashAsync()).Count);
        await BooruTestSupport.WaitAsync(() => UndoToast() != null, "undo notification after moving files");
        FeedbackToastContent toast = UndoToast()!;
        Assert.Equal(Texts.T("mediaTrash.moved", files.Length), toast.Message);
        await toast.RunActionAsync();
        await BooruTestSupport.WaitAsync(() => page.ShownEntries.Count == 2, "undo restores the files in the library");
        Assert.All(files, file => Assert.True(File.Exists(file)));
        Assert.Empty(await host.ReadLegacyTrashAsync());

        Button pageMenu = Find<Button>(page, "MediaMore");
        MenuFlyout menu = Assert.IsAssignableFrom<MenuFlyout>(pageMenu.Flyout);
        menu.ShowAt(pageMenu);
        MenuItem openTrash = Assert.Single(menu.Items.OfType<MenuItem>(), item => item.Name == "OpenMediaTrash");
        Assert.Equal(Texts.T("legacyTrash.title"), openTrash.Header);
        Assert.True(openTrash.Command!.CanExecute(null));
        menu.Hide();
        openTrash.Command.Execute(null);
        var bin = await DialogAsync(window, "LegacyTrashWindow");
        await BooruTestSupport.WaitAsync(() => Find<Button>(bin, "LegacyTrashClose").IsEffectivelyEnabled, "trash ready");
        Assert.True(Find<TextBlock>(bin, "LegacyTrashEmpty").IsVisible);
        Click(Find<Button>(bin, "LegacyTrashClose"));

        FeedbackToastContent? UndoToast() => window.GetVisualDescendants().OfType<FeedbackToastContent>()
            .FirstOrDefault(candidate => candidate.ActionButton is { } button && AutomationProperties.GetName(button) == Texts.T("mediaTrash.undo"));
    });

    [Fact]
    public void UndoMarksTheParkedArchiveThreadDirtyEvenDuringManifestBackoff() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temp = new();
        var (profile, files) = await SeedAsync(temp, fileCount: 1);
        await using var host = CreateHost(profile);
        await using var window = await ShowWindowAsync(host);
        Click(window.FindControl<Button>("MediaNavigationButton")!);
        var page = Assert.IsType<MediaPage>(window.MediaPageForTests);
        await page.BuildTask;
        await page.PresentTask;
        MediaLibraryEntry selected = Assert.Single(page.ShownEntries);
        var index = Assert.IsType<ArchiveIndexSession>(window.ArchiveIndexForTests);
        await window.TrashExistingMediaAsync([selected], () => true, default);
        await index.RefreshAsync(force: true);
        var parked = await index.ReconcileAsync();
        Assert.DoesNotContain(parked.Entries, entry => entry.AssetId == selected.AssetId);
        var undo = window.GetVisualDescendants().OfType<FeedbackToastContent>()
            .Single(candidate => candidate.ActionButton is { } button && AutomationProperties.GetName(button) == Texts.T("mediaTrash.undo"));

        await undo.RunActionAsync();

        Assert.True(File.Exists(Assert.Single(files)));
        Assert.Contains((await index.ReconcileAsync(checkExternal: false)).Entries,
            entry => entry.AssetId == selected.AssetId && entry.Presence == MediaLibraryPresence.Present);
    });

    [Fact]
    public void FailedMoveNamesTheFileAndOpensItsDiagnosticWithAWayToTheTrash() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temp = new();
        var (profile, files) = await SeedAsync(temp);
        await using var host = CreateHost(profile);
        await using var window = await ShowWindowAsync(host);
        Click(window.FindControl<Button>("MediaNavigationButton")!);
        var page = Assert.IsType<MediaPage>(window.MediaPageForTests);
        await page.BuildTask;
        await page.PresentTask;
        string filename = Path.GetFileName(files[0]);
        MediaLibraryEntry selected = Assert.Single(page.Tiles, tile => tile.Entry.Name == filename).Entry;
        File.Delete(files[0]);

        await window.TrashExistingMediaAsync([selected], () => true, default);
        TextBlock banner = window.FindControl<TextBlock>("ShellActionError")!;
        Assert.True(banner.IsEffectivelyVisible);
        Assert.Contains(filename, banner.Text);
        Assert.Empty(await host.ReadLegacyTrashAsync());

        Click(window.FindControl<Button>("ShellFeedbackDiagnosticsButton")!);
        await BooruTestSupport.WaitAsync(() =>
        {
            window.UpdateLayout();
            return window.GetVisualDescendants().OfType<DataGrid>().Any(control =>
                control.Name == "SessionFeedbackGrid" && control.IsEffectivelyVisible && control.SelectedItem is SessionFeedback);
        }, "the expanded diagnostics section with its selected feedback entry");
        var grid = Find<DataGrid>(window, "SessionFeedbackGrid");
        var entry = Assert.IsType<SessionFeedback>(grid.SelectedItem);
        Assert.Equal(MainWindow.MediaTrashMoveFailureOperation, entry.Operation);
        Assert.Equal(banner.Text, entry.Summary);
        Assert.False(string.IsNullOrWhiteSpace(entry.Details));
        Assert.True(Find<Expander>(window, "SessionFeedbackSection").IsExpanded);
        Assert.Contains(entry.Details!, Find<TextBox>(window, "SessionFeedbackDetails").Text);

        Click(Find<Button>(window, "OpenTrashFromSessionFeedbackButton"));
        Window bin = await DialogAsync(window, "LegacyTrashWindow");
        Button close = Find<Button>(bin, "LegacyTrashClose");
        await BooruTestSupport.WaitAsync(() => close.IsEffectivelyEnabled, "the trash to finish loading");
        Click(close);
    });

    [Fact]
    public void HeldTrashKeyDoesNotParkTheNewSelectionUntilReleased() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temp = new();
        var (profile, _) = await SeedAsync(temp);
        await using var host = CreateHost(profile);
        await using var window = await ShowWindowAsync(host);
        Click(window.FindControl<Button>("MediaNavigationButton")!);
        var page = Assert.IsType<MediaPage>(window.MediaPageForTests);
        await page.BuildTask;
        await page.PresentTask;

        List<MediaLibraryEntry> targets = new();
        page.AttachMediaTrash(() => Task.CompletedTask, (entries, _, _) =>
        {
            targets.Add(Assert.Single(entries));
            return Task.CompletedTask;
        }, delete: null);
        KeyGesture gesture = Assert.IsType<KeyGesture>(CommandBindings.Gesture(CommandCatalog.MoveMediaToTrash));
        KeyEventArgs Press(Control from, RoutedEvent<KeyEventArgs> route)
        {
            var key = new KeyEventArgs { RoutedEvent = route, Key = gesture.Key, KeyModifiers = gesture.KeyModifiers };
            from.RaiseEvent(key);
            return key;
        }

        page.Grid.SelectedIndex = 0;
        ContextGestures.Settle(window);
        var first = Assert.IsAssignableFrom<Control>(page.Grid.ContainerFromIndex(0));
        Assert.True(Press(first, InputElement.KeyDownEvent).Handled);
        await BooruTestSupport.WaitAsync(() => targets.Count == 1, "first park command");

        page.Grid.SelectedIndex = 1;
        ContextGestures.Settle(window);
        var second = Assert.IsAssignableFrom<Control>(page.Grid.ContainerFromIndex(1));
        Assert.True(Press(second, InputElement.KeyDownEvent).Handled);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Assert.Single(targets);

        Press(second, InputElement.KeyUpEvent);
        Assert.True(Press(second, InputElement.KeyDownEvent).Handled);
        await BooruTestSupport.WaitAsync(() => targets.Count == 2, "park command after key release");
        Assert.NotEqual(targets[0], targets[1]);
        Assert.Equal(Assert.Single(page.SelectedTiles).Entry, targets[1]);
    });

    [PurgeTheory]
    [InlineData("cancel")]
    [InlineData("escape")]
    [InlineData("enter")]
    [InlineData("close")]
    [InlineData("accept")]
    public void MediaContextDeletesOnlyOneConfirmedOriginal(string answer) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temp = new();
        var (profile, files) = await SeedAsync(temp);
        await using var host = CreateHost(profile);
        await using var window = await ShowWindowAsync(host);
        Assert.True(host.CanPurgeLegacyTrash);
        const string id = "ExistingMediaTrashDeleteConfirm";
        Click(window.FindControl<Button>("MediaNavigationButton")!);
        var page = Assert.IsType<MediaPage>(window.MediaPageForTests);
        await page.BuildTask;
        await page.PresentTask;
        page.Grid.SelectedIndex = 0;
        ContextGestures.Settle(window);
        var tile = Assert.IsAssignableFrom<Control>(page.Grid.ContainerFromIndex(0));
        MediaLibraryEntry selected = Assert.Single(page.SelectedTiles).Entry;
        string target = files.Single(file => Path.GetFileName(file) == selected.Name);
        string other = files.Single(file => file != target);
        byte[] targetBytes = await File.ReadAllBytesAsync(target), otherBytes = await File.ReadAllBytesAsync(other);
        ContextGestures.MenuKey(tile);
        await BooruTestSupport.WaitAsync(() => page.MediaMenu is { IsOpen: true }, "single selection menu");
        MenuItem delete = Assert.Single(page.MediaMenu!.Items.OfType<MenuItem>(), item => Equals(item.Tag, MediaPage.DeleteMediaMenuId));
        Assert.True(delete.IsEnabled);
        delete.Command!.Execute(null);
        page.MediaMenu.Close();
        Window prompt = await DialogAsync(window, id);
        Assert.Equal(Texts.T("mediaTrash.purgeFile", Path.GetFileName(target), SizeText.Format(targetBytes.Length)),
            Find<TextBlock>(prompt, id + ".message").Text);
        Assert.Equal(targetBytes, await File.ReadAllBytesAsync(target));
        Assert.Empty(await host.ReadLegacyTrashAsync());
        Assert.Same(Find<Button>(prompt, id + ".cancel"), prompt.FocusManager?.GetFocusedElement());
        Assert.DoesNotContain(prompt.GetVisualDescendants().OfType<CheckBox>(), control => control.IsVisible);

        switch (answer)
        {
            case "cancel": Click(Find<Button>(prompt, id + ".cancel")); break;
            case "escape": prompt.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape }); break;
            case "enter":
                var enter = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter };
                Find<Button>(prompt, id + ".accept").RaiseEvent(enter);
                Assert.True(enter.Handled);
                Assert.True(prompt.IsVisible);
                Assert.Equal(targetBytes, await File.ReadAllBytesAsync(target));
                Assert.Empty(await host.ReadLegacyTrashAsync());
                Click(Find<Button>(prompt, id + ".cancel"));
                break;
            case "close": prompt.Close(); break;
            default: Click(Find<Button>(prompt, id + ".accept")); break;
        }
        await BooruTestSupport.WaitAsync(() => !prompt.IsVisible, "single confirmation closed");
        if (answer == "accept")
        {
            await BooruTestSupport.WaitAsync(() => page.ShownEntries.Count == 1, "direct deletion refreshes the library");
            Assert.False(File.Exists(target));
            Assert.Equal(LegacyTrashPhase.Purged, LegacyTrashService.FindByOriginalPath(profile, target)?.Phase);
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<FeedbackToastContent>(), toast => toast.ActionButton != null);
        }
        else
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Assert.Equal(targetBytes, await File.ReadAllBytesAsync(target));
            Assert.Null(LegacyTrashService.FindByOriginalPath(profile, target));
        }
        Assert.Equal(otherBytes, await File.ReadAllBytesAsync(other));
        Assert.Empty(await host.ReadLegacyTrashAsync());
        Assert.DoesNotContain(window.OwnedWindows, child => child.IsVisible);
    });

    [PurgeTheory]
    [InlineData("single")]
    [InlineData("selection")]
    [InlineData("empty")]
    [InlineData("include-protected")]
    public void TrashDialogDeletesExactlyTheConfirmedPayloads(string mode) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temp = new();
        var (profile, files) = await SeedAsync(temp, fileCount: 3);
        await using var host = CreateHost(profile);
        await using var window = await ShowWindowAsync(host);
        Assert.True(host.CanPurgeLegacyTrash);
        var gallery = await ReadGalleryAsync(host, fileCount: 3);
        List<LegacyTrashEntry> rows = new();
        foreach (var item in gallery)
        {
            var entry = await host.ResolveGalleryTrashOccurrenceAsync(item, default);
            rows.Add(await host.ParkLegacyTrashAsync(await host.PrepareLegacyTrashAsync(entry)));
        }
        var protectedKey = MediaRejectStore.KeyOf(gallery[2])!;
        new FavoriteStore(profile, host.ProfileLeaseForTests).SetFavorite(new(protectedKey, rows[2].Snapshot.Evidence.Length, null), true);
        Task shown = window.OpenLegacyTrashAsync();
        Window trash = await DialogAsync(window, "LegacyTrashWindow");
        ListBox entries = Find<ListBox>(trash, "LegacyTrashEntries");
        Button empty = Find<Button>(trash, "LegacyTrashPurge");
        await BooruTestSupport.WaitAsync(() => entries.ItemCount == 3 && empty.IsEffectivelyEnabled, "trash ready");
        var listed = entries.Items.Cast<LegacyTrashEntry>().ToDictionary(row => row.Id);
        bool isEmpty = mode is "empty" or "include-protected";
        int expectedCount = mode == "single" ? 1 : mode == "include-protected" ? 3 : 2;
        if (!isEmpty)
        {
            entries.SelectedItem = listed[rows[0].Id];
            if (mode == "selection") entries.SelectedItems!.Add(listed[rows[1].Id]);
        }
        Click(isEmpty ? empty : Find<Button>(trash, "MediaTrashPurgeSelected"));
        const string id = "LegacyTrashPurgeConfirm";
        Window prompt = await DialogAsync(trash, id);
        Assert.Same(Find<Button>(prompt, id + ".cancel"), prompt.FocusManager?.GetFocusedElement());
        var footer = Assert.IsType<WrapPanel>(Find<Button>(prompt, id + ".accept").Parent);
        Assert.Same(Find<Button>(prompt, id + ".accept"), footer.Children[^1]);
        Assert.Contains("danger", Find<Button>(prompt, id + ".accept").Classes);
        if (isEmpty)
        {
            CheckBox include = Find<CheckBox>(prompt, id + ".remember");
            Assert.NotEqual(true, include.IsChecked);
            Assert.Equal(Texts.Count("mediaTrash.purgeMany", 2, 2, SizeText.Format(MediaTrashPolicy.Size(rows.Take(2)))),
                Find<TextBlock>(prompt, id + ".message").Text);
            if (mode == "include-protected") include.IsChecked = true;
        }
        if (mode == "single")
        {
            var row = rows[0];
            Assert.Equal(Texts.T("mediaTrash.purgeFile", row.Snapshot.Original.Name, SizeText.Format(row.Snapshot.Evidence.Length)),
                Find<TextBlock>(prompt, id + ".message").Text);
        }
        else
            Assert.Equal(Texts.Count("mediaTrash.purgeMany", expectedCount, expectedCount, SizeText.Format(MediaTrashPolicy.Size(rows.Take(expectedCount)))),
                Find<TextBlock>(prompt, id + ".message").Text);
        if (!isEmpty) entries.SelectedItem = listed[rows[2].Id];
        Click(Find<Button>(prompt, id + ".accept"));
        await BooruTestSupport.WaitAsync(() => Find<Button>(trash, "LegacyTrashClose").IsEffectivelyEnabled
            && entries.ItemCount == 3 - expectedCount, "exact targets purged");
        Assert.All(files, file => Assert.False(File.Exists(file)));
        for (int i = 0; i < rows.Count; i++)
        {
            var entry = LegacyTrashService.FindByOriginalPath(profile, rows[i].OriginalPath);
            Assert.Equal(i < expectedCount ? LegacyTrashPhase.Purged : LegacyTrashPhase.Parked, entry?.Phase);
            Assert.Equal(i >= expectedCount, File.Exists(Path.Combine(rows[i].Payload.AbsoluteDirectory, rows[i].Payload.Name)));
        }
        Assert.Equal(expectedCount != 3, new FavoriteStore(profile, host.ProfileLeaseForTests).Contains(protectedKey));
        Click(Find<Button>(trash, "LegacyTrashClose"));
        await shown;
    });

    [PurgeFact]
    public void SelectionChangeCancelsAConfirmedPurgeWaitingAtTheMutationBoundary() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temp = new();
        var (profile, files) = await SeedAsync(temp);
        await using var host = CreateHost(profile);
        await using var window = await ShowWindowAsync(host);
        Assert.True(host.CanPurgeLegacyTrash);

        Click(window.FindControl<Button>("MediaNavigationButton")!);
        var page = Assert.IsType<MediaPage>(window.MediaPageForTests);
        await page.BuildTask;
        await page.PresentTask;
        using ManualResetEventSlim releaseWorker = new();
        TaskCompletionSource waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<LegacyTrashEntry> stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
        page.AttachMediaTrash(() => Task.CompletedTask, (_, _, _) => Task.CompletedTask, async (entry, _, token) =>
        {
            try
            {
                var parked = await host.ParkLegacyTrashAsync(await host.PrepareLegacyTrashAsync(entry, token), token, purgeConsent: TrashProtection.None);
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => host.PurgeLegacyTrashAsync(parked, token, () =>
                {
                    waiting.TrySetResult();
                    return releaseWorker.Wait(TimeSpan.FromSeconds(10));
                }));
                stopped.TrySetResult(parked);
            }
            catch (Exception error)
            {
                waiting.TrySetException(error);
                stopped.TrySetException(error);
            }
        });
        page.Grid.SelectedIndex = 0;
        ContextGestures.Settle(window);
        var tile = Assert.IsAssignableFrom<Control>(page.Grid.ContainerFromIndex(0));
        ContextGestures.MenuKey(tile);
        await BooruTestSupport.WaitAsync(() => page.MediaMenu is { IsOpen: true }, "single selection menu");
        var delete = Assert.Single(page.MediaMenu!.Items.OfType<MenuItem>(), item => Equals(item.Tag, MediaPage.DeleteMediaMenuId));
        delete.Command!.Execute(null);
        page.MediaMenu.Close();
        try
        {
            await waiting.Task.WaitAsync(TimeSpan.FromSeconds(10));
            page.Grid.SelectedIndex = 1;
        }
        finally { releaseWorker.Set(); }

        LegacyTrashEntry parked = await stopped.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(LegacyTrashPhase.Parked, await host.ReadVisibleLegacyTrashPhaseAsync(parked));
        Assert.True(File.Exists(files.Single(file => file != parked.OriginalPath)));
        await host.RestoreLegacyTrashAsync(parked);
        Assert.All(files, file => Assert.True(File.Exists(file)));
    });

    [Fact]
    public void CapacityStopsTheBatchAndUndoOnlyRestoresTheCommittedPark() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temp = new();
        var (profile, files) = await SeedAsync(temp, capacityGiB: 1);
        await using var host = CreateHost(profile);
        await using var window = await ShowWindowAsync(host);
        Click(window.FindControl<Button>("MediaNavigationButton")!);
        var page = Assert.IsType<MediaPage>(window.MediaPageForTests);
        await page.BuildTask;
        await page.PresentTask;
        var selected = page.Tiles.First().Entry;
        var approved = await host.PrepareLegacyTrashAsync(selected);
        // An interrupted move still reserves capacity. Seed only its journal metadata to avoid creating a GiB-sized test file.
        var snapshot = approved.Snapshot with
        {
            Original = approved.Snapshot.Original with { Name = "interrupted.bin" },
            Evidence = approved.Snapshot.Evidence with { Length = host.Config.TrashPolicy.Capacity - selected.Length!.Value }
        };
        var reservation = new LegacyTrashEntry(Guid.NewGuid(), snapshot, null, approved.Selection.OwnerRevision, [],
            DateTimeOffset.UtcNow, LegacyTrashPhase.Preparing);
        ProfileLease lease = host.ProfileLeaseForTests;
        using (ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter())
            lease.RunStoreWrite(admission, () => { new LegacyTrashStore(lease).Insert(reservation); return true; });
        Assert.Equal(2, page.Tiles.Count);
        page.Grid.Selection.SelectRange(0, 1);
        ContextGestures.Settle(window);
        Button move = Find<Button>(page, "MediaSelectionTrash");
        await BooruTestSupport.WaitAsync(() => page.SelectedTiles.Count() == 2
            && move.IsEffectivelyEnabled && move.IsEffectivelyVisible, "batch command for both files");
        ContextGestures.Click(move);
        // Distinguish the file operation from publishing its undo notification.
        await BooruTestSupport.WaitAsync(() => files.Count(File.Exists) == 1, "exactly one original to leave the library");
        await BooruTestSupport.WaitAsync(() => Undo() != null, "one parked file can be undone after hitting capacity");
        Assert.Equal(Texts.T("mediaTrash.moved", 1), Undo()!.Message);
        LegacyTrashEntry parked = Assert.Single(await host.ReadLegacyTrashAsync(), entry => entry.Phase == LegacyTrashPhase.Parked);
        Assert.Contains(parked.OriginalPath, files);
        Assert.False(File.Exists(parked.OriginalPath));
        Assert.True(File.Exists(files.Single(file => file != parked.OriginalPath)));
        await Undo()!.RunActionAsync();
        Assert.All(files, file => Assert.True(File.Exists(file)));
        Assert.Equal(reservation.Id, Assert.Single(await host.ReadLegacyTrashAsync()).Id);

        FeedbackToastContent? Undo() => window.GetVisualDescendants().OfType<FeedbackToastContent>()
            .FirstOrDefault(candidate => candidate.ActionButton is { } button && AutomationProperties.GetName(button) == Texts.T("mediaTrash.undo"));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GalleryMovesTheDisplayedFileAndLeavesTheOtherOneAlone(bool keyboard) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temp = new();
        var (profile, _) = await SeedAsync(temp);
        await using var host = CreateHost(profile);
        await using var window = await ShowWindowAsync(host);
        GalleryEntry[] entries = await ReadGalleryAsync(host);
        var target = entries[0];
        await window.OpenMediaGalleryAsync(entries, target.EntryKey, stillRequested: () => true);
        ContentControl galleryHost = window.FindControl<ContentControl>("GalleryHost")!;
        var viewer = Assert.IsType<GalleryViewer>(galleryHost.Content);
        Assert.Equal(target.EntryKey, viewer.CurrentEntry?.EntryKey);
        viewer.ApplyWorkView(WorkView.Barebones);
        viewer.OverflowFlyout.ShowAt(viewer.OverflowButton);
        Button trash = Assert.Single(viewer.OverflowItems, button => button.Name == "GalleryMoveToTrash" && button.IsEffectivelyVisible);
        Assert.Equal(CommandCatalog.MoveMediaToTrash, AutomationProperties.GetAutomationId(trash));
        Assert.Same(trash, Assert.IsAssignableFrom<Panel>(viewer.OverflowMenuContent).Children.Last(control => control.IsVisible));
        var shortcut = Assert.IsType<GalleryViewer.OverflowItem>(trash.Tag);
        Assert.Equal(Texts.T("gallery.toolbar.trash"), shortcut.Label.Text);
        Assert.False(string.IsNullOrWhiteSpace(shortcut.Gesture.Text));
        viewer.OverflowFlyout.Hide();

        if (keyboard)
        {
            ShortcutBindingsSection previous = ShortcutService.CurrentSection;
            try
            {
                ShortcutService.Publish(previous.Set(CommandCatalog.MoveMediaToTrash, [ShortcutGesture.Parse("Primary+Shift+F12")]));
                KeyGesture gesture = Assert.IsType<KeyGesture>(CommandBindings.Gesture(CommandCatalog.MoveMediaToTrash));
                var key = new KeyEventArgs
                {
                    RoutedEvent = InputElement.KeyDownEvent, Source = viewer, Key = gesture.Key, KeyModifiers = gesture.KeyModifiers
                };
                viewer.RaiseEvent(key);
                Assert.True(key.Handled);
            }
            finally { ShortcutService.Publish(previous); }
        }
        else
        {
            viewer.RaiseEvent(new ContextRequestedEventArgs { RoutedEvent = Control.ContextRequestedEvent });
            await BooruTestSupport.WaitAsync(() => viewer.MediaMenu is { IsOpen: true }, "gallery context menu");
            var item = Assert.Single(viewer.MediaMenu!.Items.OfType<MenuItem>(), item => Equals(item.Tag, CommandCatalog.MoveMediaToTrash));
            item.Command!.Execute(null);
            viewer.MediaMenu.Close();
        }
        Assert.DoesNotContain(window.OwnedWindows, child => child.IsVisible);
        await BooruTestSupport.WaitAsync(() => !galleryHost.IsVisible && !File.Exists(target.Asset.Path), "parked file leaves the gallery");
        Assert.True(File.Exists(entries[1].Asset.Path));
        Assert.Equal(target.Asset.Path, Assert.Single(await host.ReadLegacyTrashAsync()).OriginalPath);
    });

    [PurgeFact]
    public async Task ManualPurgeIsAvailableWhileDefaultRetentionKeepsExpiredRows()
    {
        using TempDirectory temp = new();
        var (profile, files) = await SeedAsync(temp);
        await using var host = CreateHost(profile);
        await host.StartAsync();

        Assert.True(host.CanPurgeLegacyTrash);
        Assert.Equal(0, host.Config.TrashPolicy.Days);
        var occurrence = await host.ResolveGalleryTrashOccurrenceAsync((await ReadGalleryAsync(host))[0], default);
        var preview = await host.PrepareLegacyTrashAsync(occurrence);
        var parked = await host.ParkLegacyTrashAsync(preview, purgeConsent: TrashProtection.None);
        string payload = Path.Combine(parked.Payload.AbsoluteDirectory, parked.Payload.Name);
        var expired = MarkExpired(host, parked);
        Assert.Empty(await host.SweepMediaTrashAsync(default));
        Assert.Equal(LegacyTrashPhase.Parked, await host.ReadVisibleLegacyTrashPhaseAsync(expired));
        await host.PurgeLegacyTrashAsync(expired);
        Assert.False(File.Exists(payload));
        Assert.Equal(LegacyTrashPhase.Purged, await host.ReadVisibleLegacyTrashPhaseAsync(expired));
        Assert.True(File.Exists(files.Single(file => file != parked.OriginalPath)));
    }

    [WindowsPurgeFact]
    public async Task WindowsRetentionDeletesAnExpiredUnprotectedPayloadAndKeepsTheFavorite()
    {

        using TempDirectory temp = new();
        var (profile, _) = await SeedAsync(temp);
        await using var host = CreateHost(profile);
        await host.StartAsync();
        host.Config.MediaTrashDays = 7;
        var entries = await ReadGalleryAsync(host);
        var first = await host.ResolveGalleryTrashOccurrenceAsync(entries[0], default);
        var second = await host.ResolveGalleryTrashOccurrenceAsync(entries[1], default);
        var regular = MarkExpired(host, await host.ParkLegacyTrashAsync(await host.PrepareLegacyTrashAsync(first)));
        var favorite = MarkExpired(host, await host.ParkLegacyTrashAsync(await host.PrepareLegacyTrashAsync(second)));
        new FavoriteStore(profile, host.ProfileLeaseForTests)
            .SetFavorite(new(MediaRejectStore.KeyOf(second)!, favorite.Snapshot.Evidence.Length, null), true);
        string regularPayload = Path.Combine(regular.Payload.AbsoluteDirectory, regular.Payload.Name);
        string favoritePayload = Path.Combine(favorite.Payload.AbsoluteDirectory, favorite.Payload.Name);
        byte[] kept = await File.ReadAllBytesAsync(favoritePayload);

        Assert.Equal(regular.Id, Assert.Single(await host.SweepMediaTrashAsync(default)).Id);
        Assert.False(File.Exists(regularPayload));
        Assert.Equal(LegacyTrashPhase.Purged, await host.ReadVisibleLegacyTrashPhaseAsync(regular));
        Assert.Equal(kept, await File.ReadAllBytesAsync(favoritePayload));
        Assert.Equal(LegacyTrashPhase.Parked, await host.ReadVisibleLegacyTrashPhaseAsync(favorite));
    }

    private static LegacyTrashEntry MarkExpired(DesktopSessionHost host, LegacyTrashEntry parked)
    {
        var expired = parked with { DeletedAt = DateTimeOffset.UtcNow.AddDays(-60) };
        ProfileLease lease = host.ProfileLeaseForTests;
        using ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter();
        lease.RunStoreWrite(admission, () => { new LegacyTrashStore(lease).Update(parked, expired); return true; });
        return expired;
    }

    [PurgeTheory]
    [InlineData("favorite", false)]
    [InlineData("favorite", true)]
    [InlineData("rating", false)]
    [InlineData("rating", true)]
    [InlineData("label", false)]
    [InlineData("label", true)]
    [InlineData("tag", false)]
    [InlineData("tag", true)]
    [InlineData("local-tag", true)]
    [InlineData("album", false)]
    [InlineData("album", true)]
    [InlineData("unreadable-favorites", false)]
    [InlineData("unreadable-ratings", true)]
    [InlineData("unreadable-tags", true)]
    [InlineData("unreadable-albums", true)]
    public async Task ProtectionRequiresFreshConsentAndPurgingRetiresOnlyOrphanedMetadata(string protection, bool afterParking)
    {
        using TempDirectory temp = new();
        var (profile, files) = await SeedAsync(temp);
        await using var host = CreateHost(profile);
        await host.StartAsync();
        Assert.True(host.CanPurgeLegacyTrash);

        GalleryEntry gallery = (await ReadGalleryAsync(host))[0];
        var occurrence = await host.ResolveGalleryTrashOccurrenceAsync(gallery, default);
        var preview = await host.PrepareLegacyTrashAsync(occurrence);
        string original = preview.Snapshot.OriginalPath;
        string other = files.Single(file => file != original);
        byte[] bytes = await File.ReadAllBytesAsync(original), otherBytes = await File.ReadAllBytesAsync(other);
        LegacyTrashEntry? parked = afterParking ? await host.ParkLegacyTrashAsync(preview) : null;

        ProfileLease lease = host.ProfileLeaseForTests;
        var key = MediaRejectStore.KeyOf(occurrence)!;
        switch (protection)
        {
            case "favorite":
                Assert.True(new FavoriteStore(profile, lease).SetFavorite(new(key, bytes.Length, occurrence.Name), true));
                break;
            case "label":
                new MediaRatingStore(profile, lease).SetLabel(key, MediaLabelColors.Red);
                break;
            case "rating":
                Assert.True(new MediaRatingStore(profile, lease).Set(key, 4).Changed);
                break;
            case "tag":
            case "local-tag":
                var subject = protection == "tag" ? Assert.IsAssignableFrom<MediaTagSubject>(MediaTagSubjects.Of(gallery))
                    : new MediaTagSubject.Local(Assert.IsType<LocalMediaObservation>(preview.Selection.LocalTagObservation), null);
                Assert.True(new PrivateTagStore(profile, lease).DefineAndSetMediaSubjects("keep", [subject]).Changed);
                break;
            case "album":
                var member = MediaAlbumMemberKey.BytesOf(occurrence)!.Value;
                await host.MediaAlbums.CreateAsync(await host.MediaAlbums.ReadAsync(), "Keep", [member]);
                break;
            default:
                string file = protection switch
                {
                    "unreadable-favorites" => "media-favorites.json",
                    "unreadable-ratings" => "media-ratings.json",
                    "unreadable-tags" => PrivateTagStore.FileName,
                    "unreadable-albums" => MediaAlbumStore.FileName,
                    _ => throw new ArgumentOutOfRangeException(nameof(protection))
                };
                await File.WriteAllTextAsync(Path.Combine(profile, file), "{");
                break;
        }

        TrashProtection? expected = protection switch
        {
            "favorite" => TrashProtection.Favorite,
            "label" => TrashProtection.Labelled,
            "rating" => TrashProtection.Rated,
            "tag" or "local-tag" => TrashProtection.Tagged,
            "album" => TrashProtection.Album,
            _ => null
        };
        if (parked == null)
        {
            await Assert.ThrowsAsync<LegacyTrashRefusal>(() => host.ParkLegacyTrashAsync(preview, purgeConsent: TrashProtection.None));
            Assert.Empty(await host.ReadLegacyTrashAsync());
            Assert.Equal(bytes, await File.ReadAllBytesAsync(original));
            if (expected is { } directConsent)
            {
                Assert.Equal(directConsent, (await host.ReadDirectTrashProtectionAsync(preview, default)).Protection);
                parked = await host.ParkLegacyTrashAsync(preview, purgeConsent: directConsent);
            }
            else
            {
                await Assert.ThrowsAsync<LegacyTrashRefusal>(() => host.ReadDirectTrashProtectionAsync(preview, default));
                parked = await host.ParkLegacyTrashAsync(preview);
            }
        }

        var expired = MarkExpired(host, parked);
        host.Config.MediaTrashDays = 7;
        var review = await host.VerifyParkedTrashForPurgeAsync([expired], default);
        await Assert.ThrowsAsync<LegacyTrashRefusal>(() => host.PurgeLegacyTrashAsync(expired));
        Assert.Empty(await host.SweepMediaTrashAsync(default));
        Assert.Equal(LegacyTrashPhase.Parked, await host.ReadVisibleLegacyTrashPhaseAsync(expired));
        string payload = Path.Combine(expired.Payload.AbsoluteDirectory, expired.Payload.Name);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(payload));

        if (expected is { } consent)
        {
            Assert.Null(review.Failure);
            Assert.Equal(consent, Assert.Single(review.Candidates).Protection);
            var queue = new TagQueueStore(profile, lease);
            TagQueueItem queued = Assert.IsType<TagQueueItem>(TagQueueItem.From(occurrence, DateTimeOffset.UtcNow));
            Assert.Equal(1, queue.Add([queued]).Added);
            await host.PurgeLegacyTrashAsync(expired, consent: consent);
            Assert.False(File.Exists(payload));
            var committed = Assert.IsType<LegacyTrashEntry>(LegacyTrashService.FindByOriginalPath(profile, original));
            Assert.Equal(LegacyTrashPhase.Purged, committed.Phase);
            Assert.Null(committed.MetadataCleanupSlot);
            Assert.Empty(new FavoriteStore(profile, lease).List());
            Assert.Empty(new MediaRatingStore(profile, lease).List());
            PrivateTagStoreSnapshot tags = new PrivateTagStore(profile, lease).ReadSnapshot();
            Assert.Empty(tags.MediaAssignments);
            Assert.Empty(tags.LocalAssignments);
            Assert.All((await host.MediaAlbums.ReadAsync()).Albums, album => Assert.Empty(album.Members));
            Assert.Empty(queue.Read().Items);
        }
        else
        {
            Assert.Empty(review.Candidates);
            Assert.IsType<LegacyTrashRefusal>(review.Failure);
            await host.RestoreLegacyTrashAsync(expired);
            Assert.Equal(bytes, await File.ReadAllBytesAsync(original));
            Assert.Empty(await host.ReadLegacyTrashAsync());
        }
        Assert.Equal(otherBytes, await File.ReadAllBytesAsync(other));
    }

    [PurgeFact]
    public async Task RestartFinishesThePersistedMetadataCleanupAfterAJournaledPurge()
    {
        using TempDirectory temp = new();
        var (profile, files) = await SeedAsync(temp);
        string target;
        FavoriteAssetKey key;
        await using (var host = CreateHost(profile))
        {
            await host.StartAsync();
            Assert.True(host.CanPurgeLegacyTrash);
            var occurrence = await host.ResolveGalleryTrashOccurrenceAsync((await ReadGalleryAsync(host))[0], default);
            var preview = await host.PrepareLegacyTrashAsync(occurrence);
            target = preview.Snapshot.OriginalPath;
            key = MediaRejectStore.KeyOf(occurrence)!;
            var lease = host.ProfileLeaseForTests;
            new FavoriteStore(profile, lease).SetFavorite(new(key, preview.Snapshot.Evidence.Length, null), true);
            var parked = await host.ParkLegacyTrashAsync(preview, purgeConsent: TrashProtection.Favorite);
            using var admission = lease.Admission.EnterStoreWriter();
            // The process stops after the filesystem operation and journal commit, before the metadata stores are updated.
            var service = new LegacyTrashService(lease);
            service.Purge(parked.Id, _ => { }, admission, default,
                () => preview.Selection.LocalTagObservation!.Locator.RequestedFileName);
            Assert.Single(service.ReadPendingMetadataCleanup());
            Assert.True(new FavoriteStore(profile, lease).Contains(key));
        }

        await using var reopened = CreateHost(profile);
        await reopened.StartAsync();
        await reopened.RetryLegacyTrashMetadataAsync(default);
        var journal = Assert.IsType<LegacyTrashEntry>(LegacyTrashService.FindByOriginalPath(profile, target));
        Assert.Equal(LegacyTrashPhase.Purged, journal.Phase);
        Assert.Null(journal.MetadataCleanupSlot);
        Assert.False(new FavoriteStore(profile, reopened.ProfileLeaseForTests).Contains(key));
        Assert.False(File.Exists(target));
        Assert.True(File.Exists(files.Single(file => file != target)));
    }

    [PurgeTheory]
    [InlineData("download")]
    [InlineData("source")]
    [InlineData("unreadable")]
    [InlineData("backup")]
    [InlineData("numeric-repair")]
    [InlineData("archive")]
    [InlineData("stage")]
    public async Task ASecondKnownProfileWarnsBeforeDeletionWithoutChangingThatProfile(string kind)
    {
        using TempDirectory temp = new();
        var (profile, files) = await SeedAsync(temp);
        await using var host = CreateHost(profile);
        await host.StartAsync();
        Assert.True(host.CanPurgeLegacyTrash);
        var entries = await ReadGalleryAsync(host);
        var first = await host.ResolveGalleryTrashOccurrenceAsync(entries[0], default);
        var second = await host.ResolveGalleryTrashOccurrenceAsync(entries[1], default);
        var parked = await host.ParkLegacyTrashAsync(await host.PrepareLegacyTrashAsync(first));
        var preview = await host.PrepareLegacyTrashAsync(second);
        string foreign = Path.Combine(temp.Path, "foreign");
        Directory.CreateDirectory(foreign);
        string settings = Path.Combine(foreign, "settings.json");
        string otherDownloads = Path.Combine(temp.Path, "other-downloads");
        if (kind == "unreadable")
            await File.WriteAllTextAsync(settings, "{");
        else
        {
            new Config { DownloadPath = kind is "download" or "backup" ? host.Config.DownloadPath : otherDownloads }
                .SaveConfig(foreign);
            if (kind is "backup" or "numeric-repair")
            {
                File.Copy(settings, settings + ".bak", overwrite: true);
                // Numeric repair keeps the primary usable. Only an unreadable primary
                // should use the backup. In each case only the chosen file shares a root.
                string primary = kind == "backup"
                    ? System.Text.Json.JsonSerializer.Serialize(new { DownloadPath = new[] { otherDownloads } })
                    : System.Text.Json.JsonSerializer.Serialize(new { host.Config.DownloadPath, MaxParallelDownloads = "invalid" });
                await File.WriteAllTextAsync(settings, primary);
                Assert.Equal(host.Config.DownloadPath, Config.ReadForeignTrashDownloadPath(foreign));
            }
            if (kind is "source" or "stage")
            {
                using var foreignLease = ProfileLease.Acquire(foreign);
                new FolderSourceCatalog(foreign, foreignLease).AddRoot(
                    kind == "stage" ? parked.Payload.AbsoluteDirectory : host.Config.DownloadPath, "Shared",
                    includeSubfolders: true, DateTimeOffset.UtcNow, default);
            }
            if (kind == "archive")
            {
                using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
                {
                    DataSource = Path.Combine(foreign, "archive.db"), Pooling = false
                }.ToString());
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    CREATE TABLE archive_threads(media_directory TEXT NOT NULL);
                    CREATE TABLE archive_media_directories(directory TEXT NOT NULL);
                    INSERT INTO archive_threads VALUES ($current);
                    INSERT INTO archive_media_directories VALUES ($historical);
                    """;
                command.Parameters.AddWithValue("$current", otherDownloads);
                command.Parameters.AddWithValue("$historical", Path.GetDirectoryName(parked.OriginalPath)!);
                command.ExecuteNonQuery();
            }
        }
        var registry = new ProfileRegistry(Path.Combine(temp.Path, "profiles.json"));
        Assert.Equal(ProfileRegistryChange.Added, registry.Register(foreign, "Other profile", null, null, ProfileRegistry.DefaultLimit));
        host.ReadKnownTrashProfiles = registry.Read;
        var before = Directory.GetFiles(foreign).ToDictionary(path => path, File.ReadAllBytes);
        var direct = await host.ReadDirectTrashProtectionAsync(preview, default);
        Assert.Equal(direct.ProfileWarnings.ToArray(), (await host.ReadTrashMoveWarningsAsync([preview], default)).ToArray());
        if (kind is "stage" or "archive") Assert.Empty(direct.ProfileWarnings);
        else Assert.Equal(new TrashProfileWarning("Other profile", Possible: kind == "unreadable"), Assert.Single(direct.ProfileWarnings));
        var review = await host.VerifyParkedTrashForPurgeAsync([parked], default);
        Assert.Null(review.Failure);
        Assert.Equal(new TrashProfileWarning("Other profile", Possible: kind == "unreadable"),
            Assert.Single(Assert.Single(review.Candidates).ProfileWarnings!));
        Assert.Equal(before.Keys.Order(), Directory.GetFiles(foreign).Order());
        foreach (var (path, bytes) in before) Assert.Equal(bytes, File.ReadAllBytes(path));
        await host.PurgeLegacyTrashAsync(parked);
        Assert.Equal(LegacyTrashPhase.Purged, await host.ReadVisibleLegacyTrashPhaseAsync(parked));
        Assert.False(File.Exists(Path.Combine(parked.Payload.AbsoluteDirectory, parked.Payload.Name)));
        Assert.True(File.Exists(files.Single(file => file != parked.OriginalPath)));
        Assert.Equal(before.Keys.Order(), Directory.GetFiles(foreign).Order());
        foreach (var (path, bytes) in before) Assert.Equal(bytes, File.ReadAllBytes(path));
    }

    [PurgeFact]
    public async Task MissingProfileNameRefusesBothDeletionPathsWithoutTouchingTheFiles()
    {
        using TempDirectory temp = new();
        var (profile, files) = await SeedAsync(temp);
        await using var host = CreateHost(profile);
        await host.StartAsync();
        Assert.True(host.CanPurgeLegacyTrash);
        var entries = await ReadGalleryAsync(host);
        var first = await host.ResolveGalleryTrashOccurrenceAsync(entries[0], default);
        var second = await host.ResolveGalleryTrashOccurrenceAsync(entries[1], default);
        var parked = await host.ParkLegacyTrashAsync(await host.PrepareLegacyTrashAsync(first));
        var preview = await host.PrepareLegacyTrashAsync(second);
        string payload = Path.Combine(parked.Payload.AbsoluteDirectory, parked.Payload.Name);
        string original = files.Single(file => file != parked.OriginalPath);
        byte[] before = await File.ReadAllBytesAsync(payload), other = await File.ReadAllBytesAsync(original);
        var registry = new ProfileRegistry(Path.Combine(temp.Path, "profiles.json"));
        await File.WriteAllTextAsync(registry.FilePath, System.Text.Json.JsonSerializer.Serialize(new
        {
            schemaVersion = 1, profiles = new[] { new { path = Path.Combine(temp.Path, "foreign") } }
        }));
        host.ReadKnownTrashProfiles = registry.Read;
        var direct = await Assert.ThrowsAsync<LegacyTrashRefusal>(() => host.ReadDirectTrashProtectionAsync(preview, default));
        Assert.Equal("mediaTrash.profileListUnreadable", direct.Message);
        await Assert.ThrowsAsync<LegacyTrashRefusal>(() => host.ParkLegacyTrashAsync(preview, purgeConsent: TrashProtection.None));
        var review = await host.VerifyParkedTrashForPurgeAsync([parked], default);
        Assert.Empty(review.Candidates);
        Assert.Equal(direct.Message, Assert.IsType<LegacyTrashRefusal>(review.Failure).Message);
        await Assert.ThrowsAsync<LegacyTrashRefusal>(() => host.PurgeLegacyTrashAsync(parked));
        Assert.Equal(before, await File.ReadAllBytesAsync(payload));
        Assert.Equal(other, await File.ReadAllBytesAsync(original));
    }

    [PurgeFact]
    public async Task BoundTagsFollowTheDeletedPostWhileTheSharedFavoriteSurvives()
    {
        using TempDirectory temp = new();
        var (profile, files) = await SeedAsync(temp, fileCount: 1);
        string directory = Path.GetDirectoryName(files[0])!;
        string firstName = Path.GetFileName(files[0]), secondName = "same-bytes.bmp";
        byte[] bytes = await File.ReadAllBytesAsync(files[0]);
        await ArchiveCleanupFixtures.AssetsAsync(directory,
            new ArchiveCleanupFixtures.Asset("17", "original", firstName, firstName, bytes),
            new ArchiveCleanupFixtures.Asset("17", "original", secondName, secondName, bytes));
        ResourceId id = ArchiveCleanupFixtures.Id("1");
        MediaAssetSnapshot assets = await MediaAssetReader.OpenAsync(directory);
        Dictionary<string, MediaAttachmentBinding> bindings = new();
        CapturedPost MakePost(string post, int ordinal, string name)
        {
            var asset = Assert.Single(assets.GetPage(), candidate => candidate.RequestedFileName == name);
            string md5 = Convert.ToBase64String(MD5.HashData(bytes));
            MediaProviderMetadata provider = new("17", "original", "https://offline.invalid/" + name, name,
                bytes.Length, md5, asset.Sha256);
            string revision = MediaRevisionKeys.CreateAttachmentKey(id, post, 0, provider);
            bindings.Add(revision, new(new(id, post, 0, revision), MediaRevisionKeys.CreateAcquisitionKey(id, provider),
                asset.AssetId, provider, new(bytes.Length, md5, asset.Sha256),
                new(MediaAcceptanceKind.Strict, false, false, DateTimeOffset.UnixEpoch)));
            return new(post, ordinal, PostFieldPresence.Attachments, Attachments: [new(0, "17", Url: provider.Url,
                OriginalFileName: name, PlannedPath: Path.Combine(directory, name), ExpectedSize: bytes.Length, ExpectedMd5: md5)
                { ExpectedSha256 = asset.Sha256, AttachmentRevisionKey = revision }]);
        }
        CapturedPost[] posts = [MakePost("1", 1, firstName), MakePost("2", 2, secondName)];
        string manifestPath = Path.Combine(directory, ".meowchan-manifest.json");
        var manifest = JsonNode.Parse(await File.ReadAllTextAsync(manifestPath))!.AsObject();
        manifest["Version"] = 3;
        manifest["AttachmentBindings"] = JsonSerializer.SerializeToNode(bindings);
        await File.WriteAllTextAsync(manifestPath, manifest.ToJsonString());
        using (ProfileLease lease = ProfileLease.Acquire(profile))
        {
            await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
            await catalog.CapturePreservingRevisionsAsync(new(id, "https://offline.invalid/1", "Two posts",
                ThreadSourceState.Archived, DateTimeOffset.UtcNow, directory, posts));
        }

        await using var host = CreateHost(profile);
        await host.StartAsync();
        Assert.True(host.CanPurgeLegacyTrash);
        GalleryEntry[] gallery;
        await using (ArchiveReader reader = await host.OpenArchiveReaderAsync())
        {
            var thread = Assert.IsType<ArchivedThreadView>(await reader.ReadThreadAsync(id));
            gallery = GallerySelection.Build(thread, [await host.OpenMediaManifestAsync(directory, default)]).Entries.ToArray();
        }
        Assert.Equal(2, gallery.Length);
        var first = await host.ResolveGalleryTrashOccurrenceAsync(gallery[0], default);
        var second = await host.ResolveGalleryTrashOccurrenceAsync(gallery[1], default);
        var key = MediaRejectStore.KeyOf(first)!;
        Assert.Equal(key, MediaRejectStore.KeyOf(second));
        var tags = new PrivateTagStore(profile, host.ProfileLeaseForTests);
        var tagSubject = Assert.IsType<MediaTagSubject.Bound>(MediaTagSubjects.Of(gallery[0]));
        Assert.True(tags.DefineAndSetMediaSubjects("only first", [tagSubject]).Changed);
        var favorites = new FavoriteStore(profile, host.ProfileLeaseForTests);
        Assert.True(favorites.SetFavorite(new(key, bytes.Length, first.Name), true));

        var firstPreview = await host.PrepareLegacyTrashAsync(first);
        var secondPreview = await host.PrepareLegacyTrashAsync(second);
        Assert.Equal(TrashProtection.Favorite | TrashProtection.Tagged,
            (await host.ReadDirectTrashProtectionAsync(firstPreview, default)).Protection);
        Assert.Equal(TrashProtection.Favorite, (await host.ReadDirectTrashProtectionAsync(secondPreview, default)).Protection);
        var parked = await host.ParkLegacyTrashAsync(firstPreview);
        await host.PurgeLegacyTrashAsync(parked, consent: TrashProtection.Favorite | TrashProtection.Tagged);
        Assert.Empty(tags.ReadSnapshot().MediaAssignments);
        Assert.True(favorites.Contains(key));
        Assert.False(File.Exists(firstPreview.Snapshot.OriginalPath));
        Assert.True(File.Exists(secondPreview.Snapshot.OriginalPath));
    }

    [PurgeFact]
    public async Task ATemporarilyUnavailableAlbumOriginalKeepsItsProtectionAndCleanupResumes()
    {
        using TempDirectory temp = new();
        var (profile, files) = await SeedAsync(temp, sameBytes: true);
        await using var host = CreateHost(profile);
        await host.StartAsync();
        Assert.True(host.CanPurgeLegacyTrash);
        var entries = await ReadGalleryAsync(host);
        var first = await host.ResolveGalleryTrashOccurrenceAsync(entries[0], default);
        MediaAlbumMemberKey member = MediaAlbumMemberKey.BytesOf(first)!.Value;
        await host.MediaAlbums.CreateAsync(await host.MediaAlbums.ReadAsync(), "Keep both", [member]);
        var preview = await host.PrepareLegacyTrashAsync(first);
        string second = files.Single(file => file != preview.Snapshot.OriginalPath);
        string directory = Path.GetDirectoryName(second)!;
        string offline = directory + "-offline";
        var parked = await host.ParkLegacyTrashAsync(preview, purgeConsent: TrashProtection.Album);
        Directory.Move(directory, offline);
        try
        {
            await host.PurgeLegacyTrashAsync(parked, consent: TrashProtection.Album);
            var pending = Assert.IsType<LegacyTrashEntry>(LegacyTrashService.FindByOriginalPath(profile, preview.Snapshot.OriginalPath));
            Assert.Equal(LegacyTrashPhase.Purged, pending.Phase);
            Assert.NotNull(pending.MetadataCleanupSlot);
            Assert.Contains(member, Assert.Single((await host.MediaAlbums.ReadAsync()).Albums).Members);
        }
        finally { Directory.Move(offline, directory); }

        await host.RetryLegacyTrashMetadataAsync(default);
        var committed = Assert.IsType<LegacyTrashEntry>(LegacyTrashService.FindByOriginalPath(profile, preview.Snapshot.OriginalPath));
        Assert.Null(committed.MetadataCleanupSlot);
        Assert.Contains(member, Assert.Single((await host.MediaAlbums.ReadAsync()).Albums).Members);
        Assert.True(File.Exists(second));
    }

    [PurgeFact]
    public async Task UpgradePredecessorWithTheSameExternalDownloadsDoesNotWarn()
    {
        using TempDirectory temp = new();
        var (profile, files) = await SeedAsync(temp);
        string downloads = Config.LoadConfig(profile).DownloadPath;
        UpgradeProfileFixtureSupport.WriteV113Settings(profile, downloads, settings =>
        {
            settings["DownloadsPaused"] = true;
            settings["AutomaticUpdateChecks"] = false;
        });
        string working;
        using (ProfileLease upgraded = ProfileUpgrade.Open(profile, downloads))
        {
            working = upgraded.ProfileDirectory;
            Assert.NotEqual(profile, working);
            ProfileUpgrade.Complete(upgraded, [downloads]);
        }
        await using var host = CreateHost(working);
        await host.StartAsync();
        Assert.True(host.CanPurgeLegacyTrash);
        Assert.Equal(downloads, host.Config.DownloadPath);
        var registry = new ProfileRegistry(Path.Combine(temp.Path, "profiles.json"));
        Assert.Equal(ProfileRegistryChange.Added, registry.Register(profile, "Legacy 1.1.3", null, null, ProfileRegistry.DefaultLimit));
        host.ReadKnownTrashProfiles = registry.Read;
        var original = await host.ResolveGalleryTrashOccurrenceAsync((await ReadGalleryAsync(host))[0], default);
        var preview = await host.PrepareLegacyTrashAsync(original);
        Assert.Contains(preview.Snapshot.OriginalPath, files);
        Assert.Empty((await host.ReadDirectTrashProtectionAsync(preview, default)).ProfileWarnings);
        var parked = await host.ParkLegacyTrashAsync(preview, purgeConsent: TrashProtection.None);
        Assert.Empty(Assert.Single((await host.VerifyParkedTrashForPurgeAsync([parked], default)).Candidates).ProfileWarnings!);
        await host.PurgeLegacyTrashAsync(parked);
        Assert.False(File.Exists(preview.Snapshot.OriginalPath));
        Assert.True(Directory.Exists(profile));
    }

    [WindowsPurgeFact]
    public async Task WindowsPurgeRefusesAStageThatGainedAnotherWriter()
    {

        using TempDirectory temp = new();
        var (profile, _) = await SeedAsync(temp);
        await using var host = CreateHost(profile);
        await host.StartAsync();
        Assert.True(host.CanPurgeLegacyTrash);
        var original = await host.ResolveGalleryTrashOccurrenceAsync((await ReadGalleryAsync(host))[0], default);
        var parked = await host.ParkLegacyTrashAsync(await host.PrepareLegacyTrashAsync(original));
        Assert.Single((await host.VerifyParkedTrashForPurgeAsync([parked], default)).Candidates);
        var stage = new DirectoryInfo(parked.Payload.AbsoluteDirectory);
        string payload = Path.Combine(stage.FullName, parked.Payload.Name);
        byte[] before = await File.ReadAllBytesAsync(payload);
        var acl = stage.GetAccessControl();
        var extra = new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null),
            FileSystemRights.Write, AccessControlType.Allow);
        acl.AddAccessRule(extra);
        stage.SetAccessControl(acl);
        try
        {
            Assert.Empty((await host.VerifyParkedTrashForPurgeAsync([parked], default)).Candidates);
            await Assert.ThrowsAsync<LegacyTrashRecoveryRequiredException>(() => host.PurgeLegacyTrashAsync(parked));
            Assert.Equal(before, await File.ReadAllBytesAsync(payload));
        }
        finally
        {
            acl.RemoveAccessRuleSpecific(extra);
            stage.SetAccessControl(acl);
        }
        await host.PurgeLegacyTrashAsync(parked);
        Assert.False(File.Exists(payload));
    }

    [PurgeFact]
    public async Task FailedPurgeKeepsTheVerifiedParkedFileAndPosixRetentionLeavesExpiredRowsAlone()
    {
        using TempDirectory temp = new();
        var (profile, files) = await SeedAsync(temp);
        LegacyTrashEntry parked;
        string payload;
        byte[] bytes;
        await using (var host = CreateHost(profile))
        {
            await host.StartAsync();
            Assert.True(host.CanPurgeLegacyTrash);
            var occurrence = await host.ResolveGalleryTrashOccurrenceAsync((await ReadGalleryAsync(host))[0], default);
            parked = await host.ParkLegacyTrashAsync(await host.PrepareLegacyTrashAsync(occurrence));
            payload = Path.Combine(parked.Payload.AbsoluteDirectory, parked.Payload.Name);
            bytes = await File.ReadAllBytesAsync(payload);
            string unrelated = Path.Combine(parked.Payload.AbsoluteDirectory, "unrelated.bin");
            Assert.Single((await host.VerifyParkedTrashForPurgeAsync([parked], default)).Candidates);
            await File.WriteAllBytesAsync(unrelated, [4, 2]);
            Assert.Empty((await host.VerifyParkedTrashForPurgeAsync([parked], default)).Candidates);
            await Assert.ThrowsAsync<LegacyTrashRecoveryRequiredException>(() => host.PurgeLegacyTrashAsync(parked));
            Assert.Equal(LegacyTrashPhase.Parked, await host.ReadVisibleLegacyTrashPhaseAsync(parked));
            Assert.Equal(bytes, await File.ReadAllBytesAsync(payload));
            Assert.Equal(new byte[] { 4, 2 }, await File.ReadAllBytesAsync(unrelated));
            File.Delete(unrelated);
            if (OperatingSystem.IsWindows()) return;

            var expired = parked with { DeletedAt = DateTimeOffset.UtcNow.AddDays(-60) };
            ProfileLease lease = host.ProfileLeaseForTests;
            using ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter();
            lease.RunStoreWrite(admission, () => { new LegacyTrashStore(lease).Update(parked, expired); return true; });
            parked = expired;
        }
        await using var reopened = CreateHost(profile);
        await reopened.StartAsync();
        reopened.Config.MediaTrashDays = 7;
        Assert.Empty(await reopened.SweepMediaTrashAsync(default));
        Assert.Equal(LegacyTrashPhase.Parked, await reopened.ReadVisibleLegacyTrashPhaseAsync(parked));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(payload));
        Assert.True(File.Exists(files.Single(file => file != parked.OriginalPath)));
    }

    [Fact]
    public async Task EarlierEntriesPersistUntilExplicitlyMovedOrKeptAndTheManifestFollowsTheJournal()
    {
        using TempDirectory temp = new();
        var (profile, files) = await SeedAsync(temp);
        FavoriteAssetKeyPair keys;
        await using (var host = CreateHost(profile))
        {
            await host.StartAsync();
            GalleryEntry[] entries = await ReadGalleryAsync(host);
            keys = new(MediaRejectStore.KeyOf(entries[0])!, MediaRejectStore.KeyOf(entries[1])!);
            var store = new MediaRejectStore(host.ProfileLeaseForTests);
            Assert.True(store.Set(keys.Move, true).Changed);
            Assert.True(store.Set(keys.Keep, true).Changed);
        }

        await using var reopened = CreateHost(profile);
        await reopened.StartAsync();
        Assert.All(files, file => Assert.True(File.Exists(file)));
        Assert.Empty(await reopened.ReadLegacyTrashAsync());
        Assert.Equal(2, (await reopened.ReadPendingMediaTrashAsync(default)).Count);

        var preview = await reopened.PreparePendingMediaTrashAsync(keys.Move, default);
        var parked = await reopened.ParkLegacyTrashAsync(preview, pending: keys.Move);
        Assert.Equal(keys.Keep, Assert.Single(await reopened.ReadPendingMediaTrashAsync(default)));
        Assert.False(new MediaRejectStore(reopened.ProfileLeaseForTests).Read().Contains(keys.Move));
        Assert.False(File.Exists(parked.OriginalPath));

        MediaAssetSnapshot raw = await MediaAssetReader.OpenAsync(preview.Occurrence.Directory!);
        MediaAssetSnapshot display = await reopened.OpenMediaManifestAsync(preview.Occurrence.Directory!, default);
        Assert.NotNull(raw.FindById(preview.Occurrence.AssetId!));
        Assert.Null(display.FindById(preview.Occurrence.AssetId!));
        Assert.True(display.HasReservedAssets);
        await using (ArchiveReader reader = await reopened.OpenArchiveReaderAsync())
        {
            var thread = Assert.IsType<ArchivedThreadView>(await reader.ReadThreadAsync(keys.Move.Thread));
            var post = Assert.Single(thread.GetPosts(0, 500));
            var attachment = Assert.Single(post.Attachments!);
            var status = Assert.Single(await reopened.ReadThreadParkedMediaAsync(thread.Summary.Id, default));
            Assert.True(LegacyTrashSelection.MatchesAttachment(status, post.PostId, attachment));
            Assert.False(LegacyTrashSelection.MatchesAttachment(status, post.PostId, attachment with { Position = 3 }));
            Assert.False(LegacyTrashSelection.MatchesAttachment(status, post.PostId, attachment with { AttachmentRevisionKey = "other" }));
        }

        await reopened.RestoreLegacyTrashAsync(parked);
        Assert.Empty(await reopened.ReadThreadParkedMediaAsync(keys.Move.Thread, default));
        Assert.NotNull((await reopened.OpenMediaManifestAsync(preview.Occurrence.Directory!, default)).FindById(preview.Occurrence.AssetId!));
        Assert.Equal(raw.Generation, (await MediaAssetReader.OpenAsync(preview.Occurrence.Directory!)).Generation);

        var stale = await reopened.PreparePendingMediaTrashAsync(keys.Keep, default);
        await reopened.RemovePendingMediaTrashAsync(keys.Keep, default);
        await Assert.ThrowsAsync<InvalidDataException>(() => reopened.ParkLegacyTrashAsync(stale, pending: keys.Keep));
        Assert.Empty(await reopened.ReadPendingMediaTrashAsync(default));
        Assert.Empty(await reopened.ReadLegacyTrashAsync());
        Assert.All(files, file => Assert.True(File.Exists(file)));
    }

    [Fact]
    public void UnreadableEarlierEntriesLeaveTheJournalVisibleAndTheOldFileUntouched() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temp = new();
        var (profile, files) = await SeedAsync(temp);
        string previous = Path.Combine(profile, MediaRejectStore.FileName);
        await File.WriteAllTextAsync(previous, "invalid previous data");
        await using var host = CreateHost(profile);
        await using var window = await ShowWindowAsync(host);
        var gallery = (await ReadGalleryAsync(host))[0];
        var occurrence = await host.ResolveGalleryTrashOccurrenceAsync(gallery, default);
        var parked = await host.ParkLegacyTrashAsync(await host.PrepareLegacyTrashAsync(occurrence));
        Task shown = window.OpenLegacyTrashAsync();
        var bin = await DialogAsync(window, "LegacyTrashWindow");
        TextBlock? Error() => bin.GetVisualDescendants().OfType<TextBlock>()
            .SingleOrDefault(text => text.Name == "LegacyTrashError");
        await BooruTestSupport.WaitAsync(() => Find<Button>(bin, "LegacyTrashRestore").IsEffectivelyEnabled
            && Error() is { IsEffectivelyVisible: true } error
            && error.Text == Texts.T("mediaTrash.migrationReadFailed"), "validation of earlier entries");
        Assert.Equal(parked.Id, Assert.IsType<LegacyTrashEntry>(Find<ListBox>(bin, "LegacyTrashEntries").SelectedItem).Id);
        Assert.Equal("invalid previous data", await File.ReadAllTextAsync(previous));
        Assert.True(File.Exists(files.Single(file => file != parked.OriginalPath)));
        Click(Find<Button>(bin, "LegacyTrashClose"));
        await shown;
    });

    private sealed record FavoriteAssetKeyPair(MeowChan.Favorites.FavoriteAssetKey Move, MeowChan.Favorites.FavoriteAssetKey Keep);

    private static DesktopSessionHost CreateHost(string profile) =>
        new(profile, [], updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));

    private static async Task<MainWindow> ShowWindowAsync(DesktopSessionHost host)
    {
        var window = new MainWindow(host)
        {
            Width = 1440, Height = 900, Classes = { MotionPolicy.OffClass },
            ProfileRegistryPath = Path.Combine(Path.GetDirectoryName(host.ProfileDirectory)!, "profiles.json")
        };
        window.Show();
        window.PlatformImpl!.Activated?.Invoke();
        await window.StartupTimingRestoreTask.WaitAsync(TimeSpan.FromSeconds(10));
        return window;
    }

    private static async Task<(string Profile, string[] Files)> SeedAsync(TempDirectory temp,
        int capacityGiB = MediaTrashPolicy.DefaultGiB, int fileCount = 2, bool sameDirectorySibling = false, bool sameBytes = false)
    {
        string root = ProfileDirectoryIdentity.ResolvePhysicalDirectory(temp.Path).Path;
        string profile = Path.Combine(root, "profile"), downloads = Path.Combine(root, "downloads");
        new Config
        {
            DownloadPath = downloads, DownloadsPaused = true, FirstRunSetupVersion = 1, Language = "en",
            SaveUrlsOnExit = false, WorkspaceMode = "Advanced", AutomaticUpdateChecks = false, MediaTrashGiB = capacityGiB
        }.SaveConfig(profile);
        List<string> files = new();
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        foreach (int number in Enumerable.Range(1, fileCount))
        {
            ResourceId id = ArchiveCleanupFixtures.Id(number.ToString());
            string directory = ArchiveCleanupFixtures.DirectoryFor(downloads, id);
            string name = "image-" + number + ".bmp";
            string path = Path.Combine(directory, name);
            byte[] bmp = Convert.FromHexString("424D3A00000000000000360000002800000001000000010000000100180000000000040000000000000000000000000000000000000000000000");
            bmp[54] = sameBytes ? (byte)1 : (byte)number;
            var asset = new ArchiveCleanupFixtures.Asset("17", "original", name, name, bmp);
            if (sameDirectorySibling)
            {
                byte[] sibling = (byte[])bmp.Clone();
                sibling[54]++;
                await ArchiveCleanupFixtures.AssetsAsync(directory, asset, new("18", "original", "sibling.bmp", "sibling.bmp", sibling));
            }
            else await ArchiveCleanupFixtures.AssetsAsync(directory, asset);
            CapturedPost post = new(id.Thread!, 1, PostFieldPresence.Attachments, Attachments:
                [new(0, "17", Url: "https://offline.invalid/" + name, OriginalFileName: name, PlannedPath: path, ExpectedSize: bmp.Length)]);
            await catalog.CapturePreservingRevisionsAsync(new(id, "https://offline.invalid/" + id.Thread, "Saved thread",
                ThreadSourceState.Archived, DateTimeOffset.UnixEpoch, directory, [post]));
            files.Add(path);
            if (sameDirectorySibling) files.Add(Path.Combine(directory, "sibling.bmp"));
        }
        return (profile, files.ToArray());
    }

    private static async Task<GalleryEntry[]> ReadGalleryAsync(DesktopSessionHost host, int fileCount = 2)
    {
        List<GalleryEntry> entries = new();
        await using ArchiveReader reader = await host.OpenArchiveReaderAsync();
        foreach (string id in Enumerable.Range(1, fileCount).Select(number => number.ToString()))
        {
            var thread = Assert.IsType<ArchivedThreadView>(await reader.ReadThreadAsync(ArchiveCleanupFixtures.Id(id)));
            MediaAssetSnapshot manifest = await host.OpenMediaManifestAsync(Assert.Single(thread.MediaDirectories), default);
            entries.Add(Assert.Single(GallerySelection.Build(thread, [manifest]).Entries));
        }
        return entries.ToArray();
    }

    private static async Task<Window> DialogAsync(Window owner, string id)
    {
        await BooruTestSupport.WaitAsync(() => owner.OwnedWindows.Any(Matches), id);
        return Assert.Single(owner.OwnedWindows, Matches);
        bool Matches(Window window) => window.IsVisible && AutomationProperties.GetAutomationId(window) == id;
    }

    private static T Find<T>(Control parent, string id) where T : Control => Assert.Single(parent.GetVisualDescendants().OfType<T>(),
        control => control.Name == id || AutomationProperties.GetAutomationId(control) == id);

    private static void Click(Button button)
    {
        Assert.True(button.IsEffectivelyEnabled);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
}
