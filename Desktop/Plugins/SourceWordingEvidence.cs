using System;
using System.Collections.Generic;
using System.Linq;
using MeowChan.PluginSdk;

namespace MeowChan.Desktop.Plugins;

/// <summary>
/// Host-owned presentation evidence for the five bundled 1.0.3 Chan adapters.
/// The exact complete-description hashes (SDK 1.2.0 descriptions) prevent a changed local candidate from inheriting the tier.
/// This wording confers neither operator approval nor execution authority.
/// </summary>
internal static class SourceWordingEvidence
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PluginDescription, DisplayCache> Display = new();
    private sealed class DisplayCache
    {
        public DisplayCache() { }
        internal readonly System.Collections.Concurrent.ConcurrentDictionary<string, IReadOnlyList<SourceWordingClassification>> Builds = new(StringComparer.Ordinal);
    }

    private sealed record BundledChanSource(string SourceId, string DescriptionSha256);

    private static readonly IReadOnlyDictionary<string, BundledChanSource> BundledChanSources =
        new Dictionary<string, BundledChanSource>(StringComparer.Ordinal)
        {
            ["meowchan.source.sevenchan"] = new("sevenchan",
                "9a721ffa615f1bbb96699adf00fcd006891292bfe22f6012e59b267b0dc9f7bd"),
            ["meowchan.source.bbwchan"] = new("bbwchan",
                "f8313d9836d76ef7913355680ed03f38cd921c9db13595132c3bc99b51a143db"),
            ["meowchan.source.eightchanmoe"] = new("eightchanmoe",
                "136f5f6add2f8fb907771b79e7f1b92e5b7ebf7f4a4df417351037e17f08a077"),
            ["meowchan.source.fchan"] = new("fchan",
                "10b8d150acb04e8b5b8651227eb0aab15dc9183fde8b7b6e311d1ee1edab0d6c"),
            ["meowchan.source.capybarachan"] = new("capybarachan",
                "1c0b6c6ec7c148c8504707946a27426365249ab6b1523a038d4f8db1c8afede7")
        };

    internal static IReadOnlyList<SourceWordingMaintenanceEvidence> Maintenance(
        PluginDescription? description, string? executionRevision)
    {
        if (description is null || !IsExactBundledDescription(description, out BundledChanSource bundled) ||
            string.IsNullOrWhiteSpace(executionRevision)) return Array.Empty<SourceWordingMaintenanceEvidence>();

        return description.Sources
            .Where(source => string.Equals(source.SourceId, bundled.SourceId, StringComparison.Ordinal))
            .Select(source => new SourceWordingMaintenanceEvidence(
                description.PluginId, source.SourceId, executionRevision,
                SourceWording.DescriptionFingerprint(description), SourceWordingMaintenance.MeowChan))
            .ToArray();
    }

    internal static SourceWordingClassification Classify(PluginDescription description,
        SourceDescription source, string? executionRevision) =>
        SourceWording.Classify(description, source, executionRevision,
            Maintenance(description, executionRevision));

    /// <summary>
    /// Production display projection. Unknown origins remain unknown; only explicit host evidence
    /// may say Third-party.
    /// </summary>
    internal static IReadOnlyList<SourceWordingClassification> DisplayClassifications(
        PluginDescription? description, string? executionRevision)
    {
        if (description is null) return Array.Empty<SourceWordingClassification>();
        return Display.GetOrCreateValue(description).Builds.GetOrAdd(executionRevision ?? string.Empty, _ =>
        {
            IReadOnlyList<SourceWordingMaintenanceEvidence> maintenance = Maintenance(description, executionRevision);
            return description.Sources.Select(source => SourceWording.Classify(description, source,
                executionRevision, maintenance)).ToArray();
        });
    }

    private static bool IsExactBundledDescription(PluginDescription? description, out BundledChanSource bundled)
    {
        bundled = null!;
        if (description is null || !BundledChanSources.TryGetValue(description.PluginId, out bundled!))
            return false;
        try
        {
            return SourceWording.DescriptionFingerprint(description) == bundled.DescriptionSha256;
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
    }
}
