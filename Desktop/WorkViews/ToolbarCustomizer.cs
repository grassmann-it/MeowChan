using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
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
    /// <summary>Makes an <see cref="ActionToolBar"/> customizable: the menu on the bar and on its "More" popup.</summary>
    internal static void Attach(ActionToolBar toolbar, Func<WorkView> view)
    {
        string? key = ToolbarBarPresenter.KeyOf(toolbar);
        if (key == null) return;
        Func<IEnumerable<(string Id, Control Control)>> actions = () => toolbar.Items.OfType<Control>()
            .Select(control => (Id: WorkViewElement.GetId(control)!, Control: control)).Where(pair => pair.Id != null);
        toolbar.ContextMenu = CreateMenu(toolbar, key, view, actions, () => ToolbarBarPresenter.BaselineIds(toolbar), labelsOffered: true, pinsOffered: true);
        void OnPopup() { if (toolbar.OverflowHost is { } host) host.ContextMenu = CreateMenu(toolbar, key, view, actions, () => ToolbarBarPresenter.BaselineIds(toolbar), labelsOffered: true, pinsOffered: true); }
        toolbar.TemplateApplied += (_, _) => OnPopup();
        OnPopup();
    }

    /// <summary>Makes any other action strip customizable (no label mode: only the placement and the order of its "More" entries).</summary>
    internal static void Attach(Control host, string key, Func<WorkView> view, Func<IEnumerable<(string Id, Control Control)>> actions)
    {
        if (!ToolbarLayoutSet.IsValidKey(key)) return;
        host.ContextMenu = CreateMenu(host, key, view, actions, null, labelsOffered: false, pinsOffered: false);
    }

    private static ContextMenu CreateMenu(Control owner, string key, Func<WorkView> view,
        Func<IEnumerable<(string Id, Control Control)>> actions, Func<IReadOnlyList<string>>? baseline, bool labelsOffered, bool pinsOffered)
    {
        ContextMenu menu = new();
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            MenuItem customize = new() { Header = Texts.T("toolbar.customize.menu"), Name = "ToolbarCustomizeMenu" };
            AutomationProperties.SetName(customize, Texts.T("toolbar.customize.menu"));
            customize.Click += (_, _) => _ = OpenAsync(owner, key, view(), actions(), baseline?.Invoke(), labelsOffered, pinsOffered);
            menu.Items.Add(customize);
            if (!ToolbarCustomization.Current.For(key).IsDefault)
            {
                MenuItem reset = new() { Header = Texts.T("toolbar.customize.menuReset"), Name = "ToolbarCustomizeMenuReset" };
                AutomationProperties.SetName(reset, Texts.T("toolbar.customize.menuReset"));
                reset.Click += (_, _) => _ = SaveAsync(key, ToolbarLayout.Default);
                menu.Items.Add(reset);
            }
        };
        return menu;
    }

    /// <summary>The rows of the dialog for the actions of a bar in <paramref name="view"/>: only actions the person may place.</summary>
    internal static IReadOnlyList<ToolbarCustomizeRow> Rows(WorkView view, IEnumerable<(string Id, Control Control)> actions, ToolbarLayoutSet layouts, bool labelOf = true)
    {
        List<ToolbarCustomizeRow> rows = new();
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach ((string id, Control control) in actions)
        {
            if (WorkViewPolicy.Find(id) is not { } entry || !ToolbarCustomization.IsCustomizable(entry, view) || !seen.Add(id)) continue;
            bool defaultOnBar = WorkViewPolicy.Rank(entry.For(view)) >= WorkViewPolicy.Rank(Presence.Direct);
            bool onBar = WorkViewPolicy.Rank(ToolbarCustomization.Customize(layouts, id, entry.For(view))) >= WorkViewPolicy.Rank(Presence.Direct);
            rows.Add(new ToolbarCustomizeRow(id, labelOf ? LabelOf(control, entry) : id, defaultOnBar, onBar, onBar && layouts.ChoiceOf(id) is { Pinned: true },
                ActionToolBar.GetGroup(control)));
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
        "ReaderToolbar", "ReaderMediaTools", "ReaderMediaActions", "ArchiveResultActions", "ArchiveHeaderActions",
        "WorkspaceListActions", MediaBarKey, GalleryBarKey
    };

    internal const string MediaBarKey = "MediaToolbar", GalleryBarKey = "GalleryToolbar";

    internal static string BarName(string key) => Array.IndexOf(BarKeys, key) >= 0 ? Texts.T("toolbar.name." + key) : key;

    private static async Task OpenAsync(Control owner, string key, WorkView view, IEnumerable<(string Id, Control Control)> actions,
        IReadOnlyList<string>? baselineIds, bool labelsOffered, bool pinsOffered)
    {
        try
        {
            if (TopLevel.GetTopLevel(owner) is not Window window) return;
            ToolbarLayoutSet layouts = ToolbarCustomization.Current;
            IReadOnlyList<(string Id, Control Control)> list = actions.ToArray();
            IReadOnlyList<ToolbarCustomizeRow> rows = Rows(view, list, layouts);
            if (baselineIds == null)
            {
                // A strip without its own order: the policy's order is the default and the person's order is what the rows show.
                rows = rows.OrderBy(row => row.Group).ThenBy(row => ToolbarCustomization.OrderOf(row.Id)).ToArray();
                baselineIds = rows.OrderBy(row => row.Group).ThenBy(row => WorkViewPolicy.Get(row.Id).OverflowOrder).Select(row => row.Id).ToArray();
            }
            ToolbarCustomizeDialog dialog = new(BarName(key), rows, baselineIds, layouts.For(key).Labels, labelsOffered, pinsOffered);
            if (!await DialogWindow.ShowActiveDialogAsync<bool>(dialog, window) || dialog.Result is not { } layout) return;
            // The dialog saw only the actions this work view offers: what the person saved for the others stays.
            await SaveAsync(key, ToolbarLayout.MergeEdited(layouts.For(key), layout, rows.Select(row => row.Id)));
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Warning(error, "The toolbar customization of {Bar} could not be completed", key);
        }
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
