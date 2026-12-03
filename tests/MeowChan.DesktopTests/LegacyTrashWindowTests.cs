using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Updates;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class LegacyTrashWindowTests
{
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
            await BooruTestSupport.WaitAsync(() => Find<TextBlock>(dialog, "LegacyTrashEmpty").IsVisible, "empty recycle bin");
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

    [Fact]
    public void RestoreConfirmsOriginalPathAndRefreshesAfterAnOccupiedName() => BooruComponentDispatcher.Run(async () =>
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
            Window confirmation = await PromptAsync(dialog, "LegacyTrashRestoreConfirm");
            Assert.Contains(parked.OriginalPath, Find<TextBlock>(confirmation, "LegacyTrashRestoreConfirm.message").Text);
            Assert.Null(approved);
            Click(Find<Button>(confirmation, "LegacyTrashRestoreConfirm.accept"));
            await BooruTestSupport.WaitAsync(() => reads == 2 && restore.IsEffectivelyEnabled, "refresh after occupied destination");
            Assert.Same(parked, approved);
            Assert.Equal(Texts.T("legacyTrash.nameConflict"), Find<TextBlock>(dialog, "LegacyTrashError").Text);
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
        LegacyTrashEntry newArrival = Entry("arrived.bin", LegacyTrashPhase.Parked);
        var rows = new List<LegacyTrashEntry> { parked, conflict };
        var purged = new List<LegacyTrashEntry>();
        var actions = ReadOnly(() => rows.ToArray()) with
        {
            Purge = (entry, _) =>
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
            Assert.Equal(parked.OriginalPath, Find<SelectableTextBlock>(prompt, "LegacyTrashPurgePaths").Text);
            Escape(prompt);
            await BooruTestSupport.WaitAsync(() => empty.IsEffectivelyEnabled, "cancelled purge confirmation");
            Assert.Empty(purged);

            Click(empty);
            prompt = await PromptAsync(dialog, "LegacyTrashPurgeConfirm");
            rows.Add(newArrival);
            Click(Find<Button>(prompt, "LegacyTrashPurgeAccept"));
            await BooruTestSupport.WaitAsync(() => empty.IsEffectivelyEnabled && purged.Count == 1, "confirmed one purge and refreshed");
            Assert.Same(parked, Assert.Single(purged));
            Assert.Equal(new[] { conflict, newArrival }, rows);
            Click(Find<Button>(dialog, "LegacyTrashClose"));
            await shown;
        }
        finally { owner.Close(); }
    });

    [Fact]
    public void ReturnConflictReviewsExactObjectAndDestinationBeforePassingApproval() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        LegacyTrashEntry conflict = Entry("original.bin", LegacyTrashPhase.RecoveryRequired);
        LegacyTrashLocation source = new(Path.Combine(conflict.Snapshot.Root, conflict.StageName), "stage-id", "payload");
        var identity = new LegacyTrashObjectId("vol-2", "file-7", "creation-8");
        conflict = conflict with
        {
            RecoveryReason = LegacyTrashRecoveryReason.ReturnConflict,
            RecoveryRevision = 3,
            Displaced = new(LegacyTrashEntryKind.Regular, identity),
            DisplacedLocation = source
        };
        LegacyTrashLocation target = conflict.Snapshot.Original with { Name = "chosen.bin" };
        var preview = new LegacyTrashReturnPreview(conflict.Id, conflict.RecoveryRevision, source, target,
            new(identity, 312, new string('b', 64), 1));
        LegacyTrashEntry shownEntry = conflict;
        LegacyTrashReturnPreview? submitted = null;
        var actions = ReadOnly(() => [shownEntry]) with
        {
            CanPurge = false,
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
            Assert.False(Find<Button>(dialog, "LegacyTrashRestore").IsVisible);
            Assert.False(Find<Button>(dialog, "LegacyTrashPurge").IsVisible);
            Assert.True(Find<TextBlock>(dialog, "LegacyTrashPurgeUnavailable").IsVisible);
            Assert.Equal(conflict.OriginalPath, Find<SelectableTextBlock>(dialog, "LegacyTrashOriginalPath").Text);
            SelectableTextBlock candidate = Find<SelectableTextBlock>(dialog, "LegacyTrashCandidatePath");
            dialog.UpdateLayout();
            Assert.True(candidate.IsEffectivelyVisible && candidate.Bounds.Height > 0);
            Assert.Equal(preview.SourcePath, candidate.Text);
            Assert.Contains(identity.FileId, Find<SelectableTextBlock>(dialog, "LegacyTrashCandidateIdentity").Text);

            Window confirmation = await ReviewReturnAsync();
            Escape(confirmation);
            await BooruTestSupport.WaitAsync(() => returnButton.IsEffectivelyEnabled, "cancelled return confirmation");
            Assert.Null(submitted);

            confirmation = await ReviewReturnAsync();
            Click(Find<Button>(confirmation, "LegacyTrashReturnAccept"));
            await BooruTestSupport.WaitAsync(() => submitted != null && !returnButton.IsVisible, "recorded alternate return");
            Assert.Same(preview, submitted);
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
            var interruptedRow = new LegacyTrashEntry(id, snapshot, stageIdentity, "archive fixture", [], DateTimeOffset.UtcNow,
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
            Assert.Equal(stagePath, Find<SelectableTextBlock>(dialog, "LegacyTrashCandidatePath").Text);

            Click(recheck);
            await BooruTestSupport.WaitAsync(() => !recheck.IsVisible, "already-returned journal row shown after recheck");
            Assert.Equal(originalPath, Find<SelectableTextBlock>(dialog, "LegacyTrashCandidatePath").Text);
            Assert.False(Find<Button>(dialog, "LegacyTrashReturn").IsVisible);
            Assert.False(Find<TextBlock>(dialog, "LegacyTrashError").IsVisible);
            Assert.Equal(LegacyTrashRecoveryReason.MismatchReturned, LegacyTrashStore.FindByOriginalPath(profile, originalPath)?.RecoveryReason);
            Assert.Equal(displaced, LegacyMediaPosixFile.Inspect(original));
            Assert.Equal(contents, File.ReadAllBytes(originalPath));
            Assert.False(File.Exists(stagePath));
            Click(Find<Button>(dialog, "LegacyTrashClose"));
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
                TextBlock error = Find<TextBlock>(dialog, "LegacyTrashError");
                await BooruTestSupport.WaitAsync(() => error.IsVisible, "unverified original path shown as an error");
                Assert.Equal(1, checks);
                Assert.Equal(Texts.T("legacyTrash.releaseUnverified"), error.Text);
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
                    Assert.Equal(Texts.T("legacyTrash.releaseUnverified"), Find<TextBlock>(dialog, "LegacyTrashError").Text);
            }
            Click(Find<Button>(dialog, "LegacyTrashClose"));
            await shown;
        }
        finally { owner.Close(); }
    });

    private static LegacyTrashWindow.Actions ReadOnly(Func<IReadOnlyList<LegacyTrashEntry>> read) => new(
        _ => Task.FromResult(read()),
        _ => throw new Xunit.Sdk.XunitException("Unexpected recovery."),
        (_, _) => throw new Xunit.Sdk.XunitException("Unexpected restore."),
        (_, _) => throw new Xunit.Sdk.XunitException("Unexpected purge."),
        (_, _, _) => throw new Xunit.Sdk.XunitException("Unexpected return preview."),
        (_, _) => throw new Xunit.Sdk.XunitException("Unexpected return."),
        (_, _) => throw new Xunit.Sdk.XunitException("Unexpected original release preview."),
        (_, _) => throw new Xunit.Sdk.XunitException("Unexpected original release."),
        CanPurge: true);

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

    private static async Task<Window> PromptAsync(Window owner, string id)
    {
        await BooruTestSupport.WaitAsync(() => owner.OwnedWindows.Any(Matches), id);
        return Assert.Single(owner.OwnedWindows, Matches);
        bool Matches(Window window) => window.IsVisible && AutomationProperties.GetAutomationId(window) == id;
    }
}
