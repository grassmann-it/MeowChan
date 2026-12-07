using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using Serilog;

namespace MeowChan.Desktop.WorkViews;

/// <summary>
/// R15: the entry points of "Customize toolbar…". A right click (or the menu key) on a bar opens a small menu with "Customize toolbar…" and,
/// once the bar is customized, "Restore toolbar defaults"; the first opens <see cref="ToolbarCustomizeDialog"/> over the actions of the bar,
/// the second drops the person's layout of that bar. Works for an <see cref="ActionToolBar"/> and for the other action strips of the app
/// (media header, gallery tools) through a provider of (id, control) pairs. Nothing here moves a control: the layout is saved and the
/// pages apply it (<see cref="ToolbarCustomization.Changed"/>).
/// </summary>
internal static class ToolbarCustomizer
{
    /// <summary>Makes an <see cref="ActionToolBar"/> customizable from the bar, including its More button.</summary>
    internal static void Attach(ActionToolBar toolbar, Func<WorkView> view)
    {
        string? key = ToolbarBarPresenter.KeyOf(toolbar);
        if (key == null) return;
        AttachMenu(toolbar, key, view, () => Actions(toolbar), () => ToolbarBarPresenter.BaselineIds(toolbar), labelsOffered: true, pinsOffered: true);
    }

    private static IEnumerable<(string Id, Control Control)> Actions(ActionToolBar toolbar) => toolbar.Items.OfType<Control>()
        .Where(control => ActionToolBar.GetPanelSlot(control) == ToolBarPanelSlot.None)
        .Select(control => (Id: WorkViewElement.GetId(control)!, Control: control)).Where(pair => pair.Id != null);

    internal static Task OpenAsync(ActionToolBar toolbar, Control returnTo, WorkView view) =>
        ToolbarBarPresenter.KeyOf(toolbar) is { } key
            ? OpenAsync(toolbar, returnTo, key, view, Actions(toolbar), ToolbarBarPresenter.BaselineIds(toolbar), labelsOffered: true, pinsOffered: true)
            : Task.CompletedTask;

    /// <summary>Makes any other action strip customizable (no label mode: only the placement and the order of its "More" entries).</summary>
    internal static void Attach(Control host, string key, Func<WorkView> view, Func<IEnumerable<(string Id, Control Control)>> actions)
    {
        if (!ToolbarLayoutSet.IsValidKey(key)) return;
        AttachMenu(host, key, view, actions, null, labelsOffered: false, pinsOffered: false);
    }

    private static void AttachMenu(Control owner, string key, Func<WorkView> view,
        Func<IEnumerable<(string Id, Control Control)>> actions, Func<IReadOnlyList<string>>? baseline, bool labelsOffered, bool pinsOffered)
    {
        ContextMenu menu = new();
        owner.ContextMenu = menu;
        Control? previousFocus = null;
        menu.Opening += (_, _) =>
        {
            previousFocus = TopLevel.GetTopLevel(owner)?.FocusManager?.GetFocusedElement() as Control;
            if (owner is ActionToolBar { More: { IsChecked: true } more }) more.IsChecked = false;
            AutomationProperties.SetName(menu, BarName(key));
            menu.Items.Clear();
            MenuItem customize = new() { Header = Texts.T("toolbar.customize.menu"), Name = "ToolbarCustomizeMenu" };
            AutomationProperties.SetName(customize, Texts.T("toolbar.customize.menu"));
            customize.Click += (_, _) =>
            {
                Control? returnTo = previousFocus;
                Dispatcher.UIThread.Post(() => OpenActions.Start(() => OpenAsync(owner, returnTo, key, view(), actions(), baseline?.Invoke(), labelsOffered, pinsOffered), "toolbar.customize.open"),
                    DispatcherPriority.Background);
            };
            menu.Items.Add(customize);
            ToolbarLayout layout = ToolbarCustomization.Current.For(key);
            if (labelsOffered && layout.Labels == ToolbarLabels.Icons)
            {
                string text = Texts.T("toolbar.customize.showLabels");
                MenuItem showLabels = new() { Header = text, Name = "ToolbarCustomizeShowLabels" };
                AutomationProperties.SetName(showLabels, text);
                showLabels.Click += (_, _) => OpenActions.Start(() => SaveAsync(key,
                    ToolbarCustomization.Current.For(key) with { Labels = ToolbarLabels.Text }), "toolbar.customize.showLabels");
                menu.Items.Add(showLabels);
            }
            if (!layout.IsDefault)
            {
                MenuItem reset = new() { Header = Texts.T("toolbar.customize.menuReset"), Name = "ToolbarCustomizeMenuReset" };
                AutomationProperties.SetName(reset, Texts.T("toolbar.customize.menuReset"));
                reset.Click += (_, _) => OpenActions.Start(() => SaveAsync(key, ToolbarLayout.Default), "toolbar.customize.reset");
                menu.Items.Add(reset);
            }
        };
        menu.Closed += (_, _) => RestoreFocus(owner, previousFocus);
        owner.KeyDown += (_, e) =>
        {
            if (!ContextClick.IsKey(e) || !OwnsContextRequest(owner, e.Source)) return;
            if (!menu.IsOpen)
            {
                InputElement source = e.Source as InputElement ?? owner;
                ContextRequestedEventArgs request = new() { RoutedEvent = Control.ContextRequestedEvent, Source = source };
                source.RaiseEvent(request);
                if (!request.Handled) return;
                ContextClick.ConsumeOpeningKeyRelease(menu, e.Key, owner);
            }
            e.Handled = true;
        };
        owner.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            if (ContextClick.IsMacControlPress(e, owner) && OwnsContextRequest(owner, e.Source)
                && !CommandRouter.IsNativeInput(e.Source, Key.None))
                ContextClick.RequestOnMacControlPress(e, owner);
        }, RoutingStrategies.Tunnel);
    }

    private static bool OwnsContextRequest(Control owner, object? source)
    {
        if (source is not Visual visual) return false;
        foreach (Visual node in visual.GetSelfAndVisualAncestors())
        {
            if (ReferenceEquals(node, owner)) return true;
            if (node is Control { ContextMenu: not null } or ContextMenu) return false;
        }
        return false;
    }

    /// <summary>The rows of the dialog for the actions of a bar in <paramref name="view"/>: only actions the person may place.</summary>
    internal static IReadOnlyList<ToolbarCustomizeRow> Rows(WorkView view, IEnumerable<(string Id, Control Control)> actions, ToolbarLayoutSet layouts,
        bool labelOf = true, Func<Control, bool>? supportsLabel = null)
    {
        List<ToolbarCustomizeRow> rows = new();
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach ((string id, Control control) in actions)
        {
            if (WorkViewPolicy.Find(id) is not { } entry || !ToolbarCustomization.IsCustomizable(entry, view) || !seen.Add(id)) continue;
            bool defaultOnBar = WorkViewPolicy.Rank(entry.For(view)) >= WorkViewPolicy.Rank(Presence.Direct);
            bool onBar = WorkViewPolicy.Rank(ToolbarCustomization.Customize(layouts, id, entry.For(view))) >= WorkViewPolicy.Rank(Presence.Direct);
            ToolbarItemChoice? choice = layouts.ChoiceOf(id);
            rows.Add(new ToolbarCustomizeRow(id, labelOf ? LabelOf(control, entry) : id, defaultOnBar, onBar, onBar && choice?.Pinned == true,
                ActionToolBar.GetGroup(control), supportsLabel?.Invoke(control) == true, choice?.Label ?? ToolbarItemLabel.Default));
        }
        return rows;
    }

    /// <summary>The ids the dialog would list (no controls needed): movable actions of <paramref name="view"/>, once each, in the given order.</summary>
    internal static IReadOnlyList<string> RowIds(WorkView view, IEnumerable<(string Id, Control Control)> actions, ToolbarLayoutSet layouts) =>
        Rows(view, actions, layouts, labelOf: false).Select(row => row.Id).ToArray();

    internal static string LabelOf(Control control, WorkViewEntry entry)
    {
        if (AutomationProperties.GetName(control) is { Length: > 0 } name) return name;
        if (control is ContentControl { Content: string text } && text.Length > 0) return text;
        if (entry.CommandId != null && CommandCatalog.TryGet(entry.CommandId, out _)) return CommandCatalog.Label(entry.CommandId);
        return ToolTip.GetTip(control) as string ?? entry.Id;
    }

    /// <summary>The bars that offer "Customize toolbar…" (their x:Name is the layout key; each has a "toolbar.name.&lt;key&gt;" text).</summary>
    internal static readonly string[] BarKeys =
    {
        "ReaderToolbar", "ReaderMediaTools", "ReaderMediaActions", "ArchiveResultActions",
        "WorkspaceListActions", MediaBarKey, GalleryBarKey
    };

    internal const string MediaBarKey = "MediaToolbar", GalleryBarKey = "GalleryToolbar";

    internal static string BarName(string key) => Array.IndexOf(BarKeys, key) >= 0 ? Texts.T("toolbar.name." + key) : key;

    internal static Task OpenAsync(Control owner, Control returnTo, string key, WorkView view, IEnumerable<(string Id, Control Control)> actions) =>
        OpenAsync(owner, returnTo, key, view, actions, null, labelsOffered: false, pinsOffered: false);

    private static async Task OpenAsync(Control owner, Control? previousFocus, string key, WorkView view, IEnumerable<(string Id, Control Control)> actions,
        IReadOnlyList<string>? baselineIds, bool labelsOffered, bool pinsOffered)
    {
        Task saved = Task.CompletedTask;
        try
        {
            if (TopLevel.GetTopLevel(owner) is not Window { IsVisible: true, IsEnabled: true } window) return;
            Func<string, Task>? save = ToolbarCustomization.Save;
            ToolbarLayoutSet layouts = ToolbarCustomization.Current;
            IReadOnlyList<(string Id, Control Control)> list = actions.ToArray();
            IReadOnlyList<ToolbarCustomizeRow> rows = Rows(view, list, layouts,
                supportsLabel: owner is ActionToolBar toolbar ? toolbar.CanCustomizeLabel : null);
            if (baselineIds == null)
            {
                // A strip without its own order: the policy's order is the default and the person's order is what the rows show.
                rows = rows.OrderBy(row => row.Group).ThenBy(row => ToolbarCustomization.OrderOf(row.Id)).ToArray();
                baselineIds = rows.OrderBy(row => row.Group).ThenBy(row => WorkViewPolicy.Get(row.Id).OverflowOrder).Select(row => row.Id).ToArray();
            }
            ToolbarCustomizeDialog dialog = new(BarName(key), rows, baselineIds, layouts.For(key).Labels, labelsOffered, pinsOffered);
            if (!await DialogWindow.ShowActiveDialogAsync<bool>(dialog, window) || dialog.Result is not { } layout) return;
            if (!ReferenceEquals(save, ToolbarCustomization.Save) || !ReferenceEquals(TopLevel.GetTopLevel(owner), window)) return;
            // The dialog saw only the actions this work view offers: what the person saved for the others stays.
            ToolbarLayout live = ToolbarCustomization.Current.For(key);
            IEnumerable<string> editedIds = rows.Select(row => row.Id);
            if (!labelsOffered) layout = layout with { Labels = live.Labels };
            if (!pinsOffered) layout = PreservePins(layout, live, editedIds);
            saved = SaveAsync(key, ToolbarLayout.MergeEdited(live, layout, editedIds));
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Warning(error, "The toolbar customization of {Bar} could not be completed", key);
        }
        finally { RestoreFocus(owner, previousFocus); }
        await saved;
    }

    internal static ToolbarLayout PreservePins(ToolbarLayout edited, ToolbarLayout saved, IEnumerable<string> editedIds)
    {
        Dictionary<string, ToolbarItemChoice> choices = edited.Items.ToDictionary(item => item.Id, StringComparer.Ordinal);
        foreach (string id in editedIds)
        {
            if (saved.Choice(id) is not { Pinned: true }) continue;
            if (!choices.TryGetValue(id, out ToolbarItemChoice? choice)) choices.Add(id, new(id, ToolbarPlacement.Default, true));
            else if (choice.Placement != ToolbarPlacement.Menu) choices[id] = choice with { Pinned = true };
        }
        return edited with { Items = choices.Values.ToArray() };
    }

    private static void RestoreFocus(Control owner, Control? previousFocus)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (owner.ContextMenu?.IsOpen == true || TopLevel.GetTopLevel(owner) is not Window window
                || !window.IsEnabled || window.OwnedWindows.Any(owned => owned.IsVisible)) return;
            bool Usable(Control? control) => control is { Focusable: true, IsEffectivelyVisible: true, IsEffectivelyEnabled: true }
                && ReferenceEquals(TopLevel.GetTopLevel(control), window);
            if (window.FocusManager?.GetFocusedElement() is Control current && Usable(current)) return;
            if (Usable(previousFocus) && previousFocus!.Focus(NavigationMethod.Tab)) return;
            if (owner is ActionToolBar { More: { } more } && Usable(more) && more.Focus(NavigationMethod.Tab)) return;
            if (Usable(owner) && owner.Focus(NavigationMethod.Tab)) return;
            owner.GetVisualDescendants().OfType<Control>().FirstOrDefault(Usable)?.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Background);
    }

    private static async Task SaveAsync(string key, ToolbarLayout layout)
    {
        try { await ToolbarCustomization.SetLayout(key, layout); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Warning(error, "The toolbar layout of {Bar} could not be saved", key);
        }
    }
}
