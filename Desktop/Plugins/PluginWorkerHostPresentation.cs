using System;
using System.Collections.Generic;
using System.Linq;
using MeowChan.Desktop.Localization;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginSdk;

namespace MeowChan.Desktop.Plugins;

internal sealed record PluginWorkerSlotMember(
    string PluginId,
    string PluginName,
    IReadOnlyList<(string SourceId, string SourceName)> Sources,
    string State)
{
    internal IReadOnlyList<string> DisplayNames =>
        Sources.Count > 0 ? Sources.Select(source => source.SourceName).ToArray() : [PluginName];
}

internal sealed record PluginWorkerHostGroup(
    int ProcessId,
    string? SharingGroup,
    int SlotCapacity,
    IReadOnlyList<PluginWorkerSlotMember> Slots)
{
    internal bool IsSharedHost => (SharingGroup is not null && SlotCapacity > 1) || Slots.Count > 1;
    internal int EffectiveCapacity => Math.Max(SlotCapacity, Slots.Count);

    internal IReadOnlyList<string> MemberLabels => Slots
        .SelectMany(slot => slot.DisplayNames)
        .Distinct(StringComparer.Ordinal)
        .OrderBy(name => name, StringComparer.Create(Texts.Culture, ignoreCase: true))
        .ThenBy(name => name, StringComparer.Ordinal)
        .ToArray();
}

/// <summary>
/// Read-only grouping of live production worker slots by OS worker process ID so the Plugins page can show which
/// sources and plugins share a multi-slot worker host without starting or probing any worker.
/// </summary>
internal static class PluginWorkerHostPresentation
{
    internal static bool IsLiveProcess(PluginWorkerSnapshot? worker) =>
        worker is { ProcessId: > 0 }
        && worker.State is not ("idle" or "stopped" or "unavailable");

    internal static IReadOnlyList<PluginWorkerHostGroup> Group(
        IReadOnlyList<PluginProductionWorkerSnapshot> snapshots,
        IReadOnlyList<PluginCatalogEntry> catalogEntries,
        Func<string, string, bool?>? getSourceSiteEnabled = null)
    {
        ArgumentNullException.ThrowIfNull(snapshots);
        ArgumentNullException.ThrowIfNull(catalogEntries);
        if (snapshots.Count == 0) return Array.Empty<PluginWorkerHostGroup>();

        Dictionary<string, PluginCatalogEntry> entriesByPlugin = new(StringComparer.Ordinal);
        foreach (PluginCatalogEntry entry in catalogEntries)
        {
            if (entry.PluginId is not { } pluginId) continue;
            if (!entriesByPlugin.TryGetValue(pluginId, out PluginCatalogEntry? current)
                || (current.Activation?.Active is null && entry.Activation?.Active is not null)
                || (current.Description is null && entry.Description is not null))
                entriesByPlugin[pluginId] = entry;
        }

        StringComparer nameOrder = StringComparer.Create(Texts.Culture, ignoreCase: true);
        List<PluginWorkerHostGroup> groups = new();
        foreach (IGrouping<int, PluginProductionWorkerSnapshot> processGroup in snapshots
            .Where(item => IsLiveProcess(item.Worker))
            .GroupBy(item => item.Worker.ProcessId!.Value))
        {
            Dictionary<string, PluginProductionWorkerSnapshot> uniquePlugins = new(StringComparer.Ordinal);
            string? sharingGroup = null;
            int capacity = 1;
            foreach (PluginProductionWorkerSnapshot item in processGroup)
            {
                uniquePlugins.TryAdd(item.PluginId, item);
                if (sharingGroup is null && !string.IsNullOrWhiteSpace(item.Worker.SharingGroup))
                    sharingGroup = item.Worker.SharingGroup;
                if (item.Worker.SlotCapacity > capacity) capacity = item.Worker.SlotCapacity;
            }

            PluginWorkerSlotMember[] slots = uniquePlugins.Values
                .Select(item => DescribeSlot(item, entriesByPlugin.GetValueOrDefault(item.PluginId), getSourceSiteEnabled, nameOrder))
                .OrderBy(slot => slot.PluginName, nameOrder)
                .ThenBy(slot => slot.PluginId, StringComparer.Ordinal)
                .ToArray();
            if (slots.Length == 0) continue;
            groups.Add(new(processGroup.Key, sharingGroup, Math.Max(capacity, slots.Length), slots));
        }

        return groups
            .OrderByDescending(group => group.IsSharedHost)
            .ThenByDescending(group => group.Slots.Count)
            .ThenBy(group => group.ProcessId)
            .ToArray();
    }

    private static PluginWorkerSlotMember DescribeSlot(
        PluginProductionWorkerSnapshot snapshot,
        PluginCatalogEntry? entry,
        Func<string, string, bool?>? getSourceSiteEnabled,
        StringComparer nameOrder)
    {
        PluginDescription? description = entry?.Activation?.Active?.Description ?? entry?.Description;
        string pluginName = description?.Name ?? entry?.Name ?? snapshot.PluginId;
        IReadOnlyList<SourceDescription> declared = description?.Sources ?? Array.Empty<SourceDescription>();
        (string SourceId, string SourceName)[] enabledSources = declared
            .Where(source => getSourceSiteEnabled?.Invoke(snapshot.PluginId, source.SourceId) != false)
            .Select(source => (source.SourceId, source.Name))
            .OrderBy(source => source.Name, nameOrder)
            .ThenBy(source => source.SourceId, StringComparer.Ordinal)
            .ToArray();
        if (enabledSources.Length == 0 && declared.Count > 0)
        {
            enabledSources = declared
                .Select(source => (source.SourceId, source.Name))
                .OrderBy(source => source.Name, nameOrder)
                .ThenBy(source => source.SourceId, StringComparer.Ordinal)
                .ToArray();
        }
        return new(snapshot.PluginId, pluginName, enabledSources, snapshot.Worker.State);
    }

    internal static string DescribeIdlePolicy(int sharedPluginsPerWorker) =>
        sharedPluginsPerWorker > 1
            ? Texts.T("plugins.workerHost.idleShared", sharedPluginsPerWorker)
            : Texts.T("plugins.workerHost.idleDedicated");

    internal static string DescribeOverviewRow(PluginWorkerHostGroup group)
    {
        string members = string.Join(", ", group.MemberLabels);
        return group.IsSharedHost
            ? Texts.T("plugins.workerHost.sharedRow", group.ProcessId, group.Slots.Count, group.EffectiveCapacity, members)
            : Texts.T("plugins.workerHost.dedicatedRow", group.ProcessId, members);
    }

    internal static string? DescribeForPlugin(IReadOnlyList<PluginWorkerHostGroup> groups, string? pluginId)
    {
        if (string.IsNullOrEmpty(pluginId)) return null;
        PluginWorkerHostGroup? host = groups.FirstOrDefault(group => group.Slots.Any(slot => slot.PluginId == pluginId));
        if (host is null) return null;
        if (!host.IsSharedHost) return Texts.T("plugins.workerHost.dedicatedSelf", host.ProcessId);
        StringComparer nameOrder = StringComparer.Create(Texts.Culture, ignoreCase: true);
        string[] peers = host.Slots
            .Where(slot => slot.PluginId != pluginId)
            .SelectMany(slot => slot.DisplayNames)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, nameOrder)
            .ThenBy(name => name, StringComparer.Ordinal)
            .ToArray();
        return peers.Length > 0
            ? Texts.T("plugins.workerHost.sharedWith", host.ProcessId, host.Slots.Count, host.EffectiveCapacity, string.Join(", ", peers))
            : Texts.T("plugins.workerHost.sharedAlone", host.ProcessId, host.Slots.Count, host.EffectiveCapacity);
    }

    internal static string? DescribeForSource(IReadOnlyList<PluginWorkerHostGroup> groups, string? pluginId, string sourceId)
    {
        if (string.IsNullOrEmpty(pluginId)) return null;
        PluginWorkerHostGroup? host = groups.FirstOrDefault(group => group.Slots.Any(slot => slot.PluginId == pluginId));
        if (host is null) return null;
        if (!host.IsSharedHost) return Texts.T("plugins.workerHost.dedicatedSelf", host.ProcessId);
        StringComparer nameOrder = StringComparer.Create(Texts.Culture, ignoreCase: true);
        string[] peers = host.Slots
            .SelectMany(slot => slot.Sources.Count > 0
                ? slot.Sources.Where(source => !(slot.PluginId == pluginId && source.SourceId == sourceId)).Select(source => source.SourceName)
                : slot.PluginId == pluginId ? Array.Empty<string>() : [slot.PluginName])
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, nameOrder)
            .ThenBy(name => name, StringComparer.Ordinal)
            .ToArray();
        return peers.Length > 0
            ? Texts.T("plugins.workerHost.sharedWith", host.ProcessId, host.Slots.Count, host.EffectiveCapacity, string.Join(", ", peers))
            : Texts.T("plugins.workerHost.sharedAlone", host.ProcessId, host.Slots.Count, host.EffectiveCapacity);
    }
}
