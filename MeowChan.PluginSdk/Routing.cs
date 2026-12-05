using System.Text.Json.Serialization;

namespace MeowChan.PluginSdk;

public enum SourceResourceKind { Board, Thread, BoardArchive }

/// <summary>Declarative alphabet of an extracted identity, excluding route literal affixes.</summary>
public enum RouteIdentifierKind
{
    /// <summary>Existing opaque SDK identity, escaped as one URL path segment.</summary>
    PortableSegment = 0,
    /// <summary>One or more ASCII letters, decimal digits or underscores.</summary>
    AsciiWord = 1,
    /// <summary>One or more ASCII decimal digits; no numeric conversion or size limit is implied.</summary>
    Decimal = 2
}

/// <summary>
/// Declarative exact path template. Supported placeholders are {board}, {thread} (on thread
/// routes) and an optional {date} (YYYY-MM-DD, exact path segment) on non-canonical thread routes.
/// Placeholders occupy one nonempty escaped path segment (a literal affix is allowed for {board}
/// and {thread}; {date} occupies its entire segment).
/// Hosts are exact; no regular expressions, query templates or callbacks are executable here.
/// A source declares exactly one canonical route per supported resource kind. Aliases are
/// additional routes; host routing ignores query and fragment and emits the canonical route.
/// Trailing slash and an optional inert title segment are explicit alias options. Board
/// case normalization is explicit and never applied to opaque thread identities.
/// Literal path text uses System.Uri escaping/normalization. A trailing slash option
/// accepts both slash forms; an optional title precedes the trailing slash, if present.
/// A substituted identity must not form a complete dot segment; literal affixes may
/// keep otherwise opaque dot identities representable without removing the segment.
/// </summary>
public sealed record UrlRoute(SourceResourceKind Kind, string Host, string PathTemplate,
    bool IsCanonical = false, bool AllowTrailingSlash = true, bool AllowTitleSegment = false,
    bool LowercaseBoardId = false)
{
    /// <summary>Optional board identity alphabet. The default preserves existing opaque identities.</summary>
    public RouteIdentifierKind BoardIdentifierKind { get; init; } = RouteIdentifierKind.PortableSegment;

    /// <summary>Optional thread identity alphabet, applied only to routes of kind Thread.</summary>
    public RouteIdentifierKind ThreadIdentifierKind { get; init; } = RouteIdentifierKind.PortableSegment;

    /// <summary>
    /// Opt in on a canonical decimal thread route when leading zeros in URLs are
    /// only padding. The host strips them from the URL and identity, retaining a single zero.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool NormalizeDecimalThreadId { get; init; }
}
