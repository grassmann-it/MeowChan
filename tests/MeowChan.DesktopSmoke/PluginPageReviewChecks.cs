using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Plugins;
using MeowChan.PluginHost.Configuration;

namespace MeowChan.DesktopSmoke;

internal static class PluginPageReviewChecks
{
    internal static async Task CheckShortcutTargetAsync(MainWindow window)
    {
        const string disable = "plugins.disable";
        const string firstId = "plugin:" + PluginUxFixture.SourcePluginId;
        const string secondId = "plugin:" + PluginUxFixture.FilterPluginId;
        var fixture = await PluginUxFixture.CreateAsync(Path.Combine(Config.GetConfigDirectory(), "plugin-shortcut-target"));
        var initial = await fixture.Store.ReadAsync();
        initial = await fixture.Store.SetEnabledAsync(PluginUxFixture.FilterPluginId, true, initial.Revision);
        var sources = MergedSourcesSmoke.Create(fixture.Services, out var page);
        var host = window.FindControl<ContentControl>("SourcesPageHost")!;
        var retained = host.Content;
        var bindings = ShortcutService.CurrentSection;
        host.Content = sources;
        try
        {
            MergedSourcesSmoke.OpenPlugins(window);
            await page.ActivateAsync();
            ShortcutService.Publish(bindings.Set(disable, [ShortcutGesture.Parse("Shift+F8")]));
            using MediaNativeInput input = new(window);
            var list = page.FindControl<PluginSelectionList>("PluginCards")!;
            var heading = page.FindControl<TextBlock>("PluginHeading")!;
            list.SelectId(firstId, reveal: true);
            list.FocusId(firstId);
            await Program.WaitUntilAsync(() => list.Realized(firstId)?.IsFocused == true && window.IsActive);
            await input.KeyAsync(MediaNativeInput.Enter);
            await Program.WaitUntilAsync(() => heading.IsFocused && page.Selected?.Key == PluginUxFixture.SourceKey);
            await input.KeyAsync(MediaNativeInput.Escape);
            await Program.WaitUntilAsync(() => list.Realized(firstId)?.IsFocused == true);

            await input.KeyAsync(MediaNativeInput.Home);
            Require(list.Current?.IsGroup == true, "Home did not focus the plugin group header.");
            await AssertBlockedAsync();

            var search = page.FindControl<TextBox>("PluginListSearch")!;
            foreach (string query in new[] { PluginUxFixture.FilterPluginId, "no-matching-plugin" })
            {
                search.Text = query;
                await Program.WaitUntilAsync(() => list.Matches.Count == (query == PluginUxFixture.FilterPluginId ? 1 : 0));
                Require(list.Current == null && list.Focus(), "The filtered list did not expose a focusable empty cursor.");
                await AssertBlockedAsync();
            }
            page.ResetListFilters();
            await input.KeyAsync(MediaNativeInput.Home);
            await input.KeyAsync(MediaNativeInput.Down);
            Require(list.Current?.Id == firstId, "The first arrow did not reach the originally opened plugin.");
            await input.KeyAsync(MediaNativeInput.Down);
            if (list.Current?.IsGroup == true) await input.KeyAsync(MediaNativeInput.Down);
            Require(list.Current?.Id == secondId && list.Realized(secondId)?.IsFocused == true
                && page.Selected?.Key == PluginUxFixture.SourceKey, "Arrow navigation changed the open candidate or missed the second row.");
            Require(page.CanExecutePluginAction(disable) && page.PluginActionDisabledReason(disable) == null,
                "The shell shortcut's availability did not use the visible second row.");
            await input.ShiftKeyAsync(MediaNativeInput.F8);
            await Program.WaitUntilAsync(() => list.Matches.Single(row => row.Id == secondId).Enabled == false
                && list.Realized(secondId)?.IsFocused == true && !page.IsBusy);
            var changed = await fixture.Store.ReadAsync();
            Require(changed.Revision == initial.Revision + 1 && Enabled(changed, PluginUxFixture.SourcePluginId)
                && !Enabled(changed, PluginUxFixture.FilterPluginId), "The shortcut did not disable only the second plugin.");
            Require(!page.CanExecutePluginAction(disable) && page.PluginActionDisabledReason(disable) == Texts.T("plugins.reason.alreadyDisabled"),
                "The disabled reason used the previous detail candidate.");

            await input.KeyAsync(MediaNativeInput.Home);
            await input.KeyAsync(MediaNativeInput.Down);
            await input.KeyAsync(MediaNativeInput.Enter);
            await Program.WaitUntilAsync(() => heading.IsFocused && page.Selected?.Key == PluginUxFixture.SourceKey);
            list.SelectId(secondId);
            Require(page.CanExecutePluginAction(disable) && page.PluginActionDisabledReason(disable) == null,
                "The shortcut used the list cursor while the detail held focus.");
            await input.ShiftKeyAsync(MediaNativeInput.F8);
            await Program.WaitUntilAsync(() => page.Selected?.Activation?.Enabled == false && !page.IsBusy);
            var detailChange = await fixture.Store.ReadAsync();
            Require(detailChange.Revision == changed.Revision + 1 && !Enabled(detailChange, PluginUxFixture.SourcePluginId)
                && !Enabled(detailChange, PluginUxFixture.FilterPluginId), "The focused detail did not disable the open candidate.");
            Require(fixture.ForbiddenCalls == 0, "A shortcut started passive plugin code.");

            async Task AssertBlockedAsync()
            {
                Require(!page.CanExecutePluginAction(disable) && page.PluginActionDisabledReason(disable) == Texts.T("plugins.reason.noActivation"),
                    "The shortcut resolved a target without a visible data cursor.");
                await input.ShiftKeyAsync(MediaNativeInput.F8);
                Require(!page.IsBusy && (await fixture.Store.ReadAsync()).Revision == initial.Revision,
                    "A group header, filtered target or empty result wrote the plugin profile.");
            }
        }
        finally { ShortcutService.Publish(bindings); sources.EndLifetime(); host.Content = retained; }
    }

    internal static async Task CheckFamilyConfirmationAsync(MainWindow window)
    {
        const string siblingId = "pux-family-sibling";
        const string siblingName = "Sibling discussion site";
        const string dialogId = "PluginListConfirmation";
        var fixture = await PluginUxFixture.CreateAsync(Path.Combine(Config.GetConfigDirectory(), "source-family-confirmation"));
        var description = fixture.Source.Description!;
        var firstSite = description.Sources[0];
        var sibling = firstSite with
        {
            SourceId = siblingId, Name = siblingName, BaseUri = new("https://pux-sibling.example.test/"),
            Routes = firstSite.Routes.Select(route => route with { Host = "pux-sibling.example.test" }).ToArray(),
            HttpHosts = firstSite.HttpHosts.Select(host => host with { Host = "pux-sibling.example.test" }).ToArray()
        };
        var family = fixture.Source with
        {
            Description = description with { Sources = [firstSite, sibling] }
        };
        var profile = await fixture.Store.ReadAsync();
        profile = await fixture.Store.ApplyStartupAsync([family, fixture.Filter], profile.Revision);
        var original = fixture.Services;
        var writes = new List<(string Owner, string Source, bool Enabled, long Revision)>();
        var masterWrites = new List<(string Owner, bool Enabled, long Revision)>();
        bool siblingDisabled = false;
        PluginManagementServices services = new(fixture.Store, original.Compiler, original.Inventory, original.PluginDirectory,
            original.DescribeTestAsync, original.StartTestWorkerAsync, original.ProbeAsync)
        {
            GetSourceSiteEnabled = (owner, site) =>
                owner == PluginUxFixture.SourcePluginId && site == siblingId && siblingDisabled ? false : null,
            SetPluginEnabledAsync = (owner, enabled, revision, token) =>
            {
                masterWrites.Add((owner, enabled, revision));
                return fixture.Store.SetEnabledAsync(owner, enabled, revision, token);
            },
            SetSourceEnabledAsync = async (owner, source, enabled, revision, token) =>
            {
                writes.Add((owner, source, enabled, revision));
                var saved = await fixture.Store.SetEnabledAsync(owner, enabled, revision, token);
                return new(true, ProfileRevision: saved.Revision);
            }
        };
        var sources = MergedSourcesSmoke.Create(services, out var page);
        var host = window.FindControl<ContentControl>("SourcesPageHost")!;
        var retained = host.Content;
        host.Content = sources;
        try
        {
            SmokeNavigation.GoTo(window, MainWindow.WorkspacePage.Sources);
            await sources.ActivateAsync();
            var list = MergedSourcesSmoke.SourceList(sources);
            using MediaNativeInput input = new(window);
            await CheckToggleCycleAsync(2, profile.Revision);

            await fixture.AddSecondSourceFileAsync(observeOnly: true);
            profile = await fixture.Store.ReadAsync();
            profile = await fixture.Store.SelectCandidateAsync(PluginUxFixture.SourcePluginId, PluginUxFixture.SecondSourceKey, profile.Revision);
            var scheduled = profile.Plugins.Single(item => item.PluginId == PluginUxFixture.SourcePluginId);
            Require(scheduled.Active is { CandidateId: PluginUxFixture.SourceKey } active
                && active.Description.Sources.Select(site => site.SourceId).SequenceEqual([firstSite.SourceId, siblingId])
                && scheduled.Pending is { CandidateId: PluginUxFixture.SecondSourceKey } pending
                && pending.Description.Sources.Select(site => site.SourceId).SequenceEqual([firstSite.SourceId]),
                "The fixture did not keep both running sites while scheduling the one-site build.");
            await page.RefreshAsync();
            await CheckToggleCycleAsync(1, profile.Revision);
            await CheckBulkDisableAsync();
            Require(fixture.ForbiddenCalls == 0, "The family fixture started plugin code.");

            async Task CheckBulkDisableAsync()
            {
                string familyId = "plugin:" + PluginUxFixture.SourcePluginId;
                MergedSourcesSmoke.Filter(page, SourcesPluginsFilter.AllPlugins);
                var pluginsList = page.FindControl<PluginSelectionList>("PluginCards")!;
                await input.ClickButtonAsync(page.FindControl<Button>("PluginListSelect")!);
                pluginsList.FocusId(familyId);
                await Program.WaitUntilAsync(() => pluginsList.Realized(familyId)?.GetVisualDescendants().OfType<CheckBox>()
                    .Any(item => item.IsEffectivelyVisible && AutomationProperties.GetAutomationId(item) == "PluginRowMark") == true);
                var mark = pluginsList.Realized(familyId)!.GetVisualDescendants().OfType<CheckBox>()
                    .Single(item => AutomationProperties.GetAutomationId(item) == "PluginRowMark");
                await input.ClickButtonAsync(mark);
                Require(pluginsList.Matches.Single(row => row.Marked) is { Enabled: true } target && target.Id == familyId,
                    "Bulk disable did not mark only the enabled plugin family.");

                int sourceWrites = writes.Count;
                var before = await fixture.Store.ReadAsync();
                byte[] profileBytes = await File.ReadAllBytesAsync(fixture.Store.StorePath);
                Button disable = page.FindControl<Button>("PluginListDisable")!;
                foreach (bool escape in new[] { false, true })
                {
                    await input.ClickButtonAsync(disable);
                    Window cancelled = await ReadDialogAsync();
                    if (escape) await input.KeyAsync(MediaNativeInput.Escape);
                    else await input.ClickButtonAsync(cancelled.GetVisualDescendants().OfType<Button>()
                        .Single(button => Equals(button.Content, Texts.T("plugins.cancel"))));
                    await Program.WaitUntilAsync(() => !cancelled.IsVisible && window.IsActive);
                    byte[] currentProfileBytes = await File.ReadAllBytesAsync(fixture.Store.StorePath);
                    Require(masterWrites.Count == 0 && writes.Count == sourceWrites
                        && profileBytes.SequenceEqual(currentProfileBytes),
                        "Cancelling All Plugins → Disable changed the saved profile or called a write service.");
                    Require(pluginsList.Matches.Single(row => row.Marked) is { Enabled: true } kept && kept.Id == familyId,
                        "Cancelling All Plugins → Disable changed the marked row or its state.");
                }

                // The cancelled previews prove that the active-only sibling belongs to the union.
                // Now turn its separate switch off: the same master action must list only the other site.
                siblingDisabled = true;
                await input.ClickButtonAsync(disable);
                Window accepted = await ReadDialogAsync(includeSibling: false);
                Require(masterWrites.Count == 0 && writes.Count == sourceWrites, "Bulk disable ran before acceptance.");
                await input.ClickButtonAsync(accepted.GetVisualDescendants().OfType<Button>().Single(button =>
                    AutomationProperties.GetAutomationId(button) == dialogId + ".accept"));
                await Program.WaitUntilAsync(() => !accepted.IsVisible && window.IsActive && !page.IsBusy
                    && pluginsList.Matches.Single(row => row.Id == familyId).Enabled == false);
                var after = await fixture.Store.ReadAsync();
                Require(masterWrites.SequenceEqual([(PluginUxFixture.SourcePluginId, false, before.Revision)])
                    && writes.Count == sourceWrites && after.Revision == before.Revision + 1
                    && !Enabled(after, PluginUxFixture.SourcePluginId),
                    "Bulk disable did not use the plugin master once with the confirmed revision.");
            }

            async Task CheckToggleCycleAsync(int rowCount, long revision)
            {
                int count = writes.Count;
                AssertRows(true);
                Window cancel = await OpenDialogAsync();
                await input.KeyAsync(MediaNativeInput.Escape);
                await Program.WaitUntilAsync(() => !cancel.IsVisible && window.IsActive);
                AssertRows(true);
                Require(writes.Count == count && (await fixture.Store.ReadAsync()).Revision == revision,
                    "Cancelling the family confirmation changed activation.");

                foreach (bool enabled in new[] { false, true })
                {
                    Window modal = await OpenDialogAsync();
                    Require(writes.Count == count && (await fixture.Store.ReadAsync()).Revision == revision,
                        "A family write ran before acceptance.");
                    var accept = modal.GetVisualDescendants().OfType<Button>().Single(button =>
                        AutomationProperties.GetAutomationId(button) == dialogId + ".accept");
                    await input.ClickButtonAsync(accept);
                    await Program.WaitUntilAsync(() => !modal.IsVisible && window.IsActive && !page.IsBusy
                        && list.Matches.Any(row => row.Id == firstSite.SourceId && row.Enabled == enabled));
                    var saved = await fixture.Store.ReadAsync();
                    Require(writes.Count == count + 1 && writes[^1] == (PluginUxFixture.SourcePluginId, firstSite.SourceId, enabled, revision)
                        && saved.Revision == revision + 1 && Enabled(saved, PluginUxFixture.SourcePluginId) == enabled,
                        "Acceptance did not write the captured site intent to the family master exactly once.");
                    AssertRows(enabled);
                    count++;
                    revision = saved.Revision;
                }

                void AssertRows(bool enabled) => Require(list.Matches.Count == rowCount
                    && list.Matches.Any(row => row.Id == firstSite.SourceId)
                    && list.Matches.All(row => row.Enabled == enabled && row.ToggleHelp == null),
                    "The visible sources must follow the selected build and reflect the family master.");
            }

            async Task<Window> OpenDialogAsync()
            {
                list.FocusId(PluginUxFixture.SourceId);
                await Program.WaitUntilAsync(() => list.Realized(PluginUxFixture.SourceId)?.IsFocused == true && window.IsActive);
                var toggle = list.Realized(PluginUxFixture.SourceId)!.GetVisualDescendants().OfType<ToggleSwitch>().Single();
                await input.ClickButtonAsync(toggle);
                return await ReadDialogAsync();
            }

            async Task<Window> ReadDialogAsync(bool includeSibling = true)
            {
                Window? modal = null;
                await Program.WaitUntilAsync(() => (modal = window.OwnedWindows.SingleOrDefault(item =>
                    item.IsVisible && AutomationProperties.GetAutomationId(item) == dialogId)) is { IsActive: true });
                var message = modal!.GetVisualDescendants().OfType<TextBlock>().Single(text =>
                    AutomationProperties.GetAutomationId(text) == dialogId + ".message").Text!;
                var lines = message.Split('\n');
                Require(lines[0] == Texts.T("plugins.list.scope", 1, includeSibling ? 2 : 1)
                    && lines.Count(line => line == description.Name + " · " + PluginUxFixture.SourcePluginId) == 1
                    && lines.Count(line => line == firstSite.Name + " · " + firstSite.SourceId) == 1
                    && lines.Count(line => line == siblingName + " · " + siblingId) == (includeSibling ? 1 : 0),
                    "The confirmation did not count and list exactly the affected plugin and sites.");
                return modal!;
            }
        }
        finally { sources.EndLifetime(); host.Content = retained; }
    }

    private static bool Enabled(PluginProfileSnapshot profile, string owner) =>
        profile.Plugins.Single(item => item.PluginId == owner).Enabled;

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
