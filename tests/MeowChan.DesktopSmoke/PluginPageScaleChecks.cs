using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Plugins;

namespace MeowChan.DesktopSmoke;

internal static class PluginPageScaleChecks
{
    internal static async Task RunAsync(MainWindow window)
    {
        var host = MergedSourcesSmoke.EnsureSourcesHost(window);
        object? retained = host.Content;
        window.WindowState = WindowState.Normal;
        window.Width = 1440;
        window.Height = 920;
        await Program.WaitUntilAsync(() => PresentationChecks.MatchesRequestedSize(window, 1440, 920));
        foreach (int count in new[] { 21, 500 })
        {
            var fixture = await PluginUxFixture.CreateAsync(Path.Combine(Config.GetConfigDirectory(), "plugin-scale-" + count), count);
            var sources = MergedSourcesSmoke.Create(fixture.Services, out var page);
            host.Content = sources;
            try
            {
                MergedSourcesSmoke.OpenPlugins(window);
                var pluginsList = page.FindControl<PluginSelectionList>("PluginCards")!;
                var sourcesList = sources.FindControl<PluginSelectionList>("SourceCards")!;
                var providers = Enumerable.Range(1, count - 1).Select(i => new ProviderDescriptor($"fixture-{i:D4}", $"Synthetic site {i:D4}",
                    new Uri($"https://site-{i:D4}.fixture.invalid/"), ProviderCapabilities.ThreadWatch, [$"site-{i:D4}.fixture.invalid"], "fixture", true)).ToArray();
                sources.Refresh(providers, window.SessionHost.GetView(), true);
                MergedSourcesSmoke.Filter(page, SourcesPluginsFilter.Sources);
                var opening = Stopwatch.StartNew();
                await page.ActivateAsync();
                await NextFrame(window);
                double cold = opening.Elapsed.TotalMilliseconds;
                Require(page.Selected == null && page.CurrentDraft == null && pluginsList.ItemCount == 0,
                    "Passive Sources open constructed plugin rows or opened an editor.");
                Require(fixture.InventoryReads == 1, "Cold open did not perform exactly one inventory scan.");
                await MeasureAsync(window, sourcesList, count, "sources", "cold", cold);
                await CheckIdleAsync(fixture, count, "sources");
                if (count == 500) await CheckSearchAndBackAsync(window, sources, page, sourcesList);

                page.Deactivate();
                Require(page.CatalogWatcherCount == 0, "Hidden Sources kept its catalog watchers.");
                int readsBeforeReopen = fixture.InventoryReads;
                opening.Restart();
                await page.ActivateAsync();
                await NextFrame(window);
                double warm = opening.Elapsed.TotalMilliseconds;
                Require(fixture.InventoryReads == readsBeforeReopen + 1 && page.CatalogWatcherCount > 0,
                    "Reopening Sources must resume watching and reconcile changes made while hidden with exactly one scan.");
                Console.WriteLine("PLUGIN_PAGE_OPEN " + JsonSerializer.Serialize(new { view = "sources", count, phase = "warm", openingMs = warm }));
                opening.Restart();
                MergedSourcesSmoke.Filter(page, SourcesPluginsFilter.AllPlugins);
                await NextFrame(window);
                await MeasureAsync(window, pluginsList, count, "plugins", "first-projection", opening.Elapsed.TotalMilliseconds);
                page.Deactivate();
                Require(page.CatalogWatcherCount == 0, "Hidden Plugins kept its catalog watchers.");
                readsBeforeReopen = fixture.InventoryReads;
                opening.Restart();
                await page.ActivateAsync();
                await NextFrame(window);
                Require(fixture.InventoryReads == readsBeforeReopen + 1 && page.CatalogWatcherCount > 0,
                    "Reopening Plugins must resume watching and reconcile changes made while hidden with exactly one scan.");
                Console.WriteLine("PLUGIN_PAGE_OPEN " + JsonSerializer.Serialize(new { view = "plugins", count, phase = "warm", openingMs = opening.Elapsed.TotalMilliseconds }));
                await CheckIdleAsync(fixture, count, "plugins");
                int reads = fixture.InventoryReads;
                page.FindControl<TextBox>("PluginListSearch")!.Text = "dimensions";
                Texts.SetLanguage(Texts.Language == "de" ? "en" : "de");
                await NextFrame(window);
                Require(fixture.InventoryReads == reads && pluginsList.Matches.Count == 1, "Changing language or search reread the catalog or lost the query.");
                page.InvalidateCatalog();
                await Program.WaitUntilAsync(() => fixture.InventoryReads == reads + 1);
                await page.RefreshAsync();
                int refreshed = fixture.InventoryReads;
                Require(refreshed >= reads + 1 && refreshed <= reads + 2,
                    "Invalidation and manual Refresh duplicated inventory work.");
                Require(fixture.ForbiddenCalls == 0, "Passive list presentation started plugin code.");
            }
            finally { sources.EndLifetime(); host.Content = retained; }
        }
        await CheckBulkConflictAsync(window, host, retained);
        await CheckProfileSwitchAsync(window, host, retained);
    }

    private static async Task CheckIdleAsync(PluginUxFixture fixture, int count, string view)
    {
        int reads = fixture.InventoryReads;
        await Task.Delay(TimeSpan.FromSeconds(30));
        Console.WriteLine("PLUGIN_PAGE_IDLE " + JsonSerializer.Serialize(new { view, count, seconds = 30, readsBefore = reads, readsAfter = fixture.InventoryReads }));
        Require(fixture.InventoryReads == reads, "Visible idle Plugin page repeated its inventory scan.");
    }

    private static async Task MeasureAsync(Window window, PluginSelectionList list, int count, string view, string phase, double openingMs)
    {
        await Program.WaitUntilAsync(() => list.IsEffectivelyVisible && list.Matches.Count == count && list.GetRealizedContainers().Any());
        var scroll = list.GetVisualDescendants().OfType<ScrollViewer>().First();
        int maxContainers = list.GetRealizedContainers().Count();
        var intervals = new List<double>();
        int steps = count == 21 ? 30 : 100;
        TimeSpan previous = await NextFrame(window);
        for (int i = 1; i <= steps; i++)
        {
            scroll.Offset = new Vector(0, Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height) * i / steps);
            TimeSpan next = await NextFrame(window);
            if (next > previous) intervals.Add((next - previous).TotalMilliseconds);
            previous = next;
            maxContainers = Math.Max(maxContainers, list.GetRealizedContainers().Count());
        }
        double viewport = scroll.Viewport.Height;
        Require(intervals.Count > 0 && viewport > 0 && double.IsFinite(viewport), "List did not expose a finite scroll viewport.");
        int bound = (int)Math.Ceiling(viewport / 40) + 10;
        Require(maxContainers > 0 && maxContainers <= bound, $"{view}/{count} realized {maxContainers} containers for {viewport:F0} DIP (bound {bound}).");
        if (count == 500) Require(scroll.Extent.Height > viewport * 10, "The 500-row list did not retain a scrollable extent.");
        Console.WriteLine("PLUGIN_PAGE_SCALE " + JsonSerializer.Serialize(new { view, count, phase, openingMs, viewport, extent = scroll.Extent.Height,
            maxContainers, samples = intervals.Count, p50Ms = Percentile(intervals, 0.50), p95Ms = Percentile(intervals, 0.95), maxMs = intervals.Max() }));
    }

    private static async Task CheckSearchAndBackAsync(MainWindow window, SourcesPage sources, PluginsPage page, PluginSelectionList list)
    {
        window.Width = 860; window.Height = 760;
        await Program.WaitUntilAsync(() => PresentationChecks.MatchesRequestedSize(window, 860, 760));
        page.FindControl<TextBox>("PluginListSearch")!.Text = "site-0499.fixture.invalid";
        await Program.WaitUntilAsync(() => list.Matches.Count == 1);
        string id = list.Matches.Single().Id;
        MergedSourcesSmoke.OpenSourceRow(sources, id);
        var heading = sources.FindControl<TextBlock>("SourceHeading")!;
        await Program.WaitUntilAsync(() => heading.IsFocused && !list.IsEffectivelyVisible);
        heading.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Source = heading, Key = Key.Escape });
        await Program.WaitUntilAsync(() => list.Realized(id)?.IsFocused == true && list.Current?.Id == id);
        page.ResetListFilters();
        window.Width = 1440; window.Height = 920;
        await Program.WaitUntilAsync(() => PresentationChecks.MatchesRequestedSize(window, 1440, 920));
    }

    private static async Task CheckBulkConflictAsync(MainWindow window, ContentControl host, object? retained)
    {
        var fixture = await PluginUxFixture.CreateAsync(Path.Combine(Config.GetConfigDirectory(), "plugin-bulk-conflict"), conflictAfterFirstChange: true);
        var sources = MergedSourcesSmoke.Create(fixture.Services, out var page);
        host.Content = sources;
        try
        {
            MergedSourcesSmoke.OpenPlugins(window);
            await page.ActivateAsync();
            Button C(string name) => page.FindControl<Button>(name)!;
            C("PluginListSelect").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            C("PluginListMatch").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            C("PluginListDisable").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Window? modal = null;
            await Program.WaitUntilAsync(() => (modal = window.OwnedWindows.FirstOrDefault(item => item.IsVisible
                && AutomationProperties.GetAutomationId(item) == "PluginListConfirmation")) != null);
            var accept = modal!.GetVisualDescendants().OfType<Button>().Single(button =>
                AutomationProperties.GetAutomationId(button) == "PluginListConfirmation.accept");
            accept.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Program.WaitUntilAsync(() => page.FindControl<TextBlock>("PluginTestStatus")!.Text == Texts.T("plugins.list.result", 1, 1, 1, 0));
            Require(page.FindControl<TextBlock>("PluginPageError")!.Text?.Contains(Texts.T("plugins.list.conflict"), StringComparison.Ordinal) == true,
                "Bulk changes lost the revision-conflict feedback.");
            var state = await fixture.Store.ReadAsync();
            Require(state.Plugins.Count(plugin => plugin.Enabled) == 1, "Bulk execution continued after the revision conflict or did not record its first change.");
        }
        finally { sources.EndLifetime(); host.Content = retained; }
    }

    private static async Task CheckProfileSwitchAsync(MainWindow window, ContentControl host, object? retained)
    {
        var first = await PluginUxFixture.CreateAsync(Path.Combine(Config.GetConfigDirectory(), "plugin-scale-profile-first"));
        var second = await PluginUxFixture.CreateAsync(Path.Combine(Config.GetConfigDirectory(), "plugin-scale-profile-second"));
        var sources = MergedSourcesSmoke.Create(first.Services, out var page);
        host.Content = sources;
        try
        {
            MergedSourcesSmoke.OpenPlugins(window);
            await page.ActivateAsync();
            page.Select(PluginUxFixture.SourceKey);
            page.FindControl<Expander>("PluginSettingsExpander")!.IsExpanded = true;
            var old = page.CurrentDraft ?? throw new InvalidOperationException("Opening Settings did not create its draft.");
            old.Plugin.Set("label", "old profile draft");
            page.FindControl<TextBox>("PluginListSearch")!.Text = "snapshot of the old profile";
            page.Attach(second.Services);
            await page.ActivateAsync();
            Require(second.InventoryReads == 1 && page.CurrentDraft == null && page.Selected == null
                && string.IsNullOrEmpty(page.FindControl<TextBox>("PluginListSearch")!.Text), "Changing profiles kept private state from the old page.");
            page.Select(PluginUxFixture.SourceKey);
            page.FindControl<Expander>("PluginSettingsExpander")!.IsExpanded = true;
            Require(page.CurrentDraft is { } current && !ReferenceEquals(current, old) && current.Plugin.Text("label") == "saved label",
                "A candidate with the same ID inherited a draft from another profile.");
        }
        finally { sources.EndLifetime(); host.Content = retained; }
    }

    private static Task<TimeSpan> NextFrame(TopLevel window)
    {
        var frame = new TaskCompletionSource<TimeSpan>(TaskCreationOptions.RunContinuationsAsynchronously);
        window.RequestAnimationFrame(time => frame.TrySetResult(time));
        return frame.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private static double Percentile(List<double> values, double percentile) => values.Order().ElementAt((int)Math.Ceiling(values.Count * percentile) - 1);
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
