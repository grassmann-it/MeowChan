using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Controls;

namespace MeowChan.Desktop.MediaActions;

/// <summary>
/// Turns a composed media menu into the Avalonia menu every surface shows. The surface only supplies what each action
/// does (frozen to the target) and its own context-specific items; the common section is built here, in one place.
/// </summary>
internal static class MediaMenuBuilder
{
    /// <param name="session">The frozen target and its guard; every command refuses once it is no longer current.</param>
    /// <param name="model">The composed common actions.</param>
    /// <param name="handlers">What each available action does; always for the frozen target, never for "the selection".</param>
    /// <param name="run">Runs a handler with the surface's own error reporting.</param>
    /// <param name="contextItems">Context-specific items, shown after a separator below the common section.</param>
    /// <param name="explain">Shows the summary of unavailable actions; null keeps the summary item out of the menu.</param>
    /// <param name="leadingItems">A group on top of the common section (the playback group of a video in the reader), followed by a separator.</param>
    internal static ContextMenu Build(MediaMenuSession session, MediaMenuModel model,
        IReadOnlyDictionary<MediaMenuAction, Func<Task>> handlers, Func<Func<Task>, Task> run,
        IReadOnlyList<Control>? contextItems = null, Action<string>? explain = null, IReadOnlyList<Control>? leadingItems = null,
        Func<string?>? openExternalReason = null, IReadOnlyList<Control>? sourceItems = null, bool keyboard = false, ContextMenu? existingMenu = null,
        Func<string?>? postSourceReason = null, Func<string?>? localFileReason = null, MediaMenuVariant variant = MediaMenuVariant.Standard)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(handlers);
        ArgumentNullException.ThrowIfNull(run);
        List<Control> items = new();
        if (leadingItems != null) items.AddRange(leadingItems);
        foreach (MediaMenuItemModel entry in model.Items.Where(item => !item.Omitted))
        {
            Func<string?>? liveReason = entry.Action switch
            {
                MediaMenuAction.OpenExternal => openExternalReason,
                MediaMenuAction.OpenProviderPost or MediaMenuAction.CopyProviderPost => postSourceReason,
                MediaMenuAction.ShowInThread => null,
                _ => localFileReason
            };
            items.Add(Item(session, entry, handlers, run, liveReason));
        }
        if (sourceItems != null) items.AddRange(sourceItems);
        if (contextItems != null) items.AddRange(contextItems);
        string[] unavailable = model.Items.Where(item => !item.Omitted && !item.Available && item.Reason != null)
            .Select(item => item.Label + ": " + item.Reason).ToArray();
        if (unavailable.Length > 0 && explain != null)
        {
            string explanation = string.Join(Environment.NewLine, unavailable);
            MenuItem info = new() { Header = Texts.T("archive.command.unavailable"), Icon = CommandBindings.Icon("thread.details"), Tag = "media.menu.unavailable" };
            AutomationProperties.SetAutomationId(info, "media.menu.unavailable");
            AutomationProperties.SetName(info, info.Header.ToString());
            AutomationProperties.SetHelpText(info, explanation);
            ToolTip.SetTip(info, explanation);
            info.Click += (_, _) => { if (session.IsCurrent) explain(explanation); };
            items.Add(info);
        }
        ContextMenu menu = existingMenu ?? (keyboard ? new(new KeyboardMenuInteraction()) : new());
        menu.Classes.Add("media-action-menu");
        IReadOnlyList<Control> layout = MediaMenuLayout.Arrange(items, model.Surface, variant);
        foreach (MenuItem item in layout.OfType<MenuItem>()) PrepareRow(item);
        if (existingMenu == null)
        {
            menu.ItemsSource = layout;
            MediaSourceMenu.ResolveOnOpen(menu);
        }
        else RefreshCommands(menu, layout);
        session.Invalidated += () =>
        {
            foreach (MenuItem item in MenuItems(menu)) item.IsEnabled = false;
            menu.Close();
        };
        return menu;
    }

    // A manifest arriving while the popup is open updates the original rows in place. In
    // particular, it cannot change the path to a row or reset the keyboard selection.
    private static void RefreshCommands(ContextMenu menu, IReadOnlyList<Control> layout)
    {
        var resolved = layout.OfType<MenuItem>().SelectMany(row => MenuItems(row).Prepend(row))
            .Where(row => row.ItemCount == 0 && row.Command != null && row.Tag is string)
            .ToLookup(row => (string)row.Tag!, StringComparer.Ordinal);
        foreach (MenuItem row in MenuItems(menu))
        {
            if (row.ItemCount != 0 || row.Command == null || row.Tag is not string id
                || resolved[id].FirstOrDefault() is not { } replacement) continue;
            // Keep the source commands that own their own asynchronous lookup.
            if (MediaSourceMenu.HasResolver(row)) continue;
            row.Command = replacement.Command;
            row.IsEnabled = replacement.IsEnabled;
            row.Header = replacement.Header;
            object? icon = replacement.Icon;
            replacement.Icon = null;
            row.Icon = icon;
            ToolTip.SetTip(row, ToolTip.GetTip(replacement));
            ToolTip.SetShowOnDisabled(row, ToolTip.GetShowOnDisabled(replacement));
            AutomationProperties.SetName(row, AutomationProperties.GetName(replacement));
            AutomationProperties.SetHelpText(row, AutomationProperties.GetHelpText(replacement));
        }
    }

    internal static IEnumerable<MenuItem> MenuItems(ItemsControl owner, Func<MenuItem, bool>? enter = null)
    {
        foreach (MenuItem item in owner.Items.OfType<MenuItem>())
        {
            yield return item;
            if (enter?.Invoke(item) != false)
                foreach (MenuItem child in MenuItems(item, enter)) yield return child;
        }
    }

    internal static void PrepareRow(MenuItem item)
    {
        if (item.Tag == null && item.Classes.Contains("menu-group-label")) return;
        if (!item.Classes.Contains("menu-group-label"))
            item.Icon ??= CommandBindings.NamedIcon(item.Tag is "media.menu.note" ? "info" : "more-horizontal");
        if (item.Tag is string id && string.IsNullOrEmpty(AutomationProperties.GetAutomationId(item)))
            AutomationProperties.SetAutomationId(item, id);
        if (string.IsNullOrEmpty(AutomationProperties.GetName(item)) && item.Header is string label)
            AutomationProperties.SetName(item, label);
        if (item.Tag is CommandCatalog.MoveMediaToTrash or "media.trash.delete-permanently") item.Classes.Add("danger");
        // Source and digest lookups can add children after the menu has opened.
        MenuLayout.SetIsSubmenuManaged(item, true);
        foreach (MenuItem child in item.Items.OfType<MenuItem>()) PrepareRow(child);
    }

    private sealed class KeyboardMenuInteraction() : DefaultMenuInteractionHandler(isContextMenu: true)
    {
        private bool _keyboard = true;

        protected override void KeyDown(object? sender, KeyEventArgs e)
        {
            _keyboard = true;
            base.KeyDown(sender, e);
        }

        // Layout can move a row under a stationary pointer while source metadata loads.
        // Avalonia's hover selection also moves focus, so wait for actual pointer motion.
        protected override void PointerEntered(object? sender, RoutedEventArgs e)
        {
            if (!_keyboard) base.PointerEntered(sender, e);
        }

        protected override void PointerExited(object? sender, RoutedEventArgs e)
        {
            if (!_keyboard) base.PointerExited(sender, e);
        }

        protected override void PointerMoved(object? sender, PointerEventArgs e)
        {
            if (_keyboard)
            {
                _keyboard = false;
                base.PointerEntered(sender, e);
            }
            base.PointerMoved(sender, e);
        }
    }

    private static MenuItem Item(MediaMenuSession session, MediaMenuItemModel entry,
        IReadOnlyDictionary<MediaMenuAction, Func<Task>> handlers, Func<Func<Task>, Task> run, Func<string?>? liveBlockedReason)
    {
        bool executable = entry.Available && handlers.ContainsKey(entry.Action);
        // An action the composition made available without a handler is shown disabled; the guard tests hear of it (MediaMenuHandlers.NoOp).
        if (entry.Available && !executable) MediaMenuHandlers.NoOp?.Invoke(session.Surface, entry.Action);
        void Execute()
        {
            if (!CanExecute() || !handlers.TryGetValue(entry.Action, out Func<Task>? handler)) return;
            _ = run(handler);
        }
        bool CanExecute() => executable && session.IsCurrent && liveBlockedReason?.Invoke() == null;
        MenuItem item;
        string? command = entry.CommandId;
        if (command == null && liveBlockedReason != null)
            command = entry.Action == MediaMenuAction.CopyProviderPost ? "post.copy-link" : "post.open-source";
        if (command != null)
            item = CommandBindings.CreateMenuItem(command, Execute, CanExecute,
                () => executable ? liveBlockedReason?.Invoke() : entry.Reason ?? MediaMenuReasons.Unavailable,
                () => entry.Label, entry.CommandId != null && entry.ShowShortcut,
                keyContext: entry.Action == MediaMenuAction.Favorite
                    && session.Surface is MediaMenuSurface.Gallery or MediaMenuSurface.NativeVideoOverlay or MediaMenuSurface.GalleryFilmstrip
                    ? "gallery" : null,
                state: entry.Action == MediaMenuAction.Favorite ? () => entry.Checked == true ? "marked" : "unmarked" : null);
        else
        {
            item = new MenuItem { Header = CommandBindings.LiteralMenuHeader(entry.Label), Command = new DelegateCommand(Execute, CanExecute), IsEnabled = CanExecute() };
            if (entry.Icon != null) item.Icon = CommandBindings.IconFromKey(entry.Icon);
            if (entry.Action == MediaMenuAction.Favorite)
                item.Icon = CommandBindings.IconFromKey(entry.Checked == true ? WorkspaceIcons.HeartFilled : WorkspaceIcons.Heart);
            AutomationProperties.SetName(item, entry.Label);
            if (!executable) AutomationProperties.SetHelpText(item, entry.Reason ?? MediaMenuReasons.Unavailable);
            ToolTip.SetTip(item, executable ? entry.Label : entry.Label + " · " + (entry.Reason ?? MediaMenuReasons.Unavailable));
        }
        item.Tag = entry.Id;
        AutomationProperties.SetAutomationId(item, entry.Id);
        item.Click += (_, _) => RetireIfStale(session);
        // A disabled item must still say why, so its tooltip is shown on the disabled control as well.
        ToolTip.SetShowOnDisabled(item, true);
        if (entry.Action != MediaMenuAction.Favorite && entry.Checked is { } isChecked)
        {
            if (item.Icon != null) item.Classes.Add("menu-choice-icon");
            item.ToggleType = MenuItemToggleType.CheckBox;
            item.IsChecked = isChecked;
        }
        return item;
    }

    // A click on an item of a menu whose target is gone retires the whole menu instead of leaving live-looking items.
    private static void RetireIfStale(MediaMenuSession session)
    {
        if (!session.IsCurrent) session.Invalidate();
    }

    /// <summary>
    /// A context-specific item that runs only while the session is current. <paramref name="icon"/> is a catalog mask: the items below the
    /// common section keep its icon column, and an item that does what a command does takes that command's icon.
    /// </summary>
    internal static MenuItem ContextItem(MediaMenuSession session, string textKey, Func<Task> action, Func<bool> available,
        Func<Func<Task>, Task> run, string? reason = null, string? icon = null)
    {
        void Execute()
        {
            if (session.IsCurrent) _ = run(action);
        }
        bool CanExecute() => available() && session.IsCurrent;
        MenuItem item = new() { Header = Texts.T(textKey), Tag = textKey, Command = new DelegateCommand(Execute, CanExecute) };
        AutomationProperties.SetAutomationId(item, textKey);
        if (icon != null) item.Icon = CommandBindings.IconFromKey(icon);
        item.IsEnabled = CanExecute();
        item.Click += (_, _) => RetireIfStale(session);
        AutomationProperties.SetName(item, item.Header?.ToString() ?? string.Empty);
        if (!item.IsEnabled && reason != null)
        {
            ToolTip.SetTip(item, reason);
            ToolTip.SetShowOnDisabled(item, true);
            AutomationProperties.SetHelpText(item, reason);
        }
        return item;
    }

    /// <summary>A context-specific item with a dynamic label, used for named queue groups.</summary>
    internal static MenuItem ContextItem(MediaMenuSession session, string id, string label, Func<Task> action, Func<bool> available,
        Func<Func<Task>, Task> run, string? reason = null, string? icon = null)
    {
        void Execute()
        {
            if (session.IsCurrent) _ = run(action);
        }
        bool CanExecute() => available() && session.IsCurrent;
        MenuItem item = new() { Header = CommandBindings.LiteralMenuHeader(label), Tag = id, Command = new DelegateCommand(Execute, CanExecute) };
        AutomationProperties.SetAutomationId(item, id);
        if (icon != null) item.Icon = CommandBindings.IconFromKey(icon);
        item.IsEnabled = CanExecute();
        item.Click += (_, _) => RetireIfStale(session);
        AutomationProperties.SetName(item, label);
        if (!item.IsEnabled && reason != null)
        {
            ToolTip.SetTip(item, reason);
            ToolTip.SetShowOnDisabled(item, true);
            AutomationProperties.SetHelpText(item, reason);
        }
        return item;
    }

    internal static IReadOnlyList<Control> Choices(string id, string label, IReadOnlyList<MenuItem> choices, string icon)
    {
        if (choices.Count >= 3)
        {
            var parent = new MenuItem
            {
                Tag = id, Header = CommandBindings.LiteralMenuHeader(label), ItemsSource = choices,
                Icon = CommandBindings.IconFromKey(icon)
            };
            AutomationProperties.SetAutomationId(parent, id);
            AutomationProperties.SetName(parent, label);
            MenuLayout.SetIsSubmenuManaged(parent, true);
            return [parent];
        }
        foreach (MenuItem choice in choices)
        {
            string combined = Texts.T("menu.inlineChoice", label, AutomationProperties.GetName(choice) ?? choice.Header?.ToString() ?? string.Empty);
            choice.Header = CommandBindings.LiteralMenuHeader(combined);
            AutomationProperties.SetName(choice, combined);
        }
        return choices;
    }

    /// <summary>A context-specific item that is a catalog command (its icon and shortcut show), with its own visible label.</summary>
    internal static MenuItem ContextCommandItem(MediaMenuSession session, string commandId, Func<Task> action, Func<bool> available,
        Func<Func<Task>, Task> run, string? unavailableReason, string label)
    {
        void Execute()
        {
            if (session.IsCurrent) _ = run(action);
        }
        bool CanExecute() => available() && session.IsCurrent;
        MenuItem item = CommandBindings.CreateMenuItem(commandId, Execute, CanExecute, () => CanExecute() ? null : unavailableReason, () => label);
        item.Tag = commandId;
        AutomationProperties.SetAutomationId(item, commandId);
        item.Click += (_, _) => RetireIfStale(session);
        ToolTip.SetShowOnDisabled(item, true);
        return item;
    }

    /// <summary>
    /// The playback group on top of a video's media menu (reader and gallery): one catalog-command item per entry, each running its action
    /// only while the session is current. Null when there are no entries.
    /// </summary>
    internal static List<Control>? PlaybackGroup(MediaMenuSession session, IReadOnlyList<ReaderPlaybackMenu.Entry> entries,
        Func<ReaderVideoAction, Task> execute, Func<Func<Task>, Task> run)
    {
        if (entries.Count == 0) return null;
        List<Control> items = new();
        foreach (ReaderPlaybackMenu.Entry entry in entries)
        {
            ReaderVideoAction action = entry.Action;
            items.Add(ContextCommandItem(session, entry.CommandId, () => execute(action), () => entry.Available, run,
                MediaMenuReasons.Unavailable, entry.Label));
        }
        return items;
    }

    /// <summary>The post bookmark entry ("Add / edit post bookmark…") of the media menu, with the catalog command's icon and shortcut.</summary>
    internal static MenuItem PostBookmarkItem(MediaMenuSession session, Func<Task> action, Func<bool> available, Func<Func<Task>, Task> run)
        => ContextCommandItem(session, ReaderPlaybackMenu.GalleryExtras.PostBookmarkCommandId, action, available, run,
            MediaMenuReasons.Unavailable, CommandCatalog.Label(ReaderPlaybackMenu.GalleryExtras.PostBookmarkCommandId));

    /// <summary>A disabled note inside the menu (for example which items the single-target actions apply to).</summary>
    internal static MenuItem Note(string text)
    {
        // The note is a sentence: it wraps inside the menu instead of being cut at the menu's edge.
        MenuItem note = new() { Header = new TextBlock { Text = text, TextWrapping = Avalonia.Media.TextWrapping.Wrap, MaxWidth = 320 }, IsEnabled = false, Tag = "media.menu.note" };
        AutomationProperties.SetAutomationId(note, "media.menu.note");
        AutomationProperties.SetName(note, text);
        ToolTip.SetTip(note, text);
        ToolTip.SetShowOnDisabled(note, true);
        return note;
    }
}

/// <summary>
/// Owns the one currently open media menu of a surface: opens it on the exact origin control, replaces or retires a
/// previous menu, and returns the keyboard focus to where it was when the menu closes.
/// </summary>
internal sealed class MediaMenuPresenter
{
    private Control? _owner;
    private MediaMenuSession? _session;

    internal ContextMenu? Menu { get; private set; }
    internal MediaMenuSession? Session => _session;
    internal Control? Origin => _owner;

    /// <summary>Opens <paramref name="menu"/> on <paramref name="origin"/> for <paramref name="session"/>.</summary>
    /// <param name="attachToOrigin">Also sets the origin's ContextMenu for the lifetime of the open menu.</param>
    /// <param name="fallbackFocus">Where focus goes when neither the previous focus nor the origin can take it any more.</param>
    internal void Show(ContextMenu menu, MediaMenuSession session, Control origin, bool attachToOrigin = false, Action? fallbackFocus = null)
    {
        Retire();
        Menu = menu;
        _session = session;
        _owner = origin;
        object? previousFocus = TopLevel.GetTopLevel(origin)?.FocusManager?.GetFocusedElement();
        if (attachToOrigin) origin.ContextMenu = menu;
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(Menu, menu))
            {
                if (attachToOrigin && ReferenceEquals(origin.ContextMenu, menu)) origin.ContextMenu = null;
                _owner = null;
            }
            RestoreFocus(menu, session, origin, previousFocus as Control, fallbackFocus);
        };
        MenuLayout.ApplyWindowHeightLimit(menu, origin);
        menu.Open(origin);
    }

    /// <summary>Invalidates the open menu (its items refuse and the popup closes) and forgets it.</summary>
    internal void Invalidate()
    {
        MediaMenuSession? session = _session;
        Retire();
        session?.Invalidate();
    }

    private void Retire()
    {
        ContextMenu? previous = Menu;
        Control? owner = _owner;
        if (previous == null) return;
        previous.Close();
        if (owner != null && ReferenceEquals(owner.ContextMenu, previous)) owner.ContextMenu = null;
        _owner = null;
    }

    private void RestoreFocus(ContextMenu menu, MediaMenuSession session, Control origin, Control? previous, Action? fallback)
    {
        Dispatcher.UIThread.Post(() =>
        {
            // A newer menu, an invalidated target or a dialog opened by the action owns the focus now.
            if (!ReferenceEquals(Menu, menu) || menu.IsOpen || !session.IsCurrent) return;
            TopLevel? top = TopLevel.GetTopLevel(origin);
            // The shortcuts window is modeless help, not a dialog that took the focus.
            if (top is Window owner && owner.OwnedWindows.Any(window => window.IsVisible && !Views.Shortcuts.ShortcutsWindow.IsPassive(window))) return;
            object? focused = top?.FocusManager?.GetFocusedElement();
            if (focused is Control control && !ReferenceEquals(control, menu) && control.GetSelfAndVisualAncestors().OfType<ContextMenu>().Any()) return;
            // The action put the focus somewhere of its own (the gallery that "Open in gallery" opened over the page): it keeps it. Taking it back left the
            // gallery without the keyboard, and its keys reached the covered reader (audit 16.11.2026).
            if (focused is Control moved && moved is not TopLevel && !ReferenceEquals(moved, previous) && !ReferenceEquals(moved, origin)
                && moved.IsAttachedToVisualTree() && moved.IsEffectivelyVisible && !(previous?.IsVisualAncestorOf(moved) ?? false)
                && !origin.IsVisualAncestorOf(moved)) return;
            static bool Usable(Control? control) => control != null && control.IsAttachedToVisualTree() && control.IsEffectivelyVisible && control.IsEffectivelyEnabled;
            if (Usable(previous)) previous!.Focus();
            else if (Usable(origin)) origin.Focus();
            else fallback?.Invoke();
        }, DispatcherPriority.Background);
    }

    /// <summary>
    /// A source that has its own native menu (text input, combo box, slider, selectable text): the media menu must not
    /// replace it.
    /// </summary>
    internal static bool IsNativeTextSource(object? source) => source is Visual visual
        && visual.GetSelfAndVisualAncestors().Any(control => PointerFocusReclaim.IsTextInput(control) || control is Slider or SelectableTextBlock);

    /// <summary>The keyboard gestures that open a context menu: the Menu key, Shift+F10 and the configurable context-open command.</summary>
    internal static bool IsContextKey(KeyEventArgs e) => ContextClick.IsKey(e);
}
