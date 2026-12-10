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

namespace MeowChan.DesktopTests;

/// <summary>
/// Targeted regressions for Fable UI pass P9 (B11, B17): compact list rows without raw checksums
/// in Favorites Overview and Ratings Manager, plus two-column equal-width Media Conflicts cards.
/// </summary>
[Collection("Avalonia global state")]
public sealed class ListRowsAndConflictCardsTests
{
    [Fact]
    public void FavoritesOverviewHidesChecksumInRowRevealsItInDetailsAndTooltipAndKeepsKeyboardActivation() => BooruComponentDispatcher.Run(async () =>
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

            TextBlock[] labels = list.GetVisualDescendants().OfType<TextBlock>()
                .Where(block => block.Name == "FavoriteRowLabel").ToArray();
            SelectableTextBlock[] details = list.GetVisualDescendants().OfType<SelectableTextBlock>()
                .Where(block => block.Name == "FavoriteRowDetails").ToArray();
            DisclosureButton[] toggles = list.GetVisualDescendants().OfType<DisclosureButton>()
                .Where(button => button.Name == "FavoriteRowDetailsToggle").ToArray();

            Assert.Equal(2, labels.Length);
            Assert.Equal(2, details.Length);
            Assert.Equal(2, toggles.Length);

            // Default row shows place, filename and size only; asset ID and SHA-256 stay in the tooltip and Details.
            Assert.Equal("4chan /g/ 123 · dialog-frame-0.png · 1 KiB", labels[0].Text);
            Assert.Equal("4chan /g/ 123 · dialog-frame-1.png · 2 KiB", labels[1].Text);
            Assert.All(labels, label =>
            {
                Assert.DoesNotContain(sha0, label.Text ?? string.Empty, StringComparison.Ordinal);
                Assert.DoesNotContain(sha1, label.Text ?? string.Empty, StringComparison.Ordinal);
                Assert.DoesNotContain("asset0", label.Text ?? string.Empty, StringComparison.Ordinal);
                Assert.DoesNotContain("asset1", label.Text ?? string.Empty, StringComparison.Ordinal);
            });
            Assert.All(details, detail => Assert.False(detail.IsVisible));

            StackPanel firstRowRoot = Assert.IsType<StackPanel>(Assert.IsType<Grid>(labels[0].Parent).Parent);
            string firstTip = Assert.IsType<string>(ToolTip.GetTip(firstRowRoot));
            Assert.Contains("asset0", firstTip, StringComparison.Ordinal);
            Assert.Contains(sha0, firstTip, StringComparison.Ordinal);
            Assert.Equal(Texts.T("action.details") + ", " + labels[0].Text, AutomationProperties.GetName(toggles[0]));

            IconGlyph firstChevron = Assert.Single(toggles[0].GetVisualDescendants().OfType<IconGlyph>());
            Assert.Equal(WorkspaceIcons.ChevronRight, firstChevron.Role);

            // Details toggle and selectable checksum stay interactive parts so Enter/double-click never open the gallery.
            Assert.True(ItemActivation.IsOwnedByInteractivePart(toggles[0], list));
            Assert.True(ItemActivation.IsOwnedByInteractivePart(details[0], list));
            Assert.False(ItemActivation.IsOwnedByInteractivePart(labels[0], list));

            // Expanding Details on row 0 reveals the full identity and SHA-256 without opening row 1.
            toggles[0].IsChecked = true;
            ContextGestures.Settle(dialog);
            Assert.True(details[0].IsVisible);
            Assert.True(details[0].IsEffectivelyVisible);
            Assert.Contains("asset0", details[0].Text ?? string.Empty, StringComparison.Ordinal);
            Assert.Contains(sha0, details[0].Text ?? string.Empty, StringComparison.Ordinal);
            Assert.Equal(WorkspaceIcons.ChevronDown, firstChevron.Role);
            Assert.False(details[1].IsVisible);

            // Filtering preserves the expanded state for matching rows.
            search.Text = "dialog-frame-0";
            ContextGestures.Settle(dialog);
            Assert.Equal(1, list.ItemCount);
            SelectableTextBlock filteredDetails = Assert.Single(list.GetVisualDescendants().OfType<SelectableTextBlock>(),
                block => block.Name == "FavoriteRowDetails");
            Assert.True(filteredDetails.IsVisible);
            Assert.Contains(sha0, filteredDetails.Text ?? string.Empty, StringComparison.Ordinal);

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

                double defaultWidth = AssertTwoColumnCards(dialog, rows);

                // Arming Promote confirmation stretches all three buttons in the card together; Escape restores them.
                Button firstPromote = dialog.RowsForTests.Children[0].GetVisualDescendants().OfType<Button>()
                    .Single(button => button.Name == "MediaConflictPromote");
                firstPromote.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                ContextGestures.Settle(dialog);
                AssertTwoColumnCards(dialog, rows);

                dialog.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
                ContextGestures.Settle(dialog);
                Assert.True(dialog.IsVisible);
                Assert.InRange(AssertTwoColumnCards(dialog, rows), defaultWidth - 1, defaultWidth + 1);

                // At minimum width (stacked preview below the list), cards stay two-column with equal button widths.
                BooruReviewTestPlatform.Resize(dialog, WorkspaceMetrics.DialogMinimumSize(DialogSize.XL).Width);
                ContextGestures.Settle(dialog);
                AssertTwoColumnCards(dialog, rows);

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

    private static double AssertTwoColumnCards(MediaConflictsDialog dialog, MediaConflictRow[] rows)
    {
        double? sharedButtonWidth = null;
        for (int index = 0; index < rows.Length; index++)
        {
            Border card = Assert.IsType<Border>(dialog.RowsForTests.Children[index]);
            StackPanel info = card.GetVisualDescendants().OfType<StackPanel>().Single(panel => panel.Name == "MediaConflictInfo");
            StackPanel actions = card.GetVisualDescendants().OfType<StackPanel>().Single(panel => panel.Name == "MediaConflictActions");
            TextBlock location = card.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Name == "MediaConflictLocation");
            TextBlock status = card.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Name == "MediaConflictStatus");
            TextBlock activeSize = card.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Name == "MediaConflictActiveSize");
            TextBlock candidateSize = card.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Name == "MediaConflictCandidateSize");
            Button keep = card.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "MediaConflictKeep");
            Button promote = card.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "MediaConflictPromote");
            Button discard = card.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "MediaConflictDiscard");

            Assert.Equal(0, Grid.GetColumn(info));
            Assert.Equal(1, Grid.GetColumn(actions));
            Point infoOrigin = Assert.IsType<Point>(info.TranslatePoint(default, card));
            Point actionsOrigin = Assert.IsType<Point>(actions.TranslatePoint(default, card));
            Assert.True(actionsOrigin.X >= infoOrigin.X + info.Bounds.Width - 0.5,
                $"Expected two-column layout, got info right {infoOrigin.X + info.Bounds.Width} and actions left {actionsOrigin.X}.");

            Assert.True(keep.Bounds.Width > 0);
            Assert.InRange(Math.Abs(keep.Bounds.Width - promote.Bounds.Width), 0, 0.5);
            Assert.InRange(Math.Abs(keep.Bounds.Width - discard.Bounds.Width), 0, 0.5);
            if (sharedButtonWidth is { } expectedWidth)
                Assert.InRange(Math.Abs(keep.Bounds.Width - expectedWidth), 0, 0.5);
            else
                sharedButtonWidth = keep.Bounds.Width;

            Assert.Equal($"{rows[index].Resource.Source} /{rows[index].Resource.Board}/ {rows[index].Resource.Thread}", location.Text);
            Assert.DoesNotContain("·", location.Text ?? string.Empty, StringComparison.Ordinal);
            Assert.Equal(Texts.T("transfer.conflicts.status.open"), status.Text);
            Assert.Equal(Texts.T("transfer.conflicts.compare.active") + " " + SizeText.Format(rows[index].ActiveBytes), activeSize.Text);
            Assert.Equal(Texts.T("transfer.conflicts.compare.candidate") + " " + SizeText.Format(rows[index].CandidateBytes), candidateSize.Text);
            string tip = Assert.IsType<string>(ToolTip.GetTip(card));
            Assert.Contains(rows[index].CandidateSha256, tip, StringComparison.Ordinal);
        }
        return sharedButtonWidth!.Value;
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
