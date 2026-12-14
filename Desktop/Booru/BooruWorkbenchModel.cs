using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MeowChan.PluginSdk;

namespace MeowChan.Desktop.Booru;

/// <summary>
/// Everything one Danbooru window needs: the search tab, the watcher list, and the single action that
/// joins them (a watcher created from the search that is shown in the field).
/// </summary>
internal sealed class BooruWorkbenchModel : IDisposable
{
    internal sealed record WatcherBinding(BooruWorkbenchServices Services, BooruWatcherListModel List)
    {
        internal IBooruSearchPort Source => Services.Search;
        internal BooruWorkspaceContent? Content => Services.Content;
    }

    private readonly Dictionary<(string Source, string Instance), WatcherBinding> _watchers;
    private readonly bool _ownsWatcherLists;

    internal BooruWorkbenchModel(BooruWorkbenchServices services, IReadOnlyList<BooruWorkbenchServices>? sources = null,
        IReadOnlyList<SourceDescription>? switchedSources = null,
        IReadOnlyList<BooruDisabledSourceInfo>? installedSources = null,
        Func<BooruWorkbenchServices, BooruWatcherListModel>? watcherList = null)
    {
        Services = services ?? throw new ArgumentNullException(nameof(services));
        Sources = sources ?? [services];
        SwitchedSources = switchedSources ?? installedSources?.Select(item => item.Source).ToArray() ?? [];
        InstalledSources = installedSources
            ?? (switchedSources?.Select(source => new BooruDisabledSourceInfo(source, null)).ToArray() ?? []);
        IReadOnlyList<BooruWorkbenchServices> modelServices = Sources.Count == 0 ? [services] : Sources;
        Search = new BooruSearchModel(modelServices.Select(source => new BooruSearchModel.Binding(
            source.Search, source.Queue, source.Previews, source.Source, source.Content, source.SupportsWatchers,
            IsAvailable: Sources.Count > 0, WatchersWithheld: source.WatchersWithheld)).ToArray(), services.Clock);
        _ownsWatcherLists = watcherList is null;
        _watchers = modelServices.ToDictionary(source => (source.Search.ProviderId, source.Search.InstanceId),
            source => new WatcherBinding(source,
                watcherList?.Invoke(source) ?? new BooruWatcherListModel(source.Watchers, source.Clock)));
        foreach (WatcherBinding binding in _watchers.Values) binding.List.Changed += OnWatchersChanged;
    }

    internal BooruWorkbenchServices Services { get; }
    internal IReadOnlyList<BooruWorkbenchServices> Sources { get; }
    internal IReadOnlyList<SourceDescription> SwitchedSources { get; }
    internal IReadOnlyList<BooruDisabledSourceInfo> InstalledSources { get; }
    private static IEnumerable<BooruDisabledSourceInfo> InstalledOnly(IReadOnlyList<BooruWorkbenchServices> sources,
        IReadOnlyList<BooruDisabledSourceInfo> installedSources) =>
        installedSources.Where(installed => !sources.Any(active =>
            active.Search.ProviderId == installed.Source.SourceId
            && active.Search.InstanceId == MeowChan.Booru.BooruPostKey.DefaultInstance));

    internal IReadOnlyList<BooruDisabledSourceInfo> DisabledSources =>
        InstalledOnly(Sources, InstalledSources).Where(item => item.IsDisabled).ToArray();
    internal IReadOnlyList<BooruDisabledSourceInfo> StartingSources =>
        InstalledOnly(Sources, InstalledSources).Where(item => item.State == BooruInactiveSourceState.Starting).ToArray();
    internal BooruDisabledSourceInfo? FindDisabledSource(string sourceId, string instanceId) =>
        instanceId == MeowChan.Booru.BooruPostKey.DefaultInstance
            ? DisabledSources.FirstOrDefault(item => item.Source.SourceId == sourceId)
            : null;
    internal BooruDisabledSourceInfo? FindStartingSource(string sourceId, string instanceId) =>
        instanceId == MeowChan.Booru.BooruPostKey.DefaultInstance
            ? StartingSources.FirstOrDefault(item => item.Source.SourceId == sourceId)
            : null;

    internal static BooruDisabledSourceInfo? FindInstalledInactiveSource(string sourceId, string instanceId,
        IReadOnlyList<BooruWorkbenchServices> sources, IReadOnlyList<BooruDisabledSourceInfo> installedSources) =>
        instanceId == MeowChan.Booru.BooruPostKey.DefaultInstance
            ? InstalledOnly(sources, installedSources).FirstOrDefault(item => item.Source.SourceId == sourceId)
            : null;
    internal BooruSearchModel Search { get; }

    /// <summary>
    /// Name for the page title, taken from the binding the shown tab really uses: the watcher binding on the Watchers tab,
    /// otherwise the search view only while its source is active. A restored tab whose source is missing or disabled carries a
    /// raw source id as its provider name; that never reaches the title, so it falls back to the neutral page name (null).
    /// </summary>
    internal static string? TitleSourceName(bool watchersShown, string? watcherProviderName, string? viewProviderName, bool viewBound)
    {
        string? name = watchersShown ? watcherProviderName : viewBound ? viewProviderName : null;
        return string.IsNullOrWhiteSpace(name) ? null : name.Trim();
    }
    internal BooruWatcherListModel Watchers => WatchersFor(Search.View).List;
    internal WatcherBinding WatchersFor(IBooruSearchPort? source) =>
        source is null ? WatchersFor(Search.View) : _watchers[(source.ProviderId, source.InstanceId)];
    internal event Action? WatchersChanged;

    private void OnWatchersChanged() => WatchersChanged?.Invoke();

    internal WatcherBinding WatchersFor(BooruSearchView view) =>
        _watchers.GetValueOrDefault((view.ProviderId, view.InstanceId))
            ?? _watchers[(Services.Search.ProviderId, Services.Search.InstanceId)];

    /// <summary>Reads the stored watcher lists locally on first show.</summary>
    internal Task InitializeAsync() => Task.WhenAll(_watchers.Values.Select(binding => binding.List.RefreshAsync()));

    /// <summary>
    /// Stores a watcher for the exact query shown in the field. Its first scheduled check establishes the
    /// baseline and can be due immediately. A one-shot post cannot become a watcher.
    /// </summary>
    internal async Task<bool> CreateWatcherAsync()
    {
        BooruSearchView view = Search.View;
        if (!Search.CanCreateWatcher || view.Parsed.Canonical is not { } query)
        {
            Search.SetNotice(new BooruNotice(BooruNoticeKind.Warning,
                Search.WatchersWithheld(view) ? "booru.ui.watcher.createWithheld" : "booru.ui.watcher.createNeedsTags"));
            return false;
        }
        return await StoreWatcherAsync(query, WatchersFor(view)).ConfigureAwait(false);
    }

    internal bool CanFollowTag(string tag, BooruResultTarget target) =>
        Search.FollowTagQuery(tag, target) is not null
        && _watchers.TryGetValue((target.Post.SourceId, target.Post.Identity.InstanceId), out WatcherBinding? binding)
        && !binding.List.View.Creating;

    internal Task<bool> FollowTagAsync(string tag, BooruResultTarget target)
    {
        var (source, instance) = (target.Post.SourceId, target.Post.Identity.InstanceId);
        return _watchers.TryGetValue((source, instance), out WatcherBinding? binding) && !binding.List.View.Creating
            && Search.FollowTagQuery(tag, target) is { } query
            ? StoreWatcherAsync(query, binding, target) : Task.FromResult(false);
    }

    private async Task<bool> StoreWatcherAsync(string query, WatcherBinding binding, BooruResultTarget? target = null)
    {
        BooruWatcherListModel watchers = binding.List;
        if (watchers.HasWatcherFor(query))
        {
            Search.SetNotice(new BooruNotice(BooruNoticeKind.Info, "booru.ui.watcher.duplicate", new object?[] { query }), target);
            return false;
        }
        BooruWatcherCommandResult result = await watchers.CreateAsync(query).ConfigureAwait(false);
        BooruSearchView current = Search.View;
        if (current.ProviderId != binding.Source.ProviderId || current.InstanceId != binding.Source.InstanceId)
            return result.Status == BooruWatcherCommandStatus.Done;
        if (result.Status == BooruWatcherCommandStatus.Done)
        {
            Search.SetNotice(new BooruNotice(BooruNoticeKind.Success, "booru.ui.watcher.created", new object?[] { query }), target);
            return true;
        }
        Search.SetNotice(new BooruNotice(BooruNoticeKind.Error, "booru.ui.watcher.createFailed",
            new object?[] { result.Code ?? result.Status.ToString() }), target);
        return false;
    }

    public void Dispose()
    {
        Search.Dispose();
        foreach (WatcherBinding binding in _watchers.Values)
        {
            binding.List.Changed -= OnWatchersChanged;
            if (_ownsWatcherLists) binding.List.Dispose();
        }
    }
}
