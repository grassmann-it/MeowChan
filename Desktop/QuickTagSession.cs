using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Desktop.Localization;
using MeowChan.Tags;

namespace MeowChan.Desktop;

/// <summary>
/// Why the quick tag surface offers a suggestion (PLAN-SCHNELL-TAGGEN §2.2). The strongest contribution names the chip; the
/// text is shown in its tooltip and accessible name so the ranking stays explainable.
/// </summary>
internal enum QuickTagReason { Frequent, Recent, Thread, Neighbour, SameFile, FileName, Title, SourceTag, Stamp }

/// <summary>
/// One ranked suggestion of the quick tag strip: an own tag (<see cref="Id"/>) or a name that choosing creates as an own tag
/// (a provider source tag or a title marker; <see cref="Id"/> null). <see cref="Score"/> is the context score of the ranking,
/// <see cref="Detail"/> an optional value of the reason text (the board of a <see cref="QuickTagReason.SameFile"/> copy).
/// The context ranking (TP0, <c>RankedTagSuggestion</c>) maps onto this record one to one: tag, score, strongest reason, uses.
/// </summary>
internal sealed record QuickTagSuggestion(PrivateTagName Name, TagId? Id, double Score, QuickTagReason Reason, int Uses, string? Detail = null)
{
    /// <summary>True when choosing it creates an own tag of this name instead of assigning an existing one.</summary>
    internal bool CreatesTag => Id == null;
}

/// <summary>What the strip asks for: the shown tags, tags it must never offer (already carried) and how many chips fit.</summary>
internal sealed record QuickTagSuggestionRequest(PrivateTagStoreSnapshot Snapshot, IReadOnlySet<TagId> Excluded, int Limit);

/// <summary>
/// Supplies the suggestion strip for an empty field, best first. Offline only and cheap per call (the surface asks after every
/// change and medium switch). The context source of TP0 implements it; <see cref="FrequentQuickTagSuggestions"/> is the default.
/// </summary>
internal interface IQuickTagSuggestionSource
{
    IReadOnlyList<QuickTagSuggestion> Suggest(QuickTagSuggestionRequest request);
}

/// <summary>
/// The suggestion source without context: the most used own tags (Q4 of the plan), scored min(3, log2(uses + 1)). Used until a
/// host passes the context source, and wherever no context exists.
/// </summary>
internal sealed class FrequentQuickTagSuggestions : IQuickTagSuggestionSource
{
    internal static readonly FrequentQuickTagSuggestions Instance = new();

    public IReadOnlyList<QuickTagSuggestion> Suggest(QuickTagSuggestionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return TagSuggestionIndex.For(request.Snapshot).MostUsed(request.Excluded, request.Limit)
            .Where(item => item.Id != null)
            .Select(item => new QuickTagSuggestion(item.Name, item.Id, Math.Min(3, Math.Log2(item.Uses + 1)), QuickTagReason.Frequent, item.Uses))
            .ToArray();
    }
}

/// <summary>A suggestion source from a function, for hosts that compute the context themselves and for tests.</summary>
internal sealed class DelegateQuickTagSuggestions(Func<QuickTagSuggestionRequest, IReadOnlyList<QuickTagSuggestion>> suggest) : IQuickTagSuggestionSource
{
    private readonly Func<QuickTagSuggestionRequest, IReadOnlyList<QuickTagSuggestion>> _suggest = suggest ?? throw new ArgumentNullException(nameof(suggest));
    public IReadOnlyList<QuickTagSuggestion> Suggest(QuickTagSuggestionRequest request) => _suggest(request);
}

/// <summary>
/// Limits of the quick tag surface. Each one is a setting (TP5: <c>QuickTagUndoDepth</c>, <c>QuickTagSuggestionCount</c>,
/// <c>QuickTagMarkedMediaLimit</c>); a host without the setting uses the defaults. Out-of-range values are clamped, never refused.
/// </summary>
internal sealed record QuickTagOptions
{
    internal const int DefaultUndoDepth = 20, MinimumUndoDepth = 1, MaximumUndoDepth = 100;
    internal const int DefaultSuggestionCount = 9, MinimumSuggestionCount = 3, MaximumSuggestionCount = 18;
    /// <summary>
    /// The most suggestions the gallery tag panel ranks when its height allows more than <see cref="SuggestionCount"/> (<c>QuickTagPanelSuggestionLimit</c>).
    /// Only as many chips as fit are built; this bounds the ranking, never the number of controls.
    /// </summary>
    internal const int DefaultPanelSuggestionLimit = 60, MinimumPanelSuggestionLimit = 9, MaximumPanelSuggestionLimit = 200;
    /// <summary>Media the gallery lets the user mark for one tag change (<c>QuickTagMarkedMediaLimit</c>, E4). The write stays
    /// under <c>PrivateTagStore.MaximumMediaAssignments</c>, which the maximum never exceeds.</summary>
    internal const int DefaultMarkedMediaLimit = 500, MinimumMarkedMediaLimit = 10, MaximumMarkedMediaLimit = 5000;
    /// <summary>Suggestions 1–9 get a number and the Alt/⌘ shortcut; more chips are shown without one.</summary>
    internal const int NumberedSuggestions = 9;
    /// <summary>The stamp size (PT5, setting <c>TagStampSize</c> with PT7): the most tags the stamp set holds.</summary>
    internal const int DefaultStampSize = 9, MinimumStampSize = 1, MaximumStampSize = 18;
    internal static readonly QuickTagOptions Default = new();

    internal int UndoDepth { get; init; } = DefaultUndoDepth;
    internal int SuggestionCount { get; init; } = DefaultSuggestionCount;
    internal int PanelSuggestionLimit { get; init; } = DefaultPanelSuggestionLimit;
    internal int MarkedMediaLimit { get; init; } = DefaultMarkedMediaLimit;

    /// <summary>The marked-media limit inside its range and below what one tag write accepts.</summary>
    internal static int ClampMarkedMediaLimit(int value) =>
        Math.Clamp(value, MinimumMarkedMediaLimit, Math.Min(MaximumMarkedMediaLimit, PrivateTagStore.MaximumMediaAssignments));

    internal int StampSize { get; init; } = DefaultStampSize;

    /// <summary>The stamp a host shares between its surfaces: the saved names, cut to the (clamped) stamp size.</summary>
    internal QuickTagStamp CreateStamp(IEnumerable<string?>? savedNames = null) => new(savedNames, Normalized().StampSize);

    internal QuickTagOptions Normalized() => this with
    {
        UndoDepth = Math.Clamp(UndoDepth, MinimumUndoDepth, MaximumUndoDepth),
        SuggestionCount = Math.Clamp(SuggestionCount, MinimumSuggestionCount, MaximumSuggestionCount),
        PanelSuggestionLimit = Math.Clamp(PanelSuggestionLimit, MinimumPanelSuggestionLimit, MaximumPanelSuggestionLimit),
        MarkedMediaLimit = ClampMarkedMediaLimit(MarkedMediaLimit),
        StampSize = Math.Clamp(StampSize, MinimumStampSize, MaximumStampSize)
    };
}

// Captured before any tag writes and invoked immediately before reporting completion.
internal delegate ValueTask<bool?> StampCompletionCheck(CancellationToken token);

/// <summary>
/// What the quick tag surface writes to: one exact media file (<see cref="MediaTagSession"/>) or the chosen occurrences of a
/// selection (<see cref="MediaSelectionTagSession"/>). Both sessions keep their frozen subjects, one-write semantics and errors;
/// this only gives them one shape. Create with <see cref="QuickTagTarget.For(MediaTagSession)"/>.
/// </summary>
internal interface IQuickTagTarget
{
    /// <summary>Null while the tag index is unavailable; then nothing can be changed.</summary>
    PrivateTagStoreSnapshot? Snapshot { get; }
    bool Busy { get; }
    string? MessageKey { get; }
    TagDialogChange? LastChange { get; }
    /// <summary>
    /// True after the last write was a revert that finished (<see cref="RevertAsync"/>). A cancelled revert leaves it false
    /// without a <see cref="MessageKey"/>: nothing (or only part) was written back, so it is no success.
    /// </summary>
    bool Undone { get; }
    /// <summary>True for a selection: chips are tri-state and texts count files.</summary>
    bool IsSelection { get; }
    TagCoverage Coverage();
    /// <summary>Freezes the UI context for the live admission check. A stale check returns null.</summary>
    StampCompletionCheck? CaptureStampCompletion() => null;
    Task AddAsync(string name, CancellationToken token);
    Task AddExistingAsync(TagId tag, CancellationToken token);
    Task RemoveAsync(TagId tag, CancellationToken token);
    /// <summary>Writes the reverse of <paramref name="change"/> for exactly its subjects (any earlier step, any medium).</summary>
    Task RevertAsync(TagDialogChange change, CancellationToken token);
    void Reload();
    event Action? Updated;
}

internal static class QuickTagTarget
{
    internal static IQuickTagTarget For(MediaTagSession session, Func<StampCompletionCheck>? captureCompletion = null) =>
        new Single(session ?? throw new ArgumentNullException(nameof(session)), captureCompletion);
    internal static IQuickTagTarget For(MediaSelectionTagSession session, Func<StampCompletionCheck>? captureCompletion = null) =>
        new Selection(session ?? throw new ArgumentNullException(nameof(session)), captureCompletion);

    private sealed class Single(MediaTagSession session, Func<StampCompletionCheck>? captureCompletion) : IQuickTagTarget
    {
        public PrivateTagStoreSnapshot? Snapshot => session.Snapshot;
        public bool Busy => session.Busy;
        public string? MessageKey => session.MessageKey;
        public TagDialogChange? LastChange => session.LastChange;
        public bool Undone => session.Undone;
        public bool IsSelection => false;
        public TagCoverage Coverage() => session.Coverage();
        public StampCompletionCheck? CaptureStampCompletion() => captureCompletion?.Invoke();
        public Task AddAsync(string name, CancellationToken token) => session.AddAsync(name, token);
        public Task AddExistingAsync(TagId tag, CancellationToken token) => session.AddExistingAsync(tag, token);
        public Task RemoveAsync(TagId tag, CancellationToken token) => session.RemoveAsync(tag, token);
        public Task RevertAsync(TagDialogChange change, CancellationToken token) => session.RevertAsync(change, token);
        public void Reload() => session.Reload();
        public event Action? Updated { add => session.Updated += value; remove => session.Updated -= value; }
    }

    private sealed class Selection(MediaSelectionTagSession session, Func<StampCompletionCheck>? captureCompletion) : IQuickTagTarget
    {
        public PrivateTagStoreSnapshot? Snapshot => session.Snapshot;
        public bool Busy => session.Busy;
        public string? MessageKey => session.MessageKey;
        public TagDialogChange? LastChange => session.LastChange;
        public bool Undone => session.Undone;
        public bool IsSelection => true;
        public TagCoverage Coverage() => session.Coverage();
        public StampCompletionCheck? CaptureStampCompletion() => captureCompletion?.Invoke();
        public Task AddAsync(string name, CancellationToken token) => session.AddAsync(name, token);
        public Task AddExistingAsync(TagId tag, CancellationToken token) => session.AddExistingAsync(tag, token);
        public Task RemoveAsync(TagId tag, CancellationToken token) => session.RemoveAsync(tag, token);
        public Task RevertAsync(TagDialogChange change, CancellationToken token) => session.RevertAsync(change, token);
        public void Reload() => session.Reload();
        public event Action? Updated { add => session.Updated += value; remove => session.Updated -= value; }
    }
}

/// <summary>What the status line of the surface says after the last attempt.</summary>
internal enum QuickTagStatusKind
{
    None, Added, Removed, UndoneAdd, UndoneRemove, Error, Unavailable,
    /// <summary>The stamp was applied: <see cref="QuickTagStatus.Name"/> lists the tags it gave.</summary>
    StampApplied,
    /// <summary>The stamp is empty or the target already carries all of it: nothing was written.</summary>
    StampEmpty, StampComplete,
    StampAdded, StampRemoved,
    /// <summary>One entry added several tags, resolved an alias, or named tags the target already had.</summary>
    AddedSeveral,
    /// <summary>A tag was refused because the stamp holds its most (<see cref="QuickTagStatus.Files"/> = the limit).</summary>
    StampFull
}

/// <summary>How one run of the stamp ended, judged by what the bound target carries afterwards.</summary>
internal enum QuickTagStampOutcome
{
    /// <summary>Nothing was tried: the session was busy, the stamp is empty or none of its names is an existing tag.</summary>
    None,
    /// <summary>Every stamp tag is on every file of the target and the full scope is still admitted.</summary>
    Complete,
    /// <summary>Some tags were written before the run stopped or the full scope was refused.</summary>
    Partial,
    /// <summary>The run was tried and nothing was written; the status keeps the reason.</summary>
    Refused
}

/// <summary>
/// The result of <see cref="QuickTagSession.ApplyStampWithOutcomeAsync"/>: the outcome, how many tags were written and the target the
/// stamp was bound to when it started (a switch of the session's target meanwhile is not followed by the run).
/// </summary>
internal sealed record QuickTagStampResult(QuickTagStampOutcome Outcome, int Given, bool Attempted, IQuickTagTarget? Target)
{
    internal static readonly QuickTagStampResult None = new(QuickTagStampOutcome.None, 0, false, null);

    internal bool Complete => Outcome == QuickTagStampOutcome.Complete;

    /// <summary>
    /// True when a host may finish the medium it shows: the stamp is complete on <paramref name="current"/>, the target the host
    /// shows now (a medium the gallery moved away from meanwhile is no longer the one to finish). A partial or refused run never does.
    /// </summary>
    internal bool FinishesMedium(IQuickTagTarget? current) => Complete && Target != null && ReferenceEquals(Target, current);
}

/// <summary>
/// The status line: the last change (polite), its undo, or a refused write (assertive, kept until the next successful change).
/// </summary>
internal sealed record QuickTagStatus(QuickTagStatusKind Kind, string Name = "", int Files = 0, string? MessageKey = null, string? Medium = null,
    string? StampAddedNames = null, IReadOnlyList<TagEntryItem>? AddedTags = null, string? AlreadyPresent = null)
{
    internal static readonly QuickTagStatus None = new(QuickTagStatusKind.None);
    internal bool IsError => Kind is QuickTagStatusKind.Error or QuickTagStatusKind.Unavailable or QuickTagStatusKind.StampFull;

    internal string Text => Kind switch
    {
        QuickTagStatusKind.Added => Files > 1 ? Texts.Count("tags.dialog.addedMany", Files, Name, Files) : Texts.T("tags.dialog.added", Name),
        QuickTagStatusKind.Removed => Files > 1 ? Texts.Count("tags.dialog.removedMany", Files, Name, Files) : Texts.T("tags.dialog.removed", Name),
        // An undo that reached a step of another medium (the gallery panel moved on) names that medium.
        QuickTagStatusKind.UndoneAdd => Medium == null ? Texts.T("tags.quick.status.undoneAdd", Name) : Texts.T("tags.quick.status.undoneAddOn", Name, Medium),
        QuickTagStatusKind.UndoneRemove => Medium == null ? Texts.T("tags.quick.status.undoneRemove", Name) : Texts.T("tags.quick.status.undoneRemoveOn", Name, Medium),
        QuickTagStatusKind.Error => string.Join(" ", new[] { Texts.T(MessageKey ?? "tags.error.other"), ErrorDetail() }
            .Where(part => !string.IsNullOrEmpty(part))),
        QuickTagStatusKind.Unavailable => Texts.T("tags.unavailable"),
        QuickTagStatusKind.StampApplied => Texts.T("tags.quick.stamp.applied", Name),
        QuickTagStatusKind.StampEmpty => Texts.T("tags.quick.stamp.emptyStatus"),
        QuickTagStatusKind.StampComplete => Texts.T("tags.quick.stamp.complete"),
        QuickTagStatusKind.StampAdded => Texts.T("tags.quick.stamp.added", Name),
        QuickTagStatusKind.StampRemoved => Texts.T("tags.quick.stamp.removed", Name),
        QuickTagStatusKind.StampFull => Texts.T("tags.quick.stamp.full", Files),
        // "Added: piss (from pee), cute (new) · Already there: anal": the names the entry gave and the ones the target carried.
        QuickTagStatusKind.AddedSeveral => string.Join(" · ", new[]
        {
            AddedTags is { Count: > 0 } added ? Texts.T("tags.entry.added", TagEntryParser.Describe(added)) : null,
            AlreadyPresent != null ? Texts.T("tags.entry.already", AlreadyPresent) : null
        }
            .Where(part => !string.IsNullOrEmpty(part))),
        _ => string.Empty
    };

    private string? ErrorDetail()
    {
        if (AddedTags is { Count: > 0 } kept) return Texts.T("tags.entry.kept", TagEntryParser.Describe(kept));
        return StampAddedNames is { } names ? Texts.T("tags.entry.added", names) : null;
    }
}

/// <summary>One tag carried by the target: by every file (<see cref="TagToggleState.All"/>) or, in a selection, by some.</summary>
internal sealed record QuickTagAssignment(PrivateTagDefinition Tag, TagToggleState State, int Carriers, int Total);

/// <summary>
/// The model of one quick tag panel or popover: the target it writes to (switchable while the gallery moves on), a multi-step
/// undo stack and the status line. Every change is one write of the wrapped session; an undo writes the exact reverse for the
/// subjects that change touched, so undoing an older step never resets other tags. The stack lives as long as the surface
/// (a medium switch is no reset) and keeps at most <see cref="UndoDepth"/> steps. A tag a change created stays in the
/// vocabulary after its undo. No UI and no storage.
/// </summary>
internal sealed class QuickTagSession : IDisposable
{
    private readonly List<TagDialogChange> _undo = new();
    private Func<MediaTagSubject, bool>? _canUndoSubject;
    // Where each step was made (the target and the host's name for it), so an undo can say when it reaches another medium.
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<TagDialogChange, StepOrigin> _origins = new();
    private IQuickTagTarget _target;
    private bool _running;
    // True while the writes of one entry are made: they are joined into one undo step afterwards and meanwhile do not trim the stack.
    private bool _joining;
    private bool _disposed;
    private int _appliedCount;

    /// <param name="stamp">The stamp set shared by the surfaces of a profile; a session without one has its own empty stamp.</param>
    internal QuickTagSession(IQuickTagTarget target, int undoDepth = QuickTagOptions.DefaultUndoDepth, QuickTagStamp? stamp = null)
    {
        _target = target ?? throw new ArgumentNullException(nameof(target));
        UndoDepth = Math.Clamp(undoDepth, QuickTagOptions.MinimumUndoDepth, QuickTagOptions.MaximumUndoDepth);
        Stamp = stamp ?? new QuickTagStamp();
        _target.Updated += OnTargetUpdated;
        Stamp.Changed += OnStampChanged;
    }

    /// <summary>The stamp set (PT5): tags offered first and given to the target together by <see cref="ApplyStampAsync"/>.</summary>
    internal QuickTagStamp Stamp { get; }

    /// <summary>Ids of the stamp tags that exist now, in stamp order (a name no tag carries is skipped).</summary>
    internal IReadOnlyList<TagId> StampSet => Stamp.Resolve(Snapshot).Select(tag => tag.Id).ToArray();

    internal bool InStamp(TagId tag) => Snapshot?.Find(tag) is { } definition && Stamp.Contains(definition.Name);

    internal IQuickTagTarget Target => _target;

    /// <summary>Keeps the gallery's own metadata notifications from interrupting a multi-tag write.</summary>
    internal Func<Func<Task>, Task>? HoldTarget { get; set; }

    /// <summary>The host's name for the medium of the target (the gallery panel: the file name); set before <see cref="Retarget"/>.
    /// Steps remember it, and an undo of a step made on another target names that medium in the status. Null: never named.</summary>
    internal string? Label { get; set; }
    internal int UndoDepth { get; }
    /// <summary>The undoable steps, oldest first; the last one is undone next.</summary>
    internal IReadOnlyList<TagDialogChange> UndoSteps => _undo;
    internal PrivateTagStoreSnapshot? Snapshot => _target.Snapshot;
    internal bool Busy => _running || _target.Busy;
    internal bool Ready => !_disposed && Snapshot != null && !Busy;
    private StepOrigin? UndoOrigin => _undo.Count > 0 && _origins.TryGetValue(_undo[^1], out StepOrigin? origin) ? origin : null;
    internal bool HasUndoTarget => UndoOrigin?.Target.Snapshot != null;
    internal bool CanUndo => !_disposed && !Busy && UndoOrigin?.Target is { Snapshot: not null, Busy: false };
    internal bool IsSelection => _target.IsSelection;
    internal QuickTagStatus Status => Snapshot != null || _status.Kind is QuickTagStatusKind.UndoneAdd or QuickTagStatusKind.UndoneRemove or QuickTagStatusKind.Error
        ? _status : new QuickTagStatus(QuickTagStatusKind.Unavailable);
    private QuickTagStatus _status = QuickTagStatus.None;

    /// <summary>Raised after every state change of the session or its target, on the thread that caused it.</summary>
    internal event Action? Updated;
    /// <summary>Every accepted change (not undos): the recently-used memory of the context ranking listens here.</summary>
    internal event Action<TagDialogChange>? Applied;

    internal void RetainUndoSubjects(Func<MediaTagSubject, bool> canUndoSubject)
    {
        _canUndoSubject = canUndoSubject;
        _status = QuickTagStatus.None;
        if (!_joining) Trim();
        Updated?.Invoke();
    }

    /// <summary>
    /// Writes to another target from now on (the gallery panel follows the shown medium; marking turns it into a selection).
    /// The undo stack and the status stay: each step remembers its own subjects.
    /// </summary>
    internal void Retarget(IQuickTagTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (ReferenceEquals(target, _target)) return;
        _target.Updated -= OnTargetUpdated;
        _target = target;
        if (!_disposed) _target.Updated += OnTargetUpdated;
        Updated?.Invoke();
    }

    internal TagCoverage Coverage() => Snapshot == null ? TagCoverage.Empty : _target.Coverage();

    internal TagToggleState StateOf(TagId tag) => Coverage().StateOf(tag);

    /// <summary>Tags carried by at least one file of the target, in vocabulary order.</summary>
    internal IReadOnlyList<QuickTagAssignment> Assignments()
    {
        if (Snapshot is not { } snapshot) return Array.Empty<QuickTagAssignment>();
        TagCoverage coverage = _target.Coverage();
        return snapshot.Tags.Where(tag => coverage.Carriers.GetValueOrDefault(tag.Id) > 0)
            .Select(tag => new QuickTagAssignment(tag, coverage.StateOf(tag.Id), coverage.Carriers.GetValueOrDefault(tag.Id), coverage.Total))
            .ToArray();
    }

    /// <summary>Tags the strip never offers: every tag that at least one file already carries (those are chips).</summary>
    internal IReadOnlySet<TagId> Carried() => Coverage().Carriers.Where(item => item.Value > 0).Select(item => item.Key).ToHashSet();

    /// <summary>Tags the field does not suggest: those on every file. A tag only some files carry can still be typed to give it to all.</summary>
    internal IReadOnlySet<TagId> OnAll()
    {
        TagCoverage coverage = Coverage();
        return coverage.Carriers.Where(item => coverage.StateOf(item.Key) == TagToggleState.All).Select(item => item.Key).ToHashSet();
    }

    /// <summary>
    /// Create-or-get by name and give it to the target (Enter, comma, a "new" suggestion). The text may name several tags
    /// (<see cref="TagEntryParser"/>: spaces, quotes, commas, semicolons, line breaks), each resolved through the alias table;
    /// see <see cref="AddEntryAsync"/>.
    /// </summary>
    internal Task AddAsync(string? name, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(name)) return Task.CompletedTask;
        TagEntry entry = TagEntryParser.Parse(name, Snapshot);
        // One plain name: the single write as before (an invalid name reports its own error there).
        if (TagEntryParser.IsPlain(entry, name)) return RunAsync(target => target.AddAsync(name, token));
        if (entry.Items.Count > 1 && HoldTarget is { } hold)
            return hold(() => AddEntryAsync(entry, token));
        return AddEntryAsync(entry, token);
    }

    /// <summary>Assigns existing own tags to the displayed medium as a single undo step.</summary>
    internal Task ApplyFocusTagsAsync(IReadOnlyList<PrivateTagDefinition> tags, CancellationToken token = default)
    {
        if (!Ready || IsSelection || _joining || Snapshot is not { } snapshot) return Task.CompletedTask;
        TagCoverage coverage = Coverage();
        TagEntryItem[] missing = tags.Select(tag => tag.Id).Distinct()
            .Where(id => coverage.StateOf(id) != TagToggleState.All)
            .Select(snapshot.Find).OfType<PrivateTagDefinition>()
            .Select(tag => new TagEntryItem(tag.Name.Display, tag.Name, tag.Id, null)).ToArray();
        return missing.Length == 0 ? Task.CompletedTask : AddEntryAsync(new TagEntry(missing, []), token);
    }

    /// <summary>
    /// Adds the tags of one parsed entry in typed order, bound to the target the entry started on: one write per tag, but ONE undo step
    /// for the whole entry (one Undo takes every tag it gave back). A tag every file already carries is skipped and named as already
    /// there. The first refused write stops the run with its error; tags written before it stay, are named in the status and are one
    /// undo step too. Afterwards the status lists what was added (with the names an alias mapped and the tags the entry created) and
    /// what was there already ("Added: piss (from pee), cute (new) · Already there: anal"). A text that is no tag name, or names too many
    /// tags, is refused whole before anything is written.
    /// </summary>
    internal async Task AddEntryAsync(TagEntry entry, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (!Ready || _joining) return;
        if (entry.TooMany || entry.Invalid.Count > 0)
        {
            _status = new QuickTagStatus(QuickTagStatusKind.Error, MessageKey: entry.TooMany ? "tags.entry.tooMany" : "tags.error.invalidName");
            Updated?.Invoke();
            return;
        }
        IQuickTagTarget bound = _target;
        List<TagEntryItem> added = new(), already = new();
        List<TagDialogChange> steps = new();
        bool failed = false;
        // The steps of this entry are joined below; until then none of them may push an older step out of the stack.
        _joining = true;
        try
        {
            foreach (TagEntryItem item in entry.Items)
            {
                if (token.IsCancellationRequested || !Ready || !ReferenceEquals(_target, bound)) break;
                if (item.Id is { } known && StateOf(known) == TagToggleState.All) { already.Add(item); continue; }
                int before = _appliedCount;
                await RunAsync(target => item.Id is { } id ? target.AddExistingAsync(id, token) : target.AddAsync(item.Name.Display, token));
                if (_status.IsError) { failed = true; break; }
                if (_appliedCount != before) { added.Add(item); steps.Add(_undo[^1]); }
                // Nothing changed: the tag was there already (a new name another window created meanwhile).
                else already.Add(item);
            }
        }
        finally
        {
            _joining = false;
            JoinSteps(steps, bound);
        }
        if (failed)
        {
            if (added.Count > 0)
            {
                _status = _status with { AddedTags = added.ToArray() };
                Updated?.Invoke();
            }
            return;
        }
        if (!ReferenceEquals(_target, bound) || added.Count == 0 && already.Count == 0)
        {
            Updated?.Invoke();
            return;
        }
        // A single unmapped tag keeps the ordinary "Added" text of RunAsync.
        if (added is [{ Mapped: false }] && already.Count == 0) return;
        string? alreadyPresent = already.Count == 0 ? null : string.Join(", ", already.Select(item => item.Name.Display));
        _status = new QuickTagStatus(QuickTagStatusKind.AddedSeveral, Files: bound.Coverage().Total,
            AddedTags: added.ToArray(), AlreadyPresent: alreadyPresent);
        Updated?.Invoke();
    }

    // The writes of one entry become one undo step (the entry's own undo = all of its tags), then the stack is cut to its depth.
    private void JoinSteps(List<TagDialogChange> steps, IQuickTagTarget bound)
    {
        if (steps.Count > 1)
        {
            TagDialogChange joined = TagDialogChange.Combine(steps);
            _undo.RemoveAll(change => steps.Any(step => ReferenceEquals(step, change)));
            _undo.Add(joined);
            _origins.AddOrUpdate(joined, new StepOrigin(bound, Label));
        }
        Trim();
    }

    /// <summary>
    /// A chip toggle: a tag on every file is taken off all of them; otherwise (none or some) it is given to all
    /// (the tri-state rule of the selection dialog).
    /// </summary>
    internal Task ToggleAsync(TagId tag, CancellationToken token = default) =>
        StateOf(tag) == TagToggleState.All ? RemoveAsync(tag, token) : RunAsync(target => target.AddExistingAsync(tag, token));

    /// <summary>Takes the tag off every file of the target that carries it.</summary>
    internal Task RemoveAsync(TagId tag, CancellationToken token = default) => RunAsync(target => target.RemoveAsync(tag, token));

    /// <summary>A suggestion chip: an own tag toggles, a name creates the own tag and assigns it.</summary>
    internal Task AcceptAsync(QuickTagSuggestion suggestion, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(suggestion);
        return suggestion.Id is { } id && Snapshot?.Find(id) != null ? ToggleAsync(id, token) : AddAsync(suggestion.Name.Display, token);
    }

    /// <summary>Adds an own tag to the stamp (the chip's context menu); a full stamp refuses it and says so in the status line.</summary>
    internal bool AddToStamp(TagId tag)
    {
        if (Snapshot?.Find(tag) is not { } definition) return false;
        switch (Stamp.Add(definition.Name))
        {
            case QuickTagStampAdd.Full:
                _status = new QuickTagStatus(QuickTagStatusKind.StampFull, definition.Name.Display, Stamp.Capacity);
                Updated?.Invoke();
                return false;
            case QuickTagStampAdd.Added:
                _status = new QuickTagStatus(QuickTagStatusKind.StampAdded, definition.Name.Display);
                Updated?.Invoke();
                return true;
            default:
                return true;
        }
    }

    /// <summary>Takes an own tag out of the stamp; the tag itself and its assignments stay.</summary>
    internal bool RemoveFromStamp(TagId tag)
    {
        if (Snapshot?.Find(tag) is not { } definition || !Stamp.Remove(definition.Name)) return false;
        _status = new QuickTagStatus(QuickTagStatusKind.StampRemoved, definition.Name.Display);
        Updated?.Invoke();
        return true;
    }

    /// <summary>True when applying the stamp would write something: a stamp tag exists that not every file of the target carries.</summary>
    internal bool CanApplyStamp => Ready && StampPending().Count > 0;

    private IReadOnlyList<PrivateTagDefinition> StampPending()
    {
        TagCoverage coverage = Coverage();
        return Stamp.Resolve(Snapshot).Where(tag => coverage.StateOf(tag.Id) != TagToggleState.All).ToArray();
    }

    /// <summary>
    /// Gives every stamp tag that the target does not carry on all its files to the target (the current medium or the whole
    /// selection). One write per tag, each its own undo step, so Ctrl+Z takes the tags back one by one. Nothing already set is
    /// written again. The first refused write stops the run and its error stays in the status line; tags written before it stay
    /// (and stay undoable). Never retargets and never moves on: the host decides what follows from <see cref="ApplyStampWithOutcomeAsync"/>.
    /// </summary>
    /// <returns>How many tags were written.</returns>
    internal async Task<int> ApplyStampAsync(CancellationToken token = default) => (await ApplyStampWithOutcomeAsync(token)).Given;

    /// <summary>
    /// <see cref="ApplyStampAsync"/> with the verdict a host needs to decide whether the medium is finished: the run is
    /// <see cref="QuickTagStampOutcome.Complete"/> only when, afterwards, every stamp tag is on every file of the target it started on
    /// (and no write failed), and the full scope is still admitted. The run is bound to that target. If the gallery moves on,
    /// the remaining tags are not written to the new medium and an unfinished run ends <see cref="QuickTagStampOutcome.Partial"/>.
    /// </summary>
    internal Task<QuickTagStampResult> ApplyStampWithOutcomeAsync(CancellationToken token = default) =>
        ApplyStampWithOutcomeAsync(null, token);

    /// <summary>Applies the stamp as one undo step, including any writes made before a refusal.</summary>
    public async Task<QuickTagStampResult> ApplyStampJoinedAsync(CancellationToken token = default)
    {
        if (!Ready || _joining) return QuickTagStampResult.None;
        IQuickTagTarget bound = _target;
        List<TagDialogChange> steps = new();
        _joining = true;
        try { return await ApplyStampWithOutcomeAsync(steps, token); }
        finally
        {
            _joining = false;
            JoinSteps(steps, bound);
            Updated?.Invoke();
        }
    }

    private async Task<QuickTagStampResult> ApplyStampWithOutcomeAsync(List<TagDialogChange>? steps, CancellationToken token)
    {
        if (!Ready) return QuickTagStampResult.None;
        IQuickTagTarget bound = _target;
        IReadOnlyList<PrivateTagDefinition> pending = StampPending();
        if (pending.Count == 0 && Stamp.Resolve(Snapshot).Count == 0)
        {
            _status = new QuickTagStatus(QuickTagStatusKind.StampEmpty);
            Updated?.Invoke();
            return QuickTagStampResult.None;
        }
        StampCompletionCheck? completion = bound.CaptureStampCompletion();
        List<string> given = new();
        bool failed = false;
        foreach (PrivateTagDefinition tag in pending)
        {
            if (token.IsCancellationRequested || !Ready || !ReferenceEquals(_target, bound)) break;
            int before = _appliedCount;
            await RunAsync(target => target.AddExistingAsync(tag.Id, token));
            if (_status.IsError) { failed = true; break; }
            if (_appliedCount == before) continue;
            given.Add(tag.Name.Display);
            steps?.Add(_undo[^1]);
        }
        QuickTagStampOutcome unfinished = given.Count > 0 ? QuickTagStampOutcome.Partial : QuickTagStampOutcome.Refused;
        if (failed || pending.Count > 0 && !StampCovered(bound))
        {
            if (steps != null && given.Count > 0 && failed)
                _status = _status with { Name = string.Join(", ", given) };
            return new QuickTagStampResult(unfinished, given.Count, true, bound);
        }

        ValueTask<bool?> check = completion?.Invoke(token) ?? new(true);
        bool waiting = !check.IsCompleted;
        try
        {
            if (waiting)
            {
                _running = true;
                if (_status.Kind is QuickTagStatusKind.StampComplete or QuickTagStatusKind.StampApplied) _status = QuickTagStatus.None;
                Updated?.Invoke();
            }
            bool? admitted = await check;
            bool current = !_disposed && !token.IsCancellationRequested && ReferenceEquals(_target, bound);
            bool scopeRefused = current && admitted == false;
            // Both the stamp and its coverage may change during an asynchronous content check.
            bool complete = current && admitted == true && (!waiting || StampCovered(bound));
            if (scopeRefused)
                _status = new QuickTagStatus(QuickTagStatusKind.Error,
                    MessageKey: bound.IsSelection ? "menu.unavailable.selection" : "menu.unavailable.target",
                    StampAddedNames: given.Count == 0 ? null : string.Join(", ", given));
            else if (complete)
                _status = given.Count > 0
                    ? new QuickTagStatus(QuickTagStatusKind.StampApplied, string.Join(", ", given), bound.Coverage().Total)
                    : new QuickTagStatus(QuickTagStatusKind.StampComplete);
            return new QuickTagStampResult(complete ? QuickTagStampOutcome.Complete : unfinished,
                given.Count, pending.Count > 0 || scopeRefused, bound);
        }
        finally
        {
            if (waiting) _running = false;
            Updated?.Invoke();
        }
    }

    // Every existing stamp tag is on every file of the target (a stamp without an existing tag covers nothing).
    private bool StampCovered(IQuickTagTarget target)
    {
        if (target.Snapshot is not { } snapshot) return false;
        IReadOnlyList<PrivateTagDefinition> tags = Stamp.Resolve(snapshot);
        if (tags.Count == 0) return false;
        TagCoverage coverage = target.Coverage();
        return tags.All(tag => coverage.StateOf(tag.Id) == TagToggleState.All);
    }

    /// <summary>
    /// Undoes the newest step for exactly its subjects. A refused undo keeps the step for another try, unless its tag no longer
    /// exists (then there is nothing to restore and the step is dropped). A cancelled undo (closing the surface mid-write) is no
    /// success either: the step stays (reverting it again is idempotent per subject) and the status claims nothing.
    /// </summary>
    internal async Task UndoAsync(CancellationToken token = default)
    {
        if (!CanUndo || UndoOrigin is not { } origin || token.IsCancellationRequested) return;
        TagDialogChange change = _undo[^1];
        IQuickTagTarget target = origin.Target;
        bool fromAnotherTarget = !ReferenceEquals(target, _target);
        string? medium = fromAnotherTarget && !string.IsNullOrWhiteSpace(origin.Label) ? origin.Label : null;
        _running = true;
        try
        {
            Updated?.Invoke();
            if (fromAnotherTarget)
            {
                // Use the current vocabulary revision, but keep the frozen subjects and the origin's write guards.
                target.Reload();
            }
            if (_disposed || token.IsCancellationRequested || !_undo.Contains(change)) return;
            if (target.Snapshot == null)
            {
                _status = new QuickTagStatus(QuickTagStatusKind.Unavailable);
                return;
            }
            await target.RevertAsync(change, token);
            if (!_disposed && !ReferenceEquals(target, _target)) _target.Reload();
            if (_disposed) return;
            if (target.MessageKey is { } key)
            {
                _status = new QuickTagStatus(QuickTagStatusKind.Error, change.Name, change.Subjects.Count, key);
                // A tag that no longer exists has nothing to restore: it leaves the step (an entry's step stays for the others).
                if (target.Snapshot is { } snapshot) DropGoneTags(change, snapshot);
            }
            else if (!target.Undone) _status = QuickTagStatus.None;
            else
            {
                _undo.Remove(change);
                _status = new QuickTagStatus(change.Assigned ? QuickTagStatusKind.UndoneAdd : QuickTagStatusKind.UndoneRemove, change.Name, change.Subjects.Count, Medium: medium);
            }
        }
        finally
        {
            _running = false;
            Updated?.Invoke();
        }
    }

    private void DropGoneTags(TagDialogChange change, PrivateTagStoreSnapshot snapshot)
    {
        TagDialogChange[] alive = change.Parts.Where(part => snapshot.Find(part.Tag) != null).ToArray();
        if (alive.Length == change.Parts.Count) return;
        int at = _undo.FindIndex(step => ReferenceEquals(step, change));
        if (at < 0) return;
        if (alive.Length == 0) { _undo.RemoveAt(at); return; }
        TagDialogChange rest = TagDialogChange.Combine(alive);
        _undo[at] = rest;
        if (_origins.TryGetValue(change, out StepOrigin? origin)) _origins.AddOrUpdate(rest, origin);
    }

    private async Task RunAsync(Func<IQuickTagTarget, Task> write)
    {
        if (!Ready) return;
        IQuickTagTarget target = _target;
        string? label = Label;
        TagDialogChange? before = target.LastChange;
        _running = true;
        try
        {
            // The popover checks its selection on Updated and disposes this session if the post changed.
            Updated?.Invoke();
            if (_disposed) return;
            await write(target);
        }
        finally { _running = false; }
        TagDialogChange? applied = null;
        if (target.MessageKey is { } key) _status = new QuickTagStatus(QuickTagStatusKind.Error, MessageKey: key);
        else if (target.LastChange is { } change && !ReferenceEquals(change, before))
        {
            Push(change);
            _origins.AddOrUpdate(change, new StepOrigin(target, label));
            applied = change;
            _status = new QuickTagStatus(change.Assigned ? QuickTagStatusKind.Added : QuickTagStatusKind.Removed, change.Name, change.Subjects.Count);
        }
        // Nothing changed (the tag was already there): a former error is no longer current.
        else if (_status.IsError) _status = QuickTagStatus.None;
        if (applied != null) { _appliedCount++; Applied?.Invoke(applied); }
        Updated?.Invoke();
    }

    private void Push(TagDialogChange change)
    {
        _undo.Add(change);
        if (!_joining) Trim();
    }

    private void Trim()
    {
        if (_canUndoSubject is { } canUndoSubject) _undo.RemoveAll(step => !step.Subjects.All(canUndoSubject));
        if (_undo.Count > UndoDepth) _undo.RemoveRange(0, _undo.Count - UndoDepth);
    }

    private void OnTargetUpdated() { if (!_disposed) Updated?.Invoke(); }
    private void OnStampChanged() { if (!_disposed) Updated?.Invoke(); }

    private sealed record StepOrigin(IQuickTagTarget Target, string? Label);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _target.Updated -= OnTargetUpdated;
        Stamp.Changed -= OnStampChanged;
        HoldTarget = null;
        Updated = null;
        Applied = null;
    }
}
