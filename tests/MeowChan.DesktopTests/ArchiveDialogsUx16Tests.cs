using System.Security.Cryptography;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Storage;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ArchiveDialogsUx16Tests : IDisposable
{
    private readonly string _previousLanguage = Texts.Language;

    public ArchiveDialogsUx16Tests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage(_previousLanguage);
    }

    [Theory]
    [InlineData("de", true)]
    [InlineData("ru", false)]
    [InlineData("ko", true)]
    public void MediaConflictsComparisonFollowsArrowsResizesAndKeepsMetadataWhenOneFileIsMissing(string language, bool light)
        => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory folder = new();
        Texts.SetLanguage(language);
        Assert.Equal(language, Texts.Language);
        byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAABEAAAALCAIAAAAWQvFQAAAAF0lEQVR4nGO8oxHAQCJgIlXDqJ5hqQcAEJEBagzqPS4AAAAASUVORK5CYII=");
        byte[] secondPng = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAgAAAAICAIAAABLbSncAAAAEUlEQVR4nGMQMgnDihiGlgQALKknAeyzZJgAAAAASUVORK5CYII=");
        ResourceId resource = new("4chan", "g", "100");
        DateTimeOffset savedAt = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
        MediaConflictPreview active = Preview("active.png", png, true, 17, 11);
        MediaConflictPreview candidate = Preview("candidate.png", secondPng, true, 8, 8);
        MediaConflictPreview missing = Preview("missing.png", secondPng, false, 2560, 1440);
        int decisions = 0;
        MediaConflictRow[] rows = [Row(candidate, 'a'), Row(missing, 'b')];
        MediaConflictsDialog dialog = new((_, _, _) => Task.FromResult(new MediaConflictPage(rows.Length, rows)),
            (_, _, _) => { decisions++; return Task.FromResult(MediaConflictActionOutcome.Applied); })
        {
            RequestedThemeVariant = light ? Avalonia.Styling.ThemeVariant.Light : Avalonia.Styling.ThemeVariant.Dark
        };
        dialog.Show();
        try
        {
            BooruReviewTestPlatform.Resize(dialog, 900);
            Canvas left = Find<Canvas>(dialog, "MediaConflictActive");
            Canvas right = Find<Canvas>(dialog, "MediaConflictCandidate");
            Image leftImage = Assert.IsType<Image>(Assert.Single(left.Children));
            Image rightImage = Assert.IsType<Image>(Assert.Single(right.Children));
            WaitUntil(dialog, () => leftImage.Source != null && rightImage.Source != null, "both preview files decoded");
            Assert.Equal(Texts.T("transfer.conflicts.compare.active"), AutomationProperties.GetName(left));
            Assert.Equal(Texts.T("transfer.conflicts.compare.candidate"), AutomationProperties.GetName(right));
            Assert.Contains("17 × 11", Find<TextBlock>(dialog, "MediaConflictActiveMetadata").Text);
            Assert.Contains("8 × 8", Find<TextBlock>(dialog, "MediaConflictCandidateMetadata").Text);
            Assert.Equal(1, Grid.GetColumn(Find<Grid>(dialog, "MediaConflictComparison").Children[1]));

            Control first = dialog.RowsForTests.Children[0];
            Control second = dialog.RowsForTests.Children[1];
            Assert.True(first.Focus(NavigationMethod.Tab));
            first.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Down });
            Assert.Same(second, dialog.FocusManager?.GetFocusedElement());
            TextBlock placeholder = Find<TextBlock>(dialog, "MediaConflictCandidatePlaceholder");
            TextBlock metadata = Find<TextBlock>(dialog, "MediaConflictCandidateMetadata");
            WaitUntil(dialog, () => leftImage.Source != null && placeholder.Text == Texts.T("transfer.conflicts.compare.missing"),
                "the selected row has one readable file and one placeholder");
            Assert.Null(rightImage.Source);
            Assert.Contains("2560 × 1440", metadata.Text);
            Assert.Contains(SizeText.Format(secondPng.Length), metadata.Text);
            Assert.Contains(savedAt.ToLocalTime().ToString("g", Texts.Culture), metadata.Text);

            BooruReviewTestPlatform.Resize(dialog, 899);
            Grid comparison = Find<Grid>(dialog, "MediaConflictComparison");
            Assert.Equal(1, Grid.GetRow(Find<ScrollViewer>(dialog, "MediaConflictComparisonScroll")));
            Assert.Equal(1, Grid.GetRow(comparison.Children[1]));
            Assert.Same(second, dialog.FocusManager?.GetFocusedElement());
            second.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Up });
            WaitUntil(dialog, () => rightImage.Source != null, "Up restores the preceding comparison");
            Assert.Same(first, dialog.FocusManager?.GetFocusedElement());
            Assert.Equal(0, decisions);
        }
        finally { dialog.Close(); }

        MediaConflictPreview Preview(string name, byte[] bytes, bool exists, int width, int height)
        {
            string path = Path.Combine(folder.Path, name);
            if (exists) File.WriteAllBytes(path, bytes);
            MediaAssetReference asset = new(name, "100", "original", name, path, bytes.Length,
                Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), string.Empty, name, true)
            { Md5 = Convert.ToBase64String(MD5.HashData(bytes)) };
            MediaAssetSnapshot manifest = new(folder.Path, MediaManifestStatus.Available, 1, "fixture", [asset]);
            return new(new GalleryEntry(new(resource, folder.Path, name), manifest, asset, null, null, false, true),
                null, width, height, savedAt);
        }

        MediaConflictRow Row(MediaConflictPreview other, char id) => new(new string(id, 64), resource, active.Original!.Asset.Sha256,
            other.Original!.Asset.Sha256, png.Length, secondPng.Length, MediaConflictUserStatus.Open)
        {
            ReadPreviews = _ => Task.FromResult<(MediaConflictPreview?, MediaConflictPreview?)>((active, other))
        };
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MediaConflictPreviewReadsOnlyWhenPrivacyAllowsClearPixels(bool booru) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using LocalPreviewScope privacy = new();
        privacy.Apply(new Config { LocalMediaPreviewPrivacyEnabled = !booru, LocalMediaPreviewPrivacyArchive = true });
        int reads = 0;
        bool allowBooru = false;
        ResourceId resource = booru ? BooruMediaIdentity.Thread("100") : new("4chan", "g", "100");
        MediaConflictRow row = new("conflict", resource, new string('a', 64), new string('b', 64), 100, 200, MediaConflictUserStatus.Open)
        {
            ReadPreviews = _ =>
            {
                reads++;
                return Task.FromResult<(MediaConflictPreview?, MediaConflictPreview?)>((null, null));
            }
        };
        MediaConflictsDialog dialog = new((_, _, _) => Task.FromResult(new MediaConflictPage(1, [row])),
            (_, _, _) => Task.FromResult(MediaConflictActionOutcome.Applied), localPreview: privacy.For(LocalPreviewArea.Archive),
            allowsBooruPreview: (_, _) => Volatile.Read(ref allowBooru));
        dialog.Show();
        try
        {
            BooruReviewTestPlatform.Resize(dialog, 900);
            TextBlock active = Find<TextBlock>(dialog, "MediaConflictActivePlaceholder");
            TextBlock candidate = Find<TextBlock>(dialog, "MediaConflictCandidatePlaceholder");
            await BooruTestSupport.WaitAsync(() => active.Text == Texts.T("booru.previewPrivacy.hidden"), "conflict preview hidden");
            Assert.Equal(active.Text, candidate.Text);
            Assert.Equal(0, reads);

            if (booru)
            {
                Volatile.Write(ref allowBooru, true);
                dialog.RefreshBooruPreviewPrivacy();
            }
            else privacy.ToggleSession(LocalPreviewArea.Archive);
            await BooruTestSupport.WaitAsync(() => reads == 1, "conflict preview allowed to read");
        }
        finally { dialog.Close(); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MediaConflictMutationWaitsForSupersededPreviewToFinish(bool reclaim) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken firstRead = default;
        bool firstFinished = false;
        int mutations = 0;
        MediaConflictRow first = new("first", new("4chan", "g", "100"), new string('a', 64), new string('b', 64),
            100, 200, MediaConflictUserStatus.Open)
        {
            ReadPreviews = async token =>
            {
                firstRead = token;
                await release.Task;
                firstFinished = true;
                return (null, null);
            }
        };
        MediaConflictRow second = first with { Id = "second", ReadPreviews = null };
        MediaConflictsDialog dialog = new((_, _, _) => Task.FromResult(new MediaConflictPage(2, [first, second])),
            (_, action, _) =>
            {
                Assert.Equal(MediaConflictUserAction.Promote, action);
                Assert.True(firstFinished);
                mutations++;
                return Task.FromResult(MediaConflictActionOutcome.Applied);
            }, _ => Task.FromResult(new MediaReclaimSummary(1, 200)), _ =>
            {
                Assert.True(firstFinished);
                mutations++;
                return Task.FromResult(new MediaReclaimSummary(1, 200));
            });
        dialog.Show();
        try
        {
            BooruReviewTestPlatform.Resize(dialog, 900);
            await BooruTestSupport.WaitAsync(() => firstRead.CanBeCanceled, "first conflict preview started");
            Control row = dialog.RowsForTests.Children[0];
            Assert.True(row.Focus(NavigationMethod.Tab));
            row.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Down });
            Assert.True(firstRead.IsCancellationRequested);
            Button ActionButton() => Find<Button>(dialog, reclaim ? "MediaConflictsReclaim" : "MediaConflictPromote");

            object? initialText = ActionButton().Content;
            Click(ActionButton());
            await BooruTestSupport.WaitAsync(() => !Equals(initialText, ActionButton().Content), "conflict action confirmation shown");
            Click(ActionButton());
            Assert.Equal(0, mutations);
            Assert.False(Find<Button>(dialog, "MediaConflictsClose").IsEnabled);
            release.TrySetResult();
            await BooruTestSupport.WaitAsync(() => mutations == 1 && Find<Button>(dialog, "MediaConflictsClose").IsEnabled,
                "conflict action after preview teardown");
        }
        finally
        {
            release.TrySetResult();
            dialog.Close();
        }
    });

    [Fact]
    public void MediaConflictComparisonFollowsSelectionWhileLoadingMore() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        TaskCompletionSource<MediaConflictPage> more = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource firstReadFinished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken firstRead = default;
        bool secondReadStarted = false;
        MediaConflictRow first = new("first", new("4chan", "g", "100"), new string('a', 64), new string('b', 64),
            100, 200, MediaConflictUserStatus.Open)
        {
            ReadPreviews = async token =>
            {
                firstRead = token;
                await firstReadFinished.Task;
                return (null, null);
            }
        };
        MediaConflictRow second = first with
        {
            Id = "second",
            CandidateBytes = 777,
            ReadPreviews = _ =>
            {
                secondReadStarted = true;
                return Task.FromResult<(MediaConflictPreview?, MediaConflictPreview?)>((null, null));
            }
        };
        MediaConflictsDialog dialog = new(
            (offset, _, _) => offset == 0 ? Task.FromResult(new MediaConflictPage(3, [first, second])) : more.Task,
            (_, _, _) => Task.FromResult(MediaConflictActionOutcome.Applied));
        dialog.Show();
        Button? close = null;
        Exception? failure = null;
        try
        {
            ContextGestures.Settle(dialog);
            close = Find<Button>(dialog, "MediaConflictsClose");
            await BooruTestSupport.WaitAsync(() =>
            {
                dialog.UpdateLayout();
                return firstRead.CanBeCanceled && dialog.GetVisualDescendants().OfType<TextBlock>().Any(text =>
                    text.Name == "MediaConflictCandidateMetadata" && text.IsEffectivelyVisible && text.Bounds.Width > 0);
            }, "visible MediaConflictCandidateMetadata while the first comparison is loading");
            TextBlock metadata = Find<TextBlock>(dialog, "MediaConflictCandidateMetadata");
            Assert.Contains(SizeText.Format(first.CandidateBytes), metadata.Text);
            Click(Find<Button>(dialog, "MediaConflictsMore"));
            Assert.False(close.IsEnabled);

            Control row = dialog.RowsForTests.Children[0];
            Assert.True(row.Focus(NavigationMethod.Tab));
            row.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Down });
            Assert.Same(dialog.RowsForTests.Children[1], dialog.FocusManager?.GetFocusedElement());
            Assert.Contains(SizeText.Format(second.CandidateBytes), metadata.Text);
            Assert.True(firstRead.IsCancellationRequested);
            Assert.False(secondReadStarted);

            firstReadFinished.SetResult();
            more.SetResult(new MediaConflictPage(3, [second with { Id = "third", ReadPreviews = null }]));
            await BooruTestSupport.WaitAsync(() => secondReadStarted && close.IsEnabled, "selected comparison restarted");
            Assert.Contains(SizeText.Format(second.CandidateBytes), metadata.Text);
        }
        catch (Exception error)
        {
            failure = error;
            throw;
        }
        finally
        {
            firstReadFinished.TrySetResult();
            more.TrySetResult(new MediaConflictPage(2, []));
            try
            {
                if (close != null) await BooruTestSupport.WaitAsync(() => close.IsEnabled, "pagination ended");
            }
            catch (Exception cleanup) when (failure != null) { failure.Data["Pagination"] = cleanup; }
            finally { dialog.Close(); }
        }
    });

    [Fact]
    public void MediaConflictsDialogGatesActionsWhileBusyRoutesFailuresToErrorStripAndShowsEmptyState() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        TaskCompletionSource<MediaConflictPage> loadGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int loadCalls = 0;
        MediaConflictsDialog emptyDialog = new(
            (_, _, _) => { loadCalls++; return loadGate.Task; },
            (_, _, _) => Task.FromResult(MediaConflictActionOutcome.Applied),
            _ => Task.FromResult(new MediaReclaimSummary(0, 0)),
            _ => Task.FromResult(new MediaReclaimSummary(0, 0)));
        emptyDialog.Show();
        try
        {
            WorkspaceEmptyState empty = Find<WorkspaceEmptyState>(emptyDialog, "MediaConflictsEmpty");
            Button reclaim = Find<Button>(emptyDialog, "MediaConflictsReclaim");
            WaitUntil(emptyDialog, () => loadCalls == 1 && empty.IsVisible, "initial conflict loading state");
            Assert.Equal(Texts.T("resume.history.loading"), empty.Sentence?.Text);
            Assert.False(reclaim.IsEnabled);
            Assert.True(reclaim.GetVisualAncestors().Any(ancestor => ancestor.Name == DialogFooter.LeadingName));

            loadGate.SetResult(new MediaConflictPage(0, []));
            WaitUntil(emptyDialog, () => reclaim.IsEnabled && empty.Sentence?.Text == Texts.T("transfer.conflicts.empty"),
                "empty conflict list state");
            Assert.True(empty.IsVisible);
            Assert.Empty(emptyDialog.RowsForTests.Children);
        }
        finally { emptyDialog.Close(); }

        string active = new('a', 64), candidate = new('b', 64);
        MediaConflictRow row = new(candidate, new ResourceId("4chan", "g", "100"), active, candidate,
            100, 200, MediaConflictUserStatus.Open);
        MediaConflictPage populatedPage = new(1, [row]);
        TaskCompletionSource<MediaConflictActionOutcome> decideGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<MediaConflictPage> reloadGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int reloads = 0, decides = 0;
        MediaConflictsDialog populated = new(
            (_, _, _) =>
            {
                reloads++;
                return reloads == 1 ? Task.FromResult(populatedPage) : reloadGate.Task;
            },
            (_, _, _) => { decides++; return decideGate.Task; },
            _ => Task.FromResult(new MediaReclaimSummary(2, 4096)),
            _ => Task.FromResult(new MediaReclaimSummary(2, 4096)));
        populated.Show();
        try
        {
            WaitUntil(populated, () => reloads == 1 && populated.RowsForTests.Children.Count == 1, "populated conflict row");
            Assert.False(Find<WorkspaceEmptyState>(populated, "MediaConflictsEmpty").IsVisible);
            Button close = Find<Button>(populated, "MediaConflictsClose");
            Assert.True(close.IsEnabled);

            Button discard = Find<Button>(populated, "MediaConflictDiscard");
            Assert.DoesNotContain("danger", discard.Classes);
            Click(discard);
            WaitUntil(populated, () => Find<Button>(populated, "MediaConflictDiscard").Classes.Contains("danger"),
                "discard confirmation danger style");
            Assert.Equal(0, decides);

            Button keep = Find<Button>(populated, "MediaConflictKeep");
            Button promote = Find<Button>(populated, "MediaConflictPromote");
            Button confirmDiscard = Find<Button>(populated, "MediaConflictDiscard");
            Button reclaim = Find<Button>(populated, "MediaConflictsReclaim");
            Click(keep);
            WaitUntil(populated, () => decides == 1 && !keep.IsEnabled, "in-flight conflict decision busy lock");
            Assert.False(keep.IsEnabled);
            Assert.False(promote.IsEnabled);
            Assert.False(confirmDiscard.IsEnabled);
            Assert.False(reclaim.IsEnabled);
            Assert.False(close.IsEnabled);

            decideGate.SetResult(MediaConflictActionOutcome.NotAllowed);
            WaitUntil(populated, () => reloads == 2, "reload started after conflict decision failure");
            Assert.False(close.IsEnabled);
            reloadGate.SetResult(populatedPage);
            WaitUntil(populated, () => reloads >= 2 && reclaim.IsEnabled
                && populated.ErrorForTests.Text == Texts.T("transfer.conflicts.error.action"),
                "conflict decision failure in ErrorStrip");
            Assert.True(close.IsEnabled);
            Control errorStrip = Find<Control>(populated, DialogFrame.ErrorStripName);
            Assert.True(errorStrip.IsVisible);
            Assert.Equal(string.Empty, Find<TextBlock>(populated, "MediaConflictsStatus").Text);

            Assert.DoesNotContain("danger", reclaim.Classes);
            Click(reclaim);
            WaitUntil(populated, () => reclaim.Classes.Contains("danger"), "reclaim confirmation danger style");
            Assert.True(reclaim.IsEnabled);
            Assert.True(close.IsEnabled);
        }
        finally
        {
            decideGate.TrySetResult(MediaConflictActionOutcome.NotAllowed);
            reloadGate.TrySetResult(populatedPage);
            populated.Close();
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MediaConflictsDialogRejectsCloseWhileBusyAndKeepsOperationTokenAlive(bool useWindowClose)
        => BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            TaskCompletionSource<MediaConflictPage> loadGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationToken operationToken = default;
            MediaConflictsDialog dialog = new((_, _, token) =>
            {
                operationToken = token;
                return loadGate.Task;
            }, (_, _, _) => Task.FromResult(MediaConflictActionOutcome.Applied));
            dialog.Show();
            try
            {
                WaitUntil(dialog, () => operationToken.CanBeCanceled, "initial load started");
                Button close = Find<Button>(dialog, "MediaConflictsClose");
                Assert.False(close.IsEnabled);
                bool closed = false;
                dialog.Closed += (_, _) => closed = true;

                if (useWindowClose) dialog.Close(); // Includes the native title-bar close route.
                else close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                Assert.False(closed);
                Assert.True(dialog.IsVisible);
                Assert.False(operationToken.IsCancellationRequested);

                loadGate.SetResult(new MediaConflictPage(0, []));
                WaitUntil(dialog, () => close.IsEnabled, "load settled and closing re-enabled");
                Assert.True(close.IsEffectivelyEnabled);
                Assert.False(operationToken.IsCancellationRequested);
                if (useWindowClose) dialog.Close();
                else Click(close);
                WaitUntil(dialog, () => closed && !dialog.IsVisible, "idle dialog closes");
                Assert.True(operationToken.IsCancellationRequested);
            }
            finally
            {
                loadGate.TrySetResult(new MediaConflictPage(0, []));
                if (dialog.IsVisible) dialog.Close();
            }
        });

    [Fact]
    public void MediaConflictsDialogEscapeStaysOpenWhileActionIsBusyAndClosesWhenIdle() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string active = new('a', 64), candidate = new('b', 64);
        MediaConflictRow row = new(candidate, new ResourceId("4chan", "g", "100"), active, candidate,
            100, 200, MediaConflictUserStatus.Open);
        TaskCompletionSource<MediaConflictActionOutcome> decideGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<MediaReclaimSummary> reclaimGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken decideToken = CancellationToken.None;
        CancellationToken reclaimToken = CancellationToken.None;
        int reloads = 0, decides = 0, reclaims = 0;
        bool closed = false;

        MediaConflictsDialog dialog = new(
            (_, _, _) => { reloads++; return Task.FromResult(new MediaConflictPage(1, [row])); },
            (_, _, ct) => { decides++; decideToken = ct; return decideGate.Task; },
            _ => Task.FromResult(new MediaReclaimSummary(2, 4096)),
            ct => { reclaims++; reclaimToken = ct; return reclaimGate.Task; });
        dialog.Closed += (_, _) => closed = true;
        dialog.Show();
        try
        {
            WaitUntil(dialog, () => reloads == 1 && dialog.RowsForTests.Children.Count == 1, "initial conflict row");
            Button close = Find<Button>(dialog, "MediaConflictsClose");

            // When idle, Escape withdraws a pending confirmation without closing the dialog.
            Click(Find<Button>(dialog, "MediaConflictDiscard"));
            WaitUntil(dialog, () => Find<Button>(dialog, "MediaConflictDiscard").Classes.Contains("danger"),
                "discard confirmation pending");
            KeyEventArgs cancelConfirm = PressEscape(dialog);
            Assert.True(cancelConfirm.Handled);
            Assert.False(closed);
            Assert.True(dialog.IsVisible);
            Assert.DoesNotContain("danger", Find<Button>(dialog, "MediaConflictDiscard").Classes);
            Assert.Equal(0, decides);

            // While a confirmed decision is in flight, Escape must stay handled without closing or cancelling the token.
            Click(Find<Button>(dialog, "MediaConflictDiscard"));
            WaitUntil(dialog, () => Find<Button>(dialog, "MediaConflictDiscard").Classes.Contains("danger"),
                "discard confirmation armed");
            Click(Find<Button>(dialog, "MediaConflictDiscard"));
            WaitUntil(dialog, () => decides == 1 && !Find<Button>(dialog, "MediaConflictDiscard").IsEnabled,
                "confirmed discard in flight");

            KeyEventArgs escapeWhileDeciding = PressEscape(dialog);
            Dispatcher.UIThread.RunJobs();
            Assert.True(escapeWhileDeciding.Handled);
            Assert.False(closed);
            Assert.True(dialog.IsVisible);
            Assert.True(decideToken.CanBeCanceled);
            Assert.False(decideToken.IsCancellationRequested);
            dialog.Close(); // Native/programmatic close cannot dispose the running decision's token either.
            Dispatcher.UIThread.RunJobs();
            Assert.False(closed);
            Assert.False(decideToken.IsCancellationRequested);
            Assert.Equal(1, reloads);
            Assert.Contains("danger", Find<Button>(dialog, "MediaConflictDiscard").Classes);
            Assert.False(Find<Button>(dialog, "MediaConflictDiscard").IsEnabled);

            decideGate.SetResult(MediaConflictActionOutcome.Applied);
            WaitUntil(dialog, () => reloads >= 2 && Find<Button>(dialog, "MediaConflictsReclaim").IsEnabled,
                "confirmed discard settled");
            Assert.DoesNotContain("danger", Find<Button>(dialog, "MediaConflictDiscard").Classes);
            Assert.True(close.IsEnabled);

            // While a confirmed reclaim is in flight, Escape must likewise keep the dialog open and the token active.
            Button reclaim = Find<Button>(dialog, "MediaConflictsReclaim");
            Click(reclaim);
            WaitUntil(dialog, () => reclaim.Classes.Contains("danger") && reclaim.IsEnabled, "reclaim confirmation armed");
            Click(reclaim);
            WaitUntil(dialog, () => reclaims == 1 && !reclaim.IsEnabled, "confirmed reclaim in flight");
            Assert.False(close.IsEnabled);

            KeyEventArgs escapeWhileReclaiming = PressEscape(dialog);
            Dispatcher.UIThread.RunJobs();
            Assert.True(escapeWhileReclaiming.Handled);
            Assert.False(closed);
            Assert.True(dialog.IsVisible);
            Assert.True(reclaimToken.CanBeCanceled);
            Assert.False(reclaimToken.IsCancellationRequested);
            dialog.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.False(closed);
            Assert.False(reclaimToken.IsCancellationRequested);
            Assert.Contains("danger", reclaim.Classes);
            Assert.False(reclaim.IsEnabled);

            reclaimGate.SetResult(new MediaReclaimSummary(2, 4096));
            WaitUntil(dialog, () => reclaim.IsEnabled && !reclaim.Classes.Contains("danger"),
                "confirmed reclaim settled");
            Assert.True(close.IsEnabled);
            Assert.False(reclaimToken.IsCancellationRequested);

            // Once idle with no pending confirmation, Escape closes the dialog.
            KeyEventArgs escapeWhenIdle = PressEscape(dialog);
            WaitUntil(dialog, () => closed && !dialog.IsVisible, "escape closes idle dialog");
            Assert.True(escapeWhenIdle.Handled);
            Assert.True(reclaimToken.IsCancellationRequested);
        }
        finally
        {
            decideGate.TrySetResult(MediaConflictActionOutcome.Applied);
            reclaimGate.TrySetResult(new MediaReclaimSummary(0, 0));
            if (dialog.IsVisible) dialog.Close();
        }
    });

    [Fact]
    public void MediaConflictsDialogRecoversFromInternalOperationCanceledExceptionWhileOpen() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        int initialLoadCalls = 0;
        MediaConflictsDialog emptyDialog = new(
            (_, _, _) =>
            {
                initialLoadCalls++;
                return Task.FromException<MediaConflictPage>(new OperationCanceledException("internal load timeout"));
            },
            (_, _, _) => Task.FromResult(MediaConflictActionOutcome.Applied),
            _ => Task.FromResult(new MediaReclaimSummary(0, 0)),
            _ => Task.FromResult(new MediaReclaimSummary(0, 0)));
        emptyDialog.Show();
        try
        {
            WorkspaceEmptyState empty = Find<WorkspaceEmptyState>(emptyDialog, "MediaConflictsEmpty");
            Button reclaim = Find<Button>(emptyDialog, "MediaConflictsReclaim");
            WaitUntil(emptyDialog, () => initialLoadCalls == 1 && reclaim.IsEnabled
                && emptyDialog.ErrorForTests.Text == Texts.T("transfer.conflicts.error.read"),
                "initial load internal cancellation recovery");
            Assert.True(Find<Button>(emptyDialog, "MediaConflictsClose").IsEnabled);
            Assert.False(empty.IsVisible);
            Assert.True(Find<Control>(emptyDialog, DialogFrame.ErrorStripName).IsVisible);
        }
        finally { emptyDialog.Close(); }

        string active = new('a', 64), candidate = new('b', 64);
        MediaConflictRow row = new(candidate, new ResourceId("4chan", "g", "100"), active, candidate,
            100, 200, MediaConflictUserStatus.Open);
        int loadCalls = 0, decideCalls = 0, previewCalls = 0, reclaimCalls = 0;
        MediaConflictsDialog populated = new(
            (offset, _, _) =>
            {
                loadCalls++;
                if (offset > 0)
                    return Task.FromException<MediaConflictPage>(new OperationCanceledException("internal page timeout"));
                return Task.FromResult(new MediaConflictPage(2, [row]));
            },
            (_, _, _) =>
            {
                decideCalls++;
                return Task.FromException<MediaConflictActionOutcome>(new OperationCanceledException("internal decide timeout"));
            },
            _ =>
            {
                previewCalls++;
                if (previewCalls == 1)
                    return Task.FromException<MediaReclaimSummary>(new OperationCanceledException("internal preview timeout"));
                return Task.FromResult(new MediaReclaimSummary(2, 4096));
            },
            _ =>
            {
                reclaimCalls++;
                return Task.FromException<MediaReclaimSummary>(new OperationCanceledException("internal reclaim timeout"));
            });
        populated.Show();
        try
        {
            WaitUntil(populated, () => loadCalls == 1 && populated.RowsForTests.Children.Count == 1
                && populated.GetVisualDescendants().OfType<Button>().Any(
                    button => button.Name == "MediaConflictsMore" && button.IsEffectivelyVisible && button.IsEnabled),
                "initial populated page");
            Button close = Find<Button>(populated, "MediaConflictsClose");
            Button more = Find<Button>(populated, "MediaConflictsMore");
            Button reclaim = Find<Button>(populated, "MediaConflictsReclaim");

            // Paging LoadAsync(append: true) throws an internal OperationCanceledException while dialog stays open.
            Click(more);
            WaitUntil(populated, () => loadCalls == 2 && more.IsEnabled && reclaim.IsEnabled
                && populated.ErrorForTests.Text == Texts.T("transfer.conflicts.error.read"),
                "paging load internal cancellation recovery");
            Assert.True(close.IsEnabled);
            Assert.True(Find<Button>(populated, "MediaConflictKeep").IsEnabled);

            // DecideAsync throws an internal OperationCanceledException while dialog stays open.
            Click(Find<Button>(populated, "MediaConflictKeep"));
            WaitUntil(populated, () => decideCalls == 1 && loadCalls == 3 && more.IsEnabled && reclaim.IsEnabled
                && populated.ErrorForTests.Text == Texts.T("transfer.conflicts.error.action"),
                "decide internal cancellation recovery");
            Assert.True(close.IsEnabled);
            Assert.True(Find<Button>(populated, "MediaConflictKeep").IsEnabled);

            // ReclaimAsync preview throws an internal OperationCanceledException while dialog stays open.
            Click(reclaim);
            WaitUntil(populated, () => previewCalls == 1 && reclaim.IsEnabled && more.IsEnabled
                && populated.ErrorForTests.Text == Texts.T("transfer.conflicts.reclaim.error"),
                "reclaim preview internal cancellation recovery");
            Assert.DoesNotContain("danger", reclaim.Classes);
            Assert.True(close.IsEnabled);
            Assert.True(Find<Button>(populated, "MediaConflictKeep").IsEnabled);

            // ReclaimAsync confirmed execution throws an internal OperationCanceledException while dialog stays open.
            Click(reclaim);
            WaitUntil(populated, () => previewCalls == 2 && reclaim.IsEnabled && reclaim.Classes.Contains("danger"),
                "reclaim confirmation armed");
            Click(reclaim);
            WaitUntil(populated, () => reclaimCalls == 1 && reclaim.IsEnabled && !reclaim.Classes.Contains("danger")
                && populated.ErrorForTests.Text == Texts.T("transfer.conflicts.reclaim.error"),
                "reclaim execution internal cancellation recovery");
            Assert.True(close.IsEnabled);
            Assert.True(Find<Button>(populated, "MediaConflictKeep").IsEnabled);
        }
        finally { populated.Close(); }
    });

    [Fact]
    public void ArchiveCleanupDialogMovesRefreshToLeadingHidesCloseWhileBusyAndInspectsSelection() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ArchiveCleanupPreviewRow candidate = CleanupRow("100", 1);
        TaskCompletionSource<ArchiveCleanupPreview> previewGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int previewCalls = 0;
        ArchiveCleanupDialog dialog = new(
            (_, _) => { previewCalls++; return previewGate.Task; },
            (_, _, _) => throw new InvalidOperationException("No execution preparation in this UI test."),
            (_, _) => throw new InvalidOperationException("No execution in this UI test."),
            () => []);
        dialog.Show();
        try
        {
            Button refresh = dialog.FindControl<Button>("ArchiveCleanupRefresh")!;
            Button close = dialog.FindControl<Button>("ArchiveCleanupClose")!;
            Button cancel = dialog.FindControl<Button>("ArchiveCleanupCancel")!;
            Button inspect = dialog.FindControl<Button>("ArchiveCleanupInspectSelection")!;
            Button back = dialog.FindControl<Button>("ArchiveCleanupBack")!;
            Button selectShown = dialog.FindControl<Button>("ArchiveCleanupSelectShown")!;
            Button resetFilters = dialog.FindControl<Button>("ArchiveCleanupResetFilters")!;
            WorkspaceEmptyState empty = dialog.FindControl<WorkspaceEmptyState>("ArchiveCleanupEmpty")!;
            ListBox list = dialog.FindControl<ListBox>("ArchiveCleanupList")!;
            TextBox search = dialog.FindControl<TextBox>("ArchiveCleanupSearch")!;

            WaitUntil(dialog, () => previewCalls == 1 && cancel.IsVisible, "busy inventory preview");
            Assert.False(close.IsVisible);
            Assert.True(refresh.GetVisualAncestors().Any(ancestor => ancestor.Name == DialogFooter.LeadingName));

            previewGate.SetResult(CleanupPreview(candidate));
            WaitUntil(dialog, () => refresh.IsEnabled && close.IsVisible, "ready inventory");
            Assert.False(cancel.IsVisible);
            Assert.False(inspect.IsEnabled);
            Assert.False(inspect.IsEffectivelyVisible);
            Assert.Null(dialog.FindControl<Control>("ArchiveCleanupReview"));
            Assert.Null(dialog.FindControl<Control>("ArchiveCleanupConfirm"));

            search.Text = "no-such-thread";
            WaitUntil(dialog, () => empty.IsVisible && !list.IsVisible, "filtered empty state");
            Assert.Equal(Texts.T("diagnostics.noMatch"), empty.Sentence?.Text);
            Assert.Same(resetFilters, empty.Action);
            Assert.Equal(Texts.T("archive.resetFilters"), resetFilters.Content);

            Click(resetFilters);
            WaitUntil(dialog, () => !empty.IsVisible && list.IsVisible && list.ItemCount == 1, "reset filters restores rows");
            Assert.Equal(string.Empty, search.Text);

            Click(selectShown);
            Assert.True(inspect.IsEnabled && inspect.IsEffectivelyVisible);
            Click(inspect);
            WaitUntil(dialog, () => back.IsEffectivelyVisible && list.GetVisualDescendants().OfType<ListBoxItem>()
                .Any(item => item.IsEffectivelyVisible), "read-only selection inspection");
            Assert.Same(candidate, Assert.Single(list.Items));
            Assert.False(selectShown.IsEffectivelyVisible);
            Assert.DoesNotContain(list.GetVisualDescendants().OfType<CheckBox>(), choice => choice.Name == "ArchiveCleanupChoose");
            Click(back);
            WaitUntil(dialog, () => !back.IsVisible && inspect.IsEffectivelyVisible, "return to inventory");
            Assert.True(inspect.IsEnabled);
            Assert.False(dialog.ArchiveChanged);
        }
        finally { dialog.Close(); }

        ArchiveCleanupDialog emptyArchive = new(
            (_, _) => Task.FromResult(CleanupPreview()),
            (_, _, _) => throw new InvalidOperationException("No prepare for empty archive."),
            (_, _) => throw new InvalidOperationException("No execute for empty archive."),
            () => []);
        emptyArchive.Show();
        try
        {
            Button refresh = emptyArchive.FindControl<Button>("ArchiveCleanupRefresh")!;
            WorkspaceEmptyState empty = emptyArchive.FindControl<WorkspaceEmptyState>("ArchiveCleanupEmpty")!;
            ListBox list = emptyArchive.FindControl<ListBox>("ArchiveCleanupList")!;
            WaitUntil(emptyArchive, () => refresh.IsEnabled && empty.IsVisible, "truly empty archive state");
            Assert.Equal(Texts.T("archive.empty"), empty.Sentence?.Text);
            Assert.Null(empty.Action);
            Assert.False(list.IsVisible);
        }
        finally { emptyArchive.Close(); }
    });

    [Fact]
    public void ArchiveLocalFileCheckDialogShowsEmptyStateAndPlacesChevronPagingInLeading() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using ArchiveLocalFileCheckDialog dialog = new(
            new ResourceId("stub", "g", null),
            (_, _) => Task.FromResult(new ArchiveLocalFileCheckResult(0, 0, 0, 0, 0, 0, [])));
        dialog.Show();
        try
        {
            WorkspaceEmptyState empty = Find<WorkspaceEmptyState>(dialog, "ArchiveLocalFilesEmpty");
            Button previous = Find<Button>(dialog, "ArchiveLocalFilesPrevious");
            Button next = Find<Button>(dialog, "ArchiveLocalFilesNext");
            WaitUntil(dialog, () => empty.IsVisible, "zero-findings empty state");
            Assert.Equal(Texts.T("archive.localCheck.empty"), empty.Sentence?.Text);
            Assert.True(previous.GetVisualAncestors().Any(ancestor => ancestor.Name == DialogFooter.LeadingName));
            Assert.True(next.GetVisualAncestors().Any(ancestor => ancestor.Name == DialogFooter.LeadingName));
            Assert.Equal("chevron-left", IconButtons.KeyOf(previous));
            Assert.Equal("chevron-right", IconButtons.KeyOf(next));
        }
        finally { dialog.Close(); }
    });

    [Fact]
    public void FilenameAndMediaHashSearchDialogsPlacePagingInLeadingStyleSelectPrimaryAndShowPlaceholders() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        FilenameSearchDialog filename = new(_ => Task.FromException<ArchiveReader>(new InvalidOperationException("unused")));
        filename.Show();
        try
        {
            filename.UpdateLayout();
            TextBox query = Find<TextBox>(filename, "FilenameSearchQuery");
            Button previous = Find<Button>(filename, "FilenameSearchPrevious");
            Button next = Find<Button>(filename, "FilenameSearchNext");
            Button select = Find<Button>(filename, "FilenameSearchSelect");
            Button close = Find<Button>(filename, "FilenameSearchClose");
            WrapPanel actions = Find<WrapPanel>(filename, DialogFooter.ActionsName);

            Assert.Equal(typeof(TextBox), query.GetType());
            Assert.Equal(Texts.T("search.scope.filename.placeholder"), query.PlaceholderText);
            Assert.True(previous.GetVisualAncestors().Any(ancestor => ancestor.Name == DialogFooter.LeadingName));
            Assert.True(next.GetVisualAncestors().Any(ancestor => ancestor.Name == DialogFooter.LeadingName));
            Assert.Contains("primary", select.Classes);
            Control[] expected = PlatformManners.CurrentDialogButtonOrder == DialogButtonOrder.PrimaryLeft
                ? [select, close] : [close, select];
            Assert.Equal(expected, actions.Children.ToArray());
            Assert.True(close.IsEffectivelyVisible && select.IsEffectivelyVisible);
            Assert.True(close.Bounds.Right <= select.Bounds.Left);
        }
        finally
        {
            filename.Close();
            BooruComponentDispatcher.Wait(filename.TerminateAsync());
        }

        MediaAssetSnapshot snapshot = new("/synthetic-never-opened", MediaManifestStatus.Available, 4, "generation", [], "synthetic");
        MediaHashSearchDialog hash = new(snapshot);
        hash.Show();
        try
        {
            hash.UpdateLayout();
            TextBox input = Find<TextBox>(hash, "MediaHashSearchInput");
            Button previous = Find<Button>(hash, "MediaHashSearchPrevious");
            Button next = Find<Button>(hash, "MediaHashSearchNext");
            Assert.Equal(Texts.T("search.scope.hash.placeholder"), input.PlaceholderText);
            Assert.True(previous.GetVisualAncestors().Any(ancestor => ancestor.Name == DialogFooter.LeadingName));
            Assert.True(next.GetVisualAncestors().Any(ancestor => ancestor.Name == DialogFooter.LeadingName));
        }
        finally
        {
            hash.Close();
            BooruComponentDispatcher.Wait(hash.TerminateAsync());
        }
    });

    private static T Find<T>(Window dialog, string name) where T : Control
    {
        var matches = dialog.GetVisualDescendants().OfType<T>().Where(control => control.Name == name).ToArray();
        Assert.True(matches.Length == 1, $"{dialog.Name}: expected one {typeof(T).Name} named {name}, found {matches.Length}.");
        return matches[0];
    }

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

    private static ArchiveCleanupPreviewRow CleanupRow(string thread, int? count)
    {
        ResourceId id = new("source", "board", thread);
        ArchiveThreadSummary summary = new(id, "https://source.test/board/" + thread, "Thread " + thread,
            "/not-opened-by-this-test/" + thread, ThreadSourceState.Archived, true, DateTimeOffset.UnixEpoch, null, 4, 1);
        return new(summary, new(count, (count ?? 0) * 10, Array.Empty<ArchiveCleanupDirectoryEvidence>(), "media", null),
            ArchiveCleanupEligibility.Candidate, Array.Empty<ArchiveCleanupReason>(), "row");
    }

    private static ArchiveCleanupPreview CleanupPreview(params ArchiveCleanupPreviewRow[] rows) => new("profile", 1, rows,
        Array.Empty<ResourceId>(), "evidence", "protection", "work", true, false, Array.Empty<string>());
}
