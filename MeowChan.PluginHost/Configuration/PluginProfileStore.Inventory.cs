using MeowChan.PluginHost.Activation;

namespace MeowChan.PluginHost.Configuration;

public sealed partial class PluginProfileStore
{
    private static Dictionary<string, string> CandidateOwners(PluginProfileSnapshot state, IReadOnlyList<DeliveredCandidateProvenance> history)
    {
        var owners = state.Plugins.SelectMany(plugin => plugin.Candidates)
            .ToDictionary(candidate => candidate.CandidateId, candidate => candidate.PluginId, StringComparer.Ordinal);
        var plugins = state.Plugins.Select(plugin => plugin.PluginId).ToHashSet(StringComparer.Ordinal);
        // A retired manifest path still belongs to the plugin that shipped it if the file reappears.
        foreach (var proof in history)
            if (plugins.Contains(proof.PluginId)) owners.TryAdd(proof.CandidateId, proof.PluginId);
        return owners;
    }

    private static PluginActivationSnapshot RetireMissingCandidates(PluginActivationSnapshot plugin, BundledRepairBinding? binding,
        ILookup<string, DeliveredCandidateProvenance> history, IReadOnlyList<DeliveredCandidateProvenance>? current)
    {
        if (plugin.Active is not { } active || current?.FirstOrDefault(proof => proof.CandidateId == active.CandidateId &&
            proof.PluginId == plugin.PluginId && proof.ExecutionRevision == active.ExecutionRevision) is not { } delivery) return plugin;

        bool Keep(PluginCandidateSnapshot candidate)
        {
            string id = candidate.CandidateId;
            if (candidate.IsPresent || id == plugin.SelectedCandidateId || id == active.CandidateId ||
                id == plugin.LastGood?.CandidateId || id == plugin.Pending?.CandidateId || id == plugin.Pinned?.CandidateId ||
                id == plugin.InstalledBuildDraft?.CandidateId || id == plugin.ExplicitlySelectedBuild?.CandidateId ||
                id == binding?.OriginalRelease?.CandidateId || id == binding?.TargetCandidateId) return true;
            // Only retire obsolete paths of this proven bundle. Local files and ambiguous ownership
            // retain their original inventory record, even when they have the same filename.
            var proofs = history[id];
            return !proofs.Any(proof => BundledCandidateMigration.Matches(proof, candidate)) ||
                proofs.Any(proof => proof.SlotId != delivery.SlotId || proof.PluginId != plugin.PluginId);
        }

        return plugin with { Candidates = plugin.Candidates.Where(Keep).ToArray() };
    }

    private static IReadOnlyList<DeliveredCandidateProvenance> RetainProvenance(BundledProfileDocument document,
        IReadOnlyList<PluginCandidateObservation> observations)
    {
        var evidence = document.Provenance;
        var revisions = document.Profile.RetainedExecutionRevisions.ToHashSet(StringComparer.Ordinal);
        foreach (var plugin in document.Profile.Plugins)
        {
            if (plugin.InstalledBuildDraft is { } draft) revisions.Add(draft.ExecutionRevision);
            if (plugin.ExplicitlySelectedBuild?.Artifact is { } selected) revisions.Add(selected.ExecutionRevision);
            if (plugin.UnconfiguredInstalledBuild is { } installed) revisions.Add(installed.ExecutionRevision);
        }
        foreach (var binding in document.Bindings)
        {
            revisions.Add(binding.OldExecutionRevision);
            revisions.Add(binding.TargetExecutionRevision);
        }
        foreach (var observation in observations)
            if (observation.Artifact is { } artifact) revisions.Add(artifact.ExecutionRevision);

        // Even without a retained release, startup distinguishes a known delivered path with
        // one execution from an ambiguous path with multiple executions. Preserve both facts.
        var witnesses = evidence.GroupBy(proof => (proof.CandidateId, proof.PluginId))
            .SelectMany(group => group.Take(2)).ToHashSet();
        return evidence.Where(proof => revisions.Contains(proof.ExecutionRevision) || witnesses.Contains(proof)).ToArray();
    }
}
