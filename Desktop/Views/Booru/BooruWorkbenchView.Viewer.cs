using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using MeowChan.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Booru;

internal sealed partial class BooruWorkbenchView : IAsyncDisposable
{
    public async System.Threading.Tasks.ValueTask DisposeAsync()
    {
        Task cleanup = _resultViewer?.DisposeAsync().AsTask() ?? Task.CompletedTask;
        Dispose();
        await Task.WhenAll(cleanup, _retiredViewerCleanup, _gallery.PlaybackCleanup, _mediaSidebar.PlaybackCleanup, HoverPlaybackCleanup);
    }

    private HashSet<string> _selectedResults = new(StringComparer.Ordinal);
    private BooruResultViewerWindow? _resultViewer;
    private Task _retiredViewerCleanup = Task.CompletedTask;
    private (Size Size, PixelPoint Position)? _viewerBounds;
    internal (Size Size, PixelPoint Position)? OpenViewerBounds => _resultViewer?.NormalBounds;
    internal Func<(Size Size, PixelPoint Position)?>? RestoreViewerBounds { get; set; }
    internal Action<(Size Size, PixelPoint Position)>? SaveViewerBounds { get; set; }

    private void DismissResultViewer() => _resultViewer?.Close();

    private void RefreshResultViewerSampleSettings() => _resultViewer?.RefreshSampleSettings();

    internal bool OpenResultViewer(string postId)
    {
        BooruSearchView view = _model.Search.View;
        return view.VisibleRows.FirstOrDefault(row => row.Post.PostId == postId) is { } row
            && OpenResultViewer(BooruResultTarget.From(view, row));
    }

    private bool OpenResultViewer(BooruResultTarget target)
    {
        if (!IsCurrentSearchSurface() || TopLevel.GetTopLevel(this) is not Window owner
            || _model.Search.ResultRow(target) is not { } row || PreviewTreatment(row.Post) == BooruPreviewTreatment.Hide) return false;
        int? tab = SearchTabs.ActiveId;
        if (_resultViewer is { } previous)
        {
            previous.Close();
            Task cleanup = previous.Cleanup;
            if (!cleanup.IsCompletedSuccessfully)
                _retiredViewerCleanup = _retiredViewerCleanup.IsCompletedSuccessfully ? cleanup : Task.WhenAll(_retiredViewerCleanup, cleanup);
        }
        BooruResultViewerWindow viewer = new(_model.Search, target, _selectedResults, () => Render(force: true),
            openPost: (url, shown) => OpenActions.Start(() => OpenLinkAsync(url, shown), "booru.viewer.openPost"),
            sampleSettings: ReadGallerySampleSettings, playbackOptions: ReadPlaybackOptions,
            videoDecoding: PlaybackGate?.VideoDecoding, revealScope: _previewReveals);
        if ((_viewerBounds ??= RestoreViewerBounds?.Invoke()) is { } bounds) viewer.RestoreNormalBounds(owner, bounds);
        _resultViewer = viewer;
        _gallery.SuspendSamples(true);
        _mediaSidebar.SuspendPlayback(true);
        DismissTileHoverPreview();
        viewer.Closed += (_, _) => OpenActions.Start(async () =>
        {
            await viewer.Cleanup;
            if (!ReferenceEquals(_resultViewer, viewer)) return;
            _resultViewer = null;
            if (viewer.NormalBounds is { } saved && _viewerBounds != saved)
            {
                _viewerBounds = saved;
                SaveViewerBounds?.Invoke(saved);
            }
            if (_closed) return;
            // Keep the popup's last cursor only when its originating page is still current.
            BooruSearchView current = _model.Search.View;
            bool samePage = SearchTabs.ActiveId == tab && current.ResultRevision == target.Revision
                && current.VisibleRows.Any(row => row.Post.Identity == viewer.CurrentPost);
            if (samePage)
            {
                SetCursor(viewer.CurrentPostId);
                if (_resultView == BooruResultView.Gallery) ShowInGallery(current);
                else RenderMediaSidebar(current);
            }
            _gallery.SuspendSamples(false);
            _mediaSidebar.SuspendPlayback(false);
            if (samePage && _attached && IsEffectivelyVisible && IsSearchItem(_tabs.SelectedItem))
                FocusHit(viewer.CurrentPostId);
        }, "booru.viewer.return");
        viewer.Show(owner);
        return true;
    }

    private Button CreateListGalleryButton(ResultActions result)
    {
        string postId = result.PostId;
        Button open = new() { Name = "BooruView:" + postId, Content = CommandCatalog.Label("gallery.open"), HorizontalAlignment = HorizontalAlignment.Left,
            Focusable = false, IsTabStop = false };
        open.Classes.Add("ghost");
        string icon = CommandCatalog.Get("gallery.open").Icon;
        CompactAction(open, icon);
        AutomationProperties.SetName(open, CommandCatalog.Label("gallery.open") + ": " + Texts.T("booru.ui.post.title", postId));
        ToolTip.SetTip(open, AutomationProperties.GetName(open));
        bool canPreview = result.CurrentRow() is { } row && PreviewTreatment(row.Post) != BooruPreviewTreatment.Hide;
        open.IsEnabled = canPreview;
        if (!canPreview)
        {
            string reason = Texts.T("booru.previewPrivacy.hidden");
            ToolTip.SetTip(open, reason);
            ToolTip.SetShowOnDisabled(open, true);
            AutomationProperties.SetHelpText(open, reason);
        }
        open.Click += (_, _) =>
        {
            if (result.IsCurrent() && result.CurrentRow() is { } current && PreviewTreatment(current.Post) != BooruPreviewTreatment.Hide)
                OpenGallery(postId);
        };
        AutomationProperties.SetAutomationId(open, open.Name);
        return open;
    }

    private Button CreateTileSaveButton(BooruResultRowView row, ResultActions result)
    {
        ResultCommand load = result.LoadCommand(row);
        Button save = new()
        {
            Name = load.Prefix + result.PostId, Content = load.Label, Classes = { "ghost" },
            Focusable = false, IsTabStop = false
        };
        CompactAction(save, load.Icon);
        AutomationProperties.SetAutomationId(save, save.Name);
        AutomationProperties.SetName(save, load.Name);
        PresentTileSaveStatus(save, row, result, load);
        ToolTip.SetShowOnDisabled(save, true);
        save.Click += (_, _) =>
        {
            if (result.IsCurrent() && result.CurrentRow() is { } current && PreviewTreatment(current.Post) != BooruPreviewTreatment.Hide)
                result.Run(ResultAction.Load);
        };
        return save;
    }

    private static void PresentTileSaveStatus(Button save, BooruResultRowView row, ResultActions result, ResultCommand load)
    {
        save.IsEnabled = result.IsAvailable(ResultAction.Load, row);
        AutomationProperties.SetHelpText(save, load.Reason);
        ToolTip.SetTip(save, load.Tip);
    }

    private CheckBox CreateHitSelection(ResultActions result)
    {
        string postId = result.PostId;
        CheckBox select = new() { Name = "BooruSelect:" + postId, IsChecked = _selectedResults.Contains(postId) };
        AutomationProperties.SetAutomationId(select, select.Name);
        AutomationProperties.SetName(select, Texts.T("media.tile.selected") + ": " + Texts.T("booru.ui.post.title", postId));
        SizeCompactAction(select);
        ToolTip.SetTip(select, AutomationProperties.GetName(select));
        select.Click += (_, _) =>
        {
            if (!result.IsCurrent()) return;
            ToggleHitSelection(postId);
        };
        return select;
    }
}
