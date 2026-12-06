using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Desktop.Distribution;
using MeowChan.PluginHost.Activation;
using MeowChan.PluginHost.Compilation;
using MeowChan.PluginHost.Configuration;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Installation;
using MeowChan.PluginHost.Taggers;
using MeowChan.PluginSdk;

namespace MeowChan.Desktop.Plugins;

internal sealed record PluginCatalogEntry(string Key, string? PluginId, string? CandidateId, string? SourcePath,
    PluginDescription? Description, PluginActivationSnapshot? Activation, PluginCandidateSnapshot? Candidate,
    IReadOnlyList<PluginBuildDiagnostic> Diagnostics, string? InventoryPath = null)
{
    internal BundledChangeOffer? ChangeReview { get; init; }
    internal string? LoaderPath => InventoryPath ?? SourcePath ?? Candidate?.CandidatePath ?? Diagnostics.FirstOrDefault(diagnostic => diagnostic.FilePath != null)?.FilePath;
    internal string Name => Description?.Name ?? Path.GetFileName(LoaderPath) ?? PluginId ?? Key;
    internal bool IsSource => Description == null ? SourcePath != null : Description.Sources.Count > 0;
    internal bool IsFilter => Description?.Filters.Count > 0;
    internal PluginReleaseSnapshot? SavedBuildDraft => PinnedRelease is null && Candidate is { IsPresent: true, Problem: null }
        ? PluginProfileStore.MatchingBuildDraft(Activation?.InstalledBuildDraft, Candidate) : null;
    internal PluginReleaseSnapshot? EditableRelease => SavedBuildDraft ?? new[] { Activation?.Pending, Activation?.Pinned, Activation?.Active, Activation?.LastGood }
        .FirstOrDefault(release => release != null && release.CandidateId == CandidateId);
    internal PluginReleaseSnapshot? PinnedRelease => Activation?.Pinned is { } pinned && pinned.CandidateId == CandidateId ? pinned : null;
    internal PluginArtifact? ConfigurationArtifact => PinnedRelease?.Artifact ?? Candidate?.Artifact ?? EditableRelease?.Artifact;
}
internal sealed record BundledChangeOffer(long ProfileRevision, BundledCandidateRepair Row)
{
    internal static BundledChangeOffer? Find(BundledCandidateRepairPreview preview, long revision, PluginActivationSnapshot plugin) =>
        preview.ProfileRevision == revision && plugin.Active is null &&
        preview.Rows.SingleOrDefault(row => row.PluginId == plugin.PluginId &&
            row.OldCandidateId == plugin.SelectedCandidateId) is { } row &&
        PluginsPage.TryReadBundledChangeReview(row, out _) ? new(revision, row) : null;
}

internal sealed record PluginCatalogSnapshot(PluginProfileSnapshot Profile, IReadOnlyList<PluginCatalogEntry> Entries,
    IReadOnlyList<PluginBuildDiagnostic> Diagnostics);

/// <summary>UI projection over the shared session services. Does not own a second profile or production runtime.</summary>
internal sealed class PluginManagementServices
{
    internal IPluginProfileStore ProfileStore { get; }
    internal IPluginCompilationService Compiler { get; }
    internal IPluginInstallationInventory Inventory { get; }
    internal string PluginDirectory { get; }
    internal MarketplaceSession? Marketplace { get; init; }
    internal LocalTaggerModelStore? LocalTaggerModels { get; init; }
    internal Func<IReadOnlyList<PluginWorkerSnapshot>>? GetWorkerSnapshots { get; init; }
    internal Func<IReadOnlyList<PluginProductionWorkerSnapshot>>? GetProductionWorkerSnapshots { get; init; }
    internal Func<string, Task>? RetryProductionWorkerAsync { get; init; }
    internal Func<int>? GetSharedPluginsPerWorker { get; init; }
    internal Func<IReadOnlyList<MeowChan.Rules.MediaRuleScope>>? GetRuleScopes { get; init; }
    /// <summary>Session evidence that the plugin's exact running build (plugin ID, execution revision) failed with sdk-mismatch.</summary>
    internal Func<string, string, bool>? HasSdkMismatch { get; init; }
    internal Func<string, bool, long, CancellationToken, Task<PluginProfileSnapshot>> SetPluginEnabledAsync { get; init; }
    internal Func<string, string, bool, long, CancellationToken, Task<SourceToggleResult>>? SetSourceEnabledAsync { get; init; }
    internal Func<string, string, bool?>? GetSourceSiteEnabled { get; init; }
    internal Func<PluginArtifact, CancellationToken, Task<PluginDescription>> DescribeTestAsync { get; }
    internal Func<PluginArtifact, PluginConfiguration, CancellationToken, Task<IPluginWorkerClient>> StartTestWorkerAsync { get; }
    internal Func<PluginDescription, string, IPluginWorkerClient, PluginOperationContext, CancellationToken, Task<object>> ProbeAsync { get; }

    internal PluginManagementServices(IPluginProfileStore profileStore, IPluginCompilationService compiler,
        IPluginInstallationInventory inventory, string pluginDirectory,
        Func<PluginArtifact, CancellationToken, Task<PluginDescription>> describeTest,
        Func<PluginArtifact, PluginConfiguration, CancellationToken, Task<IPluginWorkerClient>> startTestWorker,
        Func<PluginDescription, string, IPluginWorkerClient, PluginOperationContext, CancellationToken, Task<object>> probe)
    {
        ProfileStore = profileStore; Compiler = compiler; Inventory = inventory; PluginDirectory = pluginDirectory;
        SetPluginEnabledAsync = profileStore.SetEnabledAsync;
        DescribeTestAsync = describeTest; StartTestWorkerAsync = startTestWorker; ProbeAsync = probe;
    }

    internal Task<PluginCatalogSnapshot> ReadCatalogAsync(CancellationToken cancellationToken) =>
        Task.Run(() => ReadCatalogCoreAsync(cancellationToken), cancellationToken);

    private async Task<PluginCatalogSnapshot> ReadCatalogCoreAsync(CancellationToken cancellationToken)
    {
        using var measurement = MeowChan.Diagnostics.PerformanceDiagnostics.Measure("ui.plugins.catalog.read");
        PluginProfileSnapshot profile;
        using (MeowChan.Diagnostics.PerformanceDiagnostics.Measure("ui.plugins.profile.read"))
            profile = await ProfileStore.ReadAsync(cancellationToken).ConfigureAwait(false);
        BundledCandidateRepairPreview? repairs = null;
        if (profile.Plugins.Any(plugin => plugin.Active is null && plugin.SelectedCandidateId is not null))
        {
            try { repairs = await ProfileStore.PreviewBundledRepairsAsync(cancellationToken).ConfigureAwait(false); }
            catch (NotSupportedException) { } // An older store adapter cannot offer a review.
        }
        PluginInventory inventory;
        using (MeowChan.Diagnostics.PerformanceDiagnostics.Measure("ui.plugins.inventory.scan"))
            inventory = await Inventory.ScanAsync(PluginDirectory, cancellationToken).ConfigureAwait(false);
        var installedById = inventory.Candidates.ToLookup(item => item.CandidateId, StringComparer.Ordinal);
        List<PluginCatalogEntry> entries = new();
        HashSet<string> seen = new(StringComparer.Ordinal);
        // A bundled identity that a delivered family plugin replaced is history, not a plugin to manage or repair.
        IReadOnlySet<string> superseded = SupersededBundledPlugins.InProfile(profile, ChanSourceFamilies.Successors);
        foreach (PluginActivationSnapshot plugin in profile.Plugins.Where(plugin => !superseded.Contains(plugin.PluginId)))
        {
            BundledChangeOffer? review = repairs is null ? null : BundledChangeOffer.Find(repairs, profile.Revision, plugin);
            int firstEntry = entries.Count;
            foreach (PluginCandidateSnapshot candidate in plugin.Candidates)
            {
                PluginInstallationCandidate? installed = installedById[candidate.CandidateId].FirstOrDefault();
                // LastGood and repair anchors can retain files from earlier installations. Show an
                // absent file only if the running release or the next startup still relies on it.
                if (!candidate.IsPresent && installed is null && !plugin.UsesCandidateFile(candidate.CandidateId)) continue;
                entries.Add(new(candidate.CandidateId, plugin.PluginId, candidate.CandidateId,
                    installed?.Kind == PluginCandidateKind.Source ? installed.Path : candidate.CandidatePath is { } candidatePath && Path.GetExtension(candidatePath).Equals(".cs", StringComparison.OrdinalIgnoreCase) ? candidatePath : null,
                    candidate.Description ?? plugin.Active?.Description ?? plugin.LastGood?.Description,
                    plugin, candidate, installed?.Diagnostics ?? Array.Empty<PluginBuildDiagnostic>(), installed?.Path) { ChangeReview = review });
                seen.Add(candidate.CandidateId);
            }
            if (entries.Count == firstEntry)
                entries.Add(new("plugin:" + plugin.PluginId, plugin.PluginId, plugin.StartupCandidateId, null,
                    plugin.Active?.Description ?? plugin.LastGood?.Description, plugin, null, Array.Empty<PluginBuildDiagnostic>()) { ChangeReview = review });
        }
        foreach (PluginInstallationCandidate candidate in inventory.Candidates.Where(item => !seen.Contains(item.CandidateId)))
            entries.Add(new(candidate.CandidateId, null, candidate.CandidateId,
                candidate.Kind == PluginCandidateKind.Source ? candidate.Path : null, null, null, null, candidate.Diagnostics, candidate.Path));
        return new(profile, entries.OrderBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(entry => entry.Key, StringComparer.Ordinal).ToArray(), inventory.Diagnostics);
    }
}

internal sealed class PluginConfigurationDraft
{
    internal string CandidateId { get; }
    internal long ExpectedRevision { get; }
    internal PluginDescription Description { get; }
    internal PluginSettingsDraft Plugin { get; }
    internal IReadOnlyDictionary<string, PluginSettingsDraft> Sources { get; }
    private bool _migrationAcknowledged;
    internal IReadOnlyList<ValidationIssue> RemovedSettings { get; }
    internal bool NeedsMigrationAcknowledgement => RemovedSettings.Count > 0 && !_migrationAcknowledged;
    internal void AcknowledgeMigration()
    {
        _migrationAcknowledged = true; Plugin.AcknowledgeRemovedFields();
        foreach (PluginSettingsDraft draft in Sources.Values) draft.AcknowledgeRemovedFields();
    }
    internal long EditGeneration => Plugin.EditGeneration + Sources.Values.Sum(draft => draft.EditGeneration);
    internal bool HasDiscardableChanges => _migrationAcknowledged || Plugin.HasDiscardableChanges || Sources.Values.Any(draft => draft.HasDiscardableChanges);
    internal bool Dirty => _migrationAcknowledged || Plugin.Dirty || Sources.Values.Any(draft => draft.Dirty);
    internal PluginConfigurationDraft(PluginCatalogEntry entry, long revision)
    {
        CandidateId = entry.CandidateId!; ExpectedRevision = revision; Description = entry.PinnedRelease?.Description ?? entry.Description!;
        PluginConfiguration? saved = entry.EditableRelease?.Configuration;
        RemovedSettings = PluginSettingsMigration.Migrate(entry.EditableRelease, Description).Issues
            .Where(issue => issue.Code is "removed_setting" or "removed_source").ToArray();
        Plugin = new(Description.Settings, SettingScope.Plugin, saved?.PluginSettings);
        Sources = Description.Sources.ToDictionary(source => source.SourceId,
            source => new PluginSettingsDraft(source.Settings, SettingScope.Source, saved?.SourceSettings.GetValueOrDefault(source.SourceId)), StringComparer.Ordinal);
    }
    internal PluginConfiguration Configuration(out IReadOnlyList<PluginConfigurationFieldError> errors)
    {
        SettingsSnapshot plugin = Plugin.Snapshot(out IReadOnlyList<FieldValidationError> pluginErrors);
        List<PluginConfigurationFieldError> all = new(pluginErrors.Select(error => new PluginConfigurationFieldError(string.Empty, error)));
        if (NeedsMigrationAcknowledgement) all.AddRange(RemovedSettings.Select(issue => new PluginConfigurationFieldError(string.Empty, new FieldValidationError(string.Empty, issue.Code, issue.Path + ": " + issue.Message))));
        Dictionary<string, SettingsSnapshot> sources = new(StringComparer.Ordinal);
        foreach ((string source, PluginSettingsDraft draft) in Sources)
        {
            SettingsSnapshot settings = draft.Snapshot(out IReadOnlyList<FieldValidationError> sourceErrors);
            sources[source] = PluginSettingsMigration.WithDefaults(draft.Schema, settings);
            all.AddRange(sourceErrors.Select(error => new PluginConfigurationFieldError(source, error)));
        }
        errors = all;
        // The worker must validate the same effective values that the profile store persists.
        return new("draft-" + Guid.NewGuid().ToString("N"), PluginSettingsMigration.WithDefaults(Description.Settings, plugin), sources);
    }
}
