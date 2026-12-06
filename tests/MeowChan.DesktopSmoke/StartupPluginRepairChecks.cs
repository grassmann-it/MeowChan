using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Feedback;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Plugins;
using MeowChan.PluginHost.Activation;
using MeowChan.PluginHost.Compilation;
using MeowChan.PluginHost.Configuration;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Installation;
using MeowChan.PluginHost.Runtime;

namespace MeowChan.DesktopSmoke;

internal static class StartupPluginRepairChecks
{
    private const string Vichan = "meowchan.source.vichan";
    private const string Dimensions = "meowchan.example.image-dimensions";

    internal static async Task SeedAsync(string profile)
    {
        // The real delivered builds still pass inventory, describe and provenance checks during startup.
        // Seed one selected pre-provenance candidate and one proven build from an older location.
        string payload = AppContext.BaseDirectory;
        string suffix = OperatingSystem.IsWindows() ? ".exe" : "";
        string compiler = Path.Combine(payload, "plugin-compiler");
        string worker = Path.Combine(payload, "plugin-worker", "MeowChan.PluginWorker" + suffix);
        string delivered = Path.Combine(payload, "plugins");
        string previous = Path.Combine(profile, "previous-delivery");
        string moved = Path.Combine(profile, "first-move");
        const string filterAssembly = "MeowChan.ImageDimensionsFilter";
        string filterManifest = filterAssembly + ".plugin.json";
        CopyFilter(previous);
        CopyFilter(moved);

        await using PluginCompilationService imports = new(new(Path.Combine(compiler, "MeowChan.PluginCompiler" + suffix),
            compiler, Path.Combine(profile, "plugin-cache")));
        await using PluginWorkerManager workers = new(new());
        PluginWorkerLaunch launch = new(worker, [], Path.Combine(profile, "seed-workers"));
        PluginInstallationInventory inventory = new();
        var vichan = await ObserveAsync(delivered, "MeowChan.Plugin.VichanFamily.plugin.json");
        var legacyVichan = vichan.Observation with { CandidateId = "legacy-vichan",
            CandidatePath = Path.Combine(previous, "legacy-vichan.plugin.json") };
        var oldFilter = await ObserveAsync(previous, filterManifest);
        var filterProof = await PluginInstallationInventory.RecordDeliveredAsync(previous, oldFilter.Installed,
            oldFilter.Observation.Artifact!, oldFilter.Observation.Description!);

        PluginProfileStore store = new(profile, static _ => true);
        var state = await store.ApplyStartupAsync([legacyVichan], 0);
        state = await store.ApplyBundledStartupAsync([legacyVichan, oldFilter.Observation], [filterProof], [], state.Revision);
        // An earlier host left the first move for review. It was confirmed, then the
        // application moved again before it could start with that approved path.
        var movedFilter = await ObserveAsync(moved, filterManifest);
        var movedProof = await PluginInstallationInventory.RecordDeliveredAsync(moved, movedFilter.Installed,
            movedFilter.Observation.Artifact!, movedFilter.Observation.Description!);
        PluginProfileStore reviewing = new(profile, static _ => true, static () => []);
        await reviewing.ApplyBundledStartupAsync([legacyVichan, movedFilter.Observation], [movedProof], [], state.Revision);
        var firstMove = await store.PreviewBundledRepairsAsync();
        await store.ConfirmBundledRepairAsync(firstMove.Rows.Single(row => row.PluginId == Dimensions), firstMove.ProfileRevision);

        void CopyFilter(string destination)
        {
            Directory.CreateDirectory(Path.Combine(destination, "assemblies"));
            File.Copy(Path.Combine(delivered, filterManifest), Path.Combine(destination, filterManifest));
            File.Copy(Path.Combine(delivered, "assemblies", filterAssembly + ".dll"),
                Path.Combine(destination, "assemblies", filterAssembly + ".dll"));
        }

        async Task<(PluginInstallationCandidate Installed, PluginCandidateObservation Observation)> ObserveAsync(string root, string manifest)
        {
            var installed = (await inventory.ScanAsync(root)).Candidates.Single(item => Path.GetFileName(item.Path) == manifest);
            var result = await imports.ImportBundleAsync(installed.Path);
            var artifact = result.Artifact ?? throw new InvalidOperationException("Could not import " + manifest);
            var description = await workers.DescribeAsync(launch, artifact);
            return (installed, new(installed.CandidateId, description.PluginId, artifact, description, CandidatePath: installed.Path));
        }
    }

    internal static async Task RunAsync(MainWindow window)
    {
        var session = window.SessionHost.Plugins ?? throw new InvalidOperationException("Plugin session missing.");
        var repair = await session.ProfileStore.PreviewBundledRepairsAsync();
        var reselection = await session.ProfileStore.PreviewBundledReselectionsAsync();
        Require(repair.Rows.Any(row => row.PluginId == Dimensions && row.CanConfirm), "The relocated build needs a real repair.");
        Require(reselection.Rows.Any(row => row.PluginId == Vichan && row.CanConfirm), "The missing vichan build needs a real reselection.");

        Button action = window.FindControl<Button>("ShellFeedbackDiagnosticsButton")!;
        await Program.WaitUntilAsync(() => action.IsEffectivelyVisible &&
            AutomationProperties.GetName(action) == Texts.T("plugins.repair.action"));
        string message = window.FindControl<TextBlock>("ShellActionError")!.Text ?? "";
        const string vichanName = "vichan family";
        const string missingCandidate = "Candidate is missing from the startup inventory.";
        const string missingVichan = vichanName + ": " + missingCandidate;
        Require(Texts.Language == "de" && message.Contains(Texts.T("plugins.repair.startup", vichanName), StringComparison.Ordinal) &&
            !message.Contains(missingCandidate, StringComparison.Ordinal), "The banner should use the localized repair advisory.");
        SessionFeedbackStore feedback = (SessionFeedbackStore)typeof(MainWindow)
            .GetField("_feedback", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
        SessionFeedback entry = feedback.Entries.Single(item => item.Operation == "plugins.startup.repair");
        Require(entry.Details?.Contains(missingVichan, StringComparison.Ordinal) == true, "Diagnostics lost the original vichan warning.");
        Require(!session.Warnings.Contains(missingVichan), "The repair was also published as a generic session warning.");

        string theme = window.ActualThemeVariant.ToString().ToLowerInvariant();
        Program.CaptureWindow(window, $"smoke-startup-repair-banner-{theme}.png");
        using MediaNativeInput input = new(window);
        await input.ClickButtonAsync(action);
        await Program.WaitUntilAsync(() => window.OwnedWindows.Any(IsReview));
        Window modal = window.OwnedWindows.Single(IsReview);
        Require(window.SelectedPage == MainWindow.WorkspacePage.Sources, "The banner did not navigate to Plugins.");
        PluginsPage plugins = window.GetVisualDescendants().OfType<PluginsPage>().Single(page => page.IsEffectivelyVisible);
        Require(plugins.Filter == SourcesPluginsFilter.AllPlugins,
            "The banner did not select All plugins.");

        CheckBox move = ById<CheckBox>(modal, "BundledRepairSelect:" + Dimensions);
        CheckBox acknowledge = ById<CheckBox>(modal, "BundledReselectionAcknowledge:" + Vichan);
        CheckBox select = ById<CheckBox>(modal, "BundledReselectionSelect:" + Vichan);
        Button save = ById<Button>(modal, "BundledApprovalSubmit");
        Require(!save.IsEnabled && !select.IsEnabled && acknowledge.IsChecked != true, "Opening the wizard selected a decision.");
        Program.CaptureWindow(modal, $"smoke-startup-repair-wizard-{theme}.png");
        using (MediaNativeInput modalInput = new(modal))
        {
            await PluginNativeRepairHelper.ClickAsync(modal, modalInput, acknowledge);
            Require(select.IsEnabled && select.IsChecked != true, "Acknowledgement should unlock the reselection checkbox.");
            await PluginNativeRepairHelper.ClickAsync(modal, modalInput, select);
            await PluginNativeRepairHelper.ClickAsync(modal, modalInput, acknowledge);
            Require(!select.IsEnabled && select.IsChecked == false && !save.IsEnabled,
                "Revoking acknowledgement should remove the reselection from the batch.");
            await PluginNativeRepairHelper.ClickAsync(modal, modalInput, acknowledge);
            await PluginNativeRepairHelper.ClickAsync(modal, modalInput, select);
            await PluginNativeRepairHelper.ClickAsync(modal, modalInput, move);
            Require(AutomationProperties.GetName(save) == PluginCatalog.ApprovalSubmitLabel(2), "The footer missed a selected row.");
            await modalInput.ClickAsync(save);
            await Program.WaitUntilAsync(() => ById<Control>(modal, "BundledApprovalSuccess").IsVisible);
            Button close = ById<Button>(modal, "BundledApprovalClose");
            Require(close.Classes.Contains("primary") && Equals(close.Content, Texts.T("action.close")), "Close is not primary after saving.");
            Require(!ById<Control>(modal, "BundledApprovalSummary").IsVisible &&
                !modal.GetVisualDescendants().OfType<Control>().Any(control => AutomationProperties.GetAutomationId(control) ==
                    "BundledRepairStatus:" + Vichan),
                "The saved vichan entry came back as a second repair card.");
            Program.CaptureWindow(modal, $"smoke-startup-repair-saved-{theme}.png");
            await modalInput.ClickAsync(close);
        }
        await Program.WaitUntilAsync(() => !plugins.IsBusy);
        var saved = await session.ProfileStore.ReadAsync();
        foreach (string id in new[] { Vichan, Dimensions })
            Require(saved.Plugins.Single(plugin => plugin.PluginId == id) is { Active: null, Pending: not null },
                "An approval did not save a pending build for " + id);

        await input.ClickAsync(window.FindControl<Button>("ShellFeedbackDismissButton")!);
        Require(!action.IsEffectivelyVisible, "Dismissing the repair did not clear its banner.");
        await CheckFeatureVisibilityAsync(window, plugins);
    }

    private static async Task CheckFeatureVisibilityAsync(MainWindow window, PluginsPage plugins)
    {
        // The marketplace is hidden in 1.2.0 (planned for 1.4.0); no environment variable can enable it.
        bool marketplace = false;
        bool localTagger = Environment.GetEnvironmentVariable("MEOWCHAN_REPAIR_UX_EXPECT_LOCAL_TAGGER") == "1";
        var features = new[]
        {
            (Enabled: marketplace, PluginButton: "PluginsMarketplace", SettingsContent: "MarketplaceSettingsButton", Label: Texts.T("marketplace.title")),
            (Enabled: localTagger, PluginButton: "PluginsLocalTagger", SettingsContent: "TagSuggestionConfidencePercentInput", Label: Texts.T("localTagger.title"))
        };
        foreach (var feature in features)
            Require(plugins.FindControl<Button>(feature.PluginButton)!.IsEffectivelyVisible == feature.Enabled,
                "Plugin button visibility for " + feature.Label);

        SettingsEditor settings = window.SettingsEditor;
        using MediaNativeInput input = new(window);
        await input.ClickButtonAsync(window.FindControl<Button>("SettingsNavigationButton")!);
        await Program.WaitUntilAsync(() => window.SettingsPageVisible);
        var budgets = settings.FindControl<StackPanel>("SettingsCategoryLinks")!.Children.OfType<ToggleButton>()
            .Single(button => Equals(button.Tag, "settings.worker-budgets"));
        await input.ClickButtonAsync(budgets);
        await Program.WaitUntilAsync(() => settings.FindControl<StackPanel>("SettingsLimitsBody")!.IsEffectivelyVisible);
        foreach (var feature in features)
            Require(settings.FindControl<Control>(feature.SettingsContent)!.IsEffectivelyVisible == feature.Enabled,
                "Settings control visibility for " + feature.Label);

        SearchBox box = settings.GetVisualDescendants().OfType<SearchBox>().Single(item => item.Name == "SettingsSearchBox");
        ListBox results = settings.GetVisualDescendants().OfType<ListBox>().Single(item => item.Name == "SettingsSearchResults");
        TextBlock none = settings.GetVisualDescendants().OfType<TextBlock>().Single(item => item.Name == "SettingsSearchNone");
        foreach (var feature in features)
        {
            box.ClearAndFocus();
            box.Text = feature.Label;
            await Program.WaitUntilAsync(() => none.Text?.Contains(feature.Label, StringComparison.Ordinal) == true);
            bool found = results.IsEffectivelyVisible && results.Items.OfType<SettingsSearchHit>()
                .Any(hit => string.Equals(hit.Document.Label, feature.Label, StringComparison.OrdinalIgnoreCase));
            Require(found == feature.Enabled, "Settings search visibility for " + feature.Label);
        }
    }

    private static bool IsReview(Window window) => window.IsVisible && window.Title == Texts.T("plugins.repair.review");

    private static T ById<T>(Window window, string id) where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(control => AutomationProperties.GetAutomationId(control) == id);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
