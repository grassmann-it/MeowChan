using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Desktop.Plugins;
using MeowChan.Desktop.Localization;
using Ursa.Controls;

namespace MeowChan.DesktopSmoke;

// Fixture setup only: the real SourcesPage owns the real management control and both detail levels.
// No replacement workspace, service, draft, menu command or confirmation implementation lives here.
internal static class MergedSourcesSmoke
{
    internal static SourcesPage Create(PluginManagementServices services, out PluginsPage management)
    {
        SourcesPage sources = new();
        management = sources.PluginManagement;
        management.Attach(services);
        management.SetFilter(SourcesPluginsFilter.AllPlugins);
        return sources;
    }

    internal static ContentControl EnsureSourcesHost(MainWindow window)
    {
        typeof(MainWindow).GetMethod("EnsureSourcesPage",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(window, null);
        return window.FindControl<ContentControl>("SourcesPageHost")
            ?? throw new InvalidOperationException("The plugin page host is missing.");
    }

    internal static ContentControl EnsureRulesHost(MainWindow window)
    {
        _ = window.RulesPage;
        return window.FindControl<ContentControl>("RulesPageHost")
            ?? throw new InvalidOperationException("The rules page host is missing.");
    }

    internal static void OpenPlugins(MainWindow window)
    {
        SmokeNavigation.GoTo(window, MainWindow.WorkspacePage.Sources);
        ContentControl host = window.FindControl<ContentControl>("SourcesPageHost")!;
        if (window.SelectedPage != MainWindow.WorkspacePage.Sources || host.Content is not SourcesPage sources)
            throw new InvalidOperationException("The real merged Sources workspace was not reached.");
        Filter(sources.PluginManagement, SourcesPluginsFilter.AllPlugins);
    }

    internal static void Filter(PluginsPage management, SourcesPluginsFilter filter)
    {
        // Exercise the actual dropdown's change handler, not a second filtering model in the fixture.
        ComboBox dropdown = management.FindControl<ComboBox>("PluginCategory")!;
        if (!dropdown.Items.OfType<string>().SequenceEqual(new[] { Texts.T("plugins.sources"), Texts.T("plugins.filters"), Texts.T("plugins.all") }))
            throw new InvalidOperationException("The merged dropdown lost its Sources / Image filters / All plugins order or translation.");
        dropdown.SelectedIndex = (int)filter;
        if (management.Filter != filter)
            throw new InvalidOperationException("The merged Show dropdown did not select " + filter);
    }

    internal static PluginSelectionList SourceList(SourcesPage page) => page.FindControl<PluginSelectionList>("SourceCards")!;

    internal static void OpenSourceRow(SourcesPage sources, string id)
    {
        PluginSelectionList list = SourceList(sources);
        list.SelectId(id, reveal: true);
        list.FocusId(id);
        TopLevel.GetTopLevel(sources)?.UpdateLayout();
        Control origin = list.Realized(id) ?? (Control)list;
        origin.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Source = origin, Key = Key.Enter });
    }

    internal static ListBoxItem SelectedPluginRow(PluginsPage page)
    {
        var list = page.FindControl<PluginSelectionList>("PluginCards")!;
        string? id = list.Current?.Id;
        list.FocusId(id);
        TopLevel.GetTopLevel(page)?.UpdateLayout();
        return list.Realized(id) ?? throw new InvalidOperationException("The selected plugin row was not realized.");
    }
}
