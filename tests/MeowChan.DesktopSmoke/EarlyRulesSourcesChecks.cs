using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Persistence;
using MeowChan.Rules;

namespace MeowChan.DesktopSmoke;

// Paket 5 smoke verification: while startup is held after CatalogReadable (plugins and registry
// restore still pending), local rules and templates load read-only with full revision, drafts can
// be edited locally while saves are refused until Ready, and every mutating plugin/source call is
// rejected by PluginSession's live-inventory fence so state.json stays untouched and startup ends
// in Ready rather than RecoveryFailed.
internal static class EarlyRulesSourcesChecks
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(20);

    internal static void Seed(string profile)
    {
        using ProfileLease lease = ProfileLease.Acquire(profile);
        MediaRuleStore ruleStore = new(profile, lease);
        MediaRuleLoadResult initialRules = ruleStore.LoadAsync().GetAwaiter().GetResult();
        MediaRule globalRule = new(MediaRuleScope.Global, enabled: true,
            types: new MediaTypeSelection(MediaTypeSelectionMode.Selected, new[] { "jpg", "png" }),
            sizeLimit: new MediaSizeLimit(MediaSizeLimitMode.Limited, 10L * 1024 * 1024));
        MediaRule boardRule = new(MediaRuleScope.ForBoard("4chan", "g"), enabled: true,
            types: new MediaTypeSelection(MediaTypeSelectionMode.Selected, new[] { "webm" }),
            sizeLimit: MediaSizeLimit.Unlimited);
        ruleStore.SaveAsync(new[] { globalRule, boardRule }, initialRules.RuleSet.Revision).GetAwaiter().GetResult();

        RuleTemplateStore templateStore = new(profile, lease);
        RuleTemplateLoadResult initialTemplates = templateStore.LoadAsync().GetAwaiter().GetResult();
        RuleTemplate template = new(Guid.NewGuid(), "Early Smoke Template",
            types: new MediaTypeSelection(MediaTypeSelectionMode.Selected, new[] { "jpg", "webp" }));
        templateStore.SaveAsync(new[] { template }, initialTemplates.Catalog.Revision).GetAwaiter().GetResult();
    }

    internal static async Task RunHeldAsync(MainWindow window, StartupPreviewBarrier readable)
    {
        Dispatcher.UIThread.VerifyAccess();
        await readable.Entered.Task.WaitAsync(Deadline);

        DesktopSessionHost host = window.SessionHost;
        Require(host.State == DesktopSessionState.Starting && host.CatalogReadable,
            "EarlyRulesSourcesChecks expected startup to be held at CatalogReadable.");

        host.StartEarlyLocalReadsForTests();
        await host.WaitForEarlyLocalReadsAsync().WaitAsync(Deadline);

        Require(host.RulesReadable && !host.RulesLoadFailed,
            "Early local reads did not publish RulesReadable cleanly.");
        MediaRuleSet confirmed = host.TryGetConfirmedMediaRules()
            ?? throw new InvalidOperationException("Early rules read did not expose an authoritative MediaRuleSet.");
        Require(confirmed.Rules.Count >= 2,
            "Early rules read returned a truncated rule set instead of the full catalog.");

        RuleTemplateLoadResult templates = await host.LoadRuleTemplatesReadOnlyAsync();
        Require(templates.Catalog.Templates.Count >= 1,
            "Early read-only template load did not return seeded templates.");

        // Local draft editing before Ready must work while writes stay refused.
        window.FindControl<Button>("SourcesNavigationButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(window.SelectedPage == MainWindow.WorkspacePage.Sources
            && window.FindControl<ContentControl>("SourcesPageHost")!.Content is SourcesPage,
            "The shell did not open Sources after reading authoritative local settings.");
        window.FindControl<Button>("RulesNavigationButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(window.SelectedPage == MainWindow.WorkspacePage.Rules, "The shell did not open Rules during startup.");
        RulesPage rules = window.RulesPage;
        Require(rules.IsEditable && !rules.CanPersistRules && !rules.CanSave,
            "RulesPage did not separate local draft editing from Ready persistence.");

        MediaRuleScope targetScope = MediaRuleScope.ForBoard("4chan", "g");
        rules.EditScope(targetScope);
        rules.TypesMode = (int)MediaTypeSelectionMode.Selected;
        rules.ExtensionsText = "webp";
        Require(!rules.CanSave, "RulesPage enabled Save before SessionReady.");
        Require(!await rules.SaveCurrentAsync(), "RulesPage saved a draft before SessionReady.");
        Require(host.TryGetConfirmedMediaRules()?.Revision == confirmed.Revision,
            "Refused early RulesPage save unexpectedly changed the confirmed revision.");

        // If a PluginSession exists, its live-inventory fence must reject mutating commands before PluginsReady.
        if (host.Plugins is { } plugins)
        {
            Require(!plugins.IsLiveInventoryReady, "PluginSession reported live inventory ready while startup was held.");
            bool rejectedEnable = false;
            try { await plugins.SetPluginEnabledAsync("meowchan.official.4chan", false, 0, CancellationToken.None); }
            catch (PluginInventoryNotReadyException) { rejectedEnable = true; }
            Require(rejectedEnable, "SetPluginEnabledAsync was not rejected before PluginsReady.");

            bool rejectedSite = false;
            try { plugins.SetChanSiteEnabled("wizchan", true); }
            catch (PluginInventoryNotReadyException) { rejectedSite = true; }
            Require(rejectedSite, "SetChanSiteEnabled was not rejected before PluginsReady.");
        }

        // Release the startup hold and verify clean transition to Ready with the draft preserved.
        readable.Release.TrySetResult();
        await Program.WaitUntilAsync(() => host.State == DesktopSessionState.Ready);
        Require(host.StartupError == null, "Startup failed after early fence checks: " + host.StartupError);
        if (host.Plugins is { } readyPlugins)
            Require(readyPlugins.IsLiveInventoryReady, "PluginSession did not open its live-inventory fence at Ready.");

        await Program.WaitUntilAsync(() => rules.CanPersistRules);
        Require(rules.ExtensionsText == "webp" && rules.CanSave,
            "Ready did not preserve the early rule draft or enable Save.");
        Require(await rules.SaveCurrentAsync(), "RulesPage could not save the preserved draft after Ready.");
        Require(host.MediaRules.Revision != confirmed.Revision,
            "Saving the preserved draft after Ready did not advance the rule revision.");

        Console.WriteLine("SMOKE early-rules-sources: PASS (early full rules/templates read, draft preserved across Ready, live-inventory fence rejected early mutations)");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
