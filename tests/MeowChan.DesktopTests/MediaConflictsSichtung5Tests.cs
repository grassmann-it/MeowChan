using System.Security.Cryptography;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Storage;

namespace MeowChan.DesktopTests;

/// <summary>
/// Targeted regressions for Tom's Sichtung 5 (Media Conflicts):
/// 1. Single equal-width decision row below the comparison, jumping to the next open conflict and keeping focus/keyboard/Esc intact.
/// 2. Compact list cards with dual active/alternative thumbnails, short location and status, without checksums or layout shifts.
/// 3. Clear localized labels in all 12 languages while preserving the three action semantics, confirmations and status guards.
/// </summary>
[Collection("Localization")]
public sealed class MediaConflictsSichtung5Tests : IDisposable
{
    private readonly string _previousLanguage = Texts.Language;

    public MediaConflictsSichtung5Tests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage(_previousLanguage);
    }

    [Fact]
    public void EmptyComparisonShrinksAfterLoading() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        MediaConflictsDialog dialog = new(
            (_, _, _) => Task.FromResult(new MediaConflictPage(0, [])),
            (_, _, _) => throw new InvalidOperationException());
        dialog.Show();
        try
        {
            WaitUntil(dialog, () => Find<WorkspaceEmptyState>(dialog, "MediaConflictsEmpty").IsVisible
                && dialog.ClientSize == new Size(640, 400), "compact empty conflict list");
            Assert.False(Find<Grid>(dialog, "MediaConflictActions").IsVisible);
        }
        finally { dialog.Close(); }
    });

    [Fact]
    public void DecisionRowStandsOnceBelowComparisonAndJumpsToNextOpenConflictPreservingFocusAndKeyboardNavigation() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            string activeSha = new('d', 64);
            List<MediaConflictRow> store =
            [
                new(new string('1', 64), new ResourceId("4chan", "g", "100"), activeSha, new string('a', 64), 100, 200, MediaConflictUserStatus.Open),
                new(new string('2', 64), new ResourceId("4chan", "g", "101"), activeSha, new string('b', 64), 100, 210, MediaConflictUserStatus.Open),
                new(new string('3', 64), new ResourceId("4chan", "g", "102"), activeSha, new string('c', 64), 100, 220, MediaConflictUserStatus.Discarded),
                new(new string('4', 64), new ResourceId("4chan", "g", "103"), activeSha, new string('e', 64), 100, 230, MediaConflictUserStatus.Open)
            ];
            List<(string Id, MediaConflictUserAction Action)> decisions = [];
            MediaConflictsDialog dialog = new(
                (offset, limit, _) => Task.FromResult(new MediaConflictPage(store.Count + 2, store.Skip(offset).Take(limit).ToArray())),
                (id, action, _) =>
                {
                    decisions.Add((id, action));
                    int index = store.FindIndex(row => row.Id == id);
                    store[index] = store[index] with
                    {
                        Status = action switch
                        {
                            MediaConflictUserAction.Keep => MediaConflictUserStatus.Kept,
                            MediaConflictUserAction.Promote => MediaConflictUserStatus.Promoted,
                            _ => MediaConflictUserStatus.Discarded
                        }
                    };
                    return Task.FromResult(MediaConflictActionOutcome.Applied);
                });
            dialog.Show();
            try
            {
                BooruReviewTestPlatform.Resize(dialog, WorkspaceMetrics.DialogPreferredSize(DialogSize.XL).Width);
                WaitUntil(dialog, () => dialog.RowsForTests.Children.Count == store.Count, "four conflict rows loaded");

                // Single decision row below comparison, equal width & height, centered icon+label group, stretched More button.
                Assert.Empty(dialog.RowsForTests.GetVisualDescendants().OfType<Button>());
                Grid actions = Find<Grid>(dialog, "MediaConflictActions");
                Button discard = Find<Button>(dialog, "MediaConflictDiscard");
                Button promote = Find<Button>(dialog, "MediaConflictPromote");
                Button keep = Find<Button>(dialog, "MediaConflictKeep");
                Button more = Find<Button>(dialog, "MediaConflictsMore");
                Assert.Equal(HorizontalAlignment.Stretch, more.HorizontalAlignment);
                Assert.True(more.Bounds.Width > 200);

                double onePixel = 1 / dialog.RenderScaling;
                Assert.InRange(Math.Abs(discard.Bounds.Width - promote.Bounds.Width), 0, onePixel);
                Assert.InRange(Math.Abs(discard.Bounds.Width - keep.Bounds.Width), 0, onePixel);
                Assert.InRange(Math.Abs(discard.Bounds.Height - promote.Bounds.Height), 0, 0.5);
                Assert.InRange(Math.Abs(discard.Bounds.Height - keep.Bounds.Height), 0, 0.5);
                foreach (Button iconButton in new[] { promote, keep, more })
                {
                    IconLabel group = Assert.Single(iconButton.GetVisualDescendants().OfType<IconLabel>());
                    Point iconOrigin = Assert.IsType<Point>(group.IconSlot.TranslatePoint(default, iconButton));
                    Point labelOrigin = Assert.IsType<Point>(group.Label.TranslatePoint(default, iconButton));
                    double leftMargin = iconOrigin.X;
                    double rightMargin = iconButton.Bounds.Width - (labelOrigin.X + group.Label.Bounds.Width);
                    Assert.True(iconOrigin.X > 12, "Stretched button icon should move inward with the centered label group.");
                    Assert.InRange(Math.Abs(leftMargin - rightMargin), 0, 14);
                }

                // Roving IsTabStop: only the selected row is a tab stop; Home/End/Up/Down navigate rows and withdraw pending confirmations.
                Assert.Equal([true, false, false, false], dialog.RowsForTests.Children.Select(c => c.IsTabStop));
                Click(promote);
                Assert.Equal(Texts.T("transfer.conflicts.confirmPromoteWithSize", SizeText.Format(200)), promote.Content);
                Control row0 = dialog.RowsForTests.Children[0];
                Assert.True(row0.Focus(NavigationMethod.Tab));
                row0.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.End });
                WaitUntil(dialog, () => dialog.SelectedRow?.Id == store[3].Id, "End selects last conflict");
                Assert.Equal(Texts.T("transfer.conflicts.promote"), promote.Content);
                Assert.Equal([false, false, false, true], dialog.RowsForTests.Children.Select(c => c.IsTabStop));

                // Deciding conflict 3 (last row) wraps around to the first open conflict (row 0), keeping focus on the enabled button.
                Assert.True(keep.Focus(NavigationMethod.Tab));
                Click(keep);
                WaitUntil(dialog, () => decisions.Count == 1 && dialog.SelectedRow?.Id == store[0].Id, "decision wraps to row 0");
                Assert.Equal((store[3].Id, MediaConflictUserAction.Keep), decisions[0]);
                Assert.Same(keep, dialog.FocusManager?.GetFocusedElement());

                // Deciding conflict 0 advances to conflict 1.
                Click(keep);
                WaitUntil(dialog, () => decisions.Count == 2 && dialog.SelectedRow?.Id == store[1].Id, "decision advances to row 1");
                Assert.Equal((store[0].Id, MediaConflictUserAction.Keep), decisions[1]);

                // Deciding conflict 1 ( the last remaining open conflict, since row 2 is Discarded and rows 0 & 3 are Kept)
                // stays on row 1 because no Open conflict remains, and moves focus off the now-disabled buttons onto the active card.
                Assert.True(discard.Focus(NavigationMethod.Tab));
                Click(discard);
                Assert.Contains("danger", discard.Classes);
                Click(discard);
                WaitUntil(dialog, () => decisions.Count == 3 && !discard.IsEnabled, "final open conflict decided");
                Assert.Equal((store[1].Id, MediaConflictUserAction.Discard), decisions[2]);
                Assert.Equal(store[1].Id, dialog.SelectedRow?.Id);
                Assert.Same(dialog.RowsForTests.Children[1], dialog.FocusManager?.GetFocusedElement());
            }
            finally { if (dialog.IsVisible) dialog.Close(); }
        });

    [Fact]
    public void ConflictCardsKeepUnrelatedThumbnailsAfterADecisionAndClearThemForPrivacy() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory folder = new();
            using LocalPreviewScope privacy = new();
            byte[] activePng = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAABEAAAALCAIAAAAWQvFQAAAAF0lEQVR4nGO8oxHAQCJgIlXDqJ5hqQcAEJEBagzqPS4AAAAASUVORK5CYII=");
            byte[] candidatePng = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAgAAAAICAIAAABLbSncAAAAEUlEQVR4nGMQMgnDihiGlgQALKknAeyzZJgAAAAASUVORK5CYII=");
            DateTimeOffset savedAt = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

            MediaConflictPreview BuildPreview(ResourceId resource, string name, byte[] bytes, int width, int height)
            {
                string path = Path.Combine(folder.Path, name);
                if (!File.Exists(path)) File.WriteAllBytes(path, bytes);
                MediaAssetReference asset = new(name, "100", "original", name, path, bytes.Length,
                    Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), string.Empty, name, true)
                { Md5 = Convert.ToBase64String(MD5.HashData(bytes)) };
                MediaAssetSnapshot manifest = new(folder.Path, MediaManifestStatus.Available, 1, "fixture", [asset]);
                return new(new GalleryEntry(new(resource, folder.Path, name), manifest, asset, null, null, false, true),
                    null, width, height, savedAt);
            }

            TaskCompletionSource releaseReads = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Dictionary<string, int> previewReads = new();
            MediaConflictRow MakeRow(string thread, char fill)
            {
                ResourceId resource = new("4chan", "g", thread);
                MediaConflictPreview active = BuildPreview(resource, "active.png", activePng, 17, 11);
                MediaConflictPreview candidate = BuildPreview(resource, "candidate.png", candidatePng, 8, 8);
                string sha = new(fill, 64);
                return new(sha, resource, active.Original!.Asset.Sha256, sha, activePng.Length, candidatePng.Length, MediaConflictUserStatus.Open)
                {
                    ReadPreviews = async _ =>
                    {
                        previewReads[thread] = previewReads.GetValueOrDefault(thread) + 1;
                        await releaseReads.Task;
                        return (active, candidate);
                    }
                };
            }

            MediaConflictRow[] rows = [MakeRow("100", 'a'), MakeRow("101", 'b'), MakeRow("102", 'c')];
            MediaConflictsDialog dialog = new(
                (_, _, _) => Task.FromResult(new MediaConflictPage(rows.Length, rows)),
                (id, _, _) =>
                {
                    Assert.Equal(rows[0].Id, id);
                    rows[0] = rows[0] with { Status = MediaConflictUserStatus.Kept };
                    return Task.FromResult(MediaConflictActionOutcome.Applied);
                },
                localPreview: privacy.For(LocalPreviewArea.Archive));
            dialog.Show();
            try
            {
                BooruReviewTestPlatform.Resize(dialog, WorkspaceMetrics.DialogPreferredSize(DialogSize.XL).Width);
                WaitUntil(dialog, () => dialog.RowsForTests.Children.Count == rows.Length, "cards created before thumbnail decode");
                dialog.UpdateLayout();
                Rect[] beforeDecode = dialog.RowsForTests.Children.Select(card => card.Bounds).ToArray();

                releaseReads.TrySetResult();
                await BooruTestSupport.WaitAsync(() => dialog.RowsForTests.Children.All(card =>
                    card.GetVisualDescendants().OfType<Image>()
                        .Where(img => img.Name is "MediaConflictActiveThumbImage" or "MediaConflictCandidateThumbImage")
                        .All(img => img.Source != null)), "both selected and unselected card thumbnails decoded");
                dialog.UpdateLayout();
                Rect[] afterDecode = dialog.RowsForTests.Children.Select(card => card.Bounds).ToArray();

                // Fixed 36x36 thumbnail slots keep card bounds stable when bitmaps arrive (no layout shift or cycle).
                Assert.Equal(beforeDecode, afterDecode);
                foreach (string pane in new[] { "MediaConflictActive", "MediaConflictCandidate" })
                {
                    var comparison = Find<Canvas>(dialog, pane);
                    Image panePreview = Assert.Single(comparison.Children.OfType<Image>());
                    Assert.NotNull(panePreview.Source);
                    MediaPictureHoverTests.AssertPictureSurvivesHover(dialog, panePreview);
                }

                for (int index = 0; index < rows.Length; index++)
                {
                    Border card = Assert.IsType<Border>(dialog.RowsForTests.Children[index]);
                    string[] visibleTexts = card.GetVisualDescendants().OfType<TextBlock>()
                        .Select(block => block.Text ?? string.Empty).ToArray();
                    Assert.Equal([$"4chan /g/ {rows[index].Resource.Thread}", "open"], visibleTexts);
                    string tip = Assert.IsType<string>(ToolTip.GetTip(card));
                    string name = AutomationProperties.GetName(card) ?? string.Empty;
                    foreach (string surface in visibleTexts.Append(tip).Append(name))
                    {
                        Assert.DoesNotContain(rows[index].CandidateSha256[..12], surface, StringComparison.OrdinalIgnoreCase);
                        Assert.DoesNotContain(rows[index].ActiveSha256[..12], surface, StringComparison.OrdinalIgnoreCase);
                    }
                }

                Control untouched = dialog.RowsForTests.Children[2];
                var previousPixels = untouched.GetVisualDescendants().OfType<Image>().Select(image => image.Source).ToArray();
                Assert.Equal(2, previousPixels.Length);
                Assert.All(previousPixels, source => Assert.NotNull(source));
                Assert.Equal(1, previewReads["102"]);
                Click(Find<Button>(dialog, "MediaConflictKeep"));
                await BooruTestSupport.WaitAsync(() => !ReferenceEquals(untouched, dialog.RowsForTests.Children.ElementAtOrDefault(2)),
                    "conflict cards rebound after the decision");
                var keptPixels = dialog.RowsForTests.Children[2].GetVisualDescendants().OfType<Image>().Select(image => image.Source).ToArray();
                Assert.Equal(previousPixels.Length, keptPixels.Length);
                for (int i = 0; i < previousPixels.Length; ++i) Assert.Same(previousPixels[i], keptPixels[i]);
                Assert.Equal(1, previewReads["102"]);

                // Turning local preview privacy on clears all card thumbnail bitmaps immediately; turning it off reloads them.
                privacy.Apply(new Config { LocalMediaPreviewPrivacyEnabled = true, LocalMediaPreviewPrivacyArchive = true });
                WaitUntil(dialog, () => dialog.RowsForTests.Children.All(card =>
                    card.GetVisualDescendants().OfType<Image>().All(img => img.Source == null)), "privacy clears card thumbnails");
                privacy.ToggleSession(LocalPreviewArea.Archive);
                await BooruTestSupport.WaitAsync(() => dialog.RowsForTests.Children.All(card =>
                    card.GetVisualDescendants().OfType<Image>().Count(img => img.Source != null) == 2),
                    "privacy off restores card thumbnails");

                BooruReviewTestPlatform.Resize(dialog, 800);
                Canvas viewport = Find<Canvas>(dialog, "MediaConflictActive");
                Image preview = Assert.Single(viewport.Children.OfType<Image>());
                WaitUntil(dialog, () => dialog.Bounds.Width < 900 && preview.Source != null && preview.Width > 0,
                    "the stacked comparison preview is ready");
                Point pointer = Assert.IsType<Point>(viewport.TranslatePoint(new Point(viewport.Bounds.Width / 2, 20), dialog));
                double fittedWidth = preview.Width;
                dialog.MouseWheel(pointer, new Vector(0, 1), RawInputModifiers.None);
                Assert.Equal(fittedWidth, preview.Width);
                dialog.MouseWheel(pointer, new Vector(0, 1), OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control);
                Assert.True(preview.Width > fittedWidth);
            }
            finally
            {
                releaseReads.TrySetResult();
                if (dialog.IsVisible) dialog.Close();
            }
        });

    [Fact]
    public void AllTwelveLanguagesTranslateConflictLabelsAndKeepAllThreeActionMeaningsConfirmationsAndGuards() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Assert.Equal(12, Texts.Languages.Count);

            string activeSha = new('d', 64);
            List<MediaConflictRow> store =
            [
                new(new string('1', 64), new ResourceId("4chan", "g", "200"), activeSha, new string('a', 64), 1024, 2048, MediaConflictUserStatus.Open),
                new(new string('2', 64), new ResourceId("4chan", "g", "201"), activeSha, new string('b', 64), 1024, 4096, MediaConflictUserStatus.Kept),
                new(new string('3', 64), new ResourceId("4chan", "g", "202"), activeSha, new string('c', 64), 1024, 8192, MediaConflictUserStatus.Promoted)
            ];
            List<(string Id, MediaConflictUserAction Action)> calls = [];
            MediaConflictsDialog dialog = new(
                (_, _, _) => Task.FromResult(new MediaConflictPage(store.Count, store.ToArray())),
                (id, action, _) =>
                {
                    calls.Add((id, action));
                    return Task.FromResult(MediaConflictActionOutcome.Applied);
                });
            dialog.Show();
            try
            {
                WaitUntil(dialog, () => dialog.RowsForTests.Children.Count == 3, "three rows loaded");
                Button discard = Find<Button>(dialog, "MediaConflictDiscard");
                Button promote = Find<Button>(dialog, "MediaConflictPromote");
                Button keep = Find<Button>(dialog, "MediaConflictKeep");
                TextBlock listTitle = Find<TextBlock>(dialog, "MediaConflictsListTitle");
                Canvas leftPane = Find<Canvas>(dialog, "MediaConflictActive");
                Canvas rightPane = Find<Canvas>(dialog, "MediaConflictCandidate");

                foreach (LanguageInfo language in Texts.Languages)
                {
                    Texts.SetLanguage(language.Code);
                    WaitUntil(dialog, () => Equals(keep.Content, Texts.T("transfer.conflicts.keep")),
                        "language switch applied for " + language.Code);

                    string heading = Texts.T("transfer.conflicts.listCount", 3);
                    string activeTitle = Texts.T("transfer.conflicts.compare.active");
                    string candidateTitle = Texts.T("transfer.conflicts.compare.candidate");
                    string discardText = Texts.T("transfer.conflicts.discard");
                    string promoteText = Texts.T("transfer.conflicts.promote");
                    string keepText = Texts.T("transfer.conflicts.keep");
                    string confirmDiscard = Texts.T("transfer.conflicts.confirmDiscardWithSize", "2 KiB");
                    string confirmPromote = Texts.T("transfer.conflicts.confirmPromoteWithSize", "2 KiB");

                    Assert.Equal(heading, listTitle.Text);
                    Assert.Equal(activeTitle, AutomationProperties.GetName(leftPane));
                    Assert.Equal(candidateTitle, AutomationProperties.GetName(rightPane));
                    Assert.NotEqual(activeTitle, candidateTitle);
                    Assert.Equal(3, new HashSet<string>(StringComparer.Ordinal) { discardText, promoteText, keepText }.Count);
                    Assert.DoesNotContain("{0}", heading, StringComparison.Ordinal);
                    Assert.DoesNotContain("{0}", confirmDiscard, StringComparison.Ordinal);
                    Assert.DoesNotContain("{0}", confirmPromote, StringComparison.Ordinal);

                    Assert.Equal(discardText + ", 4chan /g/ 200", AutomationProperties.GetName(discard));
                    Assert.Equal(promoteText + ", 4chan /g/ 200", AutomationProperties.GetName(promote));
                    Assert.Equal(keepText + ", 4chan /g/ 200", AutomationProperties.GetName(keep));
                }

                Texts.SetLanguage("en");
                WaitUntil(dialog, () => Equals(keep.Content, "Keep both"), "English restored");

                // Status guards: Open enables all three; Kept enables Keep active (Discard) + Use alternative (Promote) only; Promoted enables none.
                Assert.True(discard.IsEnabled && promote.IsEnabled && keep.IsEnabled);
                dialog.RowsForTests.Children[1].Focus(NavigationMethod.Tab);
                WaitUntil(dialog, () => dialog.SelectedRow?.Id == store[1].Id, "Kept row selected");
                Assert.True(discard.IsEnabled && promote.IsEnabled && !keep.IsEnabled);
                Assert.Equal("Use alternative, 4chan /g/ 201", AutomationProperties.GetName(promote));

                dialog.RowsForTests.Children[2].Focus(NavigationMethod.Tab);
                WaitUntil(dialog, () => dialog.SelectedRow?.Id == store[2].Id, "Promoted row selected");
                Assert.True(!discard.IsEnabled && !promote.IsEnabled && !keep.IsEnabled);

                // Action meanings & confirmations on row 0: Keep active -> two-step Discard, Use alternative -> two-step Promote, Keep both -> immediate Keep.
                dialog.RowsForTests.Children[0].Focus(NavigationMethod.Tab);
                WaitUntil(dialog, () => dialog.SelectedRow?.Id == store[0].Id, "Open row selected");

                Click(discard);
                Assert.Empty(calls);
                Assert.Contains("danger", discard.Classes);
                Click(discard);
                WaitUntil(dialog, () => calls.Count == 1, "Discard recorded");
                Assert.Equal((store[0].Id, MediaConflictUserAction.Discard), calls[0]);

                Click(promote);
                Assert.Single(calls);
                KeyEventArgs escaped = PressEscape(dialog);
                Assert.True(escaped.Handled && dialog.IsVisible);
                Assert.Equal("Use alternative", promote.Content);
                Click(promote);
                Click(promote);
                WaitUntil(dialog, () => calls.Count == 2, "Promote recorded");
                Assert.Equal((store[0].Id, MediaConflictUserAction.Promote), calls[1]);

                Click(keep);
                WaitUntil(dialog, () => calls.Count == 3, "Keep recorded");
                Assert.Equal((store[0].Id, MediaConflictUserAction.Keep), calls[2]);
            }
            finally { if (dialog.IsVisible) dialog.Close(); }
        });

    private static T Find<T>(Window dialog, string name) where T : Control =>
        dialog.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);

    private static void Click(Button button)
    {
        Assert.True(button.IsEnabled);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static KeyEventArgs PressEscape(Window dialog)
    {
        KeyEventArgs escape = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape };
        dialog.RaiseEvent(escape);
        return escape;
    }

    private static void WaitUntil(Window dialog, Func<bool> condition, string stage) =>
        Assert.True(SpinWait.SpinUntil(() =>
        {
            Dispatcher.UIThread.RunJobs();
            if (dialog.IsVisible) dialog.UpdateLayout();
            return condition();
        }, TimeSpan.FromSeconds(4)), stage);
}
