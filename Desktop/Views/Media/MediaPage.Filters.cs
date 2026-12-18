using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Threading;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;
using MeowChan.Diagnostics;
using MeowChan.Gallery;
using MeowChan.Ratings;
using MeowChan.Tags;

namespace MeowChan;

// Filters of the media page. They apply live: the index is in memory, so every change filters again.
// A filter part that cannot be evaluated (deleted tag, store unavailable) empties the grid with an
// explanation; it is never dropped, because that would silently show more than asked for.
public sealed partial class MediaPage
{
    private int _tagFilterTagsPerList = ArchiveTagFilter.DefaultTagsPerList;
    internal int ArchiveTagFilterTagsPerListPreference
    {
        get => _tagFilterTagsPerList;
        set => _tagFilterTagsPerList = Math.Clamp(value, ArchiveTagFilter.MinimumTagsPerList, ArchiveTagFilter.MaximumConfigurableTagsPerList);
    }

    // Over a large index every keystroke would filter, sort and group again on the UI thread: the name waits 200 ms
    // after the last edit. Up to SearchImmediateEntries entries filtering is cheap and follows every keystroke.
    private static readonly TimeSpan NameFilterDebounce = TimeSpan.FromMilliseconds(200);
    private int _searchImmediateEntries = 2000;
    internal int SearchImmediateEntries { get => _searchImmediateEntries; set { _searchImmediateEntries = value; UpdateSearchPresentation(); } }
    private readonly SearchBox _nameFilter = new() { Name = "MediaNameFilter", MinWidth = 180, MaxLength = MediaLibraryFilter.MaximumNameLength };
    private readonly SearchScopeChip _searchScope = new() { Name = "MediaSearchScope", Scopes = new[] { SearchScope.Media } };
    private readonly SearchCarryOffer _searchCarryOffer = new() { Name = "MediaSearchCarryOffer" };
    private readonly ComboBox _kindFilter = new() { Name = "MediaKindFilter" };
    private readonly ComboBox _sourceFilter = new() { Name = "MediaSourceFilter" };
    private readonly ComboBox _boardFilter = new() { Name = "MediaBoardFilter" };
    private readonly CheckBox _favoritesOnly = new() { Name = "MediaFavoritesOnly" };
    private readonly CheckBox _withoutMediaTags = new() { Name = "MediaWithoutMediaTags" };
    private readonly ComboBox _minRating = new() { Name = "MediaMinRating" };
    private static readonly MediaFilterTerm[] RatingChoices =
    [
        .. Enumerable.Range(1, 5).Select(MediaFilterTerm.Rating),
        MediaFilterTerm.Unrated(),
        .. Enumerable.Range(1, 5).Select(MediaFilterTerm.ExactRating)
    ];
    private readonly ComboBox _orientationFilter = new() { Name = "MediaOrientationFilter" };
    private readonly ComboBox _labelFilter = new() { Name = "MediaLabelFilter" };
    // The tag part of the surface: one "Add tag…" popover with search; the tags in the filter are the chips of the header row.
    private readonly TagFilterPicker _tagAdd = new() { Name = "MediaTagAdd" };
    // The tag mode is a switch "all | any" beside the tag button (M5); index 0 = every included tag, 1 = at least one.
    private readonly TwoWayToggle _tagMode = new() { Name = "MediaTagMode" };
    private readonly WrapPanel _filterChips = new() { Name = "MediaFilterChips", ItemSpacing = 8, LineSpacing = 8 };
    private readonly TextBlock _filterError = new() { Name = "MediaFilterError", TextWrapping = Avalonia.Media.TextWrapping.Wrap, IsVisible = false };
    private readonly Button _filterRetry = new() { Name = "MediaFilterRetry", Classes = { "link" }, IsVisible = false };
    private string? _filterErrorKey;
    // M2: the term set is the one truth of the filter. The section's combos and check boxes show it (SyncFilterControls) and write
    // it (EditTerms); the chips and the "+ Filter" picker read and write it the same way. Two parts stay outside the set: the
    // file name lives in the search field (it filters live and debounced) and joins the set when the filter is read, and the tag
    // mode (all / at least one) is a property of the tag terms, not a term.
    private readonly List<MediaFilterTerm> _terms = new();
    // Where the words of the search text are looked for (the in: token, the row under the field). It belongs to the text, not to the set:
    // it survives an empty box and goes with "Reset filters", the clear mark of the field and the name chip (MediaPage.Breakdown.cs).
    private MediaTextFields _textScope = MediaTextFields.All;
    private string? _threadTitle;
    private MediaLibraryUserData _userData = MediaLibraryUserData.Unavailable;
    // T1: which occurrences lack media tags, decided once per index and tag state; the status line counts the tiles among the matches.
    private MediaLibraryUntagged? _untagged;
    private int? _untaggedTiles;
    private readonly TextBlock _untaggedText = new() { TextWrapping = Avalonia.Media.TextWrapping.NoWrap };
    private readonly Button _untaggedLink = new() { Name = "MediaUntaggedCount", Padding = new Thickness(0), MinHeight = 0, BorderThickness = new Thickness(0),
        Classes = { "link" }, IsVisible = false, VerticalAlignment = VerticalAlignment.Center };
    private FilterOptions? _filterOptions;
    private Lazy<FilterOptions>? _filterOptionsWork;
    private long _filterOptionsRevision;
    private SourceOptionsView? _optionsFor;
    private bool _filterFailed;
    private bool _filterActive;
    private Window? _owner;
    private readonly Border _filterFieldsSlot = new() { Name = "MediaFilterFieldsSlot" };
    private bool _filterFieldsBuilt, _filterFieldsLocalized, _filterFieldsSyncPending;
    private CancellationTokenSource? _userDataPreparing;
    private MediaLibraryUserDataSources _userDataPreparingSources;
    private long _userDataRevision;
    private Task _userDataTask = Task.CompletedTask;

    // Summary: the entry a combo shows while the set holds more than one value of its field ("2 types", "Excluded: 1"); it adds nothing.
    private sealed record SourceChoice(MediaFilterTerm? Term, string Label, MediaSourceKind? Group = null, bool Summary = false, int? Count = null)
    {
        public override string ToString() => Count is { } count ? Texts.T("media.filter.sourceKind.count", Label, count) : Label;
    }
    private sealed record BoardChoice(string? Source, string? Board, string Label, bool Summary = false) { public override string ToString() => Label; }

    internal bool PersonFilterEnabled { get; set; }
    private bool ShowFilterAdd => ActiveFilterCount > 0 || _userData.PersonSnapshot?.Persons.Count > 0
        || (PersonFilterEnabled && _userData.PersonSnapshot == null);

    /// <summary>Reads the published profile metadata. Null parts are unavailable.</summary>
    internal Func<MediaLibraryUserData>? ReadUserData { get; set; }
    /// <summary>Reads the immutable published source snapshots before any lookup dictionary is built.</summary>
    internal Func<MediaLibraryUserDataSources>? ReadUserDataSources { get; set; }
    /// <summary>Returns the host's last cached lookup view so unchanged sources reuse it in O(1).</summary>
    internal Func<MediaLibraryUserData?>? TryGetCachedUserData { get; set; }
    /// <summary>Publishes a newly built lookup view back to the host cache.</summary>
    internal Action<MediaLibraryUserData>? CacheUserData { get; set; }
    /// <summary>Completes when any off-dispatcher user-data lookup preparation finishes or is superseded.</summary>
    internal Task UserDataTask => _userDataTask;
    internal string? FilterError => _filterError.IsVisible ? _filterError.Text : null;
    internal Button FilterRetryButton => _filterRetry;
    internal WrapPanel FilterChips => _filterChips;

    /// <summary>The filter as terms, in chip order: the set plus the file name typed in the search field (tests and smokes).</summary>
    internal IReadOnlyList<MediaFilterTerm> FilterTerms => MediaFilterTermSet.Ordered(AllTerms());

    private IEnumerable<MediaFilterTerm> AllTerms()
    {
        foreach (MediaFilterTerm term in _terms) yield return term;
        // A text without a word (white space, an empty phrase "") is no filter: no term, no chip, and no scope (the scope survives
        // an empty box in _textScope; it is a term again as soon as the box holds words).
        if (!MediaLibraryFilter.HasText(_nameFilter.Text)) yield break;
        if (_textScope != MediaTextFields.All) yield return MediaFilterTerm.In(_textScope);
        yield return MediaFilterTerm.Name(_nameFilter.Text!);
    }

    private bool HasField(MediaFilterField field) => _terms.Any(term => term.Field == field);
    private MediaFilterTerm? Included(MediaFilterField field) => _terms.FirstOrDefault(term => term.Field == field && !term.Exclude);
    private IEnumerable<Guid> TagTerms(bool exclude) =>
        _terms.Where(term => term.Field == MediaFilterField.Tag && term.Exclude == exclude).Select(term => Guid.Parse(term.Value));
    private bool HasTag(Guid id) => MediaFilterTermSet.Contains(_terms, MediaFilterTerm.Tag(id));
    private IReadOnlySet<TagId> UsedTags() => _terms.Where(term => term.Field == MediaFilterField.Tag).Select(term => new TagId(Guid.Parse(term.Value))).ToHashSet();

    /// <summary>Replaces the set by <paramref name="change"/>'s result, mirrors it into the section and filters again.</summary>
    private void EditTerms(Func<IReadOnlyList<MediaFilterTerm>, IReadOnlyList<MediaFilterTerm>> change)
    {
        IReadOnlyList<MediaFilterTerm> next = change(_terms.ToArray());
        _terms.Clear(); _terms.AddRange(next);
        if (!HasField(MediaFilterField.Thread)) _threadTitle = null;
        SyncFilterControls();
        RenderTagOptions();
        FilterEdited();
    }

    // Whether the set with the file name still makes one filter (ToFilter refuses e.g. every type excluded).
    private bool IsValidFilter(IEnumerable<MediaFilterTerm> terms)
    {
        // The scope of the text is kept outside the set (_textScope); a set that brings its own (a query being admitted) wins over it.
        IReadOnlyList<MediaFilterTerm> given = terms as IReadOnlyList<MediaFilterTerm> ?? terms.ToArray();
        bool scoped = given.Any(term => term.Field == MediaFilterField.In);
        try { _ = MediaFilterTerms.ToFilter(given.Concat(AllTerms().Where(term => term.Field == MediaFilterField.Name || (term.Field == MediaFilterField.In && !scoped)))); return true; }
        catch (ArgumentException) { return false; }
    }

    private Control BuildFilterRow()
    {
        InstallFilterHandoffInterruption();
        AutomationProperties.SetLiveSetting(_filterError, AutomationLiveSetting.Assertive);
        _filterRetry.Click += (_, _) => RetryFilterData();
        _nameFilter.QueryChanged += (_, _) => { if (!_lifetime.IsCancellationRequested) { ClearQueryHint(); FilterEdited(); } };
        _searchScope.CarryActions = SearchCarryActions;
        AttachedToVisualTree += (_, _) =>
        {
            _owner = TopLevel.GetTopLevel(this) as Window;
            if (_owner != null) _owner.Activated += OnOwnerActivated;
        };
        DetachedFromVisualTree += (_, _) =>
        {
            if (_owner != null) _owner.Activated -= OnOwnerActivated;
            _owner = null;
        };
        _filters.IsCheckedChanged += (_, _) =>
        {
            if (_filters.IsChecked == true)
            {
                BeginFilterOpenMeasurement();
                EnsureFilterFieldsBuilt();
            }
            else EndFilterOpenMeasurement();
        };
        if (!_deferSetup) return EnsureFilterFieldsBuilt();
        return _filterFieldsSlot;
    }

    private Control EnsureFilterFieldsBuilt()
    {
        if (_filterFieldsBuilt) return _filterFieldsSlot.Child ?? _filterFieldsSlot;
        _filterFieldsBuilt = true;
        Control row = BuildFilterFields(); // the grid of the fields (MediaPage.FilterGrid.cs)
        _tagAdd.Snapshot = () => _userData.TagSnapshot;
        _tagAdd.Used = UsedTags;
        _tagAdd.Picked = (id, exclude) => TryIncludeOrExclude(id, !exclude);
        _tagMode.SelectionChanged += (_, _) => FilterEdited();
        // The fields write the term set; a sound choice implies videos (MediaFilterTermSet), and another type drops the sound.
        _kindFilter.SelectionChanged += (_, _) =>
        {
            int index = _kindFilter.SelectedIndex;
            if (_localizing || index is < 0 or > (int)MediaLibraryKindFilter.Other) return; // the "2 types" summary adds nothing
            EditTerms(terms => index == 0 ? MediaFilterTermSet.WithTypes(terms) : MediaFilterTermSet.WithTypes(terms, (MediaLibraryKindFilter)index));
        };
        _orientationFilter.SelectionChanged += (_, _) =>
        {
            int index = _orientationFilter.SelectedIndex;
            if (_localizing || index < 0 || index > MediaFilterTerm.Orientations.Count) return;
            EditTerms(terms => index == 0 ? MediaFilterTermSet.WithoutField(terms, MediaFilterField.Orientation)
                : MediaFilterTermSet.With(terms, MediaFilterTerm.Orientation(MediaFilterTerm.Orientations[index - 1])));
        };
        _soundFilter.SelectionChanged += (_, _) =>
        {
            if (_localizing || _soundFilter.SelectedIndex < 0) return;
            EditTerms(terms => _soundFilter.SelectedIndex == 0 ? MediaFilterTermSet.WithoutField(terms, MediaFilterField.Sound)
                : MediaFilterTermSet.With(terms, MediaFilterTerm.Sound((MediaLibrarySoundFilter)_soundFilter.SelectedIndex)));
        };
        _sourceFilter.SelectionBoxItemTemplate = new FuncDataTemplate<SourceChoice>((choice, _) => new TextBlock { Text = choice?.ToString() });
        _sourceFilter.ItemTemplate = new FuncDataTemplate<SourceChoice>((choice, _) =>
        {
            CountedPopupOption option = new();
            option.Update(choice?.Label ?? string.Empty, choice?.Count);
            return new ContentPresenter
            {
                Content = option,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Margin = choice is { Term.Field: MediaFilterField.Source, Group: not null } ? new Thickness(16, 0, 0, 0) : default,
                [!ContentPresenter.ContentTemplateProperty] = new DynamicResourceExtension("Workspace.CountedPopupOption")
            };
        });
        _sourceFilter.SelectionChanged += (_, _) =>
        {
            if (_localizing || _sourceFilter.SelectedItem is not SourceChoice { Summary: false } choice) return;
            EditTerms(terms => SelectSource(terms, choice));
        };
        _boardFilter.SelectionChanged += (_, _) =>
        {
            if (_localizing || _boardFilter.SelectedItem is not BoardChoice { Summary: false } choice) return;
            EditTerms(terms => choice is { Board: { } board, Source: { } source } ? MediaFilterTermSet.With(terms, MediaFilterTerm.Board(source, board))
                : MediaFilterTermSet.WithoutField(terms, MediaFilterField.Board, exclude: false));
        };
        _minRating.SelectionChanged += (_, _) =>
        {
            if (_localizing || _minRating.SelectedIndex < 0) return;
            EditTerms(terms => _minRating.SelectedIndex == 0 ? MediaFilterTermSet.WithoutField(terms, MediaFilterField.Rating)
                : MediaFilterTermSet.With(terms, RatingChoices[_minRating.SelectedIndex - 1]));
        };
        _labelFilter.SelectionChanged += (_, _) =>
        {
            if (_localizing || _labelFilter.SelectedIndex < 0) return;
            EditTerms(terms => _labelFilter.SelectedIndex == 0 ? MediaFilterTermSet.WithoutField(terms, MediaFilterField.Label)
                : MediaFilterTermSet.With(terms, MediaFilterTerm.Label(MediaLabelColors.All[_labelFilter.SelectedIndex - 1])));
        };
        WireFlag(_favoritesOnly, MediaFilterField.Favorite);
        WireFlag(_withoutMediaTags, MediaFilterField.Untagged);
        WireFlag(_missing, MediaFilterField.Missing);
        if (_deferSetup)
        {
            _filterFieldsSlot.Child = row;
            if (_filterSurface is { Child: null } surface)
            {
                MountFilterSurfaceContent(surface, _filterFieldsSlot);
                LocalizeFilterSurfaceContent();
            }
            if (Bounds.Height > 0) ApplyFilterSurfaceHeight(Bounds.Height);
            if (_filterFieldsLocalized) LocalizeFilterFields();
            if (_filterFieldsSyncPending)
            {
                _filterFieldsSyncPending = false;
                SyncFilterControls();
                RenderTagOptions();
            }
            if (!_deferSetupPending) RefreshWorkView();
        }
        return row;
    }

    private void FilterEdited()
    {
        if (_localizing) return;
        NoteBooruHandoffInteraction();
        PresentEditedFilters();
    }

    // The Booru reset is an expected programmatic edit, not user takeover. It shares the same rendering
    // transaction, without advancing the interaction revision captured before the handoff.
    private void PresentEditedFilters()
    {
        // This pass reads the name as typed; a debounced run for the same text would only repeat it.
        _nameFilter.CancelPendingQuery();
        RenderFilterChips();
        Present();
    }

    private void InstallFilterHandoffInterruption()
    {
        // TextChanged is deferred until rendering: IME/accessibility/paste must revoke the handoff now,
        // even while QueryChanged is debounced. Programmatic term/control synchronization is _localizing.
        _nameFilter.TextChanging += (_, _) =>
        {
            NoteBooruHandoffInteraction();
            if (_localizing || _lifetime.IsCancellationRequested) return;
            InvalidateMatchQuery();
            Dispatcher.UIThread.Post(() => { if (!_lifetime.IsCancellationRequested) UpdateSelectionBar(); });
        };
        // Click can be delivered by accessibility/commands without a page pointer/key event. These
        // actions change the ordering, not the filter terms, so they do not go through FilterEdited.
        _sortDirection.Click += (_, _) => NoteBooruHandoffInteraction();
        _shuffle.Click += (_, _) => NoteBooruHandoffInteraction();
    }

    // Coming back from the gallery (favorite, rating or tag changed there) re-reads the own data.
    private void OnOwnerActivated(object? sender, EventArgs e)
    {
        if (IsEffectivelyVisible) RefreshUserData();
    }

    internal void RefreshPeopleIfChanged(MediaPersonSnapshot? published)
    {
        if (!ReferenceEquals(published, _userData.PersonSnapshot)) RefreshUserData();
    }

    /// <summary>Refreshes the published user metadata and refilters when a source changed.</summary>
    internal void RefreshUserData()
    {
        if (_lifetime.IsCancellationRequested) return;
        using var phase = PerformanceDiagnostics.Measure("media.userdata.refresh");
        if (ReadUserDataSources is { } readSources)
        {
            MediaLibraryUserDataSources sources;
            try { sources = readSources(); }
            catch (Exception error) when (error is IOException or InvalidDataException or ObjectDisposedException) { return; }
            if (sources.SameAs(_userData))
            {
                CancelUserDataPreparation();
                return;
            }
            if (_userDataPreparing != null && sources.SameAs(_userDataPreparingSources)) return;
            if (TryGetCachedUserData?.Invoke() is { } cached && sources.SameAs(cached))
            {
                CancelUserDataPreparation();
                ApplyUserData(cached);
                return;
            }
            bool tagsChanged = !ReferenceEquals(sources.TagSnapshot, _userData.TagSnapshot);
            int changedUserEntries = (!ReferenceEquals(sources.FavoriteSource, _userData.FavoriteSource) ? sources.FavoriteSource?.Count ?? 0 : 0)
                + (!ReferenceEquals(sources.RatingSource, _userData.RatingSource) ? sources.RatingSource?.Count ?? 0 : 0)
                + (!ReferenceEquals(sources.LabelSource, _userData.LabelSource) ? sources.LabelSource?.Count ?? 0 : 0);
            bool prepareOffUi = (tagsChanged && sources.TagAssignmentCount > 0)
                || changedUserEntries >= BackgroundPresentEntries;
            if (!prepareOffUi)
            {
                CancelUserDataPreparation();
                MediaLibraryUserData built = MediaLibraryUserData.Create(sources, _userData);
                CacheUserData?.Invoke(built);
                ApplyUserData(built);
                return;
            }
            CancelUserDataPreparation();
            long revision = ++_userDataRevision;
            CancellationTokenSource preparing = CancellationTokenSource.CreateLinkedTokenSource(_lifetime);
            _userDataPreparing = preparing;
            _userDataPreparingSources = sources;
            MediaLibraryUserData baseline = _userData;
            Task<Task> work = PrepareUserDataAsync(sources, baseline, revision, preparing);
            _userDataTask = work;
            if (_snapshot != null) PresentTask = work.Unwrap();
            return;
        }
        if (ReadUserData == null) return;
        MediaLibraryUserData next;
        try { next = ReadUserData(); }
        catch (Exception error) when (error is IOException or InvalidDataException or ObjectDisposedException) { return; }
        ApplyUserData(next);
    }

    private void CancelUserDataPreparation()
    {
        CancellationTokenSource? preparing = _userDataPreparing;
        _userDataPreparing = null;
        if (preparing == null) return;
        try { preparing.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private async Task<Task> PrepareUserDataAsync(MediaLibraryUserDataSources sources, MediaLibraryUserData baseline,
        long revision, CancellationTokenSource preparing)
    {
        try
        {
            MediaLibraryUserData built = await Task.Run(() =>
            {
                using var workPhase = PerformanceDiagnostics.Measure("media.userdata.prepare", revision: revision);
                return MediaLibraryUserData.Create(sources, baseline, preparing.Token);
            }, preparing.Token);
            if (preparing.IsCancellationRequested || _lifetime.IsCancellationRequested
                || !ReferenceEquals(_userDataPreparing, preparing) || revision != _userDataRevision)
            {
                PerformanceDiagnostics.Record("media.userdata.apply", "stale", revision: revision);
                return Task.CompletedTask;
            }
            if (ReadUserDataSources is { } readSources)
            {
                MediaLibraryUserDataSources latest;
                try { latest = readSources(); }
                catch (Exception error) when (error is IOException or InvalidDataException or ObjectDisposedException) { return Task.CompletedTask; }
                if (!latest.SameAs(sources))
                {
                    PerformanceDiagnostics.Record("media.userdata.apply", "stale", revision: revision);
                    if (ReferenceEquals(_userDataPreparing, preparing)) _userDataPreparing = null;
                    RefreshUserData();
                    return _snapshot != null ? PresentTask : Task.CompletedTask;
                }
            }
            if (ReferenceEquals(_userDataPreparing, preparing)) _userDataPreparing = null;
            CacheUserData?.Invoke(built);
            using var applyPhase = PerformanceDiagnostics.Measure("media.userdata.apply", revision: revision);
            ApplyUserData(built);
            return _snapshot != null ? PresentTask : Task.CompletedTask;
        }
        catch (OperationCanceledException) when (preparing.IsCancellationRequested || _lifetime.IsCancellationRequested)
        {
            return Task.CompletedTask;
        }
        finally
        {
            if (ReferenceEquals(_userDataPreparing, preparing)) _userDataPreparing = null;
            preparing.Dispose();
        }
    }

    private void ApplyUserData(MediaLibraryUserData next)
    {
        if (next.SameSourcesAs(_userData)) return;
        bool peopleChanged = !ReferenceEquals(_userData.PersonSnapshot, next.PersonSnapshot);
        _userData = next;
        if (peopleChanged && _queryPersonPicker.IsVisible) UpdateQueryPersonChoices();
        RenderTagOptions();
        RenderFilterChips();
        if (_snapshot != null) Present(keepView: true); // PF-05: a favorite, rating, colour label or tag changed, not the query: the view stays
    }

    private void WireFlag(CheckBox box, MediaFilterField field) => box.IsCheckedChanged += (_, _) =>
    {
        if (_localizing) return;
        EditTerms(terms => box.IsChecked == true ? MediaFilterTermSet.With(terms, MediaFilterTerm.Flag(field)) : MediaFilterTermSet.WithoutField(terms, field));
    };

    /// <summary>The filter the terms describe. Throws ArgumentException for an invalid combination.</summary>
    internal MediaLibraryFilter CurrentFilter() =>
        MediaFilterTerms.ToFilter(AllTerms(), _tagMode.SelectedIndex == 1 ? ArchiveTagMatch.Any : ArchiveTagMatch.All);

    /// <summary>Shows the term set in the section's fields, without their change reactions.</summary>
    private void SyncFilterControls()
    {
        if (!_filterFieldsBuilt)
        {
            _filterFieldsSyncPending = true;
            return;
        }
        bool localizing = _localizing;
        _localizing = true;
        try
        {
            RenderKindOptions();
            string? orientation = Included(MediaFilterField.Orientation)?.Value;
            int orientationIndex = MediaFilterTerm.Orientations.TakeWhile(value => value != orientation).Count();
            _orientationFilter.SelectedIndex = orientationIndex < MediaFilterTerm.Orientations.Count ? orientationIndex + 1 : 0;
            _soundFilter.SelectedIndex = _terms.FirstOrDefault(term => term.Field == MediaFilterField.Sound)?.Value switch { "with" => 1, "without" => 2, _ => 0 };
            string? ratingValue = Included(MediaFilterField.Rating)?.Value;
            if (ratingValue is not null)
                ratingValue = ratingValue.StartsWith('=') ? "=" + ratingValue[1..].TrimStart('0') : ratingValue.TrimStart('0');
            _minRating.SelectedIndex = Array.FindIndex(RatingChoices, choice => choice.Value == ratingValue) + 1;
            string? label = Included(MediaFilterField.Label)?.Value;
            int labelIndex = MediaLabelColors.All.TakeWhile(color => color != label).Count();
            _labelFilter.SelectedIndex = labelIndex < MediaLabelColors.All.Count ? labelIndex + 1 : 0;
            _favoritesOnly.IsChecked = HasField(MediaFilterField.Favorite);
            _withoutMediaTags.IsChecked = HasField(MediaFilterField.Untagged);
            _missing.IsChecked = HasField(MediaFilterField.Missing);
            RenderSourceOptions();
        }
        finally { _localizing = localizing; }
    }

    // The type combo: Any type, the four types, and while the set holds anything else than one included type a summary
    // ("2 types", "3 types" for "without videos") that stays selected until the user picks a single type again.
    private void RenderKindOptions()
    {
        List<string> items = new[] { "media.filter.anyKind", "media.filter.kind.image", "media.filter.kind.gif", "media.filter.kind.video", "media.filter.kind.other" }
            .Select(key => Texts.T(key)).ToList();
        MediaFilterTerm[] types = _terms.Where(term => term.Field == MediaFilterField.Type).ToArray();
        int index = 0;
        if (types.Length == 1 && !types[0].Exclude && MediaFilterTerm.TypeOf(types[0].Value) is { } kind) index = (int)kind;
        else if (types.Length > 0)
        {
            items.Add(Texts.Count("media.filter.kind.count", MediaFilterTermSet.ShownKinds(types)?.Count ?? 0));
            index = items.Count - 1;
        }
        bool localizing = _localizing;
        _localizing = true;
        try
        {
            if (_kindFilter.ItemsSource is not IEnumerable<string> shown || !shown.SequenceEqual(items)) _kindFilter.ItemsSource = items.ToArray();
            _kindFilter.SelectedIndex = index;
        }
        finally { _localizing = localizing; }
    }

    /// <summary>The "N without media tags" link of the status line: shown while it would narrow the matches to untagged media.</summary>
    private Control BuildStatusRow(TextBlock status)
    {
        _untaggedLink.Content = _untaggedText;
        _untaggedLink.Click += (_, _) => ShowUntagged();
        // One line is as high as a button (Workspace.Size.Control, 32): the selection actions swap with this line in the same place (MediaPage.Selection.cs).
        // The minimum line height centres a one-line text in that height; a status that needs two lines (a narrow window, a long language) gets
        // both: a WrapPanel's ItemHeight measured it into one line's height and its second line vanished (narrow-window sweep, 16.11.2026).
        MinLineWrapPanel row = new() { ItemSpacing = ToolbarGap, LineSpacing = 2, KeepPairOnOneLine = true };
        row[!Layoutable.MinHeightProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension(WorkspaceTokens.SizeInput);
        row[!MinLineWrapPanel.MinLineHeightProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension(WorkspaceTokens.SizeInput);
        status.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(status); row.Children.Add(_untaggedLink);
        return _statusContext = new MatchContextLine(row) { Name = "MediaStatusRow" };
    }

    private void UpdateUntaggedLink()
    {
        int count = _untaggedTiles ?? 0;
        bool shown = _snapshot != null && !_filterFailed && count > 0;
        WorkViewGate.Apply(_untaggedLink, _workView, shown); // the view may leave the count out (Barebones); state is `shown`
        if (!shown) return;
        _untaggedText.Text = Texts.T("media.untagged.count", Texts.Number(count));
        string hint = Texts.Count("media.untagged.hint", count);
        ToolTip.SetTip(_untaggedLink, hint);
        AutomationProperties.SetName(_untaggedLink, hint);
    }

    /// <summary>Applies "without media tags" on top of the current filters: the starting point for tagging.</summary>
    internal void ShowUntagged()
    {
        EnsureFilterFieldsBuilt();
        bool focused = _untaggedLink.IsFocused;
        _withoutMediaTags.IsChecked = true;
        // The link hides once the filter is on; keyboard focus continues on the tiles to tag.
        if (focused) FocusGrid();
    }

    /// <summary>Shows media carrying the chosen tag, keeping the other filters.</summary>
    internal void FilterToTag(Guid id)
    {
        if (TagTerms(false).Contains(id) || _userData.TagSnapshot?.Find(new TagId(id)) == null) return;
        bool focused = FocusWithin(_grid);
        bool included = TagTerms(true).Contains(id) ? ToggleTagFilter(id) == null : IncludeOrExclude(id, include: true);
        if (!included) return;
        if (focused) FocusGrid();
    }

    /// <summary>Shift+click on a tag chip of a tile: hide the media with this tag (S7). Excluding takes the shown tile out of the grid.</summary>
    internal void ExcludeTag(Guid id)
    {
        if (HasTag(id) || _userData.TagSnapshot?.Find(new TagId(id)) == null) return;
        bool focused = FocusWithin(_grid);
        if (!IncludeOrExclude(id, include: false)) return;
        if (focused) FocusGrid();
    }

    internal void FilterToBoard(string source, string board) =>
        EditTerms(terms => MediaFilterTermSet.With(terms, MediaFilterTerm.Board(source, board)));

    /// <summary>Shows only one import batch (or any borrowed thread identity) by its identity and title.</summary>
    internal void FilterToThread(ResourceId thread, string title)
    {
        ArgumentNullException.ThrowIfNull(thread);
        _threadTitle = ThreadTitlePresentation.Display(thread, title);
        EditTerms(terms => MediaFilterTermSet.With(terms, MediaFilterTerm.InThread(thread)));
    }

    /// <summary>"Show in Media" of a thread menu: the thread: chip becomes the only filter (a clean view of this thread's media).</summary>
    internal void ShowOnlyThread(ResourceId thread, string title)
    {
        ArgumentNullException.ThrowIfNull(thread);
        ResetFilters(MediaFilterTerm.InThread(thread), ThreadTitlePresentation.Display(thread, title));
    }

    internal void FilterToThread(MediaLibraryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        FilterToThread(entry.Thread, entry.ThreadTitle ?? string.Empty);
    }

    internal void ResetFilters() => ResetFilters(null);

    private void ResetFilters(MediaFilterTerm? target, string? threadTitle = null)
    {
        SetAlbumScope(null);
        // A fresh navigation re-reads the captured positions even when its destination is the current thread.
        if (target != null) RefreshThreadMedia(null);
        _localizing = true;
        try
        {
            _nameFilter.SetTextSilently(string.Empty);
            _textScope = MediaTextFields.All;
            _tagMode.SelectedIndex = 0;
            _terms.Clear();
            if (target != null) _terms.Add(target);
            _threadTitle = threadTitle;
            SyncFilterControls();
        }
        finally { _localizing = false; }
        ClearQueryHint();
        RenderTagOptions();
        FilterEdited();
    }

    /// <summary>Adds a tag to the filter as an inclusion or an exclusion (the popover and the tests); null when added, else why not.</summary>
    internal string? AddTagFilter(Guid id, bool include) => TryIncludeOrExclude(id, include);

    /// <summary>Test seam of the tag popover: adds the own tag with this display name; null when added, else why not.</summary>
    internal string? AddTagFilterByName(string name, bool include) =>
        _userData.TagSnapshot?.Tags.FirstOrDefault(tag => tag.Name.Display == name) is { } found
            ? TryIncludeOrExclude(found.Id.Value, include) : "Unknown tag: " + name;

    /// <summary>Test seam of the chip toggle: switches the own tag with this display name between include and exclude.</summary>
    internal string? ToggleTagFilterByName(string name) =>
        _userData.TagSnapshot?.Tags.FirstOrDefault(tag => tag.Name.Display == name) is { } found ? ToggleTagFilter(found.Id.Value) : "Unknown tag: " + name;

    /// <summary>Test seam: the names the tag popover offers for an empty search, in ordinal order.</summary>
    internal string[] AddableTagNames => TagFilterPicker.Choices(_userData.TagSnapshot, UsedTags(), null)
        .Select(item => item.Name.Display).Order(StringComparer.Ordinal).ToArray();

    private bool IncludeOrExclude(Guid id, bool include)
    {
        string? refusal = TryIncludeOrExclude(id, include);
        if (refusal == null) return true;
        ShowFilterError(refusal);
        return false;
    }

    private string? TryIncludeOrExclude(Guid id, bool include)
    {
        if (HasTag(id)) return null;
        Guid[] included = TagTerms(false).ToArray(), excluded = TagTerms(true).ToArray();
        // SP5: the configured tags-per-list limit refuses with its reason; the ceiling guards the filter itself.
        if (ArchivePage.DraftTagRefusal(include ? included : excluded, Array.Empty<Guid>(), id,
                ArchiveTagFilterTagsPerListPreference) is string refusal) return refusal;
        try
        {
            _ = new ArchiveTagFilter(include ? included.Append(id) : included, include ? excluded : excluded.Append(id),
                ArchiveTagMatch.All, ArchiveTagFilter.MaximumConfigurableTagsPerList);
        }
        catch (ArgumentException) { return Texts.T("coreLimits.tags.invalid"); }
        EditTerms(terms => MediaFilterTermSet.With(terms, MediaFilterTerm.Tag(id, exclude: !include)));
        return null;
    }

    /// <summary>
    /// The include/exclude switch of a tag chip (its toggle, a click on its body, Enter, or its menu): moves the tag to the other list.
    /// Null when switched (or not in the filter), else the localized reason, also shown on the error line.
    /// </summary>
    internal string? ToggleTagFilter(Guid id)
    {
        MediaFilterTerm? held = _terms.FirstOrDefault(term => term.Field == MediaFilterField.Tag && term.Value == id.ToString("D"));
        if (held == null) return null;
        Guid[] included = TagTerms(false).ToArray(), excluded = TagTerms(true).ToArray();
        string? refusal = ArchivePage.DraftTagRefusal(!held.Exclude ? excluded : included, Array.Empty<Guid>(), id,
            ArchiveTagFilterTagsPerListPreference);
        if (refusal == null)
        {
            try
            {
                _ = new ArchiveTagFilter(!held.Exclude ? included.Where(tag => tag != id) : included.Append(id),
                    !held.Exclude ? excluded.Append(id) : excluded.Where(tag => tag != id), ArchiveTagMatch.All, ArchiveTagFilter.MaximumConfigurableTagsPerList);
            }
            catch (ArgumentException) { refusal = Texts.T("coreLimits.tags.invalid"); }
        }
        if (refusal != null)
        {
            ShowFilterError(refusal);
            return refusal;
        }
        EditTerms(terms => MediaFilterTermSet.Toggled(terms, held));
        return null;
    }

    /// <summary>
    /// The include/exclude switch of any negatable chip (tag, type, source, board). Null when switched, else the localized reason
    /// (a set that would no longer be one filter, e.g. every type excluded), also shown on the error line.
    /// </summary>
    internal string? ToggleFilterTerm(MediaFilterTerm term)
    {
        if (term.Field == MediaFilterField.Tag) return ToggleTagFilter(Guid.Parse(term.Value));
        IReadOnlyList<MediaFilterTerm> next = MediaFilterTermSet.Toggled(_terms.ToArray(), term);
        // A tag, artist or kind term that switches lists counts against its new list.
        if (_terms.FirstOrDefault(other => MediaFilterTermSet.Identity(other) == MediaFilterTermSet.Identity(term)) is { } held
            && TagListTermRefusal(held.Toggled()) is { } limit)
        {
            ShowFilterError(limit);
            return limit;
        }
        if (!IsValidFilter(next))
        {
            string refusal = Texts.T("media.filter.add.refused");
            ShowFilterError(refusal);
            return refusal;
        }
        EditTerms(_ => next);
        return null;
    }

    /// <summary>
    /// "Show only this" on a chip: drops the other terms of its field (the other tags, types, sources or boards). Null when done, else the
    /// localized reason (a set that would no longer be one filter), also shown on the error line.
    /// </summary>
    internal string? ShowOnlyFilterTerm(MediaFilterTerm term)
    {
        IReadOnlyList<MediaFilterTerm> next = MediaFilterTermSet.OnlyThis(_terms.ToArray(), term);
        if (!IsValidFilter(next))
        {
            string refusal = Texts.T("media.filter.add.refused");
            ShowFilterError(refusal);
            return refusal;
        }
        EditTerms(_ => next);
        return null;
    }

    /// <summary>
    /// Adds a term from the "+ Filter" picker (or a test). Null when added, else the localized reason it was refused: a tag beyond
    /// the list limit, or a term that would not make one filter with the others.
    /// </summary>
    internal string? AddFilterTerm(MediaFilterTerm term)
    {
        if (term.Field == MediaFilterField.Tag) return TryIncludeOrExclude(Guid.Parse(term.Value), include: !term.Exclude);
        if (term.Field == MediaFilterField.Thread && term.Resource != null)
        {
            FilterToThread(term.Resource, term.Value);
            return null;
        }
        IReadOnlyList<MediaFilterTerm> next = MediaFilterTermSet.With(_terms.ToArray(), term);
        if (!IsValidFilter(next)) return Texts.T("media.filter.add.refused");
        EditTerms(_ => next);
        return null;
    }

    /// <summary>Removes a term (a chip's close mark, Delete, or its menu).</summary>
    private void RemoveFilterTerm(MediaFilterTerm term)
    {
        if (term.Field == MediaFilterField.Name)
        {
            _textScope = MediaTextFields.All; // the scope belongs to the text it chose the fields for
            _nameFilter.Text = string.Empty;
            FilterEdited(); // Text changes reach the filter after a dispatcher turn; the chip goes at once.
            return;
        }
        EditTerms(terms => MediaFilterTermSet.Without(terms, term));
    }

    /// <summary>
    /// What the "+ Filter" picker offers besides the own tags: every type, sound, source and board of the index, the ratings and the
    /// three flags, without what the set already holds. Read from the index snapshot; no store access.
    /// </summary>
    internal IReadOnlyList<FilterTermChoice> PickerChoices()
    {
        List<FilterTermChoice> choices = new();
        if (_userData.PersonSnapshot is { } people)
            foreach (MediaPerson person in people.Persons.OrderBy(person => person.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(person => person.Qualifier, StringComparer.CurrentCultureIgnoreCase).ThenBy(person => person.PersonId))
            {
                MediaFilterTerm term = MediaFilterTerm.Person(person.PersonId);
                if (!MediaFilterTermSet.Contains(_terms, term))
                    choices.Add(new FilterTermChoice(term.Field, people.Label(person), term,
                        SearchNames: [person.DisplayName, .. person.Aliases, term.Value]));
            }
        void Offer(MediaFilterTerm term, string label) { if (!MediaFilterTermSet.Contains(_terms, term)) choices.Add(new FilterTermChoice(term.Field, label, term)); }
        foreach (MediaLibraryKindFilter kind in new[] { MediaLibraryKindFilter.Image, MediaLibraryKindFilter.Gif, MediaLibraryKindFilter.Video, MediaLibraryKindFilter.Other })
            Offer(MediaFilterTerm.Type(kind), KindLabel(kind));
        foreach (string orientation in MediaFilterTerm.Orientations)
            Offer(MediaFilterTerm.Orientation(orientation), Texts.T("media.filter.orientation." + orientation));
        Offer(MediaFilterTerm.Sound(MediaLibrarySoundFilter.WithSound), Texts.T("media.filter.sound.with"));
        Offer(MediaFilterTerm.Sound(MediaLibrarySoundFilter.WithoutSound), Texts.T("media.filter.sound.without"));
        foreach (SourceChoice choice in SourceChoices(showCounts: false).DistinctBy(choice => choice.Term))
            Offer(choice.Term!, choice.Label);
        string? included = Included(MediaFilterField.Source)?.Value;
        foreach ((string source, string board) in BoardOptions(IncludedSourceKind(), included))
            Offer(MediaFilterTerm.Board(source, board), BoardLabel(source, board, included != source));
        foreach (MediaFilterTerm rating in RatingChoices) Offer(rating, RatingFilterText(rating));
        foreach (string color in MediaLabelColors.All) Offer(MediaFilterTerm.Label(color), MediaLabelText.Name(color));
        Offer(MediaFilterTerm.Flag(MediaFilterField.Favorite), Texts.T("media.filter.favorites"));
        Offer(MediaFilterTerm.Flag(MediaFilterField.Untagged), Texts.T("media.filter.withoutTags"));
        Offer(MediaFilterTerm.Flag(MediaFilterField.Missing), Texts.T("media.showMissing"));
        if (ReadTagQueue != null) Offer(MediaFilterTerm.InQueue(), Texts.T("media.filter.queueChip")); // MP1
        return choices;
    }

    private static string RatingFilterText(MediaFilterTerm term, bool chip = false)
    {
        if (term.Value == "unrated") return Texts.T("media.filter.unrated");
        if (term.Value.StartsWith('='))
            return Texts.T("media.filter.exactRating", int.Parse(term.Value.AsSpan(1), System.Globalization.CultureInfo.InvariantCulture));
        return Texts.T(chip ? "media.filter.ratingChip" : "media.filter.minRating",
            int.Parse(term.Value, System.Globalization.CultureInfo.InvariantCulture));
    }

    private static string KindLabel(MediaLibraryKindFilter kind) => Texts.T("media.filter.kind." + MediaFilterTerm.TypeValue(kind));

    // A board is "/g/" while its source is the included one, else "/g/ (source)", as in the board combo;
    // folder sources always show their folder name ("Folder: Holiday"), never their internal id.
    private string BoardLabel(string source, string board) =>
        BoardLabel(source, board, Included(MediaFilterField.Source)?.Value != source);

    private string TagLabel(Guid id) => _userData.TagSnapshot is { } tags && tags.ResolveId(new TagId(id)) is { } current
        ? tags.Find(current)?.Name.Display ?? Texts.T("tags.filter.deleted") : Texts.T("tags.filter.deleted");

    // The popovers read the tags and the filter when they open; the buttons only say whether something is left to add.
    private void RenderTagOptions()
    {
        if (_filterFieldsBuilt) _tagAdd.Refresh();
        else _filterFieldsSyncPending = true;
        if (!_deferSetupPending && (ShowFilterAdd || _filterAdd.IsPopoverOpen)) _filterAdd.Refresh();
    }

    // Keep a selected identity even if a new index no longer contains it: dropping it would widen the results.
    private static string UnavailableOption(string label) => label + " (" + Texts.T("mediahash.unavailable") + ")";
    private sealed record SourceOptionsView(FilterOptions? Options, MediaFilterTerm? Kind, MediaFilterTerm? Source,
        MediaFilterTerm? Board, int ExcludedSources, int ExcludedBoards, bool HasManagedSource, int? ManagedCount);

    private void RenderSourceOptions()
    {
        if (DeferFilterOptionsControls()) return;
        if (!_filterFieldsBuilt)
        {
            _filterFieldsSyncPending = true;
            return;
        }
        MediaFilterTerm? kind = Included(MediaFilterField.SourceKind);
        MediaFilterTerm? selected = Included(MediaFilterField.Source) ?? kind;
        var view = new SourceOptionsView(_filterOptions, kind, selected, Included(MediaFilterField.Board),
            _terms.Count(term => term.Exclude && term.Field is (MediaFilterField.Source or MediaFilterField.SourceKind)),
            _terms.Count(term => term.Exclude && term.Field == MediaFilterField.Board),
            ReadManagedSource != null, _managedSourceEntries?.Count);
        if (_optionsFor == view) return;
        _optionsFor = view;

        List<SourceChoice> options = [new(null, Texts.T("media.filter.anySource")), .. SourceChoices(showCounts: true)];
        SourceChoice? selectedOption = options.FirstOrDefault(option => option.Term == selected
            && (kind == null || option.Group == MediaFilterTerm.SourceKindOf(kind.Value)));
        if (selected != null && selectedOption == null)
        {
            selectedOption = new SourceChoice(selected, UnavailableOption(SourceLabel(selected)));
            options.Add(selectedOption);
        }
        if (selected == null && view.ExcludedSources > 0)
        {
            selectedOption = new SourceChoice(null, Texts.T("media.filter.combo.excluded", view.ExcludedSources), Summary: true);
            options.Add(selectedOption);
        }
        bool localizing = _localizing;
        _localizing = true;
        try
        {
            _sourceFilter.ItemsSource = options;
            _sourceFilter.SelectedItem = selectedOption ?? options[0];
        }
        finally { _localizing = localizing; }
        RenderBoardOptions(view.Board, view.ExcludedBoards);
    }

    private sealed class FilterOptions
    {
        internal readonly Dictionary<string, string> Sources = new(StringComparer.OrdinalIgnoreCase);
        internal readonly Dictionary<string, string> FolderNames = new(StringComparer.Ordinal);
        internal readonly Dictionary<ResourceId, string> ThreadTitles = new();
        internal readonly Dictionary<MediaSourceKind, string[]> SourcesByKind;
        internal readonly Dictionary<MediaSourceKind, int> Counts = new();
        internal readonly HashSet<ResourceId> ThreadIds = new();
        internal readonly Dictionary<string, (string Source, string Board)[]> BoardsByName;
        internal readonly Dictionary<string, ResourceId[]> ThreadsByNumber;
        internal readonly ILookup<(MediaSourceKind? Kind, string? Source), (string Source, string Board)> BoardsByScope;
        internal readonly IReadOnlyList<MediaLibraryEntry> Md5Originals;

        internal FilterOptions(IReadOnlyList<MediaLibraryEntry> entries)
        {
            HashSet<(MediaSourceKind Kind, string Source)> sources = new();
            HashSet<(MediaSourceKind Kind, string Source, string Board)> boards = new();
            List<MediaLibraryEntry> originals = new();
            foreach (MediaLibraryEntry entry in entries)
            {
                ResourceId thread = entry.Thread;
                MediaSourceKind kind = entry.SourceKind;
                Counts[kind] = Counts.GetValueOrDefault(kind) + 1;
                Sources.TryAdd(thread.Source, thread.Source);
                sources.Add((kind, thread.Source));
                bool newBoard = boards.Add((kind, thread.Source, thread.Board));
                if (newBoard && thread.Source == FolderSources.FolderSourceIdentity.Source)
                    FolderNames.TryAdd(thread.Board, entry.ThreadTitle);
                ThreadIds.Add(thread);
                if (!string.IsNullOrWhiteSpace(entry.ThreadTitle)) ThreadTitles.TryAdd(thread, entry.ThreadTitle);
                if (IsMd5Original(entry)) originals.Add(entry);
            }
            SourcesByKind = sources.GroupBy(pair => pair.Kind).ToDictionary(group => group.Key,
                group => group.Select(pair => pair.Source).Order(StringComparer.Ordinal).ToArray());
            BoardsByName = boards.Select(board => (board.Source, board.Board)).Distinct()
                .GroupBy(board => board.Board, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.OrdinalIgnoreCase);
            ThreadsByNumber = ThreadIds.Where(thread => thread.Thread is { Length: > 0 })
                .GroupBy(thread => thread.Thread!, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);

            // The controls and picker use the same ordering for all boards and for each source and source kind.
            List<((MediaSourceKind? Kind, string? Source) Scope, (string Source, string Board) Board)> scoped = new();
            foreach (var board in boards.OrderBy(item => item.Board, StringComparer.Ordinal)
                .ThenBy(item => item.Source, StringComparer.Ordinal))
            {
                var pair = (board.Source, board.Board);
                scoped.Add(((null, null), pair));
                scoped.Add(((null, board.Source), pair));
                scoped.Add(((board.Kind, null), pair));
                scoped.Add(((board.Kind, board.Source), pair));
            }
            BoardsByScope = scoped.Distinct().ToLookup(item => item.Scope, item => item.Board);
            Md5Originals = originals.AsReadOnly();
        }
    }

    private Lazy<FilterOptions>? CaptureFilterOptions(PresentIndexHolder? holder)
    {
        if (_filterOptionsHidden || SourcesOutdated || _filterOptions != null || holder == null || !ReferenceEquals(holder.Snapshot, _snapshot)) return null;
        if (IndexActionsBlocked && _snapshot is { Complete: false }) return null;
        return _filterOptionsWork ??= new(() => new FilterOptions(holder.Visible.Entries));
    }

    private void PublishFilterOptions(Lazy<FilterOptions>? work, FilterOptions? options)
    {
        if (SourcesOutdated || options == null || !ReferenceEquals(work, _filterOptionsWork)) return;
        _filterOptionsWork = null;
        _filterOptions = options;
        RefreshFilterOptionsControls();
    }

    private void InvalidateFilterOptions()
    {
        _filterOptionsRevision++;
        _filterOptionsWork = null;
        if (_filterOptions == null) return;
        _filterOptions = null;
        _optionsFor = null;
        RefreshFilterOptionsControls();
    }

    private void RefreshFilterOptionsControls()
    {
        if (DeferFilterOptionsControls()) return;
        _filterOptionsControlsPending = false;
        _sourceFilter.IsEnabled = _boardFilter.IsEnabled = _filterAdd.IsEnabled = !SourcesOutdated;
        RenderSourceOptions();
        if (!_deferSetupPending && (ShowFilterAdd || _filterAdd.IsPopoverOpen)) _filterAdd.Refresh();
        if (HasField(MediaFilterField.Threads)) RenderFilterChips();
    }

    private IEnumerable<SourceChoice> SourceChoices(bool showCounts)
    {
        foreach (MediaSourceKind kind in Enum.GetValues<MediaSourceKind>())
        {
            MediaFilterTerm term = MediaFilterTerm.SourceKind(kind);
            bool managed = kind == MediaSourceKind.Local && ReadManagedSource != null;
            bool countKnown = showCounts && _filterOptions != null && (!managed || _managedSourceEntries != null);
            int count = (_filterOptions?.Counts.GetValueOrDefault(kind) ?? 0) + (managed ? _managedSourceEntries?.Count ?? 0 : 0);
            yield return new SourceChoice(term, SourceLabel(term), kind, Count: countKnown ? count : null);
            IEnumerable<string> ids = _filterOptions?.SourcesByKind.GetValueOrDefault(kind) ?? [];
            if (managed) ids = ids.Append(ManagedImageProjection.Source).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
            foreach (string id in ids)
                yield return new SourceChoice(MediaFilterTerm.Source(id), SourceLabel(id), kind);
        }
    }

    private IReadOnlyList<MediaFilterTerm> SelectSource(IReadOnlyList<MediaFilterTerm> terms, SourceChoice choice)
    {
        IReadOnlyList<MediaFilterTerm> next = terms.Where(term => term.Exclude || term.Field is not (MediaFilterField.Source or MediaFilterField.SourceKind)).ToArray();
        if (choice.Term is not { } term) return next;
        if (term.Field == MediaFilterField.Source && choice.Group is { } group
            && (Included(MediaFilterField.SourceKind) == MediaFilterTerm.SourceKind(group)
                || _sourceFilter.Items.OfType<SourceChoice>().Any(other => other.Term == term && other.Group != null && other.Group != group)))
            next = MediaFilterTermSet.With(next, MediaFilterTerm.SourceKind(group));
        return MediaFilterTermSet.With(next, term);
    }

    private static string SourceLabel(MediaFilterTerm term) => term.Field == MediaFilterField.SourceKind
        ? Texts.T("media.filter.sourceKind." + term.Value) : SourceLabel(term.Value);

    private MediaSourceKind? IncludedSourceKind() => Included(MediaFilterField.SourceKind) is { } term
        ? MediaFilterTerm.SourceKindOf(term.Value) : null;

    private IEnumerable<(string Source, string Board)> BoardOptions(MediaSourceKind? kind, string? source) =>
        _filterOptions?.BoardsByScope[(kind, source)] ?? [];

    // The provider source is shown by its name; chan sources keep their identifier.
    private static string SourceLabel(string source) => source == BooruMediaIdentity.Source ? Texts.T("booru.media.source")
        : source == Import.ManualImportIdentity.Source ? Texts.T("import.media.source")
        : source == FolderSources.FolderSourceIdentity.Source ? Texts.T("folderSource.media.source")
        : source == ManagedImageProjection.Source ? Texts.T("media.managed.open") : source;

    // A folder source is one "board" of the folder source: it is shown by its name ("Folder: Holiday"), never by its id.
    private string BoardLabel(string source, string board, bool withSource)
    {
        if (source == FolderSources.FolderSourceIdentity.Source)
        {
            string? name = _filterOptions?.FolderNames.GetValueOrDefault(board);
            return Texts.T("folderSource.media.board", string.IsNullOrWhiteSpace(name) ? Texts.T("folderSource.media.unknown") : name);
        }
        return withSource ? Texts.T("media.filter.boardOfSource", board, source) : "/" + board + "/";
    }

    private void RenderBoardOptions(MediaFilterTerm? board, int excluded)
    {
        string? source = Included(MediaFilterField.Source)?.Value;
        BoardChoice? selected = board is { Scope: { } boardSource } ? new BoardChoice(boardSource, board.Value, board.Value) : null;
        List<BoardChoice> options = [new(null, null, Texts.T("media.filter.anyBoard")),
            .. BoardOptions(IncludedSourceKind(), source)
                .Select(pair => new BoardChoice(pair.Source, pair.Board, BoardLabel(pair.Source, pair.Board, source == null)))];
        if (selected is { Source: not null, Board: not null }
            && (source == null || source == selected.Source)
            && !options.Any(option => option.Board == selected.Board && option.Source == selected.Source))
        {
            string label = BoardLabel(selected.Source, selected.Board, source == null);
            options.Add(new BoardChoice(selected.Source, selected.Board, UnavailableOption(label)));
        }
        BoardChoice? summary = selected == null && excluded > 0 ? new BoardChoice(null, null, Texts.T("media.filter.combo.excluded", excluded), Summary: true) : null;
        if (summary != null) options.Add(summary);
        bool localizing = _localizing;
        _localizing = true;
        try
        {
            _boardFilter.ItemsSource = options;
            // The set never holds a board of another source than the included one (MediaFilterTermSet drops it).
            _boardFilter.SelectedItem = summary ?? options.FirstOrDefault(option => selected?.Board != null
                && option.Board == selected.Board && option.Source == selected.Source) ?? options[0];
        }
        finally { _localizing = localizing; }
    }

    private void LocalizeFilters()
    {
        _nameFilter.PlaceholderText = Texts.T("media.filter.name");
        _filterRetry.Content = Texts.T("media.filter.retry");
        CommandBindings.EnsureIconBeforeText(_filterRetry, "refresh-cw");
        AutomationProperties.SetName(_filterRetry, Texts.T("media.filter.retry"));
        _optionsFor = null; // The source and board labels follow the language.
        _queryAliases = null; // the aliases follow the language
        _queryScopeAliases = null;
        UpdateScopeChip();
        RefreshBreakdown();
        _searchScope.FieldHelpNote = SearchQueryTip().Replace("\n", " "); // the tooltip lists the syntax in lines; the help text reads as one sentence run
        ClearQueryHint();
        _searchCarryOffer.Localize();
        UpdateSearchTip();
        _filterAdd.ApplyTexts();
        AutomationProperties.SetName(_nameFilter, Texts.T("media.filter.name"));
        AutomationProperties.SetName(_filterChips, Texts.T("media.filter.active"));
        _filterFieldsLocalized = true;
        if (_filterFieldsBuilt)
        {
            LocalizeFilterFields();
            SyncFilterControls();
            RenderTagOptions();
        }
        else _filterFieldsSyncPending = true;
        RenderFilterChips();
    }

    private void LocalizeFilterFields()
    {
        bool localizing = _localizing;
        _localizing = true;
        try
        {
            RenderKindOptions();
            SetTexts(_labelFilter, new[] { Texts.T("media.filter.anyLabel") }.Concat(MediaLabelColors.All.Select(MediaLabelText.Name)).ToArray());
            SetTexts(_minRating, new[] { Texts.T("media.filter.anyRating") }.Concat(RatingChoices.Select(term => RatingFilterText(term))).ToArray());
            SetTexts(_orientationFilter, new[] { Texts.T("media.filter.orientation.any") }
                .Concat(MediaFilterTerm.Orientations.Select(orientation => Texts.T("media.filter.orientation." + orientation))).ToArray());
            SetKeys(_soundFilter, "media.filter.anySound", "media.filter.sound.with", "media.filter.sound.without");
        }
        finally { _localizing = localizing; }
        _favoritesOnly.Content = Texts.T("media.filter.favorites");
        _withoutMediaTags.Content = Texts.T("media.filter.withoutTags");
        ToolTip.SetTip(_withoutMediaTags, Texts.T("media.filter.withoutTagsHint"));
        ToolTip.SetTip(_soundFilter, Texts.T("media.filter.sound.hint"));
        _tagAdd.IncludeHint = Texts.T("media.filter.includeHint");
        _tagAdd.ExcludeHint = Texts.T("media.filter.excludeHint");
        _tagAdd.ApplyTexts();
        foreach ((Control control, string key) in new (Control, string)[]
        {
            (_kindFilter, "media.filter.kind"), (_soundFilter, "media.filter.sound"), (_sourceFilter, "media.filter.source"),
            (_boardFilter, "media.filter.board"), (_minRating, "media.filter.rating"), (_labelFilter, "media.filter.label"),
            (_tagMode, "tags.filter.matchLabel")
        }) AutomationProperties.SetName(control, Texts.T(key));
        LocalizeFilterGrid();
    }

    /// <summary>Primary+F: puts the caret in the file name search field at the head of the tools (AP2: the same
    /// place as the archive field; the filter surface stays as it is).</summary>
    internal void FocusSearch()
    {
        if (_lifetime.IsCancellationRequested) return;
        SetFocusMode(false); // the search field is one of the rows the focus mode hides (M4): asking for it shows them again
        void Focus()
        {
            if (_lifetime.IsCancellationRequested || !_nameFilter.IsEffectivelyVisible) return;
            _nameFilter.Focus(NavigationMethod.Tab);
            _nameFilter.SelectAll();
        }
        if (_nameFilter.IsEffectivelyVisible) Focus();
        else Dispatcher.UIThread.Post(Focus, DispatcherPriority.Loaded);
    }

    internal SearchScopeChip SearchScopeChip => _searchScope;
    internal SearchBox NameFilter => _nameFilter;
    internal SearchCarryOffer SearchCarryOffer => _searchCarryOffer;

    /// <summary>Host: show Archive and hand it this query for its File name scope.</summary>
    internal Action<string>? SearchInArchiveRequested { get; set; }

    private IEnumerable<SearchCarryAction> SearchCarryActions()
    {
        if (SearchInArchiveRequested == null) yield break;
        string draft = _nameFilter.Text ?? string.Empty;
        string? reason = draft.Length == 0 ? Texts.T("search.carry.empty") : null;
        yield return new SearchCarryAction("MediaSearchInArchive",
            draft.Length == 0 ? Texts.T("search.carry.toArchivePlain") : Texts.T("search.carry.toArchive", draft), reason == null,
            () => { if (!_lifetime.IsCancellationRequested) SearchInArchiveRequested?.Invoke(draft); }, reason)
        { IconKey = CommandCatalog.Get("navigation.archive").Icon };
    }

    /// <summary>A query carried from Archive or the reader: an empty name field takes it at once, a different one gets an offer.</summary>
    internal bool ReceiveCarriedSearch(string query, string source)
    {
        if (_lifetime.IsCancellationRequested) return false;
        return _searchCarryOffer.Carry(source, query, _nameFilter.Text ?? string.Empty, () =>
        {
            if (_lifetime.IsCancellationRequested) return;
            _textScope = MediaTextFields.All; // a carried search is a new search: it looks everywhere
            _nameFilter.Text = query;
            _nameFilter.FlushQuery();
            FocusSearch();
        },
        keepCurrent: () =>
        {
            if (_lifetime.IsCancellationRequested) return;
            SetFocusMode(false);
            void FocusKeep()
            {
                if (_lifetime.IsCancellationRequested || !_nameFilter.IsEffectivelyVisible) return;
                // Focus first because Tab navigation selects all text on focus; collapse the selection to the end afterwards.
                _nameFilter.Focus(NavigationMethod.Tab);
                int end = (_nameFilter.Text ?? string.Empty).Length;
                _nameFilter.SelectionStart = end;
                _nameFilter.SelectionEnd = end;
                _nameFilter.CaretIndex = end;
            }
            if (_nameFilter.IsEffectivelyVisible) FocusKeep();
            else Dispatcher.UIThread.Post(FocusKeep, DispatcherPriority.Loaded);
        });
    }

    // The shortcut in the tooltip follows the user's current binding.
    private void UpdateSearchTip() => ToolTip.SetTip(_nameFilter, CommandBindings.Tooltip("input.focus-media-search") + "\n" + SearchQueryTip());

    private static string SearchQueryTip() => string.Join("\n", Texts.T("media.query.tip"), Texts.T("media.query.tip.sourceKind"),
        Texts.T("media.query.tip.person"), Texts.T("media.query.tip.sourceCategory"));

    private void UpdateSearchPresentation()
    {
        _nameFilter.Debounce = (_snapshot?.Entries.Count ?? 0) > SearchImmediateEntries ? NameFilterDebounce : TimeSpan.Zero;
        RefreshBreakdown(); // the row where the text was found follows the same text and the same settled result
    }

    private static void SetKeys(ComboBox combo, params string[] keys) => SetTexts(combo, keys.Select(key => Texts.T(key)).ToArray());

    private static void SetTexts(ComboBox combo, string[] items)
    {
        int index = Math.Max(0, combo.SelectedIndex);
        combo.ItemsSource = items;
        combo.SelectedIndex = Math.Min(index, items.Length - 1);
    }
}
