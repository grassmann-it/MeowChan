using System.Runtime.CompilerServices;
using MeowChan.PluginSdk;

namespace MeowChan.PluginHost.Sources;

/// <summary>Bounded declarative routing. This type never calls plugin code.</summary>
public sealed class PluginSourceRouter(SourceDescription description)
{
    // A route is immutable, so its split template and normalized literals are derived once and live exactly as
    // long as the route object: a new plugin build or description brings new routes and therefore new templates.
    // Which routes apply, their order, the port and the canonical route are read from the description on every call.
    private static readonly ConditionalWeakTable<UrlRoute, PreparedRoute> Templates = new();
    private static long s_templatePreparations;

    public bool TryResolve(Uri uri, out SourceResourceKind kind, out string board, out string? thread, out Uri? canonical)
    {
        kind = default; board = string.Empty; thread = null; canonical = null;
        if (!uri.IsAbsoluteUri || uri.Scheme is not ("http" or "https") || uri.UserInfo.Length != 0
            || (description.BaseUri.IsDefaultPort ? !uri.IsDefaultPort : uri.Port != description.BaseUri.Port)) return false;
        // The input is the same for every candidate route: host, path and its segments are taken once.
        string? host = null, path = null;
        string[]? actual = null;
        foreach (UrlRoute route in description.Routes)
        {
            if (!string.Equals(host ??= uri.IdnHost, route.Host, StringComparison.OrdinalIgnoreCase)) continue;
            path ??= uri.AbsolutePath;
            if (!route.AllowTrailingSlash && path.EndsWith('/') != route.PathTemplate.EndsWith('/')) continue;
            if (path.EndsWith("//", StringComparison.Ordinal)) continue;
            actual ??= path.Trim('/').Split('/');
            PreparedRoute prepared = Prepare(route);
            int expected = prepared.Count;
            if (actual.Length != expected && !(route.AllowTitleSegment && actual.Length == expected + 1)) continue;
            string? candidateBoard = null, candidateThread = null;
            bool match = true;
            for (int index = 0; index < expected; index++)
            {
                PreparedSegment segment = prepared.Segment(index);
                string value = actual[index];
                if (segment.Literal is { } literal) { if (value != literal) match = false; continue; }
                string prefix = segment.Prefix, suffix = segment.Suffix;
                if (!value.StartsWith(prefix, StringComparison.Ordinal) || !value.EndsWith(suffix, StringComparison.Ordinal)
                    || value.Length <= prefix.Length + suffix.Length) { match = false; break; }
                string identity = Uri.UnescapeDataString(value.Substring(prefix.Length, value.Length - prefix.Length - suffix.Length));
                bool boardSegment = segment.IsBoard;
                if (!ValidIdentity(identity, boardSegment ? route.BoardIdentifierKind : route.ThreadIdentifierKind)) { match = false; break; }
                if (boardSegment) candidateBoard = route.LowercaseBoardId ? identity.ToLowerInvariant() : identity;
                else candidateThread = identity;
            }
            if (!match || candidateBoard == null || route.Kind == SourceResourceKind.Thread && candidateThread == null) continue;
            kind = route.Kind;
            UrlRoute primary = description.Routes.Single(value => value.IsCanonical && value.Kind == route.Kind);
            board = primary.LowercaseBoardId ? candidateBoard.ToLowerInvariant() : candidateBoard;
            try { canonical = Canonical(kind, board, candidateThread); }
            catch (ArgumentException) { continue; }
            thread = NormalizeThreadId(primary, candidateThread);
            return true;
        }
        return false;
    }

    public Uri Canonical(SourceResourceKind kind, string board, string? thread = null)
    {
        UrlRoute route = description.Routes.Single(value => value.IsCanonical && value.Kind == kind);
        if (!ValidIdentity(board, route.BoardIdentifierKind) || thread != null && !ValidIdentity(thread, route.ThreadIdentifierKind))
            throw new ArgumentException("Invalid source resource identity.");
        thread = NormalizeThreadId(route, thread);
        string template = Prepare(route).CanonicalTemplate();
        string path = template.Replace("{board}", Uri.EscapeDataString(route.LowercaseBoardId ? board.ToLowerInvariant() : board), StringComparison.Ordinal)
            .Replace("{thread}", Uri.EscapeDataString(thread ?? string.Empty), StringComparison.Ordinal);
        if (path.Split('/').Any(segment => Uri.UnescapeDataString(segment) is "." or "..")) throw new ArgumentException("Dot segments cannot identify a source resource.");
        string authority = description.BaseUri.Scheme + "://" + route.Host + (description.BaseUri.IsDefaultPort ? "" : ":" + description.BaseUri.Port);
        return new Uri(authority + path);
    }

    private static string? NormalizeThreadId(UrlRoute route, string? thread)
    {
        if (thread is null || !route.NormalizeDecimalThreadId
            || route.Kind != SourceResourceKind.Thread || route.ThreadIdentifierKind != RouteIdentifierKind.Decimal)
            return thread;
        int first = 0;
        while (first < thread.Length - 1 && thread[first] == '0') first++;
        return thread[first..];
    }

    private static string NormalizeLiteral(string value) => new Uri("https://route.invalid/_" + value + "_").AbsolutePath[2..^1];

    private static PreparedRoute Prepare(UrlRoute route) => Templates.GetValue(route, static value =>
    {
        PreparedRoute prepared = new(value);
        Interlocked.Increment(ref s_templatePreparations);
        return prepared;
    });

    /// <summary>The template of one route. Segments are prepared when a URL first reaches them, in matching order.</summary>
    private sealed class PreparedRoute(UrlRoute route)
    {
        private readonly string[] _templates = route.PathTemplate.Trim('/').Split('/');
        private PreparedSegment?[]? _segments;
        private string? _canonical;

        internal int Count => _templates.Length;

        internal PreparedSegment Segment(int index)
        {
            PreparedSegment?[] segments = _segments ??= new PreparedSegment?[_templates.Length];
            return segments[index] ??= new PreparedSegment(_templates[index]);
        }

        /// <summary>The whole template with normalized literals and its placeholders, as the canonical URL uses it.</summary>
        internal string CanonicalTemplate() => _canonical ??= string.Join('/', route.PathTemplate.Split('/').Select(segment =>
        {
            int start = segment.IndexOf('{'), end = segment.IndexOf('}');
            return start < 0 ? NormalizeLiteral(segment) : NormalizeLiteral(segment[..start]) + segment[start..(end + 1)] + NormalizeLiteral(segment[(end + 1)..]);
        }));
    }

    /// <summary>One template segment: an exact normalized literal, or a placeholder between normalized literal affixes.</summary>
    private sealed class PreparedSegment
    {
        private readonly string _template;
        private readonly int _start, _end;
        private readonly bool? _isBoard;

        internal PreparedSegment(string template)
        {
            _template = template;
            _start = template.IndexOf('{');
            if (_start < 0) { Literal = NormalizeLiteral(template); return; }
            _end = template.IndexOf('}', _start);
            Prefix = NormalizeLiteral(template[.._start]);
            Suffix = NormalizeLiteral(template[(_end + 1)..]);
            _isBoard = _end >= 0 ? template[_start..(_end + 1)] == "{board}" : null;
        }

        internal string? Literal { get; }
        internal string Prefix { get; } = string.Empty;
        internal string Suffix { get; } = string.Empty;

        // A placeholder without its closing brace (possible only in a description that was never validated) keeps
        // failing at the point where its name is read.
        internal bool IsBoard => _isBoard ?? _template[_start..(_end + 1)] == "{board}";
    }
    private static bool ValidIdentity(string value, RouteIdentifierKind kind) => value.Length is > 0 and <= SdkLimits.MaximumIdentifierLength
        && value == value.Trim() && !value.Any(char.IsControl) && kind switch
        {
            RouteIdentifierKind.Decimal => value.All(character => character is >= '0' and <= '9'),
            RouteIdentifierKind.AsciiWord => value.All(character => char.IsAsciiLetterOrDigit(character) || character == '_'),
            _ => true
        };
}
