using System;
using System.Collections.Generic;
using System.Linq;
using MeowChan.Booru;
using MeowChan.Persistence;
using MeowChan.PluginHost.Http;
using MeowChan.PluginSdk;

namespace MeowChan.Desktop.Booru;

internal sealed record BooruTabPosition(double Offset, string? Cursor);

/// <summary>Closed searches kept for reopening in the current desktop session (LIFO stack).</summary>
internal sealed class ClosedBooruSearchTab
{
    internal sealed record Entry(BooruSearchView View, IBooruSearchPort? Source, BooruContentProfileSnapshot? Content,
        string? CustomTitle, bool IsSafebooru, BooruTabPosition? Position, bool HadResults);

    private readonly List<Entry> _entries = new();

    internal Entry? Last => _entries.Count > 0 ? _entries[^1] : null;
    internal int Count => _entries.Count;

    internal void Push(Entry entry, int maximumDepth)
    {
        ArgumentNullException.ThrowIfNull(entry);
        int limit = Math.Clamp(maximumDepth, Config.BooruClosedTabsDepthMinimum, Config.BooruClosedTabsDepthMaximum);
        _entries.Add(entry);
        while (_entries.Count > limit) _entries.RemoveAt(0);
    }

    internal Entry? Pop()
    {
        if (_entries.Count == 0) return null;
        Entry entry = _entries[^1];
        _entries.RemoveAt(_entries.Count - 1);
        return entry;
    }
}

/// <summary>Search tabs share one model. Leaving a tab stores its view and entering it restores it without sending a request.</summary>
internal sealed class BooruSearchTabs
{
    internal const int PrimaryId = 0;

    private readonly BooruSearchModel _search;
    private readonly Func<int> _limit;
    private readonly Func<int> _closedDepth;
    private readonly List<Slot> _slots = new();
    private int _nextId = PrimaryId;
    private int? _activeId;
    private int _restoredResultLimit;
    private SourceDescription? _restoredSource;

    private sealed class Slot(int id)
    {
        internal int Id { get; } = id;
        internal BooruSearchView? Snapshot { get; set; }
        internal BooruSearchTabTarget? SavedTarget { get; set; }
        internal string? CustomTitle { get; set; }
        internal bool IsSafebooru { get; set; }
        internal bool IsDeferred { get; set; }
    }

    internal BooruSearchTabs(BooruSearchModel search, Func<int>? limit = null, Func<int>? closedDepth = null)
    {
        _search = search ?? throw new ArgumentNullException(nameof(search));
        _search.EnsureSearchTab = EnsureActive;
        _limit = limit ?? (() => Config.BooruSearchTabsDefault);
        _closedDepth = closedDepth ?? (() => Config.BooruClosedTabsDepthDefault);
    }

    internal ClosedBooruSearchTab ClosedTab { get; set; } = new();
    internal event Action? Changed;
    internal bool HasClosedTab => ClosedTab.Last is not null;
    internal int ClosedTabCount => ClosedTab.Count;
    internal int? ActiveId => _activeId;
    internal IReadOnlyList<int> Ids => _slots.Where(slot => !slot.IsDeferred).Select(slot => slot.Id).ToArray();
    internal int Limit => Math.Clamp(_limit(), Config.BooruSearchTabsMinimum, Config.BooruSearchTabsMaximum);
    internal int ClosedDepth => Math.Clamp(_closedDepth(), Config.BooruClosedTabsDepthMinimum, Config.BooruClosedTabsDepthMaximum);
    internal bool CanAdd
    {
        get
        {
            int startDraft = _activeId is null && HasStartDraft(_search.View) ? 1 : 0;
            return _slots.Count(slot => !slot.IsDeferred) + startDraft < Limit
                && _slots.Count + startDraft < Config.BooruSavedTabsMaximum;
        }
    }

    internal int? FindExactInput(IBooruSearchPort source, BooruInputMode mode, string input)
    {
        bool Matches(Slot slot)
        {
            if (slot.IsDeferred || slot.IsSafebooru || TabView(slot.Id) is not { } view
                || view.Status == BooruSearchStatus.Unavailable || view.Mode != mode
                || view.ProviderId != source.ProviderId || view.InstanceId != source.InstanceId) return false;
            if (mode == BooruInputMode.Tags ? view.ExecutedPostId is not null : view.ExecutedQuery is not null) return false;
            string? executed = mode == BooruInputMode.Tags ? view.ExecutedQuery : view.ExecutedPostId;
            if (view.Input == input) return executed is null || executed == input;
            return !view.HasInputEdit && executed == input
                && (mode == BooruInputMode.Tags ? view.Parsed.Canonical : view.Parsed.PostId) == input;
        }

        return Find(_activeId) is { } active && Matches(active) ? active.Id : _slots.Find(Matches)?.Id;
    }

    internal BooruSearchView? ViewOf(int id) =>
        TabView(id) is { } view ? _search.ReadParkedPreviews(view) : null;

    // Text and counts can use this redacted snapshot without reading any parked preview bodies.
    internal BooruSearchView? TabView(int id) => id == _activeId ? _search.View
        : Find(id)?.Snapshot is { } snapshot ? _search.RedactObservedRows(snapshot) : null;

    internal string? CustomTitleOf(int id) => Find(id)?.CustomTitle;

    internal bool Rename(int id, string name)
    {
        if (Find(id) is not { } slot || !BooruTabTitles.IsSingleLine(name, Config.BooruTabNameMaximum)) return false;
        string? title = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        if (slot.CustomTitle == title) return true;
        if (title is not null && ViewOf(id) is null) slot.Snapshot = _search.NewDefaultSourceView();
        slot.CustomTitle = title;
        Changed?.Invoke();
        return true;
    }

    internal bool ActiveIsSafebooru => Find(_activeId)?.IsSafebooru == true;

    internal void MarkActiveAsSafebooru()
    {
        if (Find(_activeId) is not { IsSafebooru: false } slot || _search.View.ProviderId != DanbooruPostReference.ProviderId) return;
        slot.IsSafebooru = true;
        Changed?.Invoke();
    }

    /// <summary>Opens a new tab or duplicates an existing tab. Returns -1 at the limit.</summary>
    internal int Add(bool copyCurrent) => Add(copyCurrent ? _activeId : null);

    internal int Add(int? copyFrom)
    {
        if (!CanAdd) return -1;
        BooruSearchView current = _search.View;
        StoreBeforeAdd(current);
        Slot? original = Find(copyFrom);
        Slot slot = new(_nextId++)
        {
            Snapshot = copyFrom is { } id ? TabView(id) : _search.NewSourceView(current.ProviderId, current.InstanceId),
            SavedTarget = original?.SavedTarget,
            CustomTitle = original?.CustomTitle,
            IsSafebooru = original?.IsSafebooru ?? false
        };
        _slots.Add(slot);
        Activate(slot);
        return slot.Id;
    }

    internal (int Id, BooruTabPosition? Position, bool Refresh)? ReopenLast()
    {
        if (!CanAdd || ClosedTab.Last is not { } closed) return null;
        (BooruSearchView view, bool refresh) = _search.RevalidateClosedTab(closed);
        view = _search.ReadParkedPreviews(_search.RedactObservedRows(view));
        _ = ClosedTab.Pop();
        StoreBeforeAdd(_search.View);
        Slot slot = new(_nextId++)
        {
            Snapshot = view, CustomTitle = closed.CustomTitle, IsSafebooru = closed.IsSafebooru
        };
        _slots.Add(slot);
        Activate(slot);
        return (slot.Id, closed.Position, refresh);
    }

    private void StoreBeforeAdd(BooruSearchView current)
    {
        if (_activeId is null && HasStartDraft(current))
            _slots.Add(new Slot(_nextId++) { Snapshot = _search.ParkPreviewBodies(current) });
        else
            Store();
        // The first implicit or restored search can use ID zero. Explicit opens return a positive ID.
        if (_nextId == PrimaryId) _nextId++;
    }

    private void EnsureActive()
    {
        if (_activeId.HasValue) return;
        Slot slot = new(_nextId++);
        _slots.Add(slot);
        _activeId = slot.Id;
        _search.SetSearchTabOwner(slot.Id);
        Changed?.Invoke();
    }

    internal void SelectSource(string sourceId, string instanceId)
    {
        BooruSearchView current = _search.View;
        if (current.ProviderId == sourceId && current.InstanceId == instanceId) return;
        if (_search.NewSourceView(sourceId, instanceId, current) is not { } next) return;
        _search.CancelBulk();
        if (Find(_activeId) is { } slot)
        {
            slot.SavedTarget = null;
            slot.IsSafebooru = false;
        }
        _search.Restore(next, _activeId);
        Changed?.Invoke();
    }

    internal void SelectDisabledSource(SourceDescription source)
    {
        ArgumentNullException.ThrowIfNull(source);
        BooruSearchView current = _search.View;
        if (current.ProviderId == source.SourceId && current.InstanceId == BooruPostKey.DefaultInstance
            && current.Status == BooruSearchStatus.Unavailable) return;
        BooruSearchView next = _search.NewDisabledSourceView(source, current);
        _search.CancelBulk();
        if (Find(_activeId) is { } slot)
        {
            slot.SavedTarget = null;
            slot.IsSafebooru = false;
        }
        _search.Restore(next, _activeId);
        Changed?.Invoke();
    }

    internal bool Select(int id)
    {
        if (id == _activeId) return true;
        if (Find(id) is not { } target) return false;
        BooruSearchView? incoming = ViewOf(id);
        Store();
        target.Snapshot = incoming;
        Activate(target);
        return true;
    }

    internal bool Close(int id, BooruTabPosition? position = null)
    {
        int index = _slots.FindIndex(slot => slot.Id == id && !slot.IsDeferred);
        if (index < 0) return false;
        Slot slot = _slots[index];
        BooruSearchView view = TabView(id) ?? _search.NewDefaultSourceView();
        ClosedTab.Push(_search.CaptureClosedTab(view, slot.CustomTitle, slot.IsSafebooru, position), ClosedDepth);
        _search.CancelBulk(id);
        _slots.RemoveAt(index);
        if (id == _activeId)
        {
            Slot? next = _slots.Take(index).LastOrDefault(slot => !slot.IsDeferred)
                ?? _slots.Skip(index).FirstOrDefault(slot => !slot.IsDeferred);
            Activate(next);
        }
        else Changed?.Invoke();
        return true;
    }

    internal bool CanMove(int id, int delta)
    {
        if (delta == 0) return false;
        List<int> visibleIndices = VisibleSlotIndices();
        int visibleIndex = visibleIndices.FindIndex(slotIndex => _slots[slotIndex].Id == id);
        if (visibleIndex < 0) return false;
        int targetVisibleIndex = visibleIndex + delta;
        return targetVisibleIndex >= 0 && targetVisibleIndex < visibleIndices.Count;
    }

    internal bool Move(int id, int delta)
    {
        if (delta == 0) return false;
        List<int> visibleIndices = VisibleSlotIndices();
        int visibleIndex = visibleIndices.FindIndex(slotIndex => _slots[slotIndex].Id == id);
        if (visibleIndex < 0) return false;
        int targetVisibleIndex = visibleIndex + delta;
        if (targetVisibleIndex < 0 || targetVisibleIndex >= visibleIndices.Count) return false;
        int sourceSlotIndex = visibleIndices[visibleIndex];
        int targetSlotIndex = visibleIndices[targetVisibleIndex];
        Slot moved = _slots[sourceSlotIndex];
        _slots.RemoveAt(sourceSlotIndex);
        _slots.Insert(targetSlotIndex, moved);
        Changed?.Invoke();
        return true;
    }

    private List<int> VisibleSlotIndices()
    {
        List<int> indices = new();
        for (int index = 0; index < _slots.Count; index++)
            if (!_slots[index].IsDeferred) indices.Add(index);
        return indices;
    }

    internal BooruSearchTabState CaptureTargets(int tabLimit = Config.BooruSavedTabsMaximum,
        int resultLimit = Config.BooruSavedResultsPerTabDefault)
    {
        BooruSearchView current = _search.View;
        if (_slots.Count == 0) return new(0, [null], CaptureView(current, 0));

        int count = _slots.Count;
        int activeIndex = _slots.FindIndex(slot => slot.Id == _activeId);
        if (activeIndex < 0)
        {
            // With hidden tabs the start draft is stored as a regular tab, in strip order.
            activeIndex = HasStartDraft(current) ? count++ : 0;
        }

        int[] retained = RetainedIndices(count, activeIndex, tabLimit);
        BooruSearchTabState state = new(Array.IndexOf(retained, activeIndex), Array.ConvertAll(retained, index =>
        {
            if (index == _slots.Count) return CaptureView(current, 0);
            Slot slot = _slots[index];
            return slot.IsDeferred && slot.SavedTarget is { } saved
                ? ForPersistence(_search.RevalidateSavedTarget(saved), int.MaxValue) : CaptureTarget(slot, resultLimit);
        }));
        return _search.RedactCachedRows(state);
    }

    private BooruSearchTabTarget? CaptureTarget(Slot slot, int resultLimit)
    {
        if (ViewOf(slot.Id) is not { } view) return null;
        BooruSearchTabTarget target = slot.SavedTarget is { } unbound
            ? _search.RevalidateSavedTarget(unbound) with
            {
                Mode = view.Mode, Draft = CaptureDraft(view),
                AIBooruGeneralOnly = view.AIBooruGeneralOnly
            }
            : CaptureView(_search.RedactObservedRows(view), resultLimit);
        return ForPersistence(target, resultLimit) with { CustomTitle = slot.CustomTitle, IsSafebooru = slot.IsSafebooru };
    }

    private static BooruSearchTabTarget ForPersistence(BooruSearchTabTarget target, int resultLimit) => target with
    {
        Rows = target.Rows?.Take(resultLimit)
            .Select(row => row.StoredPreview.Owner == null ? row : row with { Preview = row.StoredPreview.Read(), StoredPreview = default })
            .ToArray()
    };

    internal void RedactCachedRows(BooruContentFilter filter)
    {
        foreach (Slot slot in _slots)
        {
            if (slot.Snapshot is { } view) slot.Snapshot = BooruSearchModel.RedactRows(view, filter);
            if (slot.SavedTarget is { } target) slot.SavedTarget = target.RedactCachedRows(filter);
        }
    }

    private static BooruTabDraft? CaptureDraft(BooruSearchView view)
    {
        if (!view.HasInputEdit || view.Parsed.Kind == BooruInputKind.Invalid) return null;
        BooruTabDraft? draft = BooruTabDraft.FromInput(view.ProviderId, view.InstanceId, view.Mode == BooruInputMode.Post, view.Input);
        return (draft?.Kind, view.Parsed.Kind) switch
        {
            (BooruTabDraftKind.Empty, BooruInputKind.Empty) => draft,
            (BooruTabDraftKind.Tags, BooruInputKind.Tags) when draft!.Query == view.Parsed.Canonical => draft,
            (BooruTabDraftKind.Post, BooruInputKind.Post) when draft!.PostId == view.Parsed.PostId => draft,
            _ => null
        };
    }

    private static BooruSearchTabTarget CaptureView(BooruSearchView view, int resultLimit)
    {
        // HTTP freshness governs Philomena results. Save the user's tab and query without serializing the response.
        bool persistResults = view.ProviderId != DerpibooruRules.SourceId;
        // Catalog claims can authorize or redact the result. Only the source observation
        // itself establishes the anonymous metadata that may survive another session.
        BooruSearchTabRow[]? rows = persistResults ? view.Rows.Select(row => new BooruSearchTabRow(
            view.AccountIndependent == true ? row.Post.ObservedPost : row.Post.Post,
            row.Preview == BooruPreviewState.Ready && row.PreviewBytes is { Length: > 0 and <= BooruPreviewHttp.MaximumPreviewBytes } bytes
                ? bytes : null)).Concat(view.HiddenPosts.Select(BooruSearchTabRow.ForKey))
            .Take(resultLimit).ToArray() : null;
        BooruSearchTabTarget target = new(view.ProviderId, view.InstanceId, view.ExecutedPostIdentity?.PostId, view.ExecutedQuery, view.Page,
            view.Mode, CaptureDraft(view), view.IsEnd, persistResults && view.Status == BooruSearchStatus.Empty, rows,
            view.PagerLimits.Pages, view.PagerLimits.PostsPerPage, persistResults ? view.LastResultPage : null,
            AIBooruGeneralOnly: view.AIBooruGeneralOnly, AccountIndependent: rows is { Length: > 0 } && view.AccountIndependent == true);
        // A saved tab can outlive the account, its host generation and the OS keyring.
        return view.AccountIndependent == false ? target.RedactCachedRows((_, _) => false) : target;
    }

    internal void RestoreTargets(BooruSearchTabState state, int tabLimit = Config.BooruSavedTabsMaximum,
        int resultLimit = Config.BooruSavedResultsPerTabDefault, SourceDescription? source = null)
    {
        foreach (Slot slot in _slots) _search.CancelBulk(slot.Id);
        _slots.Clear();
        _restoredResultLimit = resultLimit;
        _restoredSource = source;
        if (state.StartDraft is { } draft)
        {
            _activeId = null;
            _search.Restore(_search.ViewFromTarget(draft, 0, source) with { NeedsLoad = false }, null);
            Changed?.Invoke();
            return;
        }
        HashSet<int> visible = RetainedIndices(state.Tabs.Length, state.ActiveIndex, Math.Min(tabLimit, Limit)).ToHashSet();
        for (int index = 0; index < state.Tabs.Length; index++)
        {
            Slot slot = new(_nextId++)
            {
                IsDeferred = !visible.Contains(index),
                SavedTarget = state.Tabs[index] is { Source: DerpibooruRules.SourceId } philomena
                    ? philomena with { Rows = null, Empty = false, LastResultPage = null } : state.Tabs[index],
                CustomTitle = state.Tabs[index]?.CustomTitle,
                IsSafebooru = state.Tabs[index]?.IsSafebooru ?? false
            };
            _slots.Add(slot);
        }
        for (int index = 0; index < _slots.Count; index++)
        {
            Slot slot = _slots[index];
            if (slot.SavedTarget is { } target)
            {
                target = _search.RemoveInvalidCachedRows(target, source);
                // The displayed page owns its bytes even if the session preview cache is disabled.
                slot.SavedTarget = index == state.ActiveIndex && _search.CanDisplaySavedTarget(target)
                    ? target : _search.ParkSavedPreviewBodies(target);
            }
            if (!slot.IsDeferred) Materialize(slot);
        }
        Activate(_slots[state.ActiveIndex]);
    }

    private void Materialize(Slot slot)
    {
        if (slot.SavedTarget is not { } target) return;
        slot.Snapshot = _search.ViewFromTarget(target, _restoredResultLimit, _restoredSource);
        if (slot.Snapshot.Status != BooruSearchStatus.Unavailable) slot.SavedTarget = null;
    }

    private void Activate(Slot? slot)
    {
        _activeId = slot?.Id;
        BooruSearchView? snapshot = slot?.Snapshot;
        if (slot != null) slot.Snapshot = null;
        _search.Restore(snapshot, _activeId);
        Changed?.Invoke();
    }

    private static int[] RetainedIndices(int count, int activeIndex, int limit) =>
        activeIndex < limit ? Enumerable.Range(0, Math.Min(count, limit)).ToArray()
            : Enumerable.Range(0, limit - 1).Append(activeIndex).ToArray();

    internal string TitleSourceKey(int id)
    {
        BooruSearchView view = TabView(id) ?? _search.NewDefaultSourceView();
        return BooruTabTitles.SourceKey(TitleSourceId(Find(id), view), view.InstanceId);
    }

    private static string TitleSourceId(Slot? slot, BooruSearchView view) =>
        slot?.IsSafebooru == true ? BooruTabTitles.SafeSource : view.ProviderId;

    internal string Title(int id, Config? config, string blank, Func<string, string> post)
    {
        Slot? slot = Find(id);
        return slot?.CustomTitle ?? FormatTitle(slot, TabView(id), config, blank, post);
    }

    internal string Title(int id, BooruSearchView? snapshot, Config? config, string blank, Func<string, string> post)
    {
        Slot? slot = Find(id);
        return slot?.CustomTitle ?? FormatTitle(slot, snapshot, config, blank, post);
    }

    private string FormatTitle(Slot? slot, BooruSearchView? snapshot, Config? config, string blank, Func<string, string> post)
    {
        BooruSearchView view = snapshot ?? _search.NewDefaultSourceView();
        string query = view.ExecutedQuery is { Length: > 0 } executed ? executed
            : view.ExecutedPostId is { } postId ? post(postId) : blank;
        string sourceId = TitleSourceId(slot, view);
        string prefix = BooruTabTitles.Prefix(sourceId, view.InstanceId, view.ProviderName, config?.BooruTabSourcePrefixes);
        return BooruTabTitles.Format(config?.BooruTabTitleFormat, prefix, query, view.Rows.Length);
    }

    private static bool HasStartDraft(BooruSearchView view) => view.Input.Length > 0 || view.Mode != BooruInputMode.Tags;

    private Slot? Find(int? id) => _slots.Find(slot => slot.Id == id && !slot.IsDeferred);

    private void Store()
    {
        if (Find(_activeId) is { } active) active.Snapshot = _search.ParkPreviewBodies(_search.View);
    }
}
