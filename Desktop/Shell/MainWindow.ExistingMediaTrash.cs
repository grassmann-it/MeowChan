using System;
using System.Collections.Generic;
using System.IO;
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
using Serilog;

namespace MeowChan;

public partial class MainWindow
{
    internal const string MediaTrashMoveFailureOperation = "media.trash.move-failed";
    private bool _existingMediaTrashOpen;
    private Window? _trashMoveConfirmation;
    private DispatcherTimer? _mediaTrashTimer;
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213",
        Justification = "RunMediaTrashRetentionAsync owns the source in a using declaration. Window shutdown borrows it to cancel the sweep.")]
    private CancellationTokenSource? _mediaTrashSweep;

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213",
        Justification = "MoveMediaToTrashAsync owns and disposes the linked source.")]
    private CancellationTokenSource? _mediaTrashOperation;

    internal Task TrashExistingMediaAsync(IReadOnlyList<MediaLibraryEntry> occurrences, Func<bool> isCurrent,
        CancellationToken token) => TrashMediaPageSelectionAsync(occurrences, isCurrent, token, permanently: false);

    private Task DeleteExistingMediaAsync(MediaLibraryEntry occurrence, Func<bool> isCurrent, CancellationToken token)
        => TrashMediaPageSelectionAsync([occurrence], isCurrent, token, permanently: true);

    private async Task TrashMediaPageSelectionAsync(IReadOnlyList<MediaLibraryEntry> occurrences, Func<bool> isCurrent,
        CancellationToken token, bool permanently)
    {
        Func<bool> hostCurrent = CaptureMediaPageMenuGuard();
        MediaLibraryEntry[] selected = occurrences.Distinct().ToArray();
        bool Current() => hostCurrent() && isCurrent();
        if (_existingMediaTrashOpen || !Current()) return;
        Func<Task>? resume = _mediaPage?.CapturePanelVideoResumeAfterTrash();
        bool moved = await MoveMediaToTrashAsync(async (ct, preparing) =>
        {
            var previews = new List<LegacyTrashPreview>(selected.Length);
            foreach (var occurrence in selected)
            {
                if (!Current()) return [];
                preparing(occurrence.Name);
                previews.Add(await _session.PrepareLegacyTrashAsync(occurrence, ct));
            }
            return previews;
        }, Current, token, permanently);
        if (!moved && !_existingMediaTrashOpen && Current() && resume != null)
            await resume();
    }

    private async Task TrashGalleryMediaAsync(GalleryViewer viewer, GalleryEntry target, Func<bool> presentationCurrent)
    {
        bool Current() => presentationCurrent() && ReferenceEquals(_gallery, viewer) && !_gallerySuspended
            && ReferenceEquals(viewer.CurrentEntry, target) && AllowsLocalGalleryEntry(target);
        bool suspended = false, moved = false;
        try
        {
            moved = await MoveMediaToTrashAsync(async (ct, preparing) =>
            {
                preparing(Path.GetFileName(target.Asset.Path));
                suspended = true;
                CancelGalleryPreload();
                await Task.WhenAll(viewer.SuspendMediaForTrashAsync(), _galleryPreloadReads);
                if (!Current()) return [];
                var occurrence = await _session.ResolveGalleryTrashOccurrenceAsync(target, ct);
                return [await _session.PrepareLegacyTrashAsync(occurrence, ct)];
            }, Current, CancellationToken.None);
        }
        finally
        {
            if (suspended && !moved && !_isClosing && Current()
                && !LegacyTrashMediaAccess.IsReserved(_session.ProfileDirectory, target.Asset.Path))
                await viewer.ResumeMediaAfterTrashAsync(target);
        }
    }

    private Task ReleaseTrashOriginalReadersAsync() => Task.WhenAll(
        _mediaPage?.ReleasePanelVideosForTrashAsync() ?? Task.CompletedTask,
        _archivePage?.ReleaseInlineVideos() ?? Task.CompletedTask,
        _taggingPage?.ReleasePanelVideos() ?? Task.CompletedTask,
        ReleaseInspectorVideosAsync(),
        _inspectorVideoHoverRelease);

    private void CancelMediaTrashOperation()
    {
        _mediaTrashOperation?.Cancel();
        if (_trashMoveConfirmation?.IsVisible == true) _trashMoveConfirmation.Close();
    }

    private async Task<bool> MoveMediaToTrashAsync(Func<CancellationToken, Action<string?>, Task<IReadOnlyList<LegacyTrashPreview>>> prepare,
        Func<bool> isCurrent, CancellationToken token, bool permanently = false)
    {
        long generation = GalleryContentGeneration();
        bool BoundaryCurrent() => generation == GalleryContentGeneration();
        if (_existingMediaTrashOpen || _legacyTrashDialog != null || _isClosing || token.IsCancellationRequested || !BoundaryCurrent() || !isCurrent()
            || permanently && !_session.CanPurgeLegacyTrash) return false;
        using CancellationTokenSource operation = CancellationTokenSource.CreateLinkedTokenSource(token);
        _mediaTrashOperation = operation;
        CancellationToken ct = operation.Token;
        bool Current() => !_isClosing && !ct.IsCancellationRequested && BoundaryCurrent() && isCurrent();
        _existingMediaTrashOpen = true;
        string title = Texts.T(permanently ? "legacyTrash.purge" : "existingMediaTrash.action");
        List<LegacyTrashEntry> moved = new();
        LegacyTrashPreview? unfinished = null;
        LegacyTrashEntry? directParked = null;
        string? filename = null;
        Exception? moveFailure = null;
        bool deleted = false, directFileBusy = false;
        LegacyTrashRefusal? directRefusal = null;
        try
        {
            await ReleaseTrashOriginalReadersAsync();
            if (!Current()) return false;
            IReadOnlyList<LegacyTrashPreview> previews = await prepare(ct, name => filename = name);
            if (previews.Count == 0 || !Current() || permanently && previews.Count != 1) return false;
            if (previews.Any(p => p.Selection.IsShared) ||
                previews.Select(p => p.Snapshot.OriginalPath).Distinct(LegacyTrashReservations.Paths).Count() != previews.Count)
            {
                ShowNotification(title, Texts.T("mediaTrash.shared"), NotificationType.Warning, operation: "media.trash.shared");
                return false;
            }

            if (permanently)
            {
                LegacyTrashPreview preview = previews[0];
                DirectTrashProtection review = await _session.ReadDirectTrashProtectionAsync(preview, ct);
                TrashProtection consent = review.Protection;
                if (!Current()) return false;
                var prompt = MediaTrashPrompt.Build("ExistingMediaTrashDeleteConfirm", title,
                    preview.Snapshot.Original.Name, [(preview.Snapshot.Evidence.Length, consent, review.ProfileWarnings)]);
                if (!await ShowTrashOperationPromptAsync(prompt.Window, ct) || !Current()) return false;
                await ReleaseTrashOriginalReadersAsync();
                if (!Current()) return false;
                unfinished = preview;
                directParked = await _session.ParkLegacyTrashAsync(preview, ct, stillAllowed: BoundaryCurrent, purgeConsent: consent);
                unfinished = null;
                if (Current())
                {
                    await _session.PurgeLegacyTrashAsync(directParked, ct, BoundaryCurrent, consent);
                    deleted = true;
                }
            }
            else
            {
                var warnings = await _session.ReadTrashMoveWarningsAsync(previews, ct);
                if (!Current()) return false;
                if (warnings.Count != 0)
                {
                    long bytes = 0;
                    foreach (var preview in previews)
                        bytes += Math.Min(preview.Snapshot.Evidence.Length, long.MaxValue - bytes);
                    var prompt = DialogPrompt.Build(title, Texts.T("mediaTrash.moveReview", previews.Count, SizeText.Format(bytes)),
                        Texts.T("media.managed.park"), Texts.T("action.cancel"), danger: true,
                        automationId: "ExistingMediaTrashMoveConfirm",
                        detail: string.Join(Environment.NewLine, warnings.Select(warning => warning.LocalizedMessage)),
                        order: DialogButtonOrder.PrimaryRight);
                    if (!await ShowTrashOperationPromptAsync(prompt.Window, ct) || !Current()) return false;
                    await ReleaseTrashOriginalReadersAsync();
                }

                // A failed operation may have advanced the journal. Undo only the rows actually returned as Parked.
                foreach (var approved in previews)
                {
                    if (!Current()) break;
                    unfinished = approved;
                    moved.Add(await _session.ParkLegacyTrashAsync(approved, ct, stillAllowed: BoundaryCurrent));
                    unfinished = null;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception error) when (DesktopSessionHost.IsMediaTrashError(error))
        {
            directRefusal = error as LegacyTrashRefusal;
            directFileBusy = directParked != null && DesktopSessionHost.IsMediaTrashFileBusy(error);
            if (!permanently)
            {
                filename = unfinished?.Snapshot.Original.Name ?? filename;
                Log.Warning(error, "Could not move {FileName} to the media trash", DesktopLog.RedactText(filename ?? string.Empty));
                if (Current()) moveFailure = error;
            }
            else if (Current() && directParked == null)
            {
                string key = error switch
                {
                    MediaTrashCapacityException => "mediaTrash.capacity",
                    LegacyTrashVolumeException => "mediaTrash.differentVolume",
                    _ when DesktopSessionHost.IsMediaTrashFileBusy(error) => "mediaTrash.fileBusy",
                    _ => "mediaTrash.directInterrupted"
                };
                ShowNotification(title, directRefusal?.LocalizedMessage ?? Texts.T(key), NotificationType.Warning, operation: "media.trash.move");
            }
        }
        finally
        {
            _trashMoveConfirmation = null;
            try
            {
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
                if (!_isClosing && directParked != null)
                {
                    RefreshTrashMediaViews([directParked]);
                    await ReportDirectTrashResultAsync(directParked, deleted, directFileBusy, directRefusal, BoundaryCurrent);
                }
            }
            finally
            {
                _mediaTrashOperation = null;
                _existingMediaTrashOpen = false;
            }
        }
        if (moveFailure != null && !_isClosing && BoundaryCurrent()) ReportMediaTrashMoveFailure(title, filename, moveFailure);
        return moved.Count > 0 || directParked != null;
    }

    private async Task<bool> ShowTrashOperationPromptAsync(Window prompt, CancellationToken token)
    {
        _trashMoveConfirmation = prompt;
        using CancellationTokenRegistration close = token.Register(() =>
            Dispatcher.UIThread.Post(() => { if (prompt.IsVisible) prompt.Close(); }));
        return await prompt.ShowDialog<bool>(this);
    }

    private void ReportMediaTrashMoveFailure(string title, string? filename, Exception error)
    {
        string detail = DesktopLog.RedactText(error.Message);
        string reason = error switch
        {
            LegacyTrashRefusal refusal => refusal.LocalizedMessage,
            MediaTrashCapacityException => Texts.T("mediaTrash.capacity"),
            LegacyTrashVolumeException => Texts.T("mediaTrash.differentVolume"),
            _ when DesktopSessionHost.IsMediaTrashFileBusy(error) => Texts.T("mediaTrash.fileBusy"),
            FileNotFoundException or DirectoryNotFoundException => Texts.T("legacyTrash.candidate.Missing"),
            UnauthorizedAccessException => Texts.T("mediaTrash.moveAccessDenied"),
            _ => detail
        };
        string? name = string.IsNullOrWhiteSpace(filename) ? null : DesktopLog.RedactText(filename);
        string message = name == null ? Texts.T("mediaTrash.moveFailed", reason) : Texts.T("mediaTrash.moveFileFailed", name, reason);
        ShowNotificationCore(title, message, NotificationType.Warning, name, MediaTrashMoveFailureOperation,
            details: error.GetType().Name + " · " + detail);
    }

    private async Task ReportDirectTrashResultAsync(LegacyTrashEntry parked, bool deleted, bool fileBusy,
        LegacyTrashRefusal? refusal, Func<bool> boundaryCurrent)
    {
        if (!boundaryCurrent()) return;
        LegacyTrashPhase? phase = null;
        try { phase = await _session.ReadVisibleLegacyTrashPhaseAsync(parked); }
        catch (Exception error) when (DesktopSessionHost.IsMediaTrashError(error)) { }
        if (_isClosing || !boundaryCurrent()) return;
        bool confirmed = deleted && phase == LegacyTrashPhase.Purged;
        string message = confirmed ? Texts.T("mediaTrash.purged", 1) : Texts.T(phase == LegacyTrashPhase.Parked
            ? "mediaTrash.directParked" : "mediaTrash.directInterrupted");
        if (refusal != null) message += Environment.NewLine + refusal.LocalizedMessage;
        if (fileBusy) message += Environment.NewLine + Texts.T("mediaTrash.fileBusy");
        ShowNotification(Texts.T("legacyTrash.title"), message, confirmed ? NotificationType.Success : NotificationType.Warning,
            operation: "media.trash.delete");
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

    private void RefreshTrashMediaViews(IReadOnlyList<LegacyTrashEntry> changed, IReadOnlyList<ResourceId>? affected = null)
    {
        var threads = affected ?? changed.Select(entry => LegacyTrashSelection.TryReadOwner(entry, out var owner)
            ? owner!.Occurrence.Thread : null).OfType<ResourceId>().Distinct().ToArray();
        _archiveIndex?.MarkDirty(threads);
        _legacyMediaRebuildPending = true;
        if (ShellHiddenNow || _selectedPage != WorkspacePage.Media) _mediaPage?.MarkParkedSourcesChanged();
        RebuildMediaAfterLegacyReturn();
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
        // Run metadata recovery after handoff. This path never removes a staged file.
        OpenActions.Start(() => _session.RetryLegacyTrashMetadataAsync(CancellationToken.None), "media-trash.metadata-recovery");
        if (!LegacyTrashService.SupportsAutomaticRetention || !_session.CanPurgeLegacyTrash) return;
        _mediaTrashTimer ??= new DispatcherTimer(TimeSpan.FromMinutes(15), DispatcherPriority.Background, (_, _) =>
            OpenActions.Start(RunMediaTrashRetentionAsync, "media-trash.retention"));
        _mediaTrashTimer.Start();
    }

    private async Task RunMediaTrashRetentionAsync()
    {
        if (!_session.CanPurgeLegacyTrash || _isClosing || _legacyTrashDialog != null || _existingMediaTrashOpen || _archivePage?.IsArchiveCleanupOpen == true || _mediaTrashSweep != null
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
