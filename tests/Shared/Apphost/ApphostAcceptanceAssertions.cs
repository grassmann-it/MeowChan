using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MeowChan.PluginHost.Activation;
using MeowChan.PluginHost.Configuration;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginSdk;

namespace MeowChan.Desktop;

// Shared test oracles: compiled into the Debug apphost or the external test executables, never Release MeowChan.
internal static class ApphostAcceptanceAssertions
{
    // Exact delivery inventory: 13 chan plugins serving 48 chan sources,
    // five post-search bundles serving nine Booru sites, and five filters.
    internal static readonly string[] ApphostBundledPluginIds =
    {
        "meowchan.official.4chan", "meowchan.official.8kun", "meowchan.official.danbooru",
        "meowchan.official.e621", "meowchan.official.gelbooru02", "meowchan.official.moebooru", "meowchan.official.philomena",
        "meowchan.source.vichan", "meowchan.source.kohlchan",
        "meowchan.source.endchan", "meowchan.example.image-dimensions", "meowchan.filter.file-rules",
        "meowchan.filter.hash-blocklist", "meowchan.filter.animation-format", "meowchan.filter.png-metadata",
        "meowchan.source.2ch", "meowchan.source.jschan", "meowchan.source.experimentalimageboards", "meowchan.source.sevenchan",
        "meowchan.source.bbwchan", "meowchan.source.capybarachan", "meowchan.source.eightchanmoe", "meowchan.source.fchan",
    };
    // Family plugins are on by default. Per-site choices depend on the profile.
    internal static readonly string[] ApphostDefaultOffPluginIds =
    {
        "meowchan.source.kohlchan", "meowchan.source.endchan", "meowchan.source.2ch", "meowchan.source.sevenchan",
        "meowchan.source.bbwchan", "meowchan.source.eightchanmoe", "meowchan.source.fchan", "meowchan.source.capybarachan",
    };
    internal static readonly string[] ApphostChanSourceIds =
    {
        "2ch", "39chan", "4chan", "8kun", "alogs", "anthro",
        "arisuchan", "averi", "bandada", "bbwchan", "capybarachan", "cuatrochan",
        "diochan", "dobrochan", "eightchanmoe", "endchan", "erischan", "fchan",
        "fourchonme", "gnfos", "heolkek", "induschan", "junkuchan", "kissu",
        "kohlchan", "lainchan", "leftypol", "magrathea", "marzichan", "mintboard",
        "netherchan", "nichan", "ourchan", "ponyville", "qa2triots", "rainchan",
        "sevenchan", "smuglo", "sportschan", "sushichan", "thesquarty", "tvchan",
        "uboachan", "wapchan", "wired7", "wizchan", "ziemniachan", "zzzchan"
    };

    private static readonly IReadOnlyDictionary<string, string[]> ApphostBooruSources = new Dictionary<string, string[]>
    {
        ["meowchan.official.danbooru"] = ["danbooru", "aibooru"],
        ["meowchan.official.e621"] = ["e621", "e926"],
        ["meowchan.official.gelbooru02"] = ["safebooruorg", "gelbooru"],
        ["meowchan.official.moebooru"] = ["konachan", "yandere"],
        ["meowchan.official.philomena"] = ["derpibooru"]
    };

    internal static bool ApphostFixturePluginEnabled(string id) =>
        !ApphostDefaultOffPluginIds.Contains(id, StringComparer.Ordinal)
        || id is "meowchan.source.kohlchan" or "meowchan.source.endchan";

    /// <summary>The plugin that serves a delivered chan source: its family for a family site, else its own plugin.</summary>
    internal static string ApphostSourceOwner(string sourceId) => sourceId == "dobrochan" ? ChanSourceFamilies.Vichan
        : ChanSourceFamilies.NewProfileOnlySources.Contains(sourceId) ? ChanSourceFamilies.ExperimentalImageboards
        : sourceId == "magrathea" ? "meowchan.source.endchan"
        : ChanSourceFamilies.Replaced.FirstOrDefault(pair => pair.Value.SourceId == sourceId).Value.Family ?? "meowchan.source." + sourceId;

    internal static void RequireApphostBundledInventory(PluginSession plugins, PluginProfileSnapshot installed,
        string? deliveredPluginDirectory = null)
    {
        RequireWorkflow(installed.Plugins.Select(plugin => plugin.PluginId).Order().SequenceEqual(ApphostBundledPluginIds.Order()),
            "Delivered plugin identity inventory differs.");
        if (deliveredPluginDirectory is not null)
        {
            var manifests = Directory.EnumerateFiles(deliveredPluginDirectory)
                .Where(path => path.EndsWith(".plugin.json", StringComparison.OrdinalIgnoreCase));
            var candidatePaths = installed.Plugins.SelectMany(plugin => plugin.Candidates).Select(candidate => candidate.CandidatePath);
            RequireWorkflow(candidatePaths.Order(StringComparer.Ordinal).SequenceEqual(manifests.Order(StringComparer.Ordinal), StringComparer.Ordinal),
                "Delivered manifest inventory differs from the installed candidate paths.");
        }
        RequireWorkflow(plugins.Sources.Select(source => source.Name).Order().SequenceEqual(ApphostChanSourceIds),
            "Delivered chan source inventory differs.");
        RequireWorkflow(plugins.BooruSources.Keys.Order().SequenceEqual(ApphostBooruSources.Values.SelectMany(ids => ids).Order()),
            "Delivered Booru source inventory differs.");
        foreach (var plugin in installed.Plugins)
        {
            if (deliveredPluginDirectory is not null)
                RequireWorkflow(plugin.Candidates is [{ IsPresent: true, Problem: null } candidate]
                    && candidate.CandidateId == plugin.Active?.CandidateId, "Delivered candidate differs: " + plugin.PluginId);
            var description = plugin.Active?.Description;
            RequireWorkflow(description != null, "Delivered declaration unavailable: " + plugin.PluginId);
            RequireWorkflow(description!.DeclarationStatus != PluginDeclarationStatus.Blocked,
                "Delivered declaration is blocked: " + plugin.PluginId);
            if (ApphostBooruSources.TryGetValue(plugin.PluginId, out string[]? ids))
                RequireWorkflow(description.Sources.Select(source => source.SourceId).Order().SequenceEqual(ids.Order())
                    && description.Sources.All(source => source.Capabilities.HasFlag(SourceCapabilities.PostSearch))
                    && description.Filters.Count == 0, "Delivered Booru declaration differs: " + plugin.PluginId);
            else if (plugin.PluginId.StartsWith("meowchan.filter.", StringComparison.Ordinal) || plugin.PluginId == "meowchan.example.image-dimensions")
                RequireWorkflow(description.Sources.Count == 0 && description.Filters.Count == 1, "Delivered filter declaration differs.");
            else
                RequireWorkflow((ChanSourceFamilies.IsFamily(plugin.PluginId) ? description.Sources.Count > 1 || plugin.PluginId == ChanSourceFamilies.Jschan
                        : plugin.PluginId == "meowchan.source.endchan" ? description.Sources.Count == 2 : description.Sources.Count == 1) && description.Sources.Count > 0
                    && description.Sources.All(source => !source.Capabilities.HasFlag(SourceCapabilities.PostSearch))
                    && description.Filters.Count == 0, "Delivered chan declaration differs.");
        }
    }

    internal static void RequireAuthorStartupState(PluginProfileSnapshot installed, IReadOnlyList<string> warnings, bool isPaused, string phase)
    {
        RequireWorkflow(isPaused, "Source activation startup is not paused.");
        RequireWorkflow(phase is "install" or "acquire" or "offline", "Unknown author startup phase.");
        const string selectedAdvisory = "Multiple candidates exist; the selected candidate is retained.";
        string[] authorIds = { ChanSourceFamilies.Vichan, "meowchan.example.image-dimensions" };
        List<string> expectedWarnings = new();
        foreach (var plugin in installed.Plugins)
        {
            RequireWorkflow(plugin.Enabled == ApphostFixturePluginEnabled(plugin.PluginId) && plugin.Active != null, "Source activation inventory is unavailable: " + plugin.PluginId);
            if (phase != "install" && authorIds.Contains(plugin.PluginId, StringComparer.Ordinal))
            {
                RequireWorkflow(plugin.Problem == selectedAdvisory && plugin.SelectedCandidateId == plugin.Active!.CandidateId
                    && plugin.Pending == null && plugin.Candidates.Count == 2
                    && plugin.Candidates.All(candidate => candidate.IsPresent && candidate.Problem == null),
                    "Author selection advisory/state differs: " + plugin.PluginId);
                expectedWarnings.Add(plugin.Active!.Description.Name + ": " + selectedAdvisory);
            }
            else RequireWorkflow(plugin.Problem == null, "Unexpected author startup problem: " + plugin.PluginId + ": " + plugin.Problem);
        }
        RequireWorkflow(phase == "install" || expectedWarnings.Count == 2
            && authorIds.All(id => installed.Plugins.Count(plugin => plugin.PluginId == id) == 1), "Both explicitly selected author candidates must be present.");
        RequireWorkflow(warnings.OrderBy(value => value, StringComparer.Ordinal).SequenceEqual(expectedWarnings.OrderBy(value => value, StringComparer.Ordinal)),
            "Author startup warning inventory differs: " + string.Join(" | ", warnings));
    }
    private static void RequireWorkflow(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
