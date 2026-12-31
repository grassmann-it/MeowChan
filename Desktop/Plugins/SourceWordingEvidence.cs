using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using MeowChan.PluginHost.Compilation;
using MeowChan.PluginHost.Configuration;
using MeowChan.PluginHost.Installation;
using MeowChan.PluginSdk;

namespace MeowChan.Desktop.Plugins;

/// <summary>Verified identity of one prebuilt bundle manifest from the shipped plugin slot.</summary>
internal sealed record DeliveredBundleIdentity(string ManifestName, string SlotId,
    string CandidateId, string ManifestPath, string ExecutionRevision, string AssemblySha256);

/// <summary>
/// Host-owned presentation evidence for bundled source adapters, bound to the exact shipped manifest
/// execution revision, delivered slot identity and complete SDK 1.2.0 description SHA-256.
/// Stale, local, ambiguous or changed candidates fail closed to their own raw declarations.
/// This wording confers neither operator approval nor execution or media-integrity authority.
/// </summary>
internal static class SourceWordingEvidence
{
    private const int MaximumManifestBytes = 1024 * 1024;
    private static readonly ConditionalWeakTable<PluginDescription, DisplayCache> Display = new();
    private static readonly ConcurrentDictionary<string, DeliveredBundleIdentity?> ShippedBundles = new(StringComparer.Ordinal);

    private sealed class DisplayCache
    {
        public DisplayCache() { }
        internal readonly ConcurrentDictionary<string, IReadOnlyList<SourceWordingClassification>> Builds = new(StringComparer.Ordinal);
    }

    private sealed record BundledSourceRule(SourceWordingMaintenance Maintenance,
        SourceWordingMaturity? MaturityOverride = null, string? MaturityHintKey = null);

    private sealed record BundledPluginEntry(string ManifestName, string DescriptionSha256,
        IReadOnlyDictionary<string, BundledSourceRule> Sources);

    private static IReadOnlyDictionary<string, BundledSourceRule> Rules(
        params (string SourceId, BundledSourceRule Rule)[] entries)
    {
        Dictionary<string, BundledSourceRule> map = new(entries.Length, StringComparer.Ordinal);
        foreach ((string sourceId, BundledSourceRule rule) in entries)
            map.Add(sourceId, rule);
        return map;
    }

    // Complete-description SHA-256 hashes of the shipped SDK 1.2.0 source plugins, mapped to their
    // manifest slot and audited per-source display maturity (2026-12-08 release decision).
    // 4chan, 8kun and Lainchan intentionally carry no maturity override and stay unlabelled.
    private static readonly IReadOnlyDictionary<string, BundledPluginEntry> BundledPlugins =
        new Dictionary<string, BundledPluginEntry>(StringComparer.Ordinal)
        {
            ["meowchan.official.danbooru"] = new("MeowChan.Plugin.Danbooru.plugin.json",
                "e0a5a6878226e64379f6f40b5c04b0e19f3cbc6843d977d793cf47870d64ca23",
                Rules(
                    ("danbooru", new(SourceWordingMaintenance.MeowChan, SourceWordingMaturity.Stable)),
                    ("aibooru", new(SourceWordingMaintenance.MeowChan, SourceWordingMaturity.Stable)))),
            ["meowchan.official.e621"] = new("MeowChan.Plugin.E621.plugin.json",
                "7480210e85d310b6ae95a89f92f2ee4e52f9ec6d33f65bd772d0d259e0d79277",
                Rules(
                    ("e621", new(SourceWordingMaintenance.MeowChan, SourceWordingMaturity.Stable)),
                    ("e926", new(SourceWordingMaintenance.MeowChan, SourceWordingMaturity.Stable)))),
            ["meowchan.official.moebooru"] = new("MeowChan.Plugin.Moebooru.plugin.json",
                "fba53bca339aedb512a0821e8548ebc61a963b08400238e7f91ee0ed28119e9e",
                Rules(
                    ("konachan", new(SourceWordingMaintenance.MeowChan, SourceWordingMaturity.Beta, "sources.maturityHint.konachan")),
                    ("yandere", new(SourceWordingMaintenance.MeowChan, SourceWordingMaturity.Beta, "sources.maturityHint.yandere")))),
            ["meowchan.official.gelbooru02"] = new("MeowChan.Plugin.Gelbooru02.plugin.json",
                "a21012d31e441f605847df5d05dfb15c131245437d6652cf315cbe194de65c3b",
                Rules(
                    ("safebooruorg", new(SourceWordingMaintenance.MeowChan, SourceWordingMaturity.Beta, "sources.maturityHint.safebooruorg")),
                    ("gelbooru", new(SourceWordingMaintenance.MeowChan, SourceWordingMaturity.Beta, "sources.maturityHint.gelbooru")))),
            ["meowchan.official.philomena"] = new("MeowChan.Plugin.Philomena.plugin.json",
                "835ca3bf00b9a6626580fb8f55431cfd9efb11ec41ed088d5bc7cb81e731886f",
                Rules(
                    ("derpibooru", new(SourceWordingMaintenance.MeowChan, SourceWordingMaturity.Beta, "sources.maturityHint.derpibooru")))),
            ["meowchan.official.4chan"] = new("MeowChan.Plugin.FourChan.plugin.json",
                "736628741c923aa9a4671fd6d67b88989558f453562f69b1f1cf97b07f087c64",
                Rules(
                    ("4chan", new(SourceWordingMaintenance.MeowChan)))),
            ["meowchan.official.8kun"] = new("MeowChan.Plugin.EightKun.plugin.json",
                "064644f15175fef3334b499d4f83151e3339be35bb05b0f4aed4b53b70ca5f57",
                Rules(
                    ("8kun", new(SourceWordingMaintenance.MeowChan)))),
            ["meowchan.source.vichan"] = new("MeowChan.Plugin.VichanFamily.plugin.json",
                "890d2e7d25220393ea91346ed06620cfe23578d509e7eb834f8633a277576764",
                Rules(
                    ("lainchan", new(SourceWordingMaintenance.MeowChan)),
                    ("leftypol", new(SourceWordingMaintenance.MeowChan, SourceWordingMaturity.Experimental)),
                    ("sushichan", new(SourceWordingMaintenance.MeowChan, SourceWordingMaturity.Beta, "sources.maturityHint.sushichan")),
                    ("uboachan", new(SourceWordingMaintenance.MeowChan, SourceWordingMaturity.Beta, "sources.maturityHint.uboachan")),
                    ("wizchan", new(SourceWordingMaintenance.MeowChan, SourceWordingMaturity.Experimental)),
                    ("dobrochan", new(SourceWordingMaintenance.MeowChan, SourceWordingMaturity.Beta, "sources.maturityHint.dobrochan")))),
            ["meowchan.source.experimentalimageboards"] = new("MeowChan.Plugin.ExperimentalImageboards.plugin.json",
                "447224248eaaf11098436a1f63cd2494d1f3569f86641df94589a6b1fb3bdbdb",
                Rules(ChanSourceFamilies.NewProfileOnlySources.Select(id => (id,
                    new BundledSourceRule(SourceWordingMaintenance.MeowChan, SourceWordingMaturity.Experimental))).ToArray())),
            ["meowchan.source.jschan"] = new("MeowChan.Plugin.JschanFamily.plugin.json",
                "416abd0aba5887efbe7886172ec9e06672757ab16939d4480a49a76d1866cf69",
                Rules(
                    ("zzzchan", new(SourceWordingMaintenance.MeowChan, SourceWordingMaturity.Beta, "sources.maturityHint.zzzchan")))),
            ["meowchan.source.2ch"] = new("MeowChan.Plugin.Dvach.plugin.json",
                "d9e410cb412813f36e87cc1cdd118af9c85215bd8ce4cfc3090d00b45ff772c8",
                Rules(
                    ("2ch", new(SourceWordingMaintenance.MeowChan, SourceWordingMaturity.Experimental)))),
            ["meowchan.source.kohlchan"] = new("MeowChan.Plugin.Kohlchan.plugin.json",
                "1cbf967e04f1a066cc80cfe97124e698c0c0c24d29c4427e238ccd7b37352937",
                Rules(
                    ("kohlchan", new(SourceWordingMaintenance.MeowChan, SourceWordingMaturity.Experimental)))),
            ["meowchan.source.endchan"] = new("MeowChan.Plugin.Endchan.plugin.json",
                "b9f4909e42238f78827da389aa374fe93e50c4004e0e4dbfa97bd282a7f0794d",
                Rules(
                    ("endchan", new(SourceWordingMaintenance.MeowChan, SourceWordingMaturity.Experimental)),
                    ("magrathea", new(SourceWordingMaintenance.MeowChan, SourceWordingMaturity.Experimental)))),
            ["meowchan.source.sevenchan"] = new("MeowChan.Plugin.SevenChan.plugin.json",
                "9a721ffa615f1bbb96699adf00fcd006891292bfe22f6012e59b267b0dc9f7bd",
                Rules(
                    ("sevenchan", new(SourceWordingMaintenance.MeowChan, SourceWordingMaturity.Experimental)))),
            ["meowchan.source.bbwchan"] = new("MeowChan.Plugin.BbwChan.plugin.json",
                "f8313d9836d76ef7913355680ed03f38cd921c9db13595132c3bc99b51a143db",
                Rules(
                    ("bbwchan", new(SourceWordingMaintenance.MeowChan, SourceWordingMaturity.Beta, "sources.maturityHint.bbwchan")))),
            ["meowchan.source.eightchanmoe"] = new("MeowChan.Plugin.EightchanMoe.plugin.json",
                "136f5f6add2f8fb907771b79e7f1b92e5b7ebf7f4a4df417351037e17f08a077",
                Rules(
                    ("eightchanmoe", new(SourceWordingMaintenance.MeowChan, SourceWordingMaturity.Experimental)))),
            ["meowchan.source.fchan"] = new("MeowChan.Plugin.Fchan.plugin.json",
                "10b8d150acb04e8b5b8651227eb0aab15dc9183fde8b7b6e311d1ee1edab0d6c",
                Rules(
                    ("fchan", new(SourceWordingMaintenance.MeowChan, SourceWordingMaturity.Experimental)))),
            ["meowchan.source.capybarachan"] = new("MeowChan.Plugin.CapybaraChan.plugin.json",
                "1c0b6c6ec7c148c8504707946a27426365249ab6b1523a038d4f8db1c8afede7",
                Rules(
                    ("capybarachan", new(SourceWordingMaintenance.MeowChan, SourceWordingMaturity.Beta, "sources.maturityHint.capybarachan"))))
        };

    internal static DeliveredBundleIdentity? DeliveredBundle(string pluginId, string? shippedDirectory = null) =>
        BundledPlugins.TryGetValue(pluginId, out BundledPluginEntry? bundled)
            ? TryReadDeliveredBundle(bundled.ManifestName, shippedDirectory)
            : null;

    internal static IReadOnlyList<SourceWordingMaintenanceEvidence> Maintenance(
        PluginDescription? description, string? executionRevision,
        string? candidateId = null, string? candidatePath = null, string? shippedDirectory = null)
    {
        if (!MatchesDelivered(description, executionRevision, candidateId, candidatePath, shippedDirectory,
                out BundledPluginEntry bundled, out string descriptionSha256))
            return Array.Empty<SourceWordingMaintenanceEvidence>();

        return BuildMaintenance(description!, executionRevision!, descriptionSha256, bundled);
    }

    internal static IReadOnlyList<SourceWordingMaturityEvidence> Maturity(
        PluginDescription? description, string? executionRevision,
        string? candidateId = null, string? candidatePath = null, string? shippedDirectory = null)
    {
        if (!MatchesDelivered(description, executionRevision, candidateId, candidatePath, shippedDirectory,
                out BundledPluginEntry bundled, out string descriptionSha256))
            return Array.Empty<SourceWordingMaturityEvidence>();

        return BuildMaturity(description!, executionRevision!, descriptionSha256, bundled);
    }

    internal static SourceWordingClassification Classify(PluginDescription description,
        SourceDescription source, string? executionRevision,
        string? candidateId = null, string? candidatePath = null, string? shippedDirectory = null)
    {
        if (!MatchesDelivered(description, executionRevision, candidateId, candidatePath, shippedDirectory,
                out BundledPluginEntry bundled, out string descriptionSha256))
            return SourceWording.Classify(description, source, executionRevision);

        return SourceWording.Classify(description, source, executionRevision,
            BuildMaintenance(description, executionRevision!, descriptionSha256, bundled),
            BuildMaturity(description, executionRevision!, descriptionSha256, bundled));
    }

    /// <summary>
    /// Production display projection. Unknown origins remain unknown; only explicit host evidence
    /// may say Third-party, Stable or Beta.
    /// </summary>
    internal static IReadOnlyList<SourceWordingClassification> DisplayClassifications(
        PluginDescription? description, string? executionRevision) =>
        DisplayClassifications(description, executionRevision, candidateId: null, candidatePath: null, shippedDirectory: null);

    internal static IReadOnlyList<SourceWordingClassification> DisplayClassifications(
        PluginDescription? description, string? executionRevision,
        string? candidateId, string? candidatePath, string? shippedDirectory = null)
    {
        if (description is null) return Array.Empty<SourceWordingClassification>();
        if (shippedDirectory is not null)
            return ComputeClassifications(description, executionRevision, candidateId, candidatePath, shippedDirectory);

        string key = candidateId is null && candidatePath is null
            ? executionRevision ?? string.Empty
            : string.Concat(executionRevision ?? string.Empty, "\0", candidateId ?? string.Empty, "\0", candidatePath ?? string.Empty);
        return Display.GetOrCreateValue(description).Builds.GetOrAdd(key, _ =>
            ComputeClassifications(description, executionRevision, candidateId, candidatePath, shippedDirectory: null));
    }

    /// <summary>
    /// Resolves the audited display maturity for the activation dialog from the target's exact
    /// delivered execution revision and assembly hash. Any mismatch fails closed to Experimental.
    /// </summary>
    internal static SourceWordingMaturity ResolveDeliveredMaturity(string pluginOwnerId, string sourceId,
        string? executionRevision, string? assemblySha256, string? candidateId = null, string? shippedDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(pluginOwnerId) || string.IsNullOrWhiteSpace(sourceId) ||
            string.IsNullOrWhiteSpace(executionRevision) || string.IsNullOrWhiteSpace(assemblySha256))
            return SourceWordingMaturity.Experimental;

        if (!BundledPlugins.TryGetValue(pluginOwnerId, out BundledPluginEntry? bundled) ||
            !bundled.Sources.TryGetValue(sourceId, out BundledSourceRule? rule) ||
            rule.MaturityOverride is not { } maturity)
            return SourceWordingMaturity.Experimental;

        DeliveredBundleIdentity? delivered = TryReadDeliveredBundle(bundled.ManifestName, shippedDirectory);
        if (delivered is null ||
            !string.Equals(executionRevision, delivered.ExecutionRevision, StringComparison.Ordinal) ||
            !string.Equals(assemblySha256, delivered.AssemblySha256, StringComparison.Ordinal) ||
            (candidateId is not null && !string.Equals(candidateId, delivered.CandidateId, StringComparison.Ordinal)))
            return SourceWordingMaturity.Experimental;

        return maturity;
    }

    private static IReadOnlyList<SourceWordingClassification> ComputeClassifications(
        PluginDescription description, string? executionRevision,
        string? candidateId, string? candidatePath, string? shippedDirectory)
    {
        if (!MatchesDelivered(description, executionRevision, candidateId, candidatePath, shippedDirectory,
                out BundledPluginEntry bundled, out string descriptionSha256))
        {
            return description.Sources
                .Select(source => SourceWording.Classify(description, source, executionRevision))
                .ToArray();
        }

        IReadOnlyList<SourceWordingMaintenanceEvidence> maintenance =
            BuildMaintenance(description, executionRevision!, descriptionSha256, bundled);
        IReadOnlyList<SourceWordingMaturityEvidence> maturity =
            BuildMaturity(description, executionRevision!, descriptionSha256, bundled);
        return description.Sources
            .Select(source => SourceWording.Classify(description, source, executionRevision, maintenance, maturity))
            .ToArray();
    }

    private static IReadOnlyList<SourceWordingMaintenanceEvidence> BuildMaintenance(
        PluginDescription description, string executionRevision, string descriptionSha256, BundledPluginEntry bundled) =>
        description.Sources
            .Where(source => bundled.Sources.ContainsKey(source.SourceId))
            .Select(source => new SourceWordingMaintenanceEvidence(
                description.PluginId, source.SourceId, executionRevision,
                descriptionSha256, bundled.Sources[source.SourceId].Maintenance))
            .ToArray();

    private static IReadOnlyList<SourceWordingMaturityEvidence> BuildMaturity(
        PluginDescription description, string executionRevision, string descriptionSha256, BundledPluginEntry bundled) =>
        description.Sources
            .Where(source => bundled.Sources.TryGetValue(source.SourceId, out BundledSourceRule? rule) &&
                rule.MaturityOverride.HasValue)
            .Select(source =>
            {
                BundledSourceRule rule = bundled.Sources[source.SourceId];
                return new SourceWordingMaturityEvidence(
                    description.PluginId, source.SourceId, executionRevision,
                    descriptionSha256, rule.MaturityOverride!.Value, rule.MaturityHintKey);
            })
            .ToArray();

    private static bool MatchesDelivered(PluginDescription? description, string? executionRevision,
        string? candidateId, string? candidatePath, string? shippedDirectory,
        out BundledPluginEntry bundled, out string descriptionSha256)
    {
        bundled = null!;
        descriptionSha256 = string.Empty;
        if (description is null || string.IsNullOrWhiteSpace(executionRevision) ||
            !BundledPlugins.TryGetValue(description.PluginId, out bundled!))
            return false;

        DeliveredBundleIdentity? delivered = TryReadDeliveredBundle(bundled.ManifestName, shippedDirectory);
        if (delivered is null || !string.Equals(executionRevision, delivered.ExecutionRevision, StringComparison.Ordinal))
            return false;

        if (candidateId is not null && !string.Equals(candidateId, delivered.CandidateId, StringComparison.Ordinal))
            return false;

        if (candidatePath is not null)
        {
            string normalized;
            try { normalized = Path.GetFullPath(candidatePath); }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
            { return false; }
            StringComparison pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (!string.Equals(normalized, delivered.ManifestPath, pathComparison))
                return false;
        }

        try
        {
            descriptionSha256 = SourceWording.DescriptionFingerprint(description);
            return string.Equals(descriptionSha256, bundled.DescriptionSha256, StringComparison.Ordinal);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static DeliveredBundleIdentity? TryReadDeliveredBundle(string manifestName, string? shippedDirectory)
    {
        if (shippedDirectory is not null)
            return ReadDeliveredBundleUncached(shippedDirectory, manifestName);
        return ShippedBundles.GetOrAdd(manifestName,
            static name => ReadDeliveredBundleUncached(Path.Combine(ProcessEntry.PayloadDirectory(), "plugins"), name));
    }

    private static DeliveredBundleIdentity? ReadDeliveredBundleUncached(string shippedDirectory, string manifestName)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(shippedDirectory) || string.IsNullOrWhiteSpace(manifestName))
                return null;
            string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(shippedDirectory));
            if (!Directory.Exists(root) || (File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
                return null;

            string manifestPath = Path.GetFullPath(CompilerWire.ResolvePath(root, manifestName));
            if (!File.Exists(manifestPath))
                return null;
            FileAttributes manifestAttributes = File.GetAttributes(manifestPath);
            if ((manifestAttributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                return null;
            byte[] bytes;
            using (FileStream stream = new(manifestPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (stream.Length is <= 0 or > MaximumManifestBytes)
                    return null;
                using MemoryStream buffer = new((int)stream.Length);
                byte[] chunk = new byte[16 * 1024];
                int read;
                while ((read = stream.Read(chunk, 0, Math.Min(chunk.Length, MaximumManifestBytes + 1 - (int)buffer.Length))) > 0)
                {
                    if (buffer.Length + read > MaximumManifestBytes)
                        return null;
                    buffer.Write(chunk, 0, read);
                }
                if (buffer.Length == 0)
                    return null;
                bytes = buffer.ToArray();
            }
            PluginBundleManifest? manifest = JsonSerializer.Deserialize<PluginBundleManifest>(bytes, CompilerWire.JsonOptions);
            if (manifest is null || manifest.SchemaVersion != 1 || manifest.Resources is null || manifest.Resources.Count > 128 ||
                !CompilerWire.IsHash(manifest.AssemblySha256) || !CompilerWire.IsHash(manifest.SdkFingerprint) ||
                !CompilerWire.IsHash(manifest.CompilerFingerprint))
                return null;

            string assemblyPath = CompilerWire.ResolvePath(root, manifest.AssemblyRelativePath);
            if (!File.Exists(assemblyPath) || (File.GetAttributes(assemblyPath) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                return null;

            foreach (var resource in manifest.Resources)
            {
                if (resource is null || string.IsNullOrWhiteSpace(resource.Name) || !CompilerWire.IsHash(resource.Sha256))
                    return null;
                string resourcePath = CompilerWire.ResolvePath(root, resource.RelativePath);
                if (!File.Exists(resourcePath) || (File.GetAttributes(resourcePath) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                    return null;
            }

            string compilation = CompilerWire.HashParts("prebuilt-v1", manifest.AssemblySha256, manifest.SdkFingerprint, manifest.CompilerFingerprint);
            string execution = CompilerWire.HashParts(new[] { "artifact-v1", compilation }.Concat(manifest.Resources
                .OrderBy(r => r.Name, StringComparer.Ordinal).ThenBy(r => r.Rid, StringComparer.Ordinal)
                .SelectMany(r => new[] { r.Name, r.RelativePath, r.Sha256, r.Rid ?? "" })).ToArray());
            string identityPath = OperatingSystem.IsWindows() ? manifestPath.ToUpperInvariant() : manifestPath;
            string candidateId = CompilerWire.Hash(Encoding.UTF8.GetBytes(identityPath));
            string slotId = BundledCandidateMigration.Slot(manifestName);
            return new DeliveredBundleIdentity(manifestName, slotId, candidateId, manifestPath, execution, manifest.AssemblySha256);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
            or JsonException or ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }
}
