using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Booru;

internal sealed partial class BooruWorkbenchView
{
    private readonly StackPanel _gallerySplit = new()
    {
        Name = "BooruGallerySplit", Orientation = Orientation.Horizontal, IsVisible = false
    };
    private readonly Button _galleryMore = new() { Name = "BooruGalleryActions", Classes = { "split-menu" } };
    private readonly ToggleButton _tagsToggle = new() { Name = "BooruGalleryTagsToggle", Classes = { "toolbar-toggle" } };
    private readonly ToolbarLabel _downloadLabel = new("download-cloud");
    private readonly ToolbarLabel _tagsLabel = new("panel-right");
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
        download.Classes.Add("split-main");
        download.Content = _downloadLabel;
        _gallerySplit.Children.AddRange([download, _galleryMore]);
        _galleryMore.Content = CommandBindings.ButtonIcon("chevron-down", 14, byKey: true);
        _galleryMore.SizeChanged += (_, e) =>
        {
            if (e.HeightChanged && _galleryMore.Content is Control chevron)
                chevron.Width = chevron.Height = e.NewSize.Height <= 28 ? 12 : 14;
        };
        PopupToggle.Prepare(_galleryMore);
        _galleryMore.Focusable = true;
        _galleryMenu = new ContextMenuHost(_galleryMore, ComposeGalleryMenu, FocusGalleryStage, toggle: true);
        _galleryMore.Click += (_, _) => _galleryMenu.Activate();
        _tagsToggle[!HeightProperty] = new DynamicResourceExtension(WorkspaceTokens.SizeControl);
        _tagsToggle.MinHeight = _tagsToggle.MinWidth = 0;
        _tagsToggle.Padding = default;
        _tagsToggle.Content = _tagsLabel;
        AutomationProperties.SetAutomationId(_tagsToggle, _tagsToggle.Name);
        _tagsToggle.Click += (_, _) =>
        {
            if (CaptureGalleryMenuTarget() is null || !_gallery.HasSourceTags) return;
            _gallery.ToggleSourceTags();
            RenderGalleryActions(_model.Search.View);
        };
    }

    private ContextMenuBuilder? ComposeGalleryMenu()
    {
        if (CaptureGalleryMenuTarget() is not { } target) return null;
        _galleryMenuTarget = target;
        bool Current() => _galleryMenuTarget == target && CaptureGalleryMenuTarget() == target;
        string title = Texts.T("booru.toolbar.postActions");
        ContextMenuBuilder menu = new ContextMenuBuilder().Named(title);
        if (BooruPostLinks.TryCanonical(target.Row.Post, out string url))
            menu.Item("BooruGalleryOpenPost", Texts.T("booru.ui.post.open"),
                () => OpenActions.Start(() => OpenLinkAsync(url, target.Result), "booru.gallery.openPost"),
                availableWhen: Current, icon: "external-link",
                tooltip: Texts.T("booru.ui.post.openTip", url, BooruText.ProviderName(target.Row.Post.SourceId)));
        menu.Item("BooruGalleryOpenWindow", Texts.T("booru.gallery.openWindow"), () => OpenResultViewer(target.Result),
            availableWhen: Current, icon: "monitor");
        menu.Command("window.fullscreen", _gallery.ToggleFullscreen, availableWhen: Current, keyContext: "gallery");
        return menu;
    }

    private void RenderGalleryActions(BooruSearchView view)
    {
        GalleryMenuTarget? target = GalleryResult(view) ? CaptureGalleryMenuTarget() : null;
        if (_galleryMenuTarget is { } previous && previous != target)
        {
            _galleryMenuTarget = null;
            _galleryMenu.Close();
        }
        _gallerySplit.IsVisible = target is not null;
        _tagsToggle.IsVisible = target is not null && _gallery.HasSourceTags;
        _tagsToggle.IsChecked = _gallery.SourceTagsOpen;
        if (target is null) return;

        string title = Texts.T("booru.toolbar.postActions");
        AutomationProperties.SetName(_galleryMore, title);
        ToolTip.SetTip(_galleryMore, title);
        string tags = Texts.T(_gallery.SourceTagsOpen ? "booru.toolbar.hideTags" : "booru.toolbar.showTags");
        _tagsLabel.Text = Texts.T("booru.toolbar.tags");
        AutomationProperties.SetName(_tagsToggle, tags);
        ToolTip.SetTip(_tagsToggle, tags);
        AutomationProperties.SetHelpText(_tagsToggle, tags);

        string icon = target.Row.CanRetry ? "refresh-cw" : "download-cloud";
        if (_downloadIcon != icon)
        {
            _downloadIcon = icon;
            _downloadLabel.Icon = CommandBindings.ButtonIcon(icon, 16, byKey: true);
        }
        RenderDownloadLabel(target.Row, _compactResults);
    }

    private void RenderDownloadLabel(BooruResultRowView row, bool compact)
    {
        _downloadLabel.Text = compact
            ? Texts.T(row.CanRetry ? "action.retry" : "booru.toolbar.original")
            : row.CanRetry ? BooruText.RetryOriginal(row) : Texts.T("booru.ui.load");
    }
}
