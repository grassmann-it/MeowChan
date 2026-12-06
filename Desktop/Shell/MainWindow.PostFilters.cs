using System;
using System.Threading.Tasks;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Persistence;

namespace MeowChan;

// Post filters (plan P2): one shared snapshot for the reader and its dialog, loaded once the session is ready.
public partial class MainWindow
{
    private PostFilterSession? _postFilterSession;
    private bool _postFiltersLoading;

    private bool DockPostFiltersReady => _postFilterSession == null
        || _postFilterSession.CurrentForSettings is { State: PostFilterStoreState.Ready };

    private void InitializePostFilters()
    {
        PostFilterSession filters = new(_session.PostFilterService);
        _postFilterSession = filters;
        ArchivePage.DockPostFiltersReady = () => DockPostFiltersReady;
        ArchivePage.PostFilters = filters;
        filters.Changed += OnPostFiltersChanged;
        ArchivePage.ReaderView.Changed += OnInspectorReaderViewChanged;
        ArchivePage.PostFilter.Changed += OnInspectorPostFiltersChanged;
        _session.StateChanged += OnPostFilterSessionStateChanged;
        Closed += (_, _) =>
        {
            _session.StateChanged -= OnPostFilterSessionStateChanged;
            filters.Changed -= OnPostFiltersChanged;
            ArchivePage.ReaderView.Changed -= OnInspectorReaderViewChanged;
            ArchivePage.PostFilter.Changed -= OnInspectorPostFiltersChanged;
        };
        LoadPostFiltersWhenReady();
    }

    private void OnInspectorReaderViewChanged(object? sender, EventArgs e)
    {
        _mediaPage?.RefreshMediaDockPolicy();
        if (CanShowInspectorPreviews()) RefreshWorkspaceInspector();
    }

    private void OnInspectorPostFiltersChanged(object? sender, EventArgs e)
    {
        if (!_workspaceInitialized || _isClosing) return;
        _mediaPage?.RefreshMediaDockPolicy();
        InvalidateInspectorPreviews();
    }

    private void OnPostFiltersChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.UIThread.CheckAccess()) ApplyPostFilterChange();
        else Dispatcher.UIThread.Post(ApplyPostFilterChange, DispatcherPriority.Send);
    }

    private void ApplyPostFilterChange()
    {
        if (_postFilterSession?.Current != null)
            _session.StateChanged -= OnPostFilterSessionStateChanged;
        _archivePage?.RefreshArchiveDockPresentation();
        _mediaPage?.RefreshMediaDockPolicy();
        if (_workspaceInitialized && !_isClosing && !DockPostFiltersReady) ClearInspectorPreviews();
        if (CanShowInspectorPreviews()) RefreshWorkspaceInspector();
        RefreshSettingsPostFilters();
    }

    private void RefreshSettingsPostFilters()
    {
        if (_isClosing) return;
        _settingsEditor?.UpdatePostFilterRules(_postFilterSession?.CurrentForSettings);
        if (_postFilterSession is { Current: null, LoadError: not null } && CanShowInspectorPreviews())
            RefreshWorkspaceInspector();
    }

    private void OnPostFilterSessionStateChanged()
    {
        if (_session.State == DesktopSessionState.Ready)
            Dispatcher.UIThread.Post(LoadPostFiltersWhenReady);
    }

    private void LoadPostFiltersWhenReady()
    {
        if (_isClosing || _postFiltersLoading || _postFilterSession is not { Current: null } filters
            || _session.State != DesktopSessionState.Ready) return;
        _postFiltersLoading = true;
        _ = LoadPostFiltersAsync(filters);
    }

    private async Task LoadPostFiltersAsync(PostFilterSession filters)
    {
        // A failure keeps the reader unfiltered; the dialog shows the reason and loads again when it opens.
        try { await filters.LoadAsync(); }
        finally { _postFiltersLoading = false; }
    }
}
