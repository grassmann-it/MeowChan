using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Desktop.WorkViews;
using MeowChan.Gallery;

namespace MeowChan.Desktop.Controls;

internal enum InspectorPreviewAction { Reader, Gallery, Queue, CopyLink, ShowFile, OpenExternal }

internal static class InspectorPreviewActions
{
    private static (string Command, string Text) Describe(InspectorPreviewAction action) => action switch
    {
        InspectorPreviewAction.Reader => ("thread.read", "detail.openRecentPost"),
        InspectorPreviewAction.Gallery => ("gallery.open", "media.selection.openGallery"),
        InspectorPreviewAction.Queue => ("media.queue.add", "media.selection.queue"),
        InspectorPreviewAction.CopyLink => ("post.copy-link", "reader.thread.copyLink"),
        InspectorPreviewAction.ShowFile => ("media.show-in-folder", "command.media.show-in-folder"),
        InspectorPreviewAction.OpenExternal => ("media.open-external", "command.media.open-external"),
        _ => throw new ArgumentOutOfRangeException(nameof(action))
    };

    internal static Button Button(string name, InspectorPreviewAction action, Action invoke) =>
        Button(name, action, _ => invoke(), toolbar: false);

    internal static Button Button(string name, InspectorPreviewAction action, Action<Button> invoke, bool toolbar)
    {
        string icon = CommandCatalog.Get(Describe(action).Command).Icon;
        Control glyph = CommandBindings.NamedIcon(icon);
        IconLabel content = toolbar
            ? new IconLabel(glyph, new TextBlock { Name = name + ":Label", Classes = { "panel-action-label" } }) { IsHitTestVisible = false }
            : new GalleryToolbarActionContent(glyph, string.Empty);
        content.Label.Classes.Add("compact-action-label");
        Button button = new() { Name = name, Classes = { "panel-action" }, Content = content };
        if (toolbar) AutomationProperties.SetAutomationId(button, name);
        IconButtons.Record(button, icon);
        Localize(button, action);
        button.Click += (_, e) =>
        {
            e.Handled = true;
            invoke(button);
        };
        return button;
    }

    internal static void Localize(Button button, InspectorPreviewAction action, string? unavailable = null, string? shortText = null)
    {
        string label = Texts.T(Describe(action).Text);
        ((IconLabel)button.Content!).Text = shortText ?? label;
        AutomationProperties.SetName(button, label);
        ToolTip.SetShowOnDisabled(button, true);
        ToolTip.SetTip(button, unavailable ?? label);
        AutomationProperties.SetHelpText(button, unavailable ?? label);
    }

    internal static InspectorPreviewAction? SingleSecondary(bool canCopy, bool hasFile) =>
        canCopy == hasFile ? null : canCopy ? InspectorPreviewAction.CopyLink : InspectorPreviewAction.ShowFile;

    internal static void PresentSecondary(Button button, InspectorPreviewAction? single)
    {
        if (single is { } action)
        {
            var (command, text) = Describe(action);
            WorkViewMoreSurface.ApplyActionIcon(button, CommandCatalog.Get(command).Icon, Texts.T(text));
            AutomationProperties.SetItemStatus(button, string.Empty);
        }
        else WorkViewMoreSurface.ApplyActionIcon(button, "more-horizontal", Texts.T("detail.moreActions"));
    }

    internal static ContextMenu MediaMenu(GalleryEntry entry, Control origin, Func<bool> current,
        Action openGallery, Action<InspectorPreviewAction>? invoke = null, bool canCopy = false,
        Func<MediaMenuAction, bool>? exclude = null, Func<Task>? toggleFavorite = null,
        MediaMenuFavorite favorite = MediaMenuFavorite.Unknown, string? favoriteBlocked = null)
    {
        Dictionary<MediaMenuAction, Func<Task>> handlers = new() { [MediaMenuAction.Open] = MediaSurfaceMenu.Action(openGallery) };
        List<Control>? extra = null;
        MediaSurfaceMenu.AddFileName(handlers, origin, entry);
        if (invoke != null)
        {
            handlers[MediaMenuAction.ShowInFolder] = MediaSurfaceMenu.Action(() => invoke(InspectorPreviewAction.ShowFile));
            if (TagQueueActions.BlockedReason(entry) == null)
                handlers[MediaMenuAction.Queue] = MediaSurfaceMenu.Action(() => invoke(InspectorPreviewAction.Queue));
            if (entry.Post != null)
                handlers[MediaMenuAction.ShowInThread] = MediaSurfaceMenu.Action(() => invoke(InspectorPreviewAction.Reader));
            if (canCopy)
            {
                MenuItem copy = CommandBindings.CreateMenuItem("post.copy-link",
                    () => { if (current()) invoke(InspectorPreviewAction.CopyLink); }, current);
                copy.Tag = "post.copy-link";
                AutomationProperties.SetAutomationId(copy, "post.copy-link");
                extra = [copy];
            }
        }
        if (toggleFavorite != null && invoke != null)
            handlers[MediaMenuAction.OpenExternal] = MediaSurfaceMenu.Action(() => invoke(InspectorPreviewAction.OpenExternal));
        if (toggleFavorite != null) handlers[MediaMenuAction.Favorite] = toggleFavorite;
        return MediaSurfaceMenu.Build(MediaMenuSurface.Inspector, MediaMenuTarget.Of(entry),
            current, handlers, hasPost: entry.Post != null, extraItems: extra, exclude: exclude,
            configure: toggleFavorite != null ? facts => facts with
            {
                FavoriteWired = true, Favorite = favorite, FavoriteBlocked = favoriteBlocked, QueueBlocked = TagQueueActions.BlockedReason(entry)
            } : null);
    }

    internal static ContextMenuBuilder Menu(bool primary, bool hasPost, bool canCopy, GalleryEntry? entry,
        Action<InspectorPreviewAction> invoke, Func<bool> current)
    {
        ContextMenuBuilder menu = new ContextMenuBuilder().Named(Texts.T("detail.moreActions"));
        void Add(InspectorPreviewAction action, string? reason = null)
        {
            var (command, text) = Describe(action);
            menu.Command(command, () => { if (current()) invoke(action); }, available: reason == null,
                reason: reason, label: Texts.T(text), showShortcut: false, availableWhen: () => reason == null && current());
        }

        if (primary)
        {
            if (hasPost) Add(InspectorPreviewAction.Reader);
            if (entry != null)
            {
                Add(InspectorPreviewAction.Gallery);
                Add(InspectorPreviewAction.Queue, TagQueueActions.BlockedReason(entry));
            }
            menu.Section();
        }
        if (canCopy) Add(InspectorPreviewAction.CopyLink);
        if (entry != null) Add(InspectorPreviewAction.ShowFile);
        return menu;
    }
}
