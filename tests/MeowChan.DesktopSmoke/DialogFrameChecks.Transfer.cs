using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Testing;

namespace MeowChan.DesktopSmoke;

// Transfer group: native import, inventory-only preview, startup recovery of interrupted transfers and
// the media alternatives list. Private fixtures only: an unreadable synthetic package drives the
// import/preview error strip, and the recovery/conflict dialogs run on in-memory delegates.
internal static partial class DialogFrameChecks
{
    private static readonly TimeSpan TransferDeadline = TimeSpan.FromSeconds(20);

    private static partial async Task RunTransferAsync(MainWindow owner)
    {
        Dispatcher.UIThread.VerifyAccess();
        string garbage = Path.Combine(TemporaryWorkspacePaths.TempRoot,
            "meowchan-dialog-frame-transfer-" + Guid.NewGuid().ToString("N") + ".zip");
        File.WriteAllBytes(garbage, System.Text.Encoding.UTF8.GetBytes("not a native transfer package"));
        try
        {
            await TransferImportAsync(owner, garbage);
            await TransferPreviewAsync(owner, garbage);
        }
        finally { try { File.Delete(garbage); } catch { } }
        await InterruptedTransfersAsync(owner);
        await MediaConflictsAsync(owner);
    }

    private static async Task TransferImportAsync(MainWindow owner, string garbage)
    {
        string work = ArchivePage.CreateTransferImportWorkDirectory();
        NativeTransferImportDialog dialog = new(owner.SessionHost.CreateNativeTransferImportSession(work),
            () => Task.FromResult<string?>(garbage));
        Task shown = dialog.ShowDialog(owner);
        try
        {
            await TransferWaitAsync(() => dialog.IsVisible);
            Require(dialog.CloseButton.IsVisible && !dialog.CancelButton.IsVisible,
                "transfer import: idle footer must show Close without a disabled Cancel.");
            await VerifyFrameAsync(dialog, "transfer import", "transfer-import");
            await dialog.ChooseForTestsAsync();
            await TransferWaitAsync(() => !string.IsNullOrEmpty(dialog.ErrorText.Text));
            Require(!dialog.ApplyButton.IsEnabled && dialog.CloseButton.IsVisible && !dialog.CancelButton.IsVisible,
                "transfer import: Apply enabled or Cancel left visible for an unreadable package.");
            await VerifyErrorStripAsync(dialog, "transfer import error", dialog.ErrorText.Text);
            Capture(dialog, "transfer-import-error");
            await TransferAtMinimumAsync(dialog, "transfer import minimum", "transfer-import-min");
            dialog.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            await shown.WaitAsync(TransferDeadline);
        }
        finally
        {
            if (dialog.IsVisible) dialog.Close();
            await dialog.TerminateAsync().WaitAsync(TransferDeadline);
            try { Directory.Delete(work, recursive: false); } catch { }
        }
        Require(dialog.SessionDisposalCountForTests == 1, "transfer import: session not disposed exactly once.");
    }

    private static async Task TransferPreviewAsync(MainWindow owner, string garbage)
    {
        string work = ArchivePage.CreateTransferPreviewWorkDirectory();
        await using NativeTransferPreviewSession session = new(work);
        NativeTransferPreviewDialog dialog = new(session, () => Task.FromResult<string?>(garbage));
        Task shown = dialog.ShowDialog(owner);
        try
        {
            await TransferWaitAsync(() => dialog.IsVisible);
            Require(dialog.CloseButton.IsVisible && !dialog.CancelButton.IsVisible,
                "transfer preview: idle footer must show Close without a disabled Cancel.");
            await VerifyFrameAsync(dialog, "transfer preview", "transfer-preview");
            await dialog.ChooseForTestsAsync();
            await TransferWaitAsync(() => !string.IsNullOrEmpty(dialog.ErrorText.Text));
            Require(dialog.CloseButton.IsVisible && !dialog.CancelButton.IsVisible,
                "transfer preview: error footer left Cancel visible after inspection ended.");
            await VerifyErrorStripAsync(dialog, "transfer preview error", dialog.ErrorText.Text);
            Capture(dialog, "transfer-preview-error");
            await TransferAtMinimumAsync(dialog, "transfer preview minimum", "transfer-preview-min");
            dialog.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            await shown.WaitAsync(TransferDeadline);
        }
        finally
        {
            if (dialog.IsVisible) dialog.Close();
            await dialog.TerminateAsync().WaitAsync(TransferDeadline);
            try { Directory.Delete(work, recursive: false); } catch { }
        }
        Require(dialog.SessionDisposalCountForTests == 1, "transfer preview: session not disposed exactly once.");
    }

    private static async Task InterruptedTransfersAsync(MainWindow owner)
    {
        // Enough rows that the body scrolls at minimum size while Discard/Keep stay in place.
        InterruptedNativeMediaOperation[] operations = Enumerable.Range(0, 12).Select(index =>
            new InterruptedNativeMediaOperation(index % 2 == 1, Guid.NewGuid(), new string('a', 64),
                new("4chan", "b", (7001 + index).ToString(System.Globalization.CultureInfo.InvariantCulture)),
                MeowChan.Transfer.NativeMediaImportOperationState.Prepared, DateTimeOffset.UtcNow, 2048)).ToArray();
        InterruptedTransfersDialog dialog = new(operations);
        dialog.Show(owner);
        try
        {
            await TransferWaitAsync(() => dialog.IsVisible);
            await VerifyFrameAsync(dialog, "interrupted transfers", "interrupted-transfers");
            Button discard = dialog.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "InterruptedTransfersDiscard");
            Button confirmDiscard = dialog.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "InterruptedTransfersConfirmDiscard");
            TextBlock question = Part<TextBlock>(dialog, "InterruptedTransfersConfirmText", "interrupted transfers");
            string expectedConfirm = Texts.T("transfer.interrupted.confirmWithSize", operations.Length, SizeText.Format(2048L * operations.Length));
            Require(!confirmDiscard.IsEffectivelyVisible, "interrupted transfers: confirmation was visible before Discard was clicked.");
            discard.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await TransferWaitAsync(() => confirmDiscard.IsEffectivelyVisible && question.Text == expectedConfirm
                && Equals(confirmDiscard.Content, Texts.T("transfer.interrupted.confirmDiscard")));
            Require(!discard.IsEnabled && !discard.IsEffectivelyVisible && Equals(discard.Content, Texts.T("transfer.interrupted.discard")),
                "interrupted transfers: the original Discard stayed available while confirming.");
            await TransferAtMinimumAsync(dialog, "interrupted transfers confirm minimum", "interrupted-transfers-min");
            Require(!dialog.Decision.IsCompleted, "interrupted transfers: the first press already decided.");
            // Escape first only withdraws the confirmation, the second Escape keeps everything.
            dialog.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            await Settle();
            Require(dialog.IsVisible && discard.IsEnabled && discard.IsEffectivelyVisible && !confirmDiscard.IsEffectivelyVisible
                && Equals(discard.Content, Texts.T("transfer.interrupted.discard")),
                "interrupted transfers: Escape did not only withdraw the confirmation.");
            dialog.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            Require(!await dialog.Decision.WaitAsync(TransferDeadline), "interrupted transfers: Escape did not keep.");
        }
        finally { if (dialog.IsVisible) dialog.Close(); }
    }

    private static async Task MediaConflictsAsync(MainWindow owner)
    {
        string previewFolder = Path.Combine(TemporaryWorkspacePaths.TempRoot,
            "meowchan-dialog-frame-conflicts-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(previewFolder);
        byte[] activePng = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAABEAAAALCAIAAAAWQvFQAAAAF0lEQVR4nGO8oxHAQCJgIlXDqJ5hqQcAEJEBagzqPS4AAAAASUVORK5CYII=");
        byte[] candidatePng = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAgAAAAICAIAAABLbSncAAAAEUlEQVR4nGMQMgnDihiGlgQALKknAeyzZJgAAAAASUVORK5CYII=");
        string activePath = Path.Combine(previewFolder, "active.png");
        string candidatePath = Path.Combine(previewFolder, "candidate.png");
        File.WriteAllBytes(activePath, activePng);
        File.WriteAllBytes(candidatePath, candidatePng);
        string activeSha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(activePng)).ToLowerInvariant();
        string candidateSha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(candidatePng)).ToLowerInvariant();
        string activeMd5 = Convert.ToBase64String(System.Security.Cryptography.MD5.HashData(activePng));
        string candidateMd5 = Convert.ToBase64String(System.Security.Cryptography.MD5.HashData(candidatePng));
        DateTimeOffset savedAt = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

        MediaConflictPreview BuildPreview(MeowChan.ResourceId resource, string name, string path, int length, string sha256, string md5, int width, int height)
        {
            MeowChan.Storage.MediaAssetReference asset = new(name, "100", "original", name, path, length, sha256, string.Empty, name, true) { Md5 = md5 };
            MeowChan.Storage.MediaAssetSnapshot manifest = new(previewFolder, MeowChan.Storage.MediaManifestStatus.Available, 1, "fixture", [asset]);
            return new(new MeowChan.Gallery.GalleryEntry(new(resource, previewFolder, name), manifest, asset, null, null, false, true),
                null, width, height, savedAt);
        }

        MediaConflictRow[] rows = Enumerable.Range(0, 14).Select(index =>
        {
            string id = index.ToString("x2", System.Globalization.CultureInfo.InvariantCulture).PadLeft(64, 'c');
            MeowChan.ResourceId resource = new("4chan", "g", (100 + index).ToString(System.Globalization.CultureInfo.InvariantCulture));
            MediaConflictPreview activePreview = BuildPreview(resource, "active.png", activePath, activePng.Length, activeSha, activeMd5, 17, 11);
            MediaConflictPreview candidatePreview = BuildPreview(resource, "candidate.png", candidatePath, candidatePng.Length, candidateSha, candidateMd5, 8, 8);
            return new MediaConflictRow(id, resource, activeSha, id, activePng.Length, candidatePng.Length + index, MediaConflictUserStatus.Open)
            {
                ReadPreviews = _ => Task.FromResult<(MediaConflictPreview?, MediaConflictPreview?)>((activePreview, candidatePreview))
            };
        }).ToArray();
        int reloads = 0;
        MediaConflictActionOutcome next = MediaConflictActionOutcome.Applied;
        MediaConflictsDialog dialog = new(
            (offset, limit, _) =>
            {
                reloads++;
                return Task.FromResult(new MediaConflictPage(rows.Length, rows.Skip(offset).Take(limit).ToArray()));
            },
            (_, _, _) => Task.FromResult(next),
            _ => Task.FromResult(new MediaReclaimSummary(0, 0)),
            _ => throw new InvalidOperationException("media conflicts: nothing to reclaim was reclaimed."));
        dialog.Show(owner);
        try
        {
            await TransferWaitAsync(() => dialog.IsVisible && dialog.RowsForTests.Children.Count == rows.Length);
            await TransferWaitAsync(() => dialog.RowsForTests.Children.OfType<Control>().First()
                .GetVisualDescendants().OfType<Image>().All(image => image.Source != null));
            await VerifyFrameAsync(dialog, "media conflicts", "media-conflicts");
            VerifyConflictCardLayout(dialog, "media conflicts");
            Button keep = dialog.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "MediaConflictKeep");
            // A refused decision must survive the reload that follows it. Count the reloads so the
            // assertion cannot pass on the status written before the list was read again.
            next = MediaConflictActionOutcome.NotAllowed;
            SelectConflictRow(dialog, 0);
            keep.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await TransferWaitAsync(() => dialog.StatusForTests.Text == Texts.T("transfer.conflicts.error.action"));
            await TransferWaitAsync(() => reloads >= 2);
            await Settle();
            Require(dialog.StatusForTests.Text == Texts.T("transfer.conflicts.error.action"),
                "media conflicts: the list reload erased a refused decision without an explanation.");
            // An unavailable promotion keeps its own, more specific explanation across the reload.
            next = MediaConflictActionOutcome.Unavailable;
            SelectConflictRow(dialog, 1);
            keep.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await TransferWaitAsync(() => dialog.StatusForTests.Text == Texts.T("transfer.conflicts.error.promoteUnavailable"));
            await TransferWaitAsync(() => reloads >= 3);
            await Settle();
            Require(dialog.StatusForTests.Text == Texts.T("transfer.conflicts.error.promoteUnavailable"),
                "media conflicts: the reload erased the promotion-specific failure.");
            // A recorded decision clears its own outcome again and advances selection to the next open conflict.
            next = MediaConflictActionOutcome.Applied;
            SelectConflictRow(dialog, 2);
            keep.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await TransferWaitAsync(() => reloads >= 4 && dialog.StatusForTests.Text == string.Empty);
            Require(dialog.SelectedRow?.Id == rows[3].Id,
                "media conflicts: a recorded decision did not advance selection to the next open conflict.");
            Console.WriteLine("SMOKE media conflicts: a refused decision and an unavailable promotion stay visible across the list reload; a recorded decision clears its outcome and jumps to the next open conflict.");
            // The polite status stays in the footer, above Reclaim/Close; the single decision row stays below the comparison.
            Button reclaim = dialog.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "MediaConflictsReclaim");
            reclaim.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await TransferWaitAsync(() => dialog.StatusForTests.Text == Texts.T("transfer.conflicts.reclaim.none"));
            Control footer = Part<Control>(dialog, MeowChan.Desktop.Controls.DialogFrame.FooterName, "media conflicts");
            Require(dialog.StatusForTests.GetVisualAncestors().Contains(footer), "media conflicts: status is not in the footer.");
            await TransferAtMinimumAsync(dialog, "media conflicts minimum", "media-conflicts-min",
                () => VerifyConflictCardLayout(dialog, "media conflicts minimum"));
            dialog.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            await TransferWaitAsync(() => !dialog.IsVisible);
        }
        finally
        {
            if (dialog.IsVisible) dialog.Close();
            try { Directory.Delete(previewFolder, recursive: true); } catch { }
        }
    }

    private static void SelectConflictRow(MediaConflictsDialog dialog, int row) =>
        dialog.RowsForTests.Children.OfType<Control>().ElementAt(row).Focus(NavigationMethod.Tab);

    private static void VerifyConflictCardLayout(MediaConflictsDialog dialog, string scene)
    {
        Control card = dialog.RowsForTests.Children.OfType<Control>().First();
        Control thumbs = card.GetVisualDescendants().OfType<Control>().Single(control => control.Name == "MediaConflictThumbnails");
        Control info = card.GetVisualDescendants().OfType<Control>().Single(control => control.Name == "MediaConflictInfo");
        TextBlock location = card.GetVisualDescendants().OfType<TextBlock>().Single(control => control.Name == "MediaConflictLocation");
        TextBlock status = card.GetVisualDescendants().OfType<TextBlock>().Single(control => control.Name == "MediaConflictStatus");
        Require(!card.GetVisualDescendants().OfType<Button>().Any(),
            scene + ": conflict list card still contains decision buttons.");
        Point thumbsOrigin = thumbs.TranslatePoint(default, card) ?? throw new InvalidOperationException(scene + ": thumbnails not attached.");
        Point infoOrigin = info.TranslatePoint(default, card) ?? throw new InvalidOperationException(scene + ": info not attached.");
        Require(infoOrigin.X >= thumbsOrigin.X + thumbs.Bounds.Width - 0.5,
            scene + ": conflict card thumbnails and info column are not side by side.");
        Require(!(location.Text ?? string.Empty).Contains("·", StringComparison.Ordinal)
            && !string.IsNullOrWhiteSpace(status.Text),
            scene + ": conflict heading still embeds status or hash instead of separating status onto its own line.");

        Control actions = dialog.GetVisualDescendants().OfType<Control>().Single(control => control.Name == "MediaConflictActions");
        Button discard = actions.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "MediaConflictDiscard");
        Button promote = actions.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "MediaConflictPromote");
        Button keep = actions.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "MediaConflictKeep");
        Point discardOrigin = discard.TranslatePoint(default, actions) ?? throw new InvalidOperationException(scene + ": discard not attached.");
        Point promoteOrigin = promote.TranslatePoint(default, actions) ?? throw new InvalidOperationException(scene + ": promote not attached.");
        Point keepOrigin = keep.TranslatePoint(default, actions) ?? throw new InvalidOperationException(scene + ": keep not attached.");
        double onePixel = 1 / dialog.RenderScaling;
        Require(discard.Bounds.Width > 0
            && Math.Abs(discard.Bounds.Width - promote.Bounds.Width) <= onePixel
            && Math.Abs(discard.Bounds.Width - keep.Bounds.Width) <= onePixel
            && Math.Abs(discard.Bounds.Height - promote.Bounds.Height) <= 0.5
            && Math.Abs(discard.Bounds.Height - keep.Bounds.Height) <= 0.5
            && Math.Abs(discardOrigin.Y - promoteOrigin.Y) <= 0.5
            && Math.Abs(discardOrigin.Y - keepOrigin.Y) <= 0.5,
            scene + $": conflict decision buttons are not one equal-width row ({discard.Bounds.Width:0.#}, {promote.Bounds.Width:0.#}, {keep.Bounds.Width:0.#}).");
    }

    private static async Task TransferAtMinimumAsync(Window dialog, string label, string capture, Action? atMinimum = null)
    {
        double width = dialog.Width, height = dialog.Height;
        dialog.Width = dialog.MinWidth;
        dialog.Height = dialog.MinHeight;
        await TransferWaitAsync(() => Math.Abs(dialog.Bounds.Width - dialog.MinWidth) < 1 && Math.Abs(dialog.Bounds.Height - dialog.MinHeight) < 1);
        await VerifyFrameAsync(dialog, label, capture);
        atMinimum?.Invoke();
        dialog.Width = width;
        dialog.Height = height;
        await Settle();
    }

    private static async Task TransferWaitAsync(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow + TransferDeadline;
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline) throw new TimeoutException("dialog frame transfer: condition not reached in time.");
            await Task.Delay(20);
            Dispatcher.UIThread.RunJobs();
        }
    }
}
