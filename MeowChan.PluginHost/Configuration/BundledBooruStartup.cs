using MeowChan.PluginHost.Activation;
using MeowChan.PluginSdk;

namespace MeowChan.PluginHost.Configuration;

internal static class BundledBooruStartup
{
    private static readonly Dictionary<string, string> Slots = new(StringComparer.Ordinal)
    {
        ["meowchan.official.danbooru"] = BundledCandidateMigration.Slot("MeowChan.Plugin.Danbooru.plugin.json"),
        ["meowchan.official.e621"] = BundledCandidateMigration.Slot("MeowChan.Plugin.E621.plugin.json"),
        ["meowchan.official.gelbooru02"] = BundledCandidateMigration.Slot("MeowChan.Plugin.Gelbooru02.plugin.json"),
        ["meowchan.official.moebooru"] = BundledCandidateMigration.Slot("MeowChan.Plugin.Moebooru.plugin.json"),
        ["meowchan.official.philomena"] = BundledCandidateMigration.Slot("MeowChan.Plugin.Philomena.plugin.json")
    };

    internal static bool IsFamily(string pluginId) => Slots.ContainsKey(pluginId);

    internal sealed record Update(PluginConfiguration Configuration, string? AddedSource);

    internal static Update? Plan(BundledProfileDocument document, PluginActivationSnapshot plugin,
        PluginCandidateSnapshot target, PreReplacementBasis previous, BundledRepairBinding? binding,
        IReadOnlyList<DeliveredCandidateProvenance>? currentDelivery, IReadOnlyList<PluginCandidateObservation> startup)
    {
        if (!plugin.Enabled || plugin.Pinned is not null || plugin.SelectedCandidateId is null ||
            previous.Release is not { } prior || previous.Provenance is not { } oldProof ||
            !Slots.TryGetValue(plugin.PluginId, out string? slot) || oldProof.SlotId != slot ||
            target is not { IsPresent: true, Problem: null, Artifact: { } artifact, Description: { } description } ||
            (plugin.Active ?? plugin.LastGood) is not { } established ||
            established.CandidateId != prior.CandidateId || established.ExecutionRevision != prior.ExecutionRevision ||
            !BundledCandidateMigration.Matches(oldProof, established.Artifact, established.Description) ||
            plugin.Pending is { } pending && (pending.CandidateId != prior.CandidateId || pending.ExecutionRevision != prior.ExecutionRevision) ||
            target.CandidateId == prior.CandidateId && artifact.ExecutionRevision == prior.ExecutionRevision) return null;

        // A reviewed target can supply the prior basis only after that exact target activated.
        if (binding is null ? plugin.SelectedCandidateId != prior.CandidateId :
            binding.SlotId != slot || binding.TargetCandidateId != prior.CandidateId ||
            binding.TargetExecutionRevision != prior.ExecutionRevision) return null;

        if (currentDelivery?.Where(proof => proof.SlotId == slot).ToArray() is not { Length: 1 } proofs ||
            !BundledCandidateMigration.Matches(proofs[0], target) ||
            BundledCandidateMigration.HasOwnerConflict(document.Profile, plugin.PluginId, description) ||
            startup.Any(other => other.PluginId != plugin.PluginId && other.Description is { } otherDescription &&
                description.Sources.Any(source => otherDescription.Sources.Any(item => item.SourceId == source.SourceId)))) return null;

        PluginDescription before = prior.Description;
        if (before.Author != "MeowChan" || description.Author != before.Author || !Same(before.AuthorUrl, description.AuthorUrl) ||
            !Version.TryParse(before.PluginVersion, out Version? oldVersion) ||
            !Version.TryParse(description.PluginVersion, out Version? newVersion) || newVersion < oldVersion ||
            before.SdkVersion != description.SdkVersion &&
                (!BundledCandidateMigration.IsSupportedSdkUpgrade(before.SdkVersion, description.SdkVersion) ||
                    BundledCandidateMigration.HasAcceptedSdk(document, plugin.PluginId, description.SdkVersion)) ||
            !SourceOnly(before) || !SourceOnly(description)) return null;

        // Moving the same executable does not transfer rights to different code. Updates that
        // change it must have no filter grants or size/MD5 exceptions to inherit.
        bool identical = BundledCandidateMigration.SameExecutableAndDescription(prior, target);
        if (!identical && BundledCandidateMigration.HasInheritedRights(document, plugin, target, changed: true)) return null;

        string? added = BundledBooruFamilyExpansion.AddedSource(slot, before, description);
        PluginConfiguration configuration = prior.Configuration;
        if (added is not null)
        {
            if (BundledBooruFamilyExpansion.HasPriorAuthority(document, added)) return null;
            // The recognized addition has an empty schema. Retain all of the existing settings.
            Dictionary<string, SettingsSnapshot> sources = new(configuration.SourceSettings, StringComparer.Ordinal)
            {
                [added] = new(description.Sources.Single(source => source.SourceId == added).Settings.Version, [])
            };
            configuration = configuration with { SourceSettings = sources };
        }
        else if (!SameSourcesAndSettings(before, description)) return null;

        return SdkValidation.ValidateConfiguration(description, configuration).Count == 0 ? new(configuration, added) : null;
    }

    private static bool SourceOnly(PluginDescription description) => description.DeclarationStatus == PluginDeclarationStatus.Available &&
        description.Filters.Count == 0 && description.Taggers is not { Count: > 0 } && description.Sources.Count != 0 &&
        description.Sources.All(source => source.Capabilities.HasFlag(SourceCapabilities.PostSearch) && source.Routes.Count == 0);

    private static bool SameSourcesAndSettings(PluginDescription before, PluginDescription next)
    {
        if (before.Sources.Count != next.Sources.Count) return false;
        // Compare both ways so each existing source retains exactly its effective access.
        // Normalize the forward SDK step and the two equivalent forms of no taggers.
        next = next with { SdkVersion = before.SdkVersion, Taggers = before.Taggers };
        return BundledCandidateMigration.IsNonWideningDescriptionChange(before, next) &&
            BundledCandidateMigration.IsNonWideningDescriptionChange(next, before);
    }

    private static bool Same<T>(T before, T after) => SdkJson.Serialize(before).AsSpan().SequenceEqual(SdkJson.Serialize(after));
}
