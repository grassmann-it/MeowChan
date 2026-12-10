using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Storage;

namespace MeowChan;

public partial class MainWindow
{
    private bool _existingMediaTrashOpen;
    private Window? _trashMoveConfirmation;
    private DispatcherTimer? _mediaTrashTimer;
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213",
        Justification = "RunMediaTrashRetentionAsync owns the source in a using declaration. Window shutdown borrows it to cancel the sweep.")]
    private CancellationTokenSource? _mediaTrashSweep;

    internal Task TrashExistingMediaAsync(IReadOnlyList<MediaLibraryEntry> occurrences, Func<bool> isCurrent,
        CancellationToken token)
    {
        Func<bool> hostCurrent = CaptureMediaPageMenuGuard();
        return MoveMediaToTrashAsync(
            async ct =>
            {
                if (_mediaPage is { } page) await page.PausePanelVideo();
                var previews = new List<LegacyTrashPreview>(occurrences.Count);
                foreach (var occurrence in occurrences.Distinct())
                {
                    if (!hostCurrent() || !isCurrent()) return [];
                    previews.Add(await _session.PrepareLegacyTrashAsync(occurrence, ct));
                }
                return previews;
            }, () => hostCurrent() && isCurrent(), token);
    }

    private async Task TrashGalleryMediaAsync(GalleryViewer viewer, GalleryEntry target, Func<bool> presentationCurrent)
    {
        bool Current() => presentationCurrent() && ReferenceEquals(_gallery, viewer) && !_gallerySuspended
            && AllowsLocalGalleryEntry(target);
        bool suspended = false;
        try
        {
            await MoveMediaToTrashAsync(async ct =>
            {
                if (viewer.CurrentEntry?.Kind == SavedMediaKind.Video)
                {
                    suspended = true;
                    await viewer.SuspendMediaAsync();
                }
                if (!Current()) return [];
                var occurrence = await _session.ResolveGalleryTrashOccurrenceAsync(target, ct);
                return [await _session.PrepareLegacyTrashAsync(occurrence, ct)];
            }, Current, CancellationToken.None);
        }
        finally
        {
            if (suspended && !_isClosing && ReferenceEquals(_gallery, viewer) && !_gallerySuspended)
                await viewer.ResumeMediaAsync();
        }
    }

    private async Task MoveMediaToTrashAsync(Func<CancellationToken, Task<IReadOnlyList<LegacyTrashPreview>>> prepare,
        Func<bool> isCurrent, CancellationToken token)
    {
        long generation = GalleryContentGeneration();
        bool Current() => !_isClosing && !token.IsCancellationRequested && isCurrent() && generation == GalleryContentGeneration();
        if (_existingMediaTrashOpen || !Current()) return;
        _existingMediaTrashOpen = true;
        string title = Texts.T("existingMediaTrash.action");
        List<LegacyTrashEntry> moved = new();
        LegacyTrashPreview? unfinished = null;
        try
        {
            IReadOnlyList<LegacyTrashPreview> previews = await prepare(token);
            if (previews.Count == 0 || !Current()) return;
            if (previews.Any(p => p.Selection.IsShared) ||
                previews.Select(p => p.Snapshot.OriginalPath).Distinct(LegacyTrashReservations.Paths).Count() != previews.Count)
            {
                var notice = DialogPrompt.BuildNotice(title, Texts.T("mediaTrash.shared"),
                    Texts.T("action.close"), "ExistingMediaTrashShared", selectable: true);
                _trashMoveConfirmation = notice;
                await notice.ShowDialog(this);
                return;
            }
            var preview = previews[0];
            string details = previews.Count == 1
                ? Texts.T("existingMediaTrash.previewWithSize", preview.Snapshot.OriginalPath, SizeText.Format(preview.Snapshot.Evidence.Length),
                    preview.Snapshot.Root, string.Join("\n", preview.Selection.References), preview.Snapshot.Evidence.Sha256)
                : Texts.T("mediaTrash.moveReview", previews.Count,
                    SizeText.Format(previews.Sum(p => p.Snapshot.Evidence.Length)));
            var prompt = DialogPrompt.Build(title, details, title, Texts.T("action.cancel"), danger: false, automationId: "ExistingMediaTrashConfirm");
            _trashMoveConfirmation = prompt.Window;
            using CancellationTokenRegistration close = token.Register(() =>
                Dispatcher.UIThread.Post(() => { if (prompt.Window.IsVisible) prompt.Window.Close(); }));
            if (!await prompt.Window.ShowDialog<bool>(this) || !Current()) return;

            // A rebuild can invalidate the media menu or its selection. Do it only after the approved batch.
            foreach (var approved in previews)
            {
                if (!Current()) break;
                unfinished = approved;
                moved.Add(await _session.ParkLegacyTrashAsync(approved, token));
                unfinished = null;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (DesktopSessionHost.IsMediaTrashError(error))
        {
            if (Current())
            {
                string key = error is MediaTrashCapacityException ? "mediaTrash.capacity" : "mediaTrash.moveFailed";
                ShowNotification(title, Texts.T(key), NotificationType.Warning, operation: "media.trash.move");
            }
        }
        finally
        {
            _trashMoveConfirmation = null;
            _existingMediaTrashOpen = false;
            if (!_isClosing && moved.Count > 0) await FinishMediaTrashMoveAsync(moved, generation);
            if (!_isClosing && unfinished != null)
            {
                if (moved.Count == 0)
                {
                    _legacyMediaRebuildPending = true;
                    RebuildMediaAfterLegacyReturn();
                }
                _archivePage?.RefreshParkedMedia([unfinished.Occurrence.Thread]);
            }
        }
    }

    private async Task FinishMediaTrashMoveAsync(IReadOnlyList<LegacyTrashEntry> moved, long generation)
    {
        var paths = moved.Select(entry => entry.OriginalPath).ToHashSet(LegacyTrashReservations.Paths);
        if (_gallery is { } viewer && _galleryEntries.Any(entry => paths.Contains(entry.Asset.Path)))
            RefreshGalleryWithEntries(viewer, _galleryEntries.Where(entry => !paths.Contains(entry.Asset.Path)).ToList());
        RefreshTrashMediaViews(moved);
        if (generation != GalleryContentGeneration()) return;
        ShowEssentialActionNotification(Texts.T("legacyTrash.title"), Texts.T("mediaTrash.moved", moved.Count),
            NotificationType.Success, [new(Texts.T("mediaTrash.undo"), () => UndoMediaTrashAsync(moved), "rotate-ccw")],
            operation: "media.trash.undo");
        await WarnMediaTrashUsageAsync();
    }

    private async Task UndoMediaTrashAsync(IReadOnlyList<LegacyTrashEntry> moved)
    {
        bool failed = false;
        foreach (var entry in moved)
        {
            try { await _session.RestoreLegacyTrashAsync(entry); }
            catch (Exception error) when (DesktopSessionHost.IsMediaTrashError(error)) { failed = true; }
        }
        if (_isClosing) return;
        RefreshTrashMediaViews(moved);
        _legacyTrashDialog?.RefreshContentBoundary();
        if (failed) ShowNotification(Texts.T("legacyTrash.title"), Texts.T("mediaTrash.restoreFailed"), NotificationType.Warning, operation: "media.trash.undo");
    }

    private async Task WarnMediaTrashUsageAsync()
    {
        long generation = GalleryContentGeneration();
        try
        {
            var visible = (await _session.FilterVisibleLegacyTrashAsync(await _session.ReadLegacyTrashAsync())).Visible;
            var policy = _session.Config.TrashPolicy;
            long bytes = MediaTrashPolicy.Size(visible);
            if (!_isClosing && generation == GalleryContentGeneration() && policy.WarnsAt(bytes))
                ShowNotification(Texts.T("legacyTrash.title"),
                    Texts.T("mediaTrash.warning", SizeText.Format(bytes), SizeText.Format(policy.Capacity)), NotificationType.Warning, operation: "media.trash.capacity");
        }
        catch (Exception error) when (DesktopSessionHost.IsMediaTrashError(error)) { }
    }

    private void RefreshTrashMediaViews(IReadOnlyList<LegacyTrashEntry> changed)
    {
        _legacyMediaRebuildPending = true;
        RebuildMediaAfterLegacyReturn();
        var threads = changed.Select(entry => LegacyTrashSelection.TryReadOwner(entry, out var owner) ? owner!.Occurrence.Thread : null).ToArray();
        _archivePage?.RefreshParkedMedia(threads);
        if (_inspectorMediaStamp is { } stamp && threads.Contains(stamp.Thread))
        {
            CancelInspectorMediaRead();
            InspectorReads.Reset();
            _inspectorMediaNeedsRead = true;
            RefreshWorkspaceInspector();
        }
    }

    private void StartMediaTrashRetention()
    {
        // Scheduling does not read the journal or profile data on the startup path.
        if (!LegacyTrashService.SupportsAutomaticRetention) return;
        _mediaTrashTimer ??= new DispatcherTimer(TimeSpan.FromMinutes(15), DispatcherPriority.Background, (_, _) =>
            OpenActions.Start(RunMediaTrashRetentionAsync, "media-trash.retention"));
        _mediaTrashTimer.Start();
    }

    private async Task RunMediaTrashRetentionAsync()
    {
        if (_isClosing || _legacyTrashDialog != null || _existingMediaTrashOpen || _mediaTrashSweep != null
            || _session.State != DesktopSessionState.Ready || _session.Config.TrashPolicy.Days == 0) return;
        using var cancellation = new CancellationTokenSource();
        _mediaTrashSweep = cancellation;
        try
        {
            var purged = await _session.SweepMediaTrashAsync(cancellation.Token);
            if (!_isClosing && purged.Count > 0) RefreshTrashMediaViews(purged);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        finally { _mediaTrashSweep = null; }
    }

    private void StopMediaTrashRetention()
    {
        _mediaTrashTimer?.Stop();
        _mediaTrashSweep?.Cancel();
    }
}
