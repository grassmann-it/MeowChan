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
                TrashProtection consent = await _session.ReadDirectTrashProtectionAsync(preview, ct);
                if (!Current()) return false;
                var prompt = MediaTrashPrompt.Build("ExistingMediaTrashDeleteConfirm", title,
                    preview.Snapshot.Original.Name, [(preview.Snapshot.Evidence.Length, consent)]);
                _trashMoveConfirmation = prompt.Window;
                using CancellationTokenRegistration close = ct.Register(() =>
                    Dispatcher.UIThread.Post(() => { if (prompt.Window.IsVisible) prompt.Window.Close(); }));
                if (!await prompt.Window.ShowDialog<bool>(this) || !Current()) return false;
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

    private void ReportMediaTrashMoveFailure(string title, string? filename, Exception error)
    {
        string detail = DesktopLog.RedactText(error.Message);
        string reason = error switch
        {
            MediaTrashCapacityException => Texts.T("mediaTrash.capacity"),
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
