using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using MeowChan.Archive;
using MeowChan.Gallery;
using MeowChan.Ratings;
using MeowChan.Tags;

namespace MeowChan.Desktop;

/// <summary>The fields a media filter term can be about (M2): every filter of the media page is one of these.</summary>
internal enum MediaFilterField { Tag, Type, Sound, Source, Board, Rating, Favorite, Missing, Untagged, Thread, Name, Queue, SourceTag, In, Threads, Label, Orientation, Person, SourceCategory, Kind, SourceKind }

/// <summary>
/// One filter of the media page as data: a field, its value and whether it excludes (M2 groundwork). A set of terms is what the chips of
/// the page show and what <see cref="MediaFilterTerms.ToFilter"/> turns into a <see cref="MediaLibraryFilter"/>; the set is the one
/// truth the controls and the chips will read and write. Pure, culture-neutral values:
/// <list type="bullet">
/// <item>Tag: <see cref="Value"/> is the tag id (format D); Type: image, gif, video or other; Sound: with or without;</item>
/// <item>Source: the source identity; SourceKind: the origin category; Board: the board name with its source in <see cref="Scope"/>;</item>
/// <item>Rating: the least rating (1 to 5), an exact rating (=1 to =5), or unrated; Name: the text the file name contains; Thread: <see cref="Resource"/>;</item>
/// <item>Label: exact stored colour (red, yellow, green or blue);</item>
/// <item>Favorite, Missing, Untagged: flags, the value is empty;</item>
/// <item>Queue (MP1): the value is empty; included = in the tagging queue, excluded = not in it;</item>
/// <item>SourceTag (MP4): the provider's tag name (Danbooru spelling, lower case, no white space);</item>
/// <item>SourceCategory (TA-01): a source tag of one reported kind: <see cref="Value"/> is the tag name as for SourceTag, <see cref="Scope"/>
/// the language-neutral category key (<see cref="SourceCategoryKeys"/>); query <c>booru-artist:name</c>. <c>booru:name</c> stays category-blind;</item>
/// <item>In: where the text (the Name term) is looked for, the English keys of <see cref="MediaTextFields"/> in a fixed order, comma separated
/// (<c>name,title,board,source,tag</c>; <c>all</c> is every field). One per set, no chip of its own: the name chip carries it. It
/// is the term of the query token <c>in:tag,title</c>.</item>
/// <item>Threads: <see cref="ThreadSet"/>, the media of exactly these threads (the results of an Archive search, or threads picked in a list).
/// Runtime state handed over by another page: it has no query text (<see cref="HasQueryText"/>), so a typed <c>threadset:</c> is ordinary
/// text and "Copy filters as text" leaves it out. One per set.</item>
/// </list>
/// Tag, Type, Source, Board, Queue, SourceTag, SourceCategory and Kind can be excluded (<see cref="CanExclude"/>); the other fields have no meaningful "not".
/// Queue, SourceTag, SourceCategory and Kind are page-side terms: the core filter does not know them (<see cref="MediaFilterTerms.ToFilter"/> skips them) and
/// the media page applies them after it (<see cref="MediaPageTermFilter"/>).
/// </summary>
internal sealed record MediaFilterTerm(MediaFilterField Field, string Value = "", bool Exclude = false, string? Scope = null, ResourceId? Resource = null, MediaThreadSet? ThreadSet = null)
{
    /// <summary>Whether a term of this field may exclude (the chips of these fields get the include/exclude switch).</summary>
    internal static bool CanExclude(MediaFilterField field) => field is MediaFilterField.Tag or MediaFilterField.Type or MediaFilterField.Source or MediaFilterField.SourceKind or MediaFilterField.Board
        or MediaFilterField.Queue or MediaFilterField.SourceTag or MediaFilterField.SourceCategory or MediaFilterField.Kind;

    /// <summary>Whether a field can be written in a query. Only <see cref="MediaFilterField.Threads"/> cannot: its value is a set handed over at runtime.</summary>
    internal static bool HasQueryText(MediaFilterField field) => field != MediaFilterField.Threads;

    /// <summary>Whether a field is spelled by plain words a language can alias (<c>media.query.alias.*</c>); the category term is written <c>booru-artist</c>, not aliased.</summary>
    internal static bool HasAliasWords(MediaFilterField field) => HasQueryText(field) && field is not (MediaFilterField.SourceCategory or MediaFilterField.SourceKind);

    /// <summary>The longest source tag name a term holds (a technical ceiling of the term, not a user limit; Danbooru names are far shorter).</summary>
    internal const int MaximumSourceTagLength = 256;

    /// <summary>Whether a text can be a source tag name: not empty, no white space or control characters, at most <see cref="MaximumSourceTagLength"/>.</summary>
    internal static bool IsSourceTagName(string? name) => name is { Length: > 0 and <= MaximumSourceTagLength } && !name.Any(c => char.IsWhiteSpace(c) || char.IsControl(c));

    /// <summary>The language-neutral keys of the provider categories a query can name (never <c>Unknown</c>: an unreported kind is not guessed).</summary>
    internal static readonly IReadOnlyList<string> SourceCategoryKeys = ["artist", "character", "copyright", "general", "meta"];

    /// <summary>The key of a provider category; null for Unknown (and anything undefined).</summary>
    internal static string? SourceCategoryKey(BooruPostClaimTagCategory category) => category switch
    {
        BooruPostClaimTagCategory.Artist => "artist",
        BooruPostClaimTagCategory.Character => "character",
        BooruPostClaimTagCategory.Copyright => "copyright",
        BooruPostClaimTagCategory.General => "general",
        BooruPostClaimTagCategory.Meta => "meta",
        _ => null
    };

    /// <summary>The category a key stands for (ignoring case); null when it is none.</summary>
    internal static BooruPostClaimTagCategory? SourceCategoryOf(string? key) => key?.Trim().ToLowerInvariant() switch
    {
        "artist" => BooruPostClaimTagCategory.Artist,
        "character" => BooruPostClaimTagCategory.Character,
        "copyright" => BooruPostClaimTagCategory.Copyright,
        "general" => BooruPostClaimTagCategory.General,
        "meta" => BooruPostClaimTagCategory.Meta,
        _ => null
    };

    /// <summary>The spelling a source tag term keeps: trimmed and in lower case (provider tags compare without case).</summary>
    internal static string SourceTagValue(string name) => name.Trim().ToLowerInvariant();

    /// <summary>The same term, including instead of excluding or the other way round; a field that cannot exclude is returned unchanged.</summary>
    internal MediaFilterTerm Toggled() => CanExclude(Field) ? this with { Exclude = !Exclude } : this;

    /// <summary>The spelling of a field in a query (M3 will read the same names): lower case, English, never translated.</summary>
    internal static string KeyOf(MediaFilterField field) => field switch
    {
        MediaFilterField.Tag => "tag",
        MediaFilterField.Person => "person",
        MediaFilterField.Type => "type",
        MediaFilterField.Sound => "sound",
        MediaFilterField.Orientation => "orientation",
        MediaFilterField.Source => "source",
        MediaFilterField.SourceKind => "source-kind", // written through source: in the query
        MediaFilterField.Board => "board",
        MediaFilterField.Rating => "rating",
        MediaFilterField.Label => "color",
        MediaFilterField.Favorite => "fav",
        MediaFilterField.Missing => "missing",
        MediaFilterField.Untagged => "untagged",
        MediaFilterField.Thread => "thread",
        MediaFilterField.Queue => "queue",
        MediaFilterField.SourceTag => "booru",
        MediaFilterField.SourceCategory => "booru-category", // written as booru-<category> (never read through FieldOf: a hyphen is no field word)
        MediaFilterField.In => "in",
        MediaFilterField.Kind => "kind",
        MediaFilterField.Threads => "threadset", // not "threads": that is the English alias of the thread: token
        _ => "name"
    };

    /// <summary>The spelling of one text field in the value of an <see cref="MediaFilterField.In"/> term and in a query: lower case, English, never translated.</summary>
    internal static string TextFieldKey(MediaTextFields field) => field switch
    {
        MediaTextFields.Name => "name",
        MediaTextFields.Title => "title",
        MediaTextFields.Board => "board",
        MediaTextFields.Source => "source",
        MediaTextFields.Tag => "tag",
        _ => throw new ArgumentOutOfRangeException(nameof(field), "A single text field is expected.")
    };

    /// <summary>The five text fields in their canonical order (the order of the value, of the breakdown row and of the scope texts).</summary>
    internal static readonly IReadOnlyList<MediaTextFields> TextFieldOrder =
        [MediaTextFields.Name, MediaTextFields.Title, MediaTextFields.Board, MediaTextFields.Source, MediaTextFields.Tag];

    /// <summary>The canonical value of a scope: <c>all</c> for every field, else the keys in <see cref="TextFieldOrder"/> joined by commas.</summary>
    internal static string TextFieldsValue(MediaTextFields fields)
    {
        if ((fields & MediaTextFields.All) == MediaTextFields.All) return "all";
        return string.Join(',', TextFieldOrder.Where(field => (fields & field) != 0).Select(TextFieldKey));
    }

    /// <summary>
    /// The scope a value stands for: comma separated English keys (<c>tag,title</c>), <c>all</c>, and the words <paramref name="alias"/> knows
    /// (the localized names), in any order and case; null when the value is empty or any part is unknown.
    /// </summary>
    internal static MediaTextFields? TextFieldsOf(string? value, Func<string, MediaTextFields?>? alias = null)
    {
        MediaTextFields fields = MediaTextFields.None;
        foreach (string part in (value ?? string.Empty).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            string key = part.ToLowerInvariant();
            if (key == "all") { fields |= MediaTextFields.All; continue; }
            MediaTextFields? field = TextFieldOrder.Cast<MediaTextFields?>().FirstOrDefault(candidate => TextFieldKey(candidate!.Value) == key) ?? alias?.Invoke(key);
            if (field is not { } known || known == MediaTextFields.None) return null;
            fields |= known;
        }
        return fields == MediaTextFields.None ? null : fields;
    }

    /// <summary>The field a query name stands for (ignoring case); null when it is none.</summary>
    internal static MediaFilterField? FieldOf(string? key) =>
        Enum.GetValues<MediaFilterField>().Cast<MediaFilterField?>().FirstOrDefault(field => string.Equals(KeyOf(field!.Value), key?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>The value spelling of a type (the names of <see cref="MediaLibraryKindFilter"/> in lower case, never translated).</summary>
    internal static string TypeValue(MediaLibraryKindFilter kind) => kind == MediaLibraryKindFilter.Any ? throw new ArgumentOutOfRangeException(nameof(kind)) : kind.ToString().ToLowerInvariant();

    /// <summary>The type a value stands for; null for anything else (including "any", which is no term).</summary>
    internal static MediaLibraryKindFilter? TypeOf(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "image" => MediaLibraryKindFilter.Image,
        "gif" => MediaLibraryKindFilter.Gif,
        "video" => MediaLibraryKindFilter.Video,
        "other" => MediaLibraryKindFilter.Other,
        _ => null
    };

    internal static MediaFilterTerm Person(Guid id) => new(MediaFilterField.Person, id.ToString("D"));
    internal static MediaFilterTerm Tag(Guid id, bool exclude = false) => new(MediaFilterField.Tag, id.ToString("D"), exclude);
    internal static MediaFilterTerm Type(MediaLibraryKindFilter kind, bool exclude = false) => new(MediaFilterField.Type, TypeValue(kind), exclude);
    internal static IReadOnlyList<string> Orientations { get; } = ["portrait", "landscape", "square", "unknown"];

    internal static MediaFilterTerm Orientation(string value) => new(MediaFilterField.Orientation, value);

    internal static MediaFilterTerm Sound(MediaLibrarySoundFilter sound) => sound switch
    {
        MediaLibrarySoundFilter.WithSound => new(MediaFilterField.Sound, "with"),
        MediaLibrarySoundFilter.WithoutSound => new(MediaFilterField.Sound, "without"),
        _ => throw new ArgumentOutOfRangeException(nameof(sound), "Any sound is no term.")
    };
    internal static MediaFilterTerm Source(string source, bool exclude = false) => new(MediaFilterField.Source, source, exclude);
    internal static MediaFilterTerm SourceKind(MediaSourceKind kind, bool exclude = false) =>
        new(MediaFilterField.SourceKind, kind.ToString().ToLowerInvariant(), exclude);

    internal static MediaSourceKind? SourceKindOf(string? value) => value?.ToLowerInvariant() switch
    {
        "booru" => MediaSourceKind.Booru,
        "imageboard" => MediaSourceKind.Imageboard,
        "local" => MediaSourceKind.Local,
        _ => null
    };

    internal static MediaFilterTerm Board(string source, string board, bool exclude = false) => new(MediaFilterField.Board, board, exclude, source);
    internal static MediaFilterTerm Rating(int least) => new(MediaFilterField.Rating, least.ToString(CultureInfo.InvariantCulture));
    internal static MediaFilterTerm ExactRating(int stars) => new(MediaFilterField.Rating, "=" + stars.ToString(CultureInfo.InvariantCulture));
    internal static MediaFilterTerm Unrated() => new(MediaFilterField.Rating, "unrated");
    internal static MediaFilterTerm Label(string color) => new(MediaFilterField.Label, color);
    internal static MediaFilterTerm Name(string text) => new(MediaFilterField.Name, text);
    /// <summary>Where the text is looked for (<see cref="MediaFilterField.In"/>); <see cref="MediaTextFields.All"/> is the default scope.</summary>
    internal static MediaFilterTerm In(MediaTextFields fields) => fields == MediaTextFields.None || (fields & ~MediaTextFields.All) != 0
        ? throw new ArgumentOutOfRangeException(nameof(fields)) : new(MediaFilterField.In, TextFieldsValue(fields));
    /// <summary>The media of exactly these threads; the set may be empty (then nothing passes, which is not the same as no term).</summary>
    internal static MediaFilterTerm InThreads(MediaThreadSet threads) => new(MediaFilterField.Threads, ThreadSet: threads ?? throw new ArgumentNullException(nameof(threads)));
    internal static MediaFilterTerm InThread(ResourceId thread) => new(MediaFilterField.Thread, thread.Thread ?? string.Empty, Resource: thread);
    /// <summary>MP1: in the tagging queue (<paramref name="inQueue"/> true) or not in it (the excluded term).</summary>
    internal static MediaFilterTerm InQueue(bool inQueue = true) => new(MediaFilterField.Queue, string.Empty, !inQueue);
    /// <summary>MP4: media whose provider post carries this source tag (or, excluded, does not).</summary>
    internal static MediaFilterTerm SourceTag(string name, bool exclude = false) =>
        IsSourceTagName(name?.Trim()) ? new(MediaFilterField.SourceTag, SourceTagValue(name!), exclude) : throw new ArgumentException("A source tag needs a name without spaces.", nameof(name));
    /// <summary>TA-01: media whose provider post carries this tag <b>as</b> this category (or, excluded, does not); <c>Unknown</c> has no term.</summary>
    internal static MediaFilterTerm SourceCategory(BooruPostClaimTagCategory category, string name, bool exclude = false) =>
        SourceCategoryKey(category) is not { } key ? throw new ArgumentOutOfRangeException(nameof(category), "An unreported category has no term.")
        : IsSourceTagName(name?.Trim()) ? new(MediaFilterField.SourceCategory, SourceTagValue(name!), exclude, key) : throw new ArgumentException("A source tag needs a name without spaces.", nameof(name));
    internal static MediaFilterTerm Flag(MediaFilterField field) => field is MediaFilterField.Favorite or MediaFilterField.Missing or MediaFilterField.Untagged
        ? new(field) : throw new ArgumentOutOfRangeException(nameof(field), "Only favorites, missing and untagged are flags.");

    /// <summary>TA-06: private tags of this kind (artist, character, ...) or a profile-local custom kind GUID.</summary>
    internal static MediaFilterTerm Kind(string key, bool exclude = false) => string.IsNullOrWhiteSpace(key)
        ? throw new ArgumentException("A kind term needs a key.", nameof(key))
        : new(MediaFilterField.Kind, key.Trim().ToLowerInvariant(), exclude);

    /// <summary>TA-06: source tags reported by a provider in the artist category.</summary>
    internal static MediaFilterTerm SourceArtist(string name, bool exclude = false) =>
        SourceCategory(BooruPostClaimTagCategory.Artist, name, exclude);
}

/// <summary>Turns a set of <see cref="MediaFilterTerm"/>s into the filter the core runs, and back. Pure; no controls.</summary>
internal static class MediaFilterTerms
{
    /// <summary>
    /// The filter the terms describe. Throws <see cref="ArgumentException"/> for a set that cannot be one filter, the way
    /// <c>MediaPage.CurrentFilter</c> does: a field that cannot exclude doing so, an unreadable value, two values for a field that holds one
    /// (source, board, thread, name, sound), a board whose source differs from the source term, types that leave nothing, or sound
    /// without videos. Multiple minimum ratings count as the highest (all of them must hold). The "missing" flag is no part of the filter:
    /// the page presents missing files or not (<see cref="IncludesMissing"/>).
    /// </summary>
    internal static MediaLibraryFilter ToFilter(IEnumerable<MediaFilterTerm> terms, ArchiveTagMatch tagMatch = ArchiveTagMatch.All)
    {
        ArgumentNullException.ThrowIfNull(terms);
        List<Guid> includeTags = [], excludeTags = [], people = [];
        HashSet<MediaLibraryKindFilter> includeTypes = [], excludeTypes = [];
        HashSet<string> excludeSources = new(StringComparer.Ordinal);
        HashSet<MediaSourceKind> excludeSourceKinds = [];
        HashSet<MediaLibraryBoardKey> excludeBoards = [];
        string? source = null, board = null, boardSource = null, name = null, label = null;
        MediaSourceKind? sourceKind = null;
        MediaTextFields? textFields = null;
        ResourceId? thread = null;
        MediaThreadSet? threadSet = null;
        int? rating = null, exactRating = null;
        bool unratedOnly = false;
        MediaLibrarySoundFilter sound = MediaLibrarySoundFilter.Any;
        string? orientation = null;
        bool favorites = false, untagged = false;
        foreach (MediaFilterTerm term in terms)
        {
            if (term == null) throw new ArgumentException("A term cannot be null.", nameof(terms));
            if (term.Exclude && !MediaFilterTerm.CanExclude(term.Field))
                throw new ArgumentException("The field '" + MediaFilterTerm.KeyOf(term.Field) + "' cannot be excluded.", nameof(terms));
            switch (term.Field)
            {
                case MediaFilterField.Tag:
                    if (!Guid.TryParseExact(term.Value, "D", out Guid id) || id == Guid.Empty) throw new ArgumentException("A tag term needs a tag id.", nameof(terms));
                    (term.Exclude ? excludeTags : includeTags).Add(id);
                    break;
                case MediaFilterField.Person:
                    if (!Guid.TryParseExact(term.Value, "D", out Guid person) || person == Guid.Empty)
                        throw new ArgumentException("A person term needs a person ID.", nameof(terms));
                    people.Add(person);
                    break;
                case MediaFilterField.Type:
                    MediaLibraryKindFilter kind = MediaFilterTerm.TypeOf(term.Value) ?? throw new ArgumentException("Unknown type '" + term.Value + "'.", nameof(terms));
                    (term.Exclude ? excludeTypes : includeTypes).Add(kind);
                    break;
                case MediaFilterField.Sound:
                    MediaLibrarySoundFilter wanted = term.Value switch
                    {
                        "with" => MediaLibrarySoundFilter.WithSound,
                        "without" => MediaLibrarySoundFilter.WithoutSound,
                        _ => throw new ArgumentException("Unknown sound value '" + term.Value + "'.", nameof(terms))
                    };
                    if (sound != MediaLibrarySoundFilter.Any && sound != wanted) throw new ArgumentException("Sound cannot be both with and without.", nameof(terms));
                    sound = wanted;
                    break;
                case MediaFilterField.Source:
                    if (string.IsNullOrEmpty(term.Value)) throw new ArgumentException("A source term needs a source.", nameof(terms));
                    if (term.Exclude) excludeSources.Add(term.Value);
                    else if (source != null && source != term.Value) throw new ArgumentException("Only one source can be included.", nameof(terms));
                    else source = term.Value;
                    break;
                case MediaFilterField.SourceKind:
                    MediaSourceKind origin = MediaFilterTerm.SourceKindOf(term.Value)
                        ?? throw new ArgumentException("Unknown source kind.", nameof(terms));
                    if (term.Exclude) excludeSourceKinds.Add(origin);
                    else if (sourceKind.HasValue && sourceKind != origin) throw new ArgumentException("Only one source kind can be included.", nameof(terms));
                    else sourceKind = origin;
                    break;
                case MediaFilterField.Board:
                    if (string.IsNullOrEmpty(term.Value) || string.IsNullOrEmpty(term.Scope)) throw new ArgumentException("A board term needs a board and its source.", nameof(terms));
                    if (term.Exclude) excludeBoards.Add(new MediaLibraryBoardKey(term.Scope, term.Value));
                    else if (board != null && (board != term.Value || boardSource != term.Scope)) throw new ArgumentException("Only one board can be included.", nameof(terms));
                    else { board = term.Value; boardSource = term.Scope; }
                    break;
                case MediaFilterField.Rating:
                    if (term.Value == "unrated") { unratedOnly = true; break; }
                    bool exact = term.Value?.StartsWith('=') == true;
                    ReadOnlySpan<char> digits = exact ? term.Value.AsSpan(1) : term.Value.AsSpan();
                    if (!int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out int stars) || stars is < 1 or > 5)
                        throw new ArgumentException("A rating term needs a whole value from 1 to 5 or the unrated choice.", nameof(terms));
                    if (exact)
                    {
                        if (exactRating.HasValue && exactRating != stars)
                            throw new ArgumentException("Only one exact rating can be included.", nameof(terms));
                        exactRating = stars;
                    }
                    else rating = Math.Max(rating ?? 0, stars);
                    break;
                case MediaFilterField.Label:
                    if (!MediaLabelColors.IsValid(term.Value)) throw new ArgumentException("A label term needs a colour.", nameof(terms));
                    if (label != null && label != term.Value) throw new ArgumentException("Only one label can be included.", nameof(terms));
                    label = term.Value;
                    break;
                case MediaFilterField.Name:
                    if (string.IsNullOrWhiteSpace(term.Value)) throw new ArgumentException("A name term needs text.", nameof(terms));
                    if (name != null && !string.Equals(name, term.Value.Trim(), StringComparison.Ordinal)) throw new ArgumentException("Only one name text can be set.", nameof(terms));
                    name = term.Value.Trim();
                    break;
                case MediaFilterField.In:
                    MediaTextFields scope = MediaFilterTerm.TextFieldsOf(term.Value) ?? throw new ArgumentException("Unknown text scope '" + term.Value + "'.", nameof(terms));
                    if (textFields != null && textFields != scope) throw new ArgumentException("Only one text scope can be set.", nameof(terms));
                    textFields = scope;
                    break;
                case MediaFilterField.Thread:
                    if (term.Resource is not { Thread: { Length: > 0 } } resource) throw new ArgumentException("A thread term needs a thread.", nameof(terms));
                    if (thread != null && thread != resource) throw new ArgumentException("Only one thread can be set.", nameof(terms));
                    thread = resource;
                    break;
                case MediaFilterField.Threads:
                    if (term.ThreadSet == null) throw new ArgumentException("A threads term needs a thread set.", nameof(terms));
                    if (threadSet != null && !threadSet.Equals(term.ThreadSet)) throw new ArgumentException("Only one thread set can be set.", nameof(terms));
                    threadSet = term.ThreadSet;
                    break;
                case MediaFilterField.Favorite: favorites = true; break;
                case MediaFilterField.Untagged: untagged = true; break;
                case MediaFilterField.Missing: break;
                // Page-side terms (MediaPageTermFilter): checked here, applied by the page after the core filter.
                case MediaFilterField.Queue:
                    if (term.Value.Length > 0) throw new ArgumentException("A queue term has no value.", nameof(terms));
                    break;
                case MediaFilterField.Orientation:
                    if (!MediaFilterTerm.Orientations.Contains(term.Value)) throw new ArgumentException("Unknown image orientation.", nameof(terms));
                    if (orientation != null && orientation != term.Value) throw new ArgumentException("Only one image orientation can be set.", nameof(terms));
                    orientation = term.Value;
                    break;
                case MediaFilterField.SourceTag:
                    if (!MediaFilterTerm.IsSourceTagName(term.Value)) throw new ArgumentException("A source tag term needs a tag name.", nameof(terms));
                    break;
                case MediaFilterField.SourceCategory:
                    if (!MediaFilterTerm.IsSourceTagName(term.Value) || MediaFilterTerm.SourceCategoryOf(term.Scope) == null)
                        throw new ArgumentException("A source category term needs a tag name and a known category.", nameof(terms));
                    break;
                case MediaFilterField.Kind:
                    if (!PrivateTagKind.TryParse(term.Value, out _)) throw new ArgumentException("A kind term needs a kind key.", nameof(terms));
                    break;
                default: throw new ArgumentOutOfRangeException(nameof(terms), term.Field, "Unknown field.");
            }
        }
        // A board names its source (the board of the control carries it); a source term for another source cannot hold together with it.
        if (board != null)
        {
            if (source != null && source != boardSource) throw new ArgumentException("The board belongs to another source than the included one.", nameof(terms));
            source = boardSource;
        }
        // The types: what is included minus what is excluded, or every type but the excluded ones; nothing left is refused (an empty set means "all").
        IReadOnlySet<MediaLibraryKindFilter>? kinds = null;
        if (includeTypes.Count > 0)
        {
            includeTypes.ExceptWith(excludeTypes);
            if (includeTypes.Count == 0) throw new ArgumentException("The included types are all excluded.", nameof(terms));
            kinds = includeTypes;
        }
        else if (excludeTypes.Count > 0) kinds = MediaLibraryFilter.AllKindsExcept([.. excludeTypes]);
        return new MediaLibraryFilter(ArchiveTagFilter.OrNull(includeTags, excludeTags, tagMatch, ArchiveTagFilter.MaximumConfigurableTagsPerList), MediaLibraryKindFilter.Any, favorites, rating,
            source, board, name, thread, sound, untagged, kinds, excludeSources, excludeBoards, textFields ?? MediaTextFields.All, threadSet?.Members, label, exactRating, unratedOnly, people,
            sourceKind, excludeSourceKinds);
    }

    /// <summary>Whether the terms ask to show missing files (a flag of the presentation, not of the filter).</summary>
    internal static bool IncludesMissing(IEnumerable<MediaFilterTerm> terms) => terms.Any(term => term.Field == MediaFilterField.Missing);

    /// <summary>Whether a term is applied by the page after the core filter (queue membership, source tags) rather than by the core filter.</summary>
    internal static bool IsPageTerm(MediaFilterTerm term) => term.Field is MediaFilterField.Queue or MediaFilterField.SourceTag or MediaFilterField.SourceCategory or MediaFilterField.Orientation or MediaFilterField.Kind;

    /// <summary>
    /// The terms of a filter, in the order of <see cref="MediaFilterField"/> (tags: included before excluded). A type set of up to two
    /// types reads as included types, a larger one as the excluded rest ("without video"), so <see cref="ToFilter"/> gives the same
    /// filter back. <paramref name="includeMissing"/> adds the missing flag.
    /// </summary>
    internal static IReadOnlyList<MediaFilterTerm> FromFilter(MediaLibraryFilter filter, bool includeMissing = false)
    {
        ArgumentNullException.ThrowIfNull(filter);
        List<MediaFilterTerm> terms = [];
        if (filter.Tags is { } tags)
        {
            terms.AddRange(tags.Include.Select(id => MediaFilterTerm.Tag(id)));
            terms.AddRange(tags.Exclude.Select(id => MediaFilterTerm.Tag(id, exclude: true)));
        }
        if (filter.Kinds.Count > 0)
        {
            if (filter.Kinds.Count <= 2) terms.AddRange(filter.Kinds.OrderBy(kind => kind).Select(kind => MediaFilterTerm.Type(kind)));
            else terms.AddRange(Enum.GetValues<MediaLibraryKindFilter>().Where(kind => kind != MediaLibraryKindFilter.Any && !filter.Kinds.Contains(kind))
                .Select(kind => MediaFilterTerm.Type(kind, exclude: true)));
        }
        if (filter.Sound != MediaLibrarySoundFilter.Any) terms.Add(MediaFilterTerm.Sound(filter.Sound));
        if (filter.SourceKind is { } sourceKind) terms.Add(MediaFilterTerm.SourceKind(sourceKind));
        terms.AddRange(filter.ExcludeSourceKinds.Order().Select(kind => MediaFilterTerm.SourceKind(kind, exclude: true)));
        if (filter.Source != null && filter.Board == null) terms.Add(MediaFilterTerm.Source(filter.Source));
        terms.AddRange(filter.ExcludeSources.Order(StringComparer.Ordinal).Select(value => MediaFilterTerm.Source(value, exclude: true)));
        // A board term carries its source, so an included source beside it needs no term of its own.
        if (filter.Board != null) terms.Add(MediaFilterTerm.Board(filter.Source!, filter.Board));
        terms.AddRange(filter.ExcludeBoards.OrderBy(key => key.Source, StringComparer.Ordinal).ThenBy(key => key.Board, StringComparer.Ordinal)
            .Select(key => MediaFilterTerm.Board(key.Source, key.Board, exclude: true)));
        if (filter.MinimumRating is int rating) terms.Add(MediaFilterTerm.Rating(rating));
        if (filter.ExactRating is int exact) terms.Add(MediaFilterTerm.ExactRating(exact));
        if (filter.UnratedOnly) terms.Add(MediaFilterTerm.Unrated());
        if (filter.Label is { } label) terms.Add(MediaFilterTerm.Label(label));
        if (filter.FavoritesOnly) terms.Add(MediaFilterTerm.Flag(MediaFilterField.Favorite));
        if (includeMissing) terms.Add(MediaFilterTerm.Flag(MediaFilterField.Missing));
        if (filter.WithoutMediaTags) terms.Add(MediaFilterTerm.Flag(MediaFilterField.Untagged));
        if (filter.Thread != null) terms.Add(MediaFilterTerm.InThread(filter.Thread));
        // A filter does not remember where its set came from; the origin only words the chip.
        if (filter.Threads != null) terms.Add(MediaFilterTerm.InThreads(new MediaThreadSet(filter.Threads, MediaThreadSetOrigin.ArchiveSearch)));
        // The scope belongs to the text: it is a term only where it narrows (the filter forgets it without a word).
        if (filter.TextFields != MediaTextFields.All) terms.Add(MediaFilterTerm.In(filter.TextFields));
        if (filter.NameContains != null) terms.Add(MediaFilterTerm.Name(filter.NameContains));
        terms.AddRange(filter.PersonIds.Order().Select(MediaFilterTerm.Person));
        return terms;
    }
}

/// <summary>
/// M2: the rules of the media page's term set (the one truth its chips, its section combos and its "+ Filter" picker write). Pure:
/// each operation returns the next set and never touches a control. The rules keep the set one filter where a field holds one value:
/// <list type="bullet">
/// <item>tags, types and the flags are added (a tag or type of the other polarity is replaced);</item>
/// <item>sound, rating, thread, the name and its scope (in) replace their field; an included source or board replaces the included one;</item>
/// <item>an included source drops an included board of another source, and an excluded source drops an included board of it;</item>
/// <item>a sound implies videos: choosing one makes the type "Videos" unless videos are already among the shown types, and a type
/// change that leaves videos out (or every type in) drops the sound, as the section's combos did before.</item>
/// </list>
/// </summary>
internal static class MediaFilterTermSet
{
    /// <summary>A term as a value of its field regardless of include/exclude (what "already in the filter" compares).</summary>
    internal static MediaFilterTerm Identity(MediaFilterTerm term) => term.Exclude ? term with { Exclude = false } : term;

    /// <summary>A stable text key of a term's identity ("type:video", "board:4chan/g"), e.g. to find its chip again after a change.</summary>
    internal static string IdentityKey(MediaFilterTerm term) => MediaFilterTerm.KeyOf(term.Field) + ":" + (term.Scope == null ? "" : term.Scope + "/")
        + (term.Field == MediaFilterField.Thread ? term.Resource?.ToString() ?? term.Value : term.Value);

    /// <summary>Whether the set holds this value of the field, included or excluded.</summary>
    internal static bool Contains(IEnumerable<MediaFilterTerm> terms, MediaFilterTerm term) => terms.Any(other => Identity(other) == Identity(term));

    /// <summary>The set with <paramref name="term"/> in it, following the field rules above.</summary>
    internal static IReadOnlyList<MediaFilterTerm> With(IReadOnlyList<MediaFilterTerm> terms, MediaFilterTerm term)
    {
        ArgumentNullException.ThrowIfNull(term);
        if (term.Exclude && !MediaFilterTerm.CanExclude(term.Field)) term = term with { Exclude = false };
        MediaFilterTerm identity = Identity(term);
        List<MediaFilterTerm> next = terms.Where(other => Identity(other) != identity).ToList();
        switch (term.Field)
        {
            case MediaFilterField.Orientation or MediaFilterField.Sound or MediaFilterField.Rating or MediaFilterField.Label or MediaFilterField.Thread or MediaFilterField.Threads or MediaFilterField.Name or MediaFilterField.In:
                next.RemoveAll(other => other.Field == term.Field);
                break;
            case MediaFilterField.Source when !term.Exclude:
                next.RemoveAll(other => other.Field == MediaFilterField.Source && !other.Exclude);
                next.RemoveAll(other => other.Field == MediaFilterField.Board && !other.Exclude && other.Scope != term.Value);
                break;
            case MediaFilterField.SourceKind when !term.Exclude:
                next.RemoveAll(other => other.Field == MediaFilterField.SourceKind && !other.Exclude);
                break;
            case MediaFilterField.Source:
                next.RemoveAll(other => other.Field == MediaFilterField.Board && !other.Exclude && other.Scope == term.Value);
                break;
            case MediaFilterField.Board when !term.Exclude:
                next.RemoveAll(other => other.Field == MediaFilterField.Board && !other.Exclude);
                // The board names its source: an included source of another one cannot hold beside it.
                next.RemoveAll(other => other.Field == MediaFilterField.Source && !other.Exclude && other.Value != term.Scope);
                next.RemoveAll(other => other.Field == MediaFilterField.Source && other.Exclude && other.Value == term.Scope);
                break;
        }
        next.Add(term);
        if (term.Field == MediaFilterField.Sound) return WithVideos(next);
        return term.Field == MediaFilterField.Type ? DropSoundWithoutVideos(next) : next;
    }

    /// <summary>The set without this value of the field (either polarity).</summary>
    internal static IReadOnlyList<MediaFilterTerm> Without(IReadOnlyList<MediaFilterTerm> terms, MediaFilterTerm term)
    {
        MediaFilterTerm identity = Identity(term);
        List<MediaFilterTerm> next = terms.Where(other => Identity(other) != identity).ToList();
        return term.Field == MediaFilterField.Type ? DropSoundWithoutVideos(next) : next;
    }

    /// <summary>The set without any term of the field (e.g. the combo's "Any type").</summary>
    internal static IReadOnlyList<MediaFilterTerm> WithoutField(IReadOnlyList<MediaFilterTerm> terms, MediaFilterField field, bool? exclude = null)
    {
        List<MediaFilterTerm> next = terms.Where(other => other.Field != field || (exclude != null && other.Exclude != exclude)).ToList();
        return field == MediaFilterField.Type ? DropSoundWithoutVideos(next) : next;
    }

    /// <summary>The set with this term switched between include and exclude (moved behind its new polarity); unchanged for a field that cannot exclude.</summary>
    internal static IReadOnlyList<MediaFilterTerm> Toggled(IReadOnlyList<MediaFilterTerm> terms, MediaFilterTerm term)
    {
        if (!MediaFilterTerm.CanExclude(term.Field)) return terms;
        MediaFilterTerm? held = terms.FirstOrDefault(other => Identity(other) == Identity(term));
        return held == null ? terms : With(terms, held.Toggled());
    }

    /// <summary>
    /// "Show only this": the set without every other term of this term's field (the other tags, included and excluded, the other types,
    /// sources or boards), the term itself kept. A type change that leaves videos out drops the sound, as for any other type change.
    /// The set itself when it does not hold the term.
    /// </summary>
    internal static IReadOnlyList<MediaFilterTerm> OnlyThis(IReadOnlyList<MediaFilterTerm> terms, MediaFilterTerm term)
    {
        ArgumentNullException.ThrowIfNull(term);
        MediaFilterTerm? held = terms.FirstOrDefault(other => Identity(other) == Identity(term));
        if (held == null) return terms;
        List<MediaFilterTerm> next = terms.Where(other => other.Field != held.Field || ReferenceEquals(other, held)).ToList();
        return held.Field == MediaFilterField.Type ? DropSoundWithoutVideos(next) : next;
    }

    /// <summary>
    /// Whether "Show only this" does something for this chip: an included value of a field that holds several (tag, type, source,
    /// board) while the set has another term of that field. An excluded chip has no "only" (it hides, it does not single out).
    /// </summary>
    internal static bool CanShowOnly(IReadOnlyList<MediaFilterTerm> terms, MediaFilterTerm term) =>
        !term.Exclude && MediaFilterTerm.CanExclude(term.Field) && OnlyThis(terms, term).Count < terms.Count;

    /// <summary>The set whose types are exactly <paramref name="kinds"/> included (none: every type), as the section's type combo chooses.</summary>
    internal static IReadOnlyList<MediaFilterTerm> WithTypes(IReadOnlyList<MediaFilterTerm> terms, params MediaLibraryKindFilter[] kinds)
    {
        List<MediaFilterTerm> next = terms.Where(other => other.Field != MediaFilterField.Type).ToList();
        next.AddRange(kinds.Distinct().Select(kind => MediaFilterTerm.Type(kind)));
        return DropSoundWithoutVideos(next);
    }

    /// <summary>
    /// The types the set shows (null: every type). Included types minus excluded ones, or every type but the excluded ones; an empty
    /// set means the types leave nothing (<see cref="MediaFilterTerms.ToFilter"/> refuses that set).
    /// </summary>
    internal static IReadOnlySet<MediaLibraryKindFilter>? ShownKinds(IEnumerable<MediaFilterTerm> terms)
    {
        HashSet<MediaLibraryKindFilter> include = [], exclude = [];
        foreach (MediaFilterTerm term in terms.Where(term => term.Field == MediaFilterField.Type))
            if (MediaFilterTerm.TypeOf(term.Value) is { } kind) (term.Exclude ? exclude : include).Add(kind);
        if (include.Count == 0 && exclude.Count == 0) return null;
        HashSet<MediaLibraryKindFilter> shown = include.Count > 0 ? include
            : [MediaLibraryKindFilter.Image, MediaLibraryKindFilter.Gif, MediaLibraryKindFilter.Video, MediaLibraryKindFilter.Other];
        shown.ExceptWith(exclude);
        return shown;
    }

    /// <summary>
    /// The place of a term's chip in the row (the order the chips had before M2): included tags, excluded tags, [the tag mode chip],
    /// source tags (2), thread and thread set, without media tags, name, type, sound, source, board, rating, colour label, favourites and the tagging queue, missing;
    /// within a field included before excluded.
    /// </summary>
    internal static int DisplayRank(MediaFilterTerm term) => term.Field switch
    {
        MediaFilterField.Tag => term.Exclude ? 1 : 0,
        MediaFilterField.SourceTag or MediaFilterField.SourceCategory or MediaFilterField.Kind => 2,
        MediaFilterField.Thread or MediaFilterField.Threads => 3,
        MediaFilterField.Untagged => 4,
        MediaFilterField.Name or MediaFilterField.In => 5, // the scope stands before its text (a stable sort keeps the set's order)
        MediaFilterField.Type => 6,
        MediaFilterField.Sound or MediaFilterField.Orientation => 7,
        MediaFilterField.Source or MediaFilterField.SourceKind => 8,
        MediaFilterField.Board => 9,
        MediaFilterField.Rating => 10,
        MediaFilterField.Label => 11,
        MediaFilterField.Favorite or MediaFilterField.Queue => 12,
        _ => 13
    };

    /// <summary>The terms in chip order (stable: within a rank and polarity the set's order).</summary>
    internal static IReadOnlyList<MediaFilterTerm> Ordered(IEnumerable<MediaFilterTerm> terms) =>
        terms.Select((term, index) => (term, index)).OrderBy(item => DisplayRank(item.term)).ThenBy(item => item.term.Exclude).ThenBy(item => item.index)
            .Select(item => item.term).ToList();

    // A sound needs videos among the shown types: unless they are (and the type is restricted), the type becomes "Videos".
    private static List<MediaFilterTerm> WithVideos(List<MediaFilterTerm> terms)
    {
        if (ShownKinds(terms) is { } shown && shown.Contains(MediaLibraryKindFilter.Video)) return terms;
        terms.RemoveAll(other => other.Field == MediaFilterField.Type);
        terms.Add(MediaFilterTerm.Type(MediaLibraryKindFilter.Video));
        return terms;
    }

    private static List<MediaFilterTerm> DropSoundWithoutVideos(List<MediaFilterTerm> terms)
    {
        if (!terms.Any(term => term.Field == MediaFilterField.Sound)) return terms;
        if (ShownKinds(terms) is not { } shown || !shown.Contains(MediaLibraryKindFilter.Video))
            terms.RemoveAll(term => term.Field == MediaFilterField.Sound);
        return terms;
    }
}
