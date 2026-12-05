using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.PluginSdk;

namespace MeowChan.Desktop.Booru;

/// <summary>Provider tag names and distinct local post counts. A workbench issues one lookup at a time.</summary>
internal sealed class BooruLocalTagSuggestions
{
    internal readonly record struct Scope(string SourceId, string InstanceId, BooruSourceProfile? Profile, BooruContentFilter? Filter);
    internal readonly record struct Suggestion(string Name, BooruPostClaimTagCategory Category, int Posts);

    private readonly object _sync = new();
    private WeakReference<IReadOnlyList<BooruPostRecord>>? _postsRef;
    private WeakReference<Func<BooruPostKey, bool>>? _unconfirmedRef;
    private bool _hasUnconfirmed;
    private bool _hasCatalog;
    private long _observationsRevision;
    private readonly Dictionary<(string Source, string Instance), (Scope Scope, Suggestion[] Index)> _indexes = new();

    internal bool IsCurrent(BooruCatalogSnapshot? latest)
    {
        lock (_sync) return IsCurrentLocked(latest);
    }

    internal bool HasCachedIndexes
    {
        get { lock (_sync) return _indexes.Count > 0; }
    }

    internal void Clear()
    {
        lock (_sync) ClearLocked();
    }

    private bool IsCurrentLocked(BooruCatalogSnapshot? latest)
    {
        if (latest is null || !_hasCatalog) return false;
        if (latest.SourceStore is { } store && (store.ObservationsInProgressRevision != _observationsRevision
            || store.LocalRatingRevision != latest.ContentRevision))
            return false;
        if (_postsRef is null || !_postsRef.TryGetTarget(out IReadOnlyList<BooruPostRecord>? posts)
            || !ReferenceEquals(latest.Posts, posts))
            return false;
        if (!_hasUnconfirmed) return latest.ContentUnconfirmed is null;
        return latest.ContentUnconfirmed is not null
            && _unconfirmedRef is not null
            && _unconfirmedRef.TryGetTarget(out Func<BooruPostKey, bool>? unconfirmed)
            && ReferenceEquals(latest.ContentUnconfirmed, unconfirmed);
    }

    private void ClearLocked()
    {
        _indexes.Clear();
        _hasCatalog = false;
        _postsRef = null;
        _unconfirmedRef = null;
        _hasUnconfirmed = false;
        _observationsRevision = 0;
    }

    internal Task<Suggestion[]> FindAsync(Func<BooruCatalogSnapshot?> read, Scope scope, string prefix, int limit) =>
        limit <= Config.BooruLocalTagSuggestionMinimum
            ? Task.FromResult(Array.Empty<Suggestion>())
            : Task.Run(() => Find(read(), scope, prefix, limit));

    private Suggestion[] Find(BooruCatalogSnapshot? catalog, Scope scope, string prefix, int limit)
    {
        Suggestion[] index;
        lock (_sync)
        {
            long observedRevision = catalog?.SourceStore?.ObservationsInProgressRevision ?? 0;
            if (!IsCurrentLocked(catalog))
            {
                ClearLocked();
                if (catalog is not null)
                {
                    _hasCatalog = true;
                    _postsRef = new WeakReference<IReadOnlyList<BooruPostRecord>>(catalog.Posts);
                    _hasUnconfirmed = catalog.ContentUnconfirmed is not null;
                    _unconfirmedRef = _hasUnconfirmed
                        ? new WeakReference<Func<BooruPostKey, bool>>(catalog.ContentUnconfirmed!)
                        : null;
                    _observationsRevision = observedRevision;
                }
            }
            if (catalog is null) return [];
            scope = scope with { Filter = scope.Filter ?? catalog.PresentationFilter };
            var key = (scope.SourceId, scope.InstanceId);
            if (catalog.SourceStore is { HasObservationsInProgress: true } store)
            {
                // Never cache a transient held-observation index in _indexes, but keep the catalog and
                // observation-revision stamp so selecting an already-filtered suggestion succeeds without looping.
                _indexes.Clear();
                index = Build(catalog.Posts, scope, catalog.ContentUnconfirmed, store.ObservationsInProgress);
            }
            else
            {
                if (!_indexes.TryGetValue(key, out var entry) || entry.Scope != scope)
                {
                    entry = (scope, Build(catalog.Posts, scope, catalog.ContentUnconfirmed));
                    _indexes[key] = entry;
                }
                index = entry.Index;
            }
        }
        return Match(index, prefix, limit);
    }

    private readonly record struct CountedTag(BooruPostClaimTagCategory Category, int Posts, int LastPost);

    internal static Suggestion[] Build(IReadOnlyList<BooruPostRecord> posts, Scope scope, Func<BooruPostKey, bool>? unconfirmed = null,
        Func<BooruPostKey, IReadOnlyList<BooruPostClaim>>? inProgress = null)
    {
        Dictionary<string, CountedTag> counts = new(StringComparer.Ordinal);
        for (int i = 0; i < posts.Count; i++)
        {
            BooruPostRecord record = posts[i];
            BooruPostKey identity = record.Identity;
            if (identity.SourceId != scope.SourceId || identity.InstanceId != scope.InstanceId
                || !record.Post.Fields.HasFlag(BooruPostClaimPresence.Tags)
                || !BooruContentFilter.Check(record.Post, scope.Filter, unconfirmed?.Invoke(identity) == true,
                    inProgress: inProgress?.Invoke(identity)).IsAllowed) continue;

            IReadOnlyList<BooruPostClaimTag> tags = record.Post.Tags;
            for (int j = 0; j < tags.Count; j++)
            {
                BooruPostClaimTag tag = tags[j];
                if (!counts.TryGetValue(tag.Name, out CountedTag count))
                {
                    bool searchable = BooruSourceTagSearch.Plan([tag.Name], scope.SourceId, scope.Profile).IsValid;
                    counts.Add(tag.Name, new(tag.Category, searchable ? 1 : 0, i));
                }
                else if (count.Posts != 0 && count.LastPost != i)
                {
                    BooruPostClaimTagCategory category = count.Category == BooruPostClaimTagCategory.Unknown ? tag.Category : count.Category;
                    counts[tag.Name] = new(category, count.Posts + 1, i);
                }
            }
        }
        return counts.Where(pair => pair.Value.Posts > 0)
            .Select(pair => new Suggestion(pair.Key, pair.Value.Category, pair.Value.Posts))
            .OrderByDescending(tag => tag.Posts).ThenBy(tag => tag.Name, StringComparer.Ordinal).ToArray();
    }

    internal static Suggestion[] Match(Suggestion[] index, string prefix, int limit) =>
        index.Where(tag => tag.Name.Length > prefix.Length && tag.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Take(Math.Clamp(limit, Config.BooruLocalTagSuggestionMinimum, Config.BooruLocalTagSuggestionMaximum)).ToArray();

    /// <summary>The final, non-empty token. Preserve whitespace and the exclusion sign in the draft.</summary>
    internal static int PrefixStart(string draft)
    {
        int start = draft.Length;
        while (start > 0 && !char.IsWhiteSpace(draft[start - 1])) start--;
        if (start < draft.Length && draft[start] == '-') start++;
        return start;
    }
}
