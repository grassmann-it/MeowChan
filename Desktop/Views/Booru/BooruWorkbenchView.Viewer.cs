using System;
using System.Collections.Generic;
using System.Linq;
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
        System.Threading.Tasks.Task cleanup = _resultViewer?.DisposeAsync().AsTask()
            ?? System.Threading.Tasks.Task.CompletedTask;
        Dispose();
        await cleanup;
    }

    private HashSet<string> _selectedResults = new(StringComparer.Ordinal);
    private BooruResultViewerWindow? _resultViewer;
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
        _resultViewer?.Close();
        BooruResultViewerWindow viewer = new(_model.Search, target, _selectedResults, () => Render(force: true),
            openPost: (url, shown) => OpenActions.Start(() => OpenLinkAsync(url, shown), "booru.viewer.openPost"),
            sampleSettings: ReadGallerySampleSettings);
        if ((_viewerBounds ??= RestoreViewerBounds?.Invoke()) is { } bounds) viewer.RestoreNormalBounds(owner, bounds);
        _resultViewer = viewer;
        _gallery.SuspendSamples(true);
        viewer.Closed += (_, _) =>
        {
            if (!ReferenceEquals(_resultViewer, viewer)) return;
            _resultViewer = null;
            if (viewer.NormalBounds is { } saved && _viewerBounds != saved)
            {
                _viewerBounds = saved;
                SaveViewerBounds?.Invoke(saved);
            }
            if (_closed) return;
            // The cursor follows the post the popup ended on; the inline gallery (when shown) moves there too.
            BooruSearchView current = _model.Search.View;
            if (SearchTabs.ActiveId != tab || current.ResultRevision != target.Revision
                || !current.VisibleRows.Any(row => row.Post.Identity == viewer.CurrentPost))
            {
                _gallery.SuspendSamples(false);
                return;
            }
            SetCursor(viewer.CurrentPostId);
            if (_resultView == BooruResultView.Gallery) ShowInGallery(current);
            _gallery.SuspendSamples(false);
            if (_attached && IsEffectivelyVisible && IsSearchItem(_tabs.SelectedItem)) FocusHit(viewer.CurrentPostId);
        };
        viewer.Show(owner);
        return true;
    }

    private WrapPanel CreateResultViewerActions(ResultActions result, bool compact = false)
    {
        string postId = result.PostId;
        WrapPanel actions = new() { Name = "BooruViewerActions:" + postId, Classes = { "workspace-toolbar" } };
        if (compact)
        {
            actions.Classes.Clear();
            actions.ItemSpacing = 4;
            actions.LineSpacing = 4;
        }
        Button open = new() { Name = "BooruView:" + postId, Content = CommandCatalog.Label("gallery.open"), HorizontalAlignment = HorizontalAlignment.Left,
            Focusable = false, IsTabStop = false };
        open.Classes.Add("ghost");
        string icon = CommandCatalog.Get("gallery.open").Icon;
        if (compact) CompactAction(open, icon);
        else CommandBindings.ShowIconBeforeText(open, icon);
        AutomationProperties.SetName(open, CommandCatalog.Label("gallery.open") + ": " + Texts.T("booru.ui.post.title", postId));
        if (compact) ToolTip.SetTip(open, AutomationProperties.GetName(open));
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
        CheckBox select = new() { Name = "BooruSelect:" + postId, Content = Texts.T("media.tile.selected"), IsChecked = _selectedResults.Contains(postId) };
        AutomationProperties.SetAutomationId(open, open.Name);
        AutomationProperties.SetAutomationId(select, select.Name);
        AutomationProperties.SetName(select, Texts.T("media.tile.selected") + ": " + Texts.T("booru.ui.post.title", postId));
        if (compact)
        {
            select.Content = null;
            SizeCompactAction(select);
            ToolTip.SetTip(select, AutomationProperties.GetName(select));
        }
        else select.Focusable = select.IsTabStop = false;
        select.Click += (_, _) =>
        {
            if (!result.IsCurrent()) return;
            if (!_selectedResults.Add(postId)) _selectedResults.Remove(postId);
            Render(force: true);
        };
        actions.Children.Add(open);
        actions.Children.Add(select);
        return actions;
    }
}
