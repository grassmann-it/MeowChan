using System;
using System.Collections.Generic;
using MeowChan.Interfaces;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Desktop;

namespace MeowChan;

public partial class MainWindow
{
    private bool _largeReaderOpen;
    private PageReturn? _largeReaderMediaReturn;
    private Action? _readerRestoreOrigin;
    private WorkspacePage _readerOriginPage;
    private Control? _readerOriginFocus;
    private sealed record ReaderSettingsVisit(WorkspacePage Origin, Action RestorePlace);
    private ReaderSettingsVisit? _readerSettingsVisit;

    private bool LargeReaderHasMediaOrigin => _largeReaderOpen && _largeReaderMediaReturn != null
        && ReferenceEquals(_largeReaderMediaReturn, _mediaReturn);

    private WorkspacePage FooterSelectedPage => _selectedPage == WorkspacePage.Archive && LargeReaderHasMediaOrigin
        ? _largeReaderMediaReturn is TaggingPageReturn ? WorkspacePage.Tagging : WorkspacePage.Media
        : _selectedPage;

    private void UpdateReaderOriginFooter(PageReturn origin)
    {
        WorkspacePage page = FooterSelectedPage;
        ArchiveNavigationButton.IsSelected = page == WorkspacePage.Archive;
        MediaNavigationButton.IsSelected = page == WorkspacePage.Media;
        TaggingNavigationButton.IsSelected = page == WorkspacePage.Tagging;
        // The ordinary footer plan also updates the active destination under More.
        if (!ArchiveNavigationButton.IsVisible || !(origin is TaggingPageReturn ? TaggingNavigationButton : MediaNavigationButton).IsVisible)
            UpdatePageNavigation();
    }

    private void CloseLargeReaderFromEscape()
    {
        if (LargeReaderHasMediaOrigin && CanReturnToMedia)
            ReturnToMedia(restorePlace: true);
        else
            CloseLargeReader();
    }

    private void ShowReaderSettingsAt(string? fieldId)
    {
        if (!_largeReaderOpen)
        {
            ShowSettingsAt(fieldId);
            return;
        }
        WorkspacePage origin = _selectedPage;
        Action restorePlace = ArchivePage.CaptureReaderSettingsReturn(() => _largeReaderOpen && !_isClosing);
        OpenSettingsField(fieldId, activateArchive: false, preserveReader: true, ignoreReaderOverlay: true, onOpened: () =>
        {
            // Keep the frame and its return routes alive while Settings is shown.
            _readerSettingsVisit = new(origin, restorePlace);
            _largeReaderOpen = false;
            UpdateMediaPerformancePhase();
            ReaderHost.IsVisible = false;
            UpdateShellFeedbackActionVisibility();
            if (origin != WorkspacePage.Archive) _ = ArchivePage.PauseInlineVideos(); // leaving the archive already pauses them
            _settingsEditor?.SetReaderReturn(ReturnFromReaderSettings);
            UpdateMediaReturn();
            RefreshReadingResumePresentation();
        });
    }

    private bool CanReturnFromReaderSettings => _readerSettingsVisit != null && _selectedPage == WorkspacePage.Settings && !WorkspaceCommandBusy;

    private void ReturnFromReaderSettings()
    {
        if (!CanReturnFromReaderSettings || _readerSettingsVisit is not { } visit) return;
        if (!NavigateWorkspaceCore(visit.Origin, activateArchive: false, openDisabledBooru: false, preserveReader: true)) return;

        EndReaderSettingsVisit();
        _largeReaderOpen = true;
        UpdateMediaPerformancePhase();
        ReaderHost.IsVisible = true;
        UpdateShellFeedbackActionVisibility();
        PauseInspectorPreviews();
        UpdateMediaFocusChrome();
        RefreshReadingResumePresentation();
        UpdateMediaReturn();
        if (LargeReaderHasMediaOrigin && _largeReaderMediaReturn is { } origin) UpdateReaderOriginFooter(origin);
        Dispatcher.UIThread.Post(visit.RestorePlace, DispatcherPriority.Loaded);
    }

    private void EndReaderSettingsVisit()
    {
        if (_readerSettingsVisit == null) return;
        _readerSettingsVisit = null;
        _settingsEditor?.SetReaderReturn(null);
    }

    private void OpenLargeReader(Control? origin = null) => OpenLargeReader(origin, null);

    private void OpenLargeReader(Control? origin, IReadOnlyList<ResourceId>? frozenThreads) =>
        OpenLargeReader(origin, frozenThreads, null);

    private void OpenLargeReader(Control? origin, IReadOnlyList<ResourceId>? frozenThreads, ResourceId? includeInScope)
    {
        if (_largeReaderOpen || _readerSettingsVisit != null || _isClosing || _archivePage?.IsReaderDialogOpen == true) return;
        try
        {
            // Geometry restoration must not take focus from the original host.
            _readerRestoreOrigin = ArchivePage.CaptureGalleryOrigin(restoreReaderFocus: false);
            _readerOriginPage = _selectedPage;
            _readerOriginFocus = origin;
            ArchivePage.SetReaderCloseTarget(_selectedPage switch
            {
                WorkspacePage.Downloads => "nav.downloads",
                WorkspacePage.Media => "nav.media",
                WorkspacePage.Tagging => "nav.tagging",
                _ => "nav.archive"
            });
            ArchivePage.HostLargeReader(ReaderHost,
                present: () =>
                {
                    _largeReaderOpen = true;
                    UpdateMediaPerformancePhase();
                    UpdateShellFeedbackActionVisibility();
                    PauseInspectorPreviews();
                    UpdateMediaFocusChrome();
                    RefreshReadingResumePresentation();
                },
                scope: () =>
                {
                    if (frozenThreads != null) ArchivePage.SetReaderScope(frozenThreads);
                    else OpenActions.Start(() => ArchivePage.FreezeReaderScopeAsync(includeInScope), "reader.open.scope");
                });
        }
        catch (Exception error)
        {
            _largeReaderOpen = false;
            UpdateMediaPerformancePhase();
            if (CanShowInspectorPreviews()) RefreshWorkspaceInspector();
            Exception failure = ArchivePage.RollBackReaderHosting(error,
                () => ArchivePage.SetReaderCloseTarget(null),
                UpdateMediaFocusChrome,
                RefreshReadingResumePresentation);
            _readerRestoreOrigin = null;
            _readerOriginFocus = null;
            if (ArchivePage.IsFatalReaderHostingFailure(failure)
                || !UnhandledErrors.TryRecover(failure, "reader.open.hosting"))
            {
                if (ReferenceEquals(failure, error)) throw;
                throw failure;
            }
        }
    }

    // O2-01: the origin of an Enter or a double-click (the list, a tapped row) takes no focus after the reader closed; the list's selected row does.
    // The page is shown again in this turn and may not have its layout yet: a focus that did not take, or was lost again, is repeated once after it.
    private void RestoreReaderOriginFocus(Control? origin, WorkspacePage page)
    {
        Control? Target() => ReaderOriginFocus.Resolve(origin, page switch
        {
            WorkspacePage.Downloads => ThreadsDataGrid,
            WorkspacePage.Archive => ArchivePage.ThreadListFocusTarget,
            _ => null
        });
        bool focused = Target()?.Focus() == true;
        if (focused && FocusManager?.GetFocusedElement() != null) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (!_largeReaderOpen && !_isClosing && FocusManager?.GetFocusedElement() == null) Target()?.Focus();
        }, DispatcherPriority.Loaded);
    }

    private void CloseLargeReader(bool restoreOrigin = true)
    {
        if ((!_largeReaderOpen && _readerSettingsVisit == null) || (restoreOrigin && _archivePage?.IsFilenameSearchOpen == true)) return;
        EndReaderSettingsVisit();
        if (_gallery != null && restoreOrigin) CloseGallery(restoreOrigin: false);
        ContentControl host = ReaderHost;
        Control pane = (Control)host.Content!;
        host.Content = null;
        host.IsVisible = false;
        if (_largeReaderMediaReturn is { } mediaOrigin)
        {
            _largeReaderMediaReturn = null;
            Grid.SetRowSpan(host, 2);
            if (_selectedPage == WorkspacePage.Archive && !_isClosing) UpdateReaderOriginFooter(mediaOrigin);
        }
        ArchivePage.AttachReader(pane);
        _largeReaderOpen = false;
        UpdateMediaPerformancePhase();
        ArchivePage.SetReaderCloseTarget(null);
        UpdateShellFeedbackActionVisibility();
        if (!_isClosing) UpdateMediaFocusChrome();
        if (CanShowInspectorPreviews()) RefreshWorkspaceInspector();
        RefreshReadingResumePresentation();
        if (restoreOrigin)
        {
            _readerRestoreOrigin?.Invoke();
            if (_selectedPage != _readerOriginPage) NavigateWorkspace(_readerOriginPage, activateArchive: false);
            RestoreReaderOriginFocus(_readerOriginFocus, _readerOriginPage);
        }
        _readerRestoreOrigin = null;
        _readerOriginFocus = null;
        ReturnToReaderGroups(restoreOrigin); // URSA-12 shared close hook.
        if (restoreOrigin) ReturnToPostBookmarks();
    }
}
