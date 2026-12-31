using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Favorites;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Testing;

namespace MeowChan.DesktopSmoke;

internal static partial class MediaPageChecks
{
    private static async Task CollectionsJourneyAsync(MainWindow owner)
    {
        string profile = TemporaryWorkspacePaths.CreateDirectory("media-collections-");
        new Config { WorkspaceMode = "Simple", DownloadsPaused = true, CloseToTray = false, MinimizeToTray = false }.SaveConfig(profile);
        await SeedAsync(profile);
        const string name = "Blue with three stars";
        await WithPageAsync(1440, async (shell, page, session) =>
        {
            MediaLibraryEntry first = page.ShownEntries.Single(entry => entry.PostId == "100");
            MediaLibraryEntry second = page.ShownEntries.Single(entry => entry.PostId == "200");
            FavoriteAssetKey a = MediaLibraryFilterEngine.AssetKey(first)!, b = MediaLibraryFilterEngine.AssetKey(second)!;
            await session.SetMediaRatingAsync(a, 4).WaitAsync(Deadline);
            await session.SetMediaLabelAsync(a, "blue").WaitAsync(Deadline);
            await session.SetMediaRatingAsync(b, 2).WaitAsync(Deadline);
            await session.SetMediaLabelAsync(b, "blue").WaitAsync(Deadline);
            page.RefreshUserData();
            Require(page.AddFilterTerm(MediaFilterTerm.Label("blue")) == null && page.AddFilterTerm(MediaFilterTerm.Rating(3)) == null,
                "The fixture needs the normal media color and rating filters.");
            Require(page.ShownEntries.Single().PostId == "100", "Both filters must narrow the initial results.");
            MediaCollectionsDialog dialog = await OpenAsync(shell, page);
            SmokeActionClick.Execute(C<Button>(dialog, "MediaCollectionsSaveCurrent"));
            TextBox input = C<TextBox>(dialog, "MediaCollectionsName");
            await UntilAsync(() => input.IsKeyboardFocusWithin);
            input.Text = name;
            Button confirm = C<Button>(dialog, "MediaCollectionsConfirm");
            await UntilAsync(() => confirm.IsEffectivelyEnabled);
            SmokeActionClick.Execute(confirm);
            await UntilAsync(() => C<ListBox>(dialog, "MediaCollectionsList").SelectedItem is SavedMediaCollection { Name: name });
            SmokeActionClick.Execute(C<Button>(dialog, "MediaCollectionsClose"));
            await UntilAsync(() => !dialog.IsVisible);
        });

        await WithPageAsync(760, async (shell, page, session) =>
        {
            const string renamed = "Blue at least three stars";
            MediaLibraryEntry first = page.ShownEntries.Single(entry => entry.PostId == "100");
            MediaLibraryEntry second = page.ShownEntries.Single(entry => entry.PostId == "200");
            await session.SetMediaLabelAsync(MediaLibraryFilterEngine.AssetKey(first)!, "red").WaitAsync(Deadline);
            await session.SetMediaRatingAsync(MediaLibraryFilterEngine.AssetKey(second)!, 5).WaitAsync(Deadline);
            page.RefreshUserData();
            MediaCollectionsDialog dialog = await OpenAsync(shell, page);
            ListBox list = C<ListBox>(dialog, "MediaCollectionsList");
            Require(list.SelectedItem is SavedMediaCollection { Name: name }, "The collection did not survive a fresh session.");
            await NativeFeatureCheckpoint.HoldAsync("media-collections", dialog, list, list, C<Button>(dialog, "MediaCollectionsOpen"),
                C<Button>(dialog, "MediaCollectionsSaveCurrent"));
            list.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            await UntilAsync(() => !dialog.IsVisible && page.ShownEntries.Count == 1 && page.ShownEntries[0].PostId == "200");
            Require(page.CurrentFilter() is { Label: "blue", MinimumRating: 3 }, "The restarted page did not apply both saved filters.");

            page.ResetFilters();
            await UntilAsync(() => page.ShownEntries.Count == 3 && page.FilterRevision == page.PublishedFilterRevision);
            MediaCollectionSnapshot beforeCheck = await session.MediaCollections.ReadAsync();
            page.Grid.SelectedIndex = page.ShownEntries.ToList().FindIndex(entry => entry.PostId == "100");
            const string checkId = "media.selection.collection-check";
            Button? InlineCheck() => page.GetVisualDescendants().OfType<Button>()
                .SingleOrDefault(b => b.Name == "MediaCheckCollection" && b.IsEffectivelyVisible);
            await UntilAsync(() => InlineCheck()?.IsEffectivelyEnabled == true || page.SelectionMoreIds.Contains(checkId));
            if (InlineCheck() is { } check)
            {
                Require(!page.SelectionMoreIds.Contains(checkId), "Check collection must be offered only once.");
                SmokeActionClick.Execute(check);
            }
            else
            {
                Button more = C<Button>(page, "MediaSelectionMore");
                MenuFlyout menu = (MenuFlyout)more.Flyout!;
                menu.ShowAt(more);
                await UntilAsync(() => menu.IsOpen && menu.Items.OfType<MenuItem>().Any(item =>
                    item.Name == "MediaCheckCollection" && item.IsEffectivelyEnabled && item.IsEffectivelyVisible));
                SmokeActionClick.Execute(menu.Items.OfType<MenuItem>().Single(item => item.Name == "MediaCheckCollection"));
            }
            await UntilAsync(() => shell.OwnedWindows.OfType<MediaCollectionsDialog>().Any(item => item.IsVisible));
            MediaCollectionsDialog picker = shell.OwnedWindows.OfType<MediaCollectionsDialog>().Single(item => item.IsVisible);
            Button open = C<Button>(picker, "MediaCollectionsOpen");
            await UntilAsync(() => open.IsEnabled);
            Require(!C<Button>(picker, "MediaCollectionsSaveCurrent").IsVisible, "The collection picker must offer a read-only check.");
            SmokeActionClick.Execute(open);
            await UntilAsync(() => !picker.IsVisible && page.ShownEntries.Count == 0 && page.FilterRevision == page.PublishedFilterRevision);
            Require(page.CurrentFilter() is { Label: "blue", MinimumRating: 3 }, "Checking a drop must use the saved filters.");
            RemoveChip(page.FilterChips, 0);
            await UntilAsync(() => page.ShownEntries.Count == 1 && page.ShownEntries[0].PostId == "200");
            Require((await session.MediaCollections.ReadAsync()).Identity == beforeCheck.Identity,
                "Checking a drop must leave the saved collection intact.");

            dialog = await OpenAsync(shell, page);
            SmokeActionClick.Execute(C<Button>(dialog, "MediaCollectionsRename"));
            C<TextBox>(dialog, "MediaCollectionsName").Text = renamed;
            Button confirm = C<Button>(dialog, "MediaCollectionsConfirm");
            await UntilAsync(() => confirm.IsEffectivelyEnabled);
            SmokeActionClick.Execute(confirm);
            await UntilAsync(() => C<ListBox>(dialog, "MediaCollectionsList").SelectedItem is SavedMediaCollection { Name: renamed });
            SmokeActionClick.Execute(C<Button>(dialog, "MediaCollectionsDelete"));
            SmokeActionClick.Execute(C<Button>(dialog, "MediaCollectionsConfirm"));
            await UntilAsync(() => C<ListBox>(dialog, "MediaCollectionsList").ItemCount == 0);
            SmokeActionClick.Execute(C<Button>(dialog, "MediaCollectionsClose"));
            await UntilAsync(() => !dialog.IsVisible);
            Require(page.ShownEntries.Single().PostId == "200", "Deleting a saved definition must leave the live filter applied.");
            page.ResetFilters();
            Require(page.ShownEntries.Count == 3, "Deleting a collection must leave all original media available.");
        });
        Console.WriteLine("SMOKE media collections: page menu at wide and compact widths, save, persisted color and rating, new live match, keyboard open, rename and delete.");

        async Task WithPageAsync(double width, Func<MainWindow, MediaPage, DesktopSessionHost, Task> journey)
        {
            new Config { WorkspaceMode = "Simple", DownloadsPaused = true, CloseToTray = false, MinimizeToTray = false,
                WindowWidth = width, WindowHeight = 820, MediaLayout = (MediaPageLayout.Standard with { Panel = false }).Format() }.SaveConfig(profile);
            await using DesktopSessionHost session = new(profile, Array.Empty<IImageBoard>());
            await using MainWindow shell = new(session);
            shell.Show(owner);
            await UntilAsync(() => session.State == DesktopSessionState.Ready && shell.FindControl<Button>("AddUrlButton")!.IsEnabled);
            await UntilAsync(() => Math.Abs(shell.ClientSize.Width - width) <= 1);
            Button navigation = shell.FindControl<Button>("MediaNavigationButton")!;
            await UntilAsync(() => navigation.IsEffectivelyVisible && navigation.IsEffectivelyEnabled);
            SmokeActionClick.Execute(navigation);
            await UntilAsync(() => shell.MediaPageForTests is { IsEffectivelyVisible: true, Snapshot.Complete: true });
            await WaitForMediaIndexAsync(shell.MediaPageForTests!);
            Require(shell.MediaPageForTests!.ShownEntries.Count == 3, "The collection fixture must start with all three saved files.");
            await journey(shell, shell.MediaPageForTests!, session);
        }

        static async Task<MediaCollectionsDialog> OpenAsync(MainWindow shell, MediaPage page)
        {
            Button direct = C<Button>(page, "MediaCollections");
            Require(!direct.IsEffectivelyVisible, "Collections belong in the page menu by default.");
            Button more = C<Button>(page, "MediaMore");
            MenuFlyout menu = (MenuFlyout)more.Flyout!;
            menu.ShowAt(more);
            MenuItem overflow = menu.Items.OfType<MenuItem>().Single(item => item.Name == "MediaCollectionsOverflow");
            SmokeActionClick.Execute(overflow);
            await UntilAsync(() => shell.OwnedWindows.OfType<MediaCollectionsDialog>().Any(item => item.IsVisible));
            MediaCollectionsDialog dialog = shell.OwnedWindows.OfType<MediaCollectionsDialog>().Single(item => item.IsVisible);
            await UntilAsync(() => C<Button>(dialog, "MediaCollectionsSaveCurrent").IsEnabled);
            return dialog;
        }
    }
}
