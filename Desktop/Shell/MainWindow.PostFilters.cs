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
    private CompiledPostFilters _inspectorPostFilters = CompiledPostFilters.Empty;
    private bool _postFiltersLoading;
    private bool _archivePostFiltersAttached;

    private bool InspectorPostFiltersReady => _postFilterSession == null
        || _postFilterSession.CurrentForSettings is { State: PostFilterStoreState.Ready };

    private void InitializePostFilters()
    {
        PostFilterSession filters = new(_session.PostFilterService);
        _postFilterSession = filters;
        filters.Changed += OnPostFiltersChanged;
        _session.StateChanged += OnPostFilterSessionStateChanged;
        if (_archivePage != null) AttachArchivePostFilters();
        Closed += (_, _) =>
        {
            _session.StateChanged -= OnPostFilterSessionStateChanged;
            filters.Changed -= OnPostFiltersChanged;
            if (_archivePostFiltersAttached && _archivePage is { } archive)
            {
                archive.ReaderView.Changed -= OnInspectorReaderViewChanged;
                archive.PostFilter.Changed -= OnInspectorPostFiltersChanged;
            }
        };
        LoadPostFiltersWhenReady();
    }

    private void AttachArchivePostFilters()
    {
        if (_archivePostFiltersAttached || _archivePage == null || _postFilterSession == null) return;
        _archivePostFiltersAttached = true;
        ArchivePage.PostFilters = _postFilterSession;
        ArchivePage.ReaderView.Changed += OnInspectorReaderViewChanged;
        ArchivePage.PostFilter.Changed += OnInspectorPostFiltersChanged;
    }

    private void OnInspectorReaderViewChanged(object? sender, EventArgs e)
    {
        if (CanShowInspectorPreviews()) RefreshWorkspaceInspector();
    }

    private void OnInspectorPostFiltersChanged(object? sender, EventArgs e)
    {
        if (!_workspaceInitialized || _isClosing) return;
        InvalidateInspectorPreviews();
        RefreshMediaPostRules();
    }

    private void OnPostFiltersChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.UIThread.CheckAccess()) ApplyPostFilterChange();
        else Dispatcher.UIThread.Post(ApplyPostFilterChange, DispatcherPriority.Send);
    }

    private void ApplyPostFilterChange()
    {
        _inspectorPostFilters = CompiledPostFilters.Compile(_postFilterSession?.Current);
        if (_postFilterSession?.Current != null)
            _session.StateChanged -= OnPostFilterSessionStateChanged;
        if (_workspaceInitialized && !_isClosing && !InspectorPostFiltersReady) ClearInspectorPreviews();
        if (CanShowInspectorPreviews()) RefreshWorkspaceInspector();
        _archivePage?.RefreshArchiveDialogPreviewRules();
        RefreshMediaPostRules();
        RefreshSettingsPostFilters();
    }

    private void RefreshMediaPostRules()
    {
        DownloadTitleRulesChanged?.Invoke();
        _mediaPage?.InvalidatePanelPostRules();
        _taggingPage?.RefreshTaggingThreadTitles();
        _gallery?.InvalidateGalleryPostReplies();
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
