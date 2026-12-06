using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Persistence;

namespace MeowChan;

// Q3-B shell orchestration for persistent deletion marks across GalleryViewer and MediaPage.
// Keeps mark reads off the UI thread, honors MediaContentBoundary without leaking hidden Booru posts,
// never auto-advances the gallery, and refreshes MediaPage without rebuilding the archive index.
public partial class MainWindow
{
    private static readonly MediaContentBoundary NonProviderRejectBoundary = new(null, null);
    private int _mediaRejectsLoadInFlight;
    private Task _mediaRejectsLoadTask = Task.CompletedTask;

    internal Task MediaRejectsLoadTaskForTests => _mediaRejectsLoadTask;

    private void WireGalleryRejectActions()
    {
        if (_gallery == null) return;
        _gallery.ReadMediaRejected = ReadGalleryMediaRejected;
        _gallery.MediaRejectSetRequested += (entry, marked) =>
            OpenActions.Start(() => SetGalleryMediaRejectedAsync(entry, marked), "gallery.delete-mark");
        EnsureMediaRejectsLoaded();
    }

    private void AttachMediaPageRejects(MediaPage page)
    {
        page.AttachMediaRejects(
            () => _session.MediaRejectRevision,
            _session.LoadMediaRejectsAsync,
            _session.IsMediaRejected,
            SetMediaPageRejectedAsync);
        EnsureMediaRejectsLoaded();
    }

    private void EnsureMediaRejectsLoaded()
    {
        if (_isClosing || _session.MediaRejectRevision != null
            || Interlocked.Exchange(ref _mediaRejectsLoadInFlight, 1) == 1) return;
        _mediaRejectsLoadTask = LoadMediaRejectsInBackgroundAsync();
    }

    private async Task LoadMediaRejectsInBackgroundAsync()
    {
        try
        {
            await _session.LoadMediaRejectsAsync().ConfigureAwait(false);
            if (!_isClosing)
                await Dispatcher.UIThread.InvokeAsync(NotifyMediaRejectsChanged);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ObjectDisposedException or OperationCanceledException)
        {
            // Keep revision null; review filter and actions refuse explicitly instead of treating unreadable data as empty.
        }
        finally
        {
            Interlocked.Exchange(ref _mediaRejectsLoadInFlight, 0);
        }
    }

    private bool? ReadGalleryMediaRejected(GalleryEntry entry)
    {
        if (_isClosing || MediaRejectStore.KeyOf(entry) == null) return null;
        if (_session.MediaRejectRevision == null)
        {
            EnsureMediaRejectsLoaded();
            return null;
        }
        MediaContentBoundary boundary;
        if (BooruMediaIdentity.IsBooruThread(entry.Key.Thread))
        {
            if (Volatile.Read(ref _galleryContent) is not { } snapshot
                || snapshot.Generation != GalleryContentGeneration()
                || snapshot.Boundary is not { } galleryBoundary
                || !snapshot.Allows(entry))
                return null;
            boundary = galleryBoundary;
        }
        else
        {
            boundary = NonProviderRejectBoundary;
        }
        return _session.IsMediaRejected(entry, boundary);
    }

    /// <summary>A localized reason for a refused or failed save; the store's English exception text is never shown.</summary>
    internal static string SaveFailureReason(Exception error) => StoreLimitText.Describe(error) is { } limit
        ? limit
        : Texts.T(error switch
        {
            InvalidDataException => "gallery.deleteMark.error.reason.invalid",
            IOException or UnauthorizedAccessException => "gallery.deleteMark.error.reason.io",
            _ => "gallery.deleteMark.error.reason.other"
        });

    private async Task SetGalleryMediaRejectedAsync(GalleryEntry entry, bool marked)
    {
        if (_isClosing || MediaRejectStore.KeyOf(entry) == null || !AllowsLocalGalleryEntry(entry)) return;
        try
        {
            await _session.SetMediaRejectedAsync(entry, marked);
            if (!_isClosing) NotifyMediaRejectsChanged();
        }
        catch (OperationCanceledException) when (_isClosing) { }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            if (!_isClosing && AllowsLocalGalleryEntry(entry))
                ShowNotification(Texts.T("notification.error"), Texts.T("gallery.deleteMark.error.save", SaveFailureReason(error)),
                    NotificationType.Warning, operation: "gallery.delete-mark");
        }
    }

    private async Task SetMediaPageRejectedAsync(MediaLibraryEntry entry, bool marked, Func<bool> presentationCurrent)
    {
        Func<bool> hostCurrent = CaptureMediaPageMenuGuard();
        if (!hostCurrent() || !presentationCurrent() || MediaRejectStore.KeyOf(entry) == null) return;
        MediaPage page = _mediaPage!;
        Control? origin = FocusManager?.GetFocusedElement() as Control;
        try
        {
            await _session.SetMediaRejectedAsync(entry, marked);
        }
        catch (OperationCanceledException) when (_isClosing) { }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            if (!_isClosing && hostCurrent() && presentationCurrent())
                ShowNotification(Texts.T("notification.error"), Texts.T("gallery.deleteMark.error.save", SaveFailureReason(error)),
                    NotificationType.Warning, operation: "media.delete-mark");
            return;
        }
        if (_isClosing) return;
        bool restoreFocus = hostCurrent() && presentationCurrent();
        object? rows = page.Grid.ItemsSource;
        NotifyMediaRejectsChanged();
        if (restoreFocus && ReferenceEquals(_mediaPage, page))
        {
            page.RestoreMediaMenuActionFocus(ReferenceEquals(rows, page.Grid.ItemsSource) ? origin : null,
                () => hostCurrent() && !OwnedWindows.Any(window => window.IsVisible && !MeowChan.Desktop.Views.Shortcuts.ShortcutsWindow.IsPassive(window)));
        }
    }

    private void NotifyMediaRejectsChanged()
    {
        if (_isClosing) return;
        _gallery?.NotifyMediaRejectStateChanged();
        _mediaPage?.RefreshMediaRejects();
    }
}
