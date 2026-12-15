using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace MeowChan.Booru;

/// <summary>Derpibooru's wire query and rating rules, shared between the adapter and the trusted host.</summary>
internal static class DerpibooruRules
{
    internal const string SourceId = "derpibooru";
    internal const string PluginId = "meowchan.official.philomena";
    internal const string Host = "derpibooru.org";
    internal const string Origin = "https://" + Host + "/";
    internal const string MediaHost = "derpicdn.net";
    internal const string SearchEndpoint = "/api/v1/json/search/images";
    internal const string PostEndpoint = "/api/v1/json/images/";
    internal const string AccountEndpoint = "/api/v1/json/filters/user";
    internal const string AccountQueryParameter = "key";
    internal const string ImagePath = "/images/";
    internal const int MaximumPage = 200;
    internal const int MaximumLimit = 50;
    internal const int MaximumTerms = 8;
    private const int MaximumCanonicalQueryBytes = 1024;
    // Each tag may add two quotes, and a query with a rating may add up to eight commas.
    internal const int MaximumWireQueryLength = MaximumCanonicalQueryBytes + 3 * MaximumTerms;
    private const string RatingPrefix = "rating:";
    internal static readonly IReadOnlyList<string> RatingTags =
        Array.AsReadOnly(new[] { "safe", "suggestive", "questionable", "explicit", "semi_grimdark", "grimdark", "grotesque" });

    internal static bool ValidId(string? id) =>
        id is { Length: > 0 and <= 18 } && id[0] != '0' && id.All(char.IsAsciiDigit);

    internal static string? ToWireQuery(string? canonical)
    {
        if (string.IsNullOrEmpty(canonical) || canonical.Length > MaximumCanonicalQueryBytes
            || Encoding.UTF8.GetByteCount(canonical) > MaximumCanonicalQueryBytes) return null;
        string[] terms = canonical.Split(' ');
        int tags = 0;
        bool hasRating = false;
        for (int index = 0; index < terms.Length; index++)
        {
            string term = terms[index];
            bool negative = term.StartsWith('-');
            string tag = negative ? term[1..] : term;
            if (tag.StartsWith(RatingPrefix, StringComparison.Ordinal))
            {
                tag = tag[RatingPrefix.Length..];
                if (hasRating || !RatingTags.Contains(tag, StringComparer.Ordinal)) return null;
                hasRating = true;
                if (tag == "semi_grimdark") tag = "semi-grimdark";
            }
            else if (++tags > MaximumTerms || Encoding.UTF8.GetByteCount(term) > 256 || !IsLiteral(tag))
                return null;

            // Quotes keep a tag containing spaces (including an AND/OR substring) a single literal.
            tag = tag.Replace('_', ' ');
            terms[index] = (negative ? "-" : "") + (tag.Contains(' ') ? "\"" + tag + "\"" : tag);
        }
        return string.Join(", ", terms);
    }

    private static bool IsLiteral(string tag) =>
        tag.Length > 0 && tag[0] != '-' && tag.Trim('_').Length > 0
        && !tag.Equals("and", StringComparison.OrdinalIgnoreCase)
        && !tag.Equals("or", StringComparison.OrdinalIgnoreCase)
        && !tag.Equals("not", StringComparison.OrdinalIgnoreCase)
        && tag.EnumerateRunes().All(rune => Rune.IsLetterOrDigit(rune)
            || Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark
                or UnicodeCategory.EnclosingMark || rune.Value is '_' or '-' or '.');

    /// <summary>Recover a canonical query from the supported wire syntax for host checks and URL imports.</summary>
    internal static string? FromWireQuery(string query)
    {
        if (query.Length == 0) return string.Empty;
        if (query.Length > MaximumWireQueryLength) return null;
        string[] terms = query.Split(',');
        if (terms.Length > MaximumTerms + 1) return null;
        bool needsRating = terms.Length == MaximumTerms + 1;
        for (int i = 0; i < terms.Length; i++)
        {
            string term = terms[i].Trim();
            bool negative = term.StartsWith('-');
            string tag = negative ? term[1..] : term;
            bool quoted = tag.Length >= 2 && tag[0] == '"' && tag[^1] == '"';
            if (quoted) tag = tag[1..^1];
            if (!quoted && tag.Split(' ').Any(word => word is "AND" or "OR" or "NOT")) return null;
            tag = tag.Replace(' ', '_');
            if (!IsLiteral(tag)) return null;
            // A bare rating is also a literal tag on the wire. Use the separate rating slot only when needed.
            if (needsRating && !quoted && !tag.Contains('_'))
            {
                string rating = tag == "semi-grimdark" ? "semi_grimdark" : tag;
                if (RatingTags.Contains(rating, StringComparer.Ordinal))
                {
                    tag = RatingPrefix + rating;
                    needsRating = false;
                }
            }
            terms[i] = (negative ? "-" : "") + tag;
        }
        string canonical = string.Join(' ', terms);
        return ToWireQuery(canonical) is null ? null : canonical;
    }

    internal static string? RatingOf(IEnumerable<string> tags)
    {
        string? strongest = null;
        int strongestRank = 0;
        bool safe = false;
        bool violence = false;
        foreach (string tag in tags)
        {
            string normalized = tag.ToLowerInvariant().Replace(' ', '_');
            if (normalized == "safe") { safe = true; continue; }
            if (normalized == "semi-grimdark") normalized = "semi_grimdark";
            int rank = RatingRank(normalized);
            if (rank > strongestRank || rank > 0 && rank == strongestRank && string.CompareOrdinal(normalized, strongest) < 0)
            {
                strongest = normalized;
                strongestRank = rank;
            }
            violence = violence || normalized.Split('_', '-').Any(word => word is
                "violence" or "violent" or "gore" or "gory" or "blood" or "bloody" or "dismemberment"
                or "mutilation" or "torture" or "decapitation" or "death" or "brutality");
        }
        return safe ? strongest is null && !violence ? "safe" : null : strongest;
    }

    internal static int RatingRank(string? tag) => tag switch
    {
        "safe" => 1,
        "suggestive" => 2,
        "questionable" or "semi_grimdark" => 3,
        "explicit" or "grimdark" or "grotesque" => 4,
        _ => 0
    };
}
