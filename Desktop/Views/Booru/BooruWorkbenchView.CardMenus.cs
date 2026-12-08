using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Gallery;

namespace MeowChan.Desktop.Booru;

internal sealed partial class BooruWorkbenchView
{
    internal const string MenuLoad = "booru.menu.load";
    internal const string MenuShowInMedia = "booru.menu.show-in-media";
    internal const string MenuFindSimilar = PhotoSimilarityMenu.CommandId;
    internal const string MenuOpenPost = "booru.media.openPost";
    internal const string MenuCopyLink = "booru.media.copyPost";
    internal const string MenuCopyAttribution = "booru.menu.copy-attribution";
    internal const string MenuCheck = "booru.menu.check";
    internal const string MenuPause = "booru.menu.pause";
    internal const string MenuResume = "booru.menu.resume";
    internal const string MenuRestart = "booru.menu.restart";
    internal const string MenuRemove = "booru.menu.remove";
    // The menu of a source-tag chip (the "copy name" entry is the catalog command tags.copy-name).
    internal const string MenuTagAdd = "booru.menu.tag-add";
    internal const string MenuTagExclude = "booru.menu.tag-exclude";

    // The icons of entries that are no catalog commands: the same masks as the command or the button that does the same thing. They live in a
    // nested class: the view's own string constants are its selectors, each with a compile-time alias on BooruWorkbenchWindow.
    private static class CardMenuIcons
    {
        internal const string Load = "download-cloud", Cancel = "x", Retry = "refresh-cw", Pause = "pause", Resume = "play", Restart = "rotate-ccw";
    }

    /// <summary>Gives a card its context menu; <paramref name="compose"/> is called at every opening, so the entries are current. <paramref name="fallbackFocus"/>
    /// takes the focus when an entry rebuilt the cards (the hit's own card again).</summary>
    private static void AttachCardMenu(Border card, Func<ContextMenuBuilder?> compose, Action? fallbackFocus = null, Button? trigger = null)
    {
        if (trigger is not null)
        {
            PopupToggle.Prepare(trigger);
            trigger.Focusable = true;
            ContextMenuHost Install() => ContextMenuHost.Install(card, compose, fallbackFocus, toggle: true, toggleAnchor: trigger);
            ContextMenuHost menu = Install();
            card.AttachedToVisualTree += (_, _) => menu = Install();
            trigger.Click += (_, _) => menu.Activate();
            return;
        }

        ContextMenuHost.Install(card, compose, fallbackFocus);
        card.AttachedToVisualTree += (_, _) => ContextMenuHost.Install(card, compose, fallbackFocus);
    }

    private ContextMenuBuilder? ComposeResultMenu(ResultActions result, Func<bool> current)
    {
        if (!result.IsCurrent() || result.CurrentRow() is not { } row) return null;
        bool IsTargetCurrent() => result.IsCurrent() && current();
        ContextMenuBuilder menu = new ContextMenuBuilder().Named(Texts.T("booru.ui.post.title", result.PostId));
        ResultCommand[] commands = result.Commands(row).ToArray();
        foreach (ResultCommand command in commands.Where(command => command.Action is ResultAction.Load or ResultAction.Cancel or ResultAction.Retry))
        {
            string id = command.Action == ResultAction.Cancel && row.CanRetry ? "booru.menu.cancel-original" : MenuLoad;
            AddResultItem(menu, result, command, id, IsTargetCurrent);
        }
        if (commands.Any(command => command.Action == ResultAction.ShowInMedia))
            menu.Command("thread.show-in-media", () => { if (IsTargetCurrent()) result.Run(ResultAction.ShowInMedia); }, entryId: MenuShowInMedia,
                label: Texts.T("booru.ui.result.showInMedia"), showShortcut: false, availableWhen: () => IsTargetCurrent() && result.CanRun(ResultAction.ShowInMedia));
        if (result.HasFindSimilarHost)
        {
            (bool similarAvailable, string? similarReason) = result.EvaluateFindSimilar(row);
            menu.Command(PhotoSimilarityMenu.CommandId, () => { if (IsTargetCurrent()) result.Run(ResultAction.FindSimilar); },
                available: similarAvailable, reason: similarReason, keyContext: "booru",
                availableWhen: () => IsTargetCurrent() && result.CanRun(ResultAction.FindSimilar));
        }
        menu.Section();
        if (result.AttributionText(row) is not null)
            menu.Item(MenuCopyAttribution, Texts.T("booru.ui.attribution.copy"),
                () => { if (IsTargetCurrent()) result.CopyAttribution(); },
                availableWhen: IsTargetCurrent, icon: CommandCatalog.Get("post.copy-link").Icon);
        MediaSourceMenu.AddTo(menu.Section(), result.SourceMenuData(row.Post), IsTargetCurrent,
            result.CopyTagTextAsync, result.OpenImageSearchAsync);
        return menu;
    }

    private bool CanOpenResultMedia(ResultActions result) => result.CurrentRow() is { } row
        && !row.Post.IsDeleted && !row.Post.IsBanned && PreviewTreatment(row.Post) != BooruPreviewTreatment.Hide;

    private ContextMenu BuildResultMediaMenu(ResultActions result, Func<bool> ownsTarget, Func<bool> openGallery,
        bool otherSources = false, Action<ContextMenuBuilder>? extendMenu = null)
    {
        bool Current() => ownsTarget() && result.IsCurrent();
        Dictionary<MediaMenuAction, Func<Task>> handlers = new()
        {
            [MediaMenuAction.Open] = MediaSurfaceMenu.Action(() => openGallery())
        };
        if (result.CanRun(ResultAction.Open))
            handlers[MediaMenuAction.OpenProviderPost] = MediaSurfaceMenu.Action(() => result.Run(ResultAction.Open));
        if (result.CanRun(ResultAction.Copy))
            handlers[MediaMenuAction.CopyProviderPost] = MediaSurfaceMenu.Action(() => result.Run(ResultAction.Copy));
        IReadOnlyList<Control>? extra = null;
        if (ComposeResultMenu(result, Current) is { } menu)
        {
            if (otherSources) AddOtherSourceMenu(menu, result, Current);
            extendMenu?.Invoke(menu);
            extra = menu.ComposeItems();
        }
        var post = result.Target.Post.Identity;
        MediaMenuTarget target = new(BooruMediaIdentity.Thread(post), null, null, post.PostId, null, null, null, null);
        ContextMenu built = MediaSurfaceMenu.Build(MediaMenuSurface.Booru, target, Current, handlers,
            extraItems: extra, hasProviderPost: true);
        Avalonia.Automation.AutomationProperties.SetName(built, Texts.T("booru.ui.post.title", result.PostId));
        return built;
    }

    private static void AddResultItem(ContextMenuBuilder menu, ResultActions result, ResultCommand command, string id, Func<bool>? current = null) =>
        menu.Item(id, command.Label, () => { if (current?.Invoke() != false) result.Run(command.Action); }, reason: command.Reason,
            availableWhen: () => current?.Invoke() != false && result.IsCurrent() && result.CanRun(command.Action), icon: command.Icon);

    private ContextMenuBuilder? ComposeWatcherMenu(Border card, string watcherId, string name, Func<bool> current)
    {
        if (_closed) return null;
        ContextMenuBuilder menu = new ContextMenuBuilder().Named(name);
        AddButtonItem(menu, ButtonOf(card, CheckPrefix + watcherId), MenuCheck, CommandCatalog.Get("watch.check").Icon, current);
        if (ButtonOf(card, ResumePrefix + watcherId) is { } resume) AddButtonItem(menu, resume, MenuResume, CardMenuIcons.Resume, current);
        else AddButtonItem(menu, ButtonOf(card, PausePrefix + watcherId), MenuPause, CardMenuIcons.Pause, current);
        AddButtonItem(menu, ButtonOf(card, RestartPrefix + watcherId), MenuRestart, CardMenuIcons.Restart, current);
        menu.Section();
        AddButtonItem(menu, ButtonOf(card, WatcherAccountPrefix + watcherId), "booru.accounts.title", "settings", current);
        AddShowInMedia(menu, ButtonOf(card, WatcherShowInMediaPrefix + watcherId), current);
        AddLinkItems(menu, ButtonOf(card, WatcherOpenPrefix + watcherId), ButtonOf(card, WatcherCopyPrefix + watcherId), current);
        // Ending a watch asks inline and leaves the associated files in place.
        menu.Section();
        AddButtonItem(menu, ButtonOf(card, RemovePrefix + watcherId), MenuRemove, CommandCatalog.Get("watch.remove").Icon, current);
        return menu;
    }

    private static Button? ButtonOf(Control card, string name) =>
        card.GetVisualDescendants().OfType<Button>().FirstOrDefault(button => button.Name == name);

    // The entry for a button the card shows; nothing for a button it does not have (a watcher that cannot restart, a post without a saved copy).
    private static void AddButtonItem(ContextMenuBuilder menu, Button? button, string id, string icon, Func<bool> current)
    {
        if (button == null) return;
        bool CanRun() => current() && button.IsEffectivelyEnabled;
        menu.Item(id, button.Content as string ?? AutomationName(button), () => Press(button),
            reason: CanRun() ? null : ReasonOf(button), availableWhen: CanRun, icon: icon);
    }

    // "Show in Media" is the catalog command's label and icon; the key of the command acts on another page, so none is shown.
    private static void AddShowInMedia(ContextMenuBuilder menu, Button? button, Func<bool> current)
    {
        if (button == null) return;
        menu.Command("thread.show-in-media", () => Press(button), reason: button.IsEffectivelyEnabled ? null : ReasonOf(button),
            entryId: MenuShowInMedia, showShortcut: false, availableWhen: () => current() && button.IsEffectivelyEnabled);
    }

    // The words and icons of the media menu's provider post entries.
    private static void AddLinkItems(ContextMenuBuilder menu, Button? open, Button? copy, Func<bool> current)
    {
        if (open != null)
            menu.Item(MenuOpenPost, Texts.T("booru.media.openPost"), () => Press(open), reason: open.IsEffectivelyEnabled ? null : ReasonOf(open),
                availableWhen: () => current() && open.IsEffectivelyEnabled, icon: CommandCatalog.Get("post.open-source").Icon);
        if (copy != null)
            menu.Item(MenuCopyLink, Texts.T("booru.media.copyPost"), () => Press(copy), reason: copy.IsEffectivelyEnabled ? null : ReasonOf(copy),
                availableWhen: () => current() && copy.IsEffectivelyEnabled, icon: CommandCatalog.Get("post.copy-link").Icon);
    }

    private static string AutomationName(Button button) => Avalonia.Automation.AutomationProperties.GetName(button) ?? button.Name ?? string.Empty;

    // A disabled button says why in its tooltip; the entry says the same.
    private static string? ReasonOf(Button button) => ToolTip.GetTip(button) as string;

    private static void Press(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
}
