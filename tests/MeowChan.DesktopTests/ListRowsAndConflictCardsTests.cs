using System.Security.Cryptography;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Favorites;
using MeowChan.Interfaces;
using MeowChan.Ratings;
using MeowChan.Storage;

namespace MeowChan.DesktopTests;

/// <summary>
/// Targeted regressions for Fable UI pass P9 (B11, B17): compact list rows without raw checksums
/// in Favorites Overview and Ratings Manager, plus two-column equal-width Media Conflicts cards.
/// </summary>
[Collection("Avalonia global state")]
public sealed class ListRowsAndConflictCardsTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FavoriteDialogCancelsOnceEvenWhenNativeCloseFollowsModalCompletion(bool closeFirst) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Window dialog = new() { Width = 480, Height = 320 };
            int stops = 0, closed = 0;
            dialog.Closed += (_, _) => closed++;
            TaskCompletionSource modal = new(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                using (CancellationTokenSource operations = new())
                {
                    Task lifetime = ArchivePage.RunFavoriteDialogAsync(dialog, () =>
                    {
                        dialog.Show();
                        return modal.Task;
                    }, () =>
                    {
                        stops++;
                        operations.Cancel();
                    });
                    Assert.False(operations.IsCancellationRequested);
                    if (closeFirst)
                    {
                        dialog.Close();
                        Assert.True(operations.IsCancellationRequested);
                        Assert.False(lifetime.IsCompleted);
                    }
                    modal.SetResult();
                    await lifetime.WaitAsync(BooruComponentDispatcher.Cancellation);
                    Assert.True(operations.IsCancellationRequested);
                    Assert.Equal(1, stops);
                }
                // This was an ObjectDisposedException in the delayed AppKit callback.
                if (!closeFirst) dialog.Close();
                Assert.Equal(1, closed);
                Assert.Equal(1, stops);
            }
            finally
            {
                modal.TrySetResult();
                if (dialog.IsVisible) dialog.Close();
            }
        });

    [Fact]
    public void FavoritesGridKeepsIdentityInSelectionDetailsAndUsesTheRemainingFilterWidth() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previousLanguage = Texts.Language;
        Texts.Initialize();
        Texts.SetLanguage("en");
        string sha0 = new('a', 64);
        string sha1 = new('b', 64);
        FavoriteEntry[] entries =
        [
            new(new FavoriteAssetKey(new ResourceId("4chan", "g", "123"), "asset0", "original", sha0), 1024, "dialog-frame-0.png"),
            new(new FavoriteAssetKey(new ResourceId("4chan", "g", "123"), "asset1", "original", sha1), 2048, "dialog-frame-1.png")
        ];
        ArchivePage page = new()
        {
            GetFavorites = () => entries,
            ResolveFavoriteAssets = (_, _) => Task.FromResult(
                new FavoriteResolutionSnapshot(Array.Empty<FavoriteExportAsset>(), Array.Empty<FavoriteEntry>()))
        };
        Window owner = new() { Width = 1000, Height = 750, Content = page };
        Window? dialog = null;
        Task? shown = null;
        try
        {
            owner.Show();
            owner.PlatformImpl?.Activated?.Invoke();
            ContextGestures.Settle(owner);

            shown = page.OpenFavoritesOverviewAsync();
            await BooruTestSupport.WaitAsync(
                () => owner.OwnedWindows.Any(window => window.Name == "FavoritesOverviewDialog"),
                "favorites overview opened");
            dialog = Assert.Single(owner.OwnedWindows, window => window.Name == "FavoritesOverviewDialog");
            ListBox list = dialog.GetVisualDescendants().OfType<ListBox>().Single(control => control.Name == "FavoritesList");
            TextBox search = dialog.GetVisualDescendants().OfType<TextBox>().Single(control => control.Name == "FavoritesSearch");
            await BooruTestSupport.WaitAsync(() => list.ItemCount == entries.Length, "favorites rows loaded");
            ContextGestures.Settle(dialog);

            Assert.IsType<InspectorMediaGrid>(list);
            Point rightSearch = search.TranslatePoint(new Point(search.Bounds.Width, 0), dialog)!.Value;
            Point rightList = list.TranslatePoint(new Point(list.Bounds.Width, 0), dialog)!.Value;
            Assert.InRange(Math.Abs(rightSearch.X - rightList.X), 0, 1);
            for (int i = 0; i < entries.Length; i++)
            {
                Control tile = Assert.IsAssignableFrom<Control>(list.ContainerFromIndex(i));
                FavoriteEntry entry = entries[i];
                string thread = ThreadTitlePresentation.WithBoard(entry.Key.Thread,
                    ThreadTitlePresentation.Display(entry.Key.Thread, null));
                string expected = entry.OriginalFileName + " · " + thread;
                Assert.Equal(expected, ToolTip.GetTip(tile));
                Assert.Equal(expected, AutomationProperties.GetName(tile));
            }
            list.SelectedIndex = 0;
            ContextGestures.Settle(dialog);
            var toggle = Assert.Single(dialog.GetVisualDescendants().OfType<Expander>(),
                control => control.Name == "FavoriteRowDetailsToggle");
            var details = Assert.IsType<SelectableTextBlock>(Assert.IsType<ScrollViewer>(toggle.Content).Content);
            Assert.Equal("FavoriteRowDetails", details.Name);
            Assert.False(toggle.IsExpanded);
            Assert.False(TopLevel.GetTopLevel(details) == dialog && details.IsEffectivelyVisible);
            Assert.Equal(Texts.T("action.details") + " · " + entries[0].OriginalFileName, AutomationProperties.GetName(toggle));

            toggle.IsExpanded = true;
            ContextGestures.Settle(dialog);
            Assert.True(details.IsEffectivelyVisible);
            Assert.Contains("asset0", details.Text ?? string.Empty, StringComparison.Ordinal);
            Assert.Contains(sha0, details.Text ?? string.Empty, StringComparison.Ordinal);
            Assert.DoesNotContain(sha1, details.Text ?? string.Empty, StringComparison.Ordinal);

            search.Text = "dialog-frame-0";
            ContextGestures.Settle(dialog);
            Assert.Equal(1, list.ItemCount);
            Assert.Equal(0, list.SelectedIndex);
            Assert.True(toggle.IsExpanded);
            Assert.True(details.IsEffectivelyVisible);
            Assert.Contains(sha0, details.Text ?? string.Empty, StringComparison.Ordinal);

            // Escape closes the dialog cleanly even with row details expanded.
            dialog.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            await shown.WaitAsync(BooruComponentDispatcher.Cancellation);
            Assert.False(dialog.IsVisible);
        }
        finally
        {
            if (dialog is { IsVisible: true }) dialog.Close();
            if (shown != null)
            {
                try { await shown.WaitAsync(TimeSpan.FromSeconds(2)); }
                catch (TimeoutException) { }
            }
            owner.Close();
            page.EndLifetime();
            Texts.Initialize();
            Texts.SetLanguage(previousLanguage);
        }
    });

    [Fact]
    public void FavoriteSelectionUsesLocalPictureAndEscapeClosesTheStageBeforeTheDialog() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory folder = new();
        byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGP4z8AAAAMBAQDJ/pLvAAAAAElFTkSuQmCC");
        string path = Path.Combine(folder.Path, "favorite.png");
        File.WriteAllBytes(path, png);
        string sha = Convert.ToHexString(SHA256.HashData(png)).ToLowerInvariant();
        ResourceId thread = new("4chan", "g", "123");
        MediaAssetReference asset = new("a", "m", "original", "favorite.png", path, png.Length, sha, "", "favorite.png", true);
        MediaAssetSnapshot manifest = new(folder.Path, MediaManifestStatus.Available, null, null, [asset]);
        FavoriteExportAsset available = FavoriteExportAsset.From(thread, manifest, asset);
        FavoriteEntry favorite = new(available.Key, png.Length, "favorite.png");
        ArchivePage page = new()
        {
            GetFavorites = () => [favorite],
            ResolveFavoriteAssets = (_, _) => Task.FromResult(new FavoriteResolutionSnapshot([available], []))
        };
        Window owner = new() { Width = 1000, Height = 750, Content = page };
        owner.Show();
        Task shown = page.OpenFavoritesOverviewAsync();
        try
        {
            Window dialog = Assert.Single(owner.OwnedWindows, window => window.Name == "FavoritesOverviewDialog");
            InspectorMediaGrid grid = Assert.Single(dialog.GetVisualDescendants().OfType<InspectorMediaGrid>());
            DialogMediaStage stage = Assert.Single(dialog.GetVisualDescendants().OfType<DialogMediaStage>());
            await BooruTestSupport.WaitAsync(() => grid.ItemCount == 1, "local favorite loaded");
            ContextGestures.Settle(dialog);
            Assert.False(stage.IsVisible);
            grid.SelectedIndex = 0;
            await BooruTestSupport.WaitAsync(() => stage.GetVisualDescendants().OfType<Image>().Any(image => image.Source != null),
                "favorite stage decoded the selected original");
            Assert.True(stage.IsVisible);
            dialog.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            Assert.False(stage.IsVisible);
            Assert.True(dialog.IsVisible);
            Assert.Equal(0, grid.SelectedIndex);
            dialog.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            await shown.WaitAsync(BooruComponentDispatcher.Cancellation);
        }
        finally
        {
            foreach (Window dialog in owner.OwnedWindows.ToArray()) dialog.Close();
            owner.Close();
            page.EndLifetime();
        }
    });

    [Fact]
    public void MediaRatingsManagerHidesChecksumBehindDetailsAndRefreshesLanguagesInPlace() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previousLanguage = Texts.Language;
        Texts.Initialize();
        Texts.SetLanguage("en");
        try
        {
            using TempDirectory temp = new();
            string profile = CreateProfile(temp.Path);
            await using DesktopSessionHost host = new(profile, Array.Empty<IImageBoard>());
            await host.StartAsync();
            Assert.Equal(DesktopSessionState.Ready, host.State);

            FavoriteAssetKey firstKey = new(new ResourceId("4chan", "g", "201"), "alpha.png", "original", new string('a', 64));
            FavoriteAssetKey secondKey = new(new ResourceId("4chan", "g", "202"), "beta.png", "original", new string('b', 64));
            MediaRatingEntry firstEntry = new(firstKey, 5);
            MediaRatingEntry secondEntry = new(secondKey, 3);
            await host.SetMediaRatingAsync(firstKey, 5, BooruComponentDispatcher.Cancellation);
            await host.SetMediaRatingAsync(secondKey, 3, BooruComponentDispatcher.Cancellation);

            using MediaRatingsManagerDialog dialog = new(host);
            try
            {
                dialog.Show();
                dialog.PlatformImpl?.Activated?.Invoke();
                ListBox list = dialog.GetVisualDescendants().OfType<ListBox>().Single(control => control.Name == "MediaRatingsList");
                await BooruTestSupport.WaitAsync(() => list.ItemCount == 2, "saved ratings loaded");
                ContextGestures.Settle(dialog);

                Border identityCard = dialog.GetVisualDescendants().OfType<Border>().Single(control => control.Name == "MediaRatingsIdentityCard");
                TextBlock identitySummary = dialog.GetVisualDescendants().OfType<TextBlock>().Single(control => control.Name == "MediaRatingsIdentitySummary");
                DisclosureButton detailsToggle = dialog.GetVisualDescendants().OfType<DisclosureButton>().Single(control => control.Name == "MediaRatingsIdentityDetailsToggle");
                TextBox identityDetails = dialog.GetVisualDescendants().OfType<TextBox>().Single(control => control.Name == "MediaRatingsIdentity");
                Button remove = dialog.GetVisualDescendants().OfType<Button>().Single(control => control.Name == "MediaRatingsRemove");
                WrapPanel actions = dialog.GetVisualDescendants().OfType<WrapPanel>().Single(panel => panel.Name == DialogFooter.ActionsName);
                Button cancel = actions.Children.OfType<Button>().Single(button => Equals(button.Content, MediaRatingText.Catalog("media.rating.cancel")));

                list.SelectedIndex = 0;
                ContextGestures.Settle(dialog);

                // Default selection shows concise summary without SHA-256; checksum is in tooltip and collapsed Details.
                Assert.True(identityCard.IsVisible);
                Assert.Equal(MediaRatingText.Summary(firstEntry), identitySummary.Text);
                Assert.DoesNotContain(firstKey.Sha256, identitySummary.Text ?? string.Empty, StringComparison.Ordinal);
                Assert.False(identityDetails.IsVisible);
                Assert.Contains(firstKey.Sha256, Assert.IsType<string>(ToolTip.GetTip(identityCard)), StringComparison.Ordinal);

                ListBoxItem firstItem = list.GetVisualDescendants().OfType<ListBoxItem>().First();
                StackPanel firstRowPanel = Assert.Single(firstItem.GetVisualDescendants().OfType<StackPanel>());
                Assert.Contains(firstKey.Sha256, Assert.IsType<string>(ToolTip.GetTip(firstRowPanel)), StringComparison.Ordinal);

                IconGlyph chevron = Assert.Single(detailsToggle.GetVisualDescendants().OfType<IconGlyph>());
                Assert.Equal(WorkspaceIcons.ChevronRight, chevron.Role);

                // Expanding Details shows the selectable localized checksum and follows selection changes.
                detailsToggle.IsChecked = true;
                ContextGestures.Settle(dialog);
                Assert.True(identityDetails.IsVisible);
                Assert.Equal(MediaRatingText.Checksum(firstKey), identityDetails.Text);
                Assert.Equal(WorkspaceIcons.ChevronDown, chevron.Role);

                list.SelectedIndex = 1;
                ContextGestures.Settle(dialog);
                Assert.Equal(MediaRatingText.Summary(secondEntry), identitySummary.Text);
                Assert.True(identityDetails.IsVisible);
                Assert.Equal(MediaRatingText.Checksum(secondKey), identityDetails.Text);

                // Language refresh updates summary, Details label, checksum and tooltip without closing Details.
                foreach (string language in new[] { "de", "fr", "en" })
                {
                    Texts.SetLanguage(language);
                    ContextGestures.Settle(dialog);
                    Assert.Equal(MediaRatingText.Summary(secondEntry), identitySummary.Text);
                    Assert.Equal(MediaRatingText.Checksum(secondKey), identityDetails.Text);
                    Assert.Equal(Texts.T("action.details"), AutomationProperties.GetName(detailsToggle));
                    Assert.Contains(secondKey.Sha256, Assert.IsType<string>(ToolTip.GetTip(identityCard)), StringComparison.Ordinal);
                    Assert.True(identityDetails.IsVisible);
                }

                // Removal confirmation keeps the summary free of raw SHA-256 and Escape cancels confirmation before closing.
                remove.Command!.Execute(remove.CommandParameter);
                ContextGestures.Settle(dialog);
                Assert.True(cancel.IsVisible);
                Assert.Equal(MediaRatingText.Catalog("media.rating.confirmRemove") + "\n" + MediaRatingText.Summary(secondEntry),
                    identitySummary.Text);
                Assert.DoesNotContain(secondKey.Sha256, identitySummary.Text ?? string.Empty, StringComparison.Ordinal);
                Assert.Equal(MediaRatingText.Checksum(secondKey), identityDetails.Text);

                dialog.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
                ContextGestures.Settle(dialog);
                Assert.True(dialog.IsVisible);
                Assert.False(cancel.IsVisible);

                dialog.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
                ContextGestures.Settle(dialog);
                Assert.False(dialog.IsVisible);
            }
            finally { if (dialog.IsVisible) dialog.Close(); }
        }
        finally
        {
            Texts.Initialize();
            Texts.SetLanguage(previousLanguage);
        }
    });

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    [InlineData("fr")]
    public void MediaConflictsCardUsesTwoColumnsAndEqualWidthButtonsAtDefaultAndMinimumSizes(string language) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previousLanguage = Texts.Language;
        Texts.Initialize();
        Texts.SetLanguage(language);
        try
        {
            string activeSha = new('d', 64);
            string firstSha = new('a', 64);
            string secondSha = new('b', 64);
            MediaConflictRow[] rows =
            [
                new(firstSha, new ResourceId("4chan", "g", "100"), activeSha, firstSha, 10, 20, MediaConflictUserStatus.Open),
                new(secondSha, new ResourceId("4chan", "g", "101"), activeSha, secondSha, 10, 21, MediaConflictUserStatus.Open)
            ];
            MediaConflictsDialog dialog = new(
                (_, _, _) => Task.FromResult(new MediaConflictPage(rows.Length, rows)),
                (_, _, _) => Task.FromResult(MediaConflictActionOutcome.Applied));
            dialog.Show();
            try
            {
                await BooruTestSupport.WaitAsync(() => dialog.RowsForTests.Children.Count == rows.Length, "conflict cards loaded");
                BooruReviewTestPlatform.Resize(dialog, WorkspaceMetrics.DialogPreferredSize(DialogSize.XL).Width);
                ContextGestures.Settle(dialog);

                double defaultWidth = AssertConflictCardsAndDecisionRow(dialog, rows);

                // Arming Promote confirmation keeps all three buttons on one equal-width, equal-height row; Escape restores them.
                Button promote = dialog.GetVisualDescendants().OfType<Button>()
                    .Single(button => button.Name == "MediaConflictPromote");
                promote.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                ContextGestures.Settle(dialog);
                AssertConflictCardsAndDecisionRow(dialog, rows);

                dialog.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
                ContextGestures.Settle(dialog);
                Assert.True(dialog.IsVisible);
                Assert.InRange(AssertConflictCardsAndDecisionRow(dialog, rows), defaultWidth - 1, defaultWidth + 1);

                // At minimum width (stacked preview below the list), cards stay two-column (thumbnails + info)
                // and the single decision row below the comparison keeps equal button widths and heights.
                BooruReviewTestPlatform.Resize(dialog, WorkspaceMetrics.DialogMinimumSize(DialogSize.XL).Width);
                ContextGestures.Settle(dialog);
                AssertConflictCardsAndDecisionRow(dialog, rows);

                promote.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                ContextGestures.Settle(dialog);
                AssertConflictCardsAndDecisionRow(dialog, rows);

                dialog.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
                ContextGestures.Settle(dialog);
                Assert.True(dialog.IsVisible);

                dialog.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
                ContextGestures.Settle(dialog);
                Assert.False(dialog.IsVisible);
            }
            finally { if (dialog.IsVisible) dialog.Close(); }
        }
        finally
        {
            Texts.Initialize();
            Texts.SetLanguage(previousLanguage);
        }
    });

    private static double AssertConflictCardsAndDecisionRow(MediaConflictsDialog dialog, MediaConflictRow[] rows)
    {
        TextBlock listTitle = dialog.GetVisualDescendants().OfType<TextBlock>()
            .Single(block => block.Name == "MediaConflictsListTitle");
        Assert.Equal(Texts.T("transfer.conflicts.listCount", rows.Length), listTitle.Text);

        for (int index = 0; index < rows.Length; index++)
        {
            Border card = Assert.IsType<Border>(dialog.RowsForTests.Children[index]);
            StackPanel thumbs = card.GetVisualDescendants().OfType<StackPanel>().Single(panel => panel.Name == "MediaConflictThumbnails");
            Border activeThumb = thumbs.GetVisualDescendants().OfType<Border>().Single(frame => frame.Name == "MediaConflictActiveThumbnail");
            Border candidateThumb = thumbs.GetVisualDescendants().OfType<Border>().Single(frame => frame.Name == "MediaConflictCandidateThumbnail");
            StackPanel info = card.GetVisualDescendants().OfType<StackPanel>().Single(panel => panel.Name == "MediaConflictInfo");
            TextBlock location = card.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Name == "MediaConflictLocation");
            TextBlock status = card.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Name == "MediaConflictStatus");

            Assert.Empty(card.GetVisualDescendants().OfType<Button>());
            Assert.Equal(0, Grid.GetColumn(thumbs));
            Assert.Equal(1, Grid.GetColumn(info));
            Assert.Equal(36, activeThumb.Bounds.Width);
            Assert.Equal(36, activeThumb.Bounds.Height);
            Assert.Equal(36, candidateThumb.Bounds.Width);
            Assert.Equal(36, candidateThumb.Bounds.Height);
            Point thumbsOrigin = Assert.IsType<Point>(thumbs.TranslatePoint(default, card));
            Point infoOrigin = Assert.IsType<Point>(info.TranslatePoint(default, card));
            Assert.True(infoOrigin.X >= thumbsOrigin.X + thumbs.Bounds.Width - 0.5,
                $"Expected thumbnails left of info, got thumbs right {thumbsOrigin.X + thumbs.Bounds.Width} and info left {infoOrigin.X}.");

            Assert.Equal($"{rows[index].Resource.Source} /{rows[index].Resource.Board}/ {rows[index].Resource.Thread}", location.Text);
            Assert.DoesNotContain("·", location.Text ?? string.Empty, StringComparison.Ordinal);
            Assert.Equal(Texts.T("transfer.conflicts.status.open"), status.Text);
            string tip = Assert.IsType<string>(ToolTip.GetTip(card));
            string accessibleName = AutomationProperties.GetName(card) ?? string.Empty;
            Assert.DoesNotContain(rows[index].CandidateSha256[..12], tip, StringComparison.Ordinal);
            Assert.DoesNotContain(rows[index].ActiveSha256[..12], tip, StringComparison.Ordinal);
            Assert.DoesNotContain(rows[index].CandidateSha256[..12], accessibleName, StringComparison.Ordinal);
            Assert.DoesNotContain(rows[index].ActiveSha256[..12], accessibleName, StringComparison.Ordinal);
        }

        Grid actions = dialog.GetVisualDescendants().OfType<Grid>().Single(panel => panel.Name == "MediaConflictActions");
        ScrollViewer comparison = dialog.GetVisualDescendants().OfType<ScrollViewer>().Single(panel => panel.Name == "MediaConflictComparisonScroll");
        Button discard = actions.Children.OfType<Button>().Single(button => button.Name == "MediaConflictDiscard");
        Button promote = actions.Children.OfType<Button>().Single(button => button.Name == "MediaConflictPromote");
        Button keep = actions.Children.OfType<Button>().Single(button => button.Name == "MediaConflictKeep");

        Point comparisonOrigin = Assert.IsType<Point>(comparison.TranslatePoint(default, dialog));
        Point actionsOrigin = Assert.IsType<Point>(actions.TranslatePoint(default, dialog));
        Assert.True(actionsOrigin.Y >= comparisonOrigin.Y + comparison.Bounds.Height - 0.5);

        Assert.True(discard.Bounds.Width > 0);
        double onePixel = 1 / dialog.RenderScaling;
        Assert.InRange(Math.Abs(discard.Bounds.Width - promote.Bounds.Width), 0, onePixel);
        Assert.InRange(Math.Abs(discard.Bounds.Width - keep.Bounds.Width), 0, onePixel);
        Assert.InRange(Math.Abs(discard.Bounds.Height - promote.Bounds.Height), 0, 0.5);
        Assert.InRange(Math.Abs(discard.Bounds.Height - keep.Bounds.Height), 0, 0.5);
        Point discardOrigin = Assert.IsType<Point>(discard.TranslatePoint(default, actions));
        Point promoteOrigin = Assert.IsType<Point>(promote.TranslatePoint(default, actions));
        Point keepOrigin = Assert.IsType<Point>(keep.TranslatePoint(default, actions));
        Assert.InRange(Math.Abs(discardOrigin.Y - promoteOrigin.Y), 0, 0.5);
        Assert.InRange(Math.Abs(discardOrigin.Y - keepOrigin.Y), 0, 0.5);
        Assert.True(promoteOrigin.X > discardOrigin.X + discard.Bounds.Width - 0.5);
        Assert.True(keepOrigin.X > promoteOrigin.X + promote.Bounds.Width - 0.5);

        return discard.Bounds.Width;
    }

    private static string CreateProfile(string root)
    {
        string profile = Path.Combine(root, "profile");
        Directory.CreateDirectory(profile);
        new Config
        {
            DownloadPath = Path.Combine(root, "downloads"),
            DownloadsPaused = true,
            SaveUrlsOnExit = false,
            AutomaticUpdateChecks = false,
            MinimumFreeSpaceGiB = 0
        }.SaveConfig(profile);
        return profile;
    }
}
