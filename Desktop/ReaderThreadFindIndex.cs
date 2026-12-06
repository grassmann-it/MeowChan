using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using MeowChan.Archive;
using MeowChan.Tags;

namespace MeowChan.Desktop;

internal enum ReaderFindField { Subject, Body }
[Flags]
internal enum ReaderFindTruncation { None = 0, Posts = 1, TextBytes = 2, Hits = 4 }
internal sealed record ReaderFindLimits(
    int MaxPosts = Config.ReaderFindMaxPostsDefault,
    int MaxHits = Config.ReaderFindMaxHitsDefault,
    long MaxTextBytes = Config.ReaderFindMaxTextMiBDefault * 1024L * 1024L)
{
    internal const int DefaultMaxPosts = Config.ReaderFindMaxPostsDefault;
    internal const int MinimumMaxPosts = Config.ReaderFindMaxPostsMinimum;
    internal const int MaximumMaxPosts = Config.ReaderFindMaxPostsMaximum;
    internal const int DefaultMaxHits = Config.ReaderFindMaxHitsDefault;
    internal const int MinimumMaxHits = Config.ReaderFindMaxHitsMinimum;
    internal const int MaximumMaxHits = Config.ReaderFindMaxHitsMaximum;
    internal const long DefaultMaxTextBytes = Config.ReaderFindMaxTextMiBDefault * 1024L * 1024L;
    internal const long MinimumMaxTextBytes = 1L;
    internal const long MaximumMaxTextBytes = Config.ReaderFindMaxTextMiBMaximum * 1024L * 1024L;
}
internal sealed record ReaderFindText(string PostId, int PostIndex, ReaderFindField Field, string Text);
/// <summary>Text: a literal or regex occurrence (Length at least 1). Filter: the post passed the structured filters; Length is 0.</summary>
internal enum ReaderFindHitKind { Text, Filter }
internal sealed record ReaderFindHit(int TextIndex, int Offset, int Length, ReaderFindHitKind Kind = ReaderFindHitKind.Text);
internal enum ReaderFindError { None, RegexInvalid, RegexTimedOut }

/// <summary>
/// Text options and structured post filters of one search. All filters combine with AND and also work without a query,
/// where every matching visible post counts exactly once.
/// </summary>
internal sealed record ReaderFindOptions(bool MatchCase = false, bool WholeWord = false, bool UseRegex = false,
    bool HasMedia = false, bool HasReplies = false, string? AuthorOrIdQuery = null, bool OwnTagsOnly = false,
    TagId? OwnTagId = null)
{
    internal static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(200);
    internal string? Author => string.IsNullOrWhiteSpace(AuthorOrIdQuery) ? null : AuthorOrIdQuery.Trim();
    internal bool HasFilters => HasMedia || HasReplies || Author != null || OwnTagsOnly;
    internal bool HasTextOptions => MatchCase || WholeWord || UseRegex;
    internal bool IsDefault => !HasFilters && !HasTextOptions;
}

/// <summary>
/// Facts the index cannot derive from the thread alone. The matcher must be pure CPU on already loaded data (no disk IO):
/// it answers whether one saved attachment of the post carries one of the user's own tags (the given one, else any).
/// </summary>
internal sealed record ReaderFindPostContext(Func<string, CapturedAttachment, TagId?, bool>? OwnTagMatcher = null);

/// <summary>
/// Inert, revision-bound derivation of one immutable archive read. No UI or IO ownership.
/// Offsets address only Texts[hit.TextIndex].Text, never source HTML or a native control.
/// </summary>
internal sealed class ReaderThreadFindIndex
{
    private ReaderThreadFindIndex(ResourceId id, long revision, string query,
        List<ReaderFindText> texts, List<ReaderFindHit> hits, ReaderFindTruncation truncation,
        int postsExamined, long textBytes, ReaderFindOptions options, ReaderFindError error)
    {
        Id = id; Revision = revision; Query = query; Options = options; Error = error;
        Texts = texts.AsReadOnly(); Hits = hits.AsReadOnly(); Truncation = truncation;
        PostsExamined = postsExamined; TextBytes = textBytes;
    }
    internal ResourceId Id { get; }
    internal long Revision { get; }
    internal string Query { get; }
    internal ReaderFindOptions Options { get; }
    /// <summary>A bad or too slow regular expression: no hits, no exception.</summary>
    internal ReaderFindError Error { get; }
    internal IReadOnlyList<ReaderFindText> Texts { get; }
    internal IReadOnlyList<ReaderFindHit> Hits { get; }
    internal ReaderFindTruncation Truncation { get; }
    internal int PostsExamined { get; }
    // Conservative UTF-16 payload bytes: admitted raw fields PLUS retained plaintext.
    // Not a CLR heap-size measurement, UTF-8 count, or persistent storage size.
    internal long TextBytes { get; }
    internal bool Matches(ResourceId id, long revision) => Id == id && Revision == revision;

    internal static ReaderThreadFindIndex Create(ArchivedThreadView thread, string query,
        ReaderFindLimits? limits = null, CancellationToken cancellationToken = default,
        ReaderPostProjection? visiblePosts = null, bool hideSpoilers = false,
        IReadOnlySet<string>? revealedSpoilers = null, ReaderFindOptions? options = null,
        ReaderFindPostContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(thread);
        ArgumentNullException.ThrowIfNull(query);
        if (query.Length > 512) throw new ArgumentOutOfRangeException(nameof(query));
        limits ??= new();
        if (limits.MaxPosts is < ReaderFindLimits.MinimumMaxPosts or > ReaderFindLimits.MaximumMaxPosts
            || limits.MaxHits is < ReaderFindLimits.MinimumMaxHits or > ReaderFindLimits.MaximumMaxHits
            || limits.MaxTextBytes is < ReaderFindLimits.MinimumMaxTextBytes or > ReaderFindLimits.MaximumMaxTextBytes)
            throw new ArgumentOutOfRangeException(nameof(limits));
        if (visiblePosts != null && !visiblePosts.Matches(thread))
            throw new ArgumentException("The post projection must match the thread revision.", nameof(visiblePosts));
        options ??= new();
        cancellationToken.ThrowIfCancellationRequested();
        List<ReaderFindText> texts = new();
        List<ReaderFindHit> hits = new();
        ReaderFindTruncation truncated = ReaderFindTruncation.None;
        int examined = 0;
        long bytes = 0;
        ReaderFindError error = ReaderFindError.None;
        bool filtering = options.HasFilters;
        string? author = options.Author;
        HashSet<string>? replied = null;
        Regex? regex = query.Length != 0 && options.UseRegex ? BuildRegex(query, options, out error) : null;
        StringComparison comparison = options.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        // Empty input without a filter is an explicit no-search, not a match at every character boundary.
        if ((query.Length != 0 || filtering) && error == ReaderFindError.None)
        {
            List<(CapturedPost Post, int Index)> candidates = new();
            if (visiblePosts is { IsIdentity: false })
            {
                if (visiblePosts.Count - visiblePosts.StubCount > limits.MaxPosts)
                    truncated |= ReaderFindTruncation.Posts;
                for (int position = 0; position < visiblePosts.Count && candidates.Count < limits.MaxPosts; position++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    ReaderPostEntry entry = visiblePosts[position];
                    if (entry.Verdict.Visibility != ReaderPostVisibility.Shown) continue;
                    candidates.Add((entry.Post, entry.ThreadIndex));
                }
            }
            else
            {
                int count = Math.Min(thread.PostCount, limits.MaxPosts);
                if (count < thread.PostCount) truncated |= ReaderFindTruncation.Posts;
                // ArchivedThreadView already applies the persisted provider ordering contract.
                for (int page = 0; page < count; page += 500)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var posts = thread.GetPosts(page, Math.Min(500, count - page));
                    for (int p = 0; p < posts.Count; p++) candidates.Add((posts[p], page + p));
                }
            }
            if (options.HasReplies) replied = QuotedPostIds(candidates, cancellationToken);
            foreach ((CapturedPost post, int index) in candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!AddPost(post, index)) break;
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (error != ReaderFindError.None) { texts.Clear(); hits.Clear(); }
        return new(thread.Summary.Id, thread.Summary.Revision, query, texts, hits, truncated, examined, bytes, options, error);

        bool PassesFilters(CapturedPost post)
        {
            if (options.HasMedia && post.Attachments?.Any(a => !a.IsDeleted) != true) return false;
            if (replied != null && !replied.Contains(post.PostId)) return false;
            if (author != null && !MatchesAuthorOrId(post, author)) return false;
            if (options.OwnTagsOnly)
            {
                var matcher = context?.OwnTagMatcher;
                if (matcher == null || post.Attachments == null
                    || !post.Attachments.Any(a => !a.IsDeleted && matcher(post.PostId, a, options.OwnTagId))) return false;
            }
            return true;
        }

        bool AddPost(CapturedPost post, int index)
        {
            examined++;
            if (filtering && !PassesFilters(post)) return true;
            if (query.Length == 0) return Add(post.Html, ReaderFindField.Body, post, index);
            return Add(post.Subject, ReaderFindField.Subject, post, index)
                && Add(post.Html, ReaderFindField.Body, post, index);
        }

        bool Add(string? raw, ReaderFindField field, CapturedPost post, int postIndex)
        {
            cancellationToken.ThrowIfCancellationRequested();
            raw ??= string.Empty;
            long rawBytes = 2L * raw.Length;
            // Never cut HTML before parsing: a prefix could expose an incomplete active tag.
            if (rawBytes > limits.MaxTextBytes - bytes)
            { truncated |= ReaderFindTruncation.TextBytes; return false; }
            bytes += rawBytes;
            // Matches ArchivePage's Subject and Body projection, excluding display-limit notices.
            string text = raw;
            ArchiveTextMark[] spoilers = Array.Empty<ArchiveTextMark>();
            if (field == ReaderFindField.Body)
            {
                if (hideSpoilers && revealedSpoilers?.Contains(post.PostId) != true)
                {
                    var projection = ArchiveText.PlainTextWithMarks(raw);
                    text = projection.Text;
                    spoilers = projection.Marks.Where(mark => mark.Kind == ArchiveTextMarkKind.Spoiler)
                        .OrderBy(mark => mark.Start).ToArray();
                }
                else text = ArchiveText.PlainText(raw);
            }
            cancellationToken.ThrowIfCancellationRequested();
            long projectedBytes = 2L * text.Length;
            if (projectedBytes > limits.MaxTextBytes - bytes)
            { truncated |= ReaderFindTruncation.TextBytes; return false; }
            bytes += projectedBytes;
            int textIndex = texts.Count;
            // Hidden spoiler text is masked BEFORE any matching, so neither a literal nor a regex can read or leak it.
            string masked = text;
            if (spoilers.Length > 0)
            {
                char[] redacted = text.ToCharArray();
                foreach (ArchiveTextMark spoiler in spoilers)
                    redacted.AsSpan(spoiler.Start, spoiler.Length).Fill('\u2022');
                masked = new string(redacted);
            }
            texts.Add(new(post.PostId, postIndex, field, masked));
            if (query.Length == 0) return AddHit(new(textIndex, 0, 0, ReaderFindHitKind.Filter));
            int nextSpoiler = 0, concealedEnd = 0;
            // A hit that touches a hidden spoiler is dropped even if the mask itself matched.
            bool Concealed(int offset, int length)
            {
                while (nextSpoiler < spoilers.Length && spoilers[nextSpoiler].Start < offset + length)
                {
                    ArchiveTextMark spoiler = spoilers[nextSpoiler++];
                    concealedEnd = Math.Max(concealedEnd, spoiler.Start + spoiler.Length);
                }
                return concealedEnd > offset;
            }
            if (regex != null)
            {
                try
                {
                    for (Match match = regex.Match(masked); match.Success; match = match.NextMatch())
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (match.Length == 0 || Concealed(match.Index, match.Length)) continue;
                        if (!AddHit(new(textIndex, match.Index, match.Length))) return false;
                    }
                }
                catch (RegexMatchTimeoutException)
                {
                    error = ReaderFindError.RegexTimedOut;
                    return false;
                }
                return true;
            }
            // Overlapping literal occurrences are intentional ("aaa" / "aa" => 0,1).
            for (int start = 0; start <= masked.Length - query.Length;)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int offset = masked.IndexOf(query, start, comparison);
                if (offset < 0) break;
                start = offset + 1;
                if (Concealed(offset, query.Length)) continue;
                if (options.WholeWord && !IsWholeWord(masked, offset, query.Length)) continue;
                if (!AddHit(new(textIndex, offset, query.Length))) return false;
            }
            return true;
        }

        bool AddHit(ReaderFindHit hit)
        {
            if (hits.Count == limits.MaxHits)
            { truncated |= ReaderFindTruncation.Hits; return false; }
            hits.Add(hit);
            return true;
        }
    }

    private static Regex? BuildRegex(string query, ReaderFindOptions options, out ReaderFindError error)
    {
        RegexOptions flags = RegexOptions.CultureInvariant | (options.MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase);
        error = ReaderFindError.None;
        try
        {
            // Validate the user's own pattern first so a wrapper can never hide an unbalanced group.
            Regex plain = new(query, flags, ReaderFindOptions.RegexTimeout);
            return options.WholeWord
                ? new Regex(@"(?<![\p{L}\p{N}_])(?:" + query + @")(?![\p{L}\p{N}_])", flags, ReaderFindOptions.RegexTimeout)
                : plain;
        }
        catch (ArgumentException)
        {
            error = ReaderFindError.RegexInvalid;
            return null;
        }
    }

    internal static bool IsWordChar(string text, int index)
    {
        if (index < 0 || index >= text.Length) return false;
        if (text[index] == '_') return true;
        if (char.IsLowSurrogate(text[index]))
            return index > 0 && char.IsHighSurrogate(text[index - 1]) && char.IsLetterOrDigit(text, index - 1);
        return char.IsLetterOrDigit(text, index);
    }

    internal static bool IsWholeWord(string text, int offset, int length) =>
        !IsWordChar(text, offset - 1) && !IsWordChar(text, offset + length);

    private static bool MatchesAuthorOrId(CapturedPost post, string query)
    {
        string id = query.TrimStart('#').Trim();
        if (id.Length > 0 && string.Equals(post.PostId, id, StringComparison.OrdinalIgnoreCase)) return true;
        if (post.Author is not { Length: > 0 } author) return false;
        return author.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private static readonly Regex QuoteReference = new(@"(?:&gt;|>){2}(\d{1,20})",
        RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));

    // Posts quoted (">>123") by another visible post of the same thread, read from the saved HTML only.
    private static HashSet<string> QuotedPostIds(List<(CapturedPost Post, int Index)> posts, CancellationToken token)
    {
        HashSet<string> quoted = new(StringComparer.Ordinal);
        foreach ((CapturedPost post, _) in posts)
        {
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(post.Html)) continue;
            try
            {
                foreach (Match match in QuoteReference.Matches(post.Html))
                    if (!string.Equals(match.Groups[1].Value, post.PostId, StringComparison.Ordinal))
                        quoted.Add(match.Groups[1].Value);
            }
            catch (RegexMatchTimeoutException) { }
        }
        return quoted;
    }

    // -1 means no current selection/no result. Other out-of-bounds cursors are errors.
    internal static int Next(int current, int count, bool wrap = true) => Move(current, count, true, wrap);
    internal static int Previous(int current, int count, bool wrap = true) => Move(current, count, false, wrap);
    private static int Move(int current, int count, bool forward, bool wrap)
    {
        if (count < 0) throw new ArgumentOutOfRangeException(nameof(count));
        if (current < -1 || current >= count && current != -1)
            throw new ArgumentOutOfRangeException(nameof(current));
        if (count == 0) return -1;
        if (current == -1) return forward ? 0 : count - 1;
        if (forward) return current < count - 1 ? current + 1 : wrap ? 0 : current;
        return current > 0 ? current - 1 : wrap ? count - 1 : current;
    }
}
