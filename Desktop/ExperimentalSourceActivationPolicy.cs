using System;
using System.Collections.Generic;

namespace MeowChan.Desktop;

/// <summary>Host-owned identities for the explicit experimental-source activation flow.</summary>
internal static class ExperimentalSourceActivationPolicy
{
    private static readonly IReadOnlyDictionary<string, string> Sources = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["meowchan.source.kohlchan"] = "kohlchan",
        ["meowchan.source.wizchan"] = "wizchan",
        ["meowchan.source.endchan"] = "endchan",
        ["meowchan.source.leftypol"] = "leftypol",
        ["meowchan.source.2ch"] = "2ch",
        ["meowchan.source.uboachan"] = "uboachan",
        ["meowchan.source.zzzchan"] = "zzzchan",
        ["meowchan.source.sushichan"] = "sushichan",
        // Bundled 1.0.3 imageboard adapters are MeowChan-maintained experimental
        // sources too. Keep them opt-in even though they live under Examples in
        // the repository; that path is a build layout, not a product tier.
        ["meowchan.source.sevenchan"] = "sevenchan",
        ["meowchan.source.bbwchan"] = "bbwchan",
        ["meowchan.source.eightchanmoe"] = "eightchanmoe",
        ["meowchan.source.fchan"] = "fchan",
        ["meowchan.source.capybarachan"] = "capybarachan"
    };

    // Engine-family plugins (one plugin, several sites): the experimental sites of each family.
    // Each site has its own switch (ChanSiteSwitches). Profiles using bundled defaults start with these sites on.
    private static readonly IReadOnlyDictionary<string, string[]> FamilySources = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        [ChanSourceFamilies.Vichan] = ["leftypol", "sushichan", "uboachan", "wizchan", "dobrochan"],
        [ChanSourceFamilies.Jschan] = ["zzzchan"],
        [ChanSourceFamilies.ExperimentalImageboards] = [.. ChanSourceFamilies.NewProfileOnlySources]
    };

    // Strict provider-integrity checks are configured per source independently of maturity.
    internal static bool IsStrictExperimentalSource(string pluginOwnerId, string sourceId) =>
        IsEligible(pluginOwnerId, sourceId) && (pluginOwnerId == ChanSourceFamilies.ExperimentalImageboards
            || sourceId is "2ch" or "uboachan" or "zzzchan" or "sushichan" or "dobrochan");

    internal static bool RequestsMismatchPermission(string pluginOwnerId, string sourceId) =>
        IsEligible(pluginOwnerId, sourceId) && !IsStrictExperimentalSource(pluginOwnerId, sourceId);

    internal static bool IsDisabledByDefault(string pluginId) => Sources.ContainsKey(pluginId);

    internal static bool InitiallyEnabled(string pluginId) => !IsDisabledByDefault(pluginId);

    internal static bool IsEligible(string pluginOwnerId, string sourceId) =>
        Sources.TryGetValue(pluginOwnerId, out string? expectedSource) && expectedSource == sourceId
        || pluginOwnerId == "meowchan.source.endchan" && sourceId == "magrathea"
        || FamilySources.TryGetValue(pluginOwnerId, out string[]? family) && Array.IndexOf(family, sourceId) >= 0;
}
