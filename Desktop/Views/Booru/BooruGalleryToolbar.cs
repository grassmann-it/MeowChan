using System;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Booru;

internal sealed class BooruGalleryToolbar : Border
{
    private readonly Button _openPost;
    private readonly Button _openWindow;
    private readonly Button _close;
    private readonly Button _fullscreen;
    private readonly ItemStepper? _items;
    private readonly TextBlock _selectionLabel = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _selectionKey = new();
    private GalleryToolbarActionContent? _downloadContent;
    private GalleryToolbarActionContent? _openPostContent;
    private GalleryToolbarActionContent? _openWindowContent;
    private string _downloadLabel = string.Empty;
    private string _openPostLabel = string.Empty;
    private string _openWindowLabel = string.Empty;
    private WindowState _beforeFullscreen;
    private readonly bool _inline;
    private readonly string _shortcutContext;

    internal BooruGalleryToolbar(string prefix, bool popout = false, bool inline = false, Control? panelToggle = null)
    {
        _inline = inline;
        _shortcutContext = popout ? CommandCatalog.BooruViewer : CommandCatalog.BooruInlineGallery;
        Name = prefix + "Bar";
        Select = new() { Name = prefix + "Select", [!MinHeightProperty] = new DynamicResourceExtension(WorkspaceTokens.SizeControl) };
        Download = new() { Name = prefix + "Download", Classes = { "primary" } };
        _openPost = new() { Name = prefix + "OpenPost" };
        _openWindow = new() { Name = prefix + "OpenWindow", IsVisible = !popout };
        _close = new() { Name = prefix + "Close", IsVisible = popout };
        _fullscreen = new() { Name = prefix + "Fullscreen" };

        Border keycap = new() { Classes = { KeyCapText.CapClass }, Child = _selectionKey, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAccessibilityView(keycap, AccessibilityView.Raw);
        Select.Content = inline ? _selectionLabel : Group(_selectionLabel, keycap);
        Select.VerticalAlignment = VerticalAlignment.Center;
        if (popout) Select.HorizontalAlignment = HorizontalAlignment.Left;

        if (!inline)
        {
            _items = new ItemStepper(prefix + "ItemStepper", prefix + "Previous", prefix + "Next");
            _items.Step += delta => Move?.Invoke(delta);
            Download.Classes.Add("gallery-toolbar-action");
            StackPanel actions = Group(Download, _openPost, _openWindow, _fullscreen);
            if (panelToggle is not null) actions.Children.Add(panelToggle);
            Child = new GalleryToolbarPanel
            {
                WrapWhenNarrow = true,
                Children = { popout ? Group(_close) : Group(_close, Select), _items, actions }
            };
        }
        Select.Click += (_, _) => ToggleSelection?.Invoke();
        Download.Click += (_, _) => DownloadOriginal();
        _openPost.Click += (_, _) => OpenPost?.Invoke();
        _openWindow.Click += (_, _) => OpenWindow?.Invoke();
        _close.Click += (_, _) => Close?.Invoke();
        _fullscreen.Click += (_, _) => ToggleFullscreen();
        ToolTip.SetShowOnDisabled(Download, true);
        // The two quiet navigation actions carry their label while the bar has room, like Download (Tom 05.12.2026,
        // ux-fable-details-actions): the panel fits the labels; the full action name stays in tooltip and accessible name.
        foreach (Button action in new[] { _openPost, _openWindow })
        {
            action.Classes.Add("subtle");
            action.Classes.Add("command-icon");
            action.Classes.Add("gallery-toolbar-action");
        }
        _openPost.AttachedToVisualTree += (_, _) =>
        {
            if (_openPostContent is not null) return;
            _openPostContent = new GalleryToolbarActionContent(CommandBindings.NamedIcon("external-link"), _openPostLabel);
            _openPost.Content = _openPostContent;
        };
        _openWindow.AttachedToVisualTree += (_, _) =>
        {
            if (_openWindowContent is not null) return;
            _openWindowContent = new GalleryToolbarActionContent(CommandBindings.NamedIcon("monitor"), _openWindowLabel);
            _openWindow.Content = _openWindowContent;
        };
        if (!inline) Download.AttachedToVisualTree += (_, _) =>
        {
            if (_downloadContent is not null) return;
            _downloadContent = new GalleryToolbarActionContent(CommandBindings.NamedIcon(IconButtons.KeyOf(Download) ?? "download-cloud"), _downloadLabel);
            Download.Content = _downloadContent;
        };
    }

    internal ItemStepper? Items => _items;
    internal Button Download { get; }
    internal CheckBox Select { get; }
    internal Action<int>? Move { get; set; }
    internal Func<int, bool>? ShowBoundary { get; set; }
    internal Action<bool>? MoveToBoundary { get; set; }
    internal Action? ToggleSelection { get; set; }
    internal Action? Load { get; set; }
    internal Action? OpenPost { get; set; }
    internal Action? OpenWindow { get; set; }
    internal Action? Close { get; set; }

    private static StackPanel Group(params Control[] controls)
    {
        StackPanel group = new() { Orientation = Orientation.Horizontal, Spacing = WorkspaceTokens.Space(4), VerticalAlignment = VerticalAlignment.Center };
        group.Children.AddRange(controls);
        return group;
    }

    internal void Present(BooruResultRowView row, int index, int count, bool selected, bool directPost = false)
    {
        PresentCommand(_fullscreen, "window.fullscreen");
        PresentCommand(_close, "gallery.close");
        if (_items is { } items)
        {
            items.IsVisible = !directPost;
            int maximum = Math.Max(Config.BooruSearchPostsPerPageMaximum, count);
            items.Reserve($"{maximum}/{maximum}");
            items.Present(index + 1, count, Texts.T("detail.postImage", index + 1, count), selected);
            NavStepper.PresentArrow(items.Previous, index > 0, "gallery.previous", _shortcutContext,
                index == 0 ? CommandCatalog.Label("gallery.first") : null);
            NavStepper.PresentArrow(items.Next, index < count - 1, "gallery.next", _shortcutContext,
                index == count - 1 ? CommandCatalog.Label("gallery.last") : null);
        }

        string title = Texts.T("booru.ui.post.title", row.Post.PostId);
        string selectionLabel = Texts.T("media.tile.selected");
        string? selectionKey = CommandCatalog.ShortcutTooltipDisplay(CommandCatalog.BooruSelectResult, _shortcutContext)
            ?.Replace("␣", Texts.T("key.space"), StringComparison.Ordinal);
        string selectionKeys = selectionKey is null ? Texts.T("key.enter") : selectionKey + " / " + Texts.T("key.enter");
        _selectionLabel.Text = selectionLabel;
        _selectionKey.Text = selectionKey;
        if (_selectionKey.Parent is Border keycap) keycap.IsVisible = selectionKey is not null;
        Select.IsChecked = selected;
        ToolTip.SetTip(Select, selectionLabel + " · " + selectionKeys);
        AutomationProperties.SetName(Select, selectionLabel + ": " + title);
        AutomationProperties.SetAcceleratorKey(Select, selectionKey ?? string.Empty);
        AutomationProperties.SetHelpText(Select, selectionKeys);

        _downloadLabel = row.CanRetry ? BooruText.RetryOriginal(row) : Texts.T("booru.ui.load");
        string downloadIcon = row.CanRetry ? "refresh-cw" : "download-cloud";
        bool iconChanged = downloadIcon != IconButtons.KeyOf(Download);
        IconButtons.Record(Download, downloadIcon);
        if (_downloadContent is { } content)
        {
            content.Text = _downloadLabel;
            if (iconChanged) content.Icon = CommandBindings.NamedIcon(downloadIcon);
        }
        else if (!_inline) Download.Content = _downloadLabel;
        Download.IsEnabled = row.CanLoad || row.CanRetry;
        string action = row.CanRetry ? _downloadLabel + ": " + title : Texts.T("booru.ui.loadFor", row.Post.PostId);
        string? reason = BooruText.LocalLoad(row) ?? BooruText.Original(row.Post.OriginalAccess, row.Post.IsDeleted || row.Post.IsBanned, row.Post.SourceId);
        string? shortcut = CommandCatalog.ShortcutTooltipDisplay("media.export-original", _shortcutContext);
        string tip = (shortcut is null ? action : action + " · " + shortcut) + Environment.NewLine + reason;
        ToolTip.SetTip(Download, tip);
        AutomationProperties.SetName(Download, action);
        AutomationProperties.SetHelpText(Download, tip);

        // Icon and label while the bar has room (GalleryToolbarPanel, like Download); the full action name stays in
        // tooltip and accessible name, so the icon alone keeps naming the action when the label does not fit.
        _openPostLabel = Texts.T("booru.ui.post.open");
        _openPost.IsVisible = BooruPostLinks.TryCanonical(row.Post, out string url);
        IconButtons.Record(_openPost, "external-link");
        if (_openPostContent is { } postContent) postContent.Text = _openPostLabel;
        else _openPost.Content = _openPostLabel;
        AutomationProperties.SetName(_openPost, Texts.T("booru.ui.post.openFor", row.Post.PostId));
        string? openPostTip = _openPost.IsVisible ? Texts.T("booru.ui.post.openTip", url, BooruText.ProviderName(row.Post.SourceId)) : null;
        ToolTip.SetTip(_openPost, openPostTip);
        AutomationProperties.SetHelpText(_openPost, openPostTip ?? string.Empty);
        _openWindowLabel = Texts.T("booru.gallery.openWindow");
        IconButtons.Record(_openWindow, "monitor");
        if (_openWindowContent is { } windowContent) windowContent.Text = _openWindowLabel;
        else _openWindow.Content = _openWindowLabel;
        AutomationProperties.SetName(_openWindow, _openWindowLabel);
        ToolTip.SetTip(_openWindow, _openWindowLabel);
    }

    private void PresentCommand(Button button, string id)
    {
        IconButtons.Apply(button, CommandCatalog.Get(id).Icon, CommandCatalog.Label(id));
        string? shortcut = CommandCatalog.ShortcutTooltipDisplay(id, _shortcutContext);
        if (id == "gallery.close")
            shortcut = shortcut is null ? Texts.T("key.escape") : Texts.T("key.escape") + " / " + shortcut;
        string tip = shortcut is null ? CommandCatalog.Label(id) : CommandCatalog.Label(id) + " · " + shortcut;
        ToolTip.SetTip(button, tip);
        AutomationProperties.SetHelpText(button, shortcut is null ? string.Empty : tip);
        AutomationProperties.SetAcceleratorKey(button, shortcut ?? string.Empty);
    }

    private void DownloadOriginal()
    {
        if (Download.IsEnabled) Load?.Invoke();
    }

    internal void ToggleFullscreen()
    {
        TopLevel? top = TopLevel.GetTopLevel(_inline ? Download : this);
        if (top is MainWindow shell) shell.ToggleFullscreen();
        else if (top is Window window)
        {
            if (window.WindowState == WindowState.FullScreen) window.WindowState = _beforeFullscreen;
            else
            {
                _beforeFullscreen = window.WindowState;
                window.WindowState = WindowState.FullScreen;
            }
        }
    }

    internal static bool ChildOwnsKeys(KeyEventArgs e) => e.Source is Visual source
        && source.GetSelfAndVisualAncestors().Any(visual => visual is BooruGalleryTags or SelectableTextBlock
            || PointerFocusReclaim.IsTextInput(visual));

    internal void RouteKey(KeyEventArgs e, Control stage, BooruPreviewPresentation presentation)
    {
        if (e.Handled || ShortcutService.IsCapturing) return;

        using var context = EffectiveShortcutBindings.EnterKeyContext(_shortcutContext);
        EffectiveShortcutBindings bindings = ShortcutService.Current;
        bool plain = e.KeyModifiers == KeyModifiers.None;
        bool picture = ReferenceEquals(e.Source, presentation) || IsPictureActivation(e, stage);
        // Window actions also work from the tag list and selectable caption.
        if (plain && e.Key == Key.Escape && TopLevel.GetTopLevel(stage) is Window { WindowState: WindowState.FullScreen })
            ToggleFullscreen();
        else if (plain && e.Key == Key.Escape || bindings.Matches(e, "gallery.close")) Close?.Invoke();
        else if (CommandBindings.Matches(e, "window.fullscreen")) ToggleFullscreen();
        else if (ChildOwnsKeys(e)) return;
        else if (picture && presentation.TryRevealKeyDown(e)) return;
        else if (picture && bindings.Matches(e, CommandCatalog.BooruSelectResult)) ToggleSelection?.Invoke();
        else if (stage is GalleryViewer viewer && viewer.TryPanManually(e))
        {
            e.Handled = true;
            return;
        }
        else if (bindings.Matches(e, "gallery.previous")) Browse(-1);
        else if (bindings.Matches(e, "gallery.next")) Browse(1);
        else if (bindings.Matches(e, "gallery.first")) { MoveToBoundary?.Invoke(false); stage.Focus(NavigationMethod.Directional); }
        else if (bindings.Matches(e, "gallery.last")) { MoveToBoundary?.Invoke(true); stage.Focus(NavigationMethod.Directional); }
        else if (CommandBindings.Matches(e, "media.export-original")) DownloadOriginal();
        else if (plain && e.Key is Key.Up or Key.Down) Browse(e.Key == Key.Up ? -1 : 1);
        else if (_inline && picture && plain && e.Key is Key.PageUp or Key.PageDown) Browse(e.Key == Key.PageUp ? -1 : 1);
        else if (plain && e.Key is Key.Home or Key.End)
        {
            MoveToBoundary?.Invoke(e.Key == Key.End);
            stage.Focus(NavigationMethod.Directional);
        }
        else if (picture && plain && e.Key == Key.Enter) ToggleSelection?.Invoke();
        else return;
        e.Handled = true;

        void Browse(int delta)
        {
            if (ShowBoundary?.Invoke(delta) == true) return;
            Move?.Invoke(delta);
            if (!stage.IsKeyboardFocusWithin) stage.Focus(NavigationMethod.Directional);
        }
    }

    private static bool IsPictureActivation(KeyEventArgs e, Control stage) =>
        e.Source is Window window && GalleryViewer.IsUnfocusedWindowKey(e, window, window.FocusManager?.GetFocusedElement())
        || e.Source is Visual origin && origin.GetSelfAndVisualAncestors().Contains(stage)
            && !ItemActivation.IsOwnedByInteractivePart(origin, stage);
}
