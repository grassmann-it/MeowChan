using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Localization;
using MeowChan.Testing;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopSmoke;

internal static partial class BooruMediaChecks
{
    internal static async Task RunComparisonContentAsync(MainWindow owner)
    {
        string language = Texts.Language;
        string profile = TemporaryWorkspacePaths.CreateDirectory("media-comparison-content-");
        try
        {
            Texts.SetLanguage("en");
            string contactSheetPath = Path.Combine(profile, "contact-sheet.png");
            using IDisposable storageScope = AvaloniaLocator.EnterScope();
            using MediaPageChecks.ContactSheetDestination destination = new(contactSheetPath);
            var storage = new SettingsChecks.FixtureStorageProvider { PickedSaveFile = destination };
            AvaloniaLocator.CurrentMutable.Bind<IStorageProviderFactory>()
                .ToConstant(new SettingsChecks.FixtureStorageProviderFactory(storage));
            await SeedAsync(profile, comparisonLocalPair: true);
            var (host, shell, page) = await OpenAsync(owner, profile);
            try
            {
                // Keep the content editor on the host's real profile publisher even on runners without a provider plugin.
                var offline = new BooruUiHarness();
                host.BooruServices = new BooruWorkbenchServices(offline.Search, offline.Queue, offline.Watchers, offline.Previews, offline.Clock)
                {
                    Content = host.LocalMediaContent
                };
                string[] expected = Rows(page)
                    .Where(row => row.Entry.BooruPostId == "124" || row.Entry.Thread == Chan)
                    .Select(row => row.Entry.Name ?? throw new InvalidOperationException("The selected fixture original has no name."))
                    .ToArray();
                Require(expected is ["124.png", "chan.png"] or ["chan.png", "124.png"],
                    "The fixture must expose one Questionable original and one channel original in the media grid.");

                MediaComparisonDialog open = await OpenComparisonAsync(shell, page);
                ComparisonPane[] openPanes = Panes(open);
                await UntilAsync(() => openPanes.All(pane => pane.Image.Source != null));
                Require(openPanes.Select(pane => pane.Caption.Text).SequenceEqual(expected)
                    && openPanes.Select(pane => AutomationProperties.GetName(pane.Viewport)).SequenceEqual(expected)
                    && openPanes.Select(pane => ToolTip.GetTip(pane.Caption) as string).SequenceEqual(expected),
                    "The two admitted originals must publish their names and pixels in raster order.");

                TextBlock zoomStatus = open.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "MediaCompareStatus");
                Button ComparisonButton(string name) => open.GetVisualDescendants().OfType<Button>().Single(button => button.Name == name);
                Require(zoomStatus.Text == Texts.T("media.compare.zoomFit"), "A loaded comparison must announce the fitted view.");
                int statusChanges = 0;
                void CountStatus(object? sender, AvaloniaPropertyChangedEventArgs change)
                {
                    if (change.Property == TextBlock.TextProperty) statusChanges++;
                }
                zoomStatus.PropertyChanged += CountStatus;
                ComparisonButton("MediaCompareZoomIn").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(zoomStatus.Text == MediaComparisonView.FormatZoomStatus(1.25) && statusChanges == 1,
                    "A zoom step must show the common magnification relative to the fitted view.");
                ComparisonButton("MediaCompareFit").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                zoomStatus.PropertyChanged -= CountStatus;
                Require(zoomStatus.Text == Texts.T("media.compare.zoomFit"), "Fit must return the status to the fitted view.");

                await SetComparisonCeilingAsync(host, BooruPostClaimRating.General);
                await UntilAsync(() => !open.IsVisible && Rows(page).All(row => row.Entry.BooruPostId != "124"));
                RequireComparisonCleared(openPanes, "revocation after display");

                await SetComparisonCeilingAsync(host, BooruPostClaimRating.Questionable);
                await UntilAsync(() => Rows(page).Any(row => row.Entry.BooruPostId == "124"));
                var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                // Only the first foreground comparison decode is held. The gate runs on the decoder worker.
                var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                Action<GalleryDecodeRequest>? previous = GalleryImageDecoder.DecodeStarted;
                MediaComparisonDialog pending;
                ComparisonPane[] pendingPanes;
                try
                {
                    GalleryImageDecoder.DecodeStarted = _ =>
                    {
                        if (started.TrySetResult()) release.Task.Wait(Deadline);
                    };
                    pending = await OpenComparisonAsync(shell, page);
                    await started.Task.WaitAsync(Deadline);
                    pendingPanes = Panes(pending);
                    RequireComparisonCleared(pendingPanes, "decode in flight before admission");

                    await SetComparisonCeilingAsync(host, BooruPostClaimRating.General);
                    await UntilAsync(() => !pending.IsVisible && Rows(page).All(row => row.Entry.BooruPostId != "124"));
                    RequireComparisonCleared(pendingPanes, "revocation while decoding");
                }
                finally
                {
                    GalleryImageDecoder.DecodeStarted = previous;
                    release.TrySetResult();
                }

                // Reopen under the relaxed policy. Completing both decodes drains the same decoder gate
                // and gives the detached, canceled comparison a chance to publish stale data.
                await SetComparisonCeilingAsync(host, BooruPostClaimRating.Questionable);
                await UntilAsync(() => Rows(page).Any(row => row.Entry.BooruPostId == "124"));
                MediaComparisonDialog fresh = await OpenComparisonAsync(shell, page);
                ComparisonPane[] freshPanes = Panes(fresh);
                await UntilAsync(() => freshPanes.All(pane => pane.Image.Source != null));
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                Require(!pending.IsVisible, "A canceled comparison must stay closed after the decoder is released.");
                RequireComparisonCleared(pendingPanes, "after releasing the canceled decode");
                fresh.Close();
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);

                MediaComparisonDialog local = await OpenComparisonAsync(shell, page, localOnly: true);
                ComparisonPane[] localPanes = Panes(local);
                await UntilAsync(() => localPanes.All(pane => pane.Image.Source != null));
                var localImages = localPanes.Select(pane => pane.Image.Source).ToArray();
                string?[] localNames = localPanes.Select(pane => pane.Caption.Text).ToArray();
                Require(localNames is ["chan.png", "chan-second.png"] or ["chan-second.png", "chan.png"],
                    "The independent comparison must show the two channel originals.");
                await SetComparisonCeilingAsync(host, BooruPostClaimRating.General);
                await UntilAsync(() => Rows(page).All(row => row.Entry.BooruPostId != "124"));
                Require(local.IsVisible && localPanes.Select(pane => pane.Image.Source).SequenceEqual(localImages)
                    && localPanes.Select(pane => pane.Caption.Text).SequenceEqual(localNames)
                    && localPanes.Select(pane => AutomationProperties.GetName(pane.Viewport)).SequenceEqual(localNames),
                    "Changing the Booru boundary must preserve the open channel comparison and its images and captions.");
                local.Close();
                await CheckContactSheetContentScopeAsync(host, shell, page, contactSheetPath);
                Require(offline.ProviderRequests == 0, "The comparison and content editor must stay offline.");
                Console.WriteLine("SMOKE media comparison content PASS: real content-profile revocation after display and during decode, with both pixels and names cleared, while the independent channel comparison stayed open.");
            }
            finally { await CloseAsync(host, shell); }
        }
        finally
        {
            Texts.SetLanguage(language);
            try { Directory.Delete(profile, recursive: true); } catch (IOException) { }
        }
    }

    private static async Task CheckContactSheetContentScopeAsync(DesktopSessionHost host, MainWindow shell, MediaPage page, string path)
    {
        await SetComparisonCeilingAsync(host, BooruPostClaimRating.Questionable);
        await UntilAsync(() => Rows(page).Any(row => row.Entry.BooruPostId == "124"));
        Window mixed = await OpenContactSheetAsync(localOnly: false);
        await SetComparisonCeilingAsync(host, BooruPostClaimRating.General);
        await UntilAsync(() => !mixed.IsVisible && Rows(page).All(row => row.Entry.BooruPostId != "124"));
        Require(!File.Exists(path), "A revoked mixed contact sheet must leave no export.");

        Window local = await OpenContactSheetAsync(localOnly: true);
        await SetComparisonCeilingAsync(host, BooruPostClaimRating.Questionable);
        await UntilAsync(() => Rows(page).Any(row => row.Entry.BooruPostId == "124"));
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Require(local.IsVisible, "A foreign Booru ceiling change must keep a local contact sheet open.");
        Button save = local.GetVisualDescendants().OfType<Button>()
            .Single(button => Equals(button.Content, Texts.T("media.selection.contactSheet.choose")));
        SmokeActionClick.Execute(save);
        await UntilAsync(() => !local.IsVisible && File.Exists(path));
        using var rendered = new Avalonia.Media.Imaging.Bitmap(path);
        Require(rendered.PixelSize.Width > 0, "The surviving local contact sheet must export a valid image.");

        async Task<Window> OpenContactSheetAsync(bool localOnly)
        {
            page.Grid.Selection.Clear();
            foreach (MediaLibraryTileRow row in Rows(page).Where(row => localOnly ? row.Entry.Thread == Chan || row.Entry.Thread == ComparisonChan
                : row.Entry.BooruPostId == "124" || row.Entry.Thread == Chan))
                page.Grid.Selection.Select(row.Index);
            Require(page.SelectedTiles.Count == 2, "The contact sheet content fixture must select two originals.");
            await MediaPageChecks.ClickMediaSelectionActionAsync(page, "MediaSelectionContactSheet", "media.selection.contact-sheet");
            Window? dialog = null;
            await UntilAsync(() => (dialog = shell.OwnedWindows.SingleOrDefault(window => window.IsVisible
                && AutomationProperties.GetAutomationId(window) == "MediaContactSheetOptions")) != null);
            return dialog!;
        }
    }

    private static async Task<MediaComparisonDialog> OpenComparisonAsync(MainWindow shell, MediaPage page, bool localOnly = false)
    {
        page.Grid.Selection.Clear();
        foreach (MediaLibraryTileRow row in Rows(page).Where(row => localOnly ? row.Entry.Thread == Chan || row.Entry.Thread == ComparisonChan
            : row.Entry.BooruPostId == "124" || row.Entry.Thread == Chan))
            page.Grid.Selection.Select(row.Index);
        Button compare = C<Button>(page, "MediaSelectionCompare");
        await UntilAsync(() => compare.IsEffectivelyVisible && compare.IsEffectivelyEnabled);
        compare.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await UntilAsync(() => shell.OwnedWindows.OfType<MediaComparisonDialog>().Any(dialog => dialog.IsVisible));
        return shell.OwnedWindows.OfType<MediaComparisonDialog>().Single(dialog => dialog.IsVisible);
    }

    private static async Task SetComparisonCeilingAsync(DesktopSessionHost host, BooruPostClaimRating ceiling)
    {
        BooruContentProfileSnapshot before = await host.ReadBooruContentForEditAsync().WaitAsync(Deadline);
        BooruContentProfileSnapshot after = await host.SaveBooruContentAsync(new BooruContentEdit(before, ceiling, null)).WaitAsync(Deadline);
        Require(after.Settings.MaximumRating == ceiling && after.Revision > before.Revision,
            $"The real profile store did not publish the {ceiling} ceiling.");
    }

    private sealed record ComparisonPane(Canvas Viewport, TextBlock Caption, Image Image);

    private static ComparisonPane[] Panes(MediaComparisonDialog dialog) =>
        new[] { "MediaCompareLeft", "MediaCompareRight" }.Select(id =>
        {
            Canvas viewport = dialog.GetVisualDescendants().OfType<Canvas>()
                .Single(canvas => AutomationProperties.GetAutomationId(canvas) == id);
            TextBlock caption = dialog.GetVisualDescendants().OfType<TextBlock>()
                .Single(text => AutomationProperties.GetAutomationId(text) == id + "Caption");
            return new ComparisonPane(viewport, caption, viewport.Children.OfType<Image>().Single());
        }).ToArray();

    private static void RequireComparisonCleared(IEnumerable<ComparisonPane> panes, string phase)
    {
        Require(panes.All(pane => pane.Image.Source == null && string.IsNullOrEmpty(pane.Caption.Text)
            && ToolTip.GetTip(pane.Caption) == null && string.IsNullOrEmpty(AutomationProperties.GetName(pane.Viewport))),
            phase + ": comparison pixels, filenames, tooltips and accessibility names must all be absent.");
    }
}
