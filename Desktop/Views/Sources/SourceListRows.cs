using System;
using System.Collections.Generic;
using System.Linq;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Plugins;
using MeowChan.PluginSdk;

namespace MeowChan;

internal sealed record SourceOverviewRow(string Name, string Status, string Threads, string Boards, string Watchers, string LastError);

/// <summary>Passive UI union only. A described source is not a registered provider and gains no execution or consent authority.</summary>
internal sealed record SourceListRow(SourceRow Source, PluginCatalogEntry? Plugin, bool IsActive)
{
    internal SourceMediaIntegrityPolicyView? MediaIntegrityPolicy { get; init; } = Source.MediaIntegrityPolicy;
    internal SourceWordingClassification? Classification => Source.Classification;
    internal IReadOnlyList<SourceBadge> Badges => SourceWording.Badges(Classification, IsActive, IsActive && Plugin == null && MediaIntegrityPolicy == null);
    internal ProviderDescriptor Descriptor => Source.Descriptor;
    internal string Id => Source.Id;
    internal string Name => Source.Name;
    internal string Address => Source.Address;
    internal string Summary => Source.Summary;
    internal bool SupportsPostSearch { get; init; }
    internal bool Ambiguous { get; init; }
    internal SourceDescription? Description { get; init; }
    internal BooruAccountAccess? AccountAccess => Description?.Account?.Access;
    internal bool SupportsBooruWatchers { get; init; } = true;
    internal bool IsBooruOnly => SupportsPostSearch && Descriptor.Capabilities is { } capabilities
        && (capabilities & (ProviderCapabilities.ThreadWatch | ProviderCapabilities.BoardCatalog | ProviderCapabilities.PostCapture)) == 0;
    internal SourceWatchStats? Stats => Source.Stats;
    internal IReadOnlyList<SourceWatchRow> Watches => Source.Watches;
}

/// <summary>The four stats of a Sources card footer, in display order. Priority 0 is the most important: a narrow card keeps Threads, then Active, then Queued, and drops Boards first.</summary>
internal static class SourceStatFooter
{
    internal static IReadOnlyList<Desktop.Controls.StatFooterItem> Items(SourceWatchStats stats) =>
    [
        new("threads", "message-square", Desktop.Localization.Texts.T("sources.stat.threads"), stats.Threads, 0),
        new("boards", "grid", Desktop.Localization.Texts.T("sources.stat.boards"), stats.Boards, 3),
        new("queued", "list", Desktop.Localization.Texts.T("sources.stat.queued"), stats.Queued, 2),
        new("active", "download", Desktop.Localization.Texts.T("sources.stat.active"), stats.Active, 1)
    ];
}

internal static class SourceListRows
{
    internal static IReadOnlyList<SourceListRow> Merge(IReadOnlyList<SourceRow> registered, IReadOnlyList<PluginCatalogEntry> entries,
        Func<string, string, bool>? isBooruSourceActive = null)
    {
        // A plugin's files share one set of source rows. Prefer the running build, then selected, then a stable key.
        var described = entries.Where(entry => (entry.Activation?.Active?.Description ?? entry.Description) != null)
            .GroupBy(entry => entry.PluginId ?? entry.Key, StringComparer.Ordinal)
            .Select(group =>
            {
                PluginCatalogEntry entry = group.OrderBy(entry => entry.CandidateId != null && entry.CandidateId == entry.Activation?.Active?.CandidateId ? 0
                        : entry.CandidateId != null && entry.CandidateId == entry.Activation?.StartupCandidateId ? 1 : 2)
                    .ThenBy(entry => entry.Key, StringComparer.Ordinal).First();
                PluginDescription description;
                string? executionRevision;
                string? candidateId;
                string? candidatePath;
                if (entry.Activation?.Active is { } activeRelease)
                {
                    description = activeRelease.Description;
                    executionRevision = activeRelease.ExecutionRevision;
                    candidateId = activeRelease.CandidateId;
                    candidatePath = entry.Candidate is { } activeCandidate && activeCandidate.CandidateId == activeRelease.CandidateId
                        ? activeCandidate.CandidatePath : null;
                }
                else
                {
                    description = entry.Description!;
                    bool presentCandidate = entry.Candidate is { IsPresent: true, Problem: null, Description: not null, Artifact: not null };
                    executionRevision = presentCandidate ? entry.Candidate!.Artifact!.ExecutionRevision : null;
                    candidateId = presentCandidate ? entry.Candidate!.CandidateId : null;
                    candidatePath = presentCandidate ? entry.Candidate!.CandidatePath : null;
                }
                return (Entry: entry, Description: description, ExecutionRevision: executionRevision,
                    CandidateId: candidateId, CandidatePath: candidatePath);
            })
            .SelectMany(item => item.Description.Sources.Select(source => (item.Entry, item.Description,
                item.ExecutionRevision, item.CandidateId, item.CandidatePath, Source: source))).ToArray();
        var bySource = described.ToLookup(item => item.Source.SourceId, StringComparer.Ordinal);
        var result = new List<SourceListRow>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (SourceRow row in registered)
        {
            if (!seen.Add(row.Id)) continue;
            var matches = bySource[row.Id].Where(item => row.MediaIntegrityPolicy == null || item.Entry.PluginId == row.MediaIntegrityPolicy.Snapshot.PluginOwnerId).ToArray();
            // Ambiguous self-declarations never pick a plugin action target by enumeration order.
            SourceDescription? description = matches.Length == 1 ? matches[0].Source : null;
            result.Add(new(row, matches.Length == 1 ? matches[0].Entry : null, row.MediaIntegrityPolicy?.IsActive ?? true)
            {
                Description = description,
                Ambiguous = matches.Length > 1,
                SupportsPostSearch = description?.Capabilities.HasFlag(SourceCapabilities.PostSearch) == true
            });
        }
        foreach (var group in bySource)
        {
            if (!seen.Add(group.Key)) continue;
            var matches = group.ToArray();
            var (entry, pluginDescription, executionRevision, candidateId, candidatePath, source) = matches
                .OrderBy(item => item.Entry.PluginId, StringComparer.Ordinal)
                .ThenBy(item => item.Entry.Key, StringComparer.Ordinal).First();
            var descriptor = new ProviderDescriptor(source.SourceId, source.Name, source.BaseUri,
                Capabilities(source.Capabilities), source.HttpHosts.Select(host => host.Host).ToArray(), pluginDescription.PluginVersion, false);
            bool active = matches.Length == 1 && source.Capabilities.HasFlag(SourceCapabilities.PostSearch)
                && entry.PluginId is { } owner && entry.Activation is { Enabled: true, Active: not null }
                && isBooruSourceActive?.Invoke(owner, source.SourceId) == true;
            bool supportsBooruWatchers = source.SourceId == DanbooruPostReference.ProviderId
                || source.PostOrder == PostOrderKind.DecimalPostId;
            string summary = !active ? "sources.inactiveHint"
                : source.Capabilities.HasFlag(SourceCapabilities.ThreadRead) || !supportsBooruWatchers
                    ? "sources.noObservation" : "sources.booruWatchHint";
            SourceWordingClassification? classification = matches.Length == 1
                ? SourceWordingEvidence.DisplayClassifications(pluginDescription, executionRevision, candidateId, candidatePath)
                    .FirstOrDefault(item => item.SourceId == source.SourceId)
                : SourceWording.Classify(pluginDescription, source);
            var row = new SourceRow(descriptor, Desktop.Localization.Texts.T(summary),
                Array.Empty<SourceWatchRow>())
            { Classification = classification };
            // Keep the source visible even if several plugins self-declare its ID, but never attach arbitrary plugin actions.
            result.Add(new(row, matches.Length == 1 ? entry : null, active)
            {
                Description = matches.Length == 1 ? source : null,
                Ambiguous = matches.Length > 1,
                SupportsPostSearch = source.Capabilities.HasFlag(SourceCapabilities.PostSearch),
                SupportsBooruWatchers = supportsBooruWatchers
            });
        }
        return result.OrderBy(row => row.IsActive ? 0 : 1).ThenBy(row => SourceWording.MaturityRank(row.Classification))
            .ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase).ThenBy(row => row.Id, StringComparer.Ordinal).ToArray();
    }

    private static ProviderCapabilities Capabilities(SourceCapabilities capabilities)
    {
        ProviderCapabilities result = ProviderCapabilities.None;
        if (capabilities.HasFlag(SourceCapabilities.ThreadRead)) result |= ProviderCapabilities.ThreadWatch;
        if (capabilities.HasFlag(SourceCapabilities.BoardCatalog)) result |= ProviderCapabilities.BoardCatalog;
        if (capabilities.HasFlag(SourceCapabilities.PostCapture)) result |= ProviderCapabilities.PostCapture;
        if (capabilities.HasFlag(SourceCapabilities.OriginalMedia)) result |= ProviderCapabilities.OriginalMedia;
        if (capabilities.HasFlag(SourceCapabilities.Previews)) result |= ProviderCapabilities.Previews;
        return result;
    }
}
