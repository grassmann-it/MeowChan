using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using MeowChan.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Booru;

/// <summary>
/// The post actions of the gallery (booru-design-final 3.3/3.4). With the Details panel shown they live in the panel (primary download in
/// one row alongside the quiet actions and "More post actions"); with the panel closed the download (primary fill, icon only) and the
/// post menu sit at the top right of the stage. Row 2 of the toolbar carries no post action any more.
/// </summary>
internal sealed partial class BooruWorkbenchView
{
    private readonly Button _galleryMore = new() { Name = "BooruGalleryActions" };
    private readonly ToolbarLabel _downloadLabel = new("download-cloud");
    private ContextMenuHost _galleryMenu = null!;
    private GalleryMenuTarget? _galleryMenuTarget;
    private string? _downloadIcon;

    private sealed record GalleryMenuTarget(object? Tab, BooruResultTarget Result, BooruResultRowView Row,
        long? ContentRevision, BooruPreviewTreatment Treatment);

    private GalleryMenuTarget? CaptureGalleryMenuTarget()
    {
        if (_gallery.CurrentPostId is not { } id || CurrentGalleryTarget(id) is not { } result
            || _model.Search.ResultRow(result) is not { } row) return null;
        return new(_tabs.SelectedItem, result, row, _model.Search.PreviewContent?.Snapshot.Revision, PreviewTreatment(row.Post));
    }

    private void BuildGalleryActions()
    {
        Button download = _gallery.DownloadButton;
        download.Content = _downloadLabel;
        _downloadLabel.ShowLabel = false;
        foreach (Button button in new[] { download, _galleryMore })
        {
            button[!WidthProperty] = new DynamicResourceExtension(WorkspaceTokens.SizeControl);
            button[!HeightProperty] = new DynamicResourceExtension(WorkspaceTokens.SizeControl);
            button.MinWidth = button.MinHeight = 0;
            button.Padding = default;
            button.HorizontalContentAlignment = HorizontalAlignment.Center;
            button.VerticalContentAlignment = VerticalAlignment.Center;
            button.Focusable = button.IsTabStop = true;
        }
        _galleryMore.Classes.Add(WorkspaceIcons.SquareClass);
        IconButtons.Apply(_galleryMore, "more-horizontal", Texts.T("booru.toolbar.postActions"));
        PopupToggle.Prepare(_galleryMore);
        AutomationProperties.SetAutomationId(_galleryMore, _galleryMore.Name);
        _galleryMenu = new ContextMenuHost(_galleryMore, ComposeGalleryMenu, FocusGalleryStage, toggle: true);
        _galleryMore.Click += (_, _) => _galleryMenu.Activate();
        _gallery.StageActions.Children.AddRange([download, _galleryMore]);
    }

    private ContextMenuBuilder? ComposeGalleryMenu()
    {
        if (CaptureGalleryMenuTarget() is not { } target) return null;
        _galleryMenuTarget = target;
        bool Current() => _galleryMenuTarget == target && CaptureGalleryMenuTarget() == target;
        return ComposeGalleryMenu(target, Current);
    }

    /// <summary>The post menu of the gallery (stage overlay and Details panel): open in the browser, in a new window, full screen.</summary>
    private ContextMenuBuilder ComposeGalleryMenu(GalleryMenuTarget target, Func<bool> current)
    {
        string title = Texts.T("booru.toolbar.postActions");
        ContextMenuBuilder menu = new ContextMenuBuilder().Named(title);
        if (BooruPostLinks.TryCanonical(target.Row.Post, out string url))
            menu.Item("BooruGalleryOpenPost", Texts.T("booru.ui.post.open"),
                () => OpenActions.Start(() => OpenLinkAsync(url, target.Result), "booru.gallery.openPost"),
                availableWhen: current, icon: "external-link",
                tooltip: Texts.T("booru.ui.post.openTip", url, BooruText.ProviderName(target.Row.Post.SourceId)));
        AddGalleryWindowActions(menu, target.Result, current);
        return menu;
    }

    private void AddGalleryWindowActions(ContextMenuBuilder menu, BooruResultTarget target, Func<bool> current)
    {
        menu.Item("BooruGalleryOpenWindow", Texts.T("booru.gallery.openWindow"),
            () => { if (current()) OpenResultViewer(target); }, availableWhen: current, icon: "monitor");
        menu.Command("window.fullscreen", () => { if (current()) _gallery.ToggleFullscreen(); },
            availableWhen: current, keyContext: "gallery");
    }

    private void RenderGalleryActions(BooruSearchView view)
    {
        GalleryMenuTarget? target = GalleryResult(view) ? CaptureGalleryMenuTarget() : null;
        if (_galleryMenuTarget is { } previous && previous != target)
        {
            _galleryMenuTarget = null;
            _galleryMenu.Close();
        }
        // The download is visible exactly once: in the panel while it is shown, else on the stage.
        _gallery.ShowStageOverlays = target is not null && !_mediaSidebar.IsVisible;
        if (target is null) return;

        string title = Texts.T("booru.toolbar.postActions");
        AutomationProperties.SetName(_galleryMore, title);
        ToolTip.SetTip(_galleryMore, title);

        string icon = target.Row.CanRetry ? "refresh-cw" : "download-cloud";
        if (_downloadIcon != icon)
        {
            _downloadIcon = icon;
            _downloadLabel.SetIcon(icon);
        }
        _downloadLabel.Text = target.Row.CanRetry ? BooruText.RetryOriginal(target.Row) : Texts.T("booru.ui.load");
    }
}
